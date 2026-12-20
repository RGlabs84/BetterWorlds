// New for BetterWorlds (the 14th plugin, CONTRACT A5.5; design in fix/DUNGEONS-DESIGN.md). Ported in part from VALtima Online Dungeons/ (build 510a91b0, 2026-10-18), by Wubarrk.

using System;
using BepInEx;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Dungeons;

/// <summary>
/// Better Dungeons: the registry of every dungeon interior the game builds, the table of dungeons a world adds (VALtima's valtima-dungeons.json v1 as betterdungeons.json),
/// placement of a vanilla dungeon at coordinates, and the reset (every few hours of world time, only when nobody is inside, tombstones kept). This class is the core the
/// parts hang on: lifecycle, settings, the table, the API (<see cref="DungeonApi"/>). P1: the shell, the pure rules and data, the API surface. P2: the aliases, placement and install, the tag,
/// the ghost spawn and the registry (patches 1 to 7 and 10). P3: the reset engine (the poll, the clock, the reset, the Director's interplay) and bw_dungeon. P4: the spawner patches and the
/// dressing. P5: the Dungeons tab of the studio (UI/DungeonsStudioTab.cs) and the join requirement for a dressed table.
/// </summary>
[BepInPlugin(ModGUID, ModName, ModVersion)]
[BepInDependency("com.wubarrk.betterworlds", BepInDependency.DependencyFlags.HardDependency)]
[BepInDependency("com.wubarrk.betterworlds.locations", BepInDependency.DependencyFlags.HardDependency)]
public sealed class BetterDungeonsModule : BetterWorldsModuleBase, ILiveSyncable, IStudioTab
{
    public const string ModGUID = "com.wubarrk.betterworlds.dungeons";
    public const string ModName = "BetterDungeons";
    // This module's own version (CONTRACT A5.6): it starts at the launch baseline and is updated on its own after launch. The csproj <Version> agrees with it.
    public const string ModVersion = "0.11.2";

    public override string Id => ModName;
    public override string Name => "Better Dungeons";
    public override string Version => ModVersion;
    public override int Priority => 85;

    public static BetterDungeonsModule? Instance { get; private set; }

    // ILiveSyncable: an edited betterdungeons.json (design mode, an admin, the Studio tab) reloads the table.
    public string[] WatchedExtensions => new[] { ".json" };

    // IStudioTab (design 7.2): the Dungeons tab, order 85, between Locations and Vegetation. UI/DungeonsStudioTab.cs.
    private readonly DungeonsStudioTab studioTab = new DungeonsStudioTab();
    public string TabTitle => studioTab.TabTitle;
    public int TabOrder => studioTab.TabOrder;

    private Harmony? harmony;

    protected override void Awake()
    {
        Instance = this;
        DungeonLog.Source = Logger;
        try
        {
            DungeonCfg.Bind(Config);
        }
        catch (Exception e)
        {
            Logger.LogError($"[{Name}] Could not bind the settings: {e}");
        }
        base.Awake();
    }

    public override void OnDirectorAwake()
    {
        // A Director or Locations build that lacks a member this module needs switches it off with one line (A5.6), instead of throwing at the first world.
        string? missing = DungeonSelfCheck.Run();
        if (missing != null)
        {
            DungeonInert.Set(missing);
            Logger.LogError($"[{Name}] Inactive: {missing}.");
            return;
        }

        // The table: a non-worldgen synced file (not frozen with the world, editable live, inline-synced to clients in the join profile), like Locations' own config. A table with creatures
        // or chests makes the join require this module at the same version (DungeonTables.SyncJoin -> WorldConfigStore.RequireModuleForJoin, design 8); it is not a worldgen module.
        WorldConfigStore.RegisterSyncedFile(DungeonTables.FileName, affectsWorldgen: false);
        // The join requirement follows "Enable Dungeons" (switched off: clients need nothing from this module).
        if (DungeonCfg.Enabled != null) DungeonCfg.Enabled.SettingChanged += (_, _) => DungeonTables.ResyncJoin();
        DungeonDefaults.EnsureTemplate();

        DungeonSites.Init();
        harmony = new Harmony(ModGUID);
        // GenerationPatches (design 6, patches 1 to 7 and 10), each class bound on its own. The aliases are registered in the SetupLocations postfix and again in a ClearNonPlacedLocations
        // prefix, both before the Locations module's location-map pin pass (VALtima's review, binding).
        int bound = Patches.GenerationPatches.Apply(harmony);
        // SpawnerPatches (design 6, patches 8 and 9: CreatureSpawner.UpdateSpawner / Spawn), each class bound on its own (P4).
        int boundDressing = Patches.SpawnerPatches.Apply(harmony);

        // The reset engine (P3): the Director's zone protection rule and its zone events; the clock itself runs from the driver. bw_dungeon (admin; it runs where the world is).
        DungeonReset.Init();
        DungeonCommands.Register();

        Logger.LogInfo($"[{Name}] Ready (the table, the aliases, placement and install, the tag and the registry, the reset engine and bw_dungeon, the dressing; {bound} of {Patches.GenerationPatches.All.Length} world patch classes and {boundDressing} of {Patches.SpawnerPatches.All.Length} spawner patch classes bound). {DungeonTables.FileName} is the table.");
    }

    private void Update()
    {
        DungeonDriver.Update(Time.unscaledTime);
    }

    public override void OnWorldConfigLoaded(World world)
    {
        if (DungeonInert.IsInert)
            return;
        // The previous world's table must not outlive it.
        DungeonTables.Forget();
        DungeonTables.ForgetJoin();
        DungeonDriver.Reset();
        if (world == null || world.m_menu)
        {
            DungeonApi.Settings.ApplyFile(null);
            return;
        }
        // Read the world's own file now (its settings block is the file layer of DungeonApi.Settings). A provider (VALtima's lookup depends on the running world) is not asked
        // this early: its table is read on first need, which the SetupLocations postfix (P2) makes early enough for the aliases.
        if (!DungeonTables.HasProvider)
        {
            try
            {
                DungeonTables.Reload();
            }
            catch (Exception e)
            {
                DungeonLog.Error("the table could not be read: " + e);
            }
        }
    }

    public override void OnWorldUnload()
    {
        DungeonTables.Forget();
        DungeonTables.ForgetJoin();
        DungeonDriver.Reset();
        DungeonApi.Settings.ApplyFile(null);
    }

    public void OnExternalFileChanged(string relativePath, string fullPath)
    {
        if (DungeonInert.IsInert)
            return;
        if (!string.Equals(System.IO.Path.GetFileName(relativePath), DungeonTables.FileName, StringComparison.OrdinalIgnoreCase))
            return;
        try
        {
            DungeonApi.ReloadTable();
        }
        catch (Exception e)
        {
            DungeonLog.Error("the table could not be reloaded: " + e);
        }
    }

    public void DrawTab(Rect clientArea) => studioTab.DrawTab(clientArea);

    public void DrawSceneGizmos() => studioTab.DrawSceneGizmos();

    private void OnDestroy()
    {
        try
        {
            harmony?.UnpatchSelf();
        }
        catch (Exception e)
        {
            Logger.LogWarning($"[{Name}] Unpatching failed: {e.Message}");
        }
    }
}
