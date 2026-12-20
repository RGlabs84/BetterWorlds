// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.IO;
using System.IO.Compression;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// A PNG read a row at a time from the file's bytes, never whole in memory: what makes a 16251 px map cost its tiles (or its flat array) and a few rows, where a whole decode holds the scanlines AND the
/// output beside them (1.1 GB for a 16-bit grey picture of that size). Rows come in file order, the NORTH row first; <see cref="Reset"/> starts again.
/// Every colour type and bit depth PNG has is read: 1/2/4/8/16-bit grey, grey and alpha, RGB, RGBA and palette (1 to 8 bits). Adam7 interlaced pictures cannot be streamed (their rows are not in order);
/// they are decoded whole when that fits in <c>interlacedLimit</c> bytes and refused with a message otherwise.
/// The pixels each converter gives are the ones ImageSharp gave Better Continents 10 for the same picture (checked pixel for pixel by the offline tests): grey of any depth scales to the full range, colour
/// becomes grey by the BT.709 luminance of its 16-bit components, 16-bit colour becomes 8-bit by ImageSharp's rounding. A tRNS colour key (not a palette's) is not applied.
/// Pure managed code; no Unity. Not thread safe: one reader, one thread.
/// </summary>
public sealed class PngRowReader : IDisposable
{
    /// <summary>The most memory a whole decode of an interlaced picture may hold (the inflated passes plus the rebuilt rows): the bound the old BetterLands decoder had.</summary>
    public const long DefaultInterlacedLimit = 400L * 1024 * 1024;

    /// <summary>The widest row accepted, in bytes (a hostile header could ask for gigabytes of row buffer): 512 Ki pixels of 64-bit colour.</summary>
    public const long MaxRowBytes = 4L << 20;

    private static readonly int[] PassX0 = { 0, 4, 0, 2, 0, 1, 0 };
    private static readonly int[] PassY0 = { 0, 0, 4, 0, 2, 0, 1 };
    private static readonly int[] PassDx = { 8, 8, 4, 4, 2, 2, 1 };
    private static readonly int[] PassDy = { 8, 8, 8, 4, 4, 2, 2 };

    private readonly byte[] file;
    private readonly int rowBytes, bpp, depth, colorType;
    private readonly uint[]? paletteRgba;
    private readonly ushort[]? paletteGrey;

    private Stream? inflate;
    // The row just read, unfiltered (its first byte is the filter's), and the one being read.
    private byte[] last, next;
    // An interlaced picture, rebuilt whole: height rows of (rowBytes + 1) bytes (a zero in front, as `last` has it).
    private readonly byte[]? image;

    public PngHeader Header { get; }
    public int Width => Header.Width;
    public int Height => Header.Height;
    /// <summary>How many rows have been read (the index of the next row, counted from the north).</summary>
    public int RowsRead { get; private set; }

    private PngRowReader(byte[] file, PngHeader header, byte[]? image)
    {
        this.file = file;
        Header = header;
        this.image = image;
        rowBytes = (int)header.RowBytes;
        depth = header.BitDepth;
        colorType = header.ColorType;
        bpp = Math.Max(1, header.BitsPerPixel / 8);
        last = new byte[rowBytes + 1];
        next = new byte[rowBytes + 1];
        if (colorType == 3)
        {
            byte[] plte = header.Palette!;
            int entries = plte.Length / 3;
            int colours = 1 << depth;
            paletteRgba = new uint[colours];
            paletteGrey = new ushort[colours];
            byte[]? trns = header.Transparency;
            for (int i = 0; i < colours; i++)
            {
                // An index past the palette's last colour is that colour (its alpha too), as ImageSharp has it.
                int e = i < entries ? i : entries - 1;
                byte r = plte[3 * e], g = plte[3 * e + 1], b = plte[3 * e + 2];
                byte a = trns != null && e < trns.Length ? trns[e] : (byte)255;
                paletteRgba[i] = (uint)(r | g << 8 | b << 16 | a << 24);
                paletteGrey[i] = Luminance16(r * 257, g * 257, b * 257);
            }
        }
    }

