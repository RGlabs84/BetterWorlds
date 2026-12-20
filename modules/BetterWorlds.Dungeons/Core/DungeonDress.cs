// Ported from VALtima Online Dungeons/DungeonWorld.cs (Dress, DressAll, AgentFor, ReplaceCreature, WriteCreatureKeys; build 510a91b0, 2026-10-18), by Wubarrk. DUNGEONS-DESIGN.md 2 and 6.
// The dressing of a table dungeon when its location's spawn has ended (the SpawnLocation finalizer, a reset's spawn included): what the spawn made INSIDE the interior, the generator's rooms and the
// location's own objects alike, is dressed: chests through the chest-filler seam, spawners get the entries, delays and the multiplier, a creature the donor places by itself is replaced by one
// of the row's entries. Every creature goes through DressRules.Apply, so the dresser's WriteKeys runs for each (a reset's new creatures too). Spawner-made creatures: Patches/SpawnerPatches.cs.

using System;
using System.Collections.Generic;
using BetterWorlds.Dungeons.Rules;
using UnityEngine;

namespace BetterWorlds.Dungeons;

internal static class DungeonDress
{
    private static readonly System.Random Rng = new System.Random();
    private static readonly Dictionary<Vector2s, DressCounts> Counts = new Dictionary<Vector2s, DressCounts>();
    private static readonly Dictionary<string, string?> Agents = new Dictionary<string, string?>();

    /// <summary>What the last dressing of the interior in this zone made (for the Built event); zero for a zone never dressed.</summary>
    internal static DressCounts CountsFor(Vector2s zone) => Counts.TryGetValue(zone, out DressCounts c) ? c : default;

    /// <summary>Forgets what a world left behind (the counts and the path-agent cache).</summary>
    internal static void Reset()
    {
        Counts.Clear();
        Agents.Clear();
        DungeonChests.Reset();
    }

    // ---------------------------------------------------------------- which seam

