using System;
using BetterWorlds.Director.Core.BiomeHost;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// "Does the painted biome map decide this point?" for BiomeUpgrade (<c>IUpgradeHost.CoversPoint</c>, answered through <see cref="BuBridge.CoverageProbe"/>)
/// and <see cref="BetterWorlds.BiomeApi"/> (<see cref="BiomeApi.CoversBiome(float, float)"/> / <see cref="BiomeApi.EdgeDistance(float, float)"/>).
/// Runs on builder threads: one volatile read, zero allocation.
/// </summary>
internal static class LandsCoverage
{
    public static bool Covers(float wx, float wz) => Covers(LandsRuntime.State, wx, wz);

    internal static bool Covers(LandsWorldState s, float wx, float wz)
    {
        if (s.IsInert) return false;
        BiomeMapData? map = s.BiomeMap;
        if (map == null) return false;
        BiomeMapData.Id id = map.Lookup(wx, wz);
        if (id == BiomeMapData.Id.None) return false;
        if (s.BiomeOf(id) == Heightmap.Biome.None) return false;
        if (BiomeMapData.IsEwd(id) && s.Ewd != null && s.Ewd.IsGated(id) && BuBridge.IsLegacy(wx, wz)) return false;
        return true;
    }

    /// <summary>
    /// Answers BiomeApi queries: whether (wx, wz) is covered by a painted EWD biome (or specifically <paramref name="wanted"/>)
    /// and the approximate distance in metres to the nearest point outside that biome (0 outside). Thread-safe, zero allocation.
    /// </summary>
    internal static (bool covered, float edgeDist) ProbeForBiomeApi(float wx, float wz, Heightmap.Biome wanted)
    {
        LandsWorldState s = LandsRuntime.State;
        if (s.IsInert) return (false, 0f);
        BiomeMapData? map = s.BiomeMap;
        if (map == null) return (false, 0f);
        BiomeMapData.Id id = map.Lookup(wx, wz);
        if (id == BiomeMapData.Id.None) return (false, 0f);
        Heightmap.Biome b = s.BiomeOf(id);
        if (b == Heightmap.Biome.None) return (false, 0f);
        if (wanted != Heightmap.Biome.None)
        {
            if (b != wanted) return (false, 0f);
        }
        else if (!BiomeMapData.IsEwd(id))
        {
            return (false, 0f);
        }
        if (BiomeMapData.IsEwd(id) && s.Ewd != null && s.Ewd.IsGated(id) && BuBridge.IsLegacy(wx, wz))
            return (false, 0f);

        // Estimate edge distance via expanding 8-direction probe rings (zero allocation, safe on worker threads).
        float best = 2000f;
        const float Diag = 0.70710678f;
        for (float r = 16f; r <= 2000f; r *= 1.45f)
        {
            bool anyOut =
                !Matches(s, map, wx + r, wz, b) || !Matches(s, map, wx - r, wz, b) ||
                !Matches(s, map, wx, wz + r, b) || !Matches(s, map, wx, wz - r, b) ||
                !Matches(s, map, wx + r * Diag, wz + r * Diag, b) || !Matches(s, map, wx - r * Diag, wz + r * Diag, b) ||
                !Matches(s, map, wx + r * Diag, wz - r * Diag, b) || !Matches(s, map, wx - r * Diag, wz - r * Diag, b);
            if (anyOut)
            {
                best = r;
                break;
            }
        }
        return (true, best);
    }

    private static bool Matches(LandsWorldState s, BiomeMapData map, float wx, float wz, Heightmap.Biome target)
    {
        BiomeMapData.Id id = map.Lookup(wx, wz);
        return id != BiomeMapData.Id.None && s.BiomeOf(id) == target;
    }
}
