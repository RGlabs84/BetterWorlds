// Derived from Tarn 0.5.0 ClearBeds (Raven Iron: NomadicWar and Wubarrk), with permission: the ZDO-level removal of the vegetation that stands on a cleared piece of ground. New rules for BetterWorlds (ROADS-DESIGN 3.4).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Routes.Roads;

/// <summary>What a sweep found and did.</summary>
public sealed class SweepCounts
{
    public int ZonesInCorridor, ZonesGenerated, ZonesScanned;
    /// <summary>Trees, rocks, bushes and pickables the world placed that stand where the road keeps vegetation off.</summary>
    public int Candidates;
    public int Removed, Failed;
    public int KeptLocation, KeptPlayerWork, KeptInterior;

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append(ZonesScanned).Append(" of ").Append(ZonesGenerated).Append(" generated zone(s) scanned (").Append(ZonesInCorridor).Append(" near a road)");
        sb.Append("; ").Append(Candidates).Append(" tree/rock/bush object(s) on cleared ground");
        if (Removed > 0 || Failed > 0) sb.Append(", ").Append(Removed).Append(" removed").Append(Failed > 0 ? ", " + Failed + " could not be" : "");
        if (KeptLocation + KeptPlayerWork + KeptInterior > 0)
            sb.Append("; kept ").Append(KeptLocation).Append(" inside a location, ").Append(KeptPlayerWork).Append(" near player work, ").Append(KeptInterior).Append(" in an interior");
        return sb.ToString();
    }
}

/// <summary>What the sweep decides about one object.</summary>
public enum SweepVerdict
{
    /// <summary>Wild vegetation of the world on cleared ground: removed (on confirm).</summary>
    Remove = 0,
    NotVegetation = 1,
    NotCovered = 2,
    /// <summary>A player made it (it has a creator).</summary>
    PlacedByPlayer = 3,
    Interior = 4,
    InsideLocation = 5,
    NearPlayerWork = 6,
}

/// <summary>An object of the world as the rules see it (the game's ZDO, as plain numbers).</summary>
public readonly struct SweepObject
{
    public readonly int Prefab;
    public readonly long Creator;
    public readonly float X, Y, Z;

    public SweepObject(int prefab, long creator, float x, float y, float z) { Prefab = prefab; Creator = creator; X = x; Y = y; Z = z; }
}

/// <summary>What the rules need to know about the world around an object.</summary>
public interface ISweepWorld
{
    /// <summary>A prefab the game's <c>ZoneSystem.m_vegetation</c> places (exactly what PlaceVegetation places).</summary>
    bool IsVegetationPrefab(int prefab);
    /// <summary>The point is inside the circle of a placed location (its exterior or interior radius, plus 2 m).</summary>
    bool InsideLocation(float x, float z);
    /// <summary>Something a player made (a creator on it, and not vegetation) is within <paramref name="radius"/> metres.</summary>
    bool NearPlayerWork(float x, float z, float radius);
}

/// <summary>The sweep's rules as one pure function, so a harness can run them on a fake list of objects.</summary>
public static class SweepRules
{
    public const float PlayerWorkRadius = 24f;
    public const float InteriorY = 2500f;

    public static SweepVerdict Classify(in SweepObject o, ISweepWorld world, Func<float, float, bool> covers)
    {
        if (!world.IsVegetationPrefab(o.Prefab)) return SweepVerdict.NotVegetation;
        if (!covers(o.X, o.Z)) return SweepVerdict.NotCovered;
        if (o.Creator != 0L) return SweepVerdict.PlacedByPlayer;
        if (o.Y > InteriorY) return SweepVerdict.Interior;
        if (world.InsideLocation(o.X, o.Z)) return SweepVerdict.InsideLocation;
        if (world.NearPlayerWork(o.X, o.Z, PlayerWorkRadius)) return SweepVerdict.NearPlayerWork;
        return SweepVerdict.Remove;
    }
}

/// <summary>
/// The sweep: the objects the world already placed on ground that is kept clear of vegetation (a road's corridor) are removed on request, never on their own. It works on the world's objects (ZDOs), so it needs
/// no loaded zone and no player near, and runs on a dedicated server. A preview counts first; <c>confirm</c> removes. Automatic only through design-mode zone regeneration, which regrows the zone through the same clear seam.
/// <para>
/// What it removes: a ZDO of a prefab the game's <c>ZoneSystem.m_vegetation</c> places (exactly what <c>PlaceVegetation</c> places), with no creator, not in an interior (y over 2500), not inside the circle of a placed
/// location, not within 24 m of anything a player made, and covered by the predicate. A tree grown from a sapling a player planted looks wild (<c>Plant.Grow</c> leaves no mark): it is removed too if it stands on a road
/// and no player-made piece is within 24 m; wards and bases protect it.
/// </para>
/// </summary>
public sealed class RoadSweep
{
    private const double FrameBudgetMs = 4.0;

    private readonly bool confirm;
    private readonly Func<float, float, bool> covers;
    private readonly List<Vector2s> zones;
    private readonly string label;

