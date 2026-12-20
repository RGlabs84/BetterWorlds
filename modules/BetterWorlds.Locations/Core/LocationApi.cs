using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core.Maps;
using BetterWorlds.Locations.Patches;
using UnityEngine;

namespace BetterWorlds.Locations.Core;

/// <summary>One instance of a location in the world (placed or still waiting for its zone to be visited).</summary>
public readonly struct LocationInstanceInfo
{
    /// <summary>The location's prefab name (<c>ZoneLocation.m_prefabName</c>) and its asset name (what the game spawns).</summary>
    public readonly string PrefabName, AssetName;
    public readonly Vector2s Zone;
    /// <summary>The location's position (its entrance, for a dungeon).</summary>
    public readonly Vector3 Position;
    /// <summary>True once the zone has been generated and the location spawned.</summary>
    public readonly bool Placed;
    public readonly ZoneSystem.ZoneLocation Location;

    public LocationInstanceInfo(string prefabName, string assetName, Vector2s zone, Vector3 position, bool placed, ZoneSystem.ZoneLocation location)
    {
        PrefabName = prefabName;
        AssetName = assetName;
        Zone = zone;
        Position = position;
        Placed = placed;
        Location = location;
    }

    /// <summary>Where this location's interior is built: 5000 m above the entrance, at the middle of its zone (<c>Location.Awake</c>). Meaningful for a dungeon.</summary>
    public Vector3 InteriorCentre => LocationApi.InteriorCentre(Position);
}

/// <summary>A pin of the location map that was placed in this session.</summary>
public readonly struct PlacedPin
{
    /// <summary>The location's prefab name and the legend name the map used for it.</summary>
    public readonly string PrefabName, LegendName;
    public readonly float X, Z;

    public PlacedPin(string prefabName, string legendName, float x, float z)
    {
        PrefabName = prefabName;
        LegendName = legendName;
        X = x;
        Z = z;
    }
}

/// <summary>
/// The small public face of BetterLocations for the modules that build on it (a dungeon module, a quest module): which of the game's locations a world keeps under <c>skipDefaultLocations</c>, the pins the location map
/// placed, and how to find an instance of a location (and a dungeon's interior). Read only; nothing here changes the world. Call from the main thread.
/// </summary>
public static class LocationApi
{
    /// <summary>The skip plan of the running world: whether default locations are skipped, which are kept, and the counts of the kept ones.</summary>
    public static SkipPlan SkipPlan => LocationFilterEngine.CurrentSkipPlan(MapCfg.ForWorld());

    /// <summary>
    /// True when the game's own placement of this location is in effect in the running world: skipping is off, or the location is on the keep list (names, wildcards, @groups), or it is the start temple.
    /// </summary>
    public static bool IsDefaultPlacementKept(string prefabName)
    {
        SkipPlan plan = SkipPlan;
        return !plan.Skip || string.Equals(prefabName, "StartTemple", StringComparison.OrdinalIgnoreCase) || plan.Keep.Keeps(prefabName);
    }

    /// <summary>The prefab names of a group (<c>@crypts</c>, <c>@dungeons</c>), or null for an unknown group.</summary>
    public static IReadOnlyList<string>? GroupMembers(string group) => LocationGroups.Members(group);

    /// <summary>True when the prefab name is one of the game's dungeon entrances (<c>@dungeons</c>).</summary>
    public static bool IsDungeon(string prefabName) => LocationGroups.IsDungeon(prefabName);

    /// <summary>The pins the location map placed in this session (generation or <c>bw_pins apply</c>), resolved to the locations they stand for. Empty on a client and before any pin was placed.</summary>
    public static IReadOnlyList<PlacedPin> PlacedPins => LocationMapPass.PlacedPins();

    /// <summary>
    /// Every instance of a location whose prefab name or asset name <paramref name="matches"/> accepts, placed or not. <c>placedOnly</c> keeps the ones whose zone has been generated (a dungeon that exists in the world).
    /// </summary>
    public static List<LocationInstanceInfo> FindInstances(Func<string, bool> matches, bool placedOnly = false)
    {
        var found = new List<LocationInstanceInfo>();
        ZoneSystem? zs = ZoneSystem.instance;
        if (zs?.m_locationInstances == null) return found;
        foreach (KeyValuePair<Vector2s, ZoneSystem.LocationInstance> kv in zs.m_locationInstances)
        {
            ZoneSystem.ZoneLocation? l = kv.Value.m_location;
            if (l == null) continue;
            if (placedOnly && !kv.Value.m_placed) continue;
            string prefab = l.m_prefabName ?? "";
            string asset = LocationSeeder.LocationName(l);
            if (!matches(prefab) && !matches(asset)) continue;
            found.Add(new LocationInstanceInfo(prefab, asset, kv.Key, kv.Value.m_position, kv.Value.m_placed, l));
        }
        return found;
    }

    /// <summary>The zones of the instances <c>FindInstances</c> finds: what a reset of "all crypts" asks the zone regenerator for.</summary>
    public static List<Vector2s> ZonesOfLocations(Func<string, bool> matches, bool placedOnly = true)
    {
        var zones = new List<Vector2s>();
        foreach (LocationInstanceInfo i in FindInstances(matches, placedOnly)) zones.Add(i.Zone);
        return zones;
    }

    /// <summary>Where a dungeon's interior is built when its entrance is at <paramref name="entrance"/>: the middle of the entrance's zone, 5000 m above the entrance.</summary>
    public static Vector3 InteriorCentre(Vector3 entrance)
    {
        Vector3 zone = ZoneSystem.GetZonePos(ZoneSystem.GetZone(entrance));
        return new Vector3(zone.x, entrance.y + 5000f, zone.z);
    }
}
