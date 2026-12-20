// Portions derived from Better Continents 10 (WorldSectors.cs, tools/sector-tests/DESIGN.md), LGPL-2.1, by Wubarrk. Adapted for BetterWorlds: the sector maps are
// chosen per world (SectorScheme), recorded in the save and in world.json, and the patches are one group of WorldSize.
//
// The game files every object under a sector, one per 64 m zone, in an array of 512 x 512 sectors (zones -256 to 255, out to about +-16.4 km from the centre), and
// saves them in chunks of 8 x 8 zones named after that array. ZoneSystem.SectorToIndex answers sector 0 for every zone outside it, so everything beyond about
// 16.35 km shares one list, which a server then sends to every client that comes near, and one save chunk. WorldSectors gives a world that reaches past that a
// sector and a save chunk of its own for every zone it can have, on the server and on the clients:
//
//   wide  Better Continents 10's map, exactly: zones -1024 to 1023 (-65.6 km to 65.5 km). A wide Better Continents save loads unchanged.
//   x16   a map sized to the world, for worlds past 65.5 km (to 100 km and beyond): 16 x 16 zones to a save chunk.
//
// See SectorScheme for how a save records which one it was written with, and tools/sector-tests (BC10) / scratchpad sectors/ for the offline proofs.
//
// What is patched (the "sectors" group of WorldSize, only while a world needs it; a vanilla-size world keeps the game's own code, byte for byte):
//   - the five functions that turn a zone into a sector, a sector into a chunk, and a chunk into its zones (SectorScheme),
//   - the array's allocation (ZDOMan.ResetSectorArray),
//   - the three save-planning methods of ZDOMan (GetSaveClonePerChunk, AddObjectsPerChunk, DecideChunkSize), whose chunk and sector counts are constants of
//     their code, which a transpiler rewrites (SectorTranspilers); and, for x16, a postfix that adds the marker chunk to the first save,
//   - Utils.SmallPosition, which writes an object at y = 0 (every zone's _ZoneCtrl) in two shorts and, when one of its coordinates is not a short and the other
//     is whole, clamps it to 20,000 m (SmallPositionPatch).
// All of them are patched or none: a hook that cannot be patched (another mod changed the method) is logged with its name and the others are taken off again.
//
// Bound for good, inert unless they have something to do (the game's own code is not changed by them): ChunkSaveMapping.Load (what a save's chunk list proves),
// ZDOMan.LoadChunks (a save made with the game's sectors is converted, an x16 save is checked), the ZDOMan constructor and ShutDown (a session's state), and
// FejdStartup.ShowConnectError (why a world was not loaded).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>The "sectors" group of <see cref="WorldSize"/>: switches <see cref="WorldSectors"/> to the world's map. Found by itself on the first Apply.</summary>
internal sealed class SectorsGroup : IWorldSizeGroupInfo
{
    public string Name => "sectors";
    public int Order => WorldSize.OrderSectors;
    public bool Active => !WorldSectors.Active.IsVanilla;
    public string Detail => WorldSectors.Detail;
    public bool Update(Harmony harmony, WorldGeometry g) => WorldSectors.Update(harmony, g);
}

internal static partial class WorldSectors
{
    // ---- state ----------------------------------------------------------------------------------------------------------

    /// <summary>The map the game runs on now: the patches are on for it (vanilla: the game's own).</summary>
    internal static SectorScheme Active { get; private set; } = SectorScheme.Vanilla;

    /// <summary>What the world's size and world.json ask for (before the save has its say).</summary>
    internal static SectorScheme Requested { get; private set; } = SectorScheme.Vanilla;

    /// <summary>
    /// <see cref="Requested"/> is what world.json's Sectors member says (a token, or "x16"), not what the radius derives. A map the record names is the world's own and a save that does not
    /// fit it is refused; a derived one is only a guess for a world that has no record (an upgraded Better Continents world), so a save without the marks of an x16 map is read as wide instead.
    /// </summary>
    internal static bool RequestedFromRecord { get; private set; }

    /// <summary>The loaded save's chunks prove a map, which the world keeps whatever world.json says, until the session ends.</summary>
    internal static SectorScheme? ForcedBySave { get; private set; }

