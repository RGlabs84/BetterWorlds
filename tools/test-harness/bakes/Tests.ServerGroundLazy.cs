// New for BetterWorlds (BAKE-DESIGN 3.12 and 5.3 c): the layer's ground above its memory budget.
//
// A decoded zone's ground is 12.7 KB. BakedLayer.Read decodes ground zones into the layer's GroundSet as long as they fit BakedLayer.GroundBudgetBytes and keeps the
// compressed blocks of the rest; the GroundSet decodes those on demand through a thread-safe LRU of BakedLayer.LazyCacheZones zones (Bakes-Core's code). BakedGround
// samples the GroundSet whichever it is. These tests hold the lazy path to the eager one through BakedGround.Apply, the function the postfix runs: the same numbers,
// bit for bit, at every place; memory that stays within the budget and the cache; the same answer from many threads; and the 40,000-zone layer of a 100 km world with
// roads painted everywhere.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterWorlds.Bakes;
using UnityEngine;

namespace BakesHarness;

internal static partial class Tests
{
  private static void RtRandomPlaces(BakedLayer layer, int count, int seed, List<(double X, double Z)> into, bool inside = true)
  {
    var zones = layer.Zones.Select(r => r.Key).ToArray();
    var random = new System.Random(seed);
    for (int n = 0; n < count; n++)
    {
      if (inside)
      {
        var zone = zones[random.Next(zones.Length)];
        into.Add((zone.OriginX + random.NextDouble() * 64.0, zone.OriginZ + random.NextDouble() * 64.0));
      }
      else
        into.Add(((random.NextDouble() - 0.5) * 400_000.0, (random.NextDouble() - 0.5) * 400_000.0));
    }
  }

  // Reads a layer's bytes again with a ground budget and a cache size, and puts the statics back.
  private static BakedLayer RtReadWithBudget(BakedLayer layer, long budgetBytes, int cacheZones)
  {
    long budget = BakedLayer.GroundBudgetBytes;
    int cache = BakedLayer.LazyCacheZones;
    try
    {
      BakedLayer.GroundBudgetBytes = budgetBytes;
      BakedLayer.LazyCacheZones = cacheZones;
      return BakedLayer.Read(layer.Bytes, layer.Length, layer.Range);
    }
    finally
    {
      BakedLayer.GroundBudgetBytes = budget;
      BakedLayer.LazyCacheZones = cache;
    }
  }

  public static void RtGroundLazyEqualsEagerTest()
  {
    Section("lazy ground: a layer read above its budget gives the eager layer's heights and weights everywhere (BakedGround.Apply)");
    var eagerLayer = RtKit.GroundLayer(3000, ZoneRange.Format);
    C(eagerLayer.Ground.EagerCount == 3000 && eagerLayer.Ground.LazyCount == 0, $"within the default budget all 3,000 zones are decoded ({eagerLayer.Ground.EagerCount}, {eagerLayer.Ground.LazyCount} lazy)");
    // a budget of 300 zones and a cache of 64: 2,700 zones are decoded on demand, and the cache is far smaller than the working set
    var lazyLayer = RtReadWithBudget(eagerLayer, 300L * GroundSet.ZoneBytes, 64);
    var lazy = lazyLayer.Ground;
    C(lazy.EagerCount <= 300 && lazy.LazyCount >= 2700 && lazy.Count == 3000, $"above the budget the layer decodes {lazy.EagerCount} zones for good and keeps {lazy.LazyCount} compressed ({lazy.Count} in all)");
    C(lazy.EagerCount * (long)GroundSet.ZoneBytes <= 300L * GroundSet.ZoneBytes, "and what it decoded for good is within the budget");
    var eager = eagerLayer.Ground;
    var places = new List<(double X, double Z)>();
    RtRandomPlaces(eagerLayer, 200_000, 21, places);
    RtRandomPlaces(eagerLayer, 20_000, 22, places, inside: false);
    int wrong = 0, answered = 0;
    foreach (var (x, z) in places)
    {
      float a = BakedGround.Apply(eager, x, z, 33.25f);
      float b = BakedGround.Apply(lazy, x, z, 33.25f);
      bool ta = eager.TrySample(x, z, out float ha, out float wa), tb = lazy.TrySample(x, z, out float hb, out float wb);
      if (ta)
        answered++;
      if (a != b || ta != tb || (ta && (ha != hb || wa != wb)))
        wrong++;
    }
    C(wrong == 0, $"220,000 places (20,000 of them outside every zone) give the eager answer exactly through Apply and TrySample ({wrong} differ; {answered:N0} are in a ground zone)");
    C(lazy.CachedCount <= 64, $"the cache holds {lazy.CachedCount} zones, never more than the {64} it was given");
    C(lazy.Zones.Count() == 3000 && lazy.Has(new ZoneKey(0, 0)), "and every ground zone is listed whether it is decoded or not");
  }

