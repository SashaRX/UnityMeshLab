using System;
using System.Collections.Generic;
using System.Linq;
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
        // less than asked. Where the gap falls short of Space between islands, foil's islands are packed again by xatlas
        // (each island kept as foil cut it, at its texel density), the packer the xatlas path uses. Says what it did.
        static string KeepPadding(RemeshNative.Geometry geometry, RemeshSettings settings, CancellationToken token) {
            if (settings.foilPacking == RemeshFoilPacking.Foil) {
                return "foil's packing kept";
            }
            int limit = MaxPadding(settings.textureResolution);
            string reason = null;
            if (settings.foilPacking == RemeshFoilPacking.Xatlas) {
                reason = "Pack islands is Pack again";
            } else if (settings.padding > limit) {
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
                UvtLog.Info(settings.foilPacking == RemeshFoilPacking.Xatlas
                    ? "[Remesh] Pack islands is Pack again: foil's islands were packed again by xatlas."
                    : $"[Remesh] {reason}, under Space between islands, {settings.padding} px: its islands were packed again by xatlas.");
                return "re-packed by xatlas";
            }
            UvtLog.Warn(settings.foilPacking == RemeshFoilPacking.Xatlas
                ? "[Remesh] Pack islands is Pack again, but xatlas could not pack foil's islands: foil's own layout is kept."
                : $"[Remesh] {reason}, and xatlas could not pack foil's islands again: foil's layout is kept.");
            return "gaps short, kept";
        }

        /// <summary>
        /// The smallest distance, in texels of a <paramref name="textureResolution"/> atlas, between the borders of two
        /// islands, looked for only up to <paramref name="within"/> texels: farther apart gives
        /// <see cref="float.PositiveInfinity"/>, borders that touch or cross give zero. Only island borders are read
        /// (an edge of one face), cut into pieces no longer than a grid cell, so the work follows the borders' length
        /// and a long thin face costs no more than its edges; pieces of one island are never compared.
        /// </summary>
        internal static float SmallestGap(RemeshNative.Geometry geometry, int textureResolution, float within, CancellationToken token) {
            if (geometry.indices.Length < 6 || geometry.chartCount < 2 || textureResolution <= 0 || !(within > 0f)) {
                return float.PositiveInfinity;
            }
            var grid = new GapGrid(geometry, textureResolution, within);
            if (!grid.Fits) {
                return float.PositiveInfinity;
            }
            grid.AddBorders(BorderEdges(geometry.indices, token), token);
            float smallest = grid.Smallest(token);
            return smallest < within ? smallest : float.PositiveInfinity;
        }

        // The edges of one face only, as vertex pairs: an island's outline (vertices are split along UV seams).
        static List<(int, int)> BorderEdges(int[] indices, CancellationToken token) {
            var uses = new Dictionary<long, int>(indices.Length);
            for (int corner = 0; corner < indices.Length; ++corner) {
                if ((corner & 4095) == 0) {
                    token.ThrowIfCancellationRequested();
                }
                int a = indices[corner], b = indices[corner % 3 == 2 ? corner - 2 : corner + 1];
                long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                uses.TryGetValue(key, out int count);
                uses[key] = count + 1;
            }
            var border = new List<(int, int)>();
            foreach (var pair in uses) {
                if (pair.Value == 1) {
                    border.Add(((int)(pair.Key >> 32), (int)(pair.Key & 0xFFFFFFFF)));
                }
            }
            return border;
        }

        // Pieces of island borders in texel space, listed in every cell their box grown by the distance looked
        // for touches; a cell is at least that distance wide and a piece no longer than a cell, so a piece sits in
        // at most 3 × 3 cells, and two pieces closer than the distance always share one.
        sealed class GapGrid {
            const int MaxCellsASide = 2048;
            readonly RemeshNative.Geometry geometry;
            readonly float scale, reach, cell;
            readonly Vector2 origin;
            readonly int columns, rows;
            readonly List<(Vector2 a, Vector2 b, int chart)> pieces = new List<(Vector2, Vector2, int)>();
            readonly Dictionary<int, List<int>> cells = new Dictionary<int, List<int>>();

            internal GapGrid(RemeshNative.Geometry geometry, int textureResolution, float within) {
                this.geometry = geometry;
                scale = textureResolution;
                reach = within;
                Vector2 min = geometry.uv[0], max = geometry.uv[0];
                foreach (var p in geometry.uv) {
                    min = Vector2.Min(min, p);
                    max = Vector2.Max(max, p);
                }
                Vector2 extent = (max - min) * scale;
                cell = Math.Max(reach, Math.Max(extent.x, extent.y) / MaxCellsASide);
                origin = min * scale - new Vector2(reach, reach);
                columns = (int)Math.Ceiling((extent.x + 2 * reach) / cell) + 1;
                rows = (int)Math.Ceiling((extent.y + 2 * reach) / cell) + 1;
            }

            internal bool Fits => cell > 0f && !float.IsInfinity(cell) && (long)columns * rows <= (long)MaxCellsASide * MaxCellsASide * 4;

            internal void AddBorders(List<(int, int)> border, CancellationToken token) {
                for (int i = 0; i < border.Count; ++i) {
                    if ((i & 1023) == 0) {
                        token.ThrowIfCancellationRequested();
                    }
                    var (from, to) = border[i];
                    Vector2 a = geometry.uv[from] * scale, b = geometry.uv[to] * scale;
                    int steps = Math.Max(1, (int)Math.Ceiling(Vector2.Distance(a, b) / cell));
                    for (int s = 0; s < steps; ++s) {
                        Add(Vector2.Lerp(a, b, (float)s / steps), Vector2.Lerp(a, b, (float)(s + 1) / steps), geometry.charts[from]);
                    }
                }
            }

            void Add(Vector2 a, Vector2 b, int chart) {
                int piece = pieces.Count;
                pieces.Add((a, b, chart));
                Vector2 lo = Vector2.Min(a, b) - origin, hi = Vector2.Max(a, b) - origin;
                int x0 = Column(lo.x - reach), x1 = Column(hi.x + reach), y0 = Row(lo.y - reach), y1 = Row(hi.y + reach);
                for (int y = y0; y <= y1; ++y) {
                    for (int x = x0; x <= x1; ++x) {
                        int key = y * columns + x;
                        if (!cells.TryGetValue(key, out var list)) {
                            cells[key] = list = new List<int>(4);
                        }
                        list.Add(piece);
                    }
                }
            }

            int Column(float offset) => Math.Min(columns - 1, Math.Max(0, (int)(offset / cell)));
            int Row(float offset) => Math.Min(rows - 1, Math.Max(0, (int)(offset / cell)));

            internal float Smallest(CancellationToken token) {
                float smallest = float.PositiveInfinity;
                int visited = 0;
                foreach (var list in cells.Values) {
                    if ((++visited & 1023) == 0) {
                        token.ThrowIfCancellationRequested();
                    }
                    // Grouped by island: each piece meets only the pieces of the islands after its own.
                    list.Sort((p, q) => pieces[p].chart.CompareTo(pieces[q].chart));
                    smallest = Math.Min(smallest, SmallestIn(list, token));
                    if (smallest <= 0f) {
                        // Two islands touch or cross: nothing is nearer.
                        return 0f;
                    }
                }
                return smallest;
            }

            // A cell holding many pieces of many islands (thousands of tiny islands packed tight) costs its pairs:
            // the token is looked at every few thousand of them, and the search ends at the first pair that touches.
            float SmallestIn(List<int> list, CancellationToken token) {
                float smallest = float.PositiveInfinity;
                int pairs = 0;
                int nextChart = 0;
                for (int i = 0; i < list.Count; ++i) {
                    var p = pieces[list[i]];
                    if (nextChart <= i) {
                        nextChart = i + 1;
                        while (nextChart < list.Count && pieces[list[nextChart]].chart == p.chart) {
                            ++nextChart;
                        }
                    }
                    for (int j = nextChart; j < list.Count; ++j) {
                        if ((++pairs & 4095) == 0) {
                            token.ThrowIfCancellationRequested();
                        }
                        var q = pieces[list[j]];
                        smallest = Math.Min(smallest, SegmentDistance(p.a, p.b, q.a, q.b));
                        if (smallest <= 0f) {
                            return 0f;
                        }
                    }
                }
                return smallest;
            }

            // Distance between two segments: zero where they cross.
            static float SegmentDistance(Vector2 a, Vector2 b, Vector2 c, Vector2 d) {
                if (Crosses(a, b, c, d)) {
                    return 0f;
                }
                return Mathf.Sqrt(Math.Min(Math.Min(PointToSegment(a, c, d), PointToSegment(b, c, d)),
                    Math.Min(PointToSegment(c, a, b), PointToSegment(d, a, b))));
            }

            static bool Crosses(Vector2 a, Vector2 b, Vector2 c, Vector2 d) {
                float d1 = Side(c, d, a), d2 = Side(c, d, b), d3 = Side(a, b, c), d4 = Side(a, b, d);
                return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
            }

            static float Side(Vector2 a, Vector2 b, Vector2 p) => (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);

            static float PointToSegment(Vector2 p, Vector2 a, Vector2 b) {
                Vector2 ab = b - a;
                float lengthSq = Vector2.Dot(ab, ab);
                float t = lengthSq > 0f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / lengthSq) : 0f;
                return (a + ab * t - p).sqrMagnitude;
            }
        }

        /// <summary>
        /// Builds split vertices from foil's per-corner UVs: one output vertex per distinct (input vertex, UV index)
        /// pair, in first-use order, so every input corner keeps its place and face order is unchanged. Charts are
        /// the connected pieces of the UV layout, numbered in face order. Pure managed: no plugin involved.
        /// </summary>
        internal static RemeshNative.Geometry BuildGeometry(RemeshNative.IndexedMesh input, Vector2[] uv, int[] cornerUv, CancellationToken token) {
            if (uv == null || cornerUv == null || uv.Length == 0 || cornerUv.Length != input.indices.Length || input.indices.Length % 3 != 0) {
                throw new InvalidOperationException("foil unwrap returned a layout that does not match the input faces.");
            }
            var split = new SplitVertices(input, uv, token);
            split.Add(cornerUv, token);
            var charts = NumberCharts(split, out int chartCount);
            var geometry = new RemeshNative.Geometry {
                positions = split.positions.ToArray(), normals = split.normals.ToArray(), uv = split.uvs.ToArray(),
                tangents = new Vector4[split.positions.Count], indices = split.indices, charts = charts, chartCount = chartCount,
            };
            // Tangent frames from the final UV layout, the same rebuild chart merging uses after a re-pack.
            // A vertex it cannot solve keeps a zero direction (w = 1 is only its default handedness) and takes the
            // perpendicular fallback of OrthogonalizeTangents, which tests the direction alone.
            for (int i = 0; i < geometry.tangents.Length; ++i) {
                geometry.tangents[i] = new Vector4(0, 0, 0, 1);
            }
            UvChartMerge.RebuildChartTangents(geometry, new HashSet<int>(Enumerable.Range(0, chartCount)), token);
            return geometry;
        }

        // One output vertex per distinct (input vertex, UV index) pair, in first-use order.
        sealed class SplitVertices {
            internal readonly List<Vector3> positions, normals;
            internal readonly List<Vector2> uvs;
            internal readonly int[] indices;
            // Vertex pairs that share a UV index without sharing an input vertex (copies of one welded
            // position): they must still land in one chart.
            internal readonly List<(int, int)> sameUv = new List<(int, int)>();
            readonly Vector3[] sourcePositions, sourceNormals;
            readonly int[] sourceIndices;
            readonly Vector2[] uv;
            readonly int[] firstOfUv;
            readonly Dictionary<long, int> vertexOf;

            internal SplitVertices(RemeshNative.IndexedMesh input, Vector2[] uv, CancellationToken token) {
                sourcePositions = input.positions;
                sourceIndices = input.indices;
                sourceNormals = input.normals != null && input.normals.Length == sourcePositions.Length
                    ? input.normals : MeshGeometry.AveragedNormals(sourcePositions, sourceIndices, token);
                this.uv = uv;
                positions = new List<Vector3>(uv.Length);
                normals = new List<Vector3>(uv.Length);
                uvs = new List<Vector2>(uv.Length);
                indices = new int[sourceIndices.Length];
                vertexOf = new Dictionary<long, int>(uv.Length);
                firstOfUv = Enumerable.Repeat(-1, uv.Length).ToArray();
            }

            internal void Add(int[] cornerUv, CancellationToken token) {
                for (int corner = 0; corner < sourceIndices.Length; ++corner) {
                    if ((corner & 4095) == 0) {
                        token.ThrowIfCancellationRequested();
                    }
                    indices[corner] = VertexOf(sourceIndices[corner], cornerUv[corner]);
                }
            }

            int VertexOf(int source, int uvIndex) {
                if ((uint)source >= (uint)sourcePositions.Length || (uint)uvIndex >= (uint)uv.Length) {
                    throw new InvalidOperationException("foil unwrap returned a UV index outside its own table.");
                }
                long key = ((long)source << 32) | (uint)uvIndex;
                if (vertexOf.TryGetValue(key, out int vertex)) {
                    return vertex;
                }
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
                return vertex;
            }
        }

        // Charts are the connected pieces of the UV layout, numbered in face order.
        static int[] NumberCharts(SplitVertices split, out int chartCount) {
            var indices = split.indices;
            var pieces = new DisjointSet(split.positions.Count);
            for (int f = 0; f < indices.Length; f += 3) {
                pieces.Union(indices[f], indices[f + 1]);
                pieces.Union(indices[f], indices[f + 2]);
            }
            foreach (var (first, copy) in split.sameUv) {
                pieces.Union(first, copy);
            }
            var charts = new int[split.positions.Count];
            var chartOfRoot = new Dictionary<int, int>();
            foreach (int vertex in indices) {
                int root = pieces.Find(vertex);
                if (!chartOfRoot.TryGetValue(root, out int chart)) {
                    chart = chartOfRoot.Count;
                    chartOfRoot[root] = chart;
                }
                charts[vertex] = chart;
            }
            chartCount = chartOfRoot.Count;
            return charts;
        }
    }
}
