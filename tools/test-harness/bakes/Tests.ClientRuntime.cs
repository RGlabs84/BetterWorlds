// New for BetterWorlds (the client half's runtime changes and the large-world cases; BAKE-DESIGN 3.5 K2, K3, K11 and 5.3 c). Nothing here is tested in game.
//
//   - K2:  a zone whose hold timed out takes its hold again after BakedClient.HoldRearm (30 s), or at once when its colliders stand.
//   - K3:  BakedClient.TintsChanged publishes a new `kinds` array: the one a build in flight on a worker reads is not cleared under it.
//   - K11: a convex collider is cooked on the worker with the welds and its mesh is assigned in Poll, never in Create (read from the IL of ZoneObjects).
//   - Large worlds: the rings, the placing arithmetic, the zone build and the drawing job at 96 km to 102 km out, where a float has a resolution of 8 mm.
//   - The client part: SelfCheck and Install of BakedClientPart on a machine with no graphics device (a dedicated server). In the harness SystemInfo cannot be asked
//     (the engine's: SecurityException, ECall), so the DeviceType seam of BakedClientPart answers Null, as a dedicated server does.
//   - A world that ends: BakedClientPart.WorldEnded lets go of everything the manager holds.
//   - ColliderReady and the hold in a zone 96 km out; BakedPaintLink (the manager's four calls into Paint/BakedPaint.cs, found by name); BakedClientTools (the commands'
//     view of the drawing); and an opt-in power control (BW_BC10_DLL, run-tests.sh --power) that points the IL reader at Better Continents 10's build.
// The names of the helpers start with Client; the manager's rig (ClientLayerRig), the scene (ClientScene) and the stand-ins are those of Tests.ClientLayer.cs and
// Tests.ClientKit.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using BetterWorlds.Bakes;
using HarmonyLib;
using UnityEngine;

namespace BakesHarness;

internal static partial class Tests
{
  // ---- helpers ----------------------------------------------------------------------------------------------------------------------------------

  // The zone hold on a made-up zone system: its loading list, the placeholders' ZDOs made without the engine, and the grass that is cut.
  private sealed class ClientHoldRig : IDisposable
  {
    private readonly (Func<ZoneSystem>, Func<ZDO>, Action<Vector3, float>) seams = (BakedZoneHold.GameZones, BakedZoneHold.NewZdo, BakedZoneHold.ResetGrass);
    public readonly ZoneSystem System = ClientAlive<ZoneSystem>();
    public readonly Dictionary<Vector2s, List<ZDO>> Loading = new();
    public readonly List<(Vector3 Centre, float Radius)> Grass = [];

    public ClientHoldRig()
    {
      typeof(ZoneSystem).GetField("m_loadingObjectsInZones", ClientLayerAny)!.SetValue(System, Loading);
      BakedZoneHold.GameZones = () => System;
      BakedZoneHold.NewZdo = () => (ZDO)RuntimeHelpers.GetUninitializedObject(typeof(ZDO));
      BakedZoneHold.ResetGrass = (centre, radius) => Grass.Add((centre, radius));
    }

    public void Dispose()
    {
      BakedZoneHold.ReleaseAll();
      (BakedZoneHold.GameZones, BakedZoneHold.NewZdo, BakedZoneHold.ResetGrass) = seams;
    }
  }

  // A layer with one Static record near the middle of each given zone (the record's world position is computed in double, as the game would).
  private static BakedLayer ClientLayerAt(params ZoneKey[] zones)
  {
    var edit = LayerEdit.New("test (client)", ZoneRange.Format);
    int palette = edit.PaletteIndexFor(Entry("stone_wall_2x1", BakedRole.Static, BakedCollision.Boxes, boxes: [new Box(0, 500, 0, 2000, 1000, 400)]));
    edit.AddRecords(zones.Select(z => ZoneRecord.CreateYaw(palette, z.X * 64.0 + 3.5, 30, z.Z * 64.0 - 2.25, 90)), 3f);
    return edit.Build().Layer;
  }

  // The calls an IL body makes (call, callvirt, newobj), and the methods it takes the address of (ldftn: the lambdas it queues).
  private static List<MethodBase> ClientCallsOf(MethodBase method)
  {
    var calls = new List<MethodBase>();
    foreach (var instruction in PatchProcessor.GetOriginalInstructions(method))
      if ((instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt || instruction.opcode == OpCodes.Newobj) && instruction.operand is MethodBase m)
        calls.Add(m);
    return calls;
  }

  private static List<MethodBase> ClientLdftnOf(MethodBase method)
  {
    var taken = new List<MethodBase>();
    foreach (var instruction in PatchProcessor.GetOriginalInstructions(method))
      if (instruction.opcode == OpCodes.Ldftn && instruction.operand is MethodBase m)
        taken.Add(m);
    return taken;
  }

  // ---- K2: the hold is armed again ---------------------------------------------------------------------------------------------------------------

