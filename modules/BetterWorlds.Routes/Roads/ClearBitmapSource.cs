// Ported from Tarn 0.5.0 Clearing.cs (Raven Iron: NomadicWar and Wubarrk), with permission: the TARNCLR1 mask format and its square-per-pixel clear rule. Reimplemented as a source of the Director's VegetationClear seam.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Routes.Roads;

/// <summary>
/// A Tarn clear mask (<c>&lt;world&gt;.clear</c>, here <c>clearmask.clear</c> in the world's folder): an n x n bit image over +-extent metres in which a set bit keeps the game's trees, rocks and bushes off that
/// square of ground. The file is ASCII <c>TARNCLR1</c>, int32 n, float32 extent (the half side), then n x n bits, row 0 the NORTH edge, numpy <c>packbits</c> order (the high bit of a byte first).
/// Pixel (row, col) is centred at x = (col + 0.5) * 2 extent / n - extent, z = extent - (row + 0.5) * 2 extent / n and clears the square of half side <c>mpx / 2 + 0.25</c> round its centre (Tarn's rule: a quarter metre of
/// overlap so the squares leave no seam), tested strictly inside like the game's own clear areas. Grass is not vegetation: it follows the paint (a paint map), which this does not touch.
/// </summary>
public sealed class ClearBitmapSource : VegetationClearSource
{
    public const string FileName = "clearmask.clear";
    public const int MaxSide = 16384;
    public const long MaxFileBytes = 64L * 1024 * 1024;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("TARNCLR1");

    private readonly byte[] bits;
    private readonly int n;
    private readonly float extent, mpx, half;
    private readonly string name;
    private readonly ConcurrentDictionary<long, bool> zoneCache = new ConcurrentDictionary<long, bool>();
    private int marked = -1;

    private ClearBitmapSource(string name, byte[] bits, int n, float extent)
    {
        this.name = name;
        this.bits = bits;
        this.n = n;
        this.extent = extent;
        mpx = 2f * extent / n;
        half = mpx * 0.5f + 0.25f;
    }

    public override string Name => name;

    /// <summary>Pixels along a side.</summary>
    public int Side => n;

    /// <summary>Half the side of the covered square, in metres.</summary>
    public float Extent => extent;

    /// <summary>Metres per pixel.</summary>
    public float MetresPerPixel => mpx;

    /// <summary>How many pixels are set (counted on first use).</summary>
    public int MarkedPixels
    {
        get
        {
            int m = Volatile.Read(ref marked);
            if (m >= 0) return m;
            long count = 0;
            long total = (long)n * n;
            for (long i = 0; i < total; i++)
                if (Bit(i)) count++;
            Volatile.Write(ref marked, (int)Math.Min(count, int.MaxValue));
            return (int)Math.Min(count, int.MaxValue);
        }
    }

    private bool Bit(long i) => (bits[i >> 3] & (0x80 >> (int)(i & 7))) != 0;

    /// <summary>Reads a mask. Returns null with the reason when the bytes are not a mask this build can use.</summary>
    public static ClearBitmapSource? TryParse(byte[]? data, string sourceName, out string error)
    {
        error = "";
        if (data == null || data.Length < 16) { error = "too short to be a Tarn clear mask"; return null; }
        for (int i = 0; i < Magic.Length; i++)
            if (data[i] != Magic[i]) { error = "not a Tarn clear mask (the file does not start with TARNCLR1)"; return null; }
        int n = BitConverter.ToInt32(data, 8);
        float extent = BitConverter.ToSingle(data, 12);
        if (n < 1 || n > MaxSide) { error = $"the mask is {n} pixels a side; 1 to {MaxSide} are accepted"; return null; }
        if (float.IsNaN(extent) || float.IsInfinity(extent) || extent < 1f || extent > 300000f) { error = $"the mask's extent {extent} m is not usable"; return null; }
        long bitsNeeded = (long)n * n;
        long bytesNeeded = (bitsNeeded + 7) / 8;
        if (data.LongLength - 16 < bytesNeeded) { error = $"the mask needs {bytesNeeded:N0} bytes of bits and has {data.LongLength - 16:N0}"; return null; }
        var bits = new byte[bytesNeeded];
        Buffer.BlockCopy(data, 16, bits, 0, (int)bytesNeeded);
        return new ClearBitmapSource(sourceName, bits, n, extent);
    }

