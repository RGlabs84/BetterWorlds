using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

// Two small game patches that zone regeneration depends on. Like every patch class of this assembly they are applied by the Director's per-class loop
// (BetterWorldsDirector.Awake), one class at a time, so a game update that changes one target costs only that patch and the log names it.

/// <summary>
/// <c>Plant.Grow</c>: the planter's mark moves on to what the sapling grows into.
///
/// A sapling is a piece and carries its planter (Piece.SetCreator). When it grows, Plant.Grow makes the grown crop or tree from the prefab and the planter
/// is lost, so a farm or a planted forest looked like wild scenery: zone regeneration (and the vegetation clear brush) would destroy it. The prefix remembers the
/// sapling's creator, the postfix stamps it on the grown object's ZDO under the same key (<c>creator</c>). Everything that protects "what a player placed" (zone
/// regeneration, the clear brush) reads that key, so no list of prefab names is needed for trees, which are wild prefabs too.
///
/// Only a mark the sapling already had is copied (a sapling put down by console or script has none), and only onto an object that has none. Grown things planted
/// BEFORE this patch existed have no mark and cannot be told from wild ones: a tree farm planted earlier is lost in a regenerated zone (crops with a name of their
/// own, and wild-or-planted crops on cultivated ground, are still recognised: see PrefabRules).
/// </summary>
[HarmonyPatch(typeof(Plant), nameof(Plant.Grow))]
internal static class PlantGrowCreatorPatch
{
    private static void Prefix(Plant __instance, ZNetView ___m_nview, out long __state)
    {
        __state = 0L;
        try
        {
            ZDO? zdo = ___m_nview != null && ___m_nview.IsValid() ? ___m_nview.GetZDO() : null;
            if (zdo != null) __state = zdo.GetLong(ZDOVars.s_creator, 0L);
        }
        catch (Exception)
        {
            // (no mark is better than a broken Grow)
        }
    }

    private static void Postfix(GameObject __result, long __state)
    {
        if (__state == 0L || __result == null) return;
        try
        {
            ZNetView? grown = __result.GetComponent<ZNetView>();
            ZDO? zdo = grown != null && grown.IsValid() ? grown.GetZDO() : null;
            if (zdo != null && zdo.GetLong(ZDOVars.s_creator, 0L) == 0L) zdo.Set(ZDOVars.s_creator, __state);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[PlantGrowCreatorPatch] Could not mark a grown plant with its planter: {ex.Message}");
        }
    }
}

/// <summary>
/// <c>TerrainComp.Update</c>, first: a terrain compiler whose zone was regenerated is bound to the new heightmap again.
///
/// TerrainComp finds its Heightmap once, in Awake (<c>m_hmap</c>), and nothing ever binds it again. Zone regeneration throws a zone's loaded copy away and the game builds a new
/// one; a compiler that holds edits (a hoed field, a road, a lake bed) stays, so it kept pointing at the destroyed Heightmap: the ground looked right (the new Heightmap finds
/// the compiler by position) but the next terraform in that zone threw (Heightmap.WorldToVertex reads the destroyed transform) and edits arriving from another client poked the
/// dead object, never the live mesh. This runs on the owner and on every client, every frame, for every compiler: the normal path is one bool and one Unity liveness check.
/// When the Heightmap is gone it waits for the new one (looked for every few frames), then does what Awake did after finding it: reads the heightmap's size and paint mask
/// (<c>Initialize</c>) and loads the saved data again (the revision is reset so the same Update's <c>CheckLoad</c> reads it and pokes the new Heightmap).
/// </summary>
[HarmonyPatch(typeof(TerrainComp), "Update")]
internal static class TerrainCompRebindPatch
{
    private static MethodInfo? initialize;
    private static bool initializeLooked;
    private static bool warned;

    private static void Prefix(TerrainComp __instance, ref Heightmap ___m_hmap, ref uint ___m_lastDataRevision)
    {
        if (___m_hmap != null || !__instance.m_initialized) return;        // the normal path (a compiler that never found its heightmap is vanilla's own case, left alone)
        try
        {
            // (looked for every eighth frame, spread over the compilers: until the new zone exists there is nothing to find)
            if (((Time.frameCount + __instance.GetInstanceID()) & 7) != 0) return;
            Heightmap? found = Heightmap.FindHeightmap(__instance.transform.position);
            if (found == null) return;
            if (!initializeLooked)
            {
                initializeLooked = true;
                initialize = AccessTools.Method(typeof(TerrainComp), "Initialize");
            }
            if (initialize == null)
            {
                if (!warned) { warned = true; BetterWorldsDirector.Log?.LogWarning("[TerrainCompRebindPatch] TerrainComp.Initialize was not found: compilers of regenerated zones stay unbound."); }
                return;
            }
            ___m_hmap = found;
            try
            {
                initialize.Invoke(__instance, null);
            }
            catch (Exception)
            {
                ___m_hmap = null!;          // not bound after all: tried again a few frames later
                throw;
            }
            ___m_lastDataRevision = uint.MaxValue;
            HearthBelowBridge.GroundIsBack(__instance.transform.position);
        }
        catch (Exception ex)
        {
            if (!warned) { warned = true; BetterWorldsDirector.Log?.LogWarning($"[TerrainCompRebindPatch] Could not bind a terrain compiler to its new heightmap: {ex.Message}"); }
        }
    }
}
