# Launcher, CLIs, install and packaging

This file covers everything that is not plugin runtime code: installing the 14 plugins, the **launcher** (`tools/betterworlds.py`) with its
Send to Game command line and local HTTP API (the file whitelist and `GET /api/world`), the ten Python CLIs in `tools/*/*_cli.py`, and the release packer. Read it when you must
install BetterWorlds into a mod-manager profile or a server, push a design into a game folder without a browser, script a world from the
command line, or build a release zip. The Studio pages themselves are described in `studio.md`; what the game does with the files is in the
other reference files. Commands below were run in a scratch directory unless marked unverified. Anything that touches the running game is
marked "Not yet tested in game".

## Install the plugins

The release zip `BetterWorlds-v<version>-hexium.zip` contains `manifest.json`, `README.md`, `LICENSE.md`, `THIRD-PARTY-NOTICES.txt`,
`CHANGELOG.md`, `icon.png`, `BetterContinents.gpl`, `altbiome-palette.png`, `BetterWorlds-source.zip` (the full source), a `Studio/` folder (the web Studio and its launcher, from 0.11.2) and a `plugins/` folder
with 14 DLLs: `BetterWorlds.Bakes.dll`, `.Caves.dll`, `.Director.dll`, `.Dungeons.dll`, `.Lakes.dll`, `.Lands.dll`, `.Locations.dll`, `.Mountains.dll`, `.Oceans.dll`,
`.Routes.dll`, `.Spawns.dll`, `.Towns.dll`, `.Vegetation.dll`, `.Weather.dll`. (`tools/pack_betterworlds.py` lists the modules in `MODULES`; a new module must be added there or the zip ships without it.)
The PDF guides ship only if the packer ran with `--include-guides`. The packer also prints a per-module version table; every module was 0.11.0 at launch and is versioned on its own afterwards (0.11.2: the Director,
Lands, Oceans, Locations, Spawns, Vegetation and Dungeons are 0.11.2, the others 0.11.0).

| Dependency (from `manifest.json`) | Why |
|:--|:--|
| `denikson-BepInExPack_Valheim-5.4.2360` | BepInEx for Valheim. |
| `ValheimModding-JsonDotNET-13.0.4` | Newtonsoft.Json. It is **not** bundled in the zip. |

Every module has a hard dependency on the Director (`com.wubarrk.betterworlds`); without `BetterWorlds.Director.dll` no module loads.
Caves is a disabled placeholder (no patches, no config). Install all 14 DLLs anyway. A client needs BetterBakes only to join a world that has a bake layer, but install it everywhere so that
the version check cannot trip.

| Where | Steps |
|:--|:--|
| **Gale** | Select Valheim and a profile. Install BetterWorlds into it (from your mod site, or from the local zip; exact menu wording unverified). Gale installs the two dependencies. Gale lays `plugins/...` out as `BepInEx/plugins/<Owner-Name>/...` and hard-links profile files into its cache, so never edit a plugin file in place. Start the game once from Gale; `BepInEx/config/BetterWorlds/` appears inside the profile. |
| **r2modman** | Same flow. Profiles live in `~/.config/r2modmanPlus-local/Valheim/profiles/<name>` (Linux), `%APPDATA%\r2modmanPlus-local\Valheim\profiles\<name>` (Windows), `~/Library/Application Support/r2modmanPlus-local/...` (macOS). |
| **Thunderstore Mod Manager** | Same flow. Profiles live in `<config home>/Thunderstore Mod Manager/DataFolder/Valheim/profiles/<name>`. |
| **Manual** | Install BepInExPack_Valheim 5.4.2360 into the game folder and `Newtonsoft.Json.dll` 13.0.x as a BepInEx plugin dependency (exact placement unverified). Copy the contents of the zip's `plugins/` folder to `<game>/BepInEx/plugins/BetterWorlds/`. Start Valheim once; press **F7** in game. |
| **Dedicated server** | Install the Steam "Valheim dedicated server" and BepInExPack_Valheim into that folder (start it with the BepInEx server start script). Copy the 14 DLLs and the dependency DLLs into `BepInEx/plugins/`. Put design files in `BepInEx/config/BetterWorlds/` (see Playbooks) **before the world's first start**: the server creates a new BetterWorlds world by itself from the templates present at that moment. The server sends the world profile and the map files to joining clients. Not yet tested in game. |

Python is needed only for the launcher and the CLIs: **Python 3.8 or newer**, no third-party packages (developed on 3.14). Since 0.11.2 the launchers find it themselves: `betterworlds` (sh),
`betterworlds.bat` and `betterworlds.ps1` run each candidate (the sh script `python3`, then `python`; the `.bat` and `.ps1` `py -3`, then `python`, then `python3`) and take the first that is 3.8+, else print
`[ERROR] Python 3 (3.8 or newer) is required to run the BetterWorlds Studio launcher, and none was found.` with `https://www.python.org/downloads/` and the `index.html` fallback; `betterworlds.py`
itself refuses an older Python (`[ERROR] Python 3.8 or newer is required ...`). They run `python -B -u` (no `__pycache__` beside the Studio, the banner at once). Without Python, open `index.html`
from disk: everything but Send to Game and Load from Game works.

### Where the Studio is

The Studio is not a mod file. From 0.11.2 the release carries it as the top-level `Studio/` folder (`tools/` without `test-harness/`, `config/`
and the packer; never a DLL, because BepInEx loads every DLL under `plugins/`). A mod manager installs it at
`<profile>/BepInEx/plugins/RavenIronStudios-BetterWorlds/Studio/`. **It needs Python 3** (no extra packages). It is also in the nested
`BetterWorlds-source.zip`; entries there are prefixed `BetterWorlds-<version>/`, so that copy is `BetterWorlds-<version>/tools/`. The nested zip holds the repository minus `bin`, `obj`, `.git`, `hexdist`, `upstream`,
`scratch`, `__pycache__`, the old bug-report and audit folders, `*.pyc/.pyo/.user/.suo/.log/.tmp`, and `tools/config/`. Files that start
with a `#!` line (`betterworlds`, the `*.py` tools) are stored executable (mode 0755), so `./betterworlds` works after unzipping on Linux and
macOS. A zip built before that change has them at 0644: run `chmod +x betterworlds` or `python3 betterworlds.py`.

## The launcher

| Platform | Command |
|:--|:--|
| Linux / macOS | `./betterworlds` or `python3 betterworlds.py` |
| Windows CMD | `betterworlds.bat` (tries `py -3`, then `python`, then `python3`) |
| Windows PowerShell | `.\betterworlds.ps1` |
| Anywhere | `python3 tools/betterworlds.py` |

With no operation flag it serves `tools/` on `127.0.0.1` (the first free port from the preferred one, up to 49 higher), prints
`Studio server: http://localhost:<port>/index.html` and opens that page. Ctrl+C stops it. Plain `file://` works in Chrome and Edge; Firefox
isolates files. Send to Game needs the launcher's origin.

### Flags

| Flag | Meaning |
|:--|:--|
| `--config PATH`, `-c PATH` | Folder to watch (default: auto-detect, else `tools/config/BetterWorlds`). The watcher only prints `[watch] <file> changed on disk...`; it syncs nothing. Watches `*.json`, `*.png`, `*.cfg` every 1.5 s. |
| `--port N` | Preferred port, default 8080. |
| `--no-browser` | Do not open a browser. |
| `--list-targets` | Print targets: id, kind, BetterWorlds state, name, config dir and worlds; `*` marks the default. |
| `--json` | With `--list-targets`: the same JSON as `GET /api/targets`. |
| `--install SRC` | Install a Studio export (`.zip`, `bundle.json` or a folder). Needs `--target`. |
| `--target ID_OR_NAME` | Target for `--install`: an id, an exact name, or a unique fragment of a name or kind. |
| `--world KEY_OR_NAME` | With `--install`: an existing world (key or unique name) instead of the global templates. |
| `--add-target PATH` | Remember a custom target; prints `Added <id>  <root>`. |
| `--migrate LEGACY_DIR`, `--output DIR` | Copy Better Continents map files (below). |

