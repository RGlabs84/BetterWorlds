// Portions derived from Better Continents (LakeMerge.cs, LGPL-2.1, by Wubarrk): the game's lake-point merge, the same answer found in far less time.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Lakes.Core
{
    /// <summary>
    /// Fast spatial hash cell-merging for WorldGenerator.MergePoints.
    /// Replaces vanilla's O(N^2) loop with O(N) neighbor searches,
    /// dropping world gen lake finding time on 16k/32k worlds from 7+ minutes to milliseconds.
    ///
    /// The answer is the game's, to the last bit, in the same order (the closest point by UnityEngine's own Vector2.Distance, "the same point" by its ==, the first of
    /// those as near by its place in the game's list as the swap-with-the-last removal leaves it, the middle as (a + b) * 0.5f). Worlds laid out to 32 to 100 km look at
    /// 200,000 to 2,000,000 points (FindLakes: every 128 m within the world's radius), so there are two implementations of that one answer: a flat grid of cells
    /// (<see cref="MergeGrid"/>: arrays only, no per-cell lists, O(1) removal; 1.9 million points in a few seconds) for the points of a real world, and the dictionary of
    /// cells (<see cref="MergeSparse"/>) for anything it cannot index (a point that is no number, or a spread of points too wide for a flat grid).
    /// </summary>
    public static class LakeMergeEngine
    {
        public const int FastAbove = 2000;

        /// <summary>The most cells the flat grid may have (two int arrays of this length: 128 MB at the limit). A 100 km world has 62,500.</summary>
        internal const long MaxFlatCells = 16L * 1024 * 1024;

        public static List<Vector2>? Merge(List<Vector2> points, float range)
        {
            if (!(range > 0f) || !(range < 99999f))
                return null;
            // MergeGrid leaves `points` alone until it has the answer, so if it fails (it should not) the dictionary version starts from the same input.
            List<Vector2>? merged = null;
            try
            {
                merged = MergeGrid(points, range);
            }
            catch (Exception)
            {
                merged = null;
            }
            return merged ?? MergeSparse(points, range);
        }

        // ---------------------------------------------------------------------------------------------------------- flat grid

        /// <summary>
        /// The merge on a flat grid of cells a little wider than <paramref name="range"/>. The points of a cell are one slice of a cell-sorted array, so the nine cells
        /// around a point are three runs of memory, and taking a point out is a swap with the last of its cell. Null when the points do not fit (a coordinate that is
        /// no number or infinite, or more cells than <see cref="MaxFlatCells"/>): <see cref="MergeSparse"/> then gives the same answer.
        /// </summary>
        internal static List<Vector2>? MergeGrid(List<Vector2> points, float range)
        {
            int n = points.Count;
            if (n == 0) return new List<Vector2>();
            double cellWidth = (double)range * 1.01;
            long minCx = long.MaxValue, minCy = long.MaxValue, maxCx = long.MinValue, maxCy = long.MinValue;
            for (int i = 0; i < n; i++)
            {
                Vector2 v = points[i];
                if (float.IsNaN(v.x) || float.IsInfinity(v.x) || float.IsNaN(v.y) || float.IsInfinity(v.y)) return null;
                long cx = (long)Math.Floor(v.x / cellWidth), cy = (long)Math.Floor(v.y / cellWidth);
                if (cx < minCx) minCx = cx; if (cx > maxCx) maxCx = cx;
                if (cy < minCy) minCy = cy; if (cy > maxCy) maxCy = cy;
            }
            long width = maxCx - minCx + 3, depth = maxCy - minCy + 3;        // one empty ring around, so the neighbours of an edge cell need no test
            if (width <= 0 || depth <= 0 || width > MaxFlatCells || depth > MaxFlatCells || width * depth > MaxFlatCells) return null;
            int w = (int)width, cellCount = (int)(width * depth);

            var cellOf = new int[n];
            var count = new int[cellCount];
            for (int i = 0; i < n; i++)
            {
                Vector2 v = points[i];
                int c = (int)((long)Math.Floor(v.y / cellWidth) - minCy + 1) * w + (int)((long)Math.Floor(v.x / cellWidth) - minCx + 1);
                cellOf[i] = c;
                count[c]++;
            }
            var start = new int[cellCount];
            for (int c = 0, sum = 0; c < cellCount; c++) { start[c] = sum; sum += count[c]; }

            // the points, sorted by cell: their coordinates, their number in the game's list at the start, and where each one is now
            var sx = new float[n]; var sy = new float[n]; var sid = new int[n];
            var where = new int[n];
            var fill = new int[cellCount];
            for (int i = 0; i < n; i++)
            {
                int c = cellOf[i];
                int at = start[c] + fill[c]++;
                Vector2 v = points[i];
                sx[at] = v.x; sy[at] = v.y; sid[at] = i; where[i] = at;
            }

            // the game's list is `order`, from `head` to `tail` (RemoveAt(0) is head++, and the swap with the last then RemoveAt(Count - 1) is tail--); `slot[id]` is where
            // a point is in it, which is its place in the game's list, plus the head's.
            var order = new int[n];
            var slot = new int[n];
            for (int i = 0; i < n; i++) { order[i] = i; slot[i] = i; }

            // |dx| or |dy| of this much or more cannot be nearer than `range`: skips the square root for the corners of the nine cells (conservative: never skips a candidate)
            float far = range * 1.001f + 0.01f;

            void Take(int id)
            {
                int c = cellOf[id], w0 = where[id];
                int last = start[c] + --count[c];
                if (w0 != last)
                {
                    sx[w0] = sx[last]; sy[w0] = sy[last]; sid[w0] = sid[last];
                    where[sid[w0]] = w0;
                }
            }

            var merged = new List<Vector2>();
            int head = 0, tail = n;
            while (head < tail)
            {
                int first = order[head];
                head++;
                Take(first);
                var vector = points[first];
                while (head < tail)
                {
                    // the game's FindClosest over the points that are left
                    int best = -1;
                    float bestDistance = 99999f;
                    int bestSlot = int.MaxValue;
                    long cxl = (long)Math.Floor(vector.x / cellWidth) - minCx + 1, cyl = (long)Math.Floor(vector.y / cellWidth) - minCy + 1;
                    // the merged point can leave the grid (never farther out than its parts, but a ring cell is the edge): only cells inside the array are searched
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        long row = cyl + dy;
                        if (row < 0 || row >= depth) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            long col = cxl + dx;
                            if (col < 0 || col >= w) continue;
                            int c = (int)row * w + (int)col;
                            int from = start[c], to = from + count[c];
                            for (int k = from; k < to; k++)
                            {
                                float qx = sx[k], qy = sy[k];
                                if (Math.Abs(qx - vector.x) >= far || Math.Abs(qy - vector.y) >= far) continue;
                                var q = new Vector2(qx, qy);
                                if (q == vector) continue;
                                float distance = Vector2.Distance(vector, q);
                                if (distance < range)
                                {
                                    int id = sid[k];
                                    if (distance < bestDistance || (distance == bestDistance && slot[id] < bestSlot))
                                    {
                                        best = id;
                                        bestDistance = distance;
                                        bestSlot = slot[id];
                                    }
                                }
                            }
                        }
                    }
                    if (best == -1)
                        break;
                    vector = (vector + points[best]) * 0.5f;
                    int at = slot[best], lastId = order[tail - 1];
                    order[at] = lastId;
                    slot[lastId] = at;
                    tail--;
                    Take(best);
                }
                merged.Add(vector);
            }
            points.Clear();
            return merged;
        }

        // ---------------------------------------------------------------------------------------------------------- dictionary of cells

        internal static List<Vector2>? MergeSparse(List<Vector2> points, float range)
        {
            if (!(range > 0f) || !(range < 99999f))
                return null;

            int n = points.Count;
            var position = new Vector2[n];
            points.CopyTo(position);

            var order = new int[n];
            var slot = new int[n];
            var cellOf = new long[n];
            var cells = new Dictionary<long, List<int>>();

            for (int i = 0; i < n; i++)
            {
                order[i] = i;
                slot[i] = i;
                long cell = CellOf(position[i], range);
                cellOf[i] = cell;
                if (!cells.TryGetValue(cell, out var list))
                    cells.Add(cell, list = new List<int>());
                list.Add(i);
            }

            var merged = new List<Vector2>();
            int head = 0, tail = n;
            while (head < tail)
            {
                int first = order[head];
                head++;
                Forget(cells, cellOf[first], first);
                var vector = position[first];
                while (head < tail)
                {
                    int closest = Closest(cells, position, slot, vector, range);
                    if (closest == -1)
                        break;
                    vector = (vector + position[closest]) * 0.5f;
                    int at = slot[closest], last = order[tail - 1];
                    order[at] = last;
                    slot[last] = at;
                    tail--;
                    Forget(cells, cellOf[closest], closest);
                }
                merged.Add(vector);
            }
            points.Clear();
            return merged;
        }

        private static int Closest(Dictionary<long, List<int>> cells, Vector2[] position, int[] slot, Vector2 p, float range)
        {
            int best = -1;
            float bestDistance = 99999f;
            int bestSlot = int.MaxValue;
            long cell = CellOf(p, range);
            int cx = (int)(cell >> 32), cy = (int)cell;
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (!cells.TryGetValue(Key(cx + dx, cy + dy), out var list))
                        continue;
                    for (int k = 0; k < list.Count; k++)
                    {
                        int id = list[k];
                        var q = position[id];
                        if (q == p)
                            continue;
                        float distance = Vector2.Distance(p, q);
                        if (distance < range && (distance < bestDistance || (distance == bestDistance && slot[id] < bestSlot)))
                        {
                            best = id;
                            bestDistance = distance;
                            bestSlot = slot[id];
                        }
                    }
                }
            }
            return best;
        }

        private static void Forget(Dictionary<long, List<int>> cells, long cell, int id)
        {
            var list = cells[cell];
            int at = list.IndexOf(id);
            list[at] = list[list.Count - 1];
            list.RemoveAt(list.Count - 1);
        }

        private static long CellOf(Vector2 p, float range) => Key(Cell(p.x, range), Cell(p.y, range));

        private static int Cell(float v, float range)
        {
            double c = Math.Floor((double)v / ((double)range * 1.01));
            return double.IsNaN(c) ? int.MinValue : c > 1e9 ? 1_000_000_000 : c < -1e9 ? -1_000_000_000 : (int)c;
        }

        private static long Key(int cx, int cy) => ((long)cx << 32) | (uint)cy;
    }
}
