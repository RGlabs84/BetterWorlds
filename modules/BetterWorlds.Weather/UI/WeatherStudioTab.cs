using System;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.UI;
using BetterWorlds.Weather.Bridges;
using BetterWorlds.Weather.Core;
using BetterWorlds.Weather.Patches;
using BetterWorlds.Weather.Systems;
using UnityEngine;

namespace BetterWorlds.Weather.UI
{
    public class WeatherStudioTab : IStudioTab
    {
        public string TabTitle => "Weather";
        public int TabOrder => 110;

        private static GUIStyle? headerStyle;
        private static GUIStyle? subTextStyle;
        private static GUIStyle? boldStyle;

        /// <summary>The settings in force (held in <see cref="WeatherState"/>, which needs no UI).</summary>
        public static WeatherConfig Config
        {
            get => WeatherState.Config;
            set => WeatherState.Config = value;
        }

        // The environments offered as one-click overrides (all exist in Valheim 1.0.x).
        private static readonly string[] WeatherPresets =
        {
            "Clear", "Rain", "ThunderStorm", "Misty",
            "SnowStorm", "Twilight_Clear", "Ashlands_CinderRain", "Twilight_SnowStorm"
        };

        private static float uiWindAngle = 45f;
        private static float uiWindIntensity = 0.6f;

