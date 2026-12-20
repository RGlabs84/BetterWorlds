# Playbooks

Step-by-step recipes for the jobs people most often ask an assistant to do. The first part covers jobs that cross
several areas (a whole world from design to multiplayer, diagnosing "nothing changed", backups, moving a world to a
server, collecting evidence for a bug report). The second part is the 0.11.2 playbooks (Better Continents parity, Expand World
Data, heat / cold / lava maps, the world export, the download cache, refused clients, biome precision). The third is
"Troubleshooting 0.11.2 messages": every new warning or refusal with its exact text, cause and fix. The last part is an index of
the area playbooks, which live at the end of each reference file. Each recipe gives the goal, the steps, how to verify, and the pitfalls.

> **Test status (0.11.2):** every step that happens inside Valheim describes what the 0.11.2 code does. The 0.11.2 features are
> compiled and tested offline, not in game, so tell the user what to look for. **New worlds only:** every 0.11.2 rule that would change
> terrain, hazards or placements applies only to worlds created by 0.11.2 or later (`maps_worldgen.json`, `worlds-and-multiplayer.md`);
> server and players must all run 0.11.2.

## Design a world and play it with friends

Goal: a world designed in the Studio, tweaked in game, and hosted on a dedicated server.

1. **Install.** Put BetterWorlds into the player's mod-manager profile, and into the server if there is one
   (`launcher-and-cli.md`, Install). Run `python3 tools/betterworlds.py --list-targets`: each target should show
   `BetterWorlds v0.11.2`.
2. **Design.** Run `python3 tools/betterworlds.py` and open the address it prints. In the hub, use **New World**, then
   shape the world on the Overview map and the sub-studio pages (`studio.md`). The radius you pick in **New World** is the
   world's size (up to 100,000 m) and is fixed once the world is created; see "Make a world larger than vanilla" in
   `worlds-and-multiplayer.md` before choosing more than the standard 10,000 m.
3. **Send.** Press **Send to Game**. Pick the profile and **Templates for new worlds**. Tick **Terrain maps** if the
   project has a heightmap raster (imported, loaded or sculpted). Press **Send to game**, and read the result box and
   its warnings.
4. **Create the world** in game from that profile. It copies the templates into
   `worlds/<name>_<uid>/` and starts in design mode: the Utilities & Layers tab shows **Design mode is ON**.
5. **Tweak.** Press F7 and use the tabs and the brushes (hold H for terrain, O for biomes, U for local sculpt; hold
   Left Alt to aim). Answer any confirmation card that appears.
6. **Optional round trip.** In the Studio, use **Load from Game** with the world as Destination. Edit, then
   **Send to Game** back to the same world. The running world picks up module files live. Terrain maps need design
   mode and a reload.
7. **Move it to the server** (playbook below), or host from the game. For a world that has not been created yet, a dedicated server creates it by itself: see "Start a new world on a dedicated server".
8. **Finish design** in F7 > Utilities & Layers once the world is ready for normal play. On a dedicated server an admin does this from a client.

Verify:

- `worlds/<name>_<uid>/bw_world.json` shows `"DesignMode": true` while designing and `false` after **Finish design**.
- The log shows `[WorldLifecycle] Config loaded for '<world>' (... new=True ...)` on first load.
- Each module logs what it loaded.

Pitfalls:

- Sending templates after the world exists changes nothing in it. That includes the world's size: `world.json` only takes effect when a world is created.
- Painting in the Studio without a raster sends a heightmap built from the Studio's procedural preview, not
  Valheim's noise. Say so before sending.
- Keep design mode off while strangers play: every edit changes their world live.

## Diagnose "I changed something and nothing happened"

Work down this list. Stop at the first match.

