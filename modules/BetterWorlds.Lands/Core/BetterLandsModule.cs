using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.BiomeHost;
using BetterWorlds.Director.Core.Ewd;
using BetterWorlds.Director.Core.Maps;
using BetterWorlds.Lands.Core.Noise;
using BetterWorlds.Lands.UI;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// BetterLands: the elevation profile (lands.json), imported heightmaps (heightmap.png + heightmap.cfg), biome maps (biomemap.png) and
/// the sculpt brush.
///
/// How worlds stay stable (audit H3 / Bug C):
///   * every input is read through <see cref="WorldConfigStore"/>, i.e. from the WORLD's own profile folder (a new world snapshots the
///     global templates once; an older world adopts them once), never from whatever the sliders say today;
///   * the inputs are published as one immutable <see cref="LandsWorldState"/> from <c>OnWorldConfigLoaded</c>, which the Director fires
///     BEFORE WorldGenerator's constructor runs Pregenerate, so rivers, streams, the biome grid and every terrain tile see the same profile;
///   * while the world is frozen (<see cref="WorldConfigStore.WorldgenLocked"/>) file edits and slider moves cannot reach the terrain.
/// </summary>
[BepInPlugin(ModGuid, ModName, ModVersion)]
[BepInDependency(BetterWorldsDirector.Guid, BepInDependency.DependencyFlags.HardDependency)]
public class BetterLandsModule : BetterWorldsModuleBase, ITerrainModifier, IStudioTab, ILiveSyncable
{
    public const string ModGuid = "com.wubarrk.betterworlds.lands";
    public const string ModName = "BetterLands";
    public const string ModVersion = "0.11.2";

    public override string Id => ModName;
    public override string Name => ModName;
    public override string Version => ModVersion;
    public override int Priority => 10; // terrain heights must be known before water / vegetation / towns

    private Harmony? harmony;
    private bool lockedWarned;

    internal static BetterLandsModule? Instance { get; private set; }

    /// <summary>One-line summary of the last load, for the Studio tab.</summary>
    internal static string PatchStatus { get; private set; } = "";

    // IStudioTab
    private readonly LandsStudioTab studioTab = new();
    public string TabTitle => studioTab.TabTitle;
    public int TabOrder => studioTab.TabOrder;
    public void DrawTab(Rect clientArea) => studioTab.DrawTab(clientArea);
    public void DrawSceneGizmos() => studioTab.DrawSceneGizmos();

    // ILiveSyncable
    public string[] WatchedExtensions => [".png", ".cfg", ".json", ".txt"];

    protected override void Awake()
    {
        Instance = this;
        base.Awake();
    }

