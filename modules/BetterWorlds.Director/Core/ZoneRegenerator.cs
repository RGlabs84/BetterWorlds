using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

// =============================================================================================================================
// ZoneRegenerator (contract A2.2): reset and repopulate zones after the ground, biomes or locations under them changed.
//
//   - Server or host only. Requests are queued, worked off a few hundred objects per frame (throttled further while other players are
//     connected), and report their progress through a RegenTicket.
//   - Removes what the world made: vegetation, rocks, MineRocks, pickables, spawners and the creatures they made, drops left by nature,
//     the location prefab and its children (also a dungeon interior, together with its location), the zone controller.
//   - Keeps what is a player's: players, tombstones, pieces with a creator, wards, beds, portals, ships, carts, tamed creatures, cultivated
//     crops (by prefab where only a sapling grows them, by cultivated ground where the world also places them wild, and by the planter's
//     mark that ZoneRegenPatches.cs puts on everything a sapling grows into), baked town pieces (modules register their marks), bosses
//     that are alive, item drops (they expire by themselves) and every terrain compiler that holds edits (hoe work, routes, lakes and
//     sculpting live there; an empty one is just a shell and goes with the zone). A zone that holds something protected, or has something
//     protected next to it (ProtectRadius, default one zone), is skipped and reported, unless includeProtected is given: then only its
//     natural objects are reset and the protected items stay (a zone whose location would be built again over a protected object is still skipped).
//     Trees a player grew from saplings BEFORE the mark existed cannot be told from wild trees; they are lost in a reset zone.
//   - Then, per unit of zones (one zone, or the zones linked by a location that reaches beyond its home): the placed location instances are
//     checked against the new ground (biome, altitude, terrain delta of their ZoneLocation: the rules the game used to pick the spot) and a
//     zone whose location no longer fits is left alone and reported (or the location is moved inside its zone, or placed anyway, on request);
//     then they are un-placed IN PLACE (same registered instance, same X/Z, Y follows the new ground: nothing is registered or removed, so a boss altar or
//     another unique location is neither lost nor duplicated), the zone stops being generated, and its loaded copy is thrown away. The
//     game generates it again by itself: loaded zones within a fraction of a second, the others when somebody comes near.
//   - A request waits while a biome-grid or terrain rebuild is running, so that what generates afterwards sees the new heights and biomes.
//
// The rules and the work are in ZoneRegenCore.cs (no game types; driven by an offline harness). This file is the game's side. Ported
// from the BC10 fork's ZoneReset / ZoneRegen / ZoneRegenPatch and checked against the 1.0.17 decompile (see the member list in the report).
// =============================================================================================================================

/// <summary>Where a request is.</summary>
public enum RegenState
{
    Queued = 0,
    Running = 1,
    Completed = 2,
    /// <summary>Not accepted (client, no world, no zones). <see cref="RegenTicket.Message"/> says why.</summary>
    Rejected = 3,
    Cancelled = 4,
    /// <summary>Stopped by an error or because the world closed; what was done is in the report.</summary>
    Failed = 5,
}

/// <summary>One zone that was not reset, and why.</summary>
public sealed class RegenSkip
{
    public Vector2s Zone { get; }
    public RegenSkipReason Reason { get; }
    public string Detail { get; }

    internal RegenSkip(Vector2s zone, RegenSkipReason reason, string detail) { Zone = zone; Reason = reason; Detail = detail; }

    public override string ToString() => $"[{Zone.x},{Zone.y}] {Reason}: {Detail}";
}

/// <summary>A location that was (or, in a preview, would be) moved inside its zone because it no longer fitted the ground.</summary>
public sealed class RegenLocationMove
{
    /// <summary>The location's name (its prefab).</summary>
    public string Name { get; }
    /// <summary>World X / Z where it was registered (<c>x</c> = world X, <c>y</c> = world Z).</summary>
    public Vector2 FromXZ { get; }
    /// <summary>World X / Z it was moved to.</summary>
    public Vector2 ToXZ { get; }
    public float DistanceMetres { get; }
    /// <summary>The zone it is registered under (it stays in it).</summary>
    public Vector2s Zone { get; }

    internal RegenLocationMove(LocationMove move)
    {
        Name = move.Name;
        FromXZ = new Vector2(move.FromX, move.FromZ);
        ToXZ = new Vector2(move.ToX, move.ToZ);
        DistanceMetres = (float)move.Distance;
        Zone = new Vector2s(move.Zone.X, move.Zone.Z);
    }

    internal static List<RegenLocationMove> From(IEnumerable<LocationMove> moves)
    {
        var list = new List<RegenLocationMove>();
        foreach (LocationMove m in moves) list.Add(new RegenLocationMove(m));
        return list;
    }

    public override string ToString() => $"{Name} [{Zone.x},{Zone.y}]: ({FromXZ.x:0}, {FromXZ.y:0}) -> ({ToXZ.x:0}, {ToXZ.y:0}), {DistanceMetres:0} m";
}

/// <summary>What a request did. Filled when the request ends; the location counters follow the game afterwards (vanilla places a location again when its zone generates).</summary>
public sealed class RegenReport
{
    private readonly List<Vector2s> unplaced;

    public int TicketId { get; }
    public string Reason { get; }
    public string? RequestedBy { get; }
    public bool IncludeProtected { get; }
    /// <summary>Zones asked for (before skipping and before location groups pulled neighbours in).</summary>
    public int ZonesRequested { get; }
    /// <summary>Zones that were reset: emptied, no longer generated, loaded copy dropped. The game fills them again.</summary>
    public IReadOnlyList<Vector2s> ZonesReset { get; }
    /// <summary>Zones nobody had generated whose location parts were cleared (a location's circle reached into them). Not counted as reset.</summary>
    public IReadOnlyList<Vector2s> ZonesCleared { get; }
    /// <summary>Zones left alone, each with the reason (protected builds, a location shared with such a zone, not generated yet...). Capped at 5000 entries.</summary>
    public IReadOnlyList<RegenSkip> ZonesSkipped { get; }
    /// <summary>Entries beyond the cap that are not listed in <see cref="ZonesSkipped"/>.</summary>
    public int ZonesSkippedNotListed { get; }
    /// <summary>Zones nobody asked for that a location shared with a requested zone pulled in.</summary>
    public int ZonesPulledIn { get; }
    public long ObjectsRemoved { get; }
    /// <summary>Of those, creatures that a spawner had made and that had walked out of its zone.</summary>
    public long CreaturesFollowed { get; }
    /// <summary>Objects of reset zones that stayed: players, what players built, tombstones, tamed animals, ground edits, item drops.</summary>
    public long ObjectsKept { get; }
    /// <summary>Placed locations that were un-placed (they keep their registered spot and are placed again by the game).</summary>
    public int LocationsUnplaced => unplaced.Count;
    /// <summary>... of which were moved inside their zone first because they no longer fitted the ground (<see cref="InvalidLocations.Relocate"/>).</summary>
    public int LocationsMoved { get; }
    /// <summary>... of which are placed again although they no longer fit the ground (<see cref="InvalidLocations.PlaceAnyway"/>).</summary>
    public int LocationsMisfit { get; }
    /// <summary>The moved locations: name, where they were, where they are now, how far.</summary>
    public IReadOnlyList<RegenLocationMove> LocationsMovedDetail { get; }
    /// <summary>... of which the game has placed again by now (follows the game; changes as zones generate).</summary>
    public int LocationsRestored
    {
        get
        {
            ZoneSystem? zs = ZoneSystem.instance;
            if (zs == null) return 0;
            int n = 0;
            foreach (Vector2s zone in unplaced)
                if (zs.m_locationInstances.TryGetValue(zone, out ZoneSystem.LocationInstance li) && li.m_placed) n++;
            return n;
        }
    }
    /// <summary>... still waiting for somebody to come near (their registered instance is intact).</summary>
    public int LocationsPending => LocationsUnplaced - LocationsRestored;
    public int Errors { get; }
    public bool Aborted { get; }
    public double Seconds { get; }
    public string Summary { get; }

    internal RegenReport(RegenTicket ticket, RegenResult result, RegenPlan plan, double seconds)
    {
        TicketId = ticket.Id;
        Reason = ticket.Reason;
        RequestedBy = ticket.Options.RequestedBy;
        IncludeProtected = ticket.Options.IncludeProtected;
        ZonesRequested = ticket.ZonesRequested;
        ZonesReset = ZoneRegenerator.ToVectors(result.Reset);
        ZonesCleared = ZoneRegenerator.ToVectors(result.Cleared);
        var skipped = new List<RegenSkip>();
        int cap = 5000;
        foreach (ZoneSkip s in result.Skipped)
        {
            if (skipped.Count >= cap) { ZonesSkippedNotListed++; continue; }
            skipped.Add(new RegenSkip(new Vector2s(s.Zone.X, s.Zone.Z), s.Reason, s.Detail));
        }
        ZonesSkipped = skipped;
        ZonesPulledIn = plan.PulledIn;
        ObjectsRemoved = result.Removed;
        CreaturesFollowed = result.SpawnedRemoved;
        ObjectsKept = result.Kept;
        unplaced = ZoneRegenerator.ToVectors(result.LocationsUnplaced);
        LocationsMoved = result.LocationsMoved.Count;
        LocationsMovedDetail = RegenLocationMove.From(result.MovedDetail);
        LocationsMisfit = result.LocationsMisfit.Count;
        Errors = result.Errors;
        Aborted = result.Aborted;
        Seconds = seconds;
        Summary = RegenText.Summary(result, seconds, IncludeProtected, plan.PulledIn);
    }
}

