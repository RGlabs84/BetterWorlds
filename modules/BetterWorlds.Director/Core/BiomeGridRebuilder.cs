// Portions derived from Better Continents (AltBiomeControl.cs, GeneratePoints: the grid sampled a band of rows at a time on every core, LGPL-2.1, by Wubarrk).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using BetterWorlds.Director.Core.AltBiomes;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Rebuilds the world's biome grid (<see cref="AltBiomeWorldData"/>: biome points, the flood-filled sectors, the alt-biome placement; 2048 x 2048
/// points of 12 m on a vanilla-sized world, and the world's own <see cref="BiomeGridSpec"/> on a world laid out to its size, up to 8192 x 8192) while the game runs, exactly the way vanilla builds it at world load
/// (<c>AltBiomeWorldData.VerifyBiomeData</c> = <c>RemoveCache</c> + <c>GenerateBiomePoints</c> + <c>GenerateSectors</c>), and clears the biome caches.
/// Needed after any live worldgen change: HeightmapBuilder reads the grid (<c>WorldGenerator.GetBiomeSector</c>) for the corner biomes of every
/// terrain tile, vegetation, spawns and environments, and vanilla only builds it once.
///
/// How it is made safe:
///  * A NEW <see cref="AltBiomeWorldData"/> is built completely off to the side and only then published with ONE reference write to
///    <c>World.m_biomeData</c>. The HeightmapBuilder thread (which reads that field on every vertex) therefore sees either the old, fully
///    ready grid or the new, fully ready grid, never a half-built one (vanilla's own <c>GenerateBiomePoints</c> assigns the field BEFORE the
///    sectors exist, which would hand the worker <c>BiomeSector.EmptyMeadows</c> for a moment; that is why it is not called here).
///  * The biome points (4.2 million on a vanilla grid, up to 67 million on the biggest: the expensive part, one <c>GetBiome</c> + <c>GetBiomeHeight</c> each) are computed on a few worker threads
///    that only call the same pure worldgen functions the HeightmapBuilder thread already calls (contract section 7).
///  * <c>GenerateSectors()</c> (flood fill + alt-biome placement) runs on the main thread, because alt-biome placement uses
///    <c>UnityEngine.Random</c>; the Random state is saved and restored around it so nothing else in the game sees a different sequence.
///  * <c>AltBiome.Sectors</c> (shared by all grids, and never cleared by vanilla because vanilla builds one grid per scene) is emptied before the
///    new alt-biome placement and put back if the rebuild fails, so a failed rebuild leaves the old grid and its alt biomes untouched.
///
/// Deterministic: the result is a pure function of the world seed and the published worldgen snapshots (same loops, same order, same seeds as
/// vanilla), so a server and any client that hold the same files build the same grid. A partial rebuild (<paramref name="area"/>) copies the points
/// outside the area from the current grid and is exact only if no input outside that area changed; callers that cannot guarantee that pass no area.
///
/// The sector build is skipped when it cannot give a different answer: after the points are recomputed they are compared with the live grid, and when no
/// biome changed, no point crossed the sea-level line (<c>&gt;= 30</c>, the only way <c>PointHeights</c> reaches <c>AllPointsAboveSeaLevel</c>) and no
/// point on a sector edge changed its height (the only way <c>PointHeights</c> reaches <c>BiomeSector.HeightAvg</c>, which gates the alt-biome
/// placement), then <c>GenerateSectors</c> would build exactly the grid that is already live. The live grid is kept, its stored heights are refreshed in
/// place (nothing reads them but the sector build), and the main thread is not stalled. (Decompile 1.0.17: <c>PointHeights</c> is read in
/// <c>tryFill</c>, <c>GenerateSectors</c>, <c>Save</c>/<c>GetPoint</c> only.)
///
/// Server, host, single player and clients all use the same entry points. Menu worlds, Better Continents (BC10) worlds, and worlds whose vanilla grid is
/// not finished yet, are skipped (the vanilla build at load will use the current files anyway).
/// </summary>
public static class BiomeGridRebuilder
{
    private sealed class Job
    {
        public int Id;
        public string Reason = "";
        public World World = null!;
        public WorldGenerator Generator = null!;
        public AltBiomeWorldData Data = null!;        // a whole-grid job computes straight into this (the points only: the sector array is made when it is needed)
        public Heightmap.BiomeIndex[]? AreaBiomes;    // a partial job computes into these, row by row over the recomputed cells (5 bytes a point, not a second grid)
        public float[]? AreaHeights;
        public int AreaWidth;
        public BiomeGridSpec Spec;                    // the grid geometry of this world (what the patched game's GenerateBiomePoints uses)
        public WorldRect? Area;                       // null = the whole grid
        public int Col0, Col1, Row0, Row1;            // inclusive cell range that is recomputed
        public int NextBand;                          // bands of rows are claimed with Interlocked.Increment
        public int ActiveWorkers;
        public volatile bool Cancelled;
        public volatile Exception? Error;
        public long CellsDone;
        public long CellsTotal;
        public readonly List<Action<bool>> Callbacks = new();
        public readonly Stopwatch Timer = Stopwatch.StartNew();
        public Thread[] Threads = Array.Empty<Thread>();
        public bool Partial;
        public AltBiomeWorldData Old = null!;         // the live grid when the job started: the baseline of a partial copy and of the "did anything change" comparison
        public volatile bool Structural;              // a recomputed point differs from Old in something the sector build reads
        public bool AltOnly;                          // an alt-biome-only edit: no point is recomputed, only the sector build / Reassign the engine's staleness asks for
        public bool Announced;                        // the "rebuilding biomes" notice was shown, so the stall may start on a later frame
        public int AnnounceFrame;
    }

