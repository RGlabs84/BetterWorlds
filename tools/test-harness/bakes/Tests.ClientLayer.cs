// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4); adapted for BetterWorlds.Bakes.
//
// The client renderer against the rest of the mod (slice C after the merge of slices A and B):
//   - the zone hold from Take to Release, on the game's own SetLoadingInZone, and the grass that is cut again where a hold ends (the lead's R5-1);
//   - which layer the manager works for: it reads BakedLayerStore.Current every frame, so a layer that was set while it could not take it, a layer that is
//     cleared, a world that ends and a new session cannot leave it drawing the world before (the lead's check of note 1);
//   - that the manager reports Applied after every change of the layer, the first layer of a running world included.
// The manager's frame (Step) needs a camera and the engine: its pieces that matter here are called one by one, and their order in Step is read from
// its IL. Names that only this file uses start with ClientLayer or ClientHold. Nothing here is tested in game.
//
// Rewritten for BetterWorlds (the delivery seam): Better Continents 10 told the server through BakedTransfer (a claim of the revision, a flag, an RPC over a made-up
// connection, XferWorld and BakedPush of Tests.ServerTransfer.cs). There is no BakedTransfer here: the manager reports through BakedClient.ReportApplied
// (Action<uint>, the revision), and the delivery layer listens. So every check about *what the manager reports and when* is kept, on that seam (ClientLayerRig.Reports
// collects the calls); the checks about the transfer itself (the claim, the flag ClientReports, the RPC, the connection) are replaced by their equivalents or dropped
// (see each test). BC10's "settings swap with no event" (ZNetPatch assigned BC.Settings.Layer in four places) is a layer that reaches BakedLayerStore.Current with
// no Changed event, which here only a test can do (the field of the store is written directly); in the game it stands for an event raised before the manager
// could take the layer (the menu, a loading screen).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using BetterWorlds.Bakes;
using HarmonyLib;
using UnityEngine;

namespace BakesHarness;

internal static partial class Tests
{
  private const BindingFlags ClientLayerAny = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

  // ------------------------------------------------------------------------------------------------ the hold, from Take to Release

