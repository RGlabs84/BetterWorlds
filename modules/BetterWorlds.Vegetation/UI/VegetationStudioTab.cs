using System;
using System.Collections.Generic;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Ewd;
using BetterWorlds.Director.UI;
using BetterWorlds.Vegetation.Core;
using UnityEngine;

namespace BetterWorlds.Vegetation.UI
{
    public class VegetationStudioTab : IStudioTab
    {
        public string TabTitle => "Vegetation";
        public int TabOrder => 90;

        private static GUIStyle? headerStyle;
        private static GUIStyle? subTextStyle;
        private static GUIStyle? boldStyle;
        private static GUIStyle? warnStyle;
        private static GUIStyle? statStyle;

        private float _brushRadius = 25.0f;
        private int _selectedZone = -1;
        private readonly DebouncedSave _saver = new();
        private readonly ClearStatus _clear = new();
        private int _removeZone = -1;

        private static readonly string[] Categories = { "oak", "birch", "pine", "ancient_pine", "mist" };

        public void Poll()
        {
            if (VegetationState.ConfigDirty)
            {
                VegetationState.ConfigDirty = false;       // the clear brush remembered an area
                _saver.Touch();
            }
            _saver.Poll(VegetationState.Save);
        }

        public void ResetState()
        {
            _saver.Cancel();
            _selectedZone = -1;
            _removeZone = -1;
            _clear.Running = false;
            _clear.Message = "";
        }

        public void DrawTab(Rect clientArea)
        {
            InitStyles();
            VegetationConfig cfg = VegetationState.Config;
            bool canEdit = StudioAuthority.CanEditConfig;

            if (Event.current.type == EventType.Layout && _removeZone >= 0)
            {
                if (_removeZone < cfg.CustomZones.Count) cfg.CustomZones.RemoveAt(_removeZone);
                _selectedZone = Mathf.Min(_selectedZone, cfg.CustomZones.Count - 1);
                _removeZone = -1;
                _saver.Touch();
            }

            GUILayout.BeginVertical();

            GUILayout.Label("1. Forest Density, Scale and Treeline", headerStyle);
            GUILayout.Label("These settings shape land the game generates AFTER the change (newly explored chunks, new worlds). Land that already exists keeps its trees - use the clear brush below to remove them. Generation runs on the host / server.", subTextStyle);
            if (!canEdit)
                GUILayout.Label((WorldConfigStore.IsRemoteClient ? "Read-only: these settings come from the host's world." : "Read-only: only the host / an admin can change these."), warnStyle);

            bool wasEnabled = GUI.enabled;
            bool prevChanged = GUI.changed;
            GUI.changed = false;
            GUI.enabled = canEdit;

            DrawSlider("Global density", ref cfg.GlobalDensityMultiplier, 0.2f, 3.0f, "x");
            DrawSlider("Tree scale variance", ref cfg.TreeScaleVariance, 0.5f, 2.5f, "x");

            cfg.EnableTreelineFade = GUILayout.Toggle(cfg.EnableTreelineFade, "  Alpine treeline: no trees above an altitude (off = vanilla limits)");
            if (cfg.EnableTreelineFade)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Treeline: {cfg.TreelineAltitude:F0} m above sea level", GUILayout.Width(220f));
                cfg.TreelineAltitude = GUILayout.HorizontalSlider(cfg.TreelineAltitude, 80f, 400f);
                GUILayout.EndHorizontal();
            }
            GUILayout.Label($"Twin guard (no second copy of a plant within 1 m in its zone): {VegetationEntries.TwinGuardState}. A world rule, on for worlds created by 0.11.2 or later; bw_twins counts and removes the twins a world already has.", subTextStyle);
            string vegMap = VegetationMap.Summary;
            if (vegMap.Length > 0) GUILayout.Label("Vegetation map: " + vegMap, subTextStyle);

