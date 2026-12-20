using System;
using System.Collections;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using BetterWorlds.Routes.Roads;
using UnityEngine;

namespace BetterWorlds.Routes.Core
{
    public sealed class CarveStatus
    {
        public bool Running;
        public int Done;
        public int Total;
        public int ChunksEdited;
        public int ChunksMissing;
        public int ChunksFailed;
        public int ObjectsCleared;
        public int ObjectsReseated;
        public string Message = "";
    }

    /// <summary>
    /// Writes a road into the terrain through the persistent TerrainComp (heights and ground paint), a few chunks per frame.
    /// Only chunks that are loaded on THIS machine can be edited; the rest are reported, not silently skipped.
    /// The edit is absolute (computed from the natural base height), so carving the same route again gives the same ground.
    /// </summary>
    public static class RouteCarverEngine
    {
        private struct Seg
        {
            public float ax, az, ay, bx, bz, by;
            public float minX, maxX, minZ, maxZ;
        }

        private struct ObjRec
        {
            public ZNetView View;
            public float PreGround;
            public bool Clear;
        }

        public static long ZoneKey(float x, float z)
        {
            int zx = Mathf.FloorToInt((x + 32f) / 64f);
            int zz = Mathf.FloorToInt((z + 32f) / 64f);
            return ZoneKeyOf(zx, zz);
        }

        /// <summary>The key of the game's zone (zx, zz): what <see cref="ZoneKey(float, float)"/> returns for any point in it.</summary>
        public static long ZoneKeyOf(int zx, int zz) => ZoneCorridor.KeyOf(zx, zz);

