using System;
using System.Collections.Generic;
using System.Linq;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Locations.Core;

/// <summary>
/// The console commands of BetterLocations. They run where the world is (single player, the host, a dedicated server; an admin's client sends them there):
/// <list type="bullet">
/// <item><c>bw_pins [status | list | apply [force]]</c>: the location map. <c>status</c> says what the last pass did; <c>apply</c> reads the files again and puts the pins into the running world, in zones nobody has
/// generated; <c>apply force</c> also resets the generated zones a pin falls in (the zone regenerator; protected zones stay skipped and are reported).</item>
/// <item><c>bw_pins locs | bosses | show [names] | hide [names]</c>: Better Continents' <c>bc locs/bosses/show/hide</c> (<see cref="LocationShowPins"/>): the count of each location, and local map pins on them.</item>
/// <item><c>bw_zonesreset dungeons | crypts | &lt;name, wildcard or @group&gt; [all]</c>: resets the zones that hold those locations (the zone regenerator resets a zone together with its dungeon interior). Manual: a timed or
/// "nobody inside" reset is not done here. Without <c>all</c> only locations that have been generated (visited) are reset.</item>
/// </list>
/// </summary>
internal static class LocationConsole
{
    private static bool completedHooked;

    internal static void Register()
    {
        MapsConsole.Register("bw_pins", "The location map (locationmap.png) and the world's locations: bw_pins [status | list | apply [force] | locs | bosses | show [names] | hide [names]]", Pins);
        MapsConsole.Register("bw_zonesreset", "Reset the zones of some locations, dungeon interiors included: bw_zonesreset dungeons | crypts | <name, wildcard or @group> [all]", ZonesReset);
    }

    private static bool NeedWorld(Action<string> say, out ZoneSystem? zs)
    {
        zs = ZoneSystem.instance;
        if (zs == null || !WorldConfigStore.InWorld) { say("No world is loaded."); return false; }
        if (WorldConfigStore.IsRemoteClient) { say("This runs on the server; type it as an admin (the command is sent there)."); return false; }
        return true;
    }

    private static void Pins(string[] args, Action<string> say)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        if (sub == "status" || sub == "list")
        {
            foreach (string line in LocationMapPass.StatusLines(sub == "list")) say(line);
            if (DefaultLocationSkip.LastSummary.Length > 0) say(DefaultLocationSkip.LastSummary);
            if (sub == "list")
            {
                IReadOnlyList<PlacedPin> pins = LocationMapPass.PlacedPins();
                foreach (IGrouping<string, PlacedPin> g in pins.GroupBy(p => p.PrefabName).OrderBy(g => g.Key, StringComparer.Ordinal))
                    say($"  {g.Key}: {g.Count()} pin(s)" + (g.Count() <= 3 ? " at " + string.Join(", ", g.Select(p => $"({p.X:F0}, {p.Z:F0})")) : ""));
            }
            return;
        }
        if (sub == "apply")
        {
            if (!NeedWorld(say, out ZoneSystem? zs)) return;
            if (!zs!.LocationsGenerated)
            {
                say("This world's locations have not been generated yet: the location map is used when they are.");
                return;
            }
            bool force = args.Length > 1 && args[1].Equals("force", StringComparison.OrdinalIgnoreCase);
            LocationMapPass.Summary s = LocationMapPass.ApplyLive(zs, force, say);
            say(s.ToString());
            foreach (string line in s.Lines.Take(12)) say("  " + line);
            if (s.NeedForce > 0 && !force) say("  Pins in zones that players have generated were left alone. bw_pins apply force resets those zones (protected ones are skipped) and puts the pins in.");
            return;
        }
        if (sub == "locs" || sub == "bosses" || sub == "show" || sub == "hide")
        {
            if (!NeedWorld(say, out ZoneSystem? zs)) return;
            var filters = new List<string>();
            for (int i = 1; i < args.Length; i++)
                if (!string.IsNullOrWhiteSpace(args[i])) filters.Add(args[i].Trim());
            if (sub == "locs") LocationShowPins.Locs(zs!, say);
            else if (sub == "bosses") LocationShowPins.Show(zs!, LocationShowPins.Bosses, say);
            else if (sub == "show") LocationShowPins.Show(zs!, filters, say);
            else LocationShowPins.Hide(filters, say);
            return;
        }
        say("bw_pins [status | list | apply [force] | locs | bosses | show [names] | hide [names]]");
    }

    private static void ZonesReset(string[] args, Action<string> say)
    {
        if (args.Length == 0) { say("bw_zonesreset dungeons | crypts | <name, wildcard or @group> [all]"); return; }
        if (!NeedWorld(say, out ZoneSystem? zs)) return;
        bool all = args.Length > 1 && args[args.Length - 1].Equals("all", StringComparison.OrdinalIgnoreCase);
        string what = args[0].Trim();
        string token = what.Equals("dungeons", StringComparison.OrdinalIgnoreCase) ? LocationGroups.Dungeons
            : what.Equals("crypts", StringComparison.OrdinalIgnoreCase) ? LocationGroups.Crypts : what;
        var rules = new KeepRules(new[] { token });
        foreach (string p in rules.Problems) say(p);
        List<Vector2s> zones = LocationApi.ZonesOfLocations(rules.Keeps, placedOnly: !all);
        if (zones.Count == 0)
        {
            say($"No {(all ? "" : "generated ")}location matches '{what}'.");
            return;
        }
        if (!completedHooked)
        {
            completedHooked = true;
            ZoneRegenerator.Completed += r => LocationFilterEngine.Log?.LogInfo($"[BetterLocations] Zone reset #{r.TicketId} ({r.Reason}): {r.Summary}");
        }
        RegenTicket ticket = ZoneRegenerator.Request(zones.Distinct().ToList(), "bw_zonesreset " + what);
        say(ticket.State == RegenState.Rejected
            ? $"The zone reset was refused: {ticket.Message}"
            : $"Zone reset #{ticket.Id} requested for {zones.Distinct().Count()} zone(s) of {what}; the report is in the log when it completes.");
    }
}
