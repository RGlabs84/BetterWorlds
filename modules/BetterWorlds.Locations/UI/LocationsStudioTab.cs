using System;
using System.Collections.Generic;
using System.Linq;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.UI;
using BetterWorlds.Locations.Core;
using BetterWorlds.Locations.Patches;
using UnityEngine;

namespace BetterWorlds.Locations.UI;

public class LocationsStudioTab : IStudioTab
{
    public string TabTitle => "Locations";
    public int TabOrder => 80;

    private static GUIStyle? headerStyle;
    private static GUIStyle? subTextStyle;
    private static GUIStyle? statStyle;
    private static GUIStyle? listStyle;
    private static GUIStyle? warnStyle;

    private Vector2 _scrollPos = Vector2.zero;
    private Vector2 _seedScroll = Vector2.zero;
    private readonly DebouncedSave _saver = new();

    // Cached "nearby" list (rebuilt about once a second, not on every IMGUI event).
    private readonly List<(float dist, string text)> _nearby = new();
    private float _nearbyAt = -10f;

    /// <summary>Called from the plugin's Update.</summary>
    public void Poll() => _saver.Poll(Save);

    public void ResetState()
    {
        _keepText = null;
        _mapMessage = "";
        _mapStatusAt = -10f;
        _saver.Cancel();
        _nearby.Clear();
        _nearbyAt = -10f;
    }

    private static bool Save()
    {
        bool ok = WorldConfigStore.WriteText(LocationFilterEngine.ConfigFileName, LocationFilterEngine.ToJson());
        if (ok) LocationFilterEngine.Log?.LogInfo($"[BetterLocations] Saved {LocationFilterEngine.ConfigFileName} to {WorldConfigStore.ResolveWritePath(LocationFilterEngine.ConfigFileName)}");
        return ok;
    }

    public void DrawTab(Rect clientArea)
    {
        InitStyles();
        bool canEdit = StudioAuthority.CanEditConfig;

        GUILayout.BeginVertical();
        if (!canEdit)
            GUILayout.Label("Read-only: only the host / an admin on the host can edit this world's location settings (they come from the server).", warnStyle);

        bool wasEnabled = GUI.enabled;
        GUI.enabled = canEdit;
        bool prevChanged = GUI.changed;
        GUI.changed = false;

        // 1. Forced seeding
        GUILayout.Label("1. Forced Location Seeding", headerStyle);
        GUILayout.Label("Registers the locations below when this world's locations are generated: a NEW world or the 'genloc' console command. Existing, finished worlds are never changed.", subTextStyle);
        LocationFilterEngine.EnableCustomLocationSeeding = GUILayout.Toggle(LocationFilterEngine.EnableCustomLocationSeeding, "  Enable custom location seeding");
        DrawSeedList();

        GUILayout.Space(8f);

        // 1b. Quantities for big worlds
        DrawQuantityScale();

        GUILayout.Space(8f);

        // 1c. The location map and the game's default locations
        DrawLocationMap(canEdit);

        GUILayout.Space(8f);

        // 2. Opt-in filter
        GUILayout.Label("2. Placement Filter (opt-in, generation only)", headerStyle);
        GUILayout.Label("Off by default. When on, ordinary location candidates that sit on steep ground or in water are dropped while a NEW world generates. Vanilla counts a dropped candidate as placed, so fewer of those locations appear. Bosses, unique, low-quantity, shore and water locations are never filtered. Saved worlds are never filtered.", subTextStyle);
        LocationFilterEngine.EnableStabilityFilter = GUILayout.Toggle(LocationFilterEngine.EnableStabilityFilter, "  Enable placement filter");
        if (LocationFilterEngine.EnableStabilityFilter)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Max footprint slope: {LocationFilterEngine.MaxFootprintSlopeDelta:F1} m", GUILayout.Width(220f));
            LocationFilterEngine.MaxFootprintSlopeDelta = GUILayout.HorizontalSlider(LocationFilterEngine.MaxFootprintSlopeDelta, 6f, 32f);
            GUILayout.EndHorizontal();

            LocationFilterEngine.EnableWaterClearanceFilter = GUILayout.Toggle(LocationFilterEngine.EnableWaterClearanceFilter, "  Keep the whole footprint above water");
            if (LocationFilterEngine.EnableWaterClearanceFilter)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Clearance margin: {LocationFilterEngine.WaterClearanceMargin:F1} m", GUILayout.Width(220f));
                LocationFilterEngine.WaterClearanceMargin = GUILayout.HorizontalSlider(LocationFilterEngine.WaterClearanceMargin, 0.5f, 5.0f);
                GUILayout.EndHorizontal();
            }