    private static Job? job;
    private static int nextId;
    private static GameObject? pumpObject;

    // The area of a rebuild that FAILED (a worker threw, the sector build threw, the live grid was replaced under it). A later partial request would copy the
    // stale points of that area from the live grid, so the next job merges this area in (and clears it: from then on the job carries it).
    private static WorldRect? lostArea;
    private static bool lostWhole;

    /// <summary>A short line for the studio while the main thread is about to stall for the sector build (empty otherwise).</summary>
    public static string Notice { get; private set; } = "";

    /// <summary>A rebuild is running (its points are being computed).</summary>
    public static bool IsBusy => job != null;

    /// <summary>Progress of the running rebuild, 0..1 (1 when idle).</summary>
    public static float Progress
    {
        get
        {
            Job? j = job;
            return j == null || j.CellsTotal <= 0 ? 1f : Mathf.Clamp01((float)((double)Interlocked.Read(ref j.CellsDone) / j.CellsTotal));
        }
    }

    /// <summary>One line about the last finished rebuild (or why one was skipped), for the studio.</summary>
    public static string LastSummary { get; private set; } = "";

    /// <summary>Raised on the main thread after a rebuild was published (argument: summary).</summary>
    public static event Action<string>? Completed;

    // ------------------------------------------------------------------ public API

    /// <summary>
    /// Rebuilds the whole grid NOW and returns when it is published. Blocks the main thread for the duration (worker threads compute the points;
    /// expect several seconds on a large world). The frame-budgeted pipeline should use <see cref="RebuildAsync(string, Rect?, Action{bool}?)"/>.
    /// </summary>
    public static void Rebuild(string reason) => RebuildBlocking(reason, null);

    /// <summary>As <see cref="Rebuild(string)"/>, recomputing only the points inside <paramref name="areaXZ"/> (world X/Z rectangle; null = everything).</summary>
    public static void Rebuild(string reason, Rect? areaXZ) => RebuildBlocking(reason, ToWorldRect(areaXZ));

    /// <summary>
    /// Starts a rebuild and returns at once. The points are computed on worker threads; a pump on the main thread publishes the grid in one frame.
    /// A request that arrives while one is still computing replaces it (the area becomes the union, the callbacks are all kept).
    /// <paramref name="done"/> runs on the main thread: true when the new grid is live, false when the rebuild was skipped, cancelled or failed.
    /// </summary>
    public static void RebuildAsync(string reason, Rect? areaXZ, Action<bool>? done = null)
        => StartJob(reason, ToWorldRect(areaXZ), done);

    /// <summary>Same as above with a <see cref="WorldRect"/> (no Unity types).</summary>
    public static void RebuildAsync(string reason, WorldRect? area, Action<bool>? done = null)
        => StartJob(reason, area, done);

    /// <summary>
    /// An edit that changed only alt-biome input (altbiomemap.png / .txt, altbiomes.json): the grid's POINTS cannot change, so none is recomputed. The engine's staleness decides
    /// (<see cref="AltBiomeEngine.Staleness"/>): the alt layer changed -> the regions are built again on the main thread (the live points are shared, not copied); only the options
    /// changed -> <see cref="AltBiomeEngine.Reassign"/> in place (milliseconds, no stall); nothing -> the grid is kept. Then the loaded tiles' corner caches are refreshed. A job that
    /// is already running takes the request (it asks the engine at its end anyway). <paramref name="done"/> runs on the main thread.
    /// </summary>
    public static void RebuildAltAsync(string reason, Action<bool>? done = null)
    {
        if (!CanRun(out World world, out WorldGenerator wg, out string why))
        {
            LastSummary = $"Biome grid not rebuilt ({reason}): {why}.";
            BetterWorldsDirector.Log?.LogInfo("[BiomeGrid] " + LastSummary);
            try { done?.Invoke(false); } catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[BiomeGrid] callback failed: {ex.Message}"); }
            return;
        }
        Job? running = job;
        if (running != null)
        {
            if (done != null) running.Callbacks.Add(done);      // it ends with a staleness check of its own
            return;
        }
        var j = new Job
        {
            Id = Interlocked.Increment(ref nextId),
            Reason = reason,
            World = world,
            Generator = wg,
            Spec = CurrentSpec(),
            Old = world.m_biomeData,
            AltOnly = true
        };
        if (done != null) j.Callbacks.Add(done);
        j.ActiveWorkers = 0;
        job = j;
        EnsurePump();
        BetterWorldsDirector.Log?.LogInfo($"[BiomeGrid] Alt-biome rebuild ({reason}): no point is recomputed; the engine decides what the grid needs.");
    }

    /// <summary>Forgets a running rebuild without publishing anything (world unload).</summary>
    public static void Cancel()
    {
        lostArea = null; lostWhole = false; Notice = "";        // the world is going away: nothing of it is worth rebuilding
        Job? j = job;
        if (j == null) return;
        j.Cancelled = true;
        job = null;
        FinishCallbacks(j, false);
    }

    private static WorldRect? ToWorldRect(Rect? r)
        => r.HasValue ? new WorldRect(r.Value.xMin, r.Value.yMin, r.Value.xMax, r.Value.yMax) : (WorldRect?)null;

    // ------------------------------------------------------------------ job control

    /// <summary>
    /// The alt-biome grid geometry of the world being played, as the PATCHED game's <c>GenerateBiomePoints</c> / <c>MapSpaceToWorldSpace</c> use it: the layout's
    /// grid while the layout group is applied, vanilla's 2048 points of 12 m within 10 500 m otherwise (<c>LayoutGrid.Current</c> is both).
    /// </summary>
    internal static BiomeGridSpec CurrentSpec()
    {
        LayoutGridSpec g = LayoutGrid.Current;
        return new BiomeGridSpec(g.Size, g.Pixel, g.Half, g.HalfPixel, g.EdgeRadius);
    }

