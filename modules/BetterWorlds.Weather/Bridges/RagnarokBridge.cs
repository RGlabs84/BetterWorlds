using System;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BetterWorlds.Weather.Core;
using UnityEngine;

namespace BetterWorlds.Weather.Bridges
{
    /// <summary>
    /// Ragnarok's Wrath (Raven Iron), read from outside: whether it is running, whether its weather and season systems are switched on, and its season.
    /// Written fresh against its public surface, by reflection, so BetterWorlds never references its DLL and loads happily with or without it.
    /// Surfaces (0.29.0): the plugin id <c>com.raveniron.ragnarokswrath</c>; static <c>ConfigEntry&lt;bool&gt;</c> fields <c>ModConfig.EnableWeather</c> and
    /// <c>ModConfig.EnableSeason</c> in <c>RavenIron.RagnaroksWrath.Config</c>; the static properties <c>SeasonSystem.Current</c> (enum Spring=0 .. Winter=3) and
    /// <c>SeasonSystem.Source</c> (enum OwnClock=0, Seasonality=1, ShudnalSeasons=2, Server=3) in <c>RavenIron.RagnaroksWrath.Systems.World</c>.
    /// A surface that has moved is named once in the log and the bridge then behaves as "unknown" (retried every half minute, never latched).
    /// </summary>
    internal static class RagnarokBridge
    {
        public const string PluginGuid = "com.raveniron.ragnarokswrath";
        private const string ModConfigType = "RavenIron.RagnaroksWrath.Config.ModConfig";
        private const string SeasonSystemType = "RavenIron.RagnaroksWrath.Systems.World.SeasonSystem";
        private const int SourceServer = 3;

        private static FieldInfo? enableWeather, enableSeason;
        private static PropertyInfo? seasonCurrent, seasonSource;
        private static bool resolved;
        private static float nextAttempt;
        private static string? loggedProblem;

        /// <summary>For the offline tests only: answers "is it running" instead of the plugin list.</summary>
        internal static Func<bool>? RunningProbe = null;

        /// <summary>Ragnarok's Wrath is loaded and running in this game.</summary>
        public static bool Running
        {
            get
            {
                if (RunningProbe != null) return RunningProbe();
                try { return Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info) && info != null && info.Instance != null; }
                catch { return false; }
            }
        }

        /// <summary>Its version, or "" when it is not running.</summary>
        public static string Version
        {
            get
            {
                try { return Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info) && info?.Metadata != null ? info.Metadata.Version.ToString() : ""; }
                catch { return ""; }
            }
        }

        /// <summary>Its <c>EnableWeather</c> setting (storms on). True when it cannot be read: it is on by default.</summary>
        public static bool WeatherSwitchedOn => ReadSwitch(() => enableWeather);

        /// <summary>Its <c>EnableSeason</c> setting (its season system on). True when it cannot be read: it is on by default.</summary>
        public static bool SeasonSwitchedOn => ReadSwitch(() => enableSeason);

        /// <summary>
        /// Its season, 0 to 3. <paramref name="ready"/> says whether the value is a real one: on the machine that runs the world it is Ragnarok's Wrath's own
        /// clock; on a pure client it only counts once the server has told it (its <c>Source</c> is Server), until then the value is its default Spring.
        /// </summary>
        public static bool TryReadSeason(bool isAuthority, out int season, out bool ready)
        {
            season = 0;
            ready = false;
            if (!Running || !Resolve() || seasonCurrent == null) return false;
            try
            {
                object? value = seasonCurrent.GetValue(null);
                if (value == null) return false;
                season = Convert.ToInt32(value);
                if (season < 0 || season > 3) { Problem($"its season {season} is outside 0 to 3 (the enum grew)"); return false; }
                ready = true;
                if (!isAuthority && seasonSource != null)
                {
                    object? source = seasonSource.GetValue(null);
                    ready = source != null && Convert.ToInt32(source) == SourceServer;
                }
                return true;
            }
            catch (Exception ex)
            {
                Problem("its season could not be read: " + ex.Message);
                return false;
            }
        }

        private static bool ReadSwitch(Func<FieldInfo?> field)
        {
            if (!Running || !Resolve()) return true;
            try
            {
                FieldInfo? f = field();
                if (f == null) return true;
                return !(f.GetValue(null) is ConfigEntryBase entry) || !(entry.BoxedValue is bool b) || b;
            }
            catch { return true; }
        }

        private static bool Resolve()
        {
            if (resolved) return true;
            if (Time.realtimeSinceStartup < nextAttempt) return false;
            nextAttempt = Time.realtimeSinceStartup + 30f;
            try
            {
                if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info) || info?.Instance == null) return false;
                return ResolveFrom(info.Instance.GetType().Assembly);
            }
            catch (Exception ex)
            {
                Problem("it could not be inspected: " + ex.Message);
                return false;
            }
        }

        /// <summary>Finds the surfaces in Ragnarok's Wrath's assembly. Separate so a test can point it at the real DLL.</summary>
        internal static bool ResolveFrom(Assembly asm)
        {
            Type? config = asm.GetType(ModConfigType);
            Type? season = asm.GetType(SeasonSystemType);
            if (config == null || season == null) { Problem("its ModConfig / SeasonSystem types were not found"); return false; }
            const BindingFlags pub = BindingFlags.Public | BindingFlags.Static;
            enableWeather = config.GetField("EnableWeather", pub);
            enableSeason = config.GetField("EnableSeason", pub);
            seasonCurrent = season.GetProperty("Current", pub);
            seasonSource = season.GetProperty("Source", pub);
            if (seasonCurrent == null) { Problem("SeasonSystem.Current was not found"); return false; }
            resolved = true;
            WeatherLog.Info($"[BetterWeather] Ragnarok's Wrath {Version}: its settings and season are readable.");
            return true;
        }

        /// <summary>For the offline tests: what was found.</summary>
        internal static string Describe() => $"EnableWeather={(enableWeather != null)}, EnableSeason={(enableSeason != null)}, Current={(seasonCurrent != null)}, Source={(seasonSource != null)}";

        private static void Problem(string what)
        {
            if (loggedProblem == what) return;
            loggedProblem = what;
            WeatherLog.Warn($"[BetterWeather] Ragnarok's Wrath is installed but {what}. Its season cannot be read; BetterWorlds will keep the last known value and retry.");
        }
    }
}
