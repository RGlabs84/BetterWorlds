using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Director.Core;

public enum GroundPaintType
{
    Dirt,
    PavedStone,
    Cultivated,
    Clear
}

/// <summary>Receives the state of every vertex BEFORE a fill changes it (layer undo).</summary>
internal interface IVertexRecorder
{
    void Touch(Heightmap hm, TerrainComp tc, int idx, bool height, bool paint);
}

/// <summary>Optional restrictions / hooks for a fill (used by layers and the deferred zone applier).</summary>
internal sealed class FillContext
{
    public Func<Heightmap, bool>? HeightmapFilter;     // null = every loaded heightmap
    public Func<Vector3, bool>? PositionFilter;        // foliage: only objects for which this is true
    public IVertexRecorder? Recorder;
    public float Opacity = 1f;                         // elevation only
}

/// <summary>
/// Geometric shape engine providing 2D polygon drawing, point-in-polygon containment testing,
/// boundary distance feathering, and enclosed area fill operations (Elevation leveling,
/// Splatmap ground painting, Foliage mass-clearing).
/// All world-editing entry points require <see cref="StudioAuthority.CanEditWorld"/> and a real loaded world.
/// </summary>
public static class ShapeFillEngine
{
    /// <summary>Jordan curve ray-crossing test in the horizontal XZ plane.</summary>
    public static bool IsPointInPolygon(float wx, float wz, List<Vector3> polygon)
    {
        if (polygon == null || polygon.Count < 3) return false;

        bool inside = false;
        int j = polygon.Count - 1;

        for (int i = 0; i < polygon.Count; i++)
        {
            float xi = polygon[i].x, zi = polygon[i].z;
            float xj = polygon[j].x, zj = polygon[j].z;

            bool intersect = ((zi > wz) != (zj > wz)) &&
                             (wx < (xj - xi) * (wz - zi) / (zj - zi) + xi);
            if (intersect)
            {
                inside = !inside;
            }
            j = i;
        }

        return inside;
    }

    /// <summary>Minimum Euclidean distance from a point (wx, wz) to any edge of the polygon.</summary>
    public static float DistanceToPolygonEdge(float wx, float wz, List<Vector3> polygon)
    {
        if (polygon == null || polygon.Count < 2) return float.MaxValue;

        float minDist = float.MaxValue;
        Vector2 pt = new Vector2(wx, wz);

        for (int i = 0; i < polygon.Count; i++)
        {
            int next = (i + 1) % polygon.Count;
            Vector2 p1 = new Vector2(polygon[i].x, polygon[i].z);
            Vector2 p2 = new Vector2(polygon[next].x, polygon[next].z);

            float dist = DistancePointToSegment(pt, p1, p2);
            if (dist < minDist) minDist = dist;
        }

        return minDist;
    }

