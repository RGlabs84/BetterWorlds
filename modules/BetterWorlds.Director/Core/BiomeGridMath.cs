// Portions derived from Better Continents (BetterContinents.WorldSizePatch.cs, Grid.For: the alt-biome grid a size has, LGPL-2.1, by Wubarrk).
using System;

namespace BetterWorlds.Director.Core;

/// <summary>
/// An axis-aligned rectangle in world metres: X runs east, Z runs north. A plain value type with no Unity dependency, so the area maths
/// of live worldgen edits can be unit-tested outside the game. Converts to and from <c>UnityEngine.Rect</c> (x = MinX, y = MinZ) at the call sites.
/// </summary>
public readonly struct WorldRect
{
    public readonly float MinX, MinZ, MaxX, MaxZ;

    public WorldRect(float minX, float minZ, float maxX, float maxZ)
    {
        MinX = Math.Min(minX, maxX);
        MaxX = Math.Max(minX, maxX);
        MinZ = Math.Min(minZ, maxZ);
        MaxZ = Math.Max(minZ, maxZ);
    }

    public float Width => MaxX - MinX;
    public float Depth => MaxZ - MinZ;

    /// <summary>All four numbers are finite (never NaN / infinity).</summary>
    public bool IsFinite => Finite(MinX) && Finite(MinZ) && Finite(MaxX) && Finite(MaxZ);

    public static WorldRect FromCenterRadius(float cx, float cz, float radius)
        => new(cx - radius, cz - radius, cx + radius, cz + radius);

    public WorldRect Expand(float margin) => new(MinX - margin, MinZ - margin, MaxX + margin, MaxZ + margin);

    public static WorldRect Union(WorldRect a, WorldRect b)
        => new(Math.Min(a.MinX, b.MinX), Math.Min(a.MinZ, b.MinZ), Math.Max(a.MaxX, b.MaxX), Math.Max(a.MaxZ, b.MaxZ));

    /// <summary>Union where null means "nothing": the other operand is returned unchanged.</summary>
    public static WorldRect? Union(WorldRect? a, WorldRect? b)
    {
        if (!a.HasValue) return b;
        if (!b.HasValue) return a;
        return Union(a.Value, b.Value);
    }

    public bool Intersects(WorldRect o) => !(o.MaxX < MinX || o.MinX > MaxX || o.MaxZ < MinZ || o.MinZ > MaxZ);

    public bool Contains(float x, float z) => x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;

    public override string ToString() => $"X {MinX:F0}..{MaxX:F0}, Z {MinZ:F0}..{MaxZ:F0}";

    private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
}

/// <summary>Valheim's zone grid (64 m cells, zone (0, 0) centred on the origin) as pure functions.</summary>
public static class AreaMath
{
    public const float ZoneSize = 64f;

    /// <summary>The zone index of a world coordinate; identical to <c>ZoneSystem.GetZone</c>: floor((v + 32) / 64).</summary>
    public static int ZoneIndex(float world) => (int)Math.Floor((float)(((double)world + 32.0) / 64.0));

    /// <summary>Inclusive zone index range a rectangle touches.</summary>
    public static void ZoneRange(WorldRect r, out int x0, out int x1, out int z0, out int z1)
    {
        x0 = ZoneIndex(r.MinX);
        x1 = ZoneIndex(r.MaxX);
        z0 = ZoneIndex(r.MinZ);
        z1 = ZoneIndex(r.MaxZ);
    }

    /// <summary>How many zones a rectangle touches (a rectangle is always at least one zone).</summary>
    public static long ZoneCount(WorldRect r)
    {
        ZoneRange(r, out int x0, out int x1, out int z0, out int z1);
        return (long)(x1 - x0 + 1) * (z1 - z0 + 1);
    }

    /// <summary>
    /// Zone count of the whole playable disc (the world's total radius, <c>WorldSize.Current.TotalRadius</c>: 10 500 m for a vanilla-sized world, up to 102 000 m),
    /// used when an edit has no area (null = the whole world).
    /// </summary>
    public static long WholeWorldZoneCount() => WholeWorldZoneCount(WorldSize.Current.TotalRadius);

    private sealed class ZoneCountCache { public readonly float Radius; public readonly long Count; public ZoneCountCache(float r, long c) { Radius = r; Count = c; } }
    private static ZoneCountCache? zoneCountCache;

