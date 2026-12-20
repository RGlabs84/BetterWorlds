// Portions derived from Better Continents (BetterContinents.AltBiomeControlPatch.cs and BetterContinents.AltBiomeWorldDataPatch.cs, LGPL-2.1, by Wubarrk).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core.AltBiomes;

/// <summary>
/// The Harmony side of the alt-biome engine. NOT attribute patches: the Director applies every <c>[HarmonyPatch]</c> class at start, and a vanilla world must run the game's
/// code byte for byte, so the engine applies these through its own Harmony id (<see cref="HarmonyId"/>) when a planting makes it active and removes them when it stops being
/// active. Three sets, switched independently:
/// <list type="bullet">
/// <item><b>core</b>: <c>VerifyBiomeData</c> (prefix: resolve the legend names against the game's alt biomes, which are only there once a world is loading; postfix: hashes and report),
/// <c>GenerateSectors</c> (prefix: the planted build, and the fast flood fill on a big grid), <c>GenerateAltBiomes</c> (prefix, postfix, finalizer and the seed transpiler),
/// <c>BiomeSector.CanAddModifier</c> (prefix);</item>
/// <item><b>fallback</b>: <c>WorldGenerator.GetBiomeSector(float, float, bool)</c> and <c>(Vector3, bool)</c> (postfix): land beyond the sampled disc of a vanilla-layout world bigger than the
/// game's 10500 m keeps its real biome instead of the Ocean region;</item>
/// <item><b>guards</b>: <c>GetRandomPointByBiome</c> and <c>GetRandomSectorByBiome</c> (prefix) and <c>RandomBiomeFromBiomes</c> (postfix): a biome map without Mistlands would make the location
/// generator throw inside a coroutine and the world would never finish loading.</item>
/// </list>
/// The patch methods bind by NAME (<c>__instance</c>, <c>__result</c>, <c>__state</c>, <c>__exception</c>, and the game's parameter names <c>world</c>, <c>modifier</c>, <c>wx</c>, <c>wy</c>,
/// <c>worldPos</c>, <c>biome</c>).
/// </summary>
internal static class AltBiomePatches
{
    internal const string HarmonyId = "com.wubarrk.betterworlds.altbiomes";

    /// <summary>
    /// Part names the offline tests cannot apply: a method that calls Unity's native entry points directly (<c>GenerateAltBiomes</c>) cannot be compiled outside the engine, so Harmony cannot
    /// build its patch there. Empty in the game; the tests put a name here and run the part's methods by hand.
    /// </summary>
    internal static readonly HashSet<string> EnvironmentLimited = new HashSet<string>();

    internal sealed class Part
    {
        public readonly string Name;
        public readonly Func<MethodBase?> Target;
        public readonly string? Prefix, Postfix, Finalizer, Transpiler;

        public Part(string name, Func<MethodBase?> target, string? prefix = null, string? postfix = null, string? finalizer = null, string? transpiler = null)
        {
            Name = name;
            Target = target;
            Prefix = prefix;
            Postfix = postfix;
            Finalizer = finalizer;
            Transpiler = transpiler;
        }

        private static HarmonyMethod? Method(string? name) =>
            name == null ? null : new HarmonyMethod(AccessTools.Method(typeof(AltBiomePatches), name) ?? throw new MissingMethodException(nameof(AltBiomePatches), name));

        public void Patch(Harmony harmony)
        {
            if (EnvironmentLimited.Contains(Name))
                return;
            MethodBase method = Target() ?? throw new MissingMethodException("the method " + Name + " is not in this game");
            PatchProcessor processor = harmony.CreateProcessor(method);
            HarmonyMethod? prefix = Method(Prefix), postfix = Method(Postfix), finalizer = Method(Finalizer), transpiler = Method(Transpiler);
            if (prefix != null) processor.AddPrefix(prefix);
            if (postfix != null) processor.AddPostfix(postfix);
            if (finalizer != null) processor.AddFinalizer(finalizer);
            if (transpiler != null) processor.AddTranspiler(transpiler);
            processor.Patch();
        }

        public void Unpatch(Harmony harmony)
        {
            if (EnvironmentLimited.Contains(Name))
                return;
            MethodBase? method = Target();
            if (method == null)
                return;
            foreach (string? name in new[] { Prefix, Postfix, Finalizer, Transpiler })
                if (name != null)
                    harmony.Unpatch(method, AccessTools.Method(typeof(AltBiomePatches), name));
        }

