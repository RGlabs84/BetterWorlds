using System;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Maps;
using BetterWorlds.Director.UI;
using BetterWorlds.Oceans.Core;
using BetterWorlds.Oceans.Patches;
using UnityEngine;

namespace BetterWorlds.Oceans.UI
{
    public class OceansStudioTab : IStudioTab
    {
        public string TabTitle => "Oceans";
        public int TabOrder => 30;

        private static GUIStyle? headerStyle;
        private static GUIStyle? subTextStyle;
        private static GUIStyle? boldStyle;

        public static OceanConfig Config = new OceanConfig();
        private static string _polarMessage = "";
        private static string _calmMessage = "";

        // cached arrows for the scene overlay (refreshed twice a second, not every frame)
        private const int GizmoGrid = 2;
        private static readonly FieldSample[] GizmoSamples = new FieldSample[(2 * GizmoGrid + 1) * (2 * GizmoGrid + 1)];
        private static Vector3 gizmoOrigin = new Vector3(float.MaxValue, 0f, 0f);
        private static float gizmoNext;

        public void DrawTab(Rect clientArea)
        {
            InitStyles();

            // A remote client only sees the server's copy: never editable, never pushed back into the live statics.
            bool canEdit = StudioAuthority.CanEditConfig;
            bool inWorld = WorldConfigStore.InWorld;
            bool wasEnabled = GUI.enabled;
            GUI.enabled = wasEnabled && canEdit;
            GUI.changed = false;

            GUILayout.BeginVertical();

            if (!canEdit)
                GUILayout.Label(WorldConfigStore.IsRemoteClient ? "Read-only: these settings come from the server." : "Read-only: only the host or an admin can change ocean settings.", subTextStyle);

            // 1. Undertow Ocean Currents
            GUILayout.Label("1. Undertow Ocean Currents & Tides", headerStyle);
            GUILayout.Label("Ocean circulation, coastal lee shores, tidal flood/ebb and authored current streams. Only ships with a crew aboard and swimming players drift.", subTextStyle);

            Config.CurrentsEnabled = GUILayout.Toggle(Config.CurrentsEnabled, "  Enable Ocean Currents & Drift");

            if (Config.CurrentsEnabled)
            {
                Slider("Max Water Speed", ref Config.MaxCurrentSpeed, 0.2f, 3.0f, v => $"{v:F2} m/s");
                Slider("Tide Period", ref Config.TidePeriodSeconds, 300f, 3600f, v => $"{v / 60f:F1} min");
                Slider("Coastal Steering", ref Config.CoastalStrength, 0.0f, 1.5f, v => $"{v:F2}x");
                Slider("Ship Coupling", ref Config.ShipDriftFactor, 0.1f, 1.5f, v => $"{v:F2}x");
                Slider("Swimmer Drift", ref Config.SwimmerDriftFactor, 0.0f, 1.0f, v => $"{v:F2}x");
                Config.WeatherCurrentsEnabled = GUILayout.Toggle(Config.WeatherCurrentsEnabled, "  Season and storms change the currents (needs BetterWeather)");
                if (Config.WeatherCurrentsEnabled)
                {
                    Slider("Storm Surge", ref Config.StormSurgeMultiplier, 1.0f, 4.0f, v => v <= 1.001f ? "off" : $"up to {v:F2}x");
                    GUILayout.Label(WeatherLink.StatusLine(), subTextStyle);
                }
                Config.VisualDriftLines = GUILayout.Toggle(Config.VisualDriftLines, "  Show current arrows in the world while this window is open");
            }

            int streamCount = Config.CurrentStreams?.Count ?? 0;
            GUILayout.Label(streamCount == 0
                ? "Authored streams: none (draw them in the Oceans web studio and export oceans.json)."
                : $"Authored streams: {streamCount} (edit them in the Oceans web studio and export oceans.json).", subTextStyle);
            if (Config.CurrentStreams != null)
            {
                foreach (var st in Config.CurrentStreams)
                {
                    if (st == null) continue;
                    GUILayout.Label($"    {st.name}: {st.speed:F1} kt, {st.width:F0} m wide, {st.points?.Count ?? 0} points", subTextStyle);
                }
            }

            GUILayout.Space(10f);

            // 2. Polar Biome Exclusions (world-creation settings)
            GUILayout.Label("2. Polar Biome Exclusions (world-creation setting)", headerStyle);
            if (BetterOceansModule.IsLegacyWorld)
            {
                GUILayout.Label("This world is a Better Continents world and runs on the Better Continents plugin, which shapes its terrain: the poles cannot be changed here. (Upgrade it to a BetterWorlds v13 profile first: Utilities tab.)", subTextStyle);
            }
            else if (inWorld)
            {
                var snap = PolarWorldgen.Current;
                bool design = DesignModeBridge.Active && DesignModeBridge.CanEdit && canEdit;
                if (design)
                {
                    GUILayout.Label("Design mode: changing this rebuilds the terrain, biomes and the affected zones for everybody connected. Locations and buildings already placed in a zone you flip are reset or protected by the zone regeneration.", subTextStyle);
                    bool ash = GUILayout.Toggle(snap.RemoveAshlands, "  Remove Ashlands (south pole becomes open ocean)");
                    bool dn = GUILayout.Toggle(snap.RemoveDeepNorth, "  Remove Deep North (north pole becomes open ocean)");
                    if (ash != snap.RemoveAshlands || dn != snap.RemoveDeepNorth) _polarMessage = BetterOceansModule.ApplyLivePolar(ash, dn);
                    if (_polarMessage.Length > 0) GUILayout.Label(_polarMessage, subTextStyle);
                    bool calm = GUILayout.Toggle(snap.CalmSeaFollowsMaps, "  Deep North calm sea follows the cold map (Better Continents' Deep North Water; see the caveat below)");
                    if (calm != snap.CalmSeaFollowsMaps) _calmMessage = BetterOceansModule.ApplyLiveCalmSea(calm);
                    if (_calmMessage.Length > 0) GUILayout.Label(_calmMessage, subTextStyle);
                }
                else
                {
                    GUILayout.Label("This is decided when a world is created and cannot change afterwards (the terrain and locations already exist). Turn on design mode to change it live.", subTextStyle);
                    GUILayout.Label($"  Ashlands: {(snap.RemoveAshlands ? "REMOVED (open ocean)" : "present")}     Deep North: {(snap.RemoveDeepNorth ? "REMOVED (open ocean)" : "present")}", boldStyle);
                }
            }
            else
            {
                GUILayout.Label("Applies to worlds created after you change it. Removing a pole also removes its boss altars and locations from that world.", subTextStyle);
                Config.RemoveAshlands = GUILayout.Toggle(Config.RemoveAshlands, "  Remove Ashlands (south pole becomes open ocean, no boiling sea, no ash weather)");
                Config.RemoveDeepNorth = GUILayout.Toggle(Config.RemoveDeepNorth, "  Remove Deep North (north pole becomes open ocean)");
                Config.DeepNorthCalmSeaFollowsMaps = GUILayout.Toggle(Config.DeepNorthCalmSeaFollowsMaps,
                    "  Deep North calm sea follows the cold map (off by default). Caveat: the waves are still drawn by the game's own circle, so boats can float calm under big drawn waves");
            }

            // Where the Ashlands and the Deep North are: the world's heat and cold maps (status only; they are made in the Studio and frozen with the world).
            GUILayout.Space(4f);
            GUILayout.Label("Heat, cold and lava maps (where the Ashlands, the Deep North and the lava are)", boldStyle);
            foreach (string line in HazardMapLines(inWorld)) GUILayout.Label("  " + line, subTextStyle);

            GUILayout.Space(10f);

            // 3. Ashlands boiling seas
            GUILayout.Label("3. Ashlands Boiling Seas", headerStyle);
            GUILayout.Label("Vanilla's heat hazard in Ashlands water. These switches turn parts of it off.", subTextStyle);
            Config.AshlandsWaterEnabled = GUILayout.Toggle(Config.AshlandsWaterEnabled, "  Red boiling-sea tint on the water");
            GUILayout.BeginHorizontal();
            Config.BoilingDamageSwimmers = GUILayout.Toggle(Config.BoilingDamageSwimmers, "Swimmer heat burn  ");
            Config.BoilingDamageShips = GUILayout.Toggle(Config.BoilingDamageShips, "Ship boiling hull damage");
            GUILayout.EndHorizontal();

            GUILayout.Space(10f);

            // 4. Deep North
            GUILayout.Label("4. Deep North Polar Ocean & Pack Ice", headerStyle);
            GUILayout.Label("Drifting pack ice (visible to everyone, hull damage only for the ship's owner) and swimmer hypothermia.", subTextStyle);
            Config.DeepNorthPolarEnabled = GUILayout.Toggle(Config.DeepNorthPolarEnabled, "  Enable Deep North extras");

            if (Config.DeepNorthPolarEnabled)
            {
                Config.DeepNorthHypothermiaEnabled = GUILayout.Toggle(Config.DeepNorthHypothermiaEnabled, "  Swimming in Deep North water is freezing (vanilla Freezing effect; frost resistance, fires and shelter apply)");
                Config.DeepNorthPackIceEnabled = GUILayout.Toggle(Config.DeepNorthPackIceEnabled, "  Drifting pack ice floes");

                if (Config.DeepNorthPackIceEnabled)
                {
                    Slider("Ice Floe Density", ref Config.DeepNorthIceDensity, 0.1f, 1.0f, v => $"{v:F2}");
                    Slider("Ice Drift Speed", ref Config.DeepNorthIceDriftSpeed, 0.05f, 0.8f, v => $"{v:F2}x");
                    Config.DeepNorthIceHullDamage = GUILayout.Toggle(Config.DeepNorthIceHullDamage, "  Ice collision damage to the ship you sail");
                    if (Config.DeepNorthIceHullDamage)
                        Slider("Ice Damage", ref Config.DeepNorthIceDamageMultiplier, 0.1f, 4.0f, v => $"{v:F1}x");
                }
            }

            GUILayout.EndVertical();

            if (GUI.changed && canEdit)
            {
                BetterOceansModule.PushRuntime(rebuildStreams: false);
                BetterOceansModule.MarkDirty();
            }
            GUI.enabled = wasEnabled;
        }

