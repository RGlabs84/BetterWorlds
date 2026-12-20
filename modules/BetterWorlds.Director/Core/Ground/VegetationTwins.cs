// Derived from Better Continents 10 (LGPL-2.1): VegetationTwins.cs (the twin guard, its scan and bc_twins).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Vegetation twins: two copies of one prefab standing in (nearly) one spot.
/// <para>
/// <c>ZoneSystem.PlaceVegetation</c> seeds each entry's random numbers with the world seed, the zone and the prefab name and draws x and z as centre +- u * (32 - m_groupRadius). So two entries for one
/// prefab that both apply in a zone draw the same spots (a vegetation map's <c>+Plant</c>, a planted alt-biome combo, a few vanilla pairs), and a zone filled a second time over its own objects draws every
/// spot again, exactly. The game's only guard is a ray down for entries with m_blockCheck, blind to a zone's objects while they are only data.
/// </para>
/// <para>
/// The guard (Better Continents had it in every world; here a world rule, <c>maps_worldgen.json</c> TwinGuard, on for worlds created by 0.11.2 or later): a vegetation entry's placement is skipped within
/// <see cref="Radius"/> (1 m, horizontal) of an object of the same prefab that already stands in its zone, or that another entry placed in the same pass. An entry never blocks its own placements, so a prefab
/// with a single entry keeps its vanilla density and groups. <c>bw_twins</c> finds and removes the twins a world already has.
/// </para>
/// </summary>
public static class VegetationTwins
{
    /// <summary>Horizontal metres.</summary>
    public const float Radius = 1f;
    /// <summary>A zone filled twice puts each copy on the very same x and z; 10 cm allows for rounding.</summary>
    public const float ExactRadius = 0.1f;

    public static bool Within(float ax, float az, float bx, float bz, float radius)
    {
        float dx = ax - bx, dz = az - bz;
        return dx * dx + dz * dz <= radius * radius;
    }

    /// <summary>One PlaceVegetation pass over one zone. No Unity objects, so the offline tests drive it directly.</summary>
    public sealed class Pass
    {
        private readonly Dictionary<int, List<(float X, float Z)>> before = new Dictionary<int, List<(float X, float Z)>>();
        private readonly Dictionary<int, List<(float X, float Z, int Entry)>> placed = new Dictionary<int, List<(float X, float Z, int Entry)>>();
        public int SkippedBefore { get; private set; }
        public int SkippedOther { get; private set; }

        /// <summary>An object that stood in the zone before this pass.</summary>
        public void AddBefore(int prefab, float x, float z)
        {
            if (!before.TryGetValue(prefab, out var list)) before[prefab] = list = new List<(float X, float Z)>();
            list.Add((x, z));
        }

        /// <summary>
        /// True when the placement would make a twin, so the caller skips it; otherwise it is recorded as placed. <paramref name="entry"/> is the entry's turn in the pass, not the entry: a list holding one
        /// entry twice must not double either.
        /// </summary>
        public bool Skip(int prefab, int entry, float x, float z)
        {
            if (before.TryGetValue(prefab, out var old))
                foreach (var p in old)
                    if (Within(p.X, p.Z, x, z, Radius))
                    {
                        SkippedBefore++;
                        return true;
                    }
            if (!placed.TryGetValue(prefab, out var now)) placed[prefab] = now = new List<(float X, float Z, int Entry)>();
            foreach (var p in now)
                if (p.Entry != entry && Within(p.X, p.Z, x, z, Radius))
                {
                    SkippedOther++;
                    return true;
                }
            now.Add((x, z, entry));
            return false;
        }
    }

    /// <summary>Since the game started, for bw_twins.</summary>
    internal static int SkippedBefore, SkippedOther, ZonesFilledAgain;

    /// <summary>A pass is over: its counts join the totals; a zone filled again over its own objects is logged (the first five, then every thousandth).</summary>
    internal static void Ended(Pass pass, Vector2s zone)
    {
        SkippedBefore += pass.SkippedBefore;
        SkippedOther += pass.SkippedOther;
        if (pass.SkippedBefore <= 0) return;
        ZonesFilledAgain++;
        if (ZonesFilledAgain <= 5 || ZonesFilledAgain % 1000 == 0)
            BetterWorldsDirector.Log?.LogInfo($"[VegetationTwins] Zone {zone.x}, {zone.y} was filled with vegetation again over its own objects: the twin guard kept {pass.SkippedBefore} copies out " +
                                              $"({ZonesFilledAgain} such zones since the game started).");
    }

