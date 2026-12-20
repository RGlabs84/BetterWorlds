using System;
using System.Collections.Generic;
using System.IO;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.UI;
using BetterWorlds.Towns.Core;
using UnityEngine;

namespace BetterWorlds.Towns.UI;

public class TownsStudioTab : IStudioTab
{
    public string TabTitle => "Towns";
    public int TabOrder => 70;

    private static GUIStyle? headerStyle;
    private static GUIStyle? subTextStyle;
    private static GUIStyle? statStyle;
    private static GUIStyle? listStyle;
    private static GUIStyle? warnStyle;

    // Town definition
    private string _townName = "Frontier Outpost";
    private Vector3 _markedCenter = Vector3.zero;
    private bool _centerMarked;
    private float _townRadius = 65f;
    private bool _isStronghold = false;
    private string _faction = "Greydwarf";
    private bool _spawnNPCs = false;

    // Build options
    private bool _levelGround = true;
    private bool _clearTrees = true;
    private bool _replacePrevious = true;

    // Blueprint directory & multi-select
    private string _blueprintDir = "";
    private List<string> _discoveredFiles = [];
    private HashSet<string> _selectedFiles = [];
    private Vector2 _blueprintScroll = Vector2.zero;
    private Vector2 _townScroll = Vector2.zero;

    // Smellatory options
    private bool _syncSmellatory = false;
    private bool _indestructible = true;
    private bool _sanctuary = true;

    private readonly BakeStatus _bake = new();
    private readonly DebouncedSave _saver = new();
    private string _statusMsg = "Ready: mark an area, pick blueprints, build.";

    private static readonly string[] Factions = { "Greydwarf", "Fuling", "Draugr" };

    public TownsStudioTab()
    {
        string configBlueprints = Path.Combine(WorldConfigStore.GlobalDir, "blueprints");
        string configRoot = Path.GetDirectoryName(WorldConfigStore.GlobalDir) ?? WorldConfigStore.GlobalDir;   // BepInEx/config
        string planBuildDir = Path.Combine(configRoot, "PlanBuild", "blueprints");
        _blueprintDir = Directory.Exists(planBuildDir) && !Directory.Exists(configBlueprints) ? planBuildDir : configBlueprints;
        ScanDirectory();
    }

    public void Poll() => _saver.Poll(TownPopulationEngine.Save);

    public void ResetState()
    {
        _saver.Cancel();
        _bake.Running = false;
        _centerMarked = false;
        _markedCenter = Vector3.zero;
        _statusMsg = "Ready: mark an area, pick blueprints, build.";
    }

