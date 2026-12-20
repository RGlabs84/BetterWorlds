// Derived from Better Continents 10 (LGPL-2.1): the one postfix on ZoneSystem.InsideClearArea of BakedVegetation.cs. The registry is new for BetterWorlds (ROADS-DESIGN 3.4).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Something that keeps the game's trees, bushes, rocks and pickables off a piece of ground when a zone is generated: a road's corridor, the bake layer's footprints, a lake bed,
/// a Tarn clear mask, the clear brush. <see cref="VegetationClear"/> asks all sources from ONE postfix on <c>ZoneSystem.InsideClearArea</c>, which the game calls for each candidate
/// point of <c>PlaceVegetation</c> after every random roll: a point that is covered is simply not planted, so nothing has to be destroyed and a regenerated zone never grows it back.
/// <para>
/// <see cref="MayCoverZone"/> and <see cref="Covers"/> are thread-safe and allocation-free (the same rules as <see cref="IGroundPaintSource"/>); <see cref="PrepareZone"/> runs on the main thread
/// just before the zone's vegetation is placed and may take a few milliseconds (a source that needs a shape computed builds it there; one that takes over 20 ms is logged).
/// </para>
/// </summary>
public interface IVegetationClearSource
{
    string Name { get; }

    /// <summary>Cheap prefilter for the 64 m zone (index floor((coordinate + 32) / 64)): false means the source certainly clears nothing in it.</summary>
    bool MayCoverZone(int zx, int zz);

    /// <summary>Main thread, before <c>PlaceVegetation</c> of that zone (only for a zone <see cref="MayCoverZone"/> said yes to).</summary>
    void PrepareZone(int zx, int zz);

    /// <summary>Whether vegetation at this world X/Z must not be planted.</summary>
    bool Covers(float wx, float wz);
}

/// <summary>Base class with an empty <see cref="PrepareZone"/> (the sources that need no warm-up).</summary>
public abstract class VegetationClearSource : IVegetationClearSource
{
    public abstract string Name { get; }
    public abstract bool MayCoverZone(int zx, int zz);
    public virtual void PrepareZone(int zx, int zz) { }
    public abstract bool Covers(float wx, float wz);
}

/// <summary>
/// The shared vegetation-clear seam. Register a source when you have something to keep clear and unregister it when you have not (a world with no source runs the game's own code:
/// the postfix returns after one volatile read).
/// </summary>
public static class VegetationClear
{
    private static readonly object Gate = new object();
    private static IVegetationClearSource[] sources = new IVegetationClearSource[0];
    private static readonly Dictionary<string, long> Hits = new Dictionary<string, long>();
    private static int selfTested;
    private static string patchState = "not checked yet";

    /// <summary>Harmony priority of the postfix: it only ORs into the result, so any value is fine; the default keeps it with the other mods' postfixes.</summary>
    internal static IVegetationClearSource[] Sources => Volatile.Read(ref sources);

    public static int SourceCount => Volatile.Read(ref sources).Length;

    public static IReadOnlyList<string> SourceNames
    {
        get
        {
            IVegetationClearSource[] s = Volatile.Read(ref sources);
            var names = new List<string>(s.Length);
            foreach (IVegetationClearSource x in s) names.Add(x.Name);
            return names;
        }
    }

    /// <summary>Adds a source (main thread). The same object twice keeps one. The first registration checks that the game's method is patched and says so in the log.</summary>
    public static void Register(IVegetationClearSource source)
    {
        if (source == null) return;
        lock (Gate)
        {
            var list = new List<IVegetationClearSource>(sources);
            if (list.Contains(source)) return;
            list.Add(source);
            Volatile.Write(ref sources, list.ToArray());
        }
        GroundStatus.NoteRegistered("clear", source.Name);
        SelfTest();
    }

    public static void Unregister(IVegetationClearSource source)
    {
        if (source == null) return;
        lock (Gate)
        {
            var list = new List<IVegetationClearSource>(sources);
            if (!list.Remove(source)) return;
            Volatile.Write(ref sources, list.ToArray());
        }
    }

    /// <summary>Whether any source keeps this point clear. Thread-safe, allocation-free.</summary>
    public static bool Covers(float wx, float wz)
    {
        IVegetationClearSource[] s = Volatile.Read(ref sources);
        if (s.Length == 0) return false;
        int zx = (int)Math.Floor(((double)wx + 32.0) / 64.0), zz = (int)Math.Floor(((double)wz + 32.0) / 64.0);
        for (int i = 0; i < s.Length; i++)
        {
            try
            {
                if (s[i].MayCoverZone(zx, zz) && s[i].Covers(wx, wz)) return true;
            }
            catch { /* a failing source clears nothing */ }
        }
        return false;
    }

