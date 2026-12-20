// Portions derived from Better Continents 10 (WorldSectors.LoadedChunks, ObjectsBeyond, TakeFromPortalChunk, HoldsObjects, WarnOfTwins), LGPL-2.1, by Wubarrk. Adapted for BetterWorlds.
//
// What happens when the chunks of a save have been read (ZDOMan.LoadChunks's postfix; every object is filed in its sector by now, by its position):
//
//   wide   a save made with the game's own sectors is converted: everything beyond the game's sectors was filed in chunk (0, 0), and the objects of the zones that are
//          chunk (1, 0) in the game's order (the portals' key) in the portals' file. See LoadedChunks. A save that has wide chunks is only looked at, for what an older
//          version wrote over it (WarnOfTwins).
//   x16    the save's chunks are checked against the objects (CheckChunks): every object must lie in a chunk the list names, and no chunk may hold more objects than the list
//          says. A save written with another map fails that for most of its objects at once, and is refused before anything can be saved over it.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace BetterWorlds.Director.Core;

internal static partial class WorldSectors
{
    // ---- loading a save made with the game's sectors (wide) --------------------------------------------------------------------

    /// <summary>The game's own zones, which its 512 x 512 sectors file one by one.</summary>
    private static bool InGame(Vector2s zone) =>
        zone.x >= SectorMap.VanillaFirstZone && zone.x <= SectorMap.VanillaLastZone && zone.y >= SectorMap.VanillaFirstZone && zone.y <= SectorMap.VanillaLastZone;

    /// <summary>
    /// ZDOMan.LoadChunks's postfix. For a wide world whose save was made with the game's own sectors (a world the wide sectors are now turned on for), what it holds in the
    /// wrong chunk for them:
    ///
    /// 1. Everything beyond the game's sectors was filed in chunk (0, 0). The objects are in their sectors by now (the load files them by position), but the save does not know
    ///    it: chunk (0, 0) stays in its chunk list with the file it has, which is written again only when it changes, so the objects, saved in chunks of their own, would be
    ///    in the save twice. Every such object is marked changed, so that its chunk is written by any version of the game (1.0.17's AddObjectsPerChunk also writes a chunk that
    ///    is missing from the list; 1.0.16's only a changed one). Chunk (0, 0) is marked changed too when anything is left in its zones (and the server's ghost zones): the
    ///    game writes it again under its next version, which is a new file name, and removes the old file once the new chunk list is written. Taken out of the list it would be
    ///    written under version 1, which can be the name of the file the saved list still has, over it, before the new list exists. With nothing left in it, it leaves the
    ///    list and nothing is written in its place; the old file goes with the next load's orphans.
    /// 2. The 8 x 8 zones at -248 to -241 by -256 to -249 were chunk (1, 0), the key the game's portals are saved under (ZoneSystem.ChunkPortal), which loads every object in it as
    ///    a portal. An object there that is not a portal is put in its sector and marked changed, and the portals are saved again without it (the objects themselves go to
    ///    chunk (159, 0)).
    ///
    /// Moving any object asks the game to copy the old save before its first save (World.m_createBackupBeforeSaving), and says so: an older Better Continents, or the game
    /// alone, that saves the converted world writes those objects twice.
    ///
    /// A save that has chunks of the wide sectors needs none of this; it is only looked at, for what an older version wrote over it (WarnOfTwins).
    /// </summary>
    internal static void LoadedChunks(ZDOMan man)
    {
        if (!Owned || Active.IsVanilla || man.m_chunkSaveMapping is not { } mapping)
            return;
        if (Active.Kind == SectorKind.X16)
        {
            CheckX16(man, mapping);
            return;
        }
        var portals = Game.instance?.PortalPrefabHash;
        if (mapping.Chunks.Keys.Any(chunk => SectorMap.IsWideChunk(chunk.Chunk)))
        {
            WarnOfTwins(man, mapping, portals);
            return;
        }
        var beyond = ObjectsBeyond(man);
        var block = portals == null ? new List<ZDO>() : TakeFromPortalChunk(man, portals);
        if (beyond.Count == 0 && block.Count == 0)
            return;
        foreach (var zdo in beyond.Concat(block))
            man.SetDirtySector(zdo);
        var first = new ZoneSystem.ChunkIndex(0, 0);
        string pile = "";
        if (beyond.Count > 0 && mapping.Chunks.ContainsKey(first))
        {
            if (HoldsObjects(man, first.Chunk))
            {
                man.SetDirtyChunks(new ZoneSystem.SectorIndex(0));
                pile = "chunk (0, 0) is written again, under a new file name, with what lies in its own zones";
            }
            else
            {
                mapping.Chunks.Remove(first);
                pile = "chunk (0, 0) leaves the chunk list: nothing lies in its own zones";
            }
        }
        if (block.Count > 0)
            man.SetDirtyPortals();
        if (ZNet.World is { } world)
            world.m_createBackupBeforeSaving = true;
        WorldSize.Log.Info($"Sectors: {beyond.Count} objects lie beyond the game's sectors, where the save filed them in chunk (0, 0), and {block.Count} are of the zones the game's save files as its portals' chunk (1, 0) "
            + $"(chunk (159, 0) here): they are written in chunks of their own at the next save{(pile.Length > 0 ? "; " + pile : "")}.");
        WorldSize.Log.Warn("Sectors: this world was saved with the game's sectors and is converted to the wide ones. Before its first save the game saves a copy of it as "
            + $"'{ZNet.World?.m_worldName ?? "<world>"}_backup_<date and time>', beside it. Do not open or save the converted world with a version that has no wide sectors (BetterWorlds 1.1.0 or earlier, "
            + "or the game alone): it would write those objects twice.");
    }

