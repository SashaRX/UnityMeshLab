// SymmetrySplitShells.cs — Split UV0 shells with symmetry overlap
// Detects mirrored geometry sharing the same UV0 space, duplicates boundary
// vertices to break topological connection so xatlas repacks them as separate charts.
// Place in Assets/Editor/

using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public static class SymmetrySplitShells
    {
        const float UV_NEAR = 0.01f;   // UV0 centroid distance threshold (legacy)
        const float POS_FAR = 0.5f;    // 3D centroid distance threshold (legacy)
        const float GRID_CELL = 0.01f; // spatial hash cell for UV0 centroids (legacy)
        const int MIN_FACES = 20;      // avoid splitting tiny shells from noisy matches

        public enum ThresholdMode
        {
            LegacyFixed = 0,
            Adaptive = 1
        }

        struct ThresholdSet
        {
            public float uvNear;
            public float posFar;
            public float gridCell;
        }

        static ThresholdMode s_thresholdMode = ThresholdMode.LegacyFixed;
        static bool s_adaptiveModeLogged;

        // ── Benchmark counters (reset by the caller, read after Split/SplitWithParams) ──
        /// <summary>
        /// Number of shells matched via the descriptor-distance fallback during the most
        /// recent <see cref="SplitWithParams"/> call. Read after Split completes; reset
        /// by the caller (e.g. BenchmarkRecorder) before each pipeline run.
        /// </summary>
        public static int LastFallbackCount;
        /// <summary>Total number of shells split across all Split*/SplitWithParams calls since the counter was reset.</summary>
        public static int LastTotalSplitCount;

        /// <summary>
        /// Controls threshold strategy for symmetry split detection.
        /// Default is LegacyFixed for backward compatibility.
        /// </summary>
        public static ThresholdMode CurrentThresholdMode
        {
            get => s_thresholdMode;
            set
            {
                if (s_thresholdMode == value) return;
                s_thresholdMode = value;
                s_adaptiveModeLogged = false;
            }
        }

        /// <summary>
        /// Parameters describing how a shell was split. Stored so that
        /// the same split can be applied to other LOD levels.
        /// </summary>
        public struct SplitParams
        {
            public int foldCount;        // N (2 for binary mirror, >2 for rotational)
            public int axis;             // split axis for binary, rotation axis for N-fold
            public float splitThreshold; // for binary: value along axis
            public Vector3 center;       // rotation center for N-fold
            public int sourceShellId;    // shellId from source LOD (diagnostic)
            public ulong sourceShellSignature; // stable UV descriptor hash from source shell
            public Vector2 sourceUvCentroid; // source shell UV centroid (for fallback matching)
            public Vector2 sourceUvSize; // source shell UV bounds size (for fallback matching)
            public int sourceFaceCount;  // source shell face count (for fallback matching)
            public int sourceDescriptorHash; // UvShell.descriptor.stableHash (if available)
            public float sourceUvArea;   // signed UV shell area from descriptor
            public float sourceBoundaryLength; // UV boundary length from descriptor
            public Vector3 sourceWorldCentroid; // world-space centroid from source shell
            public Vector3 sourceWorldNormal; // averaged source shell normal
            public int sourceGroupId;    // cross-LOD shell group identifier
            public bool sourceMirrored;  // descriptor/area-based orientation flag
        }

        struct ShellStateSnapshot
        {
            public int shellId;
            public ulong signature; // bounds-based signature
            public int descriptorHash;
            public Vector2 uvCentroid;
            public Vector2 uvSize;
            public float uvArea;
            public float boundaryLength;
            public Vector3 worldCentroid;
            public Vector3 worldNormal;
            public int faceCount;
            public int groupId;
            public bool mirrored;
        }

        struct SplitInfo
        {
            public int shellIndex;
            public int axis; // 0=X, 1=Y, 2=Z
            public float splitThreshold; // 3D position along axis to split at
        }

        /// <summary>
        /// Detect and split shells with symmetry overlap.
        /// Modifies mesh in-place, adds new shells to the list.
        /// Returns number of shells split.
        /// </summary>
        public static int Split(Mesh mesh, List<UvShell> shells)
        {
            return Split(mesh, shells, 0.10f);
        }

        // No default value here: it would overlap the 2-arg overload above
        // (Sonar csharpsquid:S3427) — that overload already supplies 0.10f.
        public static int Split(Mesh mesh, List<UvShell> shells, float separationThreshold)
        {
            var splits = DetectBinarySplits(mesh, shells);
            if (splits.Count == 0) return 0;

            int totalSplit = 0;
            foreach (var sp in splits)
                totalSplit += ApplyBinarySplit(mesh, shells, sp.shellIndex, sp.axis, sp.splitThreshold, separationThreshold);

            LastTotalSplitCount += totalSplit;
            return totalSplit;
        }

        // ═══════════════════════════════════════════════════════════════
        //  Overload: Split with parameter output (for source LOD)
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// Split shells and output parameters so target LODs can replicate
        /// the same split pattern. Call this on the source LOD first.
        /// </summary>
        public static int Split(Mesh mesh, List<UvShell> shells, out List<SplitParams> outParams)
        {
            return Split(mesh, shells, out outParams, 0.10f);
        }

        public static int Split(Mesh mesh, List<UvShell> shells, out List<SplitParams> outParams, float separationThreshold)
        {
            outParams = new List<SplitParams>();
            var verts = mesh.vertices;
            var uv0 = mesh.uv;
            var tris = mesh.triangles;

            if (uv0 == null || uv0.Length == 0 || tris.Length == 0)
                return 0;

            int faceCount = tris.Length / 3;
            var uv0C = new Vector2[faceCount];
            var posC = new Vector3[faceCount];
            for (int f = 0; f < faceCount; f++)
            {
                int v0 = tris[f * 3], v1 = tris[f * 3 + 1], v2 = tris[f * 3 + 2];
                uv0C[f] = (uv0[v0] + uv0[v1] + uv0[v2]) / 3f;
                posC[f] = (verts[v0] + verts[v1] + verts[v2]) / 3f;
            }

            // Detect N-fold rotational symmetry per shell
            int totalSplit = 0;
            int nFoldParamsCount = 0;
            int binaryParamsCount = 0;
            int shellCountBefore = shells.Count;
            var sourceDescriptors = new ShellStateSnapshot[shellCountBefore];
            var nFoldProcessedShells = new HashSet<int>();
            var sourceNormals = mesh.normals;
            for (int i = 0; i < shellCountBefore; i++)
                sourceDescriptors[i] = BuildShellSnapshot(shells[i], verts, sourceNormals);

            // Stage 1: Detect + Apply N-fold splits.
            UvtLog.Verbose($"[SymSplit] Stage 1/2: Detect+Apply N-fold (shells={shellCountBefore})");
            for (int si = 0; si < shellCountBefore; si++)
            {
                var shell = shells[si];
                if (shell.faceIndices.Count < 4) continue;

                int N = DetectFoldCount(shell, uv0C, posC, tris, verts,
                    out int rotAxis, out Vector3 center, out float voteRatio);

                // N-fold gate: only cut if the rotational evidence is strong AND
                // the shell's UV genuinely self-overlaps. DetectFoldCount looks at
                // 3D rotational symmetry, so a cleanly unwrapped cylinder (clean
                // rectangle, no UV overlap) trips it even though xatlas can pack
                // the chart as-is — and cutting it into N sawtooth sectors
                // strictly degrades the unwrap.
                //
                //  - voteRatio: fraction of sampled faces that agreed on this N.
                //    A real N-fold-stacked chart sees most of its faces voting;
                //    a weak signal (5/50 = 10% in the bug case) is almost always
                //    noise from a sparse coincidence.
                //  - UvCoverageRatio = sum(|tri UV area|) / bbox UV area:
                //    ~1 for a clean wrap, ~N for N stacked instances. 1.5
                //    cleanly separates the cases regardless of mesh scale or
                //    triangle count.
                //
                // Coverage and votes are a fast source gate; prescribed target
                // cuts additionally require a positive-area UV intersection.
                if (N >= 3)
                {
                    float coverageRatio = UvCoverageRatio(shell, uv0, tris);
                    bool coverageStacked = coverageRatio >= 1.5f;
                    bool votesStrong = voteRatio >= 0.30f;
                    UvtLog.Verbose($"[SymSplit] Shell {si}: N-fold candidate N={N} " +
                        $"voteRatio={voteRatio:P0} coverage={coverageRatio:F2} " +
                        $"(stacked={coverageStacked}, strongVotes={votesStrong})");
                    if (!(coverageStacked && votesStrong))
                    {
                        UvtLog.Verbose($"[SymSplit] Shell {si}: gating out N-fold cut " +
                            $"— need both coverage>=1.5 AND voteRatio>=0.30");
                        N = 1;
                    }
                }

                if (N >= 3)
                {
                    // N-fold rotational split
                    int splitCount = ApplyNFoldSplit(mesh, shells, si, N, rotAxis, center, posC);
                    if (splitCount > 0)
                    {
                        outParams.Add(new SplitParams
                        {
                            foldCount = N,
                            axis = rotAxis,
                            center = center,
                            splitThreshold = 0f,
                            sourceShellId = sourceDescriptors[si].shellId,
                            sourceShellSignature = sourceDescriptors[si].signature,
                            sourceUvCentroid = sourceDescriptors[si].uvCentroid,
                            sourceUvSize = sourceDescriptors[si].uvSize,
                            sourceFaceCount = sourceDescriptors[si].faceCount,
                            sourceDescriptorHash = sourceDescriptors[si].descriptorHash,
                            sourceUvArea = sourceDescriptors[si].uvArea,
                            sourceBoundaryLength = sourceDescriptors[si].boundaryLength,
                            sourceWorldCentroid = sourceDescriptors[si].worldCentroid,
                            sourceWorldNormal = sourceDescriptors[si].worldNormal,
                            sourceGroupId = sourceDescriptors[si].groupId,
                            sourceMirrored = sourceDescriptors[si].mirrored
                        });
                        nFoldParamsCount++;
                        totalSplit += splitCount;
                        nFoldProcessedShells.Add(si);
                        UvtLog.Info($"[SymSplit] Shell {si}: N-fold rotational N={N} axis={AxisName(rotAxis)} center=({center.x:F2},{center.y:F2},{center.z:F2})");
                        // Reread mesh data after modification
                        verts = mesh.vertices;
                        uv0 = mesh.uv;
                        tris = mesh.triangles;
                        faceCount = tris.Length / 3;
                        uv0C = new Vector2[faceCount];
                        posC = new Vector3[faceCount];
                        for (int f = 0; f < faceCount; f++)
                        {
                            int v0 = tris[f * 3], v1 = tris[f * 3 + 1], v2 = tris[f * 3 + 2];
                            uv0C[f] = (uv0[v0] + uv0[v1] + uv0[v2]) / 3f;
                            posC[f] = (verts[v0] + verts[v1] + verts[v2]) / 3f;
                        }
                        continue;
                    }
                }

                // Fall back to binary detection (below)
            }

            // Stage 2: Detect + Apply binary splits on shells not processed by N-fold stage.
            var binaryCandidateShells = new HashSet<int>();
            for (int si = 0; si < shellCountBefore; si++)
                if (!nFoldProcessedShells.Contains(si))
                    binaryCandidateShells.Add(si);

            if (binaryCandidateShells.Count > 0)
            {
                UvtLog.Verbose($"[SymSplit] Stage 2/2: Detect+Apply binary on remaining shells (remaining={binaryCandidateShells.Count})");
                var binarySplits = DetectBinarySplits(mesh, shells, binaryCandidateShells);
                foreach (var sp in binarySplits)
                {
                    int splitCount = ApplyBinarySplit(mesh, shells, sp.shellIndex, sp.axis, sp.splitThreshold, separationThreshold);
                    if (splitCount <= 0) continue;
                    totalSplit += splitCount;

                    if (sp.shellIndex < 0 || sp.shellIndex >= sourceDescriptors.Length) continue;
                    var src = sourceDescriptors[sp.shellIndex];
                    outParams.Add(new SplitParams
                    {
                        foldCount = 2,
                        axis = sp.axis,
                        splitThreshold = sp.splitThreshold,
                        center = Vector3.zero,
                        sourceShellId = src.shellId,
                        sourceShellSignature = src.signature,
                        sourceUvCentroid = src.uvCentroid,
                        sourceUvSize = src.uvSize,
                        sourceFaceCount = src.faceCount,
                        sourceDescriptorHash = src.descriptorHash,
                        sourceUvArea = src.uvArea,
                        sourceBoundaryLength = src.boundaryLength,
                        sourceWorldCentroid = src.worldCentroid,
                        sourceWorldNormal = src.worldNormal,
                        sourceGroupId = src.groupId,
                        sourceMirrored = src.mirrored
                    });
                    binaryParamsCount++;
                }
            }

            UvtLog.Info(UvtLog.Category.SymSplit, $"Split params: total={outParams.Count}, N-fold={nFoldParamsCount}, binary={binaryParamsCount}; applied splits total={totalSplit}");
            LastTotalSplitCount += totalSplit;
            return totalSplit;
        }

        // ═══════════════════════════════════════════════════════════════
        //  SplitWithParams: apply prescribed split (for target LODs)
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// Apply the same split pattern from source LOD to a target LOD mesh.
        /// Guarantees identical shell count regardless of LOD simplification.
        /// </summary>
        public static int SplitWithParams(Mesh mesh, List<UvShell> shells, List<SplitParams> prescribed)
        {
            if (prescribed == null || prescribed.Count == 0)
                return 0;

            var verts = mesh.vertices;
            var normals = mesh.normals;
            var uv0 = mesh.uv;
            var tris = mesh.triangles;
            if (uv0 == null || uv0.Length == 0 || tris.Length == 0)
                return 0;

            int faceCount = tris.Length / 3;
            var uv0C = new Vector2[faceCount];
            var posC = new Vector3[faceCount];
            for (int f = 0; f < faceCount; f++)
            {
                int v0 = tris[f * 3], v1 = tris[f * 3 + 1], v2 = tris[f * 3 + 2];
                uv0C[f] = (uv0[v0] + uv0[v1] + uv0[v2]) / 3f;
                posC[f] = (verts[v0] + verts[v1] + verts[v2]) / 3f;
            }

            int totalSplit = 0;
            int shellCountBefore = shells.Count;
            var usedShells = new HashSet<int>();
            var processedShells = new HashSet<int>();
            // A shell's UV0 overlap depends only on the mesh streams, which change only
            // when a split is applied: every parameter otherwise rescans the same shells.
            var uv0Overlap = new Dictionary<int, bool>();
            bool ShellHasUv0Overlap(int shellIndex)
            {
                if (!uv0Overlap.TryGetValue(shellIndex, out bool overlap))
                {
                    overlap = HasUv0Overlap(shells[shellIndex], uv0, tris);
                    uv0Overlap.Add(shellIndex, overlap);
                }
                return overlap;
            }

            foreach (var p in prescribed)
            {
                if (p.foldCount < 2) continue;

                int bestShell = -1;
                float bestDistance = float.MaxValue;

                // 1) Exact signature match first.
                for (int si = 0; si < shellCountBefore; si++)
                {
                    if (usedShells.Contains(si)) continue;
                    var shell = shells[si];
                    if (p.foldCount >= 3 && !ShellHasUv0Overlap(si)) continue;

                    var descriptor = BuildShellSnapshot(shell, verts, normals);
                    bool descriptorMatch = p.sourceDescriptorHash != 0 && descriptor.descriptorHash != 0
                        ? descriptor.descriptorHash == p.sourceDescriptorHash
                        : descriptor.signature == p.sourceShellSignature;
                    if (!descriptorMatch) continue;
                    if (p.sourceGroupId != 0 && descriptor.groupId != p.sourceGroupId) continue;
                    float distance = DescriptorDistance(p, descriptor);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        bestShell = si;
                    }
                }

                bool usedFallback = false;
                if (bestShell < 0)
                {
                    // 2) Fallback: nearest descriptor distance.
                    for (int si = 0; si < shellCountBefore; si++)
                    {
                        if (usedShells.Contains(si)) continue;
                        var shell = shells[si];
                        if (p.foldCount >= 3 && !ShellHasUv0Overlap(si)) continue;

                        var descriptor = BuildShellSnapshot(shell, verts, normals);
                        if (p.sourceGroupId != 0 && descriptor.groupId != p.sourceGroupId) continue;
                        float distance = DescriptorDistance(p, descriptor);
                        if (distance < bestDistance)
                        {
                            bestDistance = distance;
                            bestShell = si;
                        }
                    }

                    if (bestShell >= 0)
                    {
                        usedFallback = true;
                        LastFallbackCount++;
                        string fallbackTag = p.foldCount == 2 ? "PrescribedBinary " : "";
                        UvtLog.Warn(UvtLog.Category.SymSplit, $"{fallbackTag}SplitWithParams: fallback descriptor match for sourceShellId={p.sourceShellId}, " +
                            $"groupId={p.sourceGroupId}, signature={p.sourceShellSignature}, targetShell={bestShell}, distance={bestDistance:F4}");
                    }
                    else
                    {
                        UvtLog.Verbose(UvtLog.Category.SymSplit, $"SplitWithParams: no matching target shell for sourceShellId={p.sourceShellId}, N={p.foldCount}");
                        continue;
                    }
                }
                usedShells.Add(bestShell);

                if (p.foldCount >= 3)
                {
                    int splitCount = ApplyNFoldSplit(mesh, shells, bestShell, p.foldCount, p.axis, p.center, posC);
                    if (splitCount > 0)
                    {
                        totalSplit += splitCount;
                        UvtLog.Info($"[SymSplit] SplitWithParams: shell {bestShell} → {p.foldCount} sectors (prescribed{(usedFallback ? ", fallback" : string.Empty)})");
                        // Reread after mesh modification
                        verts = mesh.vertices;
                        normals = mesh.normals;
                        uv0Overlap.Clear();
                        uv0 = mesh.uv;
                        tris = mesh.triangles;
                        faceCount = tris.Length / 3;
                        uv0C = new Vector2[faceCount];
                        posC = new Vector3[faceCount];
                        for (int f2 = 0; f2 < faceCount; f2++)
                        {
                            int v0 = tris[f2 * 3], v1 = tris[f2 * 3 + 1], v2 = tris[f2 * 3 + 2];
                            uv0C[f2] = (uv0[v0] + uv0[v1] + uv0[v2]) / 3f;
                            posC[f2] = (verts[v0] + verts[v1] + verts[v2]) / 3f;
                        }
                    }
                }
                else if (processedShells.Contains(bestShell))
                {
                    UvtLog.Warn($"[SymSplit][PrescribedBinary] SplitWithParams: shell {bestShell} already processed in this call, skipping duplicate");
                }
                else
                {
                    int splitCount = ApplyBinarySplit(mesh, shells, bestShell, p.axis, p.splitThreshold);
                    if (splitCount > 0)
                    {
                        processedShells.Add(bestShell);
                        totalSplit += splitCount;
                        UvtLog.Info($"[SymSplit][PrescribedBinary] SplitWithParams: shell {bestShell} axis={AxisName(p.axis)} threshold={p.splitThreshold:F4} (prescribed{(usedFallback ? ", fallback" : string.Empty)})");
                        // Reread after mesh modification
                        verts = mesh.vertices;
                        normals = mesh.normals;
                        uv0Overlap.Clear();
                        uv0 = mesh.uv;
                        tris = mesh.triangles;
                        faceCount = tris.Length / 3;
                        uv0C = new Vector2[faceCount];
                        posC = new Vector3[faceCount];
                        for (int f2 = 0; f2 < faceCount; f2++)
                        {
                            int v0 = tris[f2 * 3], v1 = tris[f2 * 3 + 1], v2 = tris[f2 * 3 + 2];
                            uv0C[f2] = (uv0[v0] + uv0[v1] + uv0[v2]) / 3f;
                            posC[f2] = (verts[v0] + verts[v1] + verts[v2]) / 3f;
                        }
                    }
                    else
                    {
                        UvtLog.Verbose(UvtLog.Category.SymSplit, $"PrescribedBinary SplitWithParams: shell {bestShell} was not split (axis={AxisName(p.axis)}, threshold={p.splitThreshold:F4})");
                    }
                }
            }

            LastTotalSplitCount += totalSplit;
            return totalSplit;
        }

        // The least each half of a quad folded over itself in UV0 takes there, against half a quad at the shell's texel
        // density. Quads across the plane of a mirrored shell are lines in UV0: rounding turns their halves either way.
        const double FoldedShare = .1;

        // Per face of a shell the other half of its quad where a split takes the two to one side, so that it does not run
        // along the diagonal; -1 for a triangle, and for a quad folded over itself in UV0: parting its halves is what a
        // split is for.
        static int[] HalvesOnOneSide(Mesh mesh, int[] tris, List<int> faces)
        {
            var halves = SubmeshTopology.OtherHalves(mesh);
            var uv = mesh.uv; var verts = mesh.vertices;
            if (halves == null || uv.Length != verts.Length) return halves;
            double Uv(int f) => ForwardUvReference.Area(uv[tris[f * 3]], uv[tris[f * 3 + 1]], uv[tris[f * 3 + 2]]);
            double Area(int f) => Vector3.Cross(verts[tris[f * 3 + 1]] - verts[tris[f * 3]], verts[tris[f * 3 + 2]] - verts[tris[f * 3]]).magnitude;
            var own = faces.Where(f => f >= 0 && f < halves.Length).ToList();
            double area = own.Sum(Area);
            double least = area > 0 ? FoldedShare * .5 * own.Sum(f => System.Math.Abs(Uv(f))) / area : 0;
            foreach (int f in own)
            {
                int half = halves[f];
                if (half <= f) continue;
                double first = Uv(f), second = Uv(half);
                if (first * second < 0 && System.Math.Min(System.Math.Abs(first), System.Math.Abs(second)) > least * (Area(f) + Area(half)))
                    halves[f] = halves[half] = -1;
            }
            return halves;
        }

        static int ApplyBinarySplit(Mesh mesh, List<UvShell> shells, int shellIndex, int axis, float threshold)
        {
            return ApplyBinarySplit(mesh, shells, shellIndex, axis, threshold, -1f);
        }

        static int ApplyBinarySplit(Mesh mesh, List<UvShell> shells, int shellIndex, int axis, float threshold, float separationThreshold)
        {
            if (mesh == null || shells == null || shellIndex < 0 || shellIndex >= shells.Count) return 0;
            if (axis < 0 || axis > 2) return 0;

            // Lines and points cannot be split through triangles.
            var topology = SubmeshTopology.Capture(mesh);
            if (topology == null) return 0;
            var tris = topology.Triangles;
            var verts = mesh.vertices;
            if (tris.Length == 0 || verts == null || verts.Length == 0) return 0;

            var shell = shells[shellIndex];
            if (shell.faceIndices == null || shell.faceIndices.Count < 2) return 0;

            var groupA = new List<int>();
            var groupB = new List<int>();
            var halves = HalvesOnOneSide(mesh, tris, shell.faceIndices);
            float Centre(int f) => (verts[tris[f * 3]][axis] + verts[tris[f * 3 + 1]][axis] + verts[tris[f * 3 + 2]][axis]) / 3f;
            foreach (int f in shell.faceIndices)
            {
                if (f < 0 || f * 3 + 2 >= tris.Length) continue;
                // Both halves of a quad go by the quad's centre: no split runs along its diagonal.
                float val = halves == null || halves[f] < 0 ? Centre(f) : (Centre(f) + Centre(halves[f])) * .5f;
                if (val >= threshold) groupA.Add(f);
                else groupB.Add(f);
            }

            if (groupA.Count == 0 || groupB.Count == 0)
            {
                UvtLog.Verbose($"[SymSplit] Shell {shellIndex}: skip (all faces on one side)");
                return 0;
            }

            if (separationThreshold >= 0f)
            {
                Vector3 centerA = Vector3.zero;
                Vector3 centerB = Vector3.zero;
                Vector3 shellMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                Vector3 shellMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);

                foreach (int f in groupA)
                {
                    int v0 = tris[f * 3];
                    int v1 = tris[f * 3 + 1];
                    int v2 = tris[f * 3 + 2];
                    centerA += (verts[v0] + verts[v1] + verts[v2]) / 3f;
                }

                foreach (int f in groupB)
                {
                    int v0 = tris[f * 3];
                    int v1 = tris[f * 3 + 1];
                    int v2 = tris[f * 3 + 2];
                    centerB += (verts[v0] + verts[v1] + verts[v2]) / 3f;
                }

                foreach (int f in shell.faceIndices)
                {
                    if (f < 0 || f * 3 + 2 >= tris.Length) continue;
                    for (int j = 0; j < 3; j++)
                    {
                        int vi = tris[f * 3 + j];
                        shellMin = Vector3.Min(shellMin, verts[vi]);
                        shellMax = Vector3.Max(shellMax, verts[vi]);
                    }
                }

                centerA /= groupA.Count;
                centerB /= groupB.Count;
                float groupSeparation = Vector3.Distance(centerA, centerB);
                float shellExtent = (shellMax - shellMin).magnitude;
                if (shellExtent > 1e-6f && groupSeparation / shellExtent < separationThreshold)
                {
                    UvtLog.Verbose($"[SymSplit] Shell {shellIndex}: skip (3D separation too small: " +
                        $"{groupSeparation:F3}/{shellExtent:F3} = {groupSeparation / shellExtent:P0})");
                    return 0;
                }
            }

            var vertsA = new HashSet<int>();
            var vertsB = new HashSet<int>();
            foreach (int f in groupA)
                for (int j = 0; j < 3; j++)
                    vertsA.Add(tris[f * 3 + j]);
            foreach (int f in groupB)
                for (int j = 0; j < 3; j++)
                    vertsB.Add(tris[f * 3 + j]);

            var boundary = new HashSet<int>(vertsA);
            boundary.IntersectWith(vertsB);
            if (boundary.Count == 0)
            {
                UvtLog.Verbose($"[SymSplit] Shell {shellIndex}: no boundary vertices (already separate)");
                return 0;
            }

            int origVertCount = verts.Length;
            var remap = new Dictionary<int, int>(boundary.Count);
            int offset = 0;
            foreach (int bv in boundary)
                remap[bv] = origVertCount + offset++;

            int newVertCount = origVertCount + boundary.Count;
            var normals = mesh.normals;
            var tangents = mesh.tangents;
            var colors = mesh.colors;
            var boneWeights = mesh.boneWeights;
            bool hasNormals = normals != null && normals.Length == origVertCount;
            bool hasTangents = tangents != null && tangents.Length == origVertCount;
            bool hasColors = colors != null && colors.Length == origVertCount;
            bool hasBW = boneWeights != null && boneWeights.Length == origVertCount;

            var uvLists = new List<Vector4>[8];
            var hasUv = new bool[8];
            for (int ch = 0; ch < 8; ch++)
            {
                uvLists[ch] = new List<Vector4>();
                mesh.GetUVs(ch, uvLists[ch]);
                hasUv[ch] = uvLists[ch].Count == origVertCount;
            }

            var newVerts = new Vector3[newVertCount];
            System.Array.Copy(verts, newVerts, origVertCount);
            Vector3[] newNormals = hasNormals ? new Vector3[newVertCount] : null;
            if (hasNormals) System.Array.Copy(normals, newNormals, origVertCount);
            Vector4[] newTangents = hasTangents ? new Vector4[newVertCount] : null;
            if (hasTangents) System.Array.Copy(tangents, newTangents, origVertCount);
            Color[] newColors = hasColors ? new Color[newVertCount] : null;
            if (hasColors) System.Array.Copy(colors, newColors, origVertCount);
            BoneWeight[] newBW = hasBW ? new BoneWeight[newVertCount] : null;
            if (hasBW) System.Array.Copy(boneWeights, newBW, origVertCount);

            var newUvs = new List<Vector4>[8];
            for (int ch = 0; ch < 8; ch++)
            {
                if (!hasUv[ch]) { newUvs[ch] = null; continue; }
                newUvs[ch] = new List<Vector4>(newVertCount);
                newUvs[ch].AddRange(uvLists[ch]);
                while (newUvs[ch].Count < newVertCount) newUvs[ch].Add(Vector4.zero);
            }

            foreach (var kv in remap)
            {
                int src = kv.Key;
                int dst = kv.Value;
                newVerts[dst] = verts[src];
                if (hasNormals) newNormals[dst] = normals[src];
                if (hasTangents) newTangents[dst] = tangents[src];
                if (hasColors) newColors[dst] = colors[src];
                if (hasBW) newBW[dst] = boneWeights[src];
                for (int ch = 0; ch < 8; ch++)
                    if (hasUv[ch]) newUvs[ch][dst] = uvLists[ch][src];
            }

            int[] newTris = (int[])tris.Clone();
            foreach (int f in groupB)
                for (int j = 0; j < 3; j++)
                {
                    int vi = newTris[f * 3 + j];
                    if (remap.TryGetValue(vi, out int ni))
                        newTris[f * 3 + j] = ni;
                }

            var bindPoses = mesh.bindposes;

            mesh.Clear();
            mesh.vertices = newVerts;
            if (hasNormals) mesh.normals = newNormals;
            if (hasTangents) mesh.tangents = newTangents;
            if (hasColors) mesh.colors = newColors;
            if (hasBW) mesh.boneWeights = newBW;
            if (bindPoses != null && bindPoses.Length > 0) mesh.bindposes = bindPoses;
            for (int ch = 0; ch < 8; ch++)
                if (hasUv[ch]) mesh.SetUVs(ch, newUvs[ch]);

            topology.Apply(mesh, newTris);
            mesh.RecalculateBounds();

            var finalUv0 = mesh.uv;
            var origShell = shells[shellIndex];
            origShell.symSplitAxis = axis;
            origShell.symSplitSide = 1;
            origShell.faceIndices = groupA;
            origShell.vertexIndices.Clear();
            Vector2 mnA = new Vector2(float.MaxValue, float.MaxValue);
            Vector2 mxA = new Vector2(float.MinValue, float.MinValue);
            foreach (int f in groupA)
                for (int j = 0; j < 3; j++)
                {
                    int vi = newTris[f * 3 + j];
                    origShell.vertexIndices.Add(vi);
                    if (vi < finalUv0.Length)
                    {
                        mnA = Vector2.Min(mnA, finalUv0[vi]);
                        mxA = Vector2.Max(mxA, finalUv0[vi]);
                    }
                }
            origShell.boundsMin = mnA;
            origShell.boundsMax = mxA;
            origShell.bboxArea = Mathf.Max(0f, (mxA.x - mnA.x) * (mxA.y - mnA.y));

            var newShell = new UvShell { shellId = shells.Count, symSplitAxis = axis, symSplitSide = -1 };
            newShell.faceIndices = groupB;
            Vector2 mnB = new Vector2(float.MaxValue, float.MaxValue);
            Vector2 mxB = new Vector2(float.MinValue, float.MinValue);
            foreach (int f in groupB)
                for (int j = 0; j < 3; j++)
                {
                    int vi = newTris[f * 3 + j];
                    newShell.vertexIndices.Add(vi);
                    if (vi < finalUv0.Length)
                    {
                        mnB = Vector2.Min(mnB, finalUv0[vi]);
                        mxB = Vector2.Max(mxB, finalUv0[vi]);
                    }
                }
            newShell.boundsMin = mnB;
            newShell.boundsMax = mxB;
            newShell.bboxArea = Mathf.Max(0f, (mxB.x - mnB.x) * (mxB.y - mnB.y));
            shells.Add(newShell);

            UvtLog.Info($"[SymSplit] Shell {shellIndex}: binary split axis={AxisName(axis)} threshold={threshold:F4}, A={groupA.Count}, B={groupB.Count}, boundary={boundary.Count}, verts {origVertCount}→{newVertCount}");
            return 1;
        }

        static List<SplitInfo> DetectBinarySplits(Mesh mesh, List<UvShell> shells, HashSet<int> candidateShells = null)
        {
            var splits = new List<SplitInfo>();
            var verts = mesh.vertices;
            var uv0 = mesh.uv;
            var tris = mesh.triangles;
            if (uv0 == null || uv0.Length == 0 || tris.Length == 0) return splits;
            var uvGeometry = new RemeshNative.Geometry { uv = uv0, indices = tris };
            var overlapTest = new UvAtlasDiagnostics.IntersectionTest();

            int faceCount = tris.Length / 3;
            var uv0C = new Vector2[faceCount];
            var posC = new Vector3[faceCount];
            for (int f = 0; f < faceCount; f++)
            {
                int v0 = tris[f * 3], v1 = tris[f * 3 + 1], v2 = tris[f * 3 + 2];
                uv0C[f] = (uv0[v0] + uv0[v1] + uv0[v2]) / 3f;
                posC[f] = (verts[v0] + verts[v1] + verts[v2]) / 3f;
            }

            for (int si = 0; si < shells.Count; si++)
            {
                if (candidateShells != null && !candidateShells.Contains(si))
                    continue;

                var shell = shells[si];
                var faces = shell.faceIndices;
                if (faces.Count < MIN_FACES) continue;
                var thresholds = GetThresholds(mesh, shell, si, "DetectBinarySplits");

                var grid = new Dictionary<long, List<int>>();
                foreach (int f in faces)
                {
                    long key = UvGridKey(uv0C[f], thresholds);
                    if (!grid.TryGetValue(key, out var bucket))
                    {
                        bucket = new List<int>();
                        grid[key] = bucket;
                    }
                    bucket.Add(f);
                }

                int[] axisVotes = new int[3];
                float[] axisMidpointSum = new float[3];
                bool found = false;

                foreach (int f in faces)
                {
                    var c = uv0C[f];
                    int cx = Mathf.FloorToInt(c.x / thresholds.gridCell);
                    int cy = Mathf.FloorToInt(c.y / thresholds.gridCell);

                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        long nk = GridKey(cx + dx, cy + dy);
                        if (!grid.TryGetValue(nk, out var bucket)) continue;

                        foreach (int g in bucket)
                        {
                            if (g <= f) continue;
                            if (Vector2.Distance(uv0C[f], uv0C[g]) >= thresholds.uvNear) continue;
                            if (Vector3.Distance(posC[f], posC[g]) <= thresholds.posFar) continue;
                            // Nearby centroids are also common in dense, clean charts.
                            // Only a positive-area intersection is evidence of stacking.
                            if (!overlapTest.Overlaps(uvGeometry, f, g)) continue;

                            Vector3 sep = posC[f] - posC[g];
                            float sx = Mathf.Abs(sep.x);
                            float sy = Mathf.Abs(sep.y);
                            float sz = Mathf.Abs(sep.z);
                            Vector3 mid = (posC[f] + posC[g]) * 0.5f;
                            if (sx >= sy && sx >= sz)
                            {
                                axisVotes[0]++;
                                axisMidpointSum[0] += mid.x;
                            }
                            else if (sy >= sz)
                            {
                                axisVotes[1]++;
                                axisMidpointSum[1] += mid.y;
                            }
                            else
                            {
                                axisVotes[2]++;
                                axisMidpointSum[2] += mid.z;
                            }

                            found = true;
                        }
                    }
                }

                if (!found) continue;

                int bestAxis = 0;
                if (axisVotes[1] > axisVotes[bestAxis]) bestAxis = 1;
                if (axisVotes[2] > axisVotes[bestAxis]) bestAxis = 2;

                int axisVoteCount = axisVotes[bestAxis];
                float threshold = axisVoteCount > 0
                    ? axisMidpointSum[bestAxis] / axisVoteCount
                    : 0f;

                splits.Add(new SplitInfo { shellIndex = si, axis = bestAxis, splitThreshold = threshold });
                UvtLog.Verbose($"[SymSplit] Shell {si}: symmetry on {AxisName(bestAxis)} " +
                    $"(threshold={threshold:F3}, {axisVotes[0]}x/{axisVotes[1]}y/{axisVotes[2]}z votes, {faces.Count} faces)");
            }

            return splits;
        }

        // ═══════════════════════════════════════════════════════════════
        //  N-fold rotational symmetry detection
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// Detect if a shell has N-fold rotational symmetry by counting how
        /// many UV0-duplicate face groups exist at distinct angular positions.
        /// Returns N (fold count), rotation axis, and center.
        /// Returns N=1 if no rotational symmetry is found.
        /// Also returns the modal-vote ratio
        /// (bestVotes / sampleCount). Used by the N-fold gate in Split to
        /// distinguish strong rotational evidence from a single accidental
        /// hit on a sparsely-stacked mesh.
        /// </summary>
        static int DetectFoldCount(UvShell shell, Vector2[] uv0C, Vector3[] posC,
            int[] tris, Vector3[] verts, out int rotAxis, out Vector3 center,
            out float voteRatio)
        {
            int n = DetectFoldCountCore(shell, uv0C, posC, tris, verts,
                out rotAxis, out center, out int bestVotes, out int sampleCount);
            voteRatio = sampleCount > 0 ? (float)bestVotes / sampleCount : 0f;
            return n;
        }

        static int DetectFoldCountCore(UvShell shell, Vector2[] uv0C, Vector3[] posC,
            int[] tris, Vector3[] verts, out int rotAxis, out Vector3 center,
            out int bestVotes, out int sampleCount)
        {
            rotAxis = 1; // default Y
            center = Vector3.zero;
            bestVotes = 0;
            sampleCount = 0;

            var faces = shell.faceIndices;
            if (faces.Count < 6) return 1;
            var thresholds = GetThresholds(null, shell, shell.shellId, "DetectFoldCount");

            // Build UV0 centroid spatial hash for this shell
            var grid = new Dictionary<long, List<int>>();
            foreach (int f in faces)
            {
                long key = UvGridKey(uv0C[f], thresholds);
                if (!grid.TryGetValue(key, out var bucket))
                {
                    bucket = new List<int>();
                    grid[key] = bucket;
                }
                bucket.Add(f);
            }

            // For a sample of faces, count how many "copies" each has
            // (faces with same UV0 centroid but different 3D position)
            var copyCounts = new Dictionary<int, int>(); // N → vote count
            int[] axisMinVotes = new int[3]; // votes for rotation axis (axis of MINIMUM separation)
            Vector3 centerSum = Vector3.zero;
            int centerN = 0;

            const int maxSample = 50;

            foreach (int f in faces)
            {
                if (sampleCount >= maxSample) break;

                var c = uv0C[f];
                int cx = Mathf.FloorToInt(c.x / thresholds.gridCell);
                int cy = Mathf.FloorToInt(c.y / thresholds.gridCell);

                int copies = 0;
                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    long nk = GridKey(cx + dx, cy + dy);
                    if (!grid.TryGetValue(nk, out var bucket)) continue;
                    foreach (int g in bucket)
                    {
                        if (g == f) continue;
                        if (Vector2.Distance(uv0C[f], uv0C[g]) >= thresholds.uvNear) continue;
                        if (Vector3.Distance(posC[f], posC[g]) <= thresholds.posFar) continue;
                        copies++;

                        // Vote on rotation axis: axis of MINIMUM separation
                        Vector3 sep = posC[f] - posC[g];
                        float sx = Mathf.Abs(sep.x), sy = Mathf.Abs(sep.y), sz = Mathf.Abs(sep.z);
                        if (sx <= sy && sx <= sz) axisMinVotes[0]++;
                        else if (sy <= sz) axisMinVotes[1]++;
                        else axisMinVotes[2]++;
                    }
                }

                if (copies > 0)
                {
                    int N = copies + 1;
                    if (!copyCounts.ContainsKey(N)) copyCounts[N] = 0;
                    copyCounts[N]++;
                    centerSum += posC[f];
                    centerN++;
                }
                sampleCount++;
            }

            if (copyCounts.Count == 0) return 1;

            // Find modal N (most common copy count)
            int bestN = 1;
            bestVotes = 0;
            foreach (var kv in copyCounts)
            {
                if (kv.Value > bestVotes)
                {
                    bestN = kv.Key;
                    bestVotes = kv.Value;
                }
            }

            if (bestN <= 2) return bestN; // binary or none

            // Rotation axis = axis with MOST votes for minimum separation
            rotAxis = 0;
            if (axisMinVotes[1] > axisMinVotes[rotAxis]) rotAxis = 1;
            if (axisMinVotes[2] > axisMinVotes[rotAxis]) rotAxis = 2;

            // Center = mean of all face centroids in the shell
            center = Vector3.zero;
            foreach (int f in faces) center += posC[f];
            center /= faces.Count;

            UvtLog.Verbose($"[SymSplit] DetectFoldCount: N={bestN} (votes: {bestVotes}/{sampleCount}), " +
                $"rotAxis={AxisName(rotAxis)} ({axisMinVotes[0]}x/{axisMinVotes[1]}y/{axisMinVotes[2]}z)");

            return bestN;
        }

        // ═══════════════════════════════════════════════════════════════
        //  N-fold angular sector split
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// Split a shell into N angular sectors around the given rotation axis.
        /// Modifies mesh in-place, updates shell list. Returns 1 on success, 0 on failure.
        /// </summary>
        static int ApplyNFoldSplit(Mesh mesh, List<UvShell> shells, int shellIndex,
            int N, int rotAxis, Vector3 center, Vector3[] posC)
        {
            var shell = shells[shellIndex];
            var faces = shell.faceIndices;
            // Lines and points cannot be split through triangles.
            var topology = SubmeshTopology.Capture(mesh);
            if (topology == null) return 0;
            var tris = topology.Triangles;
            var verts = mesh.vertices;

            // Assign faces to angular sectors
            var sectors = new List<int>[N];
            for (int k = 0; k < N; k++) sectors[k] = new List<int>();

            float sectorAngle = 2f * Mathf.PI / N;
            var halves = HalvesOnOneSide(mesh, tris, faces);

            foreach (int f in faces)
            {
                // Both halves of a quad go by the quad's centre: no split runs along its diagonal.
                var faceCentre = halves == null || halves[f] < 0 ? posC[f] : (posC[f] + posC[halves[f]]) * .5f;
                float angle = ComputeAngle(faceCentre, center, rotAxis);
                int sector = Mathf.FloorToInt((angle + Mathf.PI) / sectorAngle) % N;
                if (sector < 0) sector += N;
                sectors[sector].Add(f);
            }

            // Validate: all sectors should have faces
            int emptySectors = 0;
            for (int k = 0; k < N; k++)
                if (sectors[k].Count == 0) emptySectors++;

            if (emptySectors > 0)
            {
                UvtLog.Verbose($"[SymSplit] NFold: {emptySectors}/{N} empty sectors, skipping");
                return 0;
            }

            // Find vertices per sector and compute boundary remaps
            var sectorVerts = new HashSet<int>[N];
            for (int k = 0; k < N; k++)
            {
                sectorVerts[k] = new HashSet<int>();
                foreach (int f in sectors[k])
                    for (int j = 0; j < 3; j++)
                        sectorVerts[k].Add(tris[f * 3 + j]);
            }

            // For each vertex, find which sectors use it. If used by multiple
            // sectors, keep original index for the lowest-numbered sector and
            // create new indices for higher-numbered sectors.
            int origVertCount = verts.Length;
            int newVertOffset = 0;
            var sectorRemaps = new Dictionary<int, int>[N];
            for (int k = 0; k < N; k++) sectorRemaps[k] = new Dictionary<int, int>();

            var vertexSectorSet = new Dictionary<int, List<int>>();
            for (int k = 0; k < N; k++)
                foreach (int vi in sectorVerts[k])
                {
                    if (!vertexSectorSet.TryGetValue(vi, out var list))
                    {
                        list = new List<int>();
                        vertexSectorSet[vi] = list;
                    }
                    list.Add(k);
                }

            foreach (var kv in vertexSectorSet)
            {
                int vi = kv.Key;
                var sects = kv.Value;
                if (sects.Count <= 1) continue;
                sects.Sort();
                // Sector sects[0] keeps original, others get new indices
                for (int i = 1; i < sects.Count; i++)
                {
                    sectorRemaps[sects[i]][vi] = origVertCount + newVertOffset;
                    newVertOffset++;
                }
            }

            if (newVertOffset == 0)
            {
                UvtLog.Verbose($"[SymSplit] NFold: no boundary vertices to duplicate");
                return 0;
            }

            // Apply mesh modification
            int totalNewVerts = newVertOffset;
            int newVertCount = origVertCount + totalNewVerts;

            var normals = mesh.normals;
            var tangents = mesh.tangents;
            var colors = mesh.colors;
            var boneWeights = mesh.boneWeights;

            bool hasNormals = normals != null && normals.Length == origVertCount;
            bool hasTangents = tangents != null && tangents.Length == origVertCount;
            bool hasColors = colors != null && colors.Length == origVertCount;
            bool hasBW = boneWeights != null && boneWeights.Length == origVertCount;

            var uvLists = new List<Vector4>[8];
            var hasUv = new bool[8];
            for (int ch = 0; ch < 8; ch++)
            {
                uvLists[ch] = new List<Vector4>();
                mesh.GetUVs(ch, uvLists[ch]);
                hasUv[ch] = uvLists[ch].Count == origVertCount;
            }

            // Expand arrays
            var newVerts = new Vector3[newVertCount];
            System.Array.Copy(verts, newVerts, origVertCount);
            Vector3[] newNormals = hasNormals ? new Vector3[newVertCount] : null;
            if (hasNormals) System.Array.Copy(normals, newNormals, origVertCount);
            Vector4[] newTangents = hasTangents ? new Vector4[newVertCount] : null;
            if (hasTangents) System.Array.Copy(tangents, newTangents, origVertCount);
            Color[] newColors = hasColors ? new Color[newVertCount] : null;
            if (hasColors) System.Array.Copy(colors, newColors, origVertCount);
            BoneWeight[] newBW = hasBW ? new BoneWeight[newVertCount] : null;
            if (hasBW) System.Array.Copy(boneWeights, newBW, origVertCount);

            var newUvs = new List<Vector4>[8];
            for (int ch = 0; ch < 8; ch++)
            {
                if (!hasUv[ch]) { newUvs[ch] = null; continue; }
                newUvs[ch] = new List<Vector4>(newVertCount);
                newUvs[ch].AddRange(uvLists[ch]);
                while (newUvs[ch].Count < newVertCount)
                    newUvs[ch].Add(Vector4.zero);
            }

            // Copy boundary vertex attributes to new slots
            for (int k = 0; k < N; k++)
            {
                foreach (var kv in sectorRemaps[k])
                {
                    int src = kv.Key, dst = kv.Value;
                    newVerts[dst] = verts[src];
                    if (hasNormals) newNormals[dst] = normals[src];
                    if (hasTangents) newTangents[dst] = tangents[src];
                    if (hasColors) newColors[dst] = colors[src];
                    if (hasBW) newBW[dst] = boneWeights[src];
                    for (int ch = 0; ch < 8; ch++)
                        if (hasUv[ch]) newUvs[ch][dst] = uvLists[ch][src];
                }
            }

            // Remap triangle indices per sector
            int[] newTris = (int[])tris.Clone();
            for (int k = 0; k < N; k++)
            {
                if (sectorRemaps[k].Count == 0) continue;
                foreach (int f in sectors[k])
                    for (int j = 0; j < 3; j++)
                    {
                        int vi = newTris[f * 3 + j];
                        if (sectorRemaps[k].TryGetValue(vi, out int ni))
                            newTris[f * 3 + j] = ni;
                    }
            }

            // Capture bind poses before Clear
            var bindPoses = mesh.bindposes;

            // Apply to mesh
            mesh.Clear();
            mesh.vertices = newVerts;
            if (hasNormals) mesh.normals = newNormals;
            if (hasTangents) mesh.tangents = newTangents;
            if (hasColors) mesh.colors = newColors;
            if (hasBW) mesh.boneWeights = newBW;
            if (bindPoses != null && bindPoses.Length > 0)
                mesh.bindposes = bindPoses;
            for (int ch = 0; ch < 8; ch++)
            {
                if (!hasUv[ch]) continue;
                mesh.SetUVs(ch, newUvs[ch]);
            }

            // Restore submeshes
            topology.Apply(mesh, newTris);
            mesh.RecalculateBounds();

            // Update shell list — sector 0 replaces original, sectors 1..N-1 are new
            var finalUv0 = mesh.uv;

            for (int k = 0; k < N; k++)
            {
                UvShell target;
                if (k == 0)
                {
                    target = shells[shellIndex];
                    target.faceIndices = sectors[0];
                    target.vertexIndices.Clear();
                }
                else
                {
                    target = new UvShell { shellId = shells.Count };
                    target.faceIndices = sectors[k];
                    shells.Add(target);
                }

                target.symSplitAxis = rotAxis;
                target.symSplitSide = k; // sector index

                Vector2 mn = new Vector2(float.MaxValue, float.MaxValue);
                Vector2 mx = new Vector2(float.MinValue, float.MinValue);
                foreach (int f in sectors[k])
                    for (int j = 0; j < 3; j++)
                    {
                        int vi = newTris[f * 3 + j];
                        target.vertexIndices.Add(vi);
                        if (vi < finalUv0.Length)
                        {
                            mn = Vector2.Min(mn, finalUv0[vi]);
                            mx = Vector2.Max(mx, finalUv0[vi]);
                        }
                    }
                target.boundsMin = mn;
                target.boundsMax = mx;
                target.bboxArea = Mathf.Max(0f, (mx.x - mn.x) * (mx.y - mn.y));
            }

            UvtLog.Info($"[SymSplit] NFold: shell {shellIndex} → {N} sectors, " +
                $"{totalNewVerts} boundary verts duplicated ({origVertCount} → {newVertCount})");

            return 1;
        }

        // ═══════════════════════════════════════════════════════════════
        //  Helpers
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// Ratio of summed |triangle UV area| to UV bbox area for a shell.
        /// A clean non-overlapping unwrap covers a fraction of its bbox so the
        /// ratio is &lt;= 1.0 (rectangle wrap ≈ 1.0, irregular shapes lower).
        /// N stacked / mirrored UV instances inside one shell push the ratio
        /// toward N — this is the "xatlas can't pack as-is" signal that the
        /// N-fold gate uses to decide whether the rotational cut is needed.
        /// Returns 0 when the shell or its bbox is degenerate.
        /// </summary>
        static float UvCoverageRatio(UvShell shell, Vector2[] uv0, int[] tris)
        {
            if (shell == null || shell.faceIndices == null || shell.faceIndices.Count == 0)
                return 0f;
            float bboxW = Mathf.Max(shell.boundsMax.x - shell.boundsMin.x, 1e-9f);
            float bboxH = Mathf.Max(shell.boundsMax.y - shell.boundsMin.y, 1e-9f);
            float bboxArea = bboxW * bboxH;
            if (bboxArea < 1e-12f) return 0f;

            float sumAbsArea = 0f;
            foreach (int f in shell.faceIndices)
            {
                int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];
                if (i0 >= uv0.Length || i1 >= uv0.Length || i2 >= uv0.Length) continue;
                Vector2 a = uv0[i0], b = uv0[i1], c = uv0[i2];
                sumAbsArea += 0.5f * Mathf.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y));
            }
            return sumAbsArea / bboxArea;
        }

        /// <summary>
        /// Check if a shell has UV0 overlap (multiple faces sharing the same UV0 space
        /// but at different 3D positions). Tests positive-area intersections.
        /// </summary>
        internal static bool HasUv0Overlap(UvShell shell, Vector2[] uv0, int[] triangles)
        {
            var report = UvAtlasDiagnostics.Measure(UvAtlasDiagnostics.ShellGeometry(shell.faceIndices, triangles,
                vertex => uv0[vertex]), System.Threading.CancellationToken.None, comparisonBudget: 200000);
            // Only a witnessed intersection authorizes a split; exhausting the
            // budget without a witness is not evidence of stacking.
            return report.pairs > 0;
        }

        /// <summary>
        /// Compute angle of a position around a rotation axis relative to a center.
        /// Returns angle in [-PI, PI].
        /// </summary>
        static float ComputeAngle(Vector3 pos, Vector3 center, int rotAxis)
        {
            Vector3 d = pos - center;
            // Project onto the plane perpendicular to rotation axis
            float u, v;
            switch (rotAxis)
            {
                case 0: u = d.z; v = d.y; break; // X axis rotation → YZ plane
                case 1: u = d.x; v = d.z; break; // Y axis rotation → XZ plane
                default: u = d.x; v = d.y; break; // Z axis rotation → XY plane
            }
            return Mathf.Atan2(v, u);
        }

        static ThresholdSet GetThresholds(Mesh mesh, UvShell shell, int shellIndex, string stageTag)
        {
            if (CurrentThresholdMode != ThresholdMode.Adaptive)
                return new ThresholdSet { uvNear = UV_NEAR, posFar = POS_FAR, gridCell = GRID_CELL };

            if (!s_adaptiveModeLogged)
            {
                UvtLog.Info("[SymSplit][AdaptiveThresholds] Adaptive threshold mode enabled.");
                s_adaptiveModeLogged = true;
            }

            Vector2 uvSize = shell.boundsMax - shell.boundsMin;
            float uvDiag = uvSize.magnitude;

            float meshDiag = 0f;
            if (mesh != null)
                meshDiag = mesh.bounds.size.magnitude;

            float uvNearAdaptive = Mathf.Clamp(uvDiag * 0.05f, UV_NEAR * 0.25f, UV_NEAR * 5f);
            float posFarAdaptive = Mathf.Clamp(meshDiag * 0.03f, POS_FAR * 0.25f, POS_FAR * 4f);
            if (posFarAdaptive <= 1e-6f)
                posFarAdaptive = POS_FAR;

            float gridCellAdaptive = Mathf.Clamp(uvNearAdaptive * 0.5f, GRID_CELL * 0.25f, GRID_CELL * 5f);
            if (gridCellAdaptive <= 1e-6f)
                gridCellAdaptive = GRID_CELL;

            UvtLog.Verbose($"[SymSplit][AdaptiveThresholds] stage={stageTag}, shell={shellIndex}, " +
                $"uvNear={uvNearAdaptive:F6} (legacy={UV_NEAR:F6}), " +
                $"posFar={posFarAdaptive:F6} (legacy={POS_FAR:F6}), " +
                $"gridCell={gridCellAdaptive:F6} (legacy={GRID_CELL:F6}), " +
                $"uvDiag={uvDiag:F6}, meshDiag={meshDiag:F6}");

            return new ThresholdSet
            {
                uvNear = uvNearAdaptive,
                posFar = posFarAdaptive,
                gridCell = gridCellAdaptive
            };
        }

        static long UvGridKey(Vector2 uv, ThresholdSet thresholds)
        {
            int cx = Mathf.FloorToInt(uv.x / thresholds.gridCell);
            int cy = Mathf.FloorToInt(uv.y / thresholds.gridCell);
            return GridKey(cx, cy);
        }

        static long GridKey(int cx, int cy)
        {
            return (long)cx * 73856093L ^ (long)cy * 19349663L;
        }

        static string AxisName(int axis)
        {
            return axis == 0 ? "X" : axis == 1 ? "Y" : "Z";
        }

        // vertices/normals are the mesh's current streams, read once by the caller:
        // each Mesh getter copies the whole array, and a snapshot runs per shell.
        static ShellStateSnapshot BuildShellSnapshot(UvShell shell, Vector3[] vertices, Vector3[] normals)
        {
            Vector2 uvSize = shell.boundsMax - shell.boundsMin;
            Vector3 worldCentroid = Vector3.zero;
            Vector3 worldNormal = Vector3.zero;
            int centroidCount = 0;
            foreach (int vi in shell.vertexIndices)
            {
                if (vi >= 0 && vi < vertices.Length)
                {
                    worldCentroid += vertices[vi];
                    centroidCount++;
                }
                if (normals != null && vi >= 0 && vi < normals.Length)
                    worldNormal += normals[vi];
            }
            if (centroidCount > 0)
                worldCentroid /= centroidCount;
            worldNormal = worldNormal.sqrMagnitude > 1e-8f ? worldNormal.normalized : Vector3.up;

            int descriptorHash = shell.hasDescriptor ? shell.descriptor.stableHash : 0;
            float uvArea = shell.hasDescriptor ? shell.descriptor.uv0Area : 0f;
            float boundaryLength = shell.hasDescriptor ? shell.descriptor.boundaryLength : 0f;
            bool mirrored = shell.hasDescriptor ? shell.descriptor.uv0Area < 0f : false;
            int groupId = ComputeGroupId(descriptorHash, shell.boundsMin, shell.boundsMax);

            return new ShellStateSnapshot
            {
                shellId = shell.shellId,
                signature = ComputeShellSignature(shell.boundsMin, shell.boundsMax),
                uvCentroid = (shell.boundsMin + shell.boundsMax) * 0.5f,
                uvSize = uvSize,
                faceCount = shell.faceIndices != null ? shell.faceIndices.Count : 0,
                descriptorHash = descriptorHash,
                uvArea = uvArea,
                boundaryLength = boundaryLength,
                worldCentroid = worldCentroid,
                worldNormal = worldNormal,
                groupId = groupId,
                mirrored = mirrored
            };
        }

        static ulong ComputeShellSignature(Vector2 boundsMin, Vector2 boundsMax)
        {
            const float quantizeScale = 1000f;
            ulong hash = 1469598103934665603UL; // FNV-1a 64
            HashU32(ref hash, QuantizeToU32(boundsMin.x, quantizeScale));
            HashU32(ref hash, QuantizeToU32(boundsMin.y, quantizeScale));
            HashU32(ref hash, QuantizeToU32(boundsMax.x, quantizeScale));
            HashU32(ref hash, QuantizeToU32(boundsMax.y, quantizeScale));
            return hash;
        }

        static uint QuantizeToU32(float value, float scale)
        {
            int q = Mathf.RoundToInt(value * scale);
            unchecked
            {
                return (uint)q;
            }
        }

        static void HashU32(ref ulong hash, uint value)
        {
            hash ^= value;
            hash *= 1099511628211UL;
        }

        static int ComputeGroupId(int descriptorHash, Vector2 boundsMin, Vector2 boundsMax)
        {
            unchecked
            {
                uint h = 2166136261u;
                h = (h ^ (uint)descriptorHash) * 16777619u;
                h = (h ^ QuantizeToU32(boundsMin.x, 100f)) * 16777619u;
                h = (h ^ QuantizeToU32(boundsMin.y, 100f)) * 16777619u;
                h = (h ^ QuantizeToU32(boundsMax.x, 100f)) * 16777619u;
                h = (h ^ QuantizeToU32(boundsMax.y, 100f)) * 16777619u;
                return (int)h;
            }
        }

        static float DescriptorDistance(SplitParams source, ShellStateSnapshot target)
        {
            float centroidDist = Vector2.Distance(source.sourceUvCentroid, target.uvCentroid);
            float sizeDist = Vector2.Distance(source.sourceUvSize, target.uvSize);
            float faceNorm = Mathf.Max(1f, source.sourceFaceCount);
            float faceDist = Mathf.Abs(source.sourceFaceCount - target.faceCount) / faceNorm;
            float areaNorm = Mathf.Max(1e-6f, Mathf.Abs(source.sourceUvArea));
            float uvAreaDist = Mathf.Abs(source.sourceUvArea - target.uvArea) / areaNorm;
            float worldCentroidDist = Vector3.Distance(source.sourceWorldCentroid, target.worldCentroid);
            float normalDist = 1f - Mathf.Clamp01((Vector3.Dot(source.sourceWorldNormal, target.worldNormal) + 1f) * 0.5f);
            float mirrorPenalty = source.sourceMirrored == target.mirrored ? 0f : 0.5f;
            return centroidDist + sizeDist * 0.5f + faceDist * 0.1f +
                   uvAreaDist * 0.15f + worldCentroidDist * 0.1f + normalDist * 0.2f + mirrorPenalty;
        }
    }
}