  public static void RtGroundLazyThreadsTest()
  {
    Section("lazy ground: eight threads sampling at once get the eager answer (the terrain builder, the minimap workers and the main thread)");
    var eagerLayer = RtKit.GroundLayer(2000, ZoneRange.Format);
    var lazyLayer = RtReadWithBudget(eagerLayer, 200L * GroundSet.ZoneBytes, 48);
    var eager = eagerLayer.Ground;
    var lazy = lazyLayer.Ground;
    C(lazy.LazyCount >= 1800, $"the layer is mostly lazy ({lazy.LazyCount} of {lazy.Count})");
    long wrong = 0, total = 0;
    var errors = new List<string>();
    var tasks = Enumerable.Range(0, 8).Select(t => Task.Run(() =>
    {
      var places = new List<(double X, double Z)>();
      RtRandomPlaces(eagerLayer, 60_000, 100 + t, places);
      long mine = 0;
      try
      {
        foreach (var (x, z) in places)
        {
          eager.TrySample(x, z, out float ha, out float wa);
          lazy.TrySample(x, z, out float hb, out float wb);
          if (ha != hb || wa != wb)
            mine++;
        }
      }
      catch (Exception e)
      {
        lock (errors)
          errors.Add(e.GetType().Name + ": " + e.Message);
      }
      Interlocked.Add(ref wrong, mine);
      Interlocked.Add(ref total, places.Count);
    })).ToArray();
    Task.WaitAll(tasks);
    C(errors.Count == 0, $"no thread threw ({string.Join("; ", errors)})");
    C(wrong == 0 && total == 480_000, $"480,000 samples on 8 threads: {wrong} differ from the eager answer");
    C(lazy.CachedCount <= 48, $"the cache stays within its size under contention ({lazy.CachedCount} of 48)");
  }

  public static void RtGroundPatchSelectionTest()
  {
    Section("lazy ground: the postfix follows the layer (a layer with ground, lazy or not, is patched in; one without is not)");
    var ground = RtKit.GroundLayer(10, ZoneRange.Format);
    C(BakedGround.HasGround(ground) && !BakedGround.HasGround(null), "a layer with ground has ground; no layer has none");
    var edit = LayerEdit.New("test (mask only)", ZoneRange.Format);
    edit.SetSections(new ZoneKey(3, 3), new ZoneSections { Flags = ZoneFlags.NoVegetation });
    var none = edit.Build().Layer;
    C(!BakedGround.HasGround(none), "a layer with no ground has none");
    var lazy = RtReadWithBudget(RtKit.GroundLayer(500, ZoneRange.Format), 50L * GroundSet.ZoneBytes, 16);
    C(lazy.Ground.LazyCount > 0 && BakedGround.HasGround(lazy), "a layer that is mostly lazy has ground all the same");
    // GroundOf answers for a lazy zone as for an eager one
    var zone = lazy.Ground.Zones.Last();   // (the eager zones are listed first, the lazy ones after them)
    var z1 = BakedGround.GroundOf(lazy, zone);
    C(z1 != null && z1.Weights.Length == BakedFormat.GroundVertices, "and GroundOf decodes a lazy zone when asked");
    var line = BakedGround.InfoLine();
    C(line == null, "InfoLine says nothing while no layer's ground is published");
    BakedGround.OnLayerChanged(null, lazy, null);
    try
    {
      line = BakedGround.InfoLine();
      C(line != null && line.Contains("500") && line.Contains("on demand"), $"once published it describes the ground: \"{line}\"");
    }
    finally
    {
      BakedGround.OnLayerChanged(lazy, null, null);
    }
  }

  public static void RtGroundBudgetFortyThousandTest()
  {
    Section("lazy ground: 40,000 ground zones (a road everywhere in a 100 km world) cost the budget and the cache, no more");
    // 40,000 zones are 508 MB decoded; the budget is the default 192 MB (15,000 zones), the cache the default 2,048 zones.
    var range = new ZoneRange(-1600, 1599);
    var sw = Stopwatch.StartNew();
    var made = RtKit.GroundLayer(40_000, range);
    C(made.Zones.Count == 40_000, $"the layer has 40,000 zones ({made.Zones.Count:N0}), {made.Length / 1048576.0:0.0} MB, made in {sw.ElapsedMilliseconds} ms");
    var bytes = made.Bytes;
    int length = made.Length;
    made = null;
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    long before = GC.GetTotalMemory(true);
    var layer = BakedLayer.Read(bytes, length, range);
    GC.Collect();
    long after = GC.GetTotalMemory(true);
    var ground = layer.Ground;
    long budget = BakedLayer.GroundBudgetBytes;
    C(ground.Count == 40_000, $"the layer reports all 40,000 ground zones ({ground.Count:N0})");
    C(ground.EagerCount > 10_000 && ground.EagerCount * (long)GroundSet.ZoneBytes <= budget, $"it decoded {ground.EagerCount:N0} for good ({ground.EagerCount * (long)GroundSet.ZoneBytes / 1048576.0:0.0} MB), within the {budget >> 20} MB budget");
    C(ground.LazyCount == 40_000 - ground.EagerCount, $"and keeps the other {ground.LazyCount:N0} compressed");
    long grown = after - before;
    System.Console.WriteLine($"   ground: reading the 40,000-zone layer held {grown / 1048576.0:0.0} MB more of managed memory ({ground.EagerCount * (long)GroundSet.ZoneBytes / 1048576.0:0.0} MB of it decoded ground)");
    C(grown < budget + 200L * 1048576, $"managed memory grew by {grown / 1048576.0:0.0} MB: the budget plus the index and rows, not the 508 MB of all the ground");
    // one place in the middle of every zone, through the function the postfix runs
    int found = 0;
    foreach (var row in layer.Zones)
    {
      float h = BakedGround.Apply(ground, row.Key.OriginX + 31.5, row.Key.OriginZ + 31.5, -1000f);
      if (h > -999f)
        found++;
    }
    C(found == 40_000, $"every one of the 40,000 zones changes the height at its core: {found:N0}");
    C(ground.CachedCount <= BakedLayer.LazyCacheZones, $"the cache holds {ground.CachedCount:N0} of at most {BakedLayer.LazyCacheZones:N0} zones after the whole layer was sampled");
    GC.Collect();
    long sampled = GC.GetTotalMemory(true);
    C(sampled - before < budget + 200L * 1048576, $"after sampling every zone the managed memory is still within the budget and the cache ({(sampled - before) / 1048576.0:0.0} MB over the empty heap)");
    GC.KeepAlive(layer);
  }
}
