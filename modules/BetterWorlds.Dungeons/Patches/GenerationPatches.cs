// Ported from VALtima Online Dungeons/DungeonPatches.cs and Locations/LocationRegistry.cs (build 510a91b0, 2026-10-18), by Wubarrk. DUNGEONS-DESIGN.md 6, patches 1 to 7 and 10 (8 and 9 are P4).
// One class per patch, each bound separately (Harmony.PatchAll(type) in its own try/catch, as BetterLocationsModule does) so one bind failure does not take the module down; each body is in a
// try/catch with a log once: a hook runs inside the game's own zone generation and creature spawning, and a mistake here must never break those. No transpilers, so the real-Harmony
// harness can apply every patch.

using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Dungeons.Patches;

internal static class GenerationPatches
{
    /// <summary>The patch classes of this file, in the design's order.</summary>
    internal static readonly Type[] All =
    {
        typeof(SetupLocationsPatch),   // 1
        typeof(LoadPatch),             // 2
        typeof(ClearNonPlacedPatch),   // 3
        typeof(SpawnLocationPatch),    // 4
        typeof(GeneratePatch),         // 5
        typeof(SavePatch),             // 6
        typeof(ProxyNamePatch),        // 7
        typeof(CreatureAgentPatch),    // 10
    };

    /// <summary>Binds every class on its own; returns how many bound. A failure is logged and the others go on.</summary>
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

    internal static void LogOnce(string what, Exception e) => DungeonLog.WarnOnce("patch" + what, $"{what}: {e}");

    private static bool Server => DungeonServer.IsServer(out _);

    // 1. The aliases. A POSTFIX, not a prefix: the game has then gathered every location list, so a donor in a later list is found. ZoneSystem.Start calls this, before anything can load or generate
    //    locations (ZoneSystem.GenerateLocations and Load come later from the game's own loading), and so before the Locations module's location-map pass. Idempotent.
    [HarmonyPatch(typeof(ZoneSystem), "SetupLocations")]
    internal static class SetupLocationsPatch
    {
        [HarmonyPostfix]
        internal static void Postfix(ZoneSystem __instance)
        {
            try
            {
                if (Server) DungeonSites.RegisterAliases(__instance);
            }
            catch (Exception e)
            {
                LogOnce("registering the dungeons' aliases", e);
            }
        }
    }

    // 2. A saved world's location instances are read back by name (ZoneSystem.Load): the re-point runs after, for a zone that was not generated yet. The ZDOs are not loaded at this point
    //    (ZDOMan.Load comes after), so a pin whose zone was generated is only queued: the driver installs it once the world is up. The mid-game form of Load is another method (LoadOld).
    [HarmonyPatch(typeof(ZoneSystem), nameof(ZoneSystem.Load), new[] { typeof(BinaryReader), typeof(global::Version.World) })]
    internal static class LoadPatch
    {
        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        internal static void Postfix(ZoneSystem __instance)
        {
            try
            {
                if (!Server) return;
                DungeonSites.RegisterAliases(__instance);
                DungeonSites.Reconcile(__instance, "after the world's locations were read", checkProtection: false);
            }
            catch (Exception e)
            {
                LogOnce("re-pointing the pins after a load", e);
            }
        }
    }

    // 3. The game calls this only when locations are (re)generated: a new world, genloc, a location-version bump. The Locations module pins its map in a postfix on it (default priority), the
    //    Better Continents 10 plugin in one at Priority.Low; ours is last of all, so the re-point sees their pins. The PREFIX (first of all) registers the aliases again: a prefix always runs
    //    before every postfix of the same method, so the table's aliases are in the name table before the map pass whatever happened at SetupLocations (the table was unreadable then, a
    //    row was added since). That is the ORDER REQUIREMENT of VALtima's review, guaranteed from this side.
    [HarmonyPatch(typeof(ZoneSystem), "ClearNonPlacedLocations")]
    internal static class ClearNonPlacedPatch
    {
        [HarmonyPrefix, HarmonyPriority(Priority.First)]
        internal static void Prefix(ZoneSystem __instance)
        {
            try
            {
                if (!Server) return;
                DungeonSites.RegisterAliases(__instance);
                DungeonSites.OpenPassWindow(__instance);     // F3: quantity 1 for the Locations pin and seed passes only
            }
            catch (Exception e)
            {
                LogOnce("registering the dungeons' aliases before the map pass", e);
            }
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        internal static void Postfix(ZoneSystem __instance)
        {
            try
            {
                if (!Server) return;
                DungeonSites.ClosePassWindow(__instance);    // F3: back to quantity 0 before the game's generator reads any count
                DungeonSites.Reconcile(__instance, "after the location map pass");
            }
            catch (Exception e)
            {
                LogOnce("re-pointing the pins after the map pass", e);
            }
        }
    }

