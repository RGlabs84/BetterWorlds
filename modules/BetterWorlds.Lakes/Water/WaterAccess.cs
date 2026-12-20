// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// <see cref="WaterVolume"/>'s depth state and the two methods that use it are PRIVATE in the shipped game (the publicized assembly the mod
    /// compiles against shows them public, which is a compile-time fiction; Tarn's HANDOFF recorded a MethodAccessException from a direct call).
    /// Reached through cached accessors, retried until they resolve; a missing member is named in an error, because then Valheim's API moved.
    /// NOTHING in this module names <c>WaterVolume.m_oneDepth</c>, <c>DetectWaterDepth</c> or <c>SetupMaterial</c> directly.
    /// </summary>
    internal static class WaterAccess
    {
        /// <summary>Per water volume this module made: the raw water depth in metres at its corners (vanilla's order: [0] minX,maxZ [1] maxX,maxZ [2] maxX,minZ [3] minX,minZ). Main thread only.</summary>
        internal sealed class Tile
        {
            public WaterVolume Volume = null!;
            public float[] Depth = new float[4];
            public Vector3 Centre;
            public bool Visual;
        }

        internal static readonly Dictionary<WaterVolume, Tile> Tiles = new();

        /// <summary>
        /// A lake's swim boxes: water you touch, never drawn. Their SetupMaterial is skipped (they share a tile's surface renderer only because
        /// UpdateMaterials needs one), so they never repaint a tile's depths.
        /// </summary>
        internal static readonly HashSet<WaterVolume> CollisionOnly = new();

        /// <summary>How deep the water shader thinks the water is, as a share of the real depth (lakes.json DepthScale; set when the file is loaded).</summary>
        internal static float DepthScale = 0.5f;

        private static AccessTools.FieldRef<WaterVolume, float[]>? norm;
        private static AccessTools.FieldRef<WaterVolume, float>? one;
        private static Action<WaterVolume>? detect, setup;
        private static bool warned;

        private static bool Resolve()
        {
            if (norm != null && one != null && detect != null && setup != null) return true;
            try
            {
                norm ??= AccessTools.FieldRefAccess<WaterVolume, float[]>("m_normalizedDepth");
                one ??= AccessTools.FieldRefAccess<WaterVolume, float>("m_oneDepth");
                var d = AccessTools.Method(typeof(WaterVolume), "DetectWaterDepth");
                var s = AccessTools.Method(typeof(WaterVolume), "SetupMaterial");
                if (d != null) detect ??= AccessTools.MethodDelegate<Action<WaterVolume>>(d);
                if (s != null) setup ??= AccessTools.MethodDelegate<Action<WaterVolume>>(s);
            }
            catch (Exception ex)
            {
                if (!warned) { warned = true; Log.Error($"WaterVolume members did not resolve ({ex.Message}): Valheim's API moved; lakes keep flat depth"); }
                return false;
            }
            bool ok = norm != null && one != null && detect != null && setup != null;
            if (!ok && !warned)
            {
                warned = true;
                Log.Error("WaterVolume.m_normalizedDepth / m_oneDepth / DetectWaterDepth / SetupMaterial missing: Valheim's API moved");
            }
            return ok;
        }

        /// <summary>Writes a tile's corner depths (metres) into the volume as the shader wants them: depth / 10 m, clamped, scaled by <see cref="DepthScale"/>.</summary>
        internal static bool Apply(WaterVolume wv, float[] metres)
        {
            if (!Resolve()) return false;
            float k = DepthScale / 10f;          // vanilla: depth / 10 m, clamped
            float[] a = norm!(wv);
            for (int i = 0; i < 4; i++) a[i] = Mathf.Clamp01(metres[i] * k);
            one!(wv) = -1f;                      // per-corner, never the single-depth shortcut
            return true;
        }

        /// <summary>Runs <c>DetectWaterDepth</c> then <c>SetupMaterial</c> after resetting the single-depth shortcut: what the Director does for every volume after a terrain edit.</summary>
        internal static bool Refresh(WaterVolume wv)
        {
            if (!Resolve()) return false;
            one!(wv) = -1f;
            detect!(wv);
            if (wv.m_waterSurface != null) setup!(wv);
            return true;
        }

        internal static bool Detect(WaterVolume wv) { if (!Resolve()) return false; detect!(wv); return true; }
        internal static bool Setup(WaterVolume wv) { if (!Resolve()) return false; setup!(wv); return true; }

        /// <summary>Forgets every tile (the world is being left; the volumes themselves are destroyed by their owners).</summary>
        internal static void Reset()
        {
            Tiles.Clear();
            CollisionOnly.Clear();
        }

        /// <summary>Re-reads every lake volume's depths (after DepthScale changed): the patched DetectWaterDepth, then SetupMaterial.</summary>
        internal static int Reapply()
        {
            int n = 0;
            var list = new List<WaterVolume>(Tiles.Keys);
            foreach (WaterVolume wv in list)
            {
                if (wv == null) continue;
                if (CollisionOnly.Contains(wv)) { if (Tiles.TryGetValue(wv, out Tile? t) && t != null) Apply(wv, t.Depth); continue; }
                if (!Detect(wv) || !Setup(wv)) break;
                n++;
            }
            return n;
        }
    }

    /// <summary>The Unity layers the water uses, resolved by name (a boat finds water only on a collider of the "WaterVolume" layer).</summary>
    internal static class WaterLayers
    {
        private static int volumeLayer = -2;

        /// <summary>
        /// The layer of vanilla's zone water volume. <c>Floating.GetLiquidLevel / GetWaterLevel</c> (and with them <c>Ship</c>) look for water with a physics overlap on
        /// <c>LayerMask.GetMask("WaterVolume")</c>, so a water body that is not on that layer is swimmable at best but never floats a boat or an item.
        /// </summary>
        internal static int Volume
        {
            get
            {
                if (volumeLayer != -2) return volumeLayer;
                int l = LayerMask.NameToLayer("WaterVolume");
                if (l < 0)
                {
                    try
                    {
                        GameObject? prefab = ZoneSystem.instance != null ? ZoneSystem.instance.m_zonePrefab : null;
                        WaterVolume? wv = prefab != null ? prefab.GetComponentInChildren<WaterVolume>(true) : null;
                        if (wv != null) l = wv.gameObject.layer;
                    }
                    catch (Exception) { /* fall through */ }
                }
                if (l < 0)
                {
                    l = LayerMask.NameToLayer("Water");
                    if (l < 0) l = 4;
                    Log.Warn("The \"WaterVolume\" layer does not exist in this game version: lake water uses the layer \"Water\" and boats will not float on it.");
                }
                volumeLayer = l;
                return l;
            }
        }

        /// <summary>The built-in "Water" layer, where the game keeps the visible water surface.</summary>
        internal static int Surface
        {
            get
            {
                int l = LayerMask.NameToLayer("Water");
                return l < 0 ? 4 : l;
            }
        }

        internal static void Reset() => volumeLayer = -2;
    }

    /// <summary>A depth-shading hook: a lake tile has no zone heightmap, so vanilla would read its forced depth (-1); the real corner depths go in instead.</summary>
    [HarmonyPatch(typeof(WaterVolume), "DetectWaterDepth")]
    internal static class Patch_DetectWaterDepth
    {
        private static void Postfix(WaterVolume __instance)
        {
            try
            {
                if (WaterAccess.Tiles.TryGetValue(__instance, out WaterAccess.Tile? t) && t != null) WaterAccess.Apply(__instance, t.Depth);
            }
            catch (Exception ex) { Log.Warn($"lake depth: {ex.Message}"); }
        }
    }

    /// <summary>A swim box must not paint its depths onto the tile surface it borrows. Every other volume: no opinion.</summary>
    [HarmonyPatch(typeof(WaterVolume), "SetupMaterial")]
    internal static class Patch_SetupMaterial
    {
        [HarmonyPriority(Priority.Low)]
        private static bool Prefix(WaterVolume __instance) => !WaterAccess.CollisionOnly.Contains(__instance);
    }
}
