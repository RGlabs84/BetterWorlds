using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

namespace BetterWorlds.Director.Core;

// ====================================================================================================================================
// Zone regeneration, the rules and the work, with the game kept out of them (no UnityEngine, no Valheim types), so that an offline
// harness can drive them directly. ZoneRegenerator.cs is the game's side: it reads the world, hands this its facts, and does what
// this decides. Ported from Better Continents 1.0's ZoneReset (the BC10 fork) and simplified: no half-reset state survives a frame
// that a save can see (see RegenWork.BeforeSave).
//
// What a zone is, to the game. ZoneSystem.SpawnZone fills a zone with objects once (PlaceLocations, PlaceVegetation, PlaceZoneCtrl in
// SpawnMode.Full) and writes it into m_generatedZones; from then on its objects are ZDOs of the world and the game never fills it
// again. So a zone fills again, with the current settings, only when
//   1. its objects are destroyed the way the game destroys them (ZNetScene.Destroy for a loaded one, otherwise ZDOMan.DestroyZDO,
//      which tells every client),
//   2. its location is placed again (m_locationInstances[zone].m_placed = false; PlaceLocations skips a placed one),
//   3. it stops being generated (m_generatedZones), and
//   4. a loaded copy of it is thrown away (m_zones[zone].m_root), or PokeLocalZone goes on seeing a loaded zone.
// It then generates when somebody comes near (ZoneSystem.Update, ten times a second; ghost zones around remote players).
//
// A location is kept whole or reset whole. The game keeps a location's radius inside its zone when it picks the spot, but a position
// from a map or a config is used as it is, so the parts of a placed location can stand in the zones beside its home. Every zone that
// the circle of a placed location touches is linked to its home zone; zones linked (through one location or a chain of them) form a
// unit. A unit is emptied completely, THEN finished (unplace, ungenerate, drop the loaded copy) in one go, a frame later so that the
// destroyed objects (and their colliders) are really gone before the zone can generate again.
// ====================================================================================================================================

/// <summary>Why a zone of a request was not reset.</summary>
public enum RegenSkipReason
{
    /// <summary>The zone was never generated (and holds no part of a location): it generates with the current settings when somebody visits. Nothing to do, nothing wrong.</summary>
    NotGenerated = 0,
    /// <summary>The zone is outside the sector grid the game stores objects in: the game's own 512 x 512 (zone ids -256..255), or the wider one a large world is given (WorldSize / Geometry-Sectors).</summary>
    OutOfRange = 1,
    /// <summary>Something a player built (or a tombstone, a ward, a bed, a portal, a ship, a cart, a baked town piece, a crop, a player in a dungeon) is in the zone.</summary>
    Protected = 2,
    /// <summary>Something that protects is within the protect radius of the zone.</summary>
    NearProtected = 3,
    /// <summary>The zone shares a location with a zone that is protected, and a location is reset whole or not at all.</summary>
    LocationGroupProtected = 4,
    /// <summary>The world closed (or the request was cancelled) before the zone's turn.</summary>
    WorldClosed = 5,
    /// <summary>
    /// A location placed in the zone (or in a zone it shares a location with) no longer fits the ground: its biome, altitude or terrain delta
    /// are outside what its ZoneLocation allows, so placing it again would put it in the sea, in the wrong biome or on a cliff. Nothing was
    /// touched. Fix the ground, move the location (<see cref="InvalidLocations.Relocate"/>), or place it anyway (<see cref="InvalidLocations.PlaceAnyway"/>).
    /// </summary>
    LocationInvalid = 6,
    /// <summary>With "include protected": a location in the zone would be built again over something a player built (a protected object stands inside its circle).</summary>
    LocationOverBuild = 7,
    /// <summary>
    /// Caves (HearthBelow) are dug in the zone, and something a player built or a tamed animal is in it or in a zone next to it. Resetting a zone takes its ground away for a while, and a
    /// cave comes back last: a home in it would stand on nothing. Never done, with or without "include protected".
    /// </summary>
    CaveHome = 8,
}

/// <summary>What happens to a placed location that no longer fits the new ground (see <see cref="RegenSkipReason.LocationInvalid"/>).</summary>
public enum InvalidLocations
{
    /// <summary>Default: the zone (with the zones it shares the location with) is left alone and reported. A boss altar is never put into the sea silently.</summary>
    Skip = 0,
    /// <summary>The location is moved inside its own zone to the nearest spot where it fits; with no such spot the zone is left alone and reported.</summary>
    Relocate = 1,
    /// <summary>The location is placed again where it is registered, fit or not (the report counts them).</summary>
    PlaceAnyway = 2,
}

/// <summary>A zone as the rules see it (the game's Vector2s, as plain ints).</summary>
internal readonly struct ZoneId : IEquatable<ZoneId>
{
    public readonly int X;
    public readonly int Z;

    public ZoneId(int x, int z) { X = x; Z = z; }

    public bool Equals(ZoneId other) => X == other.X && Z == other.Z;
    public override bool Equals(object? obj) => obj is ZoneId other && Equals(other);
    // (Vector2s hashes as x ^ y, which gives a big world a few hundred distinct values and makes every set of zones crawl.)
    public override int GetHashCode() => unchecked((X * 73856093) ^ (Z * 19349663));
    public override string ToString() => X.ToString(CultureInfo.InvariantCulture) + "," + Z.ToString(CultureInfo.InvariantCulture);
    public static bool operator ==(ZoneId a, ZoneId b) => a.Equals(b);
    public static bool operator !=(ZoneId a, ZoneId b) => !a.Equals(b);
}

/// <summary>The handle of one object (the game's ZDOID: user id + counter).</summary>
internal readonly struct ObjId : IEquatable<ObjId>
{
    public readonly long User;
    public readonly uint Id;

    public ObjId(long user, uint id) { User = user; Id = id; }

    public bool IsNone => User == 0L && Id == 0u;
    public bool Equals(ObjId other) => User == other.User && Id == other.Id;
    public override bool Equals(object? obj) => obj is ObjId other && Equals(other);
    public override int GetHashCode() => unchecked((int)(User * 31 + Id));
    public override string ToString() => User.ToString(CultureInfo.InvariantCulture) + ":" + Id.ToString(CultureInfo.InvariantCulture);
    public static bool operator ==(ObjId a, ObjId b) => a.Equals(b);
    public static bool operator !=(ObjId a, ObjId b) => !a.Equals(b);
}

/// <summary>What the rules need to know about one object.</summary>
[Flags]
internal enum ObjKind
{
    None = 0,
    /// <summary>A player's character.</summary>
    Player = 1,
    /// <summary>The character of the player at this machine, not one a peer plays (with Player).</summary>
    LocalPlayer = 2,
    /// <summary>Above 2500 m: inside a dungeon (interiors are built 5000 m over their entrance's zone).</summary>
    Interior = 4,
    /// <summary>The items a player died with.</summary>
    Tombstone = 8,
    /// <summary>Placed by a player: it has a creator (Piece.SetCreator is called only by Player.PlacePiece).</summary>
    Piece = 16,
    /// <summary>A creature a player tamed.</summary>
    Tamed = 32,
    /// <summary>Carries a mark that a BetterWorlds module registered as "built by us, not by the world" (a baked town piece, a garrison).</summary>
    Build = 64,
    /// <summary>A prefab that is a player's by what it is: ward, bed, portal, ship, cart, a cultivated crop.</summary>
    ProtectedPrefab = 128,
    /// <summary>Never destroyed, but protects nothing: item drops (they expire by themselves), a boss that is alive.</summary>
    KeepOnly = 256,
    /// <summary>
    /// A zone's terrain compiler WITH edits: the ground edits live here (hoe work, routes, lakes, sculpting). Never destroyed, and not a protector: BetterWorlds edits
    /// ground itself. (A compiler with no edits is an empty shell the game remakes at will, kind None: it goes with the zone.) A kept compiler keeps pointing at the
    /// zone's old heightmap, which a harmony patch repairs (ZoneRegenPatches.cs).
    /// </summary>
    Compiler = 512,
    /// <summary>With Compiler: the zone's ground holds caves (HearthBelow).</summary>
    Caves = 1024,
}

/// <summary>What one object is, to the game: the facts <see cref="ZoneRegenRules.Classify"/> needs.</summary>
internal readonly struct RegenObject
{
    public readonly ObjId Id;
    public readonly int Prefab;
    public readonly ObjKind Kind;
    public readonly ZoneId Zone;
    /// <summary>Where it stands (world X / Z): for "does this protected object stand inside a location".</summary>
    public readonly float X;
    public readonly float Z;

    public RegenObject(ObjId id, int prefab, ObjKind kind, ZoneId zone, float x = 0f, float z = 0f) { Id = id; Prefab = prefab; Kind = kind; Zone = zone; X = x; Z = z; }
}

/// <summary>The choices of one request.</summary>
public sealed class RegenOptions
{
    /// <summary>Reset the natural objects of a zone even when it holds something protected; the protected items stay. Default false: such a zone is skipped and reported.</summary>
    public bool IncludeProtected;

    /// <summary>Players count as something that protects their zone. Default false: this is about editing the world with people in it, and players are never destroyed either way
    /// (a player inside a dungeon always protects it, since the dungeon would vanish under them).</summary>
    public bool PlayersProtect;

    /// <summary>
    /// A zone within this many zones of something protected is skipped too (so that no tree or rock appears at the edge of a base). Default 1, as Better Continents 1.0 does:
    /// the 3 x 3 zones around a build. 0 means only the zone itself.
    /// </summary>
    public int ProtectRadius = 1;

