using System;
using System.Collections.Generic;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.UI;
using BetterWorlds.Lakes.Core;
using BetterWorlds.Lakes.Rivers;
using BetterWorlds.Lakes.Water;
using UnityEngine;

namespace BetterWorlds.Lakes.UI
{
    /// <summary>
    /// Studio tab for BetterLakes. Every change is saved to the world's lakes.json shortly after you stop dragging; only the host / an
    /// admin may change lakes (everybody else sees the server's lakes read-only).
    /// </summary>
    public class LakesStudioTab : IStudioTab
    {
        public string TabTitle => "Lakes";
        public int TabOrder => 40;

        public const float SliderMinRadius = 20f, SliderMaxRadius = 600f;

        private static GUIStyle? headerStyle;
        private static GUIStyle? subTextStyle;
        private static GUIStyle? boldStyle;

        private int _selectedLakeIndex = 0;
        private string _status = "";
        private float _statusTime = -100f;

        internal void Reset()
        {
            _selectedLakeIndex = 0;
            _status = "";
        }

        private void SetStatus(string text)
        {
            _status = text;
            _statusTime = Time.unscaledTime;
            Log.Info(text);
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
            LakeConfig config = LakeRuntime.Config;
            bool inWorld = WorldConfigStore.InWorld;
            bool remote = WorldConfigStore.IsRemoteClient;
            bool canEdit = (!remote || (LakeDesign.DesignActive && LakeDesign.CanEdit)) && (!inWorld || StudioAuthority.CanEditWorld);

            GUILayout.BeginVertical();

            // ---------------------------------------------------------------- status
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label("<b>Lakes</b>", headerStyle);
            if (!inWorld)
                GUILayout.Label("No world is loaded. Lakes can only be placed inside a world; they belong to the world they are made in.", subTextStyle);
            else if (remote)
            {
                GUILayout.Label("These lakes come from the <b>server</b> (read-only here).", subTextStyle);
                GUILayout.Label("<color=#ffcc66>Lakes the host adds or changes reach you live. The server measures cuts and decides the drain, so the levels you see follow it.</color>", subTextStyle);
            }
            else if (!canEdit)
                GUILayout.Label("Only the host or an admin can change lakes.", subTextStyle);
            else
                GUILayout.Label($"World <b>{WorldConfigStore.ActiveWorldKey}</b>: lakes are saved with this world automatically ({(LakeRuntime.Dirty ? "saving..." : "saved")}).", subTextStyle);
            if (inWorld && !remote && LakeRuntime.CameFromTemplate)
                GUILayout.Label("<color=#ffcc66>These lakes were copied from your lakes.json template when this world was created (by design). Delete any you do not want in this world.</color>", subTextStyle);
            GUILayout.Label(WaterRuntime.Mode == WaterRuntime.BodyMode.Disc
                ? "Lakes are drawn as <b>round discs</b> at a fixed height (LakeBodies \"disc\"): swimming and boats work, but a disc does not follow the ground. 'Excavate' digs its bowl into the ground (persistent, like hoe work) and builds a rim where the shore is lower than the water."
                : "A lake is <b>real water in its basin</b>: vanilla's own sea tiles and swim boxes fill every hollow of the ground below the lake's level, joined to its centre, so the shore follows the land. Boats float, you swim, the map shows it. 'Excavate' digs a bowl and rim into the ground; 'Fit to the natural basin' sets the level just under the spill point of the hollow the lake sits in.", subTextStyle);
            if (WaterRuntime.TarnPresent)
                GUILayout.Label("<color=#ff9a66>Tarn is installed: BetterWorlds builds no lake or stream water so the two never draw the same lake twice. Convert Tarn's list with tools/lake-designer/lake_cli.py from-tarn and remove the Tarn plugin.</color>", subTextStyle);
            GUILayout.EndVertical();

            if (inWorld && LakeDesign.DesignActive)
            {
                GUILayout.Space(4f);
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.Label("<color=#7CFC9A><b>DESIGN MODE IS ON</b></color>", headerStyle);
                GUILayout.Label("Lake changes regenerate the affected zones (natural trees, rocks and locations are re-spawned around the lake); zones with player builds are protected and skipped. " +
                                (remote ? "The host's lake edits arrive here live." : "Everyone connected receives each change a moment after you stop editing."), subTextStyle);
                string? pending = LakeDesign.PendingText(config);
                if (pending != null) GUILayout.Label("<color=#ffe08a>Waiting to be sent: " + pending + ".</color>", subTextStyle);
                if (LakeDesign.LastNotifyText.Length > 0 && Time.unscaledTime - LakeDesign.LastNotifyTime < 120f)
                    GUILayout.Label("<color=#94a3b8>" + LakeDesign.LastNotifyText + "</color>", subTextStyle);
                GUILayout.EndVertical();
            }

            GUILayout.Space(6f);

            // ---------------------------------------------------------------- 1. lakes
            GUILayout.Label("1. Lakes & Mountain Tarns", headerStyle);
            GUI.enabled = canEdit;
            bool lakesOn = GUILayout.Toggle(config.ElevatedLakesEnabled, "  Lakes active");
            if (lakesOn != config.ElevatedLakesEnabled) { config.ElevatedLakesEnabled = lakesOn; LakeRuntime.MarkDirty(); }
            bool basin = GUILayout.Toggle(!config.DiscBodies, "  Draw lakes as real water in their basin (off: round discs, the older look)");
            if (basin == config.DiscBodies) { config.LakeBodies = basin ? LakeConfig.BodiesBasin : LakeConfig.BodiesDisc; LakeRuntime.MarkDirty(); }
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Water depth look: {config.DepthScale:0.00}", GUILayout.Width(200f));
            float ds = config.DepthScale;
            if (UserSlider(ref ds, 0f, 3f, 0.01f)) { config.DepthScale = ds; WaterAccess.DepthScale = ds; WaterAccess.Reapply(); LakeRuntime.MarkDirty(); }
            GUILayout.EndHorizontal();
            GUILayout.Label("Lower is calmer and greener, higher bluer and rougher (the shader's colour, foam and waves follow depth; 1 is sea-like).", subTextStyle);
            bool clearing = GUILayout.Toggle(config.LakeBedClearing, "  Keep trees, rocks and bushes off lake beds");
            if (clearing != config.LakeBedClearing) { config.LakeBedClearing = clearing; LakeRuntime.MarkDirty(); }
            if (config.LakeBedClearing)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Clearing reaches {config.LakeBedShore:0.0} m past the water", GUILayout.Width(250f));
                float sh = config.LakeBedShore;
                if (UserSlider(ref sh, 0f, 10f, 0.05f)) { config.LakeBedShore = sh; LakeRuntime.MarkDirty(); }
                GUILayout.EndHorizontal();
                GUILayout.Label("Only zones generated after the lake exists are affected. 'bw_water clearbeds all' (console) removes what already stands; design-mode regeneration places it again with the clearing in force.", subTextStyle);
            }
            GUI.enabled = true;
            GUILayout.Space(4f);

