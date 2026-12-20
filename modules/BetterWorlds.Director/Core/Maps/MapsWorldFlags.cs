using System;
using System.Threading;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>On-disk form of <see cref="MapsWorldFlags"/> (<c>maps_worldgen.json</c>, one per world, a synced worldgen file).</summary>
[Serializable]
public class MapsWorldFlagsFile
{
    /// <summary>Where the world has no heat map (no cold map), the Ashlands (the Deep North) follow the painted biome map (BetterWorlds 0.11.2 and later).</summary>
    public bool HazardsFollowBiomeMap;
    /// <summary>An Expand World Data biome painted on the biome map brings its own altitude modifiers (BetterWorlds 0.11.2 and later).</summary>
    public bool EwdBiomeHeights;
    /// <summary>lavamap.png decides where the Ashlands ground is lava (BetterWorlds 0.11.2 and later).</summary>
    public bool LavaMap;
    /// <summary>The Better Continents 10 terrain keys of heightmap.cfg (Heightmap Blend / Add / Mask / Override All / Alpha, the rough map, Mountain and Mistlands Noise, Mountains Allowed At Center,
    /// Map Edge Drop-off, Rivers, the gaps) and roughmap.png apply (BetterWorlds 0.11.2 and later; false for a world upgraded from Better Continents: its exported heights already hold them).</summary>
    public bool BcTerrainKeys;
    /// <summary>Better Continents' other map files (spawn, vegetation, paint, moss and terrain maps, the location exclusion mask) apply, each only when the file is there.</summary>
    public bool BcMaps;
    /// <summary>The <c>Biome precision</c> key of heightmap.cfg applies.</summary>
    public bool BiomePrecision;
    /// <summary>The 1 m same-prefab vegetation guard (Better Continents' twin guard) is on.</summary>
    public bool TwinGuard;
    /// <summary>The edge part of heightmap.cfg's <c>Map Edge Drop-off = false</c> applies: no ship push, no edge kill, no edge water, no edge wind (the height part follows <see cref="BcTerrainKeys"/>).</summary>
    public bool BcEdgeKey;
    public string Note = "World-creation setting for this world, written once when the world was first loaded. A world made before BetterWorlds 0.11.2 keeps false here, so its terrain and hazards stay as they were.";
}

/// <summary>
/// The worldgen rules a world was CREATED with, for the changes that would move the terrain or the hazards of a world that already exists (CONTRACT 0.11.2 format 2). Written once, the first time a world loads,
/// into its profile (<c>maps_worldgen.json</c>, as <c>oceans_worldgen.json</c> does for the poles): a world created now gets every rule on; a world that existed before gets them off and keeps them off, so
/// nothing about it changes. Synced to clients with the world's other worldgen files. Immutable; published by the maps core when a world's config loads, read by BetterLands and BetterOceans.
/// </summary>
public sealed class MapsWorldFlags
{
    public const string FileName = "maps_worldgen.json";

    /// <summary>The rules of a world that existed before 0.11.2 (and of the menu, a Better Continents world, a client whose server sent no file).</summary>
    public static readonly MapsWorldFlags Legacy = new(false, false, false);

    /// <summary>The rules a world created now gets.</summary>
    public static readonly MapsWorldFlags NewWorld = new(true, true, true, true, true, true, true, true);

    public readonly bool HazardsFollowBiomeMap;
    public readonly bool EwdBiomeHeights;
    public readonly bool LavaMap;
    /// <summary>CONTRACT-BC format 6: the Better Continents 10 terrain keys of heightmap.cfg and roughmap.png apply.</summary>
    public readonly bool BcTerrainKeys;
    /// <summary>CONTRACT-BC format 6b: Better Continents' other map files apply (each only when it is there).</summary>
    public readonly bool BcMaps;
    /// <summary>CONTRACT-BC format 6b: the <c>Biome precision</c> key applies.</summary>
    public readonly bool BiomePrecision;
    /// <summary>CONTRACT-BC format 6b: the 1 m same-prefab vegetation guard is on.</summary>
    public readonly bool TwinGuard;
    /// <summary>CONTRACT-BC format 6b (agent I): <c>Map Edge Drop-off = false</c> takes the world's edge away (ship push, edge kill, edge water, edge wind). On for a new world and for a world upgraded from
    /// Better Continents (an edgeless BC world stays edgeless); the height part of the key stays with <see cref="BcTerrainKeys"/>.</summary>
    public readonly bool BcEdgeKey;

    /// <summary>The three rules of 0.11.2's first round; the Better Continents parity rules off.</summary>
    public MapsWorldFlags(bool hazardsFollowBiomeMap, bool ewdBiomeHeights, bool lavaMap)
        : this(hazardsFollowBiomeMap, ewdBiomeHeights, lavaMap, false, false, false, false)
    {
    }

    /// <summary>The 0.11.2 rules of agent L's round; <see cref="BcEdgeKey"/> off.</summary>
    public MapsWorldFlags(bool hazardsFollowBiomeMap, bool ewdBiomeHeights, bool lavaMap, bool bcTerrainKeys, bool bcMaps, bool biomePrecision, bool twinGuard)
        : this(hazardsFollowBiomeMap, ewdBiomeHeights, lavaMap, bcTerrainKeys, bcMaps, biomePrecision, twinGuard, false)
    {
    }

