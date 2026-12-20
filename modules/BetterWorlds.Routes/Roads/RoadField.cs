// New for BetterWorlds (ROADS-DESIGN 3.1, 5.2). The published road index, its sources for the Director's seams, and the patches on the game.
using System;
using System.Collections.Generic;
using System.Threading;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Routes.Roads;

/// <summary>
/// The road field: the index of the roads that are part of world generation, published for any thread to read. Read <see cref="Current"/> once into a local per call (CONTRACT section 7).
/// Empty at the main menu, in a Better Continents (legacy) world and in a world with no <c>roads.json</c>.
/// </summary>
public static class RoadField
{
    private static RoadIndex current = RoadIndex.Empty;
    private static Func<float, float, bool>? wetProbe;

    /// <summary>The index (a volatile read; never null).</summary>
    public static RoadIndex Current => Volatile.Read(ref current);

    /// <summary>Raised on the main thread after a new index is current.</summary>
    public static event Action<RoadIndex>? Changed;

    /// <summary>Publishes an index (main thread), connects or disconnects the sources for the Director's seams, and raises <see cref="Changed"/>.</summary>
    public static void Publish(RoadIndex index, string reason)
    {
        if (index == null) index = RoadIndex.Empty;
        RoadIndex old = Interlocked.Exchange(ref current, index);
        RoadSources.Sync(index);
        RoadState.Log?.LogInfo($"[BetterRoutes] Road field ({reason}): {index.Describe()}.");
        if (!ReferenceEquals(old, index))
        {
            Action<RoadIndex>? handlers = Changed;
            if (handlers != null)
                foreach (Delegate d in handlers.GetInvocationList())
                {
                    try { ((Action<RoadIndex>)d)(index); }
                    catch (Exception ex) { RoadState.Log?.LogWarning($"[BetterRoutes] a road-field listener failed: {ex.Message}"); }
                }
        }
    }

    /// <summary>True while this thread holds a <see cref="Suspend"/> scope: every height patch that edits the ground on purpose answers with the natural ground.</summary>
    public static bool Suspended => NaturalGround.Suspended;

    /// <summary><c>using (RoadField.Suspend()) { ... GetHeight ... }</c>: the natural ground, without any road's carve. Nests; per thread.</summary>
    public static NaturalGround.Scope Suspend() => NaturalGround.Suspend();

    /// <summary>
    /// Optional: the water module's wet test (a lake at any height, a river or stream channel) for <c>DryOnly</c> roads, in addition to the sea-level rule. (x, z) in world metres; must be thread-safe and
    /// cheap; return true when the ground there is under water. Set by the module that owns the water, null when there is none.
    /// </summary>
    public static Func<float, float, bool>? WetProbe
    {
        get => Volatile.Read(ref wetProbe);
        set => Volatile.Write(ref wetProbe, value);
    }

    private static IWaterProvider? water;
    private static bool waterProbeIsOurs;

    /// <summary>The water module (<see cref="IWaterProvider"/>), when one is installed and has been found.</summary>
    public static IWaterProvider? Water => Volatile.Read(ref water);

    /// <summary>
    /// Finds the module that answers <see cref="IWaterProvider"/> (BetterLakes) and, unless somebody set <see cref="WetProbe"/> already, uses its <c>TryGetWater</c> as the wet test of dry-only roads: a lake at any
    /// height, a river or stream channel. Its answers come from immutable snapshots and are safe on the terrain builder thread.
    /// </summary>
    internal static void AttachWater()
    {
        try
        {
            IWaterProvider? found = null;
            foreach (IBetterWorldsModule m in ModuleRegistry.AllModules)
                if (m is IWaterProvider wp) { found = wp; break; }
            Volatile.Write(ref water, found);
            if (found != null && WetProbe == null)
            {
                IWaterProvider provider = found;
                WetProbe = (x, z) =>
                {
                    try { return provider.TryGetWater(x, z, out WaterHit hit) && hit.Kind != WaterKind.None; }
                    catch (Exception) { return false; }
                };
                waterProbeIsOurs = true;
                RoadState.Log?.LogInfo("[BetterRoutes] Dry-only roads also keep off the water of " + provider.Name + " (lakes at any height, rivers, streams).");
            }
        }
        catch (Exception ex)
        {
            RoadState.Log?.LogWarning($"[BetterRoutes] Could not look for the water module: {ex.Message}");
        }
    }

