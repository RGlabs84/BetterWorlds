using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using BetterWorlds.Director.Core.Maps;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BetterWorlds.Director.Core;

public enum WorldProjectVersion
{
    Unknown = 0,
    Version11_Keyed = 11,
    Version12_Unified = 12,
    Version13_BetterWorlds = 13
}

/// <summary>Shape of a project manifest.json. Only worldName / settingsVersion are used; the rest is informational and tolerant of any content.</summary>
[Serializable]
public class ProjectManifestDto
{
    public string worldName = "Imported World";
    public string exportedAt = "";
    public int size = 2048;
    public int settingsVersion = 13;
    public string version = "1.0.1";
    public JToken? layers;
    public bool wideSectors = false;
    public int highTerrain = 0;
    public JToken? routes;
}

/// <summary>
/// Project import for BetterWorlds (audit H20).
///
/// Accepts either a project FOLDER (Better Continents v11 / v12 export, or a BetterWorlds v13 export) or a single studio BUNDLE file
/// (<c>betterworlds_config_*.json</c>, shape <c>{"files": {"&lt;canonical file name&gt;": &lt;json&gt;, ...}}</c> -- the same shape the Live Bridge
/// <c>/api/sync_all</c> takes). Everything is written to the GLOBAL templates folder under the canonical names of contract section 3:
///   heightmap.png, heightmap.cfg (or the first *.cfg), biomemap.png, the map registry's files (heightmap-fine.png beside its heightmap, forestmap.png, heatmap.png, coldmap.png, lavamap.png, and
///   for a FOLDER import the location map and its legend), the alt-biome overlay, the baked layer placements.bcp, the Tarn clear mask clearmask.clear (folder import), and the canonical JSON
///   files (legacy names better_weather_config.json / better_vegetation_config.json / better_towns_config.json are mapped). A Better Continents export keeps a world's own cold map only in its
///   sources/ folder (its exporter samples no cold map): that copy is taken, with the Coldmap Scale its sources/bc-settings.txt names.
/// A new world snapshots these templates when it is created; "Adopt global templates" applies them to the current world (next load).
/// Layers in a bundle are only taken into the CURRENT world, as unbaked drafts. Nothing is baked automatically.
/// Better Continents' other maps (spawn, vegetation, paint, moss and terrain maps with their legends, the location exclusion mask, the rough map) are taken like the rest, also from a world export's
/// sources/; its biome legend (biomemap.txt) becomes biomemap_names.json (<see cref="BcBiomeMapImport"/>), its alt-biome keys altbiomes.json, and heightmap.png's record fills the cfg (0.11.2). Files with
/// no consumer (the flat map, the previews) are not copied and are listed in the report with the reason.
/// Exactly one file-changed dispatch per written file, at most one terrain rebuild per import.
/// </summary>
public static class ProjectImporter
{
    public static string ActiveProjectName { get; private set; } = "Default World";
    public static string? ActiveProjectPath { get; private set; }
    public static WorldProjectVersion ActiveProjectVersion { get; private set; } = WorldProjectVersion.Version13_BetterWorlds;
    public static bool HasActiveProject => !string.IsNullOrEmpty(ActiveProjectPath);

    /// <summary>Human-readable result of the last import (shown in the Utilities tab).</summary>
    public static string LastReport { get; private set; } = "";

