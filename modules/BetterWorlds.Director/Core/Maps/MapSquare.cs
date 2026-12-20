// Derived from Better Continents 10 (LGPL-2.1).

using System;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// The square every map of a world covers: centred on the origin, 2 * (World Size + Edge Size) metres across, row 0 of a picture file at the north (+Z), column 0 at the west (-X), the first and last
/// pixel centres on the square's edges (pixel i of a picture S px across sits at <c>(i / (S - 1) - 0.5) * TotalSize</c>). This is Better Continents' map space (<c>ImageMapFloat.Sample</c>,
/// <c>WorldExportMath.PixelToWorld</c>) and BetterLands' (<c>HeightmapData</c>): <see cref="ToUnitX"/> and <see cref="ToUnitZ"/> give BetterLands' numbers to the last bit, <see cref="Normalize"/>
/// Better Continents' own.
/// Pure: no Unity. (The geometry-aware factories are in <c>MapSquare.Geometry.cs</c>.)
/// </summary>
public readonly partial struct MapSquare : IEquatable<MapSquare>
{
    public readonly float WorldRadius;
    public readonly float EdgeSize;
    /// <summary>2 * (WorldRadius + EdgeSize), the side of the square in metres.</summary>
    public readonly float TotalSize;
    private readonly float invSide;

    public MapSquare(float worldRadius, float edgeSize)
    {
        WorldRadius = worldRadius;
        EdgeSize = edgeSize;
        // BetterLands' HeightmapParams.Side: 2f * (WorldRadius + EdgeSize); the same float as the game's TotalRadius * 2f.
        TotalSize = 2f * (worldRadius + edgeSize);
        invSide = 1f / TotalSize;
    }

    /// <summary>False for a non-finite or non-positive square (a cfg with a World Size of 0 or NaN).</summary>
    public bool IsValid => MapMath.IsFinite(WorldRadius) && MapMath.IsFinite(EdgeSize) && WorldRadius > 0f && EdgeSize >= 0f && MapMath.IsFinite(TotalSize) && TotalSize > 1f;

    /// <summary>The total radius, WorldRadius + EdgeSize.</summary>
    public float TotalRadius => WorldRadius + EdgeSize;

    /// <summary>BetterLands' <c>u</c>: 0 at the west edge of the square, 1 at the east edge. Not clamped (NaN stays NaN).</summary>
    public float ToUnitX(float wx) => wx * invSide + 0.5f;

    /// <summary>BetterLands' <c>v</c>: 0 at the NORTH edge (a picture file's first row), 1 at the south edge. Not clamped.</summary>
    public float ToUnitZ(float wz) => 0.5f - wz * invSide;

    /// <summary>True when (wx, wz) lies inside the square (NaN is outside).</summary>
    public bool Covers(float wx, float wz)
    {
        float u = ToUnitX(wx), v = ToUnitZ(wz);
        return u >= 0f && u <= 1f && v >= 0f && v <= 1f;
    }

    /// <summary>Better Continents' <c>Normalize</c>: a world coordinate as 0 to 1 across the square, clamped. Z grows to the north here (row 0 of a BC map is the SOUTH); a file row is <c>(1 - Normalize(wz)) * (size - 1)</c>.</summary>
    public float Normalize(float w) => MapMath.Clamp(w / TotalSize + 0.5f, 0f, 1f);

    /// <summary>
    /// The world coordinate of pixel <paramref name="i"/> of a picture <paramref name="size"/> px across, along either axis counted from the west or from the south
    /// (<c>(i / (size - 1) - 0.5) * TotalSize</c> in single precision, exactly as the location map puts a pin; 0 when the picture is one pixel).
    /// </summary>
    public float PixelToWorld(int i, int size)
        => size <= 1 ? 0f : (i / (float)(size - 1) - 0.5f) * TotalSize;

    /// <summary>The world X of column <paramref name="column"/> of a picture <paramref name="size"/> px across.</summary>
    public float ColumnToWorldX(int column, int size) => PixelToWorld(column, size);

    /// <summary>The world Z of FILE row <paramref name="fileRow"/> (row 0 = the north) of a picture <paramref name="size"/> px across.</summary>
    public float FileRowToWorldZ(int fileRow, int size) => PixelToWorld(size - 1 - fileRow, size);

    /// <summary>The nearest pixel to a world coordinate along the X axis, clamped into the picture.</summary>
    public int WorldXToPixelNearest(float wx, int size) => NearestIndex(ToUnitX(wx), size);

    /// <summary>The nearest FILE row to a world Z, clamped into the picture.</summary>
    public int WorldZToFileRowNearest(float wz, int size) => NearestIndex(ToUnitZ(wz), size);

    private static int NearestIndex(float unit, int size)
    {
        if (size <= 1 || float.IsNaN(unit)) return 0;
        double p = Math.Floor(MapMath.Clamp(unit, 0f, 1f) * (double)(size - 1) + 0.5);
        return p < 0 ? 0 : (p > size - 1 ? size - 1 : (int)p);
    }

    public bool Equals(MapSquare o) => WorldRadius == o.WorldRadius && EdgeSize == o.EdgeSize;
    public override bool Equals(object? obj) => obj is MapSquare o && Equals(o);
    public override int GetHashCode() => WorldRadius.GetHashCode() * 31 ^ EdgeSize.GetHashCode();
    public override string ToString() => $"radius {WorldRadius:0.###} m + edge {EdgeSize:0.###} m ({TotalSize:0.###} m across)";
}
