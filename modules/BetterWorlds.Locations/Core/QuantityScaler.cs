using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Locations.Core;

/// <summary>
/// Applies <c>quantityScale</c> to the game's location list when a world's locations are generated (see <see cref="QuantityScale"/> for the rules). It runs in the
/// <c>ClearNonPlacedLocations</c> postfix, which is the first thing the generator does, before it orders the list, reads each location's count or counts our own seeds toward it.
///
/// The game's <c>ZoneLocation</c> objects belong to its location lists, which outlive a world, so every count is saved the first time it is touched and put back when the world ends
/// (<see cref="Restore"/>): a second world made in the same session never scales an already scaled number.
/// </summary>
internal static class QuantityScaler
{
    private sealed class ByReference : IEqualityComparer<ZoneSystem.ZoneLocation>
    {
        public bool Equals(ZoneSystem.ZoneLocation? a, ZoneSystem.ZoneLocation? b) => ReferenceEquals(a, b);
        public int GetHashCode(ZoneSystem.ZoneLocation l) => RuntimeHelpers.GetHashCode(l);
    }

    private static readonly Dictionary<ZoneSystem.ZoneLocation, int> Baseline = new Dictionary<ZoneSystem.ZoneLocation, int>(new ByReference());
    private static readonly HashSet<ZoneSystem.ZoneLocation> Scaled = new HashSet<ZoneSystem.ZoneLocation>(new ByReference());

    /// <summary>The factor of the generation that is running (1 when nothing is scaled).</summary>
    internal static double Factor { get; private set; } = 1.0;

    /// <summary>What the location's count is in the game's own data, whether or not it has been scaled.</summary>
    internal static int VanillaQuantity(ZoneSystem.ZoneLocation location)
        => location == null ? 0 : (Baseline.TryGetValue(location, out int q) ? q : location.m_quantity);

    /// <summary>
    /// Saves a location's count before something else changes it (the default-location skip), if it is not saved already, so that <see cref="Restore"/> gives the game's own number back (not an area-scaled one:
    /// <see cref="Apply"/> saved that first when it scaled it).
    /// </summary>
    internal static void Remember(ZoneSystem.ZoneLocation location)
    {
        if (location != null && !Baseline.ContainsKey(location)) Baseline[location] = location.m_quantity;
    }

    /// <summary>Whether the location's count was multiplied for the generation that is running.</summary>
    internal static bool IsScaled(ZoneSystem.ZoneLocation? location) => location != null && Scaled.Contains(location);

    /// <summary>Scales the counts for this world (or puts them back to the game's own when the factor is 1). Logs one line.</summary>
    internal static void Apply(ZoneSystem zs) => Apply(zs?.m_locations);

    /// <summary>The same for a list of locations (the world's, or a test's).</summary>
    internal static void Apply(IEnumerable<ZoneSystem.ZoneLocation>? locations)
    {
        Restore();
        var log = LocationFilterEngine.Log;
        if (locations == null) return;

        WorldGeometry world = WorldSize.Current;
        bool expandWorldData = WorldSize.ExpandWorldDataInstalled;
        QuantitySetting setting = LocationFilterEngine.QuantityScaleSetting;
        double factor = QuantityScale.Factor(setting, world.LayoutRatio, expandWorldData);

        if (expandWorldData && setting.Mode != QuantityMode.Vanilla)
        {
            if (!loggedExpandWorldData)
            {
                loggedExpandWorldData = true;
                log?.LogInfo("[BetterLocations] quantityScale is off: Expand World Data is installed and sets the location counts for the world's size itself.");
            }
            return;
        }
        if (Math.Abs(factor - 1.0) < 1e-9)
        {
            if (setting.Mode == QuantityMode.Area && !world.IsVanilla)
                log?.LogInfo($"[BetterLocations] quantityScale \"area\": the world's layout is x{world.LayoutRatio:0.###} vanilla's, so location counts stay the game's own.");
            return;
        }

        int ordinary = 0, kept = 0;
        long before = 0, after = 0;
        foreach (ZoneSystem.ZoneLocation l in locations)
        {
            if (l == null) continue;
            Baseline[l] = l.m_quantity;
            if (!QuantityScale.IsOrdinary(l.m_enable, l.m_quantity, l.m_unique, l.m_prioritized, l.m_centerFirst, l.m_prefabName))
            {
                if (l.m_enable && l.m_quantity > 0) kept++;
                continue;
            }
            int scaled = QuantityScale.Scaled(l.m_quantity, factor);
            before += l.m_quantity;
            after += scaled;
            ordinary++;
            l.m_quantity = scaled;
            Scaled.Add(l);
        }
        Factor = factor;
        log?.LogInfo($"[BetterLocations] quantityScale \"{setting}\": {ordinary} ordinary location(s) x{factor:0.###} ({before:N0} to {after:N0} in all), {kept} prioritised / unique / boss location(s) keep the game's counts. " +
                     $"World radius {world.WorldRadius:0} m, layout x{world.LayoutRatio:0.###}. Seeds count toward these counts, and each scaled location gets {factor:0.###} times the game's placement attempts.");
    }

    /// <summary>Puts every count back and forgets the factor (world end, or before a new scaling).</summary>
    internal static void Restore()
    {
        foreach (KeyValuePair<ZoneSystem.ZoneLocation, int> pair in Baseline)
        {
            try { if (pair.Key != null) pair.Key.m_quantity = pair.Value; }
            catch (Exception) { /* a location list that is gone */ }
        }
        Baseline.Clear();
        Scaled.Clear();
        Factor = 1.0;
    }

    private static bool loggedExpandWorldData;

    internal static void ForgetLogs() => loggedExpandWorldData = false;

    /// <summary>
    /// The placement attempts of a location, called from the generator's own loop in place of its constant (see <see cref="Patches.LocationAttemptsPatch"/>): the game's number, times the
    /// location's factor when its count was scaled. The game stops after 12,000 tries however many are still missing, which a hundred times the count would never reach.
    /// </summary>
    public static int Attempts(int vanillaAttempts, ZoneSystem.ZoneLocation? location)
    {
        try
        {
            if (Factor <= 1.0 || !IsScaled(location)) return vanillaAttempts;
            return QuantityScale.Attempts(vanillaAttempts, Factor);
        }
        catch (Exception)
        {
            return vanillaAttempts;
        }
    }
}
