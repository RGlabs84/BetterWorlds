using System.Collections.Generic;
using BetterWorlds.Lakes.Core;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>Conversions between lakes.json's <see cref="LakeDefinition"/> and the water code's <see cref="WaterLake"/> / <see cref="LakeSig"/> (WATER-DESIGN 3.2 has the field table).</summary>
    internal static class WaterLakes
    {
        /// <summary>A lake at or under this level is the sea: its water would be the zone's own, so no body is built.</summary>
        public const float SeaLevelMargin = 30.2f;

        /// <summary>Box default: the centre +- (1.35 x radius + 16 m), the reach of the bowl's shelf and a margin.</summary>
        public static float DefaultBoxHalf(float radius) => 1.35f * radius + 16f;

        public static WaterLake From(LakeDefinition d, LakeConfig cfg)
        {
            float cx = d.Center.x, cz = d.Center.z;
            var l = new WaterLake
            {
                Id = d.Id,
                Name = d.Name,
                X = cx,
                Z = cz,
                MapLevel = d.WaterLevel,
                Level = d.CurrentLevel > 1f ? d.CurrentLevel : d.WaterLevel,
                Depth = d.BedDepth,
                Radius = d.Radius,
                Excavated = d.Excavated,
                HasWaterfall = d.HasWaterfall,
                HasRiverOutlet = d.HasRiverOutlet,
                HasOutletPos = d.HasOutletPos,
                OutletX = d.OutletPos.x,
                OutletZ = d.OutletPos.z
            };
            if (d.Box != null)
            {
                l.MinX = d.Box.MinX; l.MinZ = d.Box.MinZ; l.MaxX = d.Box.MaxX; l.MaxZ = d.Box.MaxZ;
            }
            else
            {
                float half = DefaultBoxHalf(d.Radius);
                l.MinX = cx - half; l.MaxX = cx + half; l.MinZ = cz - half; l.MaxZ = cz + half;
            }
            l.ClearCut();
            if (d.Cut != null && l.Level < l.MapLevel - 0.0005f) l.SetCut(d.Cut.X, d.Cut.Z, d.Cut.Floor, d.Cut.Width);
            return l;
        }

        public static bool IsSea(LakeDefinition d) => d.WaterLevel <= SeaLevelMargin;

        public static LakeSig Sig(LakeDefinition d)
        {
            var s = new LakeSig
            {
                Id = d.Id, Name = d.Name, X = d.Center.x, Z = d.Center.z, Radius = d.Radius, WaterLevel = d.WaterLevel, BedDepth = d.BedDepth, CurrentLevel = d.CurrentLevel,
                Excavated = d.Excavated, HasRiverOutlet = d.HasRiverOutlet, HasWaterfall = d.HasWaterfall, HasOutletPos = d.HasOutletPos, OutletX = d.OutletPos.x, OutletZ = d.OutletPos.z
            };
            if (d.Box != null) { s.HasBox = true; s.BoxMinX = d.Box.MinX; s.BoxMinZ = d.Box.MinZ; s.BoxMaxX = d.Box.MaxX; s.BoxMaxZ = d.Box.MaxZ; }
            if (d.Cut != null) { s.HasCut = true; s.CutX = d.Cut.X; s.CutZ = d.Cut.Z; s.CutFloor = d.Cut.Floor; s.CutWidth = d.Cut.Width; }
            return s;
        }

        public static List<LakeSig> Sigs(LakeConfig cfg)
        {
            var list = new List<LakeSig>(cfg.Lakes.Count);
            foreach (LakeDefinition d in cfg.Lakes) list.Add(Sig(d));
            return list;
        }

        public static GlobalSig Global(LakeConfig cfg) => new GlobalSig
        {
            ElevatedLakes = cfg.ElevatedLakesEnabled, DiscBodies = cfg.DiscBodies, AutoStreams = cfg.AutoStreams, LakeBedClearing = cfg.LakeBedClearing,
            RiversAndWaterfalls = cfg.RiversAndWaterfallsEnabled, DepthScale = cfg.DepthScale, LakeBedShore = cfg.LakeBedShore,
            AutoStreamWidth = cfg.AutoStreamWidth, AutoStreamDepth = cfg.AutoStreamDepth, AutoStreamMaxLength = cfg.AutoStreamMaxLength
        };

        /// <summary>Copies a lake's runtime level and cut back into its definition (lakes.json is written from the definitions).</summary>
        public static void WriteBack(WaterLake l, LakeDefinition d)
        {
            d.CurrentLevel = Mathf.Clamp(l.Level, Mathf.Max(LakeDefinition.MinLevel - d.BedDepth, d.WaterLevel - d.BedDepth + 0.2f), d.WaterLevel);
            if (l.HasCut && d.CurrentLevel < d.WaterLevel - 0.0005f) d.Cut = new LakeCut { X = l.CutX, Z = l.CutZ, Floor = l.CutFloor, Width = l.CutWidth };
            else d.Cut = null;
        }
    }
}