    /// <summary>What to do with a placed location that no longer fits the new ground (biome, altitude, terrain delta). Default: leave its zone alone and report it.</summary>
    public InvalidLocations InvalidLocations = InvalidLocations.Skip;

    /// <summary>Free text for the report ("who asked").</summary>
    public string? RequestedBy;

    internal RegenPolicy ToPolicy() => new RegenPolicy(IncludeProtected, PlayersProtect, Math.Max(0, Math.Min(ProtectRadius, 4)), InvalidLocations);

    internal bool SameAs(RegenOptions other)
        => IncludeProtected == other.IncludeProtected && PlayersProtect == other.PlayersProtect && ProtectRadius == other.ProtectRadius && InvalidLocations == other.InvalidLocations;
}

internal readonly struct RegenPolicy
{
    public readonly bool IncludeProtected;
    public readonly bool PlayersProtect;
    public readonly int ProtectRadius;
    public readonly InvalidLocations InvalidLocations;

    public RegenPolicy(bool includeProtected, bool playersProtect, int protectRadius, InvalidLocations invalidLocations = InvalidLocations.Skip)
    {
        IncludeProtected = includeProtected;
        PlayersProtect = playersProtect;
        ProtectRadius = protectRadius;
        InvalidLocations = invalidLocations;
    }
}

/// <summary>Prefab names the rules know. Mutable through <see cref="Add"/> (main thread): other modules can declare more.</summary>
internal static class PrefabRules
{
    public const string Player = "Player";
    public const string Tombstone = "Player_tombstone";
    public const string TerrainCompiler = "_TerrainCompiler";

    private static readonly Dictionary<string, ObjKind> Names = new Dictionary<string, ObjKind>(StringComparer.Ordinal);

    static PrefabRules() => Reset();

    /// <summary>Back to the built-in names (used by tests).</summary>
    public static void Reset()
    {
        Names.Clear();
        Names[Player] = ObjKind.Player;
        Names[Tombstone] = ObjKind.Tombstone;
        Names[TerrainCompiler] = ObjKind.Compiler;
        // What a player owns by what it is (nearly all of these carry a creator as well; this covers ones spawned by console or script).
        foreach (string n in new[] { "guard_stone", "bed", "piece_bed02", "portal_wood", "portal_stone", "portal", "Karve", "VikingShip", "VikingShip_Ashlands", "Raft", "Cart", "CargoCrate", "Trailership" })
            Names[n] = ObjKind.ProtectedPrefab;
        // A grown crop has no creator of its own (Plant.Grow makes it from its own prefab; ZoneRegenPatches.cs stamps the planter on it from now on), but these prefabs only
        // ever come out of a planted sapling: the world generator never places them (the vanilla 1.0.x vegetation list holds Pickable_Barley disabled, and none of the others;
        // wild plants have other prefabs: Pickable_Barley_Wild, Pickable_Flax_Wild, ...). VineAsh / VineGreen are the cultivated climbers.
        foreach (string n in new[] { "Pickable_Carrot", "Pickable_Turnip", "Pickable_Onion", "Pickable_SeedOnion", "Pickable_Barley", "Pickable_Flax", "VineAsh", "VineGreen" })
            Names[n] = ObjKind.ProtectedPrefab;
        // A boss that is alive stays; its altar resets with the location and offers the summon again.
        foreach (string n in new[] { "Eikthyr", "gd_king", "Bonemass", "Dragon", "GoblinKing", "SeekerQueen", "Fader" })
            Names[n] = ObjKind.KeepOnly;
    }

    /// <summary>
    /// Crops a planted sapling grows into that the world generator ALSO places by itself (wild Magecap and Jotun puffs in the Mistlands, wild seed carrots in the Black Forest,
    /// wild seed turnips in the swamp: enabled entries of the vanilla vegetation list, checked against the 1.0.x prefab dump). By name alone they are natural, and naming them
    /// would keep every Mistlands zone from ever being regenerated. They count as a player's only when they stand on cultivated ground (a cultivator painted it:
    /// <see cref="CultivationMask"/>), which a wild one never does. Trees grown from saplings (Beech1, Oak1, FirTree, ...) have no such sign; they are marked at planting
    /// time (Plant.Grow patch) and an older one cannot be told from a wild tree.
    /// </summary>
    private static readonly HashSet<string> AmbiguousCrops = new HashSet<string>(StringComparer.Ordinal)
    {
        "Pickable_Mushroom_Magecap", "Pickable_Mushroom_JotunPuffs", "Pickable_SeedCarrot", "Pickable_SeedTurnip", "Pickable_Barley",
    };

    /// <summary>A prefab that a sapling grows into and the generator also places (see <see cref="AmbiguousCrops"/>).</summary>
    public static bool IsAmbiguousCrop(string? name) => name != null && AmbiguousCrops.Contains(name);

    /// <summary>The kind a prefab has by its name alone (None for an unknown name).</summary>
    public static ObjKind OfName(string? name)
        => name != null && Names.TryGetValue(name, out ObjKind kind) ? kind : ObjKind.None;

    /// <summary>The kind of an object of this prefab at this spot: by name, and a crop that grows both wild and planted counts as planted on cultivated ground.</summary>
    public static ObjKind OfName(string? name, bool onCultivatedGround)
    {
        ObjKind kind = OfName(name);
        if (kind == ObjKind.None && onCultivatedGround && IsAmbiguousCrop(name)) kind = ObjKind.ProtectedPrefab;
        return kind;
    }

    /// <summary>Declares a prefab as protected (<see cref="ObjKind.ProtectedPrefab"/>) by name.</summary>
    public static void Add(string name, ObjKind kind = ObjKind.ProtectedPrefab)
    {
        if (!string.IsNullOrEmpty(name)) Names[name] = kind;
    }
}

/// <summary>The rules: what an object is, what stays, what protects.</summary>
internal static class ZoneRegenRules
{
    /// <summary>Dungeon interiors are built 5000 m above their entrance's zone (Location.cs); nothing below this is inside one.</summary>
    public const float InteriorHeight = 2500f;

    /// <summary>
    /// ...and an object this far above the ground of its zone is inside one. Both are needed: with a high-terrain map (Heightmap Amount 14.3) real peaks reach 2800 m, so the height alone would
    /// take a tree on a peak for a dungeon interior (never destroyed, and a player there would protect the zone). An interior is 5000 m above its entrance, far over this margin whatever
    /// the ground below it is.
    /// </summary>
    public const float InteriorAboveGround = 3000f;

    /// <summary>Combines everything known about one object into its kind.</summary>
    /// <param name="byName">The kind its prefab has (<see cref="PrefabRules.OfName"/> plus component-based ones such as item drops).</param>
    public static ObjKind Classify(ObjKind byName, long creator, bool tamed, bool buildMark, float y, bool isLocalPlayer, float groundY = float.NaN)
    {
        ObjKind kind = byName;
        if (creator != 0L) kind |= ObjKind.Piece;
        if (tamed && (kind & ObjKind.Player) == 0) kind |= ObjKind.Tamed;
        if (buildMark) kind |= ObjKind.Build;
        if (IsInterior(y, groundY)) kind |= ObjKind.Interior;
        if ((kind & ObjKind.Player) != 0 && isLocalPlayer) kind |= ObjKind.LocalPlayer;
        return kind;
    }

    /// <summary>
    /// Whether a thing at this height is inside a dungeon interior. <paramref name="groundY"/> is the ground height of its zone, or NaN when it is not known (then the height alone decides, as it
    /// always did); callers look it up only for something above <see cref="InteriorHeight"/>.
    /// </summary>
    public static bool IsInterior(float y, float groundY = float.NaN)
        => y > InteriorHeight && (float.IsNaN(groundY) || y - groundY > InteriorAboveGround);

    /// <summary>A terrain compiler stays when it holds edits (a hoed field, a road, a lake bed, sculpting), and is an empty shell otherwise: the game remakes it when somebody works the ground there.</summary>
    public static ObjKind CompilerKind(bool hasEdits, bool hasCaves = false) => hasCaves ? ObjKind.Compiler | ObjKind.Caves : hasEdits ? ObjKind.Compiler : ObjKind.None;

    /// <summary>Somebody lives here: what protects a zone, and a tamed animal (it would fall when the cave's floor goes).</summary>
    public static bool LivesHere(ObjKind kind, in RegenPolicy policy) => Protects(kind, policy) || (kind & ObjKind.Tamed) != 0;

    /// <summary>Never destroyed, in a zone that is reset.</summary>
    public static bool Survives(ObjKind kind)
        => (kind & (ObjKind.Player | ObjKind.Tombstone | ObjKind.Piece | ObjKind.Tamed | ObjKind.Build | ObjKind.ProtectedPrefab | ObjKind.KeepOnly | ObjKind.Compiler)) != 0;

    /// <summary>Whether the object keeps its zone (and the zones of its location) from being reset.</summary>
    public static bool Protects(ObjKind kind, in RegenPolicy policy)
    {
        if ((kind & (ObjKind.Piece | ObjKind.Tombstone | ObjKind.Build | ObjKind.ProtectedPrefab)) != 0) return true;
        if ((kind & ObjKind.Player) != 0) return policy.PlayersProtect || (kind & ObjKind.Interior) != 0;
        return false;
    }

