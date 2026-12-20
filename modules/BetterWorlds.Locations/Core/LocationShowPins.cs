// Derived from Better Continents 10 (LGPL-2.1): DebugUtils "bc locs", "bc bosses", "bc show", "bc hide" and GameUtils.ShowOnMap / HideOnMap.

using System;
using System.Collections.Generic;
using System.Linq;
using BetterWorlds.Locations.Patches;
using UnityEngine;

namespace BetterWorlds.Locations.Core;

/// <summary>
/// <c>bw_pins locs | bosses | show [names] | hide [names]</c>, Better Continents' <c>bc locs/bosses/show/hide</c>: how many of each location the world holds, and LOCAL map pins on the world's locations (as
/// <see cref="LocationPinManager"/>'s: <c>Minimap.AddPin(..., save: false)</c>, never saved, gone when the world closes). A filter word matches the start of a location's name, any case, as in Better
/// Continents. The pins need the locations and a map on one machine: single player or the host's own game (a dedicated server has no map, and a client is not told where the locations are).
/// <c>hide</c> removes only the pins these commands put up; the player's own pins stay.
/// </summary>
internal static class LocationShowPins
{
    /// <summary>Better Continents' list for <c>bc bosses</c> and the warnings of <c>bc locs</c>: the bosses, the start temple and the trader.</summary>
    internal static readonly string[] Bosses =
    {
        "StartTemple", "Eikthyrnir", "GDKing", "GoblinKing", "Bonemass", "Dragonqueen", "Vendor_BlackForest", "Mistlands_DvergrBossEntrance1"
    };

    private sealed class Shown
    {
        public string Name = "";
        public Minimap.PinData Pin = null!;
    }

    private static readonly List<Shown> Pins = new List<Shown>();

    /// <summary>Better Continents' filter: no word = every location; otherwise a location whose name starts with any of the words, any case.</summary>
    internal static bool Matches(string name, IReadOnlyList<string> filters)
    {
        if (filters == null || filters.Count == 0) return true;
        string lower = (name ?? "").ToLowerInvariant();
        foreach (string f in filters)
            if (lower.StartsWith((f ?? "").ToLowerInvariant(), StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>The lines of <c>bw_pins locs</c> for the names of a world's location instances: "Placed n Name locations" per name (ordinal order), then a warning for each boss the world has none of.</summary>
    internal static List<string> CountLines(IEnumerable<string> instanceNames)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string n in instanceNames)
        {
            string name = n ?? "";
            counts.TryGetValue(name, out int c);
            counts[name] = c + 1;
        }
        var lines = new List<string>();
        int total = 0;
        foreach (KeyValuePair<string, int> kv in counts.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            lines.Add($"Placed {kv.Value} {kv.Key} locations");
            total += kv.Value;
        }
        lines.Add($"{total} location(s) of {counts.Count} kind(s).");
        foreach (string boss in Bosses)
            if (!counts.ContainsKey(boss)) lines.Add($"WARNING: No {boss} generated");
        return lines;
    }

    private static string NameOf(ZoneSystem.LocationInstance li)
        => li.m_location != null ? (li.m_location.m_prefabName ?? LocationSeeder.LocationName(li.m_location)) : "";

    /// <summary><c>bw_pins locs</c>: the counts of the world's location instances (placed or not yet visited).</summary>
    internal static void Locs(ZoneSystem zs, Action<string> say)
    {
        foreach (string line in CountLines(zs.m_locationInstances.Values.Select(NameOf))) say(line);
    }

    private static bool NeedMap(Action<string> say, out Minimap? map)
    {
        map = Minimap.instance;
        if (map != null) return true;
        say("The location pins go on this machine's map: run it in single player or in the host's own game (a dedicated server has no map).");
        return false;
    }

    /// <summary><c>bw_pins show [names]</c> / <c>bw_pins bosses</c>: a pin "Name n" on every matching location, numbered per name in the world's order. A location already pinned by an earlier show keeps its pin.</summary>
    internal static void Show(ZoneSystem zs, IReadOnlyList<string> filters, Action<string> say)
    {
        if (!NeedMap(say, out Minimap? map)) return;
        Forget(map!);
        int added = 0, kinds = 0;
        foreach (IGrouping<string, ZoneSystem.LocationInstance> g in zs.m_locationInstances.Values.GroupBy(NameOf))
        {
            if (!Matches(g.Key, filters)) continue;
            kinds++;
            int idx = 0, here = 0;
            foreach (ZoneSystem.LocationInstance li in g)
            {
                string label = $"{g.Key} {idx++}";
                if (Pins.Any(p => p.Pin.m_name == label && p.Pin.m_pos == li.m_position)) continue;
                try
                {
                    Pins.Add(new Shown { Name = g.Key, Pin = map!.AddPin(li.m_position, Minimap.PinType.Icon3, label, save: false, isChecked: false) });
                    added++;
                    here++;
                }
                catch (Exception ex)
                {
                    LocationFilterEngine.Log?.LogWarning($"[BetterLocations] Could not add map pin '{label}': {ex.Message}");
                }
            }
            if (here > 0) LocationFilterEngine.Log?.LogInfo($"[BetterLocations] Marking {here} {g.Key} locations on the map");
        }
        say(kinds == 0
            ? (filters.Count == 0 ? "This world has no locations." : $"No location's name starts with {string.Join(" or ", filters)}.")
            : $"{added} pin(s) put on the map for {kinds} kind(s) of location (local to this game, not saved). bw_pins hide [names] takes them off.");
    }

    /// <summary><c>bw_pins hide [names]</c>: removes the pins <see cref="Show"/> put up, of the matching locations or of all; other pins stay.</summary>
    internal static void Hide(IReadOnlyList<string> filters, Action<string> say)
    {
        if (!NeedMap(say, out Minimap? map)) return;
        Forget(map!);
        int removed = 0;
        for (int i = Pins.Count - 1; i >= 0; i--)
        {
            if (!Matches(Pins[i].Name, filters)) continue;
            try { map!.RemovePin(Pins[i].Pin); }
            catch { /* already gone */ }
            Pins.RemoveAt(i);
            removed++;
        }
        say(removed == 0 ? "No location pins of bw_pins show / bosses to take off." : $"{removed} location pin(s) taken off the map.");
    }

    // The pins the map no longer has (Minimap.ClearPins on a profile load wipes every pin) are forgotten.
    private static void Forget(Minimap map)
    {
        try { Pins.RemoveAll(p => p.Pin == null || !map.m_pins.Contains(p.Pin)); }
        catch { Pins.Clear(); }
    }

    /// <summary>World change: removes the pins (when the map is still there) and forgets them.</summary>
    internal static void Reset()
    {
        Minimap? map = Minimap.instance;
        if (map != null)
            foreach (Shown s in Pins)
            {
                try { map.RemovePin(s.Pin); }
                catch { /* already gone */ }
            }
        Pins.Clear();
    }
}
