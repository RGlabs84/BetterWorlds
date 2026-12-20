// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4); adapted for BetterWorlds (the seams to the server and client halves, the store and the transport).

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Bakes;

// What the commands need from the other parts of the plugin, reached through small interfaces so that the whole runner runs offline against stand-ins: the
// reconciliation of Live pieces and the orphans (the server half), the drawing's counts, hide and show (the client half). The halves put their own in
// when they install (IBakedPart.Install); until they do, the defaults say that the part is not there.
internal static class BakeServices
{
  public static IBakeReconcile? Reconcile { get; set; }
  public static IBakeClientTools Client { get; set; } = new NoClientTools();
  public static IBakeOrphans Orphans { get; set; } = new NoOrphans();
  public static IBakeServerInfo Server { get; set; } = new NoServerInfo();
  public static IBakeWorldView World { get; set; } = new GameWorldView();
}

// The tools that act on this machine's drawing of the baked pieces.
internal interface IBakeClientTools
{
  // Why this build has none, or null.
  string? Unavailable { get; }
  // In view now, per kind (stats), one line at a time.
  void Stats(Action<string> say);
  // This client's drawing off and on; colliders stay.
  void Hide();
  void Show();
  // The prefabs the layer's palette names that this game does not have; null when not known.
  IReadOnlyList<string>? MissingKinds();
}

// A piece the layer once held and no longer does, which stays where it is (a container that holds items): the reconciliation lists them.
internal sealed class BakeOrphan
{
  public ZDOID Id { get; init; }
  public string Prefab { get; init; } = "";
  public Vector3 Position { get; init; }
  public string Reason { get; init; } = "";
  public bool HoldsItems { get; init; }
}

internal interface IBakeOrphans
{
  string? Unavailable { get; }
  IReadOnlyList<BakeOrphan> List();
  void Destroy(IEnumerable<ZDOID> ids, Action<string> say);
}

// What `info` says that only the server half knows.
internal interface IBakeServerInfo
{
  // How many seeded Live pieces this world holds (-1: not known).
  int LivePieces();
  // The lines about consumables (kinds the game places once as real objects); asked only where a world is up.
  IEnumerable<string> ConsumableLines(BakedLayer layer);
}

// The world's objects, as `check` needs them: the real pieces that stand where a record is.
internal interface IBakeWorldView
{
  bool Ready { get; }
  // The game's prefab of that name: its hash, or 0 when it has none.
  int PrefabOf(string name);
  // Every object whose own zone is one of these (the zone's sector list and its portals, each object kept only if its own zone is that one).
  void Gather(IReadOnlyList<ZoneKey> zones, List<WorldObject> into);
}

// One object as the world lists it.
internal readonly struct WorldObject
{
  public int Prefab { get; init; }
  public float X { get; init; }
  public float Y { get; init; }
  public float Z { get; init; }
  // How the ZDO stores its turn (Euler angles in degrees).
  public float RotY { get; init; }
}

internal sealed class NoClientTools : IBakeClientTools
{
  public string? Unavailable => "the drawing is not part of this machine (a server has no screen)";
  public void Stats(Action<string> say) { }
  public void Hide() { }
  public void Show() { }
  public IReadOnlyList<string>? MissingKinds() => null;
}

internal sealed class NoOrphans : IBakeOrphans
{
  public string? Unavailable => "the server half of baked placements is not running here";
  public IReadOnlyList<BakeOrphan> List() => Array.Empty<BakeOrphan>();
  public void Destroy(IEnumerable<ZDOID> ids, Action<string> say) { }
}

internal sealed class NoServerInfo : IBakeServerInfo
{
  public int LivePieces() => -1;
  public IEnumerable<string> ConsumableLines(BakedLayer layer) => Array.Empty<string>();
}

// The game's objects for `check`: ZDOMan's sector lists through the game's own (patched, scheme-aware) SectorToIndex.
internal sealed class GameWorldView : IBakeWorldView
{
  public bool Ready => ZNet.instance != null && ZDOMan.instance != null && ZNetScene.instance != null && ZNet.World != null;

  public int PrefabOf(string name)
  {
    var scene = ZNetScene.instance;
    if (scene == null)
      return 0;
    int hash = name.GetStableHashCode();
    return scene.GetPrefab(hash) != null ? hash : 0;
  }

  public void Gather(IReadOnlyList<ZoneKey> zones, List<WorldObject> into)
  {
    var man = ZDOMan.instance;
    if (man == null)
      return;
    // The zone and its three upper neighbours are read (BakedZoneObjects: the game files a piece up to 25 cm below a zone's upper border one zone up).
    foreach (var zone in zones)
      foreach (var zdo in BakedZoneObjects.In(man, zone.ToVector2s()))
      {
        var at = zdo.GetPosition();
        into.Add(new WorldObject { Prefab = zdo.GetPrefab(), X = at.x, Y = at.y, Z = at.z, RotY = zdo.GetRotation().eulerAngles.y });
      }
  }
}

// The world's files behind IBakeStore.
internal sealed class BakedStoreAdapter : IBakeStore
{
  public string Folder => BakedStorage.BakeFolder;

  public bool Install(BakedLayer layer, string who, string reason, out string error) => BakedStorage.Install(layer, reason, who, out error);

  public bool Remove(BakedLayer layer, string who, out string movedTo, out string error) => BakedStorage.Remove(layer, who, out movedTo, out error);

