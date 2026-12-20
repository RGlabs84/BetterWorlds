// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// The patch methods of High Terrain: prefixes and postfixes for the game's methods, and transpilers that find the game's own numbers by their IL and name them (type and member names, not the types: the same
/// code is read in the client's assembly and the dedicated server's, which are two assemblies). A transpiler that finds nothing to change says so (the game was updated) and returns the game's code untouched.
/// Switched on and off by <see cref="HighTerrainToggles"/>. Every patch method is static and binds its parameters by name (<c>__instance</c>, <c>__result</c>, <c>position</c>, <c>me</c>).
/// </summary>
internal static class HighTerrainPatches
{
    // ---- Character.InInterior -------------------------------------------------------------------------------------------

    // The three overloads, by the names of their own parameters (Harmony passes them by name).
    internal static bool InteriorOfPoint(Vector3 position, ref bool __result)
    {
        __result = HighTerrain.Interior(position);
        return false;
    }

    internal static bool InteriorOfTransform(Transform me, ref bool __result)
    {
        __result = HighTerrain.Interior(me);
        return false;
    }

    internal static bool InteriorOfCharacter(Character __instance, ref bool __result)
    {
        __result = HighTerrain.Interior(__instance);
        return false;
    }

    private static readonly MethodInfo ForPoint = AccessTools.Method(typeof(HighTerrain), nameof(HighTerrain.Interior), new[] { typeof(Vector3) });
    private static readonly MethodInfo ForTransform = AccessTools.Method(typeof(HighTerrain), nameof(HighTerrain.Interior), new[] { typeof(Transform) });
    private static readonly MethodInfo ForCharacter = AccessTools.Method(typeof(HighTerrain), nameof(HighTerrain.Interior), new[] { typeof(Character) });

    /// <summary>How many instructions the last run of each transpiler changed (the offline IL check reads these; the game does not).</summary>
    internal static readonly Dictionary<string, int> LastChanged = new Dictionary<string, int>();

    // Every call of Character.InInterior (any of the three) becomes the same call of HighTerrain.Interior: the same arguments are on the stack and a bool comes back. The instruction itself is changed, so its labels
    // and blocks stay.
    internal static IEnumerable<CodeInstruction> RedirectInterior(IEnumerable<CodeInstruction> instructions, MethodBase? original = null)
    {
        var code = new List<CodeInstruction>(instructions);
        int changed = 0;
        foreach (CodeInstruction instruction in code)
        {
            if (!Calls(instruction, "Character", "InInterior") || !(instruction.operand is MethodInfo method))
                continue;
            ParameterInfo[] parameters = method.GetParameters();
            MethodInfo? to = parameters.Length == 0 ? ForCharacter
                : parameters[0].ParameterType.Name == "Vector3" ? ForPoint
                : parameters[0].ParameterType.Name == "Transform" ? ForTransform : null;
            if (to == null)
                continue;
            instruction.opcode = OpCodes.Call;
            instruction.operand = to;
            changed++;
        }
        return Done(code, changed, original, "a call of Character.InInterior", nameof(RedirectInterior));
    }

    // ---- RandEventSystem: "position.y > 3000f" ---------------------------------------------------------------------------

    private static readonly MethodInfo Interior = ForPoint;