    public MapsWorldFlags(bool hazardsFollowBiomeMap, bool ewdBiomeHeights, bool lavaMap, bool bcTerrainKeys, bool bcMaps, bool biomePrecision, bool twinGuard, bool bcEdgeKey)
    {
        HazardsFollowBiomeMap = hazardsFollowBiomeMap;
        EwdBiomeHeights = ewdBiomeHeights;
        LavaMap = lavaMap;
        BcTerrainKeys = bcTerrainKeys;
        BcMaps = bcMaps;
        BiomePrecision = biomePrecision;
        TwinGuard = twinGuard;
        BcEdgeKey = bcEdgeKey;
    }

    private static MapsWorldFlags current = Legacy;

    /// <summary>The rules of the loaded world (<see cref="Legacy"/> at the menu). Safe on any thread.</summary>
    public static MapsWorldFlags Current => Volatile.Read(ref current);

    public static void Publish(MapsWorldFlags? flags) => Volatile.Write(ref current, flags ?? Legacy);

    public override string ToString() => $"hazards follow the biome map {On(HazardsFollowBiomeMap)}, EWD biome heights {On(EwdBiomeHeights)}, lava map {On(LavaMap)}, " +
                                         $"Better Continents terrain keys {On(BcTerrainKeys)}, Better Continents maps {On(BcMaps)}, biome precision {On(BiomePrecision)}, twin guard {On(TwinGuard)}, " +
                                         $"Better Continents edge key {On(BcEdgeKey)}";

    private static string On(bool b) => b ? "on" : "off";

    /// <summary>
    /// The decision for a world, pure: the file's text when it has one, else whether the world is being created now. <paramref name="write"/> is the text to store (null: leave the file alone); a host stores it
    /// so the decision can never change under the world. A NEW world always takes the new rules and stores them, over any copy it adopted from the templates (a template copy of an old world's file must not
    /// turn them off). A remote client reads the server's file and never writes.
    /// </summary>
    public static MapsWorldFlags Decide(string? fileText, bool isNewWorld, bool remoteClient, out string? write, out string? problem)
    {
        write = null;
        problem = null;
        if (remoteClient)
        {
            if (fileText == null) return Legacy;            // a server that sent none (an older BetterWorlds, or a world it made before 0.11.2)
            return Parse(fileText, out problem) ?? Legacy;
        }
        if (isNewWorld)
        {
            write = BetterJson.ToJson(new MapsWorldFlagsFile { HazardsFollowBiomeMap = true, EwdBiomeHeights = true, LavaMap = true, BcTerrainKeys = true, BcMaps = true, BiomePrecision = true, TwinGuard = true, BcEdgeKey = true }, true);
            return NewWorld;
        }
        if (fileText != null)
        {
            MapsWorldFlags? parsed = Parse(fileText, out problem);
            if (parsed != null) return parsed;
            return Legacy;                                   // a damaged file: the old rules, and the file is left for a person to look at
        }
        write = BetterJson.ToJson(new MapsWorldFlagsFile(), true);
        return Legacy;
    }

    private static MapsWorldFlags? Parse(string text, out string? problem)
    {
        problem = null;
        if (BetterJson.TryDeserialize<MapsWorldFlagsFile>(text, out var file, out string? error) && file != null)
            return new MapsWorldFlags(file.HazardsFollowBiomeMap, file.EwdBiomeHeights, file.LavaMap, file.BcTerrainKeys, file.BcMaps, file.BiomePrecision, file.TwinGuard,
                                      file.BcEdgeKey);     // (a field the file does not have reads false)
        problem = $"{FileName} could not be read ({error}); the rules of a world made before BetterWorlds 0.11.2 apply.";
        return null;
    }

    /// <summary>
    /// Reads (and on a host, the first time, writes) the loaded world's rules and publishes them. Main thread, from the maps core's <c>OnWorldConfigLoaded</c> (before BetterLands and BetterOceans load: the file
    /// goes to the world's folder while the world's worldgen files are not yet frozen). Never throws.
    /// </summary>
    internal static MapsWorldFlags ResolveForWorld(string worldName)
    {
        try
        {
            string? text = WorldConfigStore.ReadText(FileName);
            bool remote = WorldConfigStore.IsRemoteClient;
            bool isNew = WorldConfigStore.IsNewWorld;
            MapsWorldFlags flags = Decide(text, isNew, remote, out string? write, out string? problem);
            if (problem != null) MapLog.Warn("[Maps] " + problem);
            if (write != null && WorldConfigStore.ActiveWorldDir != null)
            {
                if (WorldConfigStore.WriteText(FileName, write))
                    MapLog.Info($"[Maps] World '{worldName}': saved its worldgen rules into its profile ({flags}){(isNew ? " (new world)" : " (a world made before BetterWorlds 0.11.2: they stay off)")}.");
            }
            Publish(flags);
            return flags;
        }
        catch (Exception ex)
        {
            MapLog.Warn($"[Maps] The worldgen rules of this world could not be read ({ex.Message}); the rules of a world made before BetterWorlds 0.11.2 apply.");
            Publish(Legacy);
            return Legacy;
        }
    }
}
