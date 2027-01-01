# Placement: Routes and Roads, Towns, Locations, Vegetation, Spawns and zone regeneration

This file covers the five placement modules and the zone regenerator that keeps them in step with the ground. Read it when you must write or
debug `roads.json`, `routes.json`, `towns.json`, `better_locations_config.json`, `locationmap.png`, `vegetation.json` or `better_spawns_config.json`,
seed boss altars into a new world, place locations from a picture, skip the game's default locations, bake a town from blueprints, build or import
roads, clear or re-grow a region, make a monster-free start area, or read a zone-regeneration report. Terrain, biome and water files are in `terrain.md` and `oceans-weather.md`; world folders, design mode and multiplayer are in
`worlds-and-multiplayer.md`; the web **Studio** pages and CLIs that write these files are in `studio.md` and `launcher-and-cli.md`. Nothing
here was run in a game: behaviour comes from the code and the Valheim 1.0.17 decompile.

## Common rules

The modules are BepInEx plugins (`BetterWorlds.Routes.dll`, `.Towns.dll`, `.Locations.dll`, `.Vegetation.dll`, `.Spawns.dll`). Each reads one
JSON file through the Director's per-world store and has one tab in the **F7 Studio** (**F7** opens it, `PageUp` / `PageDown` change tab, hold
`Left Alt` to lock the cursor for the "at crosshair" buttons). None defines a BepInEx config key. Console commands: `bw_pins` and `bw_zonesreset` (Locations) are server-only admin
commands: an admin's client sends them to the server and the answer comes back to that admin's console (0.11.2; before, they ran on the client and refused there); `bw_roads` (Routes) runs where
it is typed; `bw_twins` (the Director, Vegetation section) counts where it is typed and removes where the world is. Every command: `worlds-and-multiplayer.md`, "Console commands".

Files: the five JSON files live in the global templates and the world folder and are synced to clients; `routes_state.json` (auto-carve
progress) and `towns_state.json` (ids of baked pieces) exist in the world folder only and are not synced; `*.blueprint` and `*.vbuild` are
read from any folder on the building machine.

* Runtime files, not worldgen inputs: **Finish design** does not freeze them and the five modules never trigger design mode. Seeds and the
  placement filter act at world generation; Vegetation when a zone is generated or regenerated.
* Read order: world folder, then global templates (neither for a world reset to vanilla or a Better Continents world); saves go to the world
  folder while a world is loaded. A new world copies the templates once, on first load (Director key `[Worlds] AdoptTemplatesIntoNewWorlds`,
  default `true`), so **to influence a new world, place the file in `BepInEx/config/BetterWorlds/` before you create it**.
* A remote client uses only the server's copy and cannot write it; a remote admin edits only while design mode is on. A disk edit reloads live
  (`Loaded <file> (live edit)`); an unparseable file is refused (`<file> could not be read (<error>). Keeping the last good ...; the file was
  not touched.`). Studio tabs are editable only for single player, host, dedicated server or admin (else `Read-only: ...`).
* Every number is clamped and every list and string capped on load (limits are in the tables); the log says `<file>: N value(s) clamped into
  their allowed range, M entry/entries dropped ...`. A file inside the limits is unchanged.
* **Better Continents world** (legacy fallback): Locations seeding and filter, Vegetation scaling and flora zones, and zone regeneration are
  off (`Better Continents owns this world's generation; use BC's own zone tools or upgrade to v13`); Spawns is identity unless that world's
  folder holds its own `better_spawns_config.json`; cairn markers, the clear brush, carving and baking still work.
* Units: zone = Valheim's 64 m cell, index `floor((coordinate + 32) / 64)` per axis. "Metres above sea level" = game Y minus 30.

> **Not yet tested in game:** that the host pushes these five files to clients.

**Vector3 in JSON.** A point is `{"x": east, "y": game Y, "z": north}`. Also read: `{"X":..,"Y":..,"Z":..}`, `{"wx":..,"y":..,"wz":..}`,
`[x, y, z]`, `[x, z]` (y = 0). **An object with `x` and `y` but no `z` is read as the 2D point (x, 0, y).** `null` is (0,0,0); NaN and
Infinity read as 0.

## Routes and roads

There are **two files** for roads, and they work differently:

* **`roads.json`: roads built into world generation** (below). A worldgen file. Painted and kept clear of trees, rocks and bushes by the game's own vegetation
  placement on the server and every client, with nobody near, in a world of any size: zero ZDOs, zero save bytes.
* **`routes.json`: the on-load carve** (the rest of this section). A carve writes the road into the loaded ground of the machine that carves it (a host with a local
  player). A dedicated server never carves it. `MaxRoutes` is **1024** now.

A road drawn in the Studio goes to `roads.json` when design mode is on and to `routes.json` otherwise; the tab says which ("A road you draw here goes to ...").
Bridges are a local preview only; **a road has no bridge and no ford**. Float precision: positions are floats (8 mm at 100 km); distances are worked in double.

### `roads.json` (roads in world generation)

A **worldgen file**: frozen after **Finish design**, sent inline in the join profile, pushed to clients, and a canonical template that only a **new** world adopts (an existing
world, played or from Better Continents, never gets it from the templates, not even from **Adopt global templates**; put the file in the world's folder by hand). The Live Bridge and
the admin upload accept it. Roads and rivers do not rebuild the biome grid. A Better Continents legacy world ignores `roads.json`.

```json
{ "Format": 1, "PaintMapClears": false,
  "Roads": [
    { "Id": "uo.road-17", "Name": "Road to the harbour", "Group": "uo-road", "Style": 1, "Width": 4.0, "Enabled": true,
      "Clear": true, "ClearMargin": 1.5, "DryOnly": true, "Carve": false, "MaxGrade": 0.2,
      "Points": [-1200, -300, -900.5, -250.25, -400, -120, 150, 80] }
  ] }
```

* Limits: **8192 roads, 65,536 points a road, 1,000,000 points a file**; `Width` 1 to 40 (default 4), `ClearMargin` 0 to 16 (default 1.5), `MaxGrade` 0 to 2 (default 0.2); x, z within
  30,000 m or the world's total radius when that is larger; ids 64 characters. `PaintMapClears` is reserved and does nothing yet.
* `Style` (int): `0` dirt trail (paints dirt), `1` paved stone (default), `2` cobblestone (both paint "paved"), `3` cleared track (clears, no paint). Names are also read.
* The line is `Points` (a flat `[x, z, x, z, ...]`; every height snaps to the terrain) or `Waypoints` (`{x, y, z}`; y is absolute game Y, y <= 0 or missing snaps). When both are present
  `Waypoints` win. `PointA` and `PointB` are read as `StartPoint` and `EndPoint`. A road keeps `Group`, `ColorHex`, `AutoBridges` and the endpoint names so it can move between `roads.json`
  and `routes.json` unchanged.
* **Paint**: the road is painted (dirt or paved) on the generated ground. **`DryOnly` (default true)**: no paint on cells whose natural ground is not more than 0.2 m above the water, so a road
  has a gap at a river or lake and never builds a causeway of paint. There are no bridges or fords.
* **Clear** (default true): trees, rocks, bushes and pickables are kept off the road and `ClearMargin` past its edge when a zone is generated.
* **Carve** (default false): an earthwork written into the generated ground, a flat bed over the middle 60% of the width with a smoothstep shoulder; heights follow the terrain, limited
  by `MaxGrade`. Players' tools work around it. It is the riskiest part: **Rebuild roads** re-resolves the profile from the ground as it is now (after a sculpt or a mountain edit).
* Defaults used for Uncharted Odyssey's inter-town roads (a decision of 2026-10-18): paved, 4 m wide, 1.5 m margin, dry ground only. The 277 town streets are **not** imported (the bake
  layer paves them); `--streets` / `streets` imports them.
* The canonical text (`RoadNetWriter`): two-space indent, fixed member order, flat `Points` on one line to 0.01 m, widths to 3 decimals. The C# writer, the Python importers and the Studio
  write the same bytes.

**Trees already standing on a road** are removed only when you ask. F7 > Routes > **Trees already standing**: **Count them**, then **Remove**; or the console `bw_roads sweep` (a count),
then `bw_roads sweep confirm`. It works on a dedicated server console with nobody near. It protects objects inside a placed location, within 24 m of anything a player made, and interiors
(a tree a player planted that has grown looks wild). Design-mode zone regeneration clears them too, by regrowing the zone through the same clear seam.

**Console `bw_roads`** (admin; runs where the world is):

* `bw_roads status`: `Roads: <count and totals>; field ready` (or `resolving profile`), the carve profile note, the ground-paint lines, `roads.json is editable now` or `roads.json is frozen: <why>`.
* `bw_roads check [n]`: samples `n` (default 40) points along the enabled roads and asks the game whether the ground there is cleared (`Heightmap.IsCleared`) and vegetation stays off it.
  Unloaded terrain is counted and the answer is to walk or teleport there. It also counts water crossings (`a dry-only road has a gap at each: no bridge or ford is built`).
* `bw_roads sweep [confirm]`, `bw_roads rebuild`.
* `bw_roads import <uo|valtima|routes|roads> <file> [streets] [replace]`: merges (the same `Id` replaces) unless `replace`. The file kind is detected, and the command refuses with
  `Import: that file looks like '<kind>', not '<kind>'.` if it does not match. The path is on the machine that runs the world. Refused while `roads.json` is frozen
  (`roads.json is part of world generation and this world is frozen. Turn on design mode (F7 > Utilities), or unlock live worldgen edits there for this session.`).

**CLI** `python3 -B -I tools/route-builder/route_cli.py`: `info`, `check` (`--world-radius`, `--edge-size`), `import-uo file [--streets] [--width 4] [--margin 1.5] [--style 0..3] [--wet-too]
[-o OUT | --config DIR] [--force] [--merge ROADS_JSON]` (UO's `valtima-routes.json`), `import-valtima-roads file` (VALtima's dock roads, approximate), `from-routes file` (a
`routes.json` becomes carved, kept-clear roads), `merge a b`. The Studio's Import modal reads a game, UO or VALtima file; its **+ town streets** switch is off by default, and
Export writes the canonical `roads.json`. The Studio page is `tools/route-builder/route_builder.html`; a sample is `roads_sample.json`.

