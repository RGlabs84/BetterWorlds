// Derived from Better Continents 10 (LGPL-2.1): BetterContinents.HeightmapPatch (BiomePrecisionGrid: the sampling, the corner rules inside a cell, the colour blend, VertexPosition and the
// table of grids by corner array).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using BetterWorlds.Director.Core.AltBiomes;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>What the precision grid asks the world at a sample point (a struct for the game, so a zone's samples allocate nothing; a fake for the offline tests).</summary>
internal interface IBiomeSampler
{
    /// <summary>The biome at the point, as <c>WorldGenerator.GetBiome</c> answers it (every patch included).</summary>
    Heightmap.Biome BiomeAt(float wx, float wz);

    /// <summary>The region (biome plus alt biomes) for <paramref name="biome"/> at the point: the world's 12 m sector there when it agrees with the biome, else a plain region of the biome (BC10's <c>GetSector</c>).</summary>
    BiomeSector SectorAt(Heightmap.Biome biome, float wx, float wz);
}

/// <summary>The game's sampler: the generator's <c>GetBiome</c> and <c>GetBiomeSector</c>. Safe on the terrain builder thread (the game asks both there for a tile's corners).</summary>
internal readonly struct WorldBiomeSampler : IBiomeSampler
{
    private readonly WorldGenerator worldGen;

    public WorldBiomeSampler(WorldGenerator worldGen) { this.worldGen = worldGen; }

    public Heightmap.Biome BiomeAt(float wx, float wz) => worldGen.GetBiome(wx, wz);

    public BiomeSector SectorAt(Heightmap.Biome biome, float wx, float wz)
    {
        BiomeSector? sector = worldGen.GetBiomeSector(wx, wz);
        return sector != null && sector.Biome == biome ? sector : AltBiomeEngine.PlainSector(biome);
    }
}

/// <summary>
/// Biome precision (the <c>Biome precision</c> key of heightmap.cfg, Better Continents 10's setting). The game decides the biome anywhere inside a 64 m terrain zone from the zone's four corners alone
/// (<c>Heightmap.GetBiome</c> and <c>GetBiomeColor</c>), so biome borders on the ground (textures, grass, vegetation, spawn points) follow the 64 m zone grid, whatever the biome map says. Precision N
/// samples the biome on (N + 1) x (N + 1) cells per zone instead and applies the game's corner rules inside the cell that holds the point. N = 0 is the game's own: nothing is sampled.
/// <para>
/// The grid is kept beside the zone's corner array, never in it: <c>HeightmapBuilder.Build</c> still builds everything as the game does (heights, ground mask, the four corner regions), and
/// <c>m_cornerBiomes</c> keeps its four entries, so every reader of it (<c>HaveBiome</c>, <c>IsBiomeEdge</c>, the alt-biome lists the spawn system reads) and every other mod sees what the game built.
/// Only <c>Heightmap.GetBiome</c>, <c>HaveBiome</c> and <c>GetBiomeColor</c> read the grid (<see cref="GroundColorPatch"/>).
/// </para>
/// <para>
/// BetterWorlds' own rule (where BC10 asks <c>GetBiome</c>): the grid's four outer corners ARE the build's four corner regions. BetterLands answers <c>GetBiome</c> at a tile corner with the natural biome
/// (a label must never choose a height function), so asking there would show the natural biome around every 64 m corner of a painted map; and a grid of one cell gives exactly the game's tile. When
/// the alt-biome grid is rebuilt while the game runs (<c>AltBiomeLive</c> puts new regions into a tile's corner array), the tile's grid is re-read on its next use so it agrees with them again.
/// </para>
/// Only for worlds created by BetterWorlds 0.11.2 or later (<see cref="MapsWorldFlags.BiomePrecision"/>). A grid is made on the terrain builder thread, read on the main thread, never changed.
/// </summary>
public sealed class BiomePrecisionGrid
{
    /// <summary>The finest precision: 31 (32 x 32 cells of 2 m), Better Continents 10's limit for a world made since its 0.10. A zone samples (N + 2)^2 points once per build, 1089 at 31.</summary>
    public const int MaxPrecision = 31;

    private static int active;

    /// <summary>The precision new builds sample at, 0 = off. Set on the main thread, read once per build on the builder thread; a grid records its own size.</summary>
    public static int Active
    {
        get => Volatile.Read(ref active);
        internal set => Volatile.Write(ref active, value < 0 ? 0 : (value > MaxPrecision ? MaxPrecision : value));
    }