    private static bool CanRun(out World world, out WorldGenerator generator, out string why)
    {
        world = null!;
        generator = null!;
        why = "";
        WorldGenerator? wg = WorldGenerator.instance;
        if (wg == null || wg.m_world == null) { why = "no world generator"; return false; }
        if (wg.m_world.m_menu) { why = "menu world"; return false; }
        // A Better Continents v11/v12 world runs on the BC10 plugin, which owns the biome grid (alt biomes, wide sectors): hands off.
        // (Belt and braces: BetterWorlds' own worldgen is identity there, so there is nothing to rebuild anyway.)
        try
        {
            if (LegacyContinents.Classify(wg.m_world).Kind != LegacyKind.None) { why = "Better Continents world (BC10 owns the biome grid)"; return false; }
        }
        catch { /* classification failure must never block a rebuild of an ordinary world */ }
        AltBiomeWorldData? current = wg.m_world.m_biomeData;
        if (current == null || !current.IsReady) { why = "the vanilla biome grid is not built yet (it will use the current files)"; return false; }
        // The grid the game built must be the one the layout describes: another mod that resizes it (Expand World Size) owns its geometry, and a grid of another
        // size would be filled with points from the wrong places.
        BiomeGridSpec spec = CurrentSpec();
        if (current.Size != spec.Size)
        {
            why = $"the live biome grid has {current.Size} points a side but this world's layout makes {spec.Size} (another mod changed the grid; it owns the grid)";
            return false;
        }
        world = wg.m_world;
        generator = wg;
        return true;
    }

    private static void StartJob(string reason, WorldRect? area, Action<bool>? done)
    {
        if (!CanRun(out World world, out WorldGenerator wg, out string why))
        {
            LastSummary = $"Biome grid not rebuilt ({reason}): {why}.";
            BetterWorldsDirector.Log?.LogInfo("[BiomeGrid] " + LastSummary);
            try { done?.Invoke(false); } catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[BiomeGrid] callback failed: {ex.Message}"); }
            return;
        }

        Job? old = job;
        List<Action<bool>>? inherited = null;
        bool wholeGrid = !area.HasValue;
        WorldRect? merged = area;
        if (old != null)
        {
            old.Cancelled = true;                       // its workers stop after the row they are on
            inherited = old.Callbacks;
            if (old.AltOnly) { /* an alt-only job has no points of its own to merge: the new job asks the engine's staleness at its end as well */ }
            else if (old.Area.HasValue && merged.HasValue) merged = WorldRect.Union(old.Area.Value, merged.Value);
            else merged = null;                         // either one wanted the whole grid
            wholeGrid = !merged.HasValue;
            job = null;
        }
        // An earlier rebuild that failed left its area stale: this job takes it over.
        if (lostWhole) merged = null;
        else if (lostArea.HasValue && merged.HasValue) merged = WorldRect.Union(lostArea.Value, merged.Value);
        else if (lostArea.HasValue) { /* the request is for the whole grid already */ }
        if (lostWhole || lostArea.HasValue)
        {
            BetterWorldsDirector.Log?.LogInfo("[BiomeGrid] Including the area of an earlier failed rebuild in this one.");
            lostArea = null; lostWhole = false;
        }
        wholeGrid = !merged.HasValue;

        BiomeGridSpec spec = CurrentSpec();
        var j = new Job
        {
            Id = Interlocked.Increment(ref nextId),
            Reason = reason,
            World = world,
            Generator = wg,
            Spec = spec,
            Area = merged,
            Old = world.m_biomeData
        };
        if (inherited != null) j.Callbacks.AddRange(inherited);
        if (done != null) j.Callbacks.Add(done);

        int n = spec.Size;
        j.Col0 = 0; j.Col1 = n - 1; j.Row0 = 0; j.Row1 = n - 1;
        if (merged.HasValue)
        {
            // 2 cells of margin: a point's biome and height depend on that point only, so the margin just covers the rounding of the area.
            if (!BiomeGridMath.CellRange(spec, merged.Value, 2, out j.Col0, out j.Col1, out j.Row0, out j.Row1))
            {
                // the area lies outside the grid: nothing can have changed there
                LastSummary = $"Biome grid unchanged ({reason}): the changed area {merged.Value} is outside the world.";
                FinishCallbacks(j, true);
                return;
            }
            j.Partial = !(j.Col0 == 0 && j.Col1 == n - 1 && j.Row0 == 0 && j.Row1 == n - 1);
        }

        try
        {
            if (j.Partial)
            {
                // Only the area is computed, into buffers of its own size: a brush stroke on a 100 km world must not allocate (and zero, and copy) a second grid of
                // a gigabyte. The rest of the grid is the live grid's, copied at the end and only if the sector build is needed.
                j.AreaWidth = j.Col1 - j.Col0 + 1;
                long cells = (long)j.AreaWidth * (j.Row1 - j.Row0 + 1);
                j.AreaBiomes = new Heightmap.BiomeIndex[cells];
                j.AreaHeights = new float[cells];
            }
            else
            {
                j.Data = NewGrid(n);
            }
        }
        catch (Exception ex)
        {
            LastSummary = $"Biome grid not rebuilt ({reason}): {ex.Message}";
            BetterWorldsDirector.Log?.LogError("[BiomeGrid] " + LastSummary);
            RememberLost(j);
            FinishCallbacks(j, false);
            return;
        }

        j.NextBand = -1;
        j.CellsTotal = (long)(j.Row1 - j.Row0 + 1) * (j.Col1 - j.Col0 + 1);
        int workers = Math.Max(1, Math.Min(8, Environment.ProcessorCount - 1));
        if (j.CellsTotal < 20000) workers = 1;
        j.ActiveWorkers = workers;
        j.Threads = new Thread[workers];
        job = j;
        for (int w = 0; w < workers; w++)
        {
            var t = new Thread(() => Worker(j)) { IsBackground = true, Name = "BetterWorlds.BiomeGrid", Priority = System.Threading.ThreadPriority.BelowNormal };
            j.Threads[w] = t;
            t.Start();
        }
        EnsurePump();
        BetterWorldsDirector.Log?.LogInfo(
            $"[BiomeGrid] Rebuilding the biome grid ({reason}): {(j.Partial ? "cells " + j.Col0 + ".." + j.Col1 + " x " + j.Row0 + ".." + j.Row1 + " of the " + spec : "the whole grid, " + spec)}, {workers} worker thread(s).");
    }

