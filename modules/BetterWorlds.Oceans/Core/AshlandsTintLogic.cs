// Portions derived from Better Continents (AshlandsWater.cs, LGPL-2.1): which share of a water renderer is the world's hot sea.

using System;
using System.Collections.Generic;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>
    /// The decision part of the Ashlands water colour, with no Unity renderer in it (the offline tests run it).
    /// <para>
    /// The game's water shader blends five colours towards five Ashlands ones by a mask it works out from the world position alone: vanilla's own Ashlands
    /// ring, 12000 m from (0, 4000), an edge 25 m wide. Nothing in the game's code feeds it. The world's real hot sea is where
    /// <c>WorldGenerator.GetAshlandsOceanGradient</c> is above 0 (the same test that heats a swimmer and burns a ship). In a world laid out to another size
    /// (the scaled layout) the two rings are not the same: the game's ring would draw red water 20 km from the centre of a 32 km world. So per water renderer the
    /// two are compared at sample points; where they agree it keeps the game's colours, where they do not it gets one blended set of colours (both the normal
    /// and the Ashlands ones set to the blend), by the share of its sea that is hot.
    /// </para>
    /// </summary>
    public static class AshlandsTintLogic
    {
        /// <summary>Points per side of a zone's water surface (a narrow canal is still met: 7 m apart on 64 m).</summary>
        public const int Samples = 9;
        /// <summary>The far sea is worked out again when it has moved this far (metres).</summary>
        public const float FarStep = 128f;
        /// <summary>Where the far sea is looked at: rings around the camera, out to about where the fog hides it.</summary>
        public static readonly float[] FarRadii = { 300f, 600f, 1000f, 1500f, 2100f };
        public const int FarDirections = 16;

        /// <summary>The share that means "the game's own colours and mask".</summary>
        public const float GameColours = -1f;

        /// <summary>
        /// Whether a world's hot sea is compared with the game's ring at all (else every renderer keeps the game's colours, byte for byte): not a Better Continents world (<paramref name="legacy"/>, which colours its
        /// own water), and something can move the hot sea off the ring: a scaled layout, or (<paramref name="hotSeaMoved"/>) a heat map or Expand World Data's own Ashlands, on a world of any size.
        /// </summary>
        public static bool Compares(bool legacy, bool layoutScaled, bool hotSeaMoved) => !legacy && (layoutScaled || hotSeaMoved);

        /// <summary>The game's own <c>GetAshlandsOceanGradient</c> (1.0.17), whose ring the shader draws, as it is before any layout moves it: the static fields are never changed (the layout replaces their loads inside the methods).</summary>
        public static double GameRing(float x, float z)
        {
            float zc = z + WorldGenerator.ashlandsYOffset;
            double angle = WorldGenerator.WorldAngle(x, zc) * 100.0;
            return (Math.Sqrt((double)x * x + (double)zc * zc) - (WorldGenerator.ashlandsMinDistance + angle)) / 300.0;
        }

        /// <summary>Do the world's hot sea (<paramref name="gradient"/> above 0) and the game's ring disagree at this point? <paramref name="hot"/> is the world's answer.</summary>
        public static bool Differs(float x, float z, Func<float, float, float> gradient, out bool hot)
        {
            hot = gradient(x, z) > 0f;
            return hot != GameRing(x, z) > 0.0;
        }

        /// <summary>The sample points over a zone's water surface (its bounds): <see cref="Samples"/> x <see cref="Samples"/>.</summary>
        public static List<(float x, float z)> ZonePoints(float minX, float minZ, float sizeX, float sizeZ)
        {
            var points = new List<(float, float)>(Samples * Samples);
            for (int i = 0; i < Samples; i++)
                for (int j = 0; j < Samples; j++)
                    points.Add((minX + sizeX * (i + 0.5f) / Samples, minZ + sizeZ * (j + 0.5f) / Samples));
            return points;
        }

        /// <summary>The sample points around the camera for the far sea.</summary>
        public static List<(float x, float z)> FarPoints(float atX, float atZ)
        {
            var points = new List<(float, float)>(FarRadii.Length * FarDirections);
            foreach (float r in FarRadii)
                for (int k = 0; k < FarDirections; k++)
                {
                    double a = 2.0 * Math.PI * (k + 0.5) / FarDirections;
                    points.Add((atX + r * (float)Math.Cos(a), atZ + r * (float)Math.Sin(a)));
                }
            return points;
        }

        /// <summary>
        /// The share of the sea among the points that is hot by the world's rule, or <see cref="GameColours"/> where the game's ring already says the same at every
        /// point. Only points where the ground is below the water count as sea; when none is (water narrower than the points' spacing) every point counts.
        /// </summary>
        public static float HotShare(IReadOnlyList<(float x, float z)> points, float surfaceY, Func<float, float, float> gradient, Func<float, float, float> groundHeight)
        {
            var hot = new bool[points.Count];
            bool differs = false;
            for (int i = 0; i < points.Count; i++)
                differs |= Differs(points[i].x, points[i].z, gradient, out hot[i]);
            if (!differs) return GameColours;
            int sea = 0, hotSea = 0, hotAll = 0;
            for (int i = 0; i < points.Count; i++)
            {
                if (hot[i]) hotAll++;
                if (groundHeight(points[i].x, points[i].z) >= surfaceY) continue;      // ground above the water is not sea
                sea++;
                if (hot[i]) hotSea++;
            }
            return sea > 0 ? (float)hotSea / sea : (float)hotAll / points.Count;
        }

        /// <summary>
        /// What one renderer is given: <see cref="GameColours"/> (leave it to the game), or a share 0..1 (both colour sets become the blend of the normal colours (0) and the Ashlands ones (1)).
        /// <paramref name="tintDisabled"/> (the tint option is off, or the Ashlands are removed) gives 0 everywhere: no red anywhere.
        /// <paramref name="layoutActive"/>: the layout moves the world's hot sea off the game's ring (a scaled layout, not a Better Continents world); without it the two always agree.
        /// </summary>
        public static float Decide(bool tintDisabled, bool layoutActive, IReadOnlyList<(float x, float z)> points, float surfaceY, Func<float, float, float> gradient, Func<float, float, float> groundHeight)
        {
            if (tintDisabled) return 0f;
            if (!layoutActive) return GameColours;
            return HotShare(points, surfaceY, gradient, groundHeight);
        }

        /// <summary>The Ashlands gradient of the patched game for a layout, as its transpiled code computes it: the float constants of the Ashlands methods, <c>/ 300</c> unscaled. For the offline tests; the game's own method is used at run time.</summary>
        public static float ScaledGradient(float x, float z, float ashlandsYOffset, float ashlandsMinDistance)
        {
            float zc = z + ashlandsYOffset;
            double angle = WorldGenerator.WorldAngle(x, zc) * 100.0;
            return (float)((Math.Sqrt((double)x * x + (double)zc * zc) - (ashlandsMinDistance + angle)) / 300.0);
        }
    }
}
