using System;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.UI;
using BetterWorlds.Mountains.Core;
using UnityEngine;

namespace BetterWorlds.Mountains.UI;

/// <summary>
/// Studio tab for BetterMountains. The tab edits a WORKING COPY of the ranges; nothing reaches terrain generation until the ranges are
/// applied to an unlocked world (or the world loads with them), so dragging a slider can never leave tiles half old, half new.
/// </summary>
public class MountainsStudioTab : IStudioTab
{
    public string TabTitle => "Mountains";
    public int TabOrder => 20;

    private static GUIStyle? headerStyle;
    private static GUIStyle? subTextStyle;
    private static GUIStyle? boldStyle;

    private string status = "";
    private float statusTime = -100f;
    private int selectedDot;
    private static int selectedDotForGizmo;
    private enum DotAction { None, Remove, InsertAfter }

    private void SetStatus(string text)
    {
        status = text;
        statusTime = Time.unscaledTime;
        BetterWorldsDirector.Log?.LogInfo("[BetterMountains] " + text);
        try
        {
            if (Player.m_localPlayer != null) Player.m_localPlayer.Message(MessageHud.MessageType.Center, text);
        }
        catch
        {
            // best effort
        }
    }

    public void DrawTab(Rect clientArea)
    {
        InitStyles();
        var range = MountainSpineEngine.ActiveRange;
        bool inWorld = WorldConfigStore.InWorld;
        bool remote = WorldConfigStore.IsRemoteClient;
        bool locked = WorldConfigStore.WorldgenLocked;

        GUILayout.BeginVertical();

        if (MountainSpineEngine.Frozen)
        {
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label("<b>Mountain ranges</b>", headerStyle);
            GUILayout.Label("<color=#ffaa33>" + MountainsDesign.LegacyText + "</color>", subTextStyle);
            GUILayout.EndVertical();
            GUILayout.EndVertical();
            return;
        }

        DrawDesignBanner(inWorld, remote);

        // ---------------------------------------------------------------- status
        GUILayout.BeginVertical(GUI.skin.box);
        GUILayout.Label("<b>Mountain ranges</b>", headerStyle);
        if (!inWorld)
            GUILayout.Label("No world is loaded. You are editing the <b>template</b> (mountains.json): every NEW world copies it once when it is created.", subTextStyle);
        else if (remote && !MountainsDesign.CanEditNow(out _))
            GUILayout.Label("This world's ranges come from the <b>server</b>. What you see here is a read-only copy.", subTextStyle);
        else if (remote)
            GUILayout.Label("This world's ranges come from the server; you are an admin in design mode, so your changes are uploaded to the server and sent to everyone.", subTextStyle);
        else
            GUILayout.Label($"World <b>{WorldConfigStore.ActiveWorldKey}</b>: ranges are part of the world's saved profile and are {(locked ? "<color=#55ff55>frozen</color>" : "<color=#ffaa33>UNLOCKED</color>")}. " +
                            "Edits below are a working copy until you apply them.", subTextStyle);
        GUILayout.Label("Peak heights are absolute world Y (sea level = 30), limited to 50-600 m. Terrain already higher than a range's peak is brought down to it along the spine; lower terrain is raised. " +
                        "The ground follows the exact profile shown in the web studio.", subTextStyle);
        GUILayout.Label("<color=#94a3b8>" + BetterMountainsModule.PatchStatus + "</color>", subTextStyle);
        GUILayout.EndVertical();

        GUILayout.Space(6f);

        // ---------------------------------------------------------------- range selector
        GUILayout.Label("1. Range", headerStyle);
        bool addRange = false, deleteRange = false;
        GUILayout.BeginHorizontal();
        GUILayout.Label($"[{MountainSpineEngine.ActiveIndex + 1}/{MountainSpineEngine.Ranges.Count}]", GUILayout.Width(60f));
        if (GUILayout.Button("<", GUILayout.Width(28f))) MountainSpineEngine.SelectRange(MountainSpineEngine.ActiveIndex - 1);
        if (GUILayout.Button(">", GUILayout.Width(28f))) MountainSpineEngine.SelectRange(MountainSpineEngine.ActiveIndex + 1);
        addRange = GUILayout.Button("+ New range", GUILayout.Width(100f));
        deleteRange = GUILayout.Button("Delete range", GUILayout.Width(100f));
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label("Name:", GUILayout.Width(50f));
        range.name = GUILayout.TextField(range.name, GUILayout.Width(200f));
        range.enabled = GUILayout.Toggle(range.enabled, "  Active");
        GUILayout.EndHorizontal();

        GUILayout.Space(6f);

        // ---------------------------------------------------------------- dots
        GUILayout.Label("2. Spine dots (connect the dots)", headerStyle);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("+ Dot at crosshair", GUILayout.Height(26f)))
        {
            if (StudioRaycast.TryGetCrosshairHit(out Vector3 hit, 800f))
                range.AddDot(hit, range.maxHeight);
            else if (Player.m_localPlayer != null)
                range.AddDot(Player.m_localPlayer.transform.position, range.maxHeight);
            else
                SetStatus("Aim at the ground (or load a world) to place a dot.");
        }
        if (GUILayout.Button("+ Dot at player", GUILayout.Height(26f)))
        {
            if (Player.m_localPlayer != null) range.AddDot(Player.m_localPlayer.transform.position, range.maxHeight);
            else SetStatus("No player in the world.");
        }
        if (GUILayout.Button("Remove last dot", GUILayout.Height(26f), GUILayout.Width(120f)))
        {
            if (range.nodes.Count > 0) range.nodes.RemoveAt(range.nodes.Count - 1);
        }
        if (GUILayout.Button("Clear dots", GUILayout.Height(26f), GUILayout.Width(90f)))
        {
            range.nodes.Clear();
        }
        GUILayout.EndHorizontal();
        GUILayout.Label($"This range: <b>{range.nodes.Count}</b> dot(s).", boldStyle);

