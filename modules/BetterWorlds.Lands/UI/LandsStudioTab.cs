using System;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.AltBiomes;
using BetterWorlds.Director.Core.Ewd;
using BetterWorlds.Director.UI;
using BetterWorlds.Lands.Core;
using UnityEngine;

namespace BetterWorlds.Lands.UI;

/// <summary>
/// WorldBuilder Studio tab for BetterLands: elevation profile (persisted per world in lands.json), imported-map status and the sculpt brush.
/// </summary>
public class LandsStudioTab : IStudioTab
{
    public string TabTitle => "Lands & Heights";
    public int TabOrder => 10;

    private static GUIStyle? sectionHeader;
    private static GUIStyle? subTextStyle;
    private static GUIStyle? activeButtonStyle;

    private string status = "";
    private float statusTime = -100f;

    private void SetStatus(string text)
    {
        status = text;
        statusTime = Time.unscaledTime;
        BetterWorldsDirector.Log?.LogInfo("[BetterLands] " + text);
        try
        {
            if (Player.m_localPlayer != null) Player.m_localPlayer.Message(MessageHud.MessageType.Center, text);
        }
        catch
        {
            // on-screen message is best effort
        }
    }

    private float nextSaveAttemptAt;
    private float saveBackoff = SaveBackoffStart;
    private float lastSeenEdit = -1f;
    private bool saveFailureLogged;
    private const float SaveBackoffStart = 2f, SaveBackoffMax = 60f;

    /// <summary>
    /// Called every frame by the plugin: autosaves the menu template shortly after the last slider move. A failed write (read-only folder,
    /// full disk, antivirus lock) is retried with a growing delay (2 s, 4 s ... 60 s) instead of every frame, and logged once; a new
    /// slider move starts again from the short delay.
    /// </summary>
    private float nextDesignApplyAt;

    internal void Tick()
    {
        // Design mode: slider moves and presets reach the live world shortly after you stop touching them (the zones then regenerate on the new ground).
        if (WorldConfigStore.InWorld && HeightmapAdjuster.Dirty && LandsDesign.CanEditNow(out _))
        {
            float t = Time.unscaledTime;
            if (t - HeightmapAdjuster.LastEditTime > 0.6f && t >= nextDesignApplyAt && !Input.GetMouseButton(0))
            {
                var module = BetterLandsModule.Instance;
                bool ok = false;
                string message = "";
                if (module != null) ok = module.ApplyWorkingProfileToWorld(out message);
                nextDesignApplyAt = t + (ok ? 1f : 5f);
                if (ok) { status = message; statusTime = t; }
            }
        }

        if (WorldConfigStore.InWorld || WorldConfigStore.IsRemoteClient) return;
        if (!HeightmapAdjuster.Dirty)
        {
            saveBackoff = SaveBackoffStart;
            saveFailureLogged = false;
            return;
        }

        float now = Time.unscaledTime;
        if (HeightmapAdjuster.LastEditTime != lastSeenEdit)
        {
            lastSeenEdit = HeightmapAdjuster.LastEditTime;
            nextSaveAttemptAt = 0f;
            saveBackoff = SaveBackoffStart;
        }
        if (now - HeightmapAdjuster.LastEditTime <= 0.75f || now < nextSaveAttemptAt) return;

        if (SaveProfile(toGlobalTemplate: true))
        {
            status = "Template saved: new worlds will start with this profile.";
            saveBackoff = SaveBackoffStart;
            saveFailureLogged = false;
            return;
        }

        nextSaveAttemptAt = now + saveBackoff;
        saveBackoff = Math.Min(saveBackoff * 2f, SaveBackoffMax);
        status = "Could not save the template; retrying.";
        statusTime = now;
        if (!saveFailureLogged)
        {
            saveFailureLogged = true;
            BetterWorldsDirector.Log?.LogWarning("[BetterLands] Could not write the lands.json template (see the earlier log lines); retrying with a growing delay.");
        }
    }

    private static bool SaveProfile(bool toGlobalTemplate)
    {
        string json = BetterJson.ToJson(HeightmapAdjuster.WorkingProfile.ToDto(), true);
        bool ok = toGlobalTemplate && WorldConfigStore.InWorld
            ? WorldConfigStore.WriteGlobalText(LandsLoader.ProfileFile, json)
            : WorldConfigStore.WriteText(LandsLoader.ProfileFile, json);
        if (ok) HeightmapAdjuster.MarkSaved();
        return ok;
    }

