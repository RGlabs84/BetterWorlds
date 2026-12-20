// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>A piece of a stream that is built and dropped as one (WATER-DESIGN 3.3.4): points A to E inclusive, gentle or steep, at least 128 m long where the stretch allows.</summary>
    internal readonly struct StreamChunk
    {
        public readonly int A, E;
        public readonly bool Steep;
        public readonly float MinX, MinZ, MaxX, MaxZ;

        public StreamChunk(int a, int e, bool steep, float minX, float minZ, float maxX, float maxZ) { A = a; E = e; Steep = steep; MinX = minX; MinZ = minZ; MaxX = maxX; MaxZ = maxZ; }

        public float DistanceTo(float px, float pz)
        {
            float dx = Mathf.Max(0f, Mathf.Max(MinX - px, px - MaxX));
            float dz = Mathf.Max(0f, Mathf.Max(MinZ - pz, pz - MaxZ));
            return Mathf.Sqrt(dx * dx + dz * dz);
        }
    }

    /// <summary>Cuts a stream plan into chunks (pure, so the offline harness checks it).</summary>
    internal static class StreamChunking
    {
        public const float MinChunkM = 128f;

        /// <summary>
        /// Cuts a plan into chunks: stretches of one kind (a steep stretch includes its top point), each split into pieces of at least <see cref="MinChunkM"/> where it is longer than
        /// twice that. Only the drawn part of the plan (DrawFrom to DrawTo) is cut.
        /// </summary>
        public static StreamChunk[] Plan(StreamPlan plan)
        {
            var list = new List<StreamChunk>();
            int from = Math.Max(0, plan.DrawFrom), to = Math.Min(plan.Points.Length - 1, plan.DrawTo);
            int a = from;
            while (a < to)
            {
                bool steep = plan.Steep[a + 1];
                int e = a + 1;
                while (e + 1 <= to && plan.Steep[e + 1] == steep) e++;
                SplitStretch(plan, a, e, steep, list);
                a = e;
            }
            return list.ToArray();
        }

        private static void SplitStretch(StreamPlan plan, int a, int e, bool steep, List<StreamChunk> into)
        {
            Vector3[] pts = plan.Points;
            float total = 0f;
            for (int i = a + 1; i <= e; i++) total += Vector2Dist(pts[i - 1], pts[i]);
            if (total < 2f * MinChunkM)
            {
                into.Add(Make(plan, a, e, steep));
                return;
            }
            int start = a;
            float acc = 0f;
            for (int i = a + 1; i <= e; i++)
            {
                acc += Vector2Dist(pts[i - 1], pts[i]);
                float remaining = 0f;
                for (int k = i + 1; k <= e; k++) remaining += Vector2Dist(pts[k - 1], pts[k]);
                if (acc >= MinChunkM && (remaining >= MinChunkM * 0.5f || i == e))
                {
                    into.Add(Make(plan, start, i, steep));
                    start = i;
                    acc = 0f;
                }
            }
            if (start < e) into.Add(Make(plan, start, e, steep));
        }

        private static float Vector2Dist(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static StreamChunk Make(StreamPlan plan, int a, int e, bool steep)
        {
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            for (int i = a; i <= e; i++)
            {
                float reach = Mathf.Max(plan.Left[i], plan.Right[i]) + 2f;
                minX = Mathf.Min(minX, plan.Points[i].x - reach); maxX = Mathf.Max(maxX, plan.Points[i].x + reach);
                minZ = Mathf.Min(minZ, plan.Points[i].z - reach); maxZ = Mathf.Max(maxZ, plan.Points[i].z + reach);
            }
            return new StreamChunk(a, e, steep, minX, minZ, maxX, maxZ);
        }
    }
}
