using System;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.BiomeHost;

namespace BetterWorlds.Lands.Core;

/// <summary>Biome thresholds that mirror vanilla's own rules, expressed on the FINAL height.</summary>
internal static class LandsBiomeRules
{
    /// <summary>Vanilla: Ocean biome &lt;=&gt; base height &lt;= 0.02 (x200 m). Land biomes keep existing under up to ~26 m of water.</summary>
    public const float OceanMeters = 4f;

    /// <summary>Vanilla: Mountain biome &lt;=&gt; base height &gt; 0.4 (x200 m).</summary>
    public const float MountainMeters = 80f;

    /// <summary>
    /// The land biome vanilla's own distance rules end with, for ground that is no longer Ocean: Black Forest past 5000 m from the centre, Meadows inside.
    /// The 5000 m is one of the distances a world laid out to its size scales (<c>WorldGenerator.GetBiome</c>'s <c>5000.0</c>, by the layout's ratio): it is
    /// <c>LayoutConstants.Current.BlackForestAllMin</c>, the very number the layout's transpiler wrote into the game (5000 for a vanilla-sized world and whenever
    /// the layout is not applied). Read once per call, on a rare path.
    /// </summary>
    public static Heightmap.Biome LandFallback(float wx, float wz)
    {
        float limit = (float)LayoutConstants.Current.BlackForestAllMin;
        return (wx * wx + wz * wz) > limit * limit ? Heightmap.Biome.BlackForest : Heightmap.Biome.Meadows;
    }

    /// <summary>
    /// True when (wx, wz) is a corner of a terrain tile. Vanilla tiles are 64 m wide (65 vertices, 1 m apart) and centred on multiples of
    /// 64, so <c>HeightmapBuilder.Build</c> asks <c>GetBiome</c> for the biome at x = 64*i - 32, z = 64*j - 32 and then blends the four
    /// height functions of those four biomes across the tile. Those four answers only choose HEIGHT functions, so BetterWorlds always lets
    /// them be the natural biome: a biome label we force can then never switch a height function, and the blend stays exactly vanilla.
    /// The coordinates are exact in float (small multiples of 32), so the test is exact; it is a measure-zero set of points that no
    /// gameplay system ever samples.
    /// </summary>
    public static bool IsTileCorner(float wx, float wz)
        => ((wx + 32f) % 64f) == 0f && ((wz + 32f) % 64f) == 0f;
}

/// <summary>Reads the height WorldGenerator would report for a biome label at a point, through every patch (a struct so the call is allocation-free).</summary>
internal interface IHeightProbe
{
    float FinalHeight(Heightmap.Biome biome, float wx, float wz);
}

/// <summary>
/// The last label this module CHANGED on the current thread. <c>GetBiome(x, z)</c> is always followed by
/// <c>GetBiomeHeight(label, x, z)</c> at the same position (WorldGenerator.GetHeight, the minimap, the biome grid, distant-terrain
/// vertices), so remembering "at (x, z) I turned Before into After" is all the prefix needs to hand the height function the label it
/// would have had without us. No position search, no extra noise evaluation, no allocation after the first call per thread.
/// A cache only: the answer for a given (label, x, z) does not depend on which thread asks.
/// </summary>
internal sealed class LabelMemo
{
    [ThreadStatic] private static LabelMemo? current;

    public float X, Z;
    public Heightmap.Biome Before, After;
    public bool Valid;

    public static LabelMemo Current => current ??= new LabelMemo();

    /// <summary>The memo of this thread if it has one (never allocates).</summary>
    public static LabelMemo? Peek => current;

    public void Set(float x, float z, Heightmap.Biome before, Heightmap.Biome after)
    {
        X = x; Z = z; Before = before; After = after; Valid = true;
    }
}

/// <summary>
/// The decisions of the Lands worldgen patches as pure functions of (state, position, label), so they can be tested without the game.
/// Every function is thread-safe: it reads the immutable <see cref="LandsWorldState"/> it is given and a thread-local memo.
///
/// Contract: a biome LABEL is for gameplay (spawns, vegetation, locations, the minimap); it must never choose a HEIGHT function.
///   * <see cref="OnGetBiome"/>  decides the label and remembers what it changed;
///   * <see cref="RestoreLabelForHeight"/> (GetBiomeHeight prefix) undoes exactly that change for the one call that follows it;
///   * tile-corner positions always get the natural label (<see cref="LandsBiomeRules.IsTileCorner"/>), which keeps the four-corner
///     height blend of <c>HeightmapBuilder.Build</c> identical to vanilla.
/// </summary>
internal static class LandsLabeling
{
    /// <summary>The <c>oceanLevel</c> argument WorldGenerator.GetBiome defaults to (base height; x200 = 4 m).</summary>
    public const float DefaultOceanLevel = 0.02f;

