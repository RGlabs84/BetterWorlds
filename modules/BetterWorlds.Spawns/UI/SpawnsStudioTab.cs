using System;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.UI;
using BetterWorlds.Spawns.Core;
using UnityEngine;

namespace BetterWorlds.Spawns.UI;

public class SpawnsStudioTab : IStudioTab
{
    public string TabTitle => "Spawns";
    public int TabOrder => 100;

    private static GUIStyle? headerStyle;
    private static GUIStyle? subTextStyle;
    private static GUIStyle? statStyle;
    private static GUIStyle? warnStyle;

    private readonly DebouncedSave _saver = new();
    private int _selectedZone = -1;
    private int _removeZone = -1;
    private bool _wipeArmed;
    private string _wipeMessage = "";

    private static readonly string[] Categories = { "sanctuary", "peaks", "apex" };

    public void Poll() => _saver.Poll(Save);

    public void ResetState()
    {
        _saver.Cancel();
        _selectedZone = -1;
        _removeZone = -1;
        _wipeArmed = false;
        _wipeMessage = "";
    }

    private static bool Save()
    {
        bool ok = WorldConfigStore.WriteText(SpawnEcologyEngine.ConfigFileName, SpawnEcologyEngine.ToJson());
        if (ok) SpawnEcologyEngine.Log?.LogInfo($"[BetterSpawns] Saved {SpawnEcologyEngine.ConfigFileName} to {WorldConfigStore.ResolveWritePath(SpawnEcologyEngine.ConfigFileName)}");
        return ok;
    }

