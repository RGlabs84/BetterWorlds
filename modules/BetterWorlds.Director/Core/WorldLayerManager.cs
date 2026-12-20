using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using UnityEngine;

namespace BetterWorlds.Director.Core;

public enum LayerType
{
    ShapeElevation,
    SplatmapPaint,
    FoliageClearing,
    BakedTown,
    WaterVolume,
    TerritoryZone
}

[Serializable]
public class WorldLayer
{
    public string Id = Guid.NewGuid().ToString("N").Substring(0, 8);
    public string Name = "New Layer";
    public LayerType Type = LayerType.ShapeElevation;
    public bool IsEnabled = true;
    public bool IsBaked = false;
    /// <summary>0..1. Scales how far an elevation layer pulls the terrain toward its target. Paint and foliage layers ignore it.</summary>
    public float Opacity = 1.0f;
    public float ElevationValue = 35.0f;
    public float FeatherWidth = 8.0f;
    public GroundPaintType PaintType = GroundPaintType.PavedStone;
    public List<Vector3> PolygonPoints = [];
    public long CreatedUtcTicks;

    /// <summary>Zones ("x,z" with x,z = round(world/64)) this layer has been written into. Persisted per world.</summary>
    public List<string> AppliedZones = [];
    /// <summary>Unbake was requested but some zones were not loaded; they are restored when they load.</summary>
    public bool PendingUnbake = false;

    public WorldLayer()
    {
        CreatedUtcTicks = DateTime.UtcNow.Ticks;
    }
}

/// <summary>
/// Layered shape edits (elevation / ground paint / foliage) for the CURRENT world.
///
///  * The layer list lives in the world's own profile folder (world_layers.json) and is reset on every world change.
///  * Baking records, per vertex, the exact previous TerrainComp state (layer_&lt;id&gt;.undo). Unbake restores precisely those values, and
///    only where the terrain still holds what the layer wrote, so hoe / pickaxe work, other layers, lake and route cuts survive.
///  * Zones that are not loaded when a layer is baked or unbaked are handled when they load later (deferred applier).
///  * Cleared vegetation is destroyed for good; it cannot be restored by Unbake, and the UI says so.
/// </summary>
public static class WorldLayerManager
{
    private const string LayersFile = "world_layers.json";

    private static readonly List<WorldLayer> Layers = [];
    private static readonly Dictionary<string, UndoData> UndoCache = new();
    private static readonly List<Pending> PendingZones = new();
    private static readonly HashSet<string> PendingKeys = new();
    private static bool dirty;
    private static float nextSave;

    public static IReadOnlyList<WorldLayer> AllLayers => Layers;

    /// <summary>Last result of a bake / unbake, for the Utilities tab.</summary>
    public static string StatusMessage { get; private set; } = "";

    private static BepInEx.Logging.ManualLogSource? Log => BetterWorldsDirector.Log;

    // ------------------------------------------------------------------ list management

    public static WorldLayer AddLayer(string name, LayerType type, List<Vector3> polygon, float elevation = 35f, GroundPaintType paint = GroundPaintType.PavedStone)
    {
        var layer = new WorldLayer
        {
            Name = name,
            Type = type,
            ElevationValue = elevation,
            PaintType = paint,
            PolygonPoints = new List<Vector3>(polygon ?? [])
        };
        Layers.Add(layer);
        SaveLayers();
        Log?.LogInfo($"[WorldLayerManager] Created layer '{name}' ({type}) with {layer.PolygonPoints.Count} vertices.");
        return layer;
    }

    /// <summary>
    /// Deletes the layer entry. If the layer is baked, <paramref name="restoreTerrain"/> first unbakes it (exact restore); otherwise the
    /// terrain edits it made simply stay in the world and only the layer record (and its undo data) is dropped.
    /// </summary>
    public static bool RemoveLayer(string id, bool restoreTerrain = false)
    {
        int idx = Layers.FindIndex(l => l.Id == id);
        if (idx < 0) return false;
        var layer = Layers[idx];
        if (layer.IsBaked && restoreTerrain)
        {
            UnbakeLayer(id);
            if (layer.IsBaked) { Say($"Layer '{layer.Name}' still has unloaded zones to restore; not deleted yet."); return false; }
        }
        else if (layer.IsBaked && !StudioAuthority.RequireEdit("Delete layer")) return false;

        Layers.RemoveAt(idx);
        WorldConfigStore.RemoveFile(UndoFileName(id));
        UndoCache.Remove(id);
        SaveLayers();
        Say(layer.IsBaked
            ? $"Layer '{layer.Name}' forgotten. Its terrain edits stay in the world (undo data discarded)."
            : $"Layer '{layer.Name}' deleted.");
        return true;
    }

