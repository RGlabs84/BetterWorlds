using System;
using System.Collections.Generic;

namespace BetterWorlds.Vegetation.Core
{
    /// <summary>
    /// The game keeps vegetation out of a place with "clear areas", which are squares (a centre and a half side). The clear brush's circles are told to it as a set of
    /// squares that follow the circle: the circle is cut into a grid of <see cref="TilesPerRadius"/> tiles per radius and every tile whose centre lies inside the circle
    /// becomes one square. Pure arithmetic (no game types), so that an offline harness can check it.
    /// </summary>
    internal static class ClearedAreaTiles
    {
        /// <summary>Tiles per brush radius: the squares follow the circle to within a sixth of its radius.</summary>
        public const int TilesPerRadius = 6;

        private static readonly List<(float cx, float cz, float half)> None = new List<(float cx, float cz, float half)>();

        /// <summary>Half the side of a zone (a zone is 64 m).</summary>
        public const float ZoneHalf = 32f;

        /// <summary>Whether the circle reaches the 64 m square of the zone centred at (zoneX, zoneZ).</summary>
        public static bool ReachesZone(float x, float z, float radius, float zoneX, float zoneZ)
        {
            float ex = Math.Max(Math.Abs(x - zoneX) - ZoneHalf, 0f), ez = Math.Max(Math.Abs(z - zoneZ) - ZoneHalf, 0f);
            return ex * ex + ez * ez <= radius * radius;
        }

        /// <summary>The squares (centre x, centre z, half side) that stand for the circle inside the zone: tiles outside the circle or outside the zone are left out.</summary>
        public static List<(float cx, float cz, float half)> Tiles(float x, float z, float radius, float zoneX, float zoneZ)
        {
            if (!(radius > 0f) || !ReachesZone(x, z, radius, zoneX, zoneZ)) return None;      // (the common case for a zone far from the circle: nothing allocated)
            var tiles = new List<(float, float, float)>();
            float tile = radius / TilesPerRadius;
            for (int j = 0; j < 2 * TilesPerRadius; j++)
                for (int i = 0; i < 2 * TilesPerRadius; i++)
                {
                    float cx = x - radius + (i + 0.5f) * tile, cz = z - radius + (j + 0.5f) * tile;
                    float rx = cx - x, rz = cz - z;
                    if (rx * rx + rz * rz > radius * radius) continue;                                   // the tile's centre is outside the circle
                    if (Math.Abs(cx - zoneX) > ZoneHalf + tile * 0.5f || Math.Abs(cz - zoneZ) > ZoneHalf + tile * 0.5f) continue;     // outside this zone
                    tiles.Add((cx, cz, tile * 0.5f));
                }
            return tiles;
        }
    }
}
