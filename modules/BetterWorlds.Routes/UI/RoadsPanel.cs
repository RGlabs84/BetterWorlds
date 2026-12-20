// New for BetterWorlds (ROADS-DESIGN 3.7). The "World roads (roads.json)" section of the Routes tab.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.UI;
using BetterWorlds.Routes.Core;
using BetterWorlds.Routes.Roads;
using UnityEngine;

namespace BetterWorlds.Routes.UI
{
    /// <summary>
    /// The roads that are part of world generation (<c>roads.json</c>): a count, a filterable list folded by group (only the visible rows are drawn, so 300 roads cost what 12 do), the selected road's options,
    /// imports, the tree sweep and "rebuild roads". Edits go to a working copy and are saved a moment after the last change (<see cref="RoadState.Apply"/>), which announces them to design mode.
    /// </summary>
    internal sealed class RoadsPanel
    {
        private const float RowHeight = 22f;
        private const int ListRows = 11;

        private readonly DebouncedSave saver = new();
        private RoadNet draft = new RoadNet();
        private int draftVersion = -1;
        private bool open = true;
        private Vector2 scroll;
        private string filter = "";
        private string selectedId = "";
        private readonly HashSet<string> folded = new(StringComparer.OrdinalIgnoreCase);
        private List<Row> rows = new();
        private int rowsVersion = -1;
        private string rowsFilter = "";
        private int rowsFoldRev = -1;
        private int foldRev;
        private string note = "";
        private string importPath = "";
        private bool importStreets;
        private bool importReplace;
        private RoadSweep? sweep;
        private bool sweepConfirmArmed;
        private string deleteRequest = "";
        private bool connecting;

        private struct Row { public bool Header; public string Text; public string Id; public int Count; }

        public void Reset()
        {
            saver.Cancel();
            draft = new RoadNet();
            draftVersion = -1;
            rows = new List<Row>();
            rowsVersion = -1;
            selectedId = "";
            note = "";
            sweep = null;
            sweepConfirmArmed = false;
            deleteRequest = "";
            connecting = false;
        }

        public void Poll() => saver.Poll(Save);

        private bool Save()
        {
            RoadNet copy = draft.Clone();
            bool ok = RoadState.Apply(copy, "Studio edit", out string message);
            note = message;
            if (!ok) draftVersion = -1;                         // take the live roads again: the edit was not accepted
            else draftVersion = RoadState.Version;
            return ok;
        }

        // ------------------------------------------------------------------------------------------------------------ drawing

        public void Draw(GUIStyle header, GUIStyle sub, GUIStyle bold, GUIStyle warn, GUIStyle stat, RoutePath? selectedRoute, Action<RoutePath>? routeMoved)
        {
            // (structural changes only between frames' Layout events, as the rest of the tab does: IMGUI wants the same controls in the Layout and the Repaint pass)
            bool layout = Event.current.type == EventType.Layout;
            if (layout && draftVersion != RoadState.Version && !saver.Pending) { draft = RoadState.Net.Clone(); draftVersion = RoadState.Version; rowsVersion = -1; }
            bool canEdit = RoadState.CanEdit(out string whyNot) && StudioAuthority.CanEditConfig;

            GUILayout.BeginHorizontal();
            open = GUILayout.Toggle(open, "  World roads (roads.json): built into world generation", header);
            GUILayout.EndHorizontal();
            RoadIndex idx = RoadField.Current;
            GUILayout.Label(RoadState.StatusLine(), stat);
            string target = DesignModeOn() ? "roads.json (design mode is on, so new roads are built into world generation)" : "routes.json (design mode is off: roads.json is frozen with the world; they are carved into the loaded ground)";
            GUILayout.Label("A road you draw here goes to " + target + ".", sub);
            if (!open) return;

            GUILayout.Label("These roads are painted and kept clear of trees wherever the game builds terrain, on the server and on every client, with nobody near and in a world of any size. " +
                            "Carve adds an earthwork. They are saved in the world's roads.json, which is part of world generation: it changes only in design mode.", sub);
            if (!canEdit) GUILayout.Label(whyNot.Length > 0 ? whyNot : "Read-only.", warn);

            bool prevEnabled = GUI.enabled;
            GUI.enabled = canEdit;

            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter:", GUILayout.Width(44f));
            filter = GUILayout.TextField(filter ?? "", GUILayout.Width(180f));
            if (GUILayout.Button("+ New road", GUILayout.Height(22f), GUILayout.Width(100f))) NewRoad();
            GUILayout.EndHorizontal();

            DrawList(bold);
            DrawSelected(sub, bold, warn);
            DrawTools(sub, bold, stat, selectedRoute, routeMoved);

            GUI.enabled = prevEnabled;
            if (note.Length > 0) GUILayout.Label(note, sub);
            GUILayout.Label(saver.Pending ? "Unsaved changes (saving shortly)..." : (saver.Status.Length > 0 ? saver.Status : ""), sub);
            if (layout) ApplyDeferred();
        }

