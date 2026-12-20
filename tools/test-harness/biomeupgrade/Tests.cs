// The shared part of the partial class Tests: counters, the check helpers, and the fixtures every slice uses.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;

namespace BuHarness;

internal static partial class Tests
{
  public static int Checks, Failures;
  public static string Work = "";
  public static readonly List<string> NotAssessed = new();

  public static void C(bool ok, string what)
  {
    Checks++;
    if (ok) return;
    Failures++;
    System.Console.WriteLine("FAIL " + what);
  }

  public static void Section(string title) => System.Console.WriteLine("== " + title);

  public static void Skip(string what) { if (!NotAssessed.Contains(what)) NotAssessed.Add(what); }

  public static void Crash(string test, Exception e)
  {
    Checks++;
    Failures++;
    System.Console.WriteLine($"FAIL {test} threw {e.GetType().Name}: {e.Message}");
    try { System.Console.WriteLine(e.StackTrace); }
    catch (Exception)
    {
      foreach (var frame in new System.Diagnostics.StackTrace(e, true).GetFrames())
        System.Console.WriteLine("   at " + frame.GetMethod()?.DeclaringType?.FullName + "." + frame.GetMethod()?.Name);
    }
  }

  /// <summary>A fresh folder of this run's own.</summary>
  public static string Dir(string name)
  {
    var p = Path.Combine(Work, name + "-" + (++dirCounter));
    Directory.CreateDirectory(p);
    return p;
  }
  private static int dirCounter;

  public static bool Throws<T>(Action a) where T : Exception
  {
    try { a(); } catch (T) { return true; } catch (Exception) { return false; }
    return false;
  }

  /// <summary>Bytes allocated by this thread while <paramref name="a"/> runs.</summary>
  public static long Allocated(Action a)
  {
    long before = GC.GetAllocatedBytesForCurrentThread();
    a();
    return GC.GetAllocatedBytesForCurrentThread() - before;
  }
}
