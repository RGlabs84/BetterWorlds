# Water: lakes at any height, rivers, streams and waterfalls (BetterLakes)

Open this file for `lakes.json`, `rivers.json`, the `bw_water` console command, the river builder and lake designer pages, and any "my boat sinks in the lake",
"the river is not there" or "trees stand in the water" report. The module is BetterLakes (`BetterWorlds.Lakes.dll`, GUID `com.wubarrk.betterworlds.lakes`).
Lake water and stream water are ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission. The licence of the ported files is LGPL-2.1.

> **Test status (0.12.0):** `CarveBasin` worldgen closed alpine basins (`LakeBasinSet`, Harmony Priority 325), fixed elevated tarn lighting/water shading, clean beds, and 38 m animated waterfalls with plunge pools and mist are **verified in Valheim 1.0.32** (`29/29` client autotest PASS, `touchedEdge=false`). Trench drainage and dedicated-server multi-client water sync remain offline-verified only (843 lake checks, 139 river checks, 60/60 conformance files).

## The four layers

1. **Lake bodies** (`lakes.json`, runtime file): real vanilla water at any height. Boats float, players swim, the minimap shows it.
2. **Rivers** (`rivers.json`, worldgen file, `kind: "river"`): a channel **carved into the terrain** below sea level (30 m). The water is the sea's own tile,
   so ships sail it. Vanilla's own rivers work the same way.
3. **Streams** (`rivers.json`, `kind: "stream"`): a groove above sea level with real stepped water and **waterfalls** where the bed drops steeply.
   Built on each player's machine in chunks near the player.
4. **Clearing and drainage**: no trees, rocks, bushes or pickables on lake beds and in stream grooves; lakes drain through a trench a player digs.

If the Tarn mod (`com.raveniron.tarn`) is installed, BetterWorlds builds **no lake or stream water and clears no beds**. Rivers still carve.
A Better Continents v11/v12 legacy world (the legacy fallback) carves no river.

## lakes.json

Heights are absolute game Y (sea level = 30). Keys are read case-insensitively; write each once. A file without the newer keys behaves as before.
`Center` and `OutletPos` are `{ "x", "y", "z" }`. Up to **1024 lakes**. A malformed file is rejected and the last good one kept.

Global keys:

- `FastMergeEnabled` true: the fast lake-point merge at world generation (same lakes as the game to the last bit; a flat grid instead of the game's
  quadratic loop). Log `[BetterLakes] Fast lake merge: <n> lake points -> <m> lakes in <ms> ms (...)`. Off for Better Continents worlds.
- `ElevatedLakesEnabled` true (lake bodies on or off), `RiversAndWaterfallsEnabled` true (streams and falls), `LakeDrainageEnabled` true.
- `DrainageTimeScale` 1.0 (0.1 to 20), `RefillPerHour` 0.5 (0 to 20 metres an hour).
- `LakeBodies` `"basin"` (default) or `"disc"`. `basin` is Tarn's water filling the real basin of the ground. `disc` is the old flat round mesh; it is also the
  automatic fallback when the zone's water template is missing.
- `DepthScale` 0.5 (0 to 3): how deep the water shader thinks the water is, as a share of the real depth. Lower is calmer and greener, higher bluer and
  rougher. Console `bw_water depth [scale]` changes it live. A `DepthScale` change only **reshades** the built water; it does not rebuild it.
- `LakeBedClearing` true and `LakeBedShore` 2 (0 to 10 m): keep trees, rocks, bushes and pickables off a lake bed and 2 m past the water (zones generated
  after the lake exists). Grass under the water is painted as dirt.
- `AutoStreams` **false** (opt-in), `AutoStreamWidth` 4 (1 to 30), `AutoStreamDepth` 0.6 (0.2 to 3), `AutoStreamMaxLength` 3000 (50 to 10000 m): Tarn's automatic
  stream from the outlet of every lake that has `HasRiverOutlet` and no authored outlet. It starts straight **away from the water** (not along the rim),
  never steps back into its own lake, and keeps a straight line over a flat crest or a small dip (up to 1.5 m for 8 steps). Two machines can pick a different
  step on a tie, so treat it as a preview and use `bw_water bake` to make it permanent.

Per lake (`Lakes[]`):

