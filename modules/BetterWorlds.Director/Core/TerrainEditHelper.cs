using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace BetterWorlds.Director.Core
{
    /// <summary>One vertex of a TerrainComp: everything BetterWorlds can change (used for layer undo).</summary>
    public struct VertexState
    {
        public bool ModifiedHeight;
        public float Level;
        public float Smooth;
        public float Extra;       // BetterWorlds excess delta beyond the vanilla +/-8 m (TerrainCompExtras)
        public bool ModifiedPaint;
        public Color Paint;
    }

    /// <summary>
    /// Shared terrain invalidation and persistent TerrainComp editing helper.
    ///
    /// Persistence model (audit H22):
    ///  * height: a BetterWorlds edit of D metres relative to the generated terrain stores clamp(D, +/-8) in vanilla m_levelDelta and the
    ///    remainder in TerrainCompExtras, so vanilla terrain tools can never "heal" it (they only ever touch the +/-8 part).
    ///  * paint: only r, g, b are written. The alpha channel is the Ashlands lava / Mistlands mist / vegetation mask and is always preserved;
    ///    Deep North cultivation is additive on the snow (g) channel exactly like vanilla's PaintCleared.
    ///
    /// Rebuilds are asynchronous and frame-budgeted, see <see cref="RebuildScheduler"/>.
    /// </summary>
    public static class TerrainEditHelper
    {
        public const float VanillaMaxLevel = 8f;

        /// <summary>
        /// Schedules a rebuild of every loaded heightmap (and the distant LOD ring). Returns immediately; the work is debounced, coalesced and
        /// spread over several frames. Repeated calls before it finishes restart one job instead of stacking.
        /// </summary>
        public static void InvalidateAndRebuildAllHeightmaps(bool keepPlayerAboveGround = true)
        {
            RebuildScheduler.RequestAll(keepPlayerAboveGround);
        }

        /// <summary>Rebuild only the given zones' heightmaps (zone = round(world / 64)). Returns how many loaded heightmaps were queued.</summary>
        public static int RebuildZones(ICollection<(int x, int z)> zones) => RebuildScheduler.RequestZones(zones);

        public static bool IsRebuilding => RebuildScheduler.IsBusy;

        /// <summary>
        /// Never pulls anybody down. Only a player who ended up BELOW the (new) ground is lifted to just above it; players in dungeons
        /// (y &gt; 2500), on ships, attached to something, teleporting, or standing on a structure are left alone.
        /// </summary>
        public static void KeepLocalPlayerAboveGround()
        {
            Player? p = Player.m_localPlayer;
            if (p == null || ZoneSystem.instance == null) return;
            try
            {
                if (p.IsTeleporting() || p.IsAttached() || p.IsDead() || p.InCutscene()) return;
                if (p.GetStandingOnShip() != null) return;

                Vector3 pos = p.transform.position;
                if (pos.y > 2500f) return;
                if (!ZoneSystem.instance.GetGroundHeight(pos, out float groundY)) return;
                if (pos.y >= groundY - 0.25f) return;

                float targetY = groundY + 1.2f;
                p.transform.position = new Vector3(pos.x, targetY, pos.z);
                if (p.m_body != null)
                {
                    p.m_body.position = p.transform.position;
                    p.m_body.linearVelocity = Vector3.zero;
                }
                p.m_maxAirAltitude = targetY;
                BetterWorldsDirector.Log?.LogInfo("[TerrainEditHelper] Player was buried by a terrain change; lifted to the surface.");
            }
            catch (Exception ex)
            {
                BetterWorldsDirector.Log?.LogWarning($"[TerrainEditHelper] KeepLocalPlayerAboveGround failed: {ex.Message}");
            }
        }

        /// <summary>Immediate rebuild of a handful of heightmaps (used right after a local edit, so only a few chunks).</summary>
        public static void RebuildHeightmaps(IEnumerable<Heightmap> heightmaps, bool paintOnly = false)
        {
            if (heightmaps == null) return;
            foreach (var hm in heightmaps)
            {
                if (hm == null) continue;
                hm.m_paintMask?.Apply();
                hm.Poke(0, paintOnly);
                if (!paintOnly) ResetGrass(hm.transform.position, hm.m_width * hm.m_scale * 0.5f);
            }
            RefreshAllWaterVolumes();
        }

        public static void RefreshAllWaterVolumes()
        {
            WaterVolumeAccess.RefreshAll();       // m_oneDepth / DetectWaterDepth / SetupMaterial are private in the shipped game: see WaterVolumeAccess
        }

        internal static void ResetGrass(Vector3 center, float radius)
        {
            try
            {
                if (ClutterSystem.instance != null) ClutterSystem.instance.ResetGrass(center, radius);
            }
            catch { /* clutter is cosmetic */ }
        }

        internal static void ResetGrassAroundPlayer()
        {
            if (Player.m_localPlayer != null) ResetGrass(Player.m_localPlayer.transform.position, 220f);
        }

        // ------------------------------------------------------------------ compiler access

        /// <summary>
        /// True when this zone's networked objects (including its saved TerrainComp, if it has one) have been created. Editing a zone BEFORE that
        /// makes <see cref="PrepareCompiler(Heightmap)"/> create a second TerrainComp next to the saved one; vanilla then deletes whichever has fewer
        /// operations, which can throw away somebody's earlier work. Callers that touch zones that just loaded (auto-carve, deferred layers) should
        /// wait until this is true and must not mark the zone as done while it is false.
        /// </summary>
        public static bool IsZoneReady(Heightmap hm)
        {
            if (hm == null || hm.m_isDistantLod) return false;
            if (ZoneSystem.instance == null) return false;
            return ZoneSystem.instance.IsZoneLoaded(hm.transform.position);
        }

        /// <summary>
        /// The persistent TerrainComp of this heightmap, created if needed and claimed for the local peer. Returns null for distant-LOD
        /// heightmaps, outside a real world, for peers that may not edit the world (<see cref="StudioAuthority.CanEditWorld"/>), and for a
        /// zone whose objects are still loading (<see cref="IsZoneReady"/>); callers must treat null as "not edited, try again later".
        /// </summary>
        public static TerrainComp? PrepareCompiler(Heightmap hm)
        {
            if (hm == null || hm.m_isDistantLod) return null;
            if (!WorldConfigStore.InWorld) return null;
            if (!StudioAuthority.CanEditWorld) return null;

            // A zone whose objects are still loading may already have a saved TerrainComp that has not been created yet. Creating one now would
            // give the zone two, and vanilla deletes the one with fewer operations. So: no TerrainComp yet + zone not ready = not now (null).
            if (TerrainComp.FindTerrainCompiler(hm.transform.position) == null && !IsZoneReady(hm)) return null;
            TerrainComp compiler = hm.GetAndCreateTerrainCompiler();
            if (compiler == null) return null;

            if (!compiler.m_initialized)
            {
                try { compiler.Initialize(); }
                catch (Exception ex)
                {
                    BetterWorldsDirector.Log?.LogWarning($"[TerrainEditHelper] TerrainComp.Initialize failed: {ex.Message}");
                    return null;
                }
            }

            if (compiler.m_nview != null && compiler.m_nview.IsValid())
            {
                compiler.m_nview.ClaimOwnership();
            }

            return compiler;
        }

        public static TerrainComp? PrepareCompiler(Heightmap hm, out int num, out float baseY)
        {
            num = hm != null ? hm.m_width + 1 : 0;
            baseY = hm != null ? hm.transform.position.y : 0f;
            return PrepareCompiler(hm!);
        }

        public static void CommitCompiler(TerrainComp? compiler, bool paintOnly = false)
        {
            if (compiler == null) return;
            compiler.m_operations++;
            compiler.m_lastOpPoint = compiler.transform.position;
            compiler.m_lastOpRadius = compiler.m_width * 0.5f;
            compiler.Save(paintOnly);
        }

        public static void CommitCompiler(Heightmap hm, TerrainComp compiler, Vector3 opPoint, float opRadius, bool paintOnly = false)
        {
            if (hm == null || compiler == null) return;

            compiler.m_operations++;
            compiler.m_lastOpPoint = opPoint;
            compiler.m_lastOpRadius = opRadius;
            compiler.Save(paintOnly);
            hm.Poke(0, paintOnly);

            ResetGrass(opPoint, Mathf.Max(opRadius, hm.m_width * hm.m_scale * 0.5f));
        }

        // ------------------------------------------------------------------ vertex math

        /// <summary>World-space position of vertex (x, y) of a Heightmap, x and y in [0 .. m_width].</summary>
        public static Vector3 GetVertexWorldPos(Heightmap hm, int x, int y)
        {
            int w = hm.m_width;
            int stride = w + 1;
            int idx = y * stride + x;
            Vector3 origin = hm.transform.position;
            float half = w * hm.m_scale * 0.5f;
            float wx = origin.x - half + x * hm.m_scale;
            float wz = origin.z - half + y * hm.m_scale;
            float wy = origin.y + (idx >= 0 && idx < hm.m_heights.Count ? hm.m_heights[idx] : 0f);
            return new Vector3(wx, wy, wz);
        }

        public static Vector3 GetVertexWorldPos(Heightmap hm, int x, int y, int _)
            => GetVertexWorldPos(hm, x, y);

        public static float GetVertexWorldHeight(Heightmap hm, int idx)
        {
            if (hm == null || hm.m_heights == null || idx < 0 || idx >= hm.m_heights.Count) return 0f;
            return hm.transform.position.y + hm.m_heights[idx];
        }

        /// <summary>Natural base world height at vertex (x, y) before any TerrainComp delta.</summary>
        public static float GetVertexBaseWorldHeight(Heightmap hm, TerrainComp? compiler, int x, int y)
        {
            int stride = hm.m_width + 1;
            return GetVertexBaseWorldHeightByIndex(hm, compiler, y * stride + x);
        }

        public static float GetVertexBaseWorldHeightByIndex(Heightmap hm, TerrainComp? compiler, int idx)
        {
            float originY = hm.transform.position.y;
            if (hm.m_buildData != null && hm.m_buildData.m_baseHeights != null && idx >= 0 && idx < hm.m_buildData.m_baseHeights.Count)
            {
                return originY + hm.m_buildData.m_baseHeights[idx];
            }
            float currentLocal = (idx >= 0 && idx < hm.m_heights.Count) ? hm.m_heights[idx] : 0f;
            float delta = 0f;
            if (compiler != null && compiler.m_levelDelta != null && idx >= 0 && idx < compiler.m_levelDelta.Length)
                delta = compiler.m_levelDelta[idx] + compiler.m_smoothDelta[idx] + TerrainCompExtras.Get(compiler, idx);
            return originY + currentLocal - delta;
        }

        /// <summary>Sets the world-space height at vertex (x, y) persistently (TerrainComp + immediate local height).</summary>
        public static void SetVertexWorldHeight(Heightmap hm, TerrainComp? compiler, int x, int y, float targetWorldY)
        {
            int stride = hm.m_width + 1;
            int idx = y * stride + x;
            SetVertexWorldHeight(hm, compiler, idx, hm.transform.position.y, targetWorldY);
        }

        /// <summary>
        /// Per heightmap, the two arrays vanilla's <c>TerrainComp.ApplyToHeightmap</c> works from: the heights after all TerrainModifiers (what the
        /// stored deltas are added to) and the "base" heights it clamps around (+/-8 m). Captured by a prefix on every regeneration that has a TerrainComp.
        /// </summary>
        private sealed class ClampBase
        {
            public float[] PostModifier = Array.Empty<float>();
            public float[] Base = Array.Empty<float>();
        }

        private static readonly ConditionalWeakTable<Heightmap, ClampBase> ClampBases = new();

        /// <summary>Harmony glue (BetterWorldsDirector): remember the heightmap's post-modifier heights and clamp base just before the TerrainComp is applied.</summary>
        internal static void CaptureClampBase(Heightmap hm, List<float> heights, float[] baseHeights)
        {
            if (hm == null || heights == null || baseHeights == null) return;
            ClampBase cb = ClampBases.GetOrCreateValue(hm);
            if (cb.PostModifier.Length != heights.Count) cb.PostModifier = new float[heights.Count];
            heights.CopyTo(cb.PostModifier);
            if (cb.Base.Length != baseHeights.Length) cb.Base = new float[baseHeights.Length];
            Array.Copy(baseHeights, cb.Base, baseHeights.Length);
        }

        /// <summary>
        /// World heights at vertex idx that vanilla builds the TerrainComp result from: <paramref name="postModifier"/> (natural height plus every
        /// TerrainModifier, e.g. a location's levelling) and <paramref name="clampBase"/> (what the +/-8 m clamp is centred on).
        /// False if this heightmap was never regenerated with a TerrainComp (then the caller falls back to the natural height, which is exact wherever no
        /// TerrainModifier touches the vertex).
        /// </summary>
        private static bool TryGetEditBase(Heightmap hm, int idx, out float postModifier, out float clampBase)
        {
            postModifier = clampBase = 0f;
            if (!ClampBases.TryGetValue(hm, out ClampBase? cb)) return false;
            if (idx < 0 || idx >= cb.PostModifier.Length || idx >= cb.Base.Length) return false;
            float originY = hm.transform.position.y;
            postModifier = originY + cb.PostModifier[idx];
            clampBase = originY + cb.Base[idx];
            return true;
        }

        public static void SetVertexWorldHeight(Heightmap hm, TerrainComp? compiler, int idx, float baseY, float targetWorldY)
        {
            if (hm == null || hm.m_heights == null || idx < 0 || idx >= hm.m_heights.Count) return;
            // No TerrainComp = nothing would be persisted or synced, so don't change a local-only height either.
            if (compiler == null || compiler.m_levelDelta == null || idx >= compiler.m_levelDelta.Length) return;
            if (float.IsNaN(targetWorldY) || float.IsInfinity(targetWorldY)) return;

            // Vanilla result: clamp(postModifierHeight + level + smooth, clampBase - 8, clampBase + 8). The stored level is measured from the
            // post-modifier height (not the natural one) and kept inside the clamp window, and everything vanilla cannot reach goes to the extras.
            if (!TryGetEditBase(hm, idx, out float postMod, out float clampBase))
                postMod = clampBase = GetVertexBaseWorldHeightByIndex(hm, compiler, idx);
            SplitHeightDelta(postMod, clampBase, targetWorldY, out float level, out float extra);

            compiler.m_levelDelta[idx] = level;
            compiler.m_smoothDelta[idx] = 0f;
            compiler.m_modifiedHeight[idx] = true;
            TerrainCompExtras.Set(compiler, idx, extra);
            hm.m_heights[idx] = targetWorldY - baseY;
        }

        /// <summary>
        /// Splits "reach <paramref name="target"/>" into the part vanilla stores and the excess BetterWorlds keeps itself. Vanilla computes
        /// <c>clamp(postModifier + level, clampBase - 8, clampBase + 8)</c>; the level is chosen so that value is as close to the target as the
        /// +/-8 m window allows, and <paramref name="extra"/> is whatever is still missing. All heights in the same space (world or local).
        /// </summary>
        internal static void SplitHeightDelta(float postModifier, float clampBase, float target, out float level, out float extra)
        {
            float lo = Mathf.Max(-VanillaMaxLevel, clampBase - VanillaMaxLevel - postModifier);
            float hi = Mathf.Min(VanillaMaxLevel, clampBase + VanillaMaxLevel - postModifier);
            level = lo <= hi ? Mathf.Clamp(target - postModifier, lo, hi) : Mathf.Clamp(target - postModifier, -VanillaMaxLevel, VanillaMaxLevel);
            float vanillaResult = Mathf.Clamp(postModifier + level, clampBase - VanillaMaxLevel, clampBase + VanillaMaxLevel);
            extra = target - vanillaResult;
        }

        /// <summary>
        /// Paints the ground at vertex (x, y). Only r, g, b change; alpha (Ashlands lava / Mistlands mist / vegetation mask) is preserved
        /// unless <paramref name="overwriteAlpha"/> is set (lake beds use alpha 0 on purpose, to clear vegetation).
        /// In the Deep North a pure-green (cultivated) paint raises the snow channel additively, like vanilla.
        /// </summary>
        public static void SetVertexPaint(Heightmap hm, TerrainComp? compiler, int x, int y, Color paintColor, float blend = 1f, bool overwriteAlpha = false)
        {
            if (compiler == null || compiler.m_paintMask == null || compiler.m_modifiedPaint == null) return;
            int stride = hm.m_width + 1;
            int idx = y * stride + x;
            if (idx < 0 || idx >= compiler.m_paintMask.Length) return;

            blend = Mathf.Clamp01(blend);
            Color orig = compiler.m_modifiedPaint[idx] ? compiler.m_paintMask[idx] : hm.GetPaintMask(x, y);
            Color n = orig;

            Vector3 wp = GetVertexWorldPos(hm, x, y);
            bool snow = WorldGenerator.IsDeepnorth(wp.x, wp.z) && paintColor.g > 0.5f && paintColor.r < 0.01f && paintColor.b < 0.01f;
            if (snow)
            {
                n.g = Mathf.Clamp01(orig.g + blend);
            }
            else
            {
                n.r = Mathf.Lerp(orig.r, paintColor.r, blend);
                n.g = Mathf.Lerp(orig.g, paintColor.g, blend);
                n.b = Mathf.Lerp(orig.b, paintColor.b, blend);
            }
            n.a = overwriteAlpha ? Mathf.Lerp(orig.a, paintColor.a, blend) : orig.a;

            compiler.m_paintMask[idx] = n;
            compiler.m_modifiedPaint[idx] = true;
            if (hm.m_paintMask != null && x >= 0 && x < hm.m_paintMask.width && y >= 0 && y < hm.m_paintMask.height)
                hm.m_paintMask.SetPixel(x, y, n);
        }

        // ------------------------------------------------------------------ vertex state capture / restore (layer undo)

        public static VertexState CaptureVertex(Heightmap hm, TerrainComp compiler, int idx)
        {
            var s = new VertexState();
            if (compiler == null || compiler.m_levelDelta == null || idx < 0 || idx >= compiler.m_levelDelta.Length) return s;
            s.ModifiedHeight = compiler.m_modifiedHeight[idx];
            s.Level = compiler.m_levelDelta[idx];
            s.Smooth = compiler.m_smoothDelta[idx];
            s.Extra = TerrainCompExtras.Get(compiler, idx);
            s.ModifiedPaint = compiler.m_modifiedPaint[idx];
            int stride = hm.m_width + 1;
            s.Paint = s.ModifiedPaint ? compiler.m_paintMask[idx] : hm.GetPaintMask(idx % stride, idx / stride);
            return s;
        }

        public static void ApplyVertexState(Heightmap hm, TerrainComp compiler, int idx, in VertexState s, bool applyHeight = true, bool applyPaint = true)
        {
            if (compiler == null || compiler.m_levelDelta == null || idx < 0 || idx >= compiler.m_levelDelta.Length) return;
            if (applyHeight)
            {
                compiler.m_modifiedHeight[idx] = s.ModifiedHeight;
                compiler.m_levelDelta[idx] = s.Level;
                compiler.m_smoothDelta[idx] = s.Smooth;
                TerrainCompExtras.Set(compiler, idx, s.Extra);
            }
            if (applyPaint)
            {
                compiler.m_modifiedPaint[idx] = s.ModifiedPaint;
                compiler.m_paintMask[idx] = s.Paint;
            }
        }
    }
}