    internal static void DetachWater()
    {
        Volatile.Write(ref water, null);
        if (waterProbeIsOurs) { WetProbe = null; waterProbeIsOurs = false; }
    }
}

/// <summary>The road index as the Director's two seams see it: paint cells and vegetation clearing. One instance of each, reading <see cref="RoadField.Current"/>.</summary>
internal static class RoadSources
{
    public static readonly RoadPaintSource Paint = new RoadPaintSource();
    public static readonly RoadClearSource Clear = new RoadClearSource();
    public static readonly RoadKeepOutSource KeepOut = new RoadKeepOutSource();
    private static bool paintOn, clearOn, keepOutOn;

    /// <summary>Registers a source while the index has something for it, unregisters it when not (a world with no roads runs the game's own code).</summary>
    public static void Sync(RoadIndex index)
    {
        bool wantPaint = index.HasPaint, wantClear = index.HasClear;
        if (wantPaint && !paintOn) { GroundPaint.Register(Paint); paintOn = true; }
        else if (!wantPaint && paintOn) { GroundPaint.Unregister(Paint); paintOn = false; }
        if (wantClear && !clearOn) { VegetationClear.Register(Clear); clearOn = true; }
        else if (!wantClear && clearOn) { VegetationClear.Unregister(Clear); clearOn = false; }
        bool wantKeepOut = index.HasKeepOut;
        if (wantKeepOut && !keepOutOn) { LocationKeepOut.Register(KeepOut); keepOutOn = true; }
        else if (!wantKeepOut && keepOutOn) { LocationKeepOut.Unregister(KeepOut); keepOutOn = false; }
    }

    public static void Remove()
    {
        if (paintOn) { GroundPaint.Unregister(Paint); paintOn = false; }
        if (clearOn) { VegetationClear.Unregister(Clear); clearOn = false; }
        if (keepOutOn) { LocationKeepOut.Unregister(KeepOut); keepOutOn = false; }
    }
}

/// <summary>Ground paint for the road field (order 200: above a lake bed, below the bake layer's cells). Runs on the terrain builder thread.</summary>
internal sealed class RoadPaintSource : IGroundPaintSource
{
    public string Name => "roads";
    public int Order => GroundPaint.OrderRoads;

    public bool MayCoverZone(int zx, int zz) => RoadField.Current.ZoneHasRoad(zx, zz);

    // two entries per thread: a vertex scan asks the same zone thousands of times and a tile alternates between two zones along every row
    private sealed class Memo { public RoadIndex? Index; public readonly ZoneMemo2<int[]> Zones = new ZoneMemo2<int[]>(); }
    [ThreadStatic] private static Memo? memo;

    public byte CodeAt(int cellX, int cellZ, float naturalY)
    {
        RoadIndex index = RoadField.Current;
        int zx = (cellX + 32) >> 6, zz = (cellZ + 32) >> 6;
        Memo m = memo ??= new Memo();
        if (!ReferenceEquals(m.Index, index)) { m.Index = index; m.Zones.Clear(); }
        int rev = GroundPaint.Revision;
        if (!m.Zones.TryGet(zx, zz, rev, out int[]? bucket))
        {
            bucket = index.PaintBucket(zx, zz);
            m.Zones.Put(zx, zz, rev, bucket);
        }
        return bucket == null ? (byte)0 : index.PaintCodeIn(bucket, cellX, cellZ, naturalY);
    }
}