    /// <summary>The name of the first source that covers the point, or null (diagnostics; not the hot path).</summary>
    public static string? CoveredBy(float wx, float wz)
    {
        IVegetationClearSource[] s = Volatile.Read(ref sources);
        int zx = (int)Math.Floor(((double)wx + 32.0) / 64.0), zz = (int)Math.Floor(((double)wz + 32.0) / 64.0);
        for (int i = 0; i < s.Length; i++)
        {
            try
            {
                if (s[i].MayCoverZone(zx, zz) && s[i].Covers(wx, wz)) return s[i].Name;
            }
            catch { /* skip */ }
        }
        return null;
    }

    /// <summary>Raised on the main thread when a source says what it covers changed (zones, or null = everywhere): the road sweep and the Studio listen.</summary>
    public static event Action<IVegetationClearSource, IReadOnlyList<Vector2s>?>? SourceChanged;

    /// <summary>A source's coverage changed. Trees already standing are not removed by this (the road sweep does that, on request); zones generated from now on follow it.</summary>
    public static void Changed(IVegetationClearSource source, IReadOnlyList<Vector2s>? zones)
    {
        try { SourceChanged?.Invoke(source, zones); }
        catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[VegetationClear] a SourceChanged handler failed: {ex.Message}"); }
    }

    /// <summary>How many candidate points each source has kept clear since the game started (main thread bookkeeping of the postfix).</summary>
    public static IReadOnlyDictionary<string, long> HitCounts
    {
        get { lock (Gate) return new Dictionary<string, long>(Hits); }
    }

    /// <summary>One sentence for the Utilities tab and <c>bw_roads status</c>: is <c>InsideClearArea</c> patched, and has it ever kept a point clear.</summary>
    public static string PatchSummary()
    {
        long total = 0;
        lock (Gate) foreach (long v in Hits.Values) total += v;
        return "InsideClearArea postfix " + patchState + "; " + total + " point(s) kept clear so far";
    }

    // ---- main thread: called by the two patches below

    internal static void NoteHit(IVegetationClearSource source, float wx, float wz)
    {
        bool first;
        lock (Gate)
        {
            Hits.TryGetValue(source.Name, out long n);
            first = n == 0;
            Hits[source.Name] = n + 1;
        }
        // Tarn's lesson: a silent success and a silent no-op look the same. The first kept point of each source says so.
        if (first) BetterWorldsDirector.Log?.LogInfo($"[VegetationClear] first cleared point: '{source.Name}' at ({wx:F1}, {wz:F1})");
    }

    internal static void Prepare(int zx, int zz)
    {
        IVegetationClearSource[] s = Volatile.Read(ref sources);
        for (int i = 0; i < s.Length; i++)
        {
            Stopwatch? sw = null;
            try
            {
                if (!s[i].MayCoverZone(zx, zz)) continue;
                sw = Stopwatch.StartNew();
                s[i].PrepareZone(zx, zz);
                if (sw.ElapsedMilliseconds > 20)
                    BetterWorldsDirector.Log?.LogWarning($"[VegetationClear] '{s[i].Name}' took {sw.ElapsedMilliseconds} ms to prepare zone ({zx}, {zz})");
            }
            catch (Exception ex)
            {
                BetterWorldsDirector.Log?.LogWarning($"[VegetationClear] '{s[i].Name}' could not prepare zone ({zx}, {zz}): {ex.Message}");
            }
        }
    }

    /// <summary>Checks, once, that the game's method carries our postfix; logs one line either way.</summary>
    internal static void SelfTest(bool force = false)
    {
        if (Interlocked.Exchange(ref selfTested, 1) != 0 && !force) return;
        try
        {
            var original = AccessTools.Method(typeof(ZoneSystem), "InsideClearArea");
            var info = original != null ? Harmony.GetPatchInfo(original) : null;
            bool ours = false;
            if (info != null)
                foreach (var p in info.Postfixes)
                    if (p.PatchMethod.DeclaringType == typeof(InsideClearAreaPatch)) ours = true;
            patchState = original == null ? "NOT found (the game's ZoneSystem.InsideClearArea is gone)" : ours ? "on the game" : "NOT applied";
            if (original == null || !ours)
                BetterWorldsDirector.Log?.LogError($"[VegetationClear] ZoneSystem.InsideClearArea: {patchState}. Roads, bake footprints, lake beds and clear masks will NOT keep trees away. " +
                                                    "Look for 'Director patch InsideClearAreaPatch could not be applied' above.");
            else
                BetterWorldsDirector.Log?.LogInfo("[VegetationClear] ZoneSystem.InsideClearArea is patched; sources: " + string.Join(", ", SourceNames));
        }
        catch (Exception ex)
        {
            patchState = "unknown (" + ex.Message + ")";
        }
    }
}

