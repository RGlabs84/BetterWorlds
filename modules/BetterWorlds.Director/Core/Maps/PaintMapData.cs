// Derived from Better Continents 10 (LGPL-2.1): ImageMapColor (a colour map read through its legend, bilinear: TryGetValue and ColorGrid.Resolve), ImageMapPaint, and
// BetterContinentsSettings.ApplyPaintMap (the paint map, the moss map and the lava map's place in it).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using UnityEngine;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// How one pixel of a <see cref="BcColourMap"/> reads, once its legend has been applied. <see cref="Colour"/>: the colour the map holds for it. <see cref="None"/>: no colour (the terrain map's
/// <c>Default</c>, the game's own ground). A value from <see cref="EwdBase"/> up: the ground of the Expand World Data biome a terrain legend names, entry (value - <see cref="EwdBase"/>) of the
/// map's names, looked up when the map is read (a name Expand World Data does not know is no colour).
/// </summary>
internal static class ColourOpinion
{
    public const byte None = 0, Colour = 1, EwdBase = 2;
    /// <summary>The most Expand World Data names one legend can use.</summary>
    public const int MaxEwdNames = 255 - EwdBase;
}

/// <summary>
/// A Better Continents colour picture (<c>paintmap.png</c>, <c>terrainmap.png</c>) with its legend applied when it is read: every pixel holds what it reads as (the legend's colour for a colour
/// the legend lists, the picture's own colour for any other, as BC10's <c>ColorGrid.Resolve</c> answers), so a sample is four pixels and three blends with no lookup. BC10 resolves the four
/// pixels at every read; the answer is the same.
/// <para>
/// The colours are held as two 16-bit maps (red and green, blue and alpha), flat or as compressed tiles by the machine's <c>[Maps]</c> settings, and a third 8-bit map of
/// <see cref="ColourOpinion"/>s only when some pixel is not a plain colour. Rows in file order (row 0 = the north). Immutable; safe to read from any thread.
/// </para>
/// </summary>
public sealed class BcColourMap
{
    private readonly MapGrid16 rg;          // R << 8 | G
    private readonly MapGrid16 ba;          // B << 8 | A
    private readonly MapGrid8? opinion;     // null: every pixel is a colour

    public int Width => rg.Width;
    public int Height => rg.Height;
    /// <summary>Some pixel is not a plain colour (the terrain map's Default, or an Expand World Data name).</summary>
    public bool HasOpinions => opinion != null;

    internal BcColourMap(MapGrid16 rg, MapGrid16 ba, MapGrid8? opinion)
    {
        if (rg == null || ba == null) throw new ArgumentNullException(rg == null ? nameof(rg) : nameof(ba));
        if (ba.Width != rg.Width || ba.Height != rg.Height || (opinion != null && (opinion.Width != rg.Width || opinion.Height != rg.Height)))
            throw new ArgumentException("the planes of a colour map do not match");
        this.rg = rg;
        this.ba = ba;
        this.opinion = opinion;
    }

    /// <summary>The map built from colours already resolved (offline tests): <paramref name="rgba"/> row-major, row 0 = the north, R in the top byte; <paramref name="opinions"/> null = all colours.</summary>
    internal static BcColourMap FromPixels(int width, int height, uint[] rgba, byte[]? opinions = null)
    {
        var r = new ushort[(long)width * height];
        var b = new ushort[r.Length];
        for (long i = 0; i < r.Length; i++)
        {
            r[i] = (ushort)(rgba[i] >> 16);
            b[i] = (ushort)rgba[i];
        }
        return new BcColourMap(MapGrid16.FromArray(width, height, r), MapGrid16.FromArray(width, height, b), opinions == null ? null : MapGrid8.FromArray(width, height, opinions));
    }

    /// <summary>"4097 x 4097, flat, 64 MB" (both colour planes; the opinion plane when there is one).</summary>
    public string Describe()
        => $"{rg.Width} x {rg.Height}, {(rg.Tiled ? "compressed tiles" : "flat")}, {MapLoader.Megabytes(rg.HeldBytes + ba.HeldBytes + (opinion?.HeldBytes ?? 0))}";

