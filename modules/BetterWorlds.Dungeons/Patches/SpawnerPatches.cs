// Ported from VALtima Online Dungeons/DungeonPatches.cs (UpdateSpawnerPatch, SpawnPatch; build 510a91b0, 2026-10-18), by Wubarrk. DUNGEONS-DESIGN.md 6, patches 8 and 9.
// The machine that owns a spawner (the player nearest it; any machine) draws its creature from the spawner's own ZDO entries (bw_dg_sp), so it needs no table. Bound separately, like
// GenerationPatches: one bind failure does not take the module down; each body is in a try/catch with a log once, because a hook runs inside the game's own creature spawning.
// Note: CreatureSpawner.m_creaturePrefab is a field on the spawner's component: the prefix sets it for each spawn (the spawner draws again every time), nothing restores it.

using System;
using HarmonyLib;
using BetterWorlds.Dungeons.Rules;
using UnityEngine;

namespace BetterWorlds.Dungeons.Patches;

internal static class SpawnerPatches
{
    /// <summary>The patch classes of this file: 8 and 9 of the design.</summary>
    internal static readonly Type[] All =
    {
        typeof(UpdateSpawnerPatch),   // 8
        typeof(SpawnPatch),           // 9
    };

    /// <summary>Binds every class on its own; returns how many bound. A failure is logged and the other goes on.</summary>
    internal static int Apply(Harmony harmony)
    {
        int ok = 0;
        foreach (Type t in All)
        {
            try
            {
                harmony.PatchAll(t);
                ok++;
            }
            catch (Exception e)
            {
                DungeonLog.Error($"Harmony patch {t.Name} failed to bind (that part of BetterDungeons is off): {e}");
            }
        }
        return ok;
    }

    private static bool Active => !DungeonInert.IsInert && DungeonCfg.IsEnabled;

    private static readonly System.Random Rng = new System.Random();

    private static string Clip(string s) => s.Length <= 120 ? s : s.Substring(0, 120) + "...";

    // 8. The delay: a spawner of a table dungeon waits the delay drawn for it (the table's 5 to 10 minutes) times the multiplier it carries (bw_dg_mult, written at dress time: a client reads no setting),
    //    counted from the last time its creature was seen alive (CreatureSpawner.CanRespawnNow). Read from the spawner's ZDO before each look the spawner takes (every few seconds); a spawner with
    //    no delay drawn is not ours and keeps the game's value.
    [HarmonyPatch(typeof(CreatureSpawner), "UpdateSpawner", new Type[0])]
    internal static class UpdateSpawnerPatch
    {
        [HarmonyPrefix]
        internal static void Prefix(CreatureSpawner __instance)
        {
            try
            {
                if (!Active) return;
                ZDO? z = __instance.m_nview != null ? __instance.m_nview.GetZDO() : null;
                if (z == null) return;
                float minutes = DressRules.RespawnMinutes(z.GetFloat(DungeonKeys.NextMinutesHash, 0f), z.GetFloat(DungeonKeys.MultHash, 1f));
                if (minutes > 0f) __instance.m_respawnTimeMinuts = minutes;
            }
            catch (Exception e)
            {
                GenerationPatches.LogOnce("timing a dungeon spawner", e);
            }
        }
    }

    // 9. Before a spawner of a table dungeon makes its creature, the creature is drawn from its entries and resolved by the dresser, and the spawner makes that prefab; after, the creature gets the
    //    engine's keys and the dresser's WriteKeys (the one function every creature goes through), is dressed live (DressNow) and given its path agent, and the spawner draws its next delay.
    [HarmonyPatch(typeof(CreatureSpawner), "Spawn", new Type[0])]
    internal static class SpawnPatch
    {
        internal sealed class State
        {
            internal DungeonDress.Host Host = null!;
            internal SpawnPick Pick;
        }

