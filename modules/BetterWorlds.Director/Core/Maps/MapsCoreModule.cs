// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BetterWorlds.API;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// The Director's own module for the shared map core (MAPS-DESIGN 3.0): it binds the per-machine <c>[Maps]</c> settings, registers the map files that go to clients, and runs the map features that have no module of their
/// own: the forest map (<c>forestmap.png</c> and the Forest keys of <c>heightmap.cfg</c>, patching <c>WorldGenerator.GetForestFactor</c> for the worlds that need it) and High Terrain (BC10's patches of the game's height
/// rules, for worlds whose land is high). It is a plain <see cref="IBetterWorldsModule"/>, found by the module registry's discovery like any other, so it needs no line in the Director's own code.
/// Everything a world does here is undone when the world ends.
/// </summary>
public sealed class MapsCoreModule : IBetterWorldsModule, ILiveSyncable
{
    public const string ModuleId = "BetterMaps";
    public const string ForestHarmonyId = "com.wubarrk.betterworlds.maps.forest";

    public string Id => ModuleId;
    public string Name => "Better Maps (shared map core)";
    public string Version => BetterWorldsDirector.Version;
    public bool IsEnabled { get; set; } = true;
    /// <summary>Before BetterLands (10): its maps are read through this module's code.</summary>
    public int Priority => 5;

    public string[] WatchedExtensions => new[] { ".png", ".cfg" };

    // ---- state of the loaded world -------------------------------------------------------------------------------------------------

    private static readonly object StatusLock = new object();
    private static List<string> status = new List<string> { "no world loaded" };
    private static Task<ForestLoader.Result>? forestTask;
    private static Harmony? forestHarmony;
    private static bool forestPatched;
    private static bool lockedWarned;
    private static bool shapes;
    private static MapCfg currentCfg = MapCfg.Empty;

    /// <summary>The lines the Utilities tab shows for the maps ("forestmap.png ...", "High terrain: on ...").</summary>
    public static IReadOnlyList<string> StatusLines
    {
        get
        {
            lock (StatusLock)
            {
                var all = new List<string>(status);
                if (forestLine != null) all.Add(forestLine);
                long resident = TileCache.Resident;
                all.AddRange(MapDecodeFailure.StatusLines);
                all.Add($"map tiles: {resident / (1024 * 1024)} MB decoded of {MapsSettings.MapMemoryMegabytes} MB (Map Memory); Compact Maps {MapsSettings.Compact}, Max Map Size {MapsSettings.MaxMapSize} px");
                return all;
            }
        }
    }

    private static string? forestLine;

    /// <summary>The map config of the loaded world, as read when it loaded (<see cref="MapCfg.Empty"/> at the menu).</summary>
    public static MapCfg CurrentCfg => Volatile.Read(ref currentCfg);

    // ---- lifecycle ---------------------------------------------------------------------------------------------------------------

    public void OnDirectorAwake()
    {
        try
        {
            MapDecodeFailure.IsRemoteClient = () => WorldConfigStore.IsRemoteClient;      // (a map this machine cannot decode refuses a client's join; a host shows it in the status)
            var log = BetterWorldsDirector.Log;
            if (log != null)
            {
                MapLog.InfoSink = log.LogInfo;
                MapLog.WarnSink = log.LogWarning;
                MapLog.ErrorSink = log.LogError;
            }
            BepInEx.BaseUnityPlugin? director = BetterWorldsDirector.Instance;
            if (director != null) MapsConfig.Bind(director.Config);
            // The maps that go to clients: their picture is a blob the server offers, its copy the one every machine uses.
            foreach (string name in MapFiles.SyncedNames)
                WorldConfigStore.RegisterSyncedFile(name, MapFiles.Find(name)!.Worldgen);
            // The rules a world was created with (written once, frozen with it, read by BetterLands and BetterOceans on every machine).
            WorldConfigStore.RegisterSyncedFile(MapsWorldFlags.FileName, affectsWorldgen: true);
            // (Map Edge Drop-off = false, Better Continents' "no edge": the edge group follows the world's flags and cfg, set where the terrain keys are published)
            MapsConsole.Register("bw_maps", "Shows the map features of this world: bw_maps", (_, say) => { foreach (string line in StatusLines) say(line); }, onlyAdmin: false);
            MapLog.Info($"[Maps] Ready. Map tiles above {MapsSettings.CompactAbove} px, the forest map and High Terrain are part of this build ([Maps] in the BepInEx config).");
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[Maps] The map core could not start: {ex}");
        }
    }

