// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4).

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace BetterWorlds.Bakes;

// The read-only API of the baked layer for other mods (spec 11.3). Everything is backed by the layer this machine holds (BakedLayerStore);
// with no layer, the answers are those of a world without one.
public static class BakedPlacements
{
  public static bool HasLayer => BakedLayerStore.Current != null;

  // The current layer's revision; 0 without one.
  public static int Revision => (int)(BakedLayerStore.Current?.Revision ?? 0);

  // After a new layer is current.
  public static event Action? LayerChanged;

  // After every key of a piece the server seeded is written: (zdo, the instance that exists while it is seeded or null, source, id), on
  // the machine that runs the world. A host in Full mode makes the instance; the seeding instance is also ZNetScene.FindInstance(zdo).
  public static event Action<ZDO, GameObject?, int, uint>? LiveSeeded;

  // After a bake is done, and after an unbake or an undo.
  public static event Action<BakeInfo>? Baked;
  public static event Action<BakeInfo>? Unbaked;

  internal static void RaiseLayerChanged() => BakedApi.Each(LayerChanged, handler => handler());
  internal static void RaiseLiveSeeded(ZDO zdo, GameObject? instance, int source, uint id) => BakedApi.Each(LiveSeeded, handler => handler(zdo, instance, source, id));
  internal static void RaiseBaked(BakeInfo info) => BakedApi.Each(Baked, handler => handler(info));
  internal static void RaiseUnbaked(BakeInfo info) => BakedApi.Each(Unbaked, handler => handler(info));

  // The registry of the current layer: what was baked, unbaked, loaded and dropped, in order.
  public static IReadOnlyList<BakeInfo> Operations =>
    BakedLayerStore.Current?.Registry.Operations.Select(BakeInfo.Of).ToList() ?? (IReadOnlyList<BakeInfo>)Array.Empty<BakeInfo>();

  // The records of a zone, with their prefab, role, place, id, source and tags. False when the layer has none there.
  public static bool TryGetZone(int zx, int zz, out IReadOnlyList<BakedRecord> records)
  {
    records = Array.Empty<BakedRecord>();
    var layer = BakedLayerStore.Current;
    if (layer == null || !layer.TryGetZoneRow(zx, zz, out var row) || row.Placements == 0)
      return false;
    var data = layer.Decode(row);
    var list = new List<BakedRecord>(data.Count);
    var resolved = new Dictionary<int, (string Prefab, Vector3 Anchor, IReadOnlyDictionary<string, object> Tags)>();
    for (int k = 0; k < data.Count; k++)
    {
      var record = data.Record(k);
      if (!resolved.TryGetValue(record.Palette, out var entry))
      {
        var palette = layer.Palette[record.Palette];
        var candidate = Resolve(palette);
        entry = (candidate.Name, candidate.Anchor, TagsOf(palette));
        resolved[record.Palette] = entry;
      }
      var rotation = record.Rotation;
      var scale = record.Scale;
      var point = record.Position;
      var pivot = point - rotation * Vector3.Scale(scale, entry.Anchor);
      list.Add(new BakedRecord(entry.Prefab, layer.Palette[record.Palette].Role, point, pivot, rotation, scale, record.HasId, record.Id, record.SourceNumber, entry.Tags));
    }
    records = list;
    return true;
  }

  // The first candidate the game has (the game's prefab table is asked when it exists), else the entry's first.
  private static Candidate Resolve(PaletteEntry entry)
  {
    var scene = ZNetScene.instance;
    if (scene != null)
      foreach (var candidate in entry.Candidates)
        if (scene.GetPrefab(candidate.Name.GetStableHashCode()) != null)
          return candidate;
    return entry.Candidates[0];
  }

  private static IReadOnlyDictionary<string, object> TagsOf(PaletteEntry entry)
  {
    var tags = new Dictionary<string, object>();
    foreach (var tag in entry.Tags)
      tags[tag.Key] = tag.Type switch
      {
        TagType.Bool => tag.Bool,
        TagType.Int => tag.Number,
        TagType.Float => tag.Float,
        _ => tag.Text,
      };
    return tags;
  }

  // The ground at a point with the layer's ground: the game's own height answer, which every machine gives the same once the layer's
  // ground is in its GetBiomeHeight (BakedGround). 0 where there is no world.
  public static float GroundHeight(float x, float z) => WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(x, z) : 0f;

  // The highest baked collider top at or below fromY on the vertical line through (x, z), from the layer's data (collision Boxes and
  // Trunk; a record whose collision is the prefab's own has no data here). Any machine.
  public static bool SurfaceHeight(float x, float z, float fromY, out float y)
  {
    y = 0f;
    var layer = BakedLayerStore.Current;
    if (layer == null)
      return false;
    double best = double.NegativeInfinity;
    var centre = ZoneKey.OfPoint(x, z);
    // A collider can reach over a zone's edge, so the zones around are asked too.
    for (int dz = -1; dz <= 1; dz++)
      for (int dx = -1; dx <= 1; dx++)
      {
        if (!layer.TryGetZoneRow(centre.X + dx, centre.Z + dz, out var row) || row.Placements == 0)
          continue;
        foreach (var top in SurfaceTops(layer, row, x, z, fromY))
          if (top > best)
            best = top;
      }
    if (double.IsNegativeInfinity(best))
      return false;
    y = (float)best;
    return true;
  }

