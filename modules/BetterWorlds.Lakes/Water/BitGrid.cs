using System;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>A rectangle of grid cells: (X, Y) is the first cell, W x H cells (a RectInt without the Unity dependency, so the shape code runs in the offline harness).</summary>
    internal readonly struct GridRect
    {
        public readonly int X, Y, W, H;
        public GridRect(int x, int y, int w, int h) { X = x; Y = y; W = w; H = h; }
        public int XMax => X + W;
        public int YMax => Y + H;
        public override string ToString() => $"({X},{Y}) {W}x{H}";
    }

    /// <summary>
    /// A grid of bits, 1 bit a cell (a 357,000-cell lake keeps two of them in about 90 KB, where Tarn kept a bool[] pair and the heights for the session).
    /// Not thread-safe for writing; a finished grid is only read.
    /// </summary>
    internal sealed class BitGrid
    {
        public readonly int Nx, Nz;
        private readonly ulong[] bits;

        public BitGrid(int nx, int nz)
        {
            Nx = nx; Nz = nz;
            bits = new ulong[(int)(((long)nx * nz + 63) / 64)];
        }

        public bool this[int i, int j]
        {
            get { long k = (long)j * Nx + i; return (bits[(int)(k >> 6)] & (1UL << (int)(k & 63))) != 0UL; }
            set
            {
                long k = (long)j * Nx + i;
                if (value) bits[(int)(k >> 6)] |= 1UL << (int)(k & 63);
                else bits[(int)(k >> 6)] &= ~(1UL << (int)(k & 63));
            }
        }

        public bool Get(int k) => (bits[k >> 6] & (1UL << (k & 63))) != 0UL;
        public void Set(int k) => bits[k >> 6] |= 1UL << (k & 63);

        public bool InRange(int i, int j) => i >= 0 && j >= 0 && i < Nx && j < Nz;

        public int Count()
        {
            int n = 0;
            for (int w = 0; w < bits.Length; w++) n += PopCount(bits[w]);
            return n;
        }

        private static int PopCount(ulong v)
        {
            v -= (v >> 1) & 0x5555555555555555UL;
            v = (v & 0x3333333333333333UL) + ((v >> 2) & 0x3333333333333333UL);
            v = (v + (v >> 4)) & 0x0F0F0F0F0F0F0F0FUL;
            return (int)((v * 0x0101010101010101UL) >> 56);
        }

        public int ByteSize => bits.Length * 8;

        public BitGrid Clone()
        {
            var c = new BitGrid(Nx, Nz);
            Array.Copy(bits, c.bits, bits.Length);
            return c;
        }

        /// <summary>
        /// The set cells as rectangles: runs along each row, a run extended down while the rows below hold exactly it (Tarn's LakeBuilder.Rectangles, kept as it was).
        /// Covers the set exactly, no overlap, nothing outside.
        /// </summary>
        public System.Collections.Generic.List<GridRect> Rectangles()
        {
            var used = new BitGrid(Nx, Nz);
            var list = new System.Collections.Generic.List<GridRect>();
            for (int j = 0; j < Nz; j++)
                for (int i = 0; i < Nx; i++)
                {
                    if (!this[i, j] || used[i, j]) continue;
                    int i1 = i;
                    while (i1 < Nx && this[i1, j] && !used[i1, j]) i1++;
                    int j1 = j + 1;
                    for (; j1 < Nz; j1++)
                    {
                        bool full = true;
                        for (int a = i; a < i1 && full; a++) full = this[a, j1] && !used[a, j1];
                        if (!full) break;
                    }
                    for (int b = j; b < j1; b++)
                        for (int a = i; a < i1; a++) used[a, b] = true;
                    list.Add(new GridRect(i, j, i1 - i, j1 - j));
                }
            return list;
        }

        /// <summary>This grid at 1/factor the resolution: a coarse cell is set when ANY of its factor x factor fine cells is.</summary>
        public BitGrid Coarsen(int factor)
        {
            int cx = (Nx + factor - 1) / factor, cz = (Nz + factor - 1) / factor;
            var c = new BitGrid(cx, cz);
            for (int j = 0; j < Nz; j++)
                for (int i = 0; i < Nx; i++)
                    if (this[i, j]) c[i / factor, j / factor] = true;
            return c;
        }
    }
}