    /// <summary>
    /// The objects that lie in the wide map's zones past the game's: the game's sectors filed them in sector 0. An object past the map is in sector 0 in both (the server's ghost
    /// zones are, wherever the world's size reaches), so it is not one.
    /// </summary>
    private static List<ZDO> ObjectsBeyond(ZDOMan man)
    {
        var beyond = new List<ZDO>();
        foreach (var list in man.m_objectsBySector)
            if (list != null)
                foreach (var zdo in list)
                {
                    var zone = ZoneSystem.GetZone(zdo.GetPosition());
                    if (!InGame(zone) && SectorMap.SectorToIndex(zone.x, zone.y) != 0)
                        beyond.Add(zdo);
                }
        return beyond;
    }

    /// <summary>The objects of the portals' chunk that are not portals: put in their sectors.</summary>
    private static List<ZDO> TakeFromPortalChunk(ZDOMan man, List<int> portals)
    {
        var taken = new List<ZDO>();
        foreach (var sector in man.m_portalObjects.Keys.ToList())
        {
            var list = man.m_portalObjects[sector];
            for (int i = list.Count - 1; i >= 0; i--)
                if (!portals.Contains(list[i].GetPrefab()))
                {
                    var zdo = list[i];
                    list.RemoveAt(i);
                    man.InitialAddToSector(zdo, zdo.GetSectorIndex());
                    taken.Add(zdo);
                }
            if (list.Count == 0)
                man.m_portalObjects.Remove(sector);
        }
        return taken;
    }

    /// <summary>Whether any object is in the sectors of a chunk: the game plans a chunk when its sectors hold any (GetSaveClonePerChunk counts them all).</summary>
    private static bool HoldsObjects(ZDOMan man, ushort chunk)
    {
        uint x0 = (uint)(chunk & 0xFF) * SectorMap.ZonesPerChunk, y0 = (uint)(chunk >> 8) * SectorMap.ZonesPerChunk;
        for (uint y = y0; y < y0 + SectorMap.ZonesPerChunk; y++)
            for (uint x = x0; x < x0 + SectorMap.ZonesPerChunk; x++)
                if (man.m_objectsBySector[SectorMap.IndicesToIndex(x, y)] is { Count: > 0 })
                    return true;
        return false;
    }

    /// <summary>
    /// A save made with the wide sectors that a version without them saved again: its chunk (1, 0), the portals', holds the objects of the zones that are chunk (159, 0) here, and its
    /// chunk (0, 0) holds every object beyond 16.4 km. The objects load twice. Nothing repairs them; this says so.
    /// </summary>
    private static void WarnOfTwins(ZDOMan man, ChunkSaveMapping mapping, List<int>? portals)
    {
        // A save made with the wide sectors has no object in the portals' chunk but portals.
        if (portals != null && man.m_portalObjects.Values.Sum(list => list.Count(zdo => !portals.Contains(zdo.GetPrefab()))) is var strays and > 0)
            WorldSize.Log.Warn($"Sectors: the portals' chunk (1, 0) of this save holds {strays} objects that are not portals. This world was saved after the wide sectors by "
                + "a version without them (the game alone, or an older mod), which files those zones' objects there: they are in the world twice.");
        // Nor has chunk (0, 0) an object that lies outside its own zones.
        if (mapping.Chunks.TryGetValue(new ZoneSystem.ChunkIndex(0, 0), out var pile))
        {
            int inZones = 0;
            for (uint y = 0; y < SectorMap.ZonesPerChunk; y++)
                for (uint x = 0; x < SectorMap.ZonesPerChunk; x++)
                    if (man.m_objectsBySector[SectorMap.IndicesToIndex(x, y)] is { } list)
                        foreach (var zdo in list)
                            if (zdo.Persistent && portals?.Contains(zdo.GetPrefab()) != true)
                                inZones++;
            if (pile.m_numZDOs > inZones)
                WorldSize.Log.Warn($"Sectors: chunk (0, 0) of this save holds {pile.m_numZDOs} objects, but {inZones} of them lie in its own zones. This world was saved after the wide sectors by "
                    + $"a version without them (the game alone, or an older mod), which files everything beyond 16.4 km in chunk (0, 0): the other {pile.m_numZDOs - inZones} are in the world twice.");
        }
    }

