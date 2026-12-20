using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Coalesced, frame-budgeted terrain rebuild (audit H7 / M13).
///
/// The old rebuild poked every loaded Heightmap in one frame; each Poke spin-waits for the HeightmapBuilder thread
/// (HeightmapBuilder.RequestTerrainSync), so 100 chunks froze the game for seconds. Here the work is split:
///   1. requests are debounced (a burst of file events / bridge calls restarts one 0.25 s settle timer, max 2 s),
///   2. the builder queues are cleared once and the stale in-flight item is allowed to land and is cleared again,
///   3. every frame one batch of chunks (up to 8, fewer while the distant ring waits for its own results) is asked for with IsTerrainReady (non-blocking), and only
///      chunks whose data is already ready are Poked (so Generate() never spins), nearest to the player first,
///   4. a time budget per frame bounds the mesh work,
///   5. at the end: water depths, grass reset, the distant TerrainLod ring (its cached build data is dropped so it really re-reads the new
///      heights; vanilla rebuilds it asynchronously) and the "never leave a player buried" check.
/// </summary>
internal static class RebuildScheduler
{
    private const int MaxBatchSize = 8;              // HeightmapBuilder keeps at most 16 ready results (m_maxReadyQueue)
    private const int ReadyQueueSize = 16;
    private const int MinBatchSize = 2;
    private const double FrameBudgetMs = 6.0;
    private const float SettleSeconds = 0.25f;
    private const float MaxDebounceSeconds = 2.0f;
    private const float ItemTimeoutSeconds = 12f;

    private static readonly List<Heightmap> Queue = new();
    private static readonly List<Heightmap> Batch = new();
    private static readonly Dictionary<Heightmap, float> BatchSince = new();

    private static int phase;                        // 0 idle, 1 settling, 2 running
    private static float settleUntil;
    private static float firstRequestAt;
    private static bool keepPlayer;
    private static bool kickLod;
    private static int total;
    private static int done;

    internal static bool IsBusy => phase != 0;
    internal static string Progress => phase == 0 ? "idle" : $"{done}/{total}";
    /// <summary>Diagnostics only (<see cref="DesignDiagnostics"/>): chunks waiting / in flight.</summary>
    internal static int QueueCount => Queue.Count;
    internal static int BatchCount => Batch.Count;

    internal static void RequestAll(bool keepPlayerAboveGround)
    {
        if (Heightmap.s_heightmaps == null) return;
        keepPlayer |= keepPlayerAboveGround;
        kickLod = true;
        Queue.Clear();
        Batch.Clear();
        BatchSince.Clear();
        foreach (Heightmap hm in Heightmap.s_heightmaps)
            if (hm != null && !hm.m_isDistantLod) Queue.Add(hm);
        SortNearestFirst();
        total = Queue.Count;
        done = 0;
        StartOrRestart();
    }

    /// <summary>Rebuild only the heightmaps of the given zones (zone = round(position / 64)).</summary>
    internal static int RequestZones(ICollection<(int x, int z)> zones)
    {
        if (Heightmap.s_heightmaps == null || zones.Count == 0) return 0;
        int added = 0;
        foreach (Heightmap hm in Heightmap.s_heightmaps)
        {
            if (hm == null || hm.m_isDistantLod) continue;
            var key = ZoneOf(hm.transform.position);
            if (!zones.Contains(key) || Queue.Contains(hm) || Batch.Contains(hm)) continue;
            Queue.Add(hm);
            added++;
        }
        if (added == 0) return 0;
        SortNearestFirst();
        total += added;
        if (phase == 0) StartOrRestart();
        return added;
    }

    /// <summary>
    /// <see cref="RequestZones"/> for a change nobody else announced (a baked layer's ground): the builder's cached heights are stale first (the config epoch is bumped, so a build in flight
    /// with the old heights is made again), the distant ring is refreshed, and a player standing in a zone that was lowered is not left buried.
    /// </summary>
    internal static int RequestZonesFresh(ICollection<(int x, int z)> zones)
    {
        if (Heightmap.s_heightmaps == null || zones.Count == 0) return 0;
        InvalidateBuilder();
        kickLod = true;
        keepPlayer = true;
        return RequestZones(zones);
    }

    /// <summary>
    /// Design mode: a worldgen input changed inside a world X/Z rectangle (null = everywhere). The builder's cached base heights are stale (the epoch is
    /// bumped), the loaded terrain chunks that overlap the area are rebuilt nearest first, and the distant ring is refreshed. Returns how many chunks were
    /// queued. A Better Continents world is not touched (BC10 owns its terrain).
    /// </summary>
    internal static int RequestArea(WorldRect? area) => RequestAreas(area.HasValue ? AreaSet.From(area.Value) : null);

