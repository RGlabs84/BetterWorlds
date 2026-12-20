// Portions derived from Better Continents (BetterContinents.AltBiomeControl.cs: BeginRun, EndRun, ApplyPlanted, ResolvePoints, ApplyOverrides, CanAddModifier; BetterContinents.AltBiomePlanting.cs: ColourPlanting; LGPL-2.1, by Wubarrk).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace BetterWorlds.Director.Core.AltBiomes;

/// <summary>The numbers of one <see cref="AltBiome"/> that the random placement reads (and the overrides change for the length of a run).</summary>
internal struct AltBiomeParams
{
    public bool Enabled;
    public float Chance;
    public int Min, Max;
    public float MinDist;
    public int MinEdge, MaxEdge;
    public float MinH, MaxH;
    public float BelowX, AboveX, BelowY, AboveY;

    public static AltBiomeParams From(AltBiome a) => new AltBiomeParams
    {
        Enabled = a.m_enabled,
        Chance = a.m_chance,
        Min = a.m_minAmountSpawned,
        Max = a.m_maxAmountSpawned,
        MinDist = a.m_minDistanceFromCenter,
        MinEdge = a.m_minEdgeSize,
        MaxEdge = a.m_maxEdgeSize,
        MinH = a.m_minAvgHeight,
        MaxH = a.m_maxAvgHeight,
        BelowX = a.m_belowWorldX,
        AboveX = a.m_aboveWorldX,
        BelowY = a.m_belowWorldY,
        AboveY = a.m_aboveWorldY,
    };

    public readonly void ApplyTo(AltBiome a)
    {
        a.m_enabled = Enabled;
        a.m_chance = Chance;
        a.m_minAmountSpawned = Min;
        a.m_maxAmountSpawned = Max;
        a.m_minDistanceFromCenter = MinDist;
        a.m_minEdgeSize = MinEdge;
        a.m_maxEdgeSize = MaxEdge;
        a.m_minAvgHeight = MinH;
        a.m_maxAvgHeight = MaxH;
        a.m_belowWorldX = BelowX;
        a.m_aboveWorldX = AboveX;
        a.m_belowWorldY = BelowY;
        a.m_aboveWorldY = AboveY;
    }

    public readonly bool SameAs(AltBiomeParams o) =>
        Enabled == o.Enabled && Chance == o.Chance && Min == o.Min && Max == o.Max && MinDist == o.MinDist
        && MinEdge == o.MinEdge && MaxEdge == o.MaxEdge && MinH == o.MinH && MaxH == o.MaxH
        && BelowX == o.BelowX && AboveX == o.AboveX && BelowY == o.BelowY && AboveY == o.AboveY;
}

/// <summary>One alt biome a planting class asks for, already resolved against the game's alt-biome list, and whether the author forced it (<c>!Name</c>) past the content rules.</summary>
internal readonly struct PlantedAlt
{
    public readonly AltBiome Alt;
    public readonly bool Force;

    public PlantedAlt(AltBiome alt, bool force)
    {
        Alt = alt;
        Force = force;
    }
}

/// <summary>
/// The planting classes of a source resolved against the game's alt biomes: which <see cref="AltBiome"/>s each key plants, and which base biomes it takes over. Built by
/// <see cref="AltBiomePlacement.Resolve"/> when a world LOADS (the game's list is empty on the main menu), never when the files are read.
/// </summary>
internal sealed class PlantResolution
{
    private sealed class Resolved
    {
        public readonly List<PlantedAlt> Mods = new List<PlantedAlt>();
        public readonly bool[] Claims = new bool[16];
    }

    private readonly IAltBiomeSource source;
    private readonly Resolved?[] byKey;

    /// <summary>The number of alt biomes the game had when this was resolved (a different count means resolve again).</summary>
    public readonly int AltCount;

