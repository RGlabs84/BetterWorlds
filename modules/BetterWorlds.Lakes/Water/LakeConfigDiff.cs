using System;
using System.Collections.Generic;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>What matters of one lake when two versions of lakes.json are compared (a plain value, so the table of WATER-DESIGN 3.8 runs in the offline harness).</summary>
    internal struct LakeSig
    {
        public string Id, Name;
        public float X, Z, Radius, WaterLevel, BedDepth, CurrentLevel;
        public bool Excavated, HasRiverOutlet, HasWaterfall, HasOutletPos;
        public float OutletX, OutletZ;
        public bool HasBox; public float BoxMinX, BoxMinZ, BoxMaxX, BoxMaxZ;
        public bool HasCut; public float CutX, CutZ, CutFloor, CutWidth;
    }

    /// <summary>The file-wide settings that change what exists.</summary>
    internal struct GlobalSig
    {
        public bool ElevatedLakes, DiscBodies, AutoStreams, LakeBedClearing, RiversAndWaterfalls;
        public float DepthScale, LakeBedShore, AutoStreamWidth, AutoStreamDepth, AutoStreamMaxLength;
    }

    /// <summary>What a reload of lakes.json must do (flags; a lake id can sit in several lists).</summary>
    internal sealed class LakeDiff
    {
        /// <summary>A file-wide setting changed: drop and rebuild all water objects, keep the shapes.</summary>
        public bool AllWater;
        /// <summary>Only the clearing settings changed: nothing to rebuild.</summary>
        public bool ClearingOnly;
        /// <summary>The depth scale changed (alone, or with something else): the built volumes are shaded again; nothing is rebuilt for it.</summary>
        public bool DepthChanged;
        public readonly List<string> Added = new List<string>(), Removed = new List<string>();
        /// <summary>Shape inputs changed (centre, radius, full level, bed depth, excavated, box): drop the lake and its stream, invalidate its shape, build again.</summary>
        public readonly List<string> Rebuild = new List<string>();
        /// <summary>Only the current level or the cut changed: move the built objects (reshape when the level moved over a metre from the flood level).</summary>
        public readonly List<string> Levels = new List<string>();
        /// <summary>Name, waterfall, river outlet or outlet position changed: rebuild that lake's stream.</summary>
        public readonly List<string> Streams = new List<string>();
        public bool IsEmpty => !AllWater && !ClearingOnly && !DepthChanged && Added.Count == 0 && Removed.Count == 0 && Rebuild.Count == 0 && Levels.Count == 0 && Streams.Count == 0;
    }

    /// <summary>
    /// Classifies a reload of lakes.json (WATER-DESIGN 3.8) so a slider drag or a drained level no longer respawns every lake: a changed level moves water, a changed shape input rebuilds
    /// that one lake, a changed file-wide setting rebuilds the water objects and keeps the shapes (the depth scale only shades them again).
    /// </summary>
    internal static class LakeConfigDiff
    {
        public static LakeDiff Classify(IReadOnlyList<LakeSig> old, GlobalSig og, IReadOnlyList<LakeSig> now, GlobalSig ng)
        {
            var d = new LakeDiff();
            if (og.ElevatedLakes != ng.ElevatedLakes || og.DiscBodies != ng.DiscBodies || og.AutoStreams != ng.AutoStreams
                || og.AutoStreamWidth != ng.AutoStreamWidth || og.AutoStreamDepth != ng.AutoStreamDepth || og.AutoStreamMaxLength != ng.AutoStreamMaxLength
                || og.RiversAndWaterfalls != ng.RiversAndWaterfalls)
                d.AllWater = true;
            else if (og.LakeBedClearing != ng.LakeBedClearing || og.LakeBedShore != ng.LakeBedShore)
                d.ClearingOnly = true;
            if (og.DepthScale != ng.DepthScale) d.DepthChanged = true;

            var oldById = new Dictionary<string, LakeSig>(StringComparer.Ordinal);
            foreach (LakeSig o in old) oldById[o.Id] = o;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (LakeSig n in now)
            {
                seen.Add(n.Id);
                if (!oldById.TryGetValue(n.Id, out LakeSig o)) { d.Added.Add(n.Id); continue; }
                if (ShapeInputsDiffer(o, n)) { d.Rebuild.Add(n.Id); continue; }
                if (o.Name != n.Name || o.HasWaterfall != n.HasWaterfall || o.HasRiverOutlet != n.HasRiverOutlet || o.HasOutletPos != n.HasOutletPos || o.OutletX != n.OutletX || o.OutletZ != n.OutletZ)
                    d.Streams.Add(n.Id);
                if (o.CurrentLevel != n.CurrentLevel || o.HasCut != n.HasCut || (n.HasCut && (o.CutX != n.CutX || o.CutZ != n.CutZ || o.CutFloor != n.CutFloor || o.CutWidth != n.CutWidth)))
                    d.Levels.Add(n.Id);
            }
            foreach (LakeSig o in old) if (!seen.Contains(o.Id)) d.Removed.Add(o.Id);
            return d;
        }

        private static bool ShapeInputsDiffer(in LakeSig o, in LakeSig n)
            => o.X != n.X || o.Z != n.Z || o.Radius != n.Radius || o.WaterLevel != n.WaterLevel || o.BedDepth != n.BedDepth || o.Excavated != n.Excavated
               || o.HasBox != n.HasBox || (n.HasBox && (o.BoxMinX != n.BoxMinX || o.BoxMinZ != n.BoxMinZ || o.BoxMaxX != n.BoxMaxX || o.BoxMaxZ != n.BoxMaxZ));
    }
}
