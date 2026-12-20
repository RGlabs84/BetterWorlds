// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>A picture's non-background pixels, in file order: what a pin map is (a black picture with a few small coloured pins). See <see cref="MapLoader.Sparse"/>.</summary>
public sealed class SparseMap
{
    /// <summary>Width and height of the picture (a pin map is square).</summary>
    public int Size { get; internal set; }
    public int Count { get; internal set; }
    /// <summary>Column of pixel i.</summary>
    public int[] X = new int[0];
    /// <summary>FILE row (0 = north) of pixel i.</summary>
    public int[] Row = new int[0];
    /// <summary>Colour of pixel i as <c>R &lt;&lt; 16 | G &lt;&lt; 8 | B</c> (alpha is not kept).</summary>
    public int[] Rgb = new int[0];

    internal void Add(int x, int row, int rgb)
    {
        if (Count == X.Length)
        {
            int n = Math.Max(1024, X.Length * 2);
            Array.Resize(ref X, n);
            Array.Resize(ref Row, n);
            Array.Resize(ref Rgb, n);
        }
        X[Count] = x;
        Row[Count] = row;
        Rgb[Count] = rgb;
        Count++;
    }
}

/// <summary>
/// Turns a PNG file into a map grid, reading it a row at a time (see <see cref="PngRowReader"/>), flat or as compressed tiles by the machine's map settings (<see cref="MapsSettings"/>). Every method
/// returns null with a <c>problem</c> in the words the log uses ("heightmap.png: it is 20000 x 20000 px ...") instead of throwing, and never holds more than the grid, the file's bytes, a few rows
/// and (tiled) a band of 128 rows. Main thread or a worker; the grids it makes are read-only and thread safe.
/// </summary>
public static class MapLoader
{
    /// <summary>The most non-background pixels a pin map may have (a World 2 map has 999; a picture with millions is not a pin map).</summary>
    public const int DefaultMaxSparsePixels = 2_000_000;

    /// <summary>"128 MB" / "413 KB".</summary>
    public static string Megabytes(long bytes)
        => bytes >= 1_000_000 ? string.Format(CultureInfo.InvariantCulture, "{0:0.#} MB", bytes / 1e6) : string.Format(CultureInfo.InvariantCulture, "{0:0.#} KB", bytes / 1e3);

    // The checks every read starts with: a PNG, its size against Max Map Size, flat or tiles.
    private static PngRowReader? Begin(byte[] png, PngHeader? known, string name, bool decideTiles, out bool tiled, out string? problem)
    {
        tiled = false;
        problem = null;
        try
        {
            if (png == null) throw new PngRowsException("there is no file");
            PngHeader header = known ?? PngHeader.Read(png, name);
            int side = Math.Max(header.Width, header.Height);
            if (side > MapsSettings.MaxMapSize)
            {
                problem = $"{name}: it is {header.Width} x {header.Height} px, and the largest map this machine reads is {MapsSettings.MaxMapSize} x {MapsSettings.MaxMapSize} ([Maps] Max Map Size; it can be raised to {MapsSettings.LargestMapSize}). Scale it down.";
                return null;
            }
            if (decideTiles)
            {
                tiled = MapsSettings.UseTiles(side, out string? refusal);
                if (refusal != null) { problem = $"{name}: {refusal}."; return null; }
                if (tiled && header.Width != header.Height)
                {
                    problem = $"{name}: it is {header.Width} x {header.Height} px; a map held as tiles must be square.";
                    return null;
                }
            }
            return PngRowReader.Open(png, header);
        }
        catch (PngRowsException e)
        {
            problem = $"{name}: {e.Message}.";
            return null;
        }
    }

    private static string Fail(string name, Exception e)
        => e is OutOfMemoryException ? $"{name}: not enough memory to read it ([Maps] Compact Maps = Auto keeps big maps as compressed tiles)." : $"{name}: {e.Message}.";