    /// <summary>
    /// A grid of <paramref name="n"/> x <paramref name="n"/> points WITHOUT its sector array (<c>AltBiomeWorldData</c>'s constructor allocates all three arrays; the sector one is
    /// 8 bytes a point, nearly two thirds of the grid, and only <c>GenerateSectors</c> fills it). <see cref="EnsureSectorArray"/> adds it when the sector build runs.
    /// </summary>
    private static AltBiomeWorldData NewGrid(int n)
    {
        var data = new AltBiomeWorldData(0);               // the biome table of the type, no points
        data.Size = n;
        data.PointHeights = new float[n, n];
        data.PointBiomes = new Heightmap.BiomeIndex[n, n];
        return data;
    }

    private static void EnsureSectorArray(AltBiomeWorldData data)
    {
        int n = data.Size;
        if (data.PointSectors == null || data.PointSectors.GetLength(0) != n || data.PointSectors.GetLength(1) != n)
            data.PointSectors = new BiomeSector[n, n];
    }

    private static void RebuildBlocking(string reason, WorldRect? area)
    {
        Job? previous = job;
        StartJob(reason, area, null);
        Job? j = job;
        if (j == null || ReferenceEquals(j, previous)) return;       // skipped, or nothing to do
        foreach (Thread t in j.Threads) t.Join();
        // The pump may already have finished it (it runs between frames, never inside this call), so check it is still ours.
        if (ReferenceEquals(job, j)) Finish(j);
    }

    // ------------------------------------------------------------------ worker threads

    /// <summary>
    /// Rows a worker takes at a time. The grid's arrays are indexed [column, row] with the row the fast index, so the 16 rows of one column sit side by side in memory (a
    /// cache line of floats): a band walks the columns and fills 16 neighbouring rows of each, instead of touching a new cache line for every point.
    /// </summary>
    internal const int Band = 16;

    /// <summary>The loop of <c>AltBiomeWorldData.GenerateBiomePoints</c> for one band of rows at a time. Only pure worldgen functions are called here.</summary>
    private static void Worker(Job j)
    {
        try
        {
            // the grid is built from the NATURAL ground: a road's or river's carve must not change which region or label a place gets (ROADS-DESIGN; the scope belongs to this thread)
            using var naturalGround = NaturalGround.Suspend();
            WorldGenerator wg = j.Generator;
            AltBiomeWorldData data = j.Data;                       // null for a partial job
            Heightmap.BiomeIndex[]? areaBiomes = j.AreaBiomes;
            float[]? areaHeights = j.AreaHeights;
            AltBiomeWorldData old = j.Old;
            BiomeGridSpec spec = j.Spec;
            Heightmap.BiomeIndex ocean = Heightmap.Biome.Ocean.ToBiomeIndex();
            while (!j.Cancelled)
            {
                int first = j.Row0 + Interlocked.Increment(ref j.NextBand) * Band;
                if (first > j.Row1) break;
                int end = Math.Min(j.Row1 + 1, first + Band);
                bool bandStructural = false;
                for (int col = j.Col0; col <= j.Col1; col++)
                {
                    float x = BiomeGridMath.CellToWorld(spec, col);
                    for (int i = first; i < end; i++)
                    {
                        float z = BiomeGridMath.CellToWorld(spec, i);
                        Heightmap.BiomeIndex newBiome;
                        float newHeight;
                        if (BiomeGridMath.BeyondEdge(spec, x, z))
                        {
                            newBiome = ocean;
                            newHeight = -1000f;
                        }
                        else
                        {
                            Heightmap.Biome biome = wg.GetBiome(x, z);
                            newBiome = biome.ToBiomeIndex();
                            newHeight = wg.GetBiomeHeight(biome, x, z, out Color _);
                        }
                        if (areaBiomes != null)
                        {
                            int o = (i - j.Row0) * j.AreaWidth + (col - j.Col0);
                            areaBiomes[o] = newBiome;
                            areaHeights![o] = newHeight;
                        }
                        else
                        {
                            data.PointBiomes[col, i] = newBiome;
                            data.PointHeights[col, i] = newHeight;
                        }
                        if (!bandStructural && !j.Structural)
                        {
                            Heightmap.BiomeIndex oldBiome = old.PointBiomes[col, i];
                            float oldHeight = old.PointHeights[col, i];
                            bool edge = oldHeight != newHeight && oldBiome == newBiome && IsSectorEdge(old, col, i);
                            bandStructural = BiomeGridMath.SectorInputChanged((int)oldBiome, oldHeight, (int)newBiome, newHeight, edge);
                        }
                    }
                }
                if (bandStructural) j.Structural = true;
                Interlocked.Add(ref j.CellsDone, (long)(j.Col1 - j.Col0 + 1) * (end - first));
            }
        }
        catch (Exception ex)
        {
            j.Error = ex;
            j.Cancelled = true;
        }
        finally
        {
            Interlocked.Decrement(ref j.ActiveWorkers);
        }
    }

