using System;
using HarmonyLib;

namespace BetterWorlds.Director.Core;

/// <summary>
/// <see cref="WaterVolume"/>'s depth state (<c>m_oneDepth</c>) and the two methods that use it (<c>DetectWaterDepth</c>, <c>SetupMaterial</c>) are PRIVATE in the shipped game; the publicized assembly the
/// Director compiles against shows them public, which is a compile-time fiction (Tarn's hand-off recorded a MethodAccessException from a direct call). They are reached through cached accessors that are
/// resolved on first use and retried until they resolve; a missing member is named once in the log (then Valheim's API moved) and the refresh does nothing.
/// </summary>
internal static class WaterVolumeAccess
{
    private static AccessTools.FieldRef<WaterVolume, float>? oneDepth;
    private static Action<WaterVolume>? detect, setup;
    private static bool warned;

    private static bool Resolve()
    {
        if (oneDepth != null && detect != null && setup != null) return true;
        try
        {
            oneDepth ??= AccessTools.FieldRefAccess<WaterVolume, float>("m_oneDepth");
            var d = AccessTools.Method(typeof(WaterVolume), "DetectWaterDepth");
            var s = AccessTools.Method(typeof(WaterVolume), "SetupMaterial");
            if (d != null) detect ??= AccessTools.MethodDelegate<Action<WaterVolume>>(d);
            if (s != null) setup ??= AccessTools.MethodDelegate<Action<WaterVolume>>(s);
        }
        catch (Exception ex)
        {
            Warn($"WaterVolume members did not resolve ({ex.Message}): Valheim's API moved; water depths are not refreshed after a terrain change.");
            return false;
        }
        bool ok = oneDepth != null && detect != null && setup != null;
        if (!ok) Warn("WaterVolume.m_oneDepth / DetectWaterDepth / SetupMaterial missing: Valheim's API moved; water depths are not refreshed after a terrain change.");
        return ok;
    }

    private static void Warn(string text)
    {
        if (warned) return;
        warned = true;
        BetterWorldsDirector.Log?.LogError("[BetterWorlds] " + text);
    }

    /// <summary>Forgets the single-depth shortcut, measures the depth again and repaints the surface of one volume: what the game does when its terrain changes. False when the members did not resolve.</summary>
    internal static bool Refresh(WaterVolume wv)
    {
        if (wv == null || !Resolve()) return false;
        oneDepth!(wv) = -1f;
        detect!(wv);
        setup!(wv);
        return true;
    }

    /// <summary>Refreshes every volume (each on its own, so one that throws does not stop the rest).</summary>
    internal static void RefreshAll()
    {
        var all = WaterVolume.Instances;
        if (all == null || !Resolve()) return;
        for (int i = 0; i < all.Count; i++)                 // an index loop: Heightmap.Regenerate calls this often, and nothing here adds or removes a volume
        {
            WaterVolume wv = all[i];
            if (wv == null || wv.m_heightmap == null || wv.m_waterSurface == null) continue;
            try { Refresh(wv); }
            catch (Exception ex) { Warn($"A water volume could not be refreshed: {ex.Message}"); }
        }
    }

    /// <summary>The volumes that draw on this heightmap's tile.</summary>
    internal static void RefreshFor(Heightmap heightmap)
    {
        var all = WaterVolume.Instances;
        if (all == null || heightmap == null || !Resolve()) return;
        for (int i = 0; i < all.Count; i++)
        {
            WaterVolume wv = all[i];
            if (wv == null || wv.m_heightmap != heightmap || wv.m_waterSurface == null) continue;
            try { Refresh(wv); }
            catch (Exception ex) { Warn($"A water volume could not be refreshed: {ex.Message}"); }
        }
    }
}
