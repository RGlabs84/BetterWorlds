// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Maps;
using BetterWorlds.Locations.Patches;
using UnityEngine;

namespace BetterWorlds.Locations.Core;

/// <summary>
/// The location map's pass (MAPS-DESIGN 3.1), run inside the one <c>ClearNonPlacedLocations</c> postfix when a world's locations are generated: the start position override first (so no pin takes its zone), then
/// every pin of the map, in Better Continents' order (location list order with the prioritised first, the pins of one location in the order they were dealt), each registered through the game's own
/// <c>RegisterLocation(location, position, false)</c> with <c>y = GetHeight(x, z)</c> and none of the count, biome, altitude or radius rules ("exact pins"). A pin is skipped, with a named reason, when its zone
/// holds a location already (the game keeps one per 64 m zone), when its point is beyond the world's total radius (the zone has no sector) or when it is not finite. A pin of a name that is no enabled location is
/// reported once with a "did you mean" hint, where Better Continents drops it silently.
/// The same plan serves <c>bw_pins apply</c> on a live world (<see cref="ApplyLive"/>): pins go into zones nobody has generated; with <c>force</c> a generated zone is reset by the zone regenerator first.
/// </summary>
internal static class LocationMapPass
{
    internal const string LedgerFile = "locationmap_state.json";
    private const int MaxWarningsPerRun = 40;

    /// <summary>One pin turned into a place in the world.</summary>
    internal sealed class Planned
    {
        public string Name = "";
        public ZoneSystem.ZoneLocation Location = null!;
        public MapPin Pin;
        public Vector3 Position;
        public Vector2s Zone;
    }