    private static bool IsReadFailure(Exception e)
        => e is PngRowsException || e is OutOfMemoryException || e is InvalidDataException || e is InvalidOperationException || e is IOException;

    /// <summary>
    /// A map of 16-bit values from a PNG: 16-bit grey as it is, 8-bit grey times 257, colour pictures by their BT.709 luminance (alpha ignored), as ImageSharp's <c>L16</c> reads them.
    /// <paramref name="median"/> lets the tile encoder try the median predictor (amounts, not categories).
    /// </summary>
    public static MapGrid16? Grey16(byte[] png, string name, out string? problem, bool median = true) => Grey16(png, null, name, out problem, median);

    /// <summary>As <see cref="Grey16(byte[], string, out string, bool)"/> for a file whose <see cref="PngHeader"/> was read already.</summary>
    public static MapGrid16? Grey16(byte[] png, PngHeader? known, string name, out string? problem, bool median = true)
    {
        var sw = Stopwatch.StartNew();
        PngRowReader? reader = Begin(png, known, name, true, out bool tiled, out problem);
        if (reader == null) return null;
        try
        {
            using (reader)
            {
                int w = reader.Width, h = reader.Height;
                MapGrid16 grid;
                if (!tiled)
                {
                    var values = new ushort[(long)w * h];
                    for (int y = 0; y < h; y++) reader.ReadGrey16(values, y * w);
                    grid = MapGrid16.FromArray(w, h, values);
                }
                else
                {
                    TileBlock block = TileBlock.Encode(w, 2, median, (y0, rows, band) =>
                    {
                        if (reader.RowsRead != y0) throw new InvalidOperationException("tile bands must be read in order");
                        for (int r = 0; r < rows; r++) reader.ReadGrey16(band, r * w);
                    });
                    grid = MapGrid16.FromTiles(block);
                }
                MapLog.Info($"[Maps] {name}: {grid.Describe()} ({reader.Header.Describe()}), {sw.ElapsedMilliseconds} ms.");
                return grid;
            }
        }
        catch (Exception e) when (IsReadFailure(e))
        {
            problem = Fail(name, e);
            return null;
        }
    }

    /// <summary>A map of 8-bit values from an 8-bit grey PNG, as it is (fine heights: the byte is a signed offset). Any other kind of picture is refused.</summary>
    public static MapGrid8? Grey8(byte[] png, string name, out string? problem) => Grey8(png, null, name, out problem, out _);

    /// <summary>As <see cref="Grey8(byte[], string, out string)"/>; <paramref name="orOfBytes"/> is the OR of every byte (0 when the picture is all zero, which is how fine heights know they change nothing).</summary>
    public static MapGrid8? Grey8(byte[] png, PngHeader? known, string name, out string? problem, out int orOfBytes)
    {
        orOfBytes = 0;
        int orSoFar = 0;
        var sw = Stopwatch.StartNew();
        PngRowReader? reader = Begin(png, known, name, true, out bool tiled, out problem);
        if (reader == null) return null;
        try
        {
            using (reader)
            {
                if (!reader.Header.IsGrey8)
                {
                    problem = $"{name}: it is {reader.Header.Describe()}; it must be 8-bit grey (no alpha, no palette).";
                    return null;
                }
                int w = reader.Width, h = reader.Height;
                MapGrid8 grid;
                if (!tiled)
                {
                    var values = new byte[(long)w * h];
                    for (int y = 0; y < h; y++) reader.ReadGrey8(values, y * w);
                    for (int i = 0; i < values.Length && orSoFar != 255; i++) orSoFar |= values[i];
                    grid = MapGrid8.FromArray(w, h, values);
                }
                else
                {
                    var row = new byte[w];
                    TileBlock block = TileBlock.Encode(w, 1, false, (y0, rows, band) =>
                    {
                        if (reader.RowsRead != y0) throw new InvalidOperationException("tile bands must be read in order");
                        for (int r = 0; r < rows; r++)
                        {
                            reader.ReadGrey8(row, 0);
                            int rowOr = 0;
                            for (int x = 0; x < w; x++) { band[r * w + x] = row[x]; rowOr |= row[x]; }
                            orSoFar |= rowOr;
                        }
                    });
                    grid = MapGrid8.FromTiles(block);
                }
                orOfBytes = orSoFar;
                MapLog.Info($"[Maps] {name}: {grid.Describe()} ({reader.Header.Describe()}), {sw.ElapsedMilliseconds} ms.");
                return grid;
            }
        }
        catch (Exception e) when (IsReadFailure(e))
        {
            problem = Fail(name, e);
            return null;
        }
    }