    /// <summary>Builds a mask in memory (tests, converters): <paramref name="marked"/>(row, col) says whether a pixel is set.</summary>
    public static byte[] Write(int n, float extent, Func<int, int, bool> marked)
    {
        long bytes = ((long)n * n + 7) / 8;
        var data = new byte[16 + bytes];
        Buffer.BlockCopy(Magic, 0, data, 0, 8);
        BitConverter.GetBytes(n).CopyTo(data, 8);
        BitConverter.GetBytes(extent).CopyTo(data, 12);
        for (int r = 0; r < n; r++)
            for (int c = 0; c < n; c++)
                if (marked(r, c)) { long i = (long)r * n + c; data[16 + (i >> 3)] |= (byte)(0x80 >> (int)(i & 7)); }
        return data;
    }

    /// <summary>Whether pixel (row, col) is set (row 0 = north).</summary>
    public bool IsMarked(int row, int col) => row >= 0 && col >= 0 && row < n && col < n && Bit((long)row * n + col);

    private static long Key(int zx, int zz) => ((long)zx << 32) ^ (uint)zz;

    public override bool MayCoverZone(int zx, int zz)
    {
        // a zone is (zx * 64 - 32 .. zx * 64 + 32): is any set pixel's square near it? Worked out once per zone.
        long key = Key(zx, zz);
        if (zoneCache.TryGetValue(key, out bool known)) return known;
        double x0 = zx * 64.0 - 32.0 - half, x1 = zx * 64.0 + 32.0 + half, z0 = zz * 64.0 - 32.0 - half, z1 = zz * 64.0 + 32.0 + half;
        bool any = false;
        if (x1 >= -extent && x0 <= extent && z1 >= -extent && z0 <= extent)
        {
            int c0 = Math.Max(0, (int)Math.Floor((x0 + extent) / mpx)), c1 = Math.Min(n - 1, (int)Math.Floor((x1 + extent) / mpx));
            int r0 = Math.Max(0, (int)Math.Floor((extent - z1) / mpx)), r1 = Math.Min(n - 1, (int)Math.Floor((extent - z0) / mpx));
            for (int r = r0; r <= r1 && !any; r++)
                for (int c = c0; c <= c1; c++)
                    if (Bit((long)r * n + c)) { any = true; break; }
        }
        if (zoneCache.Count > 200000) zoneCache.Clear();
        zoneCache[key] = any;
        return any;
    }

    public override bool Covers(float wx, float wz)
    {
        if (wx < -extent - half || wx > extent + half || wz < -extent - half || wz > extent + half) return false;
        int c = (int)Math.Floor((wx + extent) / mpx), r = (int)Math.Floor((extent - wz) / mpx);
        for (int dr = -1; dr <= 1; dr++)
            for (int dc = -1; dc <= 1; dc++)
            {
                int rr = r + dr, cc = c + dc;
                if (rr < 0 || cc < 0 || rr >= n || cc >= n || !Bit((long)rr * n + cc)) continue;
                float cx = (cc + 0.5f) * mpx - extent, cz = extent - (rr + 0.5f) * mpx;
                if (wx > cx - half && wx < cx + half && wz > cz - half && wz < cz + half) return true;
            }
        return false;
    }
}

/// <summary>The loaded world's clear mask: read when the world's files are, registered with the vegetation seam while it exists.</summary>
internal static class ClearMask
{
    private static ClearBitmapSource? current;

    public static ClearBitmapSource? Current => Volatile.Read(ref current);

    public static string Status { get; private set; } = "no clear mask";

    /// <summary>OnWorldConfigLoaded: reads <c>clearmask.clear</c> (the world's folder, or the server's copy on a client). A bad file is reported and ignored.</summary>
    public static void Begin()
    {
        End();
        try
        {
            byte[]? data = WorldConfigStore.ReadBytes(ClearBitmapSource.FileName);
            if (data == null) { Status = "no clear mask"; return; }
            ClearBitmapSource? src = ClearBitmapSource.TryParse(data, "clear mask", out string error);
            if (src == null)
            {
                Status = "clear mask unusable: " + error;
                RoadState.Log?.LogWarning($"[BetterRoutes] {ClearBitmapSource.FileName}: {error}. It is ignored.");
                return;
            }
            Volatile.Write(ref current, src);
            VegetationClear.Register(src);
            Status = $"clear mask: {src.Side} x {src.Side} px over +-{src.Extent:F0} m ({src.MetresPerPixel:F1} m a pixel)";
            RoadState.Log?.LogInfo($"[BetterRoutes] {Status}, {src.MarkedPixels:N0} pixel(s) set.");
        }
        catch (Exception ex)
        {
            Status = "clear mask failed: " + ex.Message;
            RoadState.Log?.LogWarning($"[BetterRoutes] The clear mask could not be loaded: {ex.Message}");
        }
    }

    public static void End()
    {
        ClearBitmapSource? old = Interlocked.Exchange(ref current, null);
        if (old != null) VegetationClear.Unregister(old);
        Status = "no clear mask";
    }
}
