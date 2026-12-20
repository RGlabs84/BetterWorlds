using System;
using System.Collections.Generic;
using HarmonyLib;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// Console commands for the map features (<c>bw_maps</c>, <c>bw_pins</c>, <c>bw_zonesreset</c>). Vanilla builds its command table when the terminal first opens, so a command made before that is made again then
/// (the Director does the same for bw_bcupgrade). An admin-only command is made with <c>onlyServer</c> and <c>remoteCommand</c> (<see cref="Flags"/>): the game itself sends it from an admin's client to the
/// server, where the world's locations and zones are, and the server's answer comes back to that admin (<see cref="ConsoleRoute"/>). (Made with the game's void <c>ConsoleEvent</c> constructor, which does NOT turn
/// <c>onlyAdmin</c> into <c>OnlyServer</c>, a command without <c>onlyServer</c> is valid on a client and runs there; the game forwards a remote command only when it is not valid where it was typed.)
/// </summary>
public static class MapsConsole
{
    private sealed class Entry
    {
        public string Name = "";
        public string Description = "";
        public Action<string[], Action<string>> Run = (_, __) => { };
        public bool OnlyAdmin;
    }

    /// <summary>A word added to another module's command (<see cref="AddWord"/>).</summary>
    private sealed class Word
    {
        public string Command = "";
        public string Name = "";
        public Action<string[], Action<string>> Run = (_, __) => { };
        public bool OnServer;
    }

    private static readonly List<Entry> Entries = new List<Entry>();
    private static readonly List<Word> Words = new List<Word>();
    private static Harmony? harmony;

    /// <summary>
    /// Registers a command. <paramref name="run"/> gets the words after the command name and a function that prints a line to the console. An admin-only command runs on the machine that has the world (single
    /// player, the host, a dedicated server): an admin's client sends it there. A command for everybody (<paramref name="onlyAdmin"/> false) runs where it is typed.
    /// </summary>
    public static void Register(string name, string description, Action<string[], Action<string>> run, bool onlyAdmin = true)
    {
        lock (Entries)
        {
            Entries.RemoveAll(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
            Entries.Add(new Entry { Name = name, Description = description, Run = run, OnlyAdmin = onlyAdmin });
        }
        if (harmony == null)
        {
            try
            {
                harmony = new Harmony("com.wubarrk.betterworlds.maps.console");
                harmony.PatchAll(typeof(InitTerminalPatch));
            }
            catch (Exception ex)
            {
                MapLog.Warn($"[Maps] The console commands will be made without the terminal hook: {ex.Message}");
            }
        }
        MakeCommands();
    }

    /// <summary>
    /// Adds a word to a command registered here (the command's own handler no longer sees it): <c>bw_maps info</c>. A word that must run where the world is (<paramref name="onServer"/>) is sent to the server
    /// when an admin types it on a client, even under a command that runs locally for everybody.
    /// </summary>
    public static void AddWord(string command, string word, Action<string[], Action<string>> run, bool onServer = false)
    {
        lock (Entries)
        {
            Words.RemoveAll(w => string.Equals(w.Command, command, StringComparison.OrdinalIgnoreCase) && string.Equals(w.Name, word, StringComparison.OrdinalIgnoreCase));
            Words.Add(new Word { Command = command, Name = word, Run = run, OnServer = onServer });
        }
    }

    /// <summary>The game's flags for a command: an admin-only one is valid only on the server (<c>onlyServer</c>), so a client's game sends it there (<c>remoteCommand</c>). Pure.</summary>
    internal static (bool OnlyServer, bool RemoteCommand) Flags(bool onlyAdmin) => (onlyAdmin, onlyAdmin);

    /// <summary>A word that must run where the world is, typed on a client of a server: sent there. Pure.</summary>
    internal static bool SendWordToServer(bool onServer, bool connected, bool isServer) => onServer && connected && !isServer;

    private static Word? FindWord(string command, string[] words)
    {
        if (words.Length == 0) return null;
        lock (Entries)
            foreach (Word w in Words)
                if (string.Equals(w.Command, command, StringComparison.OrdinalIgnoreCase) && string.Equals(w.Name, words[0], StringComparison.OrdinalIgnoreCase)) return w;
        return null;
    }

    internal static void MakeCommands()
    {
        Entry[] entries;
        lock (Entries) entries = Entries.ToArray();
        foreach (Entry e in entries)
        {
            try
            {
                Entry captured = e;
                (bool onlyServer, bool remote) = Flags(captured.OnlyAdmin);
                new Terminal.ConsoleCommand(captured.Name, captured.Description,
                    args =>
                    {
                        string[] words = args.Args != null && args.Args.Length > 1 ? args.Args.AsSpanFrom(1) : new string[0];
                        // to the console that asked and, when a server runs it for an admin, to that admin
                        Action<string> say = ConsoleRoute.Output(args.Context, null);
                        try
                        {
                            Word? w = FindWord(captured.Name, words);
                            if (w == null)
                            {
                                captured.Run(words, say);
                                return;
                            }
                            ZNet? net = ZNet.instance;
                            if (SendWordToServer(w.OnServer, net != null, net != null && net.IsServer()))
                            {
                                ConsoleRoute.SendToServer(args.FullLine ?? captured.Name + " " + string.Join(" ", words));
                                say($"Sent to the server (admins only); its answer comes back here.");
                                return;
                            }
                            w.Run(words.AsSpanFrom(1), say);
                        }
                        catch (Exception ex)
                        {
                            MapLog.Error($"[Maps] {captured.Name} failed: {ex}");
                            say($"{captured.Name} failed: {ex.Message}");
                        }
                    },
                    isCheat: false, isNetwork: false, onlyServer: onlyServer, isSecret: false, allowInDevBuild: false, hideBehindDevCommands: false,
                    optionsFetcher: null, alwaysRefreshTabOptions: false, remoteCommand: remote, onlyAdmin: captured.OnlyAdmin);
            }
            catch (Exception ex)
            {
                MapLog.Warn($"[Maps] Could not register the {e.Name} console command: {ex.Message}");
            }
        }
    }

    private static string[] AsSpanFrom(this string[] args, int start)
    {
        var rest = new string[Math.Max(0, args.Length - start)];
        Array.Copy(args, start, rest, 0, rest.Length);
        return rest;
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    private static class InitTerminalPatch
    {
        private static void Postfix() => MakeCommands();
    }
}
