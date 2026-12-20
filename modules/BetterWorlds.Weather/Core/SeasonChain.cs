using System;
using System.Collections.Generic;

namespace BetterWorlds.Weather.Core
{
    /// <summary>One place the current season can be read from.</summary>
    public interface ISeasonProvider
    {
        /// <summary>The name reported as the season's source: "Seasonality", "shudnal", "RagnaroksWrath" or "BetterWorlds".</summary>
        string Name { get; }

        /// <summary>This provider takes part now (the mod is installed and, for Ragnarok's Wrath, its season is switched on).</summary>
        bool Available { get; }

        /// <summary>The season 0 to 3, or false when the provider has nothing to say yet (a mod that has not written its first value).</summary>
        bool TryRead(out int season);
    }

    /// <summary>
    /// The read chain for the season: the first provider that is available decides, and the value is held while it has nothing yet.
    /// A provider that is installed but not ready does NOT fall through to the next one: falling to our own clock for a moment at world load would
    /// make every start look like a season change, and two disagreeing season clocks is worse than either alone.
    /// The source is recorded with the value, so Spring read from a working provider can be told from Spring because nothing could be read.
    /// </summary>
    public sealed class SeasonChain
    {
        private readonly IReadOnlyList<ISeasonProvider> providers;

        public SeasonChain(IReadOnlyList<ISeasonProvider> providers) => this.providers = providers ?? Array.Empty<ISeasonProvider>();

        /// <summary>The season, 0 to 3. Spring until something was read.</summary>
        public int Index { get; private set; }

        /// <summary>Which provider the value came from, or "none".</summary>
        public string Source { get; private set; } = "none";

        /// <summary>A provider has given a value at least once.</summary>
        public bool Ready { get; private set; }

        /// <summary>Reads the chain. Returns true when the season changed.</summary>
        public bool Refresh()
        {
            ISeasonProvider? chosen = null;
            for (int i = 0; i < providers.Count; i++)
            {
                ISeasonProvider p = providers[i];
                if (p != null && p.Available) { chosen = p; break; }
            }
            if (chosen == null)
            {
                Source = "none";
                return false;
            }

            Source = chosen.Name;
            if (!chosen.TryRead(out int season) || !SeasonClock.IsValid(season)) return false;     // hold the last value
            bool changed = !Ready || season != Index;
            bool firstRead = !Ready;
            Index = season;
            Ready = true;
            return changed && !firstRead;      // the first value is adopted, not announced
        }

        /// <summary>Forget the value (a new world). The providers are kept.</summary>
        public void Reset()
        {
            Index = 0;
            Source = "none";
            Ready = false;
        }
    }
}