    public override void OnDirectorAwake()
    {
        base.OnDirectorAwake();

        // Worldgen inputs: frozen with the world, provided to clients by the server.
        WorldConfigStore.RegisterSyncedFile(LandsLoader.ProfileFile, true);
        WorldConfigStore.RegisterSyncedFile(LandsLoader.HeightmapFile, true);
        WorldConfigStore.RegisterSyncedFile(LandsLoader.HeightmapCfgFile, true);
        WorldConfigStore.RegisterSyncedFile(LandsLoader.BiomemapFile, true);
        WorldConfigStore.RegisterSyncedFile(LandsLoader.BiomeNamesFile, true); // biomemap_names.json: the EWD biomes biomemap.png paints, by name (inline in the join profile)
        WorldConfigStore.RegisterSyncedFile(LandsLoader.DeltaFile, true);       // terrain_delta.png: world-level sculpting on top of the generated terrain
        WorldConfigStore.RegisterSyncedFile(LandsLoader.AltMapFile, true);      // altbiomemap.png: the alt-biome overlay (a blob: the map back channel)
        WorldConfigStore.RegisterSyncedFile(LandsLoader.AltLegendFile, true);   // altbiomemap.txt: what its colours plant (inline in the join profile)
        WorldConfigStore.RegisterSyncedFile(LandsLoader.AltOptionsFile, true);  // altbiomes.json: control over the game's random alt-biome placement (inline)
        LandsDesign.Hook();
        LandsKeys.Bind(Config);                           // [Studio] LocalSculptKey / WorldTerrainBrushKey / BiomeBrushKey
        // the EWD legend asks Expand World Data and the world's 0.11.2 rules; the hazards read the painted map (BetterOceans' IsAshlands / IsDeepnorth fallback)
        LandsEwd.Resolver = () => EwdBiomes.Resolver;
        LandsEwd.HeightsRule = () => MapsWorldFlags.Current.EwdBiomeHeights;
        // Better Continents' terrain keys (CONTRACT-BC format 5) of this world's heightmap.cfg (none for a world made before 0.11.2): how heightmap.png is read
        LandsLoader.KeysRule = () => BcHeights.KeysOf(TerrainKeys());
        LandsRuntime.Published = LandsHazards.Tell;
        BuBridge.CoverageProbe = LandsCoverage.Covers;    // BiomeUpgrade asks which points the painted biome map decides (only used while that plugin is installed)
        BiomeApi.CoverageProbe = LandsCoverage.ProbeForBiomeApi; // BiomeApi (The Wastes & custom EWD biomes) queries painted biome coverage and edge distance
        PoleFixes.HasBiomeMapProbe = () => LandsRuntime.State.BiomeMap != null;
        BcNoiseWorld.RegisterConsole();                   // bw_noise: Better Continents' noise stack (noisestack.json; its file row is the maps registry's)

        // Large worlds: the game builds the alt-biome grid point by point on one thread (40 to 67 million points on a 32 to 100 km world, on the server and on every
        // client that joins). BetterWorlds builds it on every core instead (the same grid) when the world's grid is bigger than vanilla's.
        ConfigEntry<bool> parallelGrid = Config.Bind("Worlds", "ParallelBiomeGridLoad", true,
            "Build the biome grid of a LARGE world (one laid out to its size, 16 km and up) on every CPU core when the world loads or a player joins, instead of the game's one-thread loop. " +
            "The grid is exactly the same; turn this off only if a world fails to load after the line '[BiomeGrid] The parallel build of the biome grid failed' appears in the log. A vanilla-sized world is never affected.");
        BiomeGridLoad.Enabled = parallelGrid.Value;
        parallelGrid.SettingChanged += (_, _) => BiomeGridLoad.Enabled = parallelGrid.Value;

        harmony = new Harmony(ModGuid);
        // Each patch is applied on its own so that one that fails (a changed game version) cannot take the other down. A failed
        // patch leaves vanilla behaviour for that part and is reported in the Studio tab. (No reverse patch of GetBiome is needed any
        // more: a forced label is undone for the following height call from a per-thread memo, see LandsLabeling.)
        bool heightPatchApplied = TryPatch(typeof(Patch_GetBiomeHeight), "GetBiomeHeight patch");
        bool biomePatchApplied = TryPatch(typeof(Patch_GetBiome), "GetBiome patch");
        bool deltaPatchApplied = TryPatch(typeof(Patch_TerrainDelta_GetBiomeHeight), "terrain delta patch");
        PatchStatus = heightPatchApplied && biomePatchApplied && deltaPatchApplied
            ? "all worldgen patches applied"
            : $"PATCH PROBLEM: height={(heightPatchApplied ? "ok" : "FAILED")}, biome={(biomePatchApplied ? "ok" : "FAILED")}, delta={(deltaPatchApplied ? "ok" : "FAILED")} (see the BepInEx log)";
    }

    private bool TryPatch(Type patchClass, string what)
    {
        try
        {
            harmony!.PatchAll(patchClass);
            return true;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[{Name}] Could not apply the {what}: {ex}");
            return false;
        }
    }

    private void OnDestroy()
    {
        harmony?.UnpatchSelf();
        if (BuBridge.CoverageProbe == (Func<float, float, bool>)LandsCoverage.Covers) BuBridge.CoverageProbe = null;
        PublishBc(null, "unloaded");
        BcNoiseWorld.Reset();
        LandsDesign.Unhook();
        LandsKeys.Unbind();
        LandsRuntime.Reset();
        SculptBrush.Reset();
        WorldBrush.Reset();
        BiomeBrush.Reset();
    }

    // ---------------------------------------------------------------- lifecycle

