using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core.AltBiomes;
using UnityEngine;

namespace BetterWorlds.API;

/// <summary>
/// Unified master color palette for the entire BetterWorlds suite.
/// Provides standardized, rich aesthetic colors, hex strings, selection glows,
/// and gizmo rendering helpers for Mountains, Rivers, Lakes, Biomes, Alt-Biomes,
/// Oceans, Ashlands (and Hot Water), and Deep North (and Polar Water).
/// </summary>
public static class WorldPalette
{
    // ==========================================
    // 1. MOUNTAIN RANGE
    // ==========================================
    public static class Mountains
    {
        public static readonly Color PointNormal = HexToColor("#CBD5E1");       // Silver Slate
        public static readonly Color PointSummit = HexToColor("#FFFFFF");       // Pure Snow White
        public static readonly Color PointSelected = HexToColor("#F59E0B");     // Radiant Gold/Amber
        public static readonly Color LineNormal = HexToColor("#94A3B8");        // Slate Spine Line
        public static readonly Color LineSelected = HexToColor("#FCD34D");      // Glowing Ridge Crest
        public static readonly Color CorridorFill = new(0.80f, 0.84f, 0.88f, 0.22f); // Translucent Ridge Corridor
        public static readonly Color CragNoise = HexToColor("#64748B");         // Jagged Basalt

        public const string HexPointNormal = "#CBD5E1";
        public const string HexPointSummit = "#FFFFFF";
        public const string HexPointSelected = "#F59E0B";
        public const string HexLineNormal = "#94A3B8";
        public const string HexLineSelected = "#FCD34D";
    }

    // ==========================================
    // 2. RIVERS
    // ==========================================
    public static class Rivers
    {
        public static readonly Color Headwater = HexToColor("#7DD3FC");         // Glacial Spring Blue
        public static readonly Color PointNormal = HexToColor("#38BDF8");       // Cyan Stream Point
        public static readonly Color PointSelected = HexToColor("#22D3EE");     // Neon Glint Point
        public static readonly Color LineFlow = HexToColor("#0284C7");          // Azure Midstream
        public static readonly Color LineSelected = HexToColor("#67E8F9");      // Electric Selected Flow
        public static readonly Color CascadeMist = HexToColor("#E0F2FE");       // Foaming Waterfall White
        public static readonly Color DeltaMouth = HexToColor("#0369A1");        // Estuary Deep Blue

        public const string HexHeadwater = "#7DD3FC";
        public const string HexPointNormal = "#38BDF8";
        public const string HexPointSelected = "#22D3EE";
        public const string HexLineFlow = "#0284C7";
        public const string HexLineSelected = "#67E8F9";
        public const string HexCascadeMist = "#E0F2FE";
        public const string HexDeltaMouth = "#0369A1";
    }

    // ==========================================
    // 3. LAKES
    // ==========================================
    public static class Lakes
    {
        public static readonly Color ShorelinePoint = HexToColor("#06B6D4");    // Turquoise Shore Point
        public static readonly Color PointSelected = HexToColor("#A5F3FC");     // Glint Cyan
        public static readonly Color PerimeterLine = HexToColor("#0891B2");     // Basin Contour Line
        public static readonly Color LineSelected = HexToColor("#38BDF8");      // Active Lake Contour
        public static readonly Color BasinSurface = HexToColor("#0EA5E9");      // Inland Tarn Blue
        public static readonly Color BasinShallows = HexToColor("#38BDF8");     // Sunlit Shallows
        public static readonly Color BasinAbyssal = HexToColor("#0F172A");      // Deep Trench Abyss
        public static readonly Color WeirTrench = HexToColor("#67E8F9");        // Hoe Weir Drainage

        public const string HexShorelinePoint = "#06B6D4";
        public const string HexPointSelected = "#A5F3FC";
        public const string HexPerimeterLine = "#0891B2";
        public const string HexLineSelected = "#38BDF8";
        public const string HexBasinSurface = "#0EA5E9";
    }