    public void DrawTab(Rect clientArea)
    {
        InitStyles();
        bool canEdit = StudioAuthority.CanEditConfig;

        if (Event.current.type == EventType.Layout && _removeZone >= 0)
        {
            if (_removeZone < SpawnEcologyEngine.Zones.Count) SpawnEcologyEngine.Zones.RemoveAt(_removeZone);
            _selectedZone = Mathf.Min(_selectedZone, SpawnEcologyEngine.Zones.Count - 1);
            _removeZone = -1;
            _saver.Touch();
        }

        GUILayout.BeginVertical();
        if (!canEdit)
            GUILayout.Label("Read-only: these settings come from the host / server. Only the host or an admin on the host can change them.", warnStyle);

        bool wasEnabled = GUI.enabled;
        bool prevChanged = GUI.changed;
        GUI.changed = false;
        GUI.enabled = canEdit;

        // 1. Ecology and rate
        GUILayout.Label("1. Wildlife & Monster Ecology", headerStyle);
        GUILayout.Label("World creatures are spawned by the client that owns each 64 m chunk, not by a dedicated server, so every player needs this mod with the same settings (they sync from the host automatically).", subTextStyle);
        SpawnEcologyEngine.EnableEcology = GUILayout.Toggle(SpawnEcologyEngine.EnableEcology, "  Enable the ecology rules below");

        DrawSlider($"Spawn rate: {SpawnEcologyEngine.GlobalSpawnMultiplier:F2}x", ref SpawnEcologyEngine.GlobalSpawnMultiplier, 0.1f, 5.0f);
        GUILayout.Label("Shortens (or lengthens) the time between spawn rolls. The per-area maximum number of creatures stays vanilla.", subTextStyle);

        GUILayout.Space(8f);

        // 2. Peaks
        GUILayout.Label("2. High Ground / Peaks", headerStyle);
        GUILayout.Label("On ground above the start altitude (and inside 'peaks' zones) every spawn entry may use the altitude and slope limits below instead of its own, so creatures also live on towering peaks and cliffs.", subTextStyle);
        SpawnEcologyEngine.LiftPeakAltitude = GUILayout.Toggle(SpawnEcologyEngine.LiftPeakAltitude, "  Lift altitude / slope limits on high ground");
        if (SpawnEcologyEngine.LiftPeakAltitude)
        {
            DrawSlider($"High ground starts at: {SpawnEcologyEngine.PeakStartAltitude:F0} m", ref SpawnEcologyEngine.PeakStartAltitude, 20f, 600f);
            DrawSlider($"Max altitude: {SpawnEcologyEngine.PeakMaxAltitude:F0} m", ref SpawnEcologyEngine.PeakMaxAltitude, 1000f, 5000f);
            DrawSlider($"Slope tolerance: {SpawnEcologyEngine.PeakMaxTilt:F0} deg", ref SpawnEcologyEngine.PeakMaxTilt, 35f, 85f);
        }

        GUILayout.Space(8f);

        // 3. Territorial zoning
        GUILayout.Label("3. Territorial Zoning", headerStyle);
        SpawnEcologyEngine.EnableSanctuary = GUILayout.Toggle(SpawnEcologyEngine.EnableSanctuary, "  Peaceful sanctuary around the start temple (no hostile spawns)");
        if (SpawnEcologyEngine.EnableSanctuary)
        {
            DrawSlider($"Sanctuary radius: {SpawnEcologyEngine.SanctuaryRadius:F0} m", ref SpawnEcologyEngine.SanctuaryRadius, 100f, 2500f);
            GUILayout.Label(SpawnEcologyEngine.TryGetSanctuaryCenter(out Vector3 c)
                ? $"Centered on this world's start temple at ({c.x:F0}, {c.z:F0}). Hostile = any creature that is not tame, not a passive animal and not a player ally (Greylings, Necks, bats, serpents ... included); nests and creature spawners inside are silenced too."
                : "Looking for this world's start temple...", subTextStyle);
        }
        SpawnEcologyEngine.EnableApexWilderness = GUILayout.Toggle(SpawnEcologyEngine.EnableApexWilderness, "  Apex wilderness: more stars far from the world centre");
        if (SpawnEcologyEngine.EnableApexWilderness)
        {
            WorldGeometry world = WorldSize.Current;      // read once
            float apexNow = SpawnEcologyEngine.ResolveApexRadius(SpawnEcologyEngine.ApexWildernessRadius, world.LayoutRatio);
            float apexShown = apexNow;
            // (the slider's range always contains the value in use, so drawing it never changes the setting by itself)
            float apexMin = Mathf.Min(world.LayoutRatio < 0.4 ? SpawnEcologyEngine.MinApexRadius : 2000f, apexNow);
            float apexMax = Mathf.Max(9000f * SpawnEcologyEngine.ExtentRatio(world.TotalRadius), apexNow);
            DrawSlider($"Apex ring starts at: {apexNow:F0} m{(SpawnEcologyEngine.ApexRadiusIsAutomatic ? " (automatic)" : "")}", ref apexShown, apexMin, apexMax);
            if (!Mathf.Approximately(apexShown, apexNow)) SpawnEcologyEngine.ApexWildernessRadius = apexShown;      // moving the slider chooses a number of metres
            if (!SpawnEcologyEngine.ApexRadiusIsAutomatic)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Automatic", GUILayout.Width(90f))) SpawnEcologyEngine.ApexWildernessRadius = 0f;
                GUILayout.Label($"A radius you set is used as it is, in every world size. Automatic is {SpawnEcologyEngine.VanillaApexRadius:F0} m, times this world's layout size ({world.LayoutRatio:0.##}x vanilla) = {SpawnEcologyEngine.ResolveApexRadius(0f, world.LayoutRatio):F0} m.", subTextStyle);
                GUILayout.EndHorizontal();
            }
            else if (world.LayoutRatio != 1.0)
            {
                GUILayout.Label($"Automatic: {SpawnEcologyEngine.VanillaApexRadius:F0} m times this world's layout size ({world.LayoutRatio:0.##}x vanilla). Move the slider to choose a fixed distance instead.", subTextStyle);
            }
            DrawSlider($"Star chance per level: {SpawnEcologyEngine.ApexStarBonus * 100f:F0}%", ref SpawnEcologyEngine.ApexStarBonus, 0.05f, 0.80f);
        }

        GUILayout.Space(8f);
        GUILayout.Label("4. Custom Zones", headerStyle);
        GUILayout.Label("sanctuary = no hostile spawns; peaks = lifted altitude / slope limits plus bonus stars; apex = bonus stars. Star bonus = chance (%) that a creature gains a level, per step.", subTextStyle);
        DrawZones(canEdit);

