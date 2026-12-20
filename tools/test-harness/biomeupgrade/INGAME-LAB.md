# BetterWorlds in the lab: full-stack scenarios S1, S2, S3 (for the lab agent, to run cold)

Written 2026-11-24 by the BW agent. Nothing in this file has been run in game: every expectation is read from the code (file:line given) or from the offline harness (217 of 217, `run.sh`), and is marked **to verify** where the code cannot settle it.
The lab (`~/WubarrkCODING/WastesWorldLab`, its README and STATUS) proved the core in game and loaded BW's Director alone (`DEPS-SMOKE.md`: 6 of 6 plugins). A BW world was never made.

## 0. What BW is, for the lab

BW has **no upgrade command of its own**. The upgrade is BiomeUpgrade's console command `biomeupgrade` (`[plan]`, `confirm a|b [force]`, `status`, `locations`: `BiomeUpgrade/src/Game/UpgradeCommand.cs:13-17`). BW is the **host**: when a world is managed by BW, BiomeUpgrade asks BW to load/save the state, back the world up, say which points BW's painted map decides, and give the radius (`IUpgradeHost`, `Core/BiomeHost/`). Everything in this file that says "BW command" means one of those host calls running inside `biomeupgrade`.

State location: `<profile>/BepInEx/config/BetterWorlds/worlds/<SafeName>_<uid>/biomeupgrade_state.json` (+ `.bak` from the second write on). **That folder is in the BepInEx CONFIG, not in `saves/`**: the lab's fixture restore (`LAB_FIXTURE_SRC`, `run-one.sh:135-138`) copies only `saves/`. For S2 and S3 the lab must carry `BepInEx/config/BetterWorlds/` from the fixture run into the reload run (and into the server's profile), or BW will see "a save with no profile" and adopt the templates a second time (`WorldConfigStore.cs:1657-1696`). Needed lab knobs (they do not exist yet; **to verify** the names you choose): `LAB_BW=1` (load the stack of section 1), `LAB_BW_TEMPLATES=<dir>` (copied into `BepInEx/config/BetterWorlds/` before the world is created), and saving/restoring `BepInEx/config/BetterWorlds/worlds/` next to `saves/` in the fixture folder.

## 1. The stack

Build (any module missing; one heavy job, 4 GB, FIFO): from the repo, with the overlay of `make-overlay.sh` (README of this folder) and the real BiomeUpgrade:

```
S=$HOME/bw-bu-scratch; tools/test-harness/biomeupgrade/make-overlay.sh $S/libs
HEAVY_ONE_LANE=1 ~/valheim-testbed/heavy.sh 4G bw-build-sln dotnet build BetterWorlds.sln -c Release -nologo -v q -nodeReuse:false -p:UseSharedCompilation=false \
   -p:LibsToolsDir=$S/libs -p:BiomeUpgradeDll=$HOME/WubarrkCODING/BiomeUpgrade/bin/Release/net48/BiomeUpgrade.dll
```
(Built and checked 2026-11-24 13:3x: 0 errors; the md5s below are of that build; builds are deterministic, so the same source gives the same md5.) Every DLL is `modules/BetterWorlds.<X>/bin/Release/net4.8/BetterWorlds.<X>.dll`; the Director must be built with `-p:BiomeUpgradeDll=` (without it the adapter is compiled out and the log says so, `BuBridge.cs:158`). Put the DLLs in `BepInEx/plugins/BetterWorlds/` (no other file is needed from the package; Newtonsoft.Json is the game's own, as for the lab's Director load).

