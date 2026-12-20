using System;
using System.Collections;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using Newtonsoft.Json;
using UnityEngine;

namespace BetterWorlds.Towns.Core;

/// <summary>
/// One town record (towns.json). The web studio writes <c>TownName</c>; <c>Name</c> is the canonical key and both are accepted.
/// <c>Center.y == 0</c> means "use the terrain height". <c>Buildings</c> in a studio export is a preview only and is ignored.
/// </summary>
[Serializable]
public class TownState
{
    public string Name = "Frontier Town";
    [JsonProperty("TownName")] public string TownNameAlias { set { if (!string.IsNullOrWhiteSpace(value)) Name = value; } }
    public Vector3 Center;
    public float Radius = 60f;
    public bool SpawnNPCs = true;
    public bool IsHostileStronghold;
    public bool IsLiberated;
    public string StrongholdFaction = "Greydwarf"; // Greydwarf, Fuling, Draugr (Bandit is accepted and treated as Fuling)

    // Added after 1.1.0 (runtime state kept with the town)
    public bool GarrisonSpawned;
    public bool GuardsSpawned;
    public bool SmellatoryTerritory;
    public bool SmellatorySanctuary = true;
    public bool SmellatoryIndestructible = true;
}

/// <summary>Manages town records, their guards / garrisons, liberation of hostile strongholds, and the sanctuary rule for liberated towns.</summary>
public static class TownPopulationEngine
{
    public const string ConfigFileName = "towns.json";
    public const string StateFileName = "towns_state.json";
    internal const string TownTag = "bw_town";
    internal const string GarrisonTag = "bw_garrison";

    public static readonly List<TownState> ActiveTowns = [];

    [Serializable]
    private class TownsWrapper
    {
        public List<TownState> towns = [];
    }

    // ------------------------------------------------------------------------------------------------------ persistence
    public static bool Reload(string reason)
    {
        string? json = WorldConfigStore.ReadText(ConfigFileName);
        if (json == null) return true;   // no file: no towns
        if (!BetterJson.TryDeserialize(json, out TownsWrapper? wrapper, out string? error) || wrapper == null)
        {
            Plugin.Log?.LogError($"[BetterTowns] {ConfigFileName} could not be read ({error}). Keeping the last good towns; the file was not touched.");
            return false;
        }
        List<TownState> list = SanitizeTowns(wrapper.towns, out int changed, out int dropped);
        if (changed > 0 || dropped > 0)
            Plugin.Log?.LogWarning($"[BetterTowns] {ConfigFileName}: {changed} value(s) clamped into their allowed range, {dropped} entr{(dropped == 1 ? "y" : "ies")} dropped (no name, not a number, duplicate or over the limits).");
        ActiveTowns.Clear();
        ActiveTowns.AddRange(list);
        Plugin.Log?.LogInfo($"[BetterTowns] Loaded {ConfigFileName} ({reason}): {ActiveTowns.Count} town(s).");
        return true;
    }

    // Limits applied at load (a remote admin's upload is only checked for being finite, so every value is range-checked here).
    // x / z in metres from the world centre: the largest world there can be (world.json: radius 100,000 m and an edge of 2,000 m); a file is read at the menu too, where the world's own size is not known yet.
    internal const float WorldLimit = 102000f;
    internal const float MinY = -1000f, MaxY = 4000f;       // Center.y == 0 means "terrain height"
    internal const float MinRadius = 10f, MaxRadius = 2000f;
    internal const int MaxTowns = 128, MaxNameLength = 64, MaxFactionLength = 32;

