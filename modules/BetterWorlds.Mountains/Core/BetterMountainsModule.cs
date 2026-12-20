using System;
using System.Collections.Generic;
using BepInEx;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Mountains.UI;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Mountains.Core;

/// <summary>
/// BetterMountains: connect-the-dots mountain ranges. mountains.json is a per-world file (read through <see cref="WorldConfigStore"/>),
/// published to terrain generation as an immutable <see cref="MountainSet"/> when the world loads, and frozen with the world.
/// </summary>
[BepInPlugin(ModGuid, ModName, ModVersion)]
[BepInDependency(BetterWorldsDirector.Guid, BepInDependency.DependencyFlags.HardDependency)]
public class BetterMountainsModule : BetterWorldsModuleBase, ITerrainModifier, IStudioTab, ILiveSyncable
{
    public const string ModGuid = "com.wubarrk.betterworlds.mountains";
    public const string ModName = "BetterMountains";
    public const string ModVersion = "0.11.0";
    internal const string FileName = "mountains.json";

    public override string Id => ModName;
    public override string Name => ModName;
    public override string Version => ModVersion;
    public override int Priority => 20; // directly after BetterLands (10)

    private Harmony? harmony;
    private bool lockedWarned;

    // design mode: the working copy is applied to the live world a moment after the last edit
    private int appliedFingerprint;
    private int seenFingerprint;
    private float stableSince;
    private float nextDesignApplyAt;

    internal static BetterMountainsModule? Instance { get; private set; }
    internal static string PatchStatus { get; private set; } = "";

    // IStudioTab
    private readonly MountainsStudioTab studioTab = new();
    public string TabTitle => studioTab.TabTitle;
    public int TabOrder => studioTab.TabOrder;
    public void DrawTab(Rect clientArea) => studioTab.DrawTab(clientArea);
    public void DrawSceneGizmos() => studioTab.DrawSceneGizmos();

    // ILiveSyncable
    public string[] WatchedExtensions => [".json"];

    protected override void Awake()
    {
        Instance = this;
        base.Awake();
    }

    public override void OnDirectorAwake()
    {
        base.OnDirectorAwake();
        WorldConfigStore.RegisterSyncedFile(FileName, true);

        harmony = new Harmony(ModGuid);
        // No reverse patch of GetBiome is needed: a forced label is undone for the following height call from a per-thread memo.
        bool heightOk = TryPatch(typeof(Patch_Mountains_GetBiomeHeight), "GetBiomeHeight patch");
        bool biomeOk = TryPatch(typeof(Patch_Mountains_GetBiome), "GetBiome patch");
        PatchStatus = heightOk && biomeOk
            ? "all worldgen patches applied"
            : $"PATCH PROBLEM: height={(heightOk ? "ok" : "FAILED")}, biome={(biomeOk ? "ok" : "FAILED")} (see the BepInEx log)";
    }

    private bool TryPatch(Type patchClass, string what)
    {
        try
        {
            harmony!.PatchAll(patchClass);
            return true;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[{Name}] Could not apply the {what}: {ex}");
            return false;
        }
    }

    private void OnDestroy()
    {
        harmony?.UnpatchSelf();
        MountainSpineEngine.PublishEmpty();
    }

    // ---------------------------------------------------------------- lifecycle

    public override void OnWorldConfigLoaded(World world)
    {
        lockedWarned = false;
        MountainsDesign.Reset();
        MountainSpineEngine.Frozen = false;

        // Better Continents v11/v12 world (BC10 owns the terrain): no ranges, nothing to edit. Evaluated here ONCE and kept in a flag the publisher reads.
        if (IsBetterContinentsWorld(world))
        {
            MountainSpineEngine.Frozen = true;
            MountainSpineEngine.ResetWorkingCopy();
            MountainSpineEngine.PublishEmpty();
            BetterWorldsDirector.Log?.LogInfo($"[BetterMountains] World '{world.m_name}' is a Better Continents world: mountain ranges are identity and cannot be edited.");
            return;
        }

        string? text = WorldConfigStore.ReadText(FileName);
        if (text == null)
        {
            MountainSpineEngine.ResetWorkingCopy();
            MountainSpineEngine.PublishEmpty();
            MarkApplied();
            BetterWorldsDirector.Log?.LogInfo($"[BetterMountains] {(world.m_menu ? "Menu template" : "World '" + world.m_name + "'")}: no mountains.json, no ranges.");
            return;
        }

        if (!MountainSpineEngine.LoadAndPublish(text, out string summary))
        {
            // A world with a broken file must not silently reshape: no ranges until the file is fixed.
            MountainSpineEngine.ResetWorkingCopy();
            MountainSpineEngine.PublishEmpty();
            MarkApplied();
            BetterWorldsDirector.Log?.LogError($"[BetterMountains] mountains.json could not be read ({summary}). No ranges are active.");
            return;
        }

        if (BetterWorldsDirector.BC_LegacyMode)
        {
            // Frozen for the session: BC Legacy means vanilla terrain.
            MountainSpineEngine.PublishEmpty();
            BetterWorldsDirector.Log?.LogWarning("[BetterMountains] BC Legacy mode was on when this world loaded: mountain ranges are inactive for this session.");
        }
        MarkApplied();
        BetterWorldsDirector.Log?.LogInfo($"[BetterMountains] {(world.m_menu ? "Menu template" : "World '" + world.m_name + "'")}: mountains.json loaded, {summary}.");
    }

