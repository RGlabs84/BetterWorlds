# BetterWorlds 0.12.0: User Guide and How-To

BetterWorlds changes how a Valheim world is generated, and lets you reshape it while you play. You design a world in a browser
(the **Studio**), send it to the game with one click, then keep tweaking it inside the game (the **F7 Studio**, Menus v2.1), with other players
connected if you want. BetterWorlds is the successor to Better Continents and carries full Better Continents 0.12.0 parity on Valheim 1.0.32, so this
guide is also for people moving over from it. This guide is for players, world builders and server operators. It does not assume you read code.

> **Back up your worlds first.** BetterWorlds changes terrain, trees, rocks and locations. Copy the world's `.db` and `.fwl` files before you
> use it on a save you care about.

> **Verified in Valheim 1.0.32 (client):** BetterWorlds 0.12.0 has been verified in-game (`29/29` automated client checks passing on the
> `BWShowcase` world: realistic 5-octave alpine mountains, `CarveBasin` closed alpine lakes, 38 m animated waterfalls, Ashlands Anywhere and
> Deep North Anywhere with patched GPU shaders, Expand World Data 1.86 compatibility via `BetterWorlds.Compat.dll`, and the in-game F7 Studio).
> Dedicated-server multi-client sessions, huge (`>16 km`) worlds, baked towns, and live dungeon resets still have sections marked "not yet
> tested in game" — try those on a throwaway world first.

