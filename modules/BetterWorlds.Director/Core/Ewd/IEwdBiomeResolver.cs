using System.Collections.Generic;

namespace BetterWorlds.Director.Core.Ewd;

/// <summary>
/// What BetterWorlds asks Expand World Data (EWD) about its biomes. The game build asks EWD itself (<c>EwdBiomes</c>, by reflection); the offline tests hand in a fake. Every member is safe on any thread and
/// never throws: a member that fails answers as if EWD were not installed.
/// </summary>
public interface IEwdBiomeResolver
{
    /// <summary>EWD is installed (its plugin is loaded).</summary>
    bool Installed { get; }

    /// <summary>The biome EWD knows by this name (its own and vanilla's, any case).</summary>
    bool TryGetBiome(string name, out Heightmap.Biome biome);

    /// <summary>EWD's name of a biome.</summary>
    bool TryGetName(Heightmap.Biome biome, out string name);

    /// <summary>EWD gives the biome lava (its yaml's <c>lava: true</c>; AshLands unless the yaml says otherwise).</summary>
    bool IsLava(Heightmap.Biome biome);

    /// <summary>The biome whose ground this one has (EWD's <c>terrain</c>); the biome itself when there is none.</summary>
    Heightmap.Biome Terrain(Heightmap.Biome biome);

    /// <summary>An object that changes whenever EWD rebuilds its names (a yaml load at world start, an automatic regenerate, the names a client receives); compared by reference.</summary>
    object? NamesVersion { get; }

    /// <summary>Every biome EWD names right now (vanilla's ten and its own), in no particular order. Empty when EWD is not installed.</summary>
    IReadOnlyList<KeyValuePair<Heightmap.Biome, string>> Names();
}
