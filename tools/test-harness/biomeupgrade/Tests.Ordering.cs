// TASK 2 (ordering): BetterWorlds' GetBiome postfixes (Lands VeryHigh, Mountains High, Oceans Low) against Expand World Data's prefix and BiomeUpgrade's Priority.Last relabel postfix. The
// priorities are READ from the real patch classes; the order is then produced by real Harmony on a stand-in method, so a changed priority fails here.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace BuHarness;

internal static class OrderGen
{
  public static readonly List<string> Log = new();
  public static Heightmap.Biome GetBiome(float x, float z) { Log.Add("original"); return Heightmap.Biome.Meadows; }
}

internal static class OrderPatches
{
  public static bool EwdPrefix(ref Heightmap.Biome __result) { OrderGen.Log.Add("ewd-prefix"); __result = Heightmap.Biome.Plains; return false; }   // EWD: a prefix that answers and skips the original
  public static void Lands(ref Heightmap.Biome __result) { OrderGen.Log.Add("lands:" + __result); __result = Heightmap.Biome.Swamp; }
  public static void Mountains(ref Heightmap.Biome __result) { OrderGen.Log.Add("mountains:" + __result); }
  public static void Oceans(ref Heightmap.Biome __result) { OrderGen.Log.Add("oceans:" + __result); }
  public static void Upgrade(float x, float z, ref Heightmap.Biome __result) { OrderGen.Log.Add("biomeupgrade:" + __result); __result = (Heightmap.Biome)1024; }
}

internal static partial class Tests
{
  private sealed record GetBiomePatch(string Module, Type Type, MethodInfo Method, string Kind, int Priority);