/// <summary>ZoneSystem.PlaceVegetation, prefix: lets each source that may cover the zone prepare it (main thread). Changes nothing of the game's state, needs no finalizer.</summary>
[HarmonyPatch(typeof(ZoneSystem), "PlaceVegetation")]
internal static class PlaceVegetationPrepare
{
    private static void Prefix(Vector2s zoneID)
    {
        if (VegetationClear.Sources.Length == 0) return;
        try { VegetationClear.Prepare(zoneID.x, zoneID.y); }
        catch (Exception) { /* never stop the game from placing vegetation */ }
    }
}

/// <summary>
/// ZoneSystem.InsideClearArea(List&lt;ClearArea&gt; areas, Vector3 point), postfix: a point a source covers is inside a clear area. The method is private, instance, and its first parameter's type is a
/// private nested class, so only the parameters we need are bound (by name). Only caller: <c>PlaceVegetation</c>, after the point's random rolls, the last test before a plant is placed. Main thread.
/// After the position sources come the entry checks (<see cref="VegetationEntries"/>: the vegetation map, then the twin guard, which records the point as placed when nothing keeps it out), so this
/// postfix runs last (<c>Priority.Last</c>) to see every other mod's answer first.
/// </summary>
[HarmonyPatch(typeof(ZoneSystem), "InsideClearArea")]
internal static class InsideClearAreaPatch
{
    private static readonly GroundLatch Latch = new GroundLatch("vegetation clear");
    private static readonly GroundLatch EntryLatch = new GroundLatch("vegetation entries");

    [HarmonyPriority(Priority.Last)]
    private static void Postfix(Vector3 point, ref bool __result)
    {
        if (__result) return;
        IVegetationClearSource[] s = VegetationClear.Sources;
        if (s.Length > 0)
        {
            try
            {
                int zx = (int)Math.Floor(((double)point.x + 32.0) / 64.0), zz = (int)Math.Floor(((double)point.z + 32.0) / 64.0);
                for (int i = 0; i < s.Length; i++)
                {
                    if (!s[i].MayCoverZone(zx, zz) || !s[i].Covers(point.x, point.z)) continue;
                    __result = true;
                    VegetationClear.NoteHit(s[i], point.x, point.z);
                    return;
                }
            }
            catch (Exception ex)
            {
                Latch.Report(ex);
            }
        }
        if (!VegetationEntries.PassOpen) return;
        try
        {
            if (VegetationEntries.Check(point.x, point.z)) __result = true;
        }
        catch (Exception ex)
        {
            EntryLatch.Report(ex);
        }
    }
}

/// <summary>
/// For a source that thinks in squares (Tarn's lake beds, the clear brush): it hands over the squares of a zone in <see cref="PrepareZone"/> and this class answers the point test with the game's own
/// rule (strictly inside centre +- half). Keeps the squares of a few recent zones; thread-safe.
/// </summary>
public sealed class SquareClearSource : VegetationClearSource
{
    /// <summary>Called on the main thread for a zone (centre X/Z in metres): call <paramref name="addSquare"/>(centreX, centreZ, halfSide) for each square.</summary>
    public delegate void AddAreas(float zoneCentreX, float zoneCentreZ, Action<float, float, float> addSquare);

    private readonly AddAreas add;
    private readonly Func<int, int, bool> mayCover;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, float[]> zones = new System.Collections.Concurrent.ConcurrentDictionary<long, float[]>();

    public SquareClearSource(string name, Func<int, int, bool> mayCoverZone, AddAreas addAreas)
    {
        Name = name;
        mayCover = mayCoverZone ?? ((x, z) => true);
        add = addAreas ?? throw new ArgumentNullException(nameof(addAreas));
    }

    public override string Name { get; }

    public override bool MayCoverZone(int zx, int zz) => mayCover(zx, zz);

    private static long Key(int zx, int zz) => ((long)zx << 32) ^ (uint)zz;

    public override void PrepareZone(int zx, int zz)
    {
        if (zones.Count > 64) zones.Clear();
        var list = new List<float>();
        add(zx * 64f, zz * 64f, (cx, cz, half) => { list.Add(cx); list.Add(cz); list.Add(half); });
        zones[Key(zx, zz)] = list.ToArray();
    }

    public override bool Covers(float wx, float wz)
    {
        int zx = (int)Math.Floor(((double)wx + 32.0) / 64.0), zz = (int)Math.Floor(((double)wz + 32.0) / 64.0);
        if (!zones.TryGetValue(Key(zx, zz), out float[] sq)) return false;
        for (int i = 0; i + 2 < sq.Length; i += 3)
            if (wx > sq[i] - sq[i + 2] && wx < sq[i] + sq[i + 2] && wz > sq[i + 1] - sq[i + 2] && wz < sq[i + 1] + sq[i + 2]) return true;
        return false;
    }
}