    /// <summary>
    /// <see cref="RequestArea"/> for an area of several rectangles (a river's corridor): a loaded chunk is rebuilt when its square reaches ANY of them, so a 20 km diagonal river does not
    /// rebuild every chunk its bounding box holds. Null = everywhere.
    /// </summary>
    internal static int RequestAreas(AreaSet? area)
    {
        if (WorldConfigStore.IsLegacyWorld) return 0;
        if (Heightmap.s_heightmaps == null) return 0;
        if (area == null)
        {
            RequestAll(keepPlayerAboveGround: true);
            return Queue.Count;
        }
        InvalidateBuilder();
        kickLod = true;
        keepPlayer = true;
        float half = ZoneSystem.c_ZoneSize * 0.5f;
        int added = 0;
        foreach (Heightmap hm in Heightmap.s_heightmaps)
        {
            if (hm == null || hm.m_isDistantLod) continue;
            Vector3 p = hm.transform.position;
            if (!area.Intersects(new WorldRect(p.x - half, p.z - half, p.x + half, p.z + half))) continue;
            if (Queue.Contains(hm) || Batch.Contains(hm)) continue;
            Queue.Add(hm);
            added++;
        }
        if (added > 0) SortNearestFirst();
        total += added;
        if (phase == 0) StartOrRestart();
        else if (phase == 1) StartOrRestart();      // still settling: restart the timer so the new area joins the same run
        return added;
    }

    internal static (int x, int z) ZoneOf(Vector3 pos)
        => ((int)Math.Round(pos.x / ZoneSystem.c_ZoneSize), (int)Math.Round(pos.z / ZoneSystem.c_ZoneSize));

    private static void StartOrRestart()
    {
        float now = Time.unscaledTime;
        InvalidateBuilder();    // every call means "the configuration may have changed": results built before this moment are stale
        if (phase == 0)
        {
            firstRequestAt = now;
            phase = 1;
            settleUntil = now + SettleSeconds;
            return;
        }
        if (phase == 1)
        {
            settleUntil = Mathf.Min(now + SettleSeconds, firstRequestAt + MaxDebounceSeconds);
            return;
        }
        // running: configuration changed again; results built so far may be stale, so settle and start over
        firstRequestAt = now;
        phase = 1;
        settleUntil = now + SettleSeconds;
    }

    private static void SortNearestFirst()
    {
        Vector3 center = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
        Queue.RemoveAll(h => h == null);
        Queue.Sort((a, b) =>
        {
            float da = (a.transform.position - center).sqrMagnitude;
            float db = (b.transform.position - center).sqrMagnitude;
            return da.CompareTo(db);
        });
    }

    /// <summary>Called every frame from the Director's Update.</summary>
    internal static void Pump()
    {
        if (phase == 0) return;
        try
        {
            if (phase == 1)
            {
                if (Time.unscaledTime < settleUntil) return;
                phase = 2;
                InvalidateBuilder();    // the settle window is for late config writes: anything built since the request may already be stale
                RefreshLodInfo(force: true);
            }
            RunFrame();
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[RebuildScheduler] Rebuild aborted: {ex}");
            Reset();
        }
    }

    private static void RunFrame()
    {
        HeightmapBuilder? builder = HeightmapBuilder.instance;
        WorldGenerator? wg = WorldGenerator.instance;
        if (builder == null || wg == null)
        {
            Reset();
            return;
        }

        var sw = Stopwatch.StartNew();
        float now = Time.unscaledTime;

        for (int i = Batch.Count - 1; i >= 0; i--)
        {
            Heightmap hm = Batch[i];
            if (hm == null) { Batch.RemoveAt(i); done++; continue; }

            bool ready = IsTerrainReadyFresh(builder, hm, wg);
            bool timedOut = BatchSince.TryGetValue(hm, out float since) && now - since > ItemTimeoutSeconds;
            if (!ready && !timedOut) continue;

            if (timedOut && !ready)
                BetterWorldsDirector.Log?.LogWarning($"[RebuildScheduler] Terrain build for {hm.transform.position} timed out; skipping that chunk.");
            else
            {
                ClearCornerCaches(hm);       // Heightmap.Generate only ever APPENDS to its corner-region lists: without this a tile keeps the regions (and alt biomes) of every grid it ever saw
                hm.m_buildData = null;       // force Generate() to take the fresh result (it is already in the ready list, so no spin)
                hm.Poke(0, false);
            }
            Batch.RemoveAt(i);
            BatchSince.Remove(hm);
            done++;
            if (sw.Elapsed.TotalMilliseconds > FrameBudgetMs) break;
        }

        int batchSize = CurrentBatchSize();
        while (Batch.Count < batchSize && Queue.Count > 0)
        {
            Heightmap hm = Queue[0];
            Queue.RemoveAt(0);
            if (hm == null) { done++; continue; }
            IsTerrainReadyFresh(builder, hm, wg);   // enqueues the build, never blocks
            Batch.Add(hm);
            BatchSince[hm] = now;
        }

        if (Queue.Count == 0 && Batch.Count == 0) Finish();
    }

