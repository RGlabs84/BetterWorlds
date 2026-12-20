// Written for BetterWorlds (BAKE-DESIGN 3.5 K12, 6.1 R2).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace BetterWorlds.Bakes;

// THE STARTUP SELF-CHECK (K12). The runtime half reaches into the game by the names of things that are private in the game: the publicizer
// lets the code say them, and the game's own assembly decides at run time whether they are still there. Iron Gate renames and moves private members
// between builds without notice, the build players run (1.0.20 at the time of writing) is not the one the code was written against (1.0.17), and a
// member that is gone fails as a MissingMethodException or a MissingFieldException in the middle of a frame, in a patch, in the place that least
// wants it (a zone that cannot generate).
//
// So the module asks first. Every member it depends on is looked up by name, once, when it starts; the first that is missing is named in the log, and
// the module stands down: no patch is applied (SERVER members: the whole module), or the client half does not start (CLIENT members: nothing is
// drawn, the server half keeps seeding, protecting and reconciling). A log line, never an exception. Members that only a fallback or a nicety
// needs are SOFT: they are named, and that feature is off.
//
// The lists are plain code (typeof and names), so the same check runs against any build of the game: the offline harness loads the Bakes assembly
// against 1.0.17 and against the 1.0.20 assemblies on this machine and calls Run.
internal sealed class SelfCheckResult
{
  /// <summary>Members the server half cannot do without (the whole module stands down).</summary>
  public readonly List<string> Server = [];
  /// <summary>Members the client half cannot do without (nothing is drawn).</summary>
  public readonly List<string> Client = [];
  /// <summary>Members only a fallback or a nicety needs.</summary>
  public readonly List<string> Soft = [];
  /// <summary>How many members were looked up.</summary>
  public int Checked;

  public bool ServerOk => Server.Count == 0;
  public bool ClientOk => Client.Count == 0;

  public string? FirstServer => Server.Count > 0 ? Server[0] : null;
  public string? FirstClient => Client.Count > 0 ? Client[0] : null;
}

internal static class BakedSelfCheck
{
  private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

  private static SelfCheckResult? cached;

  /// <summary>The check, made once per session of the game (both halves ask).</summary>
  internal static SelfCheckResult Cached() => cached ??= Run();

  /// <summary>Looks every member up. Never throws.</summary>
  internal static SelfCheckResult Run()
  {
    var r = new SelfCheckResult();
    try
    {
      Server(r);
      Client(r);
      Soft(r);
    }
    catch (Exception e)
    {
      // a type that cannot even be loaded is the same as a member that is missing
      r.Server.Add("the game's types could not be read: " + e.GetType().Name + ": " + e.Message);
    }
    return r;
  }

  /// <summary>One line for the log.</summary>
  internal static string Describe(SelfCheckResult r)
  {
    if (r.ServerOk && r.ClientOk && r.Soft.Count == 0)
      return $"all {r.Checked} members of the game that the bake layer reaches into are present";
    var parts = new List<string>();
    if (!r.ServerOk)
      parts.Add("missing for the server half: " + string.Join(", ", r.Server));
    if (!r.ClientOk)
      parts.Add("missing for the client half: " + string.Join(", ", r.Client));
    if (r.Soft.Count > 0)
      parts.Add("missing, and a feature off for it: " + string.Join(", ", r.Soft));
    return string.Join("; ", parts);
  }

  // ---- what the server half reaches into --------------------------------------------------------------------------------------------------

