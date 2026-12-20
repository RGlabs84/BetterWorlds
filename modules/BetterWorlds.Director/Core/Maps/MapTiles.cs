// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// A map's pixels as compressed tiles of 128 x 128, held in memory only (nothing is saved or sent: a tiled map reads exactly the values a flat one does, so the setting is per machine). A tile whose pixels
/// all hold the same value (open sea, the canvas around a painted area) is kept as that one value and costs nothing. Each other tile is compressed with Deflate after whichever transform makes it smallest:
/// none, its bytes split into planes, or the residuals of the median predictor (LOCO-I's, from the pixels to the left, above and above-left), which suits heights.
/// Rows are in FILE order (row 0 = the north). One value of 8 or 16 bits per pixel.
/// </summary>
internal sealed class TileBlock
{
    internal const int Shift = 7;
    internal const int Side = 1 << Shift;
    internal const int Mask = Side - 1;
    internal const int Pixels = Side * Side;
    /// <summary>The largest side a block may declare (far beyond the 16384 px that is read).</summary>
    internal const int MaxSize = 1 << 16;

    /// <summary>How a tile is stored.</summary>
    internal const byte Uniform = 0, Raw = 1, Planes = 2, Median = 3;

    internal readonly int Size;
    internal readonly int Bytes;
    internal readonly int Tiles;
    /// <summary>Every tile's payload, one after the other.</summary>
    internal readonly byte[] Data;
    private readonly byte[] modes;
    private readonly int[] offsets;
    private readonly int[] lengths;

    private TileBlock(byte[] data, int size, int bytes, byte[] modes, int[] offsets, int[] lengths)
    {
        Data = data;
        Size = size;
        Bytes = bytes;
        Tiles = TilesFor(size);
        this.modes = modes;
        this.offsets = offsets;
        this.lengths = lengths;
    }

    internal static int TilesFor(int size) => (size + Mask) >> Shift;
    internal int Count => Tiles * Tiles;
    internal bool IsUniform(int t) => modes[t] == Uniform;
    /// <summary>The pixels of tile column (or row) i: a full tile's 128, fewer for the last.</summary>
    internal int Extent(int i) => Math.Min(Side, Size - (i << Shift));
    /// <summary>The compressed size of tile t (0 for a uniform one).</summary>
    internal int StoredLength(int t) => modes[t] == Uniform ? 0 : lengths[t];
    /// <summary>How many tiles are stored in each way (tests and the Utilities tab).</summary>
    internal int CountOf(byte mode)
    {
        int n = 0;
        for (int t = 0; t < modes.Length; t++) if (modes[t] == mode) n++;
        return n;
    }

    internal ushort UniformValue(int t)
    {
        int at = offsets[t];
        return Bytes == 2 ? (ushort)(Data[at] | Data[at + 1] << 8) : Data[at];
    }

    /// <summary>Decodes tile t into <paramref name="values"/> (index <c>(y &lt;&lt; Shift) + x</c>). Only the tile's own extent is written.</summary>
    internal void Decode(int t, ushort[] values)
    {
        int w = Extent(t % Tiles), h = Extent(t / Tiles);
        byte mode = modes[t];
        if (mode == Uniform)
        {
            ushort v = UniformValue(t);
            for (int y = 0; y < h; y++)
                for (int i = y << Shift, end = i + w; i < end; i++)
                    values[i] = v;
            return;
        }
        Scratch scratch = Scratch.Get();
        int count = w * h * Bytes;
        Inflate(Data, offsets[t], lengths[t], scratch.Raw, count);
        if (mode == Raw)
        {
            FromRaw(scratch.Raw, values, w, h, Bytes);
            return;
        }
        FromPlanes(scratch.Raw, values, w, h, Bytes);
        if (mode == Median)
            UndoMedian(values, w, h, Bytes);
    }

    // ---- writing -------------------------------------------------------------------------------------------------------------------------

    /// <summary>Reads rows y0 to y0 + rows - 1 of a map (file rows) into band: the value at column x of row r goes to <c>band[r * size + x]</c>.</summary>
    internal delegate void BandReader(int y0, int rows, ushort[] band);

