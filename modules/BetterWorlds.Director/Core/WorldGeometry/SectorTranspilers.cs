// Portions derived from Better Continents 10 (WorldSectors.cs: GetSaveClonePerChunkTranspiler, ChunksAcross), LGPL-2.1, by Wubarrk. Adapted for BetterWorlds.
//
// The game's three save-planning methods have the sector array's size in their code as constants (ZDOMan, Valheim 1.0.17, client and dedicated server alike):
//
//   GetSaveClonePerChunk   counts the objects of each 8 x 8 chunk of the sector array in an int[4096] (64 x 64 chunks), merges 2 x 2 of them into one of 32 x 32
//                          (int[1024]) where it is worth it, then 16 x 16 and 8 x 8 (DecideChunkSize), and collects each chunk's objects (AddObjectsPerChunk).
//                          Constants: the four array lengths 4096, 1024, 256, 64; the sector loops' 512 places a side (twice); the chunk's 8 zones a side
//                          (loop bound and step, twice each); the sizes of the number arrays the 3 + 4 calls are given (64, 32, 16 and 64, 32, 16, 8).
//   AddObjectsPerChunk     "num = 64 / size" (how many of the 64 chunks of a side one number is), and "8 * num" zones, twice.
//   DecideChunkSize        "num = 64 / size".
//
// A wide world (8 zones to a chunk, 256 chunks a side, 2048 sectors a side) changes the 64s and the 512s and the array lengths (BC10's transpilers, exactly).
// An x16 world (16 zones to a chunk, N chunks a side, 16 N sectors a side) also changes the 8s. Every instruction the transpiler does not expect is refused with an
// InvalidOperationException, so a game update, or another mod's transpiler, makes the patch fail (and WorldSectors take every hook off again) rather than
// plan a save wrongly.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace BetterWorlds.Director.Core;

internal static class SectorTranspilers
{
    /// <summary>The value an int constant instruction loads, whichever of the game's forms it is in; null for any other instruction.</summary>
    internal static int? IntLoad(CodeInstruction code)
    {
        var op = code.opcode;
        if (op == OpCodes.Ldc_I4) return (int)code.operand;
        if (op == OpCodes.Ldc_I4_S) return Convert.ToInt32(code.operand);
        if (op == OpCodes.Ldc_I4_M1) return -1;
        if (op == OpCodes.Ldc_I4_0) return 0;
        if (op == OpCodes.Ldc_I4_1) return 1;
        if (op == OpCodes.Ldc_I4_2) return 2;
        if (op == OpCodes.Ldc_I4_3) return 3;
        if (op == OpCodes.Ldc_I4_4) return 4;
        if (op == OpCodes.Ldc_I4_5) return 5;
        if (op == OpCodes.Ldc_I4_6) return 6;
        if (op == OpCodes.Ldc_I4_7) return 7;
        if (op == OpCodes.Ldc_I4_8) return 8;
        return null;
    }

    /// <summary>The instruction now loads this value (it keeps its labels and blocks).</summary>
    private static void SetIntLoad(CodeInstruction code, int value)
    {
        code.opcode = OpCodes.Ldc_I4;
        code.operand = value;
    }

    private static bool Calls(CodeInstruction code, string name) =>
        (code.opcode == OpCodes.Call || code.opcode == OpCodes.Callvirt) && code.operand is MethodBase { Name: var called } && called == name;

    private static bool IsLessThanBranch(CodeInstruction code) => code.opcode == OpCodes.Blt_Un_S || code.opcode == OpCodes.Blt_Un || code.opcode == OpCodes.Blt_S || code.opcode == OpCodes.Blt;

    internal static InvalidOperationException Unexpected(string method, string what) => new($"Sectors: {what} is not where it was expected in {method}.");

    /// <summary>What a rewrite changes: the instruction's place, and the value it loads afterwards.</summary>
    private readonly struct Change
    {
        internal readonly int Index, Value;

        internal Change(int index, int value)
        {
            Index = index;
            Value = value;
        }
    }

    /// <summary>
    /// Writes the changes. An instruction already loading the value is left as the game wrote it (so a wide map's IL is BC10's, instruction for instruction), and
    /// two changes to one instruction are a bug in a transpiler above.
    /// </summary>
    private static List<CodeInstruction> Apply(List<CodeInstruction> codes, List<Change> changes)
    {
        var seen = new HashSet<int>();
        foreach (var change in changes)
        {
            if (!seen.Add(change.Index))
                throw new InvalidOperationException($"Sectors: instruction {change.Index} would be rewritten twice.");
            if (IntLoad(codes[change.Index]) != change.Value)
                SetIntLoad(codes[change.Index], change.Value);
        }
        return codes;
    }

