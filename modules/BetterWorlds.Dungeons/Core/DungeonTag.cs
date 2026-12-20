// Ported from VALtima Online Dungeons/DungeonWorld.cs (OnGenerated) and DungeonReset.cs (Note, AdoptAll, Adopt; build 510a91b0, 2026-10-18), by Wubarrk. DUNGEONS-DESIGN.md 4.5.
// The tag: right after a DungeonGenerator has built (the Generate postfix, wherever the zone is generated), its ZDO gets the dungeon's name, the facts a reset needs (its box, its location's
// place, turn and seed) and its clock. The adoption pass reads every generator the world already holds that has no tag. The registry (DungeonRegistry) is rebuilt from these records.

using System;
using System.Collections.Generic;
using BetterWorlds.Dungeons.Rules;
using UnityEngine;

namespace BetterWorlds.Dungeons;

internal sealed class DungeonRec
{
    internal Vector2s Zone;
    internal ZDOID Gen;
    internal string Name = "", Location = "", Donor = "";
    internal bool Table;
    internal Vector3 Entrance;
    internal Box Box;
    internal long Built;
    internal int Resets, Seed;
    internal bool Touched;
}

internal static class DungeonTag
{
    private static readonly Dictionary<Vector2s, DungeonRec> ByZone = new Dictionary<Vector2s, DungeonRec>();
    private static readonly List<Action> Events = new List<Action>();
    private static bool dirty;
    private static bool ready;

    internal static int Adopted, Untraceable;

    private static long Now => ZNet.instance.GetTime().Ticks;

    internal static int Count => ByZone.Count;

    internal static void Reset()
    {
        ByZone.Clear();
        Events.Clear();
        dirty = false;
        ready = false;
        Adopted = Untraceable = 0;
        DungeonRegistry.Clear();
    }

    // ---------------------------------------------------------------- the tag (Generate postfix)

    /// <summary>
    /// The Generate postfix's work. Returns the generator's ZDO id (ZDOID.None for a camp, which is no interior, or a generator without a ZDO). The context is the location this generator is
    /// part of (null when Generate ran outside SpawnLocation: the place keys are then left for the adoption pass).
    /// </summary>
    internal static ZDOID OnGenerated(DungeonGenerator gen, LocationContext? ctx, ResetNote? reset)
    {
        ZDO? gz = gen.m_nview != null ? gen.m_nview.GetZDO() : null;
        if (gz == null || gen.m_algorithm != DungeonGenerator.Algorithm.Dungeon) return ZDOID.None;
        string locName = ctx?.Location?.m_prefabName ?? "";
        DungeonDef? def = ctx?.Def ?? (locName.Length > 0 ? DungeonSites.RowByAlias(locName) : null);
        string name = def != null ? def.Name : locName.Length > 0 ? locName : Utils.GetPrefabName(gen.gameObject);

        gz.Set(DungeonKeys.NameHash, name);
        gz.Set(DungeonKeys.LocationHash, locName);
        gz.Set(DungeonKeys.DonorHash, def != null ? def.Donor : locName);
        gz.Set(DungeonKeys.TableHash, def != null ? 1 : 0);
        gz.Set(DungeonKeys.ResetHash, Now);
        gz.Set(DungeonKeys.ResetsHash, reset?.Count ?? 0);
        gz.Set(DungeonKeys.CenterHash, gen.m_zoneCenter);
        gz.Set(DungeonKeys.SizeHash, gen.m_zoneSize);
        gz.Set(DungeonKeys.SeedHash, gen.m_generatedSeed);
        gz.Set(DungeonKeys.TouchedHash, 0);
        if (ctx != null)
        {
            gz.Set(DungeonKeys.LocPosHash, ctx.Pos);
            gz.Set(DungeonKeys.LocRotHash, ctx.Rot);
            gz.Set(DungeonKeys.LocSeedHash, ctx.Seed);
        }
        gz.Set(DungeonKeys.RoomsHash, (int)DungeonRules.Fnv(gz.GetByteArray(ZDOVars.s_roomData)));
        DungeonRec rec = Note(gz, reset != null);
        Vector2s zone = ZoneSystem.GetZone(gz.GetPosition());
        DungeonLog.Info($"{(reset != null ? "rebuilt" : "built")} {name} ({(def != null ? "table, " + def.Donor : "the game's own")}, {Utils.GetPrefabName(gen.gameObject)}) in zone {zone.x},{zone.y}: seed {gen.m_generatedSeed}, " +
                        $"box ({gen.m_zoneCenter.x:0}, {gen.m_zoneCenter.y:0}, {gen.m_zoneCenter.z:0}) size {gen.m_zoneSize.x:0} x {gen.m_zoneSize.y:0} x {gen.m_zoneSize.z:0}" + (reset != null ? $", reset #{reset.Count}" : ""));
        return rec.Gen;
    }

