using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Director.UI;

/// <summary>
/// The Utilities tab's panels for design mode (live worldgen editing with everyone connected) and for Better Continents v11 / v12 worlds
/// (banner, upgrade to a BetterWorlds v13 profile, revert). Kept apart from the rest of the tab so it can be drawn from one place.
///
/// Naming: "Better Continents world" here means a world made with the Better Continents plugin (settings v11 / v12). It has nothing to do with the
/// top-bar "BC Legacy" toggle, which only switches the Lands module's replica of Better Continents' height formula.
/// </summary>
internal static class DesignPanel
{
    private static LegacyInfo? legacy;
    private static float legacyAt = -10f;
    private static int exportSize = 4096;
    private static bool acknowledgeExtras;
    private static bool acceptClipping;
    private static bool carryAltBiomes = true;
    private static bool confirmCleanup;
    private static string revertMessage = "";
    private static string cleanupMessage = "";

    internal static void Reset()
    {
        legacy = null;
        legacyAt = -10f;
        acknowledgeExtras = false;
        acceptClipping = false;
        carryAltBiomes = true;
        confirmCleanup = false;
        revertMessage = "";
        cleanupMessage = "";
    }

    private static LegacyInfo Info()
    {
        if (legacy == null || Time.realtimeSinceStartup - legacyAt > 1f)
        {
            legacy = LegacyContinents.ClassifyCurrent();
            legacyAt = Time.realtimeSinceStartup;
        }
        return legacy;
    }

    public static void Draw()
    {
        if (WorldConfigStore.ActiveWorldKey == null) return;
        LegacyInfo info = Info();
        if (info.IsLegacy || info.UpgradePending || info.UpgradedToV13) DrawLegacy(info);
        DrawDesign(info);
    }

    // ------------------------------------------------------------------ design mode

    private static void DrawDesign(LegacyInfo info)
    {
        if (info.IsLegacy) return;          // design mode does not exist for a Better Continents world
        GUILayout.Label("<b>Design mode</b>", GUI.skin.label);
        GUILayout.BeginVertical(GUI.skin.box);

        bool active = DesignMode.Active;
        bool canEdit = StudioAuthority.CanEditWorld;
        string state = active ? "<color=#55ff55>ON</color>: worldgen can be edited live; edits are pushed to everyone connected, and the zones of a brush-sized edit regenerate (a global edit rebuilds terrain only, then asks)"
                              : "<color=#94a3b8>OFF</color>: worldgen is frozen (this is the normal state of a world that is being played)";
        GUILayout.Label("Design mode is " + state + ".", GUI.skin.label);
        if (active) GUILayout.Label("Last result: " + DesignMode.Status, GUI.skin.label);
        if (active && !WorldConfigStore.IsRemoteClient) DrawRegen();

        if (WorldConfigStore.IsRemoteClient && active && canEdit)
            GUILayout.Label("<color=#94a3b8>You are an admin on this server: your edits are uploaded to it, applied there, and pushed to every player (you included).</color>", GUI.skin.label);
        else if (WorldConfigStore.IsRemoteClient && active)
            GUILayout.Label("<color=#94a3b8>The host is designing this world; changes arrive live. Only the host and admins can edit.</color>", GUI.skin.label);

        GUILayout.BeginHorizontal();
        GUI.enabled = canEdit && active;
        if (GUILayout.Button("Finish design", GUILayout.Height(24f))) DesignMode.SetActive(false);
        GUI.enabled = canEdit && !active;
        if (GUILayout.Button("Resume design", GUILayout.Height(24f))) DesignMode.SetActive(true);
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        if (!canEdit) GUILayout.Label("<color=#ffaa33>Host / admin only.</color>", GUI.skin.label);
        GUILayout.Label("<color=#94a3b8>Finishing design freezes the world's terrain, biomes and water again. Zones with player builds, baked buildings, wards, beds, portals or tombstones are never regenerated, and an edit that reaches them asks you first.</color>", GUI.skin.label);
        GUILayout.EndVertical();
        GUILayout.Space(8f);
    }

