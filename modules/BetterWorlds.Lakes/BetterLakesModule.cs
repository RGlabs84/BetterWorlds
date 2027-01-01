using System;
using System.Collections.Generic;
using BepInEx;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Lakes.Core;
using BetterWorlds.Lakes.Patches;
using BetterWorlds.Lakes.Rivers;
using BetterWorlds.Lakes.UI;
using BetterWorlds.Lakes.Water;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Lakes
{
    /// <summary>
    /// BetterLakes: real water at any height (WATER-DESIGN). Lakes made of vanilla's own sea tiles and swim boxes in the basin the ground makes (boats float, you swim, the map shows them),
    /// sea-level rivers and streams with waterfalls carved into the terrain from rivers.json, trench drainage decided by the server, bed clearing, and the fast lake-merge patch.
    ///
    /// lakes.json belongs to the WORLD (read through <see cref="WorldConfigStore"/>): lakes exist only in the world they were made for, are saved there on every change, are provided by
    /// the server to clients, and are destroyed when the world unloads. It is a runtime file, not a worldgen input, so it stays editable while a world's terrain is frozen.
    /// rivers.json is a WORLDGEN file (rivers carve the terrain): synced in the join profile, frozen with the world, editable in design mode.
    ///
    /// The lake water and the stream water are derived from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk, used with permission); the river carve and rivers.json are BetterWorlds' own.
    /// </summary>
    [BepInPlugin(ModGUID, ModName, ModVersion)]
    [BepInDependency("com.wubarrk.betterworlds", BepInDependency.DependencyFlags.HardDependency)]
    public class BetterLakesModule : BetterWorldsModuleBase, IStudioTab, ILiveSyncable, ILakeProvider, IWaterProvider
    {
        public const string ModGUID = "com.wubarrk.betterworlds.lakes";
        public const string ModName = "BetterLakes";
        public const string ModVersion = "0.11.0";   // this module's own version (CONTRACT A5.6): the csproj <Version> agrees; never derived from the Director's

        public override string Id => ModName;
        public override string Name => "Better Lakes & Rivers";
        public override string Version => ModVersion;
        public override int Priority => 40;

        // IStudioTab delegation (the Rivers tab is registered separately)
        private readonly LakesStudioTab _studioTab = new();
        private readonly RiversStudioTab _riversTab = new();
        public string TabTitle => _studioTab.TabTitle;
        public int TabOrder => _studioTab.TabOrder;
        public void DrawTab(Rect clientArea) => _studioTab.DrawTab(clientArea);
        public void DrawSceneGizmos() => _studioTab.DrawSceneGizmos();

        // ILiveSyncable
        public string[] WatchedExtensions => [".json"];

        private Harmony? _harmony;

        internal static BetterLakesModule? Instance { get; private set; }

        /// <summary>One line for the Utilities tab and the log: which patches took.</summary>
        internal static string PatchStatus { get; private set; } = "not patched yet";

        private bool _riversFrozenWarned;
        private readonly Dictionary<string, float> _waterfallRetry = new();

        protected override void Awake()
        {
            Instance = this;
            base.Awake();
        }

        public override void OnDirectorAwake()
        {
            base.OnDirectorAwake();

            // lakes.json is a runtime file (editable on a frozen world), provided to clients by the server; rivers.json shapes the terrain, so it is a worldgen file.
            WorldConfigStore.RegisterSyncedFile(LakeRuntime.FileName, false);
            WorldConfigStore.RegisterSyncedFile(RiverFile.FileName, true);
            WaterSettings.Bind(Config);

            _harmony = new Harmony(ModGUID);
            var problems = new List<string>();
            foreach ((Type type, string what) in new[]
            {
                (typeof(WorldGenLakeMergePatch), "fast lake merge"),
                (typeof(Patch_LakeBasins_GetBiomeHeight), "lake basin carve"),
                (typeof(Patch_Rivers_GetBiomeHeight), "river carve"),
                (typeof(Patch_DetectWaterDepth), "lake depth shading"),
                (typeof(Patch_SetupMaterial), "swim-box material skip"),
                (typeof(Patch_MapGenerated), "map (generated)"),
                (typeof(Patch_MapLoaded), "map (loaded)"),
                (typeof(WaterCommands.Patch_Terminal_InitTerminal), "console command"),
            })
            {
                try { _harmony.PatchAll(type); }
                catch (Exception ex) { problems.Add(what); Log.Error($"Could not apply the {what} patch: {ex}"); }
            }
            PatchStatus = problems.Count == 0 ? "all patches applied" : "PATCH PROBLEM: " + string.Join(", ", problems) + " (see the BepInEx log)";

            ModuleRegistry.RegisterStudioTab(_riversTab);
            WaterCommands.Register();

            Log.Info("Initialized: lakes in their real basin, rivers and streams from rivers.json, trench drainage, bed clearing, fast spatial lake merge.");
        }

        // ---------------------------------------------------------------- lifecycle

        private static bool IsBetterContinentsWorld(World? world)
        {
            if (world == null || world.m_menu) return false;
            try { return LegacyContinents.Classify(world).Kind != LegacyKind.None; }
            catch (Exception ex)
            {
                Log.Warn($"Could not classify '{world.m_name}' for Better Continents: {ex.Message}");
                return false;
            }
        }

        public override void OnWorldConfigLoaded(World world)
        {
            LakeRuntime.ClearSpawned();
            _waterfallRetry.Clear();
            _riversFrozenWarned = false;
            CarveProof.Reset();

            string? text = WorldConfigStore.ReadText(LakeRuntime.FileName);
            bool ok = LakeRuntime.LoadText(text, null, out string message);
            LakeRuntime.DetectTemplateOrigin(text, world.m_menu);
            if (ok && WorldConfigStore.IsNewWorld && !world.m_menu && !WorldConfigStore.IsRemoteClient && LakeRuntime.ClearRuntimeMarksForNewWorld(out int dugMarks, out int clearedLakes))
            {
                // Excavated / Cut are runtime state of the world they happened in; this world's profile is a copy of the templates, so nothing was dug here yet. Cleared and saved once.
                bool saved = WorldConfigStore.WriteText(LakeRuntime.FileName, LakeRuntime.Config.ToJson());
                string what = dugMarks > 0
                    ? $"lakes: {dugMarks} lake(s) arrived marked as dug; a new world has no dug bowl yet, so that mark was cleared. Use Excavate in the Lakes tab to dig them."
                    : $"lakes: {clearedLakes} lake(s) arrived with a drain cut; a new world starts with every lake full, so it was cleared.";
                if (dugMarks > 0 && clearedLakes > dugMarks) what += $" ({clearedLakes - dugMarks} stale drain cut(s) were cleared too.)";
                Log.Info(what + (saved ? "" : " (lakes.json could not be saved; see the log.)"));
            }

            // Better Continents v11/v12 world: BC10 has its own lake merge, so the MergePoints patch falls back to vanilla for this world, and BC10 owns the terrain, so no river is carved.
            // Evaluated here ONCE (the patch reads the flag, never classifies). Lake bodies and excavation through TerrainComp stay available.
            LakeRuntime.LegacyWorld = IsBetterContinentsWorld(world);
            WorldGenLakeMergePatch.Enabled = LakeRuntime.Config.FastMergeEnabled && !LakeRuntime.LegacyWorld;
            if (LakeRuntime.LegacyWorld)
                Log.Info($"World '{world.m_name}' is a Better Continents world: the fast lake merge is off (BC10 merges lakes itself) and no river is carved; lakes and excavation work as usual.");
            string where = world.m_menu ? "Menu template" : "World '" + world.m_name + "'";
            if (ok) Log.Info($"{where}: {message}.");
            else Log.Error($"{where}: {message}. No lakes will be created until the file is fixed.");
            _studioTab.Reset();

            WaterProvider.Seed(LakeRuntime.Config);
            LoadRivers(world);
        }

        /// <summary>Reads rivers.json and publishes the immutable set the carve reads (before the generator pregenerates). Menu world, legacy world, missing or broken file: no river.</summary>
        private void LoadRivers(World world)
        {
            _riversTab.Reset();
            if (world.m_menu || LakeRuntime.LegacyWorld) { RiverSet.Publish(RiverSet.Empty); return; }
            string? text = WorldConfigStore.ReadText(RiverFile.FileName);
            if (string.IsNullOrWhiteSpace(text)) { RiverSet.Publish(RiverSet.Empty); Log.Info($"World '{world.m_name}': no rivers.json, no river is carved."); return; }
            if (!RiverFile.TryParse(text, WorldExtent.PlayableRadius(), LakeRefs(), RiversDesign.SeaLevel(), out RiverSet set, out RiverReport report))
            {
                // a world with a broken file must not silently reshape: no river until the file is fixed
                RiverSet.Publish(RiverSet.Empty);
                Log.Error($"World '{world.m_name}': rivers.json could not be read ({(report.Issues.Count > 0 ? report.Issues[0].Message : "unknown")}). No river is carved until the file is fixed.");
                return;
            }
            RiverSet.Publish(set);
            RiversDesign.ReportFrom(report);
            Log.Info($"World '{world.m_name}': rivers.json loaded: {set.Describe()} ({report.Summary()}).");
            LogIssues(report);
            if (set.IndexNote != null) Log.Warn(set.IndexNote);
        }

        private static void LogIssues(RiverReport report)
        {
            int shown = 0;
            foreach (RiverIssue i in report.Issues)
            {
                if (shown++ >= 20) { Log.Warn($"... and {report.Issues.Count - 20} more rivers.json issue(s)"); break; }
                if (i.Severity == IssueSeverity.Error) Log.Error("rivers.json: " + i); else Log.Warn("rivers.json: " + i);
            }
        }

        private static IReadOnlyList<LakeRef> LakeRefs()
        {
            var list = new List<LakeRef>();
            foreach (LakeDefinition d in LakeRuntime.Config.Lakes) list.Add(new LakeRef(d.Id, d.Center.x, d.Center.z, d.Radius));
            return list;
        }

        public override void OnWorldInit(WorldGenerator worldGen)
        {
            World? world = worldGen?.m_world;
            RefreshLegacy(world);
            // A player who joins a server: the game starts ZoneSystem (OnWorldLoaded) BEFORE the server's world and files arrive, so the water could not
            // start there and every lake, stream and fall stayed dry (New Dawn, 1 Jan 2027). Now the files are here: start it.
            if (world == null || world.m_menu || !WorldConfigStore.InWorld || !WorldConfigStore.IsRemoteClient || WaterRuntime.Active || ZoneSystem.instance == null) return;
            StartWater();
        }

        /// <summary>A remote client may only learn that this is a Better Continents world once the generator exists: look again (twice per world, never per call).</summary>
        private static void RefreshLegacy(World? world)
        {
            if (world == null || world.m_menu || LakeRuntime.LegacyWorld || !IsBetterContinentsWorld(world)) return;
            LakeRuntime.LegacyWorld = true;
            WorldGenLakeMergePatch.Enabled = false;
            RiverSet.Publish(RiverSet.Empty);
            LakeBasinSet.Clear();
            Log.Info($"World '{world.m_name}' turned out to be a Better Continents world: no river is carved and the fast lake merge is off.");
        }

        public override void OnWorldLoaded()
        {
            if (!WorldConfigStore.InWorld) return;
            RefreshLegacy(WorldGenerator.instance?.m_world);
            StartWater();
        }

        private static void StartWater()
        {
            RiversDesign.LoadWorking();
            WaterRuntime.Start();                      // also on a dedicated server: it keeps the shapes for the clearing and decides the drain, but builds no water objects
            if (LakeRuntime.Bodies.Count > 0) Log.Info($"Spawned {LakeRuntime.Bodies.Count} disc lake(s).");
        }

        public override void OnWorldUnload()
        {
            // Write whatever the idle timer has not written yet (pending slider edits, drained levels, the last lake deleted), THEN forget the world.
            LakeExcavator.Cancel();
            WaterRuntime.WriteBack();
            DrainService.Flush();
            WaterRuntime.Stop();
            MapWater.WorldLeft();
            LakeRuntime.FlushOnUnload(false);
            LakeRuntime.ClearAll();
            RiverSet.Publish(RiverSet.Empty);
            LakeBasinSet.Clear();
            WaterProvider.Reset();
            _riversTab.Reset();
            _waterfallRetry.Clear();
            _studioTab.Reset();
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
            RiverSet.Publish(RiverSet.Empty);
            WaterRuntime.Stop();
            LakeRuntime.ClearAll();
            Log.Info("Unloaded.");
        }

        // ---------------------------------------------------------------- per frame

        private void Update()
        {
            float dt = Time.deltaTime;

            foreach (WaterfallRibbon w in LakeRuntime.Waterfalls) w.Update(dt);
            LakeExcavator.Pump();
            LakeDesign.Pump();
            RiversDesign.Pump();
            string? proof = CarveProof.Take();
            if (proof != null) Log.Info(proof);

            if (WorldConfigStore.InWorld)
            {
                WaterRuntime.Update(dt);
                if (WaterRuntime.Mode == WaterRuntime.BodyMode.Disc && LakeRuntime.Config.Lakes.Count > 0) EnsureWaterfalls();
                else if (LakeRuntime.Waterfalls.Count > 0) { foreach (WaterfallRibbon w in LakeRuntime.Waterfalls) w.Destroy(); LakeRuntime.Waterfalls.Clear(); }
            }

            LakeRuntime.FlushIfIdle();
        }

        /// <summary>Disc lakes only: builds river ribbons for lakes that want one, as soon as the ground below their outlet is loaded. Basin lakes get real streams instead.</summary>
        private void EnsureWaterfalls()
        {
            if (!LakeRuntime.Config.RiversAndWaterfallsEnabled || ZNet.instance == null || ZNet.instance.IsDedicated()) return;
            foreach (LakeDefinition lake in LakeRuntime.Config.Lakes)
            {
                bool want = lake.HasWaterfall && lake.HasRiverOutlet && lake.HasOutletPos;
                bool have = false;
                foreach (WaterfallRibbon w in LakeRuntime.Waterfalls)
                    if (w.LakeId == lake.Id) { have = true; break; }

                if (!want)
                {
                    if (have) LakeRuntime.RemoveWaterfall(lake.Id);
                    continue;
                }
                if (have) continue;
                if (_waterfallRetry.TryGetValue(lake.Id, out float next) && Time.unscaledTime < next) continue;

                List<Vector3>? path = WaterfallPath.Build(lake);
                if (path == null)
                {
                    _waterfallRetry[lake.Id] = Time.unscaledTime + 3f;   // ground not loaded yet (or no slope): retry
                    continue;
                }
                var ribbon = new WaterfallRibbon { LakeId = lake.Id };
                ribbon.Spawn(path, Mathf.Clamp(lake.Radius * 0.08f, 3f, 12f));
                LakeRuntime.Waterfalls.Add(ribbon);
            }
        }

        // ---------------------------------------------------------------- file changes

        public void OnExternalFileChanged(string relativePath, string fullPath)
        {
            string name = System.IO.Path.GetFileName(relativePath);
            if (name.Equals(LakeRuntime.FileName, StringComparison.OrdinalIgnoreCase)) ReloadLakes();
            else if (name.Equals(RiverFile.FileName, StringComparison.OrdinalIgnoreCase)) ReloadRivers();
        }

        private void ReloadLakes()
        {
            string? text = WorldConfigStore.ReadText(LakeRuntime.FileName);
            if (text == null) return;

            LakeConfig previous = LakeRuntime.Config;
            if (!LakeRuntime.LoadText(text, previous, out string message))
            {
                Log.Error($"{message}. Keeping the last good lakes.");
                return;
            }
            WorldGenLakeMergePatch.Enabled = LakeRuntime.Config.FastMergeEnabled && !LakeRuntime.LegacyWorld;
            WaterRuntime.ApplyConfig();
            Log.Info($"Live reloaded lakes.json: {message}.");
        }

        /// <summary>Frozen against reloading? <see cref="WorldConfigStore.WorldgenLocked"/>, except on a remote client in a design-mode world, where a changed file is the server's update.</summary>
        private static bool RiversReloadFrozen => WorldConfigStore.WorldgenLocked && !(WorldConfigStore.IsRemoteClient && DesignActive);

        private static bool DesignActive { get { try { return DesignMode.Active; } catch (Exception) { return false; } } }

        private void ReloadRivers()
        {
            if (LakeRuntime.LegacyWorld) return;
            if (RiversReloadFrozen)
            {
                if (!_riversFrozenWarned)
                {
                    _riversFrozenWarned = true;
                    Log.Warn("rivers.json changed on disk but this world's terrain is frozen, so it was ignored. Turn on design mode (F7 > Utilities), or allow live worldgen edits there, " +
                             "or use 'Adopt global templates' and reload the world.");
                }
                return;
            }
            string? text = WorldConfigStore.ReadText(RiverFile.FileName);
            if (text == null)
            {
                if (RiverSet.Current.IsEmpty && RiverSet.Current.Rivers.Count == 0) return;
                RiverSet.Publish(RiverSet.Empty);
                Log.Info("rivers.json was removed: no river is carved.");
                return;
            }
            if (!RiverFile.TryParse(text, WorldExtent.PlayableRadius(), LakeRefs(), RiversDesign.SeaLevel(), out RiverSet set, out RiverReport report))
            {
                Log.Error($"rivers.json changed on disk but is not valid ({(report.Issues.Count > 0 ? report.Issues[0].Message : "unknown")}). Keeping the last good rivers.");
                return;
            }
            RiverSet.Publish(set);
            RiversDesign.ReportFrom(report);
            Log.Info($"Live reloaded rivers.json: {set.Describe()} ({report.Summary()}).");
            LogIssues(report);
            // A file that ARRIVED from the server is not announced again (the pipeline that pushed it rebuilds this client); outside design mode (an unlocked live edit) the loaded tiles are rebuilt.
            if (!DesignActive && WorldConfigStore.InWorld) TerrainEditHelper.InvalidateAndRebuildAllHeightmaps();
        }

        // ---------------------------------------------------------------- ILakeProvider

        /// <summary>True when (wx, wz) is on the water of an elevated lake; <paramref name="lakeLevel"/> is its current surface Y.</summary>
        public bool TryGetLakeLevel(float wx, float wz, out float lakeLevel)
        {
            if (WaterProvider.TryGetWater(wx, wz, out WaterHit hit) && hit.Kind == WaterKind.Lake)
            {
                lakeLevel = hit.SurfaceY;
                return true;
            }
            LakeIndexEntry[] index = LakeRuntime.Index;
            for (int i = 0; i < index.Length; i++)
            {
                float dx = wx - index[i].X, dz = wz - index[i].Z;
                if (dx * dx + dz * dz <= index[i].RadiusSq)
                {
                    lakeLevel = index[i].Level;
                    return true;
                }
            }
            lakeLevel = 0f;
            return false;
        }

        /// <summary>True when (wx, wz) is inside a lake's shore circle (where the bed is or will be dug) or on the bed the shape found.</summary>
        public bool IsOnLakeBed(float wx, float wz) => TryGetLakeLevel(wx, wz, out _);

        // ---------------------------------------------------------------- the water capability (WATER-DESIGN 3.12)

        /// <summary>Is there water at this point (a lake, a river, a stream)? Thread-safe on immutable snapshots. This is the Director's <c>IWaterProvider</c>.</summary>
        public bool TryGetWater(float wx, float wz, out WaterHit hit) => WaterProvider.TryGetWater(wx, wz, out hit);

        public bool IsInRiverChannel(float wx, float wz, float margin) => WaterProvider.IsInRiverChannel(wx, wz, margin);

        public int FindCrossings(IReadOnlyList<Vector2> polyline, List<WaterCrossing> into) => WaterProvider.FindCrossings(polyline, into);
    }

    /// <summary>Steepest-descent path from a lake's outlet down the loaded terrain, for the river ribbon of a DISC lake (the basin lakes get real streams).</summary>
    internal static class WaterfallPath
    {
        private const float Step = 5f;
        private const int MaxSteps = 60;

        /// <returns>Null while the ground below the outlet is not loaded or the outlet has no downhill (a flat outlet has nothing to flow down).</returns>
        public static List<Vector3>? Build(LakeDefinition lake)
        {
            float x = lake.OutletPos.x, z = lake.OutletPos.z;
            if (!Heightmap.GetHeight(new Vector3(x, 0f, z), out float ground)) return null;

            var path = new List<Vector3> { new Vector3(x, lake.CurrentLevel, z) };
            float y = lake.CurrentLevel;

            for (int i = 0; i < MaxSteps; i++)
            {
                float bestGround = ground;
                float bx = x, bz = z;
                for (int d = 0; d < 8; d++)
                {
                    float a = d * (Mathf.PI * 0.25f);
                    float nx = x + Mathf.Cos(a) * Step, nz = z + Mathf.Sin(a) * Step;
                    if (Heightmap.GetHeight(new Vector3(nx, 0f, nz), out float g) && g < bestGround - 0.02f)
                    {
                        bestGround = g;
                        bx = nx;
                        bz = nz;
                    }
                }
                if (bestGround >= ground - 0.02f) break;          // a basin: the river ends here
                x = bx; z = bz; ground = bestGround;
                y = Mathf.Min(y, ground + 0.3f);
                path.Add(new Vector3(x, y, z));
                if (ground <= 31f) break;                         // reached the sea
            }

            return path.Count >= 3 ? path : null;
        }
    }
}