        DotAction dotAction = DotAction.None;
        if (range.nodes.Count > 0)
        {
            selectedDot = Mathf.Clamp(selectedDot, 0, range.nodes.Count - 1);
            selectedDotForGizmo = selectedDot;
            MountainNode dot = range.nodes[selectedDot];
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Selected dot {selectedDot + 1}/{range.nodes.Count}: X {dot.x:F0}  Z {dot.z:F0}  peak {dot.height:F0} m", GUILayout.Width(330f));
            if (GUILayout.Button("<", GUILayout.Width(28f))) selectedDot = Mathf.Max(0, selectedDot - 1);
            if (GUILayout.Button(">", GUILayout.Width(28f))) selectedDot = Mathf.Min(range.nodes.Count - 1, selectedDot + 1);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Move to crosshair", GUILayout.Height(24f)))
            {
                if (StudioRaycast.TryGetCrosshairHit(out Vector3 hit, 800f)) { dot.x = hit.x; dot.z = hit.z; }
                else SetStatus("Aim at the ground to move the dot there.");
            }
            if (GUILayout.Button("Move to player", GUILayout.Height(24f)) && Player.m_localPlayer != null)
            {
                Vector3 p = Player.m_localPlayer.transform.position; dot.x = p.x; dot.z = p.z;
            }
            if (GUILayout.Button("Insert after (crosshair)", GUILayout.Height(24f))) dotAction = DotAction.InsertAfter;
            if (GUILayout.Button("Remove this dot", GUILayout.Height(24f))) dotAction = DotAction.Remove;
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label($"This dot's peak: {dot.height:F0}m", GUILayout.Width(190f));
            dot.height = GUILayout.HorizontalSlider(dot.height, MountainRange.MinPeak, MountainRange.MaxPeak);
            GUILayout.EndHorizontal();
        }

        GUILayout.Space(8f);

        // ---------------------------------------------------------------- shape
        GUILayout.Label("3. Shape", headerStyle);

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Corridor Width: {range.width:F0}m", GUILayout.Width(190f));
        range.width = GUILayout.HorizontalSlider(range.width, 100f, 2000f);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Peak Height (Y): {range.maxHeight:F0}m", GUILayout.Width(190f));
        float newPeak = GUILayout.HorizontalSlider(range.maxHeight, MountainRange.MinPeak, MountainRange.MaxPeak);
        if (Math.Abs(newPeak - range.maxHeight) > 0.5f)
        {
            // Keep authored per-dot heights: only dots that still share the old uniform height follow the slider.
            bool uniform = range.nodes.Count > 0;
            foreach (MountainNode n in range.nodes)
                if (Math.Abs(n.height - range.maxHeight) > 0.01f) { uniform = false; break; }
            range.maxHeight = newPeak;
            if (uniform)
                foreach (MountainNode n in range.nodes) n.height = newPeak;
        }
        GUILayout.EndHorizontal();
        if (GUILayout.Button("Set every dot to this peak height", GUILayout.Height(22f)))
            foreach (MountainNode n in range.nodes) n.height = range.maxHeight;

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Ridge Sharpness: {range.sharpness:F2}", GUILayout.Width(190f));
        range.sharpness = GUILayout.HorizontalSlider(range.sharpness, 0.6f, 2.5f);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Rock Jaggedness: {range.jaggedness:F2}", GUILayout.Width(190f));
        range.jaggedness = GUILayout.HorizontalSlider(range.jaggedness, 0f, 0.5f);
        GUILayout.EndHorizontal();