/// <summary>The handle of one request. Updated on the main thread; read it from the main thread.</summary>
public sealed class RegenTicket
{
    internal readonly List<ZoneId> Zones = new List<ZoneId>();
    internal readonly HashSet<ZoneId> ZoneSet = new HashSet<ZoneId>();
    internal RegenResult? Result;
    internal RegenPlan? Plan;
    internal RegenWork? Work;
    internal IEnumerator? Steps;
    internal ZoneRegenerator.GameWorld? World;
    internal Stopwatch? Clock;

    public int Id { get; }
    public string Reason { get; }
    public RegenOptions Options { get; }
    public RegenState State { get; internal set; } = RegenState.Queued;
    /// <summary>Why a request was rejected or failed.</summary>
    public string Message { get; internal set; } = "";
    /// <summary>Zones asked for, summed over the requests that were merged into this ticket.</summary>
    public int ZonesRequested => Zones.Count;
    /// <summary>Later requests with the same options that were merged into this ticket while it waited.</summary>
    public int MergedRequests { get; internal set; }
    /// <summary>Generated zones the run deals with (known once it starts).</summary>
    public int ZonesTotal => Result?.Total ?? 0;
    public int ZonesDone => Result?.Done ?? 0;
    public long ObjectsRemoved => Result?.Removed ?? 0;
    /// <summary>0..1.</summary>
    public float Progress => State == RegenState.Completed ? 1f : (Result == null || Result.Total == 0 ? 0f : Math.Min(1f, Result.Done / (float)Result.Total));
    public bool IsFinished => State == RegenState.Completed || State == RegenState.Rejected || State == RegenState.Cancelled || State == RegenState.Failed;
    /// <summary>Set when the request ends (completed, cancelled or failed after starting).</summary>
    public RegenReport? Report { get; internal set; }

    internal RegenTicket(int id, string reason, RegenOptions options)
    {
        Id = id;
        Reason = reason ?? "";
        Options = options;
    }

    public override string ToString() => $"#{Id} {State} {ZonesDone}/{ZonesTotal} zones ({Reason}){(Message.Length > 0 ? " - " + Message : "")}";
}

/// <summary>
/// What a regeneration of some zones would do, found without changing anything (<see cref="ZoneRegenerator.Preview(IEnumerable{Vector2s}, RegenOptions?)"/>). The scan runs in
/// pieces inside a few milliseconds of each frame, so the answer arrives some frames later: read <see cref="IsComplete"/>, or wait for <see cref="Completed"/>. The decisions are
/// those of a real run (the same code looks at each unit): what is left alone and why, what would go, which locations would be placed again or moved. Location fits are judged against
/// the world generator as it is when the scan looks at them, so make the preview after a rebuild has finished.
/// </summary>
public sealed class ZoneRegenPreview
{
    private readonly List<Vector2s> reset = new List<Vector2s>();
    private readonly List<Vector2s> cleared = new List<Vector2s>();
    private readonly List<RegenSkip> skipped = new List<RegenSkip>();
    private readonly Dictionary<RegenSkipReason, int> byReason = new Dictionary<RegenSkipReason, int>();
    private IReadOnlyList<RegenLocationMove> moved = new List<RegenLocationMove>();

    internal readonly List<ZoneId> Zones = new List<ZoneId>();
    internal ZoneRegenerator.GameWorld? World;
    internal RegenWork? Work;
    internal RegenResult? Result;
    internal RegenPlan? Plan;
    internal IEnumerator? Steps;
    internal Stopwatch? Clock;
    internal bool Cancelled;

    public RegenOptions Options { get; }
    /// <summary>The scan has ended (finished, rejected, cancelled or stopped because the world closed). The numbers are final then; before it they only grow.</summary>
    public bool IsComplete { get; internal set; }
    /// <summary>Not accepted: a client, no world, or the world's locations are still being generated. <see cref="Message"/> says why.</summary>
    public bool Rejected { get; internal set; }
    public string Message { get; internal set; } = "";
    /// <summary>The scan was cancelled or the world closed before it saw every unit: the numbers are a lower bound.</summary>
    public bool Incomplete { get; internal set; }
    /// <summary>0..1.</summary>
    public float Progress => IsComplete ? 1f : (Result == null || Result.Total == 0 ? 0f : Math.Min(1f, Result.Done / (float)Result.Total));
    /// <summary>Zones asked for.</summary>
    public int ZonesRequested => Zones.Count;
    /// <summary>Generated zones that would be reset: emptied, no longer generated, loaded copy dropped.</summary>
    public IReadOnlyList<Vector2s> ZonesToReset => reset;
    /// <summary>Zones nobody generated that a location reaching into them would have cleared (not counted as reset).</summary>
    public IReadOnlyList<Vector2s> ZonesCleared => cleared;
    /// <summary>Zones that would be left alone, each with the reason (player builds, a location that no longer fits, not generated yet...). Capped at 5000 entries.</summary>
    public IReadOnlyList<RegenSkip> ZonesSkipped => skipped;
    public int ZonesSkippedNotListed { get; private set; }
    /// <summary>How many zones would be left alone for each reason (all of them, also past the cap of the list).</summary>
    public IReadOnlyDictionary<RegenSkipReason, int> SkippedByReason => byReason;
    /// <summary>Zones nobody asked for that a location shared with a requested zone pulls in.</summary>
    public int ZonesPulledIn { get; private set; }
    /// <summary>Natural objects that would be destroyed.</summary>
    public long ObjectsToRemove { get; private set; }
    /// <summary>Objects of the reset zones that stay (players, what players built, tombstones, tamed animals, ground edits, item drops).</summary>
    public long ObjectsKept { get; private set; }
    /// <summary>Of the zones that would be reset, those that are loaded now (they generate again at once), and the objects they would lose.</summary>
    public int LoadedZones { get; private set; }
    public long LoadedObjectsToRemove { get; private set; }
    /// <summary>Placed locations that would be un-placed (and placed again by the game).</summary>
    public int LocationsToUnplace { get; private set; }
    /// <summary>... of which would be moved inside their zone first, with name, from, to and distance.</summary>
    public IReadOnlyList<RegenLocationMove> LocationsMovedDetail => moved;
    /// <summary>... of which would be placed although they no longer fit the ground (<see cref="InvalidLocations.PlaceAnyway"/>).</summary>
    public int LocationsMisfit { get; private set; }
    /// <summary>A rough time on a quiet machine (a fixed cost per zone plus the removal of its objects); slower while other players are connected.</summary>
    public double EstimatedSeconds { get; private set; }
    public string Summary { get; private set; } = "";
    /// <summary>Seconds the scan itself took.</summary>
    public double ScanSeconds { get; private set; }

    /// <summary>Fired once, on the main thread, when the scan ends.</summary>
    public event Action<ZoneRegenPreview>? Completed;

    internal ZoneRegenPreview(RegenOptions options) { Options = options; }

    /// <summary>Stops the scan; the numbers so far stay (<see cref="Incomplete"/>).</summary>
    public void Cancel() => ZoneRegenerator.CancelPreview(this);

    // The numbers of the scan so far (taken when it ends).
    internal void Fill(RegenResult r, RegenPlan plan, bool otherPlayers)
    {
        reset.Clear(); cleared.Clear(); skipped.Clear(); byReason.Clear();
        reset.AddRange(ZoneRegenerator.ToVectors(r.Reset));
        cleared.AddRange(ZoneRegenerator.ToVectors(r.Cleared));
        ZonesSkippedNotListed = 0;
        foreach (ZoneSkip s in r.Skipped)
        {
            byReason.TryGetValue(s.Reason, out int n);
            byReason[s.Reason] = n + 1;
            if (skipped.Count >= 5000) { ZonesSkippedNotListed++; continue; }
            skipped.Add(new RegenSkip(new Vector2s(s.Zone.X, s.Zone.Z), s.Reason, s.Detail));
        }
        ZonesPulledIn = plan.PulledIn;
        ObjectsToRemove = r.Removed;
        ObjectsKept = r.Kept;
        LoadedZones = r.PreviewLoadedZones;
        LoadedObjectsToRemove = r.PreviewLoadedObjects;
        LocationsToUnplace = r.LocationsUnplaced.Count;
        moved = RegenLocationMove.From(r.MovedDetail);
        LocationsMisfit = r.LocationsMisfit.Count;
        EstimatedSeconds = RegenEstimate.Seconds(r.Reset.Count, r.Removed, otherPlayers);
        Summary = RegenText.PreviewSummary(r, EstimatedSeconds, plan.PulledIn);
    }

    internal void Finish(double scanSeconds)
    {
        ScanSeconds = scanSeconds;
        IsComplete = true;
        try { Completed?.Invoke(this); }
        catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[ZoneRegenerator] A preview's Completed handler failed: {ex.Message}"); }
    }
}

public static class ZoneRegenerator
{
    // ------------------------------------------------------------------------------------------------------------ public API

    /// <summary>
    /// Server / host only. Resets and repopulates the given zones (see the type comment). Returns at once with a ticket: Rejected on a client or
    /// without a world, otherwise Queued, then Running, then Completed. Requests with the same options that are made while one is still waiting
    /// are merged into it (the same ticket comes back).
    /// </summary>
    public static RegenTicket Request(IEnumerable<Vector2s> zones, string reason, bool includeProtected = false)
        => Request(zones, reason, new RegenOptions { IncludeProtected = includeProtected });

