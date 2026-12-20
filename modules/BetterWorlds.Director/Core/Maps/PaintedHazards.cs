// Derived from Better Continents 10 (LGPL-2.1): WorldGeneratorPatch.IsAshlandsFallbackPrefix and IsDeepnorthFallbackPrefix.

using System;
using System.Threading;
using BetterWorlds.Director.Core.Ewd;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// The biome a world's painted biome map gives a point, read straight from the map (BetterLands publishes one; see <see cref="PaintedHazards"/>). An implementation must answer from its own data only: it may never call
/// <c>WorldGenerator.GetBiome</c> or anything that does, because the game's <c>GetBiome</c> asks <c>IsAshlands</c> itself and the hazard rules below run inside <c>IsAshlands</c>. Thread safe, no allocation, never throws.
/// </summary>
public interface IPaintedBiomes
{
    /// <summary>The painted biome at world (x, z); <c>None</c> where the map has no opinion (black, outside it, or an EWD name EWD does not know).</summary>
    Heightmap.Biome PaintedAt(float wx, float wz);
}

/// <summary>
/// Hazards follow the painted biome map (CONTRACT 0.11.2 format 2, BC10's <c>IsAshlandsFallbackPrefix</c> and <c>IsDeepnorthFallbackPrefix</c>). A world that has no heat map (or Heatmap Scale 0) asks
/// <see cref="TryAshlands"/>: where the biome map has an opinion, the point is Ashlands when it is painted AshLands, or a biome Expand World Data gives lava; where it has none, the game's own answer stands. The
/// same for the Deep North (<see cref="TryDeepNorth"/>) where there is no cold map. Only for worlds created by 0.11.2 or later (<see cref="MapsWorldFlags.HazardsFollowBiomeMap"/>): <c>IsAshlands</c> also feeds
/// the terrain (the game's <c>GetBiome</c> asks it), so an older world keeps the answers it was generated with.
/// <para>
/// No re-entrancy: the map is read directly (<see cref="IPaintedBiomes"/>), never through <c>WorldGenerator.GetBiome</c>, which calls <c>IsAshlands</c> and would come back here with the same arguments until the
/// stack overflows (a StackOverflowException ends the game with no log). A per-thread guard makes a source that breaks that rule answer "no opinion" instead of recursing.
/// </para>
/// Read by the biome grid's worker threads: one volatile read of each published object, no allocation, never throws.
/// </summary>
public static class PaintedHazards
{
    private static volatile IPaintedBiomes? source;
    [ThreadStatic] private static int depth;

    /// <summary>BetterLands publishes the loaded world's painted map (null: none, a Better Continents world, the menu).</summary>
    public static void Publish(IPaintedBiomes? painted) => source = painted;

    /// <summary>The published source (null when there is none).</summary>
    public static IPaintedBiomes? Source => source;

    /// <summary>The fallback is on for the loaded world: it was created by 0.11.2 or later and has a painted biome map.</summary>
    public static bool Active => source != null && MapsWorldFlags.Current.HazardsFollowBiomeMap;

    /// <summary>
    /// <c>IsAshlands</c> from the painted map: false when it has no opinion here (or the fallback is off for this world), else <paramref name="hot"/> = painted AshLands, or an EWD lava biome (when EWD is installed).
    /// </summary>
    public static bool TryAshlands(float wx, float wz, out bool hot)
    {
        hot = false;
        if (!MapsWorldFlags.Current.HazardsFollowBiomeMap) return false;
        Heightmap.Biome b = Painted(source, wx, wz);
        if (b == Heightmap.Biome.None) return false;
        hot = b == Heightmap.Biome.AshLands || EwdBiomes.IsLava(b);        // (BC10's EwdLavaBiomesHot: whatever EWD's yaml gives lava; false without EWD)
        return true;
    }

    /// <summary><c>IsDeepnorth</c> from the painted map: false when it has no opinion here (or the fallback is off), else <paramref name="cold"/> = painted DeepNorth.</summary>
    public static bool TryDeepNorth(float wx, float wz, out bool cold)
    {
        cold = false;
        if (!MapsWorldFlags.Current.HazardsFollowBiomeMap) return false;
        Heightmap.Biome b = Painted(source, wx, wz);
        if (b == Heightmap.Biome.None) return false;
        cold = b == Heightmap.Biome.DeepNorth;
        return true;
    }

    /// <summary>The painted biome, or None when there is no source, it throws, or it is asked again from inside itself on this thread.</summary>
    internal static Heightmap.Biome Painted(IPaintedBiomes? s, float wx, float wz)
    {
        if (s == null || depth > 0) return Heightmap.Biome.None;
        depth++;
        try
        {
            return s.PaintedAt(wx, wz);
        }
        catch (Exception)
        {
            return Heightmap.Biome.None;
        }
        finally
        {
            depth--;
        }
    }

    /// <summary>One of the game's nine base biomes (the legend colours of the biome map).</summary>
    public static bool IsBaseBiome(Heightmap.Biome b) => b switch
    {
        Heightmap.Biome.Meadows or Heightmap.Biome.BlackForest or Heightmap.Biome.Swamp or Heightmap.Biome.Mountain or Heightmap.Biome.Plains or Heightmap.Biome.Mistlands
            or Heightmap.Biome.AshLands or Heightmap.Biome.DeepNorth or Heightmap.Biome.Ocean => true,
        _ => false
    };
}
