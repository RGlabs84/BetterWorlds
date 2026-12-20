# BetterWorlds as a host of BiomeUpgrade (0.11.5, working tree, not published)

BiomeUpgrade (`wubarrk.biomeupgrade`, `~/WubarrkCODING/BiomeUpgrade/DESIGN.md`) adds a custom Expand World Data (EWD) biome, first MonkeyMagicMan's **The Wastes** (`wastes`),
to a NEW world or to a world that is already played, without changing the ground that was explored. BetterWorlds (BW) is one of its **host adapters** (DESIGN.md sections 4 and 7).
This page is what the BW side does, the game and source facts it rests on (file:line, checked 2026-11-24 against BW 0.11.4's source and the 1.0.21 decompile), what was tested, and what was not.

Every check below ends PASS, FAIL or NOT ASSESSED, with its denominator. The harness is `tools/test-harness/biomeupgrade` (run with `run.sh`); its result file is `docs/BIOMEUPGRADE-RESULTS.txt`.

## 1. Does BetterWorlds adopt a "legacy" world (a save with no BW profile)?

**Yes, once, by default, and only part of what a new world takes.** The two earlier notes were each half right.

| Note | Says | Verdict |
|---|---|---|
| `libs-Tools/BETTERWORLDS-STUDIO-AND-C-SHARP-FACTS.md` section 2 | "A legacy world (save DB exists, no profile folder) also adopts once, and logs a warning." | **Right.** |
| `libs-Tools/BETTERWORLDS-DEDICATED-WORLD-CUTOVER-FACTS.md` section 1 | "Only a NEW world adopts [the templates]; a world made earlier keeps its own folder." | Right for a world that **already has** a profile folder, and for the world's size, roads and rivers. **Wrong for a save with no profile folder**, which adopts the other templates. |

What the code does (`modules/BetterWorlds.Director/Core/WorldConfigStore.cs`, `BeginWorldCore`):

1. A client of somebody else's server makes no folder at all (`:1582,1604-1616`, the `remote` branch).
2. A Better Continents v11/v12 world (`LegacyClassifier(world)`, `:1601-1602`) gets an isolated marker `Origin = "legacy-bc"`, adopts **nothing**, design mode off (`:1620-1656`). Better Continents' host owns it.
3. No profile folder (`if (!hasDir)`, `:1657`): `origin = hasDb ? "legacy" : "new"` (`:1659`). `hasDb` is "the world has a save database" (`WorldHasSaveDb`, `:1769-1789`; a dedicated server's new world has only a `.fwl2` seed file, so it counts as new).
   - `adopt = hasDb ? AdoptTemplatesIntoLegacyWorlds : AdoptTemplatesIntoNewWorlds` (`:1660`; both default **true**, `:185-190`). **A legacy world therefore copies the current global templates into its own new profile folder, once**, and logs the warning at `:1690-1696` ("created before per-world profiles ... Adopted the current global templates").
   - Not adopted by a legacy world: `roads.json`, `rivers.json` and the clear mask (`AdoptCore`, `:1250`, list at `:60`: "a world that existed keeps its ground") and `world.json`, the size (`:1270`: only `origin == "new"`). A world's size is also frozen in its marker the first time it loads (`ResolveHostSize`, `:1384`).
   - Design mode: on for a new world, **off** for a legacy world (`:1684`). `IsNewWorld` is false for it (`:1700` is the new-world branch only).
   - With `AdoptTemplatesIntoLegacyWorlds = false` the profile folder is still made, empty, and the marker says `Isolated = true`: treated as vanilla (`:1661-1676`).
4. A profile folder exists (`else`, `:1706-1738`): never adopts again; a hand-made folder without a marker gets one (`Origin = "manual"`).
5. `maps_worldgen.json` (the per-world rules): written once; a legacy world gets every rule **off** and keeps it (`MapsWorldFlags.Decide`, `Maps/MapsWorldFlags.cs:102-124`), a new world every rule on. So a painted EWD biome on a legacy world is a label only (no EWD heights), as it was in 0.11.2 to 0.11.4.

Consequence for BiomeUpgrade: after BW has begun a world, **every world BW manages has a profile folder** (new, legacy, or isolated), so "the world has a BW profile" is true for all of them except a Better Continents world's. The adapter's `Owns` therefore means "BW manages it", see section 2. The templates a legacy world adopts decide its ground in ungenerated areas (BW's own warning, `AltAdoptionNote`, says so): adding The Wastes to a played BW world is a **separate, explicit** step (the upgrade), never a side effect of installing BW 0.11.5.

All of this is covered by `Adoption_*Test` (6 of the 29 tests): they run `WorldConfigStore.BeginWorld` itself with the test probes it was written to have.

## 2. The IUpgradeHost (`Core/BiomeHost/`)

| Member | What BW does | Where |
|---|---|---|
| `Name` | `"BetterWorlds"` | `BuHost.cs` |
| `Owns(world)` | true for every world BW gives a profile folder, i.e. all but a Better Continents world; on a client only when the server's BW profile arrived. Uses the same classifier `BeginWorld` uses, so BW's decision about a world and its ownership of the state cannot differ. A new world not yet begun is owned (BW will give it a folder). | `BuRules.Owns`, `BuBridge.OwnsWorld` |
| `LoadState` | the world's `biomeupgrade_state.json` (or its `.bak` when the file is damaged, said in the log); on a client the SERVER's copy from the join profile. Null = none. | `BuBridge.LoadStateText` |
| `SaveState` | `UpgradeState.ToJson()` into the profile folder, atomically (temp file, flush, swap), the previous good version kept as `.bak` (BW's name for the kept copy; DESIGN.md says `.old`). **Never creates the folder**: `BeginWorld` decides a world is new by the folder's absence, so a state saved before the world began is held and written when the folder exists (`FlushPending`, called right after `BeginWorld`). Refuses a client. Does not touch the running mode. | `BuStateFile.Write`, `BuBridge.StoreState` |
| `CoversPoint(x, z)` | the painted biome map has an opinion at the point that Lands uses: a non-black pixel whose biome resolves (a base biome, or an EWD name EWD knows). Black pixels, pixels outside the image and an EWD name EWD does not know cover nothing. Thread-safe, no allocation (tested). Real metres = game metres in BW: BW wants Expand World Size's stretch at 1 (STUDIO-FACTS 2b). | `LandsCoverage.Covers` |
| `RealWorldRadius` | `WorldConfigStore.ActiveGeometry.WorldRadius` (world.json, without the edge), 10000 with no world applied | `BuBridge.RealWorldRadius` |
| `BackupWorld(world, label)` | copies the save (`World.GetSavePaths()`: db + fwl and their `.old`, or the chunked world's folder, World.cs:125-139) and the profile folder into `<profile>/biomeupgrade_backup/<UTC time>_<label>/` (`save/`, `profile/`), outside the save tree because Valheim prunes unknown files in world folders (`libs-Tools/VALHEIM-1.0-SAVE-SYSTEM-FACTS.md:24-70`; BW's `bc_sidecar_backup` follows the same rule). Every file is checked by length and SHA-256 (up to 256 MiB), free space is checked first, a half-done folder is removed, no save files = refused, a cloud save = refused. The copy is of what is on disk: the caller saves first. | `BuBackup.cs` |

**Soft dependency.** `[BepInDependency("wubarrk.biomeupgrade", SoftDependency)]` on the Director. `BuBridge` (no BiomeUpgrade type) is the only thing BW code outside `BuHost.cs` calls; `BuHost` and `BuRegistrar` are reached through one `NoInlining` method that runs only when the plugin is in the chainloader, so the runtime never loads BiomeUpgrade's assembly without it (tested, with a control that loads it on purpose). The adapter compiles when a `BiomeUpgrade.dll` is given (`-p:BiomeUpgradeDll=`, or `libs-Tools/BiomeUpgrade.dll`); without one the build succeeds, the adapter is left out and a game that has the plugin is told so in the log. **A release must be built against the real DLL** (see section 8).

**Where the state is stored and why.** A sibling file in the world's profile folder, not a key of `bw_world.json`: that marker is read and rewritten by many code paths (`UpdateMarker`), a file of its own cannot be lost by one of them. The name ends in `_state.json`, BW's rule for per-world bookkeeping (`IsPerWorldOnly`, `WorldConfigStore.cs:369`): never read from, or shared through, the global templates. It is not a canonical template, so "Adopt global templates" and "Reset world to vanilla" (`TemplateNames`, `:1221-1241`) never touch it. **An older BW** reads only the names it knows; it never reads, moves or deletes this file (the old `TemplateNames` has no such name), and the profile folder is the same folder. Additive.

## 3. Patch order on `WorldGenerator.GetBiome`

EWD patches `GetBiome(float, float, float, bool)` with a **prefix** that answers and skips the original when "World data" is on (`EWD-1.79-COMPAT-FACTS.md`, "How EWD touches world generation": `features/Patcher.cs:278`). Harmony runs every postfix even then. BW has no `GetBiome` prefix, only postfixes:

| Order | Patch | Priority | Source |
|---|---|---|---|
| 1 | Expand World Data's prefix (its answer is in `__result`) | its own | EWD |
| 2 | BetterLands `Patch_GetBiome` postfix: the painted biome map decides where it has an opinion, else the elevation-derived label | VeryHigh (700) | `Lands/Core/LandsPatches.cs:113-117` |
| 3 | BetterMountains `Patch_Mountains_GetBiome` | High (600) | `Mountains/Core/MountainPatches.cs:82-87` |
| 4 | BetterOceans `WorldGenPolarPatch.GetBiome_Postfix` (removes a pole's rim) | Low (200) | `Oceans/Patches/WorldGenPolarPatch.cs:22-24` |
| 5 | **BiomeUpgrade's relabel postfix** | `Priority.Last` (0) | DESIGN.md section 5 |

So BW's painted map overrides EWD wherever it paints, and BiomeUpgrade has the last word everywhere BW does **not** cover (`CoversPoint`). The test reads the priorities from the real patch classes by reflection and then runs real Harmony on a stand-in method in three different application orders. A BW patch that moved to `Last`, used `HarmonyAfter`, or added a prefix would fail it.

## 4. Painted biomes and the pin ("existing worlds never change")

BW's biome map can paint `wastes` (a legend entry, section 5). In a NEW world (BiomeUpgrade mode `Native`) a painted pixel just applies. In a played world the pin must hold, so for the biomes in `[BiomeUpgrade] GatedBiomes` (default `wastes`) and **only while BiomeUpgrade is the registered host**:

- a painted pixel has no opinion where `Api.IsLegacy(x, z, false)` is true: explored ground (the pin), a world with no state, and the whole of `WorldGenerator.Pregenerate` on the calling thread (rivers, streams and lakes are drawn there from one seeded random sequence that calls `GetBiome`, WorldGenerator.cs:259-300; the core keeps that thread flag itself, so BW patches nothing). The coordinates BW hands over are multiplied by `Api.CoordinateScale` (Expand World Size's stretch; BW wants it at 1), and `CoversPoint`'s real metres are divided by it;
- where it does apply, it brings the biome's own heights even on a world made before 0.11.2 (whose rule would make it a label only), so a painted Wastes pixel and a relabelled one give the same ground;
- base biomes and every other painted name behave exactly as before. With BiomeUpgrade absent nothing is gated (tested: `Coverage_PinTest`).

A failing legacy check answers "legacy" (a new biome must never reach explored ground by accident).

## 5. EWD biomes by NAME (task 3)

**Confirmed already true in 0.11.2 to 0.11.4, no change needed:** `biomemap_names.json` stores `{ rgb, name }` (`EwdBiomeLegend.cs`); the map stores the **legend index**, `BiomeMapData.EwdBase (= 10) + i` (`Lands/Core/BiomeMapData.cs:28-32`), never an EWD bit; the bit is asked from EWD by name at world load (`EwdBiomeLegend.Resolve`, `:218`) and again whenever EWD's names change (`LandsEwd.Refresh`, `LandsEwd.cs:76`, polled once a second by `BetterLandsModule.PollEwdNames`, `:238`; EWD assigns a NEW `BiomeToDisplayName` dictionary on every yaml load, `BiomeManager.cs:192,201`, so a reference compare is enough). The brief's "ids that follow yaml load order" is the thing 0.11.2 was written to avoid; the test swaps the yaml order and shows the same legend entries get other bits and the map ids do not move.

**Fixed:**
- EWD **1.79.0** moved `BiomeManager` to `ExpandWorldData.Biome.BiomeManager` and `WorldInfo` to `ExpandWorldData.Compatibility.WorldInfo` (`EWD-1.79-COMPAT-FACTS.md`, table "The break that matters"; `src/ExpandWorldData/biome/BiomeManager.cs:24`, `compatibility/WorldInfo.cs:5`). BW looked up only the flat names (`EwdBiomes.cs`, `ExpandWorldCompat.cs`), so with 1.79 or later biomes painted by name read as "not known" and EWD was never told the world's radius. `EwdTypeNames` tries the new name, then the old one; the message when neither exists names both. **Verified against the 1.79.0 source only; the lab's EWD 1.80.0 (New Dawn's version) was not read** (to verify).
- A name that resolved and no longer does after a reload is an **error** naming the biome (`EwdBiomeLegend.Resolution.LostSince`), besides the existing warning for names that never resolve (`LandsLoader.ReportUnresolved`).
- `wastes` has a fixed legend colour, **(217, 153, 64)** = EWD's own `colorMap: 0.85, 0.6, 0.25` of `expand_biomes_wastes.yaml`, in `EwdBiomeLegend.KnownColours`, in the in-game brush (`BiomeMapEditor.ChooseEwdColour` uses it when free) and in the Studio (`tools/ewd.js` `KNOWN_COLOURS`). It is not black, not a base colour, not an alt-biome colour (tested). A sample legend: `{ "version": 1, "biomes": [ { "rgb": [217, 153, 64], "name": "wastes" } ] }`.

## 6. Sync (task 4)

BW's profile (`BetterWorlds_Profile`, join protocol 9) reaches a client before the vanilla PeerInfo: the server sends it in a `ZNet.SendPeerInfo` prefix or, for a held join, before releasing the held PeerInfo (`BetterWorldsDirector.cs:619-628`, `Patch_ZRpc_Register_PeerInfo`); the client's `RPC_PeerInfo` is what runs `WorldGenerator.Initialize` + `VerifyBiomeData` (`ZNet.cs:1123-1124`, inside `RPC_PeerInfo` at `:986`), and a ZRpc connection handles messages in arrival order. The state is **one more inline synced worldgen file** of that profile (`WorldConfigStore.Synced`, registered from the start):

- the join protocol number is **unchanged** (9): an older client ignores a file name it does not know; what an older client cannot do is honour the state, so the server removes a client older than 0.11.5 from a world that has one (`BuRules.StateSupportProblem`, called from `JoinProtocol.Decide`), when `RequireMatchingClients` is on, and says it otherwise. The file also makes the world "worldgen active", so a vanilla client is refused as it is for any BW worldgen input;
- a client **without BiomeUpgrade** is refused before its world starts, with the reason (`ProfileSync.Install` -> `BuBridge.CheckServerProfile` -> `Reject`);
- a client with an unreadable server state, or a server whose BW cannot carry one, gets a log warning (`BuRules.ClientCheck`);
- after the world's systems are up (`ZoneSystem.Start`), the client compares BiomeUpgrade's own copy (it sends one itself ahead of the PeerInfo, `SyncPatches.cs`) with the profile's: a difference is a logged ERROR naming both (`BuBridge.VerifyAfterWorldLoaded`);
- BiomeUpgrade calls `LoadState` on the main thread when the generator is created (server / host) "and nowhere else" (its `Api.cs` comment), so on a client the BW copy is for the check above and for the gate, not for `LoadState`.

**Not assessed offline:** the real ZRpc ordering (profile before PeerInfo before generator) in a running client and server: that is the lab's acceptance run (`WastesWorldLab`), not something this harness can show.

## 7. Tests (before / after)

`docs/BIOMEUPGRADE-RESULTS.txt` holds the full output. Biomeupgrade harness (29 tests, real `BiomeUpgrade.dll`): **217 pass of 217 checks, 0 failed**, 1 NOT ASSESSED (`BuHost.BackupWorld(World)`, needs the game's save paths; the copying it calls is tested). Old Director (git HEAD, 0.11.3) ignores the state file: **9 pass of 9**. Instruments that can fail: earlier runs of the same tests failed 14 of 164, then 6 of 217, then 3 of 217 checks (each was a harness mistake or a real difference such as `biomemap_names.json` only being adopted once Lands registers it) before this run; the soft-dependency test has a control that loads BiomeUpgrade on purpose; the allocation test has a control that allocates.

Before and after: the Bakes harness (`tools/test-harness/bakes`) is the only one in this copy of the repository: **4262 of 4262 checks in 153 tests before, 4262 of 4262 in 153 tests after** (rebuilt against the new Director), 24 tests skipped because VALtima's `placements.bcp` is not in this copy (NOT ASSESSED). The Director, Lands, Lakes and alt-biome harnesses the changelog counts (861, 120,527, ...) are **not in this copy** (not copied from TheWall), so they could not be run before or after. The tested Director md5 is 7f2182a8cdb109bddf1f88f493ee6f63, Lands b68fb2bd7902c1e39f41dc6872f2960f (no source newer than either).

## 8. What is not verified, and what the owner must decide

Not verified: everything in a running game (new world with `wastes`, an upgrade on a played world, a second client, a dedicated server); the real `ZRpc` ordering; `BuHost.BackupWorld(World)` itself (it needs the game's save paths; the copying it calls is tested); EWD 1.80.0's type names; a run in game of any kind. The adapter was first built against a stand-in (`tools/test-harness/biomeupgrade/contract-stub`, the core's own `UpgradeState` source plus the DESIGN.md API) while the core was a skeleton, and the recorded run is against the real `BiomeUpgrade.dll` (md5 f1798d59..., 2026-11-24 12:40 build).

Requests to the core agent: (1) none for the API: its `IsLegacy` already tracks `Pregenerate` per thread (an early request of this page, for exactly that, turned out to be met), so BW has no patch of its own on it; (2) put the final `BiomeUpgrade.dll` at `libs-Tools/BiomeUpgrade.dll` (or tell the owner to) so the Director's csproj finds it (until then pass `-p:BiomeUpgradeDll=`); (3) `LoadState` is called "before the WorldGenerator exists": BW answers for a world whose profile folder does not exist yet (a new world) with "no state", and holds a `SaveState` made then until `BeginWorld` has made the folder. If the core calls `SaveState` for a new world AFTER the generator exists, BW writes it at once into the folder `BeginWorld` made; both orders are handled.

Owner decisions: (a) **Lands and the worldgen hash.** Lands' code changed (coverage, pin, name warning) but its `ModVersion` (0.11.2) and `JoinProtocol.WorldgenVersion` (0.11.2) were left alone, so 0.11.4 and 0.11.5 still join each other on worlds without a state. Bump them if a clean break is wanted. (b) A client **without** BiomeUpgrade is refused at the door for an upgraded world (the brief said "warns"; a warning would let it walk into different terrain). (c) `Owns` is true for every BW-managed world, including a plain one with no worldgen file: BiomeUpgrade's own default host then never serves a world BW manages. (d) Publishing, tagging and committing are the owner's.