  private static void ClientHoldLifecycleTest()
  {
    Section("client: a zone is held from Take to Release on the game's own loading list, and the grass is cut again where a hold ends");
    var system = ClientAlive<ZoneSystem>();
    var loading = new Dictionary<Vector2s, List<ZDO>>();
    typeof(ZoneSystem).GetField("m_loadingObjectsInZones", ClientLayerAny)!.SetValue(system, loading);
    var seams = (BakedZoneHold.GameZones, BakedZoneHold.NewZdo, BakedZoneHold.ResetGrass, BakedClient.Now);
    float clock = 100f;
    var grass = new List<(Vector3 Centre, float Radius)>();
    ZDO Fresh() => (ZDO)RuntimeHelpers.GetUninitializedObject(typeof(ZDO));
    try
    {
      BakedZoneHold.GameZones = () => system;
      BakedZoneHold.NewZdo = Fresh;
      BakedZoneHold.ResetGrass = (centre, radius) => grass.Add((centre, radius));
      BakedClient.Now = () => clock;
      var a = new ZoneKey(4, -2);
      var b = new ZoneKey(5, -2);
      var c = new ZoneKey(-3, 7);
      var d = new ZoneKey(-3, 8);

      // Take: our placeholder is in the game's list, in the zone's sector, as a Solid object with no id.
      BakedZoneHold.Take(a);
      var listA = loading.GetValueOrDefault(a.ToVector2s());
      C(BakedZoneHold.Holding(a) && BakedZoneHold.Count == 1 && listA is { Count: 1 } && listA[0].Type == ZDO.ObjectType.Solid && listA[0].GetSector() == a.ToVector2s() && listA[0].m_uid == ZDOID.None,
        "Take puts a Solid placeholder with no id into the game's loading list, in the zone's sector");
      BakedZoneHold.Take(a);
      C(BakedZoneHold.Count == 1 && loading[a.ToVector2s()].Count == 1 && grass.Count == 0, "taking a held zone again changes nothing, and the grass is not touched while a zone is held");
      // A LocationProxy's real object holds the zone already.
      var other = Fresh();
      other.Init();
      other.m_uid = new ZDOID(1234L, 5u);
      typeof(ZDO).GetField("m_position", ClientLayerAny)!.SetValue(other, b.Centre);
      other.Type = ZDO.ObjectType.Solid;
      loading[b.ToVector2s()] = [other];
      BakedZoneHold.Take(b);
      C(BakedZoneHold.Count == 2 && loading[b.ToVector2s()].Count == 2 && ReferenceEquals(loading[b.ToVector2s()][0], other), "in a zone something else holds, the placeholder is added beside it");

      // Release: ours comes out by reference, the zone's entry goes when it was the last, and the grass round the zone is cut again, once.
      BakedZoneHold.Release(a);
      C(!BakedZoneHold.Holding(a) && !loading.ContainsKey(a.ToVector2s()) && BakedZoneHold.Count == 1, "Release takes the placeholder out, and the zone's entry with it when nothing else holds the zone");
      C(grass.Count == 1 && grass[0].Centre == a.Centre && grass[0].Radius == BakedZoneHold.GrassRadius && BakedZoneHold.GrassRadius >= 64f,
        $"and cuts the grass again round the zone's centre, {BakedZoneHold.GrassRadius:0} m (R5-1)");
      BakedZoneHold.Release(a);
      BakedZoneHold.Release(c);
      C(grass.Count == 1, "a zone that is not held is not released again, and cuts no grass");
      BakedZoneHold.Release(b);
      C(loading[b.ToVector2s()].Count == 1 && ReferenceEquals(loading[b.ToVector2s()][0], other) && grass.Count == 2 && grass[1].Centre == b.Centre, "the other holder stays; the grass is cut for this zone");

      // The timeout: a zone waits 10 s, says so once, lets go, tells the manager it gave up, and its grass is cut.
      var slot = BakedClient.SlotOf(c);
      BakedZoneHold.Take(c);
      clock = 106f;
      BakedZoneHold.Take(d);
      clock = 109.9f;
      BakedZoneHold.Expire();
      C(BakedZoneHold.Count == 2 && grass.Count == 2 && !slot.HoldGaveUp, "9.9 s on, nothing has timed out");
      clock = 110.1f;
      var lines = LogHandler.During(BakedZoneHold.Expire);
      C(!BakedZoneHold.Holding(c) && BakedZoneHold.Holding(d) && BakedZoneHold.Count == 1 && slot.HoldGaveUp, "10.1 s on, the older hold has timed out and the younger has not; the manager is told");
      C(grass.Count == 3 && grass[2].Centre == c.Centre && lines.Count(l => l.Contains("not built after 10 s")) == 1, "its grass is cut and it is said once: " + string.Join(" | ", lines));
      BakedZoneHold.Expire();
      C(grass.Count == 3, "and not again");

      // ReleaseAll: a world ends or the layer is replaced.
      BakedZoneHold.ReleaseAll();
      C(BakedZoneHold.Count == 0 && loading.ContainsKey(b.ToVector2s()) && !loading.ContainsKey(d.ToVector2s()) && grass.Count == 4 && grass[3].Centre == d.Centre, "ReleaseAll lets every zone go, grass included, and leaves other holders");

      // No world: nothing to hold, and a hold that outlives its world cuts no grass.
      BakedZoneHold.GameZones = () => null;
      BakedZoneHold.Take(a);
      C(BakedZoneHold.Count == 0, "with no zone system nothing is held");
      BakedZoneHold.GameZones = () => system;
      BakedZoneHold.Take(a);
      BakedZoneHold.GameZones = () => null;
      int before = grass.Count;
      BakedZoneHold.Release(a);
      C(BakedZoneHold.Count == 0 && grass.Count == before, "a hold released after its world went is dropped, with no grass to cut");
    }
    finally
    {
      (BakedZoneHold.GameZones, BakedZoneHold.NewZdo, BakedZoneHold.ResetGrass, BakedClient.Now) = seams;
      BakedClient.OnLayerChanged(null, null, null);
    }
  }

  // ------------------------------------------------------------------------------------------------ which layer the manager works for