    /// <summary>A new pass for a zone, holding the zone's objects so far (an earlier fill, the location placed just before). Main thread; ZDOMan on the host.</summary>
    internal static Pass BeginPass(Vector2s zone)
    {
        var pass = new Pass();
        ZDOMan? man = ZDOMan.instance;
        if (man == null) return pass;
        ZoneSystem.SectorIndex index = ZoneSystem.SectorToIndex(zone);
        List<ZDO>?[]? sectors = man.m_objectsBySector;
        List<ZDO>? objects = sectors != null && index.Sector < sectors.Length ? sectors[index.Sector] : null;
        if (objects == null || objects.Count == 0) return pass;
        // ZDOMan.DestroyZDO only queues: a reset that empties and refills a zone in one go still lists the old objects.
        HashSet<ZDOID>? leaving = man.m_destroySendList.Count > 0 ? new HashSet<ZDOID>(man.m_destroySendList) : null;
        foreach (ZDO zdo in objects)
        {
            if (zdo == null || (leaving != null && leaving.Contains(zdo.m_uid))) continue;
            Vector3 p = zdo.GetPosition();
            // A sector list can hold other zones' objects (everything beyond the sector grid shares sector 0, and a wide grid wraps).
            if (ZoneSystem.GetZone(p) != zone) continue;
            pass.AddBefore(zdo.GetPrefab(), p.x, p.z);
        }
        return pass;
    }

    // ------------------------------------------------------------------------------------------------------------ the scan (bw_twins)

    /// <summary>One object in a twin scan: read from the world by bw_twins, or made up by the offline tests.</summary>
    public sealed class Item
    {
        public int Prefab;
        public float X, Y, Z;
        public int ZoneX, ZoneZ;
        /// <summary>ZDOID parts, for a stable choice between equals.</summary>
        public long User;
        public uint Id;
        /// <summary>Made by a player: never removed.</summary>
        public bool Keep;
        /// <summary>A prefab players can grow (Plant.m_grownPrefabs): crops stand close on purpose, so only copies on one spot go.</summary>
        public bool Planted;
        public object? Tag;
    }

    public sealed class Scan
    {
        public int Objects;
        /// <summary>Same-prefab pairs: exact = on one spot (a zone filled twice), near = within the radius but apart.</summary>
        public int ExactPairs, NearPairs;
        public readonly Dictionary<int, int> PairsByPrefab = new Dictionary<int, int>();
        public readonly Dictionary<(int X, int Z), int> PairsByZone = new Dictionary<(int X, int Z), int>();
        public readonly HashSet<(int X, int Z)> ExactZones = new HashSet<(int X, int Z)>();
        /// <summary>The extra copies, so that no two of what is left are twins by the removal rule.</summary>
        public readonly List<Item> Remove = new List<Item>();
    }

    private static int Cell(float v, float size) => (int)Math.Floor(v / size);

