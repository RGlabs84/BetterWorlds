// Ported from VALtima Online Dungeons/DungeonReset.cs (Tick, Reset, AnyInside, AdminReset; build 510a91b0, 2026-10-18), by Wubarrk. DUNGEONS-DESIGN.md 4.2 to 4.4, 4.8.
// The reset engine, on the server. Two clocks: the occupancy poll every 2 s (who is inside which dungeon: "touched", "last seen inside") and the evaluation every Tick Seconds
// (DungeonSchedule over the registry's records: stamp, due, untouched, the 20 s empty grace, most overdue first, at most MaxResetsPerTick spawns). A reset spawns the location again
// from the generator's recorded place, turn and seed (DungeonGhost.SpawnGhost: the call that built it, so the Generate postfix tags the new generator and the Dress hook of P4 dresses it),
// judges the rebuilt rooms (rollback when they differ and something is kept), then removes the old interior and the surface duplicates through the removal queue (design 4.4).
// The decisions are Rules/ResetEngineRules.cs (tested offline); this file is what touches the game.

using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using BetterWorlds.Dungeons.Rules;
using UnityEngine;

namespace BetterWorlds.Dungeons;

internal static class DungeonReset
{
    private sealed class Track
    {
        /// <summary>The interior is being replaced (its old objects are still on their way out).</summary>
        internal bool Resetting;
        /// <summary>ZDOs of an old interior that survived their destroy and retries: the Director keeps off the zone while any is left.</summary>
        internal List<ZdoRef> Survivors = new List<ZdoRef>();
    }

    private static readonly OccupancyBook Book = new OccupancyBook();
    private static readonly Dictionary<long, Track> Tracks = new Dictionary<long, Track>();
    private static readonly Dictionary<long, DungeonState> States = new Dictionary<long, DungeonState>();
    private static readonly Dictionary<int, bool> PlayerPrefabs = new Dictionary<int, bool>();
    internal static readonly int TombstoneHash = DungeonRules.TombstonePrefab.GetStableHashCode();
    private static readonly ResetBackoff Backoff = new ResetBackoff();   // H1: a dungeon whose reset spawned and then failed or rolled back waits before the clock tries it again
    private static readonly JoinHold Hold = new JoinHold();              // L1: no clock reset before a player has connected, nor in the seconds after a join
    private static readonly HashSet<string> Told = new HashSet<string>();
    private static bool holdTold;
    private static float nextPoll, nextEvaluate;
    private static bool stale, subscribed;
    private static IReadOnlyList<DungeonInfo>? published;

    /// <summary>"bw_dungeon pause": the clock for this session (a new world resumes it).</summary>
    internal static bool Paused;
    /// <summary>What held the last evaluation back (None: it ran).</summary>
    internal static TickBlock LastBlock = TickBlock.None;
    internal static int LastCandidates, TotalResets, TotalRollbacks;

    private static long KeyOf(Vector2s zone) => OccupancyBook.ZoneKey(zone.x, zone.y);

    // ---------------------------------------------------------------- start up and shut down

    /// <summary>Once, from the plugin: the Director's zone rule and its two events (design 4.8).</summary>
    internal static void Init()
    {
        if (subscribed) return;
        subscribed = true;
        ZoneRegenerator.AddZoneProtectionRule(ProtectionRule);
        ZoneRegenerator.ZonesReset += OnZonesReset;
        ZoneRegenerator.Completed += OnCompleted;
    }

    /// <summary>A new world or the old one left.</summary>
    internal static void Reset()
    {
        Book.Clear();
        Tracks.Clear();
        States.Clear();
        PlayerPrefabs.Clear();
        Backoff.Clear();
        Hold.Clear();
        Told.Clear();
        holdTold = false;
        nextPoll = nextEvaluate = 0f;
        stale = false;
        published = null;
        Paused = false;
        LastBlock = TickBlock.None;
        LastCandidates = TotalResets = TotalRollbacks = 0;
        DungeonApi.EndEventSuppression();
    }