    /// <summary>
    /// Encodes a map read a band of 128 rows at a time, north first (each band's tiles in parallel). <paramref name="median"/>: whether the median predictor may be tried (values that are amounts, not categories).
    /// </summary>
    internal static TileBlock Encode(int size, int bytes, bool median, BandReader read)
    {
        if (size < 1 || size > MaxSize) throw new ArgumentOutOfRangeException(nameof(size), $"a map of {size} pixels across");
        if (bytes != 1 && bytes != 2) throw new ArgumentOutOfRangeException(nameof(bytes));
        int tiles = TilesFor(size);
        var modes = new byte[tiles * tiles];
        var payloads = new byte[tiles * tiles][];
        var band = new ushort[Side * size];
        for (int ty = 0; ty < tiles; ty++)
        {
            int y0 = ty << Shift, rows = Math.Min(Side, size - y0);
            read(y0, rows, band);
            int first = ty * tiles;
            // (the band is shared and read only; each tile writes its own slots)
            Parallel.For(0, tiles, tx =>
            {
                int x0 = tx << Shift;
                payloads[first + tx] = EncodeTile(band, size, x0, Math.Min(Side, size - x0), rows, bytes, median, out modes[first + tx]);
            });
        }
        return Assemble(size, bytes, modes, payloads);
    }

    private static TileBlock Assemble(int size, int bytes, byte[] modes, byte[][] payloads)
    {
        // The block's exact length first, so it is written once into an array of its own.
        long length = 0;
        for (int t = 0; t < modes.Length; t++) length += payloads[t].Length;
        if (length > int.MaxValue) throw new InvalidOperationException($"a map of {size} pixels across is {length:N0} bytes of tiles, more than a block can hold");
        var data = new byte[length];
        var offsets = new int[modes.Length];
        var lengths = new int[modes.Length];
        int at = 0;
        for (int t = 0; t < modes.Length; t++)
        {
            offsets[t] = at;
            lengths[t] = payloads[t].Length;
            Buffer.BlockCopy(payloads[t], 0, data, at, payloads[t].Length);
            at += payloads[t].Length;
            payloads[t] = null!;
        }
        return new TileBlock(data, size, bytes, modes, offsets, lengths);
    }

    private static byte[] EncodeTile(ushort[] band, int size, int x0, int w, int h, int bytes, bool median, out byte mode)
    {
        Scratch scratch = Scratch.Get();
        ushort[] values = scratch.Values;
        for (int y = 0; y < h; y++)
            Array.Copy(band, y * size + x0, values, y << Shift, w);

        if (AllSame(values, w, h))
        {
            mode = Uniform;
            var value = new byte[bytes];
            ushort v = values[0];
            value[0] = (byte)v;
            if (bytes == 2) value[1] = (byte)(v >> 8);
            return value;
        }

        // The smallest of the transforms tried; the first of equals. Each is compressed into one of two streams the thread keeps (the better stays, the other is written over), and only the winner is
        // copied out: a 16384 px map is 16384 tiles, and a stream and an array for each of three tries were two gigabytes of garbage.
        mode = Raw;
        MemoryStream best = scratch.First;
        MemoryStream other = scratch.Second;
        int bestLength = Deflate(scratch.Raw, ToRaw(values, scratch.Raw, w, h, bytes), best);
        if (bytes > 1)
        {
            int planesLength = Deflate(scratch.Raw, ToPlanes(values, scratch.Raw, w, h, bytes), other);
            if (planesLength < bestLength)
            {
                MemoryStream t = best; best = other; other = t;
                bestLength = planesLength;
                mode = Planes;
            }
        }
        if (median)
        {
            ushort[] residuals = scratch.Residuals;
            ApplyMedian(values, residuals, w, h, bytes);
            int predictedLength = Deflate(scratch.Raw, ToPlanes(residuals, scratch.Raw, w, h, bytes), other);
            if (predictedLength < bestLength)
            {
                MemoryStream t = best; best = other; other = t;
                bestLength = predictedLength;
                mode = Median;
            }
        }
        var result = new byte[bestLength];
        Buffer.BlockCopy(best.GetBuffer(), 0, result, 0, bestLength);
        return result;
    }

