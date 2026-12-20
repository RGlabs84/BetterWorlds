using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using BetterWorlds.Director.Core;
using BetterWorlds.Spawns.Core;

namespace BetterWorlds.Spawns.Patches;

// Each patch is its own class so the module can apply them one by one: a patch that fails to bind must not take the others down.

/// <summary>
/// Hands the vanilla spawn loop cached COPIES of a chunk's spawn list (scaled rate, bonus stars). The shared SpawnData entries are never touched.
/// Also the master 'NPCs off' switch for world spawning.
/// </summary>
[HarmonyPatch(typeof(SpawnSystem), "UpdateSpawnList")]
public static class UpdateSpawnListPatch
{
    [HarmonyPrefix]
    public static bool Prefix(SpawnSystem __instance, ref List<SpawnSystem.SpawnData> spawners, bool eventSpawners)
    {
        // Global master toggle: silence all creature spawns when NPCs are disabled (local to this client, see the Studio note)
        if (!BetterWorldsDirector.GlobalEnableNPCs) return false;
        if (eventSpawners || spawners == null) return true;
        try
        {
            spawners = SpawnEcologyEngine.ListFor(spawners, __instance.transform.position);
        }
        catch (Exception ex)
        {
            SpawnEcologyEngine.Log?.LogWarning($"[BetterSpawns] Spawn-list copy failed, using vanilla list: {ex.Message}");
        }
        return true;
    }
}

/// <summary>Before the check: high ground and 'peaks' zones get a copy of the spawn entry with lifted altitude and slope limits.</summary>
[HarmonyPatch(typeof(SpawnSystem), "IsSpawnPointGood")]
public static class SpawnPointRelaxPatch
{
    [HarmonyPrefix]
    public static void Prefix(ref SpawnSystem.SpawnData spawn, Vector3 spawnPoint)
    {
        if (spawn == null) return;
        try
        {
            spawn = SpawnEcologyEngine.RelaxFor(spawn, spawnPoint);
        }
        catch (Exception ex)
        {
            SpawnEcologyEngine.Log?.LogWarning($"[BetterSpawns] Peak relaxation failed, using the vanilla limits: {ex.Message}");
        }
    }
}

/// <summary>After the check: NPC switch and sanctuary (hostile creatures are refused inside sanctuary circles).</summary>
[HarmonyPatch(typeof(SpawnSystem), "IsSpawnPointGood")]
public static class SpawnPointGuardPatch
{
    [HarmonyPostfix]
    public static void Postfix(SpawnSystem.SpawnData spawn, ref Vector3 spawnPoint, ref bool __result)
    {
        if (!BetterWorldsDirector.GlobalEnableNPCs)
        {
            __result = false;
            return;
        }
        if (!__result || spawn == null) return;
        try
        {
            if (!SpawnEcologyEngine.EvaluateCandidate(spawn, spawnPoint)) __result = false;
        }
        catch (Exception ex)
        {
            SpawnEcologyEngine.Log?.LogWarning($"[BetterSpawns] Sanctuary check failed, allowing the spawn: {ex.Message}");
        }
    }
}

/// <summary>Spawn nests (greydwarf nests, draugr piles ...): off with the NPC switch, and silent inside sanctuaries.</summary>
[HarmonyPatch(typeof(SpawnArea), "SpawnOne")]
public static class SpawnAreaPatch
{
    [HarmonyPrefix]
    public static bool Prefix(SpawnArea __instance)
    {
        if (!BetterWorldsDirector.GlobalEnableNPCs) return false;
        try
        {
            if (SpawnEcologyEngine.EnableEcology && SpawnEcologyEngine.IsInSanctuary(__instance.transform.position))
            {
                foreach (var p in __instance.m_prefabs)
                    if (p != null && SpawnEcologyEngine.IsHostilePrefab(p.m_prefab)) return false;
            }
        }
        catch (Exception ex)
        {
            SpawnEcologyEngine.Log?.LogWarning($"[BetterSpawns] Nest sanctuary check failed, allowing the spawn: {ex.Message}");
        }
        return true;
    }
}

/// <summary>Fixed creature spawners (camps, crypts, dungeons): off with the NPC switch, and silent inside sanctuaries.</summary>
[HarmonyPatch(typeof(CreatureSpawner), "Spawn")]
public static class CreatureSpawnerPatch
{
    [HarmonyPrefix]
    public static bool Prefix(CreatureSpawner __instance)
    {
        if (!BetterWorldsDirector.GlobalEnableNPCs) return false;
        try
        {
            if (SpawnEcologyEngine.EnableEcology && SpawnEcologyEngine.IsInSanctuary(__instance.transform.position)
                && SpawnEcologyEngine.IsHostilePrefab(__instance.m_creaturePrefab))
                return false;
        }
        catch (Exception ex)
        {
            SpawnEcologyEngine.Log?.LogWarning($"[BetterSpawns] Spawner sanctuary check failed, allowing the spawn: {ex.Message}");
        }
        return true;
    }
}