    /// <summary>
    /// Whether the object is destroyed. Objects inside a dungeon interior (y &gt; 2500) are destroyed only together with the dungeon's
    /// location, i.e. when the unit has a placed location; with none they are left alone.
    /// </summary>
    public static bool ShouldDestroy(ObjKind kind, bool unitHasPlacedLocation)
    {
        if (Survives(kind)) return false;
        if ((kind & ObjKind.Interior) != 0 && !unitHasPlacedLocation) return false;
        return true;
    }
}

/// <summary>A location the game has placed (ZoneSystem.m_locationInstances with m_placed): its home zone, where its centre is, and how far its objects reach.</summary>
internal readonly struct PlacedLoc
{
    public readonly ZoneId Zone;
    public readonly float X;
    public readonly float Z;
    public readonly float Radius;

    public PlacedLoc(ZoneId zone, float x, float z, float radius) { Zone = zone; X = x; Z = z; Radius = radius; }
}

/// <summary>Zone arithmetic, the way the game does it.</summary>
internal static class ZoneMath
{
    public const double ZoneSize = 64.0;
    /// <summary>The game files objects under 512 x 512 sectors (ZoneSystem.SectorToIndex): zone ids -256..255. Anything else shares sector 0.</summary>
    public const int SectorMin = -256, SectorMax = 255;

    /// <summary>
    /// The zone ids the running world reaches, which the rectangles of <see cref="ZonesIn"/> and <see cref="InSectorRange"/> use. The game's own grid unless a large world
    /// widens it (<see cref="SetLimits"/>, called on the game side from the world's geometry). Main thread only.
    /// </summary>
    public static int Min { get; private set; } = SectorMin;
    public static int Max { get; private set; } = SectorMax;

    /// <summary>The zone ids -min..max the world reaches (clamped to what a Vector2s holds). A call with min above max restores the game's own grid.</summary>
    public static void SetLimits(int min, int max)
    {
        if (min > max) { min = SectorMin; max = SectorMax; }
        Min = Math.Max(short.MinValue, min);
        Max = Math.Min(short.MaxValue, max);
    }

    public static void ResetLimits() { Min = SectorMin; Max = SectorMax; }

    /// <summary>The text a zone that is out of range is reported with.</summary>
    public static string OutOfRangeText()
        => Min == SectorMin && Max == SectorMax
            ? "outside the game's sector grid (zone ids -256..255)"
            : "outside the world's sector grid (zone ids " + Min.ToString(CultureInfo.InvariantCulture) + ".." + Max.ToString(CultureInfo.InvariantCulture) + ")";

    /// <summary>ZoneSystem.GetZone: zone n spans 64 m around n * 64.</summary>
    public static ZoneId ZoneOf(double x, double z)
        => new ZoneId((int)Math.Floor((x + 32.0) / ZoneSize), (int)Math.Floor((z + 32.0) / ZoneSize));

    public static bool InSectorRange(ZoneId zone) => zone.X >= Min && zone.X <= Max && zone.Z >= Min && zone.Z <= Max;

    /// <summary>
    /// The zones whose 64 m square intersects the rectangle, as inclusive ranges clipped to the world's grid (min inclusive; a max edge exactly on a zone boundary does not pull in the
    /// next zone; a zero-width rectangle is still in one zone). False when the rectangle is empty (NaN, inverted) or entirely outside the grid.
    /// </summary>
    public static bool Bounds(double xMin, double zMin, double xMax, double zMax, out int x0, out int x1, out int z0, out int z1)
    {
        x0 = x1 = z0 = z1 = 0;
        if (double.IsNaN(xMin) || double.IsNaN(zMin) || double.IsNaN(xMax) || double.IsNaN(zMax)) return false;
        if (xMax < xMin || zMax < zMin) return false;
        double fx0 = Math.Floor((xMin + 32.0) / ZoneSize), fx1 = Math.Ceiling((xMax + 32.0) / ZoneSize) - 1.0;
        double fz0 = Math.Floor((zMin + 32.0) / ZoneSize), fz1 = Math.Ceiling((zMax + 32.0) / ZoneSize) - 1.0;
        if (fx1 < fx0) fx1 = fx0;       // a zero-width rectangle is still in one zone
        if (fz1 < fz0) fz1 = fz0;
        x0 = Math.Max(ClampToGrid(fx0), Min); x1 = Math.Min(ClampToGrid(fx1), Max);
        z0 = Math.Max(ClampToGrid(fz0), Min); z1 = Math.Min(ClampToGrid(fz1), Max);
        return x0 <= x1 && z0 <= z1;
    }

    /// <summary>How many zones the rectangle touches inside the world's grid (a count only, nothing is listed: a whole 100 km world is 9.8 million zones).</summary>
    public static long CountZonesIn(double xMin, double zMin, double xMax, double zMax)
        => Bounds(xMin, zMin, xMax, zMax, out int x0, out int x1, out int z0, out int z1) ? (long)(x1 - x0 + 1) * (z1 - z0 + 1) : 0L;

    /// <summary>The zones whose 64 m square intersects the rectangle (min inclusive; a max edge exactly on a zone boundary does not pull in the next zone), clipped to the world's sector grid, row by row.</summary>
    public static List<ZoneId> ZonesIn(double xMin, double zMin, double xMax, double zMax, int maxZones = 262144)
    {
        var result = new List<ZoneId>();
        if (!Bounds(xMin, zMin, xMax, zMax, out int x0, out int x1, out int z0, out int z1)) return result;
        for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                if (result.Count >= maxZones) return result;
                result.Add(new ZoneId(x, z));
            }
        return result;
    }

    // (One step outside the grid on each side, so that a rectangle that lies outside it lists nothing instead of its edge zones.)
    private static int ClampToGrid(double v) => v < Min - 1 ? Min - 1 : (v > Max + 1 ? Max + 1 : (int)v);

    /// <summary>The zones within <paramref name="radius"/> zones of any of <paramref name="zones"/>, those included.</summary>
    public static HashSet<ZoneId> Dilate(IEnumerable<ZoneId> zones, int radius)
    {
        var result = new HashSet<ZoneId>();
        foreach (ZoneId zone in zones)
            for (int dx = -radius; dx <= radius; dx++)
                for (int dz = -radius; dz <= radius; dz++)
                    result.Add(new ZoneId(zone.X + dx, zone.Z + dz));
        return result;
    }

    /// <summary>
    /// Whether the location's circle reaches beyond its home zone's 64 m square (so it can link zones). The game places a location so that its circle lies inside its zone, which is nearly
    /// all of them; a big world has a hundred times more of them, so this is asked first and costs no allocation.
    /// </summary>
    public static bool ReachesBeyondHome(PlacedLoc location)
    {
        double radius = location.Radius > 0f ? Math.Min(location.Radius, 1000f) : 0.0;
        double cx = location.Zone.X * ZoneSize, cz = location.Zone.Z * ZoneSize;
        return !(location.X - radius > cx - 32.0 && location.X + radius < cx + 32.0 && location.Z - radius > cz - 32.0 && location.Z + radius < cz + 32.0);   // (strictly inside: a circle that only touches the edge reaches the next zone, as TouchedZones counts it)
    }

    /// <summary>The zones a location's circle touches, its home zone first: a zone is touched when the circle reaches its 64 m square.</summary>
    public static List<ZoneId> TouchedZones(PlacedLoc location)
    {
        var touched = new List<ZoneId> { location.Zone };
        // (A circle that reaches over a kilometre is no location the game places; the cap keeps a bad value from listing thousands of zones.)
        double radius = location.Radius > 0f ? Math.Min(location.Radius, 1000f) : 0.0;
        double x = location.X, z = location.Z;
        int fromX = (int)Math.Floor((x - radius + 32.0) / ZoneSize), toX = (int)Math.Floor((x + radius + 32.0) / ZoneSize);
        int fromZ = (int)Math.Floor((z - radius + 32.0) / ZoneSize), toZ = (int)Math.Floor((z + radius + 32.0) / ZoneSize);
        for (int zx = fromX; zx <= toX; zx++)
            for (int zz = fromZ; zz <= toZ; zz++)
            {
                var zone = new ZoneId(zx, zz);
                if (zone == location.Zone) continue;
                double dx = Math.Max(Math.Abs(x - zx * ZoneSize) - 32.0, 0.0), dz = Math.Max(Math.Abs(z - zz * ZoneSize) - 32.0, 0.0);
                if (dx * dx + dz * dz <= radius * radius) touched.Add(zone);
            }
        return touched;
    }
}

/// <summary>What a skipped zone is reported with.</summary>
internal readonly struct ZoneSkip
{
    public readonly ZoneId Zone;
    public readonly RegenSkipReason Reason;
    public readonly string Detail;

    public ZoneSkip(ZoneId zone, RegenSkipReason reason, string detail) { Zone = zone; Reason = reason; Detail = detail; }
}

/// <summary>Zones that are reset together: one zone, or the zones linked through the locations whose circles reach beyond their home.</summary>
internal sealed class RegenUnit
{
    public readonly ZoneId[] Zones;
    /// <summary>How many of the zones are generated now (the others hold what a location left in them: cleared, not reset).</summary>
    public readonly int GeneratedCount;
    public readonly bool Grouped;
    /// <summary>The placed locations whose home zone is one of the unit's zones.</summary>
    public readonly PlacedLoc[] Locations;
    public long Distance;

    public RegenUnit(ZoneId[] zones, int generatedCount, bool grouped, PlacedLoc[]? locations = null)
    {
        Zones = zones;
        GeneratedCount = generatedCount;
        Grouped = grouped;
        Locations = locations ?? Array.Empty<PlacedLoc>();
    }
}

