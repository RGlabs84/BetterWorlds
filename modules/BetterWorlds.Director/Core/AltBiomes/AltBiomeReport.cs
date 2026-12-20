// Portions derived from Better Continents (BetterContinents.AltBiomeReport.cs and AltBiomeCommands.cs, LGPL-2.1, by Wubarrk): the report and the bw_altbiomes command.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace BetterWorlds.Director.Core.AltBiomes;

/// <summary>
/// What the alt-biome pipeline produced for this world, for map authors and server owners: the lines in the log at world load and after a rebuild, the Utilities tab's section and the
/// <c>bw_altbiomes</c> console command. Better Continents' other <c>bc ab</c> words (info, the map pins, the PNG export, rebuild and the edits of altbiomes.json) are in <see cref="AltBiomeWords"/>.
/// </summary>
public static class AltBiomeReport
{
    private static readonly Heightmap.Biome[] RealBiomes =
    {
        Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain, Heightmap.Biome.Plains,
        Heightmap.Biome.Mistlands, Heightmap.Biome.AshLands, Heightmap.Biome.DeepNorth, Heightmap.Biome.Ocean,
    };

    /// <summary><c>Heightmap.Biome</c> is not a [Flags] enum, so ToString() prints a number for a combined mask.</summary>
    public static string BiomeMask(Heightmap.Biome mask)
    {
        if (mask == Heightmap.Biome.None)
            return "None";
        List<string> names = RealBiomes.Where(b => (mask & b) != 0).Select(b => b.ToString()).ToList();
        return names.Count == 0 ? ((int)mask).ToString(CultureInfo.InvariantCulture) : string.Join("|", names);
    }