  // The manager as the offline tests can run it: it is active whenever there is a layer and a world (a scene), its clock is the test's, and what it reports
  // as Applied is collected (the delivery layer's seam). It takes the store for itself for the time: the store is emptied of its subscribers, and put back as
  // it was (the layer, silently) when the rig is disposed.
  private sealed class ClientLayerRig : IDisposable
  {
    private static readonly FieldInfo StoreField = typeof(BakedLayerStore).GetField("current", BindingFlags.Static | BindingFlags.NonPublic)!;
    private readonly (Func<bool>, Func<float>, Action<uint>) seams = (BakedClient.Active, BakedClient.Now, BakedClient.ReportApplied);
    private readonly BakedLayer storeBefore = BakedLayerStore.Current;
    public float Clock = 50f;
    /// <summary>The revisions the manager has reported through BakedClient.ReportApplied, in order.</summary>
    public readonly List<uint> Reports = [];

    public ClientLayerRig()
    {
      BakedLayerStore.ResetForTests();
      BakedClient.Active = () => BakedLayerStore.Current != null && ZNetScene.instance != null;
      BakedClient.Now = () => Clock;
      BakedClient.ReportApplied = Reports.Add;
      BakedClient.OnLayerChanged(null, null, null);
    }

    // The store holds this layer from now on and no Changed event is raised (BC10: ZNetPatch assigned BC.Settings.Layer, a plain assignment).
    public void Swap(BakedLayer layer) => StoreField.SetValue(null, layer);

    public void Dispose()
    {
      BakedClient.OnLayerChanged(null, null, null);
      (BakedClient.Active, BakedClient.Now, BakedClient.ReportApplied) = seams;
      BakedLayerStore.ResetForTests();
      StoreField.SetValue(null, storeBefore);
    }
  }

  private static List<ZoneKey> ClientLayerDirty() => BakedClient.SlotsNow.Values.Where(s => s.Dirty).Select(s => s.Key).OrderBy(k => k).ToList();

