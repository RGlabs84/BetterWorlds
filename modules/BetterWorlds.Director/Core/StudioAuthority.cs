using System;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Who may edit the world through the F7 Studio. Single player, the host, a dedicated server, or a server admin may;
/// ordinary clients are read-only (their view of every synced config is the server's anyway).
/// </summary>
public static class StudioAuthority
{
    private static float lastDenied = -100f;

    /// <summary>Test hook (set through reflection by offline harnesses that have no ZNet). Never set by the mod itself.</summary>
    internal static bool? TestOverride = null;

    /// <summary>Single player, host, dedicated server, or <c>ZNet.LocalPlayerIsAdminOrHost()</c>. At the main menu (no ZNet) there is no world to protect, so true.</summary>
    public static bool CanEditWorld
    {
        get
        {
            if (TestOverride.HasValue) return TestOverride.Value;
            try
            {
                ZNet? znet = ZNet.instance;
                if (znet == null) return true;
                return znet.IsServer() || znet.LocalPlayerIsAdminOrHost();
            }
            catch
            {
                // If the admin list is not available yet, fail closed on clients.
                return false;
            }
        }
    }

    /// <summary>
    /// May this machine change the world's CONFIG files (lakes.json, weather.json, routes.json, ...)? Same as <see cref="CanEditWorld"/> but never on a
    /// remote client: an admin joined to somebody else's server edits terrain through the normal ZDO path, but the config is the server's
    /// and a remote copy cannot be saved, so config UIs there must be read-only. EXCEPTION: while the world is in design mode a remote admin's
    /// edits are uploaded to the server (<see cref="DesignMode"/>), so their studio is editable too.
    /// </summary>
    public static bool CanEditConfig => CanEditWorld && (!WorldConfigStore.IsRemoteClient || DesignMode.CanEdit);

    /// <summary>Returns <see cref="CanEditWorld"/>. When false, shows "Admin/host only: &lt;action&gt;" on screen (rate limited) and logs it.</summary>
    public static bool RequireEdit(string action)
    {
        if (CanEditWorld) return true;

        BetterWorldsDirector.Log?.LogWarning($"[StudioAuthority] Denied '{action}' (not host or admin).");
        ShowDenied($"Admin/host only: {action}");
        return false;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ShowDenied(string msg)
    {
        try
        {
            float now = Time.realtimeSinceStartup;
            if (now - lastDenied > 1.5f)
            {
                lastDenied = now;
                if (Player.m_localPlayer != null)
                    Player.m_localPlayer.Message(MessageHud.MessageType.Center, msg);
            }
        }
        catch
        {
            // UI feedback is best effort
        }
    }
}