internal sealed class RegenPlan
{
    public readonly List<RegenUnit> Units = new List<RegenUnit>();
    public readonly List<ZoneSkip> Skipped = new List<ZoneSkip>();
    /// <summary>Generated zones that are in a unit (what the progress counts).</summary>
    public int ZonesToReset;
    /// <summary>Zones of a unit that nobody asked for but a shared location pulled in.</summary>
    public int PulledIn;
}

internal static class RegenPlanner
{
    /// <summary>
    /// Which zones are reset, in what order. <paramref name="requested"/> are the zones asked for; a zone that is not generated is skipped
    /// (it generates with the current settings when somebody visits) unless a location it shares with a generated zone makes it part of
    /// that zone's unit; <paramref name="focus"/> are the zones people are in, which are done first (none: the world's centre).
    /// </summary>
    public static RegenPlan Plan(IEnumerable<ZoneId> requested, Func<ZoneId, bool> isGenerated, IEnumerable<PlacedLoc> placed, IReadOnlyList<ZoneId> focus, Func<ZoneId, bool>? inRange = null)
    {
        inRange ??= ZoneMath.InSectorRange;
        var plan = new RegenPlan();
        var want = new HashSet<ZoneId>();
        var order = new List<ZoneId>();
        var placedList = new List<PlacedLoc>(placed);
        // (a zone holds at most one location instance; only the ones in the zones this plan deals with are indexed, filled in once the groups are known:
        //  a big world has a hundred times more locations than the game's own, and a small edit needs a handful of them)
        var homeOf = new Dictionary<ZoneId, PlacedLoc>();
        PlacedLoc[] LocationsOf(ZoneId[] zones)
        {
            var found = new List<PlacedLoc>();
            foreach (ZoneId z in zones) if (homeOf.TryGetValue(z, out PlacedLoc loc)) found.Add(loc);
            return found.ToArray();
        }
        foreach (ZoneId zone in requested)
        {
            if (!inRange(zone))
            {
                plan.Skipped.Add(new ZoneSkip(zone, RegenSkipReason.OutOfRange, ZoneMath.OutOfRangeText()));
                continue;
            }
            if (want.Add(zone)) order.Add(zone);
        }

        var groupOf = new Dictionary<ZoneId, int>();
        var groups = new List<ZoneId[]>();
        LinkLocations(placedList, groupOf, groups);

        var needed = new HashSet<ZoneId>(order);
        foreach (ZoneId zone in order)
            if (groupOf.TryGetValue(zone, out int linked))
                foreach (ZoneId member in groups[linked]) needed.Add(member);
        foreach (PlacedLoc loc in placedList)
            if (needed.Contains(loc.Zone)) homeOf[loc.Zone] = loc;

        var seenGroup = new HashSet<int>();
        foreach (ZoneId zone in order)
        {
            if (groupOf.TryGetValue(zone, out int g))
            {
                if (!seenGroup.Add(g)) continue;
                ZoneId[] members = groups[g];
                int generated = 0;
                foreach (ZoneId m in members) if (isGenerated(m)) generated++;
                if (generated == 0)
                {
                    foreach (ZoneId m in members)
                        if (want.Contains(m)) plan.Skipped.Add(new ZoneSkip(m, RegenSkipReason.NotGenerated, "not generated yet"));
                    continue;
                }
                plan.Units.Add(new RegenUnit(members, generated, grouped: true, LocationsOf(members)));
                plan.ZonesToReset += generated;
                foreach (ZoneId m in members)
                    if (!want.Contains(m) && isGenerated(m)) plan.PulledIn++;
            }
            else
            {
                if (!isGenerated(zone))
                {
                    plan.Skipped.Add(new ZoneSkip(zone, RegenSkipReason.NotGenerated, "not generated yet"));
                    continue;
                }
                var single = new[] { zone };
                plan.Units.Add(new RegenUnit(single, 1, grouped: false, LocationsOf(single)));
                plan.ZonesToReset++;
            }
        }

        // Nearest the players first; ties by x then z, so the order does not depend on how the request was listed.
        var near = new List<ZoneId>(focus);
        if (near.Count == 0) near.Add(new ZoneId(0, 0));
        foreach (RegenUnit unit in plan.Units)
        {
            long best = long.MaxValue;
            foreach (ZoneId z in unit.Zones)
                foreach (ZoneId f in near)
                {
                    long dx = z.X - f.X, dz = z.Z - f.Z;
                    long d = dx * dx + dz * dz;
                    if (d < best) best = d;
                }
            unit.Distance = best;
        }
        plan.Units.Sort((a, b) =>
        {
            int c = a.Distance.CompareTo(b.Distance);
            if (c != 0) return c;
            c = a.Zones[0].X.CompareTo(b.Zones[0].X);
            return c != 0 ? c : a.Zones[0].Z.CompareTo(b.Zones[0].Z);
        });
        return plan;
    }

    /// <summary>Zones linked through the locations that reach beyond their own: the groups, each with every zone it touches (sorted by x, then z). Only groups of two or more zones exist.</summary>
    internal static void LinkLocations(IEnumerable<PlacedLoc> locations, Dictionary<ZoneId, int> groupOf, List<ZoneId[]> groups)
    {
        var parent = new Dictionary<ZoneId, ZoneId>();
        ZoneId Root(ZoneId zone)
        {
            if (!parent.TryGetValue(zone, out ZoneId up))
            {
                parent[zone] = zone;
                return zone;
            }
            ZoneId root = zone;
            while (parent[root] != root) root = parent[root];
            while (zone != root)
            {
                up = parent[zone];
                parent[zone] = root;
                zone = up;
            }
            return root;
        }

        foreach (PlacedLoc location in locations)
        {
            if (!ZoneMath.ReachesBeyondHome(location)) continue;       // (touches its home zone only: links nothing)
            List<ZoneId> touched = ZoneMath.TouchedZones(location);
            if (touched.Count < 2) continue;
            ZoneId root = Root(touched[0]);
            for (int i = 1; i < touched.Count; i++) parent[Root(touched[i])] = root;
        }

        var members = new Dictionary<ZoneId, List<ZoneId>>();
        foreach (ZoneId zone in new List<ZoneId>(parent.Keys))
        {
            ZoneId root = Root(zone);
            if (!members.TryGetValue(root, out List<ZoneId>? list)) members[root] = list = new List<ZoneId>();
            list.Add(zone);
        }
        var sorted = new List<List<ZoneId>>();
        foreach (List<ZoneId> group in members.Values) if (group.Count > 1) sorted.Add(group);
        foreach (List<ZoneId> group in sorted) group.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Z.CompareTo(b.Z));
        sorted.Sort((a, b) => a[0].X != b[0].X ? a[0].X.CompareTo(b[0].X) : a[0].Z.CompareTo(b[0].Z));
        foreach (List<ZoneId> group in sorted)
        {
            foreach (ZoneId zone in group) groupOf[zone] = groups.Count;
            groups.Add(group.ToArray());
        }
    }
}

/// <summary>
/// The location bookkeeping the game side relies on, as pure functions. A placed location instance is un-placed by flipping m_placed and
/// letting its Y follow the ground; it stays registered under its zone with its X/Z, so vanilla's PlaceLocations puts the same location at the
/// same spot when the zone generates again. Nothing is registered or removed here, which is why seeding (RegisterLocation) cannot double-register
/// and a unique location or boss altar is never lost or duplicated. (Vanilla itself, on placing a UNIQUE location, drops its other un-placed
/// instances: <see cref="UniqueDuplicates"/>.)
/// </summary>
internal static class LocationBookkeeping
{
    /// <summary>The instance after un-placing: not placed, same X/Z, Y at the ground when it is known.</summary>
    public static (bool placed, float y) Unplace(float y, float? groundY) => (false, groundY.HasValue && !float.IsNaN(groundY.Value) ? groundY.Value : y);

    /// <summary>Of the un-placed instances sharing one unique location, the ones vanilla removes when one of them is placed (every other un-placed one).</summary>
    public static List<ZoneId> UniqueDuplicates(IEnumerable<(ZoneId zone, bool placed)> instancesOfOneUniqueLocation)
    {
        var drop = new List<ZoneId>();
        foreach (var (zone, placed) in instancesOfOneUniqueLocation) if (!placed) drop.Add(zone);
        return drop;
    }
}

/// <summary>What a frame may spend: this many objects, or this many milliseconds, whichever is reached first.</summary>
internal sealed class RegenBudget
{
    private readonly Func<double> clock;
    private readonly Func<int> objectsPerFrame;
    private readonly double maxMilliseconds;
    private double frameStart;
    private int maxObjects;
    private int used;

    /// <param name="objectsPerFrame">Asked at the start of each frame, so that it can follow who is connected.</param>
    public RegenBudget(Func<int> objectsPerFrame, double maxMilliseconds, Func<double>? clock = null)
    {
        this.objectsPerFrame = objectsPerFrame;
        this.maxMilliseconds = maxMilliseconds;
        this.clock = clock ?? SystemClock;
        maxObjects = Math.Max(1, objectsPerFrame());
    }

    public RegenBudget(int maxObjects, double maxMilliseconds, Func<double>? clock = null) : this(() => maxObjects, maxMilliseconds, clock) { }

    public static double SystemClock() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    public void NewFrame()
    {
        frameStart = clock();
        maxObjects = Math.Max(1, objectsPerFrame());
        used = 0;
    }