    /// <summary>What a pass did, for the log, the console and the Locations tab.</summary>
    internal sealed class Summary
    {
        public string Source = "";
        public int PinsInMap, Names, Placed, Skipped, Unresolved, AlreadyThere, Moved, NeedForce, Regenerating;
        public string? Start;
        public readonly List<string> Lines = new List<string>();
        public DateTime At = DateTime.Now;

        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.Append($"Location map {Source}: {PinsInMap} pin(s) of {Names} name(s): {Placed} placed, {Skipped} skipped");
            if (Unresolved > 0) sb.Append($", {Unresolved} of a name that is no enabled location");
            if (AlreadyThere > 0) sb.Append($", {AlreadyThere} already in place");
            if (Moved > 0) sb.Append($", {Moved} moved");
            if (NeedForce > 0) sb.Append($", {NeedForce} in zones players have generated (bw_pins apply force)");
            if (Regenerating > 0) sb.Append($", {Regenerating} waiting for the zone reset");
            if (Start != null) sb.Append($"; start at {Start}");
            return sb.ToString();
        }
    }

    /// <summary>The last pass (generation or apply), or null.</summary>
    internal static Summary? Last { get; private set; }

    /// <summary>Set when the location map's files changed on disk after the pins were read (design mode shows "pins changed: run Apply").</summary>
    internal static bool FilesChanged { get; set; }

    private static readonly List<string> LastLedger = new List<string>();

    // ---- the plan ----------------------------------------------------------------------------------------------------------------

    /// <summary>Turns the map's pins into places in the world. Locations are matched with <paramref name="eligible"/>.</summary>
    internal static List<Planned> Plan(ZoneSystem zs, LocationMapLoad load, MapSquare square, Func<ZoneSystem.ZoneLocation, bool> eligible, Summary summary, bool quiet)
    {
        var plan = new List<Planned>();
        LocationMapPins? pins = load.Pins;
        if (pins == null) return plan;
        summary.PinsInMap = pins.PinCount;
        summary.Names = pins.Names.Count;
        var index = new LocationIndex(zs.m_locations, eligible);
        var byLocation = new Dictionary<ZoneSystem.ZoneLocation, List<Planned>>();
        var log = LocationFilterEngine.Log;
        foreach (string name in pins.Names)
        {
            List<MapPin> list = pins.ByName[name];
            ZoneSystem.ZoneLocation? loc = index.Resolve(name, out string how);
            if (loc == null)
            {
                summary.Unresolved += list.Count;
                string line = $"Location map: '{name}' ({list.Count} pin(s)) is not an enabled location in this game, so those pins are dropped. {LocationSeeder.Suggest(name, index.Names)}";
                summary.Lines.Add(line);
                if (!quiet) log?.LogWarning("[BetterLocations] " + line);
                continue;
            }
            if (how.StartsWith("case", StringComparison.Ordinal) || how.StartsWith("alias", StringComparison.Ordinal))
            {
                string line = $"Location map: '{name}' is read as {LocationSeeder.LocationName(loc)} ({how}).";
                summary.Lines.Add(line);
                if (!quiet) log?.LogInfo("[BetterLocations] " + line);
            }
            if (!byLocation.TryGetValue(loc, out List<Planned>? mine))
            {
                mine = new List<Planned>();
                byLocation[loc] = mine;
            }
            foreach (MapPin pin in list)
            {
                float wx = (pin.NormX - 0.5f) * square.TotalSize;
                float wz = (pin.NormY - 0.5f) * square.TotalSize;
                mine.Add(new Planned { Name = name, Location = loc, Pin = pin, Position = new Vector3(wx, 0f, wz) });
            }
        }
        // Better Continents' order: the location list, the prioritised first (a stable sort); the start's own pins before any other (nothing may take its zone).
        foreach (ZoneSystem.ZoneLocation loc in zs.m_locations.Where(eligible).OrderByDescending(l => IsStart(l)).ThenByDescending(l => l.m_prioritized))
            if (byLocation.TryGetValue(loc, out List<Planned>? mine))
                plan.AddRange(mine);
        return plan;
    }

    private static bool IsStart(ZoneSystem.ZoneLocation l) => string.Equals(l.m_prefabName, "StartTemple", StringComparison.Ordinal);

    // ---- generation ----------------------------------------------------------------------------------------------------------------

    /// <summary>The pass at world generation: start position, then the map's pins. Called by the <c>ClearNonPlacedLocations</c> postfix; never throws.</summary>
    internal static void RunAtGeneration(ZoneSystem zs)
    {
        var log = LocationFilterEngine.Log;
        try
        {
            MapCfg cfg = MapCfg.ForWorld();
            bool overrideStart = cfg.TryBool(MapCfg.OverrideStartPosition, out bool o) && o;
            LocationMapLoad load = LocationMapSource.Exists() ? LocationMapSource.Get() : new LocationMapLoad();
            foreach (MapNote n in load.Notes) Say(log, n);
            if (load.Problem != null) log?.LogError("[BetterLocations] " + load.Problem + " The location map is not used.");
            if (!overrideStart && !load.Usable)
            {
                Last = null;
                return;
            }

            var summary = new Summary { Source = load.Usable ? $"{LocationMapSource.PictureFile} ({load.Size} x {load.Size})" : "(none)" };
            MapSquare square = MapSquare.Resolve(cfg, out string? squareProblem);
            if (squareProblem != null) log?.LogWarning("[BetterLocations] " + squareProblem);
            Func<ZoneSystem.ZoneLocation, bool> eligible = l => l != null && l.m_enable && l.m_quantity != 0;

            LocationFilterEngine.Seeding = true;
            try
            {
                bool startPlaced = false;
                if (overrideStart) startPlaced = OverrideStart(zs, cfg, eligible, summary);
                List<Planned> plan = Plan(zs, load, square, eligible, summary, quiet: false);
                int warned = 0;
                var ledger = new List<string>();
                foreach (Planned p in plan)
                {
                    if (startPlaced && IsStart(p.Location))
                    {
                        summary.Skipped++;
                        summary.Lines.Add($"Location map: a StartTemple pin is ignored because the start position override is set.");
                        continue;
                    }
                    if (!TryPlace(zs, p, out string? why))
                    {
                        summary.Skipped++;
                        string line = $"Location map: {p.Name} at ({p.Position.x:F0}, {p.Position.z:F0}) was NOT placed: {why}";
                        summary.Lines.Add(line);
                        if (warned++ < MaxWarningsPerRun) log?.LogWarning("[BetterLocations] " + line);
                        continue;
                    }
                    summary.Placed++;
                    ledger.Add(Ledger(p));
                }
                if (warned > MaxWarningsPerRun) log?.LogWarning($"[BetterLocations] ... and {warned - MaxWarningsPerRun} more pin(s) were not placed (the Locations tab lists them).");
                WriteLedger(ledger);
            }
            finally
            {
                LocationFilterEngine.Seeding = false;
            }
            Last = summary;
            FilesChanged = false;
            log?.LogInfo("[BetterLocations] " + summary);
        }
        catch (Exception ex)
        {
            log?.LogError($"[BetterLocations] The location map pass failed: {ex}");
        }
    }

    private static bool OverrideStart(ZoneSystem zs, MapCfg cfg, Func<ZoneSystem.ZoneLocation, bool> eligible, Summary summary)
    {
        var log = LocationFilterEngine.Log;
        ZoneSystem.ZoneLocation? start = zs.m_locations.FirstOrDefault(l => eligible(l) && IsStart(l));
        if (start == null)
        {
            log?.LogWarning("[BetterLocations] The start position override was NOT applied: the game has no enabled StartTemple location.");
            return false;
        }
        cfg.TryFloat(MapCfg.StartPositionX, out float x);
        cfg.TryFloat(MapCfg.StartPositionY, out float z);
        float limit = WorldSize.Current.TotalRadius;
        if (!MapMath.IsFinite(x) || !MapMath.IsFinite(z) || Math.Sqrt((double)x * x + (double)z * z) > limit)
        {
            log?.LogError($"[BetterLocations] The start position override was NOT applied: ({x:F0}, {z:F0}) is outside the world (radius {limit:0} m).");
            return false;
        }
        float y = WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(x, z) : 30f;
        var position = new Vector3(x, y, z);
        if (!TryRegister(zs, start, position, out string holder))
        {
            log?.LogError($"[BetterLocations] The start position override was NOT applied: {position} is in zone {ZoneSystem.GetZone(position)}, which already holds {holder}, and the game keeps one location per zone, so it places the start itself. Move the start position or {holder}.");
            return false;
        }
        summary.Start = $"({position.x:F0}, {position.z:F0})";
        log?.LogInfo($"[BetterLocations] Start position overridden: set to {position}.");
        return true;
    }

    private static bool TryPlace(ZoneSystem zs, Planned p, out string? why)
    {
        why = null;
        float x = p.Position.x, z = p.Position.z;
        if (!MapMath.IsFinite(x) || !MapMath.IsFinite(z)) { why = "its position is not a number"; return false; }
        float limit = WorldSize.Current.TotalRadius;
        if (Math.Sqrt((double)x * x + (double)z * z) > limit) { why = $"it is outside the world (radius {limit:0} m)"; return false; }
        float y = WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(x, z) : 30f;
        p.Position = new Vector3(x, y, z);
        p.Zone = ZoneSystem.GetZone(p.Position);
        if (!TryRegister(zs, p.Location, p.Position, out string holder)) { why = $"its zone {p.Zone} already holds {holder} (the game keeps one location per zone)"; return false; }
        return true;
    }

    /// <summary>ZoneSystem.RegisterLocation, unless the zone already holds a location, which the game would keep (dropping this one with only "Location already exist in zone"): then false, and that location's name.</summary>
    internal static bool TryRegister(ZoneSystem zs, ZoneSystem.ZoneLocation loc, Vector3 position, out string holder)
    {
        if (zs.m_locationInstances.TryGetValue(ZoneSystem.GetZone(position), out ZoneSystem.LocationInstance there))
        {
            holder = there.m_location != null ? LocationSeeder.LocationName(there.m_location) : "another location";
            return false;
        }
        holder = "";
        zs.RegisterLocation(loc, position, false);
        return true;
    }

    private static void Say(BepInEx.Logging.ManualLogSource? log, MapNote n)
    {
        string text = "[BetterLocations] " + n.Text;
        switch (n.Level)
        {
            case MapNoteLevel.Error: log?.LogError(text); break;
            case MapNoteLevel.Warning: log?.LogWarning(text); break;
            default: log?.LogInfo(text); break;
        }
    }

    // ---- the ledger: where the last pass put pins (so a live apply can move a pin that was edited) ----------------------------

    private static string Ledger(Planned p)
        => string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2:R}|{3:R}", p.Location.m_prefabName ?? p.Name, p.Name, p.Position.x, p.Position.z);

    private static void WriteLedger(List<string> entries)
    {
        LastLedger.Clear();
        LastLedger.AddRange(entries);
        try
        {
            if (WorldConfigStore.ActiveWorldDir == null || WorldConfigStore.IsRemoteClient) return;
            WorldConfigStore.WriteText(LedgerFile, BetterJson.ToJson(new LedgerDto { pins = entries }, true));
        }
        catch (Exception ex)
        {
            LocationFilterEngine.Log?.LogWarning($"[BetterLocations] The pin ledger could not be written: {ex.Message}");
        }
    }

    private static List<string> ReadLedger()
    {
        if (LastLedger.Count > 0) return new List<string>(LastLedger);
        try
        {
            string? text = WorldConfigStore.ReadText(LedgerFile);
            if (text != null && BetterJson.TryDeserialize(text, out LedgerDto? dto, out _) && dto?.pins != null) return dto.pins;
        }
        catch (Exception) { /* no ledger: nothing can be moved */ }
        return new List<string>();
    }

    [Serializable]
    private sealed class LedgerDto
    {
        public List<string> pins = new List<string>();
    }

    internal static void Reset()
    {
        Last = null;
        FilesChanged = false;
        LastLedger.Clear();
        Pending.Clear();
    }

    // ---- bw_pins apply (a live world) --------------------------------------------------------------------------------------------

    private sealed class PendingForce
    {
        public int TicketId;
        public List<Planned> Pins = new List<Planned>();
    }

    private static readonly List<PendingForce> Pending = new List<PendingForce>();
    private static bool subscribed;

    /// <summary>
    /// Reads the location map again and puts its pins into the running world: a pin whose zone nobody has generated is registered (a pin an earlier run of the map put elsewhere and that has not been visited is moved);
    /// a pin in a generated zone is reported, and with <paramref name="force"/> its zone is reset by the zone regenerator first (protected zones stay skipped and are reported). Host and single player only.
    /// </summary>
    internal static Summary ApplyLive(ZoneSystem zs, bool force, Action<string> say)
    {
        var summary = new Summary();
        var log = LocationFilterEngine.Log;
        LocationMapSource.Reset();
        LocationMapLoad load = LocationMapSource.Get();
        foreach (MapNote n in load.Notes) Say(log, n);
        if (!load.Usable)
        {
            say(load.Problem ?? $"The world has no {LocationMapSource.PictureFile}.");
            return summary;
        }
        MapCfg cfg = MapCfg.ForWorld();
        MapSquare square = MapSquare.Resolve(cfg);
        summary.Source = $"{LocationMapSource.PictureFile} ({load.Size} x {load.Size})";
        // (a location a default-location skip set to 0 still takes pins)
        Func<ZoneSystem.ZoneLocation, bool> eligible = l => l != null && l.m_enable && (l.m_quantity != 0 || DefaultLocationSkip.WasSkipped(l));
        List<Planned> plan = Plan(zs, load, square, eligible, summary, quiet: false);

        var ledger = ReadLedger();
        var ledgerByZone = new Dictionary<Vector2s, string>();
        foreach (string entry in ledger)
        {
            string[] parts = entry.Split('|');
            if (parts.Length < 4) continue;
            if (!float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float lx) || !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float lz)) continue;
            ledgerByZone[ZoneSystem.GetZone(new Vector3(lx, 0f, lz))] = parts[0];
        }

        var forceZones = new List<Planned>();
        var newLedger = new List<string>();
        var claimed = new HashSet<Vector2s>();
        LocationFilterEngine.Seeding = true;
        try
        {
            int warned = 0;
            foreach (Planned p in plan)
            {
                float y = WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(p.Position.x, p.Position.z) : 30f;
                p.Position = new Vector3(p.Position.x, y, p.Position.z);
                p.Zone = ZoneSystem.GetZone(p.Position);
                float limit = WorldSize.Current.TotalRadius;
                if (!MapMath.IsFinite(p.Position.x) || !MapMath.IsFinite(p.Position.z) || Math.Sqrt((double)p.Position.x * p.Position.x + (double)p.Position.z * p.Position.z) > limit)
                {
                    summary.Skipped++;
                    continue;
                }
                claimed.Add(p.Zone);
                if (zs.IsZoneGenerated(p.Zone))
                {
                    if (zs.m_locationInstances.TryGetValue(p.Zone, out ZoneSystem.LocationInstance placed) && SameLocation(placed.m_location, p.Location) && Near(placed.m_position, p.Position))
                    {
                        summary.AlreadyThere++;
                        newLedger.Add(Ledger(p));
                        continue;
                    }
                    if (force) forceZones.Add(p);
                    else summary.NeedForce++;
                    continue;
                }
                if (zs.m_locationInstances.TryGetValue(p.Zone, out ZoneSystem.LocationInstance there))
                {
                    if (SameLocation(there.m_location, p.Location) && Near(there.m_position, p.Position))
                    {
                        summary.AlreadyThere++;
                        newLedger.Add(Ledger(p));
                        continue;
                    }
                    // A pin an earlier run of the map put here is replaced (the map was edited); anything else the game placed here stays.
                    if (!there.m_placed && ledgerByZone.ContainsKey(p.Zone) && Unregister(zs, p.Zone))
                        summary.Moved++;
                    else
                    {
                        summary.Skipped++;
                        string line = $"Location map: {p.Name} at ({p.Position.x:F0}, {p.Position.z:F0}) was NOT placed: its zone {p.Zone} already holds {LocationSeeder.LocationName(there.m_location)}.";
                        summary.Lines.Add(line);
                        if (warned++ < MaxWarningsPerRun) log?.LogWarning("[BetterLocations] " + line);
                        continue;
                    }
                }
                zs.RegisterLocation(p.Location, p.Position, false);
                summary.Placed++;
                newLedger.Add(Ledger(p));
            }
            // A pin the map no longer has, in a zone nobody has visited: take it back.
            foreach (KeyValuePair<Vector2s, string> kv in ledgerByZone)
            {
                if (claimed.Contains(kv.Key) || zs.IsZoneGenerated(kv.Key)) continue;
                if (zs.m_locationInstances.TryGetValue(kv.Key, out ZoneSystem.LocationInstance old) && !old.m_placed
                    && string.Equals(old.m_location?.m_prefabName, kv.Value, StringComparison.Ordinal) && Unregister(zs, kv.Key))
                    summary.Moved++;
            }
        }
        finally
        {
            LocationFilterEngine.Seeding = false;
        }

        if (forceZones.Count > 0)
        {
            RegenTicket ticket = ZoneRegenerator.Request(forceZones.Select(f => f.Zone).Distinct().ToList(), "bw_pins apply force");
            if (ticket.State == RegenState.Rejected)
            {
                summary.NeedForce += forceZones.Count;
                say($"The zone reset was refused: {ticket.Message}");
            }
            else
            {
                summary.Regenerating = forceZones.Count;
                Subscribe();
                Pending.Add(new PendingForce { TicketId = ticket.Id, Pins = forceZones });
            }
        }
        // (the ledger keeps the pins of generated zones that were reset when their reset completes)
        WriteLedger(MergeLedger(newLedger, forceZones));
        Last = summary;
        FilesChanged = false;
        log?.LogInfo("[BetterLocations] " + summary);
        return summary;
    }

    private static List<string> MergeLedger(List<string> placed, List<Planned> waiting)
    {
        var all = new List<string>(placed);
        foreach (Planned p in waiting) all.Add(Ledger(p));
        return all;
    }

    private static void Subscribe()
    {
        if (subscribed) return;
        subscribed = true;
        ZoneRegenerator.Completed += OnRegenCompleted;
    }

    // After the regenerator has reset a zone (the old location un-placed), the pin is registered in it, so the zone puts it there when it is next generated. A zone that is loaded around a player has been
    // generated again by the reset already, before this runs: it keeps what the reset made until it is reset again (leave and come back, then run bw_pins apply force again).
    private static void OnRegenCompleted(RegenReport report)
    {
        try
        {
            PendingForce? mine = Pending.FirstOrDefault(p => p.TicketId == report.TicketId);
            if (mine == null) return;
            Pending.Remove(mine);
            ZoneSystem? zs = ZoneSystem.instance;
            if (zs == null) return;
            var done = new HashSet<Vector2s>(report.ZonesReset);
            foreach (Vector2s z in report.ZonesCleared) done.Add(z);
            int placed = 0, skipped = 0;
            LocationFilterEngine.Seeding = true;
            try
            {
                foreach (Planned p in mine.Pins)
                {
                    if (!done.Contains(p.Zone)) { skipped++; continue; }
                    if (zs.m_locationInstances.ContainsKey(p.Zone)) Unregister(zs, p.Zone);
                    zs.RegisterLocation(p.Location, p.Position, false);
                    placed++;
                }
            }
            finally
            {
                LocationFilterEngine.Seeding = false;
            }
            LocationFilterEngine.Log?.LogInfo($"[BetterLocations] bw_pins apply force: {placed} pin(s) registered in the reset zones, {skipped} in zones the reset skipped (players' builds protect them; see the zone reset report).");
        }
        catch (Exception ex)
        {
            LocationFilterEngine.Log?.LogError($"[BetterLocations] bw_pins apply force could not finish: {ex.Message}");
        }
    }

    private static bool SameLocation(ZoneSystem.ZoneLocation? a, ZoneSystem.ZoneLocation? b)
        => a != null && b != null && (ReferenceEquals(a, b) || string.Equals(a.m_prefabName, b.m_prefabName, StringComparison.Ordinal));

    private static bool Near(Vector3 a, Vector3 b) => (a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z) < 1f;

    /// <summary>
    /// Takes an instance that is not yet placed out of the game's tables (the zone's entry and the three caches), the way the game's own clearing of non-placed locations does for all of them. False for a placed
    /// instance or none.
    /// </summary>
    internal static bool Unregister(ZoneSystem zs, Vector2s zone)
    {
        if (!zs.m_locationInstances.TryGetValue(zone, out ZoneSystem.LocationInstance inst) || inst.m_placed) return false;
        zs.m_locationInstances.Remove(zone);
        RemoveFrom(zs.m_locationIDCache, inst.m_location.m_prefab.m_assetID, inst);
        RemoveFrom(zs.m_locationGroupCache, inst.m_location.m_group, inst);
        RemoveFrom(zs.m_locationMaxGroupCache, inst.m_location.m_groupMax, inst);
        return true;
    }

    private static void RemoveFrom<TKey>(Dictionary<TKey, List<ZoneSystem.LocationInstance>> cache, TKey key, ZoneSystem.LocationInstance inst)
    {
        if (key == null || !cache.TryGetValue(key, out List<ZoneSystem.LocationInstance>? list)) return;
        for (int i = list.Count - 1; i >= 0; i--)
            if (ReferenceEquals(list[i].m_location, inst.m_location) && list[i].m_position == inst.m_position)
            {
                list.RemoveAt(i);
                return;
            }
    }

    /// <summary>The pins of the last pass as public values (the ledger).</summary>
    internal static IReadOnlyList<PlacedPin> PlacedPins()
    {
        var list = new List<PlacedPin>();
        foreach (string entry in ReadLedger())
        {
            string[] parts = entry.Split('|');
            if (parts.Length < 4) continue;
            if (!float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) || !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z)) continue;
            list.Add(new PlacedPin(parts[0], parts[1], x, z));
        }
        return list;
    }

    // ---- status ----------------------------------------------------------------------------------------------------------------------

    /// <summary>Lines for the console and the Locations tab.</summary>
    internal static List<string> StatusLines(bool listSkipped)
    {
        var lines = new List<string>();
        if (WorldConfigStore.IsRemoteClient) { lines.Add("The location map is read by the server; a client has nothing to show."); return lines; }
        lines.Add(LocationMapSource.Exists()
            ? $"{LocationMapSource.PictureFile}: in this world ({(WorldConfigStore.Exists(LocationMapSource.LegendFile) ? LocationMapSource.LegendFile : "built-in legend")})"
            : $"{LocationMapSource.PictureFile}: none in this world");
        if (Last == null) lines.Add("No pins have been placed in this session (they are placed when the world's locations are generated: a new world, genloc, or bw_pins apply).");
        else
        {
            lines.Add(Last.ToString());
            if (listSkipped) lines.AddRange(Last.Lines.Take(60));
        }
        if (FilesChanged) lines.Add("The location map changed on disk: run bw_pins apply to put the pins into this world.");
        return lines;
    }
}
