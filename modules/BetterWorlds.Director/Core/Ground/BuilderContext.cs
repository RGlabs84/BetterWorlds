// New for BetterWorlds (ROADS-DESIGN 3.3.1 point 4). The builder-thread context every ground consumer shares, so HeightmapBuilder.Build is patched once for them.
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using HarmonyLib;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Which kind of terrain the current thread is building, for the postfixes on <c>WorldGenerator.GetBiomeHeight</c> that only belong into some of it.
/// <para>
/// The game builds a terrain tile in <c>HeightmapBuilder.Build</c> on one builder thread (<c>m_builder</c>). A tile is NEAR when it is a gameplay tile: scale 1, not the distant ring (scale 32)
/// and not the main menu's. Ground paint and a road's carve are for near tiles only; a plain <c>GetHeight</c> call from anywhere else has no build context at all
/// (<see cref="InBuild"/> is false), which is how the carve knows to answer a gameplay height query while the paint knows to stay out of it.
/// </para>
/// </summary>
public static class BuilderContext
{
    private const int InBuildBit = 1, NearBit = 2;

    // [ThreadStatic] int: one read for both questions.
    [ThreadStatic] private static int state;

    /// <summary>This thread is inside <c>HeightmapBuilder.Build</c>.</summary>
    public static bool InBuild => state != 0;

    /// <summary>This thread is building a near tile (scale 1, not the distant ring, not the menu world).</summary>
    public static bool Near => (state & NearBit) != 0;

    /// <summary>Sets the context for a build; returns what to restore (builds can nest: the Director re-runs a stale build from its own postfix).</summary>
    internal static int Enter(HeightmapBuilder.HMBuildData? data)
    {
        int old = state;
        int s = InBuildBit;
        try
        {
            if (data != null && data.m_scale == 1f && !data.m_distantLod && !data.m_menu)
            {
                World? world = data.m_worldGen?.m_world;
                if (world != null && !world.m_menu) s |= NearBit;
            }
        }
        catch (Exception)
        {
            s = InBuildBit;   // unknown: not near, so nothing is painted or carved into a tile this code could not read
        }
        state = s;
        return old;
    }

    internal static void Leave(int old) => state = old;

    /// <summary>For harnesses: run code as if inside a near / far build on this thread.</summary>
    internal static IDisposable Pretend(bool near) => new PretendScope(near);

    private sealed class PretendScope : IDisposable
    {
        private readonly int old;
        public PretendScope(bool near) { old = state; state = near ? (InBuildBit | NearBit) : InBuildBit; }
        public void Dispose() => state = old;
    }
}

/// <summary>HeightmapBuilder.Build, prefix and finalizer: sets and restores <see cref="BuilderContext"/> on the builder thread. Never throws (an exception there ends the builder).</summary>
[HarmonyPatch(typeof(HeightmapBuilder), "Build")]
internal static class BuilderContextPatch
{
    private static void Prefix(HeightmapBuilder.HMBuildData data, out int __state)
    {
        __state = 0;
        try { __state = BuilderContext.Enter(data); }
        catch (Exception) { __state = 0; }
    }

    private static Exception? Finalizer(Exception? __exception, int __state)
    {
        try { BuilderContext.Leave(__state); }
        catch (Exception) { /* nothing to do */ }
        return __exception;
    }
}

/// <summary>
/// "Give me the natural ground." While a thread holds a <see cref="NaturalGround.Suspend"/> scope, every height postfix that edits the ground on purpose (a road's carve, a river's carve, High Terrain)
/// answers with what it was given. The alt-biome grid is built from the natural ground (roads and rivers must not change which region a place gets), and a road's own profile is resolved from it.
/// Per thread: a worker that builds part of a grid opens its own scope.
/// </summary>
public static class NaturalGround
{
    [ThreadStatic] private static int depth;

    /// <summary>True while this thread holds a scope.</summary>
    public static bool Suspended => depth > 0;

    /// <summary><c>using (NaturalGround.Suspend()) { ... GetHeight / GetBiomeHeight ... }</c>. Nests. The scope belongs to the thread that made it.</summary>
    public static Scope Suspend()
    {
        depth++;
        return new Scope(Thread.CurrentThread.ManagedThreadId);
    }

    public readonly struct Scope : IDisposable
    {
        private readonly int thread;
        internal Scope(int thread) { this.thread = thread; }

        public void Dispose()
        {
            if (thread == Thread.CurrentThread.ManagedThreadId && depth > 0) depth--;
        }
    }
}

/// <summary>Logs the first failure inside ONE worldgen patch and never again (these run millions of times, on worker threads).</summary>
internal sealed class GroundLatch
{
    private readonly string what;
    private int reported;

    public GroundLatch(string what) { this.what = what; }

    public bool Failed => Volatile.Read(ref reported) != 0;

    public void Report(Exception ex)
    {
        if (Interlocked.Exchange(ref reported, 1) != 0) return;
        GroundStatus.NoteFailure(what + ": " + ex.GetType().Name + ": " + ex.Message);
        BetterWorldsDirector.Log?.LogError($"[Ground] {what} threw and was bypassed (the terrain keeps what it had for that call; logged once): {ex}");
    }
}

/// <summary>What the ground seams did, for the Utilities tab and <c>bw_roads status</c>.</summary>
public static class GroundStatus
{
    private static readonly List<string> Failures = new List<string>();
    private static readonly object Gate = new object();
    private static readonly List<string> Lines = new List<string>();

    internal static void NoteFailure(string text)
    {
        lock (Gate)
            if (Failures.Count < 16) Failures.Add(text);
    }

    internal static void NoteRegistered(string seam, string name)
    {
        lock (Gate)
        {
            string line = seam + " source: " + name;
            if (!Lines.Contains(line)) Lines.Add(line);
            if (Lines.Count > 64) Lines.RemoveAt(0);
        }
    }

    /// <summary>One line per seam: how many sources, whether its patch is on the game, and the first failure if there was one.</summary>
    public static IReadOnlyList<string> Describe()
    {
        var list = new List<string>();
        list.Add("Ground paint: " + GroundPaint.SourceCount + " source(s)" + (GroundPaint.SourceCount > 0 ? " [" + string.Join(", ", GroundPaint.SourceNames) + "]" : "") + "; patch " + PatchState(typeof(GroundPaintPatch)));
        list.Add("Vegetation clear: " + VegetationClear.SourceCount + " source(s)" + (VegetationClear.SourceCount > 0 ? " [" + string.Join(", ", VegetationClear.SourceNames) + "]" : "") + "; " + VegetationClear.PatchSummary());
        list.Add(VegetationEntries.Describe());
        list.Add(LocationKeepOut.Describe());
        string? mask = LocationExclusion.Describe();
        if (mask != null) list.Add(mask);
        lock (Gate)
            foreach (string f in Failures) list.Add("FAILED: " + f);
        return list;
    }

    internal static string PatchState(Type patchClass)
    {
        try
        {
            foreach (var m in Harmony.GetAllPatchedMethods())
            {
                var info = Harmony.GetPatchInfo(m);
                if (info == null) continue;
                foreach (var p in info.Postfixes) if (p.PatchMethod.DeclaringType == patchClass) return "on the game";
                foreach (var p in info.Prefixes) if (p.PatchMethod.DeclaringType == patchClass) return "on the game";
            }
            return "NOT applied (see the log for 'Director patch " + patchClass.Name + "')";
        }
        catch (Exception ex)
        {
            return "unknown (" + ex.Message + ")";
        }
    }
}
