using HarmonyLib;
using BetterWorlds.Oceans.Core;

namespace BetterWorlds.Oceans.Patches
{
    /// <summary>
    /// Gives a zone's water surface its Ashlands colours as it streams in (the one patch on <c>WaterVolume.Start</c>; the water's edge in a larger world is the
    /// Director's <c>WaterVolume.SetupMaterial</c> prefix and does not touch colours). See <see cref="AshlandsWaterEngine"/>.
    /// </summary>
    [HarmonyPatch(typeof(WaterVolume), "Start")]
    public static class WaterVolumePatch
    {
        [HarmonyPostfix]
        public static void Postfix(WaterVolume __instance)
        {
            if (__instance != null) AshlandsWaterEngine.ApplyTo(__instance);
        }
    }
}
