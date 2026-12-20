// New for BetterWorlds (design K12).

namespace BetterWorlds.Bakes;

// Whether the plugin has switched itself off because this game build lacks a member it needs (private members move between game versions: the
// tester runs 1.0.20 while the reference decompile is 1.0.17). Inert means: no patch applied, no layer loaded, no world touched, one log line.
public static class BakedInert
{
  private static volatile string? reason;

  /// <summary>Why the plugin is inert; null while it is working.</summary>
  public static string? Reason => reason;

  public static bool IsInert => reason != null;

  internal static void Set(string why)
  {
    if (reason != null)
      return;
    reason = why;
    BakedLog.Error("Baked placements are switched off: this game build lacks " + why + ". Nothing is patched, no layer is loaded, no world is changed. " +
                   "Update Better Worlds (Better Bakes) for this game version.");
  }

  internal static void ResetForTests() => reason = null;
}
