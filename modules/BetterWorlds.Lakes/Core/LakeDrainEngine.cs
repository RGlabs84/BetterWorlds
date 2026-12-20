using System;
using UnityEngine;

namespace BetterWorlds.Lakes.Core
{
    public static class LakeDrainEngine
    {
        public const float WeirCoefficient = 1.7f;

        /// <summary>Ground must be this far below the lake level (m) at a probe point before it can be an outlet.</summary>
        public const float SpillMargin = 0.5f;
        /// <summary>Ground must be this far below its NATURAL height (m) before it counts as dug by somebody (hoe, pickaxe, a terrain tool).</summary>
        public const float DugMargin = 0.35f;
        private const int RingProbes = 16;

        /// <summary>
        /// Looks for a trench that somebody actually dug at the lake's outlet. A low rim alone is NOT a trench: the ground there must be
        /// lower than the land was generated (the zone's base height), so a lake placed on a natural slope no longer drains by itself
        /// (audit M15). Probes <see cref="LakeDefinition.OutletPos"/> when set, otherwise a ring just outside the shore.
        /// Returns false when nothing is dug or the ground is not loaded.
        /// </summary>
        public static bool FindTrench(LakeDefinition lake, out float groundFloor, out float width)
        {
            groundFloor = lake.WaterLevel;
            width = 0f;
            int dug = 0;
            float lowest = float.MaxValue;

            if (lake.HasOutletPos)
            {
                if (ProbeDug(new Vector3(lake.OutletPos.x, 0f, lake.OutletPos.z), lake.WaterLevel, out float g)) { dug = 1; lowest = g; }
            }
            else
            {
                float r = lake.Radius * 1.02f + 1f;
                for (int i = 0; i < RingProbes; i++)
                {
                    float a = i * (Mathf.PI * 2f / RingProbes);
                    var p = new Vector3(lake.Center.x + Mathf.Cos(a) * r, 0f, lake.Center.z + Mathf.Sin(a) * r);
                    if (ProbeDug(p, lake.WaterLevel, out float g) )
                    {
                        dug++;
                        if (g < lowest) lowest = g;
                    }
                }
            }

            if (dug == 0) return false;
            groundFloor = Mathf.Max(lake.WaterLevel - lake.BedDepth, lowest);
            width = Mathf.Clamp(1.5f * dug, 1.5f, 12f);
            return true;
        }

        private static bool ProbeDug(Vector3 pos, float waterLevel, out float ground)
        {
            ground = 0f;
            Heightmap? hm = Heightmap.FindHeightmap(pos);
            if (hm == null || hm.m_isDistantLod || hm.m_buildData == null) return false;
            if (!hm.GetWorldHeight(pos, out float current)) return false;
            if (!hm.GetWorldBaseHeight(pos, out float natural)) return false;
            ground = current;
            return current < waterLevel - SpillMargin && current < natural - DugMargin;
        }

        public static void SimulateLakeDrain(
            LakeDefinition lake,
            ElevatedWaterBody? waterBody,
            float floorLevel,
            float trenchWidth,
            float timeScale,
            float refillPerHour,
            float dt)
        {
            if (lake == null) return;

            float area = Mathf.PI * lake.Radius * lake.Radius;
            if (area <= 1f) area = 100f;

            // 1. Draining: the level is above the cut floor and somebody dug a trench
            if (lake.CurrentLevel > floorLevel && trenchWidth > 0.1f)
            {
                float head = lake.CurrentLevel - floorLevel;
                // Weir formula: Q = 1.7 * width * head^1.5 (m3/s)
                float q = WeirCoefficient * trenchWidth * Mathf.Pow(head, 1.5f);
                float drop = (q / area) * dt * timeScale;

                lake.CurrentLevel = Mathf.Max(floorLevel, lake.CurrentLevel - drop);
                waterBody?.SetLevel(lake.CurrentLevel);
            }
            // 2. Refilling: below the original level and no trench is open
            else if (lake.CurrentLevel < lake.WaterLevel && (trenchWidth <= 0.1f || floorLevel >= lake.WaterLevel))
            {
                float refill = (refillPerHour / 3600f) * dt * timeScale;
                lake.CurrentLevel = Mathf.Min(lake.WaterLevel, lake.CurrentLevel + refill);
                waterBody?.SetLevel(lake.CurrentLevel);
            }
        }
    }
}
