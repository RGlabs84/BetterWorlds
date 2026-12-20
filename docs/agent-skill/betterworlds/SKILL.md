---
name: betterworlds
description: >-
  Operate, configure, troubleshoot and develop BetterWorlds 0.12.0, the modular Valheim world-generation mod
  (fourteen BepInEx plugins, preloader patcher BetterWorlds.Compat.dll, plus a browser Studio). Use it when someone wants
  to design or change a Valheim 1.0.32 world with BetterWorlds (terrain, heightmaps up to 16384 px, biome maps, Expand World Data
  biomes including The Wastes, alt biomes, realistic ridged-fBm mountain ranges, real-water alpine lakes, carved rivers and
  waterfalls, oceans and the poles, heat / cold / lava maps, weather, roads, towns, baked towns, locations, vegetation,
  spawns); use Better Continents 0.12.0 parity APIs (WorldApi v1, WorldRegionShader.API v1, BiomeApi, ServerSync, pole fixes);
  install via r2modman, Gale, Thunderstore, Steam or dedicated server; send a Studio design to the game; or run the v2.3 autotester.
---

# BetterWorlds agent skill

The entry point for an AI assistant that operates, designs for, debugs or develops BetterWorlds **0.12.0**. Read this file first: it
gives the mental model, the rules that keep a user's worlds safe, and which reference file to open. Then open that file (rarely more
than two). Everything here describes the code in the repository; the code is the truth, and every reference file gives file:line pointers.

