# Terrain: Lands, Mountains, maps, brushes and layers

This file covers everything that shapes the ground and the biomes: the BetterLands elevation profile (`lands.json`), the raster files
(`heightmap.png` + `heightmap-fine.png` + `heightmap.cfg`, `biomemap.png` + `biomemap_names.json`, `terrain_delta.png`, `forestmap.png`, `heatmap.png`, `coldmap.png`, `lavamap.png`), big maps (up to 16384 px
through tiles), High Terrain, BetterMountains (`mountains.json`), the in-game brushes (local sculpt, world terrain brush, biome brush), the shape
**layers** (bake, unbake, Forget), the datum rules (game Y versus the Studio) and how to produce and verify each file. Read it before you write or check
any terrain file, or before you tell a player how to reshape a world. Lakes, rivers and streams are in `water.md`; alt biomes are in `alt-biomes.md`;
the location map and `skipDefaultLocations` are in `placement.md`; roads are in `placement.md`. Design mode, multiplayer and zone regeneration are
described only as far as terrain needs them; see `worlds-and-multiplayer.md` and `placement.md`. The worldgen patch and threading rules for module
authors are in `developer.md`. BetterCaves is a reserved name with no features (last section before the playbooks).

## Overview

- **BetterLands** (F7 tab **Lands & Heights**): reads `lands.json`, `heightmap.png` (+ `heightmap-fine.png`), `heightmap.cfg`, `biomemap.png`, `terrain_delta.png`;
  changes height (profile, imported map, edit layer) and biome (biome map, elevation rules). The **map core** in the Director reads the big maps and the other map
  files (`forestmap.png`, `heatmap.png`, `coldmap.png`, `lavamap.png`, `locationmap.png`) and High Terrain.
- **BetterMountains** (**Mountains**): reads `mountains.json`; raises and caps the ground in a corridor around a polyline.
- **BetterLakes** (**Lakes**, **Rivers**): `lakes.json` and `rivers.json`; real-water lakes, rivers, streams and waterfalls. See `water.md`.
- **Layers** (Director, **Utilities & Layers**): reads `world_layers.json`; shape edits (level, paint, clear foliage) written into the ground.
- **BetterCaves**: nothing (a reserved name).

The order in which height is built for every point of the world:

1. Vanilla height for the point's natural biome.
2. BetterLands imported heightmap (replaces the vanilla height inside its square), then the elevation profile.
3. BetterMountains ranges, on top of that result.
4. BetterLands edit layer (`terrain_delta.png`): metres added to the final height.
5. BetterOceans polar removal (separate module).

Biome follows the same chain: `biomemap.png` pixels first, then the elevation rules, then the mountain corridor rule.

> **Note:** Existing trees, rocks, buildings and locations do not follow a terrain change. Design mode regenerates the zones of a brush-sized
> edit; a global edit (profile, new heightmap) rebuilds the terrain and then asks. Zones with player builds are never regenerated.

> **Test status (0.12.0):** 5-octave alpine mountains (`BetterMountains`), `heightmap.png`/`biomemap.png` loading, and EWD 1.86 coexistence are verified on Valheim 1.0.32 (`29/29` client autotest PASS). The in-game world/biome brushes, `terrain_delta.png`, design-mode auto-apply, and layer bake/unbake remain offline-verified only.

## Datum, units and world size

A **game Y** value is an absolute Valheim height; sea level = 30. The Studio shows metres above sea level (sea = 0) and adds 30 on export and
subtracts 30 on import. Files on disk and in bundles carry game Y, except the two keys in bold.

| File / key | Datum | Notes |
|:--|:--|:--|
| `heightmap.png` + `heightmap.cfg` | game Y | decoded with the formula under "heightmap.png and heightmap.cfg" |
| `lands.json` `SeaLevelOffset`, `BaseElevationShift` | metres (offsets) | applied to game Y; the profile output is clamped to -150 .. 480 m game Y |
| `terrain_delta.png` | metres (offset) | `(sample - 32768) * 0.01`, added to the final height |
| `mountains.json` node `height`, `maxHeight` | game Y | 50 .. 600 |
| `lakes.json` `WaterLevel`, `CurrentLevel`, `Center.y`, `OutletPos.y` | game Y | `WaterLevel` 30 .. 600 (`water.md`) |
| `rivers.json` point `bedY` | game Y (absolute) | river 20 .. 29, stream 1 .. 600 (`water.md`) |
| `vegetation.json` `TreelineAltitude`, `better_spawns_config.json` `peakStartAltitude` | **metres above sea level** | not converted (defaults 180 and 100) |
| `routes.json` waypoint `y` | game Y | `y <= 0` means "snap to terrain" |

The Studio sea-level slider becomes `Sea Level Adjustment = 0.5 + seaLevel / 400` in `heightmap.cfg`: each +0.01 lowers all ground by 4 m
relative to the water.

### World size

- A world's size is the `world.json` of its world folder: `WorldRadius` (default 10000 m, 2000 to 100000) and `EdgeSize` (default 500 m, 50 to 2000), plus a
  `Layout`. It is chosen when the world is created and frozen with it. The full rules are in `worlds-and-multiplayer.md`, section "World size". This file only covers
  what the size means for terrain files.
- The **world's total radius** is `WorldRadius + EdgeSize` (10500 m in a vanilla world, at most 102000 m). The raster files cover the square of side
  `2 * (World Size + Edge Size)`, centred on the world origin: 21000 m for the defaults, 201000 m for a 100000 m radius with the default edge. Pixel size = side / (width - 1). For the vanilla
  side: 4096 px = 5.13 m, 2048 px = 10.25 m, 8192 px = 2.56 m. For a 100000 m radius with a 500 m edge (side 201000 m): 16384 px = 12.3 m, 8192 px = 24.5 m, 4096 px = 49.1 m, 2048 px = 98.2 m.
  The Studio keeps rasters at most 1024 px, which is about 196 m per pixel at that size.
- `heightmap.cfg` should carry the same `World Size` and `Edge Size` as the world. **When a line is missing, the world's `world.json` value is used** (not 10000 or 500).
  The Studio writes the same numbers to both files. At the main menu (no world loaded) a template `heightmap.png` without a cfg is read for the size the **templates'** `world.json` gives. A raster made for another size is stretched over the square it is given, so it lands in the wrong place.
- Ground, biomes, locations and vegetation follow the world's own total radius, not Valheim's 10500 m. Mountain nodes and lake centres outside the total radius are
  moved onto that circle.
- With the default layout (`"scaled"`) the biome bands and rings, the location distances and vanilla's lakes follow the radius (`LayoutRatio = WorldRadius / 10000`), so the
  same picture drawn in the Studio at a 40000 m radius lines up with the game.
- **Wide sectors** (Better Continents' name for the sector array beyond the game's 16.4 km) are built in: a world with a total radius above 16350 m gets them
  automatically. Worlds up to a total radius of 65,376 m use Better Continents' own sector layout, so a wide Better Continents save loads unchanged after the upgrade (`better-continents.md`).

## Files and where they live

Global templates are in `BepInEx/config/BetterWorlds/`; each real world has a world folder `BepInEx/config/BetterWorlds/worlds/<name>_<uid>/`.
A host or single player reads the world folder; a worldgen file never falls back to the global templates once a world has a profile (editing a
template cannot change an existing world). A remote client uses only the server's copies.

- `lands.json`, `mountains.json`, `altbiomes.json`, `altbiomemap.txt`, `roads.json`, `rivers.json`: worldgen (frozen with the world); synced to clients as inline JSON or text.
- `heightmap.png`, `heightmap-fine.png`, `biomemap.png`, `altbiomemap.png`, `forestmap.png`, `heatmap.png`, `coldmap.png`, `lavamap.png`, `terrain_delta.png`, `clearmask.clear`, `heightmap.cfg`
  (any `*.cfg` counts as worldgen): worldgen; synced by map transfer.
- `biomemap_names.json` (the Expand World Data legend of `biomemap.png`, below): worldgen, synced inline, adopted from the templates.
- `maps_worldgen.json` (0.11.2): the rules the world was **created** with, written once by the host at the world's first load and never by the Studio:
  `{"HazardsFollowBiomeMap", "EwdBiomeHeights", "LavaMap", "BcTerrainKeys", "BcMaps", "BiomePrecision", "TwinGuard", "BcEdgeKey"}`, all `true` for a world created now, all `false` for a world
  that existed before 0.11.2 (so its terrain and hazards do not change). Worldgen, synced, **never a template** (never adopted, never reset). No file, or a field the file does not have, = `false`.
  A world upgraded from Better Continents gets the upgrade's own values. The whole decision table: `worlds-and-multiplayer.md`, "maps_worldgen.json: the rules a world was created with".
