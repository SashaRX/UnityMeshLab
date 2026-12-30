// VertexSmoothing.cs — the vertex paint library's blurs of a scalar per vertex: along the mesh's
// edges (stopping at hard edges and UV seams unless told to cross them), and in space within a
// radius, crossing everything. Pure arrays in and out, safe on a worker. The Vertex AO bake's
// post-processing (VertexAOBaker.BlurAO / BlurAO3D) and the layer stack's blurs both use these.
//
// Finding which vertices are blurred together is nearly all of a blur's time and does not depend on the values: EdgeLinks
// and SpaceGrid hold it, for whoever blurs one mesh more than once (VertexPaintMesh and VertexAOAdjustment keep theirs).
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class VertexSmoothing
    {
        // Seam matching is a best-effort supplement to triangle adjacency. Bounding the
        // position-matched candidates per vertex prevents dense or degenerate meshes from
        // creating a quadratic number of comparisons and neighbor entries.
        const int MaxSeamCandidatesPerVertex = 256;

        // The matched cap above only counts candidates that actually connect, so a
        // vertex surrounded by thousands of near-but-not-matching candidates still
        // scanned its whole neighbourhood — the quadratic worst case the cap was
        // meant to remove. This second, larger cap bounds the candidates *examined*,
        // whether they match or not.
        const int MaxSeamComparisonsPerVertex = 4096;

        // Keeps the editor-triggered 3D spatial blur bounded when the grid degenerates
        // into a single cell (tiny radius on a dense mesh, or fully coincident vertices).
        const int MaxSpatialNeighborsPerVertex = 256;

        // A vertex's own cell and the ones around it.
        const int CellsAround = 27;

        /// <summary>
        /// Blur along the mesh's edges, <paramref name="iterations"/> passes, each moving a vertex
        /// <paramref name="strength"/> of the way to its neighbours' mean. Vertices at one position
        /// (a seam's two sides) are neighbours when the hard-edge and UV-seam switches allow it.
        /// </summary>
        internal static float[] Edges(float[] ao, int[] triangles, int vertexCount, int iterations, float strength,
            Vector3[] positions = null, Vector3[] normals = null, Vector2[] uv0 = null,
            bool crossHardEdges = true, bool crossUvSeams = true)
        {
            if (ao == null || iterations <= 0) return ao;
            return new EdgeLinks(triangles, vertexCount, positions, normals, uv0, crossHardEdges, crossUvSeams).Blur(ao, iterations, strength);
        }

        /// <summary>
        /// Blur in space: each vertex moves towards the mean of the vertices within the radius, nearer ones weighing more.
        /// Null when <paramref name="cancelled"/> says so before a pass.
        /// </summary>
        internal static float[] Space(float[] ao, Vector3[] positions, int iterations, float strength, float radius, Func<bool> cancelled = null)
        {
            if (ao == null || positions == null || iterations <= 0 || radius <= 0) return ao;
            if (positions.Length != ao.Length) return ao;
            return new SpaceGrid(positions, radius).Blur(ao, iterations, strength, cancelled);
        }

        /// <summary>A blur's settings applied to a scalar per vertex of a mesh: the edge passes, then the space passes.</summary>
        internal static float[] Apply(float[] values, VertexPaintMesh mesh, VertexColorBlur blur)
        {
            if (values == null || blur == null || !blur.IsOn) return values;
            if (blur.edgePasses > 0)
                values = mesh.EdgeLinks(blur.crossHardEdges, blur.crossUvSeams).Blur(values, blur.edgePasses, blur.edgeStrength);
            if (blur.spacePasses > 0 && blur.spaceRadius > 0f)
                values = mesh.SpaceGrid(blur.spaceRadius).Blur(values, blur.spacePasses, blur.spaceStrength);
            return values;
        }

        /// <summary>A blur's settings applied in place to the components of colours that <paramref name="write"/> (R, G, B, A; null: all) marks.</summary>
        internal static void Apply(Color[] colors, VertexPaintMesh mesh, VertexColorBlur blur, bool[] write = null)
        {
            if (colors == null || blur == null || !blur.IsOn) return;
            var channel = new float[colors.Length];
            for (int c = 0; c < 4; c++)
            {
                if (write != null && !write[c]) continue;
                for (int i = 0; i < colors.Length; i++) channel[i] = colors[i][c];
                var blurred = Apply(channel, mesh, blur);
                for (int i = 0; i < colors.Length; i++) { var col = colors[i]; col[c] = blurred[i]; colors[i] = col; }
            }
        }

        /// <summary>The vertices each vertex of a mesh is blurred with along the edges.</summary>
        internal sealed class EdgeLinks
        {
            // The neighbours of vertex v are linked[starts[v]] up to linked[starts[v + 1]], in the order they were found.
            readonly int[] starts, linked;

            internal EdgeLinks(int[] triangles, int vertexCount, Vector3[] positions, Vector3[] normals, Vector2[] uv0,
                bool crossHardEdges, bool crossUvSeams)
            {
                // Mesh attributes are optional and Unity may return empty arrays when they
                // are not stored. Treat incomplete attributes as unavailable so seam
                // comparisons never index past their bounds.
                if (normals != null && normals.Length != vertexCount) normals = null;
                if (uv0 != null && uv0.Length != vertexCount) uv0 = null;

                // The two vertices of each seam pair, one after the other.
                var seams = new List<int>();
                if (positions != null && positions.Length == vertexCount && (crossHardEdges || crossUvSeams))
                    FindSeams(positions, normals, uv0, crossHardEdges, crossUvSeams, seams);

                // Room for every neighbour a vertex can get: two a triangle, one a seam pair.
                starts = new int[vertexCount + 1];
                foreach (int v in triangles) starts[v + 1] += 2;
                foreach (int v in seams) starts[v + 1]++;
                for (int v = 0; v < vertexCount; v++) starts[v + 1] += starts[v];
                linked = new int[starts[vertexCount]];
                var ends = new int[vertexCount];
                Array.Copy(starts, ends, vertexCount);

                for (int t = 0; t < triangles.Length; t += 3)
                {
                    int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                    Link(ends, a, b);
                    Link(ends, a, c);
                    Link(ends, b, c);
                }
                for (int i = 0; i < seams.Count; i += 2) Link(ends, seams[i], seams[i + 1]);

                // Two triangles share most edges: the room they left goes.
                int used = 0;
                for (int v = 0; v < vertexCount; v++)
                {
                    int from = starts[v], count = ends[v] - from;
                    Array.Copy(linked, from, linked, used, count);
                    starts[v] = used;
                    used += count;
                }
                starts[vertexCount] = used;
                Array.Resize(ref linked, used);
            }

            void Link(int[] ends, int a, int b)
            {
                Add(ends, a, b);
                Add(ends, b, a);
            }

            void Add(int[] ends, int to, int other)
            {
                int from = starts[to];
                if (Array.IndexOf(linked, other, from, ends[to] - from) < 0) linked[ends[to]++] = other;
            }

            // Tolerances of a seam: how near two of its vertices stand (FBX floats), how alike their normals (cos ~26°) and their
            // UV0 are when an edge between them is no hard edge and no UV seam.
            const float SeamPositionEps = 1e-4f, SeamNormalDot = 0.9f, SeamUvEps = 1e-4f;

            // The pairs of vertices at one position that the hard-edge and UV-seam switches let the blur cross, the two of a
            // pair one after the other in seams.
            static void FindSeams(Vector3[] positions, Vector3[] normals, Vector2[] uv0, bool crossHardEdges, bool crossUvSeams, List<int> seams)
            {
                const float cellSize = SeamPositionEps * 10f;  // grid cell larger than epsilon
                var posMap = new Dictionary<Vector3Int, List<int>>(GridKeyComparer.Cell3);
                for (int i = 0; i < positions.Length; i++)
                {
                    // Use RoundToInt for stable bucketing at cell boundaries
                    var key = Vector3Int.RoundToInt(positions[i] / cellSize);
                    if (!posMap.TryGetValue(key, out var list))
                    {
                        list = new List<int>();
                        posMap[key] = list;
                    }
                    list.Add(i);
                }

                // Check every vertex against its own cell + the 26 neighbors. Pairs are
                // considered once (at their lower index); only candidates that actually
                // sit on top of the vertex consume the per-vertex budget.
                for (int vi = 0; vi < positions.Length; vi++)
                {
                    var scaled = positions[vi] / cellSize;
                    var own = Vector3Int.RoundToInt(scaled);
                    int matched = 0;
                    int examined = 0;
                    // A cell beside the vertex's own along an axis can hold a vertex within the tolerance only
                    // when the vertex is that near the boundary between them (with room for rounding):
                    // the others are not looked into, which leaves every match and its order as it was.
                    int nearX = Near(scaled.x, own.x), nearY = Near(scaled.y, own.y), nearZ = Near(scaled.z, own.z);

                    // The 27 cells around, x slowest and z fastest.
                    for (int k = 0; k < 27 && matched < MaxSeamCandidatesPerVertex
                                           && examined < MaxSeamComparisonsPerVertex; k++)
                    {
                        var step = new Vector3Int(k / 9 - 1, k / 3 % 3 - 1, k % 3 - 1);
                        if (!Reaches(nearX, step.x) || !Reaches(nearY, step.y) || !Reaches(nearZ, step.z)) continue;
                        if (!posMap.TryGetValue(own + step, out var group)) continue;

                        for (int i = 0; i < group.Count && matched < MaxSeamCandidatesPerVertex
                                                        && examined < MaxSeamComparisonsPerVertex; i++)
                        {
                            int vj = group[i];
                            if (vj <= vi) continue;

                            examined++;
                            if ((positions[vi] - positions[vj]).sqrMagnitude > SeamPositionEps * SeamPositionEps) continue;
                            matched++;
                            if ((crossHardEdges || SameNormal(normals, vi, vj)) && (crossUvSeams || SameUv(uv0, vi, vj)))
                            {
                                seams.Add(vi);
                                seams.Add(vj);
                            }
                        }
                    }
                }
            }

            static bool SameNormal(Vector3[] normals, int a, int b) => normals == null || Vector3.Dot(normals[a], normals[b]) >= SeamNormalDot;
            static bool SameUv(Vector2[] uv0, int a, int b) => uv0 == null || (uv0[a] - uv0[b]).sqrMagnitude < SeamUvEps * SeamUvEps;

            // Where a vertex stands in its seam cell (offset from the cell's centre, in cells, -0.5 to 0.5):
            // -1 near the lower side, +1 near the upper, 0 near neither, 2 both where the float is too coarse
            // to tell (far from the origin). The tolerance is a tenth of a cell, and a fifth is taken so that
            // rounding never leaves out a cell a match is in.
            const float SeamReach = 0.2f;
            static int Near(float scaled, int cell)
            {
                if (!(Mathf.Abs(scaled) < 1e5f)) return 2;
                float offset = scaled - cell;
                return offset <= -0.5f + SeamReach ? -1 : offset >= 0.5f - SeamReach ? 1 : 0;
            }
            static bool Reaches(int near, int step) => step == 0 || near == 2 || step == near;

            /// <summary>
            /// The values after <paramref name="iterations"/> passes, each moving a vertex <paramref name="strength"/> of the
            /// way to its neighbours' mean. The array given stays as it is.
            /// </summary>
            internal float[] Blur(float[] values, int iterations, float strength)
            {
                int vertexCount = starts.Length - 1;
                float[] src = (float[])values.Clone();
                float[] dst = new float[vertexCount];

                // Each pass reads the last one and writes a vertex's own value: on the cores, the same values.
                var cores = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
                for (int iter = 0; iter < iterations; iter++)
                {
                    float[] from = src, to = dst;
                    Parallel.For(0, vertexCount, cores, v =>
                    {
                        int start = starts[v], end = starts[v + 1];
                        if (start == end) { to[v] = from[v]; return; }
                        float avg = 0;
                        for (int n = start; n < end; n++)
                            avg += from[linked[n]];
                        avg /= end - start;
                        to[v] = Mathf.Lerp(from[v], avg, strength);
                    });
                    (src, dst) = (dst, src);
                }
                return src;
            }
        }

        /// <summary>The vertices of a mesh by the cells of a grid as wide as a blur's radius.</summary>
        internal sealed class SpaceGrid
        {
            readonly Vector3[] positions;
            readonly Dictionary<Vector3Int, List<int>> cells = new Dictionary<Vector3Int, List<int>>(GridKeyComparer.Cell3);

            internal readonly float radius;

            internal SpaceGrid(Vector3[] positions, float radius)
            {
                this.positions = positions;
                this.radius = radius;
                for (int i = 0; i < positions.Length; i++)
                {
                    var key = Vector3Int.FloorToInt(positions[i] / radius);
                    if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<int>();
                    list.Add(i);
                }
            }

            /// <summary>
            /// The values after <paramref name="iterations"/> passes, each moving a vertex <paramref name="strength"/> of the
            /// way to the mean of the vertices within the radius, nearer ones weighing more. The array given stays as it is.
            /// Null when <paramref name="cancelled"/> says so before a pass.
            /// </summary>
            internal float[] Blur(float[] values, int iterations, float strength, Func<bool> cancelled = null)
            {
                float[] src = (float[])values.Clone();
                float[] dst = new float[src.Length];
                for (int iter = 0; iter < iterations; iter++)
                {
                    if (cancelled != null && cancelled()) return null;
                    float[] from = src, to = dst;
                    Parallel.For(0, from.Length, () => new List<int>[CellsAround], (v, _, around) =>
                    {
                        to[v] = Mathf.Lerp(from[v], MeanAround(from, v, around), strength);
                        return around;
                    }, _ => { });
                    (src, dst) = (dst, src);
                }
                return src;
            }

            // The weighed mean of v and the vertices around it; around is room for the cells looked into, the thread's own.
            float MeanAround(float[] values, int v, List<int>[] around)
            {
                int count = CellsNear(v, around, out int total);
                float weights = 1f, sum = values[v]; // its own value
                if (total - 1 > MaxSpatialNeighborsPerVertex)
                {
                    // More of them than are looked at: as many as the budget holds, evenly spread over all the cells, so that no
                    // side of the vertex counts more than another. Where they begin differs from vertex to vertex.
                    int c = 0, before = 0;
                    for (int i = 0; i < MaxSpatialNeighborsPerVertex; i++)
                    {
                        int at = (int)(((long)i * total + v % total) / MaxSpatialNeighborsPerVertex);
                        while (at >= before + around[c].Count) before += around[c++].Count;
                        Add(values, v, around[c][at - before], ref sum, ref weights);
                    }
                }
                else
                    for (int c = 0; c < count; c++)
                    {
                        int start = v % around[c].Count;
                        for (int offset = 0; offset < around[c].Count; offset++)
                            Add(values, v, around[c][(start + offset) % around[c].Count], ref sum, ref weights);
                    }
                return sum / weights;
            }

            // The cells that hold vertices around v and its own, x slowest and z fastest, and how many vertices they have together.
            int CellsNear(int v, List<int>[] around, out int total)
            {
                var own = Vector3Int.FloorToInt(positions[v] / radius);
                int count = 0;
                total = 0;
                for (int k = 0; k < CellsAround; k++)
                {
                    if (!cells.TryGetValue(own + new Vector3Int(k / 9 - 1, k / 3 % 3 - 1, k % 3 - 1), out var cell)) continue;
                    around[count++] = cell;
                    total += cell.Count;
                }
                return count;
            }

            void Add(float[] values, int v, int other, ref float sum, ref float weights)
            {
                if (other == v) return;
                float distSq = (positions[other] - positions[v]).sqrMagnitude;
                if (distSq >= radius * radius) return;

                // Linear falloff: closer = more weight
                float w = 1f - Mathf.Sqrt(distSq) / radius;
                weights += w;
                sum += values[other] * w;
            }
        }
    }
}
