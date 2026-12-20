// The few places where the sector code meets the rest of the Director (the geometry record and the Better Continents check). Kept apart so the rest of the sector files only need the game.

using System;

namespace BetterWorlds.Director.Core;

internal static class SectorGlue
{
    /// <summary>
    /// Whether BetterWorlds looks after this session's sectors. Better Continents 10 runs a world of its own (a legacy Better Continents world while its plugin is installed) with its
    /// own WorldSectors, which patches the same game methods: BetterWorlds stays out of it. A legacy world whose plugin is missing is not run by anyone, so BetterWorlds still
    /// protects its save (a wide save is read with the wide map).
    /// </summary>
    internal static bool Owned()
    {
        try
        {
            return !(WorldConfigStore.IsLegacyWorld && LegacyContinents.PluginInstalled);
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>The world.json "Sectors" member the geometry carries (null: not recorded, the radius decides).</summary>
    internal static string? RecordOf(WorldGeometry g) => g.Sectors;
}