    /// <summary>Whether every pixel of a tile (w by h) holds the same value.</summary>
    internal static bool AllSame(ushort[] values, int w, int h)
    {
        ushort first = values[0];
        for (int y = 0; y < h; y++)
            for (int i = y << Shift, end = i + w; i < end; i++)
                if (values[i] != first) return false;
        return true;
    }

    // Pixel by pixel, each value low byte first.
    private static int ToRaw(ushort[] values, byte[] raw, int w, int h, int bytes)
    {
        int n = 0;
        for (int y = 0; y < h; y++)
            for (int i = y << Shift, end = i + w; i < end; i++)
            {
                ushort v = values[i];
                raw[n++] = (byte)v;
                if (bytes == 2) raw[n++] = (byte)(v >> 8);
            }
        return n;
    }

    private static void FromRaw(byte[] raw, ushort[] values, int w, int h, int bytes)
    {
        int n = 0;
        for (int y = 0; y < h; y++)
            for (int i = y << Shift, end = i + w; i < end; i++)
            {
                int v = raw[n++];
                if (bytes == 2) v |= raw[n++] << 8;
                values[i] = (ushort)v;
            }
    }

    // All low bytes, then all high bytes.
    private static int ToPlanes(ushort[] values, byte[] raw, int w, int h, int bytes)
    {
        int n = 0;
        for (int b = 0; b < bytes; b++)
        {
            int shift = b * 8;
            for (int y = 0; y < h; y++)
                for (int i = y << Shift, end = i + w; i < end; i++)
                    raw[n++] = (byte)(values[i] >> shift);
        }
        return n;
    }

    private static void FromPlanes(byte[] raw, ushort[] values, int w, int h, int bytes)
    {
        int n = 0;
        for (int y = 0; y < h; y++)
            for (int i = y << Shift, end = i + w; i < end; i++)
                values[i] = raw[n++];
        if (bytes == 2)
            for (int y = 0; y < h; y++)
                for (int i = y << Shift, end = i + w; i < end; i++)
                    values[i] |= (ushort)(raw[n++] << 8);
    }

    // The median predictor: from the pixel before (a), the one in the row above (b) and the one before that (c), c past both picks the nearer edge, else a + b - c; the first row predicts from a,
    // the first column from b.
    private static int Predict(ushort[] values, int i, int x, int y)
    {
        if (y == 0) return x == 0 ? 0 : values[i - 1];
        if (x == 0) return values[i - Side];
        int a = values[i - 1], b = values[i - Side], c = values[i - Side - 1];
        int max = a > b ? a : b, min = a > b ? b : a;
        return c >= max ? min : c <= min ? max : a + b - c;
    }

    // The residuals of the values, zigzagged so that small differences either way are small numbers: in 16 or 8 bits as the values are.
    private static void ApplyMedian(ushort[] values, ushort[] residuals, int w, int h, int bytes)
    {
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y << Shift) + x;
                int d = values[i] - Predict(values, i, x, y);
                residuals[i] = bytes == 2
                    ? (ushort)(((short)d << 1) ^ ((short)d >> 15))
                    : (ushort)(byte)(((sbyte)d << 1) ^ ((sbyte)d >> 7));
            }
    }

    // Back from the residuals, in place, in the order the predictor needs.
    private static void UndoMedian(ushort[] values, int w, int h, int bytes)
    {
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y << Shift) + x;
                int z = values[i];
                int d = (z >> 1) ^ -(z & 1);
                int v = Predict(values, i, x, y) + d;
                values[i] = bytes == 2 ? (ushort)v : (byte)v;
            }
    }

    // raw[0 .. count) compressed into `into` (emptied first); how long the result is.
    private static int Deflate(byte[] raw, int count, MemoryStream into)
    {
        into.SetLength(0);
        using (var deflate = new DeflateStream(into, CompressionMode.Compress, true))
            deflate.Write(raw, 0, count);
        return (int)into.Length;
    }

    private static void Inflate(byte[] data, int offset, int length, byte[] into, int count)
    {
        using (var inflate = new DeflateStream(new MemoryStream(data, offset, length, false), CompressionMode.Decompress))
        {
            int read = 0;
            while (read < count)
            {
                int n = inflate.Read(into, read, count - read);
                if (n <= 0) throw new InvalidDataException("a map tile ends early");
                read += n;
            }
        }
    }

    // Each thread's working buffers, big enough for a tile of 16-bit values.
    private sealed class Scratch
    {
        [ThreadStatic] private static Scratch? current;
        internal readonly ushort[] Values = new ushort[Pixels];
        internal readonly ushort[] Residuals = new ushort[Pixels];
        internal readonly byte[] Raw = new byte[2 * Pixels];
        // The compressed bytes of the tries of EncodeTile.
        internal readonly MemoryStream First = new MemoryStream(), Second = new MemoryStream();
        internal static Scratch Get() => current ??= new Scratch();
    }
}

