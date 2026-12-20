using System;
using System.Reflection;

namespace BetterWorlds.Director.Core.Ewd;

/// <summary>
/// The full names Expand World Data (EWD) has given the types BetterWorlds reaches by reflection. EWD 1.79.0 moved them into namespaces (verified in its source,
/// <c>libs-Tools/1.0/thirdparty/expand-world-data-2026-10-26/src/ExpandWorldData/biome/BiomeManager.cs:14,24</c> and <c>compatibility/WorldInfo.cs:5</c>; 1.73 to 1.78 are flat):
/// the newest name comes first, the older ones after it, so one BetterWorlds binds to EWD before and after the move.
/// </summary>
internal static class EwdTypeNames
{
    /// <summary>BiomeManager: names, lava biomes, terrains (<c>TryGetBiome</c>, <c>TryGetDisplayName</c>, <c>LavaBiomes</c>, <c>GetTerrain</c>, <c>BiomeToDisplayName</c>).</summary>
    internal static readonly string[] BiomeManager = { "ExpandWorldData.Biome.BiomeManager", "ExpandWorldData.BiomeManager" };

    /// <summary>WorldInfo: <c>Set(radius, totalRadius, stretch, biomeStretch)</c>.</summary>
    internal static readonly string[] WorldInfo = { "ExpandWorldData.Compatibility.WorldInfo", "ExpandWorldData.WorldInfo" };

    /// <summary>The first of <paramref name="names"/> that <paramref name="assembly"/> has (null, and <paramref name="found"/> null, when it has none). Never throws.</summary>
    internal static Type? Find(Assembly assembly, string[] names, out string? found)
    {
        found = null;
        if (assembly == null || names == null) return null;
        foreach (string name in names)
        {
            try
            {
                Type? t = assembly.GetType(name, throwOnError: false);
                if (t != null) { found = name; return t; }
            }
            catch (Exception)
            {
                // a type that cannot be loaded is as good as absent: try the next name
            }
        }
        return null;
    }
}