    public void DrawTab(Rect clientArea)
    {
        InitStyles();
        GUILayout.BeginVertical();

        bool inWorld = WorldConfigStore.InWorld;
        bool remote = WorldConfigStore.IsRemoteClient;
        bool locked = WorldConfigStore.WorldgenLocked;
        var state = LandsRuntime.State;
        // A remote client only reads the server's profile - unless it is an admin in design mode, whose edits the Director uploads to the server.
        bool remoteReadOnly = remote && !LandsDesign.CanEditNow(out _);

        // Better Continents v11/v12 world: BC10 owns its terrain, BetterLands does nothing here (and offers nothing to edit).
        if (state.LegacyWorld)
        {
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label("<b>Better Continents world</b>", sectionHeader);
            GUILayout.Label("<color=#ffaa33>" + LandsDesign.LegacyText + "</color>", subTextStyle);
            GUILayout.EndVertical();
            GUILayout.EndVertical();
            return;
        }

        DrawDesignBanner(inWorld, remote);

        // ------------------------------------------------------------ world profile status
        GUILayout.BeginVertical(GUI.skin.box);
        GUILayout.Label("<b>World elevation profile</b>", sectionHeader);
        if (!inWorld)
        {
            GUILayout.Label("No world is loaded. The sliders below edit the <b>template</b> (BepInEx/config/BetterWorlds/lands.json). Every NEW world copies it once when it is created and then keeps its own profile forever.", subTextStyle);
        }
        else if (remoteReadOnly)
        {
            GUILayout.Label($"This world's terrain comes from the <b>server</b> (profile: {state.Profile.Preset}). The sliders are a read-only preview here.", subTextStyle);
        }
        else if (remote)
        {
            GUILayout.Label($"World <b>{WorldConfigStore.ActiveWorldKey}</b> on a server: you are an admin and design mode is on, so your changes are uploaded to the server, which applies them and sends them to everyone.", subTextStyle);
        }
        else
        {
            string lockText = LandsDesign.DesignActive ? "<color=#7CFC9A>open for design mode</color>"
                : locked ? "<color=#55ff55>frozen</color>" : "<color=#ffaa33>UNLOCKED (live edits allowed)</color>";
            GUILayout.Label($"World <b>{WorldConfigStore.ActiveWorldKey}</b>: profile <b>{state.Profile.Preset}</b>, terrain {lockText}.", subTextStyle);
            GUILayout.Label("This world's profile is saved with the world (lands.json in its profile folder), so it comes back identical every time you load it. Changing the sliders below only changes the preview and the template for new worlds, unless you unlock live edits (F7 > Utilities) and press 'Apply to this world'.", subTextStyle);
        }
        if (state.LegacyMode) GUILayout.Label("<color=#ffaa33>BC Legacy mode was on when this world loaded: BetterLands is inactive for this session.</color>", subTextStyle);
        GUILayout.Label("<color=#94a3b8>" + BetterLandsModule.PatchStatus + "</color>", subTextStyle);
        GUILayout.EndVertical();

        GUILayout.Space(6f);

        // ------------------------------------------------------------ presets
        GUILayout.Label("1. Elevation Presets", sectionHeader);
        GUILayout.BeginHorizontal();
        DrawPresetButton("Archipelago", HeightmapAdjuster.HeightPreset.BalancedArchipelago, remoteReadOnly);
        DrawPresetButton("Highlands", HeightmapAdjuster.HeightPreset.AlpineHighlands, remoteReadOnly);
        DrawPresetButton("Lowlands", HeightmapAdjuster.HeightPreset.GentleLowlands, remoteReadOnly);
        DrawPresetButton("Deep Fjords", HeightmapAdjuster.HeightPreset.DeepFjords, remoteReadOnly);
        DrawPresetButton("Massive Peaks", HeightmapAdjuster.HeightPreset.ExtremeMountains, remoteReadOnly);
        GUILayout.EndHorizontal();

        GUILayout.Space(8f);

        // ------------------------------------------------------------ preview
        GUILayout.Label("2. Cross-Section Preview", sectionHeader);
        GUILayout.Label("The curve is a synthetic island. Blue = sea level (30 m), green = lowland, gray = alpine, white = snow. Peaks are scaled most; the sea floor at most 2x.", subTextStyle);
        var previewTex = HeightmapAdjuster.GetPreviewTexture();
        Rect previewRect = GUILayoutUtility.GetRect(256f, 54f, GUILayout.ExpandWidth(true));
        GUI.DrawTexture(previewRect, previewTex, ScaleMode.StretchToFill);

        GUILayout.Space(8f);

        // ------------------------------------------------------------ sliders
        GUILayout.Label("3. Profile Sliders", sectionHeader);
        float sea = HeightmapAdjuster.SeaLevelOffset, mult = HeightmapAdjuster.HeightMultiplier,
              shift = HeightmapAdjuster.BaseElevationShift, boost = HeightmapAdjuster.MountainBoost;
        bool changed = false;

        GUI.enabled = !remoteReadOnly;
        changed |= DrawSlider($"Sea Level Offset: {sea:F1}m", ref sea, HeightmapAdjuster.SeaMin, HeightmapAdjuster.SeaMax, 0.1f);
        changed |= DrawSlider($"Height Scale: {mult:F2}x", ref mult, HeightmapAdjuster.MultMin, HeightmapAdjuster.MultMax, 0.02f);
        changed |= DrawSlider($"Base Elevation Shift: {shift:F1}m", ref shift, HeightmapAdjuster.ShiftMin, HeightmapAdjuster.ShiftMax, 0.5f);
        changed |= DrawSlider($"Mountain Peak Boost: {boost:F2}x", ref boost, HeightmapAdjuster.BoostMin, HeightmapAdjuster.BoostMax, 0.05f);
        GUI.enabled = true;
        if (changed) HeightmapAdjuster.SetCustom(sea, mult, shift, boost);

        GUILayout.Space(4f);
        DrawProfileActions(inWorld, remoteReadOnly, locked);

        GUILayout.Space(8f);

        // ------------------------------------------------------------ imported maps
        GUILayout.Label("4. Imported maps", sectionHeader);
        GUILayout.Label(LandsLoader.LastReport.ToString(), subTextStyle);
        // Better Continents' terrain keys of heightmap.cfg (CONTRACT-BC format 5): whether this world applies them, and what they do here. Edited in the Studio (World settings), not here.
        if (inWorld && LandsRuntime.State.Heights != null)
            GUILayout.Label("<color=#94a3b8>" + BetterWorlds.Director.Core.Maps.BcTerrainKeys.Current.Describe() + (BetterLandsModule.BcStatus.Length > 0 ? ". " + BetterLandsModule.BcStatus : "") + "</color>", subTextStyle);
        foreach (string problem in LandsLoader.LastReport.AltProblems)
            GUILayout.Label("<color=#ff7777><b>Alt biomes:</b> " + problem + "</color>", subTextStyle);
        LandsEwd? ewdNow = LandsRuntime.State.Ewd;
        if (ewdNow != null)
        {
            bool unresolved = ewdNow.Resolution.Unresolved.Count > 0;
            GUILayout.Label((unresolved ? "<color=#ffaa33>" : "") + "<b>Expand World Data</b> (" + (EwdBiomes.Installed ? $"detected, {EwdNames().Count} biome(s) of its own" : "NOT installed") + "): this map: " + ewdNow.Describe() + (unresolved ? "</color>" : ""), subTextStyle);
        }
        else if (EwdBiomes.Installed)
            GUILayout.Label($"<b>Expand World Data</b> (detected, {EwdNames().Count} biome(s) of its own): this biome map paints none of them; black pixels let it decide.", subTextStyle);
        GUILayout.Label("heightmap.png (16-bit grayscale) + heightmap.cfg and biomemap.png (Better Continents colours) are read from this world's profile folder. They are frozen with the world. " +
                        "Alt biomes are planted from the alt colours of biomemap.png and from altbiomemap.png with altbiomemap.txt (what each colour plants); altbiomes.json steers the game's random alt biomes. " +
                        "Expand World Data biomes are painted in the colours biomemap_names.json lists, by name; black lets Expand World Data (or the game) decide.", subTextStyle);

        GUILayout.Space(10f);

        // ------------------------------------------------------------ brushes
        DrawBrush();
        GUILayout.Space(10f);
        DrawWorldBrush();
        GUILayout.Space(10f);
        DrawBiomeBrush();

        if (!string.IsNullOrEmpty(status) && Time.unscaledTime - statusTime < 20f)
            GUILayout.Label("<color=#ffe08a>" + status + "</color>", subTextStyle);

        GUILayout.EndVertical();
    }

