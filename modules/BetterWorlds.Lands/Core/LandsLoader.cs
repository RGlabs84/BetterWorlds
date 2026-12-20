using System;
using System.Globalization;
using System.Text;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.AltBiomes;
using BetterWorlds.Director.Core.Ewd;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// Reads the Lands inputs (<c>lands.json</c>, <c>heightmap.png</c> + <c>heightmap.cfg</c>, <c>biomemap.png</c>) through
/// <see cref="WorldConfigStore"/> and turns them into one immutable <see cref="LandsWorldState"/>. Main thread only.
/// </summary>
internal static class LandsLoader
{
    internal const string ProfileFile = LandsFiles.Profile;
    internal const string HeightmapFile = LandsFiles.Heightmap;
    internal const string HeightmapCfgFile = LandsFiles.HeightmapCfg;
    internal const string HeightmapFineFile = LandsFiles.HeightmapFine;   // heightmap-fine.png (8 more bits of height)
    internal const string BiomemapFile = LandsFiles.Biomemap;
    internal const string BiomeNamesFile = LandsFiles.BiomeNames;    // biomemap_names.json (the EWD biomes biomemap.png paints, by name)
    internal const string DeltaFile = LandsFiles.Delta;      // terrain_delta.png
    internal const string AltMapFile = LandsFiles.AltMap;            // altbiomemap.png (the alt-biome overlay)
    internal const string AltLegendFile = LandsFiles.AltLegend;      // altbiomemap.txt (what its colours plant)
    internal const string AltOptionsFile = LandsFiles.AltOptions;    // altbiomes.json (control over the game's random alt-biome placement)

    internal sealed class Report
    {
        public string Profile = "identity (no lands.json)";
        public string Heights = "none";
        public string BiomeMap = "none";
        /// <summary>The EWD legend ("" when the world has none).</summary>
        public string Ewd = "";
        public string Delta = "none";
        public string Params = "";
        /// <summary>What the alt-biome inputs gave ("" when the world has none): the planting layer and the options.</summary>
        public string Alt = "";
        /// <summary>The alt-biome files that could not be read (one line each, for the tab's banner); the previous data (or none) stays in use.</summary>
        public readonly System.Collections.Generic.List<string> AltProblems = new();
        public bool AnyError;
        public override string ToString() => $"profile: {Profile}; heightmap: {Heights}{(Params.Length > 0 ? " [" + Params + "]" : "")}; biomemap: {BiomeMap}{(Ewd.Length > 0 ? " [" + Ewd + "]" : "")}; terrain delta: {Delta}"
                                             + (Alt.Length > 0 ? $"; alt biomes: {Alt}" : "");
    }

    internal static Report LastReport { get; private set; } = new();

    /// <summary>
    /// The Better Continents terrain keys of the world being loaded, as they change how heightmap.png is read (CONTRACT-BC format 5; <see cref="HeightmapKeys.None"/> for a world that does not apply them, and
    /// at the menu). The module sets it to read the maps core's published keys; it is read once per load, so a snapshot's placement carries the keys it was made with.
    /// </summary>
    internal static Func<HeightmapKeys> KeysRule = () => HeightmapKeys.None;

