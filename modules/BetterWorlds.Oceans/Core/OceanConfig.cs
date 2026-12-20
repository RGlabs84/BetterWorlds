using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>One waypoint of an authored current stream (world X/Z in metres).</summary>
    [Serializable]
    public class StreamPoint
    {
        public float x;
        public float z;
    }

    /// <summary>
    /// An authored current stream, exactly the shape the Oceans web studio exports:
    /// <c>{ id, name, speed, width, color, points: [ { x, z } ] }</c>.
    /// <c>speed</c> is the studio's "knots" slider (2..25); <c>width</c> is the corridor half-width in metres;
    /// the flow runs from the first point to the last. <c>color</c> and <c>id</c> are studio-only.
    /// </summary>
    [Serializable]
    public class CurrentStream
    {
        public string id = "";
        public string name = "";
        public float speed = 12f;
        public float width = 950f;
        public string color = "";
        public List<StreamPoint> points = new List<StreamPoint>();
    }

    [Serializable]
    public class OceanConfig
    {
        // --- Undertow Currents ---
        public bool CurrentsEnabled = true;
        public float MaxCurrentSpeed = 1.25f;
        public float TidePeriodSeconds = 1200f; // 20 minutes for full flood-ebb
        public float TideAmplitude = 0.35f;
        public float CoastalStrength = 0.65f;
        public float SwimmerDriftFactor = 0.25f;
        public float ShipDriftFactor = 0.85f;
        /// <summary>Draws the current arrows around the player while the F7 Studio is open.</summary>
        public bool VisualDriftLines = true;
        /// <summary>The season (BetterWeather) turns and weighs the currents, and storms add surge. Needs BetterWeather; without it nothing changes. Off = the currents ignore the weather.</summary>
        public bool WeatherCurrentsEnabled = true;
        /// <summary>Most a running storm multiplies the current by (1..4; 1 = no surge). Undertow's value is 1.6.</summary>
        public float StormSurgeMultiplier = 1.6f;

        // --- Flotsam & Driftage ---
        // PREVIEW ONLY: the web studio previews flotsam, the game does not spawn any. Kept so exports round-trip.
        public bool FlotsamEnabled = true;
        public float FlotsamDensity = 0.5f;

        // --- Polar Exclusion (Convert Poles to Open Ocean) ---
        // WORLD-CREATION SETTINGS. They are snapshotted once per world into oceans_worldgen.json when the world is first loaded;
        // changing them here later does not touch an existing world.
        public bool RemoveAshlands = false;
        public bool RemoveDeepNorth = false;
        /// <summary>
        /// World-creation setting too (0.11.2, opt-in, off by default): a NEW world's calm Deep North sea follows its cold map, or its painted Deep North, instead of the game's circle
        /// (oceans_worldgen.json <c>DeepNorthCalmSea</c>, <see cref="CalmSea"/>). The water shader still draws the waves by the game's circle: see the caveat there. Written only when on.
        /// </summary>
        public bool DeepNorthCalmSeaFollowsMaps = false;
        public bool ShouldSerializeDeepNorthCalmSeaFollowsMaps() => DeepNorthCalmSeaFollowsMaps;

        // --- Ashlands Boiling Seas ---
        /// <summary>The red "boiling" tint of Ashlands water. Off = the sea looks like normal ocean (hazard damage is separate).</summary>
        public bool AshlandsWaterEnabled = true;
        /// <summary>Off = swimmers (and other creatures) take no heat build-up in Ashlands water.</summary>
        public bool BoilingDamageSwimmers = true;
        /// <summary>Off = ships take no hull damage in Ashlands water.</summary>
        public bool BoilingDamageShips = true;
        /// <summary>Studio-only preview offset. Not used by the game (the boiling ring is vanilla's).</summary>
        public float BoilingOceanDistanceOffset = 0f;

        // --- Deep North Polar Seas ---
        /// <summary>Master switch for the Deep North extras (pack ice, swimmer hypothermia).</summary>
        public bool DeepNorthPolarEnabled = true;
        /// <summary>DEPRECATED, ignored. Deep North wave calm is computed on the GPU and cannot be changed from a mod.</summary>
        public float DeepNorthWaveCalmFactor = 0.85f;
        public bool DeepNorthPackIceEnabled = true;
        public float DeepNorthIceDensity = 0.6f;
        public float DeepNorthIceDriftSpeed = 0.2f;
        public bool DeepNorthIceHullDamage = true;
        public float DeepNorthIceDamageMultiplier = 1.5f;
        /// <summary>Swimming in Deep North water counts as "freezing" for vanilla's cold system (frost resistance, fire and shelter apply).</summary>
        public bool DeepNorthHypothermiaEnabled = true;
        /// <summary>DEPRECATED, ignored. Hypothermia uses vanilla's Freezing status effect and its damage.</summary>
        public float DeepNorthHypothermiaRate = 2.0f;

        // --- Authored currents (studio "CurrentStreams") ---
        public List<CurrentStream> CurrentStreams = new List<CurrentStream>();

        public static OceanConfig CreateDefault() => new OceanConfig();

        public string ToJson()
        {
            return BetterJson.ToJson(this, true);
        }

        /// <summary>Where the load summary goes (the offline tests replace it).</summary>
        public static Action<string> Warn = m => Debug.LogWarning(m);

        /// <summary>Parses and sanitises. Returns false (and keeps the caller's current config) when the JSON is malformed.</summary>
        public static bool TryParse(string? json, out OceanConfig config, out string? error)
        {
            if (BetterJson.TryDeserialize<OceanConfig>(json, out var parsed, out error) && parsed != null)
            {
                int clamped = parsed.Sanitize(out int dropped);
                if (clamped > 0 || dropped > 0)
                    Warn($"[BetterOceans] oceans.json: {clamped} value(s) clamped into their allowed range, {dropped} entr{(dropped == 1 ? "y" : "ies")} dropped (empty or invalid).");
                config = parsed;
                return true;
            }
            config = new OceanConfig();
            return false;
        }

        // Limits applied at load (a remote admin's upload is only checked for being finite, so every value is range-checked here).
        internal const float WorldLimit = 102000f;          // stream point x / z in metres from the world centre: the largest total radius world.json allows (100000 + 2000)
        internal const int MaxStreams = 64, MaxPointsPerStream = 512;
        internal const int MaxIdLength = 64, MaxNameLength = 128, MaxColorLength = 32;

        [ThreadStatic] private static int _clamped;

        public void Sanitize() => Sanitize(out _);

        /// <summary>Clamps every value to a sane range so a hand-edited file cannot fling ships or divide by zero; caps lists and strings.
        /// Returns how many values were changed; <paramref name="dropped"/> counts removed entries.</summary>
        public int Sanitize(out int dropped)
        {
            _clamped = 0;
            dropped = 0;
            MaxCurrentSpeed = Cl(MaxCurrentSpeed, 0.05f, 4f, 1.25f);
            TidePeriodSeconds = Cl(TidePeriodSeconds, 60f, 86400f, 1200f);
            TideAmplitude = Cl(TideAmplitude, 0f, 1f, 0.35f);
            CoastalStrength = Cl(CoastalStrength, 0f, 3f, 0.65f);
            SwimmerDriftFactor = Cl(SwimmerDriftFactor, 0f, 2f, 0.25f);
            ShipDriftFactor = Cl(ShipDriftFactor, 0f, 3f, 0.85f);
            StormSurgeMultiplier = Cl(StormSurgeMultiplier, 1f, 4f, 1.6f);
            FlotsamDensity = Cl(FlotsamDensity, 0f, 1f, 0.5f);
            BoilingOceanDistanceOffset = Cl(BoilingOceanDistanceOffset, -2000f, 2000f, 0f);
            DeepNorthWaveCalmFactor = Cl(DeepNorthWaveCalmFactor, 0f, 1f, 0.85f);
            DeepNorthIceDensity = Cl(DeepNorthIceDensity, 0f, 1f, 0.6f);
            DeepNorthIceDriftSpeed = Cl(DeepNorthIceDriftSpeed, 0f, 2f, 0.2f);
            DeepNorthIceDamageMultiplier = Cl(DeepNorthIceDamageMultiplier, 0f, 5f, 1.5f);
            DeepNorthHypothermiaRate = Cl(DeepNorthHypothermiaRate, 0f, 10f, 2f);

            if (CurrentStreams == null) CurrentStreams = new List<CurrentStream>();
            for (int i = CurrentStreams.Count - 1; i >= 0; i--)
            {
                var s = CurrentStreams[i];
                if (s == null) { CurrentStreams.RemoveAt(i); dropped++; continue; }
                s.id = Str(s.id, MaxIdLength);
                s.name = Str(s.name, MaxNameLength);
                s.color = Str(s.color, MaxColorLength);
                s.speed = Cl(s.speed, 0f, 40f, 12f);
                s.width = Cl(s.width, 50f, 5000f, 950f);
                if (s.points == null) s.points = new List<StreamPoint>();
                for (int p = s.points.Count - 1; p >= 0; p--)
                {
                    var pt = s.points[p];
                    if (pt == null || !Finite(pt.x) || !Finite(pt.z)) { s.points.RemoveAt(p); dropped++; continue; }
                    pt.x = Cl(pt.x, -WorldLimit, WorldLimit, 0f);
                    pt.z = Cl(pt.z, -WorldLimit, WorldLimit, 0f);
                }
                if (s.points.Count > MaxPointsPerStream) { dropped += s.points.Count - MaxPointsPerStream; s.points.RemoveRange(MaxPointsPerStream, s.points.Count - MaxPointsPerStream); }
            }
            if (CurrentStreams.Count > MaxStreams) { dropped += CurrentStreams.Count - MaxStreams; CurrentStreams.RemoveRange(MaxStreams, CurrentStreams.Count - MaxStreams); }
            return _clamped;
        }

        private static string Str(string? v, int max)
        {
            if (v == null) return "";
            if (v.Length <= max) return v;
            _clamped++;
            return v.Substring(0, max);
        }

        private static bool Finite(float v) => !(float.IsNaN(v) || float.IsInfinity(v));

        private static float Cl(float v, float lo, float hi, float fallback)
        {
            float r = !Finite(v) ? fallback : (v < lo ? lo : (v > hi ? hi : v));
            if (!(r == v)) _clamped++;
            return r;
        }
    }
}