    private void DrawProfileActions(bool inWorld, bool remote, bool locked)
    {
        if (remote)
        {
            GUILayout.Label("<i>The server's profile is authoritative on this connection.</i>", subTextStyle);
            return;
        }

        if (!inWorld)
        {
            GUILayout.Label(HeightmapAdjuster.Dirty
                ? "<i>Template: saving...</i>"
                : "<i>Template saved. The next new world will use these values.</i>", subTextStyle);
            return;
        }

        if (LandsDesign.DesignActive && LandsDesign.CanEditNow(out _))
        {
            GUILayout.Label("<color=#7CFC9A><i>Design mode: sliders and presets are applied to this world a moment after you stop moving them, and the whole world's zones regenerate on the new ground.</i></color>", subTextStyle);
        }

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Save as template for new worlds", GUILayout.Height(26f)))
        {
            if (SaveProfile(toGlobalTemplate: true)) SetStatus("Saved as the template for new worlds. This world is unchanged.");
            else SetStatus("Could not save the template (see the log).");
        }

        GUI.enabled = !locked;
        if (GUILayout.Button(locked ? "Apply to this world (locked)" : "Apply to this world now", GUILayout.Height(26f)))
        {
            var module = BetterLandsModule.Instance;
            if (module != null)
            {
                module.ApplyWorkingProfileToWorld(out string message);
                SetStatus(message);
            }
        }
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        GUILayout.Label(locked
            ? "<i>To change this world's terrain: F7 > Utilities > allow live worldgen edits. Trees, rocks, buildings and locations that already exist will not follow the new ground.</i>"
            : "<color=#ffcc00><i>Live edits are unlocked: applying the profile reshapes the ground but NOT the trees, rocks, buildings and locations that already exist.</i></color>", subTextStyle);
    }

