// VertexSmoothing.cs — the vertex paint library's blurs of a scalar per vertex: along the mesh's
// edges (stopping at hard edges and UV seams unless told to cross them), and in space within a
// radius, crossing everything. Pure arrays in and out, safe on a worker. The Vertex AO bake's
// post-processing (VertexAOBaker.BlurAO / BlurAO3D) and the layer stack's blurs both use these.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.UnityMeshLab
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

            // Mesh attributes are optional and Unity may return empty arrays when they
            // are not stored. Treat incomplete attributes as unavailable so seam
            // comparisons never index past their bounds.
            if (normals != null && normals.Length != vertexCount) normals = null;
            if (uv0 != null && uv0.Length != vertexCount) uv0 = null;

            // Build adjacency: vertex → set of neighbor vertices
            var neighbors = new List<int>[vertexCount];
            for (int i = 0; i < vertexCount; i++)
                neighbors[i] = new List<int>();

            // Triangle-based adjacency
            for (int t = 0; t < triangles.Length; t += 3)
            {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                AddNeighbor(neighbors, a, b);
                AddNeighbor(neighbors, a, c);
                AddNeighbor(neighbors, b, c);
            }

            // Connect position-duplicate vertices across seams
            if (positions != null && positions.Length == vertexCount && (crossHardEdges || crossUvSeams))
            {
                const float posEps = 1e-4f;    // position match tolerance (FBX floats)
                const float posEpsSq = posEps * posEps;
                const float normThresh = 0.9f;  // cos ~26°
                const float uvEps = 1e-4f;
                float cellSize = posEps * 10f;  // grid cell larger than epsilon

                var posMap = new Dictionary<Vector3Int, List<int>>(GridKeyComparer.Cell3);
                for (int i = 0; i < vertexCount; i++)
                {
                    // Use RoundToInt for stable bucketing at cell boundaries
                    int cx = Mathf.RoundToInt(positions[i].x / cellSize);
                    int cy = Mathf.RoundToInt(positions[i].y / cellSize);
                    int cz = Mathf.RoundToInt(positions[i].z / cellSize);
                    var key = new Vector3Int(cx, cy, cz);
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
                for (int vi = 0; vi < vertexCount; vi++)
                {
                    var p = positions[vi];
                    int bx = Mathf.RoundToInt(p.x / cellSize);
                    int by = Mathf.RoundToInt(p.y / cellSize);
                    int bz = Mathf.RoundToInt(p.z / cellSize);
                    int matched = 0;
                    int examined = 0;
                    // A cell beside the vertex's own along an axis can hold a vertex within posEps only
                    // when the vertex is that near the boundary between them (with room for rounding):
                    // the others are not looked into, which leaves every match and its order as it was.
                    int nearX = Near(p.x / cellSize, bx), nearY = Near(p.y / cellSize, by), nearZ = Near(p.z / cellSize, bz);

                    // The 27 cells around, x slowest and z fastest.
                    for (int k = 0; k < 27 && matched < MaxSeamCandidatesPerVertex
                                           && examined < MaxSeamComparisonsPerVertex; k++)
                    {
                        if (!Reaches(nearX, k / 9 - 1) || !Reaches(nearY, k / 3 % 3 - 1) || !Reaches(nearZ, k % 3 - 1)) continue;
                        var nkey = new Vector3Int(bx + k / 9 - 1, by + k / 3 % 3 - 1, bz + k % 3 - 1);
                        if (!posMap.TryGetValue(nkey, out var group)) continue;

                        for (int i = 0; i < group.Count && matched < MaxSeamCandidatesPerVertex
                                                        && examined < MaxSeamComparisonsPerVertex; i++)
                        {
                            int vj = group[i];
                            if (vj <= vi) continue;

                            examined++;
                            if (TryConnectSeamVerts(neighbors, positions, normals, uv0,
                                    vi, vj, posEpsSq, normThresh, uvEps,
                                    crossHardEdges, crossUvSeams))
                                matched++;
                        }
                    }
                }
            }

            float[] src = (float[])ao.Clone();
            float[] dst = new float[vertexCount];

            // Each pass reads the last one and writes a vertex's own value: on the cores, the same values.
            var cores = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
            for (int iter = 0; iter < iterations; iter++)
            {
                float[] from = src, to = dst;
                Parallel.For(0, vertexCount, cores, v =>
                {
                    var nb = neighbors[v];
                    if (nb.Count == 0) { to[v] = from[v]; return; }
                    float avg = 0;
                    for (int n = 0; n < nb.Count; n++)
                        avg += from[nb[n]];
                    avg /= nb.Count;
                    to[v] = Mathf.Lerp(from[v], avg, strength);
                });
                var tmp = src; src = dst; dst = tmp;
            }
            return src;
        }

        /// <summary>Blur in space: each vertex moves towards the mean of the vertices within the radius, nearer ones weighing more.</summary>
        internal static float[] Space(float[] ao, Vector3[] positions, int iterations, float strength, float radius)
        {
            if (ao == null || positions == null || iterations <= 0 || radius <= 0) return ao;
            int count = ao.Length;
            if (positions.Length != count) return ao;

            // Build spatial grid for fast neighbor lookup
            float cellSize = radius;
            var grid = new Dictionary<long, List<int>>();
            for (int i = 0; i < count; i++)
            {
                long key = SpatialKey(positions[i], cellSize);
                if (!grid.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    grid[key] = list;
                }
                list.Add(i);
            }

            float radiusSq = radius * radius;
            float[] src = (float[])ao.Clone();
            float[] dst = new float[count];

            for (int iter = 0; iter < iterations; iter++)
            {
                Parallel.For(0, count, v =>
                {
                    Vector3 p = positions[v];
                    int cx = Mathf.FloorToInt(p.x / cellSize);
                    int cy = Mathf.FloorToInt(p.y / cellSize);
                    int cz = Mathf.FloorToInt(p.z / cellSize);

                    float weightSum = 1f; // self weight
                    float aoSum = src[v];
                    int checks = 0;

                    // 27-cell neighborhood, with a per-vertex candidate budget so dense
                    // cells cannot turn this into O(n²).
                    for (int k = 0; k < 27 && checks < MaxSpatialNeighborsPerVertex; k++)
                    {
                        long nkey = PackKey(cx + k / 9 - 1, cy + k / 3 % 3 - 1, cz + k % 3 - 1);
                        if (!grid.TryGetValue(nkey, out var cell)) continue;
                        // Rotate the sample window per vertex so a cell that exceeds the
                        // budget does not always contribute its lowest indices.
                        int start = cell.Count > 0 ? v % cell.Count : 0;
                        for (int offset = 0;
                             offset < cell.Count && checks < MaxSpatialNeighborsPerVertex;
                             offset++)
                        {
                            int ci = (start + offset) % cell.Count;
                            int ni = cell[ci];
                            if (ni == v) continue;
                            checks++;
                            float distSq = (positions[ni] - p).sqrMagnitude;
                            if (distSq >= radiusSq) continue;

                            // Linear falloff: closer = more weight
                            float w = 1f - Mathf.Sqrt(distSq) / radius;
                            weightSum += w;
                            aoSum += src[ni] * w;
                        }
                    }

                    float avg = aoSum / weightSum;
                    dst[v] = Mathf.Lerp(src[v], avg, strength);
                });

                var tmp = src; src = dst; dst = tmp;
            }
            return src;
        }

        /// <summary>A blur's settings applied to a scalar per vertex of a mesh: the edge passes, then the space passes.</summary>
        internal static float[] Apply(float[] values, VertexPaintMesh mesh, VertexColorBlur blur)
        {
            if (values == null || blur == null || !blur.IsOn) return values;
            if (blur.edgePasses > 0)
                values = Edges(values, mesh.AllTriangles, mesh.VertexCount, blur.edgePasses, blur.edgeStrength,
                    mesh.positions, mesh.normals, mesh.uvs[0], blur.crossHardEdges, blur.crossUvSeams);
            if (blur.spacePasses > 0 && blur.spaceRadius > 0f)
                values = Space(values, mesh.positions, blur.spacePasses, blur.spaceStrength, blur.spaceRadius);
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

        static long SpatialKey(Vector3 p, float cellSize)
        {
            return PackKey(
                Mathf.FloorToInt(p.x / cellSize),
                Mathf.FloorToInt(p.y / cellSize),
                Mathf.FloorToInt(p.z / cellSize));
        }

        static long PackKey(int x, int y, int z)
        {
            return ((long)x * 73856093L) ^ ((long)y * 19349663L) ^ ((long)z * 83492791L);
        }

        /// <summary>
        /// Connects two seam candidates when their attributes allow it.
        /// Returns true when the two vertices share a position (i.e. the candidate was
        /// a real seam duplicate), regardless of whether it was finally connected.
        /// </summary>
        static bool TryConnectSeamVerts(List<int>[] neighbors,
            Vector3[] positions, Vector3[] normals, Vector2[] uv0,
            int vi, int vj, float posEpsSq, float normThresh, float uvEps,
            bool crossHardEdges, bool crossUvSeams)
        {
            if ((positions[vi] - positions[vj]).sqrMagnitude > posEpsSq) return false;

            bool normalsMatch = normals == null ||
                Vector3.Dot(normals[vi], normals[vj]) >= normThresh;
            bool uvsMatch = uv0 == null ||
                (uv0[vi] - uv0[vj]).sqrMagnitude < uvEps * uvEps;

            if ((normalsMatch || crossHardEdges) && (uvsMatch || crossUvSeams))
                AddNeighbor(neighbors, vi, vj);

            return true;
        }

        // Where a vertex stands in its seam cell (offset from the cell's centre, in cells, -0.5 to 0.5):
        // -1 near the lower side, +1 near the upper, 0 near neither, 2 both where the float is too coarse
        // to tell (far from the origin). posEps is a tenth of a cell, and a fifth is taken so that
        // rounding never leaves out a cell a match is in.
        const float SeamReach = 0.2f;
        static int Near(float scaled, int cell)
        {
            if (!(Mathf.Abs(scaled) < 1e5f)) return 2;
            float offset = scaled - cell;
            return offset <= -0.5f + SeamReach ? -1 : offset >= 0.5f - SeamReach ? 1 : 0;
        }
        static bool Reaches(int near, int step) => step == 0 || near == 2 || step == near;

        static void AddNeighbor(List<int>[] neighbors, int a, int b)
        {
            if (!neighbors[a].Contains(b)) neighbors[a].Add(b);
            if (!neighbors[b].Contains(a)) neighbors[b].Add(a);
        }
    }
}