- `Id` (8 random hex; at most 120 characters; what `source` and `mouth` in `rivers.json` point at), `Name` (`New Alpine Lake`).
- `Center` (outside the world's total radius it is moved onto the edge), `WaterLevel` 50 (30 to 600, the **full** level), `Radius` 60 (5 to 2000 m),
  `BedDepth` 12 (1 to 60), `CurrentLevel` (the drained level, written by the game; missing or <= 1 means full).
- `HasRiverOutlet` true, `HasWaterfall` true, `CarveBasin` false (**new in 0.12.0**: when `true`, `LakeBasinSet` carves a sealed organic rock bowl with a `+3.2 m` natural rim at worldgen Harmony Priority **325** — right after `BetterMountains` 400 and right before `RiverCarve` 320, so an outlet stream cleanly breaches the lip while keeping the tarn 100% closed with `touchedEdge=false`; exposed in BetterLakes Studio as *Carve closed natural basin at worldgen* and mirrored in `tools/world_backdrop.js`), `OutletPos`, `OutletPoints[]` (at most 256), `Excavated` false (runtime state: the game sets it when an admin digs the bowl, so the Studio never writes `true`, and a new world clears it, with its `Cut`, when the lakes arrive).
- `Box` `{ "MinX", "MinZ", "MaxX", "MaxZ" }` (optional): the area the water may fill. Each side 16 to 6000 m and it must contain `Center` (an unusable Box is
  dropped with a log line). Default: the centre +- (1.35 x radius + 16 m). Use it for an irregular basin imported from a map.
- `Cut` `{ "X", "Z", "Floor", "Width" }`: **written by the game** when a trench lets the lake drain. Never author it. Ignored while the lake is full.

```json
{ "Lakes": [ { "Id": "twin-tarn", "Name": "Twin Tarn", "Center": { "x": 4520.0, "y": 125.0, "z": 3040.0 },
               "WaterLevel": 125.0, "Radius": 140.0, "BedDepth": 14.0, "HasRiverOutlet": true, "HasWaterfall": true,
               "Box": { "MinX": 4300.0, "MinZ": 2830.0, "MaxX": 4760.0, "MaxZ": 3260.0 } } ] }
```

Rules that bite:

- **The shape is the BASIN the ground makes**: a flood of the generator's heights at 4 m cells (2 m for lakes under 40 m radius), never above `WaterLevel`.
  A natural basin shows even when nobody has excavated. A lake with no bowl and no natural basin shows nothing; the F7 Lakes tab says
  "no basin here yet". Fix it with **Fit to the natural basin**, **Excavate bowl & rim**, or `LakeBodies = "disc"`.
- `WaterLevel` above the natural spill is a configuration error, reported at load. `bw_water here` sets the level 0.3 m under the spill.
- A lake at **30.2 m or lower is the sea**: no body is built. Make that basin in the heightmap instead.
- A live reload of `lakes.json` does not respawn everything: a level change moves the water, a move or resize rebuilds only that lake.
- **Excavation** ("Excavate bowl & rim", F7 Lakes tab) still digs a cosine bowl: below `WL - 0.2` for `dist < R`, a shelf out to 1.35 R, and bed vertices
  painted so grass does not regrow. It writes into the loaded zones' terrain data. In design mode a moved or resized dug lake restores the old bowl first.
  The flood uses the bowl's formula, not the dug ground, so every machine gets the same shape.

### Drain and cut
- Only a trench a player digs counts. A naturally low rim does not drain. Each player's game measures the rim of lakes within 150 m every 2 s on the **real**
  ground; the **server** (or the host) decides and broadcasts, so it works on a dedicated server.
- Discharge `Q = 1.7 x width x head^1.5` m3/s, head = level above the cut's floor; the level falls by `Q` over the lake area, times `DrainageTimeScale`.
  Below the floor it refills at `RefillPerHour`, never above the full level. `CurrentLevel` and `Cut` are saved to `lakes.json` within 30 s of a change.
- Routed RPCs `com.wubarrk.betterworlds.lakes.drain` (player to server; the sender must be within 300 m) and `...lakes.level` (server to all). A client without
  BetterWorlds ignores them.
- Console: `bw_water drain [n]` (state of the n nearest lakes) and `bw_water drain reset <lake|all>` (back to the full level, cut forgotten; host or admin).

## rivers.json (format v1)

A **worldgen file**: synced to clients, frozen with the world, editable in design mode, and a canonical template that only a **new** world adopts (an
existing world gets it only by putting the file in its folder by hand, and then it needs design mode). The Live Bridge and the admin upload accept it.
A river edit is described by corridor rectangles (96 m pieces), so a long river is a normal edit and not a "global" one. Rivers have **no console command**;
edit them in the Studio, the F7 Rivers tab or the file.

```json
{
  "Version": 1,
  "Settings": { "RiverDepth": 3.0, "StreamDepth": 0.6, "FallSlope": 1.0, "ClearBeds": true, "BedShore": 2.0 },
  "Rivers": [
    { "id": "serpent", "name": "Serpent River", "kind": "river", "source": null, "mouth": "sea",
      "points": [ { "x": 4200.0, "z": 2650.0, "width": 14.0 }, { "x": 3920.0, "z": 2455.0, "width": 30.0, "bedY": 26.5 } ] },
    { "id": "glacier-brook", "kind": "stream", "source": "lake:twin-tarn", "mouth": "river:serpent",
      "points": [ { "x": 4520.0, "z": 3010.0, "width": 4.0, "bedY": 124.4 }, { "x": 4490.0, "z": 2970.0, "bedY": 121.0 } ] }
  ]
}
```

Limits: **512 rivers, 2048 points each, 60,000 points in all** (later rivers are dropped and the log says how many). Keys are case-insensitive on read.

`Settings` (all optional; values are clamped):

- `RiverDepth` 3 (1 to 10): default depth below the sea; a river point with no `bedY` gets 30 - depth.
- `RiverWidth` 24 (8 to 200), `StreamWidth` 4 (1 to 30): width of a point that gives none.
- `RiverBankRun` 2.5, `StreamBankRun` 2 (1 to 8): metres of bank per metre of cut.
- `StreamDepth` 0.6 (0.2 to 3): water depth above the stream bed. `FallSlope` 1 (0.3 to 5): bed drop per metre of path above which a stretch is a fall.
- `MaxCut` 12 (0 to 60): a river through ground higher than the sea by this is warned about, not refused.
- `ClearBeds` true, `BedShore` 2 (0 to 10 m): clearing past the water. `MapRivers` true: draw them on the minimap.

A river object:

- `id` (required; 1 to 40 characters of `A-Z a-z 0-9 . _ -`; unique, case-sensitive), `name` (at most 120), `kind` (`"river"` or `"stream"`, required),
  `enabled` (true), `source` (`"lake:<Lakes[].Id>"` or null), `mouth` (`"sea"`, `"river:<id>"`, `"lake:<id>"` or null), `depth` (river 1 to 10, stream 0.2 to 3),
  `clear` (m of clearing past the water; a stream defaults to `BedShore`, a river to 0), `points` (2 to 2048, **from source to mouth**).
- A point is `{ "x", "z", "width"?, "bedY"? }` or the compact array `[x, z, width, bedY]`. `x`, `z` must be inside the world's total radius (a point outside is
  dropped). `width` is the full water width at the surface, interpolated between points. **`bedY` is ABSOLUTE game Y** (sea = 30); the Studio shows
  sea-relative and adds 30 on export. River `bedY` is clamped to 20 to 29; stream `bedY` 1 to 600. Streams never run uphill (a higher `bedY` is made level).
