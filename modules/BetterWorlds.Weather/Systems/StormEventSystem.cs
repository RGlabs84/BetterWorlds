// Ported from Ragnarok's Wrath 0.29.0 (Raven Iron: NomadicWar and Wubarrk), with permission. (WeatherSystem: the Devastating Storm's scheduler, registration, liveness and announcements; its plague / war / burden / lightning consumers are not carried over.)
using System;
using System.Collections.Generic;
using BetterWorlds.Weather.Bridges;
using BetterWorlds.Weather.Core;
using UnityEngine;

namespace BetterWorlds.Weather.Systems
{
    /// <summary>
    /// Devastating Storms: real vanilla events. A <c>RandomEvent</c> is appended to <c>RandEventSystem.m_events</c> and started by name, so it inherits the game's
    /// banner, timer, music and network replication, none of which would be right if reimplemented. What this adds is when it fires and where.
    ///
    /// WHO RUNS IT. When Ragnarok's Wrath is installed it keeps its storms: this system registers nothing, schedules nothing and says so once in the log.
    /// Otherwise (and with <c>StormEvents.Mode</c> not "off") the machine that runs the world (<c>ZNet.IsServer()</c>: dedicated, listen host, single player)
    /// schedules them; every other machine only registers the two events, because vanilla replicates the active event BY NAME and each machine resolves the
    /// name in its own list: a client that lacks the name sees no storm while everyone else has one.
    ///
    /// THE EVENT NAMES ARE RAGNAROK'S WRATH'S (<c>ragnarokswrath_devastating_storm</c> and <c>..._dry</c>), on purpose: Undertow raises the sea for events with
    /// that prefix, and a world moves between the two mods with a storm in flight (vanilla saves the active event by name).
    ///
    /// Hard-won rules kept from the original, each of which cost a bug there: the storm's clock keeps running when nobody is inside (see
    /// <see cref="StormArea.ClockPausesWithNobodyInside"/>); a storm holds, with its accrual intact, while another event owns the single event slot; the
    /// anchor is a player in the wild, not one behind their own walls; the interval clock only runs while somebody is online.
    /// </summary>
    internal static class StormEventSystem
    {
        /// <summary>Seconds between scheduler ticks (Ragnarok's Wrath's WeatherIntervalSeconds, 5).</summary>
        public const float TickIntervalSeconds = 5f;

        /// <summary>
        /// The most real time one tick may credit. A debugger stop or a machine that slept would otherwise arrive as one huge step and start the next
        /// storm at once. Ragnarok's Wrath has no such cap; four missed ticks is plenty of slack for a hitch.
        /// </summary>
        public const float MaxCreditSeconds = 20f;

        // ---- storm state (read from the game's own current event) -----------------------------------

        public static bool Active { get; private set; }
        public static bool Dry { get; private set; }
        public static Vector3 Centre { get; private set; }
        public static float Range { get; private set; }

        // ---- scheduler state --------------------------------------------------------------------------

        private static readonly System.Random Rng = new System.Random();
        private static readonly List<ZDO> SectorScratch = new List<ZDO>(256);
        private static readonly List<ZDO> WildCandidates = new List<ZDO>(8);

        private static float sinceStormEnded;
        private static float lastTick;
        private static bool holdAtHomesteadLogged, holdForeignLogged, missingEventLogged, deferLogged;
        private static Vector3 wildCentre;

        /// <summary>Makes an empty event. A seam for the offline tests only: the game's <c>RandomEvent</c> builds an <c>AnimationCurve</c>, which needs the engine.</summary>
        internal static Func<RandomEvent> NewEvent = () => new RandomEvent();

        private static RandomEvent? wetTemplate, dryTemplate;
        private static bool wetOwned, dryOwned;
        private static bool templatesDirty;

        /// <summary>Ragnarok's Wrath is running, so it owns the storms and BetterWorlds only reads them.</summary>
        public static bool Deferred => RagnarokBridge.Running;

        /// <summary>Who schedules storms here: "RagnaroksWrath", "BetterWorlds" or "none" (BetterWorlds' storms are off).</summary>
        public static string Owner =>
            RagnarokBridge.Running ? "RagnaroksWrath"
            : WeatherState.Config.StormEvents.Mode == StormEventsConfig.ModeOff ? "none" : "BetterWorlds";