        GUILayout.Space(8f);

        // ---------------------------------------------------------------- apply / save
        GUILayout.Label("4. Save & apply", headerStyle);
        GUILayout.Label(MountainSpineEngine.LastLoad.Length > 0 ? "Last load: " + MountainSpineEngine.LastLoad : "", subTextStyle);

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Save as template (new worlds)", GUILayout.Height(28f)))
        {
            if (WorldConfigStore.WriteGlobalText(BetterMountainsModule.FileName, MountainSpineEngine.ToJson()))
                SetStatus("Saved as the template for new worlds. This world is unchanged.");
            else
                SetStatus("Could not save the template (see the log).");
        }

        GUI.enabled = inWorld && (!remote || MountainsDesign.CanEditNow(out _)) && !locked;
        if (GUILayout.Button(locked && inWorld ? "Apply to this world (locked)" : "Apply to this world now", GUILayout.Height(28f)))
        {
            if (BetterMountainsModule.Instance != null)
            {
                BetterMountainsModule.Instance.ApplyWorkingCopyToWorld(out string message);
                SetStatus(message);
            }
        }
        GUI.enabled = true;

        if (GUILayout.Button("Reload from file", GUILayout.Height(28f)))
        {
            if (BetterMountainsModule.Instance != null)
            {
                if (WorldConfigStore.WorldgenLocked)
                {
                    string? text = WorldConfigStore.ReadText(BetterMountainsModule.FileName);
                    if (text != null && MountainSpineEngine.TryParse(text, out var parsed, out string summary))
                    {
                        MountainSpineEngine.ReplaceWorkingCopy(parsed);
                        SetStatus("Working copy reloaded from this world's file (the world itself is frozen and unchanged).");
                    }
                    else SetStatus(text == null ? "This world has no mountains.json." : "mountains.json is not valid; the working copy was kept.");
                }
                else if (BetterMountainsModule.Instance.ReloadFromDisk("reload button"))
                    SetStatus("Reloaded mountains.json.");
                else
                    SetStatus("Nothing reloaded (no valid mountains.json).");
            }
        }
        GUILayout.EndHorizontal();

        if (MountainsDesign.DesignActive && MountainsDesign.CanEditNow(out _))
            GUILayout.Label("<color=#7CFC9A><i>Design mode: every change is applied to this world a moment after you stop editing, and the zones around the changed ranges regenerate on the new ground.</i></color>", subTextStyle);
        else
            GUILayout.Label(inWorld && locked && !remote
                ? "<i>This world is frozen. To reshape it: turn on design mode, or F7 > Utilities > allow live worldgen edits. Ground changes, but trees, rocks, buildings and locations that already exist do not follow.</i>"
                : (inWorld && !remote ? "<color=#ffcc00><i>Live edits are unlocked: applying reshapes the ground but NOT the trees, rocks, buildings and locations that already exist.</i></color>" : ""), subTextStyle);

        if (!string.IsNullOrEmpty(status) && Time.unscaledTime - statusTime < 20f)
            GUILayout.Label("<color=#ffe08a>" + status + "</color>", subTextStyle);

        GUILayout.EndVertical();

