// Ported from VALtima Online Dungeons/DungeonWorld.cs (SpawnGhost, Destroy, Generators, ZoneObjects; build 510a91b0, 2026-10-18), by Wubarrk. DUNGEONS-DESIGN.md 4.4, 4.6.
// The module's hands on the world: ZDOs only, so it works the same on a dedicated server (no zone loaded, no object of any of it) and on a host.
//   - SpawnGhost: a location spawned the way a dedicated server spawns one when it generates a zone (ZoneSystem.SpawnLocation in ghost mode: every networked object is made as a ZDO under
//     ZNetView.StartGhostInit, the generator builds its rooms and saves them in s_roomData, and the objects themselves are destroyed). What it made is the difference of the zone's ZDOs
//     before and after (the call is synchronous, so nothing else is made meanwhile).
//   - Removal: the ZDO lifecycle facts as rules (design 4.6). ZDOs are pooled, so a ZDO is never held across a destroy: a ZdoRef (id, prefab, position) is taken first and looked up again
//     with a re-check. One throwing listener on the destroy packet makes the game skip the rest of it, so a live object goes through ZNetScene.Destroy, the ids go out in small groups (one
//     group a frame, ResetPlanner.SplitDestroyBatches), and a ZDO that is still there afterwards is sent again on its own (ResetPlanner.SurvivorRetryPlan).

using System;
using System.Collections.Generic;
using BetterWorlds.Dungeons.Rules;
using UnityEngine;

namespace BetterWorlds.Dungeons;

/// <summary>What is needed to find a ZDO again after the pool may have reused its object: its id, its prefab and where it stood.</summary>
internal readonly struct ZdoRef
{
    internal readonly ZDOID Id;
    internal readonly int Prefab;
    internal readonly Vector3 Pos;

    internal ZdoRef(ZDOID id, int prefab, Vector3 pos)
    {
        Id = id; Prefab = prefab; Pos = pos;
    }

    internal static ZdoRef Of(ZDO z) => new ZdoRef(z.m_uid, z.GetPrefab(), z.GetPosition());
}

internal static class DungeonGhost
{
    // ---------------------------------------------------------------- which prefabs are what

    private static readonly Dictionary<int, GameObject?> Prefabs = new Dictionary<int, GameObject?>();
    private static readonly HashSet<int> GeneratorPrefabs = new HashSet<int>();
    private static bool generatorsKnown;

    internal static GameObject? PrefabOf(ZDO z)
    {
        int h = z.GetPrefab();
        if (Prefabs.TryGetValue(h, out GameObject? go)) return go;
        go = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(h) : null;
        if (go != null) Prefabs[h] = go;
        return go;
    }

    /// <summary>The ZNetScene has its prefabs (the generator list can be made).</summary>
    internal static bool PrefabsReady => ZNetScene.instance != null && ZNetScene.instance.m_prefabs != null && ZNetScene.instance.m_prefabs.Count > 0;

    /// <summary>The prefab hashes of the game's dungeon generators (a DungeonGenerator of the Dungeon algorithm: the interiors; camps are left out).</summary>
    internal static HashSet<int> Generators
    {
        get
        {
            if (!generatorsKnown && PrefabsReady)
            {
                foreach (GameObject p in ZNetScene.instance.m_prefabs)
                {
                    DungeonGenerator? g = p != null ? p.GetComponent<DungeonGenerator>() : null;
                    if (g != null && g.m_algorithm == DungeonGenerator.Algorithm.Dungeon) GeneratorPrefabs.Add(p!.name.GetStableHashCode());
                }
                generatorsKnown = true;
                DungeonLog.Info($"the game has {GeneratorPrefabs.Count} dungeon generator prefab(s)");
            }
            return GeneratorPrefabs;
        }
    }

    internal static bool IsGenerator(ZDO? z) => z != null && Generators.Contains(z.GetPrefab());

    /// <summary>A new ZNetScene (a new world) has new prefab objects: forget the caches.</summary>
    internal static void ResetSession()
    {
        Prefabs.Clear();
        GeneratorPrefabs.Clear();
        generatorsKnown = false;
        Jobs.Clear();
    }

    // ---------------------------------------------------------------- a zone's ZDOs

