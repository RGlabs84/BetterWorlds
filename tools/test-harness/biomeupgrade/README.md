# BiomeUpgrade host-adapter harness

Offline checks (net8, no game) of BetterWorlds' adapter for the BiomeUpgrade mod (`modules/BetterWorlds.Director/Core/BiomeHost/`, `docs/BIOMEUPGRADE.md`). It runs the real
Director and Lands code from their built DLLs, the real `WorldConfigStore.BeginWorld`, and real Harmony on a stand-in method. It patches nothing in the game.

| File | Checks |
|---|---|
| `Tests.Adoption.cs` | what `BeginWorld` does for a new world, a legacy world (a save, no profile), an opted-out one, a second load, a Better Continents world, a client |
| `Tests.State.cs` | the state file: what counts as one, atomic write with a `.bak`, a damaged file, an interrupted write, a newer schema, the world store's rules for the name |
| `Tests.Ewd.cs` | Expand World Data biomes by name, the yaml order, a biome that disappears, the `wastes` colour, the 1.79 type names |
| `Tests.Coverage.cs` | `CoversPoint`, the pin on painted biomes, the pre-generation flag, no allocation on the builder-thread paths |
| `Tests.Ordering.cs` | the priorities of BetterWorlds' `GetBiome` patches, and their real execution order beside Expand World Data's prefix and BiomeUpgrade's last postfix |
| `Tests.Sync.cs` | the server's join gate, the client's check, the state read from a server profile |
| `Tests.Host.cs` | the soft dependency (BiomeUpgrade's assembly is never loaded without the plugin), ownership, the state in the profile of a new and a played world, the backup |
| `old-director-check/` + `run-old.sh` | the Director of the last commit ignores the state file |
| `Tests.Templates.cs` + `ingame/make-templates.py` | the template maps of the in-game scenarios are read by BetterLands' real loader, painted where INGAME-LAB.md says |
| `INGAME-LAB.md` | for the lab agent: the full BetterWorlds stack (14 DLLs, GUIDs, md5), scenarios S1 (new world), S2 (played world), S3 (client + server), every expected log line. Nothing in it has been run in game |
| `contract-stub/` | a STAND-IN for `BiomeUpgrade.dll`: the core's own `UpgradeState` source plus the API of its DESIGN.md. Never shipped; a release is built against the real DLL |

Run (one heavy job; `HEAVY_ONE_LANE=1` queues it FIFO behind game runs). Exact commands, from a clean shell:

```
S=$HOME/bw-bu-scratch                                   # any folder outside the repo
tools/test-harness/biomeupgrade/make-overlay.sh $S/libs   # the libs-Tools overlay, see below
HEAVY_ONE_LANE=1 SCRATCH=$S/run BW_HEAVY=$HOME/valheim-testbed/heavy.sh BW_LIBSTOOLSDIR=$S/libs tools/test-harness/biomeupgrade/run.sh [filter]
HEAVY_ONE_LANE=1 SCRATCH=$S/old BW_HEAVY=$HOME/valheim-testbed/heavy.sh BW_LIBSTOOLSDIR=$S/libs tools/test-harness/biomeupgrade/run-old.sh
```

**The overlay** (`make-overlay.sh`): the local libs-Tools mirror lacks the Unity Editor's `Editor/Data/MonoBleedingEdge/lib/mono/4.5/System.Memory.dll` that `Directory.Build.props` references, so Lands (and Bakes) fail with CS1061 `AsSpan` / CS1069 `ReadOnlySpan<>`. The overlay is a symlink to every top-level entry of libs-Tools plus exactly ONE added file at that path: the NuGet package **System.Memory 4.6.3, net462 build** (`~/.nuget/packages/system.memory/4.6.3/lib/net462/System.Memory.dll`). It is NOT the game's own System.Memory / System.Buffers / Unsafe from `valheim_Data/Managed`. `run.sh` builds against the real `../BiomeUpgrade/bin/Release/net48/BiomeUpgrade.dll` when it exists (`BIOMEUPGRADE_DLL=stub` forces the stand-in).
The result line reads `N pass of M checks`; a test that threw counts as a failed check; things that cannot run offline are listed as `NOT ASSESSED` with the reason.
Last results: `docs/BIOMEUPGRADE-RESULTS.txt`.
