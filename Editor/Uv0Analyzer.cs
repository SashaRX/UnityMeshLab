// Uv0Analyzer.cs — UV0 quality analysis and false seam welding
// Detects: false seams (weld candidates), degenerate UV triangles,
// flipped UV triangles, overlapping shells.
// Fix: welds false seams by merging duplicate vertex indices.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>What a Weld merges besides position and normal.</summary>
    internal enum WeldMode
    {
        /// <summary>Only false seams: every UV channel, tangent, colour and bone weight agrees.</summary>
        Strict,
        /// <summary>
        /// Every vertex at one position with one normal, colour and bone weight, whatever its UVs:
        /// the kept vertex's UVs win. A hard edge (two normals) stays split.
        /// </summary>
        ByPosition,
    }

    /// <summary>The Weld mode the Cleanup tab welds with and the FBX save joins points by.</summary>
    internal static class WeldSettings
    {
        const string ModeKey = "SashaRX.UnityMeshLab.WeldMode";

        internal static WeldMode Mode
        {
            get => (WeldMode)UnityEditor.EditorPrefs.GetInt(ModeKey, (int)WeldMode.Strict);
            set => UnityEditor.EditorPrefs.SetInt(ModeKey, (int)value);
        }
    }

    /// <summary>Analysis report for one mesh's UV0 quality.</summary>
    public struct Uv0Report
    {
        public string meshName;
        public int totalVertices;
        public int totalTriangles;
        public int totalShells;

        // False seams: vertices with identical pos+uv0+normal but different indices
        public int falseSeamPairs;
        public int falseSeamVertices; // unique verts that would be removed by weld

        // Degenerate: near-zero UV-space area
        public int degenerateTriangles;

        // Flipped: negative signed area when shell majority is positive (or vice versa)
        public int flippedTriangles;

        // Overlap groups (shells with overlapping UV0 bounding boxes)
        public int overlapGroups;
        public int overlappingShells;

        public bool HasIssues =>
            falseSeamPairs > 0 || degenerateTriangles > 0;

        /// <summary>What <see cref="Uv0Analyzer.WeldInPlace"/> merges: a weld changes this mesh.</summary>
        public bool HasFalseSeams => falseSeamPairs > 0;
    }

    public static class Uv0Analyzer
    {
        const float POS_EPS = 1e-6f;
        const float UV_EPS = 1e-6f;
        const float NORMAL_EPS = 1e-4f;
        const float DEGEN_AREA_EPS = 1e-10f;

        // ═══════════════════════════════════════════════════════════
        //  Analyze: detect issues without modifying mesh
        // ═══════════════════════════════════════════════════════════

        public static Uv0Report Analyze(Mesh mesh) => Analyzing(mesh)();

        /// <summary>
        /// <see cref="Analyze"/> in two halves: the mesh is read here, on the main thread, and the returned work makes the
        /// report of what was read. It touches no Unity object, so it may run on a worker.
        /// </summary>
        internal static Func<Uv0Report> Analyzing(Mesh mesh)
        {
            string name = mesh.name;
            var verts = mesh.vertices;
            var normals = mesh.normals;
            var uv0 = mesh.uv;
            var tris = mesh.triangles;
            var channels = uv0 == null || uv0.Length == 0 ? null : new WeldChannels(mesh);
            return () => Analyze(name, verts, normals, uv0, tris, channels);
        }

        static Uv0Report Analyze(string meshName, Vector3[] verts, Vector3[] normals, Vector2[] uv0, int[] tris, WeldChannels channels)
        {
            var report = new Uv0Report { meshName = meshName };

            int vertCount = verts.Length;
            int faceCount = tris.Length / 3;

            report.totalVertices = vertCount;
            report.totalTriangles = faceCount;

            if (uv0 == null || uv0.Length == 0)
            {
                UvtLog.Warn($"[UV0Analyze] '{meshName}': no UV0");
                return report;
            }

            bool hasNormals = normals != null && normals.Length == vertCount;

            // ── 1. False seams ──
            var weldMap = BuildWeldMap(verts, uv0, normals, hasNormals, channels);
            report.falseSeamPairs = weldMap.Count;

            // Count unique vertices that would be removed
            var removed = new HashSet<int>();
            foreach (var kv in weldMap)
                removed.Add(kv.Key);
            report.falseSeamVertices = removed.Count;

            // ── 2. Shell extraction for per-shell analysis ──
            var shells = UvShellExtractor.Extract(uv0, tris);
            report.totalShells = shells.Count;

            // ── 3. Degenerate + flipped triangles ──
            // Compute signed area per triangle, then per-shell majority winding
            float[] signedAreas = new float[faceCount];
            for (int f = 0; f < faceCount; f++)
            {
                int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];
                if (i0 >= uv0.Length || i1 >= uv0.Length || i2 >= uv0.Length)
                {
                    signedAreas[f] = 0;
                    continue;
                }
                signedAreas[f] = SignedArea2D(uv0[i0], uv0[i1], uv0[i2]);
            }

            // Per-shell: determine majority winding direction
            foreach (var shell in shells)
            {
                float posArea = 0, negArea = 0;
                foreach (int f in shell.faceIndices)
                {
                    float a = signedAreas[f];
                    if (a > 0) posArea += a;
                    else negArea += -a;
                }
                bool majorityPositive = posArea >= negArea;

                foreach (int f in shell.faceIndices)
                {
                    float a = signedAreas[f];
                    float absA = Mathf.Abs(a);

                    if (absA < DEGEN_AREA_EPS)
                    {
                        report.degenerateTriangles++;
                    }
                    else if (majorityPositive && a < 0)
                    {
                        report.flippedTriangles++;
                    }
                    else if (!majorityPositive && a > 0)
                    {
                        report.flippedTriangles++;
                    }
                }
            }

            // ── 4. Overlap groups ──
            var overlapGroups = UvShellExtractor.FindOverlapGroups(shells);
            report.overlapGroups = overlapGroups.Count;
            int overlapping = 0;
            foreach (var g in overlapGroups) overlapping += g.Count;
            report.overlappingShells = overlapping;

            return report;
        }

        /// <summary>
        /// The vertices a Weld in this mode would merge, each with the vertex it goes into; strict, the false seams
        /// <see cref="Analyze"/> counts. In two parts: the mesh is read here, and the search handed back touches no
        /// Unity object, so a worker may run it. It finds none on a mesh that cannot be read.
        /// </summary>
        internal static Func<Dictionary<int, int>> ReadWeldMap(Mesh mesh, WeldMode mode)
        {
            if (mesh == null || !mesh.isReadable) return () => new Dictionary<int, int>();
            var verts = mesh.vertices;
            var normals = mesh.normals;
            var uv0 = mesh.uv ?? Array.Empty<Vector2>();
            if (uv0.Length == 0 && mode == WeldMode.Strict) return () => new Dictionary<int, int>();
            bool hasNormals = normals != null && normals.Length == mesh.vertexCount;
            var channels = new WeldChannels(mesh);
            return () => BuildWeldMap(verts, uv0, normals, hasNormals, channels, mode);
        }

        /// <summary>
        /// The vertices a Weld would join by <see cref="ReadWeldMap"/>'s map, the kept one and the merged ones alike.
        /// Cleanup draws them on the model.
        /// </summary>
        internal static HashSet<int> WeldVertices(Dictionary<int, int> weldMap)
        {
            var result = new HashSet<int>();
            foreach (var kv in weldMap)
            {
                result.Add(kv.Key);
                result.Add(kv.Value);
            }
            return result;
        }

        /// <summary>
        /// Returns the set of vertex indices that participate in false seams
        /// (duplicate position+UV0+normal). Used by LOD Setup's problem preview.
        /// Returns null if no false seams found or mesh has no UV0.
        /// </summary>
        internal static HashSet<int> GetFalseSeamVertices(Mesh mesh) => ReadFalseSeams(mesh)?.Invoke();

        /// <summary>
        /// <see cref="GetFalseSeamVertices"/> in two parts: the mesh is read here, and the search handed back touches
        /// no Unity object, so a worker may run it. Null when the mesh cannot be read or has no UV0.
        /// </summary>
        internal static Func<HashSet<int>> ReadFalseSeams(Mesh mesh)
        {
            if (mesh == null || !mesh.isReadable) return null;
            var verts = mesh.vertices;
            var normals = mesh.normals;
            var uv0 = mesh.uv;
            if (uv0 == null || uv0.Length == 0) return null;
            bool hasNormals = normals != null && normals.Length == mesh.vertexCount;
            var channels = new WeldChannels(mesh);
            return () => FalseSeams(BuildWeldMap(verts, uv0, normals, hasNormals, channels));
        }

        static HashSet<int> FalseSeams(Dictionary<int, int> weldMap)
        {
            if (weldMap.Count == 0) return null;
            // Both keys (source) and values (target) are seam vertices
            var result = new HashSet<int>();
            foreach (var kv in weldMap)
            {
                result.Add(kv.Key);
                result.Add(kv.Value);
            }
            return result;
        }

        // ═══════════════════════════════════════════════════════════
        //  WeldUv0: merge false-seam vertices, return new mesh
        //  Only modifies index buffer + removes unused vertices.
        //  All vertex attributes preserved. Does NOT modify input.
        // ═══════════════════════════════════════════════════════════

        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public static Mesh WeldUv0(Mesh source)
        {
            var verts = source.vertices;
            var normals = source.normals;
            var uv0 = source.uv;
            var topology = SubmeshTopology.Capture(source);
            int vertCount = source.vertexCount;

            if (uv0 == null || uv0.Length == 0 || !CanWeld(topology, source, "WeldUv0"))
                return UnityEngine.Object.Instantiate(source);
            var tris = topology.Triangles;

            bool hasNormals = normals != null && normals.Length == vertCount;
            var channels = new WeldChannels(source);
            var weldMap = BuildWeldMap(verts, uv0, normals, hasNormals, channels);

            if (weldMap.Count == 0)
            {
                UvtLog.Verbose($"[UV0Fix] '{source.name}': no false seams found");
                return UnityEngine.Object.Instantiate(source);
            }

            // Remap index buffer
            int[] newTris = new int[tris.Length];
            for (int i = 0; i < tris.Length; i++)
            {
                int v = tris[i];
                newTris[i] = weldMap.TryGetValue(v, out int target) ? target : v;
            }

            // Find used vertices
            var used = new HashSet<int>();
            for (int i = 0; i < newTris.Length; i++)
                used.Add(newTris[i]);

            // Build compaction map: old index → new index
            int[] compactMap = new int[vertCount];
            for (int i = 0; i < vertCount; i++) compactMap[i] = -1;

            int newVertCount = 0;
            for (int i = 0; i < vertCount; i++)
            {
                if (used.Contains(i))
                    compactMap[i] = newVertCount++;
            }

            // Remap triangles to compacted indices
            for (int i = 0; i < newTris.Length; i++)
                newTris[i] = compactMap[newTris[i]];

            // Build compacted vertex arrays
            var newVerts = new Vector3[newVertCount];
            Vector3[] newNormals = hasNormals ? new Vector3[newVertCount] : null;
            for (int i = 0; i < vertCount; i++)
            {
                int ni = compactMap[i];
                if (ni < 0) continue;
                newVerts[ni] = verts[i];
                if (hasNormals) newNormals[ni] = normals[i];
            }

            // Build new mesh
            var result = new Mesh();
            result.name = source.name + "_welded";
            result.indexFormat = source.indexFormat;
            result.vertices = newVerts;
            if (hasNormals) result.normals = newNormals;
            channels.Write(result, compactMap, newVertCount);

            // Handle submeshes
            topology.Apply(result, newTris);

            // Copy bind poses if skinned
            if (source.bindposes != null && source.bindposes.Length > 0)
                result.bindposes = source.bindposes;

            result.RecalculateBounds();

            int removed = vertCount - newVertCount;
            UvtLog.Verbose($"[UV0Fix] '{source.name}': welded {weldMap.Count} pairs, " +
                      $"removed {removed} vertices ({vertCount} → {newVertCount})");

            TangentValidator.ValidateAfterWeld(source, result, "WeldUv0");

            return result;
        }

        // ═══════════════════════════════════════════════════════════
        //  WeldInPlace: apply weld directly to an existing mesh
        //  Used by postprocessor to weld FBX mesh before UV2 injection.
        //  Returns true if weld was applied (vertex count changed).
        // ═══════════════════════════════════════════════════════════

        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public static bool WeldInPlace(Mesh mesh) => WeldInPlace(mesh, WeldMode.Strict);

        internal static bool WeldInPlace(Mesh mesh, WeldMode mode) => WeldInPlace(mesh, mode, null);

        /// <summary>The weld by a map <see cref="ReadWeldMap"/> found on this mesh, or on one it is a copy of; null: found here.</summary>
        internal static bool WeldInPlace(Mesh mesh, WeldMode mode, Dictionary<int, int> weldMap)
        {
            var verts = mesh.vertices;
            var normals = mesh.normals;
            var uv0 = mesh.uv ?? Array.Empty<Vector2>();
            var topology = SubmeshTopology.Capture(mesh);
            int vertCount = mesh.vertexCount;

            // A strict weld compares UV0, so a mesh without it has nothing to weld; by position it does.
            if ((uv0.Length == 0 && mode == WeldMode.Strict) || !CanWeld(topology, mesh, "WeldInPlace")) return false;
            var tris = topology.Triangles;

            // Snapshot tangent presence before the in-place rebuild so the post-weld
            // validation can detect TBN data going missing during the merge.
            bool hadTangentsBefore = TangentValidator.HasTangents(mesh);

            bool hasNormals = normals != null && normals.Length == vertCount;
            var channels = new WeldChannels(mesh);
            weldMap ??= BuildWeldMap(verts, uv0, normals, hasNormals, channels, mode);
            if (weldMap.Count == 0) return false;

            // Remap index buffer
            int[] newTris = new int[tris.Length];
            for (int i = 0; i < tris.Length; i++)
            {
                int v = tris[i];
                newTris[i] = weldMap.TryGetValue(v, out int target) ? target : v;
            }

            // Find used vertices
            var used = new HashSet<int>();
            for (int i = 0; i < newTris.Length; i++)
                used.Add(newTris[i]);

            // Build compaction map
            int[] compactMap = new int[vertCount];
            for (int i = 0; i < vertCount; i++) compactMap[i] = -1;
            int newVertCount = 0;
            for (int i = 0; i < vertCount; i++)
                if (used.Contains(i))
                    compactMap[i] = newVertCount++;

            // Remap triangles
            for (int i = 0; i < newTris.Length; i++)
                newTris[i] = compactMap[newTris[i]];

            // Compact all vertex attributes
            var newVerts = new Vector3[newVertCount];
            Vector3[] newNormals = hasNormals ? new Vector3[newVertCount] : null;
            for (int i = 0; i < vertCount; i++)
            {
                int ni = compactMap[i];
                if (ni < 0) continue;
                newVerts[ni] = verts[i];
                if (hasNormals) newNormals[ni] = normals[i];
            }

            // Copy bind poses if skinned
            var bindPoses = mesh.bindposes;

            // Apply to mesh in-place (the channels were read before the Clear)
            mesh.Clear();
            mesh.vertices = newVerts;
            if (hasNormals) mesh.normals = newNormals;
            channels.Write(mesh, compactMap, newVertCount);
            if (bindPoses != null && bindPoses.Length > 0)
                mesh.bindposes = bindPoses;

            // Restore submeshes with compacted indices, each at its captured topology
            topology.Apply(mesh, newTris);

            mesh.RecalculateBounds();

            UvtLog.Verbose($"[UV0Fix] WeldInPlace '{mesh.name}': " +
                      $"welded {weldMap.Count} pairs, {vertCount} → {newVertCount} verts");

            bool nowHasTangents = TangentValidator.HasTangents(mesh);
            if (hadTangentsBefore && !nowHasTangents)
                UvtLog.Warn($"[TBN] WeldInPlace '{mesh.name}': source had tangents but result has none — TBN dropped during weld");
            else if (nowHasTangents)
                TangentValidator.ValidateTangentsW(mesh.tangents, mesh.name, "WeldInPlace");

            return true;
        }

        // ═══════════════════════════════════════════════════════════
        //  Source-guided weld: merge target vertices by position+normal
        //  only when both map to the SAME source UV0 shell.
        //  This re-unifies islands that LOD simplification split apart
        //  while preserving intentional seams between different shells.
        //  UV0 of the kept vertex is preserved (lower index wins).
        // ═══════════════════════════════════════════════════════════

        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public static Mesh SourceGuidedWeld(Mesh target, Mesh source)
        {
            var tVerts = target.vertices;
            var tNormals = target.normals;
            var tUv0 = target.uv;
            var tTopology = SubmeshTopology.Capture(target);
            int tVertCount = target.vertexCount;
            bool tHasNormals = tNormals != null && tNormals.Length == tVertCount;

            if (tUv0 == null || tUv0.Length == 0 || !CanWeld(tTopology, target, "SourceGuidedWeld"))
                return UnityEngine.Object.Instantiate(target);
            var tTris = tTopology.Triangles;

            // ── Build source: vertex → shell ID lookup ──
            var sUv0 = source.uv;
            var sVerts = source.vertices;
            var sTris = source.triangles;
            int sVertCount = source.vertexCount;

            if (sUv0 == null || sUv0.Length == 0)
            {
                UvtLog.Warn("[UV0Fix] Source mesh has no UV0, cannot guide weld");
                return UnityEngine.Object.Instantiate(target);
            }

            var sourceShells = UvShellExtractor.Extract(sUv0, sTris);
            int[] srcVertShellId = new int[sVertCount];
            for (int i = 0; i < sVertCount; i++) srcVertShellId[i] = -1;
            foreach (var shell in sourceShells)
                foreach (int vi in shell.vertexIndices)
                    srcVertShellId[vi] = shell.shellId;

            // ── Spatial hash grid for source vertices (replaces O(n*m) brute force) ──
            // Technique from UnityMeshSimplifier: spatial hashing for efficient
            // nearest-neighbor queries. Cell size based on mesh AABB diagonal.
            Vector3 srcMin = sVerts[0], srcMax = sVerts[0];
            for (int s = 1; s < sVertCount; s++)
            {
                srcMin = Vector3.Min(srcMin, sVerts[s]);
                srcMax = Vector3.Max(srcMax, sVerts[s]);
            }
            float srcDiag = (srcMax - srcMin).magnitude;
            float srcCellSize = Mathf.Max(srcDiag / Mathf.Max(Mathf.Pow(sVertCount, 0.333f), 1f), 1e-5f);

            var srcGrid = new Dictionary<long, List<int>>();
            for (int s = 0; s < sVertCount; s++)
            {
                long key = SpatialKey(sVerts[s], srcCellSize);
                if (!srcGrid.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    srcGrid[key] = list;
                }
                list.Add(s);
            }

            // For each target vertex, find nearest source vertex via grid lookup (27 cells)
            int[] tVertShellId = new int[tVertCount];
            int gridMisses = 0;
            for (int i = 0; i < tVertCount; i++)
            {
                Vector3 tp = tVerts[i];
                int cx = Mathf.FloorToInt(tp.x / srcCellSize);
                int cy = Mathf.FloorToInt(tp.y / srcCellSize);
                int cz = Mathf.FloorToInt(tp.z / srcCellSize);

                float bestDist = float.MaxValue;
                int bestSrc = -1;

                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    long nKey = (long)(cx + dx) * 73856093L ^
                                (long)(cy + dy) * 19349663L ^
                                (long)(cz + dz) * 83492791L;
                    if (!srcGrid.TryGetValue(nKey, out var bucket)) continue;
                    for (int bi = 0; bi < bucket.Count; bi++)
                    {
                        int s = bucket[bi];
                        float d = (tp - sVerts[s]).sqrMagnitude;
                        if (d < bestDist) { bestDist = d; bestSrc = s; }
                    }
                }

                // Fallback: if grid miss (target vertex far from all source),
                // expand search to all source vertices for this vertex only.
                if (bestSrc < 0)
                {
                    gridMisses++;
                    for (int s = 0; s < sVertCount; s++)
                    {
                        float d = (tp - sVerts[s]).sqrMagnitude;
                        if (d < bestDist) { bestDist = d; bestSrc = s; }
                    }
                }

                tVertShellId[i] = bestSrc >= 0 ? srcVertShellId[bestSrc] : -1;
            }

            if (gridMisses > 0)
                UvtLog.Verbose($"[UV0Fix] SourceGuidedWeld grid fallback for {gridMisses} verts");

            // ── Find position+normal duplicates, weld if conditions met ──
            // Two weld modes (from UnityMeshSimplifier seam/foldover distinction):
            //   Foldover (same UV0): weld unconditionally — genuinely duplicate verts
            //   Seam (different UV0): weld only if same source shell
            float cellSize = POS_EPS * 100f;
            var cells = new Dictionary<long, List<int>>();
            for (int i = 0; i < tVertCount; i++)
            {
                long key = SpatialKey(tVerts[i], cellSize);
                if (!cells.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    cells[key] = list;
                }
                list.Add(i);
            }

            var weldMap = new Dictionary<int, int>();
            int foldoverWelds = 0, seamWelds = 0;
            foreach (var kv in cells)
            {
                var list = kv.Value;
                for (int i = 0; i < list.Count; i++)
                {
                    int vi = list[i];
                    if (weldMap.ContainsKey(vi)) continue;

                    for (int j = i + 1; j < list.Count; j++)
                    {
                        int vj = list[j];
                        if (weldMap.ContainsKey(vj)) continue;

                        // Position must match
                        if (!VecEqual(tVerts[vi], tVerts[vj], POS_EPS)) continue;
                        // Normal must match
                        if (tHasNormals && !VecEqual(tNormals[vi], tNormals[vj], NORMAL_EPS)) continue;

                        // Foldover path: same UV0 → weld unconditionally
                        if (vi < tUv0.Length && vj < tUv0.Length &&
                            Vec2Equal(tUv0[vi], tUv0[vj], UV_EPS))
                        {
                            weldMap[vj] = vi;
                            foldoverWelds++;
                            continue;
                        }

                        // Seam path: different UV0 → require same source shell
                        if (tVertShellId[vi] != tVertShellId[vj]) continue;
                        if (tVertShellId[vi] < 0) continue;

                        weldMap[vj] = vi;
                        seamWelds++;
                    }
                }
            }

            if (weldMap.Count == 0)
            {
                UvtLog.Verbose($"[UV0Fix] SourceGuidedWeld '{target.name}': nothing to weld");
                return target;
            }

            // ── Remap + compact (same as WeldUv0) ──
            int[] newTris = new int[tTris.Length];
            for (int i = 0; i < tTris.Length; i++)
                newTris[i] = weldMap.TryGetValue(tTris[i], out int w) ? w : tTris[i];

            var used = new HashSet<int>();
            for (int i = 0; i < newTris.Length; i++) used.Add(newTris[i]);

            int[] compactMap = new int[tVertCount];
            for (int i = 0; i < tVertCount; i++) compactMap[i] = -1;
            int newVertCount = 0;
            for (int i = 0; i < tVertCount; i++)
                if (used.Contains(i)) compactMap[i] = newVertCount++;

            for (int i = 0; i < newTris.Length; i++)
                newTris[i] = compactMap[newTris[i]];

            // Compact vertex attributes
            var newVerts = new Vector3[newVertCount];
            Vector3[] newNormals = tHasNormals ? new Vector3[newVertCount] : null;
            var newUv0 = new Vector2[newVertCount];

            var tangents = target.tangents;
            bool hasTangents = tangents != null && tangents.Length == tVertCount;
            Vector4[] newTangents = hasTangents ? new Vector4[newVertCount] : null;

            var uv1List = new List<Vector2>();
            target.GetUVs(1, uv1List);
            bool hasUv1 = uv1List.Count == tVertCount;
            Vector2[] uv1 = hasUv1 ? uv1List.ToArray() : null;
            Vector2[] newUv1 = hasUv1 ? new Vector2[newVertCount] : null;

            var colors = target.colors;
            bool hasColors = colors != null && colors.Length == tVertCount;
            Color[] newColors = hasColors ? new Color[newVertCount] : null;

            var boneWeights = target.boneWeights;
            bool hasBW = boneWeights != null && boneWeights.Length == tVertCount;
            BoneWeight[] newBW = hasBW ? new BoneWeight[newVertCount] : null;

            for (int i = 0; i < tVertCount; i++)
            {
                int ni = compactMap[i];
                if (ni < 0) continue;
                newVerts[ni] = tVerts[i];
                newUv0[ni] = tUv0[i];
                if (tHasNormals) newNormals[ni] = tNormals[i];
                if (hasTangents) newTangents[ni] = tangents[i];
                if (hasUv1) newUv1[ni] = uv1[i];
                if (hasColors) newColors[ni] = colors[i];
                if (hasBW) newBW[ni] = boneWeights[i];
            }

            var result = new Mesh();
            result.name = target.name + "_welded";
            result.vertices = newVerts;
            result.uv = newUv0;
            if (tHasNormals) result.normals = newNormals;
            if (hasTangents) result.tangents = newTangents;
            if (hasUv1) result.SetUVs(1, newUv1);
            if (hasColors) result.colors = newColors;
            if (hasBW) result.boneWeights = newBW;

            tTopology.Apply(result, newTris);

            if (target.bindposes != null && target.bindposes.Length > 0)
                result.bindposes = target.bindposes;

            result.RecalculateBounds();

            int removed = tVertCount - newVertCount;
            int shellsBefore = UvShellExtractor.Extract(tUv0, tTris).Count;
            int shellsAfter = UvShellExtractor.Extract(newUv0, newTris).Count;
            UvtLog.Verbose($"[UV0Fix] SourceGuidedWeld '{target.name}': " +
                      $"welded {weldMap.Count} pairs (foldover:{foldoverWelds} seam:{seamWelds}), " +
                      $"removed {removed} verts ({tVertCount} → {newVertCount}), " +
                      $"shells {shellsBefore} → {shellsAfter}");

            TangentValidator.ValidateAfterWeld(target, result, "SourceGuidedWeld");

            return result;
        }

        // ═══════════════════════════════════════════════════════════
        //  UV Edge Weld — merge UV seam vertices by edge adjacency
        //  For each mesh edge shared by 2 triangles, if UV0 values
        //  on both endpoints are within threshold → merge vertices.
        //  No source mesh needed. Works purely in UV space.
        // ═══════════════════════════════════════════════════════════

        // The widest gap the weld joins between two UV edges on one mesh edge: the threshold, and
        // no more than a share of the shorter edge (doors.007 of SM_Univer_A_Interior_Blocking: its
        // four walls 0.0004 apart in UV0 were joined into a closed ring, packed folded flat).
        static float SeamGapLimit(Vector2[] uv0, (int vA, int vB) eA, (int vA, int vB) eB, float uvThreshold)
        {
            float shorter = Mathf.Min(Vector2.Distance(uv0[eA.vA], uv0[eA.vB]), Vector2.Distance(uv0[eB.vA], uv0[eB.vB]));
            return Mathf.Min(uvThreshold, Mathf.Max(SeamGapPerEdgeLength * shorter, MinSeamGap));
        }

        // Lines and points have no triangles to weld through; such a mesh is left as it is.
        static bool CanWeld(SubmeshTopology topology, Mesh mesh, string pass)
        {
            if (topology != null) return true;
            UvtLog.Warn($"[UV0Fix] {pass} '{mesh.name}': a submesh is neither triangles nor quads; weld skipped.");
            return false;
        }

        /// <summary>
        /// Largest gap between two corners the weld joins, as a share of the shorter of the two
        /// UV edges they end. A chart a few texels wide (a trim-sheet texel: a whole tube in
        /// 0.0004 of UV0) has its real seams under <c>uvThreshold</c>; against its own edges they
        /// are as wide as the edges, which a gap of float noise never is.
        /// </summary>
        internal const float SeamGapPerEdgeLength = 0.25f;

        /// <summary>The gap a UV edge without length (a collapsed chart) still joins across.</summary>
        internal const float MinSeamGap = 1e-6f;

        /// <param name="relativeToEdges">
        /// Hold each gap to <see cref="SeamGapPerEdgeLength"/> of the edges it joins as well as to
        /// <paramref name="uvThreshold"/>. Off only to replay the weld of a sidecar entry written
        /// before <see cref="Uv2DataAsset.EdgeRelativeWeldSchemaVersion"/>.
        /// </param>
        public static Mesh UvEdgeWeld(Mesh mesh, float uvThreshold = 0.002f, bool relativeToEdges = true)
        {
            if (mesh == null) return null;
            var source = ReadEdgeWeld(mesh);
            var welded = source == null ? null : WeldEdges(source, uvThreshold, relativeToEdges);
            return welded == null ? mesh : welded.ToMesh();
        }

        /// <summary>
        /// What <see cref="WeldEdges"/> takes of a mesh, read on the main thread. Null for a mesh the weld leaves as it is
        /// without a look at its edges: no UV0, no triangles, or a submesh of lines or points.
        /// </summary>
        internal static EdgeWeldSource ReadEdgeWeld(Mesh mesh)
        {
            var source = new EdgeWeldSource(mesh);
            if (source.uv0 == null || !CanWeld(source.topology, mesh, "UvEdgeWeld")) return null;
            return source.topology.Triangles.Length / 3 == 0 ? null : source;
        }

        /// <summary>
        /// The weld of <see cref="UvEdgeWeld"/> over what was read of a mesh: it touches no Unity object, so it may run on a
        /// worker. Null when the mesh stays as it is.
        /// </summary>
        internal static EdgeWelded WeldEdges(EdgeWeldSource source, float uvThreshold = 0.002f, bool relativeToEdges = true)
        {
            var verts = source.verts;
            var uv0 = source.uv0;
            int vertCount = verts.Length;

            var tangents = source.tangents;
            bool hasTangents = tangents != null;

            // All submesh triangles in one array; Apply restores each submesh's topology.
            int[] tris = source.topology.Triangles;
            int triCount = tris.Length / 3;

            // ── 1. Build position groups ──
            // Vertices at same 3D position → same group ID.
            // SpatialKey uses XOR hash which can have collisions, so we must verify
            // actual position distance within each hash bucket to avoid merging
            // vertices at different positions (which causes geometric stretching).
            const float posEps = 1e-5f;
            int[] posGroup = new int[vertCount];
            int nextGroup = 0;

            // Hash buckets: SpatialKey → list of vertex indices
            var hashBuckets = new Dictionary<long, List<int>>();
            for (int i = 0; i < vertCount; i++)
            {
                long h = SpatialKey(verts[i], posEps);
                if (!hashBuckets.TryGetValue(h, out var bucket))
                {
                    bucket = new List<int>();
                    hashBuckets[h] = bucket;
                }
                bucket.Add(i);
            }

            // Within each bucket, split into sub-groups by actual position distance
            foreach (var bucket in hashBuckets.Values)
            {
                // Track which sub-group each bucket member belongs to
                // subGroupLeaders[k] = first vertex index of sub-group k
                var subGroupLeaders = new List<int>();
                var subGroupIds = new List<int>(); // parallel: group ID for each sub-group

                for (int bi = 0; bi < bucket.Count; bi++)
                {
                    int vi = bucket[bi];
                    // Find a sub-group whose leader is within posEps
                    int found = -1;
                    for (int sg = 0; sg < subGroupLeaders.Count; sg++)
                    {
                        if (Vector3.Distance(verts[vi], verts[subGroupLeaders[sg]]) <= posEps)
                        {
                            found = sg;
                            break;
                        }
                    }
                    if (found >= 0)
                    {
                        posGroup[vi] = subGroupIds[found];
                    }
                    else
                    {
                        int gid = nextGroup++;
                        subGroupLeaders.Add(vi);
                        subGroupIds.Add(gid);
                        posGroup[vi] = gid;
                    }
                }
            }

            // ── 1b. Detect "instance-pair" UV shells (mirror / N-fold copies) ──
            // Two distinct UV shells whose UV bboxes substantially overlap
            // are instance / mirror copies the artist kept separate on
            // purpose (cylinder halves with mirrored unwrap, N-fold
            // sectors all stacked on one UV island, etc). Welding across
            // them collapses the topology into a single shell which
            // SymSplit then has to re-cut via N-fold rotational —
            // producing many small sawtooth sectors instead of the
            // original two clean halves. Detect such pairs up front and
            // block welds whose endpoints land in different members of
            // an instance pair.
            //
            // A vertex's shellId comes from UvShellExtractor on the
            // input (uv0, tris). vertShell[i] = -1 if the vertex isn't
            // referenced by any triangle in the extracted shells (e.g.,
            // orphan vertex slot left over from earlier passes).
            int[] vertShell = new int[vertCount];
            // The shells whose pairs are tested as instance copies (InstancePair) when a weld would join two of them:
            // tested where a weld asks, since a table of every pair of a leafy mesh's shells, or a set of the pairs of
            // shells stacked on one footprint, takes the square of their number in memory.
            List<UvShell> instanceShells = null;
            int shellCountForLog = 0;
            try
            {
                var uvShells = UvShellExtractor.Extract(uv0, tris);
                if (uvShells != null && uvShells.Count >= 2)
                {
                    shellCountForLog = uvShells.Count;
                    for (int i = 0; i < vertCount; i++) vertShell[i] = -1;
                    for (int si = 0; si < uvShells.Count; si++)
                    {
                        var sh = uvShells[si];
                        foreach (int vi in sh.vertexIndices)
                            if (vi >= 0 && vi < vertCount) vertShell[vi] = si;
                    }
                    instanceShells = uvShells;
                    // Counted for the verbose log only: shells stacked on one footprint make every pair one.
                    int blocked = 0;
                    if (UvtLog.Current >= UvtLog.Level.Verbose)
                        IntervalSweep.Pairs(uvShells.Count, k => uvShells[k].boundsMin.x, k => uvShells[k].boundsMax.x, 0f, (a, b) =>
                        {
                            if (InstancePair(uvShells[a], uvShells[b])) blocked++;
                        });
                    if (blocked > 0)
                    {
                        UvtLog.Verbose($"[UV0Fix] UvEdgeWeld '{source.name}': "
                            + $"{blocked} instance-pair shell pair(s) flagged "
                            + $"(of {uvShells.Count} shells); cross-pair welds blocked");
                    }
                }
            }
            catch (Exception ex)
            {
                UvtLog.Warn($"[UV0Fix] UvEdgeWeld '{source.name}': instance-pair "
                    + $"detection failed ({ex.Message}); falling back to "
                    + $"unconditional weld (legacy behaviour)");
                instanceShells = null;
            }

            // ── 2. Build edge adjacency ──
            // EdgeKey = sorted pair of position group IDs
            // Value = list of (vertA, vertB) where vertA is the vertex with lower group
            var edgeMap = new Dictionary<long, List<(int vA, int vB)>>(PackedKeyComparer.Instance);
            // The triangle each edge entry came from: two edges of one triangle never weld into each other.
            var edgeTriangle = new Dictionary<long, List<int>>(PackedKeyComparer.Instance);

            for (int t = 0; t < triCount; t++)
            {
                int i0 = tris[t * 3 + 0];
                int i1 = tris[t * 3 + 1];
                int i2 = tris[t * 3 + 2];

                AddEdge(edgeMap, edgeTriangle, posGroup, i0, i1, t);
                AddEdge(edgeMap, edgeTriangle, posGroup, i1, i2, t);
                AddEdge(edgeMap, edgeTriangle, posGroup, i2, i0, t);
            }

            // ── 3. Union-Find for vertex merging ──
            var welds = new DisjointSet(vertCount);

            int weldCount = 0;

            foreach (var kv in edgeMap)
            {
                var edges = kv.Value;
                if (edges.Count < 2) continue;
                var owners = edgeTriangle[kv.Key];

                // Compare all pairs of triangle-edges sharing this geometric edge
                for (int a = 0; a < edges.Count; a++)
                {
                    for (int b = a + 1; b < edges.Count; b++)
                    {
                        var eA = edges[a];
                        var eB = edges[b];
                        // A sliver whose two corners sit within posEps of each other has two edges to its third
                        // corner under one key: welding them would join its own corners and drop its face.
                        if (owners[a] == owners[b]) continue;

                        // Already same vertices? Skip
                        if (welds.Connected(eA.vA, eB.vA) && welds.Connected(eA.vB, eB.vB))
                            continue;

                        // Check UV distance at both endpoints
                        float dA = Vector2.Distance(uv0[eA.vA], uv0[eB.vA]);
                        float dB = Vector2.Distance(uv0[eA.vB], uv0[eB.vB]);
                        float limit = relativeToEdges ? SeamGapLimit(uv0, eA, eB, uvThreshold) : uvThreshold;

                        if (dA <= limit && dB <= limit)
                        {
                            // Instance-pair guard: if endpoints land in
                            // two distinct shells flagged as instance
                            // copies (UV bboxes substantially overlap),
                            // skip — these were kept separate on purpose
                            // and welding would force SymSplit to re-cut
                            // them as N-fold sectors (cylinder halves →
                            // 11 sawtooth slivers issue).
                            if (instanceShells != null)
                            {
                                int sAa = vertShell[eA.vA], sBa = vertShell[eB.vA];
                                int sAb = vertShell[eA.vB], sBb = vertShell[eB.vB];
                                if (sAa >= 0 && sBa >= 0 && sAa != sBa
                                    && InstancePair(instanceShells[sAa], instanceShells[sBa])) continue;
                                if (sAb >= 0 && sBb >= 0 && sAb != sBb
                                    && InstancePair(instanceShells[sAb], instanceShells[sBb])) continue;
                            }
                            // A mirrored normal-map seam needs two tangent frames even
                            // when position and UV0 coincide. A warning after merging
                            // cannot recover the handedness of the discarded corner.
                            if (hasTangents && (tangents[eA.vA].w * tangents[eB.vA].w < 0
                                || tangents[eA.vB].w * tangents[eB.vB].w < 0)) continue;
                            if (welds.Union(eA.vA, eB.vA)) weldCount++;
                            if (welds.Union(eA.vB, eB.vB)) weldCount++;
                        }
                    }
                }
            }

            if (weldCount == 0) return null;

            // ── 3a. A weld never takes a face away: a triangle whose distinct corners now share one vertex would leave
            // the mesh with fewer faces than its file, which no channel save can carry. Such a mesh is left unwelded.
            int collapsed = 0;
            for (int t = 0; t < triCount; t++)
            {
                int i0 = tris[t * 3], i1 = tris[t * 3 + 1], i2 = tris[t * 3 + 2];
                int r0 = welds.Find(i0), r1 = welds.Find(i1), r2 = welds.Find(i2);
                if ((i0 != i1 && r0 == r1) || (i1 != i2 && r1 == r2) || (i0 != i2 && r0 == r2)) collapsed++;
            }
            if (collapsed > 0)
            {
                UvtLog.Warn($"[UV0Fix] UvEdgeWeld '{source.name}': the weld would join corners of {collapsed} triangle(s) and drop their faces; " +
                    "the mesh is left unwelded so its faces stay those of its file.");
                return null;
            }

            // ── 3b. VALIDATE: ensure merged vertices are actually co-located ──
            // SpatialKey uses XOR hash which can have collisions — two vertices at
            // DIFFERENT positions could end up in the same position group, causing
            // incorrect merges that produce geometric stretching.
            {
                int badMerges = 0;
                int undone = 0;
                for (int i = 0; i < vertCount; i++)
                {
                    int root = welds.Find(i);
                    if (root == i) continue;
                    float dist = Vector3.Distance(verts[i], verts[root]);
                    if (dist > posEps * 10f) // generous threshold: 10x posEps
                    {
                        badMerges++;
                        // Undo this merge by making vertex its own root
                        welds.Detach(i);
                        undone++;
                    }
                }
                if (badMerges > 0)
                {
                    UvtLog.Warn($"[UV0Fix] UvEdgeWeld '{source.name}': detected {badMerges} bad merges " +
                                $"(vertices at different positions merged due to hash collision), " +
                                $"undone {undone} merges to prevent stretching");
                    // Recount actual welds after undo
                    int actualWelds = 0;
                    for (int i = 0; i < vertCount; i++)
                        if (welds.Find(i) != i) actualWelds++;
                    if (actualWelds == 0) return null;
                }
            }

            // ── 4. Rebuild mesh with merged vertices ──
            // Remap indices
            int[] newTris = new int[tris.Length];
            for (int i = 0; i < tris.Length; i++)
                newTris[i] = welds.Find(tris[i]);

            // Compact
            var used = new HashSet<int>();
            for (int i = 0; i < newTris.Length; i++) used.Add(newTris[i]);

            int[] compactMap = new int[vertCount];
            for (int i = 0; i < vertCount; i++) compactMap[i] = -1;
            int newVertCount = 0;
            for (int i = 0; i < vertCount; i++)
                if (used.Contains(i)) compactMap[i] = newVertCount++;

            for (int i = 0; i < newTris.Length; i++)
                newTris[i] = compactMap[newTris[i]];

            // Copy attributes
            var normals = source.normals;
            bool hasNormals = normals != null;
            var uv1 = source.uv1;
            bool hasUv1 = uv1 != null;
            var colors = source.colors;
            bool hasColors = colors != null;
            var boneWeights = source.boneWeights;
            bool hasBW = boneWeights != null;

            // UV channels 2-7 are interpolated during the weld
            const int UV_INTERP_START = EdgeWeldSource.FirstExtraUv;
            const int UV_INTERP_END = EdgeWeldSource.UvChannels;
            var extraUvData = source.extraUvs;

            // Build Union-Find group membership for UV2+ interpolation.
            // groupMembers[root] = list of all original vertex indices in that group.
            var groupMembers = new Dictionary<int, List<int>>();
            for (int i = 0; i < vertCount; i++)
            {
                int root = welds.Find(i);
                if (!groupMembers.TryGetValue(root, out var members))
                {
                    members = new List<int>();
                    groupMembers[root] = members;
                }
                members.Add(i);
            }

            var newVerts   = new Vector3[newVertCount];
            var newUv0     = new Vector2[newVertCount];
            Vector3[] newNormals  = hasNormals  ? new Vector3[newVertCount] : null;
            Vector4[] newTangents = hasTangents ? new Vector4[newVertCount] : null;
            Vector2[] newUv1      = hasUv1      ? new Vector2[newVertCount] : null;
            Color[]   newColors   = hasColors   ? new Color[newVertCount]   : null;
            BoneWeight[] newBW    = hasBW       ? new BoneWeight[newVertCount] : null;
            var newExtraUv = new List<Vector4>[UV_INTERP_END];
            for (int ch = UV_INTERP_START; ch < UV_INTERP_END; ch++)
                if (extraUvData[ch] != null) newExtraUv[ch] = new List<Vector4>(new Vector4[newVertCount]);

            // Track which compact slots have been written (for averaging)
            var slotWritten = new bool[newVertCount];

            for (int i = 0; i < vertCount; i++)
            {
                int ni = compactMap[i];
                if (ni < 0) continue;
                if (!slotWritten[ni])
                {
                    // First vertex in this slot — copy UV0, UV1, and base attributes directly
                    newVerts[ni] = verts[i];
                    newUv0[ni]   = uv0[i];
                    if (hasNormals)  newNormals[ni]  = normals[i];
                    if (hasTangents) newTangents[ni] = tangents[i];
                    if (hasUv1)      newUv1[ni]      = uv1[i];
                    if (hasColors)   newColors[ni]   = colors[i];
                    if (hasBW)       newBW[ni]       = boneWeights[i];

                    // For UV2+: compute average across all members of the Union-Find group
                    int root = welds.Find(i);
                    var members = groupMembers[root];
                    for (int ch = UV_INTERP_START; ch < UV_INTERP_END; ch++)
                    {
                        var srcUv = extraUvData[ch];
                        if (srcUv == null) continue;
                        Vector4 sum = Vector4.zero;
                        int count = 0;
                        for (int m = 0; m < members.Count; m++)
                        {
                            int mi = members[m];
                            sum += srcUv[mi];
                            count++;
                        }
                        newExtraUv[ch][ni] = count > 0 ? sum / count : srcUv[i];
                    }

                    slotWritten[ni] = true;
                }
            }

            int shellsBefore = UvShellExtractor.Extract(uv0, tris).Count;
            int shellsAfter  = UvShellExtractor.Extract(newUv0, newTris).Count;
            int removed = vertCount - newVertCount;
            UvtLog.Verbose($"[UV0Fix] UvEdgeWeld '{source.name}': " +
                      $"welded {weldCount} pairs, removed {removed} verts " +
                      $"({vertCount} → {newVertCount}), " +
                      $"shells {shellsBefore} → {shellsAfter}");

            // After the merge, run TBN sanity. UvEdgeWeld writes through Union-Find
            // groups so different merged vertices may have had opposing tangent.w —
            // this is exactly the case the user asked us to surface as an error.
            if (hasTangents)
            {
                TangentValidator.ValidateTangentsW(newTangents, source.name, "UvEdgeWeld");
                ValidateUnionFindTangentHandedness(tangents, source.name, welds, "UvEdgeWeld");
            }

            return new EdgeWelded(source, newVerts, newTris)
            {
                uv0 = newUv0, normals = newNormals, tangents = newTangents, uv1 = newUv1,
                colors = newColors, boneWeights = newBW, extraUvs = newExtraUv,
            };
        }

        // ═══════════════════════════════════════════════════════════
        //  Tangent handedness check across Union-Find weld groups.
        //  When two vertices with opposing tangent.w are unified the
        //  resulting normal-mapped lighting will flip on one side, so
        //  warn loudly when the input mesh had tangents.
        // ═══════════════════════════════════════════════════════════
        static void ValidateUnionFindTangentHandedness(Vector4[] srcTan, string meshName, DisjointSet welds, string operation)
        {
            var rootSign = new Dictionary<int, int>();
            int conflictVerts = 0;
            int firstConflictRoot = -1;

            for (int i = 0; i < welds.Count; i++)
            {
                int root = welds.Find(i);
                if (root == i) continue;

                float w = srcTan[i].w;
                if (w == 0f || float.IsNaN(w)) continue;
                int sign = w > 0f ? 1 : -1;

                int existing = RootTangentSign(root, sign, srcTan, rootSign);

                if (existing != sign)
                {
                    conflictVerts++;
                    if (firstConflictRoot < 0) firstConflictRoot = root;
                }
            }

            if (conflictVerts > 0)
                UvtLog.Warn($"[TBN] {operation} '{meshName}': merged {conflictVerts} vertices with opposing tangent.w handedness " +
                            $"(first conflict at root vertex {firstConflictRoot}) — normal map shading may flip across the merged seam");
        }

        static int RootTangentSign(int root, int sign, Vector4[] tangents, Dictionary<int, int> rootSign)
        {
            if (!rootSign.TryGetValue(root, out int existing))
            {
                float rootW = tangents[root].w;
                if (rootW != 0f && !float.IsNaN(rootW))
                    rootSign[root] = rootW > 0f ? 1 : -1;
                else
                    rootSign[root] = sign;
                existing = rootSign[root];
            }
            return existing;
        }

        static void AddEdge(Dictionary<long, List<(int vA, int vB)>> edgeMap, Dictionary<long, List<int>> edgeTriangle,
                            int[] posGroup, int i0, int i1, int triangle)
        {
            int gA = posGroup[i0], gB = posGroup[i1];
            // Normalize: lower group first
            int vLow, vHigh;
            if (gA <= gB) { vLow = i0; vHigh = i1; }
            else           { vLow = i1; vHigh = i0; gA = posGroup[i1]; gB = posGroup[i0]; }

            long key = ((long)gA << 32) | (uint)gB;
            if (!edgeMap.ContainsKey(key))
            {
                edgeMap[key] = new List<(int, int)>();
                edgeTriangle[key] = new List<int>();
            }
            edgeMap[key].Add((vLow, vHigh));
            edgeTriangle[key].Add(triangle);
        }

        // ═══════════════════════════════════════════════════════════
        //  Build weld map: duplicate vertex → keep vertex
        //  Groups vertices by quantized position, then checks
        //  UV0 + normal within epsilon. Two that no submesh has both
        //  of stay apart: Unity gives each submesh vertices of its own.
        // ═══════════════════════════════════════════════════════════

        static Dictionary<int, int> BuildWeldMap(
            Vector3[] verts, Vector2[] uv0, Vector3[] normals, bool hasNormals, WeldChannels channels,
            WeldMode mode = WeldMode.Strict)
        {
            int vertCount = verts.Length;
            var weldMap = new Dictionary<int, int>();

            // Spatial hash: quantize position to grid cells
            float cellSize = POS_EPS * 100f; // generous cell to catch all candidates
            var cells = new Dictionary<long, List<int>>();

            for (int i = 0; i < vertCount; i++)
            {
                long key = SpatialKey(verts[i], cellSize);
                if (!cells.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    cells[key] = list;
                }
                list.Add(i);
            }

            // Check all pairs within each cell + neighbor cells
            foreach (var kv in cells)
            {
                var list = kv.Value;
                for (int i = 0; i < list.Count; i++)
                {
                    int vi = list[i];
                    if (weldMap.ContainsKey(vi)) continue;

                    for (int j = i + 1; j < list.Count; j++)
                    {
                        int vj = list[j];
                        if (weldMap.ContainsKey(vj)) continue;

                        if (!VecEqual(verts[vi], verts[vj], POS_EPS)) continue;
                        if (mode == WeldMode.Strict && vi < uv0.Length && vj < uv0.Length &&
                            !Vec2Equal(uv0[vi], uv0[vj], UV_EPS)) continue;
                        if (hasNormals &&
                            !VecEqual(normals[vi], normals[vj], NORMAL_EPS)) continue;
                        // A lightmap seam (UV1), a tangent split or a colour edge is no false seam.
                        if (!channels.Same(vi, vj, mode)) continue;

                        // vj is duplicate of vi — map vj → vi (keep lower index)
                        weldMap[vj] = vi;
                        channels.Joined(vi, vj);
                    }
                }
            }

            return weldMap;
        }

        // ═══════════════════════════════════════════════════════════
        //  Utilities
        // ═══════════════════════════════════════════════════════════

        static float SignedArea2D(Vector2 a, Vector2 b, Vector2 c)
        {
            return 0.5f * ((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y));
        }

        // The vertex channels a weld keeps besides position and normal: every UV channel at its
        // own dimension, tangents, colours and bone weights. Two vertices are one only where all
        // of them agree, and the welded mesh takes all of them for the vertices it keeps.
        sealed class WeldChannels
        {
            readonly List<Vector4>[] uvs = new List<Vector4>[8];
            readonly int[] dimensions = new int[8];
            // A channel SetUVs cannot write back as it was (one component, or not Float32) keeps its bytes.
            readonly MeshAccess.RawVertexAttribute[] raw = new MeshAccess.RawVertexAttribute[8];
            readonly Vector4[] tangents;
            readonly Color[] colors;
            readonly BoneWeight[] boneWeights;
            // The submeshes each vertex is drawn by, a bit each (one bit for every 64th); null for a mesh of one.
            readonly ulong[] submeshes;

            internal WeldChannels(Mesh mesh)
            {
                int count = mesh.vertexCount;
                if (mesh.subMeshCount > 1)
                {
                    submeshes = new ulong[count];
                    for (int s = 0; s < mesh.subMeshCount; s++)
                        foreach (int v in mesh.GetIndices(s)) submeshes[v] |= 1UL << (s & 63);
                }
                for (int ch = 0; ch < 8; ch++)
                {
                    var attribute = UnityEngine.Rendering.VertexAttribute.TexCoord0 + ch;
                    if (!mesh.HasVertexAttribute(attribute)) continue;
                    var list = new List<Vector4>(count);
                    mesh.GetUVs(ch, list);
                    if (list.Count != count) continue;
                    uvs[ch] = list;
                    dimensions[ch] = mesh.GetVertexAttributeDimension(attribute);
                    if (MeshAccess.RawVertexAttribute.NeedsRaw(mesh, attribute))
                        raw[ch] = MeshAccess.RawVertexAttribute.Capture(mesh, attribute);
                }
                var t = mesh.tangents;
                if (t != null && t.Length == count) tangents = t;
                var c = mesh.colors;
                if (c != null && c.Length == count) colors = c;
                var w = mesh.boneWeights;
                if (w != null && w.Length == count) boneWeights = w;
            }

            // By position, UVs and the tangents that follow them do not keep vertices apart.
            internal bool Same(int a, int b, WeldMode mode)
            {
                if (submeshes != null && (submeshes[a] & submeshes[b]) == 0) return false;
                if (mode == WeldMode.Strict && !SameUvs(a, b)) return false;
                if (colors != null && !Vec4Equal(colors[a], colors[b], NORMAL_EPS)) return false;
                if (boneWeights != null && !boneWeights[a].Equals(boneWeights[b])) return false;
                return true;
            }

            // The kept vertex is drawn by the submeshes of both.
            internal void Joined(int kept, int merged)
            {
                if (submeshes != null) submeshes[kept] |= submeshes[merged];
            }

            bool SameUvs(int a, int b)
            {
                for (int ch = 0; ch < 8; ch++)
                    if (uvs[ch] != null && !Vec4Equal(uvs[ch][a], uvs[ch][b], UV_EPS)) return false;
                if (tangents != null && !Vec4Equal(tangents[a], tangents[b], NORMAL_EPS)) return false;
                return true;
            }

            // Writes the kept vertices' channels: compactMap gives each old vertex its new index, or -1.
            internal void Write(Mesh target, int[] compactMap, int newCount)
            {
                for (int ch = 0; ch < 8; ch++)
                {
                    var src = uvs[ch];
                    if (src == null) continue;
                    // SetUVs has no one-component form: such a channel is written with two, then
                    // takes its own layout back below.
                    switch (dimensions[ch])
                    {
                        case 1:
                        case 2: target.SetUVs(ch, Compact(src, compactMap, newCount, v => (Vector2)v)); break;
                        case 3: target.SetUVs(ch, Compact(src, compactMap, newCount, v => (Vector3)v)); break;
                        default: target.SetUVs(ch, Compact(src, compactMap, newCount, v => v)); break;
                    }
                }
                if (tangents != null) target.tangents = Compact(tangents, compactMap, newCount);
                if (colors != null) target.colors = Compact(colors, compactMap, newCount);
                if (boneWeights != null) target.boneWeights = Compact(boneWeights, compactMap, newCount);
                for (int ch = 0; ch < 8; ch++)
                    raw[ch]?.Compacted(compactMap, newCount).Restore(target);
            }

            static List<T> Compact<T>(List<Vector4> src, int[] compactMap, int newCount, Func<Vector4, T> convert)
            {
                var result = new T[newCount];
                for (int i = 0; i < compactMap.Length; i++)
                    if (compactMap[i] >= 0) result[compactMap[i]] = convert(src[i]);
                return new List<T>(result);
            }

            static T[] Compact<T>(T[] src, int[] compactMap, int newCount)
            {
                var result = new T[newCount];
                for (int i = 0; i < compactMap.Length; i++)
                    if (compactMap[i] >= 0) result[compactMap[i]] = src[i];
                return result;
            }

            static bool Vec4Equal(Vector4 a, Vector4 b, float eps)
                => Mathf.Abs(a.x - b.x) <= eps && Mathf.Abs(a.y - b.y) <= eps
                && Mathf.Abs(a.z - b.z) <= eps && Mathf.Abs(a.w - b.w) <= eps;
        }

        // Two shells are instance copies when their UV boxes overlap by at least half of the smaller one: one shell
        // sits inside the other's UV footprint (an instance or mirror pattern, not a chart-edge seam). Tuning here
        // trades false blocks (legitimate near-coincident charts) against false passes (instance pairs welded, then
        // re-fragmented by the symmetry split). The same either way round.
        static bool InstancePair(UvShell ba, UvShell bb)
        {
            float ix0 = Mathf.Max(ba.boundsMin.x, bb.boundsMin.x);
            float iy0 = Mathf.Max(ba.boundsMin.y, bb.boundsMin.y);
            float ix1 = Mathf.Min(ba.boundsMax.x, bb.boundsMax.x);
            float iy1 = Mathf.Min(ba.boundsMax.y, bb.boundsMax.y);
            if (ix1 <= ix0 || iy1 <= iy0) return false;
            float interArea = (ix1 - ix0) * (iy1 - iy0);
            float aArea = Mathf.Max(ba.boundsMax.x - ba.boundsMin.x, 1e-9f) * Mathf.Max(ba.boundsMax.y - ba.boundsMin.y, 1e-9f);
            float bArea = Mathf.Max(bb.boundsMax.x - bb.boundsMin.x, 1e-9f) * Mathf.Max(bb.boundsMax.y - bb.boundsMin.y, 1e-9f);
            float smallerArea = Mathf.Min(aArea, bArea);
            const float kInstanceOverlapFrac = 0.5f;
            return smallerArea > 0f && interArea / smallerArea >= kInstanceOverlapFrac;
        }

        static long SpatialKey(Vector3 v, float cellSize)
        {
            long x = (long)Mathf.FloorToInt(v.x / cellSize);
            long y = (long)Mathf.FloorToInt(v.y / cellSize);
            long z = (long)Mathf.FloorToInt(v.z / cellSize);
            // Simple hash combine
            return x * 73856093L ^ y * 19349663L ^ z * 83492791L;
        }

        static bool VecEqual(Vector3 a, Vector3 b, float eps)
        {
            return Mathf.Abs(a.x - b.x) <= eps &&
                   Mathf.Abs(a.y - b.y) <= eps &&
                   Mathf.Abs(a.z - b.z) <= eps;
        }

        static bool Vec2Equal(Vector2 a, Vector2 b, float eps)
        {
            return Mathf.Abs(a.x - b.x) <= eps &&
                   Mathf.Abs(a.y - b.y) <= eps;
        }
    }
}