    /// <summary>The edge test of <c>GenerateSectors</c>' third pass: an interior point with a 4-neighbour in another sector (read from the live grid, which is immutable while workers run).</summary>
    private static bool IsSectorEdge(AltBiomeWorldData grid, int x, int y)
    {
        int last = grid.Size - 1;
        if (x < 1 || y < 1 || x >= last || y >= last) return false;      // the vanilla pass runs over 1..Size-2
        BiomeSector[,] sectors = grid.PointSectors;
        BiomeSector s = sectors[x, y];
        return sectors[x - 1, y] != s || sectors[x + 1, y] != s || sectors[x, y - 1] != s || sectors[x, y + 1] != s;
    }

    /// <summary>A job that did not publish: its area is stale in the live grid until a later job recomputes it.</summary>
    private static void RememberLost(Job j)
    {
        if (j.AltOnly) return;                       // an alt-only job computes no points: nothing in the live grid is stale because of it (the next job asks the engine again)
        if (!j.Area.HasValue) { lostWhole = true; lostArea = null; }
        else if (!lostWhole) lostArea = WorldRect.Union(lostArea, j.Area);
    }

    /// <summary>Measured time of the last sector build on the main thread (0 = none yet in this session).</summary>
    private static long lastSectorMs;

    /// <summary>
    /// What to tell the player before the sector build stalls the main thread. It is vanilla's own <c>GenerateSectors</c> (a flood fill over every point and a pass over the
    /// sector edges, one thread, <c>UnityEngine.Random</c> for the alt-biome placement): well under a second on a vanilla grid, seconds on a 6000-point grid and tens of
    /// seconds on the biggest (8192 x 8192, offline benchmark of its loops).
    /// </summary>
    internal static string StallNotice(int gridSize)
    {
        if (gridSize <= 2560) return "Rebuilding biomes... the game pauses for a moment.";
        if (lastSectorMs > 0) return $"Rebuilding biomes... the game pauses (the last rebuild took {(lastSectorMs + 500) / 1000} s).";
        return gridSize <= 4608
            ? "Rebuilding biomes... the game pauses for a few seconds."
            : "Rebuilding biomes... the game pauses, on a world this big for 10 to 60 seconds.";
    }

    private static void ShowNotice(string text)
    {
        Notice = text;
        try { Player.m_localPlayer?.Message(MessageHud.MessageType.TopLeft, text); }
        catch { /* dedicated server / no HUD */ }
    }

    // ------------------------------------------------------------------ main thread: publish

    /// <summary>Called every frame by the pump.</summary>
    internal static void PumpFrame()
    {
        Job? j = job;
        if (j == null) return;

        // The world went away (logout, new world): drop the job.
        if (WorldGenerator.instance != j.Generator || WorldGenerator.instance?.m_world != j.World)
        {
            j.Cancelled = true;
            job = null;
            lostArea = null; lostWhole = false; Notice = "";
            FinishCallbacks(j, false);
            return;
        }
        if (Volatile.Read(ref j.ActiveWorkers) > 0) return;

        // A real stall is coming (the sector build runs on the main thread): say so a couple of frames BEFORE it, so the player sees why the game
        // pauses. A rebuild that changed nothing the sector build reads does not stall and shows nothing.
        if (j.Error == null && !j.Cancelled && !j.Announced && NeedsSectorBuild(j))
        {
            j.Announced = true;
            j.AnnounceFrame = Time.frameCount;
            ShowNotice(StallNotice(j.Spec.Size));
            return;
        }
        if (j.Announced && Time.frameCount < j.AnnounceFrame + 2) return;
        Finish(j);
    }

    /// <summary>
    /// The sector build is needed: something it reads changed, the live grid is not the one the comparison was made against, or the alt-biome planting published since the live grid
    /// was built changed the regions (<see cref="AltBiomeStale.Sectors"/>: a planting edit changes none of the points, so without this a rebuild would silently do nothing).
    /// </summary>
    private static bool NeedsSectorBuild(Job j)
        => j.Structural || !ReferenceEquals(j.World.m_biomeData, j.Old) || StalenessOf(j.World.m_biomeData) == AltBiomeStale.Sectors;