    // ---------------------------------------------------------------- the Director

    private static string? ProtectionRule(Vector2s zone)
    {
        if (!Tracks.TryGetValue(KeyOf(zone), out Track? t)) return null;
        if (t.Survivors.Count > 0) t.Survivors.RemoveAll(r => !DungeonGhost.StillThere(r));
        return ResetEngineRules.ZoneProtection(t.Resetting, t.Survivors.Count);
    }

    private static void OnZonesReset(IReadOnlyList<Vector2s> zones) => Drop(zones);

    private static void OnCompleted(RegenReport report)
    {
        if (report != null) Drop(report.ZonesReset);
    }

    // The Director un-generated these zones: their interiors are gone with them, and the game builds them (and the Generate postfix tags them) again later.
    private static void Drop(IReadOnlyList<Vector2s>? zones)
    {
        if (zones == null) return;
        foreach (Vector2s zone in zones)
        {
            long key = KeyOf(zone);
            Book.Forget(key);
            Backoff.Clear(key);
            Tracks.Remove(key);
            if (States.Remove(key)) stale = true;
            DungeonTag.Forget(zone);
        }
    }

    // ---------------------------------------------------------------- the main loop

    /// <summary>Called every frame by the driver once the first adoption pass has published the registry.</summary>
    internal static void Update(float now, bool worldUp)
    {
        DungeonApi.EndEventSuppression();   // the driver flushed the events a rolled-back reset queued last frame (they were dropped); from here on all go out
        bool on = !DungeonInert.IsInert && DungeonCfg.IsEnabled;
        if (!ResetEngineRules.PollAllowed(on, worldUp) || !DungeonRegistry.Ready || ZNet.instance == null) return;
        if (now >= nextPoll)
        {
            nextPoll = now + DungeonRules.PollSeconds;
            Poll(now);
        }
        if (now >= nextEvaluate)
        {
            nextEvaluate = now + ResetEngineRules.Interval(DungeonCfg.Tick);
            Evaluate(now);
        }
        if (stale || (States.Count > 0 && !ReferenceEquals(DungeonRegistry.All, published))) Publish();
    }

    // ---------------------------------------------------------------- who is inside (design 4.3)

    private static List<Vector3> PlayerPoints()
    {
        var list = new List<Vector3>();
        ZNet? net = ZNet.instance;
        if (net == null) return list;
        foreach (ZDO z in net.GetAllCharacterZDOS())
            if (z != null) list.Add(z.GetPosition());
        foreach (ZNetPeer p in net.GetPeers())
            if (p != null && p.m_refPos != Vector3.zero) list.Add(p.m_refPos);
        if (!net.IsDedicated() && Player.m_localPlayer != null) list.Add(Player.m_localPlayer.transform.position);
        return list;
    }

    private static bool AnyInside(Box box, List<Vector3> points)
    {
        foreach (Vector3 p in points)
            if (DungeonRules.Inside(box, p.x, p.y, p.z, DungeonRules.OccupancyPadXZ, DungeonRules.PadY)) return true;
        return false;
    }

    /// <summary>Somebody in the interior box right now (+8 m sides, +-40 m, y >= InteriorMinY): every character, every peer's reference position, the local player. The safe answer when no world is up is "occupied".</summary>
    internal static bool IsOccupied(Box box, out string why)
    {
        why = "a player is inside";
        if (ZNet.instance == null) { why = "no world is running"; return true; }
        if (!AnyInside(box, PlayerPoints())) { why = "nobody is inside"; return false; }
        return true;
    }

    private static void ObserveJoins(float now)
    {
        ZNet? net = ZNet.instance;
        if (net == null) return;
        int connected = 0, withoutPosition = 0;
        foreach (ZNetPeer p in net.GetPeers())
        {
            if (p == null) continue;
            connected++;
            if (p.m_refPos == Vector3.zero) withoutPosition++;   // joined, no position reported yet: it may stand inside a dungeon (its logout point)
        }
        if (!net.IsDedicated() && Player.m_localPlayer != null) connected++;
        Hold.Observe(now, connected, withoutPosition);
    }