    /// <summary>
    /// Every same-prefab pair within radius, and the extra copies: exact twins only when <paramref name="exactOnly"/> (near ones too otherwise, but for planted prefabs only exact ones), never an object a
    /// player made. Of each set of twins the one nearest the ground stays (after a terrain change an older copy floats or is buried), then the lowest ZDOID. <paramref name="ground"/> is asked only for
    /// objects that have a twin.
    /// </summary>
    public static Scan Find(IReadOnlyList<Item> items, float radius, bool exactOnly, Func<Item, float> ground)
    {
        radius = Math.Max(radius, ExactRadius);
        var scan = new Scan { Objects = items.Count };
        var grid = new Dictionary<(int Prefab, int X, int Z), List<int>>();
        for (int i = 0; i < items.Count; i++)
        {
            var key = (items[i].Prefab, Cell(items[i].X, radius), Cell(items[i].Z, radius));
            if (!grid.TryGetValue(key, out var list)) grid[key] = list = new List<int>();
            list.Add(i);
        }
        var twins = new Dictionary<int, List<(int Other, bool Exact)>>();
        void Link(int a, int b, bool exact)
        {
            if (!twins.TryGetValue(a, out var list)) twins[a] = list = new List<(int Other, bool Exact)>();
            list.Add((b, exact));
        }
        for (int i = 0; i < items.Count; i++)
        {
            var a = items[i];
            int cx = Cell(a.X, radius), cz = Cell(a.Z, radius);
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!grid.TryGetValue((a.Prefab, cx + dx, cz + dz), out var cell)) continue;
                    foreach (int j in cell)
                    {
                        if (j <= i) continue;
                        var b = items[j];
                        if (!Within(a.X, a.Z, b.X, b.Z, radius)) continue;
                        bool exact = Within(a.X, a.Z, b.X, b.Z, ExactRadius);
                        if (exact)
                        {
                            scan.ExactPairs++;
                            scan.ExactZones.Add((a.ZoneX, a.ZoneZ));
                        }
                        else
                            scan.NearPairs++;
                        scan.PairsByPrefab[a.Prefab] = scan.PairsByPrefab.TryGetValue(a.Prefab, out var n) ? n + 1 : 1;
                        var zone = (a.ZoneX, a.ZoneZ);
                        scan.PairsByZone[zone] = scan.PairsByZone.TryGetValue(zone, out var z) ? z + 1 : 1;
                        Link(i, j, exact);
                        Link(j, i, exact);
                    }
                }
        }
        var order = twins.Keys
            .Select(i => (Index: i, Off: Math.Abs(items[i].Y - ground(items[i]))))
            .Select(t => (t.Index, Off: float.IsNaN(t.Off) ? 0f : t.Off))
            .OrderBy(t => items[t.Index].Keep ? 0 : 1)
            .ThenBy(t => t.Off)
            .ThenBy(t => items[t.Index].User)
            .ThenBy(t => items[t.Index].Id)
            .Select(t => t.Index);
        var kept = new HashSet<int>();
        var removed = new HashSet<int>();
        foreach (int i in order)
        {
            if (removed.Contains(i)) continue;
            kept.Add(i);
            foreach (var (j, exact) in twins[i])
            {
                if (kept.Contains(j) || removed.Contains(j) || items[j].Keep) continue;
                if (!exact && (exactOnly || items[j].Planted)) continue;
                removed.Add(j);
                scan.Remove.Add(items[j]);
            }
        }
        return scan;
    }

    /// <summary>What this machine holds of the vegetation: every prefab of <c>ZoneSystem.m_vegetation</c> (Expand World Data's included). Main thread.</summary>
    internal static List<Item> Collect(out Dictionary<int, string> names)
    {
        names = new Dictionary<int, string>();
        foreach (ZoneSystem.ZoneVegetation vegetation in ZoneSystem.instance.m_vegetation)
            if (vegetation != null && vegetation.m_prefab)
                names[vegetation.m_prefab.name.GetStableHashCode()] = vegetation.m_prefab.name;
        var planted = new HashSet<int>();
        foreach (GameObject prefab in ZNetScene.instance.m_prefabs)
            if (prefab && prefab.TryGetComponent<Plant>(out var plant) && plant.m_grownPrefabs != null)
                foreach (GameObject grown in plant.m_grownPrefabs)
                    if (grown)
                        planted.Add(grown.name.GetStableHashCode());
        var items = new List<Item>();
        foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
        {
            int prefab = zdo.GetPrefab();
            if (!names.ContainsKey(prefab)) continue;
            Vector3 p = zdo.GetPosition();
            Vector2s zone = ZoneSystem.GetZone(p);
            items.Add(new Item
            {
                Prefab = prefab,
                X = p.x,
                Y = p.y,
                Z = p.z,
                ZoneX = zone.x,
                ZoneZ = zone.y,
                User = zdo.m_uid.UserID,
                Id = zdo.m_uid.ID,
                Keep = zdo.GetLong(ZDOVars.s_creator) != 0,
                Planted = planted.Contains(prefab),
                Tag = zdo.m_uid,
            });
        }
        return items;
    }
}

