using System.Threading;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>
    /// Where the polar rings read the loaded world's layout from (CONTRACT A3.2 / A3.5): <see cref="LayoutConstants.Current"/> holds the exact numbers the layout
    /// patches wrote into the game's IsAshlands / IsDeepnorth / gap methods (vanilla's while that group is not patched: Layout "vanilla", Expand World Size,
    /// a Better Continents world, a vanilla-sized world), and <see cref="WorldSize.Current"/> the world's total radius. The rings are built once per change
    /// of either and cached; reading them is two volatile reads and a reference compare, so it is safe in the terrain builder's worker threads.
    /// </summary>
    internal static class PolarLayoutSource
    {
        private sealed class Entry
        {
            public readonly LayoutValues Values;
            public readonly WorldGeometry Geometry;
            public readonly PolarWorldgen.Rings Rings;

            public Entry(LayoutValues values, WorldGeometry geometry)
            {
                Values = values;
                Geometry = geometry;
                Rings = new PolarWorldgen.Rings(values.Ratio, values.AshlandsYOffset, values.AshlandsMinDistance, values.DeepNorthYOffset, values.DeepNorthMinDistance, geometry.TotalRadius);
            }
        }

        private static Entry? cache;

        internal static PolarWorldgen.Rings Current()
        {
            LayoutValues values = LayoutConstants.Current;
            WorldGeometry geometry = WorldSize.Current;
            Entry? e = Volatile.Read(ref cache);
            if (e != null && ReferenceEquals(e.Values, values) && ReferenceEquals(e.Geometry, geometry)) return e.Rings;
            e = new Entry(values, geometry);
            Volatile.Write(ref cache, e);
            return e.Rings;
        }
    }
}