    public readonly int Cells;
    public readonly int Size;
    public readonly BiomeSector[] Sectors;
    /// <summary>Every biome in the grid (<c>HaveBiome</c>), and whether there is only one (<c>GetBiome</c>'s shortcut).</summary>
    public readonly Heightmap.Biome Biomes;
    public readonly bool Uniform;

    // Where it was sampled, and the build's four corner regions it was made with (see the class remarks).
    internal readonly float X0, Z0;
    internal readonly double Span;
    private readonly BiomeSector? c0, c1, c2, c3;

    internal BiomePrecisionGrid(int cells, BiomeSector[] sectors, float x0 = 0f, float z0 = 0f, double span = 64.0, BiomeSector[]? corners = null)
    {
        if (cells < 1 || sectors == null || sectors.Length != (cells + 1) * (cells + 1))
            throw new ArgumentException($"a biome precision grid of {cells} cells needs {(cells + 1) * (cells + 1)} sectors, not {sectors?.Length ?? 0}");
        Cells = cells;
        Size = cells + 1;
        Sectors = sectors;
        X0 = x0;
        Z0 = z0;
        Span = span;
        if (corners != null && corners.Length >= 4)
        {
            c0 = corners[0];
            c1 = corners[1];
            c2 = corners[2];
            c3 = corners[3];
        }
        Uniform = true;
        foreach (BiomeSector sector in sectors)
        {
            Biomes |= sector.Biome;
            if (sector.Biome != sectors[0].Biome) Uniform = false;
        }
    }

    /// <summary>True while the tile's corner array still holds the regions this grid was made with.</summary>
    internal bool SameCorners(BiomeSector[] corners)
        => corners.Length >= 4 && ReferenceEquals(corners[0], c0) && ReferenceEquals(corners[1], c1) && ReferenceEquals(corners[2], c2) && ReferenceEquals(corners[3], c3);

    // ------------------------------------------------------------------------------------------------------------ sampling

    /// <summary>
    /// Samples the zone of a finished build, keyed by the corner array that build made. Builder thread; never throws past its caller's catch. A build the Director ran again from its own postfix
    /// (the world's configuration changed meanwhile) is sampled once, after its last run.
    /// </summary>
    internal static void Attach(HeightmapBuilder.HMBuildData data)
    {
        int precision = Active;
        if (precision <= 0 || data == null || data.m_distantLod || data.m_cornerBiomes == null || data.m_worldGen == null) return;
        World? world = data.m_worldGen.m_world;
        if (world == null || world.m_menu) return;
        BiomeSector[] corners = data.m_cornerBiomes;
        if (corners.Length < 4 || corners[0] == null || corners[1] == null || corners[2] == null || corners[3] == null) return;
        int cells = precision + 1;
        BiomePrecisionGrid? had = Find(corners);
        if (had != null && had.Cells == cells && had.SameCorners(corners)) return;
        // The zone's south-west corner, computed as HeightmapBuilder.Build does.
        float half = (float)data.m_width * data.m_scale * -0.5f;
        float x0 = data.m_center.x + half, z0 = data.m_center.z + half;
        var sampler = new WorldBiomeSampler(data.m_worldGen);
        Add(corners, Sample(ref sampler, x0, z0, (double)data.m_width * (double)data.m_scale, cells, corners));
    }

    /// <summary>
    /// (cells + 1) x (cells + 1) regions from the south-west corner (<paramref name="x0"/>, <paramref name="z0"/>), one row of constant z after another. Each takes the biome the world gives the point
    /// and the region the sampler gives that biome there; the four outer corners are <paramref name="corners"/> when given (the build's own corner regions).
    /// </summary>
    internal static BiomePrecisionGrid Sample<TSampler>(ref TSampler sampler, float x0, float z0, double span, int cells, BiomeSector[]? corners) where TSampler : struct, IBiomeSampler
    {
        int size = cells + 1;
        var sectors = new BiomeSector[size * size];
        bool useCorners = corners != null && corners.Length >= 4 && corners[0] != null && corners[1] != null && corners[2] != null && corners[3] != null;
        for (int row = 0; row < size; row++)
        {
            float wz = SamplePosition(z0, span, row, cells);
            bool edgeRow = row == 0 || row == cells;
            for (int col = 0; col < size; col++)
            {
                if (useCorners && edgeRow && (col == 0 || col == cells))
                {
                    sectors[row * size + col] = corners![(row == 0 ? 0 : 2) + (col == 0 ? 0 : 1)];
                    continue;
                }
                float wx = SamplePosition(x0, span, col, cells);
                sectors[row * size + col] = sampler.SectorAt(sampler.BiomeAt(wx, wz), wx, wz);
            }
        }
        return new BiomePrecisionGrid(cells, sectors, x0, z0, span, useCorners ? corners : null);
    }

