// Runs the OLD Director (git HEAD) over a profile folder that holds a BiomeUpgrade state file. Prints one line per check and a result line; exit 1 on any failure.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using BepInEx.Configuration;
using BetterWorlds.Director.Core;

internal static class Program
{
  private static int checks, failures;
  private static void C(bool ok, string what) { checks++; if (!ok) { failures++; System.Console.WriteLine("FAIL " + what); } }

  private static int Main()
  {
    var libs = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "LibsTools").Value;
    var dirs = new[] { AppContext.BaseDirectory, Path.Combine(libs, "1.0", "client"), libs, Path.Combine(libs, "BepInEx", "core") };
    AssemblyLoadContext.Default.Resolving += (ctx, name) =>
    {
      foreach (var d in dirs) { var p = Path.Combine(d, name.Name + ".dll"); if (File.Exists(p)) return ctx.LoadFromAssemblyPath(Path.GetFullPath(p)); }
      return null;
    };
    return Run();
  }

  [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
  private static int Run()
  {
    UnityEngine.Debug.unityLogger.logHandler = new Quiet();
    var work = Path.Combine(Path.GetTempPath(), "bw-old-director-" + Environment.ProcessId);
    Directory.CreateDirectory(work);
    try
    {
      typeof(BepInEx.Paths).GetMethod("SetExecutablePath", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
        .Invoke(null, new object[] { Path.Combine(work, "valheim.x86_64"), Path.Combine(work, "BepInEx"), null, null });
      Directory.CreateDirectory(BepInEx.Paths.ConfigPath);
      WorldConfigStore.Initialize(new ConfigFile(Path.Combine(BepInEx.Paths.ConfigPath, "old.cfg"), true));
      System.Console.WriteLine("old Director version: " + BetterWorldsDirector.Version);
      C(BetterWorldsDirector.Version == "0.11.3", "this is the 0.11.3 code of the last commit (" + BetterWorldsDirector.Version + ")");
      WorldConfigStore.RemoteProbe = () => false;
      WorldConfigStore.LegacyClassifier = w => null;
      WorldConfigStore.HasSaveDbProbe = w => true;
      var world = new World { m_name = "OldBw", m_seedName = "seed", m_uid = 777, m_seed = 5 };   // (not World(name, seed): that calls a Unity method)
      string dir = Path.Combine(WorldConfigStore.GlobalDir, "worlds", WorldConfigStore.BuildKey(world));
      Directory.CreateDirectory(dir);
      File.WriteAllText(Path.Combine(dir, "bw_world.json"), "{\"FormatVersion\":1,\"WorldName\":\"OldBw\",\"Uid\":777,\"Origin\":\"new\",\"Isolated\":false,\"DesignMode\":false,\"BcLegacy\":false}");
      File.WriteAllText(Path.Combine(dir, "lands.json"), "{}");
      string state = "{\"schema\":1,\"mode\":\"Upgraded\",\"biome\":\"wastes\",\"holeZones\":[1,2]}";
      string statePath = Path.Combine(dir, "biomeupgrade_state.json");
      File.WriteAllText(statePath, state);
      File.WriteAllText(statePath + ".bak", state);
      File.WriteAllText(Path.Combine(WorldConfigStore.GlobalDir, "lands.json"), "{\"global\":true}");
      File.WriteAllText(Path.Combine(WorldConfigStore.GlobalDir, "biomeupgrade_state.json"), "{\"schema\":1,\"mode\":\"Native\"}");

      WorldConfigStore.BeginWorld(world);
      WorldConfigStore.CommitWorld(world);
      C(File.ReadAllText(statePath) == state && File.ReadAllText(statePath + ".bak") == state, "BeginWorld leaves the state file and its .bak untouched");
      C(!WorldConfigStore.IsSynced("biomeupgrade_state.json"), "the old store does not sync it (a client of an old server never sees it)");
      C(!WorldConfigStore.IsCanonicalTemplate("biomeupgrade_state.json"), "it is not a canonical template");
      C(WorldConfigStore.ReadText("lands.json") == "{}", "the world's own files still read as before");
      WorldConfigStore.AdoptGlobalTemplatesIntoWorld();
      C(File.ReadAllText(statePath) == state, "'Adopt global templates' does not copy the global state file over it");
      WorldConfigStore.ResetWorldToVanilla();
      C(File.Exists(statePath) && File.ReadAllText(statePath) == state, "'Reset world to vanilla' does not move it");
      C(Directory.GetDirectories(dir, "_reset_backup_*").All(d => !File.Exists(Path.Combine(d, "biomeupgrade_state.json"))), "and the reset backup folder holds no copy of it");
      WorldConfigStore.EndWorld();
      WorldConfigStore.BeginWorld(world);
      C(File.ReadAllText(statePath) == state, "a second BeginWorld (the next start) leaves it too");
    }
    catch (Exception e) { checks++; failures++; System.Console.WriteLine("FAIL threw " + e.GetType().Name + ": " + e.Message); System.Console.WriteLine(e.ToString()); }
    finally { try { Directory.Delete(work, true); } catch (IOException) { } }
    System.Console.WriteLine($"old-director-check: {checks - failures} pass of {checks} checks, {failures} failed");
    return failures == 0 ? 0 : 1;
  }
}

internal sealed class Quiet : UnityEngine.ILogHandler
{
  public void LogFormat(UnityEngine.LogType logType, UnityEngine.Object context, string format, params object[] args) { }
  public void LogException(Exception exception, UnityEngine.Object context) { }
}
