// Derived from Better Continents 10 (LGPL-2.1): WorldExport.Job (its snapshots of the world, LegendNames, the location records, the zone-size check).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using BetterWorlds.Director.Core.AltBiomes;
using BetterWorlds.Director.Core.Ewd;
using BetterWorlds.Director.Core.Maps;
using UnityEngine;

namespace BetterWorlds.Director.Core.Export;

/// <summary>
/// The running world as a world export reads it (<see cref="IExportWorld"/>). Made on the main thread when an export starts. The samplers call the game's own <c>WorldGenerator</c> methods, so every
/// patch of every module (BetterLands, Lakes, Routes, Mountains, Oceans, the map core, Expand World Data) shapes the result as the game draws it. Each of those hooks is already called by the game's own
/// worker threads (the heightmap builder: <c>GetBiome</c>, <c>GetBiomeHeight</c>, <c>IsAshlands</c>, <c>IsDeepnorth</c>; the biome grid's workers) and keeps to the worker rules (one immutable state
/// read once, no Unity object, no throw), as do <c>GetForestFactor</c> (<c>ForestFactorPatch</c>) and <c>GetAshlandsOceanGradient</c> (<c>HeatMapPatch</c>, the polar removal), which the export also
/// asks from its workers. Everything that is NOT safe off the main thread is read here, on the main thread, as a snapshot: the alt-biome classes (the game rebuilds those lists in place), the locations,
/// the Expand World Data names and terrains, the store's files (opened only) and the settings. Each worker samples inside a near-tile build context (<see cref="BuilderContext"/>, thread-static), so the
/// ground paint of roads, towns and the baked layer is in the mask as in the terrain the game draws, and with the baked layer's ground taken out of the heights (Better Bakes' per-thread pause).
/// </summary>
internal sealed class GameExportWorld : IExportWorld
{
    private readonly WorldGenerator wg;
    private readonly Func<IDisposable>? pause;
    // A Better Continents world: BC10 lays out its alt-biome grid by patching the game's own conversion, which BetterWorlds' layout grid does not describe then.
    private readonly bool gridFromGame;
    public ExportWorldFacts Facts { get; }

    /// <summary>The files nothing samples, carried into the folder as they are (BC10's "carried forward" maps, the location exclusion mask, and the baked layer).</summary>
    internal static readonly (string Name, string What)[] CarriedMaps =
    {
        (MapFiles.Spawnmap, "This world's spawn map: which creatures may appear where (spawnmap.txt)."),
        (MapFiles.SpawnmapLegend, "The legend of spawnmap.png."),
        (MapFiles.Vegetationmap, "This world's vegetation map: which plants may grow where (vegetationmap.txt)."),
        (MapFiles.VegetationmapLegend, "The legend of vegetationmap.png."),
        (MapFiles.Terrainmap, "This world's ground colour map: the ground textures by name (terrainmap.txt)."),
        (MapFiles.TerrainmapLegend, "The legend of terrainmap.png."),
        (MapFiles.LocationExclusionMask, "This world's location exclusion mask: no location is placed where it is light."),
    };

    private GameExportWorld(WorldGenerator wg, Func<IDisposable>? pause, ExportWorldFacts facts)
    {
        this.wg = wg;
        this.pause = pause;
        Facts = facts;
        gridFromGame = facts.LegacyBcWorld;
    }

