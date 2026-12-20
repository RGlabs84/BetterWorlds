using System;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Lakes
{
    /// <summary>The module's log lines, all prefixed [BetterLakes]. Never throws, never logs from a worldgen worker thread (callers keep that rule; BepInEx's logger is thread-safe, but a hot path must not allocate).</summary>
    internal static class Log
    {
        public static void Info(string text) { try { BetterWorldsDirector.Log?.LogInfo("[BetterLakes] " + text); } catch (Exception) { /* logging must never fail */ } }
        public static void Warn(string text) { try { BetterWorldsDirector.Log?.LogWarning("[BetterLakes] " + text); } catch (Exception) { /* logging must never fail */ } }
        public static void Error(string text) { try { BetterWorldsDirector.Log?.LogError("[BetterLakes] " + text); } catch (Exception) { /* logging must never fail */ } }
    }
}
