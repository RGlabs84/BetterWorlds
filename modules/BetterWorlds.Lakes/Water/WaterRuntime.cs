// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using BetterWorlds.Director.Core;
using BetterWorlds.Lakes.Core;
using BetterWorlds.Lakes.Rivers;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>One lake's runtime state on this machine: the lake record, its built objects, the shape it was built from.</summary>
    internal sealed class WaterLakeRt
    {
        public WaterLake L = null!;
        /// <summary>At or under 30.2 m: the sea's own water, no body is built.</summary>
        public bool IsSea;
        /// <summary>A body is wanted: lakes on, the basin mode, not the sea, no Tarn.</summary>
        public bool Wanted;
        /// <summary>A builder has run or is running (the objects in <see cref="Owned"/> exist or are being made).</summary>
        public bool Built;
        public LakeBodyBuilder? Builder;
        public List<UnityEngine.Object> Owned = new List<UnityEngine.Object>();
        /// <summary>The shape this lake is built from, or the last one the service delivered.</summary>
        public LakeShape? Shape;
        public string? Failed;
        public int VisualTiles, Boxes;
        public float PaintedLevel;
        public long AutoStamp = long.MinValue;
        public bool AutoLogged;
    }

    /// <summary>
    /// Everything that builds and runs lake water on this machine (the controller Tarn's Plugin.Update was): streams the lakes in as the player comes near and drops them behind,
    /// time-sliced; follows level changes; hands the shape work to <see cref="ShapeService"/>; plans and builds streams; runs the map paint, the sound and the drain; and keeps the
    /// disc bodies of <see cref="ElevatedWaterBody"/> as the fallback. Main thread only. A dedicated server builds no water objects (no listener), but keeps shapes for the clearing
    /// and the drain.
    /// </summary>
    internal static class WaterRuntime
    {
        internal enum BodyMode : byte { Off, Basin, Disc }

        public const string TarnGuid = "com.raveniron.tarn";

        public static readonly List<WaterLakeRt> Lakes = new List<WaterLakeRt>();
        private static readonly Dictionary<string, WaterLakeRt> ById = new Dictionary<string, WaterLakeRt>(StringComparer.Ordinal);
        private static WaterLakeRt? building;
        // what the last ApplyConfig / Start saw of lakes.json, to classify the next change against
        private static Dictionary<string, LakeSig> appliedSigs = new Dictionary<string, LakeSig>(StringComparer.Ordinal);
        private static GlobalSig appliedGlobal;
        private static float passTimer, warmTimer, autoTimer, streamsTimer, providerTimer;
        private static bool streamsDirty;
        private static bool subscribed, errorLogged, discFallbackLogged, tarnLogged, modeResolved;

        public static bool Active { get; private set; }
        public static BodyMode Mode { get; private set; } = BodyMode.Off;
        public static bool TarnPresent { get; private set; }

        public static bool DrainOn => LakeRuntime.Config.LakeDrainageEnabled;
        public static float DrainTimeScale => LakeRuntime.Config.DrainageTimeScale;
        public static float RefillPerHour => LakeRuntime.Config.RefillPerHour;

        public static WaterLakeRt? Find(string id) => ById.TryGetValue(id, out WaterLakeRt? rt) ? rt : null;

        public static bool IsDedicated => ZNet.instance != null && ZNet.instance.IsDedicated();

        // ------------------------------------------------------------------ lifecycle

        /// <summary>The world is loaded (OnWorldLoaded): make the lake records, choose the body mode, hook the events.</summary>
        public static void Start()
        {
            Stop();
            Active = true;
            LakeConfig cfg = LakeRuntime.Config;
            TarnPresent = DetectTarn();
            WaterAccess.DepthScale = cfg.DepthScale;
            ShapeService.GroundSource = NaturalGround;
            Subscribe();
            Sync(cfg, null);
            RememberApplied(cfg);
            modeResolved = false;
            ResolveMode();
            ReplaceStreams();
            WaterClearing.Rebuild();
            WaterProvider.Refresh();
            MapWater.Dirty = true;
            Log.Info($"water: {Lakes.Count} lake(s), bodies '{Mode}'{(TarnPresent ? " (Tarn is installed: no lake or stream water is built here)" : "")}, {RiverSet.Current.Describe()}");
        }

        /// <summary>The world is being left (OnWorldUnload): destroy every object, cancel every job, forget everything.</summary>
        public static void Stop()
        {
            if (subscribed)
            {
                ShapeService.Ready -= OnShapeReady;
                StreamPlanService.Planned -= OnPlanned;
                RiverSet.Published -= OnRiversPublished;
                DesignMode.Applied -= OnDesignApplied;
                subscribed = false;
            }
            foreach (WaterLakeRt rt in Lakes) LakeBodyBuilder.Destroy(rt.Owned);
            Lakes.Clear();
            ById.Clear();
            building = null;
            StreamBuilder.Reset();
            ShapeService.Clear();
            StreamPlanService.Clear();
            ShapeService.GroundSource = () => null;
            WaterAccess.Reset();
            WaterLayers.Reset();
            WaterTemplate.Reset();
            LakeSound.Reset();
            MapWater.Reset();
            DrainService.Reset();
            WaterClearing.Reset();
            ClearBedsCommand.Reset();
            Active = false;
            Mode = BodyMode.Off;
            passTimer = warmTimer = autoTimer = streamsTimer = providerTimer = 0f;
            WaterProvider.Reset();
            streamsDirty = false;
            errorLogged = discFallbackLogged = tarnLogged = modeResolved = false;
        }

        private static void Subscribe()
        {
            if (subscribed) return;
            ShapeService.Ready += OnShapeReady;
            StreamPlanService.Planned += OnPlanned;
            RiverSet.Published += OnRiversPublished;
            DesignMode.Applied += OnDesignApplied;
            subscribed = true;
        }

        private static bool DetectTarn()
        {
            try { return BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(TarnGuid); }
            catch (Exception) { return false; }
        }

        /// <summary>The natural ground of the live world generator (river carve suppressed by the callers), or null when there is no world. Thread-safe.</summary>
        private static Func<float, float, float>? NaturalGround()
        {
            WorldGenerator? wg = WorldGenerator.instance;
            if (wg == null) return null;
            return (x, z) => wg.GetHeight(x, z);
        }

        // ------------------------------------------------------------------ the lake list

        /// <summary>Makes the lake records from lakes.json (keeps the runtime level and cut of lakes in <paramref name="previous"/> that are still there).</summary>
        private static void Sync(LakeConfig cfg, List<WaterLakeRt>? previous)
        {
            Lakes.Clear();
            ById.Clear();
            foreach (LakeDefinition d in cfg.Lakes)
            {
                var rt = new WaterLakeRt { L = WaterLakes.From(d, cfg), IsSea = WaterLakes.IsSea(d) };
                rt.PaintedLevel = rt.L.Level;
                if (previous != null)
                {
                    WaterLakeRt? old = previous.Find(p => p.L.Id == d.Id);
                    if (old != null && old.L.MapLevel == rt.L.MapLevel && DrainService.IsAuthority)
                    {
                        rt.L.Level = old.L.Level; rt.L.Flow = old.L.Flow;
                        if (old.L.HasCut) rt.L.SetCut(old.L.CutX, old.L.CutZ, old.L.CutFloor, old.L.CutWidth); else rt.L.ClearCut();
                    }
                }
                Lakes.Add(rt);
                ById[d.Id] = rt;
            }
            RefreshWanted();
        }

        private static void RefreshWanted()
        {
            LakeConfig cfg = LakeRuntime.Config;
            foreach (WaterLakeRt rt in Lakes) rt.Wanted = Mode == BodyMode.Basin && cfg.ElevatedLakesEnabled && !rt.IsSea && !TarnPresent;
        }

        // ------------------------------------------------------------------ mode

        /// <summary>Basin when the zone's water template exists and lakes are on; disc when asked for or when the template is missing; off when lakes are off or Tarn is installed.</summary>
        private static void ResolveMode()
        {
            LakeConfig cfg = LakeRuntime.Config;
            BodyMode want;
            if (!cfg.ElevatedLakesEnabled) want = BodyMode.Off;
            else if (TarnPresent)
            {
                want = BodyMode.Off;
                if (!tarnLogged)
                {
                    tarnLogged = true;
                    Log.Warn("Tarn (com.raveniron.tarn) is installed: BetterWorlds builds no lake or stream water and clears no beds, so the two never draw the same lake twice. It still carves rivers. " +
                             "To move Tarn's lakes into lakes.json run: python3 tools/lake-designer/lake_cli.py from-tarn <world>.txt, then remove the Tarn plugin.");
                }
            }
            else if (cfg.DiscBodies) want = BodyMode.Disc;
            else if (IsDedicated) want = BodyMode.Basin;                       // a dedicated server builds nothing, but keeps the shapes
            else
            {
                if (ZoneSystem.instance == null) return;                        // not yet: ask again next frame
                if (WaterTemplate.Get() != null) want = BodyMode.Basin;
                else
                {
                    want = BodyMode.Disc;
                    if (!discFallbackLogged) { discFallbackLogged = true; Log.Warn("The zone's water template was not found: lakes are drawn as discs (LakeBodies \"disc\"), and boats do not float on them only if the game moved the WaterVolume layer."); }
                }
            }
            if (modeResolved && want == Mode) return;
            BodyMode was = Mode;
            Mode = want;
            modeResolved = true;
            RefreshWanted();
            if (was == Mode) return;
            if (was == BodyMode.Basin || was == BodyMode.Off) { /* nothing of the other kind exists */ }
            if (Mode != BodyMode.Basin) DropAll();
            if (Mode == BodyMode.Disc && !IsDedicated) LakeRuntime.Respawn();
            else if (Mode != BodyMode.Disc) LakeRuntime.ClearSpawned();
            WaterClearing.Rebuild();
            MapWater.Dirty = true;
        }

        // ------------------------------------------------------------------ per frame

        public static void Update(float dt)
        {
            if (!Active) return;
            try
            {
                ShapeService.Pump();
                StreamPlanService.Pump();
                LakeSound.Update(dt);
                StreamBuilder.Update(dt);
                DrainService.Tick(dt);
                MapWater.Tick(Lakes, Mode == BodyMode.Basin);
                ClearBedsCommand.Tick(WaterSettings.BudgetMs);
                if (!modeResolved) ResolveMode();

                WaterClearing.Tick(dt);
                Warm(dt);
                Build();

                passTimer += dt;
                if (passTimer >= 0.25f) { passTimer = 0f; Streaming(); }
                streamsTimer += dt;
                if (streamsDirty && streamsTimer >= 1f) { streamsTimer = 0f; streamsDirty = false; ReplaceStreams(); }
                autoTimer += dt;
                if (autoTimer >= 1f) { autoTimer = 0f; PlanAuto(); }
                providerTimer += dt;
                if (providerTimer >= 1f) { providerTimer = 0f; WaterProvider.Refresh(); }
            }
            catch (Exception ex)
            {
                if (!errorLogged) { errorLogged = true; Log.Error($"water update failed (logged once): {ex}"); }
            }
        }

        /// <summary>Where the player is (or the camera): lakes build around it. False on a dedicated server (nothing is drawn there).</summary>
        internal static bool ListenerPosition(out Vector3 p)
        {
            if (Player.m_localPlayer != null) { p = Player.m_localPlayer.transform.position; return true; }
            Camera? cam = Camera.main;
            if (cam != null && SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null) { p = cam.transform.position; return true; }
            p = default;
            return false;
        }

        private static readonly List<Vector3> Refs = new List<Vector3>();

        /// <summary>Every position lakes should be ready around: the local player and, on a server, every peer.</summary>
        internal static List<Vector3> Watchers()
        {
            Refs.Clear();
            if (Player.m_localPlayer != null) Refs.Add(Player.m_localPlayer.transform.position);
            if (ZNet.instance != null && ZNet.instance.IsServer())
                foreach (ZNetPeer peer in ZNet.instance.GetPeers()) Refs.Add(peer.GetRefPos());
            return Refs;
        }

        /// <summary>Shapes the lakes near any player ahead of time, so zone generation and the builder find them ready (Tarn's LakeBeds.Warm).</summary>
        private static void Warm(float dt)
        {
            warmTimer += dt;
            if (warmTimer < 0.5f) return;
            warmTimer = 0f;
            if (Mode != BodyMode.Basin) return;
            List<Vector3> refs = Watchers();
            if (refs.Count == 0) return;
            foreach (WaterLakeRt rt in Lakes)
            {
                if (!rt.Wanted) continue;
                float best = WarmRange;
                foreach (Vector3 p in refs) best = Mathf.Min(best, rt.L.DistanceTo(p.x, p.z));
                if (best >= WarmRange) continue;
                LakeShape? s = ShapeService.TryGet(rt.L, best);
                if (s != null) rt.Shape = s;
            }
        }

        public const float WarmRange = 640f;

        private static void Build()
        {
            if (building == null || building.Builder == null) { building = null; return; }
            WaterLakeRt rt = building;
            var sw = Stopwatch.StartNew();
            bool done;
            try { done = rt.Builder!.Step(sw, WaterSettings.BudgetMs); }
            catch (Exception ex)
            {
                Log.Error($"building lake '{rt.L.Id}' failed: {ex}");
                rt.Failed = ex.Message;
                DropLake(rt);
                rt.Built = true;                // do not retry every pass
                building = null;
                return;
            }
            if (!done) return;
            LakeBodyBuilder b = rt.Builder!;
            building = null;
            rt.Builder = null;
            if (b.Failed != null)
            {
                rt.Failed = b.Failed;
                LakeBodyBuilder.Destroy(rt.Owned);
                rt.Built = true;
                return;
            }
            rt.VisualTiles = b.VisualTiles; rt.Boxes = b.Boxes;
            rt.PaintedLevel = rt.L.Level;
        }

        /// <summary>Twice-a-second pass: drop the lakes behind the player, start the nearest lake in range, and build one stream chunk.</summary>
        private static void Streaming()
        {
            if (!ListenerPosition(out Vector3 at)) return;      // a dedicated server draws nothing
            if (Mode != BodyMode.Basin || TarnPresent) return;
            float build = WaterSettings.Range, drop = build + 150f;
            foreach (WaterLakeRt rt in Lakes)
                if (rt.Built && rt != building && rt.L.DistanceTo(at.x, at.z) > drop) DropLake(rt);
            if (building == null)
            {
                WaterLakeRt? next = null;
                float nd = build;
                foreach (WaterLakeRt rt in Lakes)
                {
                    if (!rt.Wanted || rt.Built || rt.Failed != null) continue;
                    float d = rt.L.DistanceTo(at.x, at.z);
                    if (d < nd) { nd = d; next = rt; }
                }
                if (next != null)
                {
                    LakeShape? s = ShapeService.TryGet(next.L, nd);
                    if (s != null)
                    {
                        next.Shape = s;
                        StartBuild(next, s);
                    }
                }
            }
            if (building == null) StreamBuilder.Pass(at, build);
        }

        private static void StartBuild(WaterLakeRt rt, LakeShape shape)
        {
            WaterVolume? tpl = WaterTemplate.Get();
            if (tpl == null) { rt.Failed = "no zone water template"; rt.Built = true; return; }
            var b = new LakeBodyBuilder(rt.L, shape, tpl);
            rt.Builder = b;
            rt.Owned = b.Owned;                 // the builder's list is the lake's list from now on (so a level change moves a half-built lake too)
            building = rt;
            rt.Built = true;
        }

        /// <summary>Destroys a lake's objects and forgets its builder; the shape's heights are let go. The lake stays in the list and is built again when the player returns.</summary>
        public static void DropLake(WaterLakeRt rt)
        {
            if (building == rt) building = null;
            LakeBodyBuilder.Destroy(rt.Owned);
            rt.Builder = null;
            rt.Built = false;
            rt.VisualTiles = rt.Boxes = 0;
            StreamBuilder.Remove(AutoId(rt.L.Id));
            rt.AutoStamp = long.MinValue;
            ShapeService.ReleaseHeights(rt.L.Id);
        }

        private static void DropAll()
        {
            foreach (WaterLakeRt rt in new List<WaterLakeRt>(Lakes)) DropLake(rt);
            building = null;
        }

        // ------------------------------------------------------------------ level changes (the drain, a live push)

        /// <summary>
        /// A lake's surface moved: its built water moves with it at once, and every metre it is reshaped (dropped, to be built again by the stream pass at the new level). Its streams are
        /// planned again when its level moved.
        /// </summary>
        public static void ChangeLevel(WaterLakeRt rt, float level)
        {
            float d = level - rt.L.Level;
            if (d == 0f) return;
            rt.L.Level = level;
            Move(rt.Owned, d);
            LakeShape? s = rt.Shape;
            bool reshape = s != null && s.Done && Mathf.Abs(s.FloodLevel - level) > ShapeService.LevelTolerance;
            if (reshape || rt.Failed != null)
            {
                DropLake(rt);
                rt.Failed = null;
                rt.Shape = null;
                MapWater.Dirty = true;
            }
            else if (Mathf.Abs(level - rt.PaintedLevel) >= 0.5f) { rt.PaintedLevel = level; MapWater.Dirty = true; }
            streamsDirty = true;
        }

        private static void Move(List<UnityEngine.Object> owned, float d)
        {
            foreach (UnityEngine.Object o in owned)
            {
                if (!(o is GameObject go) || go == null) continue;
                go.transform.position += Vector3.up * d;
                foreach (WaterVolume wv in go.GetComponentsInChildren<WaterVolume>(true))
                    if (WaterAccess.Tiles.TryGetValue(wv, out WaterAccess.Tile? t) && t != null) t.Centre = new Vector3(t.Centre.x, t.Centre.y + d, t.Centre.z);
            }
        }

        // ------------------------------------------------------------------ config reload

        private static void RememberApplied(LakeConfig cfg)
        {
            appliedSigs = new Dictionary<string, LakeSig>(StringComparer.Ordinal);
            foreach (LakeDefinition d in cfg.Lakes) appliedSigs[d.Id] = WaterLakes.Sig(d);
            appliedGlobal = WaterLakes.Global(cfg);
        }

        /// <summary>
        /// lakes.json changed (a live push, the Studio's debounced save, a drain save): move what moved, rebuild what changed, keep the rest (WATER-DESIGN 3.8). The change is
        /// classified against what the last call saw.
        /// </summary>
        public static void ApplyConfig()
        {
            if (!Active) return;
            LakeConfig now = LakeRuntime.Config;
            GlobalSig og = appliedGlobal;
            LakeDiff diff = LakeConfigDiff.Classify(new List<LakeSig>(appliedSigs.Values), og, WaterLakes.Sigs(now), WaterLakes.Global(now));
            RememberApplied(now);
            if (diff.IsEmpty) return;
            WaterAccess.DepthScale = now.DepthScale;
            if (diff.AllWater)
            {
                var previous = new List<WaterLakeRt>(Lakes);
                DropAll();
                Sync(now, previous);
                modeResolved = false;
                ResolveMode();
                ReplaceStreams();
                WaterClearing.Rebuild();
                if (og.LakeBedClearing != now.LakeBedClearing || og.DiscBodies != now.DiscBodies || og.ElevatedLakes != now.ElevatedLakesEnabled) WaterClearing.PaintEverywhere();
                MapWater.Dirty = true;
                if (LakeRuntime.Config.DiscBodies || Mode == BodyMode.Disc) LakeRuntime.Respawn();
                Log.Info($"water: lakes.json changed a setting for all water; {Lakes.Count} lake(s) are rebuilt as the player comes near");
                return;
            }
            if (diff.DepthChanged) WaterAccess.Reapply();
            foreach (string id in diff.Removed)
            {
                WaterLakeRt? rt = Find(id);
                if (rt == null) continue;
                WaterClearing.PaintChanged(BoxRect(rt.L));
                DropLake(rt); ShapeService.Invalidate(id);
                Lakes.Remove(rt); ById.Remove(id);
            }
            foreach (string id in diff.Added)
            {
                LakeDefinition? d = now.Lakes.Find(x => x.Id == id);
                if (d == null) continue;
                var rt = new WaterLakeRt { L = WaterLakes.From(d, now), IsSea = WaterLakes.IsSea(d) };
                rt.PaintedLevel = rt.L.Level;
                Lakes.Add(rt); ById[id] = rt;
                WaterClearing.PaintChanged(BoxRect(rt.L));
            }
            foreach (string id in diff.Rebuild)
            {
                LakeDefinition? d = now.Lakes.Find(x => x.Id == id);
                WaterLakeRt? rt = Find(id);
                if (d == null || rt == null) continue;
                WaterClearing.PaintChanged(BoxRect(rt.L));
                DropLake(rt); ShapeService.Invalidate(id);
                rt.L = WaterLakes.From(d, now);
                WaterClearing.PaintChanged(BoxRect(rt.L));
                rt.IsSea = WaterLakes.IsSea(d);
                rt.Failed = null; rt.Shape = null;
                rt.PaintedLevel = rt.L.Level;
            }
            foreach (string id in diff.Levels)
            {
                LakeDefinition? d = now.Lakes.Find(x => x.Id == id);
                WaterLakeRt? rt = Find(id);
                if (d == null || rt == null) continue;
                if (d.Cut != null) rt.L.SetCut(d.Cut.X, d.Cut.Z, d.Cut.Floor, d.Cut.Width); else rt.L.ClearCut();
                ChangeLevel(rt, d.CurrentLevel);
            }
            foreach (string id in diff.Streams)
            {
                LakeDefinition? d = now.Lakes.Find(x => x.Id == id);
                WaterLakeRt? rt = Find(id);
                if (d == null || rt == null) continue;
                rt.L.Name = d.Name; rt.L.HasWaterfall = d.HasWaterfall; rt.L.HasRiverOutlet = d.HasRiverOutlet; rt.L.HasOutletPos = d.HasOutletPos; rt.L.OutletX = d.OutletPos.x; rt.L.OutletZ = d.OutletPos.z;
                StreamBuilder.Remove(AutoId(id));
                rt.AutoStamp = long.MinValue;
            }
            RefreshWanted();
            if (diff.Removed.Count + diff.Added.Count + diff.Rebuild.Count + diff.Streams.Count > 0) streamsDirty = true;
            if (diff.Removed.Count + diff.Added.Count + diff.Rebuild.Count > 0) { WaterClearing.Rebuild(); MapWater.Dirty = true; }
            if (diff.ClearingOnly) { WaterClearing.Rebuild(); if (og.LakeBedClearing != now.LakeBedClearing) WaterClearing.PaintEverywhere(); }
            if (Mode == BodyMode.Disc) DiscSync(diff, now);
            if (diff.Levels.Count != 1 || diff.Added.Count + diff.Removed.Count + diff.Rebuild.Count + diff.Streams.Count > 0)
                Log.Info($"water: lakes.json changed: {diff.Added.Count} added, {diff.Removed.Count} removed, {diff.Rebuild.Count} reshaped, {diff.Levels.Count} level change(s), {diff.Streams.Count} stream change(s)");
        }

        /// <summary>Disc bodies: a level moves the disc, anything else respawns them (a disc is cheap).</summary>
        private static void DiscSync(LakeDiff diff, LakeConfig now)
        {
            if (diff.Added.Count + diff.Removed.Count + diff.Rebuild.Count + diff.Streams.Count > 0) { LakeRuntime.Respawn(); return; }
            foreach (string id in diff.Levels)
            {
                LakeDefinition? d = now.Lakes.Find(x => x.Id == id);
                if (d != null) LakeRuntime.FindBody(id)?.SetLevel(d.CurrentLevel);
            }
        }

        // ------------------------------------------------------------------ events

        private static void OnShapeReady(string id, LakeShape shape)
        {
            WaterLakeRt? rt = Find(id);
            if (rt != null) rt.Shape = shape;
            WaterClearing.ShapeReady(id, shape);
            streamsDirty = true;             // an authored stream that starts in this lake can now be cut at its shore
        }

        private static void OnRiversPublished(RiverSet set)
        {
            if (!Active) return;
            streamsDirty = true;
            streamsTimer = 1f;
            WaterClearing.Rebuild();
            MapWater.Dirty = true;
        }

        private static void OnDesignApplied(string summary)
        {
            if (!Active) return;
            // the generator changed: every shape and every built piece of water came from the old ground
            ShapeService.InvalidateAll();
            foreach (WaterLakeRt rt in Lakes) { DropLake(rt); rt.Shape = null; rt.Failed = null; }
            streamsDirty = true;
            streamsTimer = 1f;
            WaterClearing.Rebuild();
            MapWater.Dirty = true;
        }

        // ------------------------------------------------------------------ streams

        private static string AutoId(string lakeId) => "~auto-" + lakeId;
        private static readonly HashSet<string> PlannedIds = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Plans every authored stream (rivers.json) again and replaces the built plans; streams that are gone are removed.</summary>
        private static void ReplaceStreams()
        {
            if (!Active) return;
            RiverSet set = RiverSet.Current;
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            bool draw = Mode == BodyMode.Basin && !TarnPresent && !IsDedicated;
            if (draw)
            {
                foreach (River r in set.Rivers)
                {
                    if (r.Kind != RiverKind.Stream || !r.Enabled) continue;
                    wanted.Add(r.Id);
                    if (r.NoGroove)
                    {
                        River rr = r;
                        RiverSettings rs = set.Settings;
                        float sea = set.SeaLevel;
                        long stamp = Stamp(r);
                        StreamPlanService.Request(new StreamPlanService.Job
                        {
                            Key = "ground:" + r.Id, Stamp = stamp,
                            Work = (ground, ct) => StreamPlanner.FromRiverOnGround(rr, rs, ground, sea, ct),
                            Done = plan => { if (Active && RiverSet.Current.Find(rr.Id) != null) StreamBuilder.Set(plan); }
                        });
                        continue;
                    }
                    WaterLake? source = null;
                    LakeShape? shape = null;
                    if (r.SourceLink is ("lake", string lid) && ById.TryGetValue(lid, out WaterLakeRt? srt))
                    {
                        source = srt.L;
                        shape = ShapeService.TryGet(srt.L, srt.L.DistanceTo(0f, 0f));
                    }
                    StreamPlan? plan = StreamPlanner.FromRiver(r, set.Settings, source, shape, set.SeaLevel);
                    if (plan != null && plan.Valid) StreamBuilder.Set(plan);
                }
            }
            foreach (string id in PlannedIds)
                if (!wanted.Contains(id)) StreamBuilder.Remove(id);
            PlannedIds.Clear();
            foreach (string id in wanted) PlannedIds.Add(id);
        }

        private static long Stamp(River r)
        {
            unchecked
            {
                long h = 1469598103934665603L;
                foreach (RiverPoint p in r.Points) { h = (h ^ FloatBits.Of(p.X)) * 1099511628211L; h = (h ^ FloatBits.Of(p.Z)) * 1099511628211L; }
                return h;
            }
        }

        /// <summary>Automatic streams (lakes.json AutoStreams): Tarn's walk from the outlet of every built lake that may drain and has no authored stream of its own.</summary>
        private static void PlanAuto()
        {
            LakeConfig cfg = LakeRuntime.Config;
            if (!cfg.AutoStreams || Mode != BodyMode.Basin || TarnPresent || IsDedicated || !cfg.RiversAndWaterfallsEnabled) return;
            RiverSet set = RiverSet.Current;
            foreach (WaterLakeRt rt in Lakes)
            {
                if (!rt.Built || rt.Builder != null || rt.Shape == null || !rt.Shape.Done || !rt.L.HasRiverOutlet) continue;
                if (HasAuthoredStream(set, rt.L.Id)) continue;
                WaterLake l = rt.L;
                var st = new StreamSettings { Width = cfg.AutoStreamWidth, Depth = cfg.AutoStreamDepth, MaxLength = cfg.AutoStreamMaxLength, FallSlope = set.Settings.FallSlope };
                long stamp = AutoStampOf(l, rt.Shape, st);
                if (stamp == rt.AutoStamp) continue;
                if (StreamPlanService.IsPending(AutoId(l.Id))) continue;
                var others = new List<LakeBoxRef>();
                foreach (WaterLakeRt o in Lakes) if (o != rt && !o.IsSea) others.Add(new LakeBoxRef(o.L.Id, o.L.MinX, o.L.MinZ, o.L.MaxX, o.L.MaxZ, o.L.Level));
                WaterLake copy = l.Copy();
                LakeShape shape = rt.Shape;
                LakeBoxRef[] oa = others.ToArray();
                float sea = set.SeaLevel;
                rt.AutoStamp = stamp;
                StreamPlanService.Request(new StreamPlanService.Job
                {
                    Key = AutoId(l.Id), Stamp = stamp,
                    Work = (ground, ct) => StreamPlanner.FromLake(copy, shape, st, ground, oa, sea, ct)
                });
            }
        }

        private static bool HasAuthoredStream(RiverSet set, string lakeId)
        {
            foreach (River r in set.Rivers)
                if (r.Kind == RiverKind.Stream && r.Enabled && r.SourceLink is ("lake", string id) && id == lakeId) return true;
            return false;
        }

        private static long AutoStampOf(WaterLake l, LakeShape s, StreamSettings st)
        {
            unchecked
            {
                long h = s.Key;
                h = (h ^ (long)Mathf.Round(l.Level * 20f)) * 1099511628211L;
                h = (h ^ (l.HasCut ? 1L : 0L)) * 1099511628211L;
                if (l.HasCut) { h = (h ^ (long)Mathf.Round(l.CutX)) * 1099511628211L; h = (h ^ (long)Mathf.Round(l.CutZ)) * 1099511628211L; h = (h ^ (long)Mathf.Round(l.CutFloor * 20f)) * 1099511628211L; }
                h = (h ^ FloatBits.Of(st.Width)) * 1099511628211L;
                h = (h ^ FloatBits.Of(st.Depth)) * 1099511628211L;
                h = (h ^ FloatBits.Of(st.MaxLength)) * 1099511628211L;
                return h;
            }
        }

        private static void OnPlanned(string key, long stamp, StreamPlan plan)
        {
            if (!key.StartsWith("~auto-", StringComparison.Ordinal)) return;
            string lakeId = key.Substring("~auto-".Length);
            WaterLakeRt? rt = Find(lakeId);
            if (rt == null || !rt.Built) return;
            if (!plan.Valid)
            {
                StreamBuilder.Remove(key);
                if (!rt.AutoLogged) { rt.AutoLogged = true; Log.Info($"streams: lake '{lakeId}' has no automatic stream: {plan.Why}"); }
                return;
            }
            plan.Id = key;
            StreamBuilder.Set(plan);
            Log.Info($"streams: lake '{lakeId}' runs out through ({plan.Points[0].x:0}, {plan.Points[0].z:0}): {plan.Length:0} m, drops {plan.Drop:0} m, {plan.Runs.Count} fall(s), ends {plan.End}");
        }

        // ------------------------------------------------------------------ edits from the console and the tab

        /// <summary>A lake was added to (or replaced in) the loaded config: make its record and build it as the player comes near.</summary>
        public static void AddOrReplaceLake(LakeDefinition d)
        {
            if (!Active) return;
            WaterLakeRt? old = Find(d.Id);
            if (old != null) { DropLake(old); ShapeService.Invalidate(d.Id); Lakes.Remove(old); ById.Remove(d.Id); }
            var rt = new WaterLakeRt { L = WaterLakes.From(d, LakeRuntime.Config), IsSea = WaterLakes.IsSea(d) };
            rt.PaintedLevel = rt.L.Level;
            Lakes.Add(rt); ById[d.Id] = rt;
            RefreshWanted();
            WaterClearing.Rebuild();
            if (old != null) WaterClearing.PaintChanged(BoxRect(old.L));
            WaterClearing.PaintChanged(BoxRect(rt.L));
            MapWater.Dirty = true;
            streamsDirty = true;
        }

        private static Rect BoxRect(WaterLake l) => new Rect(l.MinX - 16f, l.MinZ - 16f, l.MaxX - l.MinX + 32f, l.MaxZ - l.MinZ + 32f);

        /// <summary>A lake was removed from the loaded config.</summary>
        public static void RemoveLake(string id)
        {
            WaterLakeRt? rt = Find(id);
            if (rt == null) return;
            DropLake(rt);
            ShapeService.Invalidate(id);
            Lakes.Remove(rt); ById.Remove(id);
            WaterClearing.Rebuild();
            WaterClearing.PaintChanged(BoxRect(rt.L));
            MapWater.Dirty = true;
            streamsDirty = true;
        }

        /// <summary>The Studio changed a lake's numbers: the lake is rebuilt from its definition (shape inputs) or just moved (level).</summary>
        public static void LakeEdited(LakeDefinition d, bool shapeChanged)
        {
            WaterLakeRt? rt = Find(d.Id);
            if (rt == null) { AddOrReplaceLake(d); return; }
            if (shapeChanged) { AddOrReplaceLake(d); return; }
            if (d.Cut != null) rt.L.SetCut(d.Cut.X, d.Cut.Z, d.Cut.Floor, d.Cut.Width); else rt.L.ClearCut();
            rt.L.Name = d.Name; rt.L.HasWaterfall = d.HasWaterfall; rt.L.HasRiverOutlet = d.HasRiverOutlet; rt.L.HasOutletPos = d.HasOutletPos; rt.L.OutletX = d.OutletPos.x; rt.L.OutletZ = d.OutletPos.z;
            ChangeLevel(rt, d.CurrentLevel);
        }

        /// <summary>Tells the runtime that rivers.json was republished (or that streams must be planned again).</summary>
        public static void StreamsChanged() { streamsDirty = true; streamsTimer = 1f; }

        // ------------------------------------------------------------------ saving

        /// <summary>Copies every lake's level and cut into the definitions (lakes.json is written from them) and writes the file. Authority only.</summary>
        public static void SaveLevels()
        {
            if (WorldConfigStore.IsRemoteClient || !WorldConfigStore.InWorld) return;
            WriteBack();
            LakeRuntime.Save(out _);
        }

        /// <summary>
        /// Copies the runtime level and cut into the definitions (lakes.json is written from them) - for the lakes whose definition the Studio has NOT changed since the last
        /// apply; a level the user just typed is not overwritten with the old runtime level.
        /// </summary>
        public static void WriteBack()
        {
            LakeConfig cfg = LakeRuntime.Config;
            foreach (WaterLakeRt rt in Lakes)
            {
                LakeDefinition? d = cfg.Lakes.Find(x => x.Id == rt.L.Id);
                if (d == null) continue;
                if (appliedSigs.TryGetValue(d.Id, out LakeSig sig) && sig.CurrentLevel == d.CurrentLevel && sig.WaterLevel == d.WaterLevel) WaterLakes.WriteBack(rt.L, d);
            }
        }

        // ------------------------------------------------------------------ text for the console and the tab

        public static string StatusLine(WaterLakeRt rt)
        {
            if (rt.IsSea) return "at or under the sea: the sea's own water";
            if (rt.Failed != null) return "FAILED: " + rt.Failed;
            if (rt.Builder != null) return "building";
            if (rt.Built) return $"built: {rt.L.Level:0.00} m, {rt.VisualTiles} tile(s), {rt.Boxes} box(es)";
            LakeShape? s = ShapeService.Latest(rt.L.Id);
            ShapeState st = ShapeService.Status(rt.L, out string? err);
            if (st == ShapeState.Failed) return "shape failed: " + err;
            if (st == ShapeState.Queued || st == ShapeState.Running) return "shaping";
            return s != null && s.Done ? "not built (" + s.Describe() + ")" : "not built";
        }
    }
}
