// Derived from Better Continents 10 (LGPL-2.1): the "BetterContinentsLiveConfig" RPC (LiveConfig.ServerPackage / ReadPackage, ZNetPatch.SendLiveConfig).

using System;
using UnityEngine;

namespace BetterWorlds.Director.Core.Export;

/// <summary>
/// The server's Hud and Allow Export, to its clients, over two routed RPCs on the game's own <c>ZRoutedRpc</c> (no join hook: a join is never held or touched for this). The server sends its values to a new
/// peer as it is added (<c>m_onNewPeer</c>, as the game's own ZoneSystem listens), to everybody when they change, and to a client that asks; a client asks as soon as its handler is registered, again every few
/// seconds until the answer comes (the first push can arrive before the client listens), and gives up after a while (a server without this RPC: the client's own config applies, as BC10's clients of older
/// servers did). Main thread only.
/// </summary>
internal static class WorldExportNet
{
    internal const string ValuesRpc = "BetterWorlds_ExportSettings";
    internal const string AskRpc = "BetterWorlds_ExportSettingsAsk";
    // The package's format, then the values in order; a later format appends values and a reader takes the ones it knows.
    private const int PackageFormat = 1;
    private const float AskEverySeconds = 4f;
    private const int MaxAsks = 6;

    private static ZRoutedRpc? registeredOn;
    private static float nextAsk;
    private static int asks;

    /// <summary>A client that has asked and is still waiting for the server's first answer.</summary>
    internal static bool WaitingForServer
    {
        get
        {
            try
            {
                if (!WorldExportSettings.IsClient || WorldExportSettings.ServerValues.AllowExport.HasValue) return false;
                return ReferenceEquals(registeredOn, ZRoutedRpc.instance) && asks < MaxAsks;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>Main thread, every frame: registers on the session's routed RPC once it exists (a new one for every connection), and keeps a waiting client asking.</summary>
    internal static void Tick()
    {
        try
        {
            ZRoutedRpc? rpc = ZRoutedRpc.instance;
            if (rpc == null || ZNet.instance == null)
            {
                if (registeredOn != null)
                {
                    registeredOn = null;
                    WorldExportSettings.ClearServerValues();
                }
                return;
            }
            if (!ReferenceEquals(rpc, registeredOn)) Register(rpc);
            if (WorldExportSettings.IsClient && !WorldExportSettings.ServerValues.AllowExport.HasValue && asks < MaxAsks && Time.realtimeSinceStartup >= nextAsk)
            {
                asks++;
                nextAsk = Time.realtimeSinceStartup + AskEverySeconds;
                rpc.InvokeRoutedRPC(AskRpc, new ZPackage());
                if (asks == MaxAsks)
                    BetterWorldsDirector.Log?.LogInfo("[Export] The server has not sent its export settings (an older BetterWorlds?); this game's own [Export] settings apply.");
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning("[Export] The export settings' RPC failed: " + ex.Message);
            registeredOn = ZRoutedRpc.instance;      // not again every frame
        }
    }

    private static void Register(ZRoutedRpc rpc)
    {
        registeredOn = rpc;
        asks = 0;
        nextAsk = 0f;
        WorldExportSettings.ClearServerValues();
        rpc.Register<ZPackage>(ValuesRpc, OnValues);
        rpc.Register<ZPackage>(AskRpc, OnAsk);
        if (ZNet.instance != null && ZNet.instance.IsServer())
            rpc.m_onNewPeer = (Action<long>)Delegate.Combine(rpc.m_onNewPeer, new Action<long>(OnNewPeer));
    }

    // Server: a peer was added; it may not listen yet (it asks itself once it does).
    private static void OnNewPeer(long uid)
    {
        try { SendTo(uid); }
        catch (Exception) { /* it asks */ }
    }

    // Server: a client asks.
    private static void OnAsk(long sender, ZPackage pkg)
    {
        try
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
            SendTo(sender);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning("[Export] Could not answer a client's export settings: " + ex.Message);
        }
    }

    /// <summary>Server: its values to every connected client (they changed).</summary>
    internal static void SendToAll()
    {
        try
        {
            if (ZRoutedRpc.instance == null || ZNet.instance == null || !ZNet.instance.IsServer()) return;
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, ValuesRpc, Package());
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning("[Export] Could not send the export settings: " + ex.Message);
        }
    }

    private static void SendTo(long uid)
    {
        if (ZRoutedRpc.instance == null || ZNet.instance == null || !ZNet.instance.IsServer()) return;
        ZRoutedRpc.instance.InvokeRoutedRPC(uid, ValuesRpc, Package());
    }

    // Client: the server's values.
    private static void OnValues(long sender, ZPackage pkg)
    {
        try
        {
            if (ZNet.instance == null || ZNet.instance.IsServer()) return;      // the server's own broadcast, handled here too
            if (!TryRead(pkg, out bool hud, out bool allow)) return;
            WorldExportSettings.ReceiveServerValues(hud, allow);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning("[Export] Could not read the server's export settings (" + ex.Message + "); this game's own apply.");
        }
    }

    private static ZPackage Package()
    {
        var pkg = new ZPackage();
        pkg.Write(PackageFormat);
        pkg.Write(WorldExportSettings.OwnHud);
        pkg.Write(WorldExportSettings.OwnAllowExport);
        return pkg;
    }

    private static bool TryRead(ZPackage pkg, out bool hud, out bool allow)
    {
        hud = false;
        allow = true;
        if (pkg.ReadInt() < 1) return false;
        hud = pkg.ReadBool();
        allow = pkg.ReadBool();
        return true;
    }
}
