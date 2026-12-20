// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Threading;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// The pair of patches on the static <c>WorldGenerator.GetForestFactor(Vector3 pos)</c> that give a world its forest map, Forest Scale and Forest Amount (<c>forestmap.png</c>, MAPS-DESIGN 3.3). The prefix scales
/// the position the game's own noise is read at, the postfix undoes that and applies the formula. Installed only for a world that needs it and removed when the world ends, so any other world runs the game's own
/// method. It runs on the main thread (vegetation, locations, clutter, the vanilla minimap loop) and on worker threads: it reads one immutable <see cref="ForestState"/> once per call, allocates nothing, touches
/// no Unity object, and never throws (CONTRACT section 7). Harmony binds the parameters by NAME: <c>pos</c> and <c>__result</c> are fixed.
/// </summary>
internal static class ForestFactorPatch
{
    private static ForestState? state;
    private static int failures;

    /// <summary>The state the patch applies (null: nothing). Written on the main thread, read anywhere.</summary>
    internal static ForestState? State
    {
        get => Volatile.Read(ref state);
        set => Volatile.Write(ref state, value);
    }

    private static System.Threading.Tasks.Task<ForestState?>? pending;

    /// <summary>
    /// The state while it is still being made (the map is decoded on a worker): the first call that finds no state waits for this, so a world's forest never depends on timing. Set by the module.
    /// </summary>
    internal static System.Threading.Tasks.Task<ForestState?>? Pending
    {
        get => Volatile.Read(ref pending);
        set => Volatile.Write(ref pending, value);
    }

    // The state to apply: the published one, else the pending one (waited for, then published).
    private static ForestState? Resolve()
    {
        ForestState? s = Volatile.Read(ref state);
        if (s != null) return s;
        System.Threading.Tasks.Task<ForestState?>? p = Volatile.Read(ref pending);
        if (p == null) return null;
        s = p.Result;
        if (s != null) Volatile.Write(ref state, s);
        return s;
    }

    /// <summary>How many calls failed (they keep the game's value); read by tests.</summary>
    internal static int Failures => Volatile.Read(ref failures);

    public static void Prefix(ref Vector3 pos)
    {
        try
        {
            ForestState? s = Resolve();
            if (s == null) return;
            float k = s.Scale;
            if (k != 1f) pos *= k;
        }
        catch (Exception)
        {
            Failed("prefix");
        }
    }

    // Range: 0.145071 1.850145
    public static void Postfix(Vector3 pos, ref float __result)
    {
        try
        {
            ForestState? s = Resolve();
            if (s == null) return;
            __result = s.Apply(pos.x, pos.z, __result);
        }
        catch (Exception)
        {
            Failed("postfix");
        }
    }

    private static void Failed(string where)
    {
        Interlocked.Increment(ref failures);
        MapLog.ErrorOnce("forest-" + where, $"[Maps] The forest factor {where} failed; the game's own value is kept (this is said once).");
    }
}
