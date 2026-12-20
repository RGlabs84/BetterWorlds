using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.API;

/// <summary>
/// Capability interface for modules that alter or sample raw terrain heights and biome placement (BetterLands).
/// </summary>
public interface ITerrainModifier : IBetterWorldsModule
{
    float GetHeight(float wx, float wz);
    Heightmap.Biome GetBiome(float wx, float wz);
}

/// <summary>
/// Capability interface for ocean physics, water depth, and currents (BetterOceans).
/// RESERVED: no module implements this in this release and nothing queries it.
/// </summary>
public interface IOceanPhysics : IBetterWorldsModule
{
    Vector3 GetCurrentVector(float wx, float wz);
    float GetOceanDepth(float wx, float wz);
    bool IsPolarSea(float wx, float wz);
    bool IsBoilingSea(float wx, float wz);
}

/// <summary>
/// Capability interface for multi-elevation lake and river networks (BetterLakes).
/// </summary>
public interface ILakeProvider : IBetterWorldsModule
{
    bool TryGetLakeLevel(float wx, float wz, out float lakeLevel);
    bool IsOnLakeBed(float wx, float wz);
}

/// <summary>What kind of water a point is in.</summary>
public enum WaterKind : byte
{
    None = 0,
    Lake = 1,
    River = 2,
    Stream = 3
}

/// <summary>Water at a point: which body, the height of its surface and how deep it is there.</summary>
public readonly struct WaterHit
{
    public readonly WaterKind Kind;
    public readonly string Id;
    public readonly float SurfaceY;
    public readonly float Depth;

    public WaterHit(WaterKind kind, string id, float surfaceY, float depth)
    {
        Kind = kind;
        Id = id ?? "";
        SurfaceY = surfaceY;
        Depth = depth;
    }
}

/// <summary>Where a polyline (a road) meets a river or stream: the position, the water's width there, what it is and which one.</summary>
public readonly struct WaterCrossing
{
    public readonly Vector2 Position;
    public readonly float Width;
    public readonly WaterKind Kind;
    public readonly string Id;

    public WaterCrossing(Vector2 position, float width, WaterKind kind, string id)
    {
        Position = position;
        Width = width;
        Kind = kind;
        Id = id ?? "";
    }
}

/// <summary>
/// Capability interface for the water of a world: lakes at any height, rivers and streams (BetterLakes). Answers come from immutable snapshots and are safe on any thread. How a road crosses
/// water (a ford, a bridge, nothing) is the roads' decision; this only says where the water is. <see cref="ILakeProvider"/> stays and answers from the same data.
/// </summary>
public interface IWaterProvider : IBetterWorldsModule
{
    /// <summary>Is there water at this point: a lake (its built shape when ready, else its disc), a river channel or a stream. <paramref name="hit"/> is meaningful only when true.</summary>
    bool TryGetWater(float wx, float wz, out WaterHit hit);

    /// <summary>Is the point in a river's channel or on its banks - what the carve lowers - within <paramref name="margin"/> metres.</summary>
    bool IsInRiverChannel(float wx, float wz, float margin);

    /// <summary>Appends where the polyline (world X, Z) meets a river or stream to <paramref name="into"/>; returns how many were added.</summary>
    int FindCrossings(IReadOnlyList<Vector2> polyline, List<WaterCrossing> into);
}

/// <summary>
/// Capability interface for dynamic weather, storm fronts, and wind (BetterWeather).
/// RESERVED: no module implements this in this release and nothing queries it.
/// </summary>
public interface IWeatherDirector : IBetterWorldsModule
{
    Vector3 GetWindVector(float wx, float wz);
    string GetActiveWeatherOverride();
    void SetWeatherOverride(string? weatherName);
}

/// <summary>
/// Capability interface for road and pathway networks (BetterRoutes).
/// </summary>
public interface IRouteDirector : IBetterWorldsModule
{
    bool IsOnRoad(float wx, float wz, out float roadWidth);
}

/// <summary>
/// Capability interface for advanced vegetation density and tree management (BetterVegetation).
/// RESERVED: no module implements this in this release and nothing queries it.
/// </summary>
public interface IVegetationDirector : IBetterWorldsModule
{
    bool ShouldSuppressVegetation(float wx, float wz, string prefabName);
}

/// <summary>
/// Capability interface for dynamic wildlife and monster ecology (BetterSpawns).
/// </summary>
public interface ISpawnDirector : IBetterWorldsModule
{
    bool ModifySpawnCandidate(SpawnSystem.SpawnData spawnData, Vector3 spawnPoint);
}

/// <summary>
/// Capability interface for procedural landmarks, ruins, and cairns (BetterLocations).
/// </summary>
public interface ILocationDirector : IBetterWorldsModule
{
    bool FilterLocationPlacement(ZoneSystem.ZoneLocation location, Vector3 position);
}

/// <summary>
/// Reserved interface hook for subterranean voids and seamless cliff caves (BetterCaves). Nothing calls it yet.
/// (Since 1.1.0: the unused ApplyCavernCarving(Heightmap, Span&lt;float&gt;) member was removed so the Director does not depend on
/// System.Memory at runtime; Valheim's Mono does not ship that assembly everywhere.)
/// </summary>
public interface ICaveModule : IBetterWorldsModule
{
    bool IsSubterraneanVoid(float wx, float wy, float wz);
}

/// <summary>
/// Capability interface for procedural settlements, blueprint layouts, and town boundaries (BetterTowns).
/// </summary>
public interface ITownDirector : IBetterWorldsModule
{
    bool IsInsideTown(float wx, float wz, out string townName);
}

