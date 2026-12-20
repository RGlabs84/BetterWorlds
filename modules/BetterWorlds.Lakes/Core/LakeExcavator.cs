using System;
using System.Collections.Generic;
using System.Diagnostics;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Lakes.Core
{
    /// <summary>
    /// Digs a lake bowl (and builds a rim where the surroundings are lower than the water) into the persistent TerrainComp data of every
    /// LOADED zone around the lake, through <see cref="TerrainEditHelper"/> (so it is saved with the world and replicated like hoe work).
    /// Repeating it is safe: every target is computed from the natural ground, not from the current ground.
    ///
    /// The work is spread over frames (a big lake touches hundreds of zones, and every zone rebuild bakes a collider): a few zones per
    /// frame within a small time budget, driven by <see cref="Pump"/> from the plugin's Update. A zone whose objects are still loading
    /// (<see cref="TerrainEditHelper.PrepareCompiler(Heightmap)"/> returns null) is retried for a while and never counted as dug.
    /// <see cref="LakeDefinition.Excavated"/> is set only when the whole bowl area was loaded AND something was actually changed.
    /// </summary>
    internal static class LakeExcavator
    {
        /// <summary>A lake may build up at most this much ground (a rim / fill) before the operation is refused.</summary>
        public const float MaxFillMeters = 25f;

        private const float TileHalfDiagonal = 46f;          // 64 m zone: half diagonal = 45.25 m
        private const double FrameBudgetMs = 4.0;
        private const int MaxScanTilesPerFrame = 12;
        private const int MaxWriteTilesPerFrame = 3;          // every written zone is also rebuilt (mesh + collider) in the same frame
        private const float ReadyTimeoutSeconds = 15f;

        private enum Phase { Scan, Write }

        private sealed class Job
        {
            public LakeDefinition Lake = null!;
            public Action<bool, string>? OnFinished;
            public Vector2 Center;
            public float Outer;
            public readonly List<Heightmap> Tiles = new();
            public int RequiredZones, MissingZones;
            public Phase Phase = Phase.Scan;
            public int ScanIndex;
            public float MaxFill, MaxCut;
            public readonly Queue<Heightmap> Pending = new();
            public float WriteStartedAt;
            public int Touched, AlreadyThere, NotReady, Gone;

            // restore mode (put back the ground an earlier bowl dug, where a moved / shrunk lake no longer needs it)
            public bool Restore;
            public string RestoreName = "";
            public float OldRadius, OldLevel, OldBed;
            public Vector2 KeepCenter;
            public float KeepOuter, KeepRadius;       // inside the new bowl: the dig owns the vertex (height within KeepOuter, bed paint within KeepRadius)
        }

        private static Job? job;

        public static bool IsBusy => job != null;

        /// <summary>"scanning 12/80" / "digging 5/80" for the Studio.</summary>
        public static string Progress
        {
            get
            {
                Job? j = job;
                if (j == null) return "";
                return j.Phase == Phase.Scan ? $"checking the ground {j.ScanIndex}/{j.Tiles.Count}" : $"digging, {j.Pending.Count} zone(s) left";
            }
        }

        /// <summary>
        /// Starts digging. Returns false (with a reason) when it cannot start; otherwise the work continues over the next frames and
        /// <paramref name="onFinished"/> is called once with (changedSomething, summary).
        /// </summary>
        public static bool Start(LakeDefinition lake, Action<bool, string>? onFinished, out string message)
        {
            message = "";
            if (job != null) { message = "A lake is already being dug (" + Progress + ").  Wait for it to finish."; return false; }
            if (!StudioAuthority.RequireEdit("Excavate lake bowl")) { message = "Admin/host only."; return false; }
            if (!WorldConfigStore.InWorld) { message = "Load a world first."; return false; }
            var all = Heightmap.s_heightmaps;
            if (all == null || all.Count == 0) { message = "No terrain is loaded."; return false; }

            var j = new Job
            {
                Lake = lake,
                OnFinished = onFinished,
                Center = new Vector2(lake.Center.x, lake.Center.z),
                Outer = LakeBowl.OuterRadius(lake.Radius)
            };

            // Which zones does the bowl reach, and which of them are loaded?
            var loadedZones = new HashSet<(int, int)>();
            foreach (Heightmap hm in all)
            {
                if (hm == null || hm.m_isDistantLod || hm.m_heights == null || hm.m_buildData == null) continue;
                Vector3 hp = hm.transform.position;
                if (Vector2.Distance(new Vector2(hp.x, hp.z), j.Center) > j.Outer + TileHalfDiagonal) continue;
                j.Tiles.Add(hm);
                loadedZones.Add(ZoneOf(hp));
            }
            if (j.Tiles.Count == 0) { message = "The lake is outside the loaded terrain. Walk to it first."; return false; }

            float zs = ZoneSystem.c_ZoneSize;
            int zxMin = (int)Math.Round((j.Center.x - j.Outer) / zs), zxMax = (int)Math.Round((j.Center.x + j.Outer) / zs);
            int zzMin = (int)Math.Round((j.Center.y - j.Outer) / zs), zzMax = (int)Math.Round((j.Center.y + j.Outer) / zs);
            for (int zx = zxMin; zx <= zxMax; zx++)
            {
                for (int zz = zzMin; zz <= zzMax; zz++)
                {
                    float dx = Math.Max(Math.Abs(j.Center.x - zx * zs) - zs * 0.5f, 0f);
                    float dz = Math.Max(Math.Abs(j.Center.y - zz * zs) - zs * 0.5f, 0f);
                    if (dx * dx + dz * dz >= j.Outer * j.Outer) continue;     // this zone is outside the bowl
                    j.RequiredZones++;
                    if (!loadedZones.Contains((zx, zz))) j.MissingZones++;
                }
            }

            job = j;
            message = $"Digging '{lake.Name}' over {j.Tiles.Count} zone(s)...";
            return true;
        }

        /// <summary>
        /// Puts back the natural ground where an EARLIER bowl of a lake that has since moved or shrunk dug it, and where the new bowl does not need it
        /// (outside the new bowl's shelf for the height, outside its bed radius for the paint). Safe against other edits: a vertex is only touched when it
        /// still holds exactly what the old bowl wrote (height equal to the old bowl's target there, bed paint exactly the bed colour), so a hoe edit
        /// or another lake's bowl on top of the old one is left alone. Only LOADED zones can be restored; the rest stay as they are. Same frame
        /// budget and callback as <see cref="Start"/>.
        /// </summary>
        public static bool StartRestore(string name, float oldX, float oldZ, float oldRadius, float oldLevel, float oldBed,
                                        float newX, float newZ, float newRadius, Action<bool, string>? onFinished, out string message)
        {
            message = "";
            if (job != null) { message = "A lake is already being dug (" + Progress + ")."; return false; }
            if (!StudioAuthority.CanEditWorld || !WorldConfigStore.InWorld) { message = "Admin/host only."; return false; }
            var all = Heightmap.s_heightmaps;
            if (all == null || all.Count == 0) { message = "No terrain is loaded."; return false; }

            var j = new Job
            {
                Restore = true,
                RestoreName = name,
                OnFinished = onFinished,
                Center = new Vector2(oldX, oldZ),
                Outer = LakeBowl.OuterRadius(oldRadius),
                OldRadius = oldRadius, OldLevel = oldLevel, OldBed = oldBed,
                KeepCenter = new Vector2(newX, newZ),
                KeepOuter = LakeBowl.OuterRadius(newRadius),
                KeepRadius = newRadius,
                Phase = Phase.Write
            };
            foreach (Heightmap hm in all)
            {
                if (hm == null || hm.m_isDistantLod || hm.m_heights == null || hm.m_buildData == null) continue;
                Vector3 hp = hm.transform.position;
                if (Vector2.Distance(new Vector2(hp.x, hp.z), j.Center) > j.Outer + TileHalfDiagonal) continue;
                j.Tiles.Add(hm);
                j.Pending.Enqueue(hm);
            }
            if (j.Tiles.Count == 0) { message = "The old bowl is outside the loaded terrain."; return false; }
            j.WriteStartedAt = Time.unscaledTime;
            job = j;
            message = $"Putting back the ground of the old bowl of '{name}' over {j.Tiles.Count} zone(s)...";
            return true;
        }

        /// <summary>Called every frame from the plugin's Update.</summary>
        public static void Pump()
        {
            Job? j = job;
            if (j == null) return;
            try
            {
                if (!StillValid(j)) { Finish(j, false, "The lake was removed or reloaded while it was being dug; stopped. Zones already dug stay dug."); return; }
                if (j.Phase == Phase.Scan) PumpScan(j);
                else PumpWrite(j);
            }
            catch (Exception ex)
            {
                BetterWorldsDirector.Log?.LogError($"[BetterLakes] Excavation failed: {ex}");
                Finish(j, j.Touched > 0, "The excavation stopped because of an error (see the log). Zones already dug stay dug; press Excavate again to finish.");
            }
        }

        /// <summary>The world is being left: drop the job without calling back (the UI is being reset too).</summary>
        public static void Cancel() => job = null;

        private static bool StillValid(Job j)
        {
            if (!WorldConfigStore.InWorld) return false;
            return j.Restore || LakeRuntime.Config.Lakes.Contains(j.Lake);
        }

        // ------------------------------------------------------------------ phase 1: dry run (nothing is changed)

        private static void PumpScan(Job j)
        {
            var sw = Stopwatch.StartNew();
            int done = 0;
            while (j.ScanIndex < j.Tiles.Count && done < MaxScanTilesPerFrame)
            {
                Heightmap hm = j.Tiles[j.ScanIndex++];
                done++;
                if (hm != null) ScanTile(j, hm);
                if (sw.Elapsed.TotalMilliseconds > FrameBudgetMs) break;
            }
            if (j.ScanIndex < j.Tiles.Count) return;

            if (j.MaxFill > MaxFillMeters)
            {
                Finish(j, false,
                    $"The ground around the lake is up to {j.MaxFill:F0} m lower than the water level; a rim that tall would be a cliff. " +
                    "Use 'Fit water level to the lowest shore point' or lower the water level (limit: " + MaxFillMeters.ToString("F0") + " m). Nothing was changed.");
                return;
            }

            foreach (Heightmap hm in j.Tiles)
                if (hm != null) j.Pending.Enqueue(hm);
            j.Phase = Phase.Write;
            j.WriteStartedAt = Time.unscaledTime;
        }

        private static void ScanTile(Job j, Heightmap hm)
        {
            LakeDefinition lake = j.Lake;
            int stride = hm.m_width + 1;
            for (int z = 0; z < stride; z++)
            {
                for (int x = 0; x < stride; x++)
                {
                    Vector3 wp = TerrainEditHelper.GetVertexWorldPos(hm, x, z);
                    float dist = Vector2.Distance(new Vector2(wp.x, wp.z), j.Center);
                    if (dist >= j.Outer) continue;
                    float natural = TerrainEditHelper.GetVertexBaseWorldHeight(hm, null, x, z);
                    float target = LakeBowl.Target(dist, lake.Radius, lake.WaterLevel, lake.BedDepth, natural);
                    float diff = target - natural;
                    if (diff > j.MaxFill) j.MaxFill = diff;
                    if (-diff > j.MaxCut) j.MaxCut = -diff;
                }
            }
        }

        // ------------------------------------------------------------------ phase 2: write the deltas, a few zones per frame

        private static void PumpWrite(Job j)
        {
            if (!StudioAuthority.CanEditWorld) { Finish(j, j.Touched > 0, "Admin/host only; stopped."); return; }

            var sw = Stopwatch.StartNew();
            var rebuilt = new List<Heightmap>(MaxWriteTilesPerFrame);
            int attempts = j.Pending.Count;       // each pending zone gets at most one try per frame: a zone that is not ready must not spin
            int written = 0;

            while (attempts-- > 0 && j.Pending.Count > 0 && written < MaxWriteTilesPerFrame)
            {
                Heightmap hm = j.Pending.Dequeue();
                if (hm == null) { j.Gone++; continue; }

                TerrainComp? comp = TerrainEditHelper.PrepareCompiler(hm);
                if (comp == null)
                {
                    // null = "not edited, try again later": the zone's objects are still loading (or it just unloaded).
                    if (Time.unscaledTime - j.WriteStartedAt > ReadyTimeoutSeconds) j.NotReady++;
                    else j.Pending.Enqueue(hm);
                    continue;
                }

                if (j.Restore ? RestoreTile(j, hm, comp) : WriteTile(j, hm, comp))
                {
                    TerrainEditHelper.CommitCompiler(comp);
                    rebuilt.Add(hm);
                    j.Touched++;
                }
                else j.AlreadyThere++;
                written++;

                if (sw.Elapsed.TotalMilliseconds > FrameBudgetMs) break;
            }

            if (rebuilt.Count > 0) TerrainEditHelper.RebuildHeightmaps(rebuilt);     // one water-volume refresh per frame, not per zone

            if (j.Pending.Count == 0) Complete(j);
        }

        /// <returns>true if at least one vertex of the zone was changed.</returns>
        private static bool WriteTile(Job j, Heightmap hm, TerrainComp comp)
        {
            LakeDefinition lake = j.Lake;
            bool modified = false;
            int stride = hm.m_width + 1;
            for (int z = 0; z < stride; z++)
            {
                for (int x = 0; x < stride; x++)
                {
                    Vector3 wp = TerrainEditHelper.GetVertexWorldPos(hm, x, z);
                    float dist = Vector2.Distance(new Vector2(wp.x, wp.z), j.Center);
                    if (dist >= j.Outer) continue;
                    float natural = TerrainEditHelper.GetVertexBaseWorldHeight(hm, comp, x, z);
                    float target = LakeBowl.Target(dist, lake.Radius, lake.WaterLevel, lake.BedDepth, natural);
                    if (Mathf.Abs(target - wp.y) < 0.02f) continue;

                    TerrainEditHelper.SetVertexWorldHeight(hm, comp, x, z, target);
                    // The lake bed is painted with alpha 0 ON PURPOSE: alpha is the vegetation mask, so grass and plants do not regrow on the bed.
                    if (dist < lake.Radius)
                        TerrainEditHelper.SetVertexPaint(hm, comp, x, z, new Color(1f, 0f, 0f, 0f), 1f, overwriteAlpha: true);
                    modified = true;
                }
            }
            return modified;
        }

        /// <returns>true if at least one vertex of the zone was put back.</returns>
        private static bool RestoreTile(Job j, Heightmap hm, TerrainComp comp)
        {
            if (comp.m_modifiedHeight == null || comp.m_modifiedPaint == null || comp.m_paintMask == null) return false;
            bool modified = false;
            int stride = hm.m_width + 1;
            var clean = new VertexState();       // not modified at all: the ground the world generates
            for (int z = 0; z < stride; z++)
            {
                for (int x = 0; x < stride; x++)
                {
                    Vector3 wp = TerrainEditHelper.GetVertexWorldPos(hm, x, z);
                    var xz = new Vector2(wp.x, wp.z);
                    float dist = Vector2.Distance(xz, j.Center);
                    if (dist >= j.Outer) continue;
                    int idx = z * stride + x;
                    if (idx >= comp.m_modifiedHeight.Length || idx >= comp.m_paintMask.Length) continue;
                    float distNew = Vector2.Distance(xz, j.KeepCenter);

                    bool height = false, paint = false;
                    if (comp.m_modifiedHeight[idx] && distNew >= j.KeepOuter)
                    {
                        float natural = TerrainEditHelper.GetVertexBaseWorldHeight(hm, comp, x, z);
                        float dug = LakeBowl.Target(dist, j.OldRadius, j.OldLevel, j.OldBed, natural);
                        height = Mathf.Abs(dug - natural) > 0.02f && Mathf.Abs(wp.y - dug) < 0.05f;     // still exactly what the old bowl wrote
                    }
                    if (comp.m_modifiedPaint[idx] && dist < j.OldRadius && distNew >= j.KeepRadius)
                    {
                        Color c = comp.m_paintMask[idx];
                        paint = c.r > 0.99f && c.g < 0.01f && c.b < 0.01f && c.a < 0.01f;               // exactly the bed paint (1, 0, 0, 0)
                    }
                    if (!height && !paint) continue;
                    TerrainEditHelper.ApplyVertexState(hm, comp, idx, clean, applyHeight: height, applyPaint: paint);
                    modified = true;
                }
            }
            return modified;
        }

        // ------------------------------------------------------------------ done

        private static void Complete(Job j)
        {
            if (j.Restore)
            {
                string rmsg = $"Old bowl of '{j.RestoreName}': {j.Touched} zone(s) put back to the natural ground" + (j.AlreadyThere > 0 ? $", {j.AlreadyThere} had nothing to put back" : "") +
                              (j.NotReady + j.Gone > 0 ? $"; {j.NotReady + j.Gone} zone(s) were still loading and keep the old dig" : "") + ".";
                Finish(j, j.Touched > 0, rmsg);
                return;
            }
            bool complete = j.MissingZones == 0 && j.NotReady == 0 && j.Gone == 0;
            bool edited = j.Touched > 0;
            bool markedNow = false;
            if (edited && complete && !j.Lake.Excavated) { j.Lake.Excavated = true; markedNow = true; }

            string msg = $"Lake '{j.Lake.Name}': dug {j.MaxCut:F1} m deep at most, built up {j.MaxFill:F1} m at most, {j.Touched} zone(s) changed";
            if (j.AlreadyThere > 0) msg += $", {j.AlreadyThere} already matched";
            msg += ".";
            if (!complete)
            {
                int unfinished = j.MissingZones + j.NotReady + j.Gone;
                msg += $" Not finished: {unfinished} of {j.RequiredZones} zone(s) around the lake were not loaded or still loading. Stand near the lake and press Excavate again (it only adds what is missing); the lake is not marked as dug until the whole bowl is done.";
            }
            else if (!edited)
            {
                msg += " The ground already matches the bowl; nothing to do.";
            }
            Finish(j, edited || markedNow, msg);
        }

        private static void Finish(Job j, bool changed, string message)
        {
            if (!ReferenceEquals(job, j)) return;
            job = null;
            try { j.OnFinished?.Invoke(changed, message); }
            catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[BetterLakes] Excavation callback failed: {ex.Message}"); }
        }

        private static (int, int) ZoneOf(Vector3 pos)
            => ((int)Math.Round(pos.x / ZoneSystem.c_ZoneSize), (int)Math.Round(pos.z / ZoneSystem.c_ZoneSize));

        // ------------------------------------------------------------------ level fitting (unchanged)

        /// <summary>The highest water level at which the loaded shore ring does not spill: the lowest ground on a ring at the shore radius, minus a little.</summary>
        public static bool TryFitLevel(LakeDefinition lake, out float level, out string message)
        {
            level = lake.WaterLevel;
            message = "";
            float lowest = float.MaxValue;
            int samples = 0;
            const int ring = 32;
            for (int i = 0; i < ring; i++)
            {
                float a = i * (Mathf.PI * 2f / ring);
                var p = new Vector3(lake.Center.x + Mathf.Cos(a) * lake.Radius, 0f, lake.Center.z + Mathf.Sin(a) * lake.Radius);
                Heightmap? hm = Heightmap.FindHeightmap(p);
                if (hm == null || hm.m_buildData == null) continue;
                // natural ground, so the answer does not change after the lake has been dug
                if (!hm.GetWorldBaseHeight(p, out float g)) continue;
                samples++;
                if (g < lowest) lowest = g;
            }
            if (samples < ring / 2)
            {
                message = "Not enough of the shore is loaded. Walk to the lake first.";
                return false;
            }
            level = Mathf.Clamp(lowest - 0.3f, LakeDefinition.MinLevel + 0.5f, LakeDefinition.MaxLevel);
            message = $"Water level set to {level:F1} m: the lowest shore point ({lowest:F1} m) now stays dry.";
            return true;
        }
    }
}
