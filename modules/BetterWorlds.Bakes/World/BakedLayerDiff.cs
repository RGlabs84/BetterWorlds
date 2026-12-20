// New for BetterWorlds (P2: what differs between two layers; design 3.4).

using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterWorlds.Bakes;

// Pure comparisons of two layer snapshots: which zones a swap must rebuild, and which of them change the terrain.
internal static class BakedLayerDiff
{
  /// <summary>
  /// The zones whose look differs between two layers: new, gone, or with another block. Null when everything must be taken as changed (there was no
  /// layer, or the palette differs, so that the same block bytes may mean other pieces). By (z, x), as LayerEdit.Build returns them.
  /// </summary>
  public static ZoneKey[]? ChangedZones(BakedLayer? old, BakedLayer? next)
  {
    if (old == null || next == null)
      return null;
    if (!SamePalette(old, next))
      return null;
    var changed = new List<ZoneKey>();
    foreach (var row in next.Zones)
    {
      if (!old.TryGetZoneRow(row.Key, out var was))
      {
        changed.Add(row.Key);
        continue;
      }
      if (was.Length != row.Length || was.Flags != row.Flags || was.Placements != row.Placements || was.Live != row.Live
          || !SameBytes(old.Bytes, was.Offset, next.Bytes, row.Offset, row.Length))
        changed.Add(row.Key);
    }
    foreach (var row in old.Zones)
      if (!next.Has(row.Key))
        changed.Add(row.Key);
    changed.Sort();
    return changed.ToArray();
  }

  /// <summary>
  /// Of the changed zones, those whose ground or paint differs, so that the terrain they stand on has to be built again (the ground changes the height, the
  /// paint cuts the grass). <paramref name="changed"/> null means all zones of either layer. Decodes the zones with ground or paint on either side.
  /// </summary>
  public static List<ZoneKey> TerrainZones(BakedLayer? old, BakedLayer? next, ZoneKey[]? changed)
  {
    var ground = new List<ZoneKey>();
    var paint = new List<ZoneKey>();
    Compare(old, next, changed, ground, paint);
    var all = new HashSet<ZoneKey>(ground);
    all.UnionWith(paint);
    var result = all.ToList();
    result.Sort();
    return result;
  }

  /// <summary>The zones whose ground differs (the height of the terrain changes). See <see cref="TerrainZones"/>.</summary>
  public static List<ZoneKey> GroundZones(BakedLayer? old, BakedLayer? next, ZoneKey[]? changed)
  {
    var ground = new List<ZoneKey>();
    Compare(old, next, changed, ground, null);
    ground.Sort();
    return ground;
  }

  /// <summary>The zones whose paint differs (the grass on the terrain changes). See <see cref="TerrainZones"/>.</summary>
  public static List<ZoneKey> PaintZones(BakedLayer? old, BakedLayer? next, ZoneKey[]? changed)
  {
    var paint = new List<ZoneKey>();
    Compare(old, next, changed, null, paint);
    paint.Sort();
    return paint;
  }

  private static void Compare(BakedLayer? old, BakedLayer? next, ZoneKey[]? changed, List<ZoneKey>? ground, List<ZoneKey>? paint)
  {
    var candidates = new HashSet<ZoneKey>();
    if (changed != null)
    {
      foreach (var zone in changed)
        candidates.Add(zone);
    }
    else
    {
      if (old != null)
        foreach (var row in old.Zones)
          candidates.Add(row.Key);
      if (next != null)
        foreach (var row in next.Zones)
          candidates.Add(row.Key);
    }
    foreach (var zone in candidates)
    {
      ZoneRow was = default, now = default;
      bool hadRow = old != null && old.TryGetZoneRow(zone, out was);
      bool hasRow = next != null && next.TryGetZoneRow(zone, out now);
      bool wasGround = hadRow && was.HasGround, nowGround = hasRow && now.HasGround;
      bool wasPaint = hadRow && was.HasPaint, nowPaint = hasRow && now.HasPaint;
      bool needGround = ground != null && (wasGround || nowGround), needPaint = paint != null && (wasPaint || nowPaint);
      if (!needGround && !needPaint)
        continue;
      // A section on one side only is a difference without decoding; both sides have it: the cells are compared.
      bool groundDiffers = needGround && wasGround != nowGround;
      bool paintDiffers = needPaint && wasPaint != nowPaint;
      if ((needGround && !groundDiffers) || (needPaint && !paintDiffers))
      {
        var dataOld = hadRow ? old!.Decode(was) : null;
        var dataNew = hasRow ? next!.Decode(now) : null;
        if (needGround && !groundDiffers)
          groundDiffers = !SameGround(dataOld?.Ground, dataNew?.Ground);
        if (needPaint && !paintDiffers)
          paintDiffers = !SameBytes(dataOld?.Paint, dataNew?.Paint);
      }
      if (groundDiffers)
        ground!.Add(zone);
      if (paintDiffers)
        paint!.Add(zone);
    }
  }

  private static bool SamePalette(BakedLayer a, BakedLayer b)
  {
    if (a.Palette.Count != b.Palette.Count)
      return false;
    for (int i = 0; i < a.Palette.Count; i++)
      if (!a.Palette[i].Equals(b.Palette[i]))
        return false;
    return true;
  }

  private static bool SameGround(ZoneGround? a, ZoneGround? b)
  {
    if (a == null || b == null)
      return a == null && b == null;
    if (a.Base != b.Base)
      return false;
    for (int i = 0; i < a.Heights.Length; i++)
      if (a.Heights[i] != b.Heights[i] || a.Weights[i] != b.Weights[i])
        return false;
    return true;
  }

  private static bool SameBytes(byte[]? a, byte[]? b)
  {
    if (a == null || b == null)
      return a == null && b == null;
    return a.AsSpan().SequenceEqual(b);
  }

  private static bool SameBytes(byte[] a, int aAt, byte[] b, int bAt, int count) =>
    a.AsSpan(aAt, count).SequenceEqual(b.AsSpan(bAt, count));
}