    public void OnWorldConfigLoaded(World world)
    {
        try
        {
            ForestTrees.Restore();    // a world that was not unloaded properly
            ClearForest();
            MapLog.ForgetOnce();
            MapDecodeFailure.Clear();
            lockedWarned = false;
            bool menu = world == null || world.m_menu;
            bool legacy = !menu && LegacyContinents.Classify(world!).Kind != LegacyKind.None;
            shapes = !menu && !legacy;
            var lines = new List<string>();
            if (!shapes)
            {
                Volatile.Write(ref currentCfg, MapCfg.Empty);
                MapsWorldFlags.Publish(MapsWorldFlags.Legacy);
                BcTerrainKeys.Publish(BcTerrainKeys.Off);
                EdgePatches.SetNoEdge(false, false);
                SetStatus(menu ? "no world loaded" : "Better Continents world: BC10 owns its maps");
                ApplyHighTerrain(HighTerrainInput.None, lines);
                return;
            }

            // First, before BetterLands and BetterOceans read them: the rules this world was created with (a world made before 0.11.2 keeps the old ones).
            MapsWorldFlags flags = MapsWorldFlags.ResolveForWorld(world!.m_name);
            MapCfg cfg = MapCfg.ForWorld(out string source);
            Volatile.Write(ref currentCfg, cfg);
            MapSquare square = MapSquare.Resolve(cfg, out string? squareProblem);
            if (squareProblem != null) MapLog.Warn("[Maps] " + squareProblem);
            lines.Add($"map config: {source}; square {square}");
            lines.Add($"worldgen rules ({MapsWorldFlags.FileName}): {flags}");
            bool noiseOnly = WorldConfigStore.Exists("noisestack.json") && !WorldConfigStore.Exists("heightmap.png");      // a Better Continents preset world: the game's terrain over the noise
            foreach (string note in cfg.UnsupportedNotes(flags.BcTerrainKeys, flags.BcEdgeKey, noiseOnly)) MapLog.Warn("[Maps] " + cfg.Source + ": " + note);
            PublishTerrainKeys(cfg, flags, lines, world!.m_name);

            StartForest(cfg, square, lines);
            ApplyHighTerrain(HighTerrainInputOf(cfg), lines);
            SetStatus(lines);
        }
        catch (Exception ex)
        {
            MapLog.Error($"[Maps] The maps of this world could not be set up: {ex}");
        }
    }

    public void OnWorldInit(WorldGenerator worldGen) { }

    public void OnWorldLoaded()
    {
        try
        {
            if (!shapes || WorldConfigStore.IsRemoteClient) return;
            // Forest Factor Overrides All Trees: only the host places vegetation, and the vegetation list exists from here on.
            Task<ForestLoader.Result>? task = forestTask;
            if (task == null) return;
            ForestLoader.Result r = task.Result;
            if (!r.State.OverridesAllTrees || ZoneSystem.instance == null) return;
            int n = ForestTrees.Apply(ZoneSystem.instance);
            MapLog.Info($"[Maps] Forest Factor Overrides All Trees: {n} tree entries of the vegetation list follow the forest factor.");
        }
        catch (Exception ex)
        {
            MapLog.Error($"[Maps] Forest Factor Overrides All Trees could not be applied: {ex.Message}");
        }
    }

    public void OnWorldUnload()
    {
        try
        {
            Teardown();
            MapDecodeFailure.Clear();
            MapsWorldFlags.Publish(MapsWorldFlags.Legacy);
            BcTerrainKeys.Publish(BcTerrainKeys.Off);
            EdgePatches.SetNoEdge(false, false);
            shapes = false;
            Volatile.Write(ref currentCfg, MapCfg.Empty);
            SetStatus("no world loaded");
        }
        catch (Exception ex)
        {
            MapLog.Error($"[Maps] The maps of this world could not be put away: {ex.Message}");
        }
    }

    public void OnHeightmapRebuilt(Heightmap heightmap) { }
    public void OnZoneGenerated(ZoneSystem zoneSystem, Vector3 referencePosition) { }
    void IBetterWorldsModule.OnGUI() { }

    // ---- live edits ------------------------------------------------------------------------------------------------------------------

