// New for BetterWorlds (the runtime half's tests: Server/, Client/, Proxies/).
//
// What the runtime tests share, kept in a class of its own (RtKit) so that it cannot collide with a helper of the shared harness: VALtima's layer
// read once, a layer made current for the code that reads the store, objects of the game made without the game around them (ZDOs, a ZDOMan with a
// sector array), and synthetic layers for the large-world cases.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BetterWorlds.Bakes;
using UnityEngine;

namespace BakesHarness;

internal static class RtKit
{
  private const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

  // ---- VALtima's real layer ------------------------------------------------------------------------------------------------------

  private static BakedLayer valtima;

  /// <summary>VALtima's real file as a layer (spec 2.7), read once; null (and the test says so) when it is not on this machine.</summary>
  internal static BakedLayer Valtima(string test)
  {
    if (valtima != null)
      return valtima;
    if (!Tests.NeedValtima(test))
      return null;
    var bytes = Tests.Valtima();
    return valtima = BakedLayer.Read(bytes, bytes.Length, ZoneRange.Format);
  }

  /// <summary>The same file with another revision (the header's u32 at byte 8, and the CRC): a layer that differs from the first in its bytes and its id
  /// and nowhere else.</summary>
  internal static BakedLayer WithRevision(BakedLayer layer, uint revision)
  {
    var bytes = (byte[])layer.Bytes.Clone();
    BitConverter.GetBytes(revision).CopyTo(bytes, 8);
    BitConverter.GetBytes(BakedFormat.Crc32(bytes, 0, layer.Length - 4)).CopyTo(bytes, layer.Length - 4);
    return BakedLayer.Read(bytes, layer.Length, ZoneRange.Format);
  }

  // ---- the store -----------------------------------------------------------------------------------------------------------------

  /// <summary>Makes a layer current for the code that reads the store, and puts the store back as it was when the result is disposed. No subscriber is
  /// called: the store's event is cleared for the time (the tests that want to hear it subscribe themselves after this).</summary>
  internal static IDisposable Store(BakedLayer layer)
  {
    var before = BakedLayerStore.Current;
    BakedLayerStore.ResetForTests();
    BakedLayerStore.Set(layer, null);
    return new Restore(() =>
    {
      BakedLayerStore.ResetForTests();
      if (before != null)
        BakedLayerStore.Set(before, null);
    });
  }

  internal sealed class Restore(Action undo) : IDisposable
  {
    private bool done;

    public void Dispose()
    {
      if (done)
        return;
      done = true;
      undo();
    }
  }

  // ---- the game's objects, without the game ----------------------------------------------------------------------------------------

  internal static T Make<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

  internal static FieldInfo Field(Type type, string name) =>
    type.GetField(name, Any | BindingFlags.FlattenHierarchy) ?? throw new MissingFieldException(type.Name, name);

  internal static void Set(object target, string name, object value) => Field(target.GetType(), name).SetValue(target, value);

  internal static void SetStatic(Type type, string name, object value) => Field(type, name).SetValue(null, value);

  internal static T Get<T>(object target, string name) => (T)Field(target.GetType(), name).GetValue(target);

  internal static uint ZdoCounter;

  /// <summary>A ZDO at a place, made without the engine (the constructor of ZDO calls into Unity).</summary>
  internal static ZDO Zdo(float x, float z, int prefab = 0)
  {
    var zdo = Make<ZDO>();
    zdo.m_uid = new ZDOID(1000L, ++ZdoCounter);
    Set(zdo, "m_position", new Vector3(x, 30f, z));
    zdo.Persistent = true;
    if (prefab != 0)
      Set(zdo, "m_prefab", prefab);
    return zdo;
  }

  /// <summary>A ZDOMan with a sector array of this width (and no other state): what the zone lookups read.</summary>
  internal static ZDOMan Man(int width)
  {
    var man = Make<ZDOMan>();
    Set(man, "m_objectsBySector", new List<ZDO>[width * width]);
    Set(man, "m_portalObjects", new Dictionary<ZoneSystem.SectorIndex, List<ZDO>>());
    return man;
  }

  // ---- sector schemes, stood in without patching the game --------------------------------------------------------------------------

  /// <summary>The game's own scheme: 512 x 512 sectors, zones -256..255; every zone beyond shares sector 0.</summary>
  internal static ZoneSystem.SectorIndex Vanilla(Vector2s zone)
  {
    uint x = (uint)(zone.x + 256), y = (uint)(zone.y + 256);
    return x >= 512 || y >= 512 ? default : new ZoneSystem.SectorIndex { Sector = y * 512 + x };
  }

  /// <summary>A scheme of this half width: zones -half..half-1 have a sector each (width 2 * half), every zone beyond shares sector 0. (BC10's wide sectors
  /// are half = 1024; the Director's x16 scheme for worlds beyond 65.4 km has a wider array, and the same rule.)</summary>
  internal static Func<Vector2s, ZoneSystem.SectorIndex> Scheme(int half) => zone =>
  {
    uint x = (uint)(zone.x + half), y = (uint)(zone.y + half), width = (uint)(2 * half);
    return x >= width || y >= width ? default : new ZoneSystem.SectorIndex { Sector = y * width + x };
  };

  // ---- a synthetic layer -------------------------------------------------------------------------------------------------------

  /// <summary>A zone's ground that compresses well and differs from zone to zone: a slope with a step, weight 0 outside a core and 255 inside it.</summary>
  internal static ZoneGround SyntheticGround(int zx, int zz)
  {
    var heights = new short[BakedFormat.GroundVertices];
    var weights = new byte[BakedFormat.GroundVertices];
    for (int iz = 0; iz < BakedFormat.GroundSide; iz++)
      for (int ix = 0; ix < BakedFormat.GroundSide; ix++)
      {
        int i = iz * BakedFormat.GroundSide + ix;
        heights[i] = (short)(((ix + iz) * 3 + (zx * 7 + zz * 13) % 50) % 1000);
        int d = Math.Max(Math.Abs(ix - 32), Math.Abs(iz - 32));
        weights[i] = d < 20 ? (byte)255 : d < 28 ? (byte)(255 - (d - 20) * 31) : (byte)0;
      }
    return new ZoneGround(40f + (zx + zz) % 9, heights, weights);
  }

  /// <summary>A layer of <paramref name="count"/> zones with ground only (a road everywhere), the zones in a square around (0, 0) up to a range.</summary>
  internal static BakedLayer GroundLayer(int count, ZoneRange range)
  {
    var edit = LayerEdit.New("test (ground)", range);
    int side = (int)Math.Ceiling(Math.Sqrt(count));
    int made = 0;
    for (int dz = 0; dz < side && made < count; dz++)
      for (int dx = 0; dx < side && made < count; dx++, made++)
      {
        int zx = dx - side / 2, zz = dz - side / 2;
        edit.SetSections(new ZoneKey(zx, zz), new ZoneSections { Ground = SyntheticGround(zx, zz) });
      }
    return edit.Build().Layer;
  }
}
