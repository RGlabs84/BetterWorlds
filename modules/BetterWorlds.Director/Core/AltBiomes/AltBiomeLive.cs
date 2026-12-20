// Portions derived from Better Continents (GameUtils.PokeHeightmaps: clears the corner lists of the loaded tiles, LGPL-2.1, by Wubarrk): the tiles' cached corner regions.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Director.Core.AltBiomes;

/// <summary>
/// Live repaint, the tiles' side (ALTBIOMES-DESIGN 4.2 gap G2). A terrain tile (<c>Heightmap</c>) asks the biome grid for the regions at its four corners ONCE, when its
/// build data is made (<c>HeightmapBuilder.Build</c>), keeps them in the private <c>m_cornerBiomes</c> and appends them to <c>m_cornerBiomeList</c> and the public
/// <c>m_cornerAltBiomes</c> (<c>Heightmap.Generate</c>: the lists only ever grow). <c>SpawnSystem</c> reads <c>m_cornerAltBiomes</c>; <c>Heightmap.GetBiome</c> reads the corners.
/// When the biome grid is rebuilt while the game runs, the new grid has NEW <c>BiomeSector</c> objects and every loaded tile still holds the old grid's: a repainted alt biome
/// would not reach the spawn system until the tile is rebuilt. <see cref="RefreshLoadedHeightmaps"/> asks the live grid again for every loaded tile and replaces both lists
/// (no terrain rebuild, a few milliseconds). <c>BiomeGridRebuilder</c> calls it after every grid it publishes and after <c>AltBiomeEngine.Reassign</c>.
/// </summary>
public static class AltBiomeLive
{
    /// <summary>
    /// The four corner positions of a tile's biome sampling, exactly the formula of <c>HeightmapBuilder.Build</c>: the tile's centre moved by half its width in X and Z
    /// (a float sum), then the far corners by <c>width * scale</c> added in double. Order: (min x, min z), (max x, min z), (min x, max z), (max x, max z).
    /// </summary>
    public static void Corners(float centerX, float centerZ, int width, float scale, out float x0, out float z0, out float x1, out float z1)
    {
        float half = (float)width * scale * -0.5f;
        x0 = centerX + half;
        z0 = centerZ + half;
        x1 = (float)((double)x0 + (double)width * (double)scale);
        z1 = (float)((double)z0 + (double)width * (double)scale);
    }

    /// <summary>
    /// Main thread. Re-reads the four corner regions of every loaded terrain tile (the zones' tiles and the distant ring's) from the LIVE biome grid and replaces the tile's
    /// <c>m_cornerBiomeList</c> / <c>m_cornerAltBiomes</c>. Tiles that have not been built yet (no build data) are left alone: they ask the grid when they are. Returns the number
    /// of tiles refreshed (0 when there is no live grid or it is not ready).
    /// </summary>
    public static int RefreshLoadedHeightmaps()
    {
        try
        {
            WorldGenerator? wg = WorldGenerator.instance;
            AltBiomeWorldData? grid = wg?.m_world?.m_biomeData;
            if (wg == null || grid == null || !grid.IsReady) return 0;

            // a copy: refreshing must not depend on the game's own list staying put
            var tiles = new List<Heightmap>();
            foreach (IMonoUpdater updater in Heightmap.Instances)
                if (updater is Heightmap hm && hm != null) tiles.Add(hm);

            int refreshed = 0;
            foreach (Heightmap hm in tiles)
            {
                try
                {
                    if (RefreshTile(wg, hm)) refreshed++;
                }
                catch (Exception ex)
                {
                    BetterWorldsDirector.Log?.LogWarning($"[AltBiomes] A terrain tile's corner regions could not be refreshed: {ex.Message}");
                }
            }
            return refreshed;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[AltBiomes] The loaded terrain tiles could not be refreshed: {ex.Message}");
            return 0;
        }
    }

    private static bool RefreshTile(WorldGenerator wg, Heightmap hm)
    {
        HeightmapBuilder.HMBuildData? data = hm.m_buildData;
        if (data == null) return false;                 // never built: its first Generate() asks the live grid
        Corners(data.m_center.x, data.m_center.z, data.m_width, data.m_scale, out float x0, out float z0, out float x1, out float z1);

        BiomeSector[] corners = data.m_cornerBiomes;
        if (corners == null || corners.Length < 4) corners = data.m_cornerBiomes = new BiomeSector[4];
        corners[0] = wg.GetBiomeSector(x0, z0);
        corners[1] = wg.GetBiomeSector(x1, z0);
        corners[2] = wg.GetBiomeSector(x0, z1);
        corners[3] = wg.GetBiomeSector(x1, z1);
        hm.m_cornerBiomes = corners;                     // the tile keeps the build data's own array

        hm.m_cornerBiomeList.Clear();
        hm.m_cornerAltBiomes.Clear();
        foreach (BiomeSector sector in corners)
        {
            if (!hm.m_cornerBiomeList.Contains(sector)) hm.m_cornerBiomeList.Add(sector);
            foreach (AltBiome alt in sector.AltBiomes)
                if (!hm.m_cornerAltBiomes.Contains(alt)) hm.m_cornerAltBiomes.Add(alt);
        }
        return true;
    }
}
