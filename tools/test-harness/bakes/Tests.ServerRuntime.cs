// New for BetterWorlds (the server half of the runtime: BAKE-DESIGN K5, K6, K9, K10, K12 and the large worlds of 3.12).
//
// Tests that Better Continents 10 did not have, because the plugin changed there:
//   K5   BakedVegetation.EffectiveMask no longer holds its lock while it decodes a neighbouring zone;
//   K9   a seed that fails is counted (ReconcileResult.SeedFailed), said in the summary, and passed to the Done event;
//   K10  the Keep refresh and MakeOrphan take ownership of a piece (ZDO.SetOwner) before they write to it;
//   K6   the world-load handler reconciles nothing when the save did not load (ZNet.m_loadError);
//   K12  the startup self-check finds every member of the game that the runtime half reaches into;
// and the large worlds (zones to +-1,594, positions to +-102,000 m, where a float is accurate to 8 mm):
//   the planner's 5 cm, PlacementOf's pivot and ZoneKey.OfPoint against the game's ZoneSystem.GetZone.
// Nothing here is tested in game. Where a behaviour cannot run without the engine, the test reads the method's IL instead, and says so in its first line.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BetterWorlds.Bakes;
using UnityEngine;

namespace BakesHarness;

internal static partial class Tests
{
  private const BindingFlags RtServerAny = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

  // ------------------------------------------------------------------------------------------------ K5: the vegetation mask's lock

  public static void RtVegetationNoLockDuringDecodeTest()
  {
    Section("K5 vegetation mask: EffectiveMask holds no lock while it decodes a neighbouring zone (a call from another thread, made from inside the decode, finishes)");
    // A zone with in-game records (source 1, which a registry operation owns): the mask of this zone, and of the zone beside it, is composed from their footprints, so the
    // zone's records are decoded for it, and the radius of the record's prefab is asked of BakedVegetation.RadiusOf while that goes on.
    var zone = new ZoneKey(3, 3);
    var east = new ZoneKey(4, 3);
    var edit = LayerEdit.New("test (in-game records)");
    int wall = edit.PaletteIndexFor(Entry("stone_wall_2x1", BakedRole.Static, BakedCollision.Prefab));
    edit.AddOperation(SampleOperation(1, OperationKind.BakeArea, 1));
    edit.AddRecords(
    [
      ZoneRecord.CreateYaw(wall, zone.OriginX + 20.0, 30.0, zone.OriginZ + 20.0, 0.0, null, null, 1, 0),
      ZoneRecord.CreateYaw(wall, zone.OriginX + 63.0, 30.0, zone.OriginZ + 30.0, 0.0, null, null, 1, 0),
      ZoneRecord.CreateYaw(wall, zone.OriginX + 10.0, 30.0, zone.OriginZ + 10.0, 0.0),
    ], 3f);
    var layer = edit.Build().Layer;
    C(layer.TryGetZoneRow(zone, out var row) && row.Placements == 3 && layer.InfoOf(row.Index).SourceCounts.Length == 1 && layer.InfoOf(row.Index).SourceCounts[0].Value == 2,
      "(the layer has a zone with two in-game records and one of the compiler's, which the layer knows by its source counts)");

    var before = BakedVegetation.RadiusOf;
    using var store = RtKit.Store(layer);
    BakedVegetation.ForgetRadii();
    try
    {
      bool asked = false, farFinished = false, eastFinished = false, eastCovered = false, eastBeyond = true;
      var far = new ZoneKey(40, 40);
      BakedVegetation.RadiusOf = entry =>
      {
        // Only the first decode starts the other threads' calls (the second decode of the same zone, by the east call, comes through here too).
        if (!asked)
        {
          asked = true;
          // A zone nowhere near: its mask needs no decode, only the lock.
          farFinished = Task.Run(() => BakedVegetation.Covers(far.OriginX + 5.0, far.OriginZ + 5.0)).Wait(5000);
          // The zone beside the records': its mask decodes the same zone while this thread is still in the middle of decoding it (both decode it, the first to finish keeps its answer).
          eastFinished = Task.Run(() =>
          {
            eastCovered = BakedVegetation.Covers(east.OriginX + 1.0, zone.OriginZ + 30.0);
            eastBeyond = BakedVegetation.Covers(east.OriginX + 20.0, zone.OriginZ + 30.0);
          }).Wait(5000);
        }
        return 2f;
      };
      bool atFirst = BakedVegetation.Covers(zone.OriginX + 20.0, zone.OriginZ + 20.0);
      C(asked, "(the first mask made decoded the zone, and asked for the radius of its prefab)");
      C(farFinished, "a call for another zone, made on another thread from inside the decode, finished within 5 s: the lock was free");
      C(eastFinished, "so did a call for the zone beside it, which decodes the same zone itself");
      C(atFirst, "the mask the first call made covers the cells within 4 m and the prefab's reach of an in-game record");
      C(eastCovered && !eastBeyond, "and the answer of the call made from inside the decode is right too: the cells of the zone beside the one that the record's reach touches, and no more");
      C(!BakedVegetation.Covers(zone.OriginX + 10.5, zone.OriginZ + 10.5), "the compiler's record has no footprint");

      // The probe can tell: with the lock held on this thread, the same call waits, and finishes when the lock is let go.
      var gate = RtKit.Field(typeof(BakedVegetation), "gate").GetValue(null);
      var other = new ZoneKey(-40, 40);
      Task<bool> probe;
      bool waited;
      lock (gate!)
      {
        probe = Task.Run(() => BakedVegetation.Covers(other.OriginX + 5.0, other.OriginZ + 5.0));
        waited = !probe.Wait(300);
      }
      C(waited && probe.Wait(5000), "(control: with the lock held here the same call from another thread waits, and finishes when it is let go)");

      // The plugin also works a zone's mask out before the game places the zone's vegetation (Prepare, on the main thread), so that none of the zone's many candidate points
      // decodes a neighbouring zone while the game is placing: after Prepare, other threads' calls decode nothing.
      BakedVegetation.ForgetRadii();
      int radiusCalls = 0;
      BakedVegetation.RadiusOf = entry =>
      {
        Interlocked.Increment(ref radiusCalls);
        return 2f;
      };
      BakedVegetation.Prepare(zone.X, zone.Z);
      BakedVegetation.Prepare(east.X, east.Z);
      int afterPrepare = radiusCalls;
      var later = Task.Run(() => BakedVegetation.Covers(zone.OriginX + 20.0, zone.OriginZ + 20.0) && BakedVegetation.Covers(east.OriginX + 1.0, zone.OriginZ + 30.0)
        && !BakedVegetation.Covers(east.OriginX + 20.0, zone.OriginZ + 30.0));
      C(afterPrepare == 1 && later.Wait(5000) && later.Result && radiusCalls == afterPrepare, $"Prepare decoded the zone once ({afterPrepare}), and the calls made after it, from another thread, decode nothing and are right ({radiusCalls} decodes in all)");
      C(BakedVegetation.MayCover(zone.X, zone.Z) && BakedVegetation.MayCover(east.X, east.Z) && BakedVegetation.MayCover(2, 2) && !BakedVegetation.MayCover(6, 3) && !BakedVegetation.MayCover(40, 40),
        "MayCover (the cheap prefilter of the Director's seam) says yes for the zone of in-game records and the eight round it, and no for the others");
    }
    finally
    {
      BakedVegetation.RadiusOf = before;
      BakedVegetation.ForgetRadii();
    }
  }