    public override void OnWorldConfigLoaded(World world)
    {
        lockedWarned = false;
        HeightmapAdjuster.ResetTransient();
        SculptBrush.Reset();
        WorldBrush.Reset();
        BiomeBrush.Reset();
        LandsDesign.Reset();

        // Better Continents v11/v12 world (BC10 owns the terrain): identity, nothing is even read. Evaluated here ONCE (not per call) and published in the snapshot.
        if (IsBetterContinentsWorld(world))
        {
            PublishBc(null, "a Better Continents world");
            LandsRuntime.Publish(LandsWorldState.ForLegacyWorld(BetterWorldsDirector.BC_LegacyMode), "world loaded (Better Continents world)", alwaysTellEngine: true);
            HeightmapAdjuster.LoadWorkingCopy(LandsProfile.Identity);
            BetterWorldsDirector.Log?.LogInfo($"[BetterLands] World '{world.m_name}' is a Better Continents world: BetterLands is identity (heightmap, biomemap, profile, brushes and the biome / height patches do nothing).");
            return;
        }

        LandsWorldState state = LandsLoader.Load(previous: null, keepPreviousOnError: false, legacyMode: BetterWorldsDirector.BC_LegacyMode, decodeMaps: !world.m_menu);
        // (before the snapshot: the height postfix takes the Better Continents path only with the snapshot whose heightmap it was made for)
        // Better Continents' noise stack is seeded by the world's seed, as BC10 seeds it (its WorldGenerator.Initialize prefix): here, before the generator's Pregenerate (rivers, streams) runs.
        BcNoiseWorld.WorldSeed = world.m_menu ? 0 : world.m_seed;
        BcTerrainKeys keys = world.m_menu ? BcTerrainKeys.Off : TerrainKeys();
        PublishBc(world.m_menu ? null : BcHeights.Build(state, keys, BcNoiseWorld.Load(keys, state, null)), world.m_menu ? "menu" : "world loaded");
        LandsRuntime.Publish(state, world.m_menu ? "menu template" : "world loaded", alwaysTellEngine: true);
        HeightmapAdjuster.LoadWorkingCopy(state.Profile);

        if (state.LegacyMode)
            BetterWorldsDirector.Log?.LogWarning("[BetterLands] BC Legacy mode was on when this world loaded: BetterLands leaves terrain and biomes vanilla for this session.");
        BetterWorldsDirector.Log?.LogInfo($"[BetterLands] {(world.m_menu ? "Menu template" : "World '" + world.m_name + "'")}: {LandsLoader.LastReport}");
    }

    public override void OnWorldInit(WorldGenerator worldGen) => RefreshLegacy(worldGen?.m_world);

    public override void OnWorldLoaded() => RefreshLegacy(WorldGenerator.instance?.m_world);

    /// <summary>Is <paramref name="world"/> a Better Continents (v11 / v12) world, with or without the BC10 plugin installed? Never throws.</summary>
    private static bool IsBetterContinentsWorld(World? world)
    {
        if (world == null || world.m_menu) return false;
        try { return LegacyContinents.Classify(world).Kind != LegacyKind.None; }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BetterLands] Could not classify '{world.m_name}' for Better Continents: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// A remote client cannot always tell at OnWorldConfigLoaded (the BC10 plugin learns the server's settings a moment later): look again once the
    /// generator exists and when the world is loaded. Not per call: this runs twice per world.
    /// </summary>
    private void RefreshLegacy(World? world)
    {
        if (world == null || world.m_menu) return;
        LandsWorldState s = LandsRuntime.State;
        if (s.LegacyWorld || !IsBetterContinentsWorld(world)) return;
        PublishBc(null, "a Better Continents world");
        LandsRuntime.Publish(LandsWorldState.ForLegacyWorld(s.LegacyMode), "turned out to be a Better Continents world", alwaysTellEngine: true);
        WorldBrush.Reset();
        BiomeBrush.Reset();
        SculptBrush.Reset();
        HeightmapAdjuster.LoadWorkingCopy(LandsProfile.Identity);
        BetterWorldsDirector.Log?.LogInfo($"[BetterLands] World '{world.m_name}' turned out to be a Better Continents world: BetterLands is now identity.");
    }