  private static void Server(SelfCheckResult r)
  {
    var into = r.Server;
    // the three patches the seeding and the reconciliation hang on, and what they read
    Method(r, into, typeof(ZoneSystem), "PlaceZoneCtrl", typeof(Vector2s), typeof(Vector3), typeof(ZoneSystem.SpawnMode), typeof(List<GameObject>));
    Method(r, into, typeof(ZNet), "LoadWorld");
    Method(r, into, typeof(ZNet), "LoadOldWorld");
    Field(r, into, typeof(ZNet), "m_loadError");
    // the objects of a zone, and taking them out (the sector scheme is the Director's: SectorToIndex is patched, the lists are the game's)
    Method(r, into, typeof(ZoneSystem), "SectorToIndex", typeof(Vector2s));
    Method(r, into, typeof(ZoneSystem), "GetZone", typeof(Vector3));
    Field(r, into, typeof(ZDOMan), "m_objectsBySector");
    Field(r, into, typeof(ZDOMan), "m_portalObjects");
    Method(r, into, typeof(ZDOMan), "SendDestroyed");
    Method(r, into, typeof(ZDOMan), "GetPortalList");
    Method(r, into, typeof(ZDOMan), "DestroyZDO", typeof(ZDO));
    Method(r, into, typeof(ZDOMan), "GetZDO", typeof(ZDOID));
    Method(r, into, typeof(ZDOMan), "GetSessionID");
    Method(r, into, typeof(ZDOMan), "SetDirtyPortals");
    Method(r, into, typeof(ZDO), "SetOwner", typeof(long));
    Method(r, into, typeof(ZDO), "SetOwnerInternal", typeof(long));
    Method(r, into, typeof(ZDO), "IsOwner");
    Method(r, into, typeof(ZDO), "IncreaseDataRevision");
    Method(r, into, typeof(ZDO), "RemoveInt", typeof(int));
    Field(r, into, typeof(ZoneSystem), "m_generatedZones");
    Field(r, into, typeof(ZoneSystem), "m_vegetation");
    Method(r, into, typeof(ZoneSystem), "InsideClearArea");
    Property(r, into, typeof(Game), "PortalPrefabHash");
    // making a piece the way the game makes a vegetation object
    Method(r, into, typeof(ZNetView), "StartGhostInit");
    Method(r, into, typeof(ZNetView), "FinishGhostInit");
    Method(r, into, typeof(ZNetView), "SetLocalScale", typeof(Vector3));
    Field(r, into, typeof(ZNetView), "m_syncInitialScale");
    Method(r, into, typeof(ZNetScene), "GetPrefab", typeof(int));
    Method(r, into, typeof(ZNetScene), "GetPrefab", typeof(string));
    Method(r, into, typeof(ZNetScene), "FindInstance", typeof(ZDO));
    Method(r, into, typeof(ZNetScene), "Destroy", typeof(GameObject));
    // the protection of a piece
    Method(r, into, typeof(WearNTear), "Awake");
    Method(r, into, typeof(WearNTear), "ApplyDamage", typeof(float), typeof(HitData));
    Field(r, into, typeof(WearNTear), "m_nview");
    Field(r, into, typeof(WearNTear), "m_noRoofWear");
    Field(r, into, typeof(WearNTear), "m_noSupportWear");
    Field(r, into, typeof(WearNTear), "m_burnable");
    Method(r, into, typeof(Piece), "CanBeRemoved");
    Field(r, into, typeof(Piece), "m_canBeRemoved");
    Field(r, into, typeof(Piece), "m_nview");
    // the ground (patched in while a layer has ground)
    Method(r, into, typeof(WorldGenerator), "GetBiomeHeight", typeof(Heightmap.Biome), typeof(float), typeof(float), typeof(Color).MakeByRefType(), typeof(bool), typeof(bool));
    // what a piece holds (the reconciliation never destroys it)
    foreach (var name in new[] { "s_items", "s_item", "s_queued", "s_spawnOre", "s_content", "s_ammo", "s_level", "s_creator" })
      Field(r, into, typeof(ZDOVars), name);
  }

  // ---- what the client half reaches into ----------------------------------------------------------------------------------------------------

