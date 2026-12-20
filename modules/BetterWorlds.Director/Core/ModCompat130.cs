// Portions derived from Better Continents (ModCompat130.cs, MIT, by Wubarrk):
// Logs one summary line in BetterWorlds.Director.Awake() reporting what the preloader patcher (BepInEx/patchers/BetterWorlds.Compat.dll) did,
// and guards against Valheim 1.0.32 Vector2i->Vector2s Harmony parameter mismatches in third-party plugins (e.g. ExpandWorldData 1.86 ClearAreasFromAdjacentZones).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace BetterWorlds.Director.Core;

internal static class ModCompat130
{
    internal static string State { get; private set; } = "not checked";
    private static Func<ZoneSystem.ZoneLocation, float>? ewdGetRadius;
    private static Func<ZoneSystem.ZoneLocation, bool>? ewdHasOverride;

    internal static void Run()
    {
        try
        {
            var patcher = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "BetterWorlds.Compat");
            var type = patcher?.GetType("BetterWorlds.Compat.CompatPatcher");
            var statusField = type?.GetField("Status", BindingFlags.Public | BindingFlags.Static);
            if (statusField == null)
            {
                State = "the preloader patcher is not installed (BepInEx/patchers/BetterWorlds.Compat.dll)";
                BetterWorldsDirector.Log?.LogInfo("[Compat] Mod compatibility for Valheim 1.0.30+: " + State +
                    "; mods built for 1.0.21 that call SoftReference.Name or BinarySearchDictionary.SetValue fail on 1.0.30+ without it.");
                return;
            }
            State = (string?)statusField.GetValue(null) ?? "no status";
            BetterWorldsDirector.Log?.LogInfo($"[Compat] Mod compatibility for Valheim 1.0.30+: the preloader patcher reports '{State}' (its own lines are earlier in this log).");

            var claimField = type?.GetField("ClaimStatus", BindingFlags.Public | BindingFlags.Static);
            string claimText = (string?)claimField?.GetValue(null) ?? "no status";
            BetterWorldsDirector.Log?.LogInfo($"[Poles] Preloader patcher early claim reports '{claimText}'; Director bound hook {PoleClaims.HookName}.");
        }
        catch (Exception ex)
        {
            State = "could not read the patcher's state: " + ex.Message;
        }
    }

    /// <summary>
    /// Valheim 1.0.32 changed <c>ZoneSystem.PlaceVegetation(Vector2i zoneID, ...)</c> to <c>Vector2s zoneID</c> (4 bytes vs 8 bytes).
    /// ExpandWorldData 1.86's <c>ClearAreasFromAdjacentZones.Prefix</c> still declares <c>Vector2i zoneID</c>; Harmony binds by name
    /// and passes the 4-byte struct into an 8-byte slot, corrupting the Mono stack/heap during vegetation placement.
    /// This guard unpatches any mismatched <c>Vector2i zoneID</c> prefix on <c>ZoneSystem.PlaceVegetation</c> and installs an exact
    /// <c>Vector2s</c>-typed replacement that preserves EWD's adjacent-zone clear-area radius behavior.
    /// </summary>
    internal static void FixEwdPlaceVegetation(Harmony harmony)
    {
        try
        {
            var placeVeg = AccessTools.Method(typeof(ZoneSystem), nameof(ZoneSystem.PlaceVegetation));
            if (placeVeg == null) return;
            var zoneParam = placeVeg.GetParameters().FirstOrDefault(p => p.Name == "zoneID");
            if (zoneParam == null || zoneParam.ParameterType != typeof(Vector2s)) return;

            var patchInfo = Harmony.GetPatchInfo(placeVeg);
            if (patchInfo?.Prefixes == null || patchInfo.Prefixes.Count == 0) return;

            bool replacedAny = false;
            foreach (var p in patchInfo.Prefixes.ToList())
            {
                var pm = p.PatchMethod;
                if (pm == null) continue;
                var badParam = pm.GetParameters().FirstOrDefault(arg => arg.Name == "zoneID" && arg.ParameterType == typeof(Vector2i));
                if (badParam == null) continue;

                // If this is ExpandWorldData's ClearAreasFromAdjacentZones, bind its LocationClearArea helpers before unpatching.
                var asm = pm.DeclaringType?.Assembly;
                if (asm != null && (pm.DeclaringType?.FullName?.Contains("ClearAreasFromAdjacentZones") ?? false))
                {
                    BindEwdClearAreaHelpers(asm);
                }

                harmony.Unpatch(placeVeg, pm);
                replacedAny = true;
                BetterWorldsDirector.Log?.LogInfo(
                    $"[Compat] Unpatched {p.owner} {pm.DeclaringType?.FullName}.{pm.Name} (Vector2i zoneID mismatch on Valheim 1.0.32 ZoneSystem.PlaceVegetation(Vector2s)).");
            }

            if (replacedAny)
            {
                var safePrefix = AccessTools.Method(typeof(ModCompat130), nameof(SafeClearAreasFromAdjacentZonesPrefix));
                if (safePrefix != null)
                {
                    harmony.Patch(placeVeg, prefix: new HarmonyMethod(safePrefix));
                    BetterWorldsDirector.Log?.LogInfo("[Compat] Installed Vector2s-safe ClearAreasFromAdjacentZones prefix on ZoneSystem.PlaceVegetation.");
                }
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[Compat] PlaceVegetation Vector2s guard skipped: {ex.Message}");
        }
    }

    private static void BindEwdClearAreaHelpers(Assembly ewdAsm)
    {
        try
        {
            var lca = ewdAsm.GetTypes().FirstOrDefault(t => t.Name == "LocationClearArea");
            if (lca == null) return;
            var getRadius = lca.GetMethod("GetRadius", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(ZoneSystem.ZoneLocation) }, null);
            var hasOverride = lca.GetMethod("HasOverride", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(ZoneSystem.ZoneLocation) }, null);
            if (getRadius != null)
                ewdGetRadius = (Func<ZoneSystem.ZoneLocation, float>)Delegate.CreateDelegate(typeof(Func<ZoneSystem.ZoneLocation, float>), getRadius);
            if (hasOverride != null)
                ewdHasOverride = (Func<ZoneSystem.ZoneLocation, bool>)Delegate.CreateDelegate(typeof(Func<ZoneSystem.ZoneLocation, bool>), hasOverride);
        }
        catch { }
    }

    private static void SafeClearAreasFromAdjacentZonesPrefix(ZoneSystem __instance, Vector2s zoneID, List<ZoneSystem.ClearArea> clearAreas)
    {
        if (__instance == null || clearAreas == null || __instance.m_locationInstances == null) return;
        for (int i = zoneID.x - 1; i <= zoneID.x + 1; i++)
        {
            for (int j = zoneID.y - 1; j <= zoneID.y + 1; j++)
            {
                if (i == zoneID.x && j == zoneID.y) continue;
                if (__instance.m_locationInstances.TryGetValue(new Vector2s(i, j), out var inst) && inst.m_location != null && inst.m_location.m_clearArea)
                {
                    float radius = ewdGetRadius != null ? ewdGetRadius(inst.m_location) : inst.m_location.m_exteriorRadius;
                    bool hasOverride = ewdHasOverride != null && ewdHasOverride(inst.m_location);
                    if (!(radius < 32f) || hasOverride)
                    {
                        clearAreas.Add(new ZoneSystem.ClearArea(inst.m_position, radius));
                    }
                }
            }
        }
    }
}
