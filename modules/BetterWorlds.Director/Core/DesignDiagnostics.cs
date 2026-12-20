using System;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Studio-only performance watchdog for design mode: a client building a world can go from "a bit laggy" to a hard lock up over a session, and by the
/// time it locks up it is too late to look at anything live. This logs a trail ahead of that moment instead: every frame it watches for a hitch
/// (<see cref="HitchSeconds"/>), and every <see cref="HeartbeatSeconds"/> it writes one line with the pipeline's state, the rebuild/regen queue depths
/// and the managed memory trend, so the log read back after a lockup shows what was piling up before it happened. Never runs outside design mode
/// (<see cref="DesignMode.Active"/> false in ordinary play, on a frozen world, and on a Better Continents world), so it costs nothing outside the studio.
/// </summary>
internal static class DesignDiagnostics
{
    private const float HitchSeconds = 0.3f;
    private const float HitchLogCooldownSeconds = 3f;
    private const float HeartbeatSeconds = 15f;

    private static float lastHitchLogAt = -1000f;
    private static float lastHeartbeatAt = -1000f;
    private static int hitchesSinceHeartbeat;
    private static float worstFrameSinceHeartbeat;
    private static long memoryAtLastHeartbeat;
    private static bool wasActive;

    private static BepInEx.Logging.ManualLogSource? Log => BetterWorldsDirector.Log;

    /// <summary>Main thread, every frame (<see cref="BetterWorldsDirector.Update"/>), right after <see cref="DesignMode.Pump"/>.</summary>
    internal static void Pump()
    {
        if (!DesignMode.Active)
        {
            if (wasActive) Reset();
            wasActive = false;
            return;
        }
        wasActive = true;

        float dt = Time.unscaledDeltaTime;
        float now = Time.unscaledTime;
        if (dt > worstFrameSinceHeartbeat) worstFrameSinceHeartbeat = dt;

        if (dt >= HitchSeconds)
        {
            hitchesSinceHeartbeat++;
            if (now - lastHitchLogAt >= HitchLogCooldownSeconds)
            {
                lastHitchLogAt = now;
                try { Log?.LogWarning($"[DesignMode] Frame hitch: {dt * 1000f:0} ms. {Snapshot()}"); }
                catch { /* diagnostics must never throw into the game loop */ }
            }
        }

        if (now - lastHeartbeatAt < HeartbeatSeconds) return;
        lastHeartbeatAt = now;
        try
        {
            long mem = GC.GetTotalMemory(false);
            long deltaMb = memoryAtLastHeartbeat > 0 ? (mem - memoryAtLastHeartbeat) / 1024 / 1024 : 0;
            string memLine = memoryAtLastHeartbeat > 0 ? $", {(deltaMb >= 0 ? "+" : "")}{deltaMb} MB since last check" : "";
            Log?.LogInfo($"[DesignMode] Heartbeat: {hitchesSinceHeartbeat} hitch(es) in the last {HeartbeatSeconds:0} s (worst {worstFrameSinceHeartbeat * 1000f:0} ms), " +
                         $"managed memory {mem / 1024 / 1024} MB{memLine}. {Snapshot()}");
            memoryAtLastHeartbeat = mem;
        }
        catch { /* diagnostics must never throw into the game loop */ }
        hitchesSinceHeartbeat = 0;
        worstFrameSinceHeartbeat = 0f;
    }

    private static string Snapshot()
    {
        try
        {
            return $"stage={DesignMode.DiagnosticStage}, status=\"{DesignMode.Status}\", " +
                   $"biome busy={BiomeGridRebuilder.IsBusy}, terrain queue={RebuildScheduler.QueueCount}+{RebuildScheduler.BatchCount} busy={RebuildScheduler.IsBusy}, " +
                   $"zone regen queued={ZoneRegenerator.QueuedCount} busy={ZoneRegenerator.IsBusy}";
        }
        catch (Exception ex) { return $"(snapshot failed: {ex.Message})"; }
    }

    private static void Reset()
    {
        hitchesSinceHeartbeat = 0;
        worstFrameSinceHeartbeat = 0f;
        memoryAtLastHeartbeat = 0;
        lastHitchLogAt = -1000f;
        lastHeartbeatAt = -1000f;
    }
}
