// New for BetterWorlds (2026-10-19, the 0.11.0 final test's placement findings P1/P4: the game's random locations landed under a BetterLakes lake and on a BetterRoutes highway).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Something that the game's random LOCATIONS (huts, camps, crypts, trolls' caves) must not touch: a lake's water, a river's channel, a road's corridor. <see cref="LocationKeepOut"/> asks every source from ONE
/// postfix on <c>WorldGenerator.GetTerrainDelta</c>, the terrain test of the location generator: a candidate a source keeps out gets an impossible delta, so the generator simply tries another point and
/// the location count is kept (nothing is moved or destroyed afterwards).
/// <para>
/// Both members run on the main thread, inside the generator's loop, for a candidate point that has already passed the game's biome, altitude and forest tests. <see cref="MayKeepOut"/> must be cheap (a bounds test:
/// most candidates are far from everything) and <see cref="KeepsOut"/> may do real work (sample a lake's shape, walk a river's segments) but never allocates much and never throws. Neither may consume
/// <c>UnityEngine.Random</c>: the game's random sequence must come out the same with and without a keep-out source.
/// </para>
/// </summary>
public interface ILocationKeepOutSource
{
    /// <summary>One lower-case word the summary line counts under: "lakes", "rivers", "roads".</summary>
    string Name { get; }

    /// <summary>Cheap prefilter: false means the source certainly keeps nothing out of the circle of this radius around (x, z).</summary>
    bool MayKeepOut(float x, float z, float radius);

    /// <summary>
    /// True when a location whose ground footprint is the circle of <paramref name="radius"/> metres around (x, z) would touch what this source guards.
    /// <paramref name="why"/> says what, in a few words ("lake 'lake_17'"), for the proof line; it is only read when the answer is true.
    /// </summary>
    bool KeepsOut(float x, float z, float radius, out string why);
}

/// <summary>
/// The location keep-out seam. Register a source while there is something to guard and unregister it when there is not (a world with no source runs the game's own code: the postfix returns after one volatile read
/// and one cached flag). The postfix changes the game's delta in exactly one case, a candidate a source keeps out (then <see cref="Rejected"/>); in every other case, on every world, the delta is the game's, bit for bit.
/// It reads no height of its own and never touches <c>UnityEngine.Random</c>, so every roll the game makes afterwards is the roll it would have made without us.
/// <para>
/// <b>The current location.</b> A prefix on the generator's per-location coroutine records which location is being placed (the generator runs the locations strictly one after another). It buys two things:
/// a candidate the game's own delta test rejects anyway is left alone (no source is asked, and it is not counted as "moved"), and the summary can name the locations that were moved. A call whose radius is not that
/// location's (some other caller) is evaluated in full. Without it everything still works, only the counts are looser.
/// </para>
/// </summary>
public static class LocationKeepOut
{
    /// <summary>The delta a kept-out candidate gets: far over any location's m_maxTerrainDelta, so the game counts a terrain-delta error and tries another point.</summary>
    public const float Rejected = 1e6f;

    private static readonly object Gate = new object();
    private static ILocationKeepOutSource[] sources = new ILocationKeepOutSource[0];

    internal static ILocationKeepOutSource[] Sources => Volatile.Read(ref sources);

    public static int SourceCount => Volatile.Read(ref sources).Length;

    public static IReadOnlyList<string> SourceNames
    {
        get
        {
            ILocationKeepOutSource[] s = Volatile.Read(ref sources);
            var names = new List<string>(s.Length);
            foreach (ILocationKeepOutSource x in s) names.Add(x.Name);
            return names;
        }
    }

    /// <summary>Adds a source (main thread). The same object twice keeps one.</summary>
    public static void Register(ILocationKeepOutSource source)
    {
        if (source == null) return;
        lock (Gate)
        {
            var list = new List<ILocationKeepOutSource>(sources);
            if (list.Contains(source)) return;
            list.Add(source);
            Volatile.Write(ref sources, list.ToArray());
        }
        GroundStatus.NoteRegistered("location keep-out", source.Name);
    }

