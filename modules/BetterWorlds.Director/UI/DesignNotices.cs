using System.Collections.Generic;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Director.UI;

/// <summary>
/// What design mode needs the host / admin to see and answer, wherever they are in the studio:
///  * "World is still in design mode: [Finish design]" while the world is in design mode and other players are connected (a persistent banner),
///  * "N zones with player builds are in the edit area..." (an edit waits for a confirmation: zone list, a checkbox, Apply / Cancel),
///  * "Terrain rebuilt - regenerate the objects too?" after a global edit (an estimate, then "terrain only", "loaded zones only" or "whole world").
/// The studio draws it as a strip under its status bar on every tab (<see cref="DrawStrip"/>); with the studio closed (the mouse cursor is locked, so nothing can be clicked)
/// <see cref="OnGUI"/> draws one-line reminders on the HUD.
/// </summary>
internal static class DesignNotices
{
    private static GUIStyle? hudStyle;
    private static Texture2D? hudBack;

    internal static bool BannerVisible => DesignMode.CanEdit && DesignMode.OthersConnected();

    /// <summary>Anything for the editor to read or answer.</summary>
    internal static bool AnyNotice => BannerVisible || DesignMode.ProtectedPrompt != null || DesignMode.RegenOffer != null;

    // ------------------------------------------------------------------ the studio strip

    public static void DrawStrip()
    {
        ProtectedCard? card = DesignMode.ProtectedPrompt;
        RegenCard? offer = DesignMode.RegenOffer;
        bool banner = BannerVisible;
        if (!banner && card == null && offer == null) return;

        if (banner)
        {
            GUILayout.BeginHorizontal(GUI.skin.box);
            GUILayout.Label("<color=#ffd27f><b>World is still in design mode</b></color>: other players are connected and every edit changes their world live.", GUI.skin.label);
            if (GUILayout.Button("Finish design", GUILayout.Width(120f), GUILayout.Height(22f))) DesignMode.SetActive(false);
            GUILayout.EndHorizontal();
        }
        if (card != null) DrawProtected(card);
        if (offer != null) DrawOffer(offer);
    }

    private static void DrawProtected(ProtectedCard card)
    {
        GUILayout.BeginVertical(GUI.skin.box);
        GUILayout.Label("<color=#ff7777><b>This edit reaches player builds or baked buildings</b></color>", GUI.skin.label);
        GUILayout.Label(card.Text + (card.Incomplete ? " (the scan stopped early, so there may be more)" : ""), GUI.skin.label);
        var shown = new List<string>();
        for (int i = 0; i < card.Zones.Count && i < 12; i++) shown.Add($"({card.Zones[i].x * 64}, {card.Zones[i].z * 64})");
        int more = Mathf.Max(card.Total, card.Zones.Count) - shown.Count;
        GUILayout.Label("<color=#94a3b8>Zones (world X, Z of their centres): " + string.Join("  ", shown) + (more > 0 ? $"  and {more} more" : "") + "</color>", GUI.skin.label);
        card.Checked = GUILayout.Toggle(card.Checked, " I understand: the terrain there changes and the builds may float or sink");
        GUILayout.BeginHorizontal();
        GUI.enabled = card.Checked && card.Result == 0;
        if (GUILayout.Button("Apply the edit", GUILayout.Height(24f))) card.Result = 1;
        GUI.enabled = card.Result == 0;
        if (GUILayout.Button("Cancel the edit", GUILayout.Height(24f))) card.Result = 2;
        GUI.enabled = true;
        GUILayout.EndHorizontal();
        if (!card.Remote)
            GUILayout.Label("<color=#94a3b8>Cancelling keeps the world as it runs now; the files were already changed on disk.</color>", GUI.skin.label);
        GUILayout.EndVertical();
    }