Order of processing: `--list-targets`, `--add-target`, `--install`, `--migrate`, otherwise serve. Exit codes: 0 success, 1 handled error
(message on stderr), 2 argument error (for example `--install` without `--target`).

Environment variables: `BETTERWORLDS_CONFIG` (first candidate config folder for the CLIs and the watcher, if it exists),
`BETTERWORLDS_LAUNCHER_SETTINGS` (path of `launcher.json`), `APPDATA`, `ProgramFiles`, `ProgramFiles(x86)` (Windows), `XDG_CONFIG_HOME`,
`XDG_DATA_HOME` (Linux).

`launcher.json` is in `%APPDATA%\BetterWorlds\` (Windows), `~/Library/Application Support/BetterWorlds/` (macOS) or
`$XDG_CONFIG_HOME` / `~/.config` + `/BetterWorlds/` (Linux). Keys: `customTargets` (list of `{ "path": "<root>" }`) and `lastTarget`
(the id of the last install target, which becomes `defaultId`).

```json
{ "customTargets": [ { "path": "/home/me/mods/MyProfile" } ], "lastTarget": "custom-df3dca3590" }
```

### `--migrate`

`python3 tools/betterworlds.py --migrate <old world folder> [--output <new folder>]` takes a Better Continents (or VALtima) world folder. It copies whichever of `heightmap.png`,
`heightmap-fine.png`, `biomemap.png`, `roughmap.png`, `forestmap.png`, `locationmap.png`, `locationmap.txt`, `heatmap.png`, `coldmap.png`, `lavamap.png`, `placements.bcp` exist, plus the files already in BetterWorlds' own
format (`rivers.json`, `roads.json`, `altbiomemap.png`, `altbiomemap.txt`, `altbiomes.json`, `clearmask.clear`, `biomemap_names.json` beside a `biomemap.png`, and a `bw_export` folder's own
`world.json` and `noisestack.json`; `MIGRATABLE_FILES`, `tools/betterworlds.py:89-94`). Since 0.11.2 it follows the game's import
rules (`better-continents.md`, "Importing a Better Continents project, export or preset"; one set of test vectors for both):

* Better Continents' other maps: `paintmap.png` + `.txt`, `mossmap.png`, `terrainmap.png` + `.txt`, `spawnmap.png` + `.txt`, `vegetationmap.png` + `.txt` and `no_spawns_mask.png`, from the folder or else
  from its `sources/` (a world export keeps the mask only there; `nospawns.png` is copied as `no_spawns_mask.png`), each legend only from beside its own picture; a cold map from `sources/coldmap.png` when
  the folder has none, with `Coldmap Scale` from `sources/bc-settings.txt`;
* `biomemap.txt`: its Expand World Data names go into `biomemap_names.json`; when its colours are not BetterWorlds' own (custom colours for the game's biomes, a legend that leaves some out, an EWD colour
  BetterWorlds reserves), `biomemap.png` is written **recoloured** by Better Continents' nearest-colour rule (`wrote biomemap.png (recoloured)`). In place (no `--output`) the picture is never
  overwritten: `biomemap.png is not recoloured in place (existing files are never overwritten): run again with --output DIR for a recoloured copy`. A big map takes minutes in pure Python;
* heightmap.png's record (its tEXt chunk `BetterContinents`: the Heightmap Amount and Sea Level Adjustment a world export made it for): the cfg gets the record's values when it has none (a folder
  without a settings file gets a `heightmap.cfg` with them), and a cfg that says other values is kept with `WARNING: heightmap.png was made by a Better Continents world export for ...`.

Then, from the settings file (`export.cfg`, or `valtima-bc.cfg` of the VALtima fork):

* copies it **to `heightmap.cfg`** with its keys unchanged, plus the lines the game's import adds (`copied export.cfg -> heightmap.cfg + Heightmap Amount = 4, ...`): the record's heights, a cold
  map's scale, and for Better Continents' own config (not `export.cfg`) BC10's meaning of the keys it leaves out, `Mountains Allowed At Center = false` and `Map Edge Drop-off = true`
  (`kept existing heightmap.cfg` when one is there);
* writes `altbiomes.json` from its `[.. AltBiomes]` section, only when no `altbiomes.json` exists: `Mode` (Random / PlantedOnly / Off), `Fixed Seed` (as text: the game hashes text as it hashes a world seed), `Chance Multiplier`,
  `Amount Multiplier`, `Region Size Scale`, `Distance Scale`, `Min Sector Thickness` (clamped to `altbiomes.json`'s ranges), `Mean Sector Height`, `Fix Neighbour Check` and `Overrides` (Better Continents'
  text form, which `altbiomes.json` reads as it is). A key at Better Continents' default is left out (BetterWorlds' own then applies: its region size and distances follow a scaled layout); `Grid` `WorldEdge` or `Vanilla` is carried, a raw Better
  Continents config without it gets `"Grid": "WorldEdge"` (BC10's default), an export.cfg without it gets none, and any other value is named in a note and not carried, as the game's import and the Studio
  do (`tools/betterworlds.py:532-540`). Without this `altbiomes.json` a world Better Continents ran with alt biomes **Off** or **PlantedOnly** would get the game's random alt biomes;
* writes `world.json` (the world's size) from its `World Size` (the radius) and `Edge Size` (default 500 when missing; both clamped like the game, with a `note:` line). `Layout` is `"vanilla"`
  when it says `Override version = 11` (a world Better Continents made before 0.10) and `"scaled"` otherwise. Without a `World Size` no `world.json` is written
  (`a new world would be vanilla size (10000 / 500)`). It prints `wrote world.json: radius <R> m + edge <E> m (<layout>); it sets the size of worlds created from now on and only belongs in the
  templates folder`, and a note when the total is beyond 65.5 km;
* turns `Skip Default Locations` into `better_locations_config.json` `{ "skipDefaultLocations": <bool> }` **only when that file does not exist yet** (no `configVersion` is written, so the
  placement filter stays off).

It never overwrites (`kept existing <file>`) and prints a few settings values. Without `--output` the files are already in place: it only writes the new files beside them (`heightmap.cfg`,
`better_locations_config.json`, `altbiomes.json`, `world.json`, `biomemap_names.json`, and the maps it takes from `sources/`). It does not convert lakes, roads, layers or weather. It exits 1 if the folder is missing or has none of those files. The cfg is read
by one parser (`terrain.md`): `Heightmap Amount` beats `Default Heightmap Amount`, and a `heightmap.cfg` that holds only other modules' keys (forest, heat, High Terrain) counts as the cfg.
A VALtima world folder with `valtima-bc.cfg` migrates the same way as one with `export.cfg`. Upgrading an existing Better Continents world in game is a
different feature (see `better-continents.md`).

### In game: `bw_import` (Better Continents' `bc_import`, new in 0.11.2)

The game's console imports a Better Continents world export, a Better Continents project, one of Better Continents' four presets or a BetterWorlds project folder (a `bw_export` folder too) into
the templates, as F7 > Utilities > Import project does (`ProjectImporter`, the rules in `better-continents.md`). It is `bw_import`; `bc_import` is registered too when Better Continents is not installed
and no other mod holds the name. Code: `modules/BetterWorlds.Director/Core/ProjectImportConsole.cs`.

| Words | What |
|---|---|
| `bw_import` / `bw_import help` | the usage (a bare `bw_import` never imports, so a typo cannot) |
| `bw_import list` | the folders it can see, newest first, numbered: Better Continents' exports (`<save folder>/BetterContinents/<world>/<export>`, a dedicated server's `-savedir` too), `BepInEx/config/BetterContinents`, the upgrade's own exports (`BepInEx/config/BetterWorlds/legacy_bc_exports`) and `BepInEx/config/BetterWorlds/projects` (`bw_export` writes there); then the presets, numbered on |
| `bw_import presets` | only Better Continents' presets: Continents, Pangaea, Swirls, Vanillaish, from `Studio/presets/<Name>` beside the plugin DLLs or one folder up (`noisestack.json` + `heightmap.cfg`, no `heightmap.png`) |
| `bw_import <number>` | imports that folder of the last list |
| `bw_import newest` | imports the newest export or project folder (never a preset) |
| `bw_import <folder>` | imports a folder by its path, or by the end of one the list shows (`MyWorld/export-20261020-1200`, any case, either slash) |
| `bw_import status` | the last import's report |

**Where it runs.** At the main menu, in single player and on the host it runs there. On a client of any server (a dedicated one, or another player's game) every word but `help` is sent to the
server: `Sent 'bw_import <words>' to the server (admins only): it imports into the server's templates, and its answer comes back here.` The server checks its `adminlist.txt` (`You are not admin`
otherwise), runs it, and every line comes back to the admin's console. `bc_import` is forwarded as `bw_import`.

