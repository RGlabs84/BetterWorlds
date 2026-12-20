// The public API of BetterDungeons (DUNGEONS-DESIGN.md section 2, DUNGEONS-API-FOR-VALTIMA.md). Main thread only. Everything that changes the world is SERVER only (dedicated server,
// listen host, single player = ZNet.instance.IsServer()); on a remote client the reads return empty and the writes return Refused("not the server").
//
// P3 state: the table, the settings, the provider, the placeholder pins, the seam and keep-rule registration, the registry (filled by the tag and the adoption pass), Place (pin, re-point,
// install), IsOccupied, Reset (the reset engine, Core/DungeonReset.cs) and the Registered / Removed / ResetStarting / ResetCompleted events are real; the Built counts arrive in P4 (dressing).
// The legend of the design: [V calls] VALtima calls it, [V implements] VALtima writes it, [event] VALtima may subscribe.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Dungeons;

public static class DungeonApi
{
    // ---- registry                                                                [V calls]

    /// <summary>Server side, world up, first adoption pass done; false until then and on a client.</summary>
    public static bool IsReady => DungeonRegistry.Ready && !DungeonInert.IsInert;

    /// <summary>Every dungeon the registry holds (filled by the tag and the adoption pass); empty on a client.</summary>
    public static IReadOnlyList<DungeonInfo> All => DungeonInert.IsInert ? Array.Empty<DungeonInfo>() : DungeonRegistry.All;

    /// <summary>Exact id (any case), else the one id it starts.</summary>
    public static DungeonInfo? Find(string idOrPrefix) => DungeonInert.IsInert ? null : DungeonRegistry.Find(idOrPrefix);

    public static DungeonInfo? At(Vector2s zone) => DungeonInert.IsInert ? null : DungeonRegistry.At(zone);

    public static DungeonInfo? Nearest(Vector3 position, DungeonKind? kind = null) => DungeonInert.IsInert ? null : DungeonRegistry.Nearest(position, kind);

    // ---- the table and the settings                                              [V calls]

    /// <summary>The current table (rows, Source, Revision, warnings). Read lazily on first need.</summary>
    public static DungeonTableView Table => DungeonInert.IsInert ? DungeonTableView.Empty : DungeonTables.Current;

    /// <summary>Replaces the default file lookup; a null result is "no table". Call it in Awake/Start of the plugin, before the first world.</summary>
    public static void SetTableProvider(Func<string?> readJson) => DungeonTables.SetProvider(readJson);

    /// <summary>Re-reads the table and applies its settings block; also registers the new rows' aliases at once and has the next main-loop look re-run placement (both through the table's Loaded event).</summary>
    public static void ReloadTable()
    {
        if (DungeonInert.IsInert) return;
        DungeonTables.Reload();
    }

    /// <summary>Live. Precedence: a runtime assignment, then the world file's "settings" block, then the default (see <see cref="DungeonSettings"/>).</summary>
    public static DungeonSettings Settings { get; } = new DungeonSettings();

    /// <summary>A location the map pins at a mouth that a table row re-points ("VALtima_Dungeon"). VALtima pins by alias since world-a6 and does not need it. The reconcile reads it.</summary>
    public static void AddPlaceholderPin(string locationName) => DungeonTables.AddPlaceholder(locationName);

    // ---- placement: keep / place / pin                                           [V calls]

    /// <summary>Pins or installs a dungeon at coordinates; also what "place": true rows and bw_dungeon place do. A free ungenerated zone is pinned (the game builds it at first generation); a generated,
    /// unprotected zone is installed at once (Status Installed); a protected zone, one that holds another location, or a missing donor is refused with the reason.</summary>
    public static PlaceResult Place(PlaceRequest request)
    {
        if (request == null) return PlaceResult.Refused("no request");
        if (!DungeonServer.IsServer(out string why)) return PlaceResult.Refused(why);
        if (string.IsNullOrWhiteSpace(request.Name)) return PlaceResult.Refused("the request has no name");
        if (string.IsNullOrWhiteSpace(request.Donor)) return PlaceResult.Refused("the request has no donor location");
        try
        {
            return DungeonSites.Place(request);
        }
        catch (Exception e)
        {
            DungeonLog.Error("Place failed: " + e);
            return PlaceResult.Refused("placement failed (" + e.GetType().Name + ": " + e.Message + "); see the log");
        }
    }

    // ---- occupancy and the reset                                                 [V calls]

