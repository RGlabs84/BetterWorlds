# BetterDungeons: dungeon resets, placement and dressing

Open this file when someone asks for dungeons that reset on a timer, for a crypt or cave at an exact spot, for creatures or chests of their own in a
dungeon, when a player cannot join a world because of BetterDungeons, when someone asks about `bw_dungeon` or the Studio's Dungeons tab, or when
another mod wants to dress or reset dungeons. BetterDungeons is the fourteenth plugin (`BetterWorlds.Dungeons.dll`, Id `BetterDungeons`, GUID
`com.wubarrk.betterworlds.dungeons`, Studio tab order 85). It started at version 0.11.0 like every module and is versioned separately after that (0.11.2 now: a fallback log line, below). It
hard-depends on the Director (`com.wubarrk.betterworlds`) and on BetterLocations (`com.wubarrk.betterworlds.locations`).

> **Not yet tested in game:** the rules, the table reader, the reset planner, the dressing and the settings write are proven offline (1240 checks in
> the BetterDungeons harness, mutants killed), the Harmony patch targets are proven against the real game assemblies of 1.0.17 and 1.0.20 by
> reflection and real apply, and the join rule by the Director's harness. No dungeon has been built, reset or dressed in a running game. Say what you
> checked, and ask the user to look in `BepInEx/LogOutput.log` for lines that start `[Better Dungeons]`.

## What it is

- **A registry** of every dungeon interior the game builds (crypts, caves, mines, the frost cave, the Mistlands and Ashlands dungeons), each tagged on its
  generator object so the tag survives a restart. A dungeon built before the module was there is adopted at the world's first tick.
- **A reset clock.** Every few hours of *world* time a dungeon is built again from the same place, turn and seed: same rooms, new chests and monsters.
  It happens only when nobody is inside, and tombstones and player characters in it stay.
- **A table of dungeons a world adds** (`betterdungeons.json`): a vanilla donor under a new name, with creatures and chests of its own and an optional
  fixed spot. This is the format VALtima's `valtima-dungeons.json` v1 uses, unchanged.
- **`Place`**: a vanilla dungeon at coordinates, pinned before its zone is generated, or installed into a zone that is already generated and holds no
  base.
- **Dressing seams** (`IDungeonDresser`, `IChestFiller`) so another mod decides what a creature class or a chest level means. Without one, a built-in
  `plain` dresser and filler do the job.