    private static readonly Dictionary<string, WorldProjectVersion> VersionCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> LegacyJsonNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["better_weather_config.json"] = "weather.json",
        ["better_vegetation_config.json"] = "vegetation.json",
        ["better_towns_config.json"] = "towns.json",
        ["better_lakes_config.json"] = "lakes.json",
        ["better_oceans_config.json"] = "oceans.json",
        ["better_routes_config.json"] = "routes.json",
        ["better_mountains_config.json"] = "mountains.json"
    };

    private static readonly string[] NoConsumerFiles = { "preview-height.png", "preview-classes.png" };

    /// <summary>The largest map file taken (a map blob can be up to <see cref="Xfer.MaxBlobBytes"/>).</summary>
    private const long MaxMapFileBytes = 256L * 1024 * 1024;

    /// <summary>World change: forget the active project.</summary>
    internal static void Reset()
    {
        ActiveProjectName = "Default World";
        ActiveProjectPath = null;
        ActiveProjectVersion = WorldProjectVersion.Version13_BetterWorlds;
        LastReport = "";
        VersionCache.Clear();
    }

    // ------------------------------------------------------------------ discovery

    /// <summary>Scans standard Valheim / BetterContinents / BetterWorlds locations for exported project folders.</summary>
    public static List<string> DetectAvailableProjectFolders()
    {
        VersionCache.Clear();
        var results = new List<string>();
        var candidates = new List<string>();

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localLow = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "..", "LocalLow", "IronGate", "Valheim");

        candidates.Add(Path.Combine(localLow, "BetterContinents"));
        candidates.Add(Path.Combine(appData, "BetterContinents"));
        candidates.Add(Path.Combine(Paths.ConfigPath, "BetterContinents"));
        candidates.Add(Path.Combine(WorldConfigStore.GlobalDir, "projects"));
        candidates.Add(Path.Combine(home, ".config", "unity3d", "IronGate", "Valheim", "BetterContinents"));
        candidates.Add(Path.Combine(home, ".local", "share", "Steam", "steamapps", "common", "Valheim", "BetterContinents"));
        candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "BetterContinents"));
        candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "BetterWorlds", "projects"));

        foreach (var root in candidates)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                var dirs = new List<string> { root };
                dirs.AddRange(Directory.GetDirectories(root, "*", SearchOption.AllDirectories));
                foreach (var sub in dirs)
                {
                    if (LooksLikeProject(sub) && !results.Contains(sub)) results.Add(sub);
                }
            }
            catch (Exception)
            {
                // access permission: ignore this root
            }
        }
        return results;
    }

    /// <summary>Studio bundle files (<c>betterworlds_config*.json</c>) in the usual download / project locations.</summary>
    public static List<string> DetectAvailableBundles()
    {
        var results = new List<string>();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dirs = new List<string>
        {
            Path.Combine(home, "Downloads"),
            WorldConfigStore.GlobalDir,
            Path.Combine(WorldConfigStore.GlobalDir, "projects")
        };
        foreach (var d in dirs)
        {
            try
            {
                if (!Directory.Exists(d)) continue;
                foreach (var f in Directory.GetFiles(d, "betterworlds_config*.json", SearchOption.TopDirectoryOnly))
                    if (!results.Contains(f)) results.Add(f);
            }
            catch { /* unreadable folder */ }
        }
        return results;
    }

    /// <summary>A folder the importer takes: an export or project (manifest.json, export.cfg, heightmap.png, placements.bcp, world_layers.json or a studio bundle in it).</summary>
    internal static bool IsProjectFolder(string dir) => LooksLikeProject(dir);

    private static bool LooksLikeProject(string dir)
    {
        try
        {
            return File.Exists(Path.Combine(dir, "manifest.json"))
                || File.Exists(Path.Combine(dir, "export.cfg"))
                || File.Exists(Path.Combine(dir, "heightmap.png"))
                || File.Exists(Path.Combine(dir, "placements.bcp"))
                || File.Exists(Path.Combine(dir, "world_layers.json"))
                || Directory.GetFiles(dir, "betterworlds_config*.json").Length > 0;
        }
        catch { return false; }
    }

    /// <summary>Detects the world version (v11, v12, v13) of an export folder. Results are cached until the next scan.</summary>
    public static WorldProjectVersion DetectProjectVersion(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return WorldProjectVersion.Unknown;
        if (VersionCache.TryGetValue(folderPath, out var cached)) return cached;
        var v = DetectUncached(folderPath);
        VersionCache[folderPath] = v;
        return v;
    }

    private static WorldProjectVersion DetectUncached(string folderPath)
    {
        if (File.Exists(folderPath) && folderPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return WorldProjectVersion.Version13_BetterWorlds;
        if (!Directory.Exists(folderPath)) return WorldProjectVersion.Unknown;

        try
        {
            if (Directory.GetFiles(folderPath, "betterworlds_config*.json").Length > 0 ||
                File.Exists(Path.Combine(folderPath, "world_layers.json")) ||
                CanonicalJsonNames().Any(n => File.Exists(Path.Combine(folderPath, n))))
                return WorldProjectVersion.Version13_BetterWorlds;

            string manifestFile = Path.Combine(folderPath, "manifest.json");
            if (File.Exists(manifestFile))
            {
                try
                {
                    var m = JObject.Parse(File.ReadAllText(manifestFile));
                    int sv = m.Value<int?>("settingsVersion") ?? 0;
                    if (sv >= 11) return sv >= 13 ? WorldProjectVersion.Version13_BetterWorlds : (WorldProjectVersion)sv;
                }
                catch { /* fall through to the heuristics */ }
            }

            if (File.Exists(Path.Combine(folderPath, "placements.bcp"))) return WorldProjectVersion.Version12_Unified;

            string exportCfg = Path.Combine(folderPath, "export.cfg");
            if (File.Exists(exportCfg))
            {
                string cfgText = File.ReadAllText(exportCfg);
                if (cfgText.Contains("SettingsVersion = 12") || cfgText.Contains("UnifiedVersion") || cfgText.Contains("HighTerrain"))
                    return WorldProjectVersion.Version12_Unified;
            }
        }
        catch { /* unreadable: treat as legacy */ }
        return WorldProjectVersion.Version11_Keyed;
    }

    private static IEnumerable<string> CanonicalJsonNames() => LiveBridgeServer.AllowedJsonFiles.Where(n => n != "world_layers.json");

    // ------------------------------------------------------------------ import

    /// <summary>Imports a project folder or a studio bundle file. Returns false (with <see cref="LastReport"/> explaining why) if nothing was imported.</summary>
    public static bool ImportProject(string folderOrFile, bool upgradeToV13 = true)
    {
        if (string.IsNullOrWhiteSpace(folderOrFile))
        {
            LastReport = "No path given.";
            return false;
        }
        folderOrFile = folderOrFile.Trim().Trim('"');

        try
        {
            bool isFile = File.Exists(folderOrFile);
            if (!isFile && !Directory.Exists(folderOrFile))
            {
                LastReport = $"Not found: {folderOrFile}";
                BetterWorldsDirector.Log?.LogError("[ProjectImporter] " + LastReport);
                return false;
            }

            var plan = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            JObject? layersToken = null;
            var skipped = new List<string>();
            var bcNotes = new List<string>();
            string name = isFile ? Path.GetFileNameWithoutExtension(folderOrFile) : Path.GetFileName(Path.GetFullPath(folderOrFile));
            WorldProjectVersion version = DetectProjectVersion(folderOrFile);

            if (isFile)
            {
                ReadBundle(folderOrFile, plan, ref layersToken, skipped);
            }
            else
            {
                string dir = folderOrFile;
                ReadFolder(dir, plan, ref layersToken, skipped, bcNotes);
                // a bundle inside the folder overrides the loose files
                foreach (var bundle in Directory.GetFiles(dir, "betterworlds_config*.json").OrderBy(f => f, StringComparer.Ordinal))
                    ReadBundle(bundle, plan, ref layersToken, skipped);

                string manifestFile = Path.Combine(dir, "manifest.json");
                if (File.Exists(manifestFile))
                {
                    try
                    {
                        var m = JObject.Parse(File.ReadAllText(manifestFile));
                        string? wn = m.Value<string>("worldName");
                        if (!string.IsNullOrEmpty(wn)) name = wn!;
                    }
                    catch { /* manifest is optional */ }
                }
            }

            var sizeNotes = new List<string>();
            DeriveWorldSize(plan, version, sizeNotes);

            if (plan.Count == 0 && layersToken == null)
            {
                LastReport = "Nothing importable found. Expected heightmap.png / biomemap.png / *.cfg or canonical config files (lands.json, mountains.json, ...)." +
                             (skipped.Count > 0 ? " Skipped: " + string.Join(", ", skipped) : "");
                BetterWorldsDirector.Log?.LogWarning("[ProjectImporter] " + LastReport);
                return false;
            }

            ActiveProjectPath = Path.GetFullPath(folderOrFile);
            ActiveProjectName = name;
            ActiveProjectVersion = version;

            // ---- write once ----
            var written = new List<string>();
            foreach (var kv in plan)
            {
                if (!WorldConfigStore.WriteGlobalBytes(kv.Key, kv.Value))
                {
                    skipped.Add(kv.Key + " (write failed)");
                    continue;
                }
                written.Add(kv.Key);
            }

            string staleFine = plan.ContainsKey("heightmap.png") && !plan.ContainsKey(MapFiles.HeightmapFine) ? RetireStaleFine() : "";
            // a biome map without EWD names: an older biomemap_names.json in the templates would read some of its colours as Expand World Data biomes
            if (plan.ContainsKey("biomemap.png") && !plan.ContainsKey(Ewd.EwdBiomeLegend.FileName))
                staleFine += RetireStaleTemplate(Ewd.EwdBiomeLegend.FileName, "the biome map this import replaced");
            // a complete design (heightmap.png + heightmap.cfg, or noise only: noisestack.json + heightmap.cfg) replaces the templates' design: an earlier file it does not
            // bring would shape the next new world (the launcher's Send to Game rule, bw_targets.stale_files; review RN-1)
            bool noiseOnly = plan.ContainsKey("heightmap.cfg") && plan.ContainsKey("noisestack.json") && !plan.ContainsKey("heightmap.png");
            if (noiseOnly)
                foreach (string n in new[] { "heightmap.png", MapFiles.HeightmapFine, "biomemap.png", Ewd.EwdBiomeLegend.FileName })
                    if (!plan.ContainsKey(n)) staleFine += RetireStaleTemplate(n, "an earlier design (this import is noise only and would lay its noise over it)");
            if (plan.ContainsKey("heightmap.cfg") && (plan.ContainsKey("heightmap.png") || noiseOnly))
                foreach (string n in DesignOnlyTemplates)
                    if (!plan.ContainsKey(n)) staleFine += RetireStaleTemplate(n, "an earlier design this import replaces");

            // ---- layers: current world only, as drafts ----
            string layerNote = "";
            if (layersToken != null)
            {
                if (WorldConfigStore.InWorld && !WorldConfigStore.IsRemoteClient && StudioAuthority.CanEditWorld)
                {
                    if (WorldConfigStore.WriteText("world_layers.json", layersToken.ToString(Formatting.Indented)) &&
                        WorldLayerManager.ReloadFromStore(forceDraft: true))
                        layerNote = $" {WorldLayerManager.AllLayers.Count} layer(s) added to this world as unbaked drafts.";
                }
                else
                {
                    skipped.Add("world_layers.json (layers belong to a world: import while that world is loaded)");
                }
            }

            // ---- one dispatch per written file; files the running world does not read (its own frozen copy shadows the global one) change nothing here ----
            var shadowed = new List<string>();
            bool effectiveWorldgen = false;
            foreach (string file in written)
            {
                string path = Path.Combine(WorldConfigStore.GlobalDir, file);
                if (WorldConfigStore.IsEffectivePath(path))
                {
                    ModuleRegistry.DispatchExternalFileChanged(path);
                    if (WorldConfigStore.IsWorldgenFile(file)) effectiveWorldgen = true;
                }
                else if (WorldConfigStore.InWorld)
                {
                    shadowed.Add(file);
                }
            }

            // ---- at most one terrain rebuild: only if a worldgen file the running world actually reads changed, and the world may legitimately change ----
            if (effectiveWorldgen && WorldConfigStore.InWorld && !WorldConfigStore.WorldgenLocked)
                TerrainEditHelper.InvalidateAndRebuildAllHeightmaps();

            var sb = new StringBuilder();
            sb.Append($"Imported '{name}' (v{(int)version}): wrote {written.Count} file(s) to the global templates ({string.Join(", ", written)}).");
            sb.Append(layerNote).Append(staleFine);
            if (bcNotes.Count > 0) sb.Append(" Better Continents: ").Append(string.Join("; ", bcNotes)).Append('.');
            if (sizeNotes.Count > 0) sb.Append(' ').Append(string.Join("; ", sizeNotes)).Append('.');
            if (written.Contains(WorldConfigStore.WorldSizeFileName, StringComparer.OrdinalIgnoreCase)) sb.Append(" The world size (world.json) applies to NEW worlds only: a world's size is fixed when it is created.");
            var newWorldsOnly = written.Where(n => WorldConfigStore.NewWorldsOnlyTemplates.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
            if (newWorldsOnly.Count > 0)
                sb.Append($" {string.Join(", ", newWorldsOnly)} go to NEW worlds only: a world that exists keeps the ground it was generated with (put the file in that world's profile folder by hand to change it).");
            if (skipped.Count > 0) sb.Append(" Skipped: ").Append(string.Join("; ", skipped)).Append('.');
            if (WorldConfigStore.InWorld)
            {
                if (shadowed.Count > 0)
                    sb.Append($" {shadowed.Count} of them ({string.Join(", ", shadowed)}) are shadowed by this world's own frozen copy, so they apply to NEW worlds only; nothing was rebuilt for them.");
                sb.Append(" Use 'Adopt global templates' to replace this world's copies (takes effect next load); new worlds snapshot the templates automatically.");
            }
            else
                sb.Append(" New worlds snapshot these templates when they are created.");
            LastReport = sb.ToString();
            BetterWorldsDirector.Log?.LogInfo("[ProjectImporter] " + LastReport);
            return written.Count > 0 || layersToken != null;
        }
        catch (Exception ex)
        {
            LastReport = "Import failed: " + ex.Message;
            BetterWorldsDirector.Log?.LogError($"[ProjectImporter] Failed to import project: {ex}");
            return false;
        }
    }

    private static void ReadFolder(string dir, Dictionary<string, byte[]> plan, ref JObject? layers, List<string> skipped, List<string>? bcNotes = null)
    {
        bcNotes ??= new List<string>();
        // terrain rasters (heightmap-fine.png is NOT a heightmap: it extends one, and is taken with the other map files below)
        if (File.Exists(Path.Combine(dir, "heightmap.png"))) plan["heightmap.png"] = File.ReadAllBytes(Path.Combine(dir, "heightmap.png"));
        if (File.Exists(Path.Combine(dir, "biomemap.png"))) plan["biomemap.png"] = File.ReadAllBytes(Path.Combine(dir, "biomemap.png"));

        // heightmap.cfg: the canonical one, else the first *.cfg (ordinal), written under the canonical name
        string cfg = Path.Combine(dir, "heightmap.cfg");
        if (!File.Exists(cfg))
        {
            var first = Directory.GetFiles(dir, "*.cfg").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).FirstOrDefault();
            if (first != null) cfg = Path.Combine(dir, first);
        }
        if (File.Exists(cfg)) plan["heightmap.cfg"] = File.ReadAllBytes(cfg);

        // the map registry's files: fine heights, forest, heat, the location map (MAPS-DESIGN 3.0 item 7)
        AddMapFiles(dir, plan, skipped);

        // the Tarn clear mask (BetterRoutes' clearmask.clear): a binary, taken byte for byte when its header reads like the Routes reader does
        AddClearMask(dir, plan, skipped);

        // canonical JSON (+ legacy names)
        foreach (string n in CanonicalJsonNames())
        {
            string p = Path.Combine(dir, n);
            if (File.Exists(p)) AddJson(plan, n, File.ReadAllText(p), skipped);
        }
        foreach (var kv in LegacyJsonNames)
        {
            string p = Path.Combine(dir, kv.Key);
            if (File.Exists(p) && !plan.ContainsKey(kv.Value)) AddJson(plan, kv.Value, File.ReadAllText(p), skipped);
        }
        // the world's size: into the TEMPLATES (a new world adopts it at creation; a world that exists keeps its own size)
        string sizeFile = Path.Combine(dir, WorldConfigStore.WorldSizeFileName);
        if (File.Exists(sizeFile)) AddWorldSize(plan, File.ReadAllText(sizeFile), skipped);

        // alt biomes (ALTBIOMES-DESIGN 2.4): the overlay and its legend are taken as they are (altbiomes.json came with the canonical JSON above); the loader reads them
        AddAltOverlay(dir, plan, skipped);

        // a Better Continents project's own settings (0.11.2, matrix 3.1 / 5.10-5.20 / 7.9): its biome legend, its alt-biome keys, the heights its heightmap was exported for
        AddBcBiomeLegend(dir, plan, skipped, bcNotes);
        AddBcAltBiomeKeys(plan, bcNotes);
        AddHeightmapRecord(plan, bcNotes);

        // the baked town layer (BAKE-DESIGN 3.11): into the templates; a NEW world takes it at creation (the Bakes module copies it), a world that exists never does
        AddBakedLayer(dir, plan, skipped);

        // layers are per world: same handling as a bundle's "world_layers.json" (imported as unbaked drafts when a world is loaded, otherwise reported as skipped)
        string layersFile = Path.Combine(dir, "world_layers.json");
        if (File.Exists(layersFile))
        {
            try
            {
                JToken lt = JToken.Parse(File.ReadAllText(layersFile));
                if (!(lt is JObject lobj)) skipped.Add("world_layers.json (not a JSON object)");
                else if (HasNonFinite(lobj)) skipped.Add("world_layers.json (contains NaN or Infinity)");
                else layers = lobj;
            }
            catch (Exception ex)
            {
                skipped.Add($"world_layers.json (not valid JSON: {ex.Message})");
            }
        }

    }

    /// <summary>
    /// The files of <see cref="MapFiles"/> a project folder holds, checked as an upload of that role would be (a real PNG of the right colour type, within the picture limits, or UTF-8 text). The fine
    /// heights are taken only with the heightmap they belong to; Better Continents files that have no consumer are listed with the reason; a folder that comes from a Better Continents export
    /// (it has export.cfg) writes its pins on the i / S grid, so the cfg gets <c>Location Pin Grid = Corner</c> unless it says otherwise.
    /// </summary>
    private static void AddMapFiles(string dir, Dictionary<string, byte[]> plan, List<string> skipped)
    {
        foreach (MapFileInfo f in MapFiles.All)
        {
            string path = Path.Combine(dir, f.Name);
            if (!File.Exists(path)) continue;
            if (MapFiles.SkippedOnImport.ContainsKey(f.Name)) continue;      // a row whose consumer has not landed yet: listed as skipped below
            try
            {
                var fi = new FileInfo(path);
                if (fi.Length > MaxMapFileBytes) { skipped.Add($"{f.Name} ({fi.Length / (1024 * 1024)} MiB is over the {MaxMapFileBytes / (1024 * 1024)} MiB a map file can have)"); continue; }
                if (f.Name.Equals(MapFiles.HeightmapFine, StringComparison.OrdinalIgnoreCase) && !plan.ContainsKey("heightmap.png"))
                {
                    skipped.Add("heightmap-fine.png (it adds bits to a heightmap.png, and this folder has none; it is not used as a heightmap)");
                    continue;
                }
                byte[] data = File.ReadAllBytes(path);
                if (f.IsPicture)
                {
                    string? why = PngValidator.Validate(f.Name, data);
                    if (why != null) { skipped.Add($"{f.Name} ({why})"); continue; }
                }
                else if (!IsPlainUtf8(data)) { skipped.Add($"{f.Name} (not UTF-8 text)"); continue; }
                plan[f.Name] = data;
            }
            catch (Exception ex) { skipped.Add($"{f.Name} ({ex.Message})"); }
        }
        foreach (var kv in MapFiles.SkippedOnImport)
            if (File.Exists(Path.Combine(dir, kv.Key))) skipped.Add($"{kv.Key} ({kv.Value})");
        foreach (string n in NoConsumerFiles)
            if (File.Exists(Path.Combine(dir, n))) skipped.Add(n + " (nothing in BetterWorlds uses it)");
        if (plan.ContainsKey(MapFiles.Locationmap) && File.Exists(Path.Combine(dir, "export.cfg")))
            EnsureCfgKey(plan, "Location Pin Grid", "Corner", skipped);
        AddSourcesColdMap(dir, plan, skipped);
        AddSourcesBcMaps(dir, plan, skipped);
        AddBcConfigDefaults(dir, plan, skipped);
    }

    /// <summary>
    /// Better Continents' other maps that a world export keeps only in its <c>sources/</c> (the location exclusion mask always; the others when the export left them out of the folder), taken under the
    /// canonical name when the folder has none of its own, each picture with the legend beside it. A map whose consumer has not landed yet is listed as skipped, as from the folder.
    /// </summary>
    private static void AddSourcesBcMaps(string dir, Dictionary<string, byte[]> plan, List<string> skipped)
    {
        foreach (var (name, legend) in BcUpgradeFiles.BcOtherMaps)
        {
            bool topLevel = plan.ContainsKey(name) || File.Exists(Path.Combine(dir, name)) || (name == MapFiles.LocationExclusionMask && File.Exists(Path.Combine(dir, MapFiles.LocationExclusionMaskShort)));
            if (topLevel) continue;
            string? path = BcUpgradeFiles.FindBcMap(dir, name);
            if (path == null) continue;
            string shown = "sources/" + Path.GetFileName(path);
            if (MapFiles.SkippedOnImport.TryGetValue(name, out string? why)) { skipped.Add($"{shown} ({why})"); continue; }
            try
            {
                if (new FileInfo(path).Length > MaxMapFileBytes) { skipped.Add($"{shown} (over the {MaxMapFileBytes / (1024 * 1024)} MiB a map file can have)"); continue; }
                byte[] data = File.ReadAllBytes(path);
                string? bad = PngValidator.Validate(name, data);
                if (bad != null) { skipped.Add($"{shown} ({bad})"); continue; }
                plan[name] = data;
                string? legendPath = legend != null ? Path.Combine(Path.GetDirectoryName(path)!, legend) : null;
                if (legendPath != null && File.Exists(legendPath))
                {
                    byte[] text = File.ReadAllBytes(legendPath);
                    if (IsPlainUtf8(text)) plan[legend!] = text; else skipped.Add($"sources/{legend} (not UTF-8 text)");
                }
            }
            catch (Exception ex) { skipped.Add($"{shown} ({ex.Message})"); }
        }
    }

    /// <summary>
    /// biomemap.txt (Better Continents' biome legend) beside the imported biomemap.png (matrix 3.1, <see cref="BcBiomeMapImport"/>): its Expand World Data biomes go into biomemap_names.json, and a legend
    /// BetterWorlds would read otherwise has the picture recoloured. A folder that brings its own biomemap_names.json (a BetterWorlds project) keeps it and its picture as they are.
    /// </summary>
    private static void AddBcBiomeLegend(string dir, Dictionary<string, byte[]> plan, List<string> skipped, List<string> notes)
    {
        if (!plan.TryGetValue("biomemap.png", out byte[]? png)) return;
        // a BetterWorlds project (the Studio's export) brings its biome map's EWD names beside it: they belong to that picture
        string own = Path.Combine(dir, Ewd.EwdBiomeLegend.FileName);
        if (!plan.ContainsKey(Ewd.EwdBiomeLegend.FileName) && File.Exists(own))
        {
            try
            {
                byte[] data = File.ReadAllBytes(own);
                Ewd.EwdBiomeLegend.Parse(IsPlainUtf8(data) ? new UTF8Encoding(false).GetString(data) : null, null, out string? bad);
                if (!IsPlainUtf8(data) || bad != null) skipped.Add($"{Ewd.EwdBiomeLegend.FileName} ({bad ?? "not UTF-8 text"})");
                else plan[Ewd.EwdBiomeLegend.FileName] = data;
            }
            catch (Exception ex) { skipped.Add($"{Ewd.EwdBiomeLegend.FileName} ({ex.Message})"); }
        }
        string legend = Path.Combine(dir, "biomemap.txt");
        if (!File.Exists(legend)) return;
        if (plan.ContainsKey(Ewd.EwdBiomeLegend.FileName) || File.Exists(own))
        {
            skipped.Add($"biomemap.txt (this folder has its own {Ewd.EwdBiomeLegend.FileName}, which is used)");
            return;
        }
        try
        {
            if (new FileInfo(legend).Length > MaxAltLegendBytes) { skipped.Add("biomemap.txt (over 1 MiB: not a legend)"); return; }
            BcBiomeMapImport.Result r = BcBiomeMapImport.Convert(png, File.ReadAllText(legend));
            if (r.Png != null) plan["biomemap.png"] = r.Png;
            if (r.NamesJson != null) plan[Ewd.EwdBiomeLegend.FileName] = new UTF8Encoding(false).GetBytes(r.NamesJson);
            notes.AddRange(r.Notes);
        }
        catch (Exception ex) { skipped.Add($"biomemap.txt ({ex.Message})"); }
    }

    /// <summary>
    /// Better Continents' alt-biome keys (its <c>[.. BetterContinents.AltBiomes]</c> section, in a BepInEx config or an export.cfg) into altbiomes.json, when the folder brings none (matrix 5.10, 5.12-5.20):
    /// Mode (PlantedOnly above all: an export's alt biomes as placed, with no random ones on top), Fixed Seed, Chance and Amount Multiplier, Region Size Scale, Distance Scale, Min Sector Thickness, Mean
    /// Sector Height, Fix Neighbour Check and Overrides (the text form). A key at Better Continents' default is left to BetterWorlds' own (its region size and distances follow a scaled layout). Grid
    /// (0.11.2, agent Z) is carried as written; a raw Better Continents config (its BepInEx config, not a world export's export.cfg, which always writes it) that leaves it out gets Better Continents'
    /// default, WorldEdge, written explicitly, so an old Better Continents world brought over samples its alt-biome grid as it did (it matters only on a world on the game's 10,500 m grid).
    /// </summary>
    private static void AddBcAltBiomeKeys(Dictionary<string, byte[]> plan, List<string> notes)
    {
        if (plan.ContainsKey("altbiomes.json") || !plan.TryGetValue("heightmap.cfg", out byte[]? cfg)) return;
        string? json = BcAltBiomeJson(new UTF8Encoding(false).GetString(cfg), notes);
        if (json != null) plan["altbiomes.json"] = new UTF8Encoding(false).GetBytes(json);
    }

    /// <summary>The keys of one section of a BepInEx-style cfg (its header ends with <paramref name="suffix"/>, any case; "[08 BetterContinents.AltBiomes]"), the last line of a key winning; null without the section.</summary>
    internal static Dictionary<string, string>? CfgSection(string text, string suffix)
    {
        Dictionary<string, string>? keys = null;
        bool inside = false;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim().TrimStart('﻿');
            if (line.StartsWith("[", StringComparison.Ordinal))
            {
                int close = line.IndexOf(']');
                inside = close > 0 && line.Substring(1, close - 1).Trim().EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
                if (inside) keys ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            if (!inside || line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            keys![line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
        }
        return keys;
    }

    /// <summary>A raw Better Continents config: its own BepInEx config (<see cref="IsBcConfigText"/>), not a world export's export.cfg (which starts "## Better Continents world export of").</summary>
    internal static bool IsRawBcConfigText(string text)
        => IsBcConfigText(text) && text.IndexOf("## Better Continents world export", StringComparison.OrdinalIgnoreCase) < 0;

    /// <summary>altbiomes.json from a cfg's alt-biome section (see <see cref="AddBcAltBiomeKeys"/>), or null when it says nothing BetterWorlds' defaults do not. Pure.</summary>
    internal static string? BcAltBiomeJson(string cfgText, List<string> notes)
    {
        bool rawBc = IsRawBcConfigText(cfgText);
        Dictionary<string, string>? keys = CfgSection(cfgText, "BetterContinents.AltBiomes") ?? (rawBc ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : null);
        if (keys == null) return null;
        string? gridText = keys.TryGetValue("Grid", out string? gridKey) ? gridKey.Trim() : rawBc ? "WorldEdge" : null;
        keys.Remove("Grid");
        var o = new JObject();
        var said = new List<string>();
        if (gridText != null)
        {
            string? g = gridText.Equals("WorldEdge", StringComparison.OrdinalIgnoreCase) ? "WorldEdge" : gridText.Equals("Vanilla", StringComparison.OrdinalIgnoreCase) ? "Vanilla" : null;
            if (g == null) notes.Add($"alt biomes: the cfg's Grid '{gridText}' is not WorldEdge or Vanilla; not carried");
            else { o["Grid"] = g; said.Add("Grid " + g + (gridKey == null ? " (Better Continents' default; the cfg leaves it out)" : "")); }
        }
        if (keys.TryGetValue("Mode", out string? mode))
        {
            string m = mode.Replace(" ", "").ToLowerInvariant();
            string? canonical = m == "random" ? "Random" : m == "plantedonly" ? "PlantedOnly" : m == "off" ? "Off" : null;
            if (canonical == null) notes.Add($"alt biomes: the cfg's Mode '{mode}' is not Random, PlantedOnly or Off; left to altbiomes.json's default");
            else { o["Mode"] = canonical; said.Add("Mode " + canonical); }
        }
        if (keys.TryGetValue("Fixed Seed", out string? seed) && AltBiomes.AltBiomeOptions.TryParseSeed(seed, out _)) { o["FixedSeed"] = seed.Trim(); said.Add("Fixed Seed " + seed.Trim()); }
        void Number(string key, string field, float bcDefault)
        {
            if (!keys!.TryGetValue(key, out string? text)) return;
            if (!float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) || float.IsNaN(v) || float.IsInfinity(v))
            {
                notes.Add($"alt biomes: {key} = '{text}' is not a number; not carried");
                return;
            }
            if (v == bcDefault) return;
            o[field] = (double)v;
            said.Add(key + " " + text.Trim());
        }
        void Flag(string key, string field)
        {
            if (!keys!.TryGetValue(key, out string? text)) return;
            if (!bool.TryParse(text, out bool b)) { notes.Add($"alt biomes: {key} = '{text}' is not true or false; not carried"); return; }
            if (!b) return;
            o[field] = true;
            said.Add(key);
        }
        Number("Chance Multiplier", "ChanceMultiplier", 1f);
        Number("Amount Multiplier", "AmountMultiplier", 1f);
        Number("Region Size Scale", "RegionSizeScale", 1f);
        Number("Distance Scale", "DistanceScale", 1f);
        Number("Min Sector Thickness", "MinSectorThickness", 0f);
        Flag("Mean Sector Height", "MeanSectorHeight");
        Flag("Fix Neighbour Check", "FixNeighbourCheck");
        if (keys.TryGetValue("Overrides", out string? overrides) && overrides.Trim().Length > 0) { o["Overrides"] = overrides.Trim(); said.Add("Overrides"); }
        if (said.Count == 0) return null;
        if (!AltBiomes.AltBiomeOptions.TryParse(o.ToString(Formatting.None), out AltBiomes.AltBiomeOptions options, out string? error, out string? clamp))
        {
            notes.Add("alt biomes: the cfg's keys could not be read (" + error + "); altbiomes.json not written");
            return null;
        }
        notes.Add("alt biomes from the cfg into altbiomes.json: " + string.Join(", ", said) + (clamp != null ? " (" + clamp + ")" : ""));
        return options.ToJson();
    }

    /// <summary>
    /// The heights a Better Continents world export's heightmap.png was made for (its tEXt record, <see cref="MapCfg.TryHeightmapRecord"/>; matrix 7.9): a cfg without a Heightmap Amount (or Sea Level
    /// Adjustment) gets the record's, a folder without a cfg gets one with both, and a cfg that says other values keeps them, with a warning (the land would sit higher or lower than it was made).
    /// </summary>
    private static void AddHeightmapRecord(Dictionary<string, byte[]> plan, List<string> notes)
    {
        if (!plan.TryGetValue("heightmap.png", out byte[]? png) || !PngHeader.TryRead(png, out PngHeader? header, out _) || header == null) return;
        if (!MapCfg.TryHeightmapRecord(header.Texts, out float amount, out float sea)) return;
        string F(float v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        if (!plan.TryGetValue("heightmap.cfg", out byte[]? bytes))
        {
            plan["heightmap.cfg"] = new UTF8Encoding(false).GetBytes($"## The heights heightmap.png was exported for (its record)\n{MapCfg.HeightmapAmount} = {F(amount)}\n{MapCfg.SeaLevelAdjustment} = {F(sea)}\n");
            notes.Add($"heightmap.png was exported for Heightmap Amount {F(amount)} and Sea Level Adjustment {F(sea)}: written into a new heightmap.cfg");
            return;
        }
        MapCfg cfg = MapCfg.Parse(new UTF8Encoding(false).GetString(bytes));
        var filled = new List<string>();
        if (!cfg.TryHeightmapAmount(out float cfgAmount)) { EnsureCfgKey(plan, MapCfg.HeightmapAmount, F(amount), new List<string>()); filled.Add("Heightmap Amount " + F(amount)); cfgAmount = amount; }
        if (!cfg.TryFloat(MapCfg.SeaLevelAdjustment, out float cfgSea)) { EnsureCfgKey(plan, MapCfg.SeaLevelAdjustment, F(sea), new List<string>()); filled.Add("Sea Level Adjustment " + F(sea)); cfgSea = sea; }
        if (filled.Count > 0) notes.Add("heightmap.cfg had no " + string.Join(" or ", filled.Select(f => f.Substring(0, f.LastIndexOf(' ')))) + ": the heightmap's record gives " + string.Join(", ", filled));
        string? mismatch = MapCfg.HeightmapRecordMismatch(amount, sea, cfgAmount, cfgSea, "heightmap.png");
        if (mismatch != null)
        {
            notes.Add(mismatch);
            BetterWorldsDirector.Log?.LogWarning("[ProjectImporter] " + mismatch);
        }
    }

    /// <summary>
    /// A raw Better Continents project (its BepInEx config, not a world export): where its cfg leaves out a terrain key whose missing value means something else in Better Continents than in BetterWorlds
    /// (CONTRACT-BC format 6), Better Continents' value is written into the cfg, so the new world made from it is shaped as Better Continents shaped it: <c>Mountains Allowed At Center</c> (missing = false in
    /// Better Continents, true in BetterWorlds) and <c>Map Edge Drop-off</c> (missing = true in Better Continents, its rim drop in the heights; missing in BetterWorlds = BetterWorlds' own edge). A world export
    /// (export.cfg) holds heights that are already clamped and writes its own Map Edge Drop-off; a BetterWorlds cfg means BetterWorlds' defaults.
    /// </summary>
    private static void AddBcConfigDefaults(string dir, Dictionary<string, byte[]> plan, List<string> skipped)
    {
        if (File.Exists(Path.Combine(dir, "export.cfg")) || !plan.TryGetValue("heightmap.cfg", out byte[]? bytes)) return;
        string text = new UTF8Encoding(false).GetString(bytes);
        if (!IsBcConfigText(text)) return;
        EnsureCfgKey(plan, MapCfg.MountainsAllowedAtCenter, "false", skipped);
        EnsureCfgKey(plan, MapCfg.MapEdgeDropoff, "true", skipped);
    }

    /// <summary>True for the text of Better Continents' own BepInEx config (a <c>[.. BetterContinents.*]</c> section, or a key only that config has), as opposed to a BetterWorlds heightmap.cfg or a world export's.</summary>
    internal static bool IsBcConfigText(string text)
        => Regex.IsMatch(text, @"^\s*\[[^\]\r\n]*BetterContinents\.", RegexOptions.Multiline)
           || Regex.IsMatch(text, @"^\s*(Heightmap File|Biomemap File|Selected Preset|Config Version)\s*=", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    /// <summary>
    /// A Better Continents export samples no cold map: a world's own cold map is only in the export's <c>sources/</c> (the image as its settings keep it, over the same square as the exported maps).
    /// It is taken as coldmap.png when the folder has none of its own, with <c>Coldmap Scale</c> from <c>sources/bc-settings.txt</c> ("Coldmap scale 10"; Better Continents' default 10 otherwise).
    /// </summary>
    private static void AddSourcesColdMap(string dir, Dictionary<string, byte[]> plan, List<string> skipped)
    {
        string path = Path.Combine(dir, "sources", MapFiles.Coldmap);
        if (plan.ContainsKey(MapFiles.Coldmap) || File.Exists(Path.Combine(dir, MapFiles.Coldmap)) || !File.Exists(path)) return;
        try
        {
            if (new FileInfo(path).Length > MaxMapFileBytes) { skipped.Add($"sources/{MapFiles.Coldmap} (over the {MaxMapFileBytes / (1024 * 1024)} MiB a map file can have)"); return; }
            byte[] data = File.ReadAllBytes(path);
            string? why = PngValidator.Validate(MapFiles.Coldmap, data);
            if (why != null) { skipped.Add($"sources/{MapFiles.Coldmap} ({why})"); return; }
            plan[MapFiles.Coldmap] = data;
            float scale = BcSettingsColdmapScale(Path.Combine(dir, "sources", "bc-settings.txt")) ?? ColdMapData.DefaultScale;
            EnsureCfgKey(plan, MapCfg.ColdmapScale, scale.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), skipped,
                         "this folder has no cfg to put it in; the cold map is read at Coldmap Scale 10");
        }
        catch (Exception ex) { skipped.Add($"sources/{MapFiles.Coldmap} ({ex.Message})"); }
    }

    /// <summary>The "Coldmap scale X" line of Better Continents' settings dump (written in the culture of the machine that exported: a decimal comma is read too); null without one.</summary>
    internal static float? BcSettingsColdmapScale(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            foreach (string line in File.ReadAllLines(path))
            {
                Match m = Regex.Match(line, @"^\s*Coldmap scale\s+(-?[0-9]+(?:[.,][0-9]+)?)\s*$", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                if (float.TryParse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) && v >= 0f && v <= ColdMapData.MaxScale)
                    return v;
            }
        }
        catch (Exception) { /* no scale: the default */ }
        return null;
    }

    /// <summary>clearmask.clear of a project folder into the templates (a new world adopts it at creation; a world that exists never does). A file the reader would refuse is listed as skipped with the reason.</summary>
    private static void AddClearMask(string dir, Dictionary<string, byte[]> plan, List<string> skipped)
    {
        string path = Path.Combine(dir, ClearMaskFile.FileName);
        if (!File.Exists(path)) return;
        try
        {
            long length = new FileInfo(path).Length;
            if (length > DesignMode.MaxUploadFileBytes) { skipped.Add($"{ClearMaskFile.FileName} ({length / (1024 * 1024)} MiB is over the {DesignMode.MaxUploadFileBytes / (1024 * 1024)} MiB a clear mask can have)"); return; }
            byte[] data = File.ReadAllBytes(path);
            string? why = ClearMaskFile.Check(data);
            if (why != null) skipped.Add($"{ClearMaskFile.FileName} ({why})"); else plan[ClearMaskFile.FileName] = data;
        }
        catch (Exception ex) { skipped.Add($"{ClearMaskFile.FileName} ({ex.Message})"); }
    }

    private static bool IsPlainUtf8(byte[] data)
    {
        if (data.Length > 1024 * 1024 || Array.IndexOf(data, (byte)0) >= 0) return false;
        try { new UTF8Encoding(false, true).GetString(data); return true; }
        catch (ArgumentException) { return false; }
    }

    /// <summary>Adds <c>Key = Value</c> to the cfg that is going into the templates unless it already has that key (the folder's own value wins). No cfg in the plan: nothing is written, the report says so.</summary>
    private static void EnsureCfgKey(Dictionary<string, byte[]> plan, string key, string value, List<string> skipped, string whyNoCfg = "this folder has no cfg to put it in; the location map is read with exact pins")
    {
        if (!plan.TryGetValue("heightmap.cfg", out byte[]? bytes))
        {
            skipped.Add($"{key} ({whyNoCfg})");
            return;
        }
        string text = new UTF8Encoding(false).GetString(bytes);
        if (Regex.IsMatch(text, @"^\s*" + Regex.Escape(key) + @"\s*=", RegexOptions.Multiline | RegexOptions.IgnoreCase)) return;
        if (text.Length > 0 && !text.EndsWith("\n", StringComparison.Ordinal)) text += "\n";
        plan["heightmap.cfg"] = new UTF8Encoding(false).GetBytes(text + key + " = " + value + "\n");
    }

    /// <summary>The maps that belong to one design: a complete design that does not bring one puts the templates' earlier copy aside (as the launcher's STALE_WITH_DESIGN and STALE_BC_MAPS).</summary>
    private static readonly string[] DesignOnlyTemplates =
    {
        MapFiles.Roughmap, MapFiles.Heatmap, MapFiles.Coldmap, MapFiles.Lavamap, "noisestack.json", MapFiles.Forestmap,
        MapFiles.Spawnmap, MapFiles.SpawnmapLegend, MapFiles.Vegetationmap, MapFiles.VegetationmapLegend, MapFiles.LocationExclusionMask, MapFiles.LocationExclusionMaskShort,
        MapFiles.Paintmap, MapFiles.PaintmapLegend, MapFiles.Mossmap, MapFiles.Terrainmap, MapFiles.TerrainmapLegend,
    };

    /// <summary>A template the import makes wrong (named by <paramref name="why"/>) is put aside as &lt;name&gt;.bak. Returns what to tell the user ("" when there was none).</summary>
    private static string RetireStaleTemplate(string name, string why)
    {
        try
        {
            string path = Path.Combine(WorldConfigStore.GlobalDir, name);
            if (!File.Exists(path)) return "";
            string bak = path + ".bak";
            if (File.Exists(bak)) File.Delete(bak);
            File.Move(path, bak);
            return $" The earlier {name} in the templates belonged to {why}; it was put aside as {name}.bak.";
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[ProjectImporter] Could not put the old {name} aside: {ex.Message}");
            return $" The templates still hold an earlier {name} that does not belong to this import: delete it by hand.";
        }
    }

    /// <summary>
    /// A new heightmap.png in the templates makes the old heightmap-fine.png there wrong (its bits belong to the old picture, and the fine file is tied to its heightmap by CRC-32). It is put aside as
    /// heightmap-fine.png.bak unless the same import brought a new one. Returns what to tell the user ("" when there was none).
    /// </summary>
    private static string RetireStaleFine()
    {
        try
        {
            string path = Path.Combine(WorldConfigStore.GlobalDir, MapFiles.HeightmapFine);
            if (!File.Exists(path)) return "";
            string bak = path + ".bak";
            if (File.Exists(bak)) File.Delete(bak);
            File.Move(path, bak);
            return " The earlier heightmap-fine.png in the templates belonged to the heightmap this import replaced; it was put aside as heightmap-fine.png.bak.";
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[ProjectImporter] Could not put the old heightmap-fine.png aside: {ex.Message}");
            return " The templates still hold an earlier heightmap-fine.png that does not belong to this heightmap: delete it by hand.";
        }
    }

    private static void ReadBundle(string file, Dictionary<string, byte[]> plan, ref JObject? layers, List<string> skipped)
    {
        JObject root;
        try
        {
            root = JObject.Parse(File.ReadAllText(file));
        }
        catch (Exception ex)
        {
            skipped.Add($"{Path.GetFileName(file)} (not valid JSON: {ex.Message})");
            return;
        }
        if (!(root["files"] is JObject files))
        {
            skipped.Add($"{Path.GetFileName(file)} (no \"files\" object)");
            return;
        }
        foreach (var prop in files.Properties())
        {
            string canonical = LegacyJsonNames.TryGetValue(prop.Name, out var mapped) ? mapped : prop.Name;
            if (WorldConfigStore.IsWorldSizeFile(canonical))
            {
                AddWorldSize(plan, prop.Value.ToString(Formatting.None), skipped);
                continue;
            }
            if (Array.IndexOf(LiveBridgeServer.AllowedJsonFiles, canonical) < 0)
            {
                skipped.Add($"{prop.Name} (not a canonical config file)");
                continue;
            }
            if (!(prop.Value is JObject obj))
            {
                skipped.Add($"{prop.Name} (not a JSON object)");
                continue;
            }
            if (HasNonFinite(obj))
            {
                skipped.Add($"{prop.Name} (contains NaN or Infinity)");
                continue;
            }
            if (canonical == "world_layers.json") layers = obj;
            else plan[canonical] = Encoding.UTF8.GetBytes(obj.ToString(Formatting.Indented));
        }
    }

    /// <summary>The baked layer is a Deflate-heavy binary of up to this size (BakedFormat.MaxLayer = Xfer.MaxBlobBytes = WorldConfigStore.MaxReadBytes).</summary>
    private const long MaxBakedLayerBytes = 256L * 1024 * 1024;

    /// <summary>
    /// <c>placements.bcp</c> of a project folder (Better Continents' own exporter writes it, and so does a town compiler): a layer file, magic <c>BCPL</c>. Only the header is looked at here (the Bakes
    /// module checks the whole file, CRC included, when a world loads it): a file that is not a layer, or is over the format's limit, is skipped with the reason.
    /// </summary>
    private static void AddBakedLayer(string dir, Dictionary<string, byte[]> plan, List<string> skipped)
    {
        string path = Path.Combine(dir, "placements.bcp");
        if (!File.Exists(path)) return;
        try
        {
            var fi = new FileInfo(path);
            if (fi.Length > MaxBakedLayerBytes) { skipped.Add($"placements.bcp ({fi.Length / (1024 * 1024)} MiB is over the 256 MiB a layer can have)"); return; }
            if (fi.Length < 36) { skipped.Add("placements.bcp (under 36 bytes: not a baked layer)"); return; }
            byte[] data = File.ReadAllBytes(path);
            if (data[0] != (byte)'B' || data[1] != (byte)'C' || data[2] != (byte)'P' || data[3] != (byte)'L') { skipped.Add("placements.bcp (not a baked layer: it does not start with BCPL)"); return; }
            plan["placements.bcp"] = data;
        }
        catch (Exception ex) { skipped.Add("placements.bcp (" + ex.Message + ")"); }
    }

    /// <summary>Largest legend text taken (a legend is a few hundred lines at most).</summary>
    private const long MaxAltLegendBytes = 1L * 1024 * 1024;

    /// <summary>
    /// BC10's alt-biome overlay: altbiomemap.png (checked as an upload would be: a real PNG of a size the decoder takes) and altbiomemap.txt (its legend, UTF-8 text; BC10 writes it next to the PNG).
    /// Both go to the templates like the other worldgen files; a new world adopts them. A bad file is skipped with the reason, never imported half.
    /// </summary>
    private static void AddAltOverlay(string dir, Dictionary<string, byte[]> plan, List<string> skipped)
    {
        string png = Path.Combine(dir, "altbiomemap.png");
        if (File.Exists(png))
        {
            try
            {
                byte[] data = File.ReadAllBytes(png);
                string? why = PngValidator.Validate("altbiomemap.png", data);
                if (why == null) plan["altbiomemap.png"] = data; else skipped.Add("altbiomemap.png (" + why + ")");
            }
            catch (Exception ex) { skipped.Add("altbiomemap.png (" + ex.Message + ")"); }
        }
        string txt = Path.Combine(dir, "altbiomemap.txt");
        if (File.Exists(txt))
        {
            try
            {
                var fi = new FileInfo(txt);
                if (fi.Length > MaxAltLegendBytes) skipped.Add("altbiomemap.txt (over 1 MiB: not a legend)");
                else plan["altbiomemap.txt"] = File.ReadAllBytes(txt);
            }
            catch (Exception ex) { skipped.Add("altbiomemap.txt (" + ex.Message + ")"); }
        }
    }

    /// <summary>world.json of a project, checked and rewritten in its canonical form (clamped to what a world can be; <see cref="WorldSizeControl.Parse(string?, string, out bool)"/> logs what it changed).</summary>
    private static void AddWorldSize(Dictionary<string, byte[]> plan, string text, List<string> skipped)
    {
        WorldGeometry g = WorldSizeControl.Parse(text, "world.json of the project", out bool readable);
        if (!readable) { skipped.Add("world.json (not a valid world.json)"); return; }
        plan[WorldConfigStore.WorldSizeFileName] = Encoding.UTF8.GetBytes(g.ToJson());
    }

    /// <summary>
    /// A project with a heightmap.cfg (a Better Continents export.cfg among them) but no world.json: the size its maps were made for goes into the template too, so a new world is as big as
    /// the maps it adopts. Layout is "vanilla" for a Better Continents v11 project (made before the scaled layout), otherwise "scaled". Nothing is derived without a World Size / Edge Size key.
    /// </summary>
    private static void DeriveWorldSize(Dictionary<string, byte[]> plan, WorldProjectVersion version, List<string> notes)
    {
        if (plan.ContainsKey(WorldConfigStore.WorldSizeFileName) || !plan.TryGetValue("heightmap.cfg", out byte[]? cfg)) return;
        double? radius = null, edge = null;
        foreach (string rawLine in Encoding.UTF8.GetString(cfg).Split('\n'))
        {
            string line = rawLine.Trim();
            int eq = line.IndexOf('=');
            if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line[0] == '[' || eq < 0) continue;
            string key = line.Substring(0, eq).Trim();
            if (!double.TryParse(line.Substring(eq + 1).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v)) continue;
            if (key.Equals("World Size", StringComparison.OrdinalIgnoreCase)) radius = v;
            else if (key.Equals("Edge Size", StringComparison.OrdinalIgnoreCase)) edge = v;
        }
        if (radius == null && edge == null) return;
        WorldGeometry g = WorldGeometry.Create(radius ?? WorldGeometry.VanillaWorldRadius, edge ?? WorldGeometry.VanillaEdgeSize, version != WorldProjectVersion.Version11_Keyed, out string? clamp);
        plan[WorldConfigStore.WorldSizeFileName] = Encoding.UTF8.GetBytes(g.ToJson());
        notes.Add($"world.json made from the maps' cfg: {g}" + (clamp != null ? $" ({clamp})" : ""));
    }

    private static void AddJson(Dictionary<string, byte[]> plan, string canonical, string text, List<string> skipped)
    {
        try
        {
            JToken t = JToken.Parse(text);
            if (HasNonFinite(t)) { skipped.Add(canonical + " (contains NaN or Infinity)"); return; }
            if (canonical == "world_layers.json") { skipped.Add("world_layers.json (layers import into a loaded world only)"); return; }      // defensive: folders and bundles hand layers over separately
            plan[canonical] = Encoding.UTF8.GetBytes(t.ToString(Formatting.Indented));
        }
        catch (Exception ex)
        {
            skipped.Add($"{canonical} (not valid JSON: {ex.Message})");
        }
    }

    private static bool HasNonFinite(JToken token)
    {
        if (token is JValue v)
        {
            if (v.Type != JTokenType.Float) return false;
            double d = Convert.ToDouble(v.Value, System.Globalization.CultureInfo.InvariantCulture);
            return double.IsNaN(d) || double.IsInfinity(d);
        }
        foreach (JToken c in token.Children())
            if (HasNonFinite(c)) return true;
        return false;
    }
}

