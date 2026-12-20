using System;
using HarmonyLib;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Where a console command's lines go: the console that asked, the log (optional), and, when a server runs the command for an admin who typed it on their client (the game's remote command, or a
/// command's own "send it to the server"), that admin's console too (<c>ZNet.RemotePrint</c>). The remote caller is known only while the server runs the command
/// (<see cref="ConsoleRouteCallerPatch"/>), so <see cref="Output"/> takes it when the command starts and a line said later (a job's report) still reaches the admin.
/// </summary>
internal static class ConsoleRoute
{
    /// <summary>The admin a server runs a remote console command for, while <c>ZNet.InternalCommand</c> runs; null otherwise.</summary>
    internal static ZRpc? RemoteCaller;

    /// <summary>
    /// One output for several sinks: every line goes to each sink that is there, and a sink that throws (a console that closed, an admin who left) never keeps the line from the others. Pure, for the
    /// offline tests.
    /// </summary>
    internal static Action<string> Route(Action<string>? console, Action<string>? log, Action<string>? remote)
    {
        return line =>
        {
            line ??= "";
            if (console != null)
            {
                try { console(line); }
                catch (Exception) { /* the console that asked is gone */ }
            }
            if (log != null)
            {
                try { log(line); }
                catch (Exception) { /* no log */ }
            }
            if (remote != null)
            {
                try { remote(line); }
                catch (Exception) { /* the admin left */ }
            }
        };
    }

    /// <summary>The output of a command that runs now: <paramref name="console"/>, the log under <paramref name="logTag"/> (null: not logged) and the remote admin it runs for, if any.</summary>
    internal static Action<string> Output(Terminal? console, string? logTag)
    {
        ZRpc? caller = RemoteCaller;
        return Route(
            console == null ? null : line => console.AddString(line),
            logTag == null ? null : line => BetterWorldsDirector.Log?.LogInfo(logTag + " " + line),
            caller == null ? null : line => ZNet.instance?.RemotePrint(caller, line));
    }

    /// <summary>
    /// Whether a <c>bc_*</c> alias may take <paramref name="name"/>: nobody holds it in the game's console table, or the holder is our own earlier registration (<paramref name="ours"/>), so another
    /// mod's command of that name is never replaced. A table that cannot be read counts as free (the offline tests).
    /// </summary>
    internal static bool NameFree(string name, object? ours)
    {
        object? holder = null;
        try
        {
            if (AccessTools.Field(typeof(Terminal), "commands")?.GetValue(null) is System.Collections.IDictionary table && table.Contains(name)) holder = table[name];
        }
        catch (Exception)
        {
            // unknown: treat as free
        }
        return holder == null || ReferenceEquals(holder, ours);
    }

    /// <summary>Everything after the command's name, so a path with spaces needs no quotes.</summary>
    internal static string Rest(Terminal.ConsoleEventArgs args, string name)
    {
        string line = args.FullLine ?? "";
        if (line.Length >= name.Length && line.StartsWith(name, StringComparison.OrdinalIgnoreCase)) return line.Substring(name.Length).Trim();
        string[] words = args.Args ?? new string[0];
        return words.Length > 1 ? string.Join(" ", words, 1, words.Length - 1).Trim() : "";
    }

    /// <summary>
    /// The command line a client sends its server (<c>ZNet.RemoteCommand</c>): the server runs it as if typed there and the answer comes back through <see cref="RemoteCaller"/>. False when this machine
    /// is the server or not connected (run it here).
    /// </summary>
    internal static bool SendToServer(string commandLine)
    {
        ZNet? net = ZNet.instance;
        if (net == null || net.IsServer()) return false;
        net.RemoteCommand(commandLine);
        return true;
    }
}

/// <summary>Remembers who sent a remote console command while the server runs it (<see cref="ConsoleRoute.RemoteCaller"/>).</summary>
[HarmonyPatch(typeof(ZNet), "InternalCommand")]
internal static class ConsoleRouteCallerPatch
{
    private static void Prefix(ZRpc rpc) => ConsoleRoute.RemoteCaller = rpc;
    private static void Finalizer() => ConsoleRoute.RemoteCaller = null;
}
