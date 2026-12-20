# Studio (web)

This file covers the web **Studio** in `tools/`: how to open it, the hub (`index.html`) and its project store, every page and what it writes, export and import,
**Send to Game** and **Load from Game**, the terrain delta layer, the 3D page, the navigation menu, and how far the preview can be trusted. Read it when you
design a world in a browser, move files between the Studio and a game folder, change Studio JavaScript, or must check that the pages still load. The launcher
that Send to Game talks to is in `launcher-and-cli.md`; the Live Bridge server is in `live-bridge.md`; what the game does with each file is in `terrain.md`,
`placement.md`, `oceans-weather.md` and `worlds-and-multiplayer.md`.

> **Not yet tested in game:** everything here was exercised offline (headless Chrome against the real pages, the real launcher, the real `LiveBridgeServer` and
> the real C# file loaders). No file written by the Studio has been loaded by a running Valheim. Statements about what the game does with a file are marked.

## Open the Studio

| Way | How | Works | Does not work |
|:--|:--|:--|:--|
| Launcher (recommended) | `python tools/betterworlds.py`, then open the address it prints (`http://127.0.0.1:8080/`; the next free port if 8080 is busy) | everything | nothing lost |
| Static file | open `tools/index.html` from disk (`file://`) | editing, import, all downloads, the 3D page, the Live Bridge (the game accepts origin `file://`) | **Send to Game** and **Load from Game** (the panel says to start the launcher; **Download .zip instead** still works) |

The pages need no build step and no internet (`tools/lib/three.min.js` and `OrbitControls.js` are bundled). The Studio keeps one project per **browser origin**.
`http://localhost:8080`, `http://127.0.0.1:8080` and any other port are different origins and do not see each other's project, saved Live Bridge token or
launcher choice. Chrome shares one origin between all `file://` pages. **Firefox treats every `file://` page as its own origin**, so under `file://` the hub, the
painter and the 3D page do not share the project; open the Studio through the launcher in Firefox. Safari is untested.

The game's Live Bridge accepts only pages opened from `file://`, `http://localhost` or `http://127.0.0.1`; a page on any other host name is refused.

## The hub and the project store

`tools/index.html` ("BetterWorlds Studio") is the hub. Header: project badge (**Project: <name>**, click opens the importer), **Radius: <n>m** badge (quick
size pop-over with **Fit Map to Disc** and **Fit View to Disc**), **New World**, **Import Project (v11-v13)**, **Export Game Files** (same as **Export ALL game files
(.zip)**), a save badge (**Saved in this browser**; turns **NOT saved (storage full)** on a save error) and the version badge **v0.11.2**.

Tabs: **Master World Overview** (the map editor), **9 Visual Submodule Studios** (cards that link to the sub-studios; descriptive text only), **Shape & Layer Utilities**
(polygon layer baker), **Project & Import / Export** (new world, importer, export, Send/Load, delta card), and a link **Dedicated World Painter**.

### New World

**New World** opens **Create New World**: WORLD NAME, WORLD SEED, WORLD RADIUS, OCEAN BASELINE ELEVATION and an archetype. It replaces the whole project, clears the terrain
raster and the delta layer, and can be undone with Ctrl+Z in the Overview.

| Option | Values |
|:--|:--|
| WORLD RADIUS | the list: `10,000 m radius (20 km wide - Standard Valheim)` (default), 16,350 m (Medium), 24,500 m (Large), 32,764 m (Epic), 65,000 m (Huge), `100,000 m radius (200 km wide - the maximum)`; the quick pills read `10 km (Vanilla)` ... `100 km (Maximum)`. **or type a radius (m)** below it takes 2000 to 100000 |
| EDGE SIZE (m) | 500 by default, 50 to 2000 |
| OCEAN BASELINE ELEVATION | -15 "Calm Deep Sea" (default), -5 "Shallow Shoals & Lagoons", +15 "Elevated Continental Shelf"; used only by the blank archetype |
| Blank Ocean Canvas | flat ocean at the baseline, no features |
| Procedural Archipelago | empty feature lists; terrain is the Studio's procedural preview |
| Pangea & Mountain Spines | one range "Titan Spine" (3 nodes, studio heights 300/420/330) |
| Polar North & Boiling Ashlands | currents "Arctic Polar Pack Drift" and "Boiling Ashlands Thermal Flow", squall "Deep North Whiteout" |
| Frontier Kingdoms & Royal Roads | towns "Origin Keep" and "Valgard Harbor", route "King's Highway", three cairn pins |

The New World dialog also shows a note: *A world's size is fixed when the world is created. The Studio writes it to world.json, which goes into the global templates only: new worlds made from them get this size, worlds that already exist keep theirs.* The radius and edge are the **world's size**, chosen once: the game reads it from `world.json` when a world is *created* and freezes it
(`worlds-and-multiplayer.md`, "World size"). The labels in the Studio say it applies to new worlds only. Any radius up to 100,000 m is usable in the game; the Studio's own
raster is capped at 1024 px, so on a huge world it is about 196 m per pixel.

### Overview tools and shortcuts

Shortcuts work only while the Overview tab is active, no modal is open and the focus is not in an input.

| Control | Key | Does |
|:--|:--|:--|
| **Pan** | H, middle-drag, hold Space | pan |
| **Select/Move** | V | click an entity, Shift+click toggles, drag moves; dragging empty space pans |
| **Lasso** | L | freehand region (needs 3+ points); the tool then returns to Select/Move |
| **Box** | M | box region; a click without a drag shows `Box too small: drag a larger area` |
| **Paint** | B | biome/water brush |
| **Δ Brush** | none | terrain delta brush (see below) |
| **+Mtn**, **+Lake**, **+Route**, **+Current**, **+Storm**, **+Town**, **+Cairn** | none | click the map to place the item |
| **Cut**, **Copy**, **Paste** | Ctrl+X, Ctrl+C, Ctrl+V (Cmd on macOS) | entities, paint strokes and the terrain under a region |
| **Rotate (R)** | R = +45 degrees, Shift+R = -45 degrees | rotates the selection or region; the button itself rotates 90 degrees; the on-map knob rotates 45 (Shift = -45) |
| **Del** | Delete or Backspace | deletes selected entities; with a region it also erases the terrain there to ocean |
| **Undo**, **Redo** | Ctrl+Z; Ctrl+Y or Ctrl+Shift+Z | 60 steps |
| **Level Lasso**, **Splat Lasso**, **Paint Lasso** | none | bake the region as an elevation layer (35 m above sea) or splat layer; fill it with the active swatch |
| **Fit to Disc (F)** | F | reset zoom and pan |

The mouse wheel zooms around the cursor (0.25x to 20x); the +/- buttons zoom by 1.25x. There is no keyboard zoom. A region (Lasso/Box) selects every entity in it,
the paint strokes in it and the terrain under it; dragging inside it moves all three. Copy never creates or changes the terrain raster; any terrain-changing action
(Delete/Cut on a region, Paste of terrain, moving or rotating a region, painter sculpting) first creates the editable raster from the current preview.
Clicking an entity that is not selected replaces the selection and drops the region. Terrain chunks paste only in the tab they were copied in.

World settings in the sidebar (the card **1. World Size (set when a world is created)** with six size pills, **Custom World Radius (m)** 2000-100000, **Edge Size (m)** 50-2000 m (number box and slider), **Layout** (`scaled (default)` or `vanilla (only the edge moves)`), continent, mountains, sea level -50..50 m, ridge,
toggles, backdrop modes) matter as follows: `worldSize` and `edgeSize` reach the game through `world.json` (the world's size, new worlds only) and `heightmap.cfg` (the extent of the maps); sea level
reaches the game only through `heightmap.cfg`; the continent, mountains, ridge,
rivers, ocean-channel, edge-drop-off and "High Terrain Mode (Peaks > 1,000m)" controls only shape the procedural preview and are never game settings.
The pages' grid rings and slider maxima (apex ring, sanctuary, mountain width up to 5000 m, stream width up to 5000 m, storm radius and corridor width up to 6000 m, grove and spawn-zone radius up to 20000 m) follow the project's
radius; no 10 or 10.5 km clamp is left in the ten sub-studio pages. **Show Sector Rings (16.4 km / 65.5 km)** (on by default) draws dashed rings where the game's own 512 x 512 sectors end and where Better Continents' wide sectors end (zones -1024 to 1023). **Fit to Disc** (on by default) stretches an imported raster to the disc; off keeps its native radius with ocean padding. **Rescale Features...** scales every placed
feature by new/old radius.

### Big worlds in the Studio

- `WorldState` clamps the radius to 2000..100000 and the edge to 50..2000 (non-finite becomes 10000 / 500; an old saved edge above 2000 loads as 2000). **Reset Studio Project to Default Demo World** also resets to 10,000 m / 500 m / `scaled`. The studio
  project file gained `Layout`.
- The sidebar card shows an info line with the layout ratio and `about N m per pixel` of the 1024 px preview and raster. When a raster's own `World Size` differs from the radius (**Fit to Disc** off) the Send summary warns.
- The Overview has a **scale bar** (bottom-left, 1, 2 or 5 x 10^n m) and its scale tag shows metres per screen pixel. The zoom limit is `20x * max(1, radius / 10000)` (200x at 100 km), the paint, delta, painter and shared-toolbar brush radius
  sliders and the stroke spacing grow with the world (x10 at 100 km), the sector rings are dashed at 16.35 km (where the game's 512-sector array ends) and 65.5 km (zones -1024 to 1023, then the extended scheme), and the distance rings thin to a round step (at most 8).
- The 3D page at big sizes scales its camera planes, fog, orbit limit, fly speed, markers, beacon and default vertical exaggeration (`x sqrt(radius / 10000)`); its mesh LOD slider runs 96..512 and shows metres per cell.
- **Limits:** the terrain raster and the preview stay 1024 px across the whole disc (about 197 m per pixel at 100 km), the delta layer 4096 px (about 49 m per pixel). The procedural terrain is the Studio's own noise at every size, never the game's.
  Lay a big world out here and bring a full-resolution heightmap for ground detail.

### Paint brush

Pick a swatch (Standard Biomes, Alternative Biomes, Water/Ice/Boiling oceans; toolbar **Palette**), set **Brush Radius** (100-2500 m, default 450), drag. One drag is
one stroke and one undo step. Strokes live in `paintStrokes` and reach the game only through `biomemap.png` (colour; plus `altbiomemap.png` for some alts) and `heightmap.png` (height effect). The height
effect (studio metres above sea) is: ocean/deep ocean -80; shallows -8; ice and hot ocean -60; pack ice -2; lava crust +2; river min(ground, -4); lake basin
min(ground, max(-14, ground - 30)) (a pit at most 30 m deep: it holds water only where that reaches below the sea); **Game decides (EWD)** leaves the ground as it is;
an Expand World Data biome is raised like its `terrain` base biome (ocean -80, mountain 160, else land); any mountain swatch max(ground, 160); every other land swatch lifts the ground to at least +18 (on the Studio's own terrain any ground below +18 rises toward
+18, so a raised ridge's flank meets the painted land without a step; on an imported heightmap only ground at or below 0 is lifted). Over the sea the lift does not happen in one
map pixel: it ramps with the distance inside the paint's edge (smoothstep) over the project's **Coast width** (`coastWidth`, default 140 m, a beach of about 13 degrees on
average; 0 = the old one-pixel wall; set in the painter's **Coast Width** card or the palette pop-over), or over the local thickness of the paint where that is smaller, so a
narrow islet still stands out of the sea. Mountain and lava-crust paint over the sea ramp the same way. **Alt-biome swatches are exported as painted** (the old "BetterWorlds only reads
9 colours" statement and the **Keep Better Continents alt-biome colours** checkbox are gone): a single-parent alt writes its own colour into `biomemap.png`; Mushroom, Lantern, Bones and Menhir have a swatch per parent
(or a generic one) that sets the base colour in `biomemap.png` and the alt in `altbiomemap.png`. A multi-biome alt colour inside an imported `biomemap.png` reads as its first parent. See `alt-biomes.md`.

**What the water and hazard swatches write (0.11.2).** Boiling Hot Ocean: Ocean in `biomemap.png` plus heat 1 in `heatmap.png`. Polar Ice Ocean and Glacial Pack Ice
Floe: Ocean plus cold 1 in `coldmap.png`. Molten Lava Slag Crust: AshLands plus lava 1 in `lavamap.png` and heat 1. River Channel and Inland Lake / Tarn cut the
terrain but `biomemap.png` keeps the biome of the land under them (the next stroke below that is not a channel, else the unpainted land at its height before the cut),
as the game's own rivers do. Before 0.11.2 these were Ocean, so a river brought sea serpents and ocean weather inland, and the hot / ice oceans were plain Ocean (the
hot ocean erased land and never boiled). Each swatch's tooltip says what it writes. **Game decides (EWD)** paints black: no opinion (see **Expand World Data** below).

### Heat, cold and lava maps

The painter's **Heat, Cold & Lava Maps** card (and the swatches above) write `heatmap.png`, `coldmap.png` and `lavamap.png`: 16-bit grey over the map square (like
`heightmap.png`, row 0 north), value 0..1, plus `Heatmap Scale` / `Coldmap Scale` (the Studio's sliders: 0..100, default 10; the game's own limits are in `terrain.md`, "Every heightmap.cfg key") in `heightmap.cfg`. The game: Ashlands where heat (scale x
value) > 0, the sea's boiling gradient = heat - 0.00001; Deep North where cold > 0; `lavamap.png` is where Ashlands ground is lava (worlds made by 0.11.2+).
- A project writes a map only when it has **content** for it: a Boiling Hot Ocean / Lava Crust stroke (heat), Polar Ice / Pack Ice (cold), Lava Crust (lava), a
  **Heat / Cold / Lava Brush** stroke (strength = Brush Intensity, Paint or Erase), a map loaded from the game, or **Heat from the Ashlands** / **Cold from the Deep
  North** ticked. Without content the game's own rules stay: the ring, or (worlds made by 0.11.2+, `maps_worldgen.json` `HazardsFollowBiomeMap`) the painted biome map
  where it has an opinion.
- A written map is the **union** of everything hot (cold) in the design, because the game then reads it everywhere in place of the ring and the fallback: the trigger
  swatches and painted Ashlands (Deep North, EWD lava biomes) at 1 with a 300 m feather inside the paint edge; the game's own ring wherever nothing is painted (also
  black "Game decides" paint and an imported map's black), unless the pole is removed, valued clamp01(distance past the ring / (300 m x scale)) so heat equals
  vanilla's gradient for 3 km; a map loaded from the game in place of the ring; then the brush strokes in order.
- `lavamap.png` is **grey + alpha**: opaque where the design decides the lava (Lava Crust paint and the Lava Brush at its value, the brush's Erase as 0 = no lava,
  a map loaded from the game at its own pixels), transparent (alpha 0) everywhere else, where the game keeps its own lava. A map without alpha decides everywhere,
  as Better Continents read it. The export notes and the card say so.
- Preview: the boiling tint and the polar water follow the maps the project writes, else the rings; removed poles never tint. **overlay** shows heat (red), cold (cyan)
  and lava (orange hatching). The calm Deep North sea is the ring's in game whatever `coldmap.png` says.
- Remove Ashlands / Deep North still win in game (the export notes say the map has no effect then).

### Expand World Data

The painter's **Expand World Data** card loads EWD 1.73's files: **From profile** (through the launcher: `BepInEx/config/expand_world/expand_biomes*.yaml`,
`expand_world*.yaml`, subfolders too, and `BepInEx/config/expand_world_data.cfg`; read only), **Load EWD files...**, **Folder...** or a drop. They are read as EWD
reads them (`tools/ewd.js`, `tools/lib/js-yaml.min.js` 4.1.0): every BiomeYaml / WorldYaml field, EWD's order (`Directory.GetFiles(...).Reverse()`: by name as Windows
lists them, a folder's files before its subfolders, reversed; a Linux server may list them differently), only when the main `expand_biomes.yaml` / `expand_world.yaml`
exists, unknown keys ignored (warned), a file with a value of the wrong type adds nothing (warned), biome bits in file order (0x400 .. 0x80000000, then 0x80; 23 at most).
The set is stored in the project (`proj.ewd`), so a saved project reopens without the files; loading files that lack a painted biome warns and keeps it ("not in the EWD files").
- **Swatches** (category **Expand World Data**): one per added biome, labelled with its `name` (else `biome`), the yaml `biome` id in the tooltip. The file colour is EWD's
  map colour (`mapColor` / `colorMap`) when it is free, else a generated one: unique, never near black, never within 20 RGB units of the nine base or 32 alt colours, and it
  never moves once given. Painting writes that exact colour into `biomemap.png`; the export adds `biomemap_names.json`
  `{ "version": 1, "biomes": [ { "rgb": [r, g, b], "name": "<biome as in the yaml>" } ] }` for the EWD biomes the map uses. The game finds them by name.
- **Game decides (EWD)** paints black. **EWD world** (checkbox) makes every unpainted area black. The preview shows what the game puts there, hatched with a dark outline:
  EWD's `BiomeCalculator` (ported, incl. Legacy generation and the cfg's wiggle settings) on the base height of the project's **world seed** and size (Valheim's own
  `GetBiome` without EWD files or with World data off), then BetterWorlds' relabelling on the final elevation (Ocean at -26 m and below, Mountain at +50 m and above, a
  lifted sea floor or lowered mountain becomes Meadows / Black Forest). Create the game world with the same seed name to see the same placement.
- EWD biome heights in the preview apply the biome's altitude rules (`altitudeMultiplier`, `altitudeDelta`, `waterDepthMultiplier`, `minimumAltitude` /
  `maximumAltitude` / `excessFactor`) to the Studio's terrain: approximate (the game applies them to its own height; worlds made by 0.11.2+). `heightmap.png` never includes them.
