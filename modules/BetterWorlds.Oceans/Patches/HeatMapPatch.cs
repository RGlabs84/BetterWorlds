// Derived from Better Continents 10 (LGPL-2.1): WorldGeneratorPatch.IsAshlandsPrefix, IsAshlandsFallbackPrefix and GetAshlandsOceanGradientPrefix.
using HarmonyLib;
using BetterWorlds.Director.Core.Maps;
using BetterWorlds.Oceans.Core;

namespace BetterWorlds.Oceans.Patches
{
    /// <summary>
    /// The heat map (<c>heatmap.png</c>) decides where the Ashlands are: <c>WorldGenerator.IsAshlands</c> is "heat above 0" and <c>GetAshlandsOceanGradient</c> is the heat less a hair, in place of the game's
    /// own ring. Both are asked by worker threads (the biome grid, the heightmap builder) as well as the main thread, so each reads one immutable <see cref="HeatState"/> into a local, allocates nothing, touches
    /// no Unity object and never throws (CONTRACT section 7). A world without a heat map (or with Heatmap Scale 0) that was created by 0.11.2 or later takes <c>IsAshlands</c> from its painted biome map where
    /// the map has an opinion (<see cref="PaintedHazards"/>: painted AshLands, or a biome Expand World Data gives lava; read from the map itself, never through <c>GetBiome</c>, which calls <c>IsAshlands</c>);
    /// anywhere else the game's own method runs. Harmony binds the parameters by NAME: <c>x</c>, <c>y</c> and <c>__result</c> are fixed. The "remove the Ashlands" polar setting still wins: its postfixes
    /// (<see cref="PolarHazardPatch"/>) run after these prefixes.
    /// <para>
    /// Expand World Data answers both methods from its own world yaml with prefixes of its own, and Harmony runs every prefix: the last one to set the result wins. So these run AFTER Expand World Data's
    /// (as BC10's do); where they have no opinion they leave its answer. Until 0.11.2 they ran BEFORE it, so on a world with Expand World Data its answer won over the heat map; a world created before 0.11.2
    /// keeps that (an earlier prefix that answered, <c>__runOriginal</c> false, is left alone), because <c>IsAshlands</c> also shapes the terrain the world was generated with.
    /// </para>
    /// </summary>
    [HarmonyPatch]
    public static class HeatMapPatch
    {
        /// <summary>Expand World Data's Harmony id (its plugin GUID).</summary>
        public const string ExpandWorldDataHarmonyId = "expand_world_data";

        // (the game's parameter is named y but it is world Z)
        [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.IsAshlands))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.VeryHigh)]
        [HarmonyAfter(ExpandWorldDataHarmonyId)]
        public static bool IsAshlands_Prefix(float x, float y, ref bool __result, bool __runOriginal)
        {
            try
            {
                if (!__runOriginal && !MapsWorldFlags.Current.HazardsFollowBiomeMap) return false;     // a world made before 0.11.2: Expand World Data's answer stands, as it did
                HeatState s = HeatMap.Current;
                if (s.Active)
                {
                    __result = s.IsAshlands(x, y);
                    return false;
                }
                if (PaintedHazards.TryAshlands(x, y, out bool hot))
                {
                    __result = hot;
                    return false;
                }
                return true;
            }
            catch
            {
                return true;      // the game's own answer
            }
        }

        [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetAshlandsOceanGradient), new[] { typeof(float), typeof(float) })]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.VeryHigh)]
        [HarmonyAfter(ExpandWorldDataHarmonyId)]
        public static bool GetAshlandsOceanGradient_Prefix(float x, float y, ref float __result, bool __runOriginal)
        {
            try
            {
                if (!__runOriginal && !MapsWorldFlags.Current.HazardsFollowBiomeMap) return false;     // (as IsAshlands)
                HeatState s = HeatMap.Current;
                if (!s.Active) return true;
                __result = s.OceanGradient(x, y);
                return false;
            }
            catch
            {
                return true;
            }
        }
    }
}