  private static void ClientLayerTrackingTest()
  {
    Section("client: the manager follows BakedLayerStore.Current, whatever raised no event: a layer set before it could take it, a layer cleared, a world over, a new session");
    var a = MakeSample(61).Layer;
    var b = MakeSample(62).Layer;
    var c = MakeSample(63).Layer;
    C(a.Id != b.Id && b.Id != c.Id, "(three layers that differ)");
    using var rig = new ClientLayerRig();
    BakedLayerStore.Changed += BakedClient.OnLayerChanged;
    try
    {
      // No world, a layer in the store: nothing is up to draw it.
      rig.Swap(a);
      C(!BakedClient.Prepare() && BakedClient.CurrentLayer == null && rig.Reports.Count == 0, "in the menu, with a layer in the store, the manager has none and does not report");

      // A world: the manager takes the store's layer, and from then on reports Applied for the layers it is given.
      var zoneA = new ZoneKey(1, 1);
      var zoneB = new ZoneKey(2, 1);
      using (var world = new ClientScene())
      {
        C(BakedClient.Prepare() && ReferenceEquals(BakedClient.CurrentLayer, a), "in a world it adopts the layer the store holds");
        // (BC10: "...and reports Applied for pushes from now" was BakedTransfer.ClientReports; here the first layer's report is queued by Adopt and made by CheckApplied.)
        BakedClient.FillApplying(rig.Clock);
        BakedClient.CheckApplied(rig.Clock);
        C(rig.Reports.SequenceEqual([a.Revision]), "and reports Applied for it, once, when the frame checks (no collider is wanted here)");
        BakedClient.SlotOf(zoneA).Dirty = false;
        BakedClient.SlotOf(zoneB).Dirty = false;

        // The store is swapped for another layer without an event: it is the next frame's layer.
        rig.Swap(b);
        C(ReferenceEquals(BakedClient.CurrentLayer, a), "(a swap with no event changes nothing by itself)");
        C(BakedClient.Prepare() && ReferenceEquals(BakedClient.CurrentLayer, b) && ClientLayerDirty().SequenceEqual([zoneA, zoneB]), "the next frame has the new layer, and every zone is built again");

        // A Set raises the event: only the zones it names are built again.
        BakedClient.SlotOf(zoneA).Dirty = false;
        BakedClient.SlotOf(zoneB).Dirty = false;
        BakedLayerStore.Set(c, [zoneB]);
        C(ReferenceEquals(BakedClient.CurrentLayer, c) && ClientLayerDirty().SequenceEqual([zoneB]), "a pushed layer is adopted at once, and only the zone it names is built again");
        BakedClient.SlotOf(zoneB).Dirty = false;
        BakedLayerStore.Set(a, null);
        C(ReferenceEquals(BakedClient.CurrentLayer, a) && ClientLayerDirty().SequenceEqual([zoneA, zoneB]), "a layer with no list of zones (a first one, a reset) builds them all again");

        // The layer is cleared (a world is left, a client's session start): it goes at once, before any frame, though no world is "active" without it.
        int reported = rig.Reports.Count;
        BakedLayerStore.Set(null, null);
        C(BakedClient.CurrentLayer == null && BakedClient.SlotsNow.Count == 0, "Set(null, null) tears the manager down at once: no layer, no zone");
        BakedClient.CheckApplied(rig.Clock + 20f);
        C(rig.Reports.Count == reported, "and no report is left waiting: a torn-down manager reports nothing (BC10: no reporting flag)");
        C(!BakedClient.Prepare() && BakedClient.CurrentLayer == null, "and the next frame has nothing to do");
        var lines = new List<string>();
        BakedClient.Stats(lines.Add);
        C(lines.Count == 1 && lines[0].Contains("no layer"), "bw_bake stats says this world has none: " + string.Join(" | ", lines));
      }

      // The store is swapped for no layer without an event while the manager has one (a session starts for a world without a layer).
      using (var world = new ClientScene())
      {
        rig.Swap(a);
        BakedClient.Prepare();
        BakedClient.SlotOf(zoneA);
        C(ReferenceEquals(BakedClient.CurrentLayer, a) && BakedClient.SlotsNow.Count == 1, "(the manager has a layer and a zone)");
        int reported = rig.Reports.Count;
        rig.Swap(null);
        C(!BakedClient.Prepare() && BakedClient.CurrentLayer == null && BakedClient.SlotsNow.Count == 0, "a swap to no layer is found by the next frame, and everything of the layer goes");
        BakedClient.CheckApplied(rig.Clock + 20f);
        C(rig.Reports.Count == reported, "(and nothing it was waiting for is reported afterwards)");
      }

      // The world ends while the store still holds its layer (the menu after a hosted game): the manager lets go.
      rig.Swap(a);
      using (var world = new ClientScene())
      {
        BakedClient.Prepare();
        BakedClient.SlotOf(zoneB);
        C(ReferenceEquals(BakedClient.CurrentLayer, a), "(a world with the layer)");
      }
      C(!BakedClient.Prepare() && BakedClient.CurrentLayer == null && BakedClient.SlotsNow.Count == 0, "the world is gone, the store still holds its layer: the manager has let go of it");

      // Another world with the same layer: nothing of the first is kept (a new scene is a new world).
      using (var first = new ClientScene())
      {
        BakedClient.Prepare();
        BakedClient.SlotOf(zoneA).Dirty = false;
        using (var second = new ClientScene())
        {
          BakedClient.Prepare();
          C(ReferenceEquals(BakedClient.CurrentLayer, a) && BakedClient.SlotsNow.Count == 0, "a new scene while the old one was never torn down: the old world's zones are gone, the layer is adopted afresh");
        }
      }
      BakedClient.OnLayerChanged(null, null, null);

      // A client leaves one server and joins another: the session start clears the store (an event), the new server's layer is set before its world exists
      // (an event the manager cannot use yet), and then the world comes.
      using (var old = new ClientScene())
      {
        rig.Swap(a);
        BakedClient.Prepare();
        BakedClient.SlotOf(zoneA);
      }
      // (BC10: BakedTransfer.SessionStarts(false). Here BakedStorage.EndWorld clears the store: Set(null, null).)
      BakedLayerStore.Set(null, null);
      C(BakedClient.CurrentLayer == null && BakedClient.SlotsNow.Count == 0, "a client's session start clears the layer, and the manager with it");
      int beforeNew = rig.Reports.Count;
      BakedLayerStore.Set(b, null);
      C(BakedClient.CurrentLayer == null && rig.Reports.Count == beforeNew, "the new server's layer arrives before its world: the manager does not take it yet, and reports nothing for it");
      using (var world = new ClientScene())
      {
        C(BakedClient.Prepare() && ReferenceEquals(BakedClient.CurrentLayer, b) && BakedClient.SlotsNow.Count == 0, "when the world is up it takes the new server's layer, not the old one");
        var lines = new List<string>();
        BakedClient.Stats(lines.Add);
        C(lines[0].Contains($"layer r{b.Revision}") && lines[0].Contains($"{b.Placements:N0} records"), "bw_bake stats names that layer: " + lines[0]);
        BakedClient.FillApplying(rig.Clock);
        BakedClient.CheckApplied(rig.Clock);
        C(rig.Reports.Count == beforeNew + 1 && rig.Reports[^1] == b.Revision, "and it reports Applied for it once the frame checks (the delivery layer's wait is over)");
      }
    }
    finally
    {
      BakedLayerStore.Changed -= BakedClient.OnLayerChanged;
    }
  }