**Tarn clear mask `clearmask.clear`.** A binary worldgen file (ASCII `TARNCLR1`, int32 n, float32 extent, then n x n bits, row 0 the north edge) in which a set bit keeps vegetation off
that square of ground; n 1 to 16384, 2 MB at 4096 px. BetterRoutes reads it; a world with none is untouched. A bad file is reported and ignored. A new world adopts it from the templates
byte for byte; an admin may upload it (64 MiB cap). It has no Live Bridge entry.

> **Not yet tested in game:** roads in world generation (paint, clearing, carve, the sweep), the importers on real zones, the clear mask. The paint and clearing maths is proven equal to
> VALtima's own compiler offline (17,968 dirt cells identical on UO's real file), and the C# and Python importers write the same bytes.

### `routes.json` (the on-load carve)

A **carve** writes the road into the terrain data of every zone loaded on the machine that carves (ground height and
paint, like hoe work) and clears or re-seats natural trees and rocks.

| Key | Type, default | Clamp on load |
|---|---|---|
| `AutoCarveOnLoad` | bool, `false` (host / single player carves each enabled route as its chunks load) | - |
| `Routes` | list, `[]` | at most 1024 |

Route object:

| Key | Type, default | Clamp on load |
|---|---|---|
| `Id` | string, random 8 hex (keys the auto-carve progress) | <= 64; empty or duplicate (any case) gets a new id |
| `Name` | string, `Imperial Highway` | <= 128 |
| `Style` | int enum, `1` (ground paint) | `0` DirtTrail, `1` PavedStone, `2` Cobblestone, `3` ClearedTrack; undefined becomes `1`; names also read |
| `Width` | metres, `4.0` | NaN or <= 0.5 becomes 4; then 1 to 40 |
| `MaxGrade` | rise / run, `0.2` | 0 to 2; < 0.001 disables smoothing |
| `AutoBridges` | bool, `true` (reserved, does nothing) | - |
| `Enabled` | bool, `true` | - |
| `ColorHex` | string, `#fbbf24` (stored only) | <= 16 |
| `StartPointName`, `EndPointName` | string, `Origin POI`, `Destination POI` | <= 128 |
| `StartPoint`, `EndPoint` | Vector3, (0,0,0) (also `PointA`, `PointB`) | x, z +-30000, or +-the world's total radius when that is larger; y -1000 to 4000 |
| `Waypoints` | list of Vector3, `[]` | at most 8192; non-finite x or z dropped; x, z +-30000, or +-the world's total radius when that is larger; y -1000 to 4000 |

A full example is in the first routes playbook below.

### How a carve works

* A waypoint with `y > 0.0001` is an explicit game Y; anything else (0, negative, missing, NaN) **snaps** to the terrain at x, z, so a road of
  snapping waypoints follows the ground. The profile is limited to `MaxGrade` and the ground cut or filled to it. Endpoints replace the
  waypoints only when there are fewer than 2 waypoints and both endpoints are away from (0,0).
* Ground: within half the width (min 0.5 m) of the line, the middle 60 % is the flat bed and the rest fades out; heights come from the natural
  base height, so repeating a carve gives the same ground. Paint: dirt = red channel; paved and cobblestone = blue (one texture); cleared
  track = paint cleared plus vegetation mask 0 (effect on Ashlands and Mistlands unverified).
* Objects: natural trees, logs, rocks and wild pickables within half the width + 0.5 m are destroyed; up to 3 m further out they are moved to
  the new ground. Never touched: player pieces, anything with a creator, creatures, item drops, location contents, warded land, player-base
  areas, baked town pieces. A tree grown from a sapling planted before the Director's planter mark existed looks wild and is removed.
* Only zones **loaded on this machine** are carved; the rest are reported (`... route chunk(s) are not loaded here`) for a later carve.
* Auto-carve runs every 3 s on the host / single player when `AutoCarveOnLoad` is true, a local player exists and an enabled route has >= 2
  waypoints; failed chunks retry after 60 s. The zones near a road are looked up in a set built once per route signature (about 4 ms once for a 100 km road, instead of about 120 ms every 3 s).
  **A dedicated server has no local player and never auto-carves**, nor does a remote client.
  Progress is in `routes_state.json`: `Sig` hashes style, width, grade and waypoints, so any change re-carves (limits 1024 routes, 250 000 zones
  each; a damaged file is ignored). Zone regeneration fires `ZoneRegenerator.ZonesReset` and Routes carves those zones again.
* **Auto-connect A to B** (Studio) is a grid A* over the generator's heights that avoids water (below 30.6 m game Y) and steep ground. The search square is kept inside +-the world's total radius and always contains both
  ends; it has 110 cells a side up to 40 km across, and up to 200 cells a side (cells of about 364 m) for longer roads. When cells reach 250 m the result adds `Cells this large can miss small lakes and cliffs: for a long road,
  build it as several shorter routes (about 18 km or less keeps the cells under 250 m).` It returns
  waypoints with `y = 0` and a note: `Followed the terrain over N grid cells (C m cells), W waypoints. Heights snap to the terrain when
  carved.`, `No path found inside the search area: used a straight line.` or `No world generator: used a straight line.`
* **Bridges are preview only** (local boxes, no collider, not networked, not saved). Real bridges do not exist, and nothing calls
  `IRouteDirector.IsOnRoad`.
* F7 Studio tab **Routes**: presets (**Royal Gold** paved 6.0 m, **Earth Dirt** dirt 4.5, **Forest Trail** cleared 3.0, **Mountain Pass**
  cobblestone 3.5, **Warpath** paved 8.0), **Width** 2 to 12 m, **Max grade** 0 to 60 %, **Carve and smooth this road into the terrain**, the
  **Auto-carve** toggle, **Save routes now**. Studio page `tools/route-builder/route_builder.html`, CLI `route_cli.py`.

> **Not yet tested in game:** carving, object clearing and paint on real zones.

### Gotchas (Routes)

| Message / symptom | Cause and fix |
|---|---|
| `Read-only: these settings come from the host's world.` / `Read-only: only the host / an admin can carve or edit routes.` | Remote client or not admin |
| `The route needs at least two waypoints (or Point A and Point B).` / `Set point A and point B first.` | Add nodes or endpoints (not (0,0,0)) |
| `None of the route's chunks are loaded on this machine (N missing). Walk along the route and carve again.` | Go near the road |
| `Carved N chunk(s); ... K chunk(s) could not be edited (no terrain compiler or no permission) and will be retried.` | Zone still loading; carve again |
| `{"x":100,"y":50}` lands at z = 50 | No `z`: read as 2D. Always write x, y, z |

## Towns

Builds a settlement from blueprints, optionally levels the ground and clears scenery, records the town in `towns.json`, spawns guards or a
hostile garrison, turns a cleared stronghold into a monster-free town, and can register it in TerroritySmellatory.

### `towns.json`

`{"towns": [ ... ]}` (key `towns`, lower case; at most 128 towns).

| Key | Type, default | Clamp on load |
|---|---|---|
| `Name` (`TownName` read, never written) | string, `Frontier Town` (record key) | required, unique (any case), <= 64 |
| `Center` | Vector3, (0,0,0) (`y = 0` = terrain height) | x, z +-102000 (non-finite drops the record); y -1000 to 4000 |
| `Radius` | metres, `60` | 10 to 2000 |
| `SpawnNPCs` | bool, `true` | - |
| `IsHostileStronghold` | bool, `false` | - |
| `IsLiberated` | bool, `false` (**must be true to block hostile spawns**) | - |
| `StrongholdFaction` | string, `Greydwarf` (`Greydwarf`, `Fuling`, `Draugr`; `Bandit` = Fuling) | <= 32; null becomes `Greydwarf` |
| `GarrisonSpawned`, `GuardsSpawned` | bool, `false` | - |
| `SmellatoryTerritory` | bool, `false` (register / update a Smellatory territory, also at liberation) | - |
| `SmellatorySanctuary`, `SmellatoryIndestructible` | bool, `true`, `true` | - |

A Studio export may carry a `Buildings` list; it is ignored.

```json
{ "towns": [ { "Name": "Hearthstead", "Center": {"x": 1200, "y": 0, "z": -800}, "Radius": 60, "SpawnNPCs": true, "IsLiberated": true } ] }
```

`towns_state.json`: `{"Baked": {"<town>": ["<userId>:<id>", ...]}}`, the ZDO ids of each bake's pieces (flushed every 300, so an interrupted
bake can still be replaced); limits 256 towns, 20 000 ids each. Baked pieces carry the ZDO string `bw_town` = town name; garrison creatures
carry `bw_garrison`.

### Blueprint formats

* `.blueprint` (PlanBuild / Infinity Hammer): after `#Pieces`, one piece per line
  `name;category;x;y;z;qx;qy;qz;qw;info;scaleX;scaleY;scaleZ;data`, positions relative to the blueprint centre. At least 9 fields; scale only
  with >= 13 fields and all three > 0; `info`, `data` ignored. Another `#` section (`#Terrain`, `#SnapPoints`) ends the list.
* `.vbuild` (BuildShare): whitespace separated, **rotation first, position last**. 6 fields = `name qy qw x y z` (yaw only); 8 or more =
  `name qx qy qz qw x y z`. Lines with 1 to 5 or exactly 7 fields are skipped silently, as are `#` lines; scale is not read.
* Both: pieces with a non-numeric field are skipped, pieces over 150 m from the median height dropped as strays; at most 8000 pieces per
  blueprint; no usable piece = "unreadable". A missing prefab is skipped and listed (`N piece type(s) do not exist in this game and were
  skipped: ...`).

Examples, each a floor piece at the centre: `wood_floor;;0;0;0;0;0;0;1;;1;1;1;` (blueprint) and `wood_floor 0 1 0 0 0` (vbuild).

### Bake, level, people