/// <summary>
/// <c>bw_twins</c> (Better Continents' <c>bc_twins</c>, also registered under that name when Better Continents is not installed and nobody else holds it): counts and removes vegetation twins
/// (<see cref="VegetationTwins"/>). Any player can count what their machine holds; removal runs where the world is: single player, a host, or a dedicated server through <c>bw_twins server ...</c> (admins only).
/// </summary>
public static class VegetationTwinCommands
{
    public const string PrimaryName = "bw_twins";
    public const string AliasName = "bc_twins";
    // Destroys per frame: ZDOMan sends each frame's as one message, 12 bytes an object, and one message tops out at 512 KiB.
    private const int BatchSize = 1000;
    private const float MaxRadius = 5f;
    private static bool removing;

    internal static string Usage(string name) => $"{name} [radius] | remove [radius] | remove confirm [radius] | server <the same> | help";

    private static Terminal.ConsoleCommand? alias;

    /// <summary>Whether the alias may be registered: Better Continents (plugin id BetterContinents, which has bc_twins) is not loaded and no other mod holds the name.</summary>
    internal static bool AliasAllowed()
    {
        try
        {
            if (Chainloader.PluginInfos != null && Chainloader.PluginInfos.ContainsKey("BetterContinents")) return false;
        }
        catch (Exception)
        {
            // The chainloader's list is not there (the offline suite): no Better Continents.
        }
        return ConsoleRoute.NameFree(AliasName, alias);
    }

    private static readonly List<string> Options = new List<string> { "remove", "confirm", "server", "help" };

    /// <summary>Registers bw_twins (and bc_twins when allowed) with the game's console. Safe to call again.</summary>
    public static void Register()
    {
        Add(PrimaryName);
        if (AliasAllowed()) alias = Add(AliasName);
    }

    private static Terminal.ConsoleCommand? Add(string name)
    {
        try
        {
            return new Terminal.ConsoleCommand(name,
                "[radius | remove [confirm] [radius] | server ... | help] - Better Worlds: find and remove vegetation twins, two copies of one prefab on one spot (" + name + " help)",
                args => RunLine(Rest(args, name), Output(args.Context), name),
                isCheat: false, isNetwork: false, onlyServer: false, isSecret: false, allowInDevBuild: false, hideBehindDevCommands: false,
                optionsFetcher: () => Options, alwaysRefreshTabOptions: false, remoteCommand: false, onlyAdmin: false);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[VegetationTwins] Could not register the {name} console command: {ex.Message}");
            return null;
        }
    }

    // ---- the console that asked, the log, and the admin a server runs it for

    internal static ZRpc? RemoteCaller;

    private static Action<string> Output(Terminal? console)
    {
        ZRpc? caller = RemoteCaller;
        return line =>
        {
            try { console?.AddString(line); }
            catch (Exception) { /* the console that asked is gone */ }
            BetterWorldsDirector.Log?.LogInfo("[VegetationTwins] " + line);
            if (caller == null) return;
            try { ZNet.instance?.RemotePrint(caller, line); }
            catch (Exception) { /* the admin left */ }
        };
    }

    // Everything after the command's name.
    private static string Rest(Terminal.ConsoleEventArgs args, string name)
    {
        string line = args.FullLine ?? "";
        return line.Length >= name.Length && line.StartsWith(name, StringComparison.OrdinalIgnoreCase)
            ? line.Substring(name.Length).Trim()
            : string.Join(" ", args.Args.Skip(1)).Trim();
    }