    /// <summary>A table row by its name, or null (also on a client, where the synced table may not be loaded yet).</summary>
    internal static DungeonDef? RowByName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        try
        {
            return DungeonTables.Current.ByName(name);
        }
        catch (Exception e)
        {
            DungeonLog.WarnOnce("rowbyname", "the table could not be asked for a dungeon's row (" + e.GetType().Name + ": " + e.Message + ")");
            return null;
        }
    }

    /// <summary>The dresser a row means: the registered one it names, else the only one registered, else the built-in plain one (logged once when a row names one nobody registered).</summary>
    internal static IDungeonDresser DresserOf(DungeonDef? row)
    {
        IDungeonDresser? d = DungeonSeams.DresserFor(row);
        if (d != null) return d;
        string want = row?.Dresser ?? "";
        if (want.Length > 0 && !string.Equals(want, PlainDresser.PlainId, StringComparison.OrdinalIgnoreCase))
            DungeonLog.WarnOnce("nodresser" + want, $"{row!.Name}: the dresser '{want}' is not registered (is the plugin that provides it loaded?): the built-in plain dresser dresses it");
        return PlainDresser.Instance;
    }

    internal static IChestFiller FillerOf(DungeonDef? row)
    {
        IChestFiller? f = DungeonSeams.FillerFor(row);
        if (f != null) return f;
        string want = row?.ChestFiller ?? "";
        if (want.Length > 0 && !string.Equals(want, PlainFiller.PlainId, StringComparison.OrdinalIgnoreCase))
            DungeonLog.WarnOnce("nofiller" + want, $"{row!.Name}: the chest filler '{want}' is not registered: the built-in plain filler fills its chests");
        return PlainFiller.Instance;
    }

    // ---------------------------------------------------------------- the path agent for a body

    /// <summary>
    /// The path agent of a creature prefab at a body scale (DressRules.AgentFor over its capsule: Character.m_collider, or the prefab's CapsuleCollider, times the scale), or null when it keeps the
    /// prefab's own. The nav mesh is built per agent, so a shrunk troll that kept TrollSize (7 m of headroom) would still find no way through the halls its body now passes.
    /// </summary>
    internal static string? AgentFor(string prefabName, float scale)
    {
        GameObject? prefab = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefabName) : null;
        if (prefab == null) return null;
        string key = prefabName + "|" + scale.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        if (Agents.TryGetValue(key, out string? known)) return known;
        BaseAI? ai = prefab.GetComponent<BaseAI>();
        Character? ch = prefab.GetComponent<Character>();
        CapsuleCollider? cap = ch != null && ch.m_collider != null ? ch.m_collider : prefab.GetComponent<CapsuleCollider>();
        string? result = null;
        if (ai != null && cap != null)
        {
            Vector3 ls = prefab.transform.localScale;
            string native = ai.m_pathAgentType.ToString();
            result = DressRules.AgentFor(native, cap.radius, cap.height, ls.x, ls.y, ls.z, scale);
            DressRules.CapsuleSize(cap.radius, cap.height, ls.x, ls.y, ls.z, scale, out float r, out float h);
            DungeonLog.Info($"{prefabName} x{scale:0.###}: capsule {r:0.00} x {h:0.00} m, path agent {result ?? native}{(result != null ? $" (its own: {native})" : "")}");
        }
        Agents[key] = result;
        return result;
    }

    // ---------------------------------------------------------------- one creature, on the game's side

    /// <summary>The game's side of <see cref="DressRules.Apply"/>: ZDOs, the dresser seam, the prefab table.</summary>
    internal sealed class Host : ICreatureHost<ZDO>
    {
        internal readonly string Dungeon;
        internal readonly IDungeonDresser Dresser;

        internal Host(string dungeon, IDungeonDresser dresser)
        {
            Dungeon = dungeon; Dresser = dresser;
        }

        public bool HonorsFit => !(Dresser is PlainDresser);

        public bool Resolve(string key, out ResolvedClass spec)
        {
            spec = default;
            CreatureSpec? s = null;
            bool ok;
            try
            {
                ok = Dresser.TryResolve(key, out s);
            }
            catch (Exception e)
            {
                DungeonLog.WarnOnce("resolve" + Dresser.Id, $"the dresser '{Dresser.Id}' threw on TryResolve({key}) ({e.GetType().Name}: {e.Message}); the spawner makes its own creature");
                return false;
            }
            if (!ok || s == null || string.IsNullOrEmpty(s.Prefab))
            {
                DungeonLog.WarnOnce("noclass" + Dungeon + "|" + key, $"{Dungeon}: the dresser '{Dresser.Id}' does not know the creature class '{key}': the game's own creature stays");
                return false;
            }
            if (ZNetScene.instance == null || ZNetScene.instance.GetPrefab(s.Prefab) == null)
            {
                DungeonLog.WarnOnce("noprefab" + s.Prefab, $"{Dungeon}: the class '{key}' names the prefab {s.Prefab}, which this game does not have: the game's own creature stays");
                return false;
            }
            spec = new ResolvedClass(s.Prefab, s.Scale, s.Level);
            return true;
        }

        public string? AgentFor(string prefab, float finalScale) => DungeonDress.AgentFor(prefab, finalScale);

        public void WriteEngineKeys(ZDO z, string dungeon, int level, string? agent)
        {
            z.Set(DungeonKeys.OfHash, dungeon);
            if (agent != null) z.Set(DungeonKeys.AgentHash, agent);
            if (level > 1) z.Set(ZDOVars.s_level, level);
            if (!z.GetVec3(ZDOVars.s_spawnPoint, out Vector3 _)) z.Set(ZDOVars.s_spawnPoint, z.GetPosition());
        }

        public void WriteKeys(ZDO z, string key, in ResolvedClass spec, float finalScale)
        {
            CreatureDress dress = MakeDress(key, spec, finalScale, z.GetPosition());
            try
            {
                Dresser.WriteKeys(z, in dress);
            }
            catch (Exception e)
            {
                DungeonLog.WarnOnce("writekeys" + Dresser.Id, $"the dresser '{Dresser.Id}' threw in WriteKeys ({e.GetType().Name}: {e.Message}); that creature has only the engine's keys");
            }
        }

        /// <summary>The live object of a spawner-made creature (set by patch 9 before <see cref="DressRules.DressSpawned{T}"/>); null for the host of a ZDO-only dressing.</summary>
        internal ZNetView? Live;

        /// <summary>ONE dresser DressNow on a creature that woke before its keys. Never called for a creature remade as a ZDO (a reset's): the dresser's Awake hook dresses that one when it wakes.</summary>
        public void DressNow(ZDO z, in SpawnPick pick)
        {
            Character? c = Live != null ? Live.GetComponent<Character>() : null;
            if (c == null) return;
            if (pick.Class.Level > 1) c.SetLevel(pick.Class.Level);   // the stars are in the ZDO already (engine key); the live object wakes with the spawner's own
            CreatureDress dress = MakeDress(pick.Key, pick.Class, pick.FinalScale, c.transform.position);
            try
            {
                Dresser.DressNow(c, in dress);
            }
            catch (Exception e)
            {
                DungeonLog.WarnOnce("dressnow" + Dresser.Id, $"the dresser '{Dresser.Id}' threw in DressNow ({e.GetType().Name}: {e.Message}); the creature is dressed when it next wakes");
            }
            DungeonAgent.Apply(c, z);   // patch 10 ran at Awake, before the agent key existed
        }

        internal CreatureDress MakeDress(string key, in ResolvedClass spec, float finalScale, Vector3 home) =>
            new CreatureDress(Dungeon, key, new CreatureSpec { Prefab = spec.Prefab, Scale = spec.Scale, Level = spec.Level }, finalScale, home);

        public bool Replace(ZDO old, string prefabName, out ZDO made)
        {
            made = old;
            GameObject? prefab = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefabName) : null;
            if (prefab == null || ZDOMan.instance == null) return false;
            int hash = prefab.name.GetStableHashCode();
            Vector3 pos = old.GetPosition();
            ZNetView? view = prefab.GetComponent<ZNetView>();
            ZDO z = ZDOMan.instance.CreateNewZDO(pos, hash);
            z.SetPrefab(hash);                                          // CreateNewZDO does not store it
            z.SetPosition(pos);
            z.SetRotation(old.GetRotation());
            z.Persistent = true;                                        // ZNetView.Awake does not re-apply the prefab's flag to a ZDO it adopts
            z.Distant = view != null && view.m_distant;
            z.Type = view != null ? view.m_type : ZDO.ObjectType.Default;
            ZDOMan.instance.SetDirtySector(z);
            DungeonGhost.RemoveZdo(ZdoRef.Of(old));
            made = z;
            return true;
        }
    }

    // ---------------------------------------------------------------- the dressing (the SpawnLocation finalizer's hook)

    /// <summary>The Dress hook: dresses what the table dungeon's spawn made inside its interior. Returns the counts (zero for a row that dresses nothing).</summary>
    internal static DressCounts OnDress(LocationContext ctx)
    {
        DungeonDef? def = ctx.Def;
        if (def == null || DungeonInert.IsInert || ZDOMan.instance == null) return default;
        Vector2s zone = ZoneSystem.GetZone(ctx.Pos);
        if (!def.HasDressing)
        {
            Counts[zone] = default;
            return default;
        }
        ZDO? gen = ctx.HasGenerator ? ZDOMan.instance.GetZDO(ctx.Generator) : null;
        Vector3 c = gen != null ? gen.GetVec3(DungeonKeys.CenterHash, gen.GetPosition()) : ctx.Pos;
        Vector3 sz = gen != null ? gen.GetVec3(DungeonKeys.SizeHash, new Vector3(64f, 64f, 64f)) : new Vector3(64f, 64f, 64f);
        var box = new Box(c.x, c.y, c.z, sz.x, sz.y, sz.z);
        IDungeonDresser dresser = DresserOf(def);
        IChestFiller filler = FillerOf(def);
        var host = new Host(def.Name, dresser);
        string entries = def.CreatureString;
        int inside = 0, chests = 0, spawners = 0, creatures = 0;
        foreach (ZDO z in ctx.Made())
        {
            if (z == null || !z.IsValid()) continue;
            Vector3 p = z.GetPosition();
            if (!DungeonRules.Inside(box, p.x, p.y, p.z, DungeonRules.PadXZ, DungeonRules.PadY)) continue;
            GameObject? prefab = DungeonGhost.PrefabOf(z);
            if (prefab == null || prefab.name == DungeonRules.TombstonePrefab) continue;
            inside++;
            try
            {
                if (def.Chests.Count > 0 && prefab.GetComponentInChildren<Container>(true) is Container chest)
                {
                    if (DungeonChests.FillChest(z, chest, def, filler)) chests++;
                }
                else if (entries.Length > 0 && prefab.GetComponent<CreatureSpawner>() != null)
                {
                    z.Set(DungeonKeys.EntriesHash, entries);
                    z.Set(DungeonKeys.OfHash, def.Name);
                    z.Set(DungeonKeys.MinMinutesHash, def.RespawnMinMinutes);
                    z.Set(DungeonKeys.MaxMinutesHash, def.RespawnMaxMinutes);
                    z.Set(DungeonKeys.NextMinutesHash, DungeonRules.RollMinutes(def.RespawnMinMinutes, def.RespawnMaxMinutes, Rng));
                    z.Set(DungeonKeys.MultHash, DressRules.MultiplierOf(DungeonApi.Settings.RespawnMultiplier));
                    spawners++;
                }
                else if (entries.Length > 0 && prefab.GetComponent<Character>() is Character ch && !(ch is Player))
                {
                    if (DressRules.ReplaceCreature(host, z, def.Name, entries, Rng.NextDouble())) creatures++;
                }
            }
            catch (Exception e)
            {
                DungeonLog.WarnOnce("dressing" + prefab.name, $"dressing {prefab.name} in {def.Name} failed ({e.GetType().Name}: {e.Message}); it is left as the game made it");
            }
        }
        var counts = new DressCounts(chests, spawners, creatures);
        Counts[zone] = counts;
        string when = DungeonContext.PendingReset != null ? "reset #" + DungeonContext.PendingReset.Count : "built";
        DungeonChests.LastPlans.TryGetValue(def.Name, out ChestAllocation? plan);
        DungeonLog.Info($"{def.Name} dressed ({when}): {inside} interior object(s); {chests} chest(s) filled by '{filler.Id}'" +
                        (plan != null ? $" (planned {plan.Planned}, {plan.NativeLeveled + plan.Placed} placed: {plan.NativeLeveled} of the rooms' own and {plan.Placed} extra)" : "") +
                        $", {spawners} spawner(s) and {creatures} creature(s) by '{dresser.Id}'");
        return counts;
    }
}