| module | plugin GUID | ver | md5 | needed for the Wastes? |
|:--|:--|:--|:--|:--|
| Director | `com.wubarrk.betterworlds` | 0.11.5 | `7f2182a8cdb109bddf1f88f493ee6f63` | **YES**: world profile, state file, join sync, the host adapter (soft-depends on `wubarrk.biomeupgrade`) |
| Lands | `com.wubarrk.betterworlds.lands` | 0.11.2 | `b68fb2bd7902c1e39f41dc6872f2960f` | **YES**: the painted biome map, `CoversPoint`, the pin on painted `wastes`, the legend |
| Mountains | `com.wubarrk.betterworlds.mountains` | 0.11.0 | `40d9bbafe214f7fc69699b5c47922918` | for the ordering claim (its `GetBiome` postfix, High); inert with no `mountains.json` |
| Oceans | `com.wubarrk.betterworlds.oceans` | 0.11.2 | `c182f3dd510c3033d79681469909482d` | for the ordering claim (its `GetBiome` postfix, Low) |
| Lakes | `com.wubarrk.betterworlds.lakes` | 0.11.0 | `ed6d7c9c817671731766fbce4fd5b7c8` | not needed for the Wastes; **river/stream hashes**: it patches river carving, so load it in S2 if the E4 river hash must mean "the BW stack's rivers" |
| Routes | `com.wubarrk.betterworlds.routes` | 0.11.0 | `3c4c6bef1a67aabc55f25340da732031` | not needed (roads); part of the worldgen hash |
| Locations | `com.wubarrk.betterworlds.locations` | 0.11.2 | `9af1333b20497cb83428783a953b9f15` | not needed; load it if the S2 location census must be BW's |
| Spawns | `com.wubarrk.betterworlds.spawns` | 0.11.2 | `577cf5b062f17c59fea4758247498346` | no (creature rules) |
| Vegetation | `com.wubarrk.betterworlds.vegetation` | 0.11.2 | `4e1e21775f97595d0d1576c7c60b49e1` | no (tree density); inert without its json |
| Weather | `com.wubarrk.betterworlds.weather` | 0.11.0 | `9baca030e42e4b4065df1bd8959c62bc` | no (storms, currents) |
| Towns | `com.wubarrk.betterworlds.towns` | 0.11.0 | `7bec0ce0d6345cf96bee12ac1634263f` | no |
| Bakes | `com.wubarrk.betterworlds.bakes` | 0.11.0 | `a11729c7412d26536d77c57af854372e` | no (baked towns need a `placements.bcp`); without a bake layer a client needs nothing from it |
| Dungeons | `com.wubarrk.betterworlds.dungeons` | 0.11.2 | `418c2084d2ead4c5d2753c42cb2f73c4` | no; hard-depends on Locations (`BetterDungeonsModule.cs:21`) |
| Caves | `com.wubarrk.betterworlds.caves` | 0.11.0 | `c67d79c91eeebf9467b69dea687410de` | no: a placeholder, `IsEnabled` false |

