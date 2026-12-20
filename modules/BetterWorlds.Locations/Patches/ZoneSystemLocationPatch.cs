using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using HarmonyLib;
using UnityEngine;
using BetterWorlds.Director.Core;
using BetterWorlds.Locations.Core;

namespace BetterWorlds.Locations.Patches;

/// <summary>
/// Location quantities, the location map, seeding and skipping. Runs right after vanilla's <c>ClearNonPlacedLocations()</c>, which is the first thing the time-sliced location generator does, in this order:
/// (1) the counts of ordinary locations are scaled for a big world (<c>quantityScale</c>, see <see cref="QuantityScaler"/>); (2) the start position override and the location map's pins are registered through the game's own
/// <c>RegisterLocation</c> (<see cref="LocationMapPass"/>, Better Continents' pins); (3) the seeds of the config are registered the same way, so vanilla's caches and its per-location counts (the scaled ones) include them
/// and vanilla only places the rest of each location's quantity; (4) with <c>skipDefaultLocations</c> every location that is not kept has its count set to 0 (<see cref="DefaultLocationSkip"/>), so the generator places nothing
/// of its own. The pins and seeds survive because they are registered before the counts go to 0.
/// Runs only when a world's locations are (re)generated: a brand-new world, the <c>genloc</c> console command, or a location-list version bump. Existing worlds with finished generation are never touched.
/// </summary>
[HarmonyPatch(typeof(ZoneSystem), "ClearNonPlacedLocations")]
public static class LocationSeedingPatch
{
    [HarmonyPostfix]
    public static void Postfix(ZoneSystem __instance)
    {
        try
        {
            if (LocationFilterEngine.LegacyWorld) return;               // Better Continents (BC10) owns this world's placement
            LocationFilterEngine.GenerationActive = true;
            if (__instance == null) return;
            if (WorldConfigStore.IsRemoteClient) return;               // generation never runs on remote clients; belt and braces
            QuantityScaler.Apply(__instance);                          // before the generator reads any count, and before a seed is counted against one
            // The pins, the start position and the seeds are placed where a person asked: the location exclusion mask's guard lets them through, as Better Continents lets its location map's pins through.
            using (LocationExclusion.Explicit())
            {
                LocationMapPass.RunAtGeneration(__instance);           // start position, then the location map's pins (before the seeds: a pin is exact, a seed is checked against the counts)
                if (LocationFilterEngine.EnableCustomLocationSeeding && LocationFilterEngine.CustomLocations.Count > 0)
                    LocationSeeder.Seed(__instance);
            }
            DefaultLocationSkip.Apply(__instance, LocationFilterEngine.CurrentSkipPlan(BetterWorlds.Director.Core.Maps.MapCfg.ForWorld()));
        }
        catch (Exception ex)
        {
            LocationFilterEngine.Log?.LogError($"[BetterLocations] Seeding failed: {ex}");
        }
    }
}

/// <summary>
/// The generator gives each location 12,000 placement attempts (60,000 for a prioritised one) and stops, whatever is still missing. With <c>quantityScale</c> a hundred times the count would
/// never be reached, so the two constants are replaced by a call that returns them times the location's factor (the game's own numbers for every location that was not scaled, and
/// for every world without a scale). A transpiler on the state machine of <c>ZoneSystem.GenerateLocationsTimeSliced(ZoneLocation, Stopwatch, ZPackage)</c>; it only touches those two
/// integers, so it does not meet the layout group's change of the 10000 m distances in the same method. If the method does not have exactly that shape (a game update), nothing is changed.
/// </summary>
[HarmonyPatch]
public static class LocationAttemptsPatch
{
    /// <summary>How many constants the last transpile replaced (2 when it worked; read by the offline IL check).</summary>
    internal static int Replaced;