    // `<a Vector3>; ldfld Vector3::y; ldc.r4 3000; cgt` and the same with a branch (`bgt` when the event is not for a player up there, `ble.un` the other way round) become `<the Vector3>; call HighTerrain.Interior` and
    // the branch of the bool: what is on the stack is the point itself (the game's two uses are `ldarg position` and `ldfld PlayerEventData::position`).
    internal static IEnumerable<CodeInstruction> RedirectEventHeight(IEnumerable<CodeInstruction> instructions, MethodBase? original = null)
    {
        var code = new List<CodeInstruction>(instructions);
        int changed = 0;
        for (int i = 1; i + 2 < code.Count; i++)
        {
            if (!LoadsField(code[i], "Vector3", "y") || !IsFloat(code[i + 1], HighTerrain.InteriorHeight) || PushesAddress(code[i - 1]))
                continue;
            CodeInstruction compare = code[i + 2];
            OpCode? branch = null;
            if (compare.opcode == OpCodes.Bgt) branch = OpCodes.Brtrue;
            else if (compare.opcode == OpCodes.Bgt_S) branch = OpCodes.Brtrue_S;
            else if (compare.opcode == OpCodes.Ble || compare.opcode == OpCodes.Ble_Un) branch = OpCodes.Brfalse;
            else if (compare.opcode == OpCodes.Ble_S || compare.opcode == OpCodes.Ble_Un_S) branch = OpCodes.Brfalse_S;
            else if (compare.opcode != OpCodes.Cgt)
                continue;
            code[i].opcode = OpCodes.Call;
            code[i].operand = Interior;
            Remove(code, i + 1);
            if (branch != null)
                code[i + 1].opcode = branch.Value;
            else
                Remove(code, i + 1);
            changed++;
        }
        return Done(code, changed, original, "a test of a point's height against 3000", nameof(RedirectEventHeight));
    }

    // ---- the ground rays ------------------------------------------------------------------------------------------------

    private static readonly MethodInfo RayStart = AccessTools.Method(typeof(HighTerrain), nameof(HighTerrain.RayStart));
    private static readonly MethodInfo RayLength = AccessTools.Method(typeof(HighTerrain), nameof(HighTerrain.RayLength));
    private static readonly MethodInfo RaiseOrigin = AccessTools.Method(typeof(HighTerrain), nameof(HighTerrain.RaiseOrigin));
    private static readonly MethodInfo BlockerLift = AccessTools.Method(typeof(HighTerrain), nameof(HighTerrain.BlockerLift));

    // `origin.y = 6000f` (ZoneSystem.GetGroundHeight, both, and Pathfinding.FindGround) and the ray's 10000 m, which is as long again as the start is higher.
    internal static IEnumerable<CodeInstruction> RaiseGroundRay(IEnumerable<CodeInstruction> instructions, MethodBase? original = null)
    {
        (List<CodeInstruction> source, List<CodeInstruction> code) = Copy(instructions);
        int starts = 0, lengths = 0;
        for (int i = 0; i + 1 < code.Count; i++)
        {
            if (IsFloat(code[i], 6000f) && StoresField(code[i + 1], "Vector3", "y"))
            {
                code.Insert(i + 1, new CodeInstruction(OpCodes.Call, RayStart));
                starts++;
            }
            else if (IsFloat(code[i], 10000f))
            {
                code.Insert(i + 1, new CodeInstruction(OpCodes.Ldc_R4, 6000f));
                code.Insert(i + 2, new CodeInstruction(OpCodes.Call, RayLength));
                lengths++;
            }
        }
        return Checked(starts == 1 && lengths == 1, code, source, original, "the start (6000 m) and the length (10000 m) of a ground ray", nameof(RaiseGroundRay), starts + lengths);
    }

    // `p + Vector3.up * 5000f` and the ray's 10000 m (ZoneSystem.GetGroundData), `p + Vector3.up * 500f` and 1000 m (the grass's ClutterSystem.GetGroundInfo): the origin is lifted when it is under the top of the world,
    // and the ray made as much longer.
    internal static IEnumerable<CodeInstruction> RaiseGroundDataRay(IEnumerable<CodeInstruction> instructions, MethodBase? original = null)
        => RaiseUpRay(instructions, original, 5000f, 10000f, "ground data", nameof(RaiseGroundDataRay));

    internal static IEnumerable<CodeInstruction> RaiseClutterRay(IEnumerable<CodeInstruction> instructions, MethodBase? original = null)
        => RaiseUpRay(instructions, original, 500f, 1000f, "grass", nameof(RaiseClutterRay));

