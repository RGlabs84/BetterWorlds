using System;
using System.Collections.Generic;
using BetterWorlds.Weather.Bridges;
using BetterWorlds.Weather.Core;
using BetterWorlds.Weather.Systems;
using UnityEngine;

namespace BetterWorlds.Weather
{
    /// <summary>
    /// The read-only weather surface: the season, the storm, the sky and the wind at any position, for other parts of BetterWorlds and for other mods.
    /// One public static class with plain parameter types (floats, doubles, strings, bools), so a mod can bind it by reflection without referencing
    /// BetterWorlds: <c>Type.GetType("BetterWorlds.Weather.WeatherApi, BetterWorlds.Weather")</c>. Nothing here changes the game or the settings.
    ///
    /// SERVER SAFE. The storm cells, the weather tracks and the forced weather are pure functions of the settings, the world seed, the world size and the
    /// world clock, so every member answers for ANY position on a dedicated server too: no local player is needed. Call from the main thread (the sky
    /// consults the game's environment list and world generator). <c>t</c> is <c>ZNet.GetTimeSeconds()</c>, the replicated net time every machine shares.
    /// Nothing allocates per call except the strings the game's own lists hand back.
    ///
    /// Season numbering is Ragnarok's Wrath's and Undertow's: 0 Spring, 1 Summer, 2 Fall, 3 Winter.
    /// </summary>
    public static class WeatherApi
    {
        /// <summary>Bumped when a member changes meaning; members are only ever added.</summary>
        public const int ApiVersion = 1;

        // ------------------------------------------------------------------------------------------ season

        /// <summary>The season, 0 to 3. Spring until a provider has answered (see <see cref="SeasonReady"/>) and with <c>Seasons.Mode</c> off.</summary>
        public static int SeasonIndex => SeasonService.Index;

        /// <summary>"Spring", "Summer", "Fall" or "Winter".</summary>
        public static string SeasonName => SeasonService.Name;

        /// <summary>Where the season comes from: "Seasonality", "shudnal", "RagnaroksWrath", "BetterWorlds" (its own day count) or "none".</summary>
        public static string SeasonSource => SeasonService.Source;

        /// <summary>A provider has given a value at least once: tells Spring read from a working provider from Spring because nothing could be read.</summary>
        public static bool SeasonReady => SeasonService.Ready;

        /// <summary>One line for a status tab, e.g. "Weather: storms by BetterWorlds, season Spring (Seasonality)". Never throws.</summary>
        public static string StatusLine
        {
            get
            {
                try
                {
                    string storms = StormOwner switch { "RagnaroksWrath" => "Ragnarok's Wrath", "BetterWorlds" => "BetterWorlds", _ => "" };
                    string season = SeasonSource == "none" ? "season not read" : $"season {SeasonName} ({SeasonSource})";
                    return "Weather: " + (storms.Length == 0 ? "storms off" : "storms by " + storms) + ", " + season;
                }
                catch { return "Weather: status unavailable"; }
            }
        }

        // ------------------------------------------------------------------------------------------ storm events

        /// <summary>Who schedules Devastating Storms in this game: "RagnaroksWrath", "BetterWorlds" or "none".</summary>
        public static string StormOwner => StormEventSystem.Owner;

        /// <summary>
        /// The Devastating Storm that is the game's current event (either owner's: both use the same two event names), valid on every role, or false.
        /// <paramref name="range"/> is its radius in metres; <paramref name="dry"/> is the dry look.
        /// </summary>
        public static bool TryGetStorm(out float x, out float z, out float range, out bool dry)
        {
            x = z = range = 0f;
            dry = false;
            RandEventSystem? system = RandEventSystem.instance;
            if (system == null) return false;
            RandomEvent? current = system.GetCurrentRandomEvent();
            if (current == null || !StormLook.IsStorm(current.m_name)) return false;
            x = current.m_pos.x;
            z = current.m_pos.z;
            range = current.m_eventRange;
            dry = StormLook.IsDry(current.m_name);
            return true;
        }

        /// <summary>Whether the position is inside the running Devastating Storm: the game's own test (horizontal distance below the range), height ignored.</summary>
        public static bool IsStormAt(float x, float z)
        {
            if (!TryGetStorm(out float cx, out float cz, out float range, out _)) return false;
            return StormArea.Contains(new Vector3(cx, 0f, cz), range, new Vector3(x, 0f, z));
        }

        // ------------------------------------------------------------------------------------------ cells

        /// <summary>
        /// How hard a storm cell blows at the position, 0 (none) to about 0.85 at a cell's heart, falling off like a cosine to its rim.
        /// <paramref name="kind"/> is "storm", "gale" or "blizzard" ("" when there is none).
        /// </summary>
        public static float CellIntensityAt(float x, float z, double t, out string kind)
        {
            SquallHit hit = SquallFrontEngine.Evaluate(x, z, t);
            if (!hit.Any) { kind = ""; return 0f; }
            kind = hit.Kind == SquallKind.Gale ? "gale" : (hit.Kind == SquallKind.Blizzard ? "blizzard" : "storm");
            return hit.Intensity;
        }

        /// <summary>
        /// How much storm there is at the position, 0 to 1, for things that react to a storm (the sea): 1 inside a running Devastating Storm,
        /// and, with <c>CellSurge</c> on (the default), a storm cell's intensity. The larger of the two.
        /// </summary>
        public static float StormStrengthAt(float x, float z, double t)
        {
            float strength = IsStormAt(x, z) ? 1f : 0f;
            if (WeatherState.Config.CellSurge)
            {
                float cell = CellIntensityAt(x, z, t, out _);
                if (cell > strength) strength = cell;
            }
            return strength;
        }