    // ==========================================
    // 4. BIOMES (Vanilla Standard)
    // ==========================================
    public static class Biomes
    {
        public static readonly Color Meadows = HexToColor("#4ADE80");           // Lush Emerald
        public static readonly Color BlackForest = HexToColor("#15803D");      // Dark Pine Forest
        public static readonly Color Swamp = HexToColor("#854D0E");            // Murky Mud Bronze
        public static readonly Color Mountain = HexToColor("#E2E8F0");         // Snow Slate
        public static readonly Color Plains = HexToColor("#FACC15");           // Golden Rye Grass
        public static readonly Color Mistlands = HexToColor("#A855F7");        // Bioluminescent Purple
        public static readonly Color Ocean = HexToColor("#1D4ED8");            // Deep Royal Blue
        public static readonly Color Ashlands = HexToColor("#DC2626");         // Fiery Crimson
        public static readonly Color DeepNorth = HexToColor("#E0F2FE");        // Polar Glacial Frost

        public const string HexMeadows = "#4ADE80";
        public const string HexBlackForest = "#15803D";
        public const string HexSwamp = "#854D0E";
        public const string HexMountain = "#E2E8F0";
        public const string HexPlains = "#FACC15";
        public const string HexMistlands = "#A855F7";
        public const string HexOcean = "#1D4ED8";
        public const string HexAshlands = "#DC2626";
        public const string HexDeepNorth = "#E0F2FE";
    }

    // ==========================================
    // 5. ALT BIOMES (the 32 of the game, one file colour each)
    // ==========================================
    /// <summary>
    /// The 32 alt biomes of Valheim 1.0.17 with the colours they have in biomemap.png / altbiomemap.png (Better Continents' palette). The constants below are generated from
    /// <c>AltBiomePalette</c> (Core/AltBiomes), the one table the engine, Lands and the legend parser use; the offline tests compare them one by one. Use the index API
    /// (<see cref="Count"/>, <see cref="NameOf"/>, <see cref="ColorOf"/>, <see cref="HexOf"/>) to walk them in the game's list order.
    /// </summary>
    public static class AltBiomes
    {
        public static int Count => AltBiomePalette.Count;

        /// <summary>The alt biome's name (the game's, e.g. "Dark Meadows") at a place in the game's list order.</summary>
        public static string NameOf(int index) => AltBiomePalette.All[index].Name;

        /// <summary>The colour the alt biome has in the maps (the exact file colour).</summary>
        public static Color ColorOf(int index) => HexToColor(HexOf(index));

        /// <summary><c>#RRGGBB</c>.</summary>
        public static string HexOf(int index) => "#" + AltBiomePalette.All[index].Hex;

        /// <summary>The place of a name in the list (case, spaces, '_' and '-' do not matter: "darkmeadows" finds "Dark Meadows"), or -1.</summary>
        public static int IndexOf(string? name)
        {
            int i = AltBiomePalette.IndexOf(name);
            if (i >= 0 || string.IsNullOrWhiteSpace(name)) return i;
            string key = Squash(name!);
            for (int k = 0; k < AltBiomePalette.All.Count; k++)
                if (Squash(AltBiomePalette.All[k].Name) == key) return k;
            return -1;
        }

        private static string Squash(string s)
        {
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (char c in s) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }

        public const string HexMushroom = "#FF969C";
        public const string HexLantern = "#F2A300";
        public const string HexBones = "#F8E1B6";
        public const string HexMenhir = "#DDA776";
        public const string HexDarkMeadows = "#2D4613";
        public const string HexPeacefulMeadows = "#ADFFDA";
        public const string HexDandelionMeadows = "#E5C54B";
        public const string HexRaspberryMeadows = "#C2185B";
        public const string HexSmalltreeMeadows = "#6EC03D";
        public const string HexBirchMeadows = "#CCFFAC";
        public const string HexTrollBlackForest = "#2C7B76";
        public const string HexRootBlackForest = "#6F5E32";
        public const string HexRuinBlackForest = "#9D6C4B";
        public const string HexRockBlackForest = "#5A5264";
        public const string HexPinetreeBlackForest = "#004754";
        public const string HexBlueberryBlackForest = "#4A5CB6";
        public const string HexHutSwamp = "#B1332D";
        public const string HexBogSwamp = "#6E2143";
        public const string HexBatSwamp = "#382B41";
        public const string HexAbominationSwamp = "#95B17E";
        public const string HexWolfMountain = "#93C7BC";
        public const string HexDrakeMountain = "#5AAAC2";
        public const string HexFortressMountain = "#B697AF";
        public const string HexLoxPlains = "#CC605F";
        public const string HexGoblinPlains = "#FF7622";
        public const string HexDeathPlains = "#671E07";
        public const string HexKalhyggeBlackForest = "#A9AE34";
        public const string HexRocklessMistlands = "#D99FE8";
        public const string HexTreesMistlands = "#472577";
        public const string HexSwordsMistlands = "#8A7FDB";
        public const string HexHareMistlands = "#D56EBB";
        public const string HexBroodSwarmMistlands = "#8E2F8E";

