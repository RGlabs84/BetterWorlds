// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>What is wrong with a PNG file, in the words a log line uses ("it is cut short (inside its IDAT chunk)").</summary>
public sealed class PngRowsException : Exception
{
    public PngRowsException(string message) : base(message) { }
}

/// <summary>
/// A PNG file's header, palette, transparency and text chunks, read from its bytes without decoding the picture: what a file IS (its size, bit depth and colour type) can be known only from the file.
/// Every chunk is walked and its CRC checked. A damaged IHDR or palette, a header that is not valid, image data that is cut short and a format PNG does not have are refused; a wrong CRC in any other chunk, a missing IEND and image data
/// split by another chunk are read as the 1.1.0 decoder read them, each with one warning in <see cref="Warnings"/> (and in the log when the file has a name). Fine heights need the text chunks (the record) and the header (a heightmap-fine.png must be
/// 8-bit grey, the heightmap it refines 16-bit grey). Pure managed code; no Unity.
/// </summary>
public sealed class PngHeader
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
    // A text chunk that inflates to more than this is not read: a record is a line.
    private const int MaxText = 1 << 20;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public int BitDepth { get; private set; }
    /// <summary>0 grey, 2 RGB, 3 palette, 4 grey and alpha, 6 RGBA.</summary>
    public int ColorType { get; private set; }
    public bool Interlaced { get; private set; }
    /// <summary>The text chunks (tEXt, zTXt and iTXt) that could be read, in the file's order: keyword and text.</summary>
    public List<KeyValuePair<string, string>> Texts { get; } = new List<KeyValuePair<string, string>>();
    /// <summary>The total length of the IDAT chunks' data (the compressed picture).</summary>
    public long IdatBytes { get; private set; }
    public bool HasTransparencyChunk { get; private set; }
    /// <summary>What was wrong with the file that was read anyway (a hand-made or edited file): a wrong CRC in an ancillary or image-data chunk, a missing IEND, image data interrupted by another chunk. Empty for a clean file.</summary>
    public List<string> Warnings { get; } = new List<string>();

    internal byte[]? Palette;
    internal byte[]? Transparency;
    internal readonly List<int> IdatAt = new List<int>();
    internal readonly List<int> IdatLength = new List<int>();

    public int Channels => ColorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
    public int BitsPerPixel => Channels * BitDepth;
    /// <summary>Bytes of one unfiltered row, without its filter byte.</summary>
    public long RowBytes => ((long)Width * BitsPerPixel + 7) >> 3;
    public bool IsGrey16 => BitDepth == 16 && (ColorType == 0 || ColorType == 4);
    public bool IsGrey8 => BitDepth == 8 && ColorType == 0;

    /// <summary>"16-bit grey", "8-bit grey and alpha", "16-bit RGB, interlaced".</summary>
    public string Describe() => $"{BitDepth}-bit {ColourName(ColorType)}" + (Interlaced ? ", interlaced" : "");

    private static string ColourName(int colourType) => colourType switch
    {
        0 => "grey",
        2 => "RGB",
        3 => "palette",
        4 => "grey and alpha",
        _ => "RGBA",
    };

    private static bool ValidDepth(int colorType, int depth) => colorType switch
    {
        0 => depth == 1 || depth == 2 || depth == 4 || depth == 8 || depth == 16,
        2 => depth == 8 || depth == 16,
        3 => depth == 1 || depth == 2 || depth == 4 || depth == 8,
        4 => depth == 8 || depth == 16,
        6 => depth == 8 || depth == 16,
        _ => false,
    };

    /// <summary>The header of a PNG file; false with the reason (in the words the log uses) when it is not one, or is damaged or cut short.</summary>
    public static bool TryRead(byte[] file, out PngHeader? header, out string? problem, string? name = null)
    {
        try
        {
            header = Read(file, name);
            problem = null;
            return true;
        }
        catch (PngRowsException e)
        {
            header = null;
            problem = e.Message;
            return false;
        }
    }

    /// <summary>
    /// The header of a PNG file; throws <see cref="PngRowsException"/> when it is not one, or is damaged or cut short. A file that 1.1.0 read (wrong CRC outside IHDR and the palette, no IEND, a tail cut off after the last
    /// IDAT, IDAT chunks with another chunk between) is read too, with <see cref="Warnings"/>; with a <paramref name="name"/> they are also logged (once per world).
    /// </summary>
    public static PngHeader Read(byte[] file, string? name = null)
    {
        if (file == null || file.Length < 8)
            throw new PngRowsException("it is not a PNG file");
        for (int i = 0; i < 8; i++)
            if (file[i] != Signature[i]) throw new PngRowsException("it is not a PNG file");

        var info = new PngHeader();
        bool header = false, idatEnded = false, paletteSeen = false;
        long at = 8;
        int chunks = 0, badCrcs = 0;
        string? firstBadCrc = null;
        bool interrupted = false, endSeen = false;
        while (true)
        {
            if (at + 12 > file.Length)
            {
                // The 1.1.0 decoder stopped here without a word; with all the image data in, so does this (the picture's own reader says if the data is short).
                if (info.IdatAt.Count == 0) throw new PngRowsException("it is cut short (no IEND)");
                break;
            }
            if (++chunks > 100000) throw new PngRowsException("it has too many chunks");
            uint size = Be32(file, (int)at);
            string kind = new string(new[] { (char)file[at + 4], (char)file[at + 5], (char)file[at + 6], (char)file[at + 7] });
            if (size > int.MaxValue || at + 12 + size > file.Length)
            {
                // A tail cut off after the last IDAT (inside IEND or an ancillary chunk, or garbage) costs the picture nothing; a cut inside the image data does.
                if (kind != "IDAT" && info.IdatAt.Count > 0 && header) break;
                throw new PngRowsException($"it is cut short (inside its {kind} chunk)");
            }
            int data = (int)at + 8, length = (int)size;
            if (MapCrc32.Compute(file, (int)at + 4, 4 + length) != Be32(file, data + length))
            {
                // IHDR and the palette decide what every other byte means: a damaged one is refused. A wrong CRC anywhere else only means the file was made or edited by hand.
                if (kind == "IHDR" || kind == "PLTE")
                    throw new PngRowsException($"its {kind} chunk at byte {at} is damaged (the CRC does not match)");
                badCrcs++;
                firstBadCrc ??= $"{kind} at byte {at}";
            }
            if (!header && kind != "IHDR")
                throw new PngRowsException("it does not start with IHDR");
            if (kind != "IDAT" && info.IdatAt.Count > 0) idatEnded = true;
            switch (kind)
            {
                case "IHDR":
                    if (length != 13 || header)
                        throw new PngRowsException("its IHDR is not valid");
                    uint w = Be32(file, data), h = Be32(file, data + 4);
                    if (w == 0 || h == 0 || w > int.MaxValue || h > int.MaxValue) throw new PngRowsException("its IHDR gives a size of 0 or more than 2 billion pixels");
                    info.Width = (int)w;
                    info.Height = (int)h;
                    info.BitDepth = file[data + 8];
                    info.ColorType = file[data + 9];
                    info.Interlaced = file[data + 12] == 1;
                    // Compression and filter method 0 are the only ones there are; interlace method 0 or 1; the colour types PNG has.
                    if (file[data + 10] != 0 || file[data + 11] != 0 || file[data + 12] > 1 || !ValidDepth(info.ColorType, info.BitDepth))
                        throw new PngRowsException("its IHDR is not valid (colour type / bit depth / method)");
                    header = true;
                    break;
                case "PLTE":
                    if (info.IdatAt.Count > 0 || paletteSeen || length == 0 || length % 3 != 0 || length > 768)
                        throw new PngRowsException("its palette is not valid");
                    paletteSeen = true;
                    info.Palette = new byte[length];
                    Buffer.BlockCopy(file, data, info.Palette, 0, length);
                    break;
                case "tRNS":
                    info.HasTransparencyChunk = true;
                    if (info.ColorType == 3 && info.IdatAt.Count == 0)
                    {
                        info.Transparency = new byte[length];
                        Buffer.BlockCopy(file, data, info.Transparency, 0, length);
                    }
                    break;
                case "IDAT":
                    if (idatEnded && !interrupted)
                    {
                        interrupted = true;
                        info.Warnings.Add("its image data is interrupted by another chunk (the pieces are read as one)");
                    }
                    info.IdatAt.Add(data);
                    info.IdatLength.Add(length);
                    info.IdatBytes += length;
                    break;
                case "tEXt":
                case "zTXt":
                case "iTXt":
                    {
                        KeyValuePair<string, string>? text = Text(kind, file, data, length);
                        if (text.HasValue) info.Texts.Add(text.Value);
                        break;
                    }
            }
            if (kind == "IEND")
            {
                endSeen = true;
                break;
            }
            at += 12 + size;
        }
        if (info.IdatAt.Count == 0)
            throw new PngRowsException("it holds no image data");
        if (info.ColorType == 3 && info.Palette == null)
            throw new PngRowsException("it is a palette picture without a palette");
        if (!endSeen)
            info.Warnings.Insert(0, "it has no IEND chunk (the end of the file is cut off or was never written)");
        if (badCrcs > 0)
            info.Warnings.Insert(0, $"{badCrcs} chunk(s) have a wrong CRC (first: {firstBadCrc}); the file was made or edited by hand");
        if (name != null)
            foreach (string warning in info.Warnings)
                MapLog.WarnOnce("png:" + name + ":" + warning, $"[Maps] {name}: {warning}; it is read anyway, as BetterWorlds 1.1.0 did.");
        return info;
    }

    private static uint Be32(byte[] data, int at) => (uint)(data[at] << 24 | data[at + 1] << 16 | data[at + 2] << 8 | data[at + 3]);

    // (keyword, text) of a text chunk, or null when it cannot be read: a keyword and the text after a zero byte; the text of a zTXt chunk is deflated (after a method byte and zlib's header), and an iTXt
    // chunk's is UTF-8, deflated or not, after its flags and two strings (the language and the translated keyword).
    private static KeyValuePair<string, string>? Text(string kind, byte[] file, int at, int length)
    {
        try
        {
            int end = at + length;
            int zero = Array.IndexOf(file, (byte)0, at, length);
            if (zero < 0) return null;
            string keyword = Latin1(file, at, zero - at);
            int body = zero + 1;
            switch (kind)
            {
                case "tEXt":
                    return new KeyValuePair<string, string>(keyword, Latin1(file, body, end - body));
                case "zTXt":
                    // The method byte, then zlib's two header bytes.
                    return new KeyValuePair<string, string>(keyword, Latin1(Inflate(file, body + 3, end - body - 3)));
                default:
                    {
                        if (body + 2 > end) return null;
                        bool compressed = file[body] != 0;
                        body += 2;
                        // The language tag and the translated keyword, each ended by a zero byte.
                        for (int i = 0; i < 2; i++)
                        {
                            int next = Array.IndexOf(file, (byte)0, body, end - body);
                            if (next < 0) return null;
                            body = next + 1;
                        }
                        byte[] bytes;
                        if (compressed) bytes = Inflate(file, body + 2, end - body - 2);
                        else { bytes = new byte[end - body]; Buffer.BlockCopy(file, body, bytes, 0, bytes.Length); }
                        return new KeyValuePair<string, string>(keyword, new UTF8Encoding(false, true).GetString(bytes));
                    }
            }
        }
        catch (Exception e) when (e is IOException || e is InvalidDataException || e is ArgumentException || e is IndexOutOfRangeException || e is InvalidOperationException)
        {
            // A chunk that does not read is no record.
            return null;
        }
    }

    private static string Latin1(byte[] data, int at, int length)
    {
        if (length < 0) throw new ArgumentException("negative length");
        var chars = new char[length];
        for (int i = 0; i < length; i++) chars[i] = (char)data[at + i];
        return new string(chars);
    }

    private static string Latin1(byte[] data) => Latin1(data, 0, data.Length);

    private static byte[] Inflate(byte[] file, int at, int length)
    {
        if (length < 0) throw new InvalidDataException("a text chunk ends early");
        using (var inflate = new DeflateStream(new MemoryStream(file, at, length, false), CompressionMode.Decompress))
        using (var result = new MemoryStream())
        {
            var buffer = new byte[4096];
            int n;
            while ((n = inflate.Read(buffer, 0, buffer.Length)) > 0)
            {
                result.Write(buffer, 0, n);
                if (result.Length > MaxText) throw new InvalidDataException("a text chunk inflates to more than a record can be");
            }
            return result.ToArray();
        }
    }
}