    public void Use(int objects) => used += objects;
    public int Room => Math.Max(0, maxObjects - used);
    public int Used => used;
    public bool Spent => used >= maxObjects || ClockSpent;
    /// <summary>The frame's milliseconds are used (work that costs time but sends nothing, such as listing a zone, looks at this only).</summary>
    public bool ClockSpent => clock() - frameStart >= maxMilliseconds;

    // ---- the limits the game side feeds it

    /// <summary>Objects destroyed per frame at most when nobody else is connected. They go to every client as one message of 12 bytes each; one message tops out at 512 KiB.</summary>
    public const int ObjectsPerFrame = 1500;
    /// <summary>The most a frame destroys with other players connected, however long it is.</summary>
    public const int ObjectsPerFrameWithPlayers = 100;
    /// <summary>With other players connected the work is held to this many objects a second by the clock (12 bytes each to every client).</summary>
    public const int ObjectsPerSecondWithPlayers = 6000;
    /// <summary>Milliseconds per frame at most.</summary>
    public const double MillisecondsPerFrame = 6.0;

    /// <summary>How many objects a frame of <paramref name="deltaSeconds"/> may destroy with other players connected: the share of the per-second rate that the frame is,
    /// rounded, with the fraction carried to the next frame; at least 1 and at most <see cref="ObjectsPerFrameWithPlayers"/>.</summary>
    public static int PerFrameWithPlayers(double deltaSeconds, ref double fraction)
    {
        double seconds = deltaSeconds > 0.0 && !double.IsInfinity(deltaSeconds) ? deltaSeconds : 0.0;
        double want = ObjectsPerSecondWithPlayers * seconds + fraction;
        int whole = (int)Math.Round(want);
        fraction = want - whole;
        return Math.Max(1, Math.Min(ObjectsPerFrameWithPlayers, whole));
    }
}

/// <summary>What a run did.</summary>
internal sealed class RegenResult
{
    public readonly List<ZoneId> Reset = new List<ZoneId>();
    public readonly List<ZoneId> Cleared = new List<ZoneId>();      // zones nobody generated whose location parts were removed (not counted as reset)
    public readonly List<ZoneSkip> Skipped = new List<ZoneSkip>();
    public readonly List<ZoneId> LocationsUnplaced = new List<ZoneId>();
    /// <summary>Locations that no longer fit and were moved inside their zone (InvalidLocations.Relocate).</summary>
    public readonly List<ZoneId> LocationsMoved = new List<ZoneId>();
    /// <summary>The same moves with names and spots.</summary>
    public readonly List<LocationMove> MovedDetail = new List<LocationMove>();
    /// <summary>Locations that no longer fit and are placed again where they are registered (InvalidLocations.PlaceAnyway).</summary>
    public readonly List<ZoneId> LocationsMisfit = new List<ZoneId>();
    public int Total;       // generated zones the run will deal with
    public int Done;        // ... that are reset or skipped
    public long Removed;
    /// <summary>A preview only: of the zones that would be reset, how many are loaded now, and how many objects those would lose.</summary>
    public int PreviewLoadedZones;
    public long PreviewLoadedObjects;
    public long SpawnedRemoved;
    public long Kept;
    public int Errors;
    public bool Aborted;
    public int Percent => Total == 0 ? 100 : (int)(Done * 100L / Total);
}

/// <summary>The objects of one zone, handed out in pieces.</summary>
internal interface IZoneListing
{
    /// <summary>How many objects the zone holds (known at once).</summary>
    int Count { get; }
    /// <summary>Classifies up to <paramref name="max"/> more objects into <paramref name="into"/>; returns how many it added (0 once everything was handed out).</summary>
    int Next(List<RegenObject> into, int max);
}

/// <summary>The answer of <see cref="IRegenWorld.CheckLocation"/>.</summary>
internal readonly struct LocationFit
{
    public readonly bool Fits;
    /// <summary>What is wrong, in words (empty when it fits).</summary>
    public readonly string Detail;
    /// <summary>The location's name and where it is registered now (for the report of a move).</summary>
    public readonly string Name;
    public readonly float FromX;
    public readonly float FromZ;
    /// <summary>A spot in the same zone where it fits was found (asked for only).</summary>
    public readonly bool CanMove;
    public readonly float MoveX;
    public readonly float MoveZ;

    private LocationFit(bool fits, string detail, string name, float fromX, float fromZ, bool canMove, float x, float z)
    { Fits = fits; Detail = detail; Name = name; FromX = fromX; FromZ = fromZ; CanMove = canMove; MoveX = x; MoveZ = z; }

    public static LocationFit Ok => new LocationFit(true, "", "", 0f, 0f, false, 0f, 0f);
    public static LocationFit Misfit(string detail, string name = "", float fromX = 0f, float fromZ = 0f) => new LocationFit(false, detail ?? "", name ?? "", fromX, fromZ, false, 0f, 0f);
    public static LocationFit MisfitMovable(string detail, float x, float z, string name = "", float fromX = 0f, float fromZ = 0f) => new LocationFit(false, detail ?? "", name ?? "", fromX, fromZ, true, x, z);
}

/// <summary>A location that was (or would be) moved inside its zone because it no longer fitted the ground.</summary>
internal readonly struct LocationMove
{
    public readonly ZoneId Zone;
    public readonly string Name;
    public readonly float FromX, FromZ, ToX, ToZ;

    public LocationMove(ZoneId zone, string name, float fromX, float fromZ, float toX, float toZ)
    { Zone = zone; Name = name ?? ""; FromX = fromX; FromZ = fromZ; ToX = toX; ToZ = toZ; }

    public double Distance => Math.Sqrt((double)(ToX - FromX) * (ToX - FromX) + (double)(ToZ - FromZ) * (ToZ - FromZ));
}

/// <summary>The world, as far as the work needs it. ZoneRegenerator's GameWorld is the real one; the harness has another.</summary>
internal interface IRegenWorld
{
    /// <summary>False once the world is gone (the player went to the menu): the work stops.</summary>
    bool Alive { get; }
    /// <summary>A new frame begins.</summary>
    void NewFrame();
    /// <summary>Everything destroyed so far is told to every machine now, this one included: it is out of the world's lists when this returns, and so out of a save.</summary>
    void Flush();
    bool IsGenerated(ZoneId zone);
    /// <summary>A loaded copy of the zone exists (people are near, or it has not been unloaded yet).</summary>
    bool IsLoaded(ZoneId zone);
    /// <summary>Every object that stands in the zone, by position (all of it at once: for what is small, such as a zone after its objects went).</summary>
    List<RegenObject> ObjectsIn(ZoneId zone);
    /// <summary>The same, in pieces: finding the objects is cheap, classifying each is what takes time, so a frame can stop in the middle of a big zone.</summary>
    IZoneListing OpenListing(ZoneId zone);
    /// <summary>
    /// Whether the PLACED location registered under this zone still fits the ground it stands on now: its biome, altitude and terrain delta against its ZoneLocation, the
    /// rules the game itself applied when it chose the spot. When it does not and <paramref name="findSpot"/> is set, looks inside the same zone for the nearest spot where it fits.
    /// </summary>
    LocationFit CheckLocation(ZoneId zone, bool findSpot);
    /// <summary>The zone's placed location is registered at another X / Z of the same zone (called before <see cref="Unplace"/>).</summary>
    void MoveLocation(ZoneId zone, float x, float z);
    /// <summary>The object with this handle, as it is now; null when there is none.</summary>
    RegenObject? Find(ObjId id);
    /// <summary>Destroys the object (queued for the clients); false when it was no longer there, was destroyed already, or is one to keep. Hands back the creature a spawner holds at this moment (none for anything else).</summary>
    bool Destroy(RegenObject obj, out ObjId spawned);
    /// <summary>Whether a PLACED location is registered under this zone.</summary>
    bool HasPlacedLocation(ZoneId zone);
    /// <summary>The zone's placed location is to be placed again, at the ground's new height.</summary>
    void Unplace(ZoneId zone);
    /// <summary>The zone is no longer generated.</summary>
    void Ungenerate(ZoneId zone);
    /// <summary>A loaded copy of the zone is thrown away.</summary>
    void RetireRoot(ZoneId zone);
    /// <summary>Zones were reset (modules that remember per-zone work forget it).</summary>
    void NotifyReset(IReadOnlyList<ZoneId> zones);
    /// <summary>
    /// Protection that is data and not an object (baked buildings that are drawn from a layer file): the text a module gave for this zone, or null. A zone with an answer counts as
    /// holding a player's build: left alone and reported, and it protects its neighbours within the protect radius. <see cref="ZoneRegenerator.AddZoneProtectionRule"/> registers the rules.
    /// </summary>
    string? DataProtectionOf(ZoneId zone);
}

/// <summary>
/// One run of the work. Units are emptied one at a time, a frame's worth of objects at a time (the clock is looked at every
/// <see cref="SliceSize"/> objects); an emptied unit waits for the next frame, so that its destroyed objects (and their colliders) are
/// really gone, and is then finished: its locations are un-placed, its zones are no longer generated and their loaded copies are thrown
/// away, all in one go. A save (<see cref="BeforeSave"/>) empties and finishes whatever is under way first, so a file never holds half a zone.
/// </summary>
internal sealed class RegenWork
{
    /// <summary>Objects destroyed between two looks at the budget.</summary>
    internal const int SliceSize = 32;

