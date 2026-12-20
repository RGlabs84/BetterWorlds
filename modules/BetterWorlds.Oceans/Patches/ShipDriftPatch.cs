using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using BetterWorlds.Oceans.Core;

namespace BetterWorlds.Oceans.Patches
{
    /// <summary>
    /// Ocean current drift for ships. Runs after vanilla's <c>Ship.CustomFixedUpdate</c> and only on the ZDO owner (the only peer whose rigidbody
    /// is simulated). The field is sampled at most ~2.5 times a second per ship and the cached vector is applied every tick.
    /// </summary>
    [HarmonyPatch(typeof(Ship), nameof(Ship.CustomFixedUpdate))]
    public static class ShipDriftPatch
    {
        public static bool Enabled = true;
        public static float Strength = 0.85f;

        private static readonly ConditionalWeakTable<Ship, DriftCache> Caches = new ConditionalWeakTable<Ship, DriftCache>();

        [HarmonyPostfix]
        public static void Postfix(Ship __instance, float fixedDeltaTime, Rigidbody ___m_body, ZNetView ___m_nview, List<Player> ___m_players)
        {
            if (!Enabled || __instance == null || ___m_body == null) return;
            if (___m_nview == null || !___m_nview.IsValid() || !___m_nview.IsOwner()) return;

            // Vanilla damps an unmanned ship's horizontal velocity to 10% every tick, so drift on an empty hull is moot; skip the work.
            if (___m_players == null || ___m_players.Count == 0) return;
            // Vanilla wakes the body every tick while it floats; a sleeping body is out of the water (docked on land, hoisted).
            if (___m_body.IsSleeping()) return;

            var pos = __instance.transform.position;
            if (pos.y > 32f) return; // in the air or high ground

            float dt = fixedDeltaTime > 0f ? fixedDeltaTime : Time.fixedDeltaTime;
            if (dt <= 0f) return;

            var cache = Caches.GetOrCreateValue(__instance);
            FieldSample sample = DriftSampling.Get(cache, pos.x, pos.z, Time.time);
            if (sample.Speed <= 1e-4f) return;

            Vector3 vel = ___m_body.linearVelocity;
            Vector3 currentDir = new Vector3(sample.X, 0f, sample.Z).normalized;
            float hullAlongCurrent = Vector3.Dot(vel, currentDir);

            float edgeFade = DriftForce.EdgeFade(new Vector2(pos.x, pos.z).magnitude);

            DriftForce.Compute(
                sample.X, sample.Z,
                hullAlongCurrent,
                Strength, dt,
                1.0f, edgeFade,
                out float dvx, out float dvz);

            if (Math.Abs(dvx) > 1e-5f || Math.Abs(dvz) > 1e-5f)
            {
                ___m_body.AddForce(new Vector3(dvx, 0f, dvz) * ___m_body.mass, ForceMode.Impulse);
            }
        }
    }
}