    public static RegenTicket Request(IEnumerable<Vector2s> zones, string reason, RegenOptions options)
    {
        options ??= new RegenOptions();
        var ticket = new RegenTicket(nextTicketId++, reason, options);
        try
        {
            if (!CanRun(out string why)) return Reject(ticket, why);
            RefreshWorldBounds();

            var ids = new List<ZoneId>();
            if (zones != null)
                foreach (Vector2s z in zones) ids.Add(new ZoneId(z.x, z.y));
            if (ids.Count == 0) return Reject(ticket, "no zones were given");

            EnsureInstalled();

            // Edits come in bursts (a slider drag, a series of design steps): merge into the request that has not started yet.
            RegenTicket? last = queue.Count > 0 ? queue[queue.Count - 1] : null;
            if (last != null && last.State == RegenState.Queued && last.Options.SameAs(options))
            {
                foreach (ZoneId z in ids) if (last.ZoneSet.Add(z)) last.Zones.Add(z);
                last.MergedRequests++;
                Raise(last);
                return last;
            }

            foreach (ZoneId z in ids) if (ticket.ZoneSet.Add(z)) ticket.Zones.Add(z);
            ticket.State = RegenState.Queued;
            queue.Add(ticket);
            Raise(ticket);
            return ticket;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ZoneRegenerator] Request failed: {ex}");
            return Reject(ticket, "internal error: " + ex.Message);
        }
    }

    /// <summary>A rectangle with more zones than this is listed by the zones that are generated in it (the others would only be skipped as not generated yet).</summary>
    public const int MaxListedZones = 65536;

    /// <summary>
    /// The zones whose 64 m squares intersect the rectangle (Rect.x / Rect.y are world X / Z), clipped to the sector grid of this world (zone ids -256..255 in the game's own sectors, wider in a
    /// large world: see <see cref="ZoneMin"/>). A rectangle of more than <see cref="MaxListedZones"/> zones (a whole 100 km world is 9.8 million) lists only the zones that are generated in it,
    /// which is all a regeneration would do anyway; one of fewer lists them all, so that the report can name the ones that are not generated yet.
    /// </summary>
    public static IReadOnlyList<Vector2s> ZonesIn(Rect areaXZ)
    {
        RefreshWorldBounds();
        if (ZoneMath.CountZonesIn(areaXZ.xMin, areaXZ.yMin, areaXZ.xMax, areaXZ.yMax) > MaxListedZones) return GeneratedZonesIn(areaXZ);
        return ToVectors(ZoneMath.ZonesIn(areaXZ.xMin, areaXZ.yMin, areaXZ.xMax, areaXZ.yMax, MaxListedZones));
    }

    /// <summary>
    /// The zones of the world that are generated, inside the rectangle (null: the whole world), ordered by zone x then z. Cheap for a rectangle of any size, because it walks the generated
    /// zones, not the rectangle's: the way to ask for "everything the players have explored in this area", on a world of any size. Empty without a world.
    /// </summary>
    public static IReadOnlyList<Vector2s> GeneratedZonesIn(Rect? areaXZ)
    {
        RefreshWorldBounds();
        var list = new List<Vector2s>();
        ZoneSystem? zs = ZoneSystem.instance;
        if (zs == null || zs.m_generatedZones == null) return list;
        int x0 = ZoneMath.Min, x1 = ZoneMath.Max, z0 = ZoneMath.Min, z1 = ZoneMath.Max;
        if (areaXZ.HasValue)
        {
            Rect r = areaXZ.Value;
            if (!ZoneMath.Bounds(r.xMin, r.yMin, r.xMax, r.yMax, out x0, out x1, out z0, out z1)) return list;
        }
        foreach (Vector2s z in zs.m_generatedZones)
            if (z.x >= x0 && z.x <= x1 && z.y >= z0 && z.y <= z1) list.Add(z);
        list.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
        return list;
    }

    /// <summary>The zone ids the running world reaches, on each axis: the game's own -256..255, or wider for a large world (WorldSize). What a zone outside of is skipped as OutOfRange.</summary>
    public static int ZoneMin { get { RefreshWorldBounds(); return ZoneMath.Min; } }
    public static int ZoneMax { get { RefreshWorldBounds(); return ZoneMath.Max; } }

    /// <summary>The square, in world X / Z (Rect.x / Rect.y), that holds the whole world: its disc plus its edge. Vanilla: 21 km across; a 100 km world: 204 km.</summary>
    public static Rect WorldRectXZ
    {
        get
        {
            float r = WorldSize.Current.TotalRadius;
            if (float.IsNaN(r) || r <= 0f) r = 10500f;
            return new Rect(-r, -r, 2f * r, 2f * r);
        }
    }

    // The zone limits follow the running world's size (the game's own 512 x 512 sectors reach 16.4 km; a larger world has wider sectors, patched in by the Director's world-size layer).
    internal static void RefreshWorldBounds()
    {
        try
        {
            WorldGeometry g = WorldSize.Current;
            if (!g.WideSectors || float.IsNaN(g.TotalRadius))
            {
                ZoneMath.ResetLimits();
                return;
            }
            int half = (int)Math.Ceiling((g.TotalRadius + 32.0) / ZoneMath.ZoneSize) + 1;       // one zone of margin past the edge
            ZoneMath.SetLimits(-half, half);
        }
        catch (Exception)
        {
            ZoneMath.ResetLimits();
        }
    }

    /// <summary>The zone a world position is in (the game's own rule).</summary>
    public static Vector2s ZoneOf(Vector3 position) => ZoneSystem.GetZone(position);

    /// <summary>The (2 * radius + 1) squared zones around a position.</summary>
    public static IReadOnlyList<Vector2s> ZonesAround(Vector3 position, int zoneRadius)
    {
        Vector2s c = ZoneSystem.GetZone(position);
        var list = new List<Vector2s>();
        int r = Math.Max(0, Math.Min(zoneRadius, 32));
        for (int dz = -r; dz <= r; dz++)
            for (int dx = -r; dx <= r; dx++)
                list.Add(new Vector2s(c.x + dx, c.y + dz));
        return list;
    }

    /// <summary>
    /// What <see cref="Request(IEnumerable{Vector2s}, string, RegenOptions)"/> with the same zones and options would do, found without changing anything: the zones that would be reset, the
    /// zones that would be left alone with the reason (player builds, a location that no longer fits...), how many objects would go and stay, the locations that would move, and a time estimate.
    /// Server / host only (a client gets a preview that is <see cref="ZoneRegenPreview.Rejected"/>). Cheap: the scan runs in pieces inside a few milliseconds of each frame, one preview at a time and
    /// never while a regeneration runs, so the result arrives some frames later: poll <see cref="ZoneRegenPreview.IsComplete"/> or use the overload with a callback. A whole-world scan takes seconds;
    /// <see cref="ZoneRegenPreview.Progress"/> says how far it is and <see cref="ZoneRegenPreview.Cancel"/> stops it.
    /// </summary>
    public static ZoneRegenPreview Preview(IEnumerable<Vector2s> zones, RegenOptions? options = null) => Preview(zones, options, null);

    /// <summary>The same, and <paramref name="done"/> is called on the main thread when the scan ends (at once for a preview that is rejected).</summary>
    public static ZoneRegenPreview Preview(IEnumerable<Vector2s> zones, RegenOptions? options, Action<ZoneRegenPreview>? done)
    {
        var preview = new ZoneRegenPreview(options ?? new RegenOptions());
        if (done != null) preview.Completed += done;
        try
        {
            if (!CanRun(out string why)) return RejectPreview(preview, why);
            RefreshWorldBounds();
            if (zones != null)
            {
                var seen = new HashSet<ZoneId>();
                foreach (Vector2s z in zones)
                {
                    var id = new ZoneId(z.x, z.y);
                    if (seen.Add(id)) preview.Zones.Add(id);
                }
            }
            if (preview.Zones.Count == 0) return RejectPreview(preview, "no zones were given");
            EnsureInstalled();
            previewQueue.Add(preview);
            return preview;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ZoneRegenerator] Preview failed: {ex}");
            return RejectPreview(preview, "internal error: " + ex.Message);
        }
    }

    /// <summary>Fired once when a request ends after it started (completed, cancelled or failed). The report is also on the ticket.</summary>
    public static event Action<RegenReport>? Completed;

    /// <summary>Fired when a ticket changes state, and while it runs (at most four times a second).</summary>
    public static event Action<RegenTicket>? TicketChanged;

    /// <summary>
    /// Fired each time zones were reset (several at a time: the zones of one unit). Modules that remember per-zone work forget it here (for
    /// example BetterRoutes' auto-carve "done" set, so it carves regenerated zones again). Handlers must not throw and should be quick.
    /// </summary>
    public static event Action<IReadOnlyList<Vector2s>>? ZonesReset;

    /// <summary>The ticket being worked on, if any.</summary>
    public static RegenTicket? Current => current;
    public static int QueuedCount => queue.Count;
    public static bool IsBusy => current != null || queue.Count > 0;
    /// <summary>The report of the last request that ended after it started.</summary>
    public static RegenReport? LastReport { get; private set; }

    /// <summary>A one-line status for a UI: idle, or how far the running request is.</summary>
    public static string StatusLine
    {
        get
        {
            RegenTicket? c = current;
            if (c != null)
                return c.Result == null || c.Result.Total == 0
                    ? $"Zone regeneration #{c.Id}: preparing ({queue.Count} more queued)..."
                    : $"Zone regeneration #{c.Id}: {c.Result.Percent}% ({c.Result.Done}/{c.Result.Total} zones, {c.Result.Removed:N0} objects removed){(queue.Count > 0 ? $", {queue.Count} more queued" : "")}";
            if (queue.Count > 0) return queue[0].Message.Length > 0 ? $"Zone regeneration: {queue[0].Message} ({queue.Count} request(s) queued)." : $"Zone regeneration: {queue.Count} request(s) queued.";
            return LastReport != null ? LastReport.Summary : "Zone regeneration: idle.";
        }
    }

    /// <summary>
    /// Cancels a ticket. A queued one just leaves the queue; a running one finishes the unit it is emptying (a zone is never left half empty and
    /// generated) and stops. Returns false when the ticket had already ended.
    /// </summary>
    public static bool Cancel(RegenTicket ticket)
    {
        if (ticket == null || ticket.IsFinished) return false;
        if (ticket.State == RegenState.Queued)
        {
            queue.Remove(ticket);
            ticket.State = RegenState.Cancelled;
            ticket.Message = "cancelled before it started";
            Raise(ticket);
            return true;
        }
        if (ReferenceEquals(ticket, current))
        {
            try { ticket.Work?.Stop("cancelled"); }
            catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[ZoneRegenerator] Stopping the run failed: {ex.Message}"); }
            EndCurrent(RegenState.Cancelled, "cancelled");
            return true;
        }
        return false;
    }

    /// <summary>Cancels everything, running and queued.</summary>
    public static void CancelAll()
    {
        foreach (RegenTicket t in queue.ToArray()) Cancel(t);
        if (current != null) Cancel(current);
        foreach (ZoneRegenPreview p in previewQueue.ToArray()) CancelPreview(p);
        if (previewing != null) CancelPreview(previewing);
    }

    internal static void CancelPreview(ZoneRegenPreview preview)
    {
        if (preview == null || preview.IsComplete) return;
        preview.Cancelled = true;
        preview.Incomplete = true;
        if (previewQueue.Remove(preview))
        {
            preview.Message = "cancelled before it started";
            preview.Finish(0.0);
            return;
        }
        if (ReferenceEquals(preview, previewing)) EndPreview(preview);
    }

    // ---- what other modules can declare

    /// <summary>
    /// Objects carrying a non-empty string under this ZDO key are treated as built by BetterWorlds (they stay, and their zone is protected). Example: BetterTowns marks
    /// the pieces and the people of a baked town with "bw_town" / "bw_garrison".
    /// </summary>
    public static void ProtectStringKey(string zdoKey)
    {
        if (string.IsNullOrEmpty(zdoKey)) return;
        int hash = zdoKey.GetStableHashCode();
        if (!stringKeys.Contains(hash)) stringKeys.Add(hash);
    }

    /// <summary>A prefab (by name) that is a player's by what it is: it stays and protects its zone.</summary>
    public static void ProtectPrefab(string prefabName) => PrefabRules.Add(prefabName);

    /// <summary>Any other rule: return true for an object that must stay and protect its zone. Called for every object of a zone being looked at: keep it cheap.</summary>
    public static void AddProtectionRule(Func<ZDO, bool> rule)
    {
        if (rule != null && !rules.Contains(rule)) rules.Add(rule);
    }

    /// <summary>
    /// Protection that is data, not an object: baked buildings drawn from a layer file have no ZDO to carry a mark. A zone for which ANY registered rule returns text counts as holding a player's build:
    /// a regeneration leaves it alone and reports it (<see cref="RegenSkipReason.Protected"/>, the text as detail) unless "include protected" is asked for, the zones within the protect radius
    /// are left alone too, and a preview lists it, so the editor's "these zones hold builds" confirmation names it. The rule runs on the main thread, once per zone and run: keep it a dictionary lookup.
    /// </summary>
    public static void AddZoneProtectionRule(Func<Vector2s, string?> rule)
    {
        if (rule == null) return;
        lock (zoneRules) { if (!zoneRules.Contains(rule)) zoneRules.Add(rule); }
    }

    public static void RemoveZoneProtectionRule(Func<Vector2s, string?> rule)
    {
        if (rule == null) return;
        lock (zoneRules) zoneRules.Remove(rule);
    }

    /// <summary>The first text a zone rule gives for this zone, or null. A rule that throws is logged once and skipped.</summary>
    internal static string? DataProtectionOf(Vector2s zone)
    {
        Func<Vector2s, string?>[] list;
        lock (zoneRules) { if (zoneRules.Count == 0) return null; list = zoneRules.ToArray(); }
        foreach (var rule in list)
        {
            try
            {
                string? text = rule(zone);
                if (!string.IsNullOrEmpty(text)) return text;
            }
            catch (Exception ex)
            {
                if (zoneRuleFaults.Add(rule)) BetterWorldsDirector.Log?.LogWarning($"[ZoneRegenerator] A zone protection rule failed and is ignored for that zone: {ex.Message}");
            }
        }
        return null;
    }

    /// <summary>
    /// Why a zone must not be built over, or null: the first text a zone protection rule gives (<see cref="AddZoneProtectionRule"/>: baked town data), else a short description of the first object in the
    /// zone that the regeneration would protect (a player's piece, a tombstone, a ward, bed or portal, a mark registered with <see cref="ProtectStringKey"/> or <see cref="AddProtectionRule"/>, a player
    /// inside an interior). Only this zone is looked at (no protect radius). Cross-owner addition made by the Dungeons module (P2): a public read over the existing protection rules, no new behaviour.
    /// </summary>
    public static string? ProtectionOf(Vector2s zone)
    {
        string? data = DataProtectionOf(zone);
        if (data != null) return data;
        RegenPolicy policy = new RegenOptions().ToPolicy();
        foreach (ZDO zdo in ZdosIn(zone))
        {
            ObjKind kind = KindOf(zdo, ZDOID.None);
            if (!ZoneRegenRules.Protects(kind, policy)) continue;
            if ((kind & ObjKind.Tombstone) != 0) return "a tombstone stands in the zone";
            if ((kind & ObjKind.Player) != 0) return "a player is inside";
            if ((kind & ObjKind.Piece) != 0) return "a player's build stands in the zone";
            if ((kind & ObjKind.Build) != 0) return "a baked build stands in the zone";
            return "a ward, bed, portal or cultivated crop stands in the zone";
        }
        return null;
    }

    /// <summary>Whether the zone has been generated in this world (false without a world). For modules that sweep generated zones.</summary>
    public static bool IsGenerated(Vector2s zone)
    {
        try { return ZoneSystem.instance != null && ZoneSystem.instance.m_generatedZones.Contains(zone); }
        catch { return false; }
    }

    /// <summary>The objects whose position is in the zone (the game's own sector list and portal list, each by its position; correct in every sector scheme). Empty without a world.</summary>
    public static IReadOnlyList<ZDO> ZdosIn(Vector2s zone)
    {
        ZDOMan? man = ZDOMan.instance;
        return man == null ? new List<ZDO>() : ZdosIn(man, zone);
    }

    // ------------------------------------------------------------------------------------------------------------ state

    private static readonly List<Func<Vector2s, string?>> zoneRules = new List<Func<Vector2s, string?>>();
    private static readonly HashSet<Func<Vector2s, string?>> zoneRuleFaults = new HashSet<Func<Vector2s, string?>>();
    private static int nextTicketId = 1;
    private static readonly List<ZoneRegenPreview> previewQueue = new List<ZoneRegenPreview>();
    private static ZoneRegenPreview? previewing;
    private static readonly List<RegenTicket> queue = new List<RegenTicket>();
    private static RegenTicket? current;
    private static readonly List<int> stringKeys = new List<int>();
    private static readonly List<Func<ZDO, bool>> rules = new List<Func<ZDO, bool>>();
    private static bool installed;
    private static bool saveHook;
    private static float lastProgressEvent;

    private static RegenTicket Reject(RegenTicket ticket, string why)
    {
        ticket.State = RegenState.Rejected;
        ticket.Message = why;
        BetterWorldsDirector.Log?.LogInfo($"[ZoneRegenerator] Request '{ticket.Reason}' rejected: {why}");
        Raise(ticket);
        return ticket;
    }

    private static ZoneRegenPreview RejectPreview(ZoneRegenPreview preview, string why)
    {
        preview.Rejected = true;
        preview.Message = why;
        preview.Incomplete = true;
        BetterWorldsDirector.Log?.LogInfo($"[ZoneRegenerator] A preview was rejected: {why}");
        preview.Finish(0.0);
        return preview;
    }

    private static bool OtherPlayersConnected()
    {
        ZNet? net = ZNet.instance;
        if (net == null) return false;
        foreach (ZNetPeer peer in net.GetPeers())
            if (peer.IsReady()) return true;
        return false;
    }

    // One preview at a time, a few milliseconds of each frame, and never while a regeneration runs (it changes what is there).
    private static void TickPreview()
    {
        if (current != null) return;
        try
        {
            if (previewing == null)
            {
                if (previewQueue.Count == 0) return;
                ZoneRegenPreview next = previewQueue[0];
                previewQueue.RemoveAt(0);
                if (!CanRun(out string why))
                {
                    RejectPreview(next, why);
                    return;
                }
                ZoneSystem zs = ZoneSystem.instance;
                var world = new GameWorld();
                var result = new RegenResult();
                RefreshWorldBounds();
                RegenPlan plan = RegenPlanner.Plan(next.Zones, world.IsGenerated, PlacedLocations(zs), Focus(ZNet.instance), world.InRange);
                var budget = new RegenBudget(1_000_000, RegenBudget.MillisecondsPerFrame);
                var work = new RegenWork(world, plan, next.Options.ToPolicy(), budget, result, previewOnly: true);
                world.Errors = () => result.Errors++;
                next.World = world;
                next.Result = result;
                next.Plan = plan;
                next.Work = work;
                next.Steps = work.PreviewSteps();
                next.Clock = Stopwatch.StartNew();
                previewing = next;
            }
            ZoneRegenPreview p = previewing;
            if (p.World == null || !p.World.Alive)
            {
                if (p.Result != null) p.Result.Aborted = true;
                EndPreview(p);
                return;
            }
            bool more;
            try { more = p.Steps!.MoveNext(); }
            catch (Exception ex)
            {
                BetterWorldsDirector.Log?.LogError($"[ZoneRegenerator] A preview stopped: {ex}");
                if (p.Result != null) p.Result.Errors++;
                p.Message = "stopped by an error: " + ex.Message;
                EndPreview(p);
                return;
            }
            if (!more) EndPreview(p);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ZoneRegenerator] TickPreview failed: {ex}");
            previewing = null;
        }
    }

    private static void EndPreview(ZoneRegenPreview p)
    {
        if (ReferenceEquals(previewing, p)) previewing = null;
        try
        {
            if (p.Result != null && p.Plan != null)
            {
                if (p.Result.Aborted) p.Incomplete = true;
                p.Fill(p.Result, p.Plan, OtherPlayersConnected());
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ZoneRegenerator] Building a preview's numbers failed: {ex}");
            p.Incomplete = true;
        }
        p.Finish(p.Clock?.Elapsed.TotalSeconds ?? 0.0);
    }

    private static void Raise(RegenTicket ticket)
    {
        try { TicketChanged?.Invoke(ticket); }
        catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[ZoneRegenerator] A TicketChanged handler failed: {ex.Message}"); }
    }

    private static bool CanRun(out string why)
    {
        ZNet? net = ZNet.instance;
        if (net == null || ZoneSystem.instance == null || ZDOMan.instance == null || ZNetScene.instance == null)
        {
            why = "no world is loaded";
            return false;
        }
        if (!net.IsServer())
        {
            why = "zone regeneration runs on the machine that runs the world (single player, the host or the dedicated server), not on a client";
            return false;
        }
        if (IsLegacyWorld())
        {
            why = "Better Continents owns this world's generation; use BC's own zone tools or upgrade to v13";
            return false;
        }
        if (!ZoneSystem.instance.LocationsGenerated)
        {
            why = "the world's locations are still being generated";
            return false;
        }
        why = "";
        return true;
    }

    // A Better Continents v11/v12 world (any BC world, with or without BC10 installed) is generated and reset by BC10 (its own ZoneReset / ZoneRegen):
    // classified once per running world and remembered.
    private static ZoneSystem? legacyCheckedFor;
    private static bool legacyWorld;

    private static bool IsLegacyWorld()
    {
        ZoneSystem? zs = ZoneSystem.instance;
        if (!ReferenceEquals(legacyCheckedFor, zs))
        {
            legacyCheckedFor = zs;
            try { legacyWorld = LegacyContinents.Classify(ZNet.World).Kind != LegacyKind.None; }
            catch (Exception ex)
            {
                legacyWorld = false;
                BetterWorldsDirector.Log?.LogWarning($"[ZoneRegenerator] Could not classify the world for Better Continents: {ex.Message}");
            }
        }
        return legacyWorld;
    }

    internal static List<Vector2s> ToVectors(IEnumerable<ZoneId> zones)
    {
        var list = new List<Vector2s>();
        foreach (ZoneId z in zones) list.Add(new Vector2s(z.X, z.Z));
        return list;
    }

    // ------------------------------------------------------------------------------------------------------------ installation

    private static void EnsureInstalled()
    {
        if (installed) return;
        installed = true;
        try
        {
            // The Director patches every patch class of its assembly when it starts, this one too: only patch it here when that did not happen (twice would run the prefix twice).
            Patches? existing = Harmony.GetPatchInfo(AccessTools.Method(typeof(ZNet), "SaveWorld"));
            bool already = false;
            if (existing != null)
                foreach (Patch prefix in existing.Prefixes)
                    if (prefix.PatchMethod != null && prefix.PatchMethod.DeclaringType == typeof(ZoneRegenSavePatch)) { already = true; break; }
            if (!already)
            {
                var harmony = new Harmony("com.wubarrk.betterworlds.zoneregen");
                harmony.PatchAll(typeof(ZoneRegenSavePatch));
            }
            saveHook = true;
        }
        catch (Exception ex)
        {
            saveHook = false;
            BetterWorldsDirector.Log?.LogError($"[ZoneRegenerator] The save hook could not be applied ({ex.Message}). Each unit of zones is emptied and finished in a single frame instead, so that a save can never see half of it.");
        }
        try
        {
            var go = new GameObject("BetterWorlds.ZoneRegenerator") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<ZoneRegenDriver>();
        }
        catch (Exception ex)
        {
            installed = false;
            BetterWorldsDirector.Log?.LogError($"[ZoneRegenerator] The worker object could not be created: {ex}");
        }
    }

    internal sealed class ZoneRegenDriver : MonoBehaviour
    {
        private void Update() => Tick();
    }

    // ------------------------------------------------------------------------------------------------------------ the loop

    internal static void Tick()
    {
        UpdatePlayerHold();
        TickPreview();
        try
        {
            if (current == null)
            {
                if (queue.Count > 0) StartNext();
                return;
            }
            RegenTicket ticket = current;
            if (ticket.World == null || !ticket.World.Alive)
            {
                WorldGone(ticket);
                return;
            }
            bool more;
            try
            {
                more = ticket.Steps!.MoveNext();
            }
            catch (Exception ex)
            {
                BetterWorldsDirector.Log?.LogError($"[ZoneRegenerator] The regeneration stopped: {ex}");
                if (ticket.Result != null) ticket.Result.Errors++;
                try { ticket.Work?.Stop("stopped by an error"); } catch (Exception ex2) { BetterWorldsDirector.Log?.LogError($"[ZoneRegenerator] ... and finishing the unit under way failed: {ex2}"); }
                EndCurrent(RegenState.Failed, "stopped by an error, see the log: " + ex.Message);
                return;
            }
            if (!more)
            {
                EndCurrent(RegenState.Completed, "");
                return;
            }
            if (Time.unscaledTime - lastProgressEvent > 0.25f)
            {
                lastProgressEvent = Time.unscaledTime;
                Raise(ticket);
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ZoneRegenerator] Tick failed: {ex}");
        }
    }

    // A request waits while the world's biomes or heights are being rebuilt (BiomeGridRebuilder, RebuildScheduler): the zones it empties generate again at once,
    // and what they place must see the NEW ground. The design-mode pipeline runs its regeneration stage after both are idle anyway; this keeps every other
    // caller (the Locations tab, a console command, another module) from racing them. A rebuild that never ends does not hold the request for ever.
    private const float MaxRebuildWaitSeconds = 600f;
    private static float waitingSince = -1f;

    private static bool RebuildBusy(out string what)
    {
        what = "";
        try
        {
            if (BiomeGridRebuilder.IsBusy) { what = "the biome rebuild"; return true; }
            if (RebuildScheduler.IsBusy) { what = "the terrain rebuild"; return true; }
        }
        catch (Exception)
        {
            // (a rebuilder that cannot be asked holds nothing up)
        }
        return false;
    }

    private static void StartNext()
    {
        RegenTicket ticket = queue[0];
        if (RebuildBusy(out string busyWith))
        {
            float now = Time.realtimeSinceStartup;
            if (waitingSince < 0f)
            {
                waitingSince = now;
                BetterWorldsDirector.Log?.LogInfo($"[ZoneRegenerator] #{ticket.Id} waits for {busyWith} to finish, so that the zones generate on the new ground.");
            }
            if (now - waitingSince < MaxRebuildWaitSeconds)
            {
                string waiting = "waiting for " + busyWith + " to finish";
                if (ticket.Message != waiting)
                {
                    ticket.Message = waiting;
                    Raise(ticket);
                }
                return;
            }
            BetterWorldsDirector.Log?.LogWarning($"[ZoneRegenerator] #{ticket.Id}: {busyWith} has not finished in {MaxRebuildWaitSeconds:0} s; going on.");
        }
        waitingSince = -1f;
        queue.RemoveAt(0);
        ticket.Message = "";
        if (previewing != null)
        {
            // (a preview that is half way when the world starts changing would add up two different worlds: it ends here, as incomplete)
            previewing.Incomplete = true;
            previewing.Message = "a regeneration started while the scan was running";
            EndPreview(previewing);
        }
        if (!CanRun(out string why))
        {
            ticket.State = RegenState.Failed;
            ticket.Message = why;
            Raise(ticket);
            return;
        }

        ZoneSystem zs = ZoneSystem.instance;
        ZNet net = ZNet.instance;
        var world = new GameWorld();
        var result = new RegenResult();
        RefreshWorldBounds();
        RegenPlan plan = RegenPlanner.Plan(ticket.Zones, world.IsGenerated, PlacedLocations(zs), Focus(net), world.InRange);
        var budget = new RegenBudget(ObjectsPerFrameNow, RegenBudget.MillisecondsPerFrame);
        var work = new RegenWork(world, plan, ticket.Options.ToPolicy(), budget, result, atomic: !saveHook);

        ticket.World = world;
        ticket.Result = result;
        ticket.Plan = plan;
        ticket.Work = work;
        ticket.Steps = work.Steps();
        ticket.Clock = Stopwatch.StartNew();
        ticket.State = RegenState.Running;
        current = ticket;
        world.Errors = () => result.Errors++;
        BetterWorldsDirector.Log?.LogInfo($"[ZoneRegenerator] #{ticket.Id} '{ticket.Reason}': {ticket.ZonesRequested} zone(s) asked for, {plan.ZonesToReset} generated zone(s) to reset in {plan.Units.Count} unit(s), {plan.Skipped.Count} skipped up front (includeProtected={ticket.Options.IncludeProtected}).");
        Raise(ticket);
    }

    private static void WorldGone(RegenTicket ticket)
    {
        if (ticket.Result != null) ticket.Result.Aborted = true;
        foreach (RegenTicket q in queue.ToArray())
        {
            queue.Remove(q);
            q.State = RegenState.Cancelled;
            q.Message = "the world closed";
            Raise(q);
        }
        EndCurrent(RegenState.Failed, "the world closed");
    }

    private static void EndCurrent(RegenState state, string message)
    {
        RegenTicket? ticket = current;
        if (ticket == null) return;
        current = null;
        ticket.State = state;
        ticket.Message = message;
        try
        {
            double seconds = ticket.Clock?.Elapsed.TotalSeconds ?? 0.0;
            if (ticket.Result != null && ticket.Plan != null)
            {
                ticket.Report = new RegenReport(ticket, ticket.Result, ticket.Plan, seconds);
                LastReport = ticket.Report;
                BetterWorldsDirector.Log?.LogInfo("[ZoneRegenerator] " + ticket.Report.Summary);
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ZoneRegenerator] Building the report failed: {ex}");
        }
        if (ticket.Result != null && ticket.Result.Reset.Count > 0) FinishTouches();
        Raise(ticket);
        if (ticket.Report != null)
        {
            try { Completed?.Invoke(ticket.Report); }
            catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[ZoneRegenerator] A Completed handler failed: {ex.Message}"); }
        }
    }

    /// <summary>ZNet.SaveWorld, first: no unit is saved half emptied. Emptied units are finished, the destroy queue is sent.</summary>
    internal static void BeforeSave()
    {
        RegenTicket? ticket = current;
        if (ticket?.Work == null) return;
        try { ticket.Work.BeforeSave(); }
        catch (Exception ex) { BetterWorldsDirector.Log?.LogError($"[ZoneRegenerator] The world could not be made ready to save: {ex}"); }
    }

    internal static int ObjectsPerFrameNow()
    {
        ZNet? net = ZNet.instance;
        bool peers = false;
        if (net != null)
            foreach (ZNetPeer peer in net.GetPeers())
                if (peer.IsReady()) { peers = true; break; }
        if (!peers)
        {
            frameFraction = 0.0;
            return RegenBudget.ObjectsPerFrame;
        }
        return RegenBudget.PerFrameWithPlayers(Time.unscaledDeltaTime, ref frameFraction);
    }

    private static double frameFraction;

    private static IEnumerable<PlacedLoc> PlacedLocations(ZoneSystem zs)
    {
        foreach (KeyValuePair<Vector2s, ZoneSystem.LocationInstance> pair in zs.m_locationInstances)
        {
            ZoneSystem.LocationInstance li = pair.Value;
            if (!li.m_placed) continue;
            float radius = li.m_location != null ? li.m_location.m_exteriorRadius : 0f;
            yield return new PlacedLoc(new ZoneId(pair.Key.x, pair.Key.y), li.m_position.x, li.m_position.z, radius);
        }
    }

    private static List<ZoneId> Focus(ZNet net)
    {
        var focus = new List<ZoneId>();
        var seen = new HashSet<ZoneId>();
        void Add(Vector3 p)
        {
            Vector2s z = ZoneSystem.GetZone(p);
            var id = new ZoneId(z.x, z.y);
            if (seen.Add(id)) focus.Add(id);
        }
        foreach (ZDO zdo in net.GetAllCharacterZDOS())
            if (zdo.GetPrefab() == PlayerPrefabHash) Add(zdo.GetPosition());
        foreach (ZNetPeer peer in net.GetPeers())
            if (peer.IsReady() && peer.GetRefPos() != Vector3.zero) Add(peer.GetRefPos());
        Vector3 reference = net.GetReferencePosition();
        if (reference != Vector3.zero) Add(reference);
        return focus;
    }

    private static readonly int PlayerPrefabHash = PrefabRules.Player.GetStableHashCode();

    // ------------------------------------------------------------------------------------------------------------ after the work

    private static void FinishTouches()
    {
        try
        {
            if (ClutterSystem.instance != null) ClutterSystem.instance.ClearAll();           // the grass was cut from the old ground
            if (Minimap.instance != null) Minimap.instance.UpdateLocationPins(1000f);        // the location icons follow the locations that are placed
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[ZoneRegenerator] Redrawing grass and map pins failed: {ex.Message}");
        }
    }

    // The player at this machine may stand in a zone whose loaded copy was thrown away: until the new one is there (a fraction of a second,
    // a little longer on slow disks) nothing holds them up. Their fall is cancelled every frame, and they are lifted above the new ground after.
    private static bool holdActive;
    private static float holdStart;

    internal static void BeginPlayerHold(ZoneId zone)
    {
        Player? p = Player.m_localPlayer;
        if (p == null) return;
        Vector2s here = ZoneSystem.GetZone(p.transform.position);
        if (here.x != zone.X || here.y != zone.Z) return;
        holdActive = true;
        holdStart = Time.realtimeSinceStartup;
    }

    private static void UpdatePlayerHold()
    {
        if (!holdActive) return;
        Player? p = Player.m_localPlayer;
        float held = Time.realtimeSinceStartup - holdStart;
        if (p == null || held > 15f) { holdActive = false; return; }
        if (held > 0.25f && HasGroundAt(p.transform.position))
        {
            holdActive = false;
            TerrainEditHelper.KeepLocalPlayerAboveGround();
            return;
        }
        if (p.m_body != null) p.m_body.linearVelocity = Vector3.zero;
    }

    private static bool HasGroundAt(Vector3 point)
    {
        foreach (Heightmap hm in Heightmap.s_heightmaps)
            if (hm != null && !hm.m_isDistantLod && hm.IsPointInside(point)) return true;
        return false;
    }

    // ------------------------------------------------------------------------------------------------------------ what the objects are

    private struct PrefabInfo
    {
        public ObjKind Kind;
        public bool Creature;
        /// <summary>A crop a sapling grows into that the world also places wild (<see cref="PrefabRules.IsAmbiguousCrop"/>): a player's only on cultivated ground.</summary>
        public bool Ambiguous;
    }

    private static readonly Dictionary<int, PrefabInfo> PrefabInfos = new Dictionary<int, PrefabInfo>();
    private static ZNetScene? prefabInfoOwner;

    private static PrefabInfo InfoOf(int prefabHash)
    {
        ZNetScene? scene = ZNetScene.instance;
        if (!ReferenceEquals(prefabInfoOwner, scene))
        {
            PrefabInfos.Clear();
            prefabInfoOwner = scene;
        }
        if (PrefabInfos.TryGetValue(prefabHash, out PrefabInfo known)) return known;
        var info = new PrefabInfo();
        GameObject? prefab = scene != null ? scene.GetPrefab(prefabHash) : null;
        if (prefab != null)
        {
            info.Kind = PrefabRules.OfName(prefab.name);
            info.Ambiguous = info.Kind == ObjKind.None && PrefabRules.IsAmbiguousCrop(prefab.name);
            // Item drops expire by themselves (ItemDrop autodestroys): never destroyed here, never a reason to keep a zone.
            if (info.Kind == ObjKind.None && prefab.GetComponent<ItemDrop>() != null) info.Kind = ObjKind.KeepOnly;
            info.Creature = prefab.GetComponent<Character>() != null;
        }
        PrefabInfos[prefabHash] = info;
        return info;
    }

    private static readonly int CompilerPrefabHash = PrefabRules.TerrainCompiler.GetStableHashCode();

    /// <summary>
    /// Whether a terrain compiler's saved data holds any edit: vanilla's own (TCData: raised, lowered, levelled, painted vertices) or BetterWorlds' excess delta side table
    /// (<see cref="TerrainCompExtras.ZdoKey"/>) or HearthBelow's caves (<see cref="HearthBelowBridge"/>). Data that cannot be read counts as edits: keeping a compiler is the safe side.
    /// </summary>
    internal static bool HasGroundEdits(ZDO zdo)
    {
        byte[]? data = zdo.GetByteArray(ZDOVars.s_TCData);
        if (data != null && data.Length > 0)
        {
            byte[] raw;
            try { raw = Utils.Decompress(data); }
            catch (Exception) { return true; }
            if (TerrainCompData.HasEdits(raw)) return true;
        }
        byte[]? extra = zdo.GetByteArray(TerrainCompExtras.ZdoKey);
        return (extra != null && extra.Length > 0) || HearthBelowBridge.HoldsDigs(zdo);
    }

    internal static ObjKind KindOf(ZDO zdo, ZDOID local, GameWorld.Listing? listing = null)
    {
        PrefabInfo info = InfoOf(zdo.GetPrefab());
        long creator = zdo.GetLong(ZDOVars.s_creator, 0L);
        ObjKind byName = info.Kind;
        if (byName == ObjKind.Compiler) byName = ZoneRegenRules.CompilerKind(HasGroundEdits(zdo), HearthBelowBridge.HoldsDigs(zdo));
        else if (info.Ambiguous && listing != null)
        {
            // (a crop that grows wild as well as planted: the planter's mark when it has one, otherwise cultivated ground under it)
            Vector3 at = zdo.GetPosition();
            CultivationMask? ground = listing.Ground;
            if (ground != null && ground.IsCultivated(at.x - listing.Zone.X * ZoneMath.ZoneSize, at.z - listing.Zone.Z * ZoneMath.ZoneSize)) byName = ObjKind.ProtectedPrefab;
        }
        bool tamed = info.Creature && zdo.GetBool(ZDOVars.s_tamed);
        bool mark = false;
        for (int i = 0; i < stringKeys.Count && !mark; i++)
            if (zdo.GetString(stringKeys[i], "").Length > 0) mark = true;
        for (int i = 0; i < rules.Count && !mark; i++)
        {
            try { mark = rules[i](zdo); }
            catch { /* a broken rule protects nothing */ }
        }
        Vector3 where = zdo.GetPosition();
        float groundY = where.y > ZoneRegenRules.InteriorHeight ? GroundUnder(where, listing) : float.NaN;       // only what could be an interior needs the ground below it
        return ZoneRegenRules.Classify(byName, creator, tamed, mark, where.y, zdo.m_uid == local, groundY);
    }

    /// <summary>The ground height under a high object: sampled once per listed zone (at its centre; the margin is 3000 m), or at the object when it is looked at alone. NaN when it cannot be asked.</summary>
    private static float GroundUnder(Vector3 at, GameWorld.Listing? listing)
    {
        try
        {
            if (listing != null && listing.GroundY.HasValue) return listing.GroundY.Value;
            WorldGenerator? wg = WorldGenerator.instance;
            if (wg == null) return float.NaN;
            float h = listing != null ? wg.GetHeight((float)(listing.Zone.X * ZoneMath.ZoneSize), (float)(listing.Zone.Z * ZoneMath.ZoneSize)) : wg.GetHeight(at.x, at.z);
            if (listing != null) listing.GroundY = h;
            return h;
        }
        catch (Exception)
        {
            return float.NaN;
        }
    }

    /// <summary>
    /// The objects whose position is in the zone, found from the zone's sector list and the portal list, each by its own position. The sector is the game's own answer
    /// (<c>ZoneSystem.SectorToIndex</c>, which a large world's wide sectors replace, see the Director's WorldSize layer), never a number worked out here; a sector list holds more than one zone's
    /// objects whenever the game files several zones under one (everything beyond the sector grid shares sector 0, and a wide grid wraps), so each object is checked by its position.
    /// </summary>
    internal static List<ZDO> ZdosIn(ZDOMan man, Vector2s zone)
    {
        var result = new List<ZDO>();
        ZoneSystem.SectorIndex index = ZoneSystem.SectorToIndex(zone);
        List<ZDO>?[]? sectors = man.m_objectsBySector;
        List<ZDO>? list = sectors != null && index.Sector < sectors.Length ? sectors[index.Sector] : null;
        if (list != null)
            for (int i = 0; i < list.Count; i++)
            {
                ZDO zdo = list[i];
                if (zdo != null && zdo.IsValid() && ZoneSystem.GetZone(zdo.GetPosition()) == zone) result.Add(zdo);
            }
        if (man.m_portalObjects.TryGetValue(index, out List<ZDO>? portals))
            for (int i = 0; i < portals.Count; i++)
            {
                ZDO zdo = portals[i];
                if (zdo != null && zdo.IsValid() && ZoneSystem.GetZone(zdo.GetPosition()) == zone) result.Add(zdo);
            }
        return result;
    }

    // ------------------------------------------------------------------------------------------------------------ the game's world

    internal sealed class GameWorld : IRegenWorld
    {
        private readonly ZDOMan man = ZDOMan.instance;
        private readonly ZNet net = ZNet.instance;
        private readonly ZoneSystem zones = ZoneSystem.instance;
        // Objects queued for destruction since the last frame: until ZDOMan sends the queue an object is still in its lists and can be listed again (a spawner and its creature).
        private readonly HashSet<ZDOID> queued = new HashSet<ZDOID>();
        private int errorsLogged;

        public Action? Errors;

        public bool Alive => ZDOMan.instance == man && ZNet.instance == net && ZoneSystem.instance == zones && net != null && zones != null && ZNetScene.instance != null;

        public void NewFrame()
        {
            Flush();
        }

        public void Flush()
        {
            try { man.SendDestroyed(); }
            catch (Exception ex) { Fail("the destroy queue could not be sent", ex); }
            queued.Clear();
        }

        public bool IsGenerated(ZoneId zone) => zones.m_generatedZones.Contains(new Vector2s(zone.X, zone.Z));

        public string? DataProtectionOf(ZoneId zone) => ZoneRegenerator.DataProtectionOf(new Vector2s(zone.X, zone.Z));

        /// <summary>
        /// Whether the zone has a sector of its own in this world: inside the zone limits (the world's disc and a zone of margin) and filed by the game's own mapping under a sector other than
        /// 0, which is every zone outside the sector grid's reach (and also zone -256, -256, the one that really is sector 0). Asked of the game, so it follows whatever sectors the world runs.
        /// </summary>
        public bool InRange(ZoneId zone)
        {
            if (!ZoneMath.InSectorRange(zone)) return false;
            try
            {
                if (zone.X == -256 && zone.Z == -256) return true;
                ZoneSystem.SectorIndex index = ZoneSystem.SectorToIndex(zone.X, zone.Z);
                List<ZDO>?[]? sectors = man.m_objectsBySector;
                return index.Sector != 0u && sectors != null && index.Sector < sectors.Length;
            }
            catch (Exception)
            {
                return true;       // (a mapping that cannot be asked: the zone limits decide)
            }
        }

        public bool IsLoaded(ZoneId zone) => zones.m_zones.ContainsKey(new Vector2s(zone.X, zone.Z));

        public List<RegenObject> ObjectsIn(ZoneId zone)
        {
            IZoneListing listing = OpenListing(zone);
            var result = new List<RegenObject>(listing.Count);
            while (listing.Next(result, int.MaxValue) > 0) { }
            return result;
        }

        public IZoneListing OpenListing(ZoneId zone) => new Listing(man, zone, net.LocalPlayerCharacterID);

        /// <summary>One zone's objects, found at once (cheap: positions only) and classified on request.</summary>
        internal sealed class Listing : IZoneListing
        {
            private readonly ZDOMan man;
            private readonly ZDOID local;
            private readonly List<ZDO> zdos;
            private int at;
            private bool groundRead;
            private CultivationMask? ground;
            /// <summary>The generator's ground height at the zone's centre, once something above the interior height asked for it.</summary>
            internal float? GroundY;

            public ZoneId Zone { get; }

            internal Listing(ZDOMan man, ZoneId zone, ZDOID local)
            {
                this.man = man;
                this.local = local;
                Zone = zone;
                zdos = ZdosIn(man, new Vector2s(zone.X, zone.Z));
            }

            public int Count => zdos.Count;

            /// <summary>The zone's cultivated ground, read from its terrain compiler the first time a crop that grows wild and planted asks for it.</summary>
            public CultivationMask? Ground
            {
                get
                {
                    if (groundRead) return ground;
                    groundRead = true;
                    try
                    {
                        foreach (ZDO zdo in zdos)
                        {
                            if (zdo == null || !zdo.IsValid() || zdo.GetPrefab() != CompilerPrefabHash) continue;
                            byte[]? data = zdo.GetByteArray(ZDOVars.s_TCData);
                            if (data == null || data.Length == 0) continue;
                            ground = TerrainCompData.CultivationOf(Utils.Decompress(data));
                            break;
                        }
                    }
                    catch (Exception)
                    {
                        ground = null;      // (no cultivated ground known: a wild-or-planted crop counts as wild)
                    }
                    return ground;
                }
            }

            public int Next(List<RegenObject> into, int max)
            {
                int added = 0;
                var here = new Vector2s(Zone.X, Zone.Z);
                while (at < zdos.Count && added < max)
                {
                    ZDO zdo = zdos[at++];
                    // (The listing can span frames: a ZDO that was destroyed since is invalid, and ZDOs are pooled, so one may have been reused for something elsewhere.)
                    if (zdo == null || !zdo.IsValid()) continue;
                    Vector3 p = zdo.GetPosition();
                    if (ZoneSystem.GetZone(p) != here) continue;
                    into.Add(new RegenObject(new ObjId(zdo.m_uid.UserID, zdo.m_uid.ID), zdo.GetPrefab(), KindOf(zdo, local, this), Zone, p.x, p.z));
                    added++;
                }
                return added;
            }
        }

        public RegenObject? Find(ObjId id)
        {
            ZDO zdo = man.GetZDO(new ZDOID(id.User, id.Id));
            if (zdo == null || !zdo.IsValid()) return null;
            Vector2s z = ZoneSystem.GetZone(zdo.GetPosition());
            return new RegenObject(id, zdo.GetPrefab(), KindOf(zdo, net.LocalPlayerCharacterID), new ZoneId(z.x, z.y));
        }

        public bool Destroy(RegenObject obj, out ObjId spawned)
        {
            spawned = default;
            try
            {
                // ZDOs are pooled: look it up again, make sure it is still the same kind of object, and still not one to keep.
                ZDO zdo = man.GetZDO(new ZDOID(obj.Id.User, obj.Id.Id));
                if (zdo == null || !zdo.IsValid() || zdo.GetPrefab() != obj.Prefab) return false;
                if (ZoneRegenRules.Survives(KindOf(zdo, net.LocalPlayerCharacterID))) return false;
                if (!queued.Add(zdo.m_uid)) return false;
                // The creature this spawner holds NOW (it may have made one since it was listed); a destroyed object loses its links.
                ZDOID made = zdo.GetConnectionZDOID(ZDOExtraData.ConnectionType.Spawned);
                if (!made.IsNone()) spawned = new ObjId(made.UserID, made.ID);
                // Only the owner can destroy an object; this machine takes it over first, as the game does.
                zdo.SetOwner(ZDOMan.GetSessionID());
                ZNetView? view = ZNetScene.instance.FindInstance(zdo);
                if (view != null) ZNetScene.instance.Destroy(view.gameObject);
                else man.DestroyZDO(zdo);
                return true;
            }
            catch (Exception ex)
            {
                Fail("an object could not be destroyed", ex);
                return false;
            }
        }

        public bool HasPlacedLocation(ZoneId zone)
            => zones.m_locationInstances.TryGetValue(new Vector2s(zone.X, zone.Z), out ZoneSystem.LocationInstance li) && li.m_placed;

        public void Unplace(ZoneId zone)
        {
            var key = new Vector2s(zone.X, zone.Z);
            if (!zones.m_locationInstances.TryGetValue(key, out ZoneSystem.LocationInstance li) || !li.m_placed) return;
            float? ground = null;
            try
            {
                if (WorldGenerator.instance != null) ground = WorldGenerator.instance.GetHeight(li.m_position.x, li.m_position.z);
            }
            catch (Exception)
            {
                // the old height stays; PlaceLocations puts the location on the ground when it places it
            }
            (bool placed, float y) = LocationBookkeeping.Unplace(li.m_position.y, ground);
            li.m_placed = placed;
            li.m_position = new Vector3(li.m_position.x, y, li.m_position.z);
            zones.m_locationInstances[key] = li;      // the same registered instance, in place: nothing is added or removed
        }

        public LocationFit CheckLocation(ZoneId zone, bool findSpot)
        {
            try
            {
                var key = new Vector2s(zone.X, zone.Z);
                if (!zones.m_locationInstances.TryGetValue(key, out ZoneSystem.LocationInstance li) || !li.m_placed || li.m_location == null || WorldGenerator.instance == null)
                    return LocationFit.Ok;
                ZoneSystem.ZoneLocation loc = li.m_location;
                string problem = LocationProblem(loc, li.m_position.x, li.m_position.z);
                if (problem.Length == 0) return LocationFit.Ok;
                string name = string.IsNullOrEmpty(loc.m_prefabName) ? loc.m_name : loc.m_prefabName;
                string detail = name + " at (" + li.m_position.x.ToString("0", CultureInfo.InvariantCulture) + ", "
                                + li.m_position.z.ToString("0", CultureInfo.InvariantCulture) + "): " + problem;
                if (!findSpot) return LocationFit.Misfit(detail, name, li.m_position.x, li.m_position.z);

                // The nearest spot of the same zone (the registered instance is keyed by it) where the location fits: a grid of 4 m, nearest to its present spot first.
                double cx = zone.X * ZoneMath.ZoneSize, cz = zone.Z * ZoneMath.ZoneSize;
                var candidates = new List<Vector2>();
                for (int gz = -30; gz <= 30; gz += 4)
                    for (int gx = -30; gx <= 30; gx += 4)
                        candidates.Add(new Vector2((float)(cx + gx), (float)(cz + gz)));
                Vector2 from = new Vector2(li.m_position.x, li.m_position.z);
                candidates.Sort((a, b) => (a - from).sqrMagnitude.CompareTo((b - from).sqrMagnitude));
                foreach (Vector2 c in candidates)
                    if (LocationProblem(loc, c.x, c.y).Length == 0)
                        return LocationFit.MisfitMovable(detail, c.x, c.y, name, li.m_position.x, li.m_position.z);
                return LocationFit.Misfit(detail, name, li.m_position.x, li.m_position.z);
            }
            catch (Exception ex)
            {
                Fail("a location could not be checked against the ground", ex);
                return LocationFit.Ok;      // (what cannot be checked is not blocked)
            }
        }

        // The rules the game applied when it picked a location's spot (ZoneSystem.GenerateLocationsInZone), the ones that depend on the ground: biome, altitude (above the
        // 30 m sea level) and the terrain delta within its exterior radius. "" when the spot fits.
        private static string LocationProblem(ZoneSystem.ZoneLocation loc, float x, float z)
        {
            WorldGenerator? wg = WorldGenerator.instance;
            if (wg == null) return "";
            var p = new Vector3(x, 0f, z);
            Heightmap.Biome biome = wg.GetBiome(p);
            if ((loc.m_biome & biome) == 0)
                return "the biome is now " + biome + " and it needs " + loc.m_biome;
            float altitude = (float)((double)wg.GetHeight(x, z) - 30.0);
            if (altitude < loc.m_minAltitude || altitude > loc.m_maxAltitude)
                return "the altitude is now " + altitude.ToString("0", CultureInfo.InvariantCulture) + " m and it allows " + loc.m_minAltitude.ToString("0", CultureInfo.InvariantCulture)
                       + " to " + loc.m_maxAltitude.ToString("0", CultureInfo.InvariantCulture) + " m";
            float delta;
            using (LocationKeepOut.Bypass())        // the game's own rule: the generator's lake / river / road keep-out is for choosing a spot, not for judging a placed one
                wg.GetTerrainDelta(p, loc.m_exteriorRadius, out delta, out _);
            if (delta > loc.m_maxTerrainDelta || delta < loc.m_minTerrainDelta)
                return "the ground within " + loc.m_exteriorRadius.ToString("0", CultureInfo.InvariantCulture) + " m varies by " + delta.ToString("0.#", CultureInfo.InvariantCulture)
                       + " m and it allows " + loc.m_minTerrainDelta.ToString("0.#", CultureInfo.InvariantCulture) + " to " + loc.m_maxTerrainDelta.ToString("0.#", CultureInfo.InvariantCulture) + " m";
            return "";
        }

        public void MoveLocation(ZoneId zone, float x, float z)
        {
            var key = new Vector2s(zone.X, zone.Z);
            if (!zones.m_locationInstances.TryGetValue(key, out ZoneSystem.LocationInstance li)) return;
            li.m_position = new Vector3(x, li.m_position.y, z);
            zones.m_locationInstances[key] = li;        // the same registered instance, in place, still in its own zone
        }

        public void Ungenerate(ZoneId zone) => zones.m_generatedZones.Remove(new Vector2s(zone.X, zone.Z));

        public void RetireRoot(ZoneId zone)
        {
            var key = new Vector2s(zone.X, zone.Z);
            if (!zones.m_zones.TryGetValue(key, out var data)) return;
            GameObject? root = data.m_root;
            if (root != null)
            {
                // Object.Destroy waits for the end of the frame, and until then the dying zone is still what Heightmap.FindHeightmap answers with
                // and what a ray hits: its heightmaps leave the list now and the root is switched off (which takes its collider and its water out of reach).
                try
                {
                    foreach (Heightmap hm in root.GetComponentsInChildren<Heightmap>(true)) Heightmap.s_heightmaps.Remove(hm);
                    root.SetActive(false);
                }
                catch (Exception ex)
                {
                    Fail("a loaded zone could not be switched off before it was destroyed", ex);
                }
                BeginPlayerHold(zone);
            }
            zones.m_zones.Remove(key);
            if (root != null) UnityEngine.Object.Destroy(root);
        }

        public void NotifyReset(IReadOnlyList<ZoneId> reset)
        {
            try { ZonesReset?.Invoke(ToVectors(reset)); }
            catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[ZoneRegenerator] A ZonesReset handler failed: {ex.Message}"); }
        }

        private void Fail(string what, Exception ex)
        {
            Errors?.Invoke();
            if (++errorsLogged <= 3) BetterWorldsDirector.Log?.LogError($"[ZoneRegenerator] {what}: {ex}");
        }
    }
}

/// <summary>ZNet.SaveWorld(bool), first: it copies the world's objects (ZDOMan.PrepareSave) and the zone system's state (ZoneSystem.PrepareSave) before the save thread starts, so what must be whole has to be whole before it runs.</summary>
[HarmonyPatch(typeof(ZNet), "SaveWorld")]
internal static class ZoneRegenSavePatch
{
    [HarmonyPrefix]
    private static void Prefix() => ZoneRegenerator.BeforeSave();
}
