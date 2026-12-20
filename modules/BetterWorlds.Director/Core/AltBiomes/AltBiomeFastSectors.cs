// Portions derived from Better Continents (BetterContinents.AltBiomeControl.cs: FloodFill and ComputeStats on flat arrays and every core, LGPL-2.1, by Wubarrk).

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace BetterWorlds.Director.Core.AltBiomes;

/// <summary>
/// The regions, sooner. The game's <c>GenerateSectors</c> floods the grid into regions one cell at a time, with a dictionary look-up per cell and a scan of a region's
/// neighbour list per border cell: seconds on the 6340 x 6340 grid of a 32 km world and tens of seconds on the 8192 x 8192 grid of a 65 to 100 km world, on the main thread, as
/// the host loads it, as each player joins and (in design mode) at every alt-biome repaint. <see cref="FloodFill"/> and <see cref="AccumulateEdges"/> make the SAME regions,
/// the same lists in the same order and the same statistics. What does not depend on order (the world-wide regions' cells, where the border cells are) is found on every core
/// and joined in the game's order; what does (the flood, each region's sums) runs in the game's order on flat arrays. The offline harness compares the result with the game's own
/// method on random and noisy grids at 2048 and 6340 cells a side. Required for live alt repaint on a big world.
/// </summary>
internal static class AltBiomeFastSectors
{
    /// <summary>
    /// The grid side from which the engine uses these (the game's own method is quick enough below it). 0 or negative: always; int.MaxValue: never.
    /// Settable by the offline tests.
    /// </summary>
    internal static int UseFromGridSide = 3072;

    internal static bool UseFor(AltBiomeWorldData data) => data.Size >= UseFromGridSide;

    /// <summary>The cores a grid's work is spread over: all of them, and a band of at least 16 rows each.</summary>
    internal static int Workers(int rows) => Math.Max(1, Math.Min(WorkersOverride > 0 ? WorkersOverride : Environment.ProcessorCount, rows / 16));

    /// <summary>For the offline tests: the same grid on 1, 4 and 16 cores must give the same regions.</summary>
    internal static int WorkersOverride;

    /// <summary>Runs <paramref name="body"/>(row) for the rows in [from, to) on up to <paramref name="workers"/> cores, rows handed out as they free up.</summary>
    internal static void ParallelFor(int workers, int from, int to, Action<int> body)
    {
        if (workers <= 1 || to - from < 2)
        {
            for (int i = from; i < to; i++)
                body(i);
            return;
        }
        Parallel.For(from, to, new ParallelOptions { MaxDegreeOfParallelism = workers }, body);
    }

    /// <summary>Runs <paramref name="body"/>(band, row) with the rows split into <paramref name="workers"/> contiguous bands, so each band can own its own counters.</summary>
    internal static void ParallelRows(int workers, int from, int to, Action<int, int> body)
    {
        int n = to - from;
        if (workers < 1) workers = 1;
        int First(int band) => from + (int)((long)band * n / workers);
        ParallelFor(workers, 0, workers, band =>
        {
            for (int row = First(band), end = First(band + 1); row < end; row++)
                body(band, row);
        });
    }

    // The neighbours the game's tryFill tries, in its order: x + 1, x - 1, y + 1, y - 1.
    private static readonly int[] FillX = { 1, -1, 0, 0 };
    private static readonly int[] FillY = { 0, 0, 1, -1 };

