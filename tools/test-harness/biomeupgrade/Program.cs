// Offline checks of BetterWorlds' BiomeUpgrade host adapter. Every static method named *Test of the partial class Tests runs, in the order of its name (ordinal). A test checks with C(ok, what),
// opens a section with Section(title), and may throw: that is one failure of that test, and the rest still run.
//   run.sh                 every test          run.sh Ordering     the tests whose names contain it
// The result line says how many checks passed of how many; a test that threw counts as a failed check.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace BuHarness;

internal static class Program
{
  private static int Main(string[] args)
  {
    var libs = Environment.GetEnvironmentVariable("BW_LIBS_TOOLS");
    if (string.IsNullOrEmpty(libs))
      libs = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "LibsTools")?.Value;
    if (libs == null || !Directory.Exists(libs))
    {
      System.Console.Error.WriteLine("Harness: libs-Tools not found (set BW_LIBS_TOOLS).");
      return 2;
    }
    var dirs = new[] { AppContext.BaseDirectory, Path.Combine(libs, "1.0", "client"), libs, Path.Combine(libs, "BepInEx", "core"), Path.Combine(libs, "1.0", "server") };
    AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
      var file = name.Name == "com.rlabrecque.steamworks.net" ? "steamworks.net" : name.Name;
      foreach (var dir in dirs)
      {
        var path = Path.Combine(dir, file + ".dll");
        if (File.Exists(path)) return context.LoadFromAssemblyPath(Path.GetFullPath(path));
      }
      return null;
    };
    return RunAll(args);
  }

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static int RunAll(string[] args)
  {
    UnityEngine.Debug.unityLogger.logHandler = new QuietLog();
    var filter = args.Length > 0 ? args[0] : null;
    var tests = typeof(Tests).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
      .Where(m => m.Name.EndsWith("Test", StringComparison.Ordinal) && m.GetParameters().Length == 0 && m.ReturnType == typeof(void))
      .Where(m => filter == null || m.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
      .OrderBy(m => m.Name, StringComparer.Ordinal)
      .ToList();
    Tests.Work = Path.Combine(Path.GetTempPath(), "bw-bu-harness-" + Environment.ProcessId);
    Directory.CreateDirectory(Tests.Work);
    var started = System.Diagnostics.Stopwatch.StartNew();
    try
    {
      foreach (var test in tests)
      {
        var before = Tests.Failures;
        var at = started.ElapsedMilliseconds;
        try { test.Invoke(null, null); }
        catch (TargetInvocationException e) { Tests.Crash(test.Name, e.InnerException ?? e); }
        System.Console.WriteLine($"-- {test.Name}: {(Tests.Failures == before ? "ok" : "FAILED")} ({started.ElapsedMilliseconds - at} ms)");
      }
    }
    finally
    {
      try { Directory.Delete(Tests.Work, true); } catch (IOException) { }
    }
    foreach (var line in Tests.NotAssessed) System.Console.WriteLine("NOT ASSESSED: " + line);
    System.Console.WriteLine($"biomeupgrade-harness: {Tests.Checks - Tests.Failures} pass of {Tests.Checks} checks, {Tests.Failures} failed, {tests.Count} tests, {Tests.NotAssessed.Count} not assessed");
    return Tests.Failures == 0 ? 0 : 1;
  }
}

internal sealed class QuietLog : UnityEngine.ILogHandler
{
  public void LogFormat(UnityEngine.LogType logType, UnityEngine.Object context, string format, params object[] args) { }
  public void LogException(Exception exception, UnityEngine.Object context) { }
}
