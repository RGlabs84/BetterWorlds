using System;
using System.Collections.Generic;
using System.Globalization;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.UI;
using BetterWorlds.Lakes.Rivers;
using BetterWorlds.Lakes.Water;
using UnityEngine;

namespace BetterWorlds.Lakes.UI
{
    /// <summary>
    /// F7 tab for rivers and streams (WATER-DESIGN 3.9). Rivers are sea-level channels carved into the terrain (boats float in them); streams are carved grooves with stepped water and
    /// falls above the sea. A river is a polyline of points with a width and a bed height; you add points at the crosshair or under your feet, and every change is written to
    /// rivers.json a moment after you stop (design mode, host or admin) and announced to the zones around it.
    /// </summary>
    public class RiversStudioTab : IStudioTab
    {
        public string TabTitle => "Rivers";
        public int TabOrder => 41;

        private static GUIStyle? headerStyle, subTextStyle;
        private int selected;
        private int selectedPoint;
        private string status = "";
        private float statusTime = -100f;
        private Vector2 listScroll, messageScroll;
        private bool subscribed;

        internal void Reset()
        {
            selected = 0;
            selectedPoint = 0;
            status = "";
            RiversDesign.Reset();
        }

        private void SetStatus(string text)
        {
            status = text;
            statusTime = Time.unscaledTime;
            Log.Info(text);
            try { if (Player.m_localPlayer != null) Player.m_localPlayer.Message(MessageHud.MessageType.Center, text); }
            catch (Exception) { /* best effort */ }
        }

        private void EnsureLoaded()
        {
            if (!subscribed)
            {
                subscribed = true;
                RiverSet.Published += _ => { if (!RiversDesign.Dirty) RiversDesign.LoadWorking(); };
            }
            if (RiversDesign.Working.Count == 0 && RiverSet.Current.Rivers.Count > 0 && !RiversDesign.Dirty) RiversDesign.LoadWorking();
        }

        public void DrawTab(Rect clientArea)
        {
            InitStyles();
            EnsureLoaded();
            bool inWorld = WorldConfigStore.InWorld;
            bool canEdit = RiversDesign.CanEdit(out string why);
            List<River> list = RiversDesign.Working;
            if (selected >= list.Count) selected = Math.Max(0, list.Count - 1);

            GUILayout.BeginVertical();
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label("<b>Rivers and streams</b>", headerStyle);
            if (!inWorld) GUILayout.Label("No world is loaded. Rivers shape a world's terrain; author them with the Studio for a new world, or load a world and use design mode.", subTextStyle);
            else if (!canEdit) GUILayout.Label("<color=#ffcc66>" + why + "</color>", subTextStyle);
            else GUILayout.Label($"World <b>{WorldConfigStore.ActiveWorldKey}</b>: design mode is on. Every change is written to rivers.json a moment after you stop and the zones around it are rebuilt ({(RiversDesign.Dirty ? "saving..." : "saved")}).", subTextStyle);
            GUILayout.Label("A <b>river</b> is a channel carved to 27 m under the sea (3 m deep by default): vanilla's sea fills it, boats float and swimmers swim, the map and the zone tools see it. A <b>stream</b> is a groove with its own stepped water above the sea; steep stretches become waterfalls. The carve only lowers the ground and is the same on every machine.", subTextStyle);
            GUILayout.Label($"Now: {RiverSet.Current.Describe()}.", subTextStyle);
            GUILayout.EndVertical();

            if (RiversDesign.LastNotifyText.Length > 0 && Time.unscaledTime - RiversDesign.LastNotifyTime < 120f)
                GUILayout.Label("<color=#94a3b8>" + RiversDesign.LastNotifyText + "</color>", subTextStyle);

            GUILayout.Space(6f);
            GUILayout.Label("1. Rivers and streams", headerStyle);
            GUI.enabled = canEdit;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("+ River here", GUILayout.Height(26f))) NewAtPlayer(RiverKind.River);
            if (GUILayout.Button("+ Stream here", GUILayout.Height(26f))) NewAtPlayer(RiverKind.Stream);
            if (GUILayout.Button("Duplicate", GUILayout.Height(26f), GUILayout.Width(80f)) && list.Count > 0) Duplicate(list[selected]);
            GUILayout.EndHorizontal();
            GUI.enabled = true;

