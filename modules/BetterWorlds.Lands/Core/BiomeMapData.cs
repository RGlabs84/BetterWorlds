using System;
using System.Security.Cryptography;
using BetterWorlds.Director.Core.AltBiomes;
using BetterWorlds.Director.Core.Ewd;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// Immutable biomemap.png (Better Continents colour convention, the colours of tools/palette.js / BetterContinents.gpl) classified
/// once at load time into one biome id per pixel, so a lookup from a worldgen thread is a single array read: nearest pixel, no
/// colour blending at biome borders, no allocation, no locks.
///
/// A pixel in one of the 32 alt-biome colours is two things at once (ALTBIOMES-DESIGN 2.2): the BASE biome of its parent (what <see cref="Lookup"/> returns,
/// as ever) and an ALT biome to plant (<see cref="AltAt"/>: 0 = none, 1..32 = the place in <see cref="AltBiomePalette"/> + 1). The alt plane exists only when
/// the map has an alt pixel (one more byte per pixel then). Mushroom, Lantern and Menhir take the base biome Meadows and Bones takes Swamp, as before.
///
/// Placement is identical to <see cref="HeightmapData"/> (same square, top row = north, corner-aligned pixel centres).
/// The planes are flat byte arrays up to 8192 px across and compressed tiles above (<see cref="MapGrid8"/>, read by <see cref="MapLoader.Classified"/>); a tiled map reads the same ids, but the in-game brush
/// (which edits flat arrays) is not offered on it (<see cref="Tiled"/>).
/// Pure black (Biome: None) means "no opinion": the game's own biome is kept there.
///
/// Expand World Data biomes (0.11.2): a pixel of a colour listed in <c>biomemap_names.json</c> (<see cref="EwdBiomeLegend"/>, matched exactly) gets the id <see cref="EwdBase"/> plus its place in the legend.
/// The id is not a biome by itself: the world state turns it into the bit EWD gives that NAME right now (<see cref="LandsWorldState.BiomeOf"/>), or None (no opinion) when EWD does not know it.
/// </summary>
internal sealed class BiomeMapData
{
    /// <summary>Biome ids stored in <see cref="ids"/>; 0 = None. Ids from <see cref="EwdBase"/> up are the entries of the EWD legend.</summary>
    internal enum Id : byte { None = 0, Meadows, BlackForest, Swamp, Mountain, Plains, Mistlands, AshLands, DeepNorth, Ocean }

    /// <summary>The id of the first entry of the EWD legend (<c>biomemap_names.json</c>); entry i is <c>EwdBase + i</c>.</summary>
    internal const int EwdBase = 10;

    /// <summary>True for an id of the EWD legend.</summary>
    internal static bool IsEwd(Id id) => (int)id >= EwdBase;

    private static readonly byte[] PaletteR = { 0, 0, 127, 255, 255, 127, 255, 0, 0 };
    private static readonly byte[] PaletteG = { 255, 127, 127, 255, 255, 127, 0, 255, 0 };
    private static readonly byte[] PaletteB = { 0, 0, 0, 255, 0, 127, 0, 255, 255 };
    // index i of the palette arrays is Id (i + 1)

    public readonly int Width;
    public readonly int Height;
    public readonly HeightmapParams Parameters;
    // Flat storage (ids/alts) or tiles (idsT/altsT), never both for one plane; the flat path is the original array read.
    private readonly byte[]? ids;
    private readonly byte[]? alts;
    private readonly MapGrid8? idsT;
    private readonly MapGrid8? altsT;
    private readonly float invSide;

    /// <summary>Pixels that carry an alt biome (0 when the map has none).</summary>
    public readonly int AltPixels;
    /// <summary>Bit i set: the alt biome at <see cref="AltBiomePalette"/> index i is painted somewhere.</summary>
    public readonly uint AltMask;

