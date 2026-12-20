using System;
using System.Collections.Generic;
using System.Linq;
using BetterWorlds.Director.Core.AltBiomes;

namespace BetterWorlds.Director.Core;

/// <summary>
/// P11 (ALTBIOMES-DESIGN 3.4): the agreement check of the alt-biome regions. Every machine builds the regions from the same synced files; the engine hashes what it built (the grid, and
/// which alt biome each region got). A client reports its pair of hashes to the server in ONE message after each grid it builds (<c>BetterWorlds_AltBiomeResult</c>), and the server
/// logs "match" or a warning that names both pairs. It is a detector: it never kicks and never changes anything. If the server is still rebuilding when a mismatch arrives (a design
/// edit goes out before the server's own rebuild finishes) the check is made again a few seconds later, against the server's hashes by then.
/// </summary>
internal static partial class ProfileSync
{
    internal const string AltResultRpc = "BetterWorlds_AltBiomeResult";
    private const int AltResultFormat = 1;
    private const float AltReportDelaySeconds = 1.0f;       // a brush stroke rebuilds many times a second: one report once it settles
    private const float AltRecheckSeconds = 6.0f;
    private const int AltRecheckMax = 20;
    private const int AltMessagesPerMinute = 30;

    /// <summary>The live grid's hashes (the offline tests replace it; the game asks the engine).</summary>
    internal static Func<(int Grid, int Assignment)> AltHashes = () => AltBiomeEngine.LastHashes;

    /// <summary>The server is rebuilding its alt-biome grid right now, so its hashes are not the final ones.</summary>
    internal static Func<bool> AltServerBusy = () => DesignMode.IsBusy || BiomeGridRebuilder.IsBusy;

    /// <summary>Where the alt-biome agreement check writes (0 info, 1 warning); the offline tests read it.</summary>
    internal static Action<int, string> AltLog = (level, text) =>
    {
        if (level == 0) BetterWorldsDirector.Log?.LogInfo(text); else BetterWorldsDirector.Log?.LogWarning(text);
    };

    // ---- client

    private static bool altHooked;
    private static float altReportDueAt = -1f;
    private static (int, int) altSent;
    private static bool altSentAny;

    /// <summary>Client, on a new connection: report after each grid this machine builds.</summary>
    private static void RegisterAltClient()
    {
        altReportDueAt = -1f;
        altSentAny = false;
        if (altHooked) return;
        altHooked = true;
        try { AltBiomeEngine.Rebuilt += _ => AltGridBuilt(); }
        catch (Exception ex) { AltLog(1, $"[AltBiomes] Could not follow the alt-biome engine: {ex.Message}"); }
    }

    /// <summary>The engine published a grid (the world load, a rebuild, a reassignment): report it once things settle.</summary>
    internal static void AltGridBuilt()
    {
        if (WorldConfigStore.IsRemoteClient) altReportDueAt = Now() + AltReportDelaySeconds;
    }

    private static void PumpAltClient(float now)
    {
        if (altReportDueAt < 0f || now < altReportDueAt) return;
        altReportDueAt = -1f;
        if (!WorldConfigStore.IsRemoteClient) return;
        var (grid, assignment) = AltHashes();
        if (grid == 0 && assignment == 0) return;                         // no grid built
        if (altSentAny && altSent == (grid, assignment)) return;          // the server knows this pair
        try
        {
            IXferLink? link = AdminLink();
            if (link == null || !link.Connected) return;
            var pkg = new ZPackage();
            pkg.Write(AltResultFormat);
            pkg.Write(grid);
            pkg.Write(assignment);
            link.Send(AltResultRpc, pkg);
            altSent = (grid, assignment);
            altSentAny = true;
            AltLog(0, $"[AltBiomes] Told the server this machine's alt-biome hashes: grid {grid:X8}, assignment {assignment:X8}.");
        }
        catch { /* the connection is going away */ }
    }

    // ---- server

    private static void RegisterAltServer(ServerPeer sp)
        => sp.Rpc.Register<ZPackage>(AltResultRpc, (r, p) => Guard(() => OnAltResult(sp, p)));

    /// <summary>Server: a client's pair. Checked at once; a mismatch while the server rebuilds is checked again later.</summary>
    private static void OnAltResult(ServerPeer sp, ZPackage pkg)
    {
        float now = Now();
        sp.AltMessages.RemoveAll(t => now - t > 60f);
        if (sp.AltMessages.Count >= AltMessagesPerMinute) return;          // a client that keeps sending is ignored, quietly
        sp.AltMessages.Add(now);
        if (!PeerAccepted(sp)) return;                                      // only a player who joined; a stray message from a held connection is nothing
        int format = pkg.ReadInt();
        if (format != AltResultFormat) return;
        int grid = pkg.ReadInt(), assignment = pkg.ReadInt();
        sp.AltTheirs = (grid, assignment);
        sp.AltRechecks = 0;
        AltCompare(sp, now, first: true);
    }

    private static void AltCompare(ServerPeer sp, float now, bool first)
    {
        if (sp.AltTheirs is not (int tg, int ta)) return;
        var (grid, assignment) = AltHashes();
        string who = DescribePeer(sp.Rpc);
        if (grid == 0 && assignment == 0)
        {
            sp.AltTheirs = null;                                            // this server built no alt-biome grid (the engine is off here): nothing to compare
            return;
        }
        if (tg == grid && ta == assignment)
        {
            if (sp.AltLogged != (tg, ta))
                AltLog(0, $"[AltBiomes] {who}: alt-biome hashes match the server's (grid {grid:X8}, assignment {assignment:X8}).");
            sp.AltLogged = (tg, ta);
            sp.AltTheirs = null;
            return;
        }
        if (AltServerBusy() && sp.AltRechecks < AltRecheckMax)
        {
            sp.AltRechecks++;
            sp.AltCheckAt = now + AltRecheckSeconds;                        // the server's own rebuild is not finished: its hashes are not final
            return;
        }
        if (first && sp.AltRechecks == 0)
        {
            sp.AltRechecks = 1;
            sp.AltCheckAt = now + AltRecheckSeconds;                        // one more look a few seconds on, in case the server published after the client did
            return;
        }
        AltLog(1,
            $"[AltBiomes] {who}: alt-biome hashes DIFFER from the server's (theirs: grid {tg:X8}, assignment {ta:X8}; ours: grid {grid:X8}, assignment {assignment:X8}). " +
            "Their alt biomes (vegetation, spawns, weather, music of alt regions) may not match this world. Are altbiomemap.png / altbiomemap.txt / altbiomes.json / biomemap.png and the BetterWorlds version the same on both sides? " +
            "Nothing was changed and the player was not removed.");
        sp.AltLogged = (tg, ta);
        sp.AltTheirs = null;
    }

    private static void PumpAltServer(float now)
    {
        foreach (ServerPeer sp in ServerPeers.Values.ToList())
        {
            if (sp.AltTheirs == null || now < sp.AltCheckAt) continue;
            AltCompare(sp, now, first: false);
        }
    }

    /// <summary>Main thread, every frame (from <see cref="PumpDesign"/>).</summary>
    private static void PumpAlt(float now)
    {
        PumpAltClient(now);
        PumpAltServer(now);
    }

    /// <summary>World unload / new connection: forget what was reported.</summary>
    private static void ResetAlt()
    {
        altReportDueAt = -1f;
        altSentAny = false;
        foreach (ServerPeer sp in ServerPeers.Values) { sp.AltTheirs = null; sp.AltRechecks = 0; }
    }
}
