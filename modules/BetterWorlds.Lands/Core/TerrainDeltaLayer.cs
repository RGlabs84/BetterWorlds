using System;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// The world-level terrain delta layer: how much a player or the studio raised (+) or lowered (-) the generated ground, in metres, on top of
/// everything else (vanilla terrain or imported heightmap, the elevation profile, mountain ranges). Stored as <c>terrain_delta.png</c>, so a
/// procedural world can be sculpted without baking it into a raster, and no fidelity is lost.
///
/// FILE FORMAT (terrain_delta.png) - read by the game and by the web studio:
///   * PNG, 16-bit greyscale, one sample per pixel (colour type 0, bit depth 16, big-endian samples, no interlace needed).
///   * Placement = the same square as heightmap.png / biomemap.png: it covers 2 * (World Size + Edge Size) metres per side, centred on the
///     world origin (World Size / Edge Size come from heightmap.cfg; defaults 10000 and 500, i.e. 21000 m). Top row = north (+Z), left column =
///     west (-X). The first and last pixel CENTRES lie on the square's edges: pixel (px, py) is at
///         X = (px / (Width - 1) - 0.5) * Side         Z = (0.5 - py / (Height - 1)) * Side
///     The game writes 4096 x 4096 (about 5.1 m per pixel) on a vanilla-sized world and 8192 x 8192 on any bigger world (<see cref="DefaultSizeFor"/>); any size from 2 to 8192 per side is read.
///   * Value: deltaMetres = (sample - 32768) * 0.01. So 32768 means "no change", 0 is -327.68 m, 65535 is +327.67 m, resolution 1 cm.
///   * Between pixel centres the delta is bilinearly interpolated. Outside the square the delta is zero.
///   * Added to the final height in the GetBiomeHeight postfix (priority Normal, i.e. after BetterLands (VeryHigh) and BetterMountains (High)).
///
/// In memory the image is a grid of 64 x 64 pixel tiles; an untouched tile is null (all zero), so a world with a small edit costs a few
/// hundred kilobytes, and publishing an edit copies only the tile REFERENCES plus the tiles that changed (copy on write, see <see cref="DeltaLayerEditor"/>).
/// Instances are immutable: worker threads read them without locks.
/// </summary>
internal sealed class TerrainDeltaLayer
{
    public const int TileShift = 6;
    public const int TileSize = 1 << TileShift;          // 64
    public const ushort Zero = 32768;
    public const float MetresPerUnit = 0.01f;
    public const int DefaultSize = 4096;
    public const int MaxSize = 8192;

    /// <summary>
    /// The pixels per side of a NEW layer for a map square of <paramref name="side"/> metres. The game writes 4096 x 4096 on the vanilla 21000 m square (5.13 m a pixel) and
    /// 8192 x 8192 on any bigger one (4 m on a 32.7 km square, 8 m on a 65 km one, 24.5 m on a 100 km world: the format's limit). A layer that is mostly untouched costs only
    /// its edited 64 x 64 tiles in memory and a few hundred kilobytes as a PNG, which is encoded in the background, so the bigger raster is cheap. An existing
    /// terrain_delta.png keeps the size it has.
    /// </summary>
    public static int DefaultSizeFor(float side) => side > 21000f + 1f ? MaxSize : DefaultSize;
    public const string FileName = LandsFiles.Delta;

    public readonly int Width;
    public readonly int Height;
    public readonly HeightmapParams Parameters;
    public readonly int TilesX;
    public readonly int TilesY;
    /// <summary>True when no tile holds data (the layer changes nothing).</summary>
    public readonly bool IsEmpty;

    private readonly ushort[]?[] tiles;
    private readonly float invSide;
    private readonly int minTileX, maxTileX, minTileY, maxTileY;     // bounding box of the tiles that hold data (fast reject)

