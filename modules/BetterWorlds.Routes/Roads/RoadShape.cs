// Derived from VALtima's StartIslandRoads (Wubarrk's own code, contributed to Better Continents under the LGPL-2.1): the cell rule and DistToSegment. New for BetterWorlds (ROADS-DESIGN 3.3.1).
using System;
using BetterWorlds.Routes.Core;

namespace BetterWorlds.Routes.Roads;

/// <summary>
/// The pure maths of a field road: no game types, no Unity objects, so the offline tests can drive it and every machine gets the same answer from the same file.
/// Distances are worked out in <c>double</c>: a float position at 100 km is 8 mm wide, a cell is 1 m.
/// </summary>
public static class RoadShape
{
    /// <summary>Sea level in absolute Valheim Y.</summary>
    public const float SeaLevel = 30f;

    /// <summary>A cell is wet when its ground is not more than this far above the water (VALtima: <c>Ground &gt; 0.2</c> is dry).</summary>
    public const double DryAboveWater = 0.2;

    /// <summary>The flat part of a carved road bed, as a share of the half width; the rest is the shoulder (the on-load engine's number).</summary>
    public const float BedFraction = 0.6f;

    /// <summary>The shoulder's share of the half width (1 - <see cref="BedFraction"/>, written out so the float is the one the on-load engine always used).</summary>
    public const float ShoulderFraction = 0.4f;

    /// <summary>A bed weight under this is no road at all.</summary>
    public const float MinWeight = 0.01f;

    /// <summary>Longest piece a road segment is cut into when it goes into the index, so that the zones a segment is filed under stay close to it.</summary>
    public const double MaxPieceMetres = 128.0;

    /// <summary>The paint a style gives: 1 dirt, 2 paved (the game has one paving texture, so Cobblestone is paved too), 0 none (a cleared track only keeps vegetation off).</summary>
    public static byte PaintCodeOf(RoadStyle style)
    {
        switch (style)
        {
            case RoadStyle.DirtTrail: return 1;
            case RoadStyle.PavedStone: return 2;
            case RoadStyle.Cobblestone: return 2;
            default: return 0;
        }
    }

    /// <summary>True when the ground at this absolute height is dry land by VALtima's rule (more than 0.2 m above the water).</summary>
    public static bool IsDry(float groundY) => (double)groundY - SeaLevel > DryAboveWater;

    private static double Sq(double v) => v * v;

    /// <summary>
    /// Squared distance from (x, z) to the segment a-b, the same operations in the same order as VALtima's <c>StartIslandRoads.DistToSegment</c> (whose square root this is the argument of),
    /// so that a cell is painted exactly when VALtima's compile paints it.
    /// </summary>
    public static double DistSqToSegment(double x, double z, double ax, double az, double bx, double bz)
    {
        double vx = bx - ax, vz = bz - az, l2 = vx * vx + vz * vz;
        double t = l2 == 0 ? 0 : Clamp01(((x - ax) * vx + (z - az) * vz) / l2);
        return Sq(x - (ax + t * vx)) + Sq(z - (az + t * vz));
    }

    /// <summary>Distance from (x, z) to the segment a-b (VALtima's <c>DistToSegment</c>).</summary>
    public static double DistToSegment(double x, double z, double ax, double az, double bx, double bz)
        => Math.Sqrt(DistSqToSegment(x, z, ax, az, bx, bz));

    /// <summary>Same, and where along the segment the nearest point is (0..1).</summary>
    public static double DistSqToSegment(double x, double z, double ax, double az, double bx, double bz, out double t)
    {
        double vx = bx - ax, vz = bz - az, l2 = vx * vx + vz * vz;
        t = l2 == 0 ? 0 : Clamp01(((x - ax) * vx + (z - az) * vz) / l2);
        return Sq(x - (ax + t * vx)) + Sq(z - (az + t * vz));
    }

    private static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : v;

    /// <summary>
    /// The weight of the road bed at distance <paramref name="d"/> from the centre line of a road with half width <paramref name="hw"/>: 1 across the middle 60%, then a smoothstep shoulder to the natural ground;
    /// 0 at or beyond the half width, and 0 under <see cref="MinWeight"/>. The numbers of the on-load engine (<c>RouteCarverEngine.CarveChunk</c>), now written once: both engines call this.
    /// </summary>
    public static float BedWeight(float d, float hw)
    {
        if (!(d < hw)) return 0f;
        float u = d / hw;
        float w = u <= BedFraction ? 1f : 1f - Smooth01((u - BedFraction) / ShoulderFraction);
        return w < MinWeight ? 0f : w;
    }

    /// <summary>Unity's <c>Mathf.SmoothStep(0, 1, t)</c>: clamp, then -2t^3 + 3t^2.</summary>
    public static float Smooth01(float t)
    {
        if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
        return -2f * t * t * t + 3f * t * t;
    }

    /// <summary>The key of the 64 m zone (zx, zz) in every table of this module (the same as <c>ZoneCorridor.KeyOf</c>).</summary>
    public static long KeyOf(int zx, int zz) => ((long)zx << 32) ^ (uint)zz;

    public static int ZoneXOfKey(long key) => (int)(key >> 32);

    public static int ZoneZOfKey(long key) => (int)(uint)(key & 0xFFFFFFFFL);

    /// <summary>The zone index of a world coordinate: floor((v + 32) / 64), in double.</summary>
    public static int ZoneOf(double v) => (int)Math.Floor((v + 32.0) / 64.0);

    /// <summary>
    /// Calls <paramref name="visit"/>(zx, zz) for every zone whose square comes within <paramref name="reach"/> metres of the segment a-b (a little over: the test is the segment against the square grown by
    /// the reach, so the corners are generous). The zones a road is filed under; a query for any point within <paramref name="reach"/> of the segment is then answered from its own zone's list.
    /// </summary>
    public static void ZonesOfCapsule(double ax, double az, double bx, double bz, double reach, Action<int, int> visit)
    {
        int zx0 = ZoneOf(Math.Min(ax, bx) - reach), zx1 = ZoneOf(Math.Max(ax, bx) + reach);
        int zz0 = ZoneOf(Math.Min(az, bz) - reach), zz1 = ZoneOf(Math.Max(az, bz) + reach);
        for (int zz = zz0; zz <= zz1; zz++)
            for (int zx = zx0; zx <= zx1; zx++)
            {
                double x0 = zx * 64.0 - 32.0 - reach, x1 = zx * 64.0 + 32.0 + reach;
                double z0 = zz * 64.0 - 32.0 - reach, z1 = zz * 64.0 + 32.0 + reach;
                if (SegmentTouchesRect(ax, az, bx, bz, x0, z0, x1, z1)) visit(zx, zz);
            }
    }

    /// <summary>Liang-Barsky: does the segment a-b meet the closed rectangle?</summary>
    public static bool SegmentTouchesRect(double ax, double az, double bx, double bz, double x0, double z0, double x1, double z1)
    {
        double t0 = 0, t1 = 1, dx = bx - ax, dz = bz - az;
        return Clip(-dx, ax - x0, ref t0, ref t1) && Clip(dx, x1 - ax, ref t0, ref t1) && Clip(-dz, az - z0, ref t0, ref t1) && Clip(dz, z1 - az, ref t0, ref t1);
    }

    private static bool Clip(double p, double q, ref double t0, ref double t1)
    {
        if (p == 0) return q >= 0;
        double r = q / p;
        if (p < 0)
        {
            if (r > t1) return false;
            if (r > t0) t0 = r;
        }
        else
        {
            if (r < t0) return false;
            if (r < t1) t1 = r;
        }
        return true;
    }
}
