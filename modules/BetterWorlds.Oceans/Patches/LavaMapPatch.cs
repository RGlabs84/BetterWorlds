// Derived from Better Continents 10 (LGPL-2.1): WorldGeneratorPatch.GetAshlandsHeight with its lava map (BetterContinentsSettings.ApplyPaintMap).
using HarmonyLib;
using UnityEngine;
using BetterWorlds.Director.Core.Maps;
using BetterWorlds.Oceans.Core;

namespace BetterWorlds.Oceans.Patches
{
    /// <summary>
    /// The lava map (<c>lavamap.png</c>) decides where the Ashlands ground is lava: the alpha of the ground mask <c>WorldGenerator.GetAshlandsHeight</c> gives (the game's lava pattern: what is drawn as lava,
    /// burns where <c>IsAshlands</c> is true and keeps vegetation off) becomes the map's value, as Better Continents 10 does; the height is the game's. Every Ashlands height goes through this method (the game's
    /// <c>GetBiomeHeight</c> for AshLands, Expand World Data for a biome with Ashlands ground), so one postfix covers them. Asked by worker threads: one volatile read, no allocation, never throws. A world
    /// without a lava map (or made before 0.11.2) gets the game's own lava, and so does every transparent pixel of a lava map that has alpha (no opinion).
    /// </summary>
    [HarmonyPatch]
    public static class LavaMapPatch
    {
        // (the game's parameter is named wy but it is world Z)
        [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetAshlandsHeight))]
        [HarmonyPostfix]
        public static void GetAshlandsHeight_Postfix(WorldGenerator __instance, float wx, float wy, ref Color mask)
        {
            try
            {
                LavaMapData? map = LavaMap.Current;
                if (map == null) return;
                World? world = __instance.m_world;
                if (world == null || world.m_menu) return;
                if (map.TryLavaAt(wx, wy, out float lava)) mask.a = lava;            // (a transparent pixel of a map with alpha: the game's own lava stays)
            }
            catch
            {
                // keep the game's lava; never throw on a worker thread
            }
        }
    }
}