/// <summary>
/// A Better Continents biome legend (<c>biomemap.txt</c>, BC10's <c>ImageMapBiome</c>) turned into what BetterWorlds reads (matrix 3.1): the Expand World Data biomes it names go into <c>biomemap_names.json</c>
/// (CONTRACT 0.11.2 format 3: exact colours that never collide with black, the nine base colours or the 32 alt-biome colours), and a picture whose legend BetterWorlds would read otherwise (custom colours for
/// the game's biomes, a legend that leaves some out, an EWD colour that collides) is recoloured pixel by pixel with Better Continents' own rule: the legend colour NEAREST to the pixel (the first of those as
/// near), an unknown name's colour being None. A legend in the default colours (what a world export writes) changes no pixel. Used by the folder import (<see cref="ProjectImporter"/>) and the upgrade
/// (<see cref="BcUpgradeFiles.ConvertBiomeLegend"/>); <c>tools/betterworlds.py --migrate</c> follows the same rules (test vectors in fix/i0112/vectors). Pure: no Unity.
/// </summary>
public static class BcBiomeMapImport
{
    /// <summary>The game's biomes in Better Continents' default legend order, with BetterWorlds' colours (the same as Better Continents' defaults): None first.</summary>
    internal static readonly (string Name, int Rgb)[] Vanilla =
    {
        ("None", 0x000000), ("Meadows", 0x00FF00), ("BlackForest", 0x007F00), ("Swamp", 0x7F7F00), ("Mountain", 0xFFFFFF), ("Plains", 0xFFFF00), ("Mistlands", 0x7F7F7F),
        ("AshLands", 0xFF0000), ("DeepNorth", 0x00FFFF), ("Ocean", 0x0000FF),
    };