        public override string ToString() => Name;
    }

    private static readonly Type[] OneBiome = { typeof(Heightmap.Biome) };

    internal static readonly Part[] CoreParts =
    {
        new Part("AltBiomeWorldData.VerifyBiomeData", () => AccessTools.Method(typeof(AltBiomeWorldData), nameof(AltBiomeWorldData.VerifyBiomeData)), prefix: nameof(VerifyBiomeDataPrefix), postfix: nameof(VerifyBiomeDataPostfix)),
        new Part("AltBiomeWorldData.GenerateSectors", () => AccessTools.Method(typeof(AltBiomeWorldData), nameof(AltBiomeWorldData.GenerateSectors)), prefix: nameof(GenerateSectorsPrefix)),
        new Part("AltBiomeWorldData.GenerateAltBiomes", () => AccessTools.Method(typeof(AltBiomeWorldData), nameof(AltBiomeWorldData.GenerateAltBiomes)),
            prefix: nameof(GenerateAltBiomesPrefix), postfix: nameof(GenerateAltBiomesPostfix), finalizer: nameof(GenerateAltBiomesFinalizer), transpiler: nameof(GenerateAltBiomesTranspiler)),
        new Part("BiomeSector.CanAddModifier", () => AccessTools.Method(typeof(BiomeSector), nameof(BiomeSector.CanAddModifier)), prefix: nameof(CanAddModifierPrefix)),
    };

