// Derived from Better Continents 10 (LGPL-2.1): BetterContinentsSettings (the location exclusion mask) and ZoneSystemPatch (the twin guard), as BetterWorlds world rules.
using System;
using System.Collections.Generic;
using BetterWorlds.API;
using BetterWorlds.Director.Core.Maps;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// The Director's module for the Better Continents 10 features that belong to no other module (CONTRACT-BC formats 6b and 8): the location exclusion mask (<see cref="LocationExclusion"/>) and the
/// vegetation twin guard (<see cref="VegetationTwins"/>, with <c>bw_twins</c>). It runs after the map core (which publishes the world's rules and map square) and before the other modules. Both are host
/// matters (locations and vegetation are generated where the world is) and both follow the world's rules: the mask only with <c>BcMaps</c>, the guard only with <c>TwinGuard</c>, so a world made before
/// 0.11.2 is generated exactly as before. A plain <see cref="IBetterWorldsModule"/>, found by the module registry's discovery like <c>MapsCoreModule</c>.
/// </summary>
public sealed class BcMapsGroundModule : IBetterWorldsModule, ILiveSyncable
{
    public const string ModuleId = "BetterMapsGround";

    public string Id => ModuleId;
    public string Name => "Better Continents maps (exclusion mask, twin guard)";
    public string Version => BetterWorldsDirector.Version;
    public bool IsEnabled { get; set; } = true;
    /// <summary>After the map core (5), which publishes the world's rules and its map config.</summary>
    public int Priority => 6;

    public string[] WatchedExtensions => new[] { ".png" };

    private static bool shapes;
    private static bool lockedWarned;

    public void OnDirectorAwake()
    {
        try
        {
            VegetationTwinCommands.Register();
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BcMaps] bw_twins could not be registered: {ex.Message}");
        }
    }

    public void OnWorldConfigLoaded(World world)
    {
        try
        {
            LocationExclusion.Clear();
            VegetationEntries.TwinGuard = false;
            lockedWarned = false;
            bool menu = world == null || world.m_menu;
            bool legacy = !menu && LegacyContinents.Classify(world!).Kind != LegacyKind.None;
            shapes = !menu && !legacy;
            if (!shapes || WorldConfigStore.IsRemoteClient) return;          // a client generates neither locations nor vegetation
            MapsWorldFlags flags = MapsWorldFlags.Current;
            VegetationEntries.TwinGuard = flags.TwinGuard;
            BetterWorldsDirector.Log?.LogInfo($"[BcMaps] World '{world!.m_name}': vegetation twin guard {(flags.TwinGuard ? "on" : "off (a world made before BetterWorlds 0.11.2)")}"
                                              + (flags.TwinGuard && !VegetationEntries.TrackerInstalled ? $", but {VegetationEntries.TrackerState}" : "") + ".");
            StartMask(flags.BcMaps, "world config");
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[BcMaps] The Better Continents maps of this world could not be set up: {ex}");
        }
    }

    /// <summary>Reads the world's mask (no_spawns_mask.png, else nospawns.png) on a worker and puts it in force; nothing when there is none.</summary>
    private static void StartMask(bool allowed, string reason)
    {
        string? name = LocationExclusion.PickFile(n => WorldConfigStore.ReadBytes(n), out byte[]? bytes);
        if (name == null || bytes == null)
        {
            LocationExclusion.Clear();
            return;
        }
        MapSquare square = MapSquare.Resolve(MapsCoreModule.CurrentCfg);
        if (!allowed)
        {
            LocationExclusion.Build(square, name, bytes, allowed: false, out string text, out _);
            LocationExclusion.Publish(null, text);
            BetterWorldsDirector.Log?.LogInfo("[BcMaps] " + text + ".");
            return;
        }
        LocationExclusion.PublishRead(() =>
        {
            var r = new BcMapResult<LocationExclusionMask>();
            r.Data = LocationExclusion.Build(square, name, bytes, allowed: true, out r.Text, out r.Problem);
            return r;
        }, r =>
        {
            if (r.Problem != null) BetterWorldsDirector.Log?.LogWarning("[BcMaps] " + r.Problem);
            BetterWorldsDirector.Log?.LogInfo($"[BcMaps] {r.Text} ({reason}).");
        });
    }

    public void OnWorldInit(WorldGenerator worldGen) { }
    public void OnWorldLoaded() { }

    public void OnWorldUnload()
    {
        try
        {
            LocationExclusion.Clear();
            VegetationEntries.TwinGuard = false;
            shapes = false;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BcMaps] The Better Continents maps could not be put away: {ex.Message}");
        }
    }

    public void OnHeightmapRebuilt(Heightmap heightmap) { }
    public void OnZoneGenerated(ZoneSystem zoneSystem, Vector3 referencePosition) { }
    void IBetterWorldsModule.OnGUI() { }

    /// <summary>Design mode (or the live-edit unlock): a new mask applies to the locations generated from now on (bw_pins apply, genloc); the ones already placed stay.</summary>
    public void OnExternalFileChanged(string relativePath, string fullPath)
    {
        try
        {
            string name = System.IO.Path.GetFileName(relativePath);
            if (!string.Equals(name, MapFiles.LocationExclusionMask, StringComparison.OrdinalIgnoreCase) && !string.Equals(name, MapFiles.LocationExclusionMaskShort, StringComparison.OrdinalIgnoreCase)) return;
            if (!shapes || WorldConfigStore.IsRemoteClient) return;
            if (WorldConfigStore.WorldgenLocked)
            {
                if (!lockedWarned)
                {
                    lockedWarned = true;
                    BetterWorldsDirector.Log?.LogInfo($"[BcMaps] {name} changed on disk, but this world's worldgen inputs are frozen (design mode or the live-edit unlock allows it); the mask keeps what it had.");
                }
                return;
            }
            StartMask(MapsWorldFlags.Current.BcMaps, "reloaded");
            BetterWorldsDirector.Log?.LogInfo($"[BcMaps] {name} changed: locations placed from now on follow it; the ones already placed stay.");
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BcMaps] {relativePath} could not be reloaded: {ex.Message}");
        }
    }
}

/// <summary>
/// The vegetation map's <c>-Plant</c> and <c>none</c> as an entry source (<see cref="IVegetationEntrySource"/>): BetterVegetation registers it with the map it read. The map comes through a function so the
/// first zone waits for the picture's read (main thread). Cheap: one nearest-pixel read and two set lookups per candidate point.
/// </summary>
public sealed class VegetationMapSource : IVegetationEntrySource
{
    private readonly Func<VegetationMapData?> map;

    public VegetationMapSource(Func<VegetationMapData?> map) { this.map = map ?? (() => null); }

    public string Name => "vegetation map";

    public bool MayCoverZone(int zx, int zz) => map() != null;

    public bool Covers(float wx, float wz, string prefabName)
    {
        VegetationMapData? m = map();
        return m != null && m.DisablesAt(wx, wz, prefabName);
    }
}