* Needs a marked centre (|x| + |z| >= 0.5, within 10 000 m of the origin) and a blueprint selection. A remote builder must stand within 150 m.
  An existing bake of the same name needs **Replace the previous bake ...** and is removed only after the blueprints, plan and limits pass.
* The layout is fixed by the game: a 6 m street east-west and two rows of lots, the north row turned 180 degrees (a blueprint's front is
  assumed to face +Z, unverified). A lot whose far corner exceeds 1.05 x radius is dropped with its blueprint; each blueprint is used once; at
  most 12 000 pieces per plan.
* Levelling (default on) flattens each lot to the median of 5 ground samples with a 4 m shoulder, absolute from the natural height (a rebake
  gives the same ground); unloaded footprint zones are reported (`... NOT loaded, so buildings there may float or sink.`). Clearing (default
  on) destroys natural trees, rocks and pickables in the footprints; the never-touched list is the same as for roads.
* Pieces are networked objects with **no creator mark**; zone regeneration keeps them through `bw_town`.
* Friendly town with `SpawnNPCs`: 2 tamed `Dverger` at 0.7 x radius, once, no merchants. Stronghold: 4 garrison creatures at 0.4 x radius,
  once (Greydwarf `Greydwarf_Elite`, Fuling / Bandit `Goblin`, Draugr `Draugr_Elite`).
* Host / server every 15 s: a stronghold with `GarrisonSpawned` whose tagged garrison creatures are all gone is liberated (`IsLiberated`,
  guards spawned if `SpawnNPCs`, Smellatory updated, `<town> liberated`). The check scans the whole world's objects however long that takes (up to 10 minutes of frames) and never liberates on an
  unfinished scan, which matters in a large world. **Liberate now** does it by hand. A liberated town blocks spawn points
  of hostile creatures (any boss, or a faction other than Players, AnimalsVeg, PlayerSpawned, TrainingDummy) in its radius; monsters already
  inside stay. Every client needs the same file.
* Smellatory bridge (needs `wubarrk.terroritysmellatory` on the server / host): adds or updates one circular territory
  (`createdBy: "BetterTowns"`) in `BepInEx/config/TerroritySmellatory/worlds/<world>.json` (unknown keys kept, backup `<file>.bw-backup-...`
  first, unparseable file never replaced), then runs the console command `terr_reload` (needs admin; if refused, run it yourself, or
  Smellatory's old list overwrites the change on its next save).
* F7 Studio tab **Towns**: **Town Name**, **Radius** 30 to 160 m, **Mark area at player / at crosshair**, blueprint folder (default
  `BepInEx/config/BetterWorlds/blueprints`; **Scan**, <= 500 files), **Fit and build town**, per town **Liberate now**, **Spawn people**, **Remove
  baked pieces**, **Remove record** (buildings stay). Studio page `tools/blueprint-fitter/town_builder.html`, CLI `town_cli.py`.

> **Not yet tested in game:** baking, levelling, clearing, support of baked pieces, guard and garrison spawning.

### Gotchas (Towns)

| Message / symptom | Cause and fix |
|---|---|
| `Mark the town area first (Mark Area at Player / Crosshair). Nothing was built.` / `That spot is outside the world (radius <R> m).` | No centre (or at the origin), or farther from the origin than the world's `WorldRadius` (10 000 m in a vanilla world) |
| `Select at least one blueprint first.` / `None of the selected blueprint files could be read: <files>` | Nothing selected / wrong format or no pieces |
| `On a server you must stand within 150 m of the town site while it is built (pieces created far from you are not sent to the server).` | Remote builder |
| `'<name>' was already baked (N pieces). Turn on 'Replace the previous bake' or pick another name.` | Name already baked |
| `No building fits inside that radius. Raise the radius or pick smaller blueprints.` / `The plan has N pieces (limit 12000). Select fewer blueprints.` | Radius or size |
| `The garrison prefab '<prefab>' does not exist in this game, so NOBODY was spawned at '<town>'.` | Prefab missing |
| `Smellatory territory NOT registered: TerroritySmellatory is not installed.` / `...is a remote client.` / `...cannot be parsed (...). It was left untouched - fix or delete it, then try again.` | Mod absent, remote client, broken file |
| A hand-written town does not stop monsters | `IsLiberated` defaults to `false` |

## Locations

Independent features of `better_locations_config.json` and the map files: forced **location seeding**, **location pins from a picture** (`locationmap.png`), **skipping the
game's default locations**, an opt-in **placement filter** (all of these act only while a world's locations are generated, or on request with `bw_pins apply`), and **cairn
markers** (local minimap pins).

### `better_locations_config.json`

| Key | Type, default | Clamp on load |
|---|---|---|
| `configVersion` | int, absent = 0; written `2` (`>= 2` honours the filter; lower forces it **off**) | - |
| `enableStabilityFilter` | bool, `false` | - |
| `maxFootprintSlopeDelta` | metres, `16` | 4 to 40 |
| `enableWaterClearanceFilter` | bool, `true` | - |
| `waterClearanceMargin` | metres, `1.5` (at most the location's minimum altitude) | 0 to 10 |
| `enableMountainSafety` | bool, `true` | - |
| `maxMountainLocationAltitude` | metres above sea level, `3500` | **500** to 10000 |
| `enableCairnWaymarking` | bool, `true` | - |
| `cairnWaymarkers` | list, `[]` | at most 2048 |
| `enableCustomLocationSeeding` | bool, `true` | - |
| `customLocations` | list, `[]` | at most 1024 |
| `quantityScale` | `"area"` (default), `"vanilla"`, or a number | a number is clamped to 0.1 to 100; text that is not `"area"`, `"vanilla"` or a number falls back to `"area"` with a warning |
| `skipDefaultLocations` | bool, absent = `heightmap.cfg`'s `Skip Default Locations`, else `false` | - |
| `keepDefaultLocations` | list of names, wildcards and `@groups`, `[]` | see below |
| `defaultLocationQuantities` | object `{ "<name>": count }`, `{}` | see below |

Waymarker: `name` (<= 128), `x`, `y`, `z` (x, z +-102000, the largest world a `world.json` can ask for; y -1000 to 5000; `y` 0 = terrain height); `hasBeaconLight` and `createdUtcTicks` are stored
and unused. Seed:

| Key | Type, default | Clamp on load |
|---|---|---|
| `prefabName` | string, `""` | required, <= 128 |
| `name` | string, `""` | <= 128 |
| `category` | string, `dungeon` | <= 32 |
| `x`, `z` | metres, `0` | +-102000; farther from the origin than the world's `WorldRadius` is skipped at generation |
| `y` | game Y, `0` (`0` = terrain height) | -1000 to 5000 |
| `rotation` | degrees, `0` (**stored, not applied**) | -360 to 360 |
| `forcePlacement` | bool, `true` (`true` registers whatever biome and altitude say; `false` must satisfy the location's biome mask and altitude window) | - |

A full example is in the first playbook below.

### Location counts in a big world (`quantityScale`)

Vanilla places a fixed number of each location in a 20 km-wide disc, so a world with a radius of 100 km would hold almost none. `quantityScale` multiplies the count of **ordinary**
locations when a world's locations are generated (a new world, or the vanilla `genloc` command); it never touches a finished world.

| `quantityScale` | Factor applied to ordinary locations |
|---|---|
| `"area"` (default) | the layout ratio squared, at most 100: `(WorldRadius / 10000)^2` for `Layout` `"scaled"`; `1` when `Layout` is `"vanilla"` or Expand World Size lays the world out, so those worlds keep the game's counts. A world smaller than vanilla gets a factor below 1 (a 5000 m radius: 0.25) |
| `"vanilla"` | 1: the game's own counts |
| a number | exactly that, from 0.1 to 100 (a number as text works too) |

- **Ordinary** means: enabled, a count above 0, and not unique, not prioritised (every boss altar is), not placed from the centre outward (the start temple), and not one of
  `Eikthyrnir`, `GDKing`, `Bonemass`, `Dragonqueen`, `GoblinKing`, `FaderLocation`, `Mistlands_DvergrBossEntrance1`, `StartTemple`, `Vendor_BlackForest`, `Hildir_camp`, `BogWitch_Camp`.
  Those keep the game's counts.
- A scaled count is rounded, at least 1 and at most 1,000,000. The generator's placement attempts (12,000 per location, 60,000 for a prioritised one) are multiplied by the same factor,
  up to 20,000,000, through a transpiler on the generator's state machine; if that method does not have the expected shape after a game update, the attempts stay the game's own and the log says so.
- **Off while Expand World Data is installed**: it sets the counts for the world's size itself. The log says
  `quantityScale is off: Expand World Data is installed and sets the location counts for the world's size itself.`
- Seeds count toward the scaled count of their location.
- The game's counts are put back when the world ends, so a second world in the same session is never scaled twice.
- Log line: `[BetterLocations] quantityScale "<setting>": N ordinary location(s) x<factor> (<before> to <after> in all), K prioritised / unique / boss location(s) keep the game's counts. World radius <R> m, layout x<ratio>. ...`
- Invalid value: `[BetterLocations] better_locations_config.json: quantityScale must be "area", "vanilla" or a number from 0.1 to 100; using "area".`

### Location pins from a picture (`locationmap.png`)

`locationmap.png` + `locationmap.txt` place locations **exactly**, ignoring counts, biome and altitude. They are worldgen files that are frozen with the world and **server-only: never
sent to players**. They are placed when a world's locations are generated (a new world, or `genloc`); a changed map does nothing by itself (the log says
`... changed: the pins already in this world stay as they are. Run bw_pins apply ...`).

* **The picture**: square, any size up to `[Maps] Max Map Size` (4096, 8192 or 16384), RGB, RGBA, palette or grey. Black or transparent is background. **One block of one colour per pin.**
  The pin sits at the pixel nearest the middle of its block. Placement: pixel / (size - 1) across the heightmap's square (`Location Pin Grid = Exact`, the default; a map written by a Better
  Continents **export** uses `Corner`: pixel / size). Pixel (0, 0) is the north-west corner. A 16251 px map over 130 km is an 8 m grid.
