// New for BetterWorlds (DUNGEONS-DESIGN.md 5.3 and 5.4, with VALtima's review: pin by alias, the placeholder re-point is kept only because it is a few lines here).

using System;
using System.Collections.Generic;

namespace BetterWorlds.Dungeons.Rules;

/// <summary>What the engine does for one table row at one mouth.</summary>
public enum PlacementAction
{
    /// <summary>Nothing to do: no mouth, or no pin and no "place" (the map pins it by alias).</summary>
    None,
    /// <summary>The alias is already there (an instance named the alias stands near the mouth).</summary>
    AlreadyThere,
    /// <summary>Ungenerated zone, nothing near: register the alias at the mouth (SpawnLocationMidGame).</summary>
    Pin,
    /// <summary>Ungenerated zone, a placeholder pin near: change that instance's location to the alias in place.</summary>
    Repoint,
    /// <summary>Generated zone: replace what stands there by the alias's interior (the live-world install).</summary>
    Install,
    /// <summary>Not possible; see the reason.</summary>
    Refuse,
}

public readonly struct PlacementPlan
{
    public readonly PlacementAction Action;
    public readonly string Reason;

    public PlacementPlan(PlacementAction action, string reason)
    {
        Action = action; Reason = reason;
    }
}

public static class PlacementPlanner
{
    /// <summary>
    /// The four modes of a row (design 5.3) over the facts the game gives. <paramref name="zoneGenerated"/>: the mouth's zone has been generated.
    /// <paramref name="zoneHasLocation"/>: the mouth's zone holds a location instance (one per zone). <paramref name="nearInstanceName"/>: the name of the location instance
    /// within the row's re-point radius of the mouth (null: none). <paramref name="protectedText"/>: why the zone is protected (baked town data, player builds, a tombstone),
    /// null when it is not. <paramref name="placeholders"/>: the names a map pins where a row re-points (AddPlaceholderPin). <paramref name="allowGenerated"/>: PlaceRequest.AllowGenerated.
    /// An ungenerated zone is always safe to pin; installing needs a generated zone, AllowGenerated and no protection.
    /// </summary>
    public static PlacementPlan PlanPlacement(bool zoneGenerated, bool zoneHasLocation, string? nearInstanceName, string? protectedText, DungeonDef? row,
                                              IReadOnlyCollection<string>? placeholders = null, bool allowGenerated = true)
    {
        if (row == null) return new PlacementPlan(PlacementAction.Refuse, "no table row");
        if (nearInstanceName != null && string.Equals(nearInstanceName, row.Alias, StringComparison.Ordinal))
            return new PlacementPlan(PlacementAction.AlreadyThere, row.Alias + " already stands near the mouth");
        if (!row.HasMouth)
            return row.Place ? new PlacementPlan(PlacementAction.Refuse, row.Name + ": place needs a mouth")
                             : new PlacementPlan(PlacementAction.None, row.Name + ": no mouth, the map pins it");

        bool nearIsPlaceholder = nearInstanceName != null
            && ((row.Pin.Length > 0 && string.Equals(row.Pin, nearInstanceName, StringComparison.Ordinal)) || (placeholders != null && Contains(placeholders, nearInstanceName)));
        if (nearIsPlaceholder)
            return zoneGenerated ? Install(protectedText, allowGenerated, "re-point") : new PlacementPlan(PlacementAction.Repoint, nearInstanceName + " is re-pointed to " + row.Alias);
        if (nearInstanceName != null)
            return new PlacementPlan(PlacementAction.Refuse, nearInstanceName + " stands near the mouth: move the mouth to a free zone");
        if (zoneHasLocation)
            return new PlacementPlan(PlacementAction.Refuse, "the mouth's zone already holds a location: move the mouth to a free zone");
        if (!row.Place)
            return new PlacementPlan(PlacementAction.None, row.Name + ": no pin near the mouth and place is not set, waiting for the map's pin");
        return zoneGenerated ? Install(protectedText, allowGenerated, "place") : new PlacementPlan(PlacementAction.Pin, row.Alias + " is pinned at the mouth");
    }

    private static PlacementPlan Install(string? protectedText, bool allowGenerated, string why)
    {
        if (!allowGenerated) return new PlacementPlan(PlacementAction.Refuse, "the zone is already generated and installing there is not allowed");
        if (protectedText != null) return new PlacementPlan(PlacementAction.Refuse, "the zone is protected: " + protectedText);
        return new PlacementPlan(PlacementAction.Install, "the zone is generated: installed in place (" + why + ")");
    }

    private static bool Contains(IReadOnlyCollection<string> names, string name)
    {
        foreach (string n in names)
            if (string.Equals(n, name, StringComparison.Ordinal)) return true;
        return false;
    }
}
