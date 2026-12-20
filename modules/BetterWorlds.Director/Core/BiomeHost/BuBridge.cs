using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using BepInEx.Bootstrap;
using BepInEx.Configuration;

namespace BetterWorlds.Director.Core.BiomeHost;

/// <summary>
/// The seam between BetterWorlds and the BiomeUpgrade plugin (<c>wubarrk.biomeupgrade</c>, DESIGN.md of BiomeUpgrade). BetterWorlds is a HOST ADAPTER there: it tells BiomeUpgrade where a world's upgrade
/// state is stored (the world's profile folder), which points its painted biome map decides, and its radius.
///
/// This class never names a BiomeUpgrade type, so it loads, and every BetterWorlds module can call it, with BiomeUpgrade absent. The one class that does name them (<see cref="BuHost"/>, in
/// <c>BuHost.cs</c>) is reached only through <see cref="RegisterCore"/>, a method nothing inlines and nothing calls unless the plugin is in the chainloader: the runtime resolves a method's types when it
/// compiles the method, so without the plugin <see cref="BuHost"/> is never loaded.
///
/// Public because BetterLands (another assembly) reads the hooks. Everything here is safe on any thread unless a member says otherwise.
/// </summary>
public static class BuBridge
{
    public const string PluginGuid = BuRules.PluginGuid;

    private static ConfigEntry<string>? gatedEntry;
    private static volatile HashSet<string> gated = BuRules.ParseGated(BuRules.DefaultGatedBiomes);
    private static volatile bool hostRegistered;

    /// <summary>BiomeUpgrade registered BetterWorlds as the host of worlds it owns (this game runs BiomeUpgrade and its API matched).</summary>
    public static bool HostRegistered => hostRegistered;

    // ---- hooks other modules set --------------------------------------------------------------------------------------------

    /// <summary>
    /// Set by BetterLands: does the painted biome map decide the point (real metres, BetterWorlds' x and z)? Called from heightmap-builder threads: no Unity API, no allocation. Null = nothing paints.
    /// </summary>
    public static volatile Func<float, float, bool>? CoverageProbe;

    /// <summary>
    /// Set when BiomeUpgrade registered the host: <c>Api.IsLegacy(x, z, preGeneration)</c>. True = a biome mod must do nothing at the point. Null while BiomeUpgrade is absent (then nothing is legacy).
    /// </summary>
    public static volatile Func<float, float, bool, bool>? LegacyProbe;

    /// <summary>
    /// Set when BiomeUpgrade registered the host: compares the server's state text (this world's <see cref="BuStateFile.FileName"/> as the join profile delivered it, null when the server has none) with the state
    /// BiomeUpgrade itself works with. Null = they agree; otherwise what differs, in words.
    /// </summary>
    public static volatile Func<string?, string?>? CoreAgreement;

    /// <summary>The painted biome map decides this point (BiomeUpgrade's <c>CoversPoint</c>). False without a map. Never throws.</summary>
    public static bool Covers(float realX, float realZ)
    {
        try { float k = Scale(); return CoverageProbe?.Invoke(realX / k, realZ / k) ?? false; }      // BiomeUpgrade passes real metres; BetterLands' map is in game coordinates
        catch (Exception) { return false; }
    }

    // ---- the pin ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Set when BiomeUpgrade registered the host: <c>Api.CoordinateScale</c>, what to multiply a coordinate seen in a GetBiome postfix by to get real metres (Expand World Size's stretch; 1 without it, and
    /// BetterWorlds wants it at 1). Null = 1.
    /// </summary>
    public static volatile Func<float>? CoordinateScaleProbe;

    private static float Scale()
    {
        Func<float>? f = CoordinateScaleProbe;
        if (f == null) return 1f;
        try { float s = f(); return s > 0f ? s : 1f; }
        catch (Exception) { return 1f; }
    }

