// New for BetterWorlds (ROADS-DESIGN 3.1, 3.3, 3.8). The cell rule is VALtima's (StartIslandRoads.Paint).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BetterWorlds.Routes.Core;

namespace BetterWorlds.Routes.Roads;

/// <summary>
/// The compiled form of <c>roads.json</c>: an immutable index of road segments filed under the 64 m zones they come near, evaluated per cell (paint), per planting point (vegetation) and per
/// vertex (carve) on whatever machine and thread needs it, with no loaded zone, no player and no authority. Everything here is a pure function of the file (and, for a carved road, of the
/// natural ground it was resolved from), so the server, every client and a regenerated zone agree.
/// <para>
/// Thread rules: every query is allocation-free and may run on the terrain builder thread. The object never changes after <see cref="RoadIndexBuilder.Build"/>.
/// </para>
/// </summary>
public sealed class RoadIndex
{
    /// <summary>What a road is when the index is asked about it.</summary>
    internal struct RoadRt
    {
        public string Id;
        public byte Code;            // 0 none, 1 dirt, 2 paved
        public double Half;          // half the width, metres
        public double HalfSqHi;      // (Half + 1e-6)^2: the prefilter before the exact comparison
        public double ClearReach;    // Half + ClearMargin
        public double ClearSqHi;
        public float HalfF;
        public bool Dry, Clear, Carve;
    }

    public static readonly RoadIndex Empty = new RoadIndex();

    private readonly RoadRt[] roads;

    // paint / clear / IsOnRoad segments (the file's line, pieces of at most 128 m)
    private readonly double[] pax, paz, pbx, pbz;
    private readonly int[] proad;
    private readonly Dictionary<long, int[]> paintBuckets;

    // carve segments (the resolved profile, a piece about every 8 m)
    private readonly double[] cax, caz, cbx, cbz;
    private readonly float[] cay, cby;
    private readonly int[] croad;
    private readonly Dictionary<long, int[]> carveBuckets;

    private readonly double minX = 0, maxX = 0, minZ = 0, maxZ = 0;
    private readonly double totalLength;
    private readonly int carveRoads, carveRoadsReady;
    private readonly string profileHash;

    private RoadIndex()
    {
        roads = new RoadRt[0];
        pax = paz = pbx = pbz = new double[0];
        proad = new int[0];
        paintBuckets = new Dictionary<long, int[]>();
        cax = caz = cbx = cbz = new double[0];
        cay = cby = new float[0];
        croad = new int[0];
        carveBuckets = new Dictionary<long, int[]>();
        profileHash = "";
    }

    internal RoadIndex(RoadRt[] roads,
        double[] pax, double[] paz, double[] pbx, double[] pbz, int[] proad, Dictionary<long, int[]> paintBuckets,
        double[] cax, double[] caz, double[] cbx, double[] cbz, float[] cay, float[] cby, int[] croad, Dictionary<long, int[]> carveBuckets,
        double minX, double maxX, double minZ, double maxZ, double totalLength, int carveRoads, int carveRoadsReady, string profileHash)
    {
        this.roads = roads;
        this.pax = pax; this.paz = paz; this.pbx = pbx; this.pbz = pbz; this.proad = proad; this.paintBuckets = paintBuckets;
        this.cax = cax; this.caz = caz; this.cbx = cbx; this.cbz = cbz; this.cay = cay; this.cby = cby; this.croad = croad; this.carveBuckets = carveBuckets;
        this.minX = minX; this.maxX = maxX; this.minZ = minZ; this.maxZ = maxZ;
        this.totalLength = totalLength;
        this.carveRoads = carveRoads;
        this.carveRoadsReady = carveRoadsReady;
        this.profileHash = profileHash;
    }

    // ------------------------------------------------------------------------------------------------------------ facts

    public bool IsEmpty => roads.Length == 0;
    public int RoadCount => roads.Length;
    public int SegmentCount => pax.Length;
    public int CarveSegmentCount => cax.Length;
    public int ZoneCount => paintBuckets.Count;
    public double TotalLengthMetres => totalLength;

    /// <summary>Some road in the index carves.</summary>
    public bool HasCarve => carveRoads > 0;

    /// <summary>Every carving road has its profile (a carve answers nothing before that).</summary>
    public bool CarveReady => carveRoads == carveRoadsReady;

    public int CarveRoadCount => carveRoads;
    public int CarveRoadsReady => carveRoadsReady;

    /// <summary>FNV-1a over the quantised heights of every resolved profile (machines compare it to see that they resolved the same ground).</summary>
    public string ProfileHash => profileHash;