        /// <summary>Carve every resident chunk the route touches. <paramref name="onlyZones"/> limits the chunks (auto-carve); null = all.</summary>
        public static IEnumerator CarveRoutine(RoutePath route, CarveStatus status, HashSet<long>? onlyZones = null, HashSet<long>? doneZones = null)
        {
            status.Running = true;
            status.Done = status.Total = status.ChunksEdited = status.ChunksMissing = status.ChunksFailed = status.ObjectsCleared = status.ObjectsReseated = 0;
            status.Message = "Preparing road profile...";

            if (route == null || WorldGenerator.instance == null || ZNetScene.instance == null)
            {
                status.Message = "No world is loaded.";
                status.Running = false;
                yield break;
            }

            List<Vector3> profile = route.BuildProfile();
            if (profile.Count < 2)
            {
                status.Message = "The route needs at least two waypoints (or Point A and Point B).";
                status.Running = false;
                yield break;
            }

            float hw = Mathf.Max(0.5f, route.Width * 0.5f);
            float reach = hw + 3f;
            var segs = new Seg[profile.Count - 1];
            float bMinX = float.MaxValue, bMaxX = float.MinValue, bMinZ = float.MaxValue, bMaxZ = float.MinValue;
            for (int i = 0; i < segs.Length; i++)
            {
                Vector3 a = profile[i], b = profile[i + 1];
                segs[i] = new Seg
                {
                    ax = a.x, az = a.z, ay = a.y, bx = b.x, bz = b.z, by = b.y,
                    minX = Mathf.Min(a.x, b.x) - reach, maxX = Mathf.Max(a.x, b.x) + reach,
                    minZ = Mathf.Min(a.z, b.z) - reach, maxZ = Mathf.Max(a.z, b.z) + reach
                };
                bMinX = Mathf.Min(bMinX, segs[i].minX); bMaxX = Mathf.Max(bMaxX, segs[i].maxX);
                bMinZ = Mathf.Min(bMinZ, segs[i].minZ); bMaxZ = Mathf.Max(bMaxZ, segs[i].maxZ);
            }

            // Chunks resident on this machine that the corridor touches.
            var resident = new HashSet<long>();
            var hms = new List<Heightmap>();
            foreach (Heightmap hm in Heightmap.s_heightmaps.ToArray())
            {
                if (hm == null || hm.m_isDistantLod) continue;
                Vector3 c = hm.transform.position;
                resident.Add(ZoneKey(c.x, c.z));
                if (c.x < bMinX - 48f || c.x > bMaxX + 48f || c.z < bMinZ - 48f || c.z > bMaxZ + 48f) continue;
                if (DistanceToProfile(segs, c.x, c.z, out _) > 48f + reach) continue;
                long key = ZoneKey(c.x, c.z);
                if (onlyZones != null && !onlyZones.Contains(key)) continue;
                hms.Add(hm);
            }

            // Zones along the route that are not loaded here.
            var needed = new HashSet<long>();
            foreach (Vector3 p in profile)
            {
                needed.Add(ZoneKey(p.x, p.z));
                needed.Add(ZoneKey(p.x + reach, p.z + reach));
                needed.Add(ZoneKey(p.x - reach, p.z - reach));
                needed.Add(ZoneKey(p.x + reach, p.z - reach));
                needed.Add(ZoneKey(p.x - reach, p.z + reach));
            }
            foreach (long k in needed)
                if (!resident.Contains(k) && (onlyZones == null || onlyZones.Contains(k))) status.ChunksMissing++;

            status.Total = hms.Count;
            if (hms.Count == 0)
            {
                status.Message = status.ChunksMissing > 0
                    ? $"None of the route's chunks are loaded on this machine ({status.ChunksMissing} missing). Walk along the route and carve again."
                    : "Nothing to carve.";
                status.Running = false;
                yield break;
            }

            // Natural objects in the corridor: remember how high the ground was under them BEFORE the edit.
            status.Message = "Scanning trees and rocks...";
            var recs = new List<ObjRec>();
            ZNetView[] views = new ZNetView[ZNetScene.instance.m_instances.Count];
            ZNetScene.instance.m_instances.Values.CopyTo(views, 0);
            for (int i = 0; i < views.Length; i++)
            {
                ZNetView v = views[i];
                if (v != null && v.IsValid())
                {
                    Vector3 p = v.transform.position;
                    if (p.x >= bMinX && p.x <= bMaxX && p.z >= bMinZ && p.z <= bMaxZ)
                    {
                        float d = DistanceToProfile(segs, p.x, p.z, out _);
                        if (d <= reach && IsNaturalScenery(v) && Heightmap.GetHeight(p, out float pre))
                            recs.Add(new ObjRec { View = v, PreGround = pre, Clear = d <= hw + 0.5f });
                    }
                }
                if ((i & 511) == 511) yield return null;
            }

            // The carve itself, a few chunks per frame.
            Color paint = PaintColor(route.Style);
            bool clearVeg = route.Style == RoadStyle.ClearedTrack;
            var touched = new List<Heightmap>();
            for (int h = 0; h < hms.Count; h++)
            {
                Heightmap hm = hms[h];
                if (hm != null)
                {
                    CarveResult result = CarveChunk(hm, segs, hw, paint, clearVeg);
                    if (result == CarveResult.Edited)
                    {
                        status.ChunksEdited++;
                        touched.Add(hm);
                    }
                    // A zone counts as done only when it was edited or truly needed no change. A chunk that could not be edited
                    // (no terrain compiler, no authority right now) is retried by auto-carve.
                    if (doneZones != null && result != CarveResult.Failed) { Vector3 c = hm.transform.position; doneZones.Add(ZoneKey(c.x, c.z)); }
                    else if (result == CarveResult.Failed) status.ChunksFailed++;
                }
                status.Done = h + 1;
                status.Message = $"Carving... {status.Done}/{status.Total} chunks";
                if (h % 3 == 2) yield return null;
            }

            // Natural objects: remove what is now in the road, set the rest back on the new ground.
            status.Message = "Clearing and re-seating trees and rocks...";
            int n = 0;
            foreach (ObjRec r in recs)
            {
                if (r.View != null && r.View.IsValid())
                {
                    try
                    {
                        if (r.Clear)
                        {
                            if (ShapeFillEngine.TryDestroyNetworkedObject(r.View.gameObject)) status.ObjectsCleared++;
                        }
                        else if (Heightmap.GetHeight(r.View.transform.position, out float post) && Mathf.Abs(post - r.PreGround) > 0.15f)
                        {
                            Reseat(r.View, post - r.PreGround);
                            status.ObjectsReseated++;
                        }
                    }
                    catch (Exception ex)
                    {
                        RouteState.Log?.LogWarning($"[BetterRoutes] Could not update an object near the road: {ex.Message}");
                    }
                }
                if ((++n & 127) == 0) yield return null;
            }

            LiftPlayerIfBuried();
            status.Message = $"Carved {status.ChunksEdited} chunk(s)" +
                             (status.ChunksMissing > 0 ? $"; {status.ChunksMissing} route chunk(s) are not loaded here - walk there and carve again" : "") +
                             (status.ChunksFailed > 0 ? $"; {status.ChunksFailed} chunk(s) could not be edited (no terrain compiler or no permission) and will be retried" : "") +
                             $". Cleared {status.ObjectsCleared} tree/rock object(s) from the road, re-seated {status.ObjectsReseated}.";
            RouteState.Log?.LogInfo($"[BetterRoutes] '{route.Name}': {status.Message}");
            status.Running = false;
        }