    public SweepCounts Counts { get; } = new SweepCounts();
    public bool Done { get; private set; }
    public bool Failed { get; private set; }
    public string Message { get; private set; } = "waiting";
    public float Progress { get; private set; }
    public bool Confirm => confirm;

    private RoadSweep(string label, List<Vector2s> zones, bool confirm, Func<float, float, bool> covers)
    {
        this.label = label;
        this.zones = zones;
        this.confirm = confirm;
        this.covers = covers;
    }

    /// <summary>
    /// A sweep of the road corridor's generated zones (or of <paramref name="onlyZones"/>), by the road field's own clear predicate. <paramref name="covers"/> lets another owner (Tarn's lake beds) reuse the same
    /// removal with its own predicate; <paramref name="candidateZones"/> then names the zones to look at.
    /// </summary>
    public static RoadSweep Create(bool confirm, IEnumerable<Vector2s>? onlyZones = null, Func<float, float, bool>? covers = null, string label = "roads")
    {
        var list = new List<Vector2s>();
        if (onlyZones != null) list.AddRange(onlyZones);
        else
            foreach ((int zx, int zz) in RoadField.Current.CorridorZones()) list.Add(new Vector2s(zx, zz));
        return new RoadSweep(label, list, confirm, covers ?? ((x, z) => RoadField.Current.Clears(x, z)));
    }

    /// <summary>Why a sweep cannot run here, or null.</summary>
    public static string? CannotRun()
    {
        if (ZNet.instance == null || ZoneSystem.instance == null || ZDOMan.instance == null || ZNetScene.instance == null) return "no world is running";
        if (!ZNet.instance.IsServer()) return "the sweep runs on the machine that runs the world (the host, single player or the dedicated server)";
        if (!StudioAuthority.CanEditWorld) return "only the host or an admin may remove world objects";
        return null;
    }

    /// <summary>Run it with <c>StartCoroutine</c>: a few milliseconds a frame. Check <see cref="Done"/> / <see cref="Message"/> / <see cref="Progress"/>.</summary>
    public IEnumerator Routine()
    {
        string? why = CannotRun();
        if (why != null) { Message = "Not run: " + why + "."; Failed = true; Done = true; yield break; }
        ZoneSystem zs = ZoneSystem.instance;
        ZDOMan man = ZDOMan.instance;
        HashSet<int> vegetation = VegetationPrefabs(zs);
        if (vegetation.Count == 0) { Message = "Not run: the game's vegetation list is empty."; Failed = true; Done = true; yield break; }

        var work = new List<Vector2s>();
        Counts.ZonesInCorridor = zones.Count;
        foreach (Vector2s z in zones) if (zs.m_generatedZones.Contains(z)) work.Add(z);
        Counts.ZonesGenerated = work.Count;
        work.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
        Message = confirm ? "Removing..." : "Counting...";

        var clock = Stopwatch.StartNew();
        var removeList = new List<ZDO>();
        for (int i = 0; i < work.Count; i++)
        {
            try { ScanZone(zs, man, work[i], vegetation, removeList); }
            catch (Exception ex)
            {
                RoadState.Log?.LogWarning($"[BetterRoutes] Sweep: zone ({work[i].x}, {work[i].y}) could not be scanned: {ex.Message}");
            }
            Counts.ZonesScanned = i + 1;
            Progress = work.Count == 0 ? 1f : (float)(i + 1) / work.Count;
            if (confirm && removeList.Count > 0)
            {
                RemoveAll(man, removeList);
                removeList.Clear();
            }
            if (clock.Elapsed.TotalMilliseconds > FrameBudgetMs)
            {
                yield return null;
                clock.Restart();
            }
        }
        Progress = 1f;
        Message = (confirm ? "Done: " : "Preview: ") + Counts + (confirm ? "." : ". Run it again with confirm to remove them.");
        RoadState.Log?.LogInfo($"[BetterRoutes] Sweep ({label}, {(confirm ? "confirmed" : "preview")}): {Counts}");
        Done = true;
    }

    // ------------------------------------------------------------------------------------------------------------ rules

    private static HashSet<int> VegetationPrefabs(ZoneSystem zs)
    {
        var set = new HashSet<int>();
        foreach (ZoneSystem.ZoneVegetation veg in zs.m_vegetation)
        {
            if (veg == null || veg.m_prefab == null) continue;
            if (veg.m_prefab.GetComponent<ZNetView>() == null) continue;       // not an object of the world: nothing to remove
            set.Add(veg.m_prefab.name.GetStableHashCode());
        }
        return set;
    }

