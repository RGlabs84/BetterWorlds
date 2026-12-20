// Portions derived from Better Continents (patcher/PoleClaimPatch.cs, MIT, by Wubarrk): early claim on snow paint and weather ring questions.
// Points TerrainComp.PaintCleared, EnvMan.UpdateEnvironment and EnvMan.GetBiome at BetterWorldsClaims in assembly_valheim before any plugin loads.
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace BetterWorlds.Compat
{
  public static class PoleClaimPatch
  {
    public const string GameAssembly = "assembly_valheim";
    public const string HookType = "BetterWorldsClaims";
    public const string BcHookType = "BetterContinentsClaims";
    public const string SwitchName = "Claim Pole Fixes Early";
    public const int HookVersion = 1;
    public const int Paint = 1, UpdateEnvironment = 2, GetBiome = 4;

    public static int Claimed;

    private sealed class Site
    {
      public string Name = "";
      public int Bit;
      public MethodDefinition? Method;
      public Instruction? DeepCall, AshCall;
      public string? Refusal;
    }

    public static List<string> Apply(AssemblyDefinition assembly, bool enabled)
    {
      var lines = new List<string>();
      if (assembly.Name.Name != GameAssembly)
        return lines;
      const string what = "the early claim on the snow paint's and the weather's ring questions";
      var module = assembly.MainModule;
      if (module.GetType(HookType) != null || module.GetType(BcHookType) != null)
      {
        lines.Add(what + ": the game's assembly already has an early claim hook, nothing to do");
        return lines;
      }
      var generator = module.GetType("WorldGenerator");
      var isDeepnorth = generator?.Methods.FirstOrDefault(m => IsRingQuestion(m, "IsDeepnorth"));
      var isAshlands = generator?.Methods.FirstOrDefault(m => IsRingQuestion(m, "IsAshlands"));
      if (isDeepnorth == null || isAshlands == null)
      {
        lines.Add(what + ": WorldGenerator.IsDeepnorth(float, float) and IsAshlands(float, float) are not both in this game, left alone");
        return lines;
      }

      var sites = new[]
      {
        Look(module, "TerrainComp", "PaintCleared", Paint, isDeepnorth, null),
        Look(module, "EnvMan", "UpdateEnvironment", UpdateEnvironment, isDeepnorth, isAshlands),
        Look(module, "EnvMan", "GetBiome", GetBiome, isDeepnorth, isAshlands),
      };
      foreach (var site in sites)
        if (site.Refusal != null)
          lines.Add(site.Name + ": " + site.Refusal + ", left alone (BetterWorlds' own transpiler takes it instead)");
      var take = sites.Where(s => s.Refusal == null).ToList();
      if (take.Count == 0)
      {
        lines.Add(what + ": no call site has the shape expected, nothing claimed");
        return lines;
      }
      if (!enabled)
      {
        lines.Add(what + ": " + take.Count + " call site(s) could be claimed, but the switch '" + SwitchName + "' is off");
        return lines;
      }

      var type = new TypeDefinition("", HookType, TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit | TypeAttributes.Class, module.TypeSystem.Object);
      var stretch = new FieldDefinition("Stretch", FieldAttributes.Public | FieldAttributes.Static, module.TypeSystem.Single);
      var asksZ = new FieldDefinition("WeatherAsksZ", FieldAttributes.Public | FieldAttributes.Static, module.TypeSystem.Boolean);
      type.Fields.Add(new FieldDefinition("Version", FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault, module.TypeSystem.Int32) { Constant = HookVersion });
      type.Fields.Add(stretch);
      type.Fields.Add(asksZ);
      var paintHook = Hook(module, "PaintIsDeepnorth", 2, stretch, null, isDeepnorth);
      var ashHook = Hook(module, "WeatherIsAshlands", 2, stretch, null, isAshlands);
      var deepHook = Hook(module, "WeatherIsDeepnorth", 3, stretch, asksZ, isDeepnorth);
      type.Methods.Add(paintHook);
      type.Methods.Add(ashHook);
      type.Methods.Add(deepHook);
      module.Types.Add(type);

      int claimed = 0;
      foreach (var site in take)
      {
        var body = site.Method!.Body;
        if (site.AshCall == null)
        {
          site.DeepCall!.Operand = paintHook;
        }
        else
        {
          LongBranches(body);
          var il = body.GetILProcessor();
          var loadLocal = site.DeepCall!.Previous.Previous;
          var loadY = site.DeepCall.Previous;
          var y = (FieldReference)loadY.Operand;
          il.InsertBefore(site.DeepCall, CloneLoad(loadLocal));
          il.InsertBefore(site.DeepCall, Instruction.Create(OpCodes.Ldfld, new FieldReference("z", y.FieldType, y.DeclaringType)));
          site.DeepCall.Operand = deepHook;
          site.AshCall.Operand = ashHook;
        }
        claimed |= site.Bit;
        lines.Add(site.Name + ": claimed" + (site.AshCall == null ? " (its IsDeepnorth call asks " + HookType + ".PaintIsDeepnorth)" : " (its IsAshlands and IsDeepnorth calls ask " + HookType + ".WeatherIsAshlands and WeatherIsDeepnorth)"));
      }
      type.Fields.Add(new FieldDefinition("Sites", FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault, module.TypeSystem.Int32) { Constant = claimed });
      Claimed = claimed;
      lines.Add(what + ": " + HookType + " added to the game's assembly in memory, " + take.Count + " of " + sites.Length + " call sites claimed; at rest it asks what the game asks");
      return lines;
    }

    private static bool IsRingQuestion(MethodDefinition m, string name) =>
      m.Name == name && m.IsStatic && m.Parameters.Count == 2 && m.Parameters.All(p => p.ParameterType.FullName == "System.Single") && m.ReturnType.FullName == "System.Boolean";

    private static Site Look(ModuleDefinition module, string typeName, string methodName, int bit, MethodDefinition isDeepnorth, MethodDefinition? isAshlands)
    {
      var site = new Site { Name = typeName + "." + methodName, Bit = bit };
      var candidates = module.GetType(typeName)?.Methods.Where(m => m.Name == methodName && m.HasBody).ToList();
      if (candidates == null || candidates.Count != 1)
      {
        site.Refusal = candidates == null ? "the type is not in this game" : candidates.Count + " methods of that name";
        return site;
      }
      site.Method = candidates[0];
      var code = site.Method.Body.Instructions;
      var deep = code.Where(i => Calls(i, isDeepnorth)).ToList();
      var ash = isAshlands == null ? new List<Instruction>() : code.Where(i => Calls(i, isAshlands)).ToList();
      if (deep.Count != 1 || (isAshlands != null && ash.Count != 1))
      {
        site.Refusal = deep.Count + " call(s) of IsDeepnorth" + (isAshlands != null ? " and " + ash.Count + " of IsAshlands" : "") + " where one" + (isAshlands != null ? " of each" : "") + " is expected";
        return site;
      }
      site.DeepCall = deep[0];
      if (isAshlands == null)
        return site;
      site.AshCall = ash[0];
      var loadY = site.DeepCall.Previous;
      var loadLocal = loadY?.Previous;
      bool isY = loadY != null && loadY.OpCode == OpCodes.Ldfld && loadY.Operand is FieldReference f && f.Name == "y" && f.DeclaringType.FullName == "UnityEngine.Vector3";
      if (!isY || loadLocal == null || !IsLoadLocal(loadLocal))
        site.Refusal = "its IsDeepnorth call is not IsDeepnorth(local.x, local.y) as in the game this was written for";
      return site;
    }

    private static bool Calls(Instruction i, MethodDefinition method) =>
      (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) && i.Operand is MethodReference r && r.Name == method.Name && r.Parameters.Count == method.Parameters.Count
      && r.DeclaringType.FullName == method.DeclaringType.FullName && r.Parameters.All(p => p.ParameterType.FullName == "System.Single");

    private static bool IsLoadLocal(Instruction i) =>
      i.OpCode == OpCodes.Ldloc_0 || i.OpCode == OpCodes.Ldloc_1 || i.OpCode == OpCodes.Ldloc_2 || i.OpCode == OpCodes.Ldloc_3 || i.OpCode == OpCodes.Ldloc_S || i.OpCode == OpCodes.Ldloc;

    private static Instruction CloneLoad(Instruction i) =>
      i.Operand is VariableDefinition v ? Instruction.Create(i.OpCode, v) : Instruction.Create(i.OpCode);

    private static MethodDefinition Hook(ModuleDefinition module, string name, int arguments, FieldDefinition stretch, FieldDefinition? asksZ, MethodDefinition question)
    {
      var method = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Boolean);
      method.Parameters.Add(new ParameterDefinition("x", ParameterAttributes.None, module.TypeSystem.Single));
      if (arguments == 3)
        method.Parameters.Add(new ParameterDefinition("y", ParameterAttributes.None, module.TypeSystem.Single));
      method.Parameters.Add(new ParameterDefinition("z", ParameterAttributes.None, module.TypeSystem.Single));
      var body = method.Body;
      body.InitLocals = true;
      var s = new VariableDefinition(module.TypeSystem.Single);
      body.Variables.Add(s);
      var il = body.GetILProcessor();
      var loadZ = arguments == 3 ? OpCodes.Ldarg_2 : OpCodes.Ldarg_1;
      var plain = il.Create(OpCodes.Ldarg_0);
      il.Emit(OpCodes.Ldsfld, stretch);
      il.Emit(OpCodes.Stloc, s);
      il.Emit(OpCodes.Ldloc, s);
      il.Emit(OpCodes.Ldc_R4, 0f);
      il.Emit(OpCodes.Ble_Un, plain);
      il.Emit(OpCodes.Ldloc, s);
      il.Emit(OpCodes.Ldc_R4, 1f);
      il.Emit(OpCodes.Beq, plain);
      il.Emit(OpCodes.Ldarg_0);
      il.Emit(OpCodes.Ldloc, s);
      il.Emit(OpCodes.Div);
      il.Emit(loadZ);
      il.Emit(OpCodes.Ldloc, s);
      il.Emit(OpCodes.Div);
      il.Emit(OpCodes.Call, question);
      il.Emit(OpCodes.Ret);
      il.Append(plain);
      if (asksZ == null)
      {
        il.Emit(loadZ);
      }
      else
      {
        var useZ = il.Create(OpCodes.Ldarg_2);
        var call = il.Create(OpCodes.Call, question);
        il.Emit(OpCodes.Ldsfld, asksZ);
        il.Emit(OpCodes.Brtrue, useZ);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Br, call);
        il.Append(useZ);
        il.Append(call);
        il.Emit(OpCodes.Ret);
        return method;
      }
      il.Emit(OpCodes.Call, question);
      il.Emit(OpCodes.Ret);
      return method;
    }

    private static void LongBranches(MethodBody body)
    {
      foreach (var i in body.Instructions)
      {
        if (i.OpCode.OperandType != OperandType.ShortInlineBrTarget)
          continue;
        var code = i.OpCode.Code;
        i.OpCode =
          code == Code.Br_S ? OpCodes.Br : code == Code.Brfalse_S ? OpCodes.Brfalse : code == Code.Brtrue_S ? OpCodes.Brtrue :
          code == Code.Beq_S ? OpCodes.Beq : code == Code.Bge_S ? OpCodes.Bge : code == Code.Bgt_S ? OpCodes.Bgt : code == Code.Ble_S ? OpCodes.Ble : code == Code.Blt_S ? OpCodes.Blt :
          code == Code.Bne_Un_S ? OpCodes.Bne_Un : code == Code.Bge_Un_S ? OpCodes.Bge_Un : code == Code.Bgt_Un_S ? OpCodes.Bgt_Un : code == Code.Ble_Un_S ? OpCodes.Ble_Un :
          code == Code.Blt_Un_S ? OpCodes.Blt_Un : code == Code.Leave_S ? OpCodes.Leave : i.OpCode;
      }
    }

    public static bool SwitchOn(string? cfgText) => CompatShims.SwitchOn(cfgText, SwitchName);
  }
}
