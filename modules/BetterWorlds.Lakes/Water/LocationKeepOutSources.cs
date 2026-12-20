using System;
using BetterWorlds.Director.Core;
using BetterWorlds.Lakes.Core;
using BetterWorlds.Lakes.Rivers;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>What the location keep-out sources need to know about the world, so the runtime (<see cref="WaterKeepOut"/>) and the offline harness can each supply it.</summary>
    internal interface IKeepOutWorld
    {
        /// <summary>How many lakes there are (the sea's own entry included; <see cref="LakeAt"/> answers null for it).</summary>
        int LakeCount { get; }

        /// <summary>The lake at this index, or null when it is the sea (its water is the zone's own, no keep-out).</summary>
        WaterLake? LakeAt(int index);

        /// <summary>The lakes are discs (the fallback body mode) and not the flooded shape.</summary>
        bool DiscMode { get; }

        /// <summary>The lake's flooded shape now (ready, or waited for, or made on the spot); null when none could be made.</summary>
        LakeShape? ShapeOf(WaterLake lake);

        /// <summary>The generator's natural ground (river carve suppressed by the caller), or null when there is no world.</summary>
        Func<float, float, float>? Ground();

        /// <summary>The published rivers and streams.</summary>
        RiverSet Rivers { get; }
    }

    /// <summary>The distances of the location keep-out (<see cref="WaterKeepOut"/> has the story).</summary>
    internal static class KeepOutRules
    {
        /// <summary>Metres past the location's radius that stay free of a lake's water.</summary>
        public const float LakeMargin = 4f;

        /// <summary>Metres past the location's radius that stay free of a river's or stream's channel.</summary>
        public const float RiverMargin = 3f;

        /// <summary>How far above the level the conservative rule still calls the ground water (the shore).</summary>
        public const float ShoreBand = 0.3f;

        /// <summary>Samples on each ring of the conservative rule.</summary>
        public const int RingPoints = 12;
    }

    /// <summary>The "lakes" source: see <see cref="WaterKeepOut"/>. Main thread (it may wait for a lake's shape).</summary>
    internal sealed class LakeKeepOutSource : ILocationKeepOutSource
    {
        private readonly IKeepOutWorld world;

        public LakeKeepOutSource(IKeepOutWorld world) { this.world = world; }

        public string Name => "lakes";

        /// <summary>The lake's search area (its box, plus the margin the shape samples past it) grown by the footprint reaches the point.</summary>
        internal static bool Near(WaterLake l, float x, float z, float reach)
        {
            float pad = LakeShape.Edge + reach;
            return x >= l.MinX - pad && x <= l.MaxX + pad && z >= l.MinZ - pad && z <= l.MaxZ + pad;
        }

        public bool MayKeepOut(float x, float z, float radius)
        {
            float reach = radius + KeepOutRules.LakeMargin;
            for (int i = 0, n = world.LakeCount; i < n; i++)
            {
                WaterLake? l = world.LakeAt(i);
                if (l != null && Near(l, x, z, reach)) return true;
            }
            return false;
        }

        public bool KeepsOut(float x, float z, float radius, out string why)
        {
            float reach = radius + KeepOutRules.LakeMargin;
            for (int i = 0, n = world.LakeCount; i < n; i++)
            {
                WaterLake? l = world.LakeAt(i);
                if (l == null || !Near(l, x, z, reach)) continue;
                if (Touches(l, x, z, reach, out string how))
                {
                    why = "lake '" + l.Id + "' (" + how + ")";
                    return true;
                }
            }
            why = "";
            return false;
        }

        private bool Touches(WaterLake l, float x, float z, float reach, out string how)
        {
            if (world.DiscMode)
            {
                how = "disc";
                double dx = x - l.X, dz = z - l.Z, rr = l.Radius + (double)reach;
                return dx * dx + dz * dz <= rr * rr;
            }
            LakeShape? shape = world.ShapeOf(l);
            if (shape != null)
            {
                how = "flooded shape";
                if (shape.Failed != null) return false;                      // its point is dry at its level: no water to keep off
                return shape.MaskWithin(x, z, reach);
            }
            how = "conservative rule";
            return Conservative(l, world.Ground(), x, z, reach);
        }

        /// <summary>
        /// The rule for a lake with no shape: any of the footprint's samples (the centre, 12 on a ring at half the reach, 12 on the ring of the whole reach) that lies in the lake's box with ground under the level
        /// plus 0.3 m is water. The ground is the generator's with the river carve suppressed, and the dug bowl's formula for an excavated lake, as the shape reads it.
        /// </summary>
        internal static bool Conservative(WaterLake l, Func<float, float, float>? ground, float x, float z, float reach)
        {
            if (ground == null) return false;
            float outer = l.Excavated ? LakeBowl.OuterRadius(l.Radius) : 0f;
            using (RiverCarve.Suppress())
            {
                if (Wet(l, ground, x, z, outer)) return true;
                for (int ring = 0; ring < 2; ring++)
                {
                    float rr = ring == 0 ? reach * 0.5f : reach;
                    for (int k = 0; k < KeepOutRules.RingPoints; k++)
                    {
                        double a = (k + 0.5 * ring) * (2.0 * Math.PI / KeepOutRules.RingPoints);
                        if (Wet(l, ground, x + (float)Math.Cos(a) * rr, z + (float)Math.Sin(a) * rr, outer)) return true;
                    }
                }
            }
            return false;
        }

        private static bool Wet(WaterLake l, Func<float, float, float> ground, float px, float pz, float bowlOuter)
        {
            if (px < l.MinX || px > l.MaxX || pz < l.MinZ || pz > l.MaxZ) return false;
            float g = ground(px, pz);
            if (bowlOuter > 0f)
            {
                float dx = px - l.X, dz = pz - l.Z;
                float dist = (float)Math.Sqrt(dx * dx + dz * dz);
                if (dist < bowlOuter) g = LakeBowl.Target(dist, l.Radius, l.MapLevel, l.Depth, g);
            }
            return g < l.Level + KeepOutRules.ShoreBand;
        }
    }

    /// <summary>The "rivers" source (rivers and streams): see <see cref="WaterKeepOut"/>.</summary>
    internal sealed class RiverKeepOutSource : ILocationKeepOutSource
    {
        private readonly IKeepOutWorld world;

        public RiverKeepOutSource(IKeepOutWorld world) { this.world = world; }

        public string Name => "rivers";

        public bool MayKeepOut(float x, float z, float radius) => world.Rivers.MayTouchChannel(x, z, radius + KeepOutRules.RiverMargin);

        public bool KeepsOut(float x, float z, float radius, out string why)
        {
            if (world.Rivers.TouchesChannel(x, z, radius + KeepOutRules.RiverMargin, out RiverHit hit))
            {
                why = (hit.River.Kind == RiverKind.River ? "river '" : "stream '") + hit.River.Id + "'";
                return true;
            }
            why = "";
            return false;
        }
    }
}