        bool changed = GUI.changed;
        GUI.changed = prevChanged || changed;
        GUI.enabled = wasEnabled;
        if (changed && canEdit) { SpawnEcologyEngine.ClearCaches(); _saver.Touch(); }

        GUILayout.Space(8f);

        // 5. Monitor
        GUILayout.Label("5. Live Ecology Monitor", headerStyle);
        Vector3 playerPos = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
        GUILayout.Label($"Region: {SpawnEcologyEngine.GetEcologyZoneName(playerPos)} | Altitude: {playerPos.y - 30f:F0} m above sea | Distance from world centre: {new Vector2(playerPos.x, playerPos.z).magnitude:F0} m", statStyle);
        GUILayout.Label($"NPC switch (top bar): {(BetterWorldsDirector.GlobalEnableNPCs ? "ON" : "OFF")}. It only changes THIS machine; creatures already in the world stay.", subTextStyle);
        // Better Continents' spawn map (spawnmap.png + spawnmap.txt), when the world has one.
        string spawnMap = SpawnMap.Summary;
        if (spawnMap.Length > 0) GUILayout.Label("Spawn map: " + spawnMap, subTextStyle);

        GUILayout.BeginHorizontal();
        GUI.enabled = canEdit;
        if (GUILayout.Button(_wipeArmed ? "Really kill every hostile creature around?" : "Wipe hostile wild creatures", GUILayout.Height(28f)))
        {
            if (!_wipeArmed) { _wipeArmed = true; _wipeMessage = "Click again to confirm. Bosses, tame creatures and creatures that grant progression are never touched."; }
            else if (StudioAuthority.RequireEdit("Wipe hostile creatures"))
            {
                _wipeArmed = false;
                _wipeMessage = WipeWildMonsters();
            }
            else _wipeArmed = false;
        }
        GUI.enabled = canEdit;
        if (GUILayout.Button("Save spawns settings now", GUILayout.Height(28f)) && StudioAuthority.RequireEdit("Save spawn settings"))
            _saver.Poll(Save, force: true);
        GUI.enabled = wasEnabled;
        GUILayout.EndHorizontal();
        if (_wipeMessage.Length > 0) GUILayout.Label(_wipeMessage, subTextStyle);
        GUILayout.Label(_saver.Pending ? "Unsaved changes (saving shortly)..." : _saver.Status, subTextStyle);