    // ---------------------------------------------------------------- the registry

    /// <summary>A generator with this module's tag: put it in the registry (or update its record: a reset makes a new generator in the same zone). Server only; the snapshot is published by <see cref="Flush"/>.</summary>
    internal static DungeonRec Note(ZDO gz, bool isReset = false, bool raiseBuilt = true)
    {
        Vector2s zone = ZoneSystem.GetZone(gz.GetPosition());
        Vector3 c = gz.GetVec3(DungeonKeys.CenterHash, gz.GetPosition()), s = gz.GetVec3(DungeonKeys.SizeHash, new Vector3(64f, 64f, 64f));
        string name = gz.GetString(DungeonKeys.NameHash, "");
        string loc = gz.GetString(DungeonKeys.LocationHash, "");
        var rec = new DungeonRec
        {
            Zone = zone, Gen = gz.m_uid, Name = name, Location = loc,
            Donor = gz.GetString(DungeonKeys.DonorHash, loc),
            Table = gz.GetInt(DungeonKeys.TableHash, 0) == 1,
            Entrance = gz.GetVec3(DungeonKeys.LocPosHash, gz.GetPosition()),
            Box = new Box(c.x, c.y, c.z, s.x, s.y, s.z),
            Built = gz.GetLong(DungeonKeys.ResetHash, 0L),
            Resets = gz.GetInt(DungeonKeys.ResetsHash, 0),
            Seed = gz.GetInt(DungeonKeys.SeedHash, 0),
            Touched = gz.GetInt(DungeonKeys.TouchedHash, 0) == 1,
        };
        bool had = ByZone.ContainsKey(zone);
        ByZone[zone] = rec;
        dirty = true;
        DungeonInfo info = InfoOf(rec);
        // events go out from the main loop (Flush), never from inside the game's own zone generation
        Events.Add(() => DungeonApi.RaiseRegistered(info));
        if (raiseBuilt && (isReset || !had)) Events.Add(() => { DressCounts dc = DungeonDress.CountsFor(zone); DungeonApi.RaiseBuilt(new DungeonBuiltArgs(info, isReset, dc.Chests, dc.Spawners, dc.Creatures)); });   // P4's request: the counts the Dress hook stored for the zone
        return rec;
    }

    internal static DungeonInfo InfoOf(DungeonRec r) =>
        new DungeonInfo(DungeonRules.IdOf(r.Table ? r.Name : null, r.Name, r.Zone.x, r.Zone.y), r.Name, r.Table ? DungeonKind.Table : DungeonKind.Game, r.Location, r.Donor,
                        r.Zone, r.Entrance, r.Box, r.Built, r.Resets, r.Touched, r.Seed, DungeonState.Idle);

    /// <summary>The record of the interior in this zone, or null.</summary>
    internal static DungeonRec? RecAt(Vector2s zone) => ByZone.TryGetValue(zone, out DungeonRec? r) ? r : null;

    internal static IEnumerable<DungeonRec> Records => ByZone.Values;

    /// <summary>The interior of this zone is gone (its zone was regenerated away, or its generator vanished): drop the record and tell the subscribers.</summary>
    internal static void Forget(Vector2s zone)
    {
        if (!ByZone.TryGetValue(zone, out DungeonRec? r)) return;
        ByZone.Remove(zone);
        dirty = true;
        DungeonInfo info = InfoOf(r);
        Events.Add(() => DungeonApi.RaiseRemoved(info));
    }

