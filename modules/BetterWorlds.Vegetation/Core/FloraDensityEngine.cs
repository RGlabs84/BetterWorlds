using System;
using System.Collections;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Vegetation.Core
{
    public sealed class ClearStatus
    {
        public bool Running;
        public int Found;
        public int Cleared;
        public int Skipped;
        public string Message = "";
    }

    /// <summary>Density maths for the PlaceVegetation patch, flora zones, and the live clear brush.</summary>
    public static class FloraDensityEngine
    {
        private static readonly Dictionary<ZoneSystem.ZoneVegetation, bool> TreeCache = new();

        public static void ClearCaches() => TreeCache.Clear();

        public static bool IsTree(ZoneSystem.ZoneVegetation veg)
        {
            if (TreeCache.TryGetValue(veg, out bool t)) return t;
            t = veg.m_prefab != null && veg.m_prefab.GetComponent<TreeBase>() != null;
            TreeCache[veg] = t;
            return t;
        }

        /// <summary>
        /// Multiplier of the biome(s) the vegetation lives in. Entries tagged with several biomes use the biome the chunk is in when it is
        /// one of them, otherwise the average of the tagged biomes' multipliers.
        /// </summary>
        public static float GetBiomeMultiplier(Heightmap.Biome vegBiomes, Heightmap.Biome chunkBiome, VegetationConfig config)
        {
            Heightmap.Biome hit = vegBiomes & chunkBiome;
            if (hit != 0) return SingleBiome(hit, config);

            float sum = 0f; int n = 0;
            foreach (Heightmap.Biome b in BiomeFlags)
            {
                if ((vegBiomes & b) == 0) continue;
                sum += SingleBiome(b, config);
                n++;
            }
            return n > 0 ? sum / n : 1f;
        }

        private static readonly Heightmap.Biome[] BiomeFlags =
        {
            Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain,
            Heightmap.Biome.Plains, Heightmap.Biome.Mistlands, Heightmap.Biome.AshLands, Heightmap.Biome.DeepNorth
        };

        private static float SingleBiome(Heightmap.Biome b, VegetationConfig config)
        {
            if ((b & Heightmap.Biome.Meadows) != 0) return config.MeadowsMultiplier;
            if ((b & Heightmap.Biome.BlackForest) != 0) return config.BlackForestMultiplier;
            if ((b & Heightmap.Biome.Swamp) != 0) return config.SwampMultiplier;
            if ((b & Heightmap.Biome.Mountain) != 0) return config.MountainMultiplier;
            if ((b & Heightmap.Biome.Plains) != 0) return config.PlainsMultiplier;
            if ((b & Heightmap.Biome.Mistlands) != 0) return config.MistlandsMultiplier;
            if ((b & Heightmap.Biome.AshLands) != 0) return config.AshlandsMultiplier;
            if ((b & Heightmap.Biome.DeepNorth) != 0) return config.DeepNorthMultiplier;
            return 1f;
        }

        /// <summary>
        /// Scales how many instances the game places so that the EXPECTED number per chunk is proportional to <paramref name="mult"/>.
        /// Vanilla reads m_max &lt; 1 as a spawn probability (one instance with that chance) and m_max &gt;= 1 as a count drawn from
        /// Range((int)min, (int)max + 1), whose mean is ((int)min + (int)max) / 2. The target mean is computed from that, then:
        ///  * below 1 per chunk it becomes a probability, exactly;
        ///  * from 1 up it becomes whole numbers a..b with (a + b) / 2 as close to the target as whole numbers allow (steps of 0.5),
        ///    keeping the spread of the original range. The result never decreases when <paramref name="mult"/> increases and is off by at most 0.25.
        /// </summary>
        public static void ScaleCounts(float min, float max, float mult, out float newMin, out float newMax)
        {
            float expected = max < 1f ? max : (Mathf.Floor(min) + Mathf.Floor(max)) * 0.5f;
            if (expected <= 0f) { newMin = min; newMax = max; return; }

            float target = expected * mult;
            if (target < 1f)
            {
                newMin = 0f;
                newMax = Mathf.Max(target, 0.001f);
                return;
            }

            float halfSpread = max < 1f ? 0f : (Mathf.Floor(max) - Mathf.Floor(min)) * 0.5f * mult;
            int sum = Mathf.Max(2, Mathf.RoundToInt(2f * target));        // a + b, so the mean is sum / 2
            int a = Mathf.Clamp(Mathf.RoundToInt(target - halfSpread), 0, sum / 2);
            newMin = a;
            newMax = sum - a;
        }

        private static readonly Dictionary<string, string[]> CategoryKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            ["oak"] = new[] { "oak" },
            ["birch"] = new[] { "birch" },
            ["pine"] = new[] { "pinetree", "fir" },
            ["ancient_pine"] = new[] { "pinetree", "fir" },
            ["mist"] = new[] { "ygga", "mist", "mushroom", "glow" },
        };

        /// <summary>Strongest flora-zone density that applies to this vegetation in the 64 m chunk centred at <paramref name="center"/> (1 = none).</summary>
        public static float ZoneDensity(ZoneSystem.ZoneVegetation veg, Vector3 center, VegetationConfig config)
        {
            List<FloraZone> zones = config.CustomZones;
            if (zones == null || zones.Count == 0 || veg.m_prefab == null) return 1f;
            float best = 1f;
            string? prefabName = null;
            for (int i = 0; i < zones.Count; i++)
            {
                FloraZone z = zones[i];
                float dx = center.x - z.x, dz = center.z - z.z;
                if (dx * dx + dz * dz > z.radius * z.radius) continue;
                if (z.density == 1f) continue;
                prefabName ??= veg.m_prefab.name.ToLowerInvariant();
                if (!CategoryApplies(z.category, prefabName, veg)) continue;
                if (Mathf.Abs(Mathf.Log(z.density)) > Mathf.Abs(Mathf.Log(best))) best = z.density;   // the strongest effect wins
            }
            return best;
        }

        private static bool CategoryApplies(string category, string lowerPrefabName, ZoneSystem.ZoneVegetation veg)
        {
            if (CategoryKeys.TryGetValue(category, out string[]? keys))
            {
                foreach (string k in keys) if (lowerPrefabName.Contains(k)) return true;
                return false;
            }
            return IsTree(veg);   // unknown category: all trees
        }

        // ------------------------------------------------------------------------------------------------ clear brush

        /// <summary>
        /// Natural scenery the brush may remove: trees, logs, stumps, rocks, bushes. Never player pieces, anything with a creator, creatures,
        /// dropped items, location contents, warded land, player-base areas or cultivated ground.
        /// </summary>
        private static bool IsClearable(ZNetView v)
        {
            if (v == null || !v.IsValid()) return false;
            if (v.GetComponent<Piece>() != null || v.GetComponent<Character>() != null || v.GetComponent<ItemDrop>() != null
                || v.GetComponent<Plant>() != null || v.GetComponent<Container>() != null) return false;
            ZDO zdo = v.GetZDO();
            if (zdo == null || zdo.GetLong(ZDOVars.s_creator, 0L) != 0L) return false;

            bool pickable = v.GetComponent<Pickable>() != null;
            if (v.GetComponent<TreeBase>() == null && v.GetComponent<TreeLog>() == null && v.GetComponent<Destructible>() == null
                && v.GetComponent<MineRock>() == null && v.GetComponent<MineRock5>() == null && !pickable)
                return false;

            // A tree or crop grown from a sapling a player planted AFTER the Director's Plant.Grow patch (ZoneRegenPatches.cs) carries its planter's creator mark and was
            // refused above. LIMITATION: one that grew BEFORE the patch looks like a wild one (no creator, Piece or ZDO marker), so it is only protected by wards and
            // player-base areas (below).
            Vector3 p = v.transform.position;
            if (p.y > 3000f || p.y < -500f) return false;                                   // dungeons and other interiors live far from the surface
            if (Location.GetLocation(p, false) != null) return false;
            if (!PrivateArea.CheckAccess(p, 0f, false, false)) return false;                 // somebody's ward
            if (EffectArea.IsPointInsideArea(p, EffectArea.Type.PlayerBase, 0f) != null) return false;
            if (pickable)
            {
                Heightmap? hm = Heightmap.FindHeightmap(p);
                if (hm != null && hm.IsCultivated(p)) return false;                         // farmland
            }
            return true;
        }

        public static IEnumerator ClearRoutine(Vector3 center, float radius, ClearStatus status)
        {
            status.Running = true;
            status.Found = status.Cleared = status.Skipped = 0;
            status.Message = "Scanning...";

            Player? pl = Player.m_localPlayer;
            if (pl == null) { status.Message = "No player."; status.Running = false; yield break; }
            if (pl.InInterior()) { status.Message = "Not inside a dungeon or interior."; status.Running = false; yield break; }

            radius = Mathf.Clamp(radius, 5f, 80f);
            Collider[] hits = Physics.OverlapSphere(center, radius, ~0, QueryTriggerInteraction.Ignore);
            var seen = new HashSet<ZNetView>();
            var targets = new List<ZNetView>();
            foreach (Collider c in hits)
            {
                if (c == null) continue;
                ZNetView v = c.GetComponentInParent<ZNetView>();
                if (v == null || !seen.Add(v)) continue;
                Vector3 p = v.transform.position;
                float dx = p.x - center.x, dz = p.z - center.z;
                if (dx * dx + dz * dz > radius * radius) continue;
                if (IsClearable(v)) targets.Add(v); else status.Skipped++;
            }
            status.Found = targets.Count;

            int n = 0;
            foreach (ZNetView v in targets)
            {
                if (v != null && v.IsValid())
                {
                    try { if (ShapeFillEngine.TryDestroyNetworkedObject(v.gameObject)) status.Cleared++; else status.Skipped++; }
                    catch (Exception ex) { VegetationState.Log?.LogWarning($"[BetterVegetation] Could not clear an object: {ex.Message}"); }
                }
                if ((++n % 60) == 0)
                {
                    status.Message = $"Clearing... {status.Cleared}/{status.Found}";
                    yield return null;
                }
            }
            status.Message = $"Cleared {status.Cleared} tree/rock/bush object(s); left {status.Skipped} protected or unrelated object(s) (player pieces, wards, farmland, planted trees, creatures, locations).";
            if (status.Cleared > 0)
            {
                // The brush's circle is remembered per world (vegetation.json): when the game regenerates the zone, the vegetation is not placed there again.
                if (VegetationState.Config.RememberCleared(center.x, center.z, radius))
                {
                    VegetationState.ConfigDirty = true;
                    ClearBrushSource.Sync();
                    status.Message += " The area is remembered: it stays clear when its zone is regenerated.";
                }
                else status.Message += $" (Not remembered: {VegetationConfig.MaxClearedAreas} cleared areas are already stored.)";
            }
            VegetationState.Log?.LogInfo($"[BetterVegetation] Brush: {status.Message}");
            status.Running = false;
        }
    }
}
