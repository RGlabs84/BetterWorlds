// Ported from VALtima Online Dungeons/DungeonSites.cs and Locations/LocationRegistry.cs (AddAlias; build 510a91b0, 2026-10-18), by Wubarrk. DUNGEONS-DESIGN.md 5 and the review of VALtima (binding).
// WHERE A DUNGEON STANDS. A table row gets a location of its own, an alias of its donor (BD_Despise = MountainCave02), registered in the game's name table. The map pins it by that name
// (VALtima pins VALtima_Dungeon_Despise itself since its compile world-a6), or the engine re-points a placeholder pin (a few lines, kept), or places it (place: true), or installs it into a
// zone that was generated before the dungeon existed.
//   - REGISTER (server, ZoneSystem.SetupLocations POSTFIX, and again in a ClearNonPlacedLocations PREFIX): each row's alias, put in the name table by hand because SetupLocations has already
//     filled it. THE ORDER REQUIREMENT: it must be there before the Locations module pins its location map (a pin of a name that is no enabled location is dropped) and before a saved world's
//     instances are read back (ZoneSystem.Load drops an instance whose name it does not know). SetupLocations runs in ZoneSystem.Start, before anything can generate or load locations;
//     the prefix on ClearNonPlacedLocations (a prefix always runs before the Locations module's postfix on the same method) makes that independent of timing.
//   - RECONCILE (idempotent; after Load, after the map pass, when locations are generated, when the table changes): for each row, "is an instance named the alias near the mouth?" If not,
//     the mode of the row (re-point / place / install) is done again (Rules.ReconcilePlanner over Rules.PlacementPlanner).
//   - INSTALL (the live-world case: the zone was generated already): on the server, with ZDOs only: the old location's objects and its LocationProxy are removed, the instance takes the alias,
//     and the dungeon's location is spawned in ghost mode. The proxy keeps the old place, turn and seed. Guarded by the Director's zone protection (baked town data, player builds, a tombstone).
// CLIENTS NEED NOTHING: the dungeon's LocationProxy is given the donor's name instead of the alias (patch 7), so every client draws the donor's location by the game's own names.

using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using BetterWorlds.Dungeons.Rules;
using SoftReferenceableAssets;
using UnityEngine;

namespace BetterWorlds.Dungeons;

internal static class DungeonSites
{
    /// <summary>A zone to install into: queued by the reconcile, done by the driver one every two seconds.</summary>
    internal sealed class Pending
    {
        internal DungeonDef Def = null!;
        internal Vector2s Zone;
        /// <summary>The zone holds a placeholder pin to replace (else a "place" row on a free zone).</summary>
        internal bool HadSite;
        /// <summary>The pin's place, or the mouth.</summary>
        internal Vector3 At;
    }

    internal readonly struct InstallResult
    {
        internal readonly bool Ok;
        internal readonly string Line;
        internal readonly Vector3 Pos;

        internal InstallResult(bool ok, string line, Vector3 pos)
        {
            Ok = ok; Line = line; Pos = pos;
        }
    }

    internal static readonly List<Pending> Installs = new List<Pending>();
    /// <summary>Rows made by Place() that the table does not (yet) hold: they have aliases and tags too.</summary>
    private static readonly Dictionary<string, DungeonDef> Runtime = new Dictionary<string, DungeonDef>(StringComparer.Ordinal);
    private static bool registering;

    /// <summary>The driver reconciles on its next look (the table changed, or a world fact did).</summary>
    internal static bool ReconcileRequested;

    internal static void Init() => DungeonTables.Loaded += OnTableLoaded;

    internal static void Reset()
    {
        Installs.Clear();
        Runtime.Clear();
        ReconcileRequested = false;
        passWindow = false;      // (the gate is keyed by the ZoneSystem itself: a new world's ZoneSystem is another object, so it needs no reset here; the driver's Reset runs AFTER SetupLocations)
    }

    /// <summary>F2: the aliases are registered only once SetupLocations has run in this ZoneSystem (the patches mark it); a table (re)load before that waits for them, a reload after it registers again.</summary>
    private static readonly AliasRules.SetupGate Gate = new AliasRules.SetupGate();

