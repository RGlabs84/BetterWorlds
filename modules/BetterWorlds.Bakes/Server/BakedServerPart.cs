// New for BetterWorlds (the server half as a part of the plugin: design 5.2; the part seam is Bakes-Core's World/BakedPart.cs).

using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using HarmonyLib;

namespace BetterWorlds.Bakes;

// THE SERVER HALF'S LIFE: what the plugin calls on it, and nothing else. Seeding (BakedServer), protection (BakedProtect), the reconciliation at world
// load (BakedReconcile), the vegetation mask (BakedVegetation), the 1 m ground (BakedGround) and the two patches that follow the layer
// (BakedPatches). It also runs on a client: protection, the ground and the vegetation mask are on every machine; the seeding and the reconciliation
// only on the machine that runs the world (their patches test for it).
internal sealed class BakedServerPart : IBakedPart
{
  public string Name => "server";

  // The patch classes of this half, by name for the log.
  private static readonly (string Name, Type Type)[] Group =
  [
    ("seeding (ZoneSystem.PlaceZoneCtrl)", typeof(BakedServer.SeedPatch)),
    ("reconciliation at world load (ZNet.LoadWorld, LoadOldWorld)", typeof(BakedReconcile.WorldLoadPatch)),
    ("protection (WearNTear.Awake)", typeof(BakedProtect.AwakePatch)),
    ("protection (WearNTear.ApplyDamage)", typeof(BakedProtect.DamagePatch)),
    ("protection (Piece.CanBeRemoved)", typeof(BakedProtect.RemovePatch)),
  ];

  private bool installed;

  public void SelfCheck(Action<string> missing)
  {
    var check = BakedSelfCheck.Cached();
    foreach (var member in check.Server)
      missing(member);
    // a member that only a fallback or a nicety needs does not stop the plugin: it is said, and that feature is off
    if (check.Soft.Count > 0 && check.ServerOk)
      BakedLog.Warn("Baked placements: this game build lacks " + string.Join(", ", check.Soft) + "; the features that use them are off or use a fallback.");
  }

  public void Install(Harmony harmony)
  {
    if (installed)
      return;
    installed = true;
    foreach (var (name, type) in Group)
    {
      try
      {
        harmony.CreateClassProcessor(type).Patch();
      }
      catch (Exception e)
      {
        BakedLog.Error($"Baked placements: could not patch {name}: {e}");
      }
    }
    BakedPatches.Init(harmony);
    // the commands' seams over this half
    BakeServices.Reconcile = new BakedReconciler();
    BakeServices.Orphans = new BakedOrphans();
    BakeServices.Server = new BakedServerInfo();
    // IsFootprint also knows the cells round the footprints of an in-game bake's records, which only the vegetation mask works out
    BakedPlacements.FootprintProbe = BakedVegetation.IsFootprint;
    BakedLayerStore.Changed -= OnLayerChanged;
    BakedLayerStore.Changed += OnLayerChanged;
    BakedPatches.Update(BakedLayerStore.Current);
  }

  // The one handler of the layer for this half: the patches that follow it first, then the ground's refresh (the terrain must be built through the new
  // patch). The client manager has its own handler (BakedClient.Subscribe).
  internal static void OnLayerChanged(BakedLayer? old, BakedLayer? next, ZoneKey[]? changed)
  {
    try
    {
      BakedPatches.Update(next);
      // what the layer keeps clear changed (a rebake): the road sweep and the Studio listen
      if (old != null && next != null && BakedPatches.VegetationViaSeam)
        BakedVegetationSeam.Changed(changed);
    }
    catch (Exception e)
    {
      BakedLog.Error($"Baked placements: the patches could not follow the layer: {e}");
    }
    BakedGround.OnLayerChanged(old, next, changed);
  }

  public void WorldBegun(World world)
  {
    if (world != null && world.m_menu)
      return;
    // The layer is current already (BakedStorage.BeginWorld): a new session starts clean, and the patches follow the layer through Changed.
    BakedServer.SessionStarts();
    BakedVegetation.ForgetRadii();
    BakedLatch.Reset();
    try
    {
      // Unity's own limit, not ours (BAKE-DESIGN 3.12): the layer is exact at any distance; what is drawn and stood on is a float.
      float radius = WorldSize.Current.TotalRadius;
      if (radius > 65000f)
        BakedLog.Info($"Baked placements: this world reaches {radius:N0} m from the centre: drawn pieces and their colliders are placed to about 8 mm there (a float's precision).");
    }
    catch (Exception)
    {
      // no world size yet: nothing to say
    }
  }

  public void WorldLoaded()
  {
  }

  public void WorldEnded()
  {
    BakedServer.SessionStarts();
    BakedVegetation.ForgetRadii();
  }

  public void Frame()
  {
  }
}
