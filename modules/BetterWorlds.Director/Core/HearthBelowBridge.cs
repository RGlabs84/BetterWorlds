using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// What a HearthBelow payload says, without the game (Azumatt's HearthBelow: pickaxes dig real caves). It keeps a zone's digs on the zone's terrain compiler, the object that
/// also holds the hoe edits and BetterWorlds' own, under a key of its own. Inflated layout (read from HearthBelow 0.7.1, format 9): [version][number of digs][digs].
/// </summary>
internal static class HearthBelowData
{
    internal const string ZdoKey = "HearthBelow_VoxelOps";

    /// <summary>Whether the inflated payload holds a dig. Anything that cannot be read counts as one: it may be somebody's cave, and keeping it is the safe side.</summary>
    internal static bool HoldsDigs(byte[]? raw)
    {
        if (raw == null || raw.Length == 0) return false;
        if (raw.Length < 8) return true;
        return BitConverter.ToInt32(raw, 0) < 1 || BitConverter.ToInt32(raw, 4) != 0;
    }
}

/// <summary>
/// Living with HearthBelow. Nothing of it is referenced: it is found by its plugin id, and a member that a later version renamed costs only the one thing it was for (said once in the log).
///
///   - its digs count as ground edits, so zone regeneration keeps the compiler that holds them (<see cref="HoldsDigs"/>; works on the saved data, with or without the mod installed),
///   - it is told when a regenerated zone has its ground back, so the caves return at once (<see cref="GroundIsBack"/>),
///   - when it merges two compilers of one zone, BetterWorlds' deep edits go where the hoe edits go (<see cref="SalvagePostfix"/>),
///   - its dig controls rest while the Studio has the keyboard or the mouse (<see cref="InputBlockedPostfix"/>).
/// </summary>
internal static class HearthBelowBridge
{
    internal const string PluginGuid = "Azumatt.HearthBelow";

    private static readonly int DigsKey = HearthBelowData.ZdoKey.GetStableHashCode();
    private static Action<Vector3>? forgetZone;

    /// <summary>For the log and the tests: what was found and hooked.</summary>
    internal static string State { get; private set; } = "not installed";

    internal static bool HoldsDigs(ZDO zdo)
    {
        byte[]? data = zdo.GetByteArray(DigsKey);
        if (data == null || data.Length == 0) return false;
        try { return HearthBelowData.HoldsDigs(Utils.Decompress(data)); }
        catch (Exception) { return true; }
    }

    /// <summary>Called once from the Director's Awake; HearthBelow is a soft dependency, so it is loaded by then.</summary>
    internal static void Install(Harmony harmony)
    {
        try
        {
            if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info) || info.Instance == null) return;
            Assembly asm = info.Instance.GetType().Assembly;
            var missing = new List<string>();

            MethodInfo? forget = TypeIn(asm, "VoxelWorld") is { } world ? AccessTools.Method(world, "ForgetZone", new[] { typeof(Vector3) }) : null;
            if (forget != null && forget.IsStatic) forgetZone = (Action<Vector3>)Delegate.CreateDelegate(typeof(Action<Vector3>), forget);
            else missing.Add("VoxelWorld.ForgetZone (caves of a regenerated zone may need a relog to show)");

            Hook(harmony, asm, "TerrainCompDedup", "Salvage", missing, "deep ground edits may be lost when it merges duplicate terrain data",
                prefix: nameof(SalvagePrefix), postfix: nameof(SalvagePostfix));
            Hook(harmony, asm, "DigHud", "InputBlocked", missing, "its dig controls react while the Studio is open", postfix: nameof(InputBlockedPostfix));

            State = missing.Count == 0 ? "ready" : "ready, without " + string.Join("; ", missing);
            string line = $"[HearthBelow] HearthBelow {info.Metadata.Version} found: {State}.";
            if (missing.Count == 0) BetterWorldsDirector.Log?.LogInfo(line);
            else BetterWorldsDirector.Log?.LogWarning(line);
        }
        catch (Exception ex)
        {
            State = "failed: " + ex.Message;
            BetterWorldsDirector.Log?.LogWarning($"[HearthBelow] The HearthBelow bridge could not be set up: {ex.Message}");
        }
    }

    private static void Hook(Harmony harmony, Assembly asm, string type, string method, List<string> missing, string cost, string? prefix = null, string? postfix = null)
    {
        try
        {
            MethodInfo? target = TypeIn(asm, type) is { } t ? AccessTools.Method(t, method) : null;
            if (target == null) throw new MissingMethodException(type, method);
            harmony.Patch(target,
                prefix != null ? new HarmonyMethod(typeof(HearthBelowBridge), prefix) : null,
                postfix != null ? new HarmonyMethod(typeof(HearthBelowBridge), postfix) : null);
        }
        catch (Exception)
        {
            missing.Add($"{type}.{method} ({cost})");
        }
    }

    /// <summary>
    /// A terrain compiler that outlived its zone's old ground is bound to the new one. HearthBelow asks every frame for the ground to put the digs in and gives up after 600
    /// tries; forgetting the zone makes it start again, now that there is something to dig in.
    /// </summary>
    internal static void GroundIsBack(Vector3 position)
    {
        if (forgetZone == null) return;
        try { forgetZone(position); }
        catch (Exception ex)
        {
            forgetZone = null;
            BetterWorldsDirector.Log?.LogWarning($"[HearthBelow] The caves of a regenerated zone could not be asked for again: {ex.Message}");
        }
    }

    // private static void TerrainCompDedup.Salvage(TerrainComp loser, TerrainComp winner): the loser is destroyed after it. It hands over the digs, and the vanilla edits when the loser
    // has more of them. BetterWorlds' part beyond +/-8 m belongs to those vanilla edits, so it goes with them, and only with them.
    private static void SalvagePrefix(TerrainComp __1, out byte[]? __state) => __state = ZdoOf(__1)?.GetByteArray(ZDOVars.s_TCData);

    private static void SalvagePostfix(TerrainComp __0, TerrainComp __1, byte[]? __state)
    {
        try
        {
            ZDO? loser = ZdoOf(__0), winner = ZdoOf(__1);
            if (loser == null || winner == null) return;
            byte[]? now = winner.GetByteArray(ZDOVars.s_TCData);
            if (ReferenceEquals(now, __state) || !ReferenceEquals(now, loser.GetByteArray(ZDOVars.s_TCData))) return;      // the winner kept its own edits
            byte[]? deep = loser.GetByteArray(TerrainCompExtras.ZdoKey);
            byte[]? had = winner.GetByteArray(TerrainCompExtras.ZdoKey);
            if ((deep == null || deep.Length == 0) && (had == null || had.Length == 0)) return;
            winner.Set(TerrainCompExtras.ZdoKey, deep ?? Array.Empty<byte>());
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[HearthBelow] Deep ground edits could not follow a merge of duplicate terrain data: {ex.Message}");
        }
    }

    // private static bool DigHud.InputBlocked()
    private static void InputBlockedPostfix(ref bool __result)
    {
        if (UI.WorldBuilderStudio.IsVisible) __result = true;
    }

    // By its own name only: HearthBelow keeps its classes in several namespaces (VoxelMagic, Digging, Patches).
    private static Type? TypeIn(Assembly asm, string name) => AccessTools.GetTypesFromAssembly(asm).FirstOrDefault(t => !t.IsNested && t.Name == name);

    private static ZDO? ZdoOf(TerrainComp compiler)
    {
        ZNetView? view = compiler != null ? compiler.GetComponent<ZNetView>() : null;
        return view != null && view.IsValid() ? view.GetZDO() : null;
    }
}
