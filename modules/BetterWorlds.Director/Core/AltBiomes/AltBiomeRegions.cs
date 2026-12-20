// Portions derived from Better Continents (BetterContinents.AltBiomeControl.cs: SampleKeys, SplitPlanted, ComputeStats and the copy of the game's flood fill, LGPL-2.1, by Wubarrk).

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using UnityEngine;

namespace BetterWorlds.Director.Core.AltBiomes;

/// <summary>What the engine knows about one region (<see cref="BiomeSector"/>) that the game does not keep: its area, a stable id, the first cell in reading order, and the planting on it.</summary>
internal sealed class SectorFacts
{
    /// <summary>Index in <c>AltBiomeWorldData.Sectors</c> (creation order).</summary>
    public int Id = -1;
    public int Area;
    /// <summary>The first cell of the region in reading order (rows, then columns): where the game's flood fill started it.</summary>
    public int SeedX = -1, SeedY = -1;
    public double HeightSum;
    /// <summary>The cell box of the region.</summary>
    public int MinX = int.MaxValue, MaxX = -1, MinY = int.MaxValue, MaxY = -1;
    /// <summary>The key of the class the region was split out for (0 = none).</summary>
    public int PlantKey;
    /// <summary>Keys of point plants that landed on the region.</summary>
    public List<int>? PointKeys;

    public bool Planted => PlantKey != 0 || PointKeys != null;

    /// <summary>The game's <c>HeightAvg</c> is (lowest + highest) / 2 over the region's BORDER cells only; this is the mean over the whole region.</summary>
    public float MeanHeight => Area > 0 ? (float)(HeightSum / Area) : 0f;

    /// <summary>Area over border cells: about how many cells wide the region is.</summary>
    public float Thickness(BiomeSector sector) => sector.EdgeCount > 0 ? (float)Area / sector.EdgeCount : Area;
}

/// <summary>What the engine built into one grid (an <see cref="AltBiomeWorldData"/>): the planted regions, what the placement run did, the facts, the hashes. Held per grid, so a rebuilt grid never sees the previous one's.</summary>
internal sealed class GridState
{
    /// <summary>The planting the regions were built with (null until a build or a run stamps it).</summary>
    public BuildStamp? Built;

    // ---- the split ----
    /// <summary>Every planted region (split out or reused), with the key it was planted for.</summary>
    public readonly Dictionary<BiomeSector, int> PartitionKeys = new Dictionary<BiomeSector, int>();
    /// <summary>The regions the split added: the game's own partition does not have them.</summary>
    public readonly HashSet<BiomeSector> SplitOut = new HashSet<BiomeSector>();
    /// <summary>Cells planted per key / painted but not claimed per key.</summary>
    public readonly long[] PlantedByKey = new long[256];
    public readonly long[] IgnoredByKey = new long[256];
    public long PlantedCells;
    public string PartitionSummary = "";
    public bool Split;

    // ---- the run ----
    public readonly HashSet<BiomeSector> PlantedSectors = new HashSet<BiomeSector>();
    public readonly Dictionary<BiomeSector, List<int>> Pinned = new Dictionary<BiomeSector, List<int>>();
    public readonly List<string> Notes = new List<string>();
    public readonly Dictionary<AltBiome, AltBiomeParams> Vanilla = new Dictionary<AltBiome, AltBiomeParams>();
    public readonly Dictionary<AltBiome, AltBiomeParams> Effective = new Dictionary<AltBiome, AltBiomeParams>();
    public AltBiomeMode RunMode;

    // ---- facts and hashes ----
    public Dictionary<BiomeSector, SectorFacts>? Facts;
    public int FactsSectorCount;
    public int GridHash, AssignmentHash;
    public bool HashesDone;

    public void ResetSplit()
    {
        PartitionKeys.Clear();
        SplitOut.Clear();
        Array.Clear(PlantedByKey, 0, PlantedByKey.Length);
        Array.Clear(IgnoredByKey, 0, IgnoredByKey.Length);
        PlantedCells = 0;
        PartitionSummary = "";
        Split = false;
        Facts = null;
    }
}

