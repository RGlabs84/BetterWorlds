# BetterBakes: towns held as world data

Open this file when a world has a `placements.bcp`, when a player cannot join a world with baked buildings, when someone asks about `bw_bake`, or
when another mod needs to read the baked layer. BetterBakes is the thirteenth plugin (`BetterWorlds.Bakes.dll`, Id `BetterBakes`, GUID
`com.wubarrk.betterworlds.bakes`). It starts at version 0.11.0 like every module and is versioned separately after that. It hard-depends on the
Director (`com.wubarrk.betterworlds`).

> **Not yet tested in game:** the file format, the storage, the delivery simulation, the command runner and the planner's crash model are proven
> offline (6189 checks in the BetterBakes harness). Nothing has been played. Say what you checked and what to look for in `BepInEx/LogOutput.log`.

## What it is

A **baked layer** holds a whole town as data instead of objects. The file is a world's `placements.bcp`: Better Continents' baked-placements format 1,
byte for byte, so VALtima's compiler (`Uo2Bc --bake <dir>`) writes a file this plugin reads.

- Every client draws the buildings (GPU instancing) and every client has their colliders (welded). The layer costs no ZDOs, no save size and no network
  traffic once it is delivered.
- A piece that has a state (a door, a crafting station, a container; palette role `Live`) is a real object. The machine that runs the world seeds it
  once, tags it (ZDO keys `bc_bake_id`, `bc_bake_src`, `bc_bake_rev`, `bc_protect`) and protects it from damage and removal.
- A layer can also carry **ground** (1 m height and paint for every zone it covers), a **paint** layer (dirt, paved, cultivated) and a **clear mask**
  (4 m cells that grow no vegetation). The Roads and vegetation code read them through the Director's seams.
- Palette roles: `Static` (drawn and solid, not an object), `Live` (a real piece the server seeds), `Copy` (a lit copy near the player, for wall torches,
  braziers, fire pits and candles), `Seat` (drawn; a real seat is made near the player for chairs, benches, stools and thrones).

Not in this release: baking players' pieces in game (`area`, `box`, `unbake`). The commands answer
`'<word>' bakes pieces that players built into the layer. That is a later release of Better Worlds. ...`. Better Continents 10 does the in-game bake in
its own worlds.

## Files

All paths are in the world's profile folder `BepInEx/config/BetterWorlds/worlds/<name>_<uid>/` unless noted.

- `placements.bcp` (templates: `BepInEx/config/BetterWorlds/placements.bcp`). A **new** world takes the templates' file at creation, byte for byte. An
  existing world never takes it from the templates, not even with **Adopt global templates**. A world marked isolated (created with the templates off,
  `[Worlds] AdoptTemplatesIntoNewWorlds = false`) does not take it either; the log says
  `Baked placements: this new world starts vanilla (the templates are not adopted: AdoptTemplatesIntoNewWorlds is off), so it takes no baked layer either.`
- `bake_state.json`: what is applied (layer id, revision) and the operation registry.
- `bake/layer-r<rev>-<id8>.bcp`: the newest layers that were applied (`[BakedPlacements] Kept Layers`, 1 to 50, default 10). `undo` and `load` of a
  kept file use them.
- `bake/incoming-<id8>.bcp`: a file a world start found in place of the applied one. `bake/dropped-<id8>.bcp`: a layer `drop world` took away.
  `bake/export/placements.bcp`: the default target of `export`.
- A file that is there and cannot be read is **not loaded and not deleted**. The world runs without a layer and `bw_bake info` says why. The log line is
  `Baked placements: <problem> The world runs WITHOUT a baked layer: nothing is drawn, seeded, reconciled or removed, and the file is kept as it is. 'bw_bake info' repeats this.`
- A save copied to another machine does not carry the profile folder. When the save has baked pieces and no layer, the log says
  `Baked placements: this world's save has N baked pieces (doors, stations) but no placements.bcp here, so their town will not be drawn or protected. ...`
- If `placements.bcp` is replaced while the server is off, the next start loads it as a `load` onto the applied layer (records baked in game stay). If it
  is replaced while the world runs, the log warns it is **not** applied by itself; use `bw_bake load`.
- A Better Continents world (legacy fallback) stays out: `Baked placements: '<world>' is a Better Continents world; Better Continents runs its baked layer and this plugin stays out.`
- The launcher installs `placements.bcp` only into the templates or an existing world, never returns it from `GET /api/world`, and accepts files that
  start with `BCPL` and are 36 B to 256 MiB.

## Delivery and the join rule