    public long HeldBytes => rg.HeldBytes + ba.HeldBytes + (opinion?.HeldBytes ?? 0);

    /// <summary>
    /// BC10's <c>ImageMapColor.TryGetValue</c>: the colour at map coordinates <paramref name="u"/>, <paramref name="v"/> (0 to 1, v = 0 at the SOUTH edge, BC10's <c>Normalize</c>), bilinear between the
    /// pixel centres with Unity's <c>Color32.Lerp</c> (each blend rounds down to a byte). False, with 0, when any of the four pixels has no colour. <paramref name="ewd"/>: the colours of the map's
    /// Expand World Data names, packed in the low 32 bits; a negative entry (a name Expand World Data does not know, or no Expand World Data), a missing table or a short one is no colour.
    /// Packed R &lt;&lt; 24 | G &lt;&lt; 16 | B &lt;&lt; 8 | A. No allocation.
    /// </summary>
    public bool TrySample(float u, float v, long[]? ewd, out uint rgba)
    {
        rgba = 0;
        int w = rg.Width, h = rg.Height;
        float xa = u * (w - 1);
        float ya = v * (h - 1);
        int xi = MapMath.FloorToInt(xa);
        int yi = MapMath.FloorToInt(ya);
        float xd = xa - xi;
        float yd = ya - yi;
        int x0 = Clamp(xi, 0, w - 1);
        int x1 = Clamp(xi + 1, 0, w - 1);
        int y0 = Clamp(yi, 0, h - 1);
        int y1 = Clamp(yi + 1, 0, h - 1);
        // map row y is file row (h - 1 - y)
        int f0 = h - 1 - y0, f1 = h - 1 - y1;

        rg.Quad(x0, x1, f0, f1, out ushort rg00, out ushort rg10, out ushort rg01, out ushort rg11);
        ba.Quad(x0, x1, f0, f1, out ushort ba00, out ushort ba10, out ushort ba01, out ushort ba11);
        uint p00 = (uint)rg00 << 16 | ba00, p10 = (uint)rg10 << 16 | ba10, p01 = (uint)rg01 << 16 | ba01, p11 = (uint)rg11 << 16 | ba11;
        MapGrid8? op = opinion;
        if (op != null)
        {
            op.Quad(x0, x1, f0, f1, out byte o00, out byte o10, out byte o01, out byte o11);
            if (o00 == ColourOpinion.None || o10 == ColourOpinion.None || o01 == ColourOpinion.None || o11 == ColourOpinion.None) return false;
            if (o00 >= ColourOpinion.EwdBase && !Ewd(ewd, o00, ref p00)) return false;
            if (o10 >= ColourOpinion.EwdBase && !Ewd(ewd, o10, ref p10)) return false;
            if (o01 >= ColourOpinion.EwdBase && !Ewd(ewd, o01, ref p01)) return false;
            if (o11 >= ColourOpinion.EwdBase && !Ewd(ewd, o11, ref p11)) return false;
        }
        uint a = Lerp32(p00, p10, xd);
        uint b = Lerp32(p01, p11, xd);
        rgba = Lerp32(a, b, yd);
        return true;
    }

    // The colour of an Expand World Data name; false when it has none (unknown name, no Expand World Data): the pixel has no colour.
    private static bool Ewd(long[]? colours, byte code, ref uint colour)
    {
        int k = code - ColourOpinion.EwdBase;
        if (colours == null || k >= colours.Length || colours[k] < 0) return false;
        colour = (uint)colours[k];
        return true;
    }

    /// <summary>Unity's <c>Color32.Lerp</c> on packed colours: t clamped to 0..1, each channel <c>(byte)(a + (b - a) * t)</c> in single precision.</summary>
    public static uint Lerp32(uint a, uint b, float t)
    {
        if (a == b) return a;
        t = MapMath.Clamp01(t);
        return (uint)Channel(a >> 24, b >> 24, t) << 24 | (uint)Channel((a >> 16) & 0xFF, (b >> 16) & 0xFF, t) << 16
             | (uint)Channel((a >> 8) & 0xFF, (b >> 8) & 0xFF, t) << 8 | Channel(a & 0xFF, b & 0xFF, t);
    }