            GUI.enabled = canEdit && inWorld;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("+ Lake at crosshair", GUILayout.Height(26f))) AddLakeAtCrosshair();
            if (GUILayout.Button("+ Lake at player", GUILayout.Height(26f))) AddLakeAtPlayer();
            GUILayout.EndHorizontal();
            GUI.enabled = true;

            if (config.Lakes.Count > 0 && _selectedLakeIndex >= 0 && _selectedLakeIndex < config.Lakes.Count)
            {
                var lake = config.Lakes[_selectedLakeIndex];
                bool deleteRequested = false;

                GUILayout.Space(6f);
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Lake [{_selectedLakeIndex + 1}/{config.Lakes.Count}]:", GUILayout.Width(110f));
                GUI.enabled = canEdit;
                string newName = GUILayout.TextField(lake.Name, GUILayout.Width(160f));
                if (newName != lake.Name) { lake.Name = newName; LakeRuntime.MarkDirty(); }
                GUI.enabled = true;
                if (GUILayout.Button("<", GUILayout.Width(28f)) && _selectedLakeIndex > 0) _selectedLakeIndex--;
                if (GUILayout.Button(">", GUILayout.Width(28f)) && _selectedLakeIndex < config.Lakes.Count - 1) _selectedLakeIndex++;
                GUI.enabled = canEdit;
                deleteRequested = GUILayout.Button("Delete", GUILayout.Width(70f));
                GUI.enabled = true;
                GUILayout.EndHorizontal();

                GUILayout.Label("<color=#94a3b8>" + BasinLine(lake) + "</color>", subTextStyle);

                GUI.enabled = canEdit;
                DrawLakeSliders(lake);
                GUI.enabled = true;

                GUI.enabled = canEdit && inWorld;
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Fit level to the lowest shore point", GUILayout.Height(26f))) FitLevel(lake);
                if (GUILayout.Button("Fit to the natural basin", GUILayout.Height(26f))) FitNatural(lake);
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUI.enabled = canEdit && inWorld && !LakeExcavator.IsBusy;
                if (GUILayout.Button(LakeExcavator.IsBusy ? "Digging: " + LakeExcavator.Progress : "Excavate bowl & rim", GUILayout.Height(26f))) Excavate(lake);
                GUI.enabled = canEdit && inWorld;
                if (GUILayout.Button("Bake stream from this lake", GUILayout.Height(26f))) SetStatus(WaterCommands.Bake(lake.Id));
                GUILayout.EndHorizontal();
                GUI.enabled = true;
                GUILayout.Label(lake.Excavated
                    ? "<i>This lake's bowl has been dug. Pressing Excavate again re-applies the same shape (it never compounds). The water fills exactly the dug bowl.</i>"
                    : "<i>The water shows only the natural basin: if the ground at the lake's centre is above its level there is NO water yet. Press 'Fit to the natural basin' (the level goes just under the hollow's spill point), or 'Excavate' to dig a bowl. Only terrain that is currently loaded is dug; for a large lake, press it again from the other side.</i>", subTextStyle);

                if (deleteRequested && StudioAuthority.RequireEdit("Delete lake"))
                {
                    LakeRuntime.RemoveBody(lake);
                    WaterRuntime.RemoveLake(lake.Id);
                    config.Lakes.RemoveAt(_selectedLakeIndex);
                    _selectedLakeIndex = Mathf.Clamp(_selectedLakeIndex, 0, Mathf.Max(0, config.Lakes.Count - 1));
                    LakeRuntime.MarkDirty();
                    GUILayout.EndVertical();
                    return;
                }
            }