    /// <summary>Opens a PNG file for row reading; false with the reason when it cannot (not a PNG, damaged, too wide, an interlaced picture too large to rebuild).</summary>
    public static bool TryOpen(byte[] file, out PngRowReader? reader, out string? problem, long interlacedLimit = DefaultInterlacedLimit)
    {
        try
        {
            reader = Open(file, interlacedLimit);
            problem = null;
            return true;
        }
        catch (PngRowsException e)
        {
            reader = null;
            problem = e.Message;
            return false;
        }
    }

    /// <summary>Opens a PNG file for row reading; throws <see cref="PngRowsException"/> as <see cref="TryOpen"/> says.</summary>
    public static PngRowReader Open(byte[] file, long interlacedLimit = DefaultInterlacedLimit) => Open(file, PngHeader.Read(file), interlacedLimit);

    /// <summary>The same for a file whose header was read already (so the CRC of every chunk is not computed twice).</summary>
    public static PngRowReader Open(byte[] file, PngHeader header, long interlacedLimit = DefaultInterlacedLimit)
    {
        if (header.RowBytes + 1 > MaxRowBytes)
            throw new PngRowsException($"a row of {header.Width} px of {header.Describe()} is {header.RowBytes:N0} bytes, more than a map picture can have");
        IdatStream.CheckZlibHeader(file, header);
        byte[]? image = null;
        if (header.Interlaced)
            image = Deinterlace(file, header, interlacedLimit);
        return new PngRowReader(file, header, image);
    }

    // ---- reading -------------------------------------------------------------------------------------------------------------------------

    /// <summary>Starts again at the north row (the stream is inflated again from its start).</summary>
    public void Reset()
    {
        inflate?.Dispose();
        inflate = null;
        RowsRead = 0;
    }

    /// <summary>Reads the next row into <c>last</c>, unfiltered.</summary>
    private void NextRow()
    {
        if (RowsRead >= Header.Height)
            throw new PngRowsException("there are no more rows");
        if (image != null)
        {
            Buffer.BlockCopy(image, (int)((long)RowsRead * (rowBytes + 1)), last, 0, rowBytes + 1);
            RowsRead++;
            return;
        }
        if (inflate == null)
            inflate = new DeflateStream(new IdatStream(file, Header, 2), CompressionMode.Decompress);
        // Before the first row there is no row above: all zero.
        if (RowsRead == 0)
            Array.Clear(last, 0, last.Length);
        Fill(inflate, next, RowsRead);
        Unfilter(next, last, next[0], bpp, rowBytes);
        byte[] t = last; last = next; next = t;
        RowsRead++;
    }

    private static void Fill(Stream stream, byte[] row, int index)
    {
        int got = 0;
        try
        {
            while (got < row.Length)
            {
                int n = stream.Read(row, got, row.Length - got);
                if (n <= 0)
                    throw new PngRowsException($"the picture's data ends early (row {index} of the picture is missing)");
                got += n;
            }
        }
        catch (Exception e) when (e is InvalidDataException || e is IOException || e is InvalidOperationException || e is NotSupportedException)
        {
            // The runtime's own inflater says so in its own way (the game's Mono is not .NET's).
            throw new PngRowsException("the picture's data is damaged: " + e.Message);
        }
    }

    /// <summary>Skips the next row (its data is still inflated and unfiltered: each row depends on the one above).</summary>
    public void SkipRow() => NextRow();

    /// <summary>
    /// Skips the next row and says whether its unfiltered bytes are all zero. For a grey, grey and alpha, RGB or RGBA picture that is a row of black, transparent pixels, which is how a pin map is
    /// mostly made; the caller can then skip converting it. A palette picture's zero is its first colour, so for one this is always false.
    /// </summary>
    public bool SkipRowIsZero()
    {
        NextRow();
        if (colorType == 3) return false;
        byte[] r = last;
        int i = 1, end = rowBytes + 1;
        for (; i + 8 <= end; i += 8)
            if (BitConverter.ToUInt64(r, i) != 0UL) return false;
        for (; i < end; i++)
            if (r[i] != 0) return false;
        return true;
    }