    /// <summary>
    /// Classifies every pixel of a colour picture (the biome map): <paramref name="classify"/> gets R, G, B and returns <c>id | alt &lt;&lt; 8</c> (both 0 to 255). The ids come back as one 8-bit map and the alt
    /// biomes as another, which is null when no pixel has one (BetterLands' two planes). Alpha is ignored; 16-bit colour is reduced to 8 bits as ImageSharp does.
    /// </summary>
    public static bool Classified(byte[] png, string name, Func<byte, byte, byte, int> classify, out MapGrid8? ids, out MapGrid8? alts, out string? problem)
    {
        var sw = Stopwatch.StartNew();
        ids = null;
        alts = null;
        PngRowReader? reader = Begin(png, null, name, true, out bool tiled, out problem);
        if (reader == null) return false;
        try
        {
            PngHeader header;
            using (reader)
            {
                header = reader.Header;
                int w = reader.Width, h = reader.Height;
                var rgba = new byte[4 * w];
                // A one-entry cache removes most of the classification work (borders repeat colours heavily).
                int lastKey = -1, lastValue = 0;
                if (!tiled)
                {
                    var idPlane = new byte[(long)w * h];
                    byte[]? altPlane = null;
                    for (int y = 0; y < h; y++)
                    {
                        reader.ReadRgba8(rgba, 0);
                        long row = (long)y * w;
                        for (int x = 0, o = 0; x < w; x++, o += 4)
                        {
                            int key = rgba[o] << 16 | rgba[o + 1] << 8 | rgba[o + 2];
                            if (key != lastKey)
                            {
                                lastKey = key;
                                lastValue = classify(rgba[o], rgba[o + 1], rgba[o + 2]);
                            }
                            idPlane[row + x] = (byte)lastValue;
                            if (((lastValue >> 8) & 0xFF) != 0)
                            {
                                altPlane ??= new byte[(long)w * h];
                                altPlane[row + x] = (byte)(lastValue >> 8);
                            }
                        }
                    }
                    ids = MapGrid8.FromArray(w, h, idPlane);
                    alts = altPlane == null ? null : MapGrid8.FromArray(w, h, altPlane);
                    MapLog.Info($"[Maps] {name}: {ids.Describe()}{(alts == null ? "" : ", with alt biomes")}, {sw.ElapsedMilliseconds} ms.");
                    return true;
                }
                bool anyAlt = false;
                TileBlock idBlock = EncodeClassified(reader, classify, false, ref anyAlt);
                ids = MapGrid8.FromTiles(idBlock);
                if (!anyAlt)
                {
                    MapLog.Info($"[Maps] {name}: {ids.Describe()}, {sw.ElapsedMilliseconds} ms.");
                    return true;
                }
            }
            // The alt plane takes a second pass, and only when some pixel had an alt biome.
            using (var again = PngRowReader.Open(png, header))
            {
                bool unused = false;
                alts = MapGrid8.FromTiles(EncodeClassified(again, classify, true, ref unused));
            }
            MapLog.Info($"[Maps] {name}: {ids.Describe()}, with alt biomes, {sw.ElapsedMilliseconds} ms.");
            return true;
        }
        catch (Exception e) when (IsReadFailure(e))
        {
            ids = null;
            alts = null;
            problem = Fail(name, e);
            return false;
        }
    }