  private static void RtClientHoldRearmTest()
  {
    Section("client (K2): a zone whose hold timed out takes its hold again after BakedClient.HoldRearm, or at once when its colliders stand");
    C(BakedClient.HoldRearm == 30f && BakedZoneHold.Timeout == 10f, "the hold gives up after 10 s and is armed again after 30 s");
    var zone = new ZoneKey(7, -3);
    var other = new ZoneKey(30, 20);
    using var rig = new ClientLayerRig();
    using var hold = new ClientHoldRig();
    using var scene = new ClientScene();
    BakedLayerStore.Set(ClientLayerAt(zone, other), null);
    var lines = new List<string>();

    // The path of a login or a teleport: IsAreaReady asks WaitsAround, which takes the hold for a zone whose colliders are not standing.
    rig.Clock = 100f;
    bool waits = BakedClient.WaitsAround(zone.Centre);
    var slot = BakedClient.SlotOf(zone);
    C(waits && BakedZoneHold.Holding(zone) && !slot.HoldGaveUp && slot.HoldGaveUpAt == -1f, "a zone with colliders to build that is asked for is held, and has not given up");
    rig.Clock = 109.9f;
    BakedZoneHold.Expire();
    C(BakedZoneHold.Holding(zone) && !slot.HoldGaveUp, "9.9 s on, the hold stands");
    rig.Clock = 110f;
    lines = LogHandler.During(BakedZoneHold.Expire);
    C(!BakedZoneHold.Holding(zone) && slot.HoldGaveUp && slot.HoldGaveUpAt == rig.Clock && slot.HoldGaveUpAt == 110f, "10 s on, the hold has timed out: the slot has given up, HoldGaveUpAt is the clock (110 s)");
    C(lines.Count(l => l.Contains("not built after 10 s")) == 1, "and it is said once: " + string.Join(" | ", lines));

    // Asked again before the time is up: the zone does not wait, and is not held again.
    C(!BakedClient.WaitsAround(zone.Centre) && !BakedZoneHold.Holding(zone) && slot.HoldGaveUp && slot.HoldGaveUpAt == 110f, "asked again at once, the zone that gave up neither waits nor is held, and keeps the time it gave up at");
    rig.Clock = 110f + BakedClient.HoldRearm - 0.5f;
    C(!BakedClient.WaitsAround(zone.Centre) && !BakedZoneHold.Holding(zone) && slot.HoldGaveUp, "29.5 s after it gave up it still has no hold");

    // After HoldRearm: armed again, and held (its colliders still do not stand).
    rig.Clock = 110f + BakedClient.HoldRearm;
    waits = BakedClient.WaitsAround(zone.Centre);
    C(waits && !slot.HoldGaveUp && slot.HoldGaveUpAt == -1f && BakedZoneHold.Holding(zone), "30 s after it gave up (HoldRearm) the zone is armed again and held again: IsAreaReady waits for its colliders");
    // A second timeout is a new one, at its own time.
    rig.Clock = 150f;
    LogHandler.During(BakedZoneHold.Expire);
    C(!BakedZoneHold.Holding(zone) && slot.HoldGaveUp && slot.HoldGaveUpAt == 150f, "it can time out again: the time it gave up at is the new one (150 s)");
    BakedClient.OnLayerChanged(null, null, null);

    // The same through the frame's own step (SyncHold): a zone of the collider ring that is not ready is held; one that gave up waits out HoldRearm.
    var sync = typeof(BakedClient).GetMethod("SyncHold", ClientLayerAny)!;
    var s2 = BakedClient.SlotOf(other);
    s2.InCollider = true;
    rig.Clock = 200f;
    sync.Invoke(null, [s2, rig.Clock]);
    C(BakedZoneHold.Holding(other) && !s2.HoldGaveUp, "SyncHold holds a zone of the collider ring whose colliders do not stand");
    rig.Clock = 210f;
    BakedZoneHold.Expire();
    C(!BakedZoneHold.Holding(other) && s2.HoldGaveUp && s2.HoldGaveUpAt == 210f, "...which gives up after 10 s");
    sync.Invoke(null, [s2, rig.Clock]);
    C(!BakedZoneHold.Holding(other) && s2.HoldGaveUp, "the next step (same time) does not hold it again");
    rig.Clock = 239.5f;
    sync.Invoke(null, [s2, rig.Clock]);
    C(!BakedZoneHold.Holding(other) && s2.HoldGaveUp, "29.5 s on, neither");
    rig.Clock = 240f;
    sync.Invoke(null, [s2, rig.Clock]);
    C(BakedZoneHold.Holding(other) && !s2.HoldGaveUp && s2.HoldGaveUpAt == -1f, "30 s on, SyncHold arms it and holds it");
    rig.Clock = 250f;
    BakedZoneHold.Expire();
    C(s2.HoldGaveUp && s2.HoldGaveUpAt == 250f, "(it gave up again, at 250 s)");

    // A slot whose colliders stand (SlotReady) is armed again at once, whatever the time: nothing to wait for, so nothing is held; and the next time it is not ready it is held.
    s2.Current = BuiltZone.Empty(other.X, other.Z, 1);
    sync.Invoke(null, [s2, rig.Clock]);
    C(!s2.HoldGaveUp && s2.HoldGaveUpAt == -1f && !BakedZoneHold.Holding(other), "a zone whose colliders stand is armed again at once (no time has passed), and, being ready, is not held");
    s2.Current = null;
    sync.Invoke(null, [s2, rig.Clock]);
    C(BakedZoneHold.Holding(other) && !s2.HoldGaveUp, "...and when its build goes (a changed layer) and it is not ready, it is held at once");
    // the same for WaitsAround
    BakedZoneHold.Release(other);
    s2.HoldGaveUpAt = rig.Clock;
    s2.Current = BuiltZone.Empty(other.X, other.Z, 1);
    BakedClient.WaitsAround(other.Centre);
    C(!s2.HoldGaveUp, "WaitsAround arms a zone whose colliders stand as well");
  }

  // ---- K3: TintsChanged publishes a new array ----------------------------------------------------------------------------------------------------

  private static void RtClientTintsKindsTest()
  {
    Section("client (K3): TintsChanged publishes a new kinds array and leaves the one a build in flight reads alone");
    var layer = MakeSample(91).Layer;
    using var rig = new ClientLayerRig();
    using var scene = new ClientScene();
    BakedLayerStore.Set(layer, null);
    C(BakedClient.Prepare() && ReferenceEquals(BakedClient.CurrentLayer, layer), "(the manager has the layer)");
    var field = typeof(BakedClient).GetField("kinds", ClientLayerAny)!;
    var before = (BakedKind[])field.GetValue(null);
    C(before.Length == layer.Palette.Count && before.Length > 2 && before.All(k => k == null), $"(one entry for each of the layer's {layer.Palette.Count} palette entries, none resolved yet)");
    // two entries resolved, by stand-ins; and a build that started with this array (BuildJob.Kinds is the manager's array when it starts)
    var standA = ClientKit.Kind("tints-a", null);
    var standB = ClientKit.Kind("tints-b", null);
    before[0] = standA;
    before[2] = standB;
    var job = new BuildJob { Kinds = (BakedKind[])field.GetValue(null) };
    var s1 = BakedClient.SlotOf(new ZoneKey(1, 1));
    var s2 = BakedClient.SlotOf(new ZoneKey(2, 1));
    s1.Dirty = false;
    s2.Dirty = false;
    typeof(BakedClient).GetMethod("TintsChanged", ClientLayerAny)!.Invoke(null, null);
    var after = (BakedKind[])field.GetValue(null);
    C(!ReferenceEquals(after, before), "TintsChanged publishes a different array");
    C(ReferenceEquals(job.Kinds, before) && ReferenceEquals(before[0], standA) && ReferenceEquals(before[2], standB) && before.Count(k => k != null) == 2,
      "the old array is as it was: its entries are not nulled (a worker reading it sees the kinds it started with)");
    C(after.Length == before.Length && after.All(k => k == null), "the new array has the same length and no entry resolved (they are resolved again, with the new tints)");
    C(ClientLayerDirty().SequenceEqual([s1.Key, s2.Key]) && BakedClient.SlotsNow.Values.All(s => s.Dirty), "every slot is dirty: the zones are built again");
    // read from the IL as well: TintsChanged makes an array (newarr) and never calls Array.Clear
    var tintCalls = ClientCallsOf(typeof(BakedClient).GetMethod("TintsChanged", ClientLayerAny)!);
    C(tintCalls.Count > 0 && !tintCalls.Any(m => m.Name == "Clear" && m.DeclaringType == typeof(Array)), "(and TintsChanged has no call to Array.Clear)");
    // a second change is another array again
    typeof(BakedClient).GetMethod("TintsChanged", ClientLayerAny)!.Invoke(null, null);
    var again = (BakedKind[])field.GetValue(null);
    C(!ReferenceEquals(again, after) && !ReferenceEquals(again, before) && again.Length == before.Length, "and each change is a new array");
  }

  // ---- K11: the convex colliders are cooked with the welds ------------------------------------------------------------------------------------------

