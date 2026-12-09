#!/usr/bin/env bash
# Builds the package outside Unity and runs the collision bench or the collision tests on it.
#   Tools~/CollisionBench/run.sh test
#   Tools~/CollisionBench/run.sh bench <models dir with .obj> <out dir> [methods] [name filter]
#   Tools~/CollisionBench/run.sh fbx <dir with .fbx> <models dir>      (needs assimp)
# Needs the .NET 8 SDK, python3, cmake and a C++ compiler
# (the native plugin, with the simplifier in it, is built for this machine). See README.md.
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/../.." && pwd)"
WORK="${COLLISION_BENCH_WORK:-${TMPDIR:-/tmp}/meshlab-collision-bench}"
mode="${1:-}"; shift || true

if [ "$mode" = "fbx" ]; then
  mkdir -p "$2"
  find "$1" -iname '*.fbx' | while read -r file; do
    assimp export "$file" "$2/$(basename "${file%.*}").obj" >/dev/null || echo "not converted: $file" >&2
  done
  exit 0
fi

quiet() { "$@" > "$WORK/last.log" 2>&1 || { cat "$WORK/last.log" >&2; exit 1; }; }
mkdir -p "$WORK"
# The package, compiled against the engine's reference assemblies.
quiet python3 "$ROOT/Tools~/compile_check.py" --out "$WORK/package"
UNITY_LIB="$(dirname "$(find "$HOME/.nuget/packages/unity3d.sdk" -name UnityEngine.dll | head -1)")"
# The engine calls the collision code makes, made managed (Shim), wired into copies of the engine assemblies (Patch).
quiet dotnet build "$HERE/Shim/Shim.csproj" -c Release -o "$WORK/shim" -p:UnityLib="$UNITY_LIB"
quiet dotnet build "$HERE/Patch/Patch.csproj" -c Release -o "$WORK/patch"
mkdir -p "$WORK/unity"
cp "$WORK/shim/UnityShim.dll" "$WORK/unity/"
quiet dotnet "$WORK/patch/Patch.dll" "$UNITY_LIB/UnityEngine.dll" "$WORK/shim/UnityShim.dll" "$WORK/unity/UnityEngine.dll"
quiet dotnet "$WORK/patch/Patch.dll" "$UNITY_LIB/UnityEditor.dll" "$WORK/shim/UnityShim.dll" "$WORK/unity/UnityEditor.dll"
quiet dotnet build "$HERE/Bench/Bench.csproj" -c Release -o "$WORK/bench" -p:MeshLabBin="$WORK/package/bin" -p:UnityPatched="$WORK/unity"
cp "$WORK/unity/"*.dll "$WORK/bench/"

# The native plugin for this machine (the simplifier, the convex decompositions): built once from
# a copy of the sources, so the build leaves Plugins/ alone.
native() {
  if [ ! -f "$WORK/native/libxatlas-unity.so" ] && [ ! -f "$WORK/native/libxatlas-unity.dylib" ]; then
    rm -rf "$WORK/native-src" && mkdir -p "$WORK/native-src/Plugins" "$WORK/native"
    cp -r "$ROOT/Native~" "$WORK/native-src/Native~"
    quiet cmake -S "$WORK/native-src/Native~" -B "$WORK/native" -DCMAKE_BUILD_TYPE=Release
    quiet cmake --build "$WORK/native" -j
  fi
  cp "$WORK/native/"libxatlas-unity.* "$WORK/bench/"
}

case "$mode" in
  test)
    native
    dotnet "$WORK/bench/SashaRX.UnityMeshLab.Tests.Editor.dll" test --noresult "$@"
    ;;
  bench)
    models="$1"; out="$2"; methods="${3:-proxy}"; filter="${4:-}"
    if [[ "$methods" == *convex* || "$methods" == *simplified* || "$methods" == *proxy* || "$methods" == *wrap* || "$methods" == *auto* || "$methods" == *apart* || "$methods" == *budget* ]]; then native; fi
    dotnet "$WORK/bench/SashaRX.UnityMeshLab.Tests.Editor.dll" "$models" "$out" "$methods" $filter
    python3 "$HERE/metrics.py" "$out" "hand,$methods"
    ;;
  *)
    sed -n '2,7p' "${BASH_SOURCE[0]}" >&2; exit 2
    ;;
esac