        GUILayout.EndVertical();
    }

    private void DrawZones(bool canEdit)
    {
        var zones = SpawnEcologyEngine.Zones;
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("+ Zone at player", GUILayout.Height(24f)) && StudioAuthority.RequireEdit("Add a spawn zone") && Player.m_localPlayer != null)
            AddZone(Player.m_localPlayer.transform.position);
        if (GUILayout.Button("+ Zone at crosshair", GUILayout.Height(24f)) && StudioAuthority.RequireEdit("Add a spawn zone") && StudioRaycast.TryGetCrosshairHit(out Vector3 hit))
            AddZone(hit);
        GUILayout.EndHorizontal();

        for (int i = 0; i < zones.Count && i < 16; i++)
        {
            SpawnZone z = zones[i];
            GUILayout.BeginHorizontal();
            bool sel = GUILayout.Toggle(_selectedZone == i, $"  {z.name}  [{z.category}]  ({z.x:F0}, {z.z:F0})  r={z.radius:F0} m");
            if (sel && _selectedZone != i) _selectedZone = i;
            if (!sel && _selectedZone == i) _selectedZone = -1;
            if (GUILayout.Button("Remove", GUILayout.Width(70f)) && StudioAuthority.RequireEdit("Remove a spawn zone")) _removeZone = i;
            GUILayout.EndHorizontal();
        }
        if (zones.Count > 16) GUILayout.Label($"... and {zones.Count - 16} more (edit the config file).", subTextStyle);

        if (_selectedZone >= 0 && _selectedZone < zones.Count)
        {
            SpawnZone z = zones[_selectedZone];
            GUILayout.BeginHorizontal();
            GUILayout.Label("Name", GUILayout.Width(60f));
            z.name = GUILayout.TextField(z.name ?? "", GUILayout.Width(220f));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Kind", GUILayout.Width(60f));
            foreach (string c in Categories)
                if (GUILayout.Toggle(string.Equals(z.category, c, StringComparison.OrdinalIgnoreCase), c, "Button", GUILayout.Width(90f))) z.category = c;
            GUILayout.EndHorizontal();
            DrawSlider($"Radius: {z.radius:F0} m", ref z.radius, Mathf.Min(100f, z.radius), Mathf.Max(3500f * SpawnEcologyEngine.ExtentRatio(WorldSize.Current.TotalRadius), z.radius));
            if (!string.Equals(z.category, "sanctuary", StringComparison.OrdinalIgnoreCase))
                DrawSlider($"Star bonus: {z.starBonus:F0}%", ref z.starBonus, 0f, 100f);
        }
    }

    private void AddZone(Vector3 at)
    {
        SpawnEcologyEngine.Zones.Add(new SpawnZone { name = $"Spawn Zone {SpawnEcologyEngine.Zones.Count + 1}", x = at.x, z = at.z, radius = 650f, category = "apex", color = "#ff3355", starBonus = 35f });
        _selectedZone = SpawnEcologyEngine.Zones.Count - 1;
        _saver.Touch();
    }

    private static void DrawSlider(string label, ref float value, float min, float max)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label, GUILayout.Width(260f));
        value = GUILayout.HorizontalSlider(value, min, max);
        GUILayout.EndHorizontal();
    }

    /// <summary>
    /// Kills hostile wild creatures that are loaded. Never touches bosses, tame creatures, players, or any creature that sets a global key
    /// when it dies (that would change the world's progression).
    /// </summary>
    private static string WipeWildMonsters()
    {
        var characters = Character.GetAllCharacters().ToArray();
        int killed = 0, spared = 0;
        foreach (var c in characters)
        {
            if (c == null || c.IsPlayer() || c.IsDead()) continue;
            if (c.IsTamed()) continue;
            if (!SpawnEcologyEngine.IsHostileFaction(c)) continue;
            if (c.IsBoss() || !string.IsNullOrEmpty(c.m_defeatSetGlobalKey))
            {
                spared++;
                continue;
            }
            c.Damage(new HitData { m_damage = { m_damage = 99999f } });
            killed++;
        }
        string msg = $"Killed {killed} hostile creature(s); spared {spared} boss/progression creature(s).";
        SpawnEcologyEngine.Log?.LogInfo($"[BetterSpawns] Wipe: {msg}");
        return msg;
    }

    public void DrawSceneGizmos()
    {
        if (!SpawnEcologyEngine.EnableEcology) return;
        float y = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position.y : 30f;
        if (SpawnEcologyEngine.EnableSanctuary && SpawnEcologyEngine.TryGetSanctuaryCenter(out Vector3 center))
            SceneOverlayGui.DrawWireCircleXZ(new Vector3(center.x, y, center.z), SpawnEcologyEngine.SanctuaryRadius, new Color(0.2f, 0.9f, 0.4f, 0.75f), 48, 2f);

        foreach (SpawnZone z in SpawnEcologyEngine.Zones)
        {
            Color col = z.category == "sanctuary" ? new Color(0.2f, 0.9f, 0.4f, 0.75f)
                      : z.category == "peaks" ? new Color(0.22f, 0.74f, 0.97f, 0.75f)
                      : new Color(1f, 0.2f, 0.33f, 0.75f);
            SceneOverlayGui.DrawWireCircleXZ(new Vector3(z.x, y, z.z), z.radius, col, 48, 2f);
            SceneOverlayGui.DrawLabel(new Vector3(z.x, y + 2f, z.z), $"{z.name} [{z.category}]", col);
        }
    }

    private static void InitStyles()
    {
        headerStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 14,
            fontStyle = FontStyle.Bold,
            normal = { textColor = new Color(1f, 0.65f, 0.2f) }
        };

        subTextStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 10,
            fontStyle = FontStyle.Italic,
            wordWrap = true,
            normal = { textColor = new Color(0.75f, 0.75f, 0.75f) }
        };

        statStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold,
            wordWrap = true,
            normal = { textColor = new Color(0.3f, 0.9f, 1f) }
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