  private static void RtClientConvexCookTest()
  {
    Section("client (K11): a convex collider's mesh is assigned in Poll after the worker has cooked it, never in Create (read from the IL of ZoneObjects)");
    var create = typeof(ZoneObjects).GetMethod("Create", ClientLayerAny)!;
    var poll = typeof(ZoneObjects).GetMethod("Poll", ClientLayerAny)!;
    bool IsSetMesh(MethodBase m) => m.Name == "set_sharedMesh" && m.DeclaringType == typeof(MeshCollider);
    bool IsBake(MethodBase m) => m.Name == "BakeMesh" && m.DeclaringType == typeof(Physics);
    var inCreate = ClientCallsOf(create);
    var inPoll = ClientCallsOf(poll);
    C(inCreate.Count > 0 && inPoll.Count > 0, $"(the IL was read: {inCreate.Count} calls in Create, {inPoll.Count} in Poll)");
    C(!inCreate.Any(IsSetMesh), "Create never calls MeshCollider.set_sharedMesh (BC10 assigned a convex collider's mesh there, and the game cooked it on the main thread)");
    C(inPoll.Count(IsSetMesh) == 1, "Poll calls MeshCollider.set_sharedMesh at one place (the welds and the convex colliders alike)");
    C(!inCreate.Any(IsBake), "Create has no direct call to Physics.BakeMesh");
    var lambdas = ClientLdftnOf(create).Where(m => m.DeclaringType?.DeclaringType == typeof(ZoneObjects)).ToList();
    var bakers = lambdas.Where(m => ClientCallsOf(m).Any(IsBake)).ToList();
    C(bakers.Count == 1 && inCreate.Any(m => m.Name == "QueueUserWorkItem" && m.DeclaringType == typeof(ThreadPool)),
      $"Physics.BakeMesh is reached only through the lambda that Create queues on the thread pool ({lambdas.Count} lambdas taken, {bakers.Count} of them bake)");
    C(bakers.Count == 1 && ClientCallsOf(bakers[0]).Count(IsBake) == 2, "...whose two cooks are the welds' and the convex colliders' (BakeMesh with convex false, and true)");
    var waiting = typeof(ZoneObjects).GetField("waiting", ClientLayerAny);
    var tuple = waiting?.FieldType.GetGenericArguments().FirstOrDefault();
    C(tuple != null && tuple.GetGenericArguments().SequenceEqual([typeof(MeshCollider), typeof(Mesh), typeof(bool)]), "the colliders waiting for their mesh are (MeshCollider, Mesh, bool Convex): the convex ones wait with the welds");
    var gate = typeof(ZoneObjects).GetField("ConvexBake", ClientLayerAny);
    C(gate != null && gate.IsStatic && gate.IsInitOnly && gate.FieldType == typeof(object), "one convex bake at a time on the whole machine: a lock shared by every zone");
  }

  // ---- large worlds ------------------------------------------------------------------------------------------------------------------------------------

  // ZNet.instance, the graphics setting's simulation distance and ZoneSystem.instance, as BakedClient.Rings reads them: the distance the zone system loads by
  // (near, 2, not classic) and a zone size of 64 m.
  private sealed class ClientRingsWorld : IDisposable
  {
    private readonly object netBefore = RtKit.Field(typeof(ZNet), "m_instance").GetValue(null);
    private readonly object graphicsBefore = RtKit.Field(typeof(GraphicsSettingsManager), "s_instance").GetValue(null);
    private readonly object zonesBefore = RtKit.Field(typeof(ZoneSystem), "s_instance").GetValue(null);

    public ClientRingsWorld(int near)
    {
      var net = ClientAlive<ZNet>();
      RtKit.Set(net, "m_simulationDistance", new SimulationDistance(near, 2, classic: false));
      var graphics = ClientAlive<GraphicsSettingsManager>();
      // the graphics setting asks for more than the net allows, so the net's (near, 2) is the synced distance
      RtKit.Set(graphics, "m_activeSettings", new GraphicsSettingsState { m_simulationDistance = 6 });
      var zones = ClientAlive<ZoneSystem>();
      RtKit.Set(zones, "m_zoneSize", 64f);
      RtKit.SetStatic(typeof(ZNet), "m_instance", net);
      RtKit.SetStatic(typeof(GraphicsSettingsManager), "s_instance", graphics);
      RtKit.SetStatic(typeof(ZoneSystem), "s_instance", zones);
    }

    public void Dispose()
    {
      RtKit.SetStatic(typeof(ZNet), "m_instance", netBefore);
      RtKit.SetStatic(typeof(GraphicsSettingsManager), "s_instance", graphicsBefore);
      RtKit.SetStatic(typeof(ZoneSystem), "s_instance", zonesBefore);
    }
  }

  private static void RtClientRingsLargeWorldTest()
  {
    Section("client (large worlds): the draw ring and the collider ring follow the camera and the reference position wherever they are (zones 1,500 and 1,594 out)");
    var a = new ZoneKey(1500, -1500);
    var b = new ZoneKey(-1594, 1594);
    var c = new ZoneKey(1023, 1023);
    var nearA = new ZoneKey(1502, -1499);      // 2 east, 1 north of a: inside both rings of a camera in a
    var edgeA = new ZoneKey(1504, -1500);      // 4 east: the last zone of the draw ring (radius 4), beyond the collider ring (3 zones and a half)
    var diagA = new ZoneKey(1503, -1497);      // 3 east, 3 north: inside the draw ring's square, outside the collider ring's circle
    var beyondA = new ZoneKey(1509, -1500);    // 9 east: in neither
    var layer = ClientLayerAt(a, b, c, nearA, edgeA, diagA, beyondA);
    C(new[] { a, b, c, nearA, edgeA, diagA, beyondA }.All(z => layer.TryGetZoneRow(z, out var row) && row.Placements == 1), "(the layer has a record in each of the seven zones, 1,500 to 1,594 zones out)");
    using var rig = new ClientLayerRig();
    using var scene = new ClientScene();
    using var world = new ClientRingsWorld(near: 3);
    BakedLayerStore.Set(layer, null);
    C(BakedClient.Prepare() && ReferenceEquals(BakedClient.CurrentLayer, layer), "(the manager has the layer)");
    var rings = typeof(BakedClient).GetMethod("Rings", ClientLayerAny)!;
    HashSet<ZoneKey> Draw() => BakedClient.SlotsNow.Values.Where(s => s.InDraw).Select(s => s.Key).ToHashSet();
    HashSet<ZoneKey> Collider() => BakedClient.SlotsNow.Values.Where(s => s.InCollider).Select(s => s.Key).ToHashSet();
    // the camera and the reference position, as BakedClient.Step reads them: the zone of a point of the world
    void Place(Vector3 camera, Vector3 reference)
    {
      RtKit.SetStatic(typeof(BakedClient), "camZone", ZoneKey.OfPoint(camera));
      RtKit.SetStatic(typeof(BakedClient), "refZone", ZoneKey.OfPoint(reference));
      rings.Invoke(null, [rig.Clock]);
    }
    string Names(IEnumerable<ZoneKey> zones) => string.Join(" ", zones.OrderBy(z => z).Select(z => $"({z.X},{z.Z})"));
    bool Is(HashSet<ZoneKey> got, params ZoneKey[] want) => got.SetEquals(want);

    var inA = new Vector3(96_020f, 30f, -96_010f);
    Place(inA, inA);
    C(Is(Draw(), a, nearA, edgeA, diagA), $"camera in zone (1500, -1500): the draw ring holds exactly the zones with records within 4 zones of it ({Names(Draw())})");
    C(Is(Collider(), a, nearA), $"...and the collider ring those within 3 and a half zones of the reference position: (1500, -1500) and (1502, -1499) ({Names(Collider())})");
    C(!Draw().Contains(beyondA) && !Collider().Contains(edgeA) && !Collider().Contains(diagA), "a zone 9 away is in neither ring, one 4 away only in the draw ring, and the diagonal 3 and 3 only in the draw ring (the collider ring is round)");
    var inB = new Vector3(-102_000f, 30f, 101_990f);
    Place(inB, inB);
    C(Is(Draw(), b) && Is(Collider(), b), $"camera and reference in zone (-1594, 1594): each ring holds that zone and nothing else ({Names(Draw())} / {Names(Collider())})");
    var inC = new Vector3(65_480f, 30f, 65_470f);
    Place(inC, inC);
    C(Is(Draw(), c) && Is(Collider(), c), $"camera and reference in zone (1023, 1023): each ring holds that zone and nothing else ({Names(Draw())} / {Names(Collider())})");
    Place(inA, inB);
    C(Is(Draw(), a, nearA, edgeA, diagA) && Is(Collider(), b), "the camera in one place and the reference position in another (a teleport, a map jump): the rings follow their own");
    Place(new Vector3(0f, 30f, 0f), new Vector3(0f, 30f, 0f));
    C(Is(Draw()) && Is(Collider()), "at the world's middle, where the layer has no record, both rings are empty");
    var ringCalls = ClientCallsOf(rings);
    var sizeTypes = ringCalls.Select(m => m.DeclaringType?.Name).Where(n => n != null && (n.Contains("WorldSize") || n.Contains("ZoneRegenerator") || n.Contains("ZoneRange") || n.Contains("WorldGenerator"))).Distinct().ToList();
    C(ringCalls.Count > 0 && sizeTypes.Count == 0, "the rings read no world size, zone range or sector scheme (IL of Rings): they cannot depend on the size of the world" + (sizeTypes.Count > 0 ? " - it calls into " + string.Join(", ", sizeTypes) : ""));
  }

