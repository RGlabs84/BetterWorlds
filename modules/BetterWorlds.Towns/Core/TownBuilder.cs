using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Towns.Core;

public sealed class BakeStatus
{
    public bool Running;
    public int Done;
    public int Total;
    public string Message = "";
}

public sealed class BakeRequest
{
    public string TownName = "Frontier Outpost";
    public Vector3 Center;
    public float Radius = 65f;
    public List<string> Files = new();
    public bool Stronghold;
    public string StrongholdFaction = "Greydwarf";
    public bool SpawnNpcs;
    public bool LevelGround = true;
    public bool ClearTrees = true;
    public bool ReplacePrevious = true;
    public bool Smellatory;
    public bool Sanctuary = true;
    public bool Indestructible = true;
}

/// <summary>
/// Builds a town from blueprints: lays out the lots, optionally levels the ground under every building and clears the natural scenery in
/// the footprints, then creates the pieces a few per frame as normal networked world objects (tagged so the bake can be replaced later).
/// </summary>
public static class TownBuilder
{
    private const int PiecesPerFrame = 40;
    private const int MaxTotalPieces = 12000;

    private struct Foot
    {
        public float Cx, Cz, Hw, Hd, Rx, Rz, Fx, Fz, Level;
        public float MinX, MaxX, MinZ, MaxZ;
    }

    private struct ObjRec
    {
        public ZNetView View;
        public float PreGround;
        public bool Clear;
    }

