# Better Continents worlds: legacy fallback and Upgrade to v13

This file covers how BetterWorlds detects a **Better Continents world** (a world with a `.BetterContinents` settings file, "sidecar", written by
the standalone Better Continents plugin, BC10, settings version 11 or 12), how that world keeps running as the **legacy fallback**, and the
optional **Upgrade to v13** that turns it into a BetterWorlds world. Read it when a player has a Better Continents world, when the Utilities
banner appears, when an upgrade must be started, reverted or recovered, or when you run `bw_bcupgrade` on a dedicated server.
The upgrade is an approximation of the terrain (a sampled height map and biome map carry over, with the fine heights, forest map, heat map, cold map, lava map, paint and moss maps, alt biomes and the baked layer, and since 0.11.2 the terrain, spawn and vegetation maps, the location exclusion mask, the biome precision, "no map edge" and the Expand World Data biomes of the biome map, when the world has them), but it keeps the world's **size and save**: the upgraded world
gets a `world.json` with Better Continents' own World Size and Edge Size, and a wide-sector save loads unchanged.

> **Not yet tested in game:** the whole upgrade through BC10's real exporter. The sidecar reader was run offline against 117 real sidecar files
> and the file operations (import, apply, revert, simulated crashes) against temporary folders.

## Detection

**Plugin.** BC10 counts as installed when a BepInEx plugin with GUID `BetterContinents` is loaded.

**Sidecar locations.** For each storage root, in this order: the world's own file source, the legacy root, the local root, and the cloud root if
Steam Cloud is supported and enabled, the code looks for (existing files only):

- `<root>/<name>/BetterContinents`
- `<root>/<name>.BetterContinents`
- `<root>/<name>.fwl.BetterContinents`
- `<root>/<name>/BetterContinents.fwl.BetterContinents`

`<name>` is the world name. On Linux the local root is `~/.config/unity3d/IronGate/Valheim/worlds_local`. Windows paths are unverified
(expected under `%USERPROFILE%/AppData/LocalLow/IronGate/Valheim/worlds_local`).

**Header.** The first int32 is the package length (at least 4, and it must fit the file); the next int32 is the settings version:

| Version | Meaning |
|---|---|
| -1 | "Better Continents disabled for this world": not a BC world |
| 1 to 10 | old fixed layouts: valid BC world, no extras |
| 11, 12 (and anything up to 99) | keyed formats (11 keyed, 12 unified): the reader walks the keys by seeking, at most 160 keys, reads a few KB even from a 100 MB file |
| 0, below -1, above 99 | invalid: `unknown settings version <v>` |

**Classification** (`LegacyContinents.Classify`):

| Kind | Meaning |
|---|---|
| `None` | not a BC world, or already upgraded |
| `LegacyBC` | valid sidecar and BC10 loaded: runs on BC10 |
| `LegacyBCMissingPlugin` | valid sidecar, BC10 not loaded |

- Both legacy kinds make the modules treat the world as legacy.
- On a remote client there is no sidecar; BC10 is asked directly through reflection for the settings the server sent (this works at config-load
  time for the world about to run).
- An upgrade record in state `Applied` or `Applying` with no sidecar left classifies as upgraded to v13. States `Pending`, `Applying`,
  `Importing`, `Reverting` mark an upgrade as pending; the interrupted ones (`Importing`, `Reverting`) add the note
  `A previous upgrade or revert was interrupted. Press Revert upgrade to finish cleaning up.`
- Results are cached 5 s per world (the plugin query is never cached).

**Extras** are things a v13 profile cannot reproduce. `HasExtras` is true only for the extras the upgrade does **not** carry (everything in the carried mask below is a note, not a reason to stay):
`WideSectors` does not count while the world's total radius (`World Size + Edge Size`) is over 16,350 m (a BetterWorlds world that big uses the same wide layout); `AltBiomes` are carried as a planted
map; `BakedLayer` is carried **when BetterBakes is installed** (and then `GameTerrain` too, when the world holds nothing else).

