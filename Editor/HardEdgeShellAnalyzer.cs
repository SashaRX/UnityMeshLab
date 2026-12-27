// HardEdgeShellAnalyzer.cs — detect shells whose 3D surface contains hard
// edges (face-normal-pair angle above a threshold) such that cutting along
// them would split the shell into multiple connected sub-components.
//
// Pure analysis. mesh.uv and the shell data structures are not mutated; the
// caller decides what to do with the result. Today this powers a logging
// diagnostic; a follow-up will use the per-face sub-component assignment to
// drive an actual pre-pack split by emitting distinct faceShellIds for each
// sub-component into xatlas's AddUvMesh call.

using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class HardEdgeShellAnalyzer
    {
        public readonly struct ShellSplitInfo
        {
            public readonly int shellId;
            /// <summary>Raw Union-Find component count after cutting hard edges.</summary>
            public readonly int totalComponents;
            /// <summary>Components with at least minSubshellFaces faces — these are
            /// the ones worth materialising as separate xatlas charts.</summary>
            public readonly int eligibleComponents;
            /// <summary>Number of edge pairs (face/face adjacencies) whose normals
            /// disagreed by more than the angle threshold.</summary>
            public readonly int hardEdgeCount;
            /// <summary>Per-face sub-component index, indexed by position inside
            /// the shell's faceIndices list (NOT by global face index). Drives
            /// the future actual split.</summary>
            public readonly int[] perFaceComponent;

            public ShellSplitInfo(int id, int total, int eligible, int hard, int[] perFace)
            {
                shellId = id;
                totalComponents = total;
                eligibleComponents = eligible;
                hardEdgeCount = hard;
                perFaceComponent = perFace;
            }
        }

        public readonly struct AnalysisResult
        {
            public readonly int totalShellsAnalyzed;
            public readonly int shellsWithHardEdges;
            /// <summary>Shells whose eligibleComponents ≥ 2 — the only ones a
            /// real split would actually act on. User's rule: don't cut if the
            /// outcome is "unstitch one face from the rest"; cut only when
            /// the shell genuinely separates into multiple chunks.</summary>
            public readonly int shellsSplittable;
            public readonly List<ShellSplitInfo> splittable;

            public AnalysisResult(int total, int withHard, int splittableCount, List<ShellSplitInfo> list)
            {
                totalShellsAnalyzed = total;
                shellsWithHardEdges = withHard;
                shellsSplittable = splittableCount;
                splittable = list;
            }
        }

        /// <summary>
        /// For each shell, build face-adjacency by shared edge (2 verts), tag
        /// each adjacency as "hard" when the angle between geometric face
        /// normals exceeds <paramref name="angleThresholdDeg"/>, then run
        /// Union-Find on the soft-only adjacency. A shell is reported as
        /// splittable only when at least 2 of the resulting sub-components
        /// have ≥ <paramref name="minSubshellFaces"/> faces each — single-face
        /// splinters don't count.
        /// </summary>
        public static AnalysisResult Analyze(
            List<UvShell> shells, int[] tris, Vector3[] positions,
            float angleThresholdDeg = 45f, int minSubshellFaces = 2)
        {
            if (shells == null || tris == null || positions == null)
                return new AnalysisResult(0, 0, 0, new List<ShellSplitInfo>());

            float cosThreshold = Mathf.Cos(angleThresholdDeg * Mathf.Deg2Rad);

            // Precompute face normals once across the whole mesh.
            var faceNormals = MeshGeometry.FaceNormals(positions, tris);

            int totalAnalyzed = 0;
            int withHardEdges = 0;
            int splittableCount = 0;
            var splittable = new List<ShellSplitInfo>();

            foreach (var shell in shells)
            {
                if (shell?.faceIndices == null || shell.faceIndices.Count < 2) continue;
                totalAnalyzed++;

                // Edge → faces of this shell only, each by its place in the shell's list. Of the shell's own size: one map
                // cleared for every shell is wiped at the size of the largest before it.
                int nf = shell.faceIndices.Count;
                var edgeFaces = new Dictionary<long, List<int>>(nf * 3 / 2 + 1, PackedKeyComparer.Instance);
                for (int i = 0; i < nf; i++)
                {
                    int t = shell.faceIndices[i] * 3;
                    AddEdge(edgeFaces, tris[t], tris[t + 1], i);
                    AddEdge(edgeFaces, tris[t + 1], tris[t + 2], i);
                    AddEdge(edgeFaces, tris[t + 2], tris[t], i);
                }

                var components = new DisjointSet(nf);

                int hardCount = 0;
                foreach (var fs in edgeFaces.Values)
                {
                    Vector3 first = faceNormals[shell.faceIndices[fs[0]]];
                    for (int j = 1; j < fs.Count; j++)
                    {
                        Vector3 other = faceNormals[shell.faceIndices[fs[j]]];
                        // A face without area has no direction to turn from: the surface goes on over it.
                        bool flat = first == Vector3.zero || other == Vector3.zero;
                        if (!flat && Vector3.Dot(first, other) < cosThreshold)
                            hardCount++;
                        else
                            components.Union(fs[0], fs[j]);
                    }
                }
                if (hardCount > 0) withHardEdges++;

                // A stable component index per face (0..K-1), so the future
                // actual split can read it directly, and the size of each.
                var perFace = components.Labels(out int componentCount);
                var compSize = new int[componentCount];
                foreach (int component in perFace) compSize[component]++;

                int eligible = System.Linq.Enumerable.Count(compSize, c => c >= minSubshellFaces);

                if (eligible >= 2)
                {
                    splittableCount++;
                    splittable.Add(new ShellSplitInfo(shell.shellId, componentCount, eligible, hardCount, perFace));
                }
            }

            return new AnalysisResult(totalAnalyzed, withHardEdges, splittableCount, splittable);
        }

        static void AddEdge(Dictionary<long, List<int>> map, int a, int b, int face)
        {
            // Canonical key: pack the smaller vert index in the high bits so
            // (a,b) and (b,a) hash the same. (long)>>32 keeps int->long sign
            // bits clean.
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            if (!map.TryGetValue(key, out var list))
            {
                list = new List<int>(2);
                map[key] = list;
            }
            list.Add(face);
        }
    }
}