* **The legend** `locationmap.txt`: one `Name: r,g,b` or `Name: RRGGBB` per line; `#` starts a note; the name is the text before the **last** colon; a repeated name keeps its last colour; a bad
  line is skipped and logged. No legend file means the built-in table of the game's own locations. Several legend names with the **same colour** share its pins by a fixed seeded draw.
* A pin is skipped and said in the log when its zone already holds a location, it lies outside the world, or its name is no enabled location. `Override Start Position` (a `heightmap.cfg` key) is placed first.
  One vanilla crypt in a town (for example Britain's graveyard) is just a legend line `Crypt3: r,g,b` and a block, and it is placed even when everything else is skipped.
* **`bw_pins`** (admin; runs on the server): `bw_pins status | list | apply [force]`.
    * `status` says what the last pass did and the skip summary; `list` groups the placed pins by prefab with their positions (when 3 or fewer).
    * `apply` puts a changed map into zones **nobody has generated** (a pin moved by an earlier edit is moved; pins the map no longer has are taken back). It says
      `This world's locations have not been generated yet: the location map is used when they are.` before generation. The Locations tab has the same **Apply** button.
    * `apply force` also resets the generated zones the pins fall in through the zone regenerator (protected zones are skipped and reported; a zone loaded around a player may need a second reset to show the pin):
      `bw_pins apply force: N pin(s) registered in the reset zones, M in zones the reset skipped (players' builds protect them; see the zone reset report).`
* `locations_cli.py pins [png] [legend] [--grid exact|corner] [--list] [--json FILE]` checks a map before the game does: the pins, legend problems, two pins in one 64 m zone, pins outside the world.

### Skipping the default locations

`skipDefaultLocations` (the file's key, else `heightmap.cfg`'s `Skip Default Locations`) sets the count of every enabled location to 0 **after** the start, the pins and the seeds are placed.
`StartTemple` is never skipped.

* `keepDefaultLocations`: names (ordinal, ignoring case), wildcards (`prefix*`, `*suffix`, `*part*`) and groups. `@crypts` = `Crypt2`, `Crypt3`, `Crypt4`, `SunkenCrypt4`, `HalfBurried_ForestCrypt`.
  `@dungeons` = the crypts plus `TrollCave02`, `MountainCave02`, `BearCave`, `Mistlands_DvergrTownEntrance1`, `Mistlands_DvergrTownEntrance2`, `TheHole01`, `MorkBorg`, `MorgenHole1`, `MorgenHole2`, `MorgenHole3`.
  Boss rooms are **not** in `@dungeons`; name them to keep them. A kept location keeps the game's count times the area rule (`quantityScale`), or the count in `defaultLocationQuantities` (which wins over `quantityScale`).
* Log: `skipDefaultLocations: N location(s) skipped (M placements), K kept: Name xN, ...`. A name that matches nothing: `keepDefaultLocations: '<token>' matches no enabled location in this game.` An unknown group: `keepDefaultLocations: '<t>' is not a group (known: @crypts, @dungeons); ignored.`
* `locations_cli.py defaults [--skip on|off|inherit] [--keep LIST] [--count NAME=N] [--clear-counts]` edits these keys (they act on new worlds only).
* **`bw_zonesreset dungeons | crypts | <name, wildcard or @group> [all]`** (admin): resets the zones of those locations, the dungeon interior with them, through the zone regenerator. Without `all` only locations that have been placed (their zone is generated); with `all` every
  registered location of that name, including ones not placed yet. `Zone reset #N requested for M zone(s) of <what>; the report is in the log when it completes.` The Locations tab has the same buttons. There is **no timer**: resets on a clock belong to the
  BetterDungeons module (`dungeons.md`; not yet tested in game).

> **Not yet tested in game:** the location map, `bw_pins apply [force]`, `skipDefaultLocations` and `bw_zonesreset`.

### Seeding

* Runs on the host right after vanilla's `ClearNonPlacedLocations`, i.e. in a **brand-new world** or after the vanilla `genloc` console command
  (effect on a finished world unverified). It never changes a finished world and never runs on a remote client.
* Per seed: resolve the name against the game's location list; skip a disabled location or quantity 0, a position beyond the world's `WorldRadius`, a zone that
  already holds a location (**one per 64 m zone**) or is already generated, or a world that already has the full `quantity`; else call the
  game's `RegisterLocation`. **Seeds count toward `quantity`**; vanilla places the rest at random, and no further copy of a **unique**
  location once one is registered.
* Valid names are the live location list (the tab marks each seed `[ok]`, `[UNKNOWN NAME]` or `[?]`; the 1.0.15 game data has about 197, the
  bosses below plus `StartTemple`, `Crypt2`, `TrollCave02`, `WoodFarm1`, `Runestone_*` and so on; current list unverified).
* Aliases (1.1.0 and guessed names, accepted with a warning): `Moder`, `DragonQueen` -> `Dragonqueen`; `SeekerQueen` ->
  `Mistlands_DvergrBossEntrance1`; `Crypt1` -> `Crypt2`; `CharredRuins` -> `CharredFortress`; `WoodFarm` -> `WoodFarm1`; `GoblinCamp` ->
  `GoblinCamp2`; `MistlandsDvergrTown` -> `Mistlands_DvergrTownEntrance1`; `Haldor` -> `Vendor_BlackForest`; `Eikthyr` -> `Eikthyrnir`;
  `Yagluth` -> `GoblinKing`; `TheElder` -> `GDKing`.

Boss rules from the 1.0.15 game data (the mod reads live values; use these to pick coordinates). The web Studio's Send to Game runs the same check and warns when a design gives an altar nowhere to go:

| Seed name | Boss | Biome | quantity | Altitude (game Y - 30) | Terrain delta |
|---|---|---|---|---|---|
| `Eikthyrnir` | Eikthyr | Meadows | 3 | 1 to 1000 | 0 to 3 |
| `GDKing` | The Elder | Black Forest | 4 | 1 to 1000 | 0 to 5 |
| `Bonemass` | Bonemass | Swamp | 5 | 0 to 2 | 0 to 4 |
| `Dragonqueen` | Moder | Mountain | 3 | 150 to 500 | 0 to 4 |
| `GoblinKing` | Yagluth | Plains | 4 | 1 to 1000 | 0 to 4 |
| `FaderLocation` | Fader | Ashlands | 3 | 1 to 300 | 0 to 40 |
| `Mistlands_DvergrBossEntrance1` | The Queen | Mistlands | 5 | 1 to 20 | 0 to 40 |
| `Vendor_BlackForest` | Haldor | Black Forest | 10, unique | 1 to 1000 | 0 to 2 |
| `Hildir_camp` | Hildir's camp | Meadows | 10, unique | 1 to 1000 | 0 to 2 |

### Placement filter, cairn markers, tab

* The filter acts only while a new world's locations are generated, never for saved worlds, the mod's own seeds or Better Continents worlds.
  It is **forced off** for files without `configVersion >= 2` (log: `This config file is from BetterWorlds 1.1.0 (no configVersion) and says
  enableStabilityFilter=true. In 1.1.0 that was the default, not a choice, so it is IGNORED: the placement filter stays off. ...`).
* It skips bosses and uniques (unique, prioritised or centre-first locations, the game's own quantity <= 12 (not the count `quantityScale` made of it), snap-to-water, minimum altitude below 1 m,
  `StartTemple`, names containing `shipwreck`, `sunken`, `leviathan`, `frozenship`, `harbour`, `harbor`). Others are rejected when their five
  height samples differ by more than `maxFootprintSlopeDelta`, the lowest is below water + min(`waterClearanceMargin`, minimum altitude), or
  the altitude exceeds `maxMountainLocationAltitude`; a rejected candidate is lost for good, so fewer of those locations exist.
* A cairn marker is a **local minimap pin** per machine (`Cairn marker: <name>`), not a world object; clients should show the host's markers
  because the file is synced (not yet tested in game).
* F7 Studio tab **Locations**: seed list with **Remove** (**there is no button to add a seed**; edit the file or use the Studio page), filter
  sliders (**Max altitude** 100 to 1000 m loads clamped to >= 500), marker buttons, **Save locations config now**, the regeneration panel.
  Studio page `tools/location-studio/locations_studio.html`, CLI `locations_cli.py`.

### Keep-out (always on, new worlds only)

This acts on the game's own random placement, not on seeds or pins, and only while a NEW world's locations are generated (never on a saved world). It is not
a setting. The Director patches `WorldGenerator.GetTerrainDelta`, which in the game is called only by the location generator: a turned-away candidate counts as a
terrain-delta error and the game tries another point, so the location count is kept (a location that was already short may end a few shorter).

- A candidate whose footprint (the location's exterior radius) touches a lake's water (the lake's flooded shape, made on first need; a conservative box-and-level
  rule if the shape cannot be made), a river or stream channel (half width + 3 m), or a road (half width + its clear margin, for a road with `Clear`; the `roads.json`
  waypoint line) is turned away. Sources register through the Director seam `ILocationKeepOutSource` (BetterLakes: `lakes`, `rivers`; BetterRoutes: `roads`).
- Otherwise the game's own terrain delta stands, bit for bit. **A world without BetterWorlds lakes, rivers or roads places its locations exactly as the game does**
  (verified on a dedicated server: same seed, same 12,250 locations with and without the patch).
- There is no cliff check: the slope test is the game's own (10 random heights). A 0.11.0 candidate that also re-measured slopes was dropped before release because
  it cost slope-loving locations (troll caves, Mistlands holes) on big worlds; the Studio's painted coasts slope instead (see `studio.md`, Coast width).
- Design mode's check of placed locations (`InvalidLocations`) keeps the game's own rule.

Log, once per new world, just before the game's `Loading: Done.`:
`[BetterWorlds] Location keep-out: <N> candidate(s) moved off lakes <a>, rivers <b>, roads <c>`, then
`[BetterWorlds] Location keep-out by location: <name> moved <n>, ...; first off lakes (x, z) lake '<id>' (flooded shape); first off roads (x, z) road '<id>'`.
A world where nothing was in force logs nothing.

### Location exclusion mask (`no_spawns_mask.png`, 0.11.2)

Better Continents 10's "Location Exclusion Mask": a grey picture (any PNG, read by its brightness; `nospawns.png` is accepted when `no_spawns_mask.png` is not
there) over the world's map square, like `heightmap.png`. **No location is placed where the mask is above 0.01** (sampled at the location's centre, bilinear, as Better
Continents does). No legend. Host only (a server-only, worldgen file: a template, frozen with the world, never sent to clients). Only for worlds created by 0.11.2 or later
(`maps_worldgen.json` `BcMaps`); an older world ignores the file and says so in the log.

