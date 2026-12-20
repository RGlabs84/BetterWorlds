# Oceans and Weather reference

This file covers the **BetterOceans** module (currents, the weather link, Ashlands water, Deep North extras, polar removal, the heat, cold and lava maps) and the **BetterWeather** module
(forced weather and wind, storm cells, weather tracks, biome skies, Devastating Storms, seasons). Read it when you edit `oceans.json`, `oceans_worldgen.json` or `weather.json`, when a
player asks why a pole is gone or why the sky behaves oddly, or when you design currents or storms in the Studio. Both modules are runtime
modules except one file: `oceans_worldgen.json` is the per-world polar decision and is a worldgen file (frozen with the world unless design
mode is on). Better Continents worlds are covered in `better-continents.md`.

> **Test status (0.12.0):** **Ashlands Anywhere & Deep North Anywhere** (painted biome map + `[Poles] Pole Shader Swap (experimental)` + `Pole Shader Regions`, `PoleClaims`, `bw_poles`, `bw_poleshader`) are **verified in Valheim 1.0.32** (`29/29` client autotest PASS: NW Ashlands with Charred Fortress/ash sky/GPU shaders and SE Deep North with snow pines/cabin/dungeon/GPU shaders). Currents, storms, seasons, polar removal live edits, and dedicated `heatmap.png`/`coldmap.png`/`lavamap.png` overrides remain offline-checked only.

## 0.12.0 Ashlands Anywhere & Deep North Anywhere (GPU Pole Shaders)

BetterWorlds **0.12.0** brings full Better Continents 0.12.0 pole-shader parity into `BetterWorlds.Director` (`Core/Poles/`) + `patchers/BetterWorlds.Compat.dll`:

- **Preloader claims (`PoleClaims` / `BetterWorldsClaims`):** with `[Compatibility] Claim Pole Fixes Early = true`, `BetterWorlds.Compat.dll` claims snow-paint and polar weather ring hooks before other plugins load, coexisting cleanly with Expand World Size / Expand World Data.
- **GPU shader relocation (`PoleShaderSwap` + `PoleShaderRegions`):** with `[Poles] Pole Shader Swap (experimental) = true` and `[Poles] Pole Shader Regions = true` (server-owned via ServerSync), BetterWorlds patches Valheim's SoftRef bundles (`AssetsTools.NET`, ILRepack-merged into `BetterWorlds.Director.dll`, cached in `BepInEx/cache` after a one-time ~12 s build) to relocate `Custom/Heightmap`, `Custom/Piece`, `Custom/StaticRock`, and `Custom/Vegetation` polar shaders to painted regions anywhere on the map or to stretched world rings.
- **Cross-mod overrides (`WorldRegionShader.API` v1):** enabled by `[Poles] Allow Pole Shader Overrides = true` (ServerSync) so sibling mods can register custom polar regions or ring scales.
- **Console diagnostics:** `bw_poles` prints active pole claims, stretched rings, and owners; `bw_poleshader` prints patched bundle/shader state and active regions. Note: never trigger redundant Unity 6 AssetBundle reloads in `PoleOwners.Refresh()`.

## Overview

| Module | Plugin GUID | Module id | F7 Studio tab | Version |
|---|---|---|---|---|
| BetterOceans | `com.wubarrk.betterworlds.oceans` | `BetterOceans` | **Oceans** | 0.11.2 |
| BetterWeather | `com.wubarrk.betterworlds.weather` | `BetterWeather` | **Weather** | 0.11.0 |

Each module is versioned separately after the 0.11.0 baseline (0.11.2 changed BetterOceans, not BetterWeather). BetterOceans is a worldgen module, so its version is part of the join check (`worlds-and-multiplayer.md`); BetterWeather's is not.

`F7` opens the F7 Studio (`[Studio] ToggleKey`), `PageUp` / `PageDown` switch tabs. Neither module has BepInEx config keys of its own. The
Director keys that matter here: `[Worlds] AdoptTemplatesIntoNewWorlds` (bool, default true), `[Worlds] AdoptTemplatesIntoLegacyWorlds`
(bool, default true), `[General] BCLegacyMode` (bool, default false).

## Files

| File | Where | Synced to clients | Kind |
|---|---|---|---|
| `oceans.json` | global templates, and the world folder | yes (live push, about 0.6 s debounce) | runtime |
| `oceans_worldgen.json` | world folder only | yes | worldgen |
| `weather.json` | global templates, and the world folder | yes (live push) | runtime |

- A **new** world copies the global templates (including `oceans.json` and `weather.json`) into its world folder once. After that the
  global files do not affect it.
- An absent file means all defaults. The file is only created when someone edits in the tab.
- Editing a runtime file on disk while the world runs reloads it (`oceans.json changed on disk; reloading.`). A malformed file keeps the last
  good config and the file is not touched.
- On a remote client the files are the server's copy and the tabs are read-only ("Read-only: these settings come from the server.").
  Non-admins see "Read-only: only the host or an admin can change ocean settings." (weather: "... weather settings.").
- Unknown keys are ignored. The writer is indented JSON.

> **Warning:** synced file names are in the template adoption list. A copy of `oceans_worldgen.json` in the **global templates** folder is
> adopted into new worlds and overrides the `RemoveAshlands` / `RemoveDeepNorth` flags of `oceans.json`. Never put one there.

## oceans.json

Class `OceanConfig`. NaN and Infinity fall back to the default; everything else is clamped. When anything is clamped or dropped one line is
logged: `[BetterOceans] oceans.json: N value(s) clamped into their allowed range, M entry/entries dropped (empty or invalid).` Valid files
round-trip unchanged.