    private static IEnumerable<CodeInstruction> RaiseUpRay(IEnumerable<CodeInstruction> instructions, MethodBase? original, float up, float length, string what, string patch)
    {
        (List<CodeInstruction> source, List<CodeInstruction> code) = Copy(instructions);
        int starts = 0, lengths = 0;
        for (int i = 0; i + 2 < code.Count; i++)
        {
            if (IsFloat(code[i], up) && Calls(code[i + 1], "Vector3", "op_Multiply") && Calls(code[i + 2], "Vector3", "op_Addition"))
            {
                code.Insert(i + 3, new CodeInstruction(OpCodes.Call, RaiseOrigin));
                starts++;
            }
            else if (IsFloat(code[i], length))
            {
                code.Insert(i + 1, new CodeInstruction(OpCodes.Ldc_R4, up));
                code.Insert(i + 2, new CodeInstruction(OpCodes.Call, RayLength));
                lengths++;
            }
        }
        return Checked(starts == 1 && lengths == 1, code, source, original, $"the origin ({up:0} m over the point) and the length ({length:0} m) of the {what} ray", patch, starts + lengths);
    }

    // `p.y += 2000f` (ZoneSystem.IsBlocked): the 2000 becomes HighTerrain.BlockerLift(p), 2000 m or as much as puts the start 2000 m over the ground below the point. `p` is the argument after `this`.
    internal static IEnumerable<CodeInstruction> RaiseBlockedRay(IEnumerable<CodeInstruction> instructions, MethodBase? original = null)
    {
        (List<CodeInstruction> source, List<CodeInstruction> code) = Copy(instructions);
        int changed = 0;
        bool shape = original == null || (!original.IsStatic && original.GetParameters().Length == 1 && original.GetParameters()[0].ParameterType.Name == "Vector3");
        for (int i = 0; shape && i + 1 < code.Count; i++)
        {
            if (!IsFloat(code[i], 2000f) || code[i + 1].opcode != OpCodes.Add)
                continue;
            code[i].opcode = OpCodes.Ldarg_1;
            code[i].operand = null;
            code.Insert(i + 1, new CodeInstruction(OpCodes.Call, BlockerLift));
            changed++;
        }
        return Checked(changed == 1, code, source, original, "the 2000 m a blocker ray starts over its point", nameof(RaiseBlockedRay), changed);
    }

    // ---- the AI's navigation tiles ----------------------------------------------------------------------------------------

    // Pathfinding.GetTilePos(id) is (id.x * size, 2500, id.y * size).
    internal static void TilePosition(ref Vector3 __result) => __result.y = HighTerrain.TileCentre(__result.x, __result.z, __result.y);

    // ---- altitude limits ------------------------------------------------------------------------------------------------

    private static readonly MethodInfo MaxAltitude = AccessTools.Method(typeof(HighTerrain), nameof(HighTerrain.MaxAltitude));
    private static readonly MethodInfo MaxElevation = AccessTools.Method(typeof(HighTerrain), nameof(HighTerrain.MaxElevation));

    // Every read of a field m_maxAltitude (ZoneVegetation, ZoneLocation and SpawnData each have one) or m_maxAlt (the grass's Clutter), through HighTerrain.
    internal static IEnumerable<CodeInstruction> LiftMaxAltitude(IEnumerable<CodeInstruction> instructions, MethodBase? original = null)
    {
        var code = new List<CodeInstruction>(instructions);
        int changed = 0;
        for (int i = 0; i < code.Count; i++)
        {
            if (!LoadsField(code[i], null, "m_maxAltitude") && !LoadsField(code[i], null, "m_maxAlt"))
                continue;
            code.Insert(i + 1, new CodeInstruction(OpCodes.Call, MaxAltitude));
            changed++;
            i++;
        }
        return Done(code, changed, original, "a read of m_maxAltitude or m_maxAlt", nameof(LiftMaxAltitude));
    }