    // Heightmap.Biome's numbers for the game's biomes (a legend may name a biome by its number).
    private static readonly Dictionary<int, string> VanillaByNumber = new()
    {
        [0] = "None", [1] = "Meadows", [2] = "Swamp", [4] = "Mountain", [8] = "BlackForest", [16] = "Plains", [32] = "AshLands", [64] = "DeepNorth", [256] = "Ocean", [512] = "Mistlands",
    };

    /// <summary>Better Continents' export colours for the biomes Expand World Data adds (ImageMapBiome.AddedBiomeColors): tried first for an EWD biome whose own colour cannot be used.</summary>
    internal static readonly int[] AddedColours =
    {
        0xFF00FF, 0x004488, 0x4477FF, 0x44FF77, 0x770044, 0xFF4477, 0x8811CC, 0xCC88EE, 0xCCEE77, 0x88EEDD, 0x88FF11, 0xFF8811,
        0x00AABB, 0x00BB55, 0xBB4433, 0x445544, 0xEE9999, 0x3300AA, 0xDD00AA, 0x55BB33, 0x110055, 0xBB9944, 0x00FFAA,
    };

    /// <summary>One legend entry as read: a game biome (by its canonical name), an EWD biome (by its name), or a name that reads as None.</summary>
    public sealed class Entry
    {
        public string Key = "";
        public bool IsVanilla;
        public int Rgb;
    }