    private static void Poll(float now)
    {
        ObserveJoins(now);
        List<Vector3> points = PlayerPoints();
        bool high = false;
        foreach (Vector3 p in points)
            if (p.y >= DungeonRules.InteriorMinY) { high = true; break; }
        var keys = new List<long>();
        List<DungeonRec>? insideRecs = null;
        if (high)
            foreach (DungeonRec r in DungeonTag.Records)
                if (AnyInside(r.Box, points))
                {
                    (insideRecs ??= new List<DungeonRec>()).Add(r);
                    keys.Add(KeyOf(r.Zone));
                }
        List<long> entered = Book.Poll(keys, now);
        if (insideRecs == null) return;
        foreach (DungeonRec r in insideRecs)
            if (!r.Touched) MarkTouched(r);
        if (entered.Count > 0 && DungeonCfg.Verbose) DungeonLog.Info($"{entered.Count} dungeon(s) have somebody inside");
    }

    private static void Own(ZDO z)
    {
        if (!z.IsOwner()) z.SetOwner(ZDOMan.GetSessionID());
    }

    private static void MarkTouched(DungeonRec rec)
    {
        rec.Touched = true;
        ZDO? gz = ZDOMan.instance.GetZDO(rec.Gen);
        if (gz != null && gz.IsValid())
        {
            Own(gz);
            gz.Set(DungeonKeys.TouchedHash, 1);
        }
        stale = true;
    }

    // ---------------------------------------------------------------- the evaluation (design 4.2)

    private static bool DesignPauses()
    {
        try { return DesignMode.Active; }
        catch (Exception) { return false; }
    }

    private static Track TrackOf(long key)
    {
        if (!Tracks.TryGetValue(key, out Track? t)) Tracks[key] = t = new Track();
        return t;
    }

    private static bool WorkInFlight() => DungeonGhost.PendingJobs > 0 || DungeonSites.Installs.Count > 0;

    private static void Evaluate(float now)
    {
        DungeonSettings s = DungeonApi.Settings;
        ZoneSystem? zs = ZoneSystem.instance;
        bool worldUp = zs != null && zs.LocationsGenerated && ObjectDB.instance != null && WorldGenerator.instance != null && ZDOMan.instance != null && DungeonGhost.PrefabsReady;
        TickBlock block = ResetEngineRules.Gate(true, worldUp, Paused, DesignPauses(), s.PauseInDesignMode, ZoneRegenerator.IsBusy, WorkInFlight());
        LastBlock = block;
        if (block == TickBlock.Off || block == TickBlock.NotReady) return;
        var recs = new List<DungeonRec>(DungeonTag.Records);   // a reset replaces a record while this loop runs
        if (block == TickBlock.Paused || block == TickBlock.DesignMode)
        {
            foreach (DungeonRec r in recs) SetState(KeyOf(r.Zone), IsResetting(r) ? DungeonState.Resetting : DungeonState.Paused);
            return;
        }
        if (block != TickBlock.None || recs.Count == 0) return;

        long ticks = ZNet.instance.GetTime().Ticks;
        // int.MaxValue: the plan hands back every candidate, most overdue first; the budget is spent below, on the resets that are made
        var opts = new ClockOptions(s.ResetHours, s.ResetGameDungeons, s.GameResetHours, s.SkipUntouched, DungeonCfg.Grace, int.MaxValue);
        var clock = new ClockRecord[recs.Count];
        for (int i = 0; i < clock.Length; i++)
        {
            long key = KeyOf(recs[i].Zone);
            clock[i] = new ClockRecord(recs[i].Table, recs[i].Built, recs[i].Touched, Book.InsideNow(key), Book.SecondsSinceInside(key, now));
        }
        ClockPlan plan = DungeonSchedule.Plan(clock, ticks, opts);
        LastCandidates = plan.Candidates;
        foreach (int i in plan.Stamp) Stamp(recs[i], ticks);
        for (int i = 0; i < clock.Length; i++)
        {
            ClockStep step = DungeonSchedule.Step(clock[i], ticks, opts);
            SetState(KeyOf(recs[i].Zone), ResetEngineRules.StateOf(step, IsResetting(recs[i]), false));
        }
        if (plan.Reset.Count == 0) return;
        if (!Hold.Open(now, DungeonCfg.Grace))
        {
            // L1: nobody has connected in this session yet, or somebody joined a moment ago and the server may not know where they stand
            if (!holdTold || DungeonCfg.Verbose)
                DungeonLog.Info($"{plan.Candidates} dungeon(s) are due, but the clock waits: " + (Hold.NeverConnected ? "no player has connected in this session yet" : $"a player joined less than {DungeonCfg.Grace:0} s ago"));
            holdTold = true;
            return;
        }
        // H1: a dungeon waiting out a back-off is skipped before the budget is spent, so it costs nothing and starves nobody
        List<int> eligible = ResetEngineRules.Eligible(plan.Reset, i => Backoff.Blocked(KeyOf(recs[i].Zone), now));
        if (eligible.Count == 0) return;
        List<int> tried = ResetEngineRules.RunBudget(eligible, s.MaxResetsPerTick, i => ClockAttempt(recs[i], now));
        if (DungeonCfg.Verbose) DungeonLog.Info($"reset tick: {recs.Count} dungeon(s), {plan.Candidates} candidate(s), {tried.Count} tried");
    }