    /// <summary>True when any enabled road paints or keeps vegetation off.</summary>
    public bool HasPaint
    {
        get { foreach (RoadRt r in roads) if (r.Code != 0) return true; return false; }
    }

    public bool HasClear
    {
        get { foreach (RoadRt r in roads) if (r.Clear) return true; return false; }
    }

    /// <summary>The bounds of everything the index covers, with the clear margin: minX, minZ, maxX, maxZ in world metres.</summary>
    public void GetBounds(out double minXOut, out double minZOut, out double maxXOut, out double maxZOut)
    {
        minXOut = minX; minZOut = minZ; maxXOut = maxX; maxZOut = maxZ;
    }

    private string? described;

    /// <summary>One line about the index (the Utilities tab asks every frame, so it is worked out once; the index never changes).</summary>
    public string Describe() => described ??= Describing();

    private string Describing()
    {
        if (IsEmpty) return "no roads";
        var sb = new StringBuilder();
        var ci = CultureInfo.InvariantCulture;
        sb.Append(roads.Length.ToString("N0", ci)).Append(roads.Length == 1 ? " road, " : " roads, ").Append((totalLength / 1000.0).ToString("N1", ci)).Append(" km, ")
          .Append(paintBuckets.Count.ToString("N0", ci)).Append(" zones");
        int paint = 0, clear = 0;
        foreach (RoadRt r in roads) { if (r.Code != 0) paint++; if (r.Clear) clear++; }
        sb.Append(" (paint ").Append(paint).Append(", clear ").Append(clear).Append("), carve ").Append(carveRoads);
        if (carveRoads > 0) sb.Append(CarveReady ? " (profile ready)" : " (profile " + carveRoadsReady + "/" + carveRoads + ")");
        return sb.ToString();
    }

    // ------------------------------------------------------------------------------------------------------------ zones

    /// <summary>Whether any road comes within reach of the 64 m zone (index floor((coordinate + 32) / 64)).</summary>
    public bool ZoneHasRoad(int zx, int zz) => paintBuckets.ContainsKey(RoadShape.KeyOf(zx, zz));

    public bool ZoneHasCarve(int zx, int zz) => carveBuckets.ContainsKey(RoadShape.KeyOf(zx, zz));

    internal int[]? PaintBucket(int zx, int zz) => paintBuckets.TryGetValue(RoadShape.KeyOf(zx, zz), out int[]? b) ? b : null;

    internal int[]? CarveBucket(int zx, int zz) => carveBuckets.TryGetValue(RoadShape.KeyOf(zx, zz), out int[]? b) ? b : null;

    /// <summary>The zones that have a road near them (for the sweep, the rebuild after an edit and the Studio's counts).</summary>
    public IEnumerable<(int zx, int zz)> CorridorZones()
    {
        foreach (long key in paintBuckets.Keys) yield return (RoadShape.ZoneXOfKey(key), RoadShape.ZoneZOfKey(key));
        foreach (long key in carveBuckets.Keys)
            if (!paintBuckets.ContainsKey(key)) yield return (RoadShape.ZoneXOfKey(key), RoadShape.ZoneZOfKey(key));
    }

    // ------------------------------------------------------------------------------------------------------------ paint

    /// <summary>
    /// The paint of the 1 m cell [cellX, cellX + 1) x [cellZ, cellZ + 1): 0 none, 1 dirt, 2 paved. A cell is painted when its centre is within half the road's width of the road's line (VALtima's rule) and, for
    /// a <c>DryOnly</c> road, its ground is more than 0.2 m above the water. Where roads overlap, the higher code wins (a paved cell stays paved).
    /// <paramref name="naturalY"/> is the terrain height at the cell's vertex, absolute Y (sea level 30).
    /// </summary>
    public byte PaintCode(int cellX, int cellZ, float naturalY)
    {
        if (roads.Length == 0) return 0;
        int[]? bucket = PaintBucket(RoadShape.ZoneOf(cellX + 0.5), RoadShape.ZoneOf(cellZ + 0.5));
        return bucket == null ? (byte)0 : PaintCodeIn(bucket, cellX, cellZ, naturalY);
    }

