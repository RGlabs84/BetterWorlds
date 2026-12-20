// Smoke B fixes F1, F2, F3 (2026-10-19): the pure decisions about an alias ZoneLocation (the clone of a donor that a table row gets, DungeonSites.EnsureAlias). Internal; nothing public changes.
using System;

namespace BetterWorlds.Dungeons.Rules;

internal static class AliasRules
{
    // ---- F1: the limits of an alias. A table dungeon is PLACED by hand (a pin, a "place" row, an install), so the ground rules of its donor (a Crypt3 wants BlackForest) must not apply: the
    // Director's zone regenerator checks the location in a zone against the biome, the altitude and the terrain delta (ZoneRegenerator.LocationProblem) and leaves a zone alone that
    // "no longer fits". Only the ALIAS is made permissive; the donor's own entry is never touched.

    /// <summary>Heightmap.Biome.All (Meadows | Swamp | Mountain | BlackForest | Plains | AshLands | DeepNorth | Ocean | Mistlands).</summary>
    internal const int BiomeAll = 895;
    /// <summary>Heightmap.BiomeArea.Everything (DgReal checks both enum values against the real game assembly).</summary>
    internal const int BiomeAreaEverything = 3;
    internal const float AltitudeMin = -10000f;
    internal const float AltitudeMax = 10000f;
    internal const float TerrainDeltaMin = 0f;
    internal const float TerrainDeltaMax = 10000f;

    // ---- F3: an alias is never placed by the game's random pass and never scaled. Its quantity is 0 at rest. The Locations module's pin pass and its seeder both take only a location with a
    // quantity (LocationMapPass.RunAtGeneration: enabled and quantity != 0), so for the span of one ClearNonPlacedLocations (our Priority.First prefix opens it, our Priority.Last postfix closes
    // it, after the Locations module's postfix has pinned, seeded and skipped) the alias has quantity 1; and it is flagged centerFirst in that span, which the Locations module's
    // QuantityScale.IsOrdinary reads as "not scaled" (the start temple's flag), so that module's area scaling can never multiply it. The game's generator reads the counts only after the
    // postfixes, when the alias is back at 0.

    /// <summary>The alias's m_quantity: 1 while the pin and seed passes of a ClearNonPlacedLocations may take it, else 0 (only pins, seeds, the reconcile and Place put it in the world).</summary>
    internal static int Quantity(bool passWindowOpen) => passWindowOpen ? 1 : 0;

    /// <summary>The alias's m_centerFirst: set only while the window is open (so a count scaler leaves the alias alone), never at rest.</summary>
    internal static bool CenterFirst(bool passWindowOpen) => passWindowOpen;

    // ---- F2: when may the table's aliases be put in the game's name table? Only after ZoneSystem.SetupLocations has run in THIS ZoneSystem: before it, the game has not gathered its location
    // lists (a donor in a later list is missing: a false "donor not registered" warning), and SetupLocations itself would report each early alias as a duplicate of its donor ("Duplicate locations
    // found ... Conflicting hash" at ERROR level). The SetupLocations postfix, the ClearNonPlacedLocations prefix and the Load postfix mark the gate; a table (re)load registers only through it.

    internal sealed class SetupGate
    {
        private WeakReference? done;      // (weak: the gate must not keep a world's ZoneSystem alive)

        /// <summary>SetupLocations has run (a patch that runs after it saw this ZoneSystem).</summary>
        internal void SetupRan(object? zoneSystem) => done = zoneSystem == null ? null : new WeakReference(zoneSystem);

        /// <summary>Whether a table load may register the aliases now: only in the very ZoneSystem that SetupLocations filled (a new world's ZoneSystem is a new object and waits for its own).</summary>
        internal bool MayRegister(object? zoneSystem) => zoneSystem != null && done != null && ReferenceEquals(done.Target, zoneSystem);

        internal void Reset() => done = null;
    }
}
