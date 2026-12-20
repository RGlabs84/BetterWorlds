using System;
using System.Collections;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Routes.Core;

/// <summary>
/// Finds a gentle path between two points over the generator's terrain (grid A*, cost grows with the square of the slope, water is
/// strongly avoided), then simplifies it to a handful of waypoints. Waypoint heights are left at 0 ("snap to terrain").
/// </summary>
public static class RoutePathfinder
{
    private const int MaxCellsPerSide = 110;
    /// <summary>The widest search area (metres a side) that still gets <see cref="MaxCellsPerSide"/> cells: a vanilla-sized world (21 km across) never needs more.</summary>
    private const float VanillaSearchExtent = 40000f;
    /// <summary>Most cells a side when the search area is wider than <see cref="VanillaSearchExtent"/> (200 x 200 = 40000 cells, under the 60000 expansion limit).</summary>
    private const int MaxCellsPerSideLarge = 200;
    /// <summary>From this cell size on the result says the grid is coarse.</summary>
    private const float CoarseCell = 250f;

    /// <summary>
    /// Cells along one side of a search area this wide. Up to 40 km a side (everything a vanilla-sized world needs) it is 110, as before; a wider area (a route across
    /// a large world) gets more cells so that a cell stays about 364 m or smaller, up to 200 a side. Beyond 73 km the cells grow again: add waypoints by hand for a
    /// road that long, so the search only has to fill in the stretches between them.
    /// </summary>
    public static int CellsPerSide(float extent) =>
        extent <= VanillaSearchExtent ? MaxCellsPerSide : Mathf.Min(MaxCellsPerSideLarge, Mathf.CeilToInt(extent / (VanillaSearchExtent / MaxCellsPerSide)));
    private const double SliceSeconds = 0.006;   // at most ~6 ms of search per frame when run as a coroutine

    public sealed class Outcome
    {
        public List<Vector3> Path = new();
        public string Note = "";
        public bool Done;
    }

    /// <summary>Runs the whole search at once (tests, tools). The Studio uses <see cref="SearchRoutine"/> so the game never stalls.</summary>
    public static List<Vector3> FindPath(Vector3 start, Vector3 end, out string note)
    {
        var outcome = new Outcome();
        IEnumerator it = SearchRoutine(start, end, outcome, slice: false);
        while (it.MoveNext()) { }
        note = outcome.Note;
        return outcome.Path;
    }