/// <summary>
/// The regions of the alt-biome grid (the game's <c>BiomeSector</c>s): the flood fill of <c>AltBiomeWorldData.GenerateSectors</c> copied line for line, the splitting of the
/// planted patches out of the game's regions, and the statistics pass. With nothing planted this builds exactly the regions, lists and statistics the game's own
/// <c>GenerateSectors</c> builds (the offline harness compares them field by field).
/// </summary>
internal static class AltBiomeRegions
{
    private static readonly ConditionalWeakTable<AltBiomeWorldData, GridState> States = new ConditionalWeakTable<AltBiomeWorldData, GridState>();

    /// <summary>The state of one grid (made when first asked).</summary>
    internal static GridState StateOf(AltBiomeWorldData data) => States.GetValue(data, _ => new GridState());

    /// <summary>The state of a grid the engine has already seen, or null.</summary>
    internal static GridState? PeekState(AltBiomeWorldData data) => States.TryGetValue(data, out GridState? s) ? s : null;

    /// <summary>AshLands, DeepNorth and Ocean are ONE region each in the game, however many patches of them there are.</summary>
    internal static bool IsGlobal(Heightmap.Biome biome) => biome == Heightmap.Biome.AshLands || biome == Heightmap.Biome.DeepNorth || biome == Heightmap.Biome.Ocean;

    // ------------------------------------------------------------------------------------------------------------------------------- build

    /// <summary>
    /// Everything <c>GenerateSectors</c> does before its final <c>GenerateAltBiomes()</c> call: the flood fill, the planted patches split out, the statistics.
    /// <paramref name="keys"/> is null or all zero when nothing is planted; <paramref name="fast"/> picks the parallel flat-array fill (<see cref="AltBiomeFastSectors"/>),
    /// which makes the same regions, lists and statistics.
    /// </summary>
    internal static void BuildSectors(AltBiomeWorldData data, byte[]? keys, GridState state, bool fast)
    {
        if (fast)
            AltBiomeFastSectors.FloodFill(data);
        else
            GameFloodFill(data);
        if (keys != null)
            SplitPlanted(data, keys, state);
        if (fast)
            AltBiomeFastSectors.AccumulateEdges(data);
        else
            AccumulateEdges(data);
        FinishStats(data);
    }

    /// <summary>Back to a grid with no regions (a build that failed half way): the game's own <c>GenerateSectors</c> can then run.</summary>
    internal static void ResetSectors(AltBiomeWorldData data)
    {
        data.Sectors.Clear();
        foreach (KeyValuePair<Heightmap.Biome, BiomeTypeInfo> kv in data.Biomes)
        {
            kv.Value.Sectors.Clear();
            kv.Value.AllPoints.Clear();
            kv.Value.AllPointsAboveSeaLevel.Clear();
        }
        Array.Clear(data.PointSectors, 0, data.PointSectors.Length);
        data.SectorsCalculated = false;
    }

    // ---- the game's flood fill (AltBiomeWorldData.cs:150-200), line for line -----------------------------------------------------

    private static void TryFill(AltBiomeWorldData data, ref BoolArray2D visited, Stack<BiomePointCoordinate> openList, Heightmap.BiomeIndex pBiome, BiomeSector pSector, short x, short y)
    {
        // AltBiomeWorldData.tryFill
        if (x >= 0 && y >= 0 && x < data.Size && y < data.Size && !visited[x, y] && data.PointBiomes[x, y] == pBiome)
        {
            ref BiomeSector reference = ref data.PointSectors[x, y];
            visited[x, y] = true;
            reference = pSector;
            data.Biomes[reference.Biome].AllPoints.Add(new BiomePointCoordinate(x, y));
            if (data.PointHeights[x, y] >= 30f)
                data.Biomes[reference.Biome].AllPointsAboveSeaLevel.Add(new BiomePointCoordinate(x, y));
            openList.Push(new BiomePointCoordinate(x, y));
        }
    }

