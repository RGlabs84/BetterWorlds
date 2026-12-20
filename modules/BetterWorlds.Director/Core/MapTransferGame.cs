using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Steamworks;

namespace BetterWorlds.Director.Core;

/// <summary>The game's connection: a ZRpc and its socket.</summary>
internal sealed class ZRpcLink : IXferLink
{
    private readonly ZRpc rpc;
    public ZRpcLink(ZRpc rpc) { this.rpc = rpc; }

    public bool Connected => rpc.IsConnected();
    public void Send(string method, ZPackage pkg) => rpc.Invoke(method, pkg);
    public int SendQueueSize => rpc.GetSocket().GetSendQueueSize();

    public void Flush()
    {
        try { rpc.GetSocket().Flush(); }
        catch (NotImplementedException) { /* ZPlayFabSocket does not implement it */ }
    }

    public float Now => Clock();

    /// <summary>Steam takes two chunks in its queue; a link that cannot be sped up and has slow pings (PlayFab / crossplay) is held to one, so ZRpc's pings are not stuck behind data.</summary>
    public int MaxQueuedChunks => SteamSendRate.SocketOf(rpc) is ZSteamSocket ? 2 : 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float Clock() => UnityEngine.Time.unscaledTime;

    public bool RaiseSendRate(string what, long length) => SteamSendRate.Raise(rpc, what, length);
    public void RestoreSendRate(string why) => SteamSendRate.Restore(rpc, why);
}

/// <summary>
/// Valheim pins every Steam connection to 150 KB/s (ZSteamSocket.RegisterGlobalCallbacks), which turns a 30 MB map into a 3-minute wait.
/// The sending side raises both send-rate values of the ONE connection while a join transfer runs and puts them back afterwards
/// (see libs-Tools/VALHEIM-1.0.15-STEAM-SEND-RATE-FACTS.md). A PlayFab (crossplay) connection cannot be changed. Never throws.
/// </summary>
internal static class SteamSendRate
{
    private const int VanillaRate = 153600;
    private static bool loggedNotSteam;
    // what the connection's two send-rate values were before we raised them (put back afterwards, even when the raise only half worked)
    private static readonly Dictionary<ZRpc, (int min, int max)> Original = new();

    /// <summary>
    /// The connection's socket, seen through a wrapper: another mod may have put its own socket on the ZRpc (ServerSync buffers it during a join), and then
    /// the peer's socket is the Steam one. Falls back to the ZRpc's socket.
    /// </summary>
    internal static ISocket SocketOf(ZRpc rpc)
    {
        ISocket socket = rpc.GetSocket();
        if (socket is ZSteamSocket) return socket;
        try
        {
            if (ZNet.instance?.GetPeer(rpc)?.m_socket is ZSteamSocket steam) return steam;
        }
        catch { /* the ZRpc's own */ }
        return socket;
    }

