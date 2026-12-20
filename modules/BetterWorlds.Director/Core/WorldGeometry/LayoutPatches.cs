// Portions derived from Better Continents (BetterContinents.WorldSizePatch.cs, "the layout", and AltBiomeControlPatch.cs's grid clamp, LGPL-2.1, by Wubarrk).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// The layout group of the world-size patches: everything the game places by its distance from the centre of its 10000 m world, moved to the
/// world's size (<c>world.json</c> "scaled" layout, <see cref="WorldGeometry.LayoutRatio"/> = WorldRadius / 10000), and the minimap that shows it.
/// It is on only for a world whose layout is scaled and whose size is not vanilla's, and only while Expand World Size, which lays the world out itself,
/// is not installed (<see cref="WorldSize.Apply"/> hands the group a geometry whose layout is not scaled then). Off, it unpatches: a vanilla world runs
/// the game's own code byte for byte.
/// <list type="bullet">
/// <item><b>The alt-biome grid</b> (<c>AltBiomeWorldData</c>: 2048 points of 12 m to 12288 m): as many 12 m points as cover the world with vanilla's margin
/// (<see cref="LayoutGrid"/>), or 8192 bigger ones past 42,000 m. Its conversions (<c>MapSpaceToWorldSpace</c>, <c>WorldSpaceToMapSpace</c>), the
/// points it samples (<c>GenerateBiomePoints</c>) and the clamp <c>GetBiomeSector(int, int)</c> reads it with (the literal 2047) all follow.</item>
/// <item><b>The locations</b>: <c>GetRandomZone</c> and the placement range of <c>GenerateLocationsTimeSliced</c> (10000 m becomes WorldRadius), and each
/// location's minimum and maximum distance from the centre (x ratio, not with Expand World Data, whose location data is in fractions of the radius).
/// When the alt-biome grid reaches past 32,640 m (a world of over 27,900 m radius) a zone's biome area (Median or Edge) is read at the zone's real centre:
/// the game keeps it in a <c>Vector2s</c> of shorts, which wraps past 32,767 m.</item>
/// <item><b>The game's own biomes</b>, where no biome map decides: the bands of <c>GetBiome</c> (Swamp's limit included), the Ashlands ring in the south and
/// the Deep North ring in the north, with their gaps.</item>
/// <item><b>Vanilla water</b>: the lakes the rivers run between (<c>FindLakes</c>) and the streams' sources (<c>FindStreamStartPoint</c>) are searched
/// for within WorldRadius. (The game's merging of the lake points, <c>MergePoints</c>, is not patched here: the Lakes module owns that patch.)</item>
/// <item><b>The minimap</b> (<see cref="MinimapScale"/>, a group of its own that follows this one): its pixels grow with the world.</item>
/// </list>
/// What is not scaled, as in Better Continents: the terrain's detail (each biome's hills, rocks and noise), the 100 m wobble of the bands and rings, the
/// width of the ring gaps, the Deep North's calm sea (<c>DeepNorthWaveFade</c>, which the water shader draws by the game's own circle) and the number of
/// streams (3000). The numbers are in <see cref="LayoutValues"/>.
/// <para>
/// Every transpiler is a pure function of this group's size (<see cref="PatchGroup.Size"/>), never of the world that happens to be loaded, because
/// Harmony runs all of a method's transpilers again whenever any patch of that method changes. A constant that is not where it was expected fails that
/// one method (it keeps the game's code, and <see cref="WorldSize.Problems"/> and the log say which), never the others.
/// </para>
/// Not yet tested in game: the transpilers are proved offline, on the real IL of the 1.0.17 and 1.0.20 client and server builds (the same constants in
/// the same places in all four).
/// </summary>
[WorldSizeGroupHost]
internal sealed class LayoutPatches
{
    // A host class cannot be static: WorldSize.DiscoverGroups skips abstract types, and a static class is abstract.
    private LayoutPatches()
    {
    }

    /// <summary>The size a world's layout group follows: the world's own while its layout is scaled and not vanilla's, vanilla's otherwise (the group is then off).</summary>
    internal static WorldGeometry EffectiveSize(WorldGeometry g) => g != null && g.ScaledLayout && !g.IsVanilla ? g : WorldGeometry.Vanilla;