        /// <summary>
        /// The factor by which the sea is stronger at the position: <c>1 + (peak - 1) x StormStrengthAt</c>. Pass the largest factor the sea should reach
        /// (BetterOceans: its storm-surge setting; Undertow's flat rule is "peak inside a Devastating Storm"). A peak below 1 counts as 1 (no surge).
        /// </summary>
        public static float SurgeFactorAt(float x, float z, double t, float peak)
        {
            if (!(peak > 1f)) return 1f;
            float strength = StormStrengthAt(x, z, t);
            return strength <= 0f ? 1f : 1f + (peak - 1f) * strength;
        }

        // ------------------------------------------------------------------------------------------ sky

        /// <summary>
        /// The environment BetterWorlds would put over the position at time <paramref name="t"/>: the forced weather, else a weather track's, else a storm
        /// cell's (with <c>BiomeSkies</c> on, the sky of the biome under the cell). Null means BetterWorlds has no opinion and the game's own weather
        /// stands: the game's override chain (debug environment, events, alt-biome, persistent event) is not consulted here.
        /// </summary>
        public static string? EnvironmentAt(float x, float z, double t) => BiomeClimateEngine.DesiredEnvironment(WeatherState.Config, x, z, t);

        /// <summary>Whether the environment BetterWorlds puts over the position is a wet one (rain or snow). False when it has no opinion.</summary>
        public static bool IsWetAt(float x, float z, double t)
        {
            string? name = EnvironmentAt(x, z, t);
            return name != null && BiomeClimateEngine.IsWet(name);
        }

        // ------------------------------------------------------------------------------------------ wind

        /// <summary>
        /// The wind BetterWorlds holds at the position: the forced wind, else a storm cell's or a weather track's. True with the compass heading the wind
        /// blows towards (0 = +Z, 90 = +X) and its intensity as the game would then clamp it (0.05 to 1, after the global multiplier). False when the
        /// natural wind applies, which the game computes itself (read it with <c>EnvMan.GetWindDir</c> / <c>GetWindIntensity</c>). The push back from the
        /// world's edge and the wind-follows-the-ship rule are the game's and are not part of this.
        /// </summary>
        public static bool TryWindAt(float x, float z, double t, out float angleDeg, out float intensity)
        {
            WeatherConfig cfg = WeatherState.Config;
            angleDeg = 0f;
            intensity = 0f;
            float raw;
            if (cfg.ForcedWindAngle >= 0f && cfg.ForcedWindIntensity >= 0f)
            {
                angleDeg = cfg.ForcedWindAngle;
                raw = cfg.ForcedWindIntensity;
            }
            else if (!BiomeClimateEngine.TryGetWind(x, z, t, out angleDeg, out raw))
            {
                return false;
            }
            intensity = HeldIntensity(raw, cfg.GlobalWindMultiplier);
            return true;
        }

        /// <summary>The intensity the game ends up with for a held wind of this strength: the 0..1 clamp the hold applies, the global multiplier (0.1 to 3), then the game's own clamp of 0.05 to 1.</summary>
        internal static float HeldIntensity(float raw, float multiplier)
        {
            float v = float.IsNaN(raw) ? 0f : Mathf.Clamp01(raw);   // Mathf.Clamp01 keeps NaN
            if (multiplier != 1f) v *= Mathf.Clamp(multiplier, 0.1f, 3f);
            return Mathf.Clamp(v, 0.05f, 1f);
        }

        // ------------------------------------------------------------------------------------------ internal: the rain check for FireFront

        private static readonly Dictionary<long, bool> WetByZone = new Dictionary<long, bool>();
        private static long wetPeriod = long.MinValue;
        private static int wetVersion = -1;

        /// <summary>
        /// <see cref="IsWetAt"/> for a hot path (FireFront asks once per fire per tick): worked out once per 64 m zone per 20 s of net time, like the game's
        /// own weather period. A fire is only as precise as its zone, and a cell moves 300 m in that time at most.
        /// </summary>
        internal static bool IsWetAtCached(float x, float z)
        {
            WeatherConfig cfg = WeatherState.Config;
            if (!HasAnySky(cfg)) return false;
            ZNet? znet = ZNet.instance;
            if (znet == null) return false;
            double t = znet.GetTimeSeconds();
            long period = (long)(t / 20.0);
            if (period != wetPeriod || WeatherState.Version != wetVersion)
            {
                WetByZone.Clear();
                wetPeriod = period;
                wetVersion = WeatherState.Version;
            }
            long key = ((long)Mathf.FloorToInt(x / 64f) << 32) ^ (uint)Mathf.FloorToInt(z / 64f);
            if (WetByZone.TryGetValue(key, out bool wet)) return wet;
            wet = IsWetAt(x, z, t);
            WetByZone[key] = wet;
            return wet;
        }

        /// <summary>Anything that could put a sky over a position at all: forced weather, weather tracks or cells.</summary>
        internal static bool HasAnySky(WeatherConfig cfg) =>
            !string.IsNullOrEmpty(cfg.ForcedWeatherName) || BiomeClimateEngine.PatternCount > 0 || (SquallFrontEngine.Enabled && SquallFrontEngine.CellCount > 0);
    }
}