        private enum CarveResult { Edited, NothingToDo, Failed }

        private static CarveResult CarveChunk(Heightmap hm, Seg[] segs, float hw, Color paint, bool clearVeg)
        {
            int num = hm.m_width + 1;
            float baseY = hm.transform.position.y;
            float half = hm.m_width * hm.m_scale * 0.5f;
            Vector3 origin = hm.transform.position;
            bool modified = false;

            // Only the segments that can reach this chunk.
            var local = new List<int>();
            for (int i = 0; i < segs.Length; i++)
            {
                Seg s = segs[i];
                if (s.maxX < origin.x - half - 1f || s.minX > origin.x + half + 1f || s.maxZ < origin.z - half - 1f || s.minZ > origin.z + half + 1f) continue;
                local.Add(i);
            }
            if (local.Count == 0) return CarveResult.NothingToDo;

            TerrainComp? comp = TerrainEditHelper.PrepareCompiler(hm);
            if (comp == null) return CarveResult.Failed;

            for (int y = 0; y < num; y++)
            {
                for (int x = 0; x < num; x++)
                {
                    float wx = origin.x - half + x * hm.m_scale;
                    float wz = origin.z - half + y * hm.m_scale;

                    float bestD = float.MaxValue, bestT = 0f; int bestSeg = -1;
                    for (int li = 0; li < local.Count; li++)
                    {
                        Seg s = segs[local[li]];
                        float dx = s.bx - s.ax, dz = s.bz - s.az;
                        float l2 = dx * dx + dz * dz;
                        float t = l2 < 1e-6f ? 0f : Mathf.Clamp01(((wx - s.ax) * dx + (wz - s.az) * dz) / l2);
                        float px = s.ax + dx * t - wx, pz = s.az + dz * t - wz;
                        float d = Mathf.Sqrt(px * px + pz * pz);
                        if (d < bestD) { bestD = d; bestT = t; bestSeg = local[li]; }
                    }
                    if (bestSeg < 0) continue;

                    // Flat road bed over the middle 60%, smooth shoulder to the natural ground (the numbers live in RoadShape: the roads built into world generation use them too).
                    float w = RoadShape.BedWeight(bestD, hw);
                    if (w <= 0f) continue;

                    Seg sg = segs[bestSeg];
                    float target = Mathf.Lerp(sg.ay, sg.by, bestT);
                    int idx = y * num + x;
                    float baseH = TerrainEditHelper.GetVertexBaseWorldHeightByIndex(hm, comp, idx);
                    float newH = Mathf.Lerp(baseH, target, w);
                    TerrainEditHelper.SetVertexWorldHeight(hm, comp, idx, baseY, newH);

                    // SetVertexPaint changes only r, g, b and always keeps the alpha channel (Ashlands lava mask, Mistlands mist),
                    // so dirt / paved roads can never turn Ashlands ground into lava.
                    TerrainEditHelper.SetVertexPaint(hm, comp, x, y, paint, w);
                    if (clearVeg) ClearVegetationAlpha(hm, comp, x, y, idx, w);
                    modified = true;
                }
            }

            if (!modified) return CarveResult.NothingToDo;
            TerrainEditHelper.CommitCompiler(hm, comp, origin, half);
            return CarveResult.Edited;
        }

        // "Cleared track" = the game's own ClearVegetation paint, which zeroes alpha (grass and bushes stop growing there).
        // The shared paint helper deliberately never touches alpha, so this style writes it itself.
        private static void ClearVegetationAlpha(Heightmap hm, TerrainComp comp, int x, int y, int idx, float w)
        {
            if (comp.m_paintMask == null || comp.m_modifiedPaint == null || idx < 0 || idx >= comp.m_paintMask.Length) return;
            Color c = comp.m_paintMask[idx];
            c.a = Mathf.Lerp(c.a, 0f, w);
            comp.m_paintMask[idx] = c;
            comp.m_modifiedPaint[idx] = true;
            if (hm.m_paintMask != null && x >= 0 && x < hm.m_paintMask.width && y >= 0 && y < hm.m_paintMask.height)
                hm.m_paintMask.SetPixel(x, y, c);
        }

        private static float DistanceToProfile(Seg[] segs, float x, float z, out int nearest)
        {
            float best = float.MaxValue;
            nearest = -1;
            for (int i = 0; i < segs.Length; i++)
            {
                Seg s = segs[i];
                float dx = s.bx - s.ax, dz = s.bz - s.az;
                float l2 = dx * dx + dz * dz;
                float t = l2 < 1e-6f ? 0f : Mathf.Clamp01(((x - s.ax) * dx + (z - s.az) * dz) / l2);
                float px = s.ax + dx * t - x, pz = s.az + dz * t - z;
                float d = px * px + pz * pz;
                if (d < best) { best = d; nearest = i; }
            }
            return Mathf.Sqrt(best);
        }