    internal TerrainDeltaLayer(int width, int height, HeightmapParams parameters, ushort[]?[] tiles)
    {
        if (width < 2 || height < 2 || width > MaxSize || height > MaxSize) throw new ArgumentException($"delta layer size {width}x{height} is not supported");
        Width = width;
        Height = height;
        Parameters = parameters;
        TilesX = (width + TileSize - 1) >> TileShift;
        TilesY = (height + TileSize - 1) >> TileShift;
        if (tiles.Length != TilesX * TilesY) throw new ArgumentException("tile array does not match the image size");
        this.tiles = tiles;
        invSide = 1f / parameters.Side;

        minTileX = int.MaxValue; minTileY = int.MaxValue; maxTileX = -1; maxTileY = -1;
        for (int ty = 0; ty < TilesY; ty++)
            for (int tx = 0; tx < TilesX; tx++)
            {
                if (tiles[ty * TilesX + tx] == null) continue;
                if (tx < minTileX) minTileX = tx;
                if (tx > maxTileX) maxTileX = tx;
                if (ty < minTileY) minTileY = ty;
                if (ty > maxTileY) maxTileY = ty;
            }
        IsEmpty = maxTileX < 0;
    }

    public static TerrainDeltaLayer CreateEmpty(int width, int height, HeightmapParams parameters)
        => new(width, height, parameters, new ushort[]?[((width + TileSize - 1) >> TileShift) * ((height + TileSize - 1) >> TileShift)]);

    /// <summary>Number of tiles that hold data.</summary>
    public int DataTiles
    {
        get
        {
            int n = 0;
            for (int i = 0; i < tiles.Length; i++) if (tiles[i] != null) n++;
            return n;
        }
    }

    internal ushort[]?[] TileArray => tiles;

    /// <summary>Raw sample at pixel (px, py); <see cref="Zero"/> outside the image or in an empty tile.</summary>
    public ushort Get(int px, int py)
    {
        if ((uint)px >= (uint)Width || (uint)py >= (uint)Height) return Zero;
        ushort[]? t = tiles[(py >> TileShift) * TilesX + (px >> TileShift)];
        return t == null ? Zero : t[((py & (TileSize - 1)) << TileShift) + (px & (TileSize - 1))];
    }

    /// <summary>True when (wx, wz) lies inside the square the image covers.</summary>
    public bool Covers(float wx, float wz)
    {
        float u = wx * invSide + 0.5f;
        float v = 0.5f - wz * invSide;
        return u >= 0f && u <= 1f && v >= 0f && v <= 1f;
    }

    /// <summary>Bilinear delta in metres at (wx, wz); 0 outside the image, in untouched areas, and for NaN. Pure, allocation-free, thread-safe.</summary>
    public float Sample(float wx, float wz)
    {
        if (IsEmpty) return 0f;
        float u = wx * invSide + 0.5f;
        float v = 0.5f - wz * invSide;
        if (!(u >= 0f && u <= 1f && v >= 0f && v <= 1f)) return 0f;

        float px = u * (Width - 1);
        float py = v * (Height - 1);
        int x0 = (int)px, y0 = (int)py;
        if (x0 > Width - 1) x0 = Width - 1;
        if (y0 > Height - 1) y0 = Height - 1;
        int x1 = x0 + 1 < Width ? x0 + 1 : x0;
        int y1 = y0 + 1 < Height ? y0 + 1 : y0;

        // Reject quickly when none of the (up to four) tiles holds data.
        int tx0 = x0 >> TileShift, tx1 = x1 >> TileShift, ty0 = y0 >> TileShift, ty1 = y1 >> TileShift;
        if (tx1 < minTileX || tx0 > maxTileX || ty1 < minTileY || ty0 > maxTileY) return 0f;

        float fx = px - x0, fy = py - y0;
        float v00 = Get(x0, y0), v10 = Get(x1, y0), v01 = Get(x0, y1), v11 = Get(x1, y1);
        float top = v00 + (v10 - v00) * fx;
        float bottom = v01 + (v11 - v01) * fx;
        return (top + (bottom - top) * fy - Zero) * MetresPerUnit;
    }

    // ------------------------------------------------------------------ pixel <-> world

    /// <summary>World X / Z of the centre of pixel (px, py).</summary>
    public static void PixelToWorld(HeightmapParams p, int width, int height, int px, int py, out float wx, out float wz)
    {
        float side = p.Side;
        wx = ((float)px / (width - 1) - 0.5f) * side;
        wz = (0.5f - (float)py / (height - 1)) * side;
    }

