// Ported from Ragnarok's Wrath 0.29.0 (Raven Iron: NomadicWar and Wubarrk), with permission. (Patch_RandEventSystem_Awake)
using HarmonyLib;
using BetterWorlds.Weather.Systems;

namespace BetterWorlds.Weather.Patches
{
    /// <summary>
    /// Appends the Devastating Storm events to the vanilla event list.
    ///
    /// A PREFIX, not a postfix: <c>RandEventSystem.Awake</c> is <c>m_instance = this;</c> and nothing else (it never touches <c>m_events</c>, which Unity has
    /// already deserialized from the prefab by the time Awake runs), so there is nothing to wait for. <c>Priority.Low</c> and an unconditional
    /// <c>return true</c>: we have no opinion about whether Awake should run, and ceding the final say keeps every other mod's ordering intact.
    /// </summary>
    [HarmonyPatch(typeof(RandEventSystem), "Awake")]
    public static class RandEventSystemAwakePatch
    {
        [HarmonyPriority(Priority.Low)]
        public static bool Prefix(RandEventSystem __instance)
        {
            // RegisterEvents is idempotent and swallows its own failures.
            StormEventSystem.RegisterEvents(__instance);
            return true;
        }
    }
}
