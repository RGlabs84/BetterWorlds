// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Generic;
using BetterWorlds.Lakes.Rivers;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// Lakes and rivers on the map. Vanilla draws water wherever its height texture is under the sea (30 m): Minimap.GenerateWorldMap fills m_heightTexture with the generated
    /// height of every map pixel (and caches it to disk, reloaded by TryLoadMinimapTextureData), and its forest mask (m_forestMaskTexture) draws no trees under 30 m. A lake 60 m up
    /// is land to it. So once the map exists, each lake's pixels (a flood from its point over the map's own heights, inside its box) get the height of a sea as deep as the lake is
    /// and no forest; a river or stream polyline is drawn into the same two textures with a width of at least one pixel. Drawing only: nothing in the world reads these textures.
    /// The painting itself is <see cref="MapPainter"/> (pure, with the repaint fix); this class is the glue to the game's textures and the two moments they are filled.
    /// </summary>
    internal static class MapWater
    {
        private static AccessTools.FieldRef<Minimap, Texture2D>? heightRef, maskRef;
        private static bool warned;
        private static readonly MapPainter Painter = new MapPainter();
        private static bool texturesFresh;

        /// <summary>The map needs painting (a lake moved, rivers changed, the map was made again).</summary>
        public static bool Dirty;

        /// <summary>The last paint: lakes drawn, rivers drawn, pixels changed.</summary>
        public static string LastSummary { get; private set; } = "";

        /// <summary>Minimap.GenerateWorldMap / TryLoadMinimapTextureData just filled the textures: whatever was painted is gone, and everything is painted again.</summary>
        public static void MapRemade()
        {
            Painter.Forget();
            texturesFresh = true;
            Dirty = true;
        }

        /// <summary>The runtime restarts inside the same world: forget what was painted; the textures themselves are still the map's.</summary>
        public static void Reset()
        {
            Painter.Forget();
            Dirty = texturesFresh;
            LastSummary = "";
        }

        /// <summary>The world is being left: its minimap goes with it, a new one is filled before anything is painted again.</summary>
        public static void WorldLeft()
        {
            Painter.Forget();
            texturesFresh = false;
            Dirty = false;
            LastSummary = "";
        }

        /// <summary>Main thread, every frame: paints when the map is ready and something changed.</summary>
        public static void Tick(IReadOnlyList<WaterLakeRt> lakes, bool basinLakes)
        {
            if (!Dirty || !texturesFresh) return;
            Minimap? mm = Minimap.instance;
            if (mm == null) return;
            Dirty = false;
            try { Paint(mm, lakes, basinLakes); }
            catch (Exception ex) { Log.Warn($"drawing water on the map failed: {ex.Message}"); }
        }

        private static bool Resolve()
        {
            try
            {
                heightRef ??= AccessTools.FieldRefAccess<Minimap, Texture2D>("m_heightTexture");
                maskRef ??= AccessTools.FieldRefAccess<Minimap, Texture2D>("m_forestMaskTexture");
                return true;
            }
            catch (Exception ex)
            {
                if (!warned) { warned = true; Log.Error($"Minimap.m_heightTexture / m_forestMaskTexture did not resolve ({ex.Message}): Valheim's API moved; water stays off the map"); }
                return false;
            }
        }

        private static void Paint(Minimap mm, IReadOnlyList<WaterLakeRt> lakes, bool basinLakes)
        {
            if (!Resolve()) return;
            Texture2D? ht = heightRef!(mm), mt = maskRef!(mm);
            if (ht == null || mt == null) return;
            int size = mm.m_textureSize;
            if (ht.width != size || ht.height != size || mt.width != size || mt.height != size) { Log.Warn("map textures are not the size the map says: water stays off the map"); return; }

            var paint = new List<PaintLake>();
            if (basinLakes)
                foreach (WaterLakeRt rt in lakes)
                {
                    if (rt.IsSea || !rt.Wanted) continue;
                    WaterLake l = rt.L;
                    paint.Add(new PaintLake(l.Id, l.X, l.Z, l.Level, l.Depth, l.Radius, l.MinX, l.MinZ, l.MaxX, l.MaxZ));
                }
            var px = new TexturePixels(ht, mt, size, mm.m_pixelSize);
            (int lakesShown, int riversShown, int pixels) = Painter.Paint(px, paint, RiverSet.Current);
            ht.Apply();
            mt.Apply();
            LastSummary = $"map: {lakesShown} lake(s) drawn, {riversShown} river(s), {pixels} pixel(s) of {mm.m_pixelSize:0} m";
            Log.Info(LastSummary);
        }

        /// <summary>The game's two textures as <see cref="IMapPixels"/>.</summary>
        private sealed class TexturePixels : IMapPixels
        {
            private readonly Texture2D ht, mt;
            public int Size { get; }
            public float PixelSize { get; }

            public TexturePixels(Texture2D height, Texture2D mask, int size, float pixel) { ht = height; mt = mask; Size = size; PixelSize = pixel; }

            public float GetHeight(int i, int j) => ht.GetPixel(j, i).r;
            public void SetHeight(int i, int j, float height) => ht.SetPixel(j, i, new Color(height, 0f, 0f, 1f));

            public uint GetMask(int i, int j)
            {
                Color32 c = mt.GetPixel(j, i);
                return (uint)(c.r | (c.g << 8) | (c.b << 16) | (c.a << 24));
            }

            public void SetMask(int i, int j, uint packed)
                => mt.SetPixel(j, i, new Color32((byte)(packed & 0xFF), (byte)((packed >> 8) & 0xFF), (byte)((packed >> 16) & 0xFF), (byte)((packed >> 24) & 0xFF)));

            public float[] GetHeights(int j0, int i0, int w, int h)
            {
                Color[] block = ht.GetPixels(j0, i0, w, h);
                var r = new float[block.Length];
                for (int k = 0; k < r.Length; k++) r[k] = block[k].r;
                return r;
            }
        }
    }

    /// <summary>The two moments the map's textures are filled: made fresh, or loaded from the cache. A paint over either starts from the pristine map.</summary>
    [HarmonyPatch(typeof(Minimap), "GenerateWorldMap")]
    internal static class Patch_MapGenerated
    {
        private static void Postfix() => MapWater.MapRemade();
    }

    [HarmonyPatch(typeof(Minimap), "TryLoadMinimapTextureData")]
    internal static class Patch_MapLoaded
    {
        private static void Postfix(bool __result) { if (__result) MapWater.MapRemade(); }
    }
}