    internal static List<ZDO> ZoneObjects(Vector2s zone)
    {
        var list = new List<ZDO>();
        ZDOMan.instance.FindSectorObjects(zone, new SimulationDistance(1, 0, true), list);   // the zone and its eight neighbours
        return list;
    }

    // ---------------------------------------------------------------- spawn a location in ghost mode

    /// <summary>
    /// Spawns <paramref name="loc"/> as a dedicated server spawns it in a zone it generates, and returns the ZDOs it made. <paramref name="reset"/> is the reset this is part of (null for an
    /// install). The Random state is saved and restored (the spawn must not change the sequence the game's own generation draws), the ghosts are destroyed in a finally, and on an exception
    /// nothing it made is left behind.
    /// </summary>
    internal static List<ZDO> SpawnGhost(ZoneSystem zs, ZoneSystem.ZoneLocation loc, int seed, Vector3 pos, Quaternion rot, ResetNote? reset, out Exception? error)
    {
        error = null;
        Vector2s zone = ZoneSystem.GetZone(pos);
        var before = new HashSet<ZDOID>();
        foreach (ZDO z in ZoneObjects(zone)) before.Add(z.m_uid);
        var ghosts = new List<GameObject>();
        UnityEngine.Random.State state = UnityEngine.Random.state;
        DungeonContext.PendingReset = reset;
        try
        {
            zs.SpawnLocation(loc, seed, pos, rot, ZoneSystem.SpawnMode.Ghost, ghosts);
        }
        catch (Exception e)
        {
            error = e;
        }
        finally
        {
            DungeonContext.PendingReset = null;
            ZNetView.FinishGhostInit();
            foreach (GameObject g in ghosts)
                if (g != null) UnityEngine.Object.Destroy(g);
            UnityEngine.Random.state = state;
        }
        var made = new List<ZDO>();
        foreach (ZDO z in ZoneObjects(zone))
            if (!before.Contains(z.m_uid)) made.Add(z);
        if (error != null)
        {
            var refs = new List<ZdoRef>(made.Count);
            foreach (ZDO z in made) refs.Add(ZdoRef.Of(z));
            Remove(refs, "a failed spawn of " + loc.m_prefabName);
            made.Clear();
        }
        return made;
    }

    // ---------------------------------------------------------------- removal

    /// <summary>The ZDO a ref still names: same id, same prefab, within a metre of where it was. Null when it is gone, or the pool gave its object to another ZDO.</summary>
    internal static ZDO? Resolve(in ZdoRef r)
    {
        ZDOMan? man = ZDOMan.instance;
        if (man == null) return null;
        ZDO? z = man.GetZDO(r.Id);
        if (z == null || !z.IsValid() || z.m_uid != r.Id || z.GetPrefab() != r.Prefab) return null;
        Vector3 d = z.GetPosition() - r.Pos;
        return d.sqrMagnitude > 1f ? null : z;
    }

    internal static bool StillThere(in ZdoRef r) => Resolve(r) != null;

    /// <summary>
    /// Sends one ZDO away: a live object through ZNetScene.Destroy (never a GameObject destroyed behind the scene's back), else the ZDO. DestroyZDO does nothing for a ZDO this peer does not
    /// own, so it is taken first. False when the ref no longer names a ZDO. The destroy itself goes out with the next ZDOMan update.
    /// </summary>
    internal static bool RemoveZdo(in ZdoRef r)
    {
        ZDO? z = Resolve(r);
        if (z == null) return false;
        z.SetOwner(ZDOMan.GetSessionID());
        ZNetView? view = ZNetScene.instance != null ? ZNetScene.instance.FindInstance(z) : null;
        if (view != null) ZNetScene.instance!.Destroy(view.gameObject);
        else ZDOMan.instance.DestroyZDO(z);
        return true;
    }

    /// <summary>One group of a list: items [start, start + count). Returns how many ZDOs were sent. A throw in one item is logged once and does not stop the rest.</summary>
    internal static int RemoveGroup(IReadOnlyList<ZdoRef> refs, int start, int count)
    {
        int sent = 0;
        for (int i = start; i < start + count && i < refs.Count; i++)
        {
            try
            {
                if (RemoveZdo(refs[i])) sent++;
            }
            catch (Exception e)
            {
                DungeonLog.WarnOnce("removezdo" + e.GetType().Name, "a ZDO could not be removed (" + e.GetType().Name + ": " + e.Message + ")");
            }
        }
        return sent;
    }

