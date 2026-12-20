// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using BetterWorlds.Lakes.Rivers;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>The zone prefab's own water volume (the template every tile is a copy of) and the ground height the tiles' corner depths read.</summary>
    internal static class WaterTemplate
    {
        private static bool logged;

        /// <summary>The WaterVolume of the zone prefab, or null (a dedicated server that has no prefab, or a game that moved it).</summary>
        public static WaterVolume? Get()
        {
            ZoneSystem? zs = ZoneSystem.instance;
            WaterVolume? wv = zs != null && zs.m_zonePrefab != null ? zs.m_zonePrefab.GetComponentInChildren<WaterVolume>(true) : null;
            if (wv != null && !logged) { logged = true; Log.Info("zone water template: " + Describe(wv)); }
            return wv;
        }

        public static string Describe(WaterVolume wv)
        {
            try
            {
                string s = $"'{wv.name}' layer {LayerMask.LayerToName(wv.gameObject.layer)}, surfaceOffset {wv.m_surfaceOffset:0.##}, forceDepth {wv.m_forceDepth:0.##}, globalWind {wv.m_useGlobalWind}";
                if (wv.m_waterSurface != null) s += $"; surface '{wv.m_waterSurface.name}' on layer {LayerMask.LayerToName(wv.m_waterSurface.gameObject.layer)}";
                return s;
            }
            catch (Exception ex) { return "(unreadable: " + ex.Message + ")"; }
        }

        public static void Reset() => logged = false;

        /// <summary>Loaded terrain first (it includes the player's edits), else the generator.</summary>
        public static float GroundHeight(float x, float z)
        {
            if (Heightmap.GetHeight(new Vector3(x, 0f, z), out float h)) return h;
            return WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(x, z) : 0f;
        }
    }

    /// <summary>
    /// Builds one lake's water a few milliseconds at a time (no coroutine: <see cref="WaterRuntime"/> calls <see cref="Step"/> with a budget). The shape (sampled ground and flood)
    /// is made beforehand on a worker by <see cref="ShapeService"/>; what is left is Unity objects:
    ///
    /// 1. TILES: vanilla's sea tile at its own 64 m size, on the same 64 m grid as the zones, one per grid square the mask touches. Its volume keeps the surface's material
    ///    depths but has its collider switched off; its surface copy gets its own mesh with every triangle outside the mask removed, and its 'Water'-layer colliders off (they
    ///    span the whole square and would stop raycasts over dry ground below the level).
    /// 2. BOXES: the mask as maximal rectangles, each a trigger box on the WaterVolume layer with a WaterVolume of its own (that is what swimming, floating and the underwater
    ///    view find). Separate objects, as vanilla's zone tiles are, so stepping from one box to the next is vanilla's own enter/exit bookkeeping. More than
    ///    <see cref="LakeShape.MaxBoxes"/> rectangles and the mask is coarsened (a box then reaches a little past the water; its top is level + 10 m so only an air-pocket of
    ///    ground below the level can be inside one).
    /// </summary>
    internal sealed class LakeBodyBuilder
    {
        private const float TileSize = LakeShape.TileSize;
        public readonly WaterLake Lake;
        public readonly LakeShape Shape;
        public readonly List<UnityEngine.Object> Owned = new List<UnityEngine.Object>();
        public int VisualTiles, Boxes;
        public string? Failed;
        public bool Finished { get; private set; }

        private readonly WaterVolume tpl;
        private int phase;
        private int tileIdx, boxIdx;
        private MeshRenderer? anySurface;
        private int layerVolume;
        private readonly string name;

        public LakeBodyBuilder(WaterLake lake, LakeShape shape, WaterVolume template)
        {
            Lake = lake;
            Shape = shape;
            tpl = template;
            name = "BetterLakes_" + lake.Id;
        }

        private float Level => Lake.Level;
        private float Step_ => Shape.Step;

        /// <returns>true when the lake is finished (or given up on: <see cref="Failed"/>)</returns>
        public bool Step(Stopwatch sw, float budgetMs)
        {
            if (tpl == null) { Fail("no zone water template"); return true; }
            if (Shape.Failed != null) { Fail(Shape.Failed); return true; }
            while (sw.Elapsed.TotalMilliseconds < budgetMs)
            {
                switch (phase)
                {
                    case 0:
                        if (!Shape.HasHeights) { ShapeService.EnsureHeights(Lake); return false; }     // the ground comes back from the worker
                        if (Shape.Boxes == null || Shape.TileX == null) { Fail("the shape has no tiles"); return true; }
                        if (Shape.TouchedEdge)
                            Log.Warn($"lake '{Lake.Id}': its water reaches the edge of its box - the basin is not closed there, so the shore is cut off at the box (add a Box, lower the level or press 'Fit to the natural basin')");
                        layerVolume = tpl.gameObject.layer;
                        phase = 1;
                        break;
                    case 1:
                        if (tileIdx >= Shape.TileX!.Length) { phase = 2; break; }
                        BuildTile(Shape.TileX[tileIdx], Shape.TileZ![tileIdx]);
                        tileIdx++;
                        break;
                    case 2:
                        if (anySurface == null) { Fail("no water surface was drawn"); return true; }
                        if (boxIdx >= Shape.Boxes!.Length) { Finish(); return true; }
                        BuildBox(Shape.Boxes[boxIdx++]);
                        break;
                }
            }
            return false;
        }

        private void Fail(string why)
        {
            Failed = why;
            Finished = true;
            Log.Warn($"lake '{Lake.Id}': {why}");
        }

        private void BuildTile(int tx, int tz)
        {
            float cx = tx * TileSize, cz = tz * TileSize, hs = TileSize / 2f;
            GameObject go = UnityEngine.Object.Instantiate(tpl.gameObject);
            go.name = $"{name}_{tx}_{tz}";
            go.transform.rotation = tpl.transform.rotation;
            go.transform.localScale = tpl.transform.lossyScale;
            go.transform.position = new Vector3(cx, Level - tpl.m_surfaceOffset, cz);
            foreach (Collider c in go.GetComponentsInChildren<Collider>(true)) c.enabled = false;   // the boxes are the water you touch
            Owned.Add(go);
            WaterVolume wv = go.GetComponent<WaterVolume>();
            Transform? st = tpl.m_waterSurface != null ? tpl.m_waterSurface.transform : null;
            if (st == null) { Log.Warn("zone water has no surface renderer: lakes will be invisible"); return; }
            GameObject surf = UnityEngine.Object.Instantiate(st.gameObject);
            surf.name = go.name + "_s";
            foreach (WaterVolume stray in surf.GetComponentsInChildren<WaterVolume>(true))   // never a second ocean
            {
                if (stray.gameObject == surf) UnityEngine.Object.DestroyImmediate(stray);
                else UnityEngine.Object.DestroyImmediate(stray.gameObject);
            }
            foreach (Collider c in surf.GetComponentsInChildren<Collider>(true)) c.enabled = false;
            surf.transform.rotation = st.rotation;
            surf.transform.localScale = st.lossyScale;
            surf.transform.position = go.transform.position + (st.position - tpl.transform.position);
            Owned.Add(surf);
            MeshFilter mf = surf.GetComponent<MeshFilter>();
            MeshRenderer mr = surf.GetComponent<MeshRenderer>();
            if (mf != null && mf.sharedMesh != null)
            {
                Mesh mesh = UnityEngine.Object.Instantiate(mf.sharedMesh);
                mesh.name = surf.name;
                Vector3[] verts = mesh.vertices;
                var keep = new bool[verts.Length];
                for (int v = 0; v < verts.Length; v++)
                {
                    Vector3 w = surf.transform.TransformPoint(verts[v]);
                    keep[v] = Shape.InMask(w.x, w.z);
                }
                int kept = 0;
                for (int sm = 0; sm < mesh.subMeshCount; sm++)
                {
                    int[] tris = mesh.GetTriangles(sm);
                    var outTris = new List<int>(tris.Length);
                    for (int k = 0; k + 2 < tris.Length; k += 3)
                        if (keep[tris[k]] || keep[tris[k + 1]] || keep[tris[k + 2]])
                        { outTris.Add(tris[k]); outTris.Add(tris[k + 1]); outTris.Add(tris[k + 2]); }
                    mesh.SetTriangles(outTris, sm);
                    kept += outTris.Count / 3;
                }
                Owned.Add(mesh);
                if (kept == 0) { UnityEngine.Object.Destroy(surf); UnityEngine.Object.Destroy(go); return; }   // only the margin grazed this square
                mf.sharedMesh = mesh;
            }
            wv.m_waterSurface = mr;
            wv.m_heightmap = null;          // no zone heightmap: our corner depths stand in for it (DetectWaterDepth patch)
            wv.m_forceDepth = -1f;
            wv.m_useGlobalWind = true;
            var depth = new[]
            {
                Mathf.Max(0f, Level - WaterTemplate.GroundHeight(cx - hs, cz + hs)),
                Mathf.Max(0f, Level - WaterTemplate.GroundHeight(cx + hs, cz + hs)),
                Mathf.Max(0f, Level - WaterTemplate.GroundHeight(cx + hs, cz - hs)),
                Mathf.Max(0f, Level - WaterTemplate.GroundHeight(cx - hs, cz - hs)),
            };
            WaterAccess.Tiles[wv] = new WaterAccess.Tile { Volume = wv, Depth = depth, Centre = new Vector3(cx, Level, cz), Visual = true };
            if (anySurface == null) anySurface = mr;
            VisualTiles++;
        }

        private void BuildBox(GridRect r)
        {
            float x0 = Shape.Cx(r.X) - Step_ / 2f, x1 = Shape.Cx(r.XMax - 1) + Step_ / 2f;
            float z0 = Shape.Cz(r.Y) - Step_ / 2f, z1 = Shape.Cz(r.YMax - 1) + Step_ / 2f;
            float lowest = Shape.LowestIn(r, out float avgDepth);
            float bed = float.IsNaN(lowest) ? Level - Lake.Depth : Math.Min(Level, lowest);
            float bottom = bed - 4f, top = Level + 10f;            // vanilla's box reaches 10 m above its surface too
            var go = new GameObject($"{name}_box{boxIdx}");
            go.SetActive(false);                                    // Awake waits until the box and the surface are set
            go.layer = layerVolume;
            go.transform.position = new Vector3((x0 + x1) / 2f, Level, (z0 + z1) / 2f);
            BoxCollider bc = go.AddComponent<BoxCollider>();
            bc.isTrigger = true;
            bc.size = new Vector3(x1 - x0, top - bottom, z1 - z0);
            bc.center = new Vector3(0f, (top + bottom) / 2f - Level, 0f);
            WaterVolume wv = go.AddComponent<WaterVolume>();
            wv.m_waterSurface = anySurface;                        // UpdateMaterials needs one; SetupMaterial is skipped for boxes
            wv.m_heightmap = null;
            wv.m_forceDepth = -1f;
            wv.m_useGlobalWind = true;
            wv.m_surfaceOffset = 0f;
            WaterAccess.Tiles[wv] = new WaterAccess.Tile { Volume = wv, Depth = new[] { avgDepth, avgDepth, avgDepth, avgDepth }, Centre = go.transform.position, Visual = false };
            WaterAccess.CollisionOnly.Add(wv);
            Owned.Add(go);
            go.SetActive(true);
            Boxes++;
        }

        private void Finish()
        {
            Finished = true;
            Log.Info($"lake '{Lake.Id}' built at ({Lake.X:0}, {Lake.Z:0}): level {Level:0.00}, {Shape.WetCells * Step_ * Step_:0} m2 of water, {VisualTiles} tile(s), {Boxes} box(es)" +
                     (Shape.BoxFactor > 1 ? $" (coarsened x{Shape.BoxFactor} to fit {LakeShape.MaxBoxes} boxes)" : ""));
        }

        /// <summary>Destroys everything this builder made and forgets its volumes. Safe to call twice.</summary>
        public static void Destroy(List<UnityEngine.Object> owned)
        {
            foreach (UnityEngine.Object o in owned)
            {
                if (o is GameObject go && go != null)
                    foreach (WaterVolume wv in go.GetComponentsInChildren<WaterVolume>(true)) { WaterAccess.Tiles.Remove(wv); WaterAccess.CollisionOnly.Remove(wv); }
                if (o != null) UnityEngine.Object.Destroy(o);
            }
            owned.Clear();
        }
    }
}