    private static byte Channel(uint a, uint b, float t) => (byte)((float)(int)a + (float)((int)b - (int)a) * t);

    private static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);

    public static uint Pack(byte r, byte g, byte b, byte a) => (uint)r << 24 | (uint)g << 16 | (uint)b << 8 | a;

    // ------------------------------------------------------------------------------------------------------------ reading a picture

    /// <summary>What a picture's colour (packed as <see cref="Pack"/>) reads as: the colour the map holds for it and its <see cref="ColourOpinion"/>.</summary>
    internal delegate void Resolver(uint pixel, out uint colour, out byte opinion);

    // A one-entry memo in front of the resolver: borders and flat areas repeat a colour for thousands of pixels.
    private sealed class Memo
    {
        private readonly Resolver resolve;
        private uint lastPixel;
        private uint lastColour;
        private byte lastOpinion;
        private bool any;

        public Memo(Resolver resolve) { this.resolve = resolve; }

        public void Get(uint pixel, out uint colour, out byte opinion)
        {
            if (!any || pixel != lastPixel)
            {
                resolve(pixel, out lastColour, out lastOpinion);
                lastPixel = pixel;
                any = true;
            }
            colour = lastColour;
            opinion = lastOpinion;
        }
    }

    /// <summary>
    /// Reads a colour picture (RGB, RGBA, grey, grey and alpha or palette, any bit depth: read as 8-bit RGBA as ImageSharp's <c>Rgba32</c> reads it, BC10's reading) through
    /// <paramref name="resolve"/>, flat or as tiles by the machine's settings. Null with <paramref name="problem"/> when it cannot be read (never throws). Main thread or a worker; not the builder.
    /// </summary>
    internal static BcColourMap? Load(byte[]? png, string name, Resolver resolve, out string? problem)
    {
        problem = null;
        var sw = Stopwatch.StartNew();
        try
        {
            if (png == null) { problem = $"{name}: there is no file."; return null; }
            PngHeader header = PngHeader.Read(png, name);
            int side = Math.Max(header.Width, header.Height);
            if (side > MapsSettings.MaxMapSize)
            {
                problem = $"{name}: it is {header.Width} x {header.Height} px, and the largest map this machine reads is {MapsSettings.MaxMapSize} x {MapsSettings.MaxMapSize} ([Maps] Max Map Size; it can be raised to {MapsSettings.LargestMapSize}). Scale it down.";
                return null;
            }
            bool tiled = MapsSettings.UseTiles(side, out string? refusal);
            if (refusal != null) { problem = $"{name}: {refusal}."; return null; }
            if (tiled && header.Width != header.Height)
            {
                problem = $"{name}: it is {header.Width} x {header.Height} px; a map held as tiles must be square.";
                return null;
            }
            int w = header.Width, h = header.Height;
            var memo = new Memo(resolve);
            BcColourMap map;
            if (!tiled)
            {
                var rgPlane = new ushort[(long)w * h];
                var baPlane = new ushort[rgPlane.Length];
                var opPlane = new byte[rgPlane.Length];
                bool other = false;
                var row = new byte[4 * w];
                using (PngRowReader reader = PngRowReader.Open(png, header))
                {
                    for (int y = 0; y < h; y++)
                    {
                        reader.ReadRgba8(row, 0);
                        long at = (long)y * w;
                        for (int x = 0, o = 0; x < w; x++, o += 4)
                        {
                            memo.Get(Pack(row[o], row[o + 1], row[o + 2], row[o + 3]), out uint colour, out byte opinion);
                            rgPlane[at + x] = (ushort)(colour >> 16);
                            baPlane[at + x] = (ushort)colour;
                            opPlane[at + x] = opinion;
                            if (opinion != ColourOpinion.Colour) other = true;
                        }
                    }
                }
                map = new BcColourMap(MapGrid16.FromArray(w, h, rgPlane), MapGrid16.FromArray(w, h, baPlane), other ? MapGrid8.FromArray(w, h, opPlane) : null);
            }
            else
            {
                // One pass of the picture per plane (the tile encoder takes the rows of one plane in order); the opinion plane only when the first pass met a pixel that needs it.
                bool other = false;
                TileBlock rgBlock = EncodePlane(png, header, memo, 0, ref other);
                TileBlock baBlock = EncodePlane(png, header, memo, 1, ref other);
                TileBlock? opBlock = other ? EncodePlane(png, header, memo, 2, ref other) : null;
                map = new BcColourMap(MapGrid16.FromTiles(rgBlock), MapGrid16.FromTiles(baBlock), opBlock == null ? null : MapGrid8.FromTiles(opBlock));
            }
            MapLog.Info($"[Maps] {name}: {map.Describe()} ({header.Describe()}), {sw.ElapsedMilliseconds} ms.");
            return map;
        }
        catch (OutOfMemoryException)
        {
            problem = $"{name}: not enough memory to read it ([Maps] Compact Maps = Auto keeps big maps as compressed tiles).";
            return null;
        }
        catch (Exception e)
        {
            problem = $"{name}: {e.Message}.";
            return null;
        }
    }

    // plane 0: R << 8 | G; 1: B << 8 | A; 2: the opinions (8-bit).
    private static TileBlock EncodePlane(byte[] png, PngHeader header, Memo memo, int plane, ref bool other)
    {
        int w = header.Width;
        bool sawOther = false;
        var row = new byte[4 * w];
        TileBlock block;
        using (PngRowReader reader = PngRowReader.Open(png, header))
        {
            block = TileBlock.Encode(w, plane == 2 ? 1 : 2, false, (y0, rows, band) =>
            {
                if (reader.RowsRead != y0) throw new InvalidOperationException("tile bands must be read in order");
                for (int r = 0; r < rows; r++)
                {
                    reader.ReadRgba8(row, 0);
                    int at = r * w;
                    for (int x = 0, o = 0; x < w; x++, o += 4)
                    {
                        memo.Get(Pack(row[o], row[o + 1], row[o + 2], row[o + 3]), out uint colour, out byte opinion);
                        if (opinion != ColourOpinion.Colour) sawOther = true;
                        band[at + x] = plane == 0 ? (ushort)(colour >> 16) : plane == 1 ? (ushort)colour : opinion;
                    }
                }
            });
        }
        other |= sawOther;
        return block;
    }
}

