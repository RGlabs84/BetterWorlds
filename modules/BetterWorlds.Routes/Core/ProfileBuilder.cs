using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Routes.Core
{
    /// <summary>
    /// Builds a road's dense profile (a point about every <c>spacing</c> metres, with the height the road bed should have): terrain-snapped waypoints follow the terrain, explicit heights are interpolated,
    /// then the grade limit is applied. One implementation for the on-load carve (<see cref="RoutePath.BuildProfile"/>) and for the field roads that carve at generation time; the ground is read
    /// through a batch call so that a road of a hundred kilometres can be sampled on several threads.
    /// </summary>
    internal static class ProfileBuilder
    {
        /// <summary>Fills <c>ys[i]</c> with the terrain height at (xs[i], zs[i]) for i &lt; count. May run the samples on several threads.</summary>
        internal delegate void GroundBatch(float[] xs, float[] zs, float[] ys, int count);

        /// <summary>The dense profile of <paramref name="wp"/>. Empty when there are fewer than two waypoints.</summary>
        internal static List<Vector3> Build(IReadOnlyList<Vector3> wp, float maxGrade, float spacing, GroundBatch ground)
        {
            var dense = new List<Vector3>();
            if (wp == null || wp.Count < 2) return dense;
            int n = wp.Count;

            // 1. plan: where is a height needed from the terrain?
            bool[] snap = new bool[n];
            for (int i = 0; i < n; i++) snap[i] = RoutePath.SnapsToTerrain(wp[i]);

            var xs = new List<float>();
            var zs = new List<float>();
            var wpSample = new int[n];                    // index into the sample list for a snapped waypoint, else -1
            for (int i = 0; i < n; i++)
            {
                if (snap[i]) { wpSample[i] = xs.Count; xs.Add(wp[i].x); zs.Add(wp[i].z); }
                else wpSample[i] = -1;
            }

            // dense points: (x, z, segment index, t, sample index or -1)
            var dx = new List<float>();
            var dz = new List<float>();
            var dSeg = new List<int>();
            var dT = new List<float>();
            var dSample = new List<int>();
            for (int i = 0; i < n - 1; i++)
            {
                Vector3 a = wp[i], b = wp[i + 1];
                float d = new Vector2(b.x - a.x, b.z - a.z).magnitude;
                int steps = Mathf.Max(1, Mathf.CeilToInt(d / Mathf.Max(2f, spacing)));
                bool both = snap[i] && snap[i + 1];
                for (int s = 0; s < steps; s++)
                {
                    float t = (float)s / steps;
                    float x = Mathf.Lerp(a.x, b.x, t), z = Mathf.Lerp(a.z, b.z, t);
                    dx.Add(x); dz.Add(z); dSeg.Add(i); dT.Add(t);
                    if (both) { dSample.Add(xs.Count); xs.Add(x); zs.Add(z); }
                    else dSample.Add(-1);
                }
            }

            // 2. the terrain, possibly on several threads
            float[] sx = xs.ToArray(), sz = zs.ToArray(), sy = new float[sx.Length];
            if (sx.Length > 0) ground(sx, sz, sy, sx.Length);

            // 3. assemble
            float[] eff = new float[n];
            for (int i = 0; i < n; i++) eff[i] = snap[i] ? sy[wpSample[i]] : wp[i].y;
            for (int k = 0; k < dx.Count; k++)
            {
                int i = dSeg[k];
                float y = dSample[k] >= 0 ? sy[dSample[k]] : Mathf.Lerp(eff[i], eff[i + 1], dT[k]);
                dense.Add(new Vector3(dx[k], y, dz[k]));
            }
            dense.Add(new Vector3(wp[n - 1].x, eff[n - 1], wp[n - 1].z));

            if (maxGrade > 0.001f && dense.Count > 2) LimitGrade(dense, maxGrade);
            return dense;
        }

        // Forward then backward pass: |dy| <= grade * horizontal distance between neighbours.
        internal static void LimitGrade(List<Vector3> pts, float grade)
        {
            for (int i = 1; i < pts.Count; i++) pts[i] = Clamp(pts[i], pts[i - 1], grade);
            for (int i = pts.Count - 2; i >= 0; i--) pts[i] = Clamp(pts[i], pts[i + 1], grade);
        }

        private static Vector3 Clamp(Vector3 p, Vector3 neighbour, float grade)
        {
            float run = new Vector2(p.x - neighbour.x, p.z - neighbour.z).magnitude;
            float allowed = grade * run;
            p.y = Mathf.Clamp(p.y, neighbour.y - allowed, neighbour.y + allowed);
            return p;
        }
    }
}