**Minimum for S1:** Director + Lands (+ Mountains + Oceans to exercise the order). **For S2/S3 load all 14** if you want "the shipped stack" (every module with no JSON of its own is inert, **to verify** in the log: one `[Better<X>]` line each); the worldgen hash of a join is made of the versions of Caves, Lands, Mountains, Oceans, Routes and Lakes (`JoinProtocol.WorldgenModuleIds`, `JoinProtocol.cs:113`), so **client and server must load the same set of those six** or the server refuses the client for reasons unrelated to BiomeUpgrade.
Load order (BepInEx sorts by dependency; **a soft-dependency cycle loads nothing**, see `DEPS-SMOKE.md`): BiomeUpgrade -> Director -> modules. The Director's soft dependency points at BiomeUpgrade only; BiomeUpgrade has none on BW (**to verify** with `0 Cyclic Dependency` in the log).
Plus (as in the lab's profile): EWD 1.80.0 (`LAB_EWD=1`), `LAB_WASTES=hook|fix` (the Wastes build that registers the relabel), `LAB_DATA=biome` (EWD Biome data on, World data OFF: BiomeUpgrade's relabel places the wedge, as on New Dawn). **EWS: leave it off for BW** (BW wants stretch 1; `Api.CoordinateScale` is honoured anyway, `BuBridge.cs:62-80`; with `LAB_EWS=1` stretch 2 BW's coordinates are converted, **to verify**).

## 2. Templates (BW's input)

`tools/test-harness/biomeupgrade/ingame/make-templates.py OUTDIR` (plain python3, tested: `Templates_InGameFixtureTest`, BetterLands' own loader reads its output) writes a sparse `biomemap.png` (black = no opinion) and `biomemap_names.json` (`wastes` = RGB 217,153,64). World = vanilla size (R 10000, edge 500: no `world.json`). Defaults, in real metres:

| point | what the map says there | inside the Wastes wedge? | expected biome (S1) |
|:--|:--|:--|:--|
| P1 (-9000, -800) | black (no opinion) | yes (angle -95..-85 deg, m 9000 > 0.77R; `WastesWedgeGeometry.cs`) | `wastes` (1024): BiomeUpgrade relabels it |
| P2 (-9000, +800) | Meadows square, 800 m | yes | **Meadows**: BW decides, `CoversPoint` true, the relabel stays out |
| P3 (5000, 0) | `wastes` square, 800 m | no (m 5000 < 7700) | `wastes`: painted by BW (Native, not gated away) |
| P4 (0, 0) | black | no | the game's own biome, not 1024 |

All four need base altitude above -26 (land); the wedge rule says no on deep ocean (`WastesWedgeGeometry.cs`): if the lab's probe finds a point in water, move the squares with `--meadows X Z SIZE --wastes X Z SIZE` and use `WastesWedgeGeometry.Inside` from `BiomeUpgrade/tests/lab-support` to pick points (**to verify** on the seed: the defaults were not tested against any seed's terrain). `--no-wastes` writes the PLAIN map of S2 step 1 (Meadows square only, no legend).

## 3. S1: a NEW BW world with The Wastes

Setup (single player client, `LAB_SCENARIO=create`): profile = section 1 stack + BiomeUpgrade + EWD + Wastes (`LAB_DATA=biome`), `LAB_WORLD=BwNew LAB_SEED=BwNewSeed`, and **before the world is created** `BepInEx/config/BetterWorlds/` holds the S1 templates (`make-templates.py $PROFILE/BepInEx/config/BetterWorlds`). Dedicated server (`LAB_MP=1`): the same files in the SERVER profile before its first start of a world name with no save; the server needs a seed file (`libs-Tools/BETTERWORLDS-DEDICATED-WORLD-CUTOVER-FACTS.md` section 1: `fwl.py write`); how the lab's MP mode makes its world is **to verify**.
There is nothing to type: BW adopts the templates for a world with no save (`WorldConfigStore.cs:1657-1702`), BiomeUpgrade sees "never saved + a registered rule" and makes it `Native` (`LifecyclePatches.cs:67-71`), BW stores that state (`BuBridge.StoreState`).

Assert (probe at P1..P4 after the world is up, from the lab's `Measure`/probe; the biome through `WorldGenerator.GetBiome`):
1. P1 = 1024, P2 = Meadows, P3 = 1024, P4 != 1024. (Four of four; the rule, the ordering and the coverage in one.)
2. `biomeupgrade_state.json` exists in the profile folder, mode `Native`, `biome` `wastes`, `seed` = the world's seed, `realRadius` 10000. `maps_worldgen.json` of the world = every rule true (a new world).
3. 0 `[Error` lines (shader-compiler noise excluded), 0 `Exception` lines from `[BiomeUpgrade]`, `[BetterLands]`, `[WorldConfigStore]`; no line "NO LONGER KNOWS" (table, row 18).
4. S1 is not a pin test: record the stream and river counts for the record only (nothing to compare them with: the same seed without the rule is a different world as far as the wedge goes).

## 4. S2: UPGRADE of a PLAYED BW world

**Fixture, without BiomeUpgrade and without The Wastes** (`LAB_SCENARIO=fixture`, the lab's usual explore + piece + record run, a world like `LabND`): profile = the section-1 stack + EWD (data as the ND fixture had it, `LAB_WASTES=none`, **no** BiomeUpgrade plugin, no Wastes), `make-templates.py <config>/BetterWorlds --no-wastes` as the templates (Meadows square only), `LAB_WORLD=BwND`. Save the fixture folder with `saves/` **and** `BepInEx/config/BetterWorlds/` (the world's profile folder: marker `bw_world.json` `Origin` `new`, `maps_worldgen.json` all true, `design mode` on). Variant S2b: create the same fixture with **no BW at all**, then load it once with the BW stack and no BiomeUpgrade: BW adopts it as a legacy world (`Origin` `legacy`, rules all false, design off; the `Adoption_LegacyWorldTest` facts). Record the sha256 of every file in the world's profile folder before the next step (BW must not change any of them).

**Reload with the new biome** (`LAB_SCENARIO=probe` or `upgrade`): same saves + the saved BW config, profile now adds BiomeUpgrade + EWD (`LAB_DATA=biome`) + Wastes. Expect on start: state absent -> core `Off`, error + on-screen notice (rows 11-12); BW leaves the painted-`wastes` rule inert (`IsGated` true, `IsLegacy` true). A probe here is the "bu-nostate" control (equals the pre-upgrade fixture: 0 of N differences).

**The upgrade** (console on the server/host; `LAB_SCENARIO=upgrade` runs it; the lab already supports `LAB_UPGRADE_FORCE=1`):
1. `biomeupgrade`  dry run. Expect `  PASS  host: BetterWorlds`, `  PASS  running mode is Off (no upgrade applied yet)`, plan A and B, `RESULT dry run complete. Nothing was written.` Nothing on disk changes (re-hash the profile folder: identical).
2. `biomeupgrade confirm a` (or `b`; `UPGRADE_OPTION=b` is the lab's switch). If it answers `biomeupgrade confirm REFUSED: N boss/vegvisir location(s) would land in the new region (...)`, repeat with `biomeupgrade confirm a force` (the lab's `LAB_UPGRADE_FORCE=1`).
   **How BW maps to `force`:** it does not: `force` is the core's flag for boss and vegvisir *location instances* that sit unplaced in the region (`UpgradeCommand.cs:174`, the instances are removed; vanilla places such an instance at its saved XZ with no biome check, ZoneSystem.cs:2197-2231). BW's own placers (Locations module seeding, `bw_pins`, the location pin map) put instances in the same `ZoneSystem` lists, so they are flagged the same way; BW adds no refusal of its own. After `force` BW's seeds are not re-placed (the instance is gone, the zone not generated again: **to verify** against `bw_pins status`). The removed names go to `removed-locations.txt` in `DefaultHost.LastBackupPath`, which is **null when BW is the host**: for a BW world that list is only in the console text (`biomeupgrade confirm` prints `removed N unplaced foreign location instance(s)`), not on disk: **a core limitation, ask the core agent**.
3. Expected BW side effects of `confirm` (BW code, in this order): `ZNet.Save(true)`; `BuHost.BackupWorld(world, "pre-wastes")` -> `<profile>/biomeupgrade_backup/<UTCtime>_pre-wastes/{save,profile}/` (db + fwl + `.old`, or the chunked world's folder; every file length- and SHA-256-checked; **to verify** the real `World.GetSavePaths()` result: the harness could not run it); `BuHost.SaveState` -> `biomeupgrade_state.json` (mode `Upgraded`, pin A/B, `holeZones` for B) in the profile folder. The core's text says "(written into the .fwl2 and the sidecar mirror)" and prints `backup written: (host-specific location)`; whether the core also stamps its `.fwl2` key when BW is the host is **to verify** (`StateStore.AddKeyForSave` uses the core's own holder; check `.fwl2` for the `BiomeUpgrade` key prefix). **The running mode does not change**: a probe in the same session must still equal the pre-upgrade world.
4. Restart (`RESULT DONE. RESTART THE SERVER NOW`), reload with the same profile: `... host BetterWorlds: state UpgradeState{...}; mode Upgraded`.

**Identical afterwards (the E4/E7 probes, `bu-on` on this fixture):** streams and rivers equal (E4: 1824 vs 1824 and 358 vs 358 on `LabND`; the BW fixture's own counts are the reference), **0 of 10,000** heights and biomes differ at the generated zones outside the wedge, 0 of 25 grid points move at the rim piece (E7), alt-biome sector lists: expect the E6 effect (the core's open finding), not a BW one. BW-specific: sha256 of every file in the profile folder equal to the recorded ones **except** `biomeupgrade_state.json`, `biomeupgrade_state.json.bak` and the folder `biomeupgrade_backup/` (`maps_worldgen.json`, `bw_world.json`, the maps: byte-identical; S2b: still all-false rules). Wastes appear only in ungenerated zones: P1-like points outside the pin = 1024, P2 stays Meadows, P3 (a painted `wastes` pixel, not in the fixture) is not part of S2.
Second-restart check: the state survives (`BuStateFile.Read` source `file`), `status` prints it, no `.bak` complaint.

## 5. S3: second client and a dedicated server

Server: dedicated, section-1 stack + BiomeUpgrade + EWD + Wastes + the S1 or S2 world (state `Native`/`Upgraded`). `RequireMatchingClients` = true (default, `ProfileSync.cs:62`). Clients:

| client | expected | where |
|:--|:--|:--|
| a: same stack + BiomeUpgrade | joins; the biome probe on the client equals the server's at 1000 of 1000 points; client log rows 9, 14, 17 | rows 8, 9, 14, 17 |
| b: same BW stack, **no BiomeUpgrade** | refused before its world starts: connection-failed panel with row 7's text; client log `[ProfileSync]` ERROR (row 7); no generator is created | `ProfileSync.cs:1198` Reject |
| c: BW 0.11.4 or older (build the stack from `git archive HEAD`, `run-old.sh` shows how for the Director) | removed by the server with row 6 (warning on the server); with `RequireMatchingClients=false` it stays and the reason is only logged | `JoinProtocol.Decide`, `ProfileSync.cs:430` |
| d: BiomeUpgrade + BW, server WITHOUT BiomeUpgrade (BW 0.11.5, plain world) | joins; core error `the server sent no BiomeUpgrade state ...` (row 16); BW says nothing | core `LifecyclePatches.cs:94` |
| e: vanilla (no BW) | refused as before for any BW worldgen world ("your game doesn't run BetterWorlds") | `JoinProtocol.Decide` |

The profile (and so the state) reaches client a **before** `RPC_PeerInfo` runs `WorldGenerator.Initialize` (ZNet.cs:986, :1123); BiomeUpgrade's own copy comes in `SendPeerInfo`'s prefix (`SyncPatches.cs`). **Proof of order is the log**: row 9 (BW's profile installed) and row 17 (the core's `received the BiomeUpgrade state`) must both precede `Config loaded for` (row 2) in the client's `LogOutput.log`: **to verify** (offline only the decision code was tested).
`[BiomeUpgrade] The upgrade state BiomeUpgrade holds is the one the server's BetterWorlds profile carried.` (row 14) printed after `ZoneSystem.Start` is the cross-check that BW's copy equals the core's; row 15 (`THIS CLIENT AND THE SERVER DISAGREE`) must be absent.

## 6. Every log line to expect

`BW` = `~/WubarrkCODING/BetterWorlds/modules/`, file:line as of 2026-11-24; `core` = `~/WubarrkCODING/BiomeUpgrade/src/Game/`. `{..}` = a value. Level in brackets.

| # | When | Text (verbatim start) | Source |
|:--|:--|:--|:--|
| 1 | start, plugin loaded | `[Info] [BiomeUpgrade] BetterWorlds registered as a host: it keeps the upgrade state of the worlds it manages in their profile folders, and its painted biome map decides the points it paints.` | BW Director/Core/BiomeHost/BuHost.cs:79 |
| 1b | start, plugin absent | (no `[BiomeUpgrade]` line at all) | - |
| 1c | start, API mismatch | `[Warning] [BiomeUpgrade] The BiomeUpgrade plugin is installed but its API is not the one this BetterWorlds was built for (` | BuBridge.cs:140 |
| 1d | start, built without the DLL | `[Warning] [BiomeUpgrade] The BiomeUpgrade plugin is installed, but this BetterWorlds was built without its API` | BuBridge.cs:158 |
| 2 | world start | `[Info] [WorldLifecycle] Config loaded for '{world}' (menu=False, key={Name}_{uid}, new={True/False}, remote={..}, locked={..}).` | Director/Core/WorldLifecycle.cs:44 |
| 3 | new world | `[Info] [WorldConfigStore] New world '{world}': snapshotted {n} global template file(s) into profile '{key}'.` | Director/Core/WorldConfigStore.cs:1702 |
| 3b | legacy world (S2b) | `[Warning] [WorldConfigStore] World '{world}' was created before per-world profiles (BetterWorlds 1.1.0 or earlier). Adopted the current global templates ({n} file(s)) ...` | WorldConfigStore.cs:1690 |
| 4 | new world, core first | `[Info] [BiomeUpgrade] World '{world}' has no BetterWorlds folder yet; its upgrade state is kept and written when the world begins.` (either order of the two `WorldGenerator.Initialize` First prefixes is possible: **to verify** which) | BuBridge.cs:205 |
| 5 | state written | `[Info] [BiomeUpgrade] Saved the upgrade state of world '{world}' to biomeupgrade_state.json.` (on `confirm`; at world creation) | BuBridge.cs:219 |
| 5b | state not written | `[Error] [BiomeUpgrade] The upgrade state of world '{world}' could NOT be saved: {why}. The world is not upgraded.` (`confirm` then fails) | BuBridge.cs:223 |
| 5c | held state lost | `[Warning] [BiomeUpgrade] The upgrade state kept for world '{name}' (uid {uid}) found no BetterWorlds folder to go into and was dropped.` must be ABSENT | BuBridge.cs:237 |
| 5d | damaged file | `[Warning] [BiomeUpgrade] World '{world}': biomeupgrade_state.json: ...; the previous version (biomeupgrade_state.json.bak) is used instead.` | BuHost.cs:28,31; BuStateFile.cs |
| 5e | unreadable by the core | `[Error] [BiomeUpgrade] World '{world}': biomeupgrade_state.json could not be read by BiomeUpgrade (` | BuHost.cs:34 |
| 6 | server removes an old client | `[Warning] [ProfileSync] Removing {who}: this world carries a BiomeUpgrade state (an added biome) and your BetterWorlds {v} cannot take it; install BetterWorlds 0.11.5 or later and the BiomeUpgrade mod.` | ProfileSync.cs:430; BuRules.cs `StateSupportProblem` |
| 6b | tolerated (`RequireMatchingClients=false`) | `[Warning] [ProfileSync] {who}: this world carries a BiomeUpgrade state ...` | ProfileSync.cs:434 |
| 7 | client without BiomeUpgrade | `[Error] [ProfileSync] BetterWorlds: this server's world has a BiomeUpgrade state (an added biome such as The Wastes) and the BiomeUpgrade mod is not installed on your machine. Without it your world would differ from the server's. Install BiomeUpgrade (and the biome's own mod), then reconnect.` (also the panel text) | BuRules.cs:107 via ProfileSync.cs:1198 |
| 8 | server sent it | `[Info] [ProfileSync] Sent profile (...)` and `[Info] [MapTransfer] ...` as in a normal BW join | ProfileSync / MapTransfer (`CUTOVER-FACTS` section 5) |
| 9 | client installed it | `[Info] [ProfileSync] Server profile installed (server BetterWorlds 0.11.5, world '{world}', worldgen ACTIVE): {n} file(s) inline, ...` | ProfileSync.cs:1177 |
| 10 | unreadable server state | `[Warning] [BiomeUpgrade] [BiomeUpgrade] The server's biomeupgrade_state.json could not be read ({why}). BiomeUpgrade will treat this world as not upgraded and the terrain may differ from the server's.` (the prefix doubles: BuBridge.cs:304 adds one, the text has one) | BuRules.cs:113, BuBridge.cs:304 |
| 10b | server BW too old to send one | `[Warning] [BiomeUpgrade] This server runs BetterWorlds {v}, which cannot send the BiomeUpgrade state of a world (it needs 0.11.5 or later). ...` | BuRules.cs:97 |
| 11 | core, existing world, no state | `[Error] world '{world}' already has generated ground and NO BiomeUpgrade state: the biome 'wastes' is OFF here ...` | core LifecyclePatches.cs:76 |
| 12 | same, on screen | `BiomeUpgrade: this world has no upgrade state, the new biome 'wastes' is OFF. Admin: run 'biomeupgrade' to plan the upgrade.` | core LifecyclePatches.cs:77 |
| 13 | core, mode summary (every world) | `world '{world}' host BetterWorlds: new world, state Native; mode Native; coordinate scale 1; rule 'wastes' -> biome 1024` (S1) / `... host BetterWorlds: state UpgradeState{...}; mode Upgraded; ...` (S2 after the restart) | core LifecyclePatches.cs:125 |
| 14 | client check passes | `[Info] [BiomeUpgrade] The upgrade state BiomeUpgrade holds is the one the server's BetterWorlds profile carried.` (`... carried (none).` when neither has one) | BuBridge.cs:177 |
| 15 | client check fails (must be ABSENT) | `[Error] [BiomeUpgrade] THIS CLIENT AND THE SERVER DISAGREE ABOUT THE WORLD'S UPGRADE STATE: {diff}. Terrain and biomes near the upgrade will differ from the server's. ...` | BuBridge.cs:179 |
| 16 | core client, server sent nothing | `[Error] the server sent no BiomeUpgrade state (it does not run BiomeUpgrade, or the message did not arrive): the biome 'wastes' is OFF on this client. ...` | core LifecyclePatches.cs:94 |
| 17 | core client got it | `received the BiomeUpgrade state from the server (protocol 1): UpgradeState{...}` | core SyncPatches.cs:47 |
| 18 | EWD reload dropped a biome | `[Error] [BetterLands] Expand World Data NO LONGER KNOWS the biome(s) {names}, which the biome map paints and which it knew a moment ago. ...` (must be ABSENT unless the test removes the yaml) | BW Lands/Core/BetterLandsModule.cs:253 |
| 19 | EWD type binding | `[Info] [BetterWorlds] Expand World Data compatibility: biome names are read from ExpandWorldData.Biome.BiomeManager.` (EWD 1.79 and later: 1.80.0 in the lab; **to verify** it prints once) | Director/Core/Ewd/EwdBiomes.cs:103 |
| 19b | name unknown to EWD | `[Warning] [BetterLands] biomemap_names.json names biome(s) Expand World Data does not know: wastes. ...` (absent when The Wastes is loaded with Biome data on) | Director/Core/Ewd/EwdBiomeLegend.cs:284 via LandsLoader |
| 20 | `confirm` backup | `[Info] [BiomeUpgrade] Backup of world '{world}' ('pre-wastes'): {n} file(s), {m} MiB, in {profile}/biomeupgrade_backup/{UTC}_pre-wastes.` | Director/Core/BiomeHost/BuBackup.cs:149 |
| 20b | backup refused | console: `biomeupgrade confirm REFUSED: the backup failed ({why}). Nothing was changed.` (no save files, cloud save, no space, a copy that does not match) | core UpgradeCommand.cs:184 |
| 21 | the host registered in the core | `host registered: BetterWorlds` and `relabel rule registered for biome 'wastes'` | core Runtime.cs:85, :98 |

Rows marked **to verify** are the ones whose text or order only a run can confirm.

## 7. What this file does not cover

Pin B in a BW world, BW's own `bw_*` console commands, an EWS stretch other than 1, a BW world with an imported heightmap (BW's heightmap replaces the height of every label inside its coverage; whether The Wastes' height rule still applies there is **to verify** and is not claimed), crossplay, Steam Cloud saves (the backup refuses them). The in-game rig is the lab's: the BW agent has not run, and may not run, a game.
