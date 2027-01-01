using System;
using System.Text;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Locations.UI;

/// <summary>
/// "Zone regeneration" section of the Locations tab. A thin view over the Director's <see cref="ZoneRegenerator"/>: it asks for zones, shows the
/// ticket's progress and the last report, and uses nothing but the public API and its events.
/// </summary>
internal static class ZoneRegenPanel
{
    private static int radius = 1;
    private static bool includeProtected;
    private static InvalidLocations invalidLocations = InvalidLocations.Skip;
    private static bool showSkipped;
    private static bool subscribed;
    private static string toast = "";
    private static float toastAt = -100f;

    private static void EnsureSubscribed()
    {
        if (subscribed) return;
        subscribed = true;
        ZoneRegenerator.Completed += report =>
        {
            toast = report.Summary;
            toastAt = Time.unscaledTime;
        };
    }

    public static void Draw(bool canEdit, GUIStyle header, GUIStyle sub, GUIStyle warn)
    {
        EnsureSubscribed();

        GUILayout.Label("5. Zone Regeneration (host / server only)", header);
        GUILayout.Label("Empties the natural objects of the zones around a spot and lets the game fill them again on the CURRENT ground, biomes and locations: trees, rocks, pickables, spawners and the contents of locations. " +
                        "Locations keep their registered spot and are placed again there (bosses and unique locations are never lost or duplicated), but only where they still fit the ground: a location whose biome, altitude or slope no longer suits is not put back silently. " +
                        "Players, tombstones, everything players built (also wards, beds, portals, ships, carts, crops and planted trees), tamed animals, baked towns and ground edits stay; a zone with player builds, or next to one, is skipped and reported. " +
                        "Trees a player planted before BetterWorlds marked them cannot be told from wild trees and are removed with the rest. " +
                        "A request waits while a biome or terrain rebuild is running, so the new vegetation sees the new ground.", sub);
        if (DesignMode.Active)
            GUILayout.Label("Design mode is on: the studio already regenerates the zones an edit touches, after the rebuilds. Use this only for zones it did not cover.", sub);

        ZNet? net = ZNet.instance;
        bool server = net != null && net.IsServer();
        if (!server)
        {
            GUILayout.Label("Zone regeneration runs on the machine that runs the world (single player, the host or the dedicated server). This is a client: nothing to do here.", warn);
            return;
        }

        bool wasEnabled = GUI.enabled;
        GUI.enabled = wasEnabled && canEdit;

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Radius: {radius} zone(s) = {(2 * radius + 1) * 64} m square", GUILayout.Width(240f));
        radius = Mathf.RoundToInt(GUILayout.HorizontalSlider(radius, 0f, 8f));
        GUILayout.EndHorizontal();
        includeProtected = GUILayout.Toggle(includeProtected, "  Include zones with player builds (reset only their natural objects; the builds stay; lived-in caves are never reset)");
        if (includeProtected)
            GUILayout.Label("<color=#ffb070>Warning: the trees, rocks and bushes around the builds in those zones are deleted and placed again, so new ones can stand right at the edge of a base, " +
                            "and the contents of a location are rebuilt. A zone whose location would come up over something a player built is still skipped. Make a backup first.</color>", sub);
        GUILayout.Label("When a location no longer fits the ground:", sub);
        GUILayout.BeginHorizontal();
        if (GUILayout.Toggle(invalidLocations == InvalidLocations.Skip, "Leave its zone alone", "Button")) invalidLocations = InvalidLocations.Skip;
        if (GUILayout.Toggle(invalidLocations == InvalidLocations.Relocate, "Move it inside its zone", "Button")) invalidLocations = InvalidLocations.Relocate;
        if (GUILayout.Toggle(invalidLocations == InvalidLocations.PlaceAnyway, "Place it anyway", "Button")) invalidLocations = InvalidLocations.PlaceAnyway;
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Regenerate around me", GUILayout.Height(26f)))
        {
            if (MayRegenerate("Regenerate zones"))
            {
                if (Player.m_localPlayer == null) toast = "No player in the world.";
                else Submit(ZoneRegenerator.ZonesAround(Player.m_localPlayer.transform.position, radius), "Locations tab: around the player");
            }
        }
        if (GUILayout.Button("Regenerate around the crosshair", GUILayout.Height(26f)))
        {
            if (MayRegenerate("Regenerate zones"))
            {
                if (StudioRaycast.TryGetCrosshairHit(out Vector3 hit, 800f)) Submit(ZoneRegenerator.ZonesAround(hit, radius), "Locations tab: around the crosshair");
                else toast = "Aim the crosshair at the ground first.";
            }
        }
        if (ZoneRegenerator.IsBusy && GUILayout.Button("Cancel", GUILayout.Width(80f), GUILayout.Height(26f)))
        {
            if (MayRegenerate("Cancel zone regeneration")) ZoneRegenerator.CancelAll();
        }
        GUILayout.EndHorizontal();
        GUI.enabled = wasEnabled;

        GUILayout.Label(ZoneRegenerator.StatusLine, sub);
        if (!string.IsNullOrEmpty(toast) && Time.unscaledTime - toastAt < 30f && toastAt > 0f)
            GUILayout.Label("<color=#ffe08a>" + toast + "</color>", sub);

        RegenReport? report = ZoneRegenerator.LastReport;
        if (report != null)
        {
            GUILayout.Label($"Last: #{report.TicketId} '{report.Reason}': {report.ZonesReset.Count} reset, {report.ZonesSkipped.Count} skipped, {report.ObjectsRemoved:N0} objects removed, " +
                            $"{report.LocationsRestored}/{report.LocationsUnplaced} locations placed again" +
                            (report.LocationsMoved > 0 ? $", {report.LocationsMoved} moved to a spot that fits" : "") + ".", sub);
            if (report.ZonesSkipped.Count > 0)
            {
                showSkipped = GUILayout.Toggle(showSkipped, $"  Show skipped zones ({report.ZonesSkipped.Count})");
                if (showSkipped)
                {
                    var sb = new StringBuilder();
                    int shown = 0;
                    foreach (RegenSkip skip in report.ZonesSkipped)
                    {
                        if (skip.Reason == RegenSkipReason.NotGenerated) continue;     // not an event: they generate when somebody visits
                        if (++shown > 12) { sb.Append("...\n"); break; }
                        sb.Append(skip).Append('\n');
                    }
                    if (shown == 0) sb.Append("(only zones that were not generated yet)");
                    GUILayout.Label(sb.ToString(), sub);
                }
            }
        }
    }

    // In design mode the studio's own rule applies (DesignMode.CanEdit: design mode on and this player may edit: single player, host, server, or an admin whose edits go through
    // the server); otherwise the host / admin rule of the other tabs. Either way the machine must run the world, which Draw checks above.
    private static bool MayRegenerate(string action)
    {
        if (DesignMode.Active) return DesignMode.CanEdit || StudioAuthority.RequireEdit(action);
        return StudioAuthority.RequireEdit(action);
    }

    private static void Submit(System.Collections.Generic.IReadOnlyList<Vector2s> zones, string reason)
    {
        // (ProtectRadius is left at its default, one zone: nothing is regenerated next to a build.)
        RegenTicket ticket = ZoneRegenerator.Request(zones, reason, new RegenOptions { IncludeProtected = includeProtected, InvalidLocations = invalidLocations, RequestedBy = "Locations tab" });
        toast = ticket.State == RegenState.Rejected ? "Zone regeneration rejected: " + ticket.Message : $"Zone regeneration queued ({zones.Count} zone(s)).";
        toastAt = Time.unscaledTime;
    }
}