    /// <summary>True from the ClearNonPlacedLocations prefix to its Priority.Last postfix: the aliases have quantity 1 (the Locations pin and seed passes take only a location with a quantity), see AliasRules.</summary>
    private static bool passWindow;

    private static void OnTableLoaded(DungeonTableView view)
    {
        if (registering) return;
        if (DungeonServer.IsServer(out _)) RegisterAfterSetup(ZoneSystem.instance);
        ReconcileRequested = true;
    }

    /// <summary>A table load's registration: nothing before SetupLocations has run in that ZoneSystem (no false donor warning, no duplicate), the same idempotent registration after it.</summary>
    internal static int RegisterAfterSetup(ZoneSystem? zs)
    {
        if ((object?)zs == null || !Gate.MayRegister(zs)) return 0;
        return RegisterAliases(zs);
    }

    // ---------------------------------------------------------------- rows

    private static IEnumerable<DungeonDef> AllRows()
    {
        foreach (DungeonDef d in DungeonTables.Current.Rows) yield return d;
        foreach (DungeonDef d in Runtime.Values)
            if (DungeonTables.Current.ByAlias(d.Alias) == null) yield return d;
    }

    /// <summary>The row that owns this alias: the table's, else a Place() request's. Null for any other location name.</summary>
    internal static DungeonDef? RowByAlias(string? alias)
    {
        if (string.IsNullOrEmpty(alias)) return null;
        DungeonDef? d = DungeonTables.Current.ByAlias(alias);
        if (d != null) return d;
        return Runtime.TryGetValue(alias!, out DungeonDef? r) ? r : null;
    }

    /// <summary>The donor's name of a table dungeon's alias, or null for any other location (what the dungeon's LocationProxy is given).</summary>
    internal static string? DonorOfAlias(string? alias) => RowByAlias(alias)?.Donor;

    /// <summary>The name a location goes by (its prefab's name), or null for one whose prefab is not valid: SoftReference.Name throws for a prefab that was never set, so the game's own loops guard it with IsValid. A seam for the offline-run harness (no asset loader there).</summary>
    internal static Func<ZoneSystem.ZoneLocation, string?> NameOf = DefaultNameOf;

    private static string? DefaultNameOf(ZoneSystem.ZoneLocation l) => l.m_prefab.IsValid ? l.m_prefab.name : null;

    private static bool Named(ZoneSystem.ZoneLocation? l, string name) => l != null && NameOf(l) == name;

    internal static ZoneSystem.ZoneLocation? Location(ZoneSystem zs, string name) =>
        (object?)zs == null || string.IsNullOrEmpty(name) ? null : zs.m_locationsByHash.TryGetValue(name.GetStableHashCode(), out ZoneSystem.ZoneLocation l) ? l : null;

    // ---------------------------------------------------------------- register

    /// <summary>Registers every row's alias (idempotent). Called from the SetupLocations postfix, the ClearNonPlacedLocations prefix and the Load postfix (all after SetupLocations: they mark the gate), and by a table load only after that; server only.</summary>
    internal static int RegisterAliases(ZoneSystem zs)
    {
        if ((object?)zs == null) return 0;        // (a reference test, not Unity's: the real-object checks run on a ZoneSystem made without the engine)
        Gate.SetupRan(zs);      // every caller runs after ZoneSystem.SetupLocations (its postfix, the ClearNonPlacedLocations prefix, the Load postfix)
        if (DungeonInert.IsInert || !DungeonCfg.IsEnabled) return 0;
        registering = true;
        try
        {
            return EnsureAliases(zs, AllRows());
        }
        finally
        {
            registering = false;
        }
    }

    /// <summary>The registration itself, without the server check (the harness drives it on a real ZoneSystem object). Returns how many aliases were added this time.</summary>
    internal static int EnsureAliases(ZoneSystem zs, IEnumerable<DungeonDef> rows)
    {
        int added = 0;
        foreach (DungeonDef d in rows)
        {
            try
            {
                bool had = zs.m_locationsByHash.ContainsKey(d.Alias.GetStableHashCode());
                if (EnsureAlias(zs, d.Alias, d.Donor) != null && !had) added++;
            }
            catch (Exception e)
            {
                DungeonLog.Error($"could not register '{d.Alias}': {e}");
            }
        }
        return added;
    }