| Check | How | If so |
|---|---|---|
| Did the file land in the profile the game runs? | `--list-targets`; compare the profile with the one the mod manager launched | send again to the right target |
| Is it a template, while the world already exists? | the file is in `BepInEx/config/BetterWorlds/` but not in `worlds/<key>/` | write into the world folder, or **Adopt global templates** and reload. `world.json`, `roads.json`, `rivers.json`, `clearmask.clear` and `placements.bcp` are never adopted by an existing world: put `roads.json` / `rivers.json` / the layer in its folder by hand (design mode for the first two), and make a new world for `world.json` |
| Is it a worldgen file in a frozen world? | log: `is a worldgen input and this world is frozen. Not written.` or `changed on disk but this world's terrain is frozen, so it was ignored`; marker `"DesignMode": false` | **Resume design** (host/admin); otherwise it applies at the next load, without moving placed objects |
| Is it a 0.11.2 feature in a world made before 0.11.2? | log: `<file> NOT USED: this world was made before BetterWorlds 0.11.2 ...`, `... is ignored for this world (made before BetterWorlds 0.11.2)`, `noisestack.json is not used: ...`; the world's `maps_worldgen.json` has the rule `false` | expected and permanent: existing worlds never change. Make a new world (`worlds-and-multiplayer.md`, "maps_worldgen.json") |
| Is it a Better Continents key that acts only with Override All off? | log: `<key> = true acts only with Heightmap Override All = false (as in Better Continents), and this cfg leaves it on.` | set `Heightmap Override All = false` (`terrain.md`) |
| Did the JSON fail to parse? | log: `<file> could not be read (<error>). Keeping the last good ...` | fix the JSON (`python3 -m json.tool`) |
| Is it a placement setting (vegetation, locations, spawns) on ground that already exists? | the zones were generated before the change | regenerate those zones (`placement.md`, zone regeneration) |
| Is the player a remote client? | F7 header shows `Read-only (not host/admin)`, or the world-profile line says remote client | edit on the server, or as an admin in design mode |
| Is it a Better Continents world? | banner in F7; marker `"Origin": "legacy-bc"` | it runs on Better Continents; see `better-continents.md` |
| Did the user change the world's **size** (radius or edge) for a world that already exists? | the F7 `World size:` line still shows the old numbers | the size is frozen when a world is created; make a new world (`worlds-and-multiplayer.md`, "Make a world larger than vanilla") |
| Did BetterWorlds load at all? | look for `Director initialized successfully.` and the `Registered module` lines | install all fourteen DLLs and both dependencies |
| Is an alt biome, road, river or town missing from a world that exists? | the file is a template, or `[AltBiomes] Enabled` is false, or the world is a Better Continents world | `alt-biomes.md`, `placement.md` (roads), `water.md`, `bakes.md` |
| Is the file a map over 8192 px? | log: `the largest map this machine reads is ...` or `not enough memory to read it` | raise `[Maps] Max Map Size`, keep `Compact Maps` Auto (`terrain.md`) |
| Studio side: is the project missing? | the Studio was opened from another address (`localhost` vs `127.0.0.1`, another port, Firefox `file://`) | open it from the same address as before |

When the cause is a frozen world, explain the trade-off. A worldgen change that applies at the next load moves the
ground under trees, rocks and buildings that are already placed. In design mode, the pipeline regenerates the
affected zones instead.

## Back up and restore a world

Goal: a copy you can return to before any risky change (an upgrade, a big edit, a version change).

1. Quit the world, or at least make sure the game has saved.
2. Copy the save: `<World>.db` and `<World>.fwl` from `worlds_local/`:
    - Linux: `~/.config/unity3d/IronGate/Valheim/worlds_local/`
    - Windows: `%USERPROFILE%\AppData\LocalLow\IronGate\Valheim\worlds_local\`
    - If the world uses Steam Cloud storage, move it to local storage in the game first.
3. Copy the world folder `BepInEx/config/BetterWorlds/worlds/<name>_<uid>/` from the profile.
4. For a Better Continents world, also copy its sidecar (`<World>.BetterContinents` or the `BetterContinents` file in
   the world's save folder).
5. To restore, quit the game and put all of them back.

Verify: the copies have the same sizes as the originals. The world folder contains `bw_world.json`.

Pitfalls:

- Don't keep the backup inside `worlds_local/`: Valheim deletes files it doesn't know there.
- `.bak` files are one step of undo per file, not a backup.

## Move a world to a dedicated server

Goal: a world made in single player, hosted on a dedicated server with the same terrain.

1. Install the same fourteen plugins and both dependencies on the server (`launcher-and-cli.md`).
2. Copy the world's save (`.db`, `.fwl`) into the server's world save folder. That is the `worlds_local/` folder under
   the server's `-savedir`, or the default Valheim save folder of the account that runs it.
3. Copy the world folder `worlds/<name>_<uid>/` into the server's `BepInEx/config/BetterWorlds/worlds/`. The uid comes
   from the save, so the folder name still matches. A renamed folder with the same uid is also found.
4. Start the server. Look for `Config loaded for '<world>' (... key=<name>_<uid> ...)`. It must **not** say
   `new=True`, and the server must not adopt the templates again.
5. Have a client join. It gets the maps over the back channel (a progress bar the first time) and should see the
   same terrain.

Verify:

- Server log: `[MapTransfer] <player> joins: ...` and `[ProfileSync] Sent profile (...) to <player>.`
- Client: no kick message.

Pitfalls:

- A client whose BetterWorlds core or worldgen modules differ (Caves, Lands, Mountains, Oceans, Routes, Lakes) is removed, unless `RequireMatchingClients` is false
  (and then its terrain may not match). A world with a bake layer removes a client without the same BetterBakes **even then**.
- Large maps take minutes at Valheim's default send rate. `[Multiplayer] MapTransferRateKBps` raises it for Steam
  connections.

## Start a new world on a dedicated server

Goal: a new BetterWorlds world on a dedicated server with the user's design. The server creates the world by itself, so the order matters.

1. **Stop the server.** Install the same fourteen plugins and both dependencies on the server (and on every client; BetterBakes is mandatory for a world with a bake layer).
2. **Complete the templates first.** Install everything into `<server>/BepInEx/config/BetterWorlds/` with `python3 tools/betterworlds.py --install <export> --target <server>` (or copy the files):
   `world.json` (the size), the maps (`heightmap.png`, `heightmap-fine.png`, `biomemap.png`, `altbiomemap.*`, `forestmap.png`, `heatmap.png`, `locationmap.*`), `roads.json`, `rivers.json`, `clearmask.clear`,
   `placements.bcp` and the module JSON. Nothing added later reaches this world.
3. **Start the server** with a world name that has no save (`-world "<name>"`). The log shows `New world '<name>': snapshotted N global template file(s) into profile '<key>'.` and, with a layer,
   `Baked placements: the new world took the templates' layer (revision N, M records).` N is the number of files you expect. The world is in design mode.
