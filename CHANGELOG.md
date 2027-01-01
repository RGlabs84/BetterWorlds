# Changelog

## [0.12.3] - 2027-01-01 — Water for Everyone Who Joins

- Fixed: lakes, streams and waterfalls from `lakes.json` and `rivers.json` stayed dry for every player who joined a server. Their beds were carved, but the water never started, because the game begins loading the map before the server's files arrive. Hosts and single player always had it.
- Changed: waterfalls look like falling water. Three sheets thrown clear of the rock, speeding up and breaking white on the way down, with spray and churning foam at the foot. The old single sheet never moved.
- No world generation, map file or setting changed. 0.12.x servers and players mix; the water shows for players on 0.12.3.

## [0.12.2] - 2027-01-01 — Caves Stay Caves, Everywhere

- Changed: every DLL now names the release it belongs to. The code is 0.12.1's; that version was only on Thunderstore and GitHub. Servers that check files by hash need the new set.

## [0.12.1] - 2027-01-01 — Caves Stay Caves

Made to live with Azumatt's HearthBelow (tested with 0.7.1). World generation is unchanged, and no map file needs a change.

- Fixed: regenerating a zone deleted the caves HearthBelow had dug there when the zone held no hoe or paint edit. Digs now count as ground edits and stay.
- Fixed: caves could stay filled in until a relog when a regenerated zone took long to come back.
- Added: a zone with caves is never regenerated while a player's build or a tamed animal is in it or in a zone next to it, also not with *Include zones with player builds*. Before, a furnished cave could collapse. The report says which zones were left alone for this (`CaveHome`).
- Fixed: edits deeper or higher than 8 m were cut to the game's own limit when HearthBelow merged duplicate terrain data of a zone.
- Changed: deep underground, HearthBelow's cave ambience always goes before BetterWeather's forced or storm weather.
- Changed: HearthBelow's dig controls rest while the F7 Studio is open (both use Left Alt).
- Fixed: leaving a world of a size other than the game's own logged an error and drew the whole minimap once more for nothing.
- Fixed: a hitch of 90 to 190 ms in the pole shader swap whenever new materials came in.

## [0.12.0] - 2026-12-19 — Better Continents Parity, Alpine Worlds & Poles Anywhere

Full Better Continents 0.12.0 parity on Valheim 1.0.32 (client autotest 29/29 PASS), realistic 5-octave alpine mountain ranges, closed worldgen mountain lakes, animated waterfalls, Ashlands & Deep North Anywhere GPU shader relocation, and the `BetterWorlds.Compat.dll` preloader patcher.

### Realistic Alpine Mountains, Closed Lakes & Waterfalls
- Added: 5-octave ridged-multifractal alpine terrain synthesis in BetterMountains with domain-warped peaks, arêtes, cirques, talus aprons, and automatic alpine biome/snow transitions.
- Added: `CarveBasin` worldgen terrain carving in BetterLakes (`Carve closed natural basin at worldgen` in BetterLakes Studio) so elevated mountain tarns hold water naturally inside a closed rock bowl without rim leaks.
- Added: multi-metre animated waterfalls with foam, mist, sound, and plunge-pool carving for elevated lake outlets and mountain streams.
- Fixed: elevated lake lighting and water shader rendering so alpine tarns render with natural depth and colour instead of washing out.
- Updated: BetterMountains and BetterLakes Web Studio tools plus the AI Agent Skill (`docs/agent-skill/betterworlds/SKILL.md`) for 0.12.0 alpine mountains, closed lakes, waterfalls, and Poles Anywhere workflows.

### Ashlands Anywhere, Deep North Anywhere & Better Continents 0.12.0 Parity
- Added: `patchers/BetterWorlds.Compat.dll` BepInEx preloader patcher — claims snow-paint and weather-ring hooks early (`Claim Pole Fixes Early`), adds Valheim 1.0.30+ compatibility shims (`SoftReference<T>.Name`, `BinarySearchDictionary.SetValue`), and widens `Heightmap.s_tempBiomeWeights` (`InitOnly` stripped, length 32) so Expand World Data 1.86+ mixed-biome zones never crash on Valheim 1.0.32.
- Added: `PoleShaderSwap` and `PoleShaderRegions` (`[Poles] Pole Shader Swap (experimental)` and `Pole Shader Regions`) with ILRepack-merged `AssetsTools.NET` and `System.Memory` shims — relocates compiled-in Ashlands and Deep North GPU shaders to painted regions anywhere on the map or to stretched pole rings.
- Added: `ServerSync` config synchronization (`[Sync] Lock Configuration` plus server-owned `[Poles]` and `[BiomeUpgrade]` settings).
- Added: public `WorldApi` v1, `WorldRegionShader.API` v1, and `BiomeApi` cross-mod APIs, plus `bw_poles` and `bw_poleshader` console diagnostics.
- Fixed: `ModCompat130` bridges Expand World Data 1.86's `ClearAreasFromAdjacentZones` against Valheim 1.0.32's `ZoneSystem.PlaceVegetation(Vector2s)` signature.
- Fixed: removed redundant Unity 6 AssetBundle reload in `PoleOwners.Refresh()` that could fault `bw_poles`.
- Changed: upgraded in-game F7 BetterWorlds Studio to Menus v2.1.

### Store & Documentation
- Changed: upgraded store README to README Schema v4.1.2 with 10 verified 1920×1080-captured screenshots (in-game alpine showcase, Poles Anywhere, F7 Studio, and Web Studio Hub / Mountains / Lakes).
- Changed: updated `CHANGELOG.md` to Schema v4.1.2 format (`# Changelog`) and `tools/pack_betterworlds.py` to forge and check Schema v4.

## [0.11.5] - 2026-11-24 (working tree, not published)

