using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using Newtonsoft.Json;
using UnityEngine;

namespace BetterWorlds.Lakes.Core
{
    /// <summary>
    /// One elevated lake. Field names are the data contract of lakes.json (the web studio writes exactly these).
    /// Heights are ABSOLUTE world Y (sea level = 30).
    /// </summary>
    [Serializable]
    public class LakeDefinition
    {
        public const float MinRadius = 5f, MaxRadius = 2000f;
        public const float MinBox = 16f, MaxBox = 6000f;
        public const float MinLevel = 30f, MaxLevel = 600f;
        public const float MinBed = 1f, MaxBed = 60f;
        public const int MaxNameLength = 120, MaxOutletPoints = 256;
        /// <summary>
        /// Valheim's zone system and biome grid stop at the world's total radius (World Size + Edge Size of its world.json: 10 500 m for a vanilla-sized world, up to
        /// 102 000 m). At the main menu no world is loaded and a template may be for a world of any size, so nothing smaller than the largest world applies there.
        /// </summary>
        public static float WorldRadius => WorldExtent.PlayableRadius();

        public string Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Name = "New Alpine Lake";
        public Vector3 Center = Vector3.zero;
        public float WaterLevel = 50.0f; // absolute Y; above 30 = elevated above the sea
        public float Radius = 60.0f;
        public float BedDepth = 12.0f;
        /// <summary>The drained water level (absolute Y). 0 = unset: <see cref="Normalize"/> makes it <see cref="WaterLevel"/> (a full lake),
        /// so a hand-written lakes.json may leave it out.</summary>
        public float CurrentLevel = 0f;
        public bool HasRiverOutlet = true;
        /// <summary>Where the lake spills (world X/Z; Y is ignored). Zero = unset. The web studio writes this and also OutletPoints.</summary>
        public Vector3 OutletPos = Vector3.zero;
        /// <summary>The studio's outlet polyline. The first point is used as <see cref="OutletPos"/> when that is unset.</summary>
        public List<Vector3> OutletPoints = new();
        public bool HasWaterfall = true;
        /// <summary>
        /// DESIGN INPUT: when true, world generation carves a closed organic natural lake basin (bed + closed shoreline rim)
        /// into GetBiomeHeight before river carving, matching the Studio 3D preview without requiring manual in-game excavation.
        /// </summary>
        public bool CarveBasin = false;
        /// <summary>
        /// RUNTIME STATE, not a design input: set by <see cref="LakeExcavator"/> once an admin's Excavate has dug the bowl into THIS world's terrain (persisted in the world with the lake).
        /// A lake that arrives in a NEW world with it set (a template saved from another world) is cleared by <see cref="ClearRuntimeMarks"/>.
        /// </summary>
        public bool Excavated = false;
        /// <summary>
        /// Optional: the area the water may fill (the flood stops at its edge), for a lake imported from a map (an irregular basin). Each side 16 to 6000 m and it must
        /// contain <see cref="Center"/>; without it the box is the centre +- (1.35 x radius + 16 m).
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public LakeBox? Box;
        /// <summary>
        /// Written by the game when a cut (a trench dug at the rim) lets the lake drain: where, the lowest level the water can get away at, how wide. Never authored; ignored when the
        /// lake is full.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public LakeCut? Cut;

        [NonSerialized]
        public GameObject? RuntimeInstance;

        /// <summary>
        /// A NEW world has no dug bowl and no drain trench yet, whatever the lakes.json it adopted says (Excavated and Cut are written by the game at runtime, in the world they happened in).
        /// Clears both on every lake (a cleared Cut also puts the lake back to its full level). Returns how many lakes changed; <paramref name="dug"/> is how many of them were marked Excavated.
        /// </summary>
        public static int ClearRuntimeMarks(IEnumerable<LakeDefinition> lakes, out int dug)
        {
            int changed = 0;
            dug = 0;
            foreach (LakeDefinition l in lakes)
            {
                if (l == null || (!l.Excavated && l.Cut == null)) continue;
                if (l.Excavated) { l.Excavated = false; dug++; }
                if (l.Cut != null) { l.Cut = null; l.CurrentLevel = l.WaterLevel; }
                changed++;
            }
            return changed;
        }

        public bool HasOutletPos => OutletPos.x * OutletPos.x + OutletPos.z * OutletPos.z > 1f;