    private readonly IRegenWorld world;
    private readonly RegenPlan plan;
    private readonly RegenPolicy policy;
    private readonly RegenBudget budget;
    private readonly RegenResult result;
    private readonly bool atomic;
    private readonly bool previewOnly;

    // The unit being emptied, and what is left of it.
    private bool inFlight;
    private RegenUnit? flightUnit;
    private bool flightHasLocation;
    private List<RegenObject> doomed = new List<RegenObject>();
    private int at;
    // Units emptied and waiting for the next frame.
    private readonly List<(RegenUnit unit, bool hasLocation)> awaiting = new List<(RegenUnit, bool)>();
    // Zones left alone (protected): creatures that walked into them are not hunted down.
    private readonly HashSet<ZoneId> keptZones = new HashSet<ZoneId>();
    private readonly Dictionary<ZoneId, bool> protectorCache = new Dictionary<ZoneId, bool>();
    private readonly Dictionary<ZoneId, bool> homeCache = new Dictionary<ZoneId, bool>();

    /// <param name="atomic">Empty and finish each unit in one go with no frame in between (the save hook is unavailable, so a save could otherwise see half a unit). Used by tests as well.</param>
    /// <param name="previewOnly">Decide everything a run would (what is left alone and why, what would go, which locations would move) but touch nothing: use <see cref="PreviewSteps"/>.</param>
    public RegenWork(IRegenWorld world, RegenPlan plan, RegenPolicy policy, RegenBudget budget, RegenResult result, bool atomic = false, bool previewOnly = false)
    {
        this.previewOnly = previewOnly;
        this.world = world;
        this.plan = plan;
        this.policy = policy;
        this.budget = budget;
        this.result = result;
        this.atomic = atomic;
    }

    public bool InFlight => inFlight;
    public int Awaiting => awaiting.Count;

    private void StartFrame()
    {
        budget.NewFrame();
        world.NewFrame();
        FinishAwaiting();
    }

    public IEnumerator Steps()
    {
        result.Total = plan.ZonesToReset;
        foreach (ZoneSkip s in plan.Skipped) result.Skipped.Add(s);
        StartFrame();
        foreach (RegenUnit unit in plan.Units)
        {
            if (budget.Spent)
            {
                yield return null;
                StartFrame();
            }
            if (!world.Alive)
            {
                result.Aborted = true;
                yield break;
            }
            // Looking at the unit (listing and classifying its objects, the neighbours' for the protect radius, the fit of its locations) costs time but sends nothing:
            // it stops when the frame's milliseconds are used and goes on in the next frame. Nothing is destroyed until all of it is done.
            IEnumerator begin = BeginSteps(unit);
            while (begin.MoveNext())
            {
                yield return null;
                StartFrame();
                if (!world.Alive)
                {
                    result.Aborted = true;
                    yield break;
                }
            }
            if (!beginOk) continue;
            while (inFlight)
            {
                Slice(atomic ? int.MaxValue : Math.Min(SliceSize, Math.Max(1, budget.Room)));
                // A unit that has begun is finished, whoever comes near: half of it is gone.
                if (inFlight && budget.Spent)
                {
                    yield return null;
                    StartFrame();
                    if (!world.Alive)
                    {
                        result.Aborted = true;
                        yield break;
                    }
                }
            }
        }
        if (awaiting.Count > 0)
        {
            yield return null;
            StartFrame();
        }
    }

    /// <summary>
    /// The decisions of <see cref="Steps"/> without the work (the work must have been made with <c>previewOnly</c>): every unit is looked at the same way a run would look
    /// at it, in pieces inside the frame's clock, and what a run would do is counted in the result (zones reset, objects removed and kept, locations un-placed and moved)
    /// or why the unit would be left alone. Nothing in the world changes.
    /// </summary>
    public IEnumerator PreviewSteps()
    {
        result.Total = plan.ZonesToReset;
        foreach (ZoneSkip s in plan.Skipped) result.Skipped.Add(s);
        budget.NewFrame();
        foreach (RegenUnit unit in plan.Units)
        {
            if (budget.ClockSpent)
            {
                yield return null;
                budget.NewFrame();
            }
            if (!world.Alive)
            {
                result.Aborted = true;
                yield break;
            }
            IEnumerator begin = BeginSteps(unit);
            while (begin.MoveNext())
            {
                yield return null;
                budget.NewFrame();
                if (!world.Alive)
                {
                    result.Aborted = true;
                    yield break;
                }
            }
        }
    }

    // Objects classified between two looks at the clock while a zone is listed.
    internal const int ListChunk = 256;

    private bool beginOk;
    // Locations that no longer fit and are to be moved when their unit is finished: decided while the unit is looked at, applied at the finish.
    private readonly Dictionary<ZoneId, LocationMove> pendingMoves = new Dictionary<ZoneId, LocationMove>();

    // A unit's turn: left alone, or listed and started (beginOk says which). A coroutine: it yields when the frame's time is used.
    private IEnumerator BeginSteps(RegenUnit unit)
    {
        beginOk = false;
        int n = unit.Zones.Length;
        var lists = new List<RegenObject>[n];
        bool hasLocation = false;
        for (int i = 0; i < n; i++)
        {
            var list = new List<RegenObject>();
            lists[i] = list;
            IZoneListing listing = world.OpenListing(unit.Zones[i]);
            if (listing.Count > list.Capacity) list.Capacity = listing.Count;
            while (listing.Next(list, ListChunk) > 0)
                if (budget.ClockSpent) yield return null;
            if (world.HasPlacedLocation(unit.Zones[i])) hasLocation = true;
            budget.Use(1);
        }

        // 1. something a player built, in the unit or next to it
        if (!policy.IncludeProtected)
        {
            for (int i = 0; i < n; i++)
            {
                int count = 0;
                foreach (RegenObject o in lists[i]) if (ZoneRegenRules.Protects(o.Kind, policy)) count++;
                if (count > 0)
                {
                    LeaveAlone(unit, unit.Zones[i], RegenSkipReason.Protected, count + " protected object(s) here");
                    yield break;
                }
                string? data = world.DataProtectionOf(unit.Zones[i]);
                if (data != null)
                {
                    LeaveAlone(unit, unit.Zones[i], RegenSkipReason.Protected, data);
                    yield break;
                }
            }
            if (policy.ProtectRadius > 0)
            {
                var inUnit = new HashSet<ZoneId>(unit.Zones);
                foreach (ZoneId z in ZoneMath.Dilate(unit.Zones, policy.ProtectRadius))
                {
                    if (inUnit.Contains(z)) continue;
                    if (!protectorCache.TryGetValue(z, out bool has))
                    {
                        has = world.DataProtectionOf(z) != null;
                        IZoneListing listing = world.OpenListing(z);
                        var piece = new List<RegenObject>();
                        while (!has && listing.Next(piece, ListChunk) > 0)
                        {
                            foreach (RegenObject o in piece) if (ZoneRegenRules.Protects(o.Kind, policy)) { has = true; break; }
                            piece.Clear();
                            if (!has && budget.ClockSpent) yield return null;
                        }
                        protectorCache[z] = has;
                    }
                    if (has)
                    {
                        string? nearData = world.DataProtectionOf(z);
                        LeaveAlone(unit, z, RegenSkipReason.NearProtected, (nearData ?? "protected objects") + " in zone " + z + " (protect radius " + policy.ProtectRadius + ")");
                        yield break;
                    }
                }
            }
        }

        // 1b. a cave somebody lives in, or next door to (its roof and floor are this zone's ground): never
        bool caves = false;
        for (int i = 0; i < n && !caves; i++)
            foreach (RegenObject o in lists[i]) if ((o.Kind & ObjKind.Caves) != 0) { caves = true; break; }
        if (caves)
        {
            for (int i = 0; i < n; i++)
                foreach (RegenObject o in lists[i])
                    if (ZoneRegenRules.LivesHere(o.Kind, policy))
                    {
                        LeaveAlone(unit, unit.Zones[i], RegenSkipReason.CaveHome, "caves are dug here and somebody lives in the zone");
                        yield break;
                    }
            foreach (ZoneId z in ZoneMath.Dilate(unit.Zones, 1))
            {
                if (!homeCache.TryGetValue(z, out bool home))
                {
                    IZoneListing listing = world.OpenListing(z);
                    var piece = new List<RegenObject>();
                    while (!home && listing.Next(piece, ListChunk) > 0)
                    {
                        foreach (RegenObject o in piece) if (ZoneRegenRules.LivesHere(o.Kind, policy)) { home = true; break; }
                        piece.Clear();
                        if (!home && budget.ClockSpent) yield return null;
                    }
                    homeCache[z] = home;
                }
                if (home)
                {
                    LeaveAlone(unit, unit.Zones[0], RegenSkipReason.CaveHome, "caves are dug here and somebody lives next to them, in zone " + z);
                    yield break;
                }
            }
        }

        // 2. with "include protected": a location that would be built again over a player's build is not touched (its zone is reset otherwise, the build stays,
        //    and the location's walls would come up around and through it)
        if (policy.IncludeProtected)
        {
            foreach (PlacedLoc loc in unit.Locations)
                for (int i = 0; i < n; i++)
                    foreach (RegenObject o in lists[i])
                        if (ZoneRegenRules.Protects(o.Kind, policy) && LocationReaches(loc, o))
                        {
                            LeaveAlone(unit, loc.Zone, RegenSkipReason.LocationOverBuild,
                                "a protected object stands inside the location at (" + Math.Round(loc.X).ToString(CultureInfo.InvariantCulture) + ", " + Math.Round(loc.Z).ToString(CultureInfo.InvariantCulture)
                                + "), which would be built again over it");
                            yield break;
                        }
        }

        // 3. a location that no longer fits the new ground is never put back silently
        var moves = new List<LocationMove>();
        var misfit = new List<ZoneId>();
        foreach (PlacedLoc loc in unit.Locations)
        {
            if (!world.HasPlacedLocation(loc.Zone)) continue;
            LocationFit fit = world.CheckLocation(loc.Zone, findSpot: policy.InvalidLocations == InvalidLocations.Relocate);
            budget.Use(1);
            if (!fit.Fits)
            {
                if (policy.InvalidLocations == InvalidLocations.PlaceAnyway) misfit.Add(loc.Zone);
                else if (policy.InvalidLocations == InvalidLocations.Relocate && fit.CanMove)
                    moves.Add(new LocationMove(loc.Zone, fit.Name, fit.Name.Length > 0 ? fit.FromX : loc.X, fit.Name.Length > 0 ? fit.FromZ : loc.Z, fit.MoveX, fit.MoveZ));
                else
                {
                    LeaveAlone(unit, loc.Zone, RegenSkipReason.LocationInvalid,
                        fit.Detail + (policy.InvalidLocations == InvalidLocations.Relocate ? " (and no spot in its zone fits)" : ""));
                    yield break;
                }
            }
            if (budget.ClockSpent) yield return null;
        }
        if (previewOnly)
        {
            RecordPreview(unit, lists, hasLocation, moves, misfit);
            yield break;
        }
        foreach (LocationMove m in moves) pendingMoves[m.Zone] = m;
        foreach (ZoneId z in misfit) result.LocationsMisfit.Add(z);

        doomed = new List<RegenObject>();
        for (int i = 0; i < n; i++)
            foreach (RegenObject o in lists[i])
            {
                if (ZoneRegenRules.ShouldDestroy(o.Kind, hasLocation)) doomed.Add(o);
                else result.Kept++;
            }
        inFlight = true;
        flightUnit = unit;
        flightHasLocation = hasLocation;
        at = 0;
        beginOk = true;
        if (doomed.Count == 0) Complete();
    }

