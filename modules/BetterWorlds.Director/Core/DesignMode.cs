using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Design mode: live in-game editing of a world's worldgen (terrain, biomes, mountains, water, the poles) with everyone connected.
///
///  * A per-world flag in <c>bw_world.json</c> ("DesignMode"): ON for a NEW BetterWorlds world, OFF for a world that already had a save (adopted 1.1.0 worlds)
///    and for Better Continents v11 / v12 worlds (BC10 owns their terrain). The host / an admin ends it with "Finish design" and resumes it with "Resume design".
///  * While it is on, <see cref="WorldConfigStore.WorldgenLocked"/> is false for anybody who may edit (host, single player, dedicated server, admin), so worldgen files
///    can be written and republished live.
///  * A module that changed a worldgen input (file written AND its own snapshot republished) calls <see cref="NotifyWorldgenChanged"/>. On the machine that runs the world
///    a coalesced, frame-budgeted pipeline then runs:
///        0. an edit whose area holds zones with player builds waits for the editor's confirmation (terrain changes there, nothing is regenerated),
///        1. every connected BetterWorlds client gets the changed files / blobs at once (over the map-transfer back channel, mid-session),
///        2. <see cref="BiomeGridRebuilder"/> rebuilds the biome grid for the area (once the grid is built),
///        3. <see cref="RebuildScheduler"/> rebuilds the terrain chunks of the area and the distant ring,
///        4. <see cref="ZoneRegenerator"/> resets the natural objects of the area's zones (zones with player builds are protected and reported). Only for an edit with
///           a bounded area: a global or very large edit rebuilds terrain only and OFFERS the regeneration with an estimate (zones, objects, time) - "terrain only",
///           "loaded zones only" or "whole world" - which happens only when the editor chooses it.
///    A stage that times out or fails stops the pipeline there: nothing is regenerated on stale terrain, and the failure is reported (<see cref="Failed"/>).
///    A client that receives the update installs it, lets its modules republish (the normal file-changed path) and runs steps 2 and 3 locally; the
///    regenerated objects reach it through the ordinary ZDO replication.
///  * A remote admin's edits cannot be written to the server's disk by the client. The admin's writes stay in the admin's own view and are uploaded to the
///    server (<c>BetterWorlds_UploadBegin</c> / <c>UploadPacket</c>); the server checks that the sender is an authenticated admin, applies size caps, content checks and the
///    file whitelist, refuses it when another editor changed the files meanwhile, writes the files as one batch, runs the pipeline and pushes the result to everyone
///    (the admin included).
/// </summary>
public static class DesignMode
{
    private const float SettleSeconds = 0.35f;
    private const float MaxDebounceSeconds = 2.0f;
    private const float StageTimeoutSeconds = 180f;
    /// <summary>The biome grid is built asynchronously after the world loads; an edit waits for it this long.</summary>
    private const float BiomeReadyTimeoutSeconds = 120f;
    /// <summary>An edit covering more zones than this is treated like a global one: terrain only, regeneration offered with an estimate.</summary>
    internal const int LargeEditZones = 400;
    /// <summary>The biome rebuild covers the edit's area plus this much (brushes feather past the area they report), the terrain rebuild this much.</summary>
    internal const float BiomeMargin = 192f;
    internal const float TerrainMargin = 64f;

    // ------------------------------------------------------------------------------------------------------------ state

    /// <summary>This world is in design mode (flag in bw_world.json on the host, mirrored from the server on a client). Never true for a Better Continents world.</summary>
    public static bool Active => WorldConfigStore.DesignModeFlag && !WorldConfigStore.IsLegacyWorld && WorldConfigStore.ActiveWorldKey != null;

    /// <summary>Design mode is on AND this player may edit: single player, host, dedicated server, or a server admin (whose edits go through the server).</summary>
    public static bool CanEdit => Active && StudioAuthority.CanEditWorld;

    internal static bool EditorActive => CanEdit;

    /// <summary>
    /// Host / admin: turns design mode off ("Finish design": worldgen is frozen for everybody again) or back on ("Resume design"). A remote admin asks the server;
    /// the server decides. No effect on a Better Continents world.
    /// </summary>
    public static void SetActive(bool on)
    {
        if (WorldConfigStore.IsLegacyWorld)
        {
            Log?.LogInfo("[DesignMode] This is a Better Continents world; design mode is not available for it (upgrade it to v13 first).");
            return;
        }
        if (!StudioAuthority.RequireEdit(on ? "Resume design mode" : "Finish design")) return;
        if (WorldConfigStore.ActiveWorldKey == null) return;
        if (WorldConfigStore.IsRemoteClient)
        {
            ProfileSync.RequestDesignState(on);
            return;
        }
        bool was = WorldConfigStore.DesignModeFlag;
        WorldConfigStore.SetDesignModeFlag(on);
        if (was != on)
        {
            if (!on) DropPrompts();
            ProfileSync.BroadcastDesignState(on);
            Log?.LogInfo(on ? "[DesignMode] Design mode resumed: worldgen can be edited live again." : "[DesignMode] Design finished: worldgen is frozen.");
        }
    }

    /// <summary>One line for the studio: what the pipeline is doing, or the last result.</summary>
    public static string Status { get; private set; } = "idle";

    /// <summary>Raised on this machine after a pipeline run (argument: summary, e.g. "biomes rebuilt, 12 terrain chunk(s) rebuilt, 40 zone(s) queued for regeneration").</summary>
    public static event Action<string>? Applied;

    /// <summary>Raised instead of <see cref="Applied"/> when a run could not finish (a stage timed out or failed). Argument: what went wrong. The terrain may not match the files, and nothing was regenerated.</summary>
    public static event Action<string>? Failed;

    internal static void SetStatus(string text) => Status = text;

    private static BepInEx.Logging.ManualLogSource? Log => BetterWorldsDirector.Log;

    // ---- seams (the offline tests replace them; the defaults are the real thing) ----
    internal static Func<float> Clock = () => Time.unscaledTime;
    internal static Action<string, AreaSet?, Action<bool>> BiomeStep = (reason, area, done) => BiomeGridRebuilder.RebuildAsync(reason, area?.Bounds, done);
    /// <summary>
    /// The biome step of an edit that changed ONLY alt-biome input (<see cref="AltOnlyEdit"/>): no biome point can have changed, so no point is recomputed - only the regions are built again or the alt biomes
    /// reassigned (<c>BiomeGridRebuilder.RebuildAltAsync</c>, Terrain; found by name so the two files can land in any order; until it exists the whole-grid rebuild runs instead).
    /// </summary>
    internal static Action<string, Action<bool>> AltBiomeStep = (reason, done) => RebuildAlt(reason, done);

    private static void RebuildAlt(string reason, Action<bool> done)
    {
        System.Reflection.MethodInfo? m = typeof(BiomeGridRebuilder).GetMethod("RebuildAltAsync",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static, null, new[] { typeof(string), typeof(Action<bool>) }, null);
        if (m != null) m.Invoke(null, new object[] { reason, done });
        else BiomeGridRebuilder.RebuildAsync(reason, (WorldRect?)null, done);
    }

