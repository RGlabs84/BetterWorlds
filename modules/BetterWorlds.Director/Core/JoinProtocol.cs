using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using BetterWorlds.API;

namespace BetterWorlds.Director.Core;

/// <summary>One BetterWorlds module as it is told to the other side: id, version, enabled.</summary>
internal readonly struct ModInfo
{
    public readonly string Id;
    public readonly string Version;
    public readonly bool Enabled;
    public ModInfo(string id, string version, bool enabled) { Id = id; Version = version; Enabled = enabled; }
}

/// <summary>
/// The client's first message on a new connection (BetterWorlds_Hello): who it is, and what it already holds. Same idea as Better Continents'
/// handshake (version + cache list), with SHA-256 ids and the partially received blobs it could resume.
/// </summary>
internal sealed class HelloInfo
{
    internal const int MaxEntries = 4096;
    public int Protocol;
    public string Director = "";
    public string AlgoHash = "";
    public List<ModInfo> Modules = new();
    public HashSet<string> Held = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, long> Partials = new(StringComparer.OrdinalIgnoreCase);

    public bool Has(string sha) => Held.Contains(sha);

    public void Write(ZPackage pkg)
    {
        pkg.Write(Protocol);
        pkg.Write(Director);
        pkg.Write(AlgoHash);
        pkg.Write(Modules.Count);
        foreach (ModInfo m in Modules) { pkg.Write(m.Id); pkg.Write(m.Version); pkg.Write(m.Enabled); }
        pkg.Write(Held.Count);
        foreach (string h in Held) pkg.Write(h);
        pkg.Write(Partials.Count);
        foreach (var kv in Partials) { pkg.Write(kv.Key); pkg.Write(kv.Value); }
    }

    public static HelloInfo Read(ZPackage pkg)
    {
        var h = new HelloInfo { Protocol = pkg.ReadInt(), Director = pkg.ReadString(), AlgoHash = pkg.ReadString() };
        int n = pkg.ReadInt();
        if (n < 0 || n > JoinProtocol.MaxModules) throw new InvalidDataException("bad module count");
        for (int i = 0; i < n; i++) h.Modules.Add(new ModInfo(pkg.ReadString(), pkg.ReadString(), pkg.ReadBool()));
        n = pkg.ReadInt();
        if (n < 0 || n > MaxEntries) throw new InvalidDataException("bad cache list length");
        for (int i = 0; i < n; i++)
        {
            string sha = pkg.ReadString();
            if (FileHash.IsSha256Hex(sha)) h.Held.Add(sha);
        }
        n = pkg.ReadInt();
        if (n < 0 || n > MaxEntries) throw new InvalidDataException("bad partial list length");
        for (int i = 0; i < n; i++)
        {
            string sha = pkg.ReadString();
            long bytes = pkg.ReadLong();
            if (FileHash.IsSha256Hex(sha) && bytes > 0) h.Partials[sha] = bytes;
        }
        return h;
    }
}

/// <summary>One blob the server's profile announces: a synced binary file (map) or a blob a module registered for the world.</summary>
internal sealed class BlobEntry
{
    public string Name = "";
    public string Kind = "file";
    public string Sha = "";
    public long Length;
    public bool AffectsWorldgen;
    /// <summary>Server side: where the bytes come from (a file, or a produced byte array held in memory).</summary>
    public string? Path;
    public byte[]? Bytes;
    public long MtimeTicks;
    /// <summary>The bytes can never change (a snapshot in the served store, or a produced byte array): no timestamp check, never a reason to drop a transfer.</summary>
    public bool Immutable;
}

internal enum JoinVerdict
{
    /// <summary>Run vanilla PeerInfo now (nothing to wait for).</summary>
    Release,
    /// <summary>Remove the player with the reason.</summary>
    Kick,
    /// <summary>Hold PeerInfo, send the profile and the blobs, wait for Ready, then release.</summary>
    Transfer
}

/// <summary>The pure parts of the join: module list, worldgen-algorithm hash, the version check, and the decision at PeerInfo time.</summary>
internal static class JoinProtocol
{
    /// <summary>The join protocol: hello, held PeerInfo, blob transfer, design updates. Bump it when the wire format changes. 7: the profile carries the world's size (world.json) and the client applies it before the world starts. 8: alt biomes - the profile carries altbiomemap.txt / altbiomes.json inline and altbiomemap.png as a map, and every machine builds the same alt-biome regions from them (a client with another engine would plant different ones).
    /// 9: a design update has a flags byte after NeedsCommit (bit 0 = data only: the client installs the files and runs no terrain or biome rebuild; <c>WorldDataPush</c>), and a world blob of kind
    /// <c>bake-layer</c> makes the join require the BetterBakes module (<see cref="RequiredModulesFor"/>).</summary>
    internal const int Protocol = 9;
    internal const int MaxModules = 256;