    /// <summary>
    /// The alpha of a picture that has one (grey + alpha, RGBA, or a palette or grey/RGB picture with a transparency chunk) as an 8-bit map, flat or as tiles by the machine's settings; 16-bit alpha is
    /// reduced to 8 bits as ImageSharp does. Null without a problem when the picture has no alpha at all (every pixel opaque): the caller treats it as fully opaque. Used where alpha 0 means "no opinion"
    /// (the lava map).
    /// </summary>
    public static MapGrid8? Alpha8(byte[] png, string name, out string? problem)
    {
        var sw = Stopwatch.StartNew();
        PngRowReader? reader = Begin(png, null, name, true, out bool tiled, out problem);
        if (reader == null) return null;
        try
        {
            using (reader)
            {
                PngHeader header = reader.Header;
                if (header.ColorType != 4 && header.ColorType != 6 && !header.HasTransparencyChunk) return null;
                int w = reader.Width, h = reader.Height;
                var rgba = new byte[4 * w];
                MapGrid8 grid;
                if (!tiled)
                {
                    var plane = new byte[(long)w * h];
                    for (int y = 0; y < h; y++)
                    {
                        reader.ReadRgba8(rgba, 0);
                        long row = (long)y * w;
                        for (int x = 0; x < w; x++) plane[row + x] = rgba[4 * x + 3];
                    }
                    grid = MapGrid8.FromArray(w, h, plane);
                }
                else
                {
                    TileBlock block = TileBlock.Encode(w, 1, false, (y0, rows, band) =>
                    {
                        if (reader.RowsRead != y0) throw new InvalidOperationException("tile bands must be read in order");
                        for (int r = 0; r < rows; r++)
                        {
                            reader.ReadRgba8(rgba, 0);
                            for (int x = 0; x < w; x++) band[r * w + x] = rgba[4 * x + 3];
                        }
                    });
                    grid = MapGrid8.FromTiles(block);
                }
                MapLog.Info($"[Maps] {name}: alpha {grid.Describe()}, {sw.ElapsedMilliseconds} ms.");
                return grid;
            }
        }
        catch (Exception e) when (IsReadFailure(e))
        {
            problem = Fail(name, e);
            return null;
        }
    }

    /// <summary>
    /// The alpha of a picture that has an alpha channel (grey + alpha, RGBA, or a palette with a transparency chunk) as a 16-bit map, as ImageSharp's <c>La32</c> reads it (Better Continents 10's Heightmap Alpha:
    /// 16-bit alpha kept as it is, 8-bit times 257), flat or as tiles by the machine's settings. Null without a problem when the picture has no alpha channel: the caller treats it as opaque.
    /// </summary>
    public static MapGrid16? Alpha16(byte[] png, string name, out string? problem)
    {
        var sw = Stopwatch.StartNew();
        PngRowReader? reader = Begin(png, null, name, true, out bool tiled, out problem);
        if (reader == null) return null;
        try
        {
            using (reader)
            {
                PngHeader header = reader.Header;
                if (header.ColorType != 4 && header.ColorType != 6 && !(header.ColorType == 3 && header.HasTransparencyChunk)) return null;
                int w = reader.Width, h = reader.Height;
                MapGrid16 grid;
                if (!tiled)
                {
                    var values = new ushort[(long)w * h];
                    for (int y = 0; y < h; y++) reader.ReadAlpha16(values, y * w);
                    grid = MapGrid16.FromArray(w, h, values);
                }
                else
                {
                    TileBlock block = TileBlock.Encode(w, 2, false, (y0, rows, band) =>
                    {
                        if (reader.RowsRead != y0) throw new InvalidOperationException("tile bands must be read in order");
                        for (int r = 0; r < rows; r++) reader.ReadAlpha16(band, r * w);
                    });
                    grid = MapGrid16.FromTiles(block);
                }
                MapLog.Info($"[Maps] {name}: alpha {grid.Describe()}, {sw.ElapsedMilliseconds} ms.");
                return grid;
            }
        }
        catch (Exception e) when (IsReadFailure(e))
        {
            problem = Fail(name, e);
            return null;
        }
    }

