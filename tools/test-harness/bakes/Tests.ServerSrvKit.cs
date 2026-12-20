// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4); adapted for BetterWorlds.Bakes.
//
// What the SERVER slice's tests (Tests.Server*.cs, Tests.ServerConsumables.cs, Tests.DecorFlag.cs, Tests.ServerRuntime.cs) share beyond RtKit. It gathers, under the one name SrvKit, the few helpers
// that Better Continents 10 had in other slices' files and these tests need: ZDOs made with the game's own setters (ServerSeed's FakeZdos), a made-up object of Unity's that looks
// alive (Tests.Api's ApiAlive and ApiScene), the client renderer's plain-number pieces, kinds and zones (Tests.ClientKit's ClientKit), the manager's rig (Tests.ClientLayer's
// ClientLayerRig, without the BakedTransfer and BC.Settings it had), and a second writer's valid file (Tests.Format's ValidRaw). They carry a name of their own so that the
// client and API slices' copies of the same helpers (which Bakes-Core adopts) cannot collide with these. Nothing here is tested in game.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using BetterWorlds.Bakes;
using UnityEngine;
using UnityEngine.Rendering;

namespace BakesHarness;

internal static class SrvKit
{
  // ---- ZDOs with the game's own setters --------------------------------------------------------------------------------------------------

  /// <summary>
  /// ZDO.Set raises the data revision, which asks the game's singletons whether this is the server and which sector is dirty: stand-ins (a ZNet, a ZDOMan with a session id and an
  /// object table), and ZDOs made without Unity that are not Persistent (so that no sector is marked dirty). Restores the singletons and empties ZDOExtraData when disposed.
  /// </summary>
  internal sealed class FakeZdos : IDisposable
  {
    private readonly ZNet net = RtKit.Make<ZNet>();
    private readonly ZDOMan man = RtKit.Make<ZDOMan>();
    private readonly object netBefore, manBefore;
    private readonly bool serverBefore;
    private uint next = 1;

    /// <summary>The id of this machine's session: what ZDOMan.GetSessionID() answers, and what a ZDO owned by this machine is owned by.</summary>
    internal readonly long Session;

    internal FakeZdos(long session = 4242L)
    {
      Session = session;
      RtKit.Set(man, "m_sessionID", session);
      RtKit.Set(man, "m_objectsByID", new Dictionary<ZDOID, ZDO>());
      var netField = RtKit.Field(typeof(ZNet), "m_instance");
      var manField = RtKit.Field(typeof(ZDOMan), "s_instance");
      serverBefore = (bool)RtKit.Field(typeof(ZNet), "m_isServer").GetValue(null);
      RtKit.SetStatic(typeof(ZNet), "m_isServer", true);
      netBefore = netField.GetValue(null);
      manBefore = manField.GetValue(null);
      netField.SetValue(null, net);
      manField.SetValue(null, man);
      ZDOExtraData.Reset();
    }

    internal ZDOMan Man => man;

    /// <summary>A ZDO of a prefab (by name), at a place; filed in the object table when asked (ZDOMan.GetZDO finds it).</summary>
    internal ZDO New(string prefab, float x = 0f, float z = 0f, bool register = false)
    {
      var zdo = RtKit.Make<ZDO>();
      zdo.m_uid = new ZDOID(1000L, next++);
      RtKit.Set(zdo, "m_prefab", prefab.GetStableHashCode());
      RtKit.Set(zdo, "m_position", new Vector3(x, 30f, z));
      if (register)
        Register(zdo);
      return zdo;
    }

    internal void Register(ZDO zdo) => RtKit.Get<Dictionary<ZDOID, ZDO>>(man, "m_objectsByID")[zdo.m_uid] = zdo;

    public void Dispose()
    {
      RtKit.Field(typeof(ZNet), "m_instance").SetValue(null, netBefore);
      RtKit.Field(typeof(ZDOMan), "s_instance").SetValue(null, manBefore);
      RtKit.SetStatic(typeof(ZNet), "m_isServer", serverBefore);
      ZDOExtraData.Reset();
    }
  }

  // ---- stand-ins for the game's objects -----------------------------------------------------------------------------------------------------

  // Unity's `if (obj)` is false for an object whose native half is gone: its pointer is zero. A made-up object has none, so it is dead; one that has a pointer looks alive.
  // Reflection's SetValue would run UnityEngine.Object's type initializer, which reaches into the engine; IL does not.
  private static readonly Action<UnityEngine.Object, IntPtr> SetPointer = MakePointerSetter();

