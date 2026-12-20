using System;
using System.Collections.Generic;
using System.Text;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// BetterLands' side of design mode (CONTRACT.md ADDENDUM 2): who may edit worldgen live, how a finished edit is announced to the Director's
/// pipeline (<c>DesignMode.NotifyWorldgenChanged</c> -> biome grid -> terrain rebuild -> zone regeneration -> push to clients), and the numbers the
/// UI shows (how many zones an edit touches, what the last regeneration did, which protected zones it skipped).
/// </summary>
internal static class LandsDesign
{
    public const string Module = "BetterLands";

    /// <summary>The one sentence shown wherever editing is blocked because a Better Continents v11/v12 world is running.</summary>
    public const string LegacyText = "Better Continents owns this world's terrain; upgrade to v13 in F7 > Utilities to edit it here.";

    public static bool DesignActive { get { try { return DesignMode.Active; } catch { return false; } } }

    /// <summary>
    /// Are the world's terrain files frozen against RELOADING? Normally <see cref="WorldConfigStore.WorldgenLocked"/>. The exception: a remote client in a
    /// design-mode world. It cannot edit the server's files locally (it only ever reads the server's copy), so a changed file there is the server's design
    /// update, which every client must take.
    /// </summary>
    public static bool ReloadFrozen => WorldConfigStore.WorldgenLocked && !(WorldConfigStore.IsRemoteClient && DesignActive);

    /// <summary>
    /// Can THIS peer change this world's terrain / biomes in game right now? False with a reason for: no world, Better Continents world, design mode off,
    /// no permission (host or admin only), files still frozen. A remote ADMIN may edit: the Director stages the files this peer writes and uploads them
    /// to the server, which applies them and pushes the result to everyone (CONTRACT A2.1).
    /// </summary>
    public static bool CanEditNow(out string reason)
    {
        reason = "";
        LandsWorldState s = LandsRuntime.State;
        if (!WorldConfigStore.InWorld) { reason = "Load a world first."; return false; }
        if (s.LegacyWorld) { reason = LegacyText; return false; }
        if (s.LegacyMode) { reason = "BC Legacy mode is on: BetterLands stays out of the terrain."; return false; }
        bool active = false, can = false;
        try { active = DesignMode.Active; can = DesignMode.CanEdit; } catch { /* design mode not available */ }
        if (!active) { reason = "Design mode is off for this world (F7 > Utilities > Design mode). The world-level brushes only work in design mode."; return false; }
        if (!can) { reason = "Only the host or an admin can edit the world."; return false; }
        if (WorldConfigStore.WorldgenLocked) { reason = "The world's terrain files are still frozen (waiting for design mode to unlock them)."; return false; }
        return true;
    }

    /// <summary>Hand a finished edit to the design pipeline. <paramref name="area"/> null = the whole world.</summary>
    public static void Changed(IReadOnlyList<string> files, WorldRect? area)
    {
        if (files.Count == 0) return;
        try
        {
            Rect? rect = area.HasValue ? new Rect(area.Value.MinX, area.Value.MinZ, area.Value.Width, area.Value.Depth) : (Rect?)null;
            DesignMode.NotifyWorldgenChanged(Module, files, rect);
            LastNotifyText = $"Sent to the world: {string.Join(", ", files)} ({Describe(area)}).";
            LastNotifyTime = Time.unscaledTime;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BetterLands] DesignMode.NotifyWorldgenChanged failed: {ex.Message}");
        }
    }

    public static string LastNotifyText { get; private set; } = "";
    public static float LastNotifyTime { get; private set; } = -100f;

    /// <summary>How many zones an edit over <paramref name="area"/> touches (null = the whole world).</summary>
    public static long ZoneCount(WorldRect? area) => area.HasValue ? AreaMath.ZoneCount(area.Value) : AreaMath.WholeWorldZoneCount();

    public static string Describe(WorldRect? area)
        => area.HasValue ? $"{ZoneCount(area)} zone(s), {area.Value}" : $"the whole world, about {ZoneCount(null)} zones";

    // ------------------------------------------------------------------ what the pipeline did (for the UI)

    private static bool hooked;

    /// <summary>The last regeneration report in words (counts of zones reset / objects removed, and the protected zones that were skipped).</summary>
    public static string LastRegenText { get; private set; } = "";
    public static List<string> LastSkipped { get; } = new();
    public static string LastAppliedText { get; private set; } = "";

    public static void Hook()
    {
        if (hooked) return;
        hooked = true;
        try { ZoneRegenerator.Completed += OnRegenCompleted; } catch (Exception ex) { BetterWorldsDirector.Log?.LogDebug($"[BetterLands] ZoneRegenerator.Completed not hooked: {ex.Message}"); }
        try { DesignMode.Applied += OnApplied; } catch (Exception ex) { BetterWorldsDirector.Log?.LogDebug($"[BetterLands] DesignMode.Applied not hooked: {ex.Message}"); }
    }

    public static void Unhook()
    {
        if (!hooked) return;
        hooked = false;
        try { ZoneRegenerator.Completed -= OnRegenCompleted; } catch { }
        try { DesignMode.Applied -= OnApplied; } catch { }
    }

    private static void OnApplied(string summary) => LastAppliedText = summary ?? "";

    private static void OnRegenCompleted(RegenReport report)
    {
        try
        {
            LastRegenText = RegenReportReader.Describe(report, LastSkipped);
        }
        catch (Exception ex)
        {
            LastRegenText = "Zones were regenerated (report unreadable: " + ex.Message + ").";
        }
    }

    public static void Reset()
    {
        LastRegenText = "";
        LastSkipped.Clear();
        LastAppliedText = "";
        LastNotifyText = "";
    }
}

/// <summary>Turns a <see cref="RegenReport"/> into the one-line summary and the list of protected zones the studio shows.</summary>
internal static class RegenReportReader
{
    public static string Describe(RegenReport report, List<string> skippedOut)
    {
        skippedOut.Clear();
        if (report.ZonesSkipped != null)
            foreach (RegenSkip skip in report.ZonesSkipped)
                skippedOut.Add(skip.Detail != null && skip.Detail.Length > 0 ? $"{skip.Zone} ({skip.Reason}: {skip.Detail})" : $"{skip.Zone} ({skip.Reason})");
        int notListed = report.ZonesSkippedNotListed;
        int skipped = skippedOut.Count + notListed;

        var sb = new StringBuilder();
        sb.Append($"{report.ZonesReset?.Count ?? 0} zone(s) regenerated");
        sb.Append($", {report.ObjectsRemoved} natural object(s) removed");
        sb.Append(skipped > 0 ? $"; {skipped} protected zone(s) skipped" : "; no protected zones skipped");
        sb.Append('.');
        return sb.ToString();
    }
}