/// <summary>Vegetation clearing for the road field: exact distance to the road's line, half the width plus the clear margin. Called on the main thread by <c>InsideClearArea</c>.</summary>
internal sealed class RoadClearSource : VegetationClearSource
{
    public override string Name => "roads";

    public override bool MayCoverZone(int zx, int zz) => RoadField.Current.ZoneHasRoad(zx, zz);

    public override bool Covers(float wx, float wz) => RoadField.Current.Clears(wx, wz);
}

/// <summary>
/// Keeps the game's random locations off the roads: a location whose footprint would touch a road's corridor (half its width, plus its clear margin when it clears, plus the location's radius, from the
/// road's centre line) is moved by the location generator to another spot. The line is the one the road's paint and clear use. Main thread, from <c>WorldGenerator.GetTerrainDelta</c>.
/// </summary>
internal sealed class RoadKeepOutSource : ILocationKeepOutSource
{
    public string Name => "roads";

    public bool MayKeepOut(float x, float z, float radius) => RoadField.Current.MayBeNearRoad(x, z, radius);

    public bool KeepsOut(float x, float z, float radius, out string why)
    {
        if (RoadField.Current.NearRoad(x, z, radius, out string? id))
        {
            why = "road '" + id + "'";
            return true;
        }
        why = "";
        return false;
    }
}

/// <summary>Logs the first failure inside one worldgen patch and never again.</summary>
internal sealed class RoadLatch
{
    private readonly string what;
    private int reported;

    public RoadLatch(string what) { this.what = what; }

    public void Report(Exception ex)
    {
        if (Interlocked.Exchange(ref reported, 1) != 0) return;
        RoadState.Log?.LogError($"[BetterRoutes] {what} threw and was bypassed (the terrain keeps what it had for that call; logged once): {ex}");
    }
}

/// <summary>
/// WorldGenerator.GetBiomeHeight, road carve (a void postfix at priority 300, after ground paint at 350 and before the polar removal at 200; CONTRACT A5.4). Only roads with <c>Carve</c>.
/// Runs on the terrain builder thread, the minimap workers and the main thread: one volatile read, a few early outs, no allocation, no Unity objects, and an exception costs the call (logged once).
/// <para>
/// It carves NEAR terrain builds and plain <c>GetHeight</c> calls, not the distant ring and not a pre-generation sample, and never while the thread holds a <see cref="NaturalGround"/> scope.
/// </para>
/// </summary>
[HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeHeight))]
internal static class RoadCarvePatch
{
    private static readonly RoadLatch Latch = new RoadLatch("road carve");

    [HarmonyPriority(300)]
    private static void Postfix(float wx, float wy, bool preGeneration, ref float __result)
    {
        RoadIndex index = RoadField.Current;
        if (!index.HasCarve || preGeneration) return;
        try
        {
            if (NaturalGround.Suspended) return;
            if (BuilderContext.InBuild && !BuilderContext.Near) return;
            if (!index.Carve(wx, wy, out float roadY, out float weight)) return;
            float natural = __result;
            if (float.IsNaN(natural) || float.IsInfinity(natural)) return;
            __result = natural + (roadY - natural) * weight;
        }
        catch (Exception ex)
        {
            Latch.Report(ex);
        }
    }
}

/// <summary>
/// AltBiomeWorldData.GenerateBiomePoints(World): roads must not change which alt biome or label a place gets, so the game's grid is built from the natural ground. The vanilla method runs on the main
/// thread: this scope covers it. (Terrain's parallel builder runs on its own threads and holds a scope there; see REQUESTS.)
/// </summary>
[HarmonyPatch(typeof(AltBiomeWorldData), nameof(AltBiomeWorldData.GenerateBiomePoints))]
internal static class RoadAltBiomeGuard
{
    [HarmonyPriority(Priority.First)]
    private static void Prefix(out NaturalGround.Scope __state) => __state = NaturalGround.Suspend();

    private static Exception? Finalizer(Exception? __exception, NaturalGround.Scope __state)
    {
        __state.Dispose();
        return __exception;
    }
}
