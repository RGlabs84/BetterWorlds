// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Generic;
using System.Threading;
using BetterWorlds.Lakes.Core;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// A lake's shape: the generated ground sampled every 4 m over its box (+12 m), and the flood from its point. Shared by the water builder (which draws the water), the
    /// bed clearing (which keeps vegetation off the bed) and the drain (which measures the rim), so the ground kept clear is exactly the ground under the water.
    ///
    /// Heights come from <c>WorldGenerator.GetHeight</c> with the river carve suppressed, never from loaded terrain, so every machine that generates a zone gets the same
    /// shape. An excavated lake floods the formula of its bowl (<see cref="LakeBowl.Target"/>) instead of the natural ground: the water fills exactly the dug bowl.
    ///
    /// Wet: every cell below the level joined to the point (4-connected). Mask: wet grown by one cell (8-connected), so the surface reaches just under the shore. Ground
    /// below the level that the flood cannot reach stays dry. Unlike Tarn's, the flags are bitsets, and the heights can be released when the lake is not near anyone.
    /// Pure and thread-safe to build (<see cref="Compute"/> runs on a worker); a finished shape is only read.
    /// </summary>
    internal sealed class LakeShape
    {
        public const float Edge = 12f;
        public const int HeightRetry = 3;

        public readonly LakeShapeSpec Spec;
        public readonly long Key;
        public readonly int Step;
        public readonly float X0, Z0;
        public readonly int Nx, Nz;

        /// <summary>The sampled ground; null once released (<see cref="ReleaseHeights"/>).</summary>
        public float[]? H { get; private set; }
        public BitGrid? Wet { get; private set; }
        public BitGrid? Mask { get; private set; }
        public int WetCells { get; private set; }
        /// <summary>The flood reached the edge of the sampled box: the basin is not closed there.</summary>
        public bool TouchedEdge { get; private set; }
        /// <summary>The level the flood was made at (the drain reshapes a lake a metre away from it).</summary>
        public float FloodLevel { get; private set; }
        /// <summary>Set when the flood found no water: the point is dry.</summary>
        public string? Failed { get; private set; }
        /// <summary>The lowest ground under the water (BedMin) and the number of wet samples.</summary>
        public float BedMin { get; private set; } = float.PositiveInfinity;

        /// <summary>The lowest dry cell 4-touching the water: where the lake would spill (wet cell, dry cell, ground height). OutDryI is -1 when there is none.</summary>
        public int OutWetI { get; private set; } = -1;
        public int OutWetJ { get; private set; }
        public int OutDryI { get; private set; } = -1;
        public int OutDryJ { get; private set; }
        public float OutHeight { get; private set; } = float.PositiveInfinity;

        /// <summary>The swim boxes (rectangles of mask cells) and the 64 m water tiles the mask touches, made by the worker so the main thread only builds objects. Null until <see cref="Prepare"/>.</summary>
        public GridRect[]? Boxes { get; private set; }
        public int BoxFactor { get; private set; } = 1;
        public int[]? TileX { get; private set; }
        public int[]? TileZ { get; private set; }

        /// <summary>The most swim boxes one lake gets: every box is a WaterVolume that the game visits twice a frame, so a big irregular lake is coarsened to fit.</summary>
        public const int MaxBoxes = 400;
        public const float TileSize = 64f;

        public bool Done => Wet != null || Failed != null;
        public bool HasHeights => H != null;
        public float AreaM2 => (float)WetCells * Step * Step;
        public float Deepest => WetCells > 0 ? FloodLevel - BedMin : 0f;

        private int[]? rim;

        public LakeShape(LakeShapeSpec spec)
        {
            Spec = spec;
            Key = spec.Key();
            Step = spec.Step <= 0 ? 4 : spec.Step;
            X0 = spec.MinX - Edge;
            Z0 = spec.MinZ - Edge;
            Nx = (int)Math.Ceiling((spec.MaxX + Edge - X0) / Step) + 1;
            Nz = (int)Math.Ceiling((spec.MaxZ + Edge - Z0) / Step) + 1;
            if (Nx < 2) Nx = 2;
            if (Nz < 2) Nz = 2;
        }

        public float Cx(int i) => X0 + i * Step;
        public float Cz(int j) => Z0 + j * Step;
        public long CellCount => (long)Nx * Nz;

        /// <summary>
        /// Samples the ground over the whole box and floods it. <paramref name="natural"/> is the generator's height (river carve suppressed by the caller). Throws
        /// <see cref="OperationCanceledException"/> between rows when cancelled. The result is final: <see cref="Done"/>.
        /// </summary>
        public static LakeShape Compute(LakeShapeSpec spec, Func<float, float, float> natural, CancellationToken ct)
        {
            var s = new LakeShape(spec);
            s.Sample(natural, ct);
            if (s.Flood()) s.Prepare(MaxBoxes, ct);
            return s;
        }

        /// <summary>Fills <see cref="H"/> (also after <see cref="ReleaseHeights"/>).</summary>
        public void Sample(Func<float, float, float> natural, CancellationToken ct)
        {
            var h = new float[(int)CellCount];
            LakeShapeSpec s = Spec;
            float outer = s.Excavated ? LakeBowl.OuterRadius(s.BowlRadius) : 0f;
            for (int j = 0; j < Nz; j++)
            {
                ct.ThrowIfCancellationRequested();
                float z = Cz(j);
                for (int i = 0; i < Nx; i++)
                {
                    float x = Cx(i);
                    float g = natural(x, z);
                    if (s.Excavated)
                    {
                        float dx = x - s.X, dz = z - s.Z;
                        float dist = (float)Math.Sqrt(dx * dx + dz * dz);
                        if (dist < outer) g = LakeBowl.Target(dist, s.BowlRadius, s.BowlLevel, s.BowlDepth, g);
                    }
                    h[j * Nx + i] = g;
                }
            }
            H = h;
        }

        /// <summary>Drops the sampled ground (the bitsets stay); <see cref="Sample"/> brings it back.</summary>
        public void ReleaseHeights() => H = null;

        /// <returns>false when the lake's point is dry (<see cref="Failed"/> says why)</returns>
        public bool Flood()
        {
            float[]? h = H;
            if (h == null) throw new InvalidOperationException("the ground is not sampled");
            LakeShapeSpec s = Spec;
            float level = s.Level;
            FloodLevel = level;
            int si = Clamp((int)Math.Round((s.X - X0) / Step), 0, Nx - 1);
            int sj = Clamp((int)Math.Round((s.Z - Z0) / Step), 0, Nz - 1);
            if (!(h[sj * Nx + si] < level))
            {
                // the point may sit a cell off the deepest ground: take the lowest cell within 12 m
                float best = float.MaxValue; int bi = si, bj = sj;
                for (int dj = -HeightRetry; dj <= HeightRetry; dj++)
                    for (int di = -HeightRetry; di <= HeightRetry; di++)
                    {
                        int i = si + di, j = sj + dj;
                        if (i < 0 || j < 0 || i >= Nx || j >= Nz) continue;
                        if (h[j * Nx + i] < best) { best = h[j * Nx + i]; bi = i; bj = j; }
                    }
                si = bi; sj = bj;
                if (!(best < level))
                {
                    Failed = string.Format(System.Globalization.CultureInfo.InvariantCulture, "its point ({0:0}, {1:0}) is dry: ground {2:0.0} m, level {3:0.0} m", s.X, s.Z, best, level);
                    return false;
                }
            }
            var wet = new BitGrid(Nx, Nz);
            var stack = new Stack<int>();
            int seed = sj * Nx + si;
            stack.Push(seed); wet.Set(seed);
            int count = 0;
            bool touchedEdge = false;
            float bedMin = float.PositiveInfinity;
            while (stack.Count > 0)
            {
                int k = stack.Pop(); count++;
                int i = k % Nx, j = k / Nx;
                if (h[k] < bedMin) bedMin = h[k];
                if (i == 0 || j == 0 || i == Nx - 1 || j == Nz - 1) touchedEdge = true;
                Visit(i + 1, j); Visit(i - 1, j); Visit(i, j + 1); Visit(i, j - 1);
            }
            void Visit(int i, int j)
            {
                if (i < 0 || j < 0 || i >= Nx || j >= Nz) return;
                int k = j * Nx + i;
                if (wet.Get(k) || !(h[k] < level)) return;
                wet.Set(k); stack.Push(k);
            }
            var mask = new BitGrid(Nx, Nz);
            for (int j = 0; j < Nz; j++)
                for (int i = 0; i < Nx; i++)
                {
                    if (!wet[i, j]) continue;
                    for (int dj = -1; dj <= 1; dj++)
                        for (int di = -1; di <= 1; di++)
                        {
                            int a = i + di, b = j + dj;
                            if (a >= 0 && b >= 0 && a < Nx && b < Nz) mask[a, b] = true;
                        }
                }
            // the lowest dry cell touching the water: scanned in Tarn's order (rows, then columns, the four neighbours +x -x +z -z) so ties resolve the same way
            float low = float.MaxValue; int wi = -1, wj = -1, oi = -1, oj = -1;
            for (int j = 0; j < Nz; j++)
                for (int i = 0; i < Nx; i++)
                {
                    if (!wet[i, j]) continue;
                    for (int k = 0; k < 4; k++)
                    {
                        int a = i + (k == 0 ? 1 : k == 1 ? -1 : 0), b = j + (k == 2 ? 1 : k == 3 ? -1 : 0);
                        if (a < 0 || b < 0 || a >= Nx || b >= Nz || wet[a, b]) continue;
                        float hh = h[b * Nx + a];
                        if (hh < low) { low = hh; wi = i; wj = j; oi = a; oj = b; }
                    }
                }
            WetCells = count;
            TouchedEdge = touchedEdge;
            FloodLevel = level;
            BedMin = bedMin;
            Mask = mask;
            OutWetI = wi; OutWetJ = wj; OutDryI = oi; OutDryJ = oj; OutHeight = low;
            Wet = wet;                  // last: Done reads it
            return true;
        }

        /// <summary>Works out the 64 m tiles the mask touches (zone grid: tile k spans k * 64 +- 32) and the swim box rectangles. Needs only the mask.</summary>
        public void Prepare(int maxBoxes, CancellationToken ct)
        {
            BitGrid? mask = Mask;
            if (mask == null) return;
            var seen = new HashSet<long>();
            var xs = new List<int>();
            var zs = new List<int>();
            for (int j = 0; j < Nz; j++)
            {
                if ((j & 63) == 0) ct.ThrowIfCancellationRequested();
                int tz = (int)Math.Floor((Cz(j) + TileSize / 2f) / TileSize);
                int lastTx = int.MinValue;
                for (int i = 0; i < Nx; i++)
                {
                    if (!mask[i, j]) continue;
                    int tx = (int)Math.Floor((Cx(i) + TileSize / 2f) / TileSize);
                    if (tx == lastTx) continue;
                    lastTx = tx;
                    if (seen.Add(((long)tx << 32) ^ (uint)tz)) { xs.Add(tx); zs.Add(tz); }
                }
            }
            TileX = xs.ToArray();
            TileZ = zs.ToArray();
            Boxes = BoxRectangles(maxBoxes, out int factor).ToArray();
            BoxFactor = factor;
        }

        private static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);

        /// <summary>
        /// Inside the bed the clearing keeps free: within <paramref name="pad"/> of a wet cell's centre on both axes, strictly, as vanilla's square test is. The clear areas
        /// cover exactly the union of those per-cell squares, so this is the same ground.
        /// </summary>
        public bool InBed(float x, float z, float pad)
        {
            BitGrid? wet = Wet;
            if (wet == null) return false;
            int i0 = Math.Max(0, (int)Math.Floor((x - pad - X0) / Step)), i1 = Math.Min(Nx - 1, (int)Math.Ceiling((x + pad - X0) / Step));
            int j0 = Math.Max(0, (int)Math.Floor((z - pad - Z0) / Step)), j1 = Math.Min(Nz - 1, (int)Math.Ceiling((z + pad - Z0) / Step));
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                    if (wet[i, j] && Math.Abs(x - Cx(i)) < pad && Math.Abs(z - Cz(j)) < pad) return true;
            return false;
        }

        /// <summary>
        /// True when a cell of the water's mask (the wet cells grown by one cell: the surface the player sees) lies within <paramref name="radius"/> metres of the point; exact on cell centres. For a footprint
        /// that must keep off the water. False before the shape is done, or for a lake whose point is dry.
        /// </summary>
        public bool MaskWithin(float x, float z, float radius)
        {
            BitGrid? mask = Mask;
            if (mask == null || !(radius >= 0f)) return false;
            int i0 = Math.Max(0, (int)Math.Floor((x - radius - X0) / Step)), i1 = Math.Min(Nx - 1, (int)Math.Ceiling((x + radius - X0) / Step));
            int j0 = Math.Max(0, (int)Math.Floor((z - radius - Z0) / Step)), j1 = Math.Min(Nz - 1, (int)Math.Ceiling((z + radius - Z0) / Step));
            double r2 = (double)radius * radius;
            for (int j = j0; j <= j1; j++)
            {
                double dz = Cz(j) - (double)z;
                for (int i = i0; i <= i1; i++)
                {
                    if (!mask[i, j]) continue;
                    double dx = Cx(i) - (double)x;
                    if (dx * dx + dz * dz <= r2) return true;
                }
            }
            return false;
        }

        public bool InMask(float x, float z)
        {
            BitGrid? mask = Mask;
            if (mask == null) return false;
            int i = (int)Math.Round((x - X0) / Step), j = (int)Math.Round((z - Z0) / Step);
            return i >= 0 && j >= 0 && i < Nx && j < Nz && mask[i, j];
        }

        public bool IsWet(float x, float z)
        {
            BitGrid? wet = Wet;
            if (wet == null) return false;
            int i = (int)Math.Round((x - X0) / Step), j = (int)Math.Round((z - Z0) / Step);
            return i >= 0 && j >= 0 && i < Nx && j < Nz && wet[i, j];
        }

        /// <summary>The ground at a sample cell nearest to the point, or NaN when released or outside.</summary>
        public float GroundAt(float x, float z)
        {
            float[]? h = H;
            if (h == null) return float.NaN;
            int i = (int)Math.Round((x - X0) / Step), j = (int)Math.Round((z - Z0) / Step);
            return i >= 0 && j >= 0 && i < Nx && j < Nz ? h[j * Nx + i] : float.NaN;
        }

        /// <summary>The dry cells 4-touching the water: where a lake can be cut open (cell indices j * Nx + i).</summary>
        public int[] Rim
        {
            get
            {
                int[]? r = rim;
                if (r != null) return r;
                BitGrid? wet = Wet;
                var list = new List<int>();
                if (wet != null)
                    for (int j = 0; j < Nz; j++)
                        for (int i = 0; i < Nx; i++)
                        {
                            if (wet[i, j]) continue;
                            if ((i > 0 && wet[i - 1, j]) || (i < Nx - 1 && wet[i + 1, j]) || (j > 0 && wet[i, j - 1]) || (j < Nz - 1 && wet[i, j + 1])) list.Add(j * Nx + i);
                        }
                return rim = list.ToArray();
            }
        }

        /// <summary>The mask as rectangles for the swim boxes. When there would be more than <paramref name="maxBoxes"/>, the mask is coarsened (a coarse cell is set when any fine cell is) until it fits; <paramref name="factor"/> says by how much.</summary>
        public List<GridRect> BoxRectangles(int maxBoxes, out int factor)
        {
            factor = 1;
            BitGrid? mask = Mask;
            if (mask == null) return new List<GridRect>();
            List<GridRect> rects = mask.Rectangles();
            if (rects.Count <= maxBoxes) return rects;
            foreach (int f in new[] { 2, 3, 4, 6, 8, 12, 16 })
            {
                BitGrid coarse = mask.Coarsen(f);
                List<GridRect> cr = coarse.Rectangles();
                factor = f;
                if (cr.Count > maxBoxes && f != 16) continue;
                var fine = new List<GridRect>(cr.Count);
                foreach (GridRect r in cr)
                {
                    int x0 = r.X * f, y0 = r.Y * f, x1 = Math.Min(Nx, r.XMax * f), y1 = Math.Min(Nz, r.YMax * f);
                    fine.Add(new GridRect(x0, y0, x1 - x0, y1 - y0));
                }
                return fine;
            }
            return rects;
        }

        /// <summary>The lowest ground in a rectangle of cells (needs the heights).</summary>
        public float LowestIn(GridRect r, out float meanDepth)
        {
            meanDepth = 0f;
            float[]? h = H;
            if (h == null) return float.NaN;
            float lowest = float.MaxValue, sum = 0f; int n = 0;
            for (int j = r.Y; j < r.YMax; j++)
                for (int i = r.X; i < r.XMax; i++)
                {
                    float g = h[j * Nx + i];
                    if (g < lowest) lowest = g;
                    sum += Math.Max(0f, FloodLevel - g); n++;
                }
            meanDepth = n > 0 ? sum / n : 0f;
            return lowest;
        }

        /// <summary>One line for the Studio tab and the log: "wet 41,000 m2, deepest 9.2 m, closed".</summary>
        public string Describe()
        {
            if (Failed != null) return "no water: " + Failed;
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, "wet {0:N0} m2, deepest {1:0.0} m, {2}", AreaM2, Deepest,
                TouchedEdge ? "open at the box edge: the level is above the spill" : "closed");
        }

        /// <summary>The bytes this shape holds (for the log and the memory test).</summary>
        public long ByteSize => (Wet?.ByteSize ?? 0) + (Mask?.ByteSize ?? 0) + (H != null ? (long)H.Length * 4 : 0) + (rim != null ? (long)rim.Length * 4 : 0);
    }
}
