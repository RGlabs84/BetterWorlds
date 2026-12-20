using System;
using System.Collections.Generic;
using System.Threading;
using BetterWorlds.API;
using BetterWorlds.Lakes.Rivers;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// Answers "is there water here?" for other modules (the roads module's DryOnly test and its crossing report, WATER-DESIGN 3.12) from IMMUTABLE snapshots, so any thread may ask:
    /// the lakes (their shapes when ready, else the nominal disc) and the rivers (the published <see cref="RiverSet"/>). The module implements the Director's <c>IWaterProvider</c> by delegating here.
    /// </summary>
    internal static class WaterProvider
    {
        private sealed class LakeQ
        {
            public string Id = "";
            public float X, Z, Radius, Level, Depth, MinX, MinZ, MaxX, MaxZ;
            public volatile LakeShape? Shape;
        }

        private static LakeQ[] lakes = Array.Empty<LakeQ>();

        /// <summary>Main thread: rebuild the lake snapshot (the lakes, their shapes, their levels changed).</summary>
        public static void Refresh()
        {
            var list = new List<LakeQ>(WaterRuntime.Lakes.Count);
            foreach (WaterLakeRt rt in WaterRuntime.Lakes)
            {
                if (rt.IsSea) continue;
                WaterLake l = rt.L;
                list.Add(new LakeQ { Id = l.Id, X = l.X, Z = l.Z, Radius = l.Radius, Level = l.Level, Depth = l.Depth, MinX = l.MinX, MinZ = l.MinZ, MaxX = l.MaxX, MaxZ = l.MaxZ, Shape = rt.Shape ?? ShapeService.Latest(l.Id) });
            }
            Volatile.Write(ref lakes, list.ToArray());
        }

        public static void Reset() => Volatile.Write(ref lakes, Array.Empty<LakeQ>());

        /// <summary>
        /// Main thread, when lakes.json is read (before the water runtime exists): the lakes as nominal discs, so a road built while the world loads already knows where a lake is. The runtime's
        /// <see cref="Refresh"/> replaces this with the shapes.
        /// </summary>
        public static void Seed(Core.LakeConfig cfg)
        {
            var list = new List<LakeQ>(cfg.Lakes.Count);
            if (cfg.ElevatedLakesEnabled)
                foreach (Core.LakeDefinition d in cfg.Lakes)
                {
                    if (WaterLakes.IsSea(d)) continue;
                    WaterLake l = WaterLakes.From(d, cfg);
                    list.Add(new LakeQ { Id = l.Id, X = l.X, Z = l.Z, Radius = l.Radius, Level = l.Level, Depth = l.Depth, MinX = l.MinX, MinZ = l.MinZ, MaxX = l.MaxX, MaxZ = l.MaxZ });
                }
            Volatile.Write(ref lakes, list.ToArray());
        }

        public static bool TryGetWater(float wx, float wz, out WaterHit hit)
        {
            LakeQ[] ls = Volatile.Read(ref lakes);
            for (int i = 0; i < ls.Length; i++)
            {
                LakeQ e = ls[i];
                if (wx < e.MinX - 8f || wx > e.MaxX + 8f || wz < e.MinZ - 8f || wz > e.MaxZ + 8f) continue;
                LakeShape? s = e.Shape;
                bool wet;
                if (s != null && s.Done && s.Failed == null) wet = s.IsWet(wx, wz);
                else { float dx = wx - e.X, dz = wz - e.Z; wet = dx * dx + dz * dz <= e.Radius * e.Radius; }
                if (!wet) continue;
                float ground = s != null ? s.GroundAt(wx, wz) : float.NaN;
                float depth = float.IsNaN(ground) ? e.Depth : Mathf.Max(0.1f, e.Level - ground);
                hit = new WaterHit(WaterKind.Lake, e.Id, e.Level, depth);
                return true;
            }
            RiverSet set = RiverSet.Current;
            if (!set.IsEmpty && set.IsOnWater(wx, wz, out RiverHit rh))
            {
                hit = new WaterHit(rh.River.Kind == RiverKind.River ? WaterKind.River : WaterKind.Stream, rh.River.Id, rh.Surface, Mathf.Max(0.1f, rh.Surface - rh.Bed));
                return true;
            }
            hit = default;
            return false;
        }

        /// <summary>The point is in the channel of a river or stream: on its water, or on the banks the carve lowers within <paramref name="margin"/> metres of the water's edge.</summary>
        public static bool IsInRiverChannel(float wx, float wz, float margin)
        {
            RiverSet set = RiverSet.Current;
            if (set.IsEmpty) return false;
            return set.TryNearest(wx, wz, 110f + Mathf.Max(0f, margin), out RiverHit hit) && hit.Distance <= hit.HalfWidth + Mathf.Max(0f, margin);
        }

        /// <summary>
        /// Where a polyline meets water: sampled every 4 m, each run of water along it is one crossing (its middle, its length along the polyline, what it is). A road is not a
        /// route: it only needs to know where it would get wet.
        /// </summary>
        public static int FindCrossings(IReadOnlyList<Vector2> polyline, List<WaterCrossing> into)
        {
            if (polyline == null || polyline.Count < 2) return 0;
            int found = 0;
            bool inWater = false;
            WaterHit cur = default;
            Vector2 start = default, last = default;
            float run = 0f;
            const float step = 4f;
            for (int i = 0; i < polyline.Count - 1; i++)
            {
                Vector2 a = polyline[i], b = polyline[i + 1];
                float len = (b - a).magnitude;
                int n = Math.Max(1, (int)Math.Ceiling(len / step));
                for (int k = 0; k <= n; k++)
                {
                    if (k == 0 && i > 0) continue;                         // the corner was sampled by the previous segment
                    Vector2 p = Vector2.Lerp(a, b, (float)k / n);
                    bool wet = TryGetWater(p.x, p.y, out WaterHit h);
                    if (wet && !inWater) { inWater = true; cur = h; start = p; run = 0f; }
                    else if (wet && inWater && h.Id != cur.Id) { Close(); inWater = true; cur = h; start = p; run = 0f; }
                    else if (!wet && inWater) { Close(); inWater = false; }
                    else if (wet) run = (p - start).magnitude;
                    last = p;
                }
            }
            if (inWater) Close();
            return found;

            void Close()
            {
                float width = Math.Max(run, step);
                Vector2 mid = (start + last) * 0.5f;
                into.Add(new WaterCrossing(mid, width, cur.Kind, cur.Id ?? ""));
                found++;
            }
        }
    }
}
