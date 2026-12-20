using System;
using System.Collections.Generic;
using BepInEx;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Routes.Core;
using BetterWorlds.Routes.Roads;
using BetterWorlds.Routes.UI;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Routes
{
    [BepInPlugin(ModGUID, ModName, ModVersion)]
    [BepInDependency("com.wubarrk.betterworlds", BepInDependency.DependencyFlags.HardDependency)]
    public class BetterRoutesModule : BetterWorldsModuleBase, IRouteDirector, IStudioTab, ILiveSyncable
    {
        public const string ModGUID = "com.wubarrk.betterworlds.routes";
        public const string ModName = "BetterRoutes";
        public const string ModVersion = "0.11.0";   // this module's own version (CONTRACT A5.6): the csproj <Version> agrees; never derived from the Director's

        public override string Id => ModName;
        public override string Name => "Better Routes & Highways";
        public override string Version => ModVersion;
        public override int Priority => 60;

        // IStudioTab delegation
        private readonly RoutesStudioTab _studioTab = new();
        public string TabTitle => _studioTab.TabTitle;
        public int TabOrder => _studioTab.TabOrder;
        public void DrawTab(Rect clientArea) => _studioTab.DrawTab(clientArea);
        public void DrawSceneGizmos() => _studioTab.DrawSceneGizmos();

        // ILiveSyncable
        public string[] WatchedExtensions => [".json"];

        // IsOnRoad cache (the on-load routes; the world-generation roads answer from the road field)
        private List<RouteCarverEngine.Seg2> _roadSegs = new();
        private int _roadSegsVersion = -1;

        private Harmony? _harmony;

        protected override void Awake()
        {
            RouteState.Log = Logger;
            RouteState.Host = this;
            base.Awake();
        }

        public override void OnDirectorAwake()
        {
            // routes.json: carved on load into the TerrainComp; edited by the host / admin any time and kept with the world. A synced runtime file, so remote clients see the
            // same (read-only) routes in the overlay. Nothing is written until the user edits a route.
            WorldConfigStore.RegisterSyncedFile(RouteState.ConfigFileName, affectsWorldgen: false);
            // roads.json: part of world generation (paint, tree clearing, an optional earthwork, evaluated wherever terrain is built). A worldgen file: frozen with the world,
            // sent inline in the join profile, rewritten only in design mode.
            WorldConfigStore.RegisterSyncedFile(RoadState.ConfigFileName, affectsWorldgen: true);
            // clearmask.clear: a Tarn clear mask (trees kept off the marked squares); a binary worldgen file the server provides to clients like a map.
            WorldConfigStore.RegisterSyncedFile(ClearBitmapSource.FileName, affectsWorldgen: true);
            // A regenerated zone must be carved again (the per-zone "done" set forgets it).
            ZoneRegenerator.ZonesReset += RouteAutoCarver.OnZonesReset;
            // A worldgen edit that moves the ground a carved road follows: its profile is resolved again before the terrain stage.
            DesignMode.ChangeAccepted += RoadState.OnChangeAccepted;

            _harmony = new Harmony(ModGUID);
            foreach (Type patch in new[] { typeof(RoadCarvePatch), typeof(RoadAltBiomeGuard), typeof(RoadConsolePatch) })
            {
                try { _harmony.PatchAll(patch); }
                catch (Exception ex) { Logger.LogError($"[{Name}] Harmony patch {patch.Name} failed: {ex.Message}"); }
            }
            RoadConsole.Register();

            Logger.LogInfo($"[{Name}] Ready. roads.json roads are part of world generation (painted, kept clear of trees, optionally carved) on every machine that builds terrain; " +
                           "routes.json roads are carved on demand (Studio > Routes) into the chunks loaded on the host. Bridges are a local preview only.");
        }

        private void Update()
        {
            _studioTab.Poll();
            RouteAutoCarver.Tick(this);
            RoadState.Tick();
        }

        private void OnDestroy()
        {
            ZoneRegenerator.ZonesReset -= RouteAutoCarver.OnZonesReset;
            DesignMode.ChangeAccepted -= RoadState.OnChangeAccepted;
            BridgePlacerEngine.ClearBridges();
            _harmony?.UnpatchSelf();
        }

        public override void OnWorldConfigLoaded(World world)
        {
            ResetAll();
            RouteState.Reload("world config");
            RoadState.BeginWorld(world);
        }

        public override void OnWorldInit(WorldGenerator worldGen)
        {
            RoadState.OnWorldInit(worldGen);
        }

        public override void OnWorldUnload()
        {
            ResetAll();
            RoadState.EndWorld();
        }

        private void ResetAll()
        {
            StopAllCoroutines();
            RouteAutoCarver.Reset();
            BridgePlacerEngine.ClearBridges();
            RouteState.Reset();
            _studioTab.ResetState();
            _roadSegsVersion = -1;
        }

        public void OnExternalFileChanged(string relativePath, string fullPath)
        {
            if (string.Equals(relativePath, RoadState.ConfigFileName, StringComparison.OrdinalIgnoreCase))
            {
                RoadState.OnFileChanged();
                return;
            }
            if (!string.Equals(relativePath, RouteState.ConfigFileName, StringComparison.OrdinalIgnoreCase)) return;
            RouteState.Reload("live edit");
        }

        // IRouteDirector
        public bool IsOnRoad(float wx, float wz, out float roadWidth)
        {
            if (RoadField.Current.IsOnRoad(wx, wz, out roadWidth)) return true;
            if (_roadSegsVersion != RouteState.Version)
            {
                var segs = new List<RouteCarverEngine.Seg2>();
                foreach (RoutePath r in RouteState.Config.Routes)
                {
                    if (r == null || !r.Enabled) continue;
                    List<Vector3> profile = r.BuildProfile(16f);
                    for (int i = 0; i < profile.Count - 1; i++)
                        segs.Add(new RouteCarverEngine.Seg2(profile[i], profile[i + 1], Mathf.Max(0.5f, r.Width * 0.5f)));
                }
                _roadSegs = segs;
                _roadSegsVersion = RouteState.Version;
            }
            return RouteCarverEngine.IsOnRoad(_roadSegs, wx, wz, out roadWidth);
        }
    }
}
