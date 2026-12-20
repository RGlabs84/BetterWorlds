using System;
using System.Collections.Generic;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Director.UI;

/// <summary>
/// Studio tab providing in-game geometric shape drawing, enclosed area fills,
/// per-world layer management (bake / exact unbake), world profile controls, the live bridge token and project import.
/// Every action that changes the world requires host / admin rights (StudioAuthority) and a loaded world.
/// </summary>
public class UtilitiesStudioTab : IStudioTab
{
    public string TabTitle => "Utilities & Layers";
    public int TabOrder => 5;

    // Shape drawing in-world
    private static readonly List<Vector3> activePolygon = [];
    private static bool shapeClosed = false;

    // Fill Settings
    private enum FillAction { Elevation, Splatmap, Foliage, TownPad, ClearedField }
    private static FillAction selectedFillAction = FillAction.Elevation;
    private static float targetElevation = 35.0f;
    private static float featherWidth = 8.0f;
    private static float opacity = 1.0f;
    private static GroundPaintType selectedPaintType = GroundPaintType.PavedStone;
    private static string newLayerName = "Terrace Level 1";

    // Project Import & Migration Settings (v11-13)
    private static string importFolderPath = "";
    private static List<string> detectedExports = [];
    private static List<string> detectedBundles = [];
    private static readonly Dictionary<string, string> VersionLabels = new();

    /// <summary>World change: the polygon and the scan results belong to the world that was just left.</summary>
    internal static void ResetState()
    {
        activePolygon.Clear();
        shapeClosed = false;
        detectedExports = [];
        detectedBundles = [];
        VersionLabels.Clear();
        DesignPanel.Reset();
    }

    public void DrawTab(Rect clientArea)
    {
        GUILayout.BeginVertical();

        DrawWorldProfileSection();
        GUILayout.Space(8f);
        DesignPanel.Draw();
        DrawBridgeSection();
        GUILayout.Space(8f);
        DrawAltBiomesSection();
        GUILayout.Space(8f);

        // Layers (and their undo data) are saved with the world on the machine that owns it, so they are host / single-player tools.
        bool canEdit = WorldConfigStore.InWorld && StudioAuthority.CanEditConfig && !WorldConfigStore.IsRemoteClient;
        if (!WorldConfigStore.InWorld)
            GUILayout.Label("<color=#ffaa33>Load a world to draw shapes and bake layers.</color>", GUI.skin.label);
        else if (WorldConfigStore.IsRemoteClient)
            GUILayout.Label("<color=#ffaa33>Read-only: layers belong to the host's world. Ask the host to bake or unbake them.</color>", GUI.skin.label);
        else if (!StudioAuthority.CanEditWorld)
            GUILayout.Label("<color=#ffaa33>Read-only: only the host or a server admin can edit the world.</color>", GUI.skin.label);

        DrawShapeSection(canEdit);
        GUILayout.Space(8f);
        DrawFillSection(canEdit);
        GUILayout.Space(8f);
        DrawLayerSection(canEdit);
        GUILayout.Space(8f);
        DrawImportSection();

        GUILayout.EndVertical();
    }

    // ------------------------------------------------------------------ sections

