using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// Where the pure map code says things. It writes to nothing until the Maps module (or a test) sets the sinks, so the code under it can be compiled and run without the game.
/// Safe from any thread (a tile that cannot be decoded is reported from a terrain worker).
/// </summary>
public static class MapLog
{
    public static Action<string>? InfoSink;
    public static Action<string>? WarnSink;
    public static Action<string>? ErrorSink;

    private static readonly ConcurrentDictionary<string, byte> Once = new();

    internal static void Info(string text) { try { InfoSink?.Invoke(text); } catch (Exception) { /* a logger must never break a map read */ } }
    internal static void Warn(string text) { try { WarnSink?.Invoke(text); } catch (Exception) { } }
    internal static void Error(string text) { try { ErrorSink?.Invoke(text); } catch (Exception) { } }

    /// <summary>Says an error once per key (until <see cref="ForgetOnce"/>); used where a worker thread could repeat the same line millions of times.</summary>
    internal static void ErrorOnce(string key, string text)
    {
        if (Once.TryAdd(key, 0)) Error(text);
    }

    /// <summary>Says a warning once per key (until <see cref="ForgetOnce"/>).</summary>
    internal static void WarnOnce(string key, string text)
    {
        if (Once.TryAdd(key, 0)) Warn(text);
    }

    /// <summary>Forgets what was said once (a new world).</summary>
    public static void ForgetOnce() => Once.Clear();
}

/// <summary>
/// A world map this machine could not decode (a picture over this machine's [Maps] Max Map Size, Compact Maps = Off over 8192 px, not enough memory, a damaged file).
/// On a host, a single-player game or a dedicated server the map is left out (the terrain stays the game's own there): that is logged as an ERROR once and kept for the Utilities status
/// (<see cref="StatusLines"/>). On a client of somebody else's server it must NOT be left out, because the server may have decoded the same file and be generating the world with it: the join
/// is refused with the file's name and the cause (<see cref="TakeRefusal"/>, taken by the Director's per-frame pump, which runs the same rejection as a missing world file). Safe from any thread.
/// </summary>
public static class MapDecodeFailure
{
    /// <summary>True on a client of somebody else's server. Set by the game side; null (offline tests) means a host.</summary>
    public static Func<bool>? IsRemoteClient;

    private static readonly object Gate = new object();
    private static readonly Dictionary<string, string> Failed = new Dictionary<string, string>();
    private static readonly List<string> Order = new List<string>();
    private static string? refusal;

    /// <summary>
    /// A map could not be decoded here. <paramref name="problem"/> is the loader's words ("heightmap.png: it is 16384 x 16384 px, and the largest map this machine reads is 8192 ..."), <paramref name="consequence"/> what
    /// a host does without it ("Terrain keeps its vanilla heights."). <paramref name="alreadyLogged"/> when the caller has logged the failure as an error itself.
    /// </summary>
    public static void Report(string file, string problem, string consequence, bool alreadyLogged = false)
    {
        string detail = Detail(file, problem);
        bool client = false;
        try { client = IsRemoteClient?.Invoke() == true; } catch (Exception) { }
        if (client)
        {
            string hint = Hint(problem);
            string message = Truncate($"BetterWorlds: the world file '{file}' from the server could not be loaded on your machine: {detail}.{(hint.Length > 0 ? " " + hint : "")} Without it your world would differ from the server's.", 420);
            lock (Gate)
                refusal ??= message;
            return;
        }
        string line = $"{file}: NOT LOADED: {detail}. {consequence}";
        lock (Gate)
        {
            if (!Failed.ContainsKey(file)) Order.Add(file);
            Failed[file] = line;
        }
        if (!alreadyLogged) MapLog.Error($"[Maps] {line}");
    }

    /// <summary>The map loaded (or is gone): forgets an earlier failure of it (a reload).</summary>
    public static void Resolve(string file)
    {
        lock (Gate)
            if (Failed.Remove(file)) Order.Remove(file);
    }

    /// <summary>Forgets everything (a new world, an unload).</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            Failed.Clear();
            Order.Clear();
            refusal = null;
        }
    }

    /// <summary>The join refusal a client owes (null when there is none); taken once.</summary>
    public static string? TakeRefusal()
    {
        lock (Gate)
        {
            string? m = refusal;
            refusal = null;
            return m;
        }
    }

    /// <summary>The lines of the Utilities status for the maps this host could not load (empty when all loaded).</summary>
    public static IReadOnlyList<string> StatusLines
    {
        get
        {
            lock (Gate)
            {
                var lines = new List<string>(Order.Count);
                foreach (string file in Order) lines.Add(Failed[file]);
                return lines;
            }
        }
    }

    /// <summary>Whether a failure comes from this machine's settings or memory (so another machine may read the same file) rather than from the file.</summary>
    public static bool IsMachineDependent(string problem)
        => problem.Contains("Max Map Size") || problem.Contains("Compact Maps") || problem.Contains("not enough memory");

    /// <summary>What to do about it, for the failures this machine's settings cause ("" for the rest).</summary>
    public static string Hint(string problem)
    {
        if (problem.Contains("Max Map Size")) return "Raise [Maps] Max Map Size in the BepInEx config (up to 16384), or turn [Maps] Compact Maps on.";
        if (problem.Contains("Compact Maps")) return "Set [Maps] Compact Maps to Auto or On in the BepInEx config.";
        if (problem.Contains("not enough memory")) return "Turn [Maps] Compact Maps on, close other programs and join again.";
        return "";
    }

    // "heightmap.png: it is 20000 x 20000 px ... ." -> "it is 20000 x 20000 px ..." (the file is named by the caller; one line)
    private static string Detail(string file, string problem)
    {
        string text = (problem ?? "").Trim();
        if (text.StartsWith(file + ":", StringComparison.OrdinalIgnoreCase)) text = text.Substring(file.Length + 1).Trim();
        int scale = text.IndexOf(" Scale it down", StringComparison.Ordinal);      // (advice for whoever made the map, not for a player who joins)
        if (scale > 0) text = text.Substring(0, scale);
        var sb = new StringBuilder(text.Length);
        foreach (char c in text) sb.Append(char.IsControl(c) ? ' ' : c);
        return sb.ToString().TrimEnd().TrimEnd('.');
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text.Substring(0, max - 3) + "...";
}
