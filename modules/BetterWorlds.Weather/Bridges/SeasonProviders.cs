// Ported from Ragnarok's Wrath 0.29.0 (Raven Iron: NomadicWar and Wubarrk), with permission. (SeasonSystem.ReadFromSeasonality / ReadFromShudnalSeasons; the Ragnarok's Wrath and own-clock providers are new.)
using System;
using System.Reflection;
using BepInEx.Bootstrap;
using BetterWorlds.Weather.Core;
using UnityEngine;

namespace BetterWorlds.Weather.Bridges
{
    /// <summary>Seasonality (RustyMods): publishes the season as vanilla global keys, which the game replicates to every client.</summary>
    internal sealed class SeasonalityProvider : ISeasonProvider
    {
        public const string PluginGuid = "RustyMods.Seasonality";
        private static readonly string[] Keys = { "season_spring", "season_summer", "season_fall", "season_winter" };

        public string Name => "Seasonality";

        public bool Available
        {
            get { try { return Chainloader.PluginInfos.ContainsKey(PluginGuid); } catch { return false; } }
        }

        /// <summary>False until Seasonality has written its first key (briefly, at world load): the chain then holds the last value.</summary>
        public bool TryRead(out int season)
        {
            season = 0;
            ZoneSystem? zs = ZoneSystem.instance;
            if (zs == null) return false;
            try
            {
                for (int i = 0; i < Keys.Length; i++)
                    if (zs.GetGlobalKeyExact(Keys[i])) { season = i; return true; }
            }
            catch (Exception ex)
            {
                WeatherLog.Warn($"[BetterWeather] Reading Seasonality's season keys failed: {ex.Message}");
            }
            return false;
        }
    }

    /// <summary>
    /// Seasons by shudnal: <c>Seasons.seasonState.GetCurrentSeason()</c>, read by reflection (public static field, public instance method; the enum is
    /// Spring=0 .. Winter=3, the same numbers as ours). Its global keys are off by default and their names are server settings, so keys are not a surface.
    /// A null <c>seasonState</c> is the quiet path (its mod has not initialised yet); a moved surface is named once in the log.
    /// </summary>
    internal sealed class ShudnalSeasonsProvider : ISeasonProvider
    {
        public const string PluginGuid = "shudnal.Seasons";
        private FieldInfo? stateField;
        private MethodInfo? getCurrentSeason;
        private string? loggedProblem;

        public string Name => "shudnal";

        public bool Available
        {
            get { try { return Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info) && info != null && info.Instance != null; } catch { return false; } }
        }

        public bool TryRead(out int season)
        {
            season = 0;
            try
            {
                if (getCurrentSeason == null && !ResolveFrom(Chainloader.PluginInfos[PluginGuid].Instance.GetType())) return false;
                object? state = stateField!.GetValue(null);
                if (state == null) return false;
                int raw = Convert.ToInt32(getCurrentSeason!.Invoke(state, null));
                if (raw < 0 || raw > 3) { Problem($"it returned season {raw} (its enum grew)"); return false; }
                season = raw;
                return true;
            }
            catch (Exception ex)
            {
                Problem("its season could not be read: " + ex.Message);
                return false;
            }
        }

        /// <summary>Finds <c>seasonState</c> and <c>GetCurrentSeason</c> from the plugin's type. Separate so a test can point it at the real DLL. Resolved as a pair, never half.</summary>
        internal bool ResolveFrom(Type pluginType)
        {
            FieldInfo? field = pluginType.GetField("seasonState", BindingFlags.Public | BindingFlags.Static);
            if (field == null) { Problem("Seasons.seasonState was not found"); return false; }
            MethodInfo? method = field.FieldType.GetMethod("GetCurrentSeason", BindingFlags.Public | BindingFlags.Instance);
            if (method == null) { Problem("SeasonState.GetCurrentSeason was not found"); return false; }
            stateField = field;
            getCurrentSeason = method;
            return true;
        }

        /// <summary>For the offline tests: the method found, and whether the enum it returns is Spring=0 .. Winter=3.</summary>
        internal MethodInfo? Resolved => getCurrentSeason;

        private void Problem(string what)
        {
            if (loggedProblem == what) return;
            loggedProblem = what;
            WeatherLog.Warn($"[BetterWeather] Seasons (shudnal) is installed but {what}; the season keeps its last value.");
        }
    }

    /// <summary>Ragnarok's Wrath's season clock, read (it already defers to Seasonality or shudnal itself when one of them is installed).</summary>
    internal sealed class RagnarokSeasonProvider : ISeasonProvider
    {
        public string Name => "RagnaroksWrath";

        /// <summary>Running, with its season system switched on: switched off it never ticks and would hold Spring forever.</summary>
        public bool Available => RagnarokBridge.Running && RagnarokBridge.SeasonSwitchedOn;

        public bool TryRead(out int season)
        {
            ZNet? znet = ZNet.instance;
            bool authority = znet != null && znet.IsServer();
            return RagnarokBridge.TryReadSeason(authority, out season, out bool ready) && ready;
        }
    }

    /// <summary>BetterWorlds' own clock: whole days of the replicated net time, divided into seasons of <c>Seasons.LengthDays</c>. Every machine gets the same answer with no message.</summary>
    internal sealed class OwnSeasonProvider : ISeasonProvider
    {
        private readonly Func<int> lengthDays;

        public OwnSeasonProvider(Func<int> lengthDays) => this.lengthDays = lengthDays;

        public string Name => "BetterWorlds";
        public bool Available => true;

        public bool TryRead(out int season)
        {
            season = 0;
            ZNet? znet = ZNet.instance;
            EnvMan? env = EnvMan.instance;
            if (znet == null || env == null) return false;
            season = SeasonClock.IndexForDay(SeasonClock.DayOf(znet.GetTimeSeconds(), env.m_dayLengthSec), lengthDays());
            return true;
        }
    }
}
