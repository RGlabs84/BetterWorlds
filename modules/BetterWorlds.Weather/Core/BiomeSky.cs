using System;

namespace BetterWorlds.Weather.Core
{
    /// <summary>
    /// Which sky a storm cell wears over which land. Before this, a "storm" cell was a ThunderStorm everywhere: thunder and rain over snowy mountains,
    /// the Deep North, the Ashlands and the Mistlands. Now each kind has a sky that belongs to the biome under the player, picked from the game's own
    /// environments (the names are the game's; a name this game version does not have is skipped, so the next candidate is used and the last one is the
    /// old, biome-blind sky, which every version has).
    /// </summary>
    public static class BiomeSky
    {
        /// <summary>The land under a cell. The Ocean, no biome and anything the table does not know count as <see cref="Temperate"/>.</summary>
        public enum Region { Temperate = 0, Swamp = 1, Mountain = 2, Mistlands = 3, Ashlands = 4, DeepNorth = 5 }

        /// <summary>The biome of a position, as <c>Heightmap.Biome</c> flags, to a region. Ocean, None and unknown flags are temperate.</summary>
        public static Region RegionOf(Heightmap.Biome biome)
        {
            if ((biome & Heightmap.Biome.DeepNorth) != 0) return Region.DeepNorth;
            if ((biome & Heightmap.Biome.AshLands) != 0) return Region.Ashlands;
            if ((biome & Heightmap.Biome.Mistlands) != 0) return Region.Mistlands;
            if ((biome & Heightmap.Biome.Mountain) != 0) return Region.Mountain;
            if ((biome & Heightmap.Biome.Swamp) != 0) return Region.Swamp;
            return Region.Temperate;
        }

        private static readonly string[] None = Array.Empty<string>();

        /// <summary>
        /// The environments to try, best first, for a cell of this kind over this region. The first one the game has is used. Over temperate land and sea,
        /// and with biome skies switched off, this is exactly the old table: storm = ThunderStorm, gale = Rain, blizzard = SnowStorm.
        /// </summary>
        public static string[] Candidates(SquallKind kind, Region region)
        {
            switch (kind)
            {
                case SquallKind.Storm:
                    switch (region)
                    {
                        case Region.Mountain: return StormMountain;
                        case Region.Mistlands: return StormMistlands;
                        case Region.Ashlands: return StormAshlands;
                        case Region.DeepNorth: return StormDeepNorth;
                        default: return StormTemperate;       // temperate land, sea and swamp: thunder
                    }
                case SquallKind.Gale:
                    switch (region)
                    {
                        case Region.Swamp: return GaleSwamp;
                        case Region.Mountain: return GaleMountain;
                        case Region.Mistlands: return GaleMistlands;
                        case Region.Ashlands: return GaleAshlands;
                        case Region.DeepNorth: return GaleDeepNorth;
                        default: return GaleTemperate;
                    }
                case SquallKind.Blizzard:
                    switch (region)
                    {
                        case Region.Ashlands: return BlizzardAshlands;
                        case Region.DeepNorth: return BlizzardDeepNorth;
                        default: return BlizzardAnywhere;
                    }
                default:
                    return None;
            }
        }

        /// <summary>The old, biome-blind sky of a kind (the table before biome skies, and what the setting off gives): ThunderStorm, Rain or SnowStorm.</summary>
        public static string Plain(SquallKind kind)
        {
            switch (kind)
            {
                case SquallKind.Storm: return "ThunderStorm";
                case SquallKind.Gale: return "Rain";
                case SquallKind.Blizzard: return "SnowStorm";
                default: return "";
            }
        }

        private static readonly string[] StormTemperate = { "ThunderStorm" };
        private static readonly string[] StormMountain = { "SnowStorm", "ThunderStorm" };
        private static readonly string[] StormMistlands = { "Mistlands_thunder", "ThunderStorm" };
        private static readonly string[] StormAshlands = { "Ashlands_storm", "ThunderStorm" };
        private static readonly string[] StormDeepNorth = { "Twilight_SnowStorm", "SnowStorm", "ThunderStorm" };

        private static readonly string[] GaleTemperate = { "Rain" };
        private static readonly string[] GaleSwamp = { "SwampRain", "Rain" };
        private static readonly string[] GaleMountain = { "Snow", "Rain" };
        private static readonly string[] GaleMistlands = { "Mistlands_rain", "Rain" };
        private static readonly string[] GaleAshlands = { "Ashlands_ashrain", "Rain" };
        private static readonly string[] GaleDeepNorth = { "Twilight_Snow", "Snow", "Rain" };

        private static readonly string[] BlizzardAnywhere = { "SnowStorm" };
        private static readonly string[] BlizzardAshlands = { "Ashlands_storm", "SnowStorm" };
        private static readonly string[] BlizzardDeepNorth = { "Twilight_SnowStorm", "SnowStorm" };
    }
}