        /// <summary>The world is closing (or this is the menu): forget everything of it, the registered events included (the game's event system goes with the scene).</summary>
        public static void Reset()
        {
            ResetScheduler();
            wetTemplate = dryTemplate = null;
            wetOwned = dryOwned = false;
        }

        /// <summary>
        /// A world's settings were just loaded: start the scheduler from nothing, but KEEP the events already registered. The game builds its event system
        /// (and runs the prefix that registers ours) when the scene loads, which is BEFORE the world's files are read, so those events were registered with
        /// whatever settings were in force then and must be brought up to date, not forgotten.
        /// </summary>
        public static void ResetScheduler()
        {
            Active = false;
            Dry = false;
            Centre = Vector3.zero;
            Range = 0f;
            sinceStormEnded = 0f;
            lastTick = 0f;
            holdAtHomesteadLogged = holdForeignLogged = missingEventLogged = false;
            templatesDirty = true;
        }

        /// <summary>The settings changed: the registered events take the new range, duration and sky for the storms that start from now.</summary>
        public static void OnConfigChanged() => templatesDirty = true;

        // ---- registration ---------------------------------------------------------------------------

        /// <summary>
        /// Appends the two storm events to the vanilla list. Called from a prefix on <c>RandEventSystem.Awake</c> (which only assigns the instance and never
        /// touches the list, so the serialized events are already there). Idempotent: Awake runs once per world load and a second copy would let vanilla
        /// pick either. Never throws: a world that loads without the storm is a world missing one event, and must never be a world that fails to load.
        /// </summary>
        public static void RegisterEvents(RandEventSystem system)
        {
            if (system == null) return;
            try
            {
                if (RagnarokBridge.Running)
                {
                    LogDeferOnce();
                    return;
                }
                // BOTH events, always, on every machine, even when the storms are off here or the sky is not forced: the active event is replicated by name.
                Register(system, StormLook.WetEventName, wet: true);
                Register(system, StormLook.DryEventName, wet: false);
            }
            catch (Exception ex)
            {
                WeatherLog.Error($"[BetterWeather] Could not register the storm events: {ex}");
            }
        }

        private static void Register(RandEventSystem system, string name, bool wet)
        {
            RandomEvent? existing = FindEvent(system, name);
            if (existing != null)
            {
                // Ours from an earlier call on the same list (Awake ran twice): keep owning it, so settings changes still reach it.
                if (wet ? wetOwned && ReferenceEquals(wetTemplate, existing) : dryOwned && ReferenceEquals(dryTemplate, existing)) return;
                // Somebody else's event of that name: never edit one we did not make.
                if (wet) { wetTemplate = existing; wetOwned = false; } else { dryTemplate = existing; dryOwned = false; }
                return;
            }

            RandomEvent storm = NewEvent();
            storm.m_name = name;
            storm.m_enabled = true;
            // We schedule storms ourselves, so vanilla's roll must not also pick this: two schedulers for one event would double the rate.
            storm.m_random = false;
            // A storm is weather, not a raid: it reaches wilderness, not only bases.
            storm.m_nearBaseOnly = false;
            // OFF, deliberately. With it on, vanilla adds no time to the storm while nobody is inside it, so a storm everyone left never ended.
            storm.m_pauseIfNoPlayerInArea = StormArea.ClockPausesWithNobodyInside;
            storm.m_biome = (Heightmap.Biome)(-1);      // every biome
            // Plain text, not "$tokens": no localisation is registered and vanilla renders an unknown token as visible garbage in the banner.
            storm.m_startMessage = "A devastating storm rages";
            storm.m_endMessage = "The storm passes";
            storm.m_forceEnvironment = "";
            ApplySettings(storm, wet);
            system.m_events.Add(storm);
            if (wet) { wetTemplate = storm; wetOwned = true; } else { dryTemplate = storm; dryOwned = true; }

            StormEventsConfig c = WeatherState.Config.StormEvents;
            WeatherLog.Info($"[BetterWeather] Registered storm event '{name}' ({(wet ? "wet" : "dry")} look, duration {storm.m_duration:F0}s, range {storm.m_eventRange:F0}m, " +
                      $"sky '{storm.m_forceEnvironment}', mode {c.Mode}).");
        }