    internal static Func<float> BiomeProgress = () => BiomeGridRebuilder.Progress;
    internal static Func<bool> BiomeReady = DefaultBiomeReady;
    internal static Func<AreaSet?, int> TerrainStep = area => RebuildScheduler.RequestAreas(area);
    /// <summary>The alt-biome diff of the last grid that was published: how many cells changed and where (<see cref="AltBiomes.AltBiomeEngine.LastChange"/>).</summary>
    internal static Func<(int Count, WorldRect? Area)> AltChange = () => AltBiomes.AltBiomeEngine.LastChange;
    /// <summary>The side of the alt-biome grid of this world (the layout's: 2048 for a vanilla size, up to 8192).</summary>
    internal static Func<int> GridSide = () => LayoutGrid.Current.Size;
    /// <summary>Re-reads the corner regions of the loaded terrain tiles (no terrain rebuild); returns how many tiles (<see cref="AltBiomes.AltBiomeLive.RefreshLoadedHeightmaps"/>).</summary>
    internal static Func<int> TileRefresh = () => AltBiomes.AltBiomeLive.RefreshLoadedHeightmaps();
    internal static Func<bool> TerrainBusy = () => RebuildScheduler.IsBusy;
    internal static Func<AreaSet?, RegenChoice, string, string> RegenStep = RequestRegeneration;
    internal static Action<List<string>, AreaSet?, string> PushStep = (files, area, modules) => ProfileSync.PushDesignUpdate(files, area, modules);
    /// <summary>What a regeneration of an area would do (ZoneRegenerator.Preview): zones, objects, zones with player builds, locations that would move. May still be running when it is returned
    /// (<see cref="RegenPreview.IsComplete"/>). <c>exact</c>: no reuse of an earlier answer (an offer is made after the rebuild; the player-builds check before an edit can reuse one).</summary>
    internal static Func<AreaSet?, bool, RegenPreview> PreviewStep = (area, exact) => DesignRegenPreview.Start(area, exact, Time.unscaledTime);

    /// <summary>The options every design-mode regeneration (and its preview) uses: a placed location that the new terrain made invalid is moved to the nearest valid spot in its zone.</summary>
    internal static RegenOptions RegenOptionsForDesign() => new RegenOptions { InvalidLocations = InvalidLocations.Relocate, RequestedBy = "design mode" };

    private static float Now() => Clock();

    private static bool DefaultBiomeReady()
    {
        try
        {
            WorldGenerator? wg = WorldGenerator.instance;
            return wg != null && wg.m_world != null && wg.m_world.m_biomeData != null && wg.m_world.m_biomeData.IsReady;
        }
        catch { return false; }
    }

    /// <summary>
    /// The zones of an area for the regenerator and its previews: the whole map is the zones that exist (never its rectangle: a 100 km world is 9.8 million zones, and only the generated
    /// ones can be regenerated); an area of several rectangles is the union of their zones, each once.
    /// </summary>
    internal static IReadOnlyList<Vector2s> ZonesOf(AreaSet? area)
    {
        if (area == null) return ZoneRegenerator.GeneratedZonesIn(null);
        if (area.RectCount == 1)
        {
            WorldRect r = area.Bounds;
            return ZoneRegenerator.ZonesIn(new Rect(r.MinX, r.MinZ, r.Width, r.Depth));
        }
        var seen = new HashSet<Vector2s>();
        var list = new List<Vector2s>();
        foreach (WorldRect r in area.Rects)
            foreach (Vector2s z in ZoneRegenerator.ZonesIn(new Rect(r.MinX, r.MinZ, r.Width, r.Depth)))
                if (seen.Add(z)) list.Add(z);
        list.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
        return list;
    }

    /// <summary>
    /// Better Continents' Debug Reset Command (matrix 7.6): <c>[DesignMode] Debug Reset Command</c> in the BetterWorlds config of the machine that runs the world, empty by default. Empty: design mode
    /// regenerates the zones itself. A console command written there (for example another mod's zone reset) runs instead of every regeneration design mode would do. Bound by <c>BcExtrasModule</c>; the
    /// offline tests replace it.
    /// </summary>
    internal static Func<string> DebugResetCommand = () => "";

    /// <summary>Runs a console command on this machine (the offline tests replace it).</summary>
    internal static Action<string> RunConsoleCommand = command =>
    {
        if (Console.instance == null) throw new InvalidOperationException("there is no console here");
        Console.instance.TryRunCommand(command);
    };

    /// <summary>Design mode regenerates the zones itself: no Debug Reset Command is set (Better Continents' <c>ZoneRegen.RunsOwn</c>). Pure.</summary>
    internal static bool RunsOwnRegeneration(string? command) => string.IsNullOrWhiteSpace(command);

    private static string RequestRegeneration(AreaSet? area, RegenChoice choice, string reason)
    {
        string command;
        try { command = DebugResetCommand() ?? ""; }
        catch (Exception) { command = ""; }
        if (!RunsOwnRegeneration(command))
        {
            command = command.Trim();
            try
            {
                RunConsoleCommand(command);
                Log?.LogInfo($"[DesignMode] {reason}: ran the Debug Reset Command '{command}' instead of BetterWorlds' zone regeneration ([DesignMode] Debug Reset Command).");
                return $"ran the Debug Reset Command '{command}' instead of the zone regeneration";
            }
            catch (Exception ex)
            {
                return $"the Debug Reset Command '{command}' failed ({ex.Message}); nothing was regenerated";
            }
        }
        try
        {
            var zones = new List<Vector2s>(ZonesOf(area));
            if (choice == RegenChoice.Loaded)
            {
                ZoneSystem? zs = ZoneSystem.instance;
                zones = zs == null ? new List<Vector2s>() : zones.Where(z => zs.m_zones.ContainsKey(z)).ToList();
                if (zones.Count == 0) return "no zone in the area is loaded; nothing to regenerate";
            }
            // A design edit can make a placed location invalid (terrain raised under a boss altar): it is moved to the nearest valid spot in its zone instead of leaving the
            // zone unregenerated. With no valid spot the zone is still skipped and reported.
            RegenTicket t = ZoneRegenerator.Request(zones, reason, RegenOptionsForDesign());
            return t.State == RegenState.Rejected ? "zone regeneration not started (" + t.Message + ")" : $"{zones.Count} zone(s) queued for regeneration";
        }
        catch (Exception ex)
        {
            return "zone regeneration failed to start (" + ex.Message + ")";
        }
    }

    // ------------------------------------------------------------------------------------------------------------ the notification

    /// <summary>
    /// Call after a worldgen input changed during design mode: the file is written AND the module's own snapshot is republished. <paramref name="areaXZ"/> is the
    /// affected world rectangle (Rect.x / Rect.y are world X / Z), or null for the whole world. Cheap to call often: calls are coalesced.
    /// On a remote admin's machine this uploads the staged files to the server instead.
    /// </summary>
    public static void NotifyWorldgenChanged(string sourceModule, IReadOnlyList<string> changedFiles, Rect? areaXZ)
        => Notify(sourceModule, changedFiles, areaXZ, regenerate: true);