    /// <summary>
    /// The first half of <c>GenerateSectors</c>: the world-wide AshLands, DeepNorth and Ocean regions first (EnvMan reads <c>Biomes[AshLands / DeepNorth].Sectors[0]</c>), then one
    /// region per 4-connected patch of any other biome, from its first cell in reading order, filled depth first. As in the game, a region's first cell is not added to its biome's
    /// point lists.
    /// </summary>
    internal static void GameFloodFill(AltBiomeWorldData data)
    {
        var stack = new Stack<BiomePointCoordinate>(1024);
        var visited = new BoolArray2D(new Vector2i(data.Size, data.Size));
        var dictionary = new Dictionary<Heightmap.BiomeIndex, BiomeSector>(3);
        data.Sectors.Add(new BiomeSector(data, Heightmap.Biome.AshLands));
        dictionary.Add(Heightmap.BiomeIndex.AshLands, data.Sectors[data.Sectors.Count - 1]);
        data.Sectors.Add(new BiomeSector(data, Heightmap.Biome.DeepNorth));
        dictionary.Add(Heightmap.BiomeIndex.DeepNorth, data.Sectors[data.Sectors.Count - 1]);
        data.Sectors.Add(new BiomeSector(data, Heightmap.Biome.Ocean));
        dictionary.Add(Heightmap.BiomeIndex.Ocean, data.Sectors[data.Sectors.Count - 1]);
        for (short y = 0; y < data.Size; y++)
        {
            for (short x = 0; x < data.Size; x++)
            {
                if (dictionary.TryGetValue(data.PointBiomes[x, y], out BiomeSector? value))
                {
                    data.PointSectors[x, y] = value;
                    visited[x, y] = true;
                    data.Biomes[value.Biome].AllPoints.Add(new BiomePointCoordinate(x, y));
                    if (data.PointHeights[x, y] >= 30f)
                        data.Biomes[value.Biome].AllPointsAboveSeaLevel.Add(new BiomePointCoordinate(x, y));
                }
            }
        }
        for (short y = 0; y < data.Size; y++)
        {
            for (short x = 0; x < data.Size; x++)
            {
                if (!visited[x, y])
                {
                    visited[x, y] = true;
                    var sector = new BiomeSector(data, data.PointBiomes[x, y].ToBiome());
                    data.Sectors.Add(sector);
                    data.PointSectors[x, y] = sector;
                    stack.Push(new BiomePointCoordinate(x, y));
                    while (stack.Count > 0)
                    {
                        BiomePointCoordinate point = stack.Pop();
                        Heightmap.BiomeIndex biome = data.PointBiomes[point.x, point.y];
                        BiomeSector owner = data.PointSectors[point.x, point.y];
                        TryFill(data, ref visited, stack, biome, owner, (short)(point.x + 1), point.y);
                        TryFill(data, ref visited, stack, biome, owner, (short)(point.x - 1), point.y);
                        TryFill(data, ref visited, stack, biome, owner, point.x, (short)(point.y + 1));
                        TryFill(data, ref visited, stack, biome, owner, point.x, (short)(point.y - 1));
                    }
                }
            }
        }
    }

    // ---- the game's statistics pass (AltBiomeWorldData.cs:202-259), with the two quirks kept ----------------------------------------

    /// <summary>
    /// For every interior cell with a 4-neighbour in another region (an "edge" cell), in reading order: the region's <c>EdgeCount</c>, the sum of the cell indices (its
    /// <c>Center</c> before the mean), the box (<c>Min</c> never moves: it starts at (0, 0), a quirk of the game kept), the FIRST differing neighbour (order -x, +x, -y, +y) in
    /// its <c>Neighbors</c>, and the lowest and highest height. A set beside each region's neighbour list answers what the game's <c>List.Contains</c> scan did (Ocean touches
    /// thousands of regions).
    /// </summary>
    internal static void AccumulateEdges(AltBiomeWorldData data)
    {
        int size = data.Size;
        BiomeSector[,] pointSectors = data.PointSectors;
        float[,] heights = data.PointHeights;
        var known = new Dictionary<BiomeSector, HashSet<BiomeSector>>();
        for (int i = 1; i < size - 1; i++)
        {
            for (int j = 1; j < size - 1; j++)
            {
                float height = heights[j, i];
                BiomeSector s = pointSectors[j, i];
                BiomeSector item;
                if ((item = pointSectors[j - 1, i]) != s || (item = pointSectors[j + 1, i]) != s || (item = pointSectors[j, i - 1]) != s || (item = pointSectors[j, i + 1]) != s)
                {
                    s.EdgeCount++;
                    s.Center += new Vector2(j, i);
                    if (j < s.Min.x) s.Min.x = j;
                    if (j > s.Max.x) s.Max.x = j;
                    if (i < s.Min.y) s.Min.y = i;
                    if (i > s.Max.y) s.Max.y = i;
                    if (!known.TryGetValue(s, out HashSet<BiomeSector>? set))
                        known[s] = set = new HashSet<BiomeSector>(s.Neighbors);
                    if (set.Add(item))
                        s.Neighbors.Add(item);
                    if (height < s.HeightMin) s.HeightMin = height;
                    if (height > s.HeightMax) s.HeightMax = height;
                }
            }
        }
    }