    /// <summary>The label BetterLands wants at (wx, wz). <paramref name="natural"/> is what the game returned before this patch.</summary>
    public static Heightmap.Biome Resolve<TProbe>(ref TProbe probe, LandsWorldState s, float wx, float wz, Heightmap.Biome natural, float oceanLevel = DefaultOceanLevel)
        where TProbe : struct, IHeightProbe
        => Resolve(ref probe, s, wx, wz, natural, out _, oceanLevel);

    /// <param name="painted">True when the label is a biomemap.png pixel (a player's paint or an imported map's opinion), as opposed to natural or elevation-derived.</param>
    public static Heightmap.Biome Resolve<TProbe>(ref TProbe probe, LandsWorldState s, float wx, float wz, Heightmap.Biome natural, out bool painted, float oceanLevel = DefaultOceanLevel)
        where TProbe : struct, IHeightProbe
        => Resolve(ref probe, s, wx, wz, natural, out painted, out _, oceanLevel);

    /// <param name="heightBearing">
    /// True when the label is a painted Expand World Data biome that brings its own heights (<see cref="LandsEwd.Heights"/>, a world created by 0.11.2 or later): the height call that follows must get THIS label, so
    /// EWD's GetBiomeHeight prefix and postfix apply its terrain and altitude modifiers, and at a tile corner it is returned instead of the natural label so the four-corner blend of the terrain tile blends them.
    /// Also true for every label over the heightmap of a world with Mountain or Mistlands Noise (<see cref="HeightmapKeys.LabelsReachHeights"/>): the noise follows the label, as in Better Continents.
    /// Every other painted label stays a label only (undone for the height call, natural at the corners), as before.
    /// </param>
    public static Heightmap.Biome Resolve<TProbe>(ref TProbe probe, LandsWorldState s, float wx, float wz, Heightmap.Biome natural, out bool painted, out bool heightBearing, float oceanLevel = DefaultOceanLevel)
        where TProbe : struct, IHeightProbe
    {
        painted = false;
        heightBearing = false;
        BiomeMapData? map = s.BiomeMap;
        HeightmapData? heights = s.Heights;
        // Mountain / Mistlands Noise (a world that applies the Better Continents terrain keys, Override All on): over the heightmap the height call gets the label of the point, as BC10's noise postfix
        // does (the heightmap replaces the height of every label there, so only the noise follows it), and the tile corners take it too, so the four-corner blend of a terrain tile blends the noise.
        bool labelsReach = heights != null && heights.Parameters.Keys.LabelsReachHeights && heights.Covers(wx, wz);
        if (LandsBiomeRules.IsTileCorner(wx, wz) && !labelsReach)
        {
            // the corners choose the height functions: natural, unless an EWD biome with its own heights is painted here
            if (map != null && s.Ewd != null)
            {
                BiomeMapData.Id cid = map.Lookup(wx, wz);
                if (BiomeMapData.IsEwd(cid))
                {
                    bool gatedHere = s.Ewd.IsGated(cid);
                    if (s.Ewd.Heights || gatedHere)
                    {
                        Heightmap.Biome eb = s.Ewd.BiomeOf(cid);
                        // a biome BiomeUpgrade gates is held back on explored ground and while the rivers are drawn (the biome mod must be inert there)
                        if (eb != Heightmap.Biome.None && !(gatedHere && BuBridge.IsLegacy(wx, wz))) { painted = true; heightBearing = true; return eb; }
                    }
                }
            }
            return natural;
        }
        heightBearing = labelsReach;

        // Heightmap Override All = false: the game's own biome heights are made over the heightmap's base height (BetterLands' base height hook), so the ground is the game's and the natural label already
        // follows the heightmap (the game's GetBiome reads that base height): labels as on the game's own terrain.
        bool imported = heights != null && heights.Covers(wx, wz) && !heights.Parameters.Keys.GameTerrain;

        if (map != null)
        {
            BiomeMapData.Id id = map.Lookup(wx, wz);
            if (id != BiomeMapData.Id.None)
            {
                // authoritative where it has an opinion (an EWD name EWD does not know has none: it falls through, as black does)
                Heightmap.Biome pb = s.BiomeOf(id);
                bool gated = pb != Heightmap.Biome.None && BiomeMapData.IsEwd(id) && s.Ewd != null && s.Ewd.IsGated(id);
                if (gated && BuBridge.IsLegacy(wx, wz)) pb = Heightmap.Biome.None;       // BiomeUpgrade's pin: this painted biome has no opinion on explored ground
                if (pb != Heightmap.Biome.None)
                {
                    painted = true;
                    heightBearing = labelsReach || (BiomeMapData.IsEwd(id) && s.Ewd != null && (s.Ewd.Heights || gated));
                    return pb;
                }
            }
        }

        if (!s.ModifiesHeights) return natural;
        if (natural == Heightmap.Biome.AshLands || natural == Heightmap.Biome.DeepNorth) return natural;
        // The terrain delta layer is LOCAL (only where somebody sculpted): with an identity profile and no imported map, a point it does not
        // touch keeps the natural label without evaluating any height. Sample is exactly 0 outside edited pixels.
        float delta = s.Delta != null ? s.Delta.Sample(wx, wz) : 0f;
        if (!imported && s.Profile.IsIdentity && delta == 0f) return natural;

        // Cheap exact early-out (no height evaluation): vanilla Ocean is base height <= 0.02 (x200 m = 4 m), so with the default ocean level
        // its height is at most 4 m, and a profile that cannot lift 4 m above the Ocean line cannot lift any of it (Apply is monotonic).
        // Inside a mountain corridor the Mountains module re-evaluates the label itself, with the range included.
        if (!imported && natural == Heightmap.Biome.Ocean && oceanLevel <= DefaultOceanLevel && s.Profile.KeepsVanillaOceanBelowLine && delta <= 0f) return natural;

        // The biome follows the FINAL elevation (profile + imported map + mountain ranges). The probe runs the whole height pipeline with
        // the natural label; that is the one unavoidable height evaluation of this path.
        float h = probe.FinalHeight(natural, wx, wz);
        if (h <= LandsBiomeRules.OceanMeters) return Heightmap.Biome.Ocean;

        if (h >= LandsBiomeRules.MountainMeters)
        {
            // Imported terrain defines the ground, so any land becomes Mountain above 80 m. With only an elevation profile the ground is
            // still vanilla-shaped, and some vanilla biomes (Mistlands plateaus reach well above 80 m) are legitimately high, so only the
            // biomes whose height follows the base height are promoted.
            if (imported || natural == Heightmap.Biome.Ocean || natural == Heightmap.Biome.Meadows || natural == Heightmap.Biome.BlackForest ||
                natural == Heightmap.Biome.Plains || natural == Heightmap.Biome.Swamp || natural == Heightmap.Biome.Mountain)
                return Heightmap.Biome.Mountain;
            return natural;
        }

        // Below the Mountain line: sea floor lifted out of the water becomes land; a mountain pulled down loses its label. A vanilla
        // Mountain can sit a few metres under 80 m (its height has noise on top of the base height that decides the biome), so without an
        // imported map only a profile that really lowers the Mountain line may take the label away.
        if (natural == Heightmap.Biome.Ocean) return LandsBiomeRules.LandFallback(wx, wz);
        if (natural == Heightmap.Biome.Mountain && (imported || s.Profile.LowersMountainLine || delta < -0.01f)) return LandsBiomeRules.LandFallback(wx, wz);
        return natural;
    }

