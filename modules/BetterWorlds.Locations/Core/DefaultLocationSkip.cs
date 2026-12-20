// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Locations.Core;

/// <summary>
/// <c>skipDefaultLocations</c> (Better Continents' "Skip Default Locations", MAPS-DESIGN 3.2): the game's own random placement of locations is switched off, and the location map's pins, the start position and the
/// config's seeds are all that is placed. Better Continents does it with a prefix on the private <c>ZoneSystem.CountNrOfLocation</c> that returns the whole quantity; here a location's count is set to 0 AFTER the pins
/// and seeds are registered, and <c>GenerateLocationsTimeSliced</c> then drops zero-count locations from its work list before it starts (so its progress estimate is right too). The counts are put back at world end
/// with the ones <see cref="QuantityScaler"/> keeps (the game's own, not the area-scaled ones). The start temple is never skipped; a location named in <c>keepDefaultLocations</c> (names, wildcards, @groups) is left at its
/// (scaled) count, or at the one <c>defaultLocationQuantities</c> gives it (which wins over quantityScale).
/// </summary>
internal static class DefaultLocationSkip
{
    private sealed class ByReference : IEqualityComparer<ZoneSystem.ZoneLocation>
    {
        public bool Equals(ZoneSystem.ZoneLocation? a, ZoneSystem.ZoneLocation? b) => ReferenceEquals(a, b);
        public int GetHashCode(ZoneSystem.ZoneLocation l) => RuntimeHelpers.GetHashCode(l);
    }

    // The locations this pass set to 0 (so that a live bw_pins apply still finds them).
    private static readonly HashSet<ZoneSystem.ZoneLocation> Skipped = new HashSet<ZoneSystem.ZoneLocation>(new ByReference());

    /// <summary>What the last pass did, for the Locations tab ("" before the first).</summary>
    internal static string LastSummary { get; private set; } = "";

    internal static bool WasSkipped(ZoneSystem.ZoneLocation location) => Skipped.Contains(location);

    /// <summary>
    /// Applies the plan to the location list. Call after the pins and seeds are registered. Returns how many locations were skipped, kept and given a count.
    /// </summary>
    internal static void Apply(ZoneSystem zs, SkipPlan plan)
    {
        Skipped.Clear();
        LastSummary = "";
        if (zs?.m_locations == null) return;
        if (!plan.Skip)
        {
            PlacementReport.CheckDistanceWindows(zs.m_locations);   // the counts are final here, skip or not
            return;
        }
        var log = LocationFilterEngine.Log;
        foreach (string problem in plan.Keep.Problems) log?.LogWarning("[BetterLocations] " + problem);

        int skipped = 0, kept = 0, counted = 0;
        long skippedQuantity = 0;
        var keptNames = new SortedSet<string>(StringComparer.Ordinal);
        foreach (ZoneSystem.ZoneLocation l in zs.m_locations)
        {
            if (l == null) continue;
            string name = !string.IsNullOrEmpty(l.m_prefabName) ? l.m_prefabName : Patches.LocationSeeder.LocationName(l);
            SkipPlan.Action action = plan.Decide(name, l.m_enable, l.m_quantity, out int count);
            switch (action)
            {
                case SkipPlan.Action.Skip:
                    QuantityScaler.Remember(l);
                    skippedQuantity += l.m_quantity;
                    l.m_quantity = 0;
                    Skipped.Add(l);
                    skipped++;
                    break;
                case SkipPlan.Action.SetCount:
                    QuantityScaler.Remember(l);
                    l.m_quantity = Math.Min(count, QuantityScale.MaxQuantity);
                    counted++;
                    keptNames.Add($"{name} x{l.m_quantity}");
                    break;
                case SkipPlan.Action.Keep:
                    kept++;
                    if (!string.Equals(name, "StartTemple", StringComparison.OrdinalIgnoreCase)) keptNames.Add($"{name} x{l.m_quantity}");
                    break;
            }
        }
        LastSummary = $"skipDefaultLocations: {skipped} location(s) skipped ({skippedQuantity:N0} placements), {kept + counted} kept"
                      + (keptNames.Count > 0 ? ": " + string.Join(", ", keptNames.Take(30)) + (keptNames.Count > 30 ? ", ..." : "") : "")
                      + ". The location map's pins, the start position and the seeds are placed as usual.";
        log?.LogInfo("[BetterLocations] " + LastSummary);
        // Names asked to keep that matched nothing are said once: a misspelt keep list would otherwise skip a dungeon without a word.
        foreach (string token in plan.Keep.Tokens)
        {
            if (token.StartsWith("@", StringComparison.Ordinal)) continue;
            var single = new KeepRules(new[] { token });
            if (!zs.m_locations.Any(x => x != null && x.m_enable && single.Keeps(x.m_prefabName)))
                log?.LogWarning($"[BetterLocations] keepDefaultLocations: '{token}' matches no enabled location in this game.");
        }
        PlacementReport.CheckDistanceWindows(zs.m_locations);
    }

    internal static void Reset()
    {
        Skipped.Clear();
        LastSummary = "";
    }
}