    /// <summary>Coroutine form: the search yields every few milliseconds. <paramref name="outcome"/>.Done becomes true when it has finished.</summary>
    public static IEnumerator SearchRoutine(Vector3 start, Vector3 end, Outcome outcome, bool slice = true)
    {
        outcome.Done = false;
        WorldGenerator? wg = WorldGenerator.instance;
        var result = new List<Vector3>();
        if (wg == null)
        {
            result.Add(new Vector3(start.x, 0f, start.z));
            result.Add(new Vector3(end.x, 0f, end.z));
            outcome.Path = result;
            outcome.Note = "No world generator: used a straight line.";
            outcome.Done = true;
            yield break;
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();

        // read once: the loaded world's total radius
        SearchArea(start, end, WorldSize.Current.TotalRadius, out float minX, out float maxX, out float minZ, out float maxZ);
        float extent = Mathf.Max(maxX - minX, maxZ - minZ);
        float cell = Mathf.Max(8f, extent / CellsPerSide(extent));
        int w = Mathf.Max(2, Mathf.CeilToInt((maxX - minX) / cell) + 1);
        int h = Mathf.Max(2, Mathf.CeilToInt((maxZ - minZ) / cell) + 1);

        var heightCache = new float[w * h];
        var have = new bool[w * h];
        float Height(int cx, int cz)
        {
            int i = cz * w + cx;
            if (!have[i])
            {
                heightCache[i] = wg.GetHeight(minX + cx * cell, minZ + cz * cell);
                have[i] = true;
            }
            return heightCache[i];
        }

        (int, int) ToCell(Vector3 p) => (Mathf.Clamp(Mathf.RoundToInt((p.x - minX) / cell), 0, w - 1), Mathf.Clamp(Mathf.RoundToInt((p.z - minZ) / cell), 0, h - 1));
        var (sx, sz) = ToCell(start);
        var (ex, ez) = ToCell(end);

        var g = new float[w * h];
        var parent = new int[w * h];
        var closed = new bool[w * h];
        for (int i = 0; i < g.Length; i++) { g[i] = float.MaxValue; parent[i] = -1; }

        var open = new PriorityQueue();
        int si = sz * w + sx, ei = ez * w + ex;
        g[si] = 0f;
        open.Push(si, Heuristic(sx, sz, ex, ez, cell));

        int[] dx = { 1, -1, 0, 0, 1, 1, -1, -1 };
        int[] dz = { 0, 0, 1, -1, 1, -1, 1, -1 };
        int expanded = 0;
        while (open.Count > 0 && expanded < 60000)
        {
            int cur = open.Pop();
            if (closed[cur]) continue;
            closed[cur] = true;
            expanded++;
            if (slice && (expanded & 31) == 0 && clock.Elapsed.TotalSeconds > SliceSeconds)
            {
                yield return null;
                clock.Restart();
            }
            if (cur == ei) break;
            int cx = cur % w, cz = cur / w;
            float ch = Height(cx, cz);
            for (int k = 0; k < 8; k++)
            {
                int nx = cx + dx[k], nz = cz + dz[k];
                if (nx < 0 || nz < 0 || nx >= w || nz >= h) continue;
                int ni = nz * w + nx;
                if (closed[ni]) continue;
                float nh = Height(nx, nz);
                float step = (k < 4 ? 1f : 1.4142f) * cell;
                float slope = Mathf.Abs(nh - ch) / step;
                float cost = step * (1f + 14f * slope * slope);
                if (nh < 30.6f) cost += step * 12f;                          // wading / swimming is a last resort
                float ng = g[cur] + cost;
                if (ng < g[ni])
                {
                    g[ni] = ng;
                    parent[ni] = cur;
                    open.Push(ni, ng + Heuristic(nx, nz, ex, ez, cell));
                }
            }
        }

        if (!closed[ei])
        {
            result.Add(new Vector3(start.x, 0f, start.z));
            result.Add(new Vector3(end.x, 0f, end.z));
            outcome.Path = result;
            outcome.Note = "No path found inside the search area: used a straight line.";
            outcome.Done = true;
            yield break;
        }

        var cells = new List<Vector3>();
        for (int i = ei; i >= 0; i = parent[i])
            cells.Add(new Vector3(minX + (i % w) * cell, 0f, minZ + (i / w) * cell));
        cells.Reverse();
        cells[0] = new Vector3(start.x, 0f, start.z);
        cells[cells.Count - 1] = new Vector3(end.x, 0f, end.z);

        result = Simplify(cells, Mathf.Max(3f, cell * 0.35f));
        outcome.Path = result;
        outcome.Note = $"Followed the terrain over {expanded} grid cells ({cell:F0} m cells), {result.Count} waypoints. Heights snap to the terrain when carved."
                       + (cell >= CoarseCell ? " Cells this large can miss small lakes and cliffs: for a long road, build it as several shorter routes (about 18 km or less keeps the cells under 250 m)." : "");
        outcome.Done = true;
    }

    /// <summary>
    /// The square the search runs in: the two ends plus a quarter of their distance (at least 60 m) of room on every side to detour around lakes and cliffs,
    /// kept inside the world (nothing is generated past <paramref name="totalRadius"/>, and the sea there is avoided anyway) but always containing both ends,
    /// even an end that lies beyond the edge.
    /// </summary>
    internal static void SearchArea(Vector3 start, Vector3 end, float totalRadius, out float minX, out float maxX, out float minZ, out float maxZ)
    {
        minX = Mathf.Min(start.x, end.x); maxX = Mathf.Max(start.x, end.x);
        minZ = Mathf.Min(start.z, end.z); maxZ = Mathf.Max(start.z, end.z);
        float dist = new Vector2(end.x - start.x, end.z - start.z).magnitude;
        float pad = Mathf.Max(60f, dist * 0.25f);                       // room to detour around lakes and cliffs
        float loX = minX, hiX = maxX, loZ = minZ, hiZ = maxZ;
        minX = Mathf.Min(Mathf.Max(minX - pad, -totalRadius), loX);
        maxX = Mathf.Max(Mathf.Min(maxX + pad, totalRadius), hiX);
        minZ = Mathf.Min(Mathf.Max(minZ - pad, -totalRadius), loZ);
        maxZ = Mathf.Max(Mathf.Min(maxZ + pad, totalRadius), hiZ);
    }

    private static float Heuristic(int x, int z, int ex, int ez, float cell)
    {
        float ddx = x - ex, ddz = z - ez;
        return Mathf.Sqrt(ddx * ddx + ddz * ddz) * cell;
    }

    // Ramer-Douglas-Peucker on the XZ plane.
    private static List<Vector3> Simplify(List<Vector3> pts, float tolerance)
    {
        if (pts.Count <= 2) return new List<Vector3>(pts);
        var keep = new bool[pts.Count];
        keep[0] = keep[pts.Count - 1] = true;
        var stack = new Stack<(int, int)>();
        stack.Push((0, pts.Count - 1));
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            float worst = 0f; int idx = -1;
            for (int i = a + 1; i < b; i++)
            {
                float d = DistToSegment(pts[i], pts[a], pts[b]);
                if (d > worst) { worst = d; idx = i; }
            }
            if (idx >= 0 && worst > tolerance)
            {
                keep[idx] = true;
                stack.Push((a, idx));
                stack.Push((idx, b));
            }
        }
        var res = new List<Vector3>();
        for (int i = 0; i < pts.Count; i++) if (keep[i]) res.Add(pts[i]);
        return res;
    }

    private static float DistToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector2 pa = new Vector2(p.x, p.z), aa = new Vector2(a.x, a.z), bb = new Vector2(b.x, b.z);
        Vector2 ab = bb - aa;
        float l2 = ab.sqrMagnitude;
        if (l2 < 1e-6f) return Vector2.Distance(pa, aa);
        float t = Mathf.Clamp01(Vector2.Dot(pa - aa, ab) / l2);
        return Vector2.Distance(pa, aa + ab * t);
    }

    // Minimal binary min-heap (the project targets .NET Framework 4.8, which has no PriorityQueue).
    private sealed class PriorityQueue
    {
        private readonly List<(float key, int item)> heap = new();
        public int Count => heap.Count;

        public void Push(int item, float key)
        {
            heap.Add((key, item));
            int i = heap.Count - 1;
            while (i > 0)
            {
                int p = (i - 1) / 2;
                if (heap[p].key <= heap[i].key) break;
                (heap[p], heap[i]) = (heap[i], heap[p]);
                i = p;
            }
        }

        public int Pop()
        {
            int top = heap[0].item;
            int last = heap.Count - 1;
            heap[0] = heap[last];
            heap.RemoveAt(last);
            int i = 0;
            while (true)
            {
                int l = i * 2 + 1, r = l + 1, m = i;
                if (l < heap.Count && heap[l].key < heap[m].key) m = l;
                if (r < heap.Count && heap[r].key < heap[m].key) m = r;
                if (m == i) break;
                (heap[m], heap[i]) = (heap[i], heap[m]);
                i = m;
            }
            return top;
        }
    }
}