    /// <summary>
    /// The end of the statistics (AltBiomeWorldData.cs:239-259 and the distance pass): each region's centre, box and zones in metres from the sums, <c>HeightAvg</c>, then
    /// <c>SectorsCalculated</c> and <c>DistanceFromCenter</c>. Both zones come from <c>Min</c> (a quirk of the game), which makes the game's <c>IsDiscovered</c> loops dead: omitted.
    /// </summary>
    internal static void FinishStats(AltBiomeWorldData data)
    {
        // The grid's own conversion (the layout group's published numbers) in place of the game's MapSpaceToWorldSpace: the same float arithmetic, but it cannot depend on whether a JIT
        // inlined the game's small static method (and with it the vanilla numbers) into this code before the layout was patched.
        LayoutGridSpec grid = LayoutGrid.Current;
        foreach (KeyValuePair<Heightmap.Biome, BiomeTypeInfo> biome in data.Biomes)
        {
            foreach (BiomeSector s in biome.Value.Sectors)
            {
                if (s.EdgeCount > 0)
                {
                    s.Center = new Vector2(grid.CellToWorld(s.Center.x / (float)s.EdgeCount), grid.CellToWorld(s.Center.y / (float)s.EdgeCount));
                    s.Min = new Vector2(grid.CellToWorld(s.Min.x), grid.CellToWorld(s.Min.y));
                    s.Max = new Vector2(grid.CellToWorld(s.Max.x), grid.CellToWorld(s.Max.y));
                    s.MinZone = ZoneSystem.GetZone(new Vector3(s.Min.x, s.Min.y));
                    s.MaxZone = ZoneSystem.GetZone(new Vector3(s.Min.x, s.Min.y));
                    s.HeightAvg = (s.HeightMin + s.HeightMax) / 2f;
                }
            }
        }
        data.SectorsCalculated = true;
        foreach (KeyValuePair<Heightmap.Biome, BiomeTypeInfo> biome in data.Biomes)
            foreach (BiomeSector s in biome.Value.Sectors)
                s.DistanceFromCenter = Vector2.Distance(s.Center, Vector2.zero);
    }

    // ------------------------------------------------------------------------------------------------------------------------------- planting

    /// <summary>
    /// The class key of every cell, in the same row-major layout as the fast flood fill (<c>y * size + x</c>), 0 = unplanted. A cell outside the sampled disc (height -1000) stays
    /// part of the one outside-the-world ocean. A painted cell whose class does not take over its base biome stays 0 and is counted in <paramref name="state"/>.IgnoredByKey.
    /// Rows are sampled on every core; <paramref name="source"/>.KeyAt is called from the workers (no allocation, no Unity objects).
    /// </summary>
    internal static byte[] SampleKeys(AltBiomeWorldData data, IAltBiomeSource source, PlantResolution plan, GridState state)
    {
        int size = data.Size;
        var keys = new byte[size * size];
        var place = new float[size];
        LayoutGridSpec grid = LayoutGrid.Current;
        for (int k = 0; k < size; k++)
            place[k] = grid.CellToWorld(k);
        BiomeSector[] unused = Array.Empty<BiomeSector>();
        _ = unused;
        int workers = AltBiomeFastSectors.Workers(size);
        var planted = new long[workers, 256];
        var ignored = new long[workers, 256];
        float[,] heights = data.PointHeights;
        Heightmap.BiomeIndex[,] biomes = data.PointBiomes;
        AltBiomeFastSectors.ParallelRows(workers, 0, size, (band, y) =>
        {
            float wz = place[y];
            for (int x = 0; x < size; x++)
            {
                if (heights[x, y] == -1000f)
                    continue;
                int key = source.KeyAt(place[x], wz);
                if (key <= 0 || key > 255)
                    continue;
                if (plan.Claims(key, biomes[x, y].ToBiome()))
                {
                    keys[y * size + x] = (byte)key;
                    planted[band, key]++;
                }
                else
                    ignored[band, key]++;
            }
        });
        for (int band = 0; band < workers; band++)
        {
            for (int key = 1; key < 256; key++)
            {
                state.PlantedByKey[key] += planted[band, key];
                state.IgnoredByKey[key] += ignored[band, key];
                state.PlantedCells += planted[band, key];
            }
        }
        return keys;
    }

