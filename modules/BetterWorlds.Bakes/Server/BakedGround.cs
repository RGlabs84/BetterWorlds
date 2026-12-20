// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4), ported from VALtimaOnline's Towns/TownGround.cs (Wubarrk's own code, contributed to Better Continents under the LGPL-2.1).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BetterWorlds.Director.Core;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Bakes;

// The layer's 1 m ground (build spec 8.1, U2), on every machine. VALtima's compiler works out, per zone, the height of the town's ground at
// the terrain's own 1 m (65 x 65 vertices) and a weight: 255 is the town's ground, 0 the world's, and a band of 8 m around a town's core
// blends. VALtimaOnline put that into each zone terrain's build data on clients only; here it is a final postfix on
// WorldGenerator.GetBiomeHeight, so the terrain on the clients, WorldGenerator.GetHeight (where the server places trees, locations and
// seeded pieces), the minimap and the distant terrain all take the same ground:
//
//   the terrain builder calls GetBiomeHeight for each of its four corner biomes and blends the results linearly (HeightmapBuilder.Build);
//   a blend of lerps with one ground and one weight is the lerp of the blend, so the blend of the postfix's answers is the postfix's
//   answer for the blend.
//
// It runs on the terrain builder's thread and on the minimap's workers, so it reads nothing but the layer's immutable ground (one reference, taken once
// per call, published by the main thread when a layer becomes current) and takes no lock of its own (a lazily decoded zone takes the GroundSet's short lock). At a vertex of the grid it
// gives exactly VALtima's per-vertex rule: weight 255 the town's height, anything between a blend; between vertices the height and the weight
// are bilinear. A position in a zone with no ground, and a weight of 0, leave the world's ground alone.
//
// MEMORY (BAKE-DESIGN 3.12, large worlds). A decoded zone's ground is 12.7 KB. The layer (Bakes-Core's BakedLayer.Read) decodes ground zones into its
// GroundSet as long as they fit the Ground Budget (192 MB by default, about 15,000 zones, set from the setting before a layer is read), keeps the compressed
// blocks of the rest, and the GroundSet decodes those on demand through a small thread-safe LRU. This class reads the GroundSet whichever it is: it is
// immutable and safe on any thread, and gives the same numbers eager or lazy.
//
// Ordering: a postfix that RETURNS a value, with Priority.Last, after Expand World Data's: Harmony runs it behind every void postfix whatever their
// priorities say (BetterLands, BetterMountains, the terrain delta, the river and road carves, the polar removal), and last among the others.
internal static class BakedGround
{
  /// <summary>Harmony id of Expand World Data, which this postfix runs after.</summary>
  internal const string ExpandWorldDataGuid = "expand_world_data";

  // ---- the postfix --------------------------------------------------------------------------------------------------------------