    private static string F(float v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    internal static AltBiomeWorldData? LiveData()
    {
        try
        {
            AltBiomeWorldData? data = ZNet.World?.m_biomeData ?? WorldGenerator.instance?.m_world?.m_biomeData;
            return data != null && data.IsReady ? data : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static AltBiomeParams Params(GridState state, AltBiome alt) =>
        state.Effective.TryGetValue(alt, out AltBiomeParams eff) ? eff : state.Vanilla.TryGetValue(alt, out AltBiomeParams van) ? van : AltBiomeParams.From(alt);

    internal static bool IsPlanted(GridState state, BiomeSector sector) => state.PlantedSectors.Contains(sector);

    // ---------------------------------------------------------------------------------------------------------------------------------- summary

    /// <summary>The report of one grid: the engine's state, the options, the grid, the regions per biome, and why each alt biome did or did not place at random.</summary>
    internal static List<string> Summary(AltBiomeWorldData data, bool detailed, string reason)
    {
        var lines = new List<string>();
        GridState state = AltBiomeRegions.StateOf(data);
        Dictionary<BiomeSector, SectorFacts> facts = AltBiomeRegions.EnsureFacts(data);
        PlantingSnapshot snap = AltBiomeEngine.Snapshot;
        AltBiomeOptions o = snap.Options;
        float cell = AltBiomePlacement.CellMetres(data);
        AltBiomePlacement.Scales sc = AltBiomePlacement.ScalesFor(o, data);
        int plantedRegions = data.Sectors.Count(s => IsPlanted(state, s));
        int withAlt = data.Sectors.Count(x => x.AltBiomes.Count > 0);
        int plantedWithAlt = data.Sectors.Count(x => x.AltBiomes.Count > 0 && IsPlanted(state, x));
        float cutoff = AltBiomeEngine.CurrentCutoff(snap);
        lines.Add($"Alt biomes ({reason}): engine {(AltBiomeEngine.Active ? "on" : "off")}, mode {o.Mode}, placement seed {o.SeedText}, grid {data.Size} x {F(cell)} m{(cutoff > 0f ? $" sampled to {F(cutoff)} m (Grid WorldEdge)" : "")}, {data.Sectors.Count} regions, "
                  + $"{withAlt} with alt biomes ({plantedWithAlt} planted, {withAlt - plantedWithAlt} random), {plantedRegions} planted region(s)");
        if (AltBiomeEngine.LastFailure != null)
            lines.Add("Alt biomes: !! " + AltBiomeEngine.LastFailure);
        lines.Add($"Alt biomes: random rules: region size x{sc.Region.ToString("0.###", CultureInfo.InvariantCulture)}{(o.RegionSizeScale.HasValue ? "" : " (auto)")}, distance x{sc.Distance.ToString("0.###", CultureInfo.InvariantCulture)}{(o.DistanceScale.HasValue ? "" : " (auto)")}, "
                  + $"counts x{(o.AmountMultiplier * sc.Amount).ToString("0.###", CultureInfo.InvariantCulture)}, chance x{o.ChanceMultiplier.ToString("0.###", CultureInfo.InvariantCulture)} (layout x{sc.Ratio.ToString("0.###", CultureInfo.InvariantCulture)})");
        if (!state.HashesDone)
            AltBiomeEngine.ComputeHashes(data);
        lines.Add($"Alt biomes: hashes grid {state.GridHash:x8}, assignment {state.AssignmentHash:x8}");
        if (snap.Source != null && snap.HasPlanting)
            lines.Add("Alt biomes: planting " + (o.Mode == AltBiomeMode.Off ? "is switched OFF with the rest of the alt biomes (mode Off)" : state.PartitionSummary != "" ? state.PartitionSummary : "uses the game's own regions (point plants only)") + ": " + snap.Source.Describe());

        var absent = new List<string>();
        foreach (Heightmap.Biome biome in RealBiomes)
        {
            List<BiomeSector> sectors = data.Sectors.Where(x => x.Biome == biome).ToList();
            int area = sectors.Sum(x => facts.TryGetValue(x, out SectorFacts? f) ? f.Area : 0);
            if (area == 0)
            {
                absent.Add(biome.ToString());
                continue;
            }
            if (AltBiomeRegions.IsGlobal(biome) && sectors.Count(s => !state.SplitOut.Contains(s)) == 1)
            {
                BiomeSector one = sectors.First(s => !state.SplitOut.Contains(s));
                lines.Add($"Alt biomes: {biome}: one world-wide region, border {one.EdgeCount}, centre ({F(one.Center.x)}, {F(one.Center.y)}){(sectors.Count > 1 ? $", {sectors.Count - 1} planted split(s)" : "")}");
                continue;
            }
            int tiny = sectors.Count(x => x.EdgeCount < 20);
            int thin = sectors.Count(x => x.EdgeCount >= 20 && facts.TryGetValue(x, out SectorFacts? f) && f.Thickness(x) < 1.5f);
            int maxEdge = sectors.Count > 0 ? sectors.Max(x => x.EdgeCount) : 0;
            int biomeWithAlt = sectors.Count(x => x.AltBiomes.Count > 0);
            int planted = sectors.Count(x => IsPlanted(state, x));
            lines.Add($"Alt biomes: {biome}: {sectors.Count} regions ({tiny} tiny < 20 border cells, {thin} sliver-thin), largest border {maxEdge}, {biomeWithAlt} with alt biomes" + (planted > 0 ? $", {planted} planted" : ""));
        }
        if (absent.Count > 0)
            lines.Add($"Alt biomes: absent from this world: {string.Join(", ", absent)} (their alt biomes cannot place)");

        int placements = AltBiomeList.m_altBiomes.Sum(a => a.Sectors.Count);
        lines.Add($"Alt biomes: {placements} placement(s) in {withAlt} region(s)" + (o.Mode == AltBiomeMode.Off ? " - alt biomes are OFF for this world" : ""));
        foreach (AltBiome alt in AltBiomeList.m_altBiomes)
            lines.Add("  " + AnalyzeAlt(data, state, facts, alt));
        lines.AddRange(state.Notes.Select(n => "Alt biomes: " + n));
        List<string> unknown = o.Overrides.Keys.Where(k => k != AltBiomeOptions.Wildcard
                                                           && (AltBiomeOptions.IsPattern(k) ? !AltBiomeList.m_altBiomes.Any(a => AltBiomeOptions.GlobMatches(k, a.m_name ?? ""))
                                                               : !AltBiomeList.m_altBiomes.Any(a => string.Equals(a.m_name, k, StringComparison.OrdinalIgnoreCase)))).ToList();
        if (unknown.Count > 0)
            lines.Add($"Alt biomes: overrides name no loaded alt biome: {string.Join(", ", unknown)}");
        if (detailed)
        {
            lines.Add("Alt biomes: regions with alt biomes:");
            lines.AddRange(ListSectors(data, "", 200).Select(l => "  " + l));
        }
        return lines;
    }

    /// <summary>One line per planting class (what it resolved to and how much land it took over), then one line per planted region with the alt biomes it carries.</summary>
    internal static List<string> PlantedLines(AltBiomeWorldData data, int limit)
    {
        var lines = new List<string>();
        PlantingSnapshot snap = AltBiomeEngine.Snapshot;
        if (snap.Source == null || !snap.HasPlanting || snap.Options.Mode == AltBiomeMode.Off)
            return lines;
        GridState state = AltBiomeRegions.StateOf(data);
        Dictionary<BiomeSector, SectorFacts> facts = AltBiomeRegions.EnsureFacts(data);
        PlantResolution? plan = AltBiomePlacement.Resolve(snap);
        if (plan == null)
            return lines;
        var keys = new SortedSet<int>();
        for (int k = 1; k < 256; k++)
            if (state.PlantedByKey[k] > 0 || state.IgnoredByKey[k] > 0)
                keys.Add(k);
        foreach (AltPoint p in snap.Source.Points)
            keys.Add(p.Key);
        foreach (int key in keys)
        {
            string resolved = string.Join(", ", plan.Alts(key).Select(e => (e.Force ? "!" : "") + e.Alt.m_name));
            if (resolved == "")
                resolved = "nothing (a protected region)";
            long points = state.PlantedByKey[key & 255], ignored = state.IgnoredByKey[key & 255];
            int regions = facts.Count(kv => kv.Value.PlantKey == key || (kv.Value.PointKeys?.Contains(key) ?? false));
            string land = snap.Source.Points.Any(pp => pp.Key == key) ? $"{regions} region(s)" : $"{points} grid points in {regions} region(s)";
            lines.Add($"Alt biomes:   {plan.Describe(key)} -> {resolved}: {land}" + (ignored > 0 ? $", {ignored} painted points on other base biomes left alone" : ""));
        }
        int shown = 0;
        foreach (BiomeSector sector in data.Sectors)
        {
            if (!IsPlanted(state, sector))
                continue;
            if (shown++ >= limit)
            {
                lines.Add($"Alt biomes:   ... {data.Sectors.Count(s => IsPlanted(state, s)) - limit} more planted regions (bw_altbiomes list planted)");
                break;
            }
            lines.Add("Alt biomes:   " + DescribeSector(data, sector));
        }
        return lines;
    }

    /// <summary>Why an alt biome did or did not place at random, counting each candidate region's first failing test in the game's order (<c>CanAddModifier</c>), with the values the last run used.</summary>
    internal static string AnalyzeAlt(AltBiomeWorldData data, GridState state, Dictionary<BiomeSector, SectorFacts> facts, AltBiome alt)
    {
        AltBiomeParams p = Params(state, alt);
        AltBiomeOptions o = AltBiomeEngine.Snapshot.Options;
        int placedPlanted = alt.Sectors.Count(s => IsPlanted(state, s));
        int placedRandom = alt.Sectors.Count - placedPlanted;
        string head = $"{alt.m_name} [{BiomeMask(alt.m_biome)}] {placedRandom}/{p.Min}-{p.Max} chance {F(p.Chance)}" + (placedPlanted > 0 ? $" +{placedPlanted} planted (counted toward the maximum)" : "");
        if (o.Mode == AltBiomeMode.Off)
            return head + ": alt biomes off";
        if (o.Mode == AltBiomeMode.PlantedOnly)
            return head + ": random placement off (PlantedOnly)";
        if (!p.Enabled)
            return head + ": disabled for random placement";
        var reasons = new Dictionary<string, int>();
        int total = 0, eligible = 0, minSeen = int.MaxValue, maxSeen = 0;
        foreach (BiomeSector sector in data.Sectors)
        {
            if ((alt.m_biome & sector.Biome) == 0)
                continue;
            total++;
            minSeen = Math.Min(minSeen, sector.EdgeCount);
            maxSeen = Math.Max(maxSeen, sector.EdgeCount);
            string? why = Rejection(state, o, facts.TryGetValue(sector, out SectorFacts? f) ? f : new SectorFacts(), sector, p, alt);
            if (why == null) eligible++;
            else reasons[why] = reasons.TryGetValue(why, out int n) ? n + 1 : 1;
        }
        if (total == 0)
            return head + $": no {BiomeMask(alt.m_biome)} in this world";
        string detail = string.Join(", ", reasons.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Value} {kv.Key}"));
        return head + $": {eligible} of {total} regions qualify (border {p.MinEdge}-{p.MaxEdge - 1}, seen {(minSeen == int.MaxValue ? 0 : minSeen)}-{maxSeen})" + (detail != "" ? $"; rejected: {detail}" : "");
    }

    /// <summary>The static part of <c>CanAddModifier</c> (stacking incompatibility depends on placement order and is left out).</summary>
    private static string? Rejection(GridState state, AltBiomeOptions s, SectorFacts info, BiomeSector sector, AltBiomeParams p, AltBiome alt)
    {
        if (IsPlanted(state, sector)) return "planted";
        if (s.MinSectorThickness > 0f && info.Thickness(sector) < s.MinSectorThickness) return "too thin";
        if (sector.DistanceFromCenter < p.MinDist) return $"within {F(p.MinDist)} m of the centre";
        if (sector.EdgeCount < p.MinEdge) return "too small";
        if (sector.EdgeCount >= p.MaxEdge) return "too big";
        float h = s.MeanSectorHeight ? info.MeanHeight : sector.HeightAvg;
        if (h < p.MinH || h >= p.MaxH) return "average height out of range";
        if ((p.AboveX != 0f && sector.Center.x < p.AboveX) || (p.BelowX != 0f && sector.Center.x > p.BelowX) || (p.AboveY != 0f && sector.Center.y < p.AboveY) || (p.BelowY != 0f && sector.Center.y > p.BelowY))
            return "outside the world bounds";
        if ((alt.m_requireNeighbor != 0 || alt.m_notNeighbor != 0) && !(s.FixNeighbourCheck ? AltBiomePlacement.NeighboursOk(sector, alt) : AltBiomePlacement.VanillaNeighboursOk(sector, alt)))
            return "neighbour rule";
        return null;
    }

    internal static string PlantingOf(AltBiomeWorldData data, BiomeSector sector)
    {
        SectorFacts info = AltBiomeRegions.FactsOf(data, sector);
        PlantingSnapshot snap = AltBiomeEngine.Snapshot;
        PlantResolution? plan = AltBiomePlacement.Resolve(snap);
        var parts = new List<string>();
        if (info.PlantKey != 0)
            parts.Add("planted " + (plan?.Describe(info.PlantKey) ?? info.PlantKey.ToString(CultureInfo.InvariantCulture)));
        if (info.PointKeys != null)
            foreach (int key in info.PointKeys)
                parts.Add(plan?.Describe(key) ?? key.ToString(CultureInfo.InvariantCulture));
        if (parts.Count > 0)
            return string.Join(", ", parts);
        return sector.AltBiomes.Count > 0 ? "random" : "unplanted";
    }

    internal static string DescribeSector(AltBiomeWorldData data, BiomeSector sector)
    {
        SectorFacts info = AltBiomeRegions.FactsOf(data, sector);
        string alts = sector.AltBiomes.Count > 0 ? string.Join(", ", sector.AltBiomes.Select(a => a.m_name)) : "no alt biome";
        // Both measures, so an author can see when the game's is dragged down by an underwater border.
        string height = $"h {F(sector.HeightAvg)} (mean {F(info.MeanHeight)})";
        return $"#{info.Id} {sector.Biome} [{PlantingOf(data, sector)}] centre ({F(sector.Center.x)}, {F(sector.Center.y)}) border {sector.EdgeCount} area {info.Area} thick {F(info.Thickness(sector))} {height} dist {F(sector.DistanceFromCenter)} -> {alts}";
    }

    /// <summary>No filter: regions with alt biomes. "all": every region. "planted": planted regions. "random". Otherwise a biome name or part of an alt-biome name.</summary>
    internal static List<string> ListSectors(AltBiomeWorldData data, string filter, int limit)
    {
        GridState state = AltBiomeRegions.StateOf(data);
        AltBiomeRegions.EnsureFacts(data);
        filter = (filter ?? "").Trim();
        IEnumerable<BiomeSector> sectors;
        if (filter == "")
            sectors = data.Sectors.Where(x => x.AltBiomes.Count > 0);
        else if (filter.Equals("all", StringComparison.OrdinalIgnoreCase))
            sectors = data.Sectors;
        else if (filter.Equals("planted", StringComparison.OrdinalIgnoreCase))
            sectors = data.Sectors.Where(x => IsPlanted(state, x));
        else if (filter.Equals("random", StringComparison.OrdinalIgnoreCase))
            sectors = data.Sectors.Where(x => x.AltBiomes.Count > 0 && !IsPlanted(state, x));
        else if (Enum.TryParse(filter, true, out Heightmap.Biome biome) && biome != Heightmap.Biome.None)
            sectors = data.Sectors.Where(x => x.Biome == biome);
        else
            sectors = data.Sectors.Where(x => x.AltBiomes.Any(a => (a.m_name ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0));
        List<BiomeSector> list = sectors.OrderByDescending(x => x.EdgeCount).ToList();
        List<string> lines = list.Take(limit).Select(s => DescribeSector(data, s)).ToList();
        if (list.Count > limit)
            lines.Add($"... {list.Count - limit} more");
        if (list.Count == 0)
            lines.Add("no matching regions");
        return lines;
    }

    /// <summary>The region at a position, what was planted on it, and how each alt biome of its biome fared.</summary>
    internal static List<string> Here(AltBiomeWorldData data, Vector3 position)
    {
        var lines = new List<string>();
        if (WorldGenerator.instance == null)
        {
            lines.Add("no biome data");
            return lines;
        }
        GridState state = AltBiomeRegions.StateOf(data);
        Dictionary<BiomeSector, SectorFacts> facts = AltBiomeRegions.EnsureFacts(data);
        BiomeSector sector = WorldGenerator.instance.GetBiomeSector(position);
        Heightmap.Biome biome = AltBiomeEngine.BiomeAt(WorldGenerator.instance, position.x, position.z);
        if (!facts.ContainsKey(sector))
        {
            lines.Add($"No grid region here: {sector.Biome} without alt biomes (outside the sampled area, or the biome data is not ready).");
            return lines;
        }
        lines.Add($"Here ({F(position.x)}, {F(position.z)}): " + DescribeSector(data, sector));
        if (sector.Biome != biome)
            lines.Add($"Note: the grid says {sector.Biome} but the biome map says {biome} here (a grid cell on a border).");
        AltBiomeOptions o = AltBiomeEngine.Snapshot.Options;
        foreach (AltBiome alt in AltBiomeList.m_altBiomes.Where(a => (a.m_biome & sector.Biome) != 0))
        {
            bool placed = sector.AltBiomes.Contains(alt);
            string? why = placed ? null : Rejection(state, o, facts[sector], sector, Params(state, alt), alt);
            lines.Add($"  {alt.m_name}: {(placed ? "PLACED here" : why == null ? "qualifies (not chosen: chance, quota or incompatibility)" : why)}");
        }
        return lines;
    }

    /// <summary>Agreement check without positions: safe for any player to run on a client.</summary>
    internal static List<string> ClientSummary()
    {
        var lines = new List<string>();
        AltBiomeWorldData? data = LiveData();
        if (data == null)
        {
            lines.Add("Alt biomes: no biome data on this machine yet.");
            return lines;
        }
        GridState state = AltBiomeRegions.StateOf(data);
        if (!state.HashesDone)
            AltBiomeEngine.ComputeHashes(data);
        int withAlt = data.Sectors.Count(x => x.AltBiomes.Count > 0);
        int planted = data.Sectors.Count(x => x.AltBiomes.Count > 0 && IsPlanted(state, x));
        lines.Add($"Alt biomes: engine {(AltBiomeEngine.Active ? "on" : "off")}, mode {AltBiomeEngine.Snapshot.Options.Mode}, {data.Sectors.Count} regions, {withAlt} with alt biomes ({planted} planted, {withAlt - planted} random)");
        lines.Add($"Alt biomes: this machine: grid hash {state.GridHash:x8}, assignment hash {state.AssignmentHash:x8}");
        lines.Add("Alt biomes placed: " + string.Join(", ", AltBiomeList.m_altBiomes.Where(a => a.Sectors.Count > 0).Select(a => $"{a.m_name} x{a.Sectors.Count}")));
        return lines;
    }

    /// <summary>The game's live alt-biome list with the default colours and the game's own rules; before a world loads, the palette.</summary>
    internal static List<string> Names(string filter)
    {
        var lines = new List<string>();
        filter = (filter ?? "").Trim();
        List<AltBiome> all = AltBiomeList.m_altBiomes;
        if (all.Count == 0)
        {
            lines.Add("The game's alt biome list is empty until a world is loaded. The vanilla alt biome names and default colours:");
            foreach (AltBiomePalette.Entry e in AltBiomePalette.All)
                if (filter == "" || e.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    lines.Add($"  {e.Name}: {e.Hex}  -  plants on {AltBiomePalette.BiomeList(e.Parents)}");
            return lines;
        }
        lines.Add($"{all.Count} alt biomes in this game (legend line, then the game's own random-placement rules):");
        foreach (AltBiome a in all)
        {
            if (filter != "" && (a.m_name ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            int index = AltBiomePalette.IndexOf(a.m_name);
            string hex = index >= 0 ? AltBiomePalette.All[index].Hex : "(no default colour)";
            string incompatible = a.m_incompatibleAltBiomes == null || a.m_incompatibleAltBiomes.Count == 0 ? "" : $", incompatible with {string.Join(", ", a.m_incompatibleAltBiomes)}";
            lines.Add($"  {a.m_name}: {hex}  -  {(a.m_enabled ? "" : "DISABLED, ")}biomes {BiomeMask(a.m_biome)}, random {a.m_minAmountSpawned}-{a.m_maxAmountSpawned} at chance {F(a.m_chance)}, border [{a.m_minEdgeSize},{a.m_maxEdgeSize}), min distance {F(a.m_minDistanceFromCenter)}{incompatible}");
        }
        return lines;
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- the command

    /// <summary>The usage line of <c>bw_altbiomes</c>.</summary>
    public const string Usage = "bw_altbiomes [here | names [filter] | hash | list [filter] | info | show [filter] | hide | export | overrides | rebuild | set <alt> <field> <value> | clear [alt] | reroll [seed] | "
                                + "mode | grid | seed | chance | amount | regionscale | distancescale | thickness | meanheight | neighbourfix [value]]";

    /// <summary>
    /// Registers <c>bw_altbiomes</c> (again after the terminal built its command table). Not a cheat and not a network command: a client compares what IT computed with the server's (<c>hash</c>); its edits
    /// go through design mode (<see cref="AltBiomeWords"/>), and a server that runs one for a remote admin answers that admin.
    /// </summary>
    internal static void RegisterCommand()
    {
        new Terminal.ConsoleCommand("bw_altbiomes",
            "[here | names [filter] | hash | list [filter] | info | show | hide | export | overrides | rebuild | set | clear | reroll | mode | seed | chance | amount | ...] - BetterWorlds alt biomes: summary, " +
            "the region you stand in, names and colours, agreement hashes, the regions (list, info, show and export need devcommands on a client), and Better Continents' 'bc ab' edits of altbiomes.json in design mode",
            args => Run(ConsoleRoute.Output(args.Context, null), args.Length >= 2 ? args[1] : "", args.Length >= 3 ? string.Join(" ", args.Args.Skip(2)).Trim() : ""),
            isCheat: false, isNetwork: false, onlyServer: false, isSecret: false, allowInDevBuild: false, hideBehindDevCommands: false,
            optionsFetcher: () => new List<string> { "here", "names", "hash", "list" }.Concat(AltBiomeWords.Words).ToList(), alwaysRefreshTabOptions: false, remoteCommand: false, onlyAdmin: false);
    }

    private static void Run(Action<string> output, string sub, string rest)
    {
        void Say(string line) => output(line);
        void SayAll(IEnumerable<string> lines)
        {
            foreach (string l in lines)
                Say(l);
        }
        sub = (sub ?? "").ToLowerInvariant();
        if (sub == "names")
        {
            SayAll(Names(rest));
            return;
        }
        if (AltBiomeWords.Handles(sub))
        {
            AltBiomeWords.Run(sub, rest, Say);
            return;
        }
        AltBiomeWorldData? data = LiveData();
        if (data == null)
        {
            Say("No alt biome data yet: load a world first.");
            return;
        }
        if (!AltBiomeEngine.Active)
            Say("The alt-biome engine is off for this world; showing the game's own alt biomes.");
        switch (sub)
        {
            case "":
                SayAll(ClientSummary());
                if (Player.m_localPlayer != null)
                    SayAll(Here(data, Player.m_localPlayer.transform.position).Take(1));
                Say("More: " + Usage);
                break;
            case "here":
                if (Player.m_localPlayer != null)
                    SayAll(Here(data, Player.m_localPlayer.transform.position));
                else
                    Say("No local player.");
                break;
            case "hash":
                SayAll(ClientSummary());
                break;
            case "list":
                // The full list says where every alt biome is. The game's own "altbioms" is a cheat for the same reason.
                if (ZNet.instance != null && !ZNet.instance.IsServer() && !Terminal.m_cheat)
                {
                    Say("bw_altbiomes list reveals where every alt biome is; it needs devcommands on a client.");
                    return;
                }
                SayAll(ListSectors(data, rest, 200));
                break;
            default:
                Say($"Unknown option '{sub}'. Use: {Usage}");
                break;
        }
    }
}