  // The tops of the colliders of one zone's records on the vertical line through (x, z), at or below fromY.
  internal static IEnumerable<double> SurfaceTops(BakedLayer layer, ZoneRow row, double x, double z, double fromY)
  {
    var data = layer.Decode(row);
    for (int k = 0; k < data.Count; k++)
    {
      var palette = layer.Palette[data.Palette[k]];
      if (palette.Collision != BakedCollision.Boxes && palette.Collision != BakedCollision.Trunk)
        continue;
      // A cheap test first: nothing farther from the record's point than its colliders can reach (the entry's reach, times the largest scale)
      // is on the line. A box can be longer than a zone's 12 m: a wall scaled up reaches far.
      double px = data.WorldX(k), pz = data.WorldZ(k);
      double reach = palette.ColliderReach;
      if ((data.Flags[k] & RecordFlags.Scale) != 0)
      {
        var s = data.Record(k).Scale;
        reach *= Math.Max(1.0, Math.Max(s.x, Math.Max(s.y, s.z)));
      }
      if (Math.Abs(px - x) > reach || Math.Abs(pz - z) > reach)
        continue;
      var record = data.Record(k);
      var rotation = record.Rotation;
      var scale = record.Scale;
      var point = new Vector3((float)px, (float)data.WorldY(k), (float)pz);
      var anchor = palette.Candidates[0].Anchor;
      if (palette.Collision == BakedCollision.Trunk)
      {
        // A tree's trunk: 0.6 m across and 3 m up from its foot, whatever the tree's size and turn (VALtima's town pack makes it so, and so does the
        // client's collider). The foot is the piece's pivot: the point less the first candidate's anchor, turned and scaled.
        var foot = point - rotation * Vector3.Scale(scale, anchor);
        if (BoxTop(foot, new Vector3(0f, 1.5f, 0f), new Vector3(0.6f, 3f, 0.6f), new Quaternion(0f, 0f, 0f, 1f), Vector3.one, x, z, fromY, out double trunk))
          yield return trunk;
        continue;
      }
      foreach (var box in palette.Boxes)
        if (BoxTop(point, box.Centre - anchor, box.Size, rotation, scale, x, z, fromY, out double top))
          yield return top;
    }
  }

  // The top, at or below fromY, of an oriented box on the vertical line through (x, z). The box's centre is `offset` from the record's
  // point in the prefab's frame (turned and scaled with the record), and `size` is its size there.
  private static bool BoxTop(Vector3 point, Vector3 offset, Vector3 size, Quaternion rotation, Vector3 scale, double x, double z, double fromY, out double top)
  {
    top = 0;
    var centre = point + rotation * Vector3.Scale(scale, offset);
    double hx = Math.Abs(size.x * scale.x) / 2.0, hy = Math.Abs(size.y * scale.y) / 2.0, hz = Math.Abs(size.z * scale.z) / 2.0;
    // The line in the box's frame: a + y * d (y is the world height).
    double qx = -rotation.x, qy = -rotation.y, qz = -rotation.z, qw = rotation.w;
    var a = Rotate(qx, qy, qz, qw, x - centre.x, -(double)centre.y, z - centre.z);
    var d = Rotate(qx, qy, qz, qw, 0.0, 1.0, 0.0);
    double lo = double.NegativeInfinity, hi = double.PositiveInfinity;
    var half = new[] { hx, hy, hz };
    for (int i = 0; i < 3; i++)
    {
      if (Math.Abs(d[i]) < 1e-9)
      {
        if (Math.Abs(a[i]) > half[i])
          return false;
        continue;
      }
      double t0 = (-half[i] - a[i]) / d[i], t1 = (half[i] - a[i]) / d[i];
      if (t0 > t1)
      {
        double swap = t0;
        t0 = t1;
        t1 = swap;
      }
      lo = Math.Max(lo, t0);
      hi = Math.Min(hi, t1);
    }
    if (lo > hi || hi > fromY + 1e-4)
      return false;
    top = hi;
    return true;
  }

  // v rotated by the unit quaternion (qx, qy, qz, qw).
  private static double[] Rotate(double qx, double qy, double qz, double qw, double vx, double vy, double vz)
  {
    double tx = 2 * (qy * vz - qz * vy), ty = 2 * (qz * vx - qx * vz), tz = 2 * (qx * vy - qy * vx);
    return new[]
    {
      vx + qw * tx + (qy * tz - qz * ty),
      vy + qw * ty + (qz * tx - qx * tz),
      vz + qw * tz + (qx * ty - qy * tx),
    };
  }

  // Whether a point is inside a zone with flag 16 (no vegetation) or in a set cell of the zone's effective mask (the file's mask joined with
  // 4 m round every in-game record's footprint). The answer comes from FootprintProbe: the server half (BakedVegetation) installs its own, which
  // knows the in-game records; until it does, the file's mask and flag 16 answer, which is the whole truth for a compiler's layer.
  public static bool IsFootprint(float x, float z) => FootprintProbe(x, z);

