using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Mountains.Core;

/// <summary>BetterMountains' side of design mode: who may edit live, and how a finished edit is announced to the Director's pipeline.</summary>
internal static class MountainsDesign
{
    public const string Module = "BetterMountains";
    public const string LegacyText = "Better Continents owns this world's terrain; upgrade to v13 in F7 > Utilities to edit it here.";

    public static bool DesignActive { get { try { return DesignMode.Active; } catch { return false; } } }

    /// <summary>Frozen against reloading? <see cref="WorldConfigStore.WorldgenLocked"/>, except on a remote client in a design-mode world, where a changed file is the server's update.</summary>
    public static bool ReloadFrozen => WorldConfigStore.WorldgenLocked && !(WorldConfigStore.IsRemoteClient && DesignActive);

    /// <summary>Can this peer change the ranges of the running world in game right now (design mode, host / admin, not a Better Continents world)?</summary>
    public static bool CanEditNow(out string reason)
    {
        reason = "";
        if (!WorldConfigStore.InWorld) { reason = "Load a world first."; return false; }
        if (MountainSpineEngine.Frozen) { reason = LegacyText; return false; }
        if (BetterWorldsDirector.BC_LegacyMode) { reason = "BC Legacy mode is on: BetterMountains stays out of the terrain."; return false; }
        bool active = false, can = false;
        try { active = DesignMode.Active; can = DesignMode.CanEdit; } catch { }
        if (!active) { reason = "Design mode is off for this world (F7 > Utilities). Edits are a working copy until applied."; return false; }
        if (!can) { reason = "Only the host or an admin can edit the world."; return false; }
        if (WorldConfigStore.WorldgenLocked) { reason = "The world's terrain files are still frozen."; return false; }
        return true;
    }

    public static void Changed(string file, WorldRect? area)
    {
        if (MountainSpineEngine.Frozen || BetterWorldsDirector.BC_LegacyMode) return;       // nothing was published, so there is nothing to regenerate or push
        try
        {
            Rect? rect = area.HasValue ? new Rect(area.Value.MinX, area.Value.MinZ, area.Value.Width, area.Value.Depth) : (Rect?)null;
            DesignMode.NotifyWorldgenChanged(Module, new List<string> { file }, rect);
            LastNotifyText = $"Sent to the world: {file} ({Describe(area)}).";
            LastNotifyTime = Time.unscaledTime;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BetterMountains] DesignMode.NotifyWorldgenChanged failed: {ex.Message}");
        }
    }

    public static string LastNotifyText { get; private set; } = "";
    public static float LastNotifyTime { get; private set; } = -100f;

    public static long ZoneCount(WorldRect? area) => area.HasValue ? AreaMath.ZoneCount(area.Value) : AreaMath.WholeWorldZoneCount();
    public static string Describe(WorldRect? area) => area.HasValue ? $"{ZoneCount(area)} zone(s), {area.Value}" : $"the whole world, about {ZoneCount(null)} zones";

    public static void Reset() { LastNotifyText = ""; }
}
