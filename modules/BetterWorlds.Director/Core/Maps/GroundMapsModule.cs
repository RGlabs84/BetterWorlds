// Derived from Better Continents 10 (LGPL-2.1): Patcher.PatchHeightmap and RegenerateLoadedTerrain (biome precision switched live), BetterContinentsSettings's status lines for the paint, moss and
// terrain maps and the biome precision.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BetterWorlds.API;
using UnityEngine;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// The Director's module for the ground of Better Continents 10 (CONTRACT-BC formats 6b and 8): the paint and moss maps (<see cref="PaintMapData"/>, the ground mask), the terrain map
/// (<see cref="TerrainMapData"/>, the ground textures) and biome precision (<see cref="BiomePrecisionGrid"/>). All three follow the world's rules: the maps only with <c>BcMaps</c>, the precision only with
/// <c>BiomePrecision</c> (<c>maps_worldgen.json</c>), so a world made before 0.11.2 is built exactly as before whatever files lie in its folder. Every machine reads them (the terrain is built on every
/// machine; the files go to clients). It runs after the map core (5), which publishes the world's rules, and the Better Continents maps module (6). A plain <see cref="IBetterWorldsModule"/>, found by
/// the module registry's discovery.
/// </summary>
public sealed class GroundMapsModule : IBetterWorldsModule, ILiveSyncable
{
    public const string ModuleId = "BetterGroundMaps";

    public string Id => ModuleId;
    public string Name => "Better Continents ground (paint, moss and terrain maps, biome precision)";
    public string Version => BetterWorldsDirector.Version;
    public bool IsEnabled { get; set; } = true;
    /// <summary>After the map core (5) and the Better Continents maps module (6), before BetterLands (10).</summary>
    public int Priority => 7;

    public string[] WatchedExtensions => new[] { ".png", ".txt", ".cfg" };

    private static readonly object StatusLock = new object();
    private static List<string> status = new List<string> { "no world loaded" };
    private static bool shapes;
    private static bool lockedWarned;
    private static MapSquare square;

    /// <summary>The lines of the ground maps for the log, <c>bw_ground</c> and the Utilities tab: one per map and one for the precision, with what goes on now.</summary>
    public static IReadOnlyList<string> StatusLines
    {
        get
        {
            var all = new List<string>();
            lock (StatusLock) all.AddRange(status);
            try
            {
                TerrainMapData? terrain = TerrainMapData.Current;
                if (terrain != null && terrain.EwdSummary.Length > 0) all.Add(TerrainMapData.FileName + ": " + terrain.EwdSummary);
                if (BiomePrecisionGrid.Active > 0) all.Add($"biome precision: {BiomePrecisionGrid.Count} terrain zone grid(s) held");
            }
            catch (Exception) { /* a status line must never fail */ }
            return all;
        }
    }

    // ---- lifecycle ---------------------------------------------------------------------------------------------------------------

    public void OnDirectorAwake()
    {
        try
        {
            MapsConsole.Register("bw_ground", "Shows the paint, moss and terrain maps and the biome precision of this world: bw_ground",
                (_, say) => { foreach (string line in StatusLines) say(line); }, onlyAdmin: false);
            MapsConsole.Register("bw_ground_bench", "Times biome precision and the ground maps on the terrain zones round a point: bw_ground_bench [zones per side, 3] [x z]",
                (args, say) => GroundBench.Run(args, say));
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[Maps] bw_ground could not be registered: {ex.Message}");
        }
    }

    public void OnWorldConfigLoaded(World world)
    {
        try
        {
            Teardown();
            lockedWarned = false;
            bool menu = world == null || world.m_menu;
            bool legacy = !menu && LegacyContinents.Classify(world!).Kind != LegacyKind.None;
            shapes = !menu && !legacy;
            if (!shapes)
            {
                SetStatus(menu ? "no world loaded" : "Better Continents world: BC10 owns its ground");
                return;
            }
            PaintMapData.LavaSource ??= BindLavaSource();
            MapsWorldFlags flags = MapsWorldFlags.Current;
            MapCfg cfg = MapCfg.ForWorld();
            square = MapSquare.Resolve(cfg);
            var lines = new List<string>();
            LoadMaps(flags, square, paint: true, terrain: true, lines);
            ApplyPrecision(PrecisionOf(cfg, flags.BiomePrecision, out string precisionLine), rebuild: false);
            lines.Add(precisionLine);
            foreach (string line in lines) MapLog.Info($"[Maps] World '{world!.m_name}': {line}.");
            SetStatus(lines);
        }
        catch (Exception ex)
        {
            MapLog.Error($"[Maps] The ground maps of this world could not be set up: {ex}");
        }
    }