    internal byte PaintCodeIn(int[] bucket, int cellX, int cellZ, float naturalY)
    {
        double px = cellX + 0.5, pz = cellZ + 0.5;
        byte best = 0;
        int wet = -1;                                       // unknown until a dry-only road would paint
        for (int i = 0; i < bucket.Length; i++)
        {
            int s = bucket[i];
            RoadRt r = roads[proad[s]];
            if (r.Code <= best) continue;
            double d2 = RoadShape.DistSqToSegment(px, pz, pax[s], paz[s], pbx[s], pbz[s]);
            if (d2 > r.HalfSqHi || Math.Sqrt(d2) > r.Half) continue;
            if (r.Dry)
            {
                if (wet < 0) wet = IsWet(naturalY, px, pz) ? 1 : 0;
                if (wet == 1) continue;
            }
            best = r.Code;
            if (best >= 2) break;
        }
        return best;
    }

    private static bool IsWet(float naturalY, double x, double z)
    {
        if (!RoadShape.IsDry(naturalY)) return true;
        Func<float, float, bool>? probe = RoadField.WetProbe;
        if (probe == null) return false;
        try { return probe((float)x, (float)z); }
        catch (Exception) { return false; }
    }

    // ------------------------------------------------------------------------------------------------------------ vegetation

    /// <summary>Whether vegetation at this world X/Z must stay off: within half a road's width plus its clear margin of the line of an enabled road with <c>Clear</c>.</summary>
    public bool Clears(float wx, float wz)
    {
        if (roads.Length == 0) return false;
        int[]? bucket = PaintBucket(RoadShape.ZoneOf(wx), RoadShape.ZoneOf(wz));
        return bucket != null && ClearsIn(bucket, wx, wz);
    }

    internal bool ClearsIn(int[] bucket, double x, double z)
    {
        for (int i = 0; i < bucket.Length; i++)
        {
            int s = bucket[i];
            RoadRt r = roads[proad[s]];
            if (!r.Clear) continue;
            double d2 = RoadShape.DistSqToSegment(x, z, pax[s], paz[s], pbx[s], pbz[s]);
            if (d2 > r.ClearSqHi) continue;
            if (Math.Sqrt(d2) <= r.ClearReach) return true;
        }
        return false;
    }

    /// <summary>True when any enabled road changes the ground or what grows on it (paints, clears or carves): the roads a location must keep off (<see cref="NearRoad"/>).</summary>
    public bool HasKeepOut
    {
        get { foreach (RoadRt r in roads) if (r.Code != 0 || r.Clear || r.Carve) return true; return false; }
    }

    /// <summary>The distance within which a road keeps a location off its centre line: half its width, plus its clear margin when it clears (plus the location's own radius, which the caller adds).</summary>
    private static double KeepReach(in RoadRt r) => r.Clear ? r.ClearReach : r.Half;

    /// <summary>Cheap prefilter for <see cref="NearRoad"/>: false when the circle is certainly clear of every road's bounding box.</summary>
    public bool MayBeNearRoad(double x, double z, double radius)
    {
        if (roads.Length == 0) return false;
        return x >= minX - radius && x <= maxX + radius && z >= minZ - radius && z <= maxZ + radius;
    }

    /// <summary>
    /// Whether a footprint of <paramref name="radius"/> metres around (x, z) touches the corridor of a road that paints, clears or carves: the centre is closer to the road's line than half its width
    /// (plus its clear margin when it clears) plus the radius. The line is the one paint and clear use (the file's waypoints, pieces of at most 128 m), so a road that keeps off the water is kept off as drawn.
    /// Any thread, allocation-free. <paramref name="roadId"/> is the first road found.
    /// </summary>
    public bool NearRoad(double x, double z, double radius, out string? roadId)
    {
        roadId = null;
        if (roads.Length == 0) return false;
        if (!(radius >= 0.0)) radius = 0.0;
        // A piece is filed under every zone within its reach of the zone's square; the nearest point of a piece that is within (reach + radius) of the centre is within reach of a point of the footprint,
        // and that point's zone is one of the zones of the footprint's bounding square.
        int zx0 = RoadShape.ZoneOf(x - radius), zx1 = RoadShape.ZoneOf(x + radius), zz0 = RoadShape.ZoneOf(z - radius), zz1 = RoadShape.ZoneOf(z + radius);
        for (int zz = zz0; zz <= zz1; zz++)
            for (int zx = zx0; zx <= zx1; zx++)
            {
                int[]? bucket = PaintBucket(zx, zz);
                if (bucket == null) continue;
                for (int i = 0; i < bucket.Length; i++)
                {
                    int s = bucket[i];
                    RoadRt r = roads[proad[s]];
                    if (r.Code == 0 && !r.Clear && !r.Carve) continue;
                    double reach = KeepReach(r) + radius;
                    double d2 = RoadShape.DistSqToSegment(x, z, pax[s], paz[s], pbx[s], pbz[s]);
                    if (d2 > reach * reach) continue;
                    roadId = r.Id;
                    return true;
                }
            }
        return false;
    }