BetterWorlds becomes a host of the BiomeUpgrade mod, which adds a custom Expand World Data biome (first user: MonkeyMagicMan's The Wastes) to a new world or to a world that is already played, without changing the ground that was explored. Nothing changes for a world without BiomeUpgrade: BetterWorlds loads and plays exactly as 0.11.4 did, and the worldgen version (`WorldgenVersion`, the number that makes up the join hash) is unchanged, so 0.11.4 and 0.11.5 join each other on every world that has no BiomeUpgrade state. Not yet tested in the game: the adapter was checked offline (`tools/test-harness/biomeupgrade`, details in `docs/BIOMEUPGRADE.md`).

### BiomeUpgrade host
- Added: BetterWorlds registers itself as a host of BiomeUpgrade (soft dependency `wubarrk.biomeupgrade`; no BiomeUpgrade type is touched while the plugin is absent). It keeps a world's upgrade state in the world's own profile folder, `biomeupgrade_state.json` (written atomically, the previous version kept as `.bak`, never adopted from the templates, never moved by "Reset world to vanilla"; an older BetterWorlds does not know the name and ignores it).
- Added: the points the painted biome map decides are reported to BiomeUpgrade (`CoversPoint`), so its relabel stays out of them. The order of the `GetBiome` patches is now explicit and tested: Expand World Data's prefix, then BetterLands (VeryHigh), BetterMountains (High), BetterOceans (Low), and BiomeUpgrade's relabel last.
- Added: with BiomeUpgrade installed, the biomes listed in the new setting `[BiomeUpgrade] GatedBiomes` (default `wastes`) take effect from the painted map only where BiomeUpgrade says the ground is not legacy: not on explored ground, and never while the world's rivers are drawn. They bring their biome's heights on a world made before 0.11.2 too. Without BiomeUpgrade nothing about painted pixels changes.
- Added: the join profile carries the state to every client before the world starts. A server that has a state refuses a BetterWorlds older than 0.11.5 (when `RequireMatchingClients` is on, and says so otherwise), and a client without BiomeUpgrade is refused with the reason. After the world loads, the client compares BiomeUpgrade's own copy of the state with the server's and logs an error if they differ.
- Added: BiomeUpgrade's backup request is answered with a verified copy of the save and of the profile folder in `<profile>/biomeupgrade_backup/<time>_<label>/` (outside the save tree).
- Added: `tools/test-harness/biomeupgrade`, an offline harness for all of the above, with a stand-in for BiomeUpgrade's API (`contract-stub`) so it builds and runs before the real plugin is final.

### Expand World Data biomes
- Fixed: Expand World Data 1.79 and later moved `BiomeManager` to `ExpandWorldData.Biome.BiomeManager` and `WorldInfo` to `ExpandWorldData.Compatibility.WorldInfo`. BetterWorlds looked only for the old names, so with 1.79 or later biomes painted by name read as no opinion, and Expand World Data was never told the world's size. Both names are now tried, the new one first.
- Added: `wastes` has a fixed legend colour, (217, 153, 64), in the Studio and in the in-game biome brush (Expand World Data's own map colour for The Wastes), so every world's `biomemap_names.json` agrees.
- Added: when Expand World Data rebuilds its names and a biome the map paints has disappeared, the log says so as an error with the biome's name (it was already a warning at world start for a name that never resolved).
- Checked, no change needed: `biomemap_names.json` already keeps Expand World Data biomes by NAME; the map stores the legend's index and the bit is asked from Expand World Data at run time and again after each reload.

### Documentation and tools
- Added: `docs/BIOMEUPGRADE.md` (what BetterWorlds does for BiomeUpgrade, with the game facts it rests on), and the answer to whether BetterWorlds adopts a legacy world: yes, once, by default (`AdoptTemplatesIntoLegacyWorlds`), but not its size, roads or rivers.
- Changed: the store README is now forged from `README.src.md` (README schema v3.1); the packer forges and checks it.
- Fixed: the packer's README check named schema v2.
- The module DLLs are rebuilt, so a server that whitelists them by checksum (AzuAntiCheat) needs the new Director and Lands.

## [0.11.4] - 2026-11-01

Compatibility release: rebuilt and checked against Valheim 1.0.21 (network version 41, world version 42). No worldgen change, and no change to any module's code; 0.11.3 and 0.11.4 join each other fine.

- Checked: every Harmony patch and the multiplayer profile sync against the 1.0.21 game code. The join gate reads the game's network version from the running game, so it follows the new number by itself. The map-cache patch behind the lake-water map paint still fits: 1.0.21 builds a new map cache for a world saved before it, and BetterWorlds paints the lakes on that fresh map as before.
- Changed: BepInExPack Valheim 5.4.2360 (BepInEx 5.4.23.6) is the dependency.
- Changed: the website link is now https://ravenirongames.com/.
- Fixed: the Location Studio no longer names a Valheim patch version in its text.
- The module DLLs are rebuilt (new bytes, same code), so a server that whitelists them by checksum (AzuAntiCheat) needs the new set.

## [0.11.3] - 2026-10-20

Studio performance and documentation fixes only; no worldgen change. 0.11.2 and 0.11.3 join each other fine.

### Studio performance
- Fixed: painting could pause the page for seconds, worsening the more you painted, to the point of a full lockup. The freehand Lasso tool recorded a point on every mouse-move with no limit, so a slow drag could leave a polygon with thousands of vertices.
- Fixed: the paint-stroke rasteriser (every redraw: the painter's own view, the overview, the nav bar's thumbnail) tested every pixel against every stroke's polygon one vertex at a time instead of filling each row's spans; the more paint strokes a world had, the slower every single edit got.
- Fixed: the heat / cold / lava map overlay rebuilt its cache (re-filtering the hazard brush strokes, and then a string cache key) on every sampled pixel instead of once per redraw; the more hazard brush strokes a world had, the slower every edit got.
- Added: a Studio performance log (`studio-log.ndjson`, in BetterWorlds' per-user config folder) and a frame-hitch / heartbeat watchdog, so a future lockup leaves a trail even if the page never recovers.
- Added: the same per-stage timing, slow-run warning and studio-only watchdog for the in-game design-mode pipeline (`DesignDiagnostics`).

### Documentation
- Fixed: the store README and user guide said an admin could run `bw_bcupgrade` (and `bw_bcupgrade revert`) from a dedicated server; the code allows only the host (single player) or the dedicated server's own console, never a remote admin's client console.
- Fixed: the README, user guide, AI skill guide and the Studio's own `Heightmap Override All` tooltip called that key's "false" setting "game terrain plus BC features" - the same name Better Continents uses for its own, unrelated no-heightmap "game-terrain mode". Reworded every instance to "the game's biome heights over your heightmap" and cross-referenced the two so they are no longer confused.

## [0.11.2] - 2026-10-20

New behaviour applies to worlds created with 0.11.2 or later; existing worlds keep their terrain.
Players and the server must all run 0.11.2: 0.11.1 cannot join a 0.11.2 server.

### Expand World Data
- Added: Expand World Data biomes in the Studio (palette, painting, "Game decides" brush) with EWD's own placement simulated in the preview.
- Added: EWD biomes in the in-game F7 Lands brush, and the Studio reads your profile's EWD yaml files.
- Added: biomemap_names.json keeps EWD biomes by name; a player whose game lacks EWD is told which biomes are missing.

### Heat, cold and lava maps
- Added: coldmap.png (the Deep North) and Coldmap Scale, as in Better Continents; a cold map added to an existing world applies there too.
- Added: lavamap.png; transparent pixels keep the game's own lava.
- Added: Studio heat, cold and lava brushes, and "derive from biomes".
- Added: new worlds take the Ashlands and the Deep North from the painted biome map when there is no heat or cold map.
- Fixed: the F7 project import and design-mode uploads refused heat maps in colour.
- Fixed: the Ashlands water colour follows a heat map or EWD's Ashlands on vanilla-size worlds too.
- Fixed: the Studio's Boiling Hot Ocean swatch erased the world.

### Better Continents parity
- Added: heightmap.cfg terrain keys: Heightmap Blend, Add, Mask, Override All, Alpha, Mountain Noise, Mistlands Noise, Mountains Allowed At Center, Map Edge Drop-off, Rivers, Ashlands Gap, Deep North Gap.
- Added: Heightmap Override All = false (the game's own terrain over your heightmap), with roughmap.png and Roughmap Blend.
- Added: Map Edge Drop-off = false removes the world edge; = true drops the land at the rim as Better Continents does.
- Added: spawn map, vegetation map, paint map, moss map and terrain map, each with its legend.
- Added: the location exclusion mask (no_spawns_mask.png or nospawns.png).
- Added: Biome precision (0 to 31) in heightmap.cfg.
- Added: the vegetation twin guard, and bw_twins to find and remove twins.
- Added: bw_export (also bc_export) and a Studio Export tab: export any world, vanilla included, as a Studio project.
- Added: bw_import (also bc_import): import a Better Continents export, project or preset, at the main menu, in game or on a dedicated server; an earlier design's maps in the templates are kept as .bak.
- Added: bw_pins locs, bosses, show and hide.
- Added: bw_ground and bw_ground_bench.
- Added: the Better Continents upgrade carries the cold, lava, spawn, vegetation, paint, moss and terrain maps, the exclusion mask, biome precision, EWD biome names and "no map edge".
- Fixed: the Better Continents upgrade lost spawn maps, vegetation maps, exclusion masks and biome precision without a warning.
- Fixed: the upgrade left land at the world's rim that Better Continents had dropped into the sea.
- Fixed: importing a Better Continents export with alt biomes added random alt biomes on top of the planted ones.
- Fixed: a Better Continents biome map in its own colours was read as the nearest default biome.
- Fixed: F7 also opened Better Continents' window when both used F7; a notice now names the clash.
- Added: Better Continents' noise stack (noisestack.json): noise layers, masks, warps and blend modes, seeded by the world's seed.
- Added: Better Continents' four presets (Continents, Pangaea, Swirls, Vanillaish), in the Studio and through bw_import presets.
- Added: bw_noise info and bw_noise reload.
- Added: bw_cache (also bc_cache): a .bwworld file that pre-loads a big world's maps, so joining players download nothing.
- Added: Better Continents' alt-biome commands in bw_altbiomes (info, show, hide, export, rebuild, set, clear, reroll and the value words), through design mode.
- Added: bw_maps info, bw_minimap clouds and scr, and bw_savepreset (a bw_export).
- Added: [DesignMode] Debug Reset Command.
- Added: altbiomes.json Grid (WorldEdge / Vanilla), carried from Better Continents projects by F7, bw_import, the Studio and --migrate.
- Added: an opt-in calm Deep North sea that follows the cold map (oceans_worldgen.json DeepNorthCalmSea; the drawn waves still follow the game's own ring).

### Studio
- Added: Better Continents keys card, roughness and game-terrain brushes, start position editor.
- Added: painters with legends for the spawn, vegetation, exclusion, paint, moss, terrain and forest maps.
- Added: a noise card with the four presets, a layer editor and a preview at your seed.
- Added: the Studio is its own Studio/ folder in the package; it needs Python 3.
- Fixed: Send to Game left an old heat, cold, lava, rough or Better Continents map behind when the new design had none (the old one is backed up).
- Fixed: Load from Game dropped heightmap.cfg keys the Studio had no control for.

### Fixes
- Fixed: an admin's bw_pins, bw_zonesreset and bw_dungeon ran on their own client instead of the dedicated server; they now run there and answer back.
- Fixed: a client was locked out when the world named an EWD biome the server's EWD did not know either.
- Fixed: a failed multi-file design upload could keep half the new files.
- Fixed: rebuilding no longer changes the DLLs of unchanged modules (fewer anti-cheat whitelist updates).
- Fixed: the Studio launcher's banner showed late, and it wrote __pycache__ into the Studio folder.
- Added: log lines for a location the game could not place, and for a dungeon spawner that falls back to its donor.

## [0.11.1] - 2026-10-20

- Fixed: players could not join dedicated servers running ServerSync mods ("the server did not start the world within 90 s").
- Fixed: slow first-time world downloads on those servers.
- 0.11.0 and 0.11.1 can join each other.

## [0.11.0] - 2026-10-19

### Better Continents parity, a full systems audit fix, and the design workflow

BetterWorlds is the successor to Better Continents, and this release picks up from Better Continents 0.10, so it is numbered 0.11.0. Every module starts at 0.11.0 and is versioned separately after this release.

0.11.0 has three parts:
1. The fixes from a full audit of 1.1.0, the last BetterWorlds build before this one.
2. The **two-tier design workflow**: you design in the web Studio, send it into your mod-manager profile, then tweak terrain, biomes, mountains and water live in game with everyone connected.
3. **Better Continents parity**: what Better Continents 10 does that BetterWorlds did not, brought over and extended (world size up to 100 km, alt biomes, baked towns, roads, big maps, real-water lakes and rivers, the weather port). See "Better Continents parity (new)".

0.11.0 fixes the findings of a full audit of 1.1.0 (`AUDIT v1.1.0/audit-betterworlds-1.1.0.md`). Several 1.1.0 features were stubs, or behaved differently from what their notes said. Those are now either implemented or labelled honestly. **None of this has been played in game yet.**

What has been verified:
- The solution builds clean: 0 errors, 0 warnings.
- Every Harmony patch class (90) passes a static check of targets and parameter names against the Valheim 1.0.17 and 1.0.20 client and server assemblies. Most apply with real Harmony offline; none has been applied in a running game.
- Offline harnesses pass for the logic that can run outside Unity, including the Director (861 checks), Lands (120,527), BetterBakes (6,189), BetterLakes water (850) and rivers (139), the alt-biome engine (420 on four game builds), roads (185), and the sector maps (1,015).
- The in-game test plan for the audit fixes is in `AUDIT v1.1.0/fix-status-1.2.0.md` (the file keeps the name it was written under).

What still needs in-game testing: **everything**. In particular multiplayer joins and live design pushes, every world larger than vanilla, big maps, alt biomes, baked towns, roads, rivers and lakes, storms, terrain and biome edits, zone regeneration, UI, and the Better Continents upgrade.

#### Design workflow (new)
- **Send to Game / Load from Game.**
  - The Studio launcher finds r2modman, Gale (including custom data folders), Thunderstore Mod Manager, Steam and dedicated-server installs. It writes your design into the right profile, either as templates for new worlds or into an existing world, and keeps backups.
  - Load from Game brings a world, including the tweaks you made in game, back into the Studio.
  - The same is available from the command line (`--list-targets`, `--install`).
- **Design mode.**
  - New worlds start in design mode. Terrain, biome, mountain, lake and ocean-pole edits apply live, from the F7 Studio or from the web Studio.
  - The biome grid and terrain are rebuilt only for the edited area. The edited zones are then **regenerated**: trees, rocks and locations re-spawn on the new ground, and a location that no longer fits moves to the nearest valid spot in its zone.
  - Zones with player builds (and the zones next to them) are protected and listed. Edits that touch them, and whole-world regenerations, ask first and show an estimate.
  - Click **Finish design** when the world is ready, and its terrain locks.
- **Live with everyone.**
  - Design edits are pushed to every connected player. Late joiners catch up.
  - Admins can edit from their own client. Uploads are validated, conflicts between two admins are detected, and a refused upload rolls back.
  - Crossplay admins can edit only if `[Multiplayer] AllowCrossplayDesignAdmins` is on.
- **New in-game tools.**
  - A **world terrain brush** (hold H) writes a 1 cm delta layer, `terrain_delta.png`, on top of the final terrain. The Studio can show it, edit it and bake it into a heightmap.
  - A **biome brush** (hold O) paints `biomemap.png`. Only painted pixels have an opinion, and painted biomes win over the automatic Mountain label.
  - The local sculpt brush moved from G, which is Valheim's radial menu, to U.
  - All keys are configurable in `[Studio]` with clash warnings, and Valheim's own action is hidden while a brush key is held.
- **Better Continents worlds (v11/v12) keep working.**
  - They run on the Better Continents plugin, exactly as before, including alt-biomes, wide sectors, baked placements and BC's own sync. BetterWorlds leaves their terrain alone.
  - BetterWorlds offers a crash-safe, revertible **Upgrade to v13**. It uses BC's exporter with a height range that doesn't clip, and backs up BC's settings outside the save folder.

#### Better Continents parity (new)
- **World size, up to 100 km.**
  - A world can have a radius of 2,000 to 100,000 m (200 km across) and an edge of 50 to 2,000 m. The size is set in the Studio's **New World**, written to a new file, `world.json` (`WorldRadius`, `EdgeSize`, `Layout`), and sent to the global templates only.
  - **The size is chosen when the world is created and never changes.** Design mode, an admin, a new design, **Adopt global templates** and **Reset world to vanilla** all leave it alone, and the config store refuses every write to a loaded world's `world.json`. The first load also records the size in the world's `bw_world.json`, so a `world.json` that is later edited, deleted or dropped into a world that had none is overruled and put back (the edited copy is kept as `world.json.bak`). A world made before this release stays at the vanilla size.
  - Layout `scaled` (the default) stretches Valheim's own layout by radius / 10,000: the biome bands, the Ashlands and Deep North rings, location distances, vanilla lakes and rivers, the alt-biome grid and the minimap. Layout `vanilla` moves only the edge, as worlds from the oldest Better Continents were made.
  - The number of ordinary locations grows with the area, so a big world is not emptier: `quantityScale` in `better_locations_config.json` is `"area"` (default), `"vanilla"` or a number from 0.1 to 100. Boss altars, unique locations and the start temple keep the game's counts. It applies while a new world's locations are generated, and is off with Expand World Data.
  - **Sectors and saves.** The game files every object into 512 x 512 sectors, which reach about 16.4 km. Each world gets one of three sector maps, chosen from its total radius (radius plus edge) and recorded in the world: `vanilla` (the game's own, up to 16,350 m), `wide` (up to 65,376 m; **Better Continents 10's map, line for line**, so a wide Better Continents save loads unchanged) and `x16` (up to 102,000 m; BetterWorlds' own, readable only by BetterWorlds). A world that cannot get the sectors it needs is not loaded and nothing is saved over it. In `wide` and `x16` worlds the game's 20 km clamp on saved positions is removed.
  - The size reaches every player inside the join profile and is applied before the world starts. With **Expand World Size** installed it lays the world out and BetterWorlds' stretching stays off; **Expand World Data** is told the size.
  - The biome grid of a big world is built on every processor core (Lands `ParallelBiomeGridLoad`, on by default). Past 65 km from the centre the game's positions are precise to only about 8 mm (4 mm below that).
  - Studio: **New World** and the sidebar take a radius from 2,000 to 100,000 m (six presets: 10, 16.35, 24.5, 32.7, 65 and 100 km), an edge size and a layout. The overview gets a scale bar, a higher zoom limit and brush sizes that grow with the world, and the previews use the scaled biome bands and polar rings. The 3D page scales its camera, fog and fly speed. The F7 Utilities tab shows `World size: radius R m + edge E m (layout)`.
- **Alt biomes** (the alt-biome engine, ported from Better Continents 10).
  - **Plant** any of Valheim's 32 alt biomes where you paint them: alt colours inside `biomemap.png` (what VALtima writes), or an `altbiomemap.png` overlay with an `altbiomemap.txt` legend (Better Continents 10's format). Four alts that sit on several base biomes (Mushroom, Lantern, Bones, Menhir) need the overlay to choose their base biome.
  - **Tune the random ones** with `altbiomes.json`: a mode (`Random`, `PlantedOnly`, `Off`), a fixed seed, chance and amount multipliers, region size and distance scales, and per-alt-biome overrides. The random rules scale with the world size.
  - The Studio's painter has the 32 alt colours as swatches and the hub has an **Alt biomes** panel; the in-game biome brush (hold O) paints them too. The old "only nine colours are read" limit and the "Keep Better Continents alt-biome colours" checkbox are gone.
  - Every machine builds the same regions from the same synced bytes, and a client reports two hashes to the server, which logs a match or a difference and never kicks. `bw_altbiomes` shows the engine state, the region under you and the hashes. `[AltBiomes] Enabled = false` hands everything back to the game (restart needed). Design mode repaints alt biomes live.
- **BetterBakes, a new plugin (the thirteenth).**
  - A **baked town** is held as world data instead of objects: a world's `placements.bcp` (Better Continents' baked-placements format 1, byte for byte, so VALtima's compiler writes it). Every client draws the buildings and has their colliders, and the town costs no objects, no save size and no network traffic once it is delivered. Pieces with a state (doors, crafting stations, containers) are real objects, seeded once and protected from damage and removal.
  - A new world takes the templates' `placements.bcp` at creation. A layer can also carry ground, ground paint and a no-vegetation mask for the town.
  - **A world with a baked layer needs BetterBakes on every client** (see "Behaviour changes", join protocol 9). A rebake in a running world is pushed to joined players without a terrain rebuild.
  - Console `bw_bake` (`info`, `check`, `load`, `undo`, `export`, `orphans`, `drop`, ...): every word that changes the world is a dry run until you add `confirm`. The F7 Studio has a **Baked** tab. Baking players' own pieces in game is not in this release; Better Continents 10 still does that in its own worlds.
  - Zones with baked buildings are protected from design-mode zone regeneration, like player builds.
- **BetterDungeons, a new plugin (the fourteenth): the dungeon engine, v1.**
  - Keeps, places, pins and resets dungeons. Valheim's own dungeons that `keepDefaultLocations` keeps (for example `@dungeons`) are managed, and a named Valheim dungeon can be **placed at chosen coordinates** (for example a Crypt3 at a graveyard). Placing into a zone with player builds or a baked town is refused.
  - **Resets**: every 3 hours of world time (a setting), only for a dungeon someone has entered, 20 s after the last player left, never with a player inside. The rooms are rebuilt from the same seed, and a reset keeps tombstones, player-built pieces (a chest with items, a bed, a portal) and tamed creatures. If the rebuilt rooms would differ while something is kept, the reset is rolled back, and that dungeon is not tried again for 10 minutes or more. Dungeons already in the world when BetterDungeons first loads start as not entered, so they are reset only after a player has gone in. No reset runs before a player has connected. A dedicated server's world clock only runs while a player is online.
  - A dungeon table (`betterdungeons.json`, or another mod's own table) names each dungeon's creatures and chests. Two hooks let another mod dress the creatures and fill the chests; VALtima uses them for its UO layer. A built-in plain dresser and filler cover worlds without such a mod.
  - Console `bw_dungeon` (`list`, `status`, `reset`, `place`, `clock`, `pause`, `resume`, `reload`, `report`), and a **Dungeons** tab in the F7 Studio.
  - **A world whose dungeon table dresses creatures or chests needs BetterDungeons, at the server's exact version, on every client.** Other worlds don't.
  - For mod authors: the Director's new `WorldConfigStore.RequireModuleForJoin(moduleId)` / `ReleaseModuleForJoin(moduleId)` let any module make itself required for joining the current world (BetterDungeons uses it).
  - **Fixed (found on a real 1.0.20 dedicated server): a dungeon you place on the map is never skipped by the Director's zone regeneration, never placed a second time by the game, and never multiplied.** A table dungeon whose mouth lies outside its donor's biome (a Crypt3 on Meadows) was left alone by design-mode edits and `bw_zonesreset`; it now takes any ground. A row nobody pins or places no longer gets a random copy in a world that keeps the game's own locations, and Better Locations' area scaling can no longer multiply it. The log is clean at start: no "Duplicate locations found" error and no false "donor not registered" warning.
- **Roads built into world generation.**
  - New file `roads.json`: roads are painted (dirt or paved) and kept clear of trees, rocks and bushes by the game's own vegetation placement, on the server and every client, in a world of any size, with zero objects and zero save bytes. A road can optionally carve an earthwork (a flat bed with a smooth shoulder). By default no paint goes on wet cells, so a road has a gap at a river or lake; there are no bridges or fords.
  - The existing `routes.json` (carve into the loaded ground, host with a local player) still works; `MaxRoutes` is 1024. A road drawn in the Studio goes to `roads.json` when design mode is on and to `routes.json` otherwise, and the Routes tab says which.
  - `clearmask.clear` carries a cleared-vegetation mask; `bw_roads` (`status`, `check`, `sweep`, `rebuild`, `import`) and the Routes tab can remove trees that already stand on a road (a preview first, then `confirm`).
  - Imports from VALtima and Uo2Bc: `route_cli.py import-uo` and `import-valtima-roads`. UO's inter-town roads default to paved, 4 m wide, with a 1.5 m tree-free margin, on dry ground only.
- **Maps, big maps and locations.**
  - **Big maps.** Heightmaps and biome maps up to **16,384 px** across (`[Maps] Max Map Size`, default 16384). A map over 8,192 px is held as compressed tiles, decoded on first read under `[Maps] Map Memory` (default 512 MB). A 16,251 px heightmap needs about 60 MB as tiles instead of about 528 MB. The values read are identical to a flat map's.
  - **Fine heights**: `heightmap-fine.png` beside `heightmap.png` adds 4 more bits of height, so the steps shrink from centimetres to millimetres. Also a **forest map** (`forestmap.png`), a **heat map** (`heatmap.png`, read by Oceans) and **High Terrain** (Better Continents 10's six groups of patches for very high ground: what counts as inside a dungeon, random events, ground rays, AI navigation, altitude limits, the Valkyrie; automatic when the heightmap is read at a Heightmap Amount above 5).
  - `heightmap.cfg` is read by one parser for Lands, forest, heat and High Terrain. The importer and the launcher accept it.
  - **Location pins.** `locationmap.png` with `locationmap.txt` places named locations exactly where you paint a block of colour, when the world's locations are generated. `bw_pins apply` puts a changed map into zones nobody has generated. They are server-only files and are never sent to players.
  - **Skip default locations**: `skipDefaultLocations` in `better_locations_config.json` (or `Skip Default Locations` in `heightmap.cfg`) removes the game's own locations after the start, the pins and the seeds are placed; `keepDefaultLocations` keeps chosen ones. `bw_zonesreset` and the Locations tab reset the zones of dungeons and crypts.
- **Water: real lakes at any height, rivers, streams and waterfalls** (BetterLakes, ported from Tarn 0.5.0).
  - Lakes are real vanilla water at any height: boats float, you swim, the minimap shows them. The shape is the basin the ground makes. They still drain through a trench you dig and refill.
  - New file `rivers.json`: a **river** is a channel carved into the terrain at sea level (ships sail it); a **stream** is a groove above sea level with real stepped water and **waterfalls** where it drops steeply. Trees, rocks and bushes stay off lake beds and out of stream grooves.
  - New Studio page **Rivers** (the Studio's navigation has 13 links now) and a Rivers tab in F7. Console `bw_water`. With the Tarn mod installed, BetterWorlds builds no lake or stream water and leaves it to Tarn; rivers still carve.
- **Storms, seasons and the ocean link** (BetterWeather, ported from Ragnarok's Wrath 0.29.0).
  - **Devastating Storms**: a real random event (banner, timer, music and replication are the game's) that the host starts on a real-time schedule at a random player away from any base. Every player needs BetterWorlds to see one. With Ragnarok's Wrath installed, BetterWorlds schedules none.
  - **Seasons**: a value read from Seasonality, Seasons by shudnal, Ragnarok's Wrath or, failing those, BetterWorlds' own count of world days. No gameplay multipliers.
  - **Biome skies** (storm cells use the sky of the biome they are over), **cell surge**, and FireFront fires put out by BetterWorlds' rain.
  - **Ocean link**: the season turns and weighs the ocean currents, and a running storm raises the current up to `StormSurgeMultiplier` (1 to 4, default 1.6). `WeatherCurrentsEnabled` in `oceans.json` switches the link off.
  - The Weather Radar studio has Devastating Storms and Seasons panels; the Oceans studio has the season and surge controls.
- **Launcher and tools.**
  - `betterworlds.py` installs and reads the new files: `world.json` (templates only), `roads.json`, `rivers.json`, `altbiomes.json`, `altbiomemap.png` and `.txt`, `heightmap-fine.png`, `forestmap.png`, `heatmap.png`, `locationmap.png` and `.txt`, `clearmask.clear` and `placements.bcp`. Installing a new `heightmap.png` removes the old `heightmap-fine.png` (backed up), because a fine file belongs to one heightmap.
  - `--migrate` now also takes `heightmap-fine.png`, `locationmap.txt` and `heatmap.png`, copies `export.cfg` or `valtima-bc.cfg` to `heightmap.cfg`, writes `world.json` from World Size and Edge Size (never overwriting), turns `Skip Default Locations` into `skipDefaultLocations`, and turns the cfg's alt-biome `Mode` (Random / PlantedOnly / Off) into `altbiomes.json`, so a world Better Continents ran without alt biomes stays without them. It also carries files already in BetterWorlds' format: `rivers.json`, `roads.json`, `altbiomemap.png`/`.txt`, `altbiomes.json` and `clearmask.clear`. The launcher also installs BetterDungeons' table, `betterdungeons.json`.
  - Every CLI reads the world's size from `world.json` next to the file and accepts `--world-radius` and `--edge-size`.
- **The Better Continents upgrade carries more.** It now brings over the fine heights, the forest map, the heat map, **alt biomes** and the **baked layer** (with BetterBakes installed), and keeps the world's **size and save**, wide worlds included. The map size choice includes 16,384 px. Not carried: Better Continents' random-placement rules for alt biomes, game-terrain mode, and its in-game bake undo folder.
- **Dedicated servers create worlds from the templates.** A dedicated server that starts with a world name that has no save makes a new BetterWorlds world by itself from the templates as they are at that moment, in design mode. Put every template in place before the first start. An admin ends design mode from a client with **Finish design** (F7 > Utilities & Layers).

#### Save safety (critical)
- **Locations are no longer deleted from saves.** 1.1.0 vetoed `ZoneSystem.RegisterLocation`, which also runs when a world loads. That silently dropped saved locations, including Bonemass altars. The veto is gone.
  - The stability filter is now opt-in. It is off by default and runs only during a new world's location generation.
  - It never touches bosses, unique or shoreline locations.
  - Config files from 1.1.0 (no `configVersion`) are always read with the filter off.
- **"Remove Ashlands / Deep North" changes only the actual polar rim.**
  - 1.1.0 flattened everything beyond z = ±4000 m, about a quarter of the world for each toggle. 0.11.0 uses the vanilla ring formulas, blends the seabed over 250 m, and labels the rim Ocean exactly where the terrain is under water.
  - Locations that exist only in a removed biome are disabled before generation. In 1.1.0 they threw an exception that could stall world creation.
  - The polar setting is now a world-creation setting, baked into each world on its first load. Existing worlds keep their poles.
- **Layer Unbake restores exactly what it changed.** It no longer zeroes nearby hoe work, lake cuts and ground paint. Layers are per-world, not shared between worlds. Delete is now "Forget", which keeps the terrain.
- **The TerroritySmellatory bridge edits safely.**
  - Unknown fields are preserved.
  - A backup is written first, and an unreadable file is never overwritten.
  - It uses the correct key and flag names.
- **"Wipe wild creatures" never kills bosses**, never kills anything that sets a progression key, and asks for confirmation.
- **Painting no longer creates lava.** Vertex paint preserves the alpha channel, which holds the Ashlands lava and Mistlands masks.

#### Worlds, profiles and multiplayer
- **Per-world configuration.**
  - Every world gets its own folder, `BepInEx/config/BetterWorlds/worlds/<name>_<uid>/`.
  - A new world adopts the global templates once, when it is created.
  - Worldgen inputs are frozen while you are in a world that is not in design mode.
  - Utilities also has "Adopt global templates" and "Reset world to vanilla". Reset moves files to a backup folder; it does not delete them.
- **Bug C fixed at the root.** The Lands profile is saved per world in `lands.json` and applied before world pre-generation. Restarting no longer regenerates a profiled world as vanilla.
- **Multiplayer sync.**
  - The server or host holds each joining player and sends its world profile before the player's world generator starts.
    - JSON is sent inline. Map PNGs, `terrain_delta.png` and other world data stream over a **back channel modelled on Better Continents**: 128 KiB packets, each with a checksum, flow-controlled, with a progress bar.
    - Each map is cached by SHA-256 (`[Multiplayer] MapCacheMaxMB`), so a reconnect only downloads what changed, and an interrupted download resumes.
    - Players never copy map files by hand.
  - The server repeats vanilla's password, ban and capacity checks before sending anything. It streams to at most 2 joiners at a time and queues the rest, with each join's bytes and duration capped. `[Multiplayer] MapTransferRateKBps` raises the Steam send rate during a transfer.
  - Runtime config edits are pushed live to connected clients.
  - A client on a server without BetterWorlds uses vanilla worldgen.
  - The broken 1.1.0 "Broadcast Live Config" button is removed.
- **Client verification.** On worlds whose terrain BetterWorlds shapes, the server checks each client's BetterWorlds modules and versions in its join hello. Vanilla or mismatched clients are removed with a reason (`[Multiplayer] RequireMatchingClients`, default on). Worlds with a vanilla profile stay open to vanilla clients.
- **World lifecycle.** Modules now reset and clean up when you leave a world, so nothing carries over into the next one: lakes, layers, floes, pins, polygons, towns.

#### In-game Studio (F7)
- **Bug G fixed.** Typing in a Studio field no longer moves the character; the movement input is blocked too, not just hotkeys.
  - Enter and Esc no longer open chat or the menu while a field has focus.
  - The cursor is freed while the Studio is open. Hold the aim key (`[Studio] AimKey`, default Left Alt) to look around.
  - Tab cycling moved to PageUp/PageDown, because Tab opens the inventory.
- "At crosshair" actions use the real screen centre. In 1.1.0 they used the mouse position over the button you had just clicked.
- Destructive actions are restricted to the host, single player or admins. Other remote clients see read-only settings from the host. Admins can also edit from their own client while the world is in design mode.
- Studio keys are configurable (`[Studio] ToggleKey`, `TabPrevKey`, `TabNextKey`, `AimKey`).
- Emoji tab labels are removed; Unity's font showed them as boxes.
- F7 no longer throws after you return to the main menu.

#### Terrain
- **Bug F (mountains).**
  - The 9–49 m step ring at 70 % of the corridor width is gone.
  - The ridge is continuous with the base terrain.
  - The peak is a real ceiling even over raised ground.
  - Biome follows final elevation, and the peak range is 50–600 m.
- **Crash-proof worldgen.** Patches on world-generation threads use immutable snapshots and catch all exceptions. In 1.1.0 one exception there froze the game permanently.
- **Real 16-bit heightmaps.** A managed PNG decoder reads 16-bit grayscale at full precision; Unity's loader quantised it to 8 bits. `heightmap.cfg` is read first, then any legacy `*.cfg` in a fixed order.
- **New: `biomemap.png` support** using the Better Continents colours. Alt-biome colours map to their base biome. A biomemap alone leaves vanilla terrain heights bit-identical, including the blends across biome borders.
- **Lakes.**
  - Lakes are saved per world and spawn only in their own world.
  - They no longer drain because of a naturally low rim.
  - The bowl excavation builds a rim on slopes and has no step at the shore.
  - **A new world no longer believes a lake is already dug.** `Excavated` and a drain `Cut` are runtime state of the world they happened in. A `lakes.json` that arrives in a new world with them set is cleared on the first load, saved, and logged once; existing worlds are untouched.
  - Waterfalls were a visual ribbon with mist, labelled visual-only; real waterfalls on streams come later in this release (see Water below).
- **Edits beyond ±8 m survive.** The excess is stored in a side table, so a vanilla hoe or pickaxe no longer snaps a deep crater back to 8 m.
- **Terrain rebuilds.** Rebuilds are frame-budgeted, include the distant LOD ring, and can no longer race vanilla's terrain-builder thread. A rebuild no longer lifts players out of dungeons, off ships or off towers.
- **Lake level default.** A hand-written `lakes.json` lake without `CurrentLevel` now starts full. Before, the field defaulted to 50 m, so any lake higher than that started at its floor.

#### Oceans and weather
- **Polar hazards follow the removal toggles.** Boiling water, ash weather, lava and Deep North snow are handled. The boiling damage toggles for swimmers and ships now work.
- **Ice floes are visual only.**
  - They are deterministic, so every client sees the same ice.
  - Damage and bumps apply only to the ship you are aboard, and only if you own it.
- **Hypothermia uses vanilla freezing**, so frost resistance, fires and shelter apply, and the 1.1.0 instant-kill damage is gone.
- **Forced weather is an override vanilla respects.** Boss arenas, caves and events still win, and respawning no longer wipes it.
  - Environment names are validated; the legacy aliases still work.
  - −1 means natural wind.
- **Storm cells are deterministic** from the world seed and server time. `Squalls` and `WeatherPatterns` from the Weather Radar studio are now used in game.
- **New: authored `CurrentStreams`** from the Ocean studio add to the procedural currents. The total is capped at 4.5 m/s.
- **Removed:** the Deep North wave patch (waves are drawn on the GPU, so it could not change them) and the no-op Ashlands water engine.

#### Placement and ecology
- **The game's random locations keep off BetterWorlds' water and roads.**
  - While a new world's locations are generated, a site whose footprint touches a lake's water (its flooded shape), a river or stream channel, or a road (its width plus its clear margin) is turned away, and the game tries another site, so the count is kept.
  - A new world logs `Location keep-out: N candidate(s) moved off lakes a, rivers b, roads c` and a line per location.
  - Saved worlds keep the locations they have. Design mode's check of placed locations still uses the game's own rule.
  - A world without BetterWorlds lakes, rivers or roads places its locations exactly as the game does.
- **Alt-biome names on the map.**
  - The game's alt biomes have no names of their own, so the map always said "Meadows". Inside an alt-biome region, the minimap's corner label and the large map's label now give its name, e.g. "Dandelion Meadows".
  - The first visit shows the game's new-biome banner once.
  - Client setting `[AltBiomes] ShowAltBiomeNames` (on by default).
- **Forced location seeding works.**
  - It runs after vanilla clears unplaced locations and registers seeds properly, so vanilla doesn't duplicate bosses.
  - Invalid prefab names are reported with suggestions, and the 1.1.0 names are aliased.
  - `forcePlacement` is honoured. `rotation` is stored but not applied.
- **Blueprints.** The `.vbuild` parser reads both real formats; all 51 Valtima blueprints parse.
- **Towns.**
  - Bake levels the ground and spreads piece creation over frames.
  - Re-baking replaces a town instead of duplicating it, and a failed rebuild keeps the old town.
  - Populate spawns real Dverger, and liberation works.
- **Routes.**
  - Waypoints with no height follow the terrain.
  - `MaxGrade` is enforced.
  - Trees and rocks in the road are removed, and those beside it are re-seated.
  - Auto-carve works as chunks load.
  - Bridges are a labelled local preview.
- **Spawns.**
  - Peak altitude and slope limits now apply per spawn point.
  - Sanctuary and apex zones from the studio are used.
  - Hostility is faction-based.
  - With no config file, spawning is vanilla.
- **Vegetation.**
  - Density scaling is monotonic, and studio flora zones are used.
  - The clear brush spares player farms, wards and bases.
  - The treeline fade is off by default.
- Cairn waymarkers appear as local minimap pins.

#### Web Studio and tools
- **The studio can now deliver a world to the game.**
  - It exports a real 16-bit `heightmap.png` (the inverse of the in-game decode), plus `heightmap.cfg` and `biomemap.png`.
  - A master bundle `betterworlds_config_<seed>.json` (`{"version","files"}`) imports in F7 > Utilities.
- **Selection and undo.** Selecting or copying no longer flattens the world to 140 m (the raster stays float), and terrain edits are undoable.
- **Selection and rotation.** Selection uses real segment, circle and polygon geometry, and the rotate crash is fixed.
- **Exports.**
  - Every export uses the C# field names, and heights are written as absolute game Y (sea level = 30).
  - The mountain export no longer doubles every range.
  - The lake radius ×4 hack is removed, and towns export as `towns.json` with `Name`.
- **Previews match the game.** Preview mountains, lakes and layers are exact ports of the game's own math; in 1.1.0 they differed by hundreds of metres. Peaks clamp to 50–600 m as in game.
  - **Fixed: a river vanished from the preview on painted land, and an "Excavated" lake was dug in the preview only.** The preview now stacks the ground in the game's order (painted ground, mountains, delta, river carve), the Lake Designer has no Excavated tick (a lake loaded from a world shows "dug in that world", read-only), and Send to Game and the template export never write `Excavated: true`.
  - The procedural base terrain is still only a preview. With no heightmap loaded, exported route, town and cairn heights are 0, meaning "snap to terrain in game".
- **Painted coasts slope down to the sea.**
  - Land, mountain and lava-crust paint over the sea used to turn sea into land in one map pixel, so every coast of a blank-canvas world was a sheer 33 m wall. Now the ground climbs from the sea floor over a new **Coast width**: 140 m by default, a beach about 13° on average. Set it in the painter's Coast Width card or in the palette pop-over; 0 brings back the old wall.
  - On the Studio's own terrain, land paint now means "at least +18 m here": lower ground under the paint rises toward +18 m too, so a raised ridge's flank no longer ends in a trench at the old shoreline. Higher ground keeps its height.
  - On an imported heightmap, paint still lifts only the sea floor.
  - Mountain paint on the Studio's own terrain also ramps up to its 160 m instead of jumping there in one pixel.
  - Because painted land holds at least +18 m, the painter's **Lower** and **Level** tools dig below that only in ground raised higher. On flat painted land, dig a lake's bowl in game with F7 > Lakes > **Excavate bowl & rim**.
  - **Existing projects re-export with sloped shores:** `heightmap.png` changes under land paint (`biomemap.png` does not). At the default width the dry coast sits about 65 m inside the painted edge, so a very small painted island is smaller.
- **Boss-altar warning.**
  - Send to Game and Export Game Files now warn when the game cannot place a boss altar or a key location in the design: Eikthyr, the Elder, Bonemass, Moder, Yagluth, the Queen, Fader, Haldor, Hildir and the start temple.
  - The check looks for ground of the right biome, altitude and flatness inside the game's distance window, scaled by the world's layout, and an altar seeded in the Locations studio counts.
  - The warning names each one with the reason and two fixes: paint the biome there, or seed the altar. It never blocks a send.
- **Fixed: Load from Game right after a Send could do nothing.** The panel briefly forgot its targets while it re-read them.
- **Texts.** The Lakes page's "No basin here" advice no longer suggests "Excavate" (that switch is gone), and the hub's New World card gives the real range, 2 km to 100 km.
- **The 3D World page loads** (it had a SyntaxError).
  - Its overlays render, it is north-up, and it no longer leaks GPU memory.
  - The flycam uses frame time.
- **Sub-studio fixes.** Dragging items no longer freezes the page (each refresh used to start another animation loop), and overlay edits are saved on every page.
- **Live Bridge (port 28989).**
  - It is off by default. Requests need a per-launch token, and only local origins are accepted.
  - Mutating routes are POST-only, and bodies are capped at 4 MiB.
  - `sync_all` writes real module files, `sync_chunk` rebuilds one zone, and status is read safely from the main thread.
- **Nav and studio pages.**
  - The navigation bar's four dead links are fixed.
  - An empty project stays empty; studios no longer re-seed demo data.
  - Location palette names are real prefabs, weather presets are honest, and natural wind is the default.
- **Python tools.**
  - The launcher server is multi-threaded.
  - `--migrate` no longer invents content.
  - The CLIs never overwrite the bundled samples.
  - `pack_betterworlds.py` needs an explicit version, never deletes other releases, and only copies to another folder when asked.

#### Documentation
- Both guides were rewritten for 0.11.0 from the code. The Markdown sources in `docs/` are the source of truth, and `docs/build_docs.py` renders the PDFs.
  - **User Guide and How-To** (`docs/user-guide/user-guide.md`): install, the two-tier workflow, the Studio, the F7 Studio and design mode, every feature, multiplayer, Better Continents worlds, troubleshooting by symptom with the real messages, and known limits.
  - **AI Agent Skill** (`docs/agent-skill/betterworlds/`): a `SKILL.md` entry point that agent tools can load directly, plus fourteen reference files with exact file schemas, keys, defaults, clamps, commands, verification steps and playbooks. New: `alt-biomes.md`, `bakes.md` and `water.md`.
- The 1.1.0 guides described several features that never existed (caves, twin-tree de-duplication, in-game bridges, flotsam, three capability interfaces). The new guides say what is real.
- The remote-client note in the Lakes tab no longer claims that lake changes only arrive on reconnect.

#### Packaging
- One zip for both stores. A release folds as `BetterWorlds-v<version>.zip` and is uploaded unchanged to Hexium and Thunderstore. An alpha, beta or RC folds as a Hexium-only `-hexium.zip`.
- The store README follows README schema v2: chapter banners and feature cards, with no jump links or relative images, because both stores break them. The packer checks the README against the schema, and `--check-badges` fetches every badge.
- `Newtonsoft.Json.dll` is no longer bundled. The package depends on `ValheimModding-JsonDotNET-13.0.4`, and Valheim 1.0 also ships Newtonsoft.
- The README, licence and third-party notices describe only what is real. Caves is listed as a disabled placeholder.
- `LICENSE.md` and `THIRD-PARTY-NOTICES.txt` record the code ported, with permission, from Better Continents 10, Tarn 0.5.0 and Ragnarok's Wrath 0.29.0 (both by Raven Iron: NomadicWar and Wubarrk), and name Undertow as a planned port.
- Every module is version 0.11.0, and the two new plugins, BetterBakes and BetterDungeons, start at 0.11.0 too. They are versioned separately after this release, so the Director and a module can update on their own.

#### Behaviour changes
- **New worlds with BetterWorlds lakes, rivers or roads place some locations elsewhere.** The location keep-out above changes where the game puts a location, so the same seed and templates give a different layout than an earlier build did. Worlds that already exist keep theirs. Vanilla worlds are unchanged.
- **A colour `heightmap.png` is read as luminance (BT.709), not the red channel.** This is Better Continents 10's rule. Grey maps, which the Studio writes, read exactly as before. A world made earlier from a non-grey heightmap would get different terrain.
- **A 16-bit RGB `biomemap.png` rounds to 8 bits** (as Better Continents 10 does) instead of taking the high byte. This can change a pixel at a colour boundary.
- **An explicit `Heightmap Amount` beats `Default Heightmap Amount`** in `heightmap.cfg`, in either order (the "G3" fix).
- **Lands picks its `heightmap.cfg` by the Maps-core rule.** A `heightmap.cfg` that holds only other modules' keys (forest, heat, High Terrain) now counts as the cfg; before, Lands fell back to the legacy file for its four keys. Lands, forest and High Terrain read the same file.
- **New templates go to new worlds only.** `roads.json`, `rivers.json` and `clearmask.clear` (like `world.json` and the bake layer `placements.bcp`) are taken by a world only at its creation. A world that already exists never takes them from the templates, not even from **Adopt global templates**; put the file in the world's folder by hand.
- **Join protocol 9.** The server and every player must run this build. Protocol 7 added the world's size to the join profile, 8 the alt-biome files, and 9 a data-only update (no terrain rebuild) and the rule that a world with a baked layer requires BetterBakes on every client. The BetterRoutes and BetterLakes versions are now part of the version check, because their carving changes the ground.
- **A save made with the game's sectors is converted in a world marked `wide`.** Better Continents 10 converts such a save only when Wide Sectors is on. BetterWorlds now converts it when the world's `world.json` says `Sectors: wide`, with the `Sectors` entry written explicitly and a backup of the old save (`<world>_backup_<date and time>`) made first. After the conversion do not open or save the world with a version that has no wide sectors.
- **Lake and stream water is real water.** `lakes.json` files stay compatible, but lakes are no longer local objects with swim physics.
- **Alt-biome colours in `biomemap.png` are planted**, not read as their base biome. An existing map that contains them will now grow the alt biomes it always painted.
- **A hand-made or edited `heightmap.png` / `biomemap.png` still loads as in 1.1.0, with one warning.** The new picture reader checks the whole file, but it reads on, and says so in the log, when a chunk other than `IHDR` or the palette has a wrong CRC (some editors write a bad `pHYs` or `eXIf`), when the `IEND` chunk is missing or cut off after the image data, and when another chunk sits between the `IDAT` chunks. It still refuses a bad `IHDR` or palette (including a wrong CRC in either), image data that is cut short or does not inflate, and a format PNG does not have; the world then falls back to the game's own terrain or biomes, as 1.1.0 did for those files. (The upload check of the Studio and the Live Bridge stays strict.)
- **A client that cannot read a world map the server uses is refused, not left to generate different terrain.** A picture over the player's own `[Maps] Max Map Size`, a map over 8,192 px with `[Maps] Compact Maps` Off, or too little memory used to leave that player with the game's own terrain on a server running the map (falling through ground that is not there). The join is now refused with the file's name and the cause ("heightmap.png ... could not be loaded on your machine: ... Raise [Maps] Max Map Size ..."). A host, single-player game or dedicated server that cannot read its own map keeps the game's own terrain as before, but logs an error and shows the failed file in the Utilities map status. The defaults (16384, Auto) read every map the release supports.

#### Known limitations / not yet tested in game
- **Nothing in this release has been tested in game.** That covers the whole of the Better Continents parity work and the audit fixes. The first things to try are a boat on a lake, a join to a server, a small world past the vanilla size, a baked town and a design-mode edit. Back up your worlds, and make your first big world a throwaway.
- **Big worlds are the riskiest part.** Past 65 km from the centre the game's positions are precise to only about 8 mm, which may show as roughness in movement and building. A bigger world needs more memory on every machine (the server included), takes longer to start, and how long a 100 km world takes is not known. The Studio draws a huge world coarsely (1,024 px across the whole disc).
- A world that is larger than 16 km (radius plus edge) uses a save layout that only BetterWorlds can read. Never open it without BetterWorlds, or with an older BetterWorlds.
- A world's size cannot be changed after the world is created.
- Alt biomes: patches narrower than about two grid cells can vanish or split; the in-game biome brush is off on a tiled biome map (over 8,192 px).
- Baked towns: baking players' pieces in game is not in this release. A client without BetterBakes cannot join a world that has a baked layer.
- Roads have a gap at water and build no bridge or ford. A dedicated server does not auto-carve `routes.json`, but `roads.json` works there because it is part of generation. Carving into the ground is the riskiest part of roads.
- Lakes: water for floating items owned by a server with nobody near comes later. Automatic streams from lake outlets are off by default and two machines can pick a different step on a tie; `bw_water bake` makes them permanent.
- Devastating Storms need BetterWorlds on every player's game; seasons carry no gameplay multipliers.
- Storm lightning, plague, war and burden multipliers and the Stormrider title from Ragnarok's Wrath are not ported.
- A heightmap or biome map in a tiled (over 8,192 px) form must be square; with `Compact Maps` off, a bigger picture is refused. `altbiomemap.png` (6,144 px) and `terrain_delta.png` keep the older limits.
- BetterDungeons: a dungeon reset cannot see a player who logged out inside it (the logout point lives on the player's own machine); the rebuilt rooms are the same from the same seed, so this only matters if the rooms would change. `bw_pins apply` on a world that does not skip default locations does not pin table dungeons (pins made when the world is created are fine). Caves without a dungeon generator (TrollCave02, BearCave, MorgenHole1-3) are not managed yet.
- Twin-tree deduplication is not implemented; vanilla has no hook for it.
- Lake drain levels are simulated on the host only. The host saves them about every 30 s and pushes them, so clients can lag that much.
- Bridges are a local preview only.
- Outside design mode, terrain changes made with the unsafe unlock don't rebuild the biome grid. Design mode does.
- The biome brush's ground texture changes at tile granularity, following the biome grid.
- Trees that players grew from saplings in worlds made before this release aren't recognised as player-made by zone regeneration.
- Map transfers over crossplay (PlayFab) can't raise the send rate, so they're slow.
- The guide PDFs are still not shipped by default (`pack_betterworlds.py --include-guides` adds them).
