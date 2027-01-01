<!-- README schema v3 -->
<!-- README schema v3.1 -->
<!-- README schema v4 -->
# 🌍 BetterWorlds

![ᛜ BETTERWORLDS · DRAW A WORLD, THEN WALK IN IT](https://img.shields.io/badge/BETTERWORLDS-DRAW_A_WORLD%2C_THEN_WALK_IN_IT-c9a227?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxTDkgN0w1IDEzTDEgN1oiIGZpbGw9Im5vbmUiIHN0cm9rZT0iI2UxY2I4OCIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D)
![VERSION · 0.12.1](https://img.shields.io/badge/VERSION-0.12.1-8b1e1e?style=for-the-badge&labelColor=1b1b1b)
![CLIENT & SERVER · SAME VERSION ON BOTH](https://img.shields.io/badge/CLIENT_%26_SERVER-SAME_VERSION_ON_BOTH-1f4e79?style=for-the-badge&labelColor=1b1b1b)

| 🧩 **14 + 1** | 📏 **100 km** | ⌨️ **F7** | 🏔️ **Alpine & Poles** |
|:-:|:-:|:-:|:-:|
| plugins, compat patcher and browser Studio | the biggest world's radius | shape the world while you stand in it | 5-octave peaks, tarn lakes, waterfalls, poles anywhere |

> *Odin raised Midgard from a giant's bones and never once asked anyone where the mountains should go. The jarls have grumbled about it ever since. This time they hold the chisel, and the gods may come and complain.*

### Draw your world in a browser. Walk into it. Keep shaping it with your friends standing on it.

BetterWorlds is the successor to Better Continents: world generation for Valheim, built as fourteen modular plugins, a preloader compatibility patcher, and a Studio that runs in your browser. Sketch continents, build sculpted alpine mountain ranges, elevated mountain lakes, animated waterfalls, and painted Ashlands or Deep North anywhere on the map, steer ocean currents, and plot roads and towns — then send the whole design into your game with one click. Make the world as big as you dare: up to 200 km across.

![Aerial panorama over Frostspire Alps snow ridges, pine slopes, and Skyglass Falls dropping into the bay](https://raw.githubusercontent.com/RGlabs84/BetterWorlds/v0.12.1/screenshots/01-frostspire-alps-hero.jpg)

*Frostspire Alps, Skyglass Tarn, and Skyglass Falls sculpted in BetterWorlds Studio and rendered live in Valheim 1.0.32.*

In the game the world stays soft until you call it done. Press **F7** and keep going: terrain, biomes, mountains, lakes, rivers, the poles. Trees, rocks and dungeons grow back on the new ground while everyone connected watches it happen.

---

![ᛞ NEW IN 0.12.1 · CAVES STAY CAVES](https://img.shields.io/badge/NEW_IN_0.12.1-CAVES_STAY_CAVES-8b1e1e?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMSAyVjEyTDkgMlYxMkwxIDIiIGZpbGw9Im5vbmUiIHN0cm9rZT0iI2JmODM4MyIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D)

**Made to live with Azumatt's HearthBelow: dig into the land you drew, move in, and keep it.**

**Regenerating zones keeps the caves.** Tunnels dug with HearthBelow used to vanish when a zone was regenerated. Now they stay, also when the zone takes long to come back.

**Cave homes are left alone.** A zone with caves is never regenerated while somebody's build or a tamed animal is in it or right next to it, whatever the admin ticks.

**Smaller fixes.** Deep terrain edits survive when HearthBelow merges a zone's data, its cave weather goes before BetterWeather's, its dig keys rest while the F7 Studio is open, leaving a resized world no longer logs an error, and a hitch in the pole shader swap is gone.

🔹 **Worlds and maps need nothing.** World generation is unchanged. Update the server and every player together.

---

![ᛊ ALPINE WORLDS & POLES ANYWHERE · PEAKS, TARNS, FALLS, ICE AND ASH](https://img.shields.io/badge/ALPINE_WORLDS_%26_POLES_ANYWHERE-PEAKS%2C_TARNS%2C_FALLS%2C_ICE_AND_ASH-4682b4?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNyAxTDIgNkw4IDhMMyAxMyIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjOTliYWQ1IiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B)

**Full Better Continents parity on Valheim 1.0.32, realistic 5-octave alpine mountain ranges, closed worldgen lakes, animated waterfalls, and painted Ashlands or Deep North anywhere on the map.**

**Realistic 5-octave alpine mountains.** Spine ranges now build layered ridged-multifractal terrain with domain-warped peaks, arêtes, cirques, talus aprons, and automatic alpine biome/snow transitions instead of smooth rounded domes.

![Craggy snow-dusted Frostspire Alps ridge overlooking pine timberline, a mountain cave, and Skyglass Tarn](https://raw.githubusercontent.com/RGlabs84/BetterWorlds/v0.12.1/screenshots/02-alpine-ridge-tarn.jpg)

*Layered 5-octave ridged multifractal peaks and spurs shaped from a BetterMountains spine range.*

**Closed alpine lakes.** Checking *Carve closed natural basin at worldgen* sculpts a sealed rock bowl with an unbroken rim directly during world generation so elevated tarns hold water naturally without leaking over cliff edges.

![Turquoise Skyglass Tarn lake seated inside a carved rocky alpine basin ringed by snow pines](https://raw.githubusercontent.com/RGlabs84/BetterWorlds/v0.12.1/screenshots/03-skyglass-tarn.jpg)

*Skyglass Tarn at Y108 held inside a worldgen-carved natural rock basin with clean beds.*

**Animated waterfalls and plunge pools.** Streams and lake outlets drop over steep ledges as multi-metre animated waterfalls with foam, mist, sound, and foaming plunge pools carved into the gorge below.

![Skyglass Falls waterfall plunging 38 metres past snow pines into a misty gorge plunge pool](https://raw.githubusercontent.com/RGlabs84/BetterWorlds/v0.12.1/screenshots/04-skyglass-waterfall.jpg)

*Skyglass Falls dropping 38 metres from Skyglass Tarn to the valley floor with mist and foam.*

**Ashlands Anywhere.** Paint Ashlands in any quadrant of the map and enable `[Poles] Pole Shader Swap (experimental)` + `Pole Shader Regions` to relocate GPU terrain/object shaders, volcanic ash atmosphere, heat hazards, and Charred Fortresses wherever you painted them.

![Painted Ashlands region in the northwest quadrant with Charred Fortress, green sky beam, and ash haze](https://raw.githubusercontent.com/RGlabs84/BetterWorlds/v0.12.1/screenshots/05-ashlands-anywhere.jpg)

*Ashlands Anywhere painted at (-2400, +1600) with patched GPU shaders, atmosphere, and fortress spawns.*

**Deep North Anywhere.** Paint Deep North anywhere on the disc to bring arctic snow paint, patched GPU snow shaders, frost atmosphere, cabins, and Deep North dungeons outside the northern pole ring.

![Painted Deep North region in the southeast quadrant with snow-laden pines, cabin, and arctic sky](https://raw.githubusercontent.com/RGlabs84/BetterWorlds/v0.12.1/screenshots/06-deepnorth-anywhere.jpg)

*Deep North Anywhere painted at (+2400, -1600) with patched GPU shaders and full biome features.*

**Better Continents parity and Valheim 1.0.32 stability.** Ships `patchers/BetterWorlds.Compat.dll` (early pole claims, Valheim 1.0.30+ soft-reference/dictionary shims, and `Heightmap.s_tempBiomeWeights` expansion for Expand World Data 1.86+), ServerSync admin config locking, `WorldApi` v1 / `WorldRegionShader.API` v1 / `BiomeApi`, `bw_poles` & `bw_poleshader` diagnostics, and Menus v2.1 for the in-game F7 Studio.

🔹 **Verified in Valheim 1.0.32** (`29/29` automated client checks passing on `BWShowcase`: 5-octave alpine mountains, `CarveBasin` closed lakes, 38 m waterfalls, Ashlands & Deep North Anywhere GPU shaders, Expand World Data 1.86 compatibility, and F7 Studio). Dedicated-server multi-client joins and huge (`>16 km`) worlds have not yet been stress-tested in full play — back up your saves before shaping a world you care about.

---

![ᚾ BEFORE YOU INSTALL · READ THIS](https://img.shields.io/badge/BEFORE_YOU_INSTALL-READ_THIS-b8860b?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxVjEzTTIgNUw4IDkiIGZpbGw9Im5vbmUiIHN0cm9rZT0iI2Q3YmM3OCIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D)

| | If… | Then… |
|---|---|---|
| 🧪 | you are testing on a server or a huge (`>16 km`) world | core client worldgen, alpine mountains, lakes, waterfalls, Poles Anywhere, and Expand World Data 1.86 are verified on Valheim 1.0.32; multi-client dedicated servers and huge worlds should still be tried on a throwaway world first. |
| 💾 | it is a world you care about | copy the world's `.db` and `.fwl` files first. Shaping a world changes it for good. |
| 🛑 | you run **another world-generation mod** | use one per world. Both shape the same terrain, and they have not been tested together. |
| 🐍 | you want to use the **Studio** | install **Python 3** first ([python.org](https://www.python.org/); on Windows tick "Add python.exe to PATH"). The Studio's launcher needs it. The mod itself does not. |
| 🤝 | you play on a **server** | install BetterWorlds on the server and on every player, the same version. Update them together. |
| 🌍 | you **update** with worlds already made | a world keeps the terrain it was made with. The new features apply to worlds created after the update. |
| 🖥️ | you run a **dedicated server** | the server makes a new world from your templates by itself. Put every template in place before its first start. |
| 🏘️ | a world has a **baked town** | every player needs the BetterBakes plugin from this package, at the same version, or the server turns them away at the door. |
| 🕳️ | a world's dungeon table gives dungeons **creatures or chests** | every player needs the BetterDungeons plugin from this package, at the same version, or the server turns them away at the door. A world that only resets its dungeons asks nothing. |
| 🏜️ | you want **The Wastes** or another added biome in a world, new or already played | install **BiomeUpgrade** beside BetterWorlds. Without it BetterWorlds plays as it always did; with it, a world BetterWorlds manages keeps its upgrade record in its own folder, and every player needs BiomeUpgrade too. |
| 🗺️ | you have **Better Continents** worlds | keep `BetterContinents.dll` installed. Those worlds keep running on it, exactly as before. |
| 📁 | you want your design in a world that **already exists** | send it to that world, not to the templates. A world keeps its own copy from the day it was made. Its size, roads, rivers and baked town are the exception: they only go into new worlds. |
| 📏 | you want a **bigger world** | choose its size when you create it. A world keeps that size for good, and a world you already had stays the size it is. Past 65 km from the centre the game's positions are precise to only about 8 mm, and huge worlds have not been tried in play yet. |

---

![ᚲ I · THE STUDIO](https://img.shields.io/badge/I-THE_STUDIO-c9a227?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNOCAyTDMgN0w4IDEyIiBmaWxsPSJub25lIiBzdHJva2U9IiNlMWNiODgiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)

**Design the whole world before you set foot in it.**

| | |
|---|---|
| 🗺️ **Overview map** | sketch the land, paint biomes and water, and drop mountains, lakes, rivers, roads, towns, storms and currents on one map |
| ⛰️ **Ten studios** | Mountains · Lakes · Rivers · Oceans · Locations · Routes · Towns · Vegetation · Spawns · Weather, each with presets |
| 🖌️ **World Painter** | sculpt heights and paint biomes and alt biomes by hand |
| 🧊 **3D preview** | fly over the result before you load it |
| 🖼️ **Real heightmaps** | import a 16-bit heightmap or a Better Continents export and design on top of it |
| 🚀 **Send to Game** | one click into r2modman, Gale, Thunderstore, a Steam install or a dedicated server, with backups kept |
| ⬇️ **Load from Game** | bring a world back, in-game edits included, and send it again |

Open the Studio, shape your world, click Send to Game — every layer lives in one shared browser project.

![BetterWorlds Web Studio hub showing the full circular world disc, biome atlas, currents, and world size controls](https://raw.githubusercontent.com/RGlabs84/BetterWorlds/v0.12.1/screenshots/07-studio-overview.png)

*BetterWorlds Web Studio Overview with biomes, Frostspire Alps, Skyglass Tarn, ocean currents, and world-size tools.*

<details>
<summary>📖 <b>Read the saga</b> — where the Studio lives, and how it keeps your files safe</summary>

**The Studio is not a mod file.** It is the `Studio` folder of this package: your mod manager puts it in the mod's own folder, `BepInEx/plugins/RavenIronStudios-BetterWorlds/Studio` in your profile. It needs **Python 3**. Open that folder and run `betterworlds` (Linux, macOS) or `betterworlds.bat` (Windows). It opens in your browser and only answers your own computer. Python 3 is all it needs.

**One project, every page.** The overview, the painter, the studios and the 3D view share one design, so an edit on one page shows on all of them.

**Send to Game finds your profiles** in r2modman, Gale and the Thunderstore Mod Manager, your Steam install and a dedicated server, and lists the worlds each one already has. Pick **Templates for new worlds** to start new worlds from your design, or one world to change that world. It writes only BetterWorlds' own files, inside BetterWorlds' folder, backs up whatever it replaces, and warns you when BetterWorlds is not installed there or the game is running.

**Trust the preview where it is real.** On an imported heightmap the preview is the game's own ground, and mountains, lakes, layers and the poles are drawn with the game's own maths. Without a heightmap the Studio sketches its own land, which is a sketch, not Valheim's.

**Moving from Better Continents?** The launcher's migrate option takes a Better Continents or VALtima world folder and sets up its heightmap, maps, settings and size for you.

</details>

---

![ᛜ II · WORLD SIZE](https://img.shields.io/badge/II-WORLD_SIZE-2e5e3a?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxTDkgN0w1IDEzTDEgN1oiIGZpbGw9Im5vbmUiIHN0cm9rZT0iIzhjYTY5MiIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D)

**Make the world as big as you dare, and have it still feel like Valheim.**

| | |
|---|---|
| 📏 **Up to 100 km of radius** | any size from 2 km up, picked when you create the world, with an edge you can set |
| 🧭 **Everything stretches with it** | biome bands, the Ashlands and the Deep North, lakes and rivers, where locations go, and the minimap grow with the radius |
| 🏝️ **Fuller worlds** | ordinary locations multiply with the area, so a big world is not empty; boss altars stay as the game has them |
| 🔒 **Fixed for good** | a world keeps the size it was made with; the Studio sends the size to the templates for new worlds |
| 🛰️ **Joins like any world** | the server sends the size to every player before the world starts |
| 🏺 **Better Continents wide worlds** | the upgrade keeps their size and their save |

<details>
<summary>📖 <b>Read the saga</b> — what a big world costs</summary>

**The size is a decision you make once.** Set it in the Studio's **New World**, send it to the templates, then create the world. After that nothing changes it: not design mode, not an admin, not a new design. To change the size, make a new world and load your design into it.

**Two layouts.** Normally the whole of Valheim's layout stretches with the radius, so a world twice as wide is the vanilla world twice as wide. Worlds upgraded from the oldest Better Continents keep the layout they were made with, and only their edge moves.

**The limits are plain.** Far from the centre the game's numbers lose precision, to about 8 mm past 65 km, which may show as roughness in movement and building. Big worlds need more memory on every machine, the server included, and take longer to start. A world bigger than about 16 km is saved in a layout of its own: never open it without BetterWorlds. The Studio draws its own picture of a huge world coarsely, so bring a full-resolution heightmap for fine ground. None of this has been tried in play yet: make your first big world a throwaway.

**Other mods.** If Expand World Size is installed it lays the world out, and BetterWorlds' stretching stays off. Expand World Data is told the world's size.

</details>

---

![ᛏ III · DESIGN MODE](https://img.shields.io/badge/III-DESIGN_MODE-8b1e1e?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxM1YxTTEgNUw1IDFMOSA1IiBmaWxsPSJub25lIiBzdHJva2U9IiNiZjgzODMiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)

**Keep shaping the world while you stand in it.**

| You | It |
|---|---|
| **F7** | opens the BetterWorlds Studio window in the game |
| **Hold Left Alt** | aims with the crosshair while the window is open |
| **Hold H** | world terrain brush: raise, lower, flatten, smooth |
| **Hold O** | biome brush: paint any biome or alt biome, or hand a spot back to the game |
| **Hold U** | local sculptor: works any time, like a hoe without the 8 m limit |
| **Mountains, Lakes, Rivers, Oceans tabs** | move a range, re-dig a lake, bend a river, remove a pole, all live |
| **Finish design** | locks the world; **Resume design** unlocks it |

Press F7 in-game to open the BetterWorlds Studio window and sculpt terrain, paint biomes, or inspect live worldgen while standing in the world.

![In-game F7 BetterWorlds Studio window open over a snowy Deep North landscape showing world profile and tabs](https://raw.githubusercontent.com/RGlabs84/BetterWorlds/v0.12.1/screenshots/08-ingame-f7-studio.jpg)

*The in-game F7 Studio window (Menus v2.1) displaying live coordinates, worldgen status, and module tabs.*

<details>
<summary>📖 <b>Read the saga</b> — how the world grows back, and why your base is safe</summary>

**Every edit rebuilds the ground, then regrows it.** The 64 m zones an edit touches are reset, and their trees, rocks, spawners and locations grow back on the new ground. A boss altar that no longer fits moves to the nearest spot in its zone where it does, and the report says which one and how far.

**Your builds are never regrown.** Zones with player builds, wards, beds, portals, tombstones or baked buildings are skipped, and so are the zones beside them. If an edit reaches one, a card asks you first, because a building there will not move with the ground.

**Big changes ask before regrowing.** A whole-world change, such as a new heightmap or the elevation sliders, rebuilds the terrain and then asks whether to regrow the objects. The answer starts at no.

**New worlds start in design mode; worlds you already had start finished.** While design mode is on and other players are connected, a banner reminds you that every edit changes their world too. On a dedicated server an admin joins and presses **Finish design** when the world is ready.

</details>

---

![ᛒ IV · THE LAND](https://img.shields.io/badge/IV-THE_LAND-5b2c83?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxVjEzTTMgMUw4IDRMMyA3TDggMTBMMyAxMyIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjYTQ4YWJhIiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B)

**Shape every hill, ridge and fjord.**

| | |
|---|---|
| ⛰️ **Elevation profile** | five presets (Archipelago, Highlands, Lowlands, Deep Fjords, Massive Peaks) or four sliders |
| 🗻 **Mountain ranges** | connect the dots, then set the corridor, peak height, ridge and crags; snow and the Mountain biome follow the height |
| 🖼️ **Heightmaps and biome maps** | 16-bit greyscale heightmaps and Better Continents-style biome maps |
| 🧱 **Layers** | level a pad, pave it, clear a field; bake it and unbake it, and your own hoe work survives |

Shape spine ranges in **BetterMountains** with corridor width, peak altitude, ridge sharpness, rock cragginess, and a live 3D elevation inspector.

![BetterMountains Spine Studio editing Frostspire Alps spine nodes with ridge sharpness, cragginess, and 3D elevation inspector](https://raw.githubusercontent.com/RGlabs84/BetterWorlds/v0.12.1/screenshots/09-studio-mountains.jpg)

*BetterMountains Spine Studio shaping the 8-point Frostspire Alps range with live slope and ridge controls.*

<details>
<summary>📖 <b>Read the saga</b> — how the layers stack</summary>

**The ground is built in order:** your heightmap, then the elevation profile, then the mountain ranges, then your brush strokes, then the poles. The brush strokes live in a layer of their own, in steps of one centimetre, so they never touch your heightmap. The Studio can load that layer, show it, edit it and bake it in.

**Mountains have a real ceiling.** A peak stops at the height you set, and the ground above a range is brought down to it, so ridges stay sharp instead of piling up.

**A colour heightmap** is read as brightness, the way Better Continents reads it. Greyscale maps read exactly as they always did.

</details>

---

![ᚹ V · ALT BIOMES](https://img.shields.io/badge/V-ALT_BIOMES-2e5e3a?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTDggNEwzIDciIGZpbGw9Im5vbmUiIHN0cm9rZT0iIzhjYTY5MiIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D)

**Plant Dark Meadows, Mushroom or any of Valheim's 32 alt biomes exactly where you paint them.**

| | |
|---|---|
| 🎨 **Paint them** | 32 alt-biome swatches in the Studio's painter, and the biome brush in the game |
| 🏷️ **Named on the map** | the map tells you where you are: "Dandelion Meadows", not just "Meadows" |
| 🌱 **Planted, random, or both** | add yours to the game's own random ones, keep only what you painted, or switch them off |
| 🎲 **Tune the random ones** | chance, amount and size for each alt biome, scaled to the size of the world |
| 🔁 **The same for everyone** | every machine builds the same regions, and a difference is logged, never punished |
| 🏺 **From Better Continents** | its alt-biome maps and legends are read as they are, and the upgrade carries them |

<details>
<summary>📖 <b>Read the saga</b> — how planting works</summary>

**An alt biome is a region inside a base biome.** It changes the trees, the creatures, the weather and the music of the zones that are not made yet. Four of them (Mushroom, Lantern, Bones and Menhir) live on several base biomes, so the painter has a swatch per base biome for them.

**Planted regions are regions of their own.** The game's size and distance rules do not apply to them, but they still count toward the game's quota: plant one Dark Meadows and the game may still add another. Choose **Only what I paint** in the Studio's Alt biomes panel to keep exactly your own. Keep patches wider than a couple of map pixels, or they can vanish.

**Not yet tested in the game.** The engine is Better Continents' own, checked many ways on a test bench, but no one has played it here. The `bw_altbiomes` console command shows what was placed and why.

</details>

---

![ᛚ VI · WATER](https://img.shields.io/badge/VI-WATER-1f4e79?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTDggNSIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjODM5ZGI1IiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B)

**Boats on a mountain lake. Rivers you can sail. Streams that fall.**

| | |
|---|---|
| 🏞️ **Lakes at any height** | real water: boats float, you swim, the minimap shows them |
| 🌊 **Rivers** | carved down to sea level, so ships sail them from the hills to the sea |
| 💦 **Streams and waterfalls** | real stepped water above sea level, with a fall wherever the bed drops steeply |
| 🕳️ **Drain a lake** | dig a trench below the water and it runs out; close it and it fills again |
| 🌲 **Clean beds** | no trees, rocks or bushes on a lake bed or in a stream's groove |

Design elevated tarns and waterfall outlets in **BetterLakes**, with closed worldgen basin carving and a live basin fill preview.

![BetterLakes Studio editing Skyglass Tarn at 78 m altitude with closed worldgen basin carving and waterfall outlet enabled](https://raw.githubusercontent.com/RGlabs84/BetterWorlds/v0.12.1/screenshots/10-studio-lakes.jpg)

*BetterLakes Studio configuring Skyglass Tarn with closed basin carving, river outlet, and live basin preview.*

<details>
<summary>📖 <b>Read the saga</b> — shapes, rivers and the Tarn mod</summary>

**A lake takes the shape of the ground.** Its water fills the real basin up to the level you set, so a natural hollow shows even before anyone digs. The Studio's Lakes page and the Rivers page, and the **F7 > Lakes** and **Rivers** tabs, draw and fit them. A river is a line of points from source to mouth; a stream may start at a lake.

**Rivers carve the ground,** so they go into a new world or a design-mode world. Lakes can change at any time. Trees that already stand where a lake will be are cleared with the console command `bw_water clearbeds`.

**This water comes from the Tarn mod,** with its authors' permission. If you install Tarn itself, BetterWorlds leaves lake and stream water to it. Closed worldgen basins (`CarveBasin`) and animated waterfalls are verified in Valheim 1.0.32.

</details>

---

![ᛈ VII · MAPS AND PINS](https://img.shields.io/badge/VII-MAPS_AND_PINS-b8860b?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxVjEzTTMgMUw2IDRMOSAxTTMgMTNMNiAxMEw5IDEzIiBmaWxsPSJub25lIiBzdHJva2U9IiNkN2JjNzgiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)

**Bring a real continent. Pin a town to the metre.**

| | |
|---|---|
| 🗺️ **Maps up to 16k** | heightmaps and biome maps up to 16,384 pixels across, held as compressed tiles so they do not eat your memory |
| 🔬 **Fine heights** | a second picture adds the last bits of height, for smooth slopes on tall mountains |
| 🌲 **Forest and heat maps** | paint where the forest is thick and where the sea is warm |
| 🏔️ **High terrain** | mountains above the game's usual limits keep working: dungeons, events, creatures |
| 📍 **Location pins** | paint a block of colour in a picture and a named location (a boss altar, a crypt) lands exactly there in a new world |
| ⏭️ **Keep or skip the default locations** | skip every location the game would place, and keep only the ones you name |

<details>
<summary>📖 <b>Read the saga</b> — where the pins go, and what a big map costs</summary>

**Pins are placed when a world is made.** The pin map and its legend stay on the server and are never sent to players. A placed pin ignores counts, biome and height. On a world that is running, the console command `bw_pins apply` puts a changed map into zones nobody has visited yet.

**A big map is read in pieces.** Over 8,192 pixels the map is kept as tiles and decoded when needed, so a 16k heightmap needs a fraction of the memory it would flat. Each player's machine decides how much it may use, in the Maps settings below. The in-game biome brush does not work on a tiled map: edit it in the Studio.

**Not yet tested in the game:** every map size, and the pins.

</details>

---

![ᚱ VIII · ROADS](https://img.shields.io/badge/VIII-ROADS-c9a227?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTDggNEwzIDdMOCAxMyIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjZTFjYjg4IiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B)

**Roads painted into the ground of a new world, or carved into the land you stand on.**

| | |
|---|---|
| 🛣️ **Roads in the world** | dirt or paved, painted into the ground as the world is made; they are there for everyone, cost no objects and keep trees and rocks off |
| 🧭 **Plot or find a path** | click waypoints, or let it find a way over the terrain |
| ⛏️ **Optional earthwork** | a flat bed with a smooth shoulder, so a road can cut across a hill |
| 🌉 **Gaps at water** | a road stops at a river or lake: there are no bridges or fords |
| 📥 **Import** | bring roads from VALtima or Uo2Bc |

<details>
<summary>📖 <b>Read the saga</b> — two kinds of road</summary>

**Roads in the world** belong to the world's ground, so they go into a new world, or a design-mode world. **Carved routes** are the older kind: you carve a route into the ground you have loaded, by hand or as you travel, and a dedicated server does not do it on its own because it needs a player nearby.

**Trees already standing on a road** are removed only when you ask: the Routes tab can count them, then remove them. The console command `bw_roads sweep` shows a preview first. Not yet tested in the game; the earthwork is the riskiest part.

</details>

---

![ᛉ IX · BAKED TOWNS](https://img.shields.io/badge/IX-BAKED_TOWNS-2e5e3a?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxM1YxTTUgNkwxIDJNNSA2TDkgMiIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjOGNhNjkyIiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B)

**A whole town that costs the server nothing.**

| | |
|---|---|
| 🏘️ **A town as data** | a compiled town is drawn and solid on every player's game, with no objects and no save size |
| 🚪 **Doors, stations and chests are real** | they work, and are protected from damage and removal |
| 🛡️ **Design mode leaves it be** | regrowing a zone never touches a baked building |
| 🧰 **Console tools** | `bw_bake` loads, undoes, checks and exports a town; anything that changes the world is a dry run until you add `confirm` |
| 👥 **Everyone needs BetterBakes** | a world with a baked town lets in only the players who have it |

<details>
<summary>📖 <b>Read the saga</b> — how a world gets a town</summary>

**Put the town's `placements.bcp` file in your templates** (VALtima's compiler makes it), then create a new world: the new world takes the town with it. A world that already exists never takes it from the templates; use `bw_bake load` on that world instead, and `bw_bake undo` if you change your mind. On a dedicated server the file must be in place before its first start.

**It is the same format Better Continents uses,** so towns made for Better Continents load as they are. Baking your own buildings in the game is not here yet: Better Continents still does that in its own worlds. Not yet tested in the game.

</details>

---

![ᛊ X · TOWNS AND PLACES](https://img.shields.io/badge/X-TOWNS_AND_PLACES-5b2c83?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNyAxTDIgNkw4IDhMMyAxMyIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjYTQ4YWJhIiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B)

**Put the settlements and the boss altars where you want them.**

| | |
|---|---|
| 🏰 **Towns** | built from PlanBuild, Infinity Hammer or BuildShare blueprints, with guards or a hostile stronghold to liberate |
| 📍 **Location seeding** | put Eikthyr's altar, or any location, at the coordinates you choose in a new world |
| 🌊 **Clear of your water and roads** | the game's own houses, camps and caves never land in your lakes, rivers or on your roads |
| 🪨 **Placement filter** | optional: keeps ordinary locations off cliffs and out of the water |
| 🗿 **Cairn pins** | waymarkers on your map |
| ♻️ **Regenerate zones** | reset an area by hand and let it grow back on today's ground |

<details>
<summary>📖 <b>Read the saga</b> — towns and seeds</summary>

**Towns** level the ground under every building and clear the trees in its way. A stronghold's garrison fights back; clear it and the town is liberated and stays monster-free. With TerroritySmellatory installed, a town can register as a territory.

**Seeds apply when a world's locations are made,** which means a new world. A seed counts toward that location's usual number, so to place every copy of an altar, seed as many as the game would make.

</details>

---

![ᚺ XI · SEAS AND SKIES](https://img.shields.io/badge/XI-SEAS_AND_SKIES-1f4e79?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMiAxVjEzTTggMVYxM00yIDVMOCA5IiBmaWxsPSJub25lIiBzdHJva2U9IiM4MzlkYjUiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)

**Currents that carry ships, storms that cross the map, seasons that turn the sea.**

| | |
|---|---|
| 🌊 **Currents and tides** | crewed ships and swimmers drift; draw your own current streams in the Studio |
| 🍂 **Seasons turn the sea** | the season you are in changes how the currents run |
| ⛈️ **Storm cells** | storms that cross the map, the same on every player's screen, and the sea swells under them |
| 🌩️ **Devastating Storms** | a rare, real Valheim event that finds a player away from their base and rages for a few minutes |
| 🌬️ **Weather and wind** | force a weather everywhere, steer the wind, or lay down weather tracks |
| 🔥 **Remove or relocate the Ashlands** | turn the south pole into open ocean, or paint Ashlands anywhere on the map with GPU shader relocation (`Pole Shader Swap` + `Pole Shader Regions`) |
| ❄️ **Remove or relocate the Deep North** | turn the north pole into open ocean, or paint Deep North anywhere on the map with GPU snow shaders and arctic atmosphere |
| 🧊 **Poles' extras** | the Ashlands' red tint, burns and hull damage; freezing water and drifting pack ice |

<details>
<summary>📖 <b>Read the saga</b> — storms, seasons and poles</summary>

**Storm cells roam by default,** two in a standard-size world and more in a bigger one. Turn them off in the Weather tab, or draw your own. Every player works out the same storms from the world clock, so they line up without any extra network traffic.

**Devastating Storms come from Ragnarok's Wrath,** with its authors' permission, and every player needs BetterWorlds to see one. If you install Ragnarok's Wrath itself, BetterWorlds schedules none and leaves them to it. **Seasons** are read from Seasonality, Seasons by shudnal or Ragnarok's Wrath when you have one, and counted by BetterWorlds otherwise. A season changes the sea, not your stats.

**A pole is chosen when a world is made.** Tick the removal boxes before you create the world, or change them live in design mode. A removed pole takes its boss altar and its locations with it. Boss arenas, caves and events keep their own weather: a forced weather never overrides them. Not yet tested in the game.

</details>

---

![ᛇ XII · FORESTS AND CREATURES](https://img.shields.io/badge/XII-FORESTS_AND_CREATURES-c9a227?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxVjEzTTUgMUw4IDRNNSAxM0wyIDEwIiBmaWxsPSJub25lIiBzdHJva2U9IiNlMWNiODgiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)

**Forests and wildlife, tuned per biome.**

| | |
|---|---|
| 🌲 **Density** | thicken or thin the vegetation, overall and per biome |
| 🏔️ **Treeline** | trees stop above the height you choose |
| 🌳 **Flora zones** | circles of dense forest or open land |
| 🪓 **Clearing brush** | clears natural trees and rocks now, and the cleared ground stays clear when it regrows |
| 🐺 **Spawn rate and stars** | more or fewer creatures, and more stars far from the centre |
| 🕊️ **Sanctuaries** | no hostile spawns round the start, or inside any circle you draw |
| ⛰️ **High ground** | creatures spawn on peaks the game leaves empty |

Forest settings shape ground as it is made. Land you have already explored keeps its trees until its zones regrow.

---

![ᚢ XIII · BETTER CONTINENTS WORLDS](https://img.shields.io/badge/XIII-BETTER_CONTINENTS_WORLDS-b8860b?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMiAxM1YxTDggNVYxMyIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjZDdiYzc4IiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B)

**Your old worlds keep working. Upgrade when you are ready.**

| | |
|---|---|
| 🗺️ **Runs as before** | a world made with Better Continents runs on the Better Continents plugin, alt-biomes, wide sectors and baked placements included |
| ⬆️ **Upgrade** | one button turns it into a BetterWorlds world, ready for the Studio and design mode, at the same size |
| ↩️ **Revert** | undo the upgrade; your Better Continents settings come back from a verified copy |

<details>
<summary>📖 <b>Read the saga</b> — what an upgrade keeps, and what it cannot</summary>

**How it works.** Better Continents' own exporter captures the world's heightmap and biome map, and the upgrade finishes the next time you start the world. The Better Continents settings file is copied and checked, then kept outside the save folder. The new terrain follows the old closely, but not to the metre, so a building on steep ground can sit a little higher or lower.

**What it keeps.** The world's size and its save, wide worlds included. It also carries the fine heights, the forest and heat maps, the alt biomes as they were planted, and the baked town (with BetterBakes installed).

**What it cannot carry.** Better Continents' random alt-biome rules, its game-terrain mode and its in-game bake undo folder. The upgrade warns you, and for a world that leans on those, staying on Better Continents is still safe.

**Before you start:** back up the save, and move a world stored in Steam Cloud to local storage. Only the host (single player) or the dedicated server itself can upgrade a world: on a dedicated server, run `bw_bcupgrade` in the server's own console, not through an admin connected as a client — a remote admin's console is refused. The same restriction applies to `bw_bcupgrade revert`.

**Without the Better Continents plugin**, such a world shows a message instead of quietly making the wrong terrain.

</details>

---

![ᛃ XIV · DUNGEONS](https://img.shields.io/badge/XIV-DUNGEONS-8b1e1e?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNCAyTDEgNUw0IDhNNiA2TDkgOUw2IDEyIiBmaWxsPSJub25lIiBzdHJva2U9IiNiZjgzODMiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)

**Dungeons that start over when the last adventurer has left.**

| | |
|---|---|
| ⏳ **They reset on a clock** | every few hours of world time, a dungeon is built again: same rooms, full chests, the monsters back |
| 🚪 **Never over a player** | only when nobody is inside, and for a short while after the last one left |
| ⚰️ **Your things stay** | tombstones, pieces players built and tamed animals inside the dungeon survive the reset |
| 🐲 **Dungeons of your own** | a table gives a dungeon its own creatures and chest levels, or puts a crypt at the spot you choose |
| 🧰 **The Dungeons tab and `bw_dungeon`** | the list with each dungeon's state and clock, a reset button, a place panel and the settings; the console does the same |
| 👥 **Dressed dungeons need BetterDungeons** | a world whose dungeons carry their own creatures or chests lets in only the players who have it |

<details>
<summary>📖 <b>Read the saga</b> — how a reset works, and what is not here yet</summary>

**The clock is world time,** so on a dedicated server it runs while somebody is online. A dungeon nobody has entered since its last build is skipped, because the reset would give back the same dungeon. If the rebuilt rooms would come out different while a tombstone is inside, the reset is cancelled and the old dungeon stays.

**A table is one file,** `betterdungeons.json`, in the world's folder: the settings and a list of dungeons, each a vanilla dungeon under a new name. `bw_dungeon place` puts a vanilla dungeon at a spot, in ground nobody has visited yet or in a zone with no base in it. A zone with a base is refused, with the reason. Which vanilla dungeons a world has at all is still the Locations tab's decision.

**Not here:** caves that have no dungeon generator (`TrollCave02` and `BearCave`) are left alone, and a dungeon you place does not get a cleared approach. Not yet tested in the game.

</details>

---

![ᚠ THE TOOLBOX · QUICK START · KEYS · HOW-TO](https://img.shields.io/badge/THE_TOOLBOX-QUICK_START_%C2%B7_KEYS_%C2%B7_HOW--TO-8b1e1e?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTTMgNUw4IDFNMyA5TDggNSIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjYmY4MzgzIiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B)

**First ten minutes:** install with your mod manager → launch Valheim once → open the mod's `Studio` folder and run `betterworlds` (needs Python 3) → **New World** in the Studio (pick its size) → **Send to Game** → create the world → **F7**, hold **Left Alt**, hold **H**.

| Key | | Command | |
|---|---|---|---|
| **F7** | BetterWorlds Studio | `bw_altbiomes` | what alt biomes were placed, and why |
| **PageUp / PageDown** | switch tabs | `bw_bake info` | the baked town this game holds |
| **Left Alt** (hold) | aim with the window open | `bw_water here` | make a lake of the hollow you stand in |
| **H · O · U** (hold) | terrain · biome · local sculpt | `bw_roads status` | the roads in this world |
| | | `bw_pins status` | the location pins and where they went |
| | | `bw_poles` · `bw_poleshader` | inspect pole claims, stretched rings, and GPU shader swap status |
| | | `bw_bcupgrade status` | what an upgrade would do to this Better Continents world |

<details>
<summary>🛠️ <b>Start the Studio</b></summary>

Install **Python 3** first ([python.org](https://www.python.org/)). Open the mod's `Studio` folder (in your profile: `BepInEx/plugins/RavenIronStudios-BetterWorlds/Studio`; Gale and r2modman can open the profile folder for you) and run `betterworlds` (Linux, macOS), double-click `betterworlds.bat` (Windows), or run `python3 betterworlds.py`. Your browser opens on the Studio. Keep the launcher window open while you work, and always open the Studio from the address it prints, so your project is there next time.

</details>

<details>
<summary>🚀 <b>Send a design into your game</b></summary>

Press **Send to Game** on any Studio page. Pick your profile, then **Templates for new worlds** and **Send to game**. Create a new world from that profile and it starts from your design, in design mode. To change a world you already have, pick that world instead of the templates. A world appears in the list once it has been loaded in the game.

</details>

<details>
<summary>🖥️ <b>Put a design on a dedicated server</b></summary>

A dedicated server **makes a new world from your templates by itself,** the first time it starts a world name that has no save. So put every file in place **before that first start**: the size, roads, rivers, the baked town, the maps and the module files, all in the server's `BepInEx/config/BetterWorlds/` folder. If the server runs on your computer, **Send to Game** lists it. Otherwise press **Download .zip instead** and copy the files across.

The new world starts in design mode. When it is ready, an admin joins from a game and presses **F7 > Utilities & Layers > Finish design** to lock it for play. Players get the world's maps from the server when they join; they only need BetterWorlds installed.

</details>

<details>
<summary>🏘️ <b>Put a baked town in a new world</b></summary>

Copy the town's `placements.bcp` into `BepInEx/config/BetterWorlds/` (or send it with the launcher's `--install`), then create a new world. In the game, `bw_bake info` shows that the town is there. Everyone who joins needs the BetterBakes plugin at the same version.

</details>

<details>
<summary>📘 <b>The full guides</b></summary>

`BetterWorlds-source.zip` carries the **User Guide & How-To** and the **AI Agent Skill** in its `docs` folder, as PDFs and as Markdown. The AI Agent Skill is a ready-made skill for Claude Code and other AI assistants that help you build worlds.

</details>

---

![ᚷ MULTIPLAYER · ONE WORLD, SHAPED TOGETHER](https://img.shields.io/badge/MULTIPLAYER-ONE_WORLD%2C_SHAPED_TOGETHER-1f4e79?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMSAxTDkgMTNNOSAxTDEgMTMiIGZpbGw9Im5vbmUiIHN0cm9rZT0iIzgzOWRiNSIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D)

| Works with vanilla players and servers | Needs BetterWorlds on the server | Needs BetterWorlds on both ends |
|---|---|---|
| worlds whose terrain BetterWorlds does not shape stay open to vanilla players · on a vanilla server, BetterWorlds stands aside so your ground matches | the world's design files · the location pin map, which never leaves the server · a dedicated server's first-start world | world size, terrain, biomes, alt biomes, mountains, lakes, rivers, roads and poles · a world's BiomeUpgrade record, with BiomeUpgrade on every player · the map download, done for you when you join · design mode and live edits · weather and storms · BetterBakes for a world with a baked town · BetterDungeons for a world whose dungeons carry their own creatures or chests |

**Versions must match.** On a world BetterWorlds shapes, the server refuses a player whose BetterWorlds differs and tells them why. Update the server and its players together. The first join downloads the world's maps with a progress bar, and they are cached, so after that only what changed. Crossplay players download more slowly, and crossplay admins can edit only if the server allows it.

---

![ᛗ COMPATIBILITY · PLAYS WELL WITH OTHERS](https://img.shields.io/badge/COMPATIBILITY-PLAYS_WELL_WITH_OTHERS-2e5e3a?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMSAxM1YxTDkgN005IDEzVjFMMSA3IiBmaWxsPSJub25lIiBzdHJva2U9IiM4Y2E2OTIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)

| Mod | |
|---|---|
| 🛑 **Other world-generation mods** | **Use one per world.** They shape the same terrain as BetterWorlds and have not been tested together. |
| **Better Continents** | Keep it for your Better Continents worlds. A new world is a BetterWorlds world unless you switch Better Continents on for it when you create it. |
| **Tarn** | If it is installed, it builds the lake and stream water and BetterWorlds leaves that to it. Rivers still carve. |
| **Ragnarok's Wrath** | If it is installed, it keeps the Devastating Storms and the seasons clock. BetterWorlds schedules none of its own. |
| **Seasonality · Seasons by shudnal** | BetterWorlds reads the season from them when they are installed. |
| **FireFront** | Rain from BetterWorlds' storms puts its fires out. |
| **Expand World Size · Expand World Data** | Expand World Size lays the world out when it is installed, and Expand World Data is told the world's size (tested with Expand World Data 1.86 on Valheim 1.0.32; `BetterWorlds.Compat.dll` expands `Heightmap.s_tempBiomeWeights` and bridges `ZoneSystem.PlaceVegetation` so mixed custom biomes load cleanly). Biomes you paint are kept by name. Ordinary location counts are not multiplied when Expand World Data is installed. |
| **HearthBelow** | Dig caves into the land you drew. Regenerating zones keeps them, and a cave with a home in it or next to it is never regenerated. Tested with HearthBelow 0.7.1. |
| **BiomeUpgrade** | BetterWorlds is one of its hosts: it keeps a world's upgrade record in the world's folder and tells BiomeUpgrade which points your painted biome map decides. Optional. |
| **VALtima** | Its compiled towns and roads are read as they are. |
| **PlanBuild · Infinity Hammer · BuildShare** | Their blueprints build Towns. |
| **TerroritySmellatory** | Towns can register as its territories. |
| **r2modman · Gale · Thunderstore Mod Manager** | Send to Game finds their profiles. |

---

![ᛚ SETTINGS · BEPINEX CONFIG](https://img.shields.io/badge/SETTINGS-BEPINEX_CONFIG-b8860b?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTDggNSIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjZDdiYzc4IiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B)

All safe to leave alone. They are in `BepInEx/config/com.wubarrk.betterworlds.cfg`; the three brush keys and `ParallelBiomeGridLoad` are in `com.wubarrk.betterworlds.lands.cfg`, and the water and baked-town settings are in `com.wubarrk.betterworlds.lakes.cfg` and `com.wubarrk.betterworlds.bakes.cfg`.

<details>
<summary>🔒 <b>On the server</b> — the server's own settings decide</summary>

| Section | Setting | What it does |
|---|---|---|
| Sync | `Lock Configuration` | ServerSync lock: only the server config and `adminlist.txt` admins can change server-owned settings |
| Poles | `Fix Poles On Stretched Worlds` | fixes Deep North snow paint, polar weather, and calm sea on stretched worlds (synced by ServerSync) |
| Poles | `Pole Shader Swap (experimental)` · `Pole Shader Regions` · `Allow Pole Shader Overrides` | relocates compiled-in Ashlands and Deep North GPU shaders to painted regions or stretched rings (synced by ServerSync) |
| Compatibility | `Mod Compatibility For Valheim 1.0.30` · `Claim Pole Fixes Early` | read by `BetterWorlds.Compat.dll` preloader patcher at startup for Valheim 1.0.30+ shims and early pole hooks |
| Multiplayer | `RequireMatchingClients` | refuse players whose BetterWorlds differs, on worlds it shapes |
| Dungeons | `Enable Dungeons` · `Tick Seconds` · `Empty Grace Seconds` | switch the dungeon module off, how often the reset clock looks, how long a dungeon must be empty first |
| Multiplayer | `MapTransferRateKBps` | how fast a joining player downloads the maps |
| Multiplayer | `AllowCrossplayDesignAdmins` | let crossplay admins edit in design mode |
| Worlds | `AdoptTemplatesIntoNewWorlds` | new worlds start from your design |
| Worlds | `AdoptTemplatesIntoLegacyWorlds` | worlds you already had take your design once, the first time they load |
| General | `BCLegacyMode` | keeps the land shaping out of worlds created or first loaded while it is on |
| AltBiomes | `Enabled` | off hands every alt biome back to the game (needs a restart) |
| BiomeUpgrade | `GatedBiomes` · `Built-in Wastes Rule` | with the BiomeUpgrade mod: the added biomes (default `wastes`) whose painted pixels take effect only outside explored ground |

</details>

<details>
<summary>🖥️ <b>Local to your game</b> — yours alone</summary>

| Section | Settings |
|---|---|
| **Studio** | `ToggleKey` · `TabPrevKey` · `TabNextKey` · `AimKey` · `LocalSculptKey` · `WorldTerrainBrushKey` · `BiomeBrushKey` |
| **Multiplayer** | `MapCacheMaxMB` |
| **Maps** | `Max Map Size` · `Compact Maps` · `Map Memory` (how big a map picture this machine reads, and how much memory big maps may use) |
| **Worlds** (lands file) | `ParallelBiomeGridLoad` (builds a big world's biome grid on every core) |
| **Water** (lakes file) | `BuildRange` · `LakeVolume` |
| **BakedPlacements** (bakes file) | `Draw Distance` · `Ground Budget MB` · `Kept Layers` |
| **LiveBridge** | `Enabled` · `Port` (lets the Studio's 3D view talk to your running game; off by default) |

</details>

---

![ᛟ CREDITS · THANK YOU](https://img.shields.io/badge/CREDITS-THANK_YOU-1b1b1b?style=for-the-badge&labelColor=c9a227&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMiAxM0w4IDZMNSAyTDIgNkw4IDEzIiBmaWxsPSJub25lIiBzdHJva2U9IiMxYjFiMWIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)

**Needs:** [BepInExPack Valheim](https://valheim.thunderstore.io/package/denikson/BepInExPack_Valheim/) `5.4.2360` · [JsonDotNET](https://valheim.thunderstore.io/package/ValheimModding/JsonDotNET/) `13.0.4`

- **Better Continents** by billw2012 and Jere Kuusela, carried on by Wubarrk. BetterWorlds is its successor: the world-size engine, the alt-biome engine, the baked-town design, the map core and High Terrain are ported from it, with permission.
- **Tarn** and **Ragnarok's Wrath** by Raven Iron (NomadicWar and Wubarrk). The water and the Devastating Storms and seasons are ported from them, with permission.
- **Undertow**, also by Raven Iron: a fuller port is planned.
- **[three.js](https://threejs.org)** (MIT) draws the Studio's 3D preview.

*Made by Wubarrk. Bug reports welcome on [Discord](https://discord.com/invite/GTTCnGS6Ym).* **License:** LGPL-2.1, like Better Continents. The full source is in this package as `BetterWorlds-source.zip`; the full text is in `LICENSE.md`.

<details>
<summary>ᛟ <b>The runes on this page</b> — every banner is sealed with one</summary>

| Rune | Means | Seals |
|---|---|---|
| ![ᛜ Ingwaz](https://img.shields.io/badge/-INGWAZ-c9a227?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxTDkgN0w1IDEzTDEgN1oiIGZpbGw9Im5vbmUiIHN0cm9rZT0iI2UxY2I4OCIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D) | the seed, a thing complete |  |
| ![ᛞ Dagaz](https://img.shields.io/badge/-DAGAZ-8b1e1e?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMSAyVjEyTDkgMlYxMkwxIDIiIGZpbGw9Im5vbmUiIHN0cm9rZT0iI2JmODM4MyIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D) | dawn, a new day |  |
| ![ᛊ Sowilo](https://img.shields.io/badge/-SOWILO-4682b4?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNyAxTDIgNkw4IDhMMyAxMyIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjOTliYWQ1IiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B) | the sun, victory |  |
| ![ᚾ Nauthiz](https://img.shields.io/badge/-NAUTHIZ-b8860b?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxVjEzTTIgNUw4IDkiIGZpbGw9Im5vbmUiIHN0cm9rZT0iI2Q3YmM3OCIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D) | need, what must be |  |
| ![ᚲ Kenaz](https://img.shields.io/badge/-KENAZ-c9a227?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNOCAyTDMgN0w4IDEyIiBmaWxsPSJub25lIiBzdHJva2U9IiNlMWNiODgiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | the torch, light in the dark |  |
| ![ᛏ Tiwaz](https://img.shields.io/badge/-TIWAZ-8b1e1e?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxM1YxTTEgNUw1IDFMOSA1IiBmaWxsPSJub25lIiBzdHJva2U9IiNiZjgzODMiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | Tyr, law and justice |  |
| ![ᛒ Berkano](https://img.shields.io/badge/-BERKANO-5b2c83?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxVjEzTTMgMUw4IDRMMyA3TDggMTBMMyAxMyIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjYTQ4YWJhIiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B) | the birch, growth |  |
| ![ᚹ Wunjo](https://img.shields.io/badge/-WUNJO-2e5e3a?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTDggNEwzIDciIGZpbGw9Im5vbmUiIHN0cm9rZT0iIzhjYTY5MiIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D) | joy, fellowship |  |
| ![ᛚ Laguz](https://img.shields.io/badge/-LAGUZ-1f4e79?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTDggNSIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjODM5ZGI1IiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B) | water, the flow |  |
| ![ᛈ Perthro](https://img.shields.io/badge/-PERTHRO-b8860b?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxVjEzTTMgMUw2IDRMOSAxTTMgMTNMNiAxMEw5IDEzIiBmaWxsPSJub25lIiBzdHJva2U9IiNkN2JjNzgiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | the lot cup, chance |  |
| ![ᚱ Raidho](https://img.shields.io/badge/-RAIDHO-c9a227?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTDggNEwzIDdMOCAxMyIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjZTFjYjg4IiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B) | the ride, the road |  |
| ![ᛉ Algiz](https://img.shields.io/badge/-ALGIZ-2e5e3a?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxM1YxTTUgNkwxIDJNNSA2TDkgMiIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjOGNhNjkyIiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B) | the elk, protection |  |
| ![ᚺ Hagalaz](https://img.shields.io/badge/-HAGALAZ-1f4e79?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMiAxVjEzTTggMVYxM00yIDVMOCA5IiBmaWxsPSJub25lIiBzdHJva2U9IiM4MzlkYjUiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | hail, the storm |  |
| ![ᛇ Eihwaz](https://img.shields.io/badge/-EIHWAZ-c9a227?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxVjEzTTUgMUw4IDRNNSAxM0wyIDEwIiBmaWxsPSJub25lIiBzdHJva2U9IiNlMWNiODgiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | the yew, endurance |  |
| ![ᚢ Uruz](https://img.shields.io/badge/-URUZ-b8860b?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMiAxM1YxTDggNVYxMyIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjZDdiYzc4IiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B) | the aurochs, raw strength |  |
| ![ᛃ Jera](https://img.shields.io/badge/-JERA-8b1e1e?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNCAyTDEgNUw0IDhNNiA2TDkgOUw2IDEyIiBmaWxsPSJub25lIiBzdHJva2U9IiNiZjgzODMiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | the harvest, the year's reckoning |  |
| ![ᚠ Fehu](https://img.shields.io/badge/-FEHU-8b1e1e?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTTMgNUw4IDFNMyA5TDggNSIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjYmY4MzgzIiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B) | cattle, wealth earned |  |
| ![ᚷ Gebo](https://img.shields.io/badge/-GEBO-1f4e79?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMSAxTDkgMTNNOSAxTDEgMTMiIGZpbGw9Im5vbmUiIHN0cm9rZT0iIzgzOWRiNSIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D) | the gift, give and take |  |
| ![ᛗ Mannaz](https://img.shields.io/badge/-MANNAZ-2e5e3a?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMSAxM1YxTDkgN005IDEzVjFMMSA3IiBmaWxsPSJub25lIiBzdHJva2U9IiM4Y2E2OTIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | humankind, the folk |  |
| ![ᛟ Othala](https://img.shields.io/badge/-OTHALA-1b1b1b?style=for-the-badge&labelColor=c9a227&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMiAxM0w4IDZMNSAyTDIgNkw4IDEzIiBmaWxsPSJub25lIiBzdHJva2U9IiMxYjFiMWIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | the homestead, heritage |  |

</details>