            GUILayout.Space(10f);

            // ---------------------------------------------------------------- 2. streams
            GUILayout.Label("2. Streams from lakes", headerStyle);
            GUILayout.Label("A stream is real water you can wade and swim in, stepping down the slope from a lake's outlet with waterfalls where it is steep, mist at the foot and a plunge pool. Streams are authored in rivers.json (the Rivers tab, the Studio, 'bw_water bake'). " +
                            "The switch below turns the streams and falls of the lakes off or on; the automatic preview (a stream for every lake with an outlet, found by steepest descent) is a separate switch because two machines can differ by a tie.", subTextStyle);
            GUI.enabled = canEdit;
            bool streams = GUILayout.Toggle(config.RiversAndWaterfallsEnabled, "  Draw streams and waterfalls for lakes with an outlet");
            if (streams != config.RiversAndWaterfallsEnabled) { config.RiversAndWaterfallsEnabled = streams; LakeRuntime.MarkDirty(); }
            bool auto = GUILayout.Toggle(config.AutoStreams, "  Automatic preview streams (steepest descent from each lake's lowest rim cell)");
            if (auto != config.AutoStreams) { config.AutoStreams = auto; LakeRuntime.MarkDirty(); }
            GUI.enabled = true;

            if (config.Lakes.Count > 0 && _selectedLakeIndex < config.Lakes.Count)
            {
                var lake = config.Lakes[_selectedLakeIndex];
                GUI.enabled = canEdit && inWorld;
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Set outlet at crosshair", GUILayout.Height(26f))) SetOutletAtCrosshair(lake);
                if (GUILayout.Button(lake.HasWaterfall ? "Waterfalls: ON" : "Waterfalls: OFF", GUILayout.Height(26f)))
                {
                    lake.HasWaterfall = !lake.HasWaterfall;
                    LakeRuntime.MarkDirty();
                }
                GUILayout.EndHorizontal();
                GUI.enabled = true;
                GUILayout.Label(lake.HasOutletPos
                    ? $"Outlet at X {lake.OutletPos.x:F0}, Z {lake.OutletPos.z:F0}. A trench dug anywhere on the rim with the hoe drains the lake."
                    : "No outlet set. A trench dug anywhere on the rim drains the lake; a stream from the lowest rim cell needs the automatic preview or a baked stream.", subTextStyle);
            }