- The layer is one **world blob** (kind `bake-layer`, worldgen-affecting). A joining BetterWorlds client receives it over the map back channel with the
  transfer overlay (about 1 s for VALtima's 2.8 MB). A rejoin at the same layer sends nothing.
- **A world with a layer needs BetterBakes on every client.** The server refuses a player whose game lacks BetterBakes, runs another version of it, or is
  not BetterWorlds at all. This holds even with `[Multiplayer] RequireMatchingClients = false`. A world without a layer imposes nothing. The kick texts
  (join protocol 9):
    - `BetterWorlds: this server's world uses BetterWorlds terrain and your game doesn't match it: Better Baked Placements (BetterBakes) 0.11.0 is missing (this world uses it). Install the same BetterWorlds version as the server, then reconnect.`
    - `... Better Baked Placements (BetterBakes): server 0.11.0, you 0.11.1. ...` (another version)
    - `... your game doesn't run BetterWorlds, and this world needs Better Baked Placements (BetterBakes). ...` (a vanilla client)
- A rebake in a running world (`load`, `undo`, `drop`) is **pushed** to every joined player who has the plugin, as a data-only update: no terrain or biome
  rebuild, and the zones whose ground or paint changed are built again. Players who are still joining get the new layer as soon as they are in.
  `drop world` does not make connected players stop drawing the layer until they rejoin.
- A client that cannot read the layer logs `Baked placements: the server's baked layer for '<world>' could not be read (<error>). This client draws no baked buildings and will fall through their floors; leave the world and update Better Worlds, or ask the server's admin.`

## Console: `bw_bake`

`bc_bake` is the same command, registered only when Better Continents is not installed (VALtima's rehearsal tools use that name). Usage (verbatim):

```
bw_bake help | info | stats | hide | show | list | check [all | <zx> <zz>] | load [<file>] [confirm] | undo [confirm] | export [<file>] | orphans [destroy] [items] [confirm] | drop compiler | bake <n> [confirm] | drop world [confirm] | server <the same>
```

- **Every word that changes the world is a dry run until you add `confirm`.** One operation runs at a time. No devcommands or Debug Mode are needed.
- Who may run what: single player, the host at their own console, or a dedicated server's admin through `bw_bake server ...` (the game checks
  `adminlist.txt`). A plain client has only the read-only words `info`, `stats`, `hide`, `show`. The answer goes to the console that asked, to the log,
  and to the remote admin.
- `info`: what this machine holds, the live pieces counted, kinds the client lacks, the storage problem. `list`: the registry of operations.
  `check [all | zx zz]`: the layer against itself and the world (flags Live records outside the world's sector reach).
- `load [file]`: replaces the layer's compiler records and every zone's ground, paint and clear mask with the file's. Records baked in game stay. The old
  layer is kept in `bake/`, the change is pushed to players, then the live pieces are reconciled (seed, keep, replace, remove). A chest that holds items is
  never destroyed: it stays as an **orphan**. The file may be a path or a bare name looked for in the bake folder, the world's folder and the templates;
  with no file it is the templates' `placements.bcp`.
- `undo`: puts back the layer applied before; a second `undo` goes forward again. Only the previous layer (up to 10 are kept).
- `export [file]`: writes the layer as it is (default `bake/export/placements.bcp`).
- `orphans`: lists live pieces whose record is gone (a chest that holds items is marked). `orphans destroy` is a dry run that counts what would go;
  `orphans destroy confirm` removes the orphans that hold no items; add `items` to take the ones that hold items too.
- `drop compiler`, `drop bake <n>` (the number of an in-game bake, which only a layer from Better Continents has), `drop world`: take records (or the
  whole layer) out without making pieces. `undo` brings a drop back.
- `stats`, `hide`, `show` (client): what the drawing costs, and the drawing off and on for timing. The colliders stay when drawing is hidden.
- A crash or a cut save is healed at the next world load: the reconciliation makes every live piece exist exactly once.

## Settings (client, `com.wubarrk.betterworlds.bakes.cfg`, section `[BakedPlacements]`)

All apply at once except **Ground Budget MB** (when a world loads) and **Shadow Proxy Format** (proxies made after the change).

- `Draw Distance` 4 (1 to 8): zones around the camera that are drawn; 4 is a block of 9 x 9 zones.
- `Draw Scale` 1.5 (0.5 to 4) and `Detail Scale` 1 (0.5 to 4): how far pieces are drawn and keep their full model, as a multiple of the game's own distances.
- `Shadows` All (`Near`, `All`, `Off`).
- `Light Distance` 90 m (0 to 200), `Light Count` 24 (0 to 128), `Light Shadows` 4 (0 to 32): the nearest lights are real lit copies; the rest are drawn unlit.
- `Seat Distance` 12 m (0 to 40): within it chairs and benches get a real seat; 0 turns seats off.
- `Tints` (empty): override the layer's tint colours, `name=r,g,b` pairs separated by semicolons.
- `Diagnostics` false: logs the materials of each kind of piece once.
- `Shadow Proxies` true, `Shadow Proxy Format` Plain (`Plain` or `Compact`), `Shadow Proxy Near Budget MB` 0 (0 = automatic: 640 Plain, 320 Compact; or 64 to 2048).
  The environment variables `BC_SHADOW_PROXIES=0` and `BC_SHADOW_PROXY_FORMAT=compact` also work.
- `Ground Budget MB` 192 (32 to 2048): a zone's ground is 12.7 KB, so 192 holds about 15,000 zones; a layer with more keeps the rest compressed and decodes it on demand.
- `Kept Layers` 10 (1 to 50).

The F7 Studio has a **Baked** tab: the layer, the kept layers, dry-run and confirm buttons that run the console's code, and the drawing settings.

## Design mode, big worlds, limits

- A zone that holds baked records or a Live piece is **protected** from a design-mode zone regeneration, like a player build. It is skipped and reported,
  and the confirmation card says `player builds or baked buildings`. With **include protected** the natural objects reset and the town stays.
- Nothing in a layer is proportional to the world's area. A zone's records are zone-local (u16 / 1024 m), so the file is exact at any distance. The draw
  matrices and colliders are floats (about 8 mm at 100 km; logged once above 65 km). Zones past the world's sector reach are counted and warned about:
  `Baked placements: N zone(s) of the layer (M records) lie outside this world's reach ...`.
- The layer is the same for everyone (no per-player look). Terrain edits near a town are overridden by the layer's ground where its weight is 255.

## API for other mods (`BetterWorlds.Bakes.BakedPlacements`, read only)

Everything reads the layer this machine holds. With no layer the answers are those of a world without one. Bind it by reflection if you must not reference the DLL.

- `bool HasLayer`, `int Revision` (0 without a layer), `string LayerId` (SHA-256 hex, also the delivery blob id), `string StatusLine`
  (`revision 7, 682,000 records in 1,354 zones`), `BakedLayerInfo Info()` (the object behind the Live Bridge's `GET /api/bake`).
- Events: `LayerChanged` (a new layer is current), `LiveSeeded(ZDO zdo, GameObject? instance, int source, uint id)` (after every key of a seeded piece
  is written, on the machine that runs the world), `Baked(BakeInfo)` and `Unbaked(BakeInfo)` (after a bake, an unbake or an undo).
- `IReadOnlyList<BakeInfo> Operations` (what was baked, unbaked, loaded and dropped, in order).
- `bool TryGetZone(int zx, int zz, out IReadOnlyList<BakedRecord> records)`: prefab, role, point, pivot position, rotation, scale, id, source and tags.
- `float GroundHeight(float x, float z)`: the game's own height answer with the layer's ground in it.
- `bool SurfaceHeight(float x, float z, float fromY, out float y)`: the highest baked collider top at or below `fromY` on that vertical line.
- `bool IsFootprint(float x, float z)`: inside a zone with the no-vegetation flag or a set cell of the effective mask.
- `bool TryGetPaint(int zx, int zz, out byte[] cells64x64)` (64 x 64 cells of 1 m, row 0 south; 0 none, 1 dirt, 2 paved, 3 cultivated),
  `bool TryGetClearMask(int zx, int zz, out byte[] mask32)` (16 x 16 cells of 4 m; a set bit grows no vegetation), `byte[]? GetPaintShared(int zx, int zz)`
  (shared, never write to it).
- `uint BakeIdOf(ZDO zdo)` and `int SourceOf(ZDO zdo)` read a seeded piece's tags. Source 0 is the compiler's file.
- `BakedLayerInfo` members: `HasLayer`, `Revision`, `Records`, `Zones`, `Producer`, `Bytes`, `Id`, `Sources` (records by source), `Problem` (why the
  world runs without a layer although a file is there), `Disabled` (why the plugin is off on this game build), `ZonesOutsideWorld`.

## Failure modes

- A game build that lacks a method BetterBakes needs: `Baked placements are switched off: this game build lacks <what>. Nothing is patched, no layer is loaded, no world is changed.` `bw_bake` answers `baked placements are switched off: ...`.
- A single soft check missing turns one feature off with a warning, for example `baked placements: ZoneSystem.InsideClearArea was not found: the layer's vegetation mask is off.` or `... WorldGenerator.GetBiomeHeight(...) was not found: the layer's ground is off.`
- A client without a graphics device (a headless box) draws nothing: `Baked placements: no graphics device on this machine, so nothing is drawn here (the server half runs).`
- Player falls through a town: the client has no layer or could not read it. Check `bw_bake info` on that client and the log line above.
- Two plugins hold the command name: `bc_bake` is left to Better Continents when it is installed; use `bw_bake`.

## Playbooks

### Put a compiled town into a new world
1. Put the compiler's `placements.bcp` into the templates: copy it to `BepInEx/config/BetterWorlds/placements.bcp`, or run
   `python3 tools/betterworlds.py --install <folder-with-placements.bcp> --target <name>` (templates).
2. Create a **new** world. The log shows `Baked placements: the new world took the templates' layer (revision N, M records).`
3. Check `bw_bake info` and `bw_bake check all`. Every client that will join needs BetterBakes at the same version.
4. A dedicated server must have the file in place **before its first start** with that world name (see `worlds-and-multiplayer.md`).

### Replace the town in a running world
1. Back up the world folder. 2. `bw_bake load <file>` (dry run), read the report, then `bw_bake load <file> confirm`.
3. Players with BetterBakes get the data-only push; check `bw_bake info` on one of them. 4. A mistake: `bw_bake undo confirm`.

### A player is kicked with "Better Baked Placements"
1. Read the kick text: missing, another version, or not BetterWorlds. 2. The player installs the same BetterBakes version as the server (the profile's
mod list). 3. There is no setting that waives it, because without the layer the player would fall through the town.