| Extra | Means |
|---|---|
| `AltBiomes` | alt-biome options or a planted alt-biome map (a blob that only carries names does not count). Carried (planted, frozen as placed now) |
| `WideSectors` | the wide sector layout (zones beyond the game's 16.4 km). An extra only when the world is 16,350 m or smaller in total radius (its save is wide but an upgraded world of that size is not) |
| `BakedLayer` | baked placements (towns and buildings baked by BC). An extra only while BetterBakes is not installed; otherwise carried as `placements.bcp` |
| `GameTerrain` | the game's own terrain with BC features on top. A game-terrain world whose settings hold only a baked layer is upgraded to an identity profile plus the layer (`LayerOnly`) |
| `Unknown` | something the reader could not interpret; treated as extras |
| `CompactMaps` | informational: maps stored as compressed tiles |
| `HighTerrain` | informational: High Terrain mode other than Auto |
| `SkipDefaultLocations`, `ForestUsed`, `HeatUsed` | carried: `skipDefaultLocations: true` in `better_locations_config.json`, `forestmap.png` + the cfg's forest keys, `heatmap.png` |
| `ColdUsed`, `LavaUsed` | carried: `coldmap.png` (from the export's `sources/`; BC10's exporter samples no cold map) + the world's `Coldmap Scale` in `heightmap.cfg`; `lavamap.png` (BC10's exporter writes one for every world, so it is carried even without `LavaUsed`) |
| `BiomeMapUsed` | note: the world had its own biome map, so the upgrade writes `HazardsFollowBiomeMap: true` in `maps_worldgen.json` |
| `PaintUsed`, `MossUsed`, `TerrainMapUsed` | carried (0.11.2): `paintmap.png` + `paintmap.txt` and `mossmap.png` (BC10's exporter samples both for every world, so they are carried even without the flag), `terrainmap.png` + `terrainmap.txt` (the exporter copies a world's own into the folder) |
| `SpawnMapUsed` (key 58), `VegetationMapUsed` (61), `ExclusionMaskUsed` (73) | carried (0.11.2): `spawnmap.png` + `spawnmap.txt`, `vegetationmap.png` + `vegetationmap.txt` (the exporter copies them into the folder), `no_spawns_mask.png` (only in the export's `sources/`; `nospawns.png` is taken under that name too). Before 0.11.2 these were lost without a word |
| `BiomePrecisionUsed` (key 38 above 0) | carried: `Biome precision = <n>` in `heightmap.cfg` (the export's own line, or the sidecar's value when the export's cfg has none); `LegacyInfo.BiomePrecision` holds the number |
| `NoMapEdge` (key 32, BC10's `DisableMapEdgeDropoff`) | carried: `Map Edge Drop-off = false` in `heightmap.cfg`; the upgraded world's `BcEdgeKey` rule takes the edge away (no ship push, edge kill, edge water or edge wind). A world Better Continents left to the game kept the game's edge and gets none |

## The legacy fallback

For a Better Continents world the world runs on BC10 exactly as before; BetterWorlds stays out of its terrain.

- **Director:** the world's profile marker is written with `Origin "legacy-bc"`, `Isolated true`, `DesignMode false` on every load; worldgen
  files read as absent; no join profile or blobs are sent (BC10 has its own back channel); design mode, terrain and biome rebuilds, zone
  regeneration are refused.
- **Modules that check it:** BetterLands, BetterMountains, BetterOceans (polar removal off, no polar file written), BetterLakes (fast merge
  off), BetterVegetation (chunk generation stays vanilla; the clear brush still works), BetterLocations (seeding and placement filter off; cairn
  pins still work), BetterSpawns (flag set). Currents, ice, Ashlands switches and BetterWeather are runtime features and still work.
- `[General] BCLegacyMode` is unrelated: it only switches BetterLands' replica of Better Continents' height formula.

## What the player sees

Open F7 > **Utilities & Layers**. For a Better Continents world the section "**Better Continents world**" appears. On a remote client it says
"Only the host can upgrade a world."

Banner (`{v}` is the settings version; when extras exist it is followed by " Careful: " and the extras warning):

> This world was made with Better Continents (settings v{v}) and runs on the Better Continents plugin, exactly as before. BetterWorlds leaves
> its terrain alone. You can upgrade it to a BetterWorlds v13 profile (Utilities tab > Upgrade to v13): the studio tools then work on it. Your
> save is not modified, and the upgrade can be reverted.

Missing plugin text:

> This world has a Better Continents settings file (v{v}), but the Better Continents plugin is not installed, so its terrain, biomes and
> locations cannot be generated correctly. Install the Better Continents plugin (BetterContinents.dll) to play it as it was made, or open the
> world on a computer that has it and upgrade it to a BetterWorlds v13 profile first. Do not play it like this: the terrain would not match the
> save.

Extras warning: "this world uses " plus a list of **only what the upgrade does not carry**: "wide sectors in a world smaller than 16.35 km (its save is in the wide layout, which a BetterWorlds world of that size does not use)",
"its baked placement layer (towns and buildings baked by Better Continents; install Better Bakes, which is part of BetterWorlds, before upgrading to carry it)" (only while BetterBakes is not installed), "the game's own terrain with Better Continents
features on top", "something in the settings file this version cannot read", then ". A BetterWorlds v13 profile cannot reproduce it" (or "them"), ", so after an upgrade they would be LOST or look different. Staying on Better Continents is recommended."
The banner also says what is carried: `Its alt biomes are carried over as a planted map, frozen as they are placed now.`, `Its baked layer (towns and buildings baked by Better Continents) is carried over to Better Bakes.`
(or `Its baked layer is NOT carried: Better Bakes is not installed.`), `Its forest (map, scale, offset) is carried over as forestmap.png.`, `Its heat map is carried over as heatmap.png.`,
`Its cold map is carried over as coldmap.png (Coldmap Scale <n>); its calm Deep North sea stays on the game's own ring.`, `Its lava map is carried over as lavamap.png.`,
`Its 'skip default locations' setting is carried over.`, and since 0.11.2 `Its paint map (paintmap.png: the ground paint colours), moss map (...), terrain map (...), spawn map (spawnmap.png: which creatures spawn where), vegetation map (vegetationmap.png: which plants grow where), location exclusion mask (no_spawns_mask.png: where no location is placed) are carried over with their legends.`
(one map: `... is carried over with its legend.`), `Its biome precision (<n>: the ground follows the painted biome borders inside each 64 m zone) is carried over.` and
`Its 'no map edge' (Map Edge Drop-off = false: no ship push, no edge kill, the sea goes on) is carried over.` There is no "Not carried" sentence any more: every map BC10 has is carried. The Utilities tab also shows the baked-layer, roads, map, ground-paint and heat lines, and a line when a world-size patch failed.

Size line (`LegacyTexts.SizeLine`, drawn under the banner in the Utilities tab; `bw_bcupgrade status` shows the same numbers as `size=<R>/<E> layout=<layout>` in its classification line): `World size: radius <R> m + edge <E> m, <scaled|vanilla> layout. The upgrade keeps this size (world.json); the world's size
cannot be changed afterwards.` For a wide world it adds ` Its wide-sector save stays readable: an upgraded world this size uses the same sector layout.` (or, for a wide save in a world of
16.35 km or less, ` Warning: its save is in the wide-sector layout but this size is too small for it.`).

Other texts: "Back up your save first (copy the world's .db and .fwl files) before you upgrade."; the pending text
`Upgrade prepared. Quit to the main menu and start this world again to finish: the Better Continents settings file is moved aside at that moment.`;
after a finished upgrade "This world was upgraded from Better Continents to a BetterWorlds v13 profile. The studio tools work on it now."

## Upgrade to v13

Host or single player, with the world loaded and BC10 installed. A client of a server, an admin too, is refused (`only the host (or a single-player game) can upgrade a world`): upgrade a dedicated server's world on a machine that runs it as host.

UI (Utilities & Layers): **Map size** radio buttons 2048 / 4096 / 8192 / **16384** px (default 4096), a **Carry alt biomes** checkbox (with the text of what is lost), tick `Allow clipped high terrain (not recommended)`,
tick `I understand, upgrade anyway` (shown only when extras exist), button **Upgrade to v13**, progress bar, then **Revert upgrade** and
**Clean up old BC exports** (with a "Yes, delete them" confirmation). Choosing 16384 shows `16384 px is for very large worlds: the export takes a long time and the pictures are large. The game reads such a map as compressed tiles (the [Maps] settings Max Map Size 16384 and Compact Maps Auto, the defaults); the in-game biome brush cannot paint on it.`
The upgrade refuses a size this machine cannot read **before** it starts: `A 16384 px map is bigger than [Maps] Max Map Size (8192) lets this machine read. Raise Max Map Size, or choose a smaller export.` (or `A <n> px map could not be read with these [Maps] settings: <why>.` with Compact Maps Off).
4096 stays the default; nobody has measured how long or how much memory Better Continents' own exporter needs at 16384.

### Steps

1. **Preconditions.** Refusals (verbatim, shown in the status line): `an upgrade is already running`;
   `this world is already on a BetterWorlds v13 profile`; `this is not a Better Continents world`;
   `the Better Continents plugin must be installed and loaded: it makes the export`;
   `load the world first (the export samples the running world)`; `only the host (or a single-player game) can upgrade a world`;
   `host / admin only`; `a previous upgrade or revert was interrupted; press Revert upgrade to clean it up first`;
   `this world's size (radius <R> m, edge <E> m) is outside what a BetterWorlds world can have (radius 2000 to 100000 m, edge 50 to 2000 m)`;
   `this world's Better Continents settings are in Steam Cloud storage, which BetterWorlds cannot move safely (move the world to local storage first)`;
   `an upgrade is already prepared; quit to the menu and start the world again to finish it`; `Better Continents cannot export now: <reason>`
   (BC10's reasons include "an export is already running", "no world is loaded", "world export is not allowed here"). With extras and no
   acknowledgement: `This world uses features a v13 profile cannot reproduce: ... Confirm the warning to upgrade anyway.`
2. **Export (BC10 does the work).** Options passed: `<size> amount=<A> nopreset nolocations`, then `forest=exact` only when the world has forest settings or a forest map (else `noforest`), `noheat` unless the world has a heat map,
   `noaltbiomes` only when **Carry alt biomes** is off, and (0.11.2) `edge=off` always: BC10's default ("as the world") writes the edge ring past World Size as it was **before** its drop-off, for Better
   Continents to drop again when it reads the map (WorldExport.cs `TryUndoEdgeDropoff`). An upgraded world does not apply the terrain keys, so it never would: upgrades made with 0.11.1 kept land
   undropped in that ring. With `edge=off` the heights are written as the world has them, drop-off included; the export's cfg then says `Map Edge Drop-off = false` for every world, and the
   import writes the world's own value back (step 4). A world that is only a baked layer on the game's terrain passes `noheight nobiomes noforest noheat` and gets no maps. Size: 2048, 4096, 8192 or 16384 px (16384 or more gives
   16384, 8192 or more gives 8192, 4096 or more gives 4096, otherwise 2048). `A` is the larger of 4 and the world's own Heightmap Amount, up to BC10's maximum (81 if unreadable); at
   amount 1 BC10 spans only -30 m to 170 m and clips higher peaks. BC10 also writes the fine heights when the world's Heightmap Amount is above about 4.9. The **location map is not exported** (the placed locations are in the save). Output folder:
   `BepInEx/config/BetterWorlds/legacy_bc_exports/<world name, filesystem-safe>/export-yyyyMMdd-HHmmss`; unfinished leftovers of earlier
   exports for the world are purged first. The export must be seen running (20 s grace), takes at most 45 minutes, and is cancelled and its
   folder deleted if the world changes. Keep playing while the status says `Exporting: <phase>` (progress 0 to 80 percent).
3. **Verify and clip check.** The export must report no error, the same world uid, phase `Done`, exactly the requested folder, and contain
   `heightmap.png` and `manifest.json`. If `manifest.json` has `clippedHigh` above 0 and clipping is not accepted, the upgrade stops:
   `The export had to cut off N pixel(s) of ground higher than its range (amount X); those peaks would come out flat in the v13 profile. Nothing was changed. To upgrade anyway, confirm with 'bw_bcupgrade start <size> clipok'.`
   Accepting (`AcceptClipping`: the UI tick, or `clipok`) continues and adds "(N pixel(s) of the highest ground were cut off, as you confirmed)".
   Other failure texts: `The export did not start: ...`, `The export did not finish: ...`,
   `The export took longer than 45 minutes and was cancelled.`,
   `The world was left while its export was running; the export was cancelled and nothing was changed.`
   If BC10's exporter differs from what the code expects: `Better Continents <ver> is not supported by this upgrade (<what>). Update Better Continents and BetterWorlds together, or keep this world on Better Continents.`
4. **Import (85 percent).** Plain file copies into the **world folder** `BepInEx/config/BetterWorlds/worlds/<name>_<uid>/` (never the global
   templates): `heightmap.png` (+ `heightmap-fine.png` when the export has one, tied to it by CRC-32), `biomemap.png`, `forestmap.png` and `heatmap.png` (only when the world has them), `lavamap.png` (every export has one), `coldmap.png` (from the export's `sources/`, when the world has one),
   (0.11.2) `paintmap.png` + `paintmap.txt`, `mossmap.png`, `terrainmap.png` + `terrainmap.txt`, `spawnmap.png` + `spawnmap.txt`, `vegetationmap.png` + `vegetationmap.txt` and `no_spawns_mask.png` (each from the export folder, else from its `sources/`; a legend only from beside its own picture),
   `biomemap_names.json` (the Expand World Data biomes `biomemap.txt` names, with their colours; when the legend's colours are not BetterWorlds' own, the staged `biomemap.png` is recoloured by BC10's nearest-colour rule; the notes are kept in the record's `BiomeLegendNotes`), `altbiomemap.png` + `altbiomemap.txt` with an
   `altbiomes.json` of `{ "Mode": "PlantedOnly" }` (when alt biomes are carried), `placements.bcp` (the baked layer, **only when the BetterBakes plugin is installed**), BC10's `export.cfg` saved as `heightmap.cfg` (it carries the forest and heat keys; the upgrade adds `Coldmap Scale` with a cold map, and `Heatmap Scale = 10` when a carried heat map has none; since 0.11.2 it sets `Map Edge Drop-off` to the world's own value, `false` only for a world without an edge (sidecar key 32), and adds `Biome precision = <n>` when the export's cfg has none), `maps_worldgen.json` (`HazardsFollowBiomeMap` = the world had its own biome map, `EwdBiomeHeights` = false, `LavaMap` = `lavamap.png` was carried, `BcTerrainKeys` = false because the exported heights already hold the terrain keys, and `BcMaps` / `BiomePrecision` / `TwinGuard` / `BcEdgeKey` = true for a world Better Continents shaped, false for a layer-only one),
   a `better_locations_config.json` holding only `"skipDefaultLocations": true` (when the world skipped the default locations), and a new **`world.json`** with the world's size:
   `WorldRadius` and `EdgeSize` are Better Continents' own World Size and Edge Size (outside radius 2000 to 100000 m / edge 50 to 2000 m the upgrade does not start), and `Layout` is
   `"scaled"` for a world Better Continents made since 0.10 (settings version 12 or later, not a game-terrain world) and `"vanilla"` for an older one, which only had its edge moved.
   If the export's maps span another size than the world's own (an older resized world), `heightmap.cfg`'s `World Size` and `Edge Size` are rewritten to what the maps cover and `world.json`
   keeps the world's own size. The import writes `world.json` itself, not through `WorldConfigStore`, which refuses every write to a world's `world.json`; the upgrade is the one writer
   the size rule allows. `world.json` records `"Sectors": "wide"` when the sidecar has Better Continents' wide-sectors marker (always, also above 65.4 km) and `"vanilla"` when it has none (also above 16.35 km); never `x16`.
   `biomemap.txt` itself and `README.txt` are not imported (the legend becomes `biomemap_names.json`, above). All or nothing: each file is staged as `<name>.<8 hex>.tmp`, an intent record
   `bw_bc_upgrade.json` (state `Importing`) is written, existing profile files are moved to `_upgrade_replaced_<timestamp>/` (never
   overwritten), the staged files are moved in; any failure rolls back (`Importing the export failed: ...`, state `Failed`). Then state is
   `Pending`, and the profile marker `bw_world.json` gets `Origin "bc-upgrade"`, `Isolated true`, `BcUpgrade "Upgraded from Better Continents v<N> (Pending)"`.
   The running world keeps running on BC10. Final message: the pending text, the clip note, ` The world keeps its size (radius <R> m + edge <E> m, <layout> layout).`, any notes about the maps' size, plus
   `The export copy stays in '<folder>'; 'bw_bcupgrade cleanup' deletes it.`
5. **Restart finishes it.** Quit to the main menu and start the same world. Before BC10 reads the world (a `ZNet.SetServer` prefix, host or
   server only; BC10 rewrites its sidecar on every save, so this cannot happen while the world runs) the code, for state `Pending` or `Applying`:
   refuses Steam Cloud sidecars, records the plan (`Applying`), copies each sidecar into `<world folder>/bc_sidecar_backup/<timestamp>-<n>-<original name>`
   verified by size and SHA-256, deletes the original and writes state `Applied`. Log: `Moved N Better Continents settings file(s) into this world's profile; this world now runs on its BetterWorlds v13 profile.`
6. **Afterwards.** The world loads as a normal BetterWorlds world with an isolated profile (no fallback to the global templates).
   `LegacyContinents.Classify` reports it as upgraded. Two first-load facts:
    - The profile marker's `BcLegacy` flag is frozen from `[General] BCLegacyMode` at the first v13 load. Keep it false, or BetterLands and
      BetterMountains stay out and the imported maps are not used.
    - Design mode stays off (the marker was written with `DesignMode false`); use **Resume design** if you want live editing.

### Steam Cloud

BetterWorlds does not move cloud files (Steam would put them back). At the finishing start the message is
`This world's Better Continents settings are in Steam Cloud storage, and BetterWorlds does not move cloud files (Steam would put them back). Nothing was changed and the world keeps running on Better Continents. Move the world to local storage first, or revert the upgrade.`
The precondition check refuses earlier with the text in step 1.

### Failure messages while finishing

| Message | Meaning |
|---|---|
| `The upgrade record looks damaged or foreign (<problem>); nothing was moved. The world keeps running on Better Continents.` | `bw_bc_upgrade.json` names paths the code would not have written |
| `Could not prepare the upgrade (<error>). Nothing was moved; the world keeps running on Better Continents.` | planning failed |
| `Could not finish the upgrade (<error>). Everything was put back; the world keeps running on Better Continents and the upgrade stays prepared.` | copy or delete failed, all restored, state back to `Pending` |
| `Could not finish the upgrade (<error>) and could not put everything back (...). Your settings files are safe in '<folder>'; use Revert upgrade.` | restore failed too |

### Cleanup

UI **Clean up old BC exports** (confirm with **Yes, delete them**) or console `bw_bcupgrade cleanup` deletes the kept `export-*` folders of the running
world under `legacy_bc_exports`: `deleted N export folder(s), M MB` or `no kept export folders for this world`. They are only copies. The UI
text says the copies are "in the save folder"; they are actually under `BepInEx/config/BetterWorlds/legacy_bc_exports/`.

### Revert

UI **Revert upgrade** (shown while pending or after an upgrade, not on a remote client) or `bw_bcupgrade revert`; host or single player (`LegacyContinents.Revert`: host / admin, then a client of a server is
refused with `only the host (or a single-player game) can revert an upgrade: the world's files are on that machine`); **a world must be
loaded** (at the menu: "no world is loaded"). It sets state `Reverting`, then:

- puts each sidecar back from its verified backup (if BC10 wrote a newer file there meanwhile, that file is first copied to
  `bc_sidecar_backup/newer-<stamp>-...`; the backup is deleted only after the restored file verifies);
- moves the imported profile files to `_upgrade_reverted_<stamp>/` (never deleted) and puts back the files the import had moved aside;
- sets state `Reverted` and the marker to `Origin "legacy-bc"`, `BcUpgrade "Upgrade reverted"`.

Message: `Upgrade reverted: the Better Continents settings file is back and N imported file(s) were moved to '_upgrade_reverted_...'; M earlier profile file(s) were put back. ... Start the world again to run it on Better Continents.`
Every step looks at the disk, so a cut-short revert is simply run again. While anything is left:
`The revert is not complete: ... Nothing was deleted; fix the problem and press Revert upgrade again.`

### States of `bw_bc_upgrade.json`

The record sits in the world folder and is written before each risky step.

| `State` | Meaning | What to do |
|---|---|---|
| `Importing` | crash while copying maps | load the world (it still runs on BC10), press **Revert upgrade** |
| `Pending` | ready, waiting for a restart | restart the world to finish, or revert to cancel |
| `Applying` | crash while moving the sidecar | start the world; it resumes (an original that is gone while its verified backup exists counts as moved) |
| `Applied` | done | revert if you want Better Continents back |
| `Reverting` | crash during revert | load the world, press **Revert upgrade** again |
| `Reverted` | back on BC10 | nothing |
| `Failed` | import rolled back | retry |

The record is untrusted: it is refused whole if its sidecar paths are not BC settings files, backups lie outside `bc_sidecar_backup`, file
names are not plain names, or the replaced folder is not a `_upgrade_replaced_*` folder directly in the world folder. Backups are never inside
the Valheim save tree (Valheim's own save code deletes files it does not know).

## Console: bw_bcupgrade

Console command for the machine that runs the world (host or single player; it runs where it is typed, so on a client it answers `only the host (or a single-player game) can upgrade a world`). Registered help text: `bw_bcupgrade [status | start [2048|4096|8192|16384] [confirm] [clipok] [noalt] | revert | cleanup]`.

| Command | Does |
|---|---|
| `bw_bcupgrade` or `bw_bcupgrade status` | prints the classification (for example `LegacyBC v12 extras=[AltBiomes, WideSectors] size=40000/500 layout=scaled plugin=True source=sidecar`), the banner or missing-plugin text, and `Upgrade: <phase> <percent>% <message>` |
| `bw_bcupgrade start [size] [confirm] [clipok] [noalt]` | words in any order; a number sets the size (2048, 4096 default, 8192 or 16384); `confirm` acknowledges extras; `clipok` accepts clipped high terrain; `noalt` does not carry the alt biomes. Prints `Upgrade started: 'bw_bcupgrade status' shows progress.` or `Upgrade not started: <reason>` |
| `bw_bcupgrade revert` | as Revert above |
| `bw_bcupgrade cleanup` | deletes the world's kept export folders |

## What does not carry over to v13

The sampled height map and biome map (plus BC10's export settings as `heightmap.cfg`, the fine heights, forest map, heat map, cold map, lava map, alt biomes and baked layer where the world has them) are imported, together with a `world.json` that keeps the world's size.

- Kept: the world's **size** (`world.json` from BC10's World Size and Edge Size, layout `scaled` or `vanilla` as above) and its **save**. A wide-sector save (up to 65.5 km) loads unchanged,
  because BetterWorlds uses BC10's exact sector and chunk mapping up to that size (`worlds-and-multiplayer.md`, "World size"). BC10 could not make worlds beyond 65.5 km, so no
  Better Continents world needs the extended scheme.
- A Better Continents world past 16.35 km total radius whose save was made with the game's own sectors (Better Continents' Wide Sectors was Auto or Off for an existing world) is read by the upgraded world on the wide sectors
  and **converted** on its first load: far objects are written in chunks of their own, and the game copies the old save first (`<world>_backup_<date and time>`). Do not **Revert upgrade** a converted world, and do not open it in Better Continents or in
  a BetterWorlds without wide sectors afterwards (restore the `_backup_` copy instead) (`worlds-and-multiplayer.md`, "Sectors and save chunks").
- Carried: alt biomes as a planted map with `Mode PlantedOnly` (frozen as placed now; `bw_bcupgrade start ... noalt` or the unticked checkbox drops them), the fine heights, the forest map and keys, the heat map, the cold map with its `Coldmap Scale`, the lava map, `skipDefaultLocations`, and
  the baked layer as `placements.bcp` when BetterBakes is installed (the pieces already standing in the save are kept, not placed twice), and (0.11.2) the paint, moss, terrain, spawn and vegetation maps with their legends, the location
  exclusion mask, `Biome precision`, `Map Edge Drop-off = false` and the Expand World Data biomes of the biome map (`biomemap_names.json`). Not carried: Better Continents' `Deep North Water` (the calm sea is opt-in in BetterWorlds: `oceans_worldgen.json` `DeepNorthCalmSea`, `oceans-weather.md`), Better Continents' undo folder for in-game bakes (records baked in game are drawn and
  solid but cannot be unbaked or undone by BetterBakes yet; run `bc_bake unbake world confirm` in Better Continents first to keep them editable), the alt biomes' random-placement rules (fixed seed, multipliers, overrides, thickness,
  mean height; switching the upgraded world to `Mode Random` re-rolls the random ones with BetterWorlds' rules), exact alt-biome borders (a border can move by up to one grid cell), more than 254 alt-biome combinations, Expand World Data biomes in the alt-biome map.
  The verbatim texts are `LegacyTexts.AltBiomesCarried` (shown next to the checkbox) and `LayerCarriedResult`.
- Terrain keys (`Heightmap Blend` / `Add` / `Mask` / `Override All` / `Alpha`, the rough map, `Mountain Noise`, `Mistlands Noise`, `Mountains Allowed At Center`,
  `Rivers`, the gaps): **in the exported heights**, never applied again. The upgrade writes `BcTerrainKeys: false`, so a world with the game's biome heights over its heightmap (Override All off)
  upgrades as its sampled final heights; its game rivers and rough ground are in the heightmap. `Map Edge Drop-off = false` (no world edge) **is** carried since 0.11.2, through its own rule
  (`BcEdgeKey`, `terrain.md`): no ship push, no edge kill, no edge water or wind; the heights are the exported ones (the sea goes on past the edge). Upgrades made with 0.11.1 kept the edge.
- Importing a raw Better Continents project or export (not the upgrade): see "Importing a Better Continents project, export or preset" below.
- Lost: BC10's own multiplayer download. Wide sectors are lost only for the one case above: a wide save in a world of 16,350 m or less. The location map is deliberately not exported (the placed locations are in the save). Noise stacks
  are in the exported heights.
- Approximate: terrain "follows the old terrain closely but not to the metre", so buildings on steep ground can sit a little higher or lower.
  Pixel size is roughly 21 km divided by the chosen size (derived, unverified against the exporter). Heights are 16-bit; one grey step is
  `200 * amount / 65535` metres (about 1.2 cm at amount 4). Peaks above the range flatten if clipping is accepted.

## Importing a Better Continents project, export or preset

**Importing a Better Continents project folder, world export or preset** (F7 Import project, `bw_import` on the console, or `tools/betterworlds.py --migrate`; into
the templates) is how a raw BC project becomes a new world. That new world applies the terrain keys (`BcTerrainKeys: true`, `terrain.md`). The import (0.11.2):

- takes `roughmap.png` and every other map BC10 has (paint, moss, terrain, spawn, vegetation, the location exclusion mask; from the folder, else its `sources/`, the mask also as `nospawns.png`);
- writes, for Better Continents' own config (no `export.cfg`), BC10's meaning of the keys it leaves out: `Mountains Allowed At Center = false` and `Map Edge Drop-off = true` (BC10's rim drop in the heights);
- turns `biomemap.txt` into `biomemap_names.json` (its Expand World Data names) and recolours `biomemap.png` when the legend's colours are not BetterWorlds' own (BC10's nearest legend colour decides each
  pixel; an unknown name reads as no opinion); a folder with its own `biomemap_names.json` keeps it; an older `biomemap_names.json` in the templates is put aside as `.bak` when a biome map comes without one;
- writes the cfg's alt-biome section (`Mode`, PlantedOnly above all, `Fixed Seed`, `Chance` / `Amount Multiplier`, `Region Size Scale`, `Distance Scale`, `Min Sector Thickness`, `Mean Sector Height`,
  `Fix Neighbour Check`, `Overrides` in the text form) into `altbiomes.json` when the folder has none (a key at BC10's default is left to BetterWorlds' own); `Grid` (`WorldEdge` or `Vanilla`) is carried as written, a raw Better Continents config (its BepInEx config, not an export.cfg) that leaves it out gets BC10's default `"Grid": "WorldEdge"`, a world export's cfg without it gets none, and any other value is named in a note and not carried (`alt-biomes.md`); `--migrate` does the same (`alt_biomes_from_cfg`, `tools/betterworlds.py:532-540`);
- reads heightmap.png's record (its tEXt chunk `BetterContinents`: the Heightmap Amount and Sea Level Adjustment it was exported for): a cfg without them gets the record's, a folder without a cfg
  gets one, and a cfg that says other values keeps them with BC10's warning. The game says the same warning once when a world loads such a heightmap at other values.
- (F7 import and `bw_import`) a complete design (`heightmap.png` + `heightmap.cfg`, or a noise-only preset) puts aside as `<name>.bak` every template map it does not bring, and the report names each (`launcher-and-cli.md`, section "In game: `bw_import`").
- `--migrate` follows the same rules (the alt `Grid` included) except that it never overwrites a file (`kept existing <file>`) and puts nothing aside as `.bak`.

Step by step: `playbooks.md`, "Import a Better Continents export or project (or a bw_export folder)".

## Better Continents file formats: the legends

BetterWorlds reads Better Continents 10's map legends with **one parser** (`modules/BetterWorlds.Director/Core/Maps/BcLegends.cs`, ported from `BetterContinents10/Legends.cs`, `ImageMapSpawn.cs`,
`ImageMapColor.cs`, `ImageMapTerrain.cs`); the Studio's legend reader and writer (`tools/bc_maps.js`) is a rule-for-rule port, tested on the same vectors. A legend is `<picture name>.txt` beside its picture
(`spawnmap.txt`, `vegetationmap.txt`, `paintmap.txt`, `terrainmap.txt`); `biomemap.txt` is read only by the import and the upgrade (`ProjectImporter.cs` `BcBiomeMapImport`). Pictures are matched on the
**exact** R, G, B and alpha (8-bit; 16-bit colour reduced as ImageSharp does). The lines are split as `File.ReadAllLines` does (a byte order mark dropped). Numbers are read in the invariant culture.

**Colours** (every legend): hex `RGB`, `RGBA`, `RRGGBB` or `RRGGBBAA` (one leading `#` allowed by the colour reader; 3 or 4 digits are doubled; alpha FF when not given), or 3 or 4 numbers `r,g,b[,a]`
(0 to 255, white space and a sign allowed). A colour that cannot be read warns `Cannot parse color <text>` and reads as transparent black `0,0,0,0`. A part of the number form that is **not a byte** (over 255, below 0 but `-0`, or not a whole number) is a "broken number": see each legend.
(Only 2 numbers is an unreadable colour, not a broken number; a fifth and later number is ignored.)

| Legend | Entry | Rules and quirks |
|:--|:--|:--|
| `spawnmap.txt`, `vegetationmap.txt` | one per line: `colour: entries` | **Lines starting with `#` are comments**, so `#FF0000: +Boar` is skipped: write `FF0000: +Boar`. Empty lines and lines without exactly one `:` are skipped. **White is always entry 0, `none`**, before the file's lines. **The last entry of a colour wins** in the lookup (a later line even overrides white's `none`). Opaque black and colours the legend does not list mean nothing (the game decides). A broken number **ends the legend at that line** (the entries before it stay). Entries, comma-separated: `+Name` (in every biome here: a spawner, or a plant for the whole 64 m zone, decided at its centre), `-Name` (never here), `none` (nothing here but what the entry lists bare or with `+`), a bare `Name` (kept out of `none`); `-+Name` reads as `+`; a later token wins for the same name. Names are prefab names in any case; `*` patterns: `*`, `prefix*`, `*suffix`, `*part*`, `prefix*suffix` (other shapes match nothing; a pattern that matches nothing stays as written) |
| `paintmap.txt` | `mask colour: image colour`, one per line or joined with `\|` | no comments (a `#` line is not skipped: `#RRGGBB` is a colour here); entries without exactly one `:` are skipped; **the first entry of an image colour wins**; a colour the legend does not list paints itself; no legend = every pixel is its own mask colour. A broken number **loses the whole legend**. Mask channels: red = dirt, green = cultivated, blue = paved; alpha (the Ashlands lava, the Mistlands moss) only where the paint's alpha is not 255 |
| `terrainmap.txt` | `ground: image colour`, one per line or joined with `\|` | as the paint legend; a ground is a name in any case (`meadows` / `ocean` = 0,0,0,0, `blackforest` 0,0,255,0, `swamp` 255,0,0,0, `mountain` / `deepnorth` 0,255,0,0, `plains` 0,0,0,255, `mistlands` 0,0,255,255, `ashlands` 255,0,0,255), `Default` (no override: the biomes' own ground), a colour, or with Expand World Data an EWD biome name (its ground colour; an unknown name or no EWD: no override, one warning). No legend or an empty one = the built-in legend `Default: 000000\|Meadows: 00FF00\|BlackForest: 007F00\|Swamp: 7F7F00\|Mountain: FFFFFF\|Plains: FFFF00\|Mistlands: 7F7F7F\|AshLands: FF0000\|DeepNorth: 00FFFF\|Ocean: 0000FF`, so black is no override |
| `biomemap.txt` (import and upgrade only) | `Biome: colour`, lines or `\|` | `#` lines and blank lines skipped; exactly one `:`; colour strict (hex or 3+ numbers, alpha dropped). A game biome by name in any case (`Black Forest`, `deep_north` too) or by the game's number; **a biome listed again keeps its place and takes its last colour**; a game biome whose colour cannot be read takes its default colour; another name is an Expand World Data biome (into `biomemap_names.json`); a number of no game biome reads as None. A legend with no entry is the default legend. When the legend's colours are not BetterWorlds' own (a custom colour for a game biome, a game biome left out, None not black, a name that reads as None, an EWD colour BetterWorlds reserves), the picture is **recoloured** by Better Continents' rule: each pixel takes the output colour of the nearest legend colour (the first of equally near ones). A default-colour legend changes no pixel |

**The EWD colour rule** (`BcBiomeMapImport.IsReserved` / `NearUsed`, the same in `tools/ewd.js assignColours`, `tools/bc_maps.js` and `tools/betterworlds.py`): an Expand World Data biome may not have a
colour that is **near black** (every channel under 8: "no opinion"), **within 20 RGB units** (squared distance 400 or less) of one of the nine base colours or the 32 alt-biome colours, or **within 3 units**
(squared distance under 9) of another EWD biome's colour. Such a colour is moved to the first free one of Better Continents' `AddedBiomeColors`, then of a 32-step grid, and the picture is recoloured.
The game itself refuses only a near-black colour (every channel under 8) or exactly a base or alt colour in `biomemap_names.json` (`BiomeMapData.IsReservedColour`, `Lands/Core/BiomeMapData.cs:166-171`,
through `EwdBiomeLegend.Parse`: a warning; the entry is left out), and a colour listed twice (the later entry is left out).

**`biomemap_names.json`** (BetterWorlds' own): `{ "version": 1, "biomes": [ { "rgb": [r, g, b], "name": "<EWD biome name as in its expand_biomes*.yaml 'biome'>" } ] }`, written only when the map uses EWD
biomes; each listed colour is matched exactly; names resolve through EWD at run time (`terrain.md`, "Expand World Data biomes").

## Gotchas for agents

- Never hand-edit `bw_bc_upgrade.json`; a record with unexpected paths is refused whole.
- Revert and the console need a loaded world. If the world cannot be loaded, restore manually: copy the `Backup` file named in the record over
  `Original` and check its SHA-256 (`Sha256`).
- Leftover `*.tmp` files in the world folder (`heightmap.png.<8 hex>.tmp`) are removed by the next import or revert.
- Do not start the upgrade on a world other players are on without telling them: afterwards they need BetterWorlds v13, not BC10.
- Upgrading needs BC10 installed in the same game; the export is made by BC10.

## Playbooks

### Decide whether to upgrade

1. Read the facts: the Utilities banner, or `bw_bcupgrade status` (`LegacyBC v<11|12> extras=[...]`).
2. If extras include `GameTerrain` (with more than a baked layer), `Unknown`, or `BakedLayer` while BetterBakes is not installed, recommend staying on Better Continents (or install BetterBakes first). `AltBiomes` are carried (read the
   "Carry alt biomes" text for what is lost). `WideSectors` is an extra only for a wide save in a world of 16,350 m or less
   total radius; a big wide world keeps its size and save. If the classification is `LegacyBCMissingPlugin`, install BC10 first. `CompactMaps` and `HighTerrain` are informational.
3. Upgrade only if the player wants the Studio tools and design mode on this world and accepts an approximate terrain and the loss list above.

### Upgrade safely

1. Close the game; copy the save (`<world>.db`, `<world>.fwl`) and the `BetterContinents` sidecar somewhere safe. Check that
   `[General] BCLegacyMode` is false in `BepInEx/config/com.wubarrk.betterworlds.cfg`.
2. Start the game with BC10 and BetterWorlds; load the world as host or single player (a client of a server, an admin too, cannot start it).
3. Pick a size and start: UI **Upgrade to v13**, or `bw_bcupgrade start 4096` (add `confirm` if extras exist; `clipok` only when the clip message
   appeared and flat peaks are acceptable).
4. Keep playing until the status says `Upgrade prepared. Quit to the main menu and start this world again to finish: ...`.
5. Quit to the main menu and start the same world.
6. Verify: the log shows `Moved N Better Continents settings file(s) into this world's profile; this world now runs on its BetterWorlds v13 profile.`;
   the world folder holds `heightmap.png`, `biomemap.png`, `heightmap.cfg`, `world.json` (the same radius and edge as the Better Continents world), `bw_bc_upgrade.json` with `State` `Applied` and
   `bc_sidecar_backup/<stamp>-1-BetterContinents`; the original `BetterContinents` file is gone from the save folder. Depending on the world also `heightmap-fine.png`, `forestmap.png`, `heatmap.png`,
   `altbiomemap.png/.txt` + `altbiomes.json`, `placements.bcp`, `better_locations_config.json`. **Revert upgrade** moves all of them away to `_upgrade_reverted_<stamp>/` and puts back what they replaced.
7. Compare terrain, then run `bw_bcupgrade cleanup`. To go back: `bw_bcupgrade revert`, quit, restart the world.

Pitfalls: Steam Cloud saves are refused; quitting during the export cancels it (nothing changed); `BCLegacyMode` true at first v13 load;
design mode is off afterwards.

### Recover from an interrupted upgrade

1. Open the world folder and read `bw_bc_upgrade.json` (`State`, `Sidecars[].Original`, `Sidecars[].Backup`, `Sidecars[].Sha256`).
2. Act by `State` using the table above: `Importing` or `Reverting` mean load the world and press **Revert upgrade**; `Pending` means restart or
   revert; `Applying` means just start the world; `Failed` needs nothing.
3. Verify after a revert: the log starts `Upgrade reverted: the Better Continents settings file is back`; the sidecar exists again at its original
   path with the recorded SHA-256; the backup is gone from `bc_sidecar_backup/`; starting the world shows the Better Continents banner;
   imported files sit in `_upgrade_reverted_<stamp>/`.
4. If the world cannot be loaded: copy the backup over the original path by hand and verify the checksum; do not edit the record.