| Key | Type / unit | Default | Clamp | Meaning |
|---|---|---|---|---|
| `CurrentsEnabled` | bool | true | | Master switch for ship and swimmer drift |
| `MaxCurrentSpeed` | float, m/s | 1.25 | 0.05 to 4 | Ceiling of the procedural current; scale of authored streams |
| `TidePeriodSeconds` | float, seconds | 1200 | 60 to 86400 | Tide cycle length |
| `TideAmplitude` | float | 0.35 | 0 to 1 | Tide modulation of the open-ocean flow |
| `CoastalStrength` | float | 0.65 | 0 to 3 | Tidal steering along shores (depth under 28 m) |
| `SwimmerDriftFactor` | float | 0.25 | 0 to 2 | Share of water speed applied to a swimming player |
| `ShipDriftFactor` | float | 0.85 | 0 to 3 | Coupling of the water to a crewed hull |
| `VisualDriftLines` | bool | true | | Arrows in the F7 Studio overlay |
| `FlotsamEnabled` | bool | true | | **Preview only**: the game spawns no flotsam |
| `FlotsamDensity` | float | 0.5 | 0 to 1 | Preview only |
| `RemoveAshlands` | bool | false | | World-creation template for the polar snapshot (see Polar removal) |
| `RemoveDeepNorth` | bool | false | | Same, for the north |
| `DeepNorthCalmSeaFollowsMaps` | bool | false | | 0.11.2, opt-in world-creation template: a NEW world's calm Deep North sea follows its cold map (see "The calm Deep North sea"). Written only when true |
| `AshlandsWaterEnabled` | bool | true | | Red boiling-sea tint; forced off while Ashlands are removed |
| `BoilingDamageSwimmers` | bool | true | | Off: no Ashlands heat build-up for any character |
| `BoilingDamageShips` | bool | true | | Off: no Ashlands hull damage |
| `BoilingOceanDistanceOffset` | float, metres | 0 | -2000 to 2000 | Studio preview only; unused by the game |
| `DeepNorthPolarEnabled` | bool | true | | Master switch for Deep North extras (hypothermia, floes) |
| `DeepNorthWaveCalmFactor` | float | 0.85 | 0 to 1 | **Deprecated, ignored** (wave calm is GPU-side) |
| `DeepNorthPackIceEnabled` | bool | true | | Pack ice floes (needs `DeepNorthPolarEnabled`) |
| `DeepNorthIceDensity` | float | 0.6 | 0 to 1 | Share of floes shown; active cap is 24 at 1.0 |
| `DeepNorthIceDriftSpeed` | float | 0.2 | 0 to 2 | Multiplier on floe drift |
| `DeepNorthIceHullDamage` | bool | true | | Owner-only hull damage from floes |
| `DeepNorthIceDamageMultiplier` | float | 1.5 | 0 to 5 | Scale of that damage |
| `DeepNorthHypothermiaEnabled` | bool | true | | Swimming in Deep North counts as freezing |
| `DeepNorthHypothermiaRate` | float | 2.0 | 0 to 10 | **Deprecated, ignored** |
| `WeatherCurrentsEnabled` | bool | true | | The season (BetterWeather) turns and weighs the currents and storms add surge; needs BetterWeather. Off: the currents ignore the weather |
| `StormSurgeMultiplier` | float | 1.6 | 1 to 4 | Most a running storm multiplies the current by (1 = no surge). The same number Undertow used |
| `CurrentStreams` | list | empty | max 64 streams | Authored current streams |

### CurrentStreams

| Key | Type / unit | Default | Clamp | Meaning |
|---|---|---|---|---|
| `id` | string | "" | 64 characters | Studio identifier |
| `name` | string | "" | 128 characters | Label (shown in the F7 Studio list) |
| `speed` | float, knots slider | 12 | 0 to 40 | `speed <= 0` makes the stream ignored; Studio slider is 2 to 25 |
| `width` | float, metres | 950 | 50 to 5000 | Corridor half-width |
| `color` | string | "" | 32 characters | Studio colour, unused by the game |
| `points` | list of `{x, z}` | empty | max 512 points | Polyline, world metres, flow runs first to last |

- Point `x` and `z` are clamped to +-102000 m (the largest total radius a `world.json` can ask for); non-finite points are removed. A stream with fewer than 2 points is ignored (kept in the file).
- More than 64 streams or 512 points per stream are cut off. Null entries are dropped.
- Axes: +X east, +Z north, world centre (0, 0).

Minimal valid file:

```json
{
  "CurrentsEnabled": true,
  "MaxCurrentSpeed": 1.25,
  "CurrentStreams": [
    {
      "id": "gulf-1",
      "name": "Northern Gulf Stream",
      "speed": 12,
      "width": 950,
      "color": "#38bdf8",
      "points": [ { "x": -6000, "z": -3000 }, { "x": -2000, "z": 1000 }, { "x": 3000, "z": 2500 } ]
    }
  ]
}
```

## Currents and drift physics

The current field is a pure function of the world seed, the ZNet clock and the terrain. It is 0 over land and fades to 0 over the last 8 m of
water depth.

- **Open ocean:** three sine waves (wavelengths 6000, 3500, 1800 m; weights 1, 0.6, 0.35; direction and phase from the seed), times
  `0.95 * (1 + TideAmplitude * sin(2 pi t / TidePeriodSeconds))`.
- **Shores:** within 28 m depth a tangential tidal term `CoastalStrength * shelf * sin(tide)` plus 15 percent onshore push.
- **Channels:** where terrain rises at least 20 m on both sides (probed at 64 m and 160 m) speed is multiplied up to 1.6.
- **Authored streams** add on top (below). The sum is clamped to `MaxCurrentSpeed`, or to `min(MaxCurrentSpeed + streamStrength * fade, 4.5)`
  where a stream contributes.
- Season and storm surge inputs exist in the code but are not wired: the game always passes season 0 and surge 1.0.

Authored stream: along the nearest segment of the polyline the magnitude at the centre line is `speed / 8 * MaxCurrentSpeed` (speed 8 equals one
`MaxCurrentSpeed`), with a smoothstep falloff to 0 at `width` metres from the line. Overlapping streams add. Ends are not tapered.

Who drifts:

- **Ships:** only the ZDO owner's machine, only with a player aboard, body awake, game Y at most 32. Per physics tick the velocity change is
  `water * clamp(ShipDriftFactor * dt * headFactor, 0, 1) * edgeFade`, where `headFactor = 1 - hullSpeedAlongCurrent / waterSpeed` clamped to
  0..1 (a hull already moving with the water gets nothing) and `edgeFade` is 1 up to 300 m inside the world's total radius (`WorldRadius + EdgeSize`; 10200 m in a vanilla world)
  and 0 from 80 m inside it (10420 m), linear between. The game's own push-back starts at the same 80 m, so the drift is gone by then.
- **Swimmers:** the local player only, owner only, while swimming: `water * SwimmerDriftFactor`, capped at 0.85 of the swim speed.
- **Caching:** each ship (and the single swimmer cache) re-samples the field at most every 0.4 s or after moving 12 m; one sample costs up to 9
  terrain-height reads.

## Polar removal

Polar removal turns the vanilla Ashlands (south) and Deep North (north) into open ocean for one world.

### When it is decided

- The choice is stored per world in `oceans_worldgen.json` and is read when the world loads, before the world generator is built.
- A **new** world takes `RemoveAshlands` / `RemoveDeepNorth` from its (adopted) `oceans.json` at its first load and writes them to
  `oceans_worldgen.json`. The tab's polar toggles at the main menu edit the global `oceans.json` (about 1 s after the last change).
- A world that already existed but has no `oceans_worldgen.json` gets a file with both flags false ("poles intact"). Log:
  `World '<name>' already existed without a polar setting: its poles stay intact (polar removal only applies to worlds created after it was set).`
  plus `The oceans.json template asks for removal; that is ignored for this world.` when the template asked for removal.
- No file is written for the menu world, for a Better Continents world, or on a remote client. A remote client uses the server's file; if
  none arrives it logs `The server did not send oceans_worldgen.json; using vanilla poles.`