    // The same for m_maxElevation of RandomSpawn and RandomObject (an int).
    internal static IEnumerable<CodeInstruction> LiftMaxElevation(IEnumerable<CodeInstruction> instructions, MethodBase? original = null)
    {
        var code = new List<CodeInstruction>(instructions);
        int changed = 0;
        for (int i = 0; i < code.Count; i++)
        {
            if (!LoadsField(code[i], null, "m_maxElevation"))
                continue;
            code.Insert(i + 1, new CodeInstruction(OpCodes.Call, MaxElevation));
            changed++;
            i++;
        }
        return Done(code, changed, original, "a read of m_maxElevation", nameof(LiftMaxElevation));
    }

    // ---- the Valkyrie ---------------------------------------------------------------------------------------------------

    internal static void ValkyrieAwake(Valkyrie __instance)
    {
        Player player = Player.m_localPlayer;
        if (!player) return;
        float lift = HighTerrain.ValkyrieLift(player.transform.position.y);
        if (lift <= 0f) return;
        __instance.m_startAltitude += lift;
        __instance.m_descentAltitude += lift;
    }

    // ---- reading IL by name ---------------------------------------------------------------------------------------------

    private static bool IsFloat(CodeInstruction i, float value) => i.opcode == OpCodes.Ldc_R4 && i.operand is float f && f == value;

    private static bool Calls(CodeInstruction i, string type, string name)
        => (i.opcode == OpCodes.Call || i.opcode == OpCodes.Callvirt) && i.operand is MethodBase m && m.Name == name && m.DeclaringType?.Name == type;

    private static bool LoadsField(CodeInstruction i, string? type, string name)
        => i.opcode == OpCodes.Ldfld && i.operand is FieldInfo f && f.Name == name && (type == null || f.DeclaringType?.Name == type);

    private static bool StoresField(CodeInstruction i, string type, string name)
        => i.opcode == OpCodes.Stfld && i.operand is FieldInfo f && f.Name == name && f.DeclaringType?.Name == type;

    private static bool PushesAddress(CodeInstruction i)
        => i.opcode == OpCodes.Ldflda || i.opcode == OpCodes.Ldarga || i.opcode == OpCodes.Ldarga_S || i.opcode == OpCodes.Ldloca || i.opcode == OpCodes.Ldloca_S
        || i.opcode == OpCodes.Ldsflda || i.opcode == OpCodes.Ldelema;

    // Takes an instruction out; what jumps to it, or starts or ends a block there, goes to the one after it.
    private static void Remove(List<CodeInstruction> code, int index)
    {
        CodeInstruction removed = code[index];
        CodeInstruction next = code[index + 1];
        next.labels.AddRange(removed.labels);
        next.blocks.InsertRange(0, removed.blocks);
        code.RemoveAt(index);
    }

    private static List<CodeInstruction> Done(List<CodeInstruction> code, int changed, MethodBase? method, string what, string patch)
    {
        LastChanged[patch] = changed;
        return changed == 0 ? NotFound(code, method, what) : code;
    }

    private static IEnumerable<CodeInstruction> Checked(bool ok, List<CodeInstruction> code, List<CodeInstruction> source, MethodBase? method, string what, string patch, int changed)
    {
        LastChanged[patch] = ok ? changed : 0;
        return ok ? code : NotFound(source, method, what);
    }

    // The instructions as they were, and a copy of them (labels and blocks kept) to change: a transpiler that does not find all it expects gives the first back, so that the game's rule is left exactly as it is.
    private static (List<CodeInstruction> source, List<CodeInstruction> copy) Copy(IEnumerable<CodeInstruction> instructions)
    {
        var source = new List<CodeInstruction>(instructions);
        return (source, source.ConvertAll(i => new CodeInstruction(i)));
    }

    private static List<CodeInstruction> NotFound(List<CodeInstruction> unchanged, MethodBase? method, string what)
    {
        MapLog.Warn($"[Maps] High terrain: did not find {what} in {method?.DeclaringType?.Name}.{method?.Name} as expected: that game rule is left as it is (was the game updated?)");
        return unchanged;
    }
}