  // The seam for the effective mask (see IsFootprint). Set once at startup by BakedVegetation; any thread may call it.
  internal static Func<float, float, bool> FootprintProbe = FileFootprint;

  internal static bool FileFootprint(float x, float z)
  {
    var layer = BakedLayerStore.Current;
    if (layer == null)
      return false;
    var zone = ZoneKey.OfPoint(x, z);
    if (!layer.TryGetZoneRow(zone, out var row))
      return false;
    return row.NoVegetation || row.MaskCovers(x - zone.OriginX, z - zone.OriginZ);
  }

  // ---- BetterWorlds additions (read only, for the roads design and the Studio) ------------------------------------------------------

  // The SHA-256 (64 lower-case hex digits) of the current layer's bytes, which is also the delivery blob's id; "" without a layer.
  public static string LayerId => BakedLayerStore.Current?.Id ?? "";

  // The zone's paint: 64 x 64 cells of 1 m from the south-west corner, row 0 south; 0 none, 1 dirt, 2 paved, 3 cultivated. False when the
  // zone has none. A new array each call.
  public static bool TryGetPaint(int zx, int zz, out byte[] cells64x64)
  {
    cells64x64 = Array.Empty<byte>();
    var layer = BakedLayerStore.Current;
    if (layer == null || !layer.TryGetZoneRow(zx, zz, out var row) || !row.HasPaint)
      return false;
    var paint = layer.Decode(row).Paint;
    if (paint == null)
      return false;
    cells64x64 = (byte[])paint.Clone();
    return true;
  }

  // The zone's clear mask: 32 bytes, 16 x 16 cells of 4 m (cell (row, col) is bit row * 16 + col); a set bit grows no vegetation. False when the
  // zone has none.
  public static bool TryGetClearMask(int zx, int zz, out byte[] mask32)
  {
    mask32 = Array.Empty<byte>();
    var layer = BakedLayerStore.Current;
    if (layer == null || !layer.TryGetZoneRow(zx, zz, out var row) || row.ClearMask == null)
      return false;
    mask32 = (byte[])row.ClearMask.Clone();
    return true;
  }

  // The zone's paint cells, SHARED: the same array for the layer that is current, never to be written to; null when the zone has none. Safe on any thread (the terrain builder's too).
  public static byte[]? GetPaintShared(int zx, int zz) => BakedPaint.ReadShared(zx, zz);

  // "revision 7, 682,000 records in 1,354 zones": the line the Utilities tab shows after 'World baked layer: '. Empty without a layer. Read by the Director through reflection.
  public static string StatusLine
  {
    get
    {
      var layer = BakedLayerStore.Current;
      if (layer == null)
        return BakedStorage.Problem.Length > 0 ? "not loaded: " + BakedStorage.Problem : "";
      return string.Format(System.Globalization.CultureInfo.InvariantCulture, "revision {0}, {1:N0} records in {2:N0} zones", layer.Revision, layer.Placements, layer.Zones.Count);
    }
  }

  // The state of the layer for the Live Bridge (GET /api/bake): any object with public members, serialised as it is on the listener thread, so it reads one immutable snapshot.
  public static BakedLayerInfo Info()
  {
    var layer = BakedLayerStore.Current;
    var info = new BakedLayerInfo { Problem = BakedStorage.Problem, Disabled = BakedInert.Reason ?? "" };
    if (layer == null)
      return info;
    info.HasLayer = true;
    info.Revision = layer.Revision;
    info.Records = layer.Placements;
    info.Zones = layer.Zones.Count;
    info.Producer = layer.Producer;
    info.Bytes = layer.Length;
    info.Id = layer.Id;
    info.Sources = layer.RecordsBySource().ToDictionary(p => p.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), p => p.Value);
    info.ZonesOutsideWorld = BakedStorage.ZonesOutsideWorld;
    return info;
  }

  // The lasting id and the source of a seeded piece; 0 when it has none.
  public static uint BakeIdOf(ZDO zdo) => zdo == null ? 0u : unchecked((uint)zdo.GetInt(BakedKeys.Id, 0));
  public static int SourceOf(ZDO zdo) => zdo == null ? 0 : zdo.GetInt(BakedKeys.Src, 0);
}

// What GET /api/bake and the Studio show of the layer.
public sealed class BakedLayerInfo
{
  public bool HasLayer { get; set; }
  public long Revision { get; set; }
  public long Records { get; set; }
  public int Zones { get; set; }
  public string Producer { get; set; } = "";
  public long Bytes { get; set; }
  // The SHA-256 (hex) of the layer's bytes.
  public string Id { get; set; } = "";
  // Records by source: "0" is the compiler's file, the others are in-game bakes.
  public Dictionary<string, long> Sources { get; set; } = new();
  // Why the world runs without a layer although a file is there ("" for none).
  public string Problem { get; set; } = "";
  // Why the plugin is switched off on this game build ("" while it works).
  public string Disabled { get; set; } = "";
  public int ZonesOutsideWorld { get; set; }
}