  /// <summary>The patch as the game's patching sees it: a class of [HarmonyPatch] attributes that nothing applies by itself. BakedPatches switches the
  /// postfix in while a layer has ground and out when it has not (a world without ground runs the game's GetBiomeHeight untouched); tools that read the
  /// attributes (the static patch checker, the real-Harmony run) find the target and the binding here.</summary>
  [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeHeight))]
  internal static class Patch
  {
    [HarmonyPriority(Priority.Last)]
    [HarmonyAfter(ExpandWorldDataGuid)]
    private static float Postfix(float __result, float wx, float wy) => GetBiomeHeightPostfix(__result, wx, wy);
  }

  // The view of the current layer's ground: published by OnLayerChanged (main thread), read by any thread. Null: no ground.
  private static volatile GroundSet? current;

  /// <summary>The postfix on WorldGenerator.GetBiomeHeight(Heightmap.Biome, float, float, out Color, bool, bool): the result becomes
  /// lerp(result, ground, weight). Never throws: an exception costs the ground for the call, and is logged once.</summary>
  public static float GetBiomeHeightPostfix(float __result, float wx, float wy)
  {
    try
    {
      var view = current;
      if (view == null)
        return __result;
      var pause = pauseOfThread;
      if (pause != null && Volatile.Read(ref pause.Depth) != 0)
        return __result;
      return Apply(view, wx, wy, __result);
    }
    catch (Exception e)
    {
      BakedLatch.Report("ground", e);
      return __result;
    }
  }

  /// <summary>The world's height at (x, z), with the layer's ground over it.</summary>
  internal static float Apply(GroundSet ground, double x, double z, float height)
  {
    if (!ground.TrySample(x, z, out float groundHeight, out float weight) || weight <= 0f)
      return height;
    return weight >= 1f ? groundHeight : height + (groundHeight - height) * weight;
  }

  // ---- the layer's ground ------------------------------------------------------------------------------------------------------

  /// <summary>Whether a layer has any ground (eager or lazy): what decides whether the postfix is patched in.</summary>
  internal static bool HasGround(BakedLayer? layer) => layer != null && layer.Ground.Any;

  /// <summary>The ground of a zone in a layer, however the layer holds it (null: none there).</summary>
  internal static ZoneGround? GroundOf(BakedLayer? layer, ZoneKey zone) =>
    layer != null && layer.Ground.TryGet(zone, out var ground) ? ground : null;

  /// <summary>One line about the current layer's ground, for `info` and `stats`; null with none.</summary>
  internal static string? InfoLine()
  {
    var ground = current;
    if (ground == null || !ground.Any)
      return null;
    return $"Ground: {ground.Count:N0} zones, {ground.EagerCount:N0} decoded for good ({ground.EagerCount * (long)GroundSet.ZoneBytes / 1048576.0:0.0} MB)" +
           (ground.LazyCount > 0 ? $", {ground.LazyCount:N0} decoded on demand ({ground.CachedCount:N0} in the cache now)" : "") + ".";
  }

  /// <summary>The ground the postfix reads now (for the offline tests).</summary>
  internal static GroundSet? Current => current;

  // ---- the postfix steps aside --------------------------------------------------------------------------------------------------------

  // A pause belongs to the thread that made it. A world export pauses on each of the threads that sample its heights; the terrain builder, the
  // minimap and every other thread of the running game keep the layer's ground meanwhile (a pause for all threads would take the towns' ground
  // out of the game for as long as an export runs).
  private sealed class PauseOfThread
  {
    public int Depth;
  }

  [ThreadStatic] private static PauseOfThread? pauseOfThread;

  /// <summary>The postfix gives the world's own height, on the calling thread, until what this returns is disposed. A world export samples
  /// heights without the layer's ground (build spec 3.3): a world made from the export would otherwise blend the ground twice in its 8 m
  /// band. They nest. Dispose from any thread ends the pause of the thread that made it, once.</summary>
  public static IDisposable Pause()
  {
    var pause = pauseOfThread ??= new PauseOfThread();
    Interlocked.Increment(ref pause.Depth);
    return new PauseScope(pause);
  }

  private sealed class PauseScope(PauseOfThread pause) : IDisposable
  {
    private int disposed;

    public void Dispose()
    {
      if (Interlocked.Exchange(ref disposed, 1) == 0)
        Interlocked.Decrement(ref pause.Depth);
    }
  }

  /// <summary>Whether the postfix is stepping aside on the calling thread (for the offline tests).</summary>
  internal static bool IsPaused => pauseOfThread is { } pause && Volatile.Read(ref pause.Depth) != 0;

  // ---- the ground changes in a running world (build spec 8.3) ------------------------------------------------------------------------

  // The calls this makes into the game, as fields for the offline tests to stand in for.
  // The zone terrain that is loaded, each with the zone it covers (the distant terrain is not in the list: PokeDistant has it).
  internal static Func<IEnumerable<(ZoneKey Zone, Heightmap Terrain)>> LoadedTerrain = () =>
    Heightmap.s_heightmaps.Where(hm => hm != null && !hm.IsDistantLod).Select(hm => (ZoneKey.OfPoint(hm.transform.position), hm)).ToList();
  internal static Action<Heightmap> PokeTerrain = hm =>
  {
    hm.m_buildData = null;
    hm.Poke(1);
  };
  internal static Action PokeDistant = () => PokeDistantTerrain(Heightmap.Instances, hm => PokeTerrain(hm));
  internal static Action ClearBuilds = ClearReadyBuilds;
  internal static Action<Vector3, float> ResetGrass = (centre, radius) => ClutterSystem.instance?.ResetGrass(centre, radius);
  internal static Action DeleteMinimapCache = () =>
  {
    if (ZNet.World != null)
      Minimap.DeleteMapTextureData(ZNet.World.m_name);
  };
  internal static Func<bool> RunsWorld = () => ZNet.instance != null && ZNet.instance.IsServer();
  /// <summary>The Director's rebuild of the loaded terrain of some zones and the distant ring (TerrainRebuild.RequestZones, BAKE-DESIGN 3.13 D1b),
  /// a test sets it to null to run the fallback (then PokeTerrain, PokeDistant and ClearBuilds do it).</summary>
  internal static Func<IReadOnlyCollection<(int x, int z)>, string, int>? DirectorRebuild = TerrainRebuild.RequestZones;

  /// <summary>Starts listening for a new layer (the module does it once at start-up): idempotent.</summary>
  internal static void Subscribe()
  {
    BakedLayerStore.Changed -= OnLayerChanged;
    BakedLayerStore.Changed += OnLayerChanged;
  }

  /// <summary>After a new layer is current (BakedLayerStore.Changed, main thread): the view of its ground is published for the postfix, the
  /// terrain that is loaded in a zone whose ground or paint changed was built from the old layer, so it is built again, and the grass there is cut
  /// again; the machine that runs the world deletes its minimap cache, which is checked against the seed only. (Player terrain edits are stored
  /// relative to the base heights, so edited ground moves with a changed base: build spec 15.1, risk 13.)</summary>
  internal static void OnLayerChanged(BakedLayer? from, BakedLayer? to, ZoneKey[]? changed)
  {
    try
    {
      current = to != null && to.Ground.Any ? to.Ground : null;
      // A change that names no zones (a first layer, a world change) is looked for among the terrain that is loaded: nothing else was built
      // from the old ground. A change that names its zones is looked for in those, which costs what the change is, not what the layer is.
      var scope = changed ?? LoadedTerrain().Select(t => t.Zone).Distinct().ToArray();
      var zones = TerrainChanges(from, to, scope);
      if (zones.Count == 0)
        return;
      BakedLog.Info($"The baked layer's ground or paint changed in {zones.Count} zone(s): the terrain there is built again.");
      PokeLoaded(zones);
      if (RunsWorld())
        DeleteMinimapCache();
    }
    catch (Exception e)
    {
      BakedLog.Error($"The terrain could not be rebuilt for the baked layer's new ground: {e}");
    }
  }

  /// <summary>The zones whose ground or paint differs between two layers (either may be none): among the zones a change names, or in every
  /// zone either layer has a ground or paint in when it names none.</summary>
  internal static HashSet<ZoneKey> TerrainChanges(BakedLayer? from, BakedLayer? to, ZoneKey[]? changed)
  {
    var candidates = new HashSet<ZoneKey>();
    if (changed != null)
      foreach (var zone in changed)
        candidates.Add(zone);
    else
      foreach (var layer in new[] { from, to })
        if (layer != null)
          foreach (var row in layer.Zones)
            if (row.HasGround || row.HasPaint)
              candidates.Add(row.Key);
    var result = new HashSet<ZoneKey>();
    foreach (var zone in candidates)
      if (GroundDiffers(from, to, zone) || PaintDiffers(from, to, zone))
        result.Add(zone);
    return result;
  }

  private static bool GroundDiffers(BakedLayer? a, BakedLayer? b, ZoneKey zone)
  {
    var ga = GroundOf(a, zone);
    var gb = GroundOf(b, zone);
    if (ReferenceEquals(ga, gb))
      return false;
    if (ga == null || gb == null)
      return true;
    return ga.Base != gb.Base || !ga.Heights.AsSpan().SequenceEqual(gb.Heights) || !ga.Weights.AsSpan().SequenceEqual(gb.Weights);
  }

  private static bool PaintDiffers(BakedLayer? a, BakedLayer? b, ZoneKey zone)
  {
    byte[]? pa = PaintOf(a, zone), pb = PaintOf(b, zone);
    if (pa == null && pb == null)
      return false;
    if (pa == null || pb == null)
      return true;
    return !pa.AsSpan().SequenceEqual(pb);
  }

  private static byte[]? PaintOf(BakedLayer? layer, ZoneKey zone) =>
    layer != null && layer.TryGetZoneRow(zone, out var row) && row.HasPaint ? layer.Decode(row).Paint : null;

  // The loaded terrain of those zones is built again, the distant terrain too (it samples the same ground, coarsely), and a frame later the
  // builds that were under way and the grass are dealt with (a delayed Poke runs in this frame's LateUpdate, and the grass is cut from the
  // ground as it is after that). The Director's rebuild does all of it when this Director has one.
  private static void PokeLoaded(HashSet<ZoneKey> zones)
  {
    var rebuild = DirectorRebuild;
    if (rebuild != null)
    {
      var list = new List<(int x, int z)>(zones.Count);
      foreach (var zone in zones)
        list.Add((zone.X, zone.Z));
      rebuild(list, "baked layer ground or paint");
      BakedRuntimeHost.Start(AfterTheFrame(zones, clearBuilds: false));
      return;
    }
    int poked = 0;
    foreach (var (zone, terrain) in LoadedTerrain())
    {
      if (!zones.Contains(zone))
        continue;
      PokeTerrain(terrain);
      poked++;
    }
    if (poked > 0)
      PokeDistant();
    ClearBuilds();
    BakedRuntimeHost.Start(AfterTheFrame(zones, clearBuilds: true));
  }

  private static IEnumerator AfterTheFrame(HashSet<ZoneKey> zones, bool clearBuilds)
  {
    yield return null;
    if (clearBuilds)
      ClearBuilds();
    foreach (var zone in zones)
      ResetGrass(zone.Centre, 46f);
  }

  // The distant terrain TerrainLod has built (its nine heightmaps), to be built again where it is. One it has not built yet has nothing old to
  // show, and is left to it. How many were poked. (Better Continents 10's GameUtils.PokeDistantTerrain.)
  internal static int PokeDistantTerrain(IEnumerable<IMonoUpdater> heightmaps, Action<Heightmap> poke)
  {
    int poked = 0;
    foreach (var updater in heightmaps)
    {
      if (updater is Heightmap { IsDistantLod: true, m_buildData: not null } hm)
      {
        hm.m_buildData = null;
        poke(hm);
        poked++;
      }
    }
    return poked;
  }

  // What was made from the old ground and is still around, for the terrain that was just poked to build again: the terrain builder's ready list
  // holds up to 16 builds that the rebuild would take as its own. The builder's own lock guards its lists, and the build thread adds a finished
  // build and trims the list in one hold of it. Only the ready list is emptied: the thread reads m_toBuild[0] in a second hold after it has seen
  // the list is not empty, so a list emptied from here in between would throw there and end the thread. A builder that was never made, or that
  // was disposed of (which clears its lock), has nothing to clear. (Better Continents 10's GameUtils.ClearReadyBuilds.)
  internal static void ClearReadyBuilds()
  {
    var builder = HeightmapBuilder.m_instance;
    var padlock = builder?.m_lock;
    if (builder == null || padlock == null)
      return;
    lock (padlock)
      builder.m_ready.Clear();
  }
}
