// Derived from Better Continents 10 (LGPL-2.1): BetterContinentsSettings.ApplySpawnMap and its LoadPrefabs (the spawn map's names resolved against the game's prefabs).
using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Maps;
using UnityEngine;

namespace BetterWorlds.Spawns.Core;

/// <summary>
/// The spawn map of the loaded world (<c>spawnmap.png</c> + <c>spawnmap.txt</c>, <see cref="SpawnMapData"/>): read on a worker when the world loads, on every machine (it is synced: the client that owns a zone
/// spawns its creatures, so every machine must decide the same), and only for worlds whose rules allow Better Continents' maps (<see cref="MapsWorldFlags.BcMaps"/>). <see cref="SpawnEcologyEngine.ListFor"/>
/// applies it to its copies of the spawn lists. The legend's names and patterns are matched against the game's prefabs on the main thread, once per <c>ZNetScene</c>.
/// </summary>
internal static class SpawnMap
{
    private static readonly BcMapSlot<SpawnMapData> Slot = new BcMapSlot<SpawnMapData>();
    private static object? resolvedScene;
    private static SpawnMapData? resolvedData;

    /// <summary>One line for the log and the tab (it does not wait for the read); empty without a spawn map.</summary>
    internal static string Summary => Slot.PeekText();

    /// <summary>Reads the world's spawn map (none when the file is not there). <paramref name="allowed"/>: the world's <see cref="MapsWorldFlags.BcMaps"/>. Main thread.</summary>
    internal static void Start(bool allowed, string reason)
    {
        resolvedScene = null;
        resolvedData = null;
        SpawnEcologyEngine.ClearCaches();
        byte[]? bytes = WorldConfigStore.ReadBytes(MapFiles.Spawnmap);
        if (bytes == null)
        {
            Slot.Clear();
            return;
        }
        string? legend = WorldConfigStore.ReadText(MapFiles.SpawnmapLegend);
        MapSquare square = MapSquare.Resolve(MapsCoreModule.CurrentCfg);
        if (!allowed)
        {
            BcMapResult<SpawnMapData> off = SpawnMapData.Build(square, bytes, legend, allowed: false);
            Slot.Set(off);
            SpawnEcologyEngine.Log?.LogInfo("[BetterSpawns] " + off.Text + ".");
            return;
        }
        Slot.Start(() => SpawnMapData.Build(square, bytes, legend, allowed: true), r =>
        {
            if (r.Problem != null) SpawnEcologyEngine.Log?.LogWarning("[BetterSpawns] " + r.Problem);
            SpawnEcologyEngine.Log?.LogInfo($"[BetterSpawns] {r.Text} ({reason}).");
        });
    }

    internal static void Clear()
    {
        Slot.Clear();
        resolvedScene = null;
        resolvedData = null;
    }

    /// <summary>The spawn map in force, its names resolved (main thread; the first call after a world loads may wait for the read). Null: none.</summary>
    internal static SpawnMapData? Current
    {
        get
        {
            SpawnMapData? data = Slot.Data;
            if (data == null) return null;
            ZNetScene? scene = ZNetScene.instance;
            if (scene != null && (!ReferenceEquals(resolvedScene, scene) || !ReferenceEquals(resolvedData, data)))
            {
                resolvedScene = scene;
                resolvedData = data;
                try
                {
                    var names = new List<string>(scene.m_namedPrefabs.Count);
                    foreach (GameObject prefab in scene.m_namedPrefabs.Values)
                        if (prefab) names.Add(prefab.name);
                    data.Map.Legend.Resolve(name => scene.GetPrefab(name) != null, names);
                    SpawnEcologyEngine.ClearCaches();
                }
                catch (Exception ex)
                {
                    SpawnEcologyEngine.Log?.LogWarning($"[BetterSpawns] The spawn map's names could not be matched to the game's prefabs ({ex.Message}); they are taken as written.");
                }
            }
            return data;
        }
    }
}