4. **Join as an admin** (the server's `adminlist.txt`), check the world (`World size:` line in F7 > Utilities & Layers, the town, the roads), tweak if needed, and press **Finish design** (F7 > Utilities & Layers).
   A dedicated server has no screen, so this is the only way to end design mode. Verify `bw_world.json` shows `"DesignMode": false`.
5. Open the server to players.

Pitfalls: a template added after the first start is not in the world (move the new world's folder and save away and start again, or add `roads.json` / `rivers.json` / the layer by hand); `RequireMatchingClients`
stays true; every machine that reads a 16k map needs `[Maps] Max Map Size` 16384; a dedicated server never auto-carves `routes.json` (roads in `roads.json` work). Not yet tested in game.

## Collect evidence for a bug report

1. Write down the versions: Valheim, BepInEx, BetterWorlds (`Awakening Director v...` in the log), and the mod
   manager.
2. Get `BepInEx/LogOutput.log` from the session where it happened: from the server and from the client if it is a
   multiplayer issue.
3. Get the world's `bw_world.json` and the list of files in its world folder.
4. Write the exact steps, what was expected, and what happened. For a terrain issue, include the world coordinates
   from the F7 header (`Pos: (x, z) Alt: y m`).
5. Search the log for `FAILED`, `could not`, `Removing`, `[DesignMode]` and `[ZoneRegen]` lines, and quote them.

## 0.11.2 playbooks

Every one assumes BetterWorlds 0.11.2 on every machine (`--list-targets` shows `v0.11.2`; a 0.11.1 player cannot join). "New world" means a world created after the files are in
`BepInEx/config/BetterWorlds/` (the templates): only such a world takes the 0.11.2 rules.

### Upgrade a Better Continents world

Goal: a world that runs on Better Continents 10 (`.BetterContinents` sidecar) becomes a BetterWorlds world with its size, save and maps. Details: `better-continents.md`.

1. Close the game. Back up `<World>.db`, `<World>.fwl` and the sidecar. Check `[General] BCLegacyMode = false` in `BepInEx/config/com.wubarrk.betterworlds.cfg`.
2. Start the game with Better Continents 10 **and** BetterWorlds (BetterBakes too when the world has baked towns); load the world as **host or single player** (a client, an admin too, is refused).
3. `bw_bcupgrade status`: `LegacyBC v<11|12> extras=[...] size=<R>/<E> layout=<...>`. Decide: `GameTerrain` (with more than a baked layer) or `Unknown` = stay on Better Continents.
4. `bw_bcupgrade start 4096` (`confirm` when extras exist; `clipok` only after the clip message; `noalt` drops the alt biomes), or F7 > Utilities & Layers > **Upgrade to v13**. Keep playing until
   `Upgrade prepared. Quit to the main menu and start this world again to finish: ...`.
5. Quit to the menu, start the same world. Log: `Moved N Better Continents settings file(s) into this world's profile; this world now runs on its BetterWorlds v13 profile.`
6. Verify in `worlds/<name>_<uid>/`: `heightmap.png`, `biomemap.png`, `heightmap.cfg` (with `Map Edge Drop-off` = the world's own, `Biome precision`, `Coldmap Scale` when carried), `world.json` (BC's size),
   `maps_worldgen.json` (`BcTerrainKeys: false`; `BcMaps`, `BiomePrecision`, `TwinGuard`, `BcEdgeKey` true for a world BC shaped; `HazardsFollowBiomeMap` = it had its own biome map; `LavaMap` = a lava map
   was carried), and as the world had them `lavamap.png`, `coldmap.png`, the paint / moss / terrain / spawn / vegetation maps with their legends, `no_spawns_mask.png`, `biomemap_names.json`,
   `altbiomemap.*` + `altbiomes.json`, `placements.bcp`, `bw_bc_upgrade.json` (`State: Applied`).

Pitfalls: Steam Cloud saves are refused; the export uses `edge=off` (0.11.2), so the rim drops as Better Continents dropped it; design mode is off afterwards (**Resume design** to edit live);
every player needs BetterWorlds 0.11.2 afterwards, not Better Continents. Revert: `bw_bcupgrade revert`, then restart the world.

### Import a Better Continents export or project (or a bw_export folder)

Goal: a NEW world made from a Better Continents world export, a Better Continents project folder or a BetterWorlds export. The import fills the **templates**; worlds that exist keep their maps.

- **In game (F7):** Utilities & Layers > **4. Import project / studio bundle** > **Scan for projects and bundles** (it looks in the Better Continents save folders, `BepInEx/config/BetterContinents` and
  `BepInEx/config/BetterWorlds/projects`) > **Select** > **Import**; or type the folder path.
- **Console:** `bw_import list`, then `bw_import <number>` (or `bw_import newest`, `bw_import <path or end of path>`). On a **dedicated server** an admin types it on their own client: it is sent to the
  server (`Sent 'bw_import ...' to the server (admins only): it imports into the server's templates, and its answer comes back here.`), which imports into ITS templates.
- **Launcher (no game):** `python3 tools/betterworlds.py --migrate <folder> --output <newdir>`, then `python3 tools/betterworlds.py --install <newdir> --target <profile or server>`.

What happens (`better-continents.md`, "Importing a Better Continents project, export or preset"): the maps by their standard names (also from `sources/`), `biomemap.txt` into `biomemap_names.json` (a picture in custom colours is recoloured), the cfg's
alt-biome keys into `altbiomes.json` (`Mode = PlantedOnly` above all), heightmap.png's record into the cfg, and for a raw Better Continents config `Mountains Allowed At Center = false`, `Map Edge Drop-off = true`
and the alt `Grid` WorldEdge. Template maps the import does not bring are put aside as `.bak` when it is a complete design. Verify: the report (`Imported '<name>' (v<n>): wrote N file(s) ... Better Continents: ...`),
then create a NEW world (its `maps_worldgen.json` is all true, so the terrain keys apply). Pitfall: `--migrate` never overwrites a file in its output folder (`kept existing <file>`).

### Start a world from a Better Continents preset

Goal: a new world shaped by Continents, Pangaea, Swirls or Vanillaish (noise only, no maps; each seed gives another world of that kind).

1. **Studio:** hub card **Better Continents Noise & Presets** > pick the preset (it sets the noise stack "the whole world", Override All off, no mountains at the centre, an explicit Map Edge Drop-off and sea
   level +8 m = `Sea Level Adjustment 0.52`) > **Send to Game**, destination **Templates for new worlds**. The design is noise-only (`noisestack.json` + `heightmap.cfg`, no `heightmap.png` / `biomemap.png`),
   so the launcher drops an old `heightmap.png`, `heightmap-fine.png`, `biomemap.png`, `biomemap_names.json` from the templates (backed up).
   **Or in game:** `bw_import presets`, then `bw_import <number>` (the earlier design maps are put aside as `.bak`).
2. Create a NEW world; the seed name decides the land (the Studio previews it at the project's seed).
3. Verify the log: `[BetterLands] noise stack (noisestack.json): 3 layers ...; seed <n>, over 21000 m.` and `[BetterLands] Better Continents terrain: ... [patched: GetBaseHeight ...]`; `bw_noise info`.

Pitfalls: an old world ignores `noisestack.json` (`noisestack.json is not used: ...`); the biome painter has no effect on a "whole world" design (the game decides the biomes from the noise).

### The game's biome heights over your heightmap (Override All off, roughmap, alpha)

Goal: the game's own hills, mountains (doubled above 80 m), rivers and crags on top of your heightmap, as Better Continents' `Heightmap Override All = false` does.

1. In the Studio: World settings > **Better Continents Keys** > `Heightmap Override All` off. Optional: `Rivers` (on), `Ashlands Gap` / `Deep North Gap` (off), `Heightmap Blend` / `Add` / `Mask`.
2. Roughness: Painter > **Roughness & Game Terrain** card > **Roughness** brush: white = the biome's own rough ground over your heights, black = your heights smooth; `Roughmap Blend` (0..1) scales it.
   It writes `roughmap.png` (16-bit grey).
3. Game terrain through the alpha: set `Heightmap Alpha` on, paint **Game Terrain** where the game's own base height should show: `heightmap.png` is written 16-bit grey + alpha (transparent = the game's).
4. **Send to Game** (Terrain maps ticked) to the templates; create a NEW world.
5. Verify the log: `[Maps] World '<name>': Better Continents terrain keys: on (Override All off (the game's biome heights over the heightmap), ...).` and
   `[BetterLands] Better Continents terrain: ... [patched: GetBaseHeight ...]`. By hand: write the keys into `heightmap.cfg` (`terrain.md`, "Every heightmap.cfg key").

Pitfalls: the Studio's preview of Override All off is approximate (no game rivers, no Ashlands terraces); Mountain / Mistlands Noise act only with Override All ON; a `roughmap.png` with Override All on is
noted as doing nothing; a world made before 0.11.2 ignores all of it.

### Paint a spawn, vegetation, exclusion, paint, moss or terrain map in the Studio

Goal: Better Continents' per-area maps for a NEW world (`studio.md`, "Better Continents maps"; formats in `better-continents.md`, "Better Continents file formats: the legends").

1. Open the page: spawn map = Spawns studio; vegetation map = Flora studio; location exclusion mask = Locations studio; paint / moss / terrain / forest map = the Painter (tool buttons **Paint Map**,
   **Moss Map**, **Terrain Map**, **Forest Map**).
2. Spawn / vegetation: **Add** an entry (colour + entries such as `+Boar, -Neck` or `none, Greydwarf*`), or edit the legend text and **Apply** (write `FF0000`, never `#FF0000`: a `#` line is a
   comment). White is `none`; black lets the game decide. Paint: the mask presets (Dirt `FF0000`, Cultivated `00FF00`, Paved `0000FF`, ...). Terrain: a ground or one of the project's EWD biomes.
   Mask, moss and forest: strength (white = keep locations out / moss / more forest).
3. **Paint on map** (sub-studios) or the Painter's tool; **Erase** / **Fill the whole map** as needed. The checks under the legend use the game's rules.
4. **Send to Game** with **Terrain maps** ticked (or Export ALL) to the templates; create a NEW world.
5. Verify the log at world load, for example `[BetterSpawns] spawnmap.png <size>, <n> legend entries besides white's none (world config).`,
   `[BcMaps] no_spawns_mask.png <size>: no location where the mask is above 0.01 ...`, `[Maps] World '<name>': paintmap.png ...`; `bw_ground` for the ground maps.

Pitfalls: these maps (not the forest map) apply only to worlds created by 0.11.2 or later (`BcMaps`); a paint map covers the whole world (unpainted = Nothing: no dirt, cultivated or paving; grass,
moss and lava kept; the Deep North's snow is replaced); a moss map gives the Mistlands moss only where it says; a complete design sent without these maps drops the target's old ones (Load from Game first).

### Set up Expand World Data biomes

Goal: Expand World Data (EWD 1.73 to 1.79 read and checked; 0.11.5 binds 1.79's moved types too) biomes painted on the biome map, by name.

1. Install EWD with the same `expand_biomes*.yaml` / `expand_world*.yaml` on the server and **every** player (EWD syncs its yaml from the server; a player without EWD is refused for a world that paints its biomes).
2. Studio: Painter > **Expand World Data** card > **From profile** (the launcher reads `BepInEx/config/expand_world/` of the target) or **Load EWD files...**. Its biomes appear as swatches.
3. Paint them; paint **Game decides (EWD)** (black) where EWD's own placement rules should choose, or tick **EWD world** (every unpainted area). The preview shows EWD's placement at the project's seed:
   create the game world with the same seed name.
4. **Send to Game** (Terrain maps) to the templates: `biomemap.png` + `biomemap_names.json` (`{ "version": 1, "biomes": [ { "rgb": [r, g, b], "name": "<yaml biome>" } ] }`). Create a NEW world.
   In game: the F7 biome brush lists EWD's biomes and **Game decides (EWD)** (design mode).
5. Verify: no `biomemap_names.json names biome(s) Expand World Data does not know: ...` warning; F7 > Lands & Heights shows the EWD palette and status lines.

Pitfalls: EWD biome heights (altitude rules) apply only on worlds created by 0.11.2 or later (`EwdBiomeHeights`); renaming a biome in the yaml makes its colour read as no opinion (warning, not a kick);
EWD reads its files in `Directory.GetFiles` order, which can differ on a Linux server.

### Heat, cold and lava maps

Goal: choose where the Ashlands, the Deep North and the Ashlands lava are (`terrain.md`, `oceans-weather.md`).

1. Studio: Painter > **Heat, Cold & Lava Maps** card: Heat / Cold / Lava brushes, `Heatmap Scale` / `Coldmap Scale`, **Heat from the Ashlands** / **Cold from the Deep North**; or the swatches Boiling Hot
   Ocean (heat), Polar Ice Ocean and Glacial Pack Ice Floe (cold), Molten Lava Slag Crust (lava + heat). A written map is the union of everything hot (cold) in the design, the game's own ring included.
2. By hand: `heatmap.png` / `coldmap.png` any PNG over the map square, white = 1, `heat = Heatmap Scale x value` (Ashlands where above 0), `cold = Coldmap Scale x value`; `lavamap.png` white = lava on Ashlands
   ground, transparent (alpha below 8) = the game's own lava. Put heat under lava (lava burns only where it is Ashlands).
3. Send to the templates; create a NEW world (a heat or cold map in an existing world's folder applies too; the lava map only on new worlds).
4. Verify: `[BetterOceans] Heat map (...): heatmap.png <size> ..., Heatmap Scale 10: the Ashlands are where the map is above 0.`, the same for `Cold map` and `Lava map`; F7 > Oceans shows one line each.

Pitfalls: with a heat map the game's own burning sea is gone (only the map counts); Remove Ashlands / Deep North still win; the calm Deep North sea stays on the game's ring unless `oceans_worldgen.json`
`DeepNorthCalmSea` is true (with its caveat); with no heat / cold map a NEW world takes the hazards from the painted biome map (`HazardsFollowBiomeMap`).

### Export a running world with bw_export and reopen it in the Studio

Goal: a vanilla seed or a BetterWorlds world as a Studio project folder (`world-export.md`).

1. Load the world (host or single player; on a dedicated server `bw_export server 4096`). Type `bw_export 4096` (options: `amount=`, `sealevel=`, `edge=auto|on|off`, `fine=auto|off|4|8`, `no<map>` ...),
   or F7 > **Export** tab > **Start export**. `bw_export status` / `cancel`.
2. The folder: `BepInEx/config/BetterWorlds/projects/<world>/export-<yyyy-MM-dd-HH-mm-ss>/` (`manifest.json` is written last).
3. Reopen it: web Studio > **Import Project (v11-v13)** > **Choose World Folder** (the Studio keeps rasters at 1024 px), or in game `bw_import` / F7 Import (a NEW world then takes it), or
   `betterworlds.py --migrate <folder> --output <dir>`.

Pitfalls: only the generated world is exported (no buildings, no terrain edits); a client knows only the map-icon locations (export on the host or with `server`); a server's `[Export] Allow Export = false`
refuses its clients (`the server does not allow world export (its [Export] Allow Export is off)`).

### Pre-seed a big world's download with bw_cache

Goal: players who join a big world download nothing (or little).

1. In the world (host, single player, or on a dedicated server `bw_cache server export`; a client exports its own copies, the same bytes): `bw_cache export`. It runs in the background:
   `bw_cache export: writing N map(s) and blob(s) of '<world>' in the background; the answer follows.` The file: `<save folder>/BetterWorlds/cache-files/<world>-<id>.bwworld` (+ a `.txt`).
2. Hand it out. A player runs `bw_cache import <file or folder>` once, or a modpack puts it in `BepInEx/config/BetterWorlds/seed/` (or anywhere under `BepInEx/plugins/`): imported when the game starts
   (`[WorldCache] World cache seeded from ...: N file(s) imported, M already in the cache.`).
3. Verify: `bw_cache list`; at join the server logs `[MapTransfer] <player> joins: N blob(s), K already in its cache, J to send (X MB).` with J = 0.

Pitfalls: every blob's SHA-256 is checked (a damaged one is refused, nothing of it kept); a design edit after the export makes new blobs; Better Continents' `.bcworld` is refused (ask the server for its `.bwworld`);
one export or import at a time.

### A client is refused

Goal: the player joins. Read the text on the client's connection-failed panel and the server's log line `[ProfileSync] Removing <player>: <reason>.` (`worlds-and-multiplayer.md`, "Kick reasons").

| The client sees | Cause | Fix |
|:--|:--|:--|
| `BetterWorlds: this server's world uses BetterWorlds terrain and your game doesn't match it: BetterWorlds core: server <v>, you <v>` (or a module: `BetterLands: server 0.11.2, you 0.11.0`) | another `WorldgenVersion` or worldgen module version (0.11.1 against 0.11.2) | install the server's BetterWorlds version |
| `... your game doesn't run BetterWorlds (a vanilla or older BetterWorlds client)` | no BetterWorlds | install it |
| `... Better Baked Placements (BetterBakes) <v> is missing (this world uses it)` / `Better Dungeons (BetterDungeons) ...` | the world has a bake layer / a dressed dungeon table | install the same module (even with `RequireMatchingClients` off) |
| `BetterWorlds: the world file 'biomemap_names.json' from the server could not be loaded on your machine: this world's biome map uses Expand World Data biomes (<names>) and Expand World Data is not installed on your machine. ...` | 0.11.2: the world paints EWD biomes; the client has no EWD | install the server's EWD (even with `RequireMatchingClients` off) |
| `BetterWorlds: the world file '<file>' from the server could not be loaded on your machine: <file>: it is W x H px, and the largest map this machine reads is N x N ... Raise [Maps] Max Map Size ...` | the client's own `[Maps] Max Map Size` / `Compact Maps` (never synced) | `Max Map Size = 16384`, `Compact Maps = Auto` on the client |
| `BetterWorlds: the world file '<file>' ... could not be loaded on your machine: ...` (any other detail) | a synced map or legend (heat, cold, lava, rough, spawn, paint, moss, terrain, ...) this client cannot decode | the detail names it; reconnect (a damaged download) or fix the file on the server |
| `BetterWorlds: this game could not set up the size of the server's world ...` | the client's world-size switch failed (`[WorldSize] Could not switch to ...` in its log) | same BetterWorlds version; reconnect |
| `BetterWorlds: the server uses profile protocol <n>, this client expects 9. ...` | join protocol differs | update both sides |
| a transfer text (`... stalled for 30 s`, `... took too long`, `not enough disk space ...`) | the map back channel | reconnect (downloads resume); free disk space |
| Valheim's own text (password, full, banned); server log `will be refused by the server (vanilla says: <reason>)` | the game refused | the server's settings |

### Choose Biome precision

Goal: painted biome borders on the ground (textures, grass, vegetation, spawn points) closer than the game's 64 m zone grid.

1. `Biome precision = N` in `heightmap.cfg` (Studio: BC Keys card, group Biomes): 0 = off (the game), N = (N + 1) x (N + 1) cells a zone (5: 10.7 m, 31: 2 m), at most 31. New worlds only (`BiomePrecision`).
2. Cost: (N + 2)^2 - 4 `GetBiome` calls per terrain zone build on the builder thread (45 at 5, 1085 at 31), dear where unpainted land lies over an imported heightmap.
3. Measure on a 0.11.2 world in the game: `bw_ground_bench 3` (server-only: an admin's client sends it; it takes the local player's position, else `bw_ground_bench 3 <x> <z>`). It prints the median ms of a
   terrain build and of precision 5 and 31 sampling (`... a zone, P% of a build`). Pick the highest N whose share you accept; try 5 first.
4. Verify: `[Maps] World '<name>': Biome precision N: the ground follows the biomes on N+1 x N+1 cells per 64 m terrain zone (... m).`; `bw_ground`.

Pitfalls: heights never change; the Studio's preview stays on the 64 m grid; above 31 is capped with a note; an old world logs `Biome precision = N NOT USED: ...`.

## Troubleshooting 0.11.2 messages

Exact text (`<...>` filled in at run time), cause, fix. Older messages: the area files' Gotchas.

| Message (log or screen) | Cause | Fix |
|:--|:--|:--|
| `[Maps] World '<name>': saved its worldgen rules into its profile (...) (a world made before BetterWorlds 0.11.2: they stay off).` | first 0.11.2 load of an older world | none: by design |
| `[Maps] maps_worldgen.json could not be read (<error>); the rules of a world made before BetterWorlds 0.11.2 apply.` | the file was edited badly (the world now runs every rule off, as an old world) | with the game closed, restore the file as it was: from your backup, or a `maps_worldgen.json.bak` if one is there (a world created by 0.11.2 or later had every rule `true`; an upgraded Better Continents world has its own mix) |
| `<file> NOT USED: this world was made before BetterWorlds 0.11.2 ...` (`spawnmap.png`, `vegetationmap.png`, `no_spawns_mask.png`, `paintmap.png`, `mossmap.png`, `terrainmap.png`, `lavamap.png`, `Biome precision = N`) | the world's rule is off | a new world |
| `[BetterLands] noisestack.json is not used: this world does not apply the Better Continents terrain keys ...` / `[BetterLands] roughmap.png is not used: ...` | `BcTerrainKeys` off (an older or upgraded world) | a new world |
| `[Maps] heightmap.cfg: <key> = <v> is ignored for this world (made before BetterWorlds 0.11.2) ...` | as above | a new world |
| `[Maps] heightmap.cfg: <key> = <v> acts only with Heightmap Override All = false (as in Better Continents), and this cfg leaves it on.` | `Ashlands Gap` / `Deep North Gap` = true, or `Roughmap Blend` other than 1, while Override All is on (not said on a noise-only world) | set `Heightmap Override All = false`, or remove the key |
| `[Maps] heightmap.cfg: <key> = <v> is outside Better Continents' range <min> to <max>; <c> is used.` / `... is not a number; <m> is used.` / `... is not true or false; ... is used.` | a terrain key out of BC10's range or unreadable | fix the value (`terrain.md`) |
| `[BetterLands] heightmap.png was made by a Better Continents world export for Heightmap Amount <a> and Sea Level Adjustment <s>, but heightmap.cfg reads it at ... The export's export.cfg has the settings it needs.` | the heightmap's tEXt record disagrees with the cfg | use the export's `Heightmap Amount` / `Sea Level Adjustment` |
| `[BetterLands] biomemap_names.json names biome(s) Expand World Data does not know: <names>. Their colours on biomemap.png read as no opinion (black) until its expand_biomes*.yaml has them.` | a yaml biome was renamed or removed | restore the name in the yaml |
| `[BetterLands] biomemap_names.json names Expand World Data biome(s) (<names>), but Expand World Data is not installed: ...` | EWD missing on the host | install EWD |
| `[Maps] <file>: NOT LOADED: <detail>. <consequence>` | a map this host cannot read (size, Compact Maps, memory, damage) | the detail says; `[Maps] Max Map Size` / `Compact Maps`; fix the file |
| `[BetterOceans] <file> is in the templates (<dir>) but not in world '<name>': a world keeps the maps it was created with, and only a NEW world adopts the templates, ...` | a heat / cold / lava map added to the templates after the world was made | copy it into the world's folder (or **Adopt global templates**) and reload, or make a new world |
| `[Better Oceans & Polar Seas] <name> changed, but the heat, cold and lava maps are frozen with the world ...` | edited while frozen | **Resume design**, or reload |
| `[BetterOceans] Heat map: Heatmap Scale must be a number from 0 up; 10 is used.` / `Cold map: Coldmap Scale = <v> is outside 0 to 100; <c> is used.` | a bad scale | fix `heightmap.cfg` |
| `[Better Oceans & Polar Seas] World '<name>': Deep North calm sea: follows the cold map (DeepNorthCalmSea on). CAVEAT: ...` | the opt-in calm sea | expected; turn it off in F7 > Oceans (design mode) if boats float wrongly |
| `[VegetationEntries] ZoneSystem.PlaceVegetation has no m_enable read to track: the vegetation map's -Plant / none and the twin guard are off.` | another mod rewrote the vegetation loop | that mod's load order or settings; the rest works |
| `[Locations] no_spawns_mask.png: <name> at (x, z) was not registered: the mask keeps locations out there (<n> so far).` | another mod placed a location in the mask during generation | expected (first five logged) |
| `[BetterLocations] <name> placed 0 of <q>. ... The game's refusals: ...` | the game found no place for a location | `placement.md`, Gotchas (Locations) |
| `[Studio] F7 opens this studio AND Better Continents' export window (its Hud is on). ...` | key clash with Better Continents | change `[Studio] ToggleKey` or Better Continents' `Window Hotkey` / `Hud` |
| `'<command>' is not valid in the current context.` | a server-only command (`bw_pins`, `bw_zonesreset`, `bw_dungeon`, `bw_ground_bench`, `bw_noise`) at the main menu | load a world |
| `You are not admin` | a remote command from a player not in the server's `adminlist.txt` | add the player's id there |
| `bw_cache import: ...this is a Better Continents .bcworld (one Better Continents settings package). ...` | a `.bcworld` given to `bw_cache import` | ask the server for its `.bwworld` |
| `bw_cache: an export or import is still running; try again when it has answered.` | one job at a time | wait |
| `[Export] World export cannot start: the server does not allow world export (its [Export] Allow Export is off)` | the server's setting | ask the admin, or export on the server (`bw_export server`) |
| launcher: `'maps_worldgen.json' is written by the game when a world is created and is never installed` | a tool tried to install it | leave it out |
| launcher: `Removed <paths>: ... belong to the design they were made with, ... Load from Game first to keep a world's maps in the design.` | a complete design sent without the target's maps | the old files are in `_backup/<stamp>/`; Load from Game first next time |
| launcher: `[ERROR] Python 3 (3.8 or newer) is required to run the BetterWorlds Studio launcher, and none was found.` | no Python 3.8+ | install it, or open `index.html` (no Send / Load) |
| `[WorldConfigStore] A batch of N file(s) could not be written (...) and was NOT fully rolled back: ...` | an admin upload failed and a previous file could not be put back | copy each `.rb` file back by hand with the server stopped, or upload again |
| `<dungeon>: a dressed spawner made its donor's own creature, because <why> ...` (BetterDungeons) | the spawner's dressing could not be used | `dungeons.md` |

## Area playbooks

Each reference file ends with its own `## Playbooks` section.

| Area | Reference | Playbooks |
|---|---|---|
| Worlds and multiplayer | `worlds-and-multiplayer.md` | Diagnose a client that cannot join; Make a world larger than vanilla; Edit a world safely in design mode; Set up a server that delivers a custom world (the dedicated server's first start) |
| Terrain | `terrain.md` | Author a heightmap world from an external DEM or PNG; Add a mountain range by writing mountains.json; Paint biomes in game versus with biomemap.png; Bake the delta layer into a heightmap through the Studio; Add and dig a lake; Use a map bigger than 8192 px |
| Alt biomes | `alt-biomes.md` | Plant Dark Meadows around a start village; Make Mistlands alt biomes rarer on a big world; Two players see different alt biomes |
| Water | `water.md` | Make a mountain lake with an outlet stream by hand; Cut a navigable river to the sea; Keep the automatic streams |
| Baked towns | `bakes.md` | Put a compiled town into a new world; Replace the town in a running world; A player is kicked with "Better Baked Placements" |
| Oceans and weather | `oceans-weather.md` | Author an ocean current; Remove the poles from a new world; Tune Devastating Storms; Set up a storm track |
| Placement and zone regeneration | `placement.md` | Seed boss altars at chosen coordinates for a new world; Lay out a road network by writing `routes.json`; Build roads into world generation (and import UO's roads); Place locations by picture and skip the defaults; Create a peaceful start area; Regenerate a region after a big edit and read the report; Bake a small town from blueprints; Thicken a forest and re-grow a region |
| Studio | `studio.md` | draw a continent from scratch and send it to a new world; import a Better Continents export folder; round trip a world (Load from Game, edit, Send back to the same design-mode world); edit a world's delta layer and bake it |
| Launcher and CLIs | `launcher-and-cli.md` | Install into a Gale profile and send a first design; Script a world entirely from the CLI; Install a design onto a dedicated server; Package a release |
| Live Bridge | `live-bridge.md` | Push a design into a running design-mode world; Teleport to check an edit; Script a health check for a server |
| Better Continents | `better-continents.md` | Decide whether to upgrade; Upgrade safely; Recover from an interrupted upgrade (and the legend formats) |
| Development | `developer.md` | Add a synced worldgen file to a module; Patch a worldgen function safely; Update after a Valheim game update; Prepare a release without publishing it; add a per-world rule ("0.11.2 rules", the per-world flag pattern) |
| World export | `world-export.md` | (the options, the Export tab, the output; the step-by-step is "Export a running world with bw_export" above) |