    /// <summary>Somebody inside the interior box (+8 m sides, +-40 m, y >= 2500): every character, every peer's reference position, the local player. The safe answer, "occupied", when this is not the server or no world is up.</summary>
    public static bool IsOccupied(DungeonInfo d, out string why)
    {
        if (d == null) throw new ArgumentNullException(nameof(d));
        if (!DungeonServer.IsServer(out why)) return true;
        try
        {
            return DungeonReset.IsOccupied(d.Interior, out why);
        }
        catch (Exception e)
        {
            why = "occupancy could not be read (" + e.GetType().Name + ": " + e.Message + ")";
            return true;
        }
    }

    /// <summary>Resets a dungeon: Clock (as the timer would: needs nobody seen inside for the grace) | Admin (the mouth must be clear and the kind's resets on) | Forced (ignores those two and a ResetStarting veto). Never over a player. One synchronous spawn; the old interior is removed over the next frames.</summary>
    public static ResetOutcome Reset(DungeonInfo d, ResetMode mode)
    {
        if (d == null) throw new ArgumentNullException(nameof(d));
        if (!DungeonServer.IsServer(out string why)) return new ResetOutcome(d, ResetVerdict.Refused, why);
        return DungeonReset.Run(d, mode);
    }

    /// <summary>Extra things a reset keeps (ZDOID, prefab hash); tombstones and player characters always stay. The reset consults them for every object inside the interior (a rule that throws keeps its object).</summary>
    public static void AddKeepRule(Func<ZDOID, int, bool> keep) => DungeonSeams.AddKeepRule(keep);

    // ---- the two seams                                                           [V calls to register]

    /// <summary>Matched by DungeonDef.Dresser, else the only one registered, else the built-in "plain". // P4: the spawner patches call it.</summary>
    public static void RegisterDresser(IDungeonDresser dresser) => DungeonSeams.Register(dresser);

    /// <summary>Same matching on DungeonDef.ChestFiller. // P4: the chest planner calls it.</summary>
    public static void RegisterChestFiller(IChestFiller filler) => DungeonSeams.Register(filler);

    // ---- events                                                                  [event]
    // A handler must not throw (the engine catches, logs once, continues) and must not call Reset or Place re-entrantly. They fire on the main thread.

    public static event Action<DungeonInfo>? Registered;           // entered the registry (built, installed, adopted); raised from the main loop, not from inside the game's zone generation
    public static event Action<DungeonInfo>? Removed;              // the generator vanished (the main loop checks every few seconds), or the Director regenerated its zone
    public static event Action<DungeonBuiltArgs>? Built;           // tagged: first build, install, or reset (the Chests / Spawners / Creatures counts are zero until P4 dresses)
    public static event Action<ResetStartingArgs>? ResetStarting;  // a clock or admin reset is about to run; args.Cancel("reason") vetoes it (a forced reset ignores vetoes)
    public static event Action<ResetOutcome>? ResetCompleted;      // a reset spawned the interior again: Verdict Reset (the old one is on its way out) or Refused (rolled back: the old one stays)

    // A reset that is rolled back has already queued a Registered and a Built for the interior it throws away (the Generate postfix tags before the rooms can be compared): those two are not raised.
    private static readonly HashSet<Vector2s> Suppressed = new HashSet<Vector2s>();
    internal static void SuppressEvents(Vector2s zone) => Suppressed.Add(zone);
    internal static void EndEventSuppression()
    {
        if (Suppressed.Count > 0) Suppressed.Clear();
    }

    internal static void RaiseRegistered(DungeonInfo d)
    {
        if (!Suppressed.Contains(d.Zone)) Raise(Registered, d, "Registered");
    }

    internal static void RaiseRemoved(DungeonInfo d) => Raise(Removed, d, "Removed");

    internal static void RaiseBuilt(DungeonBuiltArgs a)
    {
        if (!Suppressed.Contains(a.Dungeon.Zone)) Raise(Built, a, "Built");
    }
    internal static void RaiseResetStarting(ResetStartingArgs a) => Raise(ResetStarting, a, "ResetStarting");
    internal static void RaiseResetCompleted(ResetOutcome o) => Raise(ResetCompleted, o, "ResetCompleted");

    private static void Raise<T>(Action<T>? handlers, T arg, string name)
    {
        if (handlers == null) return;
        foreach (Delegate d in handlers.GetInvocationList())
        {
            try { ((Action<T>)d)(arg); }
            catch (Exception e) { DungeonLog.WarnOnce("event" + name + d.Method.DeclaringType + d.Method.Name, "a " + name + " handler threw (" + e.GetType().Name + ": " + e.Message + "); the engine goes on"); }
        }
    }
}