    /// <summary>What the engine says the live grid needs (None when the engine is not there or fails: a vanilla world never needs anything).</summary>
    private static AltBiomeStale StalenessOf(AltBiomeWorldData? grid)
    {
        if (grid == null) return AltBiomeStale.None;
        try { return AltBiomeEngine.Staleness(grid); }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BiomeGrid] The alt-biome engine could not say whether the grid is current ({ex.Message}); assuming it is.");
            return AltBiomeStale.None;
        }
    }

    /// <summary>A grid object that SHARES the live grid's point arrays (the sector build only reads them, and nothing writes them but an in-place height refresh of the live grid), with a sector array of its own.</summary>
    private static AltBiomeWorldData ShareGrid(AltBiomeWorldData live)
    {
        var data = new AltBiomeWorldData(0);
        data.Size = live.Size;
        data.PointHeights = live.PointHeights;
        data.PointBiomes = live.PointBiomes;
        return data;
    }

    /// <summary>Workers are done: build the sectors on the main thread and publish the grid (or, when nothing the sector build reads changed, keep the live one).</summary>
    private static void Finish(Job j)
    {
        if (!ReferenceEquals(job, j)) return;
        job = null;
        Notice = "";
        long pointsMs = j.Timer.ElapsedMilliseconds;

        if (j.Cancelled || j.Error != null)
        {
            LastSummary = j.Error != null
                ? $"Biome grid rebuild failed ({j.Reason}): {j.Error.Message}"
                : $"Biome grid rebuild cancelled ({j.Reason}).";
            if (j.Error != null) BetterWorldsDirector.Log?.LogError("[BiomeGrid] " + LastSummary + " The previous grid stays in use. " + j.Error);
            RememberLost(j);
            FinishCallbacks(j, false);
            return;
        }

        World world = j.World;

        // A partial grid is the live grid with the area replaced. If something else replaced the live grid meanwhile, the points outside the area are
        // not the current ones: publishing would resurrect old data. Fail, and make the next job a whole one.
        bool sameBaseline = ReferenceEquals(world.m_biomeData, j.Old);
        if (j.Partial && !sameBaseline)
        {
            LastSummary = $"Biome grid rebuild dropped ({j.Reason}): the live grid was replaced while the partial rebuild ran.";
            BetterWorldsDirector.Log?.LogWarning("[BiomeGrid] " + LastSummary + " The next rebuild will cover the whole grid.");
            lostWhole = true; lostArea = null;
            FinishCallbacks(j, false);
            return;
        }

        // An alt-only job holds no points of its own: if the live grid was replaced while it waited, that rebuild already asked the engine about the alt layer, and building
        // regions on the old points here would publish stale points over the newer grid.
        if (j.AltOnly && !sameBaseline)
        {
            LastSummary = $"Alt-biome rebuild ({j.Reason}) dropped: the live grid was replaced meanwhile (that rebuild applied the planting).";
            BetterWorldsDirector.Log?.LogInfo("[BiomeGrid] " + LastSummary);
            FinishCallbacks(j, true);
            return;
        }

        // What the alt-biome engine says about the live grid: the planting (map, legend) changed since it was built -> the regions are built again; only the options changed ->
        // the alt biomes are assigned again in place; nothing -> the grid is current. (Asked NOW, not when the job started: an edit may have been published meanwhile.)
        AltBiomeStale stale = sameBaseline ? StalenessOf(world.m_biomeData) : AltBiomeStale.None;
        bool needSectors = j.Structural || !sameBaseline || stale == AltBiomeStale.Sectors;

        // Nothing the sector build reads changed: GenerateSectors would build exactly the live grid. Keep it (no stall, no new alt-biome placement),
        // refresh the stored heights in place (only the sector build and the cache writer read them), and clear the answer caches as always.
        if (!needSectors)
        {
            string tileText = "";
            bool reassigned = false, reassignFailed = false;
            if (stale == AltBiomeStale.Assignment)
            {
                try
                {
                    string? failureBefore = AltBiomeEngine.LastFailure;
                    AltBiomeEngine.Reassign(j.Old);
                    // the engine catches its own failure (it logs it, puts the previous assignment back and shows the banner), so a changed failure text is how it says so
                    reassignFailed = !ReferenceEquals(failureBefore, AltBiomeEngine.LastFailure);
                    reassigned = !reassignFailed;
                }
                catch (Exception ex)
                {
                    BetterWorldsDirector.Log?.LogError($"[BiomeGrid] Assigning the alt biomes again failed ({ex.Message}); the regions are built again instead. " + ex);
                    needSectors = true;
                }
            }
            if (!needSectors)
            {
                if (!j.AltOnly)
                {
                    if (j.Partial) OverlayArea(j, null, j.Old.PointHeights);
                    else Array.Copy(j.Data.PointHeights, j.Old.PointHeights, j.Data.PointHeights.Length);
                }
                ClearBiomeCaches();
                if (reassigned)
                {
                    int tiles = AltBiomeLive.RefreshLoadedHeightmaps();
                    tileText = $" {tiles} loaded terrain tile(s) re-read their corner regions.";
                }
                TellEngineGridPublished(j.Old, j.Old);
                string failedText = reassignFailed ? " Assigning the alt biomes again FAILED (see the log and the Utilities tab banner): the previous assignment stays." : "";
                LastSummary = j.AltOnly
                    ? (reassigned ? $"Alt biomes assigned again ({j.Reason}) in place; the regions stand (no main-thread stall).{tileText}" : reassignFailed ? $"Alt-biome rebuild ({j.Reason}) failed.{failedText}" : $"Biome grid unchanged ({j.Reason}): the alt-biome planting is current.")
                    : $"Biome grid unchanged ({j.Reason}): {j.CellsTotal} points recomputed in {pointsMs} ms (worker threads); no biome, sea-level or sector-edge change{(reassigned ? ", only the alt-biome options" : "")}, so the sectors were kept (no main-thread stall).{tileText}{failedText}";
                BetterWorldsDirector.Log?.LogInfo("[BiomeGrid] " + LastSummary);
                try { Completed?.Invoke(LastSummary); }
                catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[BiomeGrid] Completed handler failed: {ex.Message}"); }
                FinishCallbacks(j, !reassignFailed);
                return;
            }
        }

        List<AltBiome> alts = AltBiomeList.m_altBiomes;
        var saved = new List<(AltBiome alt, List<BiomeSector> sectors)>(alts.Count);
        UnityEngine.Random.State randomState = UnityEngine.Random.state;
        var sw = Stopwatch.StartNew();
        try
        {
            if (j.AltOnly)
            {
                j.Data = ShareGrid(j.Old);               // the points are the live grid's: only the regions are built again
            }
            else if (j.Partial)
            {
                // the live grid's points, with the recomputed area written over them
                AltBiomeWorldData grid = NewGrid(j.Spec.Size);
                Array.Copy(j.Old.PointBiomes, grid.PointBiomes, j.Old.PointBiomes.Length);
                Array.Copy(j.Old.PointHeights, grid.PointHeights, j.Old.PointHeights.Length);
                OverlayArea(j, grid.PointBiomes, grid.PointHeights);
                j.Data = grid;
            }
            EnsureSectorArray(j.Data);                  // the one big array GenerateSectors fills

            // what GenerateBiomePoints does after the loops
            try { AltBiomeWorldData.RemoveCache(world.m_name); } catch { /* cache file is optional */ }
            j.Data.PointsGenerated = true;
            j.Data.m_world = world;

            // A fresh alt-biome placement must start from empty lists (vanilla never needs this: one grid per scene).
            foreach (AltBiome alt in alts)
            {
                saved.Add((alt, new List<BiomeSector>(alt.Sectors)));
                alt.Sectors.Clear();
            }
            j.Data.GenerateSectors();
        }
        catch (Exception ex)
        {
            foreach (var (alt, sectors) in saved)
            {
                alt.Sectors.Clear();
                alt.Sectors.AddRange(sectors);
            }
            UnityEngine.Random.state = randomState;
            LastSummary = $"Biome grid rebuild failed while building sectors ({j.Reason}): {ex.Message}";
            BetterWorldsDirector.Log?.LogError("[BiomeGrid] " + LastSummary + " The previous grid stays in use. " + ex);
            RememberLost(j);
            FinishCallbacks(j, false);
            return;
        }
        UnityEngine.Random.state = randomState;

        // Vanilla's own caches of biome answers (main-thread dictionaries) are stale now.
        ClearBiomeCaches();

        // The single publication. Everything the new grid points to was written before this barrier.
        Thread.MemoryBarrier();
        Volatile.Write(ref world.m_biomeData, j.Data);

        // What the alt-biome engine reports about the new grid (hashes, what changed, the Rebuilt event), and the loaded terrain tiles still hold the OLD grid's regions: ask again.
        TellEngineGridPublished(j.Data, j.Old);
        int refreshed = AltBiomeLive.RefreshLoadedHeightmaps();

        long sectorsMs = sw.ElapsedMilliseconds;
        lastSectorMs = sectorsMs;
        LastSummary = $"Biome grid rebuilt ({j.Reason}): {(j.AltOnly ? "alt biomes only, points kept" : (j.Partial ? "partial" : "whole"))}, points {pointsMs} ms (worker threads), sectors {sectorsMs} ms (main thread), {j.Data.Sectors.Count} sectors; {refreshed} loaded terrain tile(s) re-read their corner regions.";
        BetterWorldsDirector.Log?.LogInfo("[BiomeGrid] " + LastSummary);
        try { Completed?.Invoke(LastSummary); }
        catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[BiomeGrid] Completed handler failed: {ex.Message}"); }
        FinishCallbacks(j, true);
    }

    /// <summary>The engine's report of a grid that became (or stayed) the live one. Never throws.</summary>
    private static void TellEngineGridPublished(AltBiomeWorldData data, AltBiomeWorldData previous)
    {
        try { AltBiomeEngine.OnGridPublished(data, previous); }
        catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[BiomeGrid] The alt-biome engine's report of the new grid failed: {ex.Message}"); }
    }

    /// <summary>Writes a partial job's recomputed points over a grid's arrays (heights always, biomes when <paramref name="biomes"/> is given).</summary>
    private static void OverlayArea(Job j, Heightmap.BiomeIndex[,]? biomes, float[,] heights)
    {
        Heightmap.BiomeIndex[] areaBiomes = j.AreaBiomes!;
        float[] areaHeights = j.AreaHeights!;
        for (int row = j.Row0; row <= j.Row1; row++)
        {
            int o = (row - j.Row0) * j.AreaWidth;
            for (int col = j.Col0; col <= j.Col1; col++, o++)
            {
                heights[col, row] = areaHeights[o];
                if (biomes != null) biomes[col, row] = areaBiomes[o];
            }
        }
    }

    private static void ClearBiomeCaches()
    {
        WorldGenerator.s_cachedBiomes?.Clear();
        WorldGenerator.s_cachedBiomeAreas?.Clear();
    }

    private static void FinishCallbacks(Job j, bool ok)
    {
        foreach (Action<bool> cb in j.Callbacks)
        {
            try { cb(ok); }
            catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[BiomeGrid] callback failed: {ex.Message}"); }
        }
        j.Callbacks.Clear();
    }

    // ------------------------------------------------------------------ pump

    private static void EnsurePump()
    {
        if (pumpObject != null) return;
        pumpObject = new GameObject("BetterWorlds.BiomeGridRebuilder") { hideFlags = HideFlags.HideAndDontSave };
        UnityEngine.Object.DontDestroyOnLoad(pumpObject);
        pumpObject.AddComponent<BiomeGridPump>();
    }
}