    /// <summary>Metres between two neighbouring pixel centres (X direction).</summary>
    public static float PixelMeters(HeightmapParams p, int width) => p.Side / (width - 1);

    /// <summary>As the DiffBox of the other rasters: false when not comparable, otherwise the bounding box of differing pixels (minX &gt; maxX = identical).</summary>
    internal static bool DiffBox(TerrainDeltaLayer a, TerrainDeltaLayer b, out int minX, out int minY, out int maxX, out int maxY)
    {
        minX = minY = int.MaxValue; maxX = maxY = -1;
        if (a.Width != b.Width || a.Height != b.Height || !a.Parameters.Equals(b.Parameters)) return false;
        for (int ty = 0; ty < a.TilesY; ty++)
        {
            for (int tx = 0; tx < a.TilesX; tx++)
            {
                int ti = ty * a.TilesX + tx;
                ushort[]? ta = a.tiles[ti], tb = b.tiles[ti];
                if (ReferenceEquals(ta, tb)) continue;          // same tile object (shared by copy on write) or both empty
                int x0 = tx << TileShift, y0 = ty << TileShift;
                int x1 = Math.Min(x0 + TileSize, a.Width), y1 = Math.Min(y0 + TileSize, a.Height);
                for (int y = y0; y < y1; y++)
                {
                    for (int x = x0; x < x1; x++)
                    {
                        int k = ((y - y0) << TileShift) + (x - x0);
                        ushort va = ta == null ? Zero : ta[k], vb = tb == null ? Zero : tb[k];
                        if (va == vb) continue;
                        if (x < minX) minX = x; if (x > maxX) maxX = x;
                        if (y < minY) minY = y; if (y > maxY) maxY = y;
                    }
                }
            }
        }
        return true;
    }

    // ------------------------------------------------------------------ conversion

    /// <summary>Builds a layer from a decoded greyscale image; tiles that are entirely "no change" stay null.</summary>
    public static TerrainDeltaLayer FromPixels(ushort[] pixels, int width, int height, HeightmapParams parameters)
    {
        if (pixels.Length < (long)width * height) throw new ArgumentException("pixel data does not match its size");
        int tilesX = (width + TileSize - 1) >> TileShift, tilesY = (height + TileSize - 1) >> TileShift;
        var tiles = new ushort[]?[tilesX * tilesY];
        for (int ty = 0; ty < tilesY; ty++)
            for (int tx = 0; tx < tilesX; tx++)
            {
                ushort[]? tile = null;
                int x0 = tx << TileShift, y0 = ty << TileShift;
                int x1 = Math.Min(x0 + TileSize, width), y1 = Math.Min(y0 + TileSize, height);
                for (int y = y0; y < y1; y++)
                {
                    int row = y * width;
                    for (int x = x0; x < x1; x++)
                    {
                        ushort v = pixels[row + x];
                        if (v == Zero && tile == null) continue;
                        if (tile == null)
                        {
                            tile = NewTile();
                        }
                        tile[((y - y0) << TileShift) + (x - x0)] = v;
                    }
                }
                tiles[ty * tilesX + tx] = tile;
            }
        return new TerrainDeltaLayer(width, height, parameters, tiles);
    }

    internal static ushort[] NewTile()
    {
        var t = new ushort[TileSize * TileSize];
        for (int i = 0; i < t.Length; i++) t[i] = Zero;      // (Array.Fill does not exist on .NET Framework)
        return t;
    }

    /// <summary>The full pixel array (width * height). Allocates; for tests and tools.</summary>
    public ushort[] ToPixels()
    {
        var all = new ushort[(long)Width * Height];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                all[y * Width + x] = Get(x, y);
        return all;
    }

