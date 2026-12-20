// Derived from Better Continents 10 (LGPL-2.1).

using System;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// An immutable map of 16-bit values (heights, forest, heat), flat or as compressed tiles (<see cref="MapsSettings"/>): the same values either way. Rows are in FILE order (row 0 = the north), the order
/// BetterLands' heightmap uses. Safe to read from any number of threads (a tile is decoded on its first read by whichever thread asks, and the cache drops it again when the map memory is spent).
/// Built by <see cref="MapLoader"/>, or wrapped around an array with <see cref="FromArray"/>.
/// </summary>
public sealed class MapGrid16
{
    private readonly ushort[]? flat;
    private readonly TileGrid16? tiles;

    public int Width { get; }
    public int Height { get; }
    /// <summary>True when the map is held as compressed tiles.</summary>
    public bool Tiled => tiles != null;

    private MapGrid16(int width, int height, ushort[]? flat, TileGrid16? tiles)
    {
        Width = width;
        Height = height;
        this.flat = flat;
        this.tiles = tiles;
    }

    /// <summary>A flat map around an array (row-major, row 0 = north). The array is used as it is, not copied.</summary>
    public static MapGrid16 FromArray(int width, int height, ushort[] values)
    {
        if (width < 1 || height < 1 || values == null || values.Length < (long)width * height)
            throw new ArgumentException("pixel data does not match its size");
        return new MapGrid16(width, height, values, null);
    }

    internal static MapGrid16 FromTiles(TileBlock block) => new MapGrid16(block.Size, block.Size, null, new TileGrid16(block));

    /// <summary>The array of a flat map (shared, not a copy: do not write to it), or null for a tiled map.</summary>
    public ushort[]? FlatValues => flat;

    public ushort Get(int x, int y) => flat != null ? flat[y * Width + x] : tiles!.Get(x, y);

    /// <summary>The four pixels a bilinear sample reads: (x0, y0), (x1, y0), (x0, y1), (x1, y1), with x1 and y1 at most one past x0 and y0.</summary>
    public void Quad(int x0, int x1, int y0, int y1, out ushort v00, out ushort v10, out ushort v01, out ushort v11)
    {
        ushort[]? f = flat;
        if (f != null)
        {
            int r0 = y0 * Width, r1 = y1 * Width;
            v00 = f[r0 + x0];
            v10 = f[r0 + x1];
            v01 = f[r1 + x0];
            v11 = f[r1 + x1];
            return;
        }
        tiles!.Quad(x0, x1, y0, y1, out v00, out v10, out v01, out v11);
    }

    /// <summary>Row y into <paramref name="dst"/> from <paramref name="offset"/> (Width values).</summary>
    public void CopyRow(int y, ushort[] dst, int offset)
    {
        if (flat != null) Array.Copy(flat, (long)y * Width, dst, offset, Width);
        else tiles!.CopyRow(y, dst, offset);
    }

    /// <summary>Bytes this map holds now: the array of a flat map, the compressed tiles plus the decoded ones of a tiled map.</summary>
    public long HeldBytes => flat != null ? 2L * flat.Length : tiles!.Block.Data.LongLength + (long)tiles.DecodedTiles() * tiles.TileBytes;

    /// <summary>"8001 x 8001, flat, 128 MB" / "16251 x 16251, tiled, 61 MB compressed (53 uniform tiles of 16384)".</summary>
    public string Describe()
    {
        if (flat != null) return $"{Width} x {Height}, flat, {MapLoader.Megabytes(2L * flat.Length)}";
        TileBlock b = tiles!.Block;
        return $"{Width} x {Height}, tiled, {MapLoader.Megabytes(b.Data.LongLength)} compressed ({b.CountOf(TileBlock.Uniform)} uniform tile(s) of {b.Count})";
    }

    /// <summary>Drops every decoded tile of a tiled map (they are decoded again when read); nothing for a flat map.</summary>
    public void DropDecoded() => tiles?.DropAll();

