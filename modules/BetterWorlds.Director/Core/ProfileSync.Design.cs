using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Design mode on the wire (see <see cref="DesignMode"/>):
///
///   server -> every joined, authenticated BetterWorlds client   BetterWorlds_DesignUpdate (chunks): the changed inline files, the changed blobs' manifest, the area.
///                                                Blobs (maps, terrain_delta.png, module blobs) follow through the same transfer as at join (cache hit = "load from your
///                                                cache", otherwise Start + packets, then the client's Ready) - streamed from immutable copies (<see cref="ServedStore"/>), so a
///                                                brush stroke that rewrites the file mid-transfer never breaks it; then BetterWorlds_DesignCommit(id) says "apply now".
///                                                An update without blobs is applied the moment it arrives.
///                                                Per player the server keeps ONE pending request (changes merge into it, the update is built when its turn comes), retries a
///                                                failed delivery, and resends when the client does not confirm (BetterWorlds_DesignAck(version)).
///   client                                       installs the update as the server's copy, lets its modules republish (file-changed path), rebuilds biomes + terrain, acks.
///   server -> clients                            BetterWorlds_DesignState(bool): "Finish design" / "Resume design"; sent after every update, too, so the flag is never stale.
///   server -> the admin who made a global edit  BetterWorlds_RegenOffer: after the server's rebuild is done, what regenerating the objects would touch (zones, objects, time, locations that
///                                                would move) - the admin chooses "terrain only", "loaded zones" or "whole world" (a regeneration-only upload).
///   admin client -> server                       BetterWorlds_DesignSet(bool); BetterWorlds_UploadBegin + BetterWorlds_UploadPacket (the admin's edited files, 128 KiB
///                                                packets with CRC32 and SHA-256, each file with the SHA-256 of the server copy the edit started from); the server answers
///                                                BetterWorlds_UploadResult. The server honours these only from a peer whose vanilla PeerInfo succeeded, that is an admin, and
///                                                (crossplay) only when [Multiplayer] AllowCrossplayDesignAdmins is on and the platform identity was verified. It checks the base
///                                                (another editor changed the file: refused, the server copy is pushed back), the size caps, the content and the file whitelist,
///                                                writes all files as one batch, runs the pipeline and pushes the result to everyone.
/// </summary>
internal static partial class ProfileSync
{
    internal const string DesignUpdateRpc = "BetterWorlds_DesignUpdate";
    internal const string DesignCommitRpc = "BetterWorlds_DesignCommit";
    internal const string DesignStateRpc = "BetterWorlds_DesignState";
    internal const string DesignSetRpc = "BetterWorlds_DesignSet";
    internal const string DesignAckRpc = "BetterWorlds_DesignAck";
    internal const string DesignAbortRpc = "BetterWorlds_DesignAbort";
    internal const string RegenOfferRpc = "BetterWorlds_RegenOffer";
    private const long MaxUpdateBytes = 64L * 1024 * 1024;
    private const int MaxUploadsPerMinute = 20;
    private const int MaxRefusalsPerMinute = 6;
    private const float ResyncAfterSeconds = 90f;
    private const int MaxResyncTries = 3;
    private const int MaxDeliveryFailures = 4;
    private const int MaxChangeAreas = 256;
    private const int MaxChangedNames = 4096;

    // ------------------------------------------------------------------ common

    /// <summary>Sends a message in 400 KiB chunks on one RPC. Returns the number of messages.</summary>
    private static int SendChunked(IXferLink link, string rpcName, byte[] blob)
    {
        string session = Guid.NewGuid().ToString("N");
        int count = Math.Max(1, (blob.Length + ChunkBytes - 1) / ChunkBytes);
        for (int i = 0; i < count; i++)
        {
            int off = i * ChunkBytes;
            int len = Math.Min(ChunkBytes, blob.Length - off);
            var part = new byte[Math.Max(0, len)];
            if (len > 0) Buffer.BlockCopy(blob, off, part, 0, len);
            var pkg = new ZPackage();
            pkg.Write(Protocol);
            pkg.Write(session);
            pkg.Write(i);
            pkg.Write(count);
            pkg.Write(part);
            link.Send(rpcName, pkg);
        }
        return count;
    }

