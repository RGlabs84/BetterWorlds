// Derived from Better Continents 10 (LGPL-2.1): BetterContinents.HeightmapPatch (GetBiomeColorPatchAfterTerritories / VertexColor, GetBiomePatch, HaveBiomePatch, HeightmapBuilderBuildPatch)
// and the order Patcher.cs gives them.

using System;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// <c>Heightmap.GetBiomeColor(float ix, float iy)</c>, the colour of one terrain vertex (the four texture weights the terrain shader reads; <c>RebuildRenderMesh</c> asks with ix = SmoothStep(column /
/// width), iy likewise). One prefix owns it for both features that use it, as in BC10: the terrain map (<see cref="TerrainMapData"/>) wins where it has a colour, then the biome precision grid
/// (<see cref="BiomePrecisionGrid"/>), and otherwise the game blends the zone's four corners. After Expand World Data's prefix: where it gave the colour (its territory colours, <c>__runOriginal</c>
/// false) the grid keeps it, as the game's blend would, and the terrain map still wins (BC10's rule for a world made since its 0.10).
/// <para>
/// The terrain map reads the vertex at <c>position + ix * 64 - 32</c>, taking ix as a linear position as BC10 does (up to about 6 m nearer the zone's edges than the vertex), so a map made for BC10
/// lands where it did there. Main thread only (the game colours terrain there); one volatile read when neither feature is on; never throws.
/// </para>
/// </summary>
[HarmonyPatch(typeof(Heightmap), nameof(Heightmap.GetBiomeColor), new[] { typeof(float), typeof(float) })]
internal static class GroundColorPatch
{
    private static readonly GroundLatch Latch = new GroundLatch("terrain map / biome precision colours");

    // The tile being coloured: RebuildRenderMesh asks for every vertex of one tile in a row, so its position is read once per tile (and build), and the terrain map's Expand World Data names are
    // looked at once per tile.
    [ThreadStatic] private static Heightmap? lastTile;
    [ThreadStatic] private static BiomeSector[]? lastCorners;
    [ThreadStatic] private static TerrainMapData? lastTerrain;
    [ThreadStatic] private static Vector3 lastPosition;

    [HarmonyAfter(ExpandWorldCompat.ExpandWorldDataGuid)]
    private static bool Prefix(Heightmap __instance, float ix, float iy, ref Color __result, bool __runOriginal)
    {
        TerrainMapData? terrain = TerrainMapData.Current;
        if (terrain == null && BiomePrecisionGrid.Active <= 0) return true;
        try
        {
            if (terrain != null)
            {
                Vector3 position = TilePosition(__instance, terrain);
                float x = position.x + ix * 64f - 32f;
                float z = position.z + iy * 64f - 32f;
                if (terrain.TryColour(x, z, out Color colour))
                {
                    __result = colour;
                    return false;
                }
            }
            if (!__runOriginal) return false;                    // an earlier prefix gave the colour (Expand World Data's territory): it stands
            BiomePrecisionGrid? grid = BiomePrecisionGrid.For(__instance);
            if (grid == null) return true;
            uint p = grid.GetColor(ix, iy, __instance.m_width);
            __result = new Color((float)(int)(p >> 24) / 255f, (float)(int)((p >> 16) & 0xFF) / 255f, (float)(int)((p >> 8) & 0xFF) / 255f, (float)(int)(p & 0xFF) / 255f);
            return false;
        }
        catch (Exception ex)
        {
            Latch.Report(ex);
            return true;
        }
    }

    private static Vector3 TilePosition(Heightmap tile, TerrainMapData terrain)
    {
        BiomeSector[]? corners = tile.m_cornerBiomes;
        if (!ReferenceEquals(tile, lastTile) || !ReferenceEquals(corners, lastCorners) || !ReferenceEquals(terrain, lastTerrain))
        {
            lastPosition = tile.transform.position;
            lastTile = tile;
            lastCorners = corners;
            lastTerrain = terrain;
            terrain.RefreshEwd();
        }
        return lastPosition;
    }