    internal static ZoneSystem.ZoneLocation? EnsureAlias(ZoneSystem zs, string alias, string donor)
    {
        ZoneSystem.ZoneLocation? loc = null;
        foreach (ZoneSystem.ZoneLocation l in zs.m_locations)
            if (Named(l, alias)) { loc = l; break; }
        if (loc == null)
        {
            ZoneSystem.ZoneLocation? from = null;
            foreach (ZoneSystem.ZoneLocation l in zs.m_locations)
                if (Named(l, donor)) { from = l; break; }
            if (from == null)
            {
                DungeonLog.WarnOnce("donor" + alias, $"the donor location '{donor}' of '{alias}' is not one of this game's {zs.m_locations.Count} locations: that dungeon is not registered");
                return null;
            }
            loc = from.Clone();
            loc.m_prefab = new SoftReference<GameObject>(from.m_prefab.m_assetID) { m_name = alias };
            loc.m_enable = true;
            loc.m_prioritized = false;
            loc.m_unique = false;
            ApplyAliasState(loc);
            zs.m_locations.Add(loc);
            DungeonLog.Info($"registered '{alias}' as an alias of '{donor}'");
        }
        else
        {
            ApplyAliasState(loc);   // (an alias left over from an earlier world in this process: Locations puts counts back, a table may have changed)
        }
        // SetupLocations has filled the name table already (this runs in its postfix): the alias goes in by hand, as its final loop would have put it
        int hash = alias.GetStableHashCode();
        if (!zs.m_locationsByHash.ContainsKey(hash)) zs.m_locationsByHash.Add(hash, loc);
        loc.m_prefabName = alias;
        return loc;
    }

    /// <summary>
    /// The alias's own rules (never the donor's): F1 placed by hand, so any biome, altitude and terrain delta (the Director's regenerator would otherwise leave the zone of a Crypt3 on Meadows alone);
    /// F3 quantity 0 at rest, 1 (and centerFirst, so no count scaler takes it) while the pin pass window is open. See Rules/AliasRules.cs.
    /// </summary>
    internal static void ApplyAliasState(ZoneSystem.ZoneLocation loc)
    {
        loc.m_biome = (Heightmap.Biome)AliasRules.BiomeAll;
        loc.m_biomeArea = (Heightmap.BiomeArea)AliasRules.BiomeAreaEverything;
        loc.m_minAltitude = AliasRules.AltitudeMin;
        loc.m_maxAltitude = AliasRules.AltitudeMax;
        loc.m_minTerrainDelta = AliasRules.TerrainDeltaMin;
        loc.m_maxTerrainDelta = AliasRules.TerrainDeltaMax;
        loc.m_quantity = AliasRules.Quantity(passWindow);
        loc.m_centerFirst = AliasRules.CenterFirst(passWindow);
    }

    /// <summary>The ClearNonPlacedLocations prefix (after the aliases are registered): the aliases take a quantity for the Locations module's pin and seed passes. Server only.</summary>
    internal static void OpenPassWindow(ZoneSystem zs, IEnumerable<DungeonDef>? rows = null)
    {
        passWindow = true;
        SetWindowState(zs, rows ?? AllRows());
    }

    /// <summary>The ClearNonPlacedLocations Priority.Last postfix (after the Locations module pinned, seeded and skipped): the aliases are back at quantity 0, before the generator reads any count.</summary>
    internal static void ClosePassWindow(ZoneSystem zs, IEnumerable<DungeonDef>? rows = null)
    {
        passWindow = false;
        SetWindowState(zs, rows ?? AllRows());
    }

    private static void SetWindowState(ZoneSystem zs, IEnumerable<DungeonDef> rows)
    {
        if ((object?)zs == null) return;
        foreach (DungeonDef d in rows)
        {
            ZoneSystem.ZoneLocation? loc = Location(zs, d.Alias);
            if (loc != null && Named(loc, d.Alias)) ApplyAliasState(loc);
        }
    }