Not in this release: caves with no generator (`TrollCave02`, `BearCave`; they are reported as "no generator: not managed" and are never touched), a
sculpted approach to a placed mouth (the ground is not changed), a network protocol of its own (a remote admin's tab sends console lines).

## Files

All paths are in the world's profile folder `BepInEx/config/BetterWorlds/worlds/<name>_<uid>/`; the templates' copy is
`BepInEx/config/BetterWorlds/betterdungeons.json`.

- `betterdungeons.json`: the table and the `settings` block. A **non-worldgen synced file**: not frozen with the world, editable live (a change
  reloads the table), sent to clients inline when they join, adopted from the templates when a world is created. The module writes a default (no
  rows, the default settings) into the templates when none is there.
- There is **no state file**. Everything that must last is on the generator's object in the save: the clock, the box, the seed, the location's place,
  turn and seed (ZDO keys with the prefix `bw_dg`, permanent once a world is saved).
- Lookup order for the table: a provider another mod registered with `DungeonApi.SetTableProvider`; else the world's file, then the templates'; else no
  table (only the game's own dungeons are managed). A Better Continents v11/v12 world (legacy fallback) is supported: this module changes no terrain.
- Config (`BepInEx/config/com.wubarrk.betterworlds.dungeons.cfg`, section `[Dungeons]`): `Enable Dungeons` (true), `Tick Seconds` (10, 5 to 600),
  `Empty Grace Seconds` (20, 0 to 600), `Log Events` (false).

## The table

```json
{
  "version": 1,
  "world": "",
  "settings": { "resetHours": 3, "resetGameDungeons": true, "gameResetHours": 3, "skipUntouched": true, "pauseInDesignMode": true,
                "respawnMultiplier": 1, "extraChestScale": 1, "maxResetsPerTick": 1 },
  "dungeons": [
    { "name": "Despise", "alias": "VALtima_Dungeon_Despise", "donor": "MountainCave02", "mouth": { "x": -4555, "z": 3661 },
      "creatures": [ { "uo": "Lizardman", "weight": 45, "fit": 0.95 }, { "uo": "Ettin", "weight": 42 } ],
      "chests": [ { "level": 1, "weight": 2 }, { "level": 2, "weight": 10 } ],
      "respawnMinMinutes": 5, "respawnMaxMinutes": 10 },
    { "name": "BritainGraveyard", "donor": "Crypt3", "mouth": { "x": -4096, "z": 1252 }, "place": true }
  ]
}
```

- A row needs a `name` and a `donor` (a vanilla location with a dungeon generator). A row with no donor, a duplicate name or alias is dropped with a
  named warning; an unknown field is ignored; `version` stays 1.
- `alias`: the ZoneLocation name registered for the row (default `BD_<name>`); the location map can pin it by name. `mouth{x,z}` is where it should
  stand. `place: true` makes the engine put it there (pin, or install into a generated zone). `repointRadius` (default 64 m): how near the mouth a
  placeholder pin must stand to be taken over.
- `creatures[]`: `uo` is the class key (any text without `:` or `,`; the JSON name stays `uo`, the API calls it `Key`), `weight`, optional `fit` (a
  body-size factor). No creatures: the donor keeps its own monsters. `chests[]`: `level` 1 to 9 and `weight`; no chests: the donor keeps its own.
  `respawnMinMinutes` and `respawnMaxMinutes`: the spawner delay range.
- Optional fields of this module: `dresser`, `chestFiller` (the Id of a registered implementation; empty means the only one registered, else the
  built-in `plain` one), `pin` (a placeholder location name to re-point), `chestSpacing` (metres between extra chests, default 2.5), `chestPrefab`,
  and, for the built-in filler only, `chests[].items`: `[{ "item": "Coins", "min": 50, "max": 150, "chance": 1 }]`.
- `settings` (all optional): `resetHours` (table dungeons, 0 = no clock), `resetGameDungeons`, `gameResetHours` (the game's own), `skipUntouched`,
  `pauseInDesignMode`, `respawnMultiplier` (times the spawner delay), `extraChestScale` (times the chest counts, 0 = only the rooms' own chests),
  `maxResetsPerTick` (1 to 50). **Precedence:** a value another mod assigns to `DungeonApi.Settings` at runtime beats the file, and the file beats the
  default. The Studio tab and `bw_dungeon status` say which fields code holds.

## Reset rules

1. The clock is **world time** (`ZNet.GetTime`). A dedicated server's world time runs only while a player is connected, so "3 hours" means 3 hours with
   somebody online. `skiptime` and sleeping move it; a backlog is drained at `maxResetsPerTick` resets per look, most overdue first.
2. Two loops: an occupancy poll every 2 s (it also marks a dungeon **touched** when a player is first seen inside) and the reset look every
   `Tick Seconds`. A dungeon is a candidate when its clock is due, it was touched (unless `skipUntouched` is off), and nobody has been inside for
   `Empty Grace Seconds` real seconds.
3. "Inside" is the interior box widened by 8 m sideways and 40 m up and down, above y 2500 (an interior sits at ground + 5000). Every character, every
   peer's reference position and the local player count. A dungeon is never reset over a player, forced or not.
4. A plain admin reset also waits for the mouth to be clear (nobody in the surface zone) and for its kind to be on; `force` skips those two.
5. A reset builds the whole location again with the game's own spawn, checks the result, then removes the old interior's objects in groups of 64 a
   frame and retries survivors one by one. If the rebuilt rooms differ and something (a tombstone) was kept, the reset is **rolled back**: the new
   objects are removed and the old interior stays. Tombstones, player characters and anything a keep rule (`DungeonApi.AddKeepRule`) accepts stay.
6. The look does nothing while the Director's `ZoneRegenerator` is busy, while design mode is on and `pauseInDesignMode` is set, or after
   `bw_dungeon pause`. A zone whose dungeon is being reset or whose old objects have not all gone is protected from `bw_zonesreset` and from design
   regeneration; a regenerated zone drops its record, and the rebuilt interior is tagged and dressed again.
7. **`bw_zonesreset dungeons|crypts` is a different tool:** it rebuilds the zone (ground, biome, tombstones too). Use `bw_dungeon reset` for "reset the
   interior, keep the tombstones".

## Placement

Whether vanilla dungeons exist at all, and how many, is BetterLocations' decision (`keepDefaultLocations: ["@dungeons"]`, the area-scaled counts).
BetterDungeons reads it and reports it (`bw_dungeon report`); it never places random dungeons itself. Table rows get an instance in three ways: the
location map pins the alias by name; a placeholder pin near the mouth is **re-pointed** to the alias; or `place` pins it (ungenerated zone) or
**installs** it (a generated zone with no player piece, bed, ward, portal, tombstone or baked data). A protected zone, or a zone that already holds
another location, is refused with the reason. A reconcile runs at every load, after a game update that changes the location version, and after a table
reload, so it never duplicates. `Persist` writes the row into the world's `betterdungeons.json`; without it a pinned dungeon that is still ungenerated
is lost at the next load.

## The API (namespace `BetterWorlds.Dungeons`, main thread, writes only on the machine that runs the world)

- Registry, read only: `DungeonApi.All`, `Find(idOrPrefix)`, `At(zone)`, `Nearest(position, kind?)`; `DungeonInfo` has `Id` ("Despise" or
  `Crypt3@-512,140`), `Name`, `Kind` (Table, Game), `Location`, `Donor`, `Zone`, `Entrance`, `Interior`, `BuiltTicks`, `Resets`, `Touched`, `Seed`, `State`
  (Idle, Due, Occupied, Paused, Disabled, Resetting).
- Feed and settings: `SetTableProvider(Func<string?>)`, `ReloadTable()`, `Table` (rows, source, revision, warnings), `Settings`, `AddPlaceholderPin(name)`.
- Do: `Place(PlaceRequest)` (Pinned, Installing, Installed, AlreadyThere, Refused), `IsOccupied(d, out why)`, `Reset(d, ResetMode.Clock|Admin|Forced)`
  (verdicts Reset, NotDue, Occupied, Disabled, Nearby, Vetoed, Refused), `AddKeepRule(Func<ZDOID,int,bool>)`.
- Events (handlers must not throw): `Registered`, `Removed`, `Built` (with chest, spawner and creature counts), `ResetStarting` (`args.Cancel(reason)`
  vetoes a clock or admin reset; a forced one ignores it), `ResetCompleted`.
- Seams: `RegisterDresser(IDungeonDresser)` and `RegisterChestFiller(IChestFiller)`. **The seam rules:** the engine picks the creature by weight, applies
  `fit`, chooses the path agent for the final size, writes the spawn delay and its own keys, then calls `WriteKeys` for EVERY creature it makes, a
  reset's remakes included. `DressNow` is called once per live creature and only on the spawner path (a creature that woke before its keys); it may
  be a no-op on a headless server. **The engine never scales a creature's body:** `FinalScale` sizes the path agent only, the dresser does the visual
  scale. A chest filler returns lines (item, amount) or null (leave the game's loot); the engine splits stacks and handles overflow (`Slots`).
  The chest plan places the rooms' own chests first, then extra chests on floor spots; at Despise's tested seed about 22 of 32 planned chests fit, and
  the build and reset log lines say planned against placed.

## Console: `bw_dungeon` (admin; it runs where the world is, so an admin's client sends it to the server)

```
bw_dungeon list [table|game|near [x z]]     known dungeons, nearest first: state, clock, resets, touched
bw_dungeon status <id|nearest>              one dungeon: box, seed, donor, last seen inside, dressing counts
bw_dungeon reset <id|nearest|due> [force]   reset now (due = the clock's candidates, 3 at a time)
bw_dungeon clock <id|nearest> now|<hours>   set the last-built stamp: now restarts the clock, <hours> means "built that long ago"
bw_dungeon place <name> <donor> <x> <z> [persist]
bw_dungeon pause | resume | reload | report
```

`<id>` is a table name or `Crypt3@-512,140`; the start of one works when only one fits. "nearest" takes a place (`nearest <x> <z>`), else the local
player; a dedicated server's own console has no position. `report` lists every `@dungeons` member: kept or skipped, scaled quantity, instances,
placed, with an interior, and warns about a kept name with quantity 0 or no instance.

## The Studio's Dungeons tab (F7, tab order 85)

Header: module state, table source and revision, warnings, the join line, registry counts, clock state. A filterable list (state, clock, resets,
touched) with Status, Reset, Force, Clock now and Copy mouth buttons; a Place panel (name, donor, X, Z, "Use my position", Persist); planned against
placed chests per table row; the eight settings (Apply writes the file and keeps a `.bak`); the table's rows; the console answers. Scene gizmos ring
each mouth in its state's colour. Every button builds the same line `bw_dungeon` takes, so tab and console agree. On a remote admin client the
buttons send the line to the server and the answer comes to the console; the list and the settings are read-only there (the registry and the file are
on the server). A table from a provider has its settings block from that provider and is not written.

## The join rule

BetterDungeons is **not a worldgen module**: it is not in the worldgen hash and imposes nothing on a world with no table or a vanilla-only table (clock
and placement only). When the loaded table has dressing (any row with creatures or chests), the module calls
`WorldConfigStore.RequireModuleForJoin("BetterDungeons")` and the Director refuses a client that lacks the module, has it switched off, or runs
another version. The refusal names it ("Better Dungeons (BetterDungeons) <version> is missing (this world uses it)", or both versions on a mismatch).
It applies whatever `RequireMatchingClients` says. The requirement ends when the world unloads, and `ReleaseModuleForJoin` takes it back when a
reload leaves no dressing. Reason: a dressed spawner is owned by the nearest player, so a client without the module would make the donor's plain creature.

**Fallback log (0.11.2, `Patches/SpawnerPatches.cs`):** a dressed spawner that makes its donor's own creature says why, once per cause (a warning, so it reaches a release log):
`<dungeon>: a dressed spawner made its donor's own creature, because BetterDungeons is <inert (<reason>) | switched off in its config> on this machine (the spawner's owner, the player nearest it). Further ones are not logged.`,
`<dungeon>: a dressed spawner made its donor's own creature, because <its entries hold no creature | the entry it drew resolves to no creature the dresser knows> (entries "<...>"). Further ones for this dungeon are not logged.` and
`<dungeon>: a dressed spawner made its donor's own creature, because <key> resolves to the prefab "<prefab>", which this game does not have. Further ones for this prefab are not logged.`
`bw_dungeon` is a server-only command since 0.11.2: an admin's client sends it to the server and the answer comes back (`worlds-and-multiplayer.md`, "Console commands").

## Playbooks

- **Resets that run now, for a test.** `bw_dungeon list`, then `bw_dungeon clock nearest now` (or `clock <id> 4`), and wait `Tick Seconds` plus
  `Empty Grace Seconds`. A dungeon nobody entered is skipped (`skipUntouched`): enter it or turn the setting off. No reset happening? `status` says
  who is inside, how long ago; `list` says if the clock is paused or waiting (design mode, the Director busy).
- **A crypt at an exact spot in a world that is already explored.** Stand on free flat ground, `bw_dungeon place BritainGraveyard Crypt3 <x> <z> persist`.
  A protected zone is refused with the reason; nothing changes. Then `bw_dungeon status BritainGraveyard`.
- **A dungeon with creatures and chests of its own.** Add a row to `betterdungeons.json` (donor, alias, creatures, chests), save the file (the table
  reloads), or press Reload in the tab. With no dresser mod installed the built-in plain one treats the class key as a creature prefab name. Remember
  that the world then needs BetterDungeons on every client.
- **A player is refused with BetterDungeons named.** The table has dressing. Give the player the same BetterDungeons version, or remove every
  `creatures` and `chests` entry to make the world vanilla-only for joining.
- **"The dungeons I asked for are not in the world".** `bw_dungeon report` (kept or skipped? quantity 0? no instance?); the fix is in BetterLocations'
  `keepDefaultLocations`, not here.
- **Slow server after `skiptime`.** Many dungeons become due at once; they reset `maxResetsPerTick` at a time. Lower the number or let it drain.
- **Do not** hand-edit a world's saved objects, rename a row whose dungeon exists (its alias is unknown after the next load and the game drops the
  instance; the interior is then adopted as the game's own and resets without dressing), or use `bw_zonesreset` where `bw_dungeon reset` is meant.