        // Structural edits happen after the layout group is closed.
        if (addRange) MountainSpineEngine.AddRange();
        else if (deleteRange) MountainSpineEngine.RemoveActiveRange();
        else if (dotAction == DotAction.Remove && range.nodes.Count > 0)
        {
            range.nodes.RemoveAt(Mathf.Clamp(selectedDot, 0, range.nodes.Count - 1));
            selectedDot = Mathf.Max(0, selectedDot - 1);
        }
        else if (dotAction == DotAction.InsertAfter && range.nodes.Count > 0)
        {
            if (StudioRaycast.TryGetCrosshairHit(out Vector3 at, 800f))
            {
                int index = Mathf.Clamp(selectedDot, 0, range.nodes.Count - 1) + 1;
                range.nodes.Insert(index, new MountainNode(at.x, at.z, range.maxHeight));
                selectedDot = index;
            }
            else SetStatus("Aim at the ground to insert a dot there.");
        }
    }

    // ---------------------------------------------------------------- design mode

    private void DrawDesignBanner(bool inWorld, bool remote)
    {
        if (!inWorld) return;
        GUILayout.BeginVertical(GUI.skin.box);
        if (MountainsDesign.DesignActive)
        {
            GUILayout.Label("<color=#7CFC9A><b>DESIGN MODE IS ON</b></color>", headerStyle);
            GUILayout.Label("Changes regenerate the affected zones: natural trees, rocks and locations are re-spawned on the new ground; zones with player builds are protected and skipped. " +
                            (remote ? "The host's edits arrive here live." : "Everyone connected receives each change."), subTextStyle);
            if (!remote)
            {
                var published = MountainSpineEngine.PublishedRanges;
                if (MountainsDiff.TryChangedArea(published, MountainSpineEngine.Ranges, out WorldRect? area))
                    GUILayout.Label($"<color=#ffe08a>Waiting to be applied: {(area.HasValue ? MountainsDesign.Describe(area) : "no ground is affected yet (the changed range has no dots)")}.</color>", subTextStyle);
            }
            if (MountainsDesign.LastNotifyText.Length > 0 && Time.unscaledTime - MountainsDesign.LastNotifyTime < 120f)
                GUILayout.Label("<color=#94a3b8>" + MountainsDesign.LastNotifyText + "</color>", subTextStyle);
            if (BetterMountainsModule.AppliedMessage.Length > 0 && Time.unscaledTime - BetterMountainsModule.AppliedMessageTime < 30f)
                GUILayout.Label("<color=#94a3b8>" + BetterMountainsModule.AppliedMessage + "</color>", subTextStyle);
        }
        else
        {
            GUILayout.Label("Design mode is <b>off</b> for this world: ranges stay frozen and edits below are a working copy until applied. (F7 > Utilities turns design mode on.)", subTextStyle);
        }
        GUILayout.EndVertical();
        GUILayout.Space(6f);
    }

    public void DrawSceneGizmos()
    {
        var ranges = MountainSpineEngine.Ranges;
        for (int r = 0; r < ranges.Count; r++)
        {
            bool isActive = r == MountainSpineEngine.ActiveIndex;
            DrawRange(ranges[r], isActive);
        }
    }

    private static void DrawRange(MountainRange range, bool isActive)
    {
        if (!range.enabled || range.nodes.Count == 0) return;

        Color spineColor = isActive ? new Color(0.9f, 0.6f, 0.1f, 0.9f) : new Color(0.6f, 0.45f, 0.2f, 0.6f);
        Color widthColor = isActive ? new Color(0.4f, 0.7f, 1.0f, 0.5f) : new Color(0.35f, 0.5f, 0.7f, 0.35f);
        float halfWidth = Math.Max(range.width * 0.5f, 10f);

        for (int i = 0; i < range.nodes.Count; i++)
        {
            var node = range.nodes[i];
            Vector3 groundPos = GroundAt(node.x, node.z);
            Vector3 peakPos = new Vector3(node.x, Mathf.Clamp(node.height, MountainRange.MinPeak, MountainRange.MaxPeak), node.z);

            SceneOverlayGui.DrawLine3D(groundPos, peakPos, Color.red, 2f);
            SceneOverlayGui.DrawWireSphere(groundPos, 3f, spineColor, 12, 2f);
            if (isActive && i == selectedDotForGizmo) SceneOverlayGui.DrawWireSphere(groundPos, 6f, Color.yellow, 14, 3f);

            if (i < range.nodes.Count - 1)
            {
                var next = range.nodes[i + 1];
                Vector3 nextGround = GroundAt(next.x, next.z);
                SceneOverlayGui.DrawLine3D(groundPos, nextGround, spineColor, 2.5f);

                Vector3 dir = new Vector3(nextGround.x - groundPos.x, 0f, nextGround.z - groundPos.z);
                if (dir.sqrMagnitude < 1e-4f) continue;
                dir.Normalize();
                Vector3 normal = new Vector3(-dir.z, 0, dir.x) * halfWidth;

                SceneOverlayGui.DrawLine3D(groundPos + normal, nextGround + normal, widthColor, 1.5f);
                SceneOverlayGui.DrawLine3D(groundPos - normal, nextGround - normal, widthColor, 1.5f);
                SceneOverlayGui.DrawLine3D(groundPos + normal, groundPos - normal, widthColor * 0.5f, 1f);
            }
        }
    }

    private static Vector3 GroundAt(float x, float z)
    {
        var p = new Vector3(x, 30f, z);
        if (Heightmap.FindHeightmap(p) is Heightmap hm && hm.GetWorldHeight(p, out float gh)) p.y = gh;
        return p;
    }

    private static void InitStyles()
    {
        if (headerStyle != null) return;

        headerStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold, richText = true };
        subTextStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, fontStyle = FontStyle.Italic, wordWrap = true, richText = true };
        boldStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, richText = true };
    }
}
