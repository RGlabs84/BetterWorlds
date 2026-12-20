// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Generic;
using BetterWorlds.Lakes.Rivers;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>The map's two textures as the painter needs them (rows are Z, columns are X): height in metres, and the forest mask packed as 0xAABBGGRR. The game's textures implement it; the offline harness uses arrays.</summary>
    internal interface IMapPixels
    {
        int Size { get; }
        float PixelSize { get; }
        float GetHeight(int i, int j);
        void SetHeight(int i, int j, float height);
        uint GetMask(int i, int j);
        void SetMask(int i, int j, uint packed);
        /// <summary>A block of heights, row by row (row i0 first), w x h values.</summary>
        float[] GetHeights(int j0, int i0, int w, int h);
    }

    /// <summary>A lake as the map paint needs it.</summary>
    internal readonly struct PaintLake
    {
        public readonly string Id;
        public readonly float X, Z, Level, Depth, Radius, MinX, MinZ, MaxX, MaxZ;
        public PaintLake(string id, float x, float z, float level, float depth, float radius, float minX, float minZ, float maxX, float maxZ)
        { Id = id; X = x; Z = z; Level = level; Depth = depth; Radius = radius; MinX = minX; MinZ = minZ; MaxX = maxX; MaxZ = maxZ; }
    }

    /// <summary>
    /// Paints lakes and rivers into the minimap's height and forest-mask textures (see <see cref="MapWater"/> for why). Pure: every pixel it changes is remembered with its ORIGINAL height and
    /// mask in a sparse dictionary, a repaint puts those back first and paints from the pristine map, so painting twice equals painting once and a drained lake shrinks (Tarn's version
    /// repainted from the already painted texture, found nothing left to flood, and kept a drained lake at its full size on the map).
    /// </summary>
    internal sealed class MapPainter
    {
        public const float Sea = 30f;

        private struct Saved { public float Height; public uint Mask; }
        private readonly Dictionary<long, Saved> painted = new Dictionary<long, Saved>();

        public int PaintedPixels => painted.Count;

        /// <summary>The textures were made again (or loaded): nothing of what was painted is in them any more.</summary>
        public void Forget() => painted.Clear();

        private static long Key(int i, int j) => ((long)i << 32) ^ (uint)j;

        /// <summary>Puts every painted pixel back, then paints the lakes and the rivers. Returns (lakes drawn, rivers drawn, pixels painted).</summary>
        public (int lakes, int rivers, int pixels) Paint(IMapPixels px, IReadOnlyList<PaintLake> lakes, RiverSet rivers)
        {
            // 1. put back what the last paint changed: from here on the textures are the pristine map
            foreach (KeyValuePair<long, Saved> kv in painted)
            {
                int i = (int)(kv.Key >> 32), j = (int)(kv.Key & 0xFFFFFFFFL);
                px.SetHeight(i, j, kv.Value.Height);
                px.SetMask(i, j, kv.Value.Mask);
            }
            painted.Clear();

            int size = px.Size, half = size / 2;
            float pixel = px.PixelSize;
            int Col(float w) => (int)Math.Round((w - pixel / 2f) / pixel + half);
            int lakesShown = 0, riversShown = 0, count = 0;

            // 2. lakes: a flood over the map's own heights from the lake's point, inside its box
            foreach (PaintLake l in lakes)
            {
                int j0 = Math.Max(0, Col(l.MinX) - 2), j1 = Math.Min(size - 1, Col(l.MaxX) + 2);
                int i0 = Math.Max(0, Col(l.MinZ) - 2), i1 = Math.Min(size - 1, Col(l.MaxZ) + 2);
                if (j1 < j0 || i1 < i0) continue;
                int w = j1 - j0 + 1, h = i1 - i0 + 1;
                float[] block = px.GetHeights(j0, i0, w, h);
                int sj = Math.Min(Math.Max(Col(l.X), j0), j1), si = Math.Min(Math.Max(Col(l.Z), i0), i1);
                // the point may sit a pixel off the low ground at this coarse scale
                float best = float.MaxValue;
                for (int di = -2; di <= 2; di++)
                    for (int dj = -2; dj <= 2; dj++)
                    {
                        int i = si + di, j = sj + dj;
                        if (i < i0 || i > i1 || j < j0 || j > j1) continue;
                        float v = block[(i - i0) * w + (j - j0)];
                        if (v < best) { best = v; si = i; sj = j; }
                    }
                var seen = new HashSet<int>();
                var stack = new Stack<int>();
                int n = 0;
                if (!(best < l.Level))
                {
                    // smaller than a map pixel: a lake of 20 m radius or more still gets one
                    if (l.Radius < 20f) continue;
                    PaintPixel(px, si, sj, Sea - Math.Max(1f, l.Depth));
                    n = 1;
                }
                else
                {
                    stack.Push((si - i0) * w + (sj - j0)); seen.Add((si - i0) * w + (sj - j0));
                    while (stack.Count > 0)
                    {
                        int k = stack.Pop();
                        int i = k / w + i0, j = k % w + j0;
                        float depth = Math.Max(1f, l.Level - block[k]);
                        PaintPixel(px, i, j, Sea - depth);
                        n++;
                        Visit(i + 1, j); Visit(i - 1, j); Visit(i, j + 1); Visit(i, j - 1);
                    }
                    void Visit(int a, int b)
                    {
                        if (a < i0 || a > i1 || b < j0 || b > j1) return;
                        int q = (a - i0) * w + (b - j0);
                        if (seen.Contains(q) || !(block[q] < l.Level) || block[q] < Sea) return;
                        seen.Add(q); stack.Push(q);
                    }
                }
                count += n; lakesShown++;
            }

            // 3. rivers and streams: the polyline into the same textures, at least one pixel wide
            if (!rivers.IsEmpty && rivers.Settings.MapRivers)
            {
                foreach (River r in rivers.Rivers)
                {
                    if (!r.Enabled || r.Points.Length < 2) continue;
                    int n = PaintRiver(px, r, size, pixel, half);
                    if (n > 0) { count += n; riversShown++; }
                }
            }
            return (lakesShown, riversShown, count);
        }

        private void PaintPixel(IMapPixels px, int i, int j, float height)
        {
            long key = Key(i, j);
            if (!painted.ContainsKey(key)) painted[key] = new Saved { Height = px.GetHeight(i, j), Mask = px.GetMask(i, j) };
            px.SetHeight(i, j, height);
            px.SetMask(i, j, 0u);
        }

        /// <summary>Draws a river's polyline: every pixel whose centre is within max(half width, half a pixel) of it gets the depth of the channel, unless it is already water.</summary>
        private int PaintRiver(IMapPixels px, River r, int size, float pixel, int half)
        {
            int n = 0;
            float surfaceHeight = (float)(Sea - Math.Max(1.0, r.Depth));
            for (int s = 0; s < r.Points.Length - 1; s++)
            {
                RiverPoint a = r.Points[s], b = r.Points[s + 1];
                double dx = (double)b.X - a.X, dz = (double)b.Z - a.Z;
                double len = Math.Sqrt(dx * dx + dz * dz);
                int steps = Math.Max(1, (int)Math.Ceiling(len / (pixel * 0.5)));
                for (int k = 0; k <= steps; k++)
                {
                    double f = (double)k / steps;
                    double x = a.X + dx * f, z = a.Z + dz * f;
                    double reach = Math.Max((a.Width + (b.Width - a.Width) * f) * 0.5, pixel * 0.5);
                    int rr = (int)Math.Ceiling(reach / pixel);
                    int cj = (int)Math.Round((x - pixel / 2f) / pixel + half), ci = (int)Math.Round((z - pixel / 2f) / pixel + half);
                    for (int di = -rr; di <= rr; di++)
                        for (int dj = -rr; dj <= rr; dj++)
                        {
                            int i = ci + di, j = cj + dj;
                            if (i < 0 || j < 0 || i >= size || j >= size) continue;
                            double wx = (j - half) * pixel + pixel / 2f - x, wz = (i - half) * pixel + pixel / 2f - z;
                            if (wx * wx + wz * wz > reach * reach + pixel * pixel * 0.25) continue;
                            if (painted.ContainsKey(Key(i, j))) continue;           // already water (a lake, another river)
                            if (px.GetHeight(i, j) <= surfaceHeight) continue;       // already as deep (the sea, a channel the map was made from)
                            PaintPixel(px, i, j, surfaceHeight);
                            n++;
                        }
                }
            }
            return n;
        }
    }
}
