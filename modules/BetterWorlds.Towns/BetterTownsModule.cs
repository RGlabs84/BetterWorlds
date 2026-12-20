using System;
using BepInEx;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Towns.Core;
using BetterWorlds.Towns.Patches;
using BetterWorlds.Towns.UI;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Towns;

[BepInPlugin(ModGUID, ModName, ModVersion)]
[BepInDependency("com.wubarrk.betterworlds", BepInDependency.DependencyFlags.HardDependency)]
public class BetterTownsModule : BetterWorldsModuleBase, ITownDirector, IStudioTab, ILiveSyncable
{
    public const string ModGUID = "com.wubarrk.betterworlds.towns";
    public const string ModName = "BetterTowns";
    public const string ModVersion = "0.11.0";

    public override string Id => ModName;
    public override string Name => "Better Towns & Settlements";
    public override string Version => ModVersion;
    public override int Priority => 70;

    // IStudioTab delegation
    private readonly TownsStudioTab _studioTab = new();
    public string TabTitle => _studioTab.TabTitle;
    public int TabOrder => _studioTab.TabOrder;
    public void DrawTab(Rect clientArea) => _studioTab.DrawTab(clientArea);
    public void DrawSceneGizmos() => _studioTab.DrawSceneGizmos();

    // ILiveSyncable
    public string[] WatchedExtensions => [".json"];

    private Harmony? _harmony;

    protected override void Awake()
    {
        Plugin.Log = Logger;
        Plugin.Host = this;
        base.Awake();
    }

    public override void OnDirectorAwake()
    {
        // Town records drive spawning on whichever client owns a chunk, so the host's towns.json is synced to every client. Runtime file: it can
        // change while playing (a stronghold is liberated).
        WorldConfigStore.RegisterSyncedFile(TownPopulationEngine.ConfigFileName, affectsWorldgen: false);

        // Baked town pieces and the people of a town are built by us, not by the world: zone regeneration keeps them and leaves their zones alone.
        ZoneRegenerator.ProtectStringKey(TownPopulationEngine.TownTag);
        ZoneRegenerator.ProtectStringKey(TownPopulationEngine.GarrisonTag);

        _harmony = new Harmony(ModGUID);
        try { _harmony.PatchAll(typeof(TownSpawnsPatch)); }
        catch (Exception ex) { Logger.LogError($"[{Name}] Harmony patch failed: {ex}"); }

        Logger.LogInfo($"[{Name}] Ready. Towns are built from blueprints on demand (Studio > Towns); liberated towns keep hostile monsters from spawning.");
    }

    private void Update()
    {
        _studioTab.Poll();
        TownPopulationEngine.TickLiberation(this);
    }

    private void OnDestroy()
    {
        _harmony?.UnpatchSelf();
    }

    public override void OnWorldConfigLoaded(World world)
    {
        ResetAll();
        TownPopulationEngine.Reload("world config");
    }

    public override void OnWorldUnload()
    {
        ResetAll();
    }

    private void ResetAll()
    {
        // A bake in progress is killed by StopAllCoroutines: write what it has created so far first, so the pieces can still be replaced or removed.
        try { TownBakeRegistry.Flush(); } catch (Exception ex) { Logger.LogWarning($"[{Name}] Could not flush the bake registry: {ex.Message}"); }
        StopAllCoroutines();
        TownPopulationEngine.Reset();
        TownPopulationEngine.ResetTicker();
        TownSpawnsPatch.ClearCache();
        _studioTab.ResetState();
    }

    public bool IsInsideTown(float wx, float wz, out string townName)
    {
        if (TownPopulationEngine.IsInsideAnyTown(new Vector3(wx, 0, wz), out var town) && town != null)
        {
            townName = town.Name;
            return true;
        }
        townName = "";
        return false;
    }

    public void OnExternalFileChanged(string relativePath, string fullPath)
    {
        if (!string.Equals(relativePath, TownPopulationEngine.ConfigFileName, StringComparison.OrdinalIgnoreCase)) return;
        TownPopulationEngine.Reload("live edit");
    }
}