- **A stream needs `bedY` on its points** for the groove and the water. Without it the stream is drawn on the ground Tarn-style, with no groove, no carve and
  no clearing (the log names it once).
- **The game does not smooth.** The carve is piecewise linear between points. Put a point about every 8 to 16 m on a bend (about one per `width`), or run
  `river_cli.py smooth`.
- A river that has to climb into the hills is a river for its lower reach and a stream for its upper reach: two entries linked by `mouth: "river:<id>"`.

What the carve does: along the polyline the ground is lowered to at most `bedY` over the middle 60% of the half width and meets the water 0.25 m under the
surface at the half width; banks slope up to the original ground; it **never raises ground**; it is a pure function, identical on every machine. A channel
already in the heightmap is left alone. A stream's water surface is `bedY` + the stream depth.

Waterfalls: a stretch of a stream whose bed drops more than `FallSlope` per metre of path (or a lake outlet with `HasWaterfall`). A foam sheet scrolls at
`FlowSpeed`, a plunge pool and mist sit at the foot of a run of 3 m or more, and a sound plays. Falling water is not swimmable and does not hurt. A river has
no falls. `HasWaterfall = false` on the source lake keeps the stream's water pieces and leaves its steep stretches dry rock.

Validation (same codes in the game's load log, `river_cli.py validate` and the Studio page):

- Errors (the river is dropped): `bad-file`, `no-id`, `bad-id`, `dup-id`, `bad-kind`, `few-points`, `bad-coordinate`, `too-many-points`.
- Warnings (the river is kept): `version`, `dup-key`, `setting-clamped`, `bad-setting`, `limit-rivers`, `limit-points`, `depth-clamped`, `clear-clamped`, `bad-number`,
  `outside-world`, `points-merged` (two points under 2 m apart), `width-clamped`, `bed-clamped`, `bed-level`, `no-bed`, `bad-link`, `unknown-link`, `sharp-turn`,
  `mouth-far`, `source-far`, `bed-above-ground`, `max-cut`, `overhang`, `mouth-not-sea`, `limit-index`.
- Two small differences from the Python/JS tools: `sharp-turn` is reported once per river in the game; point indices in the game count the normalised list.

## Config (BepInEx, `com.wubarrk.betterworlds.lakes.cfg`, per player, not synced)
- `[Water]` `BuildRange` 400 (150 to 2000 m; chunks drop 150 m beyond), `BuildBudgetMs` 2 (0.5 to 20), `LakeVolume` 0.35 (0 to 1).
- `[Falls]` `FallOpacity` 0.8, `FlowSpeed` 2.5 (0 to 20), `Mist` 1 (0 to 5), `Volume` 0.6, `FallLift` 0.35 (0 to 3).
Anything that changes what exists is in the two files and is synced; these only change the look.

## Console: `bw_water`
```
bw_water here [radius=120] [margin=0.3] - make a lake of the hollow you stand in, up to just under its spill point
bw_water at <x> <z> [radius] [margin] - the same at a point
bw_water list [n] - the n nearest lakes (default 10) and whether they are built
bw_water remove <id> - delete a lake
bw_water depth [scale] - how deep lakes look (colour, foam, waves); live
bw_water streams - the streams and falls that are planned and built
bw_water clearbeds <lake|stream|all> [confirm] - count (then remove) trees, rocks and bushes already standing on lake beds and in stream corridors
bw_water drain [n] | drain reset <lake|all> - the drain: levels, cuts and flow
bw_water bake <lake|all> - plan the lake's automatic stream and write it into rivers.json as an ordinary stream (design mode)
bw_water reload - read lakes.json and rivers.json again
bw_water info - the zone water template, the body mode, patches and shapes
```
Anything that changes `lakes.json` or `rivers.json` is for the host or an admin and is refused on a remote client; run it on the server console.
`clearbeds` without `confirm` only counts. It removes what already stands on a bed; **zones generated earlier keep their trees** until `clearbeds` runs or a
design-mode regeneration re-places them with the clearing in force. Only vegetation prefabs with no creator are touched.

## The Studio pages
- **Lakes** (`tools/lake-designer/lake_builder.html`): body mode, DepthScale, bed clearing and shore, auto streams, a read-only "dug in that world" note for a lake loaded from a world (no tick; Send to Game and the templates never carry it), the `Box` (four fields,
  "Fit box to radius", "No box"), `Cut` shown read-only and kept, radius slider 5 to 2000, level slider 0 to 570, a sea warning at 30.2, an APPROXIMATE basin
  preview (4 m flood, 400 x 400 cap), and a link to the Rivers page.
- **Rivers** (`tools/river-builder/river_builder.html`, the Rivers link after Lakes in the 13-link nav): list, new river or stream, duplicate, reverse, per-river and
  per-point fields, source and mouth pickers, Settings, plot mode (click, drag, right-click, shift-insert), a carved-channel preview, corridor band, falls,
  **Trace downhill**, **Fit bedY**, a profile chart, live validation, import and export (+30 / -30), and Send to Game.
- A lakes-studio slider-minimum lake at sea level makes the Studio's contract check say "at/below sea". That is the page's boundary, not an export fault.
- **F7 > Lakes** buttons: **+ Lake at crosshair**, **+ Lake at player**, **Fit level to the lowest shore point**, **Fit to the natural basin**,
  **Excavate bowl & rim**, **Bake stream from this lake**, **Set outlet at crosshair**, **Waterfalls: ON/OFF**, plus toggles for lake bodies (real water or the older
  discs), bed clearing, streams, automatic preview streams and trench draining. If the lake hangs in the air the status says
  `An elevated lake needs ground above the sea (over 32 m) or a hollow that holds water. Pick a hollow on a hill.`
- **F7 > Rivers** buttons: **+ River here**, **+ Stream here**, **Duplicate**, **Reverse**, **Delete**, **Add point at crosshair**, **Add point here**, **Undo point**,
  **Delete point**, **Move to crosshair**, **Fill missing bed heights**, **Trace downhill from crosshair**, and Source and Mouth pickers. In design mode an edit applies
  live: the terrain under its corridor is rebuilt and those zones are regenerated. Without a world it says
  `No world is loaded. Rivers shape a world's terrain; author them with the Studio for a new world, or load a world and use design mode.`

## CLIs
- `python3 -B -I tools/river-builder/river_cli.py <info|validate|normalize|profile|smooth|compact|expand|from-lines> ...`
    - `validate [--world-radius M] [--edge-size M] [--world world.json] [--lakes lakes.json] [--heightmap heightmap.png] [--cfg heightmap.cfg] [--json] file`
      exits 1 on errors. `--lakes` enables the link checks, `--heightmap` the ground checks.
    - `normalize` prints the file as the game would load it. `profile` fills missing stream `bedY` from the ground (running minimum minus 0.4 m, never climbing).
      `smooth` smooths every polyline offline. `compact` / `expand` convert points between objects and arrays (the live push of a world file is capped at 480 KiB
      packed; the writer uses arrays above 40,000 points). `from-lines [--kind river|stream] [--width W] [-o OUT] [--force] file` reads GeoJSON LineString /
      MultiLineString or CSV `id,x,z[,width,bedY]`.
- `python3 -B -I tools/lake-designer/lake_cli.py <drain|info|preset|from-tarn> ...`: `info file`, `preset {alpine-caldera,twin-tarns} [--x X] [--z Z] [-o OUT]`,
  `drain --level --floor --width --radius`, `from-tarn [-o OUT] [--merge existing.json] file` (Tarn's `BepInEx/config/Tarn/<world>.txt`).
- All accept `--world-radius` / `--edge-size`, or read `world.json` next to the file.

## Failure modes
- Boats sink or items fall through a lake on a server: items owned by the server with nobody near have no water volume until a client takes ownership.
  Water for the server's floating items comes later.
- Trees stand in a lake: the zone was generated before the lake existed. Run `bw_water clearbeds all confirm` or regenerate the zone.
- A river is missing: check `rivers.json` is in the world's folder (a template never reaches an existing world), the world is not a Better Continents legacy
  world, `bw_water reload` and the load log for validation codes.
- Grass shows through water: vanilla's clutter uses a fixed water level; the bed paint covers excavated beds and grooves only.
- Two machines show different automatic streams: bake them (`bw_water bake all`).

## Playbooks

### Make a mountain lake with an outlet stream by hand
1. Stand at the hollow in game and run `bw_water here` (host or admin), or write the lake in `lakes.json` with a `Box` and a `WaterLevel` 0.3 m under the spill.
2. Set `source` of a stream to `lake:<Id>`; give every stream point a `bedY` that never rises.
3. `python3 -B -I tools/river-builder/river_cli.py validate --lakes lakes.json --heightmap heightmap.png --cfg heightmap.cfg rivers.json` until it exits 0.
4. Put both files in the world's folder (design mode on) or the templates (a new world). Look for the validation lines in the log.

### Cut a navigable river to the sea
1. Plan points from the mountain to the coast, a point about every `width` metres, `kind: "river"`, `mouth: "sea"`, last point where the ground is under 30 m.
2. Leave `bedY` out (30 - `RiverDepth`) or give 20 to 29. Validate. Send to the templates, create a new world, and sail it.

### Keep the automatic streams
1. `AutoStreams` true in `lakes.json`. 2. `bw_water streams` shows what is planned. 3. `bw_water bake all` (design mode) writes them into `rivers.json`
as ordinary streams, which are identical on every machine and can be edited.