    public void OnWorldInit(WorldGenerator worldGen) { }
    public void OnWorldLoaded() { }

    public void OnWorldUnload()
    {
        try
        {
            Teardown();
            shapes = false;
            SetStatus("no world loaded");
        }
        catch (Exception ex)
        {
            MapLog.Error($"[Maps] The ground maps of this world could not be put away: {ex.Message}");
        }
    }

    public void OnHeightmapRebuilt(Heightmap heightmap) { }
    public void OnZoneGenerated(ZoneSystem zoneSystem, Vector3 referencePosition) { }
    void IBetterWorldsModule.OnGUI() { }

    private static void Teardown()
    {
        PaintMapData.Publish(null);
        TerrainMapData.Publish(null);
        BiomePrecisionGrid.Active = 0;
        BiomePrecisionGrid.Clear();
        GroundColorPatch.Forget();
    }

    // ---- live edits (design mode) ----------------------------------------------------------------------------------------------------

    public void OnExternalFileChanged(string relativePath, string fullPath)
    {
        try
        {
            string name = System.IO.Path.GetFileName(relativePath);
            bool paint = Is(name, PaintMapData.PaintFile) || Is(name, PaintMapData.PaintLegendFile) || Is(name, PaintMapData.MossFile);
            bool terrain = Is(name, TerrainMapData.FileName) || Is(name, TerrainMapData.LegendFile);
            bool cfgChanged = Is(name, MapCfg.FileName);
            if (!shapes || !(paint || terrain || cfgChanged)) return;
            if (WorldConfigStore.WorldgenLocked)
            {
                if (!lockedWarned)
                {
                    lockedWarned = true;
                    MapLog.Info($"[Maps] {name} changed on disk, but this world's worldgen inputs are frozen (design mode or the live-edit unlock allows it); the ground keeps what it had.");
                }
                return;
            }
            MapsWorldFlags flags = MapsWorldFlags.Current;
            var lines = new List<string>();
            bool rebuild = paint || terrain;
            MapCfg cfg = MapCfg.ForWorld();
            if (cfgChanged)
            {
                MapSquare now = MapSquare.Resolve(cfg);
                if (!now.Equals(square))
                {
                    square = now;
                    paint = terrain = rebuild = true;          // every map covers the new square
                }
                int precision = PrecisionOf(cfg, flags.BiomePrecision, out string precisionLine);
                if (precision != BiomePrecisionGrid.Active)
                {
                    ApplyPrecision(precision, rebuild: false);
                    rebuild = true;
                }
                MapLog.Info($"[Maps] {precisionLine}.");
            }
            if (paint || terrain) LoadMaps(flags, square, paint, terrain, lines);
            foreach (string line in lines) MapLog.Info($"[Maps] {name} reloaded: {line}.");
            RefreshStatus(cfg, flags);
            if (rebuild) GroundPaint.RebuildTerrainFor(null, "ground maps: " + name);
        }
        catch (Exception ex)
        {
            MapLog.Error($"[Maps] {relativePath} could not be reloaded: {ex.Message}");
        }
    }

    private static bool Is(string name, string file) => string.Equals(name, file, StringComparison.OrdinalIgnoreCase);

    // ---- the maps ------------------------------------------------------------------------------------------------------------------

    // Reads the files on the main thread, decodes the pictures on workers (a big paint map takes seconds) and waits for them: what the terrain builder reads never depends on timing.
    private static void LoadMaps(MapsWorldFlags flags, MapSquare sq, bool paint, bool terrain, List<string> lines)
    {
        Task<(PaintMapData?, List<string>)>? paintTask = null;
        Task<(TerrainMapData?, List<string>)>? terrainTask = null;
        if (paint)
        {
            byte[]? paintPng = WorldConfigStore.ReadBytes(PaintMapData.PaintFile);
            string? paintLegend = paintPng != null ? WorldConfigStore.ReadText(PaintMapData.PaintLegendFile) : null;
            byte[]? mossPng = WorldConfigStore.ReadBytes(PaintMapData.MossFile);
            paintTask = Task.Run(() =>
            {
                var l = new List<string>();
                return (PaintMapData.Build(sq, paintPng, paintLegend, mossPng, flags.BcMaps, l), l);
            });
        }
        if (terrain)
        {
            byte[]? terrainPng = WorldConfigStore.ReadBytes(TerrainMapData.FileName);
            string? terrainLegend = terrainPng != null ? WorldConfigStore.ReadText(TerrainMapData.LegendFile) : null;
            terrainTask = Task.Run(() =>
            {
                var l = new List<string>();
                return (TerrainMapData.Build(sq, terrainPng, terrainLegend, flags.BcMaps, l), l);
            });
        }
        if (paintTask != null)
        {
            (PaintMapData? data, List<string> l) = Wait(paintTask);
            PaintMapData.Publish(data);
            lines.AddRange(l);
        }
        if (terrainTask != null)
        {
            (TerrainMapData? data, List<string> l) = Wait(terrainTask);
            TerrainMapData.Publish(data);
            lines.AddRange(l);
        }
    }