    // What a run would do with this unit, counted (preview only).
    private void RecordPreview(RegenUnit unit, List<RegenObject>[] lists, bool hasLocation, List<LocationMove> moves, List<ZoneId> misfit)
    {
        for (int i = 0; i < unit.Zones.Length; i++)
        {
            ZoneId zone = unit.Zones[i];
            int going = 0;
            foreach (RegenObject o in lists[i])
            {
                if (ZoneRegenRules.ShouldDestroy(o.Kind, hasLocation)) going++;
                else result.Kept++;
            }
            result.Removed += going;
            if (world.IsGenerated(zone))
            {
                result.Reset.Add(zone);
                result.Done++;
                if (world.IsLoaded(zone))
                {
                    result.PreviewLoadedZones++;
                    result.PreviewLoadedObjects += going;
                }
            }
            else result.Cleared.Add(zone);
            if (world.HasPlacedLocation(zone)) result.LocationsUnplaced.Add(zone);
        }
        foreach (LocationMove m in moves)
        {
            result.LocationsMoved.Add(m.Zone);
            result.MovedDetail.Add(m);
        }
        foreach (ZoneId z in misfit) result.LocationsMisfit.Add(z);
    }

    // Whether the object stands within the location's circle (its exterior radius, at least 8 m for one whose radius is unknown).
    private static bool LocationReaches(PlacedLoc loc, RegenObject o)
    {
        double radius = Math.Max(loc.Radius > 0f ? Math.Min(loc.Radius, 1000f) : 0f, 8f);
        double dx = o.X - loc.X, dz = o.Z - loc.Z;
        return dx * dx + dz * dz <= radius * radius;
    }

    // Whether something protected stands in the zone now (looked at once per zone and run; for a creature found in a zone). With includeProtected nothing is left alone for it.
    private bool ZoneHoldsProtector(ZoneId zone)
    {
        if (policy.IncludeProtected) return false;
        if (!protectorCache.TryGetValue(zone, out bool has))
        {
            has = world.DataProtectionOf(zone) != null;
            if (!has)
            foreach (RegenObject o in world.ObjectsIn(zone))
                if (ZoneRegenRules.Protects(o.Kind, policy)) { has = true; break; }
            protectorCache[zone] = has;
        }
        return has;
    }

    private void LeaveAlone(RegenUnit unit, ZoneId holder, RegenSkipReason why, string detail)
    {
        foreach (ZoneId z in unit.Zones)
        {
            keptZones.Add(z);
            bool generated = world.IsGenerated(z);
            if (!generated && !unit.Grouped) continue;
            RegenSkipReason reason = why;
            string text = detail;
            if (z != holder)
            {
                reason = unit.Grouped && why == RegenSkipReason.Protected ? RegenSkipReason.LocationGroupProtected : why;
                if (!unit.Grouped) text = detail;
                else if (why == RegenSkipReason.LocationInvalid || why == RegenSkipReason.LocationOverBuild || why == RegenSkipReason.CaveHome) text = "shares a location with zone " + holder + ": " + detail;
                else text = "shares a location with zone " + holder + ", which holds protected objects";
            }
            result.Skipped.Add(new ZoneSkip(z, reason, text));
            if (generated) result.Done++;
        }
    }

    // Destroys up to <limit> objects of the unit being emptied; the unit is complete with its last.
    private void Slice(int limit)
    {
        int n = Math.Min(limit, doomed.Count - at);
        for (int i = 0; i < n; i++)
            if (world.Destroy(doomed[at + i], out ObjId spawned))
            {
                result.Removed++;
                FollowSpawn(spawned);
            }
        at += Math.Max(0, n);
        budget.Use(Math.Max(0, n));
        if (at >= doomed.Count) Complete();
    }

    // The creature a destroyed spawner made, wherever it has walked to: a reset zone gets new spawners with no memory, so the old creature would
    // stay and a second would be made beside it.
    private void FollowSpawn(ObjId spawned)
    {
        if (spawned.IsNone) return;
        RegenObject? found = world.Find(spawned);
        if (!found.HasValue) return;
        RegenObject creature = found.Value;
        // (A creature standing in a zone that is left alone, or that holds something protected and has not had its turn yet, is not hunted down.)
        if (!ZoneRegenRules.ShouldDestroy(creature.Kind, true) || keptZones.Contains(creature.Zone) || ZoneHoldsProtector(creature.Zone)) return;
        if (world.Destroy(creature, out _))
        {
            result.Removed++;
            result.SpawnedRemoved++;
        }
    }

    // The unit's objects are all gone: it is finished when the next frame begins (at once in atomic mode).
    private void Complete()
    {
        inFlight = false;
        doomed = new List<RegenObject>();
        RegenUnit unit = flightUnit!;
        bool hasLocation = flightHasLocation;
        flightUnit = null;
        if (atomic)
        {
            world.Flush();
            Finish(unit, hasLocation);
        }
        else awaiting.Add((unit, hasLocation));
    }

    private void FinishAwaiting()
    {
        if (awaiting.Count == 0) return;
        world.Flush();
        var units = new List<(RegenUnit unit, bool hasLocation)>(awaiting);
        awaiting.Clear();
        foreach (var (unit, hasLocation) in units)
        {
            Finish(unit, hasLocation);
            budget.Use(unit.Zones.Length);
        }
    }

    private void Finish(RegenUnit unit, bool hasLocation)
    {
        var reset = new List<ZoneId>();
        foreach (ZoneId zone in unit.Zones)
        {
            // Whatever appeared since the unit was listed (a zone nobody had generated, come near by now) goes with it.
            foreach (RegenObject o in world.ObjectsIn(zone))
                if (ZoneRegenRules.ShouldDestroy(o.Kind, hasLocation) && world.Destroy(o, out _)) result.Removed++;

            if (world.HasPlacedLocation(zone))
            {
                if (pendingMoves.TryGetValue(zone, out LocationMove move))
                {
                    pendingMoves.Remove(zone);
                    world.MoveLocation(zone, move.ToX, move.ToZ);
                    result.LocationsMoved.Add(zone);
                    result.MovedDetail.Add(move);
                }
                world.Unplace(zone);
                result.LocationsUnplaced.Add(zone);
            }
            if (world.IsGenerated(zone))
            {
                world.Ungenerate(zone);
                world.RetireRoot(zone);
                result.Reset.Add(zone);
                reset.Add(zone);
                result.Done++;
            }
            else result.Cleared.Add(zone);
        }
        if (reset.Count > 0) world.NotifyReset(reset);
    }

    /// <summary>The rest of the unit being emptied goes now, with no budget: for a save, and for a stop, since a zone must not be left half empty and generated.</summary>
    public void FinishInFlight()
    {
        while (inFlight) Slice(int.MaxValue);
    }

    /// <summary>What a save needs first: no zone half emptied, every destroyed object out of the world's lists, and every emptied unit finished (not generated, location not placed) or untouched.</summary>
    public void BeforeSave()
    {
        if (!world.Alive) return;
        FinishInFlight();
        FinishAwaiting();
        world.Flush();
    }

    /// <summary>Stops the run: what is under way is finished, the rest of the plan is not started.</summary>
    public void Stop(string reason)
    {
        try { BeforeSave(); }
        finally
        {
            foreach (RegenUnit unit in RemainingUnits())
                foreach (ZoneId z in unit.Zones)
                    if (world.IsGenerated(z)) result.Skipped.Add(new ZoneSkip(z, RegenSkipReason.WorldClosed, reason));
        }
    }