    private BiomeMapData(int width, int height, byte[] ids, byte[]? alts, HeightmapParams placement)
    {
        Width = width;
        Height = height;
        Parameters = placement;
        this.ids = ids;
        invSide = 1f / placement.Side;
        if (alts != null)
        {
            int n = 0;
            uint mask = 0;
            long count = (long)width * height;
            for (long i = 0; i < count; i++)
            {
                byte a = alts[i];
                if (a == 0) continue;
                n++;
                if (a <= AltBiomePalette.Count) mask |= 1u << (a - 1);
            }
            if (n == 0) alts = null;                 // an all-zero plane is no plane
            AltPixels = n;
            AltMask = mask;
        }
        this.alts = alts;
    }

    // Planes read by MapLoader.Classified: flat arrays are used as they are (the same arrays the constructor above takes), tiles stay tiles.
    private BiomeMapData(MapGrid8 idGrid, MapGrid8? altGrid, HeightmapParams placement)
    {
        Width = idGrid.Width;
        Height = idGrid.Height;
        Parameters = placement;
        invSide = 1f / placement.Side;
        ids = idGrid.FlatValues;
        if (ids == null) idsT = idGrid;
        if (altGrid != null)
        {
            int n = 0;
            uint mask = 0;
            var row = new byte[Width];
            for (int y = 0; y < Height; y++)
            {
                altGrid.CopyRow(y, row, 0);
                for (int x = 0; x < row.Length; x++)
                {
                    byte a = row[x];
                    if (a == 0) continue;
                    n++;
                    if (a <= AltBiomePalette.Count) mask |= 1u << (a - 1);
                }
            }
            if (n == 0) altGrid = null;               // an all-zero plane is no plane
            AltPixels = n;
            AltMask = mask;
        }
        if (altGrid != null)
        {
            alts = altGrid.FlatValues;
            if (alts == null) altsT = altGrid;
        }
        if (ids == null && idsT == null) throw new ArgumentException("biome ids do not match the image size");
    }

    /// <summary>
    /// Builds a map from the planes <see cref="MapLoader.Classified"/> read (ids; alt biomes or null when no pixel has one). Flat planes are used as they are, tiled ones stay tiled. Takes ownership of the grids.
    /// </summary>
    internal static BiomeMapData FromGrids(MapGrid8 idGrid, MapGrid8? altGrid, HeightmapParams placement)
    {
        if (idGrid == null) throw new ArgumentNullException(nameof(idGrid));
        if (altGrid != null && (altGrid.Width != idGrid.Width || altGrid.Height != idGrid.Height)) throw new ArgumentException("alt biome plane does not match the image size");
        return new BiomeMapData(idGrid, altGrid, placement);
    }

    /// <summary>The Classified callback: <c>id | alt &lt;&lt; 8</c> of one colour, exactly what <see cref="ClassifyPixel"/> says.</summary>
    internal static int ClassifyPacked(byte r, byte g, byte b)
    {
        int id = (int)ClassifyPixel(r, g, b, out int alt);
        return id | (alt << 8);
    }

    /// <summary>
    /// The Classified callback of a map with an EWD legend: a colour the legend lists (exactly) is that entry's id, anything else is classified as ever. Without a legend (or an empty one) it is
    /// <see cref="ClassifyPacked"/> itself, so a map without EWD biomes reads exactly as before.
    /// </summary>
    internal static Func<byte, byte, byte, int> ClassifierFor(EwdBiomeLegend? legend)
    {
        if (legend == null || legend.IsEmpty) return ClassifyPacked;
        return (r, g, b) =>
        {
            int i = legend.IndexOfRgb((r << 16) | (g << 8) | b);
            return i >= 0 && i < 256 - EwdBase ? EwdBase + i : ClassifyPacked(r, g, b);
        };
    }

    /// <summary>The id of one colour (<see cref="ClassifyPixel"/>, with the EWD legend's exact colours first).</summary>
    internal static Id ClassifyPixel(int r, int g, int b, EwdBiomeLegend? legend, out int alt)
    {
        if (legend != null && !legend.IsEmpty)
        {
            int i = legend.IndexOfRgb(((r & 255) << 16) | ((g & 255) << 8) | (b & 255));
            if (i >= 0 && i < 256 - EwdBase) { alt = 0; return (Id)(EwdBase + i); }
        }
        return ClassifyPixel(r, g, b, out alt);
    }