    private static (T?, List<string>) Wait<T>(Task<(T?, List<string>)> task) where T : class
    {
        try { return task.Result; }
        catch (Exception ex) { return (null, new List<string> { "a ground map could not be read: " + (ex.GetBaseException().Message) }); }
    }

    private static void RefreshStatus(MapCfg cfg, MapsWorldFlags flags)
    {
        var lines = new List<string>();
        PaintMapData? p = PaintMapData.Current;
        TerrainMapData? t = TerrainMapData.Current;
        if (p?.Paint != null) lines.Add($"{PaintMapData.PaintFile} {p.Paint.Describe()}, {PaintMapData.DescribeLegend(p.PaintLegend!, true, PaintMapData.PaintLegendFile)}");
        if (p?.Moss != null) lines.Add($"{PaintMapData.MossFile} {p.Moss.Grid.Describe()}");
        if (t != null) lines.Add($"{TerrainMapData.FileName} {t.Map.Describe()}, {PaintMapData.DescribeLegend(t.Legend, true, TerrainMapData.LegendFile)}");
        if (p == null && t == null) lines.Add(flags.BcMaps ? "paint, moss and terrain maps: none" : "paint, moss and terrain maps: not used (a world made before BetterWorlds 0.11.2)");
        PrecisionOf(cfg, flags.BiomePrecision, out string precisionLine);
        lines.Add(precisionLine);
        SetStatus(lines);
    }

    // ---- biome precision ----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The precision a world applies: the <c>Biome precision</c> key (a whole number; missing, 0 or unreadable = off) when the world allows it (<see cref="MapsWorldFlags.BiomePrecision"/>), at most
    /// <see cref="BiomePrecisionGrid.MaxPrecision"/>. <paramref name="line"/> says what applies and why. Pure.
    /// </summary>
    internal static int PrecisionOf(MapCfg cfg, bool allowed, out string line)
    {
        if (!cfg.TryString(MapCfg.BiomePrecision, out string raw))
        {
            line = "Biome precision: off (no key): each 64 m terrain zone takes its biomes from its 4 corners, as the game does";
            return 0;
        }
        string text = raw.Trim();
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
        {
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) && f == (float)Math.Floor(f) && Math.Abs(f) <= 1e6f) n = (int)f;
            else
            {
                line = $"Biome precision = '{raw}' is not a whole number: off";
                return 0;
            }
        }
        if (n <= 0)
        {
            line = "Biome precision 0: each 64 m terrain zone takes its biomes from its 4 corners, as the game does";
            return 0;
        }
        if (!allowed)
        {
            line = $"Biome precision = {n} NOT USED: this world was made before BetterWorlds 0.11.2 and keeps its zones' corner biomes";
            return 0;
        }
        string capped = "";
        if (n > BiomePrecisionGrid.MaxPrecision)
        {
            capped = $" (the key says {n}; {BiomePrecisionGrid.MaxPrecision} is the most)";
            n = BiomePrecisionGrid.MaxPrecision;
        }
        line = $"Biome precision {n}{capped}: the ground follows the biomes on {n + 1} x {n + 1} cells per 64 m terrain zone ({(64f / (n + 1)).ToString("0.#", CultureInfo.InvariantCulture)} m)";
        return n;
    }

    // New builds sample at the new precision from here on; a tile keeps the grid it was built with (a grid records its own size) until the rebuild replaces it, and with precision off no grid is read.
    private static void ApplyPrecision(int precision, bool rebuild)
    {
        BiomePrecisionGrid.Active = precision;
        BiomePrecisionGrid.Clear();
        if (rebuild) GroundPaint.RebuildTerrainFor(null, "biome precision");
    }

    // ---- the lava map ---------------------------------------------------------------------------------------------------------------

    /// <summary>BetterOceans' published lava map (<c>BetterWorlds.Oceans.Core.LavaMap.Current</c>), bound once; null when BetterOceans is not there or has no such property.</summary>
    private static Func<LavaMapData?>? BindLavaSource()
    {
        try
        {
            Type? type = Type.GetType("BetterWorlds.Oceans.Core.LavaMap, BetterWorlds.Oceans", throwOnError: false);
            if (type == null)
            {
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.GetName().Name != "BetterWorlds.Oceans") continue;
                    type = asm.GetType("BetterWorlds.Oceans.Core.LavaMap", throwOnError: false);
                    break;
                }
            }
            MethodInfo? getter = type?.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)?.GetGetMethod();
            if (getter == null || getter.ReturnType != typeof(LavaMapData)) return null;
            return (Func<LavaMapData?>)Delegate.CreateDelegate(typeof(Func<LavaMapData?>), getter);
        }
        catch (Exception ex)
        {
            MapLog.Warn($"[Maps] The lava map could not be found for the paint map ({ex.Message}); on the Ashlands the paint's alpha stands.");
            return null;
        }
    }

    // ---- status --------------------------------------------------------------------------------------------------------------------

    private static void SetStatus(string line) => SetStatus(new List<string> { line });

    private static void SetStatus(List<string> lines)
    {
        lock (StatusLock) status = lines;
    }
}