**What it answers.** `bw_import: importing <folder> ...`, then the importer's report (`Imported '<name>' (v12): wrote N file(s) to the global templates (...). Better Continents: ...`, or `Not imported: ...`); a
preset adds `bw_import: a Better Continents preset is noise only: a NEW world made now takes noisestack.json and heightmap.cfg, and gets its terrain from the noise at its own seed.` Worlds created afterwards
adopt the templates; a world that exists keeps its own maps. A complete design (`heightmap.png` + `heightmap.cfg`, or a noise-only `noisestack.json` + `heightmap.cfg`) puts aside as `<name>.bak` every
template map it does not bring (the roughmap, heat, cold, lava, forest and Better Continents maps and legends; a noise-only import also `heightmap.png`, `heightmap-fine.png`, `biomemap.png`,
`biomemap_names.json`), and its report names each: `The earlier <name> in the templates belonged to <why>; it was put aside as <name>.bak.`

## Target discovery

A target is one BepInEx tree. Kinds, in listing order: `r2modman`, `gale`, `thunderstore`, `game`, `server`, `custom`. The id is the kind,
a dash, and the first 10 hex digits of SHA-1 of the normalised root path (stable for a path). `configDir` is
`<root>/BepInEx/config/BetterWorlds`.

| Kind | Linux | Windows | macOS |
|:--|:--|:--|:--|
| r2modman | `$XDG_CONFIG_HOME/r2modmanPlus-local/Valheim/profiles/*` (also `~/.config/...` if XDG points elsewhere) | `%APPDATA%\r2modmanPlus-local\Valheim\profiles\*` | `~/Library/Application Support/r2modmanPlus-local/Valheim/profiles/*` |
| Gale app dirs | `$XDG_DATA_HOME/com.kesomannen.gale`, `~/.local/share/com.kesomannen.gale`, Flatpak `~/.var/app/com.kesomannen.Gale/data/com.kesomannen.gale` and `.../.local/share/com.kesomannen.gale` | `%APPDATA%\com.kesomannen.gale` | `~/Library/Application Support/com.kesomannen.gale` |
| Thunderstore Mod Manager | `$XDG_CONFIG_HOME/Thunderstore Mod Manager/DataFolder/Valheim/profiles/*` | `%APPDATA%\Thunderstore Mod Manager\DataFolder\Valheim\profiles\*` | `~/Library/Application Support/Thunderstore Mod Manager/DataFolder/Valheim/profiles/*` |
| Steam roots | `$XDG_DATA_HOME/Steam`, `~/.local/share/Steam`, `~/.steam/steam`, `~/.steam/root`, Flatpak Steam `~/.var/app/com.valvesoftware.Steam/.local/share/Steam` and `.../data/Steam`, snap `~/snap/steam/common/.local/share/Steam` | `%ProgramFiles(x86)%\Steam`, `%ProgramFiles%\Steam`, the default `C:\Program Files...\Steam` folders, and the registry values `SteamPath` and `InstallPath` | `~/Library/Application Support/Steam` |

> **Note:** only the Linux Gale layout was seen on a real machine. The Windows, macOS and Flatpak paths follow each app's conventions and were
> tested on fake directory trees. Treat them as unverified on real installs.

Rules:

* **Gale** profiles come from three sources, de-duplicated by real path: the folders in `<app dir>/valheim/profiles/`; the same under
  `dataDir` from Gale's settings (a custom data folder is found); and every Valheim row of Gale's database (`profiles(name, path, game_slug)`
  in `data.sqlite3`). The database is read from a temporary copy of `data.sqlite3` plus `-wal` and `-shm` (Gale writes through WAL); the
  `auth` table is never read. `gamePrefs.valheim.dirOverride`, when it contains `BepInEx`, becomes a `game` target named
  `Valheim (Gale game folder)`.
* **Steam** libraries are the Steam roots plus every `"path"` in `steamapps/libraryfolders.vdf`. In each library `steamapps/common/Valheim`
  becomes `Valheim (Steam)` and `steamapps/common/Valheim dedicated server` becomes `Valheim dedicated server`, **only if the folder
  already contains `BepInEx`**. Proton installs are the same Windows build in the same folder, so they are found the same way. Setting up
  BepInEx under Proton is outside this tool.
* **Custom** targets come from `launcher.json` and from `--add-target`. The path may be the profile, game or server root, its `BepInEx`
  folder, `BepInEx/config`, or `BepInEx/config/BetterWorlds`. A custom path equal to an auto-detected root is not listed twice.
* A profile folder counts even without a `BepInEx` folder yet.
* **BetterWorlds installed** means any `BetterWorlds.*.dll` under `BepInEx/plugins` (searched 6 levels deep). **Version** is the
  `version_number` of the nearest `manifest.json` whose `name` matches BetterWorlds, else the DLL's version resource, else an empty string.
* **Worlds** are the folders in `<configDir>/worlds/` whose name matches `^[A-Za-z0-9][A-Za-z0-9._ -]{0,127}$` and that contain
  `bw_world.json` or any `*.json`, newest first.
* **defaultId** is `lastTarget` if it still exists; else the newest by activity (`BepInEx/LogOutput.log` or the config dir) among targets
  with BetterWorlds installed; else among non-server targets; else any; `null` when there are none.