  // ------------------------------------------------------------------------------------------------ Applied, after every change

  // Rewritten for the delivery seam. BC10 pushed the layers over a made-up connection (XferWorld, BakedPush, BakedTransfer.SendLayer) and counted the RPC the
  // server heard; here the layers are Set in the store (what the delivery layer does when its snapshot has arrived) and the manager's reports are counted.
  private static void ClientLayerAppliedTest()
  {
    Section("client: the manager reports Applied for every layer it is given, the first of a running world included");
    var first = MakeSample(71).Layer;
    var edit = first.Edit();
    edit.AddRecords([ZoneRecord.CreateYaw(0, 3.5, 40, 4.5, 0)]);
    var (second, changed) = edit.Build();
    C(second.Revision == first.Revision + 1, "(the second layer is the next revision)");
    using var rig = new ClientLayerRig();
    BakedLayerStore.Changed += BakedClient.OnLayerChanged;
    try
    {
      using var scene = new ClientScene();
      // The first layer there is arrives at a client that is in its world and has none: the whole layer, outside a join.
      BakedLayerStore.Set(first, null);
      C(BakedLayerStore.Current != null && BakedLayerStore.Current.Id == first.Id, "the first layer arrives and is current");
      C(ReferenceEquals(BakedClient.CurrentLayer, BakedLayerStore.Current), "the manager took it");
      C(rig.Reports.Count == 0, "and left the report to the frame: nothing was reported at once (BC10: BakedTransfer left the answer to it, nothing was sent at once)");
      // The manager's frame: the rings are made, the first layer's zones are taken in, and the colliders stand (none are wanted here).
      BakedClient.FillApplying(rig.Clock);
      BakedClient.CheckApplied(rig.Clock);
      C(rig.Reports.SequenceEqual([first.Revision]), "and the delivery layer hears Applied for the first layer, once");
      BakedClient.CheckApplied(rig.Clock + 1f);
      C(rig.Reports.Count == 1, "not twice");

      // The next revision: a ring zone that is built again holds the report back until its colliders stand, or 10 s.
      var zone = new ZoneKey(0, 0);
      var slot = BakedClient.SlotOf(zone);
      slot.InCollider = true;
      slot.Dirty = false;
      BakedLayerStore.Set(second, changed);
      C(ReferenceEquals(BakedClient.CurrentLayer, second), "the next revision arrives (a patch)");
      C(slot.Dirty && rig.Reports.Count == 1, "the zone it changed is built again (dirty), and nothing is reported yet");
      float now = rig.Clock;
      BakedClient.CheckApplied(now + 5f);
      C(rig.Reports.Count == 1, "5 s on, the colliders still do not stand: no report");
      BakedClient.CheckApplied(now + 10.5f);
      C(rig.Reports.SequenceEqual([first.Revision, second.Revision]), "after 10 s it reports all the same, once");

      // A layer that goes cancels what was waiting: the server's own wait times out, and nothing is reported for a world that is over.
      BakedLayerStore.Set(null, null);
      BakedClient.CheckApplied(now + 30f);
      C(rig.Reports.Count == 2, "a manager torn down reports nothing more");
    }
    finally
    {
      BakedLayerStore.Changed -= BakedClient.OnLayerChanged;
    }
  }