    private static void Finish()
    {
        bool lod = kickLod;
        bool keep = keepPlayer;
        Reset();

        TerrainEditHelper.RefreshAllWaterVolumes();
        TerrainEditHelper.ResetGrassAroundPlayer();
        if (lod) KickDistantLod();
        if (keep) TerrainEditHelper.KeepLocalPlayerAboveGround();
        BetterWorldsDirector.Log?.LogInfo("[RebuildScheduler] Terrain rebuild finished.");
    }

    private static void Reset()
    {
        phase = 0;
        Queue.Clear();
        Batch.Clear();
        BatchSince.Clear();
        keepPlayer = false;
        kickLod = false;
        total = 0;
        done = 0;
    }

    // ---------------------------------------------------------------------------------------------------------------------------------
    // Distant ring (TerrainLod)
    // ---------------------------------------------------------------------------------------------------------------------------------

    private static TerrainLod[] lodCache = Array.Empty<TerrainLod>();
    private static float lodCacheAt = -100f;
    private static int lodPending;

    private static void RefreshLodInfo(bool force)
    {
        float now = Time.unscaledTime;
        if (!force && now - lodCacheAt < 1f) return;
        lodCacheAt = now;
        try
        {
            lodCache = UnityEngine.Object.FindObjectsByType<TerrainLod>(FindObjectsSortMode.None);
            int pending = 0;
            foreach (TerrainLod lod in lodCache)
            {
                if (lod == null || lod.m_heightmapState != TerrainLod.HeightmapState.NeedsRebuild || lod.m_heightmaps == null) continue;
                foreach (var item in lod.m_heightmaps)
                    if (item != null && item.m_state == TerrainLod.HeightmapState.NeedsRebuild) pending++;
            }
            lodPending = pending;
        }
        catch (Exception)
        {
            lodCache = Array.Empty<TerrainLod>();
            lodPending = 0;
        }
    }

    /// <summary>
    /// The builder keeps only 16 ready results and evicts the oldest. The distant ring asks for up to 9 builds at once and holds the results until
    /// all of them are in, so while it waits our own batch has to leave room for them or the real results get evicted and are built twice.
    /// </summary>
    private static int CurrentBatchSize()
    {
        RefreshLodInfo(force: false);
        return Mathf.Clamp(ReadyQueueSize - 2 - lodPending, MinBatchSize, MaxBatchSize);
    }