    /// <summary>
    /// Zones whose centre lies inside a disc of <paramref name="radius"/> metres (what <c>ZoneSystem</c> can ever generate): counts the lattice points
    /// <c>(x * 64, z * 64)</c> with <c>cx*cx + cz*cz &lt;= radius*radius</c> in float, exactly the test the straightforward loop made. One row at a time, so a
    /// 100 km world costs a few thousand steps, not ten million (the answer of the last radius is remembered).
    /// </summary>
    public static long WholeWorldZoneCount(float radius)
    {
        if (!(radius > 0f) || float.IsInfinity(radius)) return 0;
        ZoneCountCache? hit = zoneCountCache;
        if (hit != null && hit.Radius == radius) return hit.Count;
        float r2 = radius * radius;
        int n = ZoneIndex(radius);
        long count = 0;
        for (int z = -n; z <= n; z++)
        {
            float cz = z * ZoneSize;
            // widest x on this row: start from the exact real-number answer, then settle it against the float test the loop used
            double rem = (double)r2 - (double)cz * cz;
            int m = rem < 0.0 ? -1 : (int)Math.Floor(Math.Sqrt(rem) / ZoneSize);
            if (m > n) m = n;
            while (m < n && Inside(m + 1, cz, r2)) m++;
            while (m >= 0 && !Inside(m, cz, r2)) m--;
            if (m >= 0) count += 2L * m + 1;
        }
        zoneCountCache = new ZoneCountCache(radius, count);
        return count;
    }

    private static bool Inside(int x, float cz, float r2)
    {
        float cx = x * ZoneSize;
        return cx * cx + cz * cz <= r2;
    }
}

/// <summary>
/// How big the world can be, for code that cleans up files and must not move things that are legitimately far from the centre.
/// <c>WorldSize.Current</c> is the vanilla size at the main menu (no world, so no world.json yet): a template file edited there may be meant for any
/// world a player can create, so at the menu only the largest size world.json can ask for applies.
/// </summary>
public static class WorldExtent
{
    /// <summary>The largest <c>WorldRadius + EdgeSize</c> a world.json can have: 100 000 m + 2 000 m.</summary>
    public const float MaxTotalRadius = 102000f;

    /// <summary>
    /// The radius inside which things (mountain nodes, lake centres, map extents) belong: the loaded world's own total radius, or
    /// <see cref="MaxTotalRadius"/> when no world is loaded (the main menu).
    /// </summary>
    public static float PlayableRadius() => WorldConfigStore.WorldSizeKnown ? WorldSize.Current.TotalRadius : MaxTotalRadius;

    /// <summary>
    /// The size a map that does not say its own (a heightmap.cfg without World Size / Edge Size) is placed for: the loaded world's, or at the main menu the size a NEW world
    /// would get, which is the global templates' world.json (vanilla's when there is none or it cannot be read).
    /// </summary>
    public static WorldGeometry DefaultGeometry()
    {
        if (WorldConfigStore.WorldSizeKnown) return WorldSize.Current;
        try
        {
            return WorldGeometry.FromJson(WorldConfigStore.ReadText("world.json"), out _);
        }
        catch
        {
            return WorldGeometry.Vanilla;
        }
    }
}

