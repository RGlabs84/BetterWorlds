// New for BetterWorlds (P2/P11, design 5.3 b "crash proof extended for the per-world file"). Better Continents proved its in-game bake by stopping it at every mutation and
// pairing every moment the objects were saved with every moment the layer was saved. A load has less to prove: the layer file is durable the instant it is written (temp, flush,
// rename), BEFORE the first live piece is touched; the objects are durable only at a world save, which can be any moment after. So the pairs a crash can leave are
// (old file, the world as it was) and (new file, the world after k of the reconciliation's changes, for every k). The reconciliation at the next world load must leave every Live
// record with exactly one piece, no piece without a record, and a second pass must change nothing, whichever pair it finds.
using System;
using System.Collections.Generic;
using System.Linq;
using BetterWorlds.Bakes;
using UnityEngine;

namespace BakesHarness;

internal static partial class Tests
{
  private static uint lcPieces;

  private static List<LiveRecord> LcRecords(BakedLayer layer)
  {
    var list = new List<LiveRecord>();
    foreach (var r in layer.AllRecords())
    {
      var entry = layer.Palette[r.Palette];
      if (entry.Role != BakedRole.Live)
        continue;
      list.Add(new LiveRecord(r.SourceNumber, r.Id, r.Zone, entry.Name.GetStableHashCode(), r.Position, r.Rotation, false));
    }
    return list;
  }

  private static ReconcileInput LcInput(BakedLayer layer, List<WorldPiece> world) =>
    new() { Layer = layer, Revision = layer.Revision, Records = LcRecords(layer), Pieces = world.ToList(), IsGenerated = _ => true };

  // The first `count` changes of a plan carried out on a copy of the world (all of them when count is negative).
  private static List<WorldPiece> LcApply(ReconcilePlan plan, List<WorldPiece> world, int count = -1)
  {
    var result = new List<WorldPiece>(world);
    int done = 0;
    foreach (var item in plan.Items)
    {
      bool change = item.Action != ReconcileAction.Keep || item.Refresh;
      if (!change)
        continue;
      if (count >= 0 && done++ >= count)
        break;
      void Seed() => result.Add(new WorldPiece(new ZDOID(2000L, ++lcPieces), item.Record!.Source, item.Record.Id, item.Record.Zone, item.Record.Prefab, item.Record.Pivot, item.Record.Rotation, false, plan.Revision));
      switch (item.Action)
      {
        case ReconcileAction.Seed:
          Seed();
          break;
        case ReconcileAction.Keep:
          result.Remove(item.Piece!);
          result.Add(new WorldPiece(item.Piece!.Uid, item.Piece.Source, item.Piece.BakeId, item.Piece.Zone, item.Piece.Prefab, item.Piece.Position, item.Piece.Rotation, item.Piece.HoldsItems, plan.Revision));
          break;
        case ReconcileAction.Replace:
          result.Remove(item.Piece!);
          Seed();
          break;
        case ReconcileAction.Remove:
          result.Remove(item.Piece!);
          break;
        default:
          // An orphan loses its keys: it is no longer a piece of the layer.
          result.Remove(item.Piece!);
          if (item.Record != null)
            Seed();
          break;
      }
    }
    return result;
  }

  private static string LcInvariant(BakedLayer layer, List<WorldPiece> world)
  {
    var records = LcRecords(layer);
    var byKey = world.GroupBy(p => BakedFormat.LiveKey(p.Source, p.BakeId)).ToDictionary(g => g.Key, g => g.Count());
    foreach (var r in records)
    {
      byKey.TryGetValue(BakedFormat.LiveKey(r.Source, r.Id), out int n);
      if (n != 1)
        return $"record {r.Source}/{r.Id} has {n} pieces";
    }
    var keys = new HashSet<ulong>(records.Select(r => BakedFormat.LiveKey(r.Source, r.Id)));
    var extra = world.FirstOrDefault(p => !keys.Contains(BakedFormat.LiveKey(p.Source, p.BakeId)));
    return extra != null ? $"a piece {extra.Source}/{extra.BakeId} has no record" : "";
  }

