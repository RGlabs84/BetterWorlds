// Ported from Ragnarok's Wrath 0.29.0 (Raven Iron: NomadicWar and Wubarrk), with permission. (SeasonSystem.ComputeFromWorldAge, as pure maths.)
using System;

namespace BetterWorlds.Weather.Core
{
    /// <summary>
    /// The four seasons and the clock that turns the world's age into one. Numbering is Ragnarok's Wrath's, Seasonality's, Seasons by shudnal's and
    /// Undertow's: 0 Spring, 1 Summer, 2 Fall, 3 Winter.
    ///
    /// The clock is a pure function of the world's age in days, so it is the same on every machine that holds the (replicated) net time, survives
    /// restarts with nothing saved, and needs no network message.
    /// </summary>
    public static class SeasonClock
    {
        public const int Spring = 0, Summer = 1, Fall = 2, Winter = 3;
        public const int MinLengthDays = 1, MaxLengthDays = 120, DefaultLengthDays = 7;

        private static readonly string[] Names = { "Spring", "Summer", "Fall", "Winter" };

        /// <summary>Season length held to the range Ragnarok's Wrath's setting allows (1 to 120 days).</summary>
        public static int ClampLength(int lengthDays) => lengthDays < MinLengthDays ? MinLengthDays : (lengthDays > MaxLengthDays ? MaxLengthDays : lengthDays);

        /// <summary>The world day for a net time, the same arithmetic as <c>EnvMan.GetDay(double)</c>: whole days of <paramref name="dayLengthSeconds"/> (1200 s in vanilla). Never negative.</summary>
        public static int DayOf(double netTimeSeconds, long dayLengthSeconds)
        {
            if (!(netTimeSeconds > 0.0) || dayLengthSeconds <= 0) return 0;
            double day = netTimeSeconds / dayLengthSeconds;
            return day >= int.MaxValue ? int.MaxValue : (int)day;
        }

        /// <summary>The season of a world day: <c>(day / lengthDays) % 4</c>. Day 0 is the first day of Spring; a negative day counts as day 0.</summary>
        public static int IndexForDay(int day, int lengthDays)
        {
            if (day < 0) day = 0;
            return (day / ClampLength(lengthDays)) % 4;
        }

        /// <summary>Spring, Summer, Fall or Winter; "Spring" for anything out of range.</summary>
        public static string NameOf(int index) => index >= 0 && index < Names.Length ? Names[index] : Names[0];

        /// <summary>True for 0 to 3.</summary>
        public static bool IsValid(int index) => index >= 0 && index <= 3;

        /// <summary>The line announced to everyone when the own clock turns the season (Ragnarok's Wrath's wording).</summary>
        public static string AnnouncementFor(int index)
        {
            switch (index)
            {
                case Spring: return "The thaw comes. The land stirs.";
                case Summer: return "The long days settle over the land.";
                case Fall: return "The light shortens. The land turns.";
                case Winter: return "Winter takes hold.";
                default: return "The season turns.";
            }
        }
    }
}
