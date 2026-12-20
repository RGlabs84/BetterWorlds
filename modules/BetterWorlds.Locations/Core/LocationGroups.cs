using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Locations.Core;

/// <summary>
/// The named groups of the game's own locations that <c>keepDefaultLocations</c> accepts as <c>@name</c>. The names are the locations' prefab names (<c>ZoneLocation.m_prefabName</c>) in Valheim 1.0.17, with their
/// quantity at a 10 km radius in brackets (a name the running game lacks is ignored):
/// <c>@crypts</c> = Crypt2 (200), Crypt3 (200), Crypt4 (200), SunkenCrypt4 (175), HalfBurried_ForestCrypt (disabled in 1.0.17);
/// <c>@dungeons</c> = @crypts + TrollCave02 (200), MountainCave02 (120), BearCave (50), Mistlands_DvergrTownEntrance1 (120), Mistlands_DvergrTownEntrance2 (120), TheHole01 (40), MorkBorg (40), MorgenHole1 (40), MorgenHole2 (40),
/// MorgenHole3 (40). Boss and unique rooms (Mistlands_DvergrBossEntrance1, DN_Bossroom, PlaceofMystery*, Hildir_*) are NOT in @dungeons: name them to keep them.
/// Small and public on purpose: the dungeon module builds on these sets.
/// </summary>
public static class LocationGroups
{
    private static readonly string[] CryptNames =
    {
        "Crypt2", "Crypt3", "Crypt4", "SunkenCrypt4", "HalfBurried_ForestCrypt",
    };

    private static readonly string[] OtherDungeonNames =
    {
        "TrollCave02", "MountainCave02", "BearCave", "Mistlands_DvergrTownEntrance1", "Mistlands_DvergrTownEntrance2",
        "TheHole01", "MorkBorg", "MorgenHole1", "MorgenHole2", "MorgenHole3",
    };

    public const string Crypts = "@crypts";
    public const string Dungeons = "@dungeons";

    /// <summary>The group names, in the order a message lists them.</summary>
    public static IReadOnlyList<string> Names { get; } = new[] { Crypts, Dungeons };

    /// <summary>The prefab names of a group (case-insensitive group name, with or without the @), or null for an unknown group.</summary>
    public static IReadOnlyList<string>? Members(string group)
    {
        if (string.IsNullOrWhiteSpace(group)) return null;
        string g = group.Trim().TrimStart('@');
        if (g.Equals("crypts", StringComparison.OrdinalIgnoreCase)) return CryptNames;
        if (g.Equals("dungeons", StringComparison.OrdinalIgnoreCase))
        {
            var all = new List<string>(CryptNames);
            all.AddRange(OtherDungeonNames);
            return all;
        }
        return null;
    }

    /// <summary>True when the prefab name is one of the game's dungeon entrances (@dungeons).</summary>
    public static bool IsDungeon(string? prefabName) => Contains(Dungeons, prefabName);

    /// <summary>True when the prefab name is one of the game's crypts (@crypts).</summary>
    public static bool IsCrypt(string? prefabName) => Contains(Crypts, prefabName);

