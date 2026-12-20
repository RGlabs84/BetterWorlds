// New for BetterWorlds (P2/P11). The layer's paint as a ground paint source of the Director's registry (Paint/BakedPaint.cs), replacing Better Continents' BakedPaint (Tick, Offer, Repaint),
// whose class of bug ("a terrain built before its paint arrived is bare") the registry removes: the paint is read when the terrain is built.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BetterWorlds.Bakes;
using BetterWorlds.Director.Core;

namespace BakesHarness;

internal static partial class Tests
{
  private static BakedLayer PaintLayer(int variant, int zones = 3)
  {
    var edit = LayerEdit.New("paint " + variant);
    edit.PaletteIndexFor(FxWall());
    for (int i = 0; i < zones; i++)
    {
      var cells = new byte[4096];
      for (int c = 0; c < cells.Length; c++)
        cells[c] = (byte)((c + i + variant) % 4);
      edit.SetSections(new ZoneKey(i, 0), new ZoneSections { Paint = cells });
    }
    // A zone whose paint is all zeros, one with only a mask, and one with records.
    edit.SetSections(new ZoneKey(10, 0), new ZoneSections { Paint = new byte[4096] });
    edit.SetSections(new ZoneKey(11, 0), new ZoneSections { Mask = MaskOf(1) });
    edit.AddRecords([ZoneRecord.CreateYaw(0, 12 * 64.0, 31, 0, 90)], 3f);
    return edit.Build().Layer;
  }

