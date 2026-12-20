using System;
using System.IO;
using System.IO.Compression;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// Decoded PNG pixels, top row first. Samples are 8 or 16 bit (16-bit is big-endian, as in the file); packed 1/2/4-bit
/// greyscale is expanded to 8 bit and palette images are expanded to RGB, so consumers only ever see 8/16-bit samples.
/// </summary>
internal sealed class PngImage
{
    public int Width;
    public int Height;
    /// <summary>1 = grey, 2 = grey + alpha, 3 = RGB, 4 = RGBA.</summary>
    public int Channels;
    /// <summary>8 or 16.</summary>
    public int BitsPerSample;
    public byte[] Data = Array.Empty<byte>();

    public int BytesPerSample => BitsPerSample == 16 ? 2 : 1;

    /// <summary>Sample value scaled to 0..65535 (8-bit samples are multiplied by 257).</summary>
    public int Sample16(int x, int y, int channel)
    {
        int idx = ((y * Width + x) * Channels + channel) * BytesPerSample;
        return BitsPerSample == 16 ? (Data[idx] << 8) | Data[idx + 1] : Data[idx] * 257;
    }

    /// <summary>The first channel (grey, or red for colour images) as 0..65535. Alpha is ignored.</summary>
    public ushort[] ToGray16()
    {
        var result = new ushort[(long)Width * Height];
        int stride = Channels * BytesPerSample;
        int i = 0;
        if (BitsPerSample == 16)
        {
            for (int p = 0; p < result.Length; p++, i += stride)
                result[p] = (ushort)((Data[i] << 8) | Data[i + 1]);
        }
        else
        {
            for (int p = 0; p < result.Length; p++, i += stride)
                result[p] = (ushort)(Data[i] * 257);
        }
        return result;
    }

    /// <summary>RGB triplets as 8-bit (16-bit samples keep their high byte). Grey images are replicated into R, G and B.</summary>
    public byte[] ToRgb8()
    {
        var result = new byte[(long)Width * Height * 3];
        int bps = BytesPerSample;
        int stride = Channels * bps;
        int o = 0, i = 0;
        for (int p = 0; p < Width * Height; p++, i += stride)
        {
            if (Channels >= 3)
            {
                result[o++] = Data[i];
                result[o++] = Data[i + bps];
                result[o++] = Data[i + 2 * bps];
            }
            else
            {
                byte g = Data[i];
                result[o++] = g;
                result[o++] = g;
                result[o++] = g;
            }
        }
        return result;
    }
}

