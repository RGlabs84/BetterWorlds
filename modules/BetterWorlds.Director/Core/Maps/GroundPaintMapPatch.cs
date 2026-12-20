// Derived from Better Continents 10 (LGPL-2.1): WorldGeneratorPatch.GetBiomeHeightAfterEwdWithPaint and GetAshlandsHeight (the paint, lava and moss maps), and the order Patcher.cs gives them.

using System;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// <c>WorldGenerator.GetBiomeHeight</c>, the paint and moss maps (<see cref="PaintMapData"/>): BC10's <c>ApplyPaintMap</c> on the mask of every call. A void postfix at priority 390, after Expand World
/// Data's postfix (<c>HarmonyAfter</c>; BC10 v12 paints after Expand World Data's ground colours, its heights before them), after every height postfix (BetterLands, BetterMountains, the terrain
/// delta), and before the Director's ground paint seam (350: roads, the bake layer and lake beds paint over it), the river carve (320), the road carve (300) and the polar removal (200).
/// <para>
/// The order on the Ashlands, BC10's: the paint, then the lava. The lava map (BetterOceans' <c>LavaMapPatch</c>) writes the alpha inside <c>GetAshlandsHeight</c>, which the game's Ashlands height
/// calls; this postfix writes the paint's alpha after it, so where the paint's alpha is not opaque it puts the lava map's alpha back (<see cref="PaintMapData.LavaSource"/>).
/// </para>
/// Runs on the terrain builder's threads: one volatile read when the world has neither map, no allocation, no Unity object, never throws (the first failure is logged once).
/// Skips the pre-generation calls (their mask is thrown away) and the main menu.
/// </summary>
[HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeHeight))]
internal static class GroundPaintMapPatch
{
    /// <summary>Harmony priority: below Expand World Data's and the terrain delta's postfixes (400), above the Director's ground paint (<see cref="GroundPaint.PatchPriority"/>, 350).</summary>
    public const int PatchPriority = 390;

    private static readonly GroundLatch Latch = new GroundLatch("paint and moss maps");

    [HarmonyPriority(PatchPriority)]
    [HarmonyAfter(ExpandWorldCompat.ExpandWorldDataGuid)]
    private static void Postfix(WorldGenerator __instance, Heightmap.Biome biome, float wx, float wy, bool preGeneration, ref Color mask)
    {
        PaintMapData? data = PaintMapData.Current;
        if (data == null || preGeneration) return;
        try
        {
            if (__instance.m_world == null || __instance.m_world.m_menu) return;
            LavaMapData? lava = biome == Heightmap.Biome.AshLands && data.Paint != null ? PaintMapData.LavaSource?.Invoke() : null;
            data.Apply(wx, wy, biome, ref mask, lava);
        }
        catch (Exception ex)
        {
            Latch.Report(ex);
        }
    }
}

/// <summary>
/// <c>WorldGenerator.GetAshlandsHeight</c>, the paint map: BC10 paints the Ashlands ground here too (its <c>GetAshlandsHeight</c> postfix), because the Ashlands ground is also asked for without
/// <c>GetBiomeHeight</c> (Expand World Data for a biome with the Ashlands' ground, the minimap's lava). Priority High, so it runs BEFORE BetterOceans' lava map postfix (Normal), which then puts
/// its lava into the alpha: the paint first, then the lava, as in BC10. Same thread rules as <see cref="GroundPaintMapPatch"/>.
/// </summary>
[HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetAshlandsHeight))]
internal static class GroundPaintMapAshlandsPatch
{
    private static readonly GroundLatch Latch = new GroundLatch("paint map (Ashlands)");

    [HarmonyPriority(Priority.High)]
    private static void Postfix(WorldGenerator __instance, float wx, float wy, ref Color mask)
    {
        PaintMapData? data = PaintMapData.Current;
        if (data == null || data.Paint == null) return;
        try
        {
            if (__instance.m_world == null || __instance.m_world.m_menu) return;
            data.Apply(wx, wy, Heightmap.Biome.AshLands, ref mask, null);      // (the lava map's own postfix comes next)
        }
        catch (Exception ex)
        {
            Latch.Report(ex);
        }
    }
}