    /// <summary>Encodes the layer as the 16-bit PNG described above. Safe on any thread (the layer is immutable).</summary>
    public byte[] EncodePng()
    {
        return PngEncoder.EncodeGray16(Width, Height, (y, dst, o) =>
        {
            int ty = y >> TileShift;
            int rowInTile = (y & (TileSize - 1)) << TileShift;
            for (int x = 0; x < Width; x++)
            {
                ushort[]? t = tiles[ty * TilesX + (x >> TileShift)];
                ushort v = t == null ? Zero : t[rowInTile + (x & (TileSize - 1))];
                dst[o++] = (byte)(v >> 8);
                dst[o++] = (byte)v;
            }
        });
    }

    public static TerrainDeltaLayer FromPng(byte[] png, HeightmapParams parameters)
    {
        PngImage image = PngDecoder.Decode(png);
        return FromPixels(image.ToGray16(), image.Width, image.Height, parameters);
    }

    public static ushort Encode(float metres)
    {
        if (float.IsNaN(metres)) return Zero;
        float units = metres / MetresPerUnit;
        int v = Zero + (int)Math.Round(units);
        return (ushort)(v < 0 ? 0 : (v > 65535 ? 65535 : v));
    }

    /// <summary>
    /// Stores <paramref name="centimetres"/> (a value in 1 cm units relative to "no change", e.g. the stored value plus the requested change) rounded
    /// STOCHASTICALLY: up with a probability equal to the fractional part (<paramref name="dice"/> is uniform in [0, 1)), so the EXPECTED stored value is exact.
    /// A value within float noise of a whole centimetre is that centimetre, and a whole number is never changed by the dice.
    /// </summary>
    public static ushort EncodeDithered(double centimetres, float dice)
    {
        if (double.IsNaN(centimetres)) return Zero;
        double floor = Math.Floor(centimetres);
        double frac = centimetres - floor;
        if (frac < 1e-4) frac = 0.0; else if (frac > 1.0 - 1e-4) { floor += 1.0; frac = 0.0; }
        int v = Zero + (int)Math.Max(-70000.0, Math.Min(70000.0, floor)) + (dice < frac ? 1 : 0);
        return (ushort)(v < 0 ? 0 : (v > 65535 ? 65535 : v));
    }

    public static float Decode(ushort sample) => (sample - Zero) * MetresPerUnit;
}

/// <summary>
/// The editable side of a <see cref="TerrainDeltaLayer"/>: main thread only. Tiles are copy-on-write: <see cref="Snapshot"/> hands the current
/// tiles to an immutable layer and marks them shared; the next write to a shared tile clones it first, so published layers never change.
/// </summary>
internal sealed class DeltaLayerEditor
{
    public readonly int Width;
    public readonly int Height;
    public readonly HeightmapParams Parameters;
    private readonly int tilesX, tilesY;
    private readonly ushort[]?[] tiles;
    private readonly bool[] shared;

    private DeltaLayerEditor(int width, int height, HeightmapParams p, ushort[]?[] tiles, bool[] shared)
    {
        Width = width; Height = height; Parameters = p;
        tilesX = (width + TerrainDeltaLayer.TileSize - 1) >> TerrainDeltaLayer.TileShift;
        tilesY = (height + TerrainDeltaLayer.TileSize - 1) >> TerrainDeltaLayer.TileShift;
        this.tiles = tiles;
        this.shared = shared;
    }

    public static DeltaLayerEditor CreateNew(int width, int height, HeightmapParams p)
    {
        int n = ((width + TerrainDeltaLayer.TileSize - 1) >> TerrainDeltaLayer.TileShift) * ((height + TerrainDeltaLayer.TileSize - 1) >> TerrainDeltaLayer.TileShift);
        return new DeltaLayerEditor(width, height, p, new ushort[]?[n], new bool[n]);
    }

    /// <summary>Starts editing from a published layer without copying any pixel (the tiles become shared).</summary>
    public static DeltaLayerEditor From(TerrainDeltaLayer layer)
    {
        var tiles = (ushort[]?[])layer.TileArray.Clone();
        var shared = new bool[tiles.Length];
        for (int i = 0; i < tiles.Length; i++) shared[i] = tiles[i] != null;
        return new DeltaLayerEditor(layer.Width, layer.Height, layer.Parameters, tiles, shared);
    }