/// <summary>
/// The alt-biome grid of one world: <c>AltBiomeWorldData</c>'s square of <see cref="Size"/> x <see cref="Size"/> biome points, <see cref="Pixel"/> metres apart,
/// centred on the origin, and ocean beyond <see cref="EdgeRadius"/>. Vanilla's is 2048 points of 12 m inside 10 500 m. A world that is laid out to its own
/// size has a bigger one (Better Continents' <c>LayoutGrid</c>: the same 12 m points for as many as cover the world, an even number, and past 8192 a side the
/// points grow instead). The numbers must be the ones the PATCHED game uses (<c>LayoutGrid.Current</c>), not an assumption: a rebuild that sampled other
/// points than <c>AltBiomeWorldData.GenerateBiomePoints</c> does would put every biome in the wrong place.
/// The expressions below are the game's, operand for operand: <c>(x - Half) * Pixel + HalfPixel</c> and <c>(int)((x - HalfPixel) / Pixel + Half)</c>, in float.
/// </summary>
public readonly struct BiomeGridSpec
{
    public readonly int Size;
    public readonly float Pixel;
    public readonly float Half;
    public readonly float HalfPixel;
    /// <summary>Points farther than this from the centre are Ocean at -1000 m (<c>GenerateBiomePoints</c>: the squared radius replaced vanilla's 110250000).</summary>
    public readonly float EdgeRadius;
    public readonly float EdgeRadiusSqr;

    public BiomeGridSpec(int size, float pixel, float edgeRadius)
        : this(size, pixel, size / 2, pixel / 2f, edgeRadius)      // Half: integer division, as the layout's grid does (Size is even)
    {
    }

    /// <summary>All the numbers the patched <c>MapSpaceToWorldSpace</c> / <c>WorldSpaceToMapSpace</c> carry, as the layout published them.</summary>
    public BiomeGridSpec(int size, float pixel, float half, float halfPixel, float edgeRadius)
    {
        Size = size;
        Pixel = pixel;
        Half = half;
        HalfPixel = halfPixel;
        EdgeRadius = edgeRadius;
        EdgeRadiusSqr = edgeRadius * edgeRadius;
    }

    /// <summary>Vanilla: 2048 points of 12 m within 10 500 m (<c>AltBiomeWorldData.c_textureSize</c>, <c>c_pixelSize</c>).</summary>
    public static BiomeGridSpec Vanilla => new(2048, 12f, 10500f);

    /// <summary>The numbers the game ships with (nothing patched).</summary>
    public bool IsVanilla => Size == 2048 && Pixel == 12f && Half == 1024f && HalfPixel == 6f && EdgeRadius == 10500f;

    /// <summary>The most points per side a grid gets (its memory: about 16 bytes a point, so 8192 a side is about a gigabyte).</summary>
    public const int MaxSize = 8192;

    /// <summary>
    /// The grid a world of this <paramref name="totalRadius"/> (WorldRadius + EdgeSize) gets when it is laid out to its size: a port of Better Continents'
    /// <c>LayoutGrid</c> (<c>Grid.For</c>), kept here as the expected value the offline tests compare the layout's published grid with. The game's value is
    /// always <c>LayoutGrid.Current</c>; this is never used to build a grid.
    /// </summary>
    public static BiomeGridSpec ForLaidOutWorld(float totalRadius)
    {
        double half = 1024.0 * totalRadius / 10500.0;      // points from the centre to the grid's edge: vanilla's 1024
        return half <= MaxSize / 2
            ? new BiomeGridSpec(2 * (int)Math.Ceiling(half), 12f, totalRadius)
            : new BiomeGridSpec(MaxSize, (float)(12.0 * half / (MaxSize / 2)), totalRadius);
    }

    public override string ToString() => $"{Size} x {Size} points of {Pixel:0.###} m within {EdgeRadius:0} m";
}

/// <summary>The coordinate system of <c>AltBiomeWorldData</c>'s biome grid as pure functions of a <see cref="BiomeGridSpec"/> (the same formulas as <c>MapSpaceToWorldSpace / WorldSpaceToMapSpace</c>).</summary>
public static class BiomeGridMath
{
    // The vanilla grid, for code and tests that only deal with an unpatched game.
    public const int Size = 2048;
    public const float CellMeters = 12f;
    public const float WaterEdgeSqr = 110250000f;

    /// <summary>Cell index (column for X, row for Z) to the world coordinate of the cell centre (vanilla grid).</summary>
    public static float CellToWorld(float cell) => CellToWorld(BiomeGridSpec.Vanilla, cell);

    /// <summary>World coordinate to the cell index that vanilla uses (truncation) (vanilla grid).</summary>
    public static int WorldToCell(float world) => WorldToCell(BiomeGridSpec.Vanilla, world);

    /// <summary><c>AltBiomeWorldData.MapSpaceToWorldSpace(float)</c> of the world's grid: <c>(x - Half) * Pixel + HalfPixel</c>.</summary>
    public static float CellToWorld(in BiomeGridSpec g, float cell) => (cell - g.Half) * g.Pixel + g.HalfPixel;

    /// <summary><c>AltBiomeWorldData.WorldSpaceToMapSpace(float)</c> of the world's grid: <c>(int)((x - HalfPixel) / Pixel + Half)</c>.</summary>
    public static int WorldToCell(in BiomeGridSpec g, float world) => (int)((world - g.HalfPixel) / g.Pixel + g.Half);