    public void DrawTab(Rect clientArea)
    {
        InitStyles();
        bool canEdit = StudioAuthority.CanEditConfig;

        GUILayout.BeginVertical();
        if (!canEdit)
            GUILayout.Label((WorldConfigStore.IsRemoteClient ? "Read-only: these settings come from the host's world." : "Read-only: only the host / an admin can build towns."), warnStyle);

        bool wasEnabled = GUI.enabled;
        GUI.enabled = canEdit && !_bake.Running;

        // 1. Mark Town Area
        GUILayout.Label("1. Mark Town Area (Open Frontier)", headerStyle);
        GUILayout.Label("Mark the centre and extent of the settlement. No outer walls are built.", subTextStyle);

        GUILayout.BeginHorizontal();
        GUILayout.Label("Town Name:", GUILayout.Width(90f));
        _townName = GUILayout.TextField(_townName);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Radius: {_townRadius:F0} m", GUILayout.Width(110f));
        _townRadius = GUILayout.HorizontalSlider(_townRadius, 30f, 160f);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Mark area at player", GUILayout.Height(26f)))
        {
            if (Player.m_localPlayer != null) Mark(Player.m_localPlayer.transform.position, "player position");
        }
        if (GUILayout.Button("Mark area at crosshair", GUILayout.Height(26f)))
        {
            if (StudioRaycast.TryGetCrosshairHit(out Vector3 hit)) Mark(hit, "crosshair");
            else _statusMsg = "Nothing under the crosshair.";
        }
        GUILayout.EndHorizontal();

        GUILayout.Label(_centerMarked
            ? $"Marked centre: ({_markedCenter.x:F0}, {_markedCenter.y:F0}, {_markedCenter.z:F0})"
            : "No area marked yet - nothing can be built until you mark one.", _centerMarked ? statStyle : warnStyle);

        GUILayout.Space(8f);

        // 2. Blueprints
        GUILayout.Label("2. Blueprints", headerStyle);
        GUILayout.Label("PlanBuild / Infinity Hammer .blueprint files and BuildShare .vbuild files. Put them in the folder below.", subTextStyle);

        GUILayout.BeginHorizontal();
        _blueprintDir = GUILayout.TextField(_blueprintDir);
        if (GUILayout.Button("Scan", GUILayout.Width(60f))) ScanDirectory();
        if (!Directory.Exists(_blueprintDir) && GUILayout.Button("Create folder", GUILayout.Width(100f)))
        {
            try { Directory.CreateDirectory(_blueprintDir); ScanDirectory(); } catch (Exception ex) { _statusMsg = "Could not create the folder: " + ex.Message; }
        }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Found: {_discoveredFiles.Count} | Selected: {_selectedFiles.Count}", subTextStyle);
        if (GUILayout.Button("Select all", GUILayout.Width(80f))) _selectedFiles = new HashSet<string>(_discoveredFiles);
        if (GUILayout.Button("Clear", GUILayout.Width(60f))) _selectedFiles.Clear();
        GUILayout.EndHorizontal();

        _blueprintScroll = GUILayout.BeginScrollView(_blueprintScroll, GUILayout.Height(120f));
        foreach (var file in _discoveredFiles)
        {
            bool isSelected = _selectedFiles.Contains(file);
            bool nowSelected = GUILayout.Toggle(isSelected, "  " + Path.GetFileName(file), listStyle);
            if (nowSelected != isSelected)
            {
                if (nowSelected) _selectedFiles.Add(file); else _selectedFiles.Remove(file);
            }
        }
        if (_discoveredFiles.Count == 0)
            GUILayout.Label("No .blueprint or .vbuild files found in that folder.", subTextStyle);
        GUILayout.EndScrollView();

        GUILayout.Space(8f);

        // 3. Options
        GUILayout.Label("3. Build Options", headerStyle);
        _levelGround = GUILayout.Toggle(_levelGround, "  Level the ground under every building (chunks must be loaded: stand near the site)");
        _clearTrees = GUILayout.Toggle(_clearTrees, "  Clear natural trees and rocks inside building footprints");
        _replacePrevious = GUILayout.Toggle(_replacePrevious, "  Replace the previous bake of a town with this name (otherwise a second bake is refused)");
        _isStronghold = GUILayout.Toggle(_isStronghold, "  Hostile stronghold: spawns a garrison; kill all of it to liberate the town");
        if (_isStronghold)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Garrison", GUILayout.Width(70f));
            foreach (string f in Factions)
                if (GUILayout.Toggle(_faction == f, f, "Button", GUILayout.Width(90f))) _faction = f;
            GUILayout.EndHorizontal();
        }
        else
        {
            _spawnNPCs = GUILayout.Toggle(_spawnNPCs, "  Spawn friendly Dverger guards (tamed)");
        }

        bool installed = SmellatoryTownBridge.SmellatoryInstalled;
        GUI.enabled = canEdit && !_bake.Running && installed;
        _syncSmellatory = GUILayout.Toggle(_syncSmellatory && installed, installed
            ? "  Register the town as a TerroritySmellatory territory (map outline, welcome banner)"
            : "  TerroritySmellatory territory (not installed)");
        if (_syncSmellatory)
        {
            GUILayout.BeginHorizontal();
            _sanctuary = GUILayout.Toggle(_sanctuary, "  Sanctuary buff");
            _indestructible = GUILayout.Toggle(_indestructible, "  Buildings cannot be damaged");
            GUILayout.EndHorizontal();
        }
        GUI.enabled = canEdit && !_bake.Running;