/// <summary>
/// The tiles of one map, read through the tile they fall in. A tiled grid decodes a tile when it is first read, and <see cref="TileCache"/> may drop it again (it is then decoded again when read again);
/// a uniform tile is a single value and stays.
/// </summary>
internal abstract class TileGrid
{
    internal const int Shift = TileBlock.Shift;
    internal const int Mask = TileBlock.Mask;

    internal readonly TileBlock Block;
    internal readonly int Size;
    protected readonly int Tiles;
    internal int Count => Tiles * Tiles;
    // Set when a tile is read; TileCache clears it and drops a decoded tile that stayed unread since (second chance).
    protected readonly byte[] Used;
    // This grid's share of TileCache's budget: its entry there, once it has decoded a tile.
    internal TileCache.Account? Account;

    protected TileGrid(TileBlock block)
    {
        Block = block;
        Size = block.Size;
        Tiles = block.Tiles;
        Used = new byte[Count];
    }

    /// <summary>The memory one decoded tile takes.</summary>
    internal abstract long TileBytes { get; }
    /// <summary>TileCache: whether tile t is decoded (and not uniform), and dropping it.</summary>
    internal abstract bool IsDecoded(int t);
    internal abstract bool Drop(int t);

    /// <summary>Clears tile t's read mark; whether it was set.</summary>
    internal bool TakeUsed(int t)
    {
        if (Used[t] == 0) return false;
        Used[t] = 0;
        return true;
    }

    /// <summary>How many of the tiles are decoded now, uniform ones aside (tests and the Utilities tab).</summary>
    internal int DecodedTiles()
    {
        int n = 0;
        for (int t = 0; t < Count; t++) if (IsDecoded(t)) n++;
        return n;
    }

    /// <summary>Drops every decoded tile; they are decoded again if read.</summary>
    internal void DropAll()
    {
        for (int t = 0; t < Count; t++)
            if (Drop(t)) TileCache.Removed(this);
    }
}

internal abstract class TileGrid<T> : TileGrid where T : struct
{
    // Each tile: TileBlock.Pixels values, index (y << Shift) | x; or, for a uniform tile, its one value, which index & (length - 1) reads whatever the index.
    private readonly T[]?[] decoded;
    private int failures;

    protected TileGrid(TileBlock block) : base(block) => decoded = new T[]?[block.Count];

    /// <summary>A tile from its values (as <see cref="TileBlock.Decode"/> writes them). values is a working buffer: the tile copies what it keeps.</summary>
    protected abstract T[] FromValues(ushort[] values);
    protected abstract T FromUniform(ushort value);

    // Each thread's buffer for a tile's values.
    [ThreadStatic] private static ushort[]? buffer;
    private static ushort[] Buffer() => buffer ??= new ushort[TileBlock.Pixels];

    internal T[] Tile(int t)
    {
        T[]? tile = decoded[t] ?? Load(t);
        if (Used[t] == 0) Used[t] = 1;
        return tile;
    }

    internal T Get(int x, int y)
    {
        T[] tile = Tile((y >> Shift) * Tiles + (x >> Shift));
        return tile[(((y & Mask) << Shift) | (x & Mask)) & (tile.Length - 1)];
    }