    private static void DrawWorldProfileSection()
    {
        GUILayout.Label("<b>0. World Profile (per-world configuration)</b>", GUI.skin.label);
        GUILayout.BeginVertical(GUI.skin.box);

        if (WorldConfigStore.ActiveWorldKey == null)
        {
            GUILayout.Label("No world loaded. Editing the global templates in BepInEx/config/BetterWorlds (snapshotted into each NEW world when it is created).", GUI.skin.label);
            GUILayout.Label("<color=#94a3b8>" + TemplateWorldSizeText() + "</color>", GUI.skin.label);
        }
        else
        {
            string kind = WorldConfigStore.IsLegacyWorld ? "Better Continents world (identity profile)"
                : WorldConfigStore.IsRemoteClient ? (DesignMode.CanEdit ? "remote client (server's profile; design mode: your edits go through the server)" : "remote client (server's profile, read-only)")
                : WorldConfigStore.IsNewWorld ? "new world" : "host / single player";
            string lockText = WorldConfigStore.WorldgenLocked
                ? "<color=#55ff55>worldgen frozen</color>"
                : "<color=#ffaa33>worldgen UNLOCKED</color>";
            GUILayout.Label($"Profile: <b>{WorldConfigStore.ActiveWorldKey}</b>  |  {kind}  |  {lockText}", GUI.skin.label);
            // Read only: a world's size is fixed when it is created (world.json, CONTRACT A3.1); nothing in this tab changes it.
            GUILayout.Label("World size: " + WorldSizeControl.Describe(WorldSize.Current).Replace(" layout)", ")"), GUI.skin.label);
            // a size patch that failed, a constant that was not found, a group that threw: the world runs on the game's own numbers somewhere (the log names it)
            IReadOnlyList<string> sizeProblems = WorldSize.Problems;
            if (sizeProblems.Count > 0)
                GUILayout.Label($"<color=#ffaa33>World size: {sizeProblems.Count} part(s) did not switch, so this world runs on the game's own numbers there ({sizeProblems[0]}{(sizeProblems.Count > 1 ? "; see the log for the rest" : "")}).</color>", GUI.skin.label);
            RefreshModuleLines();
            foreach (string line in moduleLines) GUILayout.Label("<color=#cbd5e1>" + line + "</color>", GUI.skin.label);      // "World baked layer: ..." and "Roads: ..." from the modules that have them
            foreach (string line in mapLines) GUILayout.Label("<color=#cbd5e1>" + line + "</color>", GUI.skin.label);         // "forestmap.png 8001 x 8001 ...", "High terrain: ..." (the maps core)
            foreach (string line in groundLines) GUILayout.Label("<color=#94a3b8>" + line + "</color>", GUI.skin.label);      // "Ground paint: 2 source(s) [...]; patch on", "Vegetation clear: ..." (the shared seams)
            string sectors = WorldSectors.Detail;                  // "wide, 2048 x 2048 sectors, 32 MB"; empty for the game's own sectors
            if (sectors.Length > 0) GUILayout.Label("<color=#94a3b8>Sectors: " + sectors + "</color>", GUI.skin.label);

            if (!WorldConfigStore.IsRemoteClient)
            {
                GUI.enabled = !WorldConfigStore.IsLegacyWorld;      // a Better Continents world has no profile to adopt into or reset
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Adopt global templates", GUILayout.Height(24f)))
                    WorldConfigStore.AdoptGlobalTemplatesIntoWorld();
                if (GUILayout.Button("Reset world to vanilla", GUILayout.Height(24f)))
                    WorldConfigStore.ResetWorldToVanilla();
                GUILayout.EndHorizontal();
                GUI.enabled = true;

                bool allow = GUILayout.Toggle(WorldConfigStore.AllowLiveWorldgenEdits,
                    " Allow live worldgen edits this session (unsafe: placed trees, rocks and buildings will not follow terrain changes)");
                if (allow != WorldConfigStore.AllowLiveWorldgenEdits)
                    WorldConfigStore.AllowLiveWorldgenEdits = allow;

                GUILayout.Label("<color=#94a3b8>Adopt REPLACES this world's config files with the global templates (the old ones are kept as .bak); Reset moves them to a backup folder. " +
                                "Both apply the next time the world loads. Neither touches the world's size: it is fixed when the world is created. roads.json, rivers.json and clearmask.clear go only into a NEW world.</color>", GUI.skin.label);
            }
        }

        GUILayout.EndVertical();
    }

    private static float moduleLinesAt = -10f;

    private static void RefreshModuleLines()
    {
        float now = Time.unscaledTime;
        if (now - moduleLinesAt < 1f) return;
        moduleLinesAt = now;
        try { moduleLines = ModuleStatus.Lines(); }
        catch { moduleLines = new List<string>(); }
        mapLines = ModuleStatus.MapLines();
        groundLines = ModuleStatus.GroundLines();
    }