    /// <param name="previous">The currently published state; when <paramref name="keepPreviousOnError"/> a file that fails to parse keeps its previous value instead of silently becoming vanilla.</param>
    internal static LandsWorldState Load(LandsWorldState? previous, bool keepPreviousOnError, bool legacyMode, bool decodeMaps = true)
    {
        var report = new Report();

        // ---- profile
        LandsProfile profile = LandsProfile.Identity;
        string? profileText = WorldConfigStore.ReadText(ProfileFile);
        if (profileText != null)
        {
            if (BetterJson.TryDeserialize(profileText, out LandsProfileDto? dto, out string? error) && dto != null)
            {
                profile = LandsProfile.FromDto(dto);
                report.Profile = profile.IsIdentity ? "identity" : $"{profile.Preset} (sea {profile.SeaLevelOffset:F1} m, x{profile.HeightMultiplier:F2}, shift {profile.BaseElevationShift:F1} m, boost x{profile.MountainBoost:F2})";
            }
            else
            {
                report.AnyError = true;
                BetterWorldsDirector.Log?.LogError($"[BetterLands] {ProfileFile} is not valid ({error}).{(keepPreviousOnError && previous != null ? " Keeping the last good profile." : " Using the vanilla (identity) profile.")}");
                if (keepPreviousOnError && previous != null) profile = previous.Profile;
                report.Profile = "INVALID lands.json";
            }
        }

        // ---- placement parameters shared by heightmap and biomemap
        HeightmapParams parameters = ResolveParameters(out string paramSource, out string paramSummary);
        report.Params = paramSummary.Length > 0 ? $"{paramSource}: {paramSummary}" : paramSource;
        WarnAboutPlacement(parameters, decodeMaps);

        // ---- heightmap
        HeightmapData? heights = null;
        byte[]? heightBytes = decodeMaps ? WorldConfigStore.ReadBytes(HeightmapFile) : null;
        if (!decodeMaps && WorldConfigStore.Exists(HeightmapFile)) report.Heights = "template present (decoded when a world loads)";
        MapDecodeFailure.Resolve(HeightmapFile);
        MapDecodeFailure.Resolve(HeightmapFineFile);
        if (heightBytes != null)
        {
            try
            {
                // Rows are streamed (never the whole decoded picture): flat up to 8192 px across, compressed tiles above, so a 16251 px map loads in about 60 MB instead of 528 MB.
                byte[]? fineBytes = WorldConfigStore.ReadBytes(HeightmapFineFile);         // null without a heightmap-fine.png (silent)
                HeightGrid.LoadResult loaded = HeightGrid.Load(heightBytes, HeightmapFile, fineBytes, HeightmapFineFile, parameters.Amount);
                foreach (MapNote note in loaded.Notes)
                {
                    LogNote(note);
                    // (a fine file that cannot be decoded here is left out: a client must not play without the 8 more bits the server may be using)
                    if (note.DecodeFailure) MapDecodeFailure.Report(HeightmapFineFile, note.Text, "The fine heights are not used.", alreadyLogged: true);
                }
                if (loaded.Grid == null) throw new System.IO.InvalidDataException(TrimDot(loaded.Problem ?? $"{HeightmapFile} could not be read"));
                heights = new HeightmapData(loaded.Grid, parameters);
                report.Heights = loaded.Grid.Describe();
                WarnHeightmapRecord(heightBytes, parameters);
            }
            catch (Exception ex)
            {
                report.AnyError = true;
                BetterWorldsDirector.Log?.LogError($"[BetterLands] {HeightmapFile} could not be decoded: {ex.Message}.{(keepPreviousOnError && previous?.Heights != null ? " Keeping the previous heightmap." : " Terrain keeps its vanilla heights.")}");
                if (keepPreviousOnError) heights = previous?.Heights;
                report.Heights = "INVALID heightmap.png";
                MapDecodeFailure.Report(HeightmapFile, ex.Message, keepPreviousOnError && previous?.Heights != null ? "The previous heightmap stays." : "Terrain keeps its vanilla heights.", alreadyLogged: true);
            }
        }

        // ---- biomemap (and its EWD legend, biomemap_names.json: read first, its exact colours classify before the base colours)
        BiomeMapData? biomes = null;
        byte[]? biomeBytes = decodeMaps ? WorldConfigStore.ReadBytes(BiomemapFile) : null;
        if (!decodeMaps && WorldConfigStore.Exists(BiomemapFile)) report.BiomeMap = "template present (decoded when a world loads)";
        MapDecodeFailure.Resolve(BiomemapFile);
        LandsEwd? ewd = biomeBytes != null ? LoadEwd(previous, keepPreviousOnError, report) : null;
        if (biomeBytes != null)
        {
            try
            {
                if (!MapLoader.Classified(biomeBytes, BiomemapFile, BiomeMapData.ClassifierFor(ewd?.Legend), out MapGrid8? idGrid, out MapGrid8? altGrid, out string? biomeProblem) || idGrid == null)
                    throw new System.IO.InvalidDataException(TrimDot(biomeProblem ?? $"{BiomemapFile} could not be read"));
                biomes = BiomeMapData.FromGrids(idGrid, altGrid, parameters);
                report.BiomeMap = biomes.Tiled ? $"{biomes.Width}x{biomes.Height}, held as tiles (read-only in game)" : $"{biomes.Width}x{biomes.Height}";
                if (ewd != null) report.Ewd = $"{ewd.Describe()}; {biomes.CountEwdPixels()} EWD pixel(s)";
            }
            catch (Exception ex)
            {
                report.AnyError = true;
                BetterWorldsDirector.Log?.LogError($"[BetterLands] {BiomemapFile} could not be decoded: {ex.Message}.{(keepPreviousOnError && previous?.BiomeMap != null ? " Keeping the previous biomemap." : " Biomes stay vanilla.")}");
                if (keepPreviousOnError) { biomes = previous?.BiomeMap; ewd = previous?.Ewd; }
                report.BiomeMap = "INVALID biomemap.png";
                MapDecodeFailure.Report(BiomemapFile, ex.Message, keepPreviousOnError && previous?.BiomeMap != null ? "The previous biome map stays." : "Biomes stay vanilla.", alreadyLogged: true);
            }
        }

        // ---- world-level terrain delta layer (terrain_delta.png)
        TerrainDeltaLayer? delta = null;
        // BC Legacy mode: the patches are inert, so the layer would be dead weight (and a stray file must never be applied or re-saved).
        byte[]? deltaBytes = decodeMaps && !legacyMode ? WorldConfigStore.ReadBytes(DeltaFile) : null;
        if (legacyMode && WorldConfigStore.Exists(DeltaFile)) report.Delta = "ignored (BC Legacy mode)";
        else if (!decodeMaps && WorldConfigStore.Exists(DeltaFile)) report.Delta = "template present (decoded when a world loads)";
        MapDecodeFailure.Resolve(DeltaFile);
        if (deltaBytes != null)
        {
            try
            {
                delta = TerrainDeltaLayer.FromPng(deltaBytes, parameters);
                report.Delta = delta.IsEmpty ? $"{delta.Width}x{delta.Height}, no edits" : $"{delta.Width}x{delta.Height}, {delta.DataTiles} edited tile(s)";
            }
            catch (Exception ex)
            {
                report.AnyError = true;
                BetterWorldsDirector.Log?.LogError($"[BetterLands] {DeltaFile} could not be decoded: {ex.Message}.{(keepPreviousOnError && previous?.Delta != null ? " Keeping the previous terrain delta." : " The terrain edits are not applied.")}");
                if (keepPreviousOnError) delta = previous?.Delta;
                report.Delta = "INVALID terrain_delta.png";
                MapDecodeFailure.Report(DeltaFile, ex.Message, keepPreviousOnError && previous?.Delta != null ? "The previous terrain delta stays." : "The terrain edits are not applied.", alreadyLogged: true);
            }
        }

        if (legacyMode) delta = null;

        // ---- alt biomes: altbiomemap.png + altbiomemap.txt (the overlay) and altbiomes.json (control over the random placement)
        LoadAlt(previous, keepPreviousOnError, decodeMaps, legacyMode, parameters, biomeBytes, biomes, report,
                out AltMapData? overlay, out string? legendText, out IAltBiomeSource? altSource, out AltBiomeOptions? altOptions);

        LastReport = report;
        return new LandsWorldState(profile, heights, biomes, legacyMode, delta, parameters, false, overlay, legendText, altSource, altOptions, biomes != null ? ewd : null);
    }