    // The queue: groups of DestroyBatch a frame, then one check of the survivors, then each survivor on its own, a frame apart, up to MaxRetries times.
    private const int MaxRetries = 2;
    private const float VerifyAfterSeconds = 3f;

    internal sealed class RemoveJob
    {
        internal string Label = "";
        internal List<ZdoRef> Refs = new List<ZdoRef>();
        internal List<DestroyBatchSpan> Groups = new List<DestroyBatchSpan>();
        internal int NextGroup;
        internal float VerifyAt = -1f;
        internal int Attempt;
        internal List<int> Retry = new List<int>();
        internal int NextRetry;
        internal int Sent;
        /// <summary>Set when every ZDO is gone, or the retries ran out (then <see cref="Survivors"/> says how many are left).</summary>
        internal bool Done;
        internal int Survivors;
        internal Action<RemoveJob>? OnDone;
    }

    private static readonly List<RemoveJob> Jobs = new List<RemoveJob>();

    internal static int PendingJobs => Jobs.Count;

    /// <summary>Queues the removal of <paramref name="refs"/>; the main loop sends it (<see cref="Pump"/>). <paramref name="onDone"/> runs on the main thread when the job is settled.</summary>
    internal static RemoveJob Remove(IReadOnlyList<ZdoRef> refs, string label, Action<RemoveJob>? onDone = null)
    {
        var job = new RemoveJob { Label = label, Refs = new List<ZdoRef>(refs), OnDone = onDone };
        job.Groups = ResetPlanner.SplitDestroyBatches(job.Refs.Count);
        if (job.Refs.Count == 0)
        {
            job.Done = true;
            Settle(job);
            return job;
        }
        Jobs.Add(job);
        return job;
    }

    /// <summary>Called every frame by the driver: one group (or one retry) of the first job that has work.</summary>
    internal static void Pump(float now)
    {
        if (Jobs.Count == 0) return;
        RemoveJob job = Jobs[0];
        try
        {
            if (job.NextGroup < job.Groups.Count)
            {
                DestroyBatchSpan g = job.Groups[job.NextGroup++];
                job.Sent += RemoveGroup(job.Refs, g.Start, g.Count);
                if (job.NextGroup >= job.Groups.Count) job.VerifyAt = now + VerifyAfterSeconds;
            }
            else if (job.NextRetry < job.Retry.Count)
            {
                RemoveGroup(job.Refs, job.Retry[job.NextRetry++], 1);
                if (job.NextRetry >= job.Retry.Count) job.VerifyAt = now + VerifyAfterSeconds;
            }
            else if (now >= job.VerifyAt)
            {
                var survived = new bool[job.Refs.Count];
                for (int i = 0; i < survived.Length; i++) survived[i] = StillThere(job.Refs[i]);
                SurvivorPlan plan = ResetPlanner.SurvivorRetryPlan(survived);
                job.Survivors = plan.Retry.Count;
                if (plan.Settled || job.Attempt >= MaxRetries)
                    job.Done = true;
                else
                {
                    job.Attempt++;
                    job.Retry = plan.Retry;
                    job.NextRetry = 0;
                    DungeonLog.Warn($"{job.Label}: {plan.Retry.Count} ZDO(s) survived their destroy; sending them again one at a time (attempt {job.Attempt} of {MaxRetries})");
                }
            }
        }
        catch (Exception e)
        {
            DungeonLog.WarnOnce("pump" + e.GetType().Name, "the removal queue threw (" + e.GetType().Name + ": " + e.Message + "); the job is dropped");
            job.Done = true;
        }
        if (job.Done)
        {
            Jobs.RemoveAt(0);
            Settle(job);
        }
    }

    private static void Settle(RemoveJob job)
    {
        if (job.Survivors > 0) DungeonLog.Warn($"{job.Label}: {job.Survivors} ZDO(s) are still in the world after {MaxRetries} retries");
        else if (DungeonCfg.Verbose) DungeonLog.Info($"{job.Label}: {job.Sent} ZDO(s) removed");
        try { job.OnDone?.Invoke(job); }
        catch (Exception e) { DungeonLog.WarnOnce("removedone", "a removal callback threw (" + e.GetType().Name + ": " + e.Message + ")"); }
    }
}
