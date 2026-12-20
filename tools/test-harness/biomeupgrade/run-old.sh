#!/usr/bin/env bash
# "An older BetterWorlds ignores biomeupgrade_state.json": exports the Director of the last commit (git archive HEAD, read only), builds it in a scratch folder and runs old-director-check against it.
# Same environment as run.sh (SCRATCH, BW_HEAVY, BW_LIBSTOOLSDIR). One heavy job.
set -u
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO="$(cd "$HERE/../../.." && pwd)"
die() { echo "run-old.sh: $*" >&2; exit 2; }
[ -n "${SCRATCH:-}" ] || die "set SCRATCH to a folder outside the repo"
[ -n "${BW_HEAVY:-}" ] || die "set BW_HEAVY to the heavy-job gate (heavy.sh), or none"
SCRATCH="$(realpath -m "$SCRATCH")"
case "$SCRATCH/" in "$REPO"/*) die "SCRATCH must be outside the repo";; esac
export HARNESS_HERE="$HERE" HARNESS_REPO="$REPO" HARNESS_SCRATCH="$SCRATCH" HARNESS_LIBSDIR="${BW_LIBSTOOLSDIR:-}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
INNER='
set -u
old="$HARNESS_SCRATCH/old-bw"; rm -rf "$old"; mkdir -p "$old"
git -C "$HARNESS_REPO" archive HEAD modules/BetterWorlds.Director Directory.Build.props Directory.Build.targets | tar -x -C "$old" || exit 2
libs=(); [ -n "$HARNESS_LIBSDIR" ] && libs=(-p:LibsToolsDir="$HARNESS_LIBSDIR") || libs=(-p:LibsToolsDir="$HARNESS_REPO/../libs-Tools")
common=(-c Release -nologo -v q -nodeReuse:false -p:UseSharedCompilation=false)
dotnet build "$old/modules/BetterWorlds.Director/BetterWorlds.Director.csproj" "${common[@]}" "${libs[@]}" > "$HARNESS_SCRATCH/old-director-build.txt" 2>&1 || { grep -E "error" "$HARNESS_SCRATCH/old-director-build.txt" | sort -u | head; echo "run-old.sh: the old Director did not build"; exit 3; }
dotnet build "$HARNESS_HERE/old-director-check/OldDirectorCheck.csproj" "${common[@]}" -p:OldDirectorDir="$old/modules/BetterWorlds.Director/bin/Release/net4.8/" -p:BaseIntermediateOutputPath="$HARNESS_SCRATCH/old-check-obj/" -p:OutDir="$HARNESS_SCRATCH/old-check-bin/" > "$HARNESS_SCRATCH/old-check-build.txt" 2>&1 || { grep -E "error" "$HARNESS_SCRATCH/old-check-build.txt" | sort -u | head; echo "run-old.sh: the check did not build"; exit 3; }
cd "$HARNESS_SCRATCH/old-check-bin" && GLIBC_TUNABLES=glibc.rtld.execstack=2 dotnet Harness.dll
'
if [ "$BW_HEAVY" = none ]; then bash -c "$INNER"; else "$BW_HEAVY" 4G bw-bu-oldcheck bash -c "$INNER"; fi
