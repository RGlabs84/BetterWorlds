# Developer reference

This file is for an agent that changes BetterWorlds code: it maps the repository, describes the fourteen plugins and the module API, lists the worldgen and Harmony rules that must
not be broken, and gives the build, static-check, offline-test and packaging procedures. Read it before you edit anything under `modules/`. Config files and the multiplayer
protocol are in `worlds-and-multiplayer.md`; the HTTP API is in `live-bridge.md`; the per-module file formats are in the module references (`terrain.md`, `alt-biomes.md`, `water.md`, `bakes.md`, `oceans-weather.md`, `placement.md`).

> **Version and test status (0.12.0 — Valheim 1.0.32).** `BetterWorlds.Director` is **0.12.0** alongside preloader patcher `patcher/BetterWorlds.Compat.dll` (`0.12.0`); BetterLands, BetterOceans, BetterLocations, BetterSpawns, BetterVegetation, and BetterDungeons are `0.11.2`; BetterMountains, BetterLakes, BetterRoutes, BetterTowns, BetterWeather, BetterBakes, and BetterCaves stay `0.11.0`. `ServerSync` floor is `"0.12.0"` (`Core/Sync/BwSync.cs`). Verified on Valheim 1.0.32 (`14/14` client & server `refcheck`, `29/29` client autotest PASS on `BWShowcase`).
>
> **0.12.0 developer additions:**
> - `patcher/BetterWorlds.Compat.dll` (`patcher/CompatShims.cs`): Cecil preloader patcher adding `SoftReference<T>.get_Name` / `BinarySearchDictionary.SetValue` shims, `BetterWorldsClaims` early pole hooks, and `HeightmapBiomeWeights` (strips `InitOnly` on `Heightmap.s_tempBiomeWeights` and sets `.cctor` array size to 32 for EWD 1.86 stability).
> - `BetterWorlds.Director`: `Core/Sync/BwSync.cs` (ServerSync compiled from `libs-Tools/ServerSync.cs`), `Core/Poles/` (`PoleClaims`, `PoleFixes`, `PoleOwners`, `PoleShaderSwap`, `PoleShaderRegions`, `PoleShaderBundle`, `PoleShaderPatcher`, `PoleShaderCache`, `PoleShaderOverrides`, `ForeignPoleSwaps` — ILRepack-merged with `AssetsTools.NET` and `System.Memory`/`Buffers`/`Vectors`/`Unsafe` shims), `Core/ModCompat130.cs` (bridges EWD 1.86 `ClearAreasFromAdjacentZones` against Valheim 1.0.32 `ZoneSystem.PlaceVegetation(Vector2s)`), `API/WorldApi.cs` (v1), `WorldRegionShader.API` (v1), `BiomeApi`, and Menus v2.1 F7 Studio.
> - **Worldgen Harmony priority chain:** `BetterLands` (VeryHigh) -> `BetterMountains` (`MountainSet`, Priority 400, 5-octave alpine fBm) -> `BetterLakes` (`LakeBasinSet`, Priority 325, `CarveBasin`) -> `BetterLakes` (`RiverCarve`, Priority 320) -> `BetterOceans` (Low) -> `BiomeUpgrade` relabel (last).
>
> **The 0.11.2+ rules a developer must know** are collected in "0.11.2 rules" below: the per-world flag pattern (existing worlds never change), the hook order on the shared game
> methods, the console-command trap, Harmony 2's prefixes, the PeerInfo hold, zone generation on the server only, the worker-thread rules and deterministic builds.

## Where things live

| You want to change... | Look in |
|---|---|
| plugin entry, Harmony patch loop, console command | `modules/BetterWorlds.Director/Core/BetterWorldsDirector.cs` |
| module interfaces and base class | `modules/BetterWorlds.Director/API/` (`IBetterWorldsModule.cs`, `ILiveSyncable.cs`, `IStudioTab.cs`, `Capabilities.cs`, `WorldPalette.cs`) |
| module registry and lifecycle dispatch | `Core/ModuleRegistry.cs`, `Core/WorldLifecycle.cs` |
| per-world config, adoption, marker, blobs | `Core/WorldConfigStore.cs` |
| the world's size: geometry, edge, layout, minimap, sectors, save chunks | `Core/WorldGeometry/` (`WorldGeometry.cs`, `WorldSize.cs`, `IlConstants.cs`, `EdgePatches.cs`, `LayoutPatches.cs`, `LayoutGrid.cs`, `MinimapScale.cs`, `WorldSectors.cs`, `SectorMap.cs`, `SmallPositionPatch.cs`, `ExpandWorldCompat.cs`) |
| who may edit | `Core/StudioAuthority.cs` |
| design pipeline, cards | `Core/DesignMode.cs`, `Core/DesignDecisions.cs`, `UI/DesignNotices.cs`, `UI/DesignPanel.cs` |
| join protocol, kicks, profile | `Core/ProfileSync.cs`, `Core/JoinProtocol.cs`, `Core/JoinGate.cs` |
| admin uploads, design pushes | `Core/ProfileSync.Design.cs`, `Core/DesignUpload.cs` |
| packet transfer, cache | `Core/MapTransfer.cs`, `Core/MapTransferGame.cs`, `Core/MapCache.cs`, `Core/ServedStore.cs`, `UI/TransferOverlay.cs` |
| Live Bridge server | `Core/LiveBridgeServer.cs` (client: `tools/live-bridge/live_bridge.js`) |
| F7 Studio window, Utilities tab | `UI/WorldBuilderStudio.cs`, `UI/UtilitiesStudioTab.cs`, `Core/ShapeFillEngine.cs`, `Core/WorldLayerManager.cs`, `Core/ProjectImporter.cs` |
| terrain editing and rebuild | `Core/TerrainEditHelper.cs`, `Core/TerrainCompExtras.cs`, `Core/RebuildScheduler.cs`, `Core/BiomeGridRebuilder.cs`, `Core/BiomeGridMath.cs` |
| zone regeneration | `Core/ZoneRegenerator.cs`, `Core/ZoneRegenCore.cs`, `Core/ZoneRegenGround.cs`, `Core/ZoneRegenPatches.cs` |
| Better Continents worlds and upgrade | `Core/LegacyContinents.cs` |
| maps: big maps, tiles, fine heights, forest, heat, High Terrain, `[Maps]` | `Core/Maps/` (`MapLoader.cs`, `PngRowReader.cs`, `MapTiles.cs`, `FineHeights.cs`, `ForestLoader.cs`, `HighTerrain*.cs`, `MapCfg.cs`, `MapsConfig.cs`, `MapsConsole.cs`) |
| the map file registry (sync kind, worldgen, template, PNG roles, owner of every map) | `Core/Maps/MapFiles.cs` (`MapFiles.All`, `SkippedOnImport`: only `flatmap.png` is left there) |
| the per-world rules `maps_worldgen.json` | `Core/Maps/MapsWorldFlags.cs` (`Decide`, `ResolveForWorld`), published first by `MapsCoreModule.OnWorldConfigLoaded` (`Core/Maps/MapsCoreModule.cs:122`) |
| Better Continents' heightmap.cfg terrain keys | `Core/Maps/BcTerrainKeys.cs` (parse, ranges, `Describe`), `Core/Maps/MapCfg.cs` (`UnsupportedNotes`, the heightmap record); applied in `modules/BetterWorlds.Lands/Core/BcTerrain.cs` |
| the noise stack and presets | `modules/BetterWorlds.Lands/Core/Noise/` (`FastNoiseLite.cs`, `BcBlend.cs`, `BcNoiseSettings.cs`, `BcNoiseStack.cs`, `BcNoiseWorld.cs` with `bw_noise`) |
| heat, cold and lava maps | `Core/Maps/ColdMapData.cs`, `LavaMapData.cs`, `PaintedHazards.cs` (the painted-biome fallback); `modules/BetterWorlds.Oceans/Core/{HeatMap,ColdMap,LavaMap,CalmSea}.cs`, `Patches/{HeatMapPatch,ColdMapPatch,LavaMapPatch,DeepNorthWeatherPatch}.cs` |
| Better Continents' legends and maps | `Core/Maps/BcLegends.cs` (the one legend parser), `SpawnMapData.cs`, `VegetationMapData.cs`, `PaintMapData.cs`, `TerrainMapData.cs`, `BiomePrecisionGrid.cs`, `GroundColorPatch.cs`, `GroundPaintMapPatch.cs`, `GroundMapsModule.cs` (`bw_ground`, `bw_ground_bench`) |
| Expand World Data by name | `Core/Ewd/` (`EwdBiomes.cs` reflection, `EwdBiomeLegend.cs` = `biomemap_names.json`); `modules/BetterWorlds.Lands/Core/LandsEwd.cs`, `LandsHazards.cs` |
| the world export (`bw_export`, the Export tab, `[Export]`) | `Core/Export/` (`WorldExport*.cs`, `GameExportWorld.cs`, `ExportPngWriter.cs`, `ExportBehaviour.cs`), `UI/ExportStudioTab.cs` |
| import and the BC upgrade | `Core/ProjectImporter.cs` (`BcBiomeMapImport` inside), `Core/ProjectImportConsole.cs` (`bw_import`), `Core/LegacyContinents.cs` |
| `bw_cache` and `.bwworld` | `Core/WorldCacheFile.cs`, `Core/WorldCacheConsole.cs`, `Core/MapCache.cs` |
| Better Continents' small extras (`bw_minimap`, `bw_savepreset`, `bw_maps info`, Debug Reset Command) | `Core/BcExtrasModule.cs`, `Core/BcExtrasConsole.cs`, `Core/DesignMode.cs` |
| console output to a remote admin | `Core/ConsoleRoute.cs` (`ConsoleRoute.Output`, `SendToServer`, `ConsoleRouteCallerPatch`) |
| alt biomes (engine, options, `bw_altbiomes`) | `Core/AltBiomes/` (`AltBiomeEdits.cs`, `AltBiomeWords.cs` for the Better Continents words; the readers of `altbiomemap.*` are in `modules/BetterWorlds.Lands/Core/Alt*.cs`) |
| shared ground seams | `Core/Ground/` (`GroundPaint.cs`, `VegetationClear.cs`, `BuilderContext.cs` with `NaturalGround`, `LocationKeepOut.cs`, `LocationMaskSource.cs` (exclusion mask), `VegetationEntries.cs` (the entry tracker), `VegetationTwins.cs` (twin guard, `bw_twins`), `BcMapsGround.cs`) |
| roads | `modules/BetterWorlds.Routes/Roads/` (`RoadNet.cs`, `RoadField.cs`, `RoadSweep.cs`, `RoadConsole.cs`, `ClearBitmapSource.cs`) |
| water | `modules/BetterWorlds.Lakes/Water/` (lake bodies, streams, drain, `bw_water`) and `Rivers/` (`RiverFile.cs`, `RiverCarve.cs`) |
| baked towns | `modules/BetterWorlds.Bakes/` (`API/BakedPlacements.cs`, `Format/`, `World/`, `Server/`, `Client/`, `Commands/`) |
| hotkeys and key masking | `Core/StudioHotkeys.cs`, `Core/VanillaKeys.cs`, the `ZInput` patches in `BetterWorldsDirector.cs` |
| JSON helper | `Core/BetterJson.cs` |
| a module | `modules/BetterWorlds.<Name>/` (plugin class `Better<Name>Module.cs`) |
| web Studio, launcher, CLIs, packaging | `tools/` (`tools/pack_betterworlds.py`, `tools/betterworlds.py`, `tools/bw_targets.py` with the whitelist and the stale rules; 0.11.2: `tools/ewd.js`, `tools/bc_maps.js`, `tools/noise.js`, `tools/noise_ui.js`, `tools/presets/`, `tools/lib/{js-yaml.min.js,FastNoiseLite.js}`) |
| release folder | `hexdist/` (`manifest.json`, `README.md`, built `plugins/`) |
| audit and fix status | `AUDIT v1.1.0/audit-betterworlds-1.1.0.md`, `AUDIT v1.1.0/fix-status-1.2.0.md`, `CHANGELOG.md` |