        private static bool DesignModeOn() { try { return DesignMode.Active; } catch { return false; } }

        private void DrawList(GUIStyle bold)
        {
            RebuildRows();
            GUILayout.Label($"{draft.Roads.Count} road(s), {draft.TotalLengthMetres() / 1000.0:N1} km in the file", bold);
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(ListRows * RowHeight + 6f));
            int first = Mathf.Clamp((int)(scroll.y / RowHeight), 0, Mathf.Max(0, rows.Count - 1));
            int last = Mathf.Min(rows.Count, first + ListRows + 2);
            GUILayout.Space(first * RowHeight);
            for (int i = first; i < last; i++)
            {
                Row r = rows[i];
                if (r.Header)
                {
                    bool isFolded = folded.Contains(r.Text);
                    bool now = GUILayout.Toggle(!isFolded, $"  {(r.Text.Length == 0 ? "(no group)" : r.Text)}  [{r.Count}]", GUILayout.Height(RowHeight));
                    if (now == isFolded) { if (isFolded) folded.Remove(r.Text); else folded.Add(r.Text); foldRev++; }
                }
                else
                {
                    bool sel = string.Equals(selectedId, r.Id, StringComparison.OrdinalIgnoreCase);
                    if (GUILayout.Toggle(sel, "      " + r.Text, GUI.skin.button, GUILayout.Height(RowHeight)) && !sel) selectedId = r.Id;
                }
            }
            GUILayout.Space(Mathf.Max(0, rows.Count - last) * RowHeight);
            GUILayout.EndScrollView();
        }

        private void RebuildRows()
        {
            if (rowsVersion == draftVersion && rowsFilter == filter && rowsFoldRev == foldRev && rows.Count > 0 == (draft.Roads.Count > 0)) return;
            rowsVersion = draftVersion; rowsFilter = filter; rowsFoldRev = foldRev;
            var list = new List<Row>();
            string f = (filter ?? "").Trim();
            var groups = new SortedDictionary<string, List<RoadDef>>(StringComparer.OrdinalIgnoreCase);
            foreach (RoadDef r in draft.Roads)
            {
                if (f.Length > 0 && r.Name.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0 && r.Id.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0 && r.Group.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0) continue;
                string key = r.Group;
                if (!groups.TryGetValue(key, out List<RoadDef>? g) || g == null) groups[key] = g = new List<RoadDef>();
                g.Add(r);
            }
            foreach (KeyValuePair<string, List<RoadDef>> kv in groups)
            {
                list.Add(new Row { Header = true, Text = kv.Key, Count = kv.Value.Count });
                if (folded.Contains(kv.Key)) continue;
                foreach (RoadDef r in kv.Value)
                    list.Add(new Row { Text = $"{(r.Enabled ? "" : "(off) ")}{(string.IsNullOrEmpty(r.Name) ? r.Id : r.Name)}  -  {r.PointCount} pts, {r.LengthMetres() / 1000.0:F1} km, {r.Width:F0} m, {StyleName(r.Style)}{(r.Carve ? ", carved" : "")}", Id = r.Id });
            }
            rows = list;
        }

        private static string StyleName(RoadStyle s) => s switch { RoadStyle.DirtTrail => "dirt", RoadStyle.PavedStone => "paved", RoadStyle.Cobblestone => "cobble", _ => "cleared" };

        private RoadDef? Selected()
        {
            if (selectedId.Length == 0) return null;
            return draft.Find(selectedId);
        }