    /// <summary>
    /// The pin applies at this point (game coordinates, as BetterLands sees them) for the painted biomes BiomeUpgrade gates: true while BiomeUpgrade says the point is legacy: explored ground, a world with no
    /// state, and the whole of <c>WorldGenerator.Pregenerate</c> on the calling thread (BiomeUpgrade keeps that flag itself). False without BiomeUpgrade. Safe on builder threads.
    /// </summary>
    public static bool IsLegacy(float x, float z)
    {
        Func<float, float, bool, bool>? f = LegacyProbe;
        if (f == null) return false;
        try { float k = Scale(); return f(x * k, z * k, false); }
        catch (Exception) { return true; }          // a failing check must never let a new biome reach explored ground
    }

    // ---- gated names ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Is this EWD biome name one whose painted pixels BiomeUpgrade's pin applies to (config <c>[BiomeUpgrade] GatedBiomes</c>, default "wastes")? False while BiomeUpgrade is not the registered host:
    /// without it every painted pixel behaves as it always did.
    /// </summary>
    public static bool IsGated(string? name) => hostRegistered && name != null && gated.Contains(name);

    /// <summary>For the offline tests: pretend BiomeUpgrade is (true) or is not (false) the registered host.</summary>
    internal static void SetHostRegisteredForTests(bool registered) => hostRegistered = registered;

    internal static void SetGatedForTests(string? text) => gated = BuRules.ParseGated(text);

    // ---- start-up --------------------------------------------------------------------------------------------------------------

    /// <summary>Binds the config entry and, when the BiomeUpgrade plugin is loaded, registers BetterWorlds as a host. Director's <c>Awake</c>, once; never throws.</summary>
    internal static void Initialize(ConfigFile? config)
    {
        try
        {
            if (config != null)
            {
                gatedEntry = config.Bind("BiomeUpgrade", "GatedBiomes", BuRules.DefaultGatedBiomes,
                    "Only used while the BiomeUpgrade mod is installed. The names of the Expand World Data biomes (comma separated, as in biomemap_names.json) whose painted pixels on biomemap.png " +
                    "BiomeUpgrade's pin applies to: such a pixel takes effect only outside the ground a world had explored when it was upgraded, and never while the world's rivers are drawn. " +
                    "Default: wastes (The Wastes). Read at start-up.");
                gated = BuRules.ParseGated(gatedEntry.Value);
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BiomeUpgrade] Could not bind the config entry: {ex.Message}");
        }
        TryRegisterHost();
    }

