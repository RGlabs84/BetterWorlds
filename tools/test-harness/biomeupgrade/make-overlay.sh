#!/usr/bin/env bash
# Builds the libs-Tools OVERLAY the plugin builds need on this machine, and prints its path.
#   make-overlay.sh <overlay folder>          (the folder is made fresh: anything in it is deleted)
# Why: Directory.Build.props references $(LibsToolsDir)/Editor/Data/MonoBleedingEdge/lib/mono/4.5/System.Memory.dll (Unity Editor's), which the local libs-Tools mirror does not have, so Lands and
# Bakes fail with CS1061 'byte[]' has no 'AsSpan' / CS1069 ReadOnlySpan<>. The overlay is: a symlink for every top-level entry of libs-Tools (read only, nothing copied) PLUS exactly ONE added file,
#   Editor/Data/MonoBleedingEdge/lib/mono/4.5/System.Memory.dll  =  ~/.nuget/packages/system.memory/4.6.3/lib/net462/System.Memory.dll
# (the NuGet package System.Memory 4.6.3, net462 build; it is in the local NuGet cache from the other mods' builds). NOT the game's own System.Memory / System.Buffers / Unsafe from valheim_Data/Managed.
# Use it as: BW_LIBSTOOLSDIR=<overlay folder> tools/test-harness/biomeupgrade/run.sh
set -eu
out="${1:?usage: make-overlay.sh <overlay folder>}"
libs="${BW_LIBS_TOOLS:-$(cd "$(dirname "${BASH_SOURCE[0]}")/../../../../libs-Tools" && pwd)}"
pkg="${SYSTEM_MEMORY_DLL:-$HOME/.nuget/packages/system.memory/4.6.3/lib/net462/System.Memory.dll}"
[ -d "$libs" ] || { echo "make-overlay.sh: libs-Tools not found at $libs (set BW_LIBS_TOOLS)" >&2; exit 2; }
[ -f "$pkg" ] || { echo "make-overlay.sh: $pkg not found: restore NuGet package System.Memory 4.6.3 (e.g. build any mod that uses it) or set SYSTEM_MEMORY_DLL" >&2; exit 2; }
rm -rf "$out"; mkdir -p "$out"
for f in "$libs"/*; do b="$(basename "$f")"; [ "$b" = Editor ] || ln -s "$f" "$out/$b"; done
mkdir -p "$out/Editor/Data/MonoBleedingEdge/lib/mono/4.5"
cp "$pkg" "$out/Editor/Data/MonoBleedingEdge/lib/mono/4.5/System.Memory.dll"
echo "$out"