    private static float DistancePointToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lenSq = ab.sqrMagnitude;
        if (lenSq < 0.0001f) return Vector2.Distance(p, a);

        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
        Vector2 projection = a + ab * t;
        return Vector2.Distance(p, projection);
    }

    internal static void GetBounds(List<Vector3> polygon, float margin, out float minX, out float maxX, out float minZ, out float maxZ)
    {
        minX = float.MaxValue; maxX = float.MinValue; minZ = float.MaxValue; maxZ = float.MinValue;
        foreach (var p in polygon)
        {
            if (p.x < minX) minX = p.x;
            if (p.x > maxX) maxX = p.x;
            if (p.z < minZ) minZ = p.z;
            if (p.z > maxZ) maxZ = p.z;
        }
        minX -= margin; maxX += margin; minZ -= margin; maxZ += margin;
    }

    private static List<Heightmap> LoadedHeightmaps()
    {
        return Heightmap.s_heightmaps != null && Heightmap.s_heightmaps.Count > 0
            ? new List<Heightmap>(Heightmap.s_heightmaps)
            : new List<Heightmap>(UnityEngine.Object.FindObjectsByType<Heightmap>(FindObjectsSortMode.None));
    }

    private static bool Overlaps(Heightmap hm, float minX, float maxX, float minZ, float maxZ)
    {
        Vector3 c = hm.transform.position;
        float half = hm.m_width * hm.m_scale * 0.5f;
        return !(c.x + half < minX || c.x - half > maxX || c.z + half < minZ || c.z - half > maxZ);
    }

    private static bool CanEdit(string action)
    {
        if (!WorldConfigStore.InWorld)
        {
            BetterWorldsDirector.Log?.LogWarning($"[ShapeFillEngine] {action}: no world is loaded.");
            return false;
        }
        return StudioAuthority.RequireEdit(action);
    }

    // ------------------------------------------------------------------ elevation

    /// <summary>
    /// Levels or raises terrain inside the polygon to targetHeight (absolute world Y). Inside the polygon the terrain reaches the target
    /// exactly; outside, a skirt of <paramref name="featherWidth"/> metres blends back to the natural terrain with a smoothstep, so the
    /// weight is continuous across the polygon edge. Persists into each zone's TerrainComp.
    /// </summary>
    public static int FillElevation(List<Vector3> polygon, float targetHeight, float featherWidth = 8.0f)
    {
        if (!CanEdit("Shape fill (elevation)")) return 0;
        return FillElevationCore(polygon, targetHeight, featherWidth, null);
    }

    internal static int FillElevationCore(List<Vector3> polygon, float targetHeight, float featherWidth, FillContext? ctx)
    {
        if (polygon == null || polygon.Count < 3) return 0;
        if (float.IsNaN(targetHeight) || float.IsInfinity(targetHeight)) return 0;
        featherWidth = Mathf.Max(0f, featherWidth);
        float opacity = Mathf.Clamp01(ctx?.Opacity ?? 1f);

        GetBounds(polygon, featherWidth, out float minX, out float maxX, out float minZ, out float maxZ);

        int modifiedCount = 0;
        var weights = new List<KeyValuePair<int, float>>();

        foreach (var hm in LoadedHeightmaps())
        {
            if (hm == null || hm.m_isDistantLod || hm.m_heights == null) continue;
            if (ctx?.HeightmapFilter != null && !ctx.HeightmapFilter(hm)) continue;
            if (!Overlaps(hm, minX, maxX, minZ, maxZ)) continue;

            int count = hm.m_width + 1;
            weights.Clear();
            for (int z = 0; z < count; z++)
            {
                for (int x = 0; x < count; x++)
                {
                    Vector3 worldPt = TerrainEditHelper.GetVertexWorldPos(hm, x, z);
                    if (worldPt.x < minX || worldPt.x > maxX || worldPt.z < minZ || worldPt.z > maxZ) continue;

                    float w;
                    if (IsPointInPolygon(worldPt.x, worldPt.z, polygon))
                    {
                        w = 1f;
                    }
                    else if (featherWidth > 0.01f)
                    {
                        float edgeDist = DistanceToPolygonEdge(worldPt.x, worldPt.z, polygon);
                        if (edgeDist >= featherWidth) continue;
                        float t = 1f - edgeDist / featherWidth;
                        w = t * t * (3f - 2f * t);
                    }
                    else
                    {
                        continue;
                    }
                    w *= opacity;
                    if (w > 0.001f) weights.Add(new KeyValuePair<int, float>(z * count + x, w));
                }
            }
            if (weights.Count == 0) continue;

            TerrainComp? compiler = TerrainEditHelper.PrepareCompiler(hm);
            if (compiler == null) continue;

            foreach (var kv in weights)
            {
                int idx = kv.Key;
                ctx?.Recorder?.Touch(hm, compiler, idx, true, false);
                float current = TerrainEditHelper.GetVertexWorldHeight(hm, idx);
                float newWorldH = Mathf.Lerp(current, targetHeight, kv.Value);
                TerrainEditHelper.SetVertexWorldHeight(hm, compiler, idx, hm.transform.position.y, newWorldH);
                modifiedCount++;
            }

            Vector3 hmPos = hm.transform.position;
            TerrainEditHelper.CommitCompiler(hm, compiler, hmPos, hm.m_width * hm.m_scale, false);
        }

        return modifiedCount;
    }

    // ------------------------------------------------------------------ splatmap

    /// <summary>Paints the enclosed polygon (Paved Stone, Dirt, Cultivated, Clear). Only zones the polygon touches get a TerrainComp.</summary>
    public static int FillSplatmap(List<Vector3> polygon, GroundPaintType paintType)
    {
        if (!CanEdit("Shape fill (ground paint)")) return 0;
        return FillSplatmapCore(polygon, paintType, null);
    }

    internal static int FillSplatmapCore(List<Vector3> polygon, GroundPaintType paintType, FillContext? ctx)
    {
        if (polygon == null || polygon.Count < 3) return 0;

        // Only r, g, b of these are used; alpha is preserved by SetVertexPaint.
        Color paintColor = paintType switch
        {
            GroundPaintType.Dirt => new Color(1f, 0f, 0f, 1f),
            GroundPaintType.PavedStone => new Color(0f, 0f, 1f, 1f),
            GroundPaintType.Cultivated => new Color(0f, 1f, 0f, 1f),
            _ => new Color(0f, 0f, 0f, 0f)
        };

        GetBounds(polygon, 0f, out float minX, out float maxX, out float minZ, out float maxZ);

        int paintedCount = 0;
        var inside = new List<int>();

        foreach (var hm in LoadedHeightmaps())
        {
            if (hm == null || hm.m_isDistantLod || hm.m_paintMask == null) continue;
            if (ctx?.HeightmapFilter != null && !ctx.HeightmapFilter(hm)) continue;
            if (!Overlaps(hm, minX, maxX, minZ, maxZ)) continue;

            int count = hm.m_width + 1;
            inside.Clear();
            for (int ty = 0; ty < count; ty++)
            {
                for (int tx = 0; tx < count; tx++)
                {
                    Vector3 worldPt = TerrainEditHelper.GetVertexWorldPos(hm, tx, ty);
                    if (worldPt.x < minX || worldPt.x > maxX || worldPt.z < minZ || worldPt.z > maxZ) continue;
                    if (IsPointInPolygon(worldPt.x, worldPt.z, polygon)) inside.Add(ty * count + tx);
                }
            }
            if (inside.Count == 0) continue;     // no TerrainComp is created for zones the shape does not touch

            TerrainComp? compiler = TerrainEditHelper.PrepareCompiler(hm);
            if (compiler == null) continue;

            foreach (int idx in inside)
            {
                ctx?.Recorder?.Touch(hm, compiler, idx, false, true);
                TerrainEditHelper.SetVertexPaint(hm, compiler, idx % count, idx / count, paintColor);
                paintedCount++;
            }

            TerrainEditHelper.CommitCompiler(hm, compiler, hm.transform.position, hm.m_width * hm.m_scale, true);
        }

        return paintedCount;
    }

    // ------------------------------------------------------------------ foliage

    /// <summary>
    /// Clears trees, bushes, logs and rocks inside the polygon by destroying their ZDOs. Player-built pieces, anything with a creator,
    /// characters, objects without a networked view, and dungeon interiors (y &gt; 2500) are never touched.
    /// One-shot: it affects what is loaded right now.
    /// </summary>
    public static int FillClearFoliage(List<Vector3> polygon)
    {
        if (!CanEdit("Shape fill (clear foliage)")) return 0;
        return FillClearFoliageCore(polygon, null);
    }

    internal static int FillClearFoliageCore(List<Vector3> polygon, FillContext? ctx)
    {
        if (polygon == null || polygon.Count < 3) return 0;

        int cleared = 0;
        foreach (var d in UnityEngine.Object.FindObjectsByType<Destructible>(FindObjectsSortMode.None))
        {
            if (d == null) continue;
            if ((d.m_destructibleType & (DestructibleType.Default | DestructibleType.Tree)) == 0) continue;
            if (TryClear(d.gameObject, polygon, ctx)) cleared++;
        }
        foreach (var t in UnityEngine.Object.FindObjectsByType<TreeBase>(FindObjectsSortMode.None))
        {
            if (t == null) continue;
            if (TryClear(t.gameObject, polygon, ctx)) cleared++;
        }
        return cleared;
    }

    private static bool TryClear(GameObject go, List<Vector3> polygon, FillContext? ctx)
    {
        Vector3 pos = go.transform.position;
        if (pos.y > 2500f) return false;                                   // dungeon interiors share XZ with the overworld
        if (!IsPointInPolygon(pos.x, pos.z, polygon)) return false;
        if (ctx?.PositionFilter != null && !ctx.PositionFilter(pos)) return false;
        if (go.GetComponentInParent<Piece>() != null) return false;        // player-built
        return DestroyNetworkedObjectChecked(go);
    }

    public static void DestroyNetworkedObject(GameObject go) => DestroyNetworkedObjectChecked(go);

    /// <summary>
    /// Destroys a networked object (ZDO included). Returns false, and does nothing, for objects without a valid ZNetView, objects with a
    /// creator (player-built / player-placed), and when no ZNetScene exists. Never destroys a local-only copy.
    /// </summary>
    public static bool TryDestroyNetworkedObject(GameObject go) => DestroyNetworkedObjectChecked(go);

    private static bool DestroyNetworkedObjectChecked(GameObject go)
    {
        if (go == null || ZNetScene.instance == null) return false;
        ZNetView nview = go.GetComponent<ZNetView>() ?? go.GetComponentInParent<ZNetView>();
        if (nview == null || !nview.IsValid()) return false;               // never local-only destroy: it would desync
        ZDO zdo = nview.GetZDO();
        if (zdo == null || zdo.GetLong(ZDOVars.s_creator, 0L) != 0L) return false;

        nview.ClaimOwnership();
        ZNetScene.instance.Destroy(nview.gameObject);
        return true;
    }
}