    /// <summary>
    /// A colour the biome map already gives a meaning, so an EWD legend may not use it (CONTRACT 0.11.2 format 3): black (no opinion: every channel below 8), one of the nine base colours, one of the 32
    /// alt-biome colours. (<c>R &lt;&lt; 16 | G &lt;&lt; 8 | B</c>.)
    /// </summary>
    internal static bool IsReservedColour(int rgb)
    {
        rgb &= 0xFFFFFF;
        if (EwdBiomeLegend.IsBlack(rgb)) return true;
        return Exact.ContainsKey(rgb) || AltBiomePalette.IndexOfRgb(rgb) >= 0;
    }

    /// <summary>True when the planes are held as compressed tiles (the map is more than 8192 px across): lookups work, editing in game does not.</summary>
    public bool Tiled => ids == null;

    /// <summary>True when at least one pixel carries an alt biome.</summary>
    public bool HasAlt => alts != null || altsT != null;

    /// <summary>The alt plane itself (null when there is none, and for a tiled map: see <see cref="AltPlaneIdentity"/>). Immutable: two maps that share the same plane object carry the same alt biomes.</summary>
    internal byte[]? AltPlane => alts;

    /// <summary>The object that stands for the alt plane (the flat array, or the tiled grid), null when there is none: two maps with the same identity carry the same alt biomes.</summary>
    internal object? AltPlaneIdentity => (object?)alts ?? altsT;

    /// <summary>How many pixels of the alt plane hold a value from <paramref name="lo"/> to <paramref name="hi"/>.</summary>
    internal long CountAltValues(int lo, int hi)
    {
        long n = 0;
        if (alts != null)
        {
            long count = Math.Min(alts.Length, (long)Width * Height);
            for (long i = 0; i < count; i++) if (alts[i] >= lo && alts[i] <= hi) n++;
        }
        else if (altsT != null)
        {
            var row = new byte[Width];
            for (int y = 0; y < Height; y++)
            {
                altsT.CopyRow(y, row, 0);
                for (int x = 0; x < row.Length; x++) if (row[x] >= lo && row[x] <= hi) n++;
            }
        }
        return n;
    }

    /// <summary>Feeds the alt plane (Width * Height bytes, row by row) into a hash; the same bytes whether the plane is flat or tiled.</summary>
    internal void HashAltPlane(HashAlgorithm hash)
    {
        if (alts != null) hash.TransformBlock(alts, 0, (int)Math.Min((long)alts.Length, (long)Width * Height), null, 0);
        else if (altsT != null)
        {
            var row = new byte[Width];
            for (int y = 0; y < Height; y++)
            {
                altsT.CopyRow(y, row, 0);
                hash.TransformBlock(row, 0, row.Length, null, 0);
            }
        }
    }

    /// <summary>Builds a map from already classified ids (one per pixel, row-major, top row = north). Takes ownership of the array.</summary>
    internal static BiomeMapData FromIds(int width, int height, byte[] ids, HeightmapParams placement)
        => FromPlanes(width, height, ids, null, placement);

    /// <summary>
    /// Builds a map from the biome ids and the optional alt plane (0 = none, 1..32 = alt biome index + 1; null = no alt pixel). Takes ownership of the arrays.
    /// A plane that is all zeros is dropped (the map then shares nothing with an alt map).
    /// </summary>
    internal static BiomeMapData FromPlanes(int width, int height, byte[] ids, byte[]? alts, HeightmapParams placement)
    {
        if (width < 1 || height < 1 || ids == null || ids.Length < (long)width * height) throw new ArgumentException("biome ids do not match the image size");
        if (alts != null && alts.Length < (long)width * height) throw new ArgumentException("alt biome plane does not match the image size");
        return new BiomeMapData(width, height, ids, alts, placement);
    }