    public static void Unregister(ILocationKeepOutSource source)
    {
        if (source == null) return;
        lock (Gate)
        {
            var list = new List<ILocationKeepOutSource>(sources);
            if (!list.Remove(source)) return;
            Volatile.Write(ref sources, list.ToArray());
        }
    }

    // ------------------------------------------------------------------------------------------------------------ bypass (the design-mode fit check)

    [ThreadStatic] private static int bypass;

    /// <summary>
    /// <c>using (LocationKeepOut.Bypass()) { ... GetTerrainDelta ... }</c>: the game's own delta, untouched. The design-mode check "does this placed location still fit" (<c>ZoneRegenerator.LocationProblem</c>) wants the
    /// game's rule, not the generator's extra ones. Nests; per thread.
    /// </summary>
    public static IDisposable Bypass()
    {
        bypass++;
        return new BypassScope(Thread.CurrentThread.ManagedThreadId);
    }

    internal static bool Bypassed => bypass > 0;

    private sealed class BypassScope : IDisposable
    {
        private readonly int thread;
        public BypassScope(int thread) { this.thread = thread; }

        public void Dispose()
        {
            if (thread == Thread.CurrentThread.ManagedThreadId && bypass > 0) bypass--;
        }
    }

    // ------------------------------------------------------------------------------------------------------------ what kind of world

    private static object? worldFor;
    private static bool worldOk;

    /// <summary>Harness switch: null = read the world; otherwise the answer for "this world takes keep-out sources".</summary>
    internal static bool? WorldOverride;

    /// <summary>Forgets what was worked out about the world (a new world, a harness).</summary>
    internal static void ForgetWorld()
    {
        worldFor = null;
        worldOk = false;
    }

    /// <summary>
    /// Works out once per world generator whether the keep-out applies at all: a real world, not a Better Continents one (BC10 places its own), generated here (not a remote client). Main thread.
    /// </summary>
    internal static bool Takes(object world)
    {
        if (WorldOverride != null) return WorldOverride.Value;
        if (!ReferenceEquals(worldFor, world))
        {
            bool allowed = false;
            try
            {
                allowed = WorldConfigStore.InWorld && !WorldConfigStore.IsLegacyWorld && !WorldConfigStore.IsRemoteClient;
            }
            catch (Exception)
            {
                allowed = false;
            }
            worldFor = world;
            worldOk = allowed;
        }
        return worldOk;
    }

    // ------------------------------------------------------------------------------------------------------------ the current location

    internal sealed class Current
    {
        public string Name = "?";
        public float Radius, Min, Max;
    }

    private static Current? current;

    internal static Current? CurrentLocation => current;

    /// <summary>The generator started placing this location (the prefix on its per-location coroutine). Main thread.</summary>
    internal static void SetCurrent(string name, float exteriorRadius, float minDelta, float maxDelta)
        => current = new Current { Name = string.IsNullOrEmpty(name) ? "?" : name, Radius = exteriorRadius, Min = minDelta, Max = maxDelta };

    // ------------------------------------------------------------------------------------------------------------ the tally

    internal sealed class Tally
    {
        public int Moved;
        public readonly Dictionary<string, int> BySource = new Dictionary<string, int>(StringComparer.Ordinal);
        public readonly Dictionary<string, string> FirstExample = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly Dictionary<string, int> ByLocation = new Dictionary<string, int>(StringComparer.Ordinal);      // name -> candidates moved
        public bool Running;
    }

    private static Tally tally = new Tally();

    internal static Tally Counts => tally;

    /// <summary>A new location generation starts (the prefix on ClearNonPlacedLocations): the counts start from zero.</summary>
    internal static void BeginRun()
    {
        tally = new Tally { Running = true };
        current = null;
    }

    private static void NoteMoved(ILocationKeepOutSource source, string why, float x, float z)
    {
        Tally t = tally;
        t.Moved++;
        t.BySource.TryGetValue(source.Name, out int n);
        t.BySource[source.Name] = n + 1;
        if (!t.FirstExample.ContainsKey(source.Name))
            t.FirstExample[source.Name] = "(" + x.ToString("0", CultureInfo.InvariantCulture) + ", " + z.ToString("0", CultureInfo.InvariantCulture) + ") " + (why ?? "");
        Current? c = current;
        if (c != null)
        {
            t.ByLocation.TryGetValue(c.Name, out int m);
            t.ByLocation[c.Name] = m + 1;
        }
    }

