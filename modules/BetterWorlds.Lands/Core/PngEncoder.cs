using System;
using System.IO;
using System.IO.Compression;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// Minimal PNG writer (pure managed, no Unity) for the data rasters BetterLands saves in game: 16-bit greyscale (heightmap.png,
/// terrain_delta.png) and 8-bit RGB (biomemap.png). Unity's own EncodeToPNG cannot write 16-bit. Rows are produced one at a time and
/// streamed into the deflate stream, so a 4096 x 4096 image never needs a second full-size buffer. Filter 0 ("None") is used: data rasters are
/// mostly constant or smooth, and deflate handles both well; the decoder (<see cref="PngDecoder"/>) and every other reader accept it.
/// </summary>
internal static class PngEncoder
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
    private static uint[]? crcTable;

    /// <summary>Writes the pixels of row <c>y</c> (big-endian samples, no filter byte) into <c>dst</c> starting at <c>offset</c>.</summary>
    public delegate void RowWriter(int y, byte[] dst, int offset);

    public static byte[] EncodeGray16(int width, int height, RowWriter rows) => Encode(width, height, 16, 0, width * 2, rows);

    public static byte[] EncodeGray16(int width, int height, ushort[] pixels)
    {
        if (pixels.Length < (long)width * height) throw new ArgumentException("pixel array is smaller than width * height");
        return EncodeGray16(width, height, (y, dst, o) =>
        {
            int src = y * width;
            for (int x = 0; x < width; x++)
            {
                ushort v = pixels[src + x];
                dst[o++] = (byte)(v >> 8);
                dst[o++] = (byte)v;
            }
        });
    }

    /// <summary>8-bit RGB from a row callback (3 bytes a pixel, no filter byte): nothing the size of the image is allocated besides the output.</summary>
    public static byte[] EncodeRgb8(int width, int height, RowWriter rows) => Encode(width, height, 8, 2, width * 3, rows);

    public static byte[] EncodeRgb8(int width, int height, byte[] rgb)
    {
        if (rgb.Length < (long)width * height * 3) throw new ArgumentException("pixel array is smaller than width * height * 3");
        return Encode(width, height, 8, 2, width * 3, (y, dst, o) => Buffer.BlockCopy(rgb, y * width * 3, dst, o, width * 3));
    }

    private static byte[] Encode(int width, int height, int bitDepth, int colorType, int rowBytes, RowWriter rows)
    {
        if (width < 1 || height < 1) throw new ArgumentException("empty image");

        using var idat = new MemoryStream(Math.Max(4096, rowBytes * 4));
        idat.WriteByte(0x78);      // zlib header: deflate, 32 KiB window, fastest (0x7801 is a valid FCHECK)
        idat.WriteByte(0x01);
        uint a = 1, b = 0;         // adler32 of the uncompressed stream
        var row = new byte[rowBytes + 1];
        using (var deflate = new DeflateStream(idat, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                row[0] = 0;
                rows(y, row, 1);
                deflate.Write(row, 0, row.Length);
                for (int i = 0; i < row.Length; i++)
                {
                    a += row[i]; if (a >= 65521) a -= 65521;
                    b += a; if (b >= 65521) b -= 65521;
                }
            }
        }
        uint adler = (b << 16) | a;
        idat.WriteByte((byte)(adler >> 24)); idat.WriteByte((byte)(adler >> 16)); idat.WriteByte((byte)(adler >> 8)); idat.WriteByte((byte)adler);

        using var png = new MemoryStream((int)Math.Min(int.MaxValue, idat.Length + 100));
        png.Write(Signature, 0, Signature.Length);
        var ihdr = new byte[13];
        WriteU32(ihdr, 0, (uint)width);
        WriteU32(ihdr, 4, (uint)height);
        ihdr[8] = (byte)bitDepth;
        ihdr[9] = (byte)colorType;       // 0 = grey, 2 = RGB
        ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;      // deflate, adaptive filtering, no interlace
        WriteChunk(png, "IHDR", ihdr, 0, ihdr.Length);
        WriteChunk(png, "IDAT", idat.GetBuffer(), 0, (int)idat.Length);
        WriteChunk(png, "IEND", Array.Empty<byte>(), 0, 0);
        return png.ToArray();
    }

    private static void WriteChunk(Stream s, string type, byte[] data, int offset, int length)
    {
        var head = new byte[8];
        WriteU32(head, 0, (uint)length);
        for (int i = 0; i < 4; i++) head[4 + i] = (byte)type[i];
        s.Write(head, 0, 8);
        if (length > 0) s.Write(data, offset, length);
        uint crc = Crc(0xFFFFFFFFu, head, 4, 4);
        crc = Crc(crc, data, offset, length);
        var tail = new byte[4];
        WriteU32(tail, 0, ~crc);
        s.Write(tail, 0, 4);
    }

    private static uint Crc(uint crc, byte[] data, int offset, int length)
    {
        uint[] table = crcTable ??= BuildTable();
        for (int i = 0; i < length; i++)
            crc = table[(crc ^ data[offset + i]) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] BuildTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    private static void WriteU32(byte[] b, int o, uint v)
    {
        b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
    }
}