- It acts like the keep-out above: a masked candidate of the game's generator is turned away (counted under `mask` in the keep-out line) and the game tries another point,
  so the location's count is kept and the game's random numbers are untouched.
- A `RegisterLocation` guard (Better Continents' own) refuses any other registration at a masked point **while the generation runs** (another mod's placement).
  Exempt: `StartTemple`, and the explicit placements: the location map's pins, the start position override and BetterLocations' seeds. It never acts on a saved world as it
  loads, nor on a console placement afterwards (Better Continents' guard did both). The start temple is exempt from the keep-out as well.
- A changed mask (design mode, or the live-edit unlock) applies to locations placed from then on (`bw_pins apply`, `genloc`); placed ones stay.

Log: `[BcMaps] no_spawns_mask.png <size>: no location where the mask is above 0.01 (white); the start temple and the location map's pins are exempt (world config).`; a refusal:
`[Locations] no_spawns_mask.png: <name> at (x, z) was not registered: the mask keeps locations out there (<n> so far).` (the first five). Status: Utilities tab
(`Location exclusion mask: ...`) and the Locations tab (`Exclusion mask: ...`).

### Location counts and map pins (`bw_pins locs | bosses | show | hide`, 0.11.2)

Better Continents' `bc locs/bosses/show/hide`, on the location map's command:
- `bw_pins locs`: `Placed <n> <Name> locations` for every location the world holds, a total, then `WARNING: No <boss> generated` for each of StartTemple, Eikthyrnir, GDKing,
  GoblinKing, Bonemass, Dragonqueen, Vendor_BlackForest, Mistlands_DvergrBossEntrance1 the world lacks.
- `bw_pins bosses`: a map pin on each of those. `bw_pins show [names]`: a pin `<Name> <i>` on every location whose name starts with one of the words (any case; no word = every
  location). `bw_pins hide [names]`: removes those pins (the matching ones, or all); the player's own pins stay.
- The pins are local and not saved (as the cairn markers), and they need the locations and a map on one machine: single player or the host's own game. A dedicated server has
  no map: an admin's client sends `bw_pins` to the server (it is a server-only command), `locs` answers back to the admin's console, and `bosses` / `show` / `hide` answer
  `The location pins go on this machine's map: run it in single player or in the host's own game (a dedicated server has no map).`

### Gotchas (Locations)

| Log line / symptom | Cause and fix |
|---|---|
| No `Location keep-out` line on a new world with lakes or roads | The world has none in force, or the Director patch did not apply (`Director patch LocationTerrainDeltaPatch could not be applied`) |
| `[BetterLocations] <name> placed 0 of <quantity>. Biome <b>, area <a>, distance from the centre <min>..<max> m (world radius <R> m), altitude <lo>..<hi>[, forest ...]. The game's refusals: errorBiomeArea N, errorLocationInZone N, ... (0: ...)` (0.11.2, `Locations/Core/PlacementReport.cs:79`) | the game placed none of a location it should place: the largest refusal count names the cause (no ground of its biome or biome area, its distance window, altitude, an occupied zone, the mask or keep-out). Paint or seed it (`forcePlacement`), widen the biome, or check the window |
| `[BetterLocations] N location(s) start at or past the world radius (R m) with <scaling>, so none can be placed on land: ...` / `... have a distance window that reaches past the world radius ...; the part past it is the edge ocean: ...` (`PlacementReport.cs:151-153`) | distance windows (times the layout ratio, unless Expand World Data sets them) that the world's size cannot hold: a small world, or the vanilla layout on a big one |
| A location under a lake or on a road in a world made before 0.11.0's keep-out | Saved worlds keep their locations; regenerate the zone or make a new world |
| `no_spawns_mask.png NOT USED: this world was made before BetterWorlds 0.11.2, ...` | The world's rules have `BcMaps` false; the mask applies to new worlds |
| Locations under a mask painted after they were placed | Placed locations stay; `bw_zonesreset` the zones, or a new world |
| `bw_pins show` says `The location pins go on this machine's map: ...` | Run it in single player or the host's own game |
| `Seed <label> SKIPPED: '<name>' is not in this game's location list. Did you mean: ...? Real examples: Eikthyrnir, GDKing, Bonemass, ...` | Wrong name |
| `Seed <label>: '<name>' is not a location prefab; using '<real>'. Fix the name in the config.` | Alias used |
| `SKIPPED: the location is disabled in this game (m_enable=..., quantity=...).` / `SKIPPED: (<x>, <z>) is outside the world (radius <R> m).` / `SKIPPED (forcePlacement=false): <reason>.` | Disabled, too far, or wrong biome or altitude |
| `SKIPPED: zone [x,y] already holds '<name>' (one location per 64 m zone).` / `SKIPPED: zone [x,y] was already generated, so a location can no longer appear there.` / `SKIPPED: the world already has N of '<name>' (quantity Q[, unique]).` | Spot taken, too late, or quantity used up |
| `Seeded <label> at (x, y, z) in zone [x,y].` / `Seeding finished: N placed, M skipped, K with unknown prefab names. ...` | Success |
| A seed has no effect in an existing world | Seeding runs only during generation |

## Vegetation

Density, scale, treeline and flora zones that act **while the game generates a zone**, plus a clear brush that removes natural scenery now
and remembers where. Generation runs on the host / dedicated server only.

### `vegetation.json`

| Key | Type, default | Clamp on load |
|---|---|---|
| `DeduplicationEnabled` | bool, `true` (accepted and ignored: the twin guard is a world rule, see below) | - |
| `GlobalDensityMultiplier` | x, `1.0` | 0.05 to 5 |
| `TreeScaleVariance` | x, `1.0` (multiplies each entry's maximum scale) | 0.5 to 2.5 |
| `TreelineAltitude` | metres above sea level, `180` | 0 to 1000 |
| `EnableTreelineFade` | bool, `false` (a hard cap: tree maximum altitude = min(own, `TreelineAltitude`), not a fade) | - |
| `MeadowsMultiplier`, `BlackForestMultiplier`, `SwampMultiplier`, `MountainMultiplier`, `PlainsMultiplier`, `MistlandsMultiplier`, `AshlandsMultiplier`, `DeepNorthMultiplier` | x, `1.0` each | 0.05 to 5 |
| `CustomZones` | list, `[]` | invalid dropped |
| `ClearedAreas` | list, `[]` (written by the clear brush) | at most 2000 |

Flora zone: `name`, `x`, `z`, `radius` (metres, 20 to 20000 in a vanilla-sized world; the upper limit grows in proportion to the world's total radius over 10500 m, and zones are never scaled), `color` (overlay only), `category` (lower-cased, default `oak`), `density` (x,
0.05 to 5, default 1.5). Cleared area: `x`, `z`, `radius` (1 to 200 m).

```json
{
  "GlobalDensityMultiplier": 1.4,
  "EnableTreelineFade": true,
  "TreelineAltitude": 220,
  "CustomZones": [ { "name": "Old forest", "x": -800, "z": 1500, "radius": 700, "category": "pine", "density": 1.8 } ]
}
```

### How the numbers act

* Per zone and enabled entry: `mult = GlobalDensity x BiomeMultiplier x FloraZoneDensity`, clamped to 0.05 to 5 (an entry tagged with several
  biomes uses the zone's biome if listed, else the average). Below 1 per zone the target becomes a probability; above, whole numbers whose
  mean is within 0.25 of the target.
* A flora zone applies when the **zone centre** is inside its circle; the strongest overlapping effect wins. Family = case-insensitive
  substring of the prefab name: `oak` -> "oak"; `birch` -> "birch"; `pine`, `ancient_pine` -> "pinetree" or "fir"; `mist` -> "ygga", "mist",
  "mushroom", "glow"; any other family -> all trees.
* `ClearedAreas` are handed to the generator as clear-area squares, so a regenerated zone stays empty there.
* **Clear brush** (tab **Vegetation**: **Clear radius** 10 to 80 m, **Clear foliage at crosshair / at player**): removes natural trees, logs, stumps,
  rocks and bushes in the radius now and remembers the circle. Protected: player pieces, creatures, drops, saplings, containers, anything with
  a creator (including trees grown from a sapling planted after the planter mark), location contents, warded land, player-base areas,
  farmland, dungeons. Result: `Cleared N tree/rock/bush object(s); left M protected or unrelated object(s) (player pieces, wards, farmland,
  planted trees, creatures, locations).` plus ` The area is remembered: it stays clear when its zone is regenerated.` or ` (Not remembered:
  2000 cleared areas are already stored.)`. **Forget them (vegetation may grow back there)** empties the list.
* Settings apply to new worlds, newly explored zones and regenerated zones; explored land keeps its trees until its zone is regenerated or
  the brush clears it. Tab sliders are narrower than the clamps (density 0.2 to 3, treeline 80 to 400 m, zone radius 100 to 3500 m);
  **+ Zone at player / at crosshair** makes radius 600, family `oak`, density 1.5. Studio page `tools/flora-studio/flora_studio.html`, CLI
  `flora_cli.py`.

> **Not yet tested in game:** the brush, cleared-area squares and the density maths on real zones.

### Vegetation map (`vegetationmap.png` + `vegetationmap.txt`, 0.11.2)

Better Continents 10's "Vegetationmap File": the same picture and legend as the spawn map (see Spawns, Spawn map, for the legend). Host only (server-only worldgen
files). Only for worlds created by 0.11.2 or later (`BcMaps`), and only with BetterVegetation installed.
- `+Plant`: decided once per zone at the zone's centre; every vegetation entry of that plant grows in every biome of the zone (its biome mask, for that zone's placement only).
- `-Plant`, and `none` for every plant not listed bare or with `+`: decided per candidate point, so the borders are as sharp as the picture.
- The Director follows which entry `ZoneSystem.PlaceVegetation` is placing (a transpiler before the loop's first `m_enable` read; Expand World Data's tracking sits at the
  same place). If another mod rewrote the loop and there is no such read, the vegetation map's `-`/`none` and the twin guard are off:
  `[VegetationEntries] ZoneSystem.PlaceVegetation has no m_enable read to track: the vegetation map's -Plant / none and the twin guard are off.`
- Applies to zones generated from then on; explored land keeps its plants until its zone is regenerated.

Log: `[BetterVegetation] vegetationmap.png <size>, <n> legend entries besides white's none (world config).`, the first kept point
`[VegetationEntries] first point kept clear: 'vegetation map' kept <prefab> off (x, z)`. Status: Vegetation tab and the Utilities tab (`Vegetation entries: ...`).

### Twin guard and `bw_twins` (0.11.2)

A **twin** is two copies of one vegetation prefab on one spot or within 1 m: a zone filled again over its own objects, or two entries of one prefab meeting (a `+Plant`,
an alt-biome combo). **The twin guard** (Better Continents had it in every world): an entry's placement is skipped within 1 m (horizontal) of an object of the same prefab that
already stands in its zone, or that another entry placed in the same pass; an entry never blocks its own placements, so a single-entry prefab keeps the game's density. A world
rule: `maps_worldgen.json` `TwinGuard`, on for worlds created by 0.11.2 or later (and for Better Continents upgrades), off for older worlds; not a `vegetation.json` key.
Log: `[BcMaps] World '<name>': vegetation twin guard on.`; a refilled zone: `[VegetationTwins] Zone x, z was filled with vegetation again over its own objects: the twin guard
kept <n> copies out (<m> such zones since the game started).`

`bw_twins` (also `bc_twins` when Better Continents is not installed) finds and removes the twins a world already has: `bw_twins [radius]` counts (a client counts the area
around it; the radius is 0.1 to 5 m, default 1); `bw_twins remove [radius]` shows what a cleanup would delete (exact twins only, or near ones too with a radius);
`bw_twins remove confirm [radius]` deletes them, 1000 a frame: the copy nearest the ground stays, player-made objects never go, crops players grow only when on one spot.
It runs where the world is; on a dedicated server `bw_twins server ...` (admins; the answer comes back). Back up the world first.

### Gotchas (Vegetation)

| Symptom / message | Cause and fix |
|---|---|
| Nothing changes on explored land | Settings act on generated zones; regenerate them |
| Treeline "does not fade" | It is a hard cap; the key name is historical |
| `Not inside a dungeon or interior.` / `No player.` | Brush preconditions |
| `[BetterVegetation] ZoneSystem.ClearArea was not found: cleared areas are not kept clear when a zone is regenerated.` | A game build changed an internal class |
| A tree planted before the planter mark is cleared | It looks wild; ward it |
| `vegetationmap.png NOT USED: this world was made before BetterWorlds 0.11.2, ...` / twin guard `off` in an old world | The world's rules (`BcMaps`, `TwinGuard`) are off; they apply to new worlds |
| A `+Plant` grows where the map is not that colour | `+` is decided at the zone's centre for the whole 64 m zone (Better Continents' rule) |
| `bw_twins remove` deletes nothing near | A plain `remove` takes exact twins only; give a radius (`bw_twins remove 1`) |