## Architecture: the fourteen plugins

Every module is a BepInEx plugin that hard-depends on the Director (`[BepInDependency("com.wubarrk.betterworlds", HardDependency)]`) and derives from
`BetterWorldsModuleBase`. The Director discovers modules through `ModuleRegistry.RegisterModule` (called from each module's `Awake`) and a redundant assembly scan.

| Plugin (GUID suffix) | Module id | Priority | Owns | Studio tab (order) | Harmony classes |
|---|---|---|---|---|---|
| Director (`com.wubarrk.betterworlds`) | - | - | config store, lifecycle, design mode, multiplayer sync, F7 Studio shell, Utilities tab, Live Bridge, terrain helpers, biome grid, zone regeneration, Better Continents upgrade, the map core, the alt-biome engine, the ground seams | "Utilities & Layers" (5) | many (count with the static checker) |
| Lands (`.lands`) | `BetterLands` | 10 | elevation profile `lands.json`, imported `heightmap.png` + `heightmap.cfg`, `biomemap.png`, `terrain_delta.png`, world and biome brushes | "Lands & Heights" (10) | 3 |
| Mountains (`.mountains`) | `BetterMountains` | 20 | `mountains.json` ranges | "Mountains" (20) | 2 |
| Oceans (`.oceans`) | `BetterOceans` | 30 | `oceans.json` currents and tides, `oceans_worldgen.json` polar removal | "Oceans" (30) | 8 |
| Lakes (`.lakes`) | `BetterLakes` | 40 | `lakes.json` lakes (real water), `rivers.json` rivers and streams, drain, `bw_water` | "Lakes" (40), "Rivers" | 7 |
| Caves (`.caves`) | `BetterCaves` | 50 | nothing: reserved stub (`CaveHookStub`), does nothing | none | 0 |
| Routes (`.routes`) | `BetterRoutes` | 60 | `roads.json` roads built into generation, `routes.json` roads carved on load, `clearmask.clear`, `bw_roads` | "Routes" (60) | several (count with the static checker) |
| Towns (`.towns`) | `BetterTowns` | 70 | `towns.json` town circles and strongholds | "Towns" (70) | 1 |
| Locations (`.locations`) | `BetterLocations` | 80 | `better_locations_config.json` placement filters, seeding, map pins | "Locations" (80) | 2 |
| Vegetation (`.vegetation`) | `BetterVegetation` | 90 | `vegetation.json` | "Vegetation" (90) | 1 |
| Spawns (`.spawns`) | `BetterSpawns` | 100 | `better_spawns_config.json` | "Spawns" (100) | 5 |
| Weather (`.weather`) | `BetterWeather` | 110 | `weather.json`, Devastating Storms, seasons, `WeatherApi` | "Weather" (110) | several |
| Bakes (`.bakes`) | `BetterBakes` | 75 | the baked town layer `placements.bcp`, `bw_bake`, `BakedPlacements` API | "Baked" (F7) | several (see `bakes.md`) |

**The Director's own modules** (plain `IBetterWorldsModule` classes inside `BetterWorlds.Director.dll`, found by the registry's assembly scan; lower priority loads first):

| Module id | Priority | Class | What |
|---|---|---|---|
| `BetterMaps` | 5 | `Core/Maps/MapsCoreModule.cs` | `[Maps]` settings, registers every `MapFiles` row that goes to clients and `maps_worldgen.json`; resolves and publishes `MapsWorldFlags` and `BcTerrainKeys` FIRST, then the forest map and High Terrain; `bw_maps` |
| `BetterMapsGround` | 6 | `Core/Ground/BcMapsGround.cs` | the location exclusion mask, the twin guard switch, `bw_twins` |
| `BetterGroundMaps` | 7 | `Core/Maps/GroundMapsModule.cs` | paint, moss and terrain maps, biome precision, `bw_ground`, `bw_ground_bench` |
| `BetterImport` | 200 | `Core/ProjectImportConsole.cs` | `bw_import` / `bc_import` |
| `BetterExtras` | 210 | `Core/BcExtrasModule.cs` | `bw_cache`, `bw_minimap`, `bw_savepreset`, `bw_maps info`, `[DesignMode] Debug Reset Command`, the `.bwworld` seed scan at start |
| `BetterWorldsExport` | 900 | `Core/Export/WorldExportModule.cs` | `bw_export` / `bc_export`, `[Export]`, the Export tab (F7 tab order 6) |

The world modules run between them, after the maps core's 5 / 6 / 7 and before 200 / 210 / 900: Lands 10, Mountains 20, Oceans 30, Lakes 40, Caves 50, Routes 60, Towns 70, Bakes 75, Locations 80,
Dungeons 85, Vegetation 90, Spawns 100, Weather 110. So every reader of a per-world rule (`MapsWorldFlags.Current`, `BcTerrainKeys.Current`) sees it published.

**Versions.** Every module was baselined at 0.11.0 and is versioned **separately** after that: never compare or derive a module's version from the Director's. In 0.11.2:
the Director (`BetterWorldsDirector.Version`, `Core/BetterWorldsDirector.cs:23`), BetterLands, BetterOceans, BetterLocations, BetterSpawns, BetterVegetation and BetterDungeons are `0.11.2`; BetterMountains, BetterLakes,
BetterRoutes, BetterTowns, BetterWeather, BetterBakes and BetterCaves are `0.11.0`. `JoinProtocol.WorldgenVersion` is `"0.11.2"` (`Core/JoinProtocol.cs:136`) and is part of the worldgen hash, so a 0.11.1 client
and a 0.11.2 server never match. `check_plugin_versions` in `tools/pack_betterworlds.py` prints a per-module table and fails when a module's csproj and its plugin constants disagree. Do not write
`= BetterWorldsDirector.Version` into a module: each module's constant is its own literal. A version bump touches the csproj `<Version>`, the plugin class constant (`ModVersion` / `[BepInPlugin]`),
`hexdist/manifest.json` and `hexdist/README.md`; bump `WorldgenVersion` whenever the worldgen of a world could differ between the old and the new build. The `AssemblyVersion` is **pinned to 0.11.0.0** for every
`BetterWorlds.*` project (`Directory.Build.targets`; see "Deterministic builds"); the file and product versions follow `<Version>`. The product version is compared by equality only (the join check, the worldgen
hash); anything that must decide "older" or "newer" uses a format number (`configVersion`, join protocol, `FormatVersion`), because 0.11.x is numerically lower than the earlier 1.0.x and 1.1.0 releases.
Install layout: all fourteen DLLs in one folder under `BepInEx/plugins/`; since 0.11.2 the package also carries the web Studio as a `Studio/` folder beside them (never a DLL in it).

**BetterDungeons** (`modules/BetterWorlds.Dungeons`, GUID `com.wubarrk.betterworlds.dungeons`, Priority 85, `reference/dungeons.md`): the pure rules are in `Rules/` (no game types; the offline harness compiles them), the API in `Api/` (`DungeonApi`, `DungeonTypes`, `DungeonSeams`; a golden test pins the public signatures, and another mod may freeze a dll of it, so tell the owner of every public change), the game side in `Core/`, the Harmony patches in `Patches/` (two files, each patch class bound on its own), `bw_dungeon` in `Commands/`, the Studio tab in `UI/`. It reads `LocationGroups` (`@dungeons`) and `LocationApi`, and uses `ZoneRegenerator` (protection rule, `IsBusy`, `ZonesReset`) and `WorldConfigStore.RequireModuleForJoin`. It is not a worldgen module (not in `WorldgenModuleIds`). Not yet tested in game.