        private static RandomEvent? FindEvent(RandEventSystem system, string name)
        {
            List<RandomEvent>? list = system.m_events;
            if (list == null) return null;
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && list[i].m_name == name) return list[i];
            return null;
        }

        /// <summary>The numbers a storm event takes from the settings. A forced sky name the game does not have stays empty (and is tried again later).</summary>
        private static void ApplySettings(RandomEvent ev, bool wet)
        {
            StormEventsConfig c = WeatherState.Config.StormEvents;
            ev.m_duration = c.DurationSeconds;
            ev.m_eventRange = c.RangeMeters;
            string sky = "";
            if (c.ForceWeather)
            {
                string configured = wet ? c.WetEnvironment : c.DryEnvironment;
                if (!string.IsNullOrWhiteSpace(configured))
                {
                    sky = BiomeClimateEngine.Resolve(configured) ?? "";
                    if (sky.Length == 0) templatesDirty = true;      // EnvMan may not be up yet: ask again next tick (an unknown name warns once and stays empty)
                }
            }
            ev.m_forceEnvironment = sky;
        }

        internal static void RefreshTemplates()
        {
            templatesDirty = false;
            if (wetTemplate != null && wetOwned) ApplySettings(wetTemplate, wet: true);
            if (dryTemplate != null && dryOwned) ApplySettings(dryTemplate, wet: false);
        }

        // ---- the tick ---------------------------------------------------------------------------------

        /// <summary>Call every frame with <c>Time.realtimeSinceStartup</c>; it works every <see cref="TickIntervalSeconds"/>.</summary>
        public static void Tick(float realtimeNow)
        {
            if (lastTick > 0f && realtimeNow - lastTick < TickIntervalSeconds) return;
            float delta = lastTick <= 0f ? TickIntervalSeconds : Math.Min(MaxCreditSeconds, realtimeNow - lastTick);
            lastTick = realtimeNow;

            try
            {
                if (templatesDirty) RefreshTemplates();
                if (RagnarokBridge.Running) { LogDeferOnce(); return; }

                ZNet? znet = ZNet.instance;
                if (znet == null || !znet.IsServer()) return;       // only the machine that runs the world schedules (and reports) storms

                StormEventsConfig cfg = WeatherState.Config.StormEvents;

                bool wasActive = Active;
                RefreshStormState();
                if (Active != wasActive) ReportTransition(cfg);

                if (cfg.Mode == StormEventsConfig.ModeOff) return;

                var players = new List<ZDO>(4);
                CollectPlayers(znet, players);

                bool wildOn = cfg.AvoidBaseMeters > 0f;
                bool foreign = ForeignEventName() != null;
                if (!foreign) holdForeignLogged = false;
                float avoid = cfg.AvoidBaseMeters;
                StormStep step = StormSchedule.Decide(Active, players.Count, sinceStormEnded, delta, cfg.MinIntervalSeconds, cfg.MaxIntervalSeconds,
                    Rng.NextDouble(), foreign, wildOn, () => TryPickWildCentre(players, avoid, out wildCentre), out sinceStormEnded);

                switch (step)
                {
                    case StormStep.HoldForeignEvent:
                        if (!holdForeignLogged)
                        {
                            holdForeignLogged = true;
                            WeatherLog.Info($"[BetterWeather] A storm is due but another event is running ('{ForeignEventName()}'); it breaks when that event ends.");
                        }
                        break;
                    case StormStep.HoldAtHomestead:
                        if (!holdAtHomesteadLogged)
                        {
                            holdAtHomesteadLogged = true;
                            WeatherLog.Info("[BetterWeather] A storm is due but every player is at a homestead; it breaks when someone steps into the wild.");
                        }
                        break;
                    case StormStep.Start:
                        holdAtHomesteadLogged = false;
                        StartStorm(cfg, wildOn ? wildCentre : players[Rng.Next(players.Count)].GetPosition());
                        break;
                    case StormStep.Running:
                        holdAtHomesteadLogged = false;
                        break;
                }
            }
            catch (Exception ex)
            {
                WeatherLog.Error($"[BetterWeather] The storm scheduler failed this tick: {ex}");
            }
        }