* **hereId** (0.11.2): when the Studio runs from inside a profile (`<profile>/BepInEx/plugins/<package>/Studio/`, the launcher passes it as `$BETTERWORLDS_PROFILE`), that profile's id; it is then
  `defaultId` too (the Send to Game drop-down selects it first), and the watcher watches that profile's config folder. The fallback config folder is then per-user,
  `<config home>/BetterWorlds/config/BetterWorlds` (copied once from the Studio's own `config/BetterWorlds` if that has files), because a mod update replaces the Studio folder; a dev checkout keeps
  `tools/config/BetterWorlds`.

### World fields

The Director writes `worlds/<key>/bw_world.json`; the launcher matches its field names case-insensitively.

| API field | Source |
|:--|:--|
| `name` | `WorldName`, else the folder name without a trailing `_<digits>` |
| `modified` | newest mtime of files directly in the folder, ISO-8601 UTC `YYYY-MM-DDTHH:MM:SSZ` |
| `designMode` | `DesignMode` is `true` (missing or null is `false`) |
| `origin` | `Origin`: `""`, `"manual"`, `"legacy-bc"`, `"bc-upgrade"` |
| `legacyBC` | `origin == "legacy-bc"` |
| `upgradedFromBC` | `origin == "bc-upgrade"`, or `BcUpgrade` starts with `Upgraded from` |

## Files the launcher writes

Only these names, only inside `<target>/BepInEx/config/BetterWorlds/` (or `worlds/<key>/` below it).

| File | Request section | Worldgen file | World only | Templates only |
|:--|:--|:--|:--|:--|
| `world.json` | `files` | yes | no | **yes** |
| `lands.json`, `mountains.json`, `oceans_worldgen.json`, `roads.json`, `rivers.json`, `altbiomes.json`, `biomemap_names.json` (0.11.2), `noisestack.json` (0.11.2) | `files` | yes | no | no |
| `heightmap.cfg`, `altbiomemap.txt`, `locationmap.txt`, and (0.11.2) `spawnmap.txt`, `vegetationmap.txt`, `paintmap.txt`, `terrainmap.txt` | `text` | yes | no | no |
| `heightmap.png`, `heightmap-fine.png`, `biomemap.png`, `altbiomemap.png`, `forestmap.png`, `heatmap.png`, `locationmap.png`, `terrain_delta.png`, and (0.11.2) `coldmap.png`, `lavamap.png`, `roughmap.png`, `spawnmap.png`, `vegetationmap.png`, `no_spawns_mask.png`, `nospawns.png` (read back; the Studio writes `no_spawns_mask.png`), `paintmap.png`, `mossmap.png`, `terrainmap.png` | `binary` | yes | no | no |
| `maps_worldgen.json` (0.11.2) | `files` | yes | **read only**: Load from Game returns it, an install is refused with `'maps_worldgen.json' is written by the game when a world is created and is never installed` (status 400) | - |
| `clearmask.clear` | `binary` (starts with `TARNCLR1`, at least 16 bytes; **never JSON**: under `files` it is refused as `is not a JSON file`) | yes | no | no |
| `placements.bcp` | `binary` (starts with `BCPL`, 36 B to 256 MiB) | **no** (a bake layer; changeable on a live world, `bw_bake load` applies it) | no | no, templates **or** any existing world |
| `lakes.json`, `oceans.json`, `weather.json`, `routes.json`, `towns.json`, `better_locations_config.json`, `vegetation.json`, `better_spawns_config.json`, `betterdungeons.json` | `files` | no | no | no |
| `world_layers.json` | `files` | no | yes | no |

"Worldgen file" is the launcher's list for the terrain warnings below; the Director's `WorldConfigStore.IsWorldgenFile` is authoritative. A worldgen file sent to a world that is not in design mode
is written but only applies on the next load with **Resume design**. `roads.json`, `rivers.json`, `world.json` and `clearmask.clear` are adopted only by **new** worlds (the game side; the launcher
still writes them into an existing world's folder if you ask, but the game will not take templates for that world).

* **Stale fine heights.** Installing a `heightmap.png` without a `heightmap-fine.png` removes the destination's old `heightmap-fine.png` (a fine file belongs to one heightmap). The old file is in the
  backup folder, and the result carries `Removed <path>: a fine heightmap belongs to one heightmap, and this install brings a new heightmap.png without one (the old file is in the backup folder).`
  (or `could not remove the old heightmap-fine.png (...); delete it by hand, it belongs to the previous heightmap.` when that fails).
* **Stale design files (0.11.2).** One pure function decides them, `bw_targets.stale_files(payload names, present)` (`tools/bw_targets.py:130-154`); every removed file is in the backup folder
  first and listed under `removed` in the answer. A **complete design** is `heightmap.png` + `heightmap.cfg`, or a noise-only `noisestack.json` + `heightmap.cfg` without `heightmap.png`.

  | The install brings | Removes from the destination (when there and not sent) | Warning |
  |:--|:--|:--|
  | `heightmap.png` without `heightmap-fine.png` | `heightmap-fine.png` | `Removed <path>: a fine heightmap belongs to one heightmap, ...` |
  | a noise-only design | `heightmap.png`, `heightmap-fine.png`, `biomemap.png`, `biomemap_names.json` (`STALE_NOISE_ONLY`) | `Removed <paths>: this install is a noise-only design (noisestack.json and heightmap.cfg), and an earlier heightmap or biome map left beside it would shape the world under the noise (the old files are in the backup folder).` |
  | a complete design | `roughmap.png` (`Removed <path>: a roughmap belongs to the heightmap it was painted for, ...`), `heatmap.png`, `coldmap.png`, `lavamap.png`, `noisestack.json` (`STALE_WITH_DESIGN`: `Removed <paths>: a heat, cold or lava map belongs to the design it was made with, and this install brings <design> without it (the old file is in the backup folder).`; for `noisestack.json`: `Removed <path>: a noise stack belongs to the design it was made with, and this install brings <design> without one; left beside it the noise would go on top of the new heightmap (the old file is in the backup folder).`) | as shown. `<design>` is `a new heightmap.png and heightmap.cfg`, or `a noise-only design (noisestack.json and heightmap.cfg)` for a noise-only install (the roughmap and Better Continents map warnings use it too) |
  | a complete design | `spawnmap.png`, `spawnmap.txt`, `vegetationmap.png`, `vegetationmap.txt`, `no_spawns_mask.png`, `paintmap.png`, `paintmap.txt`, `mossmap.png`, `terrainmap.png`, `terrainmap.txt`, `forestmap.png` (each picture and each legend on its own: a legend not sent goes even when its picture is sent), and `nospawns.png` always (`STALE_BC_MAPS`, `STALE_MASK_ALIAS`) | `Removed <paths>: Better Continents' spawn, vegetation, paint, moss, terrain and forest maps, the exclusion mask and their legends belong to the design they were made with, and this install brings a new heightmap.png and heightmap.cfg without them (the old files are in the backup folder). Load from Game first to keep a world's maps in the design.` |
  | `biomemap.png` without `biomemap_names.json` | `biomemap_names.json` | `Removed <path>: it names the Expand World Data colours of the biome map it came with, ...` |

  A `heightmap.png` alone, or single files, remove nothing else. **Load from Game first** when a world's maps should survive a Send to Game: the Studio then holds them and sends them back unchanged.

**`world.json` is templates-only.** It is a world's size (`{ "WorldRadius", "EdgeSize", "Layout" }`, see `worlds-and-multiplayer.md`, "World size"), and the size is fixed when a
world is created. The launcher accepts `world.json` for `dest: "templates"` only; it is the inverse of `world_layers.json`, which is world-only.

- HTTP API: `POST /api/install` with `dest: "world:<key>"` and a `world.json` is refused with status 400 and
  `a world's size is fixed when it is created; world.json only goes into the templates`; the whole request is refused and nothing is written.
- The Studio leaves `world.json` out of a send to a world and says `world.json was not sent: a world's size is fixed when it is created; world.json only goes into the templates.`
- Command line: `--install <src> --target <t> --world <key>` drops `world.json` from the export, prints `Skipped world.json: a world's size is fixed when it is created; world.json only goes into the templates.`
  and installs the rest. Without `--world` (the templates) it is installed.
- Validation before anything is written: text that is not JSON gives `'world.json' is not valid JSON: <why>`, a non-object `'world.json' must be a JSON object`, and a `WorldRadius` or `EdgeSize`
  that is not a finite number `'world.json': '<key>' must be a finite number` (all status 400). A number outside the range is **written as it is** (the game clamps it) and the result carries a warning
  `world.json: <key> <v> is outside <lo>..<hi>; the game will use <clamped>.`; a `Layout` that is not `scaled` or `vanilla` warns `world.json: Layout '<x>' is not one of scaled, vanilla; the game will use "scaled".`;
  a total (`WorldRadius + EdgeSize`) over 65,500 m warns `world.json: beyond a 65.5 km radius the save uses an extended sector scheme and float precision drops to about 8 mm at 100 km; this needs an in-game check.`
- Every install into the templates that carries it adds the warning `world.json sets the size of worlds created from now on: radius <R> m + edge <E> m (<layout>). A world's size is fixed when it is created, so worlds that already exist keep theirs.`

## HTTP API

Base `http://127.0.0.1:<port>`. All responses are JSON with `Cache-Control: no-store` and `X-Content-Type-Options: nosniff`, and **never**
carry CORS headers. Errors are `{ "ok": false, "error": "<message>" }` with status 400 (validation), 403 (security), 404 (unknown target,
world or path), 405, 411, 413 or 500.

### Security rules

These apply to every request, static pages included:

1. `Host` must be exactly `127.0.0.1:<port>` or `localhost:<port>` (case-insensitive). This blocks DNS rebinding and reverse proxies.
2. If `Origin` is present it must equal `http://<that Host>`.
3. If `Sec-Fetch-Site` is present it must be `same-origin` or `none`.
4. Every `/api/*` request needs the header `X-BetterWorlds-Launcher: 1`.
5. Only `GET`, `POST` and `DELETE` are served on the API (`HEAD` only on static files). `OPTIONS`, `PUT` and `PATCH` are refused.
6. File names come only from the whitelist. Every final path is resolved (symlinks included) and must stay inside the target root. World keys
   must match the key pattern; `_backup` is rejected.
7. Body caps: `/api/install` 600 MiB, every other POST or DELETE body 1 MiB. `Content-Length` is required (411 otherwise). Large bodies are
   spooled to disk. A body up to 16 MiB over the cap is drained so the 413 can be read; a larger one just closes the connection.

### Endpoints

#### GET `/api/info`

```json
{ "launcher": true, "version": "0.11.2" }
```

#### GET `/api/targets`

```json
{
  "targets": [
    {
      "id": "gale-984f9794c5",
      "kind": "gale",
      "name": "My Profile",
      "configDir": "/home/me/.local/share/com.kesomannen.gale/valheim/profiles/My Profile/BepInEx/config/BetterWorlds",
      "betterWorlds": { "installed": true, "version": "0.11.2" },
      "worlds": [
        { "key": "Alpha_123456", "name": "Alpha", "modified": "2026-10-18T12:00:00Z",
          "designMode": true, "origin": "manual", "legacyBC": false, "upgradedFromBC": false }
      ],
      "root": "/home/me/.local/share/com.kesomannen.gale/valheim/profiles/My Profile"
    }
  ],
  "defaultId": "gale-984f9794c5",
  "hereId": null
}
```

`root` is an extra field beyond the minimal contract. `modified` is `""` when no time is available.

#### POST `/api/targets/custom`

Request `{ "path": "/abs/path" }`. Response `{ "ok": true, "target": { ... } }` with kind `custom`. 400 for a relative path, a missing folder
or a folder without `BepInEx`.

#### DELETE `/api/targets/custom/<id>`

Also accepted: `DELETE /api/targets/<id>`, `DELETE /api/targets/custom?id=<id>` (or `?path=`), and a JSON body `{ "id": ... }` or
`{ "path": ... }`. Response `{ "ok": true }`. Only `custom` targets can be removed (400); an unknown one is 404.

#### POST `/api/install`

```json
{
  "target": "gale-984f9794c5",
  "dest": "templates",
  "files":  { "mountains.json": { "ranges": [] }, "lakes.json": { "Lakes": [] } },
  "text":   { "heightmap.cfg": "World Size = 10000\n" },
  "binary": { "heightmap.png": "<base64>", "biomemap.png": "<base64>" }
}
```

* `target`: id, name or unique fragment. `dest`: `"templates"` (the default when omitted) or `"world:<key>"`; the world's folder must already exist
  (the launcher never creates one).
* `files` holds whitelisted JSON files as objects (written UTF-8, 2-space indent, trailing newline; `NaN` is rejected). `text` holds
  whitelisted text files as strings (`heightmap.cfg`; a JSON file sent as text must parse). `binary` holds PNGs as base64 (the PNG signature
  is checked).
* The whole request is validated first; any failure writes nothing. A name may appear only once across the three sections.
* Files about to be overwritten are copied to `<dest>/_backup/<UTC YYYYMMDD-HHMMSS-microseconds>/`; the newest 10 backup folders are kept.
  Each file is written through `<file>.<8 hex>.tmp` in the same folder, flushed to disk and renamed.
* On success `lastTarget` is saved in `launcher.json`.

```json
{ "ok": true,
  "written": ["mountains.json", "lakes.json", "heightmap.cfg", "heightmap.png"],
  "backupDir": null,
  "warnings": ["These are templates: they apply to worlds created from now on. Existing worlds keep their own copy."] }
```

`written` is relative to `configDir` (`worlds/<key>/<file>` for a world). `backupDir` is an absolute path or `null`.

#### GET `/api/world?target=<id>&dest=templates|world:<key>`

Returns the whitelisted files now in the destination, in the install shape `{ "files": {}, "text": {}, "binary": {} }`. JSON that is not an
object appears under `text`. PNGs and `clearmask.clear` are streamed as base64 under `binary`. `world_layers.json` appears only for a world. `world.json` is returned too (under `files`), for the
templates and for a world; the Studio's **Load from Game** reads the world's size from it. Every whitelisted file present is returned (the table above, 0.11.2's maps, legends,
`noisestack.json`, `biomemap_names.json` and the read-only `maps_worldgen.json` included). **`placements.bcp` is never returned**: a bake layer can be 256 MiB, so it is install-only (use
`bw_bake export` in game). Since 0.11.2 the answer also carries an `ewd` block (as `GET /api/ewd`). A `templates` destination with no folder yet returns three empty objects; an unknown world is 404.

#### GET `/api/ewd?target=<id>` (0.11.2)

Expand World Data's files in the target, read only, for the Studio's Expand World Data card: `{ "present", "dir", "files": [ { "path", "kind": "biomes" | "world", "size", "text" } ], "cfg", "skipped" }`.
It walks `BepInEx/config/expand_world/` (subfolders too) for `expand_biomes*.yaml` (kind `biomes`) and `expand_world*.yaml` (kind `world`), names matched without regard to case, in walk order (the Studio
puts them in EWD's own `Directory.GetFiles(...).Reverse()` order), plus `BepInEx/config/expand_world_data.cfg` as `cfg`. Limits: 4 MiB a file, 32 MiB in all, 256 files; more is listed under
`skipped` (`tools/bw_targets.py:1120-1185`).

### Warning texts

| Warning (verbatim, `<...>` filled in) | When |
|:--|:--|
| `BetterWorlds is not installed in this profile (no BetterWorlds plugin DLLs in BepInEx/plugins). The files were written, but nothing reads them until you install the mod.` | No `BetterWorlds.*.dll` found. "profile" becomes "game folder" or "server folder" for those kinds. |
| `These are templates: they apply to worlds created from now on. Existing worlds keep their own copy.` | A worldgen file sent to `templates`. |
| `World '<key>' is not in design mode: <files> apply on the next load only with F7 > Utilities > Resume design / allow live worldgen edits.` | A worldgen file sent to a world whose `DesignMode` is not `true`. |
| `Better Continents owns this world's terrain; these files (<files>) are ignored until you upgrade it to v13 in F7 > Utilities.` | A worldgen file sent to a world with `Origin` `legacy-bc`. The files are still written. |
| `Valheim is currently running with this profile. Terrain files apply when a world loads; settings that BetterWorlds hot-reloads (weather, spawns, currents...) update live. Restart the game for everything else.` | A matching game process was found. |
| `Valheim appears to be running (BetterWorlds could not tell which profile it uses). If it is this profile, restart the game or reload the world to pick the files up.` | A game process runs but the profile cannot be matched (mod-manager and custom targets). |
| `Valheim appears to be running. Restart the game or reload the world to pick the files up.` | Same for game and server targets. |

Process detection reads `/proc` on Linux, `tasklist` on Windows and `pgrep` on macOS, and looks for `valheim.x86_64`, `valheim.exe`,
`valheim_server.x86_64` or `valheim_server.exe`.

### Error messages

| Message | Cause |
|:--|:--|
| `no target given`; `unknown target '<ref>'` (404); `target '<ref>' is ambiguous: ...` | Bad `target` or `--target`. |
| `world '<key>' does not exist in this target (BetterWorlds creates a world's folder the first time the world is loaded)` | `world:<key>` has no folder. |
| `invalid world key`; `dest must be 'templates' or 'world:<key>'`; `destination resolves outside the target folder` | Bad or hostile `dest`. |
| `'<name>' is not a file BetterWorlds installs` | Name not on the whitelist. |
| `'world_layers.json' can only be installed into a world (dest world:<key>)` | World-only file sent to templates. |
| `a world's size is fixed when it is created; world.json only goes into the templates` | `world.json` sent to a world (`dest world:<key>`). Nothing is written. |
| `'<name>' must be a JSON object`; `'<name>' is not a PNG image`; `binary '<name>' is not valid base64` | Payload validation. |
| `'placements.bcp' is not a bake layer file (it must start with BCPL and be 36 bytes to 256 MiB)`; `'clearmask.clear' is not a Tarn clear mask (it must start with TARNCLR1)`; `'<name>' is not a JSON file; send it under text or binary` | Header checks of the two binaries and the wrong request section. |
| `nothing to install: files, text and binary are all empty` | Empty request. |
| `no BepInEx folder found in <path>. Pick the profile / game / server folder that contains BepInEx.`; `path must be absolute`; `folder not found: <p>` | Bad custom path. |
| `only targets you added by hand can be removed` | DELETE of a detected target. |
| `Content-Length is required` (411); `request body too large (limit 600 MiB)` (413) | Body limits. |
| `Host header not allowed`; `Origin not allowed`; `cross-site request refused`; `missing X-BetterWorlds-Launcher header` (all 403) | Security rules. |

### Inputs for `--install`

* **Folder**: files directly in it are taken by name; if none match and exactly one subfolder holds whitelisted files, that one is used.
* **Zip**: every member whose base name is whitelisted (members over 600 MiB are refused); others are reported as
  `Skipped (not a BetterWorlds config file): <names>`.
* **`bundle.json`**: either `{ "files": {}, "text": {}, "binary": {} }` (the API body without `target` and `dest`), or a flat object whose
  top-level keys are whitelisted names with object values.

## The CLIs

Run each as `python3 -B -I <script> ...`. The scripts add `tools/` to `sys.path` themselves because `-I` drops the script folder. Files are
JSON, read as UTF-8 (a BOM is tolerated). Writers save atomically and create folders. A preset command refuses to overwrite an existing
output without `--force`, except `spawns_cli.py preset` and `locations_cli.py`, which rewrite their config file in place.

| CLI | Subcommands |
|:--|:--|
| `tools/mountain-builder/mountain_cli.py` | `info`, `sample`, `create-preset`, `validate` |
| `tools/lake-designer/lake_cli.py` | `drain`, `info FILE`, `preset NAME`, `from-tarn FILE` |
| `tools/river-builder/river_cli.py` | `info`, `validate`, `normalize`, `profile`, `smooth`, `compact`, `expand`, `from-lines` |
| `tools/ocean-currents/ocean_cli.py` | `sample`, `preset NAME`, `info FILE` |
| `tools/route-builder/route_cli.py` | `info FILE`, `preset NAME`, `import-uo`, `import-valtima-roads`, `from-routes`, `merge`, `check` |
| `tools/flora-studio/flora_cli.py` | `info FILE`, `preset NAME` |
| `tools/weather-radar/weather_cli.py` | `preset NAME` (now including `storms`), `info FILE` |
| `tools/spawn-manager/spawns_cli.py` | global `--config`; `info`, `preset NAME`, `set KEY VAL` |
| `tools/location-studio/locations_cli.py` | global `--config`; `info`, `filter`, `defaults`, `pins`, `cairn-add NAME X Z`, `cairn-list` |
| `tools/blueprint-fitter/town_cli.py` | `scan [DIR]`, `smellatory-sync` |

### World size in the CLIs

The CLIs no longer judge coordinates against Valheim's 10 or 10.5 km. Commands that look at positions (`info`, `sample`, `preset`, `filter`, `cairn-add`, `smellatory-sync` and so on) take
`--world-radius M` (2000 to 100000) and `--edge-size M` (50 to 2000). Without them the size comes from the `world.json` beside the file you named, then from the `world.json` in the detected game
config folder, else 10000 and 500 (`bw_common.resolve_world_size`). A position outside the world's total radius (`WorldRadius + EdgeSize`) is reported as `(x, z) is <d> m from the centre, outside
this world (radius <R> m + edge <E> m)`; beyond 102000 m from the centre it is impossible in any world (`... is beyond the largest possible world (102000 m)`). The limit was 100500 m before this release and now allows the largest edge (2000 m). Run a CLI with `--help` to see which
subcommands take the two options. They do not write `world.json`; the launcher's `--migrate` does. Specifics: `mountain_cli.py validate` counts a node beyond 102000 m as a problem (exit 1) and a node merely
outside the world as a warning; `spawns_cli.py set` accepts `sanctuaryRadius` and `apexWildernessRadius` from 0 to 102000 (0 = automatic for the apex ring); `ocean_cli.py sample` scales its pole line (4000 m) by
`radius / 10000`; `locations_cli.py filter --quantity-scale` is described under Locations.

### Mountains

* `info [--json FILE]` lists ranges and prints validation warnings. `--json` defaults to `./mountains.json`.
* `validate [--json FILE]` prints each problem, then `OK` or `N problem(s)`; exit 1 on problems. It checks at least 2 nodes per range, node
  `height` within 50-600, lower-case `nodes`, and no keys that differ only in case.
* `sample --pos X Z [--base 45] [--json FILE]` evaluates terrain Y at a point. It ports `MountainSpineEngine.EvaluateRangeElevation`
  without crag noise, so it is approximate by about jaggedness x 0.18.
* `create-preset [--output FILE] [--force]` writes one range, "Spine of Ymir", 4 nodes.

```bash
python3 -B -I tools/mountain-builder/mountain_cli.py create-preset --output export/mountains.json
python3 -B -I tools/mountain-builder/mountain_cli.py sample --json export/mountains.json --pos -1500 500
```

### Lakes and rivers

* `lake_cli.py drain [--level 65] [--floor 60] [--width 2] [--radius 70]` prints the weir discharge `Q = 1.7 * width * head^1.5` and the level drop per hour.
* `preset {alpine-caldera|twin-tarns} [--x 1200] [--z 2400] [-o FILE] [--force]`; default output `./lakes_<preset>.json`. `info FILE` also reports the ranges, `Box` validity, `Cut`, the sea
  warning and duplicate keys. `from-tarn FILE [-o OUT] [--merge existing.json] [--force]` converts Tarn's `BepInEx/config/Tarn/<world>.txt` to `lakes.json`.
* `river_cli.py` (`rivers.json`): `validate [--lakes lakes.json] [--heightmap PNG --cfg heightmap.cfg] [--world world.json] [--json] FILE` (exit 1 on errors), `info`, `normalize`, `profile`, `smooth`,
  `compact`, `expand`, `from-lines [--kind river|stream] [--width W] [-o OUT] FILE` (GeoJSON or CSV). Full schema and codes: `water.md`.

### Oceans

* `sample [-x 0] [-z 0] [--max-speed 1.25] [--seed 0] [--season 0]` evaluates only the open-ocean stream term (no tide, coast or shallow fade).
* `preset {arctic-calm|arctic-storm|maelstrom} [-o FILE] [--remove-ashlands] [--remove-deepnorth] [--force]`. The two flags set
  `RemoveAshlands` / `RemoveDeepNorth`, which are baked into a world when it first loads. `info FILE` labels preview-only fields.

### Routes, roads, vegetation, weather

* `route_cli.py info FILE` (routes.json or roads.json; a waypoint `y <= 0` shows as `snap`); `preset {mountain-pass|coastal-highway} [-o FILE] [--force]`. The roads commands (`import-uo`,
  `import-valtima-roads`, `from-routes`, `merge`, `check`) are in `placement.md`; their output goes to `roads.json` in the game config folder, else the current directory (`-o`, `--config`, `--force`, `--merge`).
* `flora_cli.py info FILE`; `preset {dense-taiga|sparse-savanna|ancient-canopy|alpine-tundra} [-o FILE] [--force]`.
* `weather_cli.py preset {blizzard|hurricane|calm-meadows|ashlands-tempest|storms} [-o FILE] [--force]` (`storms` writes a `StormEvents` block: a storm every 20 to 60 minutes of play, 420 s long, range 160 m, own skies, announced); `info FILE` now also prints the storms and seasons and warns when
  `ForcedWeatherName` is not a real environment. Accepted names: Clear, Twilight_Clear, Misty, DeepForest Mist, Heath clear, LightRain,
  Rain, ThunderStorm, SwampRain, Snow, SnowStorm, Twilight_Snow, Twilight_SnowStorm, Ashlands_ashrain, Ashlands_ashrain_clear,
  Ashlands_CinderRain, Ashlands_storm, Ashlands_misty, Ashlands_meteorshower, Ashlands_SeaStorm, Mistlands_clear, Mistlands_rain,
  Mistlands_thunder, Darklands_dark, Eikthyr, GDKing, Bonemass, Moder, GoblinKing, Queen, Fader, nofogts.

The Studio's preset buttons use different values than these CLI presets.

### Spawns

Global `--config PATH` (a file, or a folder that gets `better_spawns_config.json` appended). Without it the CLI uses the first existing game
config folder (see "Config-folder detection"), else the current directory.

* `info`; `preset {balanced|sanctuary|apex|alpine}` replaces the whole file with the preset but keeps an existing `customZones`.
* `set KEY VALUE` sets one of `enableEcology`, `globalSpawnMultiplier`, `liftPeakAltitude`, `peakMaxAltitude`, `peakMaxTilt`,
  `peakStartAltitude`, `enableSanctuary`, `sanctuaryRadius`, `enableApexWilderness`, `apexWildernessRadius`, `apexStarBonus`. The value is
  `true`, `false` or a number. An unknown key prints `Error: unknown key '<key>'. Valid keys: ...`.
* Defaults when there is no file: ecology on, multiplier 1.0, the three feature switches off, `peakMaxAltitude` 4000, `peakMaxTilt` 65,
  `peakStartAltitude` 100 (metres above sea level), `sanctuaryRadius` 500, `apexWildernessRadius` 0 (automatic: 5000 m times the world's layout size), `apexStarBonus` 0.25. The presets `balanced`, `sanctuary` and `alpine` write 0 too; `apex` writes a fixed 2500. `set apexWildernessRadius 0` goes back to automatic.

### Locations

Global `--config PATH` as for spawns, for `better_locations_config.json`.

* `info`.
* `defaults [--skip on|off|inherit] [--keep LIST] [--count NAME=N] [--clear-counts]` edits `skipDefaultLocations`, `keepDefaultLocations` and `defaultLocationQuantities` (`placement.md`).
* `pins [png] [legend] [--grid exact|corner] [--list] [--json FILE]` checks a location map before the game does.
* `filter [--stability | --no-stability] [--max-slope M] [--water-clearance M] [--max-altitude M] [--quantity-scale area|vanilla|N]`. The slope stability filter is **off by
  default** (the same default as the game and the Studio). `--stability` switches it on, `--no-stability` off. `--quantity-scale` writes `quantityScale` (`placement.md`; a number must be 0.1 to 100);
  the key is written **only** when the option is given.
* `cairn-add NAME X Z [--y Y]` adds a map pin `{ name, x, y, z }`; `y` 0 lets the game use the terrain height. `cairn-list`.
* Every save forces `"configVersion": 2`. Defaults when the file does not exist: `enableStabilityFilter` false, `maxFootprintSlopeDelta` 16,
  `enableWaterClearanceFilter` true, `waterClearanceMargin` 1.5, `enableMountainSafety` true, `maxMountainLocationAltitude` 3500,
  `enableCairnWaymarking` true, `enableCustomLocationSeeding` true.

### Towns

* `scan [DIR]` lists `*.blueprint` and `*.vbuild` files with sizes.
* `smellatory-sync --name N [--x 0] [--z 0] [--y 0] [--radius 65] [--world BetterWorlds] [--smellatory-dir DIR] [--stronghold]` writes or
  updates a Circle territory in `<config folder parent>/TerroritySmellatory/worlds/<world>.json`
  (`{ "version": 4, "territories": [...] }`, flags `ShowOnMap, Sanctuary, IndestructibleBuildings, NoMonsterSpawns`, or only `ShowOnMap`
  with `--stronghold`). It refuses to overwrite a file it cannot read.

### Config-folder detection

`bw_common.find_config_dir()` returns the first existing `BepInEx/config/BetterWorlds` folder and never creates one. Order:

1. `$BETTERWORLDS_CONFIG`.
2. The config folder of every target the launcher discovers (r2modman, Gale including its database and custom data folder, Thunderstore Mod
   Manager, the Steam game, the dedicated server, and custom folders), the launcher's default target first. This is the same discovery as
   `--list-targets`.
3. Plain Steam game folders (`.../Valheim/BepInEx/config/BetterWorlds`, Flatpak Steam on Linux, `unity.IronGate.Valheim` on macOS).

`resolve_target(--config, file)` uses `--config` (a file, or a folder plus the file name), else the folder found above, else `./<file>` in the
current directory; it never falls back to the sample files in the repository. With several profiles, pass `--config` or set
`BETTERWORLDS_CONFIG` so the CLI cannot pick the wrong one.

## Packaging

`python3 tools/pack_betterworlds.py <version> [--check] [--force] [--include-guides] [--copy-to DIR]`

| Option | Behaviour |
|:--|:--|
| `version` | Required, `x.y.z` (a leading `v` is stripped); must equal `hexdist/manifest.json` `version_number`. |
| `--check` | Validate everything, print the DLL list with sizes and hashes, write nothing. |
| `--force` | Replace an existing `hexdist/BetterWorlds-v<version>-hexium.zip`. Other versions' zips are never touched. |
| `--include-guides` | Also ship `hexdist/*.pdf` and require `GUIDE-LICENSE.txt`. |
| `--copy-to DIR` | After building, copy only the zip into an existing directory. |

Checks (a failure prints `PACK FAILED: ...` and exits 1): manifest `name` matches `[A-Za-z0-9_]+`; `version_number` is `x.y.z` and equals the
argument; description is at most 250 characters; dependencies include `denikson-BepInExPack_Valheim-` and `ValheimModding-JsonDotNET-`, and
each is `Team-Name-x.y.z`; `README.md`, `LICENSE.md`, `THIRD-PARTY-NOTICES.txt` and `icon.png` exist in `hexdist/` and the icon is exactly
256x256; `CHANGELOG.md` has a `## [<version>]` heading; `hexdist/README.md` mentions the version; every module DLL in `MODULES` exists in
`modules/BetterWorlds.<Module>/bin/Release/net4.8/` and none is older (by more than 2 s) than the newest module `.cs` file. Nothing is deleted.
The zip is written to `*.zip.part` and renamed; archive timestamps are fixed to 1980-01-01; `hexdist/.pack-tmp-<pid>` is removed afterwards.
`Newtonsoft.Json.dll` is never bundled. `hexdist/plugins/` is a leftover build folder the packer ignores.

`hexdist/manifest.json`:

```json
{
  "name": "BetterWorlds",
  "version_number": "0.11.2",
  "website_url": "",
  "description": "Modular Valheim world generation: ...",
  "dependencies": [ "denikson-BepInExPack_Valheim-5.4.2360", "ValheimModding-JsonDotNET-13.0.4" ]
}
```

## Gotchas

| Symptom | Cause and fix |
|:--|:--|
| Studio shows no Send to Game targets, or the panel says to start the launcher | The page was opened from `file://` or another web server. Use the URL the launcher printed. |
| `403` `Host header not allowed` | The request's `Host` is not `127.0.0.1:<port>` or `localhost:<port>` (a LAN name or proxy). Browse to `localhost` or `127.0.0.1`. |
| `405` `OPTIONS not supported`, `use GET`, or `POST is only accepted on /api/*` | CORS is deliberately unsupported. Call the API from the page the launcher served. |
| Browser shows a network error instead of `413` | The body was far over the cap and the connection was closed. Send a smaller raster. |
| Warning `BetterWorlds is not installed in this profile...` | The mod is not installed in that profile. Install it. |
| Terrain files sent to a world do nothing | The world is not in design mode, or it is a Better Continents world. Read the warning; use **Resume design** in game (F7 > Utilities). |
| `world '<key>' does not exist in this target...` | Load the world once in game, or install to `templates`. |
| A zip or folder install reports `Skipped (not a BetterWorlds config file)` | Informational: README and other non-whitelisted files are ignored. |
| Preset files are not installed from a folder | Their default names (for example `oceans_arctic-storm.json`) are not whitelisted. Write them with `-o` to the canonical name (`oceans.json`). |
| `Error: <file> already exists; pass --force to overwrite it.` | Add `--force`. |
| `Note: <path> does not exist yet (...); starting from defaults.` | Spawns or locations CLI with no config file; one is created at that path when the command saves. |
| A CLI wrote into the wrong profile | Several profiles exist and detection picked the launcher's default. Pass `--config` or set `BETTERWORLDS_CONFIG`. |
| `./betterworlds: Permission denied` | The zip was built before executable bits were stored. `chmod +x betterworlds` or use `python3 betterworlds.py`. |
| `PACK FAILED: these DLLs are older than the newest C# source file; rebuild first` | Run `dotnet build BetterWorlds.sln -c Release`. |

## Playbooks

### Install into a Gale profile and send a first design

Goal: a Gale profile with the mod and a design installed as global templates.

1. In Gale choose Valheim, create or pick a profile, and install BetterWorlds. Confirm the two dependencies were added.
2. Open the profile folder and `cd BepInEx/plugins/RavenIronStudios-BetterWorlds/Studio` (Python 3 must be installed).
3. Run `python3 betterworlds.py --list-targets`. Your profile should show `v0.11.2` (the installed package's version) and, if it is the default, a `*`. `not installed` means no
   plugin DLLs are under the profile's `BepInEx/plugins` yet.
4. Browser route: `python3 betterworlds.py`, design in the pages, press **Send to Game**, choose the profile, destination `templates`, then
   **Send to game**. CLI route: export from the pages into a folder, then
   `python3 betterworlds.py --install ./myexport --target "<profile name>"`.
5. Verify: the response lists the files under `written`; `ls "<profile>/BepInEx/config/BetterWorlds"` shows them; `--list-targets --json`
   lists the world folders. Then start the game from Gale and create a new world: it snapshots the templates into its own world folder.
   Not yet tested in game.

Pitfalls: templates never change an existing world; `world:<key>` works only for worlds that already have a folder, and terrain files there
need design mode; do not edit Gale's hard-linked plugin files.

### Script a world entirely from the CLI

Goal: a complete template set with no browser.

```bash
set -e
T=tools; E=export; mkdir -p $E
P="python3 -B -I"
$P $T/mountain-builder/mountain_cli.py create-preset --output $E/mountains.json
$P $T/mountain-builder/mountain_cli.py validate --json $E/mountains.json
$P $T/lake-designer/lake_cli.py preset twin-tarns --x 1200 --z 2400 -o $E/lakes.json
$P $T/ocean-currents/ocean_cli.py preset arctic-storm -o $E/oceans.json
$P $T/route-builder/route_cli.py preset coastal-highway -o $E/routes.json
$P $T/flora-studio/flora_cli.py preset dense-taiga -o $E/vegetation.json
$P $T/weather-radar/weather_cli.py preset hurricane -o $E/weather.json
$P $T/spawn-manager/spawns_cli.py --config $E/better_spawns_config.json preset balanced
$P $T/location-studio/locations_cli.py --config $E/better_locations_config.json cairn-add "Hub" 0 0
$P $T/betterworlds.py --add-target /path/to/profile_or_game_folder_containing_BepInEx
$P $T/betterworlds.py --install $E --target "<profile name>"
```

Rules: write every file under its canonical name (`mountains.json`, `lakes.json`, `oceans.json`, `routes.json`, `vegetation.json`,
`weather.json`, `better_spawns_config.json`, `better_locations_config.json`); a folder install takes only whitelisted names. Heights in the
files are game Y (sea level = 30); mountain node heights must be 50-600; route `y <= 0` means "snap to terrain". The CLIs have no terrain or
layer support: for a heightmap use the Studio, or send `heightmap.png`, `heightmap.cfg` and `biomemap.png` yourself in a `bundle.json` or the
API.

Verify: the command prints `Installed 8 file(s) into <name> [<kind>] -> templates` and lists the files. Then run
`python3 -B -I $T/mountain-builder/mountain_cli.py info --json "<configDir>/mountains.json"`. This flow was run against a fake profile.

Pitfalls: `spawns_cli.py preset` overwrites an existing config but keeps `customZones`; without `--config` the spawns and locations CLIs write
to the first detected config folder, or the current directory.

### Install a design onto a dedicated server

Goal: get a design into the server's `BepInEx/config/BetterWorlds`.

* Server on the same machine (a `Valheim dedicated server` folder with `BepInEx`): `--list-targets` shows kind `server`. Run
  `python3 betterworlds.py --install ./myexport --target server` for templates, or add `--world "<name>"` for a world the server has already
  loaded once. A running server triggers the "Valheim appears to be running" warning; restart or reload to apply.
* Remote server: run the launcher on your PC and use **Download .zip instead** (or export from the pages). Copy the files into
  `<server>/BepInEx/config/BetterWorlds/` (templates) or `.../worlds/<name>_<uid>/` (one world), keeping canonical names. To keep the backups
  and path checks, mirror the folder layout locally (an empty `BepInEx/config/BetterWorlds` tree), `--add-target` it, `--install` into it,
  then copy the result.
* **A dedicated server creates a new BetterWorlds world by itself.** The first start with a world name that has no save and no world folder is a *new* world: it snapshots the templates
  **as they are at that moment** and starts in design mode. So install every template **before that first start**: `world.json` (the size), `roads.json`, `rivers.json`, `clearmask.clear`,
  `placements.bcp`, the maps, the module JSON. A template added later never reaches that world (`world.json`, `roads.json`, `rivers.json` and `clearmask.clear` can never be adopted by an
  existing world). Design mode ends when an **admin presses Finish design** in the F7 Studio (F7 > Utilities & Layers) from a client; until then the world is not frozen. An existing world keeps its
  own copy, and its terrain stays locked unless design mode is on. Clients receive the world profile and map files at join (join protocol 9; a world with a bake layer also needs BetterBakes on
  every client). Not yet tested in game.

Pitfalls: all 14 DLLs and both dependencies must be on the server; do not hand-edit a world's `bw_world.json`. See `worlds-and-multiplayer.md` (the dedicated server's first start) before
you start the server: the templates must be complete first.

### Package a release

Goal: `hexdist/BetterWorlds-v<version>-hexium.zip`.

1. Make the version consistent: `hexdist/manifest.json` `version_number`, a `## [<version>]` section in `CHANGELOG.md`, and the version
   mentioned in `hexdist/README.md`.
2. Build: `dotnet build BetterWorlds.sln -c Release`.
3. Dry run: `python3 tools/pack_betterworlds.py <version> --check`. It writes nothing.
4. Build the zip: `python3 tools/pack_betterworlds.py <version>` (add `--force` to replace an existing zip, `--include-guides` for the PDFs,
   `--copy-to <existing dir>` to copy only the zip).
5. Verify: the last line reads `Created hexdist/BetterWorlds-v<version>-hexium.zip (<MB>, sha256 <hash>)`; `unzip -l` shows 14 DLLs (BetterBakes and BetterDungeons are in the packer's `MODULES`) under
   `plugins/`, `manifest.json`, `BetterWorlds-source.zip` and the `Studio/` folder (the fold line `Studio/ (N files, ...)`), and no `Newtonsoft.Json.dll`.

Pitfalls: the packer never deletes, so stale `*.zip.part` files and old zips are yours to clean; the nested source zip is rebuilt from the
working tree each time, so stray files outside the exclusion list ship.
