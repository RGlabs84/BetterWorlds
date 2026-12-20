# World export: `bw_export` and the Studio's Export tab

This file covers BetterWorlds' own world export (0.11.2): it turns the **loaded world**, as the game draws it, into a BetterWorlds **project folder**
(the maps, `heightmap.cfg`, `world.json`) that the Studio, the in-game import and the launcher read as they are. It is Better Continents 10's
`bc_export` with the same options, written for BetterWorlds' formats. Read it when a player wants a vanilla seed or a running world as a Studio
project, when an export must be started, watched or cancelled (also on a dedicated server), or when you set `[Export]` in the BetterWorlds config.

> **Not yet tested in game.** The export was written and compiled; its offline tests check a fake world pixel by pixel and the folder through
> `ProjectImporter`.

## Commands

| Command | What it does |
|---|---|
| `bw_export [options]` | Exports the loaded world on this machine. Any player may run it (not a cheat), unless the server's `Allow Export` is off. |
| `bw_export status` | What the export is doing (phase, percent), the last folder, the last error. |
| `bw_export cancel` | Stops it at the next row; its partial files are deleted. |
| `bw_export server <options>` | Asks the dedicated server to export its own world (every location, its own files). The game's `ZNet.RemoteCommand` checks the server's `adminlist.txt`; the answer and the export's end come back to the admin's console and go to the server's log. `bw_export server status` and `bw_export server cancel` go the same way. |
| `bw_export help` | The options and the defaults. |
| `bc_export ...` | The same command, registered only while Better Continents 10 is **not** installed (with it, `bc_export` is BC10's own). |
| `bw_savepreset [options]` | `bw_export` under Better Continents' `bc savepreset` name: BetterWorlds keeps a world's settings as a project folder, which `bw_export` writes. |

## Options (BC10's grammar, any case, invariant culture)

| Option | Default | Meaning |
|---|---|---|
| `<number>` or `size=` | `[Export] Default Size` (4096) | Pixels a side, 128 to `Largest Size`. 2048 and up keep the alt-biome map exact on the game's 12 m grid. |
| `amount=` | `Default Heightmap Amount` (1) | The Heightmap Amount the heights are encoded for, above 0, at most 81. 1 spans -30 m to 170 m at sea level 0.5 and clips higher ground; 2 spans -30 to 370 m. |
| `sealevel=` | `Default Sea Level` (0.5) | The Sea Level Adjustment the heights are encoded for, 0 to 1. |
| `heatscale=` | 10 | The Heatmap Scale the heat is encoded for, above 0, at most 100. |
| `edge=auto\|on\|off` | auto | auto: as the loaded world. on: Better Continents' rim drop past World Size (`Map Edge Drop-off = true`). off: no world edge at all (`= false`). |
| `forest=additive\|exact` | additive | additive: Forestmap Multiply 0 / Add 1 (hand-paintable; less forest than the game's own cannot be stored). exact: Multiply 1 / Add 1. |
| `fine=auto\|off\|4\|8` | auto | heightmap-fine.png beside heightmap.png; auto makes it with 4 bits where a grey step is above 1.5 cm (an amount above about 4.92). |
| `noheight` `nobiomes` `nolocations` `noforest` `noheat` `nocold` `noaltbiomes` `nolava` `nomoss` `nopaint` `nosources` | | Leave that map (or the carried files) out. `nocold` is BetterWorlds' own (BC10 has no cold map). |
| `perpoint` | | Heights sampled one biome per point instead of the zone-corner blend the game's terrain builder uses (differs near biome borders). |
| `paint`, `preset`, `nopreset` | | BC10's words, read; a BetterWorlds export makes no New World preset. |

## The Studio's Export tab

F7, tab **Export**: the map switches, the size (up to `Largest Size`), Heightmap Amount, Sea Level, Heat Scale, fine heights, map edge, zone blend and
exact forest; a line with the height range and step, an estimate (size, memory, time); **Start export** and **Defaults**; while it runs, the phase,
two progress bars and **Cancel**; afterwards the folder, a summary, **Open the folder** and **Copy the folder path**. A refusal (another export
running, the server's Allow Export, no world) shows under the Start button.

The optional **status box** (`[Export] Hud`, off by default; on a client the server's value): a small box at the top right with the phase and
the overall progress, shown while an export runs and for 30 s after, and shown or hidden with `[Export] Hud Hotkey` (F10; never F7, the Studio's key).

## Settings: `[Export]` in the BetterWorlds config (BC10's key names)

| Key | Default | Meaning |
|---|---|---|
| `Allow Export` | true | Whether players connected to this server may export. The machine that runs the world (single player, the host, a dedicated server's console) always may. **Server-authoritative**: a client uses the server's value. Turning it off stops a running client export. |
| `Hud` | false | The status box. Server-authoritative on clients. |
| `Hud Hotkey` | F10 | Shows / hides the status box (no Shift, Ctrl or Alt; never while typing). None = no key. |
| `Default Size` | 4096 | Size when none is given (no more than Largest Size). |
| `Default Heightmap Amount` | 1 | Amount when none is given (0.01 to 81). |
| `Default Sea Level` | 0.5 | Sea level when none is given. |
| `Largest Size` | 16384 | 4096, 8192 or 16384: the largest export this machine makes. |

They apply at once: Configuration Manager, or an edit of the config file (the `[Export]` section is read again half a second after the file
changes; no other section is touched). The server sends `Hud` and `Allow Export` to each client over two routed RPCs (`BetterWorlds_ExportSettings`,
and `BetterWorlds_ExportSettingsAsk` from the client): when the peer is added, when a client asks (it asks every 4 s, at most 6 times, until the
answer comes), and to everybody when they change. No join hook is involved. A client whose server never answers uses its own config.

## Output

`<BepInEx config>/BetterWorlds/projects/<world>/export-<yyyy-MM-dd-HH-mm-ss>/` (`-2`, `-3` ... for two in the same second). The Utilities tab's
**Scan for projects and bundles** finds it there. Files that are still being written end in `.tmp`; `manifest.json` is written last.

| File | Sampled from | Notes |
|---|---|---|
| `heightmap.png` | `GetBiome` at the 64 m zone corners and `GetBiomeHeight` per corner biome, smoothstep-blended (HeightmapBuilder's rule), on a near-tile build context | 16-bit grey, `v = (h / 200 + 0.15 - Lerp(1, -1, sea)) / amount`; tEXt `BetterContinents` = `Heightmap Amount = <R>; Sea Level Adjustment = <R>` (BC10's record) |
| `heightmap-fine.png` | the same heights | 8-bit, format 1; 0 under water and on ground steeper than a grey step a pixel; its record names heightmap.png's CRC-32; left out when every byte is 0 |
| `biomemap.png` | `GetBiome` per pixel | BetterLands' nine colours; Expand World Data biomes in exact colours of their own; a biome nothing names is black (the game decides) |
| `biomemap_names.json` | Expand World Data's names | Only when the map uses EWD biomes; keeps the colours the world's own file gives them while they stay free |
| `forestmap.png` | `GetForestFactor` against the game's noise at the scale the new world derives from Forest Scale | 16-bit; additive or exact |
| `heatmap.png` | `IsAshlands` and `GetAshlandsOceanGradient` | 16-bit; `(gradient + 0.00001) / scale` where it is Ashlands (one step at least), 0 elsewhere: IsAshlands is kept exactly (BC10 wrote the gradient alone) |
| `coldmap.png` | `IsDeepnorth` | 8-bit; white where it is Deep North (BetterWorlds reads only `cold > 0`) |
| `lavamap.png`, `mossmap.png` | the ground mask's alpha of the Ashlands / Mistlands corner (an EWD biome by its terrain) | 8-bit; left out when the map has no such ground |
| `paintmap.png` + `paintmap.txt` | the blended ground mask's RGB, BetterWorlds' ground paint (roads, towns, the baked layer) included | the legend has no mapping |
| `altbiomemap.png` + `.txt` | `World.m_biomeData`'s sectors (read on the main thread), nearest grid point (`LayoutGrid`) | single alt biomes keep their palette colour; `!` forces a name the rules would refuse; at most 254 classes |
| `altbiomes.json` | | `{"Mode": "PlantedOnly"}` |
| `locationmap.png` + `.txt` | host/server: every location instance; client: the map icons only | one pixel each on the exact grid, in the location's own zone, never touching its own colour (nudged up to 2 px, else dropped) |
| `heightmap.cfg` | | World/Edge Size, amount, sea level, BC10's neutral terrain keys, `Location Pin Grid = Exact`, Skip Default Locations, the forest keys, Heatmap/Coldmap Scale, the world's Biome precision and High Terrain, `Map Edge Drop-off` (see below), `[AltBiomes] Mode = PlantedOnly` |
| `world.json` | the world's size | radius, edge, layout; no Sectors (the new world picks its own) |
| `spawnmap`, `vegetationmap`, `terrainmap` (+ `.txt`), `no_spawns_mask.png`, `placements.bcp` | copied as the world has them (`sources`) | nothing samples them; the baked layer only when its ground could be taken out of the heights |
| `sources/` | the world's own folder (host / server only) | reference only: no import reads it (`coldmap.png` is left out of it when the export makes no cold map) |
| `README.txt`, `manifest.json` | | how to use the folder, the notes, every number; the manifest has `worldName` and `settingsVersion` 13 for the importer |

**The edge.** BetterWorlds reads `Map Edge Drop-off` three ways (`terrain.md`, "Every heightmap.cfg key"): missing = BetterWorlds' edge as always; `true` =
Better Continents' rim drop in the heights; `false` = no edge. `edge=auto` writes what the loaded world has; a world with the rim drop stores the
heights before it, so the new world applies it once.

## Use the folder

- **In game:** F7, Utilities & Layers, Scan for projects and bundles, select it, Import: the maps go to the global templates; the next NEW world takes them.
- **Web Studio:** drop the folder on it.
- **By hand:** copy the files (not `sources/`) into `BepInEx/config/BetterWorlds/` before creating the world.
- **Launcher:** `betterworlds.py --migrate <folder> --output <dir>` copies the maps, takes the folder's own `heightmap.cfg` (no Better Continents defaults are added) and copies `world.json` and `altbiomes.json` as they are.

## Threads, memory, time

The export's coroutine steps once a frame; the sampling runs on `min(8, cores - 2)` worker threads, a band of about two million pixels at a time,
while the band before is written by one task per map (`ExportPngWriter`, rows and IDAT chunks, `.tmp` until complete). Every hook the samplers call
(`GetBiome`, `GetBiomeHeight`, `GetForestFactor`, `IsAshlands`, `IsDeepnorth`, `GetAshlandsOceanGradient`) is already called by the game's own worker
threads and keeps the worker rules; the alt-biome classes, the locations, the EWD names and the store's files are read on the main thread. A failure
on a worker ends the export (its files deleted), never the game. Memory stays around 30 MB for the bands whatever the size (plus the zone corners:
4 bytes per 64 m zone). BC10's times on a dedicated server: about 12 s at 4096 px, 43 s at 8192, 3 minutes at 16384.

## Limits

- Only the generated world: buildings, terrain edits and placed objects are not exported.
- A client knows only the map-icon locations: export on the host or with `bw_export server` for every location.
- On a world with biome precision the heights are sampled with the zone corners; the cfg keeps the precision.
- Heat and cold are read through bilinear maps in the new world: their borders can move by up to a pixel outward.