        public void DrawTab(Rect clientArea)
        {
            InitStyles();

            // A remote client only sees the server's copy: never editable, never pushed back into the live statics.
            bool canEdit = StudioAuthority.CanEditConfig;
            bool wasEnabled = GUI.enabled;
            GUI.enabled = wasEnabled && canEdit;
            GUI.changed = false;

            GUILayout.BeginVertical();

            if (!canEdit)
                GUILayout.Label(WorldConfigStore.IsRemoteClient ? "Read-only: these settings come from the server." : "Read-only: only the host or an admin can change weather settings.", subTextStyle);

            // 1. Current Weather & Overrides
            GUILayout.Label("1. Atmospheric Climate & Environment", headerStyle);
            string currentEnv = EnvMan.instance != null ? EnvMan.instance.GetCurrentEnvironment()?.m_name ?? "Unknown" : "Not In World";
            GUILayout.Label($"Current Active Environment: {currentEnv}", boldStyle);
            string forcedText = string.IsNullOrEmpty(Config.ForcedWeatherName) ? "none (natural weather)" : Config.ForcedWeatherName;
            GUILayout.Label($"Forced weather: {forcedText}. Boss fights, arenas and caves still use their own weather.", subTextStyle);

            GUILayout.Space(4f);

            int columns = 4;
            for (int i = 0; i < WeatherPresets.Length; i += columns)
            {
                GUILayout.BeginHorizontal();
                for (int c = 0; c < columns && (i + c) < WeatherPresets.Length; c++)
                {
                    string p = WeatherPresets[i + c];
                    if (GUILayout.Button(p, GUILayout.Height(26f)) && StudioAuthority.RequireEdit("Force weather"))
                    {
                        Config.ForcedWeatherName = p;
                        Changed();
                    }
                }
                GUILayout.EndHorizontal();
            }

            if (GUILayout.Button("Reset to Natural Biome Weather", GUILayout.Height(26f)) && StudioAuthority.RequireEdit("Reset weather"))
            {
                Config.ForcedWeatherName = "";
                Changed();
            }

            GUILayout.Space(10f);

            // 2. Wind
            GUILayout.Label("2. Wind Velocity & Vectors", headerStyle);
            bool forced = Config.ForcedWindAngle >= 0f && Config.ForcedWindIntensity >= 0f;
            bool nowForced = GUILayout.Toggle(forced, "  Force wind (otherwise natural wind, plus storm cells and weather patterns)");
            if (nowForced != forced)
            {
                Config.ForcedWindAngle = nowForced ? uiWindAngle : -1f;
                Config.ForcedWindIntensity = nowForced ? uiWindIntensity : -1f;
            }
            if (nowForced)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Wind Heading: {Config.ForcedWindAngle:F0} deg", GUILayout.Width(180f));
                Config.ForcedWindAngle = uiWindAngle = GUILayout.HorizontalSlider(Config.ForcedWindAngle, 0f, 360f);
                GUILayout.EndHorizontal();

                GUILayout.BeginHorizontal();
                GUILayout.Label($"Wind Speed: {Config.ForcedWindIntensity * 100f:F0}%", GUILayout.Width(180f));
                Config.ForcedWindIntensity = uiWindIntensity = GUILayout.HorizontalSlider(Config.ForcedWindIntensity, 0.05f, 1.0f);
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Global wind multiplier: {Config.GlobalWindMultiplier:F2}x", GUILayout.Width(220f));
            Config.GlobalWindMultiplier = GUILayout.HorizontalSlider(Config.GlobalWindMultiplier, 0.1f, 3f);
            GUILayout.EndHorizontal();

            GUILayout.Space(10f);

            // 3. Storm cells
            GUILayout.Label("3. Dynamic Squalls", headerStyle);
            GUILayout.Label("Moving storm cells follow the world clock, so every player sees the same cells. Inside a cell the wind blows along its heading; storms add thunderstorm weather, blizzards snowstorms.", subTextStyle);

            Config.DynamicSquallsEnabled = GUILayout.Toggle(Config.DynamicSquallsEnabled, "  Enable Dynamic Squall Fronts");

            if (Config.DynamicSquallsEnabled)
            {
                if (Config.Squalls != null && Config.Squalls.Count > 0)
                {
                    GUILayout.Label($"Authored squalls: {Config.Squalls.Count} (edit them in the Weather radar web studio and export weather.json).", subTextStyle);
                }
                else
                {
                    double layoutRatio = WorldSize.Current.LayoutRatio;
                    GUILayout.Label(layoutRatio > 1.0
                        ? $"No authored squalls: procedural cells are generated from the world seed. This world's layout is {layoutRatio:0.##}x vanilla's, so there are proportionally more cells (the share of the world under a storm stays close to vanilla's) and they start within {SquallFrontEngine.StartDisc(layoutRatio):F0} m of the centre."
                        : "No authored squalls: procedural cells are generated from the world seed.", subTextStyle);
                    Slider("Squall Speed", ref Config.SquallSpeed, 5f, 40f, v => $"{v:F0} m/s");
                    Slider("Front Radius", ref Config.StormCellRadius, 1000f, 5000f, v => $"{v:F0} m");
                    Slider("Storm Frequency", ref Config.StormFrequency, 0f, 1f, v => $"{v:F2} ({SquallFrontEngine.ProceduralCellCount(v, layoutRatio)} cells)");
                }

                if (GUILayout.Button("Trigger a local storm over me (this client only, 3 min)", GUILayout.Height(28f)))
                {
                    if (Player.m_localPlayer != null)
                    {
                        var p = Player.m_localPlayer.transform.position;
                        SquallFrontEngine.TriggerSurgeAt(new Vector2(p.x, p.z));
                    }
                }
            }

            int patterns = Config.WeatherPatterns?.Count ?? 0;
            GUILayout.Label(patterns == 0
                ? "Weather patterns: none (draw them in the Weather radar web studio)."
                : $"Weather patterns: {patterns} (a corridor around each track forces its weather and blows the wind along it).", subTextStyle);

            Config.BiomeSkies = GUILayout.Toggle(Config.BiomeSkies, "  Biome skies: a cell wears the sky of the land under it (snow over mountains, ash over the Ashlands, ...)");
            Config.CellSurge = GUILayout.Toggle(Config.CellSurge, "  Storm cells raise the sea like a Devastating Storm (needs BetterOceans' storm surge on)");

            DrawStormEvents(canEdit);
            DrawSeasons(canEdit);

            GUILayout.EndVertical();

            if (GUI.changed && canEdit) Changed();
            GUI.enabled = wasEnabled;
        }


        // ------------------------------------------------------------------ 4. storm events, 5. seasons

