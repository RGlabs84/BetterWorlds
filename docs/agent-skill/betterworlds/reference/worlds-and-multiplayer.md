# Worlds, design mode and multiplayer

This file covers the Director's world model: where configuration lives (global templates and the world folder), how a world is classified when it loads,
the world's size (`world.json`: a radius of up to 100 km, frozen when the world is created, and the sector and save layouts that go with it),
design mode (live editing with everyone connected), who may edit, how a server delivers its world to joining players (join protocol 9, the map back channel,
live pushes, world data pushes, admin uploads), and what a dedicated server does on its first start. Read it before you edit a world's files, change a `[Multiplayer]` or `[Worlds]` setting, diagnose a join, make a world
larger than vanilla, or reason about why a terrain edit was refused. The Live Bridge HTTP API is in `live-bridge.md`; the module API and build are in `developer.md`; Better Continents worlds and the
Upgrade to v13 are summarised here only where they touch design mode.

> **Test status (0.12.0):** Director 0.12.0 + `BetterWorlds.Compat.dll` preloader patcher + ServerSync (`floor 0.12.0`) + EWD 1.86 coexistence (`Heightmap.s_tempBiomeWeights` 32-slot fix + `ModCompat130` `Vector2s` bridge) + `PoleShaderSwap`/`PoleShaderRegions` are **verified on Valheim 1.0.32** (`29/29` client autotest PASS, `14/14` client & server `refcheck`). 0.11.1's join fix was proven on a live server; multi-client dedicated-server joins for 0.12.0 (`ServerSync`, `bw_cache`, big worlds `>16 km`) remain offline-verified only.
>
> **0.12.0 additions:** `patchers/BetterWorlds.Compat.dll` preloader patcher, `ServerSync` (`[Sync] Lock Configuration` + server-owned `[Poles]` and `[BiomeUpgrade]` settings), `BiomeUpgrade` soft host (`biomeupgrade_state.json`, `[BiomeUpgrade] GatedBiomes` / `Built-in Wastes Rule`), `WorldApi` v1 / `WorldRegionShader.API` v1 / `BiomeApi`, and `bw_poles` / `bw_poleshader` console commands.

## Config model

### Folders

```text
BepInEx/config/com.wubarrk.betterworlds.cfg          BepInEx settings of the Director (keys at the end of this file)
BepInEx/config/BetterWorlds/                          the global templates
  world.json                                          the world's size: radius, edge, layout (new worlds copy it once; see World size)
  lands.json  heightmap.png  heightmap-fine.png  heightmap.cfg  biomemap.png  biomemap_names.json  terrain_delta.png  mountains.json  oceans.json  oceans_worldgen.json
  altbiomes.json  altbiomemap.png  altbiomemap.txt  forestmap.png  heatmap.png  coldmap.png  lavamap.png  locationmap.png  locationmap.txt  clearmask.clear
  roughmap.png  noisestack.json  spawnmap.png/.txt  vegetationmap.png/.txt  no_spawns_mask.png (or nospawns.png)  paintmap.png/.txt  mossmap.png  terrainmap.png/.txt   (0.11.2)
  roads.json  rivers.json  placements.bcp                (roads.json, rivers.json, clearmask.clear, placements.bcp: new worlds only)
  lakes.json  routes.json  towns.json  better_locations_config.json  vegetation.json  better_spawns_config.json  weather.json  betterdungeons.json
  live_bridge_token.txt                               written when the Live Bridge starts
  legacy_bc_exports/<world>/export-<yyyyMMdd-HHmmss>/ Better Continents upgrade export copies
  projects/<world>/export-<yyyy-MM-dd-HH-mm-ss>/      bw_export's world export folders (world-export.md); "Scan for projects" and bw_import find them
  seed/                                               .bwworld files imported into the download cache when the game starts (bw_cache)
  worlds/<safeName>_<uid>/                            the world folder: the profile of one real world
    bw_world.json                                     marker (origin, isolated flag, design-mode flag)
    world.json                                        this world's size, copied at creation and then never written again
    maps_worldgen.json                                the rules this world was created with, written once at its first load (0.11.2; never a template)
    placements.bcp, bake_state.json, bake/            the baked town layer and its kept layers (bakes.md)
    <config files copied at creation, edited later>
    world_layers.json, layer_<id>.undo                per-world layer state (Utilities tab)
    <module>_state.json                               module bookkeeping, never shared
    *.bak                                             previous version of every file the store overwrote
    _reset_backup_<yyyyMMdd_HHmmss>/                  files moved away by Reset world to vanilla
    bw_bc_upgrade.json, bc_sidecar_backup/            only for a world upgraded from Better Continents
```

`<safeName>` is the world name reduced to letters, digits and `-` (other runs become one `_`, at most 40 characters, `world` if empty). `<uid>` is the world's
numeric uid. A save that was renamed or copied keeps its uid: if `worlds/<safeName>_<uid>` does not exist but another `worlds/*_<uid>` folder does, that folder is
reused and the log says so.

### Every world file

One row per file of a world folder and the templates (0.11.2). Columns:
- **Sync**: `inline` = the server sends its own bytes in the join profile and a client uses only that copy; `blob` = a picture or blob over the map back channel (SHA-256, client cache);
  `server only` = a worldgen file and a template that is NEVER sent to a client (the host reads it); `pushed` = a runtime file, inline at join and pushed live when it changes; `local` = not synced.
- **Worldgen**: frozen with the world (writes refused while frozen; changes reach a running world only in design mode or with the live unlock) and part of the client/server match.
- **Template**: a new world copies it from `BepInEx/config/BetterWorlds/` when it is created; `new only` = never adopted by a world that existed (not even by **Adopt global templates**).
- **Gate**: the `maps_worldgen.json` rule a world needs before the file is read (next section); `-` = read by every world that has the file.
- **Studio**: `W` Export ALL / Send to Game write it when the project has it, `R` Load from Game and the file import read it, `-` the Studio leaves it in the game.
- **Launcher**: the `tools/bw_targets.py` whitelist kind (`files` JSON object, `text`, `binary`) and the stale rule of an install (`launcher-and-cli.md`, "Files the launcher writes").
- **BC upgrade**: what the Better Continents upgrade puts in the upgraded world's folder (`better-continents.md`).