/// <summary>
/// Small, allocation-bounded PNG decoder (pure managed; no Unity). Exists because Unity's ImageConversion.LoadImage reduces
/// 16-bit PNGs to 8 bit, which turns a 16-bit heightmap into terraces. Supports every standard colour type and bit depth,
/// all five scanline filters and Adam7 interlacing. Ancillary chunks (gAMA, sRGB, iCCP, tRNS...) are ignored on purpose: the
/// values in a heightmap or biomemap are data, not colours.
/// </summary>
internal static class PngDecoder
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

    /// <summary>
    /// Upper bound on the memory one decode may hold at its peak: the inflated scanlines + the output image + the joined IDAT data.
    /// (8192 x 8192 RGB is ~403 MB and fits; 16384 x 16384 16-bit grey is ~1.1 GB and does not.) Checked BEFORE anything big is allocated,
    /// so a hostile header cannot make us allocate gigabytes just to find out the data is not there.
    /// </summary>
    public const long MaxDecodedBytes = 400L * 1024 * 1024;

    /// <summary>
    /// Deflate cannot expand data by more than 1032:1, so an image whose scanlines would inflate to more than this many bytes per
    /// compressed byte (plus a little slack for the headers) is a decompression bomb or a corrupt header.
    /// </summary>
    public const long MaxInflateRatio = 1032;
    private const long InflateSlackBytes = 16 * 1024;

    private static readonly int[] PassX0 = { 0, 4, 0, 2, 0, 1, 0 };
    private static readonly int[] PassY0 = { 0, 0, 4, 0, 2, 0, 1 };
    private static readonly int[] PassDx = { 8, 8, 4, 4, 2, 2, 1 };
    private static readonly int[] PassDy = { 8, 8, 8, 4, 4, 2, 2 };

    public static PngImage Decode(byte[] png)
    {
        if (png == null || png.Length < 8 + 25) throw new InvalidDataException("not a PNG (file too short)");
        for (int i = 0; i < 8; i++)
            if (png[i] != Signature[i]) throw new InvalidDataException("not a PNG (bad signature)");

        int width = 0, height = 0, bitDepth = 0, colorType = -1, interlace = 0;
        bool haveHeader = false;
        byte[]? palette = null;
        var idat = new MemoryStream(Math.Max(1024, png.Length));

        int pos = 8;
        while (pos + 12 <= png.Length)
        {
            uint len = ReadU32(png, pos);
            if (len > int.MaxValue || pos + 12L + len > png.Length) throw new InvalidDataException("truncated PNG chunk");
            int dataPos = pos + 8;
            string type = new string(new[] { (char)png[pos + 4], (char)png[pos + 5], (char)png[pos + 6], (char)png[pos + 7] });
            if (type == "IHDR")
            {
                if (len != 13) throw new InvalidDataException("bad IHDR");
                uint w = ReadU32(png, dataPos), h = ReadU32(png, dataPos + 4);
                if (w == 0 || h == 0 || w > int.MaxValue || h > int.MaxValue) throw new InvalidDataException("bad PNG size");
                width = (int)w;
                height = (int)h;
                bitDepth = png[dataPos + 8];
                colorType = png[dataPos + 9];
                if (png[dataPos + 10] != 0 || png[dataPos + 11] != 0) throw new InvalidDataException("unsupported PNG compression/filter method");
                interlace = png[dataPos + 12];
                haveHeader = true;
            }
            else if (type == "PLTE")
            {
                palette = new byte[len];
                Buffer.BlockCopy(png, dataPos, palette, 0, (int)len);
            }
            else if (type == "IDAT")
            {
                idat.Write(png, dataPos, (int)len);
            }
            else if (type == "IEND")
            {
                break;
            }
            pos += 12 + (int)len;
        }

        if (!haveHeader) throw new InvalidDataException("PNG has no IHDR");
        if (interlace != 0 && interlace != 1) throw new InvalidDataException("unsupported PNG interlace method");
        // Every pixel costs at least one output byte, so more pixels than the byte cap can never be decoded; checking it here also keeps the
        // size arithmetic below far from long overflow (width and height can each be up to 2^31 - 1 in a hostile header).
        if ((long)width * height > MaxDecodedBytes) throw new InvalidDataException($"PNG too large ({width}x{height})");

        int channelsIn;
        switch (colorType)
        {
            case 0: channelsIn = 1; if (bitDepth != 1 && bitDepth != 2 && bitDepth != 4 && bitDepth != 8 && bitDepth != 16) throw new InvalidDataException("bad bit depth"); break;
            case 2: channelsIn = 3; if (bitDepth != 8 && bitDepth != 16) throw new InvalidDataException("bad bit depth"); break;
            case 3: channelsIn = 1; if (bitDepth != 1 && bitDepth != 2 && bitDepth != 4 && bitDepth != 8) throw new InvalidDataException("bad bit depth"); break;
            case 4: channelsIn = 2; if (bitDepth != 8 && bitDepth != 16) throw new InvalidDataException("bad bit depth"); break;
            case 6: channelsIn = 4; if (bitDepth != 8 && bitDepth != 16) throw new InvalidDataException("bad bit depth"); break;
            default: throw new InvalidDataException("unsupported PNG colour type " + colorType);
        }
        if (colorType == 3 && (palette == null || palette.Length < 3)) throw new InvalidDataException("palette PNG without PLTE");

        int bitsPerPixel = channelsIn * bitDepth;
        int bpp = Math.Max(1, bitsPerPixel / 8);

        // Expected size of the inflated stream.
        long expected = 0;
        if (interlace == 0)
        {
            expected = (long)height * (1 + (((long)width * bitsPerPixel + 7) >> 3));
        }
        else
        {
            for (int pass = 0; pass < 7; pass++)
            {
                int pw = (width - PassX0[pass] + PassDx[pass] - 1) / PassDx[pass];
                int ph = (height - PassY0[pass] + PassDy[pass] - 1) / PassDy[pass];
                if (pw <= 0 || ph <= 0) continue;
                expected += (long)ph * (1 + (((long)pw * bitsPerPixel + 7) >> 3));
            }
        }
        if (expected > int.MaxValue - 64) throw new InvalidDataException("PNG too large");

        // Output layout
        int outChannels = colorType == 3 ? 3 : channelsIn;
        int outBits = bitDepth == 16 ? 16 : 8;
        int outBps = outBits / 8;
        long outSize = (long)width * height * outChannels * outBps;
        if (outSize > int.MaxValue - 64) throw new InvalidDataException("PNG too large");

        // Validate everything the header claims BEFORE the first big allocation.
        long idatLength = idat.Length;
        if (expected + outSize + idatLength > MaxDecodedBytes)
            throw new InvalidDataException($"PNG too large ({width}x{height}: decoding would need {(expected + outSize + idatLength) / (1024 * 1024)} MB, the limit is {MaxDecodedBytes / (1024 * 1024)} MB)");
        if (expected > idatLength * MaxInflateRatio + InflateSlackBytes)
            throw new InvalidDataException($"PNG header claims {width}x{height} but carries only {idatLength} bytes of image data (not a valid PNG)");

        byte[] raw = Inflate(idat.GetBuffer(), (int)idat.Length, (int)expected);
        var data = new byte[outSize];

        if (interlace == 0)
        {
            int stride = (int)(((long)width * bitsPerPixel + 7) >> 3);
            Unfilter(raw, 0, stride, height, bpp);
            for (int y = 0; y < height; y++)
                EmitRow(raw, y * (stride + 1) + 1, width, y, 0, 1, colorType, bitDepth, channelsIn, palette, data, width, outChannels, outBps);
        }
        else
        {
            int offset = 0;
            for (int pass = 0; pass < 7; pass++)
            {
                int pw = (width - PassX0[pass] + PassDx[pass] - 1) / PassDx[pass];
                int ph = (height - PassY0[pass] + PassDy[pass] - 1) / PassDy[pass];
                if (pw <= 0 || ph <= 0) continue;
                int stride = (int)(((long)pw * bitsPerPixel + 7) >> 3);
                Unfilter(raw, offset, stride, ph, bpp);
                for (int row = 0; row < ph; row++)
                {
                    int y = PassY0[pass] + row * PassDy[pass];
                    EmitRow(raw, offset + row * (stride + 1) + 1, pw, y, PassX0[pass], PassDx[pass], colorType, bitDepth, channelsIn, palette, data, width, outChannels, outBps);
                }
                offset += ph * (stride + 1);
            }
        }

        return new PngImage { Width = width, Height = height, Channels = outChannels, BitsPerSample = outBits, Data = data };
    }

    private static uint ReadU32(byte[] b, int i) => ((uint)b[i] << 24) | ((uint)b[i + 1] << 16) | ((uint)b[i + 2] << 8) | b[i + 3];

    private static byte[] Inflate(byte[] zlib, int length, int expected)
    {
        if (length < 6) throw new InvalidDataException("PNG has no image data");
        int cmf = zlib[0], flg = zlib[1];
        if ((cmf & 0x0F) != 8 || ((cmf << 8) | flg) % 31 != 0) throw new InvalidDataException("bad zlib header");
        if ((flg & 0x20) != 0) throw new InvalidDataException("zlib preset dictionary is not supported");

        var result = new byte[expected];
        using (var ms = new MemoryStream(zlib, 2, length - 2, false))
        using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
        {
            int total = 0;
            while (total < expected)
            {
                int n = ds.Read(result, total, expected - total);
                if (n <= 0) break;
                total += n;
            }
            if (total < expected) throw new InvalidDataException($"PNG image data is truncated ({total} of {expected} bytes)");
        }
        return result;
    }

    private static void Unfilter(byte[] raw, int offset, int stride, int rows, int bpp)
    {
        for (int y = 0; y < rows; y++)
        {
            int r = offset + y * (stride + 1);
            byte filter = raw[r];
            int d = r + 1;
            int p = y == 0 ? -1 : d - (stride + 1);
            switch (filter)
            {
                case 0:
                    break;
                case 1:
                    for (int i = bpp; i < stride; i++) raw[d + i] = (byte)(raw[d + i] + raw[d + i - bpp]);
                    break;
                case 2:
                    if (p >= 0)
                        for (int i = 0; i < stride; i++) raw[d + i] = (byte)(raw[d + i] + raw[p + i]);
                    break;
                case 3:
                    for (int i = 0; i < stride; i++)
                    {
                        int left = i >= bpp ? raw[d + i - bpp] : 0;
                        int up = p >= 0 ? raw[p + i] : 0;
                        raw[d + i] = (byte)(raw[d + i] + ((left + up) >> 1));
                    }
                    break;
                case 4:
                    for (int i = 0; i < stride; i++)
                    {
                        int a = i >= bpp ? raw[d + i - bpp] : 0;
                        int b = p >= 0 ? raw[p + i] : 0;
                        int c = (p >= 0 && i >= bpp) ? raw[p + i - bpp] : 0;
                        int pr = a + b - c;
                        int pa = Math.Abs(pr - a), pb = Math.Abs(pr - b), pc = Math.Abs(pr - c);
                        int pred = (pa <= pb && pa <= pc) ? a : (pb <= pc ? b : c);
                        raw[d + i] = (byte)(raw[d + i] + pred);
                    }
                    break;
                default:
                    throw new InvalidDataException("bad PNG filter type " + filter);
            }
        }
    }

    /// <summary>Writes one unfiltered scanline (pixelCount pixels) into the output image at row y, columns x0, x0+dx, ...</summary>
    private static void EmitRow(byte[] raw, int rowStart, int pixelCount, int y, int x0, int dx,
        int colorType, int bitDepth, int channelsIn, byte[]? palette, byte[] dst, int imageWidth, int outChannels, int outBps)
    {
        long dstRow = (long)y * imageWidth * outChannels * outBps;
        int pixelBytes = outChannels * outBps;

        if (colorType != 3 && bitDepth >= 8)
        {
            int srcPixelBytes = channelsIn * (bitDepth / 8);
            if (dx == 1)
            {
                Buffer.BlockCopy(raw, rowStart, dst, (int)(dstRow + (long)x0 * pixelBytes), pixelCount * srcPixelBytes);
            }
            else
            {
                for (int i = 0; i < pixelCount; i++)
                    Buffer.BlockCopy(raw, rowStart + i * srcPixelBytes, dst, (int)(dstRow + (long)(x0 + i * dx) * pixelBytes), srcPixelBytes);
            }
            return;
        }

        // Packed (1/2/4 bit) grey or palette (1/2/4/8 bit)
        int mask = (1 << bitDepth) - 1;
        for (int i = 0; i < pixelCount; i++)
        {
            int bitPos = i * bitDepth;
            int value = (raw[rowStart + (bitPos >> 3)] >> (8 - bitDepth - (bitPos & 7))) & mask;
            long o = dstRow + (long)(x0 + i * dx) * pixelBytes;
            if (colorType == 3)
            {
                int pi = value * 3;
                if (palette != null && pi + 2 < palette.Length)
                {
                    dst[o] = palette[pi];
                    dst[o + 1] = palette[pi + 1];
                    dst[o + 2] = palette[pi + 2];
                }
            }
            else
            {
                dst[o] = (byte)(value * 255 / mask);
            }
        }
    }
}