  private static void RtClientPlaceLargeWorldTest()
  {
    Section("client (large worlds): a piece placed 100 km out is exact to a float's resolution, and a collider made relative to its zone is exact to a millimetre");
    // the corner of a 100 km world: x = 99,968 m is zone 1562's centre (1562 * 64), z = -99,968 m is zone -1562's
    const double X = 99_968.0, Z = -99_968.0, Y = 31.25;
    var anchor = new Vector3(0.3f, 0.5f, -0.2f);
    double yaw = 37.0;
    float sx = 1.25f, sy = 0.8f, sz = 1.1f;
    var a = BakedMath.FromYaw(yaw, sx, sy, sz);
    var m = BakedMath.Place(a, X, Y, Z, anchor);
    // the same worked out apart, in double precision all through
    double r = yaw * Math.PI / 180.0, cos = Math.Cos(r), sin = Math.Sin(r);
    double ax = anchor.x * sx, ay = anchor.y * sy, az = anchor.z * sz;
    double tx = X - (cos * ax + sin * az), ty = Y - ay, tz = Z - (-sin * ax + cos * az);
    C(Math.Abs(m.m03 - tx) <= 0.0085 && Math.Abs(m.m23 - tz) <= 0.0085 && Math.Abs(m.m13 - ty) <= 1e-4, $"at x = 99,968.0 m, z = -99,968.0 m the float translation is the double computation to within 8.5 mm (x off by {(m.m03 - tx) * 1000:0.00} mm, z by {(m.m23 - tz) * 1000:0.00} mm)");
    // a point exactly on the grid of floats: no anchor, no turn, nothing to round
    var plain = BakedMath.Place(BakedMath.FromYaw(0, 1, 1, 1), X, Y, Z, Vector3.zero);
    C(plain.m03 == 99_968f && plain.m23 == -99_968f && plain.m13 == 31.25f, "a piece with no anchor and no turn at 99,968 m is placed exactly");
    // many places over the whole 100 km: never worse than half a float step (3.9 mm) in x and z
    var rng = new System.Random(20261018);
    double worst = 0;
    for (int n = 0; n < 5000; n++)
    {
      double px = (rng.NextDouble() * 2 - 1) * 99_968.0, py = rng.NextDouble() * 200, pz = (rng.NextDouble() * 2 - 1) * 99_968.0, y = rng.NextDouble() * 360;
      var an = new Vector3((float)(rng.NextDouble() - 0.5) * 4, (float)(rng.NextDouble() - 0.5) * 4, (float)(rng.NextDouble() - 0.5) * 4);
      float s1 = 0.5f + (float)rng.NextDouble() * 2f, s2 = 0.5f + (float)rng.NextDouble() * 2f, s3 = 0.5f + (float)rng.NextDouble() * 2f;
      var lin = BakedMath.FromYaw(y, s1, s2, s3);
      var pm = BakedMath.Place(lin, px, py, pz, an);
      double rr = y * Math.PI / 180.0, c = Math.Cos(rr), s = Math.Sin(rr);
      double ex = px - (c * an.x * s1 + s * an.z * s3), ez = pz - (-s * an.x * s1 + c * an.z * s3);
      worst = Math.Max(worst, Math.Max(Math.Abs(pm.m03 - ex), Math.Abs(pm.m23 - ez)));
    }
    C(worst <= 0.0085, $"5,000 places over the 100 km: the float translation is within 8.5 mm of the double one everywhere (worst {worst * 1000:0.00} mm)");

    // the collider is made relative to the zone object (BakedZoneBuild passes the zone's centre, zone * 64): small numbers, exact to the float
    double ox = 1562 * 64.0, oz = -1562 * 64.0;
    C(ox == X && oz == Z, "(zone 1562's centre is x = 99,968, zone -1562's z = -99,968)");
    double worstRel = 0, worstBack = 0, biggest = 0;
    for (int n = 0; n < 5000; n++)
    {
      double px = ox + (rng.NextDouble() * 2 - 1) * 32.0, py = rng.NextDouble() * 200, pz = oz + (rng.NextDouble() * 2 - 1) * 32.0, y = rng.NextDouble() * 360;
      var an = new Vector3((float)(rng.NextDouble() - 0.5) * 4, (float)(rng.NextDouble() - 0.5) * 4, (float)(rng.NextDouble() - 0.5) * 4);
      float s1 = 0.5f + (float)rng.NextDouble() * 2f, s2 = 0.5f + (float)rng.NextDouble() * 2f, s3 = 0.5f + (float)rng.NextDouble() * 2f;
      var lin = BakedMath.FromYaw(y, s1, s2, s3);
      var rel = BakedMath.Place(lin, px, py, pz, an, ox, oz);
      double rr = y * Math.PI / 180.0, c = Math.Cos(rr), s = Math.Sin(rr);
      double ex = px - (c * an.x * s1 + s * an.z * s3) - ox, ez = pz - (-s * an.x * s1 + c * an.z * s3) - oz;
      worstRel = Math.Max(worstRel, Math.Max(Math.Abs(rel.m03 - ex), Math.Abs(rel.m23 - ez)));
      biggest = Math.Max(biggest, Math.Max(Math.Abs(rel.m03), Math.Abs(rel.m23)));
      // the anchor lands on the record's point once the zone's position is added back
      var landed = BakedMath.Point(rel, an);
      worstBack = Math.Max(worstBack, Math.Max(Math.Abs(ox + landed.x - px), Math.Abs(oz + landed.z - pz)));
    }
    C(worstRel <= 0.001, $"relative to the zone object (origin = zone * 64) the collider matrix is exact to 1 mm (worst {worstRel * 1000:0.000} mm over 5,000 places)");
    C(biggest < 40.0, $"and its numbers are small, as a float likes them: none past {biggest:0.0} m");
    C(worstBack <= 0.001, $"the anchor lands on the record's point to 1 mm once the zone's position is added back (worst {worstBack * 1000:0.000} mm)");
    var exact = BakedMath.Place(BakedMath.FromYaw(0, 1, 1, 1), X + 13.3125, Y, Z - 7.5, Vector3.zero, ox, oz);
    C(exact.m03 == 13.3125f && exact.m23 == -7.5f, "a piece 13.3125 m east and 7.5 m south of the zone's centre is at exactly those numbers relative to it");
  }