    private static MethodBase? TargetMethod()
        => AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(ZoneSystem), "GenerateLocationsTimeSliced", new[] { typeof(ZoneSystem.ZoneLocation), typeof(Stopwatch), typeof(ZPackage) }));

    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var codes = new List<CodeInstruction>(instructions);
        Replaced = 0;
        try
        {
            FieldInfo? location = original?.DeclaringType == null ? null : AccessTools.Field(original.DeclaringType, "location");
            MethodInfo? attempts = AccessTools.Method(typeof(QuantityScaler), nameof(QuantityScaler.Attempts));
            if (location == null || attempts == null)
            {
                LocationFilterEngine.Log?.LogWarning("[BetterLocations] The location generator's state machine has no 'location' field: placement attempts are not scaled with quantityScale.");
                return codes;
            }
            var at = new List<int>();
            int vanilla12k = 0, vanilla60k = 0;
            for (int i = 0; i < codes.Count; i++)
            {
                if (codes[i].opcode != OpCodes.Ldc_I4 || !(codes[i].operand is int v)) continue;
                if (v == 12000) { vanilla12k++; at.Add(i); }
                else if (v == 60000) { vanilla60k++; at.Add(i); }
            }
            if (vanilla12k != 1 || vanilla60k != 1)
            {
                LocationFilterEngine.Log?.LogWarning($"[BetterLocations] The location generator no longer has the expected placement-attempt constants (found {vanilla12k} x 12000 and {vanilla60k} x 60000): placement attempts are not scaled with quantityScale.");
                return codes;
            }
            for (int k = at.Count - 1; k >= 0; k--)
            {
                int i = at[k];
                codes.Insert(i + 1, new CodeInstruction(OpCodes.Call, attempts));
                codes.Insert(i + 1, new CodeInstruction(OpCodes.Ldfld, location));
                codes.Insert(i + 1, new CodeInstruction(OpCodes.Ldarg_0));
                Replaced++;
            }
            return codes;
        }
        catch (Exception ex)
        {
            LocationFilterEngine.Log?.LogWarning($"[BetterLocations] The placement attempts could not be scaled ({ex.Message}); the game's own numbers stay.");
            Replaced = 0;
            return new List<CodeInstruction>(instructions);
        }
    }
}

/// <summary>
/// OPT-IN placement filter, generation only. With the filter off (the default) this prefix returns immediately.
/// It never runs while a saved world loads (that path calls RegisterLocation too), and it skips bosses, unique locations,
/// small quantities and water locations (see <see cref="LocationFilterEngine.IsProtected"/>).
/// </summary>
[HarmonyPatch(typeof(ZoneSystem), "RegisterLocation")]
public static class LocationFilterPatch
{
    [HarmonyPrefix]
    public static bool Prefix(ZoneSystem.ZoneLocation location, Vector3 pos, bool generated)
    {
        if (LocationFilterEngine.LegacyWorld) return true;               // Better Continents (BC10) owns this world's placement
        if (!LocationFilterEngine.EnableStabilityFilter) return true;
        if (generated || LocationFilterEngine.Seeding) return true;
        if (!LocationFilterEngine.GenerationActive) return true;               // loading a save, console spawns, ...
        try
        {
            ZoneSystem? zs = ZoneSystem.instance;
            if (zs == null || zs.LocationsGenerated) return true;              // generation already finished (genloc on a finished world, load)
            return LocationFilterEngine.FilterLocationPlacement(location, pos);
        }
        catch (Exception ex)
        {
            LocationFilterEngine.Log?.LogWarning($"[BetterLocations] Filter error, accepting candidate: {ex.Message}");
            return true;
        }
    }
}