    /// <summary>Row y of the map into <paramref name="into"/> from <paramref name="offset"/>, tile by tile.</summary>
    internal void CopyRow(int y, T[] into, int offset)
    {
        int ty = y >> Shift, row = (y & Mask) << Shift;
        for (int tx = 0; tx < Tiles; tx++)
        {
            T[] tile = Tile(ty * Tiles + tx);
            int x0 = tx << Shift, w = Math.Min(TileBlock.Side, Size - x0);
            if (tile.Length == 1)
                for (int x = 0; x < w; x++) into[offset + x0 + x] = tile[0];
            else
                Array.Copy(tile, row, into, offset + x0, w);
        }
    }

    /// <summary>The four pixels a bilinear sample reads: (x0, y0), (x1, y0), (x0, y1), (x1, y1), with x1 and y1 at most one past.</summary>
    internal void Quad(int x0, int x1, int y0, int y1, out T v00, out T v10, out T v01, out T v11)
    {
        int tx = x0 >> Shift, ty = y0 >> Shift;
        if (x1 >> Shift == tx && y1 >> Shift == ty)
        {
            T[] tile = Tile(ty * Tiles + tx);
            int m = tile.Length - 1;
            int r0 = (y0 & Mask) << Shift, r1 = (y1 & Mask) << Shift, c0 = x0 & Mask, c1 = x1 & Mask;
            v00 = tile[(r0 | c0) & m];
            v10 = tile[(r0 | c1) & m];
            v01 = tile[(r1 | c0) & m];
            v11 = tile[(r1 | c1) & m];
            return;
        }
        v00 = Get(x0, y0);
        v10 = Get(x1, y0);
        v01 = Get(x0, y1);
        v11 = Get(x1, y1);
    }

    private T[] Load(int t)
    {
        T[] tile;
        bool counted = false;
        if (Block.IsUniform(t))
        {
            tile = new[] { FromUniform(Block.UniformValue(t)) };
        }
        else
        {
            try
            {
                ushort[] values = Buffer();
                Block.Decode(t, values);
                tile = FromValues(values);
                counted = true;
            }
            catch (Exception e)
            {
                // Cannot happen to a block this code made; should it, the tile reads as 0 instead of throwing inside the game's terrain builder.
                if (Interlocked.Increment(ref failures) == 1)
                    MapLog.ErrorOnce("tile-decode", $"[Maps] A map tile could not be decoded ({e.Message}); it reads as 0.");
                tile = new[] { FromUniform(0) };
            }
        }
        T[]? prior = Interlocked.CompareExchange(ref decoded[t], tile, null);
        if (prior != null) return prior;
        if (counted) TileCache.Added(this);
        return tile;
    }

    internal override bool IsDecoded(int t) => decoded[t] is { Length: > 1 };

    internal override bool Drop(int t)
    {
        T[]? tile = decoded[t];
        return tile is { Length: > 1 } && Interlocked.CompareExchange(ref decoded[t], null, tile) == tile;
    }
}

/// <summary>16-bit values (heights, forest, heat), read as they were stored.</summary>
internal sealed class TileGrid16 : TileGrid<ushort>
{
    internal TileGrid16(TileBlock block) : base(block) { }
    internal override long TileBytes => 2L * TileBlock.Pixels;
    protected override ushort[] FromValues(ushort[] values)
    {
        var tile = new ushort[TileBlock.Pixels];
        Array.Copy(values, tile, tile.Length);
        return tile;
    }
    protected override ushort FromUniform(ushort value) => value;
}

/// <summary>8-bit values (a biome's id, an alt plane, fine heights).</summary>
internal sealed class TileGrid8 : TileGrid<byte>
{
    internal TileGrid8(TileBlock block) : base(block) { }
    internal override long TileBytes => TileBlock.Pixels;
    protected override byte[] FromValues(ushort[] values)
    {
        var tile = new byte[TileBlock.Pixels];
        for (int i = 0; i < tile.Length; i++) tile[i] = (byte)values[i];
        return tile;
    }
    protected override byte FromUniform(ushort value) => (byte)value;
}