- A malformed file: `oceans_worldgen.json is malformed (<error>); treating the poles as vanilla for this session.`

```json
{
  "RemoveAshlands": false,
  "RemoveDeepNorth": false,
  "Note": "World-creation setting for this world. Written once when the world was first loaded; edit before loading the world to change it (it only affects terrain generated afterwards)."
}
```

| Key | Type | Default | Meaning |
|---|---|---|---|
| `RemoveAshlands` | bool | false | Remove the south pole |
| `RemoveDeepNorth` | bool | false | Remove the north pole |
| `DeepNorthCalmSea` | bool | false | 0.11.2, opt-in: the calm Deep North sea follows the cold map (see "The calm Deep North sea"). Written only when true, so a file without it is the 0.11.1 file |
| `Note` | string | text above | Informational |

Changing it later: edit the file before the next load, or use design mode (below). Editing the file while the world runs without design mode
logs `oceans_worldgen.json changed, but the polar setting is frozen with the world. It is read the next time the world loads.`
Already-saved objects (buildings, earlier vegetation) are never moved.

### The rings, in words

All distances are metres from the world centre. They follow the world's **layout**: with `Layout` `"scaled"` (the default, see `worlds-and-multiplayer.md`, "World size") the ring
centre and radius are multiplied by `Ratio = WorldRadius / 10000`; in a vanilla-sized world, with `Layout` `"vanilla"`, with Expand World Size installed, `Ratio` is 1. The Director gives
the game's own ring predicates (`IsAshlands`, `IsDeepnorth`, the gap and height functions) exactly these numbers, and Oceans reads them back, so removal, the blend and the labels sit on the
real rings. With `wobble = 100 * sin(20 * atan2(x, z))` (the 100 m wobble is **not** scaled):

- **Ashlands ring distance** `r = sqrt(x^2 + (z - 4000 * Ratio)^2) - (12000 * Ratio + wobble)`. `r > 0` means inside the Ashlands (south edge, around z below
  -8000 * Ratio near x = 0).
- **Deep North ring distance** `r = sqrt(x^2 + (z + 4000 * Ratio)^2) - (12000 * Ratio + wobble)`. `r > 0` means inside the Deep North (north edge, around z
  above 8000 * Ratio near x = 0).
- Not scaled, as in Better Continents: the blend below (250 m), the 400 m width of the ring gaps, the 300 m heat gradient of the Ashlands sea, the Deep North's calm-sea wave fade
  (the water shader draws it by the game's own 12000 m circle) and the shaping constants inside `GetAshlandsHeight`.
- **Blend:** `smoothstep(r / 250)`: 0 at the ring, 1 at 250 m inside it.
- **Height:** `h' = h + (min(h, -28) - h) * blend` in game Y. Land is pushed down toward -28; it is never raised. Sea level is game Y 30.
- **Biome label:** any `AshLands` / `DeepNorth` label becomes Ocean. Inside the ring the label is Ocean when `r >= 250` or when the final
  height is at or below game Y 30; dry land inside the 250 m band keeps the label it came with.
- The patches run after BetterLands (very high priority) and BetterMountains (high) and are allocation-free and exception-safe because they run on
  the terrain builder threads. The vanilla "gap" ramps and the GPU wave fade are left alone.

### What a removed pole switches off

| Removed | Switched off |
|---|---|
| Ashlands | lava, ash and cinder weather, the Ashlands environment, boiling-sea heat on swimmers and ships, the minimap heat colour, the red water tint |
| Deep North | the Deep North environment, snow building on cultivated ground, swimmer hypothermia, pack ice floes |

Locations that only exist in a removed biome are disabled before generation; mixed ones lose the removed biome. Log:
`Polar removal (<biomes>): disabled N location(s) that only exist there, removed the biome from M mixed location(s).` Boss altars of that pole
disappear with it. The menu world is always vanilla.

### Design mode (live change)

With design mode on and you being host, single player or admin, **Oceans** tab section 2 shows live toggles
`Remove Ashlands (south pole becomes open ocean)` and `Remove Deep North (north pole becomes open ocean)`. A flip writes
`oceans_worldgen.json`, republishes the snapshot, restores the location list and calls
`DesignMode.NotifyWorldgenChanged("BetterOceans", ["oceans_worldgen.json"], area)`; the Director then pushes the file, rebuilds biomes and terrain
for the ring area (bounding box of the ring plus 250 m blend plus 200 m padding, so large) and regenerates zones. Remote admins' edits are
uploaded to the server first. Messages: `This world runs on Better Continents; its poles cannot be changed from here.` /
`Design mode is off (or you are not the host / an admin): the poles are fixed once a world exists.` / `Host / admin only.` /
`Could not save the polar setting (see the log); nothing changed.`

> **Not yet tested in game:** live polar edits and the follow-up zone regeneration.

### What the Studio shows

The Studio's world map (hub overview, sub-studio backdrops, the 3D page) uses the same ring maths as the game. The ring radius and centre offset are the vanilla 12000 m and 4000 m times the project's layout ratio (`radius / 10000` when its **Layout** is `scaled`, 1 for `vanilla`); the 100 m wobble, the 250 m blend and the -28 m floor are not scaled:

- Poles start at the real rings, not at a straight band. The Ocean studio checkboxes (`chk-remove-ashlands`, `chk-remove-deepnorth` in
  `tools/ocean-currents/ocean_builder.html`) write `RemoveAshlands` / `RemoveDeepNorth` into the project's oceans block; pages re-render on the
  store change.
- Removed: heights blend down to the floor (Studio datum -58, which is game Y -28; Studio sea level = 0); the label is Ocean past the 250 m band
  or where the final height is at or below sea level; the removed rim renders as ordinary ocean, no red or ice tint.
- Not removed: boiling red appears only over Ashlands water, fading in over the first 300 m past the ring (the game's heat gradient) and only
  while `AshlandsWaterEnabled` is not false; ice-blue water only inside the Deep North ring.
- The Studio's heightmap/biomemap **export is unchanged**: it does not include polar removal, because the game applies removal itself from
  `oceans_worldgen.json`. The Studio's `oceans.json` export carries the two flags.
- Ocean studio floes are drawn only inside the real Deep North and not at all when it is removed.

## The weather link (season and storm surge)

BetterOceans reads two things from BetterWeather by reflection on `BetterWorlds.Weather.WeatherApi` (modules never reference each other): the season (`SeasonIndex`, 0 Spring, 1 Summer,
2 Fall, 3 Winter) and `SurgeFactorAt(x, z, netTime, peak)`. The binding is looked for again every 5 s until it is found, because plugin load order is not fixed. **Soft:** without BetterWeather
(or with a Weather build whose API lacks a member) the season is 0 and the surge is 1, which is exactly the field this module made before the link existed.

* **Season**: the current field's streams turn by 15 degrees times the season index (Spring 0, Summer 15, Fall 30, Winter 45 degrees) and its strength is multiplied by 0.95 (Spring), 0.8 (Summer),
  1.1 (Fall) or 1.25 (Winter).
* **Storm surge**: a running storm multiplies the current by up to `StormSurgeMultiplier` at the storm's centre: a Devastating Storm, and a storm cell too when `CellSurge` is on in `weather.json`.
  `StormSurgeMultiplier` 1 switches the surge off.
* `WeatherCurrentsEnabled` false switches the whole link off. The Oceans tab shows it as one line: `Weather link: season <name>, storm surge up to <n>x (<Weather status>).`, or
  `Weather link: off (the currents ignore season and storms).`, or `Weather link: BetterWeather is not installed; the currents do not follow the season and storms add no surge.`
* Ice floes deliberately ignore season and surge, so floe drift is the same on every client.
* The F7 Oceans tab has the checkbox `Season and storms change the currents (needs BetterWeather)` and the **Storm Surge** slider (1 to 4; `off` at 1). The web Oceans page has the same two
  controls (**Season/storm currents** and **Storm Surge**), and `ocean_cli.py` writes both keys. The Utilities tab shows `WeatherApi.StatusLine`.

## The heat, cold and lava maps

All three are any PNG (grey as it is, colour by brightness), square over the heightmap's square, row 0 north; worldgen files (frozen with the world, taken again in design mode, the biomes rebuild).
Details of the files and the cfg keys: `terrain.md`. A Better Continents legacy world has its own maps and BetterOceans publishes none. Not yet tested in game.

- `heatmap.png` times `Heatmap Scale` (default 10; the game takes 0 to 1,000,000 as it is, else 10 with `Heatmap Scale must be a number from 0 up; 10 is used.`) replaces the game's Ashlands: `IsAshlands` is `heat > 0` and the Ashlands ocean gradient is `heat - 0.00001`. With a heat map **the game's own
  burning Ashlands sea is gone and only the map's heat counts**. Patches: `WorldGenerator.IsAshlands`, `GetAshlandsOceanGradient` (prefixes).
- `coldmap.png` times `Coldmap Scale` (default 10, clamped to 0 to 100 with a note) replaces the game's Deep North: `IsDeepnorth` is `cold > 0` (patch `ColdMapPatch`, a prefix on `WorldGenerator.IsDeepnorth`). The Deep North
  weather at sea, snow on cultivated ground, the frozen rivers, the swimmer hypothermia and the pack ice follow it. **The calm Deep North sea does not, unless the world opts in** (below): Better Continents 10
  moved the CPU wave fade with the cold map, but the water shader draws the game's own ring, so boats rode calm water under big drawn waves; BetterWorlds keeps the calm sea on the ring by default, where what is
  drawn and the buoyancy agree.
- `lavamap.png` (worlds created by 0.11.2 or later): where the Ashlands ground is lava; it replaces the alpha of the Ashlands ground mask (`LavaMapPatch`, a postfix on `WorldGenerator.GetAshlandsHeight`).
  A transparent pixel (alpha below 8) of a picture with alpha keeps the game's own lava there; a picture without alpha decides everywhere (BC10). Every machine reads it the same way.
- **No heat (cold) map on a world created by 0.11.2 or later:** the painted `biomemap.png` decides where it has an opinion: painted AshLands (or a biome Expand World Data gives lava) is Ashlands, painted
  DeepNorth is Deep North, any other painted biome is neither, black keeps the game's ring. The ocean gradient stays the game's. A world made before 0.11.2 (`maps_worldgen.json`) keeps the rings.
- **Expand World Data** answers `IsAshlands` and `GetAshlandsOceanGradient` from its own world yaml with prefixes of its own. Harmony runs every prefix and the last write wins, so BetterOceans' prefixes run
  **after** Expand World Data's (0.11.2; before, the heat map lost to Expand World Data). A world made before 0.11.2 keeps the old outcome (Expand World Data's answer wins where it gave one).
- **Deep North weather:** the game asks `IsDeepnorth(x, camera height)` in `EnvMan.UpdateEnvironment` and `EnvMan.GetBiome` (a vanilla quirk; its ring hardly cares). While a cold map or the painted biome
  map drives `IsDeepnorth`, both calls are rewritten to ask at the camera's x and z (`DeepNorthWeatherPatch`, Better Continents 10's rewrite); otherwise the game's call stands, quirk included.