/// <summary>Runs <see cref="BiomeGridRebuilder.PumpFrame"/> every frame while a rebuild is in flight.</summary>
internal sealed class BiomeGridPump : MonoBehaviour
{
    private void Update() => BiomeGridRebuilder.PumpFrame();
}


/// <summary>
/// World load: <c>AltBiomeWorldData.GenerateBiomePoints</c> sampled on every core, for a world whose alt-biome grid is bigger than vanilla's. The game asks the generator for
/// the biome and the height of every point of the grid, one point after another, on the thread that loads the world: as a server or a host loads it, and as each player
/// joins (the client's <c>RPC_PeerInfo</c>), with the game drawing nothing meanwhile. That is 4.2 million points on a vanilla grid and 40 to 67 million on a world laid out
/// to 32 to 100 km (<see cref="LayoutGridSpec"/>). Each point depends on its place alone (the generator and the maps are only read, and the grid being made reaches the
/// world only when it is done, as in the game), so a band of rows at a time on every core gives exactly the grid the game's loop would.
///
/// Only for a grid the layout group made (a vanilla grid keeps the game's own loop, byte for byte), only on a world BetterWorlds owns (not a Better Continents world: BC10
/// has its own), and only while no other mod changes the method (a foreign transpiler, or a prefix that can skip it): the game's code then runs.
/// <see cref="Enabled"/> is the Lands config entry <c>[Worlds] ParallelBiomeGridLoad</c>.
/// </summary>
public static class BiomeGridLoad
{
    /// <summary>Set from the config; off = the game's own loop always.</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>One line about the last grid this class built (empty: none, the game's loop ran).</summary>
    public static string LastSummary { get; private set; } = "";