        /// <summary>Trees, logs, stumps, rocks and wild pickables that world generation placed. Never player pieces, anything with a creator, or location contents.</summary>
        private static bool IsNaturalScenery(ZNetView v)
        {
            if (v.GetComponent<Piece>() != null) return false;
            ZDO zdo = v.GetZDO();
            if (zdo == null || zdo.GetLong(ZDOVars.s_creator, 0L) != 0L) return false;
            if (v.GetComponent<TreeBase>() == null && v.GetComponent<TreeLog>() == null && v.GetComponent<Destructible>() == null
                && v.GetComponent<MineRock>() == null && v.GetComponent<MineRock5>() == null && v.GetComponent<Pickable>() == null)
                return false;
            Vector3 p = v.transform.position;
            if (Location.GetLocation(p, false) != null) return false;
            if (!PrivateArea.CheckAccess(p, 0f, false, false)) return false;
            if (EffectArea.IsPointInsideArea(p, EffectArea.Type.PlayerBase, 0f) != null) return false;   // around a player's workbench / base
            // LIMITATION: a tree that grew from a sapling a player planted looks exactly like a wild one. Plant.Grow() instantiates the grown
            // prefab with no creator, no Piece and no ZDO marker (Plant.cs:181-206), so there is nothing reliable to test; only wards and the
            // player-base area above protect it.
            return true;
        }

        private static void Reseat(ZNetView v, float deltaY)
        {
            v.ClaimOwnership();
            Vector3 p = v.transform.position;
            p.y += deltaY;
            v.GetZDO().SetPosition(p);
            v.transform.position = p;
        }

        private static void LiftPlayerIfBuried()
        {
            Player? pl = Player.m_localPlayer;
            if (pl == null) return;
            Vector3 pos = pl.transform.position;
            if (Heightmap.GetHeight(pos, out float ground) && pos.y < ground - 0.3f)
            {
                pl.transform.position = new Vector3(pos.x, ground + 0.5f, pos.z);
                if (pl.m_body != null) pl.m_body.linearVelocity = Vector3.zero;
            }
        }

        private static Color PaintColor(RoadStyle style)
        {
            return style switch
            {
                RoadStyle.DirtTrail => new Color(1f, 0f, 0f, 1f),       // Red channel = dirt
                RoadStyle.PavedStone => new Color(0f, 0f, 1f, 1f),      // Blue channel = paved
                RoadStyle.Cobblestone => new Color(0f, 0f, 1f, 1f),     // Same paving texture as PavedStone (the game has only one)
                RoadStyle.ClearedTrack => new Color(0f, 0f, 0f, 0f),    // Alpha 0 = cleared vegetation
                _ => new Color(1f, 0f, 0f, 1f)
            };
        }

        /// <summary>Is this X/Z on any enabled route's road bed? Used by <c>IRouteDirector</c>.</summary>
        public static bool IsOnRoad(List<Seg2> segs, float x, float z, out float width)
        {
            width = 0f;
            foreach (Seg2 s in segs)
            {
                if (x < s.MinX || x > s.MaxX || z < s.MinZ || z > s.MaxZ) continue;
                float dx = s.Bx - s.Ax, dz = s.Bz - s.Az;
                float l2 = dx * dx + dz * dz;
                float t = l2 < 1e-6f ? 0f : Mathf.Clamp01(((x - s.Ax) * dx + (z - s.Az) * dz) / l2);
                float px = s.Ax + dx * t - x, pz = s.Az + dz * t - z;
                if (px * px + pz * pz <= s.Half * s.Half) { width = s.Half * 2f; return true; }
            }
            return false;
        }

        public readonly struct Seg2
        {
            public readonly float Ax, Az, Bx, Bz, Half, MinX, MaxX, MinZ, MaxZ;
            public Seg2(Vector3 a, Vector3 b, float halfWidth)
            {
                Ax = a.x; Az = a.z; Bx = b.x; Bz = b.z; Half = halfWidth;
                MinX = Mathf.Min(a.x, b.x) - halfWidth; MaxX = Mathf.Max(a.x, b.x) + halfWidth;
                MinZ = Mathf.Min(a.z, b.z) - halfWidth; MaxZ = Mathf.Max(a.z, b.z) + halfWidth;
            }
        }
    }
}