    /// <summary>
    /// The game's corner arithmetic (<c>HeightmapBuilder.Build</c>): the outer samples are exactly the points the game takes its corner biomes from, and neighbouring zones sample their shared edge
    /// at the same points.
    /// </summary>
    internal static float SamplePosition(float origin, double span, int i, int cells) => (float)((double)origin + span * ((double)i / cells));

    /// <summary>
    /// The same grid with its regions read again where the tile's corner regions were replaced (<c>AltBiomeLive</c>): each sample keeps its biome and takes the region the sampler now gives it
    /// there; the corners are the tile's new ones. Main thread.
    /// </summary>
    internal BiomePrecisionGrid Reread<TSampler>(ref TSampler sampler, BiomeSector[] corners) where TSampler : struct, IBiomeSampler
    {
        var sectors = new BiomeSector[Sectors.Length];
        for (int row = 0; row < Size; row++)
        {
            float wz = SamplePosition(Z0, Span, row, Cells);
            bool edgeRow = row == 0 || row == Cells;
            for (int col = 0; col < Size; col++)
            {
                int i = row * Size + col;
                if (edgeRow && (col == 0 || col == Cells) && corners.Length >= 4 && corners[(row == 0 ? 0 : 2) + (col == 0 ? 0 : 1)] is BiomeSector corner)
                {
                    sectors[i] = corner;
                    continue;
                }
                float wx = SamplePosition(X0, Span, col, Cells);
                sectors[i] = sampler.SectorAt(Sectors[i].Biome, wx, wz);
            }
        }
        return new BiomePrecisionGrid(Cells, sectors, X0, Z0, Span, corners);
    }

    // ------------------------------------------------------------------------------------------------------------ reading

    // One weight per biome index (Expand World Data's biomes take indices up to 32), per thread (the main thread is the only reader).
    private const int IndexCount = 33;
    [ThreadStatic] private static float[]? weights;

    /// <summary>
    /// The game's rule (<c>Heightmap.GetBiome</c>) inside the cell that holds the point: the cell's four corners, weighted by the game's <c>Distance</c> in cell units; the heaviest biome wins, a tie
    /// going to the lower biome index. <paramref name="x"/> and <paramref name="y"/> run 0 to 1 across the zone (<c>WorldToNormalizedHM</c>). No allocation after a thread's first call.
    /// </summary>
    public Heightmap.Biome GetBiome(float x, float y)
    {
        if (Uniform) return Sectors[0].Biome;
        Cell(x, out int cx, out float fx);
        Cell(y, out int cy, out float fy);
        int i = cy * Size + cx;
        Heightmap.Biome b0 = Sectors[i].Biome;
        Heightmap.Biome b1 = Sectors[i + 1].Biome;
        Heightmap.Biome b2 = Sectors[i + Size].Biome;
        Heightmap.Biome b3 = Sectors[i + Size + 1].Biome;
        if (b0 == b1 && b0 == b2 && b0 == b3) return b0;
        float[] w = weights ??= new float[IndexCount];
        Array.Clear(w, 0, w.Length);
        w[IndexOf(b0)] += Distance(fx, fy, 0f, 0f);
        w[IndexOf(b1)] += Distance(fx, fy, 1f, 0f);
        w[IndexOf(b2)] += Distance(fx, fy, 0f, 1f);
        w[IndexOf(b3)] += Distance(fx, fy, 1f, 1f);
        int best = 0;
        float most = -99999f;
        for (int j = 1; j < w.Length; j++)
        {
            if (w[j] > most)
            {
                best = j;
                most = w[j];
            }
        }
        return IndexToBiome(best);
    }

    /// <summary>
    /// A biome's index as the game numbers it (<c>ToBiomeIndex</c>), with Expand World Data's numbering of its own biomes (bit i is index i + 1, but bit 7 is 10, Ocean 8 and Mistlands 9); 0 for None
    /// and for anything that is not one biome. Pure: no game call, so no throw.
    /// </summary>
    internal static int IndexOf(Heightmap.Biome biome)
    {
        uint b = (uint)biome;
        if (b == 0 || (b & (b - 1)) != 0) return 0;
        int bit = 0;
        while ((b >>= 1) != 0) bit++;
        return bit == 7 ? 10 : bit == 8 ? 8 : bit == 9 ? 9 : bit + 1;
    }

    /// <summary>The biome of an index (<see cref="IndexOf"/>'s inverse).</summary>
    internal static Heightmap.Biome IndexToBiome(int index)
    {
        if (index <= 0 || index > 32) return Heightmap.Biome.None;
        int bit = index == 10 ? 7 : index == 8 ? 8 : index == 9 ? 9 : index - 1;
        return (Heightmap.Biome)(1u << bit);
    }