    // Harmony owners whose patches on GenerateBiomePoints are the world-size layout's own (and ours): everything else is "another mod".
    private static bool IsOurs(string? owner) => owner != null && owner.StartsWith("com.wubarrk.betterworlds", StringComparison.Ordinal);

    /// <summary>True when no patch of another mod changes or can skip <c>GenerateBiomePoints</c>.</summary>
    internal static bool OursAlone()
    {
        MethodBase? target = AccessTools.Method(typeof(AltBiomeWorldData), nameof(AltBiomeWorldData.GenerateBiomePoints));
        Patches? info = target == null ? null : Harmony.GetPatchInfo(target);
        if (info == null) return true;
        foreach (Patch t in info.Transpilers) if (!IsOurs(t.owner)) return false;
        foreach (Patch p in info.Prefixes) if (!IsOurs(p.owner) && p.PatchMethod.ReturnType != typeof(void)) return false;
        return true;
    }

    /// <summary>Builds the world's grid points and publishes the grid, or returns false and leaves everything to the game's own loop.</summary>
    internal static bool TryGenerate(World world)
    {
        if (!Enabled || world == null) return false;
        WorldGenerator? wg = WorldGenerator.instance;
        if (wg == null) return false;
        BiomeGridSpec spec = BiomeGridRebuilder.CurrentSpec();
        if (spec.IsVanilla) return false;
        try
        {
            if (LegacyContinents.Classify(world).Kind != LegacyKind.None) return false;
        }
        catch { /* a failed classification must not stop an ordinary world's load: carry on */ }
        if (!OursAlone()) return false;

        int workers = Math.Max(1, Environment.ProcessorCount);
        var watch = Stopwatch.StartNew();
        AltBiomeWorldData data;
        try
        {
            data = new AltBiomeWorldData(spec.Size);
            GeneratePoints(wg, data, spec, workers);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BiomeGrid] The parallel build of the biome grid failed ({ex.Message}); the game's own loop builds it.");
            return false;
        }
        data.PointsGenerated = true;
        world.m_biomeData = data;
        data.m_world = world;
        LastSummary = $"Biome grid points built on {workers} thread(s): {spec} in {watch.ElapsedMilliseconds} ms.";
        BetterWorldsDirector.Log?.LogInfo("[BiomeGrid] " + LastSummary);
        return true;
    }

    /// <summary><c>AltBiomeWorldData.GenerateBiomePoints</c>'s loops for a grid of this spec, a band of rows at a time on <paramref name="workers"/> threads (this one is one of them).</summary>
    internal static void GeneratePoints(WorldGenerator wg, AltBiomeWorldData data, BiomeGridSpec spec, int workers)
    {
        int n = spec.Size;
        Heightmap.BiomeIndex ocean = Heightmap.Biome.Ocean.ToBiomeIndex();
        Heightmap.BiomeIndex[,] biomes = data.PointBiomes;
        float[,] heights = data.PointHeights;
        int bands = (n + BiomeGridRebuilder.Band - 1) / BiomeGridRebuilder.Band, next = -1;
        Exception? failed = null;

        void Work()
        {
            try
            {
                using var naturalGround = NaturalGround.Suspend();       // natural ground only: see BiomeGridRebuilder.Worker
                for (int band; (band = Interlocked.Increment(ref next)) < bands;)
                {
                    int first = band * BiomeGridRebuilder.Band, end = Math.Min(n, first + BiomeGridRebuilder.Band);
                    for (int col = 0; col < n; col++)
                    {
                        float x = BiomeGridMath.CellToWorld(spec, col);
                        for (int row = first; row < end; row++)
                        {
                            float z = BiomeGridMath.CellToWorld(spec, row);
                            if (BiomeGridMath.BeyondEdge(spec, x, z))
                            {
                                biomes[col, row] = ocean;
                                heights[col, row] = -1000f;
                            }
                            else
                            {
                                Heightmap.Biome biome = wg.GetBiome(x, z);
                                biomes[col, row] = biome.ToBiomeIndex();
                                heights[col, row] = wg.GetBiomeHeight(biome, x, z, out Color _);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref failed, ex, null);
                Interlocked.Exchange(ref next, bands);              // the others stop after their band
            }
        }

        int helpers = Math.Max(0, Math.Min(workers, bands) - 1);
        var threads = new Thread[helpers];
        for (int t = 0; t < helpers; t++)
        {
            threads[t] = new Thread(Work) { IsBackground = true, Name = "BetterWorlds.BiomeGridLoad" };
            threads[t].Start();
        }
        Work();
        foreach (Thread t in threads) t.Join();
        if (failed != null) throw failed;
    }
}

/// <summary>The hook of <see cref="BiomeGridLoad"/>: a prefix that skips the game's loop only when it has built the grid itself.</summary>
[HarmonyPatch(typeof(AltBiomeWorldData), nameof(AltBiomeWorldData.GenerateBiomePoints))]
internal static class Patch_GenerateBiomePoints
{
    private static bool Prefix(World world)
    {
        try
        {
            return !BiomeGridLoad.TryGenerate(world);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BiomeGrid] The parallel biome grid build threw ({ex.Message}); the game's own loop builds it.");
            return true;
        }
    }
}
