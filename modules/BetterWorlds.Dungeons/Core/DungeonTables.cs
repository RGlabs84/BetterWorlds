// New for BetterWorlds (DUNGEONS-DESIGN.md 3.1 and 3.2): the current table, its provider, and the settings layer it feeds.
// Provider, lazy read, reload, the world file's settings applied to DungeonApi.Settings. P2: the Loaded event makes DungeonSites register the new rows' aliases and re-run placement.

using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using BetterWorlds.Dungeons.Rules;

namespace BetterWorlds.Dungeons;

internal static class DungeonTables
{
    /// <summary>The file name of the table, in the world's profile folder (registered as a synced, non-worldgen file).</summary>
    internal const string FileName = "betterdungeons.json";

    private static readonly object Gate = new object();
    private static Func<string?>? provider;
    private static DungeonTableView? current;
    private static readonly HashSet<string> PlaceholderPins = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Raised on the main thread after a (re)load with the new table; DungeonSites subscribes (alias registration, placement).</summary>
    internal static event Action<DungeonTableView>? Loaded;

    /// <summary>The table, read on first need (design 3.2: lazily, so the aliases exist before the game reads a saved world's locations).</summary>
    internal static DungeonTableView Current
    {
        get
        {
            DungeonTableView? t;
            lock (Gate) t = current;
            return t ?? Reload();
        }
    }

    internal static bool HasProvider
    {
        get { lock (Gate) return provider != null; }
    }

    internal static IReadOnlyCollection<string> Placeholders
    {
        get { lock (Gate) return new List<string>(PlaceholderPins); }
    }

    internal static void SetProvider(Func<string?>? readJson)
    {
        lock (Gate) provider = readJson;
        Forget();
    }

    internal static void AddPlaceholder(string? locationName)
    {
        if (string.IsNullOrWhiteSpace(locationName)) return;
        lock (Gate) PlaceholderPins.Add(locationName!.Trim());
    }

    /// <summary>Throws the cached table away; the next read loads it again (a world was left or loaded).</summary>
    internal static void Forget()
    {
        lock (Gate) current = null;
    }

    /// <summary>A world began or ended: the Director has dropped its join requirements, so this module's note of having asked starts again.</summary>
    internal static void ForgetJoin() => JoinRequired = false;

    /// <summary>Re-reads the table, makes its settings block the file layer of <see cref="DungeonApi.Settings"/>, and tells the subscribers.</summary>
    internal static DungeonTableView Reload()
    {
        Func<string?>? p;
        lock (Gate) p = provider;
        DungeonTableView view = DungeonTableLoader.Load(p, DefaultRead, DungeonLog.Warn);
        lock (Gate) current = view;
        if (view.Error != null) DungeonLog.Warn($"{FileName}: {view.Error}");
        foreach (string w in view.Warnings) DungeonLog.Warn($"{FileName}: {w}");
        try
        {
            DungeonApi.Settings.ApplyFile(view.Settings);
        }
        catch (Exception e)
        {
            DungeonLog.Error("the table's settings could not be applied: " + e.Message);
        }
        SyncJoin(view);
        if (view.HasTable) DungeonLog.Info($"table read from {view.Source}: {view.Rows.Count} dungeon(s), revision {view.Revision:x8}" + (view.Warnings.Count > 0 ? $", {view.Warnings.Count} warning(s)" : ""));
        Action<DungeonTableView>? handlers = Loaded;
        if (handlers != null)
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try { ((Action<DungeonTableView>)d)(view); }
                catch (Exception e) { DungeonLog.WarnOnce("tableloaded" + d.Method.Name, "a table-loaded handler threw (" + e.GetType().Name + ": " + e.Message + ")"); }
            }
        return view;
    }

    /// <summary>True while this world's join requires BetterDungeons on every client (the loaded table has dressing). Shown by the Studio tab and by <c>bw_dungeon status</c>.</summary>
    internal static bool JoinRequired { get; private set; }

    /// <summary>
    /// Design 8, the join rule: a table with dressing (any row with creatures or chests, so a dresser or filler has something to do) makes the Director refuse a client that lacks this module
    /// or runs another version of it, with the module named; a table without takes the requirement back. This module is NOT a worldgen module (it is not in the worldgen hash). Only inside a
    /// real world: at the menu nothing is asked, so nothing can outlive it.
    /// </summary>
    private static void SyncJoin(DungeonTableView view)
    {
        try
        {
            JoinAction action = JoinRules.Decide(DungeonCfg.IsEnabled, WorldConfigStore.WorldSizeKnown, view.HasDressing, view.Error != null);
            if (action == JoinAction.Keep)
            {
                // L2: a table that cannot be read right now (a hand edit in progress) must not let a client without the module in: what was asked stays
                DungeonLog.WarnOnce("joinkeep", "the table could not be read, so the join requirement stays as it was (" + (JoinRequired ? "clients need Better Dungeons" : "clients need no Better Dungeons") + ")");
                return;
            }
            bool need = action == JoinAction.Require;
            if (need) WorldConfigStore.RequireModuleForJoin(BetterDungeonsModule.ModName);
            else WorldConfigStore.ReleaseModuleForJoin(BetterDungeonsModule.ModName);
            if (need != JoinRequired)
                DungeonLog.Info(need ? "the table has creatures or chests: a client now needs Better Dungeons " + BetterDungeonsModule.ModVersion + " to join (exact version)" :
                                DungeonCfg.IsEnabled ? "the table has no creatures or chests: clients need no Better Dungeons to join" : "Enable Dungeons is off: clients need no Better Dungeons to join");
            JoinRequired = need;
        }
        catch (Exception e)
        {
            DungeonLog.WarnOnce("joinreq", "the join requirement could not be set (" + e.GetType().Name + ": " + e.Message + ")");
        }
    }

    /// <summary>L2: "Enable Dungeons" changed at run time: the requirement follows it, from the table last read.</summary>
    internal static void ResyncJoin()
    {
        DungeonTableView? view;
        lock (Gate) view = current;
        if (view != null) SyncJoin(view);
    }

    // The default lookup (design 3.2 step 2): the world's profile folder, then the global template folder (a legacy world reads only its own folder). Nothing when no world
    // is up: the menu world has no profile folder.
    private static string? DefaultRead() => WorldConfigStore.ReadText(FileName);
}
