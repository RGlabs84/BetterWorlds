// New for BetterWorlds (ROADS-DESIGN 3.3.1, 3.5, 3.6). The loaded roads.json, its profile jobs, and how an edit reaches the world.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BepInEx.Logging;
using BetterWorlds.Director.Core;
using BetterWorlds.Routes.Core;
using UnityEngine;

namespace BetterWorlds.Routes.Roads;

/// <summary>
/// The roads of the loaded world: <c>roads.json</c> (parsed, sanitised, kept), the resolved profiles of its carving roads, and the published <see cref="RoadField"/>.
/// <list type="bullet">
/// <item>Paint and vegetation clearing need no profile: the index is published the moment the file is read (<c>OnWorldConfigLoaded</c>), on a dedicated server with nobody near as on a client.</item>
/// <item>A carving road needs the natural ground under it: resolved once in <c>OnWorldInit</c> (blocking, on several threads, before any zone is built), and again off the main thread after an edit.</item>
/// <item>The file is frozen with the world (a worldgen file): it is written and reloaded only while design mode is on (or the session unlock), or on a client when the server pushes a design update.</item>
/// </list>
/// </summary>
public static class RoadState
{
    public const string ConfigFileName = RoadNet.FileName;

    internal static ManualLogSource? Log => RouteState.Log;

    private static RoadNet net = new RoadNet();
    private static string loadedText = "";
    private static Dictionary<string, RoadProfile> profiles = new Dictionary<string, RoadProfile>(StringComparer.OrdinalIgnoreCase);
    private static bool active;                       // a real world with BetterWorlds' terrain
    private static bool legacyWorld;
    private static WorldGenerator? generator;
    private static bool profilesTried;
    private static string profileNote = "";
    private static bool lockedWarned;

    // the profile job (off the main thread)
    private static Task<Dictionary<string, RoadProfile>>? job;
    private static RoadNet? jobNet;
    private static int jobVersion;
    private static int jobStartVersion;
    private static int version;
    private static bool rebuildAfterProfile;
    private static float jobStarted;

    /// <summary>Bumped whenever the loaded roads change.</summary>
    public static int Version => version;

    /// <summary>The loaded roads (do not modify; edit through <see cref="Apply"/>).</summary>
    public static RoadNet Net => net;

    /// <summary>A real, BetterWorlds-generated world is loaded (not the menu, not a Better Continents world).</summary>
    public static bool Active => active;

    public static bool LegacyWorld => legacyWorld;

    // ------------------------------------------------------------------------------------------------------------ lifecycle

    /// <summary>OnWorldConfigLoaded: read roads.json and publish the index (paint and clearing are live from here; a carve waits for <see cref="OnWorldInit"/>).</summary>
    public static void BeginWorld(World world)
    {
        Reset();
        legacyWorld = false;
        try { legacyWorld = LegacyContinents.Classify(world).Kind != LegacyKind.None; }
        catch (Exception ex) { Log?.LogWarning($"[BetterRoutes] Could not tell whether this is a Better Continents world ({ex.Message}); assuming it is not."); }
        if (world == null || world.m_menu)
        {
            RoadField.Publish(RoadIndex.Empty, "menu world");
            return;
        }
        if (legacyWorld)
        {
            RoadField.Publish(RoadIndex.Empty, "Better Continents world: BC10 owns the terrain, roads.json is ignored");
            return;
        }
        active = true;
        Reload("world config");
        ClearMask.Begin();
        WarnOverlaps();
    }

    /// <summary>A route that also stands in roads.json is two owners of one road: the ground is not doubled (the on-load carve works from the build data's base heights) but the work is, so it is said once.</summary>
    private static void WarnOverlaps()
    {
        try
        {
            int n = 0;
            string first = "";
            foreach (RoutePath route in RouteState.Config.Routes)
                if (route != null && net.Find(route.Id) != null) { n++; if (first.Length == 0) first = route.Id; }
            if (n > 0)
                Log?.LogWarning($"[BetterRoutes] {n} road(s) are in both routes.json and roads.json (first: '{first}'). Keep each road in one of them: roads.json builds it into world generation, routes.json carves it into loaded ground.");
        }
        catch (Exception) { /* a warning only */ }
    }