    // ---- checking an x16 save ----------------------------------------------------------------------------------------------------

    /// <summary>What <see cref="CheckChunks"/> found.</summary>
    internal readonly struct SaveCheck
    {
        /// <summary>Persistent objects that are not portals.</summary>
        internal readonly int Objects;
        /// <summary>Objects in a zone whose chunk (or merged chunk) the list does not name.</summary>
        internal readonly int Uncovered;
        /// <summary>Objects over the count the list gives, summed over the chunks that hold more than the list says.</summary>
        internal readonly int Excess;
        /// <summary>Chunks the list names (not the portals' or the marker).</summary>
        internal readonly int Listed;

        internal SaveCheck(int objects, int uncovered, int excess, int listed)
        {
            Objects = objects;
            Uncovered = uncovered;
            Excess = excess;
            Listed = listed;
        }

        internal int Inconsistent => Uncovered + Excess;

        /// <summary>Most of the save is on another map: the check's refusal. A quarter of the objects, and at least 8 (a few objects in the world twice are a warning, not a refusal).</summary>
        internal bool Strong => Inconsistent >= 8 && Inconsistent * 4 >= Objects;
    }

    /// <summary>
    /// Counts, for each chunk the list names, the objects that lie in it on the map now in use, and compares with the number the list gives for it. On the map a save was written with
    /// every object is in a chunk the list names and no chunk holds more than the list says (it may hold fewer: the load drops a broken object). On another map nearly every object
    /// is in the wrong place. Pure arithmetic on the objects' positions: the same chunks the planner would write them in.
    /// </summary>
    internal static SaveCheck CheckChunks(ZDOMan man, ChunkSaveMapping mapping)
    {
        var portals = Game.instance?.PortalPrefabHash;
        var found = new Dictionary<ZoneSystem.ChunkIndex, int>();
        int objects = 0, uncovered = 0;
        foreach (var zdo in man.m_objectsByID.Values)
        {
            if (!zdo.Persistent || portals != null && portals.Contains(zdo.GetPrefab()))
                continue;
            objects++;
            var cover = CoveringChunk(mapping, ZoneSystem.GetZonesChunk(ZoneSystem.GetSectorIndex(zdo.GetPosition())));
            if (cover == null)
            {
                uncovered++;
                continue;
            }
            found.TryGetValue(cover.Value, out int n);
            found[cover.Value] = n + 1;
        }
        int excess = 0, listed = 0;
        foreach (var info in mapping.Chunks.Values)
        {
            var index = info.m_chunkIndex;
            if (!info.SaveChunk || index.Equals(ZoneSystem.ChunkPortal) || IsMarker(index))
                continue;
            listed++;
            if (found.TryGetValue(index, out int n) && n > info.m_numZDOs)
                excess += n - info.m_numZDOs;
        }
        return new SaveCheck(objects, uncovered, excess, listed);
    }

    /// <summary>The chunk of the list that holds the objects of a base chunk: its own, or the merged chunk (16, 32 or 64 zones across on the game's map) above it.</summary>
    private static ZoneSystem.ChunkIndex? CoveringChunk(ChunkSaveMapping mapping, ZoneSystem.ChunkIndex baseChunk)
    {
        for (byte size = 0; size <= 3; size++)
        {
            var index = ZoneSystem.ChunkIndexFromIndexAndSize(baseChunk, size);
            if (mapping.Chunks.TryGetValue(index, out var info) && info.SaveChunk)
                return index;
        }
        return null;
    }

    private static bool IsMarker(ZoneSystem.ChunkIndex index) =>
        index.m_chunkSize == SectorScheme.MarkerSize && (index.Chunk >> 8) == 0 && SectorScheme.TryX16(index.Chunk & 0xFF) != null;

    private static void CheckX16(ZDOMan man, ChunkSaveMapping mapping)
    {
        if (mapping.Chunks.Count == 0)
            return;
        var check = CheckChunks(man, mapping);
        if (check.Objects == 0)
            return;
        if (check.Inconsistent == 0)
        {
            WorldSize.Log.Info($"Sectors: the save's {check.Listed} chunks match the {Active.Token} map: all {check.Objects} objects lie in the chunks the list names.");
            return;
        }
        string numbers = $"{check.Uncovered} of its {check.Objects} objects lie in a chunk the list does not name, and the list's chunks hold {check.Excess} more than they say";
        if (check.Strong)
        {
            RefuseToLoad($"BetterWorlds: the world's save does not match its {Active.Token} sectors ({numbers}): it was written with other sectors, so it is not loaded and nothing is saved over it. " +
                "Check that the world's own world.json is in place (its Sectors line is fixed when the world is created).");
            return;
        }
        WorldSize.Log.Warn($"Sectors: the save does not fully match the {Active.Token} map: {numbers}. This can come from a save that a version without these sectors wrote over: those objects are in the world twice.");
    }
}
