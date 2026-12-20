// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// The six groups of High Terrain's patches (BC10's <c>HighTerrainToggles</c>), each on exactly while the loaded world wants them (<see cref="HighTerrain.Wanted"/>) and off for every other world, which keeps the
/// game's own code. Each group is applied and removed on its own, so one that the installed game (or another mod) does not allow is logged and leaves the rest:
/// (1) inside a dungeon (<c>Character.InInterior</c> and the 12 methods that call it), (2) random events, (3) the ground rays, (4) the AI's navigation tiles, (5) altitude limits, (6) the Valkyrie.
/// A separate Harmony instance carries them, so nothing here touches another feature's patches.
/// Patch order (CONTRACT A5.4): High Terrain patches no height or biome method (<c>GetBiomeHeight</c>, <c>GetBiome</c>); its only postfix is on <c>Pathfinding.GetTilePos</c>, so it needs no priority.
/// </summary>
internal static class HighTerrainToggles
{
    internal const string HarmonyId = "com.wubarrk.betterworlds.maps.highterrain";

    internal enum HookKind { Prefix, Postfix, Transpiler }

    // One patch method on one game method.
    internal sealed class Hook
    {
        public readonly Func<MethodBase?> Target;
        public readonly string Description;
        public readonly string PatchName;
        public readonly HookKind Kind;

        public Hook(Func<MethodBase?> target, string description, string patchName, HookKind kind)
        {
            Target = target;
            Description = description;
            PatchName = patchName;
            Kind = kind;
        }

        public MethodInfo? Patch() => AccessTools.Method(typeof(HighTerrainPatches), PatchName);
    }

    internal sealed class Toggle
    {
        public readonly string Name;
        public readonly string FailureMessage;
        public readonly Hook[] Hooks;
        public bool Applied { get; private set; }
        /// <summary>The reason this group is off though it is wanted (a target the game does not have, a failed patch); null when it is fine.</summary>
        public string? Problem { get; private set; }

        public Toggle(string name, string failureMessage, params Hook[] hooks)
        {
            Name = name;
            FailureMessage = failureMessage;
            Hooks = hooks;
        }

        /// <summary>Switches the group to <paramref name="wanted"/>. Never throws.</summary>
        public void Update(Harmony harmony, bool wanted)
        {
            if (wanted == Applied && (!wanted || Problem == null)) return;
            try
            {
                var targets = new MethodBase?[Hooks.Length];
                var patches = new MethodInfo?[Hooks.Length];
                for (int i = 0; i < Hooks.Length; i++)
                {
                    try { targets[i] = Hooks[i].Target(); }
                    catch (Exception e) { MapLog.Warn($"[Maps] High terrain: {Hooks[i].Description}: {e.GetType().Name}: {e.Message}"); targets[i] = null; }
                    patches[i] = Hooks[i].Patch();
                }
                if (Applied)
                {
                    MapLog.Info("[Maps] Unpatching " + Name);
                    Unpatch(harmony, targets, patches);
                    Applied = false;
                }
                Problem = null;
                if (!wanted) return;
                for (int i = 0; i < Hooks.Length; i++)
                {
                    if (targets[i] == null || patches[i] == null)
                    {
                        Problem = $"{Hooks[i].Description} was not found in this game";
                        MapLog.Warn($"[Maps] High terrain: {Hooks[i].Description} was not found in this game, so {Name} stays off. {FailureMessage}");
                        return;
                    }
                }
                MapLog.Info("[Maps] Patching " + Name);
                try
                {
                    Apply(harmony, targets!, patches!);
                }
                catch (Exception e)
                {
                    Problem = e.Message;
                    MapLog.Error($"[Maps] High terrain: {FailureMessage}{e.Message}");
                    try { Unpatch(harmony, targets, patches); } catch (Exception) { /* nothing was applied */ }
                }
            }
            catch (Exception e)
            {
                Problem = e.Message;
                MapLog.Error($"[Maps] High terrain: {Name}: {e.GetType().Name}: {e.Message}");
            }
        }

        private static void Unpatch(Harmony harmony, MethodBase?[] targets, MethodInfo?[] patches)
        {
            for (int i = 0; i < targets.Length; i++)
                if (targets[i] != null && patches[i] != null)
                    harmony.Unpatch(targets[i], patches[i]);
        }

        // One Harmony call per game method, with all of its patch methods.
        private void Apply(Harmony harmony, MethodBase[] targets, MethodInfo[] patches)
        {
            foreach (MethodBase target in targets.Distinct())
            {
                HarmonyMethod? prefix = null, postfix = null, transpiler = null;
                for (int i = 0; i < Hooks.Length; i++)
                {
                    if (targets[i] != target) continue;
                    var method = new HarmonyMethod(patches[i]);
                    switch (Hooks[i].Kind)
                    {
                        case HookKind.Prefix: prefix = method; break;
                        case HookKind.Postfix: postfix = method; break;
                        default: transpiler = method; break;
                    }
                }
                PatchProcessor processor = harmony.CreateProcessor(target);
                if (prefix != null) processor.AddPrefix(prefix);
                if (postfix != null) processor.AddPostfix(postfix);
                if (transpiler != null) processor.AddTranspiler(transpiler);
                processor.Patch();
            }
            Applied = true;
        }
    }