    private void ScanZone(ZoneSystem zs, ZDOMan man, Vector2s zone, HashSet<int> vegetation, List<ZDO> remove)
    {
        List<ZDO> inZone = ZdosIn(man, zone);
        if (inZone.Count == 0) return;
        var world = new GameSweepWorld(zs, man, zone, vegetation);
        foreach (ZDO zdo in inZone)
        {
            if (!vegetation.Contains(zdo.GetPrefab())) continue;
            Vector3 p = zdo.GetPosition();
            if (!covers(p.x, p.z)) continue;
            var o = new SweepObject(zdo.GetPrefab(), zdo.GetLong(ZDOVars.s_creator, 0L), p.x, p.y, p.z);
            switch (SweepRules.Classify(o, world, covers))
            {
                case SweepVerdict.Remove: Counts.Candidates++; remove.Add(zdo); break;
                case SweepVerdict.PlacedByPlayer:
                case SweepVerdict.NearPlayerWork: Counts.KeptPlayerWork++; break;
                case SweepVerdict.Interior: Counts.KeptInterior++; break;
                case SweepVerdict.InsideLocation: Counts.KeptLocation++; break;
            }
        }
    }

    /// <summary>The game's side of <see cref="ISweepWorld"/> for one zone: placed locations in the zone and the eight round it, player-made pieces in the same nine (collected once, on first use).</summary>
    private sealed class GameSweepWorld : ISweepWorld
    {
        private readonly ZoneSystem zs;
        private readonly ZDOMan man;
        private readonly Vector2s zone;
        private readonly HashSet<int> vegetation;
        private List<Vector2>? playerWork;

        public GameSweepWorld(ZoneSystem zs, ZDOMan man, Vector2s zone, HashSet<int> vegetation)
        {
            this.zs = zs; this.man = man; this.zone = zone; this.vegetation = vegetation;
        }

        public bool IsVegetationPrefab(int prefab) => vegetation.Contains(prefab);

        public bool InsideLocation(float x, float z)
        {
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!zs.m_locationInstances.TryGetValue(new Vector2s(zone.x + dx, zone.y + dz), out ZoneSystem.LocationInstance li) || !li.m_placed) continue;
                    float r = li.m_location != null ? Mathf.Max(li.m_location.m_exteriorRadius, li.m_location.m_interiorRadius) + 2f : 0f;
                    float ddx = li.m_position.x - x, ddz = li.m_position.z - z;
                    if (ddx * ddx + ddz * ddz <= r * r) return true;
                }
            return false;
        }

        public bool NearPlayerWork(float x, float z, float radius)
        {
            if (playerWork == null)
            {
                playerWork = new List<Vector2>();
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                        foreach (ZDO zdo in ZdosIn(man, new Vector2s(zone.x + dx, zone.y + dz)))
                        {
                            if (zdo.GetLong(ZDOVars.s_creator, 0L) == 0L || vegetation.Contains(zdo.GetPrefab())) continue;
                            Vector3 p = zdo.GetPosition();
                            playerWork.Add(new Vector2(p.x, p.z));
                        }
            }
            float r2 = radius * radius;
            for (int i = 0; i < playerWork.Count; i++)
            {
                float dx = playerWork[i].x - x, dz = playerWork[i].y - z;
                if (dx * dx + dz * dz <= r2) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// The objects whose position is in the zone, found from the zone's sector list and the portal list through the game's own <c>SectorToIndex</c> (which a large world's wider sectors replace), each checked by its
    /// own position: a sector list holds several zones' objects whenever the game files them under one sector.
    /// </summary>
    internal static List<ZDO> ZdosIn(ZDOMan man, Vector2s zone)
    {
        var result = new List<ZDO>();
        ZoneSystem.SectorIndex index = ZoneSystem.SectorToIndex(zone);
        List<ZDO>?[]? sectors = man.m_objectsBySector;
        List<ZDO>? list = sectors != null && index.Sector < sectors.Length ? sectors[index.Sector] : null;
        if (list != null)
            for (int i = 0; i < list.Count; i++)
            {
                ZDO zdo = list[i];
                if (zdo != null && zdo.IsValid() && ZoneSystem.GetZone(zdo.GetPosition()) == zone) result.Add(zdo);
            }
        if (man.m_portalObjects.TryGetValue(index, out List<ZDO>? portals))
            for (int i = 0; i < portals.Count; i++)
            {
                ZDO zdo = portals[i];
                if (zdo != null && zdo.IsValid() && ZoneSystem.GetZone(zdo.GetPosition()) == zone) result.Add(zdo);
            }
        return result;
    }

    private void RemoveAll(ZDOMan man, List<ZDO> remove)
    {
        foreach (ZDO zdo in remove)
        {
            try
            {
                if (zdo == null || !zdo.IsValid()) continue;
                zdo.SetOwner(ZDOMan.GetSessionID());                   // only the owner can destroy an object; this machine takes it over, as the game does
                ZNetView? view = ZNetScene.instance.FindInstance(zdo);
                if (view != null) ZNetScene.instance.Destroy(view.gameObject);
                else man.DestroyZDO(zdo);
                Counts.Removed++;
            }
            catch (Exception ex)
            {
                Counts.Failed++;
                RoadState.Log?.LogWarning($"[BetterRoutes] Sweep: an object could not be removed: {ex.Message}");
            }
        }
    }
}