- **Removal still wins:** Remove Ashlands / Remove Deep North make `IsAshlands` / `IsDeepnorth` false everywhere, whatever the maps say (postfixes after the prefixes).
- The F7 Oceans tab shows one line per map (loaded, size, scale, or why not) and whether the painted biome map stands in. A map in the templates that an existing world never adopted is named in the log.

### The calm Deep North sea (opt-in, 0.11.2)

Better Continents 10's "Deep North Water" (`DeepNorthWaveFadePrefix`), **off for every world, new ones too**, unless its `oceans_worldgen.json` says `"DeepNorthCalmSea": true`.

- How a world gets it: a NEW world takes `DeepNorthCalmSeaFollowsMaps` from its (adopted) `oceans.json` at its first load (the tab's toggle at the main menu); a design-mode world: the toggle in F7 >
  Oceans > Polar (host or single player; it writes the file and sends it to every player as data, nothing is rebuilt); any world: edit `oceans_worldgen.json` before it loads.
- What it does: `WorldGenerator.DeepNorthWaveFade` (0 = full waves, 1 = calm; ships, swimmers and fish float on it) becomes `clamp01(cold)` where the world has a cold map; without one, 1 on painted DeepNorth
  and 0 on any other painted biome (a world made by 0.11.2 or later); where the map has no opinion, the game's own fade. The patch (`Core/CalmSea.cs`, Harmony id `com.wubarrk.betterworlds.oceans.calmsea`)
  exists only while such a world is loaded; any other world runs the game's method untouched.
- **CAVEAT:** the water shader draws the waves on the GPU by the game's own circle, and a mod cannot move that. Where the cold map and the circle disagree, boats and fish float on a calm sea under big drawn
  waves (or bob on waves under a calm drawn sea). The log says it at load (`[Better Oceans & Polar Seas] World '<name>': Deep North calm sea: follows the cold map (DeepNorthCalmSea on). CAVEAT: ...`), and the F7 Oceans
  tab's map lines show `Deep North calm sea: ...` with the caveat either way.
- Better Continents worlds use Better Continents' own setting. The project import and the BC upgrade do not carry Better Continents' `Deep North Water` (on by default there): opting in is a decision.

## Ashlands water, hypothermia, floes

**Ashlands water tint.** The vanilla water shader blends the normal colours with the Ashlands colours using a GPU mask, so the module only
equalises the two colour sets per renderer when the tint is off (`AshlandsWaterEnabled` false or Ashlands removed). Applied as water streams
in; skipped on headless servers. The damage toggles are separate: `BoilingDamageSwimmers` false skips the vanilla heat build-up for every
character, `BoilingDamageShips` false skips the hull damage (and switches the steam effects off).

**Ashlands water colour in a scaled world.** The game's water shader draws the red Ashlands sea from vanilla's own ring (12000 m from (0, 4000)) and nothing feeds it the world's ring, so in a world with `Layout` `"scaled"` and a radius over 10000 m
the red would sit where the game's ring is (about 8 km south of the centre, whatever the size) and be plain where the real Ashlands are. The heat damage, the ash weather and the terrain were never wrong; only the colour is. BetterOceans (a port
of Better Continents' `AshlandsWater.cs`, `Core/AshlandsTintLogic.cs`, `Core/AshlandsWaterEngine.cs` and the single `WaterVolume.Start` postfix in `Patches/WaterVolumePatch.cs`) therefore compares, for each zone water surface (when it starts and when
the size, the layout or the tint option changes) and for the far water plane (worked out again every 128 m of camera movement), the world's hot sea (`WorldGenerator.GetAshlandsOceanGradient` above 0, which follows the scaled ring) with the game's ring at sample
points (9 x 9 per zone surface, 80 around the camera for the far sea). Where they agree the game's colours and edge stay; where they differ the renderer gets one blend of the normal and the Ashlands colours by the share of its sea that is hot, so the hot-sea edge is
drawn in steps of a zone (64 m), softened by that share. Since 0.11.2 the same comparison also runs on a world of any size whose hot sea something else moves off the game's ring: a `heatmap.png`, or Expand World
Data's own Ashlands (its `GetAshlandsOceanGradient`), as Better Continents 10 compares on every world it shapes. Painted Ashlands on the biome map do not move the hot sea (the gradient stays the game's ring there,
as in BC10), so they leave the colours alone. Not touched: a vanilla-size world whose hot sea is the game's ring (no heat map, no Expand World Data) and a world with the `"vanilla"` layout and neither (the game's own colours, nothing is written), Better Continents legacy worlds (BC10 colours its own water) and headless servers.
With the tint option off (`AshlandsWaterEnabled` false) or the Ashlands removed, both colour sets are the normal ones everywhere, in any size. The Deep North's calm sea stays on the game's own circle, as in Better Continents. Not yet tested in game
(the decision logic was checked offline at 10, 32 and 100 km, with and without removal, and the `WaterVolume.Start` patch was applied with real Harmony).