        public static readonly Color Mushroom = HexToColor(HexMushroom);    // Mushroom
        public static readonly Color Lantern = HexToColor(HexLantern);    // Lantern
        public static readonly Color Bones = HexToColor(HexBones);    // Bones
        public static readonly Color Menhir = HexToColor(HexMenhir);    // Menhir
        public static readonly Color DarkMeadows = HexToColor(HexDarkMeadows);    // Dark Meadows
        public static readonly Color PeacefulMeadows = HexToColor(HexPeacefulMeadows);    // Peaceful Meadows
        public static readonly Color DandelionMeadows = HexToColor(HexDandelionMeadows);    // Dandelion Meadows
        public static readonly Color RaspberryMeadows = HexToColor(HexRaspberryMeadows);    // Raspberry Meadows
        public static readonly Color SmalltreeMeadows = HexToColor(HexSmalltreeMeadows);    // Smalltree Meadows
        public static readonly Color BirchMeadows = HexToColor(HexBirchMeadows);    // Birch Meadows
        public static readonly Color TrollBlackForest = HexToColor(HexTrollBlackForest);    // Troll Black Forest
        public static readonly Color RootBlackForest = HexToColor(HexRootBlackForest);    // Root Black Forest
        public static readonly Color RuinBlackForest = HexToColor(HexRuinBlackForest);    // Ruin Black Forest
        public static readonly Color RockBlackForest = HexToColor(HexRockBlackForest);    // Rock Black Forest
        public static readonly Color PinetreeBlackForest = HexToColor(HexPinetreeBlackForest);    // Pinetree Black Forest
        public static readonly Color BlueberryBlackForest = HexToColor(HexBlueberryBlackForest);    // Blueberry Black Forest
        public static readonly Color HutSwamp = HexToColor(HexHutSwamp);    // Hut Swamp
        public static readonly Color BogSwamp = HexToColor(HexBogSwamp);    // Bog Swamp
        public static readonly Color BatSwamp = HexToColor(HexBatSwamp);    // Bat Swamp
        public static readonly Color AbominationSwamp = HexToColor(HexAbominationSwamp);    // Abomination Swamp
        public static readonly Color WolfMountain = HexToColor(HexWolfMountain);    // Wolf Mountain
        public static readonly Color DrakeMountain = HexToColor(HexDrakeMountain);    // Drake Mountain
        public static readonly Color FortressMountain = HexToColor(HexFortressMountain);    // Fortress Mountain
        public static readonly Color LoxPlains = HexToColor(HexLoxPlains);    // Lox Plains
        public static readonly Color GoblinPlains = HexToColor(HexGoblinPlains);    // Goblin Plains
        public static readonly Color DeathPlains = HexToColor(HexDeathPlains);    // Death Plains
        public static readonly Color KalhyggeBlackForest = HexToColor(HexKalhyggeBlackForest);    // Kalhygge Black Forest
        public static readonly Color RocklessMistlands = HexToColor(HexRocklessMistlands);    // Rockless Mistlands
        public static readonly Color TreesMistlands = HexToColor(HexTreesMistlands);    // Trees Mistlands
        public static readonly Color SwordsMistlands = HexToColor(HexSwordsMistlands);    // Swords Mistlands
        public static readonly Color HareMistlands = HexToColor(HexHareMistlands);    // Hare Mistlands
        public static readonly Color BroodSwarmMistlands = HexToColor(HexBroodSwarmMistlands);    // BroodSwarm Mistlands
    }

