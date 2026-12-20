using System;
using System.Collections.Generic;

namespace BetterWorlds.Mountains.Core;

/// <summary>
/// Deterministic, allocation-free, thread-safe 2D gradient noise for crag detail. Pure managed integer-hash noise, so every client and
/// the server agree to the last bit, and HeightmapBuilder worker threads can call it freely (no engine calls).
/// </summary>
internal static class CragNoise
{
    private const double Frequency = 0.012;

    /// <summary>Roughly -1..1 (typically within +/-0.5) at default frequency.</summary>
    public static float Sample(float x, float z) => SampleAt(x, z, Frequency);

    /// <summary>Deterministic 2D gradient noise at arbitrary frequency.</summary>
    public static float SampleAt(float x, float z, double freq)
    {
        double px = x * freq + 123.4;
        double pz = z * freq + 567.8;
        double fxFloor = Math.Floor(px), fzFloor = Math.Floor(pz);
        int xi = (int)fxFloor, zi = (int)fzFloor;
        double fx = px - fxFloor, fz = pz - fzFloor;
        double u = Fade(fx), v = Fade(fz);

        double n00 = Grad(Hash(xi, zi), fx, fz);
        double n10 = Grad(Hash(xi + 1, zi), fx - 1.0, fz);
        double n01 = Grad(Hash(xi, zi + 1), fx, fz - 1.0);
        double n11 = Grad(Hash(xi + 1, zi + 1), fx - 1.0, fz - 1.0);

        double nx0 = n00 + u * (n10 - n00);
        double nx1 = n01 + u * (n11 - n01);
        double n = nx0 + v * (nx1 - nx0);
        return (float)(n < -1.0 ? -1.0 : (n > 1.0 ? 1.0 : n));
    }

    /// <summary>
    /// 5-octave domain-warped cascaded ridged multifractal noise (0..1) for realistic alpine geomorphology:
    /// higher octaves are weighted by the previous octave so crests develop sharp rocky arêtes and sub-peaks
    /// while lower flanks carve into concave U-shaped glacial valleys.
    /// </summary>
    public static float RidgedFbm(float x, float z)
    {
        float wx = x + SampleAt(x + 31.7f, z - 19.3f, 0.0014) * 140f;
        float wz = z + SampleAt(x - 47.1f, z + 63.9f, 0.0014) * 140f;
        float sum = 0f, amp = 0.50f, weight = 1f;
        double freq = 0.0018;
        for (int o = 0; o < 5; o++)
        {
            float n = SampleAt(wx, wz, freq);
            float r = 1f - Math.Abs(n);
            r = r * r;
            r *= weight;
            weight = r * 1.85f;
            if (weight < 0.15f) weight = 0.15f;
            else if (weight > 1f) weight = 1f;
            sum += r * amp;
            freq *= 2.12;
            amp *= 0.48f;
        }
        return sum < 0f ? 0f : (sum > 1f ? 1f : sum);
    }

    private static double Fade(double t) => t * t * t * (t * (t * 6.0 - 15.0) + 10.0);

    private static uint Hash(int x, int z)
    {
        unchecked
        {
            uint h = (uint)x * 0x9E3779B1u ^ (uint)z * 0x85EBCA77u;
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 12;
            h *= 0x297A2D39u;
            h ^= h >> 15;
            return h;
        }
    }

    private static double Grad(uint hash, double x, double z)
    {
        switch (hash & 7u)
        {
            case 0: return x + z;
            case 1: return -x + z;
            case 2: return x - z;
            case 3: return -x - z;
            case 4: return x;
            case 5: return -x;
            case 6: return z;
            default: return -z;
        }
    }
}

/// <summary>
/// Immutable, pre-computed set of mountain spine segments. This is what HeightmapBuilder worker threads read: it is built once on the
/// main thread (<see cref="Build"/>), published with a volatile write, and never changes afterwards. UI edits work on a separate
/// editable copy (<see cref="MountainSpineEngine.Ranges"/>) and publish a NEW set.
///
/// Height model (the game profile; the web studio mirrors it):
///   per segment a->b, t = projection of the point onto the segment (0..1), dist = distance to the spine, half = max(width/2, 10)
///   peak     = clamp(lerp(a.height, b.height, t), 50, 600) * (1 - 0.15 * sin(pi*t))        (saddle between nodes)
///   falloff  = cos(dist/half * pi/2) ^ clamp(sharpness, 0.5, 3)                              (1 on the spine, 0 at the corridor edge)
///   crags    : falloff += noise * jaggedness * 0.18 * sin(dist/half * pi)                    (zero on the crest and at the edge)
///   delta    = falloff * (peak - base)
///   result   = base + max(0, max over segments of delta) + min(0, min over segments of delta)
/// So terrain below the peak is raised toward it, terrain ABOVE the peak is brought down toward it (the peak is a true ceiling on the
/// crest), and at the corridor edge the result equals the base: continuous everywhere. The base is the vanilla height of the NATURAL
/// biome (see the GetBiomeHeight prefix), so there is no step where the Mountain label begins.
/// </summary>
internal sealed class MountainSet
{
    internal struct Segment
    {
        public float Ax, Az, Dx, Dz, Len, InvLen, InvLenSq;
        public float Ha, Hb;
        public float Half, InvHalf, Sharp, Jag;
        public float MinX, MaxX, MinZ, MaxZ;     // bounding box including the corridor
    }