    private static TileBlock EncodeClassified(PngRowReader reader, Func<byte, byte, byte, int> classify, bool altPlane, ref bool anyAlt)
    {
        int w = reader.Width;
        var rgba = new byte[4 * w];
        int lastKey = -1, lastValue = 0;
        bool sawAlt = false;
        TileBlock block = TileBlock.Encode(w, 1, false, (y0, rows, band) =>
        {
            if (reader.RowsRead != y0) throw new InvalidOperationException("tile bands must be read in order");
            for (int r = 0; r < rows; r++)
            {
                reader.ReadRgba8(rgba, 0);
                for (int x = 0, o = 0; x < w; x++, o += 4)
                {
                    int key = rgba[o] << 16 | rgba[o + 1] << 8 | rgba[o + 2];
                    if (key != lastKey)
                    {
                        lastKey = key;
                        lastValue = classify(rgba[o], rgba[o + 1], rgba[o + 2]);
                    }
                    int alt = (lastValue >> 8) & 0xFF;
                    if (alt != 0) sawAlt = true;
                    band[r * w + x] = (byte)(altPlane ? alt : lastValue);
                }
            }
        });
        anyAlt |= sawAlt;
        return block;
    }

    /// <summary>
    /// The non-background pixels of a square RGB, RGBA, grey or palette PNG, for a pin map: background is a pixel whose RGB is (0, 0, 0) or whose alpha is 0. The rows are read once and only
    /// the kept pixels are stored, so a 16251 px picture (805 MB inflated) costs a few rows of memory. 16-bit pictures are reduced to 8 bits as ImageSharp does.
    /// </summary>
    public static SparseMap? Sparse(byte[] png, string name, out string? problem, int maxPixels = DefaultMaxSparsePixels)
    {
        var sw = Stopwatch.StartNew();
        PngRowReader? reader = Begin(png, null, name, false, out _, out problem);
        if (reader == null) return null;
        try
        {
            using (reader)
            {
                int w = reader.Width, h = reader.Height;
                if (w != h)
                {
                    problem = $"{name}: it is {w} x {h} px; a pin map must be square.";
                    return null;
                }
                var map = new SparseMap { Size = w };
                var rgba = new byte[4 * w];
                for (int y = 0; y < h; y++)
                {
                    // A row of zero bytes is black (and, with an alpha channel, transparent): no pin in it, and nothing to convert.
                    if (reader.SkipRowIsZero()) continue;
                    reader.ConvertHeldRowToRgba8(rgba, 0);
                    for (int x = 0, o = 0; x < w; x++, o += 4)
                    {
                        if (rgba[o + 3] == 0 || (rgba[o] | rgba[o + 1] | rgba[o + 2]) == 0) continue;
                        if (map.Count >= maxPixels)
                        {
                            problem = $"{name}: more than {maxPixels:N0} of its pixels are not black, so it is not a pin map (pins are a few small coloured blocks on black).";
                            return null;
                        }
                        map.Add(x, y, rgba[o] << 16 | rgba[o + 1] << 8 | rgba[o + 2]);
                    }
                }
                MapLog.Info($"[Maps] {name}: {w} x {h}, {map.Count:N0} non-black pixel(s) ({reader.Header.Describe()}), {sw.ElapsedMilliseconds} ms.");
                return map;
            }
        }
        catch (Exception e) when (IsReadFailure(e))
        {
            problem = Fail(name, e);
            return null;
        }
    }
}