    // ==========================================
    // 6. OCEAN & UNDERTOW CURRENTS
    // ==========================================
    public static class Ocean
    {
        public static readonly Color ShallowShelf = HexToColor("#3B82F6");      // Coastal Continental Shelf
        public static readonly Color DeepAbyss = HexToColor("#172554");         // Midnight Oceanic Trench
        public static readonly Color CurrentVector = HexToColor("#38BDF8");     // Undertow Stream Vector
        public static readonly Color CurrentSelected = HexToColor("#67E8F9");   // Active Stream Path
        public static readonly Color TidalDrift = HexToColor("#60A5FA");        // Swell Current

        public const string HexShallowShelf = "#3B82F6";
        public const string HexDeepAbyss = "#172554";
        public const string HexCurrentVector = "#38BDF8";
        public const string HexCurrentSelected = "#67E8F9";
    }

    // ==========================================
    // 7. ASHLANDS TERRAIN
    // ==========================================
    public static class Ashlands
    {
        public static readonly Color ScorchedEarth = HexToColor("#7F1D1D");     // Charred Basalt
        public static readonly Color LavaCrust = HexToColor("#B91C1C");         // Molten Red Slag
        public static readonly Color BrimstoneRock = HexToColor("#450A0A");     // Volcanic Obsidian
        public static readonly Color HotAshFume = HexToColor("#F97316");        // Thermal Ember

        public const string HexScorchedEarth = "#7F1D1D";
        public const string HexLavaCrust = "#B91C1C";
        public const string HexBrimstoneRock = "#450A0A";
    }

    // ==========================================
    // 8. ASHLANDS HOT WATER
    // ==========================================
    public static class AshlandsHotWater
    {
        public static readonly Color BoilingWaterTint = HexToColor("#FF4500");  // Magma Thermal Water
        public static readonly Color ScaldingSurf = HexToColor("#EF4444");      // Steaming Surf
        public static readonly Color ThermalVent = HexToColor("#F59E0B");       // Boiling Geyser Center
        public static readonly Color SteamMist = new(1.0f, 0.85f, 0.80f, 0.65f); // Scalding Vapor Mist

        public const string HexBoilingWaterTint = "#FF4500";
        public const string HexScaldingSurf = "#EF4444";
        public const string HexThermalVent = "#F59E0B";
    }

    // ==========================================
    // 9. DEEP NORTH
    // ==========================================
    public static class DeepNorth
    {
        public static readonly Color Permafrost = HexToColor("#F8FAFC");        // Pure Frozen Glacial Crust
        public static readonly Color GlacialFloe = HexToColor("#CBD5E1");       // Drifting Pack Ice
        public static readonly Color CrevasseIce = HexToColor("#67E8F9");       // Blue Ice Crevasse

        public const string HexPermafrost = "#F8FAFC";
        public const string HexGlacialFloe = "#CBD5E1";
        public const string HexCrevasseIce = "#67E8F9";
    }

    // ==========================================
    // 10. DEEP NORTH WATER
    // ==========================================
    public static class DeepNorthWater
    {
        public static readonly Color SubzeroWater = HexToColor("#0284C7");      // Decoupled Polar Ocean
        public static readonly Color GlacialCyanSheen = HexToColor("#38BDF8");  // Crystalline Cyan Sheen
        public static readonly Color SlushBrine = HexToColor("#BAE6FD");        // Freezing Frazil Slush
        public static readonly Color SelectedWater = HexToColor("#E0F2FE");     // Active Polar Water

        public const string HexSubzeroWater = "#0284C7";
        public const string HexGlacialCyanSheen = "#38BDF8";
        public const string HexSlushBrine = "#BAE6FD";
        public const string HexSelectedWater = "#E0F2FE";
    }

    // ==========================================
    // 11. GENERAL SELECTION & HIGHLIGHTS
    // ==========================================
    public static class Selection
    {
        public static readonly Color Point = HexToColor("#F59E0B");             // Neon Amber
        public static readonly Color Line = HexToColor("#FCD34D");              // Radiant Gold
        public static readonly Color Glow = new(0.96f, 0.62f, 0.04f, 0.40f);   // Translucent Amber Glow
        public static readonly Color Inactive = HexToColor("#64748B");          // Dim Gray

