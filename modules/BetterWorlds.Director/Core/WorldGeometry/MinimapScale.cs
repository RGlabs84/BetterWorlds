// Portions derived from Better Continents (BetterContinents.WorldSizePatch.cs, "the minimap", LGPL-2.1).

using System;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// The minimap's pixels grow with the world, its texture keeping its size. Vanilla's 2048 pixels of 12 m cover its 10500 m radius with a margin (24,576 m
/// across for 21,000 m of world); a world laid out to another size gets the same margin when <c>Minimap.m_pixelSize</c> is multiplied by
/// <c>TotalRadius / 10500</c>. A 100 km world's pixels are then about 115 m. Only the pixel size changes: the texture, the fog and the explored bits keep
/// their 2048 x 2048, and every conversion the game does (<c>WorldToMapPoint</c>, <c>MapPointToWorld</c>, <c>Explore</c>, the pin sizes) reads the pixel
/// size, so they follow.
/// <para>
/// Better Continents' other minimap work (its multi-threaded map generation, the minimap downscaling option) is not part of this port.
/// </para>
/// </summary>
public static class MinimapScale
{
    /// <summary>Vanilla's total radius (world radius + edge).</summary>
    public const float VanillaTotalRadius = 10500f;

    /// <summary>
    /// What the current minimap's <c>m_pixelSize</c> was multiplied by: 1 while the layout is vanilla's, which leaves the pixels as the game (or another
    /// mod) made them. Reset to 1 by every new minimap (<see cref="AwakePostfix"/>).
    /// </summary>
    public static float Applied { get; private set; } = 1f;

    /// <summary>The factor a geometry's minimap pixels are multiplied by while the layout group is patched for it.</summary>
    public static float For(WorldGeometry? g) => g == null || g.IsVanilla || !g.ScaledLayout ? 1f : g.TotalRadius / VanillaTotalRadius;

    /// <summary>
    /// The pixel size after the factor changes from <paramref name="applied"/> to <paramref name="target"/>: the game's own size is
    /// <c>current / applied</c>. Pure, so the arithmetic can be checked without Unity.
    /// </summary>
    public static float PixelSize(float current, float applied, float target) => current / applied * target;

    /// <summary>A factor the pixels can be multiplied by: a positive, finite number.</summary>
    public static bool Usable(float scale) => scale > 0f && !float.IsInfinity(scale) && !float.IsNaN(scale);

    /// <summary>Metres across the texture's pixels for a pixel size: the minimap covers this much of the world, centred on it.</summary>
    public static double Coverage(int textureSize, float pixelSize) => (double)textureSize * pixelSize;

    /// <summary>The factor the minimap group is patched for right now: <see cref="For"/> its size while it is patched, 1 while it is not.</summary>
    internal static float Factor => LayoutPatches.MinimapGroup.Patched ? For(LayoutPatches.MinimapGroup.Size) : 1f;

    // ---- the patch ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>Minimap.Awake</c> postfix (a Part of the layout group, so it exists only while the group is patched): each scene's minimap starts with the
    /// game's own pixels, then the layout's factor is applied.
    /// </summary>
    internal static void AwakePostfix(Minimap __instance)
    {
        Applied = 1f;
        Apply(__instance, Factor);
    }

    /// <summary>
    /// Multiplies a minimap's pixels so they carry <paramref name="target"/> (and no other factor of ours). A map already drawn is drawn again.
    /// A null minimap (a dedicated server, the main menu) is nothing to do.
    /// </summary>
    internal static void Apply(Minimap? map, float target)
    {
        if (map == null)
            return;
        if (target == Applied || !Usable(target))
            return;
        map.m_pixelSize = PixelSize(map.m_pixelSize, Applied, target);
        Applied = target;
        WorldSize.Log.Info(FormattableString.Invariant($"The minimap's {map.m_textureSize} pixels are {map.m_pixelSize} m: they cover {Coverage(map.m_textureSize, map.m_pixelSize)} m."));
        // (not when the world is left: the whole map would be drawn once more for nobody, from a biome grid that no longer fits, which ended in an error)
        if (map.m_hasGenerated && !WorldLifecycle.Ending)
            map.ForceRegen();
    }

    /// <summary>The group was patched or unpatched: bring the live minimap, if there is one, to the factor of the new state.</summary>
    internal static void Refresh() => Apply(Minimap.instance, Factor);
}