    public static IEnumerator BakeRoutine(BakeRequest req, BakeStatus st)
    {
        st.Running = true;
        st.Done = st.Total = 0;
        st.Message = "Checking...";

        // ---- guards ----------------------------------------------------------------------------------------------------------
        if (ZNetScene.instance == null || WorldGenerator.instance == null || ZDOMan.instance == null) { Fail(st, "No world is loaded."); yield break; }
        if (req.Files.Count == 0) { Fail(st, "Select at least one blueprint first."); yield break; }
        if (Mathf.Abs(req.Center.x) + Mathf.Abs(req.Center.z) < 0.5f) { Fail(st, "Mark the town area first (Mark Area at Player / Crosshair). Nothing was built."); yield break; }
        float worldRadius = WorldSize.Current.WorldRadius;
        if (new Vector2(req.Center.x, req.Center.z).magnitude > worldRadius) { Fail(st, $"That spot is outside the world (radius {worldRadius:0} m)."); yield break; }
        if (WorldConfigStore.IsRemoteClient && Player.m_localPlayer != null)
        {
            Vector3 pp = Player.m_localPlayer.transform.position;
            if (new Vector2(pp.x - req.Center.x, pp.z - req.Center.z).magnitude > 150f)
            {
                Fail(st, "On a server you must stand within 150 m of the town site while it is built (pieces created far from you are not sent to the server).");
                yield break;
            }
        }

        // ---- previous bake (checked now, removed only once the new build is certain to start) -----------------------------------
        int prev = TownBakeRegistry.PieceCount(req.TownName);
        if (prev > 0 && !req.ReplacePrevious) { Fail(st, $"'{req.TownName}' was already baked ({prev} pieces). Turn on 'Replace the previous bake' or pick another name."); yield break; }

        // ---- blueprints --------------------------------------------------------------------------------------------------------
        var blueprints = new List<BlueprintData>();
        var unreadable = new List<string>();
        foreach (string file in req.Files)
        {
            BlueprintData? bp = BlueprintReader.Load(file);
            if (bp != null) blueprints.Add(bp); else unreadable.Add(Path.GetFileName(file));
            yield return null;
        }
        if (blueprints.Count == 0) { Fail(st, "None of the selected blueprint files could be read: " + string.Join(", ", unreadable)); yield break; }

        // ---- plan --------------------------------------------------------------------------------------------------------------
        Vector3 center = req.Center;
        if (Mathf.Abs(center.y) < 0.001f) center = TownPopulationEngine.WithGround(center);
        TownPlan plan = TownBlueprintFitter.GeneratePlan(req.TownName, center, req.Radius, blueprints);
        if (plan.Buildings.Count == 0) { Fail(st, "No building fits inside that radius. Raise the radius or pick smaller blueprints."); yield break; }

        int totalPieces = 0;
        foreach (var b in plan.Buildings) totalPieces += b.Blueprint.Pieces.Count;
        if (totalPieces > MaxTotalPieces) { Fail(st, $"The plan has {totalPieces} pieces (limit {MaxTotalPieces}). Select fewer blueprints."); yield break; }

        // ---- ground ------------------------------------------------------------------------------------------------------------
        int chunksEdited = 0, chunksMissing = 0, cleared = 0, reseated = 0;
        if (req.LevelGround || req.ClearTrees)
        {
            st.Message = "Levelling the ground and clearing the footprints...";
            var lv = new LevelResult();
            yield return LevelRoutine(plan, req.LevelGround, req.ClearTrees, lv, st);
            chunksEdited = lv.ChunksEdited; chunksMissing = lv.ChunksMissing; cleared = lv.Cleared; reseated = lv.Reseated;
        }

        // ---- previous bake: everything that could fail (blueprints, plan, limits) has passed, so the old town can go now -------------
        if (prev > 0)
        {
            var (removed, missed) = TownBakeRegistry.RemoveBake(req.TownName);
            Plugin.Log?.LogInfo($"[BetterTowns] Replacing the previous bake of '{req.TownName}': removed {removed} piece(s), {missed} could not be reached from this machine.");
            st.Message = $"Removed {removed} piece(s) of the previous bake ({missed} unreachable)...";
            yield return null;
        }

        // ---- pieces ------------------------------------------------------------------------------------------------------------
        st.Total = totalPieces;
        st.Done = 0;
        var created = new List<string>(totalPieces);
        // The registry holds this live list from now on and is flushed to disk every few hundred pieces, so a bake that is interrupted
        // (logout, world reload, an error) can still be replaced or removed later.
        TownBakeRegistry.BeginRecord(req.TownName, created);
        int sinceFlush = 0;
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var prefabCache = new Dictionary<string, GameObject?>();
        int spawned = 0;
        int frameCount = 0;

        foreach (PlacedBuilding building in plan.Buildings)
        {
            BlueprintData bp = building.Blueprint;
            Vector3 origin = new Vector3(building.WorldPosition.x, building.LevelY, building.WorldPosition.z);
            Quaternion rot = building.WorldRotation;
            Vector3 bpCenter = bp.Center;

            foreach (var piece in bp.Pieces)
            {
                st.Done++;
                if (!prefabCache.TryGetValue(piece.Prefab, out GameObject? prefab))
                {
                    prefab = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(piece.Prefab) : null;
                    prefabCache[piece.Prefab] = prefab;
                }
                if (prefab == null) { missing.Add(piece.Prefab); continue; }

                Vector3 localOffset = piece.Position - new Vector3(bpCenter.x, bp.MinBounds.y, bpCenter.z);
                Vector3 worldPos = origin + rot * localOffset;
                Quaternion worldRot = rot * piece.Rotation;

                try
                {
                    GameObject go = UnityEngine.Object.Instantiate(prefab, worldPos, worldRot);
                    ZNetView? view = go.GetComponent<ZNetView>();
                    if (view != null && view.IsValid())
                    {
                        if (piece.Scale != Vector3.one) view.SetLocalScale(piece.Scale);
                        ZDO zdo = view.GetZDO();
                        zdo.Set(TownPopulationEngine.TownTag.GetStableHashCode(), req.TownName);
                        created.Add(TownBakeRegistry.Encode(zdo.m_uid));
                    }
                    spawned++;
                    if (++sinceFlush >= 300) { sinceFlush = 0; TownBakeRegistry.Flush(); }
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning($"[BetterTowns] Could not create '{piece.Prefab}': {ex.Message}");
                }

                if (++frameCount >= PiecesPerFrame)
                {
                    frameCount = 0;
                    st.Message = $"Building '{req.TownName}'... {st.Done}/{st.Total} pieces";
                    yield return null;
                }
            }
        }

        TownBakeRegistry.EndRecord();

        // ---- town record, people, territory -------------------------------------------------------------------------------------
        TownState state = TownPopulationEngine.RegisterTown(req.TownName, center, req.Radius, req.Stronghold, req.SpawnNpcs);
        state.StrongholdFaction = req.StrongholdFaction;
        state.SmellatoryTerritory = req.Smellatory;
        state.SmellatorySanctuary = req.Sanctuary;
        state.SmellatoryIndestructible = req.Indestructible;
        string people = TownPopulationEngine.PopulateTown(state);

        string territory = "";
        if (req.Smellatory)
        {
            SmellatoryTownBridge.Result r = SmellatoryTownBridge.SyncTerritory(req.TownName, center, req.Radius, req.Sanctuary, req.Indestructible, noMonsters: !req.Stronghold);
            territory = " " + r.Message;
        }
        TownPopulationEngine.Save();

        var sb = new System.Text.StringBuilder();
        sb.Append($"Built '{req.TownName}': {plan.Buildings.Count} building(s), {spawned} piece(s).");
        if (req.LevelGround) sb.Append(chunksMissing > 0 ? $" Ground levelled in {chunksEdited} chunk(s); {chunksMissing} chunk(s) of the footprints were NOT loaded, so buildings there may float or sink." : $" Ground levelled in {chunksEdited} chunk(s).");
        else sb.Append(" Ground was NOT levelled: buildings on slopes can float or sink.");
        if (req.ClearTrees) sb.Append($" Cleared {cleared} tree/rock object(s), re-seated {reseated}.");
        if (missing.Count > 0) sb.Append($" {missing.Count} piece type(s) do not exist in this game and were skipped: {string.Join(", ", Take(missing, 6))}{(missing.Count > 6 ? ", ..." : "")}.");
        if (unreadable.Count > 0) sb.Append($" Unreadable blueprint(s): {string.Join(", ", unreadable)}.");
        sb.Append(' ').Append(people).Append(territory);

        st.Message = sb.ToString();
        Plugin.Log?.LogInfo($"[BetterTowns] {st.Message}");
        st.Running = false;
    }