**Hypothermia.** While the local player swims in the Deep North (`IsDeepnorth` as patched: the cold map, the painted biome map, or the vanilla ring), the module raises vanilla's "is freezing" flag. Vanilla then
applies its own Freezing status effect, so frost resistance, fires and shelter apply. Needs `DeepNorthPolarEnabled` and
`DeepNorthHypothermiaEnabled`. Local player only, nothing networked.

**Ice floes.** Pure function of (world seed, ZNet time); every client computes the same floes with no networking.

| Property | Value |
|---|---|
| Representation | flat 12-segment disc renderers: no collider, no rigidbody, no ZDO |
| Cells | 160 m, radius 2 cells around the player, 3 floes per cell, radius 4 to 12 m |
| Built when | player within about 460 m of the Deep North ring, game Y at most 40, Deep North not removed; with a cold map or the painted fallback: cells where `IsDeepnorth` (9 samples) is true near the player |
| Placement | deep water only (start height below 22 m); hidden over height 24 m or outside the Deep North (the ring; `IsDeepnorth` as patched when a cold map or the painted biome map drives it) |
| Active cap | 24 at `DeepNorthIceDensity` 1.0 |
| Drift | procedural current at the cell centre at time 0, times 0.8 to 1.3, times `DeepNorthIceDriftSpeed` |
| Hull hit | only the owner of the ship the local player is aboard: within `floe radius * scale + 3.5 m`, relative horizontal speed above 1.8 m/s |
| Damage | `(impact - 1.2) * 14 * DeepNorthIceDamageMultiplier` blunt, one hit per 1.5 s, plus a shove of at most 0.6 m/s; text `ICE IMPACT! N` |

Floes never move other players or objects. Not yet tested in game.

## weather.json

Class `WeatherConfig`. Out-of-range values are clamped, NaN falls back to the default, lists are capped, strings cut, unusable entries dropped;
one summary line is logged: `[BetterWeather] weather.json: N value(s) clamped into their allowed range, M entry/entries dropped (empty or invalid).`

