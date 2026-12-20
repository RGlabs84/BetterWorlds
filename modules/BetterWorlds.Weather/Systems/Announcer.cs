using System;
using BetterWorlds.Weather.Core;
using UnityEngine;

namespace BetterWorlds.Weather.Systems
{
    /// <summary>
    /// Tells everyone something. Goes through the game's routed RPC to <c>MessageHud</c>'s own "ShowMessage" handler on each client, so it works the same
    /// from a dedicated server (where <c>MessageHud.instance</c> does not exist, there being no HUD), a listen host and single player.
    /// Reserve it for world-scale news: a storm gathering, a season turning. It must never throw into the caller.
    /// </summary>
    internal static class Announcer
    {
        public static void ToEveryone(string text, MessageHud.MessageType where = MessageHud.MessageType.Center)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                ZRoutedRpc? rpc = ZRoutedRpc.instance;
                if (rpc != null)
                {
                    rpc.InvokeRoutedRPC(ZRoutedRpc.Everybody, "ShowMessage", (int)where, text);
                    return;
                }
                MessageHud? hud = MessageHud.instance;       // single player before networking is up
                if (hud != null) hud.ShowMessage(where, text);
            }
            catch (Exception ex)
            {
                WeatherLog.Warn($"[BetterWeather] Announcement failed: {ex.Message}");
            }
        }
    }
}