    // The filters of PNG: each byte is stored as its difference from a prediction (a: the pixel to the left, b: the one above, c: the one above that).
    private static void Unfilter(byte[] row, byte[] above, int filter, int bpp, int count)
    {
        switch (filter)
        {
            case 0:
                break;
            case 1:
                for (int i = 1 + bpp; i <= count; i++)
                    row[i] += row[i - bpp];
                break;
            case 2:
                for (int i = 1; i <= count; i++)
                    row[i] += above[i];
                break;
            case 3:
                for (int i = 1; i <= count; i++)
                    row[i] += (byte)(((i > bpp ? row[i - bpp] : 0) + above[i]) >> 1);
                break;
            case 4:
                for (int i = 1; i <= count; i++)
                {
                    int a = i > bpp ? row[i - bpp] : 0, b = above[i], c = i > bpp ? above[i - bpp] : 0;
                    int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    row[i] += (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
                }
                break;
            default:
                throw new PngRowsException($"the picture uses filter {filter}, which PNG does not have");
        }
    }

    // ---- converters: the next row as ... -------------------------------------------------------------------------------------------------

    /// <summary>
    /// ImageSharp's <c>ColorNumerics.Get16BitBT709Luminance</c>: the grey of a colour whose components are 16-bit.
    /// </summary>
    internal static ushort Luminance16(int r, int g, int b) => (ushort)((r * .2126F) + (g * .7152F) + (b * .0722F) + 0.5F);

    /// <summary>ImageSharp's 16-bit to 8-bit component conversion.</summary>
    internal static byte Down16(int component) => (byte)(((component * 255) + 32895) >> 16);

    /// <summary>
    /// Reads the next row as 16-bit grey (the file's own value for 16-bit grey, <c>v * 257</c> for 8-bit, the full range for 1/2/4-bit; colour and palette pictures by the BT.709 luminance; alpha is ignored).
    /// <paramref name="dst"/> gets <see cref="Width"/> values from <paramref name="offset"/>.
    /// </summary>
    public void ReadGrey16(ushort[] dst, int offset)
    {
        NextRow();
        int w = Header.Width;
        if (offset < 0 || dst.Length - offset < w) throw new ArgumentException("destination too small");
        byte[] r = last;
        switch (colorType)
        {
            case 0:
                if (depth == 16) for (int x = 0; x < w; x++) dst[offset + x] = (ushort)(r[2 * x + 1] << 8 | r[2 * x + 2]);
                else if (depth == 8) for (int x = 0; x < w; x++) dst[offset + x] = (ushort)(r[x + 1] * 257);
                else
                {
                    int mask = (1 << depth) - 1, perByte = 8 / depth;
                    for (int x = 0; x < w; x++)
                    {
                        int v = (r[1 + x / perByte] >> (8 - depth * (x % perByte + 1))) & mask;
                        dst[offset + x] = (ushort)(v * 255 / mask * 257);
                    }
                }
                break;
            case 4:
                if (depth == 16) for (int x = 0; x < w; x++) dst[offset + x] = (ushort)(r[4 * x + 1] << 8 | r[4 * x + 2]);
                else for (int x = 0; x < w; x++) dst[offset + x] = (ushort)(r[2 * x + 1] * 257);
                break;
            case 2:
                if (depth == 16) for (int x = 0; x < w; x++) dst[offset + x] = Luminance16(r[6 * x + 1] << 8 | r[6 * x + 2], r[6 * x + 3] << 8 | r[6 * x + 4], r[6 * x + 5] << 8 | r[6 * x + 6]);
                else for (int x = 0; x < w; x++) dst[offset + x] = Luminance16(r[3 * x + 1] * 257, r[3 * x + 2] * 257, r[3 * x + 3] * 257);
                break;
            case 6:
                if (depth == 16) for (int x = 0; x < w; x++) dst[offset + x] = Luminance16(r[8 * x + 1] << 8 | r[8 * x + 2], r[8 * x + 3] << 8 | r[8 * x + 4], r[8 * x + 5] << 8 | r[8 * x + 6]);
                else for (int x = 0; x < w; x++) dst[offset + x] = Luminance16(r[4 * x + 1] * 257, r[4 * x + 2] * 257, r[4 * x + 3] * 257);
                break;
            default:
                {
                    ushort[] table = paletteGrey!;
                    int mask = (1 << depth) - 1, perByte = 8 / depth;
                    for (int x = 0; x < w; x++)
                        dst[offset + x] = table[(r[1 + x / perByte] >> (8 - depth * (x % perByte + 1))) & mask];
                    break;
                }
        }
    }

    /// <summary>
    /// Reads the next row's alpha as 16-bit values (ImageSharp's <c>La32</c> alpha: the file's own value for 16-bit grey + alpha and RGBA, <c>a * 257</c> for 8-bit, a palette's tRNS alpha; 65535, opaque,
    /// for a picture without an alpha channel). <paramref name="dst"/> gets <see cref="Width"/> values from <paramref name="offset"/>.
    /// </summary>
    public void ReadAlpha16(ushort[] dst, int offset)
    {
        NextRow();
        int w = Header.Width;
        if (offset < 0 || dst.Length - offset < w) throw new ArgumentException("destination too small");
        byte[] r = last;
        switch (colorType)
        {
            case 4:
                if (depth == 16) for (int x = 0; x < w; x++) dst[offset + x] = (ushort)(r[4 * x + 3] << 8 | r[4 * x + 4]);
                else for (int x = 0; x < w; x++) dst[offset + x] = (ushort)(r[2 * x + 2] * 257);
                break;
            case 6:
                if (depth == 16) for (int x = 0; x < w; x++) dst[offset + x] = (ushort)(r[8 * x + 7] << 8 | r[8 * x + 8]);
                else for (int x = 0; x < w; x++) dst[offset + x] = (ushort)(r[4 * x + 4] * 257);
                break;
            case 3:
                {
                    uint[] table = paletteRgba!;
                    int mask = (1 << depth) - 1, perByte = 8 / depth;
                    for (int x = 0; x < w; x++)
                        dst[offset + x] = (ushort)((table[(r[1 + x / perByte] >> (8 - depth * (x % perByte + 1))) & mask] >> 24) * 257);
                    break;
                }
            default:
                for (int x = 0; x < w; x++) dst[offset + x] = 65535;
                break;
        }
    }

    /// <summary>
    /// Reads the next row of an 8-bit grey picture as it is (fine heights: the byte is a signed offset). Any other kind of picture is refused with a <see cref="PngRowsException"/>
    /// (check <see cref="PngHeader.IsGrey8"/> first).
    /// </summary>
    public void ReadGrey8(byte[] dst, int offset)
    {
        if (!(colorType == 0 && depth == 8)) throw new PngRowsException($"the picture is {Header.Describe()}, not 8-bit grey");
        NextRow();
        int w = Header.Width;
        if (offset < 0 || dst.Length - offset < w) throw new ArgumentException("destination too small");
        Buffer.BlockCopy(last, 1, dst, offset, w);
    }

    /// <summary>
    /// Reads the next row as 8-bit RGBA (four bytes a pixel: R, G, B, A). Grey becomes R = G = B, alpha 255 where the picture has none; 16-bit components are rounded to 8 bits as ImageSharp does; a palette's
    /// own tRNS alpha is kept.
    /// </summary>
    public void ReadRgba8(byte[] dst, int offset)
    {
        NextRow();
        ConvertHeldRowToRgba8(dst, offset);
    }

    /// <summary>Converts the row the last read or skip left in the reader (so <see cref="SkipRowIsZero"/> and then this reads a row once).</summary>
    public void ConvertHeldRowToRgba8(byte[] dst, int offset)
    {
        if (RowsRead == 0) throw new InvalidOperationException("no row has been read");
        int w = Header.Width;
        if (offset < 0 || (long)dst.Length - offset < 4L * w) throw new ArgumentException("destination too small");
        byte[] r = last;
        int o = offset;
        switch (colorType)
        {
            case 0:
                if (depth == 16) for (int x = 0; x < w; x++, o += 4) { byte v = Down16(r[2 * x + 1] << 8 | r[2 * x + 2]); dst[o] = v; dst[o + 1] = v; dst[o + 2] = v; dst[o + 3] = 255; }
                else if (depth == 8) for (int x = 0; x < w; x++, o += 4) { byte v = r[x + 1]; dst[o] = v; dst[o + 1] = v; dst[o + 2] = v; dst[o + 3] = 255; }
                else
                {
                    int mask = (1 << depth) - 1, perByte = 8 / depth;
                    for (int x = 0; x < w; x++, o += 4)
                    {
                        byte v = (byte)(((r[1 + x / perByte] >> (8 - depth * (x % perByte + 1))) & mask) * 255 / mask);
                        dst[o] = v; dst[o + 1] = v; dst[o + 2] = v; dst[o + 3] = 255;
                    }
                }
                break;
            case 4:
                if (depth == 16) for (int x = 0; x < w; x++, o += 4) { byte v = Down16(r[4 * x + 1] << 8 | r[4 * x + 2]); dst[o] = v; dst[o + 1] = v; dst[o + 2] = v; dst[o + 3] = Down16(r[4 * x + 3] << 8 | r[4 * x + 4]); }
                else for (int x = 0; x < w; x++, o += 4) { byte v = r[2 * x + 1]; dst[o] = v; dst[o + 1] = v; dst[o + 2] = v; dst[o + 3] = r[2 * x + 2]; }
                break;
            case 2:
                if (depth == 16) for (int x = 0; x < w; x++, o += 4) { dst[o] = Down16(r[6 * x + 1] << 8 | r[6 * x + 2]); dst[o + 1] = Down16(r[6 * x + 3] << 8 | r[6 * x + 4]); dst[o + 2] = Down16(r[6 * x + 5] << 8 | r[6 * x + 6]); dst[o + 3] = 255; }
                else for (int x = 0; x < w; x++, o += 4) { dst[o] = r[3 * x + 1]; dst[o + 1] = r[3 * x + 2]; dst[o + 2] = r[3 * x + 3]; dst[o + 3] = 255; }
                break;
            case 6:
                if (depth == 16) for (int x = 0; x < w; x++, o += 4) { dst[o] = Down16(r[8 * x + 1] << 8 | r[8 * x + 2]); dst[o + 1] = Down16(r[8 * x + 3] << 8 | r[8 * x + 4]); dst[o + 2] = Down16(r[8 * x + 5] << 8 | r[8 * x + 6]); dst[o + 3] = Down16(r[8 * x + 7] << 8 | r[8 * x + 8]); }
                else Buffer.BlockCopy(r, 1, dst, offset, 4 * w);
                break;
            default:
                {
                    uint[] table = paletteRgba!;
                    int mask = (1 << depth) - 1, perByte = 8 / depth;
                    for (int x = 0; x < w; x++, o += 4)
                    {
                        uint c = table[(r[1 + x / perByte] >> (8 - depth * (x % perByte + 1))) & mask];
                        dst[o] = (byte)c; dst[o + 1] = (byte)(c >> 8); dst[o + 2] = (byte)(c >> 16); dst[o + 3] = (byte)(c >> 24);
                    }
                    break;
                }
        }
    }

    public void Dispose()
    {
        inflate?.Dispose();
        inflate = null;
    }

    // ---- interlaced pictures: rebuilt whole ------------------------------------------------------------------------------------------------

    private static byte[] Deinterlace(byte[] file, PngHeader h, long limit)
    {
        int width = h.Width, height = h.Height, bitsPerPixel = h.BitsPerPixel;
        int rowBytes = (int)h.RowBytes;
        int bpp = Math.Max(1, bitsPerPixel / 8);
        long expected = 0;
        for (int pass = 0; pass < 7; pass++)
        {
            int pw = (width - PassX0[pass] + PassDx[pass] - 1) / PassDx[pass];
            int ph = (height - PassY0[pass] + PassDy[pass] - 1) / PassDy[pass];
            if (pw <= 0 || ph <= 0) continue;
            expected += (long)ph * (1 + (((long)pw * bitsPerPixel + 7) >> 3));
        }
        long imageBytes = (long)height * (rowBytes + 1);
        long need = expected + imageBytes + h.IdatBytes;
        if (expected > int.MaxValue - 64 || imageBytes > int.MaxValue - 64 || need > limit)
            throw new PngRowsException($"it is an interlaced (Adam7) picture of {width} x {height} px {h.Describe()}, which is read whole and would need {need / (1024 * 1024)} MB (the limit is {limit / (1024 * 1024)} MB): save it without interlacing");
        // A header that claims far more than the data can hold is not a PNG (a deflate stream cannot expand more than 1032 to 1).
        if (expected > h.IdatBytes * 1032 + 16 * 1024)
            throw new PngRowsException($"its header claims {width} x {height} px but it carries only {h.IdatBytes} bytes of image data");

        var raw = new byte[expected];
        using (var inflate = new DeflateStream(new IdatStream(file, h, 2), CompressionMode.Decompress))
        {
            int total = 0;
            try
            {
                while (total < expected)
                {
                    int n = inflate.Read(raw, total, (int)(expected - total));
                    if (n <= 0) throw new PngRowsException($"the picture's data is truncated ({total} of {expected} bytes)");
                    total += n;
                }
            }
            catch (Exception e) when (e is InvalidDataException || e is IOException || e is InvalidOperationException || e is NotSupportedException)
            {
                throw new PngRowsException("the picture's data is damaged: " + e.Message);
            }
        }

        var image = new byte[imageBytes];
        var above = new byte[rowBytes + 1];
        var row = new byte[rowBytes + 1];
        int pos = 0;
        for (int pass = 0; pass < 7; pass++)
        {
            int pw = (width - PassX0[pass] + PassDx[pass] - 1) / PassDx[pass];
            int ph = (height - PassY0[pass] + PassDy[pass] - 1) / PassDy[pass];
            if (pw <= 0 || ph <= 0) continue;
            int passBytes = (int)(((long)pw * bitsPerPixel + 7) >> 3);
            Array.Clear(above, 0, above.Length);
            for (int r = 0; r < ph; r++)
            {
                Buffer.BlockCopy(raw, pos, row, 0, passBytes + 1);
                pos += passBytes + 1;
                Unfilter(row, above, row[0], bpp, passBytes);
                int y = PassY0[pass] + r * PassDy[pass];
                long dstRow = (long)y * (rowBytes + 1) + 1;
                for (int i = 0; i < pw; i++)
                {
                    int x = PassX0[pass] + i * PassDx[pass];
                    if (bitsPerPixel >= 8)
                        Buffer.BlockCopy(row, 1 + i * bpp, image, (int)(dstRow + (long)x * bpp), bpp);
                    else
                    {
                        int srcBit = i * bitsPerPixel, dstBit = x * bitsPerPixel;
                        int mask = (1 << bitsPerPixel) - 1;
                        int v = (row[1 + (srcBit >> 3)] >> (8 - bitsPerPixel - (srcBit & 7))) & mask;
                        image[dstRow + (dstBit >> 3)] |= (byte)(v << (8 - bitsPerPixel - (dstBit & 7)));
                    }
                }
                byte[] t = above; above = row; row = t;
            }
        }
        return image;
    }

    // ---- the IDAT chunks as one stream -----------------------------------------------------------------------------------------------------

    /// <summary>The IDAT chunks' data one after the other as one stream, from <c>start</c> bytes in (zlib's two header bytes are skipped; a preset dictionary is refused by <see cref="PngHeader"/>'s caller).</summary>
    private sealed class IdatStream : Stream
    {
        private readonly byte[] file;
        private readonly PngHeader header;
        private int chunk, offset;

        internal IdatStream(byte[] file, PngHeader header, int start)
        {
            this.file = file;
            this.header = header;
            CheckZlibHeader(file, header);
            while (start > 0 && chunk < header.IdatAt.Count)
            {
                int skip = Math.Min(start, header.IdatLength[chunk] - offset);
                offset += skip;
                start -= skip;
                if (offset >= header.IdatLength[chunk]) { chunk++; offset = 0; }
            }
        }

        /// <summary>The zlib header: deflate with a window of at most 32 KB, a valid check value, no preset dictionary.</summary>
        internal static void CheckZlibHeader(byte[] file, PngHeader header)
        {
            if (header.IdatLength[0] < 2) throw new PngRowsException("the image data is too short");
            int cmf = file[header.IdatAt[0]], flg = file[header.IdatAt[0] + 1];
            if ((cmf & 0x0F) != 8 || (cmf >> 4) > 7 || ((cmf << 8) | flg) % 31 != 0) throw new PngRowsException("the image data has a bad zlib header");
            if ((flg & 0x20) != 0) throw new PngRowsException("the image data uses a zlib preset dictionary, which PNG does not allow");
        }

        public override int Read(byte[] buffer, int at, int count)
        {
            int total = 0;
            while (count > 0 && chunk < header.IdatAt.Count)
            {
                int start = header.IdatAt[chunk], length = header.IdatLength[chunk];
                int n = Math.Min(count, length - offset);
                Buffer.BlockCopy(file, start + offset, buffer, at, n);
                offset += n;
                at += n;
                count -= n;
                total += n;
                if (offset >= length) { chunk++; offset = 0; }
            }
            return total;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