> **Status (0.12.0 — Valheim 1.0.32, Better Continents 0.12.0 parity).** `BetterWorlds.Director` is **0.12.0** with preloader patcher
> `patchers/BetterWorlds.Compat.dll` (Valheim 1.0.30+ shims, early pole-fix claims, and EWD 1.86 `Heightmap.s_tempBiomeWeights` 32-slot
> `InitOnly` safety fix). `BetterWorlds.Director` also carries the `ModCompat130` `Vector2s` guard for EWD 1.86's `ClearAreasFromAdjacentZones`.
> Proven in-game on Valheim 1.0.32 (1920×1080 client autotest + 14/14 client & server `refcheck`).
>
> **Version numbers:** each module is versioned on its own; never derive one from another. 0.12.x / 0.11.x is numerically lower than older
> 1.0.x / 1.1.0 releases, so never decide "older" or "newer" by product version: the game and the Studio use format numbers
> (`configVersion`, join protocol 9, the marker's `FormatVersion`).

## What BetterWorlds is

Fourteen BepInEx plugins + 1 preloader patcher (`BetterWorlds.Compat.dll`) for Valheim **1.0.32** and a web Studio that runs outside the game.
The package carries the Studio as a `Studio/` folder beside the DLLs (it needs Python 3.8+ for its launcher).

| Plugin | What it does | Its main files |
|---|---|---|
| Director (core) | per-world config store, world size (radius up to 100 km), design mode, multiplayer sync, the F7 Studio, Live Bridge, zone regeneration, the map core (big maps, fine heights, forest map, High Terrain, Better Continents' terrain keys, paint / moss / terrain maps, biome precision, the exclusion mask, the twin guard), the alt-biome engine, Expand World Data by name, the BC upgrade and import (`bw_import`), the world export (`bw_export`), `bw_cache` | `world.json`, `maps_worldgen.json`, `heightmap.cfg` (read by all), `forestmap.png`, `heightmap-fine.png`, `paintmap.png/.txt`, `mossmap.png`, `terrainmap.png/.txt`, `no_spawns_mask.png`, `altbiomes.json`, `bw_world.json` |
| BetterLands | elevation profile, imported heightmap and biome map, EWD biomes, BC terrain keys, roughmap, noise stack, terrain delta, the brushes | `lands.json`, `heightmap.png`, `biomemap.png`, `biomemap_names.json`, `roughmap.png`, `noisestack.json`, `terrain_delta.png`, `altbiomemap.png/.txt` |
| BetterMountains | mountain ranges along polylines | `mountains.json` |
| BetterLakes | real-water lakes, rivers, streams, waterfalls | `lakes.json`, `rivers.json` |
| BetterOceans | currents, polar removal, heat / cold / lava maps, Ashlands water, Deep North extras, opt-in calm sea | `oceans.json`, `oceans_worldgen.json`, `heatmap.png`, `coldmap.png`, `lavamap.png` |
| BetterWeather | forced weather, storm cells and tracks, Devastating Storms, seasons | `weather.json` |
| BetterRoutes | roads in world generation, roads carved on load | `roads.json`, `routes.json`, `clearmask.clear` |
| BetterTowns | towns from blueprints | `towns.json` |
| BetterLocations | location seeds, location pins from a map, skipping defaults, `bw_pins` | `better_locations_config.json`, `locationmap.png/.txt` |
| BetterVegetation | density, treeline, flora zones, the vegetation map | `vegetation.json`, `vegetationmap.png/.txt` |
| BetterSpawns | spawn rate, stars, sanctuaries, the spawn map | `better_spawns_config.json`, `spawnmap.png/.txt` |
| BetterBakes | towns held as world data (the baked layer) | `placements.bcp` |
| BetterDungeons | dungeon resets on a clock, dressed dungeons, `bw_dungeon` (not yet tested in game) | `betterdungeons.json` |
| BetterCaves | nothing: a reserved placeholder | - |

**0.12.0 in one paragraph (BetterContinents 0.12.0 parity & Valheim 1.0.32).** Built for Valheim 1.0.32 (network 42) with the
preloader patcher `patchers/BetterWorlds.Compat.dll` (`SoftReference<T>.get_Name` and `BinarySearchDictionary<K,V>.SetValue` shims for
1.0.21 mods, early pole-fix call claims beside EWS 1.47 / EWD 1.86, and `Heightmap.s_tempBiomeWeights` 32-slot non-readonly initialization
for EWD 1.86 stability); real GPU **Pole Shader Swap & Pole Shader Regions** (`AssetsTools.NET` SoftRef bundle patcher producing patched
`Custom/Heightmap`, `Custom/Piece`, `Custom/StaticRock`, `Custom/Vegetation` shaders for ringless, Deep North, and Ashlands regions so
**Ashlands & Deep North Anywhere** render with their true biomes, weather, snow paint, lava, and shaders); `ServerSync` (floor `0.12.0`,
`Lock Configuration`, server-owned pole/shader/wastes settings); `BetterWorlds.WorldApi` v1, `WorldRegionShader.API` v1, and
`BetterWorlds.BiomeApi` (`wastes` `#D99940` pre-registered, wired to `LandsCoverage` for `CoversBiome`/`EdgeDistance`); `bw_poles` and
`bw_poleshader` console commands; Menus schema v2.1; **5-octave alpine mountain geomorphology** (`MountainSet.cs` mirrored bit-for-bit in
`tools/world_backdrop.js`); and **worldgen closed lake basin carving (`CarveBasin`)** in `BetterWorlds.Lakes` (`LakeBasinSet`, Harmony
Priority 325 between Mountains 400 and RiverCarve 320, mirrored in `world_backdrop.js` and `lake_builder.html`).

### Playbook: Building Realistic Mountain Ranges, Closed Lakes, Rivers, Waterfalls & Poles Anywhere
When an agent helps a user design a showcase or custom world in the Studio (`tools/betterworlds.py`):
1. **Start clean on dry continental land:** Always start from a clean **New World** and avoid placing mountain ranges or alpine lakes in Mistlands fog or straight across deep ocean (distance `1–3 km` from origin in Meadows/BlackForest gives crisp lighting and natural foothills).
2. **Realistic alpine mountain ranges (`mountains.json`):**
    - Use **2–3 branching spines** (e.g., an alpine horseshoe enclosing a glacial valley/cirque) with tapered foothill ends (`120–155 m`), dramatic interior peaks (`240–305 m` — avoid > 450 m over narrow corridors, which stretches Valheim's terrain texture into smooth walls), and alpine passes/cols (`180–210 m`).
    - Use **width `950–1250 m`**, **sharpness `1.35–1.60`**, and **jaggedness `0.55–0.75`** so the 5-octave domain-warped ridged-fBm engine carves sharp arêtes, transverse lateral buttress spurs, glacial gullies, and subtle rock benches where Valheim boulders, mountain caves, and snow pines spawn naturally.
3. **Closed alpine lakes & tarns (`lakes.json`):**
    - Place the tarn inside a mountain cirque or plateau and set **`"CarveBasin": true`** (in the Lake Builder UI: *Carve closed natural basin at worldgen*). Worldgen carves an organic angular bowl with a raised natural rim (`+3.2 m` lip) at Harmony Priority 325 so the lake is 100% closed (`touchedEdge=false`) with zero floating box edges.
    - Keep **`"LakeBodies": "basin"`**, **`"DepthScale": 1.0`** (avoid inflated depth scales or Mistlands fog that wash out water brightness), **`"Radius": 70–140`**, **`"BedDepth": 10–14`**, and **`"WaterLevel"`** slightly below the surrounding cirque wall (e.g. `108 m`).
4. **Carved rivers & real waterfalls (`rivers.json`):**
    - Link the outlet stream with string links **`"source": "lake:<lakeId>"`** and **`"mouth": "sea"`**, **`"kind": "stream"`**, and **`"settings": { "fallSlope": 0.8 }`** (must be strings, not objects, for 0 warnings).
    - Because `RiverCarve` runs at Harmony Priority 320 (right after `LakeBasinSet` at 325), the outlet cleanly breaches the tarn lip.
    - To create a dramatic **visible animated waterfall + plunge pool + rising mist**, include 5–6 closely spaced steep cliff points (e.g. dropping `30–40 m` vertically over `18–25 m` horizontal — slope `1.5–1.8 > fallSlope 0.8`), followed by a wider plunge-pool point (`width: 14–16 m`) and a gentle downhill canyon river to the sea.
5. **Ashlands & Deep North Anywhere + Expand World Data (`The Wastes`):**
    - Paint regions in `biomemap.png` on a pure-black `(0,0,0)` background (black = natural vanilla biomes everywhere else): **Ashlands `#FF0000`**, **Deep North `#00FFFF`**, **The Wastes `#D99940` (`217, 153, 64`)**.
    - In `com.wubarrk.betterworlds.cfg`, enable `[Poles] Pole Shader Swap (experimental) = true` and `Pole Shader Regions = true` so BetterWorlds patches Valheim 1.0.32's SoftRef bundles once (~12 s, cached) and applies true Ashlands and Deep North GPU looks wherever painted. Both the Studio (`ewd.js`) and `BetterWorlds.Lands` recognize `wastes` automatically via `BiomeApi`.

**0.11.5 in one paragraph.** BetterWorlds is a host of the BiomeUpgrade mod (soft dependency): the world's upgrade state is `biomeupgrade_state.json` in its profile folder, carried to clients in the join profile;
the painted biome map tells BiomeUpgrade which points it decides; `[BiomeUpgrade] GatedBiomes` (default `wastes`) are held back on explored ground; `wastes` has the legend colour (217, 153, 64); Expand World Data
1.79 and later is bound under its new type names. Nothing changes without BiomeUpgrade (`docs/BIOMEUPGRADE.md` in the repository).

**0.11.2 in one paragraph.** Expand World Data biomes on the biome map by name (`biomemap_names.json`); `coldmap.png` and `lavamap.png`
beside `heatmap.png` (any PNG); new worlds take the Ashlands and Deep North from the painted biome map when there is no heat / cold map;
full Better Continents 10 parity: its 13 terrain keys in `heightmap.cfg` (Override All off = the game's biome heights over your heightmap, roughmap,
alpha, noise, the centre clamp, Map Edge Drop-off, rivers, gaps), `Biome precision`, the spawn / vegetation / paint / moss / terrain maps
with their legends, the location exclusion mask, the 1 m twin guard, the noise stack and its four presets, `bw_export`, `bw_import`,
`bw_cache`, Better Continents' console words; the BC upgrade carries all of it; admin console commands reach a dedicated server and answer
back; deterministic builds. Each Studio feature has its control (`reference/studio.md`).

**Not features, whatever older notes say:** caves; bridges in game (a Studio preview only; a road has a gap at water); flotsam (preview
only); baking players' pieces in game (`bw_bake area` / `box` / `unbake`: Better Continents 10 does that in its own worlds); `bc mapds`,
`bc reload` and the `bc` value groups (BetterWorlds edits files instead); Better Continents' `.bcworld` cache file (`bw_cache` uses
`.bwworld`); the interfaces `IOceanPhysics`, `IVegetationDirector` (nothing implements them) and `IWeatherDirector` (BetterWeather implements it, nothing queries it). The twin guard **is** a
feature since 0.11.2 (a world rule, not the `vegetation.json` key `DeduplicationEnabled`, which is ignored).

## Golden rules

1. **Existing worlds never change.** Every 0.11.2 rule that would move terrain, hazards or placements is a flag in the world's
   `maps_worldgen.json`, written once at its first load: all **true** for a world created by 0.11.2 or later, all **false** for a world that
   existed before, for good (`reference/worlds-and-multiplayer.md`, "maps_worldgen.json"). A key or map an old world ignores is logged
   `... NOT USED: this world was made before BetterWorlds 0.11.2 ...` or `... is ignored for this world (made before BetterWorlds 0.11.2)`.
   Never edit `maps_worldgen.json` to switch a rule on: the terrain would move under what is built. To use a 0.11.2 feature, make a new world.
2. **New worlds take the 0.11.2 rules,** from the templates as they are when the world is created. Templates never change a world that exists.
3. **The server and every player run the same BetterWorlds** (0.11.2 everywhere; the six worldgen modules match; BetterBakes when the world
   has a bake layer; BetterDungeons when its table is dressed; Expand World Data when the biome map paints EWD biomes).
4. **Back up first.** Before anything that changes a world: the save (`<World>.db`, `<World>.fwl` in `worlds_local/`: Linux
   `~/.config/unity3d/IronGate/Valheim/worlds_local/`, Windows `%USERPROFILE%\AppData\LocalLow\IronGate\Valheim\worlds_local\`) and the world folder.
5. **Never edit a save, `bw_world.json` or `maps_worldgen.json` by hand; never move a `.BetterContinents` sidecar** (the upgrade and revert do
   that safely); **never create or edit `world.json` inside an existing world's folder** (a world's size is fixed when it is created).
6. **Prefer the launcher for writing files** (`betterworlds.py --install` or the Studio's **Send to Game**): a whitelist, atomic writes,
   backups, stale-file rules, warnings. By hand: canonical names only, copy the old file first.
7. **Never write into mod-manager plugin folders** (Gale hard-links them); write only under `BepInEx/config/`.
8. **JSON must be valid** (no comments, no trailing commas, no two keys that differ only in case).
9. **Get the datum right:** files carry game Y (sea level 30); `vegetation.json` `TreelineAltitude` and spawns `peakStartAltitude` are metres above sea.
10. **Do not package or publish** unless asked (`python3 tools/pack_betterworlds.py <version> --check` writes nothing). The Live Bridge is off
    by default; its token changes every game start.
11. **Be honest about limits:** core 0.12.0 client features (5-octave alpine mountains, `CarveBasin` closed lakes, 38 m waterfalls, Ashlands & Deep North Anywhere GPU shaders, EWD 1.86 coexistence, F7 Studio) are verified on Valheim 1.0.32 (`29/29` client autotest PASS); multi-client dedicated servers, huge (`>16 km`) worlds, baked towns, and live dungeon resets are offline-checked only. Float precision is ~8 mm past 65 km; the Studio's procedural preview is not Valheim's terrain; previews of Override All off, EWD heights, and biome precision are approximate.

## The mental model

**Two tiers.** Design in the Studio (`tools/`, served by `tools/betterworlds.py`) -> **Send to Game** writes the templates
(`BepInEx/config/BetterWorlds/`) or one world's folder -> create a world: it copies the templates once and starts in **design mode** -> tweak
live in the F7 Studio (edits regenerate the zones they touch; other players see them) -> **Load from Game** pulls the world back -> **Finish
design** freezes it (**Resume design** unfreezes).

**Files are the contract.** `BepInEx/config/BetterWorlds/` = the templates; `worlds/<name>_<uid>/` = one world (with `bw_world.json` and
`maps_worldgen.json`); settings in `BepInEx/config/com.wubarrk.betterworlds.cfg` (`[Sync] [Poles] [Compatibility] [BiomeUpgrade] [Worlds] [Multiplayer] [Studio] [LiveBridge] [General]
[Maps] [AltBiomes] [DesignMode] [Export]`) and `com.wubarrk.betterworlds.lands.cfg`; preloader patcher at `BepInEx/patchers/<Owner-Name>/BetterWorlds.Compat.dll`; everything is logged to `BepInEx/LogOutput.log`.
- **Worldgen files** are frozen with the world (writes refused unless design mode or the session unlock) and part of the client/server match;
  **runtime files** reload live. In a world with its own folder a worldgen file is never read from the templates.
- **New worlds only** (never adopted later, not even by **Adopt global templates**): `world.json`, `roads.json`, `rivers.json`, `clearmask.clear`,
  `placements.bcp`. `maps_worldgen.json` is never a template at all.
- The table of **every** file (sync kind, worldgen, template, gate, module, Studio, launcher, BC upgrade): `reference/worlds-and-multiplayer.md`, "Every world file".

**World size.** `world.json` `{ "WorldRadius": 2000..100000 (10000), "EdgeSize": 50..2000 (500), "Layout": "scaled" | "vanilla" }`, set when
a world is created and frozen (recorded in `bw_world.json`). Maps cover the square `2 * (World Size + Edge Size)` from `heightmap.cfg`
(defaulting to `world.json`), row 0 north. Never hard-code 10000 or 10500.

**Multiplayer.** The server is authoritative. Join protocol 9: JSON inline, pictures over BetterWorlds' map back channel (SHA-256, client cache,
resume); server-only files (`locationmap.*`, `vegetationmap.*`, `no_spawns_mask.png`) never leave the server. `[Multiplayer]
RequireMatchingClients` (true) kicks a mismatched client on a world BetterWorlds shapes. A dedicated server creates a new world by itself from
the templates **as they are at its first start**; an admin ends design mode from a client (**Finish design**). Admin console commands that need
the world's machine are sent to the server and answer back (`reference/worlds-and-multiplayer.md`, "Console commands").

**Better Continents worlds.** A world with a valid `.BetterContinents` sidecar runs on Better Continents 10 as before (legacy fallback).
**Upgrade to v13** (F7 > Utilities & Layers, or `bw_bcupgrade`, host or single player) carries its size, save and, since 0.11.2, every map it
has (heat, cold, lava, paint, moss, terrain, spawn, vegetation maps, the exclusion mask, biome precision, "no map edge", EWD biome names);
its terrain keys are already in the exported heights. A raw BC project or export becomes a **new** world through the import (F7 Import,
`bw_import`, `--migrate`). `reference/better-continents.md`.

## Where things live

| What | Where |
|---|---|
| r2modman / Gale / Thunderstore profiles | `~/.config/r2modmanPlus-local/Valheim/profiles/<name>`, `~/.local/share/com.kesomannen.gale/valheim/profiles/<name>`, `<config home>/Thunderstore Mod Manager/DataFolder/Valheim/profiles/<name>` (Windows: under `%APPDATA%`) |
| Plugins, Patcher, Studio | `<profile>/BepInEx/plugins/<Owner-Name>/` (fourteen `BetterWorlds.*.dll`), `.../Studio/`, and `<profile>/BepInEx/patchers/<Owner-Name>/BetterWorlds.Compat.dll` |
| Templates, world folders, settings, log | above |
| Client map cache | `<Valheim save data>/BetterWorlds/cache/` (`<sha256>.bin`, `index.json`); `.bwworld` seeds in `BepInEx/config/BetterWorlds/seed/` |
| Exports | `bw_export`: `BepInEx/config/BetterWorlds/projects/<world>/export-<time>/`; the BC upgrade: `.../legacy_bc_exports/<world>/export-<time>/`; `bw_cache export`: `<save data>/BetterWorlds/cache-files/` |
| Launcher settings | Linux `~/.config/BetterWorlds/launcher.json`, Windows `%APPDATA%\BetterWorlds\launcher.json` |
| Repository | `modules/BetterWorlds.<Module>/` (C#), `tools/` (Studio, launcher, CLIs, packer), `docs/` (these guides, `build_docs.py`), `CHANGELOG.md`, `hexdist/` |

`python3 tools/betterworlds.py --list-targets` answers "where are my files" (every profile, game and server folder, the version installed, the worlds).

## Task router

| The user wants to... | Read | Start with |
|---|---|---|
| Install BetterWorlds, run the Studio | `launcher-and-cli.md` | `--list-targets`; fourteen DLLs + BepInExPack + JsonDotNET; Python 3.8+ |
| Send a design to the game / load a world back | `studio.md`, `launcher-and-cli.md` | **Send to Game**; `--install <export> --target <name>`; mind the stale-file rules |
| Know what any file does, where it syncs, who reads it | `worlds-and-multiplayer.md` ("Every world file") | the table |
| Know what a `heightmap.cfg` key does | `terrain.md` ("Every heightmap.cfg key") | the table |
| Know any console command | `worlds-and-multiplayer.md` ("Console commands") | the table |
| Understand why an existing world ignores a 0.11.2 feature | `worlds-and-multiplayer.md` ("maps_worldgen.json") | the world's `maps_worldgen.json`; make a new world |
| Make a world bigger than vanilla | `worlds-and-multiplayer.md` (World size) | `world.json` in the templates, a new world |
| Terrain from a DEM / PNG; biomes; mountains; brushes | `terrain.md` | its playbooks |
| Use Better Continents' terrain keys, roughmap, alpha, noise, presets | `terrain.md`, `studio.md`, `playbooks.md` | "The game's biome heights over your heightmap", "Start a world from a Better Continents preset" |
| Spawn / vegetation / exclusion / paint / moss / terrain maps and their legends | `placement.md`, `terrain.md`, `better-continents.md` (legend formats), `studio.md` | `playbooks.md` "Paint a spawn, vegetation, exclusion, paint, moss or terrain map in the Studio" |
| Heat, cold, lava maps; hazards from the biome map; calm sea | `terrain.md`, `oceans-weather.md` | `playbooks.md` "Heat, cold and lava maps" |
| Expand World Data biomes | `terrain.md` (EWD biomes), `studio.md` | `playbooks.md` "Set up Expand World Data biomes" |
| Biome precision | `terrain.md` (Ground) | `bw_ground_bench`; `playbooks.md` "Choose Biome precision" |
| Upgrade a Better Continents world / import a BC export or project | `better-continents.md`, `launcher-and-cli.md` | `bw_bcupgrade status`; `bw_import list`; `--migrate` |
| Export a running world as a Studio project | `world-export.md` | `bw_export 4096` or F7 > Export |
| Spare players a big download | `worlds-and-multiplayer.md` ("The map back channel", **Pre-seeding the cache: `bw_cache`**), `playbooks.md` "Pre-seed a big world's download with bw_cache" | `bw_cache export`, the `seed/` folder |
| Alt biomes | `alt-biomes.md` | `bw_altbiomes`, `altbiomes.json` (`Grid` new in 0.11.2) |
| Lakes, rivers, streams | `water.md` | `lakes.json`, `rivers.json`, `bw_water` |
| Roads, towns, locations, vegetation, spawns, zone regeneration | `placement.md` | the module's JSON schema |
| Baked towns / dungeons | `bakes.md` / `dungeons.md` | `bw_bake info` / `bw_dungeon list` |
| Oceans, poles, weather, storms | `oceans-weather.md` | `oceans.json`, `oceans_worldgen.json`, `weather.json` |
| Host a server, a client is refused, an admin edits remotely | `worlds-and-multiplayer.md`, `playbooks.md` | the kick text; "A client is refused" |
| A log line or message you do not know | `playbooks.md` ("Troubleshooting 0.11.2 messages"), each file's Gotchas | grep the exact text |
| Connect the 3D page to a running game | `live-bridge.md` | `[LiveBridge] Enabled = true` |
| Change C# code, add a file type or a per-world rule, touch a shared hook | `developer.md` | "0.11.2 rules" (flag pattern, hook order, console trap, Harmony 2, PeerInfo hold, worker rules, deterministic builds) |
| Change Studio JavaScript | `studio.md`, `developer.md` | parity with the game's readers |
| Any common job step by step | `playbooks.md` | its index |

## Verify your work

Say which checks you ran.

| Check | Command |
|---|---|
| JSON parses | `python3 -m json.tool <file> > /dev/null` |
| Module files sane | `python3 -B -I tools/mountain-builder/mountain_cli.py validate --json <mountains.json>`; `tools/<studio>/<x>_cli.py info <file>`; `river_cli.py validate`; `route_cli.py check` |
| A location map's pins | `python3 -B -I tools/location-studio/locations_cli.py pins <locationmap.png>` |
| PNG format | read the IHDR (`magick identify -verbose <png> \| grep png:IHDR`); roles per file: `worlds-and-multiplayer.md` (Admin edits) |
| Files landed in the right profile | `python3 tools/betterworlds.py --list-targets --json`, then list the folder |
| `world.json` in range | `WorldRadius` 2000..100000, `EdgeSize` 50..2000, `Layout` `scaled` or `vanilla` |
| C# builds | `dotnet build BetterWorlds.sln -c Release -nodeReuse:false -p:UseSharedCompilation=false` (0 errors, 0 warnings) |
| A release would pack | `python3 tools/pack_betterworlds.py <version> --check` |

In game, `BepInEx/LogOutput.log` on a healthy start: `[BetterWorlds] Awakening Director v0.12.0...`, `[BetterWorlds] Director Harmony patches
applied successfully (<n>).`, `[ServerSync] BetterWorlds 0.12.0 (floor 0.12.0)...`, `[Poles] Connected to preloader claim hook BetterWorldsClaims...`,
`[BetterWorlds] Director initialized successfully.`, `[ModuleRegistry] Registered module 'BetterLands' v0.11.2 [Priority: 10]`. A world load:
`[WorldLifecycle] Config loaded for '<world>' (menu=False, key=<name>_<uid>, new=<bool>, ...)`, then for a new world
`[Maps] World '<name>': saved its worldgen rules into its profile (...) (new world).` (first load) and `[Maps] World '<name>': Better
Continents terrain keys: ...`; each module logs what it loaded (`bw_maps`, `bw_ground`, `bw_noise info`, `bw_poles`, `bw_poleshader` print
the same). Warning signs: `could not be applied` / `FAILED` in the Harmony summary, `is a worldgen input and this world is frozen. Not written.`,
`NOT LOADED`, `NOT USED`, `could not be read (...). Keeping the last good ...`.

**Report to the user:** each file you changed with its full path and what you backed up; the checks you ran; any features that remain offline-tested
only (multi-client dedicated server joins, `>16 km` worlds, baked towns, live dungeon resets); and exactly what to do next (create a new world,
**Resume design**, reload, restart the server, update every player).

## Reference files

| File | Covers |
|---|---|
| `reference/worlds-and-multiplayer.md` | templates and world folders, **every world file (table)**, **maps_worldgen.json (existing worlds never change)**, world size and sectors, design mode, admin edits, **console commands (table)**, join protocol 9, kick reasons, `bw_cache`, every Director setting |
| `reference/terrain.md` | `lands.json`, heightmap / biome map / delta formats, **every heightmap.cfg key (table)**, Better Continents' terrain keys and noise stack, heat / cold / lava maps, EWD biomes, ground maps and biome precision, big maps, High Terrain, mountains, brushes, layers |
| `reference/alt-biomes.md` | alt colours, `altbiomemap.png/.txt`, `altbiomes.json` (with `Grid`), `bw_altbiomes` and its Better Continents words |
| `reference/water.md` | `lakes.json`, `rivers.json`, `bw_water`, the river and lake pages |
| `reference/bakes.md` | BetterBakes: `placements.bcp`, `bw_bake`, the join rule, the API |
| `reference/dungeons.md` | BetterDungeons: resets, the table, `Place`, dressing, `bw_dungeon`, the join rule |
| `reference/oceans-weather.md` | `oceans.json`, `oceans_worldgen.json` (calm sea), polar removal, heat / cold / lava maps, Ashlands water, `weather.json`, storms, seasons |
| `reference/placement.md` | roads, towns, locations (pins, defaults, the exclusion mask, `bw_pins`), vegetation (vegetation map, twin guard, `bw_twins`), spawns (spawn map), zone regeneration |
| `reference/studio.md` | the web Studio: pages, export / import, Send / Load, EWD, heat / cold / lava, BC keys card, BC map painters, noise card and presets, the 3D page |
| `reference/launcher-and-cli.md` | install, the launcher (flags, whitelist, **stale-file rules**, HTTP API incl. `/api/ewd`), `--migrate`, `bw_import`, the CLIs, packaging |
| `reference/live-bridge.md` | the game's local HTTP API for the Studio |
| `reference/better-continents.md` | detection, legacy fallback, Upgrade to v13 (what it carries, `maps_worldgen.json`), revert, the import rules, **the legend formats** |
| `reference/world-export.md` | `bw_export`, the Export tab, `[Export]`, the output folder |
| `reference/developer.md` | architecture, module API, the World size API, **0.11.2 rules (per-world flags, hook order table, console trap, Harmony 2, PeerInfo hold, server-only zones, workers, deterministic builds)**, build, verification |
| `reference/playbooks.md` | cross-area recipes, the **0.11.2 playbooks**, **Troubleshooting 0.11.2 messages**, the index of every area playbook |
