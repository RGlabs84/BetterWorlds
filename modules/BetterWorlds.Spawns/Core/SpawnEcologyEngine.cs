using System;
using System.Collections.Generic;
using BepInEx.Logging;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Spawns.Core;

/// <summary>
/// A circular ecology zone from the spawn studio. <see cref="category"/>: <c>sanctuary</c> blocks hostile spawns inside the circle;
/// <c>peaks</c> lifts the altitude and slope limits of spawn entries inside the circle AND adds <see cref="starBonus"/>;
/// <c>apex</c> (and any other value) only adds <see cref="starBonus"/>: the chance, in percent, that a creature gains a level (star) per step.
/// </summary>
[Serializable]
public class SpawnZone
{
    public string name = "Spawn Zone";
    public float x;
    public float z;
    public float radius = 500f;
    public string color = "#ff8833";
    public string category = "apex";
    public float starBonus = 25f;
}

/// <summary>
/// Territorial ecology for creature spawning.
///
/// Identity by default: with no config file nothing changes (no sanctuary, no bonus stars, no peak lift); every feature is opt-in.
///
/// How it works, honestly:
///  * Spawning in Valheim runs on the client that owns a chunk's spawn controller (a dedicated server never spawns world creatures),
///    so these settings must be identical on every client; the host's file is synced to clients as a read-only copy.
///  * The shared SpawnData entries are NEVER modified. Rate and star changes are made on cached copies (SpawnData.Clone), and the vanilla
///    spawn loop is simply given the copies.
/// </summary>
public static class SpawnEcologyEngine
{
    internal static ManualLogSource? Log;
    public const string ConfigFileName = "better_spawns_config.json";

    // Global parameters
    public static bool EnableEcology = true;
    public static float GlobalSpawnMultiplier = 1.0f;
    public static bool LiftPeakAltitude = false;
    public static float PeakMaxAltitude = 4000f;
    public static float PeakMaxTilt = 65f;
    /// <summary>Ground at or above this altitude (metres above sea level) counts as 'high ground' for the peak lift.</summary>
    public static float PeakStartAltitude = 100f;

    // Sanctuary around the start temple (the sacrificial stones)
    public static bool EnableSanctuary = false;
    public static float SanctuaryRadius = 500f;

    // Apex Wilderness (outer ring, measured from the world centre)
    public static bool EnableApexWilderness = false;
    /// <summary>
    /// Where the apex ring starts, in metres from the world centre. 0 (or a missing value in the file) means AUTOMATIC: <see cref="VanillaApexRadius"/> in a
    /// vanilla-sized layout and <c>5000 m x LayoutRatio</c> in a scaled one, so the ring stays at the same place on the map of a bigger world. Any value above 0 is a
    /// number of metres the user chose and is used exactly as given in every world size. Use <see cref="EffectiveApexRadius"/> to read the metres in use.
    /// </summary>
    public static float ApexWildernessRadius = 0f;
    /// <summary>The ring's start in a vanilla-sized layout, and what an automatic radius scales.</summary>
    public const float VanillaApexRadius = 5000f;
    /// <summary>The ring never starts closer to the centre than this.</summary>
    public const float MinApexRadius = 1000f;
    public static float ApexStarBonus = 0.25f; // chance per level step = this x 100 %

    public static readonly List<SpawnZone> Zones = new();

    /// <summary>Time the current world finished loading (for the start-temple lookup grace period).</summary>
    internal static float WorldStartTime;
    private static Vector3 templeCenter;
    private static bool templeKnown;
    private static float nextTempleCheck;
    private static bool templeFallbackLogged;

    // Hostile identification ------------------------------------------------------------------------------------------------
    private static readonly Dictionary<int, bool> HostileByPrefab = new();

