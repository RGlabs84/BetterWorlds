using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Routes.Core
{
    /// <summary>
    /// The 64 m zones a road passes near. Pure arithmetic (no game types), so an offline harness can compare it with the brute-force test it replaces.
    /// Auto-carve used to ask, every few seconds and for every loaded zone, whether any of the road's profile segments was within reach: loaded zones times segments,
    /// which for a 100 km road (12 500 segments) is about a million distance tests a tick. The set of zones near the road is worked out once per route signature instead
    /// (a few distance tests per segment), and a loaded zone is a set lookup.
    /// </summary>
    internal static class ZoneCorridor
    {
        public const float ZoneSize = 64f;

        /// <summary>The key of the game's zone (zx, zz). Same value as <c>RouteCarverEngine.ZoneKey</c> returns for any point in it.</summary>
        public static long KeyOf(int zx, int zz) => ((long)zx << 32) ^ (uint)zz;

        /// <summary>Distance in the XZ plane from (x, z) to the segment a-b.</summary>
        public static float Dist(float x, float z, Vector3 a, Vector3 b)
        {
            float dx = b.x - a.x, dz = b.z - a.z;
            float l2 = dx * dx + dz * dz;
            float t = l2 < 1e-6f ? 0f : Mathf.Clamp01(((x - a.x) * dx + (z - a.z) * dz) / l2);
            float px = a.x + dx * t - x, pz = a.z + dz * t - z;
            return Mathf.Sqrt(px * px + pz * pz);
        }

        /// <summary>The keys of every zone whose centre (zx * 64, zz * 64) is within <paramref name="reach"/> metres of some segment of the profile.</summary>
        public static HashSet<long> Build(IReadOnlyList<Vector3> profile, float reach)
        {
            var set = new HashSet<long>();
            for (int i = 0; i < profile.Count - 1; i++)
            {
                Vector3 a = profile[i], b = profile[i + 1];
                // candidate zones: centres inside the segment's box grown by the reach (one zone of slack each way; the exact test below decides)
                int zx0 = Mathf.FloorToInt((Mathf.Min(a.x, b.x) - reach) / ZoneSize) - 1, zx1 = Mathf.CeilToInt((Mathf.Max(a.x, b.x) + reach) / ZoneSize) + 1;
                int zz0 = Mathf.FloorToInt((Mathf.Min(a.z, b.z) - reach) / ZoneSize) - 1, zz1 = Mathf.CeilToInt((Mathf.Max(a.z, b.z) + reach) / ZoneSize) + 1;
                for (int zz = zz0; zz <= zz1; zz++)
                    for (int zx = zx0; zx <= zx1; zx++)
                    {
                        long key = KeyOf(zx, zz);
                        if (set.Contains(key)) continue;
                        if (Dist(zx * ZoneSize, zz * ZoneSize, a, b) <= reach) set.Add(key);
                    }
            }
            return set;
        }

        /// <summary>The brute-force form (every zone against every segment) the corridor replaces; kept for the offline comparison.</summary>
        public static bool NearRoad(IReadOnlyList<Vector3> profile, float centreX, float centreZ, float reach)
        {
            for (int i = 0; i < profile.Count - 1; i++)
                if (Dist(centreX, centreZ, profile[i], profile[i + 1]) <= reach) return true;
            return false;
        }
    }
}
