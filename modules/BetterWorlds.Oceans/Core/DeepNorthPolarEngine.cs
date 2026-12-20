using UnityEngine;

namespace BetterWorlds.Oceans.Core
{
    public static class DeepNorthPolarEngine
    {
        public static bool Enabled = true;
        public static bool HypothermiaEnabled = true;

        /// <summary>True when the local player is swimming in Deep North water (vanilla ring, so a removed Deep North never freezes).</summary>
        public static bool SwimmerIsFreezing()
        {
            if (!Enabled || !HypothermiaEnabled) return false;
            Player? player = Player.m_localPlayer;
            if (player == null || !player.IsSwimming()) return false;
            Vector3 pos = player.transform.position;
            return WorldGenerator.IsDeepnorth(pos.x, pos.z);
        }
    }
}
