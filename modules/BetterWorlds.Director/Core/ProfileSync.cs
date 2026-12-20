using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using BepInEx.Configuration;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Multiplayer profile sync and the world-data transfer back channel (contract section 6, audit C3; join protocol: JoinProtocol.Protocol). It follows Better Continents' join:
///
///   client  ZNet.OnNewConnection   -> Postfix: registers the RPCs and sends BetterWorlds_Hello (version, modules, worldgen-algorithm hash, the
///                                    SHA-256 of everything in its cache and of its own copies of the maps, partly received files it could resume)
///   server  ZNet.RPC_PeerInfo      -> Prefix HOLDS the client's PeerInfo (only when there is something to deliver; an identity or JSON-only world is
///                                    released on the spot, with zero delay) and runs one coroutine per joining client:
///                                    1. version / module check (kick, or warn-only)   2. the profile: JSON inline + the list of blobs (name, kind,
///                                    length, SHA-256)   3. a blob the client lists in its cache: "load id X from your cache"; every other blob: Start, then
///                                    128 KiB packets (CRC32 each) with the send-queue flow control and a 30 s stall timeout, the Steam send rate raised for
///                                    the transfer   4. wait for the client's Ready   5. run the real vanilla RPC_PeerInfo
///   client  verifies every packet and every blob (SHA-256), stores blobs in the content-addressed cache (atomic writes, LRU), installs each as the
///                                    server's copy for the session (WorldConfigStore.ReadBytes returns it), shows a progress bar, then sends Ready
///   client  RPC_PeerInfo           -> WorldGenerator.Initialize -> OnWorldConfigLoaded: everything is installed by then
///
/// "Blobs" are content-addressed (SHA-256), so a changed map moves alone and an unchanged one never moves twice. They are the synced binary files
/// (PNG maps) and whatever a module registers for the world with <see cref="WorldConfigStore.RegisterWorldBlob(string, string, bool, string)"/>.
/// Small JSON stays inline in the profile; live pushes of changed runtime JSON (BetterWorlds_ProfileFile) are unchanged. Blobs are frozen for the
/// session: if the host changes one mid-session its log says that clients must reconnect.
/// </summary>
internal static partial class ProfileSync
{
    internal const string RpcName = "BetterWorlds_Profile";
    internal const string FileRpcName = "BetterWorlds_ProfileFile";
    internal const string KickRpcName = "BetterWorlds_ProfileKick";
    private const int Protocol = JoinProtocol.Protocol;
    private const int ChunkBytes = 400 * 1024;           // well below the 512 KiB per-message limit
    private const int MaxProfileBytes = 64 * 1024 * 1024;        // received (compressed) bytes
    private const long MaxInflatedProfileBytes = 64L * 1024 * 1024;
    private const long MaxInflatedFileBytes = 16L * 1024 * 1024;
    private const int MaxSyncedFiles = 4096;
    private const float ChunkSetTimeoutSeconds = 20f;
    private const float KickDelaySeconds = 1.5f;

    private static ConfigEntry<bool>? requireMatchEntry;
    private static ConfigEntry<int>? transferRateEntry;
    private static ConfigEntry<int>? cacheMaxEntry;
    private static ConfigEntry<bool>? crossplayAdminsEntry;

    private static string? pendingMessage;
    private static readonly ChunkAssembler ProfileChunks = new();
    private static bool rejected;                        // the current connection's profile was refused: the vanilla PeerInfo must not run

    /// <summary>Starts a coroutine that outlives a connection (the offline tests replace it).</summary>
    internal static Func<IEnumerator, object?> StartRoutine = routine => BetterWorldsDirector.Instance?.StartCoroutine(routine);

    /// <summary>Binds <c>[Multiplayer]</c>. Called from the Director's Awake.</summary>
    internal static void Initialize(ConfigFile config)
    {
        requireMatchEntry = config.Bind("Multiplayer", "RequireMatchingClients", true,
            "Server side. When a world's profile changes terrain (lands / mountains / oceans inputs present), every connecting player must run the same BetterWorlds " +
            "worldgen modules. true = players who don't (including vanilla and older BetterWorlds clients) are removed with a reason; false = warn-only: the server log names them " +
            "but nobody is removed (their terrain will probably not match). Worlds with no BetterWorlds terrain input are always joinable by anyone.");
        transferRateEntry = config.Bind("Multiplayer", "MapTransferRateKBps", 3072,
            new ConfigDescription("Server side. Steam send rate (KB/s) for ONE joining player while the world's maps are sent to them; it is put back to Valheim's 150 KB/s afterwards. " +
                                  "0 = leave Valheim's own rate (a 30 MB map then takes over 3 minutes). Only Steam connections can be raised (not crossplay).",
                new AcceptableValueRange<int>(0, 102400)));
        crossplayAdminsEntry = config.Bind("Multiplayer", "AllowCrossplayDesignAdmins", false,
            "Server side. Admins who are connected through crossplay (PlayFab) may edit the world in design mode. Off by default: a crossplay connection's identity is sent by the client itself, " +
            "so it cannot prove it is the admin it claims to be. Steam connections are always allowed (after they have joined).");
        cacheMaxEntry = config.Bind("Multiplayer", "MapCacheMaxMB", 1024,
            new ConfigDescription("Client side. How much disk the downloaded world maps may use (Valheim save data / BetterWorlds / cache). Least recently used files go first; files of the world you are in never do.",
                new AcceptableValueRange<int>(64, 65536)));
    }

    /// <summary>Tests.</summary>
    internal static bool? CrossplayAdminsOverride;

    /// <summary>Design uploads and design-mode switching from crossplay (PlayFab) connections. Their "host name" is an id the client sends itself, so an admin's id can be claimed
    /// by anyone who knows it; off unless the server owner accepts that.</summary>
    internal static bool AllowCrossplayDesignAdmins => CrossplayAdminsOverride ?? crossplayAdminsEntry?.Value ?? false;

    internal static bool RequireMatchingClients => requireMatchEntry?.Value ?? true;

    /// <summary>
    /// A game that does not match the server's BetterWorlds is refused: when [Multiplayer] RequireMatchingClients says so, and ALWAYS for a world whose size is not vanilla's (a game that does not know
    /// sizes would build a 21 km world over a 60 km one: the setting that tolerates a mismatch does not apply to it).
    /// </summary>
    internal static bool NeedMatch => RequireMatchingClients || !WorldConfigStore.ActiveGeometry.IsVanilla;
    internal static int TransferRateKBps => transferRateEntry?.Value ?? 3072;
    internal static long CacheCapBytes => (long)(cacheMaxEntry?.Value ?? 1024) * 1024 * 1024;

    // ------------------------------------------------------------------ the profile (server)

    private sealed class Prepared
    {
        public byte[] Blob = Array.Empty<byte>();
        public bool WorldgenActive;
        public string AlgoHash = "";
        public List<ModInfo> Mods = new();
        public List<BlobEntry> Blobs = new();
    }

    /// <summary>Bumped whenever something a profile contains may have changed (a synced file, a blob, the design flag, the world). The prepared profile is rebuilt then.</summary>
    internal static int DataVersion;
    private static Prepared? preparedCache;
    private static int preparedVersion = -1;
    private static bool preparedRequire;
    private static Summary? summaryCache;
    private static int summaryVersion = -1;

