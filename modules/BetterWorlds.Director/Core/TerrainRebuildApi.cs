using System;
using System.Collections.Generic;

namespace BetterWorlds.Director.Core;

/// <summary>
/// For modules whose data changes the ground without being a worldgen edit (the baked town layer's ground and paint): ask for exactly the loaded terrain of some zones to be built again.
/// </summary>
public static class TerrainRebuild
{
    /// <summary>
    /// Coalesced, frame-budgeted rebuild of the loaded terrain of these zones (zone = round(position / 64)), nearest the player first, and of the distant ring. Bumps the configuration epoch, so a
    /// build that is in flight with the old heights is made again. Main thread. Returns how many loaded terrain chunks were queued (0 when none of the zones is loaded, or there is no world).
    /// </summary>
    public static int RequestZones(IReadOnlyCollection<(int x, int z)> zones, string reason)
    {
        if (zones == null || zones.Count == 0) return 0;
        var set = new HashSet<(int x, int z)>(zones);
        int n = RebuildScheduler.RequestZonesFresh(set);
        BetterWorldsDirector.Log?.LogInfo($"[TerrainRebuild] {zones.Count} zone(s) asked for ({reason}): {n} loaded chunk(s) queued.");
        return n;
    }
}