    // ---------------------------------------------------------------- reconcile

    /// <summary>
    /// Makes the world agree with the table (design 5.6): per row, the plan of Rules.PlacementPlanner over what the world holds. Safe to call again. <paramref name="checkProtection"/> is false
    /// while the world's ZDOs are not loaded yet (right after ZoneSystem.Load): an install is guarded again when it runs.
    /// </summary>
    internal static void Reconcile(ZoneSystem zs, string when, bool checkProtection = true)
    {
        ReconcileRequested = false;
        if (zs == null || !DungeonServer.IsServer(out _)) return;
        DungeonTableView table = DungeonTables.Current;
        var rows = new List<DungeonDef>(AllRows());
        if (rows.Count == 0) return;
        IReadOnlyCollection<string> placeholders = DungeonTables.Placeholders;
        List<ReconcileItem> plan = ReconcilePlanner.Plan(rows, d => FactsOf(zs, d, placeholders, checkProtection), placeholders);
        int pinned = 0, repointed = 0, queued = 0, already = 0, refused = 0;
        foreach (ReconcileItem item in plan)
        {
            DungeonDef d = item.Row;
            try
            {
                switch (item.Plan.Action)
                {
                    case PlacementAction.AlreadyThere:
                        already++;
                        break;
                    case PlacementAction.Pin:
                        if (PinAtMouth(zs, d, out Vector3 at)) { pinned++; DungeonLog.Info($"{d.Name}: placed at its mouth ({at.x:0}, {at.z:0}) as {d.Alias} ({d.Donor}); the game builds it when the zone is first generated"); }
                        break;
                    case PlacementAction.Repoint:
                        if (RepointInstance(zs, d, item.Facts)) repointed++;
                        break;
                    case PlacementAction.Install:
                        if (QueueInstall(d, item.Facts, zs)) queued++;
                        break;
                    case PlacementAction.Refuse:
                        refused++;
                        DungeonLog.WarnOnce("refuse" + d.Name + item.Plan.Reason, $"{d.Name}: {item.Plan.Reason}");
                        break;
                    default:
                        if (d.HasMouth) DungeonLog.WarnOnce("none" + d.Name, item.Plan.Reason);
                        else DungeonLog.InfoOnce("none" + d.Name, item.Plan.Reason + " (nothing to do)");     // a row the map pins is legitimate: not a warning
                        break;
                }
            }
            catch (Exception e)
            {
                DungeonLog.Error($"{d.Name}: placement failed: {e}");
            }
        }
        if (pinned + repointed + queued + refused > 0 || already > 0)
            DungeonLog.Info($"{when}: {pinned} placed, {repointed} pin(s) re-pointed, {queued} to install in an explored zone, {already} already the dungeon's" + (refused > 0 ? $", {refused} refused (see the warnings)" : "") + $" ({table.Rows.Count} table row(s))");
    }

    private static PlacementFacts FactsOf(ZoneSystem zs, DungeonDef d, IReadOnlyCollection<string> placeholders, bool checkProtection)
    {
        if (!d.HasMouth) return default;
        float r2 = d.RepointRadius * d.RepointRadius;
        bool haveNear = false, nearOwn = false, nearPlaced = false;
        string? nearName = null;
        Vector2s nearZone = default;
        float bestD = float.MaxValue;
        foreach (KeyValuePair<Vector2s, ZoneSystem.LocationInstance> kv in zs.m_locationInstances)
        {
            ZoneSystem.LocationInstance li = kv.Value;
            string n = li.m_location != null ? li.m_location.m_prefabName ?? "" : "";
            bool own = n == d.Alias;
            if (!own && !(d.Pin.Length > 0 && n == d.Pin) && !Contains(placeholders, n)) continue;
            float dx = li.m_position.x - d.MouthX, dz = li.m_position.z - d.MouthZ, dd = dx * dx + dz * dz;
            if (dd > r2) continue;
            // the dungeon's own instance beats a placeholder; then the nearest
            if (haveNear && ((nearOwn && !own) || (nearOwn == own && dd >= bestD))) continue;
            haveNear = true; nearOwn = own; bestD = dd; nearName = n; nearZone = kv.Key; nearPlaced = li.m_placed;
        }
        var mouth = new Vector3(d.MouthX, 0f, d.MouthZ);
        Vector2s mz = ZoneSystem.GetZone(mouth);
        Vector2s target = haveNear ? nearZone : mz;
        bool generated = zs.IsZoneGenerated(target) || (haveNear && !nearOwn && nearPlaced);
        bool zoneHasLocation = !haveNear && zs.m_locationInstances.TryGetValue(mz, out ZoneSystem.LocationInstance other) && other.m_location != null && other.m_location.m_prefabName != d.Alias;
        string? prot = null;
        if (checkProtection && generated && !(haveNear && nearOwn))
            prot = Protection(target);
        return new PlacementFacts(nearName, target.x, target.y, generated, zoneHasLocation, prot);
    }