    public override void OnWorldInit(WorldGenerator worldGen) => RefreshLegacy(worldGen?.m_world);

    public override void OnWorldLoaded() => RefreshLegacy(WorldGenerator.instance?.m_world);

    private static bool IsBetterContinentsWorld(World? world)
    {
        if (world == null || world.m_menu) return false;
        try { return LegacyContinents.Classify(world).Kind != LegacyKind.None; }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BetterMountains] Could not classify '{world.m_name}' for Better Continents: {ex.Message}");
            return false;
        }
    }

    /// <summary>A remote client may only learn that this is a Better Continents world once the generator exists: look again (twice per world, never per call).</summary>
    private void RefreshLegacy(World? world)
    {
        if (world == null || world.m_menu || MountainSpineEngine.Frozen || !IsBetterContinentsWorld(world)) return;
        MountainSpineEngine.Frozen = true;
        MountainSpineEngine.ResetWorkingCopy();
        MountainSpineEngine.PublishEmpty();
        BetterWorldsDirector.Log?.LogInfo($"[BetterMountains] World '{world.m_name}' turned out to be a Better Continents world: mountain ranges are now identity.");
    }

    public override void OnWorldUnload()
    {
        MountainSpineEngine.PublishEmpty();
        MountainSpineEngine.ResetWorkingCopy();
        MountainSpineEngine.Frozen = false;
        MountainsDesign.Reset();
        lockedWarned = false;
        MarkApplied();
    }

    private void MarkApplied()
    {
        appliedFingerprint = MountainsDiff.Fingerprint(MountainSpineEngine.Ranges);
        seenFingerprint = appliedFingerprint;
    }

    /// <summary>
    /// Design mode: every edit of the working copy (a dot placed or moved, a slider) is applied to the live world once it has rested for a moment,
    /// and announced with the area of the ranges that changed. Without design mode nothing happens here (Apply stays a button).
    /// </summary>
    private void Update()
    {
        if (!WorldConfigStore.InWorld || MountainSpineEngine.Frozen) return;
        if (!MountainsDesign.CanEditNow(out _)) return;

        int fp = MountainsDiff.Fingerprint(MountainSpineEngine.Ranges);
        if (fp == appliedFingerprint) { seenFingerprint = fp; return; }
        float now = Time.unscaledTime;
        if (fp != seenFingerprint) { seenFingerprint = fp; stableSince = now; return; }
        if (now - stableSince < 0.6f || now < nextDesignApplyAt || Input.GetMouseButton(0)) return;

        bool ok = ApplyWorkingCopyToWorld(out string message);
        nextDesignApplyAt = now + (ok ? 0.5f : 5f);
        AppliedMessage = message;
        AppliedMessageTime = now;
    }

    internal static string AppliedMessage { get; private set; } = "";
    internal static float AppliedMessageTime { get; private set; } = -100f;

    // ---------------------------------------------------------------- live file changes

    public void OnExternalFileChanged(string relativePath, string fullPath)
    {
        string name = System.IO.Path.GetFileName(relativePath);
        if (!name.Equals(FileName, StringComparison.OrdinalIgnoreCase)) return;
        if (MountainSpineEngine.Frozen) return;           // BC10 owns this world's terrain

        if (MountainsDesign.ReloadFrozen)
        {
            if (!lockedWarned)
            {
                lockedWarned = true;
                BetterWorldsDirector.Log?.LogWarning(
                    "[BetterMountains] mountains.json changed on disk but this world's terrain is frozen, so it was ignored. " +
                    "Turn on design mode (F7 > Utilities), or allow live worldgen edits there, or use 'Adopt global templates' and reload the world.");
            }
            return;
        }

        ReloadFromDisk("mountains.json changed on disk");
    }

    /// <summary>Re-reads mountains.json (a malformed file keeps the last good ranges); in design mode announces what changed, otherwise rebuilds loaded terrain.</summary>
    internal bool ReloadFromDisk(string reason)
    {
        if (MountainSpineEngine.Frozen) return false;
        if (MountainsDesign.ReloadFrozen) return false;
        string? text = WorldConfigStore.ReadText(FileName);
        if (text == null) return false;

        if (!MountainSpineEngine.TryParse(text, out var parsed, out string summary))
        {
            BetterWorldsDirector.Log?.LogError($"[BetterMountains] {reason}, but mountains.json is not valid ({summary}). Keeping the last good ranges.");
            return false;
        }

        List<MountainRange> before = MountainSpineEngine.PublishedRanges;
        MountainSpineEngine.ReplaceWorkingCopy(parsed);
        if (!BetterWorldsDirector.BC_LegacyMode) MountainSpineEngine.Publish();
        MarkApplied();
        BetterWorldsDirector.Log?.LogInfo($"[BetterMountains] Reloaded mountains.json ({reason}): {summary}.");
        if (WorldConfigStore.InWorld) AfterWorldgenChange(before, MountainSpineEngine.PublishedRanges);
        return true;
    }

    /// <summary>Design mode: the Director's pipeline rebuilds, only the editing peer announces; otherwise (unlocked live edit) the loaded tiles are rebuilt as before.</summary>
    private static void AfterWorldgenChange(List<MountainRange> before, List<MountainRange> after, bool editedHere = false)
    {
        if (MountainsDesign.DesignActive)
        {
            // A file that ARRIVED from the server is not announced again (the pipeline that pushed it rebuilds this client); an edit made here is.
            if (WorldConfigStore.IsRemoteClient && !editedHere) return;
            bool canEdit = false;
            try { canEdit = DesignMode.CanEdit; } catch { }
            if (!canEdit) return;
            if (!MountainsDiff.TryChangedArea(before, after, out WorldRect? area)) return;     // nothing the ground depends on changed
            if (!area.HasValue) return;                                                         // changed ranges without dots: no ground is affected
            MountainsDesign.Changed(FileName, area);
            return;
        }
        TerrainEditHelper.InvalidateAndRebuildAllHeightmaps();
    }

    /// <summary>Publishes the Studio's working copy as this world's ranges (design mode or unlocked live edit): writes mountains.json, swaps the snapshot, announces / rebuilds.</summary>
    internal bool ApplyWorkingCopyToWorld(out string message)
    {
        message = "";
        if (MountainSpineEngine.Frozen) { message = MountainsDesign.LegacyText; return false; }
        if (WorldConfigStore.IsRemoteClient && !MountainsDesign.CanEditNow(out _)) { message = "This world's terrain is provided by the server."; return false; }
        if (!StudioAuthority.RequireEdit("Apply mountain ranges")) { message = "Admin/host only."; return false; }
        if (WorldConfigStore.WorldgenLocked)
        {
            message = "World terrain is frozen. Turn on design mode, or allow live worldgen edits first (F7 > Utilities).";
            return false;
        }

        if (!WorldConfigStore.WriteText(FileName, MountainSpineEngine.ToJson()))
        {
            message = "Could not write mountains.json (see the log).";
            return false;
        }

        List<MountainRange> before = MountainSpineEngine.PublishedRanges;
        MountainSpineEngine.Publish();
        MarkApplied();
        if (WorldConfigStore.InWorld) AfterWorldgenChange(before, MountainSpineEngine.PublishedRanges, editedHere: true);
        message = MountainsDesign.DesignActive
            ? "Ranges applied and saved; the zones around them regenerate on the new ground."
            : "Ranges applied and saved to this world. Ground on loaded tiles was rebuilt; trees, rocks and buildings that already exist were not moved, and biomes update the next time the world loads.";
        return true;
    }

    // ---------------------------------------------------------------- ITerrainModifier (kept for other modules)

    public float GetHeight(float wx, float wz) => MountainSpineEngine.EvaluateElevationAt(wx, wz, 30f);

    public Heightmap.Biome GetBiome(float wx, float wz)
        => MountainSpineEngine.IsInsideCorridor(wx, wz) ? Heightmap.Biome.Mountain : Heightmap.Biome.None;
}
