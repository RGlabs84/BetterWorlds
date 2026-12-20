using System;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// What the hazards read (<see cref="IPaintedBiomes"/>): the painted biome of a world's map, straight from the map's own pixels (and the EWD bits of its legend), never through the game's <c>GetBiome</c>.
/// Immutable apart from the EWD bits it shares with the world state; thread safe, no allocation.
/// </summary>
internal sealed class LandsPaintedBiomes : IPaintedBiomes
{
    private readonly BiomeMapData map;
    private readonly LandsEwd? ewd;

    public LandsPaintedBiomes(BiomeMapData map, LandsEwd? ewd)
    {
        this.map = map;
        this.ewd = ewd;
    }

    public Heightmap.Biome PaintedAt(float wx, float wz)
    {
        BiomeMapData.Id id = map.Lookup(wx, wz);
        if (id == BiomeMapData.Id.None) return Heightmap.Biome.None;
        if (!BiomeMapData.IsEwd(id)) return BiomeMapData.ToBiome(id);
        return ewd != null ? ewd.BiomeOf(id) : Heightmap.Biome.None;
    }
}

/// <summary>Hands every published world state's painted map to BetterOceans' hazard fallback (<see cref="PaintedHazards"/>); wired to <see cref="LandsRuntime.Published"/> by the module.</summary>
internal static class LandsHazards
{
    /// <summary>The painted map of <paramref name="s"/>, read straight from its pixels; none for an inert or a Better Continents world.</summary>
    public static void Tell(LandsWorldState s)
    {
        try
        {
            BiomeMapData? map = s.BiomeMap;
            PaintedHazards.Publish(map == null || s.LegacyWorld || s.LegacyMode ? null : new LandsPaintedBiomes(map, s.Ewd));
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BetterLands] The painted biome map could not be handed to the hazards: {ex.Message}");
        }
    }
}