        /// <summary>The status of the loaded world's heat and cold maps, one line each, and whether the painted biome map stands in for a missing one.</summary>
        internal static string[] HazardMapLines(bool inWorld)
        {
            if (BetterOceansModule.IsLegacyWorld) return new[] { "This is a Better Continents world: Better Continents decides its Ashlands and Deep North." };
            if (!inWorld) return new[] { "heatmap.png and coldmap.png (with Heatmap Scale / Coldmap Scale in heightmap.cfg) are read when a world loads; a world keeps the maps it was created with." };
            bool fallback = PaintedHazards.Active;
            string heat = HeatMap.Summary;
            string cold = ColdMap.Summary;
            string lava = LavaMap.Summary;
            return new[]
            {
                heat.Length > 0 ? heat : "heatmap.png: none, so " + (fallback ? "the painted biome map decides the Ashlands where it has an opinion, the game's own ring elsewhere" : "the game's own Ashlands apply"),
                cold.Length > 0 ? cold : "coldmap.png: none, so " + (fallback ? "the painted biome map decides the Deep North where it has an opinion, the game's own ring elsewhere" : "the game's own Deep North applies"),
                lava.Length > 0 ? lava : "lavamap.png: none, so the game's own lava pattern applies in the Ashlands",
                MapsWorldFlags.Current.HazardsFollowBiomeMap
                    ? "Painted AshLands (and Expand World Data lava biomes) and DeepNorth on the biome map count as hazards where this world has no heat / cold map."
                    : "This world was made before BetterWorlds 0.11.2: without a heat / cold map its hazards stay on the game's own rings, whatever the biome map paints.",
                CalmSea.StatusLine(),
            };
        }