    // 4. Which location is being spawned (any of them: a crypt as much as Despise), for the generator inside it. A table dungeon takes a snapshot of the zone's objects first, so everything its
    //    spawn makes is dressed when it ends (P4). The finalizer runs whether the spawn threw or not, so a failed spawn never leaves its context on the stack for the next one; it pops by
    //    identity (__state), so a prefix that did not run leaves nothing to pop.
    [HarmonyPatch(typeof(ZoneSystem), "SpawnLocation")]
    internal static class SpawnLocationPatch
    {
        [HarmonyPrefix]
        internal static void Prefix(ZoneSystem.ZoneLocation location, int seed, Vector3 pos, Quaternion rot, ZoneSystem.SpawnMode mode, out LocationContext? __state)
        {
            __state = null;
            if (mode == ZoneSystem.SpawnMode.Client) return;
            var ctx = new LocationContext { Location = location, Pos = pos, Rot = rot, Seed = seed, Mode = mode };
            try
            {
                if (Server && ZDOMan.instance != null)
                {
                    ctx.Def = DungeonSites.RowByAlias(location?.m_prefabName);
                    if (ctx.Def != null)
                    {
                        ctx.Before = new HashSet<ZDOID>();
                        foreach (ZDO z in DungeonGhost.ZoneObjects(ZoneSystem.GetZone(pos))) ctx.Before.Add(z.m_uid);
                    }
                }
            }
            catch (Exception e)
            {
                LogOnce("before a dungeon's location spawns", e);
            }
            DungeonContext.Stack.Push(ctx);
            __state = ctx;
        }

        [HarmonyFinalizer]
        internal static void Finalizer(Exception __exception, LocationContext? __state)
        {
            if (__state == null) return;
            DungeonContext.Stack.Pop(__state);
            if (__exception != null || __state.Def == null || !__state.HasGenerator) return;
            try
            {
                DungeonContext.Dress?.Invoke(__state);
            }
            catch (Exception e)
            {
                LogOnce("dressing a dungeon", e);
            }
        }
    }

    // 5. A DungeonGenerator builds (Full mode on a host, Ghost mode on a dedicated server, and a reset): the tag, and the location's context learns which generator it was. The client mode never
    //    comes here (a client builds rooms from s_roomData). The other overload, Generate(SpawnMode), calls this one.
    [HarmonyPatch(typeof(DungeonGenerator), nameof(DungeonGenerator.Generate), new[] { typeof(int), typeof(ZoneSystem.SpawnMode) })]
    internal static class GeneratePatch
    {
        [HarmonyPostfix]
        internal static void Postfix(DungeonGenerator __instance, ZoneSystem.SpawnMode mode)
        {
            if (mode == ZoneSystem.SpawnMode.Client || !Server) return;
            try
            {
                LocationContext? ctx = DungeonContext.Current;
                ZDOID id = DungeonTag.OnGenerated(__instance, ctx, DungeonContext.PendingReset);
                if (id != ZDOID.None && ctx != null) ctx.Generator = id;
            }
            catch (Exception e)
            {
                LogOnce("tagging a dungeon that built", e);
            }
        }
    }

    // 6. The rooms are placed and saved and still stand (DungeonGenerator.Generate destroys them right after, in ghost mode too): a table dungeon's chests are planned now (P4 sets the hook).
    [HarmonyPatch(typeof(DungeonGenerator), "Save")]
    internal static class SavePatch
    {
        [HarmonyPostfix]
        internal static void Postfix(DungeonGenerator __instance)
        {
            try
            {
                if (!Server) return;
                LocationContext? ctx = DungeonContext.Current;
                if (ctx?.Def != null) DungeonContext.PlanChests?.Invoke(__instance, ctx);
            }
            catch (Exception e)
            {
                LogOnce("planning a dungeon's chests", e);
            }
        }
    }

    // 7. The dungeon's LocationProxy carries the donor's name, not the alias, so every client draws it with the game's own location and needs no alias.
    [HarmonyPatch(typeof(LocationProxy), nameof(LocationProxy.SetLocation))]
    internal static class ProxyNamePatch
    {
        [HarmonyPrefix]
        internal static void Prefix(ref string location)
        {
            try
            {
                if (!Server) return;
                string? donor = DungeonSites.DonorOfAlias(location);
                if (donor != null) location = donor;
            }
            catch (Exception e)
            {
                LogOnce("naming a dungeon's proxy", e);
            }
        }
    }

    // 10. A creature of a dungeon walks with the path agent of its fitted size, on every machine that wakes it. Character.Awake is protected virtual and Humanoid.Awake calls base.Awake(), so one
    //     postfix on Character sees every creature.
    [HarmonyPatch(typeof(Character), "Awake")]
    internal static class CreatureAgentPatch
    {
        [HarmonyPostfix]
        internal static void Postfix(Character __instance)
        {
            try
            {
                if (DungeonInert.IsInert) return;
                ZNetView? v = __instance.m_nview;
                ZDO? z = v != null ? v.GetZDO() : null;
                if (z == null || z.GetString(DungeonKeys.OfHash, "").Length == 0) return;
                DungeonAgent.Apply(__instance, z);
            }
            catch (Exception e)
            {
                LogOnce("fitting a dungeon creature", e);
            }
        }
    }
}