    /// <summary>The loaded world, or null with <paramref name="why"/> when there is none. Main thread.</summary>
    public static GameExportWorld? TryMake(out string why)
    {
        why = "";
        WorldGenerator? wg = WorldGenerator.instance;
        if (ZNet.instance == null || wg == null || wg.m_world == null || wg.m_world.m_menu)
        {
            why = "no world is loaded";
            return null;
        }
        var f = new ExportWorldFacts();
        World world = wg.m_world;
        f.WorldName = world.m_name ?? "world";
        f.SeedName = world.m_seedName ?? "";
        f.Seed = world.m_seed;
        ZNet net = ZNet.instance;
        f.RunsWorld = net.IsServer();
        f.Dedicated = net.IsDedicated();
        f.Role = f.Dedicated ? "dedicated server" : f.RunsWorld ? "single player / host" : "client";
        f.ModVersion = BetterWorldsDirector.Version;
        try { f.GameVersion = global::Version.GetVersionString(); }
        catch (Exception) { f.GameVersion = "?"; }

        WorldGeometry g = WorldSize.Current;
        f.WorldRadius = g.WorldRadius;
        f.EdgeSize = g.EdgeSize;
        f.ScaledLayout = g.ScaledLayout;

        // HeightmapBuilder blends over the zone prefab's heightmap, 64 x 1 m in the game; the corner blend assumes it.
        try
        {
            Heightmap? hm = ZoneSystem.instance != null && ZoneSystem.instance.m_zonePrefab != null ? ZoneSystem.instance.m_zonePrefab.GetComponentInChildren<Heightmap>() : null;
            if (hm != null && hm.m_width * hm.m_scale != 64f)
            {
                f.ZonesAre64 = false;
                f.ZoneNote = $"The terrain zones are {hm.m_width * hm.m_scale} m, not 64 m (another mod?), so heights were sampled per point instead of with the zone blend.";
            }
        }
        catch (Exception) { /* the zone check is a guard only */ }

        MapCfg cfg = MapsCoreModule.CurrentCfg;
        BcTerrainKeys keys = BcTerrainKeys.Current;
        // a noise-only world (a Better Continents preset world) is game terrain too: the game's biome heights run over the noise, so the rim drop cannot be undone from the samples (review RN-2)
        bool noiseOnly = WorldConfigStore.Exists("noisestack.json") && !WorldConfigStore.Exists("heightmap.png");
        f.Edge = EdgePatches.NoEdgeChecks ? WorldEdgeMode.NoEdge : keys.Applies && keys.RimDropOff && !keys.GameTerrain && !noiseOnly ? WorldEdgeMode.BcRimDrop : WorldEdgeMode.Game;
        if (cfg.TryString(MapCfg.ForestScale, out string scale) && cfg.TryFloat(MapCfg.ForestScale, out _)) f.ForestScaleText = scale.Trim();
        f.ForestOverridesAllTrees = cfg.TryBool(MapCfg.ForestFactorOverridesAllTrees, out bool overrides) && overrides;
        if (cfg.TryString(MapCfg.BiomePrecision, out string precision)) f.BiomePrecision = precision.Trim();
        if (cfg.TryString(MapCfg.HighTerrain, out string high)) f.HighTerrain = high.Trim();
        f.OverrideStartPosition = cfg.TryBool(MapCfg.OverrideStartPosition, out bool start) && start;
        if (cfg.TryString(MapCfg.StartPositionX, out string sx)) f.StartPositionX = sx.Trim();
        if (cfg.TryString(MapCfg.StartPositionY, out string sy)) f.StartPositionY = sy.Trim();
        f.PrecisionGrid = MapsWorldFlags.Current.BiomePrecision && cfg.TryFloat(MapCfg.BiomePrecision, out float p) && p > 0f;
        if (f.PrecisionGrid)
            f.Notes.Add($"Heights: this world's ground follows the biomes on a finer grid (Biome precision {f.BiomePrecision}); the export samples the heights with the zone corners as the game does without it, "
                        + "and the cfg keeps the precision, so the new world blends its ground the same way where the heights do not depend on the biome.");

        LegacyInfo? legacy = null;
        try { legacy = LegacyContinents.Classify(world); }
        catch (Exception) { legacy = null; }
        f.LegacyBcWorld = legacy != null && legacy.Kind != LegacyKind.None;
        if (f.LegacyBcWorld)
        {
            // BetterWorlds stays out of a Better Continents world's way: the world's size is BC10's (its settings file), not world.json's.
            f.WorldRadius = legacy!.WorldSize;
            f.EdgeSize = legacy.EdgeSize;
            f.ScaledLayout = BcGeometry.LayoutFor(legacy.Version, legacy.Extras) == WorldGeometry.LayoutScaled;
            f.Edge = WorldEdgeMode.Game;
            f.Notes.Add("This is a Better Continents world: Better Continents 10 shapes it, and the export samples it through BC10's patches, over BC10's own World Size and Edge Size "
                        + "(its edge drop-off, if any, is in the heights as they are). bw_bcupgrade turns it into a BetterWorlds world in place.");
        }

        FillBiomes(f, out List<string> biomeNotes);
        f.Notes.AddRange(biomeNotes);

        Func<IDisposable>? pause = FindGroundPause();
        bool hasLayer = false;
        try { hasLayer = WorldConfigStore.Exists("placements.bcp"); }
        catch (Exception) { /* no layer known */ }
        if (pause == null && hasLayer && BakesLoaded())
        {
            f.GroundInHeights = true;
            f.Notes.Add("Baked layer: its ground could not be taken out of the heights (Better Bakes' pause was not found), so the heights include it and placements.bcp is not carried: "
                        + "a world made from the folder would otherwise lay the ground twice.");
        }
        return new GameExportWorld(wg, pause, f);
    }

