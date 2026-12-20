// Ported from VALtima Online Dungeons/DungeonWorld.cs (PlanChests, FindChestSpots, FloorAt, FillChest; build 510a91b0, 2026-10-18), by Wubarrk. DUNGEONS-DESIGN.md 2 (seam 2) and 6 (patch 6).
// A table dungeon's chests. The plan is the table's chest weights as counts by level (times ExtraChestScale), shuffled by the generator's seed: the rooms' own chests take the first levels
// (in a fixed order), the rest become extra chests of the donor's chest prefab on the floors of end caps and dead-end rooms, seed-stable (the same seed gives the same spots, so a reset puts
// them back). They are made as ZDOs, so it works where no object exists (a dedicated server). Their loot is written when the location's spawn ends (DungeonDress), through the chest-filler seam.
// The pure parts (the plan, the allocation, the log line, the stack split, the plain roll) are Rules/DressRules.cs and DungeonRules.cs and are tested offline; the floor search is physics.

using System;
using System.Collections.Generic;
using BetterWorlds.Dungeons.Rules;
using UnityEngine;

namespace BetterWorlds.Dungeons;

internal static class DungeonChests
{
    /// <summary>What the last chest plan of each dungeon did (for the log and the commands).</summary>
    internal static readonly Dictionary<string, ChestAllocation> LastPlans = new Dictionary<string, ChestAllocation>(StringComparer.OrdinalIgnoreCase);

    private static readonly System.Random Rng = new System.Random();
    private static readonly HashSet<string> MissingItems = new HashSet<string>();

    internal static void Reset()
    {
        LastPlans.Clear();
        MissingItems.Clear();
    }

    // ---------------------------------------------------------------- the plan (the Save postfix: the rooms are placed, and still stand)

    internal static void PlanChests(DungeonGenerator gen, LocationContext ctx)
    {
        DungeonDef? def = ctx.Def;
        if (def == null || ctx.Before == null || def.Chests.Count == 0 || gen.m_algorithm != DungeonGenerator.Algorithm.Dungeon) return;
        List<int> plan = DungeonRules.ChestPlan(def.Chests, DungeonApi.Settings.ExtraChestScale, gen.m_generatedSeed);
        string when = DungeonContext.PendingReset != null ? "reset #" + DungeonContext.PendingReset.Count : "built";
        if (plan.Count == 0)
        {
            LastPlans[def.Name] = new ChestAllocation();
            DungeonLog.Info($"{def.Name}: chests {when}: none planned (Extra Chest Scale {DungeonApi.Settings.ExtraChestScale:0.##}); the rooms' own chests get drawn levels");
            return;
        }
        Vector2s zone = ZoneSystem.GetZone(gen.transform.position);
        var native = new List<ZDO>();
        foreach (ZDO z in DungeonGhost.ZoneObjects(zone))
            if (!ctx.Before.Contains(z.m_uid) && z.GetPosition().y >= DungeonRules.InteriorMinY && IsChest(z)) native.Add(z);
        var nativePos = new List<float[]>(native.Count);
        foreach (ZDO z in native) { Vector3 v = z.GetPosition(); nativePos.Add(new[] { v.x, v.y, v.z }); }
        List<int> order = DressRules.NativeOrder(nativePos);
        var ordered = new List<float[]>(order.Count);
        foreach (int i in order) ordered.Add(nativePos[i]);

        string prefabName = def.ChestPrefab.Length > 0 ? def.ChestPrefab : DungeonRules.ChestPrefabOf(def.Donor);
        GameObject? prefab = prefabName.Length > 0 && ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefabName) : null;
        List<KeyValuePair<Vector3, Quaternion>> spots = new List<KeyValuePair<Vector3, Quaternion>>();
        ChestAllocation res = DressRules.AllocateChests(plan, native.Count, () =>
        {
            spots = FindChestSpots(DungeonGenerator.m_placedRooms);
            var flat = new List<float[]>(spots.Count);
            foreach (var p in spots) flat.Add(new[] { p.Key.x, p.Key.y, p.Key.z });
            return flat;
        }, ordered, def.ChestSpacing, prefab != null);
        LastPlans[def.Name] = res;

