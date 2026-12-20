// Portions derived from Better Continents (BetterContinents.WorldSizePatch.cs, LGPL-2.1, by Wubarrk): the game's own edge of the world, moved to the world's size.

using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// The game's own edge of the world, moved to the world's "WorldRadius" and "EdgeSize" (world.json). Vanilla writes its 10000 m world and 500 m edge
/// into the code as constants: the ship's push back, the kill zone, the water's edge, the wind and the terrain formulas. The transpilers here replace
/// them. Two groups (see <see cref="WorldSize"/> for the order they are switched in):
/// <list type="bullet">
/// <item><see cref="Edge"/>: the ship's push back, the kill zone, the water's edge (the water shader's <c>_WaterEdge</c>, in the scene and for new water), the wind,
/// the water surface's drop past the edge, and the base and biome heights' edge.</item>
/// <item><see cref="AshlandsLimit"/>: the Ashlands' limit (and with it the size Expand World Data is told).</item>
/// </list>
/// Each group remembers the size it was patched for (<see cref="PatchGroup.Size"/>), and its transpilers read that size. Harmony runs all of a method's
/// transpilers again whenever any patch of that method changes, ours or another mod's (BetterWorlds' own Lands, Mountains and Oceans postfix
/// <c>GetBiomeHeight</c>; Expand World Size transpiles <c>GetBaseHeight</c> too), so every run must find the size of its own group. Each group is off
/// for the vanilla size: it unpatches only its own methods, never another owner's patches on them.
/// </summary>
internal static class EdgePatches
{
    // ---- the groups ---------------------------------------------------------------------------------------------------

