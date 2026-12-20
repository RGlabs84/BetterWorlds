// Portions derived from Better Continents (AshlandsWater.cs, LGPL-2.1): the per-renderer colour blocks and the far sea.

using System.Collections.Generic;
using BetterWorlds.Director.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>
    /// The colour of the Ashlands sea. The vanilla water shader (Custom/Water) blends the normal colours (<c>_ColorTop</c>...) towards the Ashlands ones
    /// (<c>_AshlandsColorTop</c>...) with a mask computed on the GPU from literals (vanilla's own ring: 12000 m from (0, 4000)), so the only lever from a mod is the
    /// colours themselves, per renderer (a MaterialPropertyBlock):
    /// <list type="bullet">
    /// <item><b>Tint off</b> (the option is off, or the Ashlands are removed): both colour sets are the normal colours: no red anywhere.</item>
    /// <item><b>The world's hot sea is not the game's ring</b> (a scaled layout, a heat map, or Expand World Data's own Ashlands; on a world of any size): a renderer where the world's hot sea and the
    /// game's ring disagree gets one blend of the colours by the share of its sea that is hot (<see cref="AshlandsTintLogic"/>); where they agree it keeps the game's colours and edge.</item>
    /// <item><b>Otherwise</b> (a vanilla-size world whose hot sea is the game's ring, a Better Continents world which has its own): nothing is touched, so the game's look stays exactly the game's.</item>
    /// </list>
    /// Two kinds of renderer draw the sea: each zone's water surface (<c>WaterVolume</c>, set when it starts and when the settings change) and the far sea past the loaded
    /// zones (<c>Water</c>, which follows the camera: worked out again every <see cref="AshlandsTintLogic.FarStep"/> metres). Headless servers draw nothing and are skipped.
    /// The heat damage is separate (<see cref="Patches.HazardTogglePatch"/>, <see cref="Patches.PolarHazardPatch"/>). The Deep North's calm sea stays on the game's circle.
    /// </summary>
    public static class AshlandsWaterEngine
    {
        private static bool? _headless;
        private static bool Headless => _headless ??= SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null;

        /// <summary>Set by the module: tint off = Ashlands removed, or the "boiling sea tint" option is off.</summary>
        public static bool TintDisabled;

        /// <summary>A Better Continents world: BC10 colours its own water; only <see cref="TintDisabled"/> acts here.</summary>
        public static bool Legacy;

        /// <summary>Set by the module: something moves this world's hot sea (<c>GetAshlandsOceanGradient</c>) off the game's ring, whatever the world's size: a heat map, or Expand World Data's own Ashlands.</summary>
        public static bool HotSeaMoved;

        // The zone surfaces that have started, so Refresh needs nothing of the game's.
        private static readonly List<WaterVolume> Volumes = new List<WaterVolume>();
        // The zone surfaces whose property block this class set (so it can be given back).
        private static readonly HashSet<Renderer> Changed = new HashSet<Renderer>();
        // Settings changes: the far sea is worked out again after one; and where each far water was worked out last.
        private static int _generation;
        private static readonly Dictionary<Water, (Vector3 At, int Generation)> FarDone = new Dictionary<Water, (Vector3, int)>();

        /// <summary>The world's hot sea may not be the game's ring, so it is compared with it: a scaled layout that is actually patched in, or a heat map / Expand World Data (<see cref="HotSeaMoved"/>), on any
        /// world but a Better Continents one (Better Continents 10's AshlandsWater compares on every world it shapes).</summary>
        private static bool Compares => AshlandsTintLogic.Compares(Legacy, LayoutConstants.Current.IsScaled, HotSeaMoved);

        private static bool Idle => !TintDisabled && !Compares;

        /// <summary>The world changed or a setting did (tint option, removal, size, layout): work every renderer out again.</summary>
        public static void Refresh()
        {
            _generation++;
            if (Headless) return;
            Prune();
            foreach (WaterVolume volume in Volumes) Apply(volume);
            // far water is handled by Tick (next frame)
        }

        /// <summary>Every frame: the far sea, where it is now.</summary>
        public static void Tick()
        {
            if (Headless) return;
            List<Water> far = Water.Instances;
            if (far == null || far.Count == 0) return;
            if (Idle)
            {
                // nothing to do, and (usually) nothing of ours to take back; one pass gives the game's colours to what we had touched
                if (FarDone.Count == 0) return;
                foreach (Water water in far)
                    if (water != null && FarDone.Remove(water)) ApplyFar(water, water.transform.position);
                Prune();
                return;
            }
            foreach (Water water in far)
            {
                if (water == null) continue;
                Vector3 at = water.transform.position;
                if (FarDone.TryGetValue(water, out var done) && done.Generation == _generation && (at - done.At).sqrMagnitude < AshlandsTintLogic.FarStep * AshlandsTintLogic.FarStep) continue;
                FarDone[water] = (at, _generation);
                ApplyFar(water, at);
            }
        }

        /// <summary>Forget everything (world unload). Renderers are destroyed with the scene.</summary>
        public static void Reset()
        {
            Volumes.Clear();
            Changed.Clear();
            FarDone.Clear();
        }

        /// <summary>A zone's water surface started (<c>WaterVolume.Start</c> postfix).</summary>
        public static void ApplyTo(WaterVolume volume)
        {
            if (Headless || volume == null) return;
            if (Volumes.Count % 256 == 255) Prune();
            Volumes.Add(volume);
            Apply(volume);
        }

        private static void Prune()
        {
            Volumes.RemoveAll(v => v == null);
            Changed.RemoveWhere(r => r == null);
            if (FarDone.Count > 0)
                foreach (Water w in new List<Water>(FarDone.Keys))
                    if (w == null) FarDone.Remove(w!);
        }

        private static float GradientAsPatched(float x, float z) => WorldGenerator.GetAshlandsOceanGradient(x, z);
        private static float GroundHeight(float x, float z) => WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(x, z) : 0f;

        private static void Apply(WaterVolume volume)
        {
            if (Headless || volume == null) return;
            MeshRenderer? surface = volume.m_waterSurface;
            if (surface == null) return;
            Material? material = surface.sharedMaterial;
            if (material == null || !material.HasProperty(Gpu.HotColours[0])) return;

            float share = AshlandsTintLogic.GameColours;
            if (TintDisabled)
            {
                share = 0f;
            }
            else if (Compares && WorldGenerator.instance != null)
            {
                Bounds b = surface.bounds;
                var points = AshlandsTintLogic.ZonePoints(b.min.x, b.min.z, b.size.x, b.size.z);
                share = AshlandsTintLogic.Decide(false, true, points, volume.transform.position.y, GradientAsPatched, GroundHeight);
            }

            if (share < 0f)
            {
                // the game's colours and mask: nothing else sets a property block on a zone's water (the game sets its values on the material itself)
                if (Changed.Remove(surface)) surface.SetPropertyBlock(null);
                return;
            }
            SetColours(surface, material, share);
            Changed.Add(surface);
        }

        private static void ApplyFar(Water water, Vector3 at)
        {
            MeshRenderer? surface = water.GetComponent<MeshRenderer>();
            if (surface == null) return;
            Material? material = surface.sharedMaterial;
            if (material == null || !material.HasProperty(Gpu.HotColours[0])) return;

            float share = AshlandsTintLogic.GameColours;
            if (TintDisabled)
            {
                share = 0f;
            }
            else if (Compares && WorldGenerator.instance != null)
            {
                var points = AshlandsTintLogic.FarPoints(at.x, at.z);
                share = AshlandsTintLogic.Decide(false, true, points, at.y, GradientAsPatched, GroundHeight);
            }
            // The block also holds the game's _VisibleMaxDistance (Water.ApplySettings), so it is never cleared: the game's own colours are set back instead.
            SetColours(surface, material, share);
        }

        private static void SetColours(MeshRenderer surface, Material material, float share)
        {
            MaterialPropertyBlock block = Gpu.Block;
            surface.GetPropertyBlock(block);
            for (int i = 0; i < Gpu.PlainColours.Length; i++)
            {
                Color plain = material.GetColor(Gpu.PlainColours[i]), hot = material.GetColor(Gpu.HotColours[i]);
                if (share < 0f)
                {
                    block.SetColor(Gpu.PlainColours[i], plain);
                    block.SetColor(Gpu.HotColours[i], hot);
                }
                else
                {
                    Color colour = Color.Lerp(plain, hot, share);
                    block.SetColor(Gpu.PlainColours[i], colour);
                    block.SetColor(Gpu.HotColours[i], colour);
                }
            }
            surface.SetPropertyBlock(block);
        }

        private static class Gpu
        {
            internal static readonly int[] PlainColours =
            {
                Shader.PropertyToID("_ColorTop"),
                Shader.PropertyToID("_ColorBottom"),
                Shader.PropertyToID("_ColorBottomShallow"),
                Shader.PropertyToID("_SurfaceColor"),
                Shader.PropertyToID("_FoamColor")
            };

            internal static readonly int[] HotColours =
            {
                Shader.PropertyToID("_AshlandsColorTop"),
                Shader.PropertyToID("_AshlandsColorBottom"),
                Shader.PropertyToID("_AshlandsColorBottomShallow"),
                Shader.PropertyToID("_AshlandsSurfaceColor"),
                Shader.PropertyToID("_AshlandsFoamColor")
            };

            internal static readonly MaterialPropertyBlock Block = new MaterialPropertyBlock();
        }
    }
}