  private static void LoadCrashTest()
  {
    Section("load: a crash at any moment is healed by the reconciliation at the next world load");
    var oldLayer = FxCompiler([FxWall(), FxDoor()], 0, 12);
    var file = FxCompiler([FxWall(), FxDoor(), FxGate()], 1, 12);
    var load = new LayerPort().BuildLoad(file, BakeOperations.LoadOperation(1, file.RecordsOfSource(0), oldLayer.RecordsOfSource(0), "Tester", 1_700_000_000L));
    var newLayer = load.Layer;

    // The world as the old layer left it, some chests holding items among the doors.
    var world0 = new List<WorldPiece>();
    var planOld = BakedReconcile.Plan(LcInput(oldLayer, world0));
    world0 = LcApply(planOld, world0);
    var holders = new HashSet<uint>(world0.Where((p, i) => i % 4 == 0).Select(p => p.BakeId));
    world0 = world0.Select(p => holders.Contains(p.BakeId) ? new WorldPiece(p.Uid, p.Source, p.BakeId, p.Zone, p.Prefab, p.Position, p.Rotation, true, p.Revision) : p).ToList();
    C(LcInvariant(oldLayer, world0) == "" && world0.Count == LcRecords(oldLayer).Count && holders.Count > 0, $"(the world: {world0.Count} live pieces for the old layer, {holders.Count} of them holding items)");

    // Pair 1: the new file never reached the disk, the world is as it was.
    var again = BakedReconcile.Plan(LcInput(oldLayer, world0));
    C(again.Changes == 0, "old file, world as it was: nothing to do");

    // Pairs 2..: the new file is on the disk, the world saved after k of the changes.
    var full = BakedReconcile.Plan(LcInput(newLayer, world0));
    int n = full.Items.Count(i => i.Action != ReconcileAction.Keep || i.Refresh);
    C(n > 20 && full.Seeds > 0 && full.Replaces + full.Removes + full.Orphans > 0, $"(the load changes {n} things: {full.Seeds} seeded, {full.Replaces} replaced, {full.Removes} removed, {full.Orphans} orphaned)");
    int checked_ = 0, bad = 0, notIdempotent = 0, destroyedHolder = 0;
    string first = "";
    for (int k = 0; k <= n; k++)
    {
      var saved = LcApply(full, world0, k);
      var healed = LcApply(BakedReconcile.Plan(LcInput(newLayer, saved)), saved);
      checked_++;
      string problem = LcInvariant(newLayer, healed);
      if (problem != "")
      {
        bad++;
        if (first == "")
          first = $"after {k}: {problem}";
      }
      if (BakedReconcile.Plan(LcInput(newLayer, healed)).Changes != 0)
        notIdempotent++;
      // A piece that held items is never destroyed: it is still in `saved` or `healed` unless it was an orphan (then it left the layer's pieces but still stands in the world).
      foreach (var p in world0.Where(p => p.HoldsItems))
      {
        var plan = BakedReconcile.Plan(LcInput(newLayer, saved));
        if (plan.Items.Any(i => i.Piece == p && i.Action is ReconcileAction.Remove or ReconcileAction.Replace))
          destroyedHolder++;
      }
    }
    C(bad == 0, $"every pair (new file, world after k = 0..{n} changes) heals to one piece for each record and no stray ({checked_} pairs, {bad} bad{(first == "" ? "" : ": " + first)})");
    C(notIdempotent == 0, "and the second pass over what it healed changes nothing");
    C(destroyedHolder == 0, "no pass plans to destroy a piece that holds items");

    // A load that is applied twice (the command ran, the server crashed before the answer, the admin ran it again): the second changes nothing.
    var done = LcApply(full, world0);
    C(BakedReconcile.Plan(LcInput(newLayer, done)).Changes == 0, "the layer applied a second time changes nothing");
  }
}