    /// <summary>A copy of the ids (the instance is immutable; edits work on a copy).</summary>
    internal byte[] CopyIds()
    {
        if (ids != null) return (byte[])ids.Clone();
        return CopyPlane(idsT!);
    }

    /// <summary>A copy of the alt plane (null when the map has none).</summary>
    internal byte[]? CopyAlts()
    {
        if (alts != null) return (byte[])alts.Clone();
        return altsT == null ? null : CopyPlane(altsT);
    }

    private byte[] CopyPlane(MapGrid8 plane)
    {
        var copy = new byte[(long)Width * Height];
        var row = new byte[Width];
        for (int y = 0; y < Height; y++)
        {
            plane.CopyRow(y, row, 0);
            Array.Copy(row, 0, copy, (long)y * Width, Width);
        }
        return copy;
    }

    /// <summary>As <see cref="HeightmapData"/>'s DiffBox: false when the maps cannot be compared, otherwise the bounding box of the pixels that differ in the biome ids OR in the alt biomes.</summary>
    internal static bool DiffBox(BiomeMapData a, BiomeMapData b, out int minX, out int minY, out int maxX, out int maxY)
    {
        minX = minY = int.MaxValue; maxX = maxY = -1;
        if (a.Width != b.Width || a.Height != b.Height || !a.Parameters.Equals(b.Parameters)) return false;
        if (ReferenceEquals(a.ids, b.ids) && ReferenceEquals(a.idsT, b.idsT) && ReferenceEquals(a.alts, b.alts) && ReferenceEquals(a.altsT, b.altsT)) return true;
        if (a.Tiled || b.Tiled) return DiffBoxTiled(a, b, out minX, out minY, out maxX, out maxY);
        bool sameIds = ReferenceEquals(a.ids, b.ids);
        bool sameAlts = ReferenceEquals(a.alts, b.alts) || (a.alts == null && b.alts == null);
        for (int y = 0; y < a.Height; y++)
        {
            int row = y * a.Width;
            for (int x = 0; x < a.Width; x++)
            {
                int i = row + x;
                bool differs = (!sameIds && a.ids![i] != b.ids![i])
                               || (!sameAlts && (a.alts == null ? (byte)0 : a.alts[i]) != (b.alts == null ? (byte)0 : b.alts[i]));
                if (!differs) continue;
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
            }
        }
        return true;
    }

