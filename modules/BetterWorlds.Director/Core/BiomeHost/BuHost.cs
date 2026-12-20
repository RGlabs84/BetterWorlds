#if HAS_BIOMEUPGRADE
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using global::BiomeUpgrade.Core;
using global::BiomeUpgrade.Game;

namespace BetterWorlds.Director.Core.BiomeHost;

/// <summary>
/// BetterWorlds as a host of BiomeUpgrade (<c>IUpgradeHost</c>, BiomeUpgrade's DESIGN.md sections 4 and 7). The only class that names BiomeUpgrade's types; <see cref="BuBridge"/> reaches it through
/// <see cref="BuRegistrar"/> only when the plugin is loaded, so a game without BiomeUpgrade never loads this file's types. The decisions live in <see cref="BuRules"/>, <see cref="BuStateFile"/> and
/// <see cref="BuBridge"/>, which have no BiomeUpgrade type and are tested offline; this class only forwards.
/// </summary>
internal sealed class BuHost : IUpgradeHost
{
    public string Name => "BetterWorlds";

    public bool Owns(World world) => BuBridge.OwnsWorld(world);

    public UpgradeState LoadState(World world)
    {
        string? text = BuBridge.LoadStateText(world, out string problem);
        if (text == null)
        {
            if (problem.Length > 0) BetterWorldsDirector.Log?.LogWarning($"[BiomeUpgrade] World '{world?.m_name}': {problem}");
            return null!;
        }
        if (problem.Length > 0) BetterWorldsDirector.Log?.LogWarning($"[BiomeUpgrade] World '{world?.m_name}': {problem}");
        if (!UpgradeState.TryFromJson(text, out UpgradeState? state, out string? error))
        {
            BetterWorldsDirector.Log?.LogError($"[BiomeUpgrade] World '{world?.m_name}': {BuStateFile.FileName} could not be read by BiomeUpgrade ({error}); the world is treated as having no upgrade state.");
            return null!;
        }
        return state!;
    }

    public void SaveState(World world, UpgradeState s)
    {
        if (s == null) throw new ArgumentNullException(nameof(s));
        if (WorldConfigStore.IsRemoteClient) throw new InvalidOperationException("a client cannot save the upgrade state: the server's world keeps it");
        BuBridge.StoreState(world, s.ToJson());
    }

    public bool CoversPoint(float realX, float realZ) => BuBridge.Covers(realX, realZ);

    public float RealWorldRadius => BuBridge.RealWorldRadius();

    public void BackupWorld(World world, string label) => BuBackup.Make(world, label);
}

/// <summary>Registers <see cref="BuHost"/> with BiomeUpgrade. Reached only through <see cref="BuBridge"/>'s NoInlining method, and only when the plugin is loaded.</summary>
internal static class BuRegistrar
{
    /// <summary>Null when BiomeUpgrade's own state is the server file's state (both none counts), else what differs.</summary>
    private static string? Agree(string? servedText)
    {
        UpgradeState? core = Api.State;
        UpgradeState? served = null;
        if (servedText != null && !UpgradeState.TryFromJson(servedText, out served, out string? error))
            return "the server's " + BuStateFile.FileName + " could not be read by BiomeUpgrade (" + error + ")";
        bool coreActive = core != null && core.Mode != WorldMode.Off;
        bool servedActive = served != null && served.Mode != WorldMode.Off;
        if (!coreActive && !servedActive) return null;
        if (coreActive != servedActive)
            return servedActive ? "the server's world is upgraded (" + served + ") and BiomeUpgrade on this client has no state" : "BiomeUpgrade on this client has a state (" + core + ") the server's world profile does not";
        return core!.SameContent(served!) ? null : "the server's profile says " + served + ", BiomeUpgrade on this client holds " + core;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool Register()
    {
        BuBridge.LegacyProbe = (x, z, pre) => Api.IsLegacy(x, z, pre);
        BuBridge.CoreAgreement = Agree;
        BuBridge.CoordinateScaleProbe = () => Api.CoordinateScale;
        Api.RegisterHost(new BuHost());
        BetterWorldsDirector.Log?.LogInfo("[BiomeUpgrade] BetterWorlds registered as a host: it keeps the upgrade state of the worlds it manages in their profile folders, and its painted biome map decides the points it paints.");
        return true;
    }
}
#endif
