#!/bin/sh
# Builds the backends into OUT with clang: build.sh <tinybvh folder> <out folder>. Fused operations stay off where the edge
# functions must agree between two triangles (wide, burst_port); tinybvh asks for AVX2 and FMA and uses them itself.
set -e
HERE=$(cd "$(dirname "$0")" && pwd); TINY=$1; OUT=$2; mkdir -p "$OUT"
F="-std=c++17 -O3 -DNDEBUG -fPIC -shared -fvisibility=hidden -w -mavx2 -mfma"
clang++ $F -ffp-contract=off "$HERE/wide.cpp" -o "$OUT/libwide.so" &
clang++ $F -ffp-contract=off "$HERE/burst_port.cpp" -o "$OUT/libburst_port.so" &
clang++ $F -ffp-contract=off -I"$TINY" -DTINY_WIDE "$HERE/tinybvh_rays.cpp" -o "$OUT/libtiny4.so" -lpthread &
clang++ $F -ffp-contract=off -I"$TINY" -DTINY_WIDE -DTINY_HQ "$HERE/tinybvh_rays.cpp" -o "$OUT/libtiny4hq.so" -lpthread &
clang++ $F -ffp-contract=off -I"$TINY" "$HERE/tinybvh_rays.cpp" -o "$OUT/libtiny2wt.so" -lpthread &
wait