  public BakedLayer? ReadPrevious(BakedLayer current, out string fileName)
  {
    fileName = "";
    var kept = BakedStorage.PreviousOf(current);
    if (kept == null)
      return null;
    fileName = Path.GetFileName(kept.Path);
    var layer = BakedStorage.ReadWorldFile(kept.Path, "the kept layer " + fileName, out string problem);
    if (layer == null)
      BakedLog.Warn("Baked placements: " + problem);
    return layer;
  }

  public string WriteProblem()
  {
    string folder = BakedStorage.WorldFolder ?? "";
    if (folder.Length == 0)
      return "this world has no profile folder";
    try
    {
      Directory.CreateDirectory(BakedStorage.BakeFolder);
      string probe = Path.Combine(BakedStorage.BakeFolder, ".write-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
      File.WriteAllBytes(probe, new byte[] { 1 });
      File.Delete(probe);
      return "";
    }
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
    {
      return $"the folder {BakedStorage.BakeFolder} cannot be written ({e.Message})";
    }
  }

  public ISet<uint> KeptRevisions() => new HashSet<uint>(BakedStorage.Kept.Select(k => k.Revision));
}

// The players' side of a change of the layer: who is connected, and sending the new layer and waiting for it (design 3.4).
internal sealed class BakedTransport : IBakeTransport
{
  // Seconds, always going forward; the offline suite replaces it.
  internal static Func<double> Clock = () => Time.realtimeSinceStartup;

  // The most the operation waits after it has sent: then it goes on and names those who did not answer.
  internal static double WaitSeconds = 30.0;

  // A command runs only where the world is, which is where the clients are known.
  public string? Unavailable => BakedStorage.OwnsWorld ? null : "this machine does not run the world, so it has no players to send a layer to";

  public int Players => DirectorFacades.Peers().Count(p => p.Ready);

  public IReadOnlyList<string> PlayersWithoutPlugin => DirectorFacades.Peers().Where(p => p.Ready && !p.HasBakes).Select(p => p.Name).ToList();

  public IEnumerator Push(LayerChange change, Action<BakePush> done)
  {
    if (change.Layer == null)
    {
      done(new BakePush { Summary = "no layer is left to send" });
      yield break;
    }
    double began = Clock();
    var peers = DirectorFacades.Peers().Where(p => p.Ready).ToList();
    var result = BakedDelivery.PushToPlayers();
    if (!result.Available)
    {
      done(new BakePush { Summary = peers.Count == 0 ? $"layer revision {change.Revision}: no player to send it to" : $"layer revision {change.Revision} could not be sent: {result.Note}. The players get it when they next join" });
      yield break;
    }
    if (result.Queued == 0)
    {
      string why = result.SkippedMissingModule.Count > 0 ? $"; {string.Join(", ", result.SkippedMissingModule)} lack{(result.SkippedMissingModule.Count == 1 ? "s" : "")} Better Bakes and cannot join this world" : "";
      done(new BakePush { Summary = $"layer revision {change.Revision}: no player to send it to{why}" });
      yield break;
    }
    // Waits until every player has answered or left, at most WaitSeconds.
    IReadOnlyList<string> waiting = Array.Empty<string>();
    while (!BakedDelivery.Acked(result.Version, out waiting))
    {
      if (Clock() - began > WaitSeconds)
        break;
      yield return null;
    }
    double took = Clock() - began;
    string text = $"layer revision {change.Revision} sent to {result.Queued} player{(result.Queued == 1 ? "" : "s")}; ";
    if (waiting.Count == 0)
      text += $"{result.Queued} of {result.Queued} ready in {BakeText.Seconds(took)}";
    else
      text += $"{result.Queued - waiting.Count} of {result.Queued} ready in {BakeText.Seconds(took)}; no answer in {WaitSeconds:0} s from {string.Join(", ", waiting)} (the operation went on without them)";
    if (result.SkippedMissingModule.Count > 0)
      text += $"; {string.Join(", ", result.SkippedMissingModule)} lack{(result.SkippedMissingModule.Count == 1 ? "s" : "")} Better Bakes and {(result.SkippedMissingModule.Count == 1 ? "was" : "were")} not sent it";
    done(new BakePush { Summary = text, Seconds = took });
  }
}

// The Live pieces follow the layer when the server half has said how (BakeServices.Reconcile).
internal sealed class NoReconcile : IBakeReconcile
{
  public IEnumerator Run(BakedLayer? old, LayerChange change, Action<string> say)
  {
    say("The server half of baked placements is not running here, so the live pieces were not reconciled; they follow at the next world load.");
    yield break;
  }

  public IEnumerator Preview(BakedLayer? old, BakedLayer? next, Action<string> say)
  {
    yield break;
  }
}

internal static class BakeRuntime
{
  // The context of a command in the running game, or null with no world loaded.
  internal static BakeContext? Context(Action<string> say, BakeWho who, string name)
  {
    if (!BakeServices.World.Ready)
      return null;
    return new BakeContext
    {
      WorldReady = () => BakeServices.World.Ready,
      Layer = new LayerPort(),
      Transport = new BakedTransport(),
      Reconcile = BakeServices.Reconcile ?? new NoReconcile(),
      Store = new BakedStoreAdapter(),
      Say = say,
      Log = BakedLog.Info,
      Who = who,
      Name = name,
    };
  }
}
