# Alt biomes: planting them, controlling the random ones

Open this file when someone wants Dark Meadows, Mushroom or any of Valheim's 32 alt biomes in a chosen place, wants fewer or more random alt biomes, or asks
why an alt biome did not appear. The engine lives in the Director (`modules/BetterWorlds.Director/Core/AltBiomes/`); the map readers live in BetterLands.

> **Not yet tested in game:** the engine is a port of Better Continents 10's alt-biome code. It is proven offline (the alt-engine harness 420/420 on four game
> builds; the Studio's maps read by the real Lands reader). Nobody has played it. Say what you checked.

## What alt biomes are

The game places "alt biomes" (Dark Meadows, Troll Black Forest, Fortress Mountain, ...) inside regions of the nine base biomes by its own random rules, once per
world load, the same on every machine. BetterWorlds can additionally **plant** an alt biome where you paint it, and tune the random rules. An alt biome
changes vegetation of zones not generated yet, spawn tables, weather and music at once, and the level-up chance. Locations an alt adds (`m_addLocations`) are
placed only when a world is created.

Not features: forcing an alt biome through the base colour alone is not possible for the four **multi-biome** alts (see below), and Expand World Data biome
names are not planted (with Expand World Data installed the engine plants on the nine base biomes only). Expand World Data biomes can be painted on `biomemap.png`
(0.11.2, `biomemap_names.json`, `terrain.md`), but such a pixel plants no alt biome.

## The three inputs and how they combine

1. **Alt colours inside `biomemap.png`** (canonical; what VALtima writes and what the Studio and the in-game brush write). A pixel in one of the 28
   single-parent alt colours means "base biome = its parent AND plant this alt biome". A colour within 20 RGB units of an alt colour (and nearer than any
   base colour) counts as that alt; a pixel farther away falls to the nearest base colour.