    public ushort Get(int px, int py)
    {
        if ((uint)px >= (uint)Width || (uint)py >= (uint)Height) return TerrainDeltaLayer.Zero;
        ushort[]? t = tiles[(py >> TerrainDeltaLayer.TileShift) * tilesX + (px >> TerrainDeltaLayer.TileShift)];
        return t == null ? TerrainDeltaLayer.Zero : t[((py & (TerrainDeltaLayer.TileSize - 1)) << TerrainDeltaLayer.TileShift) + (px & (TerrainDeltaLayer.TileSize - 1))];
    }

    public void Set(int px, int py, ushort value)
    {
        if ((uint)px >= (uint)Width || (uint)py >= (uint)Height) return;
        int ti = (py >> TerrainDeltaLayer.TileShift) * tilesX + (px >> TerrainDeltaLayer.TileShift);
        ushort[]? t = tiles[ti];
        if (t == null)
        {
            if (value == TerrainDeltaLayer.Zero) return;
            t = tiles[ti] = TerrainDeltaLayer.NewTile();
            shared[ti] = false;
        }
        else if (shared[ti])
        {
            t = tiles[ti] = (ushort[])t.Clone();
            shared[ti] = false;
        }
        t[((py & (TerrainDeltaLayer.TileSize - 1)) << TerrainDeltaLayer.TileShift) + (px & (TerrainDeltaLayer.TileSize - 1))] = value;
    }

    /// <summary>The delta in metres at a pixel.</summary>
    public float GetMetres(int px, int py) => TerrainDeltaLayer.Decode(Get(px, py));

    /// <summary>Adds <paramref name="metres"/> to a pixel (clamped to the +/-327 m the format holds), rounded to the nearest centimetre.</summary>
    public void AddMetres(int px, int py, float metres)
    {
        if (metres == 0f || float.IsNaN(metres)) return;
        float now = GetMetres(px, py);
        Set(px, py, TerrainDeltaLayer.Encode(now + metres));
    }

    /// <summary>
    /// Brush version of <see cref="AddMetres(int,int,float)"/>: the sum is rounded STOCHASTICALLY, so a change smaller than the 1 cm resolution is not
    /// lost. A pixel that should rise by 0.2 cm this step rises by 1 cm in one step of five on average (the chance is the fractional part), which
    /// keeps weak strokes and the thin outer falloff ring moving, and Level / Smooth converge on their target instead of stalling half a centimetre short.
    /// The dice are a hash of (<paramref name="px"/>, <paramref name="py"/>, <paramref name="tick"/>): the same stroke gives the same result, there is no
    /// shared random state, and neighbouring pixels do not move in lock step.
    /// </summary>
    public void AddMetres(int px, int py, float metres, int tick)
    {
        if (metres == 0f || float.IsNaN(metres)) return;
        int stored = Get(px, py) - TerrainDeltaLayer.Zero;              // exact integer centimetres, no float drift
        Set(px, py, TerrainDeltaLayer.EncodeDithered(stored + metres / (double)TerrainDeltaLayer.MetresPerUnit, Dice(px, py, tick)));
    }

    /// <summary>A uniform value in [0, 1) from three integers (murmur3 finaliser over a mixed key).</summary>
    internal static float Dice(int px, int py, int tick)
    {
        unchecked
        {
            uint h = (uint)px * 0x9E3779B1u ^ (uint)py * 0x85EBCA77u ^ (uint)tick * 0xC2B2AE3Du;
            h ^= h >> 16; h *= 0x85EBCA6Bu;
            h ^= h >> 13; h *= 0xC2B2AE35u;
            h ^= h >> 16;
            return (h >> 8) * (1f / 16777216f);
        }
    }

    /// <summary>An immutable layer with the current content. Cheap: copies tile references only.</summary>
    public TerrainDeltaLayer Snapshot()
    {
        var refs = (ushort[]?[])tiles.Clone();
        for (int i = 0; i < refs.Length; i++) if (refs[i] != null) shared[i] = true;
        return new TerrainDeltaLayer(Width, Height, Parameters, refs);
    }
}