            GUILayout.Space(8f);
            GUILayout.Label("2. Biome Density Modifiers", headerStyle);
            GUILayout.Label("Scales how many plants of each biome the generator places. Plants that grow in several biomes use the multiplier of the biome the chunk is in.", subTextStyle);
            DrawSlider("Meadows", ref cfg.MeadowsMultiplier, 0.1f, 3.0f, "x");
            DrawSlider("Black Forest", ref cfg.BlackForestMultiplier, 0.1f, 3.0f, "x");
            DrawSlider("Swamp", ref cfg.SwampMultiplier, 0.1f, 3.0f, "x");
            DrawSlider("Mountain", ref cfg.MountainMultiplier, 0.1f, 3.0f, "x");
            DrawSlider("Plains", ref cfg.PlainsMultiplier, 0.1f, 3.0f, "x");
            DrawSlider("Mistlands", ref cfg.MistlandsMultiplier, 0.1f, 3.0f, "x");
            DrawSlider("Ashlands", ref cfg.AshlandsMultiplier, 0.1f, 3.0f, "x");
            DrawSlider("Deep North", ref cfg.DeepNorthMultiplier, 0.1f, 3.0f, "x");
            string ewdLine = EwdBiomesLine();
            if (ewdLine.Length > 0) GUILayout.Label(ewdLine, subTextStyle);

            GUILayout.Space(8f);
            GUILayout.Label("3. Flora Zones", headerStyle);
            GUILayout.Label("Circles that multiply the density of one plant family while a new chunk generates. oak / birch / pine / ancient_pine / mist pick the family; edges follow the 64 m chunk grid.", subTextStyle);
            DrawZones(cfg, canEdit);

            bool changed = GUI.changed;
            GUI.changed = prevChanged || changed;
            GUI.enabled = wasEnabled;
            if (changed && canEdit) _saver.Touch();

            GUILayout.Space(8f);
            GUILayout.Label("4. Foliage Clearing Brush (immediate)", headerStyle);
            GUILayout.Label("Removes natural trees, logs, stumps, rocks and bushes in a radius. Never touches player pieces, farmland, planted/warded land, player base areas, creatures, location contents or dungeons. " +
                            "Trees and crops that grew from a sapling you planted are protected too, because they carry their planter's mark. Caveat: trees that grew BEFORE the mark existed (planted with an earlier BetterWorlds) cannot be told from wild ones, so keep the brush away from old planted forests (or ward them).", subTextStyle);
            GUILayout.Label("Zone regeneration and cleared areas: every area you clear is remembered for this world (vegetation.json, 'ClearedAreas'). When the game regenerates a zone (Locations tab > Zone Regeneration, or design mode) " +
                            "the trees, rocks and bushes are placed again on the new ground, EXCEPT inside the areas you cleared: nothing grows back there. Areas you cleared before this was recorded are not remembered, and a remembered area follows the brush circle to within a sixth of its radius.", subTextStyle);

            GUILayout.BeginHorizontal();
            GUILayout.Label($"Clear radius: {_brushRadius:F0} m", GUILayout.Width(160f));
            _brushRadius = GUILayout.HorizontalSlider(_brushRadius, 10f, 80f);
            GUILayout.EndHorizontal();

            GUI.enabled = canEdit && !_clear.Running;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Clear foliage at crosshair", GUILayout.Height(28f)))
            {
                if (StudioAuthority.RequireEdit("Clear foliage"))
                {
                    if (StudioRaycast.TryGetCrosshairHit(out Vector3 hit)) StartClear(hit);
                    else _clear.Message = "Nothing under the crosshair.";
                }
            }
            if (GUILayout.Button("Clear foliage at player", GUILayout.Height(28f)))
            {
                if (StudioAuthority.RequireEdit("Clear foliage") && Player.m_localPlayer != null)
                    StartClear(Player.m_localPlayer.transform.position);
            }
            GUILayout.EndHorizontal();
            GUI.enabled = wasEnabled;
            if (_clear.Message.Length > 0) GUILayout.Label(_clear.Message, statStyle);