    /// <summary>The id of the first road that clears the point (diagnostics), or null.</summary>
    public string? ClearingRoad(float wx, float wz)
    {
        int[]? bucket = PaintBucket(RoadShape.ZoneOf(wx), RoadShape.ZoneOf(wz));
        if (bucket == null) return null;
        for (int i = 0; i < bucket.Length; i++)
        {
            int s = bucket[i];
            RoadRt r = roads[proad[s]];
            if (!r.Clear) continue;
            double d2 = RoadShape.DistSqToSegment(wx, wz, pax[s], paz[s], pbx[s], pbz[s]);
            if (d2 <= r.ClearSqHi && Math.Sqrt(d2) <= r.ClearReach) return r.Id;
        }
        return null;
    }

    /// <summary>Whether the point is on the road bed of any enabled road (within half its width); <paramref name="width"/> is that road's width.</summary>
    public bool IsOnRoad(float wx, float wz, out float width)
    {
        width = 0f;
        int[]? bucket = PaintBucket(RoadShape.ZoneOf(wx), RoadShape.ZoneOf(wz));
        if (bucket == null) return false;
        for (int i = 0; i < bucket.Length; i++)
        {
            int s = bucket[i];
            RoadRt r = roads[proad[s]];
            double d2 = RoadShape.DistSqToSegment(wx, wz, pax[s], paz[s], pbx[s], pbz[s]);
            if (d2 <= r.HalfSqHi && Math.Sqrt(d2) <= r.Half) { width = (float)(r.Half * 2.0); return true; }
        }
        return false;
    }

    // ------------------------------------------------------------------------------------------------------------ carve

    /// <summary>
    /// The earthwork of a carved road at this world X/Z: the height the road bed has there (<paramref name="roadY"/>) and how much of it counts (<paramref name="weight"/>, 1 across the middle 60% of the width,
    /// a smoothstep shoulder to 0 at the edge). The nearest segment of any carved road decides. False where no carved road reaches (or before the profile is ready).
    /// </summary>
    public bool Carve(float wx, float wz, out float roadY, out float weight)
    {
        roadY = 0f; weight = 0f;
        if (carveRoads == 0 || carveRoadsReady == 0) return false;
        int[]? bucket = CarveBucket(RoadShape.ZoneOf(wx), RoadShape.ZoneOf(wz));
        return bucket != null && CarveIn(bucket, wx, wz, out roadY, out weight);
    }

    internal bool CarveIn(int[] bucket, double x, double z, out float roadY, out float weight)
    {
        roadY = 0f; weight = 0f;
        double bestD2 = double.MaxValue, bestT = 0;
        int best = -1;
        for (int i = 0; i < bucket.Length; i++)
        {
            int s = bucket[i];
            double d2 = RoadShape.DistSqToSegment(x, z, cax[s], caz[s], cbx[s], cbz[s], out double t);
            if (d2 < bestD2) { bestD2 = d2; bestT = t; best = s; }
        }
        if (best < 0) return false;
        RoadRt r = roads[croad[best]];
        float d = (float)Math.Sqrt(bestD2);
        float w = RoadShape.BedWeight(d, r.HalfF);
        if (w <= 0f) return false;
        float ft = (float)bestT;
        roadY = cay[best] + (cby[best] - cay[best]) * ft;       // Mathf.Lerp(a, b, t) for t in 0..1
        weight = w;
        return true;
    }

    /// <summary>Half width of a carved road at a point, and the id of the road, for diagnostics.</summary>
    public string? CarvingRoad(float wx, float wz)
    {
        int[]? bucket = CarveBucket(RoadShape.ZoneOf(wx), RoadShape.ZoneOf(wz));
        if (bucket == null) return null;
        double bestD2 = double.MaxValue;
        int best = -1;
        for (int i = 0; i < bucket.Length; i++)
        {
            int s = bucket[i];
            double d2 = RoadShape.DistSqToSegment(wx, wz, cax[s], caz[s], cbx[s], cbz[s]);
            if (d2 < bestD2) { bestD2 = d2; best = s; }
        }
        return best < 0 ? null : roads[croad[best]].Id;
    }

    /// <summary>The road index (0-based, in file order among enabled roads) of the id, or -1.</summary>
    public int IndexOfRoad(string id)
    {
        for (int i = 0; i < roads.Length; i++)
            if (string.Equals(roads[i].Id, id, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }
}
