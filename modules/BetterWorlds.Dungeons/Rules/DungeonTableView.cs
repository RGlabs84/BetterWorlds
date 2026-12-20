// New for BetterWorlds (DUNGEONS-DESIGN.md 2 and 3.2): the current table as the API shows it, and the lookup that makes it.

using System;
using System.Collections.Generic;
using BetterWorlds.Dungeons.Rules;

namespace BetterWorlds.Dungeons;

/// <summary>The table as read: its rows, where it came from, a hash of its text and what the reader had to say about it. Immutable.</summary>
public sealed class DungeonTableView
{
    /// <summary>Source of a table the provider gave.</summary>
    public const string FromProvider = "provider";
    /// <summary>Source of a table read from the world's (or the global template's) betterdungeons.json.</summary>
    public const string FromFile = "betterdungeons.json";
    public const string FromNothing = "none";

    public static readonly DungeonTableView Empty = new DungeonTableView(FromNothing, false, null, new List<DungeonDef>(), 0, new List<string>(), null, null);

    public string Source { get; }
    public IReadOnlyList<DungeonDef> Rows { get; }
    /// <summary>A hash of the table's text (0: no table).</summary>
    public uint Revision { get; }
    public IReadOnlyList<string> Warnings { get; }
    /// <summary>Why the text was not a table (null: it was, or there was no text).</summary>
    public string? Error { get; }
    /// <summary>The table's "world" field.</summary>
    public string? World { get; }
    /// <summary>True when a table was read (it may have no rows); false for no table, a provider that gave nothing, and text that was no table.</summary>
    public bool HasTable { get; }
    internal DungeonSettingsBlock? Settings { get; }

    internal DungeonTableView(string source, bool hasTable, string? world, List<DungeonDef> rows, uint revision, List<string> warnings, string? error, DungeonSettingsBlock? settings)
    {
        Source = source; HasTable = hasTable; World = world; Rows = rows; Revision = revision; Warnings = warnings; Error = error; Settings = settings;
    }

    public DungeonDef? ByName(string? name)
    {
        if (name == null) return null;
        foreach (DungeonDef d in Rows)
            if (string.Equals(d.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) return d;
        return null;
    }

    public DungeonDef? ByAlias(string? alias)
    {
        if (alias == null) return null;
        foreach (DungeonDef d in Rows)
            if (string.Equals(d.Alias, alias, StringComparison.Ordinal)) return d;
        return null;
    }

    /// <summary>True when any row dresses its dungeon (creatures or chests): a client then needs the module (design 8).</summary>
    public bool HasDressing
    {
        get
        {
            foreach (DungeonDef d in Rows)
                if (d.HasDressing) return true;
            return false;
        }
    }
}

/// <summary>The lookup order of design 3.2: the provider if there is one (its null is "no table", it does not fall through), else the default file, else nothing.</summary>
public static class DungeonTableLoader
{
    /// <summary>
    /// Reads the table. <paramref name="provider"/> replaces the default lookup. A provider or file read that throws is "no table" plus one line to <paramref name="log"/>;
    /// text that is not a table is "no table" with the reader's reason in <see cref="DungeonTableView.Error"/>. Never throws.
    /// </summary>
    public static DungeonTableView Load(Func<string?>? provider, Func<string?>? defaultRead, Action<string>? log = null)
    {
        string source = provider != null ? DungeonTableView.FromProvider : DungeonTableView.FromFile;
        string? text;
        try
        {
            text = provider != null ? provider() : defaultRead?.Invoke();
        }
        catch (Exception e)
        {
            log?.Invoke("the table " + (provider != null ? "provider" : "file") + " threw (" + e.GetType().Name + ": " + e.Message + "); no table");
            return new DungeonTableView(source, false, null, new List<DungeonDef>(), 0, new List<string>(), "read failed: " + e.Message, null);
        }
        if (text == null) return provider != null ? new DungeonTableView(source, false, null, new List<DungeonDef>(), 0, new List<string>(), null, null) : DungeonTableView.Empty;
        var warnings = new List<string>();
        if (!DungeonFile.TryParse(text, out DungeonFile? file, out string? error, warnings) || file == null)
            return new DungeonTableView(source, false, null, new List<DungeonDef>(), 0, warnings, error ?? "not a table", null);
        return new DungeonTableView(source, true, file.World, file.Dungeons, file.Revision, warnings, null, file.Settings);
    }
}
