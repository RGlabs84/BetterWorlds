// Portions derived from Better Continents (BetterContinents.WorldSizePatch.cs, its Constants class, LGPL-2.1, by Wubarrk): the helper that rewrites a game method's constants.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace BetterWorlds.Director.Core;

/// <summary>
/// A method's instructions, its constants replaced one after another, for the world-size transpilers. Each replacement takes the next load of that
/// constant after the previous replacement (as CodeMatcher's MatchForward and SetOperandAndAdvance did), so a call order that follows the method's
/// reading order picks the right occurrence of a number the game uses more than once; and a constant that is not there throws, so the patch fails
/// loudly instead of leaving a world with the game's size at some edge.
///
/// A transpiler should not call this directly but through <see cref="Edit"/>: it works on copies (so a failure half way changes nothing), reports a
/// constant that is not where it was expected (<see cref="WorldSize.Problems"/> and the log, naming the method) and returns the instructions it was given.
/// Harmony runs all of a method's transpilers again whenever any patch of that method changes, ours or another mod's, so a transpiler must be a pure
/// function of its group's size (<see cref="PatchGroup.Size"/>), never of the world that happens to be loaded.
/// </summary>
internal sealed class IlConstants
{
    public readonly List<CodeInstruction> Codes;
    private int position;
    private readonly string method;

    /// <param name="instructions">The method's instructions; copied (labels and exception blocks kept), so the caller's are never changed.</param>
    /// <param name="method">The game's method, for the messages ("Ship.ApplyEdgeForce").</param>
    public IlConstants(IEnumerable<CodeInstruction> instructions, string method = "the method")
    {
        this.method = method;
        Codes = instructions.Select(code => new CodeInstruction(code)).ToList();
    }

    /// <summary>
    /// Runs <paramref name="edit"/> on a copy of <paramref name="instructions"/> and returns the result. If a constant is not where it was expected
    /// (or anything else throws) the failure is reported once through <see cref="WorldSize.ReportPatchProblem"/> and the instructions come back
    /// untouched: the method keeps what it had.
    /// </summary>
    public static IEnumerable<CodeInstruction> Edit(string method, IEnumerable<CodeInstruction> instructions, Func<IlConstants, IlConstants> edit)
    {
        var original = instructions as IList<CodeInstruction> ?? instructions.ToList();
        try
        {
            return edit(new IlConstants(original, method)).Codes;
        }
        catch (Exception ex)
        {
            WorldSize.ReportPatchProblem(method, ex);
            return original;
        }
    }

    /// <summary>On to the first instruction from here that matches.</summary>
    public IlConstants SkipTo(Func<CodeInstruction, bool> match)
    {
        position = Find(match, "the instruction to start from");
        return this;
    }

    public IlConstants Replace(float value, float newValue)
    {
        int at = Find(code => code.opcode == OpCodes.Ldc_R4 && code.operand is float f && f.Equals(value), $"ldc.r4 {value}");
        Codes[at].operand = newValue;
        position = at + 1;
        return this;
    }

    public IlConstants Replace(double value, double newValue)
    {
        int at = Find(code => code.opcode == OpCodes.Ldc_R8 && code.operand is double d && d.Equals(value), $"ldc.r8 {value}");
        Codes[at].operand = newValue;
        position = at + 1;
        return this;
    }

    public IlConstants Replace(int value, int newValue)
    {
        int at = Find(code => code.opcode == OpCodes.Ldc_I4 && code.operand is int i && i == value, $"ldc.i4 {value}");
        Codes[at].operand = newValue;
        position = at + 1;
        return this;
    }

    /// <summary>Every load of a static float field, anywhere in the method, becomes this value (keeping any labels).</summary>
    public IlConstants ReplaceLoads(FieldInfo field, float value)
    {
        int count = 0;
        foreach (var code in Codes)
            if (code.opcode == OpCodes.Ldsfld && Equals(code.operand, field))
            {
                code.opcode = OpCodes.Ldc_R4;
                code.operand = value;
                count++;
            }
        if (count == 0)
            throw new InvalidOperationException($"World size: ldsfld {field.Name} is not where it was expected in {method}.");
        return this;
    }

    /// <summary>The next load of a float field is multiplied by <paramref name="factor"/> (two instructions after it).</summary>
    public IlConstants Scale(FieldInfo field, float factor)
    {
        int at = Find(code => code.opcode == OpCodes.Ldfld && Equals(code.operand, field), $"ldfld {field.Name}");
        Codes.InsertRange(at + 1, new[] { new CodeInstruction(OpCodes.Ldc_R4, factor), new CodeInstruction(OpCodes.Mul) });
        position = at + 3;
        return this;
    }

    /// <summary>The next instructions become nops (they keep their operands, and any labels).</summary>
    public IlConstants Nop(int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (position >= Codes.Count)
                throw new InvalidOperationException($"World size: {method} ends before the instructions to remove.");
            Codes[position++].opcode = OpCodes.Nop;
        }
        return this;
    }

    private int Find(Func<CodeInstruction, bool> match, string what)
    {
        for (int i = position; i < Codes.Count; i++)
            if (match(Codes[i]))
                return i;
        throw new InvalidOperationException($"World size: {what} is not where it was expected in {method}.");
    }
}
