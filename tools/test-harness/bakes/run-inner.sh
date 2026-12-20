#!/usr/bin/env bash
# The inside of run.sh's heavy job (do not run it by hand: the caller holds the machine-wide lock). Environment from run.sh.
set -u
if [ "$HARNESS_PRIVATE_BUILD" = 1 ]; then
  "$SCRATCH/check-inner.sh" || { echo "run.sh: the plugin did not build (full log: $SCRATCH/check/last.txt)"; exit 2; }
fi
cp -f "$HARNESS_PLUGIN_DLL" "$HARNESS_SNAP/" || { echo "run.sh: the plugin is not built"; exit 2; }
cp -f "$HARNESS_DIRECTOR_DLL" "$HARNESS_SNAP/" || { echo "run.sh: the Director is not built"; exit 2; }
LOG="$SCRATCH/harness-build.txt"
if ! dotnet build "$HARNESS_HERE/Harness.csproj" -c Release -nologo -v q -nodeReuse:false -p:UseSharedCompilation=false \
    -p:PluginDir="$HARNESS_SNAP/" -p:DirectorDir="$HARNESS_SNAP/" -p:BaseIntermediateOutputPath="$HARNESS_OBJ/" -p:OutDir="$HARNESS_OUT/" > "$LOG" 2>&1; then
  grep -E "error" "$LOG" | sed "s#$HARNESS_REPO/##; s# \[/[^]]*\]\$##" | sort -u | head -80
  echo "run.sh: the harness did not build (full log: $LOG)"
  exit 3
fi
grep -E "warning" "$LOG" | sed "s#$HARNESS_REPO/##; s# \[/[^]]*\]\$##" | sort -u | head -20
cd "$HARNESS_OUT" || exit 2
GLIBC_TUNABLES=glibc.rtld.execstack=2 DOTNET_gcServer=0 dotnet Harness.dll ${HARNESS_FILTER:+"$HARNESS_FILTER"}
