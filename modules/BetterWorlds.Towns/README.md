# BetterWorlds.Towns

Builds small frontier towns from community blueprints and keeps hostile monsters out of them. This describes what the code does in this release.
(Earlier versions carried a "do not implement" stop-gate notice; the module was implemented, and this file replaces that notice with the facts.)

## What exists

- **Blueprint reader** (`Core/BlueprintReader.cs`): PlanBuild / Infinity Hammer `.blueprint` (`name;category;x;y;z;qx;qy;qz;qw;info;sx;sy;sz`)
  and BuildShare `.vbuild`. In a `.vbuild` the rotation comes first and the position last: 6 fields = `name qy qw x y z`,
  8 fields = `name qx qy qz qw x y z`. Pieces that float kilometres away from the rest (area-copy strays) are dropped; files are capped at 8000 pieces.
- **Layout** (`Core/TownBlueprintFitter.cs`): two rows of lots along an east-west street through the town centre; lots that would leave the
  town circle are skipped. The lot drawing on the web "Town Builder" page is only a preview of this idea, not the layout the game uses.
- **Building** (`Core/TownBuilder.cs`): optionally levels the ground under each building through the persistent `TerrainComp` (the same
  absolute, repeatable edit the Routes module uses), clears natural trees and rocks inside the footprints (never player pieces, wards or
  location contents), then creates the pieces as normal networked world objects, 40 per frame. Pieces are tagged and remembered per world
  (`towns_state.json`), so building a town with the same name again replaces the previous bake instead of doubling it.
  Chunks that are not loaded on the builder's machine cannot be levelled; the result message says how many were missed.
- **People** (`Core/TownPopulationEngine.cs`): a normal town gets two tamed (friendly) `Dverger` guards if "spawn guards" is on.
  A hostile stronghold gets a four-creature garrison (Greydwarf_Elite, Goblin or Draugr_Elite). When every garrison creature is dead, the host
  liberates the stronghold automatically (or use "Liberate now" in the Studio). No merchants are spawned: traders only exist at their own locations.
- **Sanctuary rule** (`Patches/TownSpawnsPatch.cs`): inside a liberated town's radius, hostile monsters are refused by the spawn check.
  Spawning runs on the client that owns each chunk, so every player needs this mod; the host's `towns.json` is synced to clients.
- **TerroritySmellatory** (`Core/SmellatoryTownBridge.cs`, optional): adds a circular territory to that mod's per-world file using its real key
  names (`halfX`/`halfZ`, `enterMessage`, flags `Sanctuary`, `StructureProtect`, `NoMonsterSpawns`, `Announce`, `ShowOnMap`).
  The file is edited without losing anything it already holds, a timestamped backup is kept, and an unreadable file is never overwritten.
  Only available on the host / server.

## What does NOT exist

- Real-time baking previews, unbake / undo, layer management, proxy meshes or other "zero-ZDO" building. Towns are ordinary world pieces.
- Merchants, a street or road (the street is only the gap between the rows), outer walls, per-lot height smoothing beyond the footprints.
- Automatic piece-collapse protection: blueprints placed on good ground behave like normal buildings.

## Files

| File | Where | Notes |
|---|---|---|
| `towns.json` | per world (falls back to the global template) | `{ "towns": [ { "Name" (or "TownName"), "Center", "Radius", "SpawnNPCs", "IsHostileStronghold", "IsLiberated", "StrongholdFaction" } ] }`. `Center.y == 0` means terrain height. A studio `Buildings` list is ignored. |
| `towns_state.json` | per world | Which pieces each baked town created (so it can be replaced). Written by the game, not by hand. |