    private static float altLinesAt = -10f;
    private static List<string> altLines = new();
    private static List<string> moduleLines = new();      // "World baked layer: ..." and "Roads: ..." (modules that provide them)
    private static List<string> mapLines = new();
    private static List<string> groundLines = new();

    /// <summary>
    /// "Alt biomes": whether the engine is installed (or why not), its own summary, the four input files with their SHA-256 and whether clients get them, and the hashes of the live grid
    /// (compare them with the server's: a different pair means a different file or engine). Read only; refreshed once a second (hashing runs on a worker).
    /// </summary>
    private static void DrawAltBiomesSection()
    {
        GUILayout.Label("<b>Alt biomes</b>", GUI.skin.label);
        GUILayout.BeginVertical(GUI.skin.box);
        float now = Time.unscaledTime;
        if (now - altLinesAt >= 1f || altLines.Count == 0)
        {
            altLinesAt = now;
            try { altLines = AltBiomeStatus.Lines(); }
            catch (Exception ex) { altLines = new List<string> { "Alt-biome status unavailable: " + ex.Message }; }

        }
        for (int i = 0; i < altLines.Count; i++)
        {
            string line = altLines[i];
            string color = i == 0 ? (AltBiomeStatus.EngineOk ? "#55ff55" : "#ffaa33") : line.Contains("NOT synced") || line.Contains("unreadable") ? "#ff7777" : "#cbd5e1";
            GUILayout.Label($"<color={color}>{line}</color>", GUI.skin.label);
        }
        GUILayout.Label("<color=#94a3b8>Alt biomes come from alt colours in biomemap.png, from altbiomemap.png + altbiomemap.txt, and altbiomes.json controls the game's random placement. " +
                        "They are worldgen files: a new world takes them from the templates, after that they change only in design mode.</color>", GUI.skin.label);
        GUILayout.EndVertical();
    }

    private static float templateSizeAt = -10f;
    private static string templateSizeText = "";

    /// <summary>What a world created now would be (the templates' world.json). Parsed at most once a second: this runs every GUI event.</summary>
    private static string TemplateWorldSizeText()
    {
        float now = Time.unscaledTime;
        if (now - templateSizeAt < 1f && templateSizeText.Length > 0) return templateSizeText;
        templateSizeAt = now;
        try
        {
            string? text = WorldConfigStore.ReadText(WorldConfigStore.WorldSizeFileName);
            if (text == null) templateSizeText = "New worlds: vanilla size (no world.json in the templates). A world's size is fixed when it is created.";
            else
            {
                WorldGeometry g = WorldGeometry.FromJson(text, out string? note);
                templateSizeText = "New worlds: " + WorldSizeControl.Describe(g).Replace(" layout)", ")") + (note != null ? " [" + note + "]" : "") + ". A world's size is fixed when it is created.";
            }
        }
        catch (Exception ex) { templateSizeText = "New worlds: world.json in the templates could not be read (" + ex.Message + ")."; }
        return templateSizeText;
    }

    private static void DrawBridgeSection()
    {
        GUILayout.Label("<b>Live Bridge (web studio connection)</b>", GUI.skin.label);
        GUILayout.BeginVertical(GUI.skin.box);

        if (!LiveBridgeServer.IsEnabled)
        {
            GUILayout.Label("OFF. Set <b>[LiveBridge] Enabled = true</b> in BepInEx/config (com.wubarrk.betterworlds.cfg) and restart to use it.", GUI.skin.label);
        }
        else if (!LiveBridgeServer.IsRunning)
        {
            GUILayout.Label("<color=#ff5555>Enabled but not running</color> (port in use?). See the BepInEx log.", GUI.skin.label);
        }
        else
        {
            GUILayout.Label($"<color=#55ff55>Running</color> on http://127.0.0.1:{LiveBridgeServer.Port}/  (this machine only)", GUI.skin.label);
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Token: <b>{LiveBridgeServer.Token}</b>", GUI.skin.label);
            if (GUILayout.Button("Copy", GUILayout.Width(60f)))
                GUIUtility.systemCopyBuffer = LiveBridgeServer.Token;
            GUILayout.EndHorizontal();
            GUILayout.Label("<color=#94a3b8>Paste the token into the web studio. It changes every time the game starts.</color>", GUI.skin.label);
        }

        GUILayout.EndVertical();
    }