    /// <summary>Forgets the remembered tile (a world ends: its heightmaps are destroyed).</summary>
    internal static void Forget()
    {
        lastTile = null;
        lastCorners = null;
        lastTerrain = null;
    }
}

/// <summary>
/// <c>Heightmap.GetBiome(Vector3 point, float oceanLevel, bool waterAlwaysOcean)</c>: grass (<c>ClutterSystem</c>), vegetation and spawn points (<c>ZoneSystem.GetGroundData</c>),
/// <c>Heightmap.FindBiome</c> and building ask this. With biome precision the grid's cell decides (<see cref="BiomePrecisionGrid.GetBiome"/>). The distant terrain ring, <c>waterAlwaysOcean</c> and a
/// tile built while precision was off keep the game's answer. Main thread; one volatile read while precision is off; never throws.
/// </summary>
[HarmonyPatch(typeof(Heightmap), nameof(Heightmap.GetBiome), new[] { typeof(Vector3), typeof(float), typeof(bool) })]
internal static class HeightmapBiomePrecisionPatch
{
    private static readonly GroundLatch Latch = new GroundLatch("biome precision (Heightmap.GetBiome)");

    private static bool Prefix(Heightmap __instance, Vector3 point, bool waterAlwaysOcean, ref Heightmap.Biome __result)
    {
        if (BiomePrecisionGrid.Active <= 0) return true;
        try
        {
            if (__instance.m_isDistantLod || waterAlwaysOcean) return true;
            BiomePrecisionGrid? grid = BiomePrecisionGrid.For(__instance);
            if (grid == null) return true;
            __instance.WorldToNormalizedHM(point, out float x, out float y);
            __result = grid.GetBiome(x, y);
            return false;
        }
        catch (Exception ex)
        {
            Latch.Report(ex);
            return true;
        }
    }
}

/// <summary>
/// <c>Heightmap.HaveBiome(Biome)</c>, the "is this biome in the zone" test before the game places a vegetation type (<c>ZoneSystem.PlaceVegetation</c>) or runs a spawner
/// (<c>SpawnSystem.UpdateSpawnList</c>). The game reads the four corners; a biome the precision grid finds between them passes too, or <c>GetBiome</c> would name a biome that never gets its
/// vegetation or spawns. Only ever widens: each point is still checked with <c>GetBiome</c>. Main thread; never throws.
/// </summary>
[HarmonyPatch(typeof(Heightmap), nameof(Heightmap.HaveBiome), new[] { typeof(Heightmap.Biome) })]
internal static class HeightmapHaveBiomePrecisionPatch
{
    private static readonly GroundLatch Latch = new GroundLatch("biome precision (Heightmap.HaveBiome)");

    private static void Postfix(Heightmap __instance, Heightmap.Biome biome, ref bool __result)
    {
        if (__result || BiomePrecisionGrid.Active <= 0) return;
        try
        {
            BiomePrecisionGrid? grid = BiomePrecisionGrid.For(__instance);
            if (grid != null) __result = (grid.Biomes & biome) != 0;
        }
        catch (Exception ex)
        {
            Latch.Report(ex);
        }
    }
}

/// <summary>
/// <c>HeightmapBuilder.Build</c>, on the game's terrain builder thread: samples the finished build's biome precision grid (<see cref="BiomePrecisionGrid.Attach"/>). Priority Low: after the
/// Director's own postfix, which builds a tile again when the world's configuration changed during its build (that inner build is sampled, and this one then finds its grid made). Inert while
/// precision is 0 (one volatile read). An exception would end the builder thread and every later zone would wait for it for ever: none leaves here.
/// </summary>
[HarmonyPatch(typeof(HeightmapBuilder), "Build")]
internal static class BiomePrecisionBuildPatch
{
    [HarmonyPriority(Priority.Low)]
    private static void Postfix(HeightmapBuilder.HMBuildData data)
    {
        if (BiomePrecisionGrid.Active <= 0) return;
        try
        {
            BiomePrecisionGrid.Attach(data);
        }
        catch (Exception e)
        {
            BiomePrecisionGrid.Failed(e);
        }
    }
}
