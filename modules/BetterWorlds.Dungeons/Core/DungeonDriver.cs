// New for BetterWorlds (DUNGEONS-DESIGN.md 4.5, 5.4, 5.6). The module's main-loop work that P2 needs: the registry flush, the removal queue, the first-tick adoption pass, the idempotent
// reconcile (once the world is up, when locations get generated, when the game's location version changes, when the table changes) and one install every two seconds.
// P3: the reset engine (DungeonReset: the 2 s occupancy poll and the reset evaluation) runs from here, after the registry is published.

using System;
using BetterWorlds.Dungeons.Rules;
using UnityEngine;

namespace BetterWorlds.Dungeons;

internal static class DungeonDriver
{
    private const float InstallEverySeconds = 2f;
    private const float RevalidateEverySeconds = 5f;

    private static object? session;
    private static bool adopted, reconciled, lastGenerated;
    private static int lastVersion = int.MinValue;
    private static float nextInstall, nextRevalidate;

    /// <summary>A new world was loaded or the old one left: the next look starts from nothing.</summary>
    internal static void Reset()
    {
        session = null;
        adopted = reconciled = lastGenerated = false;
        lastVersion = int.MinValue;
        nextInstall = nextRevalidate = 0f;
        DungeonTag.Reset();
        DungeonSites.Reset();
        DungeonGhost.ResetSession();
        DungeonReset.Reset();
        DungeonDress.Reset();   // P4's request: counts, path-agent cache, last chest plans
        DungeonContext.Stack.Clear();
        DungeonContext.PendingReset = null;
    }

    /// <summary>Called every frame by the plugin. Server only; cheap when there is nothing to do.</summary>
    internal static void Update(float now)
    {
        if (DungeonInert.IsInert || !DungeonCfg.IsEnabled) return;
        ZNet? net = ZNet.instance;
        if (net == null || !net.IsServer()) return;
        try
        {
            ZDOMan? man = ZDOMan.instance;
            ZoneSystem? zs = ZoneSystem.instance;
            if (man == null || zs == null || !DungeonGhost.PrefabsReady) return;
            if (!ReferenceEquals(man, session))
            {
                if (session != null) Reset();
                session = man;
            }
            DungeonGhost.Pump(now);
            DungeonTag.Flush();

            if (!adopted)
            {
                adopted = true;
                DungeonTag.AdoptAll();
            }

            bool generated = zs.LocationsGenerated;
            if (generated && (!reconciled || !lastGenerated || zs.m_locationVersion != lastVersion || DungeonSites.ReconcileRequested))
            {
                reconciled = true;
                DungeonSites.Reconcile(zs, "the world is up");
            }
            lastGenerated = generated;
            lastVersion = zs.m_locationVersion;

            if (now >= nextInstall)
            {
                nextInstall = now + InstallEverySeconds;
                DungeonSites.InstallNext();
            }
            if (now >= nextRevalidate)
            {
                nextRevalidate = now + RevalidateEverySeconds;
                DungeonTag.Revalidate();
            }
            bool worldUp = generated && ObjectDB.instance != null && WorldGenerator.instance != null;
            DungeonReset.Update(now, worldUp);
        }
        catch (Exception e)
        {
            DungeonLog.WarnOnce("driver" + e.GetType().Name, "the main loop threw (" + e.GetType().Name + ": " + e.Message + "); it goes on next frame");
        }
    }
}