    internal static void InvalidatePrepared()
    {
        DataVersion++;
        if (preparedCache != null) { ServedStore.Release(preparedCache.Blobs); preparedCache = null; }
        summaryCache = null;
    }

    /// <summary>The cheap facts the join decision needs (does the profile change terrain? how many blobs?): file existence only, no hashing, no compression.</summary>
    private sealed class Summary { public bool WorldgenActive; public int BlobCount; public List<string> RequiredModules = new(); }

    private static Summary Summarize()
    {
        if (summaryCache != null && summaryVersion == DataVersion) return summaryCache;
        var sum = new Summary();
        var (wbCount, wbWorldgen) = WorldConfigStore.WorldBlobInfo(out HashSet<string> wbNames);
        sum.BlobCount += wbCount;
        if (wbWorldgen) sum.WorldgenActive = true;
        sum.RequiredModules = WorldConfigStore.JoinRequiredModules();
        foreach (var kv in WorldConfigStore.SyncedFiles)
        {
            if (wbNames.Contains(kv.Key)) continue;
            if (WorldConfigStore.IsInlineSyncExtension(kv.Key))
            {
                if (kv.Value && WorldConfigStore.Exists(kv.Key) && !AloneNoWorldgen(kv.Key)) sum.WorldgenActive = true;
                continue;
            }
            string? path = WorldConfigStore.ResolveReadFullPath(kv.Key);
            long len = 0;
            try { if (path != null) { var fi = new FileInfo(path); len = fi.Exists ? fi.Length : 0; } } catch { }
            if (len <= 0 || len > Xfer.MaxBlobBytes) continue;
            sum.BlobCount++;
            if (kv.Value) sum.WorldgenActive = true;
        }
        summaryCache = sum;
        summaryVersion = DataVersion;
        return sum;
    }

    private static Prepared GetPrepared()
    {
        if (preparedCache != null && preparedVersion == DataVersion && preparedRequire == NeedMatch) return preparedCache;
        Prepared p = Prepare();
        ServedStore.Hold(p.Blobs);
        preparedCache = p;
        preparedVersion = DataVersion;
        preparedRequire = NeedMatch;
        return p;
    }

    /// <summary>Hashes the big synced files on a worker so a join never waits for a SHA-256 on the main thread (at world load, after a write).</summary>
    internal static void WarmHashes()
    {
        try
        {
            var paths = new List<string>();
            foreach (var kv in WorldConfigStore.SyncedFiles)
            {
                if (WorldConfigStore.IsInlineSyncExtension(kv.Key)) continue;
                string? path = WorldConfigStore.ResolveReadFullPath(kv.Key);
                if (path != null && File.Exists(path)) paths.Add(path);
            }
            if (paths.Count == 0) return;
            System.Threading.Tasks.Task.Run(() => { foreach (string p in paths) FileHash.Sha256(p); });
        }
        catch { /* best effort */ }
    }

    /// <summary>
    /// A worldgen file that alone is no reason to refuse a game without BetterWorlds' worldgen: world.json at the vanilla size (a game that knows nothing of sizes builds the same world), and
    /// maps_worldgen.json (0.11.2: written for EVERY world; each of its rules acts only through another worldgen file, which marks the world by itself, or on the host alone, as the twin guard does).
    /// </summary>
    private static bool AloneNoWorldgen(string name)
        => (WorldConfigStore.IsWorldSizeFile(name) && WorldConfigStore.ActiveGeometry.IsVanilla)
           || name.Equals(Maps.MapsWorldFlags.FileName, StringComparison.OrdinalIgnoreCase);

    private static Prepared Prepare()
    {
        var p = new Prepared { Mods = JoinProtocol.LocalModules() };
        p.AlgoHash = JoinProtocol.WorldgenHash(JoinProtocol.WorldgenVersion, p.Mods);
        List<BlobEntry> worldBlobs = WorldConfigStore.ResolveWorldBlobs();
        var blobNames = new HashSet<string>(worldBlobs.Select(b => b.Name), StringComparer.OrdinalIgnoreCase);

        using var raw = new MemoryStream();
        using (var gz = new GZipStream(raw, CompressionMode.Compress, true))
        using (var bw = new BinaryWriter(gz, Encoding.UTF8))
        {
            bw.Write(Protocol);
            bw.Write(BetterWorldsDirector.Version);
            bw.Write(WorldConfigStore.ActiveWorldKey ?? "");
            bw.Write(BetterWorldsDirector.BC_LegacyMode);       // the world's frozen BC Legacy mode: the client must generate terrain the same way
            bw.Write(DesignMode.Active);                        // the world is in design mode: an admin's studio is editable

            var names = WorldConfigStore.SyncedFiles.Keys.Where(n => !blobNames.Contains(n)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            var body = new MemoryStream();
            using (var fw = new BinaryWriter(body, Encoding.UTF8, true))
            {
                fw.Write(names.Count + worldBlobs.Count);
                foreach (string name in names)
                {
                    bool worldgen = WorldConfigStore.SyncedFiles[name];
                    fw.Write(name);
                    fw.Write(worldgen);
                    if (WorldConfigStore.IsInlineSyncExtension(name))
                    {
                        byte[]? data = WorldConfigStore.ReadBytes(name);
                        if (data == null) { fw.Write((byte)0); continue; }
                        fw.Write((byte)1);
                        fw.Write(data.Length);
                        fw.Write(data);
                        if (worldgen && !AloneNoWorldgen(name)) p.WorldgenActive = true;
                    }
                    else
                    {
                        // Big rasters are copied into the served store (hashed while copied): every transfer streams from that immutable copy, never from the live file.
                        string? path = WorldConfigStore.ResolveReadFullPath(name);
                        BlobEntry? snap = null;
                        if (path != null)
                        {
                            long length = 0;
                            try { var fi = new FileInfo(path); length = fi.Exists ? fi.Length : 0; } catch { }
                            if (length > Xfer.MaxBlobBytes)
                                BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] '{name}' is {length / (1024 * 1024)} MiB, larger than the {Xfer.MaxBlobBytes / (1024 * 1024)} MiB limit for world data; it is not synced.");
                            else if (length > 0)
                                snap = ServedStore.Snapshot(path, name, name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "map" : "file", worldgen);
                        }
                        if (snap == null) { fw.Write((byte)0); continue; }
                        WriteBlobEntryBody(fw, snap);
                        p.Blobs.Add(snap);
                        if (worldgen) p.WorldgenActive = true;
                    }
                }
                foreach (BlobEntry b in worldBlobs)
                {
                    // (the name and flag precede the kind byte, like every entry)
                    WriteBlobEntry(fw, b);
                    p.Blobs.Add(b);
                    if (b.AffectsWorldgen) p.WorldgenActive = true;
                }
            }

            // Verification block: known only after the files were looked at (worldgen ACTIVE = at least one worldgen input exists in this profile).
            bw.Write(NeedMatch);                                // a world of another size is never "warn only"
            bw.Write(p.WorldgenActive || !WorldConfigStore.ActiveGeometry.IsVanilla);
            bw.Write(p.AlgoHash);
            bw.Write(p.Mods.Count);
            foreach (ModInfo m in p.Mods)
            {
                bw.Write(m.Id);
                bw.Write(m.Version);
                bw.Write(m.Enabled);
            }
            byte[] bodyBytes = body.ToArray();
            bw.Write(bodyBytes.Length);
            bw.Write(bodyBytes);
        }
        p.Blob = raw.ToArray();
        return p;
    }