    public static void ToggleLayer(string id, bool enabled)
    {
        var layer = Layers.Find(l => l.Id == id);
        if (layer == null) return;
        if (!StudioAuthority.RequireEdit(enabled ? "Enable layer" : "Disable layer")) return;

        layer.IsEnabled = enabled;
        if (!enabled && layer.IsBaked) UnbakeLayer(id);
        else if (enabled && !layer.IsBaked) BakeLayer(id);
        SaveLayers();
    }

    public static bool MoveLayerUp(string id)
    {
        int idx = Layers.FindIndex(l => l.Id == id);
        if (idx > 0)
        {
            var item = Layers[idx];
            Layers.RemoveAt(idx);
            Layers.Insert(idx - 1, item);
            SaveLayers();
            return true;
        }
        return false;
    }

    public static bool MoveLayerDown(string id)
    {
        int idx = Layers.FindIndex(l => l.Id == id);
        if (idx >= 0 && idx < Layers.Count - 1)
        {
            var item = Layers[idx];
            Layers.RemoveAt(idx);
            Layers.Insert(idx + 1, item);
            SaveLayers();
            return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ bake

    public static bool BakeLayer(string id)
    {
        var layer = Layers.Find(l => l.Id == id);
        if (layer == null || layer.PolygonPoints.Count < 3) return false;
        if (!WorldConfigStore.InWorld) { Say("Load a world before baking layers."); return false; }
        if (!StudioAuthority.RequireEdit("Bake layer")) return false;
        if (layer.IsBaked && !layer.PendingUnbake) return true;

        var recorder = new LayerUndoRecorder();
        var ctx = new FillContext { Recorder = recorder, Opacity = layer.Opacity };
        int foliage = RunFill(layer, ctx);

        UndoData undo = GetUndo(layer.Id);
        recorder.Finish(undo);
        SaveUndo(layer.Id, undo);

        var loaded = LoadedZonesOverlapping(layer);
        foreach (var z in loaded)
        {
            string key = ZoneKey(z);
            if (!layer.AppliedZones.Contains(key)) layer.AppliedZones.Add(key);
        }
        int total = AllZonesOverlapping(layer).Count;

        layer.IsBaked = true;
        layer.PendingUnbake = false;
        QueueUnreadyLoadedZones(layer);
        SaveLayers();
        string partial = layer.AppliedZones.Count < total
            ? $" {total - layer.AppliedZones.Count} of {total} zones are not loaded; they are written when you reach them."
            : "";
        Say($"Baked '{layer.Name}' into {layer.AppliedZones.Count}/{total} zone(s); {recorder.VertexCount} vertices recorded for undo" +
            (foliage > 0 ? $", {foliage} plants removed (cannot be restored)." : ".") + partial);
        return true;
    }

    private static int RunFill(WorldLayer layer, FillContext ctx)
    {
        var poly = layer.PolygonPoints;
        int foliage = 0;
        switch (layer.Type)
        {
            case LayerType.ShapeElevation:
                ShapeFillEngine.FillElevationCore(poly, layer.ElevationValue, layer.FeatherWidth, ctx);
                break;
            case LayerType.SplatmapPaint:
                ShapeFillEngine.FillSplatmapCore(poly, layer.PaintType, ctx);
                break;
            case LayerType.FoliageClearing:
                foliage += ShapeFillEngine.FillClearFoliageCore(poly, ctx);
                break;
            case LayerType.BakedTown:
                foliage += ShapeFillEngine.FillClearFoliageCore(poly, ctx);
                ShapeFillEngine.FillElevationCore(poly, layer.ElevationValue, layer.FeatherWidth, ctx);
                ShapeFillEngine.FillSplatmapCore(poly, GroundPaintType.PavedStone, ctx);
                break;
            case LayerType.TerritoryZone:
                foliage += ShapeFillEngine.FillClearFoliageCore(poly, ctx);
                ShapeFillEngine.FillSplatmapCore(poly, GroundPaintType.Cultivated, ctx);
                break;
            case LayerType.WaterVolume:
                ShapeFillEngine.FillElevationCore(poly, layer.ElevationValue - 4f, layer.FeatherWidth, ctx);
                ShapeFillEngine.FillSplatmapCore(poly, GroundPaintType.Dirt, ctx);
                break;
        }
        return foliage;
    }

    // ------------------------------------------------------------------ unbake

    /// <summary>True if Unbake can do anything for this layer type (foliage-only layers cannot be undone).</summary>
    public static bool CanUnbake(WorldLayer layer) => layer.Type != LayerType.FoliageClearing;

    public static bool UnbakeLayer(string id)
    {
        var layer = Layers.Find(l => l.Id == id);
        if (layer == null || layer.PolygonPoints.Count < 3) return false;
        if (!StudioAuthority.RequireEdit("Unbake layer")) return false;
        if (!WorldConfigStore.InWorld) { Say("Load a world before unbaking layers."); return false; }

        if (!CanUnbake(layer))
        {
            layer.IsBaked = false;
            layer.AppliedZones.Clear();
            SaveLayers();
            Say($"'{layer.Name}': cleared vegetation cannot be restored. The layer is marked as draft; trees will not come back.");
            return true;
        }

        layer.PendingUnbake = true;
        UndoData undo = GetUndo(layer.Id);
        int restoredZones = 0, conflicts = 0, vertices = 0;

        foreach (string key in layer.AppliedZones.ToArray())
        {
            if (!TryParseZone(key, out int zx, out int zz)) { layer.AppliedZones.Remove(key); continue; }
            Heightmap? hm = FindLoadedHeightmap(zx, zz);
            if (hm == null) continue;                       // restored when it loads
            if (!RestoreZone(layer, undo, hm, zx, zz, ref vertices, ref conflicts))
            {
                // No terrain compiler could be prepared right now: the zone stays applied and its undo data stays, and the deferred applier retries it.
                EnqueueIfNeeded(layer, hm);
                continue;
            }
            layer.AppliedZones.Remove(key);
            restoredZones++;
        }

        int remaining = layer.AppliedZones.Count;
        if (remaining > 0) QueueUnreadyLoadedZones(layer);
        if (remaining == 0)
        {
            layer.IsBaked = false;
            layer.PendingUnbake = false;
            WorldConfigStore.RemoveFile(UndoFileName(layer.Id));
            UndoCache.Remove(layer.Id);
        }
        else
        {
            SaveUndo(layer.Id, undo);
        }
        SaveLayers();

        string note = layer.Type == LayerType.BakedTown || layer.Type == LayerType.TerritoryZone
            ? " Removed vegetation stays removed."
            : "";
        Say($"Unbaked '{layer.Name}': restored {vertices} vertices in {restoredZones} zone(s)" +
            (conflicts > 0 ? $", kept {conflicts} vertices that were edited after the bake" : "") +
            (remaining > 0 ? $"; {remaining} zone(s) are not loaded and are restored when you reach them" : "") + "." + note);
        return true;
    }

    /// <summary>
    /// Puts back the recorded vertices of one zone. Returns false only when the zone could not be touched (no terrain compiler available right now):
    /// the caller must then keep the zone in <c>AppliedZones</c> and the undo data in place and try again later. True = the zone is done (restored,
    /// or there was nothing recorded for it).
    /// </summary>
    private static bool RestoreZone(WorldLayer layer, UndoData undo, Heightmap hm, int zx, int zz, ref int vertices, ref int conflicts)
    {
        if (!undo.Zones.TryGetValue((zx, zz), out var entries) || entries.Count == 0) return true;
        TerrainComp? tc = TerrainEditHelper.PrepareCompiler(hm);
        if (tc == null) return false;

        bool anyHeight = false;
        int stride = hm.m_width + 1;
        foreach (var kv in entries)
        {
            int idx = kv.Key;
            UndoEntry e = kv.Value;
            if (idx < 0 || idx >= stride * stride) continue;
            VertexState cur = TerrainEditHelper.CaptureVertex(hm, tc, idx);

            if ((e.Flags & 1) != 0)
            {
                if (Near(cur.Level, e.Post.Level) && Near(cur.Smooth, e.Post.Smooth) && Near(cur.Extra, e.Post.Extra))
                {
                    TerrainEditHelper.ApplyVertexState(hm, tc, idx, e.Pre, applyHeight: true, applyPaint: false);
                    anyHeight = true;
                    vertices++;
                }
                else conflicts++;
            }
            if ((e.Flags & 2) != 0)
            {
                if (NearColor(cur.Paint, e.Post.Paint))
                {
                    TerrainEditHelper.ApplyVertexState(hm, tc, idx, e.Pre, applyHeight: false, applyPaint: true);
                    vertices++;
                }
                else conflicts++;
            }
        }
        undo.Zones.Remove((zx, zz));
        TerrainEditHelper.CommitCompiler(hm, tc, hm.transform.position, hm.m_width * hm.m_scale, paintOnly: !anyHeight);
        return true;
    }

    private static bool Near(float a, float b) => Mathf.Abs(a - b) < 0.02f;

    private static bool NearColor(Color a, Color b)
        => Mathf.Abs(a.r - b.r) < 0.02f && Mathf.Abs(a.g - b.g) < 0.02f && Mathf.Abs(a.b - b.b) < 0.02f && Mathf.Abs(a.a - b.a) < 0.02f;

    public static int BakeAll()
    {
        int count = 0;
        foreach (var layer in Layers.ToArray())
            if (layer.IsEnabled && !layer.IsBaked && BakeLayer(layer.Id)) count++;
        return count;
    }

    public static int UnbakeAll()
    {
        int count = 0;
        foreach (var layer in Layers.ToArray())
            if (layer.IsBaked && CanUnbake(layer) && UnbakeLayer(layer.Id)) count++;
        return count;
    }

    /// <summary>Short status text for the layer list.</summary>
    public static string DescribeStatus(WorldLayer layer)
    {
        if (!layer.IsBaked) return "DRAFT";
        int total = AllZonesOverlapping(layer).Count;
        string z = total > 0 ? $" {layer.AppliedZones.Count}/{total} zones" : "";
        return layer.PendingUnbake ? $"UNBAKING{z}" : $"BAKED{z}";
    }

    // ------------------------------------------------------------------ deferred zone applier (zones that load later)

    /// <summary>Called for every Heightmap.Regenerate (cheap early-out when no layer needs work).</summary>
    internal static void NotifyHeightmapLoaded(Heightmap hm)
    {
        if (Layers.Count == 0 || hm == null || hm.m_isDistantLod || !WorldConfigStore.InWorld) return;
        bool any = false;
        foreach (var l in Layers) if (l.IsBaked && l.IsEnabled || l.PendingUnbake) { any = true; break; }
        if (!any) return;
        if (!StudioAuthority.CanEditWorld) return;

        foreach (var layer in Layers) EnqueueIfNeeded(layer, hm);
    }

    /// <summary>Queues the deferred apply / restore for one layer and one loaded heightmap, if that zone still needs it.</summary>
    private static void EnqueueIfNeeded(WorldLayer layer, Heightmap hm)
    {
        if (layer.PolygonPoints.Count < 3) return;
        var zone = RebuildScheduler.ZoneOf(hm.transform.position);
        string key = ZoneKey(zone);
        bool needsApply = layer.IsBaked && layer.IsEnabled && !layer.PendingUnbake && !layer.AppliedZones.Contains(key) && ZoneOverlaps(layer, zone);
        bool needsRestore = layer.PendingUnbake && layer.AppliedZones.Contains(key);
        if (!needsApply && !needsRestore) return;

        string pk = layer.Id + "|" + key;
        if (!PendingKeys.Add(pk)) return;
        float delay = layer.Type is LayerType.FoliageClearing or LayerType.BakedTown or LayerType.TerritoryZone ? 4f : 0.1f;
        PendingZones.Add(new Pending { LayerId = layer.Id, Zone = zone, Key = pk, Hm = hm, DueAt = Time.unscaledTime + delay, Restore = needsRestore });
    }

    /// <summary>Loaded zones a bake / unbake had to skip because they were not ready yet: the applier takes them once they are.</summary>
    private static void QueueUnreadyLoadedZones(WorldLayer layer)
    {
        if (Heightmap.s_heightmaps == null) return;
        foreach (var hm in Heightmap.s_heightmaps)
        {
            if (hm == null || hm.m_isDistantLod || TerrainEditHelper.IsZoneReady(hm)) continue;
            EnqueueIfNeeded(layer, hm);
        }
    }

    private sealed class Pending
    {
        public string LayerId = "";
        public (int x, int z) Zone;
        public string Key = "";
        public Heightmap? Hm;
        public float DueAt;
        public bool Restore;
        public int Attempts;
    }

    private const int MaxRestoreAttempts = 5;

    /// <summary>Called every frame from the Director's Update.</summary>
    internal static void Pump()
    {
        if (dirty && Time.unscaledTime >= nextSave) { dirty = false; SaveLayersNow(); }
        if (PendingZones.Count == 0 || RebuildScheduler.IsBusy) return;

        float now = Time.unscaledTime;
        for (int i = 0; i < PendingZones.Count; i++)
        {
            Pending p = PendingZones[i];
            if (now < p.DueAt) continue;
            if (p.Hm == null) { PendingZones.RemoveAt(i); PendingKeys.Remove(p.Key); i--; continue; }
            // Wait until the zone's networked objects (including its saved TerrainComp) exist, otherwise we would create a duplicate TerrainComp.
            if (ZoneSystem.instance == null || !ZoneSystem.instance.IsZoneLoaded(p.Hm.transform.position))
            {
                if (now > p.DueAt + 90f) { PendingZones.RemoveAt(i); PendingKeys.Remove(p.Key); i--; }
                continue;
            }
            PendingZones.RemoveAt(i);
            PendingKeys.Remove(p.Key);

            var layer = Layers.Find(l => l.Id == p.LayerId);
            if (layer == null || p.Hm == null || !WorldConfigStore.InWorld || !StudioAuthority.CanEditWorld) return;
            string zkey = ZoneKey(p.Zone);
            try
            {
                if (p.Restore)
                {
                    if (!layer.PendingUnbake || !layer.AppliedZones.Contains(zkey)) return;
                    UndoData undo = GetUndo(layer.Id);
                    int v = 0, c = 0;
                    if (!RestoreZone(layer, undo, p.Hm, p.Zone.x, p.Zone.z, ref v, ref c))
                    {
                        // Keep the zone applied and its undo data; look again in a few seconds (a limited number of times, then the next heightmap load re-queues it).
                        if (p.Attempts < MaxRestoreAttempts)
                        {
                            string rk = layer.Id + "|" + zkey;
                            if (PendingKeys.Add(rk))
                                PendingZones.Add(new Pending { LayerId = layer.Id, Zone = p.Zone, Key = rk, Hm = p.Hm, DueAt = Time.unscaledTime + 2f, Restore = true, Attempts = p.Attempts + 1 });
                        }
                        return;
                    }
                    layer.AppliedZones.Remove(zkey);
                    if (layer.AppliedZones.Count == 0)
                    {
                        layer.IsBaked = false; layer.PendingUnbake = false;
                        WorldConfigStore.RemoveFile(UndoFileName(layer.Id)); UndoCache.Remove(layer.Id);
                        Say($"Layer '{layer.Name}' fully unbaked.");
                    }
                    else SaveUndo(layer.Id, undo);
                }
                else
                {
                    if (!layer.IsBaked || layer.AppliedZones.Contains(zkey)) return;
                    Heightmap target = p.Hm;
                    Vector3 c = target.transform.position;
                    float half = target.m_width * target.m_scale * 0.5f + 1f;
                    var recorder = new LayerUndoRecorder();
                    var ctx = new FillContext
                    {
                        Recorder = recorder,
                        Opacity = layer.Opacity,
                        HeightmapFilter = h => h == target,
                        PositionFilter = pos => Mathf.Abs(pos.x - c.x) <= half && Mathf.Abs(pos.z - c.z) <= half
                    };
                    RunFill(layer, ctx);
                    UndoData undo = GetUndo(layer.Id);
                    recorder.Finish(undo);
                    SaveUndo(layer.Id, undo);
                    layer.AppliedZones.Add(zkey);
                }
                MarkDirty();
            }
            catch (Exception ex)
            {
                Log?.LogError($"[WorldLayerManager] Deferred layer apply failed for {p.Key}: {ex}");
            }
            return;     // one zone per frame
        }
    }

    // ------------------------------------------------------------------ zones

    private static string ZoneKey((int x, int z) z) => z.x.ToString() + "," + z.z.ToString();

    private static bool TryParseZone(string key, out int x, out int z)
    {
        x = z = 0;
        string[] parts = key.Split(',');
        return parts.Length == 2 && int.TryParse(parts[0], out x) && int.TryParse(parts[1], out z);
    }

    private static bool ZoneOverlaps(WorldLayer layer, (int x, int z) zone)
    {
        ShapeFillEngine.GetBounds(layer.PolygonPoints, layer.FeatherWidth, out float minX, out float maxX, out float minZ, out float maxZ);
        float cx = zone.x * ZoneSystem.c_ZoneSize, cz = zone.z * ZoneSystem.c_ZoneSize, h = ZoneSystem.c_ZoneSize * 0.5f;
        return !(cx + h < minX || cx - h > maxX || cz + h < minZ || cz - h > maxZ);
    }

    private static List<(int x, int z)> AllZonesOverlapping(WorldLayer layer)
    {
        var list = new List<(int x, int z)>();
        if (layer.PolygonPoints.Count < 3) return list;
        ShapeFillEngine.GetBounds(layer.PolygonPoints, layer.FeatherWidth, out float minX, out float maxX, out float minZ, out float maxZ);
        int x0 = Mathf.FloorToInt((minX + 32f) / 64f), x1 = Mathf.FloorToInt((maxX + 32f) / 64f);
        int z0 = Mathf.FloorToInt((minZ + 32f) / 64f), z1 = Mathf.FloorToInt((maxZ + 32f) / 64f);
        if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) > 4096) return list;   // absurdly large polygon; don't enumerate
        for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++) list.Add((x, z));
        return list;
    }

    private static List<(int x, int z)> LoadedZonesOverlapping(WorldLayer layer)
    {
        var list = new List<(int x, int z)>();
        if (Heightmap.s_heightmaps == null) return list;
        foreach (var hm in Heightmap.s_heightmaps)
        {
            if (hm == null || hm.m_isDistantLod || !TerrainEditHelper.IsZoneReady(hm)) continue;     // an unready zone was skipped by the bake; the deferred applier gets it
            var z = RebuildScheduler.ZoneOf(hm.transform.position);
            if (ZoneOverlaps(layer, z) && !list.Contains(z)) list.Add(z);
        }
        return list;
    }

    private static Heightmap? FindLoadedHeightmap(int zx, int zz)
    {
        if (Heightmap.s_heightmaps == null) return null;
        foreach (var hm in Heightmap.s_heightmaps)
        {
            if (hm == null || hm.m_isDistantLod || !TerrainEditHelper.IsZoneReady(hm)) continue;
            var z = RebuildScheduler.ZoneOf(hm.transform.position);
            if (z.x == zx && z.z == zz) return hm;
        }
        return null;
    }

    // ------------------------------------------------------------------ persistence

    /// <summary>Called when a world finished loading its profile: read this world's layers (remote clients have none).</summary>
    internal static void LoadForWorld()
    {
        Reset();
        if (!WorldConfigStore.InWorld || WorldConfigStore.IsRemoteClient) return;
        string? json = WorldConfigStore.ReadText(LayersFile);
        if (json == null) return;
        ApplyLoadedJson(json, forceDraft: false);
    }

    /// <summary>Public compatibility entry point: re-read the current world's layers.</summary>
    public static void LoadLayers() => LoadForWorld();

    /// <summary>Layers that arrive from outside (import, live bridge) are drafts: baked flags and undo data from another world mean nothing here.</summary>
    internal static bool ReloadFromStore(bool forceDraft)
    {
        string? json = WorldConfigStore.ReadText(LayersFile);
        if (json == null) return false;
        return ApplyLoadedJson(json, forceDraft);
    }

    private static bool ApplyLoadedJson(string json, bool forceDraft)
    {
        if (!BetterJson.TryDeserialize(json, out LayerContainerDto? container, out string? error) || container?.Layers == null)
        {
            Log?.LogWarning($"[WorldLayerManager] Could not read {LayersFile}: {error}. Keeping the current layers.");
            return false;
        }
        Layers.Clear();
        foreach (var l in container.Layers)
        {
            if (l == null) continue;
            l.PolygonPoints ??= [];
            l.AppliedZones ??= [];
            if (forceDraft)
            {
                l.IsBaked = false; l.PendingUnbake = false; l.AppliedZones.Clear();
            }
            Layers.Add(l);
        }
        Log?.LogInfo($"[WorldLayerManager] Loaded {Layers.Count} layer(s) from {WorldConfigStore.ActiveWorldKey ?? "global"}.");
        if (forceDraft) SaveLayersNow();
        return true;
    }

    /// <summary>World change: drop everything (layers are per world).</summary>
    internal static void Reset()
    {
        if (dirty) SaveLayersNow();      // flush a debounced save while the world's folder is still active
        Layers.Clear();
        UndoCache.Clear();
        PendingZones.Clear();
        PendingKeys.Clear();
        dirty = false;
        StatusMessage = "";
    }

    public static void SaveLayers()
    {
        dirty = true;
        nextSave = 0f;
        SaveLayersNow();
        dirty = false;
    }

    private static void MarkDirty()
    {
        dirty = true;
        nextSave = Time.unscaledTime + 3f;
    }

    private static void SaveLayersNow()
    {
        // Layers only exist inside a world; in the menu there is nothing to persist (and no per-world folder to put it in).
        if (!WorldConfigStore.InWorld || WorldConfigStore.IsRemoteClient) return;
        try
        {
            var container = new LayerContainerDto { Layers = Layers.ToArray() };
            WorldConfigStore.WriteText(LayersFile, BetterJson.ToJson(container, true));
        }
        catch (Exception ex)
        {
            Log?.LogError($"[WorldLayerManager] Failed to save layers: {ex.Message}");
        }
    }

    [Serializable]
    private class LayerContainerDto
    {
        public WorldLayer[] Layers = [];
    }

    private static void Say(string message)
    {
        StatusMessage = message;
        Log?.LogInfo("[WorldLayerManager] " + message);
        try
        {
            if (Player.m_localPlayer != null) Player.m_localPlayer.Message(MessageHud.MessageType.TopLeft, message);
        }
        catch { /* feedback only */ }
    }

    // ------------------------------------------------------------------ undo data

    private static string UndoFileName(string layerId) => "layer_" + layerId + ".undo";

    internal sealed class UndoEntry
    {
        public byte Flags;               // 1 = height, 2 = paint
        public VertexState Pre;
        public VertexState Post;
    }

    internal sealed class UndoData
    {
        public readonly Dictionary<(int x, int z), Dictionary<int, UndoEntry>> Zones = new();
    }

    private static UndoData GetUndo(string layerId)
    {
        if (UndoCache.TryGetValue(layerId, out var cached)) return cached;
        var data = new UndoData();
        byte[]? bytes = WorldConfigStore.ReadBytes(UndoFileName(layerId));
        if (bytes != null && bytes.Length > 0)
        {
            try { ReadUndo(bytes, data); }
            catch (Exception ex) { Log?.LogWarning($"[WorldLayerManager] Undo data for layer {layerId} is unreadable ({ex.Message}); unbake will restore nothing for it."); }
        }
        UndoCache[layerId] = data;
        return data;
    }

    private static void SaveUndo(string layerId, UndoData data)
    {
        UndoCache[layerId] = data;
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionMode.Compress, true))
        using (var bw = new BinaryWriter(gz))
        {
            bw.Write(1);
            bw.Write(data.Zones.Count);
            foreach (var z in data.Zones)
            {
                bw.Write(z.Key.x); bw.Write(z.Key.z); bw.Write(z.Value.Count);
                foreach (var e in z.Value)
                {
                    bw.Write(e.Key); bw.Write(e.Value.Flags);
                    WriteState(bw, e.Value.Pre); WriteState(bw, e.Value.Post);
                }
            }
        }
        WorldConfigStore.WriteBytes(UndoFileName(layerId), ms.ToArray());
    }

    private static void ReadUndo(byte[] bytes, UndoData data)
    {
        using var ms = new MemoryStream(bytes);
        using var gz = new GZipStream(ms, CompressionMode.Decompress);
        using var br = new BinaryReader(gz);
        if (br.ReadInt32() != 1) return;
        int zones = br.ReadInt32();
        for (int i = 0; i < zones; i++)
        {
            int x = br.ReadInt32(), z = br.ReadInt32(), n = br.ReadInt32();
            var dict = new Dictionary<int, UndoEntry>(n);
            for (int k = 0; k < n; k++)
            {
                int idx = br.ReadInt32();
                var e = new UndoEntry { Flags = br.ReadByte(), Pre = ReadState(br), Post = ReadState(br) };
                dict[idx] = e;
            }
            data.Zones[(x, z)] = dict;
        }
    }

    private static void WriteState(BinaryWriter bw, VertexState s)
    {
        bw.Write((byte)((s.ModifiedHeight ? 1 : 0) | (s.ModifiedPaint ? 2 : 0)));
        bw.Write(s.Level); bw.Write(s.Smooth); bw.Write(s.Extra);
        bw.Write(s.Paint.r); bw.Write(s.Paint.g); bw.Write(s.Paint.b); bw.Write(s.Paint.a);
    }

    private static VertexState ReadState(BinaryReader br)
    {
        byte bits = br.ReadByte();
        return new VertexState
        {
            ModifiedHeight = (bits & 1) != 0,
            ModifiedPaint = (bits & 2) != 0,
            Level = br.ReadSingle(), Smooth = br.ReadSingle(), Extra = br.ReadSingle(),
            Paint = new Color(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle())
        };
    }

    /// <summary>Collects the previous state of every vertex a bake touches, then adds the resulting state.</summary>
    private sealed class LayerUndoRecorder : IVertexRecorder
    {
        private sealed class ZoneRec
        {
            public Heightmap Hm = null!;
            public TerrainComp Tc = null!;
            public readonly Dictionary<int, UndoEntry> Entries = new();
        }

        private readonly Dictionary<(int x, int z), ZoneRec> zones = new();

        public int VertexCount
        {
            get { int n = 0; foreach (var z in zones.Values) n += z.Entries.Count; return n; }
        }

        public void Touch(Heightmap hm, TerrainComp tc, int idx, bool height, bool paint)
        {
            var key = RebuildScheduler.ZoneOf(hm.transform.position);
            if (!zones.TryGetValue(key, out var zone))
            {
                zone = new ZoneRec { Hm = hm, Tc = tc };
                zones[key] = zone;
            }
            if (!zone.Entries.TryGetValue(idx, out var e))
            {
                e = new UndoEntry { Pre = TerrainEditHelper.CaptureVertex(hm, tc, idx) };
                zone.Entries[idx] = e;
            }
            if (height) e.Flags |= 1;
            if (paint) e.Flags |= 2;
        }

        /// <summary>Capture the post-bake state and merge into the layer's undo data (first writer of a vertex keeps the original "pre").</summary>
        public void Finish(UndoData into)
        {
            foreach (var z in zones)
            {
                if (!into.Zones.TryGetValue(z.Key, out var dict))
                {
                    dict = new Dictionary<int, UndoEntry>();
                    into.Zones[z.Key] = dict;
                }
                foreach (var kv in z.Value.Entries)
                {
                    kv.Value.Post = TerrainEditHelper.CaptureVertex(z.Value.Hm, z.Value.Tc, kv.Key);
                    if (dict.TryGetValue(kv.Key, out var old))
                    {
                        old.Flags |= kv.Value.Flags;
                        old.Post = kv.Value.Post;
                    }
                    else dict[kv.Key] = kv.Value;
                }
            }
        }
    }
}