        /// <summary>Clamps every number to the range the engine supports and fills derived fields. Safe to call repeatedly.</summary>
        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N").Substring(0, 8);
            if (string.IsNullOrWhiteSpace(Name)) Name = "Lake";
            if (Name.Length > MaxNameLength) Name = Name.Substring(0, MaxNameLength);
            if (Id.Length > MaxNameLength) Id = Id.Substring(0, MaxNameLength);
            if (!IsFinite(Center)) Center = Vector3.zero;
            // inside the world (Valheim's zone system stops at the world's total radius): a centre outside is moved onto the edge
            float worldRadius = WorldRadius;             // read once
            float cd = Mathf.Sqrt(Center.x * Center.x + Center.z * Center.z);
            if (cd > worldRadius) { float k = worldRadius / cd; Center = new Vector3(Center.x * k, Center.y, Center.z * k); }
            Radius = Clamp(Radius, 60f, MinRadius, MaxRadius);
            WaterLevel = Clamp(WaterLevel, 50f, MinLevel, MaxLevel);
            BedDepth = Clamp(BedDepth, 12f, MinBed, MaxBed);
            if (float.IsNaN(CurrentLevel) || float.IsInfinity(CurrentLevel) || CurrentLevel <= 1f) CurrentLevel = WaterLevel;
            // never below the bed (Tarn's rule: the map level less the depth, plus 0.2 m), never above the full level
            CurrentLevel = Mathf.Clamp(CurrentLevel, Mathf.Max(MinLevel - BedDepth, WaterLevel - BedDepth + 0.2f), WaterLevel);
            if (Box != null && !Box.Normalize(Center)) Box = null;
            if (Cut != null && (!Cut.IsFinite || CurrentLevel >= WaterLevel - 0.0005f)) Cut = null;
            if (OutletPoints == null) OutletPoints = new List<Vector3>();
            if (OutletPoints.Count > MaxOutletPoints) OutletPoints.RemoveRange(MaxOutletPoints, OutletPoints.Count - MaxOutletPoints);
            if (!IsFinite(OutletPos)) OutletPos = Vector3.zero;
            if (!HasOutletPos && OutletPoints.Count > 0 && IsFinite(OutletPoints[0]))
                OutletPos = OutletPoints[0];
        }

        private static bool IsFinite(Vector3 v)
            => !(float.IsNaN(v.x) || float.IsInfinity(v.x) || float.IsNaN(v.y) || float.IsInfinity(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.z));

        private static float Clamp(float v, float fallback, float min, float max)
            => float.IsNaN(v) || float.IsInfinity(v) ? fallback : (v < min ? min : (v > max ? max : v));
    }

    /// <summary>lakes.json <c>Box</c>: the area a lake's water may fill, in world metres.</summary>
    [Serializable]
    public class LakeBox
    {
        public float MinX, MinZ, MaxX, MaxZ;

        public bool IsFinite => Finite(MinX) && Finite(MinZ) && Finite(MaxX) && Finite(MaxZ);

        /// <summary>Puts the sides in order and checks them: finite, 16 to 6000 m a side, containing the lake's centre. False means the box is unusable (it is dropped with a log line).</summary>
        public bool Normalize(Vector3 center)
        {
            if (!IsFinite) { Log.Warn("a lake's Box has a side that is not a number; the Box is ignored"); return false; }
            if (MaxX < MinX) { float t = MinX; MinX = MaxX; MaxX = t; }
            if (MaxZ < MinZ) { float t = MinZ; MinZ = MaxZ; MaxZ = t; }
            float w = MaxX - MinX, d = MaxZ - MinZ;
            if (w < LakeDefinition.MinBox || d < LakeDefinition.MinBox || w > LakeDefinition.MaxBox || d > LakeDefinition.MaxBox)
            {
                Log.Warn($"a lake's Box is {w:0} x {d:0} m; a side must be {LakeDefinition.MinBox:0} to {LakeDefinition.MaxBox:0} m. The Box is ignored");
                return false;
            }
            if (center.x < MinX || center.x > MaxX || center.z < MinZ || center.z > MaxZ)
            {
                Log.Warn("a lake's Box does not contain its Center; the Box is ignored");
                return false;
            }
            return true;
        }

        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
    }

    /// <summary>lakes.json <c>Cut</c> (Tarn's fields 10 to 14): the trench through which a lake drains.</summary>
    [Serializable]
    public class LakeCut
    {
        public float X, Z, Floor, Width;

        public bool IsFinite => Finite(X) && Finite(Z) && Finite(Floor) && Finite(Width) && Width >= 0f;

        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
    }
}