  private static void RtClientBuildLargeWorldTest()
  {
    Section("client (large worlds): the zone build at (1594, 1594) and (-1594, 1594): welded colliders relative to the zone object, matrices in the world");
    var wallPiece = ClientKit.NoLods("wall", 2f);
    var boxKind = ClientKit.Kind("wall_a", wallPiece, collision: BakedCollision.Boxes, anchor: new Vector3(0, 0.5f, 0), anchor0: new Vector3(1, 0, 0),
      boxes: [new KindBox(new Vector3(0, 1, 0), new Vector3(2, 2, 0.2f))]);
    foreach (var (zx, zz) in new[] { (1594, 1594), (-1594, 1594), (-1594, -1594) })
    {
      double cx = zx * 64.0, cz = zz * 64.0;                               // the zone object's position
      var places = new (double X, double Z, double Yaw)[] { (cx + 10.0, cz - 12.0, 90), (cx - 20.5, cz + 5.25, 0), (cx + 28.0, cz + 28.0, 45), (cx - 31.0, cz - 31.0, 180), (cx + 0.5, cz + 0.25, 270) };
      var data = ClientKit.Zone(zx, zz, places.Select(p => (0, p.X, 5.0, p.Z, p.Yaw, (Vector3?)null)).ToArray());
      var built = BakedZoneBuild.Build(data, [boxKind], 3);
      string at = $"zone ({zx}, {zz})";
      C(built.Zx == zx && built.Zz == zz && built.Revision == 3u && built.Records == 5 && built.Drawn == 5 && built.Colliders.Length == 1 && built.Colliders[0].Vertices.Length == 40, $"{at}: five records, five boxes of eight vertices on one layer");
      var v = built.Colliders[0].Vertices;
      float widest = v.Max(p => Math.Max(Math.Abs(p.x), Math.Abs(p.z)));
      C(widest < 100f, $"{at}: the welded collider's vertices are relative to the zone object, all |x| and |z| under 100 m (widest {widest:0.00} m)");
      C(widest < 40f, $"{at}: ... in fact inside the zone and the box's reach (under 40 m)");
      // the matrices of what is drawn are world values (the drawing job subtracts nothing)
      var root = built.Kinds[0].Root;
      bool world = root.All(mm => Math.Abs(mm.m03 - cx) <= 33.0 && Math.Abs(mm.m23 - cz) <= 33.0) && root.All(mm => Math.Abs(mm.m03) > 100_000f && Math.Abs(mm.m23) > 100_000f);
      C(world, $"{at}: the matrices of the drawn instances are world values (x about {cx:N0}, z about {cz:N0})");
      // each instance puts its anchor on a record's point, to a float's step (7.8 mm out here) and the file's quantum (1 mm)
      double worst = 0;
      for (int i = 0; i < built.Kinds[0].Count; i++)
      {
        var mm = built.Kinds[0].Root[i];
        // the instance's anchor lands on a record's point: some record has it
        var landed = BakedMath.Point(mm, boxKind.Anchor);
        double best = places.Min(p => Math.Max(Math.Abs(landed.x - p.X), Math.Abs(landed.z - p.Z)));
        worst = Math.Max(worst, best);
      }
      C(worst <= 0.0085, $"{at}: each instance's anchor is on its record's point to within 8.5 mm (worst {worst * 1000:0.00} mm)");
      // the zone's cells and boxes are in the world too
      bool boxes = built.CellUsed.Count(u => u) == 5;
      for (int cell = 0; cell < BakedDraw.Cells; cell++)
        if (built.CellUsed[cell])
          boxes &= built.CellBox[cell * 6] >= cx - 40 && built.CellBox[cell * 6 + 3] <= cx + 40 && built.CellBox[cell * 6 + 2] >= cz - 40 && built.CellBox[cell * 6 + 5] <= cz + 40;
      C(boxes, $"{at}: five cells are used, and their boxes are in the world (within 40 m of ({cx:N0}, {cz:N0}))");
      // sorted into the zone's 16 m cells from its south-west corner, whatever the distance from the origin
      double x0 = data.Zone.OriginX, z0 = data.Zone.OriginZ;
      bool cellsRight = built.Kinds[0].CellStart[BakedDraw.Cells] == 5;
      for (int cell = 0; cell < BakedDraw.Cells; cell++)
        for (int i = built.Kinds[0].CellStart[cell]; i < built.Kinds[0].CellStart[cell + 1]; i++)
        {
          var landed = BakedMath.Point(built.Kinds[0].Root[i], boxKind.Anchor);
          int col = Math.Min(3, Math.Max(0, (int)Math.Floor((landed.x - x0) / 16.0))), row = Math.Min(3, Math.Max(0, (int)Math.Floor((landed.z - z0) / 16.0)));
          cellsRight &= col + row * 4 == cell;
        }
      C(cellsRight, $"{at}: every instance is in the 16 m cell its point is in, counted from the zone's south-west corner");
    }

    // the drawn prefab's convex collider: relative to the zone object, like the welds (collision Prefab)
    var prefabPiece = ClientKit.NoLods("hearth", 2f);
    prefabPiece.Boxes = [BakedMath.BoxMatrix(new Vector3(0, 1, 0), new Vector3(1, 2, 1))];
    prefabPiece.ConvexMeshes = [null];
    prefabPiece.ConvexLocal = [BakedMath.Place(BakedMath.FromYaw(0, 1, 1, 1), 0, 0.5, 0, Vector3.zero)];
    var prefab = ClientKit.Kind("hearth", prefabPiece, collision: BakedCollision.Prefab);
    double px0 = 1594 * 64.0 + 8.0, pz0 = 1594 * 64.0 + 8.0;
    var pz = BakedZoneBuild.Build(ClientKit.Zone(1594, 1594, (0, px0, 1, pz0, 0, null)), [prefab], 1);
    C(pz.Convex.Length == 1 && Math.Abs(pz.Convex[0].Matrix.m03 - 8f) < 1e-3f && Math.Abs(pz.Convex[0].Matrix.m13 - 1.5f) < 1e-4f && Math.Abs(pz.Convex[0].Matrix.m23 - 8f) < 1e-3f,
      "zone (1594, 1594): a convex collider stays real, placed relative to the zone object (8 m, 1.5 m, 8 m), not at 102,000 m");
    C(pz.Colliders.Length == 1 && pz.Colliders[0].Vertices.All(p => Math.Abs(p.x) < 100f && Math.Abs(p.z) < 100f) && Math.Abs(pz.Kinds[0].Root[0].m03 - px0) <= 0.0085, "...and so is the prefab's welded box, while the drawn instance is at the world's 102,024 m");
    // the lit copy's matrix is a world matrix (its props are placed from it by the manager)
    var torch = ClientKit.Kind("torch", ClientKit.NoLods("torch", 0.5f), role: BakedRole.Copy, collision: BakedCollision.Prefab);
    torch.Prefab = ClientAlive<GameObject>();
    var lit = BakedZoneBuild.Build(ClientKit.Zone(1594, 1594, (0, px0, 1, pz0, 0, null)), [torch], 1);
    C(lit.Copies.Length == 1 && Math.Abs(lit.Copies[0].Matrix.m03 - px0) <= 0.0085 && Math.Abs(lit.Copies[0].Matrix.m23 - pz0) <= 0.0085 && lit.CopyBox[0] > 100_000f,
      "a lit copy's matrix and the box of the zone's copies are in the world too");
  }

