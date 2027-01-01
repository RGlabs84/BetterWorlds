using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Primary entry point for the BetterWorlds suite.
/// Orchestrates module lifecycles, cross-module communication, server authority,
/// and the unified WorldBuilder Studio interface.
/// </summary>
[BepInPlugin(Guid, Name, Version)]
// BiomeUpgrade (wubarrk.biomeupgrade) adds a custom Expand World Data biome (The Wastes) to a world, new or played, without changing explored ground. BetterWorlds is one of its hosts (it keeps the world's upgrade
// state in the world's profile); the dependency is SOFT: BetterWorlds loads and plays exactly as before without it (see BiomeHost/BuBridge.cs for how no BiomeUpgrade type is touched in that case).
[BepInDependency(BiomeHost.BuBridge.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
// HearthBelow digs caves into the ground BetterWorlds makes; loaded first when it is there, so HearthBelowBridge finds it.
[BepInDependency(HearthBelowBridge.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
public class BetterWorldsDirector : BaseUnityPlugin
{
    public const string Guid = "com.wubarrk.betterworlds";
    public const string Name = "BetterWorlds";
    public const string Version = "0.12.1";

    public static BetterWorldsDirector? Instance { get; private set; }
    public static ManualLogSource? Log { get; private set; }
    public static bool GlobalEnableNPCs { get; set; } = true;
    private static BepInEx.Configuration.ConfigEntry<bool>? legacyEntry;
    private static bool legacyFallback;

    /// <summary>
    /// Better Continents compatibility mode as the world sees it: frozen per world (the value the world was created / first loaded with, kept in its
    /// profile marker) and, on a remote client, the server's value. At the menu it is the BepInEx config value. Modules read it when a world loads.
    /// </summary>
    public static bool BC_LegacyMode => WorldConfigStore.LegacyModeOverride ?? BC_LegacyConfig;

    /// <summary>The BepInEx config value (applies to worlds created or first loaded from now on). This is what the top-bar toggle edits.</summary>
    public static bool BC_LegacyConfig
    {
        get => legacyEntry != null ? legacyEntry.Value : legacyFallback;
        set
        {
            legacyFallback = value;
            if (legacyEntry != null) legacyEntry.Value = value;
        }
    }

    private static readonly System.Collections.Generic.HashSet<string> AppliedPatches = new();
    private static readonly string[] HookPatchNames =
    {
        "Patch_ZInput_GetButtonDown", "Patch_ZInput_GetButton", "Patch_ZInput_GetButtonUp",
        "Patch_ZInput_GetKeyDown", "Patch_ZInput_GetKey", "Patch_ZInput_GetKeyUp"
    };
    private static Harmony? harmony;
    private static bool guiFaulted;

    private void Awake()
    {
        Instance = this;
        Log = Logger;

        Log.LogInfo($"[BetterWorlds] Awakening Director v{Version}...");

        try
        {
            harmony = new Harmony(Guid);
            // One class at a time: if a future game build changes one target, the other Director patches still apply and the log names the one that broke.
            int applied = 0, failed = 0;
            foreach (Type t in Assembly.GetExecutingAssembly().GetTypes())
            {
                if (!HasHarmonyPatch(t)) continue;
                try
                {
                    harmony.CreateClassProcessor(t).Patch();
                    AppliedPatches.Add(t.Name);
                    applied++;
                }
                catch (Exception pex)
                {
                    failed++;
                    Log.LogError($"[BetterWorlds] Director patch {t.Name} could not be applied: {pex.Message}");
                }
            }
            StudioHotkeys.HookInstalled = failed == 0 || HookPatchNames.All(n => AppliedPatches.Contains(n));
            if (failed == 0) Log.LogInfo($"[BetterWorlds] Director Harmony patches applied successfully ({applied}).");
            else Log.LogWarning($"[BetterWorlds] Director Harmony patches: {applied} applied, {failed} FAILED (see errors above).");
        }
        catch (Exception ex)
        {
            Log.LogError($"[BetterWorlds] Director Harmony patching failed: {ex}");
        }

        try
        {
            legacyEntry = Config.Bind("General", "BCLegacyMode", false,
                "Better Continents compatibility mode (BetterLands / BetterMountains stay out of the way). Read when a world loads, so a change applies from the next world.");

            // ServerSync + Pole claims/fixes/shader-swap + Compat patcher summary (BC 0.12.0 parity)
            BwSync.Init(Config);
            PoleClaims.Bind();
            ModCompat130.Run();
            HearthBelowBridge.Install(harmony ?? new Harmony(Guid));
            WorldSize.Changed += _ => PoleOwners.Refresh();

            // Per-world config store (global templates + worlds/<name>_<uid>/ profiles), then the file watchers
            WorldConfigStore.Initialize(Config);
            BiomeHost.BuBridge.Initialize(Config);          // the BiomeUpgrade host adapter, only when that plugin is loaded
            InstallAltBiomes();
            ProfileSync.Initialize(Config);
            ProfileSync.WarmUp();           // index the player's own map files in the background, so the first hello already knows them
            UI.WorldBuilderStudio.Initialize(Config);
            string watchDir = WorldConfigStore.GlobalDir;
            LiveConfigDirector.Initialize(Config, watchDir);

            // Register the Utilities studio tab (layers are loaded per world, when a world is initialised)
            ModuleRegistry.RegisterStudioTab(new UI.UtilitiesStudioTab());

            // Redundant module discovery across loaded assemblies
            ModuleRegistry.DiscoverModules();

            // Live Bridge: OFF unless explicitly enabled in the BepInEx config
            var bridgeEnabled = Config.Bind("LiveBridge", "Enabled", false,
                "Start the local HTTP bridge the web studio uses (teleport, send config to the running game). Loopback only, protected by a per-launch token " +
                "(config/BetterWorlds/live_bridge_token.txt). Leave off unless you use the live studio features.");
            var bridgePort = Config.Bind("LiveBridge", "Port", LiveBridgeServer.DefaultPort, "TCP port on 127.0.0.1 (1024-65535).");
            LiveBridgeServer.Configure(bridgeEnabled.Value, bridgePort.Value);
            LiveBridgeServer.Start();

            RegisterConsoleCommands();
            PoleFixes.RegisterCommands();
            PoleShaderSwap.RegisterCommands();

            // Notify modules
            ModuleRegistry.DispatchDirectorAwake();
            Log.LogInfo("[BetterWorlds] Director initialized successfully.");
        }
        catch (Exception ex)
        {
            Log.LogError($"[BetterWorlds] Director initialization error: {ex}");
        }
    }

    /// <summary>
    /// The alt-biome engine (ALTBIOMES-DESIGN 3.6): installed once, here, unless <c>[AltBiomes] Enabled = false</c> (the kill switch). The engine decides on its own whether a world needs its patches
    /// and checks that the game's methods are the ones it was written for; what happened is kept for the Utilities tab.
    /// </summary>
    private void InstallAltBiomes()
    {
        try
        {
            var enabled = Config.Bind("AltBiomes", "Enabled", true,
                "Alt biomes: planting them from biomemap.png / altbiomemap.png, BC10's control over the game's random placement (altbiomes.json) and the fixes around them. " +
                "Off = the game places its alt biomes as in vanilla and those files are ignored. Needs a restart.");
            AltBiomes.AltBiomeLabels.Bind(Config);           // [AltBiomes] ShowAltBiomeNames: a client label, read live
            if (!enabled.Value)
            {
                AltBiomeStatus.EngineState = "off ([AltBiomes] Enabled = false in the BetterWorlds config)";
                AltBiomeStatus.EngineOk = false;
                Log?.LogInfo("[BetterWorlds] Alt biomes are switched off by [AltBiomes] Enabled = false.");
                return;
            }
            AltBiomes.AltBiomeEngine.Install(harmony ?? new Harmony(Guid), Logger);
            AltBiomeStatus.EngineState = "installed (it patches the game only for a world that has alt-biome input or a scaled layout)";
            AltBiomeStatus.EngineOk = true;
        }
        catch (Exception ex)
        {
            AltBiomeStatus.EngineState = "NOT installed: " + ex.Message;
            AltBiomeStatus.EngineOk = false;
            Log?.LogError($"[BetterWorlds] The alt-biome engine could not be installed; the game places its alt biomes as in vanilla: {ex}");
        }
    }

    /// <summary><c>bw_bcupgrade</c>: the Better Continents world upgrade for hosts and dedicated servers (they have no Utilities tab on screen).</summary>
    internal static void RegisterConsoleCommands()
    {
        try
        {
            new Terminal.ConsoleCommand("bw_bcupgrade", "Upgrade a Better Continents world to a BetterWorlds v13 profile: bw_bcupgrade [status | start [2048|4096|8192|16384] [confirm] [clipok] [noalt] | revert | cleanup]",
                args => LegacyContinents.RunConsole(string.Join(" ", args.Args.Skip(1)), msg => args.Context.AddString(msg)),
                isCheat: false, isNetwork: false, onlyServer: false, isSecret: false, allowInDevBuild: false, hideBehindDevCommands: false,
                optionsFetcher: null, alwaysRefreshTabOptions: false, remoteCommand: false, onlyAdmin: true);
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[BetterWorlds] Could not register the bw_bcupgrade console command: {ex.Message}");
        }
    }

    /// <summary>Vanilla builds its command table when the terminal first opens; commands made before that are kept, but register again to be sure.</summary>
    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    private static class Patch_Terminal_InitTerminal
    {
        private static void Postfix()
        {
            RegisterConsoleCommands();
            PoleFixes.RegisterCommands();
            PoleShaderSwap.RegisterCommands();
        }
    }

    private static bool HasHarmonyPatch(Type t)
    {
        try
        {
            return t.GetCustomAttributes(typeof(HarmonyPatch), true).Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool foreignSwapsChecked;

    private void Update()
    {
        if (!foreignSwapsChecked)
        {
            foreignSwapsChecked = true;
            if (harmony != null)
            {
                ForeignPoleSwaps.Bind(harmony);
                ModCompat130.FixEwdPlaceVegetation(harmony);
            }
        }
        PoleClaims.UpdateFields();
        PoleShaderSwap.Tick();
        LiveConfigDirector.ProcessPendingMainThreadEvents();
        LiveBridgeServer.UpdateSnapshot();
        LiveBridgeServer.ProcessMainThreadQueue();
        RebuildScheduler.Pump();
        WorldLayerManager.Pump();
        ProfileSync.Pump();
        DesignMode.Pump();
        DesignDiagnostics.Pump();
    }

    private void OnDestroy()
    {
        try { PoleShaderSwap.Leave(); } catch { }
        LiveBridgeServer.Stop();
        LiveConfigDirector.Shutdown();
        // Game quit: make sure modules get their unload even if no logout hook ran. Guarded and idempotent: it does nothing when the world
        // was already unloaded by Game.Shutdown / ZNet.OnDestroy, so modules never see a second OnWorldUnload.
        WorldLifecycle.Unload("plugin shutdown");
        harmony?.UnpatchSelf();
    }

    private void OnGUI()
    {
        // Render unified in-game studio HUD
        try
        {
            UI.TransferOverlay.OnGUI();
            UI.DesignNotices.OnGUI();
            UI.WorldBuilderStudio.OnGUI();
        }
        catch (Exception ex) when (ex is not ExitGUIException)
        {
            if (!guiFaulted)
            {
                guiFaulted = true;
                Log?.LogError($"[BetterWorlds] Studio GUI error (reported once): {ex}");
            }
        }
    }

    // Harmony Patches binding game lifecycle events to ModuleRegistry

    /// <summary>
    /// OnWorldConfigLoaded: runs BEFORE the WorldGenerator constructor (which calls Pregenerate). Fires for the menu world too
    /// (FejdStartup.Awake), for the host / dedicated server (ZNet.Awake) and for remote clients (ZNet.RPC_PeerInfo).
    /// </summary>
    [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.Initialize), [typeof(World)])]
    private static class Patch_WorldGenerator_ConfigLoaded
    {
        [HarmonyPriority(HarmonyLib.Priority.First)]
        private static void Prefix(World world)
        {
            WorldLifecycle.BeforeWorldInit(world);
        }
    }

    /// <summary>
    /// OnWorldUnload (1): the logout path. Game.Logout -> ContinueLogout -> Game.Shutdown(bool), then the scene change.
    /// A Finalizer (runs whether or not the original threw), not a Prefix: the player profile and the world are saved and ZNetScene / ZNet are shut
    /// down by the original, and the modules' unload must not clear world state before that. The scene change comes after Shutdown returns.
    /// </summary>
    [HarmonyPatch(typeof(Game), "Shutdown")]
    private static class Patch_Game_Shutdown
    {
        private static void Finalizer()
        {
            WorldLifecycle.Unload("Game.Shutdown");
        }
    }

    /// <summary>OnWorldUnload (2): safety net for every other way the session ends (disconnect, scene change). Idempotent with the hook above.</summary>
    [HarmonyPatch(typeof(ZNet), "OnDestroy")]
    private static class Patch_ZNet_OnDestroy
    {
        private static void Prefix()
        {
            WorldLifecycle.Unload("ZNet.OnDestroy");
        }
    }

    [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.Initialize), [typeof(World)])]
    private static class Patch_WorldGenerator_Initialize
    {
        private static void Postfix(World world)
        {
            try
            {
                WorldGenerator? wg = WorldGenerator.instance;
                string worldName = world?.m_name ?? wg?.m_world?.m_name ?? "Menu";
                Log?.LogInfo($"[BetterWorlds] WorldGenerator initialized for world '{worldName}'. Dispatching to modules.");
                if (wg != null)
                {
                    ModuleRegistry.DispatchWorldInit(wg);
                }
            }
            catch (Exception ex)
            {
                Log?.LogError($"[BetterWorlds] Error in WorldGenerator.Initialize postfix: {ex}");
            }
        }
    }

    [HarmonyPatch(typeof(ZoneSystem), nameof(ZoneSystem.Start))]
    private static class Patch_ZoneSystem_Start
    {
        private static void Postfix()
        {
            try
            {
                Log?.LogInfo("[BetterWorlds] World systems loaded. Dispatching OnWorldLoaded to modules.");
                ModuleRegistry.DispatchWorldLoaded();
                BiomeHost.BuBridge.VerifyAfterWorldLoaded();
            }
            catch (Exception ex)
            {
                Log?.LogError($"[BetterWorlds] Error in ZoneSystem.Start postfix: {ex}");
            }
        }
    }

    [HarmonyPatch(typeof(Heightmap), nameof(Heightmap.Regenerate))]
    private static class Patch_Heightmap_Regenerate
    {
        private static void Postfix(Heightmap __instance)
        {
            try
            {
                WaterVolumeAccess.RefreshFor(__instance);        // m_oneDepth / DetectWaterDepth / SetupMaterial are private in the shipped game: see WaterVolumeAccess
                WorldLayerManager.NotifyHeightmapLoaded(__instance);
                ModuleRegistry.DispatchHeightmapRebuilt(__instance);
            }
            catch (Exception ex)
            {
                Log?.LogError($"[BetterWorlds] Error in Heightmap.Regenerate postfix: {ex}");
            }
        }
    }

    /// <summary>
    /// Adds BetterWorlds' excess terrain delta (beyond vanilla's +/-8 m, see TerrainCompExtras) on top of the vanilla result.
    /// Also keeps honouring over-8 values that BetterWorlds 1.1.x wrote straight into m_levelDelta.
    /// </summary>
    [HarmonyPatch(typeof(TerrainComp), nameof(TerrainComp.ApplyToHeightmap))]
    private static class Patch_TerrainComp_ApplyToHeightmap
    {
        private static void Postfix(
            TerrainComp __instance,
            System.Collections.Generic.List<float> heights,
            float[] baseHeights)
        {
            if (!__instance.m_initialized || __instance.m_levelDelta == null || heights == null || baseHeights == null)
                return;

            // 1.1.x worlds: level deltas above the vanilla clamp (level alone; vanilla's own level+smooth maximum of 9 must stay vanilla).
            int count = Mathf.Min(heights.Count, __instance.m_levelDelta.Length, baseHeights.Length);
            for (int i = 0; i < count; i++)
            {
                if (!__instance.m_modifiedHeight[i]) continue;
                float level = __instance.m_levelDelta[i];
                if (Mathf.Abs(level) > TerrainEditHelper.VanillaMaxLevel + 0.001f)
                {
                    heights[i] = baseHeights[i] + level + __instance.m_smoothDelta[i];
                }
            }

            TerrainCompExtras.Apply(__instance, heights);
        }
    }

    /// <summary>
    /// Remembers the heights vanilla applies the TerrainComp to (after all TerrainModifiers) and the base it clamps around, so
    /// <see cref="TerrainEditHelper.SetVertexWorldHeight(Heightmap, TerrainComp?, int, float, float)"/> aims at the right numbers under location levelling.
    /// A class of its own: if a game update renames one of these parameters only this refinement is lost, not the side-table postfix above.
    /// </summary>
    [HarmonyPatch(typeof(TerrainComp), nameof(TerrainComp.ApplyToHeightmap))]
    private static class Patch_TerrainComp_ApplyToHeightmap_Capture
    {
        private static void Prefix(
            TerrainComp __instance,
            System.Collections.Generic.List<float> heights,
            float[] baseHeights,
            Heightmap hm)
        {
            if (__instance == null || !__instance.m_initialized) return;
            TerrainEditHelper.CaptureClampBase(hm, heights, baseHeights);
        }
    }

    /// <summary>Persist the excess-delta side table in the same ZDO, before vanilla writes TCData.</summary>
    [HarmonyPatch(typeof(TerrainComp), "Save")]
    private static class Patch_TerrainComp_Save
    {
        private static void Prefix(TerrainComp __instance, bool paintOnly)
        {
            TerrainCompExtras.BeforeSave(__instance, paintOnly);
        }
    }

    /// <summary>Read the side table back after vanilla loaded TCData (CheckLoad pokes the heightmap right after).</summary>
    [HarmonyPatch(typeof(TerrainComp), "Load")]
    private static class Patch_TerrainComp_Load
    {
        private static void Postfix(TerrainComp __instance, bool __result)
        {
            TerrainCompExtras.AfterLoad(__instance, __result);
        }
    }

    /// <summary>OnZoneGenerated: ZoneSystem.Update calls CreateLocalZones 10x per second; only a call that actually spawned a zone counts.</summary>
    [HarmonyPatch(typeof(ZoneSystem), nameof(ZoneSystem.CreateLocalZones), [typeof(Vector3)])]
    private static class Patch_ZoneSystem_CreateLocalZones
    {
        private static void Postfix(ZoneSystem __instance, Vector3 refPoint, bool __result)
        {
            if (!__result) return;
            try
            {
                ModuleRegistry.DispatchZoneGenerated(__instance, refPoint);
            }
            catch (Exception ex)
            {
                Log?.LogError($"[BetterWorlds] Error in ZoneSystem.CreateLocalZones postfix: {ex}");
            }
        }
    }

    // ---- Studio input isolation (audit H2) ----

    /// <summary>Hotbar / build menu / hotkeys. Blocked while a studio field has focus or the free cursor is over the window.</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.TakeInput))]
    private static class Patch_Player_TakeInput
    {
        private static bool Prefix(ref bool __result)
        {
            if (UI.WorldBuilderStudio.IsBlockingInput)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Movement, jump, attack and camera look. This is the method the game really uses for them; Player.TakeInput does not cover them.
    /// While the studio shows the cursor, look is paused so the view doesn't spin when the mouse moves to the window.
    /// </summary>
    [HarmonyPatch(typeof(PlayerController), "TakeInput")]
    private static class Patch_PlayerController_TakeInput
    {
        private static bool Prefix(bool look, ref bool __result)
        {
            if (look ? UI.WorldBuilderStudio.FreeCursor : UI.WorldBuilderStudio.IsBlockingInput)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// The game locks and hides the cursor every frame in GameCamera.UpdateMouseCapture. While the studio window wants the cursor the vanilla method is
    /// skipped and the cursor is unlocked and shown here instead (no lock/unlock flicker from a postfix fighting vanilla). Left Alt (the aim key) hands the
    /// cursor back to the game.
    /// </summary>
    [HarmonyPatch(typeof(GameCamera), nameof(GameCamera.UpdateMouseCapture))]
    private static class Patch_GameCamera_UpdateMouseCapture
    {
        private static bool Prefix(GameCamera __instance)
        {
            if (!UI.WorldBuilderStudio.FreeCursor) return true;
            // keep vanilla's debug toggle (Ctrl+F1) working
            if (DemoMode.Disabled && ZInput.GetKeyDown(KeyCode.F1) && ZInput.GetKey(KeyCode.LeftControl))
                __instance.m_mouseCapture = !__instance.m_mouseCapture;
            ZCursor.LockState = CursorLockMode.None;
            ZCursor.Show();
            return false;
        }
    }

    /// <summary>
    /// Enter and Escape typed into a studio text field must not also open the game's chat or menu. Both read through ZInput (Chat.Update:
    /// GetButtonDown("Chat"); Menu.Update / Chat / InventoryGui: GetKeyDown(Escape)), so they are masked while a studio field has keyboard focus.
    /// The studio's own Escape handling uses the IMGUI event and is unaffected.
    /// </summary>
    /// <summary>
    /// What the masks hid last frame. A tool key stops being "held" on the very frame the game gets its Up event, so the live mask no longer applies then; remembering
    /// the previous frame's masked keys / buttons lets the Up be hidden too (or the game would see an Up it never saw the Down / Held of: the radial menu closes, a
    /// held action fires on release).
    /// </summary>
    internal static class InputMaskMemory
    {
        private static int frame = -1;
        private static HashSet<string> prevButtons = new(), curButtons = new();
        private static HashSet<KeyCode> prevKeys = new(), curKeys = new();

        private static void Roll()
        {
            int f = Time.frameCount;
            if (f == frame) return;
            if (f == frame + 1) { (prevButtons, curButtons) = (curButtons, prevButtons); (prevKeys, curKeys) = (curKeys, prevKeys); }
            else { prevButtons.Clear(); prevKeys.Clear(); }
            curButtons.Clear();
            curKeys.Clear();
            frame = f;
        }

        public static void NoteButton(string name) { Roll(); curButtons.Add(name); }
        public static void NoteKey(KeyCode key) { Roll(); curKeys.Add(key); }
        public static bool ButtonWasMasked(string name) { Roll(); return prevButtons.Contains(name); }
        public static bool KeyWasMasked(KeyCode key) { Roll(); return prevKeys.Contains(key); }

        /// <summary>A Down / Held answer is being hidden: remember it for the Up that follows.</summary>
        public static bool MaskButton(string name)
        {
            if (!StudioHotkeys.MasksButton(name)) return false;
            NoteButton(name);
            return true;
        }

        public static bool MaskKey(KeyCode key)
        {
            if (!StudioHotkeys.MasksKey(key)) return false;
            NoteKey(key);
            return true;
        }
    }

    [HarmonyPatch(typeof(ZInput), nameof(ZInput.GetButtonDown), [typeof(string)])]
    private static class Patch_ZInput_GetButtonDown
    {
        private static void Postfix(string name, ref bool __result)
        {
            if (!__result) return;                      // runs every frame, many times: the common case is one comparison
            if ((name == "Chat" || name == "JoyChat") && UI.WorldBuilderStudio.TextFieldFocused) __result = false;
            else if (InputMaskMemory.MaskButton(name)) __result = false;
        }
    }

    [HarmonyPatch(typeof(ZInput), nameof(ZInput.GetButton), [typeof(string)])]
    private static class Patch_ZInput_GetButton
    {
        private static void Postfix(string name, ref bool __result)
        {
            if (__result && InputMaskMemory.MaskButton(name)) __result = false;
        }
    }

    [HarmonyPatch(typeof(ZInput), nameof(ZInput.GetButtonUp), [typeof(string)])]
    private static class Patch_ZInput_GetButtonUp
    {
        private static void Postfix(string name, ref bool __result)
        {
            if (!__result) return;
            if (StudioHotkeys.MasksButton(name) || InputMaskMemory.ButtonWasMasked(name)) __result = false;       // also the release frame
        }
    }

    [HarmonyPatch(typeof(ZInput), nameof(ZInput.GetKeyDown), [typeof(KeyCode), typeof(bool)])]
    private static class Patch_ZInput_GetKeyDown
    {
        private static void Postfix(KeyCode key, ref bool __result)
        {
            if (!__result) return;
            if (key == KeyCode.Escape && (UI.WorldBuilderStudio.IsVisible || UI.WorldBuilderStudio.JustClosedByEscape)) __result = false;
            else if (InputMaskMemory.MaskKey(key)) __result = false;
        }
    }

    [HarmonyPatch(typeof(ZInput), nameof(ZInput.GetKey), [typeof(KeyCode), typeof(bool)])]
    private static class Patch_ZInput_GetKey
    {
        private static void Postfix(KeyCode key, ref bool __result)
        {
            if (__result && InputMaskMemory.MaskKey(key)) __result = false;
        }
    }

    [HarmonyPatch(typeof(ZInput), nameof(ZInput.GetKeyUp), [typeof(KeyCode), typeof(bool)])]
    private static class Patch_ZInput_GetKeyUp
    {
        private static void Postfix(KeyCode key, ref bool __result)
        {
            if (!__result) return;
            if (StudioHotkeys.MasksKey(key) || InputMaskMemory.KeyWasMasked(key)) __result = false;       // also the release frame
        }
    }

    // ---- Terrain rebuild plumbing ----

    /// <summary>
    /// HeightmapBuilder.Build runs on vanilla's builder thread. The prefix tags the item with the current config epoch; the postfix redoes an item
    /// whose configuration changed while it was being built, so stale heights never reach the ready list (see RebuildScheduler).
    /// </summary>
    [HarmonyPatch(typeof(HeightmapBuilder), "Build")]
    private static class Patch_HeightmapBuilder_Build
    {
        private static void Prefix(HeightmapBuilder.HMBuildData __0)
        {
            RebuildScheduler.OnBuildStart(__0);
        }

        private static void Postfix(HeightmapBuilder __instance, HeightmapBuilder.HMBuildData __0)
        {
            RebuildScheduler.OnBuildEnd(__instance, __0);
        }
    }

    // ---- Multiplayer profile sync (contract section 6) ----

    /// <summary>Server: send the BetterWorlds profile right before the vanilla PeerInfo on the same ZRpc.</summary>
    [HarmonyPatch(typeof(ZNet), "SendPeerInfo")]
    private static class Patch_ZNet_SendPeerInfo
    {
        private static void Prefix(ZNet __instance, ZRpc rpc)
        {
            ProfileSync.SendProfile(__instance, rpc);
        }
    }

    /// <summary>Client: register the profile RPC as soon as the connection exists.</summary>
    [HarmonyPatch(typeof(ZNet), "OnNewConnection")]
    private static class Patch_ZNet_OnNewConnection
    {
        private static void Postfix(ZNet __instance, ZNetPeer peer)
        {
            ProfileSync.RegisterClient(__instance, peer);
            ProfileSync.RegisterServer(__instance, peer);
        }
    }

    /// <summary>
    /// Client: when the server's profile was refused (incompatible protocol, mismatching modules, a failed or incomplete world-data transfer) the vanilla
    /// PeerInfo that follows it on the same connection must not run: it would initialise a world generator with the wrong profile before the disconnect
    /// lands. The server holds a join one step earlier, in <see cref="Patch_ZRpc_Register_PeerInfo"/>.
    /// </summary>
    [HarmonyPatch(typeof(ZNet), "RPC_PeerInfo")]
    private static class Patch_ZNet_RPC_PeerInfo
    {
        [HarmonyPriority(HarmonyLib.Priority.First)]
        private static bool Prefix(ZNet __instance) => !ProfileSync.ShouldSkipPeerInfo(__instance);
    }

    /// <summary>
    /// Server: a joining BetterWorlds client's PeerInfo is held while its world data (maps, blobs) is delivered, then released. The hold wraps the handler
    /// ZNet registers for "PeerInfo" on each connection (as Better Continents does), so ZNet.RPC_PeerInfo, with every other mod's prefixes and postfixes,
    /// runs ONCE, on the release. A prefix on RPC_PeerInfo that returns false cannot hold it: the other prefixes and all postfixes still run on the held
    /// call. ServerSync's then wrap the connection's socket, which hid the Steam socket from the send-rate raise (150 KB/s joins) and left a wrapper where
    /// the release's session-ticket check needs the ZSteamSocket (a NullReferenceException: nobody could join; 0.11.0 on a 73-mod server, fixed in 0.11.1).
    /// </summary>
    [HarmonyPatch]
    private static class Patch_ZRpc_Register_PeerInfo
    {
        private static MethodBase TargetMethod() =>
            typeof(ZRpc).GetMethods()
                .Where(m => m.Name == nameof(ZRpc.Register) && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1)
                .First(m =>
                {
                    ParameterInfo[] p = m.GetParameters();
                    return p.Length == 2 && p[0].ParameterType == typeof(string)
                        && p[1].ParameterType == typeof(Action<,>).MakeGenericType(typeof(ZRpc), m.GetGenericArguments()[0]);
                })
                .MakeGenericMethod(typeof(ZPackage));

        // The generic body may be shared by every reference-type Register<T>: f is only read once the name says it is the PeerInfo handler.
        private static void Prefix(string name, ref Action<ZRpc, ZPackage> f)
        {
            if (name != "PeerInfo" || f == null) return;
            ZNet? znet = ZNet.instance;
            if (znet == null || !znet.IsServer()) return;
            Action<ZRpc, ZPackage> vanilla = f;
            f = (rpc, pkg) => ProfileSync.OnPeerInfo(znet, rpc, pkg, () => vanilla(rpc, pkg));
        }
    }

    /// <summary>
    /// The game leaving a server (menu, logout, quit) goes through ZNet.StopAll and disposes the peers WITHOUT calling Disconnect: an unfinished download is
    /// closed here, quietly, so the player is not shown a "connection lost" error for something they chose to do.
    /// </summary>
    [HarmonyPatch(typeof(ZNet), "StopAll")]
    private static class Patch_ZNet_StopAll
    {
        private static void Postfix()
        {
            ProfileSync.OnClientStopped();
        }
    }

    /// <summary>Forget a connection's join state (server) or stop an unfinished download (client).</summary>
    [HarmonyPatch(typeof(ZNet), nameof(ZNet.Disconnect))]
    private static class Patch_ZNet_Disconnect
    {
        private static void Postfix(ZNet __instance, ZNetPeer peer)
        {
            ProfileSync.OnPeerDisconnected(__instance, peer);
        }
    }

    /// <summary>Show why the connection was refused (missing / different PNG) on the connection-failed panel.</summary>
    [HarmonyPatch(typeof(FejdStartup), "ShowConnectError")]
    private static class Patch_FejdStartup_ShowConnectError
    {
        private static void Postfix(FejdStartup __instance)
        {
            string? msg = ProfileSync.TakePendingMessage();
            if (msg == null) return;
            __instance.m_connectionFailedPanel.SetActive(true);
            __instance.m_connectionFailedError.text = msg;
        }
    }
}
