using HarmonyLib;
using UnityEngine;
using BetterWorlds.Oceans.Core;

namespace BetterWorlds.Oceans.Patches
{
    /// <summary>Runtime switches for the vanilla Ashlands boiling-sea hazards (the "Swimmer Heat Burn" / "Ship Boiling Hull Damage" toggles).</summary>
    [HarmonyPatch]
    public static class HazardTogglePatch
    {
        public static bool SwimmerHeatEnabled = true;
        public static bool ShipHeatEnabled = true;

        // private void Character.UpdateAshlandsWater(float dt): builds up m_ashlandsOceanHeatLevel while in Ashlands water.
        [HarmonyPatch(typeof(Character), "UpdateAshlandsWater")]
        [HarmonyPrefix]
        public static bool Character_UpdateAshlandsWater_Prefix(ref float ___m_ashlandsOceanHeatLevel)
        {
            if (SwimmerHeatEnabled) return true;
            ___m_ashlandsOceanHeatLevel = 0f;
            return false;
        }

        // private void Ship.TakeAshlandsDamage(float dt): periodic hull damage in Ashlands water.
        [HarmonyPatch(typeof(Ship), "TakeAshlandsDamage")]
        [HarmonyPrefix]
        public static bool Ship_TakeAshlandsDamage_Prefix(Ship __instance)
        {
            if (ShipHeatEnabled) return true;
            // Skipping the method also skips its own switch-off of the steam / sound effects, so they would stay on if they were already on.
            GameObject? fx = __instance.m_ashdamageEffects;
            if (fx != null && fx.activeSelf) fx.SetActive(false);
            return false;
        }
    }
}