internal static class LocationSeeder
{
    // Names the studio used in BetterWorlds 1.1.0 and earlier (or that people guess) -> the real prefab name in the location list.
    internal static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Moder"] = "Dragonqueen",
        ["DragonQueen"] = "Dragonqueen",
        ["SeekerQueen"] = "Mistlands_DvergrBossEntrance1",
        ["Crypt1"] = "Crypt2",
        ["CharredRuins"] = "CharredFortress",
        ["WoodFarm"] = "WoodFarm1",
        ["GoblinCamp"] = "GoblinCamp2",
        ["MistlandsDvergrTown"] = "Mistlands_DvergrTownEntrance1",
        ["Haldor"] = "Vendor_BlackForest",
        ["Eikthyr"] = "Eikthyrnir",
        ["Yagluth"] = "GoblinKing",
        ["TheElder"] = "GDKing",
    };

    private static HashSet<string>? knownNames;
    private static ZoneSystem? knownFor;
    private static int knownCount = -1;

    /// <summary>True / false when the game's location list is available and does / does not contain this name (or a known legacy alias of it); null when the list is not loaded yet.</summary>
    internal static bool? IsKnown(string name)
    {
        ZoneSystem? zs = ZoneSystem.instance;
        if (zs == null || zs.m_locations == null || zs.m_locations.Count == 0) return null;
        if (knownNames == null || !ReferenceEquals(knownFor, zs) || knownCount != zs.m_locations.Count)
        {
            knownNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var l in zs.m_locations)
            {
                string n = LocationName(l);
                if (n.Length > 0) knownNames.Add(n);
            }
            knownFor = zs;
            knownCount = zs.m_locations.Count;
            if (knownNames.Count == 0) { knownNames = null; return null; }
        }
        if (string.IsNullOrWhiteSpace(name)) return false;
        string w = name.Trim();
        if (knownNames.Contains(w)) return true;
        return Aliases.TryGetValue(w, out string? real) && knownNames.Contains(real);
    }

    internal static string LocationName(ZoneSystem.ZoneLocation l)
    {
        if (l == null) return "";
        try
        {
            if (l.m_prefab != null && l.m_prefab.IsValid) return l.m_prefab.name ?? "";
        }
        catch { /* fall through to the cached name */ }
        return l.m_prefabName ?? "";
    }

    internal static void Seed(ZoneSystem zs)
    {
        var log = LocationFilterEngine.Log;
        var byName = new Dictionary<string, ZoneSystem.ZoneLocation>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in zs.m_locations)
        {
            if (l == null) continue;
            string n = LocationName(l);
            if (n.Length == 0) continue;
            // Prefer an enabled definition when the list holds several with the same prefab.
            if (!byName.TryGetValue(n, out var existing) || (!existing.m_enable && l.m_enable))
                byName[n] = l;
        }

        WorldGenerator? wg = WorldGenerator.instance;
        float worldRadius = WorldSize.Current.WorldRadius;
        var counts = CountsByName(zs);
        int placed = 0, skipped = 0, invalid = 0;
        LocationFilterEngine.Seeding = true;
        try
        {
            foreach (var seed in LocationFilterEngine.CustomLocations)
            {
                if (seed == null || string.IsNullOrWhiteSpace(seed.prefabName)) continue;
                string label = string.IsNullOrWhiteSpace(seed.name) ? seed.prefabName : $"'{seed.name}' ({seed.prefabName})";

                string wanted = seed.prefabName.Trim();
                if (!byName.TryGetValue(wanted, out var zoneLoc))
                {
                    if (Aliases.TryGetValue(wanted, out string? real) && byName.TryGetValue(real, out zoneLoc))
                    {
                        log?.LogWarning($"[BetterLocations] Seed {label}: '{wanted}' is not a location prefab; using '{real}'. Fix the name in the config.");
                    }
                    else
                    {
                        invalid++;
                        log?.LogError($"[BetterLocations] Seed {label} SKIPPED: '{wanted}' is not in this game's location list. {Suggest(wanted, byName.Keys)}");
                        continue;
                    }
                }

                if (!zoneLoc.m_enable || zoneLoc.m_quantity == 0)
                {
                    skipped++;
                    log?.LogWarning($"[BetterLocations] Seed {label} SKIPPED: the location is disabled in this game (m_enable={zoneLoc.m_enable}, quantity={zoneLoc.m_quantity}).");
                    continue;
                }

                float y = seed.y;
                if (Mathf.Abs(y) < 0.001f)
                    y = wg != null ? wg.GetHeight(seed.x, seed.z) : 30f;
                var pos = new Vector3(seed.x, y, seed.z);

                if (new Vector2(pos.x, pos.z).magnitude > worldRadius)
                {
                    skipped++;
                    log?.LogWarning($"[BetterLocations] Seed {label} SKIPPED: ({pos.x:F0}, {pos.z:F0}) is outside the world (radius {worldRadius:0} m).");
                    continue;
                }

                if (!seed.forcePlacement && !FitsLocationRules(zoneLoc, pos, wg, out string why))
                {
                    skipped++;
                    log?.LogWarning($"[BetterLocations] Seed {label} SKIPPED (forcePlacement=false): {why}.");
                    continue;
                }

                var zone = ZoneSystem.GetZone(pos);
                if (zs.m_locationInstances.TryGetValue(zone, out var holder))
                {
                    skipped++;
                    log?.LogWarning($"[BetterLocations] Seed {label} SKIPPED: zone [{zone.x},{zone.y}] already holds '{LocationName(holder.m_location)}' (one location per 64 m zone).");
                    continue;
                }
                if (zs.IsZoneGenerated(zone))
                {
                    skipped++;
                    log?.LogWarning($"[BetterLocations] Seed {label} SKIPPED: zone [{zone.x},{zone.y}] was already generated, so a location can no longer appear there.");
                    continue;
                }

                counts.TryGetValue(LocationName(zoneLoc), out int have);
                if (zoneLoc.m_quantity > 0 && have >= zoneLoc.m_quantity)
                {
                    skipped++;
                    log?.LogWarning($"[BetterLocations] Seed {label} SKIPPED: the world already has {have} of '{LocationName(zoneLoc)}' (quantity {zoneLoc.m_quantity}{(zoneLoc.m_unique ? ", unique" : "")}).");
                    continue;
                }

                zs.RegisterLocation(zoneLoc, pos, false);
                counts[LocationName(zoneLoc)] = have + 1;
                placed++;
                log?.LogInfo($"[BetterLocations] Seeded {label} at ({pos.x:F0}, {pos.y:F0}, {pos.z:F0}) in zone [{zone.x},{zone.y}].");
            }
        }
        finally
        {
            LocationFilterEngine.Seeding = false;
        }
        log?.LogInfo($"[BetterLocations] Seeding finished: {placed} placed, {skipped} skipped, {invalid} with unknown prefab names. The game now generates the remaining quantity of each location around them.");
    }

    // How many instances of each location the world holds (one pass: a big world has a hundred times the game's, and a seed list can hold a thousand seeds).
    private static Dictionary<string, int> CountsByName(ZoneSystem zs)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var inst in zs.m_locationInstances.Values)
        {
            if (inst.m_location == null) continue;
            string name = LocationName(inst.m_location);
            counts.TryGetValue(name, out int n);
            counts[name] = n + 1;
        }
        return counts;
    }

    private static bool FitsLocationRules(ZoneSystem.ZoneLocation loc, Vector3 pos, WorldGenerator? wg, out string why)
    {
        why = "";
        if (wg == null) return true;
        Heightmap.Biome biome = wg.GetBiome(pos);
        if ((loc.m_biome & biome) == 0)
        {
            why = $"biome {biome} is not allowed for this location ({loc.m_biome})";
            return false;
        }
        float alt = pos.y - 30f;
        if (alt < loc.m_minAltitude || alt > loc.m_maxAltitude)
        {
            why = $"altitude {alt:F1} m is outside {loc.m_minAltitude:F0}..{loc.m_maxAltitude:F0} m";
            return false;
        }
        return true;
    }

    internal static string Suggest(string wanted, IEnumerable<string> names)
    {
        var hits = new List<string>();
        string w = wanted.ToLowerInvariant();
        foreach (string n in names)
        {
            string l = n.ToLowerInvariant();
            if (l.Contains(w) || w.Contains(l) || Distance(l, w) <= 3) hits.Add(n);
            if (hits.Count >= 6) break;
        }
        var sb = new StringBuilder();
        if (hits.Count > 0) sb.Append("Did you mean: ").Append(string.Join(", ", hits)).Append("? ");
        sb.Append("Real examples: Eikthyrnir, GDKing, Bonemass, Dragonqueen, GoblinKing, FaderLocation, Mistlands_DvergrBossEntrance1, Crypt2, SunkenCrypt4, TrollCave02, MountainCave02, Vendor_BlackForest, Hildir_camp, BogWitch_Camp.");
        return sb.ToString();
    }

    private static int Distance(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 3) return 99;
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }
}