    public const float MinPeak = 50f;
    public const float MaxPeak = 600f;
    private const float Saddle = 0.15f;

    public static readonly MountainSet Empty = new(Array.Empty<Segment>());

    private readonly Segment[] segments;
    public readonly bool IsEmpty;
    public int SegmentCount => segments.Length;
    private readonly float minX, maxX, minZ, maxZ;

    private MountainSet(Segment[] segments)
    {
        this.segments = segments;
        IsEmpty = segments.Length == 0;
        if (IsEmpty) return;
        minX = minZ = float.MaxValue;
        maxX = maxZ = float.MinValue;
        foreach (Segment s in segments)
        {
            if (s.MinX < minX) minX = s.MinX;
            if (s.MaxX > maxX) maxX = s.MaxX;
            if (s.MinZ < minZ) minZ = s.MinZ;
            if (s.MaxZ > maxZ) maxZ = s.MaxZ;
        }
    }

    private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    /// <summary>Builds an immutable set from the editable ranges (copying everything it needs). Disabled ranges, ranges with fewer than two nodes and degenerate segments contribute nothing.</summary>
    public static MountainSet Build(IReadOnlyList<MountainRange>? ranges)
    {
        if (ranges == null || ranges.Count == 0) return Empty;
        var list = new List<Segment>();
        foreach (MountainRange range in ranges)
        {
            if (range == null || !range.enabled || range.nodes == null || range.nodes.Count < 2) continue;
            float width = Finite(range.width) ? range.width : 500f;
            float half = Math.Max(width * 0.5f, 10f);
            float sharp = Finite(range.sharpness) ? Math.Min(3.0f, Math.Max(0.5f, range.sharpness)) : 1.2f;
            float jag = Finite(range.jaggedness) ? Math.Min(1.0f, Math.Max(0f, range.jaggedness)) : 0.2f;
            float fallbackPeak = Finite(range.maxHeight) ? range.maxHeight : 280f;

            for (int i = 0; i < range.nodes.Count - 1; i++)
            {
                MountainNode? a = range.nodes[i], b = range.nodes[i + 1];
                if (a == null || b == null) continue;
                if (!Finite(a.x) || !Finite(a.z) || !Finite(b.x) || !Finite(b.z)) continue;
                float dx = b.x - a.x, dz = b.z - a.z;
                float lenSq = dx * dx + dz * dz;
                if (!(lenSq >= 1f)) continue;       // zero-length segments have no direction

                float len = (float)Math.Sqrt(lenSq);
                var s = new Segment
                {
                    Ax = a.x, Az = a.z, Dx = dx, Dz = dz, Len = len, InvLen = 1f / len, InvLenSq = 1f / lenSq,
                    Ha = Finite(a.height) ? a.height : fallbackPeak,
                    Hb = Finite(b.height) ? b.height : fallbackPeak,
                    Half = half, InvHalf = 1f / half, Sharp = sharp, Jag = jag,
                    MinX = Math.Min(a.x, b.x) - half, MaxX = Math.Max(a.x, b.x) + half,
                    MinZ = Math.Min(a.z, b.z) - half, MaxZ = Math.Max(a.z, b.z) + half
                };
                list.Add(s);
            }
        }
        return list.Count == 0 ? Empty : new MountainSet(list.ToArray());
    }

    /// <summary>Cheap rejection: false when the point is farther than <paramref name="margin"/> from every corridor's bounding box.</summary>
    public bool MayAffect(float x, float z, float margin)
        => !IsEmpty && x >= minX - margin && x <= maxX + margin && z >= minZ - margin && z <= maxZ + margin;