    private static void DrawOffer(RegenCard offer)
    {
        RegenPreview pv = offer.Preview;
        GUILayout.BeginVertical(GUI.skin.box);
        GUILayout.Label("<b>The terrain was rebuilt. The objects (trees, rocks, spawners) were not touched.</b>", GUI.skin.label);
        string where = offer.Whole ? "the whole world" : offer.Area!.RectCount > 1 ? $"{offer.Area.RectCount} places in X {offer.Area.Bounds.MinX:0}..{offer.Area.Bounds.MaxX:0}, Z {offer.Area.Bounds.MinZ:0}..{offer.Area.Bounds.MaxZ:0}" : $"X {offer.Area.Bounds.MinX:0}..{offer.Area.Bounds.MaxX:0}, Z {offer.Area.Bounds.MinZ:0}..{offer.Area.Bounds.MaxZ:0}";
        GUILayout.Label($"Regenerating resets the natural objects of {where}. Zones with player builds or baked buildings are skipped.", GUI.skin.label);

        bool ready = pv.IsComplete && !pv.Rejected;
        if (!pv.IsComplete)
            GUILayout.Label($"<color=#94a3b8>Working out what a regeneration would touch... {pv.Progress * 100f:0}%</color>", GUI.skin.label);
        else if (pv.Rejected)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("<color=#ffd27f>A regeneration cannot be estimated right now: " + pv.Message + "</color>", GUI.skin.label);
            if (!offer.Remote && GUILayout.Button("Check again", GUILayout.Width(110f))) DesignMode.RefreshOffer(offer);
            GUILayout.EndHorizontal();
        }
        else
        {
            GUILayout.Label($"<color=#94a3b8>Loaded zones only: {pv.LoadedZones:N0} zone(s), {pv.LoadedObjects:N0} object(s), {RegenPreview.Duration(pv.EstimatedSeconds(RegenChoice.Loaded))}.   " +
                            $"Whole area: {pv.Zones:N0} zone(s), {pv.Objects:N0} object(s), {RegenPreview.Duration(pv.EstimatedSeconds(RegenChoice.World))}" +
                            (pv.Incomplete ? " (at least)" : "") + ". A server with many players may take longer.</color>", GUI.skin.label);
            int skipped = pv.ProtectedTotal + pv.NearProtected + pv.LocationInvalid;
            if (skipped > 0)
                GUILayout.Label($"<color=#94a3b8>{skipped:N0} zone(s) would be left alone: {pv.ProtectedTotal:N0} with player builds or baked buildings, {pv.NearProtected:N0} next to them, {pv.LocationInvalid:N0} where a location no longer fits the terrain.</color>", GUI.skin.label);
            if (pv.MovedTotal > 0)
                GUILayout.Label($"<color=#94a3b8>{pv.MovedTotal} location{(pv.MovedTotal == 1 ? "" : "s")} would be moved to fit the new terrain: {pv.MovedText()}.</color>", GUI.skin.label);
            offer.Checked = GUILayout.Toggle(offer.Checked, $" I understand: this resets the natural objects of up to {pv.Zones:N0} zone(s) and sends their removal to every player");
        }
        GUILayout.BeginHorizontal();
        GUI.enabled = offer.Result == 0;
        if (GUILayout.Button("Rebuild terrain only (done)", GUILayout.Height(24f))) offer.Result = 1;
        GUI.enabled = offer.Result == 0 && ready && pv.LoadedZones > 0;
        if (GUILayout.Button("Regenerate loaded zones only", GUILayout.Height(24f))) offer.Result = 2;
        GUI.enabled = offer.Result == 0 && ready && offer.Checked;
        if (GUILayout.Button(offer.Whole ? "Regenerate the whole world" : "Regenerate the whole area", GUILayout.Height(24f))) offer.Result = 3;
        GUI.enabled = true;
        GUILayout.EndHorizontal();
        GUILayout.EndVertical();
    }

    // ------------------------------------------------------------------ the HUD (studio closed)

    private static Texture2D Back()
    {
        if (hudBack == null)
        {
            hudBack = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            hudBack.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.6f));
            hudBack.Apply(false);
        }
        return hudBack;
    }

    public static void OnGUI()
    {
        if (WorldBuilderStudio.IsVisible) return;               // the studio shows the interactive version
        if (Event.current == null || Event.current.type != EventType.Repaint) return;
        var lines = new List<string>();
        string key = StudioHotkeys.Label(WorldBuilderStudio.ToggleKey);
        if (DesignMode.ProtectedPrompt != null) lines.Add($"<color=#ff7777>Design edit waiting: it reaches zones with player builds or baked buildings.</color> Press {key} to confirm or cancel it.");
        if (DesignMode.RegenOffer != null) lines.Add($"<color=#ffd27f>Terrain rebuilt.</color> Press {key} to choose whether the objects are regenerated too.");
        if (BannerVisible) lines.Add($"<color=#ffd27f>World is still in design mode</color> with other players connected - {key} > Finish design.");
        if (lines.Count == 0) return;

        hudStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 15, richText = true, alignment = TextAnchor.MiddleCenter, wordWrap = false, normal = { textColor = Color.white } };
        float h = 6f + lines.Count * 24f;
        float w = Mathf.Min(Screen.width - 40f, 900f);
        var box = new Rect((Screen.width - w) / 2f, 70f, w, h);
        GUI.DrawTexture(box, Back(), ScaleMode.StretchToFill);
        for (int i = 0; i < lines.Count; i++) GUI.Label(new Rect(box.x, box.y + 3f + i * 24f, box.width, 24f), lines[i], hudStyle);
    }
}
