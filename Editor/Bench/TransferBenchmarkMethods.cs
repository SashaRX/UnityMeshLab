using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>Comparison baselines only; these do not alter the production transfer strategy.</summary>
    internal static class TransferBenchmarkMethods
    {
        internal static readonly string[] Names = {
            "grouped", "grouped-no-hints", "uv0-nearest", "surface-nearest", "surface-normal", "shell-similarity"
        };

        internal sealed class Output
        {
            internal Vector2[] uv;
            internal int misses, fallbackVertices;
            internal GroupedShellTransfer.TransferResult result;
        }

        internal static async Task<Output> Run(string method, TransferBenchmark.Input input, TransferMatchTrace trace = null)
        {
            if (method == "grouped" || method == "grouped-no-hints") {
                bool hints = method == "grouped";
                // Corpus tests wait for this synchronously on the editor thread: resuming on
                // that thread's context would wait for the thread that is waiting for us.
                var result = await GroupedShellTransfer.TransferAsyncWithDiagnostics(input.target, input.source,
                    hints ? input.overlapHints : null, hints ? input.matchHints : null, input.atlasWidth, input.atlasHeight, trace,
                    input.boundaryToleranceTexels, input.atlasNeighbours)
                    .ConfigureAwait(false);
                return new Output { uv = result.uv2, misses = result.verticesTotal - result.verticesTransferred, result = result };
            }
            return await Baseline(method, input).ConfigureAwait(false);
        }

        /// <summary>One side of a transfer as arrays: a mesh is read on the main thread, a method runs on a worker.</summary>
        sealed class Side
        {
            internal readonly Vector3[] positions, normals;
            internal readonly Vector2[] uv0, uv2;
            internal readonly int[] triangles;
            internal Side(Mesh mesh)
            { positions = mesh.vertices; normals = mesh.normals; uv0 = mesh.uv; uv2 = mesh.uv2; triangles = mesh.triangles; }
        }

        static Task<Output> Baseline(string method, TransferBenchmark.Input input)
        {
            Side source = new Side(input.source), target = new Side(input.target);
            switch (method) {
                case "uv0-nearest": return Task.Run(() => UvNearest(source, target));
                case "surface-nearest": return Task.Run(() => SurfaceNearest(source, target, false));
                case "surface-normal": return Task.Run(() => SurfaceNearest(source, target, true));
                case "shell-similarity": return Task.Run(() => ShellSimilarity(source, target));
                default: throw new InvalidDataException("Unknown transfer benchmark method: " + method);
            }
        }

        static Output UvNearest(Side source, Side target)
        {
            var triangles = source.triangles;
            var uv0 = source.uv0; var uv2 = source.uv2; var queries = target.uv0;
            int count = triangles.Length / 3;
            var a = new Vector2[count]; var b = new Vector2[count]; var c = new Vector2[count];
            for (int face = 0; face < count; ++face) {
                a[face] = uv0[triangles[face * 3]]; b[face] = uv0[triangles[face * 3 + 1]]; c[face] = uv0[triangles[face * 3 + 2]];
            }
            var bvh = new TriangleBvh2D(a, b, c);
            var output = new Output { uv = new Vector2[queries.Length] };
            for (int vertex = 0; vertex < queries.Length; ++vertex) {
                CheckCancel(vertex);
                var hit = bvh.FindNearest(queries[vertex]);
                if (hit.faceIndex < 0) { ++output.misses; continue; }
                output.uv[vertex] = Interpolate(uv2, triangles, hit.faceIndex, new Vector3(hit.u, hit.v, hit.w));
            }
            return output;
        }

        static Output SurfaceNearest(Side source, Side target, bool filterNormals)
        {
            // Captures contain the exact local-coordinate inputs seen by production transfer.
            var positions = source.positions; var triangles = source.triangles; var uv = source.uv2;
            var queries = target.positions; var normals = target.normals;
            var faceNormals = new Vector3[triangles.Length / 3];
            for (int face = 0; face < faceNormals.Length; ++face) {
                var a = positions[triangles[face * 3]]; var b = positions[triangles[face * 3 + 1]]; var c = positions[triangles[face * 3 + 2]];
                faceNormals[face] = Vector3.Cross(b - a, c - a).normalized;
            }
            var bvh = new TriangleBvh(positions, triangles);
            var output = new Output { uv = new Vector2[queries.Length] };
            for (int vertex = 0; vertex < queries.Length; ++vertex) {
                CheckCancel(vertex);
                bool hasNormal = normals.Length == queries.Length && normals[vertex].sqrMagnitude > 1e-12f;
                var hit = filterNormals && hasNormal
                    ? bvh.FindNearestNormalFiltered(queries[vertex], normals[vertex].normalized, faceNormals, .25f)
                    : bvh.FindNearest(queries[vertex]);
                if (filterNormals && (!hasNormal || hit.triangleIndex < 0)) {
                    hit = bvh.FindNearest(queries[vertex]); ++output.fallbackVertices;
                }
                if (hit.triangleIndex < 0) { ++output.misses; continue; }
                output.uv[vertex] = Interpolate(uv, triangles, hit.triangleIndex, hit.barycentric);
            }
            return output;
        }

        static Output ShellSimilarity(Side source, Side target)
        {
            var uv0 = source.uv0; var uv2 = source.uv2; var targetUv = target.uv0;
            var sourceShells = UvShellExtractor.Extract(uv0, source.triangles);
            var sourceCenters = Centers(sourceShells, source.positions);
            var shells = UvShellExtractor.Extract(targetUv, target.triangles);
            var centers = Centers(shells, target.positions);
            var output = new Output { uv = new Vector2[target.positions.Length] };
            foreach (var shell in shells) {
                CheckCancel(0);
                int nearest = NearestShell(sourceCenters, centers[shell.shellId]);
                if (nearest < 0) { output.misses += shell.vertexIndices.Count; continue; }
                var indices = new List<int>(sourceShells[nearest].vertexIndices).ToArray();
                var direct = GroupedShellTransfer.ComputeSimilarityTransform(uv0, uv2, indices, false);
                var mirrored = GroupedShellTransfer.ComputeSimilarityTransform(uv0, uv2, indices, true);
                var transform = mirrored.valid && (!direct.valid || mirrored.residual < direct.residual) ? mirrored : direct;
                if (!transform.valid) { output.misses += shell.vertexIndices.Count; continue; }
                foreach (int vertex in shell.vertexIndices) output.uv[vertex] = transform.Apply(targetUv[vertex]);
            }
            return output;
        }

        static Vector3[] Centers(List<UvShell> shells, Vector3[] positions)
        {
            var centers = new Vector3[shells.Count];
            for (int s = 0; s < shells.Count; ++s) {
                foreach (int vertex in shells[s].vertexIndices) centers[s] += positions[vertex];
                centers[s] /= Math.Max(1, shells[s].vertexIndices.Count);
            }
            return centers;
        }

        static int NearestShell(Vector3[] source, Vector3 center)
        {
            int nearest = -1; float distance = float.MaxValue;
            for (int s = 0; s < source.Length; ++s) {
                float candidate = (source[s] - center).sqrMagnitude;
                if (candidate < distance) { distance = candidate; nearest = s; }
            }
            return nearest;
        }

        static Vector2 Interpolate(Vector2[] uv, int[] triangles, int face, Vector3 weights)
            => uv[triangles[face * 3]] * weights.x + uv[triangles[face * 3 + 1]] * weights.y + uv[triangles[face * 3 + 2]] * weights.z;

        static void CheckCancel(int index)
        {
            if ((index & 255) == 0 && UvProgress.CancelRequested) throw new OperationCanceledException();
        }
    }
}