## Spawns

Spawn rate, bonus stars, high-ground relaxation, sanctuary circles and a local spawn switch. Spawn entries are never modified; the vanilla
loop gets cached copies. With no file nothing changes.

### `better_spawns_config.json`

| Key | Type, default | Clamp on load |
|---|---|---|
| `enableEcology` | bool, `true` (master switch for the rules, not the local NPC switch) | - |
| `globalSpawnMultiplier` | x, `1.0` (interval = max(min(old, 1), old / multiplier)) | 0.1 to 5 |
| `liftPeakAltitude` | bool, `false` | - |
| `peakMaxAltitude` | metres above sea level, `4000` | >= 500 |
| `peakMaxTilt` | degrees, `65` | 30 to 85 |
| `peakStartAltitude` | metres above sea level, `100` (at or above = high ground) | 0 to 1000 |
| `enableSanctuary` | bool, `false` | - |
| `sanctuaryRadius` | metres, `500` (strictly inside = sanctuary) | >= 0 |
| `enableApexWilderness` | bool, `false` | - |
| `apexWildernessRadius` | metres, `0` or missing = **automatic**: `5000 * LayoutRatio` (5000 in a vanilla-sized world); a value you set is used as it is in every world size (chunk centre at least this far from the origin) | >= 1000 when set |
| `apexStarBonus` | fraction, `0.25` (chance = this x 100 %, clamped to 5 to 80 %) | 0 to 1 |
| `customZones` | list, `[]` | invalid dropped |

Zone: `name`, `x`, `z`, `radius` (metres, 20 to 20000 in a vanilla-sized world, growing with the total radius as for flora zones), `color` (overlay), `category` (lower-cased, default `apex`), `starBonus` (percent, 0 to 100).
`sanctuary` = no hostile spawns inside; `peaks` = lifted limits and stars; `apex` and **any other value** = stars only (a typo silently acts as
`apex`). Zone chance is clamped to 5 to 80 % (0 = none); the highest applicable chance wins. An example is in the peaceful-start playbook below.

### Rules

* **World size:** only the apex ring's automatic start follows the layout (`5000 m * LayoutRatio`; the tab saves 0 until you move the slider, and has an **Automatic** button once you have chosen a number). Sanctuary radius and custom
  zone radii are absolute metres on purpose, and so are vanilla's creature level-up start distances (`m_levelUpMinCenterDistance` 800 m and 2000 m on Boar, Neck, Elite Greydwarf, Troll and Unbjorn: they are start protection
  measured in walking distance, as in Better Continents). A fixed 5000 in a file written by an older tool is a chosen distance, not "automatic".
* **Stars and high ground:** copied spawn entries get `m_overrideLevelupChance` = percent and `m_maxLevel = max(entry, 3)` (two stars at most).
  With `liftPeakAltitude` (from `peakStartAltitude` upward) and inside `peaks` zones, `IsSpawnPointGood` sees a copy with `m_maxAltitude =
  max(entry, peakMaxAltitude)` and `m_maxTilt = max(entry, peakMaxTilt)`.
* **Sanctuary:** a hostile candidate (any boss, or a faction other than Players, AnimalsVeg, PlayerSpawned, TrainingDummy; Greylings, Necks,
  bats and serpents count) is refused inside a sanctuary circle; nests and fixed spawners of hostile prefabs are silenced. Creatures already
  there stay. The start-temple centre comes from the game's `StartTemple` location icon; until known (after a 20 s grace period) the world
  centre is used, with the log line `This world's start temple position is not known yet; the central sanctuary uses the world centre (0,0)
  until it is (the lookup keeps retrying).`
* **Who spawns:** the client that owns a chunk's spawn system and has a local player; a dedicated server never spawns world creatures, so every
  client needs the file (synced from the host). The **local NPC switch** (`NPCs: ON/OFF` in the F7 Studio top bar) is this machine and session
  only, not saved, not synced; off = no new creature spawns there.
* F7 Studio tab **Spawns**: ecology toggle, **Spawn rate** 0.1x to 5x, high-ground sliders, **Peaceful sanctuary around the start temple (no
  hostile spawns)** (radius 100 to 2500 m), **Apex wilderness**, **+ Zone at player / at crosshair** (new: `apex`, radius 650, bonus 35 %),
  **Save spawns settings now**, a live monitor (`Peaceful Sanctuary`, `Peaks zone`, `Apex / bonus-star zone`, `Standard Frontier`). Studio
  page `tools/spawn-manager/spawns_studio.html`, CLI `spawns_cli.py`.
* **Wipe hostile wild creatures** needs two clicks (`Really kill every hostile creature around?`; `Click again to confirm. Bosses, tame
  creatures and creatures that grant progression are never touched.`). It damages every hostile creature loaded on this machine by 99999
  except tamed ones, players, bosses and any creature with a non-empty `m_defeatSetGlobalKey`: `Killed N hostile creature(s); spared M
  boss/progression creature(s).`

> **Not yet tested in game:** the rules, the sanctuary and the wipe.

### Spawn map (`spawnmap.png` + `spawnmap.txt`, 0.11.2)

Better Continents 10's "Spawnmap File": a picture of flat colours over the world's map square (like `heightmap.png`) and a legend that says what each colour does to
the world's creature spawners. **One decision per zone**, at the zone's spawn controller (its centre): the nearest pixel. Event spawners (raids) are never touched.
BetterSpawns applies it to its **copies** of the spawn list (`+` gives the copy every biome, `-` no biome); the game's shared spawn data is never changed. It applies whether
or not `enableEcology` is on. Synced to clients (the client that owns a zone spawns there, so every machine reads the same map); a template, frozen with the world. Only for
worlds created by 0.11.2 or later (`BcMaps`), and only with BetterSpawns installed.