    /// <summary>
    /// <see cref="NotifyWorldgenChanged(string, IReadOnlyList{string}, Rect?)"/> for an edit that changed SEVERAL places (a river's corridor, a road network): the pipeline counts the zones the
    /// rectangles touch - not their bounding box, which for a 20 km diagonal river holds hundreds of thousands of zones - asks the player-builds check about those, rebuilds the terrain near
    /// those and regenerates those. Rectangles are Unity Rects (x, y = world X, Z). An empty or null list means the whole world, like a null Rect. More than 512 rectangles are merged.
    /// (A different name, not an overload: modules that reach <c>NotifyWorldgenChanged</c> by reflection by name would find two.)
    /// </summary>
    public static void NotifyWorldgenChangedAreas(string sourceModule, IReadOnlyList<string> changedFiles, IReadOnlyList<Rect> areasXZ)
    {
        try
        {
            AreaSet? area = null;
            if (areasXZ != null && areasXZ.Count > 0)
            {
                var rects = new List<WorldRect>(areasXZ.Count);
                foreach (Rect r in areasXZ) rects.Add(new WorldRect(r.xMin, r.yMin, r.xMax, r.yMax));
                area = AreaSet.From(rects);
            }
            Notify(sourceModule, changedFiles, area, regenerate: true);
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[DesignMode] NotifyWorldgenChangedAreas failed: {ex.Message}");
        }
    }