    /// <summary>The ship's push back, the kill zone, the water's edge and the wind, and the base and biome heights' edge.</summary>
    internal static readonly PatchGroup Edge = new(
        "edge", WorldSize.OrderEdge,
        new[]
        {
            new PatchPart(() => AccessTools.Method(typeof(Ship), nameof(Ship.ApplyEdgeForce)), typeof(EdgePatches), transpiler: nameof(ApplyEdgeForceTranspiler)),
            new PatchPart(() => AccessTools.Method(typeof(Player), nameof(Player.EdgeOfWorldKill)), typeof(EdgePatches),
                prefix: nameof(EdgeOfWorldKillPrefix), transpiler: nameof(EdgeOfWorldKillTranspiler)),
            new PatchPart(() => AccessTools.Method(typeof(WaterVolume), nameof(WaterVolume.SetupMaterial)), typeof(EdgePatches), prefix: nameof(SetupMaterialPrefix)),
            new PatchPart(() => AccessTools.Method(typeof(EnvMan), nameof(EnvMan.Awake)), typeof(EdgePatches), postfix: nameof(ScaleGlobalWaterSurfacePostFix)),
            new PatchPart(() => AccessTools.Method(typeof(EnvMan), nameof(EnvMan.UpdateWind)), typeof(EdgePatches), transpiler: nameof(UpdateWindTranspiler)),
            new PatchPart(() => AccessTools.Method(typeof(WaterVolume), nameof(WaterVolume.GetWaterSurface)), typeof(EdgePatches), transpiler: nameof(GetWaterSurfaceTranspiler)),
            new PatchPart(() => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeHeight)), typeof(EdgePatches), transpiler: nameof(GetBiomeHeightTranspiler)),
            new PatchPart(() => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetBaseHeight)), typeof(EdgePatches), transpiler: nameof(GetBaseHeightTranspiler)),
        },
        effective: g => NoEdgeWanted ? WorldGeometry.NoEdge : g,
        switched: OnEdgeSwitched,
        variant: g => NoEdgeWanted ? (noEdgeChecks, noEdgeHeights, g.WorldRadius, g.EdgeSize) : null);

    // ---- Better Continents' "no edge" ------------------------------------------------------------------------------------

    private static volatile bool noEdgeChecks, noEdgeHeights;

    /// <summary>
    /// Better Continents' Map Edge Drop-off = false, in two parts (CONTRACT-BC format 6b): the edge CHECKS (<see cref="NoEdgeChecks"/>: the ship push, the edge kill, the water's edge and its drop, the
    /// wind), which a world's <c>BcEdgeKey</c> rule allows, and the HEIGHTS' edge (<see cref="NoEdgeHeights"/>: the base and biome heights' drop past the edge), which its <c>BcTerrainKeys</c> rule allows. A
    /// part that is gone is patched for <see cref="WorldGeometry.NoEdge"/> (BC10's 1E30 m), whatever the world's size; the other keeps the world's own size. The world's own size stays the world's (its layout,
    /// sectors, Ashlands' limit and maps are unchanged). A new world with the key false has both gone (as in Better Continents); a world upgraded from Better Continents only the checks (its exported heights
    /// already have no rim drop, and the sea goes on past them).
    /// </summary>
    internal static bool NoEdgeWanted => noEdgeChecks || noEdgeHeights;

    /// <summary>No ship push, edge kill, water edge or edge wind (Map Edge Drop-off = false on a world whose <c>BcEdgeKey</c> rule is on).</summary>
    internal static bool NoEdgeChecks => noEdgeChecks;

    /// <summary>No drop of the base and biome heights past the edge (Map Edge Drop-off = false on a world that applies the terrain keys).</summary>
    internal static bool NoEdgeHeights => noEdgeHeights;

    /// <summary>The size the edge checks (ship push, edge kill, the water's edge and drop, the wind) are patched for.</summary>
    internal static WorldGeometry ChecksSize => PartSize(noEdgeChecks);

    /// <summary>The size the heights' edge (GetBaseHeight, GetBiomeHeight) is patched for.</summary>
    internal static WorldGeometry HeightsSize => PartSize(noEdgeHeights);

    // While the group holds the "no edge" size, a part that keeps its edge reads the world's own size (the size the group was switched for); otherwise every part reads the group's size, as always.
    private static WorldGeometry PartSize(bool gone)
    {
        WorldGeometry size = Edge.Size;
        return ReferenceEquals(size, WorldGeometry.NoEdge) && !gone ? Edge.Asked : size;
    }

    /// <summary>Both parts (BcTerrainKeys' world with Map Edge Drop-off = false); see <see cref="SetNoEdge(bool, bool)"/>.</summary>
    internal static void SetNoEdge(bool wanted) => SetNoEdge(wanted, wanted);

    /// <summary>Follows the world's Map Edge Drop-off (the maps core calls it when a world's config loads, changes or ends): switches the edge group when either part of the "no edge" wish changes. Main thread.</summary>
    internal static void SetNoEdge(bool checks, bool heights)
    {
        if (checks == noEdgeChecks && heights == noEdgeHeights) return;
        noEdgeChecks = checks;
        noEdgeHeights = heights;
        try
        {
            if (Edge.Update(WorldSize.Harmony, WorldSize.Current))
                WorldSize.Log.Info(checks && heights
                    ? "World size: this world has no edge (Map Edge Drop-off = false): no ship push, no edge kill, no edge water, no edge wind, no drop of the heights."
                    : checks
                        ? "World size: this world has no edge (Map Edge Drop-off = false): no ship push, no edge kill, no edge water, no edge wind; its heights keep the edge of its size."
                        : heights
                            ? "World size: the heights do not drop at the edge (Map Edge Drop-off = false); the ship push, the edge kill and the edge water stay at the world's edge."
                            : "World size: the world's edge is back at its size.");
        }
        catch (Exception ex)
        {
            WorldSize.ReportGroupProblem($"the 'edge' group could not switch for Map Edge Drop-off: {WorldSize.Log.Text(ex)}");
        }
    }

    /// <summary>The Ashlands' limit.</summary>
    internal static readonly PatchGroup AshlandsLimit = new(
        "ashlands-limit", WorldSize.OrderAshlandsLimit,
        new[]
        {
            new PatchPart(() => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetAshlandsHeight)), typeof(EdgePatches), transpiler: nameof(GetAshlandsHeightTranspiler)),
        },
        switched: OnAshlandsLimitSwitched);

    // After the edge group switched: water already in the scene was set up with the edge as it was, so move its edge too.
    private static void OnEdgeSwitched(PatchGroup group)
    {
        float total = ChecksSize.TotalRadius;
        RefreshSetupMaterial(total);
        RefreshGlobalWaterSurface(total);
    }

    private static void RefreshGlobalWaterSurface(float total)
    {
        try
        {
            var env = EnvMan.instance;
            if (env)
                ScaleGlobalWaterSurface(env, total);
        }
        catch (Exception ex)
        {
            WorldSize.Log.Warn($"World size: the global water surface keeps the old edge: {ex.Message}");
        }
    }

    // After the Ashlands' limit group switched: Expand World Data is told the size (vanilla's too, on the way back).
    private static void OnAshlandsLimitSwitched(PatchGroup group) => ExpandWorldCompat.TellExpandWorldData(group.Size);

    // ---- the edge checks ----------------------------------------------------------------------------------------------

    private static IEnumerable<CodeInstruction> ApplyEdgeForceTranspiler(IEnumerable<CodeInstruction> instructions) => ModifyEdgeCheck("Ship.ApplyEdgeForce", instructions);

    private static IEnumerable<CodeInstruction> EdgeOfWorldKillTranspiler(IEnumerable<CodeInstruction> instructions) => ModifyEdgeCheck("Player.EdgeOfWorldKill", instructions);

    // Safer to simply skip when in dungeons (their interiors are thousands of metres up).
    private static bool EdgeOfWorldKillPrefix(Player __instance) => NotInDungeon(__instance.transform.position.y);

    internal static bool NotInDungeon(float y) => y < 4000f;

    // Ship.ApplyEdgeForce and Player.EdgeOfWorldKill: the push back starts 80 m inside the edge (10420 m) and is full at it (10500 m).
    internal static IEnumerable<CodeInstruction> ModifyEdgeCheck(string method, IEnumerable<CodeInstruction> instructions)
    {
        float total = ChecksSize.TotalRadius;
        return IlConstants.Edit(method, instructions, c => c
            .Replace(10420f, total - 80)
            .Replace(10500f, total));
    }

    private static void RefreshSetupMaterial(float total)
    {
        try
        {
            var waters = WaterVolume.Instances;
            for (int i = 0; i < waters.Count; i++)
            {
                var water = waters[i];
                if (water && water.m_waterSurface)
                    water.m_waterSurface.material.SetFloat("_WaterEdge", total);
            }
        }
        catch (Exception ex)
        {
            WorldSize.Log.Warn($"World size: the water already in the scene keeps its old edge: {ex.Message}");
        }
    }

    // A prefix must never throw: it would stop the water from starting.
    private static void SetupMaterialPrefix(WaterVolume __instance)
    {
        try
        {
            if (__instance && __instance.m_waterSurface)
                __instance.m_waterSurface.material.SetFloat("_WaterEdge", ChecksSize.TotalRadius);
        }
        catch (Exception ex)
        {
            WorldSize.Log.Warn($"World size: a water volume keeps the old edge: {ex.Message}");
        }
    }

    private static void ScaleGlobalWaterSurface(EnvMan env, float total)
    {
        try
        {
            var plane = env.transform.Find("WaterPlane");
            var surface = plane ? plane.Find("watersurface") : null;
            var renderer = surface ? surface.GetComponent<MeshRenderer>() : null;
            if (renderer)
                renderer.material.SetFloat("_WaterEdge", total);
        }
        catch (Exception ex)
        {
            WorldSize.Log.Warn($"World size: the global water surface keeps the old edge: {ex.Message}");
        }
    }

    private static void ScaleGlobalWaterSurfacePostFix(EnvMan __instance)
    {
        if (__instance)
            ScaleGlobalWaterSurface(__instance, ChecksSize.TotalRadius);
    }

    // EnvMan.UpdateWind: from (10500 - m_edgeOfWorldWidth) the wind turns outward and grows with the player's distance, full at 10500; its three
    // 10500s are the water's edge. The subtraction of m_edgeOfWorldWidth (500) stays, so the ramp is the game's own, 500 m before the water's edge.
    // (Better Continents 10 also removed the subtraction, which left a step at the edge: LerpStep(edge, edge, x). Expand World Size's patch, where that
    // comes from, removes it too but moves the start to the world radius. This one is the game's own code at the vanilla size and keeps the game's
    // meaning at any other: the Weather module's edge test is TotalRadius - m_edgeOfWorldWidth.)
    private static IEnumerable<CodeInstruction> UpdateWindTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        float total = ChecksSize.TotalRadius;
        return IlConstants.Edit("EnvMan.UpdateWind", instructions, c => c
            .Replace(10500f, total)
            .Replace(10500f, total)
            .Replace(10500f, total));
    }

    // WaterVolume.GetWaterSurface: the water drops 100 m past the water's edge.
    private static IEnumerable<CodeInstruction> GetWaterSurfaceTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        float total = ChecksSize.TotalRadius;
        return IlConstants.Edit("WaterVolume.GetWaterSurface", instructions, c => c.Replace(10500f, total));
    }

    // WorldGenerator.GetBiomeHeight: the ocean floor past the water's edge (-2).
    private static IEnumerable<CodeInstruction> GetBiomeHeightTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        float total = HeightsSize.TotalRadius;
        return IlConstants.Edit("WorldGenerator.GetBiomeHeight", instructions, c => c.Replace(10500f, total));
    }

    // WorldGenerator.GetBaseHeight: the land drops away from 10000 m (the world radius) to -0.2 at 10500 m (the edge) and to -2 over the last 10 m.
    // The menu terrain comes first in the method and has none of these.
    private static IEnumerable<CodeInstruction> GetBaseHeightTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var size = HeightsSize;
        var offset1 = AccessTools.Field(typeof(WorldGenerator), nameof(WorldGenerator.m_offset1));
        return IlConstants.Edit("WorldGenerator.GetBaseHeight", instructions, c => c
            // Skipping the menu part.
            .SkipTo(code => code.opcode == System.Reflection.Emit.OpCodes.Ldfld && Equals(code.operand, offset1))
            .Replace(10000f, size.WorldRadius)
            .Replace(10000f, size.WorldRadius)
            .Replace(10500f, size.TotalRadius)
            .Replace(10490f, size.TotalRadius - 10f)
            .Replace(10500f, size.TotalRadius));
    }

    // ---- the Ashlands' limit ------------------------------------------------------------------------------------------

    // WorldGenerator.GetAshlandsHeight: BC 0.11.0 ring fixes (F1 + F2).
    // On a scaled layout, the Ashlands belt (1000 m) and land width (7500 m) scale with LayoutRatio, and the coast ramp starts at WorldRadius + 150 m (vanilla's 10150 m).
    // On an unscaled (legacy vanilla-layout) world, only 10150 m moves to TotalRadius to preserve existing terrain bit for bit.
    private static IEnumerable<CodeInstruction> GetAshlandsHeightTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var size = AshlandsLimit.Size;
        if (!size.ScaledLayout)
            return IlConstants.Edit("WorldGenerator.GetAshlandsHeight", instructions, c => c.Replace(10150d, (double)size.TotalRadius));
        double ratio = size.LayoutRatio;
        return IlConstants.Edit("WorldGenerator.GetAshlandsHeight", instructions, c => c
            .Replace(1000d, 1000d * ratio)
            .Replace(7500d, 7500d * ratio)
            .Replace(10150d, (double)size.WorldRadius + 150d));
    }
}