    /// <summary>
    /// Compares two maps pixel by pixel: false when they cannot be compared (different size), otherwise true with the bounding box of the pixels that differ (minX &gt; maxX when they are identical).
    /// </summary>
    public static bool DiffBox(MapGrid16 a, MapGrid16 b, out int minX, out int minY, out int maxX, out int maxY)
    {
        minX = minY = int.MaxValue; maxX = maxY = -1;
        if (a.Width != b.Width || a.Height != b.Height) return false;
        if (ReferenceEquals(a, b)) return true;
        if (a.flat != null && ReferenceEquals(a.flat, b.flat)) return true;
        var ra = new ushort[a.Width];
        var rb = new ushort[a.Width];
        for (int y = 0; y < a.Height; y++)
        {
            a.CopyRow(y, ra, 0);
            b.CopyRow(y, rb, 0);
            for (int x = 0; x < ra.Length; x++)
            {
                if (ra[x] == rb[x]) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        return true;
    }
}

/// <summary>An immutable map of 8-bit values (biome ids, alt planes, fine heights), flat or as compressed tiles. See <see cref="MapGrid16"/>.</summary>
public sealed class MapGrid8
{
    private readonly byte[]? flat;
    private readonly TileGrid8? tiles;

    public int Width { get; }
    public int Height { get; }
    public bool Tiled => tiles != null;

    private MapGrid8(int width, int height, byte[]? flat, TileGrid8? tiles)
    {
        Width = width;
        Height = height;
        this.flat = flat;
        this.tiles = tiles;
    }

    /// <summary>A flat map around an array (row-major, row 0 = north). The array is used as it is, not copied.</summary>
    public static MapGrid8 FromArray(int width, int height, byte[] values)
    {
        if (width < 1 || height < 1 || values == null || values.Length < (long)width * height)
            throw new ArgumentException("pixel data does not match its size");
        return new MapGrid8(width, height, values, null);
    }

    internal static MapGrid8 FromTiles(TileBlock block) => new MapGrid8(block.Size, block.Size, null, new TileGrid8(block));

    public byte[]? FlatValues => flat;

    public byte Get(int x, int y) => flat != null ? flat[y * Width + x] : tiles!.Get(x, y);

    public void Quad(int x0, int x1, int y0, int y1, out byte v00, out byte v10, out byte v01, out byte v11)
    {
        byte[]? f = flat;
        if (f != null)
        {
            int r0 = y0 * Width, r1 = y1 * Width;
            v00 = f[r0 + x0];
            v10 = f[r0 + x1];
            v01 = f[r1 + x0];
            v11 = f[r1 + x1];
            return;
        }
        tiles!.Quad(x0, x1, y0, y1, out v00, out v10, out v01, out v11);
    }

    public void CopyRow(int y, byte[] dst, int offset)
    {
        if (flat != null) Array.Copy(flat, (long)y * Width, dst, offset, Width);
        else tiles!.CopyRow(y, dst, offset);
    }

    public long HeldBytes => flat != null ? flat.LongLength : tiles!.Block.Data.LongLength + (long)tiles.DecodedTiles() * tiles.TileBytes;

    public string Describe()
    {
        if (flat != null) return $"{Width} x {Height}, flat, {MapLoader.Megabytes(flat.LongLength)}";
        TileBlock b = tiles!.Block;
        return $"{Width} x {Height}, tiled, {MapLoader.Megabytes(b.Data.LongLength)} compressed ({b.CountOf(TileBlock.Uniform)} uniform tile(s) of {b.Count})";
    }

    public void DropDecoded() => tiles?.DropAll();

    /// <summary>As <see cref="MapGrid16.DiffBox"/>.</summary>
    public static bool DiffBox(MapGrid8 a, MapGrid8 b, out int minX, out int minY, out int maxX, out int maxY)
    {
        minX = minY = int.MaxValue; maxX = maxY = -1;
        if (a.Width != b.Width || a.Height != b.Height) return false;
        if (ReferenceEquals(a, b)) return true;
        if (a.flat != null && ReferenceEquals(a.flat, b.flat)) return true;
        var ra = new byte[a.Width];
        var rb = new byte[a.Width];
        for (int y = 0; y < a.Height; y++)
        {
            a.CopyRow(y, ra, 0);
            b.CopyRow(y, rb, 0);
            for (int x = 0; x < ra.Length; x++)
            {
                if (ra[x] == rb[x]) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        return true;
    }
}