- `roughmap.png` (0.11.2, Better Continents' rough map): worldgen, synced like `forestmap.png`, adopted from the templates; read only by a world that applies the terrain keys
  (`BcTerrainKeys`) with Heightmap Override All = false.
- Better Continents' other maps (`spawnmap.png`/`.txt`, `paintmap.png`/`.txt`, `mossmap.png`, `terrainmap.png`/`.txt` to clients; `vegetationmap.png`/`.txt`, `no_spawns_mask.png` or
  `nospawns.png` host only) have registry rows (sync kind and PNG roles) and are read only by a world with `BcMaps`; an import takes them (also from a world export's `sources/`), and the
  Better Continents upgrade carries them.
- `locationmap.png` + `locationmap.txt`: worldgen, but **server-only**: frozen with the world and never sent to players (`placement.md`).
- `lakes.json`: **runtime**, editable while frozen, also stores the drained level; synced live as inline JSON (`water.md`).
- `world_layers.json`, `layer_<id>.undo` (Director): per world only, never a template; not synced (the host's world).
- Templates that only a **new** world adopts (not even **Adopt global templates**): `world.json`, `roads.json`, `rivers.json`, `clearmask.clear`.

**Frozen versus design mode** (details in `worlds-and-multiplayer.md`). Worldgen files are frozen once a world is loaded, unless design mode is on or the host ticks
**Allow live worldgen edits this session** (Utilities & Layers). Design mode is ON for a brand-new world and OFF for a world that already had a save; F7 > **Utilities &
Layers** has **Finish design** and **Resume design**. A changed worldgen file on disk while frozen is ignored with a log warning. A Better Continents world gets no
profile, no ranges and no brushes.

New worlds copy the templates once if `[Worlds] AdoptTemplatesIntoNewWorlds` is true (default); this includes a `terrain_delta.png` in the global folder.
**Adopt global templates** (Utilities & Layers) replaces a world's files with the templates (old ones kept as `.bak`) and applies on the next load.

## lands.json (elevation profile)

Unknown keys are ignored; missing keys keep the identity value, so `{ "HeightMultiplier": 1.3 }` is valid. Key matching is case-insensitive.
NaN or Infinity falls back to the default. Values are clamped on load; the F7 Studio sliders use exactly these limits.

| Key | Type, unit | Default | Clamp | Meaning |
|:--|:--|:--|:--|:--|
| `FormatVersion` | int | 1 | always written as 1, ignored on read |  |
| `Preset` | string | `Custom` | any text; empty becomes `Custom` | Informational: the preset the sliders were last set from |
| `SeaLevelOffset` | float, m | 0 | -60 .. 60 | Subtracted from every height before scaling; positive: the sea rises relative to the land |
| `HeightMultiplier` | float, x | 1.0 | 0.25 .. 2.75 | Scales land above the water; the sea floor scales by the same factor capped at 2x |
| `BaseElevationShift` | float, m | 0 | -100 .. 150 | Added to every height |
| `MountainBoost` | float, x | 1.0 | 0.25 .. 3.0 | Extra scale for ground far above the water |

The mapping. Input is the raw game Y. `h = Y + BaseElevationShift - SeaLevelOffset`. Above 30 m: `aboveSea = h - 30`;
`t = clamp((aboveSea - 25) / 95, 0, 1)` (the peak blend runs from 25 m to 120 m above the water);
`scale = HeightMultiplier + (HeightMultiplier * sqrt(MountainBoost) - HeightMultiplier) * t`, clamped to 0.25 .. 2.75; `h = 30 + aboveSea * scale`.
At or below 30 m: `h = 30 - (30 - h) * min(max(HeightMultiplier, 0.25), 2)`. The result is limited to -150 .. 480 m. An identity profile (all four
values within 0.001 of identity) returns the input unchanged and does not clamp.

| F7 Studio button | `Preset` | SeaLevelOffset | HeightMultiplier | BaseElevationShift | MountainBoost |
|:--|:--|:--|:--|:--|:--|
| **Archipelago** | `BalancedArchipelago` | 0 | 1.00 | 0 | 1.00 (identity) |
| **Highlands** | `AlpineHighlands` | -4 | 1.25 | 8 | 1.35 |
| **Lowlands** | `GentleLowlands` | 2 | 0.70 | -2 | 0.75 |
| **Deep Fjords** | `DeepFjords` | 0 | 1.40 | -4 | 1.40 |
| **Massive Peaks** | `ExtremeMountains` | -5 | 1.60 | 12 | 1.75 |

```json
{
  "FormatVersion": 1,
  "Preset": "AlpineHighlands",
  "SeaLevelOffset": -4.0,
  "HeightMultiplier": 1.25,
  "BaseElevationShift": 8.0,
  "MountainBoost": 1.35
}
```

With a loaded world and design mode on, a slider or preset change is applied 0.6 s after you stop moving it and announced as a whole-world change. At the main menu
the sliders autosave the global template about 0.75 s after the last move. Without design mode use **Apply to this world now** after unlocking live edits;
**Save as template for new worlds** writes the template only.

## Raster formats

### Shared placement

`heightmap.png`, `heightmap-fine.png`, `biomemap.png`, `terrain_delta.png`, `forestmap.png`, `heatmap.png` and `locationmap.png` cover the same square: side
`2 * (World Size + Edge Size)`, centred on the origin (the world's `World Size` and `Edge Size` from `heightmap.cfg`, which default to the world's `world.json`).
**Row 0 is north (+Z); column 0 is west (-X).** Pixel centres are corner-aligned (the first and last centres sit on the square's edges), so
pixel `(px, py)` of a `W x H` image is at

```text
X = (px / (W - 1) - 0.5) * Side
Z = (0.5 - py / (H - 1)) * Side
```

Outside the square the image has no effect and vanilla values continue. A wrong extent or a flipped row order is the most common mistake; test with
one asymmetric feature (an island in the north-east corner) before you build the whole map.

### heightmap.png and heightmap.cfg

Decode (the exact formula the game uses). `norm` is the bilinearly interpolated sample divided by 65535 (an 8-bit sample is multiplied by 257 first):

```text
Y = 30 + (norm * Amount - 0.30) * 200 + (1 - 2 * SeaLevelAdjustment) * 200        (game Y)
```

With the defaults (`Amount` 1, `Sea Level Adjustment` 0.5) `Y = 30 + (norm - 0.30) * 200`: norm 0.30 is sea level, 0.0 is 60 m below it, 1.0 is
140 m above it. Inverse for authoring, with `E = Y - 30`: `norm = ((E - (1 - 2 * SLA) * 200) / 200 + 0.30) / Amount`, clamped to 0 .. 1.
The maximum height above sea is `(Amount - 0.30) * 200` m (Amount 2: 340 m). Grey images use the grey channel; a **colour** image (RGB, RGBA, palette) is
read as **BT.709 luminance** of its 16-bit components, `0.2126 R + 0.7152 G + 0.0722 B` (Better Continents 10's and ImageSharp's rule); alpha is ignored.
Grey maps (r = g = b), which the Studio writes, read identically for all 65536 values. **Behaviour change:** before this release a colour heightmap was read
from the red channel only, so an existing world made with a non-grey `heightmap.png` can come out with different terrain. A 16-bit RGB `biomemap.png` now rounds
to 8 bits (ImageSharp) instead of taking the high byte, which can change a pixel at a colour boundary. The imported height replaces the vanilla height inside the
square; the profile is applied after it.

`heightmap.cfg` is plain text, one Better Continents style `Key = value` per line, read by **one parser** for Lands, Forest, Heat and High Terrain. Lines starting
`#`, `;` or `[` are ignored (a `[World]` header is fine). Keys are case-insensitive; values are invariant-culture floats; **a later line wins**. At least one known
key must be present.

#### Every heightmap.cfg key

The key names are Better Continents 10's (`BetterContinents10/SettingsSchema.cs`), except `Location Pin Grid` (BetterWorlds' own). "Missing" is what the game does when the line is not there. "Gate" is
the world's `maps_worldgen.json` rule (`worlds-and-multiplayer.md`, "maps_worldgen.json"): on a world whose rule is off the key is ignored and the log says so once
(`[Maps] heightmap.cfg: <key> = <v> is ignored for this world (made before BetterWorlds 0.11.2) ...`). The Studio writes a Better Continents key only when it differs from its missing value.

| Key | Type, range in game (BC10's) | Missing | Gate | Read by | Studio control |
|:--|:--|:--|:--|:--|:--|
| `World Size` | float > 0, m | the world's `WorldRadius` (10000 vanilla) | - | `MapSquare` (`Director/Core/Maps/MapSquare.Geometry.cs:19`), BetterLands | World settings, card 1 (the world's radius) |
| `Edge Size` | float >= 0, m | the world's `EdgeSize` (500) | - | as above | card 1 |
| `Heightmap Amount` | float > 0 (BC10: up to 81; BetterWorlds has no upper cap); beats `Default Heightmap Amount` wherever either stands | 1 | - | BetterLands, High Terrain, the forest | fitted by the export to the design's range |
| `Default Heightmap Amount` | as above; used only when `Heightmap Amount` is missing (BC10's export-encoding key) | - | - | as above | kept as written |
| `Sea Level Adjustment` | float (BC10 0..1); 0.5 neutral; ground shifts by `(1 - 2 * SLA) * 200` m | 0.5 | - | BetterLands | sea-level slider (`0.5 + seaLevel / 400`) |
| `Heightmap Blend` | 0..1 (clamped with a note) | 1 | `BcTerrainKeys` | `BcTerrainKeys.From` (`Director/Core/Maps/BcTerrainKeys.cs:102-120`), applied in `Lands/Core/BcTerrain.cs` | BC Keys card |
| `Heightmap Add` | -1..1 | 0 | `BcTerrainKeys` | as above | BC Keys card |
| `Heightmap Mask` | 0..1 | 0 | `BcTerrainKeys` | as above | BC Keys card |
| `Heightmap Override All` | `true` / `false` | true | `BcTerrainKeys` | as above | BC Keys card |
| `Heightmap Alpha` | `true` / `false`: reads `heightmap.png`'s alpha (16-bit or 8-bit grey+alpha / RGBA) | false | `BcTerrainKeys` | as above (`MapLoader.Alpha16`) | BC Keys card + the Painter's **Game Terrain** brush |
| `Roughmap Blend` (+ `roughmap.png`) | 0..1; Override All off only | 1 | `BcTerrainKeys` | as above | BC Keys card + the Painter's **Roughness** brush |
| `Mountain Noise` | 0..5; Override All on only (BC10's config default 1, its settings default 0: a missing key is 0 here because BC10's export.cfg never writes it) | 0 | `BcTerrainKeys` | as above | BC Keys card |
| `Mistlands Noise` | 0..5; as Mountain Noise | 0 | `BcTerrainKeys` | as above | BC Keys card |
| `Mountains Allowed At Center` | `true` / `false` (BC10's default false) | true | `BcTerrainKeys` | as above | BC Keys card |
| `Map Edge Drop-off` | `true` / `false` | BetterWorlds' edge (no rim drop in the heights) | `false`: edge checks `BcEdgeKey`, heights `BcTerrainKeys`; explicit `true` (rim drop): `BcTerrainKeys` | `BcTerrainKeys.From` / `NoEdgeChecks`, `MapsCoreModule.cs:244-245`, `EdgePatches` | BC Keys card: a three-way choice |
| `Rivers` | `true` / `false`; Override All off (or a noise-only world) only | true | `BcTerrainKeys` | `BcTerrainPatches` (`AddRivers`) | BC Keys card |
| `Ashlands Gap`, `Deep North Gap` | `true` / `false`; Override All off (or noise-only) only | false | `BcTerrainKeys` | `BcTerrainPatches` (the gap prefixes) | BC Keys card |
| `Biome precision` | whole number 0..31 (a float that is whole is accepted; above 31 = 31 with a note; unreadable = off) | 0 (off) | `BiomePrecision` | `GroundMapsModule.PrecisionOf` (`Director/Core/Maps/GroundMapsModule.cs:259-293`) | BC Keys card, group Biomes (slider 0..31) |
| `Heatmap Scale` | float; the game accepts 0 to 1,000,000 as it is (BC10's range 0..100 is not enforced in game; the Studio keeps 0..100); anything else gives 10 and `Heatmap Scale must be a number from 0 up; 10 is used.`; 0 = no heat map | 10 | - (any world with `heatmap.png`) | `Oceans/Core/HeatMap.cs:108-111` | Painter, Heat, Cold & Lava card |
| `Coldmap Scale` | float 0..100: outside is clamped (`Coldmap Scale = <v> is outside 0 to 100; <c> is used.`), not a number gives 10 (`Coldmap Scale must be a number from 0 to 100; 10 is used.`); 0 = no cold map | 10 | - (any world with `coldmap.png`) | `ColdMapData.ScaleOf` (`Director/Core/Maps/ColdMapData.cs:43-55`) | Painter, Heat, Cold & Lava card |
| `Forest Scale` | 0..10 (clamped with `Forest: <key> = <v> is outside <min> to <max>; <c> is used.`); 0.5 = the game's own size | 0.5 | - | `ForestLoader` (`Director/Core/Maps/ForestLoader.cs:66-69`) | BC Keys card, group Forest |
| `Forest Amount` | 0..1 | 0.5 | - | as above | as above |
| `Forest Factor Overrides All Trees` | `true` / `false` (host only) | false | - | `ForestTrees` | as above |
| `Forestmap Multiply`, `Forestmap Add` | 0..1 each | 1, 1 | - | `ForestLoader` | as above |
| `High Terrain` | `Auto` \| `On` \| `Off` (anything else: Auto, with a warning) | Auto | - | `HighTerrain` (`MapsCoreModule.cs:334-348`) | kept as written |
| `Skip Default Locations` | `true` / `false`; `better_locations_config.json` `skipDefaultLocations` wins when set | false | - | BetterLocations (`LocationFilterEngine.cs:65`) | kept as written (the Locations studio writes the JSON key) |
| `Override Start Position`, `Start Position X`, `Start Position Y` (Y = world z) | bool; floats; outside the world's total radius it is not applied (`The start position override was NOT applied: (x, z) is outside the world (radius R m).`), nor in a zone that already holds a location; under water is not checked | false | - | BetterLocations (`LocationMapPass.cs:130`, `:198-199`) | start position editor (hub, Locations studio), `locations_cli.py start` |
| `Location Pin Grid` | `Exact` \| `Corner` (anything else: Exact) | Exact | - | BetterLocations (`LocationMapSource.cs:38`) | kept as written (`placement.md`) |

Lines the game does not read (`Seed`, `Continent Size`, `Sea Level`, `Ocean Channels`, the per-machine `Compact Maps`, `Map Memory`, `Max Map Size`, ...) are ignored; the Studio keeps them on a
round trip. There is no flatmap. `bw_maps info` prints every key the loaded world's cfg has that BetterWorlds reads.

If the values are invalid (World Size <= 0, Edge Size < 0, Amount <= 0) the whole file is rejected with `values out of range (World Size > 0, Edge
Size >= 0, Heightmap Amount > 0 required)` and the defaults apply. `Sea Level`, `Seed` and the other Better Continents keys are not read by the game.
**Legacy `*.cfg`:** if `heightmap.cfg` is missing or has no known key, a host or single player tries the world's other `*.cfg` files in ordinal order; the first with
a known key wins and is copied into `heightmap.cfg` (header `## Migrated from <name> by BetterWorlds so the server can sync it.`). A remote client uses exactly the
server's `heightmap.cfg` or the defaults.

The decoder reads every standard colour type and bit depth, all filters and Adam7 interlace. Use **16-bit greyscale**; 8-bit gives 256 height steps (terraces).
`heightmap.png` and `biomemap.png` go through the map core (next section), which reads rows and never decodes a whole picture. `terrain_delta.png` and
`altbiomemap.png` keep the older decoder, which refuses an image whose decoding needs more than 400 MiB (inflated rows + output + compressed bytes): 8192 x 8192
RGBA 8-bit does not fit; 8192 x 8192 grey 16-bit does.

### Better Continents terrain keys (worlds created by 0.11.2 or later)

The gate is `maps_worldgen.json`'s `BcTerrainKeys`. It is written once, when a world first loads, and synced to clients:
- true for a world created by BetterWorlds 0.11.2 or later, including one made from a raw Better Continents project imported into the templates;
- false for a world that existed before, and for a world upgraded from Better Continents, whose exported heights already hold these keys.

A key that is missing keeps its 0.11.1 meaning, so a new world without these keys is shaped exactly as before.

| Key | Range | Missing | What it does (BC10's formula) |
|:--|:--|:--|:--|
| `Heightmap Blend` | 0..1 | 1 | `blended = Lerp(0, h * Amount, Blend)` |
| `Heightmap Add` | -1..1 | 0 | `+ h * Add` |
| `Heightmap Mask` | 0..1 | 0 | `Lerp(blended, blended * h, Mask)`; Blend = Add = Mask = 0 ignores the heightmap |
| `Heightmap Override All` | bool | true | false = the game's biome heights over your heightmap (below) |
| `Heightmap Alpha` | bool | false | the heightmap's alpha blends its base height with the game's own (transparent = the game's terrain) |
| `roughmap.png` + `Roughmap Blend` | 0..1 | 1 | Override All off only: `Lerp(smooth, game height, rough * Roughmap Blend)` |
| `Mountain Noise` | 0..5 | 0 | Override All on: ridges on Mountain and Deep North above 30 m (faded in over 20 m), x 200 m x scale |
| `Mistlands Noise` | 0..5 | 0 | Override All on: crags on Mistlands above 10 m (faded in over 15 m) |
| `Mountains Allowed At Center` | bool | true | false: base heights above 0.28 within the game's `m_minMountainDistance` (1000 m) are squashed towards 0.28 .. 0.38 |
| `Map Edge Drop-off` | bool | missing: BetterWorlds' edge | false: no edge at all (no drop-off, ship push, edge kill, edge water or edge wind); an explicit `true`: BC10's rim drop in the heights (below) |
| `Rivers` | bool | true | Override All off only: false keeps the game's rivers out of its biome heights |
| `Ashlands Gap`, `Deep North Gap` | bool | false | Override All off only: true keeps the game's flattening around each ring |

- **Units.** BC10's base height is `F(h) - 0.15 + Lerp(1, -1, Sea Level Adjustment)` (x 200 m = game Y). F is the blend / add / mask shape above, and
  `h * Amount` without it. With F = `h * Amount`, that is exactly the decode formula above, so the same keys give the same metres as in BC10.
- **Override All on** (the default):
    - The heightmap replaces the height of every biome, as always.
    - Then come the centre clamp, the alpha blend with the game's own base height, and `+ noise` (BC10's postfix).
    - Then BetterWorlds' own layers: the lands.json profile, BetterMountains' ranges (they stack on top), the terrain delta, the river carve and the polar removal.
    - No drop-off is added to the heights while `Map Edge Drop-off` is missing: the edge stays as BetterWorlds makes it. **`Map Edge Drop-off = true` written in the cfg** (0.11.2) adds BC10's V3
      drop-off: past World Size the base height falls towards -0.2 (x 200 m) at the edge, and to -2 over its last 10 m, as Better Continents' base height has it (and a Better Continents world export
      made with its edge "on" expects: it stores the edge ring before the drop-off). Importing a raw Better Continents project writes it when the key is missing (BC10's default); the Studio keeps an
      explicit `true` it read.
- **Biome for the noise.** The noise takes the biome label BetterWorlds gives the point: a painted biome, or Mountain where the ground is at least
  80 m over the heightmap. On such a world the label reaches the height call, and the four corners of each 64 m terrain tile blend it, as in BC10. A
  painted Mistlands, Ashlands or Deep North label therefore also brings that biome's ground paint.
- **Override All off:**
    - The game's `GetBaseHeight` answers BC10's V3 base height from the heightmap: shape, sea level, the drop-off past World Size (unless Map Edge
      Drop-off = false), the centre clamp, and the alpha.
    - The game's own biome heights are then made over it: hills, Mountain doubling above 80 m, Mistlands crags, rivers, and the gaps when they are on.
    - Labels are the game's own, which follow that base height, as on vanilla terrain.
    - `roughmap.png` (16-bit grey or any PNG by brightness, over the heightmap's square, synced like the other maps) mixes the smooth height back in where
      it is dark.
- **The edge, in two parts** (0.11.2). `Map Edge Drop-off = false` takes away:
    - the edge **checks** (the ship's push back, the edge kill, the water's edge and its drop, the edge wind), on a world whose `maps_worldgen.json` says `BcEdgeKey`: a new world, and a world upgraded
      from Better Continents (an edgeless BC world stays edgeless);
    - the **heights'** edge (the game's base and biome heights past the edge), on a world that applies the terrain keys (`BcTerrainKeys`). An upgraded world keeps the heights of its size: its exported
      heights have no rim drop, and the sea goes on past the edge.

  Both parts are patched for BC10's 1E30 m (`EdgePatches`, one patch group whose parts read their own size); the world's own size, layout and sectors do not change. The maps core says
  `map edge: no ship push, edge kill, edge water or edge wind; heights: ... (Map Edge Drop-off = false)` in its status, and the log `World size: this world has no edge ...`. A world made before
  0.11.2 ignores the key and says so.
- **The log.** At world load the maps core logs one line: `Better Continents terrain keys: on (...)`, `on, all at their defaults`, or `off for this
  world`. BetterLands logs `Better Continents terrain: ...` with the patches it switched. The F7 Lands tab shows both under "4. Imported maps". The keys
  are edited in the Studio (World settings), not in F7.

### Better Continents noise stack (noisestack.json, worlds created by 0.11.2 or later)

Better Continents 10's noise layers (its `bc hl` stack, and what its four presets are made of), ported bit for bit to BetterLands (`Lands/Core/Noise/`, FastNoiseLite
1.0.1 as BC10 ships it). **Only worlds created by 0.11.2 or later** (`maps_worldgen.json` `BcTerrainKeys`); an older world or a BC upgrade logs
`noisestack.json is not used ...`. A worldgen file like the maps: synced to clients (inline), frozen with the world, adopted from the templates, covered by the join hash.

- **File**: BC10's `NoiseStackSettings` as JSON, every field by its BC10 name, plus `"version": 1` and BC10's world setting `GlobalScale`
  (every frequency is divided by it; 1 when left out, 0.99999994 in the presets):
  ```json
  { "version": 1, "GlobalScale": 1,
    "NoiseLayers": [ { "Version": 1,
      "noiseSettings": { "NoiseType": "OpenSimplex2", "Frequency": 0.0005, "Aspect": 1, "FractalType": "FBm", "FractalOctaves": 7, "FractalLacunarity": 2,
                         "FractalGain": 0.5, "FractalWeightedStrength": 0, "FractalPingPongStrength": 0, "CellularDistanceFunction": "Euclidean",
                         "CellularReturnType": "CellValue", "CellularJitter": 0, "DomainWarpType": "OpenSimplex2", "DomainWarpAmp": 0, "Invert": false,
                         "UseSmoothThreshold": false, "SmoothThresholdStart": 0, "SmoothThresholdEnd": 1, "UseThreshold": false, "Threshold": 0,
                         "UseRange": false, "RangeStart": 0, "RangeEnd": 1, "UseOpacity": false, "Opacity": 1, "BlendMode": "Normal" },
      "noiseWarpSettings": null, "maskSettings": null, "maskWarpSettings": null } ] }
  ```
  Enums take BC10's names (any case) or numbers. A field left out takes BC10's `NoiseSettings.Default()`. Unknown fields, unreadable values, octaves outside 1..16
  and more than 32 layers are logged and corrected; not JSON, no `NoiseLayers` list or a newer `version` means the file is not used (a reload keeps the previous stack).
  Blend modes: Normal, Darken, Multiply, ColorBurn, LinearBurn, Lighten, Screen, ColorDodge, LinearDodge, Overlay, HardLight, SoftLight, VividLight, LinearLight,
  PinLight, HardMix, Difference, Exclusion, Subtract, Divide.
- **Maths** (BC10's, in its order): each layer's noise is warped (a layer without warp settings is still warped by a default FastNoiseLite, as in BC10), normalised to
  0..1 by the min and max of the unwarped noise on a 100 x 100 grid over the map square, then Invert, smooth threshold, range, threshold, opacity; it is blended over
  the value under it, and a mask mixes the result back towards that value. Layers apply in order.
- **Seed**: the world's seed (`World.m_seed`, the seed name's `GetStableHashCode`): layer i uses seed x 31 x (i + 3), its mask that x 107, each warp its noise's + 127.
  The same stack gives another world at another seed. The square is 2 x (World Size + Edge Size) of the maps (21000 m on a vanilla-size world, BC10's for presets).
- **Where it goes**: BC10's V3 base height = stack(ApplyHeightmap) - 0.15 + Lerp(1, -1, Sea Level Adjustment), then the edge drop-off and the centre clamp.
    - With a heightmap: laid over ApplyHeightmap (Blend / Add / Mask). Override All on: the heights are that base x 200 (+ Mountain / Mistlands Noise); off: the
      GetBaseHeight hook, the game's biome terrain over it.
    - **Without heightmap.png** (a preset): the noise IS the world. Override All does not apply (BC10 needs a heightmap for it), so the GetBaseHeight hook answers BC10's
      V3 everywhere and the game makes its own biome terrain, rivers and biomes (GetBiome reads that base height) over the noise. Labels are the game's; BetterMountains,
      the polar removal, the terrain delta and EWD work on top as on any world; High Terrain's Auto stays off (it goes by a heightmap's amount, as in BC10). A roughmap.png
      is mixed in over the whole world.
- **Presets**: Better Continents' Continents, Pangaea, Swirls and Vanillaish are folders in the Studio (`Studio/presets/<Name>`: noisestack.json, heightmap.cfg with
  Sea Level Adjustment 0.52, Heightmap Override All false, Mountains Allowed At Center false, Map Edge Drop-off true). In game: `bw_import presets`, `bw_import <n>`
  (main menu, single player, host; typed on a client of any server it is sent to that server, which runs it for an admin); a NEW world takes it. The import puts aside as `<name>.bak` the templates' earlier `heightmap.png`, `heightmap-fine.png`,
  `biomemap.png`, `biomemap_names.json` and the other design maps it does not bring (its report names each), so the noise is not laid over an old heightmap.
- **Console**: `bw_noise info [full]` (the layers, the seed, the ranges, the notes), `bw_noise reload` (design mode: read the file again and regenerate). Editing is the
  file or the Studio's noise card; there are no live `hl` edits. The log line at load: `[BetterLands] noise stack (noisestack.json): 3 layers ...; seed ..., over 21000 m`.

### Big maps and the [Maps] settings

`heightmap.png` and `biomemap.png` (and `heightmap-fine.png`, `forestmap.png`, `heatmap.png`, `locationmap.png`) can be up to **16384 px** across. A map of more than 8192 px
is held in memory as **compressed tiles** of 128 x 128 pixels, decoded on first read; the values read are **identical** to a flat map's. A 16251 px 16-bit heightmap is
about 528 MB flat and about 60 MB as tiles (measured offline: heights load in 2.9 s and biomes in 1.8 s, peak 377 MB). The settings are per machine, never synced, in
`BepInEx/config/com.wubarrk.betterworlds.cfg` section `[Maps]`:

- `Max Map Size` 16384 (`4096`, `8192` or `16384`): the largest picture this machine reads. A bigger one is refused before it is read:
  `<name>: it is <w> x <h> px, and the largest map this machine reads is <n> x <n> ([Maps] Max Map Size; it can be raised to 16384). Scale it down.` The world is made without that map.
- `Compact Maps` `Auto` (default), `On`, `Off`: Auto tiles a map over 8192 px and holds a smaller one flat; On tiles every map; Off tiles none and refuses a picture over 8192 px.
- `Map Memory` 512 (64 to 65536 MB): what the decoded tiles of every tiled map may take together; the least recently used are dropped and decoded again. 512 holds every tile
  of an 8192 px map. A 16384 px map decodes to more (a heightmap's tiles are 537 MB), and a server short of memory can use less. Applies at once; the other two apply to the next map read.

Rules and limits:

- **A tiled map must be square.** With Compact Maps Off, or a map over Max Map Size, the new map is refused and the previous one is kept.
- An Adam7 **interlaced** picture cannot be streamed: it is rebuilt whole up to 400 MB and refused above that with the advice to save it without interlacing. A `tRNS`
  colour key is not applied.
- The in-game biome brush is **off** on a tiled `biomemap.png` (`... held as compressed tiles ... edit it in the web studio`). Edit big maps in the Studio.
- The design-mode upload check and the Studio's size checks look at the header only for `heightmap.png` and `biomemap.png` (up to 16384 px, no 400 MiB ceiling).
  A remote admin's in-game upload is capped at **64 MiB per file**, so a 16k map normally arrives by a folder import or through the Studio / launcher.
- `bw_maps` prints the map features of the loaded world.
- Not yet tested in game: every tiled-map path, including the 16384 px Better Continents export (`better-continents.md`).

### Fine heights (heightmap-fine.png)

A 16-bit heightmap has a step of `200 x Amount / 65535` m (1.5 cm at Amount 5, 4.4 cm at 14.3). `heightmap-fine.png` beside `heightmap.png` (same size, **8-bit grey**)
adds a signed offset in 1/256 of that step (`N = 256 c + f`, `v = N / 16776960`), which with 4 fine bits is 2.7 mm. One PNG text chunk `BetterContinents` = `Fine Format = 1;
Fine Bits = 4; Heightmap CRC-32 = XXXXXXXX` ties it to **one** `heightmap.png` by the CRC-32 of the whole file. A mismatch logs a warning and the fine file is not
used; no record means it is trusted; a file of all zero bytes does nothing. A world without a fine file reads exactly as before. BetterLands reads it (a log line says what it
gives or why it is not used). Never treat a `*-fine.png` as a heightmap: the game's project import (F7, `bw_import`) takes `heightmap-fine.png` only beside its heightmap (`ProjectImporter.cs:472`), and
the web Studio never reads or writes it (its file import skips any `*-fine.png`). The launcher removes a stale
fine file when you install a new `heightmap.png` without one (backed up, with a warning).

### forestmap.png and the Forest keys

`forestmap.png` (16-bit grey, square) and any Forest key patch `WorldGenerator.GetForestFactor` on every machine that has the files (a client uses the server's copies).
Result: `Clamp(Lerp(vanilla, map by Forestmap Multiply / Add) + amount offset, 0.145071, 1.850145)` with Better Continents 10's exact formulas, where the amount offset is
`Lerp(1, -1, Forest Amount)`. `Forest Factor Overrides All Trees = true` makes the 13 tree prefabs follow the forest factor in every biome (host only). A world with no Forest
key and no forest map runs the game's own forest. Out-of-range values are clamped with a warning (`Forest: <key> = <v> is outside <min> to <max>; <c> is used.`). A forest map change
rebuilds neither biomes nor terrain in design mode.

### heatmap.png, coldmap.png and lavamap.png

All three are square pictures over the maps' square (row 0 north), **any PNG**: 8/16-bit grey as it is, colour, palette and alpha pictures read by their BT.709 brightness (Better Continents 10 parity;
before 0.11.2 the game already read a colour heat map by brightness, but the project import skipped it and a design-mode upload refused it: `heatmap.png` only accepted grey). Value 0..1, white = 1. Registered synced worldgen maps (frozen with the world, adopted by NEW worlds
from the templates); the Oceans module reads them (`oceans-weather.md`).

- `heatmap.png` (VALtima writes 65535 on lava and 0 elsewhere) times `Heatmap Scale` (default 10; the game takes any value from 0 to 1,000,000 as it is, see the key table) is the heat: the game's `IsAshlands` is `heat > 0` and the Ashlands ocean gradient is
  `heat - 0.00001`. With a heat map **the game's own burning Ashlands sea is gone and only the map's heat counts**. Scale 0 = no heat map.
- `coldmap.png` (0.11.2) times `Coldmap Scale` (default 10, 0 to 100) is the cold: the game's `IsDeepnorth` is `cold > 0` (Deep North weather at sea, snow on cultivated ground, the frozen
  rivers, BetterOceans' pack ice and hypothermia). Scale 0 = no cold map. The calm Deep North sea does **not** move with it (the water shader draws the game's own ring).
- `lavamap.png` (0.11.2, BC10's "Lavamap File"): where the Ashlands ground is lava. It **replaces** the game's lava pattern wherever the ground is Ashlands (the alpha of the Ashlands ground mask
  is the map's value, so black = no lava even where the game would put some); heights are not changed; no cfg key. **No opinion (BetterWorlds' own addition):** in a picture WITH an alpha channel
  (grey + alpha, RGBA, or a palette with transparency) a pixel whose alpha is below 8 keeps the game's own lava there (the nearest pixel decides); every other pixel, and every pixel of a picture
  without alpha, replaces it with its brightness (BC10). So paint lava (or opaque black for "no lava") only where you want it and leave the rest transparent. Lava burns only where `IsAshlands`
  is true, so put heat under it. Only worlds created by 0.11.2 or later (`maps_worldgen.json` `LavaMap`); an older world ignores the file and says so.
- **Hazards follow the painted biome map** (0.11.2, worlds created by 0.11.2 or later: `HazardsFollowBiomeMap`): with no heat map (or scale 0), `IsAshlands` is true where `biomemap.png` paints
  AshLands (or a biome Expand World Data gives lava) and false where it paints anything else; black keeps the game's answer. The same for `IsDeepnorth` with DeepNorth when there is no cold map.
  The boiling-water gradient stays the game's (BC10 parity). The map is read directly, never through `GetBiome` (which asks `IsAshlands`: re-entry would overflow the stack).
- A map in the templates but not in an existing world's folder is not used (only a new world adopts the templates); the log says so in plain words at world load.

### High Terrain

Better Continents 10's six groups of patches for ground far above the vanilla maximum (what counts as inside a dungeon, random events, ground rays, AI navigation tiles, altitude limits
of plants, creatures, locations and grass, the Valkyrie). `High Terrain = Auto` (default) turns them on for a world whose heightmap is read at `Heightmap Amount` above 5, `On` for every
shaped world, `Off` for none. They are applied per world and removed at world end. On a world that applies the Better Continents terrain keys, the bound on how high
the land can be is BC10's: `Amount * Blend + max(0, Add) - 0.15 + sea`; Override All off doubles what is over 80 m (the Mountain biome), and Heightmap Alpha adds the game's own base height. Amount 5 reaches game Y 970 (940 m over the water); 14.3 reaches Y 2830. An object counts as a dungeon
interior only if it is above 2500 m **and** more than 3000 m above its zone's ground, so High Terrain peaks are not dungeons.

> **Not yet tested in game:** everything in "Big maps", "Fine heights", "forestmap.png", "heatmap.png" and "High Terrain" (the maths is proven offline, bit-identical against the old readers on real maps; the real Harmony patches of
> High Terrain and the forest factor are untested), and the colour-heightmap luminance rule on a real world. Tell the user to look for the Lands load line and the `[Maps]` notes in the log.

### biomemap.png

8-bit RGB is what the game writes. RGB, RGBA, grey and palette images are read; each pixel becomes an RGB triple. Lookup is the nearest pixel, no blending.
Classification of a pixel `(r, g, b)`:

1. `r < 8 && g < 8 && b < 8` is **no opinion**: the game's own biome (and the elevation rules) stay in charge there. A sparse map is valid.
2. An exact base or alt colour maps to that biome (an alt colour maps to its parent base biome **and plants that alt biome**, see `alt-biomes.md`).
3. Otherwise an alt colour within 20 RGB units, if at least as close as the nearest base colour, maps to its parent (and plants the alt).
4. Otherwise the nearest of the nine base colours (squared RGB distance).

Base colours (the biome brush buttons; R,G,B and hex):

- Meadows `0,255,0` `#00FF00`; BlackForest `0,127,0` `#007F00`; Swamp `127,127,0` `#7F7F00`; Mountain `255,255,255` `#FFFFFF`; Plains `255,255,0` `#FFFF00`.
- Mistlands `127,127,127` `#7F7F7F`; AshLands `255,0,0` `#FF0000`; DeepNorth `0,255,255` `#00FFFF`; Ocean `0,0,255` `#0000FF`.
- none / **Erase**: `0,0,0` `#000000`.

The 32 Better Continents alt-biome colours (for example Dark Meadows `#2D4613`, Troll BlackForest `#2C7B76`) are **alt-biome colours**: the pixel's base biome is the alt's
parent **and the alt biome is planted there**. The four multi-biome alts (Mushroom `#FF969C`, Lantern `#F2A300`, Menhir `#DDA776` read as Meadows; Bones `#F8E1B6` as Swamp) cannot
say which base biome they sit on, so they use their first parent here and need `altbiomemap.png` to go elsewhere. The full rules, files and the engine are in `alt-biomes.md`.
The old statement "alt colours are read as their base biome only" is no longer true. Kill switch: `[AltBiomes] Enabled = false` (then they are ignored and the game places its own).

Rules:

- A painted pixel beats the natural biome, the elevation-derived biome and a mountain range's Mountain biome. A biome never changes a height; it changes vegetation,
  spawns, locations, weather, music and ground texture. Anti-aliased edges snap to the nearest base colour. (Exception: an Expand World Data biome on a world created by 0.11.2 or
  later brings its own heights, below.)
- Where no pixel has an opinion and the ground was moved (imported heightmap, non-identity profile, edit layer), the biome follows the final height:
  Ocean at game Y <= 4 m, Mountain at game Y >= 80 m (always with an imported heightmap; for lowland biomes otherwise), otherwise the natural biome.
  Sea floor lifted out of the water becomes Meadows (BlackForest beyond `5000 m * LayoutRatio` from the centre: 5000 m in a vanilla-sized world). AshLands and DeepNorth keep their natural biome.

### Expand World Data biomes (biomemap_names.json)

With Expand World Data (EWD) installed, `biomemap.png` can paint EWD's own biomes (0.11.2). EWD numbers its biomes in the order of its `expand_biomes*.yaml`, so they are stored by
**name**: `biomemap_names.json` beside the map lists one exact colour per biome,
`{ "version": 1, "biomes": [ { "rgb": [r, g, b], "name": "<EWD biome name, as its yaml 'biome'>" } ] }`. The Studio picks the colours (the in-game brush adds entries itself).

- A listed colour is matched **exactly** (checked before the base colours; no tolerance); a colour that is near black (every channel under 8), one of the nine base colours or one of the 32 alt colours is
  left out with a warning, as are duplicates and entries without a name. A vanilla name in the legend is not used (the base colours paint those).
- In game the name is turned into EWD's bit at run time (`BiomeManager.TryGetBiome`, by reflection; the type is `ExpandWorldData.Biome.BiomeManager` from EWD 1.79 and `ExpandWorldData.BiomeManager` before, 0.11.5 tries both), again whenever EWD rebuilds its names (world start, an automatic regenerate, the
  names a client receives). A name EWD does not know reads as **no opinion** (like black), with one warning; without EWD installed every listed colour does, with one warning naming the file.
- **Black is "Game decides (EWD)"**: EWD's own placement rules pick the biome there (BetterWorlds' biome patch runs after EWD's).
- **Joining:** only a client of somebody else's server **without** Expand World Data is refused (even with `[Multiplayer] RequireMatchingClients` off), with the names (`BetterWorlds: the world file 'biomemap_names.json' from the server could
  not be loaded on your machine: this world's biome map uses Expand World Data biomes (<names>) and Expand World Data is not installed on your machine. Install the same Expand World Data as the
  server. ...`). A client with EWD has the server's `expand_biomes*.yaml` (EWD syncs them), so a name it does not know the server does not know either: it warns and reads no opinion, as the host does.
- **Heights:** EWD's altitude modifiers apply to whatever biome reaches `GetBiomeHeight` (its postfix runs after BetterLands' and BetterMountains' height postfixes, before the delta layer
  and the polar removal). On a world created by 0.11.2 or later (`EwdBiomeHeights`) a painted EWD biome is that biome for the height call too, and at the corners of terrain tiles, so its
  terrain base and altitude modifiers blend across the tile as in EWD's own worlds. On an older world it is a label only (heights from the natural biome, as before).
- Alt biomes stay on the nine base biomes: an EWD pixel plants no alt biome.
- **`wastes`** (The Wastes, MonkeyMagicMan's mod) has a fixed colour, (217, 153, 64), in the Studio and the in-game brush (EWD's own map colour for it), so every world's legend agrees. With the
  BiomeUpgrade mod installed, the biomes of `[BiomeUpgrade] GatedBiomes` (default `wastes`) take effect from the painted map only where BiomeUpgrade says the ground is not legacy (see `docs/BIOMEUPGRADE.md`
  in the repository). A biome that resolved and then disappears from EWD after a reload is a log ERROR naming it (0.11.5).
- The F7 biome brush lists EWD's biomes (from EWD at run time) and **Game decides (EWD)** (black); painting one writes `biomemap_names.json` beside `biomemap.png` in design mode.

### terrain_delta.png

The world-level edit layer, written by the world terrain brush and the Studio's delta brush.

- Format: PNG, **16-bit greyscale** (colour type 0, depth 16), big-endian samples. Size: 2 .. 8192 px per side (width and height may differ); the game writes 4096 x 4096 on a vanilla-sized square (21000 m) and 8192 x 8192 on any bigger world (about 4 m a pixel on a 32.7 km square, 24.5 m on a 100 km world); an existing layer keeps its size.
- Placement: the shared square above, same `heightmap.cfg`; row 0 = north.
- Value: `deltaMetres = (sample - 32768) * 0.01`; 32768 = no change; 0 = -327.68 m; 65535 = +327.67 m; resolution 1 cm.
- Sampling: bilinear between pixel centres; zero outside the square and in untouched tiles.
- Applied: added to the **final** height (after the profile, the imported map and the mountains, before the Oceans polar step), on procedural and imported terrain
  alike. The biome follows the final height by the elevation rules above.

Do not hand-write 8-bit or colour files: an 8-bit grey 128 reads as 128 * 257 = 32896, which is +1.28 m, and zero change cannot be represented.
The reader uses the first channel only. An all-zero layer counts as no layer. In memory the layer is 64 x 64 pixel tiles; untouched tiles cost nothing.

### Ground: biome precision, terrain, paint and moss maps

Better Continents 10's ground features (0.11.2). **Only worlds created by 0.11.2 or later**: the maps need `BcMaps`, the precision needs `BiomePrecision` in `maps_worldgen.json`
(an upgrade from Better Continents gets both). An older world ignores the files and the key and says so (`... NOT USED: this world was made before BetterWorlds 0.11.2 ...`). All four go to
clients and are frozen with the world (the terrain is built on every machine); a client that cannot read one is refused with the file's name, like the other maps. Each map is used only when
its file is there. Placement is the shared square above (row 0 north), bilinear between pixel centres, nearest edge pixel past the square.

- **`paintmap.png` + `paintmap.txt`** (BC10 "Paintmap File"): the ground mask the terrain builder writes for every vertex. This is the shader's paint channels: red = dirt, green = cultivated,
  blue = paved; the alpha is the Ashlands lava and the Mistlands moss. Any colour PNG, read as 8-bit RGBA.
    - The map sets the mask's red, green and blue wherever it covers. It sets the alpha only where the paint's alpha is not 255.
    - Legend: `mask colour: image colour` entries, one per line (or joined with `|`). Colours are hex (`FF00FF`, `#RRGGBBAA`) or 3-4 numbers. The first entry for an image colour wins, and any
      colour the legend does not list is used as it is. No legend means every pixel is its own mask colour. A number over 255 loses the whole legend (BC10).
    - Roads, the bake layer and lake beds still paint over it.
    - On the Ashlands the lava map's alpha wins (`lavamap.png`, where it has an opinion), as in BC10: the paint first, then the lava.
- **`mossmap.png`** (BC10 "Mossmap File"): grey, or any PNG read by brightness. It is the mask alpha (the moss) wherever the ground is Mistlands; white = moss. It changes nothing elsewhere.
- **`terrainmap.png` + `terrainmap.txt`** (BC10 "Terrainmap File"): the ground textures, apart from the biomes. A vertex takes the colour the map gives its place (`Heightmap.GetBiomeColor`, the
  four texture weights) and keeps the biomes' colour where the map has none.
    - Legend: `ground: image colour` entries. A ground is one of these:
      - a name, in any case: meadows / ocean `0,0,0,0`, blackforest `0,0,255,0`, swamp `255,0,0,0`, mountain / deepnorth `0,255,0,0`, plains `0,0,0,255`, mistlands `0,0,255,255`, ashlands `255,0,0,255`;
      - `Default`: no override;
      - a colour;
      - with Expand World Data, an EWD biome name: its ground colour, looked up again whenever EWD's names change. An unknown name, or no EWD, is no override, with one warning.
    - No legend, or an empty one, uses the built-in legend: `Default: 000000|Meadows: 00FF00|BlackForest: 007F00|Swamp: 7F7F00|Mountain: FFFFFF|Plains: FFFF00|Mistlands: 7F7F7F|AshLands: FF0000|DeepNorth: 00FFFF|Ocean: 0000FF`.
      So black is no override, and the biome map's colours give each biome's own ground.
    - A colour the legend does not list is used as it is.
    - Where any of the four pixels of a sample is no override, the vertex keeps the biomes' colour. Paint a margin of at least one pixel.
    - The map is read at `zone position + ix * 64 - 32`, BC10's reading, which lands up to about 6 m nearer a zone's edge than the vertex, so a BC10 map lands where it did there.
    - It wins over Expand World Data's territory colours.
- **`Biome precision`** key of `heightmap.cfg` (a whole number 0 to 31; missing or 0 = off; more than 31 is capped with a note). The game decides the biome inside a 64 m terrain zone from its
  four corners, so painted borders show as 64 m steps in the ground textures, grass, vegetation and spawn points. With precision N, each zone samples the biome on (N + 1) x (N + 1) cells (5:
  6 x 6 cells of 10.7 m; 31: 32 x 32 cells of 2 m), and the game's corner rule applies inside the cell that holds a point.
    - It changes `Heightmap.GetBiome`, `HaveBiome` (only ever widens) and the vertex colours. It never changes heights, the four corner regions, or what other mods read.
    - The grid's outer corners are the build's own corner regions, so a 1-cell grid is exactly the game, and BetterLands' natural label at tile corners never shows.
    - An alt-biome repaint (`AltBiomeLive`) re-reads a tile's grid.
    - Cost: (N + 2)^2 - 4 `GetBiome` calls per terrain zone build, on the builder thread (1085 at 31). `bw_ground_bench [zones per side] [x z]` times it against a whole build on the zones round a point.
- **Status:** one log line per map and one for the precision at world load (`[Maps] World '<name>': paintmap.png 4097 x 4097, flat, ...`). The same lines appear on the F7 Utilities tab
  (with the maps) and from `bw_ground`. A map that cannot be read is `UNREADABLE` (the game's own ground applies) and is listed with the failed maps.
- **Design mode:** with worldgen inputs unlocked, a change to any of these files, their legends or `heightmap.cfg` (Biome precision) reloads them and rebuilds the loaded terrain. A locked world
  logs once and keeps what it had.

> **Not yet tested in game:** the paint, moss and terrain maps and biome precision (offline tests in the Director harness, `B0112Sim.cs`).

### How to produce each file correctly

- `heightmap.png` + `heightmap.cfg`: Studio **Export Game Files**; Playbook 1; or `gdal_translate -ot UInt16 -of PNG` then convert. Check the PNG header and the log line
  `heightmap: WxH 16-bit [heightmap.cfg: ...]` (Verification).
- `biomemap.png`: Studio export (alt colours are written as painted, see `alt-biomes.md`); the in-game biome brush; Playbook 3.
  Check the header, and `magick biomemap.png -unique-colors txt:-` lists the colours.
- `terrain_delta.png`: the in-game world terrain brush (H) or the Studio **Δ Brush**; by hand only as 16-bit grey. Check the header.
- `lands.json`, `mountains.json`, `lakes.json`, `rivers.json`: F7 Studio, Studio, or by hand. Check with `mountain_cli.py validate`, `lake_cli.py info`, `river_cli.py validate` and the log lines in "Verification".

To write a PNG from your own arrays without extra libraries, this function covers all three rasters (tested offline; one bytes object per row):

```python
import struct, zlib

def write_png(path, w, h, rows, depth, ctype):
    """16-bit grey (heightmap, delta): depth 16, ctype 0, rows of big-endian '>H' samples.
       8-bit RGB (biomemap): depth 8, ctype 2, rows of R,G,B bytes."""
    def chunk(t, b): return struct.pack(">I", len(b)) + t + b + struct.pack(">I", zlib.crc32(t + b) & 0xffffffff)
    raw = b"".join(b"\x00" + r for r in rows)
    open(path, "wb").write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, depth, ctype, 0, 0, 0))
                           + chunk(b"IDAT", zlib.compress(raw, 6)) + chunk(b"IEND", b""))

# heights: samples[y][x] are ints 0..65535, row 0 = north
# write_png("heightmap.png", W, H, [struct.pack(">%dH" % W, *line) for line in samples], 16, 0)
# delta: the sample for "no change" is 32768
```

## Export bundles

The Studio (`tools/index.html`, **Project & Import / Export** > **Export Game Files**) produces:

- **Export ALL game files (.zip)**, `betterworlds_game_files_<seed>.zip`: the module JSON files (including `mountains.json`, `lakes.json`, `rivers.json`, `roads.json`, `altbiomes.json`, `world_layers.json`),
  then `heightmap.png`, `heightmap.cfg` and `biomemap.png` (unless **Skip heightmap.png / heightmap.cfg / biomemap.png** is ticked), then `terrain_delta.png`
  if the project has a delta layer. Extract into `BepInEx/config/BetterWorlds/` (templates; new worlds copy them). `world_layers.json` is per world: the game
  does not read it from the template folder.
- **Config bundle**, `betterworlds_config_<seed>.json`: `{ "version": "0.11.2", "files": { "<canonical name>": <json> } }`. Maps travel separately. The F7
  Studio imports it in **Utilities & Layers** section 4; the Live Bridge `/api/sync_all` takes the same shape (lands, mountains and lakes JSON only). The hub's bundle also holds `world.json`; `sync_all` refuses that file (`world_size_fixed`).
- The launcher (`tools/betterworlds.py --install SRC --target <id> [--world <key>]`) takes a zip, a `bundle.json` or a folder, writes only the files it is
  given into the templates (or the world folder with `--world`) and never deletes others (`launcher-and-cli.md`).

The Studio exports game Y (adds 30). A project without an imported or sculpted raster exports the Studio's own preview terrain as `heightmap.png`; tick the skip
box if you only want the module JSON. The Studio keeps rasters at most 1024 px on a side, so a larger map (for example a 4096 px DEM) is area-averaged: write
`heightmap.png` yourself and do not round-trip it through the Studio.

## mountains.json

Root: `{ "ranges": [ ... ] }`. The unwrapped form is not read. Heights are **game Y**.

| Key | Type, unit | Default | Clamp on load | Meaning |
|:--|:--|:--|:--|:--|
| `name` | string | `New Mountain Range` | empty becomes `Mountain Range`; cut to 120 chars |  |
| `enabled` | bool | true |  | false = ignored |
| `width` | float, m | 500 | 20 .. 5000 | Corridor width; effective half width = max(width / 2, 10) |
| `maxHeight` | float, m, game Y | 280 | 50 .. 600 | Default peak for new nodes; fallback for a node without a valid height |
| `sharpness` | float | 1.2 | 0.5 .. 3.0 | Falloff exponent |
| `jaggedness` | float | 0.2 | 0 .. 1.0 | Crag noise amplitude |
| `nodes` | array | [] | at most 256 per range | `{ "x", "z", "height" }` |
| `nodes[].x`, `.z` | float, m |  | non-finite: node dropped; farther than the world's total radius (`WorldRadius + EdgeSize`, 10500 m in a vanilla world) from the origin: moved onto that circle |  |
| `nodes[].height` | float, m, game Y | `maxHeight` | 50 .. 600 | Peak at this node |

At most 64 ranges (the rest are cut). Node positions are limited by the loaded world's total radius; while no world is loaded (the main menu, where a template is edited) the limit is 102000 m, the largest total radius a `world.json` allows. A range with no valid node is dropped. A range with fewer than 2 nodes loads but does nothing; segments shorter than
1 m are skipped. The F7 Studio sliders are narrower than the file limits (corridor 100 .. 2000 m, sharpness 0.6 .. 2.5, jaggedness 0 .. 0.5).

```json
{
  "ranges": [
    { "name": "Spine of Ymir", "enabled": true, "width": 800, "maxHeight": 520, "sharpness": 1.75, "jaggedness": 0.3,
      "nodes": [ { "x": -4000, "z": -2000, "height": 400 }, { "x": -1500, "z": 500, "height": 560 }, { "x": 1200, "z": 2400, "height": 520 } ] }
  ]
}
```

**0.12.0 Alpine geomorphology (`MountainSet.cs`, mirrored bit-for-bit in `tools/world_backdrop.js`).** For a point `P` and each spine segment `a -> b`:
`t` is `P` projected onto the segment (`0..1`), `dist` is the distance to the spine, `half` is `width / 2` (only points with `dist < half` are affected; Harmony Priority **400**, running before `LakeBasinSet` at 325 and `RiverCarve` at 320):

- **Domain-warped spine & pass modulation:** multi-frequency transverse warp bends the crest naturally while passes/cols dip smoothly between nodes (with tapered foothill ends).
- **5-octave ridged multifractal synthesis:** layers 5 octaves of ridged fBm (`1 - |noise|`), lateral buttress spurs, glacial gullies/cirques, talus aprons, and rock benches driven by `sharpness` (arête crispness, sweet spot `1.35–1.60`) and `jaggedness` (rock cragginess, sweet spot `0.55–0.75`).
- **True ceiling:** ground below the ridge profile is raised toward it and ground above the ridge ceiling is brought down to it; at the corridor edge the blend reaches 0 with no step. Recommended peak altitudes are `240–305 m` game Y over `950–1250 m` width (avoid `>450 m` over narrow corridors, which stretches terrain textures into smooth walls).

**Biome and snow.** Inside a corridor the biome follows the final height: Mountain where it is >= 80 m game Y (the Mountain biome carries snow and mountain
vegetation and spawns), and land (Meadows, BlackForest beyond `5000 m * LayoutRatio` from the centre) instead of Ocean where a ridge lifts the sea floor above 4 m. A painted
`biomemap.png` pixel wins. AshLands and DeepNorth are left alone.

**Live editing.** In the F7 Studio **Mountains** tab you edit a working copy. With design mode on and host/admin rights, a change is applied 0.6 s after the working
copy stops changing (mouse button up): `mountains.json` is written and the changed ranges' area (nodes' bounding box plus width) is announced, so the Director
rebuilds and regenerates only that area. Without design mode press **Apply to this world now** after unlocking live edits. The load summary adds `, N node(s) moved inside the world radius (<R> m)` when nodes were moved. A malformed `mountains.json` gives a world
with **no** ranges at load (it never silently reshapes); a live reload keeps the last good ranges.

## Lakes, rivers and streams

Moved to `water.md`: `lakes.json` (real-water lakes at any height, `Box`, `Cut`, `LakeBodies`, `DepthScale`, bed clearing, automatic streams, excavation, drain and cut),
`rivers.json`, the `bw_water` command and the Lakes and Rivers pages. In short: a lake is now real vanilla water in the basin the ground makes (boats float, you swim, the
minimap shows it); `LakeBodies = "disc"` restores the older flat round mesh. The F7 **Lakes** tab still has **Excavate bowl & rim**. A lake needs a basin, so on flat ground press
**Fit to the natural basin** or excavate.

## In-game brushes

All three brushes are enabled with a toggle in **Lands & Heights**, use the crosshair ray (terrain, static-solid and default layers), and act while their hold key is
held. With the F7 Studio open the cursor is free: **hold Left Alt (`[Studio] AimKey`) to aim** (look, move and attack work again). There is no other modifier key. A brush
does nothing while a text field has focus or the chat, console, menu or inventory is open. Enabling one brush switches the others off.

| | Local sculptor (section 5) | World terrain brush (section 6) | Biome brush (section 7) |
|:--|:--|:--|:--|
| Hold key (config key) | **U** (`LocalSculptKey`) | **H** (`WorldTerrainBrushKey`) | **O** (`BiomeBrushKey`) |
| Edits | the zone's terrain compiler (like a hoe) | `terrain_delta.png` | `biomemap.png` |
| Needs | host/admin; works with design mode off | design mode, host/admin | design mode, host/admin |
| Modes | Raise, Lower, Level, Smooth | Raise, Lower, **Flatten**, Smooth | biome buttons; **Erase** |
| Radius (default) | 4 .. 64 m (16) | 8 .. 150 m (40) | 12 .. 400 m (60) |
| Strength (default) | 0.5 .. 20 m/s (4) | 0.5 .. 30 m/s (6) | none |
| Target height | Level: 0 .. 300 m game Y (35); **Use aimed height** | Flatten: 0 .. 300 m game Y (35); **Use aimed height** | |
| Aim distance, step | 300 m, every 0.1 s | 500 m, every 0.15 s | 500 m, every 0.1 s |
| One-step button | **Sculpt one step at the aimed point** (0.5 s) | **Apply one step at the aimed point** (0.5 s) | **Paint once at the aimed point** |

The config keys are in `com.wubarrk.betterworlds.lands.cfg`, section `[Studio]` (the same file also holds `[Worlds] ParallelBiomeGridLoad`, below).
**Radius on a big world:** a stroke edits at least 1.5 pixels of its raster, so the smallest effective radius grows with the world: 37 m for the world brush and 49 m for the biome brush on a 100 km world. The tab says
`One pixel of terrain_delta.png is 24.5 m on this world, so a stroke edits a radius of at least 37 m.` (and the same for `biomemap.png`), and the in-game ring shows the real radius. The local sculptor is not limited by a raster. Set a key to `None` to switch its hold-key off (the one-step buttons still work).
Free letters that clash with nothing in Valheim: H, I, O, P, U, Y; a clash is warned about in the log and in the tab.

**Maths.** Falloff `0.5 * (1 + cos(pi * distance / radius))`. Raise and Lower add or subtract `strength * falloff * dt` metres; Level and Smooth move the point toward the
target (or the average of its 8 neighbours) by the fraction `falloff * 0.15 * strength * dt` of the gap. Weak world-brush strokes still accumulate (stochastic rounding to 1 cm).

**Limits.**

- Local sculptor: vanilla hoe-style edits are clamped to +/-8 m around the generated ground. BetterWorlds stores the excess in a side table in the same ZDO
  (`BW_TCX`), so a crater deeper than 8 m survives the next hoe stroke; players without BetterWorlds see only the +/-8 m part. Edits are pushed to the network about
  every 0.6 s and when the stroke ends, and are not part of the world's generated terrain.
- World brush: the layer holds +/-327.67 m at 1 cm. A new layer is 4096 x 4096 over a vanilla-sized square (21000 m: 5.13 m per pixel) and 8192 x 8192 on any bigger world (24.5 m per pixel
  in a 100000 m world with the default edge), so a tiny brush does little, and a brush smaller than a pixel does nothing visible on a big world. Only the edited 64 x 64 pixel tiles cost memory.
  `heightmap.png` is never changed by brushing.
- Biome brush: a world without a biome map gets a **blank** one on the first stroke (every pixel black = no opinion; `round(side / 9) + 1` px, clamped 256 .. 6144:
  2334 x 2334 for 21000 m, 9 m a pixel up to a 55 km square, 33 m a pixel on a 100 km world; a map somebody made at up to 8192 px is edited at its own size). Creating it changes nothing; only painted pixels count.
  The brush has the 32 alt-biome swatches as well (rules in `alt-biomes.md`), and it **refuses a tiled biome map** (over 8192 px): edit that in the Studio.

**Write timing.** The ground under the cursor changes at once (touched zones are rebuilt twice a second; the preview is skipped above 400 zones in one step). When the
stroke has ended and 0.8 s have passed with no new edit, the PNG is encoded on a background thread, written through the world's file store (which pushes it to clients)
and the edit is announced to design mode with the accumulated area. A refused write is retried every 6 s; pending edits are flushed when the world unloads.

**Undo.** No brush has an in-game undo. Reverse a world-brush edit with the opposite mode (or Flatten/Smooth), or delete the world's `terrain_delta.png` and resume
design. Reverse a biome stroke with **Erase** (paints black). The Studio's **Δ Brush** has Ctrl+Z (one stroke = one step). Local sculpt edits can only be reversed
with a hoe or another sculpt; layers have **Unbake** (next section).

**What triggers zone regeneration.** Only edits that go through design mode, on the machine that runs the world:

| Edit | Announced area | Zone regeneration |
|:--|:--|:--|
| World terrain brush, biome brush stroke | bounding box of the stroke | yes, if at most 400 zones |
| Mountains edit | nodes' bounding box plus width of the changed ranges | yes, if at most 400 zones |
| Lake edit (position, radius, level, bed depth, dug flag, lakes on/off) | out to 1.35 x radius + 16 m, old and new place | yes; held until the new bowl is dug |
| Profile sliders, new `heightmap.png`/`heightmap.cfg` | whole world | no: the terrain is rebuilt, then the editor is asked |
| Local sculptor, layer bake/unbake | none | no |

A design-mode regeneration moves a placed location that no longer fits the new ground to the nearest valid spot in its zone; a zone with player builds, or whose
location has no valid spot, is left alone and reported.

## Layers (bake, unbake, Forget)

Layers are shape edits drawn in the F7 Studio **Utilities & Layers** tab: a polygon of world positions plus an action. Here **bake** means writing the shape into the
persistent terrain-compiler data of the world's zones, like hoe work. It does not touch `heightmap.png` or `terrain_delta.png`. Host or single player, world loaded.

Fill modes (layer `Type`):

- **Elevation** (`ShapeElevation`, 0): levels the shape to **Target Height** (0 .. 180 m game Y) with a **Feather Skirt** (0 .. 24 m, outside the shape) and strength 10 .. 100 %.
- **Ground paint** (`SplatmapPaint`, 1): **Cobblestone**, **Dirt Trail**, **Cultivated** or **Natural Reset**.
- **Clear foliage** (`FoliageClearing`, 2): removes loaded trees, bushes, logs and rocks; cannot be undone.
- **Town pad** (`BakedTown`, 3): clears foliage, levels, paves. **Cleared field** (`TerritoryZone`, 5): clears foliage and cultivates the ground.
- `WaterVolume` (4) has no button: it levels 4 m below the target and paints dirt.

Steps: build a polygon (**Add Player Position**, **Add Point at Crosshair (aim with Left Alt)**, **Close Loop**, at least 3 points), choose a mode, type a **Layer Name**
(48 characters), press **Execute Fill & Add Layer** (created and baked at once). Section **3. Bake / Unbake (layers of THIS world)** lists the layers with `^`/`v`
(order), an enable checkbox (ticking bakes, unticking unbakes), a status (`[DRAFT]`, `[BAKED a/b zones]`, `[UNBAKING a/b zones]`) and the buttons below.

- **Bake** (draft layer): writes the shape into the loaded zones; zones not loaded are written when they load.
- **Unbake** (baked layer): restores **exactly what the layer changed**, vertex by vertex, from the recorded undo data (`layer_<id>.undo`). A vertex edited again after
  the bake (hoe, another layer, a lake, a route) is kept and counted as a conflict. Removed vegetation never comes back.
- **Forget** (baked layer): removes the layer entry and its undo data and **keeps the terrain edits** in the world. **X** (draft layer) deletes the entry.
- **Bake All Layers**, **Unbake All (restore what layers changed)** and **Save** do what they say.

A foliage-only layer shows "(permanent)" instead of Unbake. Result lines: `Baked '<name>' into 3/3 zone(s); N vertices recorded for undo.` and
`Unbaked '<name>': restored N vertices in M zone(s), kept K vertices that were edited after the bake.` A remote client sees "Read-only: layers belong to the host's world.
Ask the host to bake or unbake them." The Studio exports `world_layers.json` with `IsBaked: false` (its "baked" only means "shown in the preview"); the game bakes when you
press **Bake**.

> **Note:** the Studio's **Bake delta into heightmap** is a different operation: it adds `terrain_delta.png` into the Studio's heightmap raster (Playbook 4).

## Verification

Commands an agent can run without the game:

```bash
python3 tools/mountain-builder/mountain_cli.py validate --json mountains.json        # prints OK or the problems (exit 1)
python3 tools/lake-designer/lake_cli.py info lakes.json                              # lists lakes; flags a level at or below sea
magick identify -verbose heightmap.png | grep png:IHDR                               # size, bit depth, colour type, interlace
magick biomemap.png -unique-colors txt:-                                             # the colours present
```

`mountain_cli.py sample` is approximate: it models only the raise (a maximum over segments, no crag noise) and never lowers ground above the peak.

The `png:IHDR` lines show `bit_depth` and `color_type`. The game's design-mode upload check (and a sensible target for hand-made files) accepts:

- `heightmap.png`: grey, grey+alpha, RGB or RGBA, 8 or 16 bit (use grey 16); 16384 px per side at most (header and size check; no 400 MiB ceiling).
- `biomemap.png`: RGB 8, RGBA 8, grey 8, palette 1/2/4/8 (use RGB 8); 16384 px at most.
- `terrain_delta.png`: grey 16 only; 2 .. 8192 px. `altbiomemap.png` keeps the 400 MiB ceiling.

In the BepInEx log after a world loads:

- `[BetterLands] World '<name>': profile: ...; heightmap: <w>x<h> 16-bit [heightmap.cfg: World Size 10000 m, ...]; biomemap: <w>x<h>; terrain delta: <w>x<h>, <n> edited tile(s)`:
  what was loaded; the F7 Studio shows it under **4. Imported maps**.
- `[BetterMountains] World '<name>': mountains.json loaded, <n> range(s).`: ranges published.
- `[BetterLakes] World '<name>': <n> lake(s).` (the file was read), `water: <n> lake(s), bodies 'basin', ...` (the water module started) and, in disc mode, `Spawned <n> disc lake(s).`: lakes loaded and created (`water.md`).
- `[BiomeGrid] Biome grid unchanged (...)` or a rebuild summary: the Director rebuilt the biome grid after a design edit.

In game: walk to a known point and compare the height with `Y = 30 + E`; open the minimap for biomes.

## Gotchas

Message or symptom, then cause and fix.

- `[BetterLands] lands.json is not valid (<error>). Using the vanilla (identity) profile.` (or `Keeping the last good profile.`): malformed JSON (no comments or
  trailing commas). Fix the JSON.
- `[BetterLands] heightmap.png could not be decoded: <msg>. Terrain keeps its vanilla heights.`; the same for `biomemap.png` (`Biomes stay vanilla.`) and
  `terrain_delta.png` (`The terrain edits are not applied.`): a bad PNG. `<msg>` is for example `not a PNG (bad signature)`, `unsupported PNG interlace method`,
  `bad bit depth`, `PNG image data is truncated (<a> of <b> bytes)`, `PNG too large (<w>x<h>: decoding would need <n> MB, the limit is 400 MB)`; for the delta also
  `delta layer size <w>x<h> is not supported`. Re-export: 16-bit grey for heightmap and delta (2 .. 8192 px), non-interlaced, under the size limit.
- `[BetterLands] The map covers a radius of <r> m but Valheim's biome grid and zone system stop at <limit> m in this world (its radius + edge, set when it was created: world.json). Ground beyond that radius is treated as
  ocean for biomes, locations and vegetation; only the inner part of the map is usable.`: the `heightmap.cfg` (`World Size + Edge Size`) is larger than the world's total radius. `<limit>` is the world's total radius
  (without the "in this world" part, a figure of 102000 m at the main menu: the largest world). Remake the map for the world's size, or create a larger world.
- `[BetterLands] The maps are placed for a radius of <r> m (heightmap.cfg: World Size <a> m + Edge Size <b> m) but this world's radius is <t> m (<R> m + <E> m): the maps cover only the part of the world inside their square.
  A world's size is fixed when it is created; ...` (an info line): the maps are smaller than the world. Land outside the square is vanilla ground. Remake the maps for the world's size and set `World Size` / `Edge Size`
  in `heightmap.cfg` to match, or remove those two lines so the world's own size is used.
- `[BetterLands] '<name>' changed on disk but this world's terrain is frozen, so it was ignored. ...` (also `[BetterMountains] mountains.json changed on disk ...`):
  a terrain file was edited while the world is frozen. **Resume design** in F7 > **Utilities & Layers**, or reload the world.
- `World terrain is frozen. Turn on design mode, or allow live worldgen edits first (F7 > Utilities).`: **Apply to this world now** on a frozen world. Resume design,
  or unlock live edits.
- `Design mode is off for this world (F7 > Utilities > Design mode). The world-level brushes only work in design mode.`: press **Resume design** (the buttons are
  **Finish design** and **Resume design**). `Only the host or an admin can edit the world.` / `Load a world first.`: permission, or no world loaded.
- `Better Continents owns this world's terrain; upgrade to v13 in F7 > Utilities to edit it here.`: a Better Continents world. Upgrade to v13 (`better-continents.md`).
- `<file> was not written (the world's worldgen files are locked or the disk refused); will retry`: a brush write while frozen, or a disk error. Resume design; check
  the folder is writable.
- `[BetterMountains] mountains.json was sanitised on load: <summary>.` / `... could not be read (<summary>). No ranges are active.` / `lakes.json is not valid (<error>)`
  and `No lakes will be created until the file is fixed.`: values outside the clamps, or broken JSON at load. Fix the file.
- `<name>: it is <w> x <h> px, and the largest map this machine reads is <n> x <n> ([Maps] Max Map Size; ...)`: the picture is bigger than `[Maps] Max Map Size`
  (default 16384). Scale it down or raise the setting. `not enough memory to read it ([Maps] Compact Maps = Auto keeps big maps as compressed tiles)`: set Compact Maps to Auto or On.
- A colour `heightmap.png` gives different terrain than in an older build: it is now read as BT.709 luminance, not the red channel (see "heightmap.png and heightmap.cfg").
- A `heightmap-fine.png` is ignored with a warning: its `Heightmap CRC-32` does not match the `heightmap.png` beside it (a new heightmap needs a new fine file).
- `An elevated lake needs ground above the sea (over 32 m) or a hollow that holds water. Pick a hollow on a hill.`: the lake is at or below 32 m. Pick
  higher ground (a level at or below 30.2 m is the sea itself; see `water.md`).
- `The ground around the lake is up to <n> m lower than the water level; a rim that tall would be a cliff. ... (limit: 25 m). Nothing was changed.`: the rim would be
  over 25 m. Press **Fit water level to the lowest shore point**, or lower the level.
- `Not finished: <n> of <m> zone(s) around the lake were not loaded or still loading. ...` / `The lake is outside the loaded terrain. Walk to it first.`: part or
  all of the bowl was not loaded. Stand near the lake and press **Excavate bowl & rim** again.
- A lake never drains: no trench dug below the level at the rim near a player, `LakeDrainageEnabled` is false, or nobody with the lake's ground loaded stood within 150 m
  (the measuring happens where a player stands; the server decides, so a dedicated server works). Dig with a hoe at the rim (`water.md`).
- Trees and buildings did not move after an edit: the zones were not regenerated (live unlock, global edit not accepted, player builds). Accept the regeneration
  offer; see `placement.md`. A baked delta that applies twice means the old `terrain_delta.png` is still in the world folder (Playbook 4).

### Common mistakes

- **Datum.** Files are game Y (sea = 30), the Studio is sea = 0; a mountain `height` of 400 is 370 m above sea. `TreelineAltitude` and `peakStartAltitude` are the
  exceptions: metres above sea level, not converted.
- **Row order, extent, depth.** Row 0 is north; the image covers `2 * (World Size + Edge Size)` of the world it is for, and needs the `heightmap.cfg` it was made for; use 16-bit
  (an 8-bit heightmap terraces, an 8-bit `terrain_delta.png` reads +1.28 m off and the upload check refuses it).
- **Existing worlds.** New terrain files apply to new worlds, or to an existing world in design mode or with live edits unlocked. Placed objects stay where they are.

## BiomeGridRebuilder and BetterCaves

Valheim builds its biome grid once at world load. Its size follows the world's layout: 2048 x 2048 points of 12 m in a vanilla-sized world, `2 * ceil(1024 * TotalRadius / 10500)` points a side in a larger scaled world
(6392 x 6392 at a total radius of 32,764 m), and 8192 x 8192 (points of 28.7 m at 100 km) from a total radius of 42,000 m, about 13 bytes a point, 870 MB at the largest. For a grid that is not vanilla's the points are built on every core
(`[Worlds] ParallelBiomeGridLoad`, default `true`, in `com.wubarrk.betterworlds.lands.cfg`; log `[BiomeGrid] Biome grid points built on N thread(s): <grid> in <ms> ms.`). Details: `worlds-and-multiplayer.md`, "Memory and start time". The rebuilder always reads the grid the patched game uses
(`LayoutGrid.Current`), never an assumption. After a live design edit the Director rebuilds it (`BiomeGridRebuilder`, up to 8 worker threads) and publishes it with one
reference write; it is skipped for the menu world, for a Better Continents world and while the vanilla grid is still building, and when it cannot change anything (no point
changed biome, crossed 30 m game Y or changed height on a sector edge: "Biome grid unchanged (...)"). **BetterCaves** is a reserved placeholder: no caves, no config, no tab,
no patches. Do not describe it as a feature.

## Playbooks

### 1. Author a heightmap world from an external DEM or PNG

Goal: a NEW world shaped by your elevation data.

1. Make a **square, north-up, greyscale PNG** that covers `2 * (World Size + Edge Size)` of the world it is for (21000 m with the defaults; 201000 m for a 100000 m
    radius, where 8192 px is 24.5 m per pixel). The world's size is chosen when the world is created, so decide it first (`worlds-and-multiplayer.md`, "World size") and put
    `world.json` in the templates with the same numbers. Keep deep ocean along the border: the image replaces vanilla only inside its square.
2. Convert the elevations. For a 16-bit greyscale DEM whose pixel value is metres plus 400 (sea level = 400), scaled by 0.08 game metres per DEM metre, ImageMagick does it in
    one command (tested offline; the result differs from an exact calculation by at most 1 grey step):

```bash
magick dem.png -depth 16 -fx "min(1,max(0,(((u*65535-400)*0.08-0)/200+0.30)/1))" -depth 16 heightmap.png
printf '[World]\nWorld Size = 10000\nEdge Size = 500\nHeightmap Amount = 1\nSea Level Adjustment = 0.5\n' > heightmap.cfg
```

The example `heightmap.cfg` uses the vanilla `World Size` and `Edge Size`; write the world's own numbers (its `world.json`) there. The expression is the inverse formula: `u*65535` is the DEM sample (`u*255` for an 8-bit DEM), `-400` the sea sample, `0.08` game metres per DEM unit, `-0` the
sea-level shift `(1 - 2 * SLA) * 200`, `/1` the `Heightmap Amount`. Without ImageMagick compute the same formula per pixel and write the file with `write_png`. With `Amount`
1 land reaches at most 140 m above sea and the sea floor 60 m below; raise the amount for more relief. A GeoTIFF becomes a 16-bit PNG with
`gdal_translate -ot UInt16 -of PNG dem.tif dem.png` (resample to a square first). Check the header (`magick identify -verbose heightmap.png | grep png:IHDR` shows
`bit_depth: 16`, `color_type: 0`) and read one known pixel back with the decode formula. Then continue:

3. Install where **new** worlds copy it: `BepInEx/config/BetterWorlds/heightmap.png` and `heightmap.cfg` (and optionally `biomemap.png`, `lands.json`, `mountains.json`), or
    `python3 tools/betterworlds.py --install <folder|zip> --target <id>` (no `--world` writes the templates).
4. Create a **new world** before exploring (terrain, locations and vegetation are generated from the files). A new world starts in design mode.
5. Verify: the log line `[BetterLands] World '<name>': ... heightmap: <w>x<h> 16-bit [heightmap.cfg: ...]` (also under F7 > **Lands & Heights** > **4. Imported maps**), and a
    known feature against `Y = 30 + E`.
6. Biomes: without a `biomemap.png` the natural biome applies, adjusted by the elevation rules (Ocean at game Y <= 4 m, Mountain at >= 80 m). Add a biome map (Playbook 3) to control them.

Pitfalls: a non-square or wrong-extent image stretches; a `heightmap.cfg` whose `World Size + Edge Size` differs from the world's `world.json` puts the image in the wrong place; 8-bit input terraces; `lands.json` is applied after the
heightmap and can compress your relief; an undecodable file falls back to vanilla for that input (`could not be decoded` in the log). For an existing world, copy the files
into its world folder and press **Resume design** (placed objects stay unless their zones are regenerated).

### 2. Add a mountain range by writing mountains.json

Goal: a ridge between points.

1. Write the file (game Y heights, 50 .. 600, wrapper required) as in the example above.
2. `python3 tools/mountain-builder/mountain_cli.py validate --json mountains.json` must print `OK`.
3. Install: new world: `BepInEx/config/BetterWorlds/mountains.json` before creating it. Existing world in design mode: write
    `BepInEx/config/BetterWorlds/worlds/<name>_<uid>/mountains.json` (the file watcher reloads it and the changed area is regenerated), or `POST /api/sync_all` with
    `{ "files": { "mountains.json": { "ranges": [ ... ] } } }` through the Live Bridge (`live-bridge.md`). Without design mode the change is ignored with a warning.
4. Verify: log `[BetterMountains] Reloaded mountains.json (...): 1 range(s).` or the world-load line; F7 > **Mountains** shows the range; heights follow the interpolated peak
    (15 % sag between nodes) and the biome is Mountain at >= 80 m.

Pitfalls: heights are game Y; one node does nothing; a bare array is not read; ground above the peak is lowered; existing trees do not move.

### 3. Paint biomes in game versus with biomemap.png

Goal: a Swamp disc at (2000, -1500), radius 800 m.

In game (design mode on, host/admin): F7 > **Lands & Heights** > **7. Biome brush (design mode)**; tick **Enable biome brush (hold [O] while aiming)**; press **Swamp**;
set the radius (max 400 m, repeat strokes); aim (hold Left Alt) and hold **O**; release. After about 1 s the tab shows `biomemap.png saved (<n> KiB)`; the zones of the stroke
regenerate. **Erase** hands pixels back to the game.

By file (new world, or design mode): write an 8-bit RGB PNG over the same square with exact base colours and black elsewhere. With ImageMagick (pixel position =
`(X / 21000 + 0.5) * 1023`, `(0.5 - Z / 21000) * 1023` for a 1024 px image; radius 800 m = 39 px):

```bash
magick -size 1024x1024 xc:black +antialias -fill "#7F7F00" -draw "circle 609,585 648,585" -depth 8 -define png:color-type=2 biomemap.png
```

Or with `write_png` (above): one row of `bytes(SWAMP if inside(x, z) else (0, 0, 0))` per pixel row, `depth` 8, `ctype` 2, with `x` and `z` from the shared-placement formula.

Install as in Playbook 1. Provide a matching `heightmap.cfg` if your image is not made for the world's own size (the biome map uses the same placement; without the cfg lines the world's `world.json` values apply).
Verify with `magick identify -verbose biomemap.png | grep png:IHDR` (`bit_depth: 8`, `color_type: 2`), `magick biomemap.png -unique-colors txt:-` and the log line `biomemap: <w>x<h>`.
The file route is for whole-world design and needs design mode or a new world. Both routes leave heights alone. They give base biomes; paint an alt-biome colour or add `altbiomemap.png` to plant alt biomes (`alt-biomes.md`).

### 4. Bake the delta layer into a heightmap through the Studio

Goal: fold `terrain_delta.png` into `heightmap.png`. Prerequisite: the world has both files (a procedural world has no raster to bake into).

1. `python3 tools/betterworlds.py`, open the Studio it serves. In **Send to Game** press **Load from game...**, pick the target and the world. The notes say `this world has
    a heightmap AND a delta: the delta stays separate (it is part of the preview); use "Bake delta into heightmap" in Project & Import / Export to merge it`.
2. **Project & Import / Export** > card **Δ Terrain delta layer** > **Bake delta into heightmap**. Toast: `Baked the delta into the heightmap: <n> pixels changed (max <m> m). Ctrl+Z undoes it.`
    The layer is removed and `terrain_delta.png` is no longer sent.
3. **Send to Game** into the same world, then **delete the old `terrain_delta.png`** from the world folder by hand: the launcher never deletes files, and a stale delta is
    applied again on top of the baked heightmap.
4. In game: **Resume design**, or reload the world. The load line should end `terrain delta: none`.

Caveats: the bake works on the Studio's raster of at most 1024 px, so detail finer than that is lost. In game the delta is added after the profile and the mountains, but a baked
value is added before them: with a non-identity `lands.json` the baked change is scaled by the profile and capped by the mountains' ceiling. With an identity profile and no ranges the
result is the same.

### 5. Add and dig a lake

Goal: a mountain tarn that holds water. (The full lake and river reference is `water.md`.)

1. Stand in a hollow on a hill above 32 m. F7 > **Lakes** > **+ Lake at player** (or aim and **+ Lake at crosshair**). The lake saves to the world's `lakes.json` after 0.8 s.
   On the console, `bw_water here` makes a lake of the hollow you stand in, up to just under its spill point.
2. **Fit level to the lowest shore point** or **Fit to the natural basin**, then **Excavate bowl & rim** if the ground has no basin; for a large lake walk around and press it
   again until the line no longer says `Not finished`.
3. Optional: **Set outlet at crosshair**, **Waterfalls: ON**. A hoe trench at the rim drains the lake; the server decides, so this also works on a dedicated server.
4. Verify: `python3 tools/lake-designer/lake_cli.py info lakes.json`; the log line `water: <n> lake(s), bodies 'basin', ...`; the tab text "This lake's bowl has been dug.";
   a boat on the lake.

Pitfalls: only loaded zones are dug; a dedicated server builds no water objects (it still decides drainage); the host's lake changes reach connected players live, but drained
levels are saved only every 30 s, so a client sees them up to about 30 s late.

### 6. Use a map bigger than 8192 px

Goal: a 16384 px heightmap and biome map for a large world.

1. Make `heightmap.png` and `biomemap.png` square and the same size (up to 16384 px), north-up, and a matching `heightmap.cfg` with the world's `World Size` and `Edge Size`.
   16-bit grey heightmap; add `heightmap-fine.png` if 16 bits are too coarse for your `Heightmap Amount`.
2. Check `[Maps] Max Map Size` is 16384 and `Compact Maps` is `Auto` (the defaults) on **every** machine that reads the map: the server, the host, and each client (clients read the server's copy).
3. Install into the templates (`betterworlds.py --install`) and create a **new** world. A 16384 px map takes a while to decode and needs about 60 MB per heightmap as tiles; a
   server short of memory can lower `Map Memory`.
4. Verify in the log that the map loaded with its size (and, for the fine file, the line saying what it gives) and that no `largest map this machine reads` line appears.
   Remember the in-game biome brush is off on this map; edit it in the Studio.

Pitfalls: a non-square map is refused when tiled; a heightmap saved as interlaced PNG over 400 MB is refused (save without interlacing); the Studio itself keeps rasters at 1024 px,
so write big maps outside the Studio.