    /// <summary>The game's <c>Heightmap.Distance</c>: (1.414 - |(x, y) - (rx, ry)|)^3, in its mix of single and double precision.</summary>
    internal static float Distance(float x, float y, float rx, float ry)
    {
        float dx = (float)((double)x - (double)rx);
        float dy = (float)((double)y - (double)ry);
        float d = (float)Math.Sqrt((float)((double)dx * (double)dx + (double)dy * (double)dy));
        float r = (float)(1.4140000343322754 - (double)d);
        return (float)((double)r * (double)r * (double)r);
    }

    // The cell along one axis that holds t (0 to 1 across the zone), and t's position inside it.
    private void Cell(float t, out int cell, out float f)
    {
        float g = t * Cells;
        cell = MapMath.FloorToInt(g);
        if (cell < 0) cell = 0;
        else if (cell > Cells - 1) cell = Cells - 1;
        f = g - cell;
    }

    /// <summary>The colour of a region (the game's <c>Heightmap.GetBiomeColor(BiomeSector)</c>: an alt biome's texture override, else the biome's colour), packed R &lt;&lt; 24 ... A. A seam for the offline tests.</summary>
    internal static Func<BiomeSector, uint> SectorColour = sector =>
    {
        UnityEngine.Color32 c = Heightmap.GetBiomeColor(sector);
        return BcColourMap.Pack(c.r, c.g, c.b, c.a);
    };

    /// <summary>
    /// The game's blend (<c>Heightmap.GetBiomeColor(float, float)</c>) inside the cell of one vertex, packed R &lt;&lt; 24 ... A. The vertex's position is recovered from <paramref name="ix"/> and
    /// <paramref name="iy"/> (<see cref="VertexPosition"/>) to find the cell, and the blend across the cell is SmoothStep again, so a grid of one cell gives exactly the game's colours.
    /// </summary>
    public uint GetColor(float ix, float iy, int width)
    {
        ColorCell(ix, width, out int cx, out float u);
        ColorCell(iy, width, out int cy, out float v);
        int i = cy * Size + cx;
        BiomeSector s0 = Sectors[i];
        BiomeSector s1 = Sectors[i + 1];
        BiomeSector s2 = Sectors[i + Size];
        BiomeSector s3 = Sectors[i + Size + 1];
        Func<BiomeSector, uint> colour = SectorColour;
        if (s0 == s1 && s0 == s2 && s0 == s3) return colour(s0);
        uint a = BcColourMap.Lerp32(colour(s0), colour(s1), u);
        uint b = BcColourMap.Lerp32(colour(s2), colour(s3), u);
        return BcColourMap.Lerp32(a, b, v);
    }

    private void ColorCell(float s, int width, out int cell, out float blend)
    {
        double g = VertexPosition(s, width) * Cells;
        cell = Math.Min(Math.Max((int)Math.Floor(g), 0), Cells - 1);
        blend = DUtils.SmoothStep(0f, 1f, (float)(g - cell));
    }

    /// <summary>
    /// The t with s = SmoothStep(0, 1, t) = 3t^2 - 2t^3 on 0 to 1, and exactly vertex / width when s is the value <c>Heightmap.RebuildRenderMesh</c> computes for a vertex of a heightmap that wide.
    /// </summary>
    internal static double VertexPosition(float s, int width)
    {
        double t = 0.5 - Math.Sin(Math.Asin(1.0 - 2.0 * MapMath.Clamp01(s)) / 3.0);
        if (width > 0)
        {
            double vertex = Math.Round(t * width);
            if (DUtils.SmoothStep(0f, 1f, (float)(vertex / width)) == s) return vertex / width;
        }
        return t;
    }

    // ------------------------------------------------------------------------------------------------------------ grids by corner array

    // Heightmap.Generate hands a build's corner array to its heightmap (m_cornerBiomes = m_buildData.m_cornerBiomes), so the array identifies the build a heightmap holds, and a grid can never be paired
    // with another build's corners. The array is held weakly, and an entry goes once its array is gone (the heightmap was rebuilt, or unloaded with its zone). Not a ConditionalWeakTable: the game's Mono
    // runs the Boehm collector, which has no ephemerons, so there a ConditionalWeakTable never lets a key or value go.
    private sealed class Entry
    {
        public readonly WeakReference Corners;
        public readonly BiomePrecisionGrid Grid;
        public Entry? Next;

        public Entry(BiomeSector[] corners, BiomePrecisionGrid grid, Entry? next)
        {
            Corners = new WeakReference(corners);
            Grid = grid;
            Next = next;
        }
    }