  // ------------------------------------------------------------------------------------------------ K9: a seed that fails

  public static void RtReconcileSeedFailureTest()
  {
    Section("K9 reconciliation: a seed that fails is counted, said in the summary and given to the Done event");
    var seeder = BakedReconcile.Seeder;
    var objects = BakedReconcile.Objects;
    var results = new List<ReconcileResult>();
    Action<ReconcileResult> hear = results.Add;
    BakedReconcile.Done += hear;
    try
    {
      BakedReconcile.Objects = () => null;
      var failing = new HashSet<uint> { 2, 4, 6 };
      var tried = new List<uint>();
      BakedReconcile.Seeder = (context, record) =>
      {
        tried.Add(record.Id);
        return !failing.Contains(record.Id);
      };
      var at = new Vector3(100f, 30f, 100f);
      var records = Enumerable.Range(1, 8).Select(i => SrvRecord(0, (uint)i, ForgePrefab, at + new Vector3(i * 3f, 0f, 0f))).ToList();
      var plan = BakedReconcile.Plan(SrvInput(records, []));
      C(plan.Seeds == 8 && plan.Changes == 8, "(a plan of eight seeds)");
      var said = new List<string>();
      var lines = LogHandler.During(() => RtRun(BakedReconcile.Execute(plan, said.Add)));
      C(tried.SequenceEqual([1u, 2u, 3u, 4u, 5u, 6u, 7u, 8u]), $"every record was tried, in order, those after a failure too ({string.Join(",", tried)})");
      C(said.Count == 1 && said[0].Contains("could not be seeded"), "the summary line says some could not be seeded: " + string.Join(" | ", said));
      C(said.Count == 1 && said[0].Contains("5 seeded") && said[0].Contains("3 could not be seeded") && said[0].Contains("0 kept"), "with the numbers: 5 seeded, 3 that could not be: " + string.Join(" | ", said));
      C(results.Count == 1 && results[0].Seeded == 5 && results[0].SeedFailed == 3 && results[0].Errors == 0 && results[0].Kept == 0, $"Done was raised once, with Seeded 5 and SeedFailed 3 ({results.Count} times; {(results.Count > 0 ? $"Seeded {results[0].Seeded}, SeedFailed {results[0].SeedFailed}, Errors {results[0].Errors}" : "-")})");
      C(!lines.Any(l => l.StartsWith("[Error]")), "and a seed that is refused is not an error of the reconciliation (nothing was logged as one)");

      // Nothing fails: the line does not mention it, and SeedFailed is 0.
      results.Clear();
      said.Clear();
      failing.Clear();
      RtRun(BakedReconcile.Execute(BakedReconcile.Plan(SrvInput(records, [])), said.Add));
      C(said.Count == 1 && !said[0].Contains("could not be seeded") && said[0].Contains("8 seeded"), "when every seed is made the summary does not mention a failure: " + string.Join(" | ", said));
      C(results.Count == 1 && results[0].Seeded == 8 && results[0].SeedFailed == 0, "and SeedFailed is 0");

      // A replacement whose new piece cannot be seeded is a failed seed too (the old piece is not in this world's table, so nothing is retired).
      results.Clear();
      said.Clear();
      failing.Add(5);
      var stale = SrvPiece(0, 5, ForgePrefab, at + new Vector3(15f + 3f, 0f, 0f));
      var replacing = BakedReconcile.Plan(SrvInput(records.Where(r => r.Id == 5), [stale]));
      C(replacing.Replaces == 1, "(a plan to replace a moved piece)");
      RtRun(BakedReconcile.Execute(replacing, said.Add));
      C(results.Count == 1 && results[0].SeedFailed == 1 && results[0].Seeded == 0 && said[0].Contains("1 could not be seeded"), "a replacement whose seed fails is counted as a failed seed: " + string.Join(" | ", said));

      // A seeder that throws is an error of the reconciliation, not a failed seed; the rest still run; and a handler of Done that throws stops nobody.
      results.Clear();
      said.Clear();
      failing.Clear();
      BakedReconcile.Seeder = (context, record) => record.Id == 3 ? throw new InvalidOperationException("the game said no") : true;
      Action<ReconcileResult> thrower = _ => throw new InvalidOperationException("a handler that throws");
      BakedReconcile.Done -= hear;
      BakedReconcile.Done += thrower;
      BakedReconcile.Done += hear;
      List<string> thrown;
      try
      {
        thrown = LogHandler.During(() => RtRun(BakedReconcile.Execute(BakedReconcile.Plan(SrvInput(records.Take(5), [])), said.Add)));
      }
      finally
      {
        BakedReconcile.Done -= thrower;
      }
      C(results.Count == 1 && results[0].Seeded == 4 && results[0].SeedFailed == 0 && results[0].Errors == 1 && said[0].Contains("1 could not be done"), $"a seeder that throws is one error, the other four are seeded: {string.Join(" | ", said)}");
      C(thrown.Any(l => l.StartsWith("[Error]") && l.Contains("could not be reconciled")) && thrown.Any(l => l.StartsWith("[Error]") && l.Contains("handler of the reconciliation's Done event threw")),
        "the error is logged, and so is the handler of Done that threw (the handler after it still heard)");
    }
    finally
    {
      BakedReconcile.Done -= hear;
      BakedReconcile.Seeder = seeder;
      BakedReconcile.Objects = objects;
    }
  }