    internal PlantResolution(IAltBiomeSource source, Action<string, string>? warnOnce)
    {
        this.source = source;
        AltCount = AltBiomeList.m_altBiomes.Count;
        IReadOnlyList<AltClass> classes = source.Classes;
        byKey = new Resolved?[classes.Count];
        for (int i = 1; i < classes.Count; i++)
        {
            AltClass def = classes[i];
            if (def == null)
                continue;
            var rc = new Resolved();
            foreach (AltEntry entry in def.Entries)
            {
                List<AltBiome> matches = Match(entry.Pattern);
                if (matches.Count == 0)
                {
                    string known = string.Join(", ", AltBiomeList.m_altBiomes.Select(a => a.m_name));
                    warnOnce?.Invoke("unknown:" + entry.Pattern, $"Alt biomes: '{entry.Pattern}' in {def.Label} does not exist in this game, so it is not planted. Known alt biomes: {known}");
                    continue;
                }
                foreach (AltBiome m in matches)
                    if (!rc.Mods.Any(t => t.Alt == m))
                        rc.Mods.Add(new PlantedAlt(m, entry.Force));
            }
            for (int b = 1; b < (int)Heightmap.BiomeIndex.Count; b++)
            {
                Heightmap.Biome biome = ((Heightmap.BiomeIndex)b).ToBiome();
                // A class only takes over the base biomes its alt biomes can change. Disabled alt biomes and alt biomes of another base biome count only when forced.
                rc.Claims[b] = def.IsNone || rc.Mods.Any(t => t.Force || (t.Alt.m_enabled && (t.Alt.m_biome & biome) != 0));
            }
            if (!def.IsNone && !rc.Claims.Any(c => c))
                warnOnce?.Invoke("ineffective:" + i, $"Alt biomes: {def.Label} plants nothing: none of its alt biomes exist and are enabled. Its pixels are treated as unplanted.");
            byKey[i] = rc;
        }
    }

    /// <summary>The game's alt biomes whose <c>m_name</c> matches a legend name: exact (case-insensitive), or a pattern with <c>*</c> wildcards.</summary>
    internal static List<AltBiome> Match(string pattern)
    {
        List<AltBiome> all = AltBiomeList.m_altBiomes;
        pattern = (pattern ?? "").Trim();
        var result = new List<AltBiome>();
        if (AltBiomeOptions.IsPattern(pattern))
        {
            foreach (AltBiome a in all)
                if (!string.IsNullOrEmpty(a.m_name) && AltBiomeOptions.GlobMatches(pattern, a.m_name))
                    result.Add(a);
        }
        else
        {
            foreach (AltBiome a in all)
                if (string.Equals(a.m_name, pattern, StringComparison.OrdinalIgnoreCase))
                    result.Add(a);
        }
        return result;
    }

    /// <summary>Whether a key takes over land of this base biome (the index of <see cref="Heightmap.BiomeIndex"/>).</summary>
    public bool Claims(int key, int biomeIndex)
    {
        if (key <= 0 || key >= byKey.Length || byKey[key] is not { } rc)
            return false;
        return biomeIndex > 0 && biomeIndex < rc.Claims.Length && rc.Claims[biomeIndex];
    }

    public bool Claims(int key, Heightmap.Biome biome)
    {
        int index;
        try
        {
            index = (int)biome.ToBiomeIndex();
        }
        catch (NotImplementedException)
        {
            return false;
        }
        return Claims(key, index);
    }

    /// <summary>What to plant for a key. Empty for <c>none</c> (a protected region: no alt biome, random or planted) and for a key that resolved to nothing.</summary>
    public IReadOnlyList<PlantedAlt> Alts(int key)
    {
        if (key <= 0 || key >= byKey.Length || byKey[key] is not { } rc || source.Classes[key].IsNone)
            return Array.Empty<PlantedAlt>();
        return rc.Mods;
    }