    private static bool Contains(IReadOnlyCollection<string> names, string name)
    {
        foreach (string n in names)
            if (string.Equals(n, name, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Why the Director says the zone must not be built over (baked town data, a player's build, a tombstone), or null.</summary>
    private static string? Protection(Vector2s zone)
    {
        try
        {
            return ZoneRegenerator.ProtectionOf(zone);
        }
        catch (Exception e)
        {
            DungeonLog.WarnOnce("protectionof", "the Director's zone protection could not be asked (" + e.GetType().Name + ": " + e.Message + "); zones are treated as unprotected");
            return null;
        }
    }

    private static bool PinAtMouth(ZoneSystem zs, DungeonDef d, out Vector3 at)
    {
        at = default;
        if (Location(zs, d.Alias) == null) { DungeonLog.WarnOnce("alias" + d.Alias, $"{d.Name}: its alias {d.Alias} is not registered (donor {d.Donor} missing?): it is not placed"); return false; }
        return zs.SpawnLocationMidGame(d.Alias, new Vector3(d.MouthX, 0f, d.MouthZ), out at);
    }

    private static bool RepointInstance(ZoneSystem zs, DungeonDef d, PlacementFacts f)
    {
        ZoneSystem.ZoneLocation? alias = Location(zs, d.Alias);
        if (alias == null) { DungeonLog.WarnOnce("alias" + d.Alias, $"{d.Name}: its alias {d.Alias} is not registered (donor {d.Donor} missing?): its pin stays as it is"); return false; }
        var zone = new Vector2s(f.ZoneX, f.ZoneZ);
        if (!zs.m_locationInstances.TryGetValue(zone, out ZoneSystem.LocationInstance li) || li.m_placed) return false;
        string was = li.m_location != null ? li.m_location.m_prefabName : "";
        li.m_location = alias;
        zs.m_locationInstances[zone] = li;
        DungeonLog.Info($"{d.Name}: the pin {was} at ({li.m_position.x:0}, {li.m_position.z:0}) is now {d.Alias} ({d.Donor}); its zone {zone.x},{zone.y} is not generated yet, so the game builds it there");
        return true;
    }

    private static bool QueueInstall(DungeonDef d, PlacementFacts f, ZoneSystem zs)
    {
        var zone = new Vector2s(f.ZoneX, f.ZoneZ);
        foreach (Pending p in Installs)
            if (p.Zone == zone) return false;
        bool hadSite = f.NearName != null && f.NearName != d.Alias;
        Vector3 at = new Vector3(d.MouthX, 0f, d.MouthZ);
        if (hadSite && zs.m_locationInstances.TryGetValue(zone, out ZoneSystem.LocationInstance li)) at = li.m_position;
        Installs.Add(new Pending { Def = d, Zone = zone, HadSite = hadSite, At = at });
        DungeonLog.Info($"{d.Name}: zone {zone.x},{zone.y} was explored before the dungeon existed: it is rebuilt in place as soon as the world is up (the live-world install)");
        return true;
    }

    // ---------------------------------------------------------------- place

    /// <summary>Pins or installs a dungeon at coordinates (DungeonApi.Place; also what "place": true rows do through the reconcile). Server only; main thread.</summary>
    internal static PlaceResult Place(PlaceRequest req)
    {
        ZoneSystem? zs = ZoneSystem.instance;
        if (zs == null || ZDOMan.instance == null) return PlaceResult.Refused("no world is running");
        string name = req.Name.Trim();
        string alias = !string.IsNullOrWhiteSpace(req.Alias) ? req.Alias!.Trim() : DungeonTables.Current.ByName(name)?.Alias ?? DungeonRules.DefaultAlias(name);
        if (alias.Length <= DungeonRules.AliasPrefix.Length) return PlaceResult.Refused("the name gives no usable alias (use letters and digits)");
        if (float.IsNaN(req.X) || float.IsNaN(req.Z) || float.IsInfinity(req.X) || float.IsInfinity(req.Z) || Math.Abs(req.X) > DungeonDef.MaxMouth || Math.Abs(req.Z) > DungeonDef.MaxMouth)
            return PlaceResult.Refused("the coordinates are not a place in any world");

        string saved = "";
        if (req.Persist)
        {
            if (DungeonTables.HasProvider) saved = " (not saved: the table comes from a provider, not from the world's file)";
            else if (!DungeonTableEdit.Upsert(WorldConfigStore.ReadText(DungeonTables.FileName), name, alias, req.Donor.Trim(), req.X, req.Z, req.Dresser, req.ChestFiller, out string text, out string? why))
                return PlaceResult.Refused(why ?? "the table file could not be edited");
            else if (!WorldConfigStore.WriteText(DungeonTables.FileName, text)) saved = " (the table file could not be written, so the row is not saved)";
            else
            {
                saved = " (saved to " + DungeonTables.FileName + ")";
                DungeonTables.Reload();
            }
        }

        DungeonDef? tableRow = DungeonTables.Current.ByAlias(alias);
        DungeonDef row = tableRow?.Clone() ?? new DungeonDef { Name = name, Alias = alias, Donor = req.Donor.Trim() };
        if (tableRow == null) Runtime[alias] = row;
        row.HasMouth = true;
        row.MouthX = req.X;
        row.MouthZ = req.Z;
        row.Place = true;
        if (!string.IsNullOrWhiteSpace(req.Dresser)) row.Dresser = req.Dresser!.Trim();
        if (!string.IsNullOrWhiteSpace(req.ChestFiller)) row.ChestFiller = req.ChestFiller!.Trim();

        if (EnsureAlias(zs, alias, row.Donor) == null)
        {
            Runtime.Remove(alias);
            return PlaceResult.Refused($"the donor '{row.Donor}' is not one of this game's locations");
        }

        IReadOnlyCollection<string> placeholders = DungeonTables.Placeholders;
        PlacementFacts f = FactsOf(zs, row, placeholders, true);
        PlacementPlan plan = PlacementPlanner.PlanPlacement(f.Generated, f.ZoneHasLocation, f.NearName, f.ProtectedText, row, placeholders, req.AllowGenerated);
        var zone = new Vector2s(f.ZoneX, f.ZoneZ);
        switch (plan.Action)
        {
            case PlacementAction.AlreadyThere:
                return new PlaceResult(PlaceStatus.AlreadyThere, plan.Reason + saved, zone, new Vector3(req.X, 0f, req.Z));
            case PlacementAction.Pin:
                if (!PinAtMouth(zs, row, out Vector3 at)) return PlaceResult.Refused("the game would not register the location (see the log)");
                return new PlaceResult(PlaceStatus.Pinned, $"{alias} ({row.Donor}) pinned at ({at.x:0}, {at.z:0}) in zone {zone.x},{zone.y}; the game builds it when the zone is first generated{saved}", ZoneSystem.GetZone(at), at);
            case PlacementAction.Repoint:
                return RepointInstance(zs, row, f)
                    ? new PlaceResult(PlaceStatus.Pinned, $"the pin in zone {zone.x},{zone.y} is now {alias} ({row.Donor}){saved}", zone, new Vector3(req.X, 0f, req.Z))
                    : PlaceResult.Refused("the pin could not be re-pointed");
            case PlacementAction.Install:
                {
                    bool hadSite = f.NearName != null && f.NearName != alias;
                    InstallResult r = Install(new Pending { Def = row, Zone = zone, HadSite = hadSite, At = new Vector3(req.X, 0f, req.Z) });
                    return r.Ok ? new PlaceResult(PlaceStatus.Installed, r.Line + saved, zone, r.Pos) : PlaceResult.Refused(r.Line);
                }
            default:
                return PlaceResult.Refused(plan.Reason);
        }
    }

    // ---------------------------------------------------------------- install

    private static readonly List<ZDO> Scratch = new List<ZDO>();

    /// <summary>Runs one waiting install (server). Returns a line for the log, or null when nothing was waiting.</summary>
    internal static string? InstallNext()
    {
        if (Installs.Count == 0) return null;
        Pending p = Installs[0];
        Installs.RemoveAt(0);
        try
        {
            InstallResult r = Install(p);
            if (r.Ok) DungeonLog.Info(r.Line); else DungeonLog.Warn(r.Line);
            return r.Line;
        }
        catch (Exception e)
        {
            DungeonLog.Error($"{p.Def.Name}: the install failed: {e}");
            return null;
        }
    }

    private static InstallResult Install(Pending p)
    {
        ZoneSystem zs = ZoneSystem.instance;
        ZoneSystem.ZoneLocation? alias = Location(zs, p.Def.Alias);
        if (alias == null) return Fail($"{p.Def.Name}: not installed, its alias is not registered");
        string? prot = Protection(p.Zone);
        if (prot != null) return Fail($"{p.Def.Name}: not installed, the zone {p.Zone.x},{p.Zone.y} is protected: {prot}");
        zs.m_locationInstances.TryGetValue(p.Zone, out ZoneSystem.LocationInstance li);
        ZoneSystem.ZoneLocation? old = p.HadSite ? li.m_location : null;
        if (p.HadSite && (old == null || old.m_prefabName == p.Def.Alias)) return Fail($"{p.Def.Name}: not installed, zone {p.Zone.x},{p.Zone.y} no longer holds the pin");

        // the old location's LocationProxy: its place, turn and seed are the new one's
        Scratch.Clear();
        ZDOMan.instance.FindSectorObjects(p.Zone, new SimulationDistance(1, 0, true), Scratch);
        int proxyHash = zs.m_locationProxyPrefab.name.GetStableHashCode();
        ZDO? proxy = null;
        if (old != null)
            foreach (ZDO z in Scratch)
                if (z.GetPrefab() == proxyHash && ZoneSystem.GetZone(z.GetPosition()) == p.Zone && z.GetInt(ZDOVars.s_location) == old.Hash) { proxy = z; break; }
        Vector3 pos;
        Quaternion rot;
        int seed;
        if (proxy != null)
        {
            pos = proxy.GetPosition();
            rot = proxy.GetRotation();
            seed = proxy.GetInt(ZDOVars.s_seed);
        }
        else
        {
            pos = p.At;
            pos.y = WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(pos.x, pos.z) : pos.y;
            rot = Quaternion.identity;
            seed = WorldGenerator.instance != null ? WorldGenerator.instance.GetSeed() + p.Zone.x * 4271 + p.Zone.y * 9187 : p.Zone.x * 4271 + p.Zone.y * 9187;   // ZoneSystem.PlaceLocations' own seed of a zone's location
        }

        // the old location's objects (its networked children near its place) and its proxy go; ZDOs are pooled, so refs are taken before anything is destroyed
        var doomed = new List<ZdoRef>();
        int removed = 0;
        if (old != null)
        {
            HashSet<int> names = NetworkedChildren(old);
            float r = Mathf.Max(old.m_exteriorRadius, 8f) + 2f;
            foreach (ZDO z in Scratch)
            {
                Vector3 zp = z.GetPosition();
                if (zp.y >= DungeonRules.InteriorMinY || !names.Contains(z.GetPrefab()) || Utils.DistanceXZ(zp, pos) > r) continue;
                doomed.Add(ZdoRef.Of(z));
                removed++;
            }
        }
        if (proxy != null) { doomed.Add(ZdoRef.Of(proxy)); removed++; }

        // the ground the new location clears when the game places it (ZoneLocation.m_clearArea): the world's own vegetation only, never a player's pieces
        int cleared = 0;
        if (alias.m_clearArea)
        {
            var veg = new HashSet<int>();
            foreach (ZoneSystem.ZoneVegetation v in zs.m_vegetation)
                if (v.m_prefab != null) veg.Add(v.m_prefab.name.GetStableHashCode());
            float r = Mathf.Max(alias.m_exteriorRadius, 4f);
            foreach (ZDO z in Scratch)
            {
                Vector3 zp = z.GetPosition();
                if (zp.y >= DungeonRules.InteriorMinY || !veg.Contains(z.GetPrefab()) || Utils.DistanceXZ(zp, pos) > r) continue;
                doomed.Add(ZdoRef.Of(z));
                cleared++;
            }
        }
        DungeonGhost.Remove(doomed, $"{p.Def.Name}: the old pin's objects");

        float relief = Relief(pos, Mathf.Max(alias.m_exteriorRadius, 4f));
        zs.m_locationInstances[p.Zone] = new ZoneSystem.LocationInstance { m_location = alias, m_position = pos, m_placed = true };
        List<ZDO> made = DungeonGhost.SpawnGhost(zs, alias, seed, pos, rot, null, out Exception? error);
        if (error != null) return Fail($"{p.Def.Name}: the install's spawn failed: {error.Message}");
        ZDO? gen = null;
        foreach (ZDO z in made)
            if (DungeonGhost.IsGenerator(z)) { gen = z; break; }
        DungeonRec? rec = gen != null ? DungeonTag.RecAt(p.Zone) : null;
        bool tagged = gen != null && rec != null && rec.Gen == gen.m_uid;
        string line = $"{p.Def.Name}: INSTALLED in explored zone {p.Zone.x},{p.Zone.y} at ({pos.x:0}, {pos.y:0}, {pos.z:0}) as {p.Def.Alias} ({p.Def.Donor}): " +
                      $"{removed} object(s) of the old pin removed, {cleared} plant(s) cleared, {made.Count} object(s) made, ground relief {relief:0.0} m inside the {alias.m_exteriorRadius:0} m exterior (the ground is not sculpted)" +
                      (gen != null ? $", the interior {(tagged ? "tagged" : "NOT tagged")}" : ", NO interior generator");
        return new InstallResult(true, line, pos);
    }

    private static InstallResult Fail(string line) => new InstallResult(false, line, default);

    /// <summary>Highest minus lowest ground inside the exterior radius (the install does not sculpt the ground; the report tells the author).</summary>
    private static float Relief(Vector3 pos, float radius)
    {
        WorldGenerator? wg = WorldGenerator.instance;
        if (wg == null) return 0f;
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = 0; i < 9; i++)
        {
            float a = i * (Mathf.PI * 2f / 8f);
            float rr = i == 8 ? 0f : radius;
            float h = wg.GetHeight(pos.x + Mathf.Cos(a) * rr, pos.z + Mathf.Sin(a) * rr);
            if (h < lo) lo = h;
            if (h > hi) hi = h;
        }
        return hi - lo;
    }

    // the prefab hashes of a location's networked children (the objects its spawn makes besides the proxy)
    private static HashSet<int> NetworkedChildren(ZoneSystem.ZoneLocation loc)
    {
        var set = new HashSet<int>();
        if (loc == null || !loc.m_prefab.IsValid) return set;
        loc.m_prefab.Load();
        try
        {
            foreach (ZNetView v in Utils.GetEnabledComponentsInChildren<ZNetView>(loc.m_prefab.Asset))
                set.Add(v.gameObject.name.GetStableHashCode());
        }
        finally
        {
            loc.m_prefab.Release();
        }
        return set;
    }
}
