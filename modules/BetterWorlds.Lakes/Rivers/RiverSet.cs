using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace BetterWorlds.Lakes.Rivers
{
    /// <summary>What <see cref="RiverSet.TryNearest"/> found: the closest enabled river segment within the reach.</summary>
    internal readonly struct RiverHit
    {
        public readonly River River;
        /// <summary>Index of the segment (point i to i+1) in <see cref="River.Points"/>.</summary>
        public readonly int Segment;
        public readonly float Distance, T, HalfWidth, Bed, Surface;

        public RiverHit(River river, int segment, float distance, float t, float halfWidth, float bed, float surface)
        {
            River = river; Segment = segment; Distance = distance; T = t; HalfWidth = halfWidth; Bed = bed; Surface = surface;
        }
    }

    /// <summary>
    /// The rivers of a world as an IMMUTABLE snapshot, and the height function they carve (WATER-DESIGN 3.3.3; <c>water/carve_ref.py</c> is the reference and
    /// <c>carve_vectors.json</c> the parity test).
    ///
    /// <see cref="Carve"/> runs on the heightmap builder's worker threads inside a <c>GetBiomeHeight</c> postfix (CONTRACT section 7): only + - * / sqrt, no Unity API,
    /// no allocation, no locks; one dictionary lookup in a 256 m grid for a sample with no river nearby. An empty set costs one volatile read (the caller's).
    /// The set is published with <see cref="Publish"/> (Volatile.Write) and read once into a local by every consumer.
    /// </summary>
    internal sealed class RiverSet
    {
        public const double Core = 0.6, ShoreBelow = 0.25;
        public const float CellMetres = 256f;
        public const int MaxIndexEntries = 8_000_000;

        public static readonly RiverSet Empty = new RiverSet();

        private static RiverSet? current;
        /// <summary>The published set; never null (<see cref="Empty"/> until a world loads).</summary>
        public static RiverSet Current => Volatile.Read(ref current) ?? Empty;

        /// <summary>Main thread. The set the postfix and the water code read from now on.</summary>
        public static void Publish(RiverSet? set)
        {
            Volatile.Write(ref current, set ?? Empty);
            Action<RiverSet>? h = Published;
            if (h != null)
            {
                try { h(set ?? Empty); }
                catch (Exception ex) { Log.Warn("a rivers listener failed: " + ex.Message); }
            }
        }

        /// <summary>Raised (main thread) after <see cref="Publish"/>.</summary>
        public static event Action<RiverSet>? Published;

        private struct Seg
        {
            public double Ax, Az, Abx, Abz, Len2;
            public double Wa, Wb, BedA, BedB;
            public double BankRun, MinBank, MaxBank, Depth;
            public bool IsRiver;
            /// <summary>Metres past the water's edge that the clearing reaches, or -1 for none (WATER-DESIGN 3.5: a stream's BedShore, a river only when it asks).</summary>
            public double ClearM;
            public int RiverIndex, PointIndex;
        }

        private readonly Seg[] segs;
        private readonly Dictionary<long, int[]> cells;
        private readonly River[] riversArr;

        /// <summary>No enabled river with a groove: <see cref="Carve"/> returns its input.</summary>
        public bool IsEmpty { get; }
        public float SeaLevel { get; }
        public RiverSettings Settings { get; }
        public IReadOnlyList<River> Rivers => riversArr;
        public int SegmentCount => segs.Length;
        /// <summary>Why rivers were left out of the index (the index budget), or null.</summary>
        public string? IndexNote { get; }

        private RiverSet()
        {
            segs = Array.Empty<Seg>();
            cells = new Dictionary<long, int[]>();
            riversArr = Array.Empty<River>();
            IsEmpty = true;
            SeaLevel = 30f;
            Settings = new RiverSettings();
        }

        private RiverSet(River[] rivers, RiverSettings settings, float sea, Seg[] segs, Dictionary<long, int[]> cells, string? note)
        {
            riversArr = rivers;
            Settings = settings;
            SeaLevel = sea;
            this.segs = segs;
            this.cells = cells;
            IsEmpty = segs.Length == 0;
            IndexNote = note;
        }

        private static long Key(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;

        private static int CellOf(double v) => (int)Math.Floor(v / CellMetres);

        // ------------------------------------------------------------------ building

        /// <summary>Indexes the rivers. A river that is disabled or has no groove is kept in the list (the editor shows it) but adds no segment.</summary>
        public static RiverSet Build(IReadOnlyList<River> rivers, RiverSettings settings, float seaLevel)
        {
            if (rivers.Count == 0) return Empty.WithSettings(settings, seaLevel);
            double sea = seaLevel;
            var arr = new River[rivers.Count];
            for (int i = 0; i < arr.Length; i++) arr[i] = rivers[i];
            var segList = new List<Seg>(256);
            string? note = null;
            for (int ri = 0; ri < arr.Length; ri++)
            {
                River r = arr[ri];
                if (!r.Carves) continue;
                bool isRiver = r.Kind == RiverKind.River;
                double bankRun = settings.BankRunOf(r.Kind);
                double minBank = isRiver ? 4.0 : 2.0, maxBank = isRiver ? 60.0 : 12.0;
                double clearM = isRiver ? (r.HasClear ? r.Clear : -1.0) : (settings.ClearBeds || r.HasClear ? r.Clear : -1.0);
                if (!isRiver && !settings.ClearBeds && !r.HasClear) clearM = -1.0;
                for (int i = 0; i < r.Points.Length - 1; i++)
                {
                    RiverPoint a = r.Points[i], b = r.Points[i + 1];
                    double abx = (double)b.X - a.X, abz = (double)b.Z - a.Z;
                    double len2 = abx * abx + abz * abz;
                    if (len2 < 1.0) continue;          // a segment shorter than 1 m is skipped (the reader merges points closer than 2 m)
                    segList.Add(new Seg
                    {
                        Ax = a.X, Az = a.Z, Abx = abx, Abz = abz, Len2 = len2,
                        Wa = a.Width, Wb = b.Width, BedA = a.BedY, BedB = b.BedY,
                        BankRun = bankRun, MinBank = minBank, MaxBank = maxBank, Depth = r.Depth,
                        IsRiver = isRiver, ClearM = clearM, RiverIndex = ri, PointIndex = i
                    });
                }
            }
            Seg[] segs = segList.ToArray();
            var work = new Dictionary<long, List<int>>(Math.Max(16, segs.Length * 2));
            var seen = new HashSet<long>();
            long entries = 0;
            int builtSegs = segs.Length;
            for (int si = 0; si < segs.Length; si++)
            {
                ref Seg s = ref segs[si];
                double reach = Math.Max(s.Wa, s.Wb) * 0.5 + s.MaxBank;
                double len = Math.Sqrt(s.Len2);
                int steps = Math.Max(1, (int)Math.Ceiling(len / CellMetres));
                seen.Clear();
                for (int k = 0; k <= steps; k++)
                {
                    double f = (double)k / steps;
                    double px = s.Ax + s.Abx * f, pz = s.Az + s.Abz * f;
                    int c0x = CellOf(px - reach), c1x = CellOf(px + reach), c0z = CellOf(pz - reach), c1z = CellOf(pz + reach);
                    for (int cx = c0x; cx <= c1x; cx++)
                        for (int cz = c0z; cz <= c1z; cz++)
                            seen.Add(Key(cx, cz));
                }
                entries += seen.Count;
                if (entries > MaxIndexEntries)
                {
                    builtSegs = si;
                    note = $"the river index would pass {MaxIndexEntries} entries; segments from river \"{arr[s.RiverIndex].Id}\" on are not carved";
                    break;
                }
                foreach (long key in seen)
                {
                    if (!work.TryGetValue(key, out List<int>? list)) work[key] = list = new List<int>(4);
                    list.Add(si);
                }
            }
            if (builtSegs < segs.Length) Array.Resize(ref segs, builtSegs);
            var cells = new Dictionary<long, int[]>(work.Count);
            foreach (KeyValuePair<long, List<int>> kv in work) cells[kv.Key] = kv.Value.ToArray();
            return new RiverSet(arr, settings, seaLevel, segs, cells, note);
        }

        private RiverSet WithSettings(RiverSettings settings, float sea) => new RiverSet(riversArr, settings, sea, segs, cells, IndexNote);

        // ------------------------------------------------------------------ the carve

        /// <summary>
        /// The ground height after the river channels are cut: the lowest of <paramref name="h"/> and the profile of every enabled segment in reach. Only lowers, never raises.
        /// Pure arithmetic; safe on any thread; allocation-free.
        /// </summary>
        public float Carve(float wx, float wz, float h)
        {
            if (IsEmpty) return h;
            if (!cells.TryGetValue(Key(CellOf(wx), CellOf(wz)), out int[]? list)) return h;
            double x = wx, z = wz, hh = h, outY = hh, sea = SeaLevel;
            for (int li = 0; li < list.Length; li++)
            {
                ref Seg s = ref segs[list[li]];
                double t = ((x - s.Ax) * s.Abx + (z - s.Az) * s.Abz) / s.Len2;
                t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
                double px = s.Ax + t * s.Abx, pz = s.Az + t * s.Abz;
                double dx = x - px, dz = z - pz;
                double dist = Math.Sqrt(dx * dx + dz * dz);
                double hw = (s.Wa + (s.Wb - s.Wa) * t) * 0.5;
                if (dist >= hw + s.MaxBank) continue;
                double bed = s.BedA + (s.BedB - s.BedA) * t;
                double surface = s.IsRiver ? sea : bed + s.Depth;
                double shore = surface - ShoreBelow;
                double u = hw > 0.0 ? dist / hw : 9.0;
                double y;
                if (u <= Core) y = bed;
                else if (u <= 1.0) y = bed + (shore - bed) * Smooth((u - Core) / (1.0 - Core));
                else
                {
                    if (hh <= shore) continue;                    // the ground is already under the water line
                    double bank = (hh - shore) * s.BankRun;
                    bank = bank < s.MinBank ? s.MinBank : (bank > s.MaxBank ? s.MaxBank : bank);
                    double f = (dist - hw) / bank;
                    if (f >= 1.0) continue;
                    y = shore + (hh - shore) * Smooth(f);
                }
                if (y < outY) outY = y;
            }
            return (float)outY;
        }

        private static double Smooth(double x)
        {
            x = x < 0.0 ? 0.0 : (x > 1.0 ? 1.0 : x);
            return x * x * (3.0 - 2.0 * x);
        }

        // ------------------------------------------------------------------ queries (any thread)

        /// <summary>The nearest enabled segment within <paramref name="reach"/> metres of the point (distance to the centre line).</summary>
        public bool TryNearest(float wx, float wz, float reach, out RiverHit hit)
        {
            hit = default;
            if (IsEmpty || !(reach >= 0f)) return false;
            double x = wx, z = wz;
            int c0x = CellOf(x - reach), c1x = CellOf(x + reach), c0z = CellOf(z - reach), c1z = CellOf(z + reach);
            double best = reach;
            int bestSeg = -1;
            double bestT = 0.0;
            for (int cx = c0x; cx <= c1x; cx++)
                for (int cz = c0z; cz <= c1z; cz++)
                {
                    if (!cells.TryGetValue(Key(cx, cz), out int[]? list)) continue;
                    for (int li = 0; li < list.Length; li++)
                    {
                        ref Seg s = ref segs[list[li]];
                        double t = ((x - s.Ax) * s.Abx + (z - s.Az) * s.Abz) / s.Len2;
                        t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
                        double dx = x - (s.Ax + t * s.Abx), dz = z - (s.Az + t * s.Abz);
                        double d = Math.Sqrt(dx * dx + dz * dz);
                        if (d <= best) { best = d; bestSeg = list[li]; bestT = t; }
                    }
                }
            if (bestSeg < 0) return false;
            ref Seg b = ref segs[bestSeg];
            double hw = (b.Wa + (b.Wb - b.Wa) * bestT) * 0.5, bed = b.BedA + (b.BedB - b.BedA) * bestT;
            double surface = b.IsRiver ? SeaLevel : bed + b.Depth;
            hit = new RiverHit(riversArr[b.RiverIndex], b.PointIndex, (float)best, (float)bestT, (float)hw, (float)bed, (float)surface);
            return true;
        }

        /// <summary>True when the point is on the water of a river or stream (closer to its centre line than half its width).</summary>
        public bool IsOnWater(float wx, float wz, out RiverHit hit)
        {
            if (TryNearest(wx, wz, 120f, out hit) && hit.Distance <= hit.HalfWidth) return true;
            hit = default;
            return false;
        }

        // ------------------------------------------------------------------ clearing (any thread)

        /// <summary>
        /// True when the point is inside the clearing of a stream (or a river that asks): within half its width plus its clear margin of the centre line. Exact distance, no squares.
        /// Keeps trees, rocks and bushes out of stream grooves; allocation-free.
        /// </summary>
        public bool CoversClear(float wx, float wz)
        {
            if (IsEmpty) return false;
            if (!cells.TryGetValue(Key(CellOf(wx), CellOf(wz)), out int[]? list)) return false;
            double x = wx, z = wz;
            for (int li = 0; li < list.Length; li++)
            {
                ref Seg s = ref segs[list[li]];
                if (s.ClearM < 0.0) continue;
                double t = ((x - s.Ax) * s.Abx + (z - s.Az) * s.Abz) / s.Len2;
                t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
                double dx = x - (s.Ax + t * s.Abx), dz = z - (s.Az + t * s.Abz);
                double hw = (s.Wa + (s.Wb - s.Wa) * t) * 0.5;
                if (dx * dx + dz * dz < (hw + s.ClearM) * (hw + s.ClearM)) return true;
            }
            return false;
        }

        /// <summary>True when the point is on the water of a STREAM (within half its width of the centre line): the ground there gets dirt, not grass. Thread-safe, allocation-free.</summary>
        public bool IsOnStreamWater(float wx, float wz)
        {
            if (IsEmpty) return false;
            if (!cells.TryGetValue(Key(CellOf(wx), CellOf(wz)), out int[]? list)) return false;
            double x = wx, z = wz;
            for (int li = 0; li < list.Length; li++)
            {
                ref Seg s = ref segs[list[li]];
                if (s.IsRiver) continue;
                double t = ((x - s.Ax) * s.Abx + (z - s.Az) * s.Abz) / s.Len2;
                t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
                double dx = x - (s.Ax + t * s.Abx), dz = z - (s.Az + t * s.Abz);
                double hw = (s.Wa + (s.Wb - s.Wa) * t) * 0.5;
                if (dx * dx + dz * dz <= hw * hw) return true;
            }
            return false;
        }

        /// <summary>The widest half width of any carved segment (the reach a channel query has to add to its margin to find every candidate cell).</summary>
        public double MaxHalfWidth
        {
            get
            {
                double m = maxHalf;
                if (m >= 0.0) return m;
                m = 0.0;
                for (int i = 0; i < segs.Length; i++) m = Math.Max(m, Math.Max(segs[i].Wa, segs[i].Wb) * 0.5);
                maxHalf = m;
                return m;
            }
        }

        private double maxHalf = -1.0;

        /// <summary>Cheap prefilter for <see cref="TouchesChannel"/>: false when no carved segment is anywhere near the square of half side <paramref name="reach"/> around the point.</summary>
        public bool MayTouchChannel(float wx, float wz, float reach)
        {
            if (IsEmpty) return false;
            double r = reach + MaxHalfWidth;
            int c0x = CellOf(wx - r), c1x = CellOf(wx + r), c0z = CellOf(wz - r), c1z = CellOf(wz + r);
            for (int cx = c0x; cx <= c1x; cx++)
                for (int cz = c0z; cz <= c1z; cz++)
                    if (cells.ContainsKey(Key(cx, cz))) return true;
            return false;
        }

        /// <summary>
        /// True when a footprint of <paramref name="radius"/> metres around the point touches the channel of a river or stream: the point is closer to a carved segment's centre line than that segment's
        /// half width plus <paramref name="radius"/> (the caller adds its own safety margin to the radius). Looks at every segment in reach, not only the nearest (a narrow stream close by must not hide a wide
        /// river a little farther). Pure arithmetic, any thread, allocation-free.
        /// </summary>
        public bool TouchesChannel(float wx, float wz, float radius, out RiverHit hit)
        {
            hit = default;
            if (IsEmpty || !(radius >= 0f)) return false;
            double x = wx, z = wz, reach = radius + MaxHalfWidth;
            int c0x = CellOf(x - reach), c1x = CellOf(x + reach), c0z = CellOf(z - reach), c1z = CellOf(z + reach);
            for (int cx = c0x; cx <= c1x; cx++)
                for (int cz = c0z; cz <= c1z; cz++)
                {
                    if (!cells.TryGetValue(Key(cx, cz), out int[]? list)) continue;
                    for (int li = 0; li < list.Length; li++)
                    {
                        ref Seg s = ref segs[list[li]];
                        double t = ((x - s.Ax) * s.Abx + (z - s.Az) * s.Abz) / s.Len2;
                        t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
                        double dx = x - (s.Ax + t * s.Abx), dz = z - (s.Az + t * s.Abz);
                        double d = Math.Sqrt(dx * dx + dz * dz);
                        double hw = (s.Wa + (s.Wb - s.Wa) * t) * 0.5;
                        if (d > hw + radius) continue;
                        double bed = s.BedA + (s.BedB - s.BedA) * t;
                        hit = new RiverHit(riversArr[s.RiverIndex], s.PointIndex, (float)d, (float)t, (float)hw, (float)bed, (float)(s.IsRiver ? SeaLevel : bed + s.Depth));
                        return true;
                    }
                }
            return false;
        }

        /// <summary>Cheap prefilter: may any clearing segment reach the square of half side <paramref name="half"/> around the point? (false = certainly not)</summary>
        public bool MayClearNear(float cx, float cz, float half)
        {
            if (IsEmpty) return false;
            int c0x = CellOf((double)cx - half), c1x = CellOf((double)cx + half), c0z = CellOf((double)cz - half), c1z = CellOf((double)cz + half);
            for (int ix = c0x; ix <= c1x; ix++)
                for (int iz = c0z; iz <= c1z; iz++)
                {
                    if (!cells.TryGetValue(Key(ix, iz), out int[]? list)) continue;
                    for (int li = 0; li < list.Length; li++)
                        if (segs[list[li]].ClearM >= 0.0) return true;
                }
            return false;
        }

        // ------------------------------------------------------------------ areas

        /// <summary>
        /// Rectangles that cover the ground the carve of ONE river can change: its polyline cut into pieces whose bounding box is at most
        /// <paramref name="maxSide"/> metres a side, each grown by the widest half width plus the widest bank. A 20 km diagonal river gives a few
        /// dozen rectangles, not one box of hundreds of thousands of zones.
        /// </summary>
        public static void CorridorRects(River r, float maxSide, List<Rect> into) => CorridorRects(r, 0, r.Points.Length - 1, maxSide, into);

        /// <summary>The corridor of points <paramref name="from"/> to <paramref name="to"/> (inclusive) of a river: used for the part of a river an edit changed.</summary>
        public static void CorridorRects(River r, int from, int to, float maxSide, List<Rect> into)
        {
            if (!r.Carves || r.Points.Length < 2) return;
            from = Math.Max(0, from); to = Math.Min(r.Points.Length - 1, to);
            if (to <= from) return;
            double bank = r.Kind == RiverKind.River ? 60.0 : 12.0;
            double minX = 0, minZ = 0, maxX = 0, maxZ = 0, maxW = 0;
            int count = 0;                                          // points in the open piece
            for (int i = from; i <= to; i++)
            {
                RiverPoint p = r.Points[i];
                if (count > 0)
                {
                    double nminX = Math.Min(minX, p.X), nmaxX = Math.Max(maxX, p.X), nminZ = Math.Min(minZ, p.Z), nmaxZ = Math.Max(maxZ, p.Z);
                    if (count > 1 && (nmaxX - nminX > maxSide || nmaxZ - nminZ > maxSide))
                    {
                        Flush();
                        // the next piece starts at the previous point, so the pieces overlap and no segment is left out
                        RiverPoint q = r.Points[i - 1];
                        minX = maxX = q.X; minZ = maxZ = q.Z; maxW = q.Width; count = 1;
                    }
                }
                if (count == 0) { minX = maxX = p.X; minZ = maxZ = p.Z; maxW = p.Width; }
                else { minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X); minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z); maxW = Math.Max(maxW, p.Width); }
                count++;
            }
            Flush();

            void Flush()
            {
                if (count < 2) { count = 0; return; }
                double grow = maxW * 0.5 + bank + 8.0;
                into.Add(new Rect((float)(minX - grow), (float)(minZ - grow), (float)(maxX - minX + 2.0 * grow), (float)(maxZ - minZ + 2.0 * grow)));
                count = 0;
                maxW = 0.0;
            }
        }

        /// <summary>Every carving river's corridor rectangles (see <see cref="CorridorRects(River, float, List{Rect})"/>).</summary>
        public IEnumerable<Rect> CorridorRects(float maxSideMetres)
        {
            var list = new List<Rect>();
            foreach (River r in riversArr) CorridorRects(r, maxSideMetres, list);
            return list;
        }

        /// <summary>
        /// The ground an edit from <paramref name="old"/> to <paramref name="now"/> can change: the corridors of every river that is new, gone or different (both versions of a changed one),
        /// and of every river of a kind whose bank-run setting changed. Empty when nothing the carve reads changed.
        /// </summary>
        public static List<Rect> ChangedRects(RiverSet old, RiverSet now, float maxSideMetres)
        {
            var rects = new List<Rect>();
            var oldById = new Dictionary<string, River>(StringComparer.Ordinal);
            foreach (River r in old.riversArr) oldById[r.Id] = r;
            var nowIds = new HashSet<string>(StringComparer.Ordinal);
            bool riverRun = old.Settings.RiverBankRun != now.Settings.RiverBankRun, streamRun = old.Settings.StreamBankRun != now.Settings.StreamBankRun;
            bool seaMoved = old.SeaLevel != now.SeaLevel;
            foreach (River n in now.riversArr)
            {
                nowIds.Add(n.Id);
                bool kindRun = n.Kind == RiverKind.River ? riverRun : streamRun;
                if (!oldById.TryGetValue(n.Id, out River? o)) { CorridorRects(n, maxSideMetres, rects); continue; }
                if (!kindRun && !seaMoved && SameCarve(o, n)) continue;
                if (kindRun || seaMoved || o.Kind != n.Kind || o.Carves != n.Carves || o.Depth != n.Depth || !o.Carves)
                {
                    CorridorRects(o, maxSideMetres, rects);
                    CorridorRects(n, maxSideMetres, rects);
                    continue;
                }
                // the same kind of river with other points: only the stretch between the first and the last point that differ (plus the segment on each side) can have changed
                int pre = 0, min = Math.Min(o.Points.Length, n.Points.Length);
                while (pre < min && SamePoint(o.Points[pre], n.Points[pre])) pre++;
                int suf = 0;
                while (suf < min - pre && SamePoint(o.Points[o.Points.Length - 1 - suf], n.Points[n.Points.Length - 1 - suf])) suf++;
                CorridorRects(o, pre - 1, o.Points.Length - suf, maxSideMetres, rects);
                CorridorRects(n, pre - 1, n.Points.Length - suf, maxSideMetres, rects);
            }
            foreach (River o in old.riversArr)
                if (!nowIds.Contains(o.Id)) CorridorRects(o, maxSideMetres, rects);
            return rects;
        }

        private static bool SamePoint(RiverPoint p, RiverPoint q) => p.X == q.X && p.Z == q.Z && p.Width == q.Width && (p.BedY == q.BedY || (float.IsNaN(p.BedY) && float.IsNaN(q.BedY)));

        /// <summary>True when two versions of a river carve the ground identically (kind, groove, depth, every point's position, width and bed).</summary>
        public static bool SameCarve(River a, River b)
        {
            if (a.Kind != b.Kind || a.Carves != b.Carves || a.Points.Length != b.Points.Length) return false;
            if (!a.Carves) return true;
            if (a.Depth != b.Depth) return false;
            for (int i = 0; i < a.Points.Length; i++)
            {
                RiverPoint p = a.Points[i], q = b.Points[i];
                if (p.X != q.X || p.Z != q.Z || p.Width != q.Width || p.BedY != q.BedY) return false;
            }
            return true;
        }

        /// <summary>A short description for the log and the tab.</summary>
        public string Describe()
        {
            int rivers = 0, streams = 0, points = 0;
            double km = 0;
            foreach (River r in riversArr)
            {
                if (r.Kind == RiverKind.River) rivers++; else streams++;
                points += r.Points.Length;
                km += r.Length / 1000.0;
            }
            return $"{rivers} river(s), {streams} stream(s), {points} point(s), {km:0.#} km, {segs.Length} carved segment(s) in {cells.Count} grid cell(s)";
        }

        public River? Find(string id)
        {
            foreach (River r in riversArr) if (r.Id == id) return r;
            return null;
        }
    }
}
