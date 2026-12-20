// Derived from Better Continents 10 (LGPL-2.1): WorldGeneratorPatch.IsDeepnorthPrefix and IsDeepnorthFallbackPrefix.
using HarmonyLib;
using BetterWorlds.Director.Core.Maps;
using BetterWorlds.Oceans.Core;

namespace BetterWorlds.Oceans.Patches
{
    /// <summary>
    /// The cold map (<c>coldmap.png</c>) decides where the Deep North is: <c>WorldGenerator.IsDeepnorth</c> is "cold above 0", in place of the game's own northern ring. A world without a cold map (or with
    /// Coldmap Scale 0) that was created by 0.11.2 or later follows its painted biome map instead, where the map has an opinion (<see cref="PaintedHazards"/>); anywhere else the game's own method runs.
    /// <c>IsDeepnorth</c> feeds the Deep North weather at sea (<c>EnvMan</c>), snow on cultivated ground (<c>TerrainComp</c>), the frozen rivers and BetterOceans' ice and hypothermia; it is asked by worker
    /// threads too, so this reads one immutable state into a local, allocates nothing, touches no Unity object and never throws. Harmony binds the parameters by NAME (<c>x</c>, <c>y</c>, <c>__result</c>).
    /// The "remove the Deep North" polar setting still wins: its postfix (<see cref="PolarHazardPatch"/>) runs after this prefix.
    /// </summary>
    [HarmonyPatch]
    public static class ColdMapPatch
    {
        // (the game's parameter is named y but it is world Z)
        [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.IsDeepnorth))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.VeryHigh)]
        [HarmonyAfter(HeatMapPatch.ExpandWorldDataHarmonyId)]
        public static bool IsDeepnorth_Prefix(float x, float y, ref bool __result, bool __runOriginal)
        {
            try
            {
                if (!__runOriginal && !MapsWorldFlags.Current.HazardsFollowBiomeMap) return false;     // a world made before 0.11.2: an earlier prefix's answer (Expand World Data's) stands, as HeatMapPatch keeps it (review R3-1)
                ColdState s = ColdMap.Current;
                if (s.Active)
                {
                    __result = s.IsDeepnorth(x, y);
                    return false;
                }
                if (PaintedHazards.TryDeepNorth(x, y, out bool cold))
                {
                    __result = cold;
                    return false;
                }
                return true;
            }
            catch
            {
                return true;      // the game's own answer
            }
        }
    }
}