    private static bool IsResetting(DungeonRec r) => Tracks.TryGetValue(KeyOf(r.Zone), out Track? t) && t.Resetting;

    private static void SetState(long key, DungeonState state)
    {
        States.TryGetValue(key, out DungeonState had);
        if (state == had) return;
        if (state == DungeonState.Idle) States.Remove(key); else States[key] = state;
        stale = true;
    }

    private static void Stamp(DungeonRec rec, long ticks)
    {
        rec.Built = ticks;
        ZDO? gz = ZDOMan.instance.GetZDO(rec.Gen);
        if (gz != null && gz.IsValid())
        {
            Own(gz);
            gz.Set(DungeonKeys.ResetHash, ticks);
        }
        stale = true;
    }

    /// <summary>The registry snapshot with the states this engine knows (Idle is the tag's default). Replaced as a whole.</summary>
    private static void Publish()
    {
        stale = false;
        var list = new List<DungeonInfo>(DungeonTag.Count);
        foreach (DungeonRec r in DungeonTag.Records)
        {
            DungeonInfo i = DungeonTag.InfoOf(r);
            if (States.TryGetValue(KeyOf(r.Zone), out DungeonState st) && st != DungeonState.Idle)
                i = new DungeonInfo(i.Id, i.Name, i.Kind, i.Location, i.Donor, i.Zone, i.Entrance, i.Interior, i.BuiltTicks, i.Resets, i.Touched, i.Seed, st);
            list.Add(i);
        }
        list.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        DungeonRegistry.Publish(list, DungeonRegistry.Ready);
        published = list;
    }

    // ---------------------------------------------------------------- resets

    private static bool ClockAttempt(DungeonRec rec, float now)
    {
        DungeonInfo info = DungeonTag.InfoOf(rec);
        var args = new ResetStartingArgs(info, ResetMode.Clock);
        DungeonApi.RaiseResetStarting(args);
        if (args.CancelReason != null)
        {
            if (DungeonCfg.Verbose) DungeonLog.Info($"{info.Id}: its reset was vetoed ({args.CancelReason})");
            return false;
        }
        ResetOutcome o = Execute(rec, ResetMode.Clock, "its clock", out bool spawned);
        Account(rec, info, o, spawned, now);
        if (o.Verdict != ResetVerdict.Reset && !spawned)
        {
            string line = $"{info.Id}: not reset ({o.Verdict}): {o.Message}";
            if (Told.Add(line) || DungeonCfg.Verbose) DungeonLog.Info(line);   // once per cause: a dungeon that is refused before the spawn is looked at every tick
        }
        return spawned;
    }