    public void OnExternalFileChanged(string relativePath, string fullPath)
    {
        try
        {
            string name = System.IO.Path.GetFileName(relativePath);
            bool forest = string.Equals(name, MapFiles.Forestmap, StringComparison.OrdinalIgnoreCase);
            bool cfg = string.Equals(name, MapCfg.FileName, StringComparison.OrdinalIgnoreCase);
            if (!shapes || !(forest || cfg)) return;
            if (WorldConfigStore.WorldgenLocked)
            {
                if (!lockedWarned)
                {
                    lockedWarned = true;
                    MapLog.Info($"[Maps] {name} changed on disk, but this world's worldgen inputs are frozen (design mode or the live-edit unlock allows it); the forest keeps what it had.");
                }
                return;
            }
            var lines = new List<string>();
            MapCfg newCfg = MapCfg.ForWorld(out string source);
            Volatile.Write(ref currentCfg, newCfg);
            if (cfg) PublishTerrainKeys(newCfg, MapsWorldFlags.Current, lines, null);       // (BetterLands reloads its heights from the same cfg)
            MapSquare square = MapSquare.Resolve(newCfg);
            StartForest(newCfg, square, lines);
            if (cfg) ApplyHighTerrain(HighTerrainInputOf(newCfg), lines);        // (Heightmap Amount or High Terrain changed: the patches follow the world's heights)
            else lines.Add("High terrain: " + HighTerrainToggles.Status());
            SetStatus(lines);
            if (!WorldConfigStore.IsRemoteClient && ZoneSystem.instance != null)
            {
                ForestTrees.Restore();
                if (forestTask != null && forestTask.Result.State.OverridesAllTrees) ForestTrees.Apply(ZoneSystem.instance);
            }
            MapLog.Info($"[Maps] {name} reloaded ({source}).");
        }
        catch (Exception ex)
        {
            MapLog.Error($"[Maps] {relativePath} could not be reloaded: {ex.Message}");
        }
    }

    // ---- Better Continents' terrain keys ------------------------------------------------------------------------------------------

    /// <summary>
    /// The terrain keys of heightmap.cfg as this world applies them (CONTRACT-BC formats 5 and 6), published before BetterLands loads (this module runs first): one log line with the rule and the keys that
    /// are in effect, and the same in the status.
    /// </summary>
    private static void PublishTerrainKeys(MapCfg cfg, MapsWorldFlags flags, List<string> lines, string? worldName)
    {
        var notes = new List<string>();
        BcTerrainKeys keys = BcTerrainKeys.From(cfg, flags.BcTerrainKeys, notes);
        foreach (string n in notes) MapLog.Warn("[Maps] " + cfg.Source + ": " + n);
        BcTerrainKeys.Publish(keys);
        string line = keys.Describe();
        MapLog.Info($"[Maps] {(worldName != null ? "World '" + worldName + "': " : "")}{line}.");
        lines.Add(line);
        // Map Edge Drop-off = false in two parts (CONTRACT-BC format 6b): the edge checks by the world's BcEdgeKey rule, the heights' edge by its terrain keys
        bool noEdgeChecks = BcTerrainKeys.NoEdgeChecks(cfg, flags.BcEdgeKey), noEdgeHeights = keys.Applies && !keys.MapEdgeDropoff;
        EdgePatches.SetNoEdge(noEdgeChecks, noEdgeHeights);
        if (noEdgeChecks || noEdgeHeights)
            lines.Add("map edge: " + (noEdgeChecks ? "no ship push, edge kill, edge water or edge wind" : "the world's own") + "; heights: " + (noEdgeHeights ? "no drop at the edge" : "the edge of the world's size") +
                      " (Map Edge Drop-off = false)");
    }

    // ---- forest ------------------------------------------------------------------------------------------------------------------

    private static void StartForest(MapCfg cfg, MapSquare square, List<string> lines)
    {
        byte[]? bytes = WorldConfigStore.ReadBytes(MapFiles.Forestmap);
        if (!ForestLoader.HasForestKeys(cfg) && bytes == null)
        {
            ClearForest();
            SetForestLine("forest: the game's own (no Forest key in the map config, no forestmap.png)");
            return;
        }
        // The map is decoded on a worker (a 16251 px picture takes seconds); the first call of the patch waits for it, so what a world's trees do never depends on timing.
        var task = Task.Run(() =>
        {
            ForestLoader.Result r = ForestLoader.Build(cfg, square, bytes);
            foreach (MapNote n in r.Notes) Say(n);
            return r;
        });
        forestTask = task;
        ForestFactorPatch.Pending = task.ContinueWith(t => t.Status == TaskStatus.RanToCompletion && t.Result.State.NeedsPatch ? t.Result.State : null, TaskContinuationOptions.ExecuteSynchronously);
        if (!forestPatched) PatchForest();
        // (a world whose forest settings need no patch leaves the patch on with a null state: it costs two cheap calls; the next unload takes it off)
        SetForestLine("forest: loading ...");
        task.ContinueWith(t =>
        {
            // (a newer load may have replaced this one already)
            if (!ReferenceEquals(forestTask, task)) return;
            SetForestLine(t.Status == TaskStatus.RanToCompletion ? "forest: " + t.Result.Summary : "forest: could not be set up (" + (t.Exception?.GetBaseException().Message ?? "failed") + ")");
        });
    }