    /// <summary>
    /// Reads <c>biomemap_names.json</c> (CONTRACT 0.11.2 format 3) and asks Expand World Data for its names' bits. Null when the world has no legend (a map without EWD biomes: it reads exactly as before).
    /// A name EWD does not know (or every name, without EWD) reads as no opinion: one warning on a host; on a client of somebody else's server the join is refused with the names instead, because the server
    /// may paint those biomes (<see cref="MapDecodeFailure"/>, which names the file). A legend that cannot be read keeps the previous one on a reload, or none.
    /// </summary>
    private static LandsEwd? LoadEwd(LandsWorldState? previous, bool keepPreviousOnError, Report report)
    {
        MapDecodeFailure.Resolve(BiomeNamesFile);
        string? text = WorldConfigStore.ReadText(BiomeNamesFile);
        if (text == null)
        {
            // BC 0.11.0/0.12.0 BiomeApi parity: even without biomemap_names.json, recognise registered EWD biomes (e.g. wastes = D99940) when EWD defines them.
            var resolver = LandsEwd.Resolver();
            EwdBiomeLegend fallback = EwdBiomeLegend.Empty.WithRegisteredDefaults(resolver, BiomeMapData.IsReservedColour);
            if (fallback.IsEmpty) return null;
            return new LandsEwd(fallback, null, fallback.Resolve(resolver), LandsEwd.HeightsRule());
        }
        if (previous?.Ewd != null && string.Equals(previous.Ewd.Text, text, StringComparison.Ordinal))
        {
            // the same file: the same legend object (a stroke of base paint, a reload of another file), asked again only when EWD's names changed
            previous.Ewd.Refresh(LandsEwd.Resolver(), out _);
            return previous.Ewd;
        }
        EwdBiomeLegend legend = EwdBiomeLegend.Parse(text, BiomeMapData.IsReservedColour, out string? error)
            .WithRegisteredDefaults(LandsEwd.Resolver(), BiomeMapData.IsReservedColour);
        if (error != null)
        {
            report.AnyError = true;
            string kept = keepPreviousOnError && previous?.Ewd != null ? "Keeping the previous legend." : "Its colours are read as the nearest base biome.";
            BetterWorldsDirector.Log?.LogError($"[BetterLands] {error}. {kept}");
            report.Ewd = "INVALID " + BiomeNamesFile;
            return keepPreviousOnError ? previous?.Ewd : null;
        }
        foreach (string w in legend.Warnings) BetterWorldsDirector.Log?.LogWarning($"[BetterLands] {w}");
        if (legend.IsEmpty) return null;
        EwdBiomeLegend.Resolution resolution = legend.Resolve(LandsEwd.Resolver());
        var ewd = new LandsEwd(legend, text, resolution, LandsEwd.HeightsRule());
        ReportUnresolved(resolution);
        return ewd;
    }

