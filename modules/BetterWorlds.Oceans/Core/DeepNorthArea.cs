using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>
    /// Where the Deep North is, for BetterOceans' own extras (the pack ice). While the loaded world's <c>IsDeepnorth</c> reads a map (a cold map, or the painted biome map of a world created by 0.11.2 or later),
    /// the answer is the game's own <c>WorldGenerator.IsDeepnorth</c> as patched (so painted Deep North gets ice, and the game's ring loses it where the cold map says no; a removed Deep North is still none).
    /// Otherwise it is the ring test the ice always used, so a world without either map gets exactly the ice it had. Main thread.
    /// </summary>
    public static class DeepNorthArea
    {
        /// <summary>The loaded world's Deep North comes from a map (cold map active, or the painted biome map's fallback).</summary>
        public static bool MapDriven => ColdMap.Current.Active || PaintedHazards.Active;

        /// <summary>Deep North at (x, z): the game's patched <c>IsDeepnorth</c> when <paramref name="mapDriven"/>, the ring (strictly inside) otherwise.</summary>
        public static bool Contains(float x, float z, bool mapDriven)
            => mapDriven ? WorldGenerator.IsDeepnorth(x, z) : PolarWorldgen.DeepNorthRing(x, z) > 0.0;

        /// <summary>
        /// A map-driven square cell (south-west corner <paramref name="ox"/>, <paramref name="oz"/>, side <paramref name="size"/>) may hold Deep North water: any of nine points (corners, edge middles,
        /// centre) is Deep North. A floe drifts inside its own cell and each one is checked again, so a cell that only touches the Deep North is enough.
        /// </summary>
        public static bool CellTouches(float ox, float oz, float size)
        {
            float h = size * 0.5f;
            for (int i = 0; i <= 2; i++)
                for (int j = 0; j <= 2; j++)
                    if (WorldGenerator.IsDeepnorth(ox + i * h, oz + j * h)) return true;
            return false;
        }
    }
}