        for (int k = 0; k < res.NativeLevels.Count; k++)
            native[order[k]].Set(DungeonKeys.ChestLevelHash, res.NativeLevels[k]);
        if (res.Extra.Count > 0 && prefab != null)
        {
            int hash = prefab.name.GetStableHashCode();
            ZNetView? view = prefab.GetComponent<ZNetView>();
            foreach (KeyValuePair<int, int> e in res.Extra)
            {
                KeyValuePair<Vector3, Quaternion> spot = spots[e.Key];
                ZDO z = ZDOMan.instance.CreateNewZDO(spot.Key, hash);
                z.SetPrefab(hash);                                          // CreateNewZDO does not store it
                z.SetPosition(spot.Key);
                z.SetRotation(spot.Value);
                z.Persistent = true;                                        // ZNetView.Awake does not re-apply the prefab's flag to a ZDO it adopts
                z.Distant = view != null && view.m_distant;
                z.Type = view != null ? view.m_type : ZDO.ObjectType.Default;
                z.Set(DungeonKeys.ChestLevelHash, e.Value);
                z.Set(DungeonKeys.ExtraChestHash, 1);
                ZDOMan.instance.SetDirtySector(z);
            }
        }
        if (res.NoPrefab) DungeonLog.Warn($"{def.Name}: no chest prefab for donor {def.Donor} (\"{prefabName}\"): the extra chests are not placed (give the row a \"chestPrefab\")");
        DungeonLog.Info(res.Describe(def.Name, when));
    }

    private static bool IsChest(ZDO z)
    {
        GameObject? p = DungeonGhost.PrefabOf(z);
        return p != null && p.name != DungeonRules.TombstonePrefab && p.GetComponentInChildren<Container>(true) != null;
    }

    private static readonly RaycastHit[] Hits = new RaycastHit[32];
    private static readonly Collider[] Overlaps = new Collider[32];

    /// <summary>
    /// Floor points for chests, in room placement order: before each end cap, 1.6 m into the room it closes (the side where a floor is found), facing away from the cap; and in each dead-end
    /// room (one doorway to another room, the rest capped) at its middle or half way to its doorway. A point counts when a ray down finds the floor of a placed room (a collider of the room
    /// itself, not of the stalactites and props) under a fairly level face, with room for a chest above it. Physics is synced first (the rooms were just instantiated).
    /// </summary>
    internal static List<KeyValuePair<Vector3, Quaternion>> FindChestSpots(List<Room> rooms)
    {
        var spots = new List<KeyValuePair<Vector3, Quaternion>>();
        if (rooms == null || rooms.Count == 0) return spots;
        Physics.SyncTransforms();
        var roomSet = new HashSet<Room>(rooms);
        // which rooms touch which (two connections within 0.1 m: RoomConnection.TestContact)
        var all = new List<KeyValuePair<Room, RoomConnection>>();
        foreach (Room r in rooms)
            foreach (RoomConnection c in r.GetConnections())
                all.Add(new KeyValuePair<Room, RoomConnection>(r, c));
        foreach (Room r in rooms)
        {
            if (r == null || r.m_entrance) continue;
            RoomConnection[] cons = r.GetConnections();
            if (r.m_endCap)
            {
                bool done = false;
                foreach (RoomConnection c in cons)
                {
                    foreach (float sign in new[] { 1f, -1f })
                    {
                        Vector3 dir = c.transform.forward * sign;
                        dir.y = 0f;
                        if (dir.sqrMagnitude < 0.01f) continue;
                        dir.Normalize();
                        if (FloorAt(c.transform.position + dir * 1.6f, roomSet, out Vector3 floor))
                        {
                            spots.Add(new KeyValuePair<Vector3, Quaternion>(floor, Quaternion.LookRotation(dir)));
                            done = true;
                            break;
                        }
                    }
                    if (done) break;
                }
                continue;
            }
            // a dead end: exactly one doorway to a room that is no end cap
            int open = 0;
            RoomConnection? door = null;
            foreach (RoomConnection c in cons)
                foreach (var o in all)
                    if (o.Key != r && !o.Key.m_endCap && Vector3.Distance(o.Value.transform.position, c.transform.position) < 0.1f) { open++; door = c; break; }
            if (open != 1 || door == null) continue;
            Vector3 mid = r.transform.position, toDoor = door.transform.position - mid;
            toDoor.y = 0f;
            foreach (float t in new[] { 0f, 0.5f })
            {
                Vector3 at = mid + toDoor * t;
                at.y = door.transform.position.y;
                Vector3 face = toDoor.sqrMagnitude > 0.01f ? toDoor.normalized : Vector3.forward;
                if (FloorAt(at, roomSet, out Vector3 floor))
                {
                    spots.Add(new KeyValuePair<Vector3, Quaternion>(floor, Quaternion.LookRotation(face)));
                    break;
                }
            }
        }
        return spots;
    }

    // the floor of a placed room under a point (from 2.5 m above it to 6 m below), level enough (normal.y >= 0.75), with nothing of a room in a chest's space above it
    private static bool FloorAt(Vector3 near, HashSet<Room> rooms, out Vector3 floor)
    {
        floor = Vector3.zero;
        int n = Physics.RaycastNonAlloc(near + Vector3.up * 2.5f, Vector3.down, Hits, 8.5f, ~0, QueryTriggerInteraction.Ignore);
        bool found = false;
        for (int i = 0; i < n; i++)
        {
            RaycastHit h = Hits[i];
            if (h.normal.y < 0.75f) continue;
            Room? owner = h.collider != null ? h.collider.GetComponentInParent<Room>() : null;
            if (owner == null || !rooms.Contains(owner)) continue;
            if (!found || h.point.y > floor.y) { floor = h.point; found = true; }
        }
        if (!found) return false;
        int m = Physics.OverlapBoxNonAlloc(floor + Vector3.up * 0.75f, new Vector3(0.7f, 0.5f, 0.5f), Overlaps, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < m; i++)
        {
            Room? owner = Overlaps[i] != null ? Overlaps[i].GetComponentInParent<Room>() : null;
            if (owner != null && rooms.Contains(owner)) return false;   // a wall or the ceiling where the chest would stand
        }
        return true;
    }

    // ---------------------------------------------------------------- the fill (the seam, then the inventory writer)

    /// <summary>
    /// Fills one chest of a table dungeon: the level is the plan's (bw_dg_chest), else drawn by the table's weights; the filler (the row's registered one, else the built-in plain one) answers
    /// with lines or null (null: the chest keeps the game's own loot). Stacks are split to the item's stack size, the inventory is saved into s_items and s_addedDefaultItems is set so the
    /// game adds no default loot on top. True when the chest got a loot of ours (an empty list is an empty chest).
    /// </summary>
    internal static bool FillChest(ZDO z, Container c, DungeonDef def, IChestFiller filler)
    {
        int level = z.GetInt(DungeonKeys.ChestLevelHash, 0);
        if (level <= 0) level = DungeonRules.DrawChestLevel(def.Chests, Rng);
        if (level <= 0 || ObjectDB.instance == null) return false;
        bool extra = z.GetInt(DungeonKeys.ExtraChestHash, 0) == 1;
        int w = Math.Max(1, c.m_width), h = Math.Max(1, c.m_height);
        IReadOnlyList<ChestLine>? lines;
        try
        {
            var req = new ChestRequest(def.Name, level, extra, w * h, Rng, HasItem);
            lines = filler.Fill(in req);
        }
        catch (Exception e)
        {
            DungeonLog.WarnOnce("fill" + filler.Id, $"the chest filler '{filler.Id}' threw ({e.GetType().Name}: {e.Message}); the chest keeps the game's own loot");
            return false;
        }
        z.Set(DungeonKeys.ChestLevelHash, level);
        if (lines == null) return false;
        var wanted = new List<LootLine>(lines.Count);
        foreach (ChestLine line in lines) wanted.Add(new LootLine(line.Item, line.Amount));
        // the engine packs: stacks to the item's stack size, the same item added up, and what does not fit left out (a filler may ignore Slots)
        List<LootLine> packed = DressRules.PackChest(wanted, MaxStackOf, w * h, out int lost);
        var inv = new Inventory(c.m_name, null, w, h);
        int slot = 0;
        foreach (LootLine line in packed)
        {
            GameObject? prefab = ObjectDB.instance.GetItemPrefab(line.Item);
            ItemDrop? drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
            if (drop == null) continue;
            ItemDrop.ItemData item = drop.m_itemData.Clone();
            item.m_dropPrefab = prefab;
            item.m_stack = line.Amount;
            item.m_quality = 1;
            item.m_durability = item.GetMaxDurability();
            item.m_worldLevel = (byte)Game.m_worldLevel;
            item.m_crafterID = 0L;
            item.m_crafterName = "";
            if (!inv.AddItem(item, new Vector2i(slot % w, slot / w))) { lost += line.Amount; continue; }
            slot++;
        }
        if (lost > 0) DungeonLog.WarnOnce("full" + def.Name, $"{def.Name}: a level {level} chest ({w}x{h}) was full; {lost} of the filler's items did not fit and were left out");
        var pkg = new ZPackage();
        inv.Save(pkg);
        z.Set(ZDOVars.s_items, pkg.GetArray());
        z.Set(ZDOVars.s_addedDefaultItems, true);   // the chest's own default loot must not be added on top (Container.Awake)
        return true;
    }

    private static int MaxStackOf(string item)
    {
        GameObject? prefab = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(item) : null;
        ItemDrop? drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
        return drop != null ? Math.Max(1, drop.m_itemData.m_shared.m_maxStackSize) : 1;
    }

    private static bool HasItem(string item)
    {
        bool ok = ObjectDB.instance != null && ObjectDB.instance.GetItemPrefab(item) != null;
        if (!ok && MissingItems.Add(item)) DungeonLog.Warn($"a chest list names {item}, which this game does not have: it is passed over");
        return ok;
    }
}
