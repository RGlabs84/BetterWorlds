using System;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Mountains.Core;

/// <summary>Vanilla's own biome thresholds, expressed on the FINAL height.</summary>
internal static class MountainBiomeRules
{
    /// <summary>Vanilla Mountain biome starts where the ground is above 80 m (base height 0.4 x 200).</summary>
    public const float MountainBiomeMeters = 80f;

    /// <summary>Vanilla Ocean biome ends at 4 m (base height 0.02 x 200).</summary>
    public const float OceanMeters = 4f;

    /// <summary>
    /// The land biome vanilla's own distance rules end with, for ground that is no longer Ocean: Black Forest past 5000 m from the centre, Meadows inside. A world laid
    /// out to its size scales that distance (<c>WorldGenerator.GetBiome</c>'s <c>5000.0</c>, by the layout ratio): it is <c>LayoutConstants.Current.BlackForestAllMin</c>, the
    /// number the layout's transpiler wrote into the game (5000 when the layout is not applied), as BetterLands' own copy of this rule uses. Read once per call, on a rare path.
    /// </summary>
    public static Heightmap.Biome LandFallback(float wx, float wz)
    {
        float limit = (float)LayoutConstants.Current.BlackForestAllMin;
        return (wx * wx + wz * wz) > limit * limit ? Heightmap.Biome.BlackForest : Heightmap.Biome.Meadows;
    }

    /// <summary>
    /// True when (wx, wz) is a corner of a 64 m terrain tile (x = 64*i - 32, z = 64*j - 32). <c>HeightmapBuilder.Build</c> asks
    /// <c>GetBiome</c> there and blends the four height functions of the answers across the tile; those answers only choose height
    /// functions, so they are always left as the natural biome (see BetterLands' LandsBiomeRules.IsTileCorner, which this mirrors).
    /// </summary>
    public static bool IsTileCorner(float wx, float wz)
        => ((wx + 32f) % 64f) == 0f && ((wz + 32f) % 64f) == 0f;
}

/// <summary>Reads the height WorldGenerator would report for a biome label at a point, through every patch (a struct so the call is allocation-free).</summary>
internal interface IHeightProbe
{
    float FinalHeight(Heightmap.Biome biome, float wx, float wz);
}

/// <summary>The last label this module CHANGED on the current thread (see BetterLands' LabelMemo; same idea, independent copy).</summary>
internal sealed class MountainLabelMemo
{
    [ThreadStatic] private static MountainLabelMemo? current;

    public float X, Z;
    public Heightmap.Biome Before, After;
    public bool Valid;

    public static MountainLabelMemo Current => current ??= new MountainLabelMemo();
    public static MountainLabelMemo? Peek => current;

    public void Set(float x, float z, Heightmap.Biome before, Heightmap.Biome after)
    {
        X = x; Z = z; Before = before; After = after; Valid = true;
    }
}

/// <summary>
/// The decisions of the Mountains worldgen patches as pure functions, so they can be tested without the game. A biome label is for
/// gameplay; it must never choose a height function: <see cref="RestoreLabelForHeight"/> undoes this module's change for the one
/// height call that follows <see cref="OnGetBiome"/>. It runs BEFORE the Lands prefix (priority First), so a label forced by Lands and
/// then replaced here is peeled off in reverse order.
/// </summary>
internal static class MountainLabeling
{
    /// <summary>The label this module wants at (wx, wz); <paramref name="label"/> is what the previous patch returned.</summary>
    public static Heightmap.Biome Resolve<TProbe>(ref TProbe probe, MountainSet set, float wx, float wz, Heightmap.Biome label)
        where TProbe : struct, IHeightProbe
    {
        if (set.IsEmpty) return label;
        if (MountainBiomeRules.IsTileCorner(wx, wz)) return label;
        if (!set.InCorridor(wx, wz)) return label;
        if (label == Heightmap.Biome.AshLands || label == Heightmap.Biome.DeepNorth) return label;

        float h = probe.FinalHeight(label, wx, wz);   // final height incl. the Lands profile and this range
        if (h >= MountainBiomeRules.MountainBiomeMeters) return Heightmap.Biome.Mountain;
        if (label == Heightmap.Biome.Ocean && h > MountainBiomeRules.OceanMeters) return MountainBiomeRules.LandFallback(wx, wz);
        return label;
    }

    public static Heightmap.Biome OnGetBiome<TProbe>(ref TProbe probe, MountainSet set, float wx, float wz, Heightmap.Biome label)
        where TProbe : struct, IHeightProbe
    {
        MountainLabelMemo memo = MountainLabelMemo.Current;
        memo.Valid = false;                    // the probe re-enters GetBiomeHeight: no stale entry may act on it
        // A pixel the player painted into biomemap.png is explicit: it wins over the Mountain label a range would force (BetterLands marks it, see PaintedBiome).
        if (PaintedBiome.Is(wx, wz)) return label;
        Heightmap.Biome result = Resolve(ref probe, set, wx, wz, label);
        if (result != label) memo.Set(wx, wz, label, result);
        return result;
    }

    public static void RestoreLabelForHeight(ref Heightmap.Biome biome, float wx, float wz)
    {
        MountainLabelMemo? memo = MountainLabelMemo.Peek;
        if (memo == null || !memo.Valid) return;
        if (memo.X == wx && memo.Z == wz && memo.After == biome) biome = memo.Before;
    }
}
