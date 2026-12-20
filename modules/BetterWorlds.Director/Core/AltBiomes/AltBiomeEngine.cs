// Portions derived from Better Continents (BetterContinents.AltBiomeControl.cs, BetterContinents.AltBiomeReport.cs, LGPL-2.1, by Wubarrk): the alt-biome engine.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core.AltBiomes;

/// <summary>The planting published by Lands: one immutable object behind one volatile reference, so a reader on any thread sees one source with its own options and version.</summary>
internal sealed class PlantingSnapshot
{
    public readonly IAltBiomeSource? Source;
    public readonly AltBiomeOptions Options;
    public readonly int Version;
    public readonly string Reason;
    /// <summary>The world has a painted <c>biomemap.png</c> (it may lack a biome: the empty-biome guards).</summary>
    public readonly bool HasBiomeMapFile;
    public readonly string SourceHash;
    /// <summary>The classes resolved against the game's alt biomes (<see cref="AltBiomePlacement.Resolve"/>); main thread only.</summary>
    internal PlantResolution? Resolution;

    public PlantingSnapshot(IAltBiomeSource? source, AltBiomeOptions options, int version, string reason, bool hasBiomeMapFile)
    {
        Source = source;
        Options = options;
        Version = version;
        Reason = reason;
        HasBiomeMapFile = hasBiomeMapFile;
        string hash = "";
        try
        {
            hash = source?.ContentHash ?? "";
        }
        catch (Exception)
        {
        }
        SourceHash = hash;
    }

    /// <summary>Any painted pixel or point plant at all.</summary>
    public bool HasPlanting => Source != null && (Source.HasPaintedCells || Source.Points.Count > 0);

    /// <summary>Any painted pixel: only then are regions split (point plants alone use the game's own regions).</summary>
    public bool HasPainted => Source != null && Source.HasPaintedCells;
}

/// <summary>What a grid was built with, to tell whether it matches the planting published now (<see cref="AltBiomeEngine.Staleness"/>).</summary>
internal sealed class BuildStamp
{
    public readonly int Version;
    /// <summary>Non-empty when the regions were split for a painted source: the source's hash. A different value needs the sector build again.</summary>
    public readonly string SplitKey;
    /// <summary>Everything the assignment depends on besides the regions: the source, the options, the layout's ratio and the grid's cell.</summary>
    public readonly string AssignKey;

    public BuildStamp(int version, string splitKey, string assignKey)
    {
        Version = version;
        SplitKey = splitKey;
        AssignKey = assignKey;
    }
}

/// <summary>
/// The alt-biome engine (ALTBIOMES-DESIGN.md). Valheim 1.0 decides alt biomes per <see cref="BiomeSector"/>: a 4-connected region of one biome on a grid of points (AshLands, DeepNorth and
/// Ocean are one world-wide region each); every consumer (terrain corner biomes, vegetation, spawns, locations, environments, music) reads the result through
/// <c>WorldGenerator.GetBiomeSector</c> or <c>Heightmap.m_cornerAltBiomes</c>. This engine plants alt biomes where a planting layer says so (planted patches are split out into regions of their
/// own and get their alt biomes BEFORE the game's random placement, so they count toward its quotas), gives the world control over the game's random placement (mode, fixed seed,
/// multipliers, per-name overrides, and on a scaled layout the region-size window and distances that follow the world), and fixes the pipeline for worlds the game never expected (land
/// beyond the sampled disc, a biome the grid does not have). It builds on the layout group's grid (<see cref="LayoutGrid"/>) and never hard-codes 2048 or 12 m.
/// <para>
/// It is INERT and UNPATCHED on a world with no planting, default options and a layout ratio of 1: a vanilla world runs the game's code byte for byte. Otherwise the patches
/// (<see cref="AltBiomePatches"/>, one Harmony id) are applied by <see cref="Publish"/> and removed when it stops being active; before they are applied the IL of the methods they replace is
/// fingerprinted, and on a mismatch (a game update) the engine stays off, says so once and shows a banner. A BepInEx entry <c>[AltBiomes] Enabled</c> is the kill switch.
/// </para>
/// Who calls what: Lands calls <see cref="Publish"/> on the main thread from <c>OnWorldConfigLoaded</c> / <c>ReloadFromDisk</c> (design mode) / <c>OnWorldUnload</c> (null source,
/// <see cref="AltBiomeOptions.Default"/>), before <c>VerifyBiomeData</c> builds the grid; <c>BiomeGridRebuilder</c> calls <see cref="Staleness"/>, <see cref="Reassign"/> and
/// <see cref="OnGridPublished"/>; the Director calls <see cref="Install"/> once from <c>BetterWorldsDirector.Awake</c>.
/// <para>Not yet tested in game: the engine is proved offline against the game's real <c>GenerateSectors</c> and IL.</para>
/// </summary>
public static class AltBiomeEngine
{
    private static PlantingSnapshot current = new PlantingSnapshot(null, AltBiomeOptions.Default, 0, "start", false);

    private sealed class Change
    {
        public readonly int Count;
        public readonly WorldRect? Area;
        public Change(int count, WorldRect? area) { Count = count; Area = area; }
    }

    private sealed class Hashes
    {
        public readonly int Grid, Assignment;
        public Hashes(int grid, int assignment) { Grid = grid; Assignment = assignment; }
    }

    private static Change lastChange = new Change(0, null);
    private static Hashes lastHashes = new Hashes(0, 0);

    internal static PlantingSnapshot Snapshot => Volatile.Read(ref current);

    // ---------------------------------------------------------------------------------------------------------------------------------- log

    private static ManualLogSource? log;

    /// <summary>For the tests: (level 0 info, 1 warning, 2 error; text). Null: the Director's BepInEx log.</summary>
    internal static Action<int, string>? Sink;

    private static void Write(int level, string text)
    {
        Action<int, string>? sink = Sink;
        if (sink != null)
        {
            sink(level, text);
            return;
        }
        ManualLogSource? l = log ?? BetterWorldsDirector.Log;
        if (l == null)
            return;
        text = "[BetterWorlds] " + text;
        if (level == 0) l.LogInfo(text);
        else if (level == 1) l.LogWarning(text);
        else l.LogError(text);
    }

    internal static void Info(string text) => Write(0, text);
    internal static void Warn(string text) => Write(1, text);
    internal static void Error(string text) => Write(2, text);

    private static readonly HashSet<string> Warned = new HashSet<string>();

    /// <summary>A warning given once per world load.</summary>
    internal static void WarnOnce(string key, string message)
    {
        if (Warned.Add(key))
            Warn(message);
    }

    /// <summary>The last failure of the engine (planting, building the regions), shown as a banner in the Utilities tab and the report; null when none since the world loaded.</summary>
    internal static string? LastFailure { get; private set; }