    private void DrawShapeSection(bool canEdit)
    {
        GUILayout.Label("<b>1. Geometric Shape Drawing (Enclosed Boundary)</b>", GUI.skin.label);
        GUILayout.BeginVertical(GUI.skin.box);

        GUILayout.BeginHorizontal();
        string statusText = shapeClosed
            ? $"<color=#55ff55>Closed Shape ({activePolygon.Count} vertices)</color>"
            : $"<color=#ffaa33>Drawing Perimeter ({activePolygon.Count} points)</color>";
        GUILayout.Label($"Status: {statusText}", GUILayout.ExpandWidth(true));

        if (GUILayout.Button(shapeClosed ? "Reopen Shape" : "Close Loop", GUILayout.Width(130f)))
        {
            if (activePolygon.Count >= 3)
            {
                shapeClosed = !shapeClosed;
            }
        }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Add Player Position", GUILayout.Height(26f)))
        {
            if (Player.m_localPlayer != null)
            {
                Vector3 p = Player.m_localPlayer.transform.position;
                activePolygon.Add(new Vector3(Mathf.Round(p.x * 10f) / 10f, p.y, Mathf.Round(p.z * 10f) / 10f));
            }
        }
        if (GUILayout.Button($"Add Point at Crosshair (aim with {WorldBuilderStudio.AimKey})", GUILayout.Height(26f)))
        {
            // Needs the cursor locked (aim mode) to be useful; the button click itself happens with the cursor free, so use the last aim.
            if (StudioRaycast.TryGetCrosshairHit(out Vector3 hit))
                activePolygon.Add(new Vector3(Mathf.Round(hit.x * 10f) / 10f, hit.y, Mathf.Round(hit.z * 10f) / 10f));
            else
                BetterWorldsDirector.Log?.LogInfo("[Utilities] Crosshair is not pointing at terrain.");
        }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Undo Point", GUILayout.Width(100f), GUILayout.Height(26f)))
        {
            if (activePolygon.Count > 0) activePolygon.RemoveAt(activePolygon.Count - 1);
            if (activePolygon.Count < 3) shapeClosed = false;
        }

        if (GUILayout.Button("Clear Points", GUILayout.Width(100f), GUILayout.Height(26f)))
        {
            activePolygon.Clear();
            shapeClosed = false;
        }
        GUILayout.EndHorizontal();

        if (activePolygon.Count > 0)
        {
            GUILayout.Space(4f);
            GUILayout.Label($"Vertices: {activePolygon.Count} pts  |  Est Area: ~{CalculateEstimatedArea():F0} m2", GUILayout.ExpandWidth(true));
        }

        GUILayout.EndVertical();
    }