  private static void PaintSharedTest()
  {
    Section("paint: the shared read for the terrain builder's thread");
    BakedLayerStore.ResetForTests();
    BakedPaint.ResetForTests();
    C(BakedPaint.ReadShared(0, 0) == null && BakedPlacements.GetPaintShared(0, 0) == null, "without a layer there is no paint");
    var layer = PaintLayer(0);
    BakedLayerStore.Set(layer, null);
    var p0 = BakedPaint.ReadShared(0, 0);
    C(p0 != null && p0.Length == 4096 && p0[0] == 0 && p0[1] == 1 && p0[2] == 2 && p0[3] == 3, "a zone with paint gives its 64 x 64 cells");
    C(ReferenceEquals(p0, BakedPaint.ReadShared(0, 0)) && ReferenceEquals(p0, BakedPlacements.GetPaintShared(0, 0)), "and the same array every time (shared, read only)");
    C(BakedPaint.ReadShared(1, 0)[0] == 1 && BakedPaint.ReadShared(2, 0)[0] == 2, "each zone its own");
    C(BakedPaint.ReadShared(10, 0) == null, "a zone whose paint is all zeros has none to give");
    C(BakedPaint.ReadShared(11, 0) == null && BakedPaint.ReadShared(12, 0) == null && BakedPaint.ReadShared(500, 500) == null, "a zone with only a mask, one with only records and one that is not there: none");
    C(BakedPlacements.TryGetPaint(0, 0, out var copy) && copy.SequenceEqual(p0) && !ReferenceEquals(copy, p0), "TryGetPaint still gives a copy, for the Studio");
    // A new layer: the old cache is dropped.
    var layer2 = PaintLayer(1);
    BakedLayerStore.Set(layer2, null);
    var q0 = BakedPaint.ReadShared(0, 0);
    C(!ReferenceEquals(p0, q0) && q0[0] == 1, "another layer is another array, with its own cells");

    // Bounded: 700 painted zones keep at most 512 in the cache.
    var edit = LayerEdit.New("many");
    var cellsOf = new byte[4096];
    Array.Fill(cellsOf, (byte)2);
    for (int i = 0; i < 700; i++)
      edit.SetSections(new ZoneKey(i - 350, 3), new ZoneSections { Paint = cellsOf });
    var big = edit.Build().Layer;
    BakedLayerStore.Set(big, null);
    int wrong = 0;
    for (int i = 0; i < 700; i++)
      if (BakedPaint.ReadShared(i - 350, 3)?[0] != 2)
        wrong++;
    C(wrong == 0, "all 700 painted zones read back (" + wrong + " wrong)");
    var cacheField = typeof(BakedPaint).GetField("cache", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
    var cache = (BakedPaint.PaintCache)cacheField.GetValue(null);
    C(cache.Count == BakedPaint.PaintCache.Capacity, $"the cache holds {cache.Count} zones, the most it is allowed ({BakedPaint.PaintCache.Capacity})");

    // Many threads, as the terrain builder and the minimap workers do.
    var failures = 0;
    BakedLayerStore.Set(big, null);
    var threads = Enumerable.Range(0, 8).Select(t => new Thread(() =>
    {
      var r = new Lcg((ulong)(300 + t));
      for (int i = 0; i < 3000; i++)
      {
        int zone = r.Int(720) - 360;
        var cells = BakedPaint.ReadShared(zone, 3);
        bool expected = zone >= -350 && zone < 350;
        if (expected != (cells != null) || (cells != null && cells[17] != 2))
          Interlocked.Increment(ref failures);
      }
    })).ToList();
    threads.ForEach(t => t.Start());
    threads.ForEach(t => t.Join());
    C(failures == 0, $"eight threads reading 24,000 times agree with the layer ({failures} wrong)");

    // And while the layer is swapped under them: no exception, and an answer is always one layer's (an array of 4,096 cells or none).
    var errors = new List<string>();
    var stop = false;
    var readers = Enumerable.Range(0, 4).Select(t => new Thread(() =>
    {
      var r = new Lcg((ulong)(500 + t));
      try
      {
        while (!Volatile.Read(ref stop))
        {
          var cells = BakedPaint.ReadShared(r.Int(20) - 5, r.Int(5) == 0 ? 0 : 3);
          if (cells != null && cells.Length != 4096)
            lock (errors) errors.Add("an array of " + cells.Length);
        }
      }
      catch (Exception e)
      {
        lock (errors) errors.Add(e.GetType().Name + ": " + e.Message);
      }
    })).ToList();
    readers.ForEach(t => t.Start());
    for (int i = 0; i < 300; i++)
      BakedLayerStore.Set(i % 2 == 0 ? big : layer2, null);
    Volatile.Write(ref stop, true);
    readers.ForEach(t => t.Join());
    C(errors.Count == 0, "readers while the layer is swapped 300 times throw nothing and never see a partial array: " + string.Join("; ", errors.Take(3)));
  }

  private static void PaintSourceTest()
  {
    Section("paint: the layer is a ground paint source while it has paint");
    BakedLayerStore.ResetForTests();
    BakedPaint.ResetForTests();
    BakedPaint.InstallForTests();
    var announced = new List<(string Source, int Zones)>();
    Action<IGroundPaintSource, IReadOnlyList<Vector2s>> handler = (source, zones) => announced.Add((source.Name, zones == null ? -1 : zones.Count));
    GroundPaint.SourceChanged += handler;
    try
    {
      C(!GroundPaint.SourceNames.Any(n => n.StartsWith("baked layer")), "(the registry has no layer source yet)");
      var layer = PaintLayer(0);
      BakedLayerStore.Set(layer, null);
      C(GroundPaint.SourceNames.Contains("baked layer (order 300)") && BakedPaint.Registered && BakedPaint.TheSource.Order == GroundPaint.OrderLayer, "a layer with paint registers the source at order 300 (above roads and lake beds)");
      C(announced.Count == 1 && announced[0].Source == "baked layer" && announced[0].Zones == 4, "and the Director is told which zones' paint is new (the three, and the one whose paint section is all zeros): " + string.Join(",", announced));
      var source = BakedPaint.TheSource;
      C(source.MayCoverZone(0, 0) && source.MayCoverZone(2, 0) && !source.MayCoverZone(10, 0) && !source.MayCoverZone(11, 0) && !source.MayCoverZone(40, 40), "it covers the zones that have paint");
      // The cell convention: cell (X, Z) is in zone floor((v + 32) / 64) at index (Z - (zz * 64 - 32)) * 64 + (X - (zx * 64 - 32)).
      var cells = BakedPaint.ReadShared(1, 0);
      int cx = 1 * 64 - 32 + 5, cz = 0 * 64 - 32 + 3;
      C(source.CodeAt(cx, cz, 30f) == cells[3 * 64 + 5] && source.CodeAt(cx, cz, 30f) == GroundPaint.CodeAt(cx, cz, 30f), "a cell's code is the layer's, at Better Continents' index, whichever way it is asked");
      announced.Clear();
      var layer2 = PaintLayer(1);
      BakedLayerStore.Set(layer2, BakedLayerDiff.ChangedZones(layer, layer2));
      C(announced.Count == 1 && announced[0].Zones == 3 && GroundPaint.SourceNames.Contains("baked layer (order 300)"), "another paint: the changed zones are announced again, the source stays");
      announced.Clear();
      BakedLayerStore.Set(layer2, null);
      C(announced.Count == 0, "the same layer again announces nothing");
      var noPaint = FxCompiler([FxWall(), FxDoor()], 0, 2, null, "plain", false);
      BakedLayerStore.Set(noPaint, null);
      C(!GroundPaint.SourceNames.Any(n => n.StartsWith("baked layer")) && !BakedPaint.Registered && announced.Count == 1 && announced[0].Zones == 4, "a layer without paint unregisters it, and the zones that lost theirs are announced");
      announced.Clear();
      BakedLayerStore.Set(layer, null);
      C(GroundPaint.SourceNames.Contains("baked layer (order 300)") && announced.Count == 1, "and a layer with paint again registers it");
      announced.Clear();
      BakedLayerStore.Set(null, null);
      C(!BakedPaint.Registered && announced.Count == 1 && BakedPaint.ZonesPainted == 0, "no layer: unregistered, the zones announced");
    }
    finally
    {
      GroundPaint.SourceChanged -= handler;
      BakedPaint.ResetForTests();
    }
  }
}