    // H1: after a reset that spawned and did not stand the dungeon waits (10 min, doubling, never over its reset interval; the log says so once per step); one that stood clears the wait.
    private static void Account(DungeonRec rec, DungeonInfo info, ResetOutcome o, bool spawned, float now)
    {
        long key = KeyOf(rec.Zone);
        if (o.Verdict == ResetVerdict.Reset) { Backoff.Clear(key); return; }
        if (!ResetEngineRules.BacksOff(spawned, o.Verdict)) return;
        DungeonSettings s = DungeonApi.Settings;
        double delay = Backoff.Fail(key, now, ResetBackoff.CapSeconds(rec.Table ? s.ResetHours : s.GameResetHours), out int step);
        DungeonLog.Warn($"{info.Id}: the clock will not try it again for {delay / 60d:0.#} min (failed reset #{step} in a row; a reset that stands clears this)");
    }

    /// <summary>The API's and the commands' reset: the veto first (a forced reset ignores it), then the same engine.</summary>
    internal static ResetOutcome Run(DungeonInfo d, ResetMode mode)
    {
        DungeonRec? rec = DungeonTag.RecAt(d.Zone);
        if (rec == null) return new ResetOutcome(d, ResetVerdict.Refused, "it is no longer in the registry");
        DungeonInfo info = DungeonTag.InfoOf(rec);
        var args = new ResetStartingArgs(info, mode);
        DungeonApi.RaiseResetStarting(args);
        if (args.CancelReason != null && mode != ResetMode.Forced) return new ResetOutcome(info, ResetVerdict.Vetoed, "vetoed: " + args.CancelReason);
        string why = mode == ResetMode.Clock ? "its clock" : mode == ResetMode.Forced ? "an admin, forced" : "an admin";
        ResetOutcome o = Execute(rec, mode, why, out bool spawned);
        Account(rec, info, o, spawned, Time.unscaledTime);
        return o;
    }

    private static ResetOutcome Refuse(DungeonInfo info, ResetVerdict v, string message) => new ResetOutcome(info, v, message);

    /// <summary>One reset (design 4.4). <paramref name="spawned"/> is true when the location was spawned again (the budget was spent), whatever came of it.</summary>
    private static ResetOutcome Execute(DungeonRec rec, ResetMode mode, string why, out bool spawned)
    {
        spawned = false;
        DungeonInfo info = DungeonTag.InfoOf(rec);
        try
        {
            return ExecuteCore(rec, info, mode, why, out spawned);
        }
        catch (Exception e)
        {
            DungeonLog.Error($"{info.Id}: the reset threw: {e}");
            return Refuse(info, ResetVerdict.Refused, $"NOT reset, it threw ({e.GetType().Name}: {e.Message}); see the log");
        }
    }

