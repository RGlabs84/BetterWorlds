using System;
using System.Collections.Generic;
using System.Threading;

namespace BetterWorlds.Lakes.Core
{
    /// <summary>
    /// The ground shape of an excavated lake, as a pure function (no Unity, thread-safe, unit-tested): a cosine bowl inside the shore
    /// circle and a shelf outside it that rises from the shore to the surrounding ground.
    /// </summary>
    internal static class LakeBowl
    {
        public const float ShelfFactor = 1.35f;
        public const float RimDepth = 0.2f;
        public const float LipHeight = 0.35f;
        public const float BasinLipHeight = 3.2f;
        public const float LipRise = 4f;

        public static float OuterRadius(float radius) => radius * ShelfFactor;

        public static float Target(float dist, float radius, float waterLevel, float bedDepth, float naturalGround)
            => TargetWithLip(dist, radius, waterLevel, bedDepth, naturalGround, LipHeight);

        public static float TargetWithLip(float dist, float radius, float waterLevel, float bedDepth, float naturalGround, float lipHeight)
        {
            if (dist < radius)
            {
                float norm = dist / radius;
                float bowl = 0.5f * (1f + (float)Math.Cos(norm * Math.PI));
                return (waterLevel - RimDepth) - bedDepth * bowl;
            }

            float outer = radius * ShelfFactor;
            if (dist >= outer) return naturalGround;

            float t = (dist - radius) / (outer - radius);
            float s = t * t * (3f - 2f * t);
            float r = (dist - radius) / LipRise;
            r = r < 0f ? 0f : (r > 1f ? 1f : r);
            r = r * r * (3f - 2f * r);
            float lip = (waterLevel - RimDepth) + (lipHeight + RimDepth) * r;
            return lip + (naturalGround - lip) * s;
        }
    }

    /// <summary>
    /// Immutable, allocation-free, thread-safe snapshot of worldgen-carved lake basins (<see cref="LakeDefinition.CarveBasin"/>).
    /// Runs at GetBiomeHeight Priority 325 (after Mountains, before RiverCarve at 320 so outlet rivers & waterfalls cut cleanly through the rim).
    /// Mirrors tools/world_backdrop.js bit-for-bit.
    /// </summary>
    internal sealed class LakeBasinSet
    {
        internal readonly struct Basin
        {
            public readonly float Cx, Cz, Radius, WaterLevel, BedDepth, MaxDist;
            public Basin(float cx, float cz, float radius, float waterLevel, float bedDepth)
            {
                Cx = cx; Cz = cz; Radius = radius; WaterLevel = waterLevel; BedDepth = bedDepth;
                MaxDist = radius * 1.22f * LakeBowl.ShelfFactor;
            }
        }

        public static readonly LakeBasinSet Empty = new(Array.Empty<Basin>());
        private static volatile LakeBasinSet current = Empty;
        public static LakeBasinSet Current => current;

        private readonly Basin[] basins;
        public readonly bool IsEmpty;
        private readonly float minX, maxX, minZ, maxZ;

        private LakeBasinSet(Basin[] basins)
        {
            this.basins = basins;
            IsEmpty = basins.Length == 0;
            if (IsEmpty) return;
            minX = minZ = float.MaxValue;
            maxX = maxZ = float.MinValue;
            foreach (Basin b in basins)
            {
                if (b.Cx - b.MaxDist < minX) minX = b.Cx - b.MaxDist;
                if (b.Cx + b.MaxDist > maxX) maxX = b.Cx + b.MaxDist;
                if (b.Cz - b.MaxDist < minZ) minZ = b.Cz - b.MaxDist;
                if (b.Cz + b.MaxDist > maxZ) maxZ = b.Cz + b.MaxDist;
            }
        }

        public static void Publish(IReadOnlyList<LakeDefinition>? lakes)
        {
            if (lakes == null || lakes.Count == 0) { current = Empty; return; }
            var list = new List<Basin>();
            for (int i = 0; i < lakes.Count; i++)
            {
                LakeDefinition l = lakes[i];
                if (l == null || !l.CarveBasin || l.WaterLevel <= 30.2f) continue;
                float r = l.Radius < LakeDefinition.MinRadius ? LakeDefinition.MinRadius : (l.Radius > LakeDefinition.MaxRadius ? LakeDefinition.MaxRadius : l.Radius);
                float bd = l.BedDepth < LakeDefinition.MinBed ? LakeDefinition.MinBed : (l.BedDepth > LakeDefinition.MaxBed ? LakeDefinition.MaxBed : l.BedDepth);
                list.Add(new Basin(l.Center.x, l.Center.z, r, l.WaterLevel, bd));
            }
            current = list.Count == 0 ? Empty : new LakeBasinSet(list.ToArray());
        }

        public static void Clear() => current = Empty;

        /// <summary>Deterministic angular shoreline wobble (~-1..1) so carved mountain tarns look natural rather than circular.</summary>
        public static float ShoreFactor(float dx, float dz, float cx, float cz)
        {
            double ang = Math.Atan2(dz, dx);
            double seed = cx * 0.0173 + cz * 0.0291;
            double w = 0.55 * Math.Sin(ang * 2.0 + seed)
                     + 0.30 * Math.Sin(ang * 3.0 - seed * 1.7)
                     + 0.15 * Math.Sin(ang * 5.0 + seed * 2.3);
            return (float)(1.0 + 0.16 * w);
        }

        public float Apply(float wx, float wz, float ground)
        {
            if (IsEmpty || wx < minX || wx > maxX || wz < minZ || wz > maxZ) return ground;
            float h = ground;
            Basin[] arr = basins;
            for (int i = 0; i < arr.Length; i++)
            {
                ref Basin b = ref arr[i];
                float dx = wx - b.Cx, dz = wz - b.Cz;
                float distSq = dx * dx + dz * dz;
                if (distSq >= b.MaxDist * b.MaxDist) continue;
                float dist = (float)Math.Sqrt(distSq);
                float rEff = b.Radius * ShoreFactor(dx, dz, b.Cx, b.Cz);
                if (dist >= rEff * LakeBowl.ShelfFactor) continue;
                h = LakeBowl.TargetWithLip(dist, rEff, b.WaterLevel, b.BedDepth, h, LakeBowl.BasinLipHeight);
            }
            return h;
        }
    }
}