  // Runs a coroutine to its end, as the host would frame by frame.
  private static void RtRun(IEnumerator routine)
  {
    while (routine.MoveNext())
    {
    }
  }

  // ------------------------------------------------------------------------------------------------ K10: ownership before the write

  // Whether a method called writes to a ZDO (a value, a removal, the revision).
  private static bool RtWritesZdo(MethodBase target) =>
    target.DeclaringType == typeof(ZDO) && (target.Name is "Set" or "Update" or "IncreaseDataRevision" || target.Name.StartsWith("Remove", StringComparison.Ordinal));

  public static void RtReconcileTakeOverTest()
  {
    Section("K10 reconciliation: the Keep refresh and MakeOrphan take ownership of a piece before they write to it (behaviour on ZDOs made offline, and the order of the calls in the IL)");
    using var fake = new SrvKit.FakeZdos(session: 777L);
    var objects = BakedReconcile.Objects;
    var send = BakedZoneObjects.SendDestroyQueue;
    var results = new List<ReconcileResult>();
    Action<ReconcileResult> hear = results.Add;
    BakedReconcile.Done += hear;
    try
    {
      BakedReconcile.Objects = () => fake.Man;
      int sent = 0;
      BakedZoneObjects.SendDestroyQueue = () => sent++;
      RtKit.Set(fake.Man, "m_destroySendList", new List<ZDOID>());
      const long remote = 999L;
      ZDO Make(string prefab, int id, long owner, float x, bool holds = false)
      {
        var zdo = fake.New(prefab, x, 5f, register: true);
        zdo.Set(BakedKeys.Id, id);
        zdo.Set(BakedKeys.Src, 0);
        zdo.Set(BakedKeys.Rev, 1);
        zdo.Set(BakedKeys.Protect, 1);
        if (holds)
          zdo.Set(ZDOVars.s_item, "sword".GetStableHashCode());
        zdo.SetOwnerInternal(owner);
        return zdo;
      }
      WorldPiece PieceOf(ZDO zdo, int id, bool holds = false) => new(zdo.m_uid, 0, (uint)id, ZoneKey.OfPoint(zdo.GetPosition()), zdo.GetPrefab(), zdo.GetPosition(), Quaternion.identity, holds, 1);

      var keepRemote = Make("forge", 11, remote, 11f);
      var keepMine = Make("forge", 12, fake.Session, 12f);
      var orphanRemote = Make("forge", 13, remote, 13f);
      var chestRemote = Make("piece_chest", 14, remote, 14f, holds: true);
      var goneRemote = Make("forge", 15, remote, 15f);
      C(!keepRemote.IsOwner() && keepRemote.GetOwner() == remote && keepMine.IsOwner() && keepMine.GetOwner() == fake.Session, "(a piece a remote player's client owns is not ours; one this machine owns is)");
      ushort revisionRemote = keepRemote.OwnerRevision, revisionMine = keepMine.OwnerRevision;

      var plan = new ReconcilePlan(new ReconcileInput { Revision = 5 });
      plan.Items.Add(new PlanItem(ReconcileAction.Keep, null, PieceOf(keepRemote, 11)) { Refresh = true });
      plan.Items.Add(new PlanItem(ReconcileAction.Keep, null, PieceOf(keepMine, 12)) { Refresh = true });
      plan.Items.Add(new PlanItem(ReconcileAction.Orphan, null, PieceOf(orphanRemote, 13)));
      plan.Items.Add(new PlanItem(ReconcileAction.Remove, null, PieceOf(chestRemote, 14)));
      plan.Items.Add(new PlanItem(ReconcileAction.Remove, null, PieceOf(goneRemote, 15)));
      var said = new List<string>();
      var lines = LogHandler.During(() => RtRun(BakedReconcile.Execute(plan, said.Add)));

      C(keepRemote.IsOwner() && keepRemote.GetOwner() == fake.Session && keepRemote.GetInt(BakedKeys.Rev, -1) == 5, "a kept piece of a remote owner is taken over, and then takes the new revision");
      C(keepRemote.OwnerRevision == revisionRemote + 1, "the takeover bumped its owner revision, so that the old owner learns it is not the owner any more");
      C(keepMine.IsOwner() && keepMine.GetInt(BakedKeys.Rev, -1) == 5 && keepMine.OwnerRevision == revisionMine, "a piece this machine owns takes the new revision and its owner revision is left as it was");
      C(orphanRemote.GetOwner() == fake.Session && orphanRemote.IsOwner() && orphanRemote.OwnerRevision == revisionRemote + 1, "a piece made an orphan is taken over first");
      C(!orphanRemote.GetInt(BakedKeys.Id, out _) && !orphanRemote.GetInt(BakedKeys.Src, out _) && !orphanRemote.GetInt(BakedKeys.Rev, out _) && !orphanRemote.GetInt(BakedKeys.Protect, out _)
        && orphanRemote.GetString(BakedKeys.Orphan, "") == "0/13", "and has lost its bake keys and carries the orphan key: " + orphanRemote.GetString(BakedKeys.Orphan, "(none)"));
      C(chestRemote.GetOwner() == fake.Session && chestRemote.GetString(BakedKeys.Orphan, "") == "0/14" && !chestRemote.GetInt(BakedKeys.Id, out _), "a piece that was to be removed and holds items now is taken over and kept as an orphan (Retire)");
      C(goneRemote.GetOwner() == fake.Session && RtKit.Get<List<ZDOID>>(fake.Man, "m_destroySendList").Contains(goneRemote.m_uid) && sent == 1, "a piece that is removed is taken over, put on the destroy queue, and the queue is sent once");
      C(results.Count == 1 && results[0].Refreshed == 2 && results[0].Orphaned == 2 && results[0].Removed == 1 && results[0].Errors == 0, $"Done: 2 refreshed, 2 orphaned, 1 removed, no errors ({(results.Count > 0 ? $"{results[0].Refreshed} / {results[0].Orphaned} / {results[0].Removed} / {results[0].Errors}" : "-")})");
      C(!lines.Any(l => l.StartsWith("[Error]")), "nothing was logged as an error: " + string.Join(" | ", lines));
    }
    finally
    {
      BakedReconcile.Done -= hear;
      BakedReconcile.Objects = objects;
      BakedZoneObjects.SendDestroyQueue = send;
    }

    // The order, in the IL: the call to TakeOver comes before the first write to the ZDO, in MakeOrphan(ZDO, int, uint) and in the Keep case of Apply. (The behaviour above shows that the
    // takeover happens; the IL shows that it happens before the write, which a ZDO made offline cannot show: nothing there refuses a write by a machine that does not own the piece.)
    var reconcile = typeof(BakedReconcile);
    var takeOver = reconcile.GetMethod("TakeOver", RtServerAny)!;
    foreach (var (name, method) in new (string, MethodBase)[]
    {
      ("MakeOrphan(ZDO, int, uint)", reconcile.GetMethod("MakeOrphan", RtServerAny, null, [typeof(ZDO), typeof(int), typeof(uint)], null)!),
      ("Apply (the Keep case)", reconcile.GetMethod("Apply", RtServerAny)!),
    })
    {
      var calls = SrvKit.Calls(method);
      var firstTakeOver = calls.FirstOrDefault(c => c.Target.DeclaringType == reconcile && c.Target.Name == "TakeOver");
      var firstWrite = calls.FirstOrDefault(c => RtWritesZdo(c.Target));
      C(firstTakeOver.Target != null && firstWrite.Target != null && firstTakeOver.Offset < firstWrite.Offset,
        $"{name}: TakeOver (IL offset {(firstTakeOver.Target != null ? firstTakeOver.Offset : -1)}) is called before the first write to the ZDO (ZDO.{firstWrite.Target?.Name}, offset {(firstWrite.Target != null ? firstWrite.Offset : -1)})");
    }
    var takeOverCalls = SrvKit.Calls(takeOver);
    C(takeOverCalls.Any(c => c.Target.DeclaringType == typeof(ZDO) && c.Target.Name == "IsOwner") && takeOverCalls.Any(c => c.Target.DeclaringType == typeof(ZDO) && c.Target.Name == "SetOwner")
      && takeOverCalls.Any(c => c.Target.DeclaringType == typeof(ZDOMan) && c.Target.Name == "GetSessionID"), "TakeOver asks IsOwner and, if not, SetOwner(ZDOMan.GetSessionID())");
  }