    /// <summary>OnWorldInit: the world generator exists. Resolves the profile of every carving road now (blocking, several threads), before any zone is built.</summary>
    public static void OnWorldInit(WorldGenerator wg)
    {
        generator = wg;
        if (!active) return;
        RoadField.AttachWater();
        if (net.Roads.Exists(r => r.Enabled && r.Carve)) ResolveNow(wg, "world start");
        profilesTried = true;
    }

    public static void EndWorld()
    {
        Reset();
        ClearMask.End();
        RoadField.DetachWater();
        RoadField.Publish(RoadIndex.Empty, "world unloaded");
        RoadSources.Remove();
    }

    private static void Reset()
    {
        active = false;
        legacyWorld = false;
        generator = null;
        net = new RoadNet();
        loadedText = "";
        profiles = new Dictionary<string, RoadProfile>(StringComparer.OrdinalIgnoreCase);
        profilesTried = false;
        profileNote = "";
        lockedWarned = false;
        job = null;
        jobNet = null;
        rebuildAfterProfile = false;
        Interlocked.Increment(ref jobVersion);
        version++;
    }

    // ------------------------------------------------------------------------------------------------------------ reading

    /// <summary>
    /// Re-reads roads.json through the config store and publishes it. A missing file means no roads. A malformed file keeps the last good roads and leaves the file alone. False only for the malformed case.
    /// </summary>
    public static bool Reload(string reason)
    {
        string? text = WorldConfigStore.ReadText(ConfigFileName);
        if (text == null)
        {
            if (net.Roads.Count > 0 || loadedText.Length > 0) Log?.LogInfo($"[BetterRoutes] {ConfigFileName} is gone ({reason}): no roads.");
            SetNet(new RoadNet(), "", reason, notifyDesign: false);
            return true;
        }
        if (text == loadedText) return true;
        if (!RoadNet.TryParse(text, out RoadNet? parsed, out string? error, out RoadNetReport report) || parsed == null)
        {
            Log?.LogError($"[BetterRoutes] {ConfigFileName} could not be read ({error}). Keeping the last good roads; the file was not touched.");
            return false;
        }
        if (report.Changed > 0 || report.Dropped > 0 || report.BothLists)
            Log?.LogWarning($"[BetterRoutes] {ConfigFileName}: {report}.");
        if (report.NewerFormat)
            Log?.LogWarning($"[BetterRoutes] {ConfigFileName} has Format {parsed.Format}, newer than this build understands ({RoadLimits.Format}); the roads were read as far as they are understood.");
        SetNet(parsed, text, reason, notifyDesign: false);
        return true;
    }

    private static void SetNet(RoadNet next, string text, string reason, bool notifyDesign)
    {
        RoadNet old = net;
        net = next;
        loadedText = text;
        version++;
        bool carve = next.Roads.Exists(r => r.Enabled && r.Carve);
        // profiles for roads that did not change are kept (matched by id and signature in the builder)
        RoadField.Publish(RoadIndexBuilder.Build(net, profiles), reason);
        if (carve && generator != null && profilesTried)
        {
            // an edit while the world runs: the profile comes from a job, the terrain follows when it lands
            StartProfileJob(reason);
        }
        if (notifyDesign) NotifyChanged(old, next, reason);
    }

    // ------------------------------------------------------------------------------------------------------------ profiles

    private static int Threads => Math.Max(1, Math.Min(Environment.ProcessorCount, 8));