    internal static readonly Part[] FallbackParts =
    {
        new Part("WorldGenerator.GetBiomeSector(float, float, bool)", () => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeSector), new[] { typeof(float), typeof(float), typeof(bool) }), postfix: nameof(GetBiomeSectorWorldPostfix)),
        new Part("WorldGenerator.GetBiomeSector(Vector3, bool)", () => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeSector), new[] { typeof(Vector3), typeof(bool) }), postfix: nameof(GetBiomeSectorVectorPostfix)),
    };

    internal static readonly Part[] GuardParts =
    {
        new Part("AltBiomeWorldData.GetRandomPointByBiome", () => AccessTools.Method(typeof(AltBiomeWorldData), "GetRandomPointByBiome", OneBiome), prefix: nameof(GetRandomPointByBiomePrefix)),
        new Part("AltBiomeWorldData.GetRandomSectorByBiome", () => AccessTools.Method(typeof(AltBiomeWorldData), "GetRandomSectorByBiome", OneBiome), prefix: nameof(GetRandomSectorByBiomePrefix)),
        new Part("AltBiomeWorldData.RandomBiomeFromBiomes", () => AccessTools.Method(typeof(AltBiomeWorldData), "RandomBiomeFromBiomes", OneBiome), postfix: nameof(RandomBiomeFromBiomesPostfix)),
    };

    // ---------------------------------------------------------------------------------------------------------------------------------- the world load

    /// <summary><c>AltBiomeWorldData.VerifyBiomeData(World world)</c>: the single entry point (<c>ZNet.ServerLoadWorld</c> and the client's <c>RPC_PeerInfo</c>).</summary>
    private static void VerifyBiomeDataPrefix(World world) => AltBiomeEngine.BeforeVerify(world);

    private static void VerifyBiomeDataPostfix(World world) => AltBiomeEngine.AfterVerify(world);

    /// <summary>
    /// <c>AltBiomeWorldData.GenerateSectors()</c>: the planted build and the fast flood fill replace it (returning false); both end by calling <c>GenerateAltBiomes()</c> like the
    /// game's. True (the game's own method runs) when nothing needs replacing, for the menu world, a Better Continents world, or while another mod patches the method.
    /// </summary>
    private static bool GenerateSectorsPrefix(AltBiomeWorldData __instance) => !AltBiomeEngine.TryGenerateSectors(__instance);

    // ---------------------------------------------------------------------------------------------------------------------------------- the placement

    /// <summary><c>AltBiomeWorldData.GenerateAltBiomes()</c>: called at the end of <c>GenerateSectors</c> and by the game's own <c>genloc alt</c> command.</summary>
    private static bool GenerateAltBiomesPrefix(AltBiomeWorldData __instance, out AltBiomeRun? __state)
    {
        __state = AltBiomeEngine.BeginPlacement(__instance);
        return __state == null || __state.RunGame;
    }

    private static void GenerateAltBiomesPostfix(AltBiomeWorldData __instance, AltBiomeRun? __state)
    {
        if (__state != null)
            AltBiomeEngine.EndPlacement(__instance, __state);
    }

    /// <summary>The overrides edit fields on the game's AltBiome objects, and split-out regions are hidden from its lists during the run: both are put back even if the game throws.</summary>
    private static Exception? GenerateAltBiomesFinalizer(AltBiomeWorldData __instance, AltBiomeRun? __state, Exception? __exception)
    {
        if (__exception != null)
            AltBiomeEngine.AbortPlacement(__instance, __state, __exception);
        return __exception;
    }

    /// <summary>
    /// Both <c>WorldGenerator.instance.GetSeed()</c> calls in <c>GenerateAltBiomes</c> become <c>AltBiomePlacement.PlacementSeed(instance)</c>: same stack shape, the world seed unless
    /// the options fix a placement seed. Not exactly two calls (a game update): left alone and said (a fixed seed would not apply).
    /// </summary>
    private static IEnumerable<CodeInstruction> GenerateAltBiomesTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> codes = instructions.ToList();
        MethodInfo? getSeed = AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetSeed));
        MethodInfo? placementSeed = AccessTools.Method(typeof(AltBiomePlacement), nameof(AltBiomePlacement.PlacementSeed));
        if (getSeed == null || placementSeed == null || codes.Count(c => c.Calls(getSeed)) != 2)
        {
            AltBiomeEngine.Warn($"Alt biomes: expected 2 GetSeed calls in GenerateAltBiomes, found {(getSeed == null ? 0 : codes.Count(c => c.Calls(getSeed)))}; a fixed placement seed will not apply.");
            return codes;
        }
        foreach (CodeInstruction code in codes)
        {
            if (code.Calls(getSeed))
            {
                code.opcode = OpCodes.Call;
                code.operand = placementSeed;
            }
        }
        return codes;
    }

    /// <summary><c>BiomeSector.CanAddModifier(AltBiome modifier)</c>: refuses planted regions while the game's random placement runs, and replaces its test while an eligibility option is on.</summary>
    private static bool CanAddModifierPrefix(BiomeSector __instance, AltBiome modifier, ref bool __result)
    {
        bool? decision = AltBiomePlacement.CanAddModifierOverride(__instance, modifier);
        if (decision == null)
            return true;
        __result = decision.Value;
        return false;
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- beyond the sampled disc

    /// <summary><c>WorldGenerator.GetBiomeSector(float wx, float wy, bool clamp)</c>.</summary>
    private static void GetBiomeSectorWorldPostfix(WorldGenerator __instance, float wx, float wy, ref BiomeSector __result)
    {
        if (wx * wx + wy * wy <= AltBiomeEngine.FallbackRadiusSq)
            return;
        __result = AltBiomeEngine.PlainSector(AltBiomeEngine.BiomeAt(__instance, wx, wy));
    }

    /// <summary><c>WorldGenerator.GetBiomeSector(Vector3 worldPos, bool clamp)</c> (it does not go through the float overload).</summary>
    private static void GetBiomeSectorVectorPostfix(WorldGenerator __instance, Vector3 worldPos, ref BiomeSector __result)
    {
        if (worldPos.x * worldPos.x + worldPos.z * worldPos.z <= AltBiomeEngine.FallbackRadiusSq)
            return;
        __result = AltBiomeEngine.PlainSector(AltBiomeEngine.BiomeAt(__instance, worldPos.x, worldPos.z));
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- empty biomes

    // The game keeps a per-biome list of grid points and regions and picks random candidate zones from it while placing locations. It assumes every biome exists somewhere:
    //   return Biomes[biome].AllPoints[UnityEngine.Random.Range(0, Biomes[biome].AllPoints.Count)];
    // Random.Range(0, 0) returns 0, so an empty list throws. A painted biome map is under no obligation to contain every biome. The throw lands inside
    // ZoneSystem.GenerateLocationsTimeSliced, a coroutine: Unity logs it and abandons the iterator, so the world never finishes loading. Handing back a point of a biome that exists
    // keeps generation moving; the generator re-checks the biome of the point it ends up with, so locations of a missing biome are still rejected (and reported).

    /// <summary>
    /// Unity's <c>Random.Range(int, int)</c>, behind a delegate: the call is in a lambda that is only compiled when it runs, so the patch methods can be compiled (and tested) outside the engine,
    /// where a call to Unity's native entry points cannot be. The offline tests put a managed generator here.
    /// </summary>
    internal static Func<int, int, int> RandomRange = static (min, max) => UnityEngine.Random.Range(min, max);

    private static readonly HashSet<Heightmap.Biome> Reported = new HashSet<Heightmap.Biome>();

    internal static void ForgetReports() => Reported.Clear();

    private static void ReportOnce(Heightmap.Biome biome, string what)
    {
        if (Reported.Add(biome))
            AltBiomeEngine.Warn($"Alt biomes: the world has no {biome}, so no {what} exist for it. Locations that require {biome} will be skipped.");
    }

    /// <summary><c>AltBiomeWorldData.GetRandomPointByBiome(Heightmap.Biome biome)</c> (private).</summary>
    private static bool GetRandomPointByBiomePrefix(AltBiomeWorldData __instance, Heightmap.Biome biome, ref BiomePointCoordinate __result)
    {
        if (__instance.Biomes.TryGetValue(biome, out BiomeTypeInfo? info) && info.AllPoints.Count > 0)
            return true;
        // Prefer dry land: this stands in for a point the caller wanted above sea level.
        BiomeTypeInfo? fallback = __instance.Biomes.Values.FirstOrDefault(b => b.AllPointsAboveSeaLevel.Count > 0) ?? __instance.Biomes.Values.FirstOrDefault(b => b.AllPoints.Count > 0);
        // A world with no points at all in any biome is broken in a way not to paper over.
        if (fallback == null)
            return true;
        ReportOnce(biome, "map points");
        List<BiomePointCoordinate> points = fallback.AllPointsAboveSeaLevel.Count > 0 ? fallback.AllPointsAboveSeaLevel : fallback.AllPoints;
        __result = points[RandomRange(0, points.Count)];
        return false;
    }

    /// <summary><c>AltBiomeWorldData.GetRandomSectorByBiome(Heightmap.Biome biome)</c> (private): the same trap, on <c>Biomes[biome].Sectors</c>.</summary>
    private static bool GetRandomSectorByBiomePrefix(AltBiomeWorldData __instance, Heightmap.Biome biome, ref BiomeSector __result)
    {
        if (__instance.Biomes.TryGetValue(biome, out BiomeTypeInfo? info) && info.Sectors.Count > 0)
            return true;
        BiomeTypeInfo? fallback = __instance.Biomes.Values.FirstOrDefault(b => b.Sectors.Count > 0);
        if (fallback == null)
            return true;
        ReportOnce(biome, "biome sectors");
        __result = fallback.Sectors[RandomRange(0, fallback.Sectors.Count)];
        return false;
    }

    private static readonly Heightmap.Biome[] PickOrder =
    {
        Heightmap.Biome.Meadows, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain, Heightmap.Biome.BlackForest, Heightmap.Biome.Plains,
        Heightmap.Biome.AshLands, Heightmap.Biome.DeepNorth, Heightmap.Biome.Ocean, Heightmap.Biome.Mistlands,
    };

    /// <summary>
    /// <c>AltBiomeWorldData.RandomBiomeFromBiomes(Heightmap.Biome biome)</c> (private) picks which biome a multi-biome location looks for candidate zones in. It has three bugs (Plains
    /// returns BlackForest, the Ocean test checks the Meadows bit, and <c>Random.Range(0, num - 1)</c> never picks the last match) and knows nothing of biomes a map omits. When its pick
    /// is outside the requested mask or absent from the grid, the location can only fail there, so pick uniformly among the requested biomes the grid has. A usable pick is kept as it
    /// is, so complete maps place as before.
    /// </summary>
    private static void RandomBiomeFromBiomesPostfix(AltBiomeWorldData __instance, Heightmap.Biome biome, ref Heightmap.Biome __result)
    {
        if ((__result & biome) != 0 && __instance.Biomes.TryGetValue(__result, out BiomeTypeInfo? picked) && picked.AllPoints.Count > 0)
            return;
        var present = new List<Heightmap.Biome>(PickOrder.Length);
        foreach (Heightmap.Biome candidate in PickOrder)
            if ((biome & candidate) != 0 && __instance.Biomes.TryGetValue(candidate, out BiomeTypeInfo? info) && info.AllPoints.Count > 0)
                present.Add(candidate);
        if (present.Count > 0)
            __result = present[RandomRange(0, present.Count)];
    }
}
