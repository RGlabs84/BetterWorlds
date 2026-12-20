// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// A heightmap's pixel values, 16-bit with optional fine heights (<see cref="FineHeights"/>), flat or as compressed tiles, sampled the way BetterLands' heightmap has always been: bilinear between pixel centres
/// on the pixel grid <c>px = u * (Width - 1)</c>. <see cref="SampleNorm"/> returns the normalised height 0 to 1 (the caller multiplies by Heightmap Amount). Without a fine file the arithmetic is exactly the
/// old one (the pixels as floats, blended, times 1/65535), so a world that has no fine file reads bit for bit as before.
/// Immutable and safe on HeightmapBuilder worker threads.
/// </summary>
public sealed class HeightGrid
{
    public MapGrid16 Coarse { get; }
    /// <summary>The fine bytes, or null.</summary>
    public MapGrid8? Fine { get; }
    /// <summary>The bits of the fine byte the file uses (1 to 8); 0 with no fine file.</summary>
    public int FineBits { get; }

    public int Width => Coarse.Width;
    public int Height => Coarse.Height;
    public bool HasFine => Fine != null;

    public HeightGrid(MapGrid16 coarse, MapGrid8? fine = null, int fineBits = 0)
    {
        if (coarse == null) throw new ArgumentNullException(nameof(coarse));
        if (fine != null && (fine.Width != coarse.Width || fine.Height != coarse.Height)) throw new ArgumentException("the fine heights must be the heightmap's size");
        Coarse = coarse;
        Fine = fine;
        FineBits = fine == null ? 0 : fineBits;
    }

    /// <summary>A heightmap from an array of 16-bit values (row-major, row 0 = north), without fine heights.</summary>
    public static HeightGrid FromArray(int width, int height, ushort[] values) => new HeightGrid(MapGrid16.FromArray(width, height, values));

    /// <summary>
    /// The normalised height at pixel coordinates (<paramref name="px"/>, <paramref name="py"/>) (<c>u * (Width - 1)</c> and <c>v * (Height - 1)</c>, v = 0 at the north): 0 to 1, or, with fine heights,
    /// N / 16776960. Coordinates outside the picture are clamped to its edge pixels; the caller has checked the point is inside the square.
    /// </summary>
    public float SampleNorm(float px, float py)
    {
        int width = Width, height = Height;
        int x0 = (int)px;
        int y0 = (int)py;
        if (x0 > width - 1) x0 = width - 1;
        if (y0 > height - 1) y0 = height - 1;
        if (x0 < 0) x0 = 0;
        if (y0 < 0) y0 = 0;
        int x1 = x0 + 1 < width ? x0 + 1 : x0;
        int y1 = y0 + 1 < height ? y0 + 1 : y0;
        float fx = px - x0;
        float fy = py - y0;

        Coarse.Quad(x0, x1, y0, y1, out ushort c00, out ushort c10, out ushort c01, out ushort c11);
        MapGrid8? fine = Fine;
        if (fine == null)
        {
            float v00 = c00, v10 = c10, v01 = c01, v11 = c11;
            float top = v00 + (v10 - v00) * fx;
            float bottom = v01 + (v11 - v01) * fx;
            return (top + (bottom - top) * fy) * (1f / 65535f);
        }
        fine.Quad(x0, x1, y0, y1, out byte f00, out byte f10, out byte f01, out byte f11);
        return FineHeights.BlendFine(c00, f00, c10, f10, c01, f01, c11, f11, fx, fy);
    }

    /// <summary>"8001 x 8001, flat, 128 MB; fine heights 4 bits (flat, 64 MB)".</summary>
    public string Describe()
        => Coarse.Describe() + (Fine == null ? "" : $"; fine heights {FineBits} bits ({Fine.Describe()})");

    /// <summary>Bytes held now (both grids).</summary>
    public long HeldBytes => Coarse.HeldBytes + (Fine?.HeldBytes ?? 0);

    /// <summary>
    /// As <see cref="MapGrid16.DiffBox"/> for the heights AND the fine bytes: false when the two cannot be compared; otherwise true with the box of the pixels where either differs.
    /// </summary>
    public static bool DiffBox(HeightGrid a, HeightGrid b, out int minX, out int minY, out int maxX, out int maxY)
    {
        if (!MapGrid16.DiffBox(a.Coarse, b.Coarse, out minX, out minY, out maxX, out maxY)) return false;
        if (a.Fine == null && b.Fine == null) return true;
        if (a.Fine == null || b.Fine == null)
        {
            // Fine heights appeared or disappeared: every pixel with a non-zero fine byte changed (a zero fine byte reads the same as no fine file).
            MapGrid8 g = a.Fine ?? b.Fine!;
            var row = new byte[g.Width];
            for (int y = 0; y < g.Height; y++)
            {
                g.CopyRow(y, row, 0);
                for (int x = 0; x < row.Length; x++)
                {
                    if (row[x] == 0) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
            return true;
        }
        if (!MapGrid8.DiffBox(a.Fine, b.Fine, out int fx0, out int fy0, out int fx1, out int fy1)) return false;
        if (fx1 >= fx0)
        {
            if (fx0 < minX) minX = fx0;
            if (fx1 > maxX) maxX = fx1;
            if (fy0 < minY) minY = fy0;
            if (fy1 > maxY) maxY = fy1;
        }
        return true;
    }

    /// <summary>What <see cref="Load"/> made.</summary>
    public sealed class LoadResult
    {
        public HeightGrid? Grid;
        /// <summary>Set when the heightmap itself could not be read (the grid is then null).</summary>
        public string? Problem;
        /// <summary>Lines for the log: why a fine file is not used, what it gives.</summary>
        public readonly List<MapNote> Notes = new List<MapNote>();
    }

    /// <summary>
    /// Reads a heightmap.png and, when <paramref name="fineBytes"/> is given, its heightmap-fine.png (the checks of <see cref="FineHeights.Read"/>). A fine file that cannot be used leaves the heightmap
    /// alone and says why in <see cref="LoadResult.Notes"/>. Maps more than 8192 px across are held as tiles (<see cref="MapsSettings"/>).
    /// </summary>
    public static LoadResult Load(byte[] heightmapBytes, string heightmapName, byte[]? fineBytes, string fineName, float heightmapAmount)
    {
        var result = new LoadResult();
        PngHeader header;
        try
        {
            header = PngHeader.Read(heightmapBytes, heightmapName);
        }
        catch (PngRowsException e)
        {
            result.Problem = $"{heightmapName}: {e.Message}.";
            return result;
        }
        MapGrid8? fine = null;
        int bits = 0;
        if (fineBytes != null)
        {
            FineHeights.Result fr = FineHeights.Read(heightmapBytes, header, heightmapName, fineBytes, fineName, heightmapAmount);
            result.Notes.AddRange(fr.Notes);
            fine = fr.Grid;
            bits = fr.Bits;
        }
        MapGrid16? coarse = MapLoader.Grey16(heightmapBytes, header, heightmapName, out string? problem);
        if (coarse == null)
        {
            result.Problem = problem ?? $"{heightmapName} could not be read.";
            return result;
        }
        if (fine != null && (fine.Width != coarse.Width || fine.Height != coarse.Height))
        {
            result.Notes.Add(new MapNote(MapNoteLevel.Error, $"Fine heights: {fineName} is not used: it is {fine.Width} x {fine.Height} and {heightmapName} is {coarse.Width} x {coarse.Height}."));
            fine = null;
            bits = 0;
        }
        result.Grid = new HeightGrid(coarse, fine, bits);
        return result;
    }
}
