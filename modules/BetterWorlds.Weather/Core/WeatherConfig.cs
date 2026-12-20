using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Weather.Core
{
    /// <summary>Waypoint of an authored weather pattern (world X/Z in metres).</summary>
    [Serializable]
    public class WeatherPoint
    {
        public float x;
        public float z;
    }

    /// <summary>
    /// A weather front / jet stream track, exactly the shape the weather radar studio exports:
    /// <c>{ id, name, type, speed, width, points: [ { x, z } ] }</c>. <c>type</c> is a Valheim environment name
    /// (e.g. <c>ThunderStorm</c>, <c>Ashlands_CinderRain</c>; the legacy <c>CinderRain</c> is accepted). Within <c>width</c> metres of the track the
    /// environment is forced and the wind blows along the track (first point to last) at a strength derived from <c>speed</c> (m/s, studio 4..40).
    /// </summary>
    [Serializable]
    public class WeatherPatternDef
    {
        public string id = "";
        public string name = "";
        public string type = "";
        public float speed = 18f;
        public float width = 1100f;
        public List<WeatherPoint> points = new List<WeatherPoint>();
    }

    /// <summary>
    /// A storm cell, studio shape <c>{ id, name, x, z, vx, vz, radius, type }</c>. (x, z) is where the cell is at world time 0, (vx, vz) its velocity
    /// in m/s; its position at any moment is a pure function of the ZNet clock, so every player sees the same cell.
    /// <c>type</c>: storm (thunderstorm), gale (strong wind only), blizzard (snowstorm).
    /// </summary>
    [Serializable]
    public class SquallDef
    {
        public string id = "";
        public string name = "";
        public float x;
        public float z;
        public float vx;
        public float vz;
        public float radius = 1500f;
        public string type = "storm";
    }

    /// <summary>
    /// Devastating Storms: a vanilla random event (banner, timer, music and replication are the game's) that starts on a real-time schedule at a player in
    /// the wild. Ported from Ragnarok's Wrath 0.29.0 (Raven Iron), with the same event names (<c>ragnarokswrath_devastating_storm</c> and <c>..._dry</c>),
    /// settings and defaults, so a world moves between the two mods and Undertow's storm surge sees either. With Ragnarok's Wrath installed this whole
    /// object is ignored: it keeps the storms.
    /// </summary>
    [Serializable]
    public class StormEventsConfig
    {
        public const string ModeAuto = "auto", ModeOff = "off";

        /// <summary><c>auto</c>: storms run when Ragnarok's Wrath is NOT installed (and defer to it when it is). <c>off</c>: no storms from BetterWorlds.</summary>
        public string Mode = ModeAuto;
        /// <summary>Shortest real-world gap between storms, seconds (60 to 86400).</summary>
        public float MinIntervalSeconds = 3600f;
        /// <summary>Longest gap, seconds (120 to 172800): the chance climbs from zero at the minimum to certain here.</summary>
        public float MaxIntervalSeconds = 10800f;
        /// <summary>How long a storm lasts, game seconds (30 to 3600). It ends on schedule whether or not anyone is near.</summary>
        public float DurationSeconds = 300f;
        /// <summary>Radius of a storm's area, metres (32 to 1024). The banner and the rain check use the same distance.</summary>
        public float RangeMeters = 96f;
        /// <summary>A storm does not anchor within this many metres of anything player-built (0 to 64; 0 = anywhere).</summary>
        public float AvoidBaseMeters = 30f;
        /// <summary>Give the storm its own sky (through the event's forced environment). Off: the storm has the world's own weather.</summary>
        public bool ForceWeather = false;
        /// <summary>The sky of a wet storm, used only with <see cref="ForceWeather"/>.</summary>
        public string WetEnvironment = "ThunderStorm";
        /// <summary>The sky of a dry storm (dark and thundery, no rain), used only with <see cref="ForceWeather"/>.</summary>
        public string DryEnvironment = "Eikthyr";
        /// <summary>Chance, 0 to 1, that a storm rolls dry.</summary>
        public float DryChance = 0.5f;
        /// <summary>Tell everyone when a storm gathers and when it passes.</summary>
        public bool Announce = true;
    }

    /// <summary>
    /// Seasons: which season it is, as a value other parts read (BetterOceans rotates and strengthens the currents with it). Read from Ragnarok's Wrath,
    /// Seasonality or Seasons by shudnal when one of them is installed; otherwise BetterWorlds counts the days itself. No gameplay multipliers.
    /// </summary>
    [Serializable]
    public class SeasonsConfig
    {
        public const string ModeAuto = "auto", ModeOwn = "own", ModeOff = "off";

        /// <summary><c>auto</c>: read an installed season mod, else count days. <c>own</c>: always count days here (ignore the mods). <c>off</c>: no season (always Spring).</summary>
        public string Mode = ModeAuto;
        /// <summary>World days per season when BetterWorlds counts (1 to 120).</summary>
        public int LengthDays = 7;
        /// <summary>Tell everyone when the season turns (only when BetterWorlds counts the days; the season mods show their own).</summary>
        public bool Announce = true;
    }

    [Serializable]
    public class WeatherConfig
    {
        // Dynamic squall fronts
        public bool DynamicSquallsEnabled = true;
        /// <summary>Speed (m/s) of the procedural cells that are used when no <c>Squalls</c> are authored.</summary>
        public float SquallSpeed = 15.0f;
        /// <summary>With no authored <c>Squalls</c>: how many procedural cells there are (1 + 3 * StormFrequency, so 0.35 = 2 cells).</summary>
        public float StormFrequency = 0.35f;
        /// <summary>Radius (m) of the procedural cells.</summary>
        public float StormCellRadius = 2500.0f;

        // Wind manipulation
        /// <summary>Scales every wind strength (natural, squall, pattern, forced) before the game clamps it to 0.05..1.</summary>
        public float GlobalWindMultiplier = 1.0f;
        public float ForcedWindAngle = -1.0f; // -1 = natural, 0..360 = forced degrees
        public float ForcedWindIntensity = -1.0f; // -1 = natural, 0..1 = forced

        // Environment override
        public string ForcedWeatherName = ""; // empty = natural biome weather
        /// <summary>RESERVED: no effect. (It was meant to fix vanilla's Deep North camera-height check; that vanilla quirk is left alone.)</summary>
        public bool DeepNorthWeatherMapSync = true;

        // Skies and sea (this release)
        /// <summary>A storm, gale or blizzard cell wears the sky of the biome under it (snow over mountains, ash over the Ashlands, ...). Off: ThunderStorm, Rain, SnowStorm everywhere.</summary>
        public bool BiomeSkies = true;
        /// <summary>A storm cell raises the sea like a Devastating Storm does (read by BetterOceans through <c>WeatherApi</c>).</summary>
        public bool CellSurge = true;

        // Storm events and seasons (ported from Ragnarok's Wrath)
        public StormEventsConfig StormEvents = new StormEventsConfig();
        public SeasonsConfig Seasons = new SeasonsConfig();

        // Authored (studio) content
        public List<SquallDef> Squalls = new List<SquallDef>();
        public List<WeatherPatternDef> WeatherPatterns = new List<WeatherPatternDef>();

        public static WeatherConfig CreateDefault() => new WeatherConfig();

        public string ToJson()
        {
            return BetterJson.ToJson(this, true);
        }

        /// <summary>Parses and sanitises. Returns false when the JSON is malformed so the caller can keep its last good config.</summary>
        public static bool TryParse(string? json, out WeatherConfig config, out string? error)
        {
            if (BetterJson.TryDeserialize<WeatherConfig>(json, out var parsed, out error) && parsed != null)
            {
                int dropped;
                int clamped = parsed.Sanitize(out dropped);
                if (clamped > 0 || dropped > 0)
                    Warn($"[BetterWeather] weather.json: {clamped} value(s) clamped into their allowed range, {dropped} entr{(dropped == 1 ? "y" : "ies")} dropped (empty or invalid).");
                config = parsed;
                return true;
            }
            config = new WeatherConfig();
            return false;
        }

        /// <summary>Where the load summary goes (the offline tests replace it).</summary>
        public static Action<string> Warn = m => Debug.LogWarning(m);

        // Limits applied at load (uploads from remote admins are only checked for being finite, so every value is range-checked here).
        internal const float WorldLimit = 30000f;          // positions: metres from the world centre (the least, for a vanilla-sized world)

        /// <summary>
        /// How far from the world centre a position may be: 30000 m, or the world's total radius (world radius + edge) when that is larger, so a
        /// 100 km world can hold squalls and weather tracks anywhere in it.
        /// </summary>
        internal static float PositionLimit(float totalRadius) => Finite(totalRadius) && totalRadius > WorldLimit ? totalRadius : WorldLimit;
        internal const int MaxSqualls = 32, MaxPatterns = 32, MaxPatternPoints = 256;
        internal const int MaxIdLength = 64, MaxNameLength = 128, MaxTypeLength = 64;

        [ThreadStatic] private static int _clamped;   // static: never serialised

        public void Sanitize() => Sanitize(out _);

        /// <summary>Clamps every number, caps every list and string, drops unusable entries. Returns how many values were changed; <paramref name="dropped"/> counts removed entries.</summary>
        public int Sanitize(out int dropped)
        {
            _clamped = 0;
            dropped = 0;
            float limit = PositionLimit(WorldSize.Current.TotalRadius);      // read once: the loaded world's size (set before its files are read; vanilla's at the main menu)
            SquallSpeed = Cl(SquallSpeed, 0f, 60f, 15f);
            StormFrequency = Cl(StormFrequency, 0f, 1f, 0.35f);
            StormCellRadius = Cl(StormCellRadius, 300f, 6000f, 2500f);
            GlobalWindMultiplier = Cl(GlobalWindMultiplier, 0.1f, 3f, 1f);
            ForcedWindAngle = ForcedWindAngle < 0f || !Finite(ForcedWindAngle) ? -1f : Cl(ForcedWindAngle % 360f, 0f, 360f, 0f);
            ForcedWindIntensity = ForcedWindIntensity < 0f || !Finite(ForcedWindIntensity) ? -1f : Cl(ForcedWindIntensity, 0f, 1f, 0.5f);
            ForcedWeatherName = Str(ForcedWeatherName?.Trim(), MaxTypeLength);

            SanitizeStormEvents();
            SanitizeSeasons();

            if (Squalls == null) Squalls = new List<SquallDef>();
            for (int i = Squalls.Count - 1; i >= 0; i--)
            {
                var s = Squalls[i];
                if (s == null) { Squalls.RemoveAt(i); dropped++; continue; }
                s.id = Str(s.id, MaxIdLength);
                s.name = Str(s.name, MaxNameLength);
                s.x = Cl(s.x, -limit, limit, 0f);
                s.z = Cl(s.z, -limit, limit, 0f);
                s.vx = Cl(s.vx, -60f, 60f, 0f);
                s.vz = Cl(s.vz, -60f, 60f, 0f);
                s.radius = Cl(s.radius, 300f, 6000f, 1500f);
                s.type = string.IsNullOrEmpty(s.type) ? "storm" : Str(s.type, MaxTypeLength);
            }
            if (Squalls.Count > MaxSqualls) { dropped += Squalls.Count - MaxSqualls; Squalls.RemoveRange(MaxSqualls, Squalls.Count - MaxSqualls); }

            if (WeatherPatterns == null) WeatherPatterns = new List<WeatherPatternDef>();
            for (int i = WeatherPatterns.Count - 1; i >= 0; i--)
            {
                var p = WeatherPatterns[i];
                if (p == null) { WeatherPatterns.RemoveAt(i); dropped++; continue; }
                p.id = Str(p.id, MaxIdLength);
                p.name = Str(p.name, MaxNameLength);
                p.type = Str(p.type, MaxTypeLength);
                p.speed = Cl(p.speed, 0f, 60f, 18f);
                p.width = Cl(p.width, 100f, 6000f, 1100f);
                if (p.points == null) p.points = new List<WeatherPoint>();
                for (int k = p.points.Count - 1; k >= 0; k--)
                {
                    var pt = p.points[k];
                    if (pt == null || !Finite(pt.x) || !Finite(pt.z)) { p.points.RemoveAt(k); dropped++; continue; }
                    pt.x = Cl(pt.x, -limit, limit, 0f);
                    pt.z = Cl(pt.z, -limit, limit, 0f);
                }
                if (p.points.Count > MaxPatternPoints) { dropped += p.points.Count - MaxPatternPoints; p.points.RemoveRange(MaxPatternPoints, p.points.Count - MaxPatternPoints); }
                // a track needs a direction: first point to last
                if (p.points.Count < 2) { WeatherPatterns.RemoveAt(i); dropped++; }
            }
            if (WeatherPatterns.Count > MaxPatterns) { dropped += WeatherPatterns.Count - MaxPatterns; WeatherPatterns.RemoveRange(MaxPatterns, WeatherPatterns.Count - MaxPatterns); }
            return _clamped;
        }


        private void SanitizeStormEvents()
        {
            if (StormEvents == null) { StormEvents = new StormEventsConfig(); }
            var e = StormEvents;
            e.Mode = Mode(e.Mode, StormEventsConfig.ModeAuto, StormEventsConfig.ModeAuto, StormEventsConfig.ModeOff);
            e.MinIntervalSeconds = Cl(e.MinIntervalSeconds, 60f, 86400f, 3600f);
            e.MaxIntervalSeconds = Cl(e.MaxIntervalSeconds, 120f, 172800f, 10800f);
            e.DurationSeconds = Cl(e.DurationSeconds, 30f, 3600f, 300f);
            e.RangeMeters = Cl(e.RangeMeters, 32f, 1024f, 96f);
            e.AvoidBaseMeters = Cl(e.AvoidBaseMeters, 0f, 64f, 30f);
            e.DryChance = Cl(e.DryChance, 0f, 1f, 0.5f);
            e.WetEnvironment = Str(e.WetEnvironment?.Trim(), MaxTypeLength);
            e.DryEnvironment = Str(e.DryEnvironment?.Trim(), MaxTypeLength);
        }

        private void SanitizeSeasons()
        {
            if (Seasons == null) { Seasons = new SeasonsConfig(); }
            var e = Seasons;
            e.Mode = Mode(e.Mode, SeasonsConfig.ModeAuto, SeasonsConfig.ModeAuto, SeasonsConfig.ModeOwn, SeasonsConfig.ModeOff);
            int len = e.LengthDays < SeasonClock.MinLengthDays ? SeasonClock.MinLengthDays : (e.LengthDays > SeasonClock.MaxLengthDays ? SeasonClock.MaxLengthDays : e.LengthDays);
            if (len != e.LengthDays) { _clamped++; e.LengthDays = len; }
        }

        /// <summary>A mode word: trimmed and lower-cased; anything that is not one of the allowed words becomes the default (and counts as a changed value).</summary>
        private static string Mode(string? v, string fallback, params string[] allowed)
        {
            string t = (v ?? "").Trim().ToLowerInvariant();
            foreach (string a in allowed) if (t == a) { if (!string.Equals(v, t, StringComparison.Ordinal)) _clamped++; return t; }
            _clamped++;
            return fallback;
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