    /// <summary>The same for a set of zones (zone = round(position / 64)): neighbouring zones become rectangles. Null or empty = the whole world.</summary>
    public static void NotifyWorldgenChangedZones(string sourceModule, IReadOnlyList<string> changedFiles, IEnumerable<(int x, int z)>? zones)
    {
        try
        {
            AreaSet? area = zones == null ? null : AreaSet.FromZones(zones);
            Notify(sourceModule, changedFiles, area, regenerate: true);
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[DesignMode] NotifyWorldgenChangedZones failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Raised on every machine that rebuilds for an accepted worldgen change - the server or host when its run reaches the terrain stage, a client when it rebuilds for an update - BEFORE the
    /// terrain is rebuilt, with the modules' names, the files and the area (null = everywhere). Routes re-resolve roads that were snapped to the natural ground here. Runs on the main thread;
    /// a handler that throws is logged and does not stop the run.
    /// </summary>
    public static event Action<string, IReadOnlyList<string>, AreaSet?>? ChangeAccepted;

    private static void RaiseAccepted(Run r)
    {
        if (r.AcceptedRaised) return;
        r.AcceptedRaised = true;
        var handlers = ChangeAccepted;
        if (handlers == null) return;
        string modules = string.Join(", ", r.P.Modules);
        var files = r.P.Files.ToList();
        AreaSet? area = r.P.Whole ? null : r.P.Area;
        foreach (Delegate h in handlers.GetInvocationList())
        {
            try { ((Action<string, IReadOnlyList<string>, AreaSet?>)h)(modules, files, area); }
            catch (Exception ex) { Log?.LogWarning($"[DesignMode] A ChangeAccepted handler failed: {ex.Message}"); }
        }
    }

    /// <summary>
    /// Files whose worldgen effect leaves the biome grid alone: the roads and rivers carve and paint the ground only (their patches are suspended while the grid is sampled), so an edit that
    /// touches only these skips the biome stage altogether. A module can add its own (<see cref="MarkBiomeNeutral"/>).
    /// </summary>
    private static readonly HashSet<string> BiomeNeutral = new(StringComparer.OrdinalIgnoreCase) { "roads.json", "rivers.json", "forestmap.png", ClearMaskFile.FileName };

    public static void MarkBiomeNeutral(string fileName)
    {
        if (!string.IsNullOrWhiteSpace(fileName)) lock (BiomeNeutral) BiomeNeutral.Add(fileName.Trim());
    }

    /// <summary>
    /// Files that change what stands on the ground, never the ground: the alt-biome files, the forest map and the clear mask. An edit with only these skips the terrain rebuild (the alt ones refresh the tiles'
    /// remembered regions instead). Forest edits go straight to the regeneration of their area.
    /// </summary>
    internal static bool TerrainNeutralEdit(IEnumerable<string> files)
    {
        bool any = false;
        foreach (string f in files)
        {
            if (!f.Equals("forestmap.png", StringComparison.OrdinalIgnoreCase) && !ClearMaskFile.IsClearMask(f) && !WorldConfigStore.AltBiomeFiles.Contains(f, StringComparer.OrdinalIgnoreCase)) return false;
            any = true;
        }
        return any;
    }

    internal static bool BiomeNeutralEdit(IEnumerable<string> files)
    {
        bool any = false;
        lock (BiomeNeutral)
            foreach (string f in files)
            {
                if (!BiomeNeutral.Contains(f)) return false;
                any = true;
            }
        return any;
    }

    internal static void Notify(string sourceModule, IReadOnlyList<string>? changedFiles, Rect? areaXZ, bool regenerate)
    {
        try
        {
            AreaSet? area = areaXZ.HasValue ? AreaSet.From(new WorldRect(areaXZ.Value.xMin, areaXZ.Value.yMin, areaXZ.Value.xMax, areaXZ.Value.yMax)) : null;
            Notify(sourceModule, changedFiles, area, regenerate);
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[DesignMode] NotifyWorldgenChanged failed: {ex.Message}");
        }
    }

    internal static void Notify(string sourceModule, IReadOnlyList<string>? changedFiles, AreaSet? area, bool regenerate)
    {
        if (WorldConfigStore.IsLegacyWorld)
        {
            Report("inactive (Better Continents owns this world's terrain)");
            return;
        }
        if (!Active)
        {
            Log?.LogInfo($"[DesignMode] {ProfileSync.Sanitize(sourceModule)} reported a worldgen change, but design mode is off for this world; nothing was pushed or rebuilt.");
            return;
        }
        var files = changedFiles?.Where(f => !string.IsNullOrEmpty(f)).ToList() ?? new List<string>();

        if (WorldConfigStore.IsRemoteClient)
        {
            if (!CanEdit)
            {
                Log?.LogWarning($"[DesignMode] {ProfileSync.Sanitize(sourceModule)}: only the host or an admin can edit a world that other players are in.");
                return;
            }
            ProfileSync.SubmitAdminEdit(sourceModule, files, area, regenerate);
            Status = "uploading to the server...";
            return;
        }
        Enqueue(sourceModule, files, area, regenerate, fromServer: false, forced: null, confirmedByEditor: false);
    }

    /// <summary>A client received and installed a design update: its terrain / biome rebuild runs through the same coalesced pipeline.</summary>
    internal static void QueueClientRebuild(string sourceModule, IReadOnlyList<string> files, AreaSet? area)
        => Enqueue(sourceModule, files.ToList(), area, regenerate: false, fromServer: true, forced: null, confirmedByEditor: false);

    // ------------------------------------------------------------------------------------------------------------ pipeline

    private sealed class Pending
    {
        public readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Modules = new();
        public AreaSet? Area;
        public bool Whole;
        public bool Regenerate;
        public bool FromServer;
        public bool ConfirmedByEditor;      // a remote admin confirmed on their own side (protected zones, regeneration)
        public RegenChoice? Forced;         // a remote admin's explicit choice
        public ProtectedCard? Card;         // waiting for the editor
        public RegenPreview? GateCheck;     // the player-builds check of the area as it is now (asynchronous)
        public bool GateDone;
        public object? OfferTo;             // a remote admin's global edit: the regeneration offer goes to that connection
        public float First, Last;
    }

    private enum Stage { Biome, Terrain, Regen, Done }

    private sealed class Run
    {
        public Pending P = null!;
        public Stage Stage = Stage.Biome;
        public bool StageStarted;
        public bool BiomeDone, BiomeOk;
        public float StageAt;
        public int TerrainChunks;
        public string TerrainText = "";
        public string RegenText = "";
        public string BiomeText = "";
        public RegenChoice Choice;
        public bool Offer;
        public string? Failure;
        // alt biomes (ALTBIOMES-DESIGN 4.2)
        public int AltRebuildsAt;                   // the engine's rebuild count when the biome stage started: a change means this run's grid was published
        public (int Count, WorldRect? Area) AltBefore;
        public (int Count, WorldRect? Area) Alt;    // what this run's grid changed in the alt biomes (Count 0 = nothing)
        public AreaSet? OfferArea;                  // the area of the regeneration offer when the alt change made it bigger than the edit's
        public bool OfferAreaSet;
        public string AltText = "";
        public string Stall = "";                   // why the main thread will pause during the sector build (empty on a grid that builds fast)
        public bool AcceptedRaised;                 // ChangeAccepted was raised for this run
        public float PipelineStart;                  // Now() when this run began (perf logging)
        public float BiomeMs, TerrainMs, RegenMs;    // how long each stage actually took (perf logging)
    }

    private static Pending? pending;
    private static Run? run;
    private static RegenCard? offer;
    private static readonly HashSet<(int x, int z)> Acknowledged = new();

    private static void Enqueue(string module, List<string> files, AreaSet? area, bool regenerate, bool fromServer, RegenChoice? forced, bool confirmedByEditor, object? offerTo = null)
    {
        float now = Now();
        Pending p = pending ??= new Pending { First = now, FromServer = fromServer, ConfirmedByEditor = confirmedByEditor };
        p.Last = now;
        foreach (string f in files) p.Files.Add(f);
        p.Modules.Add(ProfileSync.Sanitize(module));
        AreaSet? before = p.Whole ? null : p.Area;
        bool wasWhole = p.Whole;
        if (area == null || p.Whole) { p.Whole = true; p.Area = null; }
        else p.Area = p.Area != null ? AreaSet.Union(p.Area, area) : area;
        if (p.Whole != wasWhole || !SameArea(before, p.Whole ? null : p.Area))
        {
            // the area grew: what was checked for player builds is not the area any more
            p.GateCheck?.CancelFn?.Invoke();
            p.GateCheck = null;
            p.GateDone = false;
        }
        if (offerTo != null) p.OfferTo = offerTo;
        p.Regenerate |= regenerate;
        if (forced.HasValue) p.Forced = p.Forced.HasValue ? (RegenChoice)Math.Max((int)p.Forced.Value, (int)forced.Value) : forced;
        p.ConfirmedByEditor &= confirmedByEditor;
        Status = "edit received, rebuilding soon...";
    }

    /// <summary>Main thread, every frame (the Director's Update).</summary>
    internal static void Pump()
    {
        try
        {
            ProfileSync.PumpDesign();
            PumpOffer();
            if (run != null) { Step(run); return; }
            Pending? p = pending;
            if (p == null) return;
            if (WorldConfigStore.IsLegacyWorld)
            {
                pending = null;
                Report("inactive (Better Continents owns this world's terrain)");
                return;
            }
            if (!WorldConfigStore.InWorld) { Status = "waiting for the world to load..."; return; }      // never dropped: the rebuild runs once the world is up

            if (p.Card != null)
            {
                if (p.Card.Result == 0) return;
                ProtectedCard card = p.Card;
                p.Card = null;
                if (card.Result == 2)
                {
                    pending = null;
                    Status = "edit not applied to the running world (cancelled); the files were already changed on disk";
                    Log?.LogWarning("[DesignMode] The editor cancelled an edit that reaches zones with player builds. The files stay changed on disk; the running world was not rebuilt and nobody was sent the change.");
                    return;
                }
                foreach (var z in card.Zones) Acknowledged.Add(z);
            }

            float now = Now();
            if (now - p.Last < SettleSeconds && now - p.First < MaxDebounceSeconds) return;
            if (!p.FromServer && !WorldConfigStore.IsRemoteClient && !p.ConfirmedByEditor && !p.GateDone && !GateOk(p)) return;
            pending = null;
            Begin(p);
        }
        catch (Exception ex)
        {
            Log?.LogError($"[DesignMode] Pipeline error: {ex}");
            run = null;
            Status = "error: " + ex.Message;
        }
    }

    // ---- the confirmation: zones with player builds in the edit area

    /// <summary>The zones of a finished preview that hold player builds and that the editor has not agreed to yet.</summary>
    internal static List<(int x, int z)> FreshProtected(RegenPreview pv, out int total, out bool incomplete)
    {
        var fresh = pv.Protected.Where(z => !Acknowledged.Contains(z)).ToList();
        total = fresh.Count + Math.Max(0, pv.ProtectedTotal - pv.Protected.Count);
        incomplete = pv.Incomplete || pv.Rejected;
        return fresh;
    }

    /// <summary>Starts the player-builds check of an area: the terrain rebuild reaches <see cref="TerrainMargin"/> past it, so builds in the margin can be moved under, too.</summary>
    internal static RegenPreview StartProtectedCheck(AreaSet? area) => PreviewStep(area?.Expand(TerrainMargin), false);

    internal static void Acknowledge(IEnumerable<(int x, int z)> zones) { foreach (var z in zones) Acknowledged.Add(z); }

    /// <summary>True when the edit may go on; false while the check runs or the editor has to answer. Pump waits (the card, if any, is on <see cref="ProtectedPrompt"/>).</summary>
    private static bool GateOk(Pending p)
    {
        if (p.GateCheck == null)
        {
            p.GateCheck = StartProtectedCheck(p.Whole ? null : p.Area);
            if (!p.GateCheck.IsComplete) Status = "checking the edit area for player builds...";
        }
        RegenPreview pv = p.GateCheck;
        if (!pv.IsComplete) { Status = $"checking the edit area for player builds... {pv.Progress * 100f:0}%"; return false; }
        if (pv.Rejected)
        {
            // the regenerator cannot say (no world yet, locations still generating): the edit is not held back, but the editor is told it was not checked
            Log?.LogWarning("[DesignMode] The edit area could not be checked for player builds (" + pv.Message + "); going on without the check.");
            p.GateDone = true;
            return true;
        }
        List<(int x, int z)> fresh = FreshProtected(pv, out int total, out bool incomplete);
        if (fresh.Count == 0) { p.GateDone = true; return true; }
        var card = new ProtectedCard { Text = ProtectedCard.Message(total), Total = total, Incomplete = incomplete, Who = string.Join(", ", p.Modules) };
        card.Zones.AddRange(fresh);
        p.Card = card;
        p.GateCheck = null;
        Status = "waiting for your confirmation: zones with player builds are in the edit area";
        Log?.LogWarning("[DesignMode] " + card.Text + " Waiting for the editor.");
        return false;
    }

    /// <summary>The confirmation the host / admin has to answer, if any (this machine's pipeline, or the upload of a remote admin).</summary>
    internal static ProtectedCard? ProtectedPrompt => pending?.Card ?? ProfileSync.RemoteProtectedCard;

    /// <summary>The "regenerate the objects too?" offer after a global edit, if any.</summary>
    internal static RegenCard? RegenOffer => offer ?? ProfileSync.RemoteRegenOffer;

    /// <summary>Scans the offer's area again (the first scan was rejected, or the world has changed since).</summary>
    internal static void RefreshOffer(RegenCard card) { card.Preview = PreviewStep(card.Area, true); card.Result = 0; }

    private static void DropPrompts()
    {
        if (pending?.Card != null) { pending.Card.Result = 2; }
        offer = null;
        Acknowledged.Clear();
        ProfileSync.DropRemotePrompts();
    }

    private static bool subscribed;

    /// <summary>The zone regeneration finishes long after the pipeline run (loaded zones at once, the rest as they are visited): its report becomes the status line.</summary>
    private static void EnsureSubscribed()
    {
        if (subscribed) return;
        subscribed = true;
        try { ZoneRegenerator.Completed += rep => { Status = "zones: " + rep.Summary; Log?.LogInfo("[DesignMode] Zone regeneration finished: " + rep.Summary); }; }
        catch (Exception ex) { Log?.LogWarning($"[DesignMode] Could not follow zone regeneration: {ex.Message}"); }
    }

    private static int altRebuilds;
    private static bool altSubscribed;

    /// <summary>Counts the grids the alt-biome engine publishes, so a run can tell its own grid from an earlier one (<c>LastChange</c> alone cannot: two identical diffs in a row look the same).</summary>
    private static void EnsureAltSubscribed()
    {
        if (altSubscribed) return;
        altSubscribed = true;
        try { AltBiomes.AltBiomeEngine.Rebuilt += _ => altRebuilds++; }
        catch (Exception ex) { Log?.LogWarning($"[DesignMode] Could not follow the alt-biome engine: {ex.Message}"); }
    }

    /// <summary>An edit that changes only alt-biome input: the ground does not change, so its terrain tiles are not rebuilt (their corner regions are refreshed instead).</summary>
    internal static bool AltOnlyEdit(IEnumerable<string> files)
    {
        bool any = false;
        foreach (string f in files)
        {
            if (!WorldConfigStore.AltBiomeFiles.Contains(f, StringComparer.OrdinalIgnoreCase)) return false;
            any = true;
        }
        return any;
    }

    /// <summary>Input that can change the alt biomes: the three alt files, and biomemap.png (its alt colours).</summary>
    internal static bool TouchesAlt(IEnumerable<string> files)
        => files.Any(f => f.Equals("biomemap.png", StringComparison.OrdinalIgnoreCase) || WorldConfigStore.AltBiomeFiles.Contains(f, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// The sector build is single threaded on the main thread: well under a second on a vanilla grid, seconds on 6000 points a side and tens of seconds on 8192. Connected players
    /// can time out meanwhile. Empty for a grid that builds quickly.
    /// </summary>
    internal const int StallGridSide = 4608;

    /// <summary>Other players are in this world (the offline tests replace it; <see cref="OthersConnected"/> reads the clock and the network).</summary>
    internal static Func<bool> OthersProbe = OthersConnected;

    private static bool OthersProbeSafe()
    {
        try { return OthersProbe(); } catch { return false; }
    }

    internal static string StallWarning(int gridSide, bool othersConnected)
    {
        if (gridSide < StallGridSide) return "";
        return $"this world's biome grid is {gridSide} x {gridSide} points: rebuilding the regions pauses the game for several seconds up to about a minute" +
               (othersConnected ? ", and players connected now may time out" : "");
    }

    private static void Begin(Pending p)
    {
        bool server = !WorldConfigStore.IsRemoteClient;
        if (server && p.Regenerate) EnsureSubscribed();
        EnsureAltSubscribed();
        run = new Run { P = p, StageAt = Now(), PipelineStart = Now() };
        AreaSet? area = p.Whole ? null : p.Area;
        if (server && !p.FromServer && (p.Regenerate || p.Forced.HasValue))
        {
            bool global = p.Whole || DesignZones.Count(area) > LargeEditZones;
            if (p.Forced.HasValue) run.Choice = p.Forced.Value;
            else if (global) run.Choice = RegenChoice.None;
            else run.Choice = RegenChoice.Area;
            // a global edit offers the regeneration to whoever made it: this machine's editor, or the remote admin the edit came from
            run.Offer = global && run.Choice == RegenChoice.None && (p.OfferTo != null || !p.ConfirmedByEditor);
        }
        if (server)
        {
            // clients start their own rebuild as early as possible: the files go out before the server's own (slower) steps
            PushStep(p.Files.ToList(), area, string.Join(", ", p.Modules));
        }
        Log?.LogInfo($"[DesignMode] {(server ? "Applying" : "Rebuilding for")} a worldgen change from {string.Join(", ", p.Modules)}: {p.Files.Count} file(s), {(p.Whole ? "whole world" : $"area {Fmt(p.Area!)}")}" +
                     $"{(server && !p.FromServer ? ", objects: " + run.Choice + (run.Offer ? " (regeneration offered)" : "") : "")}.");
    }

    private static bool SameArea(AreaSet? a, AreaSet? b) => a == null ? b == null : a.SameAs(b);

    private static bool SameArea(WorldRect? a, WorldRect? b)
        => a.HasValue == b.HasValue && (!a.HasValue || (a.Value.MinX == b!.Value.MinX && a.Value.MinZ == b.Value.MinZ && a.Value.MaxX == b.Value.MaxX && a.Value.MaxZ == b.Value.MaxZ));

    private static string Fmt(AreaSet a) => a.RectCount == 1 ? Fmt(a.Bounds) : $"{a.RectCount} rectangles in " + Fmt(a.Bounds);

    private static string Fmt(WorldRect r) => $"X {r.MinX:0}..{r.MaxX:0}, Z {r.MinZ:0}..{r.MaxZ:0}";

    private static void Fail(Run r, string why)
    {
        if (r.Failure == null) r.Failure = why;
        Log?.LogWarning($"[DesignMode] {why}.");
    }

    private static void Step(Run r)
    {
        float now = Now();
        float limit = r.Stage == Stage.Biome && !r.StageStarted && !BiomeReady() ? BiomeReadyTimeoutSeconds : StageTimeoutSeconds;
        if (r.Stage != Stage.Done && r.Stage != Stage.Regen && now - r.StageAt > limit)
        {
            Fail(r, r.Stage == Stage.Biome && !r.StageStarted
                ? $"The biome grid was not ready after {BiomeReadyTimeoutSeconds:0} s"
                : $"Stage {r.Stage} did not finish in {StageTimeoutSeconds:0} s");
            if (r.Stage == Stage.Biome) CancelBiome();
            Advance(r);
            return;
        }
        AreaSet? area = r.P.Whole ? null : r.P.Area;
        switch (r.Stage)
        {
            case Stage.Biome:
                if (!r.StageStarted && BiomeNeutralEdit(r.P.Files))
                {
                    // roads and rivers do not touch the biome grid: no point is recomputed and no region rebuilt
                    r.BiomeOk = true;
                    r.BiomeText = "biome grid kept (roads, rivers, the forest and the clear mask do not change it)";
                    Advance(r);
                    return;
                }
                if (!r.StageStarted)
                {
                    // the vanilla grid is built after the world loads; a rebuild started before that is refused, so the stage waits for it (a client joins with it still building)
                    if (!BiomeReady()) { Status = "waiting for the biome grid to be built..."; return; }
                    r.StageStarted = true;
                    r.StageAt = now;
                    r.AltRebuildsAt = altRebuilds;
                    r.AltBefore = AltChangeSafe();
                    int side = GridSideSafe();
                    string stall = side >= StallGridSide ? StallWarning(side, OthersProbeSafe()) : "";
                    r.Stall = stall;
                    Status = "rebuilding the biome grid..." + (stall.Length > 0 ? " (" + stall + ")" : "");
                    if (stall.Length > 0) Log?.LogWarning("[DesignMode] Rebuilding the biome grid: " + stall + ".");
                    string why = "design edit (" + string.Join(", ", r.P.Modules) + ")";
                    if (AltOnlyEdit(r.P.Files)) AltBiomeStep(why, ok => { r.BiomeDone = true; r.BiomeOk = ok; });
                    else BiomeStep(why, area?.Expand(BiomeMargin), ok => { r.BiomeDone = true; r.BiomeOk = ok; });
                }
                if (r.BiomeDone)
                {
                    r.BiomeText = r.BiomeOk ? "biome grid rebuilt" : "biome grid NOT rebuilt";
                    if (!r.BiomeOk) Fail(r, "The biome grid could not be rebuilt for this edit");
                    else
                    {
                        // Did THIS run publish a grid that changed alt biomes? (the engine's diff of old and new, by alt-biome names per cell)
                        var now2 = AltChangeSafe();
                        bool fresh = altRebuilds != r.AltRebuildsAt || now2.Count != r.AltBefore.Count || !SameArea(now2.Area, r.AltBefore.Area);
                        if (fresh && now2.Count > 0 && now2.Area.HasValue)
                        {
                            r.Alt = now2;
                            r.AltText = $"alt biomes changed in {now2.Count} cell(s) ({Fmt(now2.Area.Value)})";
                        }
                    }
                    Advance(r);
                }
                else Status = $"rebuilding the biome grid {BiomeProgress() * 100f:0}%" + (r.Stall.Length > 0 ? " (" + r.Stall + ")" : "");
                break;

            case Stage.Terrain:
                RaiseAccepted(r);
                if (!r.StageStarted && r.BiomeOk && TerrainNeutralEdit(r.P.Files))
                {
                    // Alt biomes and the forest do not change the ground: no terrain tile is rebuilt. For alt biomes what each tile remembers of its corner regions (spawn tables read it) is read again.
                    bool alt = r.P.Files.Any(f => WorldConfigStore.AltBiomeFiles.Contains(f, StringComparer.OrdinalIgnoreCase));
                    int tiles = alt ? TileRefreshSafe() : 0;
                    r.TerrainChunks = 0;
                    r.TerrainText = alt ? $"terrain left as it is (alt biomes only), {tiles} tile(s) re-read their regions" : "terrain left as it is (the forest and the clear mask do not change the ground)";
                    Advance(r);
                    return;
                }
                if (!r.StageStarted)
                {
                    r.StageStarted = true;
                    r.TerrainChunks = TerrainStep(area?.Expand(TerrainMargin));
                    Status = $"rebuilding terrain ({r.TerrainChunks} chunk(s))...";
                    r.StageAt = now;
                    return;
                }
                if (!TerrainBusy()) Advance(r);
                else Status = "rebuilding terrain...";
                break;

            case Stage.Regen:
                if (r.Failure != null)
                {
                    // never reset objects on terrain that did not finish rebuilding
                    if (r.Choice != RegenChoice.None || r.Offer) r.RegenText = "zones NOT regenerated (" + r.Failure + ")";
                }
                else if (!r.P.FromServer && !WorldConfigStore.IsRemoteClient && (r.Choice != RegenChoice.None || r.Offer))
                {
                    // An alt-biome repaint changes regions beyond the stroke (a split changes the lists around it; the game's quota can add or take away a random alt biome elsewhere):
                    // the zones that need new vegetation are the edit's area plus where the grid diff found a change. Too many zones, and it is offered instead of done.
                    AreaSet? regenArea = area;
                    AreaSet? altArea = r.Alt.Count > 0 ? AreaSet.From(r.Alt.Area) : null;
                    if (altArea != null && area != null)
                    {
                        regenArea = AreaSet.Union(area, altArea);
                        if (r.Choice == RegenChoice.Area && DesignZones.Count(regenArea) > LargeEditZones)
                        {
                            r.Choice = RegenChoice.None;
                            r.Offer = r.P.OfferTo != null || !r.P.ConfirmedByEditor;
                            r.OfferArea = regenArea;
                            r.OfferAreaSet = true;
                            r.AltText += "; too many zones to regenerate at once, so it is offered";
                        }
                    }
                    if (r.Choice == RegenChoice.None && r.Offer && !r.OfferAreaSet && regenArea != null && area != null && !SameArea(regenArea, area))
                    {
                        r.OfferArea = regenArea;       // the offer covers the alt change too
                        r.OfferAreaSet = true;
                    }
                    if (r.Choice != RegenChoice.None)
                    {
                        r.RegenText = RegenStep(regenArea, r.Choice, "design edit (" + string.Join(", ", r.P.Modules) + ")");
                        if (r.RegenText.Contains("failed")) Log?.LogWarning("[DesignMode] " + r.RegenText);
                    }
                }
                Advance(r);
                break;

            case Stage.Done:
                break;
        }
    }

    /// <summary>An edit of more zones than this makes the minimap draw its world map again (the cached textures were made from the old ground).</summary>
    internal const int MinimapRegenZones = 4;

    /// <summary>Remakes the minimap's world texture (<c>Minimap.ForceRegen</c>); the offline tests replace it. No-op where there is no minimap (a dedicated server).</summary>
    internal static Action MinimapRegen = () =>
    {
        Minimap? map = Minimap.instance;
        if (map != null) map.ForceRegen();
    };

    /// <summary>
    /// After an edit that changed the ground (or the forest) of more than a few zones the minimap's cached world map is stale: it is drawn again, on every machine that ran the pipeline, so the
    /// lakes' and rivers' map paint (their GenerateWorldMap postfixes) and the new terrain show at once. Not after an edit that only touched alt biomes.
    /// </summary>
    private static void RegenerateMinimap(Run r)
    {
        try
        {
            if (r.Failure != null || AltOnlyEdit(r.P.Files)) return;
            int zones = r.P.Whole ? int.MaxValue : DesignZones.Count(r.P.Area);
            if (zones <= MinimapRegenZones) return;
            MinimapRegen();
            Log?.LogInfo($"[DesignMode] The minimap's world map was drawn again ({(r.P.Whole ? "whole world" : zones + " zone(s)")} changed).");
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[DesignMode] The minimap could not be redrawn: {ex.Message}");
        }
    }

    private static (int Count, WorldRect? Area) AltChangeSafe()
    {
        try { return AltChange(); } catch { return (0, null); }
    }

    private static int GridSideSafe()
    {
        try { return GridSide(); } catch { return 0; }
    }

    private static int TileRefreshSafe()
    {
        try { return TileRefresh(); }
        catch (Exception ex) { Log?.LogWarning($"[DesignMode] The terrain tiles could not re-read their regions: {ex.Message}"); return 0; }
    }

    private static void CancelBiome()
    {
        try { BiomeGridRebuilder.Cancel(); } catch { /* nothing running (or no game in the offline tests) */ }
    }

    /// <summary>A run's total time past this is slow enough to call out on its own line (grep-able apart from the per-run summary).</summary>
    internal const float SlowRunWarningMs = 3000f;

    private static void Advance(Run r)
    {
        float now = Now();
        float stageMs = (now - r.StageAt) * 1000f;
        switch (r.Stage)
        {
            case Stage.Biome: r.BiomeMs = stageMs; break;
            case Stage.Terrain: r.TerrainMs = stageMs; break;
            case Stage.Regen: r.RegenMs = stageMs; break;
        }
        r.Stage = r.Stage + 1;
        r.StageStarted = false;
        r.StageAt = now;
        if (r.Stage != Stage.Done) return;
        float totalMs = (now - r.PipelineStart) * 1000f;
        var parts = new List<string> { r.BiomeText, r.TerrainText.Length > 0 ? r.TerrainText : r.TerrainChunks > 0 ? $"{r.TerrainChunks} terrain chunk(s) rebuilt" : "no terrain chunk was loaded in the area" };
        if (r.AltText.Length > 0) parts.Add(r.AltText);
        if (r.RegenText.Length > 0) parts.Add(r.RegenText);
        parts.Add($"{totalMs:0} ms (biome {r.BiomeMs:0}, terrain {r.TerrainMs:0}, regen {r.RegenMs:0})");
        run = null;
        if (r.Failure != null)
        {
            string text = "FAILED: " + r.Failure + " - " + string.Join(", ", parts.Where(s => s.Length > 0));
            Status = text;
            Log?.LogError("[DesignMode] " + text);
            try { Failed?.Invoke(r.Failure); }
            catch (Exception ex) { Log?.LogWarning($"[DesignMode] A Failed handler failed: {ex.Message}"); }
            return;
        }
        if (totalMs > SlowRunWarningMs)
            Log?.LogWarning($"[DesignMode] This edit's pipeline took {totalMs:0} ms (biome {r.BiomeMs:0} ms, terrain {r.TerrainMs:0} ms, regen {r.RegenMs:0} ms) - slower than usual.");
        if (r.Offer) MakeOffer(r);
        RegenerateMinimap(r);
        Report(string.Join(", ", parts.Where(s => s.Length > 0)));
    }

    private static readonly List<(RegenCard card, object target)> remoteOffers = new();

    private static void MakeOffer(Run r)
    {
        AreaSet? area = r.OfferAreaSet ? r.OfferArea : r.P.Whole ? null : r.P.Area;
        // made NOW, after the rebuild: whether a location still fits is judged against the generator as it is
        RegenPreview pv = PreviewStep(area, true);
        string modules = string.Join(", ", r.P.Modules);
        if (r.P.OfferTo != null)
        {
            remoteOffers.Add((new RegenCard { Area = area, Modules = modules, Preview = pv }, r.P.OfferTo));
            return;
        }
        if (offer == null) offer = new RegenCard { Area = area, Modules = modules, Preview = pv };
        else
        {
            offer.Area = offer.Area != null && area != null ? AreaSet.Union(offer.Area, area) : null;
            offer.Preview = pv;
            offer.Result = 0;
            offer.Checked = false;
        }
        Log?.LogInfo("[DesignMode] Terrain rebuilt; regenerating the objects is up to the editor (estimating what it would touch).");
    }

    /// <summary>The editor answered a regeneration offer on this machine (<see cref="RegenCard.Result"/> 2 = loaded zones, 3 = whole world); offers for remote admins are sent once their numbers are in.</summary>
    private static void PumpOffer()
    {
        for (int i = remoteOffers.Count - 1; i >= 0; i--)
        {
            var (card, target) = remoteOffers[i];
            if (!card.Preview.IsComplete) continue;
            remoteOffers.RemoveAt(i);
            if (card.Preview.Rejected) { Log?.LogInfo("[DesignMode] No regeneration offer was made to the admin: " + card.Preview.Message); continue; }
            try { ProfileSync.SendRegenOffer(target, card); }
            catch (Exception ex) { Log?.LogWarning($"[DesignMode] Could not send the regeneration offer: {ex.Message}"); }
        }
        RegenCard? o = offer;
        if (o == null || o.Result == 0) return;
        if (o.Result >= 2 && !o.Preview.IsComplete) { o.Result = 0; return; }       // the buttons wait for the numbers; this is only a stray answer
        offer = null;
        if (o.Result == 1) { Status = "terrain rebuilt; objects were left as they are"; return; }
        if (WorldConfigStore.IsRemoteClient) return;
        RegenChoice choice = o.Result == 2 ? RegenChoice.Loaded : RegenChoice.World;
        EnsureSubscribed();
        string text = RegenStep(o.Area, choice, "design edit (" + o.Modules + ")");
        Report(text);
    }

    private static void Report(string summary)
    {
        Status = summary;
        Log?.LogInfo("[DesignMode] " + summary);
        try { Applied?.Invoke(summary); }
        catch (Exception ex) { Log?.LogWarning($"[DesignMode] An Applied handler failed: {ex.Message}"); }
    }

    /// <summary>World unload: forget everything that was waiting.</summary>
    internal static void Reset()
    {
        pending = null;
        run = null;
        offer = null;
        remoteOffers.Clear();
        Acknowledged.Clear();
        DesignRegenPreview.Reset();
        Status = "idle";
        CancelBiome();
        ProfileSync.ResetDesign();
    }

    internal static bool IsBusy => pending != null || run != null;

    /// <summary>Diagnostics only (<see cref="DesignDiagnostics"/>): what the pipeline is doing right now, one word plus a count.</summary>
    internal static string DiagnosticStage
        => run != null ? run.Stage.ToString() : pending != null ? $"pending({pending.Files.Count} file(s))" : "idle";

    /// <summary>Other players are connected while the world is in design mode (the banner "World is still in design mode"). Cheap, cached for a second.</summary>
    internal static bool OthersConnected()
    {
        float now = Time.unscaledTime;
        if (now - othersAt < 1f) return others;
        othersAt = now;
        others = false;
        try
        {
            ZNet? z = ZNet.instance;
            if (z == null) return false;
            if (z.IsServer())
            {
                foreach (ZNetPeer peer in z.GetPeers())
                {
                    if (peer == null || !peer.IsReady()) continue;
                    if (!z.IsAdmin(peer.m_socket.GetHostName())) { others = true; break; }
                }
            }
            else others = z.GetNrOfPlayers() > 1;
        }
        catch { others = false; }
        return others;
    }

    private static float othersAt = -10f;
    private static bool others;

    // ------------------------------------------------------------------------------------------------------------ the server applies a remote admin's upload

    /// <summary>
    /// Server: a validated upload from a remote admin. The files are written through the store as ONE batch (all or nothing; design mode unlocks worldgen for editors),
    /// the modules are told through the file-changed path (they republish), and the normal pipeline runs and pushes the result to everyone. An empty list with a
    /// <paramref name="regen"/> choice is a regeneration request on its own (the admin picked it on their offer).
    /// </summary>
    internal static string ApplyRemoteEdit(string who, string module, RegenChoice regen, IReadOnlyList<(string name, byte[] data)> files, AreaSet? area, object? offerTo = null)
    {
        if (!Active || WorldConfigStore.IsRemoteClient) return "design mode is not active on this server";
        string label = ProfileSync.Sanitize(module).Length > 0 ? ProfileSync.Sanitize(module) + " (" + who + ")" : who;
        if (files.Count == 0)
        {
            if (regen < RegenChoice.Loaded) return "nothing to do";
            EnsureSubscribed();
            Report(RegenStep(area, regen, "design edit (" + label + ")"));
            return "";
        }
        if (!WorldConfigStore.WriteBatch(files, out string error)) return "the server could not write the files: " + error;
        var written = files.Select(f => f.name).ToList();
        foreach (string name in written)
        {
            try { ModuleRegistry.DispatchExternalFileChanged(WorldConfigStore.ResolveWritePath(name)); }
            catch (Exception ex) { Log?.LogWarning($"[DesignMode] A module failed to republish {ProfileSync.Sanitize(name)}: {ex.Message}"); }
        }
        var worldgenFiles = written.Where(n => WorldConfigStore.IsWorldgenFile(n) || !WorldConfigStore.IsInlineSyncExtension(n)).ToList();
        if (worldgenFiles.Count > 0) Enqueue(label, worldgenFiles, area, regen != RegenChoice.None, fromServer: false, forced: regen, confirmedByEditor: true, offerTo: offerTo);
        Log?.LogInfo($"[DesignMode] Applied {written.Count} file(s) uploaded by {who}: {string.Join(", ", written.Select(ProfileSync.Sanitize))}.");
        return "";
    }

    // ------------------------------------------------------------------------------------------------------------ what a remote admin may upload

    internal const long MaxUploadFileBytes = 64L * 1024 * 1024;
    internal const long MaxUploadJsonBytes = 8L * 1024 * 1024;
    internal const long MaxUploadTotalBytes = 128L * 1024 * 1024;

    /// <summary>Why a file may not be uploaded (null = fine): a registered synced file or a canonical template, a plain name, no per-world bookkeeping.</summary>
    internal static string? CheckUploadName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || name.Contains("..") || name.Length > 80) return "bad file name";
        if (WorldConfigStore.IsWorldSizeFile(name)) return WorldConfigStore.WorldSizeFrozenMessage;
        if (WorldConfigStore.IsPerWorldOnly(name)) return "per-world bookkeeping files cannot be uploaded";
        if (name.Equals(WorldConfigStore.MarkerFileName, StringComparison.OrdinalIgnoreCase)) return "the world marker cannot be uploaded";
        if (!WorldConfigStore.IsSynced(name) && !WorldConfigStore.IsCanonicalTemplate(name)) return "not a BetterWorlds config file";
        string ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
        if (ext != ".json" && ext != ".png" && ext != ".cfg" && ext != ".txt" && !(ext == ".clear" && ClearMaskFile.IsClearMask(name))) return "file type not allowed";
        return null;
    }

    /// <summary>
    /// Content checks of an uploaded file. JSON: must parse as an object, at most 64 levels deep and 400,000 values, only finite numbers within +/-1e9, strings under 1 MB
    /// (modules clamp their own settings; this is the net under them). PNG: structure, every chunk CRC, header against the file's role (<see cref="PngValidator"/>).
    /// Null = fine.
    /// </summary>
    internal static string? CheckUploadContent(string name, byte[] data)
    {
        string ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
        if (ext == ".json")
        {
            if (data.Length > MaxUploadJsonBytes) return "JSON file too large";
            try
            {
                var token = Newtonsoft.Json.Linq.JToken.Parse(System.Text.Encoding.UTF8.GetString(data));
                if (token is not Newtonsoft.Json.Linq.JObject root) return "not a JSON object";
                int count = 0;
                foreach (var t in root.DescendantsAndSelf())
                {
                    if (++count > 400_000) return "too many values";
                    if (t is Newtonsoft.Json.Linq.JValue v)
                    {
                        if (v.Value is double d)
                        {
                            if (double.IsNaN(d) || double.IsInfinity(d)) return "contains NaN or Infinity";
                            if (Math.Abs(d) > 1e9) return "contains a number outside +/-1e9";
                        }
                        else if (v.Value is long l && Math.Abs((double)l) > 1e9) return "contains a number outside +/-1e9";
                        else if (v.Value is string str && str.Length > 1_000_000) return "contains a string over 1 MB";
                    }
                    int depth = 0;
                    for (var p = t.Parent; p != null && depth < 70; p = p.Parent) depth++;
                    if (depth > 64) return "nested more than 64 levels";
                }
            }
            catch (Exception ex) { return "not valid JSON: " + ex.Message; }
        }
        else if (ext == ".png")
        {
            if (data.Length > MaxUploadFileBytes) return "image too large";
            return PngValidator.Validate(name, data);
        }
        else if (ext == ".clear")
        {
            // the Tarn clear mask: a binary of up to 16384 x 16384 bits (32 MiB), header checked the way BetterRoutes reads it
            if (data.Length > MaxUploadFileBytes) return "clear mask too large";
            return ClearMaskFile.IsClearMask(name) ? ClearMaskFile.Check(data) : "file type not allowed";
        }
        else if (ext == ".txt")
        {
            // the alt-biome legend (altbiomemap.txt): a few hundred short lines of UTF-8 text
            if (data.Length > 1024 * 1024) return "text file too large (over 1 MiB)";
            try { string text = new System.Text.UTF8Encoding(false, true).GetString(data); if (text.IndexOf('\0') >= 0) return "contains a NUL character"; }
            catch (Exception) { return "not valid UTF-8 text"; }
        }
        else if (data.Length > MaxUploadJsonBytes) return "file too large";
        return null;
    }
}
