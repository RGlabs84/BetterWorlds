// Ported from Ragnarok's Wrath 0.29.0 (Raven Iron: NomadicWar and Wubarrk), with permission. (SeasonSystem's sources and own clock; its gameplay multipliers and its network message are not carried over.)
using System;
using System.Collections.Generic;
using BetterWorlds.Weather.Bridges;
using BetterWorlds.Weather.Core;
using UnityEngine;

namespace BetterWorlds.Weather.Systems
{
    /// <summary>
    /// Which season it is, as a read-only value for other parts (BetterOceans turns the currents with it). The chain, first one that is present wins:
    /// Seasonality, Seasons by shudnal, Ragnarok's Wrath (whose own clock already follows those two when they are there), and last BetterWorlds' own
    /// day count, which only runs when none of them is installed. There is no network message: every provider is, or becomes, the same value on every
    /// machine (global keys, the mods' own sync, or a pure function of the replicated net time).
    /// <c>Seasons.Mode</c> overrides the order: <c>own</c> always counts the days here, <c>off</c> reads nothing (Spring).
    /// No gameplay multipliers: BetterWorlds does not change fire, plague, cold or farming with the season.
    /// </summary>
    internal static class SeasonService
    {
        private const float RefreshSeconds = 1f;

        private static SeasonChain chain = new SeasonChain(Array.Empty<ISeasonProvider>());
        private static string builtFor = "";
        private static float nextRefresh;
        private static bool loggedFirst;

        public static int Index => chain.Index;
        public static string Source => chain.Source;
        public static bool Ready => chain.Ready;
        public static string Name => SeasonClock.NameOf(chain.Index);

        /// <summary>A new world: forget the value and build the chain again from the settings.</summary>
        public static void Reset()
        {
            chain = new SeasonChain(Array.Empty<ISeasonProvider>());
            builtFor = "";
            nextRefresh = 0f;
            loggedFirst = false;
        }

        /// <summary>The providers a setting gives, in order. Pure of game calls apart from asking which mods are present, so tests can follow it.</summary>
        internal static List<ISeasonProvider> ProvidersFor(SeasonsConfig cfg, bool ragnarokRunning, ISeasonProvider own, params ISeasonProvider[] readers)
        {
            var list = new List<ISeasonProvider>(5);
            switch (cfg.Mode)
            {
                case SeasonsConfig.ModeOff: break;
                case SeasonsConfig.ModeOwn: list.Add(own); break;
                default:
                    list.AddRange(readers);
                    if (!ragnarokRunning) list.Add(own);        // with Ragnarok's Wrath installed BetterWorlds never counts days of its own
                    break;
            }
            return list;
        }

        /// <summary>Call every frame; it works once a second.</summary>
        public static void Tick(float realtimeNow)
        {
            if (realtimeNow < nextRefresh) return;
            nextRefresh = realtimeNow + RefreshSeconds;
            try
            {
                SeasonsConfig cfg = WeatherState.Config.Seasons;
                bool rw = RagnarokBridge.Running;
                string signature = cfg.Mode + "|" + rw;
                if (signature != builtFor)
                {
                    builtFor = signature;
                    if (cfg.Mode == SeasonsConfig.ModeOwn && rw)
                        WeatherLog.Warn("[BetterWeather] Seasons.Mode is \"own\" while Ragnarok's Wrath is installed: BetterWorlds counts the days itself, so there are two season clocks (its gameplay season and this one). Use \"auto\" to read its season instead.");
                    chain = new SeasonChain(ProvidersFor(cfg, rw, new OwnSeasonProvider(() => WeatherState.Config.Seasons.LengthDays),
                        new SeasonalityProvider(), new ShudnalSeasonsProvider(), new RagnarokSeasonProvider()));
                    loggedFirst = false;
                }

                int before = chain.Index;
                bool changed = chain.Refresh();
                if (!loggedFirst && chain.Ready)
                {
                    loggedFirst = true;
                    WeatherLog.Info($"[BetterWeather] Season: {Name} (source: {chain.Source}).");
                }
                else if (!loggedFirst && chain.Source == "none" && cfg.Mode != SeasonsConfig.ModeOff)
                {
                    loggedFirst = true;
                    WeatherLog.Info("[BetterWeather] Season: no provider is active (Ragnarok's Wrath is running with its seasons switched off); the season stays Spring.");
                }

                if (changed)
                {
                    WeatherLog.Info($"[BetterWeather] Season: {SeasonClock.NameOf(before)} -> {Name} (source: {chain.Source}).");
                    ZNet? znet = ZNet.instance;
                    // Only the machine that runs the world speaks, and only for its own clock: the season mods already tell their players.
                    if (cfg.Announce && chain.Source == "BetterWorlds" && znet != null && znet.IsServer())
                        Announcer.ToEveryone(SeasonClock.AnnouncementFor(chain.Index));
                }
            }
            catch (Exception ex)
            {
                WeatherLog.Warn($"[BetterWeather] Season refresh failed: {ex.Message}");
            }
        }
    }
}