    /// <summary>Drops the records whose generator is no longer in the world (the same ZDO id with the same prefab). Cheap: a dictionary lookup per dungeon.</summary>
    internal static void Revalidate()
    {
        if (ByZone.Count == 0 || ZDOMan.instance == null) return;
        List<Vector2s>? gone = null;
        foreach (KeyValuePair<Vector2s, DungeonRec> kv in ByZone)
        {
            ZDO? z = ZDOMan.instance.GetZDO(kv.Value.Gen);
            if (z != null && z.IsValid() && z.m_uid == kv.Value.Gen && DungeonGhost.IsGenerator(z)) continue;
            (gone ??= new List<Vector2s>()).Add(kv.Key);
        }
        if (gone == null) return;
        foreach (Vector2s zone in gone) Forget(zone);
    }

    /// <summary>Publishes a new snapshot when the records changed and raises the queued events. Called every frame by the driver; nothing to do most frames.</summary>
    internal static void Flush()
    {
        if (dirty)
        {
            dirty = false;
            var list = new List<DungeonInfo>(ByZone.Count);
            foreach (DungeonRec r in ByZone.Values) list.Add(InfoOf(r));
            list.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            DungeonRegistry.Publish(list, ready);
        }
        if (Events.Count == 0) return;
        var batch = new List<Action>(Events);
        Events.Clear();
        foreach (Action a in batch) a();
    }

    // ---------------------------------------------------------------- the adoption pass (design 4.5)

    /// <summary>
    /// The one pass over the ZDO table a world's first tick makes: every dungeon generator already in the world, tagged or not. An untagged one gets its location from the zone's LocationProxy
    /// (its place, turn and seed), its box as Generate would have set it, its clock from this moment, and UNTOUCHED (a dungeon becomes due only once a player has entered it, so SkipUntouched works and a first
    /// load does not make every dungeon due together; something a player owns already inside it counts as an earlier visit). A generator with no proxy beside it is counted untraceable and
    /// left alone. A generator tagged by VALtima's own build gets its keys copied once. One generator that throws is logged and skipped; the registry becomes ready either way.
    /// </summary>
    internal static void AdoptAll()
    {
        int migrated = 0, failed = 0;
        try
        {
            HashSet<int> gens = DungeonGhost.Generators;
            var found = new List<ZDO>();
            foreach (ZDO z in ZDOMan.instance.m_objectsByID.Values)
                if (gens.Contains(z.GetPrefab())) found.Add(z);
            // L5: one bad generator is logged and skipped; the rest are adopted and the registry still becomes ready
            failed = AdoptRules.EachSafe(found, z =>
            {
                if (z.GetString(DungeonKeys.NameHash, "").Length == 0)
                {
                    if (DungeonKeys.MigrateFromValtima(z))
                    {
                        migrated++;
                        DungeonDef? row = DungeonSites.RowByAlias(z.GetString(DungeonKeys.LocationHash, ""));
                        if (row != null) z.Set(DungeonKeys.DonorHash, row.Donor);
                    }
                    else if (!Adopt(z)) { Untraceable++; return; }
                }
                Note(z, false, false);
                Adopted++;
            }, (z, e) => DungeonLog.Warn($"a dungeon generator at {z.GetPosition()} could not be adopted ({e.GetType().Name}: {e.Message}); it is left alone"));
        }
        catch (Exception e)
        {
            DungeonLog.Error("the adoption pass threw before it finished (" + e.GetType().Name + ": " + e.Message + "); the dungeons it had adopted stay, the resets go on");
        }
        finally
        {
            ready = true;
            dirty = true;
        }
        int table = 0;
        foreach (DungeonRec r in ByZone.Values) if (r.Table) table++;
        DungeonLog.Info($"{Adopted} dungeon(s) in this world ({table} of the table, {ByZone.Count - table} the game's own)" +
                        (migrated > 0 ? $"; {migrated} tagged by VALtima's build, their keys copied" : "") +
                        (Untraceable > 0 ? $"; {Untraceable} generator(s) without a LocationProxy beside them are left alone" : "") +
                        (failed > 0 ? $"; {failed} generator(s) failed to adopt and are left alone" : ""));
    }