    /// <summary>
    /// The first half of <c>GenerateSectors</c> (AltBiomeWorldData.cs:150-200): the world-wide AshLands, DeepNorth and Ocean regions, then every other region from its first cell in
    /// reading order (rows, then columns), filled depth first from a stack as <c>tryFill</c> does. As in the game, a region's first cell is not added to its biome's point lists.
    /// </summary>
    internal static void FloodFill(AltBiomeWorldData data)
    {
        int size = data.Size, n = size * size;
        Heightmap.BiomeIndex[,] pointBiomes = data.PointBiomes;
        float[,] heights = data.PointHeights;
        BiomeSector[,] pointSectors = data.PointSectors;
        // In reading order (y * size + x): each cell's biome, and whether it counts as above the sea (the 30 m of the game's point lists).
        var biome = new byte[n];
        var above = new bool[n];
        var visited = new bool[n];
        int workers = Workers(size);
        ParallelFor(workers, 0, size, y =>
        {
            for (int x = 0, k = y * size; x < size; x++, k++)
            {
                biome[k] = (byte)pointBiomes[x, y];
                above[k] = heights[x, y] >= 30f;
            }
        });

        // The world-wide regions first, as the game does: EnvMan reads Biomes[AshLands / DeepNorth].Sectors[0] (EnvMan.cs:705).
        Heightmap.Biome[] globals = { Heightmap.Biome.AshLands, Heightmap.Biome.DeepNorth, Heightmap.Biome.Ocean };
        int G = globals.Length;
        var global = new BiomeSector[G];
        var slot = new int[256];
        for (int b = 0; b < slot.Length; b++)
            slot[b] = -1;
        for (int g = 0; g < G; g++)
        {
            global[g] = new BiomeSector(data, globals[g]);
            data.Sectors.Add(global[g]);
            slot[(int)globals[g].ToBiomeIndex()] = g;
        }
        // Their cells, a band of rows per core: counted, then written at each band's place in the lists, so the lists are in reading order as the game's are.
        var counts = new int[workers, G, 2];
        int First(int band) => (int)((long)band * size / workers);
        ParallelFor(workers, 0, workers, band =>
        {
            for (int k = First(band) * size, end = First(band + 1) * size; k < end; k++)
            {
                int g = slot[biome[k]];
                if (g >= 0)
                {
                    counts[band, g, 0]++;
                    if (above[k])
                        counts[band, g, 1]++;
                }
            }
        });
        var all = new BiomePointCoordinate[G][];
        var high = new BiomePointCoordinate[G][];
        var at = new int[workers, G, 2];
        for (int g = 0; g < G; g++)
        {
            int sumAll = 0, sumHigh = 0;
            for (int band = 0; band < workers; band++)
            {
                at[band, g, 0] = sumAll;
                at[band, g, 1] = sumHigh;
                sumAll += counts[band, g, 0];
                sumHigh += counts[band, g, 1];
            }
            all[g] = new BiomePointCoordinate[sumAll];
            high[g] = new BiomePointCoordinate[sumHigh];
        }
        ParallelFor(workers, 0, workers, band =>
        {
            var nextAll = new int[G];
            var nextHigh = new int[G];
            for (int g = 0; g < G; g++)
            {
                nextAll[g] = at[band, g, 0];
                nextHigh[g] = at[band, g, 1];
            }
            for (int y = First(band), end = First(band + 1); y < end; y++)
            {
                for (int x = 0, k = y * size; x < size; x++, k++)
                {
                    int g = slot[biome[k]];
                    if (g >= 0)
                    {
                        pointSectors[x, y] = global[g];
                        visited[k] = true;
                        var point = new BiomePointCoordinate((short)x, (short)y);
                        all[g][nextAll[g]++] = point;
                        if (above[k])
                            high[g][nextHigh[g]++] = point;
                    }
                }
            }
        });
        for (int g = 0; g < G; g++)
        {
            global[g].BiomeType.AllPoints.AddRange(all[g]);
            global[g].BiomeType.AllPointsAboveSeaLevel.AddRange(high[g]);
        }

        // Every other region, in reading order of its first cell.
        var open = new int[1024];
        for (int y = 0, k = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++, k++)
            {
                if (visited[k])
                    continue;
                visited[k] = true;
                byte own = biome[k];
                var sector = new BiomeSector(data, ((Heightmap.BiomeIndex)own).ToBiome());
                data.Sectors.Add(sector);
                pointSectors[x, y] = sector;
                List<BiomePointCoordinate> points = sector.BiomeType.AllPoints;
                List<BiomePointCoordinate> highPoints = sector.BiomeType.AllPointsAboveSeaLevel;
                int top = 0;
                open[top++] = k;
                while (top > 0)
                {
                    int p = open[--top];
                    int px = p % size, py = p / size;
                    for (int d = 0; d < 4; d++)
                    {
                        int qx = px + FillX[d], qy = py + FillY[d];
                        if (qx < 0 || qy < 0 || qx >= size || qy >= size)
                            continue;
                        int q = qy * size + qx;
                        if (visited[q] || biome[q] != own)
                            continue;
                        visited[q] = true;
                        pointSectors[qx, qy] = sector;
                        var point = new BiomePointCoordinate((short)qx, (short)qy);
                        points.Add(point);
                        if (above[q])
                            highPoints.Add(point);
                        if (top == open.Length)
                            Array.Resize(ref open, open.Length * 2);
                        open[top++] = q;
                    }
                }
            }
        }
    }

    /// <summary>
    /// The statistics pass (AltBiomeWorldData.cs:202-237): each region's border cells (those with a neighbour in another region), their count, sum, box, the regions they touch and
    /// the heights at them. The border cells are found on every core, then taken in the game's order (rows, then columns), so the sums and the neighbour lists come out as the game's.
    /// </summary>
    internal static void AccumulateEdges(AltBiomeWorldData data)
    {
        int size = data.Size;
        BiomeSector[,] pointSectors = data.PointSectors;
        float[,] heights = data.PointHeights;
        var edges = new List<int>?[size];
        ParallelFor(Workers(size), 1, size - 1, i =>
        {
            List<int>? row = null;
            for (int j = 1; j < size - 1; j++)
            {
                BiomeSector c = pointSectors[j, i];
                if (pointSectors[j - 1, i] != c || pointSectors[j + 1, i] != c || pointSectors[j, i - 1] != c || pointSectors[j, i + 1] != c)
                    (row ??= new List<int>()).Add(j);
            }
            edges[i] = row;
        });
        var known = new Dictionary<BiomeSector, HashSet<BiomeSector>>();
        for (int i = 1; i < size - 1; i++)
        {
            List<int>? row = edges[i];
            if (row == null)
                continue;
            foreach (int j in row)
            {
                float h = heights[j, i];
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
                    if (h < s.HeightMin) s.HeightMin = h;
                    if (h > s.HeightMax) s.HeightMax = h;
                }
            }
        }
    }
}