        /// <summary>Starts a storm at a position now, whatever the schedule says (the studio's "start a storm" button). Only on the machine that runs the world.</summary>
        public static bool StartNow(Vector3 centre, out string message)
        {
            message = "";
            if (RagnarokBridge.Running) { message = "Ragnarok's Wrath is installed and owns the storms."; return false; }
            ZNet? znet = ZNet.instance;
            if (znet == null || !znet.IsServer()) { message = "Only the host starts a storm."; return false; }
            if (ForeignEventName() != null) { message = "Another event is running; its slot is not free."; return false; }
            bool ok = StartStorm(WeatherState.Config.StormEvents, centre);
            message = ok ? "A storm gathers." : "The storm could not start (see the log).";
            return ok;
        }

        // ---- starting and reporting ---------------------------------------------------------------

        private static bool StartStorm(StormEventsConfig cfg, Vector3 centre)
        {
            RandEventSystem? system = RandEventSystem.instance;
            if (system == null) return false;

            // THE ROLL, exactly here: once per storm, on the authority, before the event is named. Everything downstream (the clients' skies, liveness,
            // the rain check) follows from the NAME, because that is the only thing vanilla replicates.
            string eventName = StormLook.Roll(Rng.NextDouble(), cfg.DryChance);
            bool dry = StormLook.IsDry(eventName);

            // GetEvent returns null for a name the list lacks, and SetRandomEvent(null) would end whatever runs, start nothing, and still let us announce.
            if (!system.HaveEvent(eventName))
            {
                if (!missingEventLogged)
                {
                    missingEventLogged = true;
                    WeatherLog.Error($"[BetterWeather] Storm event '{eventName}' is not in RandEventSystem's list (registration failed, or another mod rebuilt the list); no storm will start.");
                }
                return false;
            }
            missingEventLogged = false;

            try
            {
                system.SetRandomEventByName(eventName, centre);
            }
            catch (Exception ex)
            {
                WeatherLog.Error($"[BetterWeather] Could not start the storm: {ex.Message}");
                return false;
            }

            sinceStormEnded = 0f;
            if (cfg.Announce) Announcer.ToEveryone("A devastating storm gathers.");

            WeatherLog.Info(cfg.ForceWeather
                ? $"[BetterWeather] Storm started at ({centre.x:F0}, {centre.z:F0}): rolled {(dry ? "DRY" : "WET")} (dry chance {cfg.DryChance:F2}), sky '{(dry ? cfg.DryEnvironment : cfg.WetEnvironment)}'."
                : $"[BetterWeather] Storm started at ({centre.x:F0}, {centre.z:F0}): rolled {(dry ? "dry" : "wet")}, but ForceWeather is off, so the sky is the world's own and the roll changes nothing visible.");

            // Report the beginning now, so the end is always a transition this system sees, however short the storm.
            bool wasActive = Active;
            RefreshStormState();
            if (Active != wasActive) ReportTransition(cfg);
            return true;
        }

        private static void ReportTransition(StormEventsConfig cfg)
        {
            WeatherLog.Info($"[BetterWeather] Storm {(Active ? "began" : "ended")}{(Active ? $" at ({Centre.x:F0}, {Centre.z:F0}), range {Range:F0} m, {(Dry ? "dry" : "wet")} look" : "")}.");
            if (!Active && cfg.Announce) Announcer.ToEveryone("The storm passes.");
        }

        /// <summary>Whether one of our storms is the game's current event. Read from vanilla itself, never from a timer of our own: vanilla may end it, and a second clock would keep insisting it lived.</summary>
        private static void RefreshStormState()
        {
            RandEventSystem? system = RandEventSystem.instance;
            if (system == null) { Active = false; return; }
            try
            {
                RandomEvent? current = system.GetCurrentRandomEvent();
                if (current == null || !StormLook.IsStorm(current.m_name)) { Active = false; return; }
                Active = true;
                Dry = StormLook.IsDry(current.m_name);
                Centre = current.m_pos;
                Range = current.m_eventRange;
            }
            catch (Exception ex)
            {
                WeatherLog.Warn($"[BetterWeather] Could not read the current event: {ex.Message}");
                Active = false;
            }
        }