    /// <summary>True if the point lies inside the corridor of any segment.</summary>
    public bool InCorridor(float px, float pz)
    {
        if (IsEmpty || px < minX || px > maxX || pz < minZ || pz > maxZ) return false;
        Segment[] segs = segments;
        for (int i = 0; i < segs.Length; i++)
        {
            ref Segment s = ref segs[i];
            if (px < s.MinX || px > s.MaxX || pz < s.MinZ || pz > s.MaxZ) continue;
            if (Distance(ref s, px, pz, out _) < s.Half) return true;
        }
        return false;
    }

    private static float Distance(ref Segment s, float px, float pz, out float t)
    {
        float t0 = ((px - s.Ax) * s.Dx + (pz - s.Az) * s.Dz) * s.InvLenSq;
        t = t0 < 0f ? 0f : (t0 > 1f ? 1f : t0);
        float cx = s.Ax + t * s.Dx - px;
        float cz = s.Az + t * s.Dz - pz;
        return (float)Math.Sqrt(cx * cx + cz * cz);
    }

    /// <summary>The terrain height after the ranges have shaped <paramref name="baseHeight"/> at (px, pz). Pure function.</summary>
    public float Apply(float px, float pz, float baseHeight)
    {
        if (IsEmpty || px < minX || px > maxX || pz < minZ || pz > maxZ) return baseHeight;
        if (float.IsNaN(baseHeight) || float.IsInfinity(baseHeight)) return baseHeight;

        float raise = 0f, lower = 0f;
        Segment[] segs = segments;
        for (int i = 0; i < segs.Length; i++)
        {
            ref Segment s = ref segs[i];
            if (px < s.MinX || px > s.MaxX || pz < s.MinZ || pz > s.MaxZ) continue;
            float dist = Distance(ref s, px, pz, out float t);
            if (dist >= s.Half) continue;

            float normDist = dist * s.InvHalf;                       // 0 on the spine, 1 at the corridor edge
            float peak = s.Ha + (s.Hb - s.Ha) * t;
            peak = peak < MinPeak ? MinPeak : (peak > MaxPeak ? MaxPeak : peak);
            // Deeper alpine cols/passes between nodes as jaggedness increases
            float saddleDepth = Saddle + s.Jag * 0.22f;
            peak *= 1f - (float)Math.Sin(t * Math.PI) * saddleDepth;

            float effDist = normDist;
            float alpine = 0.5f;
            float spur = 0.5f;
            if (s.Jag > 0.01f)
            {
                // Domain-warp spine distance for organic meandering ridgelines (zero at outer corridor edge so no seam)
                float warp = CragNoise.SampleAt(px, pz, 0.0016) * (s.Jag * 0.44f) * (1f - normDist);
                effDist = normDist + warp;
                effDist = effDist < 0f ? 0f : (effDist > 1f ? 1f : effDist);

                // 5-octave cascaded ridged multifractal: sharp rocky arêtes + concave glacial valleys
                alpine = CragNoise.RidgedFbm(px, pz);

                // Transverse lateral buttress spurs radiating perpendicular to the main spine
                float along = t * s.Len;
                float across = ((px - s.Ax) * (-s.Dz) + (pz - s.Az) * s.Dx) * s.InvLen;
                float spurRaw = 1f - Math.Abs(CragNoise.SampleAt(along * 0.0034f + warp * 2.1f, across * 0.00095f, 1.0));
                spur = spurRaw * spurRaw;

                // Distinct pyramidal horn peaks & serrated sub-peaks along the crest
                peak *= 1f + (alpine - 0.44f) * (s.Jag * 0.65f);
                peak = peak < MinPeak ? MinPeak : (peak > MaxPeak ? MaxPeak : peak);
            }

            float falloff = (float)Math.Pow(Math.Cos(effDist * (Math.PI * 0.5)), s.Sharp);
            float benchMeters = 0f;
            if (s.Jag > 0.01f)
            {
                // Lateral buttress ridges and deep concave glacial valleys cutting into the flanks
                float flankMask = (float)Math.Sin(effDist * Math.PI);
                float relief = 0.58f * alpine + 0.42f * spur;
                float shaped = 0.36f + 1.24f * relief;
                float blend = 1f + (shaped - 1f) * s.Jag * flankMask;
                falloff = falloff * blend;
                falloff = falloff < 0f ? 0f : (falloff > 1f ? 1f : falloff);

                // Subtle alpine rock benches / strata shelves on mid-slopes so Valheim boulders, cliffs, and pines take root
                float approxY = baseHeight + falloff * (peak - baseHeight);
                benchMeters = (float)Math.Sin(approxY * 0.16) * (2.6f * s.Jag) * flankMask * (1f - normDist);
            }

            float delta = falloff * (peak - baseHeight) + benchMeters;
            if (delta > raise) raise = delta;
            else if (delta < lower) lower = delta;
        }
        return baseHeight + raise + lower;
    }
}