  // ------------------------------------------------------------------------------------------------ K6: the world-load handler

  public static void RtReconcileWorldLoadTest()
  {
    Section("K6 reconciliation at world load: a save that did not load starts no reconciliation and says so; a loaded one on the machine that runs the world starts one");
    var atWorldLoad = (Action<ZNet>)Delegate.CreateDelegate(typeof(Action<ZNet>), typeof(BakedReconcile).GetMethod("AtWorldLoad", RtServerAny)!);
    var net = SrvKit.Alive<ZNet>();
    bool errorBefore = ZNet.m_loadError;
    bool serverBefore = (bool)RtKit.Field(typeof(ZNet), "m_isServer").GetValue(null);
    var (runner, check, objects, generated) = (BakedRuntimeHost.Runner, BakedReconcile.AfterWorldLoadCheck, BakedReconcile.Objects, BakedReconcile.IsGenerated);
    var layer = RtKit.GroundLayer(4, ZoneRange.Format);
    using var store = RtKit.Store(layer);
    var results = new List<ReconcileResult>();
    Action<ReconcileResult> hear = results.Add;
    BakedReconcile.Done += hear;
    BakedInert.ResetForTests();
    try
    {
      var started = new List<IEnumerator>();
      int checks = 0;
      BakedRuntimeHost.Runner = routine =>
      {
        started.Add(routine);
        return null;
      };
      BakedReconcile.AfterWorldLoadCheck = () => checks++;
      BakedReconcile.Objects = () => null;
      BakedReconcile.IsGenerated = _ => false;
      RtKit.SetStatic(typeof(ZNet), "m_isServer", true);
      C(net.IsServer() && !BakedInert.IsInert && BakedLayerStore.Current == layer, $"(the preconditions: a ZNet that is a server ({net.IsServer()}), a plugin that is not switched off ({BakedInert.Reason ?? "not"}), a layer current)");

      // The save could not be read: nothing is reconciled, the check of what a crash left is not run either, and the log says why.
      ZNet.m_loadError = true;
      var lines = LogHandler.During(() => atWorldLoad(net));
      C(started.Count == 0 && checks == 0, $"m_loadError set, a layer current, a server: no reconciliation is started ({started.Count}) and the check does not run ({checks})");
      C(lines.Any(l => l.StartsWith("[Warning]") && l.Contains("did not load") && l.Contains("not reconciled")), "and a warning says the world did not load: " + string.Join(" | ", lines));

      // The save loaded: one reconciliation, started on the host, after the check.
      ZNet.m_loadError = false;
      lines = LogHandler.During(() => atWorldLoad(net));
      C(started.Count == 1 && checks == 1 && started[0] != null, $"m_loadError clear: the check ran once ({checks}) and one reconciliation was started ({started.Count})");
      C(!lines.Any(l => l.StartsWith("[Warning]") || l.StartsWith("[Error]")), "with nothing to warn of: " + string.Join(" | ", lines));
      // That routine reconciles the layer against a world with no generated zone and no object: nothing to do, and it says so (quiet) and raises Done once.
      lines = LogHandler.During(() => { if (started.Count > 0) RtRun(started[0]); });
      C(lines.Any(l => l.StartsWith("[Info]") && l.Contains("stand as the layer says")) && results.Count == 1 && results[0].Kept == 0 && results[0].Seeded == 0, "the started routine runs to its end, says all stand as the layer says, and raises Done: " + string.Join(" | ", lines));

      // Not the machine that runs the world, no layer, no net, or a plugin switched off: nothing starts.
      started.Clear();
      checks = 0;
      RtKit.SetStatic(typeof(ZNet), "m_isServer", false);
      atWorldLoad(net);
      C(started.Count == 0 && checks == 0, "a client starts nothing and runs no check");
      RtKit.SetStatic(typeof(ZNet), "m_isServer", true);
      atWorldLoad(null);
      C(started.Count == 0 && checks == 0, "no ZNet: nothing");
      BakedLayerStore.Set(null, null);
      atWorldLoad(net);
      C(started.Count == 0 && checks == 1, $"no layer: the check of what a crash left runs ({checks}), and nothing is reconciled ({started.Count})");
      BakedLayerStore.Set(layer, null);
      started.Clear();
      checks = 0;
      BakedInert.Set("a member for the test");
      try
      {
        LogHandler.During(() => atWorldLoad(net));
        C(started.Count == 0 && checks == 0, "a plugin that switched itself off starts nothing and runs no check");
      }
      finally
      {
        BakedInert.ResetForTests();
      }
    }
    finally
    {
      BakedReconcile.Done -= hear;
      ZNet.m_loadError = errorBefore;
      RtKit.SetStatic(typeof(ZNet), "m_isServer", serverBefore);
      (BakedRuntimeHost.Runner, BakedReconcile.AfterWorldLoadCheck, BakedReconcile.Objects, BakedReconcile.IsGenerated) = (runner, check, objects, generated);
    }
  }