    /// <summary>Zone regeneration (host / server): progress while it runs, then "12 zones regenerated, 3 skipped (player builds)" and what happened to the locations.</summary>
    private static void DrawRegen()
    {
        try
        {
            GUILayout.Label("Zones: " + ZoneRegenerator.StatusLine, GUI.skin.label);
            RegenReport? rep = ZoneRegenerator.LastReport;
            if (rep == null || ZoneRegenerator.IsBusy) return;

            var reasons = new System.Collections.Generic.Dictionary<RegenSkipReason, int>();
            foreach (RegenSkip s in rep.ZonesSkipped) reasons[s.Reason] = reasons.TryGetValue(s.Reason, out int n) ? n + 1 : 1;
            int skippedTotal = rep.ZonesSkipped.Count + rep.ZonesSkippedNotListed;
            string skipped = skippedTotal == 0 ? "" : $", {skippedTotal} skipped ({string.Join(", ", System.Linq.Enumerable.Select(reasons, kv => kv.Value + " " + SkipText(kv.Key)))})";
            GUILayout.Label($"<color=#94a3b8>Last regeneration: {rep.ZonesReset.Count} zone(s) regenerated{skipped}; {rep.ObjectsRemoved:N0} objects removed, {rep.ObjectsKept:N0} kept.</color>", GUI.skin.label);

            if (rep.LocationsMoved > 0)
            {
                var moved = new System.Collections.Generic.List<string>();
                foreach (RegenLocationMove m in rep.LocationsMovedDetail) if (moved.Count < 8) moved.Add($"{ProfileSync.Sanitize(m.Name)} ({m.DistanceMetres:0} m)");
                string names = moved.Count == 0 ? "" : ": " + string.Join(", ", moved) + (rep.LocationsMovedDetail.Count > moved.Count ? $", and {rep.LocationsMovedDetail.Count - moved.Count} more" : "");
                GUILayout.Label($"<color=#55ff55>{rep.LocationsMoved} location{(rep.LocationsMoved == 1 ? "" : "s")} moved to fit the new terrain{names}</color>", GUI.skin.label);
            }
            if (rep.LocationsMisfit > 0)
                GUILayout.Label($"<color=#ffd27f>{rep.LocationsMisfit} location{(rep.LocationsMisfit == 1 ? "" : "s")} placed again although {(rep.LocationsMisfit == 1 ? "it does" : "they do")} not fit the ground.</color>", GUI.skin.label);

            // zones that could not be regenerated because a location no longer fits: the editor has to fix the ground there or accept it
            var invalid = new System.Collections.Generic.List<string>();
            foreach (RegenSkip s in rep.ZonesSkipped)
                if ((s.Reason == RegenSkipReason.LocationInvalid || s.Reason == RegenSkipReason.LocationOverBuild) && invalid.Count < 6)
                    invalid.Add($"({s.Zone.x * 64}, {s.Zone.y * 64})");
            int invalidCount = (reasons.TryGetValue(RegenSkipReason.LocationInvalid, out int a) ? a : 0) + (reasons.TryGetValue(RegenSkipReason.LocationOverBuild, out int b) ? b : 0);
            if (invalidCount > 0)
                GUILayout.Label($"<color=#ffd27f>{invalidCount} zone{(invalidCount == 1 ? "" : "s")} left alone because a location there does not fit the new terrain and has no spot that fits (or would be rebuilt over player builds): " +
                                string.Join("  ", invalid) + (invalidCount > invalid.Count ? $"  and {invalidCount - invalid.Count} more" : "") + ". Change the ground there and regenerate again.</color>", GUI.skin.label);
        }
        catch (System.Exception) { /* the line is informational */ }
    }

    private static string SkipText(RegenSkipReason reason) => reason switch
    {
        RegenSkipReason.NotGenerated => "never visited",
        RegenSkipReason.OutOfRange => "outside the world grid",
        RegenSkipReason.Protected => "player builds or baked buildings",
        RegenSkipReason.NearProtected => "next to player builds or baked buildings",
        RegenSkipReason.LocationGroupProtected => "part of a location with player builds",
        RegenSkipReason.WorldClosed => "world closed",
        RegenSkipReason.LocationInvalid => "location no longer fits the terrain",
        RegenSkipReason.LocationOverBuild => "location would be rebuilt over player builds",
        RegenSkipReason.CaveHome => "caves somebody lives in",
        _ => reason.ToString()
    };