/// <summary>
/// <c>paintmap.png</c> with its legend <c>paintmap.txt</c>, and <c>mossmap.png</c> (Better Continents 10's "Paintmap File" and "Mossmap File"): the ground mask the game's terrain builder writes
/// for every vertex (<c>WorldGenerator.GetBiomeHeight</c>'s <c>mask</c>: the paint channels the terrain shader reads, the Ashlands lava and the Mistlands moss in its alpha).
/// <list type="bullet">
/// <item>The paint map sets the mask's red, green and blue everywhere it covers, and its alpha where the paint's alpha is not 1 (BC10's <c>ApplyPaintMap</c>). Its legend (<c>mask colour: image
/// colour</c> entries joined with '|') turns an image colour into a mask colour; any other pixel is used as it is. Bilinear.</item>
/// <item>The moss map (grey, or any PNG read as brightness) sets the alpha of the Mistlands ground: the moss.</item>
/// <item>On the Ashlands the lava map keeps the alpha (BC10: the paint first, then the lava).</item>
/// </list>
/// Only for worlds created by BetterWorlds 0.11.2 or later (<see cref="MapsWorldFlags.BcMaps"/>), and each map only when its file is there. Immutable; read by the terrain builder's threads through
/// <see cref="Current"/>.
/// </summary>
public sealed class PaintMapData
{
    public const string PaintFile = MapFiles.Paintmap;
    public const string PaintLegendFile = MapFiles.PaintmapLegend;
    public const string MossFile = MapFiles.Mossmap;