    private static void ClearForest()
    {
        forestTask = null;
        MapDecodeFailure.Resolve(MapFiles.Forestmap);
        SetForestLine(null);
        ForestFactorPatch.Pending = null;
        ForestFactorPatch.State = null;
        UnpatchForest();
    }

    private static void PatchForest()
    {
        try
        {
            System.Reflection.MethodInfo? original = AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetForestFactor), new[] { typeof(Vector3) });
            if (original == null)
            {
                MapLog.Error("[Maps] WorldGenerator.GetForestFactor(Vector3) was not found: the forest map is not applied.");
                return;
            }
            forestHarmony ??= new Harmony(ForestHarmonyId);
            forestHarmony.Patch(original,
                prefix: new HarmonyMethod(typeof(ForestFactorPatch), nameof(ForestFactorPatch.Prefix)),
                postfix: new HarmonyMethod(typeof(ForestFactorPatch), nameof(ForestFactorPatch.Postfix)));
            forestPatched = true;
        }
        catch (Exception ex)
        {
            MapLog.Error($"[Maps] The forest factor patch could not be applied; the forest map is not used: {ex.Message}");
        }
    }

    private static void UnpatchForest()
    {
        try
        {
            if (forestPatched && forestHarmony != null)
            {
                System.Reflection.MethodInfo? original = AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetForestFactor), new[] { typeof(Vector3) });
                if (original != null) forestHarmony.Unpatch(original, HarmonyPatchType.All, ForestHarmonyId);
            }
        }
        catch (Exception ex)
        {
            MapLog.Warn($"[Maps] The forest factor patch could not be removed: {ex.Message}");
        }
        forestPatched = false;
    }

    // ---- high terrain ------------------------------------------------------------------------------------------------------------

    // What the world's cfg and files say to High Terrain: Heightmap Amount (default 1), Sea Level Adjustment (0.5), High Terrain = Auto | On | Off, and whether there is a heightmap.png.
    private static HighTerrainInput HighTerrainInputOf(MapCfg cfg)
    {
        bool hasHeightmap = WorldConfigStore.Exists("heightmap.png");
        if (!cfg.TryHeightmapAmount(out float amount)) amount = 1f;
        if (!cfg.TryFloat(MapCfg.SeaLevelAdjustment, out float sea)) sea = 0.5f;
        HighTerrainMode mode = HighTerrainMode.Auto;
        if (cfg.Has(MapCfg.HighTerrain) && !cfg.TryEnum(MapCfg.HighTerrain, out mode))
        {
            cfg.TryString(MapCfg.HighTerrain, out string raw);
            MapLog.Warn($"[Maps] High Terrain = '{raw}' is not Auto, On or Off; Auto is used.");
            mode = HighTerrainMode.Auto;
        }
        BcTerrainKeys keys = BcTerrainKeys.Current;      // (published just before, from the same cfg)
        return new HighTerrainInput(true, hasHeightmap, amount, sea, mode, keys.Blend, keys.Add, keys.OverrideAll, keys.Alpha);
    }

    private static void ApplyHighTerrain(HighTerrainInput input, List<string> lines)
    {
        string? note = HighTerrain.Update(input);
        if (note != null) MapLog.Info("[Maps] " + note);
        HighTerrainToggles.Update();
        lines.Add("High terrain: " + HighTerrainToggles.Status());
    }

    // ---- common --------------------------------------------------------------------------------------------------------------------

    private static void Teardown()
    {
        ForestTrees.Restore();
        ClearForest();
        HighTerrain.Update(HighTerrainInput.None);
        HighTerrainToggles.Update();
    }

    private static void Say(MapNote n)
    {
        string text = "[Maps] " + n.Text;
        switch (n.Level)
        {
            case MapNoteLevel.Error: MapLog.Error(text); break;
            case MapNoteLevel.Warning: MapLog.Warn(text); break;
            default: MapLog.Info(text); break;
        }
    }

    private static void SetForestLine(string? line)
    {
        lock (StatusLock) forestLine = line;
    }

    private static void SetStatus(string line) => SetStatus(new List<string> { line });

    private static void SetStatus(List<string> lines)
    {
        lock (StatusLock) status = lines;
    }
}