/// <summary>
/// The decoded tiles of every tiled map together, under one budget (<see cref="MapsSettings.MapMemoryBytes"/>): past it, tiles that were not read since the last sweep are dropped (second chance), and decoded
/// again when read again.
/// </summary>
internal static class TileCache
{
    /// <summary>For tests: a budget that replaces the setting.</summary>
    internal static long? Override { get; set; }
    internal static long Budget => Override ?? MapsSettings.MapMemoryBytes;
    private static long resident;
    internal static long Resident => Interlocked.Read(ref resident);

    internal sealed class Account
    {
        internal long Bytes;
    }

    private sealed class Entry
    {
        internal readonly WeakReference<TileGrid> Grid;
        internal readonly Account Account;
        internal Entry(TileGrid grid, Account account) { Grid = new WeakReference<TileGrid>(grid); Account = account; }
    }

    private static readonly List<Entry> entries = new List<Entry>();
    private static readonly object gate = new object();
    private static int hand, tileHand;

    internal static void Added(TileGrid grid)
    {
        Account? account = grid.Account;
        if (account == null)
        {
            lock (gate)
            {
                account = grid.Account;
                if (account == null)
                {
                    account = new Account();
                    entries.Add(new Entry(grid, account));
                    grid.Account = account;
                }
            }
        }
        Interlocked.Add(ref account.Bytes, grid.TileBytes);
        long budget = Budget;
        long now = Interlocked.Add(ref resident, grid.TileBytes);
        if (now > budget)
            Trim(wait: now > budget + (budget >> 2));
    }

    internal static void Removed(TileGrid grid)
    {
        if (grid.Account is { } account)
            Interlocked.Add(ref account.Bytes, -grid.TileBytes);
        Interlocked.Add(ref resident, -grid.TileBytes);
    }

    /// <summary>Forgets every map (a new world): the tiles of grids that are gone went with them already.</summary>
    internal static void ForgetAll()
    {
        lock (gate)
        {
            foreach (Entry e in entries)
                Interlocked.Add(ref resident, -Interlocked.Exchange(ref e.Account.Bytes, 0));
            entries.Clear();
            hand = 0;
            tileHand = 0;
        }
    }

    // Down to seven eighths of the budget, so a sweep is not needed again at once. One thread sweeps and the others go on, unless the tiles are already a quarter past the budget: then a thread waits its turn
    // to sweep, which keeps a flood of reads (or a sweeping thread the system set aside) from running far past it.
    private static void Trim(bool wait)
    {
        if (wait) Monitor.Enter(gate);
        else if (!Monitor.TryEnter(gate)) return;
        try
        {
            long target = Budget - (Budget >> 3);
            // Maps no longer in use first: their tiles went with them.
            for (int i = entries.Count - 1; i >= 0; i--)
                if (!entries[i].Grid.TryGetTarget(out _))
                {
                    Interlocked.Add(ref resident, -Interlocked.Exchange(ref entries[i].Account.Bytes, 0));
                    entries.RemoveAt(i);
                    if (hand > i) hand--;
                    else if (hand == i) tileHand = 0;
                }
            // Two full turns of the clock clear every read mark and then drop what stayed unread; should reads keep marking them faster than that, a third turn drops tiles whatever their marks
            // (a reader keeps the tile it holds).
            int visits = 0, marked = 2 * entries.Count + 2, limit = 3 * entries.Count + 3;
            while (Resident > target && entries.Count > 0 && visits++ < limit)
            {
                bool force = visits > marked;
                if (hand >= entries.Count)
                {
                    hand = 0;
                    tileHand = 0;
                }
                Entry entry = entries[hand];
                if (!entry.Grid.TryGetTarget(out TileGrid? grid))
                {
                    Interlocked.Add(ref resident, -Interlocked.Exchange(ref entry.Account.Bytes, 0));
                    entries.RemoveAt(hand);
                    tileHand = 0;
                    continue;
                }
                int count = grid.Count;
                while (tileHand < count && Resident > target)
                {
                    int t = tileHand++;
                    if (!grid.IsDecoded(t) || (grid.TakeUsed(t) && !force)) continue;
                    if (grid.Drop(t)) Removed(grid);
                }
                if (tileHand >= count)
                {
                    tileHand = 0;
                    hand++;
                }
            }
        }
        finally
        {
            Monitor.Exit(gate);
        }
    }
}