    private static void WriteBlob(BinaryWriter fw, string name, string kind, byte[] hash, long length)
    {
        fw.Write((byte)2);
        fw.Write(hash.Length);
        fw.Write(hash);
        fw.Write(length);
        fw.Write(kind);
    }

    private static byte[] ShaBytes(BlobEntry b)
    {
        byte[] hash = new byte[32];
        for (int i = 0; i < 32; i++) hash[i] = Convert.ToByte(b.Sha.Substring(i * 2, 2), 16);
        return hash;
    }

    /// <summary>The blob part of an entry whose name and flag were written already.</summary>
    private static void WriteBlobEntryBody(BinaryWriter fw, BlobEntry b) => WriteBlob(fw, b.Name, b.Kind, ShaBytes(b), b.Length);

    private static void WriteBlobEntry(BinaryWriter fw, BlobEntry b)
    {
        fw.Write(b.Name);
        fw.Write(b.AffectsWorldgen);
        byte[] hash = new byte[32];
        for (int i = 0; i < 32; i++) hash[i] = Convert.ToByte(b.Sha.Substring(i * 2, 2), 16);
        WriteBlob(fw, b.Name, b.Kind, hash, b.Length);
    }

    /// <summary>The blob of the active profile plus what it says (kept for tests and tools).</summary>
    internal static byte[] BuildBlob(out bool worldgenActive, out string algoHash, out List<ModInfo> mods)
    {
        Prepared p = Prepare();
        worldgenActive = p.WorldgenActive;
        algoHash = p.AlgoHash;
        mods = p.Mods;
        return p.Blob;
    }

    /// <summary>SHA-256 of a file, streamed and cached until its size or last-write time changes. Null if unreadable.</summary>
    internal static byte[]? HashFile(string path) => FileHash.Sha256(path);

    // ------------------------------------------------------------------ server

    private sealed class ServerPeer
    {
        public ZRpc Rpc = null!;
        public IXferLink Link = null!;
        public readonly ServerPeerState State = new();
        public Prepared? Prepared;
        public bool JoinRunning;
        public bool ProfileSent;
        public bool JoinDone;                       // set once the vanilla PeerInfo accepted the player (a cache; the live check is PeerAccepted)
        public long HeldUid;                        // the UID of a held join (counted against capacity and against a second join of the same player)
        public int PreparedVersion;                 // design version the join's profile was built at
        public bool PreparedHeld;                   // this peer holds the blobs of Prepared in the served store until its join ends

        // design updates (ProfileSync.Design.cs)
        public UpdateRequest? PendingRequest;       // changes not sent yet: ONE request, later changes are merged into it (never a queue of stale updates)
        public bool UpdateRunning;
        public float RetryAt;                       // a failed build / transfer / a missing coroutine host: try again then
        public int Failures;                        // consecutive failed deliveries
        public int CoveredVersion;                  // the newest design version that is in a request, in flight or sent
        public int AckedVersion;                    // the newest design version the client confirmed applying
        public int LastSentVersion;
        public float LastSentAt;
        public int ResyncTries;
        public int CrossplayAuth;                   // 0 unknown, 1 pending, 2 authenticated, 3 refused (PlayFab connections only)
        public readonly List<float> Refusals = new();
        public UploadReceiver? Upload;
        public float UploadStartedAt;
        public readonly List<float> UploadTimes = new();

        // alt-biome agreement (ProfileSync.AltBiomes.cs)
        public (int Grid, int Assignment)? AltTheirs;     // the client's last pair, waiting to be compared
        public (int Grid, int Assignment) AltLogged;      // the pair already logged for this client
        public float AltCheckAt;
        public int AltRechecks;
        public readonly List<float> AltMessages = new();
    }

    private static readonly Dictionary<object, ServerPeer> ServerPeers = new();   // keyed by the connection (the ZRpc; a stand-in in the offline tests)
    private static readonly List<(ZRpc rpc, float at)> PendingDisconnects = new();