        private void DrawSelected(GUIStyle sub, GUIStyle bold, GUIStyle warn)
        {
            RoadDef? r = Selected();
            if (r == null) { GUILayout.Label("Pick a road from the list, or '+ New road'.", sub); return; }
            bool changed = false;

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Name:", GUILayout.Width(44f));
            string name = GUILayout.TextField(r.Name ?? "", 120, GUILayout.Width(220f));
            if (name != r.Name) { r.Name = name; changed = true; }
            GUILayout.Label("Group:", GUILayout.Width(44f));
            string group = GUILayout.TextField(r.Group ?? "", 64, GUILayout.Width(110f));
            if (group != r.Group) { r.Group = group; changed = true; }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            bool en = GUILayout.Toggle(r.Enabled, " On", GUILayout.Width(50f));
            if (en != r.Enabled) { r.Enabled = en; changed = true; }
            GUILayout.Label("Surface:", GUILayout.Width(56f));
            foreach (RoadStyle s in new[] { RoadStyle.DirtTrail, RoadStyle.PavedStone, RoadStyle.Cobblestone, RoadStyle.ClearedTrack })
                if (GUILayout.Toggle(r.Style == s, StyleName(s), GUI.skin.button, GUILayout.Width(66f)) && r.Style != s) { r.Style = s; changed = true; }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label($"Width: {r.Width:F1} m", GUILayout.Width(110f));
            float w = GUILayout.HorizontalSlider(r.Width, RoadLimits.MinWidth, 16f);
            if (Mathf.Abs(w - r.Width) > 0.001f) { r.Width = Mathf.Round(w * 2f) / 2f; changed = true; }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            bool clear = GUILayout.Toggle(r.Clear, " Keep trees and rocks off", GUILayout.Width(170f));
            if (clear != r.Clear) { r.Clear = clear; changed = true; }
            GUILayout.Label($"Margin: {r.ClearMargin:F1} m", GUILayout.Width(100f));
            float m = GUILayout.HorizontalSlider(r.ClearMargin, 0f, 8f);
            if (Mathf.Abs(m - r.ClearMargin) > 0.001f) { r.ClearMargin = Mathf.Round(m * 2f) / 2f; changed = true; }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            bool dry = GUILayout.Toggle(r.DryOnly, " Dry ground only (no paint under water)", GUILayout.Width(280f));
            if (dry != r.DryOnly) { r.DryOnly = dry; changed = true; }
            bool carve = GUILayout.Toggle(r.Carve, " Carve an earthwork");
            if (carve != r.Carve) { r.Carve = carve; changed = true; }
            GUILayout.EndHorizontal();
            if (r.Carve)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Max grade: {r.MaxGrade * 100f:F0}%", GUILayout.Width(110f));
                float g = GUILayout.HorizontalSlider(r.MaxGrade, 0f, 0.6f);
                if (Mathf.Abs(g - r.MaxGrade) > 0.001f) { r.MaxGrade = Mathf.Round(g * 100f) / 100f; changed = true; }
                GUILayout.EndHorizontal();
                GUILayout.Label("A carved road lowers and raises the generated ground along its line (heights follow the terrain, limited by the grade). Players' tools work around it.", sub);
            }