    private static readonly Dictionary<int, Entry> Table = new Dictionary<int, Entry>();
    private static int addsSincePrune;
    private const int PruneEvery = 256;
    private static int version;

    internal static void Add(BiomeSector[] corners, BiomePrecisionGrid grid)
    {
        int hash = RuntimeHelpers.GetHashCode(corners);
        lock (Table)
        {
            Table.TryGetValue(hash, out Entry? head);
            Table[hash] = new Entry(corners, grid, Live(head, corners));
            version++;
            if (++addsSincePrune >= PruneEvery) Prune();
        }
    }

    // The grid for this corner array in the table (whatever the precision is now).
    private static BiomePrecisionGrid? Find(BiomeSector[] corners)
    {
        int hash = RuntimeHelpers.GetHashCode(corners);
        lock (Table)
        {
            if (!Table.TryGetValue(hash, out Entry? entry)) return null;
            for (; entry != null; entry = entry.Next)
                if (ReferenceEquals(entry.Corners.Target, corners)) return entry.Grid;
        }
        return null;
    }

    /// <summary>The grid of the build these corners came from, while precision is on.</summary>
    internal static BiomePrecisionGrid? For(BiomeSector[]? corners)
    {
        if (Active <= 0 || corners == null) return null;
        return Find(corners);
    }

    // The main thread asks for the same tile thousands of times in a row (a mesh's vertices, a patch of grass): one remembered answer per thread, dropped whenever the table changes.
    private sealed class Memo
    {
        public object? Corners;
        public BiomePrecisionGrid? Grid;
        public int Version = -1;
    }

    [ThreadStatic] private static Memo? memo;

    /// <summary>
    /// The grid a heightmap's terrain was built with, while precision is on; re-read first when the tile's corner regions were replaced since (<c>AltBiomeLive</c>). Main thread (the only thread
    /// the three readers run on).
    /// </summary>
    internal static BiomePrecisionGrid? For(Heightmap heightmap)
    {
        if (Active <= 0) return null;
        BiomeSector[]? corners = heightmap.m_cornerBiomes;
        if (corners == null) return null;
        Memo m = memo ??= new Memo();
        int v = Volatile.Read(ref version);
        BiomePrecisionGrid? grid;
        if (ReferenceEquals(m.Corners, corners) && m.Version == v) grid = m.Grid;
        else
        {
            grid = Find(corners);
            m.Corners = corners;
            m.Grid = grid;
            m.Version = v;
        }
        if (grid == null || grid.SameCorners(corners)) return grid;
        WorldGenerator? wg = WorldGenerator.instance;
        if (wg == null) return grid;
        var sampler = new WorldBiomeSampler(wg);
        BiomePrecisionGrid fresh = grid.Reread(ref sampler, corners);
        Add(corners, fresh);
        m.Corners = corners;
        m.Grid = fresh;
        m.Version = Volatile.Read(ref version);
        return fresh;
    }

    internal static void Clear()
    {
        lock (Table)
        {
            Table.Clear();
            addsSincePrune = 0;
            version++;
        }
    }

    /// <summary>Drops the entries whose corner arrays are gone.</summary>
    internal static void Prune()
    {
        lock (Table)
        {
            addsSincePrune = 0;
            foreach (int hash in Table.Keys.ToList())
            {
                Entry? head = Live(Table[hash], null);
                if (head == null) Table.Remove(hash);
                else Table[hash] = head;
            }
        }
    }

    /// <summary>How many grids the table holds (tests and the status).</summary>
    internal static int Count
    {
        get
        {
            lock (Table)
            {
                int count = 0;
                foreach (Entry head in Table.Values)
                    for (Entry? e = head; e != null; e = e.Next) count++;
                return count;
            }
        }
    }

    // A chain without its dead entries and without the one for `except`, relinked in place (callers hold the lock).
    private static Entry? Live(Entry? head, object? except)
    {
        while (head != null && Drop(head, except)) head = head.Next;
        for (Entry? e = head; e != null; e = e.Next)
            while (e.Next != null && Drop(e.Next, except)) e.Next = e.Next.Next;
        return head;
    }

    private static bool Drop(Entry entry, object? except) => entry.Corners.Target is not { } target || ReferenceEquals(target, except);

    private static readonly GroundLatch Latch = new GroundLatch("biome precision (a terrain zone keeps the game's corner biomes)");

    /// <summary>Sampling a zone failed: logged once; that zone keeps the game's corner biomes.</summary>
    internal static void Failed(Exception e) => Latch.Report(e);
}