        [HarmonyPrefix]
        internal static void Prefix(CreatureSpawner __instance, out State? __state)
        {
            __state = null;
            try
            {
                ZDO? z = __instance.m_nview != null ? __instance.m_nview.GetZDO() : null;
                if (z == null) return;
                string entries = z.GetString(DungeonKeys.EntriesHash, "");
                if (entries.Length == 0) return;
                string dungeon = z.GetString(DungeonKeys.OfHash, "");
                // A keyed spawner that falls back makes its donor's own creature (the prefab the spawner came with): logged once per cause, so a server's log says why a dungeon
                // spawns the game's creatures instead of its table's.
                if (!Active)
                {
                    string why = DungeonInert.IsInert ? "inert (" + DungeonInert.Reason + ")" : "switched off in its config";
                    DungeonLog.WarnOnce("spawnoff", $"{dungeon}: a dressed spawner made its donor's own creature, because BetterDungeons is {why} on this machine (the spawner's owner, the player nearest it). Further ones are not logged.");
                    return;
                }
                var host = new DungeonDress.Host(dungeon, DungeonDress.DresserOf(DungeonDress.RowByName(dungeon)));
                PickStatus status = DressRules.PickSpawn(entries, UnityEngine.Random.value, host.Resolve, host.HonorsFit, out SpawnPick pick);
                if (status != PickStatus.Ok)
                {
                    string why = status == PickStatus.NoEntries ? "its entries hold no creature" : "the entry it drew resolves to no creature the dresser knows";
                    DungeonLog.WarnOnce("spawnpick" + status + dungeon, $"{dungeon}: a dressed spawner made its donor's own creature, because {why} (entries \"{Clip(entries)}\"). Further ones for this dungeon are not logged.");
                    return;
                }
                GameObject? prefab = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(pick.Class.Prefab) : null;
                if (prefab == null)
                {
                    DungeonLog.WarnOnce("spawnprefab" + pick.Class.Prefab, $"{dungeon}: a dressed spawner made its donor's own creature, because {pick.Key} resolves to the prefab \"{pick.Class.Prefab}\", which this game does not have. Further ones for this prefab are not logged.");
                    return;
                }
                __instance.m_creaturePrefab = prefab;
                __state = new State { Host = host, Pick = pick };
            }
            catch (Exception e)
            {
                GenerationPatches.LogOnce("drawing a dungeon creature", e);
            }
        }

        [HarmonyPostfix]
        internal static void Postfix(CreatureSpawner __instance, ZNetView __result, State? __state)
        {
            if (__state == null || __result == null) return;
            try
            {
                ZDO? cz = __result.GetZDO();
                if (cz == null) return;
                DungeonDress.Host host = __state.Host;
                SpawnPick pick = __state.Pick;
                // the creature woke inside Instantiate, before its keys: the engine's keys, WriteKeys, then ONE DressNow (stars, the dresser's live look, the path agent)
                host.Live = __result;
                DressRules.DressSpawned(host, cz, __result.GetComponent<Character>() != null, host.Dungeon, pick);
                ZDO? sz = __instance.m_nview != null ? __instance.m_nview.GetZDO() : null;
                if (sz != null)
                {
                    float lo = sz.GetFloat(DungeonKeys.MinMinutesHash, 5f), hi = sz.GetFloat(DungeonKeys.MaxMinutesHash, 10f);
                    float next = DungeonRules.RollMinutes(lo, hi, Rng);
                    sz.Set(DungeonKeys.NextMinutesHash, next);
                    if (DungeonCfg.Verbose)
                        DungeonLog.Info($"{host.Dungeon}: a spawner made a {pick.Key} ({pick.Class.Prefab}); its next in {next:0.0} min x {DressRules.MultiplierOf(sz.GetFloat(DungeonKeys.MultHash, 1f)):0.##}");
                }
            }
            catch (Exception e)
            {
                GenerationPatches.LogOnce("dressing a dungeon creature", e);
            }
        }
    }
}