    /// <summary>The names EWD does not know: one warning on a host; the join refusal (with the names) on a client of somebody else's server.</summary>
    internal static void ReportUnresolved(EwdBiomeLegend.Resolution resolution)
    {
        string? refusal = EwdBiomeLegend.ClientRefusal(resolution);
        if (refusal != null && WorldConfigStore.IsRemoteClient)
        {
            MapDecodeFailure.Report(BiomeNamesFile, refusal, "Those biomes read as no opinion.");
            return;
        }
        string? warning = EwdBiomeLegend.UnresolvedWarning(resolution, BiomemapFile);
        if (warning != null) BetterWorldsDirector.Log?.LogWarning("[BetterLands] " + warning);
    }

    private static void LogNote(MapNote note)
    {
        string text = "[BetterLands] " + note.Text;
        switch (note.Level)
        {
            case MapNoteLevel.Error: BetterWorldsDirector.Log?.LogError(text); break;
            case MapNoteLevel.Warning: BetterWorldsDirector.Log?.LogWarning(text); break;
            default: BetterWorldsDirector.Log?.LogInfo(text); break;
        }
    }

    private static string TrimDot(string text) => text.TrimEnd().TrimEnd('.');

    private static bool SameBytes(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    /// <summary>
    /// Reads the three alt-biome files (ALTBIOMES-DESIGN 2.2 / 2.4) and builds the planting layer. A corrupt file is never fatal (A4.1 decision 4): it is logged loudly, reported in
    /// <see cref="Report.AltProblems"/> for the tab's banner, and the previous data stays (on a reload), or the default stands (on a first load).
    /// </summary>
    private static void LoadAlt(LandsWorldState? previous, bool keepPreviousOnError, bool decodeMaps, bool legacyMode, HeightmapParams parameters, byte[]? biomeBytes, BiomeMapData? biomes, Report report,
                                out AltMapData? overlay, out string? legendText, out IAltBiomeSource? source, out AltBiomeOptions? options)
    {
        overlay = null;
        legendText = null;
        source = null;
        options = null;
        var summary = new System.Text.StringBuilder();

        // altbiomes.json
        string? optionsText = WorldConfigStore.ReadText(AltOptionsFile);
        if (optionsText != null && !legacyMode)
        {
            if (AltBiomeOptions.TryParse(optionsText, out AltBiomeOptions parsed, out string? optionsError, out string? optionsNote))
            {
                options = previous?.AltOptions != null && previous.AltOptions.SameAs(parsed) ? previous.AltOptions : parsed;
                if (optionsNote != null) BetterWorldsDirector.Log?.LogWarning($"[BetterLands] {AltOptionsFile}: {optionsNote}.");
                summary.Append("options: ").Append(options.Summary());
            }
            else
            {
                report.AnyError = true;
                string kept = keepPreviousOnError && previous?.AltOptions != null ? "Keeping the last good options." : "Using the default alt-biome options.";
                BetterWorldsDirector.Log?.LogError($"[BetterLands] {AltOptionsFile} is not valid ({optionsError}). {kept}");
                report.AltProblems.Add($"{AltOptionsFile} is not valid ({optionsError}). {kept}");
                if (keepPreviousOnError) options = previous?.AltOptions;
                summary.Append("INVALID ").Append(AltOptionsFile);
            }
        }

        // altbiomemap.txt (a legend may plant points without any image) and altbiomemap.png
        legendText = legacyMode ? null : WorldConfigStore.ReadText(AltLegendFile);
        byte[]? altBytes = decodeMaps && !legacyMode ? WorldConfigStore.ReadBytes(AltMapFile) : null;
        if (!decodeMaps && !legacyMode && WorldConfigStore.Exists(AltMapFile)) summary.Append(summary.Length > 0 ? "; " : "").Append("overlay present (decoded when a world loads)");
        if (altBytes != null && biomeBytes != null && SameBytes(altBytes, biomeBytes))
        {
            BetterWorldsDirector.Log?.LogInfo($"[BetterLands] {AltMapFile} is byte for byte {BiomemapFile}: it is ignored (the alt colours of {BiomemapFile} are already read).");
            altBytes = null;
        }

        bool overlayFailed = false;
        MapDecodeFailure.Resolve(AltMapFile);
        if (altBytes != null)
        {
            try
            {
                PngImage image = PngDecoder.Decode(altBytes);
                overlay = AltMapData.FromImage(image, legendText, parameters, out System.Collections.Generic.IReadOnlyList<string> warnings);
                foreach (string w in warnings) BetterWorldsDirector.Log?.LogWarning($"[BetterLands] {w}");
                BetterWorldsDirector.Log?.LogInfo($"[BetterLands] {AltMapFile}: {image.Width}x{image.Height}, {overlay.PlantedPixels} planted pixel(s) in {overlay.UsedClasses} legend colour(s); legend {(legendText != null ? AltLegendFile : "(the default legend)")}: {overlay.Legend.ColourCount} colour(s), {overlay.Legend.PointCount} point(s).");
                if (overlay.PlantedPixels == 0 && overlay.Legend.ColourCount > 0) BetterWorldsDirector.Log?.LogWarning($"[BetterLands] {AltMapFile} plants nothing: no pixel is a legend colour.");
            }
            catch (Exception ex)
            {
                overlayFailed = true;
                report.AnyError = true;
                string kept = keepPreviousOnError && previous?.AltOverlay != null ? "Keeping the previous overlay." : "No overlay is used.";
                BetterWorldsDirector.Log?.LogError($"[BetterLands] {AltMapFile} could not be decoded: {ex.Message}. {kept}");
                report.AltProblems.Add($"{AltMapFile} could not be decoded: {ex.Message}. {kept}");
                MapDecodeFailure.Report(AltMapFile, ex.Message, kept, alreadyLogged: true);
                if (keepPreviousOnError) { overlay = previous?.AltOverlay; if (previous?.AltLegendText != null) legendText = previous.AltLegendText; }
                summary.Append(summary.Length > 0 ? "; " : "").Append("INVALID ").Append(AltMapFile);
            }
        }
        else if (legendText != null && !legacyMode)
        {
            AltLegend legend = AltLegend.Parse(legendText, AltLegendFile);
            foreach (string w in legend.Warnings) BetterWorldsDirector.Log?.LogWarning($"[BetterLands] {w}");
        }

        // the planting layer: (a) the alt colours of biomemap.png, (b) the overlay, point plants
        if (!legacyMode)
        {
            AltSourceBuilder.Result built = AltSourceBuilder.BuildFull(biomes, overlay, legendText, collectInfos: true);
            foreach (string w in built.Warnings) BetterWorldsDirector.Log?.LogWarning($"[BetterLands] {w}");
            foreach (string i in built.Infos) BetterWorldsDirector.Log?.LogInfo($"[BetterLands] {i}");
            source = built.Source;
            // the same planting as before: keep the object, so the engine does not take a reload for a change
            if (source != null && previous?.AltSource != null && !overlayFailed && source.ContentHash == previous.AltSource.ContentHash) source = previous.AltSource;
            if (source != null) summary.Insert(0, source.Describe() + (summary.Length > 0 ? "; " : ""));
        }
        report.Alt = summary.ToString();
    }

    /// <summary>
    /// The maps are placed by heightmap.cfg (World Size + Edge Size), the world by its world.json. A map that covers MORE than the world cannot be used past the
    /// world's own radius (the biome grid and the zone system stop there: ocean for biomes, locations and vegetation); a map that covers LESS than the world is only
    /// the centre of it (past the map's square the natural terrain continues), which is worth a line when the cfg and the world disagree. At the main menu there is no
    /// world yet: a template may be for a world of any size, so only the largest size world.json allows applies there.
    /// </summary>
    private static void WarnAboutPlacement(HeightmapParams parameters, bool decodeMaps)
    {
        float mapRadius = parameters.WorldRadius + parameters.EdgeSize;
        float limit = WorldExtent.PlayableRadius();
        if (mapRadius > limit + 1f)
        {
            BetterWorldsDirector.Log?.LogWarning(
                $"[BetterLands] The map covers a radius of {mapRadius:F0} m but Valheim's biome grid and zone system stop at {limit:F0} m" +
                (limit > 10500f + 1f ? " in this world (its radius + edge, set when it was created: world.json)" : "") + ". " +
                "Ground beyond that radius is treated as ocean for biomes, locations and vegetation; only the inner part of the map is usable.");
            return;
        }
        if (!decodeMaps || !WorldConfigStore.WorldSizeKnown) return;
        WorldGeometry world = WorldSize.Current;
        bool hasMap = WorldConfigStore.Exists(HeightmapFile) || WorldConfigStore.Exists(BiomemapFile) || WorldConfigStore.Exists(DeltaFile);
        if (hasMap && Math.Abs(mapRadius - world.TotalRadius) > 1f)
        {
            BetterWorldsDirector.Log?.LogInfo(
                $"[BetterLands] The maps are placed for a radius of {mapRadius:F0} m ({HeightmapCfgFile}: World Size {parameters.WorldRadius:F0} m + Edge Size {parameters.EdgeSize:F0} m) " +
                $"but this world's radius is {world.TotalRadius:F0} m ({world.WorldRadius:F0} m + {world.EdgeSize:F0} m): the maps cover only the part of the world inside their square. " +
                "A world's size is fixed when it is created; to cover all of it, remake the maps for that size and set World Size and Edge Size in heightmap.cfg to match.");
        }
    }

    /// <summary>The placement parameters the maps of the current world use (for creating a new biomemap / terrain delta layer in game).</summary>
    internal static HeightmapParams CurrentPlacement() => ResolveParameters(out _, out _);

    /// <summary>
    /// heightmap.cfg, read with the Maps core's <see cref="MapCfg"/> (so BetterLands and the Maps core agree on which file it is): <see cref="MapCfg.ForWorld(out string)"/> gives heightmap.cfg, or (host / single player
    /// only: a remote client has exactly the server's heightmap.cfg or the defaults, never a stray local file) the first other *.cfg with a known key. When a legacy cfg is used on a host, its WHOLE text is copied to the
    /// world's heightmap.cfg so the server can sync it and the other modules read their keys (forest, start position, skip locations). <c>Heightmap Amount</c> beats <c>Default Heightmap Amount</c> in either order (audit G3).
    /// A key the cfg leaves out keeps the size the world has (the templates' world.json at the main menu).
    /// </summary>
    private static HeightmapParams ResolveParameters(out string source, out string summary)
    {
        HeightmapParams p = ResolvePlacement(out source, out summary);
        HeightmapKeys keys = KeysRule();
        if (keys.Equals(HeightmapKeys.None)) return p;
        if (summary.Length > 0) summary += "; ";
        summary += "Better Continents terrain keys: " + keys;
        return p.WithKeys(keys);
    }

    private static HeightmapParams ResolvePlacement(out string source, out string summary)
    {
        // No cfg key: the size the world has; at the main menu (no world yet) the size a NEW world gets, the templates' world.json (read from disk, so only here).
        HeightmapParams defaults = HeightmapParams.ForGeometry(WorldExtent.DefaultGeometry());
        HeightmapParams p = defaults;
        summary = "";

        MapCfg cfg = MapCfg.ForWorld(out string cfgSource);
        source = "defaults";
        if (cfgSource.EndsWith(" (legacy)", StringComparison.Ordinal)) MigrateToWorldCfg(cfg.Source);
        if (cfg.LineCount == 0) { summary = ""; return p; }

        float? radius = cfg.TryFloat(MapCfg.WorldSize, out float r) ? (float?)r : null;
        float? edge = cfg.TryFloat(MapCfg.EdgeSize, out float e) ? (float?)e : null;
        float? amount = cfg.TryHeightmapAmount(out float a) ? (float?)a : null;
        float? sla = cfg.TryFloat(MapCfg.SeaLevelAdjustment, out float s) ? (float?)s : null;
        if (HeightmapParams.TryApply(radius, edge, amount, sla, ref p, out summary))
        {
            source = cfgSource;
            return p;
        }
        // a recognised key with an impossible value keeps the size the world has and says why; a cfg without any of the four keys is not an error
        summary = summary.Length > 0 ? cfgSource + " " + summary : cfgSource + " has none of the keys BetterLands reads (World Size, Edge Size, Heightmap Amount, Sea Level Adjustment)";
        return p;
    }

    /// <summary>The record warning last logged: said once per world, not on every design-mode reload (review R8-2); forgotten when the world unloads.</summary>
    private static string? lastRecordWarning;

    internal static void ForgetRecordWarning() => lastRecordWarning = null;

    /// <summary>
    /// A Better Continents world export's heightmap.png names the Heightmap Amount and Sea Level Adjustment it was made for (its tEXt record, matrix 7.9): read at other values, its land is not at the heights it was
    /// made for. One log line, as Better Continents 10 says it (BetterContinentsSettings.WarnHeightmapRecord); nothing changes. Never throws.
    /// </summary>
    internal static string? WarnHeightmapRecord(byte[] heightBytes, HeightmapParams parameters)
    {
        try
        {
            if (!PngHeader.TryRead(heightBytes, out PngHeader? header, out _) || header == null) return null;
            if (!MapCfg.TryHeightmapRecord(header.Texts, out float amount, out float sea)) return null;
            string? warning = MapCfg.HeightmapRecordMismatch(amount, sea, parameters.Amount, parameters.SeaLevelAdjustment, HeightmapFile);
            if (warning != null && warning != lastRecordWarning) BetterWorldsDirector.Log?.LogWarning("[BetterLands] " + warning);     // once, not on every design-mode reload (review R8-2)
            lastRecordWarning = warning;
            return warning;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Copies the WHOLE text of a legacy cfg (Better Continents' own, VALtima's valtima-bc.cfg, ...) into this world's heightmap.cfg: it carries the forest, start-position and skip-location keys the other modules read,
    /// and the server syncs only heightmap.cfg. A comment line at the top says where it came from (comment lines are ignored by every reader).
    /// </summary>
    private static void MigrateToWorldCfg(string legacyName)
    {
        try
        {
            if (WorldConfigStore.ActiveWorldDir == null || WorldConfigStore.IsRemoteClient) return;
            string? legacyText = WorldConfigStore.ReadText(legacyName);
            if (string.IsNullOrEmpty(legacyText)) return;
            string text = "## Migrated from " + legacyName + " by BetterWorlds so the server can sync it.\n" + legacyText;
            if (WorldConfigStore.WriteText(HeightmapCfgFile, text))
                BetterWorldsDirector.Log?.LogInfo($"[BetterLands] Copied legacy '{legacyName}' into this world's heightmap.cfg.");
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BetterLands] Could not migrate '{legacyName}' to heightmap.cfg: {ex.Message}");
        }
    }
}