    private void DrawFillSection(bool canEdit)
    {
        GUILayout.Label("<b>2. Enclosed Area Fill Actions</b>", GUI.skin.label);
        GUILayout.BeginVertical(GUI.skin.box);

        GUILayout.BeginHorizontal();
        GUILayout.Label("Fill Mode:", GUILayout.Width(80f));
        if (GUILayout.Toggle(selectedFillAction == FillAction.Elevation, "Elevation", "Button", GUILayout.Height(24f))) selectedFillAction = FillAction.Elevation;
        if (GUILayout.Toggle(selectedFillAction == FillAction.Splatmap, "Ground paint", "Button", GUILayout.Height(24f))) selectedFillAction = FillAction.Splatmap;
        if (GUILayout.Toggle(selectedFillAction == FillAction.Foliage, "Clear foliage", "Button", GUILayout.Height(24f))) selectedFillAction = FillAction.Foliage;
        if (GUILayout.Toggle(selectedFillAction == FillAction.TownPad, "Town pad", "Button", GUILayout.Height(24f))) selectedFillAction = FillAction.TownPad;
        if (GUILayout.Toggle(selectedFillAction == FillAction.ClearedField, "Cleared field", "Button", GUILayout.Height(24f))) selectedFillAction = FillAction.ClearedField;
        GUILayout.EndHorizontal();

        GUILayout.Label(selectedFillAction switch
        {
            FillAction.Elevation => "<color=#94a3b8>Levels the shape to the target height; the feather is a smooth skirt OUTSIDE the shape.</color>",
            FillAction.Splatmap => "<color=#94a3b8>Paints the ground (keeps lava / mist / snow masks).</color>",
            FillAction.Foliage => "<color=#94a3b8>Removes trees, bushes, logs and rocks that are loaded now. Cannot be undone.</color>",
            FillAction.TownPad => "<color=#94a3b8>Clears foliage, levels to the target height and paves. Terrain and paving can be unbaked; foliage cannot.</color>",
            _ => "<color=#94a3b8>Clears foliage and cultivates the ground. A cleared, cultivated area only - it does not protect against monsters.</color>"
        }, GUI.skin.label);

        GUILayout.Space(4f);

        if (selectedFillAction is FillAction.Elevation or FillAction.TownPad)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Target Height: {targetElevation:F1}m (sea = 30)", GUILayout.Width(190f));
            targetElevation = GUILayout.HorizontalSlider(targetElevation, 0f, 180f);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label($"Feather Skirt: {featherWidth:F1}m", GUILayout.Width(190f));
            featherWidth = GUILayout.HorizontalSlider(featherWidth, 0f, 24f);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label($"Strength: {opacity:P0}", GUILayout.Width(190f));
            opacity = GUILayout.HorizontalSlider(opacity, 0.1f, 1f);
            GUILayout.EndHorizontal();
        }
        else if (selectedFillAction == FillAction.Splatmap)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Surface Texture:", GUILayout.Width(110f));
            if (GUILayout.Toggle(selectedPaintType == GroundPaintType.PavedStone, "Cobblestone", "Button")) selectedPaintType = GroundPaintType.PavedStone;
            if (GUILayout.Toggle(selectedPaintType == GroundPaintType.Dirt, "Dirt Trail", "Button")) selectedPaintType = GroundPaintType.Dirt;
            if (GUILayout.Toggle(selectedPaintType == GroundPaintType.Cultivated, "Cultivated", "Button")) selectedPaintType = GroundPaintType.Cultivated;
            if (GUILayout.Toggle(selectedPaintType == GroundPaintType.Clear, "Natural Reset", "Button")) selectedPaintType = GroundPaintType.Clear;
            GUILayout.EndHorizontal();
        }

        GUILayout.Space(6f);
        GUILayout.BeginHorizontal();
        GUILayout.Label("Layer Name:", GUILayout.Width(80f));
        newLayerName = GUILayout.TextField(newLayerName, 48, GUILayout.Width(220f));

        GUI.enabled = canEdit && activePolygon.Count >= 3;
        if (GUILayout.Button("Execute Fill & Add Layer", GUILayout.Height(26f)))
        {
            ExecuteFillAndAddLayer();
        }
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        GUILayout.EndVertical();
    }

    private void DrawLayerSection(bool canEdit)
    {
        GUILayout.Label("<b>3. Bake / Unbake (layers of THIS world)</b>", GUI.skin.label);
        GUILayout.BeginVertical(GUI.skin.box);

        var layers = WorldLayerManager.AllLayers;
        if (layers.Count == 0)
        {
            GUILayout.Label("No layers in this world yet. Draw a shape above and run a fill.", GUI.skin.label);
        }
        else
        {
            string? removeId = null;
            for (int i = 0; i < layers.Count; i++)
            {
                var layer = layers[i];
                GUILayout.BeginHorizontal(GUI.skin.box);

                GUI.enabled = canEdit;
                if (GUILayout.Button("^", GUILayout.Width(24f), GUILayout.Height(22f))) WorldLayerManager.MoveLayerUp(layer.Id);
                if (GUILayout.Button("v", GUILayout.Width(24f), GUILayout.Height(22f))) WorldLayerManager.MoveLayerDown(layer.Id);

                bool enabled = GUILayout.Toggle(layer.IsEnabled, "", GUILayout.Width(20f));
                if (enabled != layer.IsEnabled) WorldLayerManager.ToggleLayer(layer.Id, enabled);
                GUI.enabled = true;

                string typeIcon = layer.Type switch
                {
                    LayerType.ShapeElevation => "Elevation",
                    LayerType.SplatmapPaint => "Ground paint",
                    LayerType.FoliageClearing => "Foliage clear",
                    LayerType.BakedTown => "Town pad",
                    LayerType.TerritoryZone => "Cleared field",
                    LayerType.WaterVolume => "Basin",
                    _ => "Layer"
                };

                GUILayout.Label($"<b>{layer.Name}</b> <color=#94a3b8>({typeIcon})</color>", GUILayout.Width(190f));

                string status = WorldLayerManager.DescribeStatus(layer);
                string color = !layer.IsBaked ? "#ffaa33" : (layer.PendingUnbake ? "#ff8855" : "#55ff55");
                GUILayout.Label($"<color={color}>[{status}]</color>", GUILayout.Width(140f));

                GUI.enabled = canEdit;
                if (!layer.IsBaked)
                {
                    if (GUILayout.Button("Bake", GUILayout.Width(60f)))
                        WorldLayerManager.BakeLayer(layer.Id);
                }
                else if (WorldLayerManager.CanUnbake(layer))
                {
                    if (GUILayout.Button("<color=#ff5555>Unbake</color>", GUILayout.Width(65f)))
                        WorldLayerManager.UnbakeLayer(layer.Id);
                }
                else
                {
                    GUILayout.Label("<color=#94a3b8>(permanent)</color>", GUILayout.Width(65f));
                }

                if (GUILayout.Button(layer.IsBaked ? "Forget" : "X", GUILayout.Width(layer.IsBaked ? 52f : 24f)))
                    removeId = layer.Id;
                GUI.enabled = true;

                GUILayout.EndHorizontal();
            }
            // removed after the loop so every BeginHorizontal above has its EndHorizontal
            if (removeId != null) WorldLayerManager.RemoveLayer(removeId, restoreTerrain: false);
        }

        GUILayout.Space(6f);
        GUILayout.BeginHorizontal();
        GUI.enabled = canEdit;
        if (GUILayout.Button("Bake All Layers", GUILayout.Height(26f)))
            WorldLayerManager.BakeAll();
        if (GUILayout.Button("Unbake All (restore what layers changed)", GUILayout.Height(26f)))
            WorldLayerManager.UnbakeAll();
        if (GUILayout.Button("Save", GUILayout.Width(60f), GUILayout.Height(26f)))
            WorldLayerManager.SaveLayers();
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        GUILayout.Label("<color=#94a3b8>Unbake restores exactly what the layer changed (terrain you edited afterwards is kept). Removed vegetation never comes back. 'Forget' removes the layer entry but keeps its terrain edits.</color>", GUI.skin.label);
        if (!string.IsNullOrEmpty(WorldLayerManager.StatusMessage))
            GUILayout.Label(WorldLayerManager.StatusMessage, GUI.skin.label);

        GUILayout.EndVertical();
    }

    private void DrawImportSection()
    {
        GUILayout.Label("<b>4. Import project / studio bundle</b>", GUI.skin.label);
        GUILayout.BeginVertical(GUI.skin.box);

        string verTag = ProjectImporter.HasActiveProject ? $"v{(int)ProjectImporter.ActiveProjectVersion}" : "None";
        GUILayout.Label($"Last import: <b>{ProjectImporter.ActiveProjectName}</b> ({verTag})", GUI.skin.label);

        GUILayout.BeginHorizontal();
        GUILayout.Label("Folder or bundle file:", GUILayout.Width(130f));
        importFolderPath = GUILayout.TextField(importFolderPath, GUILayout.ExpandWidth(true));
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Scan for projects and bundles", GUILayout.Height(24f)))
        {
            detectedExports = ProjectImporter.DetectAvailableProjectFolders();
            detectedBundles = ProjectImporter.DetectAvailableBundles();
            VersionLabels.Clear();
            foreach (var p in detectedExports) VersionLabels[p] = "v" + (int)ProjectImporter.DetectProjectVersion(p);
            if (string.IsNullOrEmpty(importFolderPath))
            {
                if (detectedBundles.Count > 0) importFolderPath = detectedBundles[0];
                else if (detectedExports.Count > 0) importFolderPath = detectedExports[0];
            }
        }

        GUI.enabled = !string.IsNullOrEmpty(importFolderPath);
        if (GUILayout.Button("Import", GUILayout.Width(120f), GUILayout.Height(24f)))
            ProjectImporter.ImportProject(importFolderPath, true);
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        DrawFoundList("Studio bundles:", detectedBundles, null);
        DrawFoundList("Project folders:", detectedExports, VersionLabels);

        if (!string.IsNullOrEmpty(ProjectImporter.LastReport))
            GUILayout.Label(ProjectImporter.LastReport, GUI.skin.label);

        GUILayout.EndVertical();
    }

    private static void DrawFoundList(string title, List<string> items, Dictionary<string, string>? labels)
    {
        if (items.Count == 0) return;
        GUILayout.Space(4f);
        GUILayout.Label($"<color=#94a3b8>{title}</color>", GUI.skin.label);
        for (int i = 0; i < Math.Min(items.Count, 5); i++)
        {
            string path = items[i];
            string tag = labels != null && labels.TryGetValue(path, out var l) ? $" <color=#55ff55>[{l}]</color>" : "";
            GUILayout.BeginHorizontal();
            GUILayout.Label($"- {System.IO.Path.GetFileName(path)}{tag}", GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Select", GUILayout.Width(60f))) importFolderPath = path;
            GUILayout.EndHorizontal();
        }
        if (items.Count > 5) GUILayout.Label($"<color=#94a3b8>... and {items.Count - 5} more (type the path above)</color>", GUI.skin.label);
    }

    // ------------------------------------------------------------------ actions

    private void ExecuteFillAndAddLayer()
    {
        if (activePolygon.Count < 3) return;
        if (!WorldConfigStore.InWorld || !StudioAuthority.RequireEdit("Shape fill")) return;

        LayerType type = selectedFillAction switch
        {
            FillAction.Elevation => LayerType.ShapeElevation,
            FillAction.Splatmap => LayerType.SplatmapPaint,
            FillAction.Foliage => LayerType.FoliageClearing,
            FillAction.TownPad => LayerType.BakedTown,
            FillAction.ClearedField => LayerType.TerritoryZone,
            _ => LayerType.ShapeElevation
        };

        var layer = WorldLayerManager.AddLayer(newLayerName, type, activePolygon, targetElevation, selectedPaintType);
        layer.FeatherWidth = featherWidth;
        layer.Opacity = opacity;

        // Auto-bake immediately upon execution
        WorldLayerManager.BakeLayer(layer.Id);

        newLayerName = $"{type} Layer {WorldLayerManager.AllLayers.Count + 1}";
    }

    private float CalculateEstimatedArea()
    {
        if (activePolygon.Count < 3) return 0f;
        float area = 0f;
        int j = activePolygon.Count - 1;
        for (int i = 0; i < activePolygon.Count; i++)
        {
            area += (activePolygon[j].x + activePolygon[i].x) * (activePolygon[j].z - activePolygon[i].z);
            j = i;
        }
        return Mathf.Abs(area * 0.5f);
    }

    public void DrawSceneGizmos()
    {
        if (activePolygon.Count == 0) return;

        Color lineColor = shapeClosed ? WorldPalette.Selection.Line : WorldPalette.Rivers.PointNormal;
        Color pointColor = WorldPalette.Selection.Point;

        for (int i = 0; i < activePolygon.Count; i++)
        {
            Vector3 p1 = activePolygon[i];
            Vector3 p2 = (i + 1 < activePolygon.Count) ? activePolygon[i + 1] : (shapeClosed ? activePolygon[0] : p1);

            SceneOverlayGui.DrawWorldLine(p1, p2, lineColor, 2.5f);
            SceneOverlayGui.DrawWorldWireSphere(p1, 1.5f, pointColor, 10);
        }
    }
}