    private static void Fail(BakeStatus st, string msg)
    {
        st.Message = msg;
        st.Running = false;
        Plugin.Log?.LogWarning($"[BetterTowns] Bake stopped: {msg}");
    }

    private static IEnumerable<string> Take(IEnumerable<string> src, int n)
    {
        int i = 0;
        foreach (string s in src) { if (i++ >= n) yield break; yield return s; }
    }

    // ====================================================================================================== ground

    private sealed class LevelResult
    {
        public int ChunksEdited, ChunksMissing, Cleared, Reseated;
    }

    private static IEnumerator LevelRoutine(TownPlan plan, bool level, bool clearTrees, LevelResult res, BakeStatus st)
    {
        var feet = new List<Foot>();
        float bMinX = float.MaxValue, bMaxX = float.MinValue, bMinZ = float.MaxValue, bMaxZ = float.MinValue;
        const float shoulder = 4f;
        foreach (PlacedBuilding b in plan.Buildings)
        {
            Vector3 right = b.WorldRotation * Vector3.right, fwd = b.WorldRotation * Vector3.forward;
            float hw = b.Width * 0.5f + TownBlueprintFitter.FootprintMargin, hd = b.Depth * 0.5f + TownBlueprintFitter.FootprintMargin;
            float ex = Mathf.Abs(right.x) * hw + Mathf.Abs(fwd.x) * hd + shoulder;
            float ez = Mathf.Abs(right.z) * hw + Mathf.Abs(fwd.z) * hd + shoulder;
            var f = new Foot
            {
                Cx = b.WorldPosition.x, Cz = b.WorldPosition.z, Hw = hw, Hd = hd,
                Rx = right.x, Rz = right.z, Fx = fwd.x, Fz = fwd.z, Level = b.LevelY,
                MinX = b.WorldPosition.x - ex, MaxX = b.WorldPosition.x + ex, MinZ = b.WorldPosition.z - ez, MaxZ = b.WorldPosition.z + ez
            };
            feet.Add(f);
            bMinX = Mathf.Min(bMinX, f.MinX); bMaxX = Mathf.Max(bMaxX, f.MaxX);
            bMinZ = Mathf.Min(bMinZ, f.MinZ); bMaxZ = Mathf.Max(bMaxZ, f.MaxZ);
        }

        // Natural scenery near the footprints, with the ground height under it BEFORE any edit.
        var recs = new List<ObjRec>();
        if (clearTrees && ZNetScene.instance != null)
        {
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
                        float w = BestWeight(feet, p.x, p.z, out _);
                        if (w > 0f && IsNaturalScenery(v) && Heightmap.GetHeight(p, out float pre))
                            recs.Add(new ObjRec { View = v, PreGround = pre, Clear = w >= 0.999f });
                    }
                }
                if ((i & 511) == 511) yield return null;
            }
        }

        if (level)
        {
            var resident = new HashSet<long>();
            var chunks = new List<Heightmap>();
            foreach (Heightmap hm in Heightmap.s_heightmaps.ToArray())
            {
                if (hm == null || hm.m_isDistantLod) continue;
                Vector3 c = hm.transform.position;
                resident.Add(Key(c.x, c.z));
                if (c.x < bMinX - 34f || c.x > bMaxX + 34f || c.z < bMinZ - 34f || c.z > bMaxZ + 34f) continue;
                chunks.Add(hm);
            }
            var needed = new HashSet<long>();
            foreach (Foot f in feet)
            {
                needed.Add(Key(f.MinX, f.MinZ)); needed.Add(Key(f.MaxX, f.MinZ)); needed.Add(Key(f.MinX, f.MaxZ)); needed.Add(Key(f.MaxX, f.MaxZ)); needed.Add(Key(f.Cx, f.Cz));
            }
            foreach (long k in needed) if (!resident.Contains(k)) res.ChunksMissing++;

            int n = 0;
            foreach (Heightmap hm in chunks)
            {
                if (hm != null && LevelChunk(hm, feet)) res.ChunksEdited++;
                st.Message = $"Levelling the ground... {++n}/{chunks.Count} chunks";
                if (n % 3 == 0) yield return null;
            }
        }

        if (clearTrees)
        {
            int n = 0;
            foreach (ObjRec r in recs)
            {
                if (r.View != null && r.View.IsValid())
                {
                    try
                    {
                        if (r.Clear) { if (ShapeFillEngine.TryDestroyNetworkedObject(r.View.gameObject)) res.Cleared++; }
                        else if (level && Heightmap.GetHeight(r.View.transform.position, out float post) && Mathf.Abs(post - r.PreGround) > 0.15f)
                        {
                            r.View.ClaimOwnership();
                            Vector3 p = r.View.transform.position;
                            p.y += post - r.PreGround;
                            r.View.GetZDO().SetPosition(p);
                            r.View.transform.position = p;
                            res.Reseated++;
                        }
                    }
                    catch (Exception ex) { Plugin.Log?.LogWarning($"[BetterTowns] Could not update an object in a footprint: {ex.Message}"); }
                }
                if ((++n & 127) == 0) yield return null;
            }
        }

        // A player standing in a levelled footprint may now be below the ground.
        Player? pl = Player.m_localPlayer;
        if (pl != null && level)
        {
            Vector3 pos = pl.transform.position;
            if (Heightmap.GetHeight(pos, out float g) && pos.y < g - 0.3f)
            {
                pl.transform.position = new Vector3(pos.x, g + 0.5f, pos.z);
                if (pl.m_body != null) pl.m_body.linearVelocity = Vector3.zero;
            }
        }
    }

    private static long Key(float x, float z)
    {
        int zx = Mathf.FloorToInt((x + 32f) / 64f), zz = Mathf.FloorToInt((z + 32f) / 64f);
        return ((long)zx << 32) ^ (uint)zz;
    }

    /// <summary>1 inside a footprint, fading to 0 over the shoulder outside it; the strongest building wins.</summary>
    private static float BestWeight(List<Foot> feet, float x, float z, out int best)
    {
        float bw = 0f; best = -1;
        for (int i = 0; i < feet.Count; i++)
        {
            Foot f = feet[i];
            if (x < f.MinX || x > f.MaxX || z < f.MinZ || z > f.MaxZ) continue;
            float dx = x - f.Cx, dz = z - f.Cz;
            float lx = dx * f.Rx + dz * f.Rz;
            float lz = dx * f.Fx + dz * f.Fz;
            float ox = Mathf.Max(Mathf.Abs(lx) - f.Hw, 0f), oz = Mathf.Max(Mathf.Abs(lz) - f.Hd, 0f);
            float d = Mathf.Sqrt(ox * ox + oz * oz);
            float w = d <= 0f ? 1f : 1f - Mathf.SmoothStep(0f, 1f, d / 4f);
            if (w > bw) { bw = w; best = i; }
        }
        return bw;
    }

    private static bool LevelChunk(Heightmap hm, List<Foot> feet)
    {
        TerrainComp? comp = TerrainEditHelper.PrepareCompiler(hm);
        if (comp == null) return false;

        int num = hm.m_width + 1;
        float baseY = hm.transform.position.y;
        float half = hm.m_width * hm.m_scale * 0.5f;
        Vector3 origin = hm.transform.position;
        bool modified = false;

        for (int y = 0; y < num; y++)
        {
            for (int x = 0; x < num; x++)
            {
                float wx = origin.x - half + x * hm.m_scale;
                float wz = origin.z - half + y * hm.m_scale;
                float w = BestWeight(feet, wx, wz, out int best);
                if (w < 0.01f || best < 0) continue;

                int idx = y * num + x;
                float baseH = TerrainEditHelper.GetVertexBaseWorldHeightByIndex(hm, comp, idx);
                float newH = Mathf.Lerp(baseH, feet[best].Level, w);   // absolute from the natural height: baking again gives the same ground
                TerrainEditHelper.SetVertexWorldHeight(hm, comp, idx, baseY, newH);
                modified = true;
            }
        }
        if (modified) TerrainEditHelper.CommitCompiler(hm, comp, origin, half);
        return modified;
    }

    /// <summary>Trees, logs, rocks and wild pickables that world generation placed. Never player pieces, anything with a creator, creatures, location contents or warded land.</summary>
    private static bool IsNaturalScenery(ZNetView v)
    {
        if (v.GetComponent<Piece>() != null || v.GetComponent<Character>() != null || v.GetComponent<ItemDrop>() != null) return false;
        ZDO zdo = v.GetZDO();
        if (zdo == null || zdo.GetLong(ZDOVars.s_creator, 0L) != 0L) return false;
        if (zdo.GetString(TownPopulationEngine.TownTag.GetStableHashCode(), "").Length > 0) return false;   // pieces of a town
        if (v.GetComponent<TreeBase>() == null && v.GetComponent<TreeLog>() == null && v.GetComponent<Destructible>() == null
            && v.GetComponent<MineRock>() == null && v.GetComponent<MineRock5>() == null && v.GetComponent<Pickable>() == null)
            return false;
        Vector3 p = v.transform.position;
        if (Location.GetLocation(p, false) != null) return false;
        if (!PrivateArea.CheckAccess(p, 0f, false, false)) return false;
        if (EffectArea.IsPointInsideArea(p, EffectArea.Type.PlayerBase, 0f) != null) return false;
        return true;
    }
}