    public override void OnWorldUnload()
    {
        // Unsaved brush strokes are written while the world's folder is still the active one; then nothing of this world may leak into the next.
        try { WorldBrush.FlushOnUnload(); BiomeBrush.FlushOnUnload(); } catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[BetterLands] Could not flush brush edits: {ex.Message}"); }
        PublishBc(null, "world unloaded");
        BcNoiseWorld.Reset();
        LandsLoader.ForgetRecordWarning();
        LandsRuntime.Reset();
        SculptBrush.Reset();
        WorldBrush.Reset();
        BiomeBrush.Reset();
        LandsDesign.Reset();
        HeightmapAdjuster.ResetTransient();
    }

    private void Update()
    {
        float dt = Time.unscaledDeltaTime;
        SculptBrush.Tick(dt);
        WorldBrush.Tick(dt);
        BiomeBrush.Tick(dt);
        studioTab.Tick();
        PollEwdNames();
    }

    private float ewdPollAt;

    /// <summary>
    /// Expand World Data rebuilds its biome names (and so the bits of its biomes) when it loads its yaml at world start, when it regenerates after a yaml change, and on a client when the server's
    /// names arrive. Once a second (a reference compare) the legend of the loaded biome map is asked again when that happened; a name that now has another bit is said, and the labels follow at once.
    /// </summary>
    private void PollEwdNames()
    {
        float now = Time.unscaledTime;
        if (now < ewdPollAt) return;
        ewdPollAt = now + 1f;
        LandsEwd? ewd = LandsRuntime.State.Ewd;
        if (ewd == null) return;
        try
        {
            if (!ewd.Refresh(EwdBiomes.Resolver, out EwdBiomeLegend.Resolution before)) return;
            BetterWorldsDirector.Log?.LogInfo($"[BetterLands] Expand World Data rebuilt its biome names: {ewd.Describe()}.");
            LandsLoader.ReportUnresolved(ewd.Resolution);
            // A name that had a bit and has none now: the biome is gone from Expand World Data (its yaml lost it, or the mod that adds it is not loaded). Its painted pixels read as no opinion from this moment.
            List<string> lost = ewd.Resolution.LostSince(ewd.Legend, before);
            if (lost.Count > 0)
                BetterWorldsDirector.Log?.LogError($"[BetterLands] Expand World Data NO LONGER KNOWS the biome(s) {string.Join(", ", lost)}, which the biome map paints and which it knew a moment ago. Their pixels now read as no opinion (the game's own biome shows there) until Expand World Data has them again. " +
                                                  "If this is not what you want, put their expand_biomes*.yaml back and reload the world.");
            if (WorldConfigStore.InWorld)
                BetterWorldsDirector.Log?.LogWarning("[BetterLands] The bits Expand World Data gives the biome map's EWD biomes changed while the world runs: terrain and zones generated from now on use the new ones. Reload the world if parts of it look wrong.");
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BetterLands] Expand World Data's biome names could not be read again: {ex.Message}");
            ewdPollAt = now + 30f;
        }
    }

    // ---------------------------------------------------------------- live file changes

    public void OnExternalFileChanged(string relativePath, string fullPath)
    {
        string name = System.IO.Path.GetFileName(relativePath);
        bool ours = name.Equals(LandsLoader.ProfileFile, StringComparison.OrdinalIgnoreCase)
                    || name.Equals(LandsLoader.HeightmapFile, StringComparison.OrdinalIgnoreCase)
                    || name.Equals(LandsLoader.HeightmapFineFile, StringComparison.OrdinalIgnoreCase)
                    || name.Equals(LandsLoader.BiomemapFile, StringComparison.OrdinalIgnoreCase)
                    || name.Equals(LandsLoader.BiomeNamesFile, StringComparison.OrdinalIgnoreCase)
                    || name.Equals(LandsLoader.DeltaFile, StringComparison.OrdinalIgnoreCase)
                    || name.Equals(LandsLoader.AltMapFile, StringComparison.OrdinalIgnoreCase)
                    || name.Equals(LandsLoader.AltLegendFile, StringComparison.OrdinalIgnoreCase)
                    || name.Equals(LandsLoader.AltOptionsFile, StringComparison.OrdinalIgnoreCase)
                    || name.Equals(MapFiles.Roughmap, StringComparison.OrdinalIgnoreCase)
                    || name.Equals(LandsFiles.NoiseStack, StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase);
        if (!ours) return;
        if (LandsRuntime.State.LegacyWorld) return;       // BC10 owns this world's terrain

        if (LandsDesign.ReloadFrozen)
        {
            if (!lockedWarned)
            {
                lockedWarned = true;
                BetterWorldsDirector.Log?.LogWarning(
                    $"[BetterLands] '{name}' changed on disk but this world's terrain is frozen, so it was ignored. " +
                    "Turn on design mode (F7 > Utilities), or allow live worldgen edits there, to apply it, or reload the world after using 'Adopt global templates'.");
            }
            return;
        }

        ReloadFromDisk($"'{name}' changed on disk");
    }

    /// <summary>
    /// Re-reads every Lands input and publishes a new snapshot. Only legal while worldgen is not frozen (menu, design mode, or unlocked).
    /// In design mode the Director's pipeline does the rebuilding; this peer only announces what changed (and where), if it is the one that edited.
    /// </summary>
    internal bool ReloadFromDisk(string reason)
    {
        LandsWorldState previous = LandsRuntime.State;
        if (previous.LegacyWorld) return false;
        if (LandsDesign.ReloadFrozen) return false;
        LandsWorldState state = LandsLoader.Load(previous, keepPreviousOnError: true, legacyMode: previous.LegacyMode, decodeMaps: WorldConfigStore.InWorld);
        BcHeights? previousBc = BcHeights.Current;
        BcTerrainKeys keys = WorldConfigStore.InWorld ? TerrainKeys() : BcTerrainKeys.Off;
        BcHeights? bc = WorldConfigStore.InWorld ? BcHeights.Build(state, keys, BcNoiseWorld.Load(keys, state, previousBc?.Noise)) : null;
        PublishBc(bc, "reloaded");
        LandsRuntime.Publish(state, "reloaded: " + reason);
        HeightmapAdjuster.LoadWorkingCopy(state.Profile);
        BetterWorldsDirector.Log?.LogInfo($"[BetterLands] Reloaded ({reason}): {LandsLoader.LastReport}");

        if (WorldConfigStore.InWorld) AfterWorldgenChange(previous, state, bcChanged: !BcSame(previousBc, bc));
        return true;
    }

    // ---------------------------------------------------------------- Better Continents' terrain keys

    /// <summary>
    /// The terrain keys of this world's heightmap.cfg as the world applies them (its maps_worldgen.json rule, which the maps core resolved first), read afresh: a cfg that changed in design mode reaches the
    /// terrain whichever module hears of the change first. The maps core publishes the same keys (and says what it clamped).
    /// </summary>
    private static BcTerrainKeys TerrainKeys()
    {
        // (the rule is the menu's and a Better Continents world's "off" there: the maps core publishes the old rules for them)
        try { return MapsWorldFlags.Current.BcTerrainKeys ? BcTerrainKeys.From(MapCfg.ForWorld(), true) : BcTerrainKeys.Off; }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BetterLands] The Better Continents terrain keys could not be read ({ex.Message}); this world is shaped without them.");
            return BcTerrainKeys.Off;
        }
    }

    /// <summary>Publishes the Better Continents height snapshot and switches BC10's game-terrain patches to it (all off for null). One log line when the world has one.</summary>
    private static void PublishBc(BcHeights? bc, string why)
    {
        BcHeights.Publish(bc);
        BcTerrainPatches.Update(bc);
        BcStatus = bc == null ? "" : "Better Continents terrain: " + bc.Summary + (BcTerrainPatches.Status().Length > 0 ? " [patched: " + BcTerrainPatches.Status() + "]" : "");
        if (bc != null) BetterWorldsDirector.Log?.LogInfo($"[BetterLands] {BcStatus} ({why}).");
    }

    /// <summary>The Better Continents line of the F7 Lands tab ("" when the world has none).</summary>
    internal static string BcStatus { get; private set; } = "";

    /// <summary>Two snapshots shape the same terrain: the same keys, the same noise stack (BcNoiseWorld keeps the object for an unchanged file), the same rough map and alpha pixels (a reload of an unchanged file).</summary>
    private static bool BcSame(BcHeights? a, BcHeights? b)
    {
        if (a == null || b == null) return a == null && b == null;
        if (a.Keys.Describe() != b.Keys.Describe() || a.Keys.RoughmapBlend != b.Keys.RoughmapBlend || a.Keys.Rivers != b.Keys.Rivers) return false;
        if (!ReferenceEquals(a.Noise, b.Noise)) return false;
        return SameGrid(a.Rough?.Grid, b.Rough?.Grid) && SameGrid(a.Alpha?.Grid, b.Alpha?.Grid);
    }

    private static bool SameGrid(MapGrid16? a, MapGrid16? b)
    {
        if (a == null || b == null) return a == null && b == null;
        return MapGrid16.DiffBox(a, b, out int x0, out _, out int x1, out _) && x1 < x0;
    }

    /// <summary>Terrain follows a published change: design mode announces it (tight area), otherwise the loaded tiles are rebuilt, as before.</summary>
    private static void AfterWorldgenChange(LandsWorldState previous, LandsWorldState next, bool editedHere = false, bool bcChanged = false)
    {
        if (LandsDesign.DesignActive)
        {
            // Files that ARRIVED from the server (a remote client reloading what the pipeline pushed) must not be announced again: that pipeline already
            // rebuilds this client. Only the peer that made the edit (host, or a remote admin whose edit is uploaded) announces.
            if (WorldConfigStore.IsRemoteClient && !editedHere) return;
            bool canEdit = false;
            try { canEdit = DesignMode.CanEdit; } catch { }
            if (!canEdit) return;
            // the Better Continents keys, the noise stack or the rough map changed: every height may have moved
            if (bcChanged) { LandsDesign.Changed(new[] { LandsFiles.HeightmapCfg, MapFiles.Roughmap, LandsFiles.NoiseStack }, null); return; }
            LandsDiff.Result diff = LandsDiff.Compute(previous, next);
            if (diff.AnyChange) LandsDesign.Changed(diff.Files, diff.Whole ? null : diff.Area);
            return;
        }
        // Unlocked live edit: rebuild the loaded tiles. Objects that were already placed do not move.
        TerrainEditHelper.InvalidateAndRebuildAllHeightmaps();
    }

    /// <summary>Publishes the Studio's working profile as this world's profile (design mode or unlocked live edit): writes lands.json, swaps the snapshot, announces / rebuilds.</summary>
    internal bool ApplyWorkingProfileToWorld(out string message)
    {
        message = "";
        LandsWorldState previous = LandsRuntime.State;
        if (previous.LegacyWorld) { message = LandsDesign.LegacyText; return false; }
        if (WorldConfigStore.IsRemoteClient && !LandsDesign.CanEditNow(out _)) { message = "This world's terrain is provided by the server."; return false; }
        if (!StudioAuthority.RequireEdit("Apply Lands profile")) { message = "Admin/host only."; return false; }
        if (WorldConfigStore.WorldgenLocked)
        {
            message = "World terrain is frozen. Turn on design mode, or allow live worldgen edits first (F7 > Utilities).";
            return false;
        }

        LandsProfile profile = HeightmapAdjuster.WorkingProfile;
        string json = BetterJson.ToJson(profile.ToDto(), true);
        if (!WorldConfigStore.WriteText(LandsLoader.ProfileFile, json))
        {
            message = "Could not write lands.json (see the log).";
            return false;
        }

        LandsWorldState next = previous.With(profile: profile);
        LandsRuntime.Publish(next);
        HeightmapAdjuster.MarkSaved();
        if (WorldConfigStore.InWorld)
        {
            if (LandsDesign.DesignActive) AfterWorldgenChange(previous, next, editedHere: true);
            else TerrainEditHelper.InvalidateAndRebuildAllHeightmaps();
        }
        message = LandsDesign.DesignActive
            ? "Profile applied and saved; the affected zones regenerate on the new ground (the whole world, for a profile)."
            : "Profile applied and saved to this world. Terrain, trees, rocks and buildings that already exist were not moved.";
        return true;
    }

    // ---------------------------------------------------------------- ITerrainModifier

    public float GetHeight(float wx, float wz)
        => WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(wx, wz) : 30f;

    public Heightmap.Biome GetBiome(float wx, float wz)
        => WorldGenerator.instance != null ? WorldGenerator.instance.GetBiome(wx, wz) : Heightmap.Biome.Meadows;
}
