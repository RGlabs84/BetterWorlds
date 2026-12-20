// Ported from Ragnarok's Wrath 0.29.0 (Raven Iron: NomadicWar and Wubarrk), with permission. (WeatherSystem.Tick's ramp and order, pulled out as pure maths.)
using System;

namespace BetterWorlds.Weather.Core
{
    /// <summary>What one scheduler tick decided. The order of the checks is Ragnarok's Wrath's, step for step.</summary>
    public enum StormStep
    {
        /// <summary>A storm is already running: the interval clock restarts from zero.</summary>
        Running = 0,
        /// <summary>Nobody is online: the clock does not run. (Accruing on an empty server meant the storm fired the instant someone's character appeared, while they were still on the loading screen.)</summary>
        NobodyOnline = 1,
        /// <summary>Less than the minimum interval has passed since the last storm.</summary>
        TooSoon = 2,
        /// <summary>The roll against the ramp failed this tick.</summary>
        NotYet = 3,
        /// <summary>Due, but another event holds vanilla's single event slot: the storm waits with its accrual intact.</summary>
        HoldForeignEvent = 4,
        /// <summary>Due, but every player online is at their own base: the storm waits with its accrual intact.</summary>
        HoldAtHomestead = 5,
        /// <summary>Start a storm now.</summary>
        Start = 6
    }

    /// <summary>
    /// When a Devastating Storm starts, as pure logic so it can be pinned by tests (in Ragnarok's Wrath it was inline in <c>WeatherSystem.Tick</c> and
    /// untested). Real seconds, not game seconds: the interval is "how long between storms for the people playing".
    /// </summary>
    public static class StormSchedule
    {
        /// <summary>
        /// The chance, 0..1, that a storm starts on a tick, given the real seconds since the last one ended. Zero before <paramref name="minSeconds"/>;
        /// from there it climbs in a straight line to certain at <paramref name="maxSeconds"/>, so a storm is guaranteed by the maximum instead of merely
        /// likely (a flat per-tick roll has a long tail: with bad luck a server could go a real day without one and it would look broken).
        /// The span is never less than one second, so a minimum above the maximum means "certain one second after the minimum", never a division by zero.
        /// </summary>
        public static float Progress(float sinceEndedSeconds, float minSeconds, float maxSeconds)
        {
            if (!(sinceEndedSeconds >= minSeconds)) return 0f;          // before the minimum (and NaN)
            float span = Math.Max(1f, maxSeconds - minSeconds);
            float progress = (sinceEndedSeconds - minSeconds) / span;
            if (float.IsNaN(progress)) return 0f;
            return progress < 0f ? 0f : (progress > 1f ? 1f : progress);
        }

        /// <summary>
        /// Ragnarok's Wrath's roll: <c>if (rng.NextDouble() &gt; progress) return;</c>. A draw exactly at the progress passes (and a progress of 1 passes every
        /// draw in [0, 1)); a NaN progress never passes.
        /// </summary>
        public static bool Passes(double unitRandom, float progress) => unitRandom <= progress;

        /// <summary>
        /// One scheduler tick. Pass the state as it stands before the tick; <paramref name="sinceEndedAfter"/> is the interval clock to keep.
        /// <c>Start</c> leaves the clock where it is: the caller zeroes it only once the storm really started.
        /// </summary>
        /// <param name="stormActive">One of our storms is running.</param>
        /// <param name="playersOnline">Character objects of real players.</param>
        /// <param name="sinceEnded">Real seconds accrued since the last storm ended.</param>
        /// <param name="deltaSeconds">Real seconds since the previous tick.</param>
        /// <param name="unitRandom">One draw in [0, 1).</param>
        /// <param name="foreignEventRunning">Another mod's or vanilla's event holds the slot.</param>
        /// <param name="wildFilterOn">The storm must be anchored on a player away from any base (AvoidBaseMeters above 0).</param>
        /// <param name="anyPlayerInTheWild">At least one player is away from every base. Only asked when the roll succeeded, the slot is free and the filter is on (the scan is not free).</param>
        public static StormStep Decide(bool stormActive, int playersOnline, float sinceEnded, float deltaSeconds, float minSeconds, float maxSeconds,
                                       double unitRandom, bool foreignEventRunning, bool wildFilterOn, Func<bool>? anyPlayerInTheWild, out float sinceEndedAfter)
        {
            sinceEndedAfter = sinceEnded;
            if (stormActive)
            {
                sinceEndedAfter = 0f;
                return StormStep.Running;
            }
            if (playersOnline <= 0) return StormStep.NobodyOnline;

            sinceEndedAfter = sinceEnded + deltaSeconds;
            if (sinceEndedAfter < minSeconds) return StormStep.TooSoon;

            if (!Passes(unitRandom, Progress(sinceEndedAfter, minSeconds, maxSeconds))) return StormStep.NotYet;
            if (foreignEventRunning) return StormStep.HoldForeignEvent;
            if (wildFilterOn && !(anyPlayerInTheWild == null || anyPlayerInTheWild())) return StormStep.HoldAtHomestead;
            return StormStep.Start;
        }
    }
}