    private static void ResolveNow(WorldGenerator wg, string reason)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            RoadNet snapshot = net.Clone();
            profiles = RoadProfiles.Resolve(snapshot, profiles, (x, z) => wg.GetHeight(x, z), Threads);
            RoadField.Publish(RoadIndexBuilder.Build(net, profiles), reason + ": carve profiles");
            int samples = 0;
            foreach (RoadProfile p in profiles.Values) samples += p.X.Length;
            profileNote = $"{profiles.Count} carved road(s), {samples:N0} profile points in {clock.ElapsedMilliseconds} ms on {Threads} thread(s), hash {RoadField.Current.ProfileHash}";
            Log?.LogInfo($"[BetterRoutes] Resolved the carve profile: {profileNote}.");
        }
        catch (Exception ex)
        {
            profileNote = "FAILED: " + ex.Message;
            Log?.LogError($"[BetterRoutes] The carve profile could not be resolved; carved roads are painted and kept clear but not carved: {ex}");
        }
    }

    private static void StartProfileJob(string reason)
    {
        WorldGenerator? wg = generator;
        if (wg == null) return;
        int v = Interlocked.Increment(ref jobVersion);
        jobStartVersion = v;
        RoadNet snapshot = net.Clone();
        var have = new Dictionary<string, RoadProfile>(profiles, StringComparer.OrdinalIgnoreCase);
        jobNet = snapshot;
        jobStarted = Time.realtimeSinceStartup;
        rebuildAfterProfile = true;
        profileNote = "resolving...";
        job = Task.Run(() => RoadProfiles.Resolve(snapshot, have, (x, z) => wg.GetHeight(x, z), Threads, () => Volatile.Read(ref jobVersion) != v));
        Log?.LogInfo($"[BetterRoutes] Resolving the carve profile in the background ({reason}).");
    }

    /// <summary>Call every frame from the plugin's Update: lands a finished profile job on the main thread.</summary>
    public static void Tick()
    {
        Task<Dictionary<string, RoadProfile>>? j = job;
        if (j == null || !j.IsCompleted) return;
        job = null;
        RoadNet? forNet = jobNet;
        jobNet = null;
        if (j.IsFaulted || j.IsCanceled)
        {
            profileNote = "FAILED: " + (j.Exception?.GetBaseException().Message ?? "cancelled");
            Log?.LogError($"[BetterRoutes] The carve profile job failed; carved roads are not carved until the next edit: {j.Exception?.GetBaseException()}");
            return;
        }
        if (forNet == null || !active) return;
        if (Volatile.Read(ref jobVersion) != jobStartVersion) return;          // something newer took over (a reset, a synchronous re-resolve): this result may be partial
        Dictionary<string, RoadProfile> result = j.Result;
        // a job whose net is no longer the current one still has profiles worth keeping (matched by signature)
        profiles = result;
        RoadIndex index = RoadIndexBuilder.Build(net, profiles);
        float took = Time.realtimeSinceStartup - jobStarted;
        profileNote = $"{profiles.Count} carved road(s) ready in {took:F1} s, hash {index.ProfileHash}";
        RoadField.Publish(index, "carve profile ready");
        if (rebuildAfterProfile && index.HasCarve)
        {
            rebuildAfterProfile = false;
            RebuildCarveCorridor(index, "carve profile ready");
        }
    }

    /// <summary>The loaded terrain near carved roads is built again (frame-budgeted, through the Director's scheduler).</summary>
    internal static int RebuildCarveCorridor(RoadIndex index, string reason)
    {
        var zones = new List<Vector2s>();
        foreach ((int zx, int zz) in index.CorridorZones())
            if (index.ZoneHasCarve(zx, zz)) zones.Add(new Vector2s(zx, zz));
        return zones.Count == 0 ? 0 : GroundPaint.RebuildTerrainFor(zones, "roads: " + reason);
    }

    /// <summary>
    /// "Rebuild roads": every carving road's profile is resolved again from the ground as it is now (after a sculpt, a mountain or a heightmap edit changed what a snapped road follows), and the terrain near
    /// the roads is built again. Returns a sentence for the console and the Studio.
    /// </summary>
    public static string Rebuild()
    {
        if (!active || generator == null || !WorldConfigStore.InWorld) return "No world is running.";
        RoadIndex index = RoadField.Current;
        if (index.IsEmpty) return "There are no roads.";
        if (index.HasCarve)
        {
            profiles = new Dictionary<string, RoadProfile>(StringComparer.OrdinalIgnoreCase);
            RoadField.Publish(RoadIndexBuilder.Build(net, profiles), "rebuild roads");
            StartProfileJob("rebuild roads");
            return "Resolving the carved roads again in the background; the terrain near them is rebuilt when it is done.";
        }
        var zones = new List<Vector2s>();
        foreach ((int zx, int zz) in index.CorridorZones()) zones.Add(new Vector2s(zx, zz));
        int queued = GroundPaint.RebuildTerrainFor(zones, "rebuild roads");
        return $"Rebuilding the loaded terrain near the roads ({queued} tile(s) queued).";
    }

    // ------------------------------------------------------------------------------------------------------------ editing

    /// <summary>Roads.json is frozen against reloads right now (a locked world, and not a client taking the server's design update).</summary>
    public static bool ReloadFrozen
    {
        get
        {
            bool design = false;
            try { design = DesignMode.Active; } catch { }
            return WorldConfigStore.WorldgenLocked && !(WorldConfigStore.IsRemoteClient && design);
        }
    }

    /// <summary>Whether this machine may change roads.json now; the reason when not (for the UI and the console).</summary>
    public static bool CanEdit(out string reason)
    {
        reason = "";
        if (!WorldConfigStore.InWorld) { reason = "Load a world first (roads.json of the templates is edited with the Studio or route_cli.py)."; return false; }
        if (legacyWorld) { reason = "Better Continents owns this world's terrain; roads.json is ignored here."; return false; }
        if (!StudioAuthority.CanEditWorld) { reason = "Only the host or an admin may change world generation."; return false; }
        if (WorldConfigStore.IsRemoteClient && !DesignMode.CanEdit) { reason = "These roads come from the server; only an admin in a design-mode world can change them."; return false; }
        if (WorldConfigStore.WorldgenLocked)
        {
            reason = "roads.json is part of world generation and this world is frozen. Turn on design mode (F7 > Utilities), or unlock live worldgen edits there for this session.";
            return false;
        }
        return true;
    }

    /// <summary>
    /// The editor's way to change the roads: <paramref name="next"/> replaces the loaded net, is written to roads.json, published, and announced to design mode (which rebuilds the terrain
    /// and offers to regenerate the affected zones, and on a server pushes the file to every client). Returns false with a reason when it was refused or could not be written; nothing changed then.
    /// </summary>
    public static bool Apply(RoadNet next, string reason, out string message)
    {
        message = "";
        if (!CanEdit(out string why)) { message = why; return false; }
        RoadNetReport report = next.Sanitize(WorldSize.Current.TotalRadius);
        string text = next.ToJson();
        RoadNet old = net;
        if (!WorldConfigStore.WriteText(ConfigFileName, text)) { message = "roads.json could not be saved (see the log)."; return false; }
        SetNet(next, text, reason, notifyDesign: true);
        message = $"{next.Roads.Count} road(s) saved to {ConfigFileName}" + (report.Changed + report.Dropped > 0 ? $" ({report})" : "") + ".";
        return true;
    }

    /// <summary>The external-change path (file watcher, a client taking the server's update).</summary>
    public static void OnFileChanged()
    {
        if (!active) return;
        if (ReloadFrozen)
        {
            if (!lockedWarned)
            {
                lockedWarned = true;
                Log?.LogWarning($"[BetterRoutes] {ConfigFileName} changed on disk but this world's generation is frozen, so it was ignored. Turn on design mode (F7 > Utilities), or allow live worldgen edits there, to apply it.");
            }
            return;
        }
        RoadNet before = net;
        if (!Reload("live edit")) return;
        if (!ReferenceEquals(before, net) && !WorldConfigStore.IsRemoteClient) NotifyChanged(before, net, "live edit");
    }

    // ------------------------------------------------------------------------------------------------------------ announcing a change

    /// <summary>
    /// Tells the pipeline what changed: in design mode, <c>DesignMode.NotifyWorldgenChangedZones</c> with the zones of the roads that differ (old and new geometry; the Director counts an edit by zones touched, so a
    /// small edit of one road in a big network stays small), otherwise, with the session unlock, the loaded terrain near them is rebuilt. Paint and carve are part of the terrain's build data, so the tiles must be
    /// built again; trees are not touched (the regeneration offer, or the sweep). A roads.json-only edit skips the biome stage by the Director's own rule.
    /// </summary>
    internal static void NotifyChanged(RoadNet before, RoadNet after, string reason)
    {
        try
        {
            List<string> ids = RoadNet.ChangedIds(before, after);
            if (ids.Count == 0) return;
            var zones = new HashSet<(int x, int z)>();
            foreach (string id in ids)
            {
                var one = new RoadNet();
                RoadDef? a = before.Find(id), b = after.Find(id);
                if (a != null) one.Roads.Add(a);
                if (b != null) one.Roads.Add(b);
                foreach ((int zx, int zz) in RoadIndexBuilder.Build(one, null).CorridorZones())
                {
                    // a 65-vertex tile holds the first row and column of the next zone: the tiles south and west of a changed zone hold its cells too
                    zones.Add((zx, zz)); zones.Add((zx - 1, zz)); zones.Add((zx, zz - 1)); zones.Add((zx - 1, zz - 1));
                }
            }
            if (zones.Count == 0) return;
            if (DesignMode.Active)
            {
                DesignMode.NotifyWorldgenChangedZones("BetterRoutes", new List<string> { ConfigFileName }, zones);
                return;
            }
            var list = new List<Vector2s>(zones.Count);
            foreach ((int x, int z) in zones) list.Add(new Vector2s(x, z));
            GroundPaint.RebuildTerrainFor(list, "roads: " + reason);
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[BetterRoutes] Could not announce the road change to the terrain pipeline: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------------------------------------------------ the ground changed under a carved road

    /// <summary>
    /// <c>DesignMode.ChangeAccepted</c>, at the start of a pipeline run and before the terrain is rebuilt: a worldgen edit (a sculpt, a mountain, a heightmap) moved the natural ground the snapped waypoints of a
    /// carved road follow; the roads that reach the edited area get their profile resolved again NOW (blocking, several threads), so the rebuild that follows already has them. On a client it also takes the roads
    /// the server's update changed. Paint-only roads follow nothing and are left alone.
    /// </summary>
    internal static void OnChangeAccepted(string sourceModule, IReadOnlyList<string> files, AreaSet? area)
    {
        try
        {
            WorldGenerator? wg = generator;
            if (!active || wg == null || !profilesTried) return;
            if (!net.Roads.Exists(r => r.Enabled && r.Carve && r.PointCount >= 2)) return;
            var next = new Dictionary<string, RoadProfile>(profiles, StringComparer.OrdinalIgnoreCase);
            int forced = 0;
            foreach (RoadDef r in net.Roads)
            {
                if (!r.Enabled || !r.Carve || r.PointCount < 2) continue;
                bool touches = area == null || RoadTouches(r, area);
                if (touches && next.Remove(r.Id)) forced++;
            }
            bool missing = false;
            foreach (RoadDef r in net.Roads)
                if (r.Enabled && r.Carve && r.PointCount >= 2 && (!next.TryGetValue(r.Id, out RoadProfile? p) || p.Signature != r.Signature())) missing = true;
            if (forced == 0 && !missing) return;
            Interlocked.Increment(ref jobVersion);                 // an off-thread job still running is stale now
            job = null;
            jobNet = null;
            rebuildAfterProfile = false;
            profiles = next;
            ResolveNow(wg, $"{sourceModule} edit");
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[BetterRoutes] Could not re-resolve the carved roads after an edit: {ex.Message}");
        }
    }

    private static bool RoadTouches(RoadDef road, AreaSet area)
    {
        List<Vector3> wp = road.EffectiveWaypoints();
        if (wp.Count == 0) return false;
        float grow = road.Width * 0.5f + 40f;
        // one rectangle per chunk of the line, like the notification itself: a long diagonal road does not claim the whole map
        float minX = wp[0].x, maxX = wp[0].x, minZ = wp[0].z, maxZ = wp[0].z, run = 0f;
        for (int i = 0; i < wp.Count; i++)
        {
            Vector3 p = wp[i];
            minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x); minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
            if (i > 0) run += new Vector2(p.x - wp[i - 1].x, p.z - wp[i - 1].z).magnitude;
            if (run >= 256f || i == wp.Count - 1)
            {
                if (area.Intersects(new WorldRect(minX - grow, minZ - grow, maxX + grow, maxZ + grow))) return true;
                run = 0f;
                minX = maxX = p.x; minZ = maxZ = p.z;
            }
        }
        return false;
    }

    // ------------------------------------------------------------------------------------------------------------ status

    /// <summary>One line for the Studio tab, the Utilities tab and <c>bw_roads status</c>.</summary>
    public static string StatusLine()
    {
        if (!WorldConfigStore.InWorld && !WorldConfigStore.WorldSizeKnown) return "no world loaded";
        if (legacyWorld) return "Better Continents world: roads.json is ignored";
        RoadIndex index = RoadField.Current;
        string state = index.HasCarve && !index.CarveReady ? (job != null ? "resolving profile" : "carve profile not ready") : "field ready";
        return "Roads: " + index.Describe() + "; " + state + (ClearMask.Current != null ? "; " + ClearMask.Status : "");
    }

    public static string ProfileNote => profileNote;
}
