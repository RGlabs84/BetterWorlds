// Derived from Better Continents 10 (LGPL-2.1): BetterContinents.EnvManPatch.cs (DeepNorthWeather).
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Maps;
using BetterWorlds.Oceans.Core;

namespace BetterWorlds.Oceans.Patches
{
    /// <summary>
    /// Deep North weather follows the cold map (and the painted biome map). The game's <c>EnvMan</c> asks <c>IsDeepnorth</c> with the camera's HEIGHT as the second coordinate, in both places it decides the
    /// Deep North weather at sea (<c>UpdateEnvironment</c> and <c>GetBiome</c>), while <c>IsAshlands</c> on the line above gets z:
    /// <code>bool flag2 = WorldGenerator.IsDeepnorth(position.x, position.y);     // y is the camera height</code>
    /// The game's own ring hardly cares (it is far north whatever the height), but a map read at (x, height) reads its middle rows. Both calls are rewritten to <see cref="IsDeepnorth"/>, which passes z while the
    /// loaded world's <c>IsDeepnorth</c> reads a map (a cold map, or the painted biome map's fallback) and y otherwise, so every other world asks exactly what the game asks, quirk included. A call that does not
    /// have that shape is left alone (vanilla) and said once.
    /// <para>
    /// Better Continents 10 rewrites the same two calls for its own worlds (its <c>DeepNorthWeather</c>), and a Better Continents world can run with BetterWorlds installed (the legacy fallback). These
    /// transpilers run LAST and after its own, so on such a game its rewrite stands (it has already replaced the game's call, so nothing here matches) and a Better Continents world keeps its weather.
    /// </para>
    /// </summary>
    [HarmonyPatch]
    public static class DeepNorthWeatherPatch
    {
        /// <summary>The loaded world's <c>IsDeepnorth</c> reads a map, so the weather must ask it at the camera's x and z. Main thread.</summary>
        public static bool UseZ
        {
            get
            {
                try { return ColdMap.Current.Active || PaintedHazards.Active; }
                catch { return false; }
            }
        }

        /// <summary>What the rewritten calls run: the game's <c>IsDeepnorth</c>, at z when <see cref="UseZ"/>, at the camera height (the game's own call) otherwise.</summary>
        public static bool IsDeepnorth(float x, float y, float z) => WorldGenerator.IsDeepnorth(x, UseZ ? z : y);

        private static readonly MethodInfo? Vanilla = AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.IsDeepnorth), new[] { typeof(float), typeof(float) });
        private static readonly MethodInfo? Helper = AccessTools.Method(typeof(DeepNorthWeatherPatch), nameof(IsDeepnorth), new[] { typeof(float), typeof(float), typeof(float) });
        private static readonly FieldInfo? FieldY = AccessTools.Field(typeof(Vector3), nameof(Vector3.y));
        private static readonly FieldInfo? FieldZ = AccessTools.Field(typeof(Vector3), nameof(Vector3.z));

        /// <summary>Better Continents 10's Harmony id.</summary>
        public const string BetterContinentsHarmonyId = "BetterContinents.Harmony";

        // private void EnvMan.UpdateEnvironment(long sec, BiomeSector biome)
        [HarmonyPatch(typeof(EnvMan), "UpdateEnvironment")]
        [HarmonyTranspiler]
        [HarmonyPriority(Priority.Last)]
        [HarmonyAfter(BetterContinentsHarmonyId)]
        public static IEnumerable<CodeInstruction> UpdateEnvironment_Transpiler(IEnumerable<CodeInstruction> instructions) => Rewrite(instructions, "EnvMan.UpdateEnvironment");

        // private BiomeSector EnvMan.GetBiome()
        [HarmonyPatch(typeof(EnvMan), "GetBiome")]
        [HarmonyTranspiler]
        [HarmonyPriority(Priority.Last)]
        [HarmonyAfter(BetterContinentsHarmonyId)]
        public static IEnumerable<CodeInstruction> GetBiome_Transpiler(IEnumerable<CodeInstruction> instructions) => Rewrite(instructions, "EnvMan.GetBiome");

        private static readonly HashSet<string> Said = new HashSet<string>();

        /// <summary>
        /// Rewrites every <c>ldloc v; ldfld Vector3::y; call WorldGenerator::IsDeepnorth(float, float)</c> into <c>ldloc v; ldfld Vector3::y; ldloc v; ldfld Vector3::z; call IsDeepnorth(float, float, float)</c>.
        /// Anything else is left as it is. Harmony runs a method's transpilers again whenever its patches change, so the log line is said once per method and count.
        /// </summary>
        internal static List<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, string where)
        {
            var code = new List<CodeInstruction>(instructions);
            if (Vanilla == null || Helper == null || FieldY == null || FieldZ == null)
            {
                SayOnce(where + " members", $"[BetterOceans] Deep North weather: a member was not found; {where} is left unchanged (the weather asks the game's Deep North test as it always did).", warn: true);
                return code;
            }
            int calls = 0, rewritten = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(Vanilla)) continue;
                calls++;
                if (i < 2 || !code[i - 1].LoadsField(FieldY) || !code[i - 2].IsLdloc()) continue;
                var load = new CodeInstruction(code[i - 2].opcode, code[i - 2].operand);
                code.Insert(i, load);
                code.Insert(i + 1, new CodeInstruction(OpCodes.Ldfld, FieldZ));
                i += 2;
                code[i].opcode = OpCodes.Call;
                code[i].operand = Helper;
                rewritten++;
            }
            if (calls == 0 && OtherRewrite(code))
                SayOnce(where + " other", $"[BetterOceans] Deep North weather: {where} was already claimed (BetterWorlds.Compat or Better Continents); delegating to shared hook.", warn: false);
            else if (rewritten != 1 || calls != 1)
                SayOnce(where + " " + calls + "/" + rewritten, $"[BetterOceans] Deep North weather: expected one IsDeepnorth(position.x, position.y) call in {where}, found {calls} and rewrote {rewritten}; the rest asks as the game does.", warn: true);
            else
                SayOnce(where + " ok", $"[BetterOceans] Deep North weather: {where} asks IsDeepnorth at the camera's x and z while a cold map or the painted biome map decides the Deep North.", warn: false);
            return code;
        }

        // (the Director's BepInEx log, not Unity's: a transpiler also runs in the offline patch tests)
        // Another mod's three-float IsDeepnorth (Better Continents' DeepNorthWeather.IsDeepnorth(x, y, z)) or BetterWorlds.Compat's BetterWorldsClaims.WeatherIsDeepnorth(x, y, z) is already called where the game's was.
        private static bool OtherRewrite(List<CodeInstruction> code)
        {
            foreach (CodeInstruction c in code)
            {
                if (c.operand is not MethodInfo m || m == Helper) continue;
                if (m.Name != "IsDeepnorth" && m.Name != "WeatherIsDeepnorth") continue;
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length == 3 && ps[0].ParameterType == typeof(float) && ps[1].ParameterType == typeof(float) && ps[2].ParameterType == typeof(float)) return true;
            }
            return false;
        }

        private static void SayOnce(string key, string text, bool warn)
        {
            lock (Said)
                if (!Said.Add(key)) return;
            if (warn) BetterWorldsDirector.Log?.LogWarning(text);
            else BetterWorldsDirector.Log?.LogInfo(text);
        }
    }
}
