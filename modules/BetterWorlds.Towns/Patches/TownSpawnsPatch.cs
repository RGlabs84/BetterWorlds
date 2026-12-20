using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using BetterWorlds.Towns.Core;

namespace BetterWorlds.Towns.Patches;

/// <summary>
/// Hostile monsters do not spawn inside a liberated town. Spawning runs on the client that owns the chunk, so every client must have the same
/// towns.json (the host's copy is synced to clients automatically).
/// </summary>
[HarmonyPatch(typeof(SpawnSystem), "IsSpawnPointGood")]
public static class TownSpawnsPatch
{
    private static readonly Dictionary<int, bool> HostileCache = new();

    [HarmonyPostfix]
    public static void IsSpawnPointGood_Postfix(SpawnSystem.SpawnData spawn, ref Vector3 spawnPoint, ref bool __result)
    {
        if (!__result || spawn == null || TownPopulationEngine.ActiveTowns.Count == 0) return;
        try
        {
            if (TownPopulationEngine.IsInsideAnyTown(spawnPoint, out var town) && town != null && town.IsLiberated && IsHostile(spawn.m_prefab))
                __result = false;
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogWarning($"[BetterTowns] Town spawn check failed, allowing the spawn: {ex.Message}");
        }
    }

    /// <summary>Hostile = not a passive animal, tamed ally or player-side creature (decided by the prefab's faction).</summary>
    private static bool IsHostile(GameObject? prefab)
    {
        if (prefab == null) return false;
        int id = prefab.GetInstanceID();
        if (HostileCache.TryGetValue(id, out bool cached)) return cached;
        Character? ch = prefab.GetComponent<Character>();
        bool hostile = ch != null && (ch.m_boss || ch.m_faction is not (Character.Faction.Players or Character.Faction.AnimalsVeg or Character.Faction.PlayerSpawned or Character.Faction.TrainingDummy));
        HostileCache[id] = hostile;
        return hostile;
    }

    internal static void ClearCache() => HostileCache.Clear();
}
