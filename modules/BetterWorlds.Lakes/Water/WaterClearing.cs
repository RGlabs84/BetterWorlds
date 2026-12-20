// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Generic;
using System.Threading;
using BetterWorlds.Director.Core;
using BetterWorlds.Lakes.Rivers;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// Keeps trees, rocks, bushes and pickable debris off lake beds and out of stream grooves (Tarn's LakeBeds, derived from the lakes themselves, no mask file), and paints those beds
    /// as dirt so grass does not show through the water. Both go through the Director's shared seams (<see cref="VegetationClear"/>, <see cref="GroundPaint"/>): one source of each, named "water".
    ///
    /// A lake's bed is the shape's wet cells: a vegetation spot is cleared when it is within half a cell plus <c>LakeBedShore</c> (2 m) of a wet cell's centre on both axes, strictly, as
    /// vanilla's own square test is (<see cref="LakeShape.InBed"/>). A stream is cleared within half its width plus its clear margin (BedShore, 2 m) of its centre line, exactly
    /// (<see cref="RiverSet.CoversClear"/>). The shape is made from the generator's heights, never from loaded terrain, so the server (which generates ghost zones around players) and
    /// every client (which generates the zones around itself) clear the same ground. Before a zone's vegetation is placed <see cref="WaterClearSource.PrepareZone"/> makes sure the shapes of
    /// the lakes that reach it are ready (waiting for the worker, logged when over 20 ms by the seam). Only zones generated after the lake exists are affected; <c>bw_water clearbeds</c>
    /// removes what already stands, and design-mode regeneration places it again with the clearing in force.
    /// </summary>
    internal static class WaterClearing
    {
        public const string SourceName = "water";
        private const float Reach = 32f;

        private sealed class Entry
        {
            public string Id = "";
            public WaterLake Lake = null!;
            public float MinX, MinZ, MaxX, MaxZ;           // the lake's box at the time of the snapshot
            public int Step;
            public volatile LakeShape? Shape;
        }

        private static Entry[] entries = Array.Empty<Entry>();
        private static volatile bool lakesOn;
        private static float shore = 2f;
        private static bool provedLake, provedStream;
        private static bool clearRegistered, paintRegistered;
        private static readonly WaterClearSource ClearSource = new WaterClearSource();
        private static readonly WaterPaintSource PaintSource = new WaterPaintSource();
        private static readonly List<Rect> PendingPaint = new List<Rect>();
        private static float paintTimer;
        private static bool paintEverywhere;

        /// <summary>Is the lake-bed clearing active (lake beds on and the basin mode)? Streams follow rivers.json.</summary>
        public static bool Enabled => lakesOn;

        public static bool Registered => clearRegistered;

        /// <summary>Pad past the centre of a wet cell that is kept clear (half a cell plus the shore).</summary>
        public static float PadFor(int step) => step / 2f + shore;

        public static void Reset()
        {
            Volatile.Write(ref entries, Array.Empty<Entry>());
            lakesOn = false;
            provedLake = provedStream = false;
            PendingPaint.Clear();
            paintEverywhere = false;
            Unregister();
            WaterKeepOut.Reset();
        }

        private static void Unregister()
        {
            if (clearRegistered) { try { VegetationClear.Unregister(ClearSource); } catch (Exception) { /* the seam is gone with the game */ } clearRegistered = false; }
            if (paintRegistered) { try { GroundPaint.Unregister(PaintSource); } catch (Exception) { /* ditto */ } paintRegistered = false; }
        }

        /// <summary>Main thread: the lakes or the settings changed. Registers the sources while there is something to keep clear and unregisters them when there is not.</summary>
        public static void Rebuild()
        {
            Core.LakeConfig cfg = Core.LakeRuntime.Config;
            shore = cfg.LakeBedShore;
            lakesOn = cfg.LakeBedClearing && WaterRuntime.Mode == WaterRuntime.BodyMode.Basin && !WaterRuntime.TarnPresent && WaterRuntime.Active;
            var list = new List<Entry>();
            if (lakesOn)
                foreach (WaterLakeRt rt in WaterRuntime.Lakes)
                {
                    if (!rt.Wanted) continue;
                    WaterLake l = rt.L;
                    list.Add(new Entry { Id = l.Id, Lake = l, MinX = l.MinX, MinZ = l.MinZ, MaxX = l.MaxX, MaxZ = l.MaxZ, Step = l.Step, Shape = rt.Shape });
                }
            Volatile.Write(ref entries, list.ToArray());

            bool streams = WaterRuntime.Active && Mode3() && !RiverSet.Current.IsEmpty;
            bool wantClear = list.Count > 0 || streams;
            if (wantClear && !clearRegistered) { VegetationClear.Register(ClearSource); clearRegistered = true; }
            else if (!wantClear && clearRegistered) { VegetationClear.Unregister(ClearSource); clearRegistered = false; }
            bool wantPaint = list.Count > 0 || streams;
            if (wantPaint && !paintRegistered) { GroundPaint.Register(PaintSource); paintRegistered = true; }
            else if (!wantPaint && paintRegistered) { GroundPaint.Unregister(PaintSource); paintRegistered = false; }
            WaterKeepOut.Sync();                       // the location generator's keep-out follows the same lakes and rivers (it also wants lakes whose bed clearing is off)
        }

        private static bool Mode3() => !WaterRuntime.TarnPresent;

        internal static void ShapeReady(string id, LakeShape shape)
        {
            foreach (Entry e in Volatile.Read(ref entries))
                if (e.Id == id)
                {
                    LakeShape? old = e.Shape;
                    e.Shape = shape;
                    if (paintRegistered && (old == null || !ReferenceEquals(old, shape)))
                        PendingPaint.Add(new Rect(e.MinX - 16f, e.MinZ - 16f, e.MaxX - e.MinX + 32f, e.MaxZ - e.MinZ + 32f));
                }
        }

        /// <summary>The ground paint of these areas changed (a lake added, moved, resized, removed): the loaded terrain there is built again so the new beds are painted.</summary>
        public static void PaintChanged(Rect area)
        {
            if (paintRegistered) PendingPaint.Add(area);
        }

        /// <summary>The paint of every lake changed (bed clearing switched on or off, the body mode changed): every loaded terrain tile is built again, once, after a short wait.</summary>
        public static void PaintEverywhere() => paintEverywhere = true;

        /// <summary>Main thread, every frame: hands the changed areas to the paint seam, at most once a second.</summary>
        public static void Tick(float dt)
        {
            WaterClearing.LogProofs();
            if (PendingPaint.Count == 0 && !paintEverywhere) return;
            paintTimer += dt;
            if (paintTimer < 1f) return;
            paintTimer = 0f;
            try
            {
                if (paintEverywhere)
                {
                    paintEverywhere = false;
                    PendingPaint.Clear();
                    GroundPaint.Changed(PaintSource, null);
                    return;
                }
                var zones = new HashSet<long>();
                var list = new List<Vector2s>();
                foreach (Rect r in PendingPaint)
                {
                    int x0 = AreaMath.ZoneIndex(r.xMin), x1 = AreaMath.ZoneIndex(r.xMax), z0 = AreaMath.ZoneIndex(r.yMin), z1 = AreaMath.ZoneIndex(r.yMax);
                    if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) > 5000L) { list.Clear(); list = null!; break; }
                    for (int x = x0; x <= x1; x++)
                        for (int z = z0; z <= z1; z++)
                            if (zones.Add(((long)x << 32) ^ (uint)z)) list.Add(new Vector2s(x, z));
                }
                PendingPaint.Clear();
                GroundPaint.Changed(PaintSource, list);               // null (too many zones) = everywhere
            }
            catch (Exception ex) { PendingPaint.Clear(); Log.Warn($"lake bed paint refresh failed: {ex.Message}"); }
        }

        // ------------------------------------------------------------------ the tests (any thread)

        private static bool MayCoverZoneCore(int zx, int zz)
        {
            float cx = zx * 64f, cz = zz * 64f;
            foreach (Entry e in Volatile.Read(ref entries))
            {
                float m = LakeShape.Edge + PadFor(e.Step);
                if (cx + Reach < e.MinX - m || cx - Reach > e.MaxX + m || cz + Reach < e.MinZ - m || cz - Reach > e.MaxZ + m) continue;
                return true;
            }
            RiverSet set = RiverSet.Current;
            return !set.IsEmpty && set.MayClearNear(cx, cz, Reach + 12f);
        }

        private static void PrepareZoneCore(int zx, int zz)
        {
            float cx = zx * 64f, cz = zz * 64f;
            foreach (Entry e in Volatile.Read(ref entries))
            {
                float m = LakeShape.Edge + PadFor(e.Step);
                if (cx + Reach < e.MinX - m || cx - Reach > e.MaxX + m || cz + Reach < e.MinZ - m || cz - Reach > e.MaxZ + m) continue;
                LakeShape? s = e.Shape;
                if (s != null && s.Done && Math.Abs(s.FloodLevel - e.Lake.Level) <= ShapeService.LevelTolerance) continue;
                LakeShape? made = ShapeService.GetBlocking(e.Lake, 8000);
                if (made != null) e.Shape = made;
            }
        }

        /// <summary>Is this vegetation spot inside a lake bed or a stream corridor? Thread-safe and allocation-free (reads immutable snapshots).</summary>
        internal static bool Covers(float wx, float wz)
        {
            Entry[] list = Volatile.Read(ref entries);
            for (int i = 0; i < list.Length; i++)
            {
                Entry e = list[i];
                float pad = PadFor(e.Step);
                float m = LakeShape.Edge + pad;
                if (wx < e.MinX - m || wx > e.MaxX + m || wz < e.MinZ - m || wz > e.MaxZ + m) continue;
                LakeShape? s = e.Shape;
                if (s == null || s.Failed != null) continue;
                if (s.InBed(wx, wz, pad))
                {
                    if (!provedLake) { provedLake = true; ProofLake = $"lake beds: first cleared spot at ({wx:0}, {wz:0}), lake '{e.Id}'"; }
                    return true;
                }
            }
            RiverSet set = RiverSet.Current;
            if (!set.IsEmpty && set.CoversClear(wx, wz))
            {
                if (!provedStream) { provedStream = true; ProofStream = $"streams: first cleared spot at ({wx:0}, {wz:0})"; }
                return true;
            }
            return false;
        }

        /// <summary>Is the 1 m cell under a lake or a stream's water (so it gets dirt, not grass)?</summary>
        internal static bool IsBedCell(int cellX, int cellZ)
        {
            float x = cellX + 0.5f, z = cellZ + 0.5f;
            Entry[] list = Volatile.Read(ref entries);
            for (int i = 0; i < list.Length; i++)
            {
                Entry e = list[i];
                if (x < e.MinX - 8f || x > e.MaxX + 8f || z < e.MinZ - 8f || z > e.MaxZ + 8f) continue;
                LakeShape? s = e.Shape;
                if (s != null && s.Failed == null && s.IsWet(x, z)) return true;
            }
            RiverSet set = RiverSet.Current;
            return !set.IsEmpty && set.IsOnStreamWater(x, z);
        }

        private static volatile string? ProofLake, ProofStream;

        /// <summary>Main thread: the proof lines ("a silent success and a silent no-op look the same"), once each.</summary>
        internal static void LogProofs()
        {
            string? a = ProofLake, b = ProofStream;
            if (a != null) { ProofLake = null; Log.Info(a); }
            if (b != null) { ProofStream = null; Log.Info(b); }
        }

        // ------------------------------------------------------------------ the two sources

        private sealed class WaterClearSource : VegetationClearSource
        {
            public override string Name => SourceName;
            public override bool MayCoverZone(int zx, int zz) => MayCoverZoneCore(zx, zz);
            public override void PrepareZone(int zx, int zz) => PrepareZoneCore(zx, zz);
            public override bool Covers(float wx, float wz) => WaterClearing.Covers(wx, wz);
        }

        private sealed class WaterPaintSource : IGroundPaintSource
        {
            public string Name => SourceName;
            public int Order => GroundPaint.OrderWater;
            public bool MayCoverZone(int zx, int zz) => MayCoverZoneCore(zx, zz);
            public byte CodeAt(int cellX, int cellZ, float naturalY) => IsBedCell(cellX, cellZ) ? GroundPaint.Dirt : GroundPaint.None;
        }
    }
}