    /// <summary>
    /// Vanilla TerrainLod rebuilds the far-terrain ring asynchronously, but Heightmap.Generate only asks the builder for new data when its cached
    /// m_buildData is null or no longer matches: flagging the ring as stale alone would regenerate the mesh from the OLD base heights (audit M13).
    /// So per ring heightmap: drop the cached build data, mark the item as needing a build, and only then flag the ring itself.
    /// </summary>
    private static void KickDistantLod()
    {
        try
        {
            foreach (TerrainLod lod in UnityEngine.Object.FindObjectsByType<TerrainLod>(FindObjectsSortMode.None))
            {
                if (lod == null) continue;
                if (lod.m_heightmaps != null)
                {
                    foreach (var item in lod.m_heightmaps)
                    {
                        if (item == null) continue;
                        if (item.m_heightmap != null) { ClearCornerCaches(item.m_heightmap); item.m_heightmap.m_buildData = null; }
                        item.m_state = TerrainLod.HeightmapState.NeedsRebuild;
                    }
                }
                lod.m_heightmapState = TerrainLod.HeightmapState.NeedsRebuild;
            }
            RefreshLodInfo(force: true);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[RebuildScheduler] Could not refresh the distant terrain ring: {ex.Message}");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------------
    // Builder invalidation (config epoch)
    // ---------------------------------------------------------------------------------------------------------------------------------

    private sealed class EpochBox { public int Value; }

    private static readonly ConditionalWeakTable<HeightmapBuilder.HMBuildData, EpochBox> BuildEpochs = new();
    private static int epoch;                       // bumped (main thread) whenever the world configuration may have changed
    private static int cacheEpoch;                  // epoch the biome caches belong to (builder thread; main thread only while the builder is idle)
    private static volatile bool tagsActive;        // the HeightmapBuilder.Build patch is live (set by its first call)
    [ThreadStatic] private static int redoDepth;

    private static int TagOf(HeightmapBuilder.HMBuildData data)
        => BuildEpochs.TryGetValue(data, out EpochBox box) ? Volatile.Read(ref box.Value) : 0;

    /// <summary>HeightmapBuilder.Build prefix (BUILDER THREAD): remember which configuration epoch this build reads, and refresh the biome caches if they are older.</summary>
    internal static void OnBuildStart(HeightmapBuilder.HMBuildData data)
    {
        try
        {
            tagsActive = true;
            int e = Volatile.Read(ref epoch);
            BuildEpochs.GetValue(data, _ => new EpochBox()).Value = e;
            if (cacheEpoch != e)
            {
                ClearBiomeCaches();     // on the builder thread: the only writer of these dictionaries is this same thread
                cacheEpoch = e;
            }
        }
        catch (Exception)
        {
            // must never throw on the builder thread: an exception there ends the thread and every terrain request would spin forever
        }
    }

    /// <summary>
    /// HeightmapBuilder.Build postfix (BUILDER THREAD): the configuration changed while this item was being built, so its heights may be stale.
    /// Build it again with the new configuration before it lands in the ready list.
    /// </summary>
    internal static void OnBuildEnd(HeightmapBuilder builder, HeightmapBuilder.HMBuildData data)
    {
        try
        {
            if (redoDepth >= 4) return;
            if (TagOf(data) == Volatile.Read(ref epoch)) return;
            redoDepth++;
            try { builder.Build(data); }     // patched again: the prefix re-tags it with the current epoch
            finally { redoDepth--; }
        }
        catch (Exception)
        {
            // keep the builder thread alive; the main-thread purge below drops the item if it is still stale when it lands
        }
    }

    /// <summary>Main thread: results built before this point are stale. Only the READY list is touched, never m_toBuild.</summary>
    private static void InvalidateBuilder()
    {
        Interlocked.Increment(ref epoch);
        HeightmapBuilder? builder = HeightmapBuilder.instance;
        if (builder == null || builder.m_lock == null) return;
        lock (builder.m_lock)
        {
            if (tagsActive) DropStaleReadyLocked(builder);
            else builder.m_ready?.Clear();       // no tagging available: nothing built so far can be trusted
            // The builder reads m_toBuild.Count / [0] under this lock and keeps an item there until its build is done, so Count == 0 under the
            // lock means no build is running and none can start before we release it: the (unlocked) vanilla biome caches can be cleared safely.
            if (builder.m_toBuild != null && builder.m_toBuild.Count == 0)
            {
                ClearBiomeCaches();
                cacheEpoch = Volatile.Read(ref epoch);
            }
        }
    }

    private static void DropStaleReadyLocked(HeightmapBuilder builder)
    {
        List<HeightmapBuilder.HMBuildData>? ready = builder.m_ready;
        if (ready == null) return;
        int current = Volatile.Read(ref epoch);
        for (int i = ready.Count - 1; i >= 0; i--)
            if (TagOf(ready[i]) < current) ready.RemoveAt(i);
    }

    /// <summary>Non-blocking readiness check that first drops stale results, atomically (same lock vanilla uses), and enqueues the build if it is missing.</summary>
    private static bool IsTerrainReadyFresh(HeightmapBuilder builder, Heightmap hm, WorldGenerator wg)
    {
        if (builder.m_lock == null) return false;
        lock (builder.m_lock)
        {
            if (tagsActive) DropStaleReadyLocked(builder);
            return builder.IsTerrainReady(hm.transform.position, hm.m_width, hm.m_scale, hm.m_isDistantLod, wg);
        }
    }

    /// <summary>
    /// A tile's cached corner regions: <c>Heightmap.m_cornerBiomeList</c> and <c>m_cornerAltBiomes</c> (read by SpawnSystem for the alt-biome spawn tables) are only appended to by
    /// <c>Heightmap.Generate</c>, so a tile whose build data is replaced must start them empty (the stale-grid fix of Better Continents 10, ALTBIOMES-DESIGN 3.3 fix 2 / 4.2 gap G2).
    /// </summary>
    internal static void ClearCornerCaches(Heightmap hm)
    {
        try
        {
            hm.m_cornerBiomeList?.Clear();
            hm.m_cornerAltBiomes?.Clear();
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[RebuildScheduler] Could not clear a terrain tile's corner regions: {ex.Message}");
        }
    }

    private static void ClearBiomeCaches()
    {
        WorldGenerator.s_cachedBiomes?.Clear();
        WorldGenerator.s_cachedBiomeAreas?.Clear();
    }

    /// <summary>World reset (logout / new world): drop everything.</summary>
    internal static void Cancel()
    {
        Reset();
        lodCache = Array.Empty<TerrainLod>();
        lodPending = 0;
    }
}