    // ---- the biome table (main thread) -------------------------------------------------------------------------------------------

    private static readonly (Heightmap.Biome Biome, int Rgb)[] BaseColours =
    {
        (Heightmap.Biome.Meadows, 0x00FF00), (Heightmap.Biome.BlackForest, 0x007F00), (Heightmap.Biome.Swamp, 0x7F7F00), (Heightmap.Biome.Mountain, 0xFFFFFF),
        (Heightmap.Biome.Plains, 0xFFFF00), (Heightmap.Biome.Mistlands, 0x7F7F7F), (Heightmap.Biome.AshLands, 0xFF0000), (Heightmap.Biome.DeepNorth, 0x00FFFF),
        (Heightmap.Biome.Ocean, 0x0000FF),
    };

    /// <summary>The nine base colours of the biome map (BetterLands' <c>BiomeMapData</c> palette, BC10's legend), packed 0xRRGGBB.</summary>
    internal static IEnumerable<int> BaseRgbs => BaseColours.Select(c => c.Rgb);

    /// <summary>
    /// The 32 bits: the game's nine with their legend colours, and every biome Expand World Data adds, by its name, with a colour of its own (the one the world's biomemap_names.json gives it when that is still
    /// free, else one made from its name), and the ground it has (its <c>terrain</c>).
    /// </summary>
    private static void FillBiomes(ExportWorldFacts f, out List<string> notes)
    {
        notes = new List<string>();
        foreach (var (biome, rgb) in BaseColours)
        {
            int i = ExportWorldFacts.BitIndex(biome);
            f.Biomes[i] = new ExportBiome
            {
                Rgb = rgb,
                Name = biome.ToString(),
                AshlandsGround = biome == Heightmap.Biome.AshLands,
                MistlandsGround = biome == Heightmap.Biome.Mistlands,
            };
        }
        try { f.EwdInstalled = EwdBiomes.Installed; }
        catch (Exception) { f.EwdInstalled = false; }
        if (!f.EwdInstalled) return;
        List<KeyValuePair<Heightmap.Biome, string>> added;
        try { added = EwdBiomes.AddedBiomes(); }
        catch (Exception ex)
        {
            notes.Add($"Biomes: Expand World Data's biome names could not be read ({ex.Message}); its biomes are black on the biome map (the game decides there).");
            return;
        }
        var keep = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string? text = WorldConfigStore.ReadText(EwdBiomeLegend.FileName);
            if (text != null)
                foreach (EwdBiomeLegend.Entry e in EwdBiomeLegend.Parse(text, null, out _).Entries)
                    if (!keep.ContainsKey(e.Name)) keep[e.Name] = e.Rgb;
        }
        catch (Exception) { /* no colours to keep */ }
        var names = new List<(int Bit, string Name)>();
        foreach (var kv in added)
        {
            int i = ExportWorldFacts.BitIndex(kv.Key);
            if (i < 0 || f.Biomes[i] != null) continue;
            names.Add((i, kv.Value));
        }
        Dictionary<string, int> colours = EwdColours.Assign(names.Select(n => n.Name), keep);
        foreach (var (bit, name) in names)
        {
            var biome = (Heightmap.Biome)(1 << bit);
            Heightmap.Biome terrain = Heightmap.Biome.None;
            try { terrain = EwdBiomes.Terrain(biome); }
            catch (Exception) { /* no terrain known: the biome's own */ }
            f.Biomes[bit] = new ExportBiome
            {
                Rgb = colours.TryGetValue(name, out int rgb) ? rgb : -1,
                Name = name,
                Ewd = true,
                AshlandsGround = terrain == Heightmap.Biome.AshLands,
                MistlandsGround = terrain == Heightmap.Biome.Mistlands,
            };
        }
    }

    // ---- the baked layer's ground (Better Bakes, by reflection: the Director cannot reference it) -------------------------------------

    private static bool BakesLoaded()
    {
        try { return AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "BetterWorlds.Bakes"); }
        catch (Exception) { return false; }
    }

    /// <summary>Better Bakes' <c>BakedGround.Pause()</c> (the layer's ground steps aside on the calling thread), or null without Better Bakes.</summary>
    private static Func<IDisposable>? FindGroundPause()
    {
        try
        {
            Assembly? bakes = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "BetterWorlds.Bakes");
            MethodInfo? m = bakes?.GetType("BetterWorlds.Bakes.BakedGround")?.GetMethod("Pause", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, Type.EmptyTypes, null);
            if (m == null || !typeof(IDisposable).IsAssignableFrom(m.ReturnType)) return null;
            return (Func<IDisposable>)Delegate.CreateDelegate(typeof(Func<IDisposable>), m);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---- samplers (worker threads) -----------------------------------------------------------------------------------------------

    public Heightmap.Biome GetBiome(float x, float z) => wg.GetBiome(x, z);

    public float GetBiomeHeight(Heightmap.Biome biome, float x, float z, out Color mask) => wg.GetBiomeHeight(biome, x, z, out mask);

    public float ForestFactor(float x, float z) => WorldGenerator.GetForestFactor(new Vector3(x, 0f, z));

    // The game's GetForestFactor body (WorldGenerator.cs: Fbm(pos * 0.01f * 0.4f, 3, 1.6f, 0.7f)) after the Forest Scale prefix (pos *= scale when it is not 1).
    public float GameForest(float x, float z, float scale)
    {
        var pos = new Vector3(x, 0f, z);
        if (scale != 1f) pos *= scale;
        return DUtils.Fbm(pos * 0.01f * 0.4f, 3, 1.6f, 0.7f);
    }

    public float AshlandsGradient(float x, float z) => WorldGenerator.GetAshlandsOceanGradient(x, z);

    public bool IsAshlands(float x, float z) => WorldGenerator.IsAshlands(x, z);

    public bool IsDeepnorth(float x, float z) => WorldGenerator.IsDeepnorth(x, z);

    public IDisposable? BeginSampling()
    {
        // A near build's context (BuilderContext, thread-static): the ground paint of roads, towns and the baked layer paints into it, as into the terrain the game draws; a road's carve applies either way.
        IDisposable near = BuilderContext.Pretend(near: true);
        IDisposable? ground = null;
        try { ground = pause?.Invoke(); }
        catch (Exception) { /* the heights keep the layer's ground; the facts said so if it mattered */ }
        return new Both(near, ground);
    }

    private sealed class Both : IDisposable
    {
        private IDisposable? first, second;
        public Both(IDisposable first, IDisposable? second)
        {
            this.first = first;
            this.second = second;
        }
        public void Dispose()
        {
            try { Interlocked.Exchange(ref second, null)?.Dispose(); } catch (Exception) { /* undone anyway at the thread's end */ }
            try { Interlocked.Exchange(ref first, null)?.Dispose(); } catch (Exception) { }
        }
    }

    // ---- snapshots (main thread) ---------------------------------------------------------------------------------------------------

    public bool StillLoaded() => WorldGenerator.instance == wg && ZNet.instance != null;

    public ExportAltSnapshot? TakeAltBiomes(out string? why)
    {
        why = null;
        AltBiomeWorldData? data = wg.m_world?.m_biomeData;
        if (data == null || !data.IsReady || data.PointSectors == null || data.PointHeights == null)
        {
            why = "the world has no alt-biome data yet";
            return null;
        }
        BiomeSector[,] sectors = data.PointSectors;
        float[,] heights = data.PointHeights;
        int gw = sectors.GetLength(0), gh = sectors.GetLength(1);
        if (heights.GetLength(0) != gw || heights.GetLength(1) != gh)
        {
            why = "the alt-biome grid's heights do not match its sectors";
            return null;
        }
        // The grid's own conversion (BetterWorlds' layout publishes it; the planting samples a map at these points). A Better Continents world's grid is the game's conversion as BC10 patches it.
        float origin, cell;
        if (gridFromGame)
        {
            origin = AltBiomeWorldData.MapSpaceToWorldSpace(0f);
            cell = AltBiomeWorldData.MapSpaceToWorldSpace(1f) - origin;
        }
        else
        {
            LayoutGridSpec grid = LayoutGrid.Current;
            origin = grid.CellToWorld(0);
            cell = grid.Pixel;
        }
        var snap = new ExportAltSnapshot { Width = gw, Height = gh, Origin = origin, Cell = cell };
        // Main thread, NOT a worker: BiomeSector.AltBiomes is a plain list a live rebuild clears and refills in place. After this walk only the sector references (compared for identity), the heights
        // and the finished, read-only dictionary are touched by the workers.
        var classOf = new Dictionary<BiomeSector, int>();
        var byKey = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int y = 0; y < gh; y++)
        {
            for (int x = 0; x < gw; x++)
            {
                BiomeSector s = sectors[x, y];
                if (s == null || s.AltBiomes == null || s.AltBiomes.Count == 0 || classOf.ContainsKey(s)) continue;
                List<string> names = LegendNames(s);
                if (names.Count == 0) continue;
                string key = string.Join(" + ", names);
                if (!byKey.TryGetValue(key, out int index))
                {
                    if (snap.Classes.Count >= WorldExportJob.MaxAltClasses)
                    {
                        classOf[s] = -1;
                        snap.Dropped++;
                        continue;
                    }
                    index = snap.Classes.Count;
                    snap.Classes.Add(names);
                    snap.Regions.Add(0);
                    byKey[key] = index;
                }
                classOf[s] = index;
                snap.Regions[index]++;
            }
        }
        snap.ClassAt = (gx, gz) =>
        {
            BiomeSector s = sectors[gx, gz];
            // Points past the sampled disc (height -1000) are never planted.
            if (s == null || heights[gx, gz] == -1000f || !classOf.TryGetValue(s, out int k)) return -1;
            return k;
        };
        return snap;
    }

    /// <summary>
    /// The legend names of a region's alt biomes, in the order the game added them. A name gets "!" (forced) only when the import's rules would refuse it where it is now: disabled, not an alt biome of the
    /// region's biome, or incompatible with one before it (forcing everything would plant it past biome borders that move by a pixel).
    /// </summary>
    private static List<string> LegendNames(BiomeSector s)
    {
        var names = new List<string>();
        var earlier = new List<AltBiome>();
        foreach (AltBiome alt in s.AltBiomes)
        {
            if (alt == null || string.IsNullOrEmpty(alt.m_name)) continue;
            bool force = !alt.m_enabled || (alt.m_biome & s.Biome) == 0
                         || earlier.Any(e => (e.m_incompatibleAltBiomes?.Contains(alt.m_name) ?? false) || (alt.m_incompatibleAltBiomes?.Contains(e.m_name) ?? false));
            names.Add((force ? "!" : "") + alt.m_name);
            earlier.Add(alt);
        }
        return names;
    }

    public ExportLocationSnapshot TakeLocations()
    {
        var snap = new ExportLocationSnapshot();
        ZoneSystem? zs = ZoneSystem.instance;
        if (zs == null)
        {
            snap.NoZoneSystem = true;
            return snap;
        }
        snap.Full = ZNet.instance != null && ZNet.instance.IsServer();
        if (snap.Full)
        {
            snap.Generated = zs.LocationsGenerated;
            foreach (KeyValuePair<Vector2s, ZoneSystem.LocationInstance> kv in zs.m_locationInstances)
            {
                string? name = kv.Value.m_location?.m_prefabName;
                if (string.IsNullOrEmpty(name))
                {
                    snap.Unnamed++;
                    continue;
                }
                snap.Records.Add(new ExportLocation(name!, kv.Value.m_position.x, kv.Value.m_position.z, kv.Key.x, kv.Key.y));
            }
        }
        else
        {
            var icons = new Dictionary<Vector3, string>();
            zs.GetLocationIcons(icons);
            foreach (KeyValuePair<Vector3, string> kv in icons)
            {
                if (string.IsNullOrEmpty(kv.Value)) continue;
                Vector2s zone = ZoneSystem.GetZone(kv.Key);
                snap.Records.Add(new ExportLocation(kv.Value, kv.Key.x, kv.Key.z, zone.x, zone.y));
            }
        }
        return snap;
    }

    public List<ExportCarriedFile> OpenCarriedFiles()
    {
        var files = new List<ExportCarriedFile>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, what) in CarriedMaps)
            Open(files, taken, name, name, what);
        // BC10's name of the mask when the world has only that one.
        if (!taken.Contains(MapFiles.LocationExclusionMask))
            Open(files, taken, MapFiles.LocationExclusionMaskShort, MapFiles.LocationExclusionMaskShort, "This world's location exclusion mask (under Better Continents' name): no location is placed where it is light.");
        if (!Facts.GroundInHeights)
            Open(files, taken, "placements.bcp", "placements.bcp", "This world's baked layer (buildings, ground and paint baked into it): a world made from the folder has it too. The heights were sampled without its ground.");
        // sources/: the world's own BetterWorlds files as its folder holds them, for reference (no import reads a subfolder). Only on the machine that runs the world: a client's folder is not the world's.
        string? dir = WorldConfigStore.ActiveWorldDir;
        if (Facts.RunsWorld && dir != null)
        {
            try
            {
                foreach (string path in Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly).OrderBy(p => p, StringComparer.Ordinal))
                {
                    string name = System.IO.Path.GetFileName(path);
                    if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || name.StartsWith(".", StringComparison.Ordinal)) continue;
                    try
                    {
                        if (new FileInfo(path).Length > WorldConfigStore.MaxReadBytes) continue;
                        files.Add(new ExportCarriedFile { Name = "sources/" + name, Data = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), What = "" });
                    }
                    catch (Exception) { /* a file that cannot be read is left out of sources/ */ }
                }
            }
            catch (Exception) { /* no sources/ */ }
        }
        return files;
    }

    private static void Open(List<ExportCarriedFile> files, HashSet<string> taken, string storeName, string name, string what)
    {
        try
        {
            Stream? data = WorldConfigStore.OpenRead(storeName);
            if (data == null) return;
            files.Add(new ExportCarriedFile { Name = name, Data = data, TopLevel = true, What = what });
            taken.Add(name);
        }
        catch (Exception) { /* not carried */ }
    }
}