            GUILayout.Space(10f);

            // ---------------------------------------------------------------- 3. drainage
            GUILayout.Label("3. Trench drainage", headerStyle);
            GUILayout.Label("A trench somebody digs below the water level anywhere on the rim, leading somewhere lower, drains the lake through a weir (Q = 1.7 x width x head^1.5). A naturally low shore does not drain, by construction. " +
                            "The cut is measured on the game of a player standing near the lake; the server decides the level and tells everyone (it works on a dedicated server), and the lake fills back at the refill rate when the cut is closed. " +
                            "lakes.json keeps the level and the cut (CurrentLevel, Cut).", subTextStyle);
            GUI.enabled = canEdit;
            bool drain = GUILayout.Toggle(config.LakeDrainageEnabled, "  Enable trench draining & refill");
            if (drain != config.LakeDrainageEnabled) { config.LakeDrainageEnabled = drain; LakeRuntime.MarkDirty(); }
            if (config.LakeDrainageEnabled)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Drain speed: {config.DrainageTimeScale:F1}x", GUILayout.Width(200f));
                float ts = config.DrainageTimeScale;
                bool tsMoved = UserSlider(ref ts, 0.2f, 5.0f, 0.01f);
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Refill: {config.RefillPerHour:F2} m/h", GUILayout.Width(200f));
                float rf = config.RefillPerHour;
                bool rfMoved = UserSlider(ref rf, 0.05f, 2.0f, 0.005f);
                GUILayout.EndHorizontal();
                if (tsMoved || rfMoved)
                {
                    if (tsMoved) config.DrainageTimeScale = ts;
                    if (rfMoved) config.RefillPerHour = rf;
                    LakeRuntime.MarkDirty();
                }
            }
            GUI.enabled = true;

            if (!string.IsNullOrEmpty(_status) && Time.unscaledTime - _statusTime < 20f)
                GUILayout.Label("<color=#ffe08a>" + _status + "</color>", subTextStyle);

            GUILayout.EndVertical();
        }

        /// <summary>The line under a lake's name: what its basin is.</summary>
        private static string BasinLine(LakeDefinition lake)
        {
            if (WaterRuntime.Mode == WaterRuntime.BodyMode.Disc) return "round disc body (no basin)";
            if (WaterRuntime.Mode == WaterRuntime.BodyMode.Off) return "no water body is built (lakes are off" + (WaterRuntime.TarnPresent ? ", or Tarn is installed" : "") + ")";
            WaterLakeRt? rt = WaterRuntime.Find(lake.Id);
            if (rt == null) return "(not loaded yet)";
            if (rt.IsSea) return "the level is at or under the sea (30.2 m): this is the sea's own water. Make it a basin in the heightmap instead.";
            ShapeService.TryGet(rt.L, 0f);                     // asks the worker for the shape so the line fills in
            LakeShape? s = ShapeService.Latest(rt.L.Id);
            ShapeState st = ShapeService.Status(rt.L, out string? err);
            if (st == ShapeState.Failed) return "the basin could not be worked out: " + err;
            if (s == null || !s.Done) return "working out the basin...";
            if (s.Failed != null) return "no basin here yet: the natural ground at the lake's centre is above its level. Excavate, or Fit to the natural basin.";
            return "basin: " + s.Describe() + (rt.Built ? "" : "; not built yet (come within " + WaterSettings.Range.ToString("0") + " m)");
        }

        /// <summary>
        /// A slider that reports a change only when the USER moved it. The value is handed to the control exactly as stored (never clamped
        /// to the slider's range: a lake or setting outside the range keeps its value until the thumb is touched), and nothing is reported
        /// while the controls are disabled, so merely drawing the tab can never edit or save anything.
        /// </summary>
        private static bool UserSlider(ref float value, float min, float max, float epsilon)
        {
            float shown = value;
            float v = GUILayout.HorizontalSlider(shown, min, max);
            if (!GUI.enabled || Math.Abs(v - shown) <= epsilon) return false;
            value = v;
            return true;
        }

        private void DrawLakeSliders(LakeDefinition lake)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Water level: {lake.WaterLevel:F1} m", GUILayout.Width(180f));
            float level = lake.WaterLevel;
            bool levelMoved = UserSlider(ref level, LakeDefinition.MinLevel, 500f, 0.05f);
            GUILayout.EndHorizontal();
            if (levelMoved)
            {
                lake.WaterLevel = level;
                lake.CurrentLevel = level;
                LakeRuntime.FindBody(lake.Id)?.SetLevel(level);
                LakeRuntime.MarkDirty();
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label($"Radius: {lake.Radius:F0} m", GUILayout.Width(180f));
            float radius = lake.Radius;
            bool radiusMoved = UserSlider(ref radius, SliderMinRadius, SliderMaxRadius, 0.25f);
            GUILayout.EndHorizontal();
            if (radiusMoved)
            {
                lake.Radius = radius;
                LakeRuntime.FindBody(lake.Id)?.RebuildGeometry();
                LakeRuntime.MarkDirty();
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label($"Bed depth: {lake.BedDepth:F1} m", GUILayout.Width(180f));
            float depth = lake.BedDepth;
            bool depthMoved = UserSlider(ref depth, 3f, 40f, 0.1f);
            GUILayout.EndHorizontal();
            if (depthMoved)
            {
                lake.BedDepth = depth;
                LakeRuntime.FindBody(lake.Id)?.RebuildGeometry();
                LakeRuntime.MarkDirty();
            }
            if (lake.Box != null)
                GUILayout.Label($"Box: X {lake.Box.MinX:F0}..{lake.Box.MaxX:F0}, Z {lake.Box.MinZ:F0}..{lake.Box.MaxZ:F0} (the water stops here; edit lakes.json or use Fit to the natural basin)", subTextStyle);
        }

        // ------------------------------------------------------------------ actions

        private void AddLakeAtCrosshair()
        {
            if (!StudioAuthority.RequireEdit("Add lake")) return;
            if (!StudioRaycast.TryGetCrosshairHit(out Vector3 hit, 800f))
            {
                SetStatus("Aim the crosshair at the ground to place the lake.");
                return;
            }
            AddLake(hit, $"Tarn {LakeRuntime.Config.Lakes.Count + 1}", 50f, 10f);
        }

        private void AddLakeAtPlayer()
        {
            if (!StudioAuthority.RequireEdit("Add lake")) return;
            if (Player.m_localPlayer == null) { SetStatus("No player in the world."); return; }
            AddLake(Player.m_localPlayer.transform.position, $"Alpine Lake {LakeRuntime.Config.Lakes.Count + 1}", 60f, 12f);
        }

        private void AddLake(Vector3 position, string name, float radius, float depth)
        {
            LakeConfig cfg = LakeRuntime.Config;
            if (cfg.Lakes.Count >= LakeConfig.MaxLakes) { SetStatus($"lakes.json already has {LakeConfig.MaxLakes} lakes."); return; }

            // in the basin mode a lake must start in a hollow: take the hollow's own level when the click is in one
            Spill.Result? basinResult = null;
            bool inBasin = WaterRuntime.Mode == WaterRuntime.BodyMode.Basin && TryNaturalBasin(position.x, position.z, radius, out basinResult) && basinResult != null;
            if (!inBasin && position.y <= 32f)
            {
                SetStatus("An elevated lake needs ground above the sea (over 32 m) or a hollow that holds water. Pick a hollow on a hill.");
                return;
            }

            var lake = new LakeDefinition
            {
                Id = Guid.NewGuid().ToString("N").Substring(0, 8),
                Name = name,
                Center = position,
                WaterLevel = Mathf.Round(position.y * 10f) / 10f,
                CurrentLevel = Mathf.Round(position.y * 10f) / 10f,
                Radius = radius,
                BedDepth = depth
            };
            string how;
            if (inBasin)
            {
                ApplyBasin(lake, basinResult!);
                how = $"Lake '{name}' fills the hollow there at {lake.WaterLevel:F1} m (it spills at {basinResult!.SpillHeight:F1} m).";
            }
            else how = $"Lake '{name}' placed at {lake.WaterLevel:F0} m, but the ground there is not a hollow: no water shows until you press 'Fit to the natural basin' or 'Excavate' to give it a bed.";
            lake.Normalize();
            cfg.Lakes.Add(lake);
            _selectedLakeIndex = cfg.Lakes.Count - 1;
            if (WaterRuntime.Mode == WaterRuntime.BodyMode.Disc) LakeRuntime.SpawnBody(lake); else WaterRuntime.AddOrReplaceLake(lake);
            LakeRuntime.MarkDirty();
            SetStatus(how);
        }

        private static bool TryNaturalBasin(float x, float z, float radius, out Spill.Result? result)
        {
            result = null;
            WorldGenerator? wg = WorldGenerator.instance;
            if (wg == null) return false;
            float sea = ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : 30f;
            float reach = Mathf.Clamp(radius * 1.5f, 60f, 600f);
            Spill.Result? r;
            using (RiverCarve.Suppress()) r = Spill.Compute((px, pz) => wg.GetHeight(px, pz), x, z, reach, reach > 200f ? 4f : 2f, 0.3f);
            if (r == null || r.WetCells == 0 || r.Level <= sea + 0.2f) return false;
            result = r;
            return true;
        }

        /// <summary>Sets a lake's level and box from a spill result (the box is the hollow's extent plus 16 m, always containing the centre).</summary>
        private static void ApplyBasin(LakeDefinition lake, Spill.Result r)
        {
            lake.WaterLevel = Mathf.Round(r.Level * 100f) / 100f;
            lake.CurrentLevel = lake.WaterLevel;
            lake.BedDepth = Mathf.Clamp(r.Depth, LakeDefinition.MinBed, LakeDefinition.MaxBed);
            float pad = 16f;
            lake.Box = new LakeBox
            {
                MinX = Mathf.Min(r.MinX - pad, lake.Center.x - pad), MaxX = Mathf.Max(r.MaxX + pad, lake.Center.x + pad),
                MinZ = Mathf.Min(r.MinZ - pad, lake.Center.z - pad), MaxZ = Mathf.Max(r.MaxZ + pad, lake.Center.z + pad)
            };
            lake.Radius = Mathf.Clamp(Mathf.Max(lake.Box.MaxX - lake.Box.MinX, lake.Box.MaxZ - lake.Box.MinZ) / 2f / LakeBowl.ShelfFactor, LakeDefinition.MinRadius, LakeDefinition.MaxRadius);
        }

        private void FitNatural(LakeDefinition lake)
        {
            if (!StudioAuthority.RequireEdit("Fit lake to its basin")) return;
            if (lake.Excavated) { SetStatus("This lake's bowl was dug; its water already fills the dug bowl. Un-dig it first if you want the natural basin."); return; }
            if (!TryNaturalBasin(lake.Center.x, lake.Center.z, lake.Radius, out Spill.Result? r) || r == null)
            {
                SetStatus("The ground at the lake's centre is not in a hollow that holds water above the sea (it drains to the sea, or it is higher than its surroundings). Move the lake into a hollow, or Excavate.");
                return;
            }
            ApplyBasin(lake, r);
            lake.Normalize();
            LakeRuntime.MarkDirty();
            SetStatus($"Water level set to {lake.WaterLevel:F2} m: 0.3 m under the hollow's spill point ({r.SpillHeight:F2} m); {r.AreaM2:F0} m2 of water, deepest {r.Depth:F1} m.");
        }

        private void FitLevel(LakeDefinition lake)
        {
            if (!StudioAuthority.RequireEdit("Fit lake level")) return;
            if (LakeExcavator.TryFitLevel(lake, out float level, out string message))
            {
                lake.WaterLevel = level;
                lake.CurrentLevel = level;
                LakeRuntime.FindBody(lake.Id)?.SetLevel(level);
                LakeRuntime.MarkDirty();
            }
            SetStatus(message);
        }

        private void Excavate(LakeDefinition lake)
        {
            string lakeId = lake.Id;
            _ = LakeExcavator.Start(lake, (changed, summary) =>
            {
                if (changed)
                {
                    LakeRuntime.FindBody(lakeId)?.RebuildGeometry();
                    LakeRuntime.MarkDirty();
                }
                SetStatus(summary);
            }, out string message);
            SetStatus(message);
        }

        private void SetOutletAtCrosshair(LakeDefinition lake)
        {
            if (!StudioAuthority.RequireEdit("Set lake outlet")) return;
            if (!StudioRaycast.TryGetCrosshairHit(out Vector3 hit, 800f))
            {
                SetStatus("Aim the crosshair at the shore where the lake should spill.");
                return;
            }
            lake.OutletPos = new Vector3(hit.x, hit.y, hit.z);
            lake.OutletPoints = new List<Vector3> { lake.OutletPos };
            lake.HasRiverOutlet = true;
            LakeRuntime.RemoveWaterfall(lake.Id);     // rebuilt from the new outlet (disc lakes)
            LakeRuntime.MarkDirty();
            SetStatus("Outlet set. Dig a trench here with the hoe to drain the lake.");
        }

        // ------------------------------------------------------------------ gizmos

        public void DrawSceneGizmos()
        {
            var config = LakeRuntime.Config;
            if (config.Lakes.Count == 0) return;

            Color perimeterColor = new Color(0.15f, 0.7f, 1.0f, 0.8f);
            for (int i = 0; i < config.Lakes.Count; i++)
            {
                var lake = config.Lakes[i];
                Vector3 center = new Vector3(lake.Center.x, lake.CurrentLevel, lake.Center.z);
                SceneOverlayGui.DrawWireCircleXZ(center, lake.Radius, perimeterColor, 36, 2f);

                if (lake.Box != null && i == _selectedLakeIndex)
                {
                    Color bc = new Color(1f, 0.85f, 0.3f, 0.7f);
                    Vector3 a = new Vector3(lake.Box.MinX, lake.CurrentLevel, lake.Box.MinZ), b = new Vector3(lake.Box.MaxX, lake.CurrentLevel, lake.Box.MinZ);
                    Vector3 c = new Vector3(lake.Box.MaxX, lake.CurrentLevel, lake.Box.MaxZ), d = new Vector3(lake.Box.MinX, lake.CurrentLevel, lake.Box.MaxZ);
                    SceneOverlayGui.DrawLine3D(a, b, bc, 1.5f); SceneOverlayGui.DrawLine3D(b, c, bc, 1.5f); SceneOverlayGui.DrawLine3D(c, d, bc, 1.5f); SceneOverlayGui.DrawLine3D(d, a, bc, 1.5f);
                }

                if (lake.HasOutletPos)
                    SceneOverlayGui.DrawWireSphere(new Vector3(lake.OutletPos.x, lake.CurrentLevel, lake.OutletPos.z), 2f, new Color(1f, 0.8f, 0.2f, 0.9f), 10, 2f);

                if (i == _selectedLakeIndex)
                {
                    SceneOverlayGui.DrawWireSphere(center, 3f, Color.yellow, 12, 2f);
                    SceneOverlayGui.DrawLabel3D(center + Vector3.up * 3.5f, $"{lake.Name} ({lake.CurrentLevel:F1}m)", Color.yellow);
                }
            }
        }

        private static void InitStyles()
        {
            headerStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                richText = true,
                normal = { textColor = new Color(0.3f, 0.85f, 1.0f) }
            };

            subTextStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Italic,
                wordWrap = true,
                richText = true,
                normal = { textColor = new Color(0.75f, 0.75f, 0.75f) }
            };

            boldStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                normal = { textColor = Color.white }
            };
        }
    }
}
