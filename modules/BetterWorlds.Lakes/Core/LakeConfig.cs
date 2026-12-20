using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Lakes.Core
{
    [Serializable]
    public class LakeConfig
    {
        public bool FastMergeEnabled = true;
        public bool ElevatedLakesEnabled = true;
        public bool RiversAndWaterfallsEnabled = true;
        public bool LakeDrainageEnabled = true;
        public float DrainageTimeScale = 1.0f;
        public float RefillPerHour = 0.5f;

        // ---- water bodies (all optional: a lakes.json without them behaves as these defaults say) ----
        /// <summary>"basin": the water fills the real basin of the ground (Tarn's lake water: boats float, you swim). "disc": the round mesh of earlier builds, also the automatic fallback when the zone's water template is missing.</summary>
        public string LakeBodies = BodiesBasin;
        /// <summary>How deep the water shader thinks the water is, as a share of the real depth (0 to 3): lower is calmer and greener, higher bluer and rougher.</summary>
        public float DepthScale = 0.5f;
        /// <summary>Keep trees, rocks, bushes and pickables off lake beds (zones generated after the lake exists).</summary>
        public bool LakeBedClearing = true;
        /// <summary>How far past the water the clearing reaches, metres (0 to 10).</summary>
        public float LakeBedShore = 2f;
        /// <summary>A lake with HasRiverOutlet and no authored stream gets Tarn's automatic stream from its lowest rim cell: a preview, different machines can differ by a tie (use `bw_water bake`).</summary>
        public bool AutoStreams = false;
        public float AutoStreamWidth = 4f, AutoStreamDepth = 0.6f, AutoStreamMaxLength = 3000f;

        public const string BodiesBasin = "basin", BodiesDisc = "disc";
        public bool DiscBodies => string.Equals(LakeBodies, BodiesDisc, StringComparison.OrdinalIgnoreCase);

        public List<LakeDefinition> Lakes = new();

        public static LakeConfig CreateDefault() => new LakeConfig();

        public string ToJson()
        {
            return BetterJson.ToJson(this, true);
        }

        /// <summary>
        /// Parses lakes.json text. Returns false (with a readable error) on malformed JSON so the caller can keep its last good config
        /// instead of silently resetting to an empty one. Numbers are clamped to the supported ranges.
        /// </summary>
        public static bool TryParse(string? json, out LakeConfig config, out string? error)
        {
            config = new LakeConfig();
            if (!BetterJson.TryDeserialize(json, out LakeConfig? parsed, out error) || parsed == null) return false;
            parsed.Normalize();
            config = parsed;
            return true;
        }

        /// <summary>Legacy entry point: never throws, but a malformed file yields an EMPTY config (use <see cref="TryParse"/> to keep a previous one).</summary>
        public static LakeConfig FromJson(string json)
        {
            return TryParse(json, out LakeConfig config, out string? error) ? config : new LakeConfig();
        }

        /// <summary>The most lakes one world may have (each is a mesh and an engine object; a file from a remote admin must not be able to ask for thousands).</summary>
        public const int MaxLakes = 1024;

        private static float Clamp(float v, float fallback, float min, float max)
            => float.IsNaN(v) || float.IsInfinity(v) ? fallback : (v < min ? min : (v > max ? max : v));

        public void Normalize()
        {
            Lakes ??= new List<LakeDefinition>();
            Lakes.RemoveAll(l => l == null);
            if (Lakes.Count > MaxLakes)
            {
                BetterWorldsDirector.Log?.LogWarning($"[BetterLakes] lakes.json has {Lakes.Count} lakes; only the first {MaxLakes} are kept.");
                Lakes.RemoveRange(MaxLakes, Lakes.Count - MaxLakes);
            }
            foreach (LakeDefinition lake in Lakes) lake.Normalize();
            DrainageTimeScale = Mathf.Clamp(float.IsNaN(DrainageTimeScale) ? 1f : DrainageTimeScale, 0.1f, 20f);
            RefillPerHour = Mathf.Clamp(float.IsNaN(RefillPerHour) ? 0.5f : RefillPerHour, 0f, 20f);
            LakeBodies = string.Equals(LakeBodies, BodiesDisc, StringComparison.OrdinalIgnoreCase) ? BodiesDisc : BodiesBasin;
            DepthScale = Clamp(DepthScale, 0.5f, 0f, 3f);
            LakeBedShore = Clamp(LakeBedShore, 2f, 0f, 10f);
            AutoStreamWidth = Clamp(AutoStreamWidth, 4f, 1f, 30f);
            AutoStreamDepth = Clamp(AutoStreamDepth, 0.6f, 0.2f, 3f);
            AutoStreamMaxLength = Clamp(AutoStreamMaxLength, 3000f, 50f, 10000f);
        }
    }
}