  private static void Client(SelfCheckResult r)
  {
    var into = r.Client;
    // the zone hold
    Field(r, into, typeof(ZoneSystem), "m_loadingObjectsInZones");
    Method(r, into, typeof(ZoneSystem), "SetLoadingInZone", typeof(ZDO));
    Method(r, into, typeof(ZoneSystem), "ZonesWithinRadius", typeof(Vector2s), typeof(Vector2s), typeof(int), typeof(bool));
    Field(r, into, typeof(ZDO), "m_position");
    Method(r, into, typeof(ZDO), "Init");
    Property(r, into, typeof(ZDO), "Type");
    Method(r, into, typeof(ZNetScene), "Awake");
    Method(r, into, typeof(ZNetScene), "IsAreaReady", typeof(Vector3));
    Method(r, into, typeof(ZNet), "GetSyncedSimulationDistance");
    Method(r, into, typeof(ZNet), "GetReferencePosition");
    // a lit copy and a seat are made as the game makes its placement ghost
    Field(r, into, typeof(ZNetView), "m_forceDisableInit");
    Field(r, into, typeof(TerrainOp), "m_forceDisableTerrainOps");
    // the harvest of a prefab
    Field(r, into, typeof(MaterialVariation), "m_materials");
    Field(r, into, typeof(MaterialVariation), "m_materialIndex");
    Field(r, into, typeof(RandomMaterialValues), "m_vectorProperties");
    Field(r, into, typeof(RandomPieceRotation), "m_rotateX");
    Field(r, into, typeof(RandomPieceRotation), "m_stepsX");
    Field(r, into, typeof(WearNTear), "m_new");
    Field(r, into, typeof(WearNTear), "m_worn");
    Field(r, into, typeof(WearNTear), "m_broken");
    Field(r, into, typeof(Chair), "m_attachPoint");
    Method(r, into, typeof(Player), "GetAttachPoint");
    Field(r, into, typeof(Player), "m_localPlayer");
  }

  // ---- what only a fallback or a nicety needs -------------------------------------------------------------------------------------------------

  private static void Soft(SelfCheckResult r)
  {
    var into = r.Soft;
    // the lit copies' light shadows restart a coroutine of the game by its name
    Method(r, into, typeof(LightLod), "UpdateLoop");
    Field(r, into, typeof(LightLod), "m_shadowLod");
    // the fireplace objects a lit copy shows and hides
    foreach (var name in new[] { "m_enabledObject", "m_enabledObjectHigh", "m_fullObject", "m_enabledObjectLow", "m_halfObject", "m_emptyObject", "m_playerBaseObject" })
      Field(r, into, typeof(Fireplace), name);
    // the terrain refresh when the Director has no TerrainRebuild (BakedGround.PokeTerrain)
    Field(r, into, typeof(Heightmap), "s_heightmaps");
    Field(r, into, typeof(Heightmap), "m_buildData");
    Field(r, into, typeof(HeightmapBuilder), "m_instance");
    Field(r, into, typeof(HeightmapBuilder), "m_lock");
    Field(r, into, typeof(HeightmapBuilder), "m_ready");
    Method(r, into, typeof(ClutterSystem), "ResetGrass", typeof(Vector3), typeof(float));
    Method(r, into, typeof(Minimap), "DeleteMapTextureData", typeof(string));
  }

  // ---- the lookups ----------------------------------------------------------------------------------------------------------------------------

  private static string Name(Type t, string member) => t.Name + "." + member;

  private static void Method(SelfCheckResult r, List<string> into, Type type, string name, params Type[] args)
  {
    r.Checked++;
    MethodInfo? found = null;
    try
    {
      found = args.Length == 0 && !HasOverloads(type, name) ? type.GetMethod(name, Any) : args.Length == 0 ? type.GetMethod(name, Any, null, Type.EmptyTypes, null) : type.GetMethod(name, Any, null, args, null);
      // a method named without its parameters (a private nested type among them): any overload of that name will do
      if (found == null && args.Length == 0)
        found = type.GetMethods(Any).FirstOrDefault(m => m.Name == name);
    }
    catch (AmbiguousMatchException)
    {
      found = type.GetMethods(Any).FirstOrDefault(m => m.Name == name);
    }
    if (found == null)
      into.Add(Name(type, name) + "(" + string.Join(", ", args.Select(a => a.Name)) + ")");
  }

  private static bool HasOverloads(Type type, string name) => type.GetMethods(Any).Count(m => m.Name == name) > 1;

  private static void Field(SelfCheckResult r, List<string> into, Type type, string name)
  {
    r.Checked++;
    if (type.GetField(name, Any) == null)
      into.Add(Name(type, name) + " (field)");
  }

  private static void Property(SelfCheckResult r, List<string> into, Type type, string name)
  {
    r.Checked++;
    if (type.GetProperty(name, Any) == null && type.GetField(name, Any) == null)
      into.Add(Name(type, name) + " (property)");
  }
}