    private void DrawBrush()
    {
        GUILayout.Label("5. Local touch-up sculptor (this zone only, like a hoe)", sectionHeader);
        GUILayout.Label($"Sculpts the ground at your crosshair while you hold [{StudioHotkeys.Label(SculptBrush.SculptKey)}]. Edits are stored in the zone like hoe work (persistent, shared with other players) - they are NOT part of the world's terrain and work with design mode off. " +
                        "Up to 8 m from the generated ground without BetterWorlds tools; use the world brush below to reshape the world itself. Host/admin only.", subTextStyle);

        bool wasActive = SculptBrush.Active;
        SculptBrush.Active = GUILayout.Toggle(SculptBrush.Active, $"  Enable local sculpt brush (hold [{StudioHotkeys.Label(SculptBrush.SculptKey)}] while aiming at the ground)");
        GUILayout.Label("<color=#94a3b8>" + LandsKeys.Hint(SculptBrush.SculptKey, LandsKeys.SculptId) + " Key: [Studio] LocalSculptKey in the Lands config.</color>", subTextStyle);
        if (SculptBrush.Active && !wasActive) { WorldBrush.Active = false; BiomeBrush.Active = false; }
        if (!SculptBrush.Active) return;

        GUILayout.BeginHorizontal();
        DrawBrushModeButton("Raise", SculptBrush.Mode.Raise);
        DrawBrushModeButton("Lower", SculptBrush.Mode.Lower);
        DrawBrushModeButton("Level", SculptBrush.Mode.Level);
        DrawBrushModeButton("Smooth", SculptBrush.Mode.Smooth);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Brush Radius: {SculptBrush.Radius:F0}m", GUILayout.Width(180f));
        SculptBrush.Radius = GUILayout.HorizontalSlider(SculptBrush.Radius, 4f, 64f);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Strength: {SculptBrush.Strength:F1} m/s", GUILayout.Width(180f));
        SculptBrush.Strength = GUILayout.HorizontalSlider(SculptBrush.Strength, 0.5f, 20f);
        GUILayout.EndHorizontal();

        if (SculptBrush.CurrentMode == SculptBrush.Mode.Level)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Target Height: {SculptBrush.TargetLevelHeight:F1}m", GUILayout.Width(180f));
            SculptBrush.TargetLevelHeight = GUILayout.HorizontalSlider(SculptBrush.TargetLevelHeight, 0f, 300f);
            if (GUILayout.Button("Use aimed height", GUILayout.Width(130f)))
            {
                if (SculptBrush.HasHitPoint) SculptBrush.TargetLevelHeight = SculptBrush.LastHitPoint.y;
                else if (Player.m_localPlayer != null) SculptBrush.TargetLevelHeight = Player.m_localPlayer.transform.position.y;
            }
            GUILayout.EndHorizontal();
        }