        private static void DrawStormEvents(bool canEdit)
        {
            GUILayout.Space(10f);
            GUILayout.Label("4. Devastating Storms", headerStyle);
            StormEventsConfig se = Config.StormEvents;
            if (RagnarokBridge.Running)
            {
                GUILayout.Label($"Ragnarok's Wrath {RagnarokBridge.Version} is installed: it keeps the storms, so BetterWorlds registers and starts none and the settings below are ignored. " +
                                "(Switch its StormsForceWeather on if you want its storms to have a visible sky.)", subTextStyle);
            }
            else
            {
                GUILayout.Label("A storm is a real game event (the banner, the timer, the music and the network sync are the game's) that starts on a real-time schedule at a player " +
                                "out in the wild. Same settings, names and defaults as Ragnarok's Wrath, so a world moves between the two. Every player needs this mod to see it.", subTextStyle);
            }
            GUILayout.Label("Status: " + StormEventSystem.Status(), boldStyle);

            bool on = se.Mode != StormEventsConfig.ModeOff;
            bool nowOn = GUILayout.Toggle(on, "  Run Devastating Storms (when Ragnarok's Wrath is not installed)");
            if (nowOn != on) se.Mode = nowOn ? StormEventsConfig.ModeAuto : StormEventsConfig.ModeOff;
            if (!nowOn) return;

            Slider("Shortest gap", ref se.MinIntervalSeconds, 60f, 86400f, v => $"{v / 60f:F0} min");
            Slider("Longest gap", ref se.MaxIntervalSeconds, 120f, 172800f, v => $"{v / 60f:F0} min");
            Slider("Duration", ref se.DurationSeconds, 30f, 3600f, v => $"{v:F0} s");
            Slider("Storm radius", ref se.RangeMeters, 32f, 1024f, v => $"{v:F0} m");
            Slider("Keep away from bases", ref se.AvoidBaseMeters, 0f, 64f, v => v <= 0f ? "anywhere" : $"{v:F0} m");
            Slider("Chance of a dry storm", ref se.DryChance, 0f, 1f, v => $"{v * 100f:F0}%");
            se.ForceWeather = GUILayout.Toggle(se.ForceWeather, "  Give the storm its own sky (wet: rain; dry: thunder without rain)");
            if (se.ForceWeather)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Wet sky", GUILayout.Width(70f));
                se.WetEnvironment = GUILayout.TextField(se.WetEnvironment ?? "", 64, GUILayout.Width(150f));
                GUILayout.Label("Dry sky", GUILayout.Width(70f));
                se.DryEnvironment = GUILayout.TextField(se.DryEnvironment ?? "", 64, GUILayout.Width(150f));
                GUILayout.EndHorizontal();
            }
            se.Announce = GUILayout.Toggle(se.Announce, "  Tell everyone when a storm gathers and when it passes");

            if (!RagnarokBridge.Running)
            {
                bool wasEnabled = GUI.enabled;
                GUI.enabled = wasEnabled && canEdit && ZNet.instance != null && ZNet.instance.IsServer() && Player.m_localPlayer != null;
                if (GUILayout.Button("Start a storm here now (host only)", GUILayout.Height(26f)) && StudioAuthority.RequireEdit("Start a storm"))
                {
                    Player? here = Player.m_localPlayer;
                    if (here != null) StormEventSystem.StartNow(here.transform.position, out stormNote);
                }
                GUI.enabled = wasEnabled;
                if (stormNote.Length > 0) GUILayout.Label(stormNote, subTextStyle);
            }
        }

        private static string stormNote = "";

        private static void DrawSeasons(bool canEdit)
        {
            GUILayout.Space(10f);
            GUILayout.Label("5. Seasons", headerStyle);
            SeasonsConfig sc = Config.Seasons;
            GUILayout.Label($"Season now: {WeatherApi.SeasonName} (source: {WeatherApi.SeasonSource}{(WeatherApi.SeasonReady ? "" : ", not read yet")}).", boldStyle);
            GUILayout.Label("A value other parts read (BetterOceans turns and strengthens the currents with it); it changes nothing else: no fire, plague, cold or farming effects. " +
                            "Read from Ragnarok's Wrath, Seasonality or Seasons by shudnal when one is installed; otherwise BetterWorlds counts world days itself.", subTextStyle);

            GUILayout.BeginHorizontal();
            GUILayout.Label("Source", GUILayout.Width(60f));
            foreach (string mode in new[] { SeasonsConfig.ModeAuto, SeasonsConfig.ModeOwn, SeasonsConfig.ModeOff })
                if (GUILayout.Toggle(sc.Mode == mode, mode == SeasonsConfig.ModeAuto ? "auto (read a season mod, else count days)" : (mode == SeasonsConfig.ModeOwn ? "count days here" : "off"), "Button", GUILayout.Width(mode == SeasonsConfig.ModeAuto ? 260f : 130f)))
                    sc.Mode = mode;
            GUILayout.EndHorizontal();

            if (sc.Mode != SeasonsConfig.ModeOff)
            {
                float days = sc.LengthDays;
                Slider("Season length (own count)", ref days, SeasonClock.MinLengthDays, SeasonClock.MaxLengthDays, v => $"{Mathf.RoundToInt(v)} days");
                sc.LengthDays = Mathf.RoundToInt(days);
                sc.Announce = GUILayout.Toggle(sc.Announce, "  Tell everyone when the season turns (own count only)");
            }
        }