The legend (Better Continents' format, shared with `vegetationmap.txt`; one parser, `modules/BetterWorlds.Director/Core/Maps/BcLegends.cs`; all the rules and quirks: `better-continents.md`, "Better Continents file formats: the legends"):
- One entry per line: `colour: entries`, with exactly one ':'. Empty lines, lines starting with `#` and lines without exactly one ':' are skipped, so **a colour written
  `#FF0000` is a comment**: write `FF0000`.
- Colours: hex `RGB`, `RGBA`, `RRGGBB` or `RRGGBBAA`, or 3 or 4 numbers `r,g,b[,a]`. The picture's pixel must match R, G, B and alpha exactly. A colour that cannot be read
  becomes transparent black (warning); a number over 255 ends the legend at that line.
- **White is always entry 0, `none`.** Opaque black and colours the legend does not list mean nothing (the game decides). A colour listed twice takes its last entry.
- Entries, comma-separated: `+Name` (spawns there in every biome), `-Name` (never spawns there), `none` (nothing spawns there except what the entry lists bare or with
  `+`), a bare `Name` (kept out of `none`). Names are prefab names, any case; `*` patterns: `Grey*`, `*_Elite`, `*warf*`, `Grey*Elite`. Example:

```
FF0000: +Boar, -Neck
00FF00: none, Greydwarf*
0000FF: -Troll
```

Log: `[BetterSpawns] spawnmap.png <size>, <n> legend entries besides white's none (world config).`; a picture colour the legend lacks:
`...; colours the legend does not list read as nothing (first: r,g,b,a at pixel (x, y) from the south-west)`. Status: the Spawns tab (`Spawn map: ...`).

### Gotchas (Spawns)

| Symptom | Cause and fix |
|---|---|
| Sanctuary does nothing | `enableEcology` or `enableSanctuary` false, another player lacks the file, or creatures already inside (use the wipe) |
| `"category": "sanctuery"` acts as `apex` | Only `sanctuary` and `peaks` are special |
| Stars never exceed two | `m_maxLevel` is raised to 3 on the copies |
| No effect in a Better Continents world | Put a `better_spawns_config.json` in that world's folder |
| `spawnmap.png NOT USED: this world was made before BetterWorlds 0.11.2, ...` | The world's rules have `BcMaps` false; the spawn map applies to new worlds |
| A spawn map line does nothing | It starts with `#` (a comment), has two ':' or a colour the picture does not use exactly (alpha included) |
| Nothing spawns in white areas | White is `none`: paint the areas the game should decide in black |

## Zone regeneration

`ZoneRegenerator` (`modules/BetterWorlds.Director/Core/ZoneRegenerator.cs`, rules in `ZoneRegenCore.cs`) empties the natural objects of chosen
zones and lets the game fill them again on the **current** ground, biomes and location list. It runs only on the machine that runs the world.
**Design mode** calls it after worldgen edits by Lands, Mountains, Lakes, Oceans and the Live Bridge (the five placement modules never trigger
it): once the biome grid and terrain are rebuilt, an edit of at most 400 zones is regenerated with `Relocate`, include-protected off and
`ProtectRadius` 1; a larger or whole-world edit only offers it, and an edit that reaches player builds waits for a confirmation. The cards, the
pipeline stages and the rebuild scheduler are described in `worlds-and-multiplayer.md`.

### What is reset, kept and protected

* Destroyed in each reset zone: vegetation, rocks, pickables, spawners and the creatures they made, the location prefab and children (a
  dungeon interior only with its location), the zone controller and empty terrain compilers. Item drops are never destroyed.
* The zone's placed locations are **un-placed in place** (same registered instance, same x, z, y follows the ground; nothing is registered or
  removed, so bosses and uniques are never lost or duplicated), then the zone leaves the generated set. The game regenerates it: loaded zones
  within a fraction of a second, others when a player comes near.
* Zones linked by one location's circle (radius capped at 1000 m) form a **unit**, reset whole or not at all (`ZonesPulledIn` counts zones
  nobody asked for).
* Kept: players, tombstones, anything with a creator, tamed creatures, module marks (`bw_town`, `bw_garrison`), item drops, living bosses, and
  every terrain compiler that holds edits (hoe work, roads, lake beds, sculpting, town levelling).
* A zone is **skipped** (unless include-protected) when it holds a protector: an object with a creator, a tombstone, a registered mark, a
  protected prefab or **baked buildings** (a zone with records or a Live piece of the baked layer, see `bakes.md`; the confirmation says `player builds or baked buildings`); a player only with `PlayersProtect` or inside a dungeon. An
  object is a dungeon interior only if it is above game Y 2500 **and** more than 3000 m above its zone's ground, so High Terrain peaks are not dungeons. **`ProtectRadius` (default 1, effective 0 to
  4)** also skips every zone within that many zones of a protector: with 1, the 3 x 3 zones around a build, ward or base. With
  include-protected only natural objects are reset; a zone whose location would be rebuilt over a protected object (`LocationOverBuild`) is
  still skipped, and so is a zone with HearthBelow caves when a build or a tamed animal is in it or next to it (`CaveHome`).

| Protected prefab group | Names |
|---|---|
| Player-owned by what they are | `guard_stone`, `bed`, `piece_bed02`, `portal_wood`, `portal_stone`, `portal`, `Karve`, `VikingShip`, `VikingShip_Ashlands`, `Raft`, `Cart`, `CargoCrate`, `Trailership` |
| Crops only a sapling grows into | `Pickable_Carrot`, `Pickable_Turnip`, `Pickable_Onion`, `Pickable_SeedOnion`, `Pickable_Barley`, `Pickable_Flax`, `VineAsh`, `VineGreen` |
| Crops also placed wild (protected only on cultivated ground) | `Pickable_Mushroom_Magecap`, `Pickable_Mushroom_JotunPuffs`, `Pickable_SeedCarrot`, `Pickable_SeedTurnip` |
| Living bosses (kept, not protectors) | `Eikthyr`, `gd_king`, `Bonemass`, `Dragon`, `GoblinKing`, `SeekerQueen`, `Fader` |

**The sapling limitation.** Vanilla `Plant.Grow` loses the planter's mark. A Director patch (`PlantGrowCreatorPatch`) copies the sapling's
creator onto what it grows into, so planted forests and farms count as player builds from then on. **Trees grown from saplings planted before
the patch existed look wild and are removed in a reset zone** (and cleared by the brush and by road and town clearing).

### Locations that no longer fit: `InvalidLocations`

Before un-placing, each placed location is checked with the rules the game used to pick its spot: biome mask, altitude window (game Y - 30),
terrain delta within its exterior radius.

| `InvalidLocations` | Behaviour |
|---|---|
| `Skip` (default; panel **Leave its zone alone**) | The unit is left alone, reason `LocationInvalid`, nothing touched |
| `Relocate` (**Move it inside its zone**; design mode always uses this) | Moved to the nearest 4 m grid spot within +-30 m of the zone centre where it fits; none: skipped (`... (and no spot in its zone fits)`) |
| `PlaceAnyway` (**Place it anyway**) | Placed where registered, counted in `LocationsMisfit` |

### Skip reasons and the report

Skip reasons (`RegenSkipReason`): `NotGenerated` (never generated; it generates with current settings when visited), `OutOfRange` (outside
the sector grid: zone ids -256 to 255 in the game's own sectors, `outside the game's sector grid (zone ids -256..255)`; wider in a large world, `outside the world's sector grid (zone ids <min>..<max>)`), `Protected` (a protector is here), `NearProtected` (one is within `ProtectRadius`), `LocationGroupProtected` (shares a
location with a protected zone), `LocationInvalid` (a location no longer fits and the mode is `Skip`, or no spot; the detail reads like `<name> at
(x, z): the biome is now Ocean and it needs Meadows`), `LocationOverBuild` (include-protected, but a location would be rebuilt over a build),
`CaveHome` (HearthBelow caves with a build or a tamed animal in the zone or next to it; never reset, also with include-protected), `WorldClosed` (cancelled, stopped or world closed).

`RegenReport` (on the ticket and `ZoneRegenerator.LastReport`; the log has `[ZoneRegenerator] <summary>`) counts `ZonesRequested`, `ZonesReset`,
`ZonesSkipped` (<= 5000 listed), `ZonesPulledIn`, `ObjectsRemoved`, `ObjectsKept`, `LocationsUnplaced`, `LocationsMoved`, `LocationsMisfit`,
`LocationsRestored` (follows the game), `LocationsPending`, `Errors`, `Aborted`, `Seconds` and a `Summary`: `Zone regeneration finished in S s:
N zones reset, M objects removed. K objects stay (players, what players built, tombstones, tamed animals, ground edits, item drops). N zones
were left alone: something a player built was in them ... A reset zone fills again when somebody comes near.` Other sentences: `... left alone
because the location in it no longer fits the ground (<detail>): it would have been put back in the wrong biome, in the sea or on a cliff.
...` and `Zone regeneration stopped after N zones of M: the world closed.`

### API, budgets, save safety

Static, main thread, server only. Zone ids are the game's own -256..255 in a vanilla-sized world and wider in a large world (`ZoneMin`, `ZoneMax`, the world's whole square as `WorldRectXZ`).
`ZonesIn(Rect)` lists every zone of a rectangle of up to 65,536 zones, so a report can name the ones not generated yet; for a bigger rectangle (a whole 100 km world is 9.8 million zones) it lists only the zones that are
generated (`GeneratedZonesIn(Rect?)`, cheap for any size because it walks the generated zones). `Request(zones, reason, includeProtected = false)` or `Request(zones, reason, RegenOptions)` returns a
`RegenTicket` (`Rejected`, or `Queued` -> `Running` -> `Completed` / `Cancelled` / `Failed`; equal-option requests merge while queued).
`Preview(zones, RegenOptions?)` is a dry run with the same decisions; also `Cancel(ticket)`, `CancelAll()`, `LastReport`, the events `Completed`, `TicketChanged`, `ZonesReset`, and the hooks `ProtectStringKey`, `ProtectPrefab`, `AddProtectionRule`. `RegenOptions`:
`IncludeProtected` (false), `PlayersProtect` (false), `ProtectRadius` (1), `InvalidLocations` (`Skip`), `RequestedBy`. Rejections: `no world is
loaded`; `zone regeneration runs on the machine that runs the world (single player, the host or the dedicated server), not on a client`;
`Better Continents owns this world's generation; use BC's own zone tools or upgrade to v13`; `the world's locations are still being
generated`; `no zones were given`.

* Budget: alone, up to 1500 objects per frame; with other players connected at most 100 per frame and about 6000 per second; at most 6 ms per
  frame; units nearest the players first. A request waits (at most 600 s) while a biome-grid or terrain rebuild runs.
