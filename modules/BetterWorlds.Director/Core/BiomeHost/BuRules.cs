using System;
using System.Collections.Generic;

namespace BetterWorlds.Director.Core.BiomeHost;

/// <summary>What a client does with the server's BiomeUpgrade state at join (<see cref="BuRules.ClientCheck"/>).</summary>
internal enum BuClientVerdict
{
    /// <summary>Nothing to do.</summary>
    Ok,
    /// <summary>Say it loudly in the log; the player stays.</summary>
    Warn,
    /// <summary>The world cannot be generated right here: the join is refused with the message.</summary>
    Refuse
}

/// <summary>
/// The decisions of the BiomeUpgrade host adapter that need no game: who owns a world, what a joining client does about the server's state, which BetterWorlds version can carry the state, and which
/// painted biome names the pin applies to. Pure, so the offline tests run the real code.
/// </summary>
internal static class BuRules
{
    /// <summary>The first BetterWorlds (Director) that carries the BiomeUpgrade state in its join profile. A server with a state refuses an older client when RequireMatchingClients is on.</summary>
    public const string StateSupportVersion = "0.11.5";

    /// <summary>The Harmony id BiomeUpgrade's own plugin has (a soft dependency of the Director).</summary>
    public const string PluginGuid = "wubarrk.biomeupgrade";

    /// <summary>
    /// Does BetterWorlds keep the BiomeUpgrade state of this world? True for every world BetterWorlds gives a profile folder (all but a Better Continents world, which Better Continents' own host owns), and,
    /// on a client, only when the server runs BetterWorlds (the state then arrives in its profile). Never true at the menu or with no world.
    /// </summary>
    /// <param name="hasWorld">A real (non-menu) world.</param>
    /// <param name="betterContinentsWorld">A Better Continents v11 / v12 world (Better Continents' host owns it), or one BetterWorlds' classifier cannot tell apart.</param>
    /// <param name="remoteClient">This game is a client of somebody else's server.</param>
    /// <param name="serverSentProfile">The server's BetterWorlds profile arrived (clients only).</param>
    public static bool Owns(bool hasWorld, bool betterContinentsWorld, bool remoteClient, bool serverSentProfile)
    {
        if (!hasWorld || betterContinentsWorld) return false;
        return !remoteClient || serverSentProfile;
    }

    /// <summary>Is <paramref name="version"/> (a "0.11.5"-style text) at least <paramref name="minimum"/>? An unreadable version is older.</summary>
    public static bool AtLeast(string? version, string minimum)
    {
        if (!TryParse(version, out int[] a) || !TryParse(minimum, out int[] b)) return false;
        for (int i = 0; i < 3; i++)
        {
            if (a[i] != b[i]) return a[i] > b[i];
        }
        return true;
    }

    private static bool TryParse(string? text, out int[] parts)
    {
        parts = new int[3];
        if (string.IsNullOrWhiteSpace(text)) return false;
        string[] bits = text!.Trim().Split('.');
        if (bits.Length < 1) return false;
        for (int i = 0; i < 3; i++)
        {
            if (i >= bits.Length) { parts[i] = 0; continue; }
            int end = 0;
            while (end < bits[i].Length && char.IsDigit(bits[i][end])) end++;
            if (end == 0 || !int.TryParse(bits[i].Substring(0, end), out parts[i])) return false;
        }
        return true;
    }

    /// <summary>
    /// The server side of the join: a client that runs a BetterWorlds without the state (older than <see cref="StateSupportVersion"/>) would generate this world without it. Null when the client can take it
    /// (or the world has no state); otherwise what to tell the player. The caller removes the player when RequireMatchingClients is on and the world has worldgen input, and warns otherwise.
    /// </summary>
    public static string? StateSupportProblem(bool worldHasState, string? clientDirectorVersion)
    {
        if (!worldHasState) return null;
        if (AtLeast(clientDirectorVersion, StateSupportVersion)) return null;
        return $"this world carries a BiomeUpgrade state (an added biome) and your BetterWorlds {(string.IsNullOrWhiteSpace(clientDirectorVersion) ? "(unknown version)" : clientDirectorVersion)} cannot take it; " +
               $"install BetterWorlds {StateSupportVersion} or later and the BiomeUpgrade mod";
    }

    /// <summary>
    /// The client side of the join, decided on the server's profile before the game starts the world. Order of the cases: a world with a state this game cannot honour is refused (the terrain would differ from
    /// the server's); a server whose BetterWorlds cannot carry the state is said (the player may still have the state some other way, through BiomeUpgrade's own sync, and plays on).
    /// </summary>
    /// <param name="stateInProfile">The server's profile holds the BiomeUpgrade state file.</param>
    /// <param name="stateText">Its text (null when absent).</param>
    /// <param name="pluginInstalled">BiomeUpgrade is installed here.</param>
    /// <param name="serverVersion">The server's BetterWorlds Director version.</param>
    public static BuClientVerdict ClientCheck(bool stateInProfile, string? stateText, bool pluginInstalled, string? serverVersion, out string message)
    {
        message = "";
        if (!stateInProfile)
        {
            if (pluginInstalled && !AtLeast(serverVersion, StateSupportVersion))
            {
                message = $"This server runs BetterWorlds {(string.IsNullOrWhiteSpace(serverVersion) ? "(unknown version)" : serverVersion)}, which cannot send the BiomeUpgrade state of a world (it needs {StateSupportVersion} or later). " +
                          "If its world was upgraded with BiomeUpgrade, this game cannot know it unless BiomeUpgrade's own sync delivers the state; watch for BiomeUpgrade's warning.";
                return BuClientVerdict.Warn;
            }
            return BuClientVerdict.Ok;
        }
        BuStatePeek peek = BuStateFile.Peek(stateText);
        if (peek.Ok && !peek.Active) return BuClientVerdict.Ok;
        if (!pluginInstalled)
        {
            message = "BetterWorlds: this server's world has a BiomeUpgrade state (an added biome such as The Wastes) and the BiomeUpgrade mod is not installed on your machine. " +
                      "Without it your world would differ from the server's. Install BiomeUpgrade (and the biome's own mod), then reconnect.";
            return BuClientVerdict.Refuse;
        }
        if (!peek.Ok)
        {
            message = $"[BiomeUpgrade] The server's {BuStateFile.FileName} could not be read ({peek.Problem}). BiomeUpgrade will treat this world as not upgraded and the terrain may differ from the server's.";
            return BuClientVerdict.Warn;
        }
        return BuClientVerdict.Ok;
    }

    /// <summary>
    /// The EWD biome names whose painted pixels the pin applies to ("gated": BiomeUpgrade decides where they take effect), from the config text (comma, semicolon or space separated; any case). The default is
    /// <see cref="DefaultGatedBiomes"/>.
    /// </summary>
    public static HashSet<string> ParseGated(string? text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (text == null) return set;
        foreach (string part in text.Split(new[] { ',', ';', ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            set.Add(part.Trim());
        return set;
    }

    public const string DefaultGatedBiomes = "wastes";
}
