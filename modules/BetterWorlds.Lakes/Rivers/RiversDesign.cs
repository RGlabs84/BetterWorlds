using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using BetterWorlds.Lakes.Core;
using BetterWorlds.Lakes.Water;
using UnityEngine;

namespace BetterWorlds.Lakes.Rivers
{
    /// <summary>
    /// BetterLakes' side of rivers in the game (WATER-DESIGN 3.8): the working copy the F7 tab edits, the file write, the snapshot republish and the design-mode announcement.
    /// Rivers shape the terrain, so rivers.json is a WORLDGEN file: it can be changed in a world only while design mode is on (host or admin), or in the global templates before
    /// a world exists. The sequence for an edit, after the pause (0.6 s after the mouse is up, like Mountains):
    ///   1. the working copy is written through <see cref="WorldConfigStore.WriteText"/> (a remote admin's write is staged and uploaded by the Director);
    ///   2. the text just written is parsed the way every other machine will parse it and the resulting <see cref="RiverSet"/> is PUBLISHED, before
    ///   3. <c>DesignMode.NotifyWorldgenChangedAreas</c> is told which rectangles changed (a list of corridor pieces at most CorridorSide metres across, and only the stretch an edit touched, so a long river does not count as a global edit);
    /// the Director rebuilds the terrain, regenerates the zones (natural objects respawn on the carved ground and the clearing applies) and pushes the file to clients.
    /// </summary>
    internal static class RiversDesign
    {
        public const string Module = "BetterLakes";
        public const float CorridorSide = 96f;

        /// <summary>The working copy (deep copies); the tab edits these and calls <see cref="Touch"/>.</summary>
        public static readonly List<River> Working = new List<River>();
        public static RiverSettings WorkingSettings = new RiverSettings();

        public static bool Dirty { get; private set; }
        private static float lastEdit;
        private static float lastSave = -100f;
        public static string LastNotifyText { get; private set; } = "";
        public static float LastNotifyTime { get; private set; } = -100f;
        public static string LastMessage { get; private set; } = "";

        /// <summary>Is a rivers edit allowed here and now?</summary>
        public static bool CanEdit(out string why)
        {
            why = "";
            if (!WorldConfigStore.InWorld) { why = "Load a world first (rivers can be authored in the templates with the Studio)."; return false; }
            if (!StudioAuthority.CanEditWorld) { why = "Admin/host only."; return false; }
            if (WorldConfigStore.IsLegacyWorld) { why = "This is a Better Continents world: rivers do not apply to it."; return false; }
            if (!DesignMode.Active)
            {
                why = "Rivers shape the terrain: turn on design mode (Utilities tab) or make a new world.";
                return false;
            }
            if (WorldConfigStore.IsRemoteClient && !DesignMode.CanEdit) { why = "Only the host or an admin can change rivers."; return false; }
            return true;
        }

        public static void Reset()
        {
            Working.Clear();
            WorkingSettings = new RiverSettings();
            Dirty = false;
            LastNotifyText = LastMessage = "";
        }

        /// <summary>Takes a fresh working copy of the published set (called when the world loads and when the file changed under the tab).</summary>
        public static void LoadWorking()
        {
            RiverSet set = RiverSet.Current;
            Working.Clear();
            foreach (River r in set.Rivers) Working.Add(r.Copy());
            WorkingSettings = set.Settings.Copy();
            Dirty = false;
        }

        /// <summary>The tab changed the working copy; it is written after the pause.</summary>
        public static void Touch()
        {
            Dirty = true;
            lastEdit = Time.unscaledTime;
        }

        /// <summary>Every frame from the plugin's Update.</summary>
        public static void Pump()
        {
            if (!Dirty) return;
            if (Time.unscaledTime - lastEdit < 0.6f) return;
            if (Time.unscaledTime - lastSave < 1.0f) return;
            if (Input.GetMouseButton(0)) return;
            if (!Commit(out string message)) LastMessage = message;
        }

        // ------------------------------------------------------------------ the commit