    private static bool Contains(string group, string? prefabName)
    {
        if (string.IsNullOrEmpty(prefabName)) return false;
        IReadOnlyList<string>? members = Members(group);
        if (members == null) return false;
        for (int i = 0; i < members.Count; i++)
            if (string.Equals(members[i], prefabName, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

/// <summary>
/// Which of the game's own locations <c>skipDefaultLocations</c> leaves in place: a list of names (ordinal, ignoring case), wildcards in the spawn-legend style of Better Continents 10 (<c>prefix*</c>, <c>*suffix</c>,
/// <c>*part*</c>, <c>prefix*suffix</c>, case-insensitive) and <c>@groups</c> (<see cref="LocationGroups"/>). Pure; immutable.
/// </summary>
public sealed class KeepRules
{
    private readonly string[] names;
    private readonly string[] patterns;

    /// <summary>The tokens as written (blank ones dropped), for messages and the Studio.</summary>
    public IReadOnlyList<string> Tokens { get; }

    /// <summary>Problems found while reading (an unknown @group).</summary>
    public IReadOnlyList<string> Problems { get; }

    public static readonly KeepRules None = new KeepRules(new string[0]);

    public KeepRules(IEnumerable<string>? tokens)
    {
        var tokenList = new List<string>();
        var nameList = new List<string>();
        var patternList = new List<string>();
        var problems = new List<string>();
        if (tokens != null)
        {
            foreach (string raw in tokens)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string t = raw.Trim();
                tokenList.Add(t);
                if (t[0] == '@')
                {
                    IReadOnlyList<string>? members = LocationGroups.Members(t);
                    if (members == null) problems.Add($"keepDefaultLocations: '{t}' is not a group (known: {string.Join(", ", LocationGroups.Names)}); ignored.");
                    else nameList.AddRange(members);
                }
                else if (t.IndexOf('*') >= 0) patternList.Add(t);
                else nameList.Add(t);
            }
        }
        Tokens = tokenList;
        Problems = problems;
        names = nameList.ToArray();
        patterns = patternList.ToArray();
    }

    /// <summary>True when the location (by prefab name) is kept.</summary>
    public bool Keeps(string? prefabName)
    {
        if (string.IsNullOrEmpty(prefabName)) return false;
        for (int i = 0; i < names.Length; i++)
            if (string.Equals(names[i], prefabName, StringComparison.OrdinalIgnoreCase)) return true;
        for (int i = 0; i < patterns.Length; i++)
            if (Glob(patterns[i], prefabName!)) return true;
        return false;
    }

    /// <summary>Case-insensitive match with '*' standing for any run of characters (none included).</summary>
    internal static bool Glob(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (p < pattern.Length && char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t]))
            {
                p++;
                t++;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}

/// <summary>What <c>skipDefaultLocations</c> does to the game's location list, as three plain values (pure; the game side is <see cref="DefaultLocationSkip"/>).</summary>
public sealed class SkipPlan
{
    public static readonly SkipPlan Off = new SkipPlan(false, KeepRules.None, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));

    public bool Skip { get; }
    public KeepRules Keep { get; }
    /// <summary>Explicit counts of kept locations (prefab name, any case); they win over quantityScale.</summary>
    public IReadOnlyDictionary<string, int> Quantities { get; }

    public SkipPlan(bool skip, KeepRules keep, IReadOnlyDictionary<string, int> quantities)
    {
        Skip = skip;
        Keep = keep;
        Quantities = quantities;
    }

    /// <summary>What happens to one location.</summary>
    public enum Action
    {
        /// <summary>Not touched (not skipping, or a disabled / zero-count location).</summary>
        None,
        /// <summary>Kept at its (scaled) count.</summary>
        Keep,
        /// <summary>Kept at an explicit count.</summary>
        SetCount,
        /// <summary>Skipped: its count becomes 0 after the pins and seeds are placed.</summary>
        Skip,
    }

    /// <summary>
    /// The decision for a location: <paramref name="enabled"/> and <paramref name="quantity"/> are its game values at this moment (after quantityScale). The start temple is never skipped. A location that is
    /// disabled or has a count of 0 is left alone.
    /// </summary>
    public Action Decide(string? prefabName, bool enabled, int quantity, out int count)
    {
        count = quantity;
        if (!Skip || !enabled || quantity == 0) return Action.None;
        if (string.Equals(prefabName, "StartTemple", StringComparison.OrdinalIgnoreCase)) return Action.Keep;
        if (Keep.Keeps(prefabName))
        {
            if (prefabName != null && Quantities.TryGetValue(prefabName, out int explicitCount) && explicitCount > 0)
            {
                count = explicitCount;
                return Action.SetCount;
            }
            return Action.Keep;
        }
        count = 0;
        return Action.Skip;
    }
}