  // ------------------------------------------------------------------------------------------------ K12: the startup self-check

  public static void RtSelfCheckTest()
  {
    Section("K12 startup self-check: on the game's 1.0.17 assemblies this harness loads, every member the runtime half reaches into is present");
    var result = BakedSelfCheck.Run();
    C(result.ServerOk, $"ServerOk: no member the server half needs is missing ({(result.Server.Count == 0 ? "none" : string.Join(", ", result.Server))})");
    C(result.ClientOk, $"ClientOk: no member the client half needs is missing ({(result.Client.Count == 0 ? "none" : string.Join(", ", result.Client))})");
    C(result.Checked > 60, $"it looked up more than 60 members ({result.Checked})");
    // A member named as soft must really be absent: it is looked up here by another route (the type of the game's assembly and a search of its members by name).
    var game = typeof(ZNet).Assembly;
    foreach (var entry in result.Soft)
    {
      int dot = entry.IndexOf('.');
      string typeName = entry[..dot], rest = entry[(dot + 1)..];
      string member = rest[..rest.IndexOfAny(['(', ' '])];
      var type = game.GetType(typeName);
      bool absent = type != null && type.GetMember(member, MemberTypes.All, RtServerAny).Length == 0;
      C(absent, $"a member named as missing for a nicety really is: {entry}");
    }
    C(result.Soft.Count == 0, $"nothing is soft-missing on this build ({(result.Soft.Count == 0 ? "none" : string.Join(", ", result.Soft))})");
    C(BakedSelfCheck.Describe(result).StartsWith($"all {result.Checked} members"), "and the line for the log says all of them are present: " + BakedSelfCheck.Describe(result));
    C(ReferenceEquals(BakedSelfCheck.Cached(), BakedSelfCheck.Cached()), "(the check made for the session is made once)");

    // The parts report what is missing through their callback, and nothing now.
    var missing = new List<string>();
    var lines = LogHandler.During(() => new BakedServerPart().SelfCheck(missing.Add));
    C(missing.Count == 0 && !lines.Any(l => l.StartsWith("[Warning]") || l.StartsWith("[Error]")), "BakedServerPart.SelfCheck reports nothing to its callback and warns of nothing");
    // BakedClientPart.SelfCheck begins with Headless(), which asks BakedClientPart.DeviceType (SystemInfo.graphicsDeviceType: the engine): the seam stands in a screen. Where
    // even that cannot run offline the test reads the method instead.
    var clientMissing = new List<string>();
    var headlessMissing = new List<string>();
    string engine = null;
    var deviceBefore = BakedClientPart.DeviceType;
    try
    {
      BakedClientPart.DeviceType = () => UnityEngine.Rendering.GraphicsDeviceType.Direct3D11;
      new BakedClientPart().SelfCheck(clientMissing.Add);
      BakedClientPart.DeviceType = () => UnityEngine.Rendering.GraphicsDeviceType.Null;
      new BakedClientPart().SelfCheck(headlessMissing.Add);
    }
    catch (Exception e)
    {
      engine = e.GetType().Name + ": " + e.Message;
    }
    finally
    {
      BakedClientPart.DeviceType = deviceBefore;
    }
    if (engine == null)
    {
      C(clientMissing.Count == 0, "BakedClientPart.SelfCheck reports nothing to its callback (on a machine with a screen)");
      C(headlessMissing.Count == 0, "and nothing on a machine with no graphics device, which does not look at the client members at all");
    }
    else
    {
      System.Console.WriteLine($"   BakedClientPart.SelfCheck cannot run offline (Headless() reads SystemInfo.graphicsDeviceType: {engine}); its IL is read instead");
      var calls = SrvKit.Calls(typeof(BakedClientPart).GetMethod("SelfCheck")!);
      C(calls.Any(c => c.Target.DeclaringType == typeof(BakedSelfCheck) && c.Target.Name == "Cached") && calls.Any(c => c.Target.DeclaringType == typeof(BakedClientPart) && c.Target.Name == "Headless"),
        "BakedClientPart.SelfCheck returns on a headless machine and otherwise reports the cached check's client members (IL; Headless() is not a seam)");
      var serverCalls = SrvKit.Calls(typeof(BakedServerPart).GetMethod("SelfCheck")!);
      C(serverCalls.Any(c => c.Target.DeclaringType == typeof(BakedSelfCheck) && c.Target.Name == "Cached"), "(and BakedServerPart.SelfCheck reads the same cached check)");
    }
  }

  // ------------------------------------------------------------------------------------------------ large worlds

  // The float position nearest to `pivot` + `cm` centimetres along x on the right side of it: at most that far (atMost) or at least that far. A float is accurate to 8 mm from 65,536 m to
  // 131,072 m and to 4 mm from 32,768 m: adding 4.9 cm to a position at 65,475 m gives 5.08 cm, so the offset is stepped to the float that does not pass what is asked.
  private static Vector3 RtOffsetAlongX(Vector3 pivot, float cm, bool atMost)
  {
    float want = cm / 100f;
    float x = pivot.x + want;
    if (atMost)
      while (x - pivot.x > want)
        x = MathF.BitDecrement(x);
    else
      while (x - pivot.x < want)
        x = MathF.BitIncrement(x);
    return new Vector3(x, pivot.y, pivot.z);
  }

