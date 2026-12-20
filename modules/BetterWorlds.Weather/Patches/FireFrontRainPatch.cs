using System;
using UnityEngine;

namespace BetterWorlds.Weather.Patches
{
    /// <summary>
    /// The postfix applied (by <c>FireFrontBridge</c>, at run time) to FireFront's <c>ValheimBridge.IsRainingAt(Vector3 position)</c>. Not a
    /// <c>[HarmonyPatch]</c> class: its target lives in another mod's assembly. The position is bound by index (<c>__0</c>) so a renamed parameter cannot
    /// break the binding.
    /// </summary>
    public static class FireFrontRainPatch
    {
        public static void Postfix(Vector3 __0, ref bool __result)
        {
            if (__result) return;           // rain already: nothing to add
            try
            {
                if (WeatherApi.IsWetAtCached(__0.x, __0.z)) __result = true;
            }
            catch (Exception)
            {
                // a decorating postfix on somebody else's hot path must never throw; the game's own answer stands
            }
        }
    }
}