/// <summary>
/// <c>bw_ground_bench</c>: times, on the terrain zones round a point of the loaded world, the work of a terrain build (what <c>HeightmapBuilder.Build</c> asks the generator: the four corners, then
/// one <c>GetBiomeHeight</c> per vertex, four on a zone with different corners, every patch included) against the biome precision sampling at 5 and 31, and the per-vertex reads (the grid's
/// biome and colour, the terrain map, the paint map). The build itself is not called: on the main thread it would race the builder thread over the game's biome caches. Main thread; the
/// game stalls while it runs (about a tenth of a second a zone). The numbers decide whether precision 31 stays allowed (CONTRACT-BC: "if N = 31 can't be kept cheap, cap it").
/// </summary>
internal static class GroundBench
{
    internal static void Run(string[] args, Action<string> say)
    {
        WorldGenerator? wg = WorldGenerator.instance;
        if (wg == null || wg.m_world == null || wg.m_world.m_menu)
        {
            say("bw_ground_bench: no world is loaded here.");
            return;
        }
        int side = 3;
        if (args.Length > 0 && int.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)) side = Math.Max(1, Math.Min(9, s));
        Vector3 centre = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
        if (args.Length >= 3 && float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
            centre = new Vector3(x, 0f, z);
        int zx0 = Mathf.RoundToInt(centre.x / 64f) - side / 2, zz0 = Mathf.RoundToInt(centre.z / 64f) - side / 2;

        var build = new List<double>();
        var p5 = new List<double>();
        var p31 = new List<double>();
        double gridBiome = 0, gridColour = 0, terrainReads = 0, paintReads = 0;
        int vertices = 0;
        var sw = new Stopwatch();
        TerrainMapData? terrain = TerrainMapData.Current;
        PaintMapData? paint = PaintMapData.Current;
        for (int i = 0; i < side; i++)
        {
            for (int j = 0; j < side; j++)
            {
                var c = new Vector3((zx0 + i) * 64f, 0f, (zz0 + j) * 64f);
                sw.Restart();
                BiomeSector[] corners = BuildLike(wg, c);
                build.Add(sw.Elapsed.TotalMilliseconds);
                float half = 64f * -0.5f;
                var sampler = new WorldBiomeSampler(wg);
                sw.Restart();
                BiomePrecisionGrid.Sample(ref sampler, c.x + half, c.z + half, 64.0, 6, corners);
                p5.Add(sw.Elapsed.TotalMilliseconds);
                sw.Restart();
                BiomePrecisionGrid g31 = BiomePrecisionGrid.Sample(ref sampler, c.x + half, c.z + half, 64.0, 32, corners);
                p31.Add(sw.Elapsed.TotalMilliseconds);

                // the per-vertex reads of one tile mesh (65 x 65)
                sw.Restart();
                for (int k = 0; k <= 64; k++)
                    for (int l = 0; l <= 64; l++) g31.GetBiome(l / 64f, k / 64f);
                gridBiome += sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                for (int k = 0; k <= 64; k++)
                {
                    float iy = DUtils.SmoothStep(0f, 1f, k / 64f);
                    for (int l = 0; l <= 64; l++) g31.GetColor(DUtils.SmoothStep(0f, 1f, l / 64f), iy, 64);
                }
                gridColour += sw.Elapsed.TotalMilliseconds;
                if (terrain != null)
                {
                    terrain.RefreshEwd();
                    sw.Restart();
                    for (int k = 0; k <= 64; k++)
                        for (int l = 0; l <= 64; l++) terrain.TryColour(c.x - 32f + l, c.z - 32f + k, out _);
                    terrainReads += sw.Elapsed.TotalMilliseconds;
                }
                if (paint != null)
                {
                    Color mask = Color.black;
                    sw.Restart();
                    for (int k = 0; k <= 64; k++)
                        for (int l = 0; l <= 64; l++) paint.Apply(c.x - 32f + l, c.z - 32f + k, Heightmap.Biome.Mistlands, ref mask, null);
                    paintReads += sw.Elapsed.TotalMilliseconds;
                }
                vertices += 65 * 65;
            }
        }
        int zones = side * side;
        double b = Median(build), m5 = Median(p5), m31 = Median(p31);
        say($"bw_ground_bench: {zones} zone(s) round ({centre.x:0}, {centre.z:0}); precision now {BiomePrecisionGrid.Active}.");
        say($"  terrain build (the generator's share of HeightmapBuilder.Build, every patch): median {b:0.00} ms a zone");
        say($"  precision 5 sampling (49 points): median {m5:0.00} ms a zone, {Percent(m5, b)} of a build");
        say($"  precision 31 sampling (1089 points): median {m31:0.00} ms a zone, {Percent(m31, b)} of a build");
        say($"  per vertex (main thread): grid biome {1e6 * gridBiome / vertices:0} ns, grid colour {1e6 * gridColour / vertices:0} ns"
            + (terrain != null ? $", terrain map {1e6 * terrainReads / vertices:0} ns" : "") + (paint != null ? $", paint and moss maps {1e6 * paintReads / vertices:0} ns" : ""));
        MapLog.Info($"[Maps] bw_ground_bench: build {b:0.00} ms, precision 5 {m5:0.00} ms ({Percent(m5, b)}), precision 31 {m31:0.00} ms ({Percent(m31, b)}) a zone, {zones} zone(s).");
    }