    // At least one of the maps is held as tiles: compare row by row through the grids (a flat plane is read as it is). A flat and a tiled map of the same size cannot be told apart cheaply,
    // so they compare row by row too; nothing here is on a hot path (a load or a reload).
    private static bool DiffBoxTiled(BiomeMapData a, BiomeMapData b, out int minX, out int minY, out int maxX, out int maxY)
    {
        minX = minY = int.MaxValue; maxX = maxY = -1;
        int w = a.Width;
        var ra = new byte[w];
        var rb = new byte[w];
        for (int y = 0; y < a.Height; y++)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                if (!a.CopyPlaneRow(pass == 1, y, ra) & !b.CopyPlaneRow(pass == 1, y, rb)) continue;     // neither map has this plane: nothing to compare
                for (int x = 0; x < w; x++)
                {
                    if (ra[x] == rb[x]) continue;
                    if (x < minX) minX = x; if (x > maxX) maxX = x;
                    if (y < minY) minY = y; if (y > maxY) maxY = y;
                }
            }
        }
        return true;
    }

    /// <summary>Copies a row of the ids (or the alt plane) into <paramref name="dst"/>; an absent alt plane gives zeros and false.</summary>
    private bool CopyPlaneRow(bool altPlane, int y, byte[] dst)
    {
        if (!altPlane)
        {
            if (ids != null) Array.Copy(ids, (long)y * Width, dst, 0, Width);
            else idsT!.CopyRow(y, dst, 0);
            return true;
        }
        if (alts != null) { Array.Copy(alts, (long)y * Width, dst, 0, Width); return true; }
        if (altsT != null) { altsT.CopyRow(y, dst, 0); return true; }
        Array.Clear(dst, 0, dst.Length);
        return false;
    }

    /// <summary>The Better Continents legend colour of a biome id (None = black = no opinion).</summary>
    internal static void ColorOf(Id id, out byte r, out byte g, out byte b)
    {
        int i = (int)id - 1;
        if (i < 0 || i >= PaletteR.Length) { r = g = b = 0; return; }
        r = PaletteR[i]; g = PaletteG[i]; b = PaletteB[i];
    }

    /// <summary><see cref="ColorOf(Id, out byte, out byte, out byte)"/>, with an EWD id's colour from <paramref name="legend"/> (black when it has no such entry).</summary>
    internal static void ColorOf(Id id, EwdBiomeLegend? legend, out byte r, out byte g, out byte b)
    {
        if (!IsEwd(id)) { ColorOf(id, out r, out g, out b); return; }
        int i = (int)id - EwdBase;
        if (legend == null || i >= legend.Entries.Count) { r = g = b = 0; return; }
        EwdBiomeLegend.Entry e = legend.Entries[i];
        r = e.R; g = e.G; b = e.B;
    }

    /// <summary>How many pixels hold an EWD id (0 for a map without any; a tiled map is counted row by row).</summary>
    internal long CountEwdPixels() => CountIds(EwdBase, 255);

    private long CountIds(int lo, int hi)
    {
        long n = 0;
        if (ids != null)
        {
            long count = Math.Min(ids.Length, (long)Width * Height);
            for (long i = 0; i < count; i++) if (ids[i] >= lo && ids[i] <= hi) n++;
        }
        else if (idsT != null)
        {
            var row = new byte[Width];
            for (int y = 0; y < Height; y++)
            {
                idsT.CopyRow(y, row, 0);
                for (int x = 0; x < row.Length; x++) if (row[x] >= lo && row[x] <= hi) n++;
            }
        }
        return n;
    }

    /// <summary>The map id of a game biome (None for anything that has no legend colour).</summary>
    internal static Id IdOf(Heightmap.Biome biome) => biome switch
    {
        Heightmap.Biome.Meadows => Id.Meadows,
        Heightmap.Biome.BlackForest => Id.BlackForest,
        Heightmap.Biome.Swamp => Id.Swamp,
        Heightmap.Biome.Mountain => Id.Mountain,
        Heightmap.Biome.Plains => Id.Plains,
        Heightmap.Biome.Mistlands => Id.Mistlands,
        Heightmap.Biome.AshLands => Id.AshLands,
        Heightmap.Biome.DeepNorth => Id.DeepNorth,
        Heightmap.Biome.Ocean => Id.Ocean,
        _ => Id.None
    };

    // The 32 Better Continents alt-biome colours, their order and their parents are AltBiomePalette's (the game's list order; one source of truth with the Studio's palette.js,
    // BetterContinents.gpl and BC10's palette.json, checked by the offline tests). A biomemap is a BASE-biome map, so an alt colour must classify as its parent: nearest-colour
    // snapping to the nine base colours sends e.g. Peaceful Meadows (173,255,218) to DeepNorth/Mountain, Dark Meadows to BlackForest and Mushroom to Mistlands.
    // The four multi-biome alts (Mushroom, Lantern, Bones, Menhir) plant on several bases; they resolve to the FIRST base biome (Mushroom/Lantern/Menhir -> Meadows, Bones -> Swamp).
    // Immutable after the static constructor, so safe from any thread.
    private static readonly Id[] AltParent = BuildAltParents();

    private static Id[] BuildAltParents()
    {
        var parents = new Id[AltBiomePalette.Count];
        for (int i = 0; i < parents.Length; i++) parents[i] = IdOf(AltBiomePalette.FirstParent(i));
        return parents;
    }

    /// <summary>Exact base colour (0xRRGGBB) -> biome: the nine base colours. Built once, never modified afterwards.</summary>
    private static readonly System.Collections.Generic.Dictionary<int, Id> Exact = BuildExactTable();

    private static System.Collections.Generic.Dictionary<int, Id> BuildExactTable()
    {
        var map = new System.Collections.Generic.Dictionary<int, Id>(16);
        for (int i = 0; i < PaletteR.Length; i++) map[(PaletteR[i] << 16) | (PaletteG[i] << 8) | PaletteB[i]] = (Id)(i + 1);
        return map;
    }

    /// <summary>
    /// BC convention: pure black is "None". Otherwise: an exact legend colour (base or alt, an alt maps to its parent biome); else an alt colour
    /// within 20 RGB units (anti-aliased borders) if it is closer than any base colour; else the nearest of the nine base colours.
    /// </summary>
    internal static Id Classify(int r, int g, int b) => ClassifyPixel(r, g, b, out _);

    /// <summary>
    /// <see cref="Classify"/> with the alt biome the colour carries: <paramref name="alt"/> is 0 for none, or the alt biome's place in <see cref="AltBiomePalette"/> plus 1 (1..32;
    /// the same numbers <see cref="AltAt"/> returns and <see cref="AltColor"/> takes). The base biome is exactly what <see cref="Classify"/> always returned.
    /// </summary>
    internal static Id ClassifyPixel(int r, int g, int b, out int alt)
    {
        alt = 0;
        if (r < 8 && g < 8 && b < 8) return Id.None;
        int key = ((r & 255) << 16) | ((g & 255) << 8) | (b & 255);
        if (Exact.TryGetValue(key, out Id exact)) return exact;
        int exactAlt = AltBiomePalette.IndexOfRgb(key);
        if (exactAlt >= 0) { alt = exactAlt + 1; return AltParent[exactAlt]; }

        int best = 0;
        int bestD = int.MaxValue;
        for (int i = 0; i < PaletteR.Length; i++)
        {
            int dr = PaletteR[i] - r, dg = PaletteG[i] - g, db = PaletteB[i] - b;
            int d = dr * dr + dg * dg + db * db;
            if (d < bestD) { bestD = d; best = i; }
        }

        // an alt colour within 20 RGB units (anti-aliased borders), if it is at least as close as the nearest base colour
        int near = AltBiomePalette.Match(r, g, b, out int altD);
        if (near >= 0 && altD <= bestD) { alt = near + 1; return AltParent[near]; }

        return (Id)(best + 1);
    }

    /// <summary>The file colour of an alt biome by the numbers of <see cref="AltAt"/> (1..32); black for anything else.</summary>
    internal static void AltColor(int alt, out byte r, out byte g, out byte b)
    {
        if (alt < 1 || alt > AltBiomePalette.Count) { r = g = b = 0; return; }
        int rgb = AltBiomePalette.RgbOf(alt - 1);
        r = (byte)(rgb >> 16); g = (byte)(rgb >> 8); b = (byte)rgb;
    }

    /// <summary>The base biome an alt biome takes in biomemap.png (its first parent), by the numbers of <see cref="AltAt"/> (1..32); None for anything else.</summary>
    internal static Id AltParentId(int alt) => alt >= 1 && alt <= AltParent.Length ? AltParent[alt - 1] : Id.None;

    /// <summary>
    /// True when a colour is one of the nine base colours or black, within <paramref name="toleranceSq"/> (squared RGB distance). Used by the alt-biome overlay to
    /// stay quiet about pixels that are base biome paint, so one image can serve as biomemap.png and altbiomemap.png.
    /// </summary>
    internal static bool NearBaseColor(int r, int g, int b, int toleranceSq)
    {
        if (r * r + g * g + b * b <= toleranceSq) return true;
        for (int i = 0; i < PaletteR.Length; i++)
        {
            int dr = PaletteR[i] - r, dg = PaletteG[i] - g, db = PaletteB[i] - b;
            if (dr * dr + dg * dg + db * db <= toleranceSq) return true;
        }
        return false;
    }

    public static BiomeMapData FromImage(PngImage image, HeightmapParams placement, EwdBiomeLegend? legend = null)
    {
        byte[] rgb = image.ToRgb8();
        int count = image.Width * image.Height;
        var result = new byte[count];
        byte[]? alts = null;
        // Anti-aliased borders and palette images repeat colours heavily; a one-entry cache removes most of the distance work.
        int lastKey = -1;
        byte lastId = 0, lastAlt = 0;
        for (int p = 0, o = 0; p < count; p++, o += 3)
        {
            int key = (rgb[o] << 16) | (rgb[o + 1] << 8) | rgb[o + 2];
            if (key != lastKey)
            {
                lastKey = key;
                lastId = (byte)ClassifyPixel(rgb[o], rgb[o + 1], rgb[o + 2], legend, out int alt);
                lastAlt = (byte)alt;
            }
            result[p] = lastId;
            if (lastAlt != 0)
            {
                alts ??= new byte[count];            // the plane exists only once an alt pixel is met (every earlier pixel had none)
                alts[p] = lastAlt;
            }
        }
        return new BiomeMapData(image.Width, image.Height, result, alts, placement);
    }

    /// <summary>True when (wx, wz) lies inside the square the image covers.</summary>
    public bool Covers(float wx, float wz)
    {
        float u = wx * invSide + 0.5f;
        float v = 0.5f - wz * invSide;
        return u >= 0f && u <= 1f && v >= 0f && v <= 1f;
    }

    /// <summary>Like <see cref="Covers"/> but with a margin (metres) around the square.</summary>
    public bool CoversWithMargin(float wx, float wz, float margin)
    {
        float m = margin * invSide;
        float u = wx * invSide + 0.5f;
        float v = 0.5f - wz * invSide;
        return u >= -m && u <= 1f + m && v >= -m && v <= 1f + m;
    }

    /// <summary>Biome id at (wx, wz); None when outside the image or on a black pixel.</summary>
    public Id Lookup(float wx, float wz)
    {
        if (!PixelAt(wx, wz, out int x, out int y)) return Id.None;
        byte[]? flat = ids;
        return (Id)(flat != null ? flat[y * Width + x] : idsT!.Get(x, y));
    }

    /// <summary>
    /// The alt biome painted at (wx, wz): 0 for none (outside the image, a pixel without one, or a map without an alt plane), else the place in <see cref="AltBiomePalette"/> plus 1.
    /// The same pixel <see cref="Lookup"/> reads. Thread safe, no allocation.
    /// </summary>
    public byte AltAt(float wx, float wz)
    {
        byte[]? plane = alts;
        MapGrid8? tiles = altsT;
        if (plane == null && tiles == null) return 0;
        if (!PixelAt(wx, wz, out int x, out int y)) return 0;
        return plane != null ? plane[y * Width + x] : tiles!.Get(x, y);
    }

    /// <summary>The nearest pixel to (wx, wz), or false outside the image (the one place that decides which pixel a position reads).</summary>
    private bool PixelAt(float wx, float wz, out int x, out int y)
    {
        float u = wx * invSide + 0.5f;
        float v = 0.5f - wz * invSide;
        x = y = 0;
        if (!(u >= 0f && u <= 1f && v >= 0f && v <= 1f)) return false;
        x = (int)(u * (Width - 1) + 0.5f);
        y = (int)(v * (Height - 1) + 0.5f);
        if (x > Width - 1) x = Width - 1;
        if (y > Height - 1) y = Height - 1;
        return true;
    }

    public static Heightmap.Biome ToBiome(Id id) => id switch
    {
        Id.Meadows => Heightmap.Biome.Meadows,
        Id.BlackForest => Heightmap.Biome.BlackForest,
        Id.Swamp => Heightmap.Biome.Swamp,
        Id.Mountain => Heightmap.Biome.Mountain,
        Id.Plains => Heightmap.Biome.Plains,
        Id.Mistlands => Heightmap.Biome.Mistlands,
        Id.AshLands => Heightmap.Biome.AshLands,
        Id.DeepNorth => Heightmap.Biome.DeepNorth,
        Id.Ocean => Heightmap.Biome.Ocean,
        _ => Heightmap.Biome.None
    };
}
