// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// The arithmetic of the drain (Tarn 0.5.0's Drain, pure so the offline harness checks it on a synthetic ground): measuring a cut and stepping a level.
    ///
    /// MEASURE: for a lake, the rim (dry cells touching the water) within 60 m of the player is sampled every metre on the real ground. A flood over real ground on a 1 m grid, never into
    /// the lake itself, asks at a given level whether water could get away: low ground reaching 60 m out, or too much of it to count, is an escape; a dead-end ditch is not. A search over
    /// levels finds the lowest one that still escapes: the cut's FLOOR (its crest). Its WIDTH is how much crest the rim has near that floor, weighted as a weir weighs it.
    /// STEP: water leaves over the crest as over a weir, Q = 1.7 x width x head^1.5 m3/s, the level falls by Q over the lake's area, sped up by the time scale; below the floor it fills back.
    /// </summary>
    internal static class DrainMath
    {
        public const float RimNearM = 60f, EscapeM = 60f, Weir = 1.7f, Settle = 0.02f, FloorStep = 0.05f, NearLakeM = 300f;
        public const int MaxCells = 6000, SearchSteps = 7;

        /// <summary>The cut's floor is never below the bed (the full level less the depth, plus 0.2 m).</summary>
        public static float ClampFloor(float floor, float mapLevel, float depth) => Mathf.Max(floor, mapLevel - depth + 0.2f);

        /// <summary>Discharge over the crest in m3/s: Q = 1.7 x width x head^1.5.</summary>
        public static float Discharge(float width, float head) => head <= 0f ? 0f : (float)(Weir * width * head * Math.Sqrt(head));

        /// <summary>
        /// The level after one step of <paramref name="dt"/> seconds, in double (a float at 270 m resolves ~3e-5 m, and a lake filling at 1 m an hour gains ~5e-6 m a frame, so in float it would
        /// never move at all). Draining while there is a cut and the level is above its floor; otherwise filling back toward the floor (cut open and below it) or the full level.
        /// </summary>
        public static double Next(double level, bool hasCut, float cutFloor, float cutWidth, float mapLevel, float areaM2, float timeScale, float refillPerSecond, float dt, out float flow)
        {
            flow = 0f;
            double next = level;
            if (hasCut && level > cutFloor + Settle)
            {
                double head = level - cutFloor;
                flow = (float)(Weir * cutWidth * head * Math.Sqrt(head));
                next = level - (double)flow * timeScale * dt / areaM2;
                if (next < cutFloor + Settle) next = cutFloor;
            }
            else
            {
                float target = hasCut ? Mathf.Min(cutFloor, mapLevel) : mapLevel;
                if (level < target - 1e-4) next = Math.Min(target, level + (double)refillPerSecond * dt);
            }
            return next;
        }

        /// <summary>The lowest level water could leave this lake at through the rim near the player, and the crest's width.</summary>
        /// <param name="ground">the REAL ground (loaded terrain, hoe edits included)</param>
        /// <returns>false when no rim of this lake is near enough to tell</returns>
        public static bool Measure(LakeShape s, WaterLake l, float meX, float meZ, Func<float, float, float> ground, out float floor, out float width, out Vector2 outlet)
        {
            floor = l.MapLevel; width = 0f; outlet = default;
            var pts = new List<Vector2>();
            var hs = new List<float>();
            float lo = float.MaxValue;
            int step = s.Step;
            float off = (step - 1) * 0.5f;
            foreach (int k in s.Rim)
            {
                int i = k % s.Nx, j = k / s.Nx;
                float cx = s.Cx(i), cz = s.Cz(j);
                if ((cx - meX) * (cx - meX) + (cz - meZ) * (cz - meZ) > RimNearM * RimNearM) continue;
                for (int sz = 0; sz < step; sz++)
                    for (int sx = 0; sx < step; sx++)
                    {
                        float x = cx - off + sx, z = cz - off + sz;
                        float h = ground(x, z);
                        pts.Add(new Vector2(x, z)); hs.Add(h);
                        if (h < lo) lo = h;
                    }
            }
            if (pts.Count == 0) return false;
            float top = l.MapLevel;
            if (!(lo < top - FloorStep) || !Escapes(s, pts, hs, top, ground, out _)) return true;          // closed here
            // the lowest level that still gets away: escaping only grows with the level, so halve the gap
            float a = lo, b = top;
            for (int n = 0; n < SearchSteps && b - a > FloorStep / 2f; n++)
            {
                float mid = (a + b) / 2f;
                if (Escapes(s, pts, hs, mid, ground, out _)) b = mid; else a = mid;
            }
            floor = b;
            Escapes(s, pts, hs, floor, ground, out outlet);
            // the crest's width: the rim ground that water leaving at a reference head would actually cross (only what joins the escape, never shore that merely touches the lake),
            // weighted as a weir weighs it, each metre of crest counted once (a rim cell is sampled Step deep)
            float head = Mathf.Max(l.Level - floor, 0.3f), sum = 0f;
            foreach (int q in EscapingStarts(s, pts, hs, floor + head, ground))
            {
                float d = Mathf.Clamp(floor + head - hs[q], 0f, head);
                sum += d * Mathf.Sqrt(d);
            }
            width = Mathf.Clamp(sum / (step * head * Mathf.Sqrt(head)), 0.3f, 60f);
            return true;
        }

        /// <summary>A flood over real ground below <paramref name="below"/>, 1 m apart, never into the lake itself: does it get away?</summary>
        public static bool Escapes(LakeShape s, List<Vector2> pts, List<float> hs, float below, Func<float, float, float> ground, out Vector2 outlet)
        {
            outlet = default;
            var seen = new HashSet<long>();
            var queue = new Queue<(int x, int z, int origin)>();
            for (int o = 0; o < pts.Count; o++)
            {
                if (!(hs[o] < below)) continue;
                int x = Mathf.RoundToInt(pts[o].x), z = Mathf.RoundToInt(pts[o].y);
                if (seen.Add(Key(x, z))) queue.Enqueue((x, z, o));
            }
            while (queue.Count > 0)
            {
                (int x, int z, int o) = queue.Dequeue();
                Vector2 start = pts[o];
                if ((x - start.x) * (x - start.x) + (z - start.y) * (z - start.y) >= EscapeM * EscapeM || seen.Count > MaxCells)
                {
                    outlet = start;
                    return true;
                }
                for (int k = 0; k < 4; k++)
                {
                    int nx = x + (k == 0 ? 1 : k == 1 ? -1 : 0), nz = z + (k == 2 ? 1 : k == 3 ? -1 : 0);
                    if (!seen.Add(Key(nx, nz))) continue;
                    if (InLake(s, nx, nz)) continue;
                    if (!(ground(nx, nz) < below)) continue;
                    queue.Enqueue((nx, nz, o));
                }
            }
            return false;
        }

        /// <summary>The rim samples below <paramref name="below"/> whose flood gets away, one flood per joined patch.</summary>
        public static List<int> EscapingStarts(LakeShape s, List<Vector2> pts, List<float> hs, float below, Func<float, float, float> ground)
        {
            var startsAt = new Dictionary<long, List<int>>();
            for (int o = 0; o < pts.Count; o++)
            {
                if (!(hs[o] < below)) continue;
                long key = Key(Mathf.RoundToInt(pts[o].x), Mathf.RoundToInt(pts[o].y));
                if (!startsAt.TryGetValue(key, out List<int>? list)) startsAt[key] = list = new List<int>();
                list.Add(o);
            }
            var result = new List<int>();
            var done = new HashSet<long>();
            foreach (KeyValuePair<long, List<int>> kv in startsAt)
            {
                if (!done.Add(kv.Key)) continue;
                Vector2 first = pts[kv.Value[0]];
                var patch = new List<int>(kv.Value);
                bool away = false;
                var seen = new HashSet<long> { kv.Key };
                var queue = new Queue<(int x, int z)>();
                queue.Enqueue((Mathf.RoundToInt(first.x), Mathf.RoundToInt(first.y)));
                while (queue.Count > 0 && seen.Count <= MaxCells)
                {
                    (int x, int z) = queue.Dequeue();
                    if ((x - first.x) * (x - first.x) + (z - first.y) * (z - first.y) >= EscapeM * EscapeM) away = true;
                    for (int k = 0; k < 4; k++)
                    {
                        int nx = x + (k == 0 ? 1 : k == 1 ? -1 : 0), nz = z + (k == 2 ? 1 : k == 3 ? -1 : 0);
                        long nk = Key(nx, nz);
                        if (!seen.Add(nk)) continue;
                        if (InLake(s, nx, nz)) continue;
                        if (!(ground(nx, nz) < below)) continue;
                        if (startsAt.TryGetValue(nk, out List<int>? more) && done.Add(nk)) patch.AddRange(more);
                        queue.Enqueue((nx, nz));
                    }
                }
                if (away || seen.Count > MaxCells) result.AddRange(patch);
            }
            return result;
        }

        private static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;

        private static bool InLake(LakeShape s, float x, float z) => s.IsWet(x, z);
    }
}