    /// <summary>
    /// Modules whose algorithm shapes terrain / biomes / the sea. Their versions (and enabled state) make up the worldgen-algorithm hash. BetterRoutes (road paint and carve, roads.json) and BetterLakes
    /// (river carve, rivers.json, dug lake beds) joined them in protocol 9: a client with another version of either would build different ground from the same files.
    /// </summary>
    internal static readonly string[] WorldgenModuleIds = { "BetterCaves", "BetterLands", "BetterMountains", "BetterOceans", "BetterRoutes", "BetterLakes" };

    internal static List<ModInfo> LocalModules()
    {
        var list = new List<ModInfo>();
        foreach (IBetterWorldsModule m in ModuleRegistry.AllModules)
            list.Add(new ModInfo(m.Id ?? "?", m.Version ?? "?", m.IsEnabled));
        list.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    internal static ModInfo? FindModule(List<ModInfo> mods, string id)
    {
        foreach (ModInfo m in mods)
            if (string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) return m;
        return null;
    }

    /// <summary>
    /// The core's version in <see cref="WorldgenHash"/>. It is not the release version: a Director release that changes nothing a client generates keeps it, so its
    /// clients and servers still join the previous release's (0.11.1 changed only the join hold; 0.11.0 and 0.11.1 join each other). Bump it with any Director change
    /// to terrain, biomes, water or locations. 0.11.2 does (Expand World Data, heat / cold / lava maps, Better Continents parity): 0.11.1 and 0.11.2 do not join each other.
    /// </summary>
    internal const string WorldgenVersion = "0.11.2";

    /// <summary>Hash of everything that decides what terrain a client generates from a profile: protocol, core worldgen version (<see cref="WorldgenVersion"/>) and the worldgen modules' versions / enabled state.</summary>
    internal static string WorldgenHash(string directorVersion, List<ModInfo> mods)
    {
        var sb = new StringBuilder("BW-WG|p").Append(Protocol).Append("|d").Append(directorVersion);
        foreach (string id in WorldgenModuleIds)
        {
            ModInfo? m = FindModule(mods, id);
            sb.Append('|').Append(id).Append('=');
            if (m == null) sb.Append("absent");
            else sb.Append(m.Value.Version).Append(m.Value.Enabled ? ":on" : ":off");
        }
        using var sha = SHA256.Create();
        return FileHash.Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    internal static string DescribeDifferences(string serverDirector, List<ModInfo> server, string clientDirector, List<ModInfo> client)
    {
        var parts = new List<string>();
        if (!string.Equals(serverDirector, clientDirector, StringComparison.Ordinal))
            parts.Add($"BetterWorlds core: server {serverDirector}, you {clientDirector}");
        foreach (string id in WorldgenModuleIds)
        {
            ModInfo? s = FindModule(server, id), c = FindModule(client, id);
            if (s == null && c == null) continue;
            if (s == null) parts.Add($"{id} {c!.Value.Version} is installed on your side but not on the server");
            else if (c == null) parts.Add($"{id} {s.Value.Version} is missing");
            else if (!string.Equals(s.Value.Version, c.Value.Version, StringComparison.Ordinal)) parts.Add($"{id}: server {s.Value.Version}, you {c.Value.Version}");
            else if (s.Value.Enabled != c.Value.Enabled) parts.Add($"{id} is {(c.Value.Enabled ? "enabled" : "disabled")} for you but {(s.Value.Enabled ? "enabled" : "disabled")} on the server");
        }
        if (parts.Count == 0) parts.Add("the worldgen algorithm version differs");
        return string.Join("; ", parts);
    }

    /// <summary>
    /// The module a world blob of this kind needs on the receiving side. A world with such a blob cannot be shown by a game without the module (a baked town is drawn from the layer by BetterBakes),
    /// so the join is refused for a player who lacks it (or runs another version of it), whatever [Multiplayer] RequireMatchingClients says. A world without the blob imposes nothing.
    /// </summary>
    internal static readonly Dictionary<string, string> KindModules = new(StringComparer.OrdinalIgnoreCase) { ["bake-layer"] = "BetterBakes" };

    /// <summary>The module ids the blobs of these kinds need (no duplicates).</summary>
    internal static List<string> RequiredModulesFor(IEnumerable<string> blobKinds)
    {
        var ids = new List<string>();
        foreach (string kind in blobKinds)
            if (KindModules.TryGetValue(kind ?? "", out string? id) && !ids.Contains(id)) ids.Add(id);
        return ids;
    }

    /// <summary>The module ids the blobs of these kinds need, plus the ones a module asked for at runtime (<see cref="WorldConfigStore.RequireModuleForJoin"/>); no duplicates.</summary>
    internal static List<string> RequiredModulesFor(IEnumerable<string> blobKinds, IEnumerable<string>? runtimeRequired)
    {
        List<string> ids = RequiredModulesFor(blobKinds);
        if (runtimeRequired != null)
            foreach (string id in runtimeRequired)
                if (!string.IsNullOrWhiteSpace(id) && !ids.Contains(id, StringComparer.OrdinalIgnoreCase)) ids.Add(id);
        return ids;
    }

    /// <summary>A module's name as a player should read it.</summary>
    internal static string DisplayName(string moduleId) => moduleId switch
    {
        "BetterBakes" => "Better Baked Placements (BetterBakes)",
        "BetterDungeons" => "Better Dungeons (BetterDungeons)",
        _ => moduleId
    };

    /// <summary>Null when the other side runs every module in <paramref name="required"/> at the same version (and enabled); otherwise what is missing, in words.</summary>
    internal static string? MissingRequired(IEnumerable<string> required, List<ModInfo> mine, List<ModInfo> theirs)
    {
        var parts = new List<string>();
        foreach (string id in required)
        {
            ModInfo? m = FindModule(mine, id), t = FindModule(theirs, id);
            if (m == null || !m.Value.Enabled) continue;             // this side does not run it either: nothing to compare
            if (t == null || !t.Value.Enabled) parts.Add($"{DisplayName(id)} {m.Value.Version} is missing (this world uses it)");
            else if (!string.Equals(t.Value.Version, m.Value.Version, StringComparison.Ordinal)) parts.Add($"{DisplayName(id)}: server {m.Value.Version}, you {t.Value.Version}");
        }
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    internal static string KickText(string reason)
        => "BetterWorlds: this server's world uses BetterWorlds terrain and your game doesn't match it: " + reason +
           ". Install the same BetterWorlds version as the server, then reconnect.";

    /// <summary>
    /// What the server does with a client's PeerInfo (checked once, synchronously). Identity or JSON-only worlds (no blobs) are
    /// <see cref="JoinVerdict.Release"/>d on the spot: the join adds no delay at all, and the profile goes out with the normal PeerInfo.
    /// </summary>
    internal static JoinVerdict Decide(HelloInfo? hello, bool worldgenActive, bool requireMatching, string serverDirector, string serverHash,
        List<ModInfo> serverMods, int blobCount, out string reason, IReadOnlyCollection<string>? requiredModules = null, bool worldHasUpgradeState = false)
    {
        reason = "";
        if (hello == null && requiredModules != null && requiredModules.Count > 0)
        {
            reason = "your game doesn't run BetterWorlds, and this world needs " + string.Join(", ", requiredModules.Select(DisplayName));
            return JoinVerdict.Kick;
        }
        if (hello == null)
        {
            // Hello is sent the moment the connection opens, ahead of PeerInfo on the same ordered stream: no hello = vanilla or an older BetterWorlds.
            if (worldgenActive && requireMatching)
            {
                reason = "your game doesn't run BetterWorlds (a vanilla or older BetterWorlds client)";
                return JoinVerdict.Kick;
            }
            return JoinVerdict.Release;
        }
        if (requiredModules != null && requiredModules.Count > 0)
        {
            string? missing = MissingRequired(requiredModules, serverMods, hello.Modules);
            if (missing != null) { reason = missing; return JoinVerdict.Kick; }
        }
        // The world carries a BiomeUpgrade state (an added biome): a BetterWorlds that cannot take it (older than BiomeHost.BuRules.StateSupportVersion) would generate the world without it. Same rule as a
        // worldgen-algorithm mismatch: refused when the server asks for matching clients, said otherwise. (The join protocol is unchanged: the state is one more inline file of the profile.)
        string? stateProblem = BiomeHost.BuRules.StateSupportProblem(worldHasUpgradeState, hello.Director);
        if (stateProblem != null)
        {
            reason = stateProblem;
            if (requireMatching) return JoinVerdict.Kick;
        }
        if (hello.Protocol != Protocol)
        {
            reason = $"their BetterWorlds join protocol is {hello.Protocol}, this server uses {Protocol}";
            // a client speaking another join protocol cannot take part in the transfer either way
            return worldgenActive && requireMatching ? JoinVerdict.Kick : JoinVerdict.Release;
        }
        if (!string.Equals(hello.AlgoHash, serverHash, StringComparison.Ordinal))
        {
            reason = DescribeDifferences(serverDirector, serverMods, hello.Director, hello.Modules);
            if (worldgenActive && requireMatching) return JoinVerdict.Kick;
            // warn-only (or a world without BetterWorlds terrain): carry on
        }
        return blobCount > 0 ? JoinVerdict.Transfer : JoinVerdict.Release;
    }
}

/// <summary>
/// Client side: after the world data was delivered and Ready sent, the server runs the vanilla PeerInfo. If that never arrives (the server died, the join was
/// dropped on its side) the player would stare at "starting the world..." forever.
/// </summary>
internal sealed class JoinWatchdog
{
    internal const float Seconds = 90f;
    public float ReadyAt = -1f;
    public bool PeerInfoSeen;

    public void Reset() { ReadyAt = -1f; PeerInfoSeen = false; }

    /// <summary>True when the transfer is done, the PeerInfo has not come and <see cref="Seconds"/> have passed since Ready.</summary>
    public bool Expired(bool transferDone, float now)
    {
        if (PeerInfoSeen || !transferDone) return false;
        if (ReadyAt < 0f) { ReadyAt = now; return false; }
        return now - ReadyAt > Seconds;
    }
}