    /// <summary>ZDOMan.GetSaveClonePerChunk, for this map. Changes 13 constants for a wide map, 17 for an x16 one; anything else in the method is left, and checked.</summary>
    internal static List<CodeInstruction> GetSaveClonePerChunk(SectorScheme scheme, IEnumerable<CodeInstruction> instructions)
    {
        const string method = "ZDOMan.GetSaveClonePerChunk";
        var codes = new List<CodeInstruction>(instructions);
        var changes = new List<Change>();
        int chunks = scheme.ChunksPerAxis;
        // The four arrays of numbers.
        int[] arrays = { 4096, 1024, 256, 64 };
        var arrayLengths = scheme.ArrayLengths;
        int found = 0;
        for (int i = 1; i < codes.Count; i++)
            if (codes[i].opcode == OpCodes.Newarr && codes[i].operand is Type { Name: "Int32" } && IntLoad(codes[i - 1]) is { } length)
            {
                if (found >= arrays.Length || length != arrays[found])
                    throw Unexpected(method, $"an array of {length} numbers");
                changes.Add(new Change(i - 1, arrayLengths[found]));
                found++;
            }
        if (found != arrays.Length)
            throw Unexpected(method, "the four arrays of numbers");
        // The loops over the sector array's 512 places on each axis.
        int loops = 0;
        for (int i = 0; i < codes.Count; i++)
            if (IntLoad(codes[i]) == SectorMap.VanillaWidth)
            {
                changes.Add(new Change(i, scheme.Width));
                loops++;
            }
        if (loops != 2)
            throw Unexpected(method, "the two loops over 512 sectors");
        // The chunk's 8 zones a side: the two inner loops' bound (num4 < 8, num5 < 8) and the two outer loops' step (num2 += 8, num3 += 8). The 8 that is the size
        // of the last AddObjectsPerChunk's array is followed by the chunk size 3, and is dealt with below with the other calls.
        int bounds = 0, steps = 0;
        for (int i = 0; i + 1 < codes.Count; i++)
        {
            if (IntLoad(codes[i]) != 8)
                continue;
            if (IsLessThanBranch(codes[i + 1]))
            {
                bounds++;
                changes.Add(new Change(i, scheme.ZonesPerChunk));
            }
            else if (codes[i + 1].opcode == OpCodes.Add)
            {
                steps++;
                changes.Add(new Change(i, scheme.ZonesPerChunk));
            }
        }
        if (bounds != 2 || steps != 2)
            throw Unexpected(method, "the 8 zones a side of a chunk (two loop bounds and two steps)");
        // The sizes of the number arrays in the calls: this, size, chunk size, two arrays.
        int[] decide = { 64, 32, 16 }, add = { 64, 32, 16, 8 }, decideChunk = { 1, 2, 3 }, addChunk = { 0, 1, 2, 3 };
        int decided = 0, added = 0;
        for (int i = 0; i < codes.Count; i++)
        {
            bool isDecide = Calls(codes[i], nameof(ZDOMan.DecideChunkSize)), isAdd = Calls(codes[i], nameof(ZDOMan.AddObjectsPerChunk));
            if (!isDecide && !isAdd)
                continue;
            if (i < 5 || IntLoad(codes[i - 4]) is not { } size)
                throw Unexpected(method, $"the size an array is called with ({codes[i].operand})");
            var expected = isDecide ? decide : add;
            var expectedChunk = isDecide ? decideChunk : addChunk;
            int index = isDecide ? decided++ : added++;
            if (index >= expected.Length || size != expected[index] || IntLoad(codes[i - 3]) != expectedChunk[index])
                throw Unexpected(method, $"the size {size} of a call to {(isDecide ? "DecideChunkSize" : "AddObjectsPerChunk")}");
            // 64, 32, 16, 8 of the game's 64 chunks a side become the same fractions of this map's.
            changes.Add(new Change(i - 4, size * chunks / 64));
        }
        if (decided != decide.Length || added != add.Length)
            throw Unexpected(method, "the calls that give the arrays' sizes");
        return Apply(codes, changes);
    }

    /// <summary>ZDOMan.AddObjectsPerChunk, for this map: "64 / size" becomes "chunks / size", and "8 * num" zones "zones-per-chunk * num".</summary>
    internal static List<CodeInstruction> AddObjectsPerChunk(SectorScheme scheme, IEnumerable<CodeInstruction> instructions)
    {
        const string method = "ZDOMan.AddObjectsPerChunk";
        var codes = new List<CodeInstruction>(instructions);
        var changes = new List<Change>();
        ChunksAcross(method, codes, scheme, changes);
        // The zones a chunk covers: "8 * num" twice (ldc.i4.8, ldloc.0 = num, mul), as the loops' end.
        int zones = 0;
        for (int i = 0; i + 2 < codes.Count; i++)
            if (IntLoad(codes[i]) == 8 && codes[i + 1].opcode == OpCodes.Ldloc_0 && codes[i + 2].opcode == OpCodes.Mul)
            {
                changes.Add(new Change(i, scheme.ZonesPerChunk));
                zones++;
            }
        if (zones != 2)
            throw Unexpected(method, "the 8 zones a side of a chunk, times the chunks a number stands for");
        return Apply(codes, changes);
    }

    /// <summary>ZDOMan.DecideChunkSize, for this map: "64 / size" becomes "chunks / size".</summary>
    internal static List<CodeInstruction> DecideChunkSize(SectorScheme scheme, IEnumerable<CodeInstruction> instructions)
    {
        var codes = new List<CodeInstruction>(instructions);
        var changes = new List<Change>();
        ChunksAcross("ZDOMan.DecideChunkSize", codes, scheme, changes);
        return Apply(codes, changes);
    }

    /// <summary>64 becomes the chunk count where it is divided by the size (the next instruction loads argument 1, the size, then divides). There is exactly one.</summary>
    private static void ChunksAcross(string method, List<CodeInstruction> codes, SectorScheme scheme, List<Change> changes)
    {
        int found = 0;
        for (int i = 0; i + 2 < codes.Count; i++)
            if (IntLoad(codes[i]) == 64 && codes[i + 1].opcode == OpCodes.Ldarg_1 && (codes[i + 2].opcode == OpCodes.Div || codes[i + 2].opcode == OpCodes.Div_Un))
            {
                changes.Add(new Change(i, scheme.ChunksPerAxis));
                found++;
            }
        if (found != 1)
            throw Unexpected(method, "the 64 chunks a side, divided by the size");
    }
}