  public static void RtLargeWorldPlanTest()
  {
    Section("large worlds: the planner keeps a piece within 5 cm of its record and replaces one beyond, where a float is accurate to 8 mm (and 4 mm)");
    foreach (var (zx, zz) in new[] { (1500, -1500), (-1594, 1594), (1023, 1023) })
    {
      var zone = new ZoneKey(zx, zz);
      var pivot = new Vector3((float)(zx * 64.0 + 3.25), 30f, (float)(zz * 64.0 - 7.5));
      var record = SrvRecord(0, 1, ForgePrefab, pivot, 90f);
      C(record.Zone == zone, $"(zone {zone}: the record's pivot {pivot.x:F2}, {pivot.z:F2} is in it)");
      bool Generated(ZoneKey z) => z == zone;
      var near = RtOffsetAlongX(pivot, 4.9f, atMost: true);
      var far = RtOffsetAlongX(pivot, 5.5f, atMost: false);
      float nearCm = Vector3.Distance(near, pivot) * 100f, farCm = Vector3.Distance(far, pivot) * 100f;
      C(nearCm > 3.5f && nearCm <= 4.9f && farCm >= 5.5f && farCm < 7f, $"(zone {zone}: the floats nearest 4.9 and 5.5 cm off are {nearCm:F2} and {farCm:F2} cm off)");

      var plan = BakedReconcile.Plan(SrvInput([record], [SrvPiece(0, 1, ForgePrefab, near, 90.9f, revision: 2)], Generated));
      C(plan.Keeps == 1 && plan.Changes == 0, $"zone {zone}: a piece {nearCm:F2} cm and 0.9 degrees off is kept as it is");
      var exact = BakedReconcile.Plan(SrvInput([record], [SrvPiece(0, 1, ForgePrefab, pivot, 90f, revision: 2)], Generated));
      C(exact.Keeps == 1 && exact.Changes == 0, $"zone {zone}: a piece at the pivot is kept");
      var piece = SrvPiece(0, 1, ForgePrefab, far, 90f, revision: 2);
      plan = BakedReconcile.Plan(SrvInput([record], [piece], Generated));
      C(plan.Replaces == 1 && plan.Items.Count == 1 && plan.Items[0].Piece == piece && plan.Items[0].Record == record, $"zone {zone}: a piece {farCm:F2} cm off is replaced: removed, and the record seeded");
      plan = BakedReconcile.Plan(SrvInput([record], [], Generated));
      C(plan.Seeds == 1 && plan.Items.Count == 1, $"zone {zone}: a record with no piece is seeded");
      plan = BakedReconcile.Plan(SrvInput([], [SrvPiece(0, 9, ForgePrefab, near, revision: 2)], Generated));
      C(plan.Removes == 1 && plan.Items.Count == 1, $"zone {zone}: a piece whose record is gone is removed");
      // A piece a whole zone away stands in the zone of its float position: it is replaced when the record's zone is generated, and removed (nothing seeded) when only its own zone is.
      var aside = SrvPiece(0, 1, ForgePrefab, new Vector3(pivot.x + 64f, pivot.y, pivot.z), 90f, revision: 2);
      var asideZone = ZoneKey.OfPoint(aside.Position);
      C(asideZone != zone && aside.Zone == asideZone, $"(zone {zone}: the piece 64 m east is in zone {asideZone})");
      plan = BakedReconcile.Plan(SrvInput([record], [aside], Generated));
      C(plan.Replaces == 1 && plan.Items.Count == 1, $"zone {zone}: a piece a whole zone away is replaced when the record's zone is generated");
      plan = BakedReconcile.Plan(SrvInput([record], [aside], z => z == asideZone));
      C(plan.Removes == 1 && plan.Seeds == 0 && plan.Replaces == 0 && plan.Items.Count == 1, $"zone {zone}: and removed, with nothing seeded, when only the zone it stands in is generated");
    }
  }

  public static void RtLargeWorldPlacementTest()
  {
    Section("large worlds: a record's piece stands at its point less its anchor, turned and scaled, to within 1 cm of the double computation, at 99,968 m and beyond");
    var rotation = new Quaternion(0.1f, 0.6f, -0.2f, 0.7f);
    float length = Mathf.Sqrt(rotation.x * rotation.x + rotation.y * rotation.y + rotation.z * rotation.z + rotation.w * rotation.w);
    rotation = new Quaternion(rotation.x / length, rotation.y / length, rotation.z / length, rotation.w / length);
    var scale = new Vector3(2f, 3f, 2f);
    var entry = new PaletteEntry([new Candidate("forge", 1500, 250, -2750)], BakedRole.Live, BakedCollision.Prefab, 0, PaletteFlags.None, null, "", 1000, 1000, 1000, "", null);
    var candidate = entry.Candidates[0];
    var anchor = candidate.Anchor;
    C(Math.Abs(anchor.x - 1.5f) < 1e-6f && Math.Abs(anchor.y - 0.25f) < 1e-6f && Math.Abs(anchor.z + 2.75f) < 1e-6f, "(the candidate's anchor is 1.5, 0.25, -2.75 m)");

    // pivot = point - rotation * (scale * anchor), worked out in double precision from the record's own numbers
    static (double X, double Y, double Z) DoublePivot(ZoneRecord rec, Quaternion rot, Vector3 sc, Vector3 anc)
    {
      double vx = sc.x * (double)anc.x, vy = sc.y * (double)anc.y, vz = sc.z * (double)anc.z;
      double qx = rot.x, qy = rot.y, qz = rot.z, qw = rot.w;
      // v' = v + 2w (q x v) + 2 q x (q x v)
      double tx = 2 * (qy * vz - qz * vy), ty = 2 * (qz * vx - qx * vz), tz = 2 * (qx * vy - qy * vx);
      double rx = vx + qw * tx + (qy * tz - qz * ty), ry = vy + qw * ty + (qz * tx - qx * tz), rz = vz + qw * tz + (qx * ty - qy * tx);
      return (rec.WorldX - rx, rec.WorldY - ry, rec.WorldZ - rz);
    }
    double worst = 0;
    int wrong = 0, placed = 0;
    foreach (var (x, z) in new[] { (99968.0, -99968.0), (-99968.0, 99968.0), (99999.5, 99999.75), (-102012.75, 102012.5), (65475.25, -65475.25), (99968.0, 0.0), (0.0, 99968.0) })
      foreach (bool syncs in new[] { true, false })
      {
        var record = ZoneRecord.Create(0, x, 33.5, z, rotation, scale, id: 41u);
        var resolved = new BakedServer.Resolved(null, candidate, syncsScale: syncs);
        var place = BakedServer.PlacementOf(resolved, entry, record);
        var used = syncs ? scale : Vector3.one;
        var (ex, ey, ez) = DoublePivot(record, record.Rotation, used, anchor);
        double off = Math.Max(Math.Abs(place.Pivot.x - ex), Math.Max(Math.Abs(place.Pivot.y - ey), Math.Abs(place.Pivot.z - ez)));
        worst = Math.Max(worst, off);
        placed++;
        if (off > 0.01 || place.Scaled != syncs || place.Scale != used || Quaternion.Angle(place.Rotation, rotation) > 0.01f || Math.Abs(record.WorldX - x) > 1e-9 || Math.Abs(record.WorldZ - z) > 1e-9)
          wrong++;
      }
    C(placed == 14 && wrong == 0, $"the pivot of {placed} placements (a scale taken and not taken, seven far places) is within 1 cm of the double computation (worst {worst * 1000:F2} mm; {wrong} wrong)");
    // the same arithmetic, called as the planner calls it
    var point = new Vector3(99968f, 33.5f, -99968f);
    var pivot = BakedServer.Pivot(point, rotation, scale, anchor);
    C((pivot - (point - rotation * Vector3.Scale(scale, anchor))).magnitude < 1e-6f, "BakedServer.Pivot is point - rotation * scale * anchor");
  }