    private IEnumerable<RegenUnit> RemainingUnits()
    {
        var done = new HashSet<ZoneId>(result.Reset);
        foreach (ZoneSkip s in result.Skipped) done.Add(s.Zone);
        foreach (RegenUnit unit in plan.Units)
        {
            bool any = false;
            foreach (ZoneId z in unit.Zones) if (done.Contains(z)) { any = true; break; }
            if (!any) yield return unit;
        }
    }
}

/// <summary>How long a regeneration takes, roughly, on a quiet machine (a fixed cost per zone plus the removal of its objects).</summary>
internal static class RegenEstimate
{
    public const double SecondsPerZone = 0.05;
    public const double ObjectsPerSecondAlone = 20000.0;

    /// <summary>With other players connected the work is held to <see cref="RegenBudget.ObjectsPerSecondWithPlayers"/>.</summary>
    public static double Seconds(int zones, long objects, bool otherPlayers)
    {
        double rate = otherPlayers ? RegenBudget.ObjectsPerSecondWithPlayers : ObjectsPerSecondAlone;
        return Math.Max(0, zones) * SecondsPerZone + Math.Max(0L, objects) / rate;
    }
}

/// <summary>What the report says.</summary>
internal static class RegenText
{
    private static string Count(long n, string one, string many)
        => n == 1 ? "1 " + one : n.ToString("N0", CultureInfo.InvariantCulture) + " " + many;

    public static string Summary(RegenResult r, double seconds, bool includeProtected, int pulledIn)
    {
        string text = r.Aborted
            ? "Zone regeneration stopped after " + Count(r.Done, "zone", "zones") + " of " + r.Total.ToString("N0", CultureInfo.InvariantCulture) + ": the world closed."
            : "Zone regeneration finished in " + seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s: " + Count(r.Reset.Count, "zone", "zones") + " reset, "
              + Count(r.Removed, "object", "objects") + " removed.";
        if (r.Kept > 0) text += " " + Count(r.Kept, "object stays", "objects stay") + " (players, what players built, tombstones, tamed animals, ground edits, item drops).";
        int prot = 0, notGen = 0, other = 0, invalid = 0, overBuild = 0, cave = 0;
        string invalidWhy = "";
        foreach (ZoneSkip s in r.Skipped)
        {
            if (s.Reason == RegenSkipReason.NotGenerated) notGen++;
            else if (s.Reason == RegenSkipReason.Protected || s.Reason == RegenSkipReason.NearProtected || s.Reason == RegenSkipReason.LocationGroupProtected) prot++;
            else if (s.Reason == RegenSkipReason.LocationInvalid)
            {
                invalid++;
                if (invalidWhy.Length == 0) invalidWhy = s.Detail;
            }
            else if (s.Reason == RegenSkipReason.LocationOverBuild) overBuild++;
            else if (s.Reason == RegenSkipReason.CaveHome) cave++;
            else other++;
        }
        if (prot > 0) text += " " + Count(prot, "zone was", "zones were") + " left alone: something a player built was in " + (prot == 1 ? "it" : "them") + (includeProtected ? "" : " (ask for 'include protected' to reset the natural objects there anyway)") + ".";
        if (invalid > 0)
            text += " " + Count(invalid, "zone was", "zones were") + " left alone because the location in " + (invalid == 1 ? "it" : "them") + " no longer fits the ground" + (invalidWhy.Length > 0 ? " (" + invalidWhy + ")" : "")
                    + ": it would have been put back in the wrong biome, in the sea or on a cliff. Relocate it (ask to 'move locations that no longer fit': it moves to the nearest spot in its zone where it fits), restore the ground under it, or ask to place it anyway.";
        if (overBuild > 0)
            text += " " + Count(overBuild, "zone was", "zones were") + " left alone because a location there would have been built again over something a player built.";
        if (cave > 0) text += " " + Count(cave, "zone was", "zones were") + " left alone because somebody lives in or next to the caves dug there (always, also with 'include protected').";
        if (notGen > 0) text += " " + Count(notGen, "zone was", "zones were") + " not generated yet (they generate with the current settings when somebody visits).";
        if (other > 0) text += " " + Count(other, "zone was", "zones were") + " skipped for other reasons (see the report).";
        if (pulledIn > 0) text += " " + Count(pulledIn, "zone was", "zones were") + " added because a location reaches into " + (pulledIn == 1 ? "it" : "them") + ".";
        if (r.LocationsUnplaced.Count > 0) text += " " + Count(r.LocationsUnplaced.Count, "location", "locations") + " will be placed again where " + (r.LocationsUnplaced.Count == 1 ? "it was" : "they were") + (r.LocationsMoved.Count > 0 ? " (" + r.LocationsMoved.Count.ToString(CultureInfo.InvariantCulture) + " moved inside " + (r.LocationsMoved.Count == 1 ? "its zone" : "their zones") + " to a spot that fits)" : "") + ".";
        if (r.LocationsMisfit.Count > 0) text += " " + Count(r.LocationsMisfit.Count, "location", "locations") + " will be placed where " + (r.LocationsMisfit.Count == 1 ? "it is" : "they are") + " registered although " + (r.LocationsMisfit.Count == 1 ? "it does" : "they do") + " not fit the ground any more (as asked).";
        if (r.Errors > 0) text += " " + Count(r.Errors, "error", "errors") + ", see the log.";
        if (!r.Aborted && r.Reset.Count > 0) text += " A reset zone fills again when somebody comes near.";
        return text;
    }

    /// <summary>What a preview says: the same facts as <see cref="Summary"/>, in the conditional.</summary>
    public static string PreviewSummary(RegenResult r, double estimateSeconds, int pulledIn)
    {
        string text = r.Aborted
            ? "Preview stopped after " + Count(r.Done, "zone", "zones") + " of " + r.Total.ToString("N0", CultureInfo.InvariantCulture) + ": the world closed."
            : "Preview: " + Count(r.Reset.Count, "zone", "zones") + " would be reset (" + r.PreviewLoadedZones.ToString("N0", CultureInfo.InvariantCulture) + " loaded now), "
              + Count(r.Removed, "object", "objects") + " removed (" + r.PreviewLoadedObjects.ToString("N0", CultureInfo.InvariantCulture) + " in loaded zones)"
              + (r.Kept > 0 ? ", " + Count(r.Kept, "object stays", "objects stay") : "") + ", about " + Duration(estimateSeconds) + ".";
        int prot = 0, notGen = 0, invalid = 0, overBuild = 0, other = 0, cave = 0;
        foreach (ZoneSkip s in r.Skipped)
        {
            if (s.Reason == RegenSkipReason.NotGenerated) notGen++;
            else if (s.Reason == RegenSkipReason.Protected || s.Reason == RegenSkipReason.NearProtected || s.Reason == RegenSkipReason.LocationGroupProtected) prot++;
            else if (s.Reason == RegenSkipReason.LocationInvalid) invalid++;
            else if (s.Reason == RegenSkipReason.LocationOverBuild) overBuild++;
            else if (s.Reason == RegenSkipReason.CaveHome) cave++;
            else other++;
        }
        if (prot > 0) text += " " + Count(prot, "zone", "zones") + " would be left alone: something a player built is in or next to " + (prot == 1 ? "it" : "them") + ".";
        if (invalid > 0) text += " " + Count(invalid, "zone", "zones") + " would be left alone: the location in " + (invalid == 1 ? "it" : "them") + " no longer fits the ground.";
        if (overBuild > 0) text += " " + Count(overBuild, "zone", "zones") + " would be left alone: a location there would be built again over a player's build.";
        if (cave > 0) text += " " + Count(cave, "zone", "zones") + " would be left alone: somebody lives in or next to the caves dug there.";
        if (other > 0) text += " " + Count(other, "zone", "zones") + " would be skipped for other reasons.";
        if (notGen > 0) text += " " + Count(notGen, "zone", "zones") + " not generated yet (nothing to reset).";
        if (pulledIn > 0) text += " " + Count(pulledIn, "zone", "zones") + " added because a location reaches into " + (pulledIn == 1 ? "it" : "them") + ".";
        if (r.LocationsUnplaced.Count > 0) text += " " + Count(r.LocationsUnplaced.Count, "location", "locations") + " would be placed again" + (r.LocationsMoved.Count > 0 ? " (" + r.LocationsMoved.Count.ToString(CultureInfo.InvariantCulture) + " moved inside their zone)" : "") + ".";
        if (r.LocationsMisfit.Count > 0) text += " " + Count(r.LocationsMisfit.Count, "location", "locations") + " would be placed although they do not fit the ground.";
        return text;
    }

    private static string Duration(double seconds)
    {
        if (seconds < 90) return Math.Max(1, (int)Math.Round(seconds)).ToString(CultureInfo.InvariantCulture) + " s";
        if (seconds < 5400) return ((int)Math.Round(seconds / 60.0)).ToString(CultureInfo.InvariantCulture) + " min";
        return (seconds / 3600.0).ToString("0.0", CultureInfo.InvariantCulture) + " h";
    }

    public static string ProgressLine(RegenResult r)
        => "Zone regeneration: " + r.Done.ToString("N0", CultureInfo.InvariantCulture) + " of " + Count(r.Total, "zone", "zones") + " (" + r.Percent + "%), " + Count(r.Removed, "object", "objects") + " removed.";
}