    /// <summary>What the transfer will run at, for the deadline of a join: the configured rate on a Steam connection (the loop moves about 4 MB/s at most), else Valheim's own.</summary>
    internal static float ExpectedRate(ZRpc? rpc)
    {
        if (rpc == null) return VanillaRate;
        return ExpectedRateCore(rpc);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float ExpectedRateCore(ZRpc rpc)
    {
        try
        {
            int kbps = ProfileSync.TransferRateKBps;
            if (kbps > 0 && SocketOf(rpc) is ZSteamSocket) return Math.Min(kbps * 1024f, 4_000_000f);
        }
        catch { /* default */ }
        return VanillaRate;
    }

    internal static bool Raise(ZRpc rpc, string what, long length)
    {
        try
        {
            int kbps = ProfileSync.TransferRateKBps;
            if (kbps <= 0) return false;
            int bytesPerSecond = kbps * 1024;
            double best = Math.Min(bytesPerSecond, 4_000_000);
            BetterWorldsDirector.Log?.LogInfo($"[MapTransfer] {length / 1048576.0:0.0} MB of {what} take about {length / best:0} s to send at {kbps} KB/s (the packet loop moves about 4 MB/s at most).");
            ISocket socket = SocketOf(rpc);
            if (!(socket is ZSteamSocket))
            {
                if (!loggedNotSteam)
                {
                    loggedNotSteam = true;
                    BetterWorldsDirector.Log?.LogInfo("[MapTransfer] The send rate can only be raised on Steam connections (this one is not, e.g. crossplay); sending at Valheim's own rate.");
                }
                return false;
            }
            Original[rpc] = ReadOriginal(socket);
            bool ok = TrySet(socket, bytesPerSecond);
            if (!ok) BetterWorldsDirector.Log?.LogInfo("[MapTransfer] Could not raise the Steam send rate for this connection; sending at Valheim's own rate.");
            // (a partly successful raise still has to be put back, so the caller restores whenever Raise returned true OR the values changed: report true only for a full raise)
            return ok;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[MapTransfer] Could not raise the Steam send rate ({ex.Message}); sending at Valheim's own rate.");
            return false;
        }
    }

    internal static void Restore(ZRpc rpc, string why)
    {
        try
        {
            (int min, int max) orig = Original.TryGetValue(rpc, out var o) ? o : (VanillaRate, VanillaRate);
            Original.Remove(rpc);
            if (orig.min <= 0) orig.min = VanillaRate;
            if (orig.max <= 0) orig.max = VanillaRate;
            // each value goes back on its own: what was read before the raise, Valheim's 150 KB/s only if it could not be read
            if (!TrySet(SocketOf(rpc), orig.min, orig.max))
                BetterWorldsDirector.Log?.LogInfo($"[MapTransfer] Steam send rate restore ({why}): nothing to restore (the connection is already closed).");
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogInfo($"[MapTransfer] Steam send rate restore skipped ({why}): {ex.Message}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TrySet(ISocket socket, int bytesPerSecond) => TrySet(socket, bytesPerSecond, bytesPerSecond);

    /// <summary>Sets SendRateMin and SendRateMax of one connection. Never leaves a half-done change behind without trying to finish it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TrySet(ISocket socket, int minRate, int maxRate)
    {
        if (!(socket is ZSteamSocket steam) || steam.m_con == HSteamNetConnection.Invalid) return false;
        var hMin = GCHandle.Alloc(minRate, GCHandleType.Pinned);
        var hMax = GCHandle.Alloc(maxRate, GCHandleType.Pinned);
        try
        {
            // scope Connection (4), not ListenSocket (3); the scope object is this connection's handle
            var scopeObj = new IntPtr((long)steam.m_con.m_HSteamNetConnection);
            bool dedicated = ZNet.instance != null && ZNet.instance.IsDedicated();
            try
            {
                return SetBoth(dedicated, scopeObj, hMin.AddrOfPinnedObject(), hMax.AddrOfPinnedObject(), minRate, maxRate);
            }
            catch (InvalidOperationException)
            {
                // the dedicated server talks to Steam through the game-server interfaces, a hosting player through the client ones: try the other
                return SetBoth(!dedicated, scopeObj, hMin.AddrOfPinnedObject(), hMax.AddrOfPinnedObject(), minRate, maxRate);
            }
        }
        finally
        {
            hMin.Free();
            hMax.Free();
        }
    }

    /// <summary>The two send-rate values of the connection as they are now (before a raise); (0, 0) when they cannot be read.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (int min, int max) ReadOriginal(ISocket socket)
    {
        try
        {
            if (!(socket is ZSteamSocket steam) || steam.m_con == HSteamNetConnection.Invalid) return (0, 0);
            var scopeObj = new IntPtr((long)steam.m_con.m_HSteamNetConnection);
            bool dedicated = ZNet.instance != null && ZNet.instance.IsDedicated();
            int min = GetConfig(dedicated, ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin, scopeObj);
            int max = GetConfig(dedicated, ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax, scopeObj);
            return (min, max);
        }
        catch { return (0, 0); }
    }

    private static int GetConfig(bool gameServer, ESteamNetworkingConfigValue which, IntPtr connection)
    {
        IntPtr buf = Marshal.AllocHGlobal(8);
        try
        {
            Marshal.WriteInt32(buf, 0);
            ulong size = 4;
            ESteamNetworkingConfigDataType type;
            try
            {
                if (gameServer) SteamGameServerNetworkingUtils.GetConfigValue(which, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Connection, connection, out type, buf, ref size);
                else SteamNetworkingUtils.GetConfigValue(which, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Connection, connection, out type, buf, ref size);
            }
            catch (InvalidOperationException)
            {
                if (!gameServer) SteamGameServerNetworkingUtils.GetConfigValue(which, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Connection, connection, out type, buf, ref size);
                else SteamNetworkingUtils.GetConfigValue(which, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Connection, connection, out type, buf, ref size);
            }
            return Marshal.ReadInt32(buf);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    // GameNetworkingSockets has no adaptive bandwidth: both values must carry the rate. Raising: max first; lowering: min first. Each value is tried even if the other failed.
    private static bool SetBoth(bool gameServer, IntPtr connection, IntPtr minValue, IntPtr maxValue, int minRate, int maxRate)
    {
        bool raising = maxRate > VanillaRate;
        var first = raising ? ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax : ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin;
        var second = raising ? ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin : ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax;
        IntPtr firstValue = raising ? maxValue : minValue, secondValue = raising ? minValue : maxValue;
        bool a = SetConfig(gameServer, first, connection, firstValue);
        bool b = SetConfig(gameServer, second, connection, secondValue);
        return a & b;
    }

    private static bool SetConfig(bool gameServer, ESteamNetworkingConfigValue which, IntPtr connection, IntPtr value) => gameServer
        ? SteamGameServerNetworkingUtils.SetConfigValue(which, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Connection, connection,
            ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, value)
        : SteamNetworkingUtils.SetConfigValue(which, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Connection, connection,
            ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, value);
}

/// <summary>
/// The hashes of the client's OWN copies of synced binary files (global folder and every world profile folder), so the hello can say "I already have this
/// one" and nothing is downloaded for a map the player already owns. Built on a worker thread (hashing is cached by size + time), refreshed at every connection.
/// </summary>
internal static class LocalMapIndex
{
    private static volatile HashSet<string> hashes = new(StringComparer.OrdinalIgnoreCase);
    private static int running;

    internal static IReadOnlyCollection<string> Hashes => hashes;

    internal static IEnumerable<string> ScanNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "heightmap.png", "biomemap.png" };
        foreach (string n in WorldConfigStore.SyncedFiles.Keys)
            if (!WorldConfigStore.IsInlineSyncExtension(n)) names.Add(n);
        return names;
    }

    /// <summary>The folders that may hold a copy of a file: the global folder, then each world's profile folder.</summary>
    internal static IEnumerable<string> Candidates(string name)
    {
        string root = WorldConfigStore.GlobalDir;
        yield return Path.Combine(root, name);
        string worlds = Path.Combine(root, "worlds");
        string[] dirs;
        try { dirs = Directory.Exists(worlds) ? Directory.GetDirectories(worlds) : Array.Empty<string>(); }
        catch { dirs = Array.Empty<string>(); }
        foreach (string d in dirs) yield return Path.Combine(d, name);
    }

    internal static void RefreshAsync()
    {
        if (System.Threading.Interlocked.Exchange(ref running, 1) == 1) return;
        string[] names = ScanNames().ToArray();
        string root = WorldConfigStore.GlobalDir;     // resolved here, on the main thread
        Task.Run(() =>
        {
            try
            {
                var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string name in names)
                    foreach (string path in Candidates(name))
                    {
                        if (!File.Exists(path)) continue;
                        string? h = FileHash.Sha256Hex(path);
                        if (h != null) found.Add(h);
                    }
                hashes = found;
            }
            catch (Exception ex)
            {
                BetterWorldsDirector.Log?.LogWarning($"[MapTransfer] Indexing local map files failed: {ex.Message}");
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref running, 0);
            }
        });
    }
}
