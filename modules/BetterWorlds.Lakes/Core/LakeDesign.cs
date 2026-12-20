using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Lakes.Core
{
    /// <summary>
    /// BetterLakes' side of design mode (CONTRACT.md ADDENDUM 2). A lake edit is saved to lakes.json a moment after you stop dragging; if design mode is on
    /// and this peer is the host / an admin, the save is announced to the Director's pipeline with the TIGHT world area of the lakes that changed
    /// (old and new position, out to the end of the shelf that the excavator shapes: 1.35 x radius), so only the zones around those lakes regenerate.
    /// What counts as a change is what shapes the ground and the water: position, radius, level, bed depth, "dug" and the lakes-on switch. The drained
    /// level (CurrentLevel), names and the river ribbon are runtime state and never trigger a regeneration.
    /// </summary>
    internal static class LakeDesign
    {
        public const string Module = "BetterLakes";

        private readonly struct Shape
        {
            public readonly float X, Z, Radius, Level, Bed;
            public readonly bool Excavated, HasBox;
            public readonly float BoxMinX, BoxMinZ, BoxMaxX, BoxMaxZ;
            public Shape(LakeDefinition l)
            {
                X = l.Center.x; Z = l.Center.z; Radius = l.Radius; Level = l.WaterLevel; Bed = l.BedDepth; Excavated = l.Excavated;
                HasBox = l.Box != null;
                BoxMinX = l.Box?.MinX ?? 0f; BoxMinZ = l.Box?.MinZ ?? 0f; BoxMaxX = l.Box?.MaxX ?? 0f; BoxMaxZ = l.Box?.MaxZ ?? 0f;
            }
            public bool Same(Shape o) => X == o.X && Z == o.Z && Radius == o.Radius && Level == o.Level && Bed == o.Bed && Excavated == o.Excavated
                                         && HasBox == o.HasBox && BoxMinX == o.BoxMinX && BoxMinZ == o.BoxMinZ && BoxMaxX == o.BoxMaxX && BoxMaxZ == o.BoxMaxZ;
            /// <summary>Same ground shape (everything the excavator digs from), whatever the "dug" flag says.</summary>
            public bool SameGround(Shape o) => X == o.X && Z == o.Z && Radius == o.Radius && Level == o.Level && Bed == o.Bed;
            /// <summary>Same footprint: the bowl covers the same circle, so a new dig overwrites every vertex the old one wrote.</summary>
            public bool SameFootprint(Shape o) => X == o.X && Z == o.Z && Radius == o.Radius;
            /// <summary>The ground the lake can change: its bowl's shelf, and - for a basin lake with a Box - the box the water may fill (the clearing keeps its bed free of trees).</summary>
            public WorldRect Rect()
            {
                WorldRect r = LakeAreas.OuterRect(X, Z, Radius);
                return HasBox ? WorldRect.Union(r, new WorldRect(BoxMinX, BoxMinZ, BoxMaxX, BoxMaxZ)) : r;
            }
        }

        /// <summary>A lake that was dug and then changed shape: its new bowl must be dug (and the old one put back) BEFORE the zones regenerate on the ground.</summary>
        private sealed class Redo
        {
            public LakeDefinition Lake = null!;
            public Shape Old;                   // the shape that is dug into the ground now (the earliest one if the lake is edited again while this is queued)
            public bool RestoreTried;
        }

        private static readonly List<Redo> RedoQueue = new();
        private static bool waiting;            // the announcement is held back until the ground is final
        private static WorldRect? waitingArea;

        private static readonly Dictionary<string, Shape> Baseline = new();
        private static string baselineGlobal = "";

        /// <summary>The file-wide settings that change what exists around a lake: lakes on, the body mode, the bed clearing.</summary>
        private static string GlobalKey(LakeConfig cfg) => $"{cfg.ElevatedLakesEnabled}|{cfg.LakeBodies}|{cfg.LakeBedClearing}|{cfg.LakeBedShore:0.##}";

        public static bool DesignActive { get { try { return DesignMode.Active; } catch { return false; } } }
        public static bool CanEdit { get { try { return DesignMode.CanEdit; } catch { return false; } } }

        /// <summary>Remember what the saved lakes look like; later edits are measured against this.</summary>
        public static void CaptureBaseline(LakeConfig cfg)
        {
            Baseline.Clear();
            foreach (LakeDefinition l in cfg.Lakes) Baseline[l.Id] = new Shape(l);
            baselineGlobal = GlobalKey(cfg);
        }

        public static void Reset()
        {
            Baseline.Clear();
            baselineGlobal = "";
            LastNotifyText = "";
            RedoQueue.Clear();
            waiting = false;
            waitingArea = null;
        }

        /// <summary>
        /// True when the lakes differ from the baseline in anything that shapes ground or water. <paramref name="area"/> is the union of the old and
        /// new outer rectangles of the lakes that changed (null when only the global lakes-on switch changed and no lake exists).
        /// </summary>
        public static bool Diff(LakeConfig cfg, out WorldRect? area)
        {
            area = null;
            bool changed = false;
            var seen = new HashSet<string>();
            foreach (LakeDefinition l in cfg.Lakes)
            {
                seen.Add(l.Id);
                var now = new Shape(l);
                if (Baseline.TryGetValue(l.Id, out Shape was))
                {
                    if (was.Same(now)) continue;
                    area = WorldRect.Union(area, WorldRect.Union(was.Rect(), now.Rect()));
                }
                else area = WorldRect.Union(area, now.Rect());      // a new lake
                changed = true;
            }
            foreach (KeyValuePair<string, Shape> kv in Baseline)
            {
                if (seen.Contains(kv.Key)) continue;
                area = WorldRect.Union(area, kv.Value.Rect());      // a deleted lake: its old place changes too
                changed = true;
            }
            if (baselineGlobal.Length > 0 && baselineGlobal != GlobalKey(cfg))
            {
                changed = true;
                foreach (LakeDefinition l in cfg.Lakes) area = WorldRect.Union(area, new Shape(l).Rect());
                foreach (KeyValuePair<string, Shape> kv in Baseline) area = WorldRect.Union(area, kv.Value.Rect());
            }
            return changed;
        }

        /// <summary>Call after lakes.json was written. Announces the change to design mode (host / admin only) and moves the baseline forward.</summary>
        public static void AfterSave(LakeConfig cfg)
        {
            try
            {
                bool announce = WorldConfigStore.InWorld && !LakeRuntime.LegacyWorld && DesignActive && CanEdit;     // host, or a remote admin whose edit is uploaded
                if (announce && Diff(cfg, out WorldRect? area) && area.HasValue)
                {
                    // A lake that was already dug into the ground and changed shape needs its new bowl dug first (and the old one put back), or the zones
                    // would regenerate their trees and rocks on the old ground. So the announcement waits until the excavation has finished.
                    QueueRedo(cfg);
                    if (RedoQueue.Count > 0 || waiting || LakeExcavator.IsBusy)
                    {
                        waiting = true;
                        waitingArea = WorldRect.Union(waitingArea, area);
                        LastNotifyText = $"Digging the changed lake bowl(s) first ({RedoQueue.Count} to do); the zones regenerate when the ground is final.";
                        LastNotifyTime = Time.unscaledTime;
                    }
                    else Notify(area.Value);
                }
            }
            catch (Exception ex)
            {
                BetterWorldsDirector.Log?.LogWarning($"[BetterLakes] Could not announce the lake edit to design mode: {ex.Message}");
            }
            finally
            {
                CaptureBaseline(cfg);
            }
        }

        /// <summary>Queues every lake that was dug before this edit and whose ground shape changed with it.</summary>
        private static void QueueRedo(LakeConfig cfg)
        {
            foreach (LakeDefinition l in cfg.Lakes)
            {
                if (!l.Excavated || !Baseline.TryGetValue(l.Id, out Shape was) || !was.Excavated) continue;
                if (was.SameGround(new Shape(l))) continue;
                Redo? queued = RedoQueue.Find(r => ReferenceEquals(r.Lake, l));
                if (queued != null) continue;               // already waiting: it keeps the OLDEST shape, which is what is dug into the ground
                RedoQueue.Add(new Redo { Lake = l, Old = was });
            }
        }

        /// <summary>Called every frame (plugin Update, after <see cref="LakeExcavator.Pump"/>): runs the queued re-excavations one at a time, then announces the edit.</summary>
        public static void Pump()
        {
            if (!waiting) return;
            if (!WorldConfigStore.InWorld) { Reset(); return; }
            if (LakeExcavator.IsBusy) return;

            if (RedoQueue.Count > 0)
            {
                Redo r = RedoQueue[0];
                if (!LakeRuntime.Config.Lakes.Contains(r.Lake)) { RedoQueue.RemoveAt(0); return; }      // deleted meanwhile: nothing to dig

                if (!r.RestoreTried)
                {
                    r.RestoreTried = true;
                    Shape now = new Shape(r.Lake);
                    if (!r.Old.SameFootprint(now))
                    {
                        if (LakeExcavator.StartRestore(r.Lake.Name, r.Old.X, r.Old.Z, r.Old.Radius, r.Old.Level, r.Old.Bed, now.X, now.Z, now.Radius,
                                                       (changed, summary) => Say(summary), out string restoreMessage))
                            return;                                                                       // dig next, once the restore has finished
                        Say("The old bowl of '" + r.Lake.Name + "' was not put back: " + restoreMessage + " It stays dug until you restore it by hand.");
                    }
                }

                RedoQueue.RemoveAt(0);
                string lakeId = r.Lake.Id;
                string lakeName = r.Lake.Name;
                if (!LakeExcavator.Start(r.Lake, (changed, summary) =>
                    {
                        if (changed) LakeRuntime.FindBody(lakeId)?.RebuildGeometry();
                        Say(summary);
                    }, out string message))
                    Say("Could not re-dig '" + lakeName + "': " + message + " Stand near it and press Excavate.");
                return;
            }

            // nothing left to dig, nothing running: the ground is final
            WorldRect? area = waitingArea;
            waiting = false;
            waitingArea = null;
            if (area.HasValue) Notify(area.Value);
        }

        private static void Say(string text)
        {
            LastNotifyText = text;
            LastNotifyTime = Time.unscaledTime;
            BetterWorldsDirector.Log?.LogInfo("[BetterLakes] " + text);
        }

        private static void Notify(WorldRect area)
        {
            var rect = new Rect(area.MinX, area.MinZ, area.Width, area.Depth);
            DesignMode.NotifyWorldgenChanged(Module, new List<string> { LakeRuntime.FileName }, rect);
            LastNotifyText = $"Sent to the world: lakes.json ({AreaMath.ZoneCount(area)} zone(s), {area}).";
            LastNotifyTime = Time.unscaledTime;
        }

        public static string LastNotifyText { get; private set; } = "";
        public static float LastNotifyTime { get; private set; } = -100f;

        /// <summary>Text for the tab: the zones the unsaved lake edit will regenerate, or null when there is nothing to send.</summary>
        public static string? PendingText(LakeConfig cfg)
        {
            if (!DesignActive || !Diff(cfg, out WorldRect? area) || !area.HasValue) return null;
            return $"{AreaMath.ZoneCount(area.Value)} zone(s), {area.Value}";
        }
    }
}