            listScroll = GUILayout.BeginScrollView(listScroll, GUILayout.Height(Mathf.Min(150f, 22f * Math.Max(2, list.Count) + 6f)));
            for (int i = 0; i < list.Count; i++)
            {
                River r = list[i];
                string label = $"{(i == selected ? ">" : " ")} {(r.Kind == RiverKind.River ? "River" : "Stream")}  {r.Name}  ({r.Points.Length} pts, {r.Length:0} m){(r.Enabled ? "" : "  [off]")}{(r.NoGroove ? "  [no groove]" : "")}";
                if (GUILayout.Button(label, GUI.skin.label)) { selected = i; selectedPoint = 0; }
            }
            GUILayout.EndScrollView();

            if (list.Count > 0 && selected >= 0 && selected < list.Count) DrawSelected(list[selected], canEdit);

            GUILayout.Space(8f);
            GUILayout.Label("3. Defaults for all rivers", headerStyle);
            GUI.enabled = canEdit;
            RiverSettings s = RiversDesign.WorkingSettings;
            SettingSlider("River depth below the sea", ref s.RiverDepth, RiverSettings.MinRiverDepth, RiverSettings.MaxRiverDepth, "m", "Boats need depth: 3 m floats a Karve and a raft; a Longship wants more.");
            SettingSlider("River width", ref s.RiverWidth, RiverSettings.MinRiverWidth, RiverSettings.MaxRiverWidth, "m", null);
            SettingSlider("Stream width", ref s.StreamWidth, RiverSettings.MinStreamWidth, RiverSettings.MaxStreamWidth, "m", null);
            SettingSlider("Stream water depth", ref s.StreamDepth, RiverSettings.MinStreamDepth, RiverSettings.MaxStreamDepth, "m", null);
            SettingSlider("Fall slope (drop per metre)", ref s.FallSlope, RiverSettings.MinFallSlope, RiverSettings.MaxFallSlope, "", "A stretch whose bed drops more than this per metre of path is a waterfall.");
            bool clear = GUILayout.Toggle(s.ClearBeds, "  Keep stream corridors clear of trees, rocks and bushes");
            if (clear != s.ClearBeds && GUI.enabled) { s.ClearBeds = clear; RiversDesign.Touch(); }
            bool map = GUILayout.Toggle(s.MapRivers, "  Draw rivers and streams on the map");
            if (map != s.MapRivers && GUI.enabled) { s.MapRivers = map; RiversDesign.Touch(); }
            GUI.enabled = true;

            RiverReport? rep = RiversDesign.Report;
            if (rep != null && rep.Issues.Count > 0)
            {
                GUILayout.Space(6f);
                GUILayout.Label($"4. What the reader changed ({rep.Errors} error(s), {rep.Warnings} warning(s))", headerStyle);
                messageScroll = GUILayout.BeginScrollView(messageScroll, GUILayout.Height(Mathf.Min(140f, 18f * rep.Issues.Count + 6f)));
                foreach (RiverIssue i in rep.Issues)
                    GUILayout.Label((i.Severity == IssueSeverity.Error ? "<color=#ff8080>" : "<color=#ffe08a>") + i.ToString() + "</color>", subTextStyle);
                GUILayout.EndScrollView();
            }
            if (!string.IsNullOrEmpty(RiversDesign.LastMessage)) GUILayout.Label("<color=#ffe08a>" + RiversDesign.LastMessage + "</color>", subTextStyle);
            if (!string.IsNullOrEmpty(status) && Time.unscaledTime - statusTime < 20f) GUILayout.Label("<color=#ffe08a>" + status + "</color>", subTextStyle);
            GUILayout.EndVertical();
        }

        private void SettingSlider(string label, ref float value, float min, float max, string unit, string? hint)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{label}: {value:0.##} {unit}", GUILayout.Width(250f));
            float shown = value;
            float v = GUILayout.HorizontalSlider(shown, min, max);
            if (GUI.enabled && Math.Abs(v - shown) > (max - min) / 400f) { value = v; RiversDesign.Touch(); }
            GUILayout.EndHorizontal();
            if (hint != null) GUILayout.Label(hint, subTextStyle);
        }