    private static ResetOutcome ExecuteCore(DungeonRec rec, DungeonInfo info, ResetMode mode, string why, out bool spawned)
    {
        spawned = false;
        ZoneSystem? zs = ZoneSystem.instance;
        ZDOMan? man = ZDOMan.instance;
        if (zs == null || man == null || ZNet.instance == null || !zs.LocationsGenerated) return Refuse(info, ResetVerdict.Refused, "the world is not up");
        if (ZoneRegenerator.IsBusy) return Refuse(info, ResetVerdict.Refused, "the zone regenerator is working; try again when it is done");
        long key = KeyOf(rec.Zone);
        Track track = TrackOf(key);
        if (track.Resetting) return Refuse(info, ResetVerdict.Refused, "a reset of it is already going");
        ZDO? gz = man.GetZDO(rec.Gen);
        if (gz == null || !gz.IsValid() || !DungeonGhost.IsGenerator(gz)) return Refuse(info, ResetVerdict.Refused, "its generator is gone");

        // never over a player: the facts are read now, not from the poll before
        DungeonSettings s = DungeonApi.Settings;
        List<Vector3> points = PlayerPoints();
        bool inside = AnyInside(rec.Box, points), inZone = false;
        foreach (Vector3 p in points)
            if (ZoneSystem.GetZone(p) == rec.Zone) { inZone = true; break; }
        bool graceOk = Book.SecondsSinceInside(key, Time.unscaledTime) >= DungeonCfg.Grace;
        ResetVerdict v = ResetEngineRules.Judge(mode, true, ResetEngineRules.KindEnabled(rec.Table, s.ResetGameDungeons), inside, graceOk, inZone);
        if (v != ResetVerdict.Reset) return Refuse(info, v, VerdictText(v, rec.Table));

        string? locName = ResetEngineRules.PickLocation(rec.Location, rec.Donor, n => DungeonSites.Location(zs, n) != null, out bool usedDonor);
        if (locName == null) return Refuse(info, ResetVerdict.Refused, $"NOT reset, its location {rec.Location} (donor {rec.Donor}) is not registered in this game");
        ZoneSystem.ZoneLocation loc = DungeonSites.Location(zs, locName)!;
        Vector3 pos = gz.GetVec3(DungeonKeys.LocPosHash, Vector3.zero);
        if (pos == Vector3.zero) return Refuse(info, ResetVerdict.Refused, "NOT reset, its location's place was never recorded");
        Quaternion rot = gz.GetQuaternion(DungeonKeys.LocRotHash, Quaternion.identity);
        int seed = gz.GetInt(DungeonKeys.LocSeedHash, 0);
        int count = gz.GetInt(DungeonKeys.ResetsHash, 0) + 1;
        uint roomsBefore = DungeonRules.Fnv(gz.GetByteArray(ZDOVars.s_roomData));

        // the interior as it is: ids first, because ZDOs are pooled (design 4.4 step 1)
        var doomed = new List<ZdoRef>();
        int kept = 0, keptOwned = 0;
        foreach (ZDO z in DungeonGhost.ZoneObjects(rec.Zone))
        {
            Vector3 p = z.GetPosition();
            if (ResetEngineRules.Classify(rec.Box, p.x, p.y, p.z, false, false, false) == InteriorFate.Outside) continue;
            int hash = z.GetPrefab();
            bool owned = PlayerOwned(z);
            InteriorFate fate = ResetEngineRules.Classify(rec.Box, p.x, p.y, p.z, hash == TombstoneHash, IsPlayerPrefab(z), DungeonSeams.KeepsAny(z.m_uid, hash), owned);
            if (fate == InteriorFate.Kept) { kept++; if (owned) keptOwned++; }
            else if (fate == InteriorFate.Doomed) doomed.Add(ZdoRef.Of(z));
        }

        // the new interior goes in beside the old one (the same call that built it); the Generate postfix tags it and replaces the zone's record
        track.Resetting = true;
        spawned = true;
        List<ZDO> made = DungeonGhost.SpawnGhost(zs, loc, seed, pos, rot, new ResetNote { Count = count }, out Exception? error);
        ZDO? newGen = null;
        foreach (ZDO z in made)
            if (DungeonGhost.IsGenerator(z) && !ResetEngineRules.IsSurfaceDuplicate(z.GetPosition().y)) { newGen = z; break; }
        DungeonRec? now = DungeonTag.RecAt(rec.Zone);
        bool tagged = newGen != null && newGen.GetString(DungeonKeys.NameHash, "").Length > 0 && now != null && now.Gen == newGen.m_uid;
        uint roomsAfter = newGen != null ? DungeonRules.Fnv(newGen.GetByteArray(ZDOVars.s_roomData)) : 0u;
        SpawnVerdict sv = ResetEngineRules.JudgeSpawn(error != null, newGen != null, tagged, roomsBefore, roomsAfter, kept, out string msg);
        string idText = info.Id + " (" + rec.Zone.x + "," + rec.Zone.y + ")";

        if (ResetEngineRules.KeepsOld(sv))
        {
            // validate before touching the old: what the spawn made goes, the old interior and its record stay
            ZDO? oldGen = man.GetZDO(rec.Gen);
            if (oldGen != null && oldGen.IsValid() && DungeonGhost.IsGenerator(oldGen)) DungeonTag.Note(oldGen, false, false);
            DungeonApi.SuppressEvents(rec.Zone);   // the postfix queued a Registered and a Built for the interior that is now being thrown away
            var refs = new List<ZdoRef>(made.Count);
            foreach (ZDO z in made) refs.Add(ZdoRef.Of(z));
            if (error != null) track.Resetting = false;   // SpawnGhost already queued the removal of what a failed spawn made
            else DungeonGhost.Remove(refs, "the rolled-back reset of " + idText, j => Settled(key, j));
            TotalRollbacks++;
            string text = "NOT reset (" + why + "): " + msg + (error != null ? " (" + error.GetType().Name + ": " + error.Message + ")" : "");
            DungeonLog.Warn(idText + ": " + text);
            var failed = new ResetOutcome(info, ResetVerdict.Refused, text, 0, kept, 0, roomsAfter == roomsBefore);
            DungeonApi.RaiseResetCompleted(failed);
            stale = true;
            return failed;
        }

        // the old interior and the new one's surface duplicates (a second mouth and proxy: the old ones stand) go through the queue
        var removeRefs = new List<ZdoRef>(doomed);
        int surface = 0, fresh = 0;
        foreach (ZDO z in made)
        {
            if (ResetEngineRules.IsSurfaceDuplicate(z.GetPosition().y)) { removeRefs.Add(ZdoRef.Of(z)); surface++; }
            else fresh++;
        }
        DungeonGhost.Remove(removeRefs, "the reset of " + idText, j => Settled(key, j));
        string rooms = sv == SpawnVerdict.Proceed ? "identical" : "DIFFER (" + msg + ")";
        string line = $"RESET ({why}; reset #{count}): {doomed.Count} object(s) removed, {kept} kept (tombstones, characters, keep rules, and what players own: {keptOwned} player-built piece(s) and tame creature(s)), {fresh} made; rooms {rooms} ({roomsBefore:x8} -> {roomsAfter:x8})" +
                      (usedDonor ? $"; built from the donor {locName}, the alias {rec.Location} is gone" : "");
        DungeonLog.Info(idText + " " + line);
        TotalResets++;
        DungeonRec? after = DungeonTag.RecAt(rec.Zone);
        var done = new ResetOutcome(after != null ? DungeonTag.InfoOf(after) : info, ResetVerdict.Reset, line, doomed.Count + surface, kept, fresh, sv == SpawnVerdict.Proceed);
        DungeonApi.RaiseResetCompleted(done);
        stale = true;
        return done;
    }