    /// <summary>Server: register the join handlers on a new connection.</summary>
    internal static void RegisterServer(ZNet znet, ZNetPeer peer)
    {
        try
        {
            if (znet == null || !znet.IsServer() || peer?.m_rpc == null) return;
            var sp = new ServerPeer { Rpc = peer.m_rpc, Link = new ZRpcLink(peer.m_rpc), PreparedVersion = DesignVersion, CoveredVersion = DesignVersion, AckedVersion = DesignVersion };
            ServerPeers[peer.m_rpc] = sp;
            peer.m_rpc.Register<ZPackage>(Xfer.Hello, (rpc, pkg) => OnHello(sp, pkg));
            peer.m_rpc.Register<ZPackage>(Xfer.Skip, (rpc, pkg) => Guard(() => sp.State.OnSkip(pkg.ReadString())));
            peer.m_rpc.Register<ZPackage>(Xfer.Need, (rpc, pkg) => Guard(() => sp.State.OnNeed(pkg.ReadString())));
            peer.m_rpc.Register<ZPackage>(Xfer.Ready, (rpc, pkg) => sp.State.Ready = true);
            peer.m_rpc.Register<ZPackage>(Xfer.Failed, (rpc, pkg) => Guard(() => sp.State.ClientFailure = pkg.ReadString()));
            RegisterDesignServer(sp);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ProfileSync] Could not register the join RPCs: {ex}");
        }
    }

    private static void Guard(Action a)
    {
        try { a(); }
        catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] Bad message from a client: {ex.Message}"); }
    }

    private static void OnHello(ServerPeer sp, ZPackage pkg)
    {
        try
        {
            HelloInfo h = HelloInfo.Read(pkg);
            sp.State.Hello = h;
            BetterWorldsDirector.Log?.LogInfo($"[ProfileSync] {DescribePeer(sp.Rpc)} runs BetterWorlds {Sanitize(h.Director)} (join protocol {h.Protocol}); its cache lists {h.Held.Count} file(s), {h.Partials.Count} partly received.");
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] Bad hello from a client: {ex.Message}");
        }
    }

    /// <summary>
    /// Server: the connection's "PeerInfo" handler (<c>Patch_ZRpc_Register_PeerInfo</c>). Runs <paramref name="vanilla"/> (ZNet.RPC_PeerInfo with every mod's
    /// patches) now, or holds this client's join while its world data is delivered and runs it once on the release; never for a refused or removed join.
    /// </summary>
    internal static void OnPeerInfo(ZNet znet, ZRpc rpc, ZPackage pkg, Action vanilla)
    {
        if (!HoldOrPass(znet, rpc, pkg, vanilla)) return;
        pkg.SetPos(0);
        vanilla();
    }

    /// <summary>True: run the vanilla handler now. False: this client's join is held (<see cref="ReleasePeerInfo"/> runs it later), refused or removed.</summary>
    private static bool HoldOrPass(ZNet znet, ZRpc rpc, ZPackage pkg, Action vanilla)
    {
        try
        {
            if (znet == null || !znet.IsServer() || rpc == null) return true;
            if (!ServerPeers.TryGetValue(rpc, out ServerPeer? peer)) return true;
            if (WorldConfigStore.IsLegacyWorld) return true;            // a Better Continents world: no profile, no blobs, BetterWorlds stays out (BC10 has its own back channel)
            if (peer.JoinRunning) return false;                         // a second PeerInfo while the first is held: dropped
            if (!PassesVanillaGate(znet, rpc, pkg, peer)) return true;  // vanilla refuses them (wrong password, banned, full...) before any data is sent

            peer.PreparedVersion = peer.CoveredVersion = peer.AckedVersion = DesignVersion;
            Summary sum = Summarize();
            List<ModInfo> mods = JoinProtocol.LocalModules();
            string algoHash = JoinProtocol.WorldgenHash(JoinProtocol.WorldgenVersion, mods);
            // A world of another size cannot be played by a game that does not know sizes (no BetterWorlds, or an older one): the setting that tolerates a mismatch does not apply to it.
            JoinVerdict verdict = JoinProtocol.Decide(peer.State.Hello, sum.WorldgenActive || !WorldConfigStore.ActiveGeometry.IsVanilla, NeedMatch, BetterWorldsDirector.Version,
                algoHash, mods, sum.BlobCount, out string reason, sum.RequiredModules, BiomeHost.BuBridge.ServerWorldHasState());
            string who = DescribePeer(rpc);

            if (verdict == JoinVerdict.Kick)
            {
                BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] Removing {who}: {Sanitize(reason)}.");
                DropPeer(rpc, who, JoinProtocol.KickText(reason), ZNet.ConnectionStatus.ErrorVersion);
                return false;
            }
            if (reason.Length > 0)
                BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] {who}: {Sanitize(reason)}. " +
                    (sum.WorldgenActive ? "[Multiplayer] RequireMatchingClients is false, so the player stays; their terrain will probably not match this world." : "This world has no BetterWorlds terrain input, so the player stays."));

            Prepared? prepared = null;
            if (verdict == JoinVerdict.Transfer)
            {
                prepared = peer.Prepared = GetPrepared();        // the heavy part (compression, hashes) only for a join that really transfers
                if (prepared.Blobs.Count == 0) verdict = JoinVerdict.Release;
            }
            if (verdict == JoinVerdict.Release)
                return true;                                            // nothing to deliver: no delay; the profile goes out with the normal PeerInfo (the player counts as joined once vanilla accepted it)

            ServedStore.Hold(prepared!.Blobs);                          // the copies this join streams from stay until it ends, whatever the host edits meanwhile
            peer.PreparedHeld = true;

            peer.JoinRunning = true;
            HeldUids.Add(peer.HeldUid);
            var args = new JoinArgs
            {
                Link = peer.Link,
                State = peer.State,
                Blobs = prepared!.Blobs,
                Who = who,
                SendProfilePaced = sr => PacedProfile(peer, prepared, sr),
                Release = () => ReleasePeerInfo(rpc, pkg, peer, vanilla),
                Kick = why => DropPeer(rpc, who, "BetterWorlds: the world data could not be delivered: " + why + ". Reconnect to try again.", ZNet.ConnectionStatus.ErrorConnectFailed),
                Open = OpenBlob,
                Log = msg => BetterWorldsDirector.Log?.LogInfo("[MapTransfer] " + msg),
                EndpointKey = EndpointOf(rpc),
                RateBytesPerSecond = SteamSendRate.ExpectedRate(rpc)
            };
            if (StartRoutine(JoinRoutine(peer, args)) == null)
            {
                // nothing can run the transfer (the Director is gone): do not hold the player forever
                peer.JoinRunning = false;
                HeldUids.Remove(peer.HeldUid);
                ReleasePreparedHold(peer);
                return true;
            }
            return false;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ProfileSync] Join handling failed, letting vanilla continue: {ex}");
            return true;
        }
    }

    private static readonly HashSet<long> HeldUids = new();

    private static IEnumerator JoinRoutine(ServerPeer peer, JoinArgs args)
    {
        try
        {
            IEnumerator it = ServerJoin.RunSafe(args, new JoinResult());
            while (it.MoveNext()) yield return null;
        }
        finally { ReleasePreparedHold(peer); }
    }

    private static void ReleasePreparedHold(ServerPeer peer)
    {
        if (!peer.PreparedHeld) return;
        peer.PreparedHeld = false;
        if (peer.Prepared != null) ServedStore.Release(peer.Prepared.Blobs);
    }

    /// <summary>Vanilla's own checks, made before anything is sent (see <see cref="JoinGate"/>).</summary>
    private static bool PassesVanillaGate(ZNet znet, ZRpc rpc, ZPackage original, ServerPeer peer)
    {
        ZNetPeer? zp = znet.GetPeer(rpc);
        if (zp == null) return false;
        var env = new GateEnv
        {
            IsAllowed = (host, name) => znet.IsAllowed(host, name),
            PlayerCount = () => znet.GetNrOfPlayers(),
            HeldCount = ServerPeers.Values.Count(sp => sp.JoinRunning && sp != peer),
            HeldUids = HeldUids,
            IsConnected = uid => znet.IsConnected(uid),
            ServerPassword = ZNet.m_serverPassword,
            SecretKeyOk = SecretKeyOk,
            HostName = zp.m_socket.GetHostName()
        };
        bool ok = JoinGate.Check(original, env, out long uid, out string reason);
        if (ok) peer.HeldUid = uid;
        else BetterWorldsDirector.Log?.LogInfo($"[ProfileSync] {DescribePeer(rpc)} will be refused by the server (vanilla says: {reason}); nothing is sent to them.");
        return ok;
    }

    private static bool SecretKeyOk(string secret)
    {
        try { return Splatform.PlatformManager.DistributionPlatform?.MatchmakingProvider?.SecretKeyOk(secret) == true; }
        catch { return false; }
    }

    private static void ReleasePeerInfo(ZRpc rpc, ZPackage pkg, ServerPeer peer, Action vanilla)
    {
        peer.JoinRunning = false;
        if (!rpc.IsConnected()) return;
        try
        {
            pkg.SetPos(0);
            vanilla();                            // ZNet.RPC_PeerInfo with every mod's patches, its first and only run for this join
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ProfileSync] The held PeerInfo failed: {ex}");
        }
        finally
        {
            HeldUids.Remove(peer.HeldUid);
        }
        // the vanilla handler may have refused the player after all (wrong password through some path the gate did not see, full server...)
        ZNetPeer? zp = ZNet.instance?.GetPeer(rpc);
        peer.JoinDone = zp != null && zp.IsReady();      // edits made while this player was joining reach it from the pump (PumpDesign: CoveredVersion < DesignVersion)
    }

    /// <summary>The bytes of a blob for streaming; null if it changed since the profile was built (the join then ends with a message).</summary>
    private static Stream? OpenBlob(BlobEntry b)
    {
        try
        {
            if (b.Bytes != null) return new MemoryStream(b.Bytes, false);
            if (b.Path == null) return null;
            var fi = new FileInfo(b.Path);
            if (!fi.Exists || fi.Length != b.Length) return null;
            // An immutable copy (the served store) never changes under a transfer; a live file is only trusted while its time stamp is what the profile saw.
            if (!b.Immutable && fi.LastWriteTimeUtc.Ticks != b.MtimeTicks) return null;
            return new FileStream(b.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] Could not open '{b.Name}': {ex.Message}");
            return null;
        }
    }

    /// <summary><c>ZNet.SendPeerInfo</c> prefix, server side only: the profile goes out right before the vanilla PeerInfo, unless the held join already sent it.</summary>
    internal static void SendProfile(ZNet znet, ZRpc rpc)
    {
        try
        {
            if (znet == null || !znet.IsServer() || rpc == null) return;
            if (WorldConfigStore.IsLegacyWorld) return;
            if (!ServerPeers.TryGetValue(rpc, out ServerPeer? peer) || peer.State.Hello == null) return;   // vanilla / older client: nothing to send it
            if (peer.ProfileSent) { peer.ProfileSent = false; return; }
            SendPrepared(peer);
            peer.ProfileSent = false;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ProfileSync] Could not send the profile: {ex}");
        }
    }

    private static IEnumerator PacedProfile(ServerPeer peer, Prepared prepared, SendResult sr)
    {
        var it = XferSender.SendChunkedPaced(peer.Link, RpcName, prepared.Blob, Protocol, ChunkBytes, sr);
        while (it.MoveNext()) yield return null;
        if (sr.Done)
        {
            peer.ProfileSent = true;
            BetterWorldsDirector.Log?.LogInfo($"[ProfileSync] Sent profile ({prepared.Blobs.Count} blob(s), {prepared.Blob.Length / 1024} KiB, worldgen {(prepared.WorldgenActive ? "ACTIVE" : "identity")}) to {DescribePeer(peer.Rpc)}.");
        }
    }

    /// <summary>The address part of an endpoint ("1.2.3.4:2456" -> "1.2.3.4"): one streaming join per address.</summary>
    private static string EndpointOf(ZRpc rpc)
    {
        string ep = SafeEndPoint(rpc);
        int colon = ep.LastIndexOf(':');
        return colon > 0 && ep.IndexOf(':') == colon ? ep.Substring(0, colon) : ep;
    }

    /// <summary>Client-controlled text (player names, module names, versions) as it may be logged: control characters replaced, length capped.</summary>
    internal static string Sanitize(string? text) => SanitizeCore(text, 64);

    /// <summary>A message from the other side that is shown to a person (an upload refusal): control characters replaced, 300 characters at most.</summary>
    internal static string SanitizeMessage(string? text) => SanitizeCore(text, 300);

    private static string SanitizeCore(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(Math.Min(text!.Length, max));
        foreach (char c in text)
        {
            if (sb.Length >= max) { sb.Append("..."); break; }
            sb.Append(char.IsControl(c) ? '?' : c);
        }
        return sb.ToString();
    }

    private static void SendPrepared(ServerPeer peer)
    {
        Prepared prepared = peer.Prepared ??= GetPrepared();
        byte[] blob = prepared.Blob;
        int count = SendChunked(peer.Link, RpcName, blob);
        peer.ProfileSent = true;
        BetterWorldsDirector.Log?.LogInfo($"[ProfileSync] Sent profile ({WorldConfigStore.SyncedFiles.Count} synced file(s), {prepared.Blobs.Count} blob(s), {blob.Length / 1024} KiB in {count} message(s), worldgen {(prepared.WorldgenActive ? "ACTIVE" : "identity")}) to {DescribePeer(peer.Rpc)}.");
    }

    private static string SafeEndPoint(ZRpc rpc)
    {
        try { return rpc.GetSocket().GetEndPointString(); } catch { return "peer"; }
    }

    private static string DescribePeer(ZRpc rpc)
    {
        try
        {
            ZNetPeer? peer = ZNet.instance != null ? ZNet.instance.GetPeer(rpc) : null;
            string name = peer != null ? Sanitize(peer.m_playerName) : "";
            return string.IsNullOrEmpty(name) ? SafeEndPoint(rpc) : $"{name} ({SafeEndPoint(rpc)})";
        }
        catch
        {
            return "a player";
        }
    }

    /// <summary>Tells a client why (BetterWorlds clients show the text, vanilla ones a generic error), then disconnects it after a moment so the messages arrive.</summary>
    private static void DropPeer(ZRpc rpc, string who, string message, ZNet.ConnectionStatus status)
    {
        try
        {
            rpc.Invoke(KickRpcName, message);
            rpc.Invoke("Error", (int)status);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] Could not tell {who} why: {ex.Message}");
        }
        lock (PendingDisconnects) PendingDisconnects.Add((rpc, Now() + KickDelaySeconds));
    }

    /// <summary><c>ZNet.Disconnect</c> postfix.</summary>
    internal static void OnPeerDisconnected(ZNet znet, ZNetPeer peer)
    {
        try
        {
            if (peer == null) return;
            if (znet != null && znet.IsServer())
            {
                if (peer.m_rpc != null)
                {
                    if (ServerPeers.TryGetValue(peer.m_rpc, out ServerPeer? gone)) { HeldUids.Remove(gone.HeldUid); ReleasePreparedHold(gone); gone.PendingRequest = null; }
                    ServerPeers.Remove(peer.m_rpc);
                }
            }
            else if (peer.m_server)
            {
                xfer?.Close();
                xfer = null;
                TransferProgress.Current.Reset();
                clientCache?.ClearInUse();
                clientCache?.Flush();
                ResetDesign();
            }
        }
        catch { /* best effort */ }
    }

    private static void PumpDisconnects()
    {
        lock (PendingDisconnects)
        {
            if (PendingDisconnects.Count == 0) return;
            float now = Now();
            ZNet? znet = ZNet.instance;
            for (int i = PendingDisconnects.Count - 1; i >= 0; i--)
            {
                var (rpc, at) = PendingDisconnects[i];
                if (znet == null || !rpc.IsConnected()) { PendingDisconnects.RemoveAt(i); continue; }
                if (now < at) continue;
                ZNetPeer? peer = znet.GetPeer(rpc);
                if (peer != null) znet.Disconnect(peer);
                PendingDisconnects.RemoveAt(i);
            }
        }
    }

    // ------------------------------------------------------------------ server: live updates of runtime files

    private static readonly HashSet<string> PendingPush = new(StringComparer.OrdinalIgnoreCase);
    private static float pushDue;
    private static readonly Dictionary<string, float> LastFrozenWarning = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A synced file was written on this machine (store write or an external edit). A runtime JSON is pushed to connected clients after a short debounce; terrain inputs and blobs are frozen for the session.</summary>
    internal static void NotifyWritten(string name)
    {
        try
        {
            if (!WorldConfigStore.IsSynced(name)) return;
            InvalidatePrepared();
            if (!WorldConfigStore.IsInlineSyncExtension(name)) WarmHashes();
            if (WorldConfigStore.IsWorldgenFile(name) || !WorldConfigStore.IsInlineSyncExtension(name))
            {
                if (!DesignMode.Active) WarnFrozen(name);        // in design mode the module reports the change (DesignMode.NotifyWorldgenChanged), which pushes it
                return;
            }
            if (!IsServerWithPeers()) return;
            lock (PendingPush) { PendingPush.Add(name); pushDue = Now() + 0.6f; }
        }
        catch { /* best effort */ }
    }

    /// <summary>A registered world blob was invalidated (its content changed).</summary>
    internal static void NotifyBlobChanged(string name)
    {
        try
        {
            InvalidatePrepared();
            if (DesignMode.Active) BetterWorldsDirector.Log?.LogInfo($"[ProfileSync] World blob '{name}' changed. Call DesignMode.NotifyWorldgenChanged with its name to push it to the connected players.");
            else WarnFrozen(name);
        }
        catch { /* best effort */ }
    }

    private static void WarnFrozen(string name)
    {
        if (!IsServerWithPeers()) return;
        float now = Now();
        lock (LastFrozenWarning)
        {
            if (LastFrozenWarning.TryGetValue(name, out float at) && now - at < 5f) return;
            LastFrozenWarning[name] = now;
        }
        BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] '{name}' changed while players are connected. World data is frozen for the session: connected players keep the version they joined with and must reconnect to get the new one.");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static bool IsServerWithPeers()
    {
        ZNet? z = ZNet.instance;
        return z != null && z.IsServer() && z.GetPeers().Count > 0;
    }

    /// <summary>The clock (the offline tests replace it).</summary>
    internal static Func<float> Clock = () => UnityEngine.Time.unscaledTime;

    private static float Now() => Clock();

    /// <summary>Main thread, every frame.</summary>
    internal static void Pump()
    {
        PumpAssembly();
        PumpDisconnects();
        PumpLivePush();
        PumpClientTransfer();
        PumpMapRefusal();
    }

    /// <summary>
    /// A world map the server announced could not be decoded on this machine (its [Maps] Max Map Size, Compact Maps or memory): the map code left the refusal for this main-thread pump. The server may
    /// be generating the world with that map, so the join is refused with the file's name and cause instead of generating different terrain here (the same rejection as a missing world file).
    /// </summary>
    private static void PumpMapRefusal()
    {
        string? message = MapDecodeFailure.TakeRefusal();
        if (message == null || rejected || IsLeaving()) return;
        if (!WorldConfigStore.IsRemoteClient) return;
        Reject(message);
    }

    /// <summary>The client has left (menu, logout, quit): a transfer that is still open is closed quietly, never reported as an error.</summary>
    internal static Func<bool> IsLeaving = () => ZNet.instance == null || (Game.instance != null && Game.instance.IsShuttingDown());

    private static readonly JoinWatchdog Watchdog = new();
    private static bool xferIsJoin;

    private static void PumpClientTransfer()
    {
        XferClient? x = xfer;
        if (x == null) return;
        if (IsLeaving())
        {
            x.Close();
            xfer = null;
            TransferProgress.Current.Reset();
            return;
        }
        x.Pump();
        if (xferIsJoin && Watchdog.Expired(x.Done, Now()))
            Reject("BetterWorlds: the server did not start the world within " + JoinWatchdog.Seconds.ToString("0") + " s after the world data was delivered. Reconnect to try again.");
    }

    /// <summary><c>ZNet.StopAll</c> postfix (the game is leaving the server without a Disconnect): drop an unfinished download without an error.</summary>
    internal static void OnClientStopped()
    {
        try
        {
            if (xfer == null) return;
            xfer.Close();
            xfer = null;
            TransferProgress.Current.Reset();
            clientCache?.ClearInUse();
        }
        catch { /* leaving anyway */ }
    }

    /// <summary>An installed server binary vanished from disk (the cache was cleaned by hand, another instance): fail loudly instead of generating vanilla terrain.</summary>
    internal static void ReportMissingBlob(string name)
    {
        if (rejected || IsLeaving()) return;
        Reject($"BetterWorlds: the world file '{Sanitize(name)}' that came from the server has disappeared from this computer's cache. Reconnect to download it again.");
    }

    private static void PumpLivePush()
    {
        string[] names;
        lock (PendingPush)
        {
            if (PendingPush.Count == 0 || Now() < pushDue) return;
            names = new string[PendingPush.Count];
            PendingPush.CopyTo(names);
            PendingPush.Clear();
        }
        try
        {
            ZNet? z = ZNet.instance;
            if (z == null || !z.IsServer()) return;
            foreach (string name in names)
            {
                byte[]? data = WorldConfigStore.ReadBytes(name);
                byte[] packed = data == null ? Array.Empty<byte>() : Gzip(data);
                if (packed.Length > 480 * 1024)
                {
                    BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] '{name}' is too large for a live update ({packed.Length / 1024} KiB packed); connected players get it when they reconnect.");
                    continue;
                }
                int sent = 0;
                foreach (ZNetPeer peer in z.GetPeers())
                {
                    if (peer == null || peer.m_rpc == null || !peer.IsReady()) continue;
                    if (!ServerPeers.TryGetValue(peer.m_rpc, out ServerPeer? sp) || sp.State.Hello == null) continue;   // only BetterWorlds clients understand it
                    var pkg = new ZPackage();
                    pkg.Write(Protocol);
                    pkg.Write(name);
                    pkg.Write(data != null);
                    pkg.Write(packed);
                    peer.m_rpc.Invoke(FileRpcName, pkg);
                    sent++;
                }
                if (sent > 0) BetterWorldsDirector.Log?.LogInfo($"[ProfileSync] Pushed updated '{name}' to {sent} connected player(s).");
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] Live update failed: {ex.Message}");
        }
    }

    private static byte[] Gzip(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionMode.Compress, true)) gz.Write(data, 0, data.Length);
        return ms.ToArray();
    }

    /// <summary>Gunzip with a hard cap on the decompressed size (a few KiB of gzip can claim gigabytes).</summary>
    private static byte[] Inflate(byte[] data, long maxBytes)
    {
        using var input = new MemoryStream(data);
        using var gz = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = gz.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += n;
            if (total > maxBytes) throw new InvalidDataException($"decompressed data is larger than {maxBytes / (1024 * 1024)} MiB");
            output.Write(buffer, 0, n);
        }
        return output.ToArray();
    }

    /// <summary>Client: the server changed a runtime file while we are connected.</summary>
    private static void OnFile(ZRpc rpc, ZPackage pkg)
    {
        try
        {
            if (pkg.ReadInt() != Protocol) return;
            string name = pkg.ReadString();
            bool present = pkg.ReadBool();
            byte[] packed = pkg.ReadByteArray();
            byte[]? data = present ? Inflate(packed, MaxInflatedFileBytes) : null;
            if (!WorldConfigStore.UpdateServerFile(name, data)) return;
            BetterWorldsDirector.Log?.LogInfo($"[ProfileSync] Server updated '{name}'.");
            // Modules re-read through the store, so the path only has to name the file.
            ModuleRegistry.DispatchExternalFileChanged(Path.Combine(WorldConfigStore.GlobalDir, name));
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] Bad file update: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ client

    private static XferClient? xfer;
    private static HelloInfo? sentHello;
    private static MapCache? clientCache;

    internal static MapCache ClientCache => clientCache ??= new MapCache(MapCache.DefaultDirectory, () => CacheCapBytes);

    private static HelloInfo BuildHello()
    {
        var h = new HelloInfo { Protocol = Protocol, Director = BetterWorldsDirector.Version, Modules = JoinProtocol.LocalModules() };
        h.AlgoHash = JoinProtocol.WorldgenHash(JoinProtocol.WorldgenVersion, h.Modules);
        int dropped = 0;
        foreach (string sha in ClientCache.Hashes()) { if (h.Held.Count < HelloInfo.MaxEntries) h.Held.Add(sha); else dropped++; }
        foreach (string sha in LocalMapIndex.Hashes) { if (h.Held.Count < HelloInfo.MaxEntries) h.Held.Add(sha); else dropped++; }
        foreach (var (sha, bytes) in ClientCache.Partials()) { if (h.Partials.Count < HelloInfo.MaxEntries) h.Partials[sha] = bytes; else dropped++; }
        if (dropped > 0) BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] The hello lists only {HelloInfo.MaxEntries} cached files; {dropped} more were left out (the server may send some of them again).");
        return h;
    }

    /// <summary><c>ZNet.OnNewConnection</c> postfix, client side only.</summary>
    internal static void RegisterClient(ZNet znet, ZNetPeer peer)
    {
        try
        {
            if (znet == null || znet.IsServer() || peer?.m_rpc == null) return;
            WorldConfigStore.ClearServerProfile();          // a new connection starts without any profile
            ResetAssembly();
            pendingMessage = null;
            rejected = false;
            xfer?.Close();
            xfer = null;
            TransferProgress.Current.Reset();
            ClientCache.ClearInUse();                       // nothing of the last session is in use any more...
            ClientCache.Evict();                            // ...so a cache over its cap (the cap was lowered) shrinks before anything is downloaded
            ZRpc rpc = peer.m_rpc;
            rpc.Register<ZPackage>(RpcName, OnProfile);
            rpc.Register<ZPackage>(FileRpcName, OnFile);
            rpc.Register<string>(KickRpcName, OnKick);
            rpc.Register<ZPackage>(Xfer.Cached, (r, p) => ClientGuard(() => xfer?.OnCached(p)));
            rpc.Register<ZPackage>(Xfer.Start, (r, p) => ClientGuard(() => xfer?.OnStart(p)));
            rpc.Register<ZPackage>(Xfer.Packet, (r, p) => ClientGuard(() => xfer?.OnPacket(p)));
            rpc.Register<ZPackage>(Xfer.Queued, (r, p) => ClientGuard(() => xfer?.OnQueued(p)));
            RegisterDesignClient(rpc);
            Watchdog.Reset();
            xferIsJoin = false;

            // the hello goes out first, ahead of everything the vanilla handshake sends: the server reads it before it ever sees our PeerInfo
            sentHello = BuildHello();
            var pkg = new ZPackage();
            sentHello.Write(pkg);
            rpc.Invoke(Xfer.Hello, pkg);
            LocalMapIndex.RefreshAsync();                   // for the next connection
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ProfileSync] Could not register the profile RPC: {ex}");
        }
    }

    private static void ClientGuard(Action a)
    {
        try { a(); }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ProfileSync] Bad world data from the server: {ex}");
            Reject("BetterWorlds: the world data from the server could not be read (" + ex.Message + ").");
        }
    }

    /// <summary>Called once at plugin load: indexes the player's own map files in the background, so the first hello already knows them.</summary>
    internal static void WarmUp() => LocalMapIndex.RefreshAsync();

    private static void ResetAssembly() => ProfileChunks.Reset();

    /// <summary>Client: the server decided this game does not match its world.</summary>
    private static void OnKick(ZRpc rpc, string reason)
    {
        Reject(string.IsNullOrWhiteSpace(reason) ? "BetterWorlds: the server removed you because your BetterWorlds does not match its world." : reason);
    }

    /// <summary>
    /// <c>ZNet.RPC_PeerInfo</c> prefix, client side: after a refused profile, or while world data is still being delivered, the vanilla PeerInfo (which would
    /// initialise the world generator) is skipped.
    /// </summary>
    internal static bool ShouldSkipPeerInfo(ZNet znet)
    {
        if (znet == null || znet.IsServer()) return false;
        if (rejected) return true;
        if (xfer != null && xfer.Pending)
        {
            Reject("BetterWorlds: the server started the world before it had sent all the world data. Reconnect to try again.");
            return true;
        }
        Watchdog.PeerInfoSeen = true;
        if (TransferProgress.Current.Phase == "start") TransferProgress.Current.Reset();      // the world is starting: the game's own loading screen takes over
        return false;
    }

    private static void OnProfile(ZRpc rpc, ZPackage pkg)
    {
        try
        {
            int protocol = pkg.ReadInt();
            if (protocol != Protocol)
            {
                Reject($"BetterWorlds: the server uses profile protocol {protocol}, this client expects {Protocol}. Update BetterWorlds on both sides.");
                return;
            }
            string session = pkg.ReadString();
            int index = pkg.ReadInt();
            int count = pkg.ReadInt();
            byte[] part = pkg.ReadByteArray();
            byte[]? blob;
            try { blob = ProfileChunks.Feed(session, index, count, part, Now(), MaxProfileBytes); }
            catch (InvalidDataException) { Reject("BetterWorlds: the server's profile is unreasonably large."); return; }
            if (blob == null) return;
            Install(blob, rpc);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[ProfileSync] Bad profile message: {ex}");
            Reject("BetterWorlds: could not read the server's world profile (" + ex.Message + ").");
        }
    }

    /// <summary>A profile that only arrived in part (lost / duplicated session) would otherwise sit there until the vanilla PeerInfo wins the race.</summary>
    private static void PumpAssembly()
    {
        if (!ProfileChunks.TimedOut(Now(), ChunkSetTimeoutSeconds)) return;
        int have = ProfileChunks.Have, total = ProfileChunks.Count;
        ResetAssembly();
        if (IsLeaving()) return;
        Reject($"BetterWorlds: the server's world profile did not arrive completely ({have} of {total} parts after {ChunkSetTimeoutSeconds:0} s). Reconnect; if it keeps happening, the server's BetterWorlds is probably a different version.");
    }

    private static void Install(byte[] blob, ZRpc rpc)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var absent = new List<string>();
        var blobs = new List<BlobEntry>();
        string serverVersion;
        string serverWorld;
        bool serverLegacy, serverDesign;
        bool requireMatch, worldgenActive;
        string serverHash;
        var serverMods = new List<ModInfo>();
        var regs = new List<KeyValuePair<string, bool>>();

        byte[] raw = Inflate(blob, MaxInflatedProfileBytes);
        using (var ms = new MemoryStream(raw, false))
        using (var br = new BinaryReader(ms, Encoding.UTF8))
        {
            if (br.ReadInt32() != Protocol) { Reject("BetterWorlds: incompatible server profile."); return; }
            serverVersion = br.ReadString();
            serverWorld = br.ReadString();
            serverLegacy = br.ReadBoolean();
            serverDesign = br.ReadBoolean();
            requireMatch = br.ReadBoolean();
            worldgenActive = br.ReadBoolean();
            serverHash = br.ReadString();
            int modCount = br.ReadInt32();
            if (modCount < 0 || modCount > JoinProtocol.MaxModules) throw new InvalidDataException("bad module count");
            for (int i = 0; i < modCount; i++)
                serverMods.Add(new ModInfo(br.ReadString(), br.ReadString(), br.ReadBoolean()));

            int bodyLen = br.ReadInt32();
            if (bodyLen < 0 || bodyLen > ms.Length - ms.Position) throw new InvalidDataException("bad profile body length");
            byte[] bodyBytes = br.ReadBytes(bodyLen);
            using var bms = new MemoryStream(bodyBytes, false);
            using var fr = new BinaryReader(bms, Encoding.UTF8);

            int n = fr.ReadInt32();
            if (n < 0 || n > MaxSyncedFiles) throw new InvalidDataException("bad file count");
            for (int i = 0; i < n; i++)
            {
                string name = fr.ReadString();
                bool worldgen = fr.ReadBoolean();
                byte kind = fr.ReadByte();
                regs.Add(new KeyValuePair<string, bool>(name, worldgen));
                if (kind == 0) { absent.Add(name); continue; }
                if (kind == 1)
                {
                    int len = fr.ReadInt32();
                    if (len < 0 || len > bms.Length - bms.Position) throw new InvalidDataException($"bad length for '{name}'");
                    files[name] = fr.ReadBytes(len);
                    continue;
                }
                if (kind != 2) throw new InvalidDataException($"bad entry kind for '{name}'");
                if (WorldConfigStore.IsWorldSizeFile(name)) throw new InvalidDataException("world.json is sent inline, never as a map");
                int hl = fr.ReadInt32();
                if (hl != 32 || hl > bms.Length - bms.Position) throw new InvalidDataException($"bad hash length for '{name}'");
                byte[] sha = fr.ReadBytes(hl);
                long length = fr.ReadInt64();
                string blobKind = fr.ReadString();
                blobs.Add(new BlobEntry { Name = name, Kind = blobKind, Sha = FileHash.Hex(sha), Length = length, AffectsWorldgen = worldgen });
            }
        }

        // Algorithm check on this side too, so a BetterWorlds client finds out immediately (and with the details) instead of generating wrong terrain.
        List<ModInfo> localMods = JoinProtocol.LocalModules();
        string localHash = JoinProtocol.WorldgenHash(JoinProtocol.WorldgenVersion, localMods);
        if (!string.Equals(localHash, serverHash, StringComparison.Ordinal))
        {
            string diff = JoinProtocol.DescribeDifferences(serverVersion, serverMods, BetterWorldsDirector.Version, localMods);
            if (requireMatch && worldgenActive)
            {
                Reject(JoinProtocol.KickText(diff));
                return;
            }
            BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] Your BetterWorlds differs from the server's ({diff}); " +
                                                 (worldgenActive ? "the server tolerates it, but terrain may not match." : "this world has no BetterWorlds terrain input, so it does not matter."));
        }

        // A world blob that needs a module (the baked town layer needs BetterBakes): without it this game cannot show the world, whatever the match setting says.
        string? missingModule = JoinProtocol.MissingRequired(JoinProtocol.RequiredModulesFor(blobs.Select(b => b.Kind), WorldConfigStore.RuntimeRequiredModules()), serverMods, localMods);
        if (missingModule != null)
        {
            Reject(JoinProtocol.KickText(missingModule));
            return;
        }

        // The world has a BiomeUpgrade state this game cannot honour (BiomeUpgrade is not installed): without it the ground would differ from the server's. Said, or refused, before the world starts.
        string? upgradeRefusal = BiomeHost.BuBridge.CheckServerProfile(files, serverVersion);
        if (upgradeRefusal != null)
        {
            Reject(upgradeRefusal);
            return;
        }

        // The server's synced-file flags are kept for this connection only (an overlay), never merged into this machine's own registrations.
        WorldConfigStore.SetServerProfile(files, absent, regs);
        WorldConfigStore.SetServerBlobNames(blobs.Select(b => b.Name));
        WorldConfigStore.SetServerLegacy(serverLegacy);
        WorldConfigStore.SetServerDesignMode(serverDesign);
        // The world's size first (CONTRACT A3.3): the server's ZDOs only follow our PeerInfo reply and the game starts its world right after this profile. The sector array of this
        // client was made at ZNet.Awake with the vanilla width; Apply switches it before any ZDO is filed. BeginWorld applies the same size again (idempotent).
        files.TryGetValue(WorldConfigStore.WorldSizeFileName, out byte[]? serverSize);
        if (!WorldSizeControl.ApplyServerProfile(serverSize))
        {
            Reject("BetterWorlds: this game could not set up the size of the server's world (see the BepInEx log). Reconnect; if it keeps happening, the server's BetterWorlds is probably a different version.");
            return;
        }
        BetterWorldsDirector.Log?.LogInfo(
            $"[ProfileSync] Server profile installed (server BetterWorlds {serverVersion}, world '{serverWorld}', worldgen {(worldgenActive ? "ACTIVE" : "identity")}): {files.Count} file(s) inline, {absent.Count} absent, {blobs.Count} blob(s) to take from the cache or the server. " +
            "Local copies of synced configs are ignored for this session.");
        if (!string.Equals(serverVersion, BetterWorldsDirector.Version, StringComparison.Ordinal))
            BetterWorldsDirector.Log?.LogWarning($"[ProfileSync] Server runs BetterWorlds {serverVersion}, this client {BetterWorldsDirector.Version}.");

        if (blobs.Count > 0) StartTransfer(blobs, rpc);
    }

    /// <summary>The client's connection to the server (the offline tests replace it).</summary>
    internal static Func<ZRpc, IXferLink> LinkFactory = rpc => new ZRpcLink(rpc);

    private static void StartTransfer(List<BlobEntry> blobs, ZRpc rpc)
    {
        xfer?.Close();
        xferIsJoin = true;
        xfer = new XferClient(LinkFactory(rpc), ClientCache, LocalMapIndex.Candidates,
            (b, path) => WorldConfigStore.SetServerBinary(b.Name, path),
            reason => Reject(reason));
        xfer.Begin(blobs, sentHello ?? new HelloInfo());
    }

    private static void Reject(string message)
    {
        BetterWorldsDirector.Log?.LogError("[ProfileSync] " + message);
        pendingMessage = message;
        rejected = true;
        ResetAssembly();
        try { xfer?.Close(); } catch { /* closing */ }
        TransferProgress.Current.Reset();
        WorldConfigStore.ClearServerProfile();
        // Game.FixedUpdate sees the error status and logs out; FejdStartup.ShowConnectError then shows pendingMessage.
        // The vanilla PeerInfo that follows the profile on the same connection is skipped (Patch_ZNet_RPC_PeerInfo).
        ZNet.SetExternalError(ZNet.ConnectionStatus.ErrorDisconnected);
    }

    /// <summary>Text for the "connection failed" panel (consumed once).</summary>
    internal static string? TakePendingMessage()
    {
        string? m = pendingMessage;
        pendingMessage = null;
        return m;
    }

    /// <summary>Called when a remote client starts generating its world. Warns when the server never sent a profile.</summary>
    internal static void CheckClientProfile()
    {
        if (!WorldConfigStore.IsRemoteClient) return;
        if (!WorldConfigStore.ServerProfileReceived)
        {
            BetterWorldsDirector.Log?.LogWarning(
                "[ProfileSync] This server did not send a BetterWorlds profile (vanilla or older BetterWorlds server). " +
                "All BetterWorlds worldgen is OFF for this session (vanilla / identity) so terrain matches the server.");
        }
    }
}
