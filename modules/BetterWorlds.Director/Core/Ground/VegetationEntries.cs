// Derived from Better Continents 10 (LGPL-2.1): ZoneSystemPatch.PlaceVegetationPrefix / PlaceVegetationSaveCurrent / PlaceVegetationPostfix / InsideClearAreaPostfix (its vegetation map and twin guard).
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Something that keeps ONE kind of plant off a piece of ground when a zone is generated (the vegetation map's <c>-Plant</c> and <c>none</c>). Unlike <see cref="IVegetationClearSource"/> it is told which
/// vegetation entry is placing: <see cref="VegetationEntries"/> follows <c>PlaceVegetation</c>'s loop. Main thread; <see cref="Covers"/> runs per candidate point, so it must be cheap and never throw.
/// </summary>
public interface IVegetationEntrySource
{
    string Name { get; }

    /// <summary>Cheap prefilter for the 64 m zone before its placement: false means the source keeps nothing out of it.</summary>
    bool MayCoverZone(int zx, int zz);

    /// <summary>Whether a plant of <paramref name="prefabName"/> must not stand at this world X/Z.</summary>
    bool Covers(float wx, float wz, string prefabName);
}

/// <summary>
/// Which vegetation entry <c>ZoneSystem.PlaceVegetation</c> is placing now, for the checks that depend on the plant: the entry sources (<see cref="IVegetationEntrySource"/>, the vegetation map) and the twin
/// guard (<see cref="VegetationTwins"/>, a world rule). A transpiler puts one call before the loop's first read of <c>m_enable</c> (once per entry; Expand World Data puts its own tracking at the same place
/// and leaves the read there). When another mod has rewritten the loop so that there is no such read, nothing is inserted: the entry checks then do nothing and the log says so once, instead of the patch
/// failing. The checks run in the Director's one <c>InsideClearArea</c> postfix, after the position sources (roads, lake beds, ...), the twin guard last (it records what is placed).
/// Main thread only, one zone at a time; nothing is done in a pass with no entry source and no guard.
/// </summary>
public static class VegetationEntries
{
    private static readonly object Gate = new object();
    private static IVegetationEntrySource[] sources = new IVegetationEntrySource[0];
    private static readonly Dictionary<string, long> Hits = new Dictionary<string, long>(StringComparer.Ordinal);

    public static int SourceCount => Volatile.Read(ref sources).Length;

    public static IReadOnlyList<string> SourceNames
    {
        get
        {
            IVegetationEntrySource[] s = Volatile.Read(ref sources);
            var names = new List<string>(s.Length);
            foreach (IVegetationEntrySource x in s) names.Add(x.Name);
            return names;
        }
    }

    /// <summary>Adds a source (main thread). The same object twice keeps one.</summary>
    public static void Register(IVegetationEntrySource source)
    {
        if (source == null) return;
        lock (Gate)
        {
            var list = new List<IVegetationEntrySource>(sources);
            if (list.Contains(source)) return;
            list.Add(source);
            Volatile.Write(ref sources, list.ToArray());
        }
        GroundStatus.NoteRegistered("vegetation entry", source.Name);
        if (!TrackerInstalled)
            BetterWorldsDirector.Log?.LogWarning($"[VegetationEntries] '{source.Name}' is registered, but PlaceVegetation's entry tracking is not installed ({TrackerState}): it keeps no plant out.");
    }

    public static void Unregister(IVegetationEntrySource source)
    {
        if (source == null) return;
        lock (Gate)
        {
            var list = new List<IVegetationEntrySource>(sources);
            if (!list.Remove(source)) return;
            Volatile.Write(ref sources, list.ToArray());
        }
    }

    // ------------------------------------------------------------------------------------------------------------ the twin guard's switch

    private static volatile bool twinGuard;

    /// <summary>The loaded world's twin guard (<c>maps_worldgen.json</c> TwinGuard, on the machine that generates zones); set by the Better Continents maps module when a world loads.</summary>
    public static bool TwinGuard
    {
        get => twinGuard;
        set => twinGuard = value;
    }

    public static string TwinGuardState => !TwinGuard ? "off in this world" : TrackerInstalled ? "on" : "on, but NOT installed (" + TrackerState + ")";

    // ------------------------------------------------------------------------------------------------------------ the transpiler's state

    /// <summary>Whether the transpiler found the read to track (false before the Director patched, or when another mod rewrote the loop).</summary>
    public static bool TrackerInstalled { get; private set; }
    public static string TrackerState { get; private set; } = "not patched yet";

    // ------------------------------------------------------------------------------------------------------------ one pass

    private struct Named
    {
        public string? Name;
        public int Hash;
    }

    // The entries' prefab names, read once (Unity's name getter allocates); the entry list lives as long as the ZoneSystem.
    private static readonly Dictionary<ZoneSystem.ZoneVegetation, Named> NameCache = new Dictionary<ZoneSystem.ZoneVegetation, Named>();
    private static object? namesFor;

    private static bool passOpen;
    private static Vector2s passZone;
    private static IVegetationEntrySource[] passSources = new IVegetationEntrySource[0];
    private static VegetationTwins.Pass? twins;
    private static string? currentName;
    private static int currentHash, currentTurn;

    /// <summary>A pass is running and something checks its entries (the postfix's quick test).</summary>
    internal static bool PassOpen => passOpen;

    /// <summary>
    /// PlaceVegetation prefix: a pass begins over a zone. The entry sources that may cover the zone are kept for the pass; the twin guard reads the zone's objects so far. Nothing when neither applies.
    /// </summary>
    internal static void Begin(Vector2s zone)
    {
        passOpen = false;
        twins = null;
        currentName = null;
        currentHash = 0;
        currentTurn = 0;
        if (!TrackerInstalled) return;
        IVegetationEntrySource[] all = Volatile.Read(ref sources);
        if (all.Length == 0 && !TwinGuard) return;           // the usual world: nothing to follow, nothing allocated
        var keep = new List<IVegetationEntrySource>(all.Length);
        foreach (IVegetationEntrySource s in all)
        {
            try { if (s.MayCoverZone(zone.x, zone.y)) keep.Add(s); }
            catch { /* a failing source keeps nothing out */ }
        }
        passSources = keep.ToArray();
        if (TwinGuard) twins = VegetationTwins.BeginPass(zone);
        passZone = zone;
        passOpen = passSources.Length > 0 || twins != null;
    }

    /// <summary>The transpiler's call, once per entry of the loop: takes the entry and leaves it for the game's read of <c>m_enable</c>.</summary>
    public static ZoneSystem.ZoneVegetation Track(ZoneSystem.ZoneVegetation vegetation)
    {
        if (!passOpen) return vegetation;
        try
        {
            Named n = default;
            if (vegetation != null)
            {
                if (!ReferenceEquals(namesFor, ZoneSystem.instance))
                {
                    NameCache.Clear();
                    namesFor = ZoneSystem.instance;
                }
                if (!NameCache.TryGetValue(vegetation, out n))
                {
                    n = new Named();
                    if (vegetation.m_prefab)
                    {
                        n.Name = vegetation.m_prefab.name;
                        n.Hash = n.Name.GetStableHashCode();
                    }
                    NameCache[vegetation] = n;
                }
            }
            Enter(n.Name, n.Hash);
        }
        catch
        {
            Enter(null, 0);
        }
        return vegetation!;
    }

    /// <summary>The next entry's turn: its prefab name (null: none, nothing is checked) and the name's stable hash (the twin guard's key, as a ZDO's prefab). The offline tests call it directly.</summary>
    internal static void Enter(string? prefabName, int prefabHash)
    {
        currentTurn++;
        currentName = prefabName;
        currentHash = prefabName == null ? 0 : prefabHash;
    }

    /// <summary>
    /// The InsideClearArea postfix's question for a point no other source covers: true when the entry being placed must not stand here (an entry source covers it for its plant, or the twin guard finds a
    /// twin). A point that passes is recorded by the twin guard as placed. Main thread; never throws.
    /// </summary>
    internal static bool Check(float x, float z)
    {
        if (!passOpen || currentName == null) return false;
        IVegetationEntrySource[] s = passSources;
        for (int i = 0; i < s.Length; i++)
        {
            try
            {
                if (!s[i].Covers(x, z, currentName)) continue;
                NoteHit(s[i], x, z);
                return true;
            }
            catch { /* a failing source keeps nothing out */ }
        }
        VegetationTwins.Pass? pass = twins;
        return pass != null && currentHash != 0 && pass.Skip(currentHash, currentTurn, x, z);
    }

    /// <summary>PlaceVegetation finalizer: the pass is over (its twin counts join the totals).</summary>
    internal static void End()
    {
        VegetationTwins.Pass? pass = twins;
        passOpen = false;
        twins = null;
        currentName = null;
        currentHash = 0;
        passSources = new IVegetationEntrySource[0];
        if (pass != null) VegetationTwins.Ended(pass, passZone);
    }

    private static void NoteHit(IVegetationEntrySource source, float wx, float wz)
    {
        bool first;
        lock (Gate)
        {
            Hits.TryGetValue(source.Name, out long n);
            first = n == 0;
            Hits[source.Name] = n + 1;
        }
        if (first) BetterWorldsDirector.Log?.LogInfo($"[VegetationEntries] first point kept clear: '{source.Name}' kept {currentName} off ({wx:F1}, {wz:F1})");
    }

    /// <summary>How many candidate points each entry source has kept clear since the game started.</summary>
    public static IReadOnlyDictionary<string, long> HitCounts
    {
        get { lock (Gate) return new Dictionary<string, long>(Hits); }
    }

    /// <summary>One line for the Utilities tab.</summary>
    public static string Describe()
    {
        long total = 0;
        lock (Gate) foreach (long v in Hits.Values) total += v;
        return "Vegetation entries: " + SourceCount + " source(s)" + (SourceCount > 0 ? " [" + string.Join(", ", SourceNames) + "]" : "") + "; tracking " + TrackerState
               + "; " + total + " point(s) kept clear; twin guard " + TwinGuardState + " (" + VegetationTwins.SkippedBefore + " + " + VegetationTwins.SkippedOther + " copies kept out)";
    }

    // ------------------------------------------------------------------------------------------------------------ the transpiler

    /// <summary>
    /// Inserts <see cref="Track"/> before the first read of <c>ZoneVegetation.m_enable</c> (it takes the entry the read is about and leaves it on the stack). No such read: the code is left as it is.
    /// </summary>
    internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
    {
        var enable = AccessTools.Field(typeof(ZoneSystem.ZoneVegetation), nameof(ZoneSystem.ZoneVegetation.m_enable));
        var codes = new List<CodeInstruction>(instructions);
        int at = enable == null ? -1 : codes.FindIndex(code => code.LoadsField(enable));
        if (at < 0)
        {
            TrackerInstalled = false;
            TrackerState = "NOT installed: PlaceVegetation has no read of m_enable to follow (another mod rewrote its loop)";
            BetterWorldsDirector.Log?.LogWarning("[VegetationEntries] ZoneSystem.PlaceVegetation has no m_enable read to track: the vegetation map's -Plant / none and the twin guard are off.");
            return codes;
        }
        codes.Insert(at, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(VegetationEntries), nameof(Track))));
        TrackerInstalled = true;
        TrackerState = "installed";
        return codes;
    }
}

/// <summary>ZoneSystem.PlaceVegetation: the prefix opens the pass, the transpiler follows the entries, the finalizer closes the pass (also when the game's method throws). Main thread.</summary>
[HarmonyPatch(typeof(ZoneSystem), "PlaceVegetation")]
internal static class VegetationEntryPatch
{
    private static void Prefix(Vector2s zoneID)
    {
        try { VegetationEntries.Begin(zoneID); }
        catch (Exception) { VegetationEntries.End(); }
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => VegetationEntries.Transpile(instructions);

    private static Exception? Finalizer(Exception? __exception)
    {
        try { VegetationEntries.End(); }
        catch (Exception) { /* never hide the game's own exception */ }
        return __exception;
    }
}