    /// <summary>True when the grid point at (x, z) is Ocean beyond the edge (<c>vector.sqrMagnitude &gt; EdgeRadiusSqr</c>, in float, as <c>GenerateBiomePoints</c> tests it).</summary>
    public static bool BeyondEdge(in BiomeGridSpec g, float x, float z) => x * x + z * z > g.EdgeRadiusSqr;

    /// <summary>
    /// The inclusive cell range that covers <paramref name="area"/> plus <paramref name="marginCells"/> on every side, clamped to the grid.
    /// False when the rectangle is not finite or lies completely outside the grid.
    /// </summary>
    public static bool CellRange(WorldRect area, int marginCells, out int col0, out int col1, out int row0, out int row1)
        => CellRange(BiomeGridSpec.Vanilla, area, marginCells, out col0, out col1, out row0, out row1);

    public static bool CellRange(in BiomeGridSpec g, WorldRect area, int marginCells, out int col0, out int col1, out int row0, out int row1)
    {
        col0 = col1 = row0 = row1 = 0;
        if (!area.IsFinite) return false;
        int c0 = FloorCell(g, area.MinX) - marginCells, c1 = FloorCell(g, area.MaxX) + marginCells;
        int r0 = FloorCell(g, area.MinZ) - marginCells, r1 = FloorCell(g, area.MaxZ) + marginCells;
        if (c1 < 0 || r1 < 0 || c0 > g.Size - 1 || r0 > g.Size - 1) return false;
        col0 = Math.Max(0, c0); col1 = Math.Min(g.Size - 1, c1);
        row0 = Math.Max(0, r0); row1 = Math.Min(g.Size - 1, r1);
        return true;
    }

    private static int FloorCell(in BiomeGridSpec g, float world)
    {
        // clamp first: a coordinate far outside the grid (or an infinite one) must not overflow the cast
        double cell = Math.Floor(((double)world - g.HalfPixel) / g.Pixel + g.Half);
        return cell < -1e9 ? -1_000_000_000 : cell > 1e9 ? 1_000_000_000 : (int)cell;
    }

    /// <summary>The height line <c>AltBiomeWorldData</c> uses for "above sea level" (<c>PointHeights[x, y] &gt;= 30f</c>).</summary>
    public const float SeaLevelLine = 30f;

    /// <summary>
    /// Would replacing one grid point change what <c>AltBiomeWorldData.GenerateSectors</c> builds? Decompile 1.0.17: the sector build reads a point's BIOME
    /// (flood fill, so the sector layout), whether its height is at or above <see cref="SeaLevelLine"/> (the <c>AllPointsAboveSeaLevel</c> lists), and
    /// the height of the points on a sector EDGE (a point with a 4-neighbour in another sector: <c>HeightMin / HeightMax / HeightAvg</c>, which gate the
    /// alt-biome placement). Nothing else reads <c>PointHeights</c>. So when none of that changed for any point, the sector build would give the grid that
    /// is already live. <paramref name="isSectorEdge"/> is only consulted when the heights differ. NaN compares as changed.
    /// </summary>
    public static bool SectorInputChanged(int oldBiome, float oldHeight, int newBiome, float newHeight, bool isSectorEdge)
    {
        if (oldBiome != newBiome) return true;
        if ((oldHeight >= SeaLevelLine) != (newHeight >= SeaLevelLine)) return true;
        return oldHeight != newHeight && isSectorEdge;
    }
}

/// <summary>
/// A one-bit channel between BetterLands and BetterMountains on the current thread: "the biome label just returned at (x, z) is a pixel the player
/// painted into biomemap.png". BetterLands (GetBiome postfix, priority VeryHigh) marks or clears it on every call; BetterMountains (priority High, runs
/// after) leaves a marked label alone, so a player's paint wins over a mountain range's forced Mountain label. Thread-local, no allocation, no
/// locks; a mark only counts for the exact position it was made for, so a stale mark can never apply anywhere else.
/// </summary>
public static class PaintedBiome
{
    [ThreadStatic] private static float markX, markZ;
    [ThreadStatic] private static bool marked;

    public static void Clear() => marked = false;

    public static void Mark(float x, float z) { markX = x; markZ = z; marked = true; }

    /// <summary>True when the label returned at exactly (x, z) on this thread came from a painted biomemap pixel.</summary>
    public static bool Is(float x, float z) => marked && markX == x && markZ == z;
}