    // ------------------------------------------------------------------------------------------------------------ the work

    private static readonly GroundLatch Latch = new GroundLatch("location keep-out");

    /// <summary>
    /// The postfix's body: <paramref name="delta"/> is what the game's own function computed for the candidate centred at (x, z). Returns it unchanged unless a source keeps the candidate out (then
    /// <see cref="Rejected"/>). Reads no height, never consumes <c>UnityEngine.Random</c>.
    /// </summary>
    internal static void Apply(float x, float z, float radius, ref float delta, ILocationKeepOutSource[] srcs)
    {
        Current? cur = current;
        bool known = cur != null && cur.Radius == radius;
        // the game rejects this candidate on its own: nothing to move
        if (known && (delta > cur!.Max || delta < cur.Min)) return;
        float r = radius > 0f ? radius : 0f;

        for (int i = 0; i < srcs.Length; i++)
        {
            ILocationKeepOutSource s = srcs[i];
            try
            {
                if (!s.MayKeepOut(x, z, r) || !s.KeepsOut(x, z, r, out string why)) continue;
                delta = Rejected;
                NoteMoved(s, why, x, z);
                return;
            }
            catch (Exception ex)
            {
                Latch.Report(ex);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------ the summary

    internal static string SummaryLine(Tally t)
    {
        var ci = CultureInfo.InvariantCulture;
        var sb = new StringBuilder("[BetterWorlds] Location keep-out: ");
        sb.Append(t.Moved.ToString(ci)).Append(" candidate(s) moved off ");
        string[] fixedNames = { "lakes", "rivers", "roads" };
        for (int i = 0; i < fixedNames.Length; i++)
        {
            t.BySource.TryGetValue(fixedNames[i], out int n);
            sb.Append(i == 0 ? "" : ", ").Append(fixedNames[i]).Append(' ').Append(n.ToString(ci));
        }
        foreach (KeyValuePair<string, int> kv in t.BySource.OrderBy(k => k.Key, StringComparer.Ordinal))
            if (Array.IndexOf(fixedNames, kv.Key) < 0) sb.Append(", ").Append(kv.Key).Append(' ').Append(kv.Value.ToString(ci));
        return sb.ToString();
    }

    internal static string BreakdownLine(Tally t)
    {
        var ci = CultureInfo.InvariantCulture;
        var sb = new StringBuilder("[BetterWorlds] Location keep-out by location: ");
        var rows = t.ByLocation.Where(k => k.Value > 0).OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal).ToList();
        const int Max = 12;
        for (int i = 0; i < rows.Count && i < Max; i++)
            sb.Append(i == 0 ? "" : ", ").Append(rows[i].Key).Append(" moved ").Append(rows[i].Value.ToString(ci));
        if (rows.Count > Max) sb.Append(", ").Append((rows.Count - Max).ToString(ci)).Append(" more");
        foreach (KeyValuePair<string, string> kv in t.FirstExample.OrderBy(k => k.Key, StringComparer.Ordinal))
            sb.Append("; first off ").Append(kv.Key).Append(' ').Append(kv.Value);
        return sb.ToString();
    }

    /// <summary>The generator is done (the postfix on the LocationsGenerated setter): one summary line, plus one with the names when something was moved. A run with nothing in force says nothing. Main thread.</summary>
    internal static void Finish()
    {
        Tally t = tally;
        if (!t.Running) return;
        t.Running = false;
        current = null;
        try
        {
            WorldGenerator? wg = WorldGenerator.instance;
            if (!Takes(wg ?? (object)t) || (SourceCount == 0 && t.Moved == 0)) return;             // nothing was in force: stay quiet
            BetterWorldsDirector.Log?.LogInfo(SummaryLine(t));
            if (t.Moved > 0) BetterWorldsDirector.Log?.LogInfo(BreakdownLine(t));
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BetterWorlds] Location keep-out: the summary failed: {ex.Message}");
        }
    }

    /// <summary>One sentence for the Utilities tab.</summary>
    public static string Describe()
    {
        Tally t = tally;
        string state = "postfix " + GroundStatus.PatchState(typeof(LocationTerrainDeltaPatch));
        return "Location keep-out: " + SourceCount + " source(s)" + (SourceCount > 0 ? " [" + string.Join(", ", SourceNames) + "]" : "") + "; " + state
               + (t.Running || t.Moved > 0 ? "; last run moved " + t.Moved + " candidate(s)" : "");
    }
}

/// <summary>
/// WorldGenerator.GetTerrainDelta(Vector3 center, float radius, out float delta, out Vector3 slopeDirection), postfix: the location generator's terrain test. In the 1.0.17 and 1.0.20 games its ONLY caller is the
/// location generator (<c>ZoneSystem.GenerateLocationsTimeSliced</c>, which counts a delta over the location's limit as one more error and tries another point); vegetation and slope code call
/// <c>ZoneSystem.GetTerrainDelta</c>, a different private method. BetterWorlds' own design-mode fit check calls it too, inside <see cref="LocationKeepOut.Bypass"/>.
/// The original runs first and takes its ten random samples as always; this postfix reads <c>delta</c> and never rolls. Main thread.
/// </summary>
[HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetTerrainDelta))]
internal static class LocationTerrainDeltaPatch
{
    // Priority.Last: after whoever else adjusts the delta, so the keep-out has the last word.
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(WorldGenerator __instance, Vector3 center, float radius, ref float delta)
    {
        if (LocationKeepOut.Bypassed) return;
        ILocationKeepOutSource[] srcs = LocationKeepOut.Sources;
        if (srcs.Length == 0 || !LocationKeepOut.Takes(__instance)) return;
        LocationKeepOut.Apply(center.x, center.z, radius, ref delta, srcs);
    }
}