    // The removal queue ended: the zone is settled for the Director unless ZDOs of the old interior are still in the world.
    private static void Settled(long key, DungeonGhost.RemoveJob job)
    {
        Track t = TrackOf(key);
        t.Resetting = false;
        t.Survivors = new List<ZdoRef>();
        if (job.Survivors > 0)
            foreach (ZdoRef r in job.Refs)
                if (DungeonGhost.StillThere(r)) t.Survivors.Add(r);
        stale = true;
    }

    /// <summary>M1: a player-built piece (a creator) or a tamed creature: the Director's regenerator keeps the same (ZoneRegenerator.KindOf), so a reset does too.</summary>
    internal static bool PlayerOwned(ZDO z) => ResetEngineRules.PlayerOwned(z.GetLong(ZDOVars.s_creator, 0L), z.GetBool(ZDOVars.s_tamed));

    private static bool IsPlayerPrefab(ZDO z)
    {
        int hash = z.GetPrefab();
        if (PlayerPrefabs.TryGetValue(hash, out bool isPlayer)) return isPlayer;
        GameObject? prefab = DungeonGhost.PrefabOf(z);
        isPlayer = prefab != null && prefab.GetComponent<Player>() != null;
        PlayerPrefabs[hash] = isPlayer;
        return isPlayer;
    }

