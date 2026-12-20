using System;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using BetterWorlds.Weather.Core;
using UnityEngine;
using BetterWorlds.Weather.Patches;

namespace BetterWorlds.Weather.Bridges
{
    /// <summary>
    /// FireFront (Raven Iron), when it is installed: its fires are put out by rain it works out for itself, replaying the game's own weather rules at the
    /// fire's position. That replay never calls BetterWorlds' sky, so a storm cell, a weather track or a forced weather that rains on screen left a fire
    /// burning. The fix is one decorating postfix on its public <c>FireFront.Utils.ValheimBridge.IsRainingAt(Vector3)</c>: <c>result |= BetterWorlds says
    /// it rains there</c>. It only ever adds rain, never takes it away, and is found and applied at run time, so BetterWorlds has no reference to FireFront
    /// and nothing happens when it is absent or its surface has moved (one log line says so).
    /// </summary>
    internal static class FireFrontBridge
    {
        public const string PluginGuid = "com.raveniron.firefront";
        private const string BridgeType = "FireFront.Utils.ValheimBridge";

        private static bool patched;
        private static string? loggedProblem;

        public static bool Running
        {
            get { try { return Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info) && info != null && info.Instance != null; } catch { return false; } }
        }

        /// <summary>Applies the postfix once. Safe to call again; safe when FireFront is absent.</summary>
        public static void EnsurePatched(Harmony harmony)
        {
            if (patched || harmony == null || !Running) return;
            try
            {
                PatchAssembly(harmony, Chainloader.PluginInfos[PluginGuid].Instance.GetType().Assembly);
            }
            catch (Exception ex)
            {
                Problem("the patch could not be applied: " + ex.Message);
            }
        }

        /// <summary>Finds <c>ValheimBridge.IsRainingAt(Vector3)</c> in FireFront's assembly and decorates it. Separate so a test can point it at a stand-in assembly.</summary>
        internal static bool PatchAssembly(Harmony harmony, Assembly fireFront)
        {
            Type? type = fireFront.GetType(BridgeType);
            MethodInfo? target = type?.GetMethod("IsRainingAt", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Vector3) }, null);
            if (target == null || target.ReturnType != typeof(bool))
            {
                Problem("FireFront.Utils.ValheimBridge.IsRainingAt(Vector3) was not found");
                return false;
            }
            MethodInfo postfix = AccessTools.Method(typeof(FireFrontRainPatch), nameof(FireFrontRainPatch.Postfix));
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            patched = true;
            WeatherLog.Info("[BetterWeather] FireFront found: its rain check now also counts BetterWorlds' storm cells, weather tracks and forced weather.");
            return true;
        }

        public static void Forget() => patched = false;

        private static void Problem(string what)
        {
            if (loggedProblem == what) return;
            loggedProblem = what;
            WeatherLog.Warn($"[BetterWeather] FireFront is installed but {what}. Its fires will not see BetterWorlds' rain.");
        }
    }
}
