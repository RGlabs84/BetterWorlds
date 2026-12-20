// New for BetterWorlds (design 3.9: baked zones are protected from design-mode regeneration).

using System;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Bakes;

// The rule for zones whose baked buildings are layer data and have no object to protect them: a zone with records is protected. Added through the Director's
// ZoneRegenerator.AddZoneProtectionRule (design 3.13 D3); the zone is then skipped by a regeneration, reported as holding baked buildings, and listed in the editor's
// "these zones hold builds" confirmation (unless "include protected" is asked for, which resets the natural objects and keeps the town).
internal static class BakedZoneProtection
{
  /// <summary>"N baked pieces" for a zone that holds records of the current layer; null otherwise (a zone with only ground, paint or a mask is terrain data, not a building).</summary>
  internal static string? RuleFor(Vector2s zone)
  {
    var layer = BakedLayerStore.Current;
    if (layer == null || !layer.TryGetZoneRow(zone.x, zone.y, out var row) || row.Placements == 0)
      return null;
    return row.Placements.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " baked pieces";
  }

  internal static bool Registered { get; private set; }

  internal static void Register()
  {
    if (Registered)
      return;
    ZoneRegenerator.AddZoneProtectionRule(RuleFor);
    Registered = true;
  }
}
