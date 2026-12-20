// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4); adapted for BetterWorlds.Bakes.
//
// Offline checks of the Bakes plugin. Every static method named *Test of the partial class Tests runs (in the order of their names), so each
// slice that works on the layer adds a Tests.<Slice>.cs of its own and nothing here changes. A test checks with C(ok, what), opens a
// section with Section(title), and may throw: the exception is a failure of that test, and the rest still run.
//
//   dotnet run -c Release                 every test
//   dotnet run -c Release -- Valtima      the tests whose names contain "Valtima" (not case sensitive)
//
// It loads the plugin's and the Director's built DLLs (bin/Release/net4.8) and reads the game's assemblies from libs-Tools, so build the plugin first
// (run.sh does). Nothing here patches the game; real Harmony application is a separate process (run.sh --apply).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using UnityEngine;

namespace BakesHarness;

// Unity's Debug.Log ends in a native call; keep the game's log here instead. Lines are kept as "[Log] text".
internal sealed class LogHandler : ILogHandler
{
  public static readonly List<string> Lines = [];

  public void LogFormat(LogType logType, UnityEngine.Object context, string format, params object[] args)
  {
    lock (Lines)
      Lines.Add($"[{logType}] " + (args == null || args.Length == 0 ? format : string.Format(format, args)));
  }

  public void LogException(Exception exception, UnityEngine.Object context)
  {
    lock (Lines)
      Lines.Add("[Exception] " + exception.GetType().Name + ": " + exception.Message);
  }

  // The lines logged while an action ran.
  public static List<string> During(Action action)
  {
    int start;
    lock (Lines)
      start = Lines.Count;
    action();
    lock (Lines)
      return [.. Lines.Skip(start)];
  }
}

internal static class Program
{
  private static int Main(string[] args)
  {
    // The plugin's DLLs ask for BepInEx's HarmonyX 0Harmony (2.9), which cannot start on .NET 8; Lib.Harmony has the same name and the
    // API they touch here. The game's and BepInEx's assemblies resolve from libs-Tools, read only.
    var libs = FindLibsTools();
    if (libs == null)
    {
      System.Console.Error.WriteLine("Harness: libs-Tools (the game's and BepInEx's assemblies) is neither beside the repo the harness was built from nor above it: set BW_LIBS_TOOLS to it.");
      return 2;
    }
    var dirs = new[] { AppContext.BaseDirectory, Path.Combine(libs, "1.0", "client"), libs, Path.Combine(libs, "BepInEx", "core"), Path.Combine(libs, "1.0", "server") };
    AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
      // The game's Steam wrapper is the file steamworks.net.dll and the assembly com.rlabrecque.steamworks.net.
      var file = name.Name == "com.rlabrecque.steamworks.net" ? "steamworks.net" : name.Name;
      foreach (var dir in dirs)
      {
        var path = Path.Combine(dir, file + ".dll");
        if (File.Exists(path))
          return context.LoadFromAssemblyPath(Path.GetFullPath(path));
      }
      return null;
    };
    return RunAll(args);
  }

  // libs-Tools: BW_LIBS_TOOLS, else the one beside the repo the harness was built from (Harness.csproj writes it into the assembly), else the first
  // folder above the harness that holds one; null when none is there.
  private static string FindLibsTools()
  {
    var named = Environment.GetEnvironmentVariable("BW_LIBS_TOOLS");
    if (!string.IsNullOrEmpty(named))
      return Directory.Exists(named) ? named : null;
    var built = BuildPath("LibsTools");
    if (built != null && Directory.Exists(built))
      return built;
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
    {
      var candidate = Path.Combine(dir.FullName, "libs-Tools");
      if (Directory.Exists(candidate))
        return candidate;
    }
    return null;
  }

  // A folder Harness.csproj wrote into the assembly when it was built ("RepoDir", "LibsTools"), or null.
  public static string BuildPath(string key)
    => typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;

  // Not inlined, so nothing of the plugin is resolved before the handler above is in place.
  [MethodImpl(MethodImplOptions.NoInlining)]
  private static int RunAll(string[] args)
  {
    UnityEngine.Debug.unityLogger.logHandler = new LogHandler();
    // The plugin's own log goes to the suite, not to BepInEx (which is not running).
    BetterWorlds.Bakes.BakedLog.Hook = (level, message) =>
    {
      lock (LogHandler.Lines)
        LogHandler.Lines.Add($"[{level}] {message}");
    };
    var filter = args.Length > 0 ? args[0] : null;
    var tests = typeof(Tests).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
      .Where(m => m.Name.EndsWith("Test", StringComparison.Ordinal) && m.GetParameters().Length == 0 && m.ReturnType == typeof(void))
      .Where(m => filter == null || m.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
      .OrderBy(m => m.Name, StringComparer.Ordinal)
      .ToList();
    Tests.Work = Path.Combine(Path.GetTempPath(), "bw-bakes-harness-" + Environment.ProcessId);
    Directory.CreateDirectory(Tests.Work);
    var started = System.Diagnostics.Stopwatch.StartNew();
    try
    {
      foreach (var test in tests)
      {
        var before = Tests.Failures;
        var at = started.ElapsedMilliseconds;
        try
        {
          test.Invoke(null, null);
        }
        catch (TargetInvocationException e)
        {
          Tests.Crash(test.Name, e.InnerException ?? e);
        }
        System.Console.WriteLine($"-- {test.Name}: {(Tests.Failures == before ? "ok" : "FAILED")} ({started.ElapsedMilliseconds - at} ms)");
      }
    }
    finally
    {
      try
      {
        Directory.Delete(Tests.Work, true);
      }
      catch (IOException)
      {
      }
    }
    System.Console.WriteLine($"bakes-harness: {Tests.Checks - Tests.Failures}/{Tests.Checks} checks passed in {tests.Count} tests");
    return Tests.Failures == 0 ? 0 : 1;
  }
}