    // What HeightmapBuilder.Build asks the generator for one 64 m zone of scale 1 (the game's arithmetic), as a near build; returns the zone's corner regions.
    private static BiomeSector[] BuildLike(WorldGenerator wg, Vector3 centre)
    {
        float half = 64f * -0.5f;
        float x0 = centre.x + half, z0 = centre.z + half;
        float x1 = (float)((double)x0 + 64.0), z1 = (float)((double)z0 + 64.0);
        var corners = new[] { wg.GetBiomeSector(x0, z0), wg.GetBiomeSector(x1, z0), wg.GetBiomeSector(x0, z1), wg.GetBiomeSector(x1, z1) };
        Heightmap.Biome b0 = wg.GetBiome(x0, z0), b1 = wg.GetBiome(x1, z0), b2 = wg.GetBiome(x0, z1), b3 = wg.GetBiome(x1, z1);
        bool uniform = b0 == b1 && b0 == b2 && b0 == b3;
        using (BuilderContext.Pretend(near: true))
        {
            for (int k = 0; k <= 64; k++)
            {
                float wy = (float)((double)z0 + k);
                for (int l = 0; l <= 64; l++)
                {
                    float wx = (float)((double)x0 + l);
                    if (uniform) wg.GetBiomeHeight(b0, wx, wy, out Color _);
                    else
                    {
                        wg.GetBiomeHeight(b0, wx, wy, out Color _);
                        wg.GetBiomeHeight(b1, wx, wy, out Color _);
                        wg.GetBiomeHeight(b2, wx, wy, out Color _);
                        wg.GetBiomeHeight(b3, wx, wy, out Color _);
                    }
                }
            }
        }
        return corners;
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        return values.Count % 2 == 1 ? values[values.Count / 2] : (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2;
    }

    private static string Percent(double part, double whole) => whole > 0 ? (100.0 * part / whole).ToString("0", CultureInfo.InvariantCulture) + "%" : "?";
}
