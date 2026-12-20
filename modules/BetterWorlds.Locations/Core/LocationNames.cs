using System;
using System.Collections.Generic;
using BetterWorlds.Locations.Patches;

namespace BetterWorlds.Locations.Core;

/// <summary>
/// Which of the game's locations a name in a location map's legend stands for. Better Continents matches <c>ZoneLocation.m_prefabName</c> exactly and drops a name that matches nothing without a word, which hides a
/// misspelt alias; here the name is looked up in four steps (the first that finds an enabled location with a count above 0 wins):
/// <list type="number">
/// <item><c>m_prefabName</c>, ordinal; (2) the prefab's own name (<c>m_prefab.Name</c>, what <see cref="LocationSeeder.LocationName"/> uses); (3) the same two without regard to case; (4) the alias table
/// <see cref="LocationSeeder.Aliases"/> (<c>Moder</c>, <c>Crypt1</c>, <c>Haldor</c>...).</item>
/// </list>
/// A mod's own locations (VALtima's <c>VALtima_Dungeon</c> and the like, cloned from donors when the game sets its locations up) match in step 1. Built once per pass from the location list.
/// </summary>
internal sealed class LocationIndex
{
    private readonly Dictionary<string, ZoneSystem.ZoneLocation> byPrefabName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ZoneSystem.ZoneLocation> byAssetName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ZoneSystem.ZoneLocation> byPrefabNameCi = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ZoneSystem.ZoneLocation> byAssetNameCi = new(StringComparer.OrdinalIgnoreCase);
    public int Count { get; }

    public LocationIndex(IEnumerable<ZoneSystem.ZoneLocation> locations, Func<ZoneSystem.ZoneLocation, bool> eligible)
    {
        foreach (ZoneSystem.ZoneLocation l in locations)
        {
            if (l == null || !eligible(l)) continue;
            string a = l.m_prefabName ?? "";
            string b = LocationSeeder.LocationName(l);
            if (a.Length > 0) { AddFirst(byPrefabName, a, l); AddFirst(byPrefabNameCi, a, l); }
            if (b.Length > 0) { AddFirst(byAssetName, b, l); AddFirst(byAssetNameCi, b, l); }
            Count++;
        }
    }

    // (net4.8 has no Dictionary.TryAdd) the first location of a name wins
    private static void AddFirst(Dictionary<string, ZoneSystem.ZoneLocation> d, string key, ZoneSystem.ZoneLocation l)
    {
        if (!d.ContainsKey(key)) d[key] = l;
    }

    /// <summary>The location a name stands for, or null. <paramref name="how"/> says which step found it ("name", "prefab", "case-insensitive", "alias X").</summary>
    public ZoneSystem.ZoneLocation? Resolve(string name, out string how)
    {
        how = "";
        if (string.IsNullOrWhiteSpace(name)) return null;
        string n = name.Trim();
        if (byPrefabName.TryGetValue(n, out ZoneSystem.ZoneLocation? l)) { how = "name"; return l; }
        if (byAssetName.TryGetValue(n, out l)) { how = "prefab"; return l; }
        if (byPrefabNameCi.TryGetValue(n, out l)) { how = "case-insensitive"; return l; }
        if (byAssetNameCi.TryGetValue(n, out l)) { how = "case-insensitive"; return l; }
        if (LocationSeeder.Aliases.TryGetValue(n, out string? real))
        {
            if (byPrefabName.TryGetValue(real, out l) || byAssetName.TryGetValue(real, out l) || byPrefabNameCi.TryGetValue(real, out l) || byAssetNameCi.TryGetValue(real, out l))
            {
                how = "alias of " + real;
                return l;
            }
        }
        return null;
    }

    /// <summary>The names the index knows (for a "did you mean" hint).</summary>
    public IEnumerable<string> Names
    {
        get
        {
            foreach (string k in byPrefabName.Keys) yield return k;
        }
    }
}