    /// <summary>Short text for a key, for reports.</summary>
    public string Describe(int key)
    {
        IReadOnlyList<AltClass> classes = source.Classes;
        if (key <= 0 || key >= classes.Count)
            return $"key {key}";
        AltClass def = classes[key];
        if (!def.IsPoint)
            return def.Label;
        foreach (AltPoint p in source.Points)
            if (p.Key == key)
                return $"point at {p.X.ToString("0.#", CultureInfo.InvariantCulture)}, {p.Z.ToString("0.#", CultureInfo.InvariantCulture)} [{def.Names}]";
        return def.Label;
    }

    /// <summary>What each key resolved to, for the report.</summary>
    public string DescribeResolution(int key)
    {
        IReadOnlyList<AltClass> classes = source.Classes;
        if (key <= 0 || key >= classes.Count)
            return "";
        if (classes[key].IsNone)
            return "none";
        if (key >= byKey.Length || byKey[key] is not { } rc || rc.Mods.Count == 0)
            return "(nothing resolves)";
        return string.Join(", ", rc.Mods.Select(t => (t.Force ? "!" : "") + t.Alt.m_name));
    }
}

/// <summary>One placement run: the state between the <c>GenerateAltBiomes</c> prefix and its postfix (or finalizer).</summary>
internal sealed class AltBiomeRun
{
    /// <summary>False: the game's random placement is skipped (mode Off or PlantedOnly).</summary>
    public bool RunGame = true;
    /// <summary>The split-out regions were hidden from the game's lists and must be put back.</summary>
    public bool RestoreOrderAfter;
    public readonly List<KeyValuePair<AltBiome, AltBiomeParams>> Changed = new List<KeyValuePair<AltBiome, AltBiomeParams>>();
    public AltBiomeWorldData Data = null!;
    public GridState State = null!;

    public void RestoreOverrides()
    {
        foreach (KeyValuePair<AltBiome, AltBiomeParams> kv in Changed)
            kv.Value.ApplyTo(kv.Key);
        Changed.Clear();
    }
}

/// <summary>What <c>BiomeSector.CanAddModifier</c> consults while the game's random placement runs.</summary>
internal sealed class RunContext
{
    public AltBiomeWorldData Data = null!;
    public HashSet<BiomeSector> Excluded = new HashSet<BiomeSector>();
    public bool Custom;
    public float MinThickness;
    public bool MeanHeight;
    public bool FixNeighbours;
}

/// <summary>
/// The placement around the game's <c>GenerateAltBiomes</c>: the planted alt biomes first (applied with the game's own <c>AddModifier</c> BEFORE the random placement, so they count
/// toward every alt biome's <c>m_minAmountSpawned</c> / <c>m_maxAmountSpawned</c>), then the game's random placement under the world's options on the unplanted regions only, the modes,
/// the overrides (put back after the run, also after an exception), the placement seed, and the <c>CanAddModifier</c> replacement used when an eligibility option is on.
/// </summary>
internal static class AltBiomePlacement
{
    /// <summary>The planting the placement consults while a run is on; null outside a run.</summary>
    private static volatile RunContext? context;

    /// <summary>True from <see cref="BeginRun"/> to <see cref="EndRun"/> (the placement seed is only replaced inside a run).</summary>
    private static volatile bool inRun;
    private static AltBiomeOptions runOptions = AltBiomeOptions.Default;

    internal static RunContext? Context => context;

    // ---------------------------------------------------------------------------------------------------------------------------------- resolve