        GUILayout.Space(8f);

        // 4. Build
        GUILayout.Label("4. Build", headerStyle);
        GUILayout.Label("Pieces are created as normal world objects, a few per frame. The layout (two rows of lots along a street) is chosen by the game; the town builder page's lot drawing is a preview only.", subTextStyle);
        if (GUILayout.Button(_bake.Running ? $"Building... {_bake.Done}/{_bake.Total}" : "Fit and build town", GUILayout.Height(32f)))
        {
            if (StudioAuthority.RequireEdit("Build a town")) StartBake();
        }
        GUI.enabled = wasEnabled;
        if (_bake.Message.Length > 0) GUILayout.Label(_bake.Message, _bake.Running ? statStyle : subTextStyle);
        if (_statusMsg.Length > 0) GUILayout.Label(_statusMsg, subTextStyle);

        GUILayout.Space(8f);

        // 5. Existing towns
        GUILayout.Label($"5. Towns in this world ({TownPopulationEngine.ActiveTowns.Count})", headerStyle);
        DrawTownList(canEdit && !_bake.Running);
        GUILayout.Label(_saver.Pending ? "Unsaved changes (saving shortly)..." : _saver.Status, subTextStyle);

        GUILayout.EndVertical();
    }

    private void Mark(Vector3 p, string source)
    {
        _markedCenter = p;
        _centerMarked = true;
        _statusMsg = $"Marked the town centre at your {source}: ({p.x:F0}, {p.z:F0})";
    }

    private void StartBake()
    {
        if (Plugin.Host == null) return;
        if (!_centerMarked) { _statusMsg = "Mark the town area first. Nothing was built."; return; }
        var req = new BakeRequest
        {
            TownName = string.IsNullOrWhiteSpace(_townName) ? "Frontier Outpost" : _townName.Trim(),
            Center = _markedCenter,
            Radius = _townRadius,
            Files = new List<string>(_selectedFiles),
            Stronghold = _isStronghold,
            StrongholdFaction = _faction,
            SpawnNpcs = _spawnNPCs,
            LevelGround = _levelGround,
            ClearTrees = _clearTrees,
            ReplacePrevious = _replacePrevious,
            Smellatory = _syncSmellatory,
            Sanctuary = _sanctuary,
            Indestructible = _indestructible
        };
        Plugin.Host.StartCoroutine(TownBuilder.BakeRoutine(req, _bake));
    }

    private void DrawTownList(bool enabled)
    {
        bool was = GUI.enabled;
        GUI.enabled = enabled;
        _townScroll = GUILayout.BeginScrollView(_townScroll, GUILayout.Height(Mathf.Min(180f, 30f + TownPopulationEngine.ActiveTowns.Count * 44f)));
        TownState? liberate = null, populate = null, removeRecord = null, removePieces = null;
        foreach (TownState t in TownPopulationEngine.ActiveTowns)
        {
            string state = t.IsHostileStronghold && !t.IsLiberated ? (t.GarrisonSpawned ? "HOSTILE stronghold (garrison alive)" : "hostile stronghold (no garrison yet)") : "liberated / friendly";
            GUILayout.Label($"{t.Name}  ({t.Center.x:F0}, {t.Center.z:F0})  r={t.Radius:F0} m  -  {state}  -  baked pieces: {TownBakeRegistry.PieceCount(t.Name)}", listStyle);
            GUILayout.BeginHorizontal();
            if (t.IsHostileStronghold && !t.IsLiberated && GUILayout.Button("Liberate now", GUILayout.Width(100f))) liberate = t;
            if (GUILayout.Button("Spawn people", GUILayout.Width(100f))) populate = t;
            if (GUILayout.Button("Remove baked pieces", GUILayout.Width(140f))) removePieces = t;
            if (GUILayout.Button("Remove record", GUILayout.Width(110f))) removeRecord = t;
            GUILayout.EndHorizontal();
        }
        if (TownPopulationEngine.ActiveTowns.Count == 0)
            GUILayout.Label("No towns yet.", subTextStyle);
        GUILayout.EndScrollView();
        GUI.enabled = was;

        if (liberate != null && StudioAuthority.RequireEdit("Liberate a town")) { TownPopulationEngine.LiberateSettlement(liberate); _statusMsg = $"'{liberate.Name}' liberated."; }
        if (populate != null && StudioAuthority.RequireEdit("Spawn town people")) { _statusMsg = TownPopulationEngine.PopulateTown(populate); _saver.Touch(); }
        if (removePieces != null && StudioAuthority.RequireEdit("Remove a baked town"))
        {
            var (removed, missed) = TownBakeRegistry.RemoveBake(removePieces.Name);
            _statusMsg = $"Removed {removed} piece(s) of '{removePieces.Name}' ({missed} could not be reached from this machine).";
        }
        if (removeRecord != null && StudioAuthority.RequireEdit("Remove a town record"))
        {
            TownPopulationEngine.ActiveTowns.Remove(removeRecord);
            _saver.Touch();
            _statusMsg = $"Town record '{removeRecord.Name}' removed (its buildings stay).";
        }
    }

    private void ScanDirectory()
    {
        _discoveredFiles.Clear();
        if (Directory.Exists(_blueprintDir))
        {
            try
            {
                foreach (var f in Directory.GetFiles(_blueprintDir, "*.*", SearchOption.AllDirectories))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext == ".blueprint" || ext == ".vbuild") _discoveredFiles.Add(f);
                    if (_discoveredFiles.Count >= 500) break;
                }
            }
            catch (Exception ex) { _statusMsg = "Could not scan the folder: " + ex.Message; }
            _discoveredFiles.Sort(StringComparer.OrdinalIgnoreCase);
            _selectedFiles.RemoveWhere(f => !_discoveredFiles.Contains(f));
            if (_selectedFiles.Count == 0)
            {
                // Pre-select the first few so a quick build works out of the box
                for (int i = 0; i < Mathf.Min(6, _discoveredFiles.Count); i++) _selectedFiles.Add(_discoveredFiles[i]);
            }
        }
    }

    public void DrawSceneGizmos()
    {
        if (_centerMarked)
        {
            SceneOverlayGui.DrawWireCircleXZ(_markedCenter, _townRadius, new Color(1f, 0.6f, 0.2f, 0.8f), 36, 2f);
            SceneOverlayGui.DrawWireSphere(_markedCenter, 3f, Color.yellow, 12, 2f);
            SceneOverlayGui.DrawLabel3D(_markedCenter + Vector3.up * 4f, _townName, new Color(1f, 0.8f, 0.3f));
        }
        foreach (TownState t in TownPopulationEngine.ActiveTowns)
        {
            Vector3 c = TownPopulationEngine.TownCenter(t);
            Color col = t.IsHostileStronghold && !t.IsLiberated ? new Color(1f, 0.25f, 0.25f, 0.8f) : new Color(0.3f, 0.9f, 0.5f, 0.8f);
            SceneOverlayGui.DrawWireCircleXZ(c, t.Radius, col, 36, 2f);
            SceneOverlayGui.DrawLabel3D(c + Vector3.up * 6f, t.Name, col);
        }
    }

    private static void InitStyles()
    {
        headerStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 14,
            fontStyle = FontStyle.Bold,
            normal = { textColor = new Color(0.95f, 0.7f, 0.2f) }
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
            wordWrap = true,
            normal = { textColor = new Color(0.3f, 0.9f, 0.5f) }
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