    /// <summary>Clamps every number, caps names and the list, drops towns without a name / position and duplicates (the registry is keyed by name).</summary>
    internal static List<TownState> SanitizeTowns(List<TownState>? towns, out int changed, out int dropped)
    {
        int c = 0, d = 0;
        var list = new List<TownState>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        float Cl(float v, float lo, float hi, float fallback)
        {
            float r = float.IsNaN(v) || float.IsInfinity(v) ? fallback : (v < lo ? lo : (v > hi ? hi : v));
            if (!(r == v)) c++;
            return r;
        }
        foreach (TownState t in towns ?? [])
        {
            if (t == null || string.IsNullOrWhiteSpace(t.Name)) { d++; continue; }
            if (float.IsNaN(t.Center.x) || float.IsNaN(t.Center.z) || float.IsInfinity(t.Center.x) || float.IsInfinity(t.Center.z)) { d++; continue; }
            if (list.Count >= MaxTowns) { d++; continue; }
            if (t.Name.Length > MaxNameLength) { t.Name = t.Name.Substring(0, MaxNameLength); c++; }
            if (!names.Add(t.Name)) { d++; continue; }
            if (t.StrongholdFaction == null) t.StrongholdFaction = "Greydwarf";
            else if (t.StrongholdFaction.Length > MaxFactionLength) { t.StrongholdFaction = t.StrongholdFaction.Substring(0, MaxFactionLength); c++; }
            float x = Cl(t.Center.x, -WorldLimit, WorldLimit, 0f);
            float z = Cl(t.Center.z, -WorldLimit, WorldLimit, 0f);
            float y = Cl(t.Center.y, MinY, MaxY, 0f);
            if (x != t.Center.x || y != t.Center.y || z != t.Center.z) t.Center = new Vector3(x, y, z);
            t.Radius = Cl(t.Radius, MinRadius, MaxRadius, 60f);
            list.Add(t);
        }
        changed = c;
        dropped = d;
        return list;
    }

    public static bool Save()
    {
        bool ok = WorldConfigStore.WriteText(ConfigFileName, BetterJson.ToJson(new TownsWrapper { towns = new List<TownState>(ActiveTowns) }, true));
        if (ok) Plugin.Log?.LogInfo($"[BetterTowns] Saved {ConfigFileName} to {WorldConfigStore.ResolveWritePath(ConfigFileName)}");
        return ok;
    }

    public static void Reset()
    {
        ActiveTowns.Clear();
        TownBakeRegistry.Reset();
    }