  public static void RtLargeWorldZoneOfTest()
  {
    Section("large worlds: ZoneKey.OfPoint is the game's ZoneSystem.GetZone for every float place across +-102,000 m, except in the band the game's own float rounding moves");
    // The game's positions are floats, so the places are floats (a double that is not a float is rounded to one before the game sees it, and may then be in the next zone).
    // The game's ZoneSystem.GetZone is Utils.FloorToInt((float)(((double)x + 32.0) / 64.0)), and Utils.FloorToInt(f) is (int)(f + 64000f) - 64000: the sum is rounded to a float
    // (2^-8 of a zone, 6 cm, from 32,768 to 65,536; 2^-7, 12 cm, beyond), so a point up to half of that BELOW a zone's upper border is put in the zone above. ZoneKey.OfPoint
    // is exact. They agree everywhere else, and where they differ the game is exactly one zone up on that axis, never down and never farther. (Measured here by the first run:
    // 86 of 20,000 random places in the band; the sector lists are filed by yet another float function, ZoneSystem.GetSectorIndex.)
    long compared = 0, inBand = 0, wrong = 0;
    string first = null;
    void Same(float x, float z, bool belowBorder = false)
    {
      var mine = ZoneKey.OfPoint((double)x, (double)z);
      var game = ZoneKey.Of(ZoneSystem.GetZone(new Vector3(x, 0f, z)));
      compared++;
      // metres below the upper border of the zone OfPoint says, on each axis
      double belowX = mine.X * 64.0 + 32.0 - x, belowZ = mine.Z * 64.0 + 32.0 - z;
      int dx = game.X - mine.X, dz = game.Z - mine.Z;
      bool bandX = belowX < 0.26, bandZ = belowZ < 0.26;
      bool ok = (dx == 0 || (dx == 1 && bandX)) && (dz == 0 || (dz == 1 && bandZ));
      if (dx != 0 || dz != 0)
        inBand++;
      if (!ok)
      {
        wrong++;
        first ??= $"({x:R}, {z:R}): {mine} against the game's {game}";
      }
    }
    var random = new System.Random(20261018);
    for (int n = 0; n < 20000; n++)
      Same((float)((random.NextDouble() * 2.0 - 1.0) * 102000.0), (float)((random.NextDouble() * 2.0 - 1.0) * 102000.0));
    C(compared == 20000 && wrong == 0, $"20,000 random float places across +-102,000 m: the game's zone is OfPoint's, or one up on an axis within 26 cm below a border ({wrong} outside that; first: {first})");
    System.Console.WriteLine($"   zone-of: {inBand:N0} of {compared:N0} random places are in the zone above the exact one in the game's own arithmetic (the band below a border)");

    // A zone ends 32 m past its centre: the border between zones k - 1 and k is at 64 k - 32 m, exactly a float. At and above it the two always agree.
    compared = inBand = wrong = 0;
    first = null;
    long above = 0, aboveWrong = 0;
    int borders = 0;
    for (int k = -1600; k <= 1600; k++)
    {
      float border = (float)(k * 64.0 - 32.0);
      borders++;
      foreach (float v in new[] { border, MathF.BitIncrement(border) })
      {
        long before = inBand + wrong;
        Same(v, 0f);
        Same(0f, v);
        Same(v, v);
        Same(v, 99968f);
        Same(-99968f, v);
        above += 5;
        if (inBand + wrong != before)
          aboveWrong++;
      }
      foreach (float v in new[] { MathF.BitDecrement(border) })
      {
        Same(v, 0f);
        Same(0f, v);
        Same(v, v);
        Same(v, 99968f);
        Same(-99968f, v);
      }
    }
    C(borders == 3201 && compared == 3201L * 3 * 5 && above == 3201L * 2 * 5 && aboveWrong == 0 && wrong == 0,
      $"the floats at and just above each of {borders:N0} zone borders are in the same zone for the game and for OfPoint, and the float just below is the same or one up ({compared:N0} places; {inBand:N0} one up; {wrong} wrong; first: {first})");
    // The borders at 99,968 m: the zone whose centre it is spans 99,936 to 100,000 m.
    compared = inBand = wrong = 0;
    first = null;
    foreach (float border in new[] { 99936f, 100000f, -99936f, -100000f })
      foreach (float v in new[] { MathF.BitDecrement(border), border, MathF.BitIncrement(border) })
      {
        Same(v, 99968f);
        Same(99968f, v);
      }
    var centre = ZoneKey.OfPoint(99968.0, 99968.0);
    C(wrong == 0 && centre == new ZoneKey(1562, 1562) && ZoneKey.OfPoint(99935.9921875, 99999.9921875) == new ZoneKey(1561, 1562) && ZoneKey.OfPoint(99936.0, 100000.0) == new ZoneKey(1562, 1563),
      $"at 99,968 m: the zone of 99,968 is 1562 (spanning 99,936 to 100,000), OfPoint puts the float just below 99,936 in 1561, and the game agrees or is one up ({wrong} outside that; first: {first})");
  }

  // ------------------------------------------------------------------------------------------------ a consumable is the game's

