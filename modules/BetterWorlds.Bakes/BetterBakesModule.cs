// New for BetterWorlds (the 13th plugin: baked placements, ported from Better Continents 10; see BAKE-DESIGN.md 3.1).

using System;
using BepInEx;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Bakes;

/// <summary>
/// Better Bakes: towns held as world data instead of objects. A world's <c>placements.bcp</c> (Better Continents' format 1, byte for byte) is
/// stored in its profile folder, delivered to players over the Director's map back channel, drawn by every client with GPU instancing and welded
/// colliders, and seeded on the server as real pieces only where a piece has state (doors, stations). The server half and the client half are
/// <see cref="IBakedPart"/>s; this class is the core they hang on: lifecycle, settings, storage, delivery, commands.
/// </summary>
[BepInPlugin(ModGUID, ModName, ModVersion)]
[BepInDependency("com.wubarrk.betterworlds", BepInDependency.DependencyFlags.HardDependency)]
public sealed class BetterBakesModule : BetterWorldsModuleBase, ILiveSyncable, IStudioTab
{
  public const string ModGUID = "com.wubarrk.betterworlds.bakes";
  public const string ModName = "BetterBakes";
  // This module's own version (CONTRACT A5.6): it starts at the launch baseline and is updated on its own after launch. The csproj <Version> agrees with it.
  public const string ModVersion = "0.11.0";

  public override string Id => ModName;
  public override string Name => "Better Baked Placements";
  public override string Version => ModVersion;
  public override int Priority => 75;

  public static BetterBakesModule? Instance { get; private set; }

  // ILiveSyncable: an updated layer (a rebake pushed to this client) arrives as a changed .bcp.
  public string[] WatchedExtensions => new[] { ".bcp" };

  // IStudioTab
  private readonly BakedStudioTab studioTab = new();
  public string TabTitle => studioTab.TabTitle;
  public int TabOrder => studioTab.TabOrder;
  public void DrawTab(Rect clientArea) => studioTab.DrawTab(clientArea);
  public void DrawSceneGizmos() => studioTab.DrawSceneGizmos();

  private Harmony? harmony;
  private bool installed;

  protected override void Awake()
  {
    Instance = this;
    BakedLog.Source = Logger;
    try
    {
      BakedSettings.Bind(Config);
    }
    catch (Exception e)
    {
      Logger.LogError($"[{Name}] Could not bind the settings: {e}");
    }
    base.Awake();
  }

  public override void OnDirectorAwake()
  {
    // A game build that lacks a member the parts need switches the plugin off (design K12) instead of throwing at the first world.
    string? missing = BakedParts.SelfCheck();
    if (missing != null)
    {
      BakedInert.Set(missing);
      return;
    }

    harmony = new Harmony(ModGUID);
    BakedParts.Each("Install", part => part.Install(harmony));
    try
    {
      BakeCommands.Register();
    }
    catch (Exception e)
    {
      Logger.LogError($"[{Name}] Could not register the console commands: {e}");
    }
    RegisterZoneProtection();
    BakedPaint.Install();
    installed = true;
    Logger.LogInfo($"[{Name}] Ready: {BakedParts.All.Count} part(s) ({string.Join(", ", System.Linq.Enumerable.Select(BakedParts.All, p => p.Name))}); bw_bake help lists the commands.");
  }

  // Baked pieces survive a design-mode regeneration and protect their zone (design 3.9). A Live piece is an object: the int key bc_bake_id marks it.
  // The data-only rule (a zone whose layer has records but no piece) is the Director's AddZoneProtectionRule (design 3.13 D3), added when it lands.
  private static void RegisterZoneProtection()
  {
    try
    {
      ZoneRegenerator.AddProtectionRule(BakedKeys.IsBaked);
      BakedZoneProtection.Register();
    }
    catch (Exception e)
    {
      BakedLog.Error("Baked placements: could not register the zone protection rules (" + e.GetBaseException().Message + "); design-mode regeneration will not know baked zones.");
    }
  }

  public override void OnWorldConfigLoaded(World world)
  {
    if (BakedInert.IsInert)
      return;
    if (world != null && world.m_menu)
    {
      // The menu world: nothing is baked there, and nothing from a world that was left without an unload stays.
      BakedStorage.EndWorld();
      return;
    }
    try
    {
      BakedStorage.BeginWorld(world!);
    }
    catch (Exception e)
    {
      BakedLog.Error("Baked placements: the world's layer could not be set up: " + e);
    }
    BakedParts.Each("WorldBegun", part => part.WorldBegun(world!));
  }

  public override void OnWorldLoaded()
  {
    if (BakedInert.IsInert)
      return;
    BakedParts.Each("WorldLoaded", part => part.WorldLoaded());
  }

  public override void OnWorldUnload()
  {
    try
    {
      BakedStorage.EndWorld();
    }
    catch (Exception e)
    {
      BakedLog.Error("Baked placements: the world's layer could not be released: " + e);
    }
    BakedParts.Each("WorldEnded", part => part.WorldEnded());
  }

  private void Update()
  {
    if (!installed)
      return;
    BakedDelivery.Frame();
    BakedParts.Each("Frame", part => part.Frame());
  }

  public void OnExternalFileChanged(string relativePath, string fullPath)
  {
    if (BakedInert.IsInert)
      return;
    if (!string.Equals(System.IO.Path.GetExtension(relativePath), ".bcp", StringComparison.OrdinalIgnoreCase))
      return;
    BakedDelivery.OnExternalFileChanged(relativePath);
  }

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