### Module API

Namespace `BetterWorlds.API` (in `BetterWorlds.Director.dll`). A module sets `Id` (unique, case-insensitive), `Name`, `Version`, `Priority` (lower runs first; default 100) and may switch `IsEnabled`.
A disabled module is skipped by every dispatch.

| Member | Fired by | Exactly when |
|---|---|---|
| `OnDirectorAwake()` | end of the Director's `Awake`, or at once on registration if the Director is already awake | once per session; register synced files and patches here |
| `OnWorldConfigLoaded(World)` | `WorldGenerator.Initialize(World)` **Prefix** (`Priority.First`) | profile folder resolved (and, on a client, the server's files installed), **before** the generator pregenerates; fires for the menu world too (`world.m_menu`); `WorldConfigStore.InWorld` is still false; modules run in priority order, exceptions isolated. Load all config here and publish snapshots |
| `OnWorldInit(WorldGenerator)` | `WorldGenerator.Initialize` Postfix | generator exists |
| `OnWorldLoaded()` | `ZoneSystem.Start` Postfix | world systems are up |
| `OnHeightmapRebuilt(Heightmap)` | `Heightmap.Regenerate` Postfix | per chunk; keep it cheap |
| `OnZoneGenerated(ZoneSystem, Vector3)` | `ZoneSystem.CreateLocalZones(Vector3)` Postfix, only when it created a zone | ~10 calls a second to the patch, one per real zone |
| `OnWorldUnload()` | `Game.Shutdown` **Finalizer**, `ZNet.OnDestroy` Prefix, a new world's init if the old one was never unloaded, plugin `OnDestroy` | idempotent, **reverse** priority order; reset every static, destroy everything you spawned |
| `OnGUI()` | not driven | tabs draw through `IStudioTab` |

`ILiveSyncable` (`WatchedExtensions`, `OnExternalFileChanged(relativePath, fullPath)`): called for every enabled implementer whose extensions contain the file's extension, after a watcher-detected
disk change (150 ms after the last write, not our own write, only when that path is what `ReadText` would return), a Live Bridge `sync_all`, a project import, a design update applied on a client
or an admin upload applied on the server. `relativePath` is the bare file name; read through `WorldConfigStore`.

`IStudioTab` (`TabTitle`, `TabOrder`, `DrawTab(Rect)`, `DrawSceneGizmos()`): a module that implements it is registered as a tab automatically. `DrawTab` runs inside the F7 Studio's scroll view;
`DrawSceneGizmos` runs on every IMGUI event for the selected tab. An exception disables that tab until restart or world change. Overlays: `SceneOverlayGui.DrawWorldLine / DrawWorldWireSphere / DrawWorldLabel`.

**Capability interfaces** (`ModuleRegistry.GetModule<T>() / GetModules<T>()`):

| Interface | Implemented by | Queried by |
|---|---|---|
| `ITerrainModifier` | Lands, Mountains | nothing through the registry |
| `ILakeProvider` | Lakes | Locations (`LocationFilterEngine`) |
| `IRouteDirector` | Routes | nothing |
| `ISpawnDirector` | Spawns | nothing |
| `ILocationDirector` | Locations | nothing |
| `ITownDirector` | Towns | nothing |
| `ICaveModule` | `CaveHookStub` | **reserved**: nothing calls it |
| `IWeatherDirector` | Weather (`BetterWeatherModule`: `GetWindVector`, `GetActiveWeatherOverride`, `SetWeatherOverride`, over `WeatherApi`) | nothing |
| `IOceanPhysics`, `IVegetationDirector` | nobody | **reserved**: no implementer, nothing queries them |

`WorldConfigStore` (public static) and `DesignMode` are described in `worlds-and-multiplayer.md`. The rules for a module:

1. Read configs only through `WorldConfigStore.ReadText / ReadBytes / OpenRead`, never `File.*`; a client's read is the server's copy.
2. Register the files you own in `OnDirectorAwake` with `RegisterSyncedFile(name, affectsWorldgen)`; `true` means frozen with the world, rebuilt by design mode and part of the client/server match.
3. Check `WorldConfigStore.IsRemoteClient` before acting as authority and `WorldgenLocked` before writing a worldgen file.
4. After writing a worldgen file in design mode and republishing your snapshot, call `DesignMode.NotifyWorldgenChanged(Id, files, areaXZ)` (main thread; cheap; coalesced). Do not call it for a file that arrived from the server.
5. Terrain edits go through `TerrainEditHelper.PrepareCompiler / SetVertexWorldHeight / SetVertexPaint / CommitCompiler`; a `null` compiler means "not now", not "done".
6. `BetterJson` (Newtonsoft with `ObjectCreationHandling.Replace`, Vector3/Vector2/Color/Quaternion converters, `TryDeserialize` that never throws) is the only JSON helper; Unity's `JsonUtility` drops `List<T>` of plugin classes.

### World size API

Namespace `BetterWorlds.Director.Core`, folder `modules/BetterWorlds.Director/Core/WorldGeometry/`. The engine is ported from Better Continents 10 (BC10, the user's own LGPL-2.1
fork); each ported file carries a one-line provenance comment ("Portions derived from Better Continents ..."). A world's size is a worldgen input, `world.json` (schema, clamps and the frozen
rule are in `worlds-and-multiplayer.md`, "World size").

```csharp
public sealed class WorldGeometry : IEquatable<WorldGeometry> {   // immutable; safe on worker threads
    public static readonly WorldGeometry Vanilla;                 // 10000 / 500 / scaled
    public readonly float WorldRadius, EdgeSize, TotalRadius /* = R + E */, TotalSize /* = 2 * TotalRadius */;
    public readonly bool ScaledLayout;                            // world.json Layout == "scaled"
    public readonly double LayoutRatio;                           // ScaledLayout ? WorldRadius / 10000 : 1 (exactly 1.0 whenever no layout patch applies)
    public readonly bool IsVanilla;                               // 10000 / 500
    public readonly bool WideSectors;                             // TotalRadius > 16350 (the game's 512 x 512 sectors end at about 16.4 km)
    public static WorldGeometry Create(double radius, double edge, bool scaledLayout, out string? note);   // clamps; note = one summary line or null
    public static WorldGeometry FromJson(string? json, out string? note);                                    // never throws, never logs; unreadable -> Vanilla
    public string ToJson();                                       // canonical world.json text, invariant culture, trailing newline
    public bool SameAs(WorldGeometry? other);                     // same radius, edge and layout
    public float Scaled(float vanillaMetres);                     // vanillaMetres * LayoutRatio
}
public static class WorldSize {
    public static WorldGeometry Current { get; }                  // volatile read, no allocation; Vanilla at the main menu and for the menu world
    public static event Action<WorldGeometry>? Changed;           // main thread, after the patch groups switched and Current was published
    public static void Apply(WorldGeometry g, string reason);     // main thread; idempotent; Vanilla unpatches everything. Only the Director calls it
    public static float Scale(float vanillaMetres);               // vanillaMetres * Current.LayoutRatio
    public static bool ExpandWorldSizeInstalled { get; }          // expand_world_size is installed: it lays the world out; Current says the layout is not scaled
    public static bool ExpandWorldDataInstalled { get; }          // expand_world_data is installed: it is told the size; locations are not scaled again
}
```

Rules for module code:

1. **Read the size, never a literal.** Replace every constant that means "the edge of the world" (`10000`, `10500`, `10200`, `10420`, ...) with `WorldSize.Current.WorldRadius` or `.TotalRadius`, and scale a
   distance that vanilla measures from a layout feature with `WorldSize.Scale(vanillaMetres)`. `Scale` multiplies by `LayoutRatio`, which is `1` for the `"vanilla"` layout, for a vanilla world and
   whenever Expand World Size lays the world out.
2. **On a worker thread read `Current` once into a local per call** (rule 1 of the worldgen rules below). `WorldGeometry` is immutable, so the local stays consistent.
3. **Only the Director calls `Apply`** (through `WorldSizeControl`). Modules read `Current` and may subscribe to `Changed` (main thread) to rebuild what depends on the size. `Apply` is idempotent, and
   `Apply(Vanilla)` removes every patch so a vanilla world runs the game's own code byte for byte. One info line is logged when anything switched:
   `[BetterWorlds] World size: radius R m + edge E m (scaled layout) (<reason>): sectors on (...), edge on (8/8 parts), ashlands-limit on (1/1 parts), layout on (...), minimap on (...).`
4. **When it is applied.** Host, single player and dedicated server: `WorldConfigStore.BeginWorld` reads the world's `world.json` and applies it **before** `OnWorldConfigLoaded` is dispatched
   and before the generator pregenerates; the live, still empty `ZDOMan` has its sector array re-sized before the save's ZDOs load. Remote client: `ProfileSync.Install`, as soon as the profile is accepted, before the
   server's ZDO stream. The menu and the menu world stay on `Vanilla`. A Better Continents (legacy) world is never applied. `WorldConfigStore.WorldSizeKnown` is true from the end of `BeginWorld`;
   `WorldConfigStore.ActiveGeometry` is the size the active world runs at.
