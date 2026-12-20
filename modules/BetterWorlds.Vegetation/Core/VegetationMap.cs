// Derived from Better Continents 10 (LGPL-2.1): BetterContinentsSettings.ApplyVegetationMap / CheckVegetationMap and its LoadPrefabs.
using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Maps;
using UnityEngine;

namespace BetterWorlds.Vegetation.Core;

/// <summary>
/// The vegetation map of the loaded world (<c>vegetationmap.png</c> + <c>vegetationmap.txt</c>, <see cref="VegetationMapData"/>): read on a worker when the world loads, by the host only (the file is
/// server-only: only the host places vegetation), and only for worlds whose rules allow Better Continents' maps (<see cref="MapsWorldFlags.BcMaps"/>). Its <c>-Plant</c> and <c>none</c> act through the
/// Director's vegetation entry seam (<see cref="VegetationMapSource"/>, registered while a map is in force); its <c>+Plant</c> through <see cref="Patches.ZoneVegetationPatch"/>. The legend's names and
/// patterns are matched against the game's prefabs on the main thread, once per <c>ZNetScene</c>.
/// </summary>
internal static class VegetationMap
{
    private static readonly BcMapSlot<VegetationMapData> Slot = new BcMapSlot<VegetationMapData>();
    private static readonly VegetationMapSource Source = new VegetationMapSource(() => Current);
    private static object? resolvedScene;
    private static VegetationMapData? resolvedData;
    // The entries' prefab names, read once (Unity's name getter allocates); the entry list lives as long as the ZoneSystem.
    private static readonly Dictionary<ZoneSystem.ZoneVegetation, string?> Names = new Dictionary<ZoneSystem.ZoneVegetation, string?>();
    private static object? namesFor;

    /// <summary>One line for the log and the tab (it does not wait for the read); empty without a vegetation map.</summary>
    internal static string Summary => Slot.PeekText();

    /// <summary>Reads the world's vegetation map (none when the file is not there). <paramref name="allowed"/>: the world's <see cref="MapsWorldFlags.BcMaps"/>. Main thread.</summary>
    internal static void Start(bool allowed, string reason)
    {
        resolvedScene = null;
        resolvedData = null;
        byte[]? bytes = WorldConfigStore.ReadBytes(MapFiles.Vegetationmap);
        if (bytes == null)
        {
            Clear();
            return;
        }
        string? legend = WorldConfigStore.ReadText(MapFiles.VegetationmapLegend);
        MapSquare square = MapSquare.Resolve(MapsCoreModule.CurrentCfg);
        if (!allowed)
        {
            BcMapResult<VegetationMapData> off = VegetationMapData.Build(square, bytes, legend, allowed: false);
            Slot.Set(off);
            VegetationEntries.Unregister(Source);
            VegetationState.Log?.LogInfo("[BetterVegetation] " + off.Text + ".");
            return;
        }
        Slot.Start(() => VegetationMapData.Build(square, bytes, legend, allowed: true), r =>
        {
            if (r.Problem != null) VegetationState.Log?.LogWarning("[BetterVegetation] " + r.Problem);
            VegetationState.Log?.LogInfo($"[BetterVegetation] {r.Text} ({reason}).");
        });
        VegetationEntries.Register(Source);
    }

    internal static void Clear()
    {
        Slot.Clear();
        VegetationEntries.Unregister(Source);
        resolvedScene = null;
        resolvedData = null;
        Names.Clear();
        namesFor = null;
    }

    /// <summary>The vegetation map in force, its names resolved (main thread; the first call after a world loads may wait for the read). Null: none.</summary>
    internal static VegetationMapData? Current
    {
        get
        {
            VegetationMapData? data = Slot.Data;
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
                }
                catch (Exception ex)
                {
                    VegetationState.Log?.LogWarning($"[BetterVegetation] The vegetation map's names could not be matched to the game's prefabs ({ex.Message}); they are taken as written.");
                }
            }
            return data;
        }
    }

    /// <summary>An entry's prefab name (cached; null for an entry without a prefab). Main thread.</summary>
    internal static string? NameOf(ZoneSystem.ZoneVegetation veg)
    {
        if (!ReferenceEquals(namesFor, ZoneSystem.instance))
        {
            Names.Clear();
            namesFor = ZoneSystem.instance;
        }
        if (Names.TryGetValue(veg, out string? name)) return name;
        name = veg.m_prefab ? veg.m_prefab.name : null;
        Names[veg] = name;
        return name;
    }
}