        private static void Changed()
        {
            BetterWeatherModule.PushRuntime(rebuildCells: true);
            BetterWeatherModule.MarkDirty();
        }

        private static void Slider(string label, ref float value, float min, float max, Func<float, string> format)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{label}: {format(value)}", GUILayout.Width(220f));
            value = GUILayout.HorizontalSlider(value, min, max);
            GUILayout.EndHorizontal();
        }

        public void DrawSceneGizmos()
        {
            if (Player.m_localPlayer == null) return;

            var pos = Player.m_localPlayer.transform.position;

            // Wind vector arrow above the player
            if (EnvMan.instance != null)
            {
                Vector3 windDir = EnvMan.instance.GetWindDir();
                float intensity = EnvMan.instance.GetWindIntensity();
                Vector3 arrowStart = pos + Vector3.up * 8f;
                Vector3 arrowEnd = arrowStart + windDir * (intensity * 14f);

                Color windColor = new Color(0.9f, 0.95f, 1.0f, 0.85f);
                SceneOverlayGui.DrawLine3D(arrowStart, arrowEnd, windColor, 2f);
                SceneOverlayGui.DrawWireSphere(arrowEnd, 0.6f, windColor, 10, 2f);
            }

            // Storm cells at their current (deterministic) positions
            if (Config.DynamicSquallsEnabled)
            {
                double t = ZNet.instance != null ? ZNet.instance.GetTimeSeconds() : 0.0;
                foreach (var cell in SquallFrontEngine.Views(t))
                {
                    // a large world can have hundreds of cells: only the ones that can be seen from here are drawn
                    float cdx = cell.Position.x - pos.x, cdz = cell.Position.y - pos.z;
                    float reach = cell.Radius + 20000f;
                    if (cdx * cdx + cdz * cdz > reach * reach) continue;
                    Color c = cell.Kind == SquallKind.Blizzard ? new Color(0.6f, 0.9f, 1f, 0.7f)
                            : cell.Kind == SquallKind.Gale ? new Color(0.8f, 0.8f, 0.8f, 0.7f)
                            : new Color(1.0f, 0.8f, 0.2f, 0.7f);
                    SceneOverlayGui.DrawWireCircleXZ(new Vector3(cell.Position.x, pos.y, cell.Position.y), cell.Radius, c, 48, 2f);
                }
            }

            // Authored weather pattern tracks (nearby ones only)
            if (Config.WeatherPatterns != null)
            {
                Color pc = new Color(0.4f, 1f, 0.7f, 0.8f);
                foreach (var pat in Config.WeatherPatterns)
                {
                    if (pat?.points == null) continue;
                    for (int i = 0; i + 1 < pat.points.Count; i++)
                    {
                        var a = pat.points[i];
                        var b = pat.points[i + 1];
                        float da = (a.x - pos.x) * (a.x - pos.x) + (a.z - pos.z) * (a.z - pos.z);
                        float db = (b.x - pos.x) * (b.x - pos.x) + (b.z - pos.z) * (b.z - pos.z);
                        if (da > 4000f * 4000f && db > 4000f * 4000f) continue;
                        SceneOverlayGui.DrawLine3D(new Vector3(a.x, pos.y + 4f, a.z), new Vector3(b.x, pos.y + 4f, b.z), pc, 3f);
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
                normal = { textColor = new Color(0.95f, 0.85f, 0.4f) }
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
