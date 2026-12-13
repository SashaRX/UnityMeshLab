using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab {
    /// <summary>
    /// The foil alternative to the xatlas unwrap of Remesh &amp; Bake's Unwrap stage. foil returns a UV per
    /// corner; this turns it into the same split-vertex geometry the xatlas path returns (positions, averaged
    /// normals, UV0, tangents, chart ids), so chart repair, final normals and the bake run on it unchanged.
    /// </summary>
    internal static class FoilUnwrap {
        // foil packs on a 1024-cell board with at most 16 cells between islands (Native~/foil pins the commit).
        const int PackerBoard = 1024, PackerMaxGapCells = 16;

        /// <summary>The widest gap, in texels of the atlas, foil's packer can leave between islands.</summary>
        internal static int MaxPadding(int textureResolution) => Math.Max(1, PackerMaxGapCells * textureResolution / PackerBoard);

        internal static RemeshNative.Geometry Unwrap(RemeshNative.IndexedMesh input, RemeshSettings settings, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            int limit = MaxPadding(settings.textureResolution);
            if (settings.padding > limit) {
                UvtLog.Warn($"[Remesh] foil leaves at most {limit} px between islands on a {settings.textureResolution} px atlas; Atlas padding {settings.padding} px is not reached.");
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var native = FoilNative.Unwrap(input.positions, input.indices, settings.padding, settings.textureResolution, 0f, false);
            // foil cannot be interrupted; a Cancel pressed meanwhile takes effect here.
            token.ThrowIfCancellationRequested();
            var geometry = BuildGeometry(input, native.uv, native.cornerUv, token);
            UvtLog.Info(UvtLog.Category.RemeshDiag, FormattableString.Invariant(
                $"[UV] foil unwrap: faces={input.TriangleCount}, charts={geometry.chartCount} (foil reports {native.chartCount}), vertices={input.positions.Length} → {geometry.positions.Length}, padding={settings.padding}px at {settings.textureResolution}px, ms={clock.ElapsedMilliseconds}"));
            return geometry;
        }

        /// <summary>
        /// Builds split vertices from foil's per-corner UVs: one output vertex per distinct (input vertex, UV index)
        /// pair, in first-use order, so every input corner keeps its place and face order is unchanged. Charts are
        /// the connected pieces of the UV layout, numbered in face order. Pure managed: no plugin involved.
        /// </summary>
        internal static RemeshNative.Geometry BuildGeometry(RemeshNative.IndexedMesh input, Vector2[] uv, int[] cornerUv, CancellationToken token) {
            var sourcePositions = input.positions;
            var sourceIndices = input.indices;
            if (uv == null || cornerUv == null || uv.Length == 0 || cornerUv.Length != sourceIndices.Length || sourceIndices.Length % 3 != 0) {
                throw new InvalidOperationException("foil unwrap returned a layout that does not match the input faces.");
            }
            var sourceNormals = input.normals != null && input.normals.Length == sourcePositions.Length
                ? input.normals : MeshGeometry.AveragedNormals(sourcePositions, sourceIndices, token);

            var positions = new List<Vector3>(uv.Length);
            var normals = new List<Vector3>(uv.Length);
            var uvs = new List<Vector2>(uv.Length);
            var indices = new int[sourceIndices.Length];
            var vertexOf = new Dictionary<long, int>(uv.Length);
            // The first output vertex that used each UV index: copies of one welded position share a UV
            // index without sharing an input vertex, and must still land in one chart.
            var firstOfUv = new int[uv.Length];
            for (int i = 0; i < firstOfUv.Length; ++i) {
                firstOfUv[i] = -1;
            }
            var sameUv = new List<(int, int)>();
            for (int corner = 0; corner < sourceIndices.Length; ++corner) {
                if ((corner & 4095) == 0) {
                    token.ThrowIfCancellationRequested();
                }
                int source = sourceIndices[corner], uvIndex = cornerUv[corner];
                if ((uint)source >= (uint)sourcePositions.Length || (uint)uvIndex >= (uint)uv.Length) {
                    throw new InvalidOperationException("foil unwrap returned a UV index outside its own table.");
                }
                long key = ((long)source << 32) | (uint)uvIndex;
                if (!vertexOf.TryGetValue(key, out int vertex)) {
                    vertex = positions.Count;
                    vertexOf[key] = vertex;
                    positions.Add(sourcePositions[source]);
                    normals.Add(sourceNormals[source]);
                    uvs.Add(uv[uvIndex]);
                    if (firstOfUv[uvIndex] < 0) {
                        firstOfUv[uvIndex] = vertex;
                    } else {
                        sameUv.Add((firstOfUv[uvIndex], vertex));
                    }
                }
                indices[corner] = vertex;
            }

            var pieces = new DisjointSet(positions.Count);
            for (int f = 0; f < indices.Length; f += 3) {
                pieces.Union(indices[f], indices[f + 1]);
                pieces.Union(indices[f], indices[f + 2]);
            }
            foreach (var (first, copy) in sameUv) {
                pieces.Union(first, copy);
            }
            var charts = new int[positions.Count];
            var chartOfRoot = new Dictionary<int, int>();
            for (int corner = 0; corner < indices.Length; ++corner) {
                int vertex = indices[corner], root = pieces.Find(vertex);
                if (!chartOfRoot.TryGetValue(root, out int chart)) {
                    chart = chartOfRoot.Count;
                    chartOfRoot[root] = chart;
                }
                charts[vertex] = chart;
            }

            var geometry = new RemeshNative.Geometry {
                positions = positions.ToArray(), normals = normals.ToArray(), uv = uvs.ToArray(),
                tangents = new Vector4[positions.Count], indices = indices, charts = charts, chartCount = chartOfRoot.Count,
            };
            // Tangent frames from the final UV layout, the same rebuild chart merging uses after a re-pack.
            // A vertex it cannot solve keeps a zero direction (w = 1 is only its default handedness) and takes the
            // perpendicular fallback of OrthogonalizeTangents, which tests the direction alone.
            for (int i = 0; i < geometry.tangents.Length; ++i) {
                geometry.tangents[i] = new Vector4(0, 0, 0, 1);
            }
            var every = new HashSet<int>();
            for (int chart = 0; chart < geometry.chartCount; ++chart) {
                every.Add(chart);
            }
            UvChartMerge.RebuildChartTangents(geometry, every, token);
            return geometry;
        }
    }
}