        private static void Slider(string label, ref float value, float min, float max, Func<float, string> format)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{label}: {format(value)}", GUILayout.Width(240f));
            value = GUILayout.HorizontalSlider(value, min, max);
            GUILayout.EndHorizontal();
        }

        public void DrawSceneGizmos()
        {
            if (Player.m_localPlayer == null || !Config.CurrentsEnabled || !Config.VisualDriftLines) return;

            var pos = Player.m_localPlayer.transform.position;
            if (pos.y > 35f) return;

            if (Time.unscaledTime >= gizmoNext || (pos - gizmoOrigin).sqrMagnitude > 15f * 15f)
            {
                gizmoNext = Time.unscaledTime + 0.5f;
                gizmoOrigin = pos;
                int seed = DriftSampling.Seed();
                double worldTime = DriftSampling.WorldTime();
                int i = 0;
                for (int dx = -GizmoGrid; dx <= GizmoGrid; dx++)
                {
                    for (int dz = -GizmoGrid; dz <= GizmoGrid; dz++)
                    {
                        GizmoSamples[i++] = DriftSampling.Evaluate(pos.x + dx * 20f, pos.z + dz * 20f, seed, worldTime);
                    }
                }
            }

            Color arrowColor = new Color(0.2f, 0.7f, 1.0f, 0.75f);
            int k = 0;
            for (int dx = -GizmoGrid; dx <= GizmoGrid; dx++)
            {
                for (int dz = -GizmoGrid; dz <= GizmoGrid; dz++)
                {
                    var sample = GizmoSamples[k++];
                    if (sample.Speed > 0.05f)
                    {
                        Vector3 start = new Vector3(gizmoOrigin.x + dx * 20f, 30.2f, gizmoOrigin.z + dz * 20f);
                        Vector3 end = start + new Vector3(sample.X, 0f, sample.Z) * 8f;
                        SceneOverlayGui.DrawLine3D(start, end, arrowColor, 2f);
                    }
                }
            }

            // authored streams
            if (Config.CurrentStreams != null)
            {
                Color streamColor = new Color(0.3f, 1.0f, 0.8f, 0.8f);
                foreach (var st in Config.CurrentStreams)
                {
                    if (st?.points == null) continue;
                    for (int p = 0; p + 1 < st.points.Count; p++)
                    {
                        Vector2 a = new Vector2(st.points[p].x, st.points[p].z);
                        Vector2 b = new Vector2(st.points[p + 1].x, st.points[p + 1].z);
                        if ((a - new Vector2(pos.x, pos.z)).sqrMagnitude > 3000f * 3000f && (b - new Vector2(pos.x, pos.z)).sqrMagnitude > 3000f * 3000f) continue;
                        SceneOverlayGui.DrawLine3D(new Vector3(a.x, 31f, a.y), new Vector3(b.x, 31f, b.y), streamColor, 3f);
                    }
                }
            }
        }

        private static void InitStyles()
        {
            headerStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.4f, 0.85f, 1.0f) }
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
        }
    }
}
