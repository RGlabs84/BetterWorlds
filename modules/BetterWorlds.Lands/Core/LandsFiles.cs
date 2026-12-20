namespace BetterWorlds.Lands.Core;

/// <summary>The file names of the Lands inputs (plain constants, so pure code and the offline harness can name them without pulling in the loader).</summary>
internal static class LandsFiles
{
    public const string Profile = "lands.json";
    public const string Heightmap = "heightmap.png";
    public const string HeightmapCfg = "heightmap.cfg";
    /// <summary>8 more bits of height beside heightmap.png (BC10's fine heights; registered and synced by the Maps module).</summary>
    public const string HeightmapFine = "heightmap-fine.png";
    public const string Biomemap = "biomemap.png";
    /// <summary>The legend of the Expand World Data biomes biomemap.png paints (by name; see <c>EwdBiomeLegend</c>).</summary>
    public const string BiomeNames = "biomemap_names.json";
    public const string Delta = "terrain_delta.png";
    /// <summary>The alt-biome overlay (Better Continents' format): a colour image over the biome map's square, and the legend that says what each colour plants.</summary>
    public const string AltMap = "altbiomemap.png";
    public const string AltLegend = "altbiomemap.txt";
    /// <summary>Control over the game's random alt-biome placement (BetterWorlds' own small file).</summary>
    public const string AltOptions = "altbiomes.json";
    /// <summary>Better Continents' noise layers (CONTRACT-BC format 9; registered and synced by the maps registry's row, read by Core/Noise/BcNoiseWorld).</summary>
    public const string NoiseStack = "noisestack.json";
}
