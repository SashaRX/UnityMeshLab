// VertexLodMatch.cs — per-vertex values made to agree across a model's LODs: each vertex of a lower LOD takes
// the value of the nearest point of the first LOD's surface (facing its way), interpolated over that triangle's
// corners. A switch between LODs then shows the same colours, AO or lighting where the surfaces meet.
// Pure data in and out (VertexPaintMesh in the model's frame), safe on a worker.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class VertexLodMatch
    {
        /// <summary>Where a vertex of a lower LOD reads its value: three corners of a first-LOD triangle and
        /// their weights. <c>mesh0 &lt; 0</c>: the vertex keeps its own value.</summary>
        internal struct Sample
        {
            public int mesh0, vertex0, mesh1, vertex1, mesh2, vertex2;
            public Vector3 weights;
            public bool IsSet => mesh0 >= 0;
        }

        // A surface found facing away from the vertex's normal by more than this is passed over while one facing
        // its way is near: a thin wall's other side is not read.
        const float NormalDotMin = 0.2f;

        /// <summary>
        /// For every vertex of every mesh above the lowest LOD index present, the first-LOD point it reads. A mesh
        /// of the first LOD, or any mesh when only one LOD is present, maps to null (it keeps its values).
        /// </summary>
        public static Sample[][] Map(IReadOnlyList<VertexPaintMesh> meshes, Func<bool> cancelled = null)
        {
            if (meshes == null) return null;
            var map = new Sample[meshes.Count][];
            int first = int.MaxValue, last = int.MinValue;
            foreach (var m in meshes)
            {
                if (m == null || m.VertexCount == 0) continue;
                first = Math.Min(first, m.lodIndex);
                last = Math.Max(last, m.lodIndex);
            }
            if (first >= last) return map;

            // The first LOD's triangles as one surface; each triangle remembers its mesh and corners.
            var points = new List<Vector3>();
            var triangles = new List<int>();
            var faceNormals = new List<Vector3>();
            var cornerMesh = new List<int>();
            var cornerVertex = new List<int>();
            for (int m = 0; m < meshes.Count; m++)
            {
                var mesh = meshes[m];
                if (mesh == null || mesh.lodIndex != first || mesh.VertexCount == 0) continue;
                var tris = mesh.AllTriangles;
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                    if (a >= mesh.VertexCount || b >= mesh.VertexCount || c >= mesh.VertexCount) continue;
                    Vector3 pa = mesh.positions[a], pb = mesh.positions[b], pc = mesh.positions[c];
                    int at = points.Count;
                    points.Add(pa); points.Add(pb); points.Add(pc);
                    triangles.Add(at); triangles.Add(at + 1); triangles.Add(at + 2);
                    // The winding's normal, turned to the side the vertex normals face: a mirrored renderer
                    // (negative scale in the model's frame) keeps its winding but its normals turn over.
                    var face = Vector3.Cross(pb - pa, pc - pa).normalized;
                    if (mesh.normals != null && mesh.normals.Length == mesh.VertexCount &&
                        Vector3.Dot(face, mesh.normals[a] + mesh.normals[b] + mesh.normals[c]) < 0f)
                        face = -face;
                    faceNormals.Add(face);
                    cornerMesh.Add(m); cornerMesh.Add(m); cornerMesh.Add(m);
                    cornerVertex.Add(a); cornerVertex.Add(b); cornerVertex.Add(c);
                }
            }
            if (triangles.Count == 0) return map;
            var tree = new TriangleBvh(points.ToArray(), triangles.ToArray());
            var normalsArray = faceNormals.ToArray();

            for (int m = 0; m < meshes.Count; m++)
            {
                var mesh = meshes[m];
                if (mesh == null || mesh.lodIndex == first || mesh.VertexCount == 0) continue;
                if (cancelled != null && cancelled()) return null;
                var samples = new Sample[mesh.VertexCount];
                bool hasNormals = mesh.normals != null && mesh.normals.Length == mesh.VertexCount;
                // Each vertex's query stands alone and writes its own sample: on the cores, the same samples.
                Parallel.For(0, samples.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, v =>
                {
                    var p = mesh.positions[v];
                    TriangleBvh.HitResult hit = default;
                    hit.triangleIndex = -1;
                    if (hasNormals && mesh.normals[v].sqrMagnitude > 1e-12f)
                        hit = tree.FindNearestNormalFiltered(p, mesh.normals[v].normalized, normalsArray, NormalDotMin);
                    if (hit.triangleIndex < 0) hit = tree.FindNearest(p);
                    if (hit.triangleIndex < 0) { samples[v] = new Sample { mesh0 = -1 }; return; }
                    int c0 = hit.triangleIndex * 3;
                    samples[v] = new Sample
                    {
                        mesh0 = cornerMesh[c0], vertex0 = cornerVertex[c0],
                        mesh1 = cornerMesh[c0 + 1], vertex1 = cornerVertex[c0 + 1],
                        mesh2 = cornerMesh[c0 + 2], vertex2 = cornerVertex[c0 + 2],
                        weights = hit.barycentric,
                    };
                });
                map[m] = samples;
            }
            return map;
        }

        /// <summary>Each mapped vertex takes the first LOD's colour at its point; the first LOD's colours are
        /// read before any is written.</summary>
        public static void Apply(Sample[][] map, Color[][] values)
        {
            if (map == null || values == null) return;
            for (int m = 0; m < map.Length && m < values.Length; m++)
            {
                var samples = map[m];
                var own = values[m];
                if (samples == null || own == null) continue;
                for (int v = 0; v < samples.Length && v < own.Length; v++)
                {
                    var s = samples[v];
                    if (!s.IsSet || !Readable(values, s)) continue;
                    own[v] = values[s.mesh0][s.vertex0] * s.weights.x + values[s.mesh1][s.vertex1] * s.weights.y +
                             values[s.mesh2][s.vertex2] * s.weights.z;
                }
            }
        }

        /// <summary>Each mapped vertex takes the first LOD's value at its point.</summary>
        public static void Apply(Sample[][] map, float[][] values)
        {
            if (map == null || values == null) return;
            for (int m = 0; m < map.Length && m < values.Length; m++)
            {
                var samples = map[m];
                var own = values[m];
                if (samples == null || own == null) continue;
                for (int v = 0; v < samples.Length && v < own.Length; v++)
                {
                    var s = samples[v];
                    if (!s.IsSet || !Readable(values, s)) continue;
                    own[v] = values[s.mesh0][s.vertex0] * s.weights.x + values[s.mesh1][s.vertex1] * s.weights.y +
                             values[s.mesh2][s.vertex2] * s.weights.z;
                }
            }
        }

        static bool Readable<T>(T[][] values, Sample s)
            => In(values, s.mesh0, s.vertex0) && In(values, s.mesh1, s.vertex1) && In(values, s.mesh2, s.vertex2);

        static bool In<T>(T[][] values, int mesh, int vertex)
            => mesh >= 0 && mesh < values.Length && values[mesh] != null && vertex >= 0 && vertex < values[mesh].Length;
    }
}