        if (GUILayout.Button("Sculpt one step at the aimed point", GUILayout.Height(24f)))
            SculptBrush.ApplyStep(0.5f);
    }

    // ------------------------------------------------------------------ design mode

    private void DrawDesignBanner(bool inWorld, bool remote)
    {
        if (!inWorld) return;
        GUILayout.BeginVertical(GUI.skin.box);
        if (LandsDesign.DesignActive)
        {
            GUILayout.Label("<color=#7CFC9A><b>DESIGN MODE IS ON</b></color>", sectionHeader);
            GUILayout.Label("Changes regenerate the affected zones: natural trees, rocks and locations are re-spawned on the new ground. Zones with player builds (pieces, wards, beds, portals, tombstones) are protected and skipped. " +
                            (remote ? "You are connected to a server: the host's edits arrive here live." : "Everyone connected receives each change and rebuilds their terrain."), subTextStyle);

            WorldRect? pendingTerrain = WorldBrush.PendingArea;
            WorldRect? pendingBiome = BiomeBrush.PendingArea;
            bool pending = WorldBrush.HasPending || BiomeBrush.HasPending;
            if (pending)
            {
                WorldRect? area = WorldRect.Union(pendingTerrain, pendingBiome);
                GUILayout.Label($"<color=#ffe08a>Waiting to be sent: {LandsDesign.Describe(area)}.</color>", subTextStyle);
            }
            else if (HeightmapAdjuster.Dirty)
            {
                GUILayout.Label($"<color=#ffe08a>Slider change will be sent in a moment: {LandsDesign.Describe(null)}.</color>", subTextStyle);
            }
            if (LandsDesign.LastNotifyText.Length > 0 && Time.unscaledTime - LandsDesign.LastNotifyTime < 120f)
                GUILayout.Label("<color=#94a3b8>" + LandsDesign.LastNotifyText + "</color>", subTextStyle);
            if (LandsDesign.LastAppliedText.Length > 0)
                GUILayout.Label("<color=#94a3b8>Last pipeline run: " + LandsDesign.LastAppliedText + "</color>", subTextStyle);
            if (LandsDesign.LastRegenText.Length > 0)
            {
                GUILayout.Label("<color=#94a3b8>Zones: " + LandsDesign.LastRegenText + "</color>", subTextStyle);
                int shown = 0;
                foreach (string skipped in LandsDesign.LastSkipped)
                {
                    if (shown++ >= 6) { GUILayout.Label($"<color=#ffaa33>... and {LandsDesign.LastSkipped.Count - 6} more protected zone(s) skipped</color>", subTextStyle); break; }
                    GUILayout.Label("<color=#ffaa33>protected, skipped: " + skipped + "</color>", subTextStyle);
                }
            }
            if (BiomeGridRebuilder.Notice.Length > 0)
                GUILayout.Label("<color=#ffe08a>" + BiomeGridRebuilder.Notice + "</color>", subTextStyle);
            else if (BiomeGridRebuilder.IsBusy)
                GUILayout.Label($"<color=#94a3b8>Rebuilding the biome grid: {(int)(BiomeGridRebuilder.Progress * 100f)}%</color>", subTextStyle);
        }
        else
        {
            GUILayout.Label("Design mode is <b>off</b> for this world: terrain files stay frozen and the world-level brushes below are disabled. (F7 > Utilities turns it on for worlds you are designing.)", subTextStyle);
        }
        GUILayout.EndVertical();
        GUILayout.Space(6f);
    }

    // ------------------------------------------------------------------ world-level terrain brush

    private void DrawWorldBrush()
    {
        GUILayout.Label("6. World terrain brush (design mode)", sectionHeader);
        GUILayout.Label("Reshapes the generated WORLD, not just this zone: raise, lower, flatten or smooth the terrain at your crosshair. " +
                        $"Every stroke is stored in {WorldBrush.TargetFile}, an edit layer added on top of the final ground, so it works the same on a procedural world and on top of an imported heightmap" +
                        (LandsRuntime.State.Heights != null ? " (this world has one: heightmap.png is never changed by brushing; the web studio can bake the layer into it)" : "") + ". " +
                        "When you let go the affected zones regenerate on the new ground and the file is sent to every connected player. Different from the local touch-up sculptor above.", subTextStyle);

        bool can = LandsDesign.CanEditNow(out string reason);
        GUI.enabled = can;
        bool was = WorldBrush.Active;
        WorldBrush.Active = GUILayout.Toggle(WorldBrush.Active && can, $"  Enable world terrain brush (hold [{StudioHotkeys.Label(WorldBrush.Key)}] while aiming)");
        GUI.enabled = true;
        if (WorldBrush.Active && !was) { SculptBrush.Active = false; BiomeBrush.Active = false; }
        if (!can)
        {
            GUILayout.Label("<color=#ffaa33>" + reason + "</color>", subTextStyle);
            return;
        }
        if (!WorldBrush.Active) return;
        GUILayout.Label("<color=#94a3b8>" + LandsKeys.Hint(WorldBrush.Key, LandsKeys.WorldTerrainId) + " Key: [Studio] WorldTerrainBrushKey in the Lands config.</color>", subTextStyle);

        GUILayout.BeginHorizontal();
        DrawModeButton("Raise", WorldBrushMode.Raise);
        DrawModeButton("Lower", WorldBrushMode.Lower);
        DrawModeButton("Flatten", WorldBrushMode.Level);
        DrawModeButton("Smooth", WorldBrushMode.Smooth);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Brush Radius: {WorldBrush.Radius:F0}m", GUILayout.Width(180f));
        WorldBrush.Radius = GUILayout.HorizontalSlider(WorldBrush.Radius, WorldBrush.MinRadius, WorldBrush.MaxRadius);
        GUILayout.EndHorizontal();
        float worldRadiusUsed = WorldBrush.EffectiveRadius();
        if (worldRadiusUsed > WorldBrush.Radius + 0.5f)
            GUILayout.Label($"<color=#94a3b8>One pixel of terrain_delta.png is {WorldBrush.PixelPitch(LandsRuntime.State):F1} m on this world, so a stroke edits a radius of at least {worldRadiusUsed:F0} m.</color>", subTextStyle);
        GUILayout.BeginHorizontal();
        GUILayout.Label($"Strength: {WorldBrush.Strength:F1} m/s", GUILayout.Width(180f));
        WorldBrush.Strength = GUILayout.HorizontalSlider(WorldBrush.Strength, 0.5f, 30f);
        GUILayout.EndHorizontal();

        if (WorldBrush.Mode == WorldBrushMode.Level)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Flatten to: {WorldBrush.TargetLevel:F1}m", GUILayout.Width(180f));
            WorldBrush.TargetLevel = GUILayout.HorizontalSlider(WorldBrush.TargetLevel, 0f, 300f);
            if (GUILayout.Button("Use aimed height", GUILayout.Width(130f)))
            {
                if (WorldBrush.HasHit) WorldBrush.TargetLevel = WorldBrush.LastHit.y;
                else if (Player.m_localPlayer != null) WorldBrush.TargetLevel = Player.m_localPlayer.transform.position.y;
            }
            GUILayout.EndHorizontal();
        }

        if (GUILayout.Button("Apply one step at the aimed point", GUILayout.Height(24f))) WorldBrush.ApplyStep(0.5f);

        if (WorldBrush.HasPending)
            GUILayout.Label($"<color=#ffe08a>Not sent yet: {LandsDesign.Describe(WorldBrush.PendingArea)}. It is sent when you stop painting.</color>", subTextStyle);
        else if (WorldBrush.LastSaved.Length > 0)
            GUILayout.Label("<color=#94a3b8>" + WorldBrush.LastSaved + "</color>", subTextStyle);
        if (WorldBrush.LastError.Length > 0) GUILayout.Label("<color=#ff7777>" + WorldBrush.LastError + "</color>", subTextStyle);
        if (WorldBrush.Status.Length > 0) GUILayout.Label("<color=#ffe08a>" + WorldBrush.Status + "</color>", subTextStyle);
        if (WorldBrush.PreviewNote.Length > 0) GUILayout.Label("<color=#94a3b8>" + WorldBrush.PreviewNote + "</color>", subTextStyle);
    }

    private static void DrawModeButton(string label, WorldBrushMode mode)
    {
        bool isActive = WorldBrush.Mode == mode;
        if (GUILayout.Button(label, isActive ? activeButtonStyle : GUI.skin.button)) WorldBrush.Mode = mode;
    }

    // ------------------------------------------------------------------ biome brush

    private static readonly BiomeMapData.Id[] PaintableBiomes =
    {
        BiomeMapData.Id.Meadows, BiomeMapData.Id.BlackForest, BiomeMapData.Id.Swamp, BiomeMapData.Id.Mountain, BiomeMapData.Id.Plains,
        BiomeMapData.Id.Mistlands, BiomeMapData.Id.AshLands, BiomeMapData.Id.DeepNorth, BiomeMapData.Id.Ocean, BiomeMapData.Id.None
    };

    private void DrawBiomeBrush()
    {
        GUILayout.Label("7. Biome brush (design mode)", sectionHeader);
        GUILayout.Label("Paints a biome at your crosshair into this world's biomemap.png (Better Continents colours). Vegetation, spawns, locations and weather follow the biome, so the affected zones regenerate when you let go. " +
                        "Painting never changes the height of the ground. If the world has no biome map yet, a blank one is created on the first stroke (about 9 m per pixel): only the pixels you paint have an opinion, everywhere else the game's own biomes stay in charge, and a painted biome wins over a mountain range's Mountain label. " +
                        "The 32 alt biomes are below: they are planted where you paint them and kept when the world reloads.", subTextStyle);

        bool can = LandsDesign.CanEditNow(out string reason);
        GUI.enabled = can;
        bool was = BiomeBrush.Active;
        BiomeBrush.Active = GUILayout.Toggle(BiomeBrush.Active && can, $"  Enable biome brush (hold [{StudioHotkeys.Label(BiomeBrush.Key)}] while aiming)");
        GUI.enabled = true;
        if (BiomeBrush.Active && !was) { SculptBrush.Active = false; WorldBrush.Active = false; }
        if (!can)
        {
            GUILayout.Label("<color=#ffaa33>" + reason + "</color>", subTextStyle);
            return;
        }
        GUILayout.Label($"Biome map: {BiomeBrush.MapDescription}", subTextStyle);
        GUILayout.Label($"Alt-biome overlay (altbiomemap.png): {BiomeBrush.OverlayDescription}", subTextStyle);
        if (!BiomeBrush.Active) return;
        GUILayout.Label("<color=#94a3b8>" + LandsKeys.Hint(BiomeBrush.Key, LandsKeys.BiomeId) + " Key: [Studio] BiomeBrushKey in the Lands config.</color>", subTextStyle);

        GUILayout.BeginHorizontal();
        for (int i = 0; i < PaintableBiomes.Length; i++)
        {
            if (i == 5) { GUILayout.EndHorizontal(); GUILayout.BeginHorizontal(); }
            BiomeMapData.Id id = PaintableBiomes[i];
            string label = id == BiomeMapData.Id.None ? "Erase" : id.ToString();
            if (GUILayout.Button(label, BiomeBrush.Alt == 0 && !BiomeBrush.EraseAltOnly && BiomeBrush.EwdName == null && BiomeBrush.Biome == id ? activeButtonStyle : GUI.skin.button)) BiomeBrush.Biome = id;
        }
        GUILayout.EndHorizontal();
        DrawEwdPalette();
        DrawAltPalette();
        GUILayout.Label($"Painting: <b>{BiomeBrush.Label()}</b>", subTextStyle);

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Brush Radius: {BiomeBrush.Radius:F0}m", GUILayout.Width(180f));
        BiomeBrush.Radius = GUILayout.HorizontalSlider(BiomeBrush.Radius, BiomeBrush.MinRadius, BiomeBrush.MaxRadius);
        GUILayout.EndHorizontal();
        float biomeRadiusUsed = BiomeBrush.EffectiveRadius();
        if (biomeRadiusUsed > BiomeBrush.Radius + 0.5f)
        {
            bool overlayStroke = BiomeBrush.Paint.OverlayOnly;
            float pitch = overlayStroke ? BiomeBrush.OverlayPitch(LandsRuntime.State) : BiomeBrush.PixelPitch(LandsRuntime.State);
            GUILayout.Label($"<color=#94a3b8>One pixel of {(overlayStroke ? "altbiomemap.png" : "biomemap.png")} is {pitch:F1} m on this world, so a stroke paints a radius of at least {biomeRadiusUsed:F0} m.</color>", subTextStyle);
        }

        if (GUILayout.Button("Paint once at the aimed point", GUILayout.Height(24f))) BiomeBrush.StampOnce();

        if (BiomeBrush.HasPending)
            GUILayout.Label($"<color=#ffe08a>Not sent yet: {LandsDesign.Describe(BiomeBrush.PendingArea)}. It is sent when you stop painting.</color>", subTextStyle);
        else if (BiomeBrush.LastSaved.Length > 0)
            GUILayout.Label("<color=#94a3b8>" + BiomeBrush.LastSaved + "</color>", subTextStyle);
        if (BiomeBrush.LastError.Length > 0) GUILayout.Label("<color=#ff7777>" + BiomeBrush.LastError + "</color>", subTextStyle);
        if (BiomeBrush.Status.Length > 0) GUILayout.Label("<color=#ffe08a>" + BiomeBrush.Status + "</color>", subTextStyle);
    }

    // ------------------------------------------------------------------ Expand World Data biomes

    private static bool ewdOpen = true;
    private static float ewdListAt;
    private static System.Collections.Generic.List<string> ewdNames = new();

    /// <summary>The names of the biomes Expand World Data adds, asked again every few seconds (it rebuilds its names at world start and when its yaml changes).</summary>
    private static System.Collections.Generic.List<string> EwdNames()
    {
        if (Time.unscaledTime < ewdListAt) return ewdNames;
        ewdListAt = Time.unscaledTime + 3f;
        var names = new System.Collections.Generic.List<string>();
        foreach (var kv in EwdBiomes.AddedBiomes()) names.Add(kv.Value);
        ewdNames = names;
        return ewdNames;
    }

    /// <summary>The biomes Expand World Data adds, asked at run time (every few seconds: EWD rebuilds its names at world start and when its yaml changes), with "Game decides (EWD)".</summary>
    private void DrawEwdPalette()
    {
        if (!EwdBiomes.Installed)
        {
            LandsEwd? orphan = LandsRuntime.State.Ewd;
            if (orphan != null) GUILayout.Label($"<color=#ffaa33>{orphan.Describe()}: their colours read as no opinion.</color>", subTextStyle);
            return;
        }
        EwdNames();
        GUILayout.BeginHorizontal();
        if (GUILayout.Button((ewdOpen ? "v " : "> ") + $"Expand World Data ({ewdNames.Count})", GUILayout.Width(200f))) ewdOpen = !ewdOpen;
        bool gameDecides = BiomeBrush.EwdName == null && BiomeBrush.Alt == 0 && !BiomeBrush.EraseAltOnly && BiomeBrush.Biome == BiomeMapData.Id.None;
        if (GUILayout.Button("Game decides (EWD)", gameDecides ? activeButtonStyle : GUI.skin.button)) BiomeBrush.Biome = BiomeMapData.Id.None;
        GUILayout.EndHorizontal();
        LandsEwd? ewd = LandsRuntime.State.Ewd;
        GUILayout.Label("<color=#94a3b8>Expand World Data detected: " + (ewdNames.Count == 0 ? "it adds no biome of its own (expand_biomes*.yaml)." : $"{ewdNames.Count} biome(s) of its own.")
                        + (ewd != null ? " This map: " + ewd.Describe() + "." : "") + " 'Game decides' paints black: Expand World Data's own rules pick the biome there.</color>", subTextStyle);
        if (!ewdOpen || ewdNames.Count == 0) return;
        for (int k = 0; k < ewdNames.Count; k += 4)
        {
            GUILayout.BeginHorizontal();
            for (int j = k; j < Math.Min(k + 4, ewdNames.Count); j++)
            {
                string name = ewdNames[j];
                bool on = string.Equals(BiomeBrush.EwdName, name, StringComparison.OrdinalIgnoreCase);
                if (GUILayout.Button(name, on ? activeButtonStyle : GUI.skin.button)) BiomeBrush.EwdName = name;
            }
            GUILayout.EndHorizontal();
        }
    }

    // ------------------------------------------------------------------ alt biome palette

    private static bool altOpen = true;
    private static GUIStyle? altButtonStyle, altButtonActiveStyle;

    /// <summary>The base biomes alt biomes are grouped under (the palette order), then the four that plant on several.</summary>
    private static readonly Heightmap.Biome[] AltGroups =
    {
        Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain, Heightmap.Biome.Plains, Heightmap.Biome.Mistlands,
    };

    private void DrawAltPalette()
    {
        GUILayout.BeginHorizontal();
        if (GUILayout.Button((altOpen ? "v " : "> ") + "Alt biomes (32)", GUILayout.Width(150f))) altOpen = !altOpen;
        if (GUILayout.Button("Erase alt biomes only", BiomeBrush.EraseAltOnly ? activeButtonStyle : GUI.skin.button)) BiomeBrush.EraseAltOnly = true;
        GUILayout.EndHorizontal();
        if (!altOpen) return;

        altButtonStyle ??= new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleLeft, padding = new RectOffset(20, 4, 3, 3), fontSize = 11 };
        altButtonActiveStyle ??= new GUIStyle(altButtonStyle) { fontStyle = FontStyle.Bold };

        for (int g = 0; g <= AltGroups.Length; g++)
        {
            bool multiGroup = g == AltGroups.Length;
            var members = new System.Collections.Generic.List<int>(8);
            for (int i = 0; i < AltBiomePalette.Count; i++)
            {
                Heightmap.Biome parents = AltBiomePalette.All[i].Parents;
                if (multiGroup ? AltBiomePalette.IsMultiParent(i) : (!AltBiomePalette.IsMultiParent(i) && parents == AltGroups[g])) members.Add(i);
            }
            if (members.Count == 0) continue;
            GUILayout.Label(multiGroup
                ? "<b>Several biomes</b> <color=#94a3b8>(written to altbiomemap.png; the base biome is left alone)</color>"
                : $"<b>{AltGroups[g]}</b> <color=#94a3b8>(also sets the base biome to {AltGroups[g]})</color>", subTextStyle);
            for (int k = 0; k < members.Count; k += 3)
            {
                GUILayout.BeginHorizontal();
                for (int j = k; j < Math.Min(k + 3, members.Count); j++) DrawAltButton(members[j]);
                GUILayout.EndHorizontal();
            }
        }

        if (BiomeBrush.Alt != 0)
        {
            AltBiomePalette.Entry e = AltBiomePalette.All[BiomeBrush.Alt - 1];
            GUILayout.Label($"<color=#94a3b8>{e.Name}: file colour #{e.Hex}, plants on {AltBiomePalette.BiomeList(e.Parents)}. " +
                            (AltBiomePalette.IsMultiParent(BiomeBrush.Alt - 1)
                                ? "It lies in altbiomemap.png, so it only takes effect on those base biomes and the base pixel is untouched."
                                : "Its colour in biomemap.png is also the biome, so painting it sets the base biome too.") +
                            " Planted regions count toward the game's own minimum and maximum for this alt biome; the game may still add more at random elsewhere (altbiomes.json).</color>", subTextStyle);
        }
    }

    private static void DrawAltButton(int index)
    {
        AltBiomePalette.Entry e = AltBiomePalette.All[index];
        bool selected = BiomeBrush.Alt == index + 1;
        Rect r = GUILayoutUtility.GetRect(new GUIContent(e.Name), altButtonStyle!, GUILayout.MinWidth(110f), GUILayout.ExpandWidth(true));
        if (GUI.Button(r, e.Name, selected ? altButtonActiveStyle : altButtonStyle)) BiomeBrush.Alt = index + 1;
        Color old = GUI.color;
        GUI.color = new Color(e.R / 255f, e.G / 255f, e.B / 255f, 1f);
        GUI.DrawTexture(new Rect(r.x + 4f, r.y + 4f, 11f, Mathf.Max(6f, r.height - 8f)), Texture2D.whiteTexture);
        GUI.color = old;
    }

    private static bool DrawSlider(string label, ref float value, float min, float max, float epsilon)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label, GUILayout.Width(220f));
        float v = GUILayout.HorizontalSlider(value, min, max);
        GUILayout.EndHorizontal();
        if (Math.Abs(v - value) > epsilon)
        {
            value = v;
            return true;
        }
        return false;
    }

    private void DrawPresetButton(string label, HeightmapAdjuster.HeightPreset preset, bool disabled)
    {
        bool isActive = HeightmapAdjuster.ActivePreset == preset;
        var style = isActive ? activeButtonStyle : GUI.skin.button;
        GUI.enabled = !disabled;
        if (GUILayout.Button(label, style)) HeightmapAdjuster.ApplyPreset(preset);
        GUI.enabled = true;
    }

    private void DrawBrushModeButton(string label, SculptBrush.Mode mode)
    {
        bool isActive = SculptBrush.CurrentMode == mode;
        var style = isActive ? activeButtonStyle : GUI.skin.button;
        if (GUILayout.Button(label, style)) SculptBrush.CurrentMode = mode;
    }

    public void DrawSceneGizmos()
    {
        if (WorldBrush.Active && WorldBrush.HasHit)
        {
            Color c = WorldBrush.Mode switch
            {
                WorldBrushMode.Raise => new Color(0.2f, 1f, 0.3f, 0.9f),
                WorldBrushMode.Lower => new Color(1f, 0.3f, 0.2f, 0.9f),
                WorldBrushMode.Level => new Color(0.3f, 0.7f, 1f, 0.9f),
                _ => new Color(1f, 0.8f, 0.2f, 0.9f)
            };
            SceneOverlayGui.DrawWireCircleXZ(WorldBrush.LastHit, WorldBrush.EffectiveRadius(), c, 48, 3f);
            SceneOverlayGui.DrawLine3D(WorldBrush.LastHit, WorldBrush.LastHit + Vector3.up * 6f, c, 3f);
        }
        if (BiomeBrush.Active && BiomeBrush.HasHit)
        {
            byte cr, cg, cb;
            BrushPaint paint = BiomeBrush.Paint;
            if (paint.Alt != 0) BiomeMapData.AltColor(paint.Alt, out cr, out cg, out cb);
            else BiomeMapData.ColorOf(paint.Base, out cr, out cg, out cb);
            Color c = paint.EraseAltOnly ? new Color(1f, 1f, 1f, 0.9f)
                : paint.IsErase ? new Color(0.6f, 0.6f, 0.6f, 0.9f) : new Color(cr / 255f, cg / 255f, cb / 255f, 0.95f);
            SceneOverlayGui.DrawWireCircleXZ(BiomeBrush.LastHit, BiomeBrush.EffectiveRadius(), c, 48, 3f);
            SceneOverlayGui.DrawLine3D(BiomeBrush.LastHit, BiomeBrush.LastHit + Vector3.up * 6f, c, 3f);
        }

        if (!SculptBrush.Active || !SculptBrush.HasHitPoint) return;

        Vector3 center = SculptBrush.LastHitPoint;
        float r = SculptBrush.Radius;
        Color ringColor = SculptBrush.CurrentMode switch
        {
            SculptBrush.Mode.Raise => new Color(0.2f, 1f, 0.3f, 0.8f),
            SculptBrush.Mode.Lower => new Color(1f, 0.3f, 0.2f, 0.8f),
            SculptBrush.Mode.Level => new Color(0.3f, 0.7f, 1f, 0.8f),
            SculptBrush.Mode.Smooth => new Color(1f, 0.8f, 0.2f, 0.8f),
            _ => Color.white
        };

        SceneOverlayGui.DrawWireCircleXZ(center, r, ringColor, 32, 2f);
        SceneOverlayGui.DrawLine3D(center, center + Vector3.up * 4f, ringColor, 2f);
    }

    private static void InitStyles()
    {
        if (sectionHeader != null) return;

        sectionHeader = new GUIStyle(GUI.skin.label)
        {
            fontSize = 13,
            fontStyle = FontStyle.Bold,
            margin = new RectOffset(0, 0, 4, 2),
            richText = true
        };

        subTextStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Italic,
            wordWrap = true,
            richText = true
        };

        activeButtonStyle = new GUIStyle(GUI.skin.button)
        {
            fontStyle = FontStyle.Bold
        };
    }
}
