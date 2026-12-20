using HarmonyLib;
using UnityEngine;
using BetterWorlds.Oceans.Core;

namespace BetterWorlds.Oceans.Patches
{
    /// <summary>Ocean current drift for the local, swimming player (owner only).</summary>
    [HarmonyPatch(typeof(Character), "UpdateSwimming")]
    public static class SwimmerDriftPatch
    {
        public static bool Enabled = true;
        public static float DriftFactor = 0.25f;

        private static readonly DriftCache Cache = new DriftCache();

        [HarmonyPostfix]
        public static void Postfix(Character __instance, ref Vector3 ___m_currentVel, ZNetView ___m_nview)
        {
            if (!Enabled || __instance == null || !__instance.IsPlayer() || !__instance.IsSwimming()) return;
            if (___m_nview == null || !___m_nview.IsValid() || !___m_nview.IsOwner()) return;

            var pos = __instance.transform.position;
            FieldSample sample = DriftSampling.Get(Cache, pos.x, pos.z, Time.time);
            if (sample.Speed <= 1e-4f) return;

            SwimDrift.Compute(
                sample.X, sample.Z,
                DriftFactor,
                __instance.m_swimSpeed,
                0.85f,
                __instance.m_swimAcceleration,
                out float dvx, out float dvz);

            ___m_currentVel.x += dvx;
            ___m_currentVel.z += dvz;
        }

        public static void Reset()
        {
            Cache.Valid = false;
        }
    }
}