    /// <summary>How many objects a player owns inside the box (a tombstone, a player-built piece, a tamed creature): cheap evidence of an earlier visit. The same objects a reset keeps.</summary>
    private static int PlayerOwnedInside(Vector2s zone, Box box)
    {
        int n = 0;
        foreach (ZDO z in DungeonGhost.ZoneObjects(zone))
        {
            Vector3 p = z.GetPosition();
            if (!DungeonRules.Inside(box, p.x, p.y, p.z, DungeonRules.PadXZ, DungeonRules.PadY)) continue;
            if (z.GetPrefab() == DungeonReset.TombstoneHash || DungeonReset.PlayerOwned(z)) n++;
        }
        return n;
    }

    private static bool Adopt(ZDO gz)
    {
        ZoneSystem zs = ZoneSystem.instance;
        Vector2s zone = ZoneSystem.GetZone(gz.GetPosition());
        int proxyHash = zs.m_locationProxyPrefab.name.GetStableHashCode();
        ZDO? proxy = null;
        foreach (ZDO z in DungeonGhost.ZoneObjects(zone))
            if (z.GetPrefab() == proxyHash && ZoneSystem.GetZone(z.GetPosition()) == zone) { proxy = z; break; }
        if (proxy == null) return false;
        ZoneSystem.ZoneLocation? loc = zs.GetLocation(proxy.GetInt(ZDOVars.s_location));
        if (loc == null || !loc.m_prefab.IsValid) return false;

        float originalY = 0f;
        loc.m_prefab.Load();
        try
        {
            Location? l = loc.m_prefab.Asset.GetComponent<Location>();
            if (l != null && l.m_useCustomInteriorTransform && l.m_interiorTransform && l.m_generator) originalY = l.m_generator.transform.localPosition.y;
        }
        finally
        {
            loc.m_prefab.Release();
        }
        GameObject? prefab = DungeonGhost.PrefabOf(gz);
        DungeonGenerator? g = prefab != null ? prefab.GetComponent<DungeonGenerator>() : null;
        Vector3 size = g != null ? g.m_zoneSize : new Vector3(64f, 64f, 64f);
        Vector3 center = ZoneSystem.GetZonePos(zone);
        center.y = DungeonMigration.BoxCenterY(gz.GetPosition().y, originalY);   // DungeonGenerator.Generate: m_zoneCenter.y = position.y - m_originalPosition.y

        gz.Set(DungeonKeys.NameHash, loc.m_prefabName);
        gz.Set(DungeonKeys.LocationHash, loc.m_prefabName);
        gz.Set(DungeonKeys.DonorHash, loc.m_prefabName);
        gz.Set(DungeonKeys.TableHash, 0);
        gz.Set(DungeonKeys.ResetHash, Now);
        gz.Set(DungeonKeys.CenterHash, center);
        gz.Set(DungeonKeys.SizeHash, size);
        gz.Set(DungeonKeys.LocPosHash, proxy.GetPosition());
        gz.Set(DungeonKeys.LocRotHash, proxy.GetRotation());
        gz.Set(DungeonKeys.LocSeedHash, proxy.GetInt(ZDOVars.s_seed));
        // L6: untouched (SkipUntouched works; only a dungeon a player enters becomes due), unless something a player owns already stands inside it
        gz.Set(DungeonKeys.TouchedHash, AdoptRules.TouchedAtAdopt(PlayerOwnedInside(zone, new Box(center.x, center.y, center.z, size.x, size.y, size.z))) ? 1 : 0);
        if (gz.GetByteArray(ZDOVars.s_roomData) is byte[] rooms) gz.Set(DungeonKeys.RoomsHash, (int)DungeonRules.Fnv(rooms));
        return true;
    }
}
