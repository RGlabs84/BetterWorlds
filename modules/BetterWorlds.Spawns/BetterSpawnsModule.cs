using System;
using BepInEx;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Maps;
using BetterWorlds.Spawns.Core;
using BetterWorlds.Spawns.Patches;
using BetterWorlds.Spawns.UI;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Spawns;

[BepInPlugin(ModGUID, ModName, ModVersion)]
[BepInDependency("com.wubarrk.betterworlds", BepInDependency.DependencyFlags.HardDependency)]
public class BetterSpawnsModule : BetterWorldsModuleBase, ISpawnDirector, IStudioTab, ILiveSyncable
{
    public const string ModGUID = "com.wubarrk.betterworlds.spawns";
    public const string ModName = "BetterSpawns";
    public const string ModVersion = "0.11.2";

    public override string Id => ModName;
    public override string Name => "Better Spawns & Ecology";
    public override string Version => ModVersion;
    public override int Priority => 100;

    // IStudioTab delegation
    private readonly SpawnsStudioTab _studioTab = new();
    public string TabTitle => _studioTab.TabTitle;
    public int TabOrder => _studioTab.TabOrder;
    public void DrawTab(Rect clientArea) => _studioTab.DrawTab(clientArea);
    public void DrawSceneGizmos() => _studioTab.DrawSceneGizmos();

    // ILiveSyncable
    public string[] WatchedExtensions => [".json", ".png", ".txt"];

    private Harmony? _harmony;

    protected override void Awake()
    {
        SpawnEcologyEngine.Log = Logger;
        base.Awake();
    }

    public override void OnDirectorAwake()
    {
        // Spawning runs on whichever client owns a chunk's spawn controller, so every client must see the same file: the host's copy is synced.
        WorldConfigStore.RegisterSyncedFile(SpawnEcologyEngine.ConfigFileName, affectsWorldgen: false);

        _harmony = new Harmony(ModGUID);
        // One class at a time: a patch that fails to bind must not take the others down with it.
        foreach (Type patch in new[] { typeof(UpdateSpawnListPatch), typeof(SpawnPointRelaxPatch), typeof(SpawnPointGuardPatch), typeof(SpawnAreaPatch), typeof(CreatureSpawnerPatch) })
        {
            try { _harmony.PatchAll(patch); }
            catch (Exception ex) { Logger.LogError($"[{Name}] Harmony patch {patch.Name} failed: {ex}"); }
        }

        Logger.LogInfo($"[{Name}] Ready. Spawn rate, bonus stars, sanctuary and high-ground rules act on copies of the game's spawn data; nothing shared is modified.");
    }

    private void Update()
    {
        _studioTab.Poll();
    }

    private void OnDestroy()
    {
        _harmony?.UnpatchSelf();
    }

    // The running world is a Better Continents v11/v12 world (cached at OnWorldConfigLoaded). BC10 has its own spawn map, so BetterWorlds spawn
    // ecology is identity there unless the user explicitly configured it for THIS world.
    private bool _legacyWorld;

    public override void OnWorldConfigLoaded(World world)
    {
        SpawnEcologyEngine.ResetToDefaults();
        _studioTab.ResetState();
        _legacyWorld = LegacyContinents.Classify(world).Kind != LegacyKind.None;
        LoadFromStore("world config");
        // Better Continents' spawn map (spawnmap.png + spawnmap.txt): every machine reads the synced copy, a world made before 0.11.2 does not take it. A Better Continents world keeps BC10's own.
        _spawnMapLockedWarned = false;
        if (!_legacyWorld && world != null && !world.m_menu) SpawnMap.Start(MapsWorldFlags.Current.BcMaps, "world config");
        else SpawnMap.Clear();
    }

    private bool _spawnMapLockedWarned;

    public override void OnWorldLoaded()
    {
        SpawnEcologyEngine.WorldStartTime = Time.realtimeSinceStartup;
    }

    public override void OnWorldUnload()
    {
        _legacyWorld = false;
        SpawnMap.Clear();
        SpawnEcologyEngine.ResetToDefaults();
        _studioTab.ResetState();
    }

    public bool ModifySpawnCandidate(SpawnSystem.SpawnData spawnData, Vector3 spawnPoint)
    {
        return SpawnEcologyEngine.EvaluateCandidate(spawnData, spawnPoint);
    }

    public void OnExternalFileChanged(string relativePath, string fullPath)
    {
        string name = System.IO.Path.GetFileName(relativePath);
        if (string.Equals(name, MapFiles.Spawnmap, StringComparison.OrdinalIgnoreCase) || string.Equals(name, MapFiles.SpawnmapLegend, StringComparison.OrdinalIgnoreCase))
        {
            if (_legacyWorld || !WorldConfigStore.InWorld) return;
            if (WorldConfigStore.WorldgenLocked)
            {
                if (!_spawnMapLockedWarned)
                {
                    _spawnMapLockedWarned = true;
                    Logger.LogInfo($"[{Name}] {name} changed on disk, but this world's worldgen inputs are frozen (design mode or the live-edit unlock allows it); the spawn map keeps what it had.");
                }
                return;
            }
            SpawnMap.Start(MapsWorldFlags.Current.BcMaps, "reloaded");
            return;
        }
        if (!string.Equals(relativePath, SpawnEcologyEngine.ConfigFileName, StringComparison.OrdinalIgnoreCase)) return;
        LoadFromStore("live edit");
    }

    // A config file in the world's OWN profile folder (not a global template, which a Better Continents world never adopts): the user made it for this world.
    private static bool WorldOwnsConfigFile()
    {
        try
        {
            string? dir = WorldConfigStore.ActiveWorldDir;
            return dir != null && System.IO.File.Exists(System.IO.Path.Combine(dir, SpawnEcologyEngine.ConfigFileName));
        }
        catch { return false; }
    }

    private void LoadFromStore(string reason)
    {
        // A remote client uses what the host provides (the host applied the same rule when it decided what to provide).
        if (_legacyWorld && !WorldConfigStore.IsRemoteClient && !WorldOwnsConfigFile())
        {
            Logger.LogInfo($"[{Name}] Better Continents world without a spawn config of its own: spawn ecology stays identity (BC10 has its own spawn map).");
            return;
        }
        string? json = WorldConfigStore.ReadText(SpawnEcologyEngine.ConfigFileName);
        if (json == null) return;   // no file: defaults
        if (SpawnEcologyEngine.TryApplyJson(json, out string? error))
        {
            Logger.LogInfo($"[{Name}] Loaded {SpawnEcologyEngine.ConfigFileName} ({reason}): rate {SpawnEcologyEngine.GlobalSpawnMultiplier:F2}x, {SpawnEcologyEngine.Zones.Count} zone(s).");
        }
        else
        {
            Logger.LogError($"[{Name}] {SpawnEcologyEngine.ConfigFileName} could not be read ({error}). Keeping the last good settings; the file was not touched.");
        }
    }
}