  public static void RtReconcileConsumablesTest()
  {
    Section("reconciliation: a consumable is never the planner's business (build spec 0.2): not seeded, and a piece of its prefab is neither kept, replaced, removed nor orphaned");
    int berry = "Pickable_Raspberry".GetStableHashCode();
    var at = new Vector3(100f, 30f, 100f);
    ReconcileInput Of(IEnumerable<LiveRecord> records, IEnumerable<WorldPiece> pieces)
    {
      var input = SrvInput(records, pieces);
      input.IsConsumable = hash => hash == berry;
      return input;
    }
    var plan = BakedReconcile.Plan(Of([SrvRecord(0, 1, berry, at), SrvRecord(0, 2, ForgePrefab, at + Vector3.right * 5f)], []));
    C(plan.Seeds == 1 && plan.Items[0].Record!.Id == 2, "a record of a consumable kind is not seeded; one of another kind is");
    plan = BakedReconcile.Plan(Of([], [SrvPiece(0, 5, berry, at), SrvPiece(0, 6, berry, at, items: true)]));
    C(plan.Items.Count == 0, "a piece of a consumable prefab that carries bake keys, and has no record, is neither removed nor orphaned");
    plan = BakedReconcile.Plan(Of([SrvRecord(0, 7, berry, at + Vector3.right * 9f)], [SrvPiece(0, 7, berry, at, revision: 1)]));
    C(plan.Items.Count == 0, "and one whose record moved is neither replaced nor kept (the revision is not refreshed either)");
    plan = BakedReconcile.Plan(Of([SrvRecord(0, 8, ForgePrefab, at)], [SrvPiece(0, 8, ForgePrefab, at, revision: 2), SrvPiece(0, 9, berry, at, revision: 2)]));
    C(plan.Keeps == 1 && plan.Changes == 0 && plan.Items.Count == 1, "next to a piece that is kept as usual");
    plan = BakedReconcile.Plan(SrvInput([SrvRecord(0, 7, berry, at)], []));
    C(plan.Seeds == 1, "(control: with no consumables the same record is seeded)");
  }

  // ------------------------------------------------------------------------------------------------ ground: the rebuild of the terrain

  public static void RtGroundRebuildTest()
  {
    Section("ground: a changed ground is rebuilt through the Director's TerrainRebuild when this Director has one, by the plugin's own poke when not, and the grass is cut a frame later");
    var layer = RtKit.Valtima(nameof(RtGroundRebuildTest));
    if (layer == null)
      return;
    var some = layer.Zones.Where(r => r.HasGround).Select(r => r.Key).Take(3).ToArray();
    var was = (BakedGround.LoadedTerrain, BakedGround.PokeTerrain, BakedGround.PokeDistant, BakedGround.ClearBuilds, BakedGround.ResetGrass, BakedGround.DeleteMinimapCache, BakedGround.RunsWorld,
      BakedGround.DirectorRebuild, BakedRuntimeHost.Runner);
    try
    {
      var pokes = 0;
      int distant = 0, builds = 0, minimap = 0;
      var grass = new List<(Vector3 Centre, float Radius)>();
      var routines = new List<IEnumerator>();
      var loaded = new List<(ZoneKey, Heightmap)> { (some[0], null), (some[1], null) };
      BakedGround.LoadedTerrain = () => loaded;
      BakedGround.PokeTerrain = hm => pokes++;
      BakedGround.PokeDistant = () => distant++;
      BakedGround.ClearBuilds = () => builds++;
      BakedGround.ResetGrass = (centre, radius) => grass.Add((centre, radius));
      BakedGround.DeleteMinimapCache = () => minimap++;
      BakedGround.RunsWorld = () => true;
      BakedRuntimeHost.Runner = routine =>
      {
        routines.Add(routine);
        return null;
      };

      // 1. The Director's rebuild is there: it is asked for the zones, once, and the plugin pokes nothing.
      var asked = new List<(HashSet<(int, int)> Zones, string Why)>();
      BakedGround.DirectorRebuild = (zones, why) =>
      {
        asked.Add((zones.ToHashSet(), why));
        return zones.Count;
      };
      BakedGround.OnLayerChanged(null, layer, some);
      C(asked.Count == 1 && asked[0].Zones.SetEquals(some.Select(z => (z.X, z.Z))) && asked[0].Why.Contains("baked layer"), $"the Director is asked once to rebuild the 3 zones that changed, and why ({asked.Count}; {(asked.Count > 0 ? asked[0].Zones.Count + " zones, \"" + asked[0].Why + "\"" : "-")})");
      C(pokes == 0 && distant == 0 && builds == 0 && minimap == 1, $"the plugin pokes no terrain and clears no builds itself ({pokes}, {distant}, {builds}); the machine that runs the world deletes its minimap cache ({minimap})");
      C(routines.Count == 1 && grass.Count == 0, "one routine is handed to the host, and the grass is not cut yet");
      C(routines[0].MoveNext() && grass.Count == 0, "it waits a frame");
      C(!routines[0].MoveNext() && builds == 0 && grass.Count == 3 && grass.All(g => g.Radius == 46f) && some.All(z => grass.Any(g => g.Centre == z.Centre)),
        $"and then cuts the grass again in each of the three zones (radius 46 m), and clears no builds: the Director did ({grass.Count} cuts, {builds} builds cleared)");

      // 2. No Director rebuild: the plugin's own poke, the distant terrain, the builds cleared at once and again after the frame, the grass cut after it.
      pokes = distant = builds = minimap = 0;
      grass.Clear();
      routines.Clear();
      BakedGround.DirectorRebuild = null;
      BakedGround.OnLayerChanged(null, layer, some);
      C(pokes == 2 && distant == 1 && builds == 1 && minimap == 1 && routines.Count == 1 && grass.Count == 0, $"without the Director: two loaded zones poked ({pokes}), the distant terrain once ({distant}), the builds cleared once ({builds}), a routine handed to the host ({routines.Count})");
      C(routines[0].MoveNext() && builds == 1, "the routine waits a frame");
      C(!routines[0].MoveNext() && builds == 2 && grass.Count == 3, $"and then clears the builds again, and cuts the grass in the 3 zones ({builds} cleared; {grass.Count} cuts)");
    }
    finally
    {
      (BakedGround.LoadedTerrain, BakedGround.PokeTerrain, BakedGround.PokeDistant, BakedGround.ClearBuilds, BakedGround.ResetGrass, BakedGround.DeleteMinimapCache, BakedGround.RunsWorld,
        BakedGround.DirectorRebuild, BakedRuntimeHost.Runner) = was;
      BakedGround.OnLayerChanged(null, null, []);
    }
  }
}