    // Static fields are initialised in the order they are written: these three are read while the groups below are built.
    private static readonly Type Host = typeof(LayoutPatches);
    private static readonly Type[] OneFloat = { typeof(float) };
    private static readonly Type[] TwoFloats = { typeof(float), typeof(float) };

    internal static readonly PatchGroup Layout = new PatchGroup("layout", WorldSize.OrderLayout, LayoutParts(), EffectiveSize, LayoutSwitched,
        variant: _ => ScalesLocationDistances);

    /// <summary>The minimap's pixels follow the layout: patched exactly when it is, for the same size.</summary>
    internal static readonly PatchGroup MinimapGroup = new PatchGroup("minimap", WorldSize.OrderMinimap, MinimapParts(), EffectiveSize, MinimapSwitched);

    private static PatchPart[] LayoutParts() => new[]
    {
        // The alt-biome grid (AltBiomeWorldData: 2048 points of 12 m to 12288 m) covers the world. The game also places its locations at the grid's points,
        // so they reach the whole world too.
        new PatchPart(() => AccessTools.Method(typeof(AltBiomeWorldData), nameof(AltBiomeWorldData.MapSpaceToWorldSpace), OneFloat), Host, transpiler: nameof(GridToWorldTranspiler)),
        new PatchPart(() => AccessTools.Method(typeof(AltBiomeWorldData), nameof(AltBiomeWorldData.WorldSpaceToMapSpace), OneFloat), Host, transpiler: nameof(WorldToGridTranspiler)),
        new PatchPart(() => AccessTools.Method(typeof(AltBiomeWorldData), nameof(AltBiomeWorldData.GenerateBiomePoints)), Host, transpiler: nameof(GenerateBiomePointsTranspiler)),
        // The grid's reader clamps to the literal 2047, whatever the grid's size.
        new PatchPart(() => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeSector), new[] { typeof(int), typeof(int), typeof(bool) }), Host,
            transpiler: nameof(BiomeSectorClampTranspiler)),
        // The locations: within WorldRadius of the centre, each one's distance from the centre at the world's scale.
        new PatchPart(() => AccessTools.Method(typeof(ZoneSystem), nameof(ZoneSystem.GetRandomZone)), Host, transpiler: nameof(GetRandomZoneTranspiler)),
        new PatchPart(() => AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(ZoneSystem), nameof(ZoneSystem.GenerateLocationsTimeSliced),
            new[] { typeof(ZoneSystem.ZoneLocation), typeof(Stopwatch), typeof(ZPackage) })), Host, transpiler: nameof(GenerateLocationsTranspiler)),
        // The game's own biomes, where no biome map decides: its bands (the Swamp's limit included), its Ashlands ring in the south and Deep North ring in
        // the north, with their gaps. Not the calm sea of the Deep North (DeepNorthWaveFade): the water shader draws it by the game's own circle, and the
        // boats float on what is drawn.
        new PatchPart(() => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetBiome), new[] { typeof(float), typeof(float), typeof(float), typeof(bool) }), Host,
            transpiler: nameof(GetBiomeTranspiler)),
        new PatchPart(() => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.IsAshlands), TwoFloats), Host, transpiler: nameof(IsAshlandsTranspiler)),
        new PatchPart(() => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetAshlandsOceanGradient), TwoFloats), Host, transpiler: nameof(AshlandsOceanGradientTranspiler)),
        new PatchPart(() => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetAshlandsHeight)), Host, transpiler: nameof(AshlandsHeightTranspiler)),
        new PatchPart(() => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.CreateAshlandsGap), TwoFloats), Host, transpiler: nameof(AshlandsGapTranspiler)),
        new PatchPart(() => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.IsDeepnorth), TwoFloats), Host, transpiler: nameof(IsDeepnorthTranspiler)),
        new PatchPart(() => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.CreateDeepNorthGap), TwoFloats), Host, transpiler: nameof(DeepNorthGapTranspiler)),
        // The lakes the rivers run between, and the streams' sources: searched for within WorldRadius.
        new PatchPart(() => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.FindLakes)), Host, transpiler: nameof(FindLakesTranspiler)),
        new PatchPart(() => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.FindStreamStartPoint)), Host, transpiler: nameof(FindStreamStartPointTranspiler)),
    };

    private static PatchPart[] MinimapParts() => new[]
    {
        // Each scene's minimap starts with the game's own pixels; this puts the layout's factor on them.
        new PatchPart(() => AccessTools.Method(typeof(Minimap), nameof(Minimap.Awake)), typeof(MinimapScale), postfix: nameof(MinimapScale.AwakePostfix)),
    };

    // ---- what a switch does besides patching ------------------------------------------------------------------------------

    private static void LayoutSwitched(PatchGroup group)
    {
        var size = group.Size;
        bool on = group.Patched;
        LayoutGrid.Publish(on ? LayoutGrid.For(size) : LayoutGrid.Vanilla);
        LayoutConstants.Publish(on ? LayoutConstants.For(size) : LayoutConstants.Vanilla);
        // WorldGenerator remembers GetBiome / GetBiomeArea answers per cell for its whole life (they are cleared only in its constructor): a cell asked
        // before the switch would keep the game's old answer. Apply runs before the world's generator exists, so this is a safeguard.
        ClearBiomeCaches();
        if (on)
        {
            var v = LayoutConstants.Current;
            var grid = LayoutGrid.Current;
            string windows = !WorldSize.ExpandWorldDataInstalled
                ? FormattableString.Invariant($" and their distances from the centre are x{v.Ratio:0.###}")
                : ScalesLocationDistances
                    ? FormattableString.Invariant($" and their distances from the centre are x{v.Ratio:0.###} (Expand World Data's 'Location data' is off, so it leaves them to BetterWorlds)")
                    : " (Expand World Data gives them their distances)";
            WorldSize.Log.Info(FormattableString.Invariant($"The world is laid out to its size ({size}): the alt-biome grid is {grid.Size} points of {grid.Pixel:0.###} m, ")
                + FormattableString.Invariant($"the locations are placed within {size.WorldRadius:0.###} m{windows}, ")
                + FormattableString.Invariant($"and the game's own biome bands, Ashlands, Deep North, lakes and rivers are x{v.Ratio:0.###}."));
        }
        else
            WorldSize.Log.Info("The world is laid out as vanilla's.");
    }

    private static void MinimapSwitched(PatchGroup group) => MinimapScale.Refresh();

    private static void ClearBiomeCaches()
    {
        try
        {
            if (WorldGenerator.instance == null)
                return;
            WorldGenerator.s_cachedBiomeAreas.Clear();
            WorldGenerator.s_cachedBiomes.Clear();
        }
        catch (Exception ex)
        {
            WorldSize.Log.Warn($"World size: could not clear WorldGenerator's cached biomes ({ex.Message}).");
        }
    }

    /// <summary>Whether BetterWorlds scales each location's minimum and maximum distance by the ratio: always without Expand World Data; with it, only when its "Location data" switch is known to be off (BC 0.11.2 parity).</summary>
    internal static bool ShouldScaleLocationDistances(bool ewdInstalled, bool? ewdLocationData) => !ewdInstalled || ewdLocationData == false;

    /// <summary>Whether each location's minimum and maximum distance is multiplied by the ratio.</summary>
    internal static bool ScalesLocationDistances => ShouldScaleLocationDistances(WorldSize.ExpandWorldDataInstalled, ExpandWorldCompat.LocationDataOn());

    // ---- the alt-biome grid -------------------------------------------------------------------------------------------------

    private static LayoutGridSpec Grid => LayoutGrid.For(Layout.Size);
    private static LayoutValues Values => LayoutConstants.For(Layout.Size);

    // AltBiomeWorldData.MapSpaceToWorldSpace(float): (x - 1024f) * 12f + 6f.
    internal static IEnumerable<CodeInstruction> GridToWorldTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var grid = Grid;
        return IlConstants.Edit("AltBiomeWorldData.MapSpaceToWorldSpace", instructions,
            c => c.Replace(1024f, grid.Half).Replace(12f, grid.Pixel).Replace(6f, grid.HalfPixel));
    }

    // AltBiomeWorldData.WorldSpaceToMapSpace(float): (int)((x - 6f) / 12f + 1024f).
    internal static IEnumerable<CodeInstruction> WorldToGridTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var grid = Grid;
        return IlConstants.Edit("AltBiomeWorldData.WorldSpaceToMapSpace", instructions,
            c => c.Replace(6f, grid.HalfPixel).Replace(12f, grid.Pixel).Replace(1024f, grid.Half));
    }

    // AltBiomeWorldData.GenerateBiomePoints: a grid of 2048 x 2048 points (the constructor's size, then the two loops), sampled within 10500 m (its
    // square, 110250000) and ocean beyond.
    internal static IEnumerable<CodeInstruction> GenerateBiomePointsTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var grid = Grid;
        return IlConstants.Edit("AltBiomeWorldData.GenerateBiomePoints", instructions,
            c => c.Replace(2048, grid.Size).Replace(110250000f, grid.EdgeRadiusSqr).Replace(2048, grid.Size).Replace(2048, grid.Size));
    }

    // WorldGenerator.GetBiomeSector(int gridx, int gridy, bool clamp): `if (gridx >= 2048) gridx = 2047;` and the same for gridy. With a bigger grid the
    // literal maps every lookup past index 2047 onto column or row 2047.
    internal static IEnumerable<CodeInstruction> BiomeSectorClampTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        int size = Grid.Size;
        return IlConstants.Edit("WorldGenerator.GetBiomeSector(int, int)", instructions,
            c => c.Replace(2048, size).Replace(2047, size - 1).Replace(2048, size).Replace(2047, size - 1));
    }

    // ---- the locations ------------------------------------------------------------------------------------------------------

    // ZoneSystem.GetRandomZone: a zone within 10000 m (for the locations placed from the centre out).
    internal static IEnumerable<CodeInstruction> GetRandomZoneTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        float radius = Layout.Size.WorldRadius;
        return IlConstants.Edit("ZoneSystem.GetRandomZone", instructions, c => c.Replace(10000f, radius));
    }

    /// <summary>The name the problems of the location placement are filed under.</summary>
    internal const string LocationsMethod = "ZoneSystem.GenerateLocationsTimeSliced";

    // ZoneSystem.GenerateLocationsTimeSliced(location, ...)'s state machine: the range it starts from (10000 m), and the location's minimum and maximum
    // distance from the centre wherever it reads them (the start of a search from the centre, and the two checks of each candidate), and, in a world
    // wider than the shorts of a Vector2s reach, the zone's biome area.
    internal static IEnumerable<CodeInstruction> GenerateLocationsTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var size = Layout.Size;
        float radius = size.WorldRadius;
        bool scaleDistances = ScalesLocationDistances;
        float ratio = (float)size.LayoutRatio;
        bool wide = NeedsWideBiomeArea(size);
        var min = AccessTools.Field(typeof(ZoneSystem.ZoneLocation), nameof(ZoneSystem.ZoneLocation.m_minDistance));
        var max = AccessTools.Field(typeof(ZoneSystem.ZoneLocation), nameof(ZoneSystem.ZoneLocation.m_maxDistance));
        return IlConstants.Edit(LocationsMethod, instructions, c =>
        {
            c.Replace(10000f, radius);
            if (scaleDistances)
                c.Scale(min, ratio).Scale(min, ratio).Scale(min, ratio).Scale(max, ratio).Scale(max, ratio);
            if (wide)
                WideBiomeAreaEdit(c);
            return c;
        });
    }

    // ---- a zone's biome area beyond the shorts --------------------------------------------------------------------------------

    /// <summary>
    /// The game keeps a zone's centre as a <c>Vector2s</c> of shorts (<c>ZoneSystem.GetZoneCenter</c>: zone * 64) and asks <c>GetBiomeArea(Vector2s)</c>
    /// about it, so a zone past 32,767 m (zone 512) is looked at on the far side of the world (<c>(short)40000 == -25536</c>). The biome area is only the
    /// Median/Edge filter some locations (about a third of the vanilla ones) are placed by. A location is placed in a zone of the centre disc
    /// (<c>GetRandomZone</c>) or at a point of the alt-biome grid, which reaches 1.17 times the world's total radius (ocean locations), so the call reads the
    /// zone's real centre when the grid reaches past what a short holds.
    /// </summary>
    internal static bool NeedsWideBiomeArea(WorldGeometry size)
    {
        var grid = LayoutGrid.For(size);
        return grid.Half * grid.Pixel + ZoneMetres / 2f > NarrowReach;
    }

    // The farthest metre a zone's centre (and the neighbours the game looks at, 64 m further) can have to be a short: 510 * 64.
    private const int NarrowReach = 32640;
    private const int ZoneMetres = 64;

    // The game's offsets (WorldGenerator.s_biomeAreaOffsetsInt), in its order: the biome at `point - offset`.
    private static readonly int[] AreaOffsetX = { -64, 64, 64, -64, -64, 64, 0, 0 };
    private static readonly int[] AreaOffsetY = { -64, -64, 64, 64, 0, 0, -64, 64 };

    /// <summary>Where <see cref="BiomeAreaAt{T}"/> reads the biome: the generator in the game, a stand-in in the tests.</summary>
    internal interface IBiomeSource
    {
        Heightmap.Biome At(float wx, float wy);
    }

    private readonly struct GeneratorSource : IBiomeSource
    {
        private readonly WorldGenerator generator;

        public GeneratorSource(WorldGenerator generator) => this.generator = generator;

        // WorldGenerator.GetBiome(Vector2s) calls this overload with its defaults.
        public Heightmap.Biome At(float wx, float wy) => generator.GetBiome(wx, wy);
    }

    /// <summary>
    /// The game's <c>GetBiomeArea(Vector2s)</c> for the point (x, y) metres, without the shorts: Edge when the biome at the point differs from any of the
    /// eight points 64 m away (the game's offsets), otherwise Median. Not cached (the game's cache is keyed by shorts).
    /// </summary>
    internal static Heightmap.BiomeArea BiomeAreaAt<T>(int x, int y, T source) where T : IBiomeSource
    {
        var biome = source.At(x, y);
        for (int i = 0; i < AreaOffsetX.Length; i++)
            if (source.At(x - AreaOffsetX[i], y - AreaOffsetY[i]) != biome)
                return Heightmap.BiomeArea.Edge;
        return Heightmap.BiomeArea.Median;
    }

    /// <summary>
    /// What <c>WorldGenerator.GetBiomeArea(Vector2s)</c> is replaced by in the location placement (<see cref="WideBiomeAreaEdit"/>), called with the zone
    /// (not its centre). A zone whose centre and neighbours fit shorts goes to the game's own method, cache and all; one past that is read at its real centre.
    /// </summary>
    public static Heightmap.BiomeArea BiomeAreaOfZone(WorldGenerator generator, Vector2s zone)
    {
        int x = zone.x * ZoneMetres, y = zone.y * ZoneMetres;
        if (FitsShorts(x, y))
            return generator.GetBiomeArea(new Vector2s((short)x, (short)y));
        return BiomeAreaAt(x, y, new GeneratorSource(generator));
    }

    /// <summary>A zone centre (metres) whose eight neighbours 64 m away are all shorts too: the game's own <c>GetBiomeArea(Vector2s)</c> reads it right.</summary>
    internal static bool FitsShorts(int x, int y) => x >= -NarrowReach && x <= NarrowReach && y >= -NarrowReach && y <= NarrowReach;

    // In the state machine:  ldarg.0; ldfld zoneID; call GetZoneCenter; stloc X; call WorldGenerator.get_instance; ldloc X; callvirt GetBiomeArea
    // becomes:               ldarg.0; ldfld zoneID; nop;                 stloc X; call WorldGenerator.get_instance; ldloc X; call BiomeAreaOfZone
    // (the zone itself is stored where its centre was, and X is read nowhere else). Checked before anything is changed; a shape that is not this one
    // leaves the biome area as the game has it and says so, and the rest of the location patch stands.
    private static void WideBiomeAreaEdit(IlConstants c)
    {
        var codes = c.Codes;
        int at;
        MethodInfo hook;
        try
        {
            var centre = AccessTools.Method(typeof(ZoneSystem), nameof(ZoneSystem.GetZoneCenter)) ?? throw new MissingMethodException("ZoneSystem.GetZoneCenter");
            var area = AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeArea), new[] { typeof(Vector2s) }) ?? throw new MissingMethodException("WorldGenerator.GetBiomeArea(Vector2s)");
            var instance = AccessTools.PropertyGetter(typeof(WorldGenerator), nameof(WorldGenerator.instance)) ?? throw new MissingMethodException("WorldGenerator.get_instance");
            hook = AccessTools.Method(typeof(LayoutPatches), nameof(BiomeAreaOfZone)) ?? throw new MissingMethodException("LayoutPatches.BiomeAreaOfZone");

            at = codes.FindIndex(x => x.opcode == OpCodes.Call && Equals(x.operand, centre));
            if (at < 0 || codes.FindIndex(at + 1, x => x.opcode == OpCodes.Call && Equals(x.operand, centre)) >= 0)
                throw new InvalidOperationException("the one call to ZoneSystem.GetZoneCenter is not where it was expected");
            if (at + 4 >= codes.Count)
                throw new InvalidOperationException("the method ends inside the biome area test");
            int local = LocalIndex(codes[at + 1], store: true);
            if (local < 0 || !(codes[at + 2].opcode == OpCodes.Call && Equals(codes[at + 2].operand, instance))
                || LocalIndex(codes[at + 3], store: false) != local
                || !(codes[at + 4].opcode == OpCodes.Callvirt && Equals(codes[at + 4].operand, area)))
                throw new InvalidOperationException("the zone centre is not stored, then passed to GetBiomeArea, as it was expected");
            if (codes.Count(x => LocalIndex(x, store: true) == local || LocalIndex(x, store: false) == local || IsAddressOfLocal(x, local)) != 2)
                throw new InvalidOperationException("the zone centre is used somewhere else too");
            if (codes.Count(x => x.opcode == OpCodes.Callvirt && Equals(x.operand, area)) != 1)
                throw new InvalidOperationException("GetBiomeArea is called more than once");
        }
        catch (Exception ex)
        {
            WorldSize.ReportPatchProblem(LocationsMethod + " (zone biome areas past 32 km)", ex);
            return;
        }
        codes[at].opcode = OpCodes.Nop;
        codes[at].operand = null;
        codes[at + 4].opcode = OpCodes.Call;
        codes[at + 4].operand = hook;
    }

    // The local variable a store or a load names, or -1 when the instruction is not that kind.
    private static int LocalIndex(CodeInstruction code, bool store)
    {
        var op = code.opcode;
        if (store)
        {
            if (op == OpCodes.Stloc_0) return 0;
            if (op == OpCodes.Stloc_1) return 1;
            if (op == OpCodes.Stloc_2) return 2;
            if (op == OpCodes.Stloc_3) return 3;
            if (op != OpCodes.Stloc && op != OpCodes.Stloc_S) return -1;
        }
        else
        {
            if (op == OpCodes.Ldloc_0) return 0;
            if (op == OpCodes.Ldloc_1) return 1;
            if (op == OpCodes.Ldloc_2) return 2;
            if (op == OpCodes.Ldloc_3) return 3;
            if (op != OpCodes.Ldloc && op != OpCodes.Ldloc_S) return -1;
        }
        return OperandIndex(code.operand);
    }

    private static bool IsAddressOfLocal(CodeInstruction code, int local) =>
        (code.opcode == OpCodes.Ldloca || code.opcode == OpCodes.Ldloca_S) && OperandIndex(code.operand) == local;

    private static int OperandIndex(object? operand)
    {
        switch (operand)
        {
            case LocalBuilder builder: return builder.LocalIndex;
            case LocalVariableInfo info: return info.LocalIndex;
            case byte b: return b;
            case sbyte sb: return sb;
            case short s: return s;
            case ushort us: return us;
            case int i: return i;
            default: return -1;
        }
    }

    // ---- the game's own biomes ----------------------------------------------------------------------------------------------

    // WorldGenerator.GetBiome's bands: the Swamp from 2000 m to its limit (maxMarshDistance, 6000 m on a new world), the Mistlands from 6000 m to 10000 m,
    // the Plains from 3000 m to 8000 m, the Black Forest's patches from 600 m to 6000 m and all of it past 5000 m (the starts as doubles).
    internal static IEnumerable<CodeInstruction> GetBiomeTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var v = Values;
        var marsh = AccessTools.Field(typeof(WorldGenerator), nameof(WorldGenerator.maxMarshDistance));
        return IlConstants.Edit("WorldGenerator.GetBiome", instructions, c => c
            .Replace(2000f, v.SwampMin)
            .Scale(marsh, v.RatioF)
            .Replace(6000d, v.MistlandsMin)
            .Replace(10000f, v.MistlandsMax)
            .Replace(3000d, v.PlainsMin)
            .Replace(8000f, v.PlainsMax)
            .Replace(600d, v.BlackForestPatchMin)
            .Replace(6000f, v.BlackForestPatchMax)
            .Replace(5000d, v.BlackForestAllMin));
    }

    // The Ashlands' ring: past 12000 m (ashlandsMinDistance) from a centre 4000 m north (ashlandsYOffset -4000 is added to Z). Read by IsAshlands,
    // GetAshlandsOceanGradient, GetAshlandsHeight and CreateAshlandsGap, each its own transpiler so a failure names its method.
    private static IEnumerable<CodeInstruction> Ashlands(string method, IEnumerable<CodeInstruction> instructions)
    {
        var v = Values;
        var yOffset = AccessTools.Field(typeof(WorldGenerator), nameof(WorldGenerator.ashlandsYOffset));
        var minDistance = AccessTools.Field(typeof(WorldGenerator), nameof(WorldGenerator.ashlandsMinDistance));
        return IlConstants.Edit(method, instructions, c => c.ReplaceLoads(yOffset, v.AshlandsYOffset).ReplaceLoads(minDistance, v.AshlandsMinDistance));
    }

    internal static IEnumerable<CodeInstruction> IsAshlandsTranspiler(IEnumerable<CodeInstruction> instructions) => Ashlands("WorldGenerator.IsAshlands", instructions);
    internal static IEnumerable<CodeInstruction> AshlandsOceanGradientTranspiler(IEnumerable<CodeInstruction> instructions) => Ashlands("WorldGenerator.GetAshlandsOceanGradient", instructions);
    internal static IEnumerable<CodeInstruction> AshlandsHeightTranspiler(IEnumerable<CodeInstruction> instructions) => Ashlands("WorldGenerator.GetAshlandsHeight", instructions);
    internal static IEnumerable<CodeInstruction> AshlandsGapTranspiler(IEnumerable<CodeInstruction> instructions) => Ashlands("WorldGenerator.CreateAshlandsGap", instructions);

    // The Deep North's ring: past 12000 m from a centre 4000 m south (4000 is added to Z). IsDeepnorth writes both as doubles.
    internal static IEnumerable<CodeInstruction> IsDeepnorthTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var v = Values;
        return IlConstants.Edit("WorldGenerator.IsDeepnorth", instructions, c => c.Replace(4000d, v.DeepNorthYOffset).Replace(12000d, v.DeepNorthMinDistance));
    }

    // CreateDeepNorthGap writes the centre as a float.
    internal static IEnumerable<CodeInstruction> DeepNorthGapTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var v = Values;
        return IlConstants.Edit("WorldGenerator.CreateDeepNorthGap", instructions, c => c.Replace(4000f, v.DeepNorthGapYOffset).Replace(12000d, v.DeepNorthGapMinDistance));
    }

    // ---- vanilla water ------------------------------------------------------------------------------------------------------

    // WorldGenerator.FindLakes: every 128 m from -10000 m to 10000 m, within 10000 m of the centre.
    internal static IEnumerable<CodeInstruction> FindLakesTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        float radius = Layout.Size.WorldRadius;
        return IlConstants.Edit("WorldGenerator.FindLakes", instructions, c => c
            .Replace(-10000f, -radius).Replace(-10000f, -radius).Replace(10000f, radius).Replace(10000f, radius).Replace(10000f, radius));
    }

    // WorldGenerator.FindStreamStartPoint: a stream's source anywhere from -10000 m to 10000 m.
    internal static IEnumerable<CodeInstruction> FindStreamStartPointTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        float radius = Layout.Size.WorldRadius;
        return IlConstants.Edit("WorldGenerator.FindStreamStartPoint", instructions, c => c
            .Replace(-10000f, -radius).Replace(10000f, radius).Replace(-10000f, -radius).Replace(10000f, radius));
    }
}
