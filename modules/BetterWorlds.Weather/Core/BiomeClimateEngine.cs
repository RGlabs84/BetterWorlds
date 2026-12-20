using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Weather.Core
{
    /// <summary>
    /// Decides which environment (sky / rain / snow) and which wind the local player should get from the forced weather, the authored weather
    /// patterns and the storm cells. It never touches <c>EnvMan.m_forceEnv</c>: the result is offered through
    /// <c>EnvMan.GetEnvironmentOverride</c> only when vanilla itself has no override, so boss events, <c>EnvZone</c> arenas, caves and other mods win.
    /// </summary>
    public static class BiomeClimateEngine
    {
        /// <summary>Real Valheim 1.0.x environment names (anything else is a silent no-op in the game).</summary>
        public static readonly string[] KnownEnvironments =
        {
            "Clear", "Misty", "DeepForest Mist", "Heath clear", "LightRain", "Rain", "ThunderStorm", "SwampRain",
            "Snow", "SnowStorm", "Twilight_Clear", "Twilight_Snow", "Twilight_SnowStorm",
            "Ashlands_ashrain", "Ashlands_CinderRain", "Ashlands_storm", "Ashlands_misty", "Ashlands_meteorshower", "Ashlands_SeaStorm",
            "Mistlands_clear", "Mistlands_rain", "Mistlands_thunder",
            "Eikthyr"      // the dry-storm sky of Ragnarok's Wrath's default (dark and thundery, no rain)
        };

        // Names older exports / builds used.
        private static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "CinderRain", "Ashlands_CinderRain" },
            { "Ashlands_rain", "Ashlands_ashrain" },
            { "DeepNorth_clear", "Twilight_Clear" },
            { "DeepNorth_snow", "Twilight_Snow" },
            { "DeepNorth_snowstorm", "Twilight_SnowStorm" }
        };

        private sealed class PatternData
        {
            public string Type = "";
            public float Speed, Width;
            public float[] Px = Array.Empty<float>();
            public float[] Pz = Array.Empty<float>();
        }

        private static PatternData[] patterns = Array.Empty<PatternData>();
        private static readonly Dictionary<string, string?> ResolveCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> Warned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static int PatternCount => patterns.Length;

        private static readonly Dictionary<string, bool> WetCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether the game's environment of this name is a wet one (<c>EnvSetup.m_isWet</c>: rain, snow). False for a name the game does not have.</summary>
        public static bool IsWet(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (WetCache.TryGetValue(name, out bool cached)) return cached;
            EnvMan? env = EnvMan.instance;
            if (env == null || env.m_environments == null || env.m_environments.Count == 0) return false;      // not up yet: ask again later
            bool wet = false;
            foreach (var e in env.m_environments)
            {
                if (e != null && string.Equals(e.m_name, name, StringComparison.OrdinalIgnoreCase)) { wet = e.m_isWet; break; }
            }
            WetCache[name] = wet;
            return wet;
        }

        public static void Rebuild(WeatherConfig cfg)
        {
            var list = new List<PatternData>();
            if (cfg.WeatherPatterns != null)
            {
                foreach (var p in cfg.WeatherPatterns)
                {
                    if (p == null || p.points == null || p.points.Count < 2) continue;
                    var d = new PatternData { Type = p.type ?? "", Speed = p.speed, Width = p.width };
                    d.Px = new float[p.points.Count];
                    d.Pz = new float[p.points.Count];
                    for (int i = 0; i < d.Px.Length; i++)
                    {
                        d.Px[i] = p.points[i].x;
                        d.Pz[i] = p.points[i].z;
                    }
                    list.Add(d);
                }
            }
            patterns = list.ToArray();
            ResolveCache.Clear();
            WetCache.Clear();
            Warned.Clear();
        }

        public static void Clear()
        {
            patterns = Array.Empty<PatternData>();
            ResolveCache.Clear();
            WetCache.Clear();
            Warned.Clear();
        }

        /// <summary>Maps a name (real, legacy alias, any casing) to the exact name of an environment EnvMan has, or null.</summary>
        public static string? Resolve(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string key = name!.Trim();
            if (ResolveCache.TryGetValue(key, out string? cached)) return cached;

            EnvMan? env = EnvMan.instance;
            if (env == null || env.m_environments == null || env.m_environments.Count == 0) return null; // try again later

            string wanted = Aliases.TryGetValue(key, out string? alias) ? alias : key;
            string? found = null;
            foreach (var e in env.m_environments)
            {
                if (e != null && string.Equals(e.m_name, wanted, StringComparison.OrdinalIgnoreCase)) { found = e.m_name; break; }
            }
            if (found == null && Warned.Add(key))
                WeatherLog.Warn($"[BetterWeather] Unknown environment '{key}': it does not exist in this game version, so it is ignored.");
            ResolveCache[key] = found;
            return found;
        }

        public struct PatternHit
        {
            public float Weight;         // 0..1, smoothstep across the corridor
            public float DirX, DirZ;     // unit vector along the nearest segment (first point to last)
            public float Speed;
            public string Type;
            public bool Any => Weight > 0f;
        }

        public static PatternHit EvaluatePatterns(float x, float z)
        {
            var best = new PatternHit { Type = "" };
            var set = patterns;
            for (int k = 0; k < set.Length; k++)
            {
                PatternData p = set[k];
                float w = p.Width;
                float bestD2 = float.MaxValue, bdx = 0f, bdz = 0f;
                for (int i = 0; i < p.Px.Length - 1; i++)
                {
                    float ax = p.Px[i], az = p.Pz[i];
                    float sx = p.Px[i + 1] - ax, sz = p.Pz[i + 1] - az;
                    float len2 = sx * sx + sz * sz;
                    if (len2 < 1e-6f) continue;
                    float t = ((x - ax) * sx + (z - az) * sz) / len2;
                    if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
                    float dx = x - (ax + sx * t), dz = z - (az + sz * t);
                    float d2 = dx * dx + dz * dz;
                    if (d2 < bestD2)
                    {
                        bestD2 = d2;
                        float inv = 1f / Mathf.Sqrt(len2);
                        bdx = sx * inv;
                        bdz = sz * inv;
                    }
                }
                if (bestD2 >= w * w) continue;
                float f = 1f - Mathf.Sqrt(bestD2) / w;
                f = f * f * (3f - 2f * f);
                if (f > best.Weight)
                {
                    best.Weight = f;
                    best.DirX = bdx;
                    best.DirZ = bdz;
                    best.Speed = p.Speed;
                    best.Type = p.Type;
                }
            }
            return best;
        }

        /// <summary>The environment the mod wants right now at this position, or null to leave the weather to vanilla.</summary>
        public static string? DesiredEnvironment(WeatherConfig cfg, float x, float z, double worldTime)
        {
            string? forced = Resolve(cfg.ForcedWeatherName);
            if (forced != null) return forced;

            var pat = EvaluatePatterns(x, z);
            if (pat.Weight > 0.35f)
            {
                string? e = Resolve(pat.Type);
                if (e != null) return e;
            }

            var sq = SquallFrontEngine.Evaluate(x, z, worldTime);
            if (sq.Intensity > 0.55f) return CellSky(cfg, sq.Kind, x, z);
            return null;
        }

        /// <summary>Where the biome under a position comes from. The game's world generator; tests replace it.</summary>
        internal static Func<float, float, Heightmap.Biome> BiomeLookup = (x, z) =>
        {
            WorldGenerator? wg = WorldGenerator.instance;
            if (wg == null) return Heightmap.Biome.None;
            Heightmap.Biome biome = wg.GetBiome(x, z);
            // The game names the sea of the Ashlands AshLands but the sea of the Deep North plain Ocean (the Deep North test comes after the ocean test): the sky over
            // that sea is still the Deep North's.
            if (biome == Heightmap.Biome.Ocean && WorldGenerator.IsDeepnorth(x, z)) biome = Heightmap.Biome.DeepNorth;
            return biome;
        };

        /// <summary>
        /// The sky of a storm cell of this kind at this position. With biome skies on (the default) it belongs to the land under the cell
        /// (<see cref="BiomeSky"/>); off, it is the old one for every biome. A name the game does not have is skipped for the next candidate.
        /// </summary>
        public static string? CellSky(WeatherConfig cfg, SquallKind kind, float x, float z)
        {
            if (cfg.BiomeSkies)
            {
                Heightmap.Biome biome;
                try { biome = BiomeLookup(x, z); }
                catch { biome = Heightmap.Biome.None; }         // no world generator yet: the plain sky
                string[] candidates = BiomeSky.Candidates(kind, BiomeSky.RegionOf(biome));
                for (int i = 0; i < candidates.Length; i++)
                {
                    string? found = Resolve(candidates[i]);
                    if (found != null) return found;
                }
                return null;
            }
            return Resolve(BiomeSky.Plain(kind));
        }

        /// <summary>Wind from the authored patterns / storm cells at this position (the strongest influence wins; cells win ties).</summary>
        public static bool TryGetWind(float x, float z, double worldTime, out float angleDeg, out float intensity)
        {
            angleDeg = 0f;
            intensity = 0f;

            var sq = SquallFrontEngine.Evaluate(x, z, worldTime);
            var pat = EvaluatePatterns(x, z);

            bool useSq = sq.Intensity > 0.15f && sq.Intensity >= pat.Weight;
            bool usePat = !useSq && pat.Weight > 0.15f;
            if (useSq)
            {
                angleDeg = Heading(sq.DirX, sq.DirZ);
                float basis = sq.Kind == SquallKind.Gale ? 0.75f : 0.6f;
                intensity = Mathf.Clamp01(basis + sq.Intensity * 0.4f);
                return true;
            }
            if (usePat)
            {
                angleDeg = Heading(pat.DirX, pat.DirZ);
                float basis = Mathf.Clamp01(0.3f + 0.7f * pat.Speed / 40f);
                intensity = Mathf.Clamp01(basis * (0.55f + 0.45f * pat.Weight));
                return true;
            }
            return false;
        }

        /// <summary>Compass heading in the game's convention: 0 = +Z, 90 = +X (direction the wind blows towards).</summary>
        private static float Heading(float dirX, float dirZ)
        {
            float a = Mathf.Atan2(dirX, dirZ) * Mathf.Rad2Deg;
            return a < 0f ? a + 360f : a;
        }
    }
}
