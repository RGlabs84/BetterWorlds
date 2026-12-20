using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterWorlds.Director.Core;

/// <summary>
/// The server side of <see cref="WorldDataPush"/> (BAKE-DESIGN 3.4 / 3.13 D1): a mid-session push of world data - a world blob such as the baked town layer, or any synced file - that is NOT a
/// worldgen edit. It goes through the design-update channel (ServedStore snapshot, cache, resume, queue, commit, acknowledgement), flagged data-only: the client installs the files, tells its modules
/// (<c>OnExternalFileChanged</c>), acknowledges, and runs no terrain or biome rebuild.
/// </summary>
internal static partial class ProfileSync
{
    /// <summary>A push that named a module the receivers must have: kept so a catch-up (a player who was not ready, a resend) does not send it to a player who lacks the module.</summary>
    private sealed class DataPush
    {
        public int Version;
        public readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase);
        public string? RequiredModuleId;
        public readonly List<ServerPeer> Peers = new();
    }

    private const int MaxKeptPushes = 64;
    private static readonly List<DataPush> DataPushes = new();

    /// <summary>The module list a peer sent in its hello, as (id, version) of the modules that are enabled.</summary>
    private static bool PeerHasModule(ServerPeer sp, string moduleId, out bool serverHasIt)
    {
        serverHasIt = false;
        List<ModInfo> mine = JoinProtocol.LocalModules();
        ModInfo? local = JoinProtocol.FindModule(mine, moduleId);
        if (local == null || !local.Value.Enabled) return false;
        serverHasIt = true;
        HelloInfo? hello = sp.State.Hello;
        if (hello == null) return false;
        ModInfo? theirs = JoinProtocol.FindModule(hello.Modules, moduleId);
        return theirs != null && theirs.Value.Enabled && string.Equals(theirs.Value.Version, local.Value.Version, StringComparison.Ordinal);
    }

    /// <summary>Names of the players the server can push world data to, with what they run. Server / host only (empty elsewhere).</summary>
    internal static List<WorldDataPeer> DataPeers()
    {
        var list = new List<WorldDataPeer>();
        if (!IsServerNow()) return list;
        foreach (ServerPeer sp in ServerPeers.Values.ToList())
        {
            if (sp.State.Hello == null) continue;                 // not a BetterWorlds client (vanilla, or the hello has not arrived)
            var mods = new List<(string Id, string Version)>();
            foreach (ModInfo m in sp.State.Hello.Modules) if (m.Enabled) mods.Add((m.Id, m.Version));
            list.Add(new WorldDataPeer { Name = DescribePeer(sp.Rpc), Ready = PeerEligible(sp), Modules = mods });
        }
        return list;
    }

    /// <summary>
    /// Re-hashes the named files / world blobs and queues them for every joined player that qualifies, as a data-only update. A player who is still joining is caught up by the pump (when
    /// <paramref name="requiredModuleId"/> is given, only if they have that module); a player without it is skipped and named.
    /// </summary>
    internal static WorldDataPushResult PushDataUpdate(IReadOnlyList<string> names, string sourceModule, string? requiredModuleId)
    {
        var result = new WorldDataPushResult();
        var skipped = new List<string>();
        var notReady = new List<string>();
        try
        {
            if (!IsServerNow() || names == null) return result.Fill(skipped, notReady);
            var clean = new List<string>();
            foreach (string raw in names)
            {
                string? n = CleanName(raw);
                if (n == null) continue;
                if (!WorldConfigStore.IsSynced(n) && !WorldConfigStore.IsWorldBlob(n))
                {
                    BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] World data push: '{Sanitize(n)}' is neither a synced file nor a world blob; not pushed.");
                    continue;
                }
                if (WorldConfigStore.IsWorldSizeFile(n)) continue;           // a world's size never changes after it began
                if (!clean.Contains(n, StringComparer.OrdinalIgnoreCase)) clean.Add(n);
            }
            if (clean.Count == 0) return result.Fill(skipped, notReady);

            int version = ++DesignVersion;
            InvalidatePrepared();
            foreach (string n in clean) RecordChanged(n, version);
            RecordArea(version, null, dataOnly: true);
            result.Version = version;

            var push = new DataPush { Version = version, RequiredModuleId = requiredModuleId };
            foreach (string n in clean) push.Names.Add(n);
            DataPushes.Add(push);
            while (DataPushes.Count > MaxKeptPushes) DataPushes.RemoveAt(0);

            foreach (ServerPeer sp in ServerPeers.Values.ToList())
            {
                if (sp.State.Hello == null)
                {
                    if (requiredModuleId != null) skipped.Add(DescribePeer(sp.Rpc));         // a game that is not BetterWorlds cannot take it
                    continue;
                }
                if (!sp.Link.Connected) continue;
                if (requiredModuleId != null && !PeerHasModule(sp, requiredModuleId, out _))
                {
                    skipped.Add(DescribePeer(sp.Rpc));
                    sp.CoveredVersion = Math.Max(sp.CoveredVersion, version);              // nothing will be sent to them for this push
                    continue;
                }
                if (!PeerEligible(sp)) { notReady.Add(DescribePeer(sp.Rpc)); continue; }   // still joining: the pump sends it as soon as the vanilla PeerInfo has been accepted
                MergeRequest(sp, clean, sourceModule, null, version, dataOnly: true);
                push.Peers.Add(sp);
                result.Queued++;
            }
            BetterWorldsDirector.Log?.LogInfo($"[ProfileSync] World data push v{version} from {Sanitize(sourceModule)}: {clean.Count} file(s), queued for {result.Queued} player(s)" +
                (skipped.Count > 0 ? $", skipped {skipped.Count} without {Sanitize(requiredModuleId ?? "")}" : "") + (notReady.Count > 0 ? $", {notReady.Count} still joining" : "") + ".");
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ProfileSync] Could not push the world data: {ex}");
        }
        return result.Fill(skipped, notReady);
    }

    /// <summary>True when every player a push was queued for has confirmed it, left, or been given up on; <paramref name="waiting"/> names the others.</summary>
    internal static bool DataPushAcked(int version, out IReadOnlyList<string> waiting)
    {
        var names = new List<string>();
        DataPush? push = DataPushes.FirstOrDefault(p => p.Version == version);
        if (push != null)
        {
            foreach (ServerPeer sp in push.Peers)
            {
                bool gone = !ServerPeers.ContainsValue(sp) || !sp.Link.Connected || sp.Failures >= MaxDeliveryFailures;
                if (gone) continue;
                if (sp.AckedVersion >= version) continue;
                names.Add(DescribePeer(sp.Rpc));
            }
        }
        waiting = names;
        return names.Count == 0;
    }

    /// <summary>A catch-up must not send a player the names of a push that required a module the player lacks.</summary>
    private static List<string> WithoutUnsendable(ServerPeer sp, List<string> names, int since)
    {
        if (DataPushes.Count == 0 || names.Count == 0) return names;
        List<string>? result = null;
        foreach (DataPush push in DataPushes)
        {
            if (push.Version <= since || push.RequiredModuleId == null) continue;
            if (PeerHasModule(sp, push.RequiredModuleId, out _)) continue;
            result ??= new List<string>(names);
            result.RemoveAll(n => push.Names.Contains(n));
        }
        return result ?? names;
    }

    private static void ResetWorldData() => DataPushes.Clear();
}