  private static void RtClientDrawLargeWorldTest()
  {
    Section("client (large worlds): the drawing job 96 km out chooses each instance's LOD as it does at the origin");
    var wall = ClientKit.Kind("wall", ClientKit.TwoLods("wall", 4f, 0.2f, 0.05f, radius: 2f));
    var kinds = new BakedKind[] { wall };
    var near = ClientKit.BatchOf(wall, 0, 0);
    var far = ClientKit.BatchOf(wall, 1, 0);
    double cx = 1500 * 64.0, cz = -1500 * 64.0;
    // as ClientLodTest: a camera 40 m west of the zone's centre sees the instances at 10, 38.5, 41.5, 63 and 65 m
    var zone = BakedZoneBuild.Build(ClientKit.Zone(1500, -1500, (0, cx - 30, 0, cz, 0, null), (0, cx - 1.5, 0, cz, 0, null), (0, cx + 1.5, 0, cz, 0, null), (0, cx + 23, 0, cz, 0, null), (0, cx + 25, 0, cz, 0, null)), kinds, 1);
    C(zone.Drawn == 5 && zone.Kinds.Length == 1, "(five instances of one kind in zone (1500, -1500))");
    var job = ClientKit.Job([zone], kinds, (float)cx - 40f, 0f, (float)cz, 2f, drawScale: 0.4f);
    BakedDraw.Fill(job);
    List<float> Xs(Batch b) => ClientKit.Filled(b, false).Select(m => (float)Math.Round(m.m03 - cx, 1)).OrderBy(x => x).ToList();
    C(job.Done && job.Error == null, "the job ends without an error");
    C(Xs(near).SequenceEqual([-30f, -1.5f]), $"within 40 m (10 and 38.5 m): LOD0 ({string.Join(", ", Xs(near))})");
    C(Xs(far).SequenceEqual([1.5f, 23f]), $"past 40 m and within the cull distance 64 m: the last LOD ({string.Join(", ", Xs(far))})");
    C(job.KindLod0[0] == 2 && job.KindLod1[0] == 2 && job.InstancesDrawn == 4, "2 at LOD0, 2 at the last LOD, and the one at 65 m is not drawn");
    // a camera at the other end of the world sees nothing of this zone
    var elsewhere = ClientKit.Job([zone], kinds, -(float)cx, 0f, (float)cz, 2f, drawScale: 4f);
    BakedDraw.Fill(elsewhere);
    C(ClientKit.Filled(near, false).Count == 0 && ClientKit.Filled(far, false).Count == 0 && elsewhere.InstancesDrawn == 0, "a camera 192 km away draws none of it");
  }

  // ---- the client part ------------------------------------------------------------------------------------------------------------------------------

  private static void RtClientPartTest()
  {
    Section("client: BakedClientPart on a machine with no graphics device checks nothing, patches nothing, and says so once");
    var part = new BakedClientPart();
    C(part.Name == "client", "the part is called client (the order the module drives the parts in)");
    // What SelfCheck would report if it ran: every member the client half reaches into, against the game assemblies this harness loads.
    var found = BakedSelfCheck.Run();
    C(found.Client.Count == 0, "the members the client half reaches into are all in the harness' game assemblies (1.0.17)" + (found.Client.Count > 0 ? ": missing " + string.Join(", ", found.Client) : ""));
    // What can be proved without asking the engine: the part checks Headless() first, in SelfCheck and in Install, and what it would patch exists in this game.
    var headlessMethod = typeof(BakedClientPart).GetMethod("Headless", ClientLayerAny)!;
    var headlessCalls = ClientCallsOf(headlessMethod);
    C(headlessCalls.Count(m => m.Name == "Invoke" && m.DeclaringType == typeof(Func<UnityEngine.Rendering.GraphicsDeviceType>)) == 1, "Headless() asks the DeviceType seam (read from its IL)");
    var defaultDevice = (Delegate)typeof(BakedClientPart).GetField("DeviceType", ClientLayerAny)!.GetValue(null)!;
    C(ClientCallsOf(defaultDevice.Method).Any(m => m.Name == "get_graphicsDeviceType" && m.DeclaringType == typeof(SystemInfo)), "and the seam's default asks SystemInfo.graphicsDeviceType (read from its IL)");
    var installCalls = ClientCallsOf(typeof(BakedClientPart).GetMethod("Install")!);
    int iHeadless = installCalls.FindIndex(m => m.Name == "Headless"), iLog = installCalls.FindIndex(m => m.Name == "Info" && m.DeclaringType == typeof(BakedLog)), iPatch = installCalls.FindIndex(m => m.Name == "CreateClassProcessor");
    C(iHeadless >= 0 && iLog > iHeadless && iPatch > iLog, $"Install asks Headless() first (call {iHeadless}), logs its one line next ({iLog}), and only after that makes a class processor ({iPatch}) (IL)");
    var checkCalls = ClientCallsOf(typeof(BakedClientPart).GetMethod("SelfCheck")!);
    int cHeadless = checkCalls.FindIndex(m => m.Name == "Headless"), cCached = checkCalls.FindIndex(m => m.Name == "Cached" && m.DeclaringType == typeof(BakedSelfCheck));
    C(cHeadless >= 0 && cCached > cHeadless, $"SelfCheck asks Headless() ({cHeadless}) before it reads the self-check ({cCached}) (IL)");
    var group = ((string Name, Type Type)[])typeof(BakedClientPart).GetField("Group", ClientLayerAny)!.GetValue(null);
    var targets = group.Select(g => g.Type.GetCustomAttributes(typeof(HarmonyPatch), false).Cast<HarmonyPatch>().Select(a => a.info).FirstOrDefault()).ToList();
    C(group.Length == 2 && targets.All(t => t != null && AccessTools.Method(t.declaringType, t.methodName) != null),
      "the two patches Install would make (" + string.Join(", ", group.Select(g => g.Name)) + ") name methods this game has");
    // SystemInfo is the engine's and cannot be asked here, so the seam answers as a dedicated server does: no graphics device.
    var deviceField = typeof(BakedClientPart).GetField("DeviceType", ClientLayerAny)!;
    var deviceBefore = deviceField.GetValue(null);
    deviceField.SetValue(null, (Func<UnityEngine.Rendering.GraphicsDeviceType>)(() => UnityEngine.Rendering.GraphicsDeviceType.Null));
    try
    {
      bool headless = BakedClientPart.Headless();
      C(headless, "with the seam answering Null the part is headless");
      var missing = new List<string>();
      part.SelfCheck(missing.Add);
      C(missing.Count == 0, "SelfCheck reports nothing" + (missing.Count > 0 ? ": " + string.Join(", ", missing) : ""));
      var harmony = new Harmony("com.wubarrk.betterworlds.bakes.test.client");
      var lines = LogHandler.During(() => part.Install(harmony));
      C(lines.Count == 1 && lines[0].Contains("no graphics device") && lines[0].Contains("nothing is drawn here"), "Install logs one line, that nothing is drawn here: " + string.Join(" | ", lines));
      C(!harmony.GetPatchedMethods().Any(), "Install asked the Harmony instance to patch nothing");
      var again = LogHandler.During(() => part.Install(harmony));
      C(again.Count == 0 && !harmony.GetPatchedMethods().Any(), "a second Install does nothing (it logs nothing and patches nothing)");
      // the rest of the part's calls with no world: nothing to do, nothing thrown
      part.WorldBegun(null);
      part.WorldLoaded();
      part.Frame();
      part.WorldEnded();
      C(BakedClient.CurrentLayer == null && BakedClient.SlotsNow.Count == 0, "WorldBegun, WorldLoaded, Frame and WorldEnded with no world do nothing");
    }
    finally
    {
      deviceField.SetValue(null, deviceBefore);
    }
  }