    /// <summary>
    /// A planting error. The world carries on (decision A4.1/4: the game's own regions and random placement stand, or the previous data on a reload); the failure is logged loudly
    /// and kept for the banner.
    /// </summary>
    internal static void Fail(string what, Exception e)
    {
        Exception cause = (e is AggregateException ae ? ae.Flatten().InnerExceptions.FirstOrDefault() ?? e : e).GetBaseException();
        string world = SafeWorldName();
        string text = $"Alt biomes: {what} failed for world '{world}': {cause.Message}. The world carries on without the planting that failed (the game's own regions and random placement stand); fix the alt-biome map or its legend and reload.";
        LastFailure = text;
        Error(text);
        Error(cause.ToString());
    }

    private static string SafeWorldName()
    {
        try
        {
            return ZNet.World?.m_name ?? WorldGenerator.instance?.m_world?.m_name ?? "?";
        }
        catch (Exception)
        {
            return "?";
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- publish

    /// <summary>
    /// The world's planting: Lands, main thread, from <c>OnWorldConfigLoaded</c> / <c>ReloadFromDisk</c> (design mode) / <c>OnWorldUnload</c> (null, <see cref="AltBiomeOptions.Default"/>).
    /// Before <c>VerifyBiomeData</c> builds the grid. Builds nothing heavy; the source is immutable. Applies or removes the patches.
    /// </summary>
    public static void Publish(IAltBiomeSource? source, AltBiomeOptions options, string reason)
    {
        bool mapFile = false;
        try
        {
            mapFile = WorldConfigStore.Exists("biomemap.png");
        }
        catch (Exception)
        {
        }
        var next = new PlantingSnapshot(source, options ?? AltBiomeOptions.Default, Volatile.Read(ref current).Version + 1, reason ?? "", mapFile);
        PlantingSnapshot previous = Volatile.Read(ref current);
        Volatile.Write(ref current, next);
        Reconcile(previous, next);
    }

    /// <summary>
    /// A source, or options other than the defaults, or a layout that is not the game's size (the random rules follow it); and the engine is switched on and is not held back by a
    /// failed fingerprint. (The menu world and a Better Continents world are refused where the engine acts: <see cref="Eligible"/>.)
    /// </summary>
    public static bool Active => Enabled && !fingerprintFailed && bindProblem == null && coreProblem == null && Wants(Snapshot);

    private static bool Wants(PlantingSnapshot snap) => snap.Source != null || OptionsMatter(snap) || AltBiomePlacement.LayoutRatio() != 1.0;

    /// <summary>
    /// The options change something: they are not the defaults, where a Grid that cuts nothing on this world (Vanilla, or WorldEdge where Better Continents' cut-off does not apply) counts as the
    /// default, so a Grid key alone never switches the engine on for a world it does not concern (an imported Better Continents config says WorldEdge for every world).
    /// </summary>
    private static bool OptionsMatter(PlantingSnapshot snap)
    {
        AltBiomeOptions o = snap.Options;
        if (o.IsDefault)
            return false;
        if (!o.Grid.HasValue)
            return true;
        AltBiomeOptions withoutGrid = o.Clone();
        withoutGrid.Grid = null;
        return !withoutGrid.IsDefault || CurrentCutoff(snap) > 0f;
    }

    /// <summary>Bumps on every <see cref="Publish"/>.</summary>
    public static int Version => Volatile.Read(ref current).Version;

    /// <summary>
    /// The engine acts at all: <see cref="Install"/> was called (the Director calls it only when <c>[AltBiomes] Enabled</c> is true) and the entry says true. Before <see cref="Install"/>,
    /// or with the switch off, <see cref="Publish"/> only stores the snapshot: nothing is patched and the game's alt biomes run untouched.
    /// </summary>
    internal static bool Enabled => installCalled && configEnabled;

    private static bool installCalled;
    private static bool configEnabled = true;

    /// <summary>Whether this grid is one the engine may act on: not the menu world, not a Better Continents world (BC10 runs its own).</summary>
    internal static bool Eligible(AltBiomeWorldData data)
    {
        World? world = data.m_world;
        if (world != null && world.m_menu)
            return false;
        try
        {
            if (WorldConfigStore.IsLegacyWorld)
                return false;
        }
        catch (Exception)
        {
        }
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- install

    private static Harmony? harmony;
    private static bool fingerprintChecked, fingerprintFailed;
    private static string fingerprintProblem = "";
    private static bool coreOn, fallbackOn, guardsOn, gridLacksBiome;
    /// <summary>A patch target that is not in this game (found at <see cref="Install"/>), or the first patch that could not be applied; null while all is well.</summary>
    private static string? bindProblem, patchProblem;
    /// <summary>The core patch set could not be applied (rolled back): the engine stays off until the game restarts.</summary>
    private static string? coreProblem;
    /// <summary>What was last announced in the log (null: nothing yet), so a world load that changes nothing says nothing.</summary>
    private static bool? announcedOn;

    /// <summary>The squared radius past which the fallback hands out a plain region (the grid's sampled radius).</summary>
    internal static volatile float FallbackRadiusSq = float.MaxValue;

    /// <summary>The Director, once, from <c>BetterWorldsDirector.Awake</c>: the engine keeps the log, reads its kill switch and registers <c>bw_altbiomes</c>.</summary>
    public static void Install(Harmony directorHarmony, ManualLogSource directorLog)
    {
        if (installCalled)
            return;
        installCalled = true;
        log = directorLog;
        try
        {
            var config = BetterWorldsDirector.Instance?.Config;
            if (config != null)
                configEnabled = config.Bind("AltBiomes", "Enabled", true,
                    "The alt-biome engine: planted alt biomes (alt colours in biomemap.png, altbiomemap.png), altbiomes.json and the random rules that follow a scaled world. false = the game's own alt biomes everywhere (it needs a restart).").Value;
        }
        catch (Exception ex)
        {
            Warn($"Alt biomes: could not read the [AltBiomes] Enabled entry ({ex.Message}); the engine stays enabled.");
        }
        try
        {
            AltBiomeReport.RegisterCommand();
            // The game builds its command table when the terminal first opens.
            directorHarmony.CreateProcessor(AccessTools.Method(typeof(Terminal), "InitTerminal")).AddPostfix(new HarmonyMethod(typeof(AltBiomeEngine).GetMethod(nameof(TerminalReady), BindingFlags.Static | BindingFlags.NonPublic))).Patch();
        }
        catch (Exception ex)
        {
            Warn($"Alt biomes: could not register the bw_altbiomes console command: {ex.Message}");
        }
        try
        {
            WorldSize.Changed += _ => Reconcile(null, Snapshot);
        }
        catch (Exception ex)
        {
            Warn($"Alt biomes: could not follow the world size: {ex.Message}");
        }
        if (!configEnabled)
        {
            Info("Alt biomes: switched off by [AltBiomes] Enabled = false: the game's own alt biomes everywhere.");
            return;
        }
        // Bound and fingerprinted now (not at the first world), so the Utilities tab can say whether the engine is usable before any world loads.
        CheckBindings();
        if (!fingerprintChecked)
            CheckFingerprint();
        // A planting published before the Director got here (it should not happen: Lands publishes at world load).
        Reconcile(null, Snapshot);
    }

    /// <summary>Every patch target must resolve in this game; a core part that does not keeps the engine off (a half-patched core would replace the game's regions without its placement).</summary>
    private static void CheckBindings()
    {
        bindProblem = null;
        foreach (AltBiomePatches.Part part in AltBiomePatches.CoreParts.Concat(AltBiomePatches.FallbackParts).Concat(AltBiomePatches.GuardParts))
        {
            MethodBase? target = null;
            try
            {
                target = part.Target();
            }
            catch (Exception)
            {
            }
            if (target == null)
            {
                bindProblem = $"patch failed: {part.Name} is not in this game";
                Error($"Alt biomes: {bindProblem}.");
                if (AltBiomePatches.CoreParts.Contains(part))
                    LastFailure = "Alt biomes: " + bindProblem + "; the engine stays off and the game's own alt biomes stand.";
                return;
            }
        }
    }

    /// <summary>The Director's Utilities tab: the patches the engine needs are bound, the startup IL fingerprint held and the switch is on.</summary>
    public static bool Installed => installCalled && configEnabled && !fingerprintFailed && bindProblem == null && patchProblem == null && ForeignReason() == null;

    /// <summary>Null while <see cref="Installed"/>; otherwise one line: never called, off by the switch, fingerprint mismatch after a game update, a foreign prefix or transpiler on a method it replaces, or the patch that failed.</summary>
    public static string? NotInstalledReason
    {
        get
        {
            if (!installCalled)
                return "never called (the Director did not install the engine)";
            if (!configEnabled)
                return "off by [AltBiomes] Enabled = false";
            if (fingerprintFailed)
                return "fingerprint mismatch after a game update: " + fingerprintProblem;
            if (bindProblem != null)
                return bindProblem;
            if (patchProblem != null)
                return patchProblem;
            return ForeignReason();
        }
    }

    private static void TerminalReady() => AltBiomeReport.RegisterCommand();

    /// <summary>Applies or removes the three patch sets to match the published planting and the layout. Main thread; never throws.</summary>
    private static void Reconcile(PlantingSnapshot? previous, PlantingSnapshot snap)
    {
        try
        {
            bool wantCore = Enabled && Wants(snap);
            if (wantCore && !fingerprintChecked)
                CheckFingerprint();
            if (fingerprintFailed || bindProblem != null || coreProblem != null)
                wantCore = false;
            bool wantFallback = Enabled && FallbackWanted(snap) && bindProblem == null;
            bool wantGuards = Enabled && (snap.HasBiomeMapFile || gridLacksBiome) && bindProblem == null;
            SetSet(ref coreOn, wantCore, AltBiomePatches.CoreParts, "core", rollback: true);
            SetSet(ref fallbackOn, wantFallback, AltBiomePatches.FallbackParts, "fallback", rollback: false);
            SetSet(ref guardsOn, wantGuards, AltBiomePatches.GuardParts, "guards", rollback: false);
            float cut = CurrentCutoff(snap);
            float sampled = cut > 0f ? cut : LayoutGrid.Current.EdgeRadius;
            FallbackRadiusSq = fallbackOn ? sampled * sampled : float.MaxValue;
            // Said when it turns on and when it turns off again, not at every world load of a vanilla world.
            bool on = coreOn;
            if (on != (announcedOn == true))
            {
                announcedOn = on;
                if (on)
                    Info($"Alt biomes: engine ON ({snap.Reason}): {(snap.Source != null ? snap.Source.Describe() : "no planting")}; {snap.Options.Summary()}; layout x{AltBiomePlacement.LayoutRatio().ToString("0.###", CultureInfo.InvariantCulture)}.");
                else
                    Info($"Alt biomes: engine off ({snap.Reason}): the game's own alt biomes.");
            }
        }
        catch (Exception ex)
        {
            Error($"Alt biomes: could not switch the engine's patches: {ex}");
        }
    }

    /// <summary>The world's geometry the fallback decision reads (the offline tests replace it).</summary>
    internal static Func<WorldGeometry> WorldNow = () => WorldSize.Current;

    /// <summary>The generator's own biome at a position, for land the grid does not describe (the offline tests replace it: the generator's noise cannot run outside the engine).</summary>
    internal static Func<WorldGenerator, float, float, Heightmap.Biome> BiomeAt = (generator, x, z) => generator.GetBiome(x, z);

    /// <summary>
    /// The grid's sampled disc is smaller than the world: a vanilla-layout world over 10.5 km (the grid stays the game's 2048 at 12 m; everything past it is Ocean at -1000), or a grid that
    /// <c>"Grid": "WorldEdge"</c> stops at the world's edge (<see cref="CutoffRadius"/>; as Better Continents, positions past it keep their real biome, without alt biomes).
    /// </summary>
    internal static bool FallbackWanted(PlantingSnapshot? snap = null)
    {
        WorldGeometry world = WorldNow();
        LayoutGridSpec grid = LayoutGrid.Current;
        return (!world.IsVanilla && grid.EdgeRadius < world.TotalRadius - 0.5f) || CurrentCutoff(snap ?? Snapshot) > 0f;
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- Grid: WorldEdge

    /// <summary>The world has no edge (Better Continents' Map Edge Drop-off = false): there is nothing to stop at (the offline tests replace it).</summary>
    internal static Func<bool> NoEdgeNow = () => EdgePatches.NoEdgeWanted;

    /// <summary>Expand World Size lays out the grid itself (the offline tests replace it).</summary>
    internal static Func<bool> ExternalGridNow = () => ExpandWorldCompat.ExpandWorldSizeInstalled;

    /// <summary>The grid the game is patched to (the offline tests replace it).</summary>
    internal static Func<LayoutGridSpec> GridNow = () => LayoutGrid.Current;

    /// <summary>
    /// Better Continents' Grid cut-off (its <c>AltBiomeControl.Configure</c>): the radius where the alt-biome grid stops sampling, or 0 for none. Only <c>"Grid": "WorldEdge"</c> written in
    /// altbiomes.json cuts, and only where Better Continents did: on a grid that is the game's own 10,500 m disc (a world not laid out to its size; a world that is has a grid ending at its edge already),
    /// for a world whose edge (World Radius + Edge Size) is inside 10,500 m and that has an edge at all, and not while Expand World Size lays out the grid. No Grid key and <c>"Vanilla"</c> cut nothing,
    /// which is what every world did before 0.11.2. Pure.
    /// </summary>
    public static float CutoffRadius(AltBiomeGridMode? grid, LayoutGridSpec spec, WorldGeometry? world, bool noEdge, bool externalGrid)
    {
        if (grid != AltBiomeGridMode.WorldEdge || world == null || noEdge || externalGrid || !spec.IsVanilla)
            return 0f;
        float edge = world.TotalRadius;
        return edge > 0f && edge < LayoutGrid.VanillaEdgeRadius ? edge : 0f;
    }

    /// <summary>The cut-off of the loaded world for a snapshot's options (0: none). Never throws.</summary>
    internal static float CurrentCutoff(PlantingSnapshot snap)
    {
        try
        {
            return CutoffRadius(snap.Options.Grid, GridNow(), WorldNow(), NoEdgeNow(), ExternalGridNow());
        }
        catch (Exception)
        {
            return 0f;
        }
    }

    /// <summary>
    /// Better Continents' <c>ApplyCutoff</c>: after the points are sampled and before the regions are built, every point beyond <paramref name="radius"/> becomes ocean at -1000, exactly as the game marks
    /// those beyond its 10,500 m. A point already marked so is left alone, so running it again on a grid that was cut changes nothing. Returns the points it marked.
    /// </summary>
    internal static int ApplyCutoff(AltBiomeWorldData data, LayoutGridSpec spec, float radius)
    {
        if (radius <= 0f)
            return 0;
        float r2 = radius * radius;
        Heightmap.BiomeIndex ocean = Heightmap.Biome.Ocean.ToBiomeIndex();
        int size = data.Size, cut = 0;
        for (int i = 0; i < size; i++)
        {
            float y = spec.CellToWorld(i);
            for (int j = 0; j < size; j++)
            {
                float x = spec.CellToWorld(j);
                if (x * x + y * y > r2 && data.PointHeights[j, i] != -1000f)
                {
                    data.PointBiomes[j, i] = ocean;
                    data.PointHeights[j, i] = -1000f;
                    cut++;
                }
            }
        }
        return cut;
    }

    private static void SetSet(ref bool state, bool want, AltBiomePatches.Part[] parts, string name, bool rollback)
    {
        if (state == want)
            return;
        harmony ??= new Harmony(AltBiomePatches.HarmonyId);
        Harmony h = harmony;
        int failed = 0;
        var applied = new List<AltBiomePatches.Part>();
        foreach (AltBiomePatches.Part part in parts)
        {
            try
            {
                if (want)
                {
                    part.Patch(h);
                    applied.Add(part);
                }
                else
                    part.Unpatch(h);
            }
            catch (Exception ex)
            {
                failed++;
                patchProblem ??= $"patch failed: {part.Name} ({(ex.InnerException ?? ex).Message})";
                Error($"Alt biomes: could not {(want ? "patch" : "unpatch")} {part}: {(ex.InnerException ?? ex).Message}");
                if (want && rollback)
                    break;
            }
        }
        if (want && failed > 0 && rollback)
        {
            // The core set is all or nothing: the replaced GenerateSectors without the placement around it would leave planted regions with no alt biomes.
            foreach (AltBiomePatches.Part part in applied)
            {
                try
                {
                    part.Unpatch(h);
                }
                catch (Exception)
                {
                }
            }
            coreProblem = patchProblem;
            LastFailure = "Alt biomes: " + patchProblem + "; the engine stays off and the game's own alt biomes stand.";
            state = false;
            return;
        }
        state = want;
        if (!want)
            patchProblem = null;
        if (want && failed > 0)
            Warn($"Alt biomes: {failed} of {parts.Length} {name} patch(es) could not be applied (see above).");
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- IL fingerprint

    private static List<CodeInstruction> Il(MethodBase? method) =>
        method == null ? new List<CodeInstruction>() : PatchProcessor.GetOriginalInstructions(method);

    private static List<string> CallsOf(List<CodeInstruction> codes) =>
        codes.Where(c => (c.opcode == OpCodes.Call || c.opcode == OpCodes.Callvirt || c.opcode == OpCodes.Newobj) && c.operand is MethodBase)
            .Select(c => ((MethodBase)c.operand).DeclaringType?.Name + "::" + ((MethodBase)c.operand).Name).ToList();

    /// <summary>
    /// The facts the engine's replacement of <c>GenerateSectors</c> and its patches of <c>GenerateAltBiomes</c> rely on, read from the IL of the installed game: VerifyBiomeData is
    /// <c>RemoveCache</c>, <c>GenerateBiomePoints</c>, <c>GenerateSectors</c>; <c>GenerateSectors</c> ends with <c>GenerateAltBiomes</c> (then the empty <c>dbStep</c>); <c>GenerateAltBiomes</c> has two <c>GetSeed</c> calls,
    /// one <c>Utils.Shuffle</c> and one <c>CanAddModifier</c> call, with the draw before it. On a mismatch the engine stays off.
    /// </summary>
    internal static string? Fingerprint()
    {
        try
        {
            List<string> verify = CallsOf(Il(AccessTools.Method(typeof(AltBiomeWorldData), nameof(AltBiomeWorldData.VerifyBiomeData))));
            if (!verify.SequenceEqual(new[] { "AltBiomeWorldData::RemoveCache", "AltBiomeWorldData::GenerateBiomePoints", "AltBiomeWorldData::GenerateSectors" }))
                return "VerifyBiomeData is not RemoveCache, GenerateBiomePoints, GenerateSectors (" + string.Join(", ", verify) + ")";
            // dbStep is the game's empty debug hook: the last call is GenerateAltBiomes(), then dbStep("GenerateAltBiomes()").
            List<string> sectors = CallsOf(Il(AccessTools.Method(typeof(AltBiomeWorldData), nameof(AltBiomeWorldData.GenerateSectors)))).Where(c => c != "AltBiomeWorldData::dbStep").ToList();
            if (sectors.Count == 0 || sectors[sectors.Count - 1] != "AltBiomeWorldData::GenerateAltBiomes" || sectors.Count(s => s == "AltBiomeWorldData::GenerateAltBiomes") != 1)
                return "GenerateSectors does not end with its one call to GenerateAltBiomes";
            List<CodeInstruction> place = Il(AccessTools.Method(typeof(AltBiomeWorldData), nameof(AltBiomeWorldData.GenerateAltBiomes)));
            List<string> calls = CallsOf(place);
            if (calls.Count(c => c == "WorldGenerator::GetSeed") != 2)
                return "GenerateAltBiomes does not call WorldGenerator.GetSeed exactly twice";
            if (calls.Count(c => c == "Utils::Shuffle") != 1)
                return "GenerateAltBiomes does not call Utils.Shuffle exactly once";
            if (calls.Count(c => c == "BiomeSector::CanAddModifier") != 1)
                return "GenerateAltBiomes does not call BiomeSector.CanAddModifier exactly once";
            int draw = calls.FindIndex(c => c == "Random::Range");
            if (draw < 0 || draw > calls.IndexOf("BiomeSector::CanAddModifier"))
                return "GenerateAltBiomes does not draw its random number before CanAddModifier";
            return null;
        }
        catch (Exception ex)
        {
            return "the IL could not be read: " + ex.Message;
        }
    }

    /// <summary>What the engine asks before it patches (the offline tests replace it to see the engine stay off).</summary>
    internal static Func<string?> FingerprintCheck = Fingerprint;

    private static void CheckFingerprint()
    {
        fingerprintChecked = true;
        string? problem = FingerprintCheck();
        if (problem == null)
            return;
        fingerprintFailed = true;
        fingerprintProblem = "the game's alt-biome code is not what this engine was written for (" + problem + "); the game's own alt biomes stand.";
        LastFailure = "Alt biomes: " + fingerprintProblem;
        Error("Alt biomes: " + fingerprintProblem);
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- patch entry points

    private static readonly BiomeSector[] PlainSectors = Enumerable.Range(0, (int)Heightmap.BiomeIndex.Count).Select(i => new BiomeSector(null, ((Heightmap.BiomeIndex)i).ToBiome())).ToArray();

    // Expand World Data adds biomes past the game's BiomeIndex.Count (its ToBiomeIndex answers up to 32 for them): their plain regions are made on first
    // use. Worker threads may race to make one; both results are equal, so the race is harmless.
    private static readonly BiomeSector?[] ExtraPlainSectors = new BiomeSector?[33];

    /// <summary>The game's <c>ToBiomeIndex</c> (Expand World Data extends it to 32 for its biomes). A seam for the offline tests, which run without Expand World Data.</summary>
    internal static Func<Heightmap.Biome, int> BiomeIndexOf = biome => (int)biome.ToBiomeIndex();

    /// <summary>A region with no alt biomes for positions the grid does not describe. Never throws (it is asked inside the GetBiomeSector postfixes).</summary>
    internal static BiomeSector PlainSector(Heightmap.Biome biome)
    {
        try
        {
            int index = BiomeIndexOf(biome);
            if (index >= 0 && index < PlainSectors.Length) return PlainSectors[index];
            if (index >= 0 && index < ExtraPlainSectors.Length)
            {
                BiomeSector? made = Volatile.Read(ref ExtraPlainSectors[index]);
                if (made != null) return made;
                made = new BiomeSector(null, biome);
                Volatile.Write(ref ExtraPlainSectors[index], made);
                return made;
            }
            return PlainSectors[0];
        }
        catch (Exception)
        {
            return PlainSectors[0];
        }
    }

    internal static void BeforeVerify(World world)
    {
        try
        {
            Warned.Clear();
            AltBiomePatches.ForgetReports();
            LastFailure = null;
            gridLacksBiome = false;
            if (world == null || world.m_menu)
                return;
            PlantingSnapshot snap = Snapshot;
            if (snap.Source != null)
            {
                if (AltBiomeList.m_altBiomes.Count == 0)
                    Warn("Alt biomes: the game has no alt biomes loaded yet, so nothing can be planted.");
                AltBiomePlacement.Resolve(snap);
            }
        }
        catch (Exception e)
        {
            Fail("resolving the alt-biome legend", e);
        }
    }

    internal static void AfterVerify(World world)
    {
        try
        {
            AltBiomeWorldData? data = world?.m_biomeData;
            if (data == null || !data.IsReady)
                return;
            CheckForMissingBiomes(data);
            OnGridPublished(data, null);
        }
        catch (Exception e)
        {
            Error($"Alt biomes: the world-load report failed: {e}");
        }
    }

    /// <summary>A grid that lacks a biome (a painted map without Mistlands) needs the empty-biome guards before the locations are generated.</summary>
    private static void CheckForMissingBiomes(AltBiomeWorldData data)
    {
        if (gridLacksBiome)
            return;
        foreach (Heightmap.Biome biome in new[] { Heightmap.Biome.Meadows, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain, Heightmap.Biome.BlackForest, Heightmap.Biome.Plains, Heightmap.Biome.Mistlands })
        {
            if (!data.Biomes.TryGetValue(biome, out BiomeTypeInfo? info) || info.AllPoints.Count == 0)
            {
                gridLacksBiome = true;
                Reconcile(Snapshot, Snapshot);
                return;
            }
        }
    }

    /// <summary>Unity's random state, saved and put back around <see cref="Reassign"/>; behind delegates (compiled only when they run) so the offline tests can compile the method, which they cannot with Unity's native entry points in it.</summary>
    internal static Func<object?> SaveRandom = static () => UnityEngine.Random.state;

    internal static Action<object?> RestoreRandom = static state =>
    {
        if (state is UnityEngine.Random.State saved)
            UnityEngine.Random.state = saved;
    };

    /// <summary>What ends the replaced <c>GenerateSectors</c> and what <see cref="Reassign"/> runs: the game's own <c>GenerateAltBiomes()</c> (patched, so the placement around it runs). The offline tests put a transcription of its body here, because Unity's native RNG cannot be called outside the engine.</summary>
    internal static Action<AltBiomeWorldData> Place = d => d.GenerateAltBiomes();

    /// <summary>The replacement of <c>GenerateSectors</c> (the planted build, the fast flood fill). False: the game's own method runs.</summary>
    internal static bool TryGenerateSectors(AltBiomeWorldData data)
    {
        PlantingSnapshot snap = Snapshot;
        if (!Active || !Eligible(data) || ForeignSkip(nameof(AltBiomeWorldData.GenerateSectors)))
            return false;
        float cutoff = CurrentCutoff(snap);
        if (cutoff > 0f)
        {
            int marked = ApplyCutoff(data, GridNow(), cutoff);
            if (marked > 0)
                Info($"Alt biomes: the grid stops at the world's edge ({cutoff.ToString("0", CultureInfo.InvariantCulture)} m, altbiomes.json Grid WorldEdge); {marked} grid points beyond it marked as ocean.");
        }
        bool painted = snap.HasPainted && snap.Options.Mode != AltBiomeMode.Off;
        bool fast = AltBiomeFastSectors.UseFor(data);
        if (!painted && !fast)
            return false;
        GridState state = AltBiomeRegions.StateOf(data);
        state.ResetSplit();
        byte[]? keys = null;
        if (painted)
        {
            try
            {
                PlantResolution? plan = AltBiomePlacement.Resolve(snap);
                if (plan != null)
                {
                    keys = AltBiomeRegions.SampleKeys(data, snap.Source!, plan, state);
                    if (state.PlantedCells == 0)
                    {
                        state.PartitionSummary = "no painted pixel lands on land its colour can change";
                        keys = null;
                    }
                }
            }
            catch (Exception e)
            {
                Fail("sampling the alt-biome map", e);
                state.ResetSplit();
                keys = null;
                if (!fast)
                    return false;
            }
        }
        try
        {
            AltBiomeRegions.BuildSectors(data, keys, state, fast);
        }
        catch (Exception e)
        {
            Fail("building the regions", e);
            AltBiomeRegions.ResetSectors(data);
            state.ResetSplit();
            return false;
        }
        if (state.Split)
            Info($"Alt biomes: {state.PartitionSummary}.");
        // As the game's GenerateSectors ends. Outside the build on purpose: a placement failure surfaces exactly as it would from the game's own method.
        Place(data);
        return true;
    }

    /// <summary>Another mod's transpiler on the method, or a prefix of its own that can skip it: the engine leaves the method to the game and says so.</summary>
    private static bool ForeignSkip(string methodName)
    {
        string? owners = ForeignOwners(methodName);
        if (owners != null)
            WarnOnce("foreign:" + methodName, $"Alt biomes: another mod ({owners}) patches AltBiomeWorldData.{methodName}; the engine leaves it to the game (no planted regions, no fast flood fill).");
        return owners != null;
    }

    private static string? ForeignOwners(string methodName)
    {
        try
        {
            MethodInfo? target = AccessTools.Method(typeof(AltBiomeWorldData), methodName);
            Patches? patches = target == null ? null : Harmony.GetPatchInfo(target);
            if (patches == null)
                return null;
            var owners = new SortedSet<string>(StringComparer.Ordinal);
            foreach (Patch t in patches.Transpilers)
                if (!Friendly(t.owner))
                    owners.Add(t.owner);
            foreach (Patch p in patches.Prefixes)
                if (!Friendly(p.owner) && p.PatchMethod.ReturnType != typeof(void))
                    owners.Add(p.owner);
            return owners.Count == 0 ? null : string.Join(", ", owners);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? ForeignReason()
    {
        string? owners = ForeignOwners(nameof(AltBiomeWorldData.GenerateSectors));
        return owners == null ? null : $"a foreign prefix or transpiler on AltBiomeWorldData.GenerateSectors ({owners})";
    }

    private static bool Friendly(string owner) => owner == AltBiomePatches.HarmonyId || owner.StartsWith("com.wubarrk.betterworlds", StringComparison.Ordinal);

    internal static AltBiomeRun? BeginPlacement(AltBiomeWorldData data)
    {
        PlantingSnapshot snap = Snapshot;
        if (!Active || !Eligible(data))
            return null;
        try
        {
            AltBiomeRun run = AltBiomePlacement.BeginRun(data, snap);
            run.State.Built = StampFor(snap, data, run.State.Split);
            return run;
        }
        catch (Exception e)
        {
            AltBiomePlacement.AbortRun(data, null);
            Fail("starting the alt-biome placement", e);
            return null;
        }
    }

    internal static void EndPlacement(AltBiomeWorldData data, AltBiomeRun run)
    {
        try
        {
            AltBiomePlacement.EndRun(data, run);
        }
        catch (Exception e)
        {
            Error($"Alt biomes: ending the placement failed: {e}");
        }
    }

    internal static void AbortPlacement(AltBiomeWorldData data, AltBiomeRun? run, Exception cause)
    {
        try
        {
            AltBiomePlacement.AbortRun(data, run);
            if (run != null)
                Error($"Alt biomes: placement failed ({cause.Message}); the alt-biome settings were restored.");
        }
        catch (Exception e)
        {
            Error($"Alt biomes: restoring after a failed placement failed: {e}");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- staleness

    private static BuildStamp StampFor(PlantingSnapshot snap, AltBiomeWorldData data, bool split)
    {
        double ratio = AltBiomePlacement.LayoutRatio();
        float cell = AltBiomePlacement.CellMetres(data);
        string assign = string.Join("|", snap.SourceHash, snap.Options.ToJson(), ratio.ToString("R", CultureInfo.InvariantCulture), cell.ToString("R", CultureInfo.InvariantCulture), data.Size.ToString(CultureInfo.InvariantCulture));
        return new BuildStamp(snap.Version, split ? snap.SourceHash : "", assign);
    }

    /// <summary>
    /// What a grid built earlier needs before it matches the planting published now (design mode: <c>BiomeGridRebuilder</c>). A grid with no stamp while the engine is active (the first alt
    /// file of a world that had none), and a stamped grid while the engine is inactive (the last alt pixel erased), need the regions again; the same planting needs nothing; only
    /// <c>altbiomes.json</c> (or the layout) changed: the alt biomes are assigned again in place.
    /// </summary>
    public static AltBiomeStale Staleness(AltBiomeWorldData built)
    {
        if (built == null)
            return AltBiomeStale.None;
        PlantingSnapshot snap = Snapshot;
        BuildStamp? stamp = AltBiomeRegions.PeekState(built)?.Built;
        bool active = Active;
        if (stamp == null)
            return active ? AltBiomeStale.Sectors : AltBiomeStale.None;
        if (!active)
            return AltBiomeStale.Sectors;
        bool splitNow = snap.HasPainted && snap.Options.Mode != AltBiomeMode.Off;
        string splitKey = splitNow ? snap.SourceHash : "";
        if (!string.Equals(splitKey, stamp.SplitKey, StringComparison.Ordinal))
            return AltBiomeStale.Sectors;
        return string.Equals(StampFor(snap, built, splitNow).AssignKey, stamp.AssignKey, StringComparison.Ordinal) ? AltBiomeStale.None : AltBiomeStale.Assignment;
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- reassign

    /// <summary>
    /// Main thread. Clears the assignments of <paramref name="live"/> and runs the (patched) <c>GenerateAltBiomes</c> again, in place: milliseconds, no flood fill, no stall. Safe because
    /// only main-thread code reads <c>BiomeSector.AltBiomes</c>. A failure puts the previous assignment back. The game's <c>Random.state</c> is saved and restored around it.
    /// </summary>
    public static void Reassign(AltBiomeWorldData live)
    {
        if (live == null || !live.IsReady)
            return;
        var beforeAlts = new List<KeyValuePair<AltBiome, List<BiomeSector>>>();
        foreach (AltBiome alt in AltBiomeList.m_altBiomes)
            beforeAlts.Add(new KeyValuePair<AltBiome, List<BiomeSector>>(alt, new List<BiomeSector>(alt.Sectors)));
        var beforeSectors = new Dictionary<BiomeSector, List<AltBiome>>();
        foreach (BiomeSector s in live.Sectors)
            if (s.AltBiomes.Count > 0)
                beforeSectors[s] = new List<AltBiome>(s.AltBiomes);
        object? randomState = SaveRandom();
        Warned.Clear();
        try
        {
            // The game's own placement (engine off, or a foreign skip) never clears what an earlier run assigned; the engine's does the same again, harmlessly.
            AltBiomePlacement.ClearAssignments(live);
            AltBiomePlacement.RestoreCreationOrder(live);
            Place(live);
        }
        catch (Exception e)
        {
            foreach (BiomeSector s in live.Sectors)
                s.AltBiomes.Clear();
            foreach (KeyValuePair<BiomeSector, List<AltBiome>> kv in beforeSectors)
                kv.Key.AltBiomes.AddRange(kv.Value);
            foreach (KeyValuePair<AltBiome, List<BiomeSector>> kv in beforeAlts)
            {
                kv.Key.Sectors.Clear();
                kv.Key.Sectors.AddRange(kv.Value);
            }
            Fail("assigning the alt biomes again", e);
            return;
        }
        finally
        {
            RestoreRandom(randomState);
        }
        GridState state = AltBiomeRegions.StateOf(live);
        ComputeHashes(live);
        // The regions are the same: what changed is which regions have which alt biomes.
        int cells = 0;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        Dictionary<BiomeSector, SectorFacts> facts = AltBiomeRegions.EnsureFacts(live);
        foreach (BiomeSector s in live.Sectors)
        {
            beforeSectors.TryGetValue(s, out List<AltBiome>? was);
            if (SameSet(was, s.AltBiomes))
                continue;
            if (!facts.TryGetValue(s, out SectorFacts? f) || f.Area == 0)
                continue;
            cells += f.Area;
            minX = Math.Min(minX, f.MinX);
            maxX = Math.Max(maxX, f.MaxX);
            minY = Math.Min(minY, f.MinY);
            maxY = Math.Max(maxY, f.MaxY);
        }
        Volatile.Write(ref lastChange, new Change(cells, cells > 0 ? CellBox(live, minX, minY, maxX, maxY) : (WorldRect?)null));
        _ = state;
        RaiseRebuilt("reassign");
    }

    private static bool SameSet(List<AltBiome>? a, List<AltBiome> b)
    {
        int na = a?.Count ?? 0;
        if (na != b.Count)
            return false;
        if (na == 0)
            return true;
        foreach (AltBiome x in b)
            if (!a!.Contains(x))
                return false;
        return true;
    }

    private static WorldRect CellBox(AltBiomeWorldData data, int minX, int minY, int maxX, int maxY)
    {
        float half = AltBiomePlacement.CellMetres(data) / 2f;
        LayoutGridSpec grid = LayoutGrid.Current;
        return new WorldRect(grid.CellToWorld(minX) - half, grid.CellToWorld(minY) - half, grid.CellToWorld(maxX) + half, grid.CellToWorld(maxY) + half);
    }

    /// <summary>For the offline tests: unpatches everything, forgets the published planting and every flag, as a fresh start.</summary>
    internal static void ResetForTests()
    {
        harmony ??= new Harmony(AltBiomePatches.HarmonyId);
        SetSet(ref coreOn, false, AltBiomePatches.CoreParts, "core", rollback: false);
        SetSet(ref fallbackOn, false, AltBiomePatches.FallbackParts, "fallback", rollback: false);
        SetSet(ref guardsOn, false, AltBiomePatches.GuardParts, "guards", rollback: false);
        Volatile.Write(ref current, new PlantingSnapshot(null, AltBiomeOptions.Default, Volatile.Read(ref current).Version + 1, "reset", false));
        fingerprintChecked = fingerprintFailed = gridLacksBiome = false;
        fingerprintProblem = "";
        bindProblem = patchProblem = coreProblem = null;
        announcedOn = null;
        FingerprintCheck = Fingerprint;
        WorldNow = () => WorldSize.Current;
        BiomeAt = (generator, x, z) => generator.GetBiome(x, z);
        installCalled = true;
        configEnabled = true;
        LastFailure = null;
        Warned.Clear();
        Place = d => d.GenerateAltBiomes();
        SaveRandom = static () => UnityEngine.Random.state;
        RestoreRandom = static state =>
        {
            if (state is UnityEngine.Random.State saved)
                UnityEngine.Random.state = saved;
        };
        FallbackRadiusSq = float.MaxValue;
        Volatile.Write(ref lastChange, new Change(0, null));
        Volatile.Write(ref lastHashes, new Hashes(0, 0));
    }

    /// <summary>For the offline tests: as if <see cref="Install"/> was never called (false) or was called with the entry on (true) / off.</summary>
    internal static void SetInstallForTests(bool called, bool entry)
    {
        installCalled = called;
        configEnabled = entry;
    }

    internal static void CheckBindingsForTests() => CheckBindings();

    internal static bool CoreInstalled => coreOn;
    internal static bool FallbackInstalled => fallbackOn;
    internal static bool GuardsInstalled => guardsOn;

    // ---------------------------------------------------------------------------------------------------------------------------------- publishing a grid

    /// <summary>
    /// A grid became the live one (the world load, or a rebuild): its hashes, the report lines in the log, and <see cref="LastChange"/>: the cells whose set of alt biomes differs from
    /// <paramref name="previous"/> (null: the world load, nothing to compare). Main thread.
    /// </summary>
    public static void OnGridPublished(AltBiomeWorldData data, AltBiomeWorldData? previous)
    {
        if (data == null)
            return;
        try
        {
            if (previous != null)
                Volatile.Write(ref lastChange, DiffGrids(previous, data));
            else
                Volatile.Write(ref lastChange, new Change(0, null));
            ComputeHashes(data);
            if (Active || AltBiomeRegions.PeekState(data)?.Built != null)
            {
                foreach (string line in AltBiomeReport.Summary(data, detailed: false, previous == null ? "world load" : "rebuild"))
                    Info(line);
                foreach (string line in AltBiomeReport.PlantedLines(data, 100))
                    Info(line);
            }
        }
        catch (Exception e)
        {
            Error($"Alt biomes: the grid report failed: {e}");
        }
        // Every published grid, also when the report failed: the Director's design mode counts these to tell its own run's LastChange from an older one.
        RaiseRebuilt(previous == null ? "world load" : "rebuild");
    }

    private static int Signature(BiomeSector s)
    {
        if (s == null || s.AltBiomes.Count == 0)
            return 0;
        uint h = 2166136261;
        foreach (string name in s.AltBiomes.Select(a => a.m_name ?? "").OrderBy(n => n, StringComparer.Ordinal))
        {
            Mix(ref h, name);
        }
        return unchecked((int)h) | 1;
    }

    private static Change DiffGrids(AltBiomeWorldData old, AltBiomeWorldData fresh)
    {
        if (old.Size != fresh.Size || old.PointSectors == null || fresh.PointSectors == null)
            return new Change(fresh.Size * fresh.Size, fresh.Size > 0 ? CellBox(fresh, 0, 0, fresh.Size - 1, fresh.Size - 1) : (WorldRect?)null);
        int size = fresh.Size;
        var oldSig = new Dictionary<BiomeSector, int>();
        var newSig = new Dictionary<BiomeSector, int>();
        BiomeSector[,] a = old.PointSectors, b = fresh.PointSectors;
        BiomeSector? lastA = null, lastB = null;
        bool lastDiffers = false;
        long cells = 0;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int x = 0; x < size; x++)
        {
            for (int y = 0; y < size; y++)
            {
                BiomeSector sa = a[x, y], sb = b[x, y];
                if (!ReferenceEquals(sa, lastA) || !ReferenceEquals(sb, lastB))
                {
                    lastA = sa;
                    lastB = sb;
                    int ha = 0, hb = 0;
                    if (sa != null && !oldSig.TryGetValue(sa, out ha)) oldSig[sa] = ha = Signature(sa);
                    if (sb != null && !newSig.TryGetValue(sb, out hb)) newSig[sb] = hb = Signature(sb);
                    lastDiffers = ha != hb;
                }
                if (lastDiffers)
                {
                    cells++;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }
        return new Change((int)Math.Min(cells, int.MaxValue), cells > 0 ? CellBox(fresh, minX, minY, maxX, maxY) : (WorldRect?)null);
    }

    /// <summary>How many cells' sets of alt biomes the last rebuild or reassignment changed, and their bounding rectangle in world metres (null when nothing changed).</summary>
    public static (int Count, WorldRect? Area) LastChange
    {
        get
        {
            Change c = Volatile.Read(ref lastChange);
            return (c.Count, c.Area);
        }
    }

    /// <summary>The agreement hashes of the live grid: (grid, assignment). (0, 0) until a grid is published.</summary>
    public static (int Grid, int Assignment) LastHashes
    {
        get
        {
            Hashes h = Volatile.Read(ref lastHashes);
            return (h.Grid, h.Assignment);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- hashes

    private static void Mix(ref uint h, int value)
    {
        unchecked
        {
            for (int i = 0; i < 4; i++)
            {
                h ^= (byte)(value >> (i * 8));
                h *= 16777619;
            }
        }
    }

    private static void Mix(ref uint h, string value)
    {
        unchecked
        {
            foreach (char c in value)
            {
                h ^= c;
                h *= 16777619;
            }
            h ^= 0xff;
            h *= 16777619;
        }
    }

    /// <summary>
    /// FNV-1a. The grid hash covers the regions (grid size, region count, per region biome, border count, area, first cell); the assignment hash covers which region has which alt biomes
    /// (first cell, biome, names). Two machines that built the same grid from the same files have the same pair.
    /// </summary>
    internal static (int Grid, int Assignment) ComputeHashes(AltBiomeWorldData data)
    {
        GridState state = AltBiomeRegions.StateOf(data);
        Dictionary<BiomeSector, SectorFacts> facts = AltBiomeRegions.EnsureFacts(data);
        uint grid = 2166136261, assignment = 2166136261;
        Mix(ref grid, data.Size);
        Mix(ref grid, data.Sectors.Count);
        foreach (BiomeSector s in data.Sectors)
        {
            SectorFacts info = facts.TryGetValue(s, out SectorFacts? f) ? f : new SectorFacts();
            Mix(ref grid, (int)s.Biome);
            Mix(ref grid, s.EdgeCount);
            Mix(ref grid, info.Area);
            Mix(ref grid, info.SeedX);
            Mix(ref grid, info.SeedY);
            if (s.AltBiomes.Count == 0)
                continue;
            Mix(ref assignment, info.SeedX);
            Mix(ref assignment, info.SeedY);
            Mix(ref assignment, (int)s.Biome);
            foreach (AltBiome alt in s.AltBiomes)
                Mix(ref assignment, alt.m_name ?? "");
        }
        state.GridHash = unchecked((int)grid);
        state.AssignmentHash = unchecked((int)assignment);
        state.HashesDone = true;
        Volatile.Write(ref lastHashes, new Hashes(state.GridHash, state.AssignmentHash));
        return (state.GridHash, state.AssignmentHash);
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- reports

    /// <summary>The lines of the alt-biome report (the Utilities tab shows <c>Summary(false)</c>).</summary>
    public static IReadOnlyList<string> Summary(bool detailed)
    {
        AltBiomeWorldData? data = null;
        try
        {
            data = ZNet.World?.m_biomeData ?? WorldGenerator.instance?.m_world?.m_biomeData;
        }
        catch (Exception)
        {
        }
        var lines = new List<string>();
        if (!Enabled)
        {
            lines.Add("Alt biomes off ([AltBiomes] Enabled = false): the game's own alt biomes everywhere.");
            return lines;
        }
        if (LastFailure != null)
            lines.Add("!! " + LastFailure);
        if (data == null || !data.IsReady)
        {
            PlantingSnapshot s = Snapshot;
            lines.Add("Alt biomes: " + (s.Source != null ? s.Source.Describe() : "no planting") + "; " + s.Options.Summary() + (Active ? " (the grid is built when the world loads)" : " (engine off)"));
            return lines;
        }
        lines.AddRange(AltBiomeReport.Summary(data, detailed, "report"));
        return lines;
    }

    /// <summary>Raised on the main thread for every grid published (<c>"world load"</c>, <c>"rebuild"</c>) and when the alt biomes were assigned again (<c>"reassign"</c>); a subscriber that throws does not stop the others.</summary>
    public static event Action<string>? Rebuilt;

    internal static void RaiseRebuilt(string why)
    {
        Action<string>? handlers = Rebuilt;
        if (handlers == null)
            return;
        foreach (Delegate d in handlers.GetInvocationList())
        {
            try
            {
                ((Action<string>)d)(why);
            }
            catch (Exception e)
            {
                Error($"Alt biomes: a Rebuilt subscriber threw: {e}");
            }
        }
    }
}