    /// <summary>The map the transpilers rewrite for (set while the hooks are patched; Harmony runs them again whenever any patch of those methods changes).</summary>
    internal static SectorScheme Patching { get; private set; } = SectorScheme.Vanilla;

    /// <summary>A few words for the log line and the Utilities tab: "wide, 2048 x 2048 sectors, 32 MB", or empty for the game's own.</summary>
    internal static string Detail => Active.IsVanilla ? "" : $"{Active.Token}, {Active.Width} x {Active.Width} sectors, {Active.ArrayBytes(IntPtr.Size) / 1048576} MB" + (ForcedBySave != null ? ", by the save" : "");

    /// <summary>Whether BetterWorlds looks after this session's sectors: not while Better Continents 10 runs the world (its own WorldSectors does). Tests set it.</summary>
    internal static Func<bool> OwnedTest = SectorGlue.Owned;

    internal static bool Owned => OwnedTest();

    // ---- the group -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// <see cref="SectorsGroup.Update"/>: the map of the world <paramref name="g"/> (what its world.json records, or what its radius gives) is patched in and the
    /// live ZDOMan's array made for it; for the vanilla size it is taken off. A map the loaded save proved stays. True when it switched something.
    /// </summary>
    internal static bool Update(Harmony harmony, WorldGeometry g)
    {
        // Better Continents 10 has its own observers of the game's load for the same maps: off while BetterWorlds looks after the session, back for a Better Continents world.
        SectorBc10Guard.Sync(harmony, Owned);
        var record = SectorGlue.RecordOf(g);
        var target = SectorScheme.Resolve(record, g.TotalRadius, out var note);
        if (note != null)
            NoteOnce("record:" + note, "Sectors: " + note + ".");
        string text = (record ?? "").Trim();
        return Use(harmony, target, g.TotalRadius, recorded: note == null && text.Length > 0 && !string.Equals(text, "auto", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>What <see cref="Update"/> does for a map it has resolved (the offline tests drive this directly for the maps a world.json size cannot ask for).</summary>
    internal static bool Use(Harmony harmony, SectorScheme target, float totalRadius, bool recorded = true)
    {
        Requested = target;
        RequestedFromRecord = recorded;
        var want = target;
        if (ForcedBySave is { } forced)
        {
            if (!SameScheme(forced, target))
                NoteOnce($"forced:{forced.Token}:{target.Token}", $"Sectors: this world's save was written with {forced.Token} sectors, so it keeps them (world.json and the size say {target.Token}).", warn: !target.IsVanilla);
            want = forced;
        }
        bool changed = Switch(harmony, want);
        // A world that cannot use the sectors it needs: for x16 there is no other way to read or write its save, so the world is not loaded (the host's only; a client
        // runs on the game's sectors, which costs it speed, nothing else).
        if (!SameScheme(Active, want) && want.Kind == SectorKind.X16 && ZNet.instance is { } net && net.IsServer())
            RefuseToLoad($"BetterWorlds: this world needs {want.Token} sectors (a radius of {totalRadius:0} m), which could not be turned on, so it is not loaded and nothing is saved: " + SwitchProblem());
        return changed;
    }

    /// <summary>The value for a new world's world.json "Sectors" member (frozen with the world): "vanilla", "wide" or "x16-N".</summary>
    internal static string RecordFor(WorldGeometry g) => SectorScheme.RecordFor(g.TotalRadius);

    internal static bool SameScheme(SectorScheme a, SectorScheme b) => string.Equals(a.Token, b.Token, StringComparison.Ordinal);

    private static readonly HashSet<string> noted = new();

    private static void NoteOnce(string key, string text, bool warn = true)
    {
        if (!noted.Add(key))
            return;
        if (warn)
            WorldSize.Log.Warn(text);
        else
            WorldSize.Log.Info(text);
    }

    // ---- switching ---------------------------------------------------------------------------------------------------------

    private static string lastProblem = "see the log for the patch that failed";

    private static string SwitchProblem() => lastProblem;

    /// <summary>
    /// On, off, or another map. The sectors an existing game holds are not moved: a change comes only while no object is in them (the main menu, a client before
    /// the server's objects arrive, a server before its world loads), or it is left for the next session. False when nothing was switched.
    /// </summary>
    private static bool Switch(Harmony harmony, SectorScheme want)
    {
        if (SameScheme(Active, want))
            return false;
        if (!CanSwitch())
        {
            lastProblem = "the world's objects are loaded already";
            NoteOnce("stay:" + want.Token, $"Sectors: the world's objects are loaded, so the sectors stay as they are ({Active.Token}, not {want.Token}) until the next session.");
            return false;
        }
        if (!Active.IsVanilla && !Unpatch(harmony))
        {
            lastProblem = "the sectors in use could not be taken off";
            WorldSize.Log.Error($"Sectors: {Active.Token} could not be taken off, so they stay on until the next session.");
            return false;
        }
        if (!Active.IsVanilla)
        {
            Active = SectorScheme.Vanilla;
            Patching = SectorScheme.Vanilla;
        }
        if (want.IsVanilla)
        {
            ResizeLive();
            WorldSize.Log.Info("Sectors: " + SectorScheme.Vanilla.Describe(IntPtr.Size) + ".");
            return true;
        }
        Patching = want;
        if (!TryPatch(harmony, want))
        {
            Patching = SectorScheme.Vanilla;
            ResizeLive();
            WorldSize.Log.Error("Sectors: the world runs on the game's own sectors: objects beyond 16.4 km share one sector, as before.");
            return false;
        }
        Active = want;
        if (!SelfCheck(want))
        {
            // The game's functions do not answer as the map says (another mod changed them after the patch, or a patch did not take): nothing may be filed on that.
            lastProblem = "the game's sector functions do not answer for the map after they were patched";
            WorldSize.Log.Error($"Sectors: after patching, the game's sector functions do not answer for {want.Token}; the patches are taken off again and the world runs on the game's own sectors.");
            Unpatch(harmony);
            Active = SectorScheme.Vanilla;
            Patching = SectorScheme.Vanilla;
            ResizeLive();
            return false;
        }
        ResizeLive();
        WorldSize.Log.Info("Sectors: " + want.Describe(IntPtr.Size) + ".");
        return true;
    }

    /// <summary>
    /// Asks the game's own functions, patched in a moment ago, about a few zones and sectors and compares with the map: a patch that did not take, or one a later mod changed the answer of,
    /// is found here instead of in a save. (Utils.SmallPosition is not asked: it needs the engine.)
    /// </summary>
    internal static bool SelfCheck(SectorScheme map)
    {
        try
        {
            int first = map.FirstZone, last = map.LastZone;
            var zones = new (int, int)[] { (0, 0), (300, -300), (-257, 256), (first, first), (last, last), (first + 40, last - 40), (-249, -251), (last, first + 20), (700, 700), (-700, 5) };
            foreach (var (zx, zy) in zones)
            {
                if (zx < first || zx > last || zy < first || zy > last)
                    continue;
                uint expected = map.SectorToIndex(zx, zy);
                if (ZoneSystem.SectorToIndex(zx, zy).Sector != expected)
                    return false;
                var index = new ZoneSystem.SectorIndex(expected);
                var chunk = ZoneSystem.GetZonesChunk(index);
                if (chunk.Chunk != map.Chunk(expected) || chunk.m_chunkSize != 0)
                    return false;
                if (ZoneSystem.GetZoneFromChunk(chunk) != map.ZoneFromChunk(chunk.Chunk))
                    return false;
                if (expected != 0)
                {
                    var back = ZoneSystem.IndexToSector(expected);
                    var want = map.IndexToSector(expected);
                    if (back.x != want.x || back.y != want.y)
                        return false;
                }
                if (ZoneSystem.IndicesToIndex(expected % (uint)map.Width, expected / (uint)map.Width).Sector != expected)
                    return false;
            }
            // outside the array, and past it
            return ZoneSystem.SectorToIndex(first - 1, 0).Sector == 0 && ZoneSystem.SectorToIndex(0, last + 1).Sector == 0
                   && ZoneSystem.IndicesToIndex((uint)map.Width, 0).Sector == 0 && ZoneSystem.IndicesToIndex(0, (uint)map.Width).Sector == 0;
        }
        catch (Exception e)
        {
            WorldSize.Log.Error($"Sectors: the self-check of the patched functions failed: {e.Message}");
            return false;
        }
    }

    /// <summary>True when no object is filed in the sector array, and no save is running.</summary>
    private static bool CanSwitch()
    {
        var man = ZDOMan.instance;
        if (man == null)
            return true;
        if (man.m_objectsByID.Count != 0 || man.m_portalObjects.Count != 0)
            return false;
        return !(ZNet.instance is { } net && net.m_saveThread is { IsAlive: true });
    }

    /// <summary>The live ZDOMan's array for the sectors now in use (it is empty: CanSwitch). One of the right size is kept: a 100 km world's array is 78 MB.</summary>
    private static void ResizeLive()
    {
        var man = ZDOMan.instance;
        if (man == null)
            return;
        if (man.m_objectsBySector is { } current && current.Length == Active.ArrayLength)
        {
            Array.Clear(current, 0, current.Length);
            return;
        }
        man.m_objectsBySector = new List<ZDO>[Active.ArrayLength];
    }

    // ---- a session ---------------------------------------------------------------------------------------------------------

    /// <summary>A ZDOMan is made (ZNet.Awake): nothing is known of its save yet.</summary>
    internal static void SessionStarts()
    {
        ForcedBySave = null;
        noted.Clear();
        SectorMessage.Pending = null;
    }

    /// <summary>
    /// The ZDOMan is shut down (logout, after the save thread was joined and the objects were released): what the last save made of the sectors goes with the world, and a switch that
    /// was refused while the objects were still there (the Director's Apply(Vanilla) came first) is made now. The Director's Apply(Vanilla) follows anyway.
    /// </summary>
    internal static void SessionEnds()
    {
        ForcedBySave = null;
        Guarded("ZDOMan.ShutDown", () => Switch(WorldSize.Harmony, Requested));
    }

    // ---- what a save's chunk list proves -----------------------------------------------------------------------------------

    /// <summary>
    /// The map a save's chunk list proves it was written with: an x16 save lists the marker chunk (a merged chunk on chunk row 0, which the game's planner never
    /// makes), a wide save has a chunk past the game's 64 x 64. Null for a list the game's own sectors could have written (and for an empty one).
    /// </summary>
    internal static SectorScheme? Prove(IEnumerable<ZoneSystem.ChunkIndex> chunks, out ZoneSystem.ChunkIndex witness)
    {
        witness = default;
        SectorScheme? wide = null;
        ZoneSystem.ChunkIndex wideWitness = default;
        foreach (var chunk in chunks)
        {
            if (chunk.m_chunkSize == SectorScheme.MarkerSize && (chunk.Chunk >> 8) == 0 && SectorScheme.TryX16(chunk.Chunk & 0xFF) is { } x16)
            {
                witness = chunk;
                return x16;
            }
            if (wide == null && SectorScheme.IsWideChunk(chunk.Chunk))
            {
                wide = SectorScheme.Wide;
                wideWitness = chunk;
            }
        }
        witness = wideWitness;
        return wide;
    }

    /// <summary>
    /// The loaded save's chunk list (ChunkSaveMapping.Load's postfix; before any object is placed). A save the sectors in use could not have written is read with the
    /// map it was written with, or the world is not loaded: on the wrong map every object would be filed under one chunk and saved under another.
    /// </summary>
    internal static void MappingLoaded(Harmony harmony, ChunkSaveMapping mapping)
    {
        if (!Owned)
            return;
        var chunks = mapping.Chunks.Keys.ToList();
        var proof = Prove(chunks, out var witness);
        if (proof != null)
        {
            if (SameScheme(Active, proof))
                return;
            ForcedBySave = proof;
            // A world with nothing recorded (a Better Continents world that was upgraded, or whose world.json is gone) is simply read as it was written; one that was set up for another map is not.
            var line = $"Sectors: the save has a chunk ({witness.Chunk & 0xFF}, {witness.Chunk >> 8}) of size {witness.m_chunkSize} which only {proof.Token} sectors write, so it was saved with them and is read with them" +
                (Active.IsVanilla ? "" : $"; the world was set up for {Active.Token}") + ".";
            if (Active.IsVanilla)
                WorldSize.Log.Info(line);
            else
                WorldSize.Log.Warn(line);
            if (!Switch(harmony, proof) || !SameScheme(Active, proof))
                RefuseToLoad(WrongSectorsMessage(proof, witness));
            return;
        }
        // Nothing proves a map. A save made with the game's sectors on a wide world is converted in LoadedChunks. An x16 world's save always has its marker (the first plan
        // writes it), so a list without it is not an x16 save: read with x16 numbers it would be saved twice over.
        if (Active.Kind == SectorKind.X16 && chunks.Count > 0 && !RequestedFromRecord)
        {
            // No record, only the radius: an upgraded Better Continents world past 65.4 km whose save has no wide chunk yet (nobody went beyond the game's 16 km), or one saved with the
            // game's own sectors. Its chunks are the game's, which the wide map numbers the same: it is read as wide (what Better Continents made it with), and converted if it needs to be.
            ForcedBySave = SectorScheme.Wide;
            WorldSize.Log.Warn($"Sectors: this world has no Sectors record and its radius would give {Active.Token}, but its save has none of the marks of that map ({chunks.Count} chunks, all the game's or Better Continents' own): it is read with the wide map " +
                $"(zones out to {SectorMap.LastZone * 64 + 32} m; objects beyond share sector 0, as under Better Continents).");
            if (!Switch(harmony, SectorScheme.Wide) || Active != SectorScheme.Wide)
                RefuseToLoad(WrongSectorsMessage(SectorScheme.Wide, chunks.First()));
        }
        else if (Active.Kind == SectorKind.X16 && chunks.Count > 0)
            RefuseToLoad($"BetterWorlds: this world is set up for {Active.Token} sectors, but its save has none of their marks: it was not written with them (its {chunks.Count} chunks are the game's or Better Continents'), so it is not loaded and nothing is saved over it. " +
                "world.json of a world is fixed when the world is created; restore the world's own world.json, or remove its Sectors line.");
    }

    private static string WrongSectorsMessage(SectorScheme proof, ZoneSystem.ChunkIndex witness)
    {
        var world = ZNet.World?.m_name ?? "?";
        return $"BetterWorlds: the world '{world}' was saved with {proof.Token} sectors (its save has a chunk ({witness.Chunk & 0xFF}, {witness.Chunk >> 8}) of size {witness.m_chunkSize}), which could not be turned on, " +
               "so it is not loaded, and nothing is saved over it: on any other sectors every object would be saved twice or not at all. The log names the patch that failed.";
    }

    // ---- not loading a world -----------------------------------------------------------------------------------------------

    /// <summary>
    /// The world cannot be read or saved safely. The game's own way to stop is its load error (ZNet.m_loadError): the game then saves nothing ("Skipping world save"),
    /// and a game that runs the world goes back to the menu (Game.FixedUpdate: "World load failed, exiting without save"), where the message is shown. A dedicated server
    /// does not stop by itself: it would run a world nobody could save, so it stops here.
    /// </summary>
    internal static void RefuseToLoad(string message)
    {
        WorldSize.Log.Error(message);
        SectorMessage.Pending = message;
        ZNet.m_loadError = true;
        try
        {
            BetterWorldsDirector.Instance?.StartCoroutine(StopAfterRefusal());
        }
        catch (Exception e)
        {
            WorldSize.Log.Warn($"Sectors: could not stop the session cleanly: {e.Message}");
        }
    }

    private static IEnumerator StopAfterRefusal()
    {
        yield return null;
        var net = ZNet.instance;
        if (net != null && net.IsDedicated())
        {
            WorldSize.Log.Error("Sectors: stopping the dedicated server because the world was not loaded (see the error above).");
            Application.Quit(1);
            yield break;
        }
        ZNet.m_connectionStatus = ZNet.ConnectionStatus.ErrorConnectFailed;
        Game.instance?.Logout(save: false);
    }

    // ---- the patches ----------------------------------------------------------------------------------------------------------

    private sealed class Hook
    {
        internal readonly string Name;
        internal readonly Func<MethodBase?> Target;
        internal readonly Type Host;
        internal readonly string? Prefix, Postfix, Transpiler;
        /// <summary>Only for this kind of map (null: any).</summary>
        internal readonly SectorKind? Only;

        internal Hook(string name, Func<MethodBase?> target, Type host, string? prefix = null, string? postfix = null, string? transpiler = null, SectorKind? only = null)
        {
            Name = name;
            Target = target;
            Host = host;
            Prefix = prefix;
            Postfix = postfix;
            Transpiler = transpiler;
            Only = only;
        }

        internal PatchPart Part() => new(Target, Host, Prefix, Postfix, Transpiler);

        internal bool AppliesTo(SectorScheme scheme) => Only == null || Only == scheme.Kind;
    }

    private static MethodBase? Zone(string name, params Type[] arguments) => AccessTools.Method(typeof(ZoneSystem), name, arguments.Length == 0 ? null : arguments);
    private static MethodBase? Man(string name) => AccessTools.Method(typeof(ZDOMan), name);

    private static readonly Hook[] Hooks =
    {
        new("ZoneSystem.SectorToIndex", () => Zone(nameof(ZoneSystem.SectorToIndex), typeof(int), typeof(int)), typeof(WorldSectors), prefix: nameof(SectorToIndexPrefix)),
        new("ZoneSystem.IndicesToIndex", () => Zone(nameof(ZoneSystem.IndicesToIndex), typeof(uint), typeof(uint)), typeof(WorldSectors), prefix: nameof(IndicesToIndexPrefix)),
        new("ZoneSystem.IndexToSector", () => Zone(nameof(ZoneSystem.IndexToSector)), typeof(WorldSectors), prefix: nameof(IndexToSectorPrefix)),
        new("ZoneSystem.GetZonesChunk", () => Zone(nameof(ZoneSystem.GetZonesChunk)), typeof(WorldSectors), prefix: nameof(GetZonesChunkPrefix)),
        new("ZoneSystem.GetZoneFromChunk", () => Zone(nameof(ZoneSystem.GetZoneFromChunk)), typeof(WorldSectors), prefix: nameof(GetZoneFromChunkPrefix)),
        new("ZDOMan.ResetSectorArray", () => Man(nameof(ZDOMan.ResetSectorArray)), typeof(WorldSectors), prefix: nameof(ResetSectorArrayPrefix)),
        new("ZDOMan.GetSaveClonePerChunk", () => Man(nameof(ZDOMan.GetSaveClonePerChunk)), typeof(WorldSectors), transpiler: nameof(GetSaveClonePerChunkTranspiler)),
        new("ZDOMan.AddObjectsPerChunk", () => Man(nameof(ZDOMan.AddObjectsPerChunk)), typeof(WorldSectors), transpiler: nameof(AddObjectsPerChunkTranspiler)),
        new("ZDOMan.DecideChunkSize", () => Man(nameof(ZDOMan.DecideChunkSize)), typeof(WorldSectors), transpiler: nameof(DecideChunkSizeTranspiler)),
        new("Utils.SmallPosition", () => AccessTools.Method(typeof(global::Utils), nameof(global::Utils.SmallPosition)), typeof(SmallPositionPatch), prefix: nameof(SmallPositionPatch.Prefix)),
        new("ZDOMan.GetSaveClonePerChunk (marker)", () => Man(nameof(ZDOMan.GetSaveClonePerChunk)), typeof(WorldSectors), postfix: nameof(MarkerPostfix), only: SectorKind.X16),
    };

    /// <summary>For the offline tests and the static checker: each hook's name, the game method it patches, its patch methods, and the kind of map it is for (null: any).</summary>
    internal static IEnumerable<(string Name, MethodBase? Target, MethodInfo? Prefix, MethodInfo? Postfix, MethodInfo? Transpiler, SectorKind? Only)> HookList() =>
        Hooks.Select(h => (h.Name, h.Target(), PatchMethod(h.Host, h.Prefix), PatchMethod(h.Host, h.Postfix), PatchMethod(h.Host, h.Transpiler), h.Only));

    private static MethodInfo? PatchMethod(Type host, string? name) => name == null ? null : AccessTools.Method(host, name);

    // All or none: half of these patches would file an object under one sector and look for it in another.
    private static bool TryPatch(Harmony harmony, SectorScheme scheme)
    {
        var done = new List<Hook>();
        Hook? failing = null;
        try
        {
            foreach (var hook in Hooks)
            {
                if (!hook.AppliesTo(scheme))
                    continue;
                failing = hook;
                hook.Part().Patch(harmony);
                done.Add(hook);
            }
            return true;
        }
        catch (Exception e)
        {
            var name = failing?.Name ?? "?";
            lastProblem = $"{name} could not be patched ({e.Message})";
            WorldSize.Log.Error($"Sectors: could not patch {name} ({(e.InnerException ?? e).Message}); the patches of the others are taken off again.");
            if (failing != null)
                done.Add(failing);
            foreach (var hook in done)
                try
                {
                    hook.Part().Unpatch(harmony);
                }
                catch (Exception undo)
                {
                    WorldSize.Log.Error($"Sectors: could not take the patch off {hook.Name}: {undo.Message}");
                }
            return false;
        }
    }

    /// <summary>For the offline tests: called with a hook's name before its patch is taken off (one that throws is a hook that cannot be).</summary>
    internal static Action<string>? BeforeUnpatch;

    // Takes every patch off. False when one could not be: the others are patched again, so that what stays is all of it, the sectors as they were, never half of them.
    private static bool Unpatch(Harmony harmony)
    {
        var removed = new List<Hook>();
        bool failed = false;
        foreach (var hook in Hooks)
        {
            if (!hook.AppliesTo(Active))
                continue;
            try
            {
                BeforeUnpatch?.Invoke(hook.Name);
                hook.Part().Unpatch(harmony);
                removed.Add(hook);
            }
            catch (Exception e)
            {
                failed = true;
                WorldSize.Log.Error($"Sectors: could not take the patch off {hook.Name}: {e.Message}");
            }
        }
        if (failed)
            foreach (var hook in removed)
                try
                {
                    hook.Part().Patch(harmony);
                }
                catch (Exception e)
                {
                    WorldSize.Log.Error($"Sectors: could not patch {hook.Name} again: {e.Message}");
                }
        return !failed;
    }

    // ---- the bound-for-good patches -------------------------------------------------------------------------------------------

    [HarmonyPatch(typeof(ChunkSaveMapping), nameof(ChunkSaveMapping.Load))]
    private static class MappingLoadPatch
    {
        private static void Postfix(ChunkSaveMapping __instance) => Guarded("ChunkSaveMapping.Load", () => MappingLoaded(WorldSize.Harmony, __instance));
    }

    [HarmonyPatch(typeof(ZDOMan), nameof(ZDOMan.LoadChunks))]
    private static class LoadChunksPatch
    {
        private static void Postfix(ZDOMan __instance) => Guarded("ZDOMan.LoadChunks", () => LoadedChunks(__instance));
    }

    [HarmonyPatch(typeof(ZDOMan), MethodType.Constructor, new[] { typeof(int) })]
    private static class ConstructorPatch
    {
        private static void Postfix() => SessionStarts();
    }

    [HarmonyPatch(typeof(ZDOMan), nameof(ZDOMan.ShutDown))]
    private static class ShutDownPatch
    {
        private static void Postfix() => SessionEnds();
    }

    [HarmonyPatch(typeof(FejdStartup), "ShowConnectError")]
    private static class ShowConnectErrorPatch
    {
        private static void Postfix(FejdStartup __instance)
        {
            var message = SectorMessage.Pending;
            if (message == null)
                return;
            SectorMessage.Pending = null;
            __instance.m_connectionFailedPanel.SetActive(true);
            __instance.m_connectionFailedError.text = message;
        }
    }

    // An exception in an observer must not stop the game's own load: it is logged, and the load goes on (the checks above are protection, not the load itself).
    private static void Guarded(string where, Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            WorldSize.Log.Error($"Sectors: {where}: {e}");
        }
    }

    // ---- the patches' bodies ----------------------------------------------------------------------------------------------------

    // The names of the game's parameters (ZoneSystem.SectorToIndex(int sectorX, int sectorY), IndicesToIndex(uint x, uint y), IndexToSector(uint index),
    // GetZonesChunk(SectorIndex sectorIndex), GetZoneFromChunk(ChunkIndex chunkIndex)): Harmony binds by name.
    private static bool SectorToIndexPrefix(int sectorX, int sectorY, ref ZoneSystem.SectorIndex __result)
    {
        __result = new ZoneSystem.SectorIndex(Active.SectorToIndex(sectorX, sectorY));
        return false;
    }

    private static bool IndicesToIndexPrefix(uint x, uint y, ref ZoneSystem.SectorIndex __result)
    {
        __result = new ZoneSystem.SectorIndex(Active.IndicesToIndex(x, y));
        return false;
    }

    private static bool IndexToSectorPrefix(uint index, ref Vector2s __result)
    {
        var (x, y) = Active.IndexToSector(index);
        __result = new Vector2s(x, y);
        return false;
    }

    private static bool GetZonesChunkPrefix(ZoneSystem.SectorIndex sectorIndex, ref ZoneSystem.ChunkIndex __result)
    {
        __result = new ZoneSystem.ChunkIndex(Active.Chunk(sectorIndex.Sector), 0);
        return false;
    }

    private static bool GetZoneFromChunkPrefix(ZoneSystem.ChunkIndex chunkIndex, ref (int x, int y) __result)
    {
        __result = Active.ZoneFromChunk(chunkIndex.Chunk);
        return false;
    }

    // The sector array at the size in use. The game makes a new one at the constructor, before every load and at the shutdown (three times at a start, of up to 84 MB): one of the right
    // size is cleared and kept instead (the game holds it nowhere else; ResetSectorArray is only ever "forget everything in the sectors").
    private static bool ResetSectorArrayPrefix(ref List<ZDO>[] ___m_objectsBySector)
    {
        int length = Active.ArrayLength;
        if (___m_objectsBySector is { } current && current.Length == length)
            Array.Clear(current, 0, length);
        else
            ___m_objectsBySector = new List<ZDO>[length];
        return false;
    }

    // The save planning, rewritten for the map being patched in (Patching): the transpilers run when the hook is patched, and again whenever any patch of those methods changes.
    private static IEnumerable<CodeInstruction> GetSaveClonePerChunkTranspiler(IEnumerable<CodeInstruction> instructions) => SectorTranspilers.GetSaveClonePerChunk(Patching, instructions);

    private static IEnumerable<CodeInstruction> AddObjectsPerChunkTranspiler(IEnumerable<CodeInstruction> instructions) => SectorTranspilers.AddObjectsPerChunk(Patching, instructions);

    private static IEnumerable<CodeInstruction> DecideChunkSizeTranspiler(IEnumerable<CodeInstruction> instructions) => SectorTranspilers.DecideChunkSize(Patching, instructions);

    /// <summary>
    /// x16: the first save that writes any chunk also writes the marker chunk (an empty file named for the world's chunk count), which is what tells a later load that this save
    /// was written with x16 sectors. It is written once: after that it is in the chunk list.
    /// </summary>
    private static void MarkerPostfix(ZDOMan __instance, ref List<Tuple<ZoneSystem.ChunkIndex, List<ZDO>>> __result)
    {
        try
        {
            AddMarker(__instance, __result, Active);
        }
        catch (Exception e)
        {
            WorldSize.Log.Error($"Sectors: could not add the x16 marker chunk to the save: {e}");
        }
    }

    /// <summary>Adds the marker chunk to a save plan when the plan writes anything and the chunk list does not have it yet. True when it was added.</summary>
    internal static bool AddMarker(ZDOMan man, List<Tuple<ZoneSystem.ChunkIndex, List<ZDO>>> plan, SectorScheme scheme)
    {
        if (scheme.Kind != SectorKind.X16 || plan.Count == 0)
            return false;
        var marker = new ZoneSystem.ChunkIndex(scheme.MarkerChunk, SectorScheme.MarkerSize);
        if (man.m_chunkSaveMapping is { } mapping && mapping.Chunks.ContainsKey(marker))
            return false;
        foreach (var chunk in plan)
            if (chunk.Item1.Equals(marker))
                return false;
        plan.Add(Tuple.Create(marker, new List<ZDO>()));
        if (man.m_saveData is { } data)
        {
            data.m_numFiles++;
            data.m_dirtyFiles++;
        }
        return true;
    }
}

/// <summary>Why the world was not loaded, for the connection-failed panel of the main menu.</summary>
internal static class SectorMessage
{
    internal static string? Pending;
}