/// <summary>
/// The colours a world export gives Expand World Data biomes on biomemap.png (CONTRACT 0.11.2 format 3), by the Studio's own rule (<c>tools/ewd.js</c> <c>assignColours</c>): never near black (every channel
/// below 8), never within 20 RGB units of the nine base colours or the 32 alt-biome colours, at least 3 units from each other. A biome keeps the colour the world's biomemap_names.json gives it while that
/// stays free; else a colour made from its name. Pure.
/// </summary>
internal static class EwdColours
{
    public static bool Reserved(int rgb)
    {
        if (EwdBiomeLegend.IsBlack(rgb)) return true;
        foreach (int r in GameExportWorld.BaseRgbs)
            if (WorldExportMath.ColourDistanceSq(r, rgb) <= 400) return true;
        for (int i = 0; i < AltBiomePalette.Count; i++)
            if (WorldExportMath.ColourDistanceSq(AltBiomePalette.RgbOf(i), rgb) <= 400) return true;
        return false;
    }

    public static Dictionary<string, int> Assign(IEnumerable<string> names, IReadOnlyDictionary<string, int>? keep)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var taken = new List<int>();
        bool Free(int c) => !Reserved(c) && taken.All(t => WorldExportMath.ColourDistanceSq(t, c) >= 9);
        var pending = new List<string>();
        foreach (string name in names)
        {
            if (result.ContainsKey(name)) continue;
            if (keep != null && keep.TryGetValue(name, out int k) && Free(k & 0xFFFFFF))
            {
                result[name] = k & 0xFFFFFF;
                taken.Add(k & 0xFFFFFF);
            }
            else pending.Add(name);
        }
        foreach (string name in pending)
        {
            if (result.ContainsKey(name)) continue;
            int c = -1;
            for (int salt = 0; salt < 4096 && c < 0; salt++)
            {
                int pick = WorldExportMath.HashColour(name.ToLowerInvariant(), salt);
                if (Free(pick)) c = pick;
            }
            if (c < 0) c = ((9 + taken.Count) << 16) | (9 << 8) | 9;
            result[name] = c;
            taken.Add(c);
        }
        return result;
    }

    /// <summary>"(r, g, b)" of a packed colour.</summary>
    public static string Describe(int rgb) => string.Format(CultureInfo.InvariantCulture, "({0}, {1}, {2})", (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
}
