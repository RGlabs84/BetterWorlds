using HarmonyLib;
using BetterWorlds.Oceans.Core;

namespace BetterWorlds.Oceans.Patches
{
    /// <summary>
    /// Swimmer hypothermia that cooperates with vanilla: while the local player swims in Deep North water, vanilla's own
    /// "is it freezing" flag is raised. <c>Player.UpdateEnvStatusEffects</c> then adds / removes the Freezing status effect itself, so frost
    /// resistance, fires, shelter and the normal Freezing damage all apply and nothing flickers.
    /// </summary>
    [HarmonyPatch(typeof(EnvMan), "CalculateFreezing")]
    public static class DeepNorthFreezePatch
    {
        [HarmonyPostfix]
        public static void Postfix(ref bool __result)
        {
            if (!__result && DeepNorthPolarEngine.SwimmerIsFreezing())
            {
                __result = true;
            }
        }
    }
}