    /// <summary>
    /// The planting classes resolved against the game's alt biomes (cached per published planting, resolved again when the game's list changed). Main thread, at
    /// <c>VerifyBiomeData</c> (and <c>GenerateSectors</c> for a rebuild), never earlier.
    /// </summary>
    internal static PlantResolution? Resolve(PlantingSnapshot snap)
    {
        IAltBiomeSource? source = snap.Source;
        if (source == null || source.Classes.Count <= 1)
            return null;
        PlantResolution? cached = snap.Resolution;
        if (cached != null && cached.AltCount == AltBiomeList.m_altBiomes.Count)
            return cached;
        var resolved = new PlantResolution(source, AltBiomeEngine.WarnOnce);
        snap.Resolution = resolved;
        return resolved;
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- run

    internal static AltBiomeRun BeginRun(AltBiomeWorldData data, PlantingSnapshot snap)
    {
        var run = new AltBiomeRun { Data = data };
        GridState state = AltBiomeRegions.StateOf(data);
        run.State = state;
        context = null;
        runOptions = snap.Options;
        inRun = true;
        state.RunMode = snap.Options.Mode;
        // The game never clears these, so a second run (its own `genloc alt`, or a rebuild in place) would stack a second set of modifiers on top of the first and count the
        // first set toward every limit.
        ClearAssignments(data);
        // The game shuffles each biome's region list in place, so a second run would start from the first run's permutation. Restoring the creation order makes every run equal
        // to the one a fresh world load performs.
        RestoreCreationOrder(data);
        state.Vanilla.Clear();
        state.Effective.Clear();
        state.Notes.Clear();
        state.PlantedSectors.Clear();
        state.Pinned.Clear();
        state.HashesDone = false;
        foreach (AltBiome alt in AltBiomeList.m_altBiomes)
            state.Vanilla[alt] = AltBiomeParams.From(alt);
        if (snap.Options.Mode == AltBiomeMode.Off)
        {
            run.RunGame = false;
            return run;
        }
        PlantResolution? plan = Resolve(snap);
        if (plan != null && snap.HasPlanting)
        {
            try
            {
                ResolvePoints(data, snap, plan, state);
                ApplyPlanted(data, plan, state);
            }
            catch (Exception e)
            {
                // Carry on, loudly (decision A4.1/4): a planting that failed leaves no half-planted regions; the game's random placement still runs.
                ClearAssignments(data);
                state.PlantedSectors.Clear();
                state.Pinned.Clear();
                AltBiomeEngine.Fail("planting the alt biomes", e);
            }
        }
        if (snap.Options.Mode == AltBiomeMode.PlantedOnly)
        {
            run.RunGame = false;
            return run;
        }
        var ctx = new RunContext
        {
            Data = data,
            Custom = snap.Options.FixNeighbourCheck || snap.Options.MeanSectorHeight || snap.Options.MinSectorThickness > 0f,
            MinThickness = snap.Options.MinSectorThickness,
            MeanHeight = snap.Options.MeanSectorHeight,
            FixNeighbours = snap.Options.FixNeighbourCheck,
        };
        if (state.PlantedSectors.Count > 0)
        {
            // Split-out regions are not in the game's partition: hiding them makes the game shuffle exactly the lists it would have shuffled without planting, so random placement
            // elsewhere stays what it would have been. Reused and point-planted regions stay in the lists and are refused by the CanAddModifier gate instead.
            if (state.SplitOut.Count > 0)
            {
                foreach (BiomeTypeInfo type in data.Biomes.Values)
                    type.Sectors.RemoveAll(state.SplitOut.Contains);
                run.RestoreOrderAfter = true;
            }
            ctx.Excluded.UnionWith(state.PlantedSectors);
        }
        context = ctx;
        ApplyOverrides(run, snap, data);
        return run;
    }

    internal static void EndRun(AltBiomeWorldData data, AltBiomeRun run)
    {
        context = null;
        inRun = false;
        run.RestoreOverrides();
        if (run.RestoreOrderAfter)
            RestoreCreationOrder(data);
        run.State.HashesDone = false;
    }

    /// <summary>The finalizer's cleanup: the game threw inside its placement.</summary>
    internal static void AbortRun(AltBiomeWorldData data, AltBiomeRun? run)
    {
        context = null;
        inRun = false;
        if (run == null)
            return;
        run.RestoreOverrides();
        if (run.RestoreOrderAfter)
            RestoreCreationOrder(data);
    }

    internal static void ClearAssignments(AltBiomeWorldData data)
    {
        foreach (AltBiome alt in AltBiomeList.m_altBiomes)
            alt.Sectors.Clear();
        foreach (BiomeSector s in data.Sectors)
            s.AltBiomes.Clear();
    }

    internal static void RestoreCreationOrder(AltBiomeWorldData data)
    {
        var byType = new Dictionary<BiomeTypeInfo, List<BiomeSector>>();
        foreach (BiomeSector s in data.Sectors)
        {
            if (!byType.TryGetValue(s.BiomeType, out List<BiomeSector>? list))
                byType[s.BiomeType] = list = new List<BiomeSector>();
            list.Add(s);
        }
        foreach (BiomeTypeInfo type in data.Biomes.Values)
        {
            type.Sectors.Clear();
            if (byType.TryGetValue(type, out List<BiomeSector>? list))
                type.Sectors.AddRange(list);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- planting

    /// <summary>Point plants apply to the whole region under their position, after splitting: they can add to a planted region or claim an unplanted one.</summary>
    private static void ResolvePoints(AltBiomeWorldData data, PlantingSnapshot snap, PlantResolution plan, GridState state)
    {
        foreach (AltPoint p in snap.Source!.Points)
        {
            string where = $"{p.X.ToString("0", CultureInfo.InvariantCulture)}, {p.Z.ToString("0", CultureInfo.InvariantCulture)}";
            LayoutGridSpec grid = LayoutGrid.Current;
            int gx = grid.WorldToCell(p.X);
            int gy = grid.WorldToCell(p.Z);
            if (gx < 0 || gy < 0 || gx >= data.Size || gy >= data.Size || data.PointHeights[gx, gy] == -1000f)
            {
                AltBiomeEngine.WarnOnce("pointout:" + where, $"Alt biomes: the point plant at {where} ({plan.Describe(p.Key)}) is outside the sampled world; it is ignored.");
                continue;
            }
            BiomeSector sector = data.PointSectors[gx, gy];
            if (sector == null)
                continue;
            if (!plan.Claims(p.Key, sector.Biome))
            {
                AltBiomeEngine.WarnOnce("point:" + where, $"Alt biomes: the point plant at {where} ({plan.Describe(p.Key)}) lands on {sector.Biome}, which none of its alt biomes can change; it is ignored.");
                continue;
            }
            if (AltBiomeRegions.IsGlobal(sector.Biome) && !state.PartitionKeys.ContainsKey(sector))
                AltBiomeEngine.WarnOnce("pointglobal:" + where, $"Alt biomes: the point plant at {where} ({plan.Describe(p.Key)}) lands on {sector.Biome}, which the game treats as ONE world-wide region: it applies to all unplanted {sector.Biome}. Paint the area instead to plant only part of it.");
            if (!state.Pinned.TryGetValue(sector, out List<int>? list))
                state.Pinned[sector] = list = new List<int>();
            if (!list.Contains(p.Key))
                list.Add(p.Key);
        }
    }

    private static AltBiome? FindIncompatible(BiomeSector sector, AltBiome mod)
    {
        foreach (AltBiome a in sector.AltBiomes)
        {
            if ((a.m_incompatibleAltBiomes?.Contains(mod.m_name) ?? false) || (mod.m_incompatibleAltBiomes?.Contains(a.m_name) ?? false))
                return a;
        }
        return null;
    }

    /// <summary>
    /// Planting ignores every OCCURRENCE rule of the game (edge size, distance from the centre, average height, world position, neighbours, chance): the author has chosen the
    /// place. It keeps the three CONTENT rules by default - disabled, not one of this alt biome's base biomes, incompatible with one already on the region - because breaking those
    /// is almost always a mistake; <c>!Name</c> in the legend overrides all three.
    /// </summary>
    private static void ApplyPlanted(AltBiomeWorldData data, PlantResolution plan, GridState state)
    {
        int applied = 0, protectedRegions = 0, mismatched = 0, refused = 0;
        foreach (BiomeSector s in data.Sectors)
        {
            int colourKey = state.PartitionKeys.TryGetValue(s, out int k) ? k : 0;
            state.Pinned.TryGetValue(s, out List<int>? pointKeys);
            if (colourKey == 0 && pointKeys == null)
                continue;
            state.PlantedSectors.Add(s);
            bool anything = false;

            void Plant(int key)
            {
                IReadOnlyList<PlantedAlt> mods = plan.Alts(key);
                if (mods.Count == 0)
                    return;
                anything = true;
                foreach (PlantedAlt entry in mods)
                {
                    AltBiome mod = entry.Alt;
                    if (s.AltBiomes.Contains(mod))
                        continue;
                    if (!entry.Force)
                    {
                        if (!mod.m_enabled)
                        {
                            refused++;
                            AltBiomeEngine.WarnOnce($"disabled:{mod.m_name}", $"Alt biomes: '{mod.m_name}' ({plan.Describe(key)}) is disabled in this game and is not planted; write !{mod.m_name} to force it.");
                            continue;
                        }
                        if ((mod.m_biome & s.Biome) == 0)
                        {
                            mismatched++;
                            continue;
                        }
                        AltBiome? clash = FindIncompatible(s, mod);
                        if (clash != null)
                        {
                            refused++;
                            AltBiomeEngine.WarnOnce($"clash:{mod.m_name}:{clash.m_name}",
                                $"Alt biomes: '{mod.m_name}' ({plan.Describe(key)}) is incompatible with '{clash.m_name}' already on the same region, so it is not planted there; write !{mod.m_name} to force it.");
                            continue;
                        }
                    }
                    s.AddModifier(mod);
                    applied++;
                }
            }

            if (colourKey != 0)
                Plant(colourKey);
            if (pointKeys != null)
                foreach (int key in pointKeys)
                    Plant(key);
            if (!anything)
                protectedRegions++;
        }
        state.Notes.Add($"planted: {state.PlantedSectors.Count} region(s), {applied} alt biome(s) applied, {protectedRegions} protected (none), {mismatched} skipped for the base biome, {refused} refused (disabled or incompatible)");
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- overrides

    /// <summary>The factors of the options on this grid: what the null (auto) fields come to.</summary>
    internal readonly struct Scales
    {
        public readonly double Ratio;
        public readonly float Cell, Region, Distance, Amount;

        public Scales(AltBiomeOptions options, double ratio, float cell)
        {
            Ratio = ratio;
            Cell = cell;
            Region = options.EffectiveRegionSizeScale(ratio, cell);
            Distance = options.EffectiveDistanceScale(ratio);
            Amount = options.EffectiveAmountScale(ratio);
        }
    }

    /// <summary>The layout's ratio (what the transpilers were patched for; 1 when the layout group is off) the auto scales follow. The offline tests can replace it.</summary>
    internal static double RatioOverride = double.NaN;

    internal static double LayoutRatio() => double.IsNaN(RatioOverride) ? LayoutConstants.Current.Ratio : RatioOverride;

    /// <summary>The cell of this grid in metres, as the (patched) game maps it.</summary>
    internal static float CellMetres(AltBiomeWorldData data) =>
        data.Size > 1 ? LayoutGrid.Current.CellToWorld(1f) - LayoutGrid.Current.CellToWorld(0f) : 12f;

    internal static Scales ScalesFor(AltBiomeOptions options, AltBiomeWorldData data) => new Scales(options, LayoutRatio(), CellMetres(data));

    /// <summary>
    /// The values the random placement runs with, put on the <see cref="AltBiome"/> objects for the duration of the run (and put back after): multipliers, auto scales, then the
    /// per-name overrides, which replace the multiplied value. Distances and the four world bounds follow the distance scale; the region-size window follows the region scale.
    /// </summary>
    private static void ApplyOverrides(AltBiomeRun run, PlantingSnapshot snap, AltBiomeWorldData data)
    {
        AltBiomeOptions s = snap.Options;
        GridState state = run.State;
        Scales sc = ScalesFor(s, data);
        foreach (AltBiome alt in AltBiomeList.m_altBiomes)
        {
            AltBiomeParams orig = state.Vanilla.TryGetValue(alt, out AltBiomeParams v) ? v : AltBiomeParams.From(alt);
            AltOverride? o = s.Resolve(alt.m_name ?? "");
            AltBiomeParams eff = orig;
            eff.Enabled = o?.Enabled ?? orig.Enabled;
            eff.Chance = o?.Chance ?? Mathf.Clamp01(orig.Chance * s.ChanceMultiplier);
            float amount = s.AmountMultiplier * sc.Amount;
            eff.Min = o?.Min ?? Mathf.RoundToInt(orig.Min * amount);
            eff.Max = o?.Max ?? Mathf.RoundToInt(orig.Max * amount);
            if (eff.Max < eff.Min)
                eff.Max = eff.Min;
            eff.MinDist = o?.MinDist ?? orig.MinDist * sc.Distance;
            eff.MinEdge = o?.MinEdge ?? Mathf.RoundToInt(orig.MinEdge * sc.Region);
            eff.MaxEdge = o?.MaxEdge ?? Mathf.RoundToInt(orig.MaxEdge * sc.Region);
            eff.MinH = o?.MinHeight ?? orig.MinH;
            eff.MaxH = o?.MaxHeight ?? orig.MaxH;
            if (o?.IgnoreBounds ?? false)
            {
                eff.BelowX = eff.AboveX = eff.BelowY = eff.AboveY = 0f;
            }
            else
            {
                // World bounds are coordinates measured from the centre, so they scale with distances.
                eff.BelowX = orig.BelowX * sc.Distance;
                eff.AboveX = orig.AboveX * sc.Distance;
                eff.BelowY = orig.BelowY * sc.Distance;
                eff.AboveY = orig.AboveY * sc.Distance;
            }
            // A disabled entry must not make the game warn that it placed fewer than its minimum.
            if (!eff.Enabled)
                eff.Min = 0;
            state.Effective[alt] = eff;
            if (!eff.SameAs(orig))
            {
                run.Changed.Add(new KeyValuePair<AltBiome, AltBiomeParams>(alt, orig));
                eff.ApplyTo(alt);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- seed

    /// <summary>Replaces the game's <c>WorldGenerator.GetSeed()</c> inside <c>GenerateAltBiomes</c> (transpiler): the world seed unless the options fix a placement seed.</summary>
    public static int PlacementSeed(WorldGenerator worldGenerator)
    {
        if (inRun && runOptions.UseFixedSeed)
            return runOptions.Seed;
        return worldGenerator.GetSeed();
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- CanAddModifier

    /// <summary>The <c>CanAddModifier</c> prefix's decision: null runs the game's own test.</summary>
    internal static bool? CanAddModifierOverride(BiomeSector sector, AltBiome modifier)
    {
        RunContext? ctx = context;
        if (ctx == null)
            return null;
        if (ctx.Excluded.Count > 0 && ctx.Excluded.Contains(sector))
            return false;
        if (!ctx.Custom)
            return null;
        return CanAdd(ctx, sector, modifier);
    }

    /// <summary>
    /// Replacement for <c>BiomeSector.CanAddModifier</c> when an eligibility option is on. With every option off this is the game's test (BiomeSector.cs:96-179), including its
    /// neighbour bug. The offline harness compares the two on every region and alt biome of a grid.
    /// </summary>
    internal static bool CanAdd(RunContext ctx, BiomeSector sector, AltBiome modifier)
    {
        SectorFacts? facts = ctx.MinThickness > 0f || ctx.MeanHeight ? AltBiomeRegions.FactsOf(ctx.Data, sector) : null;
        if (ctx.MinThickness > 0f && facts!.Thickness(sector) < ctx.MinThickness)
            return false;
        if (sector.DistanceFromCenter < modifier.m_minDistanceFromCenter)
            return false;
        if (sector.EdgeCount < modifier.m_minEdgeSize)
            return false;
        if (sector.EdgeCount >= modifier.m_maxEdgeSize)
            return false;
        float height = ctx.MeanHeight ? facts!.MeanHeight : sector.HeightAvg;
        if (height < modifier.m_minAvgHeight || height >= modifier.m_maxAvgHeight)
            return false;
        if ((modifier.m_aboveWorldX != 0f && sector.Center.x < modifier.m_aboveWorldX) || (modifier.m_belowWorldX != 0f && sector.Center.x > modifier.m_belowWorldX)
            || (modifier.m_aboveWorldY != 0f && sector.Center.y < modifier.m_aboveWorldY) || (modifier.m_belowWorldY != 0f && sector.Center.y > modifier.m_belowWorldY))
            return false;
        foreach (AltBiome existing in sector.AltBiomes)
            foreach (string incompatible in existing.m_incompatibleAltBiomes)
                if (incompatible == modifier.m_name)
                    return false;
        foreach (string incompatible in modifier.m_incompatibleAltBiomes)
            foreach (AltBiome existing in sector.AltBiomes)
                if (existing.m_name == incompatible)
                    return false;
        return ctx.FixNeighbours ? NeighboursOk(sector, modifier) : VanillaNeighboursOk(sector, modifier);
    }

    /// <summary>The game's neighbour test, verbatim: index 0 is None and HasFlag(None) is always true, so any require mask fails; the comparison then casts the index, not the flag, so only Meadows (1) and Swamp (2) match.</summary>
    internal static bool VanillaNeighboursOk(BiomeSector sector, AltBiome modifier)
    {
        if (modifier.m_requireNeighbor != 0)
        {
            for (int i = 0; i < 10; i++)
            {
                if (!modifier.m_requireNeighbor.HasFlag(((Heightmap.BiomeIndex)i).ToBiome()))
                    continue;
                bool found = false;
                foreach (BiomeSector n in sector.Neighbors)
                {
                    if (n.Biome == (Heightmap.Biome)i)
                    {
                        found = true;
                        break;
                    }
                }
                if (!found)
                    return false;
            }
        }
        if (modifier.m_notNeighbor != 0)
        {
            for (int j = 0; j < 10; j++)
            {
                if (!modifier.m_notNeighbor.HasFlag(((Heightmap.BiomeIndex)j).ToBiome()))
                    continue;
                foreach (BiomeSector n in sector.Neighbors)
                    if (n.Biome == (Heightmap.Biome)j)
                        return false;
            }
        }
        return true;
    }

    private static readonly Heightmap.Biome[] NineBiomes =
    {
        Heightmap.Biome.Meadows, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain, Heightmap.Biome.BlackForest, Heightmap.Biome.Plains,
        Heightmap.Biome.AshLands, Heightmap.Biome.DeepNorth, Heightmap.Biome.Ocean, Heightmap.Biome.Mistlands,
    };

    /// <summary>What the game's loop evidently means: every biome in <c>m_requireNeighbor</c> must border the region, and no biome in <c>m_notNeighbor</c> may.</summary>
    internal static bool NeighboursOk(BiomeSector sector, AltBiome modifier)
    {
        foreach (Heightmap.Biome biome in NineBiomes)
        {
            if ((modifier.m_requireNeighbor & biome) != 0 && !sector.Neighbors.Any(n => n.Biome == biome))
                return false;
            if ((modifier.m_notNeighbor & biome) != 0 && sector.Neighbors.Any(n => n.Biome == biome))
                return false;
        }
        return true;
    }
}
