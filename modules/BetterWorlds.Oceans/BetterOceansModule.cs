using System;
using System.IO;
using BepInEx;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Ewd;
using BetterWorlds.Director.Core.Maps;
using BetterWorlds.Oceans.Core;
using BetterWorlds.Oceans.Patches;
using BetterWorlds.Oceans.UI;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Oceans
{
    [BepInPlugin(ModGUID, ModName, ModVersion)]
    [BepInDependency("com.wubarrk.betterworlds", BepInDependency.DependencyFlags.HardDependency)]
    public class BetterOceansModule : BetterWorldsModuleBase, IStudioTab, ILiveSyncable
    {
        public const string ModGUID = "com.wubarrk.betterworlds.oceans";
        public const string ModName = "BetterOceans";
        public const string ModVersion = "0.11.2";

        /// <summary>Runtime settings: currents, hazards, ice. Synced to clients, editable while the world runs.</summary>
        public const string ConfigFile = "oceans.json";

        public override string Id => ModName;
        public override string Name => "Better Oceans & Polar Seas";
        public override string Version => ModVersion;
        public override int Priority => 30;

        // IStudioTab delegation
        private readonly OceansStudioTab _studioTab = new();
        public string TabTitle => _studioTab.TabTitle;
        public int TabOrder => _studioTab.TabOrder;
        public void DrawTab(Rect clientArea) => _studioTab.DrawTab(clientArea);
        public void DrawSceneGizmos() => _studioTab.DrawSceneGizmos();

        // ILiveSyncable
        public string[] WatchedExtensions => [".json", ".png", ".cfg"];       // oceans.json, oceans_worldgen.json; heatmap.png, coldmap.png, lavamap.png and heightmap.cfg (Heatmap Scale, Coldmap Scale)

        private Harmony? _harmony;
        private static bool _dirty;
        private static float _dirtyAt;
        private static bool _frozenWarned;
        private static bool _legacyWorld;

        /// <summary>The loaded world is a Better Continents v11 / v12 world running on the BC plugin (BetterWorlds stays out of its terrain).</summary>
        public static bool IsLegacyWorld => _legacyWorld;

        public override void OnDirectorAwake()
        {
            base.OnDirectorAwake();

            // oceans.json is runtime (currents, hazards, ice): it may change while a world is running.
            // oceans_worldgen.json is the per-world polar-removal snapshot: it is frozen with the world.
            WorldConfigStore.RegisterSyncedFile(ConfigFile, affectsWorldgen: false);
            WorldConfigStore.RegisterSyncedFile(PolarWorldgen.FileName, affectsWorldgen: true);

            _harmony = new Harmony(ModGUID);
            PatchOne(typeof(ShipDriftPatch));
            PatchOne(typeof(SwimmerDriftPatch));
            PatchOne(typeof(WaterVolumePatch));
            PatchOne(typeof(WorldGenPolarPatch));
            PatchOne(typeof(PolarHazardPatch));
            PatchOne(typeof(HeatMapPatch));
            PatchOne(typeof(ColdMapPatch));
            PatchOne(typeof(DeepNorthWeatherPatch));
            PatchOne(typeof(LavaMapPatch));
            PatchOne(typeof(PolarLocationPatch));
            PatchOne(typeof(HazardTogglePatch));
            PatchOne(typeof(DeepNorthFreezePatch));

            LoadRuntimeConfig();
            PoleFixes.DeepNorthWeatherUsesZProbe = () => ColdMap.Current.Active || PaintedHazards.Active;
            PoleFixes.HasPolarMapProbe = () => ColdMap.Current.Active || HeatMap.Current.Active || PaintedHazards.Active;
            WorldSize.Changed += OnWorldSizeChanged;
            Debug.Log($"[{Name}] {ModVersion} initialised: currents, authored streams, polar hazards and Deep North pack ice.");
        }

        /// <summary>The world's size or layout was switched: the Ashlands sea is drawn from the new rings (the Director raises this after its patches switched).</summary>
        private static void OnWorldSizeChanged(WorldGeometry geometry) => AshlandsWaterEngine.Refresh();

        private void PatchOne(Type patch)
        {
            try
            {
                _harmony!.PatchAll(patch);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[{Name}] Could not apply patch {patch.Name}: {ex}");
            }
        }

        private void Update()
        {
            AshlandsWaterEngine.Tick();

            if (Player.m_localPlayer != null)
            {
                IceFloeManager.Update(Time.deltaTime, Player.m_localPlayer.transform.position);
            }

            if (_dirty && Time.unscaledTime - _dirtyAt > 1.0f)
            {
                _dirty = false;
                SaveRuntimeConfig();
            }
        }

        // ------------------------------------------------------------------ lifecycle

        public override void OnWorldConfigLoaded(World world)
        {
            _frozenWarned = false;
            LoadRuntimeConfig();

            if (world == null || world.m_menu)
            {
                PolarWorldgen.Publish(PolarSnapshot.None);
                HeatMap.Publish(HeatState.None, "");
                ColdMap.Publish(ColdState.None, "");
                LavaMap.Publish(null, "");
                CalmSea.Apply(false);
                AshlandsWaterEngine.Legacy = false;
                AshlandsWaterEngine.HotSeaMoved = false;
                return;
            }

            // A Better Continents v11 / v12 world runs on the Better Continents plugin, which shapes its terrain: polar removal is OFF there (and no
            // polar file is written into the world's folder). Currents, ice, hazards and weather are runtime and still work.
            LegacyInfo legacy = LegacyContinents.Classify(world);
            _legacyWorld = legacy.IsLegacy;
            AshlandsWaterEngine.Legacy = _legacyWorld;       // Better Continents colours its own water
            if (_legacyWorld)
            {
                Debug.Log($"[{Name}] World '{world.m_name}' is a Better Continents world ({legacy}): polar removal stays off, BetterWorlds does not touch its terrain.");
                PolarWorldgen.Publish(PolarSnapshot.None);
                HeatMap.Publish(HeatState.None, "");              // Better Continents has its own heat map
                ColdMap.Publish(ColdState.None, "");              // and its own cold map
                LavaMap.Publish(null, "");                         // and lava map
                CalmSea.Apply(false);                              // and its own Deep North Water
                AshlandsWaterEngine.HotSeaMoved = false;
                AshlandsWaterEngine.TintDisabled = !OceansStudioTab.Config.AshlandsWaterEnabled;
                return;
            }

            LoadHazardMaps("world loaded", world.m_name);
            PolarWorldgen.Publish(ResolvePolarSnapshot(world));
            AshlandsWaterEngine.TintDisabled = !OceansStudioTab.Config.AshlandsWaterEnabled || PolarWorldgen.Current.RemoveAshlands;
            // The calm Deep North sea following the maps: opt-in per world (oceans_worldgen.json), patched only while such a world is loaded (after the cold map is published, which it reads).
            string calm = CalmSea.Apply(PolarWorldgen.Current.CalmSeaFollowsMaps);
            if (PolarWorldgen.Current.CalmSeaFollowsMaps) Debug.LogWarning($"[{Name}] World '{world.m_name}': {calm}");
        }

        /// <summary>
        /// Decides, once per world, whether the poles are removed. The decision is stored in the world's own profile
        /// (<c>oceans_worldgen.json</c>) the first time the world loads, so it can never change under an existing world.
        /// </summary>
        private PolarSnapshot ResolvePolarSnapshot(World world)
        {
            string? text = WorldConfigStore.ReadText(PolarWorldgen.FileName);
            if (text != null)
            {
                if (BetterJson.TryDeserialize<PolarWorldgenFile>(text, out var file, out string? error) && file != null)
                {
                    var loaded = new PolarSnapshot(file.RemoveAshlands, file.RemoveDeepNorth, file.DeepNorthCalmSea);
                    if (loaded.Any) Debug.Log($"[{Name}] World '{world.m_name}': polar removal active (Ashlands={loaded.RemoveAshlands}, Deep North={loaded.RemoveDeepNorth}).");
                    return loaded;
                }
                Debug.LogWarning($"[{Name}] {PolarWorldgen.FileName} is malformed ({error}); treating the poles as vanilla for this session.");
                return PolarSnapshot.None;
            }

            if (WorldConfigStore.IsRemoteClient)
            {
                // A server that sent no polar profile: never guess, a mismatch would desync the terrain.
                Debug.LogWarning($"[{Name}] The server did not send {PolarWorldgen.FileName}; using vanilla poles.");
                return PolarSnapshot.None;
            }

            // No snapshot yet. Only a world that is being CREATED now takes the poles from the template. A world that already existed (it has a
            // save, no oceans_worldgen.json: made by BetterWorlds 1.1.0 or earlier, or without this setting) keeps its poles: changing them now would cut its existing
            // land and locations in half.
            var cfg = OceansStudioTab.Config;
            bool isNew = WorldConfigStore.IsNewWorld;
            var snapshot = isNew ? new PolarSnapshot(cfg.RemoveAshlands, cfg.RemoveDeepNorth, cfg.DeepNorthCalmSeaFollowsMaps) : PolarSnapshot.None;
            if (!isNew)
            {
                Debug.Log($"[{Name}] World '{world.m_name}' already existed without a polar setting: its poles stay intact (polar removal only applies to worlds created after it was set). " +
                          (cfg.RemoveAshlands || cfg.RemoveDeepNorth ? "The oceans.json template asks for removal; that is ignored for this world." : ""));
            }
            // No file anywhere (this method only gets here when ReadText found none), so the world has no snapshot yet.
            string? dir = WorldConfigStore.ActiveWorldDir;
            if (dir != null && !WorldConfigStore.Exists(PolarWorldgen.FileName))
            {
                var file = new PolarWorldgenFile { RemoveAshlands = snapshot.RemoveAshlands, RemoveDeepNorth = snapshot.RemoveDeepNorth, DeepNorthCalmSea = snapshot.CalmSeaFollowsMaps };
                // InWorld is still false here, so this goes to the world's folder and is not blocked by the worldgen freeze.
                if (WorldConfigStore.WriteText(PolarWorldgen.FileName, BetterJson.ToJson(file, true)))
                {
                    Debug.Log($"[{Name}] World '{world.m_name}': saved the polar setting (Ashlands removed={snapshot.RemoveAshlands}, Deep North removed={snapshot.RemoveDeepNorth}) into its profile{(isNew ? " (new world)" : " (existing world, poles intact)")}.");
                }
            }
            return snapshot;
        }

        public override void OnWorldUnload()
        {
            IceFloeManager.ClearAll();
            PolarLocations.Restore();
            PolarWorldgen.Publish(PolarSnapshot.None);
            CalmSea.Apply(false);
            HeatMap.Publish(HeatState.None, "");
            ColdMap.Publish(ColdState.None, "");
            LavaMap.Publish(null, "");
            AshlandsWaterEngine.Reset();
            SwimmerDriftPatch.Reset();
            _dirty = false;
            _frozenWarned = false;
            _legacyWorld = false;
            AshlandsWaterEngine.Legacy = false;
        }

        public override void OnWorldLoaded()
        {
            AshlandsWaterEngine.Refresh();
        }

        private void OnDestroy()
        {
            WorldSize.Changed -= OnWorldSizeChanged;
            _harmony?.UnpatchSelf();
            CalmSea.Apply(false);
            IceFloeManager.ClearAll();
            PolarLocations.Restore();
            PolarWorldgen.Publish(PolarSnapshot.None);
            HeatMap.Publish(HeatState.None, "");
            ColdMap.Publish(ColdState.None, "");
            LavaMap.Publish(null, "");
            Debug.Log($"[{Name}] Unloaded.");
        }

        // ------------------------------------------------------------------ config

        public void OnExternalFileChanged(string relativePath, string fullPath)
        {
            string name = Path.GetFileName(relativePath);
            if (name.Equals(ConfigFile, StringComparison.OrdinalIgnoreCase))
            {
                Debug.Log($"[{Name}] {ConfigFile} changed on disk; reloading.");
                LoadRuntimeConfig();
            }
            else if ((name.Equals(HeatMap.FileName, StringComparison.OrdinalIgnoreCase) || name.Equals(ColdMap.FileName, StringComparison.OrdinalIgnoreCase)
                      || name.Equals(LavaMap.FileName, StringComparison.OrdinalIgnoreCase) || name.Equals(MapCfg.FileName, StringComparison.OrdinalIgnoreCase)) && WorldConfigStore.InWorld)
            {
                // heatmap.png, coldmap.png, lavamap.png and the cfg's Heatmap / Coldmap Scale are worldgen inputs: frozen with the world, taken again in design mode (the Director's pipeline then rebuilds the biomes)
                if (!_legacyWorld && !ReloadFrozen) LoadHazardMaps(name + " changed", null);
                else if (!_frozenWarned && !_legacyWorld)
                {
                    _frozenWarned = true;
                    Debug.LogWarning($"[{Name}] {name} changed, but the heat, cold and lava maps are frozen with the world (a world keeps the maps it was created with). They are read again the next time " +
                                     "the world loads; turn on design mode (F7 > Utilities) to take them while it runs.");
                }
            }
            else if (name.Equals(PolarWorldgen.FileName, StringComparison.OrdinalIgnoreCase) && WorldConfigStore.InWorld)
            {
                if (!_legacyWorld && !ReloadFrozen)
                {
                    // Design mode: the file was changed by a host / admin edit that is being pushed to everybody. Republish; the Director's pipeline rebuilds.
                    ReloadPolarFromStore();
                }
                else if (!_frozenWarned)
                {
                    _frozenWarned = true;
                    Debug.LogWarning($"[{Name}] {PolarWorldgen.FileName} changed, but the polar setting is frozen with the world. It is read the next time the world loads.");
                }
            }
        }

        /// <summary>
        /// Is oceans_worldgen.json frozen against RELOADING? <see cref="WorldConfigStore.WorldgenLocked"/>, except on a remote client in a design-mode world:
        /// it only ever reads the server's copy, so a changed file there is the server's design update and every client must take it (as Lands / Mountains do).
        /// </summary>
        private static bool ReloadFrozen => WorldConfigStore.WorldgenLocked && !(WorldConfigStore.IsRemoteClient && DesignModeBridge.Active);

        /// <summary>
        /// Reads the world's heat map (<c>heatmap.png</c> and the cfg's <c>Heatmap Scale</c>), cold map (<c>coldmap.png</c>, <c>Coldmap Scale</c>) and lava map (<c>lavamap.png</c>, worlds created by 0.11.2
        /// or later) and publishes them for the Ashlands and Deep North predicates and the Ashlands ground. Without a map the game's own Ashlands (Deep North) apply, or, on a world created by 0.11.2 or later, the painted biome map where it has an opinion. The pictures are decoded here, on the
        /// main thread, while the world's config loads: the worker threads that ask <c>IsAshlands</c> / <c>IsDeepnorth</c> only ever read the published states. <paramref name="worldName"/> is set on a world
        /// load (null for a reload), when a template map that this world never adopted is worth a line.
        /// </summary>
        private static void LoadHazardMaps(string why, string? worldName)
        {
            MapCfg cfg;
            MapSquare square;
            try
            {
                cfg = MapCfg.ForWorld();
                square = MapSquare.Resolve(cfg);
            }
            catch (Exception ex)
            {
                HeatMap.Publish(HeatState.None, "");
                ColdMap.Publish(ColdState.None, "");
                LavaMap.Publish(null, "");
                Debug.LogWarning($"[BetterOceans] The heat, cold and lava maps could not be set up ({ex.Message}); the game's own Ashlands, Deep North and lava apply.");
                return;
            }

            try
            {
                byte[]? bytes = WorldConfigStore.ReadBytes(HeatMap.FileName);
                HeatState state = HeatMap.Build(cfg, square, bytes, out string text, out string? problem);
                if (problem != null) Debug.LogWarning($"[BetterOceans] Heat map: {problem}");
                HeatMap.Publish(state, text);
                if (text.Length > 0) Debug.Log($"[BetterOceans] Heat map ({why}): {text}.");
                else if (worldName != null) NoteTemplateNotAdopted(HeatMap.FileName, worldName, "the game's own Ashlands");
            }
            catch (Exception ex)
            {
                HeatMap.Publish(HeatState.None, "");
                Debug.LogWarning($"[BetterOceans] The heat map could not be set up ({ex.Message}); the game's own Ashlands apply.");
            }

            try
            {
                byte[]? bytes = WorldConfigStore.ReadBytes(ColdMap.FileName);
                ColdState state = ColdMap.Build(cfg, square, bytes, out string text, out string? problem);
                if (problem != null) Debug.LogWarning($"[BetterOceans] Cold map: {problem}");
                ColdMap.Publish(state, text);
                if (text.Length > 0) Debug.Log($"[BetterOceans] Cold map ({why}): {text}.");
                else if (worldName != null) NoteTemplateNotAdopted(ColdMap.FileName, worldName, "the game's own Deep North");
            }
            catch (Exception ex)
            {
                ColdMap.Publish(ColdState.None, "");
                Debug.LogWarning($"[BetterOceans] The cold map could not be set up ({ex.Message}); the game's own Deep North applies.");
            }

            try
            {
                byte[]? bytes = WorldConfigStore.ReadBytes(LavaMap.FileName);
                LavaMapData? lava = LavaMap.Build(square, bytes, MapsWorldFlags.Current.LavaMap, out string text, out string? problem);
                if (problem != null) Debug.LogWarning($"[BetterOceans] Lava map: {problem}");
                LavaMap.Publish(lava, text);
                if (text.Length > 0) Debug.Log($"[BetterOceans] Lava map ({why}): {text}.");
                else if (worldName != null) NoteTemplateNotAdopted(LavaMap.FileName, worldName, "the game's own lava");
            }
            catch (Exception ex)
            {
                LavaMap.Publish(null, "");
                Debug.LogWarning($"[BetterOceans] The lava map could not be set up ({ex.Message}); the game's own lava applies.");
            }

            if (worldName != null)
            {
                MapsWorldFlags flags = MapsWorldFlags.Current;
                bool painted = PaintedHazards.Source != null;
                Debug.Log($"[BetterOceans] World '{worldName}': hazards follow the painted biome map where there is no heat / cold map: " +
                          (!flags.HazardsFollowBiomeMap ? "no (a world made before BetterWorlds 0.11.2 keeps the game's own rings)" : painted ? "yes" : "yes, but the world has no biome map") + ".");
            }
            // The water's colours follow the world's hot sea wherever something moves it off the game's ring: the heat map, or Expand World Data's own Ashlands (its GetAshlandsOceanGradient). The painted
            // Ashlands do not move the hot sea (the ocean gradient does not follow the biome map, as in Better Continents 10), so they leave the colours to the game's ring, which is where the sea boils.
            AshlandsWaterEngine.HotSeaMoved = HeatMap.Current.Active || EwdBiomes.Installed;
            AshlandsWaterEngine.Refresh();
        }

        /// <summary>
        /// A map that sits in the templates (BepInEx/config/BetterWorlds) but not in this world's profile: the maps are frozen with a world, and only a world CREATED after the template was there adopts it.
        /// That is the most common reason for "my heat map does nothing", so it is said plainly, once per world load. Host and single player (a client always uses the server's maps).
        /// </summary>
        private static void NoteTemplateNotAdopted(string fileName, string worldName, string what)
        {
            try
            {
                if (WorldConfigStore.IsRemoteClient) return;
                string? dir = WorldConfigStore.ActiveWorldDir;
                if (dir == null || File.Exists(Path.Combine(dir, fileName))) return;
                if (!File.Exists(Path.Combine(WorldConfigStore.GlobalDir, fileName))) return;
                Debug.LogWarning($"[BetterOceans] {fileName} is in the templates ({WorldConfigStore.GlobalDir}) but not in world '{worldName}': a world keeps the maps it was created with, and only a NEW world " +
                                 $"adopts the templates, so {what} apply here. To use it in this world, copy it into {dir} (or use 'Adopt global templates' in F7 > Utilities) and load the world again.");
            }
            catch { /* a note only */ }
        }

        /// <summary>Reads oceans.json through the config store. A malformed file keeps the last good config.</summary>
        public static void LoadRuntimeConfig()
        {
            string? json = WorldConfigStore.ReadText(ConfigFile);
            if (json == null)
            {
                ApplyConfig(new OceanConfig());
                return;
            }
            if (OceanConfig.TryParse(json, out var config, out string? error))
            {
                ApplyConfig(config);
            }
            else
            {
                Debug.LogWarning($"[BetterOceans] {ConfigFile} could not be parsed ({error}); keeping the previous settings.");
            }
        }

        public static void ApplyConfig(OceanConfig config)
        {
            OceansStudioTab.Config = config;
            PushRuntime(rebuildStreams: true);
        }

        /// <summary>Copies the working config into the live patch / engine statics (called every time the UI changes something).</summary>
        public static void PushRuntime(bool rebuildStreams)
        {
            var config = OceansStudioTab.Config;
            ShipDriftPatch.Enabled = config.CurrentsEnabled;
            ShipDriftPatch.Strength = config.ShipDriftFactor;
            SwimmerDriftPatch.Enabled = config.CurrentsEnabled;
            SwimmerDriftPatch.DriftFactor = config.SwimmerDriftFactor;
            WeatherLink.Enabled = config.WeatherCurrentsEnabled;
            WeatherLink.StormSurgePeak = config.StormSurgeMultiplier;

            var fs = CurrentField.ActiveSettings;
            if (fs.WaterLevel <= 0f) fs = FieldSettings.Defaults;
            fs.MaxSpeed = config.MaxCurrentSpeed;
            fs.TidePeriodSeconds = config.TidePeriodSeconds;
            fs.TideAmplitude = config.TideAmplitude;
            fs.CoastalStrength = config.CoastalStrength;
            if (rebuildStreams) fs.Streams = StreamData.Build(config.CurrentStreams);
            // Ice floes take their drift from the field at generation time; regenerate them when the field changes.
            if (rebuildStreams || Math.Abs(CurrentField.ActiveSettings.MaxSpeed - fs.MaxSpeed) > 1e-4f) IceFloeManager.InvalidateCells();
            CurrentField.ActiveSettings = fs;

            HazardTogglePatch.SwimmerHeatEnabled = config.BoilingDamageSwimmers;
            HazardTogglePatch.ShipHeatEnabled = config.BoilingDamageShips;

            bool tintOff = !config.AshlandsWaterEnabled || PolarWorldgen.Current.RemoveAshlands;
            if (AshlandsWaterEngine.TintDisabled != tintOff)
            {
                AshlandsWaterEngine.TintDisabled = tintOff;
                AshlandsWaterEngine.Refresh();
            }

            DeepNorthPolarEngine.Enabled = config.DeepNorthPolarEnabled;
            DeepNorthPolarEngine.HypothermiaEnabled = config.DeepNorthHypothermiaEnabled;

            IceFloeManager.Enabled = config.DeepNorthPolarEnabled && config.DeepNorthPackIceEnabled;
            IceFloeManager.Density = config.DeepNorthIceDensity;
            IceFloeManager.DriftSpeed = config.DeepNorthIceDriftSpeed;
            IceFloeManager.HullDamageEnabled = config.DeepNorthIceHullDamage;
            IceFloeManager.HullDamageMultiplier = config.DeepNorthIceDamageMultiplier;
        }

        private static void ReloadPolarFromStore()
        {
            string? text = WorldConfigStore.ReadText(PolarWorldgen.FileName);
            if (text == null) return;
            if (BetterJson.TryDeserialize<PolarWorldgenFile>(text, out var file, out string? error) && file != null)
            {
                PolarWorldgen.Publish(new PolarSnapshot(file.RemoveAshlands, file.RemoveDeepNorth, file.DeepNorthCalmSea));
                AshlandsWaterEngine.TintDisabled = !OceansStudioTab.Config.AshlandsWaterEnabled || file.RemoveAshlands;
                AshlandsWaterEngine.Refresh();
                PolarLocations.Restore();   // locations are decided again the next time the generator runs (as in ApplyLivePolar)
                string calm = CalmSea.Apply(file.DeepNorthCalmSea);
                if (file.DeepNorthCalmSea) Debug.LogWarning($"[{ModName}] {calm}");
            }
            else
            {
                Debug.LogWarning($"[BetterOceans] {PolarWorldgen.FileName} could not be read ({error}); keeping the current polar setting.");
            }
        }

        /// <summary>
        /// DESIGN MODE only: changes the polar removal of the loaded world live. Writes the world's oceans_worldgen.json, republishes the snapshot
        /// the worker-thread patches read, then tells the Director which area changed so it rebuilds biomes, terrain and the affected zones.
        /// Returns a message for the UI (empty on success).
        /// </summary>
        public static string ApplyLivePolar(bool removeAshlands, bool removeDeepNorth)
        {
            if (_legacyWorld) return "This world runs on Better Continents; its poles cannot be changed from here.";
            if (!DesignModeBridge.Active || !DesignModeBridge.CanEdit) return "Design mode is off (or you are not the host / an admin): the poles are fixed once a world exists.";
            if (!StudioAuthority.CanEditConfig) return "Host / admin only.";

            PolarSnapshot before = PolarWorldgen.Current;
            if (before.RemoveAshlands == removeAshlands && before.RemoveDeepNorth == removeDeepNorth) return "";

            var file = new PolarWorldgenFile { RemoveAshlands = removeAshlands, RemoveDeepNorth = removeDeepNorth, DeepNorthCalmSea = before.CalmSeaFollowsMaps };
            if (!WorldConfigStore.WriteText(PolarWorldgen.FileName, BetterJson.ToJson(file, true)))
                return "Could not save the polar setting (see the log); nothing changed.";

            PolarWorldgen.Publish(new PolarSnapshot(removeAshlands, removeDeepNorth, before.CalmSeaFollowsMaps));
            AshlandsWaterEngine.TintDisabled = !OceansStudioTab.Config.AshlandsWaterEnabled || removeAshlands;
            AshlandsWaterEngine.Refresh();
            PolarLocations.Restore();   // locations are decided again the next time the generator runs

            // The area that changed: the ring of every toggle that flipped.
            bool ashChanged = before.RemoveAshlands != removeAshlands, dnChanged = before.RemoveDeepNorth != removeDeepNorth;
            DesignModeBridge.NotifyWorldgenChanged(ModName, new[] { PolarWorldgen.FileName }, PolarWorldgen.RingBounds(ashChanged, dnChanged));
            Debug.Log($"[{ModName}] Design mode: polar removal changed live (Ashlands removed={removeAshlands}, Deep North removed={removeDeepNorth}).");
            return "";
        }

        /// <summary>
        /// DESIGN MODE only, on the machine that runs the world: switches the calm Deep North sea following the maps (<see cref="CalmSea"/>) for the loaded world. Writes oceans_worldgen.json (the poles
        /// as they are), switches the patch here and sends the file to every player as data only (their game switches the same way; no terrain, biome or zone is rebuilt: the calm sea moves no ground).
        /// Returns a message for the UI (empty on success).
        /// </summary>
        public static string ApplyLiveCalmSea(bool follow)
        {
            if (_legacyWorld) return "This world runs on Better Continents; its own Deep North Water setting decides its calm sea.";
            if (!DesignModeBridge.Active || !DesignModeBridge.CanEdit) return "Design mode is off (or you are not the host / an admin): the calm sea is fixed once a world exists.";
            if (WorldConfigStore.IsRemoteClient) return "Only the machine that runs the world switches this (the host, or the server's oceans_worldgen.json before the world loads).";
            PolarSnapshot before = PolarWorldgen.Current;
            if (before.CalmSeaFollowsMaps == follow) return "";
            var file = new PolarWorldgenFile { RemoveAshlands = before.RemoveAshlands, RemoveDeepNorth = before.RemoveDeepNorth, DeepNorthCalmSea = follow };
            if (!WorldConfigStore.WriteText(PolarWorldgen.FileName, BetterJson.ToJson(file, true)))
                return "Could not save the setting (see the log); nothing changed.";
            PolarWorldgen.Publish(new PolarSnapshot(before.RemoveAshlands, before.RemoveDeepNorth, follow));
            string line = CalmSea.Apply(follow);
            try { WorldDataPush.Push(new[] { PolarWorldgen.FileName }, ModName); }
            catch (Exception ex) { Debug.LogWarning($"[{ModName}] The calm-sea setting could not be sent to the players ({ex.Message}); they get it when they join again."); }
            Debug.LogWarning($"[{ModName}] Design mode: {line}");
            return "";
        }

        /// <summary>Called by the studio tab after an edit; the file is written ~1 s after the last change.</summary>
        public static void MarkDirty()
        {
            _dirty = true;
            _dirtyAt = Time.unscaledTime;
        }

        private static void SaveRuntimeConfig()
        {
            if (!StudioAuthority.CanEditConfig) return;
            // false is normal: a remote client cannot change the server's file.
            WorldConfigStore.WriteText(ConfigFile, OceansStudioTab.Config.ToJson());
        }
    }
}
