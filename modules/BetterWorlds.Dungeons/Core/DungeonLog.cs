// New for BetterWorlds: the module's one place to write to the BepInEx log (the pattern of BakedLog). Before the plugin exists a message goes to Hook when one is set,
// else is dropped, never thrown at the caller.

using System;
using System.Collections.Generic;
using BepInEx.Logging;

namespace BetterWorlds.Dungeons;

internal static class DungeonLog
{
    internal static ManualLogSource? Source;
    // The offline suite sets this to see what was logged.
    internal static Action<LogLevel, string>? Hook;

    private static readonly HashSet<string> Once = new HashSet<string>(StringComparer.Ordinal);

    internal static void Info(string message) => Write(LogLevel.Info, message);
    internal static void Warn(string message) => Write(LogLevel.Warning, message);
    internal static void Error(string message) => Write(LogLevel.Error, message);

    /// <summary>Logs a message once per session (a handler that keeps failing must not flood the log).</summary>
    internal static void WarnOnce(string key, string message)
    {
        bool first;
        lock (Once) first = Once.Add(key);
        if (first) Write(LogLevel.Warning, message);
    }

    /// <summary>Like <see cref="WarnOnce"/>, at Info level.</summary>
    internal static void InfoOnce(string key, string message)
    {
        bool first;
        lock (Once) first = Once.Add(key);
        if (first) Write(LogLevel.Info, message);
    }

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
            Source?.Log(level, "[BetterDungeons] " + message);
        }
        catch (Exception)
        {
            // Logging must never be the thing that fails.
        }
    }
}