    // ------------------------------------------------------------------ Better Continents worlds

    private static void DrawLegacy(LegacyInfo info)
    {
        GUILayout.Label("<b>Better Continents world</b>", GUI.skin.label);
        GUILayout.BeginVertical(GUI.skin.box);

        if (info.Kind == LegacyKind.LegacyBC)
            GUILayout.Label("<color=#ffd27f>" + LegacyTexts.Banner(info) + "</color>", GUI.skin.label);
        else if (info.Kind == LegacyKind.LegacyBCMissingPlugin)
            GUILayout.Label("<color=#ff7777>" + LegacyTexts.MissingPlugin(info) + "</color>", GUI.skin.label);
        else if (info.UpgradedToV13)
            GUILayout.Label("<color=#55ff55>This world was upgraded from Better Continents to a BetterWorlds v13 profile.</color> The studio tools work on it now.", GUI.skin.label);

        // The size the upgrade keeps (world.json, CONTRACT A3.1 / A3.6) and what that means for the save's sectors.
        if (info.IsLegacy)
            GUILayout.Label("<color=#94a3b8>" + LegacyTexts.SizeLine(info) + "</color>", GUI.skin.label);

        if (info.UpgradePending)
            GUILayout.Label("<color=#ffd27f>" + LegacyTexts.PendingRestart + "</color>", GUI.skin.label);
        // e.g. "A previous upgrade or revert was interrupted. Press Revert upgrade to finish cleaning up."
        if (info.Note.Length > 0)
            GUILayout.Label("<color=#ffd27f>" + info.Note + "</color>", GUI.skin.label);

        bool host = StudioAuthority.CanEditConfig;
        if (WorldConfigStore.IsRemoteClient)
            GUILayout.Label("<color=#94a3b8>Only the host can upgrade a world.</color>", GUI.skin.label);
        else if (info.Kind == LegacyKind.LegacyBC && !info.UpgradePending)
        {
            GUILayout.Label("<b>Upgrade to v13</b>", GUI.skin.label);
            GUILayout.Label("<color=#94a3b8>" + LegacyTexts.UpgradeHowItWorks + "</color>", GUI.skin.label);
            GUILayout.Label("<color=#ffd27f>Back up your save first</color> (copy the world's .db and .fwl files) before you upgrade.", GUI.skin.label);

            GUILayout.BeginHorizontal();
            GUILayout.Label("Map size:", GUILayout.Width(70f));
            foreach (int size in BcGeometry.ExportSizes)
            {
                bool sel = exportSize == size;
                if (GUILayout.Toggle(sel, $" {size} px", GUILayout.Width(80f)) && !sel) exportSize = size;
            }
            GUILayout.EndHorizontal();
            if (exportSize >= 16384)
                GUILayout.Label("<color=#94a3b8>16384 px is for very large worlds: the export takes a long time and the pictures are large. The game reads such a map as compressed tiles (the [Maps] settings Max Map Size 16384 and Compact Maps Auto, the defaults); the in-game biome brush cannot paint on it.</color>", GUI.skin.label);

            acceptClipping = GUILayout.Toggle(acceptClipping, " Allow clipped high terrain (not recommended)");
            if (acceptClipping)
                GUILayout.Label("<color=#94a3b8>The highest ground of the old world does not fit the v13 height range and is cut off at the limit. Without this, an upgrade that would clip is refused.</color>", GUI.skin.label);

            // the alt biomes (Better Continents' own) travel as a planted map; the text says exactly what that loses and is shown as written (ALTBIOMES-DESIGN section 6)
            if (info.HasAltBiomes)
            {
                carryAltBiomes = GUILayout.Toggle(carryAltBiomes, " Carry alt biomes");
                if (carryAltBiomes)
                    GUILayout.Label("<color=#94a3b8>" + LegacyTexts.AltBiomesCarried + "</color>", GUI.skin.label);
                else
                    GUILayout.Label("<color=#94a3b8>The alt biomes are not exported or imported; the game's own random alt biomes apply to the upgraded world.</color>", GUI.skin.label);
            }

            if (info.HasExtras)
            {
                GUILayout.Label("<color=#ff7777>Warning: " + LegacyTexts.ExtrasWarning(info) + "</color>", GUI.skin.label);
                acknowledgeExtras = GUILayout.Toggle(acknowledgeExtras, " I understand, upgrade anyway");
            }

            bool can = LegacyContinents.CanUpgrade(out string why, out _) && host && (!info.HasExtras || acknowledgeExtras);
            GUI.enabled = can && !LegacyContinents.Status.Running;
            if (GUILayout.Button("Upgrade to v13", GUILayout.Height(26f)))
                LegacyContinents.StartUpgrade(new LegacyUpgradeOptions { Size = exportSize, AcknowledgeExtras = acknowledgeExtras, AcceptClipping = acceptClipping, CarryAltBiomes = carryAltBiomes });
            GUI.enabled = true;
            if (!can && why.Length > 0) GUILayout.Label("<color=#94a3b8>Not available now: " + why + ".</color>", GUI.skin.label);
            else if (info.HasExtras && !acknowledgeExtras) GUILayout.Label("<color=#94a3b8>Confirm the warning above to enable the upgrade.</color>", GUI.skin.label);
        }

        DrawStatus();

        if ((info.UpgradePending || info.UpgradedToV13) && !WorldConfigStore.IsRemoteClient)
        {
            GUI.enabled = host;
            if (GUILayout.Button("Revert upgrade", GUILayout.Height(24f)))
            {
                LegacyContinents.Revert(out string m);
                revertMessage = m;
                legacyAt = -10f;
            }
            GUI.enabled = true;
        }
        if (revertMessage.Length > 0) GUILayout.Label(revertMessage, GUI.skin.label);

        // the export copies an upgrade leaves in BepInEx/config/BetterWorlds/legacy_bc_exports (the same as the console command "bw_bcupgrade cleanup")
        if (!WorldConfigStore.IsRemoteClient)
        {
            GUI.enabled = host && !LegacyContinents.Status.Running;
            if (!confirmCleanup)
            {
                if (GUILayout.Button("Clean up old BC exports", GUILayout.Height(24f))) confirmCleanup = true;
            }
            else
            {
                GUILayout.Label("<color=#ffd27f>Delete the export copies that the Better Continents upgrade of this world left in " + System.IO.Path.Combine(WorldConfigStore.GlobalDir, "legacy_bc_exports") + "? They are only copies; the world and its save are not touched.</color>", GUI.skin.label);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Yes, delete them", GUILayout.Height(24f))) { cleanupMessage = LegacyContinents.CleanupExports(); confirmCleanup = false; }
                if (GUILayout.Button("Cancel", GUILayout.Height(24f))) confirmCleanup = false;
                GUILayout.EndHorizontal();
            }
            GUI.enabled = true;
            if (cleanupMessage.Length > 0) GUILayout.Label(cleanupMessage, GUI.skin.label);
        }

        GUILayout.EndVertical();
        GUILayout.Space(8f);
    }

    private static void DrawStatus()
    {
        LegacyUpgradeStatus st = LegacyContinents.Status;
        if (!st.Running && st.Phase == "Idle") return;
        GUILayout.Label($"Upgrade: <b>{st.Phase}</b> {st.Message}", GUI.skin.label);
        Rect r = GUILayoutUtility.GetRect(100f, 16f, GUILayout.ExpandWidth(true));
        GUI.Box(r, GUIContent.none);
        var fill = new Rect(r.x + 1f, r.y + 1f, (r.width - 2f) * Mathf.Clamp01(st.Percent / 100f), r.height - 2f);
        Color old = GUI.color;
        GUI.color = st.Phase == "Failed" ? new Color(1f, 0.4f, 0.4f) : new Color(0.4f, 0.9f, 0.5f);
        GUI.DrawTexture(fill, Texture2D.whiteTexture);
        GUI.color = old;
    }
}
