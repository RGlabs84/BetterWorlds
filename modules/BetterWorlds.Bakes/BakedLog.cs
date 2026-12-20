// Derived from Better Continents 10 (LGPL-2.1): the logging calls of the ported files (BetterContinents.Log / LogWarning / LogError) land here.

using System;
using BepInEx.Logging;

namespace BetterWorlds.Bakes;

// The module's one place to write to the BepInEx log. Before the plugin exists (the offline suite, a static constructor that runs first) a message
// goes to Hook when one is set, else is dropped, never thrown at the caller.
internal static class BakedLog
{
  internal static ManualLogSource? Source;
  // The offline suite sets this to see what was logged and to keep the engine's native logger out of it.
  internal static Action<LogLevel, string>? Hook;

  internal static void Info(string message) => Write(LogLevel.Info, message);
  internal static void Warn(string message) => Write(LogLevel.Warning, message);
  internal static void Error(string message) => Write(LogLevel.Error, message);

  private static void Write(LogLevel level, string message)
  {
    try
    {
      var hook = Hook;
      if (hook != null)
      {
        hook(level, message);
        return;
      }
      Source?.Log(level, message);
    }
    catch (Exception)
    {
      // Logging must never be the thing that fails.
    }
  }
}