        public const string HexPoint = "#F59E0B";
        public const string HexLine = "#FCD34D";
        public const string HexInactive = "#64748B";
    }

    // ==========================================
    // UTILITY COLOR LOOKUP METHODS
    // ==========================================

    /// <summary>
    /// Parses a standard #RGB, #RRGGBB, or #RRGGBBAA hex string into a Unity Color.
    /// </summary>
    public static Color HexToColor(string hex)
    {
        if (string.IsNullOrEmpty(hex)) return Color.white;
        if (ColorUtility.TryParseHtmlString(hex, out Color col))
        {
            return col;
        }
        return Color.magenta; // Obvious fallback for broken hex
    }

    /// <summary>
    /// Converts a Unity Color to a standard #RRGGBB or #RRGGBBAA string.
    /// </summary>
    public static string ColorToHex(Color color, bool includeAlpha = false)
    {
        return includeAlpha ? $"#{ColorUtility.ToHtmlStringRGBA(color)}" : $"#{ColorUtility.ToHtmlStringRGB(color)}";
    }

    /// <summary>
    /// Maps a Valheim Biome enum to its curated BetterWorlds palette color.
    /// </summary>
    public static Color GetBiomeColor(Heightmap.Biome biome)
    {
        return biome switch
        {
            Heightmap.Biome.Meadows => Biomes.Meadows,
            Heightmap.Biome.BlackForest => Biomes.BlackForest,
            Heightmap.Biome.Swamp => Biomes.Swamp,
            Heightmap.Biome.Mountain => Biomes.Mountain,
            Heightmap.Biome.Plains => Biomes.Plains,
            Heightmap.Biome.Mistlands => Biomes.Mistlands,
            Heightmap.Biome.Ocean => Biomes.Ocean,
            Heightmap.Biome.AshLands => Biomes.Ashlands,
            Heightmap.Biome.DeepNorth => Biomes.DeepNorth,
            _ => HexToColor("#94A3B8")
        };
    }

    /// <summary>
    /// Maps an Alt-Biome name to its colour in the maps (one of the 32 of the game; case, spaces, '_' and '-' do not matter). A name the game does not have (a community alt biome)
    /// gets a stable colour of its own from its name.
    /// </summary>
    public static Color GetAltBiomeColor(string altBiomeName)
    {
        if (string.IsNullOrWhiteSpace(altBiomeName)) return Biomes.Meadows;
        int index = AltBiomes.IndexOf(altBiomeName);
        if (index >= 0) return AltBiomes.ColorOf(index);

        // Deterministic colour for names that are not in the game (stable across runs: not string.GetHashCode, which is randomised per process on some runtimes)
        uint hash = 2166136261u;
        foreach (char c in altBiomeName.Trim().ToLowerInvariant()) hash = (hash ^ c) * 16777619u;
        float h = (hash % 360u) / 360.0f;
        return Color.HSVToRGB(h, 0.70f, 0.85f);
    }

    /// <summary>
    /// Returns dynamic water color reflecting Ashlands boiling heat or Deep North sub-zero ice.
    /// </summary>
    public static Color GetWaterColor(bool isAshlands, bool isDeepNorth, float temperature = 10f)
    {
        if (isAshlands)
        {
            return Color.Lerp(AshlandsHotWater.ScaldingSurf, AshlandsHotWater.BoilingWaterTint, Mathf.Clamp01(temperature / 100f));
        }
        if (isDeepNorth)
        {
            return Color.Lerp(DeepNorthWater.SubzeroWater, DeepNorthWater.GlacialCyanSheen, 0.5f);
        }
        return Ocean.ShallowShelf;
    }

    /// <summary>
    /// Creates a breathing/pulsing selection color for animated scene gizmos.
    /// </summary>
    public static Color PulseSelection(Color baseColor, float speed = 3f)
    {
        float pulse = (Mathf.Sin(Time.time * speed) + 1f) * 0.5f;
        return Color.Lerp(baseColor, Color.white, pulse * 0.45f);
    }
}