    private static Hook OnGame(Type type, string method, Type[]? arguments, string patch, HookKind kind)
        => new Hook(() => arguments == null ? AccessTools.Method(type, method) : AccessTools.Method(type, method, arguments), type.Name + "." + method, patch, kind);

    private static Hook OnGame(Func<MethodBase?> method, string description, string patch, HookKind kind) => new Hook(method, description, patch, kind);

    /// <summary>The groups, in the order they are switched.</summary>
    internal static readonly Toggle[] All =
    {
        // Character.InInterior is "higher than 3000 m": standing on a mountain above that is being in a dungeon, which switches off the terrain's render group, the weather, building and the random events. The three ways
        // of asking, patched for every caller (a mod's), and each of the game's twelve methods that ask (thirteen calls: Teleport.Interact asks twice), rewritten to call HighTerrain.Interior: Mono builds the 12-14 byte
        // InInterior methods into the methods that call them, so a patch of them is not seen by a caller that was compiled before it.
        new Toggle("High terrain: Character.InInterior and the methods that call it", "The game's own 3000 m rule stays: ",
            OnGame(typeof(Character), nameof(Character.InInterior), new[] { typeof(Vector3) }, nameof(HighTerrainPatches.InteriorOfPoint), HookKind.Prefix),
            OnGame(typeof(Character), nameof(Character.InInterior), new[] { typeof(Transform) }, nameof(HighTerrainPatches.InteriorOfTransform), HookKind.Prefix),
            OnGame(typeof(Character), nameof(Character.InInterior), Type.EmptyTypes, nameof(HighTerrainPatches.InteriorOfCharacter), HookKind.Prefix),
            OnGame(typeof(Character), "Awake", null, nameof(HighTerrainPatches.RedirectInterior), HookKind.Transpiler),
            OnGame(typeof(Character), "UpdateWalking", null, nameof(HighTerrainPatches.RedirectInterior), HookKind.Transpiler),
            OnGame(typeof(Player), "PlacePiece", null, nameof(HighTerrainPatches.RedirectInterior), HookKind.Transpiler),
            OnGame(typeof(Player), "UpdatePlacementGhost", null, nameof(HighTerrainPatches.RedirectInterior), HookKind.Transpiler),
            OnGame(typeof(Attack), "Start", null, nameof(HighTerrainPatches.RedirectInterior), HookKind.Transpiler),
            OnGame(typeof(BaseAI), "CanHearTarget", new[] { typeof(Transform), typeof(float), typeof(Character) }, nameof(HighTerrainPatches.RedirectInterior), HookKind.Transpiler),
            OnGame(typeof(BaseAI), "CanUseAttack", null, nameof(HighTerrainPatches.RedirectInterior), HookKind.Transpiler),
            OnGame(typeof(EnvMan), "UpdateEnvironment", null, nameof(HighTerrainPatches.RedirectInterior), HookKind.Transpiler),
            OnGame(typeof(EnvMan), "UpdateWind", null, nameof(HighTerrainPatches.RedirectInterior), HookKind.Transpiler),
            OnGame(typeof(RenderGroupSystem), "LateUpdate", null, nameof(HighTerrainPatches.RedirectInterior), HookKind.Transpiler),
            OnGame(typeof(Location), nameof(Location.GetLocation), null, nameof(HighTerrainPatches.RedirectInterior), HookKind.Transpiler),
            OnGame(typeof(Teleport), nameof(Teleport.Interact), null, nameof(HighTerrainPatches.RedirectInterior), HookKind.Transpiler)),

        // RandEventSystem tests "y > 3000" itself, where an event is not told to a player or started near one.
        new Toggle("High terrain: random events", "The random events keep the game's own 3000 m: ",
            OnGame(typeof(RandEventSystem), "IsInsideRandomEventArea", null, nameof(HighTerrainPatches.RedirectEventHeight), HookKind.Transpiler),
            OnGame(typeof(RandEventSystem), "GetValidEventPoints", null, nameof(HighTerrainPatches.RedirectEventHeight), HookKind.Transpiler)),

        // The ground rays that start at a height of their own: GetGroundHeight at 6000 m (the player's way home after logging out, the check that lifts a character from under the ground, tombstones, snapping),
        // GetGroundData at 5000 m over its point (which a zone's vegetation, with y 0, and a creature's spawn read the terrain by), IsBlocked at 2000 m over its point (a zone's vegetation again), the grass's
        // GetGroundInfo at 500 m over its point, and the AI's FindGround at 6000 m.
        new Toggle("High terrain: the ground rays", "Ground above 5000 m is not found: ",
            OnGame(typeof(ZoneSystem), nameof(ZoneSystem.GetGroundHeight), new[] { typeof(Vector3) }, nameof(HighTerrainPatches.RaiseGroundRay), HookKind.Transpiler),
            OnGame(typeof(ZoneSystem), nameof(ZoneSystem.GetGroundHeight), new[] { typeof(Vector3), typeof(float).MakeByRefType() }, nameof(HighTerrainPatches.RaiseGroundRay), HookKind.Transpiler),
            OnGame(typeof(ZoneSystem), nameof(ZoneSystem.GetGroundData), null, nameof(HighTerrainPatches.RaiseGroundDataRay), HookKind.Transpiler),
            OnGame(typeof(ZoneSystem), nameof(ZoneSystem.IsBlocked), null, nameof(HighTerrainPatches.RaiseBlockedRay), HookKind.Transpiler),
            OnGame(typeof(Pathfinding), "FindGround", null, nameof(HighTerrainPatches.RaiseGroundRay), HookKind.Transpiler),
            OnGame(typeof(ClutterSystem), nameof(ClutterSystem.GetGroundInfo), null, nameof(HighTerrainPatches.RaiseClutterRay), HookKind.Transpiler)),

        // The AI's navigation tiles are 6000 m high and centred on 2500 m: -500 m to 5500 m.
        new Toggle("High terrain: the AI's navigation tiles", "Creatures walk only between -500 m and 5500 m: ",
            OnGame(typeof(Pathfinding), nameof(Pathfinding.GetTilePos), null, nameof(HighTerrainPatches.TilePosition), HookKind.Postfix)),

        // The upper altitude of a plant (ZoneSystem.PlaceVegetation), a location (the placement coroutine), a creature (SpawnSystem.IsSpawnPointGood) and the grass (ClutterSystem.GenerateVegPatch): 1000 m over the
        // water unless an entry says otherwise, and the parts of a location that RandomSpawn and RandomObject switch off above 10000 m.
        new Toggle("High terrain: altitude limits", "Plants, creatures and locations stay under the game's 1000 m: ",
            OnGame(typeof(ZoneSystem), nameof(ZoneSystem.PlaceVegetation), null, nameof(HighTerrainPatches.LiftMaxAltitude), HookKind.Transpiler),
            OnGame(() => AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(ZoneSystem), nameof(ZoneSystem.GenerateLocationsTimeSliced),
                new[] { typeof(ZoneSystem.ZoneLocation), typeof(System.Diagnostics.Stopwatch), typeof(ZPackage) })), "ZoneSystem.GenerateLocationsTimeSliced", nameof(HighTerrainPatches.LiftMaxAltitude), HookKind.Transpiler),
            OnGame(typeof(SpawnSystem), "IsSpawnPointGood", null, nameof(HighTerrainPatches.LiftMaxAltitude), HookKind.Transpiler),
            OnGame(typeof(ClutterSystem), "GenerateVegPatch", null, nameof(HighTerrainPatches.LiftMaxAltitude), HookKind.Transpiler),
            OnGame(typeof(RandomSpawn), nameof(RandomSpawn.Randomize), null, nameof(HighTerrainPatches.LiftMaxElevation), HookKind.Transpiler),
            OnGame(typeof(RandomObject), nameof(RandomObject.Randomize), null, nameof(HighTerrainPatches.LiftMaxElevation), HookKind.Transpiler)),

        // A new player is carried in by the Valkyrie from 500 m and down to 100 m.
        new Toggle("High terrain: the Valkyrie", "A new player on high ground starts under it: ",
            OnGame(typeof(Valkyrie), "Awake", null, nameof(HighTerrainPatches.ValkyrieAwake), HookKind.Prefix)),
    };

    private static Harmony? harmony;

    /// <summary>
    /// Switches every group to what the loaded world wants (<see cref="HighTerrain.Active"/>). Main thread. A group that fails is logged and the others go on: the world loads either way, as vanilla's heights would.
    /// </summary>
    internal static void Update()
    {
        bool wanted = HighTerrain.Active;
        harmony ??= new Harmony(HarmonyId);
        foreach (Toggle toggle in All)
        {
            try { toggle.Update(harmony, wanted); }
            catch (Exception e) { MapLog.Error($"[Maps] High terrain: {toggle.Name}: {e.GetType().Name}: {e.Message}"); }
        }
    }

    /// <summary>Which groups are on, for the Utilities tab: "6 of 6 groups patched" / "off".</summary>
    internal static string Status()
    {
        if (!HighTerrain.Active) return "off (this world's height rules are the game's own)";
        int on = All.Count(t => t.Applied);
        var problems = All.Where(t => t.Problem != null).Select(t => t.Name + ": " + t.Problem).ToList();
        return $"on, land up to {HighTerrain.Top:0} m: {on} of {All.Length} groups patched" + (problems.Count > 0 ? "; " + string.Join("; ", problems) : "");
    }
}