            LocationFilterEngine.EnableMountainSafety = GUILayout.Toggle(LocationFilterEngine.EnableMountainSafety, "  Altitude ceiling");
            if (LocationFilterEngine.EnableMountainSafety)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Max altitude: {LocationFilterEngine.MaxMountainLocationAltitude:F0} m", GUILayout.Width(220f));
                LocationFilterEngine.MaxMountainLocationAltitude = GUILayout.HorizontalSlider(LocationFilterEngine.MaxMountainLocationAltitude, 100f, 1000f);
                GUILayout.EndHorizontal();
            }
        }

        GUILayout.Space(8f);

        // 3. Cairn markers
        GUILayout.Label("3. Cairn Waymarkers (local map pins)", headerStyle);
        GUILayout.Label("These are pins on YOUR minimap only. They are not world objects, not saved with your character, and other players only see them if they have the same config.", subTextStyle);
        LocationFilterEngine.EnableCairnWaymarking = GUILayout.Toggle(LocationFilterEngine.EnableCairnWaymarking, "  Show cairn markers on the minimap");
        GUILayout.Label($"Markers: {LocationFilterEngine.RegisteredWaymarkers.Count} (map pins shown: {LocationPinManager.PinCount})", statStyle);

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Add marker at player", GUILayout.Height(26f)))
        {
            if (StudioAuthority.RequireEdit("Add a cairn marker") && Player.m_localPlayer != null)
            {
                LocationFilterEngine.AddWaymarker(Player.m_localPlayer.transform.position, $"Cairn {LocationFilterEngine.RegisteredWaymarkers.Count + 1}");
                _saver.Touch();
            }
        }
        if (GUILayout.Button("Add marker at crosshair", GUILayout.Height(26f)))
        {
            if (StudioAuthority.RequireEdit("Add a cairn marker"))
            {
                if (StudioRaycast.TryGetCrosshairHit(out Vector3 hit))
                {
                    LocationFilterEngine.AddWaymarker(hit, $"Cairn {LocationFilterEngine.RegisteredWaymarkers.Count + 1}");
                    _saver.Touch();
                }
                else _saver.Status = "Nothing under the crosshair.";
            }
        }
        GUILayout.EndHorizontal();

        int removeAt = -1;
        for (int i = 0; i < LocationFilterEngine.RegisteredWaymarkers.Count && i < 12; i++)
        {
            var wm = LocationFilterEngine.RegisteredWaymarkers[i];
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{wm.name}  ({wm.x:F0}, {(Mathf.Abs(wm.y) < 0.001f ? "terrain" : wm.y.ToString("F0"))}, {wm.z:F0})", listStyle);
            if (GUILayout.Button("Remove", GUILayout.Width(70f))) removeAt = i;
            GUILayout.EndHorizontal();
        }
        if (LocationFilterEngine.RegisteredWaymarkers.Count > 12)
            GUILayout.Label($"... and {LocationFilterEngine.RegisteredWaymarkers.Count - 12} more (edit the config file).", subTextStyle);
        if (removeAt >= 0 && StudioAuthority.RequireEdit("Remove a cairn marker"))
        {
            LocationFilterEngine.RemoveWaymarkerAt(removeAt);
            _saver.Touch();
        }

        bool changed = GUI.changed;
        GUI.changed = prevChanged || changed;
        GUI.enabled = wasEnabled;
        if (changed && canEdit)
        {
            LocationFilterEngine.WaymarkerVersion++;
            _saver.Touch();
        }

        GUILayout.Space(8f);

        // 4. Nearby placed locations
        GUILayout.Label("4. Nearest Registered Locations (within 2000 m)", headerStyle);
        RefreshNearby();
        _scrollPos = GUILayout.BeginScrollView(_scrollPos, GUILayout.Height(130f));
        if (_nearby.Count == 0)
        {
            GUILayout.Label(WorldConfigStore.IsRemoteClient
                ? "The server owns the location list; remote clients cannot list it."
                : "No registered locations within 2000 m (or no world is loaded).", subTextStyle);
        }
        foreach (var n in _nearby) GUILayout.Label(n.text, listStyle);
        GUILayout.EndScrollView();

        GUILayout.Space(8f);
        ZoneRegenPanel.Draw(canEdit, headerStyle!, subTextStyle!, warnStyle!);

        GUILayout.Space(6f);

        GUILayout.BeginHorizontal();
        GUI.enabled = canEdit;
        if (GUILayout.Button("Save locations config now", GUILayout.Height(28f)))
        {
            if (StudioAuthority.RequireEdit("Save the locations config"))
                _saver.Poll(Save, force: true);
        }
        GUI.enabled = wasEnabled;
        GUILayout.EndHorizontal();
        GUILayout.Label(_saver.Pending ? "Unsaved changes (saving shortly)..." : _saver.Status, subTextStyle);

        GUILayout.EndVertical();
    }

    private string? _keepText;
    private string _mapMessage = "";
    // (the status reads files: refreshed about once a second, not on every IMGUI event)
    private float _mapStatusAt = -10f;
    private List<string> _mapStatus = new();
    private bool _skipEffective, _worldHasMap;

    private void RefreshMapStatus()
    {
        if (Time.realtimeSinceStartup - _mapStatusAt < 1f) return;
        _mapStatusAt = Time.realtimeSinceStartup;
        _mapStatus = LocationMapPass.StatusLines(false);
        _skipEffective = LocationFilterEngine.CurrentSkipPlan(BetterWorlds.Director.Core.Maps.MapCfg.ForWorld()).Skip;
        _worldHasMap = LocationMapSource.Exists();
    }

    // locationmap.png + locationmap.txt (Better Continents' pins), skipDefaultLocations with its keep list. Both act when a world's locations are generated; Apply puts a changed map into a running world.
    private void DrawLocationMap(bool canEdit)
    {
        GUILayout.Label("Location map and default locations", headerStyle);
        GUILayout.Label("locationmap.png (one coloured block per pin on black) and locationmap.txt ('Name: r,g,b' per line) place locations exactly where the map says when a NEW world's locations are generated. " +
                        "'Skip default locations' switches off the game's own random placement: only the start position, the map's pins and the seeds are placed; the keep list names what stays (names, wildcards like Crypt*, or @crypts / @dungeons). " +
                        "A finished world keeps its pins; Apply puts a changed map into zones nobody has visited.", subTextStyle);
        RefreshMapStatus();
        foreach (string line in _mapStatus) GUILayout.Label(line, line.StartsWith("The location map changed", StringComparison.Ordinal) ? warnStyle : statStyle);

        bool effective = _skipEffective;
        bool skip = GUILayout.Toggle(effective, "  Skip the game's default locations (heightmap.cfg: Skip Default Locations)");
        if (skip != effective)
        {
            LocationFilterEngine.SkipDefaultLocationsSetting = skip;
            _skipEffective = skip;
            GUI.changed = true;
        }
        if (skip)
        {
            _keepText ??= string.Join(", ", LocationFilterEngine.KeepDefaultLocations);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Keep:", GUILayout.Width(44f));
            string edited = GUILayout.TextField(_keepText);
            GUILayout.EndHorizontal();
            if (edited != _keepText)
            {
                _keepText = edited;
                LocationFilterEngine.KeepDefaultLocations.Clear();
                foreach (string token in edited.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    if (LocationFilterEngine.KeepDefaultLocations.Count < LocationFilterEngine.MaxKeepNames) LocationFilterEngine.KeepDefaultLocations.Add(token);
                GUI.changed = true;
            }
            if (LocationFilterEngine.DefaultLocationQuantities.Count > 0)
                GUILayout.Label("Counts of kept locations: " + string.Join(", ", LocationFilterEngine.DefaultLocationQuantities.Select(kv => $"{kv.Key} x{kv.Value}")) + " (edit defaultLocationQuantities in the file)", subTextStyle);
            if (DefaultLocationSkip.LastSummary.Length > 0) GUILayout.Label(DefaultLocationSkip.LastSummary, subTextStyle);
        }
        // Better Continents' location exclusion mask (no_spawns_mask.png), read by the Director when the world loads (the host only).
        string mask = LocationExclusion.Summary;
        if (mask.Length > 0) GUILayout.Label("Exclusion mask: " + mask, subTextStyle);

        bool worldHasMap = _worldHasMap;
        GUILayout.BeginHorizontal();
        GUI.enabled = canEdit && WorldConfigStore.InWorld && worldHasMap;
        if (GUILayout.Button("Apply pins to this world", GUILayout.Height(24f)))
            RunMapApply(force: false);
        if (GUILayout.Button("Apply and reset visited zones (force)", GUILayout.Height(24f)))
            RunMapApply(force: true);
        GUI.enabled = canEdit && WorldConfigStore.InWorld;
        if (GUILayout.Button("Reset dungeons", GUILayout.Height(24f)))
            RunDungeonReset();
        GUI.enabled = canEdit;
        GUILayout.EndHorizontal();
        if (_mapMessage.Length > 0) GUILayout.Label(_mapMessage, subTextStyle);
    }

    private void RunMapApply(bool force)
    {
        if (!StudioAuthority.RequireEdit("Apply the location map")) return;
        ZoneSystem? zs = ZoneSystem.instance;
        if (zs == null || !zs.LocationsGenerated) { _mapMessage = "This world's locations are not generated yet; the map is used when they are."; return; }
        LocationMapPass.Summary s = LocationMapPass.ApplyLive(zs, force, line => _mapMessage = line);
        _mapMessage = s.ToString();
        _mapStatusAt = -10f;
    }

    private void RunDungeonReset()
    {
        if (!StudioAuthority.RequireEdit("Reset dungeons")) return;
        List<Vector2s> zones = LocationApi.ZonesOfLocations(LocationGroups.IsDungeon, placedOnly: true);
        if (zones.Count == 0) { _mapMessage = "No dungeon has been generated in this world yet."; return; }
        RegenTicket ticket = ZoneRegenerator.Request(zones, "Locations tab: reset dungeons");
        _mapMessage = ticket.State == RegenState.Rejected ? $"The zone reset was refused: {ticket.Message}" : $"Zone reset #{ticket.Id}: {zones.Count} zone(s) of generated dungeons; the report is in the log.";
    }

    // quantityScale: how the counts of ordinary locations follow the world's size when its locations are generated.
    private void DrawQuantityScale()
    {
        GUILayout.Label("Location counts for big worlds (new worlds only)", headerStyle);
        GUILayout.Label("When a NEW world's locations are generated, the count of every ordinary location is multiplied: 'Area' by the world's area against vanilla's 20 km disc (x1 at 10 km, x10.2 at 32 km, x100 at 100 km, at most 100), 'Vanilla' not at all, 'Number' by that number. " +
                        "Boss, unique, prioritised and start locations always keep the game's counts; seeds count toward the scaled number; each scaled location also gets that many times the placement attempts. A finished world is never changed.", subTextStyle);
        QuantitySetting setting = LocationFilterEngine.QuantityScaleSetting;
        int mode = GUILayout.Toolbar((int)setting.Mode, new[] { "Area", "Vanilla", "Number" });
        if (mode != (int)setting.Mode)
        {
            LocationFilterEngine.QuantityScaleSetting = mode == (int)QuantityMode.Area ? QuantitySetting.Default
                : mode == (int)QuantityMode.Vanilla ? new QuantitySetting(QuantityMode.Vanilla)
                : new QuantitySetting(QuantityMode.Number, 2.0);
            GUI.changed = true;
            setting = LocationFilterEngine.QuantityScaleSetting;
        }
        if (setting.Mode == QuantityMode.Number)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Multiply by: x{setting.Number:0.#}", GUILayout.Width(220f));
            float v = GUILayout.HorizontalSlider((float)setting.Number, 0.5f, 20f);
            double rounded = Math.Round(v * 10.0) / 10.0;
            if (Math.Abs(rounded - setting.Number) > 1e-6) LocationFilterEngine.QuantityScaleSetting = new QuantitySetting(QuantityMode.Number, rounded);
            GUILayout.EndHorizontal();
        }

        WorldGeometry world = WorldSize.Current;
        bool ewd = WorldSize.ExpandWorldDataInstalled;
        double factor = QuantityScale.Factor(LocationFilterEngine.QuantityScaleSetting, world.LayoutRatio, ewd);
        string now = ewd
            ? "Expand World Data is installed: it sets the counts for the world's size, so this is off."
            : WorldConfigStore.InWorld
                ? $"This world: radius {world.WorldRadius:0} m, layout x{world.LayoutRatio:0.###}: ordinary locations x{factor:0.##}"
                    + (ZoneSystem.instance != null && ZoneSystem.instance.LocationsGenerated ? " (already generated: no effect on it)." : ".")
                : "At the main menu the size of the world you will create is not known yet; 'Area' follows it.";
        GUILayout.Label(now, ewd ? warnStyle : statStyle);
    }

    private void DrawSeedList()
    {
        var seeds = LocationFilterEngine.CustomLocations;
        int invalid = 0;
        foreach (var s in seeds) if (LocationSeeder.IsKnown(s.prefabName) == false) invalid++;
        GUILayout.Label($"Seeds: {seeds.Count}" + (invalid > 0 ? $"   |   {invalid} with an unknown prefab name (they will be skipped, see the log)" : ""), invalid > 0 ? warnStyle : statStyle);

        _seedScroll = GUILayout.BeginScrollView(_seedScroll, GUILayout.Height(Mathf.Min(120f, 24f + seeds.Count * 20f)));
        int removeAt = -1;
        for (int i = 0; i < seeds.Count; i++)
        {
            var s = seeds[i];
            bool? known = LocationSeeder.IsKnown(s.prefabName);
            string tag = known == true ? "ok" : known == false ? "UNKNOWN NAME" : "?";
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{s.prefabName} [{tag}]  ({s.x:F0}, {s.z:F0})  {(s.forcePlacement ? "forced" : "rules apply")}", known == false ? warnStyle : listStyle);
            if (GUILayout.Button("Remove", GUILayout.Width(70f))) removeAt = i;
            GUILayout.EndHorizontal();
        }
        GUILayout.EndScrollView();
        if (removeAt >= 0 && StudioAuthority.RequireEdit("Remove a location seed"))
        {
            seeds.RemoveAt(removeAt);
            _saver.Touch();
        }
    }

    private void RefreshNearby()
    {
        if (Time.realtimeSinceStartup - _nearbyAt < 1f) return;
        _nearbyAt = Time.realtimeSinceStartup;
        _nearby.Clear();
        ZoneSystem? zs = ZoneSystem.instance;
        if (zs == null || zs.m_locationInstances == null || Player.m_localPlayer == null) return;
        Vector3 playerPos = Player.m_localPlayer.transform.position;
        // (a big world has a hundred times the game's locations: the cheap flat test goes first, and only the few near ones are measured and described)
        foreach (var kvp in zs.m_locationInstances)
        {
            var loc = kvp.Value;
            float dx = loc.m_position.x - playerPos.x, dz = loc.m_position.z - playerPos.z;
            if (dx > 2000f || dx < -2000f || dz > 2000f || dz < -2000f) continue;
            if (loc.m_location == null) continue;
            float dist = Vector3.Distance(playerPos, loc.m_position);
            if (dist >= 2000f) continue;
            _nearby.Add((dist, $"{LocationSeeder.LocationName(loc.m_location)}  {dist:F0} m  at ({loc.m_position.x:F0}, {loc.m_position.y:F0}, {loc.m_position.z:F0}){(loc.m_placed ? "" : "  (not generated yet)")}"));
        }
        _nearby.Sort((a, b) => a.dist.CompareTo(b.dist));
        if (_nearby.Count > 15) _nearby.RemoveRange(15, _nearby.Count - 15);
    }

    public void DrawSceneGizmos()
    {
        if (!LocationFilterEngine.EnableCairnWaymarking || LocationFilterEngine.RegisteredWaymarkers.Count == 0) return;
        Color col = new Color(1f, 0.85f, 0.3f, 0.85f);
        foreach (var wm in LocationFilterEngine.RegisteredWaymarkers)
        {
            Vector3 pos = LocationFilterEngine.ResolveWaymarkerPosition(wm) + Vector3.up * 1.5f;
            SceneOverlayGui.DrawWireSphere(pos, 0.8f, col, 12);
            SceneOverlayGui.DrawLabel(pos + Vector3.up * 1.0f, wm.name, col);
        }
    }

    private static void InitStyles()
    {
        headerStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 14,
            fontStyle = FontStyle.Bold,
            normal = { textColor = new Color(0.95f, 0.8f, 0.35f) }
        };

        subTextStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 10,
            fontStyle = FontStyle.Italic,
            wordWrap = true,
            normal = { textColor = new Color(0.7f, 0.7f, 0.7f) }
        };

        statStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold,
            normal = { textColor = new Color(0.4f, 0.95f, 0.7f) }
        };

        listStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            normal = { textColor = new Color(0.85f, 0.9f, 0.95f) }
        };

        warnStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold,
            wordWrap = true,
            normal = { textColor = new Color(1f, 0.6f, 0.35f) }
        };
    }
}
