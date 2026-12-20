// Portions derived from Better Continents (patcher/Patcher.cs, MIT, by Wubarrk): BepInEx preloader patcher for BetterWorlds 0.12.0.
// Lives in BepInEx/patchers/BetterWorlds.Compat.dll.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using Mono.Cecil;

namespace BetterWorlds.Compat
{
  public static class CompatPatcher
  {
    public static IEnumerable<string> TargetDLLs =>
      (claimEnabled || enabled) ? new[] { "SoftReferenceableAssets.dll", "assembly_utils.dll", PoleClaimPatch.GameAssembly + ".dll" } : new[] { "SoftReferenceableAssets.dll", "assembly_utils.dll" };

    private static readonly ManualLogSource Log = Logger.CreateLogSource("BetterWorlds.Compat");
    private static bool enabled = true;
    private static bool claimEnabled = true;
    private static bool failed;
    private static int added;

    public static string Status = "not run";
    public static string ClaimStatus = "not run";

    public static void Initialize()
    {
      try
      {
        var cfg = Path.Combine(Paths.ConfigPath, "com.wubarrk.betterworlds.cfg");
        string? text = File.Exists(cfg) ? File.ReadAllText(cfg) : null;
        enabled = CompatShims.SwitchOn(text);
        if (!enabled) Log.LogInfo("BetterWorlds: '" + CompatShims.SwitchName + "' is off: the game's assemblies stay as they are.");
        claimEnabled = PoleClaimPatch.SwitchOn(text);
        if (!claimEnabled)
        {
          ClaimStatus = "off";
          Log.LogInfo("BetterWorlds: '" + PoleClaimPatch.SwitchName + "' is off: the game's own assembly is not touched, and BetterWorlds claims the snow paint's and the weather's ring questions with Harmony instead.");
        }
      }
      catch (Exception e)
      {
        enabled = true;
        claimEnabled = true;
        Log.LogWarning("BetterWorlds: could not read the patcher's switches (" + e.GetType().Name + ": " + e.Message + "); they stay on.");
      }
    }

    public static void Patch(AssemblyDefinition assembly)
    {
      if (assembly.Name.Name == PoleClaimPatch.GameAssembly)
      {
        try
        {
          Log.LogInfo("BetterWorlds: " + CompatShims.HeightmapBiomeWeights(assembly, enabled));
        }
        catch (Exception e)
        {
          Log.LogWarning("BetterWorlds: Heightmap.s_tempBiomeWeights compat patch failed (" + e.GetType().Name + ": " + e.Message + ").");
        }
        try
        {
          foreach (var line in PoleClaimPatch.Apply(assembly, claimEnabled))
            Log.LogInfo("BetterWorlds: " + line);
          int n = (PoleClaimPatch.Claimed & 1) + ((PoleClaimPatch.Claimed >> 1) & 1) + ((PoleClaimPatch.Claimed >> 2) & 1);
          ClaimStatus = !claimEnabled ? "off" : n > 0 ? "claimed " + n + " of 3" : "nothing claimed";
        }
        catch (Exception e)
        {
          ClaimStatus = "failed: " + e.GetType().Name + ": " + e.Message;
          Log.LogWarning("BetterWorlds: the early claim on the pole fixes failed (" + e.GetType().Name + ": " + e.Message + "); BetterWorlds claims them with Harmony instead.");
        }
        return;
      }
      if (failed) return;
      try
      {
        foreach (var line in CompatShims.Apply(assembly, enabled))
        {
          Log.LogInfo("BetterWorlds: " + line);
          if (line.Contains(" added")) added++;
        }
        Status = !enabled ? "off" : added > 0 ? "added " + added : "not needed";
      }
      catch (Exception e)
      {
        failed = true;
        Status = "failed: " + e.GetType().Name + ": " + e.Message;
        Log.LogWarning("BetterWorlds: the compatibility shims for Valheim 1.0.30 failed (" + e.GetType().Name + ": " + e.Message + "); nothing was added.");
      }
    }

    public static void Finish()
    {
      if (!enabled || failed || added == 0) return;
      try
      {
        foreach (var path in Directory.GetFiles(Paths.PluginPath, "*.dll", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
          ModuleDefinition? module = null;
          try { module = ModuleDefinition.ReadModule(path); } catch (Exception) { continue; }
          using (module)
          {
            var users = new HashSet<string>();
            int sites = 0;
            foreach (var type in module.GetTypes())
              foreach (var method in type.Methods)
              {
                if (!method.HasBody) continue;
                bool uses = false;
                foreach (var ins in method.Body.Instructions)
                  if (ins.Operand is MethodReference r && r.DeclaringType != null && !(r.DeclaringType is ArrayType)
                      && ((r.Name == "get_Name" && r.DeclaringType.Name == "SoftReference`1") || (r.Name == "SetValue" && r.DeclaringType.Name == "BinarySearchDictionary`2")))
                  {
                    sites++; uses = true;
                  }
                if (uses) users.Add(type.FullName + "::" + method.Name);
              }
            if (sites > 0)
              Log.LogInfo("BetterWorlds: " + module.Assembly.Name.Name + " " + module.Assembly.Name.Version + " (" + Path.GetFileName(Path.GetDirectoryName(path)) + ") calls the removed members at "
                          + sites + " call site(s) in " + users.Count + " method(s): the shims make them run on Valheim 1.0.30+.");
          }
        }
      }
      catch (Exception e)
      {
        Log.LogWarning("BetterWorlds: could not list the mods that use the shims (" + e.GetType().Name + ": " + e.Message + "); the shims themselves are in.");
      }
    }
  }
}