    /// <summary>The words of a command line: (remove, confirm, radius or null, server, help, a word not understood or null). Pure.</summary>
    internal static (bool Remove, bool Confirm, float? Radius, bool Server, bool Help, string? Bad) Parse(string text)
    {
        var words = (text ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim().ToLowerInvariant()).ToList();
        if (words.Count > 0 && words[0] == "server") return (false, false, null, true, false, null);
        if (words.Count > 0 && (words[0] == "help" || words[0] == "?")) return (false, false, null, false, true, null);
        bool remove = false, confirm = false;
        float? radius = null;
        foreach (string word in words)
        {
            if (word == "remove") remove = true;
            else if (word == "confirm") confirm = true;
            else if (float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out float r) && r >= VegetationTwins.ExactRadius && r <= MaxRadius) radius = r;
            else return (remove, confirm, radius, false, false, word);
        }
        return (remove, confirm, radius, false, false, null);
    }

    internal static void RunLine(string text, Action<string> output, string name)
    {
        var (remove, confirm, radius, server, help, bad) = Parse(text);
        if (server)
        {
            string rest = string.Join(" ", (text ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Skip(1));
            SendToServer(rest, output);
            return;
        }
        if (help)
        {
            Help(output, name);
            return;
        }
        if (bad != null)
        {
            output($"{name}: '{bad}' is not understood (a radius is {VegetationTwins.ExactRadius:0.0#} to {MaxRadius:0} m).");
            output(Usage(name));
            return;
        }
        if (confirm && !remove)
        {
            output($"{name}: 'confirm' goes with 'remove': {name} remove confirm");
            return;
        }
        ZNet? net = ZNet.instance;
        if (net == null || ZDOMan.instance == null || ZoneSystem.instance == null || ZNetScene.instance == null)
        {
            output($"{name}: load a world first.");
            return;
        }
        if (removing)
        {
            output($"{name}: a removal is still running.");
            return;
        }
        bool isServer = net.IsServer();
        if (remove && !isServer)
        {
            output($"{name}: removal runs where the world is. Ask the server: {PrimaryName} server {text} (admins only).");
            return;
        }
        // A plain remove takes exact twins only, the copies of a zone filled twice; a radius thins near twins too.
        bool exactOnly = remove && radius == null;
        float scanRadius = radius ?? VegetationTwins.Radius;
        List<VegetationTwins.Item> items = VegetationTwins.Collect(out Dictionary<int, string> names);
        WorldGenerator? generator = WorldGenerator.instance;
        VegetationTwins.Scan scan = VegetationTwins.Find(items, scanRadius, exactOnly, item => generator != null ? generator.GetHeight(item.X, item.Z) : float.NaN);
        if (!remove)
        {
            Report(scan, names, scanRadius, isServer, output, name);
            return;
        }
        string rule = exactOnly ? "exact twins only, two copies on one spot" : $"twins within {scanRadius:0.0#} m, crops players grow only on one spot";
        if (scan.Remove.Count == 0)
        {
            output($"{name} remove: nothing to remove ({rule}).");
            return;
        }
        int zones = scan.Remove.Select(i => (i.ZoneX, i.ZoneZ)).Distinct().Count();
        if (!confirm)
        {
            output($"{name} remove: would delete {scan.Remove.Count:N0} extra copies in {zones:N0} zones ({rule}; the copy nearest the ground stays, player-made objects never go).");
            output($"This cannot be undone: back up the world first, then run '{name} remove confirm" + (radius != null ? " " + scanRadius.ToString("0.0#", CultureInfo.InvariantCulture) : "") + "'.");
            return;
        }
        BetterWorldsDirector? host = BetterWorldsDirector.Instance;
        if (host == null)
        {
            output($"{name}: the Director is not running.");
            return;
        }
        removing = true;
        output($"{name}: removing {scan.Remove.Count:N0} extra copies in {zones:N0} zones ({rule}), {BatchSize} a frame.");
        host.StartCoroutine(RemoveAll(scan.Remove.Select(i => ((ZDOID)i.Tag!, i.Prefab)).ToList(), output, name));
    }

    private static IEnumerator RemoveAll(List<(ZDOID Id, int Prefab)> extra, Action<string> output, string name)
    {
        int removed = 0, done = 0;
        try
        {
            foreach (var (id, prefab) in extra)
            {
                ZDOMan? man = ZDOMan.instance;
                if (man == null)
                {
                    output($"{name}: the world closed after {removed:N0} removals.");
                    yield break;
                }
                // ZDOs are pooled: look each up again, and check it is still the same kind of object.
                ZDO? zdo = man.GetZDO(id);
                if (zdo != null && zdo.GetPrefab() == prefab)
                {
                    // Only the owner can destroy an object; the server takes it over first, as vanilla does.
                    zdo.SetOwner(ZDOMan.GetSessionID());
                    ZNetView? view = ZNetScene.instance ? ZNetScene.instance.FindInstance(zdo) : null;
                    if (view) ZNetScene.instance!.Destroy(view!.gameObject);
                    else man.DestroyZDO(zdo);
                    removed++;
                }
                if (++done % BatchSize == 0) yield return null;
            }
            output($"{name}: removed {removed:N0} extra copies. The world saves as usual ('save' saves now).");
        }
        finally
        {
            removing = false;
        }
    }

    private static void Report(VegetationTwins.Scan scan, Dictionary<int, string> names, float radius, bool server, Action<string> output, string name)
    {
        string r = radius.ToString("0.0#", CultureInfo.InvariantCulture);
        output($"{name}: {scan.Objects:N0} vegetation objects, " + (server ? "the whole world." : $"what this client holds: the area around you (the server holds the whole world: {PrimaryName} server)."));
        output($"Exact twins, two copies on one spot (a zone filled twice): {scan.ExactPairs:N0} in {scan.ExactZones.Count:N0} zones.");
        output($"Near twins, the same prefab within {r} m but apart: {scan.NearPairs:N0}.");
        if (scan.PairsByPrefab.Count > 0)
            output("Most: " + string.Join(", ", scan.PairsByPrefab.OrderByDescending(p => p.Value).Take(8)
                .Select(p => $"{(names.TryGetValue(p.Key, out string n) ? n : p.Key.ToString(CultureInfo.InvariantCulture))} {p.Value:N0}")));
        // Positions only where they are the player's own business, as with the alt-biome report.
        if (scan.PairsByZone.Count > 0 && (server || Terminal.m_cheat))
            output("Worst zones: " + string.Join("; ", scan.PairsByZone.OrderByDescending(p => p.Value).Take(5)
                .Select(p => $"{p.Key.X}, {p.Key.Z} (x {p.Key.X * 64}, z {p.Key.Z * 64}): {p.Value:N0}")));
        output($"Twin guard ({VegetationEntries.TwinGuardState}) since the game started: {VegetationTwins.SkippedBefore:N0} copies kept out of {VegetationTwins.ZonesFilledAgain:N0} zones filled again, "
               + $"{VegetationTwins.SkippedOther:N0} where two entries met.");
        if (scan.ExactPairs + scan.NearPairs > 0)
            output($"'{name} remove' shows what a cleanup of the exact twins would delete; '{name} remove 1' takes near ones too.");
    }

    private static void SendToServer(string rest, Action<string> output)
    {
        ZNet? net = ZNet.instance;
        if (net == null)
        {
            output($"{PrimaryName} server: not connected to a server.");
            return;
        }
        if (net.IsServer())
        {
            // This machine runs the world; ZNet.RemoteCommand would log a null peer here.
            global::Console.instance?.TryRunCommand((PrimaryName + " " + rest).Trim());
            return;
        }
        net.RemoteCommand((PrimaryName + " " + rest).Trim());
        output("Asked the server (admins only); its answer comes back here and goes to its log.");
    }

    private static void Help(Action<string> output, string name)
    {
        output(Usage(name));
        output("A twin is two copies of one vegetation prefab on one spot or within the radius (1 m by default): a zone filled");
        output("with vegetation a second time over its own objects, or two entries for one prefab meeting. Worlds created by");
        output("BetterWorlds 0.11.2 or later keep new ones out as zones generate (the twin guard); this command finds and removes");
        output("the ones a world already has.");
        output($"{name} [radius]               count them (a client counts the area around it)");
        output($"{name} remove [radius]        show what a cleanup would delete: exact twins, or near ones too with a radius");
        output($"{name} remove confirm [radius] delete them: the copy nearest the ground stays; player-made objects never go,");
        output("                                crops players grow only when on one spot. Back up the world first.");
        output($"{PrimaryName} server ...             the same on a dedicated server (admins only)");
    }
}

/// <summary>Remembers who sent a remote console command while the server runs it (<see cref="VegetationTwinCommands.RemoteCaller"/>), so bw_twins answers the admin too.</summary>
[HarmonyPatch(typeof(ZNet), "InternalCommand")]
internal static class VegetationTwinsRemoteCallerPatch
{
    private static void Prefix(ZRpc rpc) => VegetationTwinCommands.RemoteCaller = rpc;
    private static void Finalizer() => VegetationTwinCommands.RemoteCaller = null;
}

/// <summary>Vanilla builds its command table when the terminal first opens: register bw_twins again then.</summary>
[HarmonyPatch(typeof(Terminal), "InitTerminal")]
internal static class VegetationTwinsTerminalPatch
{
    private static void Postfix()
    {
        try { VegetationTwinCommands.Register(); }
        catch (Exception) { /* the command is missing, nothing else */ }
    }
}