| Key | Type / unit | Default | Clamp | Meaning |
|---|---|---|---|---|
| `DynamicSquallsEnabled` | bool | true | | Storm cells on or off |
| `SquallSpeed` | float, m/s | 15 | 0 to 60 | Speed of procedural cells |
| `StormFrequency` | float | 0.35 | 0 to 1 | Procedural cell count `1 + round(3 * f)`, 1 to 4, times `LayoutRatio^2` (at most 240) in a larger scaled layout |
| `StormCellRadius` | float, metres | 2500 | 300 to 6000 | Procedural cell radius (each cell x 0.8 to 1.2). The Studio's weather radar used 1600 before and silently shrank procedural storms; its default is 2500 now |
| `GlobalWindMultiplier` | float | 1 | 0.1 to 3 | Scales every wind strength before the game's own clamp to 0.05..1 |
| `ForcedWindAngle` | float, degrees | -1 | below 0 or non-finite becomes -1; else 0 to 360 | -1 natural; 0 = +Z (north), 90 = +X (east); direction the wind blows toward |
| `ForcedWindIntensity` | float | -1 | below 0 becomes -1; else 0 to 1 | -1 natural. Forcing needs BOTH angle and intensity at least 0 |
| `ForcedWeatherName` | string | "" | trimmed, 64 characters | Environment forced for the local player everywhere |
| `DeepNorthWeatherMapSync` | bool | true | | **Reserved, no effect** |
| `BiomeSkies` | bool | true | | A storm cell, gale or blizzard wears the sky of the biome under it (below). Off: ThunderStorm, Rain and SnowStorm everywhere |
| `CellSurge` | bool | true | | A storm cell counts as a storm for the sea (BetterOceans' `StormSurgeMultiplier` decides how much) |
| `StormEvents` | object | see below | | Devastating Storms (ported from Ragnarok's Wrath) |
| `Seasons` | object | see below | | The season value |
| `Squalls` | list | empty | max 32 | Authored cells; if non-empty they replace the procedural cells entirely |
| `WeatherPatterns` | list | empty | max 32 | Authored tracks; patterns with fewer than 2 valid points are dropped |

`Squalls` entry:

| Key | Type / unit | Default | Clamp | Meaning |
|---|---|---|---|---|
| `id` | string | "" | 64 characters | Identifier |
| `name` | string | "" | 128 characters | Label ("Squall" if empty) |
| `x`, `z` | float, metres | 0 | +-30000, or +-the world's total radius when that is larger | Position at ZNet time 0 |
| `vx`, `vz` | float, m/s | 0 | +-60 | Velocity in world axes |
| `radius` | float, metres | 1500 | 300 to 6000 | Cell radius |
| `type` | string | `storm` | 64 characters | `storm`, `gale` or `blizzard`; anything else is storm |

`WeatherPatterns` entry: `id` (64), `name` (128), `type` (an environment name, 64), `speed` (float m/s, default 18, 0 to 60), `width` (float
metres, corridor half-width, default 1100, 100 to 6000), `points` (list of `{x, z}`, +-30000 or +-the total radius when larger, max 256, non-finite dropped, at least 2 needed;
direction is first to last).

### Devastating Storms (`StormEvents`) and Ragnarok's Wrath

Ported from Ragnarok's Wrath 0.29.0 (Raven Iron: NomadicWar and Wubarrk), used with permission. Moving storm cells, weather tracks, forced weather and wind are BetterWorlds' own and
have nothing to do with Ragnarok's Wrath (which has no fronts and no pressure model). A **Devastating Storm** is a real vanilla random event: the banner, timer, music and network replication are
the game's. It is registered under Ragnarok's Wrath's own event names `ragnarokswrath_devastating_storm` and `ragnarokswrath_devastating_storm_dry`, so a world moves between the two mods and the
ocean's storm surge sees either.

* **Who runs it.** The host, dedicated server or single player starts a storm on a **real-time** schedule (the clock runs only while a player is online), at a random player who is more than
  `AvoidBaseMeters` from anything player-built. It lasts `DurationSeconds` **game** seconds and ends on schedule whether or not anyone is near. It waits while another event holds vanilla's single
  event slot and while every player is at their base. **Every player needs BetterWorlds to see a storm** (a client without it has no event of that name).
* **With Ragnarok's Wrath installed** BetterWorlds registers and schedules nothing and logs one line; Ragnarok's Wrath keeps the storms (switch its `StormsForceWeather` on for a visible sky).
* Announcements (when `Announce`): the banner `A devastating storm rages` is vanilla's; BetterWorlds adds the world-wide text `A devastating storm gathers.` and `The storm passes.`
* `StormEvents` keys (the names after the arrow are Ragnarok's Wrath settings; BetterWorlds does not read its `.cfg`):

| Key | Default | Range | RW setting |
|---|---|---|---|
| `Mode` | `auto` | `auto` (run unless Ragnarok's Wrath is installed) or `off` | |
| `MinIntervalSeconds` | 3600 | 60 to 86400 | StormMinIntervalSeconds |
| `MaxIntervalSeconds` | 10800 | 120 to 172800 | StormMaxIntervalSeconds |
| `DurationSeconds` | 300 | 30 to 3600 | StormDurationSeconds |
| `RangeMeters` | 96 | 32 to 1024 | StormRangeMeters |
| `AvoidBaseMeters` | 30 | 0 to 64 (0 = anywhere) | StormAvoidBaseMeters |
| `ForceWeather` | false | | StormsForceWeather |
| `WetEnvironment` | `ThunderStorm` | an environment name | StormForcedEnvironment |
| `DryEnvironment` | `Eikthyr` (dark and thundery, no rain) | an environment name | StormDryEnvironment |
| `DryChance` | 0.5 | 0 to 1 | StormDryChance |
| `Announce` | true | | |

* **Timing: a storm starts about 4 minutes after the MINIMUM gap, not spread over 1 to 3 hours.** The scheduler ticks every 5 real seconds; on each tick it rolls against a chance that climbs
  in a straight line from 0 at `MinIntervalSeconds` to 1 at `MaxIntervalSeconds`. Just after the minimum that chance is tiny but the rolls are frequent, so with the defaults the mean wait after
  the minimum is about 4 minutes (roughly `1.25 x sqrt(5 x (Max - Min))` seconds). `MaxIntervalSeconds` is only the guarantee. To space storms out, raise `MinIntervalSeconds`.
* Not ported from Ragnarok's Wrath: storm lightning, the plague / war / burden multipliers, the Stormrider title, wind reading.
* The F7 Weather tab section `4. Devastating Storms` shows `Status: <owner and state>` and a host-only **Start a storm here now** button (`A storm gathers.`, or `Ragnarok's Wrath is installed and owns the storms.`).

### Seasons (`Seasons`)

A season is a **value other parts read** (BetterOceans turns and strengthens the currents with it). It has no gameplay multipliers and no network message. Read chain, the first provider that is
present decides: **Seasonality** (global keys `season_spring` ... `season_winter`), **Seasons by shudnal**, **Ragnarok's Wrath** (its own clock, only when its `EnableSeason` is on), else BetterWorlds
counts world days itself, `(day / LengthDays) % 4` from the replicated net time, the same on every machine. An installed provider that has no value yet **holds the last value** (no fall-through).

* `Mode` `auto` (default; read an installed season mod, else count days), `own` (always count here), `off` (no season: always Spring). `LengthDays` 7 (1 to 120). `Announce` true (own count only; the
  lines are Ragnarok's Wrath's: `The thaw comes. The land stirs.`, `The long days settle over the land.`, `The light shortens. The land turns.`, `Winter takes hold.`).
* The source is logged and shown in the F7 tab: `[BetterWeather] Season: Winter (source: Seasonality).` With Ragnarok's Wrath installed there is never a second clock unless `Mode` is `own`
  (the log warns: `Seasons.Mode is "own" while Ragnarok's Wrath is installed ... there are two season clocks`).

### Biome skies and FireFront

* `BiomeSkies` (default true): a storm cell is a thunderstorm over Meadows, Black Forest, Plains, Swamp and the sea, a snow storm over Mountains, `Ashlands_storm` over the Ashlands,
  `Mistlands_thunder` over the Mistlands and `Twilight_SnowStorm` over the Deep North. A gale is `Rain` / `SwampRain` / `Snow` / `Mistlands_rain` / `Ashlands_ashrain` / `Twilight_Snow`. A blizzard is
  `SnowStorm` (`Ashlands_storm`, `Twilight_SnowStorm` in those biomes).
* **FireFront**: with FireFront installed, its fires are put out by BetterWorlds' rain too (storm cells, weather tracks, forced weather), through one postfix on
  `FireFront.Utils.ValheimBridge.IsRainingAt` that adds rain and never removes it. One log line says whether it applied.

### `WeatherApi` (read only, `BetterWorlds.Weather.WeatherApi`)

Usable on a dedicated server; plain parameter types so another mod can bind it by reflection. `ApiVersion` 1.

* Season: `SeasonIndex` (0 Spring, 1 Summer, 2 Fall, 3 Winter), `SeasonName`, `SeasonSource` (`Seasonality`, `shudnal`, `RagnaroksWrath`, `BetterWorlds` or `none`), `SeasonReady`.
* `StatusLine`: `Weather: storms by BetterWorlds, season Spring (Seasonality)`; never throws. `StormOwner`: `RagnaroksWrath`, `BetterWorlds` or `none`.
* `TryGetStorm(out x, out z, out range, out dry)`, `IsStormAt(x, z)`, `CellIntensityAt(x, z, t, out kind)`, `StormStrengthAt(x, z, t)`, `SurgeFactorAt(x, z, t, peak)`,
  `EnvironmentAt(x, z, t)`, `IsWetAt(x, z, t)`, `TryWindAt(x, z, t, out angleDeg, out intensity)` (wind BetterWorlds holds at a position; false = the game's natural wind).

Minimal valid file:

```json
{
  "DynamicSquallsEnabled": true,
  "ForcedWeatherName": "",
  "Squalls": [
    { "id": "s1", "name": "Western front", "x": -9000, "z": 2000, "vx": 12, "vz": 0, "radius": 1800, "type": "storm" }
  ],
  "WeatherPatterns": [
    { "id": "p1", "name": "Storm track", "type": "ThunderStorm", "speed": 20, "width": 900,
      "points": [ { "x": -9000, "z": 0 }, { "x": 0, "z": 400 }, { "x": 9000, "z": 0 } ] }
  ]
}
```

## Environment names

`ForcedWeatherName` and pattern `type` are resolved against the **running game's** environment list: any environment that exists, matched
case-insensitively, is accepted. Unknown names are ignored with a one-time warning:
`[BetterWeather] Unknown environment '<name>': it does not exist in this game version, so it is ignored.` Until the game's environment manager
is ready a lookup silently returns nothing and is retried.

Aliases (case-insensitive):

| Alias | Resolves to |
|---|---|
| `CinderRain` | `Ashlands_CinderRain` |
| `Ashlands_rain` | `Ashlands_ashrain` |
| `DeepNorth_clear` | `Twilight_Clear` |
| `DeepNorth_snow` | `Twilight_Snow` |
| `DeepNorth_snowstorm` | `Twilight_SnowStorm` |

Names the module's own list considers real: `Clear, Misty, DeepForest Mist, Heath clear, LightRain, Rain, ThunderStorm, SwampRain, Snow,
SnowStorm, Twilight_Clear, Twilight_Snow, Twilight_SnowStorm, Ashlands_ashrain, Ashlands_CinderRain, Ashlands_storm, Ashlands_misty,
Ashlands_meteorshower, Ashlands_SeaStorm, Mistlands_clear, Mistlands_rain, Mistlands_thunder`. A vanilla registry dump from an older game
build also lists `Ashlands_ashrain_clear`, boss environments (`Bonemass`, `Eikthyr`, `Fader`, `GDKing`, `GoblinKing`, `Moder`, `Queen`) and
zone environments (`Caves`, `Crypt`, `SunkenCrypt`, `InfectedMine`, `Darklands_dark`, `Ghosts`, `nofogts` and others); the 1.0.17 list is
unverified. Forcing a boss or crypt environment globally is accepted but is not what those are for. The F7 Studio presets are `Clear`, `Rain`,
`ThunderStorm`, `Misty`, `SnowStorm`, `Twilight_Clear`, `Ashlands_CinderRain`, `Twilight_SnowStorm`.

## Wind, squalls, patterns

**Natural wind** is `ForcedWindAngle = -1` and `ForcedWindIntensity = -1`. Vanilla wind runs untouched except that `GlobalWindMultiplier` scales it
and squall or pattern wind applies where they reach. Inside a storm cell (intensity above 0.15) the wind blows along the cell's heading with
strength `clamp01(0.6 + 0.4 * cellIntensity)` (gale: `0.75 + 0.4 * ...`); inside a pattern corridor (weight above 0.15) along the track with
`clamp01(0.3 + 0.7 * speed / 40) * (0.55 + 0.45 * weight)`. Cells win over patterns. Forced wind beats both. Mechanism: the module sets
vanilla's debug wind and releases it only if it set it; vanilla keeps the wind near the world edge (from `TotalRadius - 500 m`, `EnvMan.m_edgeOfWorldWidth`, outward: 10000 m in a vanilla world; the edge group
moves the game's three 10500 constants in `EnvMan.UpdateWind` to the world's total radius and keeps the subtraction, which BC10 removed) and on a ship with an active wind-follow
power ("forced / storm / pattern wind does not apply in those two situations"). A wind set by the console or another mod is left alone.

**Squall cells** are deterministic: no networking, no Unity RNG. Position at ZNet time `t` seconds is `wrap(p0 + v * t)` per axis, with
`p0 = (x, z)` the position at time 0 and `v = (vx, vz)`; the wrap period is `2 * (TotalRadius + radius) + 1000` metres (`TotalRadius = WorldRadius + EdgeSize`, 10500 in a vanilla world), so a cell leaving one edge
re-enters from the other. Heading is `v / |v|` (a cell with speed at or below 0.001 keeps heading +X). Intensity at a point is
`0.5 * (1 + cos(pi * distance / radius)) * strength` inside the radius (strength 0.85 authored, 0.8 procedural); the strongest cell wins.
Procedural cells: start point uniform in a disc of `8000 m * LayoutRatio` and heading from a generator seeded by the world seed. In a larger `"scaled"` layout there are
proportionally more of them: the count is `1 + round(3 * StormFrequency)` (1 to 4) times `LayoutRatio^2`, at most 240, so the share of the world under a storm stays close to vanilla's (a
40000 m world with the default frequency has 32 cells). Cell radius and speed stay as configured, in absolute metres.

| Type | Environment while intensity is above 0.55 |
|---|---|
| `storm` | `ThunderStorm` |
| `blizzard` | `SnowStorm` |
| `gale` | `Rain` (stronger base wind) |

The environment engages in about the inner 40 percent of the radius, wind in about the inner 73 percent (authored cells).

**Weather patterns** are static corridors: weight `smoothstep(1 - distance / width)` from the nearest point of the polyline; the pattern's `type`
is forced where weight is above 0.35 (about the inner 60 percent of the width). Patterns do not move.

**Priority of what the module asks for:** `ForcedWeatherName`, then pattern, then storm cell, then nothing (vanilla decides).

**Interaction with vanilla.** The module never touches `EnvMan.m_forceEnv`. It adds its choice in the game's override hook only when vanilla has
no override. Vanilla's own overrides therefore win: debug environment, intro, random-event environments, alt-biome forced environments,
persistent events and `EnvZone` (boss arenas, caves, crypts, which also set a forced environment that vanilla applies afterwards). The result is
per client, cached and re-evaluated every 0.25 s from the local player's position; every client reaches the same answer.

**Defaults are active.** With no `weather.json`, `DynamicSquallsEnabled` is true and 2 procedural thunderstorm cells move over a vanilla-sized world at
15 m/s (more in a larger scaled layout, see above). Set `DynamicSquallsEnabled` to false for none.

**Trigger button.** The Weather tab's `Trigger a local storm over me (this client only, 3 min)` creates a decaying local cell (radius 2500 m,
heading +X); other players do not see it.

## The tabs

**Oceans** (section headings): `1. Undertow Ocean Currents & Tides` (toggle `Enable Ocean Currents & Drift`; sliders Max Water Speed 0.2 to 3.0
m/s, Tide Period 5 to 60 min, Coastal Steering 0 to 1.5, Ship Coupling 0.1 to 1.5, Swimmer Drift 0 to 1; arrows toggle; the authored stream
list, read-only), `2. Polar Biome Exclusions (world-creation setting)`, `3. Ashlands Boiling Seas`, `4. Deep North Polar Ocean & Pack Ice`.
Edits apply at once and are saved about 1 s later.

**Weather** (section headings): `1. Atmospheric Climate & Environment` (current environment, 8 presets, `Reset to Natural Biome Weather`),
`2. Wind Velocity & Vectors` (force toggle, heading 0 to 360, speed 5 to 100 percent, global multiplier 0.1 to 3), `3. Dynamic Squalls` (toggle,
sliders only when no authored squalls: Squall Speed 5 to 40 m/s, Front Radius 1000 to 5000 m, Storm Frequency 0 to 1), `4. Devastating Storms` (mode, intervals, duration, range, base distance,
dry chance, skies, **Start a storm here now (host only)**) and `5. Seasons` (mode, length, announce, the source in use). Authored squalls and
patterns cannot be edited in the F7 Studio; write the JSON or use the Studio's weather radar page and export `weather.json`.

The F7 Studio overlay draws the wind arrow, the storm cells at their current positions and nearby pattern tracks.

## Gotchas

| Symptom or message | Cause | Fix |
|---|---|---|
| `oceans.json could not be parsed (<error>); keeping the previous settings.` (same for `weather.json`) | Malformed JSON | Fix the JSON; the old config stays active |
| Polar toggles do nothing for an old world | Decided at creation | Design mode, or edit `oceans_worldgen.json` before the next load |
| New world has unexpected poles | Global `oceans_worldgen.json` adopted | Delete the global copy |
| Forced weather missing in an arena, cave, crypt or event | Vanilla override wins | By design |
| Forced wind does nothing at the world edge or on a wind-controlled ship | Vanilla keeps those | By design |
| Thunderstorms roam a default world | Procedural cells on by default | `DynamicSquallsEnabled` false |
| Authored cell is not at its `x`, `z` | Those are time-0 positions; the cell moved since | Use the overlay circle, or back-compute `p0 = p - v * t` |
| Ships do not drift | Needs a player aboard, owner's machine, game Y at most 32 | Test with a crewed ship you own |
| Stream has no effect | Fewer than 2 points, or `speed <= 0` | Fix the entry |
| Stream points moved or vanished after load | Clamped to +-102000 or beyond the 512-point cap | Check the summary log line |
| No Devastating Storm ever starts | `StormEvents.Mode` is `off`, Ragnarok's Wrath owns them, nobody is online, every player is at a base, or another event holds the slot | Read F7 > Weather > `4. Devastating Storms` Status |
| A player sees no storm banner or sky | That client lacks BetterWorlds (no event of that name) | Install it on the client |
| First storm comes minutes after `MinIntervalSeconds`, not hours later | The roll is per 5 s tick; `MaxIntervalSeconds` is the guarantee only | Raise `MinIntervalSeconds` |
| The season stays Spring | `Seasons.Mode` is `off`, or a provider is installed but gave no value yet | `WeatherApi.SeasonSource` / the log line `Season: ...` |
| Currents ignore the season | `WeatherCurrentsEnabled` false, or BetterWeather is missing | Oceans tab `Weather link:` line |

## Playbooks

### Author an ocean current

Goal: add a gulf stream that carries crewed ships and swimmers in one world.

1. Locate the file: the world folder `BepInEx/config/BetterWorlds/worlds/<name>_<uid>/oceans.json` (the log line
   `[WorldLifecycle] Config loaded for '<world>' (... key=<name>_<uid> ...)` names the folder), or the global template for new worlds.
2. Add `CurrentStreams` as in the minimal example. Choose points over open water, x east and z north, flow first to last point.
3. The running world reloads the file (`oceans.json changed on disk; reloading.`); on a server it is pushed to clients.
4. Verify: F7 > **Oceans** lists `Authored streams: 1` and `    Northern Gulf Stream: 12.0 kt, 950 m wide, 3 points`; with the arrows toggle on,
   aqua lines trace the polyline. Expected strength on the centre line is `speed / 8 * MaxCurrentSpeed` (12 and 1.25 give 1.875 m/s on top of the
   procedural flow, capped at 4.5 m/s total).
5. Pitfalls: a stream needs 2 or more points and `speed > 0`; only crewed, owned ships drift; there is no land check, so a stream over land just
   does nothing; editing sliders rewrites the whole file but keeps the streams.

### Remove the poles from a new world

1. At the main menu open F7 > **Oceans**, tick the two removal toggles in section 2 (this edits the global `oceans.json`), or write
   `"RemoveAshlands": true` / `"RemoveDeepNorth": true` into the global `oceans.json`.
2. Create the world. After first load check the world folder for `oceans_worldgen.json` with the flags set, and the log for `Polar removal (...)`.
3. Verify: the pole edges are open sea with no boiling water or ash weather. To change it later use design mode (live) or edit
   `oceans_worldgen.json` before the next load.

### Tune Devastating Storms

1. Edit the world's `weather.json` (or the global template for new worlds): `"StormEvents": { "Mode": "auto", "MinIntervalSeconds": 7200, "MaxIntervalSeconds": 14400, "DurationSeconds": 300, "ForceWeather": true }`.
   Set `Seasons.Mode` to `own` only if no season mod is installed and you want a 7-day count.
2. The file reloads live. Check F7 > Weather > `4. Devastating Storms` Status, and press **Start a storm here now** (host only) to test.
3. Remember: every player needs BetterWorlds to see it, with Ragnarok's Wrath installed BetterWorlds stays out, and the first storm after a quiet period arrives a few minutes after the minimum gap.
Not yet tested in game.

### Set up a storm track

1. Edit the world's `weather.json` (or the global template for new worlds) as in the minimal example; authored `Squalls` replace the default
   procedural cells.
2. The file reloads on its own. Verify: F7 > **Weather** reads `Authored squalls: 1 (...)`; inside about 60 percent of the track width
   `Current Active Environment: ThunderStorm` appears and the wind follows the track direction.
3. Pitfalls: `type` must be a real environment or the pattern is ignored with a warning; `ForcedWeatherName` beats everything; arenas, caves and
   events override all of it; a track needs 2 or more points.