    /// <summary>A file name as it may be used and logged: trimmed, 80 characters at most, no control characters, no path parts. Null = not a usable name.</summary>
    internal static string? CleanName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string n = raw!.Trim();
        if (n.Length > 80 || n.Contains("..")) return null;
        foreach (char c in n)
            if (char.IsControl(c) || c == '/' || c == '\\' || c == ':') return null;
        return n;
    }

    // ------------------------------------------------------------------ server: what changed, and what each player still needs

    /// <summary>This machine runs the world for other players (the offline tests replace it).</summary>
    internal static Func<bool> IsServerNow = () => { ZNet? z = ZNet.instance; return z != null && z.IsServer(); };

    /// <summary>Bumped on every design update. A player whose profile was built at an older version, or who never confirmed a newer one, gets the difference.</summary>
    internal static int DesignVersion;
    private static readonly Dictionary<string, int> LastChanged = new(StringComparer.OrdinalIgnoreCase);     // file -> design version of its last change (no cap on history: one entry per file)
    private static bool lastChangedOverflow;                                                                  // more distinct names than the cap: a resync sends everything
    private static readonly List<(int version, AreaSet? area)> ChangeAreas = new();
    private static int changeAreasFloor;                                                                      // versions at or below this have dropped out of ChangeAreas
    private static int updateCounter;

    private static void RecordChanged(string name, int version)
    {
        if (LastChanged.Count >= MaxChangedNames && !LastChanged.ContainsKey(name)) { lastChangedOverflow = true; return; }
        LastChanged[name] = version;
    }

    private static void RecordArea(int version, AreaSet? area, bool dataOnly = false)
    {
        ChangeAreas.Add((version, area));
        if (dataOnly) DataOnlyVersions.Add(version);
        while (ChangeAreas.Count > MaxChangeAreas) { changeAreasFloor = ChangeAreas[0].version; DataOnlyVersions.Remove(changeAreasFloor); ChangeAreas.RemoveAt(0); }
    }

    /// <summary>Design versions that were data-only pushes (a world blob re-sent: no rebuild on the client); the others rebuild terrain and biomes.</summary>
    private static readonly HashSet<int> DataOnlyVersions = new();

    /// <summary>Whether EVERY change after <paramref name="version"/> was a data-only push (then a catch-up can be data-only too). False when the history is incomplete.</summary>
    private static bool OnlyDataSince(int version)
    {
        if (version < changeAreasFloor || lastChangedOverflow) return false;
        for (int v = version + 1; v <= DesignVersion; v++) if (!DataOnlyVersions.Contains(v)) return false;
        return DesignVersion > version;
    }

    /// <summary>Everything that changed after <paramref name="version"/>: the names, and the area they cover (null = unknown or everywhere).</summary>
    private static List<string> ChangedSince(int version, out AreaSet? area)
    {
        var names = new List<string>();
        if (lastChangedOverflow)
        {
            names.AddRange(WorldConfigStore.SyncedFiles.Keys);
            foreach (BlobEntry b in WorldConfigStore.ResolveWorldBlobs()) if (!names.Contains(b.Name, StringComparer.OrdinalIgnoreCase)) names.Add(b.Name);
        }
        else foreach (var kv in LastChanged) if (kv.Value > version) names.Add(kv.Key);

        area = null;
        if (version < changeAreasFloor) return names;           // the history of areas is incomplete: everywhere
        AreaSet? union = null;
        foreach (var (v, a) in ChangeAreas)
        {
            if (v <= version) continue;
            if (a == null) return names;
            union = union == null ? a : AreaSet.Union(union, a);
        }
        area = union;
        return names;
    }

    /// <summary>Changes that are waiting to go to one player. Later changes merge into the same request, so the player never receives a pile of outdated updates.</summary>
    internal sealed class UpdateRequest
    {
        public readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Modules = new();
        public AreaSet? Area;
        public bool Whole;
        public int Merged;
        /// <summary>Every change in this request was a data-only push: the client installs the files and runs no terrain or biome rebuild.</summary>
        public bool DataOnly = true;

        public void Merge(IEnumerable<string> names, string module, AreaSet? area, bool dataOnly = false)
        {
            DataOnly &= dataOnly;
            foreach (string raw in names) { string? n = CleanName(raw); if (n != null && Names.Count < MaxSyncedFiles) Names.Add(n); }
            string m = Sanitize(module);
            if (m.Length > 0 && Modules.Count < 8) Modules.Add(m);
            if (area == null || Whole) { Whole = true; Area = null; }
            else Area = Area != null ? AreaSet.Union(Area, area) : area;
            Merged++;
        }

        public string ModulesText => Modules.Count == 0 ? "(update)" : string.Join(", ", Modules);
    }

    internal sealed class UpdatePrepared
    {
        public int Id;
        public int Version;
        public byte[] Blob = Array.Empty<byte>();
        public readonly List<BlobEntry> Blobs = new();
        public readonly List<string> Names = new();
        public bool NeedsCommit;
    }

    private static UpdatePrepared BuildUpdate(int id, int version, string modules, IReadOnlyCollection<string> names, AreaSet? area, bool dataOnly = false)
    {
        var u = new UpdatePrepared { Id = id, Version = version };
        var worldBlobs = new Dictionary<string, BlobEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (BlobEntry wb in WorldConfigStore.ResolveWorldBlobs()) worldBlobs[wb.Name] = wb;      // path blobs are immutable copies already (ServedStore)
        var entries = new List<(string name, bool wg, byte kind, byte[]? data, BlobEntry? blob)>();
        foreach (string raw in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string? name = CleanName(raw);
            if (name == null) continue;
            if (worldBlobs.TryGetValue(name, out BlobEntry? wb)) { entries.Add((name, wb.AffectsWorldgen, 2, null, wb)); continue; }
            if (WorldConfigStore.IsWorldBlob(name)) { entries.Add((name, true, 0, null, null)); continue; }       // registered, but could not be produced
            if (!WorldConfigStore.IsSynced(name))
            {
                BetterWorldsDirector.Log?.LogInfo($"[ProfileSync] Design update: '{Sanitize(name)}' is not a synced file; not pushed.");
                continue;
            }
            bool wg = WorldConfigStore.IsWorldgenFile(name);
            if (WorldConfigStore.IsInlineSyncExtension(name))
            {
                byte[]? data = WorldConfigStore.ReadBytes(name);
                entries.Add((name, wg, data == null ? (byte)0 : (byte)1, data, null));
            }
            else
            {
                string? path = WorldConfigStore.ResolveReadFullPath(name);
                BlobEntry? snap = path == null ? null : ServedStore.Snapshot(path, name, name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "map" : "file", wg);
                if (snap == null) entries.Add((name, wg, 0, null, null));
                else entries.Add((name, wg, 2, null, snap));
            }
        }
        foreach (var e in entries) { u.Names.Add(e.name); if (e.blob != null) u.Blobs.Add(e.blob); }
        u.NeedsCommit = u.Blobs.Count > 0;

        using var raw2 = new MemoryStream();
        using (var gz = new GZipStream(raw2, CompressionMode.Compress, true))
        using (var bw = new BinaryWriter(gz, Encoding.UTF8))
        {
            bw.Write(Protocol);
            bw.Write(id);
            bw.Write(version);
            bw.Write(Sanitize(modules));
            bw.Write(u.NeedsCommit);
            bw.Write((byte)(dataOnly ? 1 : 0));                 // flags: bit 0 = data only (the client runs no terrain / biome rebuild for it)
            bw.Write(area != null);
            area?.Write(bw);
            bw.Write(u.Names.Count);
            foreach (string n in u.Names) bw.Write(n);
            bw.Write(entries.Count);
            foreach (var e in entries)
            {
                bw.Write(e.name);
                bw.Write(e.wg);
                bw.Write(e.kind);
                if (e.kind == 1) { bw.Write(e.data!.Length); bw.Write(e.data); }
                else if (e.kind == 2)
                {
                    BlobEntry be2 = e.blob!;
                    byte[] hash = ShaBytes(be2);
                    bw.Write(hash.Length); bw.Write(hash); bw.Write(be2.Length); bw.Write(be2.Kind);
                }
            }
        }
        u.Blob = raw2.ToArray();
        return u;
    }

    /// <summary>Can this connection be sent design updates (a BetterWorlds client whose vanilla PeerInfo succeeded)?</summary>
    private static bool PeerEligible(ServerPeer sp) => sp.State.Hello != null && sp.Link.Connected && PeerAccepted(sp);

    /// <summary>Server: the pipeline's first step. Every joined BetterWorlds client gets the changed files / blobs now, mid-session.</summary>
    internal static void PushDesignUpdate(List<string> files, AreaSet? area, string modules)
    {
        try
        {
            if (!IsServerNow()) return;
            int version = ++DesignVersion;
            InvalidatePrepared();
            foreach (string raw in files) { string? n = CleanName(raw); if (n != null) RecordChanged(n, version); }
            RecordArea(version, area);

            int targets = 0;
            foreach (ServerPeer sp in ServerPeers.Values.ToList())
            {
                if (!PeerEligible(sp)) continue;       // a player who is still joining (or who is not who it says) is caught up by the pump once it is in
                MergeRequest(sp, files, modules, area, version);
                targets++;
            }
            if (targets > 0)
                BetterWorldsDirector.Log?.LogInfo($"[ProfileSync] Design update v{version} from {Sanitize(modules)}: {files.Count} file(s), queued for {targets} player(s).");
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ProfileSync] Could not push the design update: {ex}");
        }
    }

    private static void MergeRequest(ServerPeer sp, IEnumerable<string> names, string modules, AreaSet? area, int version, bool dataOnly = false)
    {
        UpdateRequest r = sp.PendingRequest ??= new UpdateRequest();
        r.Merge(names, modules, area, dataOnly);
        sp.CoveredVersion = Math.Max(sp.CoveredVersion, version);
        if (r.Names.Count == 0) { sp.PendingRequest = null; return; }
        StartPeerRoutine(sp);
    }

    private static void StartPeerRoutine(ServerPeer sp)
    {
        if (sp.UpdateRunning || sp.PendingRequest == null || Now() < sp.RetryAt) return;
        sp.UpdateRunning = true;
        if (StartRoutine(PeerUpdateRoutine(sp)) == null)
        {
            // nothing can run the delivery right now: the request stays and the pump tries again (it is never dropped)
            sp.UpdateRunning = false;
            sp.RetryAt = Now() + 5f;
        }
    }

    private static UpdatePrepared? TryBuild(UpdateRequest req, int version, out string? error)
    {
        error = null;
        try { return BuildUpdate(++updateCounter, version, req.ModulesText, req.Names, req.Whole ? null : req.Area, req.DataOnly && req.Merged > 0); }
        catch (Exception ex) { error = ex.Message; return null; }
    }

    /// <summary>A delivery did not work: the request goes back (merged with anything newer), the next try comes later, and a player that keeps failing is removed.</summary>
    private static void FailDelivery(ServerPeer sp, UpdateRequest req, string who, string why, int updateId = 0)
    {
        sp.Failures++;
        UpdateRequest back = req;
        if (sp.PendingRequest != null)
        {
            back = sp.PendingRequest;                        // changes that arrived meanwhile: one request again
            back.Merge(req.Names, req.ModulesText, req.Whole ? null : req.Area, req.DataOnly);
            if (req.Whole) { back.Whole = true; back.Area = null; }
        }
        sp.PendingRequest = back;
        sp.RetryAt = Now() + (sp.Failures <= 1 ? 2f : sp.Failures == 2 ? 8f : 30f);
        BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] A design update for {who} could not be delivered ({Sanitize(why)}); try {sp.Failures} of {MaxDeliveryFailures}.");
        try
        {
            if (updateId != 0 && sp.Link.Connected)
            {
                var abort = new ZPackage();
                abort.Write(updateId);
                sp.Link.Send(DesignAbortRpc, abort);         // the client stops waiting for it
            }
        }
        catch { /* the connection is going away */ }
        if (sp.Failures >= MaxDeliveryFailures)
        {
            sp.PendingRequest = null;
            DropPeer(sp.Rpc, who, "BetterWorlds: the world update could not be delivered (" + Sanitize(why) + "). Reconnect to get the current world.", ZNet.ConnectionStatus.ErrorConnectFailed);
        }
    }

    private static IEnumerator PeerUpdateRoutine(ServerPeer sp)
    {
        try
        {
            while (sp.PendingRequest != null && sp.Link.Connected && PeerAccepted(sp))
            {
                if (Now() < sp.RetryAt) yield break;                       // the pump starts this again when it is time
                UpdateRequest req = sp.PendingRequest;
                sp.PendingRequest = null;
                string who = DescribePeer(sp.Rpc);
                UpdatePrepared? u = TryBuild(req, DesignVersion, out string? buildError);
                if (u == null) { FailDelivery(sp, req, who, "the update could not be built: " + buildError); yield break; }
                if (u.Names.Count == 0) continue;

                ServedStore.Hold(u.Blobs);
                string? failure = null;
                try
                {
                    if (u.Blobs.Count == 0)
                    {
                        var plain = new SendResult();
                        var send = XferSender.SendChunkedPaced(sp.Link, DesignUpdateRpc, u.Blob, Protocol, ChunkBytes, plain);
                        while (send.MoveNext()) yield return null;
                        if (!plain.Done) failure = plain.Left ? "the player left" : "the update stalled";
                    }
                    else
                    {
                        sp.State.ResetTransfer();
                        var args = new JoinArgs
                        {
                            Link = sp.Link,
                            State = sp.State,
                            Blobs = u.Blobs,
                            Who = who,
                            SendProfilePaced = sr => XferSender.SendChunkedPaced(sp.Link, DesignUpdateRpc, u.Blob, Protocol, ChunkBytes, sr),
                            EndpointKey = EndpointOf(sp.Rpc),
                            RateBytesPerSecond = SteamSendRate.ExpectedRate(sp.Rpc),
                            Release = () =>
                            {
                                var commit = new ZPackage();
                                commit.Write(u.Id);
                                sp.Link.Send(DesignCommitRpc, commit);
                            },
                            // a failure is not a reason to remove the player: the update is retried (FailDelivery) and only repeated failures end the connection
                            Kick = why => failure ??= why,
                            Open = OpenBlob,
                            Log = msg => BetterWorldsDirector.Log?.LogInfo("[MapTransfer] " + msg)
                        };
                        var result = new JoinResult();
                        var it = ServerJoin.RunSafe(args, result);
                        while (it.MoveNext()) yield return null;
                        if (result.Released) { if (sp.State.Hello != null) foreach (BlobEntry b in u.Blobs) sp.State.Hello.Held.Add(b.Sha); }
                        else if (failure == null) failure = result.Left ? "the player left" : "the transfer ended early";
                    }
                }
                finally
                {
                    ServedStore.Release(u.Blobs);
                }
                if (failure != null)
                {
                    if (!sp.Link.Connected) yield break;
                    FailDelivery(sp, req, who, failure, u.Id);
                    yield break;
                }
                sp.Failures = 0;
                sp.LastSentVersion = Math.Max(sp.LastSentVersion, u.Version);
                sp.LastSentAt = Now();
                SendDesignStateTo(sp);                                     // the flag as it is NOW (an update is a snapshot of the past)
            }
        }
        finally
        {
            sp.UpdateRunning = false;
        }
    }

    private static void SendDesignStateTo(ServerPeer sp)
    {
        try
        {
            var pkg = new ZPackage();
            pkg.Write(DesignMode.Active);
            sp.Link.Send(DesignStateRpc, pkg);
        }
        catch { /* the connection is gone */ }
    }

    /// <summary>Server: tell every BetterWorlds client that design mode was switched.</summary>
    internal static void BroadcastDesignState(bool on)
    {
        try
        {
            if (!IsServerNow()) return;
            foreach (ServerPeer sp in ServerPeers.Values)
            {
                if (sp.State.Hello == null || !sp.Link.Connected) continue;
                var pkg = new ZPackage();
                pkg.Write(on);
                sp.Link.Send(DesignStateRpc, pkg);
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] Could not tell the players about the design state: {ex.Message}");
        }
    }

    /// <summary>Server, every frame: catch-up for players who were not ready when an edit went out, retries, and a resync for a player who never confirmed.</summary>
    private static void PumpServerDesign(float now)
    {
        if (ServerPeers.Count == 0) return;
        foreach (ServerPeer sp in ServerPeers.Values.ToList())
        {
            // a player who joined while edits were made, or whose update could not be built: everything since the version it covers
            if (sp.State.Hello == null || !sp.Link.Connected || !PeerAccepted(sp)) continue;
            if (sp.CoveredVersion < DesignVersion)
            {
                try
                {
                    List<string> names = ChangedSince(sp.CoveredVersion, out AreaSet? area);
                    bool dataOnly = OnlyDataSince(sp.CoveredVersion);
                    int target = DesignVersion;
                    names = WithoutUnsendable(sp, names, sp.CoveredVersion);
                    if (names.Count > 0) MergeRequest(sp, names, "catch-up", area, target, dataOnly);
                    else sp.CoveredVersion = target;
                }
                catch (Exception ex)
                {
                    BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] Could not prepare the catch-up update: {ex.Message}");
                    sp.RetryAt = Math.Max(sp.RetryAt, now + 5f);
                }
            }
            if (sp.PendingRequest != null && !sp.UpdateRunning && now >= sp.RetryAt) StartPeerRoutine(sp);

            if (!sp.UpdateRunning && sp.PendingRequest == null && sp.AckedVersion < sp.LastSentVersion && now - sp.LastSentAt > ResyncAfterSeconds)
            {
                if (sp.ResyncTries >= MaxResyncTries)
                {
                    BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] {DescribePeer(sp.Rpc)} never confirmed design update v{sp.LastSentVersion} after {MaxResyncTries} resends; it may show an outdated world until it reconnects.");
                    sp.LastSentVersion = sp.AckedVersion;
                }
                else
                {
                    sp.ResyncTries++;
                    sp.LastSentAt = now;
                    List<string> names = ChangedSince(sp.AckedVersion, out AreaSet? area);
                    BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] {DescribePeer(sp.Rpc)} has not confirmed design update v{sp.LastSentVersion} (it confirmed v{sp.AckedVersion}); sending {names.Count} file(s) again ({sp.ResyncTries}/{MaxResyncTries}).");
                    names = WithoutUnsendable(sp, names, sp.AckedVersion);
                    if (names.Count > 0) MergeRequest(sp, names, "resync", area, DesignVersion, OnlyDataSince(sp.AckedVersion));
                }
            }
        }
    }

    // ------------------------------------------------------------------ server: who may edit

    /// <summary>Is this connection an admin of the server (the offline tests replace it).</summary>
    internal static Func<object, bool>? AdminCheckOverride;
    /// <summary>The offline tests: is the vanilla PeerInfo of this connection done (it is ZNetPeer.IsReady() in the game).</summary>
    internal static Func<object, bool>? PeerReadyOverride;
    /// <summary>The offline tests: is this a PlayFab (crossplay) connection.</summary>
    internal static Func<object, bool>? CrossplayPeerOverride;
    /// <summary>The offline tests: did the platform confirm the identity of this crossplay connection.</summary>
    internal static Func<object, bool>? CrossplayVerifiedOverride;

    /// <summary>
    /// The player passed the vanilla PeerInfo (password, ban list, session ticket, capacity): <c>ZNetPeer.IsReady()</c> is true only after <c>ZNet.RPC_PeerInfo</c> accepted it.
    /// Before that the connection is anybody, and nothing it claims is believed - not even its name.
    /// </summary>
    private static bool PeerAccepted(ServerPeer sp)
    {
        if (PeerReadyOverride != null) return PeerReadyOverride(sp);
        try
        {
            ZNetPeer? zp = ZNet.instance?.GetPeer(sp.Rpc);
            return zp != null && zp.IsReady();
        }
        catch { return false; }
    }

    private static bool IsAdminPeer(ServerPeer sp)
    {
        if (AdminCheckOverride != null) return AdminCheckOverride(sp);
        try
        {
            ZNet? z = ZNet.instance;
            ZNetPeer? peer = z?.GetPeer(sp.Rpc);
            return z != null && peer != null && z.IsAdmin(peer.m_socket.GetHostName());
        }
        catch { return false; }
    }

    private static bool IsCrossplayPeer(ServerPeer sp)
    {
        if (CrossplayPeerOverride != null) return CrossplayPeerOverride(sp);
        try { return ZNet.instance?.GetPeer(sp.Rpc)?.m_socket is ZPlayFabSocket; }
        catch { return false; }
    }

    /// <summary>A crossplay (PlayFab) peer's "host name" is the platform id it SENDS ITSELF, so anybody can claim an admin's. The platform's own check is asked once.</summary>
    private static bool CrossplayVerified(ServerPeer sp)
    {
        if (CrossplayVerifiedOverride != null) return CrossplayVerifiedOverride(sp);
        if (sp.CrossplayAuth == 0) StartCrossplayAuth(sp);
        return sp.CrossplayAuth == 2;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void StartCrossplayAuth(ServerPeer sp)
    {
        sp.CrossplayAuth = 1;
        try
        {
            ZNetPeer? zp = ZNet.instance?.GetPeer(sp.Rpc);
            if (zp?.m_socket is ZPlayFabSocket sock)
                PlayFabManager.CheckIfUserAuthenticated(sock.m_remotePlayerId, new Splatform.PlatformUserID(sock.GetHostName()), ok => sp.CrossplayAuth = ok ? 2 : 3);
            else sp.CrossplayAuth = 3;
        }
        catch { sp.CrossplayAuth = 3; }
    }

    /// <summary>
    /// Whether a design-mode request from this connection is honoured: the vanilla PeerInfo has succeeded, the connection is an admin of the server and - for crossplay -
    /// the server owner allowed it and the platform confirmed the identity. Everything else is refused with the reason.
    /// </summary>
    private static bool AdminAllowed(ServerPeer sp, out string reason)
    {
        reason = "";
        if (!PeerAccepted(sp)) { reason = "the connection has not completed the game's own login yet"; return false; }
        if (!IsAdminPeer(sp)) { reason = "only server admins can edit the world"; return false; }
        if (IsCrossplayPeer(sp))
        {
            if (!AllowCrossplayDesignAdmins) { reason = "admins connected through crossplay cannot edit worlds on this server ([Multiplayer] AllowCrossplayDesignAdmins is off)"; return false; }
            if (!CrossplayVerified(sp)) { reason = "the platform has not confirmed this crossplay player's identity"; return false; }
        }
        return true;
    }

    /// <summary>Answers (and logs) a refusal at most a few times a minute per connection: a client that keeps knocking is ignored.</summary>
    private static bool RefusalAllowed(ServerPeer sp, float now)
    {
        sp.Refusals.RemoveAll(t => now - t > 60f);
        if (sp.Refusals.Count >= MaxRefusalsPerMinute) return false;
        sp.Refusals.Add(now);
        if (sp.Refusals.Count == MaxRefusalsPerMinute)
            BetterWorldsDirector.Log?.LogWarning($"[DesignMode] {DescribePeer(sp.Rpc)} was refused {MaxRefusalsPerMinute} times in a minute; its further requests are ignored without an answer for a while.");
        return true;
    }

    // ------------------------------------------------------------------ server: a remote admin's requests

    private static void RegisterDesignServer(ServerPeer sp)
    {
        ZRpc rpc = sp.Rpc;
        rpc.Register<ZPackage>(DesignSetRpc, (r, p) => Guard(() => OnDesignSet(sp, p)));
        rpc.Register<ZPackage>(AdminUpload.Begin, (r, p) => Guard(() => OnUploadBegin(sp, p)));
        rpc.Register<ZPackage>(AdminUpload.Packet, (r, p) => Guard(() => OnUploadPacket(sp, p)));
        rpc.Register<ZPackage>(DesignAckRpc, (r, p) => Guard(() => OnDesignAck(sp, p)));
        RegisterAltServer(sp);
    }

    private static void OnDesignAck(ServerPeer sp, ZPackage pkg)
    {
        int v = pkg.ReadInt();
        if (v < 0 || v > DesignVersion || !PeerAccepted(sp)) return;
        sp.AckedVersion = Math.Max(sp.AckedVersion, v);
        sp.ResyncTries = 0;
    }

    private static void OnDesignSet(ServerPeer sp, ZPackage pkg)
    {
        bool on = pkg.ReadBool();
        if (!AdminAllowed(sp, out string why))
        {
            if (RefusalAllowed(sp, Now())) BetterWorldsDirector.Log?.LogWarning($"[DesignMode] {DescribePeer(sp.Rpc)} asked to switch design mode and was refused: {why}.");
            return;
        }
        BetterWorldsDirector.Log?.LogInfo($"[DesignMode] {DescribePeer(sp.Rpc)} (admin) {(on ? "resumes" : "finishes")} design mode.");
        DesignMode.SetActive(on);
    }

    /// <summary>The answer to an upload. Kind 0: plain. Kind 1: these zones hold player builds, the editor must confirm.</summary>
    private static void ReplyUpload(ServerPeer sp, string session, bool ok, string message, byte kind = 0, List<(int x, int z)>? zones = null, int zonesTotal = 0, bool incomplete = false)
    {
        try
        {
            var pkg = new ZPackage();
            pkg.Write(session ?? "");
            pkg.Write(ok);
            pkg.Write(message ?? "");
            pkg.Write(kind);
            if (kind == 1)
            {
                pkg.Write(zonesTotal);
                pkg.Write(incomplete);
                int n = Math.Min(zones?.Count ?? 0, 200);
                pkg.Write(n);
                for (int i = 0; i < n; i++) { pkg.Write(zones![i].x); pkg.Write(zones[i].z); }
            }
            sp.Link.Send(AdminUpload.Result, pkg);
        }
        catch { /* the connection is gone */ }
    }

    /// <summary>SHA-256 of the server's copy of a file, "" if it does not exist: the base an editor's change must start from.</summary>
    private static string ServerShaOf(string name)
    {
        try
        {
            if (WorldConfigStore.IsInlineSyncExtension(name))
            {
                byte[]? d = WorldConfigStore.ReadBytes(name);
                return d == null ? "" : FileHash.Sha256Hex(d);
            }
            string? path = WorldConfigStore.ResolveReadFullPath(name);
            return path == null || !File.Exists(path) ? "" : (FileHash.Sha256Hex(path) ?? "");
        }
        catch { return ""; }
    }

    /// <summary>The files whose server copy is no longer what the editor started from.</summary>
    private static List<string> ConflictingFiles(UploadReceiver up)
        => up.Files.Where(f => !string.Equals(ServerShaOf(f.Name), f.BaseSha, StringComparison.OrdinalIgnoreCase)).Select(f => f.Name).ToList();

    private static void OnUploadBegin(ServerPeer sp, ZPackage pkg)
    {
        float now = Now();
        string who = DescribePeer(sp.Rpc);
        if (!AdminAllowed(sp, out string denied))
        {
            if (RefusalAllowed(sp, now))
            {
                BetterWorldsDirector.Log?.LogWarning($"[DesignMode] Upload from {who} refused: {denied}.");
                ReplyUpload(sp, "", false, denied);
            }
            return;
        }

        var receiver = new UploadReceiver();
        string? error = null;
        if (!DesignMode.Active) error = "the world is not in design mode";
        else if (WorldConfigStore.IsLegacyWorld) error = "this is a Better Continents world";
        else
        {
            sp.UploadTimes.RemoveAll(t => now - t > 60f);
            if (sp.UploadTimes.Count >= MaxUploadsPerMinute) error = "too many uploads, slow down";
            else if (sp.Upload != null && now - sp.Upload.LastActivity < 60f) error = "another upload from you is still running";
        }
        if (error == null) error = receiver.Begin(pkg, now);

        // regeneration is a decision the editor made on their side: a global or very large area, or any regeneration beyond the edit's own area, needs it said so
        if (error == null && receiver.Regen != RegenChoice.None && !receiver.Confirmed)
        {
            bool bounded = receiver.Area != null && DesignZones.Count(receiver.Area) <= DesignMode.LargeEditZones;
            if (receiver.Regen != RegenChoice.Area || !bounded) error = "regenerating objects over this area needs the editor's confirmation";
        }
        if (error != null)
        {
            if (RefusalAllowed(sp, now))
            {
                BetterWorldsDirector.Log?.LogWarning($"[DesignMode] Upload from {who} refused: {Sanitize(error)}");
                ReplyUpload(sp, receiver.SessionId, false, error);
            }
            return;
        }

        // another editor changed these files since this one started: refused, and the server copy goes back to this admin
        List<string> conflicts = ConflictingFiles(receiver);
        if (conflicts.Count > 0)
        {
            BetterWorldsDirector.Log?.LogWarning($"[DesignMode] Upload from {who} refused: {string.Join(", ", conflicts.Select(Sanitize))} changed on the server since the editor started; the server copy was sent back.");
            ReplyUpload(sp, receiver.SessionId, false, "another editor changed " + string.Join(", ", conflicts.Select(Sanitize)) + "; your change was undone and the current version loaded");
            MergeRequest(sp, conflicts, "(reload)", receiver.Area, DesignVersion);
            return;
        }

        // player builds in the edit area: the editor has to confirm once (the answer is remembered for these zones). The check is asynchronous (ZoneRegenerator.Preview): the
        // upload is received meanwhile and applied once the check is answered (PumpDesign).
        if (receiver.Files.Count > 0) receiver.Gate = DesignMode.StartProtectedCheck(receiver.Area);
        else receiver.GateDone = true;

        sp.UploadTimes.Add(now);
        sp.Upload = receiver;
        sp.UploadStartedAt = now;
        BetterWorldsDirector.Log?.LogInfo($"[DesignMode] Upload from {who}: {receiver.Files.Count} file(s), {receiver.Files.Sum(f => f.Length) / 1024} KiB ({receiver.Module}), regeneration {receiver.Regen}.");
        if (receiver.Files.Count == 0) FinishUpload(sp, receiver);          // a regeneration request on its own
    }

    /// <summary>Server, every frame: an upload whose player-builds check has an answer either waits for the editor's confirmation or goes on.</summary>
    private static void PumpUploadGates(ServerPeer sp)
    {
        UploadReceiver? up = sp.Upload;
        if (up == null || up.GateDone || up.Gate == null) return;
        up.LastActivity = Now();                                            // waiting for the check is not the client going quiet
        if (!up.Gate.IsComplete) return;
        if (!up.Gate.Rejected)
        {
            List<(int x, int z)> fresh = DesignMode.FreshProtected(up.Gate, out int total, out bool incomplete);
            if (fresh.Count > 0)
            {
                if (!up.Confirmed)
                {
                    ReplyUpload(sp, up.SessionId, false, ProtectedCard.Message(total), kind: 1, zones: fresh, zonesTotal: total, incomplete: incomplete);
                    sp.Upload = null;
                    return;
                }
                DesignMode.Acknowledge(fresh);
                BetterWorldsDirector.Log?.LogWarning($"[DesignMode] {DescribePeer(sp.Rpc)} confirmed an edit that reaches {total} zone(s) with player builds.");
            }
        }
        else BetterWorldsDirector.Log?.LogWarning("[DesignMode] The edit area could not be checked for player builds (" + Sanitize(up.Gate.Message) + "); going on without the check.");
        up.GateDone = true;
        if (up.Complete) FinishUpload(sp, up);
    }

    private static void OnUploadPacket(ServerPeer sp, ZPackage pkg)
    {
        UploadReceiver? up = sp.Upload;
        if (up == null) return;
        if (!AdminAllowed(sp, out string denied)) { sp.Upload = null; return; }     // lost the right (or never had the login) mid-upload: silent
        string? error = up.OnPacket(pkg, Now());
        if (error != null)
        {
            BetterWorldsDirector.Log?.LogWarning($"[DesignMode] Upload from {DescribePeer(sp.Rpc)} failed: {Sanitize(error)}");
            ReplyUpload(sp, up.SessionId, false, error);
            sp.Upload = null;
            return;
        }
        if (!up.Complete) return;
        if (!up.GateDone) return;                                           // PumpUploadGates applies it when the check has an answer
        FinishUpload(sp, up);
    }

    private static void FinishUpload(ServerPeer sp, UploadReceiver up)
    {
        sp.Upload = null;
        string who = DescribePeer(sp.Rpc);
        // the base again: a long upload can be overtaken by another editor's
        List<string> conflicts = ConflictingFiles(up);
        if (conflicts.Count > 0)
        {
            BetterWorldsDirector.Log?.LogWarning($"[DesignMode] Upload from {who} refused at the end: {string.Join(", ", conflicts.Select(Sanitize))} changed on the server meanwhile.");
            ReplyUpload(sp, up.SessionId, false, "another editor changed " + string.Join(", ", conflicts.Select(Sanitize)) + "; your change was undone and the current version loaded");
            MergeRequest(sp, conflicts, "(reload)", up.Area, DesignVersion);
            return;
        }
        bool global = up.Files.Count > 0 && up.Regen == RegenChoice.None && up.WantOffer && (up.Area == null || DesignZones.Count(up.Area) > DesignMode.LargeEditZones);
        string fail = DesignMode.ApplyRemoteEdit(who, up.Module, up.Regen, up.Results(), up.Area, global ? sp : null);
        if (fail.Length > 0) { ReplyUpload(sp, up.SessionId, false, fail); return; }
        ReplyUpload(sp, up.SessionId, true, up.Files.Count == 0 ? "regeneration started" : "applied");
    }

    /// <summary>Server: the regeneration offer of a global edit goes to the admin who made it, once the rebuild is done and the numbers are in.</summary>
    internal static void SendRegenOffer(object origin, RegenCard card)
    {
        if (origin is not ServerPeer sp || !PeerEligible(sp) || !IsAdminPeer(sp)) return;
        RegenPreview pv = card.Preview;
        var pkg = new ZPackage();
        pkg.Write(card.Area != null);
        card.Area?.Write(pkg);
        pkg.Write(Sanitize(card.Modules));
        pkg.Write(pv.Zones); pkg.Write(pv.Objects); pkg.Write(pv.LoadedZones); pkg.Write(pv.LoadedObjects);
        pkg.Write((float)pv.Seconds);
        pkg.Write(pv.Incomplete);
        pkg.Write(pv.ProtectedTotal); pkg.Write(pv.NearProtected); pkg.Write(pv.LocationInvalid);
        pkg.Write(pv.MovedTotal);
        int n = Math.Min(pv.Moved.Count, 6);
        pkg.Write(n);
        for (int i = 0; i < n; i++) { pkg.Write(Sanitize(pv.Moved[i].name)); pkg.Write(pv.Moved[i].metres); }
        sp.Link.Send(RegenOfferRpc, pkg);
    }

    // ------------------------------------------------------------------ client: receiving updates

    private static readonly ChunkAssembler UpdateChunks = new();
    private static ZRpc? clientRpc;

    private sealed class ParsedUpdate
    {
        public int Id, Version;
        public string Module = "";
        public bool NeedsCommit;
        /// <summary>Flags bit 0: install the files and tell the modules, but run no terrain / biome rebuild (a rebaked town layer is not a worldgen edit).</summary>
        public bool DataOnly;
        public AreaSet? Area;
        public readonly List<string> Names = new();
        public readonly List<(string name, bool wg, byte kind, byte[]? data)> Entries = new();
        public readonly List<BlobEntry> Blobs = new();
        public readonly Dictionary<string, string> Installed = new(StringComparer.OrdinalIgnoreCase);
        public XferClient? Client;
    }

    private static readonly Dictionary<int, ParsedUpdate> AwaitingCommit = new();
    private static readonly List<ParsedUpdate> AppliedWaitingForWorld = new();
    private static readonly Dictionary<string, string> ServerBases = new(StringComparer.OrdinalIgnoreCase);     // file -> SHA-256 of the server copy this editor knows ("" = none)

    private static void RegisterDesignClient(ZRpc rpc)
    {
        clientRpc = rpc;
        UpdateChunks.Reset();
        AwaitingCommit.Clear();
        AppliedWaitingForWorld.Clear();
        ServerBases.Clear();
        rpc.Register<ZPackage>(DesignUpdateRpc, (r, p) => ClientGuard(() => OnDesignUpdateChunk(rpc, p)));
        rpc.Register<ZPackage>(DesignCommitRpc, (r, p) => ClientGuard(() => OnDesignCommit(p)));
        rpc.Register<ZPackage>(DesignAbortRpc, (r, p) => ClientGuard(() => OnDesignAbort(p)));
        rpc.Register<ZPackage>(DesignStateRpc, (r, p) => ClientGuard(() => { bool on = p.ReadBool(); WorldConfigStore.SetServerDesignMode(on); BetterWorldsDirector.Log?.LogInfo("[DesignMode] The server " + (on ? "resumed" : "finished") + " design mode."); }));
        rpc.Register<ZPackage>(AdminUpload.Result, (r, p) => ClientGuard(() => OnUploadResult(p)));
        rpc.Register<ZPackage>(RegenOfferRpc, (r, p) => ClientGuard(() => OnRegenOffer(p)));
        RegisterAltClient();
    }

    /// <summary>Client (admin): the server finished rebuilding after this admin's global edit and says what regenerating would touch.</summary>
    internal static void OnRegenOffer(ZPackage pkg)
    {
        if (!WorldConfigStore.IsRemoteClient || !DesignMode.CanEdit) return;
        AreaSet? area = pkg.ReadBool() ? AreaSet.Read(pkg) : null;
        string modules = Sanitize(pkg.ReadString());
        var pv = new RegenPreview { Zones = pkg.ReadInt(), Objects = pkg.ReadLong(), LoadedZones = pkg.ReadInt(), LoadedObjects = pkg.ReadLong(), Seconds = pkg.ReadSingle(), Incomplete = pkg.ReadBool() };
        pv.ProtectedTotal = pkg.ReadInt(); pv.NearProtected = pkg.ReadInt(); pv.LocationInvalid = pkg.ReadInt();
        pv.MovedTotal = pkg.ReadInt();
        int n = pkg.ReadInt();
        if (n < 0 || n > 6) throw new InvalidDataException("bad moved-location count");
        for (int i = 0; i < n; i++) pv.Moved.Add((Sanitize(pkg.ReadString()), pkg.ReadSingle()));
        RegenCard? existing = RemoteRegenOffer;
        if (existing == null || existing.Result != 0) RemoteRegenOffer = new RegenCard { Area = area, Modules = modules, Remote = true, Preview = pv };
        else
        {
            existing.Area = existing.Area != null && area != null ? AreaSet.Union(existing.Area, area) : null;
            existing.Preview = pv;
            existing.Checked = false;
        }
        DesignMode.SetStatus("terrain rebuilt; you can regenerate the objects (see the design notice)");
    }

    private static void OnDesignUpdateChunk(ZRpc rpc, ZPackage pkg)
    {
        if (pkg.ReadInt() != Protocol) return;
        string session = pkg.ReadString();
        int index = pkg.ReadInt();
        int count = pkg.ReadInt();
        byte[] part = pkg.ReadByteArray();
        byte[]? blob = UpdateChunks.Feed(session, index, count, part, Now(), MaxUpdateBytes);
        if (blob == null) return;
        ParsedUpdate u = ParseUpdate(blob);
        if (!WorldConfigStore.ServerProfileReceived) { BetterWorldsDirector.Log?.LogInfo("[ProfileSync] A design update arrived before the profile; ignored."); return; }
        BetterWorldsDirector.Log?.LogInfo($"[ProfileSync] Design update #{u.Id} (v{u.Version}) from {u.Module}: {u.Names.Count} file(s), {u.Blobs.Count} blob(s).");
        AwaitingCommit.Clear();                                    // an older update that never completed is superseded: the server sends what it missed again
        if (!u.NeedsCommit) { ApplyParsed(u); return; }
        AwaitingCommit[u.Id] = u;
        StartUpdateTransfer(u, rpc);
    }

    private static ParsedUpdate ParseUpdate(byte[] blob)
    {
        byte[] raw = Inflate(blob, MaxInflatedProfileBytes);
        using var ms = new MemoryStream(raw, false);
        using var br = new BinaryReader(ms, Encoding.UTF8);
        if (br.ReadInt32() != Protocol) throw new InvalidDataException("incompatible design update");
        var u = new ParsedUpdate { Id = br.ReadInt32(), Version = br.ReadInt32(), Module = Sanitize(br.ReadString()), NeedsCommit = br.ReadBoolean() };
        byte flags = br.ReadByte();
        if ((flags & ~1) != 0) throw new InvalidDataException("a design update with flags this game does not know (" + flags + ")");      // never apply what it cannot read
        u.DataOnly = (flags & 1) != 0;
        if (br.ReadBoolean()) u.Area = AreaSet.Read(br);       // (an area that is not valid is the whole world)
        int n = br.ReadInt32();
        if (n < 0 || n > MaxSyncedFiles) throw new InvalidDataException("bad name count");
        for (int i = 0; i < n; i++)
        {
            string? name = CleanName(br.ReadString());
            if (name != null) u.Names.Add(name);
        }
        n = br.ReadInt32();
        if (n < 0 || n > MaxSyncedFiles) throw new InvalidDataException("bad entry count");
        for (int i = 0; i < n; i++)
        {
            string? name = CleanName(br.ReadString());      // names are used as paths below: anything that is not a plain file name is dropped (the bytes are still read past)
            bool wg = br.ReadBoolean();
            byte kind = br.ReadByte();
            if (kind == 0) { if (name != null) u.Entries.Add((name, wg, 0, null)); continue; }
            if (kind == 1)
            {
                int len = br.ReadInt32();
                if (len < 0 || len > ms.Length - ms.Position) throw new InvalidDataException("bad length for a file");
                byte[] data = br.ReadBytes(len);
                if (name != null) u.Entries.Add((name, wg, 1, data));
                continue;
            }
            if (kind != 2) throw new InvalidDataException("bad entry kind");
            int hl = br.ReadInt32();
            if (hl != 32 || hl > ms.Length - ms.Position) throw new InvalidDataException("bad hash length");
            byte[] sha = br.ReadBytes(hl);
            long length = br.ReadInt64();
            string blobKind = br.ReadString();
            if (name == null) continue;
            u.Blobs.Add(new BlobEntry { Name = name, Kind = blobKind, Sha = FileHash.Hex(sha), Length = length, AffectsWorldgen = wg });
            u.Entries.Add((name, wg, 2, null));
        }
        return u;
    }

    private static void StartUpdateTransfer(ParsedUpdate u, ZRpc rpc)
    {
        xfer?.Close();
        var hello = new HelloInfo();
        if (sentHello != null) foreach (string h in sentHello.Held) hello.Held.Add(h);
        foreach (string h in ClientCache.Hashes()) hello.Held.Add(h);
        foreach (var (sha, bytes) in ClientCache.Partials()) hello.Partials[sha] = bytes;
        xfer = u.Client = new XferClient(LinkFactory(rpc), ClientCache, LocalMapIndex.Candidates,
            (b, path) => u.Installed[b.Name] = path,
            why => Reject("BetterWorlds: the world update could not be taken: " + why), null, null, isJoin: false);
        xferIsJoin = false;
        xfer.Begin(u.Blobs, hello);
    }

    private static void OnDesignAbort(ZPackage pkg)
    {
        int id = pkg.ReadInt();
        if (!AwaitingCommit.TryGetValue(id, out ParsedUpdate? u)) return;
        AwaitingCommit.Remove(id);
        if (u.Client != null && ReferenceEquals(xfer, u.Client)) { xfer?.Close(); xfer = null; TransferProgress.Current.Reset(); }
        BetterWorldsDirector.Log?.LogInfo($"[ProfileSync] The server cancelled design update #{id}; it sends the changes again.");
    }

    private static void OnDesignCommit(ZPackage pkg)
    {
        int id = pkg.ReadInt();
        if (!AwaitingCommit.TryGetValue(id, out ParsedUpdate? u)) return;
        AwaitingCommit.Remove(id);
        if (u.Client == null || !u.Client.Done)
        {
            Reject("BetterWorlds: the server applied a world update this game had not finished receiving.");
            return;
        }
        ApplyParsed(u);
    }

    /// <summary>Installs the update as the server's copy (blobs included), then lets the modules republish and rebuilds terrain and biomes once the world is up. Confirms it to the server.</summary>
    private static void ApplyParsed(ParsedUpdate u)
    {
        foreach (var (name, wg, kind, data) in u.Entries)
        {
            // an unsent edit of this player to the same file is out of date now: the server's version wins
            if (Staged.TryGetValue(name, out StagedFile? sf) && !sf.Submitted)
            {
                Staged.Remove(name);
                DesignMode.SetStatus($"another editor changed {Sanitize(name)}; your pending change to it was dropped");
                BetterWorldsDirector.Log?.LogWarning($"[DesignMode] {Sanitize(name)} was changed by another editor before your pending change was sent; the server's version replaces it.");
            }
            if (kind == 1) { WorldConfigStore.ApplyServerFile(name, data, wg); ServerBases[name] = FileHash.Sha256Hex(data!); }
            else if (kind == 0) { WorldConfigStore.ApplyServerFile(name, null, wg); WorldConfigStore.RemoveServerBinary(name); ServerBases[name] = ""; }
            else if (kind == 2)
            {
                WorldConfigStore.AddServerBlob(name, wg);
                if (u.Installed.TryGetValue(name, out string? path)) WorldConfigStore.SetServerBinary(name, path);
                BlobEntry? be = u.Blobs.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
                if (be != null) ServerBases[name] = be.Sha;
            }
        }
        AppliedWaitingForWorld.Add(u);
        SendAck(u.Version);
    }

    private static void SendAck(int version)
    {
        try
        {
            IXferLink? link = AdminLink();
            if (link == null || !link.Connected) return;
            var pkg = new ZPackage();
            pkg.Write(version);
            link.Send(DesignAckRpc, pkg);
        }
        catch { /* the connection is going away */ }
    }

    private static void FinishAppliedUpdates()
    {
        if (AppliedWaitingForWorld.Count == 0 || !WorldConfigStore.InWorld) return;
        var list = AppliedWaitingForWorld.ToArray();
        AppliedWaitingForWorld.Clear();
        foreach (ParsedUpdate u in list)
        {
            foreach (string name in u.Names)
            {
                try { ModuleRegistry.DispatchExternalFileChanged(Path.Combine(WorldConfigStore.GlobalDir, name)); }
                catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] A module failed to republish {Sanitize(name)}: {ex.Message}"); }
            }
            if (u.DataOnly) BetterWorldsDirector.Log?.LogInfo($"[ProfileSync] Data-only update from {u.Module}: {u.Names.Count} file(s) installed, no terrain or biome rebuild.");
            else DesignMode.QueueClientRebuild(u.Module, u.Names, u.Area);
        }
    }

    // ------------------------------------------------------------------ client: a remote admin's edits

    private sealed class StagedFile
    {
        public byte[] Data = Array.Empty<byte>();
        public float At;
        public bool Submitted;
        // what this player's view of the file was before the first unconfirmed edit: put back when the server refuses
        public bool Wg;
        public bool IsBlob;
        public byte[]? PrevInline;
        public string? PrevPath;
    }

    private sealed class UploadJob
    {
        public string Module = "";
        public RegenChoice Choice;
        public bool WantOffer;           // a global edit: the server offers the regeneration (with its estimate) when its rebuild is done
        public bool Confirmed;
        public AreaSet? Area;
        public List<(string name, byte[] data)> Files = new();
    }

    private static readonly Dictionary<string, StagedFile> Staged = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<UploadJob> UploadJobs = new();
    private static AdminUploadState? currentUpload;
    private static bool uploaderRunning;

    /// <summary>The "zones with player builds" question of an upload the server held (shown by the studio / HUD); null when there is none.</summary>
    internal static ProtectedCard? RemoteProtectedCard;
    /// <summary>The "regenerate the objects too?" offer after this admin's global edit.</summary>
    internal static RegenCard? RemoteRegenOffer;

    internal static void DropRemotePrompts()
    {
        if (RemoteProtectedCard != null) RemoteProtectedCard.Result = 2;
        RemoteRegenOffer = null;
    }

    /// <summary>The SHA-256 of the server's copy of a file as this editor knows it ("" = none). Computed from the installed copy the first time, then kept up to date by updates and uploads.</summary>
    private static string ServerBaseFor(string name)
    {
        if (ServerBases.TryGetValue(name, out string? known)) return known;
        string sha = "";
        try
        {
            if (WorldConfigStore.IsInlineSyncExtension(name))
            {
                byte[]? d = WorldConfigStore.ReadBytes(name);
                if (d != null) sha = FileHash.Sha256Hex(d);
            }
            else
            {
                string? path = WorldConfigStore.ServerBinaryPath(name);
                if (path != null && File.Exists(path)) sha = FileHash.Sha256Hex(path) ?? "";
            }
        }
        catch { /* unknown base: "" makes the server say so if the file exists there */ }
        ServerBases[name] = sha;
        return sha;
    }

    /// <summary>
    /// A remote admin's module wrote a synced file in design mode. The write cannot reach the server's disk from here, so it becomes the admin's own view of the file
    /// (the editor sees what it edited) and waits to be uploaded (<see cref="SubmitAdminEdit"/>, or automatically after a moment). What the view was before is kept,
    /// so a refusal can put it back.
    /// </summary>
    internal static bool StageAdminWrite(string name, byte[] data)
    {
        try
        {
            string? why = DesignMode.CheckUploadName(name) ?? DesignMode.CheckUploadContent(name, data);
            if (why != null) { BetterWorldsDirector.Log?.LogWarning($"[DesignMode] '{Sanitize(name)}' was not staged for upload: {why}."); return false; }
            bool wg = WorldConfigStore.IsWorldgenFile(name);
            bool inline = WorldConfigStore.IsInlineSyncExtension(name);
            if (!Staged.TryGetValue(name, out StagedFile? sf))
            {
                ServerBaseFor(name);                                    // before the installed copy is replaced
                sf = new StagedFile { Wg = wg, IsBlob = !inline };
                if (inline) sf.PrevInline = WorldConfigStore.ReadBytes(name);
                else sf.PrevPath = WorldConfigStore.ServerBinaryPath(name);
                Staged[name] = sf;
            }
            if (inline)
            {
                WorldConfigStore.ApplyServerFile(name, data, wg);
            }
            else
            {
                string path = ClientCache.StoreBytes(name, name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "map" : "file", data);
                WorldConfigStore.AddServerBlob(name, wg);
                WorldConfigStore.SetServerBinary(name, path);
            }
            sf.Data = data;
            sf.At = Now();
            sf.Submitted = false;
            return true;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[DesignMode] Could not stage '{Sanitize(name)}': {ex.Message}");
            return false;
        }
    }

    /// <summary>Uploads the staged files named in <paramref name="files"/> (all unsubmitted ones if the list is empty) with the area they affect.</summary>
    internal static void SubmitAdminEdit(string module, List<string> files, AreaSet? area, bool regenerate = true)
    {
        var take = new List<(string name, byte[] data)>();
        foreach (var kv in Staged.ToArray())
        {
            if (kv.Value.Submitted) continue;
            if (files.Count > 0 && !files.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)) continue;
            kv.Value.Submitted = true;
            take.Add((kv.Key, kv.Value.Data));
        }
        if (take.Count == 0)
        {
            // the module said it changed something, but nothing of it was staged (a write that was refused, or nothing was written)
            DesignMode.SetStatus("nothing to upload: the edit changed no file this game could stage");
            BetterWorldsDirector.Log?.LogWarning($"[DesignMode] {Sanitize(module)} reported a change but no file is staged for upload (files named: {string.Join(", ", files.Take(6).Select(Sanitize))}).");
            return;
        }
        bool bounded = area != null && DesignZones.Count(area) <= DesignMode.LargeEditZones;
        var job = new UploadJob
        {
            Module = Sanitize(module),
            Area = area,
            Files = take,
            Choice = regenerate && bounded ? RegenChoice.Area : RegenChoice.None,
            WantOffer = regenerate && !bounded
        };
        UploadJobs.Enqueue(job);
        if (!uploaderRunning) { uploaderRunning = true; StartRoutine(UploaderRoutine()); }
    }

    private static void SubmitRegenRequest(RegenCard card, RegenChoice choice)
    {
        UploadJobs.Enqueue(new UploadJob { Module = Sanitize(card.Modules), Area = card.Area, Choice = choice, Confirmed = true });
        if (!uploaderRunning) { uploaderRunning = true; StartRoutine(UploaderRoutine()); }
    }

    /// <summary>The server refused (or the upload failed): every unconfirmed edit of this player is taken back and the modules re-read the server's version.</summary>
    private static void RollbackStaged(string why, AreaSet? area, bool wholeWorld)
    {
        var names = new List<string>();
        foreach (var kv in Staged.ToArray())
        {
            StagedFile sf = kv.Value;
            try
            {
                if (sf.IsBlob)
                {
                    if (sf.PrevPath != null) WorldConfigStore.SetServerBinary(kv.Key, sf.PrevPath);
                    else WorldConfigStore.RemoveServerBinary(kv.Key);
                }
                else WorldConfigStore.ApplyServerFile(kv.Key, sf.PrevInline, sf.Wg);
                names.Add(kv.Key);
            }
            catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[DesignMode] Could not put '{Sanitize(kv.Key)}' back: {ex.Message}"); }
        }
        Staged.Clear();
        UploadJobs.Clear();
        DesignMode.SetStatus("the server did not take the edit; it was undone here: " + why);
        BetterWorldsDirector.Log?.LogWarning($"[DesignMode] The server did not take the edit ({Sanitize(why)}); {names.Count} file(s) were put back to the server's version.");
        if (names.Count == 0) return;
        foreach (string name in names)
        {
            try { ModuleRegistry.DispatchExternalFileChanged(Path.Combine(WorldConfigStore.GlobalDir, name)); }
            catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] A module failed to republish {Sanitize(name)}: {ex.Message}"); }
        }
        DesignMode.QueueClientRebuild("(undo)", names, wholeWorld ? null : area);
    }

    private static IEnumerator UploaderRoutine()
    {
        try
        {
            while (UploadJobs.Count > 0)
            {
                IXferLink? link = AdminLink();
                if (link == null || !link.Connected) { UploadJobs.Clear(); yield break; }
                UploadJob job = UploadJobs.Dequeue();
                bool confirmed = job.Confirmed;
                var bases = job.Files.Select(f => ServerBaseFor(f.name)).ToList();
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    var state = currentUpload = new AdminUploadState();
                    string session = Guid.NewGuid().ToString("N");
                    DesignMode.SetStatus(job.Files.Count == 0 ? "asking the server to regenerate..." : $"uploading {job.Files.Count} file(s) to the server...");
                    var it = AdminUpload.Run(link, session, job.Module, job.Choice, confirmed, job.WantOffer, job.Area, job.Files, bases, state);
                    while (it.MoveNext()) yield return null;

                    if (state.Ok)
                    {
                        for (int i = 0; i < job.Files.Count; i++)
                        {
                            var (name, data) = job.Files[i];
                            ServerBases[name] = FileHash.Sha256Hex(data);
                            if (Staged.TryGetValue(name, out StagedFile? sf) && ReferenceEquals(sf.Data, data)) Staged.Remove(name);
                        }
                        DesignMode.SetStatus(job.Files.Count == 0 ? "the server is regenerating" : "the server applied the edit; it is being pushed to everyone");
                        break;
                    }
                    if (state.Kind == 1 && !confirmed && link.Connected)
                    {
                        // player builds in the area: the editor decides (the studio / HUD show the question)
                        var card = RemoteProtectedCard = new ProtectedCard { Text = state.Message, Total = state.ZonesTotal, Incomplete = state.Incomplete, Remote = true, Who = job.Module };
                        card.Zones.AddRange(state.Zones);
                        DesignMode.SetStatus("waiting for your confirmation: zones with player builds are in the edit area");
                        while (card.Result == 0 && link.Connected && !IsLeaving()) yield return null;
                        RemoteProtectedCard = null;
                        if (card.Result == 1) { confirmed = true; continue; }
                        RollbackStaged("you did not confirm the edit near player builds", job.Area, job.Area == null);
                        break;
                    }
                    BetterWorldsDirector.Log?.LogWarning($"[DesignMode] The server refused the edit from {job.Module}: {Sanitize(state.Message)}");
                    RollbackStaged(state.Message, job.Area, job.Area == null);
                    break;
                }
            }
        }
        finally
        {
            uploaderRunning = false;
            currentUpload = null;
            RemoteProtectedCard = null;
        }
    }

    /// <summary>The admin client's connection to the server (the offline tests replace it).</summary>
    internal static Func<IXferLink?> AdminLink = () => clientRpc == null ? null : LinkFactory(clientRpc);

    internal static void OnUploadResult(ZPackage pkg)
    {
        pkg.ReadString();
        bool ok = pkg.ReadBool();
        string message = pkg.ReadString();
        byte kind = pkg.ReadByte();
        AdminUploadState? st = currentUpload;
        if (st == null) return;
        st.Ok = ok;
        st.Message = SanitizeMessage(message);
        st.Kind = kind;
        if (kind == 1)
        {
            st.ZonesTotal = pkg.ReadInt();
            st.Incomplete = pkg.ReadBool();
            int n = pkg.ReadInt();
            if (n < 0 || n > 200) throw new InvalidDataException("bad zone count");
            for (int i = 0; i < n; i++) st.Zones.Add((pkg.ReadInt(), pkg.ReadInt()));
        }
        st.Answered = true;
    }

    internal static void RequestDesignState(bool on)
    {
        ZRpc? rpc = clientRpc;
        if (rpc == null || !rpc.IsConnected()) return;
        var pkg = new ZPackage();
        pkg.Write(on);
        rpc.Invoke(DesignSetRpc, pkg);
    }

    // ------------------------------------------------------------------ every frame / reset

    /// <summary>Main thread, every frame (called by <see cref="DesignMode.Pump"/>).</summary>
    internal static void PumpDesign()
    {
        float now = Now();
        PumpAlt(now);
        PumpServerDesign(now);
        // server: an upload that went quiet
        foreach (ServerPeer sp in ServerPeers.Values.ToList())
        {
            PumpUploadGates(sp);
            UploadReceiver? up = sp.Upload;
            if (up != null && now - up.LastActivity > 60f)
            {
                BetterWorldsDirector.Log?.LogWarning($"[DesignMode] The upload from {DescribePeer(sp.Rpc)} went quiet for 60 s; dropped.");
                ReplyUpload(sp, up.SessionId, false, "the upload stalled");
                sp.Upload = null;
            }
        }
        // client: staged files nobody reported get uploaded after a moment (no regeneration: the module did not say what area it changed)
        if (Staged.Count > 0 && WorldConfigStore.IsRemoteClient)
        {
            bool stale = false;
            foreach (var kv in Staged) if (!kv.Value.Submitted && now - kv.Value.At > 0.8f) { stale = true; break; }
            if (stale) SubmitAdminEdit("(studio)", new List<string>(), null, regenerate: false);
        }
        // client: the admin answered the regeneration offer
        RegenCard? offer = RemoteRegenOffer;
        if (offer != null && offer.Result != 0)
        {
            RemoteRegenOffer = null;
            if (offer.Result >= 2 && WorldConfigStore.IsRemoteClient && DesignMode.CanEdit)
                SubmitRegenRequest(offer, offer.Result == 2 ? RegenChoice.Loaded : RegenChoice.World);
            else DesignMode.SetStatus("terrain rebuilt; objects were left as they are");
        }
        FinishAppliedUpdates();
    }

    internal static void ResetDesign()
    {
        UpdateChunks.Reset();
        AwaitingCommit.Clear();
        AppliedWaitingForWorld.Clear();
        Staged.Clear();
        UploadJobs.Clear();
        ServerBases.Clear();
        currentUpload = null;
        RemoteProtectedCard = null;
        RemoteRegenOffer = null;
        ResetAlt();
        ResetWorldData();
        DataOnlyVersions.Clear();
        LastChanged.Clear();
        lastChangedOverflow = false;
        ChangeAreas.Clear();
        changeAreasFloor = 0;
        DesignVersion = 0;
    }
}