    private static string VerdictText(ResetVerdict v, bool table)
    {
        switch (v)
        {
            case ResetVerdict.Occupied: return $"not reset, a player is inside (or was seen inside less than {DungeonCfg.Grace:0} s ago); nothing ever resets over a player";
            case ResetVerdict.Disabled: return $"not reset, resets of the {(table ? "table's" : "game's own")} dungeons are off (add force to reset it anyway)";
            case ResetVerdict.Nearby: return "not reset, a player stands at its mouth (add force to reset it anyway)";
            default: return "not reset (" + v + ")";
        }
    }

    // ---------------------------------------------------------------- for the commands

    /// <summary>Sets a dungeon's last-built stamp (clock command): now, or this many hours back. Returns the sentence for the admin.</summary>
    internal static string SetClock(DungeonRec rec, bool now, double hoursBack)
    {
        long ticks = ZNet.instance.GetTime().Ticks;
        long stamp = now ? ticks : ticks - (long)(hoursBack * DungeonRules.TicksPerHour);
        string note = "";
        if (stamp <= 0)
        {
            stamp = 1;   // positive, or the clock would call it "never stamped" and set it to now again
            note = $" (the world is only {ticks / (double)DungeonRules.TicksPerHour:0.00} h old: stamped at its beginning)";
        }
        Stamp(rec, stamp);
        return $"{DungeonTag.InfoOf(rec).Id}: last built {(ticks - stamp) / (double)DungeonRules.TicksPerHour:0.00} h ago{note}";
    }

    internal static bool IsResettingNow(Vector2s zone) => Tracks.TryGetValue(KeyOf(zone), out Track? t) && t.Resetting;

    /// <summary>Seconds the clock will still leave this dungeon alone after a failed or rolled-back reset (0: not waiting).</summary>
    internal static double BackoffSeconds(Vector2s zone) => Backoff.Remaining(KeyOf(zone), Time.unscaledTime);

    internal static int SurvivorsAt(Vector2s zone) => Tracks.TryGetValue(KeyOf(zone), out Track? t) ? t.Survivors.Count : 0;

    /// <summary>Real seconds since somebody was seen inside, infinity when never; and whether somebody is inside by the last poll.</summary>
    internal static double SecondsSinceInside(Vector2s zone, out bool insideNow)
    {
        long key = KeyOf(zone);
        insideNow = Book.InsideNow(key);
        return Book.SecondsSinceInside(key, Time.unscaledTime);
    }

    /// <summary>A player stands anywhere in the dungeon's surface zone (its mouth).</summary>
    internal static bool PlayerInZone(Vector2s zone)
    {
        foreach (Vector3 p in PlayerPoints())
            if (ZoneSystem.GetZone(p) == zone) return true;
        return false;
    }

    internal static List<Vector3> Players() => PlayerPoints();

    /// <summary>The records that would be reset by the clock right now (most overdue first), for "reset due".</summary>
    internal static List<DungeonRec> DueRecords()
    {
        var result = new List<DungeonRec>();
        if (ZNet.instance == null) return result;
        var recs = new List<DungeonRec>(DungeonTag.Records);
        DungeonSettings s = DungeonApi.Settings;
        long ticks = ZNet.instance.GetTime().Ticks;
        var opts = new ClockOptions(s.ResetHours, s.ResetGameDungeons, s.GameResetHours, s.SkipUntouched, DungeonCfg.Grace, int.MaxValue);
        var clock = new ClockRecord[recs.Count];
        float now = Time.unscaledTime;
        for (int i = 0; i < clock.Length; i++)
        {
            long key = KeyOf(recs[i].Zone);
            clock[i] = new ClockRecord(recs[i].Table, recs[i].Built, recs[i].Touched, Book.InsideNow(key), Book.SecondsSinceInside(key, now));
        }
        foreach (int i in DungeonSchedule.Plan(clock, ticks, opts).Reset) result.Add(recs[i]);
        return result;
    }
}
