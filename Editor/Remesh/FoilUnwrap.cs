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

        /// <summary>foil's own stretch limit (its symmetric Dirichlet split threshold) when none is set.</summary>
        internal const float DefaultStretchLimit = 4.2f;

        /// <summary>Raised when the result of the same settings changes, so the Unwrap stage runs again.</summary>
        internal const int Revision = 2;

        internal static RemeshNative.Geometry Unwrap(RemeshNative.IndexedMesh input, RemeshSettings settings, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var native = FoilNative.Unwrap(input.positions, input.indices, settings.padding, settings.textureResolution, settings.foilStretchLimit, false);
            // foil cannot be interrupted; a Cancel pressed meanwhile takes effect here (the pipeline stops
            // waiting for it after UiJob.CancelSeconds and leaves it behind).
            token.ThrowIfCancellationRequested();
            var geometry = BuildGeometry(input, native.uv, native.cornerUv, token);
            string packed = KeepPadding(geometry, settings, token);
            UvtLog.Info(UvtLog.Category.RemeshDiag, FormattableString.Invariant(
                $"[UV] foil unwrap: faces={input.TriangleCount}, charts={geometry.chartCount} (foil reports {native.chartCount}), vertices={input.positions.Length} → {geometry.positions.Length}, padding={settings.padding}px at {settings.textureResolution}px, stretch limit={settings.foilStretchLimit}, {packed}, ms={clock.ElapsedMilliseconds}"));
            return geometry;
        }

        // foil's packer leaves at most MaxPadding between islands and, on meshes with thousands of tiny islands,
        // less than asked. Where the gap falls short of Atlas padding, foil's islands are packed again by xatlas
        // (each island kept as foil cut it, at its texel density), the packer the xatlas path uses. Says what it did.
        static string KeepPadding(RemeshNative.Geometry geometry, RemeshSettings settings, CancellationToken token) {
            int limit = MaxPadding(settings.textureResolution);
            string reason = null;
            if (settings.padding > limit) {
                reason = $"foil leaves at most {limit} px between islands at {settings.textureResolution} px";
            } else {
                // Half a texel of slack: foil places islands on its own grid, so a gap a rounding short is kept.
                float smallest = SmallestGap(geometry, settings.textureResolution, settings.padding, token);
                if (smallest < settings.padding - 0.5f) {
                    reason = FormattableString.Invariant($"foil left {Math.Max(0f, smallest):0.#} px between two islands");
                }
            }
            if (reason == null) {
                return "gaps kept";
            }
            if (UvChartMerge.RepackForRepair(geometry, settings, token)) {
                UvtLog.Info($"[Remesh] {reason}, under Atlas padding {settings.padding} px: its islands were packed again by xatlas.");
                return "re-packed by xatlas";
            }
            UvtLog.Warn($"[Remesh] {reason}, under Atlas padding {settings.padding} px, and xatlas could not pack its islands again: foil's layout is kept.");
            return "gaps short, kept";
        }

        /// <summary>
        /// The smallest distance, in texels of a <paramref name="textureResolution"/> atlas, between two faces of
        /// different islands, looked for only up to <paramref name="within"/> texels: farther apart gives
        /// <see cref="float.PositiveInfinity"/>, and faces of two islands that overlap give zero or less. Faces are
        /// sorted into a grid of cells at least <paramref name="within"/> wide, so only faces that share a cell are compared.
        /// </summary>
        internal static float SmallestGap(RemeshNative.Geometry geometry, int textureResolution, float within, CancellationToken token) {
            var uv = geometry.uv;
            var indices = geometry.indices;
            int faces = indices.Length / 3;
            if (faces < 2 || geometry.chartCount < 2 || textureResolution <= 0 || !(within > 0f)) {
                return float.PositiveInfinity;
            }
            float reach = within / textureResolution;
            // A cell no narrower than the distance looked for, and at most 512 cells a side. The grid starts
            // 'reach' below the layout and a face is listed in every cell its box grown by 'reach' touches,
            // so two faces closer than 'reach' always share one.
            float cell = Math.Max(reach, 1f / 512f);
            Vector2 min = uv[0], max = uv[0];
            foreach (var p in uv) {
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            int columns = Math.Max(1, (int)Math.Ceiling((max.x - min.x + 2 * reach) / cell));
            int rows = Math.Max(1, (int)Math.Ceiling((max.y - min.y + 2 * reach) / cell));
            if ((long)columns * rows > 4_000_000L) {
                return float.PositiveInfinity;
            }
            var cells = new Dictionary<int, List<int>>();
            var boxes = new Rect[faces];
            for (int f = 0; f < faces; ++f) {
                if ((f & 4095) == 0) {
                    token.ThrowIfCancellationRequested();
                }
                Vector2 a = uv[indices[f * 3]], b = uv[indices[f * 3 + 1]], c = uv[indices[f * 3 + 2]];
                Vector2 lo = Vector2.Min(a, Vector2.Min(b, c)), hi = Vector2.Max(a, Vector2.Max(b, c));
                boxes[f] = Rect.MinMaxRect(lo.x, lo.y, hi.x, hi.y);
                int x0 = Cell(lo.x - min.x, cell, columns), x1 = Cell(hi.x - min.x + 2 * reach, cell, columns);
                int y0 = Cell(lo.y - min.y, cell, rows), y1 = Cell(hi.y - min.y + 2 * reach, cell, rows);
                for (int y = y0; y <= y1; ++y) {
                    for (int x = x0; x <= x1; ++x) {
                        int key = y * columns + x;
                        if (!cells.TryGetValue(key, out var list)) {
                            cells[key] = list = new List<int>(4);
                        }
                        list.Add(f);
                    }
                }
            }
            float smallest = float.PositiveInfinity;
            int compared = 0;
            foreach (var list in cells.Values) {
                for (int i = 0; i < list.Count; ++i) {
                    int f = list[i];
                    int chart = geometry.charts[indices[f * 3]];
                    for (int j = i + 1; j < list.Count; ++j) {
                        int g = list[j];
                        if (geometry.charts[indices[g * 3]] == chart || BoxGap(boxes[f], boxes[g]) >= reach) {
                            continue;
                        }
                        if ((++compared & 4095) == 0) {
                            token.ThrowIfCancellationRequested();
                        }
                        float d = UvChartClearance.Distance(uv[indices[f * 3]], uv[indices[f * 3 + 1]], uv[indices[f * 3 + 2]],
                            uv[indices[g * 3]], uv[indices[g * 3 + 1]], uv[indices[g * 3 + 2]]) * textureResolution;
                        if (d < smallest) {
                            smallest = d;
                        }
                    }
                }
            }
            return smallest < within ? smallest : float.PositiveInfinity;
        }

        static int Cell(float offset, float cell, int count) => Math.Min(count - 1, Math.Max(0, (int)(offset / cell)));

        static float BoxGap(Rect a, Rect b) {
            float dx = Math.Max(0f, Math.Max(a.xMin - b.xMax, b.xMin - a.xMax));
            float dy = Math.Max(0f, Math.Max(a.yMin - b.yMax, b.yMin - a.yMax));
            return Mathf.Sqrt(dx * dx + dy * dy);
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
