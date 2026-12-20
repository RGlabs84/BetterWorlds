// Written for BetterWorlds (BAKE-DESIGN 3.5, contract section 7).

using System;
using System.Collections.Generic;

namespace BetterWorlds.Bakes;

// "Log once": a failure on a path that runs thousands of times (a terrain builder's thread, a game patch) is said the first time and then kept quiet,
// so the log is not drowned and a worker is not slowed by logging. Safe on any thread.
internal static class BakedLatch
{
  private static readonly HashSet<string> Said = [];

  /// <summary>Logs <paramref name="what"/> and the exception the first time <paramref name="what"/> is reported (until <see cref="Reset"/>).</summary>
  internal static void Report(string what, Exception e)
  {
    lock (Said)
    {
      if (!Said.Add(what))
        return;
    }
    BakedLog.Error($"baked placements: {what}: {e}");
  }

  /// <summary>How many different failures have been said (for the offline tests).</summary>
  internal static int Count
  {
    get
    {
      lock (Said)
        return Said.Count;
    }
  }

  /// <summary>A new session may say them again.</summary>
  internal static void Reset()
  {
    lock (Said)
      Said.Clear();
  }
}
