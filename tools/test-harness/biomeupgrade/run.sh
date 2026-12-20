#!/usr/bin/env bash
# Runs the BiomeUpgrade host-adapter harness through the machine-wide heavy.sh: ONE heavy job builds what it tests (the Director, Lands, Mountains and Oceans plugins and the contract
# stand-in of BiomeUpgrade), builds the harness against them, and runs it. Everything built goes to a scratch folder, never into the repo tree (except the plugins' own bin/obj, gitignored).
#
#   run.sh                 build everything, run every test
#   run.sh Ordering        only the tests whose names contain it (not case sensitive)
#   run.sh --no-build ...  run the harness already built in $SCRATCH
#
# Environment:
#   SCRATCH         required: a folder outside the repo for the harness build and its output
#   BW_HEAVY        required: the command that runs one heavy job under a memory cap, called as "$BW_HEAVY <cap> <label> <command...>" (heavy.sh here); BW_HEAVY=none runs it directly
#   BW_LIBS_TOOLS   the game's and BepInEx's assemblies for the HARNESS (default ../libs-Tools beside the repo)
#   BW_LIBSTOOLSDIR passed to the plugin builds as -p:LibsToolsDir (a libs-Tools overlay, e.g. one that adds System.Memory.dll, which the local mirror lacks); default: the props file's own
#   BIOMEUPGRADE_DLL  the BiomeUpgrade.dll to build the Director's adapter against and run on. Default: the real plugin build beside this repository (../BiomeUpgrade/bin/Release/net48/BiomeUpgrade.dll) when it
#                     exists, else the stand-in built from contract-stub/ (the core's own UpgradeState source + the DESIGN.md API). BIOMEUPGRADE_DLL=stub forces the stand-in.
set -u
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO="$(cd "$HERE/../../.." && pwd)"
die() { echo "run.sh: $*" >&2; exit 2; }
[ -n "${SCRATCH:-}" ] || die "set SCRATCH to a folder outside the repo (for example SCRATCH=\$HOME/bw-bu-harness)"
[ -n "${BW_HEAVY:-}" ] || die "set BW_HEAVY to the heavy-job gate (heavy.sh), or BW_HEAVY=none"
SCRATCH="$(realpath -m "$SCRATCH")"
case "$SCRATCH/" in "$REPO"/*) die "SCRATCH ($SCRATCH) must be outside the repo";; esac
mkdir -p "$SCRATCH"
BUILD=1
[ "${1:-}" = "--no-build" ] && { BUILD=0; shift; }
export HARNESS_FILTER="${1:-}" HARNESS_HERE="$HERE" HARNESS_REPO="$REPO" HARNESS_SCRATCH="$SCRATCH" HARNESS_BUILD="$BUILD"
bu="${BIOMEUPGRADE_DLL:-}"
if [ -z "$bu" ] && [ -f "$REPO/../BiomeUpgrade/bin/Release/net48/BiomeUpgrade.dll" ]; then bu="$(realpath "$REPO/../BiomeUpgrade/bin/Release/net48/BiomeUpgrade.dll")"; fi
[ "$bu" = stub ] && bu=""
export HARNESS_LIBSDIR="${BW_LIBSTOOLSDIR:-}" HARNESS_BU_DLL="$bu"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
INNER='
set -u
libs=(); [ -n "$HARNESS_LIBSDIR" ] && libs=(-p:LibsToolsDir="$HARNESS_LIBSDIR")
common=(-c Release -nologo -v q -nodeReuse:false -p:UseSharedCompilation=false)
if [ "$HARNESS_BUILD" = 1 ]; then
  bu_dir="$HARNESS_SCRATCH/stub-bin"
  if [ -z "$HARNESS_BU_DLL" ]; then
    dotnet build "$HARNESS_HERE/contract-stub/BiomeUpgradeContract.csproj" "${common[@]}" "${libs[@]}" -p:BaseIntermediateOutputPath="$HARNESS_SCRATCH/stub-obj/" -p:OutDir="$bu_dir/" > "$HARNESS_SCRATCH/stub-build.txt" 2>&1 || { tail -20 "$HARNESS_SCRATCH/stub-build.txt"; echo "run.sh: the stand-in did not build"; exit 3; }
    HARNESS_BU_DLL="$bu_dir/BiomeUpgrade.dll"
  else
    bu_dir="$(dirname "$HARNESS_BU_DLL")"
  fi
  for m in Director Lands Mountains Oceans; do
    dotnet build "$HARNESS_REPO/modules/BetterWorlds.$m/BetterWorlds.$m.csproj" "${common[@]}" "${libs[@]}" -p:BiomeUpgradeDll="$HARNESS_BU_DLL" > "$HARNESS_SCRATCH/build-$m.txt" 2>&1 || { grep -E "error" "$HARNESS_SCRATCH/build-$m.txt" | sort -u | head -30; echo "run.sh: $m did not build"; exit 3; }
  done
  dotnet build "$HARNESS_HERE/Harness.csproj" "${common[@]}" -p:BiomeUpgradeDir="$(dirname "$HARNESS_BU_DLL")/" -p:BaseIntermediateOutputPath="$HARNESS_SCRATCH/harness-obj/" -p:OutDir="$HARNESS_SCRATCH/harness-bin/" > "$HARNESS_SCRATCH/harness-build.txt" 2>&1 || { grep -E "error" "$HARNESS_SCRATCH/harness-build.txt" | sort -u | head -40; echo "run.sh: the harness did not build"; exit 3; }
fi
cd "$HARNESS_SCRATCH/harness-bin" || exit 2
GLIBC_TUNABLES=glibc.rtld.execstack=2 DOTNET_gcServer=0 dotnet Harness.dll ${HARNESS_FILTER:+"$HARNESS_FILTER"}
'
if [ "$BW_HEAVY" = none ]; then bash -c "$INNER"; else "$BW_HEAVY" 4G bw-bu-harness bash -c "$INNER"; fi
