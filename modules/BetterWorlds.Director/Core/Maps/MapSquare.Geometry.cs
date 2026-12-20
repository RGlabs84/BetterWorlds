// Derived from Better Continents 10 (LGPL-2.1).

namespace BetterWorlds.Director.Core.Maps;

public readonly partial struct MapSquare
{
    /// <summary>The square of a world size (its WorldRadius + EdgeSize).</summary>
    public static MapSquare FromGeometry(WorldGeometry g) => new MapSquare(g.WorldRadius, g.EdgeSize);

    /// <summary>
    /// The square a world's maps cover: <c>World Size</c> and <c>Edge Size</c> of its cfg, and for a key it does not hold the world's own size (<see cref="WorldSize.Current"/>, which is world.json's, so
    /// 10000 / 500 for a vanilla-sized world and at the main menu). Either key alone is fine. An invalid pair (World Size 0, a negative edge, NaN) is replaced by the world's size and says so in <paramref name="problem"/>.
    /// </summary>
    public static MapSquare Resolve(MapCfg cfg, out string? problem)
    {
        problem = null;
        WorldGeometry g = WorldSize.Current;
        float radius = g.WorldRadius, edge = g.EdgeSize;
        if (cfg.TryFloat(MapCfg.WorldSize, out float r)) radius = r;
        if (cfg.TryFloat(MapCfg.EdgeSize, out float e)) edge = e;
        var square = new MapSquare(radius, edge);
        if (!square.IsValid)
        {
            problem = $"World Size {radius:0.###} / Edge Size {edge:0.###} is not a valid size (World Size above 0, Edge Size 0 or more); the world's own size ({g.WorldRadius:0.###} / {g.EdgeSize:0.###}) is used.";
            return FromGeometry(g);
        }
        return square;
    }

    /// <summary><see cref="Resolve(MapCfg, out string?)"/> without the message.</summary>
    public static MapSquare Resolve(MapCfg cfg) => Resolve(cfg, out _);
}