    private static readonly HashSet<string> HostileKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "greydwarf", "greyling", "neck", "troll", "skeleton", "ghost", "blob", "draugr", "leech", "wraith", "wolf", "fenring",
        "golem", "hatchling", "bat", "serpent", "abomination", "surtling", "ulv", "lox", "deathsquito", "goblin", "fuling", "seeker",
        "gjall", "tick", "dverger", "charred", "asksvin", "morgen", "volture", "growth"
    };

    /// <summary>
    /// Hostile = a Character whose faction is not Players / AnimalsVeg / PlayerSpawned / TrainingDummy (so Greylings, Necks, Hatchlings, Bats,
    /// Serpents, ... are included), or a boss. Falls back to a name list for prefabs without a Character component.
    /// </summary>
    public static bool IsHostilePrefab(GameObject? prefab)
    {
        if (prefab == null) return false;
        int id = prefab.GetInstanceID();
        if (HostileByPrefab.TryGetValue(id, out bool cached)) return cached;
        bool result;
        Character? ch = prefab.GetComponent<Character>();
        if (ch != null) result = IsHostileFaction(ch);
        else result = IsHostileName(prefab.name);
        HostileByPrefab[id] = result;
        return result;
    }

    public static bool IsHostileFaction(Character ch)
    {
        if (ch.m_boss) return true;
        switch (ch.m_faction)
        {
            case Character.Faction.Players:
            case Character.Faction.AnimalsVeg:
            case Character.Faction.PlayerSpawned:
            case Character.Faction.TrainingDummy:
                return false;
            default:
                return true;
        }
    }

    /// <summary>Name-based fallback.</summary>
    public static bool IsHostileName(string? prefabName)
    {
        if (string.IsNullOrEmpty(prefabName)) return false;
        foreach (var keyword in HostileKeywords)
            if (prefabName!.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    // Zones -----------------------------------------------------------------------------------------------------------------
    /// <summary>Centre of the start-temple sanctuary: the real StartTemple location of this world (known on the server and, via the map icons, on clients).</summary>
    public static bool TryGetSanctuaryCenter(out Vector3 center)
    {
        // The real temple is latched as soon as it is known. The world-centre fallback is NEVER latched: it is only used while the real
        // position is still missing (a client waits for the server's LocationIcons message), and the lookup keeps being retried, so every
        // machine ends up with the same centre.
        if (templeKnown)
        {
            center = templeCenter;
            return true;
        }

        ZoneSystem? zs = ZoneSystem.instance;
        if (Time.realtimeSinceStartup >= nextTempleCheck && zs != null && ZNet.instance != null)
        {
            nextTempleCheck = Time.realtimeSinceStartup + (Time.realtimeSinceStartup - WorldStartTime < 120f ? 2f : 10f);
            string name = "StartTemple";
            try { if (Game.instance != null && !string.IsNullOrEmpty(Game.instance.m_StartLocation)) name = Game.instance.m_StartLocation; } catch { /* default name */ }
            if (zs.GetLocationIcon(name, out Vector3 pos))
            {
                templeCenter = pos;
                templeKnown = true;
                center = pos;
                Log?.LogInfo($"[BetterSpawns] Sanctuary centre = this world's {name} at ({pos.x:F0}, {pos.z:F0}).");
                return true;
            }
        }

        // Real position not known (yet). After a 20 s grace period use the world centre meanwhile, without remembering it.
        if (zs != null && ZNet.instance != null && Time.realtimeSinceStartup - WorldStartTime > 20f)
        {
            center = Vector3.zero;
            if (!templeFallbackLogged)
            {
                templeFallbackLogged = true;
                Log?.LogWarning("[BetterSpawns] This world's start temple position is not known yet; the central sanctuary uses the world centre (0,0) until it is (the lookup keeps retrying).");
            }
            return true;
        }

        center = Vector3.zero;
        return false;
    }

    public static bool IsInSanctuary(Vector3 pos)
    {
        if (!EnableEcology) return false;
        if (EnableSanctuary && TryGetSanctuaryCenter(out Vector3 c))
        {
            float dx = pos.x - c.x, dz = pos.z - c.z;
            if (dx * dx + dz * dz < SanctuaryRadius * SanctuaryRadius) return true;
        }
        for (int i = 0; i < Zones.Count; i++)
        {
            SpawnZone z = Zones[i];
            if (!IsCategory(z, "sanctuary")) continue;
            float dx = pos.x - z.x, dz = pos.z - z.z;
            if (dx * dx + dz * dz < z.radius * z.radius) return true;
        }
        return false;
    }

    /// <summary>Is this point inside a 'peaks' zone?</summary>
    public static bool InPeaksZone(Vector3 pos)
    {
        for (int i = 0; i < Zones.Count; i++)
        {
            SpawnZone z = Zones[i];
            if (!IsCategory(z, "peaks")) continue;
            float dx = pos.x - z.x, dz = pos.z - z.z;
            if (dx * dx + dz * dz < z.radius * z.radius) return true;
        }
        return false;
    }

    /// <summary>Level-up chance (percent per step) for creatures spawned in the chunk centred here, or -1 for vanilla.</summary>
    public static float LevelChanceAt(Vector3 chunkCenter)
    {
        float chance = -1f;
        if (EnableApexWilderness && new Vector2(chunkCenter.x, chunkCenter.z).magnitude >= EffectiveApexRadius())
            chance = Mathf.Clamp(ApexStarBonus * 100f, 5f, 80f);
        for (int i = 0; i < Zones.Count; i++)
        {
            SpawnZone z = Zones[i];
            if (IsCategory(z, "sanctuary") || z.starBonus <= 0f) continue;
            float dx = chunkCenter.x - z.x, dz = chunkCenter.z - z.z;
            if (dx * dx + dz * dz > z.radius * z.radius) continue;
            chance = Mathf.Max(chance, Mathf.Clamp(z.starBonus, 5f, 80f));
        }
        return chance;
    }

    /// <summary>True while the apex ring's start follows the layout (nothing was chosen).</summary>
    public static bool ApexRadiusIsAutomatic => !(ApexWildernessRadius > 0f);

    /// <summary>The metres the apex ring starts at in the loaded world.</summary>
    public static float EffectiveApexRadius() => ResolveApexRadius(ApexWildernessRadius, WorldSize.Current.LayoutRatio);

    /// <summary>The apex ring's start for a chosen radius (0 = automatic) in a layout this many times vanilla's. A chosen radius is never scaled.</summary>
    public static float ResolveApexRadius(float chosen, double layoutRatio)
    {
        if (chosen > 0f && Finite(chosen)) return Mathf.Max(MinApexRadius, chosen);
        double ratio = layoutRatio > 0.0 && !double.IsInfinity(layoutRatio) ? layoutRatio : 1.0;
        return Mathf.Max(MinApexRadius, (float)(VanillaApexRadius * ratio));
    }

    /// <summary>
    /// The largest radius a zone may have (a sanity limit): 20000 m in a vanilla-sized world, in proportion to the world's total radius (world radius + edge)
    /// when that is larger. Zones are drawn in absolute metres and are never scaled, only the limit follows the world.
    /// </summary>
    public static float MaxZoneRadius() => MaxZoneRadiusFor(WorldSize.Current.TotalRadius);

    public static float MaxZoneRadiusFor(float totalRadius) => 20000f * ExtentRatio(totalRadius);

    /// <summary>The world's total radius over vanilla's 10500 m, never below 1.</summary>
    public static float ExtentRatio(float totalRadius) => Finite(totalRadius) && totalRadius > 10500f ? totalRadius / 10500f : 1f;

    private static bool IsCategory(SpawnZone z, string cat) => string.Equals(z.category, cat, StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns the peak-ecology description of a point for the Studio overlay.</summary>
    public static string GetEcologyZoneName(Vector3 pos)
    {
        if (IsInSanctuary(pos)) return "Peaceful Sanctuary";
        if (InPeaksZone(pos)) return "Peaks zone";
        if (LevelChanceAt(new Vector3(pos.x, 0f, pos.z)) > 0f) return "Apex / bonus-star zone";
        return "Standard Frontier";
    }

    // Candidate evaluation ----------------------------------------------------------------------------------------------------
    /// <summary>Is a spawn of this entry allowed at this point? (hostile creatures are refused inside sanctuaries)</summary>
    public static bool EvaluateCandidate(SpawnSystem.SpawnData data, Vector3 pos)
    {
        if (!EnableEcology || data == null) return true;
        if (IsInSanctuary(pos) && IsHostilePrefab(data.m_prefab)) return false;
        return true;
    }

    // Copies of the shared SpawnData ----------------------------------------------------------------------------------------------
    private static readonly Dictionary<List<SpawnSystem.SpawnData>, Dictionary<int, List<SpawnSystem.SpawnData>>> ListClones = new();
    private static readonly Dictionary<SpawnSystem.SpawnData, RelaxedCopy> Relaxed = new();

    private struct RelaxedCopy
    {
        public float MaxAlt, MaxTilt;
        public SpawnSystem.SpawnData Copy;
    }

    /// <summary>
    /// The list the vanilla loop should iterate for the chunk centred at <paramref name="chunkCenter"/>: the original list when nothing
    /// changes, otherwise a cached list of copies with the scaled spawn interval and/or bonus star chance, and the spawn map's decision
    /// for the zone (Better Continents' spawn map: <c>+Creature</c> gets every biome, <c>-Creature</c> and <c>none</c> no biome, on the copy).
    /// The spawn map applies whether or not the ecology is on: it is part of the world.
    /// </summary>
    public static List<SpawnSystem.SpawnData> ListFor(List<SpawnSystem.SpawnData> original, Vector3 chunkCenter)
    {
        // Better Continents decides once per zone, at the spawn controller's position (the zone's centre): the entry of the nearest pixel.
        BetterWorlds.Director.Core.Maps.BcSpawnEntry? mapEntry = null;
        int mapKey = 0;
        BetterWorlds.Director.Core.Maps.SpawnMapData? map = SpawnMap.Current;
        if (map != null)
        {
            byte index = map.Map.IndexAt(chunkCenter.x, chunkCenter.z);
            mapEntry = map.Map.Legend.EntryAt(index);
            if (mapEntry != null) mapKey = index + 1;
        }

        float mult = Mathf.Round(Mathf.Clamp(GlobalSpawnMultiplier, 0.1f, 5f) * 20f) / 20f;   // 0.05 steps keep the cache small
        float chance = EnableEcology ? LevelChanceAt(chunkCenter) : -1f;
        int chanceKey = chance < 0f ? -1 : Mathf.RoundToInt(chance);
        bool rate = EnableEcology && Mathf.Abs(mult - 1f) > 0.001f;
        if (!rate && chanceKey < 0 && mapEntry == null) return original;

        int key = ((rate ? Mathf.RoundToInt(mult * 100f) : 100) * 1000 + (chanceKey + 1)) * 257 + mapKey;
        if (!ListClones.TryGetValue(original, out var perKey))
        {
            perKey = new Dictionary<int, List<SpawnSystem.SpawnData>>();
            ListClones[original] = perKey;
        }
        if (perKey.TryGetValue(key, out var list)) return list;
        if (perKey.Count > 48) { perKey.Clear(); Relaxed.Clear(); }   // slider dragging: drop stale variants (and the relaxed copies keyed by them)

        list = new List<SpawnSystem.SpawnData>(original.Count);
        foreach (var s in original)
        {
            if (s == null) { list.Add(s!); continue; }
            var c = s.Clone();
            if (rate) c.m_spawnInterval = Mathf.Max(Mathf.Min(s.m_spawnInterval, 1f), s.m_spawnInterval / mult);
            if (chanceKey >= 0)
            {
                c.m_maxLevel = Mathf.Max(s.m_maxLevel, 3);
                c.m_overrideLevelupChance = chanceKey;
            }
            if (mapEntry != null)
            {
                var rule = BetterWorlds.Director.Core.Maps.SpawnMapData.Rule(mapEntry, s.m_prefab ? s.m_prefab.name : null);
                c.m_biome = (Heightmap.Biome)BetterWorlds.Director.Core.Maps.SpawnMapData.BiomeMask(rule, (int)s.m_biome);
            }
            list.Add(c);
        }
        perKey[key] = list;
        return list;
    }

    /// <summary>
    /// For the spawn-point check: a copy of <paramref name="spawn"/> whose altitude and slope limits are lifted when <paramref name="point"/> is
    /// on high ground (peak lift) or inside a 'peaks' zone. Returns the original when nothing applies.
    /// </summary>
    public static SpawnSystem.SpawnData RelaxFor(SpawnSystem.SpawnData spawn, Vector3 point)
    {
        if (!EnableEcology || spawn == null) return spawn!;
        bool high = false;
        if (LiftPeakAltitude)
        {
            WorldGenerator? wg = WorldGenerator.instance;
            if (wg != null) high = wg.GetHeight(point.x, point.z) - 30f >= PeakStartAltitude;
        }
        if (!high && !InPeaksZone(point)) return spawn;

        float maxAlt = Mathf.Max(spawn.m_maxAltitude, PeakMaxAltitude);
        float maxTilt = Mathf.Max(spawn.m_maxTilt, PeakMaxTilt);
        if (maxAlt <= spawn.m_maxAltitude && maxTilt <= spawn.m_maxTilt) return spawn;

        if (Relaxed.TryGetValue(spawn, out var r) && Mathf.Approximately(r.MaxAlt, maxAlt) && Mathf.Approximately(r.MaxTilt, maxTilt))
            return r.Copy;
        var copy = spawn.Clone();
        copy.m_maxAltitude = maxAlt;
        copy.m_maxTilt = maxTilt;
        if (Relaxed.Count > 512) Relaxed.Clear();
        Relaxed[spawn] = new RelaxedCopy { MaxAlt = maxAlt, MaxTilt = maxTilt, Copy = copy };
        return copy;
    }

    public static void ClearCaches()
    {
        ListClones.Clear();
        Relaxed.Clear();
        HostileByPrefab.Clear();
    }

    // Persistence -------------------------------------------------------------------------------------------------------------
    public static string ToJson()
    {
        var cfg = new SpawnsConfigDto
        {
            enableEcology = EnableEcology,
            globalSpawnMultiplier = GlobalSpawnMultiplier,
            liftPeakAltitude = LiftPeakAltitude,
            peakMaxAltitude = PeakMaxAltitude,
            peakMaxTilt = PeakMaxTilt,
            peakStartAltitude = PeakStartAltitude,
            enableSanctuary = EnableSanctuary,
            sanctuaryRadius = SanctuaryRadius,
            enableApexWilderness = EnableApexWilderness,
            apexWildernessRadius = ApexWildernessRadius,
            apexStarBonus = ApexStarBonus,
            customZones = new List<SpawnZone>(Zones)
        };
        return BetterJson.ToJson(cfg, true);
    }

    /// <summary>Parses and applies a configuration. On a parse error nothing changes and the error is returned.</summary>
    public static bool TryApplyJson(string? json, out string? error)
    {
        if (!BetterJson.TryDeserialize(json, out SpawnsConfigDto? cfg, out error) || cfg == null) return false;

        EnableEcology = cfg.enableEcology;
        GlobalSpawnMultiplier = Clamp(cfg.globalSpawnMultiplier, 0.1f, 5.0f, 1f);
        LiftPeakAltitude = cfg.liftPeakAltitude;
        PeakMaxAltitude = Mathf.Max(500f, Finite(cfg.peakMaxAltitude) ? cfg.peakMaxAltitude : 4000f);
        PeakMaxTilt = Clamp(cfg.peakMaxTilt, 30f, 85f, 65f);
        PeakStartAltitude = Clamp(cfg.peakStartAltitude, 0f, 1000f, 100f);
        EnableSanctuary = cfg.enableSanctuary;
        SanctuaryRadius = Mathf.Max(0f, Finite(cfg.sanctuaryRadius) ? cfg.sanctuaryRadius : 500f);
        EnableApexWilderness = cfg.enableApexWilderness;
        ApexWildernessRadius = Finite(cfg.apexWildernessRadius) && cfg.apexWildernessRadius > 0f ? Mathf.Max(MinApexRadius, cfg.apexWildernessRadius) : 0f;   // 0 = automatic
        ApexStarBonus = Clamp(cfg.apexStarBonus, 0f, 1f, 0.25f);

        Zones.Clear();
        if (cfg.customZones != null)
        {
            float maxRadius = MaxZoneRadius();      // read once
            foreach (SpawnZone z in cfg.customZones)
            {
                if (z == null || !Finite(z.x) || !Finite(z.z) || !(z.radius > 0f)) continue;
                z.category = string.IsNullOrWhiteSpace(z.category) ? "apex" : z.category.Trim().ToLowerInvariant();
                z.radius = Mathf.Clamp(z.radius, 20f, maxRadius);
                z.starBonus = Finite(z.starBonus) ? Mathf.Clamp(z.starBonus, 0f, 100f) : 0f;
                Zones.Add(z);
            }
        }
        ClearCaches();
        return true;
    }

    /// <summary>Back to vanilla-equivalent defaults.</summary>
    public static void ResetToDefaults()
    {
        EnableEcology = true;
        GlobalSpawnMultiplier = 1.0f;
        LiftPeakAltitude = false;
        PeakMaxAltitude = 4000f;
        PeakMaxTilt = 65f;
        PeakStartAltitude = 100f;
        EnableSanctuary = false;
        SanctuaryRadius = 500f;
        EnableApexWilderness = false;
        ApexWildernessRadius = 0f;
        ApexStarBonus = 0.25f;
        Zones.Clear();
        templeKnown = false;
        templeFallbackLogged = false;
        nextTempleCheck = 0f;
        ClearCaches();
    }

    private static bool Finite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);
    private static float Clamp(float v, float lo, float hi, float fallback) => Finite(v) ? Mathf.Clamp(v, lo, hi) : fallback;

    [Serializable]
    private class SpawnsConfigDto
    {
        public bool enableEcology = true;
        public float globalSpawnMultiplier = 1.0f;
        public bool liftPeakAltitude = false;
        public float peakMaxAltitude = 4000f;
        public float peakMaxTilt = 65f;
        public float peakStartAltitude = 100f;
        public bool enableSanctuary = false;
        public float sanctuaryRadius = 500f;
        public bool enableApexWilderness = false;
        public float apexWildernessRadius = 0f;   // 0 / missing = automatic (see SpawnEcologyEngine.ApexWildernessRadius)
        public float apexStarBonus = 0.25f;
        public List<SpawnZone> customZones = new();
    }
}