  private static void RtClientWorldEndedTest()
  {
    Section("client: BakedClientPart.WorldEnded lets go of the layer, the zones and the holds the manager has");
    var layer = ClientLayerAt(new ZoneKey(3, 4));
    using var rig = new ClientLayerRig();
    using var hold = new ClientHoldRig();
    using var scene = new ClientScene();
    BakedLayerStore.Set(layer, null);
    rig.Clock = 70f;
    C(BakedClient.WaitsAround(new ZoneKey(3, 4).Centre) && BakedZoneHold.Count == 1 && ReferenceEquals(BakedClient.CurrentLayer, layer) && BakedClient.SlotsNow.Count == 1, "(a world with the layer, a zone of it and a hold on that zone)");
    new BakedClientPart().WorldEnded();
    C(BakedClient.CurrentLayer == null && BakedClient.SlotsNow.Count == 0 && BakedZoneHold.Count == 0 && hold.Loading.Count == 0, "WorldEnded: no layer, no zone, no hold, and the game's loading list is as it was");
    C(hold.Grass.Count == 1, "the grass round the held zone was cut again when its hold went");
    rig.Clock = 71f;
    BakedClient.CheckApplied(rig.Clock + 30f);
    C(rig.Reports.Count == 0, "and nothing it was waiting to report is reported afterwards");
    new BakedClientPart().WorldEnded();
    C(BakedClient.CurrentLayer == null, "ending a world that is over is not an error");
  }

  // ---- ColliderReady and the hold in a zone 96 km out --------------------------------------------------------------------------------------------------

  private static void RtClientColliderReadyTest()
  {
    Section("client (large worlds): BakedClient.ColliderReady and the hold in zone (1500, -1500)");
    var zone = new ZoneKey(1500, -1500);
    var bare = new ZoneKey(1501, -1500);
    using var rig = new ClientLayerRig();
    using var hold = new ClientHoldRig();
    using var scene = new ClientScene();
    BakedLayerStore.Set(ClientLayerAt(zone), null);
    rig.Clock = 300f;
    C(BakedClient.Prepare() && BakedClient.ColliderReady(zone.ToVector2s()), "a zone of the layer that is outside this client's collider ring (no slot, nothing wants its colliders) is ready as far as colliders go");
    var slot = BakedClient.SlotOf(zone);
    slot.InCollider = true;
    C(!BakedClient.ColliderReady(zone.ToVector2s()), "a zone of the collider ring whose colliders do not stand yet is not ready");
    C(BakedClient.ColliderReady(bare.ToVector2s()), "a zone with no records is always ready");
    // IsAreaReady's side: a login or a teleport to a point in the zone waits, and the zone is held in the game's loading list under its own sector
    var point = zone.Centre;
    C(point.x == 96_000f && point.z == -96_000f, "(the zone's centre is x = 96,000, z = -96,000)");
    C(BakedClient.WaitsAround(point) && BakedZoneHold.Holding(zone), "IsAreaReady waits for the zone's colliders, and the zone is held");
    var list = hold.Loading.GetValueOrDefault(zone.ToVector2s());
    C(list is { Count: 1 } && list[0].GetSector() == zone.ToVector2s() && list[0].Type == ZDO.ObjectType.Solid, "the placeholder is in the loading list under the sector (1500, -1500) the game itself would file the zone under");
    slot.Current = BuiltZone.Empty(zone.X, zone.Z, 1);
    C(BakedClient.ColliderReady(zone.ToVector2s()), "with its build standing (nothing to cook) the zone is ready");
    slot.Dirty = true;
    C(!BakedClient.ColliderReady(zone.ToVector2s()), "a zone that is to be built again is not");
    slot.Dirty = false;
    slot.InCollider = false;
    slot.DemandUntil = 0f;   // (WaitsAround asked for it for 15 s)
    C(BakedClient.ColliderReady(zone.ToVector2s()) && !slot.WantsColliders(rig.Clock), "and a zone that has left the ring is ready again: colliders are only built inside it");
    BakedZoneHold.Release(zone);
    C(hold.Loading.Count == 0 && hold.Grass.Count == 1 && hold.Grass[0].Centre == zone.Centre, "the hold is let go: the loading list is empty again and the grass is cut round (96,000, -96,000)");
  }

  // ---- the paint link ----------------------------------------------------------------------------------------------------------------------------------

  // Stand-ins for Paint/BakedPaint.cs: what BakedPaintLink looks for by name and signature.
  private static class ClientPaintStandIn
  {
    public static readonly List<string> Calls = [];
    internal static void Changed(BakedLayer next, ZoneKey[] zones) => Calls.Add($"Changed {(zones == null ? "all" : zones.Length.ToString())}");
    internal static void Tick(BakedLayer layer, ZoneKey reference) => Calls.Add($"Tick {reference}");
    internal static void Offer(ZoneKey zone, byte[] cells, uint revision) => Calls.Add($"Offer {zone} {revision}");
    internal static void Clear() => Calls.Add("Clear");
    internal static int ZonesPainted => 3;
  }

