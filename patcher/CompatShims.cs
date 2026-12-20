// Portions derived from Better Continents (patcher/CompatShims.cs, MIT, by Wubarrk): the engine-free part of the preloader patcher.
// Valheim 1.0.30+ removed SoftReference<T>.Name (renamed `name`) and BinarySearchDictionary<K,V>.SetValue.
// Gives the game's assemblies those members back in memory before any plugin loads, only where missing.
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace BetterWorlds.Compat
{
  public static class CompatShims
  {
    public const string SoftReferenceAssembly = "SoftReferenceableAssets";
    public const string UtilsAssembly = "assembly_utils";

    public static List<string> Apply(AssemblyDefinition assembly, bool enabled)
    {
      var lines = new List<string>();
      string name = assembly.Name.Name;
      if (name == SoftReferenceAssembly) lines.Add(SoftReferenceName(assembly, enabled));
      else if (name == UtilsAssembly) lines.Add(BinarySearchSetValue(assembly, enabled));
      else if (name == PoleClaimPatch.GameAssembly) lines.Add(HeightmapBiomeWeights(assembly, enabled));
      return lines;
    }

    /// <summary>
    /// Valheim 1.0.32 declares <c>Heightmap.s_tempBiomeWeights</c> as <c>private static readonly float[] = new float[10]</c>.
    /// Expand World Data 1.86 resizes it to 32 via reflection (<c>FieldInfo.SetValue</c>), which on Mono/Unity 6 leaves
    /// already-JITted or patched <c>Heightmap.GetBiome</c> methods holding a constant-folded pointer to the old 10-element array
    /// that BDWGC can free/reuse (causing intermittent NullReferenceException / IndexOutOfRangeException on mixed-biome zones).
    /// Stripping InitOnly and initializing the array to 32 slots in <c>Heightmap..cctor</c> eliminates the mutation and race completely.
    /// </summary>
    public static string HeightmapBiomeWeights(AssemblyDefinition assembly, bool enabled)
    {
      const string what = "Heightmap.s_tempBiomeWeights (InitOnly + 32-slot EWD compat)";
      var hm = assembly.MainModule.GetType("Heightmap");
      if (hm == null) return what + ": Heightmap type not found, left alone";
      var field = hm.Fields.FirstOrDefault(f => f.Name == "s_tempBiomeWeights" && f.IsStatic);
      if (field == null) return what + ": field not found, left alone";
      if (!enabled) return what + ": compatibility switch is off";
      bool stripped = false;
      if ((field.Attributes & FieldAttributes.InitOnly) != 0)
      {
        field.Attributes &= ~FieldAttributes.InitOnly;
        stripped = true;
      }
      bool resized = false;
      var cctor = hm.Methods.FirstOrDefault(m => m.Name == ".cctor" && m.HasBody);
      if (cctor != null)
      {
        var ins = cctor.Body.Instructions;
        for (int i = 2; i < ins.Count; i++)
        {
          if (ins[i].OpCode == OpCodes.Stsfld && ins[i].Operand is FieldReference fr && fr.Name == "s_tempBiomeWeights"
              && ins[i - 1].OpCode == OpCodes.Newarr)
          {
            var lenIns = ins[i - 2];
            int cur = lenIns.OpCode == OpCodes.Ldc_I4_S ? Convert.ToInt32(lenIns.Operand)
                    : lenIns.OpCode == OpCodes.Ldc_I4 ? Convert.ToInt32(lenIns.Operand) : -1;
            if (cur > 0 && cur < 32)
            {
              lenIns.OpCode = OpCodes.Ldc_I4_S;
              lenIns.Operand = (sbyte)32;
              resized = true;
            }
            break;
          }
        }
      }
      return what + $": InitOnly stripped={stripped}, cctor size->32={resized}";
    }

    private static string SoftReferenceName(AssemblyDefinition assembly, bool enabled)
    {
      const string what = "SoftReference<T>.Name (renamed `name` in 1.0.30)";
      var type = assembly.MainModule.GetType("SoftReferenceableAssets.SoftReference`1");
      if (type == null) return what + ": not in this assembly, nothing to do";
      if (type.Methods.Any(m => m.Name == "get_Name" && !m.HasParameters)) return what + ": already present, not needed";
      var lower = type.Methods.FirstOrDefault(m => m.Name == "get_name" && !m.HasParameters && !m.IsStatic);
      if (lower == null) return what + ": the game has neither `Name` nor `name`, left alone";
      if (!enabled) return what + ": missing, but the compatibility switch is off";
      var shim = new MethodDefinition("get_Name", lower.Attributes, lower.ReturnType);
      var il = shim.Body.GetILProcessor();
      il.Emit(OpCodes.Ldarg_0);
      il.Emit(OpCodes.Call, Inst(lower, type));
      il.Emit(OpCodes.Ret);
      type.Methods.Add(shim);
      return what + ": get_Name added (forwards to get_name)";
    }

    private static string BinarySearchSetValue(AssemblyDefinition assembly, bool enabled)
    {
      const string what = "BinarySearchDictionary<K,V>.SetValue (removed in 1.0.30)";
      var type = assembly.MainModule.GetType("BinarySearchDictionary`2");
      if (type == null) return what + ": not in this assembly, nothing to do";
      if (type.Methods.Any(m => m.Name == "SetValue" && m.Parameters.Count == 2)) return what + ": already present, not needed";
      var find = type.Methods.FirstOrDefault(m => m.Name == "BinaryFindKeyIndex" && m.Parameters.Count == 2 && !m.IsStatic);
      var getByIndex = type.Methods.FirstOrDefault(m => m.Name == "GetValueByIndex" && m.Parameters.Count == 1);
      var setByIndex = type.Methods.FirstOrDefault(m => m.Name == "SetValueByIndex" && m.Parameters.Count == 2);
      var add = type.Methods.FirstOrDefault(m => m.Name == "Add" && m.Parameters.Count == 2);
      if (find == null || getByIndex == null || setByIndex == null || add == null) return what + ": required members not all present, left alone";
      if (type.GenericParameters.Count != 2) return what + ": not a two-parameter generic, left alone";
      if (!enabled) return what + ": missing, but the compatibility switch is off";
      var boolType = assembly.MainModule.TypeSystem.Boolean;
      var intType = assembly.MainModule.TypeSystem.Int32;
      var tKey = type.GenericParameters[0];
      var tValue = type.GenericParameters[1];
      var shim = new MethodDefinition("SetValue", MethodAttributes.Public | MethodAttributes.HideBySig, boolType);
      shim.Parameters.Add(new ParameterDefinition("key", ParameterAttributes.None, tKey));
      shim.Parameters.Add(new ParameterDefinition("value", ParameterAttributes.None, tValue));
      shim.Body.InitLocals = true;
      var exact = new VariableDefinition(boolType);
      var index = new VariableDefinition(intType);
      shim.Body.Variables.Add(exact);
      shim.Body.Variables.Add(index);
      var il = shim.Body.GetILProcessor();
      var addLabel = il.Create(OpCodes.Ldarg_0);
      var setLabel = il.Create(OpCodes.Ldarg_0);
      il.Emit(OpCodes.Ldarg_0);
      il.Emit(OpCodes.Ldarg_1);
      il.Emit(OpCodes.Ldloca, exact);
      il.Emit(OpCodes.Call, Inst(find, type));
      il.Emit(OpCodes.Stloc, index);
      il.Emit(OpCodes.Ldloc, exact);
      il.Emit(OpCodes.Brfalse, addLabel);
      il.Emit(OpCodes.Ldarg_0);
      il.Emit(OpCodes.Ldloc, index);
      il.Emit(OpCodes.Call, Inst(getByIndex, type));
      il.Emit(OpCodes.Box, tValue);
      il.Emit(OpCodes.Ldarg_2);
      il.Emit(OpCodes.Box, tValue);
      il.Emit(OpCodes.Call, assembly.MainModule.ImportReference(typeof(object).GetMethod("Equals", new[] { typeof(object), typeof(object) })));
      il.Emit(OpCodes.Brfalse, setLabel);
      il.Emit(OpCodes.Ldc_I4_0);
      il.Emit(OpCodes.Ret);
      il.Append(setLabel);
      il.Emit(OpCodes.Ldloc, index);
      il.Emit(OpCodes.Ldarg_2);
      il.Emit(OpCodes.Call, Inst(setByIndex, type));
      il.Emit(OpCodes.Ldc_I4_1);
      il.Emit(OpCodes.Ret);
      il.Append(addLabel);
      il.Emit(OpCodes.Ldarg_1);
      il.Emit(OpCodes.Ldarg_2);
      il.Emit(OpCodes.Call, Inst(add, type));
      il.Emit(OpCodes.Ldc_I4_1);
      il.Emit(OpCodes.Ret);
      type.Methods.Add(shim);
      return what + ": SetValue added (add or update; false only when the key exists with an equal value)";
    }

    private static MethodReference Inst(MethodDefinition method, TypeDefinition type)
    {
      if (!type.HasGenericParameters) return method;
      var self = new GenericInstanceType(type);
      foreach (var p in type.GenericParameters) self.GenericArguments.Add(p);
      var reference = new MethodReference(method.Name, method.ReturnType, self)
      {
        HasThis = method.HasThis,
        ExplicitThis = method.ExplicitThis,
        CallingConvention = method.CallingConvention,
      };
      foreach (var p in method.Parameters) reference.Parameters.Add(new ParameterDefinition(p.ParameterType));
      foreach (var g in method.GenericParameters) reference.GenericParameters.Add(new GenericParameter(g.Name, reference));
      return reference;
    }

    public const string SwitchName = "Mod Compatibility For Valheim 1.0.30";

    public static bool SwitchOn(string? cfgText) => SwitchOn(cfgText, SwitchName);

    public static bool SwitchOn(string? cfgText, string switchName)
    {
      if (string.IsNullOrEmpty(cfgText)) return true;
      foreach (var raw in cfgText!.Split('\n'))
      {
        var line = raw.Trim();
        if (line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith(";", StringComparison.Ordinal) || !line.StartsWith(switchName, StringComparison.OrdinalIgnoreCase)) continue;
        int eq = line.IndexOf('=');
        if (eq < 0) continue;
        return !string.Equals(line.Substring(eq + 1).Trim(), "false", StringComparison.OrdinalIgnoreCase);
      }
      return true;
    }
  }
}