    /// <summary>What a legend says (BC10's ParseLegend): the colours by biome in the legend's order (a biome listed again keeps its place and takes its last colour), then the names that read as None.</summary>
    public sealed class Legend
    {
        public readonly List<Entry> Colors = new();
        public readonly List<(string Name, int Rgb)> Unresolved = new();
        public readonly List<string> Errors = new();
    }

    /// <summary>The game biome a legend name means (any case; "Black Forest", "deep_north" too; a number of the game's), or null: then it is an Expand World Data name (or, a number of another biome, nothing).</summary>
    internal static string? VanillaName(string name, out bool number)
    {
        number = false;
        name = name.Trim();
        foreach (var v in Vanilla)
            if (string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)) return v.Name;
        if (int.TryParse(name, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n))
        {
            number = true;
            return VanillaByNumber.TryGetValue(n, out string? byNumber) ? byNumber : null;
        }
        string loose = new string(name.Where(ch => ch != ' ' && ch != '_' && ch != '-').ToArray());
        if (loose.Length > 0 && loose != name) return VanillaName(loose, out number);
        return null;
    }

    /// <summary>
    /// BC10's strict colour (Legends.TryParseColor32): a hex colour (ImageSharp's TryParseHex: 3, 4, 6 or 8 digits, '#' optional; alpha is dropped) or at least three comma-separated numbers 0 to 255 (a
    /// fourth is alpha). 0xRRGGBB, or false.
    /// </summary>
    internal static bool TryParseColour(string text, out int rgb)
    {
        rgb = 0;
        text = text.Trim();
        string[] split = text.Split(',');
        if (split.Length == 1)
        {
            string hex = text.StartsWith("#", StringComparison.Ordinal) ? text.Substring(1) : text;
            if (hex.Length == 0 || !hex.All(Uri.IsHexDigit)) return false;
            if (hex.Length == 3 || hex.Length == 4) hex = new string(new[] { hex[0], hex[0], hex[1], hex[1], hex[2], hex[2] });
            else if (hex.Length == 8) hex = hex.Substring(0, 6);
            else if (hex.Length != 6) return false;
            rgb = int.Parse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }
        if (split.Length < 3) return false;
        int[] parts = new int[4];
        for (int i = 0; i < Math.Min(split.Length, 4); i++)
        {
            if (!byte.TryParse(split[i].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out byte b)) return false;
            parts[i] = b;
        }
        rgb = (parts[0] << 16) | (parts[1] << 8) | parts[2];
        return true;
    }

    /// <summary>Reads a biomemap.txt as BC10 does: its lines joined with '|' and split there again; blank and '#' lines skipped; an entry is "name: colour" with exactly one ':'. Never throws.</summary>
    public static Legend Parse(string? text)
    {
        var legend = new Legend();
        if (text == null) text = "";
        foreach (string raw in text.Replace("\r\n", "\n").Split('\n').SelectMany(l => l.Split('|')))
        {
            string probe = raw.Trim().TrimStart('﻿', '​').Trim();
            if (probe.Length == 0 || probe[0] == '#') continue;
            string line = raw.Trim();
            string[] s = line.Split(':');
            if (s.Length != 2) { legend.Errors.Add($"'{line}' is not 'name: colour'"); continue; }
            string? vanilla = VanillaName(s[0], out bool number);
            if (!TryParseColour(s[1], out int rgb))
            {
                if (vanilla != null)
                {
                    legend.Errors.Add($"'{line}': not a colour, {vanilla}'s default colour is used");
                    Put(legend, vanilla, true, Vanilla.First(v => v.Name == vanilla).Rgb);
                }
                else legend.Errors.Add($"'{line}': not a colour, skipped");
                continue;
            }
            if (vanilla != null) Put(legend, vanilla, true, rgb);
            else if (number || s[0].Trim().Length == 0)
            {
                legend.Errors.Add($"'{line}': '{s[0].Trim()}' names no biome that can be read without Expand World Data's numbering; its colour reads as None");
                legend.Unresolved.Add((s[0].Trim(), rgb));
            }
            else Put(legend, s[0].Trim(), false, rgb);
        }
        if (legend.Colors.Count == 0)
            foreach (var v in Vanilla) Put(legend, v.Name, true, v.Rgb);
        return legend;
    }

    private static void Put(Legend legend, string key, bool vanilla, int rgb)
    {
        Entry? e = legend.Colors.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));
        if (e != null) { e.Rgb = rgb; return; }
        legend.Colors.Add(new Entry { Key = key, IsVanilla = vanilla, Rgb = rgb });
    }

    /// <summary>Black on the biome map (no opinion): every channel below 8.</summary>
    internal static bool IsBlack(int rgb) => ((rgb >> 16) & 255) < 8 && ((rgb >> 8) & 255) < 8 && (rgb & 255) < 8;

    /// <summary>
    /// A colour an EWD biome may not have on BetterWorlds' biome map: near black (every channel under 8, "no opinion"), or within 20 RGB units of one of the nine base colours or the 32
    /// alt-biome colours. That is the Studio's rule (tools/ewd.js assignColours), so a Load from Game round trip keeps every colour an import gives (review R5-1: Better Continents' own
    /// EE9999 is 17.5 units from the alt colour FF969C).
    /// </summary>
    internal static bool IsReserved(int rgb)
    {
        rgb &= 0xFFFFFF;
        if (IsBlack(rgb)) return true;
        foreach (var v in Vanilla)
            if (v.Rgb != 0 && DistSq(rgb, v.Rgb) <= 400) return true;
        foreach (var a in AltBiomes.AltBiomePalette.All)
            if (DistSq(rgb, a.Rgb) <= 400) return true;
        return false;
    }

    /// <summary>Within 3 RGB units of a colour another EWD biome already has (the Studio's spacing between EWD colours).</summary>
    private static bool NearUsed(HashSet<int> used, int rgb) => used.Any(u => DistSq(u, rgb) < 9);

    private static int DistSq(int a, int b)
    {
        int dr = ((a >> 16) & 255) - ((b >> 16) & 255), dg = ((a >> 8) & 255) - ((b >> 8) & 255), db = (a & 255) - (b & 255);
        return dr * dr + dg * dg + db * db;
    }

    /// <summary>The plan for a legend: the output colour of each entry (in <see cref="Legend.Colors"/> order), the EWD entries for biomemap_names.json, and why the picture must be recoloured (null: it need not).</summary>
    public sealed class Plan
    {
        public readonly List<int> Output = new();
        public readonly List<(string Name, int Rgb)> Ewd = new();
        public string? RecolourReason;
    }

    /// <summary>What each legend entry becomes (pure; the same in tools/betterworlds.py). An EWD biome keeps its colour when it is free, else takes the first free of <see cref="AddedColours"/>, then of a 32-step grid.</summary>
    public static Plan MakePlan(Legend legend)
    {
        var plan = new Plan();
        var reasons = new List<string>();
        var used = new HashSet<int>();
        foreach (Entry e in legend.Colors)
        {
            if (e.IsVanilla)
            {
                int bw = Vanilla.First(v => v.Name == e.Key).Rgb;
                plan.Output.Add(bw);
                if (e.Key == "None" ? !IsBlack(e.Rgb) : e.Rgb != bw) reasons.Add($"{e.Key} is {Hex(e.Rgb)}, BetterWorlds' {Hex(bw)}");
                continue;
            }
            int rgb = e.Rgb & 0xFFFFFF;
            if (IsReserved(rgb) || NearUsed(used, rgb))
            {
                rgb = FreeColour(used);
                reasons.Add($"{e.Key}'s colour {Hex(e.Rgb)} is taken on BetterWorlds' biome map, it becomes {Hex(rgb)}");
            }
            used.Add(rgb);
            plan.Output.Add(rgb);
            plan.Ewd.Add((e.Key, rgb));
        }
        var missing = Vanilla.Where(v => !legend.Colors.Any(c => c.IsVanilla && c.Key == v.Name)).Select(v => v.Name).ToList();
        if (missing.Count > 0) reasons.Add("the legend leaves out " + string.Join(", ", missing) + " (Better Continents reads their colours as the nearest it lists)");
        foreach (var u in legend.Unresolved)
            if (!IsBlack(u.Rgb)) reasons.Add($"'{u.Name}' ({Hex(u.Rgb)}) reads as None");
        plan.RecolourReason = reasons.Count > 0 ? string.Join("; ", reasons) : null;
        return plan;
    }

    private static int FreeColour(HashSet<int> used)
    {
        foreach (int c in AddedColours)
            if (!IsReserved(c) && !NearUsed(used, c)) return c;
        for (int r = 0x10; r < 0x100; r += 0x20)
            for (int g = 0x10; g < 0x100; g += 0x20)
                for (int b = 0x10; b < 0x100; b += 0x20)
                {
                    int c = (r << 16) | (g << 8) | b;
                    if (!IsReserved(c) && !NearUsed(used, c)) return c;
                }
        return 0x808080;
    }

    internal static string Hex(int rgb) => (rgb & 0xFFFFFF).ToString("X6", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Better Continents' reading of one pixel colour through the legend: the output colour of the nearest legend colour (the first of those as near); an unknown name's colour is None (black).</summary>
    public static int MapColour(Legend legend, Plan plan, int rgb)
    {
        int r = (rgb >> 16) & 255, g = (rgb >> 8) & 255, b = rgb & 255;
        int best = -1, bestD = int.MaxValue, bestOut = 0;
        for (int i = 0; i < legend.Colors.Count; i++)
        {
            int d = Dist(legend.Colors[i].Rgb, r, g, b);
            if (d < bestD) { bestD = d; best = i; bestOut = plan.Output[i]; }
        }
        foreach (var u in legend.Unresolved)
        {
            int d = Dist(u.Rgb, r, g, b);
            if (d < bestD) { bestD = d; bestOut = 0; best = -2; }
        }
        return best == -1 ? 0 : bestOut;
    }

    private static int Dist(int c, int r, int g, int b)
    {
        int dr = ((c >> 16) & 255) - r, dg = ((c >> 8) & 255) - g, db = (c & 255) - b;
        return dr * dr + dg * dg + db * db;
    }

    /// <summary>The answer of <see cref="Convert"/>.</summary>
    public sealed class Result
    {
        /// <summary>The recoloured picture (8-bit RGB), or null when the picture is used as it is.</summary>
        public byte[]? Png;
        /// <summary>biomemap_names.json's text, or null when the legend names no Expand World Data biome.</summary>
        public string? NamesJson;
        public readonly List<string> Notes = new();
        /// <summary>Why the conversion could not be done (the picture is then used as it is), or null.</summary>
        public string? Problem;
    }

    /// <summary>Converts a biome map and its legend. Never throws: a picture that cannot be read leaves it as it is, with <see cref="Result.Problem"/>.</summary>
    public static Result Convert(byte[] png, string legendText)
    {
        var result = new Result();
        try
        {
            Legend legend = Parse(legendText);
            foreach (string e in legend.Errors) result.Notes.Add("biomemap.txt: " + e);
            Plan plan = MakePlan(legend);
            if (plan.Ewd.Count > 0)
            {
                result.NamesJson = Ewd.EwdBiomeLegend.ToJson(plan.Ewd.Select(x => new Ewd.EwdBiomeLegend.Entry(x.Rgb, x.Name)));
                result.Notes.Add($"the Expand World Data biome(s) {string.Join(", ", plan.Ewd.Select(x => x.Name + " " + Hex(x.Rgb)))} go into {Ewd.EwdBiomeLegend.FileName}");
            }
            if (plan.RecolourReason == null) return result;
            result.Png = Recolour(png, legend, plan, out int colours);
            result.Notes.Add($"biomemap.png recoloured to BetterWorlds' colours by Better Continents' nearest-colour rule ({colours} colour(s) in the picture): {plan.RecolourReason}");
        }
        catch (Exception ex)
        {
            result.Png = null;
            result.Problem = "biomemap.png could not be recoloured (" + ex.Message + "); it is used as it is, read with BetterWorlds' colours";
            result.Notes.Add(result.Problem);
        }
        return result;
    }

    /// <summary>For the upgrade (<see cref="BcUpgradeFiles.ConvertBiomeLegend"/>).</summary>
    public static BcBiomeConversion? ForUpgrade(byte[] png, string legendText)
    {
        Result r = Convert(png, legendText);
        var c = new BcBiomeConversion { Png = r.Png, NamesJson = r.NamesJson };
        c.Notes.AddRange(r.Notes);
        return c;
    }

    // Every row through the reader (any PNG BetterWorlds reads), each distinct colour mapped once, written as 8-bit RGB.
    private static byte[] Recolour(byte[] png, Legend legend, Plan plan, out int colours)
    {
        var cache = new Dictionary<int, int>();
        using Maps.PngRowReader reader = Maps.PngRowReader.Open(png);
        int w = reader.Width, h = reader.Height;
        var rgba = new byte[4 * w];
        byte[] result = RgbPng.Encode(w, h, (y, row, at) =>
        {
            reader.ReadRgba8(rgba, 0);
            for (int x = 0; x < w; x++)
            {
                int c = (rgba[4 * x] << 16) | (rgba[4 * x + 1] << 8) | rgba[4 * x + 2];
                if (!cache.TryGetValue(c, out int o)) cache[c] = o = MapColour(legend, plan, c);
                row[at + 3 * x] = (byte)(o >> 16);
                row[at + 3 * x + 1] = (byte)(o >> 8);
                row[at + 3 * x + 2] = (byte)o;
            }
        });
        colours = cache.Count;
        return result;
    }

    /// <summary>A small 8-bit RGB PNG writer (filter none, rows streamed into the deflate stream).</summary>
    internal static class RgbPng
    {
        public delegate void RowWriter(int y, byte[] row, int at);

        public static byte[] Encode(int width, int height, RowWriter rows)
        {
            if (width < 1 || height < 1) throw new ArgumentException("empty image");
            int rowBytes = width * 3;
            using var idat = new MemoryStream();
            idat.WriteByte(0x78);
            idat.WriteByte(0x01);
            uint a = 1, b = 0;
            var row = new byte[rowBytes + 1];
            using (var deflate = new System.IO.Compression.DeflateStream(idat, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            {
                for (int y = 0; y < height; y++)
                {
                    row[0] = 0;
                    rows(y, row, 1);
                    deflate.Write(row, 0, row.Length);
                    for (int i = 0; i < row.Length; i++)
                    {
                        a += row[i]; if (a >= 65521) a -= 65521;
                        b += a; if (b >= 65521) b -= 65521;
                    }
                }
            }
            uint adler = (b << 16) | a;
            idat.WriteByte((byte)(adler >> 24)); idat.WriteByte((byte)(adler >> 16)); idat.WriteByte((byte)(adler >> 8)); idat.WriteByte((byte)adler);
            using var output = new MemoryStream();
            output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);
            var ihdr = new byte[13];
            Be(ihdr, 0, (uint)width); Be(ihdr, 4, (uint)height);
            ihdr[8] = 8; ihdr[9] = 2;
            Chunk(output, "IHDR", ihdr, (int)ihdr.Length);
            Chunk(output, "IDAT", idat.GetBuffer(), (int)idat.Length);
            Chunk(output, "IEND", Array.Empty<byte>(), 0);
            return output.ToArray();
        }

        private static void Chunk(Stream s, string type, byte[] data, int length)
        {
            var head = new byte[8];
            Be(head, 0, (uint)length);
            for (int i = 0; i < 4; i++) head[4 + i] = (byte)type[i];
            s.Write(head, 0, 8);
            if (length > 0) s.Write(data, 0, length);
            uint crc = Maps.MapCrc32.Continue(Maps.MapCrc32.Compute(head, 4, 4), data, 0, length);
            var tail = new byte[4];
            Be(tail, 0, crc);
            s.Write(tail, 0, 4);
        }

        private static void Be(byte[] b, int o, uint v)
        {
            b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
        }
    }
}