    /// <summary>The paint map (null: none).</summary>
    public BcColourMap? Paint { get; }
    /// <summary>The paint map's legend as read (null without a paint map).</summary>
    public BcColourLegend? PaintLegend { get; }
    /// <summary>The moss map (null: none): 16-bit values as v / 65535, bilinear, the forest map's sampler.</summary>
    public ForestMapData? Moss { get; }
    public MapSquare Square { get; }

    public PaintMapData(BcColourMap? paint, BcColourLegend? paintLegend, ForestMapData? moss, MapSquare square)
    {
        Paint = paint;
        PaintLegend = paintLegend;
        Moss = moss;
        Square = square;
    }

    public bool IsEmpty => Paint == null && Moss == null;

    // ---- the published maps of the loaded world ----------------------------------------------------------------------------

    private static PaintMapData? current;

    /// <summary>The paint and moss maps of the loaded world (null: none, or a world they do not apply to). Published with a volatile write; read once per call on any thread.</summary>
    public static PaintMapData? Current => Volatile.Read(ref current);

    internal static void Publish(PaintMapData? data) => Volatile.Write(ref current, data == null || data.IsEmpty ? null : data);

    private static Func<LavaMapData?>? lavaSource;

    /// <summary>
    /// Where the lava map of the loaded world is read (BetterOceans publishes it; the Director cannot see that module, so the module of the ground maps binds its getter once by reflection). Null: no
    /// lava map is known, and the paint's alpha stands on the Ashlands too.
    /// </summary>
    internal static Func<LavaMapData?>? LavaSource
    {
        get => Volatile.Read(ref lavaSource);
        set => Volatile.Write(ref lavaSource, value);
    }

    // ---- BC10's ApplyPaintMap --------------------------------------------------------------------------------------------------

    /// <summary>
    /// BC10's <c>ApplyPaintMap</c> on the mask the game made for <paramref name="biome"/> at (<paramref name="wx"/>, <paramref name="wz"/>): the paint's red, green and blue, and its alpha when it is
    /// not 1; on the Ashlands the lava map's alpha then wins over the paint's (where the lava map has an opinion: <paramref name="lava"/>, null for none); on the Mistlands the moss map gives the
    /// alpha. Thread safe, no allocation, no Unity object. Returns whether anything was written.
    /// </summary>
    public bool Apply(float wx, float wz, Heightmap.Biome biome, ref Color mask, LavaMapData? lava)
    {
        bool wrote = false;
        float u = Square.Normalize(wx), v = Square.Normalize(wz);
        BcColourMap? paint = Paint;
        if (paint != null && paint.TrySample(u, v, null, out uint p))
        {
            mask.r = (float)(int)(p >> 24) / 255f;
            mask.g = (float)(int)((p >> 16) & 0xFF) / 255f;
            mask.b = (float)(int)((p >> 8) & 0xFF) / 255f;
            byte a = (byte)p;
            if (a != 255)                                                   // BC10: if (paint.a != 1f), and a / 255f is 1 only for 255
            {
                mask.a = (float)(int)a / 255f;
                if (biome == Heightmap.Biome.AshLands && lava != null && lava.TryLavaAt(wx, wz, out float l)) mask.a = l;
            }
            wrote = true;
        }
        ForestMapData? moss = Moss;
        if (moss != null && biome == Heightmap.Biome.Mistlands)
        {
            mask.a = moss.GetValue(u, v);
            wrote = true;
        }
        return wrote;
    }

    // ---- building it -----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The paint map's resolver: a colour its legend lists gives the legend's mask colour, any other its own colour (BC10's <c>ColorGrid.Resolve</c>; a paint legend's targets are always colours).
    /// </summary>
    internal static BcColourMap.Resolver PaintResolver(BcColourLegend legend)
    {
        var table = new Dictionary<uint, uint>();
        foreach (BcColourEntry e in legend.Entries)
            if (!table.ContainsKey(e.Image.Packed)) table.Add(e.Image.Packed, e.Target.Packed);
        return (uint pixel, out uint colour, out byte opinion) =>
        {
            opinion = ColourOpinion.Colour;
            colour = table.TryGetValue(pixel, out uint target) ? target : pixel;
        };
    }