  // Rewritten. BC10: "a pushed layer the manager did not take on is answered Applied at once, whatever ClientReports says; one it took on waits for it" (the claim
  // of a revision in BakedTransfer, so that Install answers for a layer the manager did not claim). There is no claim here: the manager reports through the seam
  // for the layers it takes on and only for those, and what answers for a layer it did not take on is the delivery layer's own (not tested here). So: a manager that
  // cannot take a layer on reports nothing; two layers of one revision are two reports (the report carries the revision, nothing is claimed by it); a manager that
  // takes a layer on makes its own report the one report.
  private static void ClientLayerReportTest()
  {
    Section("client: a layer the manager did not take on is not reported by it; two layers of one revision are two reports; one it took on is reported once");
    var first = MakeSample(81).Layer;
    var other = MakeSample(82).Layer;
    C(first.Revision == other.Revision && first.Id != other.Id, "(two layers of one revision)");

    // A manager that is up but cannot take the layer on: a world that just ended, an error in its Adopt, a machine with no screen.
    using (var rig = new ClientLayerRig())
    {
      BakedLayerStore.Changed += BakedClient.OnLayerChanged;
      try
      {
        BakedClient.Active = () => false;
        using var scene = new ClientScene();
        BakedLayerStore.Set(first, null);
        C(BakedLayerStore.Current != null && BakedLayerStore.Current.Id == first.Id, "the layer is current");
        BakedClient.FillApplying(rig.Clock);
        BakedClient.CheckApplied(rig.Clock + 20f);
        C(rig.Reports.Count == 0 && BakedClient.CurrentLayer == null && BakedClient.SlotsNow.Count == 0, "the manager took nothing on, so it reports nothing and holds nothing (the delivery layer answers for it)");
      }
      finally
      {
        BakedLayerStore.Changed -= BakedClient.OnLayerChanged;
      }
    }

    // Two layers of one revision, one after the other: each is its own report.
    using (var rig = new ClientLayerRig())
    {
      BakedLayerStore.Changed += BakedClient.OnLayerChanged;
      try
      {
        using var scene = new ClientScene();
        BakedLayerStore.Set(first, null);
        BakedClient.FillApplying(rig.Clock);
        BakedClient.CheckApplied(rig.Clock);
        BakedLayerStore.Set(other, null);
        BakedClient.CheckApplied(rig.Clock);
        C(rig.Reports.SequenceEqual([first.Revision, other.Revision]) && ReferenceEquals(BakedClient.CurrentLayer, other), "a layer of the same revision number as the one before is reported too: one report for each layer the manager adopts");
      }
      finally
      {
        BakedLayerStore.Changed -= BakedClient.OnLayerChanged;
      }
    }

    // A manager that takes it on: nothing at once, and its own report is the one report.
    using (var rig = new ClientLayerRig())
    {
      BakedLayerStore.Changed += BakedClient.OnLayerChanged;
      try
      {
        using var scene = new ClientScene();
        BakedLayerStore.Set(first, null);
        C(BakedLayerStore.Current != null && BakedLayerStore.Current.Id == first.Id, "(the layer is current)");
        C(ReferenceEquals(BakedClient.CurrentLayer, first) && rig.Reports.Count == 0, "the manager's Adopt took it on, and nothing was reported at once");
        BakedClient.FillApplying(rig.Clock);
        BakedClient.CheckApplied(rig.Clock);
        BakedClient.CheckApplied(rig.Clock + 1f);
        C(rig.Reports.SequenceEqual([first.Revision]), "and the manager's own report is the one report");
      }
      finally
      {
        BakedLayerStore.Changed -= BakedClient.OnLayerChanged;
      }
    }
  }

  // The order of a frame: the rings, then the first layer's zones taken in, then the checks of Applied (read from Step's IL).
  private static void ClientLayerFrameOrderTest()
  {
    Section("client: in a frame the rings are made before the first layer's zones are taken in, and that before Applied is checked");
    var step = typeof(BakedClient).GetMethod("Step", ClientLayerAny)!;
    var instructions = PatchProcessor.GetOriginalInstructions(step);
    int Call(string name)
    {
      for (int i = 0; i < instructions.Count; i++)
        if ((instructions[i].opcode == OpCodes.Call || instructions[i].opcode == OpCodes.Callvirt) && instructions[i].operand is MethodBase m && m.Name == name && m.DeclaringType == typeof(BakedClient))
          return i;
      return -1;
    }
    int prepare = Call("Prepare"), rings = Call("Rings"), fill = Call("FillApplying"), expire = -1, check = Call("CheckApplied");
    for (int i = 0; i < instructions.Count; i++)
      if (instructions[i].operand is MethodBase m && m.Name == "Expire" && m.DeclaringType == typeof(BakedZoneHold))
        expire = i;
    C(prepare >= 0 && rings > prepare && fill > rings && check > fill && expire > fill, $"Prepare ({prepare}), Rings ({rings}), FillApplying ({fill}), BakedZoneHold.Expire ({expire}), CheckApplied ({check}), in that order");
  }
}