    private static bool PluginLoaded()
    {
        try { return Chainloader.PluginInfos != null && Chainloader.PluginInfos.ContainsKey(PluginGuid); }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Registers the host with BiomeUpgrade when the plugin is loaded. A plugin of another API (a member or type missing) is said once, and BetterWorlds runs as if it were not there.
    /// </summary>
    internal static bool TryRegisterHost()
    {
        if (hostRegistered) return true;
        if (!PluginLoaded()) return false;
        try
        {
            hostRegistered = RegisterCore();
            return hostRegistered;
        }
        catch (Exception ex) when (ex is TypeLoadException || ex is MissingMemberException || ex is FileNotFoundException || ex is FileLoadException || ex is BadImageFormatException)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BiomeUpgrade] The BiomeUpgrade plugin is installed but its API is not the one this BetterWorlds was built for ({ex.GetType().Name}: {ex.Message}). " +
                                                  "BetterWorlds does not act as its host; worlds it manages get no upgrade state. Update BiomeUpgrade or BetterWorlds.");
            return false;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BiomeUpgrade] BetterWorlds could not register as a host of BiomeUpgrade: {ex}");
            return false;
        }
    }

    /// <summary>The only place the registration happens; NoInlining keeps every BiomeUpgrade type out of the methods that run without the plugin.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool RegisterCore()
    {
#if HAS_BIOMEUPGRADE
        return BuRegistrar.Register();
#else
        BetterWorldsDirector.Log?.LogWarning("[BiomeUpgrade] The BiomeUpgrade plugin is installed, but this BetterWorlds was built without its API (the build did not find BiomeUpgrade.dll); BetterWorlds is not its host.");
        return false;
#endif
    }

    /// <summary>
    /// A client of somebody else's server, once the world's systems are up: BiomeUpgrade has its own copy of the state (it sends one itself ahead of the PeerInfo); the join profile carried another, from the
    /// same world's folder. They must be the same state; if not, this client would generate ground the server does not, and it is said as loudly as the log can.
    /// </summary>
    internal static void VerifyAfterWorldLoaded()
    {
        if (!hostRegistered || !WorldConfigStore.IsRemoteClient) return;
        try
        {
            Func<string?, string?>? check = CoreAgreement;
            if (check == null) return;
            string? served = WorldConfigStore.ReadText(BuStateFile.FileName);
            string? diff = check(served);
            if (diff == null)
                BetterWorldsDirector.Log?.LogInfo("[BiomeUpgrade] The upgrade state BiomeUpgrade holds is the one the server's BetterWorlds profile carried" + (served == null ? " (none)." : "."));
            else
                BetterWorldsDirector.Log?.LogError("[BiomeUpgrade] THIS CLIENT AND THE SERVER DISAGREE ABOUT THE WORLD'S UPGRADE STATE: " + diff +
                                                   ". Terrain and biomes near the upgrade will differ from the server's. Reconnect; if it stays, the server's BiomeUpgrade or BetterWorlds is another version.");
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning("[BiomeUpgrade] The client's state could not be compared with the server's: " + ex.Message);
        }
    }

    // ---- the state of a world, kept in its profile folder ---------------------------------------------------------------------

    private static readonly object PendingLock = new();
    private static long pendingUid;
    private static string? pendingText;
    private static string pendingWorld = "";

    /// <summary>
    /// Writes the state text into the world's profile folder (the world's folder must already exist: <c>BeginWorld</c> decides a world is new by the folder's absence, so nothing here makes it). When the folder
    /// is not there yet (BiomeUpgrade writes a NEW world's state before the world begins), the text is kept and written the moment the folder exists (<see cref="FlushPending"/>).
    /// </summary>
    internal static void StoreState(World world, string text)
    {
        string? dir = WorldConfigStore.ExistingProfileDir(world);
        if (dir == null)
        {
            lock (PendingLock) { pendingUid = world.m_uid; pendingText = text; pendingWorld = world.m_name; }
            BetterWorldsDirector.Log?.LogInfo($"[BiomeUpgrade] World '{world.m_name}' has no BetterWorlds folder yet; its upgrade state is kept and written when the world begins.");
            return;
        }
        WriteState(dir, text, world.m_name);
    }

    private static void WriteState(string dir, string text, string worldName)
    {
        // (Not through WorldConfigStore.WriteBytes: a frozen world refuses worldgen files there, and this file is exactly what an upgrade of a played world has to write.)
        string path = BuStateFile.PathIn(dir);
        try { LiveConfigDirector.RecordSelfWrite(path, System.Text.Encoding.UTF8.GetBytes(text)); } catch (Exception) { /* the watcher only needs the hint */ }
        if (BuStateFile.Write(dir, text, out string error))
        {
            ProfileSync.InvalidatePrepared();       // the next client that joins gets it; clients already inside keep the ground they have until they rejoin (the upgrade asks for a restart)
            BetterWorldsDirector.Log?.LogInfo($"[BiomeUpgrade] Saved the upgrade state of world '{worldName}' to {BuStateFile.FileName}.");
        }
        else
        {
            BetterWorldsDirector.Log?.LogError($"[BiomeUpgrade] The upgrade state of world '{worldName}' could NOT be saved: {error}. The world is not upgraded.");
            throw new IOException("the BiomeUpgrade state could not be saved: " + error);
        }
    }

    /// <summary>After <c>BeginWorld</c> made (or found) the world's folder: writes a state BiomeUpgrade handed over before it existed. Main thread.</summary>
    internal static void FlushPending()
    {
        string? text; long uid; string name;
        lock (PendingLock) { text = pendingText; uid = pendingUid; name = pendingWorld; pendingText = null; }
        if (text == null) return;
        string? dir = WorldConfigStore.ActiveWorldDir;
        if (dir == null || !Directory.Exists(dir))
        {
            BetterWorldsDirector.Log?.LogWarning($"[BiomeUpgrade] The upgrade state kept for world '{name}' (uid {uid}) found no BetterWorlds folder to go into and was dropped.");
            return;
        }
        try { WriteState(dir, text, name); }
        catch (Exception) { /* WriteState logged it */ }
    }

    /// <summary>The state text of a world: on a client the server's copy from the join profile, otherwise the world's folder (the file, or its .bak). Null = none.</summary>
    internal static string? LoadStateText(World world, out string problem)
    {
        problem = "";
        if (WorldConfigStore.IsRemoteClient)
        {
            string? served = WorldConfigStore.ReadText(BuStateFile.FileName);
            if (served != null)
            {
                BuStatePeek peek = BuStateFile.Peek(served);
                if (!peek.Ok) { problem = BuStateFile.FileName + " from the server: " + peek.Problem; return null; }
            }
            return served;
        }
        string? dir = WorldConfigStore.ExistingProfileDir(world);
        string? text = BuStateFile.Read(dir, out string source, out string readProblem);
        problem = readProblem;
        return text;
    }

    /// <summary>
    /// Does BetterWorlds keep this world's state? (The rule is <see cref="BuRules.Owns"/>; this reads the game for its inputs.)
    /// </summary>
    internal static bool OwnsWorld(World? world)
    {
        if (world == null || world.m_menu) return false;
        bool bc;
        try
        {
            // the very classifier BeginWorld asks (so BetterWorlds' own decision about the world and its ownership of the state cannot differ)
            bc = WorldConfigStore.IsLegacyWorld || (WorldConfigStore.LegacyClassifier(world)?.Kind ?? LegacyKind.None) != LegacyKind.None
                 || WorldConfigStore.IsBetterContinentsProfile(WorldConfigStore.ExistingProfileDir(world));
        }
        catch (Exception) { bc = true; }          // cannot tell: stay out, Better Continents' host or the default one decides
        return BuRules.Owns(true, bc, WorldConfigStore.IsRemoteClient, WorldConfigStore.ServerProfileReceived);
    }

    /// <summary>The world's real radius in metres (world.json), 10000 when BetterWorlds has not applied a size.</summary>
    internal static float RealWorldRadius()
    {
        try { return WorldConfigStore.ActiveGeometry.WorldRadius; }
        catch (Exception) { return 10000f; }
    }

    /// <summary>Does the server's current world carry a BiomeUpgrade state? (Join decisions.)</summary>
    internal static bool ServerWorldHasState()
    {
        try { return WorldConfigStore.Exists(BuStateFile.FileName); }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Client, when the server's profile arrived and before the game starts the world: refuses or warns as <see cref="BuRules.ClientCheck"/> says. Returns the refusal text, or null to go on.
    /// </summary>
    internal static string? CheckServerProfile(IDictionary<string, byte[]> files, string serverVersion)
    {
        bool has = files.TryGetValue(BuStateFile.FileName, out byte[]? bytes) && bytes != null;
        string? text = has ? System.Text.Encoding.UTF8.GetString(bytes!) : null;
        bool plugin = PluginLoaded();
        BuClientVerdict v = BuRules.ClientCheck(has, text, plugin, serverVersion, out string message);
        if (v == BuClientVerdict.Warn) BetterWorldsDirector.Log?.LogWarning("[BiomeUpgrade] " + message);
        return v == BuClientVerdict.Refuse ? message : null;
    }
}