    /// <summary>
    /// Builds the paint and moss maps of a world from the square its maps cover, its files (null: not there) and <paramref name="allowed"/> (its <see cref="MapsWorldFlags.BcMaps"/>). One line per map
    /// for the log and the status in <paramref name="lines"/>; a picture that cannot be read is reported through <see cref="MapDecodeFailure"/> (a client of a server that could read it is refused) and
    /// left out. Pure apart from that report: bytes in, maps out. Never throws.
    /// </summary>
    public static PaintMapData? Build(MapSquare square, byte[]? paintPng, string? paintLegendText, byte[]? mossPng, bool allowed, List<string> lines)
    {
        BcColourMap? paint = null;
        BcColourLegend? legend = null;
        ForestMapData? moss = null;
        try
        {
            if (paintPng != null)
            {
                if (!allowed) lines.Add($"{PaintFile} NOT USED: this world was made before BetterWorlds 0.11.2 and keeps the ground paint it was generated with");
                else
                {
                    legend = BcLegends.ParsePaint(paintLegendText);
                    MapDecodeFailure.Resolve(PaintFile);
                    paint = BcColourMap.Load(paintPng, PaintFile, PaintResolver(legend), out string? problem);
                    if (paint == null)
                    {
                        MapDecodeFailure.Report(PaintFile, problem ?? $"{PaintFile} could not be read", "The game's own ground paint applies.");
                        lines.Add($"{PaintFile} UNREADABLE: the game's own ground paint applies");
                    }
                    else
                        lines.Add($"{PaintFile} {paint.Describe()}, {DescribeLegend(legend, paintLegendText != null, PaintLegendFile)}: the ground paint (red, green, blue; alpha where it is not opaque) follows it");
                }
            }
            if (mossPng != null)
            {
                if (!allowed) lines.Add($"{MossFile} NOT USED: this world was made before BetterWorlds 0.11.2 and keeps the moss it was generated with");
                else
                {
                    MapDecodeFailure.Resolve(MossFile);
                    MapGrid16? grid = MapLoader.Grey16(mossPng, MossFile, out string? problem);
                    if (grid == null)
                    {
                        MapDecodeFailure.Report(MossFile, problem ?? $"{MossFile} could not be read", "The game's own Mistlands moss applies.");
                        lines.Add($"{MossFile} UNREADABLE: the game's own Mistlands moss applies");
                    }
                    else
                    {
                        moss = new ForestMapData(grid);
                        lines.Add($"{MossFile} {grid.Describe()}: the Mistlands ground's moss follows it (white = moss)");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            lines.Add($"paint and moss maps could not be set up ({ex.Message}): the game's own ground applies");
            return null;
        }
        var data = new PaintMapData(paint, legend, moss, square);
        return data.IsEmpty ? null : data;
    }

    /// <summary>"paintmap.txt: 3 entries, 1 warning" / "no paintmap.txt (every colour is used as it is)" / "paintmap.txt LOST: ...".</summary>
    internal static string DescribeLegend(BcColourLegend legend, bool hadFile, string file)
    {
        if (legend.Broken != null) return $"{file} LOST ({legend.Broken}): every colour is used as it is";
        if (!hadFile) return legend.IsDefault ? $"no {file} (the built-in legend)" : $"no {file} (every colour is used as it is)";
        string warn = legend.Warnings.Count == 0 ? "" : $", {legend.Warnings.Count} unreadable colour(s) read as transparent black ({legend.Warnings[0]})";
        return $"{file}: {legend.Entries.Count} entr{(legend.Entries.Count == 1 ? "y" : "ies")}{(legend.IsDefault ? " (the built-in legend)" : "")}{warn}";
    }
}
