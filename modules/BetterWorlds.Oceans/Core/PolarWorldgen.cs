using System;
using System.Threading;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>The per-world polar decisions (oceans_worldgen.json). Immutable; published with <see cref="PolarWorldgen.Publish"/>.</summary>
    public sealed class PolarSnapshot
    {
        public static readonly PolarSnapshot None = new PolarSnapshot(false, false);

        public readonly bool RemoveAshlands;
        public readonly bool RemoveDeepNorth;
        /// <summary>The Deep North's calm sea follows the cold map / the painted Deep North (<see cref="CalmSea"/>; opt-in, off for every world unless its file says so). Not part of <see cref="Any"/>.</summary>
        public readonly bool CalmSeaFollowsMaps;

        public PolarSnapshot(bool removeAshlands, bool removeDeepNorth, bool calmSeaFollowsMaps = false)
        {
            RemoveAshlands = removeAshlands;
            RemoveDeepNorth = removeDeepNorth;
            CalmSeaFollowsMaps = calmSeaFollowsMaps;
        }

        /// <summary>A pole is removed (the worldgen patches have work to do).</summary>
        public bool Any => RemoveAshlands || RemoveDeepNorth;
    }

    /// <summary>On-disk form of the snapshot (<c>oceans_worldgen.json</c>, one per world, a synced worldgen file).</summary>
    [Serializable]
    public class PolarWorldgenFile
    {
        public bool RemoveAshlands;
        public bool RemoveDeepNorth;
        /// <summary>
        /// 0.11.2, opt-in (Better Continents' Deep North Water): the calm Deep North sea follows the world's cold map, or its painted Deep North, instead of the game's circle (<see cref="CalmSea"/>).
        /// Written only when true, so a file of a world that does not use it reads and writes as before.
        /// </summary>
        public bool DeepNorthCalmSea;
        public string Note = "World-creation setting for this world. Written once when the world was first loaded; edit before loading the world to change it (it only affects terrain generated afterwards).";

        /// <summary>Newtonsoft's convention: <see cref="DeepNorthCalmSea"/> is written only when it is on.</summary>
        public bool ShouldSerializeDeepNorthCalmSea() => DeepNorthCalmSea;
    }

    /// <summary>
    /// Thread-safe holder for the polar-removal snapshot plus the vanilla ring maths. The worldgen patches run on
    /// HeightmapBuilder worker threads: they read the snapshot reference once and never touch Unity objects.
    /// </summary>
    public static class PolarWorldgen
    {
        public const string FileName = "oceans_worldgen.json";

        /// <summary>Ocean-floor height (absolute world Y, sea = 30) the removed polar land is pushed down to.</summary>
        public const float FloorY = -28f;

        /// <summary>Sea level (absolute world Y). Terrain at or below this is under water.</summary>
        public const float SeaLevelY = 30f;

        /// <summary>Metres from the vanilla ring over which the land is blended down to <see cref="FloorY"/>.</summary>
        public const float BlendMetres = 250f;

        private static PolarSnapshot current = PolarSnapshot.None;

        public static PolarSnapshot Current => Volatile.Read(ref current);

        public static void Publish(PolarSnapshot snapshot)
        {
            Volatile.Write(ref current, snapshot ?? PolarSnapshot.None);
        }

        // ---- the layout constants ------------------------------------------------------------------------------------------------------------
        // With the scaled layout (CONTRACT A3.1) the Director's patches give vanilla's rings a centre and a radius multiplied by the layout ratio
        // (World Radius / 10000): exactly what Better Continents' AshlandsTranspiler / IsDeepnorthTranspiler write into IsAshlands, GetAshlandsOceanGradient,
        // GetAshlandsHeight, CreateAshlandsGap (float constants: (float)(vanilla * ratio)) and IsDeepnorth / CreateDeepNorthGap (double constants:
        // vanilla * ratio). The wobble amplitude (100 m), the blend and the gap widths are NOT scaled by the layout, so neither is BlendMetres. With ratio 1
        // every number below is the vanilla one, to the last bit.

        /// <summary>The ring constants of one layout, as the patched game holds them. Immutable; build one per geometry.</summary>
        public sealed class Rings
        {
            public readonly double Ratio;
            /// <summary>Ashlands: the centre's z offset and the ring's radius, as the float constants the transpiler wrote.</summary>
            public readonly float AshlandsYOffset, AshlandsMinDistance;
            /// <summary>Deep North: the centre's z offset and the ring's radius, as the double constants the transpiler wrote.</summary>
            public readonly double DeepNorthYOffset, DeepNorthMinDistance;
            /// <summary>Total radius of the world (World Radius + Edge Size); the polar grid of <see cref="RingBounds"/> covers it.</summary>
            public readonly float TotalRadius;

            /// <summary>From the layout ratio alone: the numbers the layout transpilers compute (<c>(float)(vanilla * ratio)</c> and <c>vanilla * ratio</c>). The offline tests use this; the game uses the exact values the Director published (<see cref="PolarLayoutSource"/>).</summary>
            public Rings(double layoutRatio, float totalRadius)
            {
                Ratio = layoutRatio > 0.0 && !double.IsNaN(layoutRatio) && !double.IsInfinity(layoutRatio) ? layoutRatio : 1.0;
                AshlandsYOffset = (float)((double)-4000f * Ratio);
                AshlandsMinDistance = (float)((double)12000f * Ratio);
                DeepNorthYOffset = 4000.0 * Ratio;
                DeepNorthMinDistance = 12000.0 * Ratio;
                TotalRadius = totalRadius > 0f ? totalRadius : 10500f;
            }

            /// <summary>From the constants the game's code was patched to.</summary>
            public Rings(double ratio, float ashlandsYOffset, float ashlandsMinDistance, double deepNorthYOffset, double deepNorthMinDistance, float totalRadius)
            {
                Ratio = ratio;
                AshlandsYOffset = ashlandsYOffset;
                AshlandsMinDistance = ashlandsMinDistance;
                DeepNorthYOffset = deepNorthYOffset;
                DeepNorthMinDistance = deepNorthMinDistance;
                TotalRadius = totalRadius > 0f ? totalRadius : 10500f;
            }

            public static readonly Rings Vanilla = new Rings(1.0, 10500f);

            public double AshlandsRing(float x, float z)
            {
                double angle = (double)WorldGenerator.WorldAngle(x, z) * 100.0;
                double zc = (double)z + AshlandsYOffset;
                return Math.Sqrt((double)x * x + zc * zc) - ((double)AshlandsMinDistance + angle);
            }

            public double DeepNorthRing(float x, float z)
            {
                double angle = (double)WorldGenerator.WorldAngle(x, z) * 100.0;
                double zc = (double)z + DeepNorthYOffset;
                return Math.Sqrt((double)x * x + zc * zc) - (DeepNorthMinDistance + angle);
            }
        }

        /// <summary>The ring constants of the world that is loaded now (vanilla's at the menu and in a vanilla-layout world). Safe on worker threads: volatile reads, no allocation while the layout does not change.</summary>
        public static Rings CurrentRings => PolarLayoutSource.Current();

        /// <summary>
        /// Signed distance (m) past the Ashlands ring: positive = inside the Ashlands, negative = outside.
        /// Same formula and constants as <c>WorldGenerator.IsAshlands</c> in the patched game, so it keeps working while that predicate is patched.
        /// </summary>
        public static double AshlandsRing(float x, float z) => CurrentRings.AshlandsRing(x, z);

        /// <summary>Signed distance (m) past the Deep North ring (same formula and constants as <c>WorldGenerator.IsDeepnorth</c> in the patched game).</summary>
        public static double DeepNorthRing(float x, float z) => CurrentRings.DeepNorthRing(x, z);

        /// <summary>
        /// World X/Z rectangle covering the removable ring(s) (plus the blend band) inside the loaded world, for DesignMode.NotifyWorldgenChanged.
        /// Null when neither ring is selected. The grid follows the world: 70 steps from the centre to the edge (150 m on a vanilla world).
        /// </summary>
        public static UnityEngine.Rect? RingBounds(bool ashlands, bool deepNorth) => RingBounds(ashlands, deepNorth, CurrentRings);

        public static UnityEngine.Rect? RingBounds(bool ashlands, bool deepNorth, Rings rings)
        {
            if (!ashlands && !deepNorth) return null;
            float total = rings.TotalRadius;
            float step = total / 70f;
            float limit = total + 300f;
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            for (float x = -total; x <= total; x += step)
            {
                for (float z = -total; z <= total; z += step)
                {
                    if (x * x + z * z > limit * limit) continue;
                    bool inside = (ashlands && rings.AshlandsRing(x, z) > -BlendMetres) || (deepNorth && rings.DeepNorthRing(x, z) > -BlendMetres);
                    if (!inside) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (z < minZ) minZ = z;
                    if (z > maxZ) maxZ = z;
                }
            }
            if (minX > maxX) return null;
            float pad = Math.Max(200f, step);
            return new UnityEngine.Rect(minX - pad, minZ - pad, maxX - minX + 2f * pad, maxZ - minZ + 2f * pad);
        }

        /// <summary>0 at the ring, 1 at <see cref="BlendMetres"/> inside it (smoothstep).</summary>
        public static float Blend(double ringDistance)
        {
            if (ringDistance <= 0.0) return 0f;
            double t = ringDistance / BlendMetres;
            if (t >= 1.0) return 1f;
            return (float)(t * t * (3.0 - 2.0 * t));
        }
    }
}