| File | Sync | Worldgen | Template | Gate | Read by | Studio | Launcher | BC upgrade |
|:--|:--|:--|:--|:--|:--|:--|:--|:--|
| `world.json` | inline | yes (frozen harder: never rewritten) | new only | - | Director (`WorldSize`) | W (templates only), R | `files`, templates only | written (BC size) |
| `maps_worldgen.json` | inline | yes | **never** | is the gate | Director maps core (`MapsWorldFlags`), read by every module | R (read only) | `files`, **read only**: install refused | written (its own values) |
| `bw_world.json` | local | - | never | - | Director (the marker) | - | not whitelisted (read for the world list) | updated |
| `heightmap.png` | blob | yes | yes | alpha channel: `BcTerrainKeys` + `Heightmap Alpha` | BetterLands | W, R | `binary`; a new one without `heightmap-fine.png` drops the old fine file; dropped by a noise-only design | carried (sampled) |
| `heightmap-fine.png` | blob | yes | yes | - | BetterLands | - (never read or written; the file import skips any `*-fine.png`) | `binary`; dropped by a new `heightmap.png` without it, and by a noise-only design | carried when the export has one |
| `heightmap.cfg` | inline | yes | yes | its BC keys: `BcTerrainKeys`, `BcEdgeKey`, `BiomePrecision` (`terrain.md`) | every module, through `MapCfg` | W, R (unknown lines kept) | `text`; with `heightmap.png` it makes a "complete design" | export.cfg + added keys |
| `biomemap.png` | blob | yes | yes | painted hazards: `HazardsFollowBiomeMap` | BetterLands | W, R | `binary`; a new one without `biomemap_names.json` drops the old names; dropped by a noise-only design | carried (recoloured when its legend needs it) |
| `biomemap_names.json` | inline | yes | yes | EWD heights: `EwdBiomeHeights` | BetterLands (+ Director `Core/Ewd`) | W, R | `files`; dropped by a new `biomemap.png` without it, and by a noise-only design | generated from `biomemap.txt` |
| `terrain_delta.png` | blob | yes | yes | - | BetterLands | W, R | `binary` | - |
| `lands.json` | inline | yes | yes | - | BetterLands | - | `files` | - |
| `roughmap.png` | blob | yes | yes | `BcTerrainKeys` (and Override All off) | BetterLands | W, R | `binary`; dropped by a complete design without it | - (the export's heights hold it) |
| `noisestack.json` | inline | yes | yes | `BcTerrainKeys` | BetterLands | W, R | `files`; dropped by a complete design without it | - |
| `altbiomemap.png` | blob | yes | yes | - | BetterLands + Director alt engine | W (multi-biome alts), R (kept as the game wrote it) | `binary` | carried (planted, unless `noalt`) |
| `altbiomemap.txt`, `altbiomes.json` | inline | yes | yes | - | as above | R / W | `text` / `files` | carried / `{"Mode": "PlantedOnly"}` |
| `forestmap.png` | blob | yes | yes | - | Director maps core | W (Forest Map painter), R | `binary`; dropped by a complete design without it | carried |
| `heatmap.png` | blob | yes | yes | - | BetterOceans | W, R | `binary`; dropped by a complete design without it | carried |
| `coldmap.png` | blob | yes | yes | - | BetterOceans | W, R | `binary`; same | carried (from the export's `sources/`) |
| `lavamap.png` | blob | yes | yes | `LavaMap` | BetterOceans | W (grey + alpha), R | `binary`; same | carried (every export has one) |
| `spawnmap.png` + `.txt` | blob + inline | yes | yes | `BcMaps` | BetterSpawns (every machine) | W, R | `binary` + `text`; dropped by a complete design without them | carried |
| `vegetationmap.png` + `.txt` | **server only** | yes | yes | `BcMaps` | BetterVegetation (host) | W, R | `binary` + `text`; same | carried |
| `no_spawns_mask.png` (`nospawns.png` too) | **server only** | yes | yes | `BcMaps` | Director `BetterMapsGround` (host) | W (as `no_spawns_mask.png`), R (both names) | `binary`; same; `nospawns.png` goes with any complete design | carried (also from `nospawns.png`) |
| `paintmap.png` + `.txt`, `mossmap.png`, `terrainmap.png` + `.txt` | blob + inline | yes | yes | `BcMaps` | Director `BetterGroundMaps` (every machine) | W, R | `binary` + `text`; same | carried |
| `locationmap.png` + `.txt` | **server only** | yes | yes | - | BetterLocations (host) | - | `binary` + `text` | - (the locations are in the save) |
| `mountains.json` | inline | yes | yes | - | BetterMountains | W, R | `files` | - |
| `rivers.json`, `roads.json` | inline | yes | new only | - | BetterLakes / BetterRoutes | W, R | `files` | - |
| `clearmask.clear` | blob | yes | new only | - | BetterRoutes | - | `binary` (`TARNCLR1`) | - |
| `oceans_worldgen.json` | inline | yes | yes (never put one in the templates) | holds `DeepNorthCalmSea` | BetterOceans | - | `files` | - |
| `placements.bcp` | blob (`bake-layer`) | for the join only (not frozen) | new only | - | BetterBakes | - | `binary` (`BCPL`), templates or a world, never read back | carried with BetterBakes installed |
| `oceans.json`, `weather.json`, `lakes.json`, `routes.json`, `towns.json`, `vegetation.json`, `better_spawns_config.json`, `better_locations_config.json`, `betterdungeons.json` | pushed | no | yes | - | their module | W, R (not `betterdungeons.json`) | `files` | `better_locations_config.json` when the world skipped the default locations |
| `world_layers.json`, `layer_<id>.undo`, `*_state.json` | local | - | never | - | Director, modules | W (`world_layers.json`, world only) | `files`, world only | - |

`heightmap.cfg` keys, one table: `terrain.md`, "Every heightmap.cfg key". Why a gate exists and what each rule does: next section.

### maps_worldgen.json: the rules a world was created with

**Existing worlds never change.** 0.11.2 changes how a world is generated in several ways that would move terrain, hazards or placements under a world that already exists. Each such change
is a **rule** in `maps_worldgen.json`, written into the world's folder once, at its first load, and never rewritten (`Core/Maps/MapsWorldFlags.cs`):

| Field | When true | Readers |
|:--|:--|:--|
| `HazardsFollowBiomeMap` | with no heat map (cold map), painted AshLands (or an EWD lava biome) is Ashlands and painted DeepNorth is Deep North; any other painted biome is neither; black keeps the game's answer. Also: BetterWorlds' heat / cold answer wins over an earlier prefix's (EWD's) | `PaintedHazards` (`Director/Core/Maps/PaintedHazards.cs:42-61`), `HeatMapPatch`, `ColdMapPatch`, `CalmSea` (through `PaintedHazards`) |
| `EwdBiomeHeights` | an EWD biome painted on `biomemap.png` brings its own altitude rules (it reaches `GetBiomeHeight` and the tile corners) | `LandsEwd.HeightsRule`, `BiomeBrush` |
| `LavaMap` | `lavamap.png` decides the Ashlands lava | `Oceans/Core/LavaMap.cs` |
| `BcTerrainKeys` | Better Continents' terrain keys of `heightmap.cfg` (13 keys), `roughmap.png`, `noisestack.json` and `heightmap.png`'s alpha apply | `BcTerrainKeys.From`, `BcHeights`, `BcNoiseWorld`, the edge's height part |
| `BcMaps` | spawn, vegetation, paint, moss and terrain maps and the location exclusion mask apply (each only when its file is there) | `SpawnMapData`, `VegetationMapData`, `PaintMapData`, `TerrainMapData`, `LocationMaskSource` |
| `BiomePrecision` | the `Biome precision` key applies | `GroundMapsModule.PrecisionOf` |
| `TwinGuard` | the 1 m same-prefab vegetation twin guard is on | `BcMapsGround` |
| `BcEdgeKey` | `Map Edge Drop-off = false` takes the edge checks away (ship push, edge kill, edge water, edge wind); the heights' part follows `BcTerrainKeys` | `BcTerrainKeys.NoEdgeChecks` |

How `MapsWorldFlags.Decide` (`:102-124`) decides, on the host, single player or dedicated server, in `MapsCoreModule.OnWorldConfigLoaded` (module priority 5, before every reader):

| The world | What happens | Rules |
|:--|:--|:--|
| **New** (`WorldConfigStore.IsNewWorld`: no world folder and no save database) | writes the all-true file, over anything that is there | all true |
| **Existed before** (it has a folder or a save) and has no file | writes the all-false file once: `[Maps] World '<name>': saved its worldgen rules into its profile (...) (a world made before BetterWorlds 0.11.2: they stay off).` | all false, for good |
| Has the file | reads it; a field the file lacks reads `false` (a file written by an earlier test build may lack the Better Continents fields) | the file's |
| Damaged file (not JSON) | `[Maps] maps_worldgen.json could not be read (<error>); the rules of a world made before BetterWorlds 0.11.2 apply.`; the file is left for a person to look at | all false |
| **Remote client** | uses the server's copy (inline in the profile), never writes; a server that sent none (an older one) | the server's / all false |
| Main menu, a Better Continents world | reads and writes nothing | all false |
| A **template** copy in `BepInEx/config/BetterWorlds/` | never adopted (`WorldConfigStore.TemplateNames` removes it, `:1232`), never moved by **Reset world to vanilla** or **Adopt global templates** | - |
| **Upgraded from Better Continents** | the upgrade writes it before the first load (`LegacyContinents.cs:1584`): `HazardsFollowBiomeMap` = the world had its own biome map; `EwdBiomeHeights` false; `LavaMap` = `lavamap.png` carried (not for a layer-only world); `BcTerrainKeys` **false** (the exported heights already hold the keys; applying them again would double them); `BcMaps`, `BiomePrecision`, `TwinGuard`, `BcEdgeKey` = Better Continents shaped the world (false for a layer-only world) | as written |
| A raw Better Continents project or export imported into the templates, then a new world | the new world writes all true | all true |

- **Alone it never marks a world "worldgen active"** (`ProfileSync.AloneNoWorldgen`, `ProfileSync.cs:185-187`): every rule acts through another worldgen file (or on the host alone), so a vanilla or
  mismatched client is not kicked from an identity world because the file exists.
- **No tool installs it**: the launcher refuses it (`'maps_worldgen.json' is written by the game when a world is created and is never installed`); Load from Game reads it (the Studio warns when
  a project loaded from an older world would send keys that world ignores). Never edit it by hand to switch a rule on in an old world: its terrain would move under what is built.
- A key or file a world's rules turn off is said once in the log: `<file> NOT USED: this world was made before BetterWorlds 0.11.2 ...` (maps, `Biome precision`), `<key> = <v> is ignored for this
  world (made before BetterWorlds 0.11.2) ...` (terrain keys), `noisestack.json is not used: ...`, `roughmap.png is not used: ...`.
- Not gated, by design: `heatmap.png` and `coldmap.png` apply in every world that has them (any PNG by brightness, an existing world's colour heat map included), the Ashlands water tint (a colour), the
  F7 clash notice, console commands.

### What happens when a world loads

`WorldConfigStore.BeginWorld` classifies the world once per load (host, single player and dedicated server):

| World | Detected by | World folder | Templates copied in | `Isolated` | Design mode |
|---|---|---|---|---|---|
| New | no world folder, no save database | created | once, if `[Worlds] AdoptTemplatesIntoNewWorlds` (default true) | false (true when adoption is off) | **on** |
| Legacy (made before per-world profiles) | no world folder, save database exists | created | once, if `[Worlds] AdoptTemplatesIntoLegacyWorlds` (default true) | false (true when adoption is off) | off |
| Existing | folder with `bw_world.json` | used as is | never again | from the marker | from the marker (absent = off) |
| Hand-made folder | folder without `bw_world.json` | used; marker written with `Origin: "manual"` | no | false | off |
| Better Continents world (valid sidecar, usually v11/v12) | `LegacyContinents.Classify` says LegacyBC | marker only, `Origin: "legacy-bc"` | no | true | off, cannot be switched on |
| Remote client | connected to another server | never written | no | read from an existing local marker | mirrored from the server |

The copy ("adoption") takes each canonical template that exists in the global templates, plus every file a module registered with `RegisterSyncedFile`, plus
`*.cfg` files; `world_layers.json` is never copied. Each copy is an atomic write that keeps a `.bak` of anything it replaces. `world.json` (the size)
is copied only into a **new** world; a legacy world (a save that existed before per-world profiles) never takes it, so it stays vanilla size (see "World size").
**Four more files are adopted by new worlds only**: `roads.json`, `rivers.json`, `clearmask.clear` and the bake layer `placements.bcp`. They shape ground or draw a town, so a world that already existed (played, or from
Better Continents) never takes them from the templates, not even from **Adopt global templates**; put the file in the world's folder by hand. A world marked isolated (adoption off) takes none of them. Log lines to look for:

- `New world '<name>': snapshotted N global template file(s) into profile '<key>'.`
- `World '<name>' was created before per-world profiles (BetterWorlds 1.1.0 or earlier). Adopted the current global templates (N file(s)) ... ONCE ...`
- `'<name>' is a Better Continents world (...). BetterWorlds worldgen stays identity and design mode is off; the world runs on the Better Continents plugin.`

### Dedicated server: the first start

> **Not yet tested in game.**

A dedicated server **creates a new BetterWorlds world by itself**. Valheim makes a world when `-world "<name>"` has no save; BetterWorlds sees "no world folder, no save database", classifies it as **New**, snapshots
the global templates **as they are at that moment** into `worlds/<name>_<uid>/` and starts it in **design mode**. Consequences:

* **Every template must be in place before the first start**: `world.json` (the size), `roads.json`, `rivers.json`, `clearmask.clear`, `placements.bcp`, the maps, the module JSON. There is no second chance:
  `world.json`, `roads.json`, `rivers.json`, `clearmask.clear` and `placements.bcp` are never adopted by a world that exists, and **Adopt global templates** does not bring them either. If you forgot one, make a new
  world (or, for `roads.json` / `rivers.json` / the bake layer, put the file in the world's folder by hand).
* Install with `python3 tools/betterworlds.py --install <export> --target <server>` (templates), or copy the files into `<server>/BepInEx/config/BetterWorlds/`. `[Worlds] AdoptTemplatesIntoNewWorlds` must be true (default).
* **Design mode stays on until an admin ends it.** The server has no screen: an admin joins from a client and presses **Finish design** (F7 > Utilities & Layers > Design mode). Until then the world is editable by
  admins (and a banner nags). Finish it before public play, or the next admin edit changes the world under the players.
* A dedicated server never auto-carves `routes.json`; `roads.json` works there because it is part of generation.
* Check the server log for `New world '<name>': snapshotted N global template file(s) into profile '<key>'.` and, for a bake layer, `Baked placements: the new world took the templates' layer (revision N, M records).`
  If N is 0 or small, the templates were not complete. Stop the server, fix the templates, move the new world's folder and its save (`<world>.db`, `<world>.fwl`) out of the way (move, do not delete) and start again.

### Read precedence

`WorldConfigStore.ReadText / ReadBytes / OpenRead / Exists / ListFiles`, on a host, single player or dedicated server:

1. Per-world-only files (`world_layers.json`, `layer_*.undo`, any name ending `_state.json`) come from the world folder only.
2. Otherwise a file in the **world folder** wins.
3. If the world folder has none: an *isolated* world (reset to vanilla, or adoption was off) returns nothing for any file; a profiled world returns nothing for
   **worldgen** files (so editing a global template can never change an existing world's terrain) and falls back to the **global templates** for runtime files.
4. A Better Continents world returns nothing for worldgen files even if old files exist in its folder.

On a **remote client**: a synced JSON/cfg/txt file is the server's copy only (absent on the server means identity; local files are never used); a synced
binary (PNG, blob) is the file the transfer installed. Unsynced files follow the normal precedence.

A file counts as **worldgen** if the module registered it with `affectsWorldgen: true` (`roads.json`, `rivers.json`, `altbiomes.json`, `altbiomemap.txt`, `clearmask.clear`, the location map files and the map core's
pictures are registered this way); otherwise `world.json`, `lands.json`, `heightmap.png`, `heightmap.cfg`, `biomemap.png`,
`mountains.json` and `oceans_worldgen.json`; otherwise any `.png` or `.cfg`. The bake layer is a **world blob** (kind `bake-layer`), registered as worldgen-affecting for the join, but not frozen: `bw_bake load` changes it in a running world. On a client the server's flag wins. Read limits: 32 MiB as text, 256 MiB as bytes
(`null` plus one warning when larger; use `OpenRead` for big files).

### Writes

`WriteText / WriteBytes` write the world folder (the global templates at the menu): temp file, then replace, keeping the previous version as `<name>.bak`.
`WriteGlobalText / WriteGlobalBytes` always write the global templates. `RemoveFile` renames to `.bak` in the world folder and never deletes. A worldgen file is
**refused while the world is frozen**:

```text
[WorldConfigStore] '<name>' is a worldgen input and this world is frozen. Not written. Use WriteGlobalText/WriteGlobalBytes to save it as a template for new worlds, or unlock live worldgen edits first.
```

`world.json` is frozen harder than every other worldgen file: once a world exists, the store refuses every write to that world's `world.json`, **including in
design mode and with the session unlock** (see "World size").

### Frozen or unlocked (`WorldgenLocked`)

`WorldConfigStore.WorldgenLocked` is true while a real world is loaded, **unless** (a) design mode is on and this machine may edit, or (b) the toggle **Allow live
worldgen edits this session** (F7 Studio > Utilities & Layers > World Profile) is on. The toggle is refused on a remote client and logs
`LIVE WORLDGEN EDITS UNLOCKED for this session: terrain edits will not move already-placed trees, rocks, buildings or locations.` Frozen means: modules ignore a
changed worldgen file, writes are refused, the terrain of an existing world cannot change under its buildings.

### `bw_world.json`

| Field | Type | Values | Meaning |
|---|---|---|---|
| `FormatVersion` | int | 1 | |
| `WorldName` | string | | updated when the world is renamed |
| `Uid` | long | | world uid |
| `Created` | string | ISO-8601 UTC | |
| `Origin` | string | `new`, `legacy`, `manual`, `legacy-bc` | how the folder came to be |
| `Isolated` | bool | default false | true: no file ever falls through to the global templates |
| `ModVersion` | string | the Director's version, `0.11.2` | version that wrote it |
| `BcLegacy` | bool or absent | `[General] BCLegacyMode` at first load | the "BC Legacy" mode frozen for this world |
| `DesignMode` | bool or absent | true for a new world, else false; absent = off | design-mode flag |
| `BcUpgrade` | string | `""` | annotation written by the Better Continents upgrade |
| `WorldSize` | object or absent | absent = not recorded yet; `{}` = the world had no `world.json` | the world's `world.json` as it was when the world first loaded (the record that overrules a missing, edited or late-appearing file); `null` again for a Better Continents world |

```json
{
  "FormatVersion": 1,
  "WorldName": "Nordheim",
  "Uid": 1234567890,
  "Created": "2026-10-18T22:15:03.1234567Z",
  "Origin": "new",
  "Isolated": false,
  "ModVersion": "0.11.2",
  "BcLegacy": false,
  "DesignMode": true,
  "BcUpgrade": "",
  "WorldSize": { "WorldRadius": 40000, "EdgeSize": 500, "Layout": "scaled", "Sectors": "wide" }
}
```

The Director rewrites this file from its own fields. Edit `DesignMode` or `Isolated` by hand only with the game closed. The marker cannot be uploaded by an admin.

### Adopt and Reset (F7 Studio > Utilities & Layers > "0. World Profile (per-world configuration)")

| Button | Effect | Takes effect |
|---|---|---|
| **Adopt global templates** | copies the global templates over this world's files (old ones kept as `.bak`), clears `Isolated` | next time the world loads |
| **Reset world to vanilla** | moves the world's template files into `_reset_backup_<timestamp>/` (never deletes), sets `Isolated` | next time the world loads |

Both are host/admin only, disabled for a Better Continents world, unavailable on a remote client. To change one world: edit the file in its world folder (the
file watcher notices). To change future worlds: edit the global templates (the Studio's exports land there). Editing a template never changes an existing world
unless you press **Adopt global templates**.

## World size

BetterWorlds can make a world larger than Valheim's 10,000 m radius: up to a **radius of 100,000 m (200 km across)**. The size is a worldgen input called
`world.json`, it is chosen **when the world is created**, and it is frozen with the world. The engine is ported from Better Continents (BC10) into the
Director (`modules/BetterWorlds.Director/Core/WorldGeometry/`); the API for modules is in `developer.md`.

> **Not yet tested in game:** every world larger than vanilla. The engine, the layouts, the sector and save-chunk schemes and the clamps are checked with
> offline harnesses and the static patch checker only. Treat the first big world as an experiment on a throwaway save.

### `world.json`

```json
{ "WorldRadius": 10000, "EdgeSize": 500, "Layout": "scaled" }
```

| Key | Type, unit | Default | Clamp | Meaning |
|---|---|---|---|---|
| `WorldRadius` | float, m | 10000 | 2000 to 100000 | Distance from the centre where the land starts to drop away into the edge ocean |
| `EdgeSize` | float, m | 500 | 50 to 2000 | Width of the edge ocean. The world's **total radius** is `WorldRadius + EdgeSize` |
| `Layout` | string | `"scaled"` | `"scaled"` or `"vanilla"` | How the rest of the game's layout follows the radius (below) |
| `Sectors` | string, optional | absent | `"vanilla"`, `"wide"`, `"x16-<N>"` | The sector scheme the world's save is written with. **Written by the Director** when a new world adopts the template, or by the Better Continents upgrade; never by hand (see "Sectors and save chunks") |

- A value that is not finite falls back to its default. A value outside its range is moved to the nearest end of the range. The Director logs **one summary line** when
  anything was clamped.
- The file is absent or unreadable: the world is vanilla (10000 / 500 / scaled). A vanilla size patches nothing: the game runs its own code.
- It is a **worldgen file** and **synced**: it travels inline in the join profile, and a mismatch is a terrain mismatch like any other.
- Derived values (the `WorldGeometry` class): `TotalRadius = WorldRadius + EdgeSize`, `TotalSize = 2 * TotalRadius` (the side of the raster square),
  `LayoutRatio = WorldRadius / 10000` for `scaled` and `1` for `vanilla`, `IsVanilla` (10000 and 500), and `WideSectors` (`TotalRadius > 16350`, the
  limit of the game's own 512 x 512 sector array).
- **Not** the same file as `bw_world.json`, which is the Director's marker for a world folder.

### Created once, frozen after

| Situation | What happens to `world.json` |
|---|---|
| New world | adopted from the global templates when the world is created (if `[Worlds] AdoptTemplatesIntoNewWorlds`), written in its canonical, clamped form (`{ "WorldRadius": R, "EdgeSize": E, "Layout": "scaled" }`). An unreadable template adopts nothing: the world is vanilla size (`The world.json template is unreadable; this new world is vanilla size.`) |
| Legacy world (a save existed, no profile folder yet) | **never** adopted: stays vanilla size, whatever the templates say. The templates are adopted for every other file as before |
| **Adopt global templates**, **Reset world to vanilla** | never touch it: the Director removes `world.json` from the files those buttons copy or move |
| Any world, later | every write to the world's `world.json` is refused by `WorldConfigStore`: `Refusing to write world.json: a world's size is fixed when it is created; world.json only goes into the templates.` That covers design mode, the session unlock, an admin upload, the Live Bridge (`world_size_fixed`) and removing the file. A hand edit while the world is loaded is ignored (`world.json of this world changed on disk; ignored. ...`) |
| The marker's record | the first time a world loads, its `world.json` as it was then is written to the world's `bw_world.json` marker as `WorldSize` (`{}` when the world had none). From then on the record wins over a file that went missing, was edited or is unreadable: the file is restored and an edited one is kept as `world.json.bak` (`world.json of this world says ... but the world was created at ... keeping ... and restoring world.json`) |
| A world loaded **without** a `world.json` | recorded as vanilla size for good (`WorldSize` is `{}`). A file that appears in its folder later is moved to `world.json.bak` and ignored (`A world.json appeared in this world's folder, but the world was created without one (vanilla size). ... ignoring it (moved to world.json.bak).`). An unreadable file at the first load is moved aside the same way and the world is vanilla size |
| A Better Continents world that stays on BC10 | never applied; BC10 lays out its own world (the record is forgotten, so a later upgrade's fresh `world.json` is not overruled) |
| The Better Continents upgrade | the one other writer: it stages `world.json` into the world folder itself (`LegacyContinents`), and the world uses it from its next load. The store also offers `WriteWorldSizeForUpgrade` and `RemoveWorldSizeForUpgrade` (renames the file to `world.json.bak`) for a world that is being upgraded, which the importer does not call |
| Menu and the menu world | always vanilla |
| Remote client | the server's copy, inline in the profile; nothing is written to disk. A server that changes `world.json` during the session is ignored (`The server tried to change world.json during the session; ignored.`) |

A world reads its **own** `world.json` and nothing else: a template can never change the size of a world that exists. In the join profile `world.json` is always inline JSON, never a map blob,
and the server cannot declare it a runtime file.

Studio and launcher: `world.json` may be installed into the **templates only**. A request that puts it in a world is refused with
`a world's size is fixed when it is created; world.json only goes into the templates` (`launcher-and-cli.md`). `GET /api/world` returns it.

> **Warning:** to change a world's size you must make a new world. Do not create or edit `world.json` inside an existing world's folder by hand. The size is part of how the save's objects
> are filed; the Director keeps the size a world was first loaded with, but do not rely on it to undo a mistake.

### Layouts

- `"scaled"` (default). Valheim's own layout is scaled by `LayoutRatio` (BC10's layout group, `LayoutPatches.cs`, switched on only for a world whose size is not vanilla's):
    - the alt-biome grid (vanilla: 2048 points of 12 m): as many 12 m points as cover the world with vanilla's margin, or 8192 larger ones past 42,000 m (`LayoutGrid.cs`; `BiomeGridRebuilder` reads the same numbers);
    - locations: `GetRandomZone`, the placement range of `GenerateLocationsTimeSliced` (10000 m becomes `WorldRadius`), and every location's minimum and maximum distance from the centre (times the ratio; not with Expand World Data);
      beyond 32,500 m a zone's biome area is read at the zone's real centre, because the game keeps it in a `Vector2s` of shorts that wraps past 32,767 m;
    - the game's own biome bands where no biome map decides (`GetBiome`: Swamp 2000 to 6000, Plains 3000 to 8000, Mistlands 6000 to 10000, Black Forest patches 600 to 6000 and all Black Forest from 5000, each times the ratio), the
      Ashlands ring (south) and the Deep North ring (north) with their gaps (ring radius `12000 * Ratio`, centre `4000 * Ratio` from the origin);
    - vanilla water: the lakes the rivers run between (`FindLakes`) and the streams' start points (`FindStreamStartPoint`) are searched for within `WorldRadius`;
    - the minimap (`MinimapScale.cs`, a group of its own): `Minimap.m_pixelSize` is multiplied by `TotalRadius / 10500`, so the texture stays 2048 x 2048 and a 100 km world's pixels are about 115 m.
  The numbers come from one place, `LayoutValues` in `LayoutConstants.cs`, and Oceans' polar rings read them back. **Not scaled**, as in BC10: the terrain's detail (each biome's hills, rocks and noise), the 100 m wobble of
  the bands and rings, the width of the ring gaps (400 m), the 300 m heat gradient of the Ashlands sea, the Deep North's calm sea (the water shader draws it by the game's own 12000 m circle) and the number of streams (3000).
  Ordinary location counts grow with the area (`quantityScale` in `placement.md`).
- `"vanilla"`. Only the edge of the world moves (the ship push-back, the kill zone, the water's edge, the wind, the base-height edge, the Ashlands limit). The
  layout stays where vanilla put it. It exists for worlds upgraded from Better Continents versions before 0.10, which were made that way.
- With **Expand World Size** installed the layout group stays off whatever `Layout` says: Expand World Size lays the world out.

### Lifecycle

| Machine | When the size is applied |
|---|---|
| Host, single player, dedicated server | `WorldConfigStore.BeginWorld` reads the world's `world.json` and calls `WorldSize.Apply` **before** `OnWorldConfigLoaded` is dispatched and before `WorldGenerator` pregenerates. The sector array is switched before the save's ZDOs are loaded |
| Return to the menu | `WorldSize.Apply(Vanilla)`: everything is unpatched |
| Remote client | the profile carries `world.json` inline. The client applies it as soon as the profile is accepted, **before** the server's ZDO stream and before the game starts the world. The client's sector array was made at `ZNet.Awake` with width 512 and is replaced before any ZDO is filed |

The join protocol number is 7 because of this feature (`JoinProtocol.Protocol`): the profile carries the size and the client applies it before the world starts. Server and client must run the same
BetterWorlds. If the client cannot set up the size it refuses the join: `BetterWorlds: this game could not set up the size of the server's world (see the BepInEx log). Reconnect; if it keeps happening, the server's BetterWorlds is probably a different version.`
In the log, `[WorldSize] World size radius <R> m + edge <E> m (<scaled|vanilla>) applied (<reason>).` names who applied it (`world '<name>' (world.json)`, `... (server profile)`, `menu`), and `[WorldSize] Could not switch to ...` is an error: leave the world.

### Sectors and save chunks

The game files every object into one of 512 x 512 sectors (one per 64 m zone, zones -256 to 255, which reach about 16.4 km) and saves objects in chunks of 8 x 8
zones. Everything farther out shares sector 0 and chunk (0, 0), and the chunk number has only 8 bits per axis. The Director therefore gives each world one of three
schemes (`SectorScheme`, `Core/WorldGeometry/SectorScheme.cs`), chosen from the world's total radius (`WorldRadius + EdgeSize`) when the world is created:

| Total radius | Scheme | Sector array | Save chunks |
|---|---|---|---|
| up to 16,350 m | `vanilla`: the game's own, nothing patched | 512 x 512, 2 MB | 8 x 8 zones, the game's numbers |
| up to 65,376 m | `wide`: **exactly BC10's** map (`SectorMap.cs`) | 2048 x 2048 (zones -1024 to 1023, -65.6 km to 65.5 km), about 32 MB of references per machine | 8 x 8 zones; a zone's place on an axis is `(zone + 256) mod 2048`, the game's own chunk numbers inside its sectors |
| past 65,376 m | `x16`: BetterWorlds' extension | linear places (`place = zone + Half`), `N` chunks of 16 zones across, `N` a multiple of 8 from 136 to 248, chosen for the radius: 2176 x 2176 (about 36 MB) for a world just past the threshold up to 3200 x 3200 (about 78 MB) for a 100,000 m radius with the default edge; the largest world (102,000 m total) needs 208 chunks, 3328 x 3328 (about 85 MB) | **16 x 16 zones to a base chunk**, so the game's 8 bits per axis reach 248 chunks (3968 zones, 254 km) |

- The 65,376 m threshold is where a `wide` world still has a sector for every zone its disc touches plus a ring of one zone (`ceil((65,376 + 32) / 64) + 1 = 1023`). Better Continents' own largest world is 65,500 m (radius 65,000 +
  edge 500), so for such a world the radius alone would pick `x16`, which cannot read BC10's chunk numbers: its wide save is recognised by its own chunks (below), and the objects past 65.5 km share sector 0 exactly as under BC10.
- **A wide Better Continents save loads unchanged** after an upgrade, because the `wide` scheme is BC10's, line for line. The game's `ChunkPortal`, chunk (1, 0), is the key portals are saved under; the 8 x 8 zones
  that would share it (zones -248 to -241 by -256 to -249, from 22.1 km out) are kept at chunk (159, 0) instead, where nothing of a world within 65 km reaches. A zone outside the map shares sector 0.
- `x16` chunk count: `zones = ceil((TotalRadius + 512) / 64) + 1`, `chunks = ceil(2 * zones / 16)` rounded up to a multiple of 8, limited to 136 to 248. The 512 m of margin is room for what is pushed past the edge (a ship);
  further out shares sector 0. The rule is frozen: a world made with `x16-N` keeps its `N`.
- The sector array is sized per world, so a 32 km world pays the `wide` 32 MB and not a 100 km world's 78 MB.

#### How a world keeps its scheme

- **`Sectors` in `world.json`.** When a new world adopts the template, the Director writes the scheme it gets into the world's `world.json` as `"Sectors": "vanilla"`, `"wide"` or `"x16-<N>"`, frozen with the file (so a world's
  `world.json` can read `{ "WorldRadius": 100000, "EdgeSize": 500, "Layout": "scaled", "Sectors": "x16-200" }`) and with the record in the marker. Never write it by hand. `WorldGeometry` carries it (`Sectors`, null when the
  member is absent, `WithSectors`), `ToJson` appends it only when it is set, and the sector code uses it when it names a scheme and otherwise lets the radius decide. The Better Continents upgrade writes `Sectors` explicitly
  (`"wide"` when the sidecar carries Better Continents' wide-sectors marker, else `"vanilla"`, never `x16`; see "The Better Continents upgrade" below), and a wide save is also recognised by its own chunk numbers (below).
- **The save proves it.** An `x16` save lists a **marker chunk**, `ChunkIndex(N, 0)` of save size 1, on chunk row 0 (a chunk the game's own planner never makes), with the world's chunk count in its x; it holds no object and the
  first save that writes any chunk adds it. A wide save has chunk numbers past the game's 64 x 64. If the save proves another scheme than the world's size asks for, the save wins for the session
  (`Sectors: this world's save was written with <token> sectors, so it keeps them (world.json and the size say <token>).`).
- **A world that cannot get the sectors it needs is not loaded, and nothing is saved over it** (the game's own load error, `ZNet.m_loadError`). The reason shows on the main menu's connection-failed panel and in the log:
  `BetterWorlds: this world needs <token> sectors (a radius of <R> m), which could not be turned on, so it is not loaded and nothing is saved: <why>` (the host only; a client runs on the game's own sectors, which
  costs it speed and nothing else), `BetterWorlds: the world '<name>' was saved with <token> sectors (its save has a chunk (x, y) of size N), which could not be turned on, so it is not loaded, and nothing is saved over it: ...`,
  and, for an `x16` world whose save has none of the marks, `BetterWorlds: this world is set up for <token> sectors, but its save has none of their marks: it was not written with them ...`. A dedicated server then stops
  (`Sectors: stopping the dedicated server because the world was not loaded (see the error above).`).
- **A save made with the game's own sectors, loaded by a `wide` world, is converted** (BC10's migration, `SectorConversion.cs`). Every object that lies past the game's sectors (filed in chunk (0, 0)) and every non-portal
  object of the zones that were the portals' chunk (1, 0) is marked changed so it is written in a chunk of its own; chunk (0, 0) is rewritten under a new file name if anything lies in its own zones, else it leaves the chunk list.
  Before the first save the game copies the old save (`World.m_createBackupBeforeSaving`: `<world>_backup_<date and time>`). The log says `Sectors: N objects lie beyond the game's sectors ...` and, as a warning,
  `Sectors: this world was saved with the game's sectors and is converted to the wide ones. ... Do not open or save the converted world with a version that has no wide sectors (BetterWorlds 1.1.0 or earlier, or the game alone): it would
  write those objects twice.` A save that already has wide chunks is only looked at, for what an older version wrote over it (`Sectors: chunk (0, 0) of this save holds N objects, but M of them lie in its own zones. ...`).
- **An `x16` save is checked** after the chunks are read: every object must lie in a chunk the list names, and no chunk may hold more objects than the list says. A match logs
  `Sectors: the save's N chunks match the x16-<N> map: all M objects lie in the chunks the list names.`; a clear-cut mismatch is refused (`BetterWorlds: the world's save does not match its x16-<N> sectors (...): it was written
  with other sectors, so it is not loaded and nothing is saved over it. ...`), else warned about.
- Never play a `wide` or `x16` world without BetterWorlds, or with an older BetterWorlds: the game alone files far objects into sector 0, and its first save can duplicate them. A save written with `x16` can only be read by BetterWorlds.

#### What is patched

All in the `sectors` group (switched first, order 100) and **all or none**: a hook that cannot be patched is logged by name (`Sectors: could not patch <hook> (...); the patches of the others are taken off again.`) and the others come off.

- `ZoneSystem.SectorToIndex`, `IndicesToIndex`, `IndexToSector`, `GetZonesChunk`, `GetZoneFromChunk`: prefixes that answer from the scheme.
- `ZDOMan.ResetSectorArray`: the array at the world's size.
- The save planning `ZDOMan.GetSaveClonePerChunk`, `AddObjectsPerChunk`, `DecideChunkSize`: they have the array sizes in their code as constants; the transpilers in `SectorTranspilers.cs` widen them and refuse any instruction
  they do not expect, so a game update or another mod makes the group fail instead of planning a save wrongly. For `x16` a postfix on `GetSaveClonePerChunk` adds the marker chunk.
- `Utils.SmallPosition` (called by `ZDO.Save`) clamps a position to +-20,000 m when only one axis is a whole `short`, so the zone controller object of a zone 512 or more zones out would be saved at 20 km. `SmallPositionPatch.cs`
  ports BC10's fix: the function without the two clamps, so any position that is not exactly two shorts is saved as a full `Vector3`, exact at +-100.5 km and beyond.
- Bound for good and inert unless they have something to do: `ChunkSaveMapping.Load` and `ZDOMan.LoadChunks` (what a save's chunk list proves; the conversion and the `x16` check), the `ZDOMan` constructor and `ShutDown`
  (a session's state) and `FejdStartup.ShowConnectError` (shows why a world was not loaded). When Better Continents 10 itself runs a legacy world, they return at once (BC10 patches the same methods).
- **With Better Continents 10 installed** (it patches the same game methods for its own wide sectors, and both at once cannot work: BC10's transpilers refuse IL that BetterWorlds already rewrote and would then refuse to load a world whose save has
  wide chunks), `SectorBc10Guard` takes BC10's two observers of the game's load (`WorldSectors+MappingLoadPatch` on `ChunkSaveMapping.Load`, `WorldSectors+LoadChunksPatch` on `ZDOMan.LoadChunks`) off while BetterWorlds looks after the session's sectors
  (every world but a Better Continents world that BC10 runs) and puts them back for a Better Continents world. Nothing else of BC10 is touched. It does nothing when BC10 is not installed.
- The sectors only switch while no object is filed: the main menu, a client before the server's objects arrive, a server before its world loads. Otherwise `Sectors: the world's objects are loaded, so the sectors stay as they are (<now>, not <wanted>) until the next session.`
- Log lines: `Sectors: wide sectors: every zone from -1024 to 1023 (to 65504 m) has a sector and save chunks of its own (2048 x 2048 sectors, 32 MB), where the game has 512 x 512.` and, for `x16`,
  `Sectors: x16 sectors (x16-<N>): every zone from <first> to <last> (to <m> m) has a sector, saved in 16 x 16-zone chunks (<W> x <W> sectors, <MB> MB), where the game has 512 x 512`; the `World size:` summary names the group
  as `sectors on (<token>, <W> x <W> sectors, <MB> MB)`.

### Memory and start time

Two tables grow with the world, on **every** machine that generates it (the server and each client):

| What | Size |
|---|---|
| the sector array (previous section) | 2 MB (vanilla), 32 MB (`wide`), about 36 to 85 MB (`x16`) |
| the **alt-biome grid** (`AltBiomeWorldData`: a biome, a height and a sector reference for each point, about 13 bytes a point) | `2 * ceil(1024 * TotalRadius / 10500)` points a side of 12 m, up to 8192; from a total radius of 42,000 m the side stays 8192 and the points grow instead (`12 m * half / 4096`: 28.7 m at 100 km). Vanilla 2048 x 2048 (4.2 million points, about 55 MB); a total radius of 20,500 m: 4000 x 4000 (about 210 MB); 32,764 m: 6392 x 6392 (about 530 MB); 42,000 m and beyond: 8192 x 8192 (67 million points, about 870 MB) |

- The biome grid is built when the world loads (and when a player joins), with one biome and one height evaluation for every point, so a big world takes a long time to start. BC10 measured the same grid design: a 24,500 m radius took
  68 to 85 seconds to start against 28 for vanilla's size, and a 65,000 m radius had not finished after 10 minutes on one core. For a grid that is not vanilla's, BetterWorlds builds the points **on every CPU core** (a prefix on
  `AltBiomeWorldData.GenerateBiomePoints`, `BiomeGridLoad`; the same points as the one-thread loop, tested equal at 16 and 32 km). The log says `[BiomeGrid] Biome grid points built on N thread(s): <grid> in <ms> ms.` The Lands config entry
  `[Worlds] ParallelBiomeGridLoad` (`com.wubarrk.betterworlds.lands.cfg`, bool, default `true`) turns it off, and it also stays off for a vanilla grid, a Better Continents world and another mod's skipping prefix on that method.
  Turn it off only if a world fails to load after `[BiomeGrid] The parallel build of the biome grid failed`. How long a BetterWorlds world of 100 km takes to start is **not yet tested in game**.
- The game's own `GenerateSectors` (a flood fill over every point, one thread, `UnityEngine.Random` for the alt-biome placement) is unchanged and runs on the main thread: offline it took 0.3 s at 2048, 1 s at 4096, 2.7 s at 6340 and about 36 s at 8192
  points a side.
- A design-mode rebuild builds a second grid only when the sectors must be rebuilt (the biome points are compared first and the live grid is kept when nothing could change), so peak memory briefly holds both; a rebuild of an area keeps the points
  outside it from the live grid. The F7 Studio says what to expect before the sector build stalls the game: `Rebuilding biomes... the game pauses for a moment.` (grid up to 2560 points a side), `... the game pauses (the last rebuild took N s).` (after
  the first one), `... the game pauses for a few seconds.` (up to 4608) and `... the game pauses, on a world this big for 10 to 60 seconds.` The whole disc of a 100 km world is 7.7 million zones (84,545 at vanilla size, 823,201 at 32.8 km), so any
  whole-world edit is a global edit (more than 400 zones) in a large world.
- Terrain files add to it: a 8192 x 8192 16-bit heightmap decodes to 128 MB, and the decoder refuses more than 400 MiB.

### Float precision

Positions are floats. Up to 65,536 m the resolution is about 4 mm, from there to 131 km about 8 mm (Unity itself advises staying within 100 km). This is an accepted risk
for worlds up to 100 km. The Director logs once per session, at the first `Apply` with a total radius over 65,000 m: `[BetterWorlds] World size: this world reaches past 65 km, where a float position is only precise to about 8 mm at the far edge (movement, physics and terrain seams may show it; not yet tested in game).` Whether movement, physics and building stay good that far out is **not yet
tested in game**.

### Expand World Size and Expand World Data

Behaviour follows BC10 (`Core/WorldGeometry/ExpandWorldCompat.cs`). Both mods are found by plugin GUID (`expand_world_size`, `expand_world_data`) at the moment of asking.

- **Expand World Size installed.** It sizes and lays out the world itself, so the layout group stays off: `WorldSize.Apply` hands every group a geometry whose layout is not scaled (ratio 1), whatever `world.json`
  says, and only the edge (and the sectors) follow `world.json`. Both mods move the same edge constants and whichever patch runs first wins, so keep Expand World Size's World radius and World edge size
  equal to `world.json`'s; the log says so, as a warning when they differ. Expand World Size's World Stretch must stay 1: another value magnifies the maps (logged once). BetterWorlds reads Expand World Size's
  configuration by reflection, because Expand World Size only calls a plugin whose GUID is `BetterContinents`.
- **Expand World Data installed (without Expand World Size).** The Ashlands-limit group tells it the world's radius and total radius (stretch 1) through `ExpandWorldData.WorldInfo.Set` whenever it
  switches, including back to vanilla's. BetterWorlds does not scale location distances itself then (Expand World Data keeps its location data in fractions of the radius). With Expand World Size also installed,
  Expand World Size tells Expand World Data and BetterWorlds does not.
- `quantityScale` (`placement.md`) is off whenever Expand World Data is installed.
- **Expand World Data biomes on the biome map** (0.11.2, `terrain.md`): `biomemap_names.json` lists them by name; each machine asks its own Expand World Data for the bits at run time (and again when
  it rebuilds its names). **Only a client WITHOUT Expand World Data is refused** when the world's legend names EWD biomes, even with `RequireMatchingClients` off (`ProfileSync.PumpMapRefusal`,
  `Core/ProfileSync.cs:791-797`, does not ask it): the join fails with
  `BetterWorlds: the world file 'biomemap_names.json' from the server could not be loaded on your machine: this world's biome map uses Expand World Data biomes (<names>) and Expand World Data is not installed on your machine. Install the same Expand World Data as the server. ...`
  (`EwdBiomeLegend.ClientRefusal`, `Director/Core/Ewd/EwdBiomeLegend.cs:266-271`, through `MapDecodeFailure`). A client WITH EWD gets the server's `expand_biomes*.yaml` through EWD's own sync, so a name
  it does not know is one the server does not know either: it warns as the host does (`biomemap_names.json names biome(s) Expand World Data does not know: <names>. Their colours on biomemap.png read
  as no opinion (black) until its expand_biomes*.yaml has them.`) and plays on. Those colours read as no opinion on every machine.
- **`maps_worldgen.json`** (0.11.2): the rules a world was created with. See "maps_worldgen.json: the rules a world was created with" above. A client applies exactly the server's rules, with the
  server's `heightmap.cfg`, `roughmap.png` and `noisestack.json`, so the Better Continents terrain keys shape its terrain as they shape the host's.
- The Director logs what it decided once per distinct decision, for example `Expand World Size is installed: it lays out the world itself, so the layout of radius 40000 m + edge 500 m (scaled layout) (x4) is not
  applied by BetterWorlds; only the edge follows world.json.` and `Expand World Data is installed: BetterWorlds tells it the world size (radius <R>, total <T>) and does not scale the location distances itself ...`

### The Better Continents upgrade

The upgrade writes the world's `world.json` from Better Continents' own World Size and Edge Size. `Layout` is `"scaled"` for worlds Better Continents made since 0.10 and
`"vanilla"` for older ones. Wide sectors no longer block a faithful upgrade, because the BC10-compatible scheme loads the wide save as it is. Alt biomes (as a planted
map), the fine heights, forest map, heat map, cold map (from the export's `sources/`, with its `Coldmap Scale`), the sampled lava (`lavamap.png`) and the baked layer (with BetterBakes installed) are carried over,
since 0.11.2 also the paint, moss, terrain, spawn and vegetation maps with their legends, the location exclusion mask, `Biome precision`, `Map Edge Drop-off = false` (the edge checks go: `BcEdgeKey`) and the
Expand World Data biomes of the biome map (`biomemap_names.json`), and
the upgrade writes the world's `maps_worldgen.json` from what Better Continents did with it (`better-continents.md`); the `world.json` the upgrade writes has `"Sectors": "wide"` or `"vanilla"`, never `x16` (`better-continents.md`).

### Where the size shows

- F7 Studio > Utilities & Layers, "0. World Profile": `World size: radius <R> m + edge <E> m (<scaled|vanilla>)`, and under it a grey line `Sectors: <scheme>, <W> x <W> sectors, <MB> MB` (empty for the game's own sectors; `, by the save` when the save forced the scheme). Read only.
  At the main menu, where no world is loaded, a grey line says what a **new** world would get: `New worlds: radius <R> m + edge <E> m (<layout>). A world's size is fixed when it is created.` or
  `New worlds: vanilla size (no world.json in the templates). ...`.
- The Utilities tab also shows one line each for the **baked layer** (`World baked layer: revision N, M records in K zones`), the **roads** (`Roads: ...; field ready`), the **maps** (big, tiled, fine, forest, heat, location),
  the **ground paint** sources and the **heat** map, the alt-biome engine state (`Alt biomes: ...`), the weather status (`WeatherApi.StatusLine`) and, if it happened, a line saying that a **world-size patch failed**. The Better Continents
  upgrade panel has a **Carry alt biomes** checkbox with the text of what is lost (`better-continents.md`).
- The F7 **Import project / studio bundle** (Utilities & Layers) puts a project's or bundle's `world.json` into the **templates** (clamped, canonical); when a project has a `heightmap.cfg` with `World Size` / `Edge Size` but no `world.json`, it makes one from them
  (`scaled`; `vanilla` for a Better Continents v11 project; note `world.json made from the maps' cfg: ...`). The report adds `The world size (world.json) applies to NEW worlds only: a world's size is fixed when it is created.` The importer also takes `roads.json`, `rivers.json`, `altbiomes.json`, `altbiomemap.*`, `heightmap-fine.png` (only beside its heightmap), `forestmap.png`, `heatmap.png`, `coldmap.png`, `lavamap.png`, `roughmap.png`, the location map, `clearmask.clear` (header checked) and `placements.bcp` into the templates, and a
  Better Continents export folder's location pins are placed on the corner grid; a raw Better Continents project (its own BepInEx config, no `export.cfg`) whose cfg leaves out
  `Mountains Allowed At Center` gets `Mountains Allowed At Center = false` written (BC10's meaning of a missing key), and since 0.11.2 `Map Edge Drop-off = true` too, so the new world made from it applies its terrain keys as BC10 did; the report says `roads.json, rivers.json go to NEW worlds only: a world that exists keeps the ground it was generated with ...`.
  Since 0.11.2 it also takes Better Continents' other maps (from the folder or its `sources/`), turns `biomemap.txt` into `biomemap_names.json` (recolouring a picture in custom colours), writes the cfg's
  alt-biome keys into `altbiomes.json`, fills the cfg from heightmap.png's record, and ends its report with `Better Continents: ...` (what it did); the console command `bw_import` does the same at the
  main menu, in single player, on the host, and (typed on a client of any server) on that server for an admin (`better-continents.md`, `launcher-and-cli.md`). A **complete design** (`heightmap.png` + `heightmap.cfg`, or a
  noise-only `noisestack.json` + `heightmap.cfg`, as a preset) puts aside as `<name>.bak` every template map it does not bring (`ProjectImporter.DesignOnlyTemplates`: `roughmap.png`, `heatmap.png`,
  `coldmap.png`, `lavamap.png`, `noisestack.json`, `forestmap.png`, the spawn / vegetation / paint / moss / terrain maps and legends, `no_spawns_mask.png`, `nospawns.png`; a noise-only import also
  `heightmap.png`, `heightmap-fine.png`, `biomemap.png`, `biomemap_names.json`) and names each in its report (`The earlier <name> in the templates belonged to <why>; it was put aside as <name>.bak.`),
  as the launcher's Send to Game drops them.
- Studio: **New World** radius and the hub's **Radius** badge; `heightmap.cfg` and `world.json` carry the same numbers. When `heightmap.cfg` lacks `World Size` or `Edge Size`,
  the world's `world.json` values are used instead of 10000 and 500.

### Verify

1. `python3 -m json.tool <world folder>/world.json` parses; the three values are inside the clamps.
2. The world folder's `world.json` was copied at creation: its size matches the template that was in `BepInEx/config/BetterWorlds/` when the world was created.
3. The F7 line shows the same numbers. On a client, join the server: the line shows the server's size, and the client log shows the size applied before the world starts.
4. Try to write a world's `world.json` (design mode on): the store must refuse it and the file must be unchanged.

## Design mode

### Flags and defaults

Design mode is stored per world in `bw_world.json` (`DesignMode`). A new world starts **on**; legacy, hand-made and Better Continents worlds start **off**. A remote
client mirrors the server (profile at join, then `BetterWorlds_DesignState` messages). `DesignMode.Active` = flag on, not a Better Continents world, a world loaded.
`DesignMode.CanEdit` = `Active` and `StudioAuthority.CanEditWorld`.

A world upgraded from Better Continents keeps `DesignMode: false` after the upgrade (press **Resume design** if you want live editing) and its `BcLegacy` is frozen
from `[General] BCLegacyMode` the first time it loads as an ordinary world: with `BCLegacyMode = true` the Lands and Mountains modules stay inert for that world.
Keep `BCLegacyMode = false` in the BepInEx config when you first load an upgraded world.

### Finish design and Resume design

F7 Studio > Utilities & Layers > panel **Design mode**: buttons **Finish design** (enabled when you can edit and design mode is on) and **Resume design** (enabled
when you can edit and it is off).

- **Finish design** freezes terrain, biomes and water (`Design finished: worldgen is frozen.`), writes the marker, tells every BetterWorlds client, closes every open
  confirmation card and forgets the zones you already confirmed.
- **Resume design** reverses it (`Design mode resumed: worldgen can be edited live again.`).
- A remote admin's click is only a request; the server checks the sender (below) and decides.
- On a Better Continents world the panel is not drawn and `SetActive` logs `This is a Better Continents world; design mode is not available for it (upgrade it to v13 first).`

The panel also shows `Last result: <status>` and, on the machine that runs the world, the zone-regeneration lines (`Zones: ...`, `Last regeneration: N zone(s)
regenerated, M skipped (...)`, `N location(s) moved to fit the new terrain: Name (12 m), ...`).

### How an edit reaches the world

A module writes its worldgen file (allowed for editors in design mode), republishes its own snapshot, then calls
`DesignMode.NotifyWorldgenChanged(module, files, areaXZ)` (`areaXZ` = world rectangle, `null` = everywhere). External edits to a synced file in the world folder
(a text editor, the Studio's Send to Game) are seen by the file watcher and enter the same pipeline **without an area**, **without regeneration** and **without an
offer**. Edits are coalesced: a run starts 0.35 s after the last notification (at most 2 s after the first); areas are united, any `null` makes it whole-world.

Pipeline order on the machine that runs the world (host, single player, dedicated server):

| # | Step | Detail |
|---|---|---|
| 0 | wait | until a world is up (never dropped) |
| 1 | check | the area plus 64 m is previewed (`ZoneRegenerator.Preview`) for zones with player builds; unconfirmed ones hold the run behind **card 1** |
| 2 | push | every joined, authenticated BetterWorlds client receives the changed files (`BetterWorlds_DesignUpdate`) |
| 3 | biome grid | `BiomeGridRebuilder.RebuildAsync` for the area plus 192 m, after the vanilla grid is built (waits up to 120 s) |
| 4 | terrain | `RebuildScheduler.RequestArea` for the area plus 64 m: loaded chunks nearest first, then the distant ring |
| 5 | zone regeneration | `ZoneRegenerator.Request` with `InvalidLocations.Relocate`, only for a **bounded area of at most 400 zones**; with `[DesignMode] Debug Reset Command` set, that console command runs instead (below) |
| 6 | report | `DesignMode.Status` becomes the summary; event `DesignMode.Applied` |

Which steps run depends on what changed. An edit is described by one **or several rectangles** and counted by the zones they touch, so a long river or a road network (a list of corridor pieces)
is a normal edit (regenerated for its corridor) and not a "global" one. **Roads and rivers do not rebuild the biome grid**; the **forest map rebuilds neither biomes nor terrain**; editing
`clearmask.clear` alone skips the biome and terrain steps and goes straight to zone regeneration. After an edit of more than 4 zones the minimap's world map is drawn again. A design preview's zone arithmetic
follows the world (`ZoneRegenerator.ZoneMin` / `ZoneMax`), and a whole-map regeneration uses `GeneratedZonesIn(null)`. The Live Bridge teleport limit is 102500 m.

**Debug Reset Command** (0.11.2, Better Continents' setting): `[DesignMode] Debug Reset Command`, empty by default, on the machine that runs the world. Empty: step 5 (and every regeneration
an offer or a card starts) is BetterWorlds' own. A console command written there (for example another mod's zone reset) runs **instead of** every zone regeneration design mode would do; the Status says
`ran the Debug Reset Command '<command>' instead of the zone regeneration` and the log `[DesignMode] <reason>: ran the Debug Reset Command ...`. A command that fails is said and nothing else runs.
`bw_zonesreset` and the Locations tab's buttons are not design mode and keep the regenerator.

Steps 3-4 time out after 180 s each. A timeout or failure (biome rebuild returned false, grid not ready after 120 s) stops the pipeline: **nothing is
regenerated on stale terrain**, Status reads `FAILED: <reason> - <what was done>`, and `DesignMode.Failed` fires instead of `Applied`. A biome failure still runs
the terrain step. A client runs steps 3-4 only, for the area of each update it received.

### Confirmation cards

Both cards appear in the Studio strip under the F7 Studio header (every tab). With the Studio closed the cursor is locked, so the HUD shows one-line reminders
only; open the F7 Studio to click.

**Card 1: "This edit reaches player builds."** Shown before the edit is pushed or rebuilt, for any edit whose area plus 64 m contains zones with player builds, wards,
beds, portals, tombstones or **baked buildings** (the text says `player builds or baked buildings`), or zones sharing a location with such a zone that you have not confirmed. Text:
`N zones with player builds are in the edit area: terrain there changes but nothing is regenerated, so builds may float or sink.` plus the zone centres in world X, Z.

| Control | Effect |
|---|---|
| checkbox **I understand: the terrain there changes and the builds may float or sink** | must be ticked to enable Apply |
| **Apply the edit** | the edit goes through; these zones are remembered for the design session |
| **Cancel the edit** | the pending edit is dropped (`edit not applied to the running world (cancelled); the files were already changed on disk`) |

There is no default answer: nothing proceeds until you click. While the card is open **every later edit waits behind it**. On the host a cancelled edit's file stays
changed on disk (the module already wrote it) and takes effect at the next load unless you restore it; for a remote admin the staged edit is rolled back.

**Card 2: the regeneration offer after a global edit.** An edit with no area, or more than 400 zones, rebuilds terrain only and then offers the regeneration with
an estimate (zones, objects, time from the regenerator, zones that would be left alone, locations that would move):

| Button | Effect | Default |
|---|---|---|
| **Rebuild terrain only (done)** | nothing is regenerated | **default** |
| **Regenerate loaded zones only** | regenerates zones currently loaded (needs at least one) | |
| **Regenerate the whole world** / **Regenerate the whole area** | every generated zone in the area; zones with player builds are still skipped | needs the checkbox **I understand: this resets the natural objects of up to N zone(s) and sends their removal to every player** |

If the estimate could not be made the card says `A regeneration cannot be estimated right now: <reason>` with **Check again** (host only). Zones with player builds
are skipped by every choice (`ProtectRadius` defaults to one zone, so zones next to builds are skipped too).

### Banner and HUD

While design mode is on, you can edit, and other players are connected (host/server: a ready peer that is not an admin; client: more than one player), the F7 Studio
shows **World is still in design mode** with a **Finish design** button on every tab. With the Studio closed the HUD shows at the top centre:
`World is still in design mode with other players connected - F7 > Finish design.` (the key shown is your `[Studio] ToggleKey`), plus
`Design edit waiting: it reaches zones with player builds. Press F7 to confirm or cancel it.` and
`Terrain rebuilt. Press F7 to choose whether the objects are regenerated too.` when those cards exist.

### Status texts (`DesignMode.Status`, "Last result")

`idle` | `edit received, rebuilding soon...` | `waiting for the world to load...` | `checking the edit area for player builds...` | `waiting for your confirmation: zones with player builds are in the edit area` | `waiting for the biome grid to be built...` | `rebuilding the biome grid...` | `rebuilding terrain (N chunk(s))...` | summary `biome grid rebuilt, N terrain chunk(s) rebuilt, M zone(s) queued for regeneration` | `FAILED: <reason> - ...` | `zones: <regeneration report>` | `terrain rebuilt; objects were left as they are` | `inactive (Better Continents owns this world's terrain)`.
A remote admin also sees `uploading N file(s) to the server...`, `the server applied the edit; it is being pushed to everyone`, `the server did not take the edit; it was undone here: <why>`, `nothing to upload: the edit changed no file this game could stage`.

### Runtime files and default storms

Non-worldgen inline files (for example `weather.json`, `routes.json`) are not part of the design pipeline. When one changes on the server it is pushed to connected
players as a live file update (debounce 0.6 s, at most 480 KiB packed; larger files reach a player only when they reconnect). A default install of the Weather
module already has `DynamicSquallsEnabled: true`, which generates two procedural storm cells from the world seed when no `Squalls` are authored; they are runtime
behaviour, not an edit. Worldgen or map files changed while design mode is off are **not** pushed: the server logs
`'<name>' changed while players are connected. World data is frozen for the session: connected players keep the version they joined with and must reconnect to get the new one.`

## Who can edit

| Situation | World edits | Config edits |
|---|---|---|
| main menu, single player, host of a listen server, dedicated server | yes | yes |
| remote client that is an admin (`ZNet.LocalPlayerIsAdminOrHost()`) | yes, through the server | only while design mode is on |
| remote client, not an admin | no | no |
| admin list unreadable on a client | no (fails closed) | no |

A refused action shows `Admin/host only: <action>` and logs `[StudioAuthority] Denied '<action>' (not host or admin).`

### Admin edits from a client

Everything below is enforced **on the server**, whatever the client says:

1. **PeerInfo gating.** `BetterWorlds_DesignSet`, `BetterWorlds_UploadBegin` and `BetterWorlds_UploadPacket` are honoured only from a connection whose vanilla
   PeerInfo succeeded (`ZNetPeer.IsReady()`). Before that the connection is anybody; the server answers `the connection has not completed the game's own login yet`.
2. **Admin list.** The peer must be an admin: `only server admins can edit the world`.
3. **Crossplay.** A PlayFab (crossplay) connection's host name is the id the client sends itself, so it can be claimed by anyone. Such connections are refused by
   default: `admins connected through crossplay cannot edit worlds on this server ([Multiplayer] AllowCrossplayDesignAdmins is off)`. With
   `[Multiplayer] AllowCrossplayDesignAdmins = true` the platform's own check must also pass, else `the platform has not confirmed this crossplay player's identity`.
   Steam connections are always allowed once joined.
4. **Staging and base.** The admin's module writes are kept as the admin's own view and uploaded (after the module reports the change, or automatically after 0.8 s
   without regeneration). Each file carries its SHA-256 and the SHA-256 of the server copy the edit started from.
5. **Conflicts.** If the server file changed meanwhile the upload is refused: `another editor changed <file>; your change was undone and the current version loaded`;
   the server pushes its copy back and the admin's staged edit is rolled back (modules re-read, local rebuild queued).
6. **All or nothing.** The files are written as one batch; a failure writes nothing (`the server could not write the files: ...`).

| Upload limit | Value |
|---|---|
| files per upload | 1-64 (0 only for a regeneration request) |
| one PNG / one json, cfg or txt | 64 MiB / 8 MiB |
| total per upload | 128 MiB |
| uploads per minute per player | 20 |
| refusals answered per minute per player | 6 (more are ignored silently) |
| stalled upload | dropped after 60 s without a packet |
| allowed names | a registered synced file or a canonical template; extensions `.json .png .cfg .txt`; never `world.json` (a world's size is frozen), `bw_world.json`, `world_layers.json`, `layer_*.undo`, `*_state.json` |
| JSON content | an object; finite numbers within +/-1e9; at most 64 levels and 400,000 values; strings under 1 MB |
| PNG content | valid chunks and CRCs; at most 16384 x 16384 px (`PngValidator.MaxDimension`); role table below; the 400 MiB decoder ceiling for the pictures still decoded whole (`altbiomemap.png`, `terrain_delta.png`), while `heightmap.png`, `biomemap.png` and every map registry file are read row by row (their stated size must fit the data instead) |

PNG role table: `heightmap.png` gray 8/16, RGB 8/16, gray+alpha 8/16, RGBA 8/16; `biomemap.png` RGB 8, RGBA 8, gray 8, palette 1/2/4/8-bit;
`terrain_delta.png` **gray 16-bit only**, at least 2 x 2 px; `altbiomemap.png` as `biomemap.png` plus gray+alpha 8. The map registry's rows (`MapFiles.cs`): `heatmap.png`, `coldmap.png`, `lavamap.png`,
`roughmap.png`, `mossmap.png`, `forestmap.png`, `no_spawns_mask.png` / `nospawns.png` any grey (8/16), grey+alpha, RGB, RGBA (8/16) or palette picture (read by brightness);
`spawnmap.png`, `vegetationmap.png`, `paintmap.png`, `terrainmap.png` RGB / RGBA (8/16), palette, grey (8/16), grey+alpha (read as colours, 16-bit reduced to 8); `heightmap-fine.png` grey 8 only;
`locationmap.png` RGB / RGBA / palette / grey 8 (16-bit colour reduced). Other `.png` names accept any valid PNG within the limits.
A batch that fails half way is rolled back: since 0.11.2 the rollback renames each previous file back (`WorldConfigStore.MoveOver`, five tries), so a server reading the file at that moment can no
longer keep half the new files; one it still cannot put back is logged as an error naming the file and its `.rb` copy (`... could not be written (...) and was NOT fully rolled back: ... Copy each previous
content back over its file by hand (with the server stopped), or upload the edit again.`), and the admin's answer says `... file(s) could not be put back (see the server's log)`.

Regeneration over a global or large area from an upload needs the admin's explicit confirmation flag: `regenerating objects over this area needs the editor's confirmation`.
The server asks the admin the same two questions as the host (card 1 before applying; card 2 after its rebuild, as `BetterWorlds_RegenOffer`).

> **Not yet tested in game:** admin uploads, the server-side gate and the conflict handling have only run offline.

### Console commands

Type them in the F5 console. None is a cheat (no `devcommands`), except that a few alt-biome words need `devcommands` on a client. **Admin remote commands reach a dedicated server and answer back
(0.11.2):** a command an admin types on a client that must run where the world is goes to the server (`ZNet.RemoteCommand`); the server checks `adminlist.txt` (`You are not admin` otherwise), runs it in
its own console, and every line of the answer comes back to that admin's console (`ZNet.RemotePrint`, `Core/ConsoleRoute.cs`). The game logs `Remote admin '<id>' executed command '<line>' remotely.`;
the answer lines themselves reach the server's log only for `bw_import` (`[ProjectImport]`), `bw_cache` (`[WorldCache]`), `bw_export` / `bw_savepreset` (`[Export]`), `bw_twins` (`[VegetationTwins]`) and `bw_bake`
(the `MapsConsole` commands and `bw_altbiomes` print to the console only; `bw_ground_bench` adds its own `[Maps]` line). Three ways a command gets there:

- **Server-only commands** (`onlyServer` + `remoteCommand`, every admin `MapsConsole` command): the game itself forwards them from a client. Valid only where the world runs: at the main menu they
  answer `'<command>' is not valid in the current context.` Before 0.11.2 `bw_pins`, `bw_zonesreset` and `bw_dungeon` ran on the admin's own client and refused there (the game's void `ConsoleEvent`
  constructor does not turn `onlyAdmin` into `OnlyServer`, and the game forwards only a command that is invalid on the client; `developer.md`, "The console-command trap").
- **Commands that send themselves** (valid everywhere, the main menu included): `bw_import` (on any client every verb but `help`), and the `server ...` word of `bw_cache`, `bw_export`, `bw_twins`,
  `bw_bake`, plus `bw_altbiomes rebuild`. Each says so first, then the server's answer follows: `bw_import` and `bw_cache` print `Sent '<line>' to the server (admins only)...`; `bw_export server
  status|cancel` prints `Sent '<word>' to the server (admins only); its answer comes back here and goes to its log.` and `bw_export server <options>` `Asked the server to export its world (admins only). ...`;
  `bw_twins server` and `bw_bake server` print `Asked the server (admins only); its answer comes back here and goes to its log.`; `bw_altbiomes rebuild` prints `bw_altbiomes rebuild: sent to the server
  (it rebuilds its grid; every client already builds the same one from the same files).` (`bw_water clearbeds` reaches the server through its own RPC, not the console: `bw_water clearbeds: sent to the
  server (admins only); the answer arrives here`.)
- **Everything else runs where it is typed** (and refuses there when it needs the world's machine).

| Command (alias) | Words and arguments | Where it runs, who may | Design mode | Prints |
|:--|:--|:--|:--|:--|
| `bw_maps` | (none) \| `info` | where typed; anybody | no | the map status (map config and square, `worldgen rules (maps_worldgen.json): ...`, the Better Continents terrain keys line, the edge, forest, High Terrain, decode failures, map tiles); `info` adds every `heightmap.cfg` key BetterWorlds reads, as this world has it (`bc info`) |
| `bw_ground` (0.11.2) | (none) | where typed; anybody | no | the paint, moss and terrain maps and the biome precision of this world (the `[Maps]` lines) |
| `bw_ground_bench` (0.11.2) | `[zones per side, 1-9, default 3] [x z]` | server-only (an admin's client sends it); the centre is the local player, else (0, 0), unless `x z` | no | `bw_ground_bench: N zone(s) round (x, z); precision now P.`, the median ms of a terrain build, of precision 5 (49 points) and 31 (1089 points) sampling and the per-vertex cost; one `[Maps] bw_ground_bench: ...` log line |
| `bw_noise` (0.11.2) | `info [full]` \| `reload` \| `help` | server-only | `reload` only (`this world's terrain is frozen. Turn on design mode ...`) | the stack, the world seed, each layer's seed and ranges, the notes; `full` every field |
| `bw_pins` | `status` \| `list` \| `apply [force]` \| `locs` \| `bosses` \| `show [names]` \| `hide [names]` (the last four new in 0.11.2) | server-only (admin) | no | the location map's last pass; `locs`: `Placed <n> <Name> locations`, a total, `WARNING: No <boss> generated`; `bosses` / `show` / `hide` need a map on that machine: `The location pins go on this machine's map: run it in single player or in the host's own game (a dedicated server has no map).` (`placement.md`) |
| `bw_zonesreset` | `dungeons` \| `crypts` \| `<name, wildcard or @group> [all]` | server-only (admin) | no | `Zone reset #N requested for M zone(s) of <what> ...` (`placement.md`) |
| `bw_dungeon` | `list [table\|game\|near [x z]]` \| `status <id\|nearest>` \| `reset <id\|nearest\|due> [force]` \| `clock <id\|nearest> now\|<hours>` \| `place <name> <donor> <x> <z> [persist]` \| `pause` \| `resume` \| `reload` \| `report` | server-only (admin) | no | `dungeons.md` |
| `bw_import` (`bc_import`, 0.11.2) | `list` \| `presets` \| `<number>` \| `newest` \| `<folder>` \| `status` \| `help` | main menu, single player, host: there; **on a client of any server it is sent to the server** (`Sent 'bw_import <rest>' to the server (admins only): it imports into the server's templates, and its answer comes back here.`) | no | the folders, newest first, then Better Continents' four presets; `Imported '<name>' (v<n>): wrote N file(s) to the global templates (...). Better Continents: ...` (`launcher-and-cli.md`) |
| `bw_export` (`bc_export`, 0.11.2) | `[size] [options]` \| `status` \| `cancel` \| `server <options \| status \| cancel>` \| `help` | where typed; any player unless the server's `[Export] Allow Export` is off; `server` sends it to a dedicated server (admins) | no | `world-export.md` |
| `bw_savepreset` (0.11.2) | `bw_export`'s words | = `bw_export` (Better Continents' `bc savepreset`) | no | as `bw_export` |
| `bw_cache` (`bc_cache`, 0.11.2) | `export [world]` \| `import <file or folder>` \| `list` \| `server <export \| list \| import <path on the server>>` \| `help` | where typed; anybody (it only writes its export folder and adds to its own cache); `server` sends it (admins) | no | export / import run in the background: `<name> export: writing N map(s) and blob(s) of '<world>' in the background; the answer follows.` / `<name> import: reading <path> in the background; the answer follows.`, then the result; one job at a time (`<name>: an export or import is still running; try again when it has answered.`) |
| `bw_twins` (`bc_twins`, 0.11.2) | `[radius 0.1-5]` \| `remove [radius]` \| `remove confirm [radius]` \| `server ...` \| `help` | counting: where typed (a client counts around it); removal only where the world is (`removal runs where the world is. Ask the server: bw_twins server ...`) | no | the count of twins; `remove` what it would delete; `remove confirm` deletes 1000 a frame (`placement.md`) |
| `bw_altbiomes` | `here` \| `names [filter]` \| `hash` \| `list [filter]` \| `info` \| `show [filter]` \| `hide` \| `export` \| `overrides` \| `rebuild` \| `set <alt\|pattern\|*> <field> <value>` \| `clear [alt\|pattern\|*]` \| `reroll [seed]` \| a value word `mode`, `grid`, `seed`, `chance`, `amount`, `regionscale`, `distancescale`, `thickness`, `meanheight`, `neighbourfix` `[value]` | where typed; `list`, `info`, `show`, `export` need `devcommands` on a client; `rebuild` is sent to the server | the edits (a value word with a value, `set`, `clear`, `reroll`) and `rebuild`: design mode only (`altbiomes.json is frozen with the world: turn on design mode ...`) | `alt-biomes.md` |
| `bw_minimap` (0.11.2) | `clouds` \| `scr [size 256-8192, default 2048]` \| `help` | where typed; needs a map (`there is no map here (load a world; a dedicated server has none).`) | no | `Map clouds off/on.`; `Saving the map, N x N px...` into `<save folder>/BetterWorlds/screenshots/<world>-<time>.png` |
| `bw_roads` | `status` \| `check [n]` \| `sweep [confirm]` \| `rebuild` \| `import <uo\|valtima\|routes\|roads> <file> [streets] [replace]` | where typed (the void constructor: an admin's client runs it on its own copy) | `import` needs design mode, or on the host the live unlock (`RoadState.CanEdit`, `Routes/Roads/RoadState.cs:295-305`) | `placement.md` |
| `bw_water` | `here` \| `at` \| `list` \| `remove` \| `depth` \| `streams` \| `clearbeds` \| `drain` \| `bake` \| `reload` \| `info` | where typed; changes refused on a client (`bw_water: the lakes are the server's; run this on the server (or host) console`) | lake edits as `water.md` | `water.md` |
| `bw_bake` (`bc_bake`) | `help` \| `info` \| `stats` \| `hide` \| `show` \| `list` \| `check` \| `load` \| `undo` \| `export` \| `orphans` \| `drop` ... \| `server ...` | where typed; `server` sends it (admins) | no | `bakes.md` |
| `bw_bcupgrade` | `status` \| `start [2048\|4096\|8192\|16384] [confirm] [clipok] [noalt]` \| `revert` \| `cleanup` | where typed; host or single player (a client: `only the host (or a single-player game) can upgrade a world`) | no | `better-continents.md` |

The aliases `bc_import`, `bc_export`, `bc_cache`, `bc_twins`, `bc_bake` are registered only while Better Continents (plugin GUID `BetterContinents`) is **not** loaded (`bc_import`, `bc_cache`,
`bc_export` and `bc_twins` also only when no other mod holds the name, `ConsoleRoute.NameFree`; `bc_bake` checks only for Better Continents); with it, `bc_*` is Better Continents' own command. A client's `bc_import` is forwarded to the server as `bw_import`.

- Better Continents' `bc` words that have a BetterWorlds answer: `bc info` = `bw_maps info` (the status and every heightmap.cfg key the world reads), `bc clouds` = `bw_minimap clouds`, `bc scr [size]` =
  `bw_minimap scr [size]` (the large map as a PNG in `<save folder>/BetterWorlds/screenshots`), `bc savepreset` = `bw_savepreset` (= `bw_export`: a world's settings are kept as a project folder),
  `bc ab ...` = `bw_altbiomes ...` (`alt-biomes.md`), `bc_cache` = `bw_cache`, `bc locs / bosses / show / hide` = `bw_pins ...`, `bc regen` = design mode's regeneration or `bw_zonesreset`.
  Not added, because BetterWorlds does the job another way: `bc mapds` (BetterWorlds redraws the minimap at the game's resolution after a design edit; the downscaling swaps the minimap's textures and
  throws away the player's explored map), `bc reload` (in design mode the file watcher reloads a changed map and sends it to everyone; outside design mode a world keeps its maps), the value groups
  (`bc g h r b ...`: BetterWorlds edits the files, in the Studio or by hand, in design mode).

## Multiplayer: join protocol 9

The server and every client run the same BetterWorlds plugins. The join protocol number is `JoinProtocol.Protocol = 9`; bump it whenever a wire format changes.
7: the profile carries the world's size, `world.json`, and the client applies it before the world starts. 8: alt biomes (the profile carries `altbiomemap.txt` and `altbiomes.json` inline and `altbiomemap.png` as a map; every
machine builds the same alt-biome regions). 9: a design update has a flags byte (bit 0 = **data only**: the client installs the files and runs no terrain or biome rebuild), and a world blob of kind `bake-layer` makes the join require
BetterBakes. A client on another protocol is kicked (or released, with a warning, when `RequireMatchingClients` is off and the world is not size-changed).

### The BiomeUpgrade state (0.11.5)

A world that BiomeUpgrade upgraded (or made with an added biome) has `biomeupgrade_state.json` in its profile folder. It is one more inline synced worldgen file: it travels in the join profile like `world.json`,
the protocol number stays 9, and it makes the world worldgen-active. The server removes a client older than 0.11.5 from such a world (`RequireMatchingClients` on; the reason is said otherwise), and a client without
the BiomeUpgrade plugin is refused when its profile arrives. After the world loads, a client compares BiomeUpgrade's own copy with the profile's and logs an error if they differ. The file is never adopted from the
templates, never moved by "Reset world to vanilla", and an older BetterWorlds ignores it (`docs/BIOMEUPGRADE.md`, sections 2 and 6).

### Flow

1. **Hello.** As soon as the connection opens (before the game's PeerInfo on the same ordered stream) the client sends `BetterWorlds_Hello`: protocol, Director
   version, worldgen-algorithm hash, module list (id, version, enabled), the SHA-256 of every file in its cache and of its own copies of the map files (up to 4096),
   and partial downloads it could resume.
2. **Gate.** The server's prefix on `ZNet.RPC_PeerInfo` (Harmony `Priority.First`) repeats the game's own checks before sending anything (`JoinGate`):
   network version, ban/permitted list, capacity (held joins count), already connected, password or an invite secret the platform accepts. It deliberately does
   not repeat the Steam session ticket. A player the game would refuse costs no bandwidth: `[ProfileSync] <player> will be refused by the server (vanilla says: <reason>); nothing is sent to them.`
3. **Decision** (`JoinProtocol.Decide`). `worldgenActive` = the profile contains at least one worldgen input; `maps_worldgen.json` alone and a vanilla-size `world.json` alone do not count (`ProfileSync.AloneNoWorldgen`).

| Hello | Condition | Verdict |
|---|---|---|
| missing (vanilla or older client) | `worldgenActive` and `RequireMatchingClients` | **kick** `your game doesn't run BetterWorlds (a vanilla or older BetterWorlds client)` |
| missing | otherwise | release at once |
| protocol differs | `worldgenActive` and `RequireMatchingClients` | kick `their BetterWorlds join protocol is <n>, this server uses 9`; otherwise release |
| worldgen hash differs (protocol, `WorldgenVersion`, or the version/enabled state of BetterCaves, BetterLands, BetterMountains, BetterOceans, **BetterRoutes, BetterLakes**; `JoinProtocol.WorldgenHash`) | `worldgenActive` and `RequireMatchingClients` | kick with the differences; otherwise warn and carry on |
| the world has a **bake layer** (blob `bake-layer`) and the hello is missing, or lacks BetterBakes, or runs another BetterBakes version | **always, even with `RequireMatchingClients` false** | kick, naming `Better Baked Placements (BetterBakes)` |
| a module asked at runtime (`WorldConfigStore.RequireModuleForJoin(id)`; BetterDungeons does it when its table has creatures or chests) and the hello is missing, or lacks that module, or runs another version of it | **always, even with `RequireMatchingClients` false** | kick, naming the module (`Better Dungeons (BetterDungeons)`); the module is not a worldgen module and the requirement ends when the world unloads (`dungeons.md`) |
| matches | at least one blob to deliver | **transfer** |
| matches | nothing to deliver (identity world, JSON only) | release at once, zero delay; the JSON profile rides with the normal join |

   A world whose size is not vanilla's is **never** "warn only": `RequireMatchingClients = false` is overruled for it (in the profile too), because a client on another size cannot play it. A `world.json` that says exactly 10000 / 500 does
   not make a world `worldgenActive`. A design update that names `world.json` is ignored on the client, and a `world.json` sent as a map blob is a refused profile.

   **Which modules a client must match.** The Director's `JoinProtocol.WorldgenVersion` (`"0.11.2"`; not its release version: a Director release that changes nothing a client generates keeps it) plus the six worldgen modules (BetterCaves, BetterLands, BetterMountains, BetterOceans, BetterRoutes, BetterLakes: roads and rivers carve ground, so a client with another
   version would build different ground from the same files), BetterBakes **when the world has a layer**, and BetterDungeons **when the world's dungeon table has creatures or chests**. BetterWeather, Towns, Locations, Vegetation and Spawns versions are not compared. Each module has its own version after the
   0.11.0 baseline, so an update of one of the six makes the others' players mismatch until they update too.

4. **Transfer.** The server holds the client's PeerInfo, sends the profile (JSON inline plus the list of blobs: name, kind, length, SHA-256) in 400 KiB parts, tells the
   client which blobs to load from its own cache, queues for a streaming slot, streams the rest, waits for the client's Ready, then runs the real PeerInfo.
5. **Client.** Verifies every packet and file, stores files in the cache, installs each as the server's copy for the session, sends Ready; the game's own world start
   follows. The server's profile is installed before `OnWorldConfigLoaded`, so modules read the server's files.

A client on a server without BetterWorlds uses vanilla worldgen and logs `[ProfileSync] This server did not send a BetterWorlds profile (vanilla or older BetterWorlds server). All BetterWorlds worldgen is OFF for this session (vanilla / identity) so terrain matches the server.`

### The map back channel

| Item | Value |
|---|---|
| packet | 128 KiB, CRC32 per packet, SHA-256 per file, content-addressed |
| flow control | one packet per frame; at most 2 chunks queued in a Steam socket's send queue (1 on crossplay) |
| stall timeout | 30 s without a byte ends the transfer |
| Ready wait | the server waits 60 s for the client's confirmation; the client watchdog fires 90 s after Ready if the game's own PeerInfo never comes |
| concurrency | at most **2** joins stream at once and **1 per IP address**; others queue and are told their place |
| deadline per join | `max(300 s, 3 x size / rate)`; at most 1 GiB sent per join |
| limits the client enforces | 256 MiB per file, 512 MiB per join, free disk space checked first |
| Steam send rate | raised for that one connection to `[Multiplayer] MapTransferRateKBps` (default 3072) during the transfer, restored to 150 KB/s after; crossplay cannot be raised |
| resume | a partial download resumes from the last whole 128 KiB packet |
| immutable copies | the server streams from copies in a `served` folder (1 GiB cap), so editing a map mid-transfer cannot tear it |

Client cache: `<Valheim local save data>/BetterWorlds/cache` (`Utils.GetSaveDataPath(Local)`; on Windows normally
`%USERPROFILE%\AppData\LocalLow\IronGate\Valheim`; the Linux path was not checked), falling back to `BepInEx/config/BetterWorlds/cache`. Files: `<sha256>.bin`,
`<sha256>.<pid>.part` (partial), `<sha256>.use.<pid>` (lease), `index.json` (metadata, rebuilt when missing). Limit `[Multiplayer] MapCacheMaxMB` (default 1024):
least recently used files go first, never the files of the world you are in. Files are matched by SHA-256, never by name; deleting the folder only costs a download.

**Pre-seeding the cache: `bw_cache`** (0.11.2, Better Continents' `bc_cache`; the alias `bc_cache` is registered when Better Continents is not installed). A big world's maps can be handed out in one
`.bwworld` file, so a player who imports it downloads nothing when they join (the server's hello answer says "load it from your cache" for every blob it finds there).

- `bw_cache export`: the host, single player or a dedicated server writes the loaded world's maps and blobs, exactly what it announces to a joining player; a **client** writes its own copies of the
  world it is in (the same bytes, checked when they arrived), so a dedicated server's admin can make the file on their own machine. `bw_cache server export` runs it on the dedicated server (admins).
  `bw_cache export <world>` (main menu): a world of this machine from its profile folder (`worlds/<name>_<uid>`, the most recently used when several share the name; a module blob made while the world
  runs, a baked town layer, is only in a file exported inside the world). Output: `<save folder>/BetterWorlds/cache-files/<world>-<id>.bwworld` plus a `.txt` for whoever gets it.
- `bw_cache import <file or folder>`: into this machine's cache (a folder: every `.bwworld` under it). **Every blob's SHA-256 is checked**: a blob whose bytes are not the hash the file names is refused and
  nothing of it is kept; a blob the cache has is skipped, never replaced. It only ever adds to the cache; no world's files are touched. Blobs that do not fit under `MapCacheMaxMB` are said.
- Automatic: every `.bwworld` in `BepInEx/config/BetterWorlds/seed/` or anywhere under `BepInEx/plugins/` is imported when the game starts (a modpack ships one; a file already imported costs its
  header only). Log: `[WorldCache] World cache seeded from ...: N file(s) imported, M already in the cache.`
- `bw_cache list`: the cache's blobs (id, name, size, last use) against the cap.
- The format: `"BWWORLD\n"`, an int32 header length, a UTF-8 JSON header (`Format`, `Version` 1, `World`, `Seed`, `BetterWorlds`, `Created`, `Blobs`: `Name`, `Kind`, `Sha256`, `Length`), then the
  blobs' bytes in that order. The id is the first 12 hex digits of the SHA-256 of the sorted `sha length` lines.
- Better Continents' `.bcworld` is **not** accepted (refused with the reason): it is one Better Continents settings package, cached under that package's hash, while a BetterWorlds server sends each map
  as its own blob under the map's hash, so nothing in it is a blob a BetterWorlds server asks for. A world that runs on Better Continents uses Better Continents' own cache.

### Client progress UI

A gold bar at the bottom of the screen (hidden for an instant cache hit):

| Phase | Text |
|---|---|
| checking local copies (shown if it takes more than about 0.75 s) | `BetterWorlds: checking the world maps you already have…` |
| waiting for a slot | `BetterWorlds: waiting for other players' downloads (place N of M)…` |
| downloading | `BetterWorlds: downloading world maps from the server… 42% (12.3 / 29.1 MB)` |
| installing | `BetterWorlds: installing the world maps…` |
| after Ready, until the game's start | `BetterWorlds: starting the world…` |

"world maps" becomes "world data" when the transfer includes a blob that is not a map.

### Kick reasons and refusals, verbatim

The text on the client's connection-failed panel. `{x}` is filled in at run time.

| Message | Meaning |
|---|---|
| `BetterWorlds: this server's world uses BetterWorlds terrain and your game doesn't match it: {reason}. Install the same BetterWorlds version as the server, then reconnect.` | mismatch; `{reason}` is one or more of the reasons in the decision table plus `BetterWorlds core: server {v}, you {v}`, `{Module} {v} is installed on your side but not on the server`, `{Module} {v} is missing`, `{Module}: server {v}, you {v}`, `{Module} is enabled/disabled for you but enabled/disabled on the server`, `the worldgen algorithm version differs` |
| `BetterWorlds: the world data could not be delivered: {why}. Reconnect to try again.` | `{why}`: `an internal error ended the transfer`; `sending the profile stalled for 30 s`; `the transfer failed on your side: {reason}`; `waiting for other players' downloads took too long`; `sending {file} stalled for 30 s`; `the world data took too long to deliver`; `you asked for more data than a join may take`; `your game did not confirm the world data within 60 s`; `{file} changed on the server while you were joining (reconnect to get the new one)` |
| `BetterWorlds: the server uses profile protocol {n}, this client expects 9. Update BetterWorlds on both sides.` | protocol mismatch seen by the client |
| `BetterWorlds: incompatible server profile.` | profile format differs |
| `BetterWorlds: this server's world uses BetterWorlds terrain and your game doesn't match it: Better Baked Placements (BetterBakes) {v} is missing (this world uses it). Install the same BetterWorlds version as the server, then reconnect.` / `... your game doesn't run BetterWorlds, and this world needs Better Baked Placements (BetterBakes). ...` / `... Better Baked Placements (BetterBakes): server {v}, you {v}. ...` | the world has a bake layer (see `bakes.md`); applies even with `RequireMatchingClients` false |
| `BetterWorlds: the server's world profile did not arrive completely ({have} of {total} parts after 20 s). Reconnect; if it keeps happening, the server's BetterWorlds is probably a different version.` | profile parts stopped |
| `BetterWorlds: the server's profile is unreasonably large.` | over 64 MiB |
| `BetterWorlds: this game could not set up the size of the server's world (see the BepInEx log). Reconnect; if it keeps happening, the server's BetterWorlds is probably a different version.` | the client could not apply the profile's `world.json` (`[WorldSize] Could not switch to ...` above it in the client log) |
| `BetterWorlds: the server started the world before it had sent all the world data. Reconnect to try again.` | |
| `BetterWorlds: the server did not start the world within 90 s after the world data was delivered. Reconnect to try again.` | watchdog |
| `BetterWorlds: the world file '{name}' that came from the server has disappeared from this computer's cache. Reconnect to download it again.` | cache file deleted mid-session |
| `BetterWorlds: the world file '{file}' from the server could not be loaded on your machine: {detail}.{hint} Without it your world would differ from the server's.` (cut at 420 characters) | a synced map this client cannot read (`MapDecodeFailure`, `Director/Core/Maps/MapLog.cs:68`): over its own `[Maps] Max Map Size` (hint `Raise [Maps] Max Map Size in the BepInEx config (up to 16384), or turn [Maps] Compact Maps on.`), `Compact Maps = Off` over 8192 px, not enough memory, a damaged picture or legend (`spawnmap.png`, `paintmap.png`, ...); and `biomemap_names.json` when the world paints EWD biomes and this client has **no** Expand World Data (`{detail}` = `this world's biome map uses Expand World Data biomes (<names>) and Expand World Data is not installed on your machine. Install the same Expand World Data as the server`). The host leaves such a map out and logs `[Maps] <file>: NOT LOADED: <detail>. <consequence>` |
| `BetterWorlds: not enough disk space for the world data: it needs about {x} MB and only {y} MB are free where the cache lives ({dir}). Free some space and reconnect.` | disk |
| `BetterWorlds: a piece of {file} arrived damaged. Reconnect to try again.` / `BetterWorlds: {file} arrived damaged (checksum mismatch). Reconnect to try again.` / `BetterWorlds: {file} arrived out of order. Reconnect to try again.` | CRC32, SHA-256, ordering |
| `BetterWorlds: the connection to the server was lost while the world data was being sent. Reconnect to continue where it stopped.` / `BetterWorlds: the server stopped sending the world data (nothing for 30 s). Reconnect to continue where it stopped.` | link lost or stalled |
| `BetterWorlds: the server announced {file} with an unacceptable size ({x} MB; the limit is 256 MB per file).` and the other `the server ...` checks (`malformed checksum`, `more than the 512 MB this game accepts`, `referred to a file it never announced`) | the client validates everything against the profile |

Server log: `[ProfileSync] Removing <player>: <reason>.`; with `RequireMatchingClients=false`: `<player>: <reason>. [Multiplayer] RequireMatchingClients is false, so the player stays; their terrain will probably not match this world.`

### Live pushes and design updates

- **Runtime files** (non-worldgen JSON) are pushed to connected clients as `BetterWorlds_ProfileFile` (see Runtime files above).
- **Design updates** go to joined, authenticated BetterWorlds clients only. Per player the server keeps **one pending request** (later edits merge into it), builds
  the update when its turn comes from immutable copies, and sends JSON inline and blobs through the same transfer as at join (cache hit = "load from your cache"),
  then `BetterWorlds_DesignCommit`; the client applies, rebuilds biomes and terrain, and acks (`BetterWorlds_DesignAck`).
- A failed delivery is retried after 2 s, 8 s, then 30 s; the player is removed after the 4th failure (`BetterWorlds: the world update could not be delivered (<why>). Reconnect to get the current world.`).
- A player who never acks is sent the changes again after 90 s, up to 3 times, then the server only logs it.
- A player who joined while edits were made is caught up after the join (everything changed since its profile, with the union of the edit areas).
- **World data push (join protocol 9).** A module can send changed world data to the joined players mid-session **without a terrain or biome rebuild**: the baked layer after `bw_bake load` / `undo` / `drop`, or any synced file that is
  not a worldgen edit. It uses the design-update channel (cache, resume, queue, commit, ack) with the data-only flag. Players still joining get it as soon as they are in; a player who lacks the module that asked for it (BetterBakes) is
  skipped and named. Log: `[ProfileSync] World data push v<n> from <module>: N file(s), queued for M player(s)...`.
- **Back-channel delivery.** The map back channel carries `heightmap.png`, `biomemap.png`, `terrain_delta.png`, `heightmap-fine.png`, `forestmap.png`, `heatmap.png`, `altbiomemap.png`, `clearmask.clear`, the bake layer (up to 256 MiB,
  with the transfer overlay; about 1 s for a 2.8 MB layer) and, since 0.11.2, `coldmap.png`, `lavamap.png`, `roughmap.png`, `spawnmap.png`, `paintmap.png`, `mossmap.png` and `terrainmap.png`.
  **Server-only, never sent to players:** `locationmap.png` / `.txt`, and (0.11.2) `vegetationmap.png` / `.txt`, `no_spawns_mask.png`, `nospawns.png` (`ResolveReadPath` returns nothing for them on a client).
  Inline in the profile: every synced JSON / text file, among them `world.json`, `maps_worldgen.json`, `heightmap.cfg`, `biomemap_names.json`, `noisestack.json`, `spawnmap.txt`, `paintmap.txt`,
  `terrainmap.txt`, `roads.json`, `rivers.json`, `altbiomes.json`, `altbiomemap.txt` (the table in "Every world file").
  Pictures up to 16384 px are accepted as maps; each client reads them with its **own** `[Maps]` settings (never synced), so every machine that will read a 16k map needs `Max Map Size` 16384 and Compact Maps Auto/On.
- The design flag is never carried in an update; the server sends the current `BetterWorlds_DesignState` after each update.

## Configuration keys

All in `BepInEx/config/com.wubarrk.betterworlds.cfg`.

| Section | Key | Type | Default | Meaning |
|---|---|---|---|---|
| General | `BCLegacyMode` | bool | false | Better Continents compatibility for worlds *created or first loaded from now on*, then frozen in the world's marker; the top-bar "BC Legacy" toggle edits it. On a client the server's value is used. With it on, Lands and Mountains stay inert for that world |
| Worlds | `AdoptTemplatesIntoNewWorlds` | bool | true | copy the global templates into a brand-new world; false = new worlds start vanilla (isolated) |
| Worlds | `AdoptTemplatesIntoLegacyWorlds` | bool | true | copy the templates once into a world that has a save but no profile; false = treat it as vanilla |
| Multiplayer | `RequireMatchingClients` | bool | true | server: when the profile changes terrain, every player must run the same worldgen modules; false = warn only |
| Multiplayer | `MapTransferRateKBps` | int 0-102400 | 3072 | server: Steam send rate (KB/s) for ONE joining player during a map transfer; 0 = leave Valheim's 150 KB/s; Steam only |
| Multiplayer | `AllowCrossplayDesignAdmins` | bool | false | server: admins connected through crossplay (PlayFab) may edit in design mode; off because their identity is self-asserted |
| Multiplayer | `MapCacheMaxMB` | int 64-65536 | 1024 | client: disk limit of the downloaded-map cache |
| LiveBridge | `Enabled`, `Port` | bool, int | false, 28989 | see `live-bridge.md` |
| Maps | `Max Map Size` | 4096, 8192 or 16384 | 16384 | per machine: the largest map picture read; a bigger one is refused and the world is made without it (`terrain.md`) |
| Maps | `Compact Maps` | Auto, On, Off | Auto | per machine: Auto tiles a map over 8192 px; Off refuses pictures over 8192 px |
| Maps | `Map Memory` | int 64-65536 (MB) | 512 | per machine: decoded-tile budget for tiled maps; applies at once |
| AltBiomes | `Enabled` | bool | true | the alt-biome engine's kill switch; false = the game's own alt biomes, `altbiomes.json` and the alt maps ignored; needs a restart (`alt-biomes.md`) |
| DesignMode | `Debug Reset Command` | string | empty | Better Continents' setting: a console command that runs instead of design mode's zone regeneration, on the machine that runs the world (see "How an edit reaches the world") |
| Export | `Allow Export`, `Hud`, `Hud Hotkey`, `Default Size`, `Default Heightmap Amount`, `Default Sea Level`, `Largest Size` | bool, bool, KeyCode, int, float, float, 4096/8192/16384 | true, false, F10, 4096, 1, 0.5, 16384 | the world export (0.11.2, `world-export.md`); `Allow Export` and `Hud` are the server's on a client |
| Worlds (in `com.wubarrk.betterworlds.lands.cfg`) | `ParallelBiomeGridLoad` | bool | true | build the biome grid of a large world on every CPU core when the world loads or a player joins; no effect on a vanilla-sized world (see "Memory and start time") |
| Studio | `ToggleKey`, `TabPrevKey`, `TabNextKey`, `AimKey` | KeyCode | F7, PageUp, PageDown, LeftAlt | F7 Studio keys. With Better Continents installed, its export window also opens on its `[Export] Window Hotkey` (F7) while its `Hud` is on (the server's on a client); 0.11.2 names the clash: one log warning and a top line in the studio `F7 opens this studio AND Better Continents' export window (its Hud is on). Change [Studio] ToggleKey in com.wubarrk.betterworlds.cfg, or Window Hotkey (or Hud) in the Export section of BetterContinents.cfg.`, once a session `F7 opens Better Continents' export window too: see the studio's top line.` |

## Verification

- Config model: load a new world; the log shows `New world '<name>': snapshotted N global template file(s) into profile '<key>'.` and
  `[WorldLifecycle] Config loaded for '<world>' (menu=False, key=<name>_<uid>, new=True, remote=False, locked=False).` The world folder exists with `bw_world.json`
  (`"DesignMode": true`). Edit a global template: the world does not change.
- Design mode: F7 > Utilities & Layers shows `Design mode is ON`. Write a worldgen file in the world folder: `Last result` runs through the pipeline status texts.
- Join: server log `[ProfileSync] <player> ... runs BetterWorlds 0.11.2 (join protocol 9)`, then `[MapTransfer] <player> joins: N blob(s), K already in its cache, J to send (X MB).`;
  client log `[ProfileSync] Server profile installed (server BetterWorlds 0.11.2, world '<name>', worldgen ACTIVE|identity): ...`. For alt biomes the server also logs `[AltBiomes] <who>: alt-biome hashes match the server's ...`.
- Offline: the Director's harness (see `developer.md`) covers the transfer, uploads and pipeline; the game cannot be driven from outside.

## Gotchas

- A 0.11.1 player cannot join a 0.11.2 server (or the reverse) on a BetterWorlds world: `WorldgenVersion` is 0.11.2, so the worldgen hash differs (`... your game doesn't match it: ...`).
  Everybody updates together.
- "My 0.11.2 Better Continents keys / maps / precision do nothing on this world": the world existed before 0.11.2, so its `maps_worldgen.json` rules are off for good (log `... NOT USED: this world was
  made before BetterWorlds 0.11.2 ...`). Make a new world. Never edit the file to switch a rule on: the world's terrain would move under what is built.
- A client is refused naming `biomemap_names.json`: the world paints Expand World Data biomes and the client has no Expand World Data. Install the server's EWD on the client. A client with EWD is never
  refused for an unknown name (it warns, as the host does).
- A worldgen file edited while the world is frozen is ignored by the modules and the store refuses writes; turn on design mode, not the unlock toggle, for multiplayer worlds.
- A profiled world never reads worldgen files from the global templates; "I changed the template and nothing happened" is expected.
- A card left open blocks all later edits on that machine.
- Hand-editing a PNG on a client does nothing: clients use the server's copy, matched by SHA-256.
- A world's size cannot change after the world exists. "I changed the radius and nothing happened" is expected: send `world.json` to the templates and create a new world.
- A `world.json` in the templates never touches a world that already exists, and a world that was made before per-world profiles never adopts it. The same holds for `roads.json`, `rivers.json`, `clearmask.clear` and `placements.bcp`.
- A player is kicked naming `Better Baked Placements (BetterBakes)`: the world has a bake layer and their game lacks BetterBakes or runs another version. `RequireMatchingClients = false` does not waive it (`bakes.md`).
- A player is kicked naming `Better Dungeons (BetterDungeons)`: the world's dungeon table has creatures or chests and their game lacks BetterDungeons or runs another version (`dungeons.md`). `RequireMatchingClients = false` does not waive it.
- A dedicated server's new world has the wrong size or no town: the templates were incomplete at its first start (see "Dedicated server: the first start").
- `RequireMatchingClients = false` lets mismatched players in with wrong terrain; it is not a fix.
- Crossplay players download at Valheim's own rate with one packet in flight.
- The Live Bridge cannot send PNGs or `oceans_worldgen.json`; design-mode map edits arrive through modules, the launcher's Send to Game, or files in the world folder.
- Revert of a Better Continents upgrade needs the world loaded (`no world is loaded` otherwise). **Clean up old BC exports** and `bw_bcupgrade cleanup` delete the
  export copies under `BepInEx/config/BetterWorlds/legacy_bc_exports/`; the console help line now lists `status | start [2048|4096|8192|16384] [confirm] [clipok] [noalt] | revert | cleanup`.

## Playbooks

### Diagnose a client that cannot join

1. Get the exact text on the client's connection-failed panel, the client's `BepInEx/LogOutput.log` and the server's log.
2. Classify: starts with `BetterWorlds: this server's world uses BetterWorlds terrain...` is a version/module mismatch (compare `[ModuleRegistry] Registered module '...' v...`
   lines on both sides; the Director's `WorldgenVersion` (0.11.2) and BetterCaves, BetterLands, BetterMountains, BetterOceans, BetterRoutes, BetterLakes count, and BetterBakes when the world has a layer).
   `BetterWorlds: the world file '<file>' from the server could not be loaded on your machine: ...` is a map the client cannot read (its own `[Maps]` settings) or, for `biomemap_names.json`, a client
   without Expand World Data (`playbooks.md`, "A client is refused"). Valheim's own text (password, full, banned) means the
   game refused: the server log has `will be refused by the server (vanilla says: <reason>)`. Other `BetterWorlds: ...` texts are in the kick table above.
3. The server log must contain `runs BetterWorlds <version> (join protocol 9)` for that player. If not, the client never said hello (vanilla, an older BetterWorlds, or the plugin did not load).
4. Check the transfer lines `[MapTransfer] <player> joins: ...` and `Sent <file> ... (Y MB/s)`. About 0.15 MB/s means the Steam rate was not raised (`MapTransferRateKBps` is 0, or crossplay).
5. Fix the cause, reconnect. Verify: client log shows `Server profile installed ...`, no `BetterWorlds:` error, the world starts, the server log has no `Removing <player>` line.
6. Pitfalls: a stale cache is never the cause; a timed-out download resumes on reconnect; the client needs about the map size in free disk space.

### Make a world larger than vanilla

Goal: a new world with a radius of, say, 40,000 m. A world's size is chosen when it is created and cannot be changed afterwards.

1. Pick the numbers: `WorldRadius` 2000 to 100000 m, `EdgeSize` 50 to 2000 m (500 is fine), `Layout` `"scaled"` (leave it). Tell the user the costs first: past 65 km from the centre positions resolve
   only about 8 mm, a bigger world needs more memory on every machine and takes longer to start, and **none of it has been tested in game**. Suggest a throwaway save first.
2. Put the size in the templates, one of two ways:
    - In the Studio: **New World**, choose the radius, then **Send to Game** with Destination **Templates for new worlds**; or
    - by hand: write `BepInEx/config/BetterWorlds/world.json` as `{ "WorldRadius": 40000, "EdgeSize": 500, "Layout": "scaled" }` (valid JSON, no comments).
3. If the world also has a heightmap or biome map, make them for the same size: `heightmap.cfg` `World Size` and `Edge Size` equal to the world's (or leave those lines out so the world's size is used).
4. **Create a new world** in the game (for a server, on the server). It copies `world.json` into its folder.
5. Verify:
    - `worlds/<name>_<uid>/world.json` exists and holds the numbers.
    - F7 > Utilities & Layers, "0. World Profile" shows `World size: radius 40000 m + edge 500 m (scaled)`.
    - For a world over 65 km total radius, the log has the once-only precision warning.
    - Join from a second game: it shows the same size line.
6. Pitfalls:
    - Existing worlds cannot be resized. A world made before per-world profiles stays vanilla size whatever the templates say.
    - The launcher refuses `world.json` for a world (`a world's size is fixed when it is created; world.json only goes into the templates`). Send it to the templates.
    - Never create or edit `world.json` in an existing world's folder.
    - A vanilla client or one with another BetterWorlds version is refused on a big world, like on any other BetterWorlds terrain.
    - With Expand World Size installed the layout is Expand World Size's, not BetterWorlds'.

### Edit a world safely in design mode

1. Confirm `Design mode is ON` (F7 > Utilities & Layers) and that you can edit. Make a copy of the world folder if the world matters.
2. Make the edit through a module tab, or write the file in the world folder.
3. Answer card 1 if it appears (it names the zones with builds). For a global edit choose on card 2; the default **Rebuild terrain only (done)** leaves objects alone.
4. Verify `Last result` ends with a summary, not `FAILED: ...`; connected players show the change within seconds.
5. Press **Finish design** when the world is ready to be played. Pitfall: finishing locks terrain, and unlocking again is **Resume design**, not a toggle.

### Set up a server that delivers a custom world

1. Put the world's files in the global templates **before the world's first start**: the dedicated server creates the new world by itself from the templates present then (see "Dedicated server: the first start"). Files added to
   `worlds/<key>/` afterwards work for ordinary worldgen files in design mode, and by hand for `roads.json`, `rivers.json` and the bake layer; `world.json` never.
2. Install the same plugin set on server and clients (BetterBakes too when there is a town layer); keep `RequireMatchingClients` true. Raise `MapTransferRateKBps` only if the server's upload allows it. Every machine that reads a map over
   8192 px needs `[Maps] Max Map Size` 16384.
3. Start the server, join with one client; check the join lines in Verification. Pitfall: PNGs larger than 256 MiB are not synced (the log names them).
4. When the world is ready, an admin joins and presses **Finish design** (F7 > Utilities & Layers). Verify the card says `Design finished: worldgen is frozen.`
