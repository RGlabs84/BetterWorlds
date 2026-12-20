// Derived from Better Continents 10 (LGPL-2.1): the paint codes and the 1 m cell convention of BakedPaint.cs. The mechanism is new for BetterWorlds (ROADS-DESIGN 3.3.1):
// BC10 pushed each zone's paint into the heightmap's base mask when the terrain asked (Tick, Offer, Repaint); here the layer is a source in the Director's GroundPaint registry,
// which reads the paint WHEN THE TERRAIN IS BUILT, on the builder thread, so a terrain cannot be built before its paint arrives.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Bakes;

// The layer's paint (a zone's 64 x 64 cells of 1 m: 0 none, 1 dirt, 2 paved, 3 cultivated) is a ground paint source of order GroundPaint.OrderLayer (300): it replaces a road's and a
// lake bed's wherever it paints. It is registered while the current layer has any paint and unregistered when it has none, on the server and the client alike (a dedicated server's
// Heightmap.IsCleared must agree with the players'). The roads agent owns the rest of the ground (the Director's Core/Ground); this file is only the layer's source.
internal static class BakedPaint
{
  // The one source (an object of its own so that Register/Unregister are by reference).
  private static readonly CellPaintSource Source = new("baked layer", GroundPaint.OrderLayer, ReadShared);

  private static bool installed;
  private static bool registered;
  private static PaintCache? cache;

  /// <summary>Whether the source is registered with the Director's registry now.</summary>
  internal static bool Registered => registered;

  /// <summary>How many zones of the current layer have a paint section (for `stats`).</summary>
  internal static int ZonesPainted
  {
    get
    {
      var layer = BakedLayerStore.Current;
      return layer == null ? 0 : layer.Zones.Count(z => z.HasPaint);
    }
  }

  /// <summary>OnDirectorAwake: follows the store.</summary>
  internal static void Install()
  {
    if (installed)
      return;
    installed = true;
    BakedLayerStore.Changed += OnLayerChanged;
  }

  // A new layer is current (or none): drop what was cached, register or unregister the source, and tell the Director which zones' paint differs so that it builds
  // their loaded terrain again (a paint taken away is simply absent from the new build). Main thread.
  private static void OnLayerChanged(BakedLayer? old, BakedLayer? next, ZoneKey[]? changed)
  {
    Volatile.Write(ref cache, null);
    bool wants = next != null && next.Zones.Any(z => z.HasPaint);
    bool was = registered;
    if (wants && !registered)
    {
      GroundPaint.Register(Source);
      registered = true;
    }
    else if (!wants && registered)
    {
      GroundPaint.Unregister(Source);
      registered = false;
    }
    if (!was && !wants)
      return;
    List<ZoneKey> zones;
    try
    {
      zones = BakedLayerDiff.PaintZones(old, next, changed);
    }
    catch (Exception e)
    {
      BakedLog.Warn("Baked placements: comparing the paint of the new layer failed (" + e.GetBaseException().Message + "); every zone's terrain is built again.");
      GroundPaint.Changed(Source, null);
      return;
    }
    if (zones.Count > 0 || was != wants)
      GroundPaint.Changed(Source, zones.Select(z => z.ToVector2s()).ToList());
  }

  /// <summary>
  /// The zone's paint cells, SHARED: the same array every time for the layer that is current, never to be written to. Null when the zone has no paint (or only zeros). Safe on any thread,
  /// including the terrain builder's and the minimap's; a short lock for a bounded cache that never covers a decode; never throws.
  /// </summary>
  internal static byte[]? ReadShared(int zx, int zz)
  {
    try
    {
      var layer = BakedLayerStore.Current;
      if (layer == null || !layer.TryGetZoneRow(zx, zz, out var row) || !row.HasPaint)
        return null;
      return CacheFor(layer).Get(row);
    }
    catch (Exception)
    {
      return null;
    }
  }

  private static PaintCache CacheFor(BakedLayer layer)
  {
    while (true)
    {
      var c = Volatile.Read(ref cache);
      if (c != null && ReferenceEquals(c.Layer, layer))
        return c;
      var made = new PaintCache(layer);
      if (ReferenceEquals(Interlocked.CompareExchange(ref cache, made, c), c))
        return made;
    }
  }

  // A bounded least-recently-used cache of decoded paint arrays for one layer snapshot: 512 zones are about 2 MB.
  internal sealed class PaintCache
  {
    internal const int Capacity = 512;
    private static readonly byte[] Nothing = Array.Empty<byte>();

    internal readonly BakedLayer Layer;
    private readonly object gate = new();
    private readonly Dictionary<ZoneKey, LinkedListNode<KeyValuePair<ZoneKey, byte[]>>> index = new();
    private readonly LinkedList<KeyValuePair<ZoneKey, byte[]>> order = new();

    internal PaintCache(BakedLayer layer)
    {
      Layer = layer;
    }

    internal int Count
    {
      get
      {
        lock (gate)
          return index.Count;
      }
    }

    internal byte[]? Get(ZoneRow row)
    {
      lock (gate)
      {
        if (index.TryGetValue(row.Key, out var node))
        {
          if (!ReferenceEquals(node, order.First))
          {
            order.Remove(node);
            order.AddFirst(node);
          }
          return node.Value.Value.Length == 0 ? null : node.Value.Value;
        }
      }
      // Decoded outside the lock: another thread may decode the same zone, and one result is kept.
      byte[]? paint = Layer.Decode(row).Paint;
      byte[] value = paint == null || paint.Length != BakedFormat.PaintCells || !AnyPaint(paint) ? Nothing : paint;
      lock (gate)
      {
        if (index.TryGetValue(row.Key, out var node))
          return node.Value.Value.Length == 0 ? null : node.Value.Value;
        index[row.Key] = order.AddFirst(new KeyValuePair<ZoneKey, byte[]>(row.Key, value));
        while (index.Count > Capacity)
        {
          var last = order.Last!;
          index.Remove(last.Value.Key);
          order.RemoveLast();
        }
      }
      return value.Length == 0 ? null : value;
    }

    private static bool AnyPaint(byte[] cells)
    {
      for (int i = 0; i < cells.Length; i++)
        if (cells[i] != 0)
          return true;
      return false;
    }
  }

  // For the offline suite: subscribe again after the store's subscribers were cleared.
  internal static void InstallForTests()
  {
    installed = false;
    Install();
  }

  // For the offline suite: forget the registration state without touching the registry.
  internal static void ResetForTests()
  {
    Volatile.Write(ref cache, null);
    if (registered)
      GroundPaint.Unregister(Source);
    registered = false;
  }

  internal static IGroundPaintSource TheSource => Source;
}
