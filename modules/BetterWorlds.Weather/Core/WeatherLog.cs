using System;
using UnityEngine;

namespace BetterWorlds.Weather.Core
{
    /// <summary>
    /// Where the weather module's log lines go. The game's log in the game; the offline tests replace the three sinks (the engine's logger is a native call
    /// that a test process does not have). A sink that throws is swallowed: logging must never break the weather.
    /// </summary>
    public static class WeatherLog
    {
        public static Action<string> InfoSink = m => Debug.Log(m);
        public static Action<string> WarnSink = m => Debug.LogWarning(m);
        public static Action<string> ErrorSink = m => Debug.LogError(m);

        public static void Info(string message) { try { InfoSink(message); } catch (Exception) { /* never break the weather for a log line */ } }
        public static void Warn(string message) { try { WarnSink(message); } catch (Exception) { } }
        public static void Error(string message) { try { ErrorSink(message); } catch (Exception) { } }
    }
}