  // Every Harmony patch of the four worldgen assemblies that targets WorldGenerator.GetBiome(float, float, float, bool).
  private static List<GetBiomePatch> FindGetBiomePatches()
  {
    var found = new List<GetBiomePatch>();
    var asms = new[] { typeof(BetterWorlds.Director.Core.WorldConfigStore).Assembly, typeof(BetterWorlds.Lands.Core.LandsEwd).Assembly,
                       Assembly.Load("BetterWorlds.Mountains"), typeof(BetterWorlds.Oceans.Patches.HeatMapPatch).Assembly };
    foreach (var asm in asms)
    {
      Type[] types;
      try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
      foreach (var t in types)
      {
        var classInfo = t.GetCustomAttributes<HarmonyPatch>(false).Select(a => a.info).ToList();
        foreach (var m in t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
        {
          string kind = m.Name == "Postfix" ? "postfix" : m.Name == "Prefix" ? "prefix" : m.Name == "Finalizer" ? "finalizer" : m.Name == "Transpiler" ? "transpiler" : null;
          if (kind == null)
          {
            var role = m.GetCustomAttributes().Select(a => a.GetType().Name).FirstOrDefault(n => n == "HarmonyPostfix" || n == "HarmonyPrefix");
            if (role == null) continue;
            kind = role == "HarmonyPostfix" ? "postfix" : "prefix";
          }
          var infos = new List<HarmonyMethod>(classInfo);
          infos.AddRange(m.GetCustomAttributes<HarmonyPatch>(false).Select(a => a.info));
          if (infos.Count == 0) continue;
          var merged = HarmonyMethod.Merge(infos);
          bool targetsGetBiome = merged.declaringType == typeof(WorldGenerator) && merged.methodName == "GetBiome"
                                 && merged.argumentTypes != null && merged.argumentTypes.Length == 4;
          if (!targetsGetBiome) continue;
          var prio = m.GetCustomAttributes<HarmonyPriority>(false).Select(a => a.info.priority).DefaultIfEmpty(-1).First();
          found.Add(new GetBiomePatch(asm.GetName().Name, t, m, kind, prio < 0 ? Priority.Normal : prio));
        }
      }
    }
    return found;
  }

  public static void Ordering_RealPriorityTest()
  {
    Section("ordering: BetterWorlds' GetBiome patches, read from the real classes, run Lands > Mountains > Oceans and all before BiomeUpgrade's Priority.Last");
    var all = FindGetBiomePatches();
    foreach (var p in all) System.Console.WriteLine($"   found {p.Module}: {p.Type.Name}.{p.Method.Name} ({p.Kind}) priority {p.Priority}");
    var post = all.Where(p => p.Kind == "postfix").ToList();
    var lands = post.Where(p => p.Module == "BetterWorlds.Lands").ToList();
    var mountains = post.Where(p => p.Module == "BetterWorlds.Mountains").ToList();
    var oceans = post.Where(p => p.Module == "BetterWorlds.Oceans").ToList();
    C(lands.Count == 1 && mountains.Count == 1 && oceans.Count == 1, $"one GetBiome postfix each in Lands ({lands.Count}), Mountains ({mountains.Count}) and Oceans ({oceans.Count})");
    if (lands.Count != 1 || mountains.Count != 1 || oceans.Count != 1) return;
    C(lands[0].Priority == Priority.VeryHigh && mountains[0].Priority == Priority.High && oceans[0].Priority == Priority.Low, $"Lands VeryHigh ({Priority.VeryHigh}), Mountains High ({Priority.High}), Oceans Low ({Priority.Low}); read: {lands[0].Priority}, {mountains[0].Priority}, {oceans[0].Priority}");
    C(lands[0].Priority > mountains[0].Priority && mountains[0].Priority > oceans[0].Priority, "strictly decreasing: a higher number runs first");
    C(post.All(p => p.Priority > Priority.Last), "every BetterWorlds GetBiome postfix has a priority above Priority.Last (" + Priority.Last + "): BiomeUpgrade's relabel runs after all of them");
    C(all.All(p => p.Method.GetCustomAttributes<HarmonyAfter>().Count() == 0 && p.Method.GetCustomAttributes<HarmonyBefore>().Count() == 0 && p.Type.GetCustomAttributes<HarmonyAfter>().Count() == 0),
      "none of them uses HarmonyAfter / HarmonyBefore on GetBiome (the order is the priority alone)");
    C(all.All(p => p.Kind != "prefix"), "BetterWorlds has no GetBiome PREFIX: Expand World Data's prefix (which answers and skips the original) is never raced");
  }

  public static void Ordering_ExecutionTest()
  {
    Section("ordering: real Harmony on a stand-in: EWD's answer first, then Lands, Mountains, Oceans, and BiomeUpgrade last, whatever order they were applied in");
    var all = FindGetBiomePatches().Where(p => p.Kind == "postfix").ToList();
    int pl = all.First(p => p.Module == "BetterWorlds.Lands").Priority, pm = all.First(p => p.Module == "BetterWorlds.Mountains").Priority, po = all.First(p => p.Module == "BetterWorlds.Oceans").Priority;
    var original = typeof(OrderGen).GetMethod("GetBiome");
    foreach (var order in new[] { new[] { 0, 1, 2, 3, 4 }, new[] { 4, 3, 2, 1, 0 }, new[] { 2, 4, 0, 3, 1 } })
    {
      var h = new Harmony("bw.harness.order." + Guid.NewGuid().ToString("N"));
      var steps = new Action[]
      {
        () => h.Patch(original, prefix: new HarmonyMethod(typeof(OrderPatches), nameof(OrderPatches.EwdPrefix)) { priority = Priority.First }),
        () => h.Patch(original, postfix: new HarmonyMethod(typeof(OrderPatches), nameof(OrderPatches.Lands)) { priority = pl }),
        () => h.Patch(original, postfix: new HarmonyMethod(typeof(OrderPatches), nameof(OrderPatches.Mountains)) { priority = pm }),
        () => h.Patch(original, postfix: new HarmonyMethod(typeof(OrderPatches), nameof(OrderPatches.Oceans)) { priority = po }),
        () => h.Patch(original, postfix: new HarmonyMethod(typeof(OrderPatches), nameof(OrderPatches.Upgrade)) { priority = Priority.Last }),
      };
      foreach (int i in order) steps[i]();
      OrderGen.Log.Clear();
      var result = OrderGen.GetBiome(0, 0);
      h.UnpatchAll(h.Id);
      string log = string.Join(" > ", OrderGen.Log);
      C(log == "ewd-prefix > lands:Plains > mountains:Swamp > oceans:Swamp > biomeupgrade:Swamp", "applied in order " + string.Join("", order) + ": " + log);
      C(result == (Heightmap.Biome)1024, "the last postfix (BiomeUpgrade's) has the final word: " + result);
    }
  }
}