    /// <summary>GetBiome postfix body: decides the label and records the change for the height call that follows.</summary>
    public static Heightmap.Biome OnGetBiome<TProbe>(ref TProbe probe, LandsWorldState s, float wx, float wz, Heightmap.Biome natural, float oceanLevel = DefaultOceanLevel)
        where TProbe : struct, IHeightProbe
    {
        LabelMemo memo = LabelMemo.Current;
        memo.Valid = false;                    // the probe below re-enters GetBiomeHeight: no stale entry may act on it
        Heightmap.Biome label = Resolve(ref probe, s, wx, wz, natural, out bool painted, out bool heightBearing, oceanLevel);
        if (label != natural && !heightBearing) memo.Set(wx, wz, natural, label);      // (an EWD biome with its own heights keeps its label for the height call)
        // Tell BetterMountains (which runs after this patch) that the label is a player's paint, so a mountain range does not override it.
        if (painted) PaintedBiome.Mark(wx, wz); else PaintedBiome.Clear();
        return label;
    }

    /// <summary>GetBiomeHeight prefix body: if <paramref name="biome"/> is the label this module put at exactly (wx, wz), hand back the one it replaced.</summary>
    public static void RestoreLabelForHeight(ref Heightmap.Biome biome, float wx, float wz)
    {
        LabelMemo? memo = LabelMemo.Peek;
        if (memo == null || !memo.Valid) return;
        if (memo.X == wx && memo.Z == wz && memo.After == biome) biome = memo.Before;
    }

    /// <summary>The terrain delta postfix body (runs after the Mountains module): the delta layer's metres at the point added to the final height.</summary>
    public static float ApplyDelta(LandsWorldState s, float wx, float wz, float height)
    {
        TerrainDeltaLayer? delta = s.Delta;
        return delta == null ? height : height + delta.Sample(wx, wz);
    }

    /// <summary>GetBiomeHeight postfix body: imported heightmap, then the elevation profile.</summary>
    public static float ApplyHeights(LandsWorldState s, float wx, float wz, float vanilla)
    {
        if (s.IsInert || !s.ModifiesHeights) return vanilla;
        float h = vanilla;
        HeightmapData? heights = s.Heights;
        if (heights != null && heights.TrySample(wx, wz, out float sampled)) h = sampled;
        return s.Profile.Apply(h);
    }
}