        /// <summary>Writes the working copy to rivers.json, republishes the snapshot, announces the change. False (with a reason) when nothing was written.</summary>
        public static bool Commit(out string message)
        {
            message = "";
            Dirty = false;
            lastSave = Time.unscaledTime;
            if (!CanEdit(out string why)) { message = why; Log.Warn("rivers: not saved: " + why); return false; }
            try
            {
                RiverSet old = RiverSet.Current;
                string text = RiverFile.ToJson(Working, WorkingSettings);
                float radius = WorldExtent.PlayableRadius();
                if (!RiverFile.TryParse(text, radius, LakeRefs(), SeaLevel(), out RiverSet fresh, out RiverReport report))
                {
                    message = "the rivers could not be written (" + (report.Issues.Count > 0 ? report.Issues[0].Message : "unknown") + ")";
                    return false;
                }
                if (!WorldConfigStore.WriteText(RiverFile.FileName, text)) { message = "Could not save rivers.json (see the log)."; return false; }
                RiverSet.Publish(fresh);                       // BEFORE the announcement (A2.1: file written AND snapshot republished)
                Announce(old, fresh);
                // the dropped / clamped things the reader reported are shown on the tab
                Report = report;
                message = $"Rivers saved: {fresh.Describe()}.";
                return true;
            }
            catch (Exception ex)
            {
                message = "rivers.json could not be written: " + ex.Message;
                Log.Warn(message);
                return false;
            }
        }

        public static RiverReport? Report { get; private set; }

        /// <summary>What the reader said about the file that was just loaded or live reloaded (shown on the tab).</summary>
        public static void ReportFrom(RiverReport report) => Report = report;

        private static IReadOnlyList<LakeRef> LakeRefs()
        {
            var list = new List<LakeRef>();
            foreach (LakeDefinition d in LakeRuntime.Config.Lakes) list.Add(new LakeRef(d.Id, d.Center.x, d.Center.z, d.Radius));
            return list;
        }

        public static float SeaLevel()
        {
            try { return ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : 30f; }
            catch (Exception) { return 30f; }
        }

        // ------------------------------------------------------------------ the announcement

        private static void Announce(RiverSet old, RiverSet now)
        {
            List<Rect> rects = RiverSet.ChangedRects(old, now, CorridorSide);
            if (rects.Count == 0)
            {
                Say("Sent to the world: rivers.json (nothing the carve reads changed, so no zone is rebuilt).");
                return;
            }
            long zones = ZoneCount(rects);
            var files = new List<string> { RiverFile.FileName };
            // a LIST of rectangles, counted by the zones they touch (not their bounding box): a 20 km diagonal river is a few hundred zones, not hundreds of thousands
            DesignMode.NotifyWorldgenChangedAreas(Module, files, rects);
            Say($"Sent to the world: rivers.json ({zones} zone(s) in {rects.Count} corridor rectangle(s)).");
        }

        private static void Say(string text)
        {
            LastNotifyText = text;
            LastNotifyTime = Time.unscaledTime;
            Log.Info(text);
        }

        /// <summary>The number of distinct zones the rectangles touch (counted by zones, not by bounding box).</summary>
        public static long ZoneCount(IReadOnlyList<Rect> rects)
        {
            var zones = new HashSet<long>();
            foreach (Rect r in rects)
            {
                int x0 = AreaMath.ZoneIndex(r.xMin), x1 = AreaMath.ZoneIndex(r.xMax), z0 = AreaMath.ZoneIndex(r.yMin), z1 = AreaMath.ZoneIndex(r.yMax);
                if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) > 4_000_000L) return (long)(x1 - x0 + 1) * (z1 - z0 + 1);
                for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++) zones.Add(((long)x << 32) ^ (uint)z);
            }
            return zones.Count;
        }

        /// <summary>For the tab: the zones the unsaved edit will rebuild, or null when there is nothing to send.</summary>
        public static string? PendingText()
        {
            if (!Dirty || !DesignMode.Active) return null;
            return "rivers.json changes";
        }

        // ------------------------------------------------------------------ edits (the tab and `bw_water bake` use these)

        /// <summary>Adds (or replaces, by id) a stream made by `bw_water bake`.</summary>
        public static bool AddBaked(River river, out string message)
        {
            if (!CanEdit(out message)) return false;
            if (Working.Count == 0 && RiverSet.Current.Rivers.Count > 0) LoadWorking();
            int at = Working.FindIndex(r => r.Id == river.Id);
            if (at >= 0) Working[at] = river; else Working.Add(river);
            Touch();
            return Commit(out message);
        }

        /// <summary>A name not used by any working river.</summary>
        public static string FreeId(string stem)
        {
            string id = stem;
            int k = 2;
            while (Working.Exists(r => r.Id == id)) id = stem + "-" + k++;
            return id;
        }
    }
}