/// <summary>ZoneSystem.GenerateLocationsTimeSliced(ZoneLocation, Stopwatch, ZPackage), prefix: which location the generator is placing now (the generator runs them strictly one after another). Never throws.</summary>
[HarmonyPatch(typeof(ZoneSystem), "GenerateLocationsTimeSliced", new[] { typeof(ZoneSystem.ZoneLocation), typeof(Stopwatch), typeof(ZPackage) })]
internal static class LocationKeepOutCurrentPatch
{
    private static void Prefix(ZoneSystem.ZoneLocation location)
    {
        try
        {
            if (location == null) return;
            string name = !string.IsNullOrEmpty(location.m_prefabName) ? location.m_prefabName : location.m_name;
            LocationKeepOut.SetCurrent(name, location.m_exteriorRadius, location.m_minTerrainDelta, location.m_maxTerrainDelta);
        }
        catch (Exception) { /* the counts are looser, nothing else */ }
    }
}

/// <summary>ZoneSystem.ClearNonPlacedLocations(), prefix: the first thing the generator does; the keep-out's counts start from zero.</summary>
[HarmonyPatch(typeof(ZoneSystem), "ClearNonPlacedLocations")]
internal static class LocationKeepOutBeginPatch
{
    private static void Prefix()
    {
        try
        {
            LocationKeepOut.ForgetWorld();
            LocationKeepOut.BeginRun();
        }
        catch (Exception) { /* never stop the generator */ }
    }
}

/// <summary>ZoneSystem.LocationsGenerated setter, postfix: true at the end of a generation (and when a saved world is read, when no run is open, so nothing is said).</summary>
[HarmonyPatch]
internal static class LocationKeepOutEndPatch
{
    private static System.Reflection.MethodBase? TargetMethod() => AccessTools.PropertySetter(typeof(ZoneSystem), nameof(ZoneSystem.LocationsGenerated));

    private static void Postfix(bool value)
    {
        if (!value) return;
        try { LocationKeepOut.Finish(); }
        catch (Exception) { /* never stop the generator */ }
    }
}
