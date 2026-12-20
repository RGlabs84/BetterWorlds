// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// A lake as the water code sees it: Tarn's <c>Lake</c> record (the deepest point, the surface now, the level the map gave it, the box the flood may fill, the drain's cut),
    /// built from a <see cref="Core.LakeDefinition"/> by <see cref="WaterLakes.From"/>. A plain data class with no Unity or Director dependency, so the shape and drain code
    /// run in the offline harness. Main thread owns it; the shape worker gets an immutable <see cref="LakeShapeSpec"/> copy.
    /// </summary>
    internal sealed class WaterLake
    {
        public string Id = "", Name = "";
        /// <summary>The flood seed: a point in the deepest part (lakes.json Center x / z).</summary>
        public float X, Z;
        /// <summary>The surface now (lakes.json CurrentLevel); the drain moves it.</summary>
        public float Level;
        /// <summary>The full level (lakes.json WaterLevel): draining never goes above it.</summary>
        public float MapLevel;
        /// <summary>The area the flood may fill; the water stops at its edge.</summary>
        public float MinX, MinZ, MaxX, MaxZ;
        /// <summary>The bed depth (lakes.json BedDepth): the bowl's depth, and the depth the shader is told before the shape is known.</summary>
        public float Depth;
        /// <summary>The shore radius (lakes.json Radius): the bowl's, and the base of the default box.</summary>
        public float Radius;
        /// <summary>The bowl was dug into the ground: the shape floods the bowl's formula instead of the natural ground.</summary>
        public bool Excavated;
        public bool HasWaterfall = true, HasRiverOutlet = true;
        /// <summary>The authored outlet hint (lakes.json OutletPos), or none.</summary>
        public bool HasOutletPos;
        public float OutletX, OutletZ;

        // the drain's cut (Tarn fields 10-14): where players opened the lake, the lowest its water can get away, how wide, and the m3/s leaving now
        public bool HasCut;
        public float CutX, CutZ, CutFloor, CutWidth, Flow;

        public const float SmallRadius = 40f;
        /// <summary>The most cells a shape may sample (a 6 km box at 4 m is 2.25 million).</summary>
        public const long MaxCells = 6_000_000L;

        /// <summary>The sample spacing: 4 m, and 2 m for a lake under 40 m of radius (a 5 m pond is one cell at 4 m); 4 m when the 2 m grid would pass <see cref="MaxCells"/>.</summary>
        public int Step
        {
            get
            {
                if (Radius >= SmallRadius) return 4;
                double nx = (MaxX - MinX + 24f) / 2.0 + 1, nz = (MaxZ - MinZ + 24f) / 2.0 + 1;
                return nx * nz > MaxCells ? 4 : 2;
            }
        }

        public WaterLake Copy() => (WaterLake)MemberwiseClone();

        public void SetCut(float x, float z, float floor, float width) { HasCut = true; CutX = x; CutZ = z; CutFloor = floor; CutWidth = width; }
        public void ClearCut() { HasCut = false; CutX = CutZ = CutWidth = 0f; CutFloor = MapLevel; }

        /// <summary>Distance in metres from a point to the lake's box (0 inside).</summary>
        public float DistanceTo(float px, float pz)
        {
            float dx = Math.Max(0f, Math.Max(MinX - px, px - MaxX));
            float dz = Math.Max(0f, Math.Max(MinZ - pz, pz - MaxZ));
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }

        public LakeShapeSpec Spec() => new LakeShapeSpec
        {
            Id = Id, X = X, Z = Z, Level = Level, MinX = MinX, MinZ = MinZ, MaxX = MaxX, MaxZ = MaxZ, Step = Step,
            Excavated = Excavated, BowlRadius = Radius, BowlLevel = MapLevel, BowlDepth = Depth
        };
    }

    /// <summary>Everything a shape depends on, copied out of the lake so a worker thread never reads the live object.</summary>
    internal struct LakeShapeSpec
    {
        public string Id;
        public float X, Z, Level, MinX, MinZ, MaxX, MaxZ;
        public int Step;
        public bool Excavated;
        public float BowlRadius, BowlLevel, BowlDepth;

        /// <summary>A key over everything but the level: two specs with the same key give the same shape at the same level.</summary>
        public long Key()
        {
            unchecked
            {
                long h = 1469598103934665603L;
                void Mix(long v) { h = (h ^ v) * 1099511628211L; }
                foreach (char c in Id) Mix(c);
                Mix(FloatBits.Of(X)); Mix(FloatBits.Of(Z));
                Mix(FloatBits.Of(MinX)); Mix(FloatBits.Of(MinZ));
                Mix(FloatBits.Of(MaxX)); Mix(FloatBits.Of(MaxZ));
                Mix(Step); Mix(Excavated ? 1 : 0);
                if (Excavated)
                {
                    Mix(FloatBits.Of(BowlRadius)); Mix(FloatBits.Of(BowlLevel)); Mix(FloatBits.Of(BowlDepth));
                }
                return h;
            }
        }
    }
}