    // ------------------------------------------------------------------------------------------------------ queries
    public static TownState RegisterTown(string name, Vector3 center, float radius, bool isStronghold = false, bool spawnNPCs = true)
    {
        TownState? old = ActiveTowns.Find(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        var town = new TownState
        {
            Name = name,
            Center = center,
            Radius = radius,
            SpawnNPCs = spawnNPCs,
            IsHostileStronghold = isStronghold,
            IsLiberated = !isStronghold,
            // A re-bake of the same town keeps what already happened to it
            GarrisonSpawned = old != null && old.GarrisonSpawned && isStronghold,
            GuardsSpawned = false
        };
        ActiveTowns.RemoveAll(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        ActiveTowns.Add(town);
        return town;
    }

    public static bool IsInsideAnyTown(Vector3 pos, out TownState? foundTown)
    {
        foreach (var town in ActiveTowns)
        {
            float dx = pos.x - town.Center.x, dz = pos.z - town.Center.z;
            if (dx * dx + dz * dz <= town.Radius * town.Radius)
            {
                foundTown = town;
                return true;
            }
        }
        foundTown = null;
        return false;
    }

    /// <summary>Terrain height for a town point whose stored height is 0.</summary>
    public static Vector3 WithGround(Vector3 p)
    {
        if (Heightmap.GetHeight(new Vector3(p.x, 0f, p.z), out float h)) p.y = h;
        else if (WorldGenerator.instance != null) p.y = WorldGenerator.instance.GetHeight(p.x, p.z);
        return p;
    }

    // ------------------------------------------------------------------------------------------------------ people
    private static readonly Dictionary<string, string> GarrisonPrefabs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Greydwarf"] = "Greydwarf_Elite",
        ["Fuling"] = "Goblin",
        ["Bandit"] = "Goblin",
        ["Draugr"] = "Draugr_Elite",
    };

    internal static string GarrisonPrefabFor(string faction)
        => GarrisonPrefabs.TryGetValue(faction ?? "", out string? p) ? p : "Greydwarf_Elite";

    /// <summary>Spawns the town's people. Returns a plain-language result; nothing is claimed that did not happen.</summary>
    public static string PopulateTown(TownState town)
    {
        if (ZNetScene.instance == null) return "No world is loaded; nobody was spawned.";

        if (town.IsHostileStronghold && !town.IsLiberated)
        {
            if (town.GarrisonSpawned) return $"'{town.Name}' already has its garrison; nothing new was spawned.";
            int n = SpawnStrongholdGarrison(town);
            if (n > 0) { town.GarrisonSpawned = true; return $"Spawned a {town.StrongholdFaction} garrison of {n} at '{town.Name}'. Kill all of them to liberate the town."; }
            return $"The garrison prefab '{GarrisonPrefabFor(town.StrongholdFaction)}' does not exist in this game, so NOBODY was spawned at '{town.Name}'.";
        }
        if (town.SpawnNPCs)
        {
            if (town.GuardsSpawned) return $"'{town.Name}' already has its guards; nothing new was spawned.";
            int n = SpawnGuards(town);
            if (n > 0) { town.GuardsSpawned = true; return $"Spawned {n} friendly Dverger guard(s) at '{town.Name}'. (Merchants are not spawned: traders only exist at their own locations.)"; }
            return $"The guard prefab 'Dverger' does not exist in this game, so NOBODY was spawned at '{town.Name}'.";
        }
        return $"'{town.Name}' is set to spawn no inhabitants.";
    }

    private static int SpawnGuards(TownState town)
    {
        GameObject? prefab = ZNetScene.instance.GetPrefab("Dverger");
        if (prefab == null) { Plugin.Log?.LogWarning("[BetterTowns] Prefab 'Dverger' not found; no guards spawned."); return 0; }

        int spawned = 0;
        for (int i = 0; i < 2; i++)
        {
            float side = i == 0 ? -1f : 1f;
            Vector3 p = WithGround(town.Center + new Vector3(side * town.Radius * 0.7f, 0f, 0f));
            p.y += 0.5f;
            GameObject go = UnityEngine.Object.Instantiate(prefab, p, Quaternion.identity);
            var view = go.GetComponent<ZNetView>();
            if (view != null && view.IsValid()) view.GetZDO().Set(TownTag.GetStableHashCode(), town.Name);
            // Tamed Dverger are friendly to players (BaseAI.IsEnemy); unlike a local faction change this lives in the ZDO, so it survives owner changes.
            go.GetComponent<Character>()?.SetTamed(true);
            spawned++;
        }
        Plugin.Log?.LogInfo($"[BetterTowns] Spawned {spawned} tamed Dverger guard(s) at '{town.Name}'.");
        return spawned;
    }

    private static int SpawnStrongholdGarrison(TownState town)
    {
        string prefabName = GarrisonPrefabFor(town.StrongholdFaction);
        GameObject? prefab = ZNetScene.instance.GetPrefab(prefabName);
        if (prefab == null) { Plugin.Log?.LogWarning($"[BetterTowns] Prefab '{prefabName}' not found; no garrison spawned."); return 0; }

        int spawned = 0;
        for (int i = 0; i < 4; i++)
        {
            float angle = i * (Mathf.PI * 0.5f);
            Vector3 p = WithGround(town.Center + new Vector3(Mathf.Cos(angle) * (town.Radius * 0.4f), 0f, Mathf.Sin(angle) * (town.Radius * 0.4f)));
            p.y += 0.5f;
            GameObject go = UnityEngine.Object.Instantiate(prefab, p, Quaternion.identity);
            var view = go.GetComponent<ZNetView>();
            if (view != null && view.IsValid()) view.GetZDO().Set(GarrisonTag.GetStableHashCode(), town.Name);
            spawned++;
        }
        Plugin.Log?.LogInfo($"[BetterTowns] Spawned {spawned} {prefabName} at the stronghold '{town.Name}'.");
        return spawned;
    }

    // ------------------------------------------------------------------------------------------------------ liberation
    private static bool checking;
    private static float nextCheck;
    /// <summary>The longest one scan of the world's objects may take (it runs a slice a frame).</summary>
    private const float MaxScanSeconds = 600f;

    /// <summary>Host / server only: liberates hostile strongholds whose garrison is gone. Cheap to call every frame.</summary>
    public static void TickLiberation(MonoBehaviour host)
    {
        if (checking || Time.realtimeSinceStartup < nextCheck) return;
        nextCheck = Time.realtimeSinceStartup + 15f;
        if (!WorldConfigStore.InWorld || ZNet.instance == null || !ZNet.instance.IsServer() || ZDOMan.instance == null) return;

        List<TownState>? due = null;
        foreach (TownState t in ActiveTowns)
            if (t.IsHostileStronghold && !t.IsLiberated && t.GarrisonSpawned) (due ??= new List<TownState>()).Add(t);
        if (due == null) return;
        checking = true;
        host.StartCoroutine(CheckRoutine(due));
    }

    public static void ResetTicker() { checking = false; nextCheck = 0f; }

    private static IEnumerator CheckRoutine(List<TownState> towns)
    {
        try
        {
            foreach (TownState town in towns)
            {
                string prefab = GarrisonPrefabFor(town.StrongholdFaction);
                var zdos = new List<ZDO>();
                int index = 0;
                // The game's own scan of the world's objects, a slice of its sector lists per call (it stops after 400 lists that hold objects, and walks the whole sector array, which is 2 MB in the
                // game's own sectors and up to 32 MB or more in a wide world). It is asked until it says it is done: stopping early would count the garrison as gone and liberate the town.
                ZDOMan? man = ZDOMan.instance;
                float scanStart = Time.realtimeSinceStartup;
                bool finished = false;
                while (man != null && ReferenceEquals(man, ZDOMan.instance))
                {
                    if (man.GetAllZDOsWithPrefabIterative(prefab, zdos, ref index)) { finished = true; break; }
                    if (Time.realtimeSinceStartup - scanStart > MaxScanSeconds) break;
                    yield return null;
                }
                if (man == null || !ReferenceEquals(man, ZDOMan.instance)) yield break;
                if (!finished)
                {
                    Plugin.Log?.LogWarning($"[BetterTowns] The check of the garrison of '{town.Name}' did not finish in {MaxScanSeconds:0} s (the world has too many objects to scan in that time); the stronghold stays as it is and the check runs again.");
                    continue;
                }

                int alive = 0;
                int tag = GarrisonTag.GetStableHashCode();
                foreach (ZDO z in zdos)
                    if (z != null && z.IsValid() && z.GetString(tag, "") == town.Name) alive++;

                if (alive == 0 && !town.IsLiberated)
                    LiberateSettlement(town);
            }
        }
        finally
        {
            checking = false;
        }
    }

    /// <summary>Liberates a hostile stronghold (called when its garrison is dead, or from the Studio button): it becomes a protected town.</summary>
    public static void LiberateSettlement(TownState town)
    {
        town.IsLiberated = true;
        town.IsHostileStronghold = false;

        string smellatory = "";
        if (town.SmellatoryTerritory)
        {
            SmellatoryTownBridge.Result r = SmellatoryTownBridge.SyncTerritory(town.Name, TownCenter(town), town.Radius, town.SmellatorySanctuary, town.SmellatoryIndestructible, noMonsters: true);
            smellatory = " " + r.Message;
        }

        string people = town.SpawnNPCs ? " " + PopulateTown(town) : "";
        Save();

        string msg = $"'{town.Name}' has been liberated. Hostile monsters no longer spawn inside its {town.Radius:F0} m radius.{smellatory}{people}";
        Plugin.Log?.LogInfo($"[BetterTowns] {msg}");
        try
        {
            if (Player.m_localPlayer != null)
                Player.m_localPlayer.Message(MessageHud.MessageType.Center, $"{town.Name} liberated");
        }
        catch { /* best effort */ }
    }

    internal static Vector3 TownCenter(TownState town) => Mathf.Abs(town.Center.y) > 0.001f ? town.Center : WithGround(town.Center);
}