  private static class ClientPaintWrongStandIn
  {
    internal static void Offer(ZoneKey zone, byte[] cells, int revision) { }
    internal static void Tick(BakedLayer layer) { }
    internal static int ZonesPainted => 1;
  }

  private static void RtClientPaintLinkTest()
  {
    Section("client: BakedPaintLink finds the layer's paint by name and signature, and does nothing for what BakedPaint lacks");
    var make = typeof(BakedPaintLink).GetMethod("Make", ClientLayerAny)!;
    T Made<T>(Type type, string name) where T : Delegate => (T)make.MakeGenericMethod(typeof(T)).Invoke(null, [type, name]);
    var stand = typeof(ClientPaintStandIn);
    ClientPaintStandIn.Calls.Clear();
    var changed = Made<Action<BakedLayer, ZoneKey[]>>(stand, "Changed");
    var tick = Made<Action<BakedLayer, ZoneKey>>(stand, "Tick");
    var offer = Made<Action<ZoneKey, byte[], uint>>(stand, "Offer");
    var clear = Made<Action>(stand, "Clear");
    C(changed != null && tick != null && offer != null && clear != null, "Changed, Tick, Offer and Clear are found when their names and parameter types are the link's");
    changed?.Invoke(null, null);
    tick?.Invoke(null, new ZoneKey(2, 3));
    offer?.Invoke(new ZoneKey(1, 2), null, 7u);
    clear?.Invoke();
    C(ClientPaintStandIn.Calls.SequenceEqual(["Changed all", "Tick 2,3", "Offer 1,2 7", "Clear"]), "and calling the link's delegates calls BakedPaint's methods: " + string.Join(" | ", ClientPaintStandIn.Calls));
    var tryDelegate = typeof(BakedPaintLink).GetMethod("TryDelegate", ClientLayerAny)!;
    var getter = stand.GetProperty("ZonesPainted", ClientLayerAny)!.GetGetMethod(true)!;
    var painted = (Func<int>)tryDelegate.Invoke(null, [typeof(Func<int>), getter]);
    C(painted != null && painted() == 3, "ZonesPainted is read through its getter");
    var wrong = typeof(ClientPaintWrongStandIn);
    C(Made<Action<ZoneKey, byte[], uint>>(wrong, "Offer") == null && Made<Action<BakedLayer, ZoneKey>>(wrong, "Tick") == null && Made<Action<BakedLayer, ZoneKey[]>>(wrong, "Changed") == null && Made<Action>(wrong, "Clear") == null,
      "a method of another signature, or none, is not linked: that call does nothing");
    // The link as the module has it: found or not, a call never throws
    BakedPaintLink.Changed(null, null);
    BakedPaintLink.Tick(null, new ZoneKey(0, 0));
    BakedPaintLink.Offer(new ZoneKey(0, 0), null, 1u);
    BakedPaintLink.Clear();
    bool there = typeof(BakedLayer).Assembly.GetType("BetterWorlds.Bakes.BakedPaint") != null;
    C(there || (BakedPaintLink.ZonesPainted == 0 && !BakedPaintLink.Linked), "with no BakedPaint in the plugin the link calls nothing, paints nothing and says it is not linked" + (there ? " (BakedPaint is in this build: nothing to assert)" : ""));
  }

  // ---- the commands' view of the client ---------------------------------------------------------------------------------------------------------

  private static void RtClientToolsTest()
  {
    Section("client: BakedClientTools (the commands' view of the drawing) forwards to the manager");
    var tools = new BakedClientTools();
    bool hiddenBefore = BakedDraw.Hidden;
    using var rig = new ClientLayerRig();
    try
    {
      tools.Hide();
      C(BakedDraw.Hidden, "hide stops the drawing");
      tools.Show();
      C(!BakedDraw.Hidden, "show starts it again");
      var lines = new List<string>();
      tools.Stats(lines.Add);
      C(lines.Count == 1 && lines[0].Contains("no layer"), "stats goes to BakedClient.Stats: with no layer it says so: " + string.Join(" | ", lines));
      C((tools.MissingKinds() ?? new List<string>()).SequenceEqual(BakedKinds.Missing ?? new List<string>()), "the kinds the layer names that this game lacks are BakedKinds.Missing");
    }
    finally
    {
      BakedDraw.Hidden = hiddenBefore;
    }
  }

  // ---- power control (opt-in) ---------------------------------------------------------------------------------------------------------------------------

  // The K2, K3 and K11 checks are only worth something if they fail on the code they were written against. With BW_BC10_DLL set to a build of Better Continents 10
  // (run-tests.sh --power), the same IL reader is pointed at BC10's own methods. Without it this test does nothing.
  private static void RtClientPowerControlTest()
  {
    string path = Environment.GetEnvironmentVariable("BW_BC10_DLL");
    if (string.IsNullOrEmpty(path))
      return;
    Section("client (power control): the K2, K3 and K11 checks fail on Better Continents 10's code");
    if (!File.Exists(path))
    {
      C(false, "BW_BC10_DLL names no file: " + path);
      return;
    }
    var bc = Assembly.LoadFrom(path);
    var zoneObjects = bc.GetType("BetterContinents.ZoneObjects");
    var slot = bc.GetType("BetterContinents.ZoneSlot");
    var client = bc.GetType("BetterContinents.BakedClient");
    C(zoneObjects != null && slot != null && client != null, "(BC10's ZoneObjects, ZoneSlot and BakedClient are in " + Path.GetFileName(path) + ")");
    if (zoneObjects == null || slot == null || client == null)
      return;
    var create = ClientCallsOf(zoneObjects.GetMethod("Create", ClientLayerAny)!);
    C(create.Any(m => m.Name == "set_sharedMesh" && m.DeclaringType == typeof(MeshCollider)), "K11: BC10's ZoneObjects.Create calls MeshCollider.set_sharedMesh (the check that Create does not would fail there)");
    var tints = ClientCallsOf(client.GetMethod("TintsChanged", ClientLayerAny)!);
    C(tints.Any(m => m.Name == "Clear" && m.DeclaringType == typeof(Array)), "K3: BC10's TintsChanged calls Array.Clear (the check that it does not would fail there)");
    var gaveUp = slot.GetField("HoldGaveUp", ClientLayerAny);
    C(gaveUp != null && gaveUp.FieldType == typeof(bool) && slot.GetField("HoldGaveUpAt", ClientLayerAny) == null && client.GetField("HoldRearm", ClientLayerAny) == null,
      "K2: BC10's HoldGaveUp is a plain flag with no time and no rearm (the checks on HoldGaveUpAt and HoldRearm would not even compile there)");
    // and the same reader on the BetterWorlds code finds the opposite
    C(!ClientCallsOf(typeof(ZoneObjects).GetMethod("Create", ClientLayerAny)!).Any(m => m.Name == "set_sharedMesh"), "(and BetterWorlds' Create has none)");
  }
}