* Save safety: a prefix on `ZNet.SaveWorld` finishes the unit being emptied, so a save never holds a half-emptied zone. Without the hook the
  log says `The save hook could not be applied (...)` and each unit is emptied in one frame. The local player in a reset zone has their fall
  cancelled (up to 15 s) and is lifted above the new ground.
* Manual panel, bottom of the **Locations** tab (`5. Zone Regeneration (host / server only)`): **Radius** 0 to 8 zones, **Include zones with player
  builds (reset only their natural objects; the builds stay)**, the three `InvalidLocations` buttons, **Regenerate around me / around the
  crosshair**, **Cancel**, `Last: #N '<reason>': R reset, S skipped, O objects removed, P/Q locations placed again[, M moved to a spot that
  fits].`, **Show skipped zones (N)** (12 shown, without `NotGenerated`). `ProtectRadius` is 1, `PlayersProtect` false, no preview. On a client:
  `This is a client: nothing to do here.`

* **Far from the centre an object can be filed under the neighbouring zone.** The game files an object under the sector of `(x + 32f) / 64f` in **float** arithmetic, but a zone is `((double)x + 32.0) / 64.0`. At 100 km a
  float step is 8 mm (4 mm at 65 km, 1 mm in the game's own 10 km), so an object within a few millimetres of a zone boundary can be filed under the neighbouring sector, and a regeneration of its zone does not find it: it stays.
  It is rare (about one zone in a dozen at 100 km has such an object), the game does the same when it loads such an object, and it is not fixed.

> **Not yet tested in game:** the regenerator, its save hook and the kept-compiler re-binding (offline harness and decompile checks only). The large-world sector grid has been checked offline only.

## Verification and pitfalls

* Log (`BepInEx/LogOutput.log`) prefixes: `[BetterRoutes]`, `[BetterTowns]`, `[BetterLocations]`, `[BetterVegetation]`, `[BetterSpawns]`,
  `[ZoneRegenerator]`. Validate hand-written JSON first with `python3 -c "import json,sys; json.load(open(sys.argv[1]))" <file>`; find the
  world folder with `ls BepInEx/config/BetterWorlds/worlds/`.
* Editing the global templates changes only worlds created afterwards. Seeding, the filter and vegetation scaling are generation-time: use a
  new world for seeds and zone regeneration for vegetation. `forcePlacement: true` checks neither biome nor altitude.
* Never run zone regeneration on a Better Continents world, on a client, or without a backup of the world folder. `terr_reload` is
  Smellatory's command and `genloc` is vanilla's; neither is a BetterWorlds command.

## Playbooks

> **Not yet tested in game:** every playbook acts on a running game; the steps follow the code and the offline harnesses.

### Seed boss altars at chosen coordinates for a new world

1. Choose coordinates inside 10 000 m, in the right biome (boss table), at least one zone apart. Seeds count toward `quantity` (3 for Eikthyr,
   Moder, Fader; 4 Elder, Yagluth; 5 Bonemass, Queen), so write that many to control every altar; a unique location needs one.
2. Write `BepInEx/config/BetterWorlds/better_locations_config.json` **before** creating the world (`[Worlds] AdoptTemplatesIntoNewWorlds` must
   be `true`):

```json
{
  "configVersion": 2,
  "enableCustomLocationSeeding": true,
  "customLocations": [
    { "prefabName": "Eikthyrnir", "name": "Eikthyr altar 1", "category": "boss", "x": 400, "y": 0, "z": 300, "forcePlacement": true },
    { "prefabName": "Eikthyrnir", "name": "Eikthyr altar 2", "category": "boss", "x": -900, "y": 0, "z": 700, "forcePlacement": true },
    { "prefabName": "Dragonqueen", "name": "Moder 1", "category": "boss", "x": -3000, "y": 0, "z": 4000, "forcePlacement": true }
  ]
}
```

3. Create the world as host or single player. Verify with `grep BetterLocations BepInEx/LogOutput.log`: `Loaded better_locations_config.json (world
   config): 3 seed(s), 0 marker(s).`, one `Seeded 'Eikthyr altar 1' (Eikthyrnir) at (400, <y>, 300) in zone [6,5].` per seed, and `Seeding finished:
   3 placed, 0 skipped, 0 with unknown prefab names. ...`.
4. Pitfall: the file must exist before the first load; a wrong biome with `forcePlacement: true` is placed anyway.

### Lay out a road network by writing `routes.json`

1. Pick waypoints in metres (x east, z north); omit `y` so each road follows the ground. Write the file to the world folder (or the global
   templates before the world exists):

```json
{
  "AutoCarveOnLoad": true,
  "Routes": [
    { "Id": "main", "Name": "Main road", "Style": 1, "Width": 6.0, "MaxGrade": 0.2,
      "Waypoints": [ {"x": 0, "z": 0}, {"x": 600, "z": 150}, {"x": 1400, "z": 500} ] },
    { "Id": "trail", "Name": "Forest trail", "Style": 3, "Width": 3.0, "MaxGrade": 0.3,
      "Waypoints": [ {"x": 600, "z": 150}, {"x": 700, "z": 900} ] }
  ]
}
```

2. Start the world as host or single player (a running world reloads the file) and walk the roads. Verify: `Auto-carve: 'Main road' has N loaded
   chunk(s) still to carve.`, then `'Main road': Carved N chunk(s)...`; `routes_state.json` appears in the world folder.
3. Pitfall: only loaded zones are carved and a dedicated server never auto-carves; hand-written waypoints are not water-aware (use
   **Auto-connect A to B**).

### Build roads into world generation (and import UO's roads)

1. Convert the source: `python3 -B -I tools/route-builder/route_cli.py import-uo valtima-routes.json -o roads.json` (paved, 4 m, 1.5 m margin, dry ground only; `--streets` adds the
   town streets). Then `route_cli.py check roads.json` must pass (exit 0).
2. Put `roads.json` in `BepInEx/config/BetterWorlds/` **before** creating the world (or `betterworlds.py --install` it into the templates). An existing world needs the file in its own folder and
   design mode.
3. Create the world. Verify with `bw_roads status` (`Roads: ...; field ready`) and `bw_roads check`.
4. Roads in an existing world: trees that were generated before stay. `bw_roads sweep` (a count) then `bw_roads sweep confirm` removes them. Not yet tested in game.

Pitfalls: a dry-only road has a gap at every river and lake (no bridge or ford); carve changes the ground and needs `Rebuild roads` after a sculpt; the Live Bridge `sync_all` can send `roads.json`
only while design mode is on.

### Place locations by picture and skip the defaults

1. Draw `locationmap.png` over the heightmap's square (one block of one colour per pin) and write `locationmap.txt` (`Crypt3: 255,128,0`). Check it with
   `python3 -B -I tools/location-studio/locations_cli.py pins locationmap.png --list`.
2. In `better_locations_config.json` set `"skipDefaultLocations": true` and, to keep the vanilla crypts, `"keepDefaultLocations": ["@crypts"]`.
3. Install both into the templates and create a **new** world (pins act at generation). Verify the log lines `skipDefaultLocations: ...` and the pin pass summary; `bw_pins status`.
4. In a running world: `bw_pins apply` for zones nobody has generated, `bw_pins apply force` for the rest. Not yet tested in game.

### Create a peaceful start area

1. Write `better_spawns_config.json` in the world folder (or tick **Peaceful sanctuary around the start temple (no hostile spawns)** in the
   **Spawns** tab):

```json
{
  "enableEcology": true,
  "enableSanctuary": true,
  "sanctuaryRadius": 600,
  "customZones": [ { "name": "Harbour", "x": 800, "z": -300, "radius": 250, "category": "sanctuary" } ]
}
```

2. Every player needs the mod (the host's file is synced). Remove monsters already inside with **Wipe hostile wild creatures** (two clicks).
3. Verify: log `[BetterSpawns] Sanctuary centre = this world's StartTemple at (x, z).`; the monitor shows `Peaceful Sanctuary` inside and
   `Standard Frontier` outside. A town with `"IsLiberated": true` gives a monster-free circle too.

### Regenerate a region after a big edit and read the report

1. Be on the machine that runs the world, let rebuilds finish and back up the world folder. Design mode does this for bounded edits itself.
2. By hand: F7 Studio > **Locations** > `5. Zone Regeneration`, **Radius** 2 (5 x 5 zones, 320 m square), **Move it inside its zone** if ground
   under locations changed, include-protected off, **Regenerate around me**.
3. Read the **Last:** line and **Show skipped zones**: `Protected` / `NearProtected` = a base (repeat with include-protected only if you accept
   new trees at its edge); `LocationInvalid` = fix the ground or choose **Move it inside its zone** / **Place it anyway**; `LocationOverBuild` =
   leave it; `NotGenerated` = nothing to do.
4. Verify: log `[ZoneRegenerator] Zone regeneration finished in S s: ...`; `LocationsRestored` rises as you walk near un-placed locations;
   auto-carve re-carves roads; brush-cleared areas stay empty. Pitfall: planted trees from before the planter mark are lost.

### Bake a small town from blueprints

1. Put `.blueprint` / `.vbuild` files in `BepInEx/config/BetterWorlds/blueprints`. In the **Towns** tab set the name and **Radius** 60 to 100 m,
   stand at the centre and **Mark area at player**, **Scan**, select files, keep levelling and clearing on, tick **Spawn friendly Dverger guards
   (tamed)**, **Fit and build town**.
2. Verify: the status ends `Built '<name>': B building(s), P piece(s).`; `towns.json` has the record (`IsLiberated: true`); `towns_state.json`
   lists the piece ids. Rebuild with **Replace the previous bake ...** on; **Remove baked pieces** takes it down.
3. Pitfall: stay near the site so footprint zones are loaded; missing prefabs are skipped and reported.

### Thicken a forest and re-grow a region

1. Set `vegetation.json` (for example `"GlobalDensityMultiplier": 1.5`, or a `CustomZones` entry over the region).
2. Regenerate the region's zones (previous playbook): the new density applies when the zones generate again; areas cleared earlier with the
   brush stay empty. Saplings planted before the planter mark existed are not kept.