            int remembered = cfg.ClearedAreas?.Count ?? 0;
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Remembered cleared areas: {remembered}", GUILayout.Width(220f));
            GUI.enabled = canEdit && remembered > 0;
            if (GUILayout.Button("Forget them (vegetation may grow back there)", GUILayout.Height(24f)) && StudioAuthority.RequireEdit("Forget the cleared areas"))
            {
                cfg.ClearedAreas!.Clear();
                ClearBrushSource.Sync();
                _saver.Touch();
            }
            GUI.enabled = wasEnabled;
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);
            GUI.enabled = canEdit;
            if (GUILayout.Button("Save vegetation settings now", GUILayout.Height(26f)) && StudioAuthority.RequireEdit("Save vegetation settings"))
                _saver.Poll(VegetationState.Save, force: true);
            GUI.enabled = wasEnabled;
            GUILayout.Label(_saver.Pending ? "Unsaved changes (saving shortly)..." : _saver.Status, subTextStyle);

            GUILayout.EndVertical();
        }

        private void StartClear(Vector3 at)
        {
            if (VegetationState.Host == null) return;
            VegetationState.Host.StartCoroutine(FloraDensityEngine.ClearRoutine(at, _brushRadius, _clear));
        }

        private void DrawZones(VegetationConfig cfg, bool canEdit)
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("+ Zone at player", GUILayout.Height(24f)) && StudioAuthority.RequireEdit("Add a flora zone") && Player.m_localPlayer != null)
                AddZone(cfg, Player.m_localPlayer.transform.position);
            if (GUILayout.Button("+ Zone at crosshair", GUILayout.Height(24f)) && StudioAuthority.RequireEdit("Add a flora zone") && StudioRaycast.TryGetCrosshairHit(out Vector3 hit))
                AddZone(cfg, hit);
            GUILayout.EndHorizontal();

            for (int i = 0; i < cfg.CustomZones.Count && i < 16; i++)
            {
                FloraZone z = cfg.CustomZones[i];
                GUILayout.BeginHorizontal();
                bool sel = GUILayout.Toggle(_selectedZone == i, $"  {z.name}  [{z.category}]  ({z.x:F0}, {z.z:F0})  r={z.radius:F0} m  x{z.density:F2}");
                if (sel && _selectedZone != i) _selectedZone = i;
                if (!sel && _selectedZone == i) _selectedZone = -1;
                if (GUILayout.Button("Remove", GUILayout.Width(70f)) && StudioAuthority.RequireEdit("Remove a flora zone")) _removeZone = i;
                GUILayout.EndHorizontal();
            }
            if (cfg.CustomZones.Count > 16) GUILayout.Label($"... and {cfg.CustomZones.Count - 16} more (edit the config file).", subTextStyle);

            if (_selectedZone >= 0 && _selectedZone < cfg.CustomZones.Count)
            {
                FloraZone z = cfg.CustomZones[_selectedZone];
                GUILayout.BeginHorizontal();
                GUILayout.Label("Name", GUILayout.Width(60f));
                z.name = GUILayout.TextField(z.name ?? "", GUILayout.Width(220f));
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUILayout.Label("Family", GUILayout.Width(60f));
                foreach (string c in Categories)
                    if (GUILayout.Toggle(z.category == c, c, "Button", GUILayout.Width(90f))) z.category = c;
                GUILayout.EndHorizontal();
                DrawSlider("Radius (m)", ref z.radius, Mathf.Min(100f, z.radius), Mathf.Max(3500f * VegetationConfig.ExtentRatio(WorldSize.Current.TotalRadius), z.radius), " m");
                DrawSlider("Density", ref z.density, 0.2f, 3.0f, "x");
            }
        }

        private void AddZone(VegetationConfig cfg, Vector3 at)
        {
            cfg.CustomZones.Add(new FloraZone { name = $"Flora Zone {cfg.CustomZones.Count + 1}", x = at.x, z = at.z, radius = 600f, category = "oak", density = 1.5f });
            _selectedZone = cfg.CustomZones.Count - 1;
            _saver.Touch();
        }

        private static string _ewdLine = "";
        private static float _ewdLineAt;

        /// <summary>The biomes Expand World Data adds (asked every few seconds): they have no slider here, their plants follow its own yaml at x1.</summary>
        private static string EwdBiomesLine()
        {
            if (Time.unscaledTime < _ewdLineAt) return _ewdLine;
            _ewdLineAt = Time.unscaledTime + 3f;
            var names = new List<string>();
            if (EwdBiomes.Installed) foreach (var kv in EwdBiomes.AddedBiomes()) names.Add(kv.Value);
            _ewdLine = names.Count == 0 ? "" : $"Expand World Data biomes ({string.Join(", ", names)}): x1 here; what grows in them is Expand World Data's own expand_vegetation*.yaml.";
            return _ewdLine;
        }

        private static void DrawSlider(string label, ref float value, float min, float max, string unit)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(unit == "x" ? $"{label}: {value:F2}x" : $"{label}: {value:F0}{unit}", GUILayout.Width(220f));
            value = GUILayout.HorizontalSlider(value, min, max);
            GUILayout.EndHorizontal();
        }

        public void DrawSceneGizmos()
        {
            if (Player.m_localPlayer == null) return;

            // Clear-brush radius at the player
            SceneOverlayGui.DrawHorizontalCircle(
                Player.m_localPlayer.transform.position + Vector3.up * 0.4f,
                _brushRadius,
                new Color(0.2f, 0.9f, 0.4f, 0.7f),
                32,
                2f);

            // The remembered cleared areas near the player (they stay empty when a zone is regenerated)
            List<ClearedArea>? cleared = VegetationState.Config.ClearedAreas;
            if (cleared != null && cleared.Count > 0)
            {
                Vector3 here = Player.m_localPlayer.transform.position;
                int drawn = 0;
                foreach (ClearedArea a in cleared)
                {
                    float dx = a.x - here.x, dz = a.z - here.z;
                    if (dx * dx + dz * dz > 400f * 400f) continue;
                    float ay = WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(a.x, a.z) + 0.6f : 30.6f;
                    SceneOverlayGui.DrawWireCircleXZ(new Vector3(a.x, ay, a.z), a.radius, new Color(0.55f, 0.55f, 0.6f, 0.6f), 24, 1f);
                    if (++drawn >= 40) break;
                }
            }

            foreach (FloraZone z in VegetationState.Config.CustomZones)
            {
                if (!ColorUtility.TryParseHtmlString(z.color, out Color col)) col = new Color(0.18f, 0.8f, 0.44f);
                col.a = 0.7f;
                float y = WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(z.x, z.z) + 1f : 31f;
                SceneOverlayGui.DrawWireCircleXZ(new Vector3(z.x, y, z.z), z.radius, col, 48, 2f);
                SceneOverlayGui.DrawLabel(new Vector3(z.x, y + 2f, z.z), $"{z.name} x{z.density:F1}", col);
            }
        }

        private static void InitStyles()
        {
            headerStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.3f, 0.95f, 0.45f) }
            };

            subTextStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                fontStyle = FontStyle.Italic,
                wordWrap = true,
                normal = { textColor = new Color(0.7f, 0.7f, 0.7f) }
            };

            boldStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                normal = { textColor = Color.white }
            };

            warnStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                wordWrap = true,
                normal = { textColor = new Color(1f, 0.6f, 0.35f) }
            };

            statStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                wordWrap = true,
                normal = { textColor = new Color(0.4f, 0.95f, 0.7f) }
            };
        }
    }
}