    /// <summary>
    /// Splitting. Each 4-connected patch of one key inside one game region becomes a region of its own; on AshLands, DeepNorth and Ocean all patches of one key form one region.
    /// Nothing is ever merged. A game region with no unplanted cell left is reused for its first planted patch, so no empty region is left behind and it keeps its place in the
    /// game's lists. A new region is appended to its biome's list AFTER the game's own regions (the constructor does that), which keeps <c>Biomes[AshLands / DeepNorth].Sectors[0]</c>
    /// (the region EnvMan substitutes at sea level) the game's.
    /// </summary>
    internal static void SplitPlanted(AltBiomeWorldData data, byte[] keys, GridState state)
    {
        int size = data.Size;
        BiomeSector[,] pointSectors = data.PointSectors;
        var total = new Dictionary<BiomeSector, int>();
        var planted = new Dictionary<BiomeSector, int>();
        BiomeSector? last = null;
        int lastTotal = 0, lastPlanted = 0;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                BiomeSector s = pointSectors[x, y];
                if (!ReferenceEquals(s, last))
                {
                    if (last != null)
                    {
                        total[last] = (total.TryGetValue(last, out int t0) ? t0 : 0) + lastTotal;
                        if (lastPlanted > 0)
                            planted[last] = (planted.TryGetValue(last, out int p0) ? p0 : 0) + lastPlanted;
                    }
                    last = s;
                    lastTotal = 0;
                    lastPlanted = 0;
                }
                lastTotal++;
                if (keys[y * size + x] != 0)
                    lastPlanted++;
            }
        }
        if (last != null)
        {
            total[last] = (total.TryGetValue(last, out int t1) ? t1 : 0) + lastTotal;
            if (lastPlanted > 0)
                planted[last] = (planted.TryGetValue(last, out int p1) ? p1 : 0) + lastPlanted;
        }
        if (planted.Count == 0)
            return;

        // Fully planted game regions are reused for their first planted patch.
        var reusable = new HashSet<BiomeSector>();
        foreach (KeyValuePair<BiomeSector, int> kv in planted)
            if (kv.Value == total[kv.Key])
                reusable.Add(kv.Key);
        int touched = planted.Count, reused = 0;
        var done = new bool[size * size];
        var globals = new Dictionary<(Heightmap.Biome, int), BiomeSector>();
        var stack = new Stack<BiomePointCoordinate>(1024);

        BiomeSector Claim(BiomeSector vanilla, int key)
        {
            if (reusable.Remove(vanilla))
            {
                state.PartitionKeys[vanilla] = key;
                reused++;
                return vanilla;
            }
            var t = new BiomeSector(data, vanilla.Biome);
            data.Sectors.Add(t);
            state.SplitOut.Add(t);
            state.PartitionKeys[t] = key;
            return t;
        }

        for (short y = 0; y < size; y++)
        {
            for (short x = 0; x < size; x++)
            {
                int key = keys[y * size + x];
                if (key == 0 || done[y * size + x])
                    continue;
                BiomeSector s = pointSectors[x, y];
                if (IsGlobal(s.Biome))
                {
                    if (!globals.TryGetValue((s.Biome, key), out BiomeSector? g))
                        globals.Add((s.Biome, key), g = Claim(s, key));
                    pointSectors[x, y] = g;
                    done[y * size + x] = true;
                    continue;
                }
                BiomeSector target = Claim(s, key);
                pointSectors[x, y] = target;
                done[y * size + x] = true;
                stack.Push(new BiomePointCoordinate(x, y));
                while (stack.Count > 0)
                {
                    BiomePointCoordinate pt = stack.Pop();
                    Carve(pt.x + 1, pt.y);
                    Carve(pt.x - 1, pt.y);
                    Carve(pt.x, pt.y + 1);
                    Carve(pt.x, pt.y - 1);
                }

                void Carve(int nx, int ny)
                {
                    if (nx < 0 || ny < 0 || nx >= size || ny >= size || done[ny * size + nx])
                        return;
                    if (keys[ny * size + nx] != key || pointSectors[nx, ny] != s)
                        return;
                    pointSectors[nx, ny] = target;
                    done[ny * size + nx] = true;
                    stack.Push(new BiomePointCoordinate((short)nx, (short)ny));
                }
            }
        }
        state.Split = true;
        state.PartitionSummary = $"split {state.PartitionKeys.Count} planted region(s) out of {touched} region(s) ({reused} fully planted and reused), {state.PlantedCells} of {(long)size * size} grid points planted";
    }

    // ------------------------------------------------------------------------------------------------------------------------------- facts

    /// <summary>
    /// Area, id, first cell, height sum and box of every region: one pass over the grid, columns outermost so the arrays are read in memory order (the first cell is the lowest
    /// row, then the lowest column, as the game's reading order gives it). Cached per grid; made again when the region count changed.
    /// </summary>
    internal static Dictionary<BiomeSector, SectorFacts> EnsureFacts(AltBiomeWorldData data)
    {
        GridState state = StateOf(data);
        if (state.Facts != null && state.FactsSectorCount == data.Sectors.Count)
        {
            RefreshPlanting(data, state);
            return state.Facts;
        }
        var facts = new Dictionary<BiomeSector, SectorFacts>(data.Sectors.Count + 16);
        for (int i = 0; i < data.Sectors.Count; i++)
            facts[data.Sectors[i]] = new SectorFacts { Id = i };
        int size = data.Size;
        BiomeSector[,] pointSectors = data.PointSectors;
        float[,] heights = data.PointHeights;
        BiomeSector? last = null;
        SectorFacts? info = null;
        for (int x = 0; x < size; x++)
        {
            for (int y = 0; y < size; y++)
            {
                BiomeSector s = pointSectors[x, y];
                if (s == null)
                    continue;
                if (!ReferenceEquals(s, last))
                {
                    last = s;
                    if (!facts.TryGetValue(s, out info))
                        facts[s] = info = new SectorFacts();
                }
                info!.Area++;
                info.HeightSum += heights[x, y];
                if (info.SeedY < 0 || y < info.SeedY || (y == info.SeedY && x < info.SeedX))
                {
                    info.SeedX = x;
                    info.SeedY = y;
                }
                if (x < info.MinX) info.MinX = x;
                if (x > info.MaxX) info.MaxX = x;
                if (y < info.MinY) info.MinY = y;
                if (y > info.MaxY) info.MaxY = y;
            }
        }
        state.Facts = facts;
        state.FactsSectorCount = data.Sectors.Count;
        RefreshPlanting(data, state);
        return facts;
    }

    /// <summary>Planting changes between runs without changing the regions (point plants are resolved per run): put it on the facts again.</summary>
    internal static void RefreshPlanting(AltBiomeWorldData data, GridState state)
    {
        if (state.Facts == null)
            return;
        foreach (SectorFacts f in state.Facts.Values)
        {
            f.PlantKey = 0;
            f.PointKeys = null;
        }
        foreach (KeyValuePair<BiomeSector, int> kv in state.PartitionKeys)
            if (state.Facts.TryGetValue(kv.Key, out SectorFacts? f))
                f.PlantKey = kv.Value;
        foreach (KeyValuePair<BiomeSector, List<int>> kv in state.Pinned)
            if (state.Facts.TryGetValue(kv.Key, out SectorFacts? f))
                f.PointKeys = kv.Value;
    }

    internal static SectorFacts FactsOf(AltBiomeWorldData data, BiomeSector sector)
    {
        Dictionary<BiomeSector, SectorFacts> facts = EnsureFacts(data);
        return facts.TryGetValue(sector, out SectorFacts? f) ? f : new SectorFacts();
    }
}