        private void DrawSelected(River r, bool canEdit)
        {
            GUILayout.Space(6f);
            GUILayout.Label("2. Selected: " + r.Name, headerStyle);
            GUI.enabled = canEdit;
            GUILayout.BeginHorizontal();
            GUILayout.Label("Id", GUILayout.Width(40f));
            string id = GUILayout.TextField(r.Id, 40, GUILayout.Width(150f));
            if (id != r.Id && RiverFile.ValidId(id) && !RiversDesign.Working.Exists(o => !ReferenceEquals(o, r) && o.Id == id)) { r.Id = id; RiversDesign.Touch(); }
            GUILayout.Label("Name", GUILayout.Width(44f));
            string name = GUILayout.TextField(r.Name, RiverFile.MaxNameLength);
            if (name != r.Name) { r.Name = name; RiversDesign.Touch(); }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            bool isStream = r.Kind == RiverKind.Stream;
            if (GUILayout.Toggle(!isStream, "River", "Button") && isStream) SetKind(r, RiverKind.River);
            if (GUILayout.Toggle(isStream, "Stream", "Button") && !isStream) SetKind(r, RiverKind.Stream);
            bool en = GUILayout.Toggle(r.Enabled, "  Enabled");
            if (en != r.Enabled) { r.Enabled = en; RiversDesign.Touch(); }
            if (GUILayout.Button("Reverse", GUILayout.Width(70f))) { Array.Reverse(r.Points); RiversDesign.Touch(); selectedPoint = 0; }
            bool deleteRequested = GUILayout.Button("Delete", GUILayout.Width(70f));
            GUILayout.EndHorizontal();
            if (deleteRequested)
            {
                RiversDesign.Working.Remove(r);
                RiversDesign.Touch();
                selectedPoint = 0;
                GUI.enabled = true;
                SetStatus($"'{r.Id}' deleted.");
                return;
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label("Source", GUILayout.Width(50f));
            string src = GUILayout.TextField(r.Source ?? "", 60, GUILayout.Width(150f));
            if (src != (r.Source ?? "")) { r.Source = src.Length == 0 ? null : src; RiversDesign.Touch(); }
            if (GUILayout.Button("<lake>", GUILayout.Width(56f))) CycleLake(r, true);
            GUILayout.Label("Mouth", GUILayout.Width(46f));
            string mouth = GUILayout.TextField(r.Mouth ?? "", 60, GUILayout.Width(150f));
            if (mouth != (r.Mouth ?? "")) { r.Mouth = mouth.Length == 0 ? null : mouth; RiversDesign.Touch(); }
            if (GUILayout.Button("sea", GUILayout.Width(40f))) { r.Mouth = "sea"; RiversDesign.Touch(); }
            if (GUILayout.Button("<lake>", GUILayout.Width(56f))) CycleLake(r, false);
            GUILayout.EndHorizontal();
            GUILayout.Label("Source: lake:&lt;id&gt; (a stream that leaves a lake). Mouth: sea, river:&lt;id&gt; or lake:&lt;id&gt;; the last point should be close to it.", subTextStyle);

            // depth / clear
            float dMin = isStream ? RiverSettings.MinStreamDepth : RiverSettings.MinRiverDepth, dMax = isStream ? RiverSettings.MaxStreamDepth : RiverSettings.MaxRiverDepth;
            GUILayout.BeginHorizontal();
            GUILayout.Label(isStream ? $"Water depth: {r.Depth:0.##} m" : $"Channel depth: {r.Depth:0.##} m", GUILayout.Width(250f));
            float dv = r.Depth;
            float nd = GUILayout.HorizontalSlider(dv, dMin, dMax);
            if (GUI.enabled && Math.Abs(nd - dv) > (dMax - dMin) / 400f) { r.Depth = nd; r.HasDepth = true; RiversDesign.Touch(); }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Clearing past the water: {r.Clear:0.#} m", GUILayout.Width(250f));
            float cv = r.Clear;
            float nc = GUILayout.HorizontalSlider(cv, 0f, RiverFile.ClearMax);
            if (GUI.enabled && Math.Abs(nc - cv) > 0.05f) { r.Clear = nc; r.HasClear = true; RiversDesign.Touch(); }
            GUILayout.EndHorizontal();

            // points
            GUILayout.Space(4f);
            if (r.Points.Length > 0)
            {
                selectedPoint = Mathf.Clamp(selectedPoint, 0, r.Points.Length - 1);
                RiverPoint p = r.Points[selectedPoint];
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Point [{selectedPoint + 1}/{r.Points.Length}]  X {p.X:0}  Z {p.Z:0}", GUILayout.Width(250f));
                GUI.enabled = true;
                if (GUILayout.Button("<", GUILayout.Width(28f)) && selectedPoint > 0) selectedPoint--;
                if (GUILayout.Button(">", GUILayout.Width(28f)) && selectedPoint < r.Points.Length - 1) selectedPoint++;
                GUI.enabled = canEdit;
                if (GUILayout.Button("Move to crosshair")) MovePointToCrosshair(r);
                GUILayout.EndHorizontal();

                float wMin = isStream ? RiverFile.StreamWidthMin : RiverFile.RiverWidthMin, wMax = isStream ? RiverFile.StreamWidthMax : RiverFile.RiverWidthMax;
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Width here: {p.Width:0.#} m{(p.HasWidth ? "" : " (default)")}", GUILayout.Width(250f));
                float nw = GUILayout.HorizontalSlider(p.Width, wMin, wMax);
                if (GUI.enabled && Math.Abs(nw - p.Width) > (wMax - wMin) / 400f) { r.Points[selectedPoint] = p.WithWidth(nw); RiversDesign.Touch(); r.RecomputeLength(); }
                GUILayout.EndHorizontal();

                float bMin = isStream ? RiverFile.StreamBedMin : RiverFile.RiverBedMin, bMax = isStream ? 400f : RiverFile.RiverBedMax;
                GUILayout.BeginHorizontal();
                GUILayout.Label(p.HasBed ? $"Bed height here: {p.BedY:0.0} m" : "Bed height here: none yet", GUILayout.Width(250f));
                float shownBed = p.HasBed ? p.BedY : (isStream ? WaterTemplate.GroundHeight(p.X, p.Z) : 30f - r.Depth);
                float nb = GUILayout.HorizontalSlider(Mathf.Clamp(shownBed, bMin, Math.Max(bMax, shownBed)), bMin, Math.Max(bMax, shownBed));
                if (GUI.enabled && Math.Abs(nb - shownBed) > 0.05f) { r.Points[selectedPoint] = p.WithBed(nb); RiversDesign.Touch(); }
                GUILayout.EndHorizontal();
            }

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Add point at crosshair", GUILayout.Height(26f))) AddPointAtCrosshair(r);
            if (GUILayout.Button("Add point here", GUILayout.Height(26f))) AddPointAtPlayer(r);
            if (GUILayout.Button("Undo point", GUILayout.Height(26f)) && r.Points.Length > 0) { Array.Resize(ref r.Points, r.Points.Length - 1); r.RecomputeLength(); selectedPoint = Math.Min(selectedPoint, Math.Max(0, r.Points.Length - 1)); RiversDesign.Touch(); }
            if (GUILayout.Button("Delete point", GUILayout.Height(26f)) && r.Points.Length > 0) DeletePoint(r);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Fill missing bed heights", GUILayout.Height(26f))) FillBeds(r);
            if (GUILayout.Button("Trace downhill from crosshair", GUILayout.Height(26f))) TraceDownhill(r);
            GUILayout.EndHorizontal();
            GUILayout.Label("There is no smoothing in the game: the carve is piecewise linear between your points, so give a point about every 8 to 16 m on a bend (or run river_cli.py smooth on the file).", subTextStyle);
            GUI.enabled = true;
        }

        // ------------------------------------------------------------------ actions

        private void NewAtPlayer(RiverKind kind)
        {
            if (!StudioAuthority.RequireEdit("Add river")) return;
            if (Player.m_localPlayer == null) { SetStatus("No player in the world."); return; }
            Vector3 pos = Player.m_localPlayer.transform.position;
            string stem = kind == RiverKind.River ? "river" : "stream";
            var r = new River { Id = RiversDesign.FreeId(stem), Kind = kind, Enabled = true };
            r.Name = kind == RiverKind.River ? "River " + (RiversDesign.Working.Count + 1) : "Stream " + (RiversDesign.Working.Count + 1);
            r.Depth = RiversDesign.WorkingSettings.DepthOf(kind);
            r.Clear = kind == RiverKind.Stream ? RiversDesign.WorkingSettings.BedShore : 0f;
            r.Points = new[] { MakePoint(r, pos.x, pos.z) };
            r.RecomputeLength();
            RiversDesign.Working.Add(r);
            selected = RiversDesign.Working.Count - 1;
            selectedPoint = 0;
            RiversDesign.Touch();
            SetStatus($"{(kind == RiverKind.River ? "River" : "Stream")} '{r.Id}' started at your feet. Add points at the crosshair along its course, from the source to the mouth.");
        }

        private RiverPoint MakePoint(River r, float x, float z)
        {
            float width = RiversDesign.WorkingSettings.WidthOf(r.Kind);
            if (r.Points.Length > 0) { RiverPoint last = r.Points[r.Points.Length - 1]; width = last.Width; }
            bool hasW = r.Points.Length > 0 && r.Points[r.Points.Length - 1].HasWidth;
            if (r.Kind == RiverKind.River) return new RiverPoint(x, z, width, hasW, 30f - r.Depth, true);
            return new RiverPoint(x, z, width, hasW, float.NaN, false);
        }

        private void AddPointAtCrosshair(River r)
        {
            if (!StudioAuthority.RequireEdit("Add river point")) return;
            if (!StudioRaycast.TryGetCrosshairHit(out Vector3 hit, 1500f)) { SetStatus("Aim the crosshair at the ground."); return; }
            AddPoint(r, hit.x, hit.z);
        }

        private void AddPointAtPlayer(River r)
        {
            if (!StudioAuthority.RequireEdit("Add river point")) return;
            if (Player.m_localPlayer == null) { SetStatus("No player in the world."); return; }
            Vector3 p = Player.m_localPlayer.transform.position;
            AddPoint(r, p.x, p.z);
        }

        private void AddPoint(River r, float x, float z)
        {
            if (r.Points.Length >= RiverFile.MaxPointsPerRiver) { SetStatus($"A river has at most {RiverFile.MaxPointsPerRiver} points."); return; }
            RiverPoint np = MakePoint(r, x, z);
            if (r.Points.Length > 0)
            {
                RiverPoint last = r.Points[r.Points.Length - 1];
                double dx = x - last.X, dz = z - last.Z;
                if (dx * dx + dz * dz < RiverFile.MergeMetres * RiverFile.MergeMetres) { SetStatus("That is less than 2 m from the last point; move on."); return; }
                if (r.Kind == RiverKind.Stream && last.HasBed)
                {
                    // a new stream point continues the bed down the ground (never up)
                    float ground = NaturalGround(x, z);
                    np = new RiverPoint(x, z, np.Width, np.HasWidth, Mathf.Min(last.BedY, ground - 0.4f), true);
                }
            }
            Array.Resize(ref r.Points, r.Points.Length + 1);
            r.Points[r.Points.Length - 1] = np;
            r.RecomputeLength();
            selectedPoint = r.Points.Length - 1;
            RiversDesign.Touch();
        }

        private void MovePointToCrosshair(River r)
        {
            if (!StudioAuthority.RequireEdit("Move river point")) return;
            if (!StudioRaycast.TryGetCrosshairHit(out Vector3 hit, 1500f)) { SetStatus("Aim the crosshair at the ground."); return; }
            RiverPoint p = r.Points[selectedPoint];
            r.Points[selectedPoint] = p.WithXZ(hit.x, hit.z);
            r.RecomputeLength();
            RiversDesign.Touch();
        }

        private void DeletePoint(River r)
        {
            var list = new List<RiverPoint>(r.Points);
            list.RemoveAt(Mathf.Clamp(selectedPoint, 0, list.Count - 1));
            r.Points = list.ToArray();
            r.RecomputeLength();
            selectedPoint = Math.Min(selectedPoint, Math.Max(0, r.Points.Length - 1));
            RiversDesign.Touch();
        }

        private void SetKind(River r, RiverKind kind)
        {
            r.Kind = kind;
            r.Depth = RiversDesign.WorkingSettings.DepthOf(kind);
            r.HasDepth = false;
            r.Clear = kind == RiverKind.Stream ? RiversDesign.WorkingSettings.BedShore : 0f;
            r.HasClear = false;
            // a river's bed is 30 - depth, a stream's is the ground: the points keep their places and lose their bed heights
            for (int i = 0; i < r.Points.Length; i++)
            {
                RiverPoint p = r.Points[i];
                r.Points[i] = kind == RiverKind.River ? new RiverPoint(p.X, p.Z, p.Width, p.HasWidth, 30f - r.Depth, true) : new RiverPoint(p.X, p.Z, p.Width, p.HasWidth, float.NaN, false);
            }
            RiversDesign.Touch();
        }

        private void Duplicate(River r)
        {
            River c = r.Copy();
            c.Id = RiversDesign.FreeId(r.Id);
            c.Name = r.Name + " copy";
            for (int i = 0; i < c.Points.Length; i++) c.Points[i] = c.Points[i].WithXZ(c.Points[i].X + 30f, c.Points[i].Z + 30f);
            RiversDesign.Working.Add(c);
            selected = RiversDesign.Working.Count - 1;
            RiversDesign.Touch();
        }

        private void CycleLake(River r, bool source)
        {
            List<Core.LakeDefinition> lakes = Core.LakeRuntime.Config.Lakes;
            if (lakes.Count == 0) { SetStatus("There are no lakes in lakes.json."); return; }
            string cur = source ? r.Source ?? "" : r.Mouth ?? "";
            int at = lakes.FindIndex(l => "lake:" + l.Id == cur);
            string next = "lake:" + lakes[(at + 1) % lakes.Count].Id;
            if (source) r.Source = next; else r.Mouth = next;
            RiversDesign.Touch();
        }

        /// <summary>The natural ground (what the world generates, no river in it), at a point.</summary>
        private static float NaturalGround(float x, float z)
        {
            WorldGenerator? wg = WorldGenerator.instance;
            if (wg == null) return WaterTemplate.GroundHeight(x, z);
            using (RiverCarve.Suppress()) return wg.GetHeight(x, z);
        }

        /// <summary>Stream points without a bed get the running minimum of the ground minus 0.4 m (never climbing); a river's get 30 minus its depth.</summary>
        private void FillBeds(River r)
        {
            if (!StudioAuthority.RequireEdit("Fill bed heights")) return;
            float run = float.MaxValue;
            for (int i = 0; i < r.Points.Length; i++)
            {
                RiverPoint p = r.Points[i];
                if (r.Kind == RiverKind.River) { if (!p.HasBed) r.Points[i] = p.WithBed(30f - r.Depth); continue; }
                float bed = p.HasBed ? p.BedY : NaturalGround(p.X, p.Z) - 0.4f;
                run = Math.Min(run, bed);
                r.Points[i] = p.WithBed(Math.Max(RiverFile.StreamBedMin, run));
            }
            RiversDesign.Touch();
            SetStatus($"Bed heights filled for '{r.Id}' from the ground.");
        }

        /// <summary>Replaces the points with the steepest-descent path from the crosshair to the sea, a lake or a hollow (Tarn's walk), a point every 8 m.</summary>
        private void TraceDownhill(River r)
        {
            if (!StudioAuthority.RequireEdit("Trace downhill")) return;
            if (!StudioRaycast.TryGetCrosshairHit(out Vector3 hit, 1500f)) { SetStatus("Aim the crosshair at the ground where the stream should start."); return; }
            WorldGenerator? wg = WorldGenerator.instance;
            if (wg == null) return;
            var pts = new List<Vector3> { new Vector3(hit.x, NaturalGround(hit.x, hit.z), hit.z) };
            var others = new List<LakeBoxRef>();
            foreach (WaterLakeRt rt in WaterRuntime.Lakes) if (!rt.IsSea) others.Add(new LakeBoxRef(rt.L.Id, rt.L.MinX, rt.L.MinZ, rt.L.MaxX, rt.L.MaxZ, rt.L.Level));
            float sea = RiversDesign.SeaLevel();
            string end;
            using (RiverCarve.Suppress())
                end = StreamPlanner.Walk(pts, new Vector2(0f, 0f), "", (x, z) => wg.GetHeight(x, z), 1500f, others, sea, out bool inWater, System.Threading.CancellationToken.None);
            if (pts.Count < 3) { SetStatus($"The ground does not run downhill from there ({end})."); return; }
            var plan = new StreamPlan { Points = pts.ToArray() };
            List<RiverPoint> baked = StreamPlanner.Bake(plan, 8f, r.Kind == RiverKind.Stream ? RiversDesign.WorkingSettings.StreamWidth : RiversDesign.WorkingSettings.RiverWidth);
            if (baked.Count < 2) { SetStatus("The path was too short."); return; }
            r.Points = baked.ToArray();
            if (r.Kind == RiverKind.River) for (int i = 0; i < r.Points.Length; i++) r.Points[i] = r.Points[i].WithBed(30f - r.Depth);
            r.RecomputeLength();
            selectedPoint = 0;
            RiversDesign.Touch();
            SetStatus($"Traced {r.Points.Length} points, {r.Length:0} m, ending {end}.");
        }

        // ------------------------------------------------------------------ gizmos

        public void DrawSceneGizmos()
        {
            List<River> list = RiversDesign.Working;
            if (list.Count == 0 && RiverSet.Current.Rivers.Count > 0) return;
            Camera? cam = Camera.main;
            Vector3 eye = cam != null ? cam.transform.position : Vector3.zero;
            for (int ri = 0; ri < list.Count; ri++)
            {
                River r = list[ri];
                Color col = r.Kind == RiverKind.River ? new Color(0.15f, 0.55f, 1f, 0.95f) : new Color(0.45f, 0.85f, 1f, 0.95f);
                if (!r.Enabled) col = new Color(0.5f, 0.5f, 0.5f, 0.7f);
                bool sel = ri == selected;
                Vector3 prev = default; bool havePrev = false;
                int stride = Math.Max(1, r.Points.Length / 300);
                for (int i = 0; i < r.Points.Length; i += stride)
                {
                    RiverPoint p = r.Points[i];
                    float dx = p.X - eye.x, dz = p.Z - eye.z;
                    if (dx * dx + dz * dz > 900f * 900f) { havePrev = false; continue; }
                    Vector3 v = new Vector3(p.X, WaterTemplate.GroundHeight(p.X, p.Z) + 1.5f, p.Z);
                    if (havePrev) SceneOverlayGui.DrawLine3D(prev, v, col, sel ? 3f : 2f);
                    if (sel)
                    {
                        float hw = p.Width * 0.5f;
                        SceneOverlayGui.DrawWireCircleXZ(v, hw, new Color(col.r, col.g, col.b, 0.35f), 12, 1f);
                        if (i == selectedPoint) SceneOverlayGui.DrawWireSphere(v, 2.5f, Color.yellow, 10, 2f);
                    }
                    prev = v; havePrev = true;
                }
                if (sel && r.Points.Length > 0)
                {
                    RiverPoint f = r.Points[0];
                    SceneOverlayGui.DrawLabel3D(new Vector3(f.X, WaterTemplate.GroundHeight(f.X, f.Z) + 4f, f.Z), $"{r.Name} ({(r.Kind == RiverKind.River ? "river" : "stream")})", Color.yellow);
                }
            }
        }

        private static void InitStyles()
        {
            headerStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold, richText = true, normal = { textColor = new Color(0.3f, 0.85f, 1.0f) } };
            subTextStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 11, fontStyle = FontStyle.Italic, wordWrap = true, richText = true, normal = { textColor = new Color(0.75f, 0.75f, 0.75f) } };
        }
    }
}