> **Compatibility rule.** New worldgen features apply to worlds **created with 0.11.2 or later** (and 0.12.0 alpine mountains, `CarveBasin`
> lakes, and GPU pole shaders apply to new or design-mode worlds). A server and all its players must run **0.12.0** (enforced by both
> BetterWorlds' profile gate and ServerSync).

## 1. What BetterWorlds is

BetterWorlds is a set of fourteen BepInEx plugins, one BepInEx preloader compatibility patcher (`patchers/BetterWorlds.Compat.dll`), and a
browser-based Studio. It is the successor to Better Continents. It reads Better Continents' heightmap and biome-map PNG files, and brings over
what Better Continents did: very large worlds, alt biomes, baked towns, big maps, location pins, GPU pole shader relocation, ServerSync, and more.

| Component | What it does |
|:--|:--|
| **Compat Patcher** (`patchers/BetterWorlds.Compat.dll`) | BepInEx preloader patcher: claims snow-paint and polar weather hooks early, supplies Valheim 1.0.30+ soft-reference/dictionary shims, and expands `Heightmap.s_tempBiomeWeights` (`InitOnly` stripped, length 32) so Expand World Data 1.86+ mixed biomes never crash on Valheim 1.0.32. |
| **Director** | Core: per-world settings, world size (up to a radius of 100 km), big maps, the alt-biome engine, the **F7** window (Menus v2.1), design mode, multiplayer map transfer, ServerSync config locking, GPU `PoleShaderSwap` / `PoleShaderRegions` (Ashlands & Deep North Anywhere), BiomeUpgrade host adapter, public APIs (`WorldApi`, `WorldRegionShader.API`, `BiomeApi`), the optional Live Bridge, world export/import, and Better Continents' ground maps. |
| **Lands** | A global elevation profile, imported heightmaps and biome maps (up to 16,384 px), Expand World Data biomes on the biome map, Better Continents' terrain keys and noise, and three in-game brushes. |
| **Mountains** | Realistic 5-octave ridged-multifractal alpine mountain ranges with domain-warped peaks, arêtes, cirques, talus aprons, and automatic alpine biome/snow transitions. |
| **Lakes** | Real-water lakes at any height with `CarveBasin` closed worldgen rock bowls, rivers, streams, and multi-metre animated waterfalls with foam, mist, sound, and plunge pools, plus optional digging and draining. |
| **Oceans** | Ocean currents and tides (turned by the season and raised by storms), Ashlands and Deep North options, heat/cold/lava maps, and removing a pole entirely. |
| **Weather** | Forced weather and wind, moving storm cells and weather tracks, Devastating Storms and seasons. |
| **Routes** | Roads built into world generation, and roads carved into the ground you have loaded. |
| **Towns** | Settlements built from blueprint files, with guards or a hostile garrison. |
| **Locations** | Forced placement of locations (boss altars, dungeons), location pins from a picture, skipping the game's default locations, an optional placement filter, Better Continents' location exclusion mask, and cairn pins. |
| **Vegetation** | Tree density, treeline, grove zones, Better Continents' vegetation map and a clear brush. |
| **Spawns** | Creature spawn rate, sanctuary and apex zones, high-ground relaxation, Better Continents' spawn map. |
| **Bakes** | BetterBakes: whole towns held as world data, drawn and solid on every client. |
| **Dungeons** | BetterDungeons: dungeons that reset every few hours when nobody is inside (tombstones kept), dungeons with creatures and chests of your own, a crypt placed at a spot you choose. Not yet tested in game. |
| **Caves** | A reserved placeholder. It does nothing yet. |

**BetterDungeons** has not been tested in a running game yet (section 6.16).

### New in 0.12.0

0.12.0 reaches full Better Continents 0.12.0 parity on Valheim 1.0.32 and closes the gap between the Web Studio and in-game worlds:

* **Realistic 5-octave alpine mountains** (section 6.2): BetterMountains spine ranges now synthesize layered ridged-multifractal peaks,
  arêtes, cirques, talus aprons, and crisp alpine snow/biome transitions instead of smooth rounded hills.
* **Closed alpine lakes & animated waterfalls** (section 6.3): BetterLakes adds `CarveBasin` (*Carve closed natural basin at worldgen*),
  fixed elevated lake shading/lighting, and multi-metre animated waterfalls with mist, foam, sound, and plunge pools.
* **Ashlands Anywhere & Deep North Anywhere** (sections 6.4 and 6.17): real GPU shader relocation (`[Poles] Pole Shader Swap (experimental)`
  and `Pole Shader Regions`) moves Valheim's compiled-in Ashlands and Deep North terrain/object shaders to wherever you painted those biomes,
  or scales them on stretched worlds, with `bw_poles` and `bw_poleshader` diagnostics.
* **Preloader patcher & Expand World Data 1.86 stability** (sections 2 and 6.18): ships `patchers/BetterWorlds.Compat.dll` (early pole
  claims, Valheim 1.0.30+ shims, `Heightmap.s_tempBiomeWeights` expansion) plus `ModCompat130` (`ZoneSystem.PlaceVegetation(Vector2s)`
  bridge) and BiomeUpgrade host support for adding **The Wastes** or other custom EWD biomes to played worlds.
* **ServerSync, cross-mod APIs & Menus v2.1** (sections 5 and 7): ServerSync admin config locking (`[Sync] Lock Configuration`), public
  `WorldApi` v1 / `WorldRegionShader.API` v1 / `BiomeApi`, and the Menus v2.1 in-game F7 Studio.

### What is preview only or not implemented

The Studio previews some things that the game does not do. These are labelled in the Studio pages and listed here so you do not plan around
them:

* Town **building layouts** (the lot editor) are a preview. The game lays out its own two rows of lots along a street.
* Cairn markers in Locations are **map pins** on the minimap only. No cairn object is built.
* Ocean **flotsam** does not exist in the game. Waterfalls do exist, but only on streams (section 6.3).
* Route **bridges** are a local preview only (a few boxes only you can see). Real bridges do not exist: a road simply has a gap
  where it meets water.
* **Baking your own buildings** in the game is not in this release (section 6.15). Better Continents still does that in its own worlds.
* The Studio's own terrain (the one it draws when you have not imported a heightmap) is a procedural preview. It is not Valheim's real
  terrain, so heights you see there are approximate.
* Several Studio sliders only drive the preview. For example, the ocean **Thermal Sea Edge** and **Polar Wave Calmness** sliders, the
  town lot editor, the canopy legend on the vegetation page, and the "Twin Tree Deduplication" switch have no effect in the game. (Worlds
  created with 0.11.2 or later keep twin trees out by themselves; that is a world rule, not this switch: section 6.19.)

### Two layers of control

1. **Global templates**: files in `BepInEx/config/BetterWorlds/`. A **new** world copies them once.
2. **World folder**: `BepInEx/config/BetterWorlds/worlds/<name>_<id>/`. Each world uses its own copy from then on, so changing the
   templates later never changes a world that already exists.

Terrain-related settings are locked in a world unless **design mode** is on (chapter 5). One setting is different: the **size** of the
world is chosen when the world is created and never changes afterwards, not even in design mode (section 6.12).

A few files shape ground or draw a town, so only a **new** world takes them from the templates: the size (`world.json`), the roads built
into world generation (`roads.json`), the rivers (`rivers.json`), the road-clearing mask (`clearmask.clear`) and a baked town
(`placements.bcp`). A world that already exists never takes them from the templates, not even with **Adopt global templates**. If you
want one in an existing world, put the file in that world's folder by hand while the game is closed (section 5.9).

## 2. Install

You need Valheim (Steam) and a way to run BepInEx mods. **The Studio also needs Python 3.8 or newer** ([python.org](https://www.python.org/); on
Windows tick "Add python.exe to PATH"). The mod itself does not. The release zip holds the mod's `plugins` folder and the Studio in a
separate `Studio` folder (section 2.4).

### 2.1 With a mod manager

BetterWorlds' dependencies are **BepInExPack_Valheim 5.4.2360** and **JsonDotNET 13.0.4**. A mod manager installs both for you.

| Mod manager | Steps |
|:--|:--|
| **Gale** | Choose Valheim and a profile (or create one). Install BetterWorlds into it. Start the game from Gale. |
| **r2modman** | Select the Valheim profile, install BetterWorlds, start the game from r2modman. |
| **Thunderstore Mod Manager** | Same: select the profile, install, start from the manager. |

The exact menu wording of these apps is theirs and can change. If you have the release zip instead of a mod-site entry, use the
manager's option to install from a local file.

Start the game once. The folder `BepInEx/config/BetterWorlds/` is created inside the **profile** (not in the Steam game folder). Press
**F7** in game to open the F7 Studio.

> **Note:** Gale and r2modman give each profile its own `BepInEx` folder. The Studio's Send to Game button (chapter 4) finds these profiles
> for you.

### 2.2 Manual install

1. Install BepInExPack_Valheim 5.4.2360 into your Valheim folder.
2. Install Newtonsoft.Json 13.0.x as a BepInEx plugin dependency (the JsonDotNET package does this in a mod manager; placing it by hand
   is unverified here).
3. Unzip the BetterWorlds release. Copy the contents of its `plugins` folder to `BepInEx/plugins/BetterWorlds/` (all fourteen DLLs belong
   together) and copy `patchers/BetterWorlds.Compat.dll` to `BepInEx/patchers/BetterWorlds/`.
4. Start Valheim once and check that `BepInEx/config/BetterWorlds/` exists.

### 2.3 Dedicated server

1. Install the Valheim dedicated server and BepInExPack_Valheim into the server folder, and start the server with the BepInEx start
   script from that package.
2. Put the same fourteen DLLs, plus the JsonDotNET dependency, in the server's `BepInEx/plugins/` folder, and put `BetterWorlds.Compat.dll`
   in the server's `BepInEx/patchers/` folder.
3. Install the same BetterWorlds version on every client. The world's files only need to be on the server; clients receive the maps and
   settings when they join (chapter 7). If the world paints Expand World Data biomes, the server and every client also need Expand World
   Data (section 6.18).
4. Put your design files in the server's `BepInEx/config/BetterWorlds/` (see section 4.7) **before the server first starts the world**.

The Studio does not run on a headless server. Run it on your own PC and copy the files (section 4.7).

> **A dedicated server creates a new world from the templates by itself.** The first time the server starts with a world name that has no
> save, BetterWorlds makes a new BetterWorlds world and fills it from the templates **as they are at that moment**. So put every
> template in place first: `world.json` (the size), `roads.json`, `rivers.json`, `clearmask.clear`, a baked town (`placements.bcp`),
> the maps and the module files. A world that exists never takes the size, the roads, the rivers or the baked town from the templates
> afterwards. The new world starts in **design mode**, and the server has no screen: an **admin** joins from a game and presses **F7 >
> Utilities & Layers > Finish design** when the world is ready (section 5.3). Until then the world can be changed by admins. Not yet
> tested in game.

### 2.4 Where the Studio is

The Studio is not a mod file. It is the `Studio` folder of the release. A mod manager puts it in the mod's own folder in your profile:
`BepInEx/plugins/RavenIronStudios-BetterWorlds/Studio`. Gale and r2modman can open the profile folder for you.

1. Install Python 3.8 or newer if you do not have it.
2. Open the `Studio` folder.
3. Start the launcher:

| System | Command |
|:--|:--|
| Linux or macOS | `./betterworlds` or `python3 betterworlds.py` |
| Windows | double-click `betterworlds.bat`, or run `.\betterworlds.ps1` in PowerShell |

The launcher serves the Studio on your own computer only (`localhost`, first free port from 8080) and opens it in your browser. Leave its
window open while you use the Studio. If `./betterworlds` is not allowed to run, use `python3 betterworlds.py`.

Python 3.8 or newer is needed for the launcher. No extra packages are needed. Without it the launcher stops with `Python 3 (3.8 or newer)
is required to run the BetterWorlds Studio launcher, and none was found.` and the download address. Without Python you can still open
`Studio/index.html` directly (section 4.1); everything but **Send to Game** and **Load from Game** works.

When the Studio sits inside a mod manager profile, the launcher offers that profile first in **Send to Game**. It keeps its own settings
outside the Studio folder, so updating the mod does not lose them.

The full source, the Studio included, is also in the release as `BetterWorlds-source.zip`.

## 3. The two-tier workflow at a glance

1. **Install** BetterWorlds in a profile and start the game once (chapter 2).
2. **Design in the Studio** (chapter 4): start a **New World** (this is where you choose the world's size, up to a radius of 100 km), import
   or sculpt terrain, paint biomes and alt biomes, add mountains, lakes, rivers, roads, towns and so on.
3. **Send to Game**: pick your profile and a destination.
    * **Templates for new worlds** if you want a brand-new world to start from this design. This is the way to get what is new in 0.11.2:
      only a world created with 0.11.2 or later uses it.
    * A **World** that already exists, to change it. A world made before 0.11.2 keeps its terrain and does not use the new settings and
      maps.
4. **Create or load the world.** A brand-new world starts in **design mode**. (A dedicated server creates it by itself the first time it
   starts the world name; have every template in place before then, chapter 2.3.)
5. **Tweak in game** with the F7 Studio: brushes for terrain and biomes, mountain and lake tabs, roads, towns, spawns. Edits apply live
   and the zones they touch are regenerated, so trees, rocks and locations re-spawn on the new ground. Players connected to your world see
   the changes live.
6. **Load from Game** (optional): pull the world, including your in-game tweaks, back into the Studio. To start from a world you only
   have as a save, export it in game first (`bw_export`, section 6.21).
7. **Finish design** (F7 > Utilities & Layers) when the world is ready to play. Terrain is then locked again, because changing it live
   under finished builds makes buildings float. **Resume design** unlocks it if you need to change it later.

The rest of this guide explains each step.

## 4. The Studio (in the browser)

### 4.1 Opening it

Run the launcher (section 2.4) and open the address it prints, for example `http://localhost:8080/index.html`.

| How you open it | What works |
|:--|:--|
| Through the launcher | Everything, including **Send to Game** and **Load from Game**. |
| Double-clicking `Studio/index.html` (a `file://` page) | Editing, import, every download and the 3D preview. **Send to Game** and **Load from Game** do not work; use **Download .zip instead**. |

Your project is stored in your browser, separately for each address. `localhost:8080` and `127.0.0.1:8080` are different, and so are
different ports. Always open the Studio through the same launcher address. In Firefox, always use the launcher. Private windows or
"clear site data on exit" make the project vanish on reload; save a studio project file before you close.

### 4.2 Pages and navigation

The **hub** (`index.html`, "BetterWorlds Studio") has four tabs: **Master World Overview**, **9 Visual Submodule Studios**, **Shape & Layer
Utilities** and **Project & Import / Export**, plus a link **Dedicated World Painter** for sculpting heights and painting biomes.

On every page the **Studio** menu (a drop-down button that shows the current page) lists all pages: Overview, Lands (painter), Mountains,
Lakes, Rivers, Oceans, Locations, Routes, Towns, Vegetation, Spawns, Weather and 3D World. The **Send to Game** button sits next to it. Choosing
a page saves your project first.

All pages share one project, so an edit in one page shows in the others. Each page has its own zoom pill (wheel zoom around the cursor; pan
with middle-drag, Alt+drag, Shift+drag or Space+drag).

### 4.3 Starting a new world

Click **New World** (header, toolbar or the Project tab). The **Create New World** window has:

* **WORLD NAME** and **WORLD SEED** (dice buttons roll random ones).
* **WORLD RADIUS**: how big the world is, in metres from the centre to where the land starts to drop away. The list holds six
  sizes, from `10,000 m radius (20 km wide - Standard Valheim)` (the default) through 16,350 m, 24,500 m, 32,764 m and 65,000 m to
  `100,000 m radius (200 km wide - the maximum)`. Under it, **or type a radius (m)** takes any value from 2,000 to 100,000.
* **EDGE SIZE (m)**: the width of the ocean edge past the radius, 50 to 2,000 m (500 by default). The land drops into the ocean over this
  distance.
* **OCEAN BASELINE ELEVATION**: Calm Deep Sea (default), Shallow Shoals & Lagoons, or Elevated Continental Shelf.
* **CHOOSE STARTER ARCHETYPE**: Blank Ocean Canvas, Procedural Archipelago, Pangea & Mountain Spines, Polar North & Boiling Ashlands, or
  Frontier Kingdoms & Royal Roads.

The previous project is replaced (Ctrl+Z in the Overview undoes it). A browser with no saved project starts with a demo world; the
export warns you if demo items are still in the project, so delete them or start a New World.

> **Important:** the radius you choose here is the size the world has when you **create it in the game**, and it cannot be changed after
> that. Section 6.12 explains what that means, what a big world costs, and what is not yet tested in game.

The Studio keeps your radius and edge together as the world's size and sends them in the file `world.json` (section 4.8). After the world
exists you can still change them in the sidebar (**Custom World Radius (m)**, **Edge Size (m)**, and **Layout**: `scaled` by default,
`vanilla` only moves the edge), but they only reach the game through the templates, for worlds created afterwards.

Keep the `scaled` layout on a world bigger than the standard size. With `vanilla`, the game's Ashlands ring stays where it is in a standard
world, so the Ashlands cover the whole outer world. The Studio shows a red warning with the share of the world it takes.

### 4.4 The Overview map

Toolbar tools: **Pan (H)**, **Select/Move (V)**, **Lasso (L)**, **Box (M)**, **Paint (B)**, **Δ Brush**, **Palette**, and place tools
**+Mtn, +Lake, +Route, +Current, +Storm, +Town, +Cairn**. Also **Cut / Copy / Paste** (Ctrl+X, Ctrl+C, Ctrl+V), **Rotate (R)**, **Del**,
**Undo / Redo** (Ctrl+Z, Ctrl+Y; 60 steps), and **F** to fit the view. Lasso and Box select everything inside, including the terrain
under it, and moving the selection moves the land with it.

The paint brush paints biomes and water; its palette also holds the 32 alt biomes (section 6.13), the biomes of Expand World Data and
**Game decides (EWD)** (section 6.18). One drag is one stroke and one undo step. Paint reaches the game only through the biome map and
heightmap files, so tick **Terrain maps** when you send (section 4.8).

Some water swatches also write a hazard map (section 6.17):

| Swatch | What it writes |
|:--|:--|
| **Boiling Hot Ocean (Ashlands)** | Sea, plus Ashlands heat in `heatmap.png`. (Before 0.11.2 it only lowered the land into plain sea, so it acted as an eraser.) |
| **Polar Ice Ocean**, **Pack Ice** | Sea, plus Deep North cold in `coldmap.png`. |
| **Lava Crust** | Ashlands ground, plus lava in `lavamap.png` and heat in `heatmap.png`. |
| **River Channel**, **Inland Lake** | A trench or a pit. The biome under it stays the land's biome (no more inland Ocean), and a lake pit is at most 30 m deep. |

Painting land over the sea makes dry land at least 18 m above the water that slopes down to the sea floor over the **Coast width** (painter card **Coast Width**, or the
palette pop-over; default 140 m, a gentle beach; 0 gives the old sheer wall). On the Studio's own terrain, low ground under land paint rises to meet it, so a ridge you raised
joins the painted land without a step. Mountain paint over the sea ramps the same way, much steeper. On an imported heightmap, paint lifts only the sea floor.
Because painted land holds at least +18 m, the **Lower** tool digs a lake hollow only in ground you raised higher; on flat painted land, dig the bowl in the game
(F7 > Lakes > **Excavate bowl & rim**).

### 4.5 The ten pages

Each page edits one kind of data and has its own **Export** and **Import** buttons. Exports are ordinary browser downloads. Heights in
the files are game Y (sea level = 30); the Studio shows metres above sea level and adds 30 on export.

| Page | Edits | Exports |
|:--|:--|:--|
| **Mountains** | Ranges of spine points | `mountains.json` |
| **Lakes** | Real-water lakes, their outlets and drainage | `lakes.json` |
| **Rivers** | Rivers and streams, with waterfalls where a stream drops | `rivers.json` |
| **Oceans** | Current streams, tides, Ashlands and Deep North options | `oceans.json` |
| **Locations** | Forced locations, location pins, skipping the default locations, filters, cairn pins | `better_locations_config.json` |
| **Routes** | Roads as waypoint lists | `roads.json` (roads built into world generation) or `routes.json` (roads carved into loaded ground) |
| **Towns** | Town circles and flags | `towns.json` |
| **Vegetation** | Density, treeline, grove zones | `vegetation.json` |
| **Spawns** | Ecology switches, peaks, sanctuary, zones | `better_spawns_config.json` |
| **Weather** | Wind corridors, storm cells, wind and weather lock, Devastating Storms, seasons | `weather.json` |

Things to know about the pages:

* **Mountains**: peak sliders stop at 570 m above sea (game Y 600), because the game clamps every peak to game Y 50 to 600. Use **Corridor
  Width**, **Ridge Sharpness**, and **Rock Cragginess** to tune the 5-octave alpine synthesis (section 6.2). The 3D elevation inspector
  previews ridge slopes and profiles.
* **Lakes**: **Water Level** is in metres above sea; the export adds 30. Tick **Carve closed natural basin at worldgen** (`CarveBasin`) so
  the terrain generator carves a sealed rock bowl with an unbroken rim around elevated tarns, and tick **Enable River Outlet & Waterfall** to
  attach an animated outlet waterfall/stream (section 6.3). The preview of a lake's shape is approximate: the game fills the real basin the
  ground makes.
* **Rivers**: draw a river or a stream point by point, from its source to its mouth, and give it a width. The page can trace a path
  downhill and fit the bed heights, and it checks the file as you work. Streams need a bed height on their points (section 6.3).
* **Oceans**: the checkboxes **Remove Ashlands (True Ocean)** and **Remove Deep North (True Ocean)** are world-creation settings (chapter
  6). **Season/storm currents** and **Storm Surge** control the weather link (section 6.4). **Thermal Sea Edge**, **Polar Wave Calmness**,
  **Flotsam & driftage (preview only)** and **Drift lines (in-game debug gizmos only)** do nothing useful in the game, and the page says so.
* **Locations**: the slope filter (**Enable Slope Stability Filter (opt-in)**) is off by default. Prefab names are checked against the real
  Valheim location list; an unknown name makes the export ask whether to leave it out. **Draw Line Between Map Pins** is a preview only.
  The page also holds the location-count setting for big worlds (section 6.8), the **start position** editor (section 4.14) and the
  painter for the **location exclusion mask** (section 4.15).
* **Routes**: the checkbox **Let the game snap heights to its real terrain (exports y = 0)** is ticked by default when you have no real
  heightmap loaded. That is the right choice then, because the Studio's own terrain is only a preview. The page can import roads from a
  game file, from Uncharted Odyssey or from VALtima; the **+ town streets** switch (off by default) also brings in a town's streets.
* **Towns**: **Settlement Radius** is 30 to 150 m. The whole "Blueprints & Lots (preview only - not exported)" section is a preview.
* **Vegetation**: the treeline switch **Enable treeline (trees stop above this elevation)** is off by default so that an export leaves
  vanilla tree heights alone. The page also paints Better Continents' **vegetation map** (section 4.15).
* **Spawns**: **Unclamp Mountain Peak Altitudes**, **Peaceful Center Sanctuary** and **Deep Wilderness Scaling** are off by default.
  Custom zones have three types: sanctuary, peaks, apex. The page also paints Better Continents' **spawn map** (section 4.15).
* **Weather**: **Force a constant wind everywhere** is off by default, which exports "natural wind". Weather presets marked with a lock
  also lock one weather type everywhere; choose **Unlocked** in **Weather Override** to undo it. The dashed ring on a storm cell is only a
  preview of its drift; the exported position is its position at world time 0. A weather track needs at least two points; a shorter one
  is marked "(needs 2)" and is not exported. The page also has **Devastating Storms** and **Seasons** panels (section 6.5).

### 4.6 Command-line tools

If you prefer scripts, ten small tools in the sub-folders of `Studio` write presets and inspect files without a browser, for example
`python3 Studio/mountain-builder/mountain_cli.py create-preset --output mountains.json`. Run any with `--help`. Their presets differ from the
Studio's preset buttons. Notable behaviour: the locations tool leaves the slope filter off unless you pass `filter --stability`, and the
spawns and locations tools write into the first BetterWorlds config folder they can find (or the current folder) unless you pass
`--config`. New in 0.11.2: `python3 Studio/location-studio/locations_cli.py start --x <x> --z <z>` sets the start position in
`heightmap.cfg` (`start --off` removes it, `--cfg <file>` names the file). It warns about a point outside the world.

### 4.7 Export, and getting files into the game by hand

The **Project & Import / Export** tab has a card **Export Game Files**.

* **Raster size** for the terrain maps: 1024, 2048 (default) or 4096 (slow, 32 MB).
* **Export ALL game files (.zip)** gives you one zip with the module files (including `roads.json` and `rivers.json` when you drew
  any), the world's size (`world.json`), plus `heightmap.png`, `heightmap.cfg`, `biomemap.png`, and `terrain_delta.png` if there is a
  delta layer. When the project has them, it also holds `biomemap_names.json` (Expand World Data biomes), the heat, cold and lava maps,
  `roughmap.png`, `noisestack.json`, and Better Continents' spawn, vegetation, paint, moss, terrain and forest maps, the exclusion mask
  and their legends. Each of these is written only when the design has content for it.
* Single downloads for each file, a **Config bundle**, and **Save studio project (.json)** (the Studio's own save, not read by the game).

To use the files by hand, extract them into `BepInEx/config/BetterWorlds/` (for new worlds) or into
`BepInEx/config/BetterWorlds/worlds/<name>_<id>/` (for one existing world). Keep the file names exactly. The exception is `world.json`: it
belongs in `BepInEx/config/BetterWorlds/` only, because a world's size is fixed when the world is created. Never put or edit a
`world.json` inside an existing world's folder: the size is part of how that world's save is read. `roads.json`, `rivers.json`,
`clearmask.clear` and a baked town (`placements.bcp`) are also taken only by a new world from the templates.

For a server you do not run on your own PC, copy the files into the server's same folders with your usual file-transfer tool.

What each export does to heights: +30 from Studio to game Y; mountain heights are clamped to game Y 50 to 600; route, town and pin
heights are sampled from the Studio's terrain only if a real heightmap is loaded, otherwise they are written as 0, which the game reads as
"use the real terrain here".

### 4.8 Send to Game

Needs the launcher. Use the **Send to Game** button on any page, or the panel in the Project tab.

1. **Target (mod manager profile / game / server)**: pick your profile. Entries read `<name> - BetterWorlds v<version>` or
   `<name> - BetterWorlds not installed`. The refresh button looks for profiles again.
2. If your folder is not listed, open **Add a folder that is not listed...**, type the path of a profile (or a `BepInEx/config/BetterWorlds`
   folder), and press **Add**.
3. **Destination**: **Templates for new worlds**, or `World: <name>` for each world folder that already exists in that profile (the game
   creates a world's folder the first time the world is loaded).
4. Tick what to send: **Terrain maps** (heightmap.png + heightmap.cfg + biomemap.png, plus the heat, cold and lava maps, `roughmap.png`,
   `biomemap_names.json` and Better Continents' maps when the project has them) with a **Raster size**; **Terrain delta**
   (`terrain_delta.png`, the in-game terrain brush layer, only shown when there is one); **Module files**; **World size** (`world.json`:
   radius, edge, layout). **World size** is ticked for **Templates for new worlds**, with a hint such as `(radius 40,000 m + edge 500 m
   (scaled); applies only to worlds created from these templates)`. For a world it is unticked and greyed out with the hint `(not sent to a
   world: a world's size is fixed when it is created; world.json only goes into the templates)`.
5. Press **Send to game**. The result shows the files written, the backup folder (`Previous files were backed up to ...`), and warnings.
   Before that, the panel warns when the game could not place a boss altar or another key location in your design (Eikthyr, the Elder,
   Bonemass, Moder, Yagluth, the Queen, Fader, Haldor, Hildir, the start temple): it names each one, says why (for example "no Meadows
   within 400 m of the centre"), and offers the two fixes: paint that biome there, or seed the altar in the Locations page. It never stops
   the send. **Export Game Files** shows the same warning.
   **Download .zip instead** works without the launcher.

Safety: only fixed BetterWorlds file names are written, always inside the profile's BetterWorlds folder. Anything that gets overwritten is
copied first to a `_backup` folder (the last 10 are kept), and files are written atomically. The launcher only listens on your own
computer.

**Old maps a new design does not have are removed.** When you send a complete design (`heightmap.png` with `heightmap.cfg`, or a noise
stack with `heightmap.cfg`), the launcher removes the old maps in that folder that belong to the previous design and that this one does not
send: the heat, cold, lava and rough maps, an old `noisestack.json`, Better Continents' spawn, vegetation, paint, moss, terrain and forest
maps, the exclusion mask and their legends. A new `biomemap.png` without its own `biomemap_names.json` removes the old one too. Each
removed file is in the backup folder, and the result says what went, for example `Removed heatmap.png: a heat, cold or lava map belongs to
the design it was made with ...`. To keep a world's maps in your design, press **Load from Game** first (section 4.9).

What the destinations mean:

* **Templates**: copied into every world you create from now on. Existing worlds are not touched. This is the only place the world's
  size can go: a new world takes it once, when it is created.
* **A world** in design mode: a running game picks the files up live. Outside design mode, runtime files (weather, spawns and so on) apply
  on the next load, and terrain files only apply after **Resume design** (or the unlock) and a reload. A world still owned by Better
  Continents ignores terrain files until it is upgraded (chapter 8). The launcher shows a warning for each case.

Tick **Terrain maps** if you painted biomes or changed the sea level without importing a heightmap. If you did not import or sculpt a
heightmap, the maps would be the Studio's preview terrain, so the Studio leaves **Terrain maps** off by default; send them only if you
intend that preview to be the world. The world's size does not need the maps: it travels in `world.json`.

A world's size is refused for an existing world. If anything tries to install `world.json` into a world's folder, the launcher stops with
`a world's size is fixed when it is created; world.json only goes into the templates`, and writes nothing.

> **Not yet tested in game:** the game-side reaction to Send to Game (live apply in design mode, adoption by new worlds).

Command-line equivalent: `python3 betterworlds.py --list-targets`, then
`python3 betterworlds.py --install my-export.zip --target "My Profile" --world "World Name"` (leave `--world` out for templates).
`--add-target <folder>` remembers a folder that was not found.

### 4.9 Load from Game

In the Send to Game panel on the hub, choose the same target and destination and press **Load from game...**. The Studio shows what it will
read and asks **Replace the current project?** (**Replace project** or **Cancel**). Ctrl+Z in the Overview undoes it.

* Module files are converted back from game Y (minus 30).
* The world's size (`world.json`) sets the Studio's world radius and edge. Loading it does not change the game world; it only copies the
  numbers into your project.
* `heightmap.png` and `biomemap.png` become the Studio's terrain. The Studio keeps at most 1024 pixels on the longest side, so a bigger
  game heightmap is reduced and sending it back is not byte-identical. Leave **Terrain maps** off when you only changed modules.
* `terrain_delta.png` becomes the separate delta layer.
* A world's own alt-biome files (`altbiomemap.png` and `altbiomemap.txt`) are kept as they are and shown in the preview, unless you paint
  over them.
* `biomemap_names.json` and the profile's Expand World Data files come in with the biome map, so Expand World Data biomes keep their
  names (section 6.18).
* The heat, cold, lava and rough maps, the alpha of `heightmap.png`, the forest map, `noisestack.json`, and Better Continents' spawn,
  vegetation, paint, moss and terrain maps, the exclusion mask and their legends become Studio layers. A layer you do not touch goes back
  to the game byte for byte.
* Every line of `heightmap.cfg` comes in. The Better Continents keys fill their card (section 4.14); lines the Studio has no control for
  (for example High Terrain or Location Pin Grid) are kept and written back unchanged. Before 0.11.2 they were lost.
* The world's `maps_worldgen.json` is read but never sent back. It tells the Studio whether the world was created with 0.11.2 or later;
  for an older world the Studio notes that the new terrain keys and maps will be ignored there.
* Files the Studio does not model (`lands.json`, `oceans_worldgen.json`, a baked town) are left alone in the game.

### 4.10 Import

**Import Project (v11-v13)** reads a world folder or files: heightmap, biome map, `.cfg`, module JSON files and Better Continents exports.
Drop a folder or use **Choose World Folder** or **Choose Files**. For an older (v11 or v12) folder the importer offers **1-Click Upgrade to
v13 & Open in Studio** or **Load As-Is**. That button only changes the Studio project's version label; it never invents lakes, roads or
layers, and it is not the in-game Better Continents upgrade (chapter 8).

A Better Continents export or project folder, or a folder made by `bw_export` (section 6.21), now brings in more:

* its `biomemap.txt` legend: a biome map in its own colours is converted to BetterWorlds' colours, and its Expand World Data biomes go into
  `biomemap_names.json`;
* the alt-biome settings in its cfg go into the alt-biome options (a Better Continents export plants its alt biomes only, Mode
  PlantedOnly);
* the heightmap's own record of the Heightmap Amount and Sea Level Adjustment it was exported for fills those keys when the cfg lacks
  them, and the Studio warns when the cfg disagrees;
* the Better Continents maps, also from its `sources/` folder.

### 4.11 Terrain delta layer

The in-game terrain brush (chapter 5) saves its edits as `terrain_delta.png`. In the Studio, the **Δ Terrain delta layer** card shows its
size and range, and has **Bake delta into heightmap**, **Remove delta layer**, and a brush (Raise, Lower, Smooth). With a real
heightmap loaded, the delta is added into the preview. Without one, it is shown as shading and contour lines and still sent.

### 4.12 3D preview and the Live Bridge

The **3D World** page shows a WebGL preview. It can also talk to a running game over the **Live Bridge**, a local connection that is off
by default:

1. In the game's BepInEx config `com.wubarrk.betterworlds.cfg`, set `[LiveBridge] Enabled = true` and restart the game.
2. In game, F7 > Utilities & Layers shows a **Token** with a **Copy** button (it changes every launch). It is also in
   `BepInEx/config/BetterWorlds/live_bridge_token.txt`.
3. Paste the token into the 3D page and press **Connect**. The badge changes from `Offline` or `Token needed` to `Connected` or
   `Valheim Live`.

With it you can **Teleport In-Game**, **Send Files In-Game** (module JSON files only) and **Follow the in-game player**. After sending to a
world folder, an "Apply live?" box can push the module files into the running game. Map files are never sent over the bridge; the game
reads them from disk. The Studio always connects to port 28989; if you change the port in the game config, the Studio cannot reach it.

### 4.13 What the launcher can install, and `--migrate`

The launcher (`betterworlds.py`) writes only fixed BetterWorlds file names, and 0.11.0 and 0.11.2 added several. Besides the module files,
it now installs and reads:

| Files | What they are |
|:--|:--|
| `world.json` | The world's size. Templates only. |
| `roads.json`, `rivers.json`, `clearmask.clear` | Roads built into world generation, rivers and streams, and the mask that keeps vegetation off. Taken by new worlds only. |
| `altbiomes.json`, `altbiomemap.png`, `altbiomemap.txt` | Alt-biome options, and an alt-biome overlay with its legend (section 6.13). |
| `heightmap-fine.png`, `forestmap.png` | Extra height detail and the forest map (section 6.14). |
| `heatmap.png`, `coldmap.png`, `lavamap.png` | The heat, cold and lava maps (section 6.17). |
| `biomemap_names.json` | The Expand World Data biomes of `biomemap.png` (section 6.18). |
| `roughmap.png`, `noisestack.json` | Better Continents' rough map and noise stack (sections 6.19 and 6.20). |
| `spawnmap.png`, `vegetationmap.png`, `paintmap.png`, `terrainmap.png` and their `.txt` legends; `mossmap.png`; `no_spawns_mask.png` (or `nospawns.png`) | Better Continents' maps (section 6.19). |
| `locationmap.png`, `locationmap.txt` | Location pins and their legend (section 6.8). |
| `placements.bcp` | A baked town (section 6.15). It may go into the templates or into an existing world. |

`maps_worldgen.json` (the rules a world was created with) is read by **Load from Game**, but the launcher never installs it.

Installing a new `heightmap.png` without a `heightmap-fine.png` removes the old fine file from that destination (the old one is backed up
and the launcher says so), because a fine file belongs to exactly one heightmap. The same goes for the other maps of an old design
(section 4.8).

**`--migrate`** moves a Better Continents or VALtima world folder over: run `python3 betterworlds.py --migrate <folder>`. It copies the
heightmap, fine heights, biome map, forest map, location map and legend, the heat, cold, lava and rough maps and any baked town it finds,
copies the old settings file (`export.cfg`, or `valtima-bc.cfg` from VALtima) to `heightmap.cfg`, writes `world.json` from its World Size
and Edge Size, and turns `Skip Default Locations` into the skipped-locations setting. Since 0.11.2 it follows the same rules as the game's
import (section 6.21): it also takes Better Continents' spawn, vegetation, paint, moss and terrain maps with their legends and the exclusion
mask (also from the folder's `sources/`), the cold map with its Coldmap Scale, the `biomemap.txt` legend (its Expand World Data biomes go into
`biomemap_names.json`, and a biome map in other colours is recoloured), the alt-biome keys (into `altbiomes.json`) and the heightmap's own
record of its amount and sea level. Recolouring a large biome map takes a few minutes. It never overwrites a file that is already there, and
it prints what it did.
A world made by a Better Continents older than 0.10 gets the `vanilla` layout, the others `scaled` (section 6.12). It does not convert
lakes, roads, layers or weather. The command line tools all read a world's size from the `world.json` next to the file you give them
(or accept `--world-radius` and `--edge-size`), and warn about coordinates outside the world.

### 4.14 Better Continents keys and the start position

The hub's **Master World Overview** tab has a card **Better Continents Keys (heightmap.cfg)** on the right, after the generation card. It
holds Better Continents 10's own `heightmap.cfg` keys, with its names and ranges (section 6.19 lists them all).

1. Change a key with its control. The keys come in groups: Heightmap, Only with Override All off, Shape, Biomes and Forest. Hover a
   control for what it does.
2. **Map Edge Drop-off** is a choice of three: **BetterWorlds' edge (not written)**, **On: Better Continents' rim drop (= true)** and
   **Off: no edge (= false)**.
3. A key is written to `heightmap.cfg` only when it differs from its default. The badge counts the keys that will be written, and
   **Defaults** puts every key back.
4. Open **heightmap.cfg: every key and what the game does with it** to see each line the export writes, marked **the game reads it**,
   **ignored** (with the reason, for example "new worlds only" or "only with Override All off") or **kept** (a line from a loaded world the
   Studio has no control for; it goes back unchanged).

The terrain keys apply to worlds created with 0.11.2 or later; an older world ignores them, and the card warns when the project came from
such a world. The forest keys work in every world. With **Heightmap Override All** off the preview is approximate: it shows the game's own
biome terrain over your heights, but not the game's rivers or the Ashlands' lava terraces. The preview of **Biome precision** stays on the
64 m zone grid.

**Start position.** The same card sets where new players arrive (the start temple):

1. Tick **Override Start Position**.
2. Type **X / Y (m)** (X is metres east of the centre, Y metres north), or press **Pick on map** and click the map (Esc cancels).
3. A gold star marks the spot. **Clear** lets the game choose again.

Pick dry land: the game places the temple there without its own checks, and the card warns when the spot is under water or outside the
world. The start is placed when a world is created, so it needs a new world. The Locations page has the same fields and picker. The keys
written are `Override Start Position`, `Start Position X` and `Start Position Y`.

### 4.15 The map painters

Better Continents' maps each have a painter, on the page where the thing they control lives:

| Map | File(s) | Where you paint it |
|:--|:--|:--|
| Spawn map | `spawnmap.png` + `spawnmap.txt` | **Spawns** page |
| Vegetation map | `vegetationmap.png` + `vegetationmap.txt` | **Vegetation** page |
| Location exclusion mask | `no_spawns_mask.png` | **Locations** page |
| Paint map | `paintmap.png` + `paintmap.txt` | Painter, tool **🖍️ Paint Map** |
| Moss map | `mossmap.png` | Painter, tool **🌿 Moss Map** |
| Terrain map | `terrainmap.png` + `terrainmap.txt` | Painter, tool **🧱 Terrain Map** |
| Forest map | `forestmap.png` | Painter, tool **🌳 Forest Map** |
| Heat, cold and lava maps | `heatmap.png`, `coldmap.png`, `lavamap.png` | Painter, **🔥 Heat Brush**, **❄️ Cold Brush**, **🌋 Lava Brush** (section 6.17) |
| Roughness and game terrain | `roughmap.png`, the alpha of `heightmap.png` | Painter, **🪨 Roughness** and **🌄 Game Terrain** (section 6.19) |

How to paint one of the first seven:

1. Open the map's card (in the Painter, the card **Paint, Moss, Terrain & Forest Maps**).
2. Press **🖌 Paint on map** (in the Painter, pick the tool instead). Choose **Paint**, **Erase** or **Fill the whole map**.
3. For a map with a legend, pick an entry, or add one with the **Add** form: a colour plus what it means (for example `+Boar, -Neck`
   on a spawn map, a ground or an Expand World Data biome on a terrain map).
4. Paint. The overlay shows the map. The Painter's brush size and strength are in **Brush Dynamics**; the other pages have their own
   radius slider on the card.

You can also write the legend in Better Continents' own words: open **Legend file ...**, type, and press **Apply**. The card checks each
line as you type and offers a **Fix** where it can. Write colours as `RRGGBB`, without `#`: Better Continents reads a line that starts with
`#` as a comment. **No legend file** goes back to the map's default meaning. Each card also has a download button for the map, **🧹 Strokes**
(removes your strokes) and **✖ Remove map**; Ctrl+Z undoes them.

These maps travel with the terrain maps (Export ALL, Send to Game with **Terrain maps** ticked) and come back with Load from Game. The
spawn, vegetation, paint, moss and terrain maps and the mask apply to worlds created with 0.11.2 or later; the forest map applies to every
world. Section 6.19 explains what each map does in the game and its legend.

## 5. In game: the F7 Studio and design mode

### 5.1 Opening the F7 Studio

Press **F7** to open "BetterWorlds Studio - Live World Builder". The window has one tab per module plus **Utilities & Layers**. Switch
tabs with **PageUp** and **PageDown** (only while no text field has focus). While the window is open your mouse cursor is free.

**Hold Left Alt** to aim: the cursor locks again, you can move and look, and the crosshair tools and brushes work. Release it to click in
the window again. Typing in a Studio field blocks the game's movement and hotkeys while you type.

The strip at the top of every tab reads `World: <name> | Pos: (x, z) Alt: y m | <authority> | Worldgen: <frozen|UNLOCKED|menu>`.
**Authority** is "Read-only (not host/admin)", "Host/Authority" or "Admin". The footer has **Rebuild Loaded Terrain**.

| Key | Default | Setting |
|:--|:--|:--|
| Open or close the F7 Studio | **F7** | `[Studio] ToggleKey` |
| Previous or next tab | **PageUp** / **PageDown** | `TabPrevKey`, `TabNextKey` |
| Aim with the window open | **Left Alt** | `AimKey` |
| Local sculpt brush | **U** (hold) | `LocalSculptKey` |
| World terrain brush | **H** (hold) | `WorldTerrainBrushKey` |
| Biome brush | **O** (hold) | `BiomeBrushKey` |
| Show or hide the export status box | **F10** (only while `[Export] Hud` is on) | `[Export] Hud Hotkey` |

The Studio keys are in `BepInEx/config/com.wubarrk.betterworlds.cfg` and the brush keys in
`BepInEx/config/com.wubarrk.betterworlds.lands.cfg`, section `[Studio]`. The log warns if a key clashes with Valheim.

**Better Continents on F7 too.** Better Continents 10 opens its export window on F7 as well while its Hud is on. If both mods are installed
and both use the key, BetterWorlds says so once: a message at the top left, `F7 opens Better Continents' export window too: see the
studio's top line.`, a line in the Studio and one in the log. Change `[Studio] ToggleKey` in `com.wubarrk.betterworlds.cfg`, or Window
Hotkey (or Hud) in the Export section of `BetterContinents.cfg`.

### 5.2 Who can edit

| You are | You can edit |
|:--|:--|
| Single player, host, or on a dedicated server | Everything. |
| An admin on someone else's server | Only while the world is in design mode. Your edits are uploaded to the server, which checks and applies them. |
| A regular player on someone else's server | Nothing; the tabs show read-only copies. |

A refused action shows "Admin/host only: <action>" on screen.

### 5.3 Design mode

Design mode lets you change terrain, biomes, mountains, lakes and the ocean poles in a running world, live, with other players
connected. Outside design mode those settings are locked, because changing them under a world that has trees, rocks and buildings leaves
things floating or buried.

| World | Design mode when it loads |
|:--|:--|
| A brand-new world | **On** |
| A world made before 0.11.0 (it has a save but no BetterWorlds folder yet) | Off |
| A Better Continents world | Off, and it cannot be turned on (chapter 8) |
| A player's game on someone else's server | Whatever the server says |

Go to **F7 > Utilities & Layers**, the **Design mode** box. **Finish design** locks the world; **Resume design** unlocks it. Only the host
or an admin can press them, and the change is sent to every connected player. On a **dedicated server** this is how design mode ends: the
server makes a new world in design mode (chapter 2.3), and an admin joins from a game and presses **Finish design** when it is ready. When design mode is on and other (non-admin) players are
connected, a strip reminds you: "**World is still in design mode**: other players are connected and every edit changes their world live."

Without design mode you can still unlock terrain editing for one session: tick **Allow live worldgen edits this session (unsafe: placed
trees, rocks and buildings will not follow terrain changes)** in the same tab, then use **Apply to this world now** in the module tab. That
reshapes loaded terrain only; it does not move existing trees, rocks, buildings or locations.

### 5.4 What happens after an edit

In design mode each edit goes through the same steps on the machine that runs the world (the host or dedicated server):

1. The changed files are sent to connected players.
2. The biome grid is rebuilt around the edit.
3. The terrain is rebuilt around the edit.
4. **Zone regeneration**: for an edit with a bounded area (a brush stroke, one mountain range, one lake), the affected 64 m zones are reset
   and the game re-spawns their natural objects (trees, rocks, spawners, locations) on the new ground.

An edit is described by the areas it touches, so a long river or a road network is a normal edit: only the ground under it is rebuilt and
only those zones are regenerated. Roads and rivers do not rebuild the biome grid. A **global** edit (the profile sliders, a new heightmap,
or anything covering more than 400 zones) rebuilds the terrain and then **asks**
whether to regenerate the objects (section 5.6). In a big world every whole-world edit is global, and rebuilding the biome grid pauses the
game: the F7 Studio says so first (`Rebuilding biomes... the game pauses for a moment.`, for a few seconds, or `...on a world this big for 10 to
60 seconds.`), and after the first rebuild how long the last one took. Edits are grouped: a rebuild starts about a third of a second after you stop, so a long
brush stroke is one rebuild.

The panel's **Last result** line shows progress and the outcome, for example `biome grid rebuilt, 40 terrain chunk(s) rebuilt, 12 zone(s)
queued for regeneration`. A stage that fails or times out stops the process, and nothing is regenerated on stale terrain; the line starts
with `FAILED:`.

A change to the Better Continents keys in `heightmap.cfg`, to `roughmap.png` or to the noise stack is a whole-world edit too.

**Debug Reset Command** (Better Continents' setting, new in 0.11.2). `[DesignMode] Debug Reset Command` in `com.wubarrk.betterworlds.cfg`
is empty by default, and design mode regenerates zones itself as described above. If you write a console command there (for example
another mod's zone reset), it runs instead of every zone regeneration design mode would do, on the machine that runs the world. Then the
protection in section 5.5 is up to that command.

### 5.5 What is protected

Zone regeneration never removes what players built or what a baked town holds. Zones that contain player builds, wards, beds, portals,
tombstones or baked buildings are **skipped**,
and so are zones next to them and zones that share a location with them. Boss altars and other locations are re-placed at their registered
spot, not added or removed. If an edit would change terrain under protected zones, a card first warns you (next section), because the
buildings there will not move: "terrain there changes but nothing is regenerated, so builds may float or sink."

If a placed location no longer fits the new ground, the default is to leave its zone alone. The regeneration panel also offers **Move it
inside its zone** and **Place it anyway**.

### 5.6 Confirmation cards

Two cards can appear in the Studio on every tab, and as a one-line reminder at the top of the screen when the window is closed.

**This edit reaches player builds.** Shown before the edit is applied when the area includes protected zones. It lists the zone centres.
Tick **I understand: the terrain there changes and the builds may float or sink**, then press **Apply the edit**; or press **Cancel the
edit**. On the host, cancelling does not undo the file already written, only the live change.

> **Warning:** while this card is open, every later edit waits behind it. Answer it.

**The terrain was rebuilt. The objects (trees, rocks, spawners) were not touched.** Shown after a global edit. Choose:

| Button | Effect |
|:--|:--|
| **Rebuild terrain only (done)** (default) | Nothing is regenerated. |
| **Regenerate loaded zones only** | Only zones currently loaded. |
| **Regenerate the whole world** / **Regenerate the whole area** | Every generated zone in the area, after you tick the confirmation box. Zones with player builds are still skipped. |

The card shows an estimate (zones, objects, rough time). On a server with many players it can take longer.

### 5.7 The brushes

Hold **Left Alt** with the window open to aim, then hold the brush key. Enabling one brush switches the other two off. Edits are saved a
moment after you let go (about 0.8 s) and then applied.

**World terrain brush** (**F7 > Lands & Heights**, section "6. World terrain brush (design mode)"). Design mode only. Tick **Enable world
terrain brush (hold [H] while aiming)**. Pick a mode: **Raise**, **Lower**, **Flatten**, **Smooth**. **Brush Radius** is 8 to 150 m
(default 40); **Strength** 0.5 to 30 m/s (default 6). For Flatten, set **Flatten to** (absolute game Y, default 35) or press **Use aimed
height**. A coloured ring shows the radius: green raise, red lower, blue flatten, yellow smooth. The edits are stored on top of the
terrain in `terrain_delta.png` (steps of 1 cm, up to about 327 m either way) and never touch your heightmap. The button **Apply one step
at the aimed point** applies a single step without holding the key.

**Biome brush** (section "7. Biome brush (design mode)"). Design mode only. Tick **Enable biome brush (hold [O] while aiming)**, pick a
biome (Meadows, BlackForest, Swamp, Mountain, Plains, Mistlands, AshLands, DeepNorth, Ocean) or **Erase** (give the biome back to the game),
set **Brush Radius** (12 to 400 m, default 60), then hold **O**. The first stroke on a world without a biome map creates a blank one.
Painting never changes a height. Vegetation, spawns, locations, weather and the ground texture follow the new biome after zone
regeneration.

The biome brush paints the 32 **alt biomes** too (section 6.13): they are in its biome list. **Erase alt biomes only**
removes just the alt-biome planting and leaves the base biome. On a biome map bigger than 8,192 px (held as compressed tiles, section 6.14)
the brush is switched off and says so: edit that map in the Studio.

With **Expand World Data** installed, the brush also lists its biomes under **Expand World Data (<n>)**, plus **Game decides (EWD)**,
which paints black so that Expand World Data's own rules pick the biome there (section 6.18).

**Local touch-up sculptor** (section "5. Local touch-up sculptor (this zone only, like a hoe)"). Works with design mode off, on a frozen
world, host or admin only. It writes into each zone's terrain data, the same kind of change a hoe makes, and goes beyond the hoe's usual
8 m limit. Tick **Enable local sculpt brush (hold [U] while aiming at the ground)**; modes **Raise**, **Lower**, **Level**, **Smooth**;
**Brush Radius** 4 to 64 m (default 16); **Strength** 0.5 to 20 m/s (default 4).

On a big world each pixel of the brush layers is large (`terrain_delta.png` is 8192 x 8192 pixels, 24.5 m a pixel at a radius of 100 km; a new
`biomemap.png` is at most 6144 x 6144, about 33 m a pixel there), and a stroke edits at least a pixel and a half. The tab says so, for example
`One pixel of terrain_delta.png is 24.5 m on this world, so a stroke edits a radius of at least 37 m.`, and the ring in the game shows the real
radius. For fine work on a big world use the local sculptor.

> **Not yet tested in game:** the world brush, biome brush (including alt biomes), the delta layer, live rebuilds and zone regeneration in design mode.

### 5.8 Utilities & Layers

This tab has the world profile, design mode, shapes and layers, project import, the Live Bridge and the Better Continents upgrade.

**World Profile (per-world configuration).** Shows `Profile: <key> | <kind> | worldgen frozen|worldgen UNLOCKED`, and under it the world's
size: `World size: radius <R> m + edge <E> m (<layout>)`, and a grey `Sectors:` line for a large world. The size is read only; nothing in this tab changes it
(section 6.12). At the main menu the tab says what a new world would get (`New worlds: radius <R> m + edge <E> m (<layout>) ...`).

* **Adopt global templates** copies the current global templates over this world's files (the old ones are kept as `.bak` files). It
  takes effect the next time the world loads. It never changes the world's size, and it does not bring roads, rivers, the clearing
  mask or a baked town either: only a new world takes those.
* **Reset world to vanilla** moves this world's settings files into a `_reset_backup_<time>` folder (nothing is deleted) and makes the
  world vanilla the next time it loads. It never changes the world's size.
* Neither button changes the rules the world was created with (`maps_worldgen.json`): a world made before 0.11.2 stays one, and a newer
  world keeps the 0.11.2 rules.

**Shapes and layers.** Build a closed outline with **Add Player Position**, **Add Point at Crosshair (aim with Left Alt)**, **Undo Point**,
**Clear Points** and **Close Loop**. Choose a **Fill Mode**:

| Fill Mode | Effect |
|:--|:--|
| **Elevation** | Levels to a **Target Height** (0 to 180 m, sea level = 30), with a **Feather Skirt** and **Strength**. |
| **Ground paint** | Paints Cobblestone, Dirt Trail, Cultivated or Natural Reset. |
| **Clear foliage** | Removes loaded trees, bushes, logs and rocks. This cannot be undone. |
| **Town pad** | Clears foliage, levels and paves. Terrain and paving can be unbaked; foliage cannot. |
| **Cleared field** | Clears foliage and cultivates the ground. It does not protect against monsters. |

Name the layer (up to 48 characters) and press **Execute Fill & Add Layer**. Rows below list each layer with **Bake** / **Unbake**,
**Forget** and reorder buttons, plus **Bake All Layers**, **Unbake All (restore what layers changed)** and **Save**. Layers belong to one
world, are saved in that world's folder, and only the host can change them.

**Baked town and ground lines.** When the world has a baked town, the tab shows the layer (how many records and zones) and the state of
the roads, the maps and the ground paint. A **Baked** tab shows the same layer, the layers it kept, and buttons for the same dry-run
and confirm steps as the console (section 6.15). If the world-size patches failed, a line says so.

**Import project / studio bundle.** Type or **Scan for projects and bundles**, **Select** an entry and press **Import**. Everything
importable goes to the global templates; for the current world use **Adopt global templates** afterwards. A project's world size
(`world.json`, or one made from its `heightmap.cfg`) goes to the templates too, and the report says it applies to new worlds only. The scan
also finds Better Continents exports and the folders `bw_export` writes. The console command `bw_import` does the same import, also on a
dedicated server (section 6.21).

**Export.** The F7 Studio has an **Export** tab, after Utilities & Layers, that turns the loaded world into a project folder (section
6.21).

### 5.9 Where your files live

```
BepInEx/config/BetterWorlds/                    global templates (the Studio's exports go here)
BepInEx/config/BetterWorlds/worlds/<name>_<id>/ the world folder: this world's own copy
BepInEx/config/BetterWorlds/projects/<world>/   world exports made by bw_export (section 6.21)
BepInEx/config/BetterWorlds/seed/               .bwworld cache files imported when the game starts (section 5.10)
```

A world's folder also holds `maps_worldgen.json`, written once when the world is first loaded. It records whether the world was created
with 0.11.2 or later, and so which of the new rules it follows. Leave it alone: copying one into another world would change how that
world's terrain is made.

Editing a template changes only worlds you create afterwards. To change one existing world, edit the file in its world folder (a
terrain file takes effect with design mode on, or at the next load otherwise). Each overwrite keeps the previous version as a `.bak`
file. The exception is `world.json`, the world's size: a new world copies it from the templates once and then never lets anything change
it (section 6.12). `BepInEx/config/BetterWorlds/legacy_bc_exports/` holds copies left by the Better Continents upgrade. `roads.json`, `rivers.json`,
`clearmask.clear` and a baked town (`placements.bcp`) behave like `world.json`: a new world takes them from the templates once. To give
an existing world one of them, close the game, copy the file into the world's folder, and start the world in design mode (only zones that
are not made yet get the new ground; design mode can regenerate the rest).

### 5.10 Console commands new in 0.11.2

Open the console with F5. Admin-only commands typed by an admin on a client now run on the dedicated server and the answer comes back to
the admin's console: `bw_pins`, `bw_zonesreset`, `bw_dungeon`, `bw_ground_bench` and `bw_import`. (Before 0.11.2, `bw_pins`,
`bw_zonesreset` and `bw_dungeon` ran on the admin's own game instead.) Commands with a `server` word (`bw_export`, `bw_twins`, `bw_cache`) send themselves to the server that way.

| Command | What it does | Who |
|:--|:--|:--|
| `bw_export [size] [options]` | Exports the loaded world as a project folder (section 6.21). `bw_export help` lists the options; `status`, `cancel`; `server <options>` runs it on a dedicated server. `bw_savepreset` does the same. | Anyone the server allows (`[Export] Allow Export`); `server`: admins |
| `bw_import list`, `presets`, `<number>`, `newest`, `<folder>`, `status` | Imports a Better Continents export, project or preset, or a BetterWorlds project, into the templates (section 6.21). With no word it prints help. | Host, single player, main menu; an admin on a dedicated server |
| `bw_twins [radius]`, `bw_twins remove [radius]`, `bw_twins remove confirm [radius]` | Counts vegetation twins; shows what a removal would delete; removes them (section 6.19). `bw_twins server ...` runs it on the server. | Removal: where the world runs; admins on a server |
| `bw_pins locs` | How many of each location the world has, and a warning for each boss it has none of. | Host, single player, admin |
| `bw_pins bosses`, `bw_pins show [names]`, `bw_pins hide [names]` | Pins the boss altars, or the locations whose names start with the words, on your own map (not saved); `hide` takes them off. | Single player or the host (a dedicated server has no map) |
| `bw_ground` | The world's paint, moss and terrain maps and its biome precision. | Anyone |
| `bw_ground_bench [zones per side] [x z]` | Times biome precision and the ground maps on the terrain around a point (section 6.19). | Host, single player, admin |
| `bw_noise info [full]`, `bw_noise reload` | The world's noise stack; `reload` reads it again in design mode (section 6.20). | Host, single player, admin |
| `bw_cache export [world]`, `bw_cache import <file or folder>`, `bw_cache list`, `bw_cache server export` | A `.bwworld` file of a world's maps that fills a player's download cache before they join (section 7.1). | Anyone; `server`: admins |
| `bw_altbiomes info`, `show [filter]`, `hide`, `export`, `overrides`, `rebuild`, and the edit words | Better Continents' alt-biome words (section 6.13). | Edits: design mode |
| `bw_maps info` | The world's maps and the `heightmap.cfg` keys in effect. | Anyone |
| `bw_poles` | Reports pole-fix claims (`BetterWorldsClaims` / `BetterContinentsClaims`), stretched world rings, and active pole owners. | Anyone |
| `bw_poleshader` | Reports GPU `PoleShaderSwap` and `PoleShaderRegions` status, patched bundles/shaders, and any active region overrides. | Anyone |
| `bw_minimap clouds`, `bw_minimap scr [size]` | Turns the large map's clouds off and on; saves the large map as a PNG. | Your own game |

When Better Continents is not installed, its names work too: `bc_export`, `bc_import`, `bc_twins` and `bc_cache`.

**`bw_cache`, for big worlds.** A first join to a big world can download a lot of map data (section 7.1). To spare players that wait:

1. In the world, run `bw_cache export` (a dedicated server's admin runs `bw_cache server export`, and the file is written on the server).
   The file goes to the game's save-data folder under `BetterWorlds/cache-files`.
2. Hand the `.bwworld` file out. Each player runs `bw_cache import <file>` once, or drops the file into `BepInEx/config/BetterWorlds/seed/`
   (a `.bwworld` anywhere under `BepInEx/plugins` works too, so a modpack can ship one). It is imported when the game starts.

The file only fills the player's download cache (every map in it is checked, and what the cache holds already is kept); it changes no
world and no setting. When the player joins, the maps found in the cache are not downloaded again. Better Continents' own `.bcworld` files
are refused, with the reason: they hold a settings package, not the maps.

Open each tab with F7. Settings save about a second after your last change. Two things apply to every tab:

* New worlds copy the global templates once. To influence a **new** world, put the file in `BepInEx/config/BetterWorlds/` **before** you
  create the world.
* Most module settings (weather, spawns, ocean currents) apply live at any time. Terrain-related settings follow design mode.

### 6.1 Lands (tab "Lands & Heights")

Lands controls the overall shape of the terrain.

* **Elevation profile**: **Elevation Presets** (**Archipelago**, **Highlands**, **Lowlands**, **Deep Fjords**, **Massive Peaks**) or the
  four **Profile Sliders**: **Sea Level Offset** (-60 to 60 m), **Height Scale** (0.25 to 2.75x), **Base Elevation Shift** (-100 to 150 m),
  **Mountain Peak Boost** (0.25 to 3x). At the main menu the sliders edit the template. In a design-mode world the profile is applied
  about 0.6 s after you stop, as a global edit (rebuild, then the regeneration offer). Without design mode, press **Apply to this world
  now** after unlocking, or **Save as template for new worlds**.
* **Imported maps**: `heightmap.png` with `heightmap.cfg`, and `biomemap.png`, are read from the world folder at load and frozen with the
  world. A heightmap is 16-bit grayscale ideally. A colour picture is read as its **brightness**, the way Better Continents reads it,
  not as its red channel (a grey picture reads exactly as before). A 16-bit colour biome map is rounded to 8 bits. Pictures up to
  16,384 px across are accepted (section 6.14). The maps cover a square of side 2 x (World Size + Edge Size) centred on the world, so they
  must be made for the size of the world they go into. If `heightmap.cfg` has no World Size or Edge Size line, the world's own size is
  used. If it has both `Heightmap Amount` and `Default Heightmap Amount`, `Heightmap Amount` wins. On a big world each pixel is large: at
  16,384 px a world of 100,000 m radius gets about 12 m per pixel (section 6.12).
* **Brushes**: world terrain, biome, local sculpt (section 5.7).
* An alternative-biome colour in `biomemap.png` plants that alt biome (section 6.13). A colour listed in `biomemap_names.json` is an
  Expand World Data biome (section 6.18), and black means "no opinion": the game (or Expand World Data) decides there.
* **Better Continents' terrain keys** in `heightmap.cfg` (Heightmap Blend, Override All, Map Edge Drop-off and the others) shape worlds
  created with 0.11.2 or later (section 6.19). The tab shows one status line with the keys in effect, for example
  `Better Continents terrain keys: on, all at their defaults`. The keys are edited in the Studio or in the file, not in this tab.

### 6.2 Mountains (tab "Mountains")

A range is a line of points ("dots") with a corridor width. Since 0.12.0, **BetterMountains** synthesizes realistic **5-octave
ridged-multifractal alpine terrain** along the spine: domain-warped peaks, sharp arêtes, glacial cirques, lateral spur ridges, talus aprons,
and automatic alpine biome and snow-line transitions instead of smooth rounded mounds. Ground above the ridge ceiling is shaped down so peaks
stay crisp.

1. Section **1. Range**: select with `<` and `>`, **+ New range**, **Delete range**, name, **Active** toggle.
2. Section **2. Spine dots**: **+ Dot at crosshair**, **+ Dot at player**, **Remove last dot**, **Clear dots**. For the selected dot:
   **Move to crosshair**, **Move to player**, **Insert after (crosshair)**, **Remove this dot**, and a per-dot peak slider (50 to 600 m).
3. Section **3. Shape**: **Corridor Width** (100 to 2000 m), **Peak Height (Y)** (50 to 600 m), **Set every dot to this peak height**,
   **Ridge Sharpness** (arête crispness), **Rock Jaggedness** / **Rock Cragginess** (5-octave rock relief).
4. Section **4. Save & apply**: **Save as template (new worlds)**, **Apply to this world now**, **Reload from file**.

Peak heights are absolute game Y (sea level = 30). A range needs at least 2 dots. In design mode, edits apply automatically 0.6 s after
you stop, and only the affected area is regenerated. Verified in Valheim 1.0.32.

### 6.3 Lakes, rivers and streams (tabs "Lakes" and "Rivers")

Water in BetterWorlds is **real Valheim water**. Boats float on a lake at any height, you swim in it, and the minimap shows it. The
lake, stream and waterfall water comes from the Tarn mod, with its authors' permission (see `THIRD-PARTY-NOTICES.txt`). If you install
the Tarn mod itself, BetterWorlds builds no lake or stream water and leaves it to Tarn; rivers still carve. A Better Continents world
that is still on the Better Continents plugin carves no rivers.

> **Verified in Valheim 1.0.32:** closed worldgen alpine basins (`CarveBasin`), elevated tarn lighting/water shading, clean beds, and
> multi-metre animated waterfalls with foam, mist, sound, and plunge pools are verified in-game. Trench drainage and dedicated-server
> water sync have not yet been stress-tested in multi-client play.

**Lakes (tab "Lakes").**

* Toggle **Elevated lakes active**, then **+ Lake at crosshair** or **+ Lake at player**. A lake needs ground to hold it: a spot that
  hangs in the air is refused with "An elevated lake needs ground above the sea (over 32 m) or a hollow that holds water. Pick a hollow
  on a hill." A lake at or just above sea level is just the sea; make that basin in the heightmap instead.
* **Water level**, **Radius** (5 to 2,000 m) and **Bed depth** are sliders. **Fit level to the lowest shore point** keeps the shore dry.
* **Closed natural basin at worldgen (`CarveBasin`, new in 0.12.0).** Enable **Carve closed natural basin at worldgen** in BetterLakes
  Studio (or set `"carveBasin": true` in `lakes.json`) so world generation itself carves a sealed rock bowl with a natural rim around the
  tarn. This lets elevated mountain lakes sit cleanly on alpine ridges without spilling over cliff edges or requiring manual excavation.
* **The shape is the basin the ground makes.** The water fills the real hollow up to the level you set, so a natural basin shows even
  before anyone digs. If a lake shows nothing, the tab says "no basin here yet": press **Fit to the natural basin**, or
  **Excavate bowl & rim** to dig one (stand near it; press again from the other side for a big lake), or switch the lake bodies to the
  older flat discs.
* **Trench drainage**: toggle **Enable trench draining & refill**. A lake drains only through a trench someone dug below the water level
  with a hoe or the sculptor; the server (or host) decides and tells everyone, so it works on a dedicated server. A drained lake refills
  slowly when the trench is closed.
* **Clean beds**: no trees, rocks, bushes or pickables on a lake bed or just past its shore, and grass under the water is painted as
  dirt. This applies to ground generated after the lake exists. For ground that is already there, the host or an admin runs the console
  command `bw_water clearbeds all` (it counts first, and removes only when you add `confirm`).
* Water for floating items that the server owns when nobody is near comes later.

**Rivers and streams (tab "Rivers", and the Studio's Rivers page).**

* A **river** is a channel carved into the terrain down to sea level. The water is the sea's own, so ships sail it from the hills to the
  sea. A **stream** is a groove above sea level with real, stepped water, and a **waterfall** wherever its bed drops steeply.
* A river or stream is a line of points from its **source** to its **mouth**, each with a width. A stream may start at a lake and end in a
  river, a lake or the sea. A river that has to climb into the hills is a river for its lower reach and a stream for its upper reach.
* A stream needs a bed height on its points to have a groove. The Rivers page and the tab can fill the missing heights, or trace a
  path downhill from a point. Streams never run uphill.
* The game does not smooth a river: put a point every 8 to 16 m on a bend.
* **Rivers carve the ground,** so they go into a new world (send `rivers.json` to the templates), or into a world in design mode, where
  an edit is rebuilt and the zones under it are regenerated. In the tab: **+ River here**, **+ Stream here**, **Add point at crosshair**,
  **Undo point**, **Move to crosshair**, **Fill missing bed heights**, **Trace downhill from crosshair**, and source and mouth pickers.
* A lake can start a stream by itself: the automatic stream is **off** by default (a setting in `lakes.json`); it starts straight away from
  the water. Two machines may pick a different step on a tie, so treat it as a preview and use `bw_water bake` in design mode to turn it into
  an ordinary stream.

Other things to know: `bw_water here` makes a lake from the hollow you stand in (host or admin); `bw_water list` shows the nearest lakes;
`bw_water streams` the planned streams and falls. Each player's `[Water]` settings (`BuildRange`, `LakeVolume`) only change what you see
and hear. Lakes the host adds or changes reach connected players live; draining runs on the host, which saves the levels about every 30
seconds, so other players' water can lag that much. The server and every player must run the same BetterLakes and BetterRoutes versions,
because rivers and roads change the ground (chapter 7).

### 6.4 Oceans (tab "Oceans")

* **Ocean currents and tides**: toggle **Enable Ocean Currents & Drift**; sliders **Max Water Speed** (0.2 to 3.0 m/s), **Tide Period**
  (5 to 60 min), **Coastal Steering**, **Ship Coupling**, **Swimmer Drift**. Only ships with a player aboard and the swimming local player
  drift. Authored current streams cannot be edited in the in-game tab: draw them in the Oceans page of the Studio and send `oceans.json`.
* **Ashlands water**: **Red boiling-sea tint on the water**, **Swimmer heat burn**, **Ship boiling hull damage**. In a big world the
  Ashlands are where the stretched ring puts them, and BetterWorlds paints the red tint there too, with its edge drawn in steps of about
  one zone (64 m). With a heat map or Expand World Data, the tint follows the Ashlands they make, on a world of any size (section 6.17).
  The Deep North's calm sea is not stretched: it stays where the game draws it, unless you switch on the calm sea that follows the cold
  map (section 6.17).
* **Deep North**: **Enable Deep North extras**; swimming is freezing; **Drifting pack ice floes** with **Ice Floe Density**, **Ice Drift
  Speed**, ice collision damage to the ship you sail and **Ice Damage**. With a cold map, or a painted Deep North in a world created with
  0.11.2 or later, the pack ice and the Deep North weather follow it (section 6.17).
* **Hazard map lines**: the tab shows one line each for the heat, cold and lava maps (what the world uses, or why a map is not used).
* **The weather link**: when BetterWeather is present, the season turns and weighs the currents through the year, and a running storm
  (a Devastating Storm, or a storm cell when the weather's cell-surge switch is on) raises the current at its centre by up to **Storm
  Surge** (1 to 4 times, 1.6 by default; 1 means no surge). The checkbox **Season and storms change the currents (needs BetterWeather)**
  switches the link off. The tab shows one line, `Weather link: season <name>, storm surge up to <n>x ...`. Ice floes ignore the link, so
  they drift the same on every client.
* **Remove a pole**: in section "2. Polar Biome Exclusions (world-creation setting)", tick **Remove Ashlands (south pole becomes open
  ocean, no boiling sea, no ash weather)** and/or **Remove Deep North (north pole becomes open ocean)** at the main menu, **before** you
  create the world. Removing a pole also removes its boss altars and locations. The choice is copied into the world when it is first
  loaded; it cannot be changed later, except live in a design-mode world (the toggle then rebuilds a large area).

### 6.5 Weather (tab "Weather")

* **Atmospheric Climate**: presets **Clear**, **Rain**, **ThunderStorm**, **Misty**, **SnowStorm**, **Twilight_Clear**,
  **Ashlands_CinderRain**, **Twilight_SnowStorm**, and **Reset to Natural Biome Weather**. Boss fights, arenas and caves keep their own weather.
* **Wind**: toggle **Force wind (otherwise natural wind, plus storm cells and weather patterns)** (heading 0 to 360 degrees, speed 5 to
  100 %); **Global wind multiplier** 0.1 to 3x.
* **Dynamic squalls**: **Enable Dynamic Squall Fronts**, **Squall Speed**, **Front Radius**, **Storm Frequency**. Even with no weather file,
  a default install has two procedural storm cells moving across a standard-size world (a bigger world has proportionally more, up to 240). Turn the squalls off if you do not want that. A storm cell makes the sea swell under it (the weather link in section 6.4).
* **Devastating Storms** (section "4. Devastating Storms"): a real Valheim random event (the banner, timer and music are the game's), started
  by the host or dedicated server on a real-time schedule: by default no sooner than an hour and certainly within three hours of the
  last one, counting only while a player is online. It picks a random player who is not near anything player-built, lasts about five
  minutes, and announces "A devastating storm gathers." and "The storm passes." It waits while another event is running and while every
  player is at their base. **Every player needs BetterWorlds** to see one. The tab shows the status, and the host has a **Start a storm
  here now** button. This part comes from Ragnarok's Wrath, with its authors' permission; if you install Ragnarok's Wrath itself, it keeps
  the storms and BetterWorlds schedules none.
* **Seasons**: the season is a value other parts read (the ocean currents turn with it); it has no gameplay effect on its own. BetterWorlds
  reads it from Seasonality, Seasons by shudnal or Ragnarok's Wrath when one is installed, and otherwise counts world days itself (a season
  lasts seven days by default). The tab shows which source it uses.
* **Biome skies**: a storm cell is a thunderstorm over meadows, black forest, plains, swamp and sea, a snow storm over mountains, and the
  Ashlands, Mistlands and Deep North have skies of their own. FireFront's fires are put out by BetterWorlds' rain when FireFront is
  installed.
* Authored squalls and weather patterns come from `weather.json` (draw them in the Weather page).
* Forced or storm wind does nothing near the world edge or on a ship using a "wind follows the ship" power.

> **Not yet tested in game:** Devastating Storms, seasons, biome skies and the link to the ocean currents. They are checked offline (the
> schedule, the season clock and the storm maths) but nobody has played them.

### 6.6 Roads and routes (tab "Routes")

There are two kinds of road, and the tab says which one a road you draw becomes ("A road you draw here goes to ..."): when design mode is
on it goes into world generation, and otherwise it is carved into the ground you have loaded.

> **Not yet tested in game:** roads in either form. The carve (an earthwork) is the riskiest part.

**Roads built into world generation** (`roads.json`).

* The road is **painted** (dirt, or paved) into the ground as the world is made, and the game's own vegetation placement keeps trees,
  rocks and bushes off it and a margin beside it. It works the same on the server and on every player's game, in a world of any size,
  and costs no objects and no save space.
* A road can **carve an earthwork**: a flat bed over the middle of its width with a smooth shoulder, so it can cut across a hill. Players'
  tools work around it. After you sculpt the ground or move a mountain, **Rebuild roads** fits the earthwork to the ground as it is now.
* By default a road is not painted where the ground is wet, so it has a **gap at a river or a lake**. There are no bridges or fords.
* A dedicated server works with these roads, because they belong to world generation. `roads.json` goes into a new world from the
  templates, or into a world in design mode. Roads follow design mode like terrain: they are frozen after **Finish design**.
* **Trees already standing on a road** are removed only when you ask: **Trees already standing > Count them**, then **Remove**, or the
  console `bw_roads sweep` (a preview) and then `bw_roads sweep confirm`. It spares anything inside a placed location, anything within
  24 m of a player's build, and interiors. Regenerating the zone in design mode clears them too.
* `bw_roads status` and `bw_roads check` report on the roads; `bw_roads import` brings in roads from Uncharted Odyssey, VALtima or a
  game file. Uncharted Odyssey's inter-town roads come in paved, 4 m wide, with a 1.5 m tree-free margin, on dry ground only; its town
  streets are left to the baked town unless you ask for them.

**Carved routes** (`routes.json`).

1. **+ New Route**. Pick a surface preset (**Royal Gold**, **Earth Dirt**, **Forest Trail**, **Mountain Pass**, **Warpath**) and adjust **Width**
   (2 to 12 m) and **Max grade**.
2. Place waypoints with **+ Node at crosshair** or **+ Node at player**, or set **A** and **B** (at player or crosshair) and press
   **Auto-connect A to B (follows the terrain)**. **Snap all heights to terrain** makes the road follow the ground.
3. Press **Carve and smooth this road into the terrain** (host only). It works on the terrain loaded on your machine; walk along the road
   and carve again to cover more. Trees and rocks inside the road bed are removed; those beside it are moved onto the new ground.
4. **Auto-carve: carve each enabled route as its chunks load near me (host / single player)** carves automatically; it needs a player in
   the world, so a dedicated server never auto-carves.

The **Preview bridge between last two waypoints** shows boxes on your machine only. Real bridges do not exist. Regenerating a zone brings
trees back onto a carved route; auto-carve then carves it again, or carve by hand. A long road in a huge world is found over a coarser grid
(the result says so when its cells are 250 m or more), so for a very long road draw several shorter ones.

### 6.7 Towns (tab "Towns")

1. Set **Town Name** and **Radius** (30 to 160 m). Stand at the centre and press **Mark area at player** (or **Mark area at crosshair**).
2. Put `.blueprint` (PlanBuild or Infinity Hammer) or `.vbuild` (BuildShare) files in the blueprint folder
   (`BepInEx/config/BetterWorlds/blueprints` by default). Press **Scan**, then select files. Each blueprint is used at most once, so select
   enough of them and use a radius that fits them.
3. Options: **Level the ground under every building**, **Clear natural trees and rocks inside building footprints** (both on by default);
   **Replace the previous bake of a town with this name**; **Hostile stronghold** (garrison faction **Greydwarf**, **Fuling** or
   **Draugr**) or **Spawn friendly Dverger guards (tamed)**; and optionally register the town as a TerroritySmellatory territory (needs that
   mod on the host).
4. Press **Fit and build town**. Pieces are created as normal world objects, 40 per frame. The layout is fixed by the game: two rows of
   lots along an east-west street.

A hostile stronghold spawns four garrison creatures; when all are killed the town is liberated automatically and stops hostile spawns
inside its radius. Press **Spawn people** for two tamed Dverger guards in a friendly town. In multiplayer, build on the host; a remote
admin must stand within 150 m of the site.

### 6.8 Locations (tab "Locations")

* **The game's own locations keep off your water and roads.** When a new world is made, the game never puts a location (a house, a camp,
  a cave) in a lake, a river or stream, or on a road; it tries another spot. A world without BetterWorlds lakes, rivers or roads gets
  exactly the game's own locations. The log has one line per new world: `Location keep-out: N candidate(s) moved off lakes a, rivers b,
  roads c`. Worlds that already exist keep their locations.
* **Forced Location Seeding**: the tab lists seeds. There is no button to add a seed: write them into `better_locations_config.json` or
  use the Locations page of the Studio. Seeding happens only when a world's locations are generated, which is a **brand-new world**.
* **Seeds and towns** may sit anywhere inside the world; the limit is the world's own radius, not 10,000 m. A seed outside the world is
  skipped with a message that names the radius.
* **Placement Filter**: toggle **Enable placement filter** (off by default; it affects only a new world while it generates). It skips
  locations on steep slopes or too close to water; a rejected location still counts as placed in vanilla, so you end up with fewer.
* **How many locations a big world gets**: the number of ordinary locations is multiplied by the area ratio, (radius / 10,000) squared, at
  most 100, so a bigger world is not emptier. The setting is `"quantityScale"` in `better_locations_config.json`: `"area"` (the
  default), `"vanilla"` (the game's own counts) or a number from 0.1 to 100 that is used as the multiplier. A world smaller than the
  standard size gets fewer locations under `"area"`. Boss altars, unique locations and the start temple always keep the game's counts. The scaling
  is off when Expand World Data is installed, and a world with the `vanilla` layout keeps the game's counts. It applies only while a new world's
  locations are generated, and the log says what it did.
* **Location pins from a picture**: paint a block of one colour per pin in a square picture, `locationmap.png`, and list which colour is
  which location in `locationmap.txt` (`Name: r,g,b` or a hex colour, one per line; with no legend file the game's own locations are
  known). When a world's locations are generated (a new world, or the `genloc` console command), each named location is placed
  **exactly** at its block, whatever the counts, biome or height say. A pin is skipped, and the log says why, if its zone already holds a
  location, if it lies outside the world, or if its name is not an enabled location. Pins and the legend stay on the server and are never
  sent to players. On a world that is already running, the host or an admin runs `bw_pins apply` (or presses **Apply** in this tab) to
  put a changed picture into zones nobody has generated yet; `bw_pins apply force` also resets generated zones the pins fall in.
  `bw_pins status` says what the last pass did. The picture's size is up to your Max Map Size (section 6.14); a big picture makes a
  fine grid, for example 8 m for a 16,251 px map over 130 km. `locations_cli.py pins` checks a picture before the game does.
* **Skipping the default locations**: set `skipDefaultLocations` in `better_locations_config.json` (or `Skip Default Locations` in
  `heightmap.cfg`) and the game's own locations are removed after the start temple, the pins and your seeds are placed. List the ones you
  want to keep in `keepDefaultLocations`: names, simple wildcards such as `Crypt*`, or the groups `@crypts` and `@dungeons` (boss rooms
  are not in `@dungeons`; name them to keep them). A kept location keeps the game's count times the big-world rule above, or the count you
  give. To keep one crypt in a town, add one legend line for it and paint a block. Like seeds, this applies when a world's locations are
  made (a new world).
* **Resetting dungeons and crypts**: `bw_zonesreset dungeons`, `crypts`, a name or a group (admin) resets the zones of those locations,
  the interior with them, and the tab has the same buttons. There is no timer; resetting a dungeon only when nobody is inside is what BetterDungeons does (section 6.16).
* **Location exclusion mask** (Better Continents' `no_spawns_mask.png`): where it is white, the game places no location in a world created
  with 0.11.2 or later (section 6.19). The tab shows a line for it.
* **Counting and finding locations**: `bw_pins locs` lists how many of each location the world has and warns about a missing boss;
  `bw_pins bosses` and `bw_pins show <names>` pin them on your own map, and `bw_pins hide` takes those pins off (section 5.10).
* **Cairn Waymarkers (local map pins)**: **Add marker at player** / **Add marker at crosshair**. They are minimap pins on each machine,
  not world objects.
* **Zone Regeneration (host / server only)**: see section 6.11.

> **Not yet tested in game:** location pins, skipping the default locations, `bw_pins` and `bw_zonesreset`.

### 6.9 Vegetation (tab "Vegetation")

* Sliders shape land the game generates **after** the change: **Global density** (0.2 to 3.0), **Tree scale variance**, an optional
  **Alpine treeline** with **Treeline: N m above sea level**, and eight biome sliders. Existing land keeps its trees until its zone is
  regenerated.
* **Flora zones**: **+ Zone at player** / **+ Zone at crosshair** create a circle (radius 600 m, density 1.5). Change name, family, radius
  and density after selecting it.
* **Foliage Clearing Brush (immediate)**: set **Clear radius** (10 to 80 m), then **Clear foliage at crosshair** or **at player**. It removes
  natural trees, logs, stumps, rocks, bushes and wild pickables now and remembers the circle, so a regenerated zone stays clear. It protects
  player pieces, creatures, containers, plants you grew, anything with a creator, location contents, warded land, base areas and farmland.
  **Forget them** clears the remembered areas.
* **Vegetation map and twin guard** (Better Continents', worlds created with 0.11.2 or later): `vegetationmap.png` says which plants grow
  where, and the twin guard keeps two copies of one plant off the same spot. `bw_twins` finds and removes twins in older worlds. The tab
  shows a line for each (section 6.19). Expand World Data's own biomes keep density 1 here; their plants come from Expand World Data's
  files.

### 6.10 Spawns (tab "Spawns")

* **Enable the ecology rules below** is the master switch.
* **Spawn rate** (0.1x to 5x) changes the time between spawn rolls; maximum creature counts stay vanilla.
* **Lift altitude / slope limits on high ground**: **High ground starts at** (metres above sea), **Max altitude**, **Slope tolerance**.
* **Peaceful sanctuary around the start temple (no hostile spawns)** with a radius.
* **Apex wilderness: more stars far from the world centre** with a start radius (**Apex ring starts at**) and a star chance. The start is
  **automatic** by default: 5,000 m times the world's layout size, so it follows a bigger world. Move the slider to choose a fixed distance,
  which is then used as it is in every world size; **Automatic** goes back.
* **Custom Zones**: sanctuary, peaks or apex circles, each with a radius and (except sanctuary) a star bonus.
* **NPC switch** (the **NPCs: ON/OFF** button in the top strip): stops this machine from starting new creature spawns. It is local to
  this session and is not saved or shared.
* **Wipe hostile wild creatures**: press twice to confirm. It kills hostile creatures loaded on your machine, except tamed ones, players
  and bosses.
* **Spawn map** (Better Continents' `spawnmap.png`, worlds created with 0.11.2 or later): which creatures spawn where (section 6.19). It
  applies even with the ecology rules switched off, because it is part of the world. The tab shows a line for it.

Spawn settings must be on the same file everywhere; the host's file is sent to clients. A dedicated server never spawns world creatures
itself; players' machines do.

### 6.11 Regenerating zones by hand

At the bottom of the Locations tab is **5. Zone Regeneration (host / server only)**. In a design-mode world the Studio already does this
for each edit, so use it for zones it did not cover.

1. Set **Radius** (0 to 8 zones; each zone is 64 m).
2. Leave **Include zones with player builds** off for a first run.
3. Choose what to do when a location no longer fits: **Leave its zone alone** (default), **Move it inside its zone**, **Place it anyway**.
4. Press **Regenerate around me** or **Regenerate around the crosshair**. **Cancel** stops it.
5. Read the status line and the **Last:** line, which reads `Last: #<n> '<reason>': <r> reset, <s> skipped, <o> objects removed, ...`. Tick **Show
   skipped zones** to see why zones were left alone.

Reset zones fill again by themselves: loaded zones quickly, others when a player comes near.

### 6.12 World size

A standard Valheim world is a disc 10,000 m in radius with a 500 m ocean edge around it. BetterWorlds can make the disc larger: any radius
from 2,000 m to 100,000 m (a world 200 km across), with an edge of 50 to 2,000 m (500 m by default). The two numbers together are the
world's **size**.

**The size is set when the world is created.** What that means in practice:

* You choose it in the Studio (**New World**, section 4.3) and send it to the **Templates for new worlds** (section 4.8). If you do not use
  the Studio, put a `world.json` file in `BepInEx/config/BetterWorlds/` before you create the world (below).
* When you create a world in the game, it copies `world.json` from the templates into its own folder, once, together with its other
  files. From then on the world keeps that copy.
* After that, nothing changes the size: not the F7 Studio, not **Adopt global templates**, not design mode, not **Allow live worldgen
  edits this session**, and not sending a new design to that world. The game refuses the write. Editing the templates afterwards only
  changes worlds you create later.
* A world you already had (made before 0.11.0) keeps the standard size, whatever the templates say.
* To get a different size, create a new world. Your design carries over: **Load from Game** copies the world's size and files into the
  Studio, and you can send them to the templates again.

The file is small:

```json
{ "WorldRadius": 40000, "EdgeSize": 500, "Layout": "scaled" }
```

| Key | Meaning | Default | Allowed |
|:--|:--|:--|:--|
| `WorldRadius` | metres from the centre to where the land starts to drop away | 10000 | 2000 to 100000 |
| `EdgeSize` | metres of ocean edge past the land | 500 | 50 to 2000 |
| `Layout` | `"scaled"` stretches Valheim's own layout to the size; `"vanilla"` moves only the edge | `"scaled"` | those two words |

A world's own copy gets a fourth line, `Sectors`, written by the game when the world is created (it records how the world's save is laid out);
leave it alone, and leave it out of your template. A value outside the allowed range is moved to the nearest allowed value, and the log says so in one line. A missing or unreadable file means the
standard size. The game never needs the Studio for this: a server operator can write the file by hand into the templates, then create the
world.

**What grows with the size.** With the default layout, **scaled**, everything Valheim places by its distance from the centre is stretched by
the same ratio, radius divided by 10,000: the biome bands, where the Ashlands and the Deep North begin, how far from the centre locations
are placed, Valheim's own lakes and rivers, the alternative-biome grid and the minimap. A world of 40,000 m is the standard world four times as
wide. The number of ordinary locations grows with the area (section 6.8). What does not grow is the detail: hills, trees, rocks and the number of rivers stay as they are, only their
places spread out. The Studio's preview draws its biome bands and polar rings with the same
ratio. Layout **vanilla** exists for worlds upgraded from Better Continents versions that made worlds this way (section 8.1); you will not need it
for a new world.

**Maps and saves.**

* An imported heightmap, biome map or delta layer covers the whole square of 2 x (radius + edge) metres. At 16,384 px that is about 12 m per
  pixel on a 100,000 m world (about 25 m at 8192 px), and the Studio itself keeps at most 1024 px, which is about 200 m per pixel at that
  size. Use the Studio to lay a big world out, and bring a full-resolution heightmap for fine ground (section 6.14).
* Valheim files every object under a "sector", and its own sectors reach only about 16 km from the centre. So each world gets one of
  three save layouts, chosen from its size when it is created and recorded in the world's own `world.json` (a `Sectors` line you should
  not touch): the **game's own** up to 16.35 km (radius plus edge), the **wide** layout up to about 65 km, which is Better Continents
  10's layout exactly, so a wide Better Continents save loads unchanged, and BetterWorlds' own **x16** layout beyond that, which only
  BetterWorlds can read. Do not open a world bigger than 16 km without BetterWorlds installed (the same version that made it): objects far
  from the centre would be mixed into one place and saved wrongly. A world that cannot get the layout it needs is not loaded, and nothing
  is saved over it; a dedicated server stops with a message.
* A save made with the game's own layout, loaded in a world that is marked **wide**, is converted the first time it loads: the objects
  far from the centre are moved into saves of their own. Better Continents converts only when its Wide Sectors option is on; BetterWorlds
  converts whenever the world is marked wide, writes that mark (the `Sectors` line) explicitly first, and has the game copy the old save
  beside it (`<world>_backup_<date and time>`) before the first save. Afterwards do not open or save that world with a version that has
  no wide sectors. Not yet tested in game.

**Multiplayer.** The server sends the world's size to every player who joins, with the rest of the world's data, and each game switches to it
before the world starts. Players need the same BetterWorlds version as the server, as for any other terrain setting. A player without
BetterWorlds on a server with a larger-than-standard world is refused (chapter 7).

**Other mods.** If **Expand World Size** is installed, it lays the world out, so BetterWorlds' own scaling of the layout stays off and only the
edge follows the world's size. Set Expand World Size's World radius and World edge size to the same numbers as the world, and keep its World
Stretch at 1. If **Expand World Data** is installed (without Expand World Size), BetterWorlds tells it the world's size. The log says once what
was decided. The location-count scaling is off when Expand World Data is installed.

**Limits.**

* **Position precision.** Past a distance of 65 km from the centre, the game's numbers can tell two positions apart only to about 8 mm, against
  about 4 mm below that. It is a risk for movement, physics and building far out, and is why a world of more than about 65 km radius is the
  riskiest choice. The log warns once when such a world loads.
* **Memory and time.** A bigger world needs more memory on every machine, the server included. The game keeps a table of the world's zones
  (2 MB in a standard world, 32 MB up to about 65 km, up to about 85 MB beyond) and a biome grid with a point every 12 m: about 55 MB
  in a standard world, about 210 MB at a radius of 20 km, about 530 MB at 32 km, and about 870 MB from a radius of about 42 km up. The grid is
  built when the world loads and when a player joins, so a big world takes a long time to create and to start. BetterWorlds builds it on all
  the processor cores (the Lands setting `ParallelBiomeGridLoad`, on by default), which helps. For scale: Better Continents measured 70 to 85 seconds for a 24.5 km
  radius against 28 seconds for the standard size, and a 65 km radius had not finished after 10 minutes on one core. How long a 100 km world
  takes is not known yet. Players on a small computer may not be able to join a huge world.

> **Not yet tested in game:** the whole world-size engine (the stretched layout, the larger zone table, the bigger save layout, joining a
> big world) has been checked with offline test programs only. Try a big world with a throwaway save first.

### 6.13 Alt biomes

Valheim has 32 **alt biomes**: variations inside the nine ordinary biomes, such as Dark Meadows, Mushroom, Troll Black Forest, Fortress
Mountain or Death Plains. The game places a few at random each time a world loads. BetterWorlds can also **plant** one exactly where you
paint it, and tune the random ones. An alt biome changes the trees and plants of zones that are not made yet, the creatures that spawn,
the weather and the music. Locations an alt biome adds are placed only when a world is created. This engine is Better Continents' own,
ported with permission.

> **Not yet tested in game:** planting and the random rules. They have been checked on a test bench against four game builds, and nobody
> has played them here.

**Painting them in the Studio.** The painter's palette has all 32 alt biomes as swatches. Most (28 of them) sit on one ordinary biome:
painting Dark Meadows writes its colour into `biomemap.png`, and the game reads that pixel as Meadows *and* plants Dark Meadows. Four,
Mushroom, Lantern, Bones and Menhir, sit on several biomes, so their colour cannot say which: each has a swatch per ordinary biome
(for example Mushroom Meadows and Mushroom Black Forest), or a generic one that uses the land under the stroke if it fits. These write the
ordinary biome into `biomemap.png` and the alt biome into a second picture, `altbiomemap.png`. The preview shows the ordinary biome mixed
with the alt colour and an outline; the swatch and the legend show the exact colour in the file. Keep patches wider than about two map
pixels (about 18 m on a standard world), or they can vanish. In the hub, the **Alt biomes** panel sets how the game's random ones behave:
**Random** (your planting plus the game's own, the default), **Only what I paint**, or **Off**; **Use the game's defaults** removes the
file. The random rules grow with the size of the world unless you untick that.

**Painting them in the game.** The biome brush (hold **O**, section 5.7) paints alt biomes the same way, in design mode. It writes the
same files, and is off on a tiled biome map.

**What to know.**

* A planted patch is a region of its own, so the game's size and distance rules do not apply to it. It still counts toward the game's
  quota: Dark Meadows appears two to five times in a world, so plant one and the game may still add another. Choose **Only what I paint**
  to keep exactly your own.
* The picture `altbiomemap.png` has an optional text legend, `altbiomemap.txt`, in Better Continents' format, so existing Better
  Continents and VALtima maps work as they are. The in-game brush adds a legend line when it needs a colour the legend lacks.
* `altbiomes.json` holds the random rules: a mode, a fixed seed, multipliers for chance and amount, region size and distance, and a
  setting for each alt biome (for example switch Fortress Mountain off, or make Mistlands ones half as likely).
* Every machine builds the same alt-biome regions from the same files. After each build a player's game sends the server a short
  checksum; the server logs whether it matches and never removes anyone. A mismatch means the files or the BetterWorlds versions differ.
* **The name on the map.** Inside an alt-biome region the minimap's corner label and the big map's label show its name, for example
  "Dandelion Meadows" (the game itself always says "Meadows"). The first visit shows the game's new-biome banner once. Turn it off with
  `[AltBiomes] ShowAltBiomeNames = false` (each player's own setting).
* Alt biomes are on by default. The setting `[AltBiomes] Enabled = false` (in `com.wubarrk.betterworlds.cfg`, restart needed) hands every
  alt biome back to the game.
* The console command `bw_altbiomes` shows what the engine placed, the region you stand in, and the checksums; `bw_altbiomes names`
  lists the game's alt biomes with their colours.
* **Better Continents' alt-biome words** (new in 0.11.2). `bw_altbiomes info` reports the planted regions; `show [filter]` pins every
  region with an alt biome on your map and `hide` takes the pins off; `export` writes the alt-biome map as a picture and a legend (into the
  game's save-data folder, `BetterWorlds/altbiomes`); `overrides` lists the per-alt-biome settings. On a client these four reveal where the
  alt biomes are, so they need devcommands there. The edit words change `altbiomes.json` as the Studio does: the value words (`mode`,
  `grid`, `seed`, `chance`, `amount`, `regionscale`, `distancescale`, `thickness`, `meanheight`, `neighbourfix`; a word with no value says
  what the world uses), `set <alt> <field> <value>` (for example `bw_altbiomes set "Fortress Mountain" enabled false`), `clear [alt]` and
  `reroll [seed]`. Edits work **in design mode only**, and the alt biomes are then placed again on every machine; `rebuild` builds the
  biome grid and its alt biomes again from the world's files.
* **Grid** (`altbiomes.json`, `WorldEdge` or `Vanilla`; Better Continents' setting). It matters only on a world with the `vanilla` layout
  that is smaller than 10,500 m with its edge: `WorldEdge` stops the alt-biome grid at the world's edge, `Vanilla` keeps the game's whole
  10,500 m disc. A missing key keeps the behaviour of earlier versions (the whole disc). Importing a raw Better Continents project writes
  its `Grid` (`WorldEdge`, Better Continents' default, when it has none). A change made in design mode takes effect when the grid is built again (world load or a full rebuild).
* In design mode, painting an alt biome repaints it live and regenerates the changed area. A world's alt-biome files go into a new world
  from the templates, or into a world in design mode. The Better Continents upgrade carries alt biomes over as they were planted, and
  importing a Better Continents project carries its alt-biome settings into `altbiomes.json` (an export plants its alt biomes only).

### 6.14 Big maps, fine heights, forest and heat maps

* **Maps up to 16k.** `heightmap.png` and `biomemap.png` (and the forest, heat, cold, lava and location pictures) may be up to **16,384 px** across.
  A map over 8,192 px is held in memory as compressed tiles and decoded as it is read, so a 16,251 px heightmap needs about 60 MB instead of
  about 530 MB. The values read are exactly the same as for a flat picture. Save a big picture without interlacing, and make a tiled map
  square. Three settings in `com.wubarrk.betterworlds.cfg`, section `[Maps]`, belong to your machine and are never sent to others:
  **Max Map Size** (4096, 8192 or 16384; the largest picture it will read), **Compact Maps** (Auto, On or Off; Off refuses pictures over
  8,192 px), and **Map Memory** (64 to 65,536 MB, default 512; the memory that tiles may use). `terrain_delta.png` and `altbiomemap.png`
  keep their older, smaller limits. The in-game biome brush does not work on a tiled biome map.
* **Fine heights.** A 16-bit heightmap has steps of centimetres on a tall world. A second picture, `heightmap-fine.png`, same size, adds the last
  four bits of detail, so the steps shrink to millimetres. It belongs to one heightmap (it is tied to it by a checksum), so install them
  together; the launcher removes a stale one.
* **`heightmap.cfg`** is a plain `Key = value` file read by one reader for the heights, the forest and the hazard maps. It keeps Better
  Continents' key names: World Size, Edge Size, Heightmap Amount (the height scale; this one beats Default Heightmap Amount), Sea Level
  Adjustment, Skip Default Locations, Override Start Position, Start Position X and Y, the forest keys, Heatmap Scale, Coldmap Scale, High
  Terrain and Location Pin Grid. Since 0.11.2 it also takes every Better Continents terrain key (Heightmap Override All, Blend, Add, Mask,
  Alpha, Roughmap Blend and the others) and Biome precision; they shape worlds created with 0.11.2 or later, and an older world notes them
  in the log as ignored. Section 6.19 lists every key with its default. A `heightmap.cfg` that holds only forest or heat keys still counts.
* **Forest map.** `forestmap.png` (16-bit grey, square) thickens or thins the forest by the map, with Better Continents' exact formulas.
  `Forest Factor Overrides All Trees` makes the thirteen tree kinds follow it in every biome (host only). A world with no forest keys and
  no forest map keeps the game's own forest.
* **Heat, cold and lava maps.** `heatmap.png`, `coldmap.png` and `lavamap.png` decide where the Ashlands, the Deep North and the lava
  are. They are sent to players. Section 6.17 explains them.
* **High Terrain.** Mountains above the game's usual limits (the cfg's Heightmap Amount above 5; amount 5 reaches about 940 m over the
  water) need the game's own checks relaxed: what counts as being inside a dungeon, random events, ground rays, AI navigation and the
  altitude limits of plants, creatures and locations. `High Terrain = Auto` (the default) turns them on when the heightmap needs it,
  `On` for any shaped world, `Off` never. They are on only while such a world is loaded.
* **Two reading changes you may notice** when you reuse an old world's pictures: a colour heightmap is read as brightness (not red),
  and a 16-bit colour biome map is rounded to 8 bits. A grey heightmap, which the Studio writes, reads as before.

> **Not yet tested in game:** big maps, fine heights, the forest, heat, cold and lava maps and High Terrain. They are checked on real maps
> offline.

### 6.15 Baked towns (BetterBakes)

A **baked town** is a whole town held as *world data* instead of as thousands of objects. Its buildings are drawn and solid on every
player's game, but they cost the server no objects, no save space and no network traffic once the town has been delivered. The doors,
crafting stations and chests in it (the pieces that have a state) are real objects, made once by the machine that runs the world, and
protected from damage and removal. A town can also carry ground, ground paint and a mask that keeps vegetation off. It comes from a
compiler such as VALtima's, as a file named `placements.bcp`, in the same format Better Continents uses. The plugin is **BetterBakes**.

> **Not yet tested in game.** The file format, the storage and the join rule are checked by about six thousand offline tests; nobody has
> walked through a baked town here. If a player falls through a town, see section 9.6.

**How a world gets a town.**

1. Put the town's `placements.bcp` in the templates (`BepInEx/config/BetterWorlds/`), or send it with the launcher (section 4.13).
2. Create a **new** world. It takes the file once, at creation, and the log says it took the templates' layer. A world that already
   exists never takes it from the templates; use `bw_bake load <file>` for that (below).
3. On a dedicated server the file must be in place **before the server's first start** with that world name (section 2.3).

**Who needs what.** A world that has a baked town needs **BetterBakes on every player's game**, at the same version as the server. A
player without it, with another version, or without BetterWorlds at all is refused at the door, even if the server's
`RequireMatchingClients` is off, because they would fall through the town. A world without a town asks nothing.

**The `bw_bake` console command.** It is for the host, a single player, or a dedicated server's admin (`bw_bake server ...`); a plain
player has only the read-only words. **Every word that changes the world is a dry run until you add `confirm`.**

| Word | What it does |
|:--|:--|
| `info`, `stats`, `list` | What this machine holds, what drawing costs, and the list of past operations. |
| `check` | Checks the layer against itself and the world. |
| `load [file]` | Replaces the compiler's records and the ground with a file's (towns baked in game stay). The old layer is kept, players get the change without a terrain rebuild, and the live pieces are reconciled. A chest that holds items is never destroyed; it stays as an orphan. |
| `undo` | Puts back the layer applied before (a second `undo` goes forward again). |
| `export [file]` | Writes the layer as it is. |
| `orphans`, `drop ...` | Lists and removes live pieces whose record is gone, or takes records or the whole layer out. `undo` brings a drop back. |
| `hide`, `show` | Turn the drawing off and on in your game, for timing. The colliders stay. |

The F7 Studio has a **Baked** tab with the layer, the kept layers, and the same dry-run and confirm buttons. Your own settings are in
`com.wubarrk.betterworlds.bakes.cfg`, section `[BakedPlacements]` (for example `Draw Distance`, `Ground Budget MB` and `Kept Layers`).

**With design mode.** Zones that hold baked buildings are protected from zone regeneration like player builds; a confirmation card says
"player builds or baked buildings". If you include protected zones, the natural objects are reset and the town stays. The layer's ground
overrides terrain edits near the town where its weight is full. **Baking your own buildings in the game** (`area`, `box`, `unbake`) is not
in this release; Better Continents still does that in its own worlds. A Better Continents world that runs on the Better Continents plugin
keeps its own baked layer, and BetterBakes stays out of it.

### 6.16 Dungeons (BetterDungeons)

> **Not yet tested in game.** The rules, the table reader, the reset planner, the dressing and the join rule are checked by offline tests and
> against the game's own program files; nobody has walked through a reset dungeon. Make your first world with dungeons a throwaway.

BetterDungeons does four things for the dungeons a world has: it **remembers** every dungeon interior the game builds, it **resets** them,
it lets a world add dungeons with **creatures and chests of its own**, and it can **place** a vanilla dungeon at a spot you choose. Which
vanilla dungeons exist, and how many, is still decided in the Locations tab (section 6.8); BetterDungeons only manages what is there.

**The reset.** Every 3 hours of world time (a setting), a dungeon is built again from the same place and the same seed: the same rooms, full
chests, monsters back. It happens **only when nobody is inside** (and nobody has been for 20 seconds), a dungeon nobody has entered since its
last build is skipped, and **tombstones and player characters in it stay**. If the rebuilt rooms would differ while something is kept, the
reset is cancelled and the old dungeon stays. On a dedicated server the world's clock runs only while a player is connected. Caves with no
dungeon generator (`TrollCave02`, `BearCave`) are never touched.

**The table.** A world's `betterdungeons.json` (in the world's folder; the templates' copy is used by new worlds) holds a `settings` block (reset
hours for table dungeons and for the game's own, whether the game's own reset, skip-untouched, pause in design mode, the respawn multiplier,
the extra-chest scale, resets per look) and a list of dungeons. A dungeon is a vanilla one under a new name, with optional creatures (a class
name and a weight each), chest levels 1 to 9, a spawn delay and, if you want, a fixed spot. The file is read again when it changes. The
Studio's Dungeons tab shows what was read and the warnings.

**The Dungeons tab (F7).** The table and its revision, the clock, the list of known dungeons with their state (Idle, Due, Occupied, Paused,
Resetting), and for each one **Status, Reset, Force, Clock now** and **Copy mouth**. A **Place** panel puts a vanilla dungeon at coordinates
(ticked **Persist** it is written into the table so it stays). Below are the chests planned against the chests placed, the eight settings
(**Apply** writes the file and keeps a backup), and the table's rows. A ring in the 3D view marks each mouth. On an admin's client the buttons
send the command to the server and the answer comes to the console.

**The console, for the host, a single player or an admin.**

| Command | What it does |
|:--|:--|
| `bw_dungeon list` | Known dungeons: state, clock, resets, touched. Add `table`, `game`, or `near x z` to narrow it. |
| `bw_dungeon status <id>` | One dungeon in full. `<id>` is a table name, `Crypt3@-512,140`, or `nearest`. |
| `bw_dungeon reset <id> [force]` | Reset now (`<id>` can also be `nearest`, or `due` for the ones the clock would reset). Never over a player. `force` skips the "mouth is clear" and "resets are on" checks. |
| `bw_dungeon clock <id> now` | Restart a clock. `bw_dungeon clock <id> 4` says "built 4 hours ago". |
| `bw_dungeon place <name> <donor> <x> <z> [persist]` | Put a vanilla dungeon (for example `Crypt3`) at a spot. A zone with a base in it is refused, with the reason. |
| `bw_dungeon pause`, `resume`, `reload`, `report` | Stop the clock for this session, start it again; read the table again; list every `@dungeons` location with its count. |

`bw_zonesreset dungeons` (section 6.11) is the other tool: it rebuilds whole zones, ground and tombstones included.

**Who needs what.** A world whose table gives dungeons creatures or chests needs **BetterDungeons on every player's game, at the server's
version**; a player without it or with another version is refused at the door, with the module named. A world with no table, or a table that
only sets clocks and places dungeons, asks nothing. BetterDungeons does not change terrain, so it is not part of the world-generation match.

Your own settings are in `com.wubarrk.betterworlds.dungeons.cfg`, section `[Dungeons]`: `Enable Dungeons`, `Tick Seconds`,
`Empty Grace Seconds` and `Log Events`.

### 6.17 Heat, cold and lava maps

Three pictures say where the world's hazards are, as in Better Continents:

| File | What it decides | Key |
|:--|:--|:--|
| `heatmap.png` | The **Ashlands**: where heat is above 0. The heat also sets the boiling sea. | `Heatmap Scale` (default 10, 0 to 100) |
| `coldmap.png` | The **Deep North**: where cold is above 0. Its weather at sea, snow, pack ice and freezing water follow it. | `Coldmap Scale` (default 10, 0 to 100) |
| `lavamap.png` | Where the **Ashlands ground is lava**. | none |

* Any PNG works: grey (8 or 16 bit) or colour, read by its brightness. White is 1, black 0. Heat is Heatmap Scale x the value, and cold
  likewise. A colour heat map used to be refused; it now works, also in an existing world that has one.
* Like `heightmap.png`, each picture covers the world's map square, row 0 north.
* The lava map: white is lava, black is no lava, and a **transparent** pixel keeps the game's own lava there. Lava only burns inside the
  Ashlands, so give the area heat too. The lava map works in worlds created with 0.11.2 or later, and in Better Continents worlds upgraded
  with 0.11.2 (chapter 8).
* With Heatmap Scale 0 (or Coldmap Scale 0), the map is not used.
* A world keeps the maps it was created with. A map you add to the templates later reaches only worlds created afterwards; the log says so.
* With Expand World Data installed, a heat map decides the Ashlands over Expand World Data's own in worlds created with 0.11.2 or later.
  An older world keeps what Expand World Data gave it.

**New worlds follow the painted biome map.** In a world created with 0.11.2 or later that has **no heat map**, painted AshLands on
`biomemap.png` are real Ashlands (lava damage, ash weather and so on), and so is an Expand World Data biome that has lava. Painted DeepNorth
is the real Deep North when there is **no cold map**. Where the biome map is black ("no opinion"), the game's own ring decides. Painted
Ashlands do not move the boiling sea: it stays on the game's ring unless a heat map moves it. Removing a pole (section 6.4) still wins.
Older worlds keep the game's rings.

**In the Studio** (Painter):

1. Pick **🔥 Heat Brush**, **❄️ Cold Brush** or **🌋 Lava Brush** in **1. Tool Mode**. The strength is **Brush Intensity**.
2. In the card **Heat, Cold & Lava Maps**, choose **Paint** or **Erase**, set **Heatmap Scale** and **Coldmap Scale**, and tick
   **overlay** to see the maps (heat red, cold cyan, lava orange hatching).
3. Tick **Heat from the Ashlands** or **Cold from the Deep North** to write the map from the biomes of your design even without brush
   strokes.

The Studio writes a map only when the design has one: a brush stroke, a swatch that writes one (section 4.4), an imported map or one of the
"from" boxes. Once a world has a heat map it decides the Ashlands **everywhere**, so the map the Studio writes holds all the heat of the
design: your strokes, the hot swatches, painted Ashlands, and the game's own ring where you painted nothing. The cold map works the same
way. The lava map is transparent wherever you did not paint lava, so the game keeps its own lava there; its eraser means "no lava here".
The preview's boiling sea and polar water follow the maps. Load from Game reads a world's heat, cold and lava maps back.

**A calm Deep North sea that follows the cold map** (opt in). The Deep North's sea is calm where the game's own ring puts it. To make the calm
follow the cold map, as Better Continents' Deep North Water did, tick **Deep North calm sea follows the cold map** in **F7 > Oceans**: at the
main menu it is a template for new worlds; in a world in design mode, the host can switch it live. It is off by default, also for new
worlds, and the world keeps it in `oceans_worldgen.json` (`"DeepNorthCalmSea": true`). Caveat: what boats float on follows the cold map,
but the waves are still drawn on the game's own ring, so a boat can float calm under big drawn waves. The import and the Better Continents
upgrade do not switch it on.

**Ashlands Anywhere & Deep North Anywhere (GPU shader relocation, new in 0.12.0).** Valheim's stock terrain and object shaders hard-code
world-radius rings for Ashlands scorched rock/ash and Deep North snow tint. To paint Ashlands or Deep North **anywhere** on the map — or
keep polar shaders aligned on stretched worlds — enable `[Poles] Pole Shader Swap (experimental) = true` and `[Poles] Pole Shader Regions =
true` in `com.wubarrk.betterworlds.cfg` (server-owned via ServerSync). BetterWorlds patches Valheim's SoftRef shader bundles via
ILRepack-merged `AssetsTools.NET` and supplies region data so volcanic skies, Charred Fortresses, snow forests, cabins, dungeons, and GPU
terrain/object shaders all follow your painted biome map. Run `bw_poles` and `bw_poleshader` in the F5 console to inspect live claims and
patched shaders. Verified in Valheim 1.0.32 (Ashlands painted in NW `(-2400, +1600)` and Deep North painted in SE `(+2400, -1600)`).

> **Verified in Valheim 1.0.32:** painted-biome Ashlands & Deep North Anywhere with `Pole Shader Swap` + `Pole Shader Regions`. Dedicated
> `heatmap.png` / `coldmap.png` / `lavamap.png` overrides and opt-in calm sea have not yet been exhaustively stress-tested in multiplayer.

### 6.18 Expand World Data

BetterWorlds works with **Expand World Data** (EWD): you can paint its biomes on the biome map, leave areas to its own rules, and see what
it would place there.

**What you need.** Install Expand World Data on the server and on every player's game, at the same version. Expand World Data sends the
server's biome files to its players, so they all know the same biomes. A player whose game has no Expand World Data cannot join a world
whose biome map uses its biomes (see below).

**In the Studio** (Painter, card **Expand World Data**):

1. Load Expand World Data's files. Through the launcher, pick the profile and press **⬇ From profile**: the Studio reads
   `expand_biomes*.yaml`, `expand_world*.yaml` and `expand_world_data.cfg` from that profile's `BepInEx/config` (it never writes them).
   Without the launcher, press **📄 Load EWD files…**, **📁 Folder…** (the `BepInEx/config/expand_world` folder), or drop the files on the
   card. **Load from Game** reads them too.
2. Its biomes appear as swatches in the palette, in the category **Expand World Data** (the tooltip shows the name in the yaml). Paint them
   like any biome.
3. **Game decides (EWD)** paints black: no opinion, so Expand World Data's own rules (`expand_world.yaml`) pick the biome there. Tick
   **EWD world** to leave every unpainted place to them.
4. The preview hatches those areas and shows what Expand World Data would place there, for this project's world seed and size. **Create
   the world with the same seed**, or it places something else. Expand World Data's biome heights are only approximate in the preview.

The project keeps the loaded biome set, so it reopens without the files. If newly loaded files no longer have a biome you painted, the
Studio warns and keeps it. Expand World Data reads its files in folder order; the Studio follows Windows' order (by name), and a Linux
server may read them in another order (the card says so).

**`biomemap_names.json`.** When the biome map uses Expand World Data biomes, the Studio writes `biomemap_names.json` beside `biomemap.png`:

```json
{ "version": 1, "biomes": [ { "rgb": [r, g, b], "name": "<the biome's name in expand_biomes*.yaml>" } ] }
```

Each colour in it is exact, and the game finds the biome **by name** whenever the world loads, so the order of your yaml files does not
matter. Keep the file with its biome map: Send to Game sends both, and a new biome map sent without one removes the old one (section 4.8).
The Studio picks colours that are never near black and never within 20 colour steps of a base or alt-biome colour.

**In game.** The F7 biome brush (section 5.7) lists Expand World Data's biomes and **Game decides (EWD)**, and the Lands tab has a status
line. In a world created with 0.11.2 or later, a painted Expand World Data biome also gets its altitude rules from Expand World Data; an
older world only labels it. An Expand World Data area plants no alt biome (alt biomes stay on the nine base biomes), and the Vegetation tab
keeps such a biome at density 1 (its plants come from Expand World Data's files).

**What a player without Expand World Data sees.**

* **Joining a server:** the join is refused, naming the biomes: `BetterWorlds: the world file 'biomemap_names.json' from the server could
  not be loaded on your machine: this world's biome map uses Expand World Data biomes (<names>) and Expand World Data is not installed on
  your machine. Install the same Expand World Data as the server. ...` Install it and reconnect.
* **Single player or host:** the world loads with one warning in the log, and those colours read as "no opinion": the game's own biome is
  used there.
* **A name Expand World Data does not know** (renamed or removed in its yaml): one warning, and that area reads as "no opinion" on every
  machine. Nobody is refused for it.

**Valheim 1.0.32 + Expand World Data 1.86 stability (new in 0.12.0).** `patchers/BetterWorlds.Compat.dll` strips `InitOnly` from
`Heightmap.s_tempBiomeWeights` and expands its array length to 32 at preloader startup, and `ModCompat130` bridges EWD 1.86's
`ClearAreasFromAdjacentZones` against Valheim 1.0.32's `ZoneSystem.PlaceVegetation(Vector2s)`, preventing mixed-biome crashes.

**BiomeUpgrade host (The Wastes and other added biomes).** BetterWorlds registers as a soft host of `BiomeUpgrade` (`wubarrk.biomeupgrade`)
so you can add **The Wastes** or other custom Expand World Data biomes to a world you already play without disturbing explored ground.
BetterWorlds stores the world's upgrade state in `biomeupgrade_state.json`, reports painted pixels (`CoversPoint`), enforces
`[BiomeUpgrade] GatedBiomes` (default `wastes`) and `Built-in Wastes Rule`, and gives `wastes` a fixed Studio/brush colour `(217, 153, 64)`.

> **Verified in Valheim 1.0.32:** Expand World Data 1.86 coexistence and mixed-biome zone generation pass client autotest (`29/29 PASS`).
> BiomeUpgrade live world upgrades on played saves and multi-client EWD join refusal have been verified on offline test harnesses — test
> your first upgrade on a copy of your world.

### 6.19 Better Continents settings and maps

BetterWorlds 0.11.2 reads every terrain setting and map of Better Continents 10. They shape **worlds created with 0.11.2 or later**. In an
older world the log names each one as ignored or `NOT USED`, and the world keeps its terrain. A world upgraded from Better Continents
(chapter 8) is a special case: its exported heights already contain the terrain keys, so they are not applied again.

**Every `heightmap.cfg` key.** A missing key means the default below. A value outside its range is moved into it, and the log says so.

| Key | What it does | Default | Range |
|:--|:--|:--|:--|
| `World Size`, `Edge Size` | The world radius and edge the maps cover (m). | the world's own size | |
| `Heightmap Amount` | The height scale of `heightmap.png`. Beats `Default Heightmap Amount`. | 1 | |
| `Default Heightmap Amount` | Used when `Heightmap Amount` is missing. | | |
| `Sea Level Adjustment` | Where the sea sits in the heightmap's range (0 to 1). | 0.5 | |
| `Heightmap Blend` | How strongly the heightmap is blended in: 1 is its own heights, 0.5 halves them above the sea floor. | 1 | 0 to 1 |
| `Heightmap Add` | Adds the heightmap value x Add on top. | 0 | -1 to 1 |
| `Heightmap Mask` | Uses the heightmap as a mask on the height: low ground gets lower, white keeps its height. | 0 | 0 to 1 |
| `Heightmap Override All` | true: the terrain follows the heightmap exactly. false: the game's terrain plus Better Continents' features (below). | true | true, false |
| `Heightmap Alpha` | `heightmap.png`'s alpha channel blends in the game's own terrain where it is transparent. | false | true, false |
| `Roughmap Blend` | How strongly `roughmap.png` applies. Only with Override All false. | 1 | 0 to 1 |
| `Mountain Noise` | Better Continents' alpine ridges on Mountain and Deep North ground (1 is its natural look). With Override All true. | 0 | 0 to 5 |
| `Mistlands Noise` | Crags and terraces on Mistlands ground (1 is the natural look). With Override All true. | 0 | 0 to 5 |
| `Mountains Allowed At Center` | false: ground above 76 m within 1 km of the centre is squashed to 76 m. | true (Better Continents: false) | true, false |
| `Map Edge Drop-off` | The world's edge: three choices (below). | BetterWorlds' edge | true, false |
| `Rivers` | The game's own rivers. Only with Override All false. | true | true, false |
| `Ashlands Gap`, `Deep North Gap` | The game's ocean strait around the Ashlands or the Deep North. Only with Override All false. | false | true, false |
| `Biome precision` | Painted biome borders on the ground inside each 64 m zone (below). | 0 (off) | 0 to 31 |
| `Heatmap Scale`, `Coldmap Scale` | Heat and cold = scale x the map's value (section 6.17). | 10 | 0 to 100 |
| `Forest Scale` | The size of the game's own forest and clearing patches (0.5 is the game's own). | 0.5 | 0 to 10 |
| `Forest Amount` | How much forest there is against clearings. | 0.5 | 0 to 1 |
| `Forest Factor Overrides All Trees` | Every tree kind follows the forest factor in every biome. | false | true, false |
| `Forestmap Multiply`, `Forestmap Add` | How strongly `forestmap.png` scales, or is added to, the game's forest. | 1 | 0 to 1 |
| `Skip Default Locations` | Removes the game's own locations (section 6.8). | false | true, false |
| `Override Start Position`, `Start Position X`, `Start Position Y` | Where new players arrive (section 4.14). | false | |
| `High Terrain` | Relaxes the game's height rules for very high ground (section 6.14). | Auto | Auto, On, Off |
| `Location Pin Grid` | How `locationmap.png` pixels map to places: `Exact`, or `Corner` for a map from a Better Continents export. | Exact | Exact, Corner |

The forest, start and location keys work in every world. The keys from Heightmap Blend to Biome precision need a world created with 0.11.2
or later. `Mountain Noise` and `Mistlands Noise` act only when written: Better Continents' own exports never write them. When you import a
raw Better Continents project into a new world, the importer writes `Mountains Allowed At Center = false` and `Map Edge Drop-off = true`
when the project leaves them out, because that is what they meant there.

**Override All = false: the game's biome heights over your heightmap.** (Not to be confused with Better Continents' older "game-terrain mode" below, which has no heightmap at all.) The game's own biome terrain is made over your heightmap's heights: its hills,
the Mountain biome doubling everything above 80 m (a 1,000 m peak becomes about 1,900 m), its rivers (`Rivers`), the Ashlands and Deep
North gaps when you switch them on, and roughness where `roughmap.png` asks for it. Paint the rough map in the Painter with **🪨
Roughness**: white lets the game's rough ground show, black keeps your heightmap smooth.

**Heightmap Alpha.** With `Heightmap Alpha = true`, paint **🌄 Game Terrain** in the Painter where the game's own landscape should show
instead of your heightmap; the Studio then writes `heightmap.png` with an alpha channel.

**Map Edge Drop-off, three choices.**

| In `heightmap.cfg` | What happens |
|:--|:--|
| no line (the default) | BetterWorlds' own edge, as before 0.11.2. |
| `Map Edge Drop-off = true` | Better Continents' rim drop: the land drops into the sea past World Size, also with Override All true. |
| `Map Edge Drop-off = false` | No edge at all: no ship push, no edge death, no edge water or wind; the sea goes on. With Override All false the heights also stop dropping away. Better Continents itself warns "consequences unknown!". |

**The maps.** Each is a square picture over the world's map square, like `heightmap.png`, row 0 north. Paint them in the Studio (section
4.15), or make them by hand:

| Map | What it does | Colours and legend |
|:--|:--|:--|
| `spawnmap.png` + `spawnmap.txt` | Which creatures spawn where. One answer per 64 m zone; event spawns are not touched. Sent to players. | Legend lines `RRGGBB: entries`. Entries, comma-separated: `+Name` spawns it here in every biome, `-Name` stops it, `none` stops every spawner the line does not list, a bare `Name` keeps it out of `none`; `*` is a wildcard. Example: `FF0000: +Boar, -Neck`. White = none; black = the game decides. |
| `vegetationmap.png` + `vegetationmap.txt` | Which plants grow where. `+Plant` grows in every biome of the zone (decided at its centre); `-Plant` and `none` stop plants spot by spot. Read by the server when zones are made. | The same legend as the spawn map. |
| `no_spawns_mask.png` (or `nospawns.png`) | Where no location is placed. The start temple and the location map's pins are exempt. Read by the server when locations are made. | Grey: anything above 1 % (paint it white) keeps locations out. |
| `paintmap.png` + `paintmap.txt` | The ground paint. Sent to players. | Red = dirt, green = cultivated, blue = paved, white = deep snow, opaque black = nothing. An alpha below full replaces the grass, moss and lava channel (transparent = no grass). Legend entries `mask colour: picture colour`, for example `FF0000: 8B4513` makes brown pixels dirt; an unlisted colour is its own mask colour. |
| `mossmap.png` | The Mistlands ground cover. Sent to players. | Grey: white = full moss, black = none. With a moss map the Mistlands have moss only where it says. |
| `terrainmap.png` + `terrainmap.txt` | The ground textures, apart from the biomes. Sent to players. | Legend entries `ground: picture colour`, for example `Meadows: 00FF00`. A ground is Meadows ... Ocean, `Default` (the game's own ground), a paint colour or an Expand World Data biome. Without a legend file the built-in one applies, and black is `Default`. |
| `roughmap.png` | Where the game's rough terrain shows (Override All false only). Sent to players. | Grey: white = rough, black = smooth. |
| `forestmap.png` | More forest where it is whiter (section 6.14). Every world reads it. | Grey. |

Better Continents' legend quirks, kept so that its maps work unchanged:

* In a spawn or vegetation legend, **a line that starts with `#` is a comment**. Write `FF0000: +Boar`, never `#FF0000: +Boar`.
* In a spawn or vegetation legend, **the last entry of a colour wins**; white is always the first entry, "none", so a later white line
  replaces it. In a paint or terrain legend the first entry of a colour wins, and there are no comments.
* A number that does not read loses the whole paint or terrain legend, but only ends a spawn or vegetation legend at that line.
* Colours are written `RRGGBB` (or `RRGGBBAA` with an alpha).

**The paint map covers everything.** Better Continents reads a paint map at every point. Where you painted nothing, the Studio writes
"nothing" (no dirt, field or paving; the grass, moss and lava stay), and that also **replaces the Deep North's own snow cover**. Better
Continents' own export avoids this only by sampling the game's ground everywhere, which `bw_export` does too (its paint map). Roads still
paint over the paint map, and a lava map still decides the Ashlands' lava.

**Biome precision.** Normally the ground textures, grass, plants and spawn points change biome in steps of a 64 m zone. With
`Biome precision = N` in `heightmap.cfg`, they follow your painted biome borders on N + 1 cells per zone: 5 gives about 11 m, 31 about 2 m.
0 is off. The cost is time spent building terrain: every zone samples the biome (N + 2) x (N + 2) - 4 times, 45 at 5 and 1,085 at 31. Measure it on
your own world with `bw_ground_bench` (run it on a painted world with an imported heightmap, the costly case); `bw_ground` shows what the
world uses. The Studio sets it on the Better Continents keys card, and its preview stays on the 64 m grid.

**The twin guard and `bw_twins`.** A world created with 0.11.2 or later keeps a second copy of the same plant off the spot of the first (1 m,
within its zone), as Better Continents does. Older worlds can hold such twins, for example where a zone was filled twice. To find and
remove them:

1. `bw_twins` counts the twins: exact ones (two copies on one spot) and near ones (the same plant within 1 m). On a client it counts only
   the area around you; `bw_twins server` asks the server (admins), which holds the whole world.
2. `bw_twins remove` shows what a cleanup of the exact twins would delete; `bw_twins remove 1` takes near ones within 1 m too.
3. Back up the world, then run `bw_twins remove confirm` (or `remove confirm 1`). The copy nearest the ground stays, and what players
   made is never removed. Removal runs where the world is: single player, the host, or `bw_twins server remove confirm` on a dedicated
   server. This cannot be undone.

> **Not yet tested in game:** the terrain keys, the rough map, the edge choices, every map above, biome precision and the twin guard.

### 6.20 Better Continents noise and presets

Better Continents' **noise stack** shapes the base height of the land with layers of noise, seeded by the world's seed, so every seed gives
another world. BetterWorlds keeps it in `noisestack.json`. It works in **worlds created with 0.11.2 or later**.

* **With no `heightmap.png`, the noise is the whole world.** The game makes its own hills, mountains, rivers and biomes over it, as on a
  Better Continents preset world. Heightmap Override All does not apply then.
* **Over a heightmap**, the noise is laid on top of your heights.

**The four presets: Continents, Pangaea, Swirls and Vanillaish.** They come with the Studio, in `Studio/presets/`. To use one:

1. In the Studio, open the hub's **Master World Overview** tab, card **Better Continents Noise & Presets**, and press the preset's
   button. It loads the preset's noise as the whole world, with its `heightmap.cfg` keys (Override All off, no mountains at the centre, the
   map edge drop-off, Sea Level Adjustment 0.52).
2. Look at the preview, which shows the result at your project's seed. Send the design to **Templates for new worlds**, and create a new
   world.

Or, in game or on a dedicated server: type `bw_import presets`, then `bw_import <number>`, and create a new world (an admin types it on
their client for a dedicated server). If the templates still hold maps from an earlier design (`heightmap.png`, `biomemap.png`, a heat,
rough or spawn map and so on), the import sets them aside as `<name>.bak` and names each one in its report, so the new world gets the preset
alone. Send to Game does the same when you send a noise-only design (section 4.8).

**Your own noise.** The same card has a layer editor with Better Continents' fields and ranges (noise, noise warp, mask, mask warp, blend
mode), **+ Layer**, **+ Noise world**, the shape (**the whole world (no heightmap.png)** or **over the heightmap**), **GlobalScale**, a
preview of the final base height or of one layer, and buttons to load, download or remove `noisestack.json`. Export ALL, Send to Game and
Load from Game carry the file. In game, `bw_noise info` (or `info full`) shows what the world uses, and `bw_noise reload` reads the file
again in design mode.

In "whole world" mode, the hub's single **⛰️ heightmap.png + .cfg (16-bit)** and **🗺️ biomemap.png** buttons still export those maps. Use **Export ALL** or
**Send to Game**, which write `noisestack.json` and `heightmap.cfg` only, so that the game decides the biomes over the noise.

> **Not yet tested in game:** the noise stack and the presets. The noise matches Better Continents' own code in offline tests.

### 6.21 World export and import

**Export a world: `bw_export` and the Export tab.** Any loaded world, a vanilla seed included, can be turned into a project folder that
the Studio and `bw_import` read: heightmap (with fine heights), biome, forest, heat, cold, lava, moss, paint, alt-biome and location maps,
`heightmap.cfg` and `world.json`. Only the generated world is exported: buildings and hoe or pickaxe edits are not.

1. Open the F7 Studio, tab **Export**.
2. Under **Maps**, untick what you do not need (Heights, Biomes, Locations, Forest, Heat, Cold, Alt biomes, Lava, Moss, Paint, Sources).
   **Sources** carries the maps nothing samples (spawn, vegetation and terrain maps, the exclusion mask), a baked town and the world's own
   Better Continents source files.
3. Under **Encoding**, pick the **Size** (1024 to 16384 px; 4096 is a good start, and 2048 or more keeps the alt biomes exact),
   **Heightmap Amount**, **Sea Level** and **Heat Scale** (the line below says what height range and steps that gives), **Fine heights**
   (auto, off, 4 bits, 8 bits) and **Map edge** (as the world, rim drop, no edge).
4. Press **Start export**. A bar shows progress; **Cancel** stops it and deletes the half-made folder. Keep the world loaded: leaving it
   cancels the export. A 16384 px export takes a few minutes.
5. When it is done, **Open the folder** or **Copy the folder path**. The folder is
   `BepInEx/config/BetterWorlds/projects/<world>/export-<date and time>/`.

From the console: `bw_export` uses the defaults, `bw_export 8192 nolava nopaint` changes them, `bw_export help` lists every option, and
`bw_export status` and `bw_export cancel` do what they say. On a dedicated server an admin types `bw_export server <options>`: the server
exports to its own disk and answers back. On a client, the location map is not complete (only the locations your map shows); export on
the machine that runs the world for that.

**Export settings**, section `[Export]` of `com.wubarrk.betterworlds.cfg`:

| Key | Default | Meaning |
|:--|:--|:--|
| `Allow Export` | true | Whether connected players may export. The machine that runs the world always may. On a client, the server's value is used. |
| `Hud` | false | Shows an export status box in game. On a client, the server's value is used. |
| `Hud Hotkey` | F10 | Shows or hides the status box while Hud is on. |
| `Default Size` | 4096 | The size when none is given. |
| `Default Heightmap Amount` | 1 | The amount the heights are encoded for. |
| `Default Sea Level` | 0.5 | The sea level the heights are encoded for. |
| `Largest Size` | 16384 | The biggest export this machine makes (4096, 8192 or 16384). |

**Import: `bw_import`.** It imports a Better Continents world export, a Better Continents project, one of its presets or a BetterWorlds
project folder (a `bw_export` folder too) into the templates. Worlds created afterwards take it; a world that exists keeps its own maps.

1. `bw_import list` shows the folders it can find, newest first (Better Continents' export folders and
   `BepInEx/config/BetterWorlds/projects`), then the presets. `bw_import presets` shows only the presets.
2. `bw_import <number>` imports one from the last list, `bw_import newest` the newest folder, and `bw_import <folder>` a folder by its
   path.
3. `bw_import status` shows the last import's report. With no word, `bw_import` prints its help, so a typo never imports anything.

It runs on the host, in single player or at the main menu. On a dedicated server an admin types it on their own client: it runs on the
server and the report comes back. **F7 > Utilities & Layers > Import project** (section 5.8) does the same import from a list.

What the import does with a Better Continents folder:

* A biome map in its own colours (`biomemap.txt`) is converted to BetterWorlds' colours, and its Expand World Data biomes go into
  `biomemap_names.json`. Before 0.11.2 such a map was read as the nearest default biome.
* The alt-biome settings of its cfg go into `altbiomes.json`. An export plants its alt biomes only (Mode PlantedOnly), so no random alt
  biomes are added on top.
* The heightmap's own record of the amount and sea level it was exported for fills those keys when the cfg lacks them, and the log warns
  when the cfg disagrees.
* Its spawn, vegetation, paint, moss and terrain maps, the exclusion mask and a cold map come in, also from its `sources/` folder.

`python3 betterworlds.py --migrate <folder>` follows the same rules outside the game (section 4.13).

> **Not yet tested in game:** the export, `bw_export server`, and the import of real Better Continents exports.

## 7. Multiplayer and servers

### 7.1 Joining a server

1. Run the same BetterWorlds version as the server.
2. The server sends the world's size first (section 6.12), and your game switches to it before the world starts. If the server also has
   maps or other large files for the world, it holds your join and sends them. You see a gold bar at the bottom of the screen:

| Stage | Text |
|:--|:--|
| Checking your cache | `BetterWorlds: checking the world maps you already have…` |
| Waiting for a slot | `BetterWorlds: waiting for other players' downloads (place N of M)…` |
| Downloading | `BetterWorlds: downloading world maps from the server… 42% (12.3 / 29.1 MB)` |
| Installing | `BetterWorlds: installing the world maps…` |
| Starting | `BetterWorlds: starting the world…` |

A join that needs no download shows nothing. Then the game's normal loading screen takes over. **You never copy map files by hand:** the
server sends the world's maps (heightmap, biome map and `biomemap_names.json`, alt-biome picture, forest, heat, cold, lava and rough maps,
`noisestack.json`, Better Continents' spawn, paint, moss and terrain maps with their legends, and a baked town) when you join, checks each
piece, and your game keeps them. The location-pin picture, the vegetation map and the location exclusion mask stay on the server and are
never sent.

A server operator can spare players a long first download with a `.bwworld` cache file (`bw_cache`, section 5.10).

Maps are cached on your computer by content, so a reconnect downloads only what changed, and an interrupted download resumes. The cache
lives in the game's local save-data folder under `BetterWorlds/cache` (on Windows normally under
`%USERPROFILE%\AppData\LocalLow\IronGate\Valheim`). It is limited by `[Multiplayer] MapCacheMaxMB` (default 1024, range 64 to 65,536); you
may delete the folder. A single file may be at most 256 MiB and a join at most 512 MiB.

> **Not yet tested in game:** the whole join and download process.

### 7.2 Version rules, and which mods a player needs

If a server's world uses BetterWorlds terrain and your game does not match, the server refuses you with a message that names the
difference (section 9.4). The fix is to install the server's exact BetterWorlds version. 0.11.2 changes how worlds are generated, so 0.11.1
and 0.11.2 do not mix: a 0.11.1 game cannot join a 0.11.2 server. A world with no BetterWorlds terrain input stays open to vanilla
players. If the server's `[Multiplayer] RequireMatchingClients` is `false`, mismatched players are kept but their terrain
will probably not match the world. The exceptions are a world whose size is not the standard one, and a world with a baked town: they
always require a match.

BetterWorlds' join protocol is **9**. It is a number that changes whenever what the server and your game send each other changes, so
the server and every player must run the same build of BetterWorlds; an older or newer one is refused with the message in section 9.4.
(Protocol 7 added the world's size, 8 the alt-biome files, and 9 the baked town rule and updates that need no terrain rebuild.)

| A player on a BetterWorlds world needs | When |
|:--|:--|
| BetterWorlds' **Director** and the six modules that shape ground: **Caves, Lands, Mountains, Oceans, Routes and Lakes**, all at the server's versions | Always, when the world uses BetterWorlds terrain. Roads and rivers carve the ground, so Routes and Lakes must match too. |
| **BetterBakes**, at the server's version | When the world has a baked town. This is checked even if `RequireMatchingClients` is off. |
| **BetterDungeons**, at the server's version | When the world's dungeon table gives dungeons creatures or chests. Also checked when `RequireMatchingClients` is off. |
| **Expand World Data** | When the world's biome map uses Expand World Data biomes (`biomemap_names.json`). A game without it is refused, with the biomes named (section 6.18). This is checked even if `RequireMatchingClients` is off. |
| **Weather** | To see Devastating Storms (a game without it has no event of that name). Weather, Towns, Locations, Vegetation and Spawns versions are not compared. |
| Nothing | On a world BetterWorlds does not shape, and on a vanilla server. |

Every module has its own version since 0.11.0, so when one of those modules is updated its players mismatch until they update too.

### 7.3 Who can edit, and when

* The host and a dedicated server's admins can edit. A regular player sees read-only copies of the server's data.
* An admin on a client can edit only while the world is in design mode. Their changes are uploaded to the server, which checks
  everything (admin status, size, content, no conflicting change by another admin), applies it and pushes it to everyone. If the server
  refuses, your change is undone on your machine and the status says why.
* To make someone an admin, add their player ID to the server's `adminlist.txt` (as for any Valheim admin).
* **Crossplay**: admins who connected through crossplay cannot edit by default, because their identity cannot be verified. The
  server operator can set `[Multiplayer] AllowCrossplayDesignAdmins = true`. Steam players are always allowed once they have joined.

While design mode is on with other players connected, every edit changes their world live. Finish design when the world is ready.

### 7.4 Running a server

* Install the same plugins as the clients. Put your design files in the server's `BepInEx/config/BetterWorlds/` (templates) or in a world's
  folder.
* **A dedicated server creates a new world by itself** from the templates the first time it starts a world name that has no save, in
  design mode (section 2.3). So put **every template in place before that first start**: `world.json` (section 6.12), `roads.json`,
  `rivers.json`, `clearmask.clear`, a baked town, the maps and the module files, in the server's `BepInEx/config/BetterWorlds/`.
  `[Worlds] AdoptTemplatesIntoNewWorlds` must stay `true`. The server log should say how many template files it took; if the number
  is small, stop the server, fix the templates, move the new world's folder and its `.db` and `.fwl` out of the way (move them, do
  not delete them) and start again. An **admin** ends design mode from a game with **F7 > Utilities & Layers > Finish design**. A world that
  already exists cannot be resized, and `world.json` does not belong in a world's folder.
* The server checks the game's normal rules (version, ban list, capacity, password) before it sends anything, so a player who would be
  refused costs no bandwidth.
* At most two joins stream maps at the same time, and one per IP address; the rest queue.
* Valheim limits each Steam connection to 150 KB/s. While a join transfer runs, the server raises that one connection to
  `[Multiplayer] MapTransferRateKBps` (default 3072; 0 leaves Valheim's rate). Crossplay connections cannot be raised, so they download
  slowly. A first join with 30 MB of maps otherwise takes minutes.
* Config keys, all in `BepInEx/config/com.wubarrk.betterworlds.cfg`:

| Section | Key | Default | Meaning |
|:--|:--|:--|:--|
| Sync | `Lock Configuration` | true | ServerSync admin lock: only the server config and `adminlist.txt` admins may change server-owned settings. |
| Poles | `Fix Poles On Stretched Worlds` | true | Fixes Deep North snow paint, polar weather, and calm sea on stretched worlds (ServerSync). |
| Poles | `Pole Shader Swap (experimental)` | false | Relocates Valheim's compiled-in Ashlands and Deep North GPU shaders to painted regions or stretched rings (ServerSync). |
| Poles | `Pole Shader Regions` | true | When `Pole Shader Swap` is on, drives object/terrain polar look by painted region instead of a fixed circle (ServerSync). |
| Poles | `Allow Pole Shader Overrides` | false | Lets other mods override pole shader regions or ring scale through `WorldRegionShader.API` (ServerSync). |
| Compatibility | `Mod Compatibility For Valheim 1.0.30` | true | Read by `BetterWorlds.Compat.dll` at startup for Valheim 1.0.30+ soft-reference/dictionary shims. |
| Compatibility | `Claim Pole Fixes Early` | true | Read by `BetterWorlds.Compat.dll` at startup to claim snow-paint and weather-ring hooks early. |
| BiomeUpgrade | `GatedBiomes`, `Built-in Wastes Rule` | `wastes`, true | Added EWD biomes gated outside explored ground when BiomeUpgrade is installed (ServerSync). |
| Multiplayer | `RequireMatchingClients` | true | Players must run the same BetterWorlds modules when the world uses BetterWorlds terrain. |
| Multiplayer | `MapTransferRateKBps` | 3072 | Send rate for one joining player, in KB/s. |
| Multiplayer | `AllowCrossplayDesignAdmins` | false | Let crossplay admins edit in design mode. |
| Multiplayer | `MapCacheMaxMB` | 1024 | Client map cache limit. |
| Worlds | `AdoptTemplatesIntoNewWorlds` | true | Copy the templates into each new world. |
| Worlds | `AdoptTemplatesIntoLegacyWorlds` | true | Copy the templates once into worlds made before 0.11.0. |
| General | `BCLegacyMode` | false | Keeps the land shaping out of worlds created or first loaded while it is on. |
| AltBiomes | `Enabled` | true | Off hands every alt biome back to the game (restart needed). |
| AltBiomes | `ShowAltBiomeNames` | true | Show an alt biome's name on the map labels (per player). |
| Maps | `Max Map Size`, `Compact Maps`, `Map Memory` | 16384, Auto, 512 | Per machine, never sent: the biggest map picture read, whether big maps are tiled, and the tile memory in MB (section 6.14). |
| Export | `Allow Export`, `Hud` | true, false | Whether connected players may export the world, and the export status box; the server's values apply on its clients (section 6.21). |
| Export | `Hud Hotkey`, `Default Size`, `Default Heightmap Amount`, `Default Sea Level`, `Largest Size` | F10, 4096, 1, 0.5, 16384 | The export's key and defaults (section 6.21). |
| DesignMode | `Debug Reset Command` | empty | A console command that runs instead of design mode's zone regeneration (section 5.4). |
| LiveBridge | `Enabled` | false | The local Live Bridge. |
| LiveBridge | `Port` | 28989 | Its port. |

One more key is in `BepInEx/config/com.wubarrk.betterworlds.lands.cfg`: `[Worlds] ParallelBiomeGridLoad` (default `true`) builds the biome
grid of a big world on every processor core when the world loads or a player joins. It affects nothing in a standard-size world. Turn it
off only if a world fails to load after the log line `[BiomeGrid] The parallel build of the biome grid failed`.

* Files such as `weather.json` and `routes.json` are pushed live to connected players when you change them. Terrain and map files are
  frozen for the session when design mode is off; connected players must reconnect to get a changed copy.

## 8. Better Continents worlds

A world made with the Better Continents plugin (usually settings version 11 or 12; older versions count too) keeps running on that plugin, exactly as before: alt-biomes,
wide sectors, baked placements and its own multiplayer sync. This is the **legacy fallback**. Keep `BetterContinents.dll` installed for
such worlds. BetterWorlds leaves their terrain alone, turns design mode off and shows a banner in **F7 > Utilities & Layers**.

* Without the Better Continents plugin, such a world shows a message instead of silently generating different terrain: "...the Better
  Continents plugin is not installed ... Do not play it like this: the terrain would not match the save."
* Terrain files you send to such a world are written but ignored until it is upgraded.
* BetterBakes stays out of such a world too: Better Continents runs its own baked layer.

### 8.1 Upgrading to a BetterWorlds v13 profile

The upgrade is optional. It uses Better Continents' own exporter to capture the world's heightmap and biome map into a BetterWorlds
profile, then finishes the next time you start the world. The terrain follows the old terrain closely but not to the metre, so buildings
on steep ground can sit a little higher or lower. It also carries over the fine heights (when the world needs them), the forest map, the
heat map, the **alt biomes** exactly as they were planted, and the **baked town** (when BetterBakes is installed). Since 0.11.2 it also
carries:

* the **cold map** (with its Coldmap Scale) and the **lava** as Better Continents drew it (`lavamap.png`);
* the **spawn, vegetation, paint, moss and terrain maps** with their legends, and the **location exclusion mask**;
* the **biome precision**;
* the **Expand World Data biomes** of its biome map (into `biomemap_names.json`; a biome map in Better Continents' own colours is
  converted);
* **"no map edge"** (Map Edge Drop-off = false): an edgeless Better Continents world stays edgeless.

Before 0.11.2 the spawn and vegetation maps, the mask and the biome precision were lost without a warning. The banner and the result
list what was carried. The upgraded world also gets a `maps_worldgen.json` that keeps the Ashlands, the Deep North and the lava where
Better Continents had them.

What it still loses is Better Continents' game-terrain mode as a setting (the exported heights hold the terrain it made), the
random-placement rules of its alt biomes (a fixed seed, multipliers and overrides, which are frozen into the planting), and its in-game
bake undo folder (run `bc_bake unbake world confirm` first if you want those buildings to stay editable). Better Continents' calm Deep North
sea is not switched on either (section 6.17). The upgrade warns about what applies, and for a world that leans on those, staying on Better
Continents is still safe.

**The world's edge.** The upgrade now asks Better Continents for heights that already include its drop at the rim, so land that Better
Continents had dropped into the sea at the world's edge stays sea. (A 0.11.1 upgrade could leave land standing there.) Worlds upgraded
before 0.11.2 are not changed.

The upgrade does keep the world's **size and save**. The upgraded world gets a `world.json` with Better Continents' own World Size and Edge
Size (section 6.12), so a wide world (one made with wide sectors, up to 65.5 km) keeps its size, and its save loads as it was. The layout is
`scaled` for worlds Better Continents made since its version 0.10 and `vanilla` for older ones, which were made that way.

A Better Continents world bigger than 16.35 km that was saved without wide sectors is converted the first time the upgraded world loads:
the objects far from the centre are written in saves of their own, and the game first keeps a copy of the old save beside it
(`<world>_backup_<date and time>`). After that, do not press **Revert upgrade** or open the world in a game without BetterWorlds: Better
Continents would write those objects twice. Restore the backup copy instead if you want to go back.

You need: the host or single-player game, the Better Continents plugin installed, the world loaded, and the save **not** in Steam Cloud
storage.

1. Make a copy of the save and of the Better Continents settings file.
2. Open **F7 > Utilities & Layers**, the **Better Continents world** section.
3. Pick **Map size:** 2048, 4096 (default), 8192 or 16384 px. The 16384 export takes a long time and makes large pictures; the game reads
   it as compressed tiles, and the in-game biome brush cannot paint on it. The upgrade refuses 16384 before it starts if `[Maps] Max Map
   Size` is below it or `Compact Maps` is Off.
4. If a red warning appears, read it. Tick **I understand, upgrade anyway** to continue. A **Carry alt biomes** box (ticked) brings the
   alt biomes over; untick it to leave them behind.
5. Optionally tick **Allow clipped high terrain (not recommended)**. Otherwise, an export that would cut off high peaks stops with a message.
6. Press **Upgrade to v13**. Better Continents samples the world in the background (minutes; keep playing and do not quit; a 45-minute limit
   applies). The bar shows progress.
7. The panel then says `Upgrade prepared. Quit to the main menu and start this world again to finish: the Better Continents settings file is moved aside at that moment.`
8. Quit to the main menu and start the world again. Before Better Continents reads the world, its settings file is copied (and checked)
   into this world's BetterWorlds folder and removed from the save. The world now runs as a normal v13 world.

An upgraded world keeps design mode **off**; press **Resume design** if you want live editing. Keep `[General] BCLegacyMode` at `false`
when you first load an upgraded world, or the Lands and Mountains modules stay out of it.

**Revert upgrade** puts the settings file back from its verified copy and restores the profile files the upgrade replaced; the world
returns to Better Continents the next time it starts. It is also the button that finishes cleaning up an interrupted upgrade (a note then
reads `A previous upgrade or revert was interrupted. Press Revert upgrade to finish cleaning up.`).

**Clean up old BC exports** deletes the export copies the upgrade left in `BepInEx/config/BetterWorlds/legacy_bc_exports/`. They are only
copies.

Only the host (single player) or the dedicated server itself can upgrade or revert: on a dedicated server, run the console command
`bw_bcupgrade` in the server's own console, not through an admin connected as a client (that is refused): `status`, `start
[2048|4096|8192|16384] [confirm] [clipok] [noalt]`, `revert`, `cleanup`.

> **Not yet tested in game:** the upgrade end to end through Better Continents' exporter. Its file steps (copy, apply, revert, and recovery
> after an interruption) were tested against temporary folders and 117 real settings files. What 0.11.2 adds (the new maps and settings it
> carries, the edge) is checked offline only.

## 9. Troubleshooting

Messages are quoted as they appear. `<x>` stands for a value filled in at run time.

### 9.1 Install and first start

| Symptom | Cause and fix |
|:--|:--|
| `BepInEx/config/BetterWorlds/` does not exist | The game has not run with the plugins yet. Start Valheim once. |
| Nothing from BetterWorlds in game, no **F7** window | Not all fourteen DLLs are installed, or the dependencies are missing. Install all of them. A module will not load without the Director. |
| In `BepInEx/LogOutput.log`: `Director patch <Name> could not be applied: <reason>` | A Valheim update changed something a patch needs. The other patches still apply. Report the line with your game version. |
| The F7 key does nothing | The key is used by another mod, or the chat or console has focus. Change `[Studio] ToggleKey`. |
| F7 opens Better Continents' export window as well; top left: `F7 opens Better Continents' export window too: see the studio's top line.` | Both mods use the key and Better Continents' Hud is on. Change `[Studio] ToggleKey` in `com.wubarrk.betterworlds.cfg`, or Window Hotkey (or Hud) in the Export section of `BetterContinents.cfg` (section 5.1). |
| The launcher stops with `Python 3 (3.8 or newer) is required to run the BetterWorlds Studio launcher, and none was found.` | Install Python 3.8 or newer from python.org (on Windows tick "Add python.exe to PATH"), or open `Studio/index.html` without the launcher (section 2.4). |

### 9.2 Studio and Send to Game

| Message or symptom | Cause and fix |
|:--|:--|
| `Start the launcher (betterworlds.py) to send worlds straight into your mod manager profile.` | The page was opened from a file, or from another web server. Run the launcher and open its address. **Download .zip instead** works meanwhile. |
| `The launcher found no mod-manager profile, game or server folder.` | Nothing detected. Use **Add a folder that is not listed...** with a profile or `BepInEx/config/BetterWorlds` folder. |
| `folder not found: <p>`, `no BepInEx folder found in <p>. Pick the profile / game / server folder that contains BepInEx.`, `path must be absolute` | The folder you added is wrong. Give an absolute path to a folder that contains `BepInEx`. |
| `BetterWorlds is not installed in this profile: the files are written, but nothing will read them until you install it.` | Install the mod in that profile. The files stay in place. |
| `world '<key>' does not exist in this target (BetterWorlds creates a world's folder the first time the world is loaded)` | Load the world once in game, refresh the target list, or send to **Templates for new worlds**. |
| Warning `These are templates: they apply to worlds created from now on. Existing worlds keep their own copy.` | Expected when you send terrain files to templates. Create a new world to use them. |
| Warning `World '<key>' is not in design mode: <files> apply on the next load only with F7 > Utilities > Resume design / allow live worldgen edits.` | Press **Resume design** in game, or unlock for the session, and reload. |
| Warning `Better Continents owns this world's terrain; these files (<files>) are ignored until you upgrade it to v13 in F7 > Utilities.` | Upgrade the world (chapter 8) or keep it on Better Continents. |
| Warning `Valheim is currently running with this profile...` or `Valheim appears to be running...` | The game is running. Terrain files apply when a world loads; reload the world. |
| `Host header not allowed`, `Origin not allowed`, `cross-site request refused`, `missing X-BetterWorlds-Launcher header` | A request did not come from the launcher's own page. Open the Studio at `http://localhost:<port>/` or `http://127.0.0.1:<port>/`. |
| `request body too large (limit 600 MiB)` | Send a smaller raster size, or untick **Terrain maps**. |
| `cannot reach the launcher (is betterworlds.py still running?)`, `the launcher did not answer in time` | Restart the launcher and reload the page; use a smaller raster size. |
| `Nothing was installed: <error>` | The launcher refused the request; nothing was written. Read `<error>`. Your project is unchanged. |
| `Loading failed: <reason>. The project was left as it was.` | A map from the game was damaged or unsupported. Nothing changed. |
| `Browser storage is full: your latest edits are NOT saved. Export the project (Project tab) and clear old paint strokes.` | Save the studio project file, then press **Clear** on paint strokes. |
| The project is empty on another page or after restart | Different address, port, or a private window. Always use one launcher address. |
| Painted biomes or sea level have no effect in game | They travel only inside the map files. Send with **Terrain maps** ticked. |
| I changed the radius in the Studio and my world is still the old size | A world's size is fixed when the world is created. Send the design to **Templates for new worlds** and create a **new** world (section 6.12). |
| `a world's size is fixed when it is created; world.json only goes into the templates` | The launcher refused to put `world.json` into an existing world. Send it to **Templates for new worlds**. |
| Warning `Removed <files>: a heat, cold or lava map belongs to the design it was made with, and this install brings a new heightmap.png and heightmap.cfg without it (the old file is in the backup folder).` (or the same for a roughmap) | Expected: your new design has no such map, so the old one went. It is in the backup folder. If you wanted it, **Load from Game** first, then send again (section 4.8). |
| Warning `Removed <files>: Better Continents' spawn, vegetation, paint, moss, terrain and forest maps, the exclusion mask and their legends belong to the design they were made with ... Load from Game first to keep a world's maps in the design.` | The same for Better Continents' maps. Load from Game first to keep them in your design. |
| Warning `Removed biomemap_names.json: it names the Expand World Data colours of the biome map it came with, and this install brings a new biomemap.png without one ...` | Your new biome map uses no Expand World Data biomes, so the old names file went. Expected. |
| A red warning that the Ashlands cover a large share of the world | A world bigger than the standard size has the `vanilla` layout, so the game's Ashlands ring covers the outer world. Choose `scaled` (section 4.3). |
| The Painter's Expand World Data card says a biome you painted is missing from the files you loaded | The new files no longer have that biome (renamed or removed). The Studio keeps your paint; put the biome back in Expand World Data's files, or paint over it. |
| Items from the default world appear in the game | A fresh browser starts on a demo world. Delete them or start a **New World**; the export warns you. |
| Mountain peaks are flattened at the top | Peaks are clamped to game Y 50 to 600 (Studio 20 to 570). |
| A big world has a coarse or smeared heightmap | The maps cover the whole world in one image. At 16,384 px a 100,000 m world gets about 12 m per pixel (25 m at 8192 px), and the Studio keeps at most 1024 px. Use a full-resolution heightmap made for that size, and a fine-heights picture (sections 6.12 and 6.14). |
| An imported heightmap lands in the wrong place or the wrong size in a big world | The maps must cover 2 x (World Size + Edge Size) metres. Check `heightmap.cfg`, or remove its World Size and Edge Size lines so the world's own size is used. |

### 9.3 Live Bridge

| Message | Cause and fix |
|:--|:--|
| `Paste the Live Bridge token first (F7 > Utilities in game, or live_bridge_token.txt).` | Copy the current token; it changes every launch. |
| `Cannot reach the game. Is Valheim running with [LiveBridge] Enabled = true?` | Start the game and enable the bridge. The Studio always uses port 28989. |
| `Wrong or missing token. Copy the current token from the game (it changes every launch).` | Copy the new token. |
| `The game refused this page's origin. Open the studio from file:// or http://localhost.` | Open the Studio through `localhost` or `127.0.0.1`. |
| `The game only lets the host or an admin change the world (you are a regular player on this server).` | Ask the host or an admin. |
| `World generation is locked while a world is loaded. Unlock live worldgen edits in the game (Utilities tab) or apply the files in the main menu.` | Turn on design mode, unlock for the session, or send at the main menu. |
| `Valheim refused the teleport: another teleport is still running, or the last one was less than 2 seconds ago. Wait a moment and try again.` | Wait two seconds. |

### 9.4 Joining a server

| Message | Cause and fix |
|:--|:--|
| `BetterWorlds: this server's world uses BetterWorlds terrain and your game doesn't match it: <reason>. Install the same BetterWorlds version as the server, then reconnect.` | Install the server's exact BetterWorlds version. `<reason>` names the difference (a vanilla client, a different module version, a missing module). A 0.11.1 game on a 0.11.2 server is refused this way. |
| `BetterWorlds: the server removed you because your BetterWorlds does not match its world.` | Same fix. |
| `BetterWorlds: the server uses profile protocol <n>, this client expects 9. Update BetterWorlds on both sides.` / `BetterWorlds: incompatible server profile.` | Update the older side. |
| `BetterWorlds: this server's world uses BetterWorlds terrain and your game doesn't match it: Better Baked Placements (BetterBakes) <version> is missing (this world uses it). ...` (or `... BetterBakes: server <v>, you <v>`, or `... your game doesn't run BetterWorlds, and this world needs Better Baked Placements ...`) | The world has a baked town. Install the BetterBakes plugin, at the server's version (it comes with the same BetterWorlds package). Nothing waives this, because without the layer you would fall through the town. |
| `BetterWorlds: this server's world uses BetterWorlds terrain and your game doesn't match it: Better Dungeons (BetterDungeons) <version> is missing (this world uses it). ...` (or `... BetterDungeons: server <v>, you <v>`) | The world's dungeon table has creatures or chests, so every player needs the BetterDungeons plugin, at the server's version (it comes with the same BetterWorlds package). Install it and reconnect. |
| `BetterWorlds: the world file 'biomemap_names.json' from the server could not be loaded on your machine: this world's biome map uses Expand World Data biomes (<names>) and Expand World Data is not installed on your machine. Install the same Expand World Data as the server. ...` | The world paints Expand World Data biomes. Install Expand World Data, at the server's version, and reconnect (section 6.18). |
| `BetterWorlds: the world file '<file>' from the server could not be loaded on your machine: <why>. ...` (another file, for example `spawnmap.png`) | Your game could not read one of the world's maps, so your world would differ from the server's. Reconnect; if it keeps happening, check that you run the server's exact BetterWorlds version. |
| `BetterWorlds: the server's world profile did not arrive completely (<a> of <b> parts after 20 s). Reconnect; if it keeps happening, the server's BetterWorlds is probably a different version.` | Reconnect and check versions. |
| `BetterWorlds: not enough disk space for the world data: it needs about <x> MB and only <y> MB are free where the cache lives (<dir>). Free some space and reconnect.` | Free disk space, or lower `[Multiplayer] MapCacheMaxMB`. |
| `BetterWorlds: a piece of <file> arrived damaged. Reconnect to try again.` / `BetterWorlds: <file> arrived damaged (checksum mismatch). Reconnect to try again.` | Reconnect; an interrupted download resumes. |
| `BetterWorlds: the connection to the server was lost while the world data was being sent. Reconnect to continue where it stopped.` / `BetterWorlds: the server stopped sending the world data (nothing for 30 s). Reconnect to continue where it stopped.` | Reconnect. |
| `BetterWorlds: the world data could not be delivered: <why>. Reconnect to try again.` | The server gave up on your transfer (stalled, took too long, a file changed while you joined, or no confirmation within 60 s). Reconnect. |
| `BetterWorlds: the server did not start the world within 90 s after the world data was delivered. Reconnect to try again.` | The server was busy. Reconnect and check the server log. |
| `BetterWorlds: the server's profile is unreasonably large.` | Server operator: reduce the synced JSON files. |
| `BetterWorlds: this game could not set up the size of the server's world (see the BepInEx log). Reconnect; if it keeps happening, the server's BetterWorlds is probably a different version.` | Your game could not switch to the server world's size (a big world needs patches that the game build or another mod blocked). Read the `[WorldSize]` and `World size:` lines in your `BepInEx/LogOutput.log`, and check the versions. |
| The first join takes minutes | Valheim limits the connection to 150 KB/s. The operator can raise `[Multiplayer] MapTransferRateKBps` (Steam connections only). |
| Joined, but the terrain looks wrong | Check that the BetterWorlds versions match. The client log shows `Your BetterWorlds differs from the server's (<differences>); the server tolerates it, but terrain may not match.` when the server is not strict. |
| `This server did not send a BetterWorlds profile (vanilla or older BetterWorlds server). All BetterWorlds worldgen is OFF for this session ...` (client log) | Expected on a vanilla server. |

### 9.5 Editing in game

| Message or symptom | Cause and fix |
|:--|:--|
| `Design mode is off for this world (F7 > Utilities > Design mode). The world-level brushes only work in design mode.` | Press **Resume design** (host or admin). |
| `[DesignMode] <module> reported a worldgen change, but design mode is off for this world; nothing was pushed or rebuilt.` | Same. |
| `'<name>' is a worldgen input and this world is frozen. Not written. ...` | The world is frozen. **Resume design**, or tick **Allow live worldgen edits this session**. |
| `Admin/host only: <action>` | You are not the host or an admin. |
| `Only the host or an admin can edit the world.` / `Load a world first.` | As written. |
| Status `waiting for your confirmation: zones with player builds are in the edit area`, and nothing else happens | A confirmation card is open and later edits wait behind it. Answer it (section 5.6). |
| Status `edit not applied to the running world (cancelled); the files were already changed on disk` | You cancelled the card. The file stays changed and takes effect at the next load unless you revert it. |
| Status `FAILED: ...` (for example the terrain or biome stage timed out) | Nothing was regenerated. Look at the log lines starting `[DesignMode]` and `[BiomeGrid]`, then edit again. |
| Status `zone regeneration not started (...)` | For example the world's locations are still being generated, or you are on a client. Wait or do it on the host. |
| An edit changed terrain but trees and buildings stayed | An unlocked live edit does not regenerate zones, and a global edit only offers it. Accept the regeneration offer, or regenerate by hand (section 6.11). |
| Buildings float or sink after an edit | The terrain changed under protected zones. Design edits do not move buildings; repair them. |
| `another editor changed <file>; your change was undone and the current version loaded` | Two admins edited the same file. Redo your edit. |
| `only server admins can edit the world` | You are not in the server's admin list. |
| `admins connected through crossplay cannot edit worlds on this server ([Multiplayer] AllowCrossplayDesignAdmins is off)` | See section 7.3. |
| `<file>: not a PNG image`, `... is outside 1..16384`, `<file> must be at least 2 x 2 px`, `<file> must be <allowed>, this is <actual>` | The server refused an uploaded map. Maps may be at most 16,384 px across (the older pictures, `altbiomemap.png` and `terrain_delta.png`, are smaller), and an admin's upload is at most 64 MiB a file; `terrain_delta.png` must be 16-bit grayscale. |
| An edit to a world file on disk is ignored; the log says it changed but this world's terrain is frozen | Resume design, or reload the world after **Adopt global templates**. |
| You edited a template and an existing world did not change | Worlds never read worldgen files from the templates. Use **Adopt global templates** and reload, or edit the file in the world folder. This is always so for `world.json`: a world's size cannot be changed. |
| `[WorldConfigStore] Refusing to write world.json: a world's size is fixed when it is created; world.json only goes into the templates.` | Something tried to change the size of a world that exists. Nothing was written. Make a new world to get a different size. |
| `[WorldConfigStore] world.json of this world says ... but the world was created at ... a world's size is fixed when it is created ...: keeping ... and restoring world.json` | The file in the world's folder was edited or replaced. The world keeps the size it was made with and the file is put back; your edited copy is kept as `world.json.bak`. |
| `[WorldConfigStore] A world.json appeared in this world's folder, but the world was created without one (vanilla size). ... ignoring it (moved to world.json.bak).` | A `world.json` was dropped into a world that was made without one. The world stays at the standard size; the file was moved aside. |
| `[WorldSize] ...: WorldRadius 150000 -> 100000` (or `EdgeSize ...`, or `Layout "x" -> "scaled"`) | `world.json` held a value outside what a world can have. It was moved into range: radius 2,000 to 100,000 m, edge 50 to 2,000 m. |
| `[WorldSize] Could not switch to radius ... (...); the engine still runs ...` | A patch that sizes the world did not apply. Do not play that world: it would not be generated or saved correctly. Look above the line for the patch that failed, and report it with your game version. |

### 9.6 Specific features

| Message or symptom | Cause and fix |
|:--|:--|
| `[BetterLands] lands.json is not valid (<error>). Using the vanilla (identity) profile.` | The JSON is broken. Fix it; a missing comma or a comment is an error. |
| `[BetterLands] heightmap.png could not be decoded: <msg>. Terrain keeps its vanilla heights.` | Re-export the map. Use 16-bit grayscale; huge colour files are refused. |
| `[BetterMountains] mountains.json could not be read (<summary>). No ranges are active.` | Fix the file. A broken file gives no ranges at all. |
| `An elevated lake needs ground above the sea (over 32 m) or a hollow that holds water. Pick a hollow on a hill.` | Pick a hollow, or press **Fit to the natural basin** or **Excavate bowl & rim**. |
| A lake shows nothing, and the tab says "no basin here yet" | The ground there holds no water at that level. Press **Fit to the natural basin**, **Excavate bowl & rim**, or switch the lake bodies to the older flat discs. |
| `The ground around the lake is up to <n> m lower than the water level; a rim that tall would be a cliff. Use 'Fit water level to the lowest shore point' or lower the water level (limit: 25 m). Nothing was changed.` | As written. |
| `Not finished: <n> of <m> zone(s) around the lake were not loaded or still loading. Stand near the lake and press Excavate again ...` | Stand near the lake and press again. |
| A lake does not drain | Only a trench you dug below the water level counts. The host or server decides, so it works on a dedicated server too; other players can see the level up to about 30 seconds late. |
| Trees stand in a lake | The zone was made before the lake existed. The host or an admin runs `bw_water clearbeds all` (then `confirm`), or regenerates the zone. |
| A river is missing | A river file reaches a world only through the templates (new worlds) or its own folder in design mode; check `bw_water reload` and the log for the river's check codes. A Better Continents world on the Better Continents plugin carves no river. |
| Two players see different automatic streams | Make them permanent with `bw_water bake all` in design mode. |
| Alt biome does not appear | Check `[AltBiomes] Enabled`, the log line `Alt biomes: engine ON ...`, and `bw_altbiomes`; the world must be new or in design mode. A misspelt name in `altbiomemap.txt` is named in the log (`bw_altbiomes names` lists the real ones). |
| Two players see different alt biomes | Run `bw_altbiomes hash` on both. If the checksums differ, the files or the BetterWorlds versions differ; load the world from the server again. |
| A road is missing, or has a gap | Roads are painted only in a new world or a world in design mode. A gap at a river or lake is intended (no bridges). `bw_roads status` and `bw_roads check` say what the world holds. |
| A pin is not where I painted it | Pins are placed when a world's locations are made. On a running world run `bw_pins apply` (or `apply force`), and read the log for a skipped pin: its zone may already hold a location, it may be outside the world, or its name may not be an enabled location. |
| `Baked placements: this world's save has N baked pieces (doors, stations) but no placements.bcp here, ...` | The save was moved without the world's profile folder. Copy the town's `placements.bcp` back into the world's folder. |
| A player falls through a baked town | That player's game has no baked layer or could not read it. They run `bw_bake info` and read the log; the cure is the same BetterBakes version as the server. |
| No Devastating Storm ever starts | The setting is off, Ragnarok's Wrath owns the storms, nobody is online, every player is at a base, or another event holds the slot. The Weather tab's Devastating Storms status says which. |
| The currents ignore the season | The weather link is off (the checkbox in the Oceans tab), or BetterWeather is missing. |
| `None of the route's chunks are loaded on this machine (<n> missing). Walk along the route and carve again.` | Carving touches only loaded terrain. Go near and carve again. |
| `The route needs at least two waypoints (or Point A and Point B).` | Add waypoints. |
| A waypoint written `{"x": 100, "y": 50}` lands at z = 50 | A point with x and y but no z is read as x and z. Always write x, y and z. |
| `Mark the town area first (Mark Area at Player / Crosshair). Nothing was built.` | Mark an area away from the origin. |
| `No building fits inside that radius. Raise the radius or pick smaller blueprints.` | As written. |
| `<n> piece type(s) do not exist in this game and were skipped: ...` | The blueprint uses pieces from mods you do not have. |
| `... were NOT loaded, so buildings there may float or sink.` | Stand near the site and rebuild with **Replace the previous bake** on. |
| `Smellatory territory NOT registered: TerroritySmellatory is not installed.` | Install the mod on the host, or untick the option. |
| A hand-written town does not stop monster spawns | Set `"IsLiberated": true`. |
| Seed ignored in an old world | Seeding runs only while a world's locations are generated. Use a new world. |
| Log `Seed <label> SKIPPED: '<name>' is not in this game's location list. ...` | Use a real prefab name. |
| Log `Seed <label> SKIPPED: zone [x,y] already holds '<name>' (one location per 64 m zone).` | Move the seed at least one zone away. |
| Log `This config file is from BetterWorlds 1.1.0 (no configVersion) and says enableStabilityFilter=true. ... it is IGNORED ...` | Add `"configVersion": 2` and keep `"enableStabilityFilter": true`, or save from the tab. |
| `Not inside a dungeon or interior.` / `No player.` (clear brush) | Stand outdoors. |
| Sanctuary has no effect | Check the master switch, that the file is on every client, and that no creature is already inside. |
| Polar toggles do nothing for an old world | The choice is taken when a world is created. To change it later, the world must be in design mode. |
| Thunderstorms move over the map in a fresh install | `DynamicSquallsEnabled` defaults to true. Turn **Enable Dynamic Squall Fronts** off. A bigger world has more cells. |
| `[BetterWeather] Unknown environment '<name>': it does not exist in this game version, so it is ignored.` | Use a real environment name (the preset buttons use real ones). |
| `oceans.json could not be parsed (<error>); keeping the previous settings.` / the same for `weather.json` | Fix the JSON; the last good settings stay active. |
| Log `<file> NOT USED: this world was made before BetterWorlds 0.11.2 ...` or `<key> is ignored for this world (made before BetterWorlds 0.11.2)` | Expected: the new maps and keys apply to worlds created with 0.11.2 or later. Create a new world from the templates to use them. |
| Log `[BetterLands] heightmap.png was made by a Better Continents world export for Heightmap Amount <a> and Sea Level Adjustment <s>, but heightmap.cfg reads it at Heightmap Amount <b> and Sea Level Adjustment <t>, so its land is not at the heights it was made for. ...` | The cfg does not match the heightmap. Set `Heightmap Amount` and `Sea Level Adjustment` in `heightmap.cfg` to the export's values (its `export.cfg` has them), or import the export folder again with `bw_import`, which fills them in. |
| Log `biomemap_names.json names Expand World Data biome(s) (<names>), but Expand World Data is not installed: ...` | Install Expand World Data. Until then those areas read as "no opinion" and get the game's own biome. |
| Log `biomemap_names.json names biome(s) Expand World Data does not know: <names>. ...` | The biome was renamed or removed in `expand_biomes*.yaml`. Put it back, or repaint the area. Until then it reads as "no opinion". |
| Painted Ashlands or Deep North have no lava damage, ash weather or cold | The world was made before 0.11.2, or it has a heat (cold) map, which then decides everywhere (section 6.17). |
| The Deep North lost its snow cover | The world has a paint map, which covers everything (section 6.19). |
| The Ashlands have no lava, or lava in the wrong places | A lava map decides wherever it is opaque: black is no lava. Make the parts you want to leave to the game transparent (the Studio does this by itself) (section 6.17). |
| Boats float calm under big waves in the Deep North | The calm sea follows the cold map, but the waves are drawn on the game's ring (section 6.17). Switch the calm sea off if it bothers you. |
| `World export cannot start: the server does not allow world export (its [Export] Allow Export is off)` | Ask the server operator. |
| `The location pins go on this machine's map: run it in single player or in the host's own game (a dedicated server has no map).` | `bw_pins bosses`, `show` and `hide` put pins on your own map; they do not work through a dedicated server. `bw_pins locs` does. |
| `bw_twins: removal runs where the world is. Ask the server: bw_twins server ... (admins only).` | As written: removal needs the whole world, which only the server holds. |
| `altbiomes.json is frozen with the world: turn on design mode (F7 > Utilities) to change it while the world runs` | `bw_altbiomes` edits work in design mode only. |
| `bw_altbiomes info reveals where the alt biomes are; it needs devcommands on a client.` | Turn on devcommands, or run it on the host. |

### 9.7 Better Continents upgrade

| Message | Cause and fix |
|:--|:--|
| `an upgrade is already running` / `this world is already on a BetterWorlds v13 profile` / `this is not a Better Continents world` | As written. |
| `the Better Continents plugin must be installed and loaded: it makes the export` | Install Better Continents. |
| `load the world first (the export samples the running world)` / `only the host (or a single-player game) can upgrade a world` / `host / admin only` | As written. |
| `a previous upgrade or revert was interrupted; press Revert upgrade to clean it up first` | Press **Revert upgrade**. |
| `this world's Better Continents settings are in Steam Cloud storage, which BetterWorlds cannot move safely (move the world to local storage first)` | Move the world out of Steam Cloud storage. |
| `an upgrade is already prepared; quit to the menu and start the world again to finish it` | Quit to the main menu and start the world again. |
| `This world uses features a v13 profile cannot reproduce: ... Confirm the warning to upgrade anyway.` | Tick **I understand, upgrade anyway**, or stay on Better Continents. |
| `The export had to cut off <n> pixel(s) of ground higher than its range ... Nothing was changed. To upgrade anyway, confirm with 'bw_bcupgrade start <size> clipok'.` | Tick **Allow clipped high terrain (not recommended)**, or stay on Better Continents. |
| `The export did not start: ...`, `The export did not finish: ...`, `The export took longer than 45 minutes and was cancelled.`, `The world was left while its export was running; the export was cancelled and nothing was changed.` | Retry and stay in the world. A failed export folder is deleted. |
| `A 16384 px map is bigger than [Maps] Max Map Size (8192) lets this machine read ...` | Raise `[Maps] Max Map Size` to 16384 and keep `Compact Maps` on Auto, or pick a smaller **Map size**. |
| `Better Continents <ver> is not supported by this upgrade (<what>). Update Better Continents and BetterWorlds together, or keep this world on Better Continents.` | Use matching versions. |
| `Importing the export failed: ...` | The import was rolled back. Your profile was left as it was. Retry. |
| `Could not finish the upgrade (<error>). Everything was put back; the world keeps running on Better Continents and the upgrade stays prepared.` | Fix the cause (disk, permissions) and start the world again. |
| `Could not finish the upgrade (<error>) and could not put everything back (...). Your settings files are safe in '<folder>'; use Revert upgrade.` | Press **Revert upgrade**. |
| `The upgrade record looks damaged or foreign (<problem>); nothing was moved. The world keeps running on Better Continents.` | Do not hand-edit the upgrade record. |
| The upgraded world loads but looks vanilla | `[General] BCLegacyMode` was `true` when the world first loaded as v13. Set it to `false`. |

## 10. Known limits

* **Not tested in game.** 0.11.2 has not been played in Valheim. The Studio and launcher were exercised in a browser, the plugins were built
  and statically checked against the Valheim 1.0.17 and 1.0.20 assemblies, and automatic tests cover file formats, the join transfer, design
  mode, the sector maps, baked towns, water and the upgrade file steps. This includes **every** world bigger than the standard size, big
  maps, alt biomes, baked towns, roads, rivers, lakes and storms. Everything new in 0.11.2 is built and covered by offline tests only:
  Expand World Data in the game and the join check, the heat, cold and lava maps, the calm Deep North sea, Better Continents' terrain keys,
  maps, biome precision, twin guard, noise and presets, the world export and import, `bw_cache`, the new console words, and the fuller
  Better Continents upgrade. Back up your worlds, and try anything big on a throwaway world first.
* **New features need a new world.** What is new in 0.11.2 applies to worlds created with 0.11.2 or later. An existing world keeps its
  terrain, and the server and every player must run 0.11.2.
* **Existing objects do not follow terrain changes** unless their zones are regenerated. Design mode does that for local edits and
  offers it for global edits. Zones with player builds or baked buildings are never regenerated.
* **Locked worlds.** Outside design mode, terrain files are frozen for a world, and seeded locations and generated terrain apply only
  when a world is created. Explored areas are only rewritten by design-mode regeneration, never silently.
* **Studio preview.** Mountains, lakes, layers and the delta layer match the game's math. The procedural base terrain does not. Design on an
  imported heightmap, or check the result in game. The Studio keeps its terrain at 1024 px across the whole world, and a lake's basin in the
  preview is approximate. So are: the terrain with Heightmap Override All off (no game rivers, no Ashlands lava terraces), Expand World Data's
  biome heights, the noise at biome borders, and Biome precision (the preview stays on the 64 m grid). In a noise "whole world" design the
  hub's single heightmap and biome-map buttons still export those maps; use Export ALL or Send to Game.
* **World size.** A world can have a radius of up to 100,000 m, chosen when the world is created and never changed after that. Not yet
  tested in game. Past 65 km from the centre the game's numbers resolve only about 8 mm, so movement, physics and building far out may be
  less smooth. Bigger worlds need more memory on every machine and take longer to start (how long a 100 km world takes is not known). A
  world bigger than about 16 km (radius plus edge) uses a save layout that only BetterWorlds can read, and above about 65 km a layout of
  its own. A world that existed before 0.11.0 stays at the standard size. An object within a few millimetres of a zone boundary can be
  filed under the neighbouring zone, so a regeneration of that zone does not find it; it is rare and the game does the same.
* **Maps.** Pictures over 8,192 px are held as tiles and must be square; with `Compact Maps` off they are refused. The in-game biome brush
  does not work on them. `terrain_delta.png` and `altbiomemap.png` keep smaller limits.
* **Alternative biomes.** A planted patch counts toward the game's own quota, so the game may add another. Patches narrower than about two
  map pixels can vanish. The Better Continents upgrade does not carry Better Continents' random-placement rules.
* **Baked towns.** A client without BetterBakes cannot join a world that has one. Baking your own buildings in the game is not in this
  release. Terrain edits near a town are overridden by the town's ground.
* **Water.** Lake levels (drain and refill) are simulated on the host or server, and other players can see them up to about 30 seconds
  late. Water for floating items that the server owns when nobody is near comes later. Automatic streams are off by default and can differ
  between machines until you bake them.
* **Roads** have a gap at water; real bridges and fords do not exist. Carved routes (`routes.json`) change only the terrain you have
  loaded, and a dedicated server never auto-carves them. The earthwork of a road in world generation is the riskiest part.
* **Towns**: building layouts are a preview; the game lays out its own street.
* **Locations**: seeds and pins apply only when a world's locations are made (a new world, or `genloc`); a pin or seed that cannot be
  placed is skipped and the log says why. Cairn pins are minimap markers only; there is no cairn object. Rotation of a seeded location is
  stored but not applied. The pins of `bw_pins bosses` and `bw_pins show` go on the map of the host or single player only, and are not
  saved.
* **Vegetation**: the settings shape newly generated land. The Studio's "Twin Tree Deduplication" switch does nothing; worlds created
  with 0.11.2 or later have the twin guard instead, and `bw_twins` cleans older ones. The treeline is a hard cap, not a fade. Plants that a
  player's game places by itself (not shared with others) ignore the vegetation map.
* **Oceans**: flotsam is not implemented; the Studio's polar wave calmness slider has no effect; the boiling-edge offset is preview only. Polar
  removal is chosen at world creation (or live in design mode). The calm Deep North sea that follows the cold map is drawn with the game's
  waves on the game's own ring. Painted Ashlands do not move the boiling sea; only a heat map does.
* **Expand World Data**: the Studio follows Windows' order of its files, and a Linux server may read them in another order. After a change
  to its yaml in a running world, zones made in the next second can still use the old biomes. An Expand World Data area plants no alt
  biome.
* **Better Continents maps**: a paint map covers the whole world (it replaces the Deep North's own snow cover where nothing is painted), and
  a moss map gives the Mistlands moss only where it says. Biome precision is allowed up to 31, but its cost on a real world has not been
  measured yet: try `bw_ground_bench` before you choose a high number.
* **World export**: a client's export holds only the locations its map shows; export on the machine that runs the world for a complete
  location map. Buildings and hoe edits are not exported.
* **Weather**: Devastating Storms need BetterWorlds on every player's game, and seasons carry no gameplay effects. Ragnarok's Wrath's
  storm lightning and its plague, war and burden multipliers are not part of BetterWorlds.
* **Multiplayer**: the host and admins edit; other players see the result live. A crossplay admin cannot edit unless the server allows
  it. Map transfers over crossplay are slow. The server and every player must run the same build (join protocol 9).
* **Better Continents upgrade**: terrain follows the old terrain only closely. The world's size and save are kept, wide worlds included,
  and alt biomes, baked towns, the hazard maps, Better Continents' other maps, biome precision and "no map edge" are carried over;
  game-terrain mode as a setting, the random-placement rules of alt biomes, the calm Deep North sea and Better Continents' in-game bake
  undo folder are not.
* **BetterDungeons** has not been tested in a running game. It resets dungeons that have a generator (not `TrollCave02` or `BearCave`), a dungeon
  it places is not given a sculpted approach, and a remote admin's Dungeons tab can press buttons but not read the list or write the settings.
  **Caves** is a placeholder and does nothing.
* **Live Bridge** is off by default, listens only on your own computer, sends module JSON files only (never maps), and the Studio only
  talks to port 28989.