2. **`altbiomemap.png` + `altbiomemap.txt`** (Better Continents 10's format). The overlay has the same square as the biome map. Black or alpha under 128 is
   unplanted. The nine base colours are silently unplanted, so one image can serve as both maps. If `altbiomemap.png` is **byte for byte** `biomemap.png` it is
   ignored with one log line (`[BetterLands] altbiomemap.png is byte for byte biomemap.png: it is ignored ...`). **Where the overlay has a colour it decides the
   alt biomes of that pixel; where it is black, `biomemap.png` decides. The overlay never sets a base biome.**
3. **`altbiomes.json`**: the control over the game's random placement (below).

The four **multi-biome alts** (Mushroom `#FF969C`, Lantern `#F2A300`, Bones `#F8E1B6`, Menhir `#DDA776`) sit on several base biomes, so their colour in
`biomemap.png` cannot say which. They read as their **first parent** (Mushroom, Lantern and Menhir become Meadows; Bones becomes Swamp), and the log says
`biomemap.png: N pixel(s) use a multi-biome alt colour (...); their base biome is Meadows (Swamp for Bones). Paint such an alt over a base-coloured pixel in altbiomemap.png ...`.
To put them on another base biome, paint the base colour in `biomemap.png` and the alt in `altbiomemap.png`.

The 32 alt colours (hex, parent): Mushroom FF969C (Meadows, Black Forest), Lantern F2A300 (7 parents), Bones F8E1B6 (Swamp, Plains, Mistlands), Menhir DDA776
(Meadows, Plains), Dark Meadows 2D4613, Peaceful Meadows ADFFDA, Dandelion Meadows E5C54B, Raspberry Meadows C2185B, Smalltree Meadows 6EC03D, Birch Meadows
CCFFAC, Troll Black Forest 2C7B76, Root Black Forest 6F5E32, Ruin Black Forest 9D6C4B, Rock Black Forest 5A5264, Pinetree Black Forest 004754, Blueberry Black
Forest 4A5CB6, Kalhygge Black Forest A9AE34, Hut Swamp B1332D, Bog Swamp 6E2143, Bat Swamp 382B41, Abomination Swamp 95B17E, Wolf Mountain 93C7BC, Drake
Mountain 5AAAC2, Fortress Mountain B697AF, Lox Plains CC605F, Goblin Plains FF7622, Death Plains 671E07, Rockless Mistlands D99FE8, Trees Mistlands 472577,
Swords Mistlands 8A7FDB, Hare Mistlands D56EBB, BroodSwarm Mistlands 8E2F8E. `bw_altbiomes names` prints the game's own list with these colours.

## Files

All four are worldgen files: synced to clients (the PNG over the map back channel, the two text files inline), frozen with the world, live-editable in design
mode, and canonical templates that a new world adopts. Unlike `world.json` they **may** be sent to an existing world.

- `biomemap.png`: carries the alt colours (see `terrain.md` for its format).
- `altbiomemap.png`: 8-bit RGB, RGBA, palette or grey; a new overlay made by the in-game brush is at most 6144 px (9 m a pixel up to a 55 km square). It is read
  with the older decoder and its 400 MiB ceiling, not the tiled big-map reader.
- `altbiomemap.txt`: the legend. One line per planting instruction, `names: colour` or `names: at x, z` (also `@ x, z`). The first `:` splits.
    - Names are alt biome names or `*` patterns joined with `+` (stacking); a leading `!` forces a name past the content rules (`!Dark Meadows`); `none` is a
      plain region (no alt biome, and no random one either).
    - Colours: `RRGGBB`, `#RRGGBB` (alpha optional) or `r,g,b`. Black is reserved for unplanted land. A colour listed twice stacks its names. At most **254**
      entries (colour lines and point lines together). `#` starts a comment at the start of a line or after whitespace followed by whitespace, so `#2D4613` is a colour.
    - `at x, z` plants the whole region under that position. On the world-wide regions (Ashlands, Deep North, Ocean) it applies to all unplanted land of that biome
      (the log warns).
    - A bad line is not an error: it is skipped and named in the log with its number (`altbiomemap.txt line 12: ...`).
    - No legend file means the built-in default legend (byte for byte Better Continents 10's `altbiomemap.txt`). The game never writes a legend behind your back.
- `altbiomes.json`: the random-placement options (next section). An absent file means the defaults.

Planted regions are **regions of their own** that carry the alt biome in full: the game's size, distance, height and chance rules do not apply to them. They
still **count toward the game's quota**: Dark Meadows is 2 to 5 per world, so planting one still lets the game add at least one more somewhere. Use
`"Mode": "PlantedOnly"` to keep exactly what is painted. Content rules by default (a disabled alt, one on the wrong base biome, or an incompatible one is
refused with one warning each) apply; `!Name` overrides all three.

Patches narrower than about two grid cells (24 m on a 10 km world, 57 m on a 100 km one) can vanish or split. Keep patches wider than about two map pixels (18 m
on the 9 m a pixel biome map of a vanilla-size world).

## altbiomes.json

```json
{ "Mode": "Random", "FixedSeed": null, "ChanceMultiplier": 1.0, "AmountMultiplier": 1.0, "AmountScale": "none",
  "RegionSizeScale": null, "DistanceScale": null, "MinSectorThickness": 0.0, "MeanSectorHeight": false,
  "FixNeighbourCheck": false, "Overrides": { "Fortress Mountain": { "enabled": false }, "*Mistlands": { "chance": 0.5 } } }
```

Field names are exactly these, one casing. A value out of range is clamped and named in one log note; only malformed JSON is an error (the last good options stay).

- `Mode`: `Random` (planted + the game's random placement on unplanted land), `PlantedOnly` (planted only), `Off` (no alt biomes at all; the grid still exists).
- `FixedSeed`: null or `"world"` (the world seed), a number, or text (hashed like a world seed name). It replaces both seed reads of the game's alt-biome pass.
- `ChanceMultiplier` 1 (0 to 10): times every chance, capped at 1. `AmountMultiplier` 1 (0 to 10): times every min and max count, rounded.
- `AmountScale` `"none"` or `"area"`: `"area"` multiplies counts by `min(LayoutRatio^2, 100)` like `quantityScale` for locations.
- `RegionSizeScale` null = **auto** (`LayoutRatio x 12 / cell metres`: 1.0 at vanilla size, 3.2 at 32 km, 4.18 at 100 km) or 0.1 to 50 (absolute).
- `DistanceScale` null = auto (`LayoutRatio`) or 0 to 10 (absolute): times the minimum distance from the centre and the four world bounds.
- `MinSectorThickness` 0 (0 to 20): regions thinner than this never get a random alt biome. `MeanSectorHeight` false, `FixNeighbourCheck` false.
- `Overrides`: per alt biome name (exact, `*` patterns, or `*` alone). Fields `enabled`, `chance` (0 to 1), `min`, `max`, `mindist`, `minedge`, `maxedge`,
  `minheight`, `maxheight`, `ignorebounds`. Precedence: exact name, then patterns (more literal characters first), then `*`. An override replaces the multiplied value.
  A string in Better Continents' text syntax (`Name: key=value, key=value; Other: key=value`) is also accepted.
- `Grid` (0.11.2, optional, Better Continents' names `"WorldEdge"` | `"Vanilla"`): where the grid stops sampling. **No key = what every world did before 0.11.2.** It matters
  only where it did in Better Continents: on a world whose grid is the game's 10,500 m disc (layout `vanilla` in `world.json`, not laid out to its size), smaller than
  10,500 m, with an edge (not Map Edge Drop-off = false), without Expand World Size. There `"WorldEdge"` stops the sampling at World Radius + Edge Size (the points
  beyond become ocean at -1000, as the game marks those beyond its disc; positions past it keep their real biome without alt biomes). `"Vanilla"` samples the whole
  10,500 m disc (the same as no key). A scaled-layout world's grid already ends at its edge, so `Grid` has no effect there (Better Continents: "no effect on a world
  laid out to its World Size"). A `Grid` that cuts nothing never switches the engine on. Log when it cuts: `Alt biomes: the grid stops at the world's edge (<R> m,
  altbiomes.json Grid WorldEdge); <n> grid points beyond it marked as ocean.` It applies when the grid samples its points (world load, a rebuild of the biome grid),
  not on an alt-only design edit. The project import carries `Grid` from a Better Continents cfg; a raw Better Continents config (its BepInEx config, not an
  export.cfg) that leaves it out gets BC10's default `"WorldEdge"` written explicitly, so an old BC world brought over samples as it did; a world export's cfg without `Grid` gets none, and a value other than `WorldEdge` / `Vanilla` is named and not carried. The Studio's import and
  `betterworlds.py --migrate` (`alt_biomes_from_cfg`) do the same.

All of it affects only the **random** placement (except `Grid`, which shapes the grid); planted regions ignore it.

## The kill switch and the engine state

- `[AltBiomes] Enabled` (default true) in `BepInEx/config/com.wubarrk.betterworlds.cfg`. `false` = the game places its alt biomes as in vanilla and these files are
  ignored. **Needs a restart.** Log: `Alt biomes: switched off by [AltBiomes] Enabled = false: the game's own alt biomes everywhere.`
- The engine is **inert and unpatched** on a world with no alt pixels, no `altbiomes.json` and a layout ratio of 1. Log line when it runs:
  `Alt biomes: engine ON (<reason>): <what is planted>; <options>; layout x<ratio>.` or `Alt biomes: engine off (<reason>): the game's own alt biomes.`
- If another mod patches the same game methods the engine leaves them to the game: `Alt biomes: another mod (<owners>) patches AltBiomeWorldData.<method>; the engine leaves it to the game (no planted regions, no fast flood fill).`
- A failure never stops the world: `Alt biomes: <what> failed for world '<world>': <message>. The world carries on without the planting that failed ...`.
- The Utilities tab shows the engine state and any failure (`Alt biomes: !! ...`).

## The name on the map

The game's own alt biomes set no name, prefix or suffix, so the game's map label always shows the base biome ("Meadows"). With `[AltBiomes] ShowAltBiomeNames`
(default true, client setting, read live), on a world where the alt-biome engine is on (see below), the minimap's corner label (`Minimap.m_biomeNameSmall`) and the large map's label under the cursor show the alt biome's name
inside its region, exactly as `bw_altbiomes names` prints it (e.g. `Dandelion Meadows`); the base name elsewhere. An alt biome the game does name keeps the game's name.
The game keeps its list of known biomes by this name, so the first visit to an alt region shows the game's new-biome banner once. `false` = the game's labels.

## Console: `bw_altbiomes`

`bw_altbiomes [here | names [filter] | hash | list [filter] | info | show [filter] | hide | export | overrides | rebuild | set | clear | reroll | <value word> [value]]`.
Not a cheat and not a network command. The words after `list` are Better Continents' `bc ab` words (0.11.2).

- no argument: engine on or off, mode, regions, how many have alt biomes (planted and random), this machine's two hashes, what was placed.
- `here`: the region the player stands in and, for each alt biome of that base biome, `PLACED here`, `qualifies (not chosen: chance, quota or incompatibility)`, or why it was refused.
- `names [filter]`: the game's alt biome list with colours and the game's own random rules.
- `hash`: the grid hash and assignment hash of this machine.
- `list [planted|random|all|<biome>|<name part>]`: every alt-biome region. It reveals where everything is, so a client needs devcommands (`Terminal.m_cheat`); the server or host does not.
- `info`: the report (the engine, the options, the grid, the regions per biome, why each alt biome did or did not place) and the planted regions. Devcommands on a client, as `list`.
- `show [filter]` / `hide`: map pins on every region with an alt biome (`<names> (#id, planted)`), on this machine's map only, never saved. Devcommands on a client.
- `export`: `<save folder>/BetterWorlds/altbiomes/<world>-altbiomes-<time>.png` (north up, base biome colours, alt-biome regions tinted with their legend colour, planted ones
  striped magenta, borders darkened; a grid over 4096 points is drawn every n-th point) and a `.txt` report beside it. Devcommands on a client.
- `overrides`: the world's overrides in the text syntax.
- A value word with no value prints it: `mode`, `grid`, `seed`, `chance`, `amount`, `regionscale`, `distancescale`, `thickness`, `meanheight`, `neighbourfix`
  (`bw_altbiomes chance` -> `chance = 1 (0 to 10, or 'default' (1))`).
- **The edits** (design mode only; a world that is not in design mode is never edited): a value word with a value, `set <alt name | pattern | *> <field> <value>`
  (`default` clears the field), `clear [alt name | pattern | *]` (no name = all), `reroll [seed]` (a new fixed placement seed, random unless given). Each edits
  the world's `altbiomes.json` in place (only that key; other keys, ones the game does not know included, stay; a value out of range is written clamped and said;
  a file that does not parse is never overwritten), then goes through design mode like a Studio edit: the host writes it, a remote admin's write is uploaded to the
  server, and every machine places the alt biomes again (an options-only change reassigns in place; the zones are regenerated when the editor picks it in the offer).
  `default` / `auto` remove the key (`regionscale auto` = follows the layout). Better Continents' `bc ab fn` (the map file) is not a word: copy the PNG into the world.
- `rebuild` (design mode): the biome grid, its regions and alt biomes built again from the world's files on the machine that runs the world (a remote admin's
  word is sent to the server); the zones are not regenerated (F7 > Utilities, or `bw_zonesreset`). `bw_altbiomes` itself runs where it is typed (on a client: the client's own copy of the regions); only `rebuild` is sent to the server, which answers the admin; the edits reach the server as a design-mode upload.

## Multiplayer agreement

Every machine builds the same regions from the same synced bytes, with integer arithmetic. After each grid it builds, a client sends its two hashes to the
server (`BetterWorlds_AltBiomeResult`), and the server logs one of:

- `[AltBiomes] <who>: alt-biome hashes match the server's (grid XXXXXXXX, assignment XXXXXXXX).`
- `[AltBiomes] <who>: alt-biome hashes DIFFER from the server's (theirs: ...; ours: ...). ... Nothing was changed and the player was not removed.`
It never kicks. A mismatch means the files or the BetterWorlds version differ, or another mod changed the alt-biome code. Compare `bw_altbiomes hash` on both sides.
The join protocol is 8 or higher for this reason (the profile carries `altbiomemap.txt` and `altbiomes.json` inline and `altbiomemap.png` as a map).

## Painting

### The Studio
- The hub's **Alt biomes** panel writes `altbiomes.json`: Mode **Random** (default) / **Only what I paint** (`PlantedOnly`) / **Off**. The panel creates the file;
  **Use the game's defaults** removes it. The random rules scale with the world size unless the checkbox is off.
- The painter has the 32 alt colours as swatches. A single-parent alt (28 of 32) writes its own colour into `biomemap.png`. For Mushroom, Lantern, Bones and Menhir
  there is a swatch per parent (Mushroom Meadows / Mushroom Black Forest, Bones Swamp / Plains / Mistlands, Menhir Meadows / Plains) or a generic one (the land under
  the stroke if it is one of its parents, else the first parent): it sets the base colour in `biomemap.png` and the alt goes into `altbiomemap.png` (black = unplanted;
  no `altbiomemap.txt` is written unless the world already had its own legend).
- The preview shows the base biome blended with the alt colour and an outline; the swatch chip and the legend show the exact file colour.
- **Load from Game** keeps the world's own `altbiomemap.png` + `altbiomemap.txt` unchanged (preview only) unless you paint over it.
- The old "BetterWorlds only reads 9 colours" statements and the "Keep Better Continents alt-biome colours" checkbox are gone.

### The in-game brush (BetterLands, key `O`)
- A single-parent alt stroke writes the alt's colour into `biomemap.png`, which also sets the base biome to its parent.
- Mushroom, Lantern, Bones and Menhir write only `altbiomemap.png` (a blank overlay at the biome map's size, at most 6144 px, is created) and leave the base pixel alone.
- Any other stroke (a base biome, Erase, a single-parent alt) clears the overlay pixel under it. **Erase alt biomes only** clears the overlay and turns an alt pixel of
  `biomemap.png` into its plain parent colour.
- With a custom `altbiomemap.txt` that lacks the alt, the brush appends `Name: RRGGBB # added by the in-game biome brush` (a palette colour, or a free colour at least 41 RGB
  units from every legend and base colour). With no legend file the default legend applies and no text file is written. A full legend (254 entries) refuses with a message.
- Editing the overlay writes legend colours on black (colours within tolerance become the exact legend colour; transparency, unknown colours and base colours become black).
- An `altbiomemap.png` that exists but is not in use (decode failed, banner shown) is never overwritten. **On a tiled biome map (over 8192 px) the brush is off**:
  `... held as compressed tiles ... edit it in the web studio`.

## Design mode and Better Continents

- The console's alt-biome edits (`bw_altbiomes set`, `chance`, `reroll` ...) go through design mode like the Studio's; see "Console" above.
- Design mode repaints alt biomes live: the biome grid is rebuilt through the game's own `GenerateSectors`, the loaded terrain tiles' cached corner regions are
  refreshed, and the changed area is regenerated. A whole-world rebuild on a big grid pauses the game for seconds (see `terrain.md`).
- The **Better Continents upgrade carries alt biomes** (`altbiomemap.png` / `.txt` imported with `altbiomes.json` `{ "Mode": "PlantedOnly" }`; the upgrade option
  `CarryAltBiomes`, console word `noalt` to drop them). Alt biomes no longer count as an "extra" that blocks a faithful upgrade. What is still lost: Better
  Continents' random-placement rules (a fixed seed, multipliers, overrides), which are frozen into the placement. See `better-continents.md`.

## Failure modes

- Nothing appears: check `[AltBiomes] Enabled`, the engine line in the log, `bw_altbiomes`, and that the world is new or in design mode (worldgen files are frozen).
- `Alt biomes: '<name>' in <colour line> does not exist in this game, so it is not planted. Known alt biomes: ...`: a misspelt name. Use `bw_altbiomes names`.
- `... is disabled in this game and is not planted; write !<name> to force it.` and `... is incompatible with '<other>' already on the same region ...`: use `!`.
- `Alt biomes: the world has no <biome>, so no alt biomes exist for it. Locations that require <biome> will be skipped.`: painted-over biome.
- A planted pixel stays unplanted: its alt does not list the cell's final base biome. The report counts "painted points on other base biomes left alone".
- Lantern painted over Black Forest turned Meadows: multi-biome alts read as their first parent in `biomemap.png`; use the overlay.

## Playbooks

### Plant Dark Meadows around a start village
1. In the Studio painter pick the **Dark Meadows** swatch and paint the patch (wider than two map pixels). 2. In the Alt biomes panel choose **Only what I paint**
if the game must not add more. 3. Send to Game to the templates and create a new world (or to a design-mode world).

4. In game run `bw_altbiomes` and `bw_altbiomes list planted`; look for `Alt biomes: engine ON ...`.

### Make Mistlands alt biomes rarer on a big world
1. Write `altbiomes.json` `{ "Mode": "Random", "Overrides": { "*Mistlands": { "chance": 0.25 } } }` into the templates or a design-mode world.
2. `AmountScale` `"area"` keeps counts proportional to the world's area. 3. Check `bw_altbiomes names Mistlands` and, after loading, `bw_altbiomes list Mistlands`.

### Two players see different alt biomes
1. On the server and the client run `bw_altbiomes hash`. 2. Different? Compare the four files and the BetterWorlds versions; read the server's
`[AltBiomes] ... hashes DIFFER` line. 3. Make the files identical (Load from Game from the server's world).
