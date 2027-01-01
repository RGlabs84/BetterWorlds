using System;
using HarmonyLib;
using UnityEngine;
using BetterWorlds.Director.Core;
using BetterWorlds.Weather.Core;

namespace BetterWorlds.Weather.Patches
{
    /// <summary>
    /// Wind and environment hooks on <c>EnvMan</c>. Everything is a pure function of the config, the player's position and the ZNet clock,
    /// so all clients agree. Nothing here uses <c>m_forceEnv</c> (boss arenas / caves / events keep working) and the debug-wind flag is only
    /// cleared when this mod was the one who set it.
    /// </summary>
    [HarmonyPatch]
    public static class EnvManClimatePatch
    {
        public static float ForcedAngle = -1f;
        public static float ForcedIntensity = -1f;
        public static float WindMultiplier = 1.0f;

        private static bool weSetDebugWind;
        private static float nextEnvEval;
        private static string? cachedEnv;

        private static double WorldTime()
        {
            ZNet? znet = ZNet.instance;
            return znet != null ? znet.GetTimeSeconds() : 0.0;
        }

        /// <summary>Forget cached state (world unload). Releases the debug wind if this mod holds it.</summary>
        public static void Reset()
        {
            if (weSetDebugWind && EnvMan.instance != null) EnvMan.instance.m_debugWind = false;
            weSetDebugWind = false;
            cachedEnv = null;
            nextEnvEval = 0f;
        }

        // private void EnvMan.UpdateWind(long timeSec, float dt): runs from EnvMan.FixedUpdate.
        [HarmonyPatch(typeof(EnvMan), "UpdateWind")]
        [HarmonyPrefix]
        public static void UpdateWindPrefix(EnvMan __instance)
        {
            try
            {
                if (__instance == null) return;

                // The console "wind" command (or another mod) owns the debug wind: leave it alone.
                if (__instance.m_debugWind && !weSetDebugWind) return;

                Player? local = Player.m_localPlayer;
                if (local != null && VanillaOwnsWind(__instance, local))
                {
                    // Debug wind would bypass vanilla's world-edge push and the Moder power's "wind follows the ship". Hand the wind back.
                    if (weSetDebugWind)
                    {
                        __instance.m_debugWind = false;
                        weSetDebugWind = false;
                    }
                    return;
                }

                // Forced wind. -1 / -1 means natural.
                if (ForcedAngle >= 0f && ForcedIntensity >= 0f)
                {
                    Hold(__instance, ForcedAngle, ForcedIntensity);
                    return;
                }

                Player? player = local;
                if (player != null)
                {
                    Vector3 pos = player.transform.position;
                    if (BiomeClimateEngine.TryGetWind(pos.x, pos.z, WorldTime(), out float angle, out float intensity))
                    {
                        Hold(__instance, angle, intensity);
                        return;
                    }
                }

                if (weSetDebugWind)
                {
                    __instance.m_debugWind = false;
                    weSetDebugWind = false;
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[BetterWeather] UpdateWind patch failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Debug wind replaces EnvMan.UpdateWind's whole natural branch, including two vanilla rules (EnvMan.cs:1236-1260): the push back from the
        /// world edge, and the wind following the ship when a crew member has the sailing power. Near the edge or on such a ship this mod
        /// therefore does not hold the wind. LIMITATION: forced / storm / pattern wind does not apply in those two situations.
        /// </summary>
        private static bool VanillaOwnsWind(EnvMan env, Player player)
        {
            if (player.InInterior()) return false;
            if (Utils.LengthXZ(player.transform.position) > EdgePushStart(env.m_edgeOfWorldWidth, WorldSize.Current.TotalRadius)) return true;
            Ship? ship = Ship.GetLocalShip();
            return ship != null && ship.IsWindControllActive();
        }

        /// <summary>
        /// Distance from the centre where vanilla's wind starts pushing the player back out to sea: the world's total radius minus <c>EnvMan.m_edgeOfWorldWidth</c>
        /// (vanilla: 10500 - 500 = 10000 m). The game compares against the constant 10500; the Director's edge patch moves that constant to the loaded world's total radius
        /// (<c>WorldSize.Current.TotalRadius</c>), so the same test is made here at any world size. In a vanilla world this is exactly the game's own value.
        /// </summary>
        internal static float EdgePushStart(float edgeOfWorldWidth, float totalRadius) => totalRadius - edgeOfWorldWidth;

        private static void Hold(EnvMan env, float angleDeg, float intensity)
        {
            env.m_debugWind = true;
            env.m_debugWindAngle = angleDeg;
            env.m_debugWindIntensity = Mathf.Clamp01(intensity);
            weSetDebugWind = true;
        }

        // private void EnvMan.SetTargetWind(Vector3 dir, float intensity): every wind (natural, squall, forced) goes through here.
        [HarmonyPatch(typeof(EnvMan), "SetTargetWind")]
        [HarmonyPrefix]
        public static void SetTargetWindPrefix(ref float intensity)
        {
            float mult = WindMultiplier;
            if (mult != 1f) intensity *= Mathf.Clamp(mult, 0.1f, 3f);
        }

        // private string EnvMan.GetEnvironmentOverride(): vanilla's own override chain (debug env, intro, random event, alt biome,
        // persistent event, EnvZone). We only fill in when it has nothing. HearthBelow does the same for its caves and goes first: deep underground its ambience counts, not the
        // climate above.
        [HarmonyPatch(typeof(EnvMan), "GetEnvironmentOverride")]
        [HarmonyPostfix]
        [HarmonyAfter("Azumatt.HearthBelow")]
        public static void EnvironmentOverridePostfix(ref string __result)
        {
            if (!string.IsNullOrEmpty(__result)) return;
            try
            {
                float now = Time.unscaledTime;
                if (now >= nextEnvEval)
                {
                    nextEnvEval = now + 0.25f;
                    cachedEnv = null;
                    Player? player = Player.m_localPlayer;
                    if (player != null)
                    {
                        Vector3 pos = player.transform.position;
                        cachedEnv = BiomeClimateEngine.DesiredEnvironment(WeatherState.Config, pos.x, pos.z, WorldTime());
                    }
                }
                if (cachedEnv != null) __result = cachedEnv;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[BetterWeather] Environment override patch failed: {ex.Message}");
            }
        }
    }
}