  private static Action<UnityEngine.Object, IntPtr> MakePointerSetter()
  {
    var field = typeof(UnityEngine.Object).GetField("m_CachedPtr", BindingFlags.Instance | BindingFlags.NonPublic)!;
    var method = new DynamicMethod("SrvSetPointer", typeof(void), [typeof(UnityEngine.Object), typeof(IntPtr)], typeof(SrvKit).Module, true);
    var il = method.GetILGenerator();
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldarg_1);
    il.Emit(OpCodes.Stfld, field);
    il.Emit(OpCodes.Ret);
    return (Action<UnityEngine.Object, IntPtr>)method.CreateDelegate(typeof(Action<UnityEngine.Object, IntPtr>));
  }

  /// <summary>An object of the game's that looks alive to `if (obj)`. It has none of Unity's insides: it is never compared or put in a collection that compares.</summary>
  internal static T Alive<T>() where T : UnityEngine.Object
  {
    var made = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    SetPointer(made, (IntPtr)1);
    return made;
  }

  /// <summary>ZNetScene.instance with the prefabs the game "has": GetPrefab(hash) answers from m_namedPrefabs.</summary>
  internal sealed class Scene : IDisposable
  {
    private static readonly FieldInfo InstanceField = typeof(ZNetScene).GetField("s_instance", BindingFlags.Static | BindingFlags.NonPublic)!;
    private readonly object before;
    public readonly Dictionary<int, GameObject> Prefabs = new();

    public Scene()
    {
      var scene = Alive<ZNetScene>();
      typeof(ZNetScene).GetField("m_namedPrefabs", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(scene, Prefabs);
      before = InstanceField.GetValue(null);
      InstanceField.SetValue(null, scene);
    }

    public void Add(string name) => Prefabs[name.GetStableHashCode()] = Alive<GameObject>();

    public void Dispose() => InstanceField.SetValue(null, before);
  }

  // ---- the client manager, as the offline tests run it -----------------------------------------------------------------------------------------

  /// <summary>
  /// The manager as the offline tests can run it: it is active whenever there is a layer and a world (a scene), and its clock is the test's. (Better Continents 10's
  /// ClientLayerRig also swapped BC.Settings and cleared BakedTransfer.ClientReports; neither exists here: the layer is the store's, and the delivery layer listens to
  /// BakedClient.ReportApplied.)
  /// </summary>
  internal sealed class ClientRig : IDisposable
  {
    private readonly (Func<bool>, Func<float>) seams = (BakedClient.Active, BakedClient.Now);
    public float Clock = 50f;

    public ClientRig()
    {
      BakedClient.Active = () => BakedLayerStore.Current != null && ZNetScene.instance != null;
      BakedClient.Now = () => Clock;
      BakedClient.OnLayerChanged(null, null, null);
    }

    public void Dispose()
    {
      BakedClient.OnLayerChanged(null, null, null);
      (BakedClient.Active, BakedClient.Now) = seams;
    }
  }

  // ---- the ground, published the way the plugin publishes it --------------------------------------------------------------------------------

  /// <summary>
  /// Makes a layer current for the code that reads the store AND publishes its ground to the postfix (BakedGround.OnLayerChanged does that, with no zone named, so no terrain is
  /// looked at and none is rebuilt), and subscribes BakedGround to the store, so that a later BakedLayerStore.Set publishes the next layer's ground the way the plugin does.
  /// Puts both back (the postfix gets no ground) when disposed.
  /// </summary>
  internal static IDisposable GroundStore(BakedLayer layer)
  {
    var store = RtKit.Store(layer);
    BakedGround.Subscribe();
    BakedGround.OnLayerChanged(null, layer, []);
    return new RtKit.Restore(() =>
    {
      store.Dispose();
      BakedGround.OnLayerChanged(layer, null, []);
    });
  }

  // ---- the client renderer's plain-number pieces, kinds and zones ------------------------------------------------------------------------------

  /// <summary>One part of a piece: drawn at LOD0 (near), at the last LOD (far), or both.</summary>
  internal static RenderPart Part(bool near, bool far, ShadowCastingMode shadows = ShadowCastingMode.On, int triangles = 100) =>
    new() { InNear = near, InFar = far, Shadows = shadows, Triangles = triangles, LocalIsIdentity = true, Local = Matrix4x4.identity };

  /// <summary>A piece drawn the same at every distance (no LOD group): its one part is in both lists.</summary>
  internal static PieceKind NoLods(string name, float radius)
  {
    var piece = new PieceKind { Name = name, Label = name, Radius = radius, Parts = [Part(true, true)], SingleLod = true };
    piece.NearParts = [0];
    piece.FarParts = [0];
    return piece;
  }

  /// <summary>A palette entry's kind, resolved by hand: no game involved, batches made and alive.</summary>
  internal static BakedKind Kind(string name, PieceKind piece, BakedRole role = BakedRole.Static, BakedCollision collision = BakedCollision.None,
    PaletteFlags flags = PaletteFlags.None, Vector3? anchor = null, Vector3? anchor0 = null, KindBox[] boxes = null, int layer = 10)
  {
    var kind = new BakedKind
    {
      Name = name, Role = role, Collision = collision, Flags = flags, Piece = piece, UnityLayer = layer,
      Anchor = anchor ?? Vector3.zero, Anchor0 = anchor0 ?? anchor ?? Vector3.zero,
      FixedVariant = piece == null ? [] : Enumerable.Repeat(-1, piece.Slots.Length).ToArray(),
    };
    kind.Boxes = (boxes ?? []).Select(b => BakedMath.BoxMatrix(b.Centre, b.Size)).ToArray();
    if (piece != null)
    {
      BakedKinds.MakeBatches(kind);
      foreach (var b in kind.Batches)
        b.Dead = false;
    }
    return kind;
  }

  /// <summary>A zone of records: (palette entry, world x, y, z, yaw in degrees, scale or null).</summary>
  internal static ZoneData Zone(int zx, int zz, params (int Entry, double X, double Y, double Z, double Yaw, Vector3? Scale)[] records)
  {
    var data = new ZoneData(new ZoneKey(zx, zz), records.Length);
    var scales = new List<ushort>();
    for (int k = 0; k < records.Length; k++)
    {
      var r = records[k];
      data.Palette[k] = (ushort)r.Entry;
      data.X[k] = BakedFormat.Quantize(r.X, zx);
      data.Z[k] = BakedFormat.Quantize(r.Z, zz);
      data.Y[k] = BakedFormat.QuantizeY(r.Y);
      data.Yaw[k] = BakedFormat.QuantizeYaw(r.Yaw);
      if (r.Scale is { } s)
      {
        data.Flags[k] |= RecordFlags.Scale;
        scales.Add(ZoneRecord.QuantizeScale(s.x));
        scales.Add(ZoneRecord.QuantizeScale(s.y));
        scales.Add(ZoneRecord.QuantizeScale(s.z));
      }
    }
    data.ScaleRun = scales.ToArray();
    return data;
  }

  // ---- a second writer's valid file --------------------------------------------------------------------------------------------------------------

  /// <summary>The valid file of Tests.Format's ValidRaw (two palette entries, one zone, three records), for a test to damage or to change a flag of.</summary>
  internal static RawFile ValidRaw()
  {
    var f = new RawFile();
    f.Palette.Add(new RawEntry { Role = 0, Collision = 3, Candidates = [("piece_a", [0, 0, 0])] });
    f.Palette.Add(new RawEntry { Role = 1, Collision = 3, Flags = 4, Candidates = [("door", [0, 0, 0])], Tags = [("VALtima_TownPiece", 0, true), ("VALtima_Kind", 3, "door")] });
    var zone = new RawZone { X = 0, Z = 0, YMin = 30, YMax = 40 };
    zone.Records.Add(new RawRecord { Palette = 0, X = 1000, Z = 2000, Y = 31000, Yaw = 100, Flags = 0 });
    zone.Records.Add(new RawRecord { Palette = 0, X = 3000, Z = 2000, Y = 31000, Yaw = 200, Flags = 2, Scale = [1000, 2000, 1000] });
    zone.Records.Add(new RawRecord { Palette = 1, X = 5000, Z = 6000, Y = 31000, Yaw = 300, Flags = 4, Id = 7 });
    f.Zones.Add(zone);
    return f;
  }

  // ---- reading a method's IL ---------------------------------------------------------------------------------------------------------------------

  private static readonly Dictionary<ushort, OpCode> OpCodeTable = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
    .Where(f => f.FieldType == typeof(OpCode)).Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => (ushort)o.Value);

  /// <summary>Every call, callvirt and newobj in a method's body, with the byte offset of the instruction, in the order they stand in the IL. For the tests that can only say
  /// "this call comes before that one" (what the engine would have to run to say it by running it).</summary>
  internal static List<(int Offset, MethodBase Target)> Calls(MethodBase method)
  {
    var il = method.GetMethodBody()!.GetILAsByteArray()!;
    var module = method.Module;
    var typeArguments = method.DeclaringType is { IsGenericType: true } ? method.DeclaringType.GetGenericArguments() : null;
    var methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
    var calls = new List<(int, MethodBase)>();
    int i = 0;
    while (i < il.Length)
    {
      int at = i;
      ushort code = il[i++];
      if (code == 0xFE)
        code = (ushort)(0xFE00 | il[i++]);
      var op = OpCodeTable[code];
      switch (op.OperandType)
      {
        case OperandType.InlineNone:
          break;
        case OperandType.ShortInlineBrTarget:
        case OperandType.ShortInlineI:
        case OperandType.ShortInlineVar:
          i += 1;
          break;
        case OperandType.InlineVar:
          i += 2;
          break;
        case OperandType.InlineI8:
        case OperandType.InlineR:
          i += 8;
          break;
        case OperandType.InlineSwitch:
          int count = BitConverter.ToInt32(il, i);
          i += 4 + 4 * count;
          break;
        case OperandType.InlineMethod:
          int token = BitConverter.ToInt32(il, i);
          i += 4;
          if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj)
            calls.Add((at, module.ResolveMethod(token, typeArguments, methodArguments)!));
          break;
        default:
          i += 4;
          break;
      }
    }
    return calls;
  }
}