- An imported `biomemap.png`'s black pixels are "Game decides" now (they stay black on export; before 0.11.2 they became Meadows / Ocean).

### Better Continents keys (heightmap.cfg)

The hub's World settings card **Better Continents Keys (heightmap.cfg)** edits Better Continents 10's own `heightmap.cfg` keys, with BC10's names and ranges
(`BetterContinents10/SettingsSchema.cs`). They are kept in `WorldState.bcKeys` (`BetterWorldsEngine.BC_KEYS`, `bcKeysOf`), saved in the project file as `BcKeys`, and
written into `heightmap.cfg` (after the placement keys, under a `##` note) **only when they differ from what a missing key means** (`terrain.md`, "Every heightmap.cfg key"). The
card's badge counts the keys written; **Defaults** clears them.

| Key | Range | Missing means | Applies |
|:--|:--|:--|:--|
| `Heightmap Override All` | true / false | true | new worlds (0.11.2+) |
| `Heightmap Blend`, `Heightmap Add`, `Heightmap Mask` | 0..1, -1..1, 0..1 | 1, 0, 0 | new worlds |
| `Heightmap Alpha` | true / false | false | new worlds; `heightmap.png` gets grey + alpha |
| `Mountain Noise`, `Mistlands Noise` | 0..5 | 0 | new worlds, Override All on |
| `Mountains Allowed At Center` | true / false | true (BC10's own default is false) | new worlds |
| `Map Edge Drop-off` | a choice of three | not written = BetterWorlds' edge | new worlds; **On (= true written)** = Better Continents' rim drop in the heights past World Size, with Override All on too; **Off (= false)** = no edge (no ship push, edge kill or edge water) |
| `Rivers`, `Ashlands Gap`, `Deep North Gap` | true / false | true, false, false | new worlds, Override All off only |
| `Roughmap Blend` | 0..1 | 1 | new worlds, Override All off and a `roughmap.png` |
| `Biome precision` | 0..31 (a whole number) | 0 (off) | new worlds (`maps_worldgen.json` `BiomePrecision`): the ground follows the biome map on N + 1 cells per 64 m zone; the preview stays on the 64 m grid |
| `Forest Scale`, `Forest Amount`, `Forest Factor Overrides All Trees`, `Forestmap Multiply`, `Forestmap Add` | 0..10, 0..1, bool, 0..1, 0..1 | 0.5, 0.5, false, 1, 1 | every world |

- **Start position**: **Override Start Position**, **X / Y** (Y is the world's z), **Pick on map** (click the overview; a gold star marks it), **Clear**. Kept in the
  project (`proj.startPosition = { override, x, z }`), written as `Override Start Position = true`, `Start Position X`, `Start Position Y` only when the override is on.
  The note under it says when the point is under water or outside the world (the game refuses it there). The Locations studio has the same fields and picker.
  Without the Studio: `python3 -B tools/location-studio/locations_cli.py start --x <X> --z <Z>` (or `--off`; `--cfg` names the heightmap.cfg or its folder) writes the
  same three lines (any old ones removed, the rest of the file kept) and warns when the point is outside the world.
- **heightmap.cfg: every key and what the game does with it** (fold-out): each line the export writes, badged **the game reads it** or **ignored**, with the reason
  (`new worlds only (created by BetterWorlds 0.11.2 or later)`, `only with Heightmap Override All off`, `Continent Size: no effect in Better Continents 10 either`, ...;
  table `CFG_KEY_INFO` in `world_backdrop.js`). Lines of a loaded `heightmap.cfg` the Studio has no control for (`High Terrain`, `Location Pin Grid`, `Skip Default
  Locations`, `Continent Size`, ...) are kept in `WorldState.cfgPassthrough`, written back unchanged and badged **kept**.
- **Continent Size** (card 2) stays a preview-only slider: Better Continents 10 ignores it for every world it makes today (settings v7+ use `GetBaseHeightV3`).
  Card 2's **Generator: Rivers & Waterfalls / Edge Drop-off / Mountains At Center** shape only the Studio's procedural preview (baked into `heightmap.png`); they are
  not the cfg keys.
- **The preview** (`world_backdrop.js` section 4H, `BcTerrain`) shows what the game makes of the heightmap with the keys, on the heightmap's height before mountains, the
  delta, rivers and lakes: BC10's `ApplyHeightmap` (Blend / Add / Mask) on the export's own encoding of the design (h = (height - lo) / span), `- 0.15 +` sea level, the
  centre clamp, the alpha blend with the game's own base height (`ewd.js` `vanillaBaseHeight` at the world seed), then with Override All on `x 200 +` the Mountain /
  Mistlands noise (Unity Perlin, `m_offset3` / `m_offset4` of the seed; per point on the design's label, where the game blends the noise between the labels of each
  64 m tile's four corners, so biome borders are approximate). Override All off is **approximate**: the game's own biome heights over that base (no game
  rivers, no Ashlands lava terraces), the gaps when on, the edge drop-off, and the roughmap lerp `Lerp(smooth, game, rough x Roughmap Blend)`. Labels and
  `biomemap.png` stay the design's. Without the launcher the export range of a procedural design is estimated on a 129 x 129 grid.
- **Painter: Roughness & Game Terrain** card and the **Roughness** / **Game Terrain** brushes (strength = Brush Intensity, Paint / Erase; strokes in
  `proj.bcLayers.strokes`, undoable). Roughness writes `roughmap.png` (16-bit grey over the map square, row 0 north, white = the biome's own rough ground) only when the
  project has roughness; a map loaded from the game goes back byte for byte until a stroke touches it. Game Terrain marks where the game's terrain shows: with
  `Heightmap Alpha` on, `heightmap.png` is written 16-bit grey + alpha (alpha = 1 - the layer; opaque everywhere when nothing is painted); with it off no alpha is
  written. **overlay** shows roughness (violet) and game terrain (green hatching). The card and the hub say when a layer has no effect (roughness with Override All on,
  game terrain without Heightmap Alpha).
- Load from Game and the file import read the keys, `roughmap.png` and `heightmap.png`'s alpha (as the game-terrain layer), and note `maps_worldgen.json`
  `BcTerrainKeys: false` (a world made before 0.11.2 ignores the terrain keys; the hub warns when such a project would send them back to it).

- **Map Edge Drop-off** is a choice, not a checkbox (`bcEdgeChoice` / `bcKeysWithEdge`): a missing key and `= true` mean different things (BetterWorlds' edge /
  Better Continents' rim drop), so switching it off and on again keeps what was chosen. The preview drops the rim past World Size with Override All off (unless Off) and,
  with Override All on, only for the explicit **On**.
- **Biome precision** (group Biomes): a slider 0..31 written as `Biome precision = N` when not 0, read as the game reads it (a whole number, or a float that is one;
  anything else is off; above 31 is 31). Badge: **the game reads it** (new worlds). A loaded cfg's line comes back as the control's value (it is no longer a kept line).

### Better Continents maps (spawn, vegetation, exclusion mask, paint, moss, terrain, forest)

`tools/bc_maps.js` (loaded by `world_backdrop.js` like `ewd.js`; `BetterWorldsEngine.BcMaps`) gives each of Better Continents 10's other maps a card with a brush, a legend
editor in Better Continents' own format, an overlay, a download and the files for Export ALL / Send to Game; Load from Game and the file import read them back.

| Map | Page (card) | File(s) | Painted with | Read by |
|:--|:--|:--|:--|:--|
| Spawn map | Spawns studio | `spawnmap.png` (8-bit RGB / RGBA) + `spawnmap.txt` | legend colours | worlds created by 0.11.2+ (`BcMaps`), every machine |
| Vegetation map | Flora studio | `vegetationmap.png` + `vegetationmap.txt` | legend colours | 0.11.2+ worlds, the host |
| Location exclusion mask | Locations studio | `no_spawns_mask.png` (16-bit grey; `nospawns.png` is read too) | strength (white = keep out; above 0.01 counts) | 0.11.2+ worlds, the host |
| Paint map | Painter (**🖍️ Paint Map**) | `paintmap.png` + `paintmap.txt` | mask colours: Dirt FF0000, Cultivated 00FF00, Paved 0000FF, Deep snow FFFFFF, Nothing 000000, Clear vegetation 00000000, or legend colours | 0.11.2+ worlds |
| Moss map | Painter (**🌿 Moss Map**) | `mossmap.png` (16-bit grey) | strength | 0.11.2+ worlds (Mistlands) |
| Terrain map | Painter (**🧱 Terrain Map**) | `terrainmap.png` + `terrainmap.txt` | legend colours (grounds, colours, the project's EWD biomes) | 0.11.2+ worlds |
| Forest map | Painter (**🌳 Forest Map**) | `forestmap.png` (16-bit grey, white = more forest) | strength | every world (Forestmap Multiply / Add) |

- **Brush.** Sub-studios: **🖌 Paint on map** arms the brush (Esc stops; the page's own zones / pins are left alone meanwhile), with its own radius and strength.
  Painter: the four tool buttons; radius and strength are Brush Dynamics'. Modes: **Paint**, **Erase** (colour maps: opaque black = nothing / Nothing; the terrain
  map: the legend's first `Default` colour; grey maps: lowers the value), **Fill the whole map** (one click). Strokes live in `proj.bcMaps.strokes` (undoable, saved
  with the project); the colour maps take a hard edge (no colour the legend does not list), the grey ones a soft one.
- **Legends** (`proj.bcMaps.legends`, the file's text): **➕ Add** writes a line the game reads back exactly (`RRGGBB: entries` for spawn / vegetation, never
  `#RRGGBB`, which is a comment; `mask: image` for paint; `ground: image` for terrain, starting from the built-in legend; RRGGBBAA when the alpha is not 255), or edit
  the text and **Apply**. **No legend file** removes it (spawn / vegetation: only white = none; paint: every colour paints itself; terrain: the built-in legend). The
  checks under the text are the game's rules: a `#RRGGBB` line is a comment (**Fix**), a line without exactly one `:` is skipped, a broken number ends a spawn legend
  (and loses a whole paint / terrain legend), a colour listed again (the last spawn entry wins, the first paint / terrain entry wins), black is "nothing", an unknown
  terrain name is no override (a loaded EWD biome is fine). The reader is a port of the game's `BcLegends.cs`, tested on the same vectors (offline; the vectors are not in the repository).
- **Swatches**: spawn / vegetation: white = none, then the legend's entries (the one the game uses for a colour); paint: the mask presets, then the legend's
  image colours; terrain: the legend's entries (the built-in ten without a file).
- **Export**: a map is written only when the project has it (a stroke or a map loaded from the game), over the map square at the export resolution, row 0 north;
  an untouched loaded map goes back byte for byte (a `nospawns.png` as `no_spawns_mask.png`); the legend goes out as text exactly as the project holds it. The
  paint map is read everywhere by the game: unpainted ground is Nothing (000000: no dirt, cultivated or paved paint; grass, moss and lava kept), which also replaces
  the Deep North's own snow cover. With a moss map the Mistlands have moss only where it says so (use Fill for a base).
- **Notes**: the card says which worlds read the map and warns when the project was loaded from a world made before 0.11.2 (`maps_worldgen.json` `BcMaps: false`).
- The imported maps live in IndexedDB (`bc_maps`), are synced between tabs (`BetterWorlds_BcMaps_Sync`) and are part of the undo stack (`bcmSet`); a new world drops them.

### Better Continents noise and presets (noisestack.json)

The hub's "Better Continents Noise & Presets" card (`noise_ui.js`; maths in `noise.js` on `lib/FastNoiseLite.js`, fastnoise-lite 1.1.1, vendored; presets in
`presets/presets.js`, generated from `presets/<Name>/`). The state is `WorldState.noiseStack = { stack, mode, preset }` (null: none), kept in the project file (`NoiseStack`).

- **Presets**: Continents, Pangaea, Swirls, Vanillaish (Better Continents 10's, with its preview pictures). Picking one sets the stack ("the whole world"), the
  Better Continents keys (Override All off, no mountains at the centre, an explicit Map Edge Drop-off) and the sea level (+8 m = Sea Level Adjustment 0.52).
- **Shapes**: "the whole world" (no heightmap.png: the game makes its own biome terrain over the noise; Export ALL and Send to Game write noisestack.json and
  heightmap.cfg but no heightmap.png or biomemap.png, so the biome painter has no effect) or "over the heightmap" (BC10's ApplyHeightmap, then the noise; everything
  is exported as usual, plus noisestack.json).
- **Layer editor**: add, delete, move layers; per layer the noise, a noise warp, a mask and a mask warp, each with BC10's fields and editor ranges (fields that mean
  nothing in a set-up are hidden: octaves without a fractal, cellular fields for other types, filters on warps); BC10's quick set-ups (Default, Ridges, the 25 % mask);
  GlobalScale; Download / Load noisestack.json.
- **Preview**: the card draws the final base height (BC10's V3: the stack, the sea, the drop-off, the centre clamp) or one layer's noise / mask at the project's seed
  (`noise.js` `worldSeed` = Valheim's `GetStableHashCode`) and map square, with the game's maths. The map shows the noise world too (section 4I of world_backdrop.js:
  the layers on a 768 grid, the game's biome terrain over them as for Override All off, the game's own biomes from `gameBiomeAt` over the noise's base height). The game
  computes in float32 and FastNoiseLite's JavaScript port in doubles: values differ in the last digits.
- **Load from Game / folder import**: a world's noisestack.json comes back (the whole world without heightmap.png, else over it); the launcher whitelists it
  (`bw_targets.py`), and a noise-only design drops an old heightmap.png / biomemap.png in the target.
- Only worlds created by BetterWorlds 0.11.2 or later read noisestack.json.

### Alt biomes panel

The hub's **Alt biomes** panel (a collapsible block) lists the 32 alt biomes with their file colours and writes `altbiomes.json`: Mode **Random** (default), **Only what I paint** (`PlantedOnly`) or **Off**; the random rules scale with the
world size unless the checkbox is off; advanced fields; **Use the game's defaults** removes the file (the game then uses its own defaults). Planted patches are regions of their own and still count toward the game's minimum and
maximum (Dark Meadows 2-5: plant one and a random one may still appear). **Load from Game** keeps the world's own `altbiomemap.png` + `altbiomemap.txt` unchanged (preview only, "kept exactly as the game wrote it") unless you paint over it;
an `altbiomemap.png` the Studio cannot decode is kept and sent back unchanged (a warning banner). The preview shows the base biome blended with the alt colour and an outline; the swatch chip and the legend show the exact file colour.

### Layers (Shape & Layer Utilities)

Draw a polygon (**Click Polygon**, **Freehand Lasso**, **Move Shape/Vertex**), set **Layer Name** and **Target elevation (m above sea)** (default 15), **Close Enclosed
Shape**, then bake: **Bake Elevation Plateau / Basin**, **Bake Splatmap (Cobble / Dirt)**, **Bake Cleared Foliage Mask**, **Place Town at Shape Centre (+ town layer)**,
**Mark Territory Zone (layer only)**. `world_layers.json` types: elevation 0, splat 1, foliage 2, town 3, water 4, territory 5; feather 8 m. "Baked" in the Studio
only means "shown in the preview": the exported `IsBaked` is always `false` and the game bakes layers itself. `world_layers.json` belongs to one world and is never
sent to the global templates.

### Project store, storage keys and the 1.1.0 migration

| Store | Key | Content |
|:--|:--|:--|
| localStorage | `BetterWorlds_ProjectStore_v102` | the project (all modules, `paintStrokes`); schema 2 |
| localStorage | `BetterWorlds_GlobalState` | world settings (size, edge, seed, sliders, backdrop) |
| localStorage | `BetterWorlds_Clipboard_v102` | Overview clipboard |
| localStorage | `bw_live_token`, `bw_launcher_choice` | Live Bridge token; last Send target and destination |
| IndexedDB | database `BetterWorldsCache`, store `maps`, keys `active_maps`, `delta_layer` | terrain raster (float heights + biome RGBA); delta layer |
| BroadcastChannel | `BetterWorlds_Maps_Sync` | keeps several tabs in step |

The project is in studio datum (metres above sea, sea = 0); files are game Y (sea = 30). Only `GameExport` adds 30 and `importGameJson` subtracts it. A project saved
by a 1.1.0 (or earlier 1.x) Studio is migrated on load by `normalizeProject`: missing sections become **empty** (never demo content), and older shapes are accepted and
rewritten: `Nodes`/`points` to `nodes`, `ridgeWidth`/`peakElevation` to `width`/`maxHeight`, `lakes.lakes`, `routes.routes`, `towns.towns`, `locations.cairns`,
`layers.layers`, weather `weatherPatterns`/`stormTracks` and squall `center`/`velocity`, legacy 2D `{x, y}` points, and the 1.1.0 layer bug (`Type = 1` for every
non-elevation layer; the text `LayerType` decides). The datum did not change (schema 1 to 2 only normalises structure). A browser with no saved project starts on the
built-in demo world (see Gotchas). A studio project file without `StudioSchema` imports with the note `older project bundle: elevations kept as stored`.
The terrain raster and the delta layer are not part of the project JSON or of the studio project file.

## Pages

| Page | Purpose | Key controls (labels) | Writes |
|:--|:--|:--|:--|
| `index.html` | hub | above | all files below |
| `painter.html` ("World Painter & Studio", nav name **Lands**) | sculpt heights, paint biomes | tools **Biome Brush**, **Raise Terrain**, **Lower / Trench**, **Level to Target**, **Smooth Terrain**, **Lasso Fill**; **Brush Radius** 50-2500 m, **Brush Intensity** 0.05-1, **Target Elevation** -60..280 m; keys B (brush), L (lasso), Ctrl+Z/Ctrl+Y; Space+drag or middle-drag pans; wheel zooms; **Biomemap PNG**, **Heightmap PNG + cfg** | `biomemap.png`, `heightmap.png` + `heightmap.cfg` at 2048 px (no alt-biome option, no demo warning) |
| `mountain-builder/mountain_builder.html` | mountain spines | **Export mountains.json** | `mountains.json` |
| `lake-designer/lake_builder.html` | real-water lakes: body mode, DepthScale, bed clearing, auto streams, `Box`, excavation, basin preview | **Export lakes.json** | `lakes.json` |
| `river-builder/river_builder.html` (nav **Rivers**, after Lakes) | rivers, streams, waterfalls: plot, trace downhill, fit bedY, profile chart, live validation | **Export rivers.json** | `rivers.json` |
| `route-builder/route_builder.html` | roads; a route marked **World** goes to `roads.json`, the others to `routes.json` | **Export routes.json**, Import (UO / VALtima / game; **+ town streets** switch, off by default) | `routes.json`, `roads.json` |
| `blueprint-fitter/town_builder.html` | towns | **Export JSON** | `towns.json` |
| `location-studio/locations_studio.html` | cairn pins, location seeds, filters | **Export JSON** | `better_locations_config.json` |
| `ocean-currents/ocean_builder.html` | currents, polar settings; **Season/storm currents** checkbox and **Storm Surge** slider (`WeatherCurrentsEnabled`, `StormSurgeMultiplier` 1 to 4) | **Export oceans.json** | `oceans.json` |
| `weather-radar/weather_radar.html` | storm tracks, squalls, Devastating Storms and Seasons panels, the two skies-and-sea switches (`BiomeSkies`, `CellSurge`) | **Export weather.json** | `weather.json` |
| `spawn-manager/spawns_studio.html` | spawn zones | **Export JSON** | `better_spawns_config.json` |
| `flora-studio/flora_studio.html` | vegetation zones | **Export vegetation.json** | `vegetation.json` |
| `world-preview-3d.html` | WebGL preview, Live Bridge client | see "The 3D page" | screenshot PNG only |

All pages share one engine (`tools/world_backdrop.js`, global `BetterWorldsEngine`) and the same project store, so an edit in one page shows in the others after the
store event. Each sub-studio's controls and file schema are in the module's reference file (`terrain.md`, `water.md`, `alt-biomes.md`, `placement.md`, `oceans-weather.md`). The sub-studios draw the
shared terrain backdrop, a toolbar, a zoom pill and a selection overlay (lasso/box, cut/copy/paste, undo) on their canvas.

**Weather radar changes.** The page has Devastating Storms and Seasons panels and the two switches for biome skies and cell surge; its HUD shows cells and tracks (no fake barometer); the default procedural cell radius is 2500 m (it was 1600 and silently
shrank procedural storms); the preview wraps at the game's period `2 x (world radius + edge + cell radius) + 1000`; the export drops a track with fewer than two points (the game drops it too, and the list marks it `(needs 2)`). A river drag no
longer regenerates the 1024 px backdrop: its key follows a save, or 500 ms of quiet.

## Navigation menu, zoom pill

Every page gets one nav control from the engine: a drop-down button showing the current studio (icon and name; **Studios** if the page is unknown) and the button
**Send to Game**. The drop-down lists 13 entries: Overview, Lands, Mountains, Lakes, **Rivers**, Oceans, Locations, Routes, Towns, Vegetation, Spawns, Weather and 3D World; the current page is
marked `you are here`. Esc or a click outside closes it. Choosing an entry first saves the project and waits (up to 10 s) for a queued terrain write
(toast `Saving your terrain before leaving...`), then loads the page.

The control docks, in this order: an element with `data-bw-nav-slot` (hub, in the tab row); the first row of the page's `#sidebar` (sub-studios, painter, 3D page); the
shared canvas toolbar after the **Hub** link; otherwise a floating pill at the bottom-right whose menu opens upward. The old `#bw-nav-items`/`.bw-nav-btn` bar and the
`bw_nav_collapsed` key no longer exist. The selectors are `#bw-universal-navbar`, `#bw-nav-menu-btn`, `#bw-nav-menu` (items `a.bw-nav-link`) and `#bw-nav-send-btn`.
`ChromeLayout` (in the engine) pushes top overlay panels below the page toolbar and lifts the zoom pill above bottom bars; it re-runs on resize.

Sub-studio canvases (not the Overview, not the painter) get a zoom pill: percentage, **-**, **+**, reset; wheel zoom 0.4x-10x around the cursor; pan with middle-drag,
Alt+drag, Shift+drag or Space+drag.

## Export

**Project & Import / Export** card **Export Game Files**: **Raster size** (1024, 2048 default, 4096), a note that alt biomes are exported as painted, **Skip heightmap.png / heightmap.cfg /
biomemap.png in "Export ALL" (module JSON files only)**, then:

| Button | Output |
|:--|:--|
| **Export ALL game files (.zip)** | `betterworlds_game_files_<seed>.zip` (stored zip, files at the root): `world.json` (the project's radius and edge; **Skip heightmap.png / ...** does not remove it) and the module JSON files, then `heightmap.png`, `heightmap.cfg`, `biomemap.png` unless skipped (with `heatmap.png` / `coldmap.png` / `lavamap.png`, `roughmap.png`, `biomemap_names.json` and Better Continents' spawn / vegetation / paint / moss / terrain / forest maps, their `.txt` legends and `no_spawns_mask.png` when the project has them), then `terrain_delta.png` if a delta layer exists. Extract into `BepInEx/config/BetterWorlds/` (the templates; `world.json` must not go into a world's folder) |
| **heightmap.png + .cfg (16-bit)**, **biomemap.png** | the maps, separate downloads (keep the cfg with the PNG; `roughmap.png` comes with them when the project has roughness). `biomemap.png` also downloads `altbiomemap.png` (+ `altbiomemap.txt` when the project came with a legend) when a multi-biome alt was painted: keep them next to it |
| one button per module file | `world_layers.json`, `mountains.json`, `lakes.json`, `rivers.json` (written only when the project has a river or stream with at least two points), `roads.json` (only when a route is marked **World**; those routes are then left out of `routes.json`), `routes.json`, `towns.json`, `better_locations_config.json` |
| **world.json** (single download, button `🌍 world.json`) | `{ WorldRadius, EdgeSize, Layout }` from the project; status `world.json exported: radius <R> m + edge <E> m (<layout>). A world's size is fixed when it is created, so this file goes into the global templates ...` |
| **Config bundle (betterworlds_config_<seed>.json)** | `{ "version": "0.11.2", "files": { "<canonical name>": <json> } }` (the Studio's `VERSION`); maps stay separate. The hub's bundle carries `world.json` too (it is meant for the templates); the 3D page's **Send Files In-Game** bundle never does, because the Live Bridge rejects it (`world_size_fixed`) |
| **Save studio project (.json)** | `betterworlds_project_<seed>.json` (studio datum, `Format: "BetterWorlds"`, not read by the game; no raster, no delta) |

The module set is `mountains.json`, `lakes.json`, `routes.json`, `towns.json`, `better_locations_config.json`, `world_layers.json`, plus `oceans.json`, `weather.json`,
`better_spawns_config.json`, `vegetation.json`, `rivers.json`, `roads.json` and `altbiomes.json` when the project holds data for them. Send to Game carries `roads.json` as parsed JSON, which the launcher re-serialises. The Studio's
`roads.json` has not been run through the game's reader. Rules every export applies:

- Heights are studio + 30 (game Y). Mountain heights clamp to game Y 50..600.
- Route waypoints, town centres and cairn pins carry sampled terrain heights only when a heightmap raster exists or the maps travel with the export; otherwise `y = 0`,
  which means "snap to the game terrain" `(not yet tested in game)`.
- `heightmap.png` holds the raster (or procedural) base plus paint-stroke heights. Mountains, lakes, layers and the delta layer are not baked into it.
- `world.json` carries `WorldRadius`, `EdgeSize` and `Layout` (`"scaled"`); `heightmap.cfg` carries the same numbers as `World Size` and `Edge Size`, plus `Heightmap Amount` and `Sea Level Adjustment`, then the Better Continents keys that differ from their default, the start position and the kept lines of a loaded cfg (see Better Continents keys). The range is fitted to the real minimum and maximum; a loaded raster
  keeps its own range while the data fits, so export, load, export reproduces the same values.
- Polar removal is not baked into the heightmap; the flags go into `oceans.json` as `RemoveAshlands` and `RemoveDeepNorth`, and the game applies them at world generation.
- With no raster the three map files hold the Studio's generated preview terrain and the status line says `The heightmap/biomemap hold the studio's generated preview
  terrain (nothing imported or sculpted): skip them with the checkbox if you only want the module files.`
- The status line always notes that `world_layers.json` is per world and not read from the templates folder.

Minimal `heightmap.cfg` (the keys the game reads; `##` lines are comments):

```ini
[World]
World Size = 10000
Edge Size = 500
Heightmap Amount = 1
Sea Level Adjustment = 0.5
```

Minimal bundle (game datum):

```json
{
  "version": "0.11.2",
  "files": {
    "mountains.json": { "ranges": [ { "name": "Spine", "enabled": true, "width": 600, "maxHeight": 330, "sharpness": 1.2, "jaggedness": 0.2,
      "nodes": [ { "x": -1500, "z": 0, "height": 300 }, { "x": 1500, "z": 0, "height": 330 } ] } ] }
  }
}
```

## Import and Load

Import: **Import Project (v11-v13)** (or the Project tab cards), then **Choose World Folder (e.g. world2)**, **Choose Files**, or drop a folder. Accepted: `.png .jpg
.jpeg .json .cfg .bcp .txt`.

| Detected | Result |
|:--|:--|
| heightmap (`heightmap.png/.raw`, `height`, `elevation`, then any name containing `heightmap`/`elevation`, skipping `preview`, `diff`, `class`, `facet`; a `*-fine.png` is **never** taken as a heightmap, and `heightmap-fine.png` is read only beside its heightmap) | terrain raster; 16-bit values read at full precision (grey, RGB(A), palette; non-interlaced; JPEG/interlaced fall back to an 8-bit canvas decode) |
| biomemap (`biomemap`, `biome`, any name with `biome`, last resort `preview-biome.png`) | biome raster; nearest-neighbour, resampled onto the heightmap grid if sizes differ |
| one `.cfg` (`heightmap.cfg` first, then the others by name) | `World Size`, `Edge Size`, `Heightmap Amount` (alias `Default Heightmap Amount`), `Sea Level Adjustment`; `Sea Level` is reported as ignored; the Better Continents keys (the 13 terrain keys and the forest keys, read as the game reads them: `true` / `false`, invariant floats, the last line wins) and the start position; every other line is kept and written back unchanged; `Seed`, `Continent Size`, `Mountains Amount`, `High Terrain`, `Ridge Scale`, `Ocean Channels` also feed the procedural preview |
| `world.json` (also inside a bundle) | the project's radius, edge and layout, clamped like the game (2000..100000, 50..2000); **it wins over `heightmap.cfg`**: if the cfg's `World Size` / `Edge Size` differ, the notes say `heightmap.cfg (World Size X, Edge Size Y) differs from world.json: the Studio uses world.json for the world and the cfg to place the heightmap`. A `Sectors` member is ignored (the Studio never writes it) |
| game module JSON or a `{version, files}` bundle | converted with game Y - 30 |
| `Format: "BetterWorlds"` project file | studio datum, taken as stored |
| Better Continents `territories` / `edges` / `roads` / `places` / `pins` JSON | towns; routes (`y = 0`); cairn pins |
| a `roads.json`, a UO `valtima-routes.json` or a VALtima `valtima-roads.json` | roads (via `roads_json.js`); the **+ town streets** switch (off by default) adds UO's town streets |
| `rivers.json`, `altbiomes.json`, `altbiomemap.png/.txt`, `locationmap.*` | rivers and alt-biome options are read; the alt overlay is previewed and kept as the game wrote it; the location map is not edited here |
| `spawnmap.png/.txt`, `vegetationmap.png/.txt`, `no_spawns_mask.png` (or `nospawns.png`), `paintmap.png/.txt`, `mossmap.png`, `terrainmap.png/.txt`, `forestmap.png` | Better Continents' maps and legends (see Better Continents maps); a name found twice (a BC export's `sources/`) takes the shallowest file |
| `biomemap.txt` (beside the biome map, when no `biomemap_names.json` comes) | Better Continents' biome legend, read by the game importer's rules (`BcBiomeMapImport`): its Expand World Data biomes become the project's EWD swatches and `biomemap_names.json`; custom colours for the game's biomes (and a legend that leaves some out) are recoloured to the palette by BC10's nearest-colour rule |
| the cfg's `[.. BetterContinents.AltBiomes]` section (`export.cfg`, a BC config), when no `altbiomes.json` comes | `Mode` (PlantedOnly above all), `Fixed Seed`, the multipliers, `Min Sector Thickness`, `Mean Sector Height`, `Fix Neighbour Check`, `Overrides` (text form) into the alt-biome options; keys at BC10's default are left to BetterWorlds; `Grid` is carried (a raw Better Continents config without it gets `WorldEdge`, as the game's importer does); the carried lines leave the kept cfg lines |
| `heightmap.png`'s tEXt record `BetterContinents` (a BC or BetterWorlds world export) | fills `Heightmap Amount` / `Sea Level Adjustment` when the cfg has none; a cfg that says other values keeps them, with a ⚠ note |
| `manifest.json`, `README.txt` (a world export folder) | skipped |
| `heatmap.png`, `coldmap.png`, `lavamap.png` (+ `Heatmap Scale` / `Coldmap Scale` in the cfg), `biomemap_names.json`, `expand_biomes*.yaml` / `expand_world*.yaml` / `expand_world_data.cfg` | the heat / cold / lava maps (placed like the heightmap, read by luminance, sent back unchanged unless painted over), the EWD legend, the EWD files |
| `.bcp` | shown as `not imported: studio preview only` (a baked layer is installed with the launcher, `bakes.md`) |
| `terrain_delta.png` | not read by the importer; use **Load from Game** |

Click **1-Click Upgrade to v13 & Open in Studio** or **Load As-Is (Keep Legacy v<n>)**. The upgrade changes only the version label. The raster is capped at **1024 px**
on its longest side (`RASTER_RES`): bigger maps are area-averaged (heights) or sampled (biomes), so the studio is not the way to move an existing 4096 px map.
Maps present and no layer file dropped means layers and paint strokes are cleared. The toast lists what was read, for example `Imported "<name>": config: export.cfg;
heightmap: heightmap.png (16-bit, 1024x1024, png-decoder); biomemap: biomemap.png (1024x1024, nearest-neighbour)`.

## Send to Game and Load from Game

Both live in the same panel: the **Send to Game** panel in the Project tab, and the modal opened by the nav button **Send to Game** on every page. **Load from Game** is
in the hub's panel only (other pages show a pointer to the Overview). The page must be served by the launcher; otherwise the panel shows `Start the launcher
(betterworlds.py) to send worlds straight into your mod manager profile.` and only **Download .zip instead** works.

| Panel element | Meaning |
|:--|:--|
| **Target (mod manager profile / game / server)** | drop-down grouped by kind (r2modman, Gale, Thunderstore Mod Manager, Steam / game folder, Dedicated server, Custom folder); entries read `<name> - BetterWorlds v<version>` or `<name> - BetterWorlds not installed`; the reload button re-scans |
| **Add a folder that is not listed...** | path to a profile or a `BepInEx/config/BetterWorlds` folder, button **Add** |
| **Destination** | `Templates for new worlds` (the global templates folder) or `World: <name> (modified <date>)` for each existing world folder |
| **Terrain maps** + **Raster size** | `heightmap.png`, `heightmap.cfg`, `biomemap.png` (plus the heat / cold / lava maps, `roughmap.png`, `biomemap_names.json` and Better Continents' maps with their legends when the project has them); ticked by default only when the project has a raster. The launcher removes an old `roughmap.png`, heat / cold / lava map, spawn / vegetation / paint / moss / terrain / forest map, exclusion mask (and `nospawns.png`) and their legends (into the backup folder, with a warning) when a new `heightmap.png` + `heightmap.cfg` arrive without them, and an old legend when its picture arrives without one: Load from Game first to keep a world's maps |
| **Terrain delta** | `terrain_delta.png`; shown only when the project has a delta layer |
| **Module files** | the module JSON files |
| **World size** (`world.json: radius, edge, layout`) | `world.json`; ticked by default for **Templates for new worlds**, with the hint `(radius <R> m + edge <E> m (<layout>); applies only to worlds created from these templates)`. For a world destination the box is unticked and disabled with `(not sent to a world: a world's size is fixed when it is created; world.json only goes into the templates)` |
| **Send to game** / **Download .zip instead** | install through the launcher / download the same files |

**Boss-altar warning.** Send to Game and Export Game Files check whether the game can place the boss altars and key locations in the design: Eikthyrnir,
GDKing, Bonemass, Dragonqueen, GoblinKing, Mistlands_DvergrBossEntrance1, FaderLocation, Vendor_BlackForest, Hildir_camp and the StartTemple. Each needs ground of its
biome, altitude and flatness inside the game's distance window from the centre (scaled by the world's layout ratio). An altar seeded with `forcePlacement` in the Locations
studio counts. The panel names each one that cannot place, with the reason (e.g. no Meadows within 400 m of the centre) and two fixes: paint that biome there, or seed the
altar. It is a warning only; the send goes ahead. Swamp painted over the sea is lifted to +18 m, but Bonemass wants 0 to 2 m, so a painted swamp never holds its altar;
seed it or dig the swamp low.

Templates versus world: templates are copied into every new world created from then on (BepInEx `[Worlds] AdoptTemplatesIntoNewWorlds`, default true) and never change an
existing world; a world destination writes into that world's folder, which exists only after the game loaded the world once. `world_layers.json` is only sent to a world.
`world.json` is the reverse: it is only sent to the templates, because a world's size is fixed when it is created. For a world destination the Studio leaves it out; the launcher would
refuse it with `a world's size is fixed when it is created; world.json only goes into the templates`.
The launcher writes atomically, copies any overwritten file to `_backup/<UTC stamp>/` inside the destination (10 kept) and returns warnings: BetterWorlds not installed in
the profile; a Better Continents world that ignores the terrain files; a world not in design mode (terrain/worldgen files apply on the next load only after
F7 > Utilities > Resume design / allow live worldgen edits); the templates notice; Valheim currently running. The result box shows `Installed <n> file(s) into <target>
(templates|world <key>).`, the written paths, the backup folder or `Nothing needed a backup.`, and the warnings. Failure shows `Nothing was installed: <error>` and the project is unchanged.

What is sent: `terrain_delta.png` goes out byte-identical when it came from the game and was not edited; an edited layer is re-encoded; if the cfg that travels with it has another
World Size or Edge Size it is resampled to cover the same ground (note `terrain_delta.png was resampled from World Size <a> / Edge <b> to <c> / <d> so it keeps covering the same
ground`); a baked delta no longer exists and is not sent. Paint strokes, world size, edge size and sea level reach the game only inside the maps.

**Apply live** (world destination only): after a successful install, if a Live Bridge token is saved and the game has that same world loaded, the panel offers **Apply live in the
running game**, which pushes the module JSON files through `/api/sync_all` (maps are read from disk by the game). Pasting the token there (**Connect**) saves it for the origin.
See `live-bridge.md`.

**Load from Game**: choose Target and Destination, **Load from game...**. The confirmation reads `Replace the current project? This loads <n> file(s) (...) from <label> and
replaces the modules of your current project[ and its terrain]. Ctrl+Z in the Overview undoes it.` with **Replace project** and **Cancel**. Everything is decoded before the
project changes, so a bad map leaves it as it was. `world.json` sets the project's radius and edge. Module files are converted with Y - 30; `lands.json` and `oceans_worldgen.json` are listed as
`not used by the studio (left untouched in the game)`; `heightmap.cfg` sets amount, sea level and where the heightmap sits (its size and edge only when there is no `world.json`); the maps become the raster (capped at 1024 px); `terrain_delta.png`
becomes the separate delta layer (original bytes kept); paint strokes are cleared when maps load; the project is named after the world or template. Since 0.11.2 it also
reads `heatmap.png` / `coldmap.png` / `lavamap.png` and their scales, `biomemap_names.json` (EWD colours in the biome map stay EWD biomes), the world's
`maps_worldgen.json` (read only: the launcher never installs it), Better Continents' spawn / vegetation / paint / moss / terrain / forest maps with their legends and the
exclusion mask (`no_spawns_mask.png` or `nospawns.png`), and the profile's Expand World Data files (the launcher sends them with the world, `GET /api/ewd` alone).
With the launcher installed inside a profile (`<profile>/BepInEx/plugins/<package>/Studio/`), that profile is the default target.

## Terrain delta layer

The in-game terrain brush saves `terrain_delta.png`; the Studio can load, show, edit, bake and send it. Format (also in `terrain.md`): 16-bit grey PNG, `(sample - 32768) * 0.01`
metres, covers the square `2 * (World Size + Edge Size)` with pixel centres on the square's edges, bilinear, zero outside, 2 to 8192 px per side; the Studio creates 4096 x 4096 (the game makes 8192 x 8192 on a world bigger than vanilla).
The game adds it after Lands and Mountains and before Oceans `(not yet tested in game)`.

| UI | Where |
|:--|:--|
| **Δ Terrain delta** overlay toggle | Overview ribbon, appears when a delta exists; orange/red raised, blue lowered, thin contour lines |
| **Δ Brush** tool | Overview toolbar; drag; the first stroke creates an empty 4096 x 4096 layer over the current World Size and Edge Size; one stroke is one undo step |
| card **Δ Terrain delta layer (terrain_delta.png: the in-game terrain brush)** | Project tab: status line, **Bake delta into heightmap**, **Remove delta layer**, Brush **Raise** / **Lower** / **Smooth**, **Radius** 100-3000 m (600), **Strength** 0.1-1 (0.5), **Paint on map** |

Raise and Lower add or remove `strength * 2` m at the centre per stamp (cosine falloff, a stamp every 25% of the radius); Smooth blends toward the local average by
`min(1, strength * 0.6)`. With a raster the preview height includes the delta (and so do the heights sampled for routes, towns and pins); without a raster the procedural
preview is not Valheim's terrain, so the delta is shown as shading only (`No heightmap raster: the procedural preview is not Valheim's noise, so the delta is NOT added to it...`).
**Bake delta into heightmap** needs a raster (`there is no terrain raster to bake it into`), adds the delta into the raster, removes the layer and is undoable
(toast `Baked the delta into the heightmap: <n> pixels changed (max <m> m). Ctrl+Z undoes it.`); send the maps afterwards. The delta lives in IndexedDB, not in the project JSON.
New World and **Reset Studio Project to Default Demo World** delete it.

## The 3D page

`world-preview-3d.html` renders the project terrain in WebGL (three.js, bundled) and is the Live Bridge client UI.

| Control | Meaning |
|:--|:--|
| **1. Valheim Live Unity Bridge** | badge `Offline`, `Token needed`, `Origin refused`, `Connected (menu)` or `Valheim Live`; token box (placeholder `paste the token from the game`) with **Connect** (an empty box forgets the token); **Teleport In-Game**; **Send Files In-Game** (module JSON through `/api/sync_all`); **Follow the in-game player** |
| **2. Camera Navigation Mode** | **Orbit (3rd Person)**: left-drag rotate, right-drag pan, wheel zoom, double-click terrain to move there. **Free Flight (WASD)**: click to capture the mouse (Esc releases), W/A/S/D, Space or E up, Q or C down, Shift = 4x speed. **Top-Down (ortho)**: north up, drag pans, wheel zooms. FOV 30-90 |
| **3. Terrain Elevation & Mesh** | Vertical Height Exaggeration 0.5-3.0 (1.35x), Mesh LOD 96-256 (192), **Show Wireframe Mesh**, **Rebuild Mesh** |
| **4. Ocean Surface & Sea Level** | water opacity, waves, elevated lakes |
| **5. 3D World Overlays & Markers** | altars/crypts/cairns, mountain crests, towns, routes, player beacon |
| bottom | **Center Reset**, **4K Screenshot** (3840 x 2160 PNG) |

Teleport sends the point under the cursor; it adds a height only when a heightmap raster is loaded (otherwise the game picks terrain + 2.5 m) and is disabled for 2.5 s afterwards
(the game refuses a second teleport within 2 s). The player beacon appears only when the game reports a player. The client uses `http://127.0.0.1:28989` (a constant in
`tools/live-bridge/live_bridge.js`), header `X-BetterWorlds-Token`, and polls `/api/status` every 2.5 s (backs off to 15 s, pauses when the tab is hidden). It needs
`[LiveBridge] Enabled = true` in the game. Endpoints, error codes and rules: `live-bridge.md`.

The terrain rebuilds when the world settings change (Better Continents' keys included) and when the project's terrain inputs change. A change this tab missed (another tab
changed a key or a roughness / game-terrain layer while it was hidden) is caught when the page is shown or focused again: it re-reads the saved world settings and
rebuilds if the terrain's state hash differs.

## Preview versus game

`sampleElevation` stacks, in studio metres: base (raster, else procedural) + paint-stroke heights (they travel in `heightmap.png`) -> mountains -> delta (raster only) -> river carve -> lakes -> baked layers -> polar removal. The first five follow the game's `GetBiomeHeight` postfix order, so a carved river shows on painted land.

| Part | Parity |
|:--|:--|
| Heightmap raster | same decode and bilinear sampling as the game; offline round trip through the real Lands decoders: 0.002-0.003 m at pixel centres, up to tens of metres at a few random points on steep texels because of the 1024 px cap |
| Mountains | line-by-line port of `MountainSet.Apply` with `CragNoise`; offline check against the real C# "MOUNTAINS MATCH" |
| Lakes | port of `LakeBowl.Target` with the game's clamps (radius 5..1000 m, water level studio 0..570, bed depth 1..60 m); "LAKES MATCH" |
| Layers (elevation, town, water) | port of `ShapeFillEngine.FillElevationCore`; "LAYERS MATCH" |
| Delta | same footprint, scale and bilinear sampling as the game's `TerrainDeltaLayer`; PNG reader/writer round-tripped against the real classes |
| Polar rings | `WorldBackdrop.polar` is a port of `PolarWorldgen.cs`: rings in metres scaled by the layout ratio `radius / 10000` (the ring is 12000 m in a vanilla world and 48000 m in a 40000 m world; the game does the same for a `"scaled"` layout), land of a removed pole blended to the -28 m floor (game Y) over 250 m; removed rims render as ocean; boiling red only past the Ashlands ring when Ashlands is present, not removed and `AshlandsWaterEnabled` is not false; ice tint only inside the Deep North ring when it is not removed; same rules on imported rasters; parity with the C# reported within 0.0002 m by the Oceans owner. The export does not apply polar removal (the game does, from its `oceans_worldgen.json` snapshot) |
| Procedural terrain (no raster) | **not** Valheim's noise: the Studio's own function from seed, continent, mountains and ridge settings. Never expected to match |
| Biomes without a biome raster | Studio heuristics (mountain above 120 m, swamp, plains, mistlands, forest bands) plus the polar rings; not the game's biome function |
| Rivers | the Rivers page draws the carved channel (JS twin of the game's carve, `river_carve.js`, 22 shared vectors) and the falls; rivers.json (thick = river, thin = stream, triangles = waterfalls) is an Overview overlay; only a lake loaded as dug in its world (`Excavated`, read-only) is dug in `sampleElevation` (radius up to 2000) |
| Not previewed | `lands.json` profile, the game's own water bodies and waterfalls, location placement, town buildings (preview-only), spawn/vegetation effects, roads' paint |

Rule for agents: trust the preview of imported or loaded rasters, mountains, lakes, layers, the delta and the polar rings; do not use the procedural terrain, its biomes or its
heights as game facts, and never send terrain maps built from it unless the user wants exactly that.

## Verify headlessly

Pages need a browser. Node 22+ and Chrome are enough (no packages): start `google-chrome-stable --headless=new --no-sandbox --allow-file-access-from-files
--remote-debugging-port=9333 --user-data-dir=<scratch dir> about:blank`, read `http://127.0.0.1:9333/json` for the page's `webSocketDebuggerUrl`, open a `WebSocket`, send
`Page.navigate` and `Runtime.evaluate` (`awaitPromise`, `returnByValue`). Never use a profile dir inside the repo.

| Check | Expression or command | Pass |
|:--|:--|:--|
| engine loaded | `BetterWorldsEngine.VERSION` | `"0.11.2"` |
| no script errors | collect `Runtime.exceptionThrown` and `console.error` after load | none |
| nav present | `!!document.getElementById('bw-universal-navbar')` and 13 `#bw-nav-menu a` | true, 13 |
| exports are well formed | `JSON.stringify(BetterWorldsEngine.GameExport.jsonFiles(ProjectStore.get(), WorldState.get()))` then `python3 -m json.tool` | parses; file names as listed above |
| world size | `GameExport.worldJson(WorldState.get())` | `{ WorldRadius, EdgeSize, Layout }`, clamped like the game (2000..100000, 50..2000); `GameExport.describeWorldSize(WorldState.get())` gives the one-line text; `buildFiles` and the hub's config bundle carry it, `jsonFiles` and the 3D page's bundle do not |
| no demo content | `Object.keys(GameExport.demoContent(ProjectStore.get())).length` | 0 for a real world |
| maps well formed | `await GameExport.heightmap(WorldState.get(), {resolution: 256})` | `info.bits === 16`; `cfg` has the four keys |
| datum | any exported `maxHeight`/`WaterLevel` equals the studio value + 30 | true |
| launcher reachable | `curl -s -H 'X-BetterWorlds-Launcher: 1' http://127.0.0.1:<port>/api/info` | `{"launcher": true, "version": "0.11.2"}` |
| syntax | `node --check tools/world_backdrop.js` | no output |
| EWD support loaded | `typeof BetterWorldsEWD === 'object' && typeof jsyaml === 'object'` (world_backdrop.js loads `ewd.js` and `lib/js-yaml.min.js` beside itself) | true |
| hazard maps | `(await GameExport.hazardMaps(WorldState.get(), {resolution: 256})).files.map(f => f.name)` | the maps the project has content for |
| EWD placement | `TerrainGenerator.displayBiome(x, z, TerrainGenerator.sampleElevation(x, z, WorldState.get()), WorldState.get())` | `{ label, gameDecides }` |

Load each page in turn: `index.html`, `painter.html`, `world-preview-3d.html` and the ten sub-studio pages (Rivers included) must load with no exception and with the nav control docked.
The session harnesses used for this release (page loads, nav and overlap probes, round trips against the real C# loaders and the real launcher) lived in a scratch directory and
are not in the repo. Do not hand-edit a PNG header to "fix" a map; produce maps with the Studio or the scripts in `terrain.md`.

## Gotchas

- **Vanilla layout on a big world:** the game keeps its Ashlands / Deep North rings at Valheim's 12 km, so on a 16.35 km world the Ashlands cover ~46 % of the disc (32.7 km:
  ~87 %). World settings show a red warning; use the scaled layout, or write a heat / cold map (which replaces the rings).
- **The game's lava is gone where I painted nothing:** the world's `lavamap.png` has no alpha (Better Continents', or one made in an image editor), so it decides
  everywhere, and the Studio keeps it so when it is loaded from the game. Make the parts that should keep the game's lava transparent in an image editor, or paint the
  lava again in a project without that map.

| Message or symptom | Cause and fix |
|:--|:--|
| `Start the launcher (betterworlds.py) to send worlds straight into your mod manager profile.` | page opened from `file://` or not served by the launcher; run `python tools/betterworlds.py` and use its address |
| `The launcher found no mod-manager profile, game or server folder.` | nothing auto-detected; add a folder (profile or `BepInEx/config/BetterWorlds`) |
| `BetterWorlds is not installed in this profile: the files are written, but nothing will read them until you install it.` | install the plugins in that profile |
| `Nothing was installed: <error>` | the launcher refused; `world '<key>' does not exist in this target (BetterWorlds creates a world's folder the first time the world is loaded)` means load the world once or send to the templates |
| `This launcher may not know terrain_delta.png yet (update betterworlds.py), or untick "Terrain delta" to send the rest.` | old launcher whitelist |
| `cannot reach the launcher (is betterworlds.py still running?)`, `the launcher did not answer in time` | launcher stopped or busy |
| `Browser storage is full: your latest edits are NOT saved. Export the project (Project tab) and clear old paint strokes.` | localStorage quota; **Save studio project (.json)**, clear strokes |
| `Browser storage is full: the edited terrain raster could not be saved (it stays in memory until you close this tab). Export heightmap.png now.` | IndexedDB quota; export the maps now |
| project missing or different between pages | different origin (host, port, Firefox `file://`); use one launcher address |
| `Cannot reach the game. Is Valheim running with [LiveBridge] Enabled = true?` | bridge off, game not running, or the game uses another port (the Studio only talks to 28989) |
| `Wrong or missing token. Copy the current token from the game (it changes every launch).` | stale token |
| `The game refused this page's origin. Open the studio from file:// or http://localhost.` | open the Studio on `localhost`/`127.0.0.1` |
| `World generation is locked while a world is loaded. Unlock live worldgen edits in the game (Utilities tab) or apply the files in the main menu.` | `mountains.json` and other worldgen files are refused while the world is loaded; see `worlds-and-multiplayer.md` |
| `Valheim refused the teleport: another teleport is still running, or the last one was less than 2 seconds ago. ...` | wait 2 s |
| painted biomes or sea level have no effect in game | they travel only in the maps; tick **Terrain maps** (or do not skip them in the zip) |
| Raise/Lower made land but the game shows ocean | sculpting changes heights only; paint a land biome over it |
| items you did not create appear in the game | the default demo world is in the project; New World or delete it. Export warns: `This export still contains DEMO content that came with the default world: ...` |
| sent terrain is softer than the original | the raster cap is 1024 px; leave **Terrain maps** off unless you edited terrain |
| I changed the radius and the existing world did not change | the size is fixed when a world is created. Send `world.json` to **Templates for new worlds** and create a new world |
| `a world's size is fixed when it is created; world.json only goes into the templates` | `world.json` was sent to a world destination; send it to the templates |
| big world looks coarse | the Studio raster is capped at 1024 px (196 m per pixel at 100000 m radius); lay the world out here and use a full-resolution heightmap for fine ground |
| tooltips that disagree with behaviour | **Rotate** says 90 degrees (button 90, key R 45); **Level Lasso** says +15m (it makes 35 m); the Utilities elevation field turns `0` into 65 (bug); "High Terrain Mode (Peaks > 1,000m)" only changes the procedural preview |
| `Box too small: drag a larger area`, `Nothing to undo`, `Clipboard is empty (Copy with Ctrl+C first)` | normal hints |

## Playbooks

All four assume the Studio is open through the launcher. Game effects are not yet tested in game.

### Playbook 1: draw a continent from scratch and send it to a new world

1. **New World**: name, seed, radius (10,000 m is the standard size; a bigger radius makes a bigger world, fixed once the world is created), baseline **Calm Deep Sea (-15m below sea level)**, archetype **Blank Ocean Canvas (Pure Clean Slate)**, **Create New World**.
2. Open **Painter Studio**. Shape land with **Biome Brush** (a land swatch makes land of at least +18 m that slopes down to the sea over the Coast width) and/or **Raise Terrain** (each stamp adds up to `8 * intensity` m at the centre;
   the first sculpt stroke creates the raster). After raising, paint a land biome over the area: the new biome raster starts as ocean under flat water. Refine with
   **Level to Target**, **Smooth Terrain**, **Lasso Fill**.
3. Back in the Overview add features (**+Mtn**, **+Town**, **+Route**, ...). A New World has no demo content.
4. **Project & Import / Export**, panel **Send to Game**: Target = your profile, Destination = `Templates for new worlds`, tick **Terrain maps** (automatic once a raster exists; tick it
   yourself if you only painted), Raster size 2048, **Module files** ticked, **Send to game**.
5. Read the result: `Installed <n> file(s) into <target> (templates).` and the warning `These are templates: they apply to worlds created from now on. Existing worlds keep their own copy.`
6. In the game create a new world; creating it snapshots the templates into its world folder. Not yet tested in game.

Verify: the written list holds `heightmap.png`, `heightmap.cfg`, `biomemap.png` and the module files; `heightmap.cfg` shows the expected `World Size`;
`GameExport.demoContent(ProjectStore.get())` is `{}`; reloading the hub keeps the terrain. Pitfalls: no raster and **Terrain maps** off means paint never arrives; the radius only reaches new worlds (`world.json` goes to the templates), so create the world after sending;
world-creation settings in `oceans.json` (polar removal) are frozen per world; `world_layers.json` is not sent to templates.

### Playbook 2: import a Better Continents export folder

1. **Import Project (v11-v13)**, **Choose World Folder (e.g. world2)** (the folder with `heightmap.png`, `biomemap.png`, `export.cfg`, optional JSON).
2. Check the detection badges (Heightmap, Biomemap, Config, Territories, Routes, Sites; `.bcp` is not imported).
3. **1-Click Upgrade to v13 & Open in Studio**.
4. Read the toast (`Imported "<name>": config: export.cfg; heightmap: ...`). The **Radius** badge shows the cfg's World Size.

Verify: `TerrainGenerator.importedMaps.hasHeight` is true and `width <= 1024`; `WorldState.get().worldSize` equals the cfg. Pitfalls: the 1024 px cap means the Studio is for inspection and
extension; to give an existing world its original full-resolution maps use `python tools/betterworlds.py --migrate <dir>` (`launcher-and-cli.md`). `Sea Level` in `export.cfg` is
ignored. Territories become towns, roads become routes with `y = 0`, sites become pins. A Better Continents world keeps running on the legacy plugin until upgraded (`better-continents.md`).
The same import takes `biomemap.txt` (EWD names, custom colours), the cfg's alt-biome keys, the heightmap's record, and the spawn / vegetation / paint / moss / terrain /
forest maps with their legends and the exclusion mask (also from `sources/`). A folder from the game's `bw_export` (`world-export.md`) imports the same way: its
`heightmap.cfg`, `world.json`, `biomemap_names.json`, `altbiomes.json` and maps by their standard names (`manifest.json` and `README.txt` are skipped).

### Playbook 3: round trip a world (Load from Game, edit, Send back to the same design-mode world)

1. In the game: load the world once so its folder exists; for terrain files to apply, put it in design mode (`worlds-and-multiplayer.md`). Optionally set `[LiveBridge] Enabled = true`.
2. **Send to Game** panel: choose Target and Destination `World: <name> (modified ...)`; **Load from game...**; read the confirmation; **Replace project**.
3. Edit modules, paint or the delta.
4. Send again to the same Destination. Leave **Terrain maps** unticked unless you changed terrain; keep **Terrain delta** and **Module files** ticked; **Send to game**.
5. Read the Warnings. If that world is running and a token is saved, **Apply live in the running game** pushes the module files.

Verify: `Installed <n> file(s) into <target> (world <key>)` plus a backup folder (`_backup/<stamp>/`); `GET /api/world?target=<id>&dest=world:<key>` (header `X-BetterWorlds-Launcher: 1`) shows
your edits; **Load from game...** again shows them. Pitfalls: Load replaces the whole project; paint strokes are cleared on load; `lands.json` and `oceans_worldgen.json` are never
touched; a world not in design mode applies worldgen files on the next load only after Resume design; heights written as 0 mean "snap to terrain" only when the project had no raster.

### Playbook 4: edit a world's delta layer and bake it

Case A, a purely procedural world (no `heightmap.png` in its folder): do not bake. There is no raster to bake into, and creating one from the Studio's procedural preview would replace
the game terrain with the Studio's noise. **Load from game...** (brings `terrain_delta.png` if the in-game brush made one), **Δ Brush** (the delta shows as shading), then Send with
**Terrain maps** unticked and **Terrain delta** ticked.

Case B, a world with a heightmap: **Load from game...** (raster and delta; note `this world has a heightmap AND a delta: the delta stays separate...`), edit with **Δ Brush**,
**Bake delta into heightmap**, then Send with **Terrain maps** ticked (the delta is gone and not sent).

Verify: `TerrainGenerator.deltaStats()` (`minM`, `maxM`, `changedPct`) before baking; `TerrainGenerator.deltaLayer === null` after; the panel summary `Will send:` lists `terrain_delta.png`
(Case A) or the three maps without it (Case B). Pitfalls: baking is lossy against a 4096 px game heightmap; strength 1 adds 2 m per stamp, so strokes accumulate (clamp about +-327 m);
New World deletes the delta; keep the PNG you sent as the backup because the delta is not in the project file.