            GUILayout.Label($"{r.PointCount} point(s), {r.LengthMetres() / 1000.0:F2} km" + (r.Waypoints.Count > 0 ? "" : "; points snap to the terrain"), sub);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("+ Node at crosshair", GUILayout.Height(22f)))
            {
                if (StudioRaycast.TryGetCrosshairHit(out Vector3 hit)) { EnsureWaypoints(r); r.Waypoints.Add(hit); changed = true; }
                else note = "Nothing under the crosshair.";
            }
            if (GUILayout.Button("+ Node at player", GUILayout.Height(22f)) && Player.m_localPlayer != null) { EnsureWaypoints(r); r.Waypoints.Add(Player.m_localPlayer.transform.position); changed = true; }
            if (GUILayout.Button("Undo node", GUILayout.Width(80f), GUILayout.Height(22f)) && r.PointCount > 0) { EnsureWaypoints(r); r.Waypoints.RemoveAt(r.Waypoints.Count - 1); changed = true; }
            if (GUILayout.Button("Snap heights", GUILayout.Width(90f), GUILayout.Height(22f)) && r.Waypoints.Count > 0)
            {
                for (int i = 0; i < r.Waypoints.Count; i++) r.Waypoints[i] = new Vector3(r.Waypoints[i].x, 0f, r.Waypoints[i].z);
                changed = true;
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(connecting ? "Searching..." : "Auto-connect A to B (follows the terrain)", GUILayout.Height(22f)))
            {
                if (connecting) note = "Still searching for a path...";
                else if (r.StartPoint == Vector3.zero || r.EndPoint == Vector3.zero) note = "Set point A and point B first (the buttons next to them).";
                else if (RouteState.Host != null) { connecting = true; note = "Searching for a path (a few milliseconds per frame)..."; RouteState.Host.StartCoroutine(Connect(r)); }
            }
            if (GUILayout.Button("A = player", GUILayout.Width(76f), GUILayout.Height(22f)) && Player.m_localPlayer != null) { r.StartPoint = Player.m_localPlayer.transform.position; r.StartPointName = "Player pos"; changed = true; }
            if (GUILayout.Button("B = player", GUILayout.Width(76f), GUILayout.Height(22f)) && Player.m_localPlayer != null) { r.EndPoint = Player.m_localPlayer.transform.position; r.EndPointName = "Player pos"; changed = true; }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Delete this road", GUILayout.Height(22f))) deleteRequest = r.Id;
            if (GUILayout.Button("Move to routes.json", GUILayout.Height(22f))) MoveToRoutes(r);
            GUILayout.EndHorizontal();

            if (changed) { draft.Sanitize(WorldSize.Current.TotalRadius); rowsVersion = -1; saver.Touch(1.5f); }
        }

        private static void EnsureWaypoints(RoadDef r)
        {
            if (r.Waypoints.Count == 0 && r.PointCount > 0) r.Waypoints = r.EffectiveWaypoints();
            r.Points.Clear();
        }

        private IEnumerator Connect(RoadDef r)
        {
            var outcome = new RoutePathfinder.Outcome();
            Vector3 a = r.StartPoint, b = r.EndPoint;
            yield return RoutePathfinder.SearchRoutine(a, b, outcome);
            connecting = false;
            if (outcome.Done && outcome.Path.Count >= 2)
            {
                RoadDef? live = draft.Find(r.Id);
                if (live != null) { live.Waypoints = outcome.Path; live.Points.Clear(); saver.Touch(1.0f); rowsVersion = -1; }
            }
            note = outcome.Note;
        }

        private void DrawTools(GUIStyle sub, GUIStyle bold, GUIStyle stat, RoutePath? selectedRoute, Action<RoutePath>? routeMoved)
        {
            GUILayout.Space(6f);
            GUILayout.Label("Import", bold);
            GUILayout.Label("valtima-routes.json (UO's roads: paved, 4 m wide, 1.5 m margin, dry ground only), valtima-roads.json or a routes.json. The path is on the machine that runs the world.", sub);
            GUILayout.BeginHorizontal();
            importPath = GUILayout.TextField(importPath ?? "", GUILayout.MinWidth(200f));
            importStreets = GUILayout.Toggle(importStreets, " + town streets", GUILayout.Width(110f));
            importReplace = GUILayout.Toggle(importReplace, " replace all", GUILayout.Width(90f));
            if (GUILayout.Button("Import", GUILayout.Width(64f), GUILayout.Height(22f))) DoImport();
            GUILayout.EndHorizontal();

            if (selectedRoute != null && routeMoved != null)
            {
                if (GUILayout.Button($"Build the selected route '{selectedRoute.Name}' into world generation (move it to roads.json)", GUILayout.Height(22f)))
                {
                    RoadNet next = draft.Clone();
                    RoadDef road = RoadDef.FromRoute(selectedRoute, carve: true);
                    if (next.Find(road.Id) != null) road.Id += "-road";
                    next.Roads.Add(road);
                    draft = next;
                    if (saver.Pending) saver.Poll(Save, force: true);
                    else Save();
                    if (RoadState.Net.Find(road.Id) != null) { routeMoved(selectedRoute); note = $"'{selectedRoute.Name}' is now a world-generation road (roads.json)."; }
                    selectedId = road.Id;
                }
            }

            GUILayout.Space(6f);
            GUILayout.Label("Trees already standing", bold);
            GUILayout.Label("Trees, rocks and bushes the world already placed on a road are removed only when you ask: count them first, then remove. Zones generated from now on keep the road clear by themselves; " +
                            "design-mode zone regeneration clears the rest. A tree a player planted that has grown looks wild: wards and player-made pieces within 24 m protect it.", sub);
            string? cannot = RoadSweep.CannotRun();
            bool running = sweep != null && !sweep.Done;
            bool pe = GUI.enabled;
            GUI.enabled = pe && cannot == null && !running && !RoadField.Current.IsEmpty;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Count them", GUILayout.Height(24f)) && RouteState.Host != null) { sweep = RoadSweep.Create(confirm: false); RouteState.Host.StartCoroutine(sweep.Routine()); sweepConfirmArmed = true; }
            GUI.enabled = GUI.enabled && sweep != null && sweep.Done && !sweep.Confirm && sweep.Counts.Candidates > 0 && sweepConfirmArmed;
            if (GUILayout.Button(sweep != null && sweep.Done && sweep.Counts.Candidates > 0 ? $"Remove {sweep.Counts.Candidates} object(s)" : "Remove them", GUILayout.Height(24f)) && RouteState.Host != null)
            {
                sweep = RoadSweep.Create(confirm: true);
                RouteState.Host.StartCoroutine(sweep.Routine());
                sweepConfirmArmed = false;
            }
            GUI.enabled = pe;
            GUILayout.EndHorizontal();
            if (cannot != null) GUILayout.Label("Not available here: " + cannot + ".", sub);
            if (sweep != null) GUILayout.Label(sweep.Done ? sweep.Message : $"{sweep.Message} {sweep.Progress * 100f:F0}%", stat);

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Rebuild roads", GUILayout.Height(24f))) note = RoadState.Rebuild();
            if (GUILayout.Button("Check (bw_roads check)", GUILayout.Height(24f))) RoadConsole.Check(s => note = s, 40);
            GUILayout.EndHorizontal();
            GUILayout.Label("Rebuild roads: resolves the carved roads again from the ground as it is now (after a sculpt or a mountain edit changed what a snapped road follows) and builds the loaded terrain near them again.", sub);
        }

        private void DoImport()
        {
            string path = (importPath ?? "").Trim().Trim('"');
            if (path.Length == 0) { note = "Type the path of the file to import."; return; }
            if (!RoadImport.TryReadFile(path, out string text, out string error)) { note = error; return; }
            RoadNet? incoming = RoadImport.FromAny(text, new UoImportOptions { Streets = importStreets }, out RoadImportReport report);
            if (incoming == null) { note = report.ToString(); return; }
            RoadNet next = importReplace ? incoming : RoadImport.Merge(draft, incoming, out _, out _);
            if (saver.Pending) saver.Poll(Save, force: true);
            if (RoadState.Apply(next, "import", out string message)) { draft = RoadState.Net.Clone(); draftVersion = RoadState.Version; rowsVersion = -1; note = report + ". " + message; }
            else note = message;
        }

        private void NewRoad()
        {
            int n = draft.Roads.Count + 1;
            string id = "road-" + n.ToString(CultureInfo.InvariantCulture);
            while (draft.Find(id) != null) id = "road-" + (++n).ToString(CultureInfo.InvariantCulture);
            var r = new RoadDef { Id = id, Name = "Road " + n, Style = RoadStyle.PavedStone, Width = 4f, Clear = true, ClearMargin = 1.5f, DryOnly = true, Carve = false };
            draft.Roads.Add(r);
            selectedId = id;
            rowsVersion = -1;
            saver.Touch(1.5f);
        }

        private void MoveToRoutes(RoadDef r)
        {
            RoutePath route = r.ToRoute();
            if (RouteState.Config.Routes.Exists(x => string.Equals(x.Id, route.Id, StringComparison.OrdinalIgnoreCase))) route.Id += "-r";
            RouteState.Config.Routes.Add(route);
            RouteState.Touched();
            RouteState.Save();
            draft.Roads.RemoveAll(x => string.Equals(x.Id, r.Id, StringComparison.OrdinalIgnoreCase));
            selectedId = "";
            rowsVersion = -1;
            saver.Touch(0.5f);
            note = $"'{r.Name}' moved to routes.json (it is carved into loaded ground now, not built into world generation).";
        }

        private void ApplyDeferred()
        {
            if (deleteRequest.Length == 0) return;
            draft.Roads.RemoveAll(x => string.Equals(x.Id, deleteRequest, StringComparison.OrdinalIgnoreCase));
            if (string.Equals(selectedId, deleteRequest, StringComparison.OrdinalIgnoreCase)) selectedId = "";
            deleteRequest = "";
            rowsVersion = -1;
            saver.Touch(1.0f);
        }

        // ------------------------------------------------------------------------------------------------------------ the world overlay

        public void DrawGizmos()
        {
            RoadDef? r = Selected();
            if (r == null) return;
            List<Vector3> wp = r.EffectiveWaypoints();
            if (wp.Count < 2) return;
            Camera? cam = Camera.main;
            Vector3 eye = cam != null ? cam.transform.position : Vector3.zero;
            var col = new Color(0.4f, 0.9f, 1f, 0.9f);
            for (int i = 0; i + 1 < wp.Count; i++)
            {
                Vector3 a = Lift(wp[i]), b = Lift(wp[i + 1]);
                if ((a - eye).sqrMagnitude > 600f * 600f && (b - eye).sqrMagnitude > 600f * 600f) continue;
                SceneOverlayGui.DrawLine(a, b, col, 2.5f);
                Vector3 fwd = (b - a).normalized;
                Vector3 right = Vector3.Cross(fwd, Vector3.up).normalized * (r.Width * 0.5f);
                SceneOverlayGui.DrawLine(a - right, a + right, col, 1.2f);
            }
        }

        private static Vector3 Lift(Vector3 w)
        {
            if (RoutePath.SnapsToTerrain(w) && WorldGenerator.instance != null) w.y = WorldGenerator.instance.GetHeight(w.x, w.z);
            return w + Vector3.up * 0.3f;
        }
    }
}