5. **At the main menu `Current` is Vanilla** whatever the templates say, so code that sanitises a template there (Mountains' node clamp, Lakes' centre clamp, Lands' map warning) uses
   `WorldExtent.PlayableRadius()`: `WorldConfigStore.InWorld ? WorldSize.Current.TotalRadius : 102000` (the largest total radius `world.json` can ask for, in `BiomeGridMath.cs`).
6. **Modules' use of it** (where the old constants lived): Lands' map extent and `heightmap.cfg` defaults, the Black Forest fallback (`5000 * LayoutRatio`), Mountains' and Lakes' clamps, `BiomeGridMath` /
   `BiomeGridRebuilder` (the alt-biome grid follows `LayoutGrid.Current`), Oceans' `PolarWorldgen` rings and gaps (`LayoutValues`), the current edge fade (`DriftForce`), Weather's squall wrap, start disc and
   cell count, Locations' `WorldRadius` limit and `quantityScale`, Towns' limit, Spawns' automatic apex radius. A new module must not add a new literal.

Patch groups (each is a `PatchGroup`, patched only when its geometry is not vanilla, patched again when it changes, and unpatching only its own methods). `WorldSize.Apply` switches them in this order:

| Order | Group | What it moves | File |
|---|---|---|---|
| 100 | `sectors` | the sector array, the sector and chunk mapping, the save planning, `Utils.SmallPosition` | `WorldSectors.cs`, `SectorScheme.cs`, `SectorMap.cs`, `SectorTranspilers.cs`, `SmallPositionPatch.cs` |
| 200 | `edge` | `Ship.ApplyEdgeForce`, `Player.EdgeOfWorldKill`, the water's edge (`WaterVolume.SetupMaterial`, `EnvMan.Awake`), the wind (`EnvMan.UpdateWind`), `WaterVolume.GetWaterSurface`, `GetBiomeHeight` and `GetBaseHeight` | `EdgePatches.cs` |
| 300 | `ashlands-limit` | `WorldGenerator.GetAshlandsHeight`; it also tells Expand World Data the size, and tells it vanilla's on the way back | `EdgePatches.cs`, `ExpandWorldCompat.cs` |
| 400 | `layout` | the alt-biome grid, locations, biome bands, Ashlands and Deep North, lakes and streams (only for a `"scaled"`, non-vanilla geometry) | `LayoutPatches.cs`, `LayoutGrid.cs`, `LayoutConstants.cs` |
| 500 | `minimap` | the minimap pixel size (follows the layout) | `MinimapScale.cs` |

- Transpilers replace constants **found in the real IL** with `IlConstants` (BC10's `Constants` helper). A transpiler that cannot find the constant it expects refuses to patch (that method keeps the game's code), and
  `[BetterWorlds] World size: <method> was NOT patched for this world's size (...)` is logged as an error and kept in `WorldSize.Problems`; with Expand World Size installed it is a warning, because Expand World Size moves
  the same constants and whichever patch runs first wins. Harmony runs all of a method's transpilers again whenever any patch of that method changes, so every run reads the size of its own group, never the world
  that happens to be loaded.
- A group inside the Director's assembly (the interface and attribute are `internal`): implement `IWorldSizeGroup` in a class with a parameterless constructor, or mark a class `WorldSizeGroupHost` that holds static group fields. The one Harmony id is
  `com.wubarrk.betterworlds.geometry`; never `UnpatchAll` it.
- `Lakes`' fast `MergePoints` patch must stay bit-identical to the game and fast at about 200k points. **Do not patch `MergePoints` twice**; the layout group leaves `MergePoints` to the Lakes module.
- With Expand World Size installed the layout group stays off (see `worlds-and-multiplayer.md`).
- Sectors: three schemes (`SectorScheme`): the game's own up to a total radius of 16,350 m; BC10's **wide** map up to a total radius of 65,376 m (zones -1024 to 1023, exactly BC10's `(zone + 256) mod 2048` mapping, chunk numbering and `ChunkPortal`
  handling, so a wide Better Continents save loads unchanged); and BetterWorlds' **x16** scheme beyond (details in `worlds-and-multiplayer.md`, "Sectors and save chunks"). The array is sized per world.

## Shared seams and cross-module APIs

Modules reference the Director, never each other. Where one module reads another it binds by reflection with a soft fallback (BetterOceans reads `WeatherApi` this way).

| Seam / API | Where | What it is |
|---|---|---|
| `GroundPaint` + `IGroundPaintSource` | Director `Core/Ground/GroundPaint.cs` | one postfix on `GetBiomeHeight` (priority 350) asks every source for the paint of a 1 m cell (0 none, 1 dirt, 2 paved, 3 cultivated); order: water beds 100, roads 200, the bake layer 300. Thread rules: no Unity objects, no allocation, no logging, never throw, read an immutable snapshot. `CellPaintSource` wraps a zone-cell reader |
| `VegetationClear` + `IVegetationClearSource` / `VegetationClearSource` | Director `Core/Ground/VegetationClear.cs` | one postfix on `ZoneSystem.InsideClearArea`: `MayCoverZone`, `PrepareZone` (main thread), `Covers(wx, wz)`. Roads, the bake layer, lake beds, the Tarn clear mask and the Vegetation clear brush (`ClearBrushSource`; not registered in a BC10 legacy world) are sources |
| `NaturalGround` / `BuilderContext` | Director `Core/Ground/BuilderContext.cs` | `NaturalGround.Suspend()` lets a worker read the ground without the road and river carves; the carves return their input while `NaturalGround.Suspended` |
| `DesignMode.NotifyWorldgenChanged(module, files, areaXZ)`, `NotifyWorldgenChangedAreas(module, files, IReadOnlyList<Rect>)`, `NotifyWorldgenChangedZones(module, files, zones)` | Director `Core/DesignMode.cs` | an edit as one rectangle, as several (a river, a road network), or as zones; counted by the zones they touch |
| `WorldConfigStore.RegisterWorldBlob(name, path-or-producer, affectsWorldgen, kind)` | Director | a big blob delivered over the map back channel (the bake layer is kind `bake-layer`); `JoinProtocol.KindModules` can make a kind require a module |
| `WorldDataPush.Push(names, sourceModule, requiredModuleId)` | Director `Core/WorldDataPush.cs` | a data-only mid-session push to joined players (no terrain rebuild); returns who was queued, skipped or not ready |
| `MapsConsole.Register(name, description, run, onlyAdmin = true)`, `MapsConsole.AddWord(command, word, run, onServer)` | Director `Core/Maps/MapsConsole.cs` | a console command. `onlyAdmin: true` (the default) makes it with `onlyServer: true` and `remoteCommand: true` (`MapsConsole.Flags`, `:76`): it runs on the machine that has the world, an admin's client sends it there, and every line comes back to that admin (`ConsoleRoute`). `onlyAdmin: false` runs where it is typed. Users: `bw_pins`, `bw_zonesreset`, `bw_dungeon`, `bw_ground_bench`, `bw_noise` (admin, sent to the server); `bw_maps`, `bw_ground` (everybody, local). `AddWord` adds `bw_maps info` |
| `ConsoleRoute.Output(console, logTag)`, `ConsoleRoute.SendToServer(line)` | Director `Core/ConsoleRoute.cs` | one output for the console that asked, the log and the remote admin the server runs the command for (`ConsoleRouteCallerPatch` remembers the caller's `ZRpc` while `ZNet.InternalCommand` runs; lines go back with `ZNet.RemotePrint`). `SendToServer` is a command's own `server ...` word (`ZNet.RemoteCommand`) |
| `MapsWorldFlags.Current`, `BcTerrainKeys.Current` | Director `Core/Maps/` | the loaded world's per-world rules and terrain keys; immutable, volatile, safe on any thread; `Legacy` / `Off` at the menu, on a Better Continents world and when nothing was published |
| `EwdBiomes` | Director `Core/Ewd/EwdBiomes.cs` | Expand World Data by reflection (its `BiomeManager.TryGetBiome` / `TryGetDisplayName` / `LavaBiomes` / `GetTerrain`): `Installed`, `TryGetBiome(name, out biome)`, `TryGetName(biome, out name)`, `IsLava(biome)`, `DisplayName(biome)`, `NamesVersion` (a new object when EWD rebuilds its names); `OverrideForTests` is the offline seam |
| `MapLoader`, `MapCfg.ForWorld()`, `MapsSettings` | Director `Core/Maps/` | the one reader for big and tiled maps, the one `heightmap.cfg` parser (legacy `*.cfg` fallback), the `[Maps]` settings |
| `BakedPlacements` | BetterBakes `API/BakedPlacements.cs` | read-only layer API, see `bakes.md` |
| `WeatherApi` | BetterWeather `WeatherApi.cs` | season, storms, wind, surge; see `oceans-weather.md` |
| `LocationApi`, `LocationGroups` | BetterLocations | which default locations a world keeps, the pins the location map placed, `@crypts` / `@dungeons` sets (the planned dungeon module builds on them) |
| `WorldConfigStore.ActiveGeometry` (never null), `WorldSizeKnown` | Director | the world's geometry; `WorldSizeKnown` is true from the end of `BeginWorld` to the unload (`InWorld` is still true only after `OnWorldConfigLoaded`) |

Adding a **file that only new worlds adopt** (like `roads.json`): add it to `CanonicalTemplates` and `NewWorldsOnlyTemplates` and `DefaultWorldgenFiles` in `WorldConfigStore`, register it with `RegisterSyncedFile`, let `ProjectImporter` carry it into the templates, and add it to
`tools/bw_targets.py` (`ALLOWED_FILES`, `WORLDGEN_FILES`, and a header check if it is binary). A world that already exists must never take it from the templates.

## Worldgen rules that must not be broken

These come from the audit (H5) and the Lands/Mountains/Oceans patches. Breaking one freezes the game, desynchronises clients or corrupts saves.

1. **Threading.** `GetBiome` and `GetBiomeHeight` run on `HeightmapBuilder` worker threads (and the main thread for gameplay queries); the Director's biome-grid rebuild runs the same functions on up to 8 worker threads,
   the parallel biome-grid load (`AltBiomeWorldData.GenerateBiomePoints`, every core) and, since 0.11.2, the world export's `min(8, cores - 2)` samplers (`Core/Export/GameExportWorld.cs`) call them too, and so do
   `IsAshlands`, `IsDeepnorth`, `GetAshlandsOceanGradient`, `GetAshlandsHeight`, `GetBaseHeight` and `GetForestFactor`.
   A patch that throws kills the builder thread and the main thread then spins in `RequestTerrainSync`. Therefore: build an **immutable snapshot** on the main thread
   (`LandsWorldState`, `MountainSet`, `TerrainDeltaLayer`, `HeightmapData`, `BiomeMapData`); publish it with one `Volatile.Write` (or a `volatile` field); read it **once into a local** per patch call;
   wrap the body in try/catch that keeps `__result` and logs only the first failure; no Unity object API, no `UnityEngine.Random`, no allocation or LINQ per call, no per-call logging. Editable working copies (sliders,
   range lists, brush editors) are separate objects the patches never read. Do not republish a worldgen snapshot while `WorldgenLocked`, except when applying a design update.
2. **Never touch `HeightmapBuilder.m_toBuild`.** `RebuildScheduler` clears the builder queues once, tags builds with a configuration **epoch** (`HeightmapBuilder.Build` Prefix/Postfix on the builder thread), drops results from older epochs
   from the *ready* list only, and pokes chunks that are already built within a 6 ms frame budget. Mutating the build queue from the main thread races the builder.
3. **Hook order on the shared game methods** (the full table is "Hook order" under "0.11.2 rules" below). Harmony priorities: `First` 800, `VeryHigh` 700, `High` 600, `Normal` 400, `Low` 200,
   `Last` 0; a higher number runs first, for prefixes and postfixes alike; `[HarmonyAfter("expand_world_data")]` beats priority. Pick the slot that matches what your patch needs to see, and add it to
   that table.

4. **Tile corners keep natural labels.** `HeightmapBuilder.Build` asks `GetBiome` at the four corners of a 64 m tile (x = 64i - 32, z = 64j - 32) and blends the four *height functions* of those biomes across the tile. A biome *label* is for gameplay and
   must never choose a height function. So at a tile corner (`((x + 32) % 64) == 0` in float, exact) BetterWorlds always returns the natural label, and for any other point where a label was changed a thread-static `LabelMemo` remembers `(x, z, before, after)`
   so the following `GetBiomeHeight(label, x, z)` call (which always follows at the same position) gets the `before` label back from the prefix. `PaintedBiome` is a one-bit thread-static mark "this label is a painted pixel at (x, z)" that Lands sets and Mountains reads.
5. **Menu-world guard.** Every postfix returns at once when `__instance.m_world.m_menu` is true, and the Lands loader does not decode maps for the menu world.
6. **Better Continents guards.** At `OnWorldConfigLoaded` each module asks `LegacyContinents.Classify(world)`; Lands publishes an identity state (editors off) and re-checks in `OnWorldInit`/`OnWorldLoaded`, Mountains freezes and publishes the empty set, Lakes
   sets its legacy flag; `BiomeGridRebuilder`, `RebuildScheduler.RequestArea` and the design pipeline skip. `[General] BCLegacyMode` makes Lands and Mountains inert for that world.
7. **Determinism.** Server and clients must compute the same terrain from the same seed, synced files and algorithm version. Use pure functions of the inputs (crag noise, dither, the biome grid, the river carve, the road paint,
   the noise stack and the Mountain / Mistlands noise are; the noise reads `World.m_seed` and the seeded `m_offset3` / `m_offset4`); use `double` trig where a profile depends on it; never draw `UnityEngine.Random` in a
   worldgen hook (the vegetation map's `+Plant` widens a zone's biome mask BEFORE the game re-seeds `Random` per entry, so it shifts no other entry's rolls).
   The join check hashes the join protocol, `JoinProtocol.WorldgenVersion` (not the Director's release version) and the version/enabled state of exactly six modules (`JoinProtocol.WorldgenHash`): `BetterCaves`, `BetterLands`, `BetterMountains`, `BetterOceans`, `BetterRoutes`, `BetterLakes` (`JoinProtocol.WorldgenModuleIds`; Routes and Lakes joined in join protocol 9 because their carve changes the ground).
   A new module that shapes terrain must be added to that list. A module whose **data** a client needs to show the world (the bake layer) is required instead through `JoinProtocol.KindModules` (`bake-layer` -> `BetterBakes`), only for worlds that carry such a blob.
8. **Never delete from saves.** Do not veto `ZoneSystem.RegisterLocation` or any registration that also runs at world load (1.1.0 did, and lost saved locations). The one 0.11.2 guard there,
   `LocationMaskGuardPatch` (`Core/Ground/LocationMaskSource.cs`, the exclusion mask), acts only while a generation run is open and never on an instance with `generated` set (a saved location loading).
9. **Persistence.** Terrain edits persist through `TerrainComp`: at most +/-8 m in vanilla `m_levelDelta`, the excess in the `BW_TCX` side table; paint writes r,g,b only and preserves the alpha mask.

## 0.11.2 rules

### The per-world flag pattern: existing worlds never change

Any rule that would change the terrain, the biomes, the hazards or what is placed in a world that already exists is gated by a **per-world flag** in `maps_worldgen.json`
(`Core/Maps/MapsWorldFlags.cs`). A world created now gets every flag true; a world that existed gets them false and keeps them false. The decision table (new world, old world, remote
client, damaged file, template copy, BC upgrade) is in `worlds-and-multiplayer.md`, "maps_worldgen.json: the rules a world was created with". To add a rule:

1. Add a `bool` to `MapsWorldFlagsFile` (the JSON; a field the file does not have reads `false`) and a `readonly bool` to `MapsWorldFlags`; keep the older constructors (3- and 7-argument ones
   exist, each giving the newer flags `false`), set it `true` in `NewWorld` and in `Decide`'s new-world text, `false` in `Legacy`, and read it in `Parse`.
2. Read `MapsWorldFlags.Current.<Flag>` where the rule acts (it is published by `MapsCoreModule.OnWorldConfigLoaded` at module priority 5, before every world module). Off: behave exactly as
   the previous release, byte for byte, and log once `<file> NOT USED: this world was made before BetterWorlds 0.11.2 ...` when the world has the file or key.
3. Decide the flag for a world upgraded from Better Continents in `BcWorldPlan.WorldgenRulesJsonText` (`Core/LegacyContinents.cs:1584`): true when Better Continents did the same thing and the
   exported heights do not already contain it.
4. Never make `maps_worldgen.json` a template (`WorldConfigStore.TemplateNames` removes it, `:1232`), never let it alone mark a world worldgen-active (`ProfileSync.AloneNoWorldgen`, `:185-187`),
   never install it from a tool (`tools/bw_targets.py` `READ_ONLY_FILES`).
5. Test `Decide` with an older file (the new field missing reads `false`) and with no file on an old world.
6. Bump `JoinProtocol.WorldgenVersion` when new worlds generate differently.

Not gated (deliberately): `heatmap.png` and `coldmap.png` apply in any world that has them (they only exist when somebody put them in a world), the Ashlands water tint (runtime colour), the forest map.

### Hook order on the shared game methods

Run order, first to last. Priorities: `First` 800, `VeryHigh` 700, `High` 600, `Normal` 400, `Low` 200, `Last` 0; higher runs first; `[HarmonyAfter("expand_world_data")]` (EWD's GUID and
Harmony id) beats priority. EWD's own patches are at the default `Normal`. Pointers are `modules/...` paths; "dynamic" means patched at world load only for the worlds that need it.

| Method | Prefixes | Transpilers | Postfixes |
|:--|:--|:--|:--|
| `WorldGenerator.GetBiomeHeight` | Mountains label undo (`First`, `Mountains/Core/MountainPatches.cs:47`); Lands label undo (`VeryHigh`, `Lands/Core/LandsPatches.cs:43`); EWD `BiomeHeight.Prefix` (`Normal`: biome := its terrain) | `EdgePatches` (ocean floor past the heights' edge, `Director/Core/WorldGeometry/EdgePatches.cs:40`) | Lands heightmap + Better Continents path (`BcHeights`) + profile (`VeryHigh`, `LandsPatches.cs:56`); Mountains ranges (`High`, `MountainPatches.cs:60`); EWD altitude / lava / territory (`Normal`); Lands delta (`Normal`, `LandsPatches.cs:87`; tie with EWD by load order, as in 0.11.1); paint and moss maps (390, after EWD, `Director/Core/Maps/GroundPaintMapPatch.cs:28-29`); `GroundPaint` roads / bake / lake beds (350, `Director/Core/Ground/GroundPaint.cs:262`); rivers (320, `Lakes/Rivers/RiverPatches.cs:32`); road carve (300, `Routes/Roads/RoadField.cs:221`); polar removal (`Low`, `Oceans/Patches/WorldGenPolarPatch.cs:74`); Bakes ground (`Last`, after EWD, dynamic, `Bakes/Server/BakedGround.cs:50-51`) |
| `WorldGenerator.GetBaseHeight` | Better Continents V3 base (`BcTerrainPatches`, own Harmony id `com.wubarrk.betterworlds.lands.bc`, dynamic: only Override-All-off or noise-only worlds, `Lands/Core/BcTerrain.cs:424-425`) | `EdgePatches` (`HeightsSize`, `EdgePatches.cs:41`) | the same class's alpha blend (Heightmap Alpha) |
| `WorldGenerator.GetBiome(float,float,float,bool)` | EWD's | `LayoutPatches` (scaled layout, `Director/Core/WorldGeometry/LayoutPatches.cs:83`) | Lands biome map + label (`VeryHigh`, `LandsPatches.cs:117`); Mountains corridor label (`High`, `MountainPatches.cs:87`); polar removal (`Low`, `WorldGenPolarPatch.cs:24`) |
| `WorldGenerator.IsAshlands` | EWD (`Normal`); `HeatMapPatch` (`VeryHigh`, after EWD; returns false when `!__runOriginal && !HazardsFollowBiomeMap`, `Oceans/Patches/HeatMapPatch.cs:28-36`) | `LayoutPatches` (`:85`) | polar removal (`WorldGenPolarPatch.cs:122`) |
| `WorldGenerator.GetAshlandsOceanGradient` | EWD; `HeatMapPatch` (`VeryHigh`, after EWD, `HeatMapPatch.cs:56-64`) | `LayoutPatches` (`:86`) | polar removal (`WorldGenPolarPatch.cs:147`) |
| `WorldGenerator.IsDeepnorth` | `ColdMapPatch` (`VeryHigh`, after EWD (EWD has none), same `__runOriginal` rule, `Oceans/Patches/ColdMapPatch.cs:19-27`) | `LayoutPatches` (`:89`) | polar removal (`WorldGenPolarPatch.cs:134`) |
| `WorldGenerator.GetAshlandsHeight` | | EWD's; `EdgePatches` (`:110`); `LayoutPatches` (`:87`) | ground paint on the Ashlands (`High`, `GroundPaintMapPatch.cs:52-57`); `LavaMapPatch` (`Normal`, `Oceans/Patches/LavaMapPatch.cs:19-21`): the lava wins |
| `WorldGenerator.AddRivers`, `CreateAshlandsGap`, `CreateDeepNorthGap` | `BcTerrainPatches` (dynamic, Override All off: `Rivers = false`, a gap key false, `BcTerrain.cs:426-431`); EWD's own gap prefixes (both answer 1, so they agree) | `LayoutPatches` on the two gaps (`:88`, `:90`) | |
| `WorldGenerator.DeepNorthWaveFade` | `CalmSea` (own Harmony id `com.wubarrk.betterworlds.oceans.calmsea`, dynamic: only while a world with `oceans_worldgen.json` `DeepNorthCalmSea: true` is loaded, `Oceans/Core/CalmSea.cs`) | | |
| `EnvMan.UpdateEnvironment`, `EnvMan.GetBiome` | | `DeepNorthWeatherPatch` (`Last`, after Better Continents' Harmony id; asks `IsDeepnorth` at the camera's x, z while a cold map or the painted fallback drives it, `Oceans/Patches/DeepNorthWeatherPatch.cs:51-61`) | |
| `Heightmap.GetBiomeColor(float,float)` | EWD territory colour (`Normal`); `GroundColorPatch` (after EWD: terrain map, then biome precision; `__runOriginal` keeps EWD's territory colour, `Director/Core/Maps/GroundColorPatch.cs:20-33`) | | |
| `Heightmap.GetBiome(Vector3,float,bool)` / `Heightmap.HaveBiome` | biome precision (`GroundColorPatch.cs:92-97`) | | `HaveBiome` precision postfix (only widens, `:122-127`); EWD's `GetBiomeHM` postfix still runs |
| `HeightmapBuilder.Build` | `RebuildScheduler` epoch (`Director/Core/BetterWorldsDirector.cs:596-599`); `BuilderContext` (`Director/Core/Ground/BuilderContext.cs:66-69`) | | `RebuildScheduler` redo (`BetterWorldsDirector.cs:604`); biome precision grid (`Low`, after the redo, `GroundColorPatch.cs:147-151`); `BuilderContext` finalizer runs after both |
| `ZoneSystem.PlaceVegetation` | EWD (adjacent clear areas); `PlaceVegetationPrepare` (`Director/Core/Ground/VegetationClear.cs:217-220`); `VegetationEntryPatch` (`Director/Core/Ground/VegetationEntries.cs:273-276`); Vegetation density and `+Plant` (`Vegetation/Patches/ZoneVegetationPatch.cs:16-35`) | EWD's `SetVeg` and BetterWorlds' `Track`, both inserted before the first `ldfld m_enable` (they chain in either order; neither consumes `Random`) | finalizers: `VegetationEntryPatch` (`:284`), `ZoneVegetationPatch` (`:138`, restores the biome masks) |
| `ZoneSystem.InsideClearArea` | EWD `OverrideClearAreaCheck` (dynamic) | | Bakes (dynamic, default priority, `Bakes/Server/BakedVegetation.cs:35-38`); `InsideClearAreaPatch` (`Last`: the position sources, then the vegetation map's `-Plant` / `none`, then the twin guard, `VegetationClear.cs:234-241`) |
| `ZoneSystem.RegisterLocation` | `LocationMaskGuardPatch` (exclusion mask; only while a generation run is open, never on `generated`, `Director/Core/Ground/LocationMaskSource.cs:235-246`) | | |

What this order guarantees (Better Continents 10's own order): heights (Lands, the BC keys and noise) before EWD's altitude rules; the paint map after EWD and before roads, the bake layer and lake beds
(which paint over it); on the Ashlands the paint first, then the lava; polar removal and the bake layer last. The Mountain / Mistlands noise is added once (Override All on only); the centre clamp
once (`TryV3`); the rim drop once; the BC upgrade's `BcTerrainKeys: false` keeps an export's heights from being shaped twice.

### The BiomeUpgrade host adapter (0.11.5): `Core/BiomeHost/`

`BuBridge` is the one class other code calls; it names no BiomeUpgrade type, so it loads without the plugin. `BuHost.cs` (`#if HAS_BIOMEUPGRADE`) is the only file that does, reached through one `NoInlining`
method that runs only when `wubarrk.biomeupgrade` is in the chainloader. Pure parts (`BuStateFile`, `BuRules`, `BuBackup`) are tested offline by `tools/test-harness/biomeupgrade`. Rules that bit: never create a
world's profile folder from outside `BeginWorld` (a folder's absence is how a world is known to be new); the order of the `GetBiome` postfixes (Lands VeryHigh, Mountains High, Oceans Low, BiomeUpgrade Last) is a tested
contract, do not change a priority without running the harness; a gated painted biome must stay inert on legacy ground and during `Pregenerate`. See `docs/BIOMEUPGRADE.md`.

### Harmony 2: every prefix and postfix runs

In Harmony 2 a prefix that returns `false` skips **the original only**: every other prefix still runs (unless it reads `bool __runOriginal`) and **every postfix runs**. So:
- A prefix that answers for the game (`HeatMapPatch`, `ColdMapPatch`) reads `__runOriginal`: when an earlier prefix (EWD's) already answered, it keeps that answer on a world made before 0.11.2
  (`if (!__runOriginal && !MapsWorldFlags.Current.HazardsFollowBiomeMap) return false;`) and overrides it only on a new world.
- `[HarmonyAfter(...)]` decides who writes last; the last writer of `__result` wins.
- A prefix returning false can never "hold" a call to replay it later: the postfixes run on the held call and again on the replay (the PeerInfo hold below).

### The console-command trap (Valheim 1.0.17 to 1.0.20, `Terminal.ConsoleCommand`)

- The `ConsoleEventFailable` constructor sets `OnlyServer = onlyServer || onlyAdmin`; the **void `ConsoleEvent` constructor does not** (`OnlyServer = onlyServer`; decompile `Terminal.cs:134-167`).
  `onlyAdmin` alone is never checked by `IsValid`.
- `Terminal.TryRunCommand` runs a command when `IsValid`; otherwise, if `RemoteCommand` and this machine is a client, it sends the line with `ZNet.RemoteCommand`; otherwise it prints
  `'<command>' is not valid in the current context.` (`Terminal.cs` `TryRunCommand`). So the game forwards a remote command **only when it is not valid on the client**. A command made with the
  void constructor and `onlyAdmin: true` but `onlyServer: false` is valid on a client and runs there; it never reaches the server.
- `OnlyServer` is valid only where `ZNet.instance` exists and `IsServer()`: it is invalid at the **main menu** too.
- The server's `ZNet.RPC_RemoteCommand` checks `adminlist.txt` (`You are not admin` otherwise) and runs the line in its console (`ZNet.InternalCommand` -> `Console.instance.TryRunCommand`).
  BetterWorlds' `ConsoleRouteCallerPatch` remembers the caller's `ZRpc` there, so `ConsoleRoute.Output` sends every line back with `ZNet.RemotePrint`.
- **Rules:** a command that only makes sense where the world is: `onlyServer: true` + `remoteCommand: true` (`MapsConsole.Register` with `onlyAdmin: true`; the Director harness scans every module's
  source for a `remoteCommand: true` command without `onlyServer: true`). A command that must ALSO work at the main menu: `onlyServer: false`, `remoteCommand: false`, and forward a client's line itself
  with `ZNet.RemoteCommand` (`ConsoleRoute.SendToServer`): `bw_import` (every verb but `help`, on any client), and the `server ...` words of `bw_cache`, `bw_export`, `bw_bake`, `bw_twins`, plus
  `bw_altbiomes rebuild`. Answer through `ConsoleRoute.Output` (or the command's own caller patch: `bw_import`, `bw_export`, `bw_twins`, `bw_bake` have one, each a `ZNet.InternalCommand` prefix +
  finalizer) so the lines reach the admin.

### The PeerInfo hold (`ZRpc.Register<ZPackage>`)

The server holds a joining client's PeerInfo while it delivers the world data, by **wrapping the handler** ZNet registers for `"PeerInfo"` on each connection: a prefix on `ZRpc.Register<ZPackage>(string,
Action<ZRpc, ZPackage>)` replaces `f` with `ProfileSync.OnPeerInfo(..., () => vanilla(rpc, pkg))` (`Core/BetterWorldsDirector.cs` `Patch_ZRpc_Register_PeerInfo`). `ZNet.RPC_PeerInfo`, with every
other mod's prefixes and postfixes, then runs **once**, on the release. Never hold it with a `RPC_PeerInfo` prefix that returns false: ServerSync's prefix wraps the socket and its postfix unwraps it on the
held call, and the replay then crashes in the Steam session-ticket check (0.11.0's lock-out on a 73-mod server, fixed in 0.11.1). Facts and evidence: `libs-Tools/PEERINFO-HOLD-AND-SERVERSYNC-FACTS.md`.
The client side keeps a `Priority.First` `RPC_PeerInfo` prefix that only skips a PeerInfo after a refused profile (`ProfileSync.ShouldSkipPeerInfo`).

### Zone generation runs on the server only

`ZoneSystem.PokeLocalZone` gives a client `SpawnMode.Client` (`!ZNet.instance.IsServer() || IsZoneGenerated ? SpawnMode.Client : SpawnMode.Full`, decompile `ZoneSystem.cs:1277`), and vegetation is
placed only in `Full` / `Ghost` (`:1335`). So `PlaceVegetation`, `InsideClearArea` for vegetation, the vegetation map, the twin guard and the location generator run on the machine that runs the world;
their files can be server-only (`vegetationmap.png/.txt`, `no_spawns_mask.png`, `locationmap.png/.txt`). Terrain (`GetBiomeHeight`, the ground paint, biome precision) and creature spawning
(the zone owner, a client) run on every machine: those files go to clients (`spawnmap.png`, `paintmap.png`, ...).

### Worker-thread rules (what 0.11.2 added)

- Every new worldgen hook (the BC height path, `BcTerrainPatches`, the noise stack, the paint / moss / terrain maps, the heat / cold / lava patches, the painted-biome fallback, `EwdBiomes.IsLava`)
  reads one immutable snapshot once per call (`Volatile.Read`), allocates nothing, touches no `UnityEngine.Object`, `Transform` or `Time`, and never throws (try/catch + a failure latch).
- **Never call `WorldGenerator.GetBiome` from `IsAshlands` / `IsDeepnorth`**: vanilla `GetBiome` calls `IsAshlands`, which re-enters, and the `StackOverflowException` kills the game with no log.
  `PaintedHazards` reads the biome map directly and has a `[ThreadStatic]` re-entry guard.
- Big maps are decoded on workers and **published only when complete**; the first use waits (`BcMapSlot`, `GroundMapsModule`), so generation never sees half a map.
- A builder-thread grid (biome precision) is built per build, not per vertex; its shared table is under a lock; its memo is per thread.
- Main thread only: the alt-biome class walk, location records, EWD's name tables, file opening, settings, `Heightmap.GetBiomeColor` (asked only by the main thread's `RebuildRenderMesh`).

### Deterministic builds (anti-cheat whitelists)

Servers with an anti-cheat DLL whitelist (AzuAntiCheat) must re-whitelist every DLL whose bytes change. Since 0.11.2 a module whose code did not change keeps its md5:
- `Directory.Build.props`: `Deterministic` true; `PathMap` `$(MSBuildThisFileDirectory)=/_/` (a build in another folder or from the source zip gives the same bytes, no local path ships);
  no source-revision stamp, no source-control queries, no SourceLink; `NuGetAudit` false (no network on restore); Release `DebugType none` (a portable PDB lists the MVID of every referenced assembly and the
  DLL carries the PDB's checksum, so any Director change used to change all 13 modules).
- `Directory.Build.targets`: `AssemblyVersion` pinned to `0.11.0.0` for every `BetterWorlds.*` project (each module records the AssemblyVersion of the Director it references, so a Director bump used to
  change all 14 DLLs); `FileVersion` = `<Version>`. Nothing reads the AssemblyVersion (BepInEx checks `[BepInPlugin]`, Mono binds unsigned assemblies by name, the launcher reads the product version).
  Change the pin only on purpose: it changes every DLL once.
- Proof (offline): two `-t:Rebuild`s give 14/14 equal md5; the same source in another folder too; a Director-only `<Version>` bump changes only the Director's md5.

## Harmony conventions

- **One class at a time.** The Director calls `harmony.CreateClassProcessor(t).Patch()` for every type that has `[HarmonyPatch]`, each inside its own try/catch; a failure logs `Director patch <Name> could not be applied: <reason>` and
  the rest still apply. Modules do the same (`harmony.PatchAll(typeof(Patch_X))` per class with a status string).
- **Parameter-name binding.** Harmony binds patch parameters by name: `__instance`, `__result`, `___field` (three underscores = a field), `__0`/`__1` (positional), or the target's own parameter names. A wrong name fails at patch time
  (or silently skips a feature if the patch has its own class). Use `__0` when a name may change. The Director patches `HeightmapBuilder.Build` with `__0`.
- **Prefer a Finalizer where the original must finish first** (`Game.Shutdown` saves the player and world; modules must not clear state before that).
- **Priorities used by the Director:** `Priority.First` on the `WorldGenerator.Initialize(World)` prefix (config before any other mod), on the `ZNet.RPC_PeerInfo` prefix (other mods' prefixes then run once, on release of a held join) and on the
  `ZNet.SetServer` prefix of `LegacyContinents.Patches`. Everything else is default.
- **Cheap postfixes.** The six `ZInput` postfixes run dozens of times a frame: return after one comparison in the common case.
- **Keep patch bodies in try/catch** if they can run on a worker thread (rule 1).

### Static patch checker (not in the repository; recreate it)

On the Linux development machine Harmony's native detour stage fails by default (`Unable to load shared library /tmp/mm-exhelper.so...`) *before* it validates parameter names, so "applying" the patches proves nothing. The cause is glibc 2.41+
refusing MonoMod's helper library (it asks for an executable stack). With `GLIBC_TUNABLES=glibc.rtld.execstack=2 dotnet ...` Harmony really patches, unpatches and returns `PatchProcessor.GetOriginalInstructions`, which is how the world-size
transpilers were proved on the real IL. A small net8 console program does the validation itself:

1. Reference HarmonyX 2.13.0 and the same `libs-Tools` game assemblies; load the Director DLL first, then every `modules/*/bin/Release/net4.8/*.dll`, with an `AssemblyResolve` that finds sibling module DLLs and `steamworks.net`.
2. For each type with `[HarmonyPatch]` (class or method level) take its patch methods (`Prefix`, `Postfix`, `Finalizer`, `Transpiler`, or attribute-marked). Merge the `HarmonyMethod` info of the class and method attributes (declaring type, method name, argument types, method type). Skip patches that use `TargetMethod()`.
3. Resolve the target with `AccessTools.Method` / `Constructor`; report a missing method.
4. For each patch parameter: `__instance` (error if the target is static), `__result` (error if it returns void), `__state`/`__originalMethod`/`__args`/`__runOriginal`/`__exception`/`__resultRef` (skip), `___name` (field or property must exist on the declaring type), `__N` (N < parameter count), otherwise the **name must equal a parameter of the target** and the types must be assignable (ref/out unwrapped).
5. Print `BIND  <module> :: <type> -> <problem>` per problem. Optionally also try `CreateClassProcessor(t).Patch()` and print `OK`/`FAIL`; on this machine every FAIL is the native-detour error. **Success = zero `BIND` lines.**

Last run of the parameter-name check (the fix round before the version rename, before the large-world work): 56 patch classes (Director 32, Oceans 8, Spawns 5, Lands 3, Locations 2, Mountains 2, Lakes 1, Towns 1, Vegetation 1, Weather 1), 0 `BIND` lines. Re-run it after any patch change.
0.11.2's new patch classes (among them `HeatMapPatch`, `ColdMapPatch`, `LavaMapPatch`, `DeepNorthWeatherPatch`, `GroundPaintMapPatch`, `GroundColorPatch`, `BiomePrecisionBuildPatch`, `VegetationEntryPatch`,
`LocationMaskGuardPatch`, `ConsoleRouteCallerPatch`, `BcExtrasTerminalPatch`, `PlacementReportPatch`) are checked by the release's final verification run (`pt2` binding, `realpatch`) on the 1.0.17 and 1.0.20
client and server builds; the dynamic ones (`BcTerrainPatches`, `CalmSea`) only when they are applied.

**Applying patches for real (`GLIBC_TUNABLES=glibc.rtld.execstack=2`).** The earlier verification applied every patch alone in its own process, each against an identity transpiler as the control: 99 patches = 63 `[HarmonyPatch]` classes + 36 world-size
parts (25 `PatchGroup` parts of the edge, ashlands-limit, layout and minimap groups, and the 11 sector hooks). On the 1.0.17 client 76 applied, 23 failed only for the environment, 0 for a real reason; on the 1.0.17 server 77 / 22 / 0; the newer Steam
client and server gave the same split. Every environment failure is one thing: .NET 8's JIT cannot compile a method that calls a Unity engine function (`ECall methods must be packaged into a system module`), and the identity control fails the same way;
Mono in the game has no such limit. Rules for such a harness: HarmonyX 2.13.0 patches (2.9.0, which BepInEx ships, crashes in MonoMod on .NET 8 and is only good for `GetOriginalInstructions`); a failed patch stays registered and breaks later patches
of the same method, so prove each in a process of its own; `PatchProcessor.AddTranspiler` keeps one transpiler per processor call, so wrap several in one to see the output; the transpiled IL of the layout and edge groups was proved on the real IL of the
client and server builds instead (thousands of checks per build).

## Build

From the repository root:

```bash
dotnet build BetterWorlds.sln -c Release -nologo -nodeReuse:false -p:UseSharedCompilation=false
```

- All projects target `net4.8`, C# `LangVersion preview`, nullable enabled (`Directory.Build.props`). References come from the `libs-Tools` folder beside the repository (override with `-p:LibsToolsDir=<path>`): BepInEx, 0Harmony,
  UnityEngine modules, Newtonsoft.Json and the Valheim assemblies `assembly_valheim`, `assembly_utils`, `assembly_guiutils`, **publicized** by `BepInEx.AssemblyPublicizer.MSBuild` 0.4.1 so private game members compile. The Director also references
  `steamworks.net.dll` and `Splatform.dll`.
- Output: `modules/<Project>/bin/Release/net4.8/BetterWorlds.<Name>.dll`. Success prints `Build succeeded.` with 0 warnings and 0 errors.
- `-nodeReuse:false` and `UseSharedCompilation=false` keep concurrent or repeated builds from holding build servers and stale compilers. If several agents or processes build in the same checkout, serialise them (the 0.11.0 work used a `flock` wrapper); two simultaneous
  builds in one checkout can collide in the same `obj` folders.
- A version bump touches `<Version>` in each csproj, the plugin class constants, `hexdist/manifest.json` and `hexdist/README.md`. Add a new module to `MODULES` in `tools/pack_betterworlds.py` (BetterBakes and BetterDungeons are in it).

## Verify a change

### Offline (no game)

1. Build the solution (above): 0 errors, 0 warnings.
2. Run the static patch checker: 0 `BIND` lines.
3. Run or extend an **offline harness**. The Director csproj contains `<InternalsVisibleTo Include="Harness" />`, so a net8 console project whose assembly is named `Harness` and that references the built
   `BetterWorlds.Director.dll` plus the Valheim/Unity DLLs can drive the internals: the join transfer, the design pipeline, uploads, PNG validation, the config store. The earlier harness (451 checks) used a simulated two-ended wire (a flight queue whose size is the
   "socket send queue", a scheduler that steps every coroutine per tick) and replaced the game with seams: `DesignMode.Clock/BiomeStep/BiomeProgress/BiomeReady/TerrainStep/TerrainBusy/RegenStep/PushStep/PreviewStep`,
   `ProfileSync.Clock/StartRoutine/LinkFactory/AdminLink/IsLeaving/IsServerNow/AdminCheckOverride/PeerReadyOverride/CrossplayPeerOverride/CrossplayVerifiedOverride/CrossplayAdminsOverride`, `WorldConfigStore.LegacyClassifier`,
   `MapCache.FreeSpaceProvider/PidAlive/DefaultDirectory`, `StreamSlots.MaxConcurrent/Reset`, `ServerJoin.MaxJoinBytes`, `StudioAuthority.TestOverride`. The harness sources were never committed (they lived in a session scratchpad), so recreate or extend
   one when you change that code. Pure files (`LandsProfile`, `MountainSet`, `TerrainDeltaLayer`, `BiomeGridMath`, ...) are written Unity-free so harnesses can compile them.
4. Repo tools that need no game: `tools/mountain-builder/mountain_cli.py validate`, `tools/lake-designer/lake_cli.py info`, the Studio pages, `python3 tools/pack_betterworlds.py <version> --check`.
5. **World-size changes** (anything under `Core/WorldGeometry/`, or a module that reads `WorldSize.Current`) need these on top of 1 to 4:
    - Build: 0 warnings, 0 errors. Static patch checker: 0 `BIND` lines, **including every new transpiler target**, checked against the Valheim 1.0.17 decompile.
    - An offline harness that finds each replaced constant in the real IL (and refuses when the IL differs), checks the polar ring parity between the Studio preview and the C# maths,
      the clamps, the frozen-file rule (a write to a world's `world.json` is refused in design mode and with the session unlock), the client ordering (size applied before the first ZDO is
      filed), the Studio export and the launcher refusal.
    - Sector and save-chunk proofs, as BC10's `tools/sector-tests` do: index and chunk round trips, no collision with `ChunkPortal`, and save, load and merge planning through the game's real `ZDOMan` code
      paths, for the BC10-compatible `wide` scheme (up to a total radius of 65,376 m) and for `x16` beyond it, plus a wide Better Continents save loading unchanged.
    - Say plainly that none of it has run in game.

### What only the game can confirm

Worlds larger than vanilla: that every patch group applies on the game build, that a big world starts in a sensible time, memory at 32 MB and beyond for the sector array, float precision (about 8 mm) past 65 km
for movement, physics and building, and saves round-tripping through the sector and chunk schemes. Join and transfer on real Steam and PlayFab sockets; the design pipeline's rebuilds, zone regeneration and cards; admin uploads; the F7 Studio, aim mode and key masking; terrain, biome and water results; weather; the Better Continents upgrade through BC10's exporter; that Harmony patches
actually apply on the game build. In-game checks for a new world: the log shows `[BetterWorlds] Director Harmony patches applied successfully (<n>).`, `[BetterLands] World '<name>': profile: ...; heightmap: ...; biomemap: ...; terrain delta: ...`,
`[BetterMountains] World '<name>': mountains.json loaded, <n> range(s).`, `[BetterLakes] World '<name>': <n> lake(s).`

0.11.2 adds, all untested in game: the dynamic patches (`BcTerrainPatches` on `GetBaseHeight` / `AddRivers` / the gaps, `CalmSea`, the edge split's re-patch through its `variant`), the
`PlaceVegetation` transpiler beside EWD's, biome precision's cost (`bw_ground_bench`), the heat / cold / lava maps with and without EWD, EWD biomes by name across a join, the world export at 16384 px on a
dedicated server, `bw_import` and `bw_cache` from an admin's client, the Studio's painters against the game's readers. For a new 0.11.2 world look for
`[Maps] World '<name>': saved its worldgen rules into its profile (... ) (new world).` and `[Maps] World '<name>': Better Continents terrain keys: ...`.

## Packaging

`tools/pack_betterworlds.py` builds the Thunderstore-style release zip `hexdist/BetterWorlds-v<version>-hexium.zip` from `hexdist/` and the built DLLs:

```bash
python3 tools/pack_betterworlds.py <version> --check
```

- **Run `--check` only, unless the user asks you to create a package.** `--check` validates the manifest, the files and DLL freshness, prints the DLL list with sizes and hashes, and writes nothing. The real run writes the zip (`--force` replaces an existing zip of the same version; `--include-guides` adds the PDFs; `--copy-to DIR` copies the zip into an existing directory).
- It requires: `hexdist/manifest.json` `version_number` equal to the argument; `CHANGELOG.md` containing `## [<version>]`; `hexdist/README.md` mentioning the version; a 256 x 256 `icon.png`; every module DLL in the packer's `MODULES` list in `modules/*/bin/Release/net4.8/` not older than the newest `.cs` file (build first).
- Any failure prints `PACK FAILED: ...` and exits 1. `Newtonsoft.Json.dll` is never bundled (the manifest depends on JsonDotNET 13.0.4). The packer requires the `## [<version>]` heading in `CHANGELOG.md` but does not create it.

## Playbooks

### Add a synced worldgen file to a module

1. Choose a plain file name; add a constant in the module. In `OnDirectorAwake` call `WorldConfigStore.RegisterSyncedFile("<name>", affectsWorldgen: true)` (false for runtime-only settings).
2. In `OnWorldConfigLoaded` read it with `WorldConfigStore.ReadText`, parse with `BetterJson.TryDeserialize` (keep the last good config on failure) and publish one immutable snapshot with a single volatile write.
3. Implement `ILiveSyncable` (`WatchedExtensions` includes the extension). In `OnExternalFileChanged` ignore the call when `WorldConfigStore.WorldgenLocked`; otherwise re-read, republish, and, if the edit was made on this machine and `DesignMode.CanEdit`,
   call `DesignMode.NotifyWorldgenChanged(Id, new[] { "<name>" }, rect)` with the smallest changed rectangle.
4. If the file changes what terrain a client generates, add the module id to `JoinProtocol.WorldgenModuleIds` (Director change) and rebuild both sides.
5. Verify: build; checker 0 `BIND`; start a new world after placing a template in `BepInEx/config/BetterWorlds/`: the world folder gets the file (copied at creation); with design mode on, edit the file in the world folder and watch F7 > Utilities & Layers > `Last result`;
   join from a second game and confirm `Sent profile (...)` on the server. Pitfalls: forgetting `affectsWorldgen: true` makes the file a runtime file (pushed live, not rebuilt); announcing a change that arrived from the server; reading the config inside the patch.

### Patch a worldgen function safely

1. Write the patch class with parameter names that exist on the target; wrap the body in try/catch; read the snapshot once into a local; set the priority from the table above so your postfix runs where you intend.
2. Respect the tile-corner rule if you change a biome label (return the natural label when `((x + 32) % 64) == 0`) and keep the label memo pattern.
3. Return immediately for the menu world and for a Better Continents world.
4. Verify: build; run the static checker; harness the pure part; in game, compare terrain on a test world before and after and watch the log for a first-failure line from your patch.

### Update after a Valheim game update

1. Replace the `libs-Tools` assemblies; rebuild the solution (compile errors name moved members).
2. Run the static checker: every `BIND` line names a patch whose target or parameter changed; fix by name or use `__N`.
3. Start the game once and read the Director's summary line: a changed target shows as `Director patch <Name> could not be applied` while the others still apply.
4. Re-run the offline harness; re-check the in-game list above.

### Prepare a release without publishing it

1. Build the solution; confirm 0 warnings and 0 errors; run the checker and the harness.
2. Confirm `hexdist/manifest.json`, `hexdist/README.md` and `CHANGELOG.md` carry the version.
3. Run `python3 tools/pack_betterworlds.py <version> --check` and read every line. Stop there unless the user asked for the zip.