        /// <summary>The name of a running event that is not one of our storms, or null when the slot is free (or holds our own storm).</summary>
        private static string? ForeignEventName()
        {
            try
            {
                RandEventSystem? system = RandEventSystem.instance;
                if (system == null) return null;     // Unity null: never use ?. on a UnityEngine.Object
                RandomEvent? current = system.GetCurrentRandomEvent();
                if (current == null || StormLook.IsStorm(current.m_name)) return null;
                return current.m_name ?? "";
            }
            catch (Exception ex)
            {
                WeatherLog.Warn($"[BetterWeather] Could not read the current event: {ex.Message}");
                return null;
            }
        }

        // ---- where a storm goes -------------------------------------------------------------------

        /// <summary>Somewhere a player actually is: the characters' ZDOs rather than Player instances (a dedicated server instantiates nothing where players are).</summary>
        private static void CollectPlayers(ZNet znet, List<ZDO> into)
        {
            List<ZDO>? characters = znet.GetAllCharacterZDOS();
            if (characters == null) return;
            for (int i = 0; i < characters.Count; i++)
            {
                ZDO zdo = characters[i];
                if (zdo != null && zdo.IsValid()) into.Add(zdo);
            }
        }

        /// <summary>
        /// A storm anchor out in the WILD: a random online player farther than <paramref name="radius"/> from anything player-built. False when everyone
        /// online is at a homestead, so the caller holds the storm rather than announcing one that has nothing to threaten. The scan fails open.
        /// </summary>
        private static bool TryPickWildCentre(List<ZDO> players, float radius, out Vector3 centre)
        {
            centre = Vector3.zero;
            try
            {
                WildCandidates.Clear();
                for (int i = 0; i < players.Count; i++)
                {
                    if (Homestead.IsNearPlayerBuilt(players[i].GetPosition(), radius, SectorScratch, resultWhenUncheckable: false)) continue;
                    WildCandidates.Add(players[i]);
                }
                if (WildCandidates.Count == 0) return false;
                centre = WildCandidates[Rng.Next(WildCandidates.Count)].GetPosition();
                return true;
            }
            catch (Exception ex)
            {
                WeatherLog.Warn($"[BetterWeather] The wild-centre pick failed: {ex.Message}");
                return false;
            }
        }

        private static void LogDeferOnce()
        {
            if (deferLogged) return;
            deferLogged = true;
            WeatherLog.Info($"[BetterWeather] Ragnarok's Wrath {RagnarokBridge.Version} is installed: it owns the Devastating Storms, so BetterWorlds registers and schedules none. " +
                      "Storm cells, weather tracks, forced weather and wind are unaffected; the sea surge and the rain check read its storm.");
        }

        /// <summary>One line for the studio tab: what the storms are doing.</summary>
        public static string Status()
        {
            if (RagnarokBridge.Running) return "Deferred to Ragnarok's Wrath (it owns the storms).";
            StormEventsConfig c = WeatherState.Config.StormEvents;
            if (c.Mode == StormEventsConfig.ModeOff) return "Off (StormEvents.Mode is off).";
            ZNet? znet = ZNet.instance;
            if (znet == null) return "Not in a world.";
            if (!znet.IsServer()) return Active ? "A storm is running (the host schedules them)." : "The host schedules the storms.";
            if (Active) return $"A {(Dry ? "dry" : "wet")} storm is running at ({Centre.x:F0}, {Centre.z:F0}).";
            if (ForeignEventName() is string other) return $"Due soon but held: another event is running ('{other}').";
            float min = c.MinIntervalSeconds, max = c.MaxIntervalSeconds;
            if (sinceStormEnded < min) return $"Next storm possible in {(min - sinceStormEnded) / 60f:F0} min, certain by {(Math.Max(min + 1f, max) - sinceStormEnded) / 60f:F0} min (clock runs while someone is online).";
            return $"A storm can start any moment ({StormSchedule.Progress(sinceStormEnded, min, max) * 100f:F0}% per tick).";
        }
    }
}
