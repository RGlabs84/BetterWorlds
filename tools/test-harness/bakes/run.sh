#!/usr/bin/env bash
# Runs the Bakes harness through the machine-wide heavy.sh (one heavy job at a time, a memory cap). By default ONE heavy job does it all: a private compile of the plugin,
# then the harness build against that snapshot, then the run. Output goes to a scratch folder, never into the repo tree.
#
#   run.sh                 build everything, run every test
#   run.sh Valtima         only the tests whose names contain "Valtima" (not case sensitive)
#   run.sh --no-build ...  skip the plugin build (use the DLLs already built)
#   run.sh --official ...  build with the shared fix/build.sh (the whole solution) instead of the private compile of the plugin alone, which compiles
#                          the plugin against a snapshot of the Director's DLL (scratch .../bakes-core/check/lib; refresh it by copying the Director's
#                          bin/Release/net4.8/BetterWorlds.Director.dll there) so that a Director that is mid-edit does not stop the plugin's tests.
#
# Environment (no machine's paths are built in; a missing required one stops with what to set):
#   SCRATCH             required: a folder outside the repo for the builds and the results (the private build runs $SCRATCH/check-inner.sh)
#   BW_HEAVY            required: the command that runs one heavy job under a memory cap, called as "$BW_HEAVY <cap> <label> <command...>"
#                       (on the dev machine its heavy.sh); BW_HEAVY=none runs the job directly
#   BW_BUILD_SH         --official only: the shared Release build of the solution, called as "$BW_BUILD_SH Bakes"
#   BW_VALTIMA_BCP      VALtima's placements.bcp (without it those tests are skipped); BW_REQUIRE_VALTIMA=1 makes a missing file a failure
#   BW_VALTIMA_BIG      the 12.5 MB world2 layer (default: ../ValtimaOnline/worlds/world2/placements.bcp beside the repo)
#   BW_LIBS_TOOLS       the game's and BepInEx's assemblies (default: ../libs-Tools beside the repo); TMPDIR (default $SCRATCH/tmp); HARNESS_CAP
set -u
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO="$(cd "$HERE/../../.." && pwd)"
die() { echo "run.sh: $*" >&2; exit 2; }
[ -n "${SCRATCH:-}" ] || die "set SCRATCH to a folder outside the repo for the builds and the results (for example SCRATCH=\$HOME/bw-bakes-harness)"
[ -n "${BW_HEAVY:-}" ] || die "set BW_HEAVY to the command that runs one heavy job under a memory cap (called as: \$BW_HEAVY <cap> <label> <command...>), or BW_HEAVY=none to run it directly"
export SCRATCH="$(realpath -m "$SCRATCH")"
case "$SCRATCH/" in "$REPO"/*) die "SCRATCH ($SCRATCH) must be outside the repo";; esac
mkdir -p "$SCRATCH" || die "cannot make SCRATCH ($SCRATCH)"
export TMPDIR="${TMPDIR:-$SCRATCH/tmp}"
mkdir -p "$TMPDIR"
BUILD=1
OFFICIAL=0
while [ "${1:-}" = "--no-build" ] || [ "${1:-}" = "--official" ]; do
  if [ "$1" = "--no-build" ]; then BUILD=0; else OFFICIAL=1; fi
  shift
done
export HARNESS_FILTER="${1:-}"
export HARNESS_HERE="$HERE" HARNESS_REPO="$REPO"
export HARNESS_SNAP="$SCRATCH/snap"
export HARNESS_OUT="$SCRATCH/harness-bin"
export HARNESS_OBJ="$SCRATCH/harness-obj"
mkdir -p "$HARNESS_SNAP"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
if [ "$OFFICIAL" = 1 ]; then
  if [ "$BUILD" = 1 ]; then
    [ -n "${BW_BUILD_SH:-}" ] || die "--official builds the whole solution with the shared build: set BW_BUILD_SH to it (or add --no-build)"
    "$BW_BUILD_SH" Bakes || exit 2
  fi
  export HARNESS_PLUGIN_DLL="$REPO/modules/BetterWorlds.Bakes/bin/Release/net4.8/BetterWorlds.Bakes.dll"
  export HARNESS_DIRECTOR_DLL="$REPO/modules/BetterWorlds.Director/bin/Release/net4.8/BetterWorlds.Director.dll"
  export HARNESS_PRIVATE_BUILD=0
  CAP="${HARNESS_CAP:-4G}"
else
  export HARNESS_PLUGIN_DLL="$SCRATCH/check/bin/Release/net4.8/BetterWorlds.Bakes.dll"
  export HARNESS_DIRECTOR_DLL="$SCRATCH/check/lib/BetterWorlds.Director.dll"
  export HARNESS_PRIVATE_BUILD="$BUILD"
  CAP="${HARNESS_CAP:-$([ "$BUILD" = 1 ] && echo 6G || echo 4G)}"
  [ "$BUILD" = 0 ] || [ -f "$SCRATCH/check-inner.sh" ] || die "the private build runs \$SCRATCH/check-inner.sh, which is not in $SCRATCH (use --official, or --no-build with the DLLs already in \$SCRATCH/check)"
fi
if [ "$BW_HEAVY" = none ]; then
  bash "$HERE/run-inner.sh"
else
  "$BW_HEAVY" "$CAP" bakes-harness bash "$HERE/run-inner.sh"
fi
