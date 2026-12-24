// SymmetrySplitShells.cs — Split UV0 shells with symmetry overlap
// Detects mirrored geometry sharing the same UV0 space, duplicates boundary
// vertices to break topological connection so xatlas repacks them as separate charts.
// Place in Assets/Editor/

using System.Collections.Generic;
using System.Threading;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab
{
    public static class SymmetrySplitShells
    {
        const float UV_NEAR = 0.01f;   // UV0 centroid distance threshold (legacy)
        const float POS_FAR = 0.5f;    // 3D centroid distance threshold (legacy)
        const float GRID_CELL = 0.01f; // spatial hash cell for UV0 centroids (legacy)
        const int MIN_FACES = 20;      // avoid splitting tiny shells from noisy matches

        // The pairs of faces looked at for one shell. A shell spread over UV0 has fewer; one that sits
        // in one spot, a colour of a palette, has the square of its faces, and is judged by a sample.
        const long MAX_FACE_PAIRS = 4000000;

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
            [System.Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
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
            var cut = SymmetrySplitMesh.Read(mesh);
            if (cut == null) return 0;

            int totalSplit = Split(cut, shells, separationThreshold, CancellationToken.None);
            cut.Write(mesh);
            return totalSplit;
        }

        /// <summary>The same over what was read of a mesh, for a worker.</summary>
        internal static int Split(SymmetrySplitMesh mesh, List<UvShell> shells, float separationThreshold, CancellationToken token)
        {
            int totalSplit = SplitInHalves(mesh, shells, null, separationThreshold, token);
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
            var cut = SymmetrySplitMesh.Read(mesh);
            if (cut == null) return 0;
            int totalSplit = Split(cut, shells, outParams, separationThreshold, CancellationToken.None);
            cut.Write(mesh);
            return totalSplit;
        }

        /// <summary>
        /// The split over what was read of a mesh: it touches no Unity object, so it may run on a
        /// worker, and what it cut is in the mesh once <paramref name="mesh"/> is written back.
        /// </summary>
        internal static int Split(SymmetrySplitMesh mesh, List<UvShell> shells, List<SplitParams> outParams,
            float separationThreshold, CancellationToken token)
        {
            // Detect N-fold rotational symmetry per shell
            int totalSplit = 0;
            int nFoldParamsCount = 0;
            int binaryParamsCount = 0;
            int shellCountBefore = shells.Count;
            var sourceDescriptors = new ShellStateSnapshot[shellCountBefore];
            for (int i = 0; i < shellCountBefore; i++)
                sourceDescriptors[i] = BuildShellSnapshot(shells[i], mesh.Vertices, mesh.Normals);

            // Stage 1: Detect + Apply N-fold splits; stage 2 takes the shells it leaves whole.
            var binaryCandidateShells = new HashSet<int>();
            UvtLog.Verbose($"[SymSplit] Stage 1/2: Detect+Apply N-fold (shells={shellCountBefore})");
            for (int si = 0; si < shellCountBefore; si++)
            {
                token.ThrowIfCancellationRequested();
                if (!SplitNFold(mesh, shells, si, sourceDescriptors[si], out var param))
                {
                    binaryCandidateShells.Add(si);
                    continue;
                }
                outParams.Add(param);
                nFoldParamsCount++;
                totalSplit++;
            }

            // Stage 2: Detect + Apply binary splits on shells not processed by N-fold stage.
            if (binaryCandidateShells.Count > 0)
            {
                UvtLog.Verbose($"[SymSplit] Stage 2/2: Detect+Apply binary on remaining shells (remaining={binaryCandidateShells.Count})");
                foreach (var sp in DetectBinarySplits(mesh, shells, binaryCandidateShells, token))
                {
                    int splitCount = ApplyBinarySplit(mesh, shells, sp.shellIndex, sp.axis, sp.splitThreshold, separationThreshold);
                    if (splitCount <= 0) continue;
                    totalSplit += splitCount;
                    var param = ParamsOf(sourceDescriptors[sp.shellIndex], 2, sp.axis);
                    param.splitThreshold = sp.splitThreshold;
                    outParams.Add(param);
                    binaryParamsCount++;
                }
            }

            UvtLog.Info(UvtLog.Category.SymSplit, $"Split params: total={outParams.Count}, N-fold={nFoldParamsCount}, binary={binaryParamsCount}; applied splits total={totalSplit}");
            LastTotalSplitCount += totalSplit;
            return totalSplit;
        }

        // Cuts a shell into its rotational copies when it has any; false when it stays whole.
        static bool SplitNFold(SymmetrySplitMesh mesh, List<UvShell> shells, int si, ShellStateSnapshot source, out SplitParams param)
        {
            param = default;
            var shell = shells[si];
            if (shell.faceIndices.Count < 4) return false;

            int N = DetectFoldCount(shell, mesh, out int rotAxis, out Vector3 center, out float voteRatio);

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
            if (N < 3) return false;
            float coverageRatio = UvCoverageRatio(shell, mesh.Uv0, mesh.Triangles);
            bool coverageStacked = coverageRatio >= 1.5f;
            bool votesStrong = voteRatio >= 0.30f;
            UvtLog.Verbose($"[SymSplit] Shell {si}: N-fold candidate N={N} " +
                $"voteRatio={voteRatio:P0} coverage={coverageRatio:F2} " +
                $"(stacked={coverageStacked}, strongVotes={votesStrong})");
            if (!(coverageStacked && votesStrong))
            {
                UvtLog.Verbose($"[SymSplit] Shell {si}: gating out N-fold cut " +
                    $"— need both coverage>=1.5 AND voteRatio>=0.30");
                return false;
            }

            if (ApplyNFoldSplit(mesh, shells, si, N, rotAxis, center) <= 0) return false;
            param = ParamsOf(source, N, rotAxis);
            param.center = center;
            UvtLog.Info($"[SymSplit] Shell {si}: N-fold rotational N={N} axis={AxisName(rotAxis)} center=({center.x:F2},{center.y:F2},{center.z:F2})");
            return true;
        }

        // The split of a shell as it is given to the other LODs: which shell it was, by its look before the cut.
        static SplitParams ParamsOf(ShellStateSnapshot source, int foldCount, int axis) => new SplitParams
        {
            foldCount = foldCount,
            axis = axis,
            sourceShellId = source.shellId,
            sourceShellSignature = source.signature,
            sourceUvCentroid = source.uvCentroid,
            sourceUvSize = source.uvSize,
            sourceFaceCount = source.faceCount,
            sourceDescriptorHash = source.descriptorHash,
            sourceUvArea = source.uvArea,
            sourceWorldCentroid = source.worldCentroid,
            sourceWorldNormal = source.worldNormal,
            sourceGroupId = source.groupId,
            sourceMirrored = source.mirrored
        };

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
            var cut = SymmetrySplitMesh.Read(mesh);
            if (cut == null) return 0;
            int totalSplit = ApplyPrescribed(cut, shells, prescribed, new HashSet<int>(), CancellationToken.None);
            cut.Write(mesh);
            LastTotalSplitCount += totalSplit;
            return totalSplit;
        }

        /// <summary>
        /// The same, and every shell no parameter cut is then looked at on its own for halves on one
        /// place, as <see cref="Split(Mesh, List{UvShell}, float)"/> does. A LOD's shell whose UV0
        /// drifted from the source's fits no parameter, whatever the shells beside it fit.
        /// </summary>
        internal static int SplitWithParams(Mesh mesh, List<UvShell> shells, List<SplitParams> prescribed, float separationThreshold)
        {
            var cut = SymmetrySplitMesh.Read(mesh);
            if (cut == null) return 0;
            int totalSplit = SplitWithParams(cut, shells, prescribed, separationThreshold, CancellationToken.None);
            cut.Write(mesh);
            return totalSplit;
        }

        /// <summary>The same over what was read of a mesh, for a worker.</summary>
        internal static int SplitWithParams(SymmetrySplitMesh mesh, List<UvShell> shells, List<SplitParams> prescribed,
            float separationThreshold, CancellationToken token)
        {
            var left = new HashSet<int>();
            for (int si = 0; si < shells.Count; si++) left.Add(si);
            var cut = new HashSet<int>();
            int coordinated = ApplyPrescribed(mesh, shells, prescribed, cut, token);
            left.ExceptWith(cut);
            int independent = SplitInHalves(mesh, shells, left, separationThreshold, token);
            if (independent > 0)
                UvtLog.Info(UvtLog.Category.SymSplit, $"SplitWithParams: {independent} shell(s) that no parameter cut were cut as they were found");
            LastTotalSplitCount += coordinated + independent;
            return coordinated + independent;
        }

        // Adds the shells it cut to cutShells.
        static int ApplyPrescribed(SymmetrySplitMesh mesh, List<UvShell> shells, List<SplitParams> prescribed, HashSet<int> cutShells,
            CancellationToken token)
        {
            int totalSplit = 0;
            int shellCountBefore = shells.Count;
            // A shell that took a parameter is not looked at again, and a cut changes nothing of the
            // others: what a shell looks like and whether its UV0 lies over itself is asked once.
            var usedShells = new HashSet<int>();
            var snapshots = new ShellStateSnapshot?[shellCountBefore];
            var uv0Overlap = new bool?[shellCountBefore];

            foreach (var p in prescribed)
            {
                token.ThrowIfCancellationRequested();
                if (p.foldCount < 2) continue;

                // 1) Exact signature match first. 2) Fallback: nearest descriptor distance.
                int bestShell = NearestShell(p, exact: true, out float bestDistance);
                bool usedFallback = bestShell < 0;
                if (usedFallback) bestShell = NearestShell(p, exact: false, out bestDistance);
                if (bestShell < 0)
                {
                    UvtLog.Verbose(UvtLog.Category.SymSplit, $"SplitWithParams: no matching target shell for sourceShellId={p.sourceShellId}, N={p.foldCount}");
                    continue;
                }
                if (usedFallback)
                {
                    LastFallbackCount++;
                    string fallbackTag = p.foldCount == 2 ? "PrescribedBinary " : "";
                    UvtLog.Warn(UvtLog.Category.SymSplit, $"{fallbackTag}SplitWithParams: fallback descriptor match for sourceShellId={p.sourceShellId}, " +
                        $"groupId={p.sourceGroupId}, signature={p.sourceShellSignature}, targetShell={bestShell}, distance={bestDistance:F4}");
                }
                usedShells.Add(bestShell);

                if (p.foldCount >= 3)
                {
                    int splitCount = ApplyNFoldSplit(mesh, shells, bestShell, p.foldCount, p.axis, p.center);
                    if (splitCount > 0)
                    {
                        totalSplit += splitCount;
                        cutShells.Add(bestShell);
                        UvtLog.Info($"[SymSplit] SplitWithParams: shell {bestShell} → {p.foldCount} sectors (prescribed{(usedFallback ? ", fallback" : string.Empty)})");
                    }
                }
                else
                {
                    int splitCount = ApplyBinarySplit(mesh, shells, bestShell, p.axis, p.splitThreshold);
                    if (splitCount > 0)
                    {
                        totalSplit += splitCount;
                        cutShells.Add(bestShell);
                        UvtLog.Info($"[SymSplit][PrescribedBinary] SplitWithParams: shell {bestShell} axis={AxisName(p.axis)} threshold={p.splitThreshold:F4} (prescribed{(usedFallback ? ", fallback" : string.Empty)})");
                    }
                    else
                    {
                        UvtLog.Verbose(UvtLog.Category.SymSplit, $"PrescribedBinary SplitWithParams: shell {bestShell} was not split (axis={AxisName(p.axis)}, threshold={p.splitThreshold:F4})");
                    }
                }
            }
            return totalSplit;

            int NearestShell(SplitParams p, bool exact, out float bestDistance)
            {
                int bestShell = -1;
                bestDistance = float.MaxValue;
                for (int si = 0; si < shellCountBefore; si++)
                {
                    if (usedShells.Contains(si)) continue;
                    if (p.foldCount >= 3 && !(uv0Overlap[si] ??= HasUv0Overlap(shells[si], mesh.Uv0, mesh.Triangles))) continue;

                    var descriptor = snapshots[si] ??= BuildShellSnapshot(shells[si], mesh.Vertices, mesh.Normals);
                    if (exact && !IsSameShell(p, descriptor)) continue;
                    if (p.sourceGroupId != 0 && descriptor.groupId != p.sourceGroupId) continue;
                    float distance = DescriptorDistance(p, descriptor);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        bestShell = si;
                    }
                }
                return bestShell;
            }
        }

        static bool IsSameShell(SplitParams source, ShellStateSnapshot target)
            => source.sourceDescriptorHash != 0 && target.descriptorHash != 0
                ? target.descriptorHash == source.sourceDescriptorHash
                : target.signature == source.sourceShellSignature;

        static int ApplyBinarySplit(SymmetrySplitMesh mesh, List<UvShell> shells, int shellIndex, int axis, float threshold)
        {
            return ApplyBinarySplit(mesh, shells, shellIndex, axis, threshold, -1f);
        }

        static int ApplyBinarySplit(SymmetrySplitMesh mesh, List<UvShell> shells, int shellIndex, int axis, float threshold, float separationThreshold)
        {
            if (shells == null || shellIndex < 0 || shellIndex >= shells.Count) return 0;
            if (axis < 0 || axis > 2) return 0;

            var tris = mesh.Triangles;
            var verts = mesh.Vertices;
            var shell = shells[shellIndex];
            if (shell.faceIndices == null || shell.faceIndices.Count < 2) return 0;

            var groupA = new List<int>();
            var groupB = new List<int>();
            var folded = FoldedQuads(mesh, shell.faceIndices);
            foreach (int f in shell.faceIndices)
            {
                if (f < 0 || f * 3 + 2 >= tris.Length) continue;
                float val = SideCentre(mesh, f, folded)[axis];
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

                foreach (int f in groupA) centerA += mesh.FaceCentres[f];
                foreach (int f in groupB) centerB += mesh.FaceCentres[f];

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

            var boundary = mesh.VerticesOf(groupA);
            boundary.IntersectWith(mesh.VerticesOf(groupB));
            if (boundary.Count == 0)
            {
                UvtLog.Verbose($"[SymSplit] Shell {shellIndex}: no boundary vertices (already separate)");
                return 0;
            }

            int origVertCount = mesh.VertexCount;
            var copies = new Dictionary<int, int>(boundary.Count);
            foreach (int vertex in boundary)
                copies[vertex] = mesh.AddCopy(vertex);
            mesh.UseCopies(groupB, copies);

            mesh.SetFaces(shell, groupA);
            var newShell = new UvShell { shellId = shells.Count };
            mesh.SetFaces(newShell, groupB);
            shells.Add(newShell);

            UvtLog.Info($"[SymSplit] Shell {shellIndex}: binary split axis={AxisName(axis)} threshold={threshold:F4}, A={groupA.Count}, B={groupB.Count}, boundary={boundary.Count}, verts {origVertCount}→{mesh.VertexCount}");
            return 1;
        }

        // The least each half of a quad folded over itself in UV0 takes there, against half a quad at the shell's texel
        // density. Quads across the plane of a mirrored shell are lines in UV0: rounding turns their halves either way.
        const double FoldedShare = .1;

        // The faces of a shell whose quad is folded over itself in UV0: parting its halves is what a split is for. Null for
        // a mesh without quads.
        static HashSet<int> FoldedQuads(SymmetrySplitMesh mesh, List<int> faces)
        {
            var halves = mesh.OtherHalves;
            if (halves == null) return null;
            var tris = mesh.Triangles;
            var uv = mesh.Uv0;
            var verts = mesh.Vertices;
            double Uv(int f) => MeshGeometry.DoubledUvArea(uv[tris[f * 3]], uv[tris[f * 3 + 1]], uv[tris[f * 3 + 2]]);
            double Area(int f) => Vector3.Cross(verts[tris[f * 3 + 1]] - verts[tris[f * 3]], verts[tris[f * 3 + 2]] - verts[tris[f * 3]]).magnitude;
            var own = faces.Where(f => f >= 0 && f < halves.Length).ToList();
            double area = own.Sum(Area);
            double least = area > 0 ? FoldedShare * .5 * own.Sum(f => System.Math.Abs(Uv(f))) / area : 0;
            var folded = new HashSet<int>();
            foreach (int f in own)
            {
                int half = halves[f];
                if (half <= f) continue;
                double first = Uv(f), second = Uv(half);
                if (first * second >= 0 || System.Math.Min(System.Math.Abs(first), System.Math.Abs(second)) <= least * (Area(f) + Area(half))) continue;
                folded.Add(f);
                folded.Add(half);
            }
            return folded;
        }

        // The point a split takes a face by. Both halves of a quad that is not folded go by the quad's centre, so that no
        // split runs along its diagonal.
        static Vector3 SideCentre(SymmetrySplitMesh mesh, int face, HashSet<int> folded)
        {
            int half = folded == null || folded.Contains(face) ? -1 : mesh.OtherHalves[face];
            return half < 0 ? mesh.FaceCentres[face] : (mesh.FaceCentres[face] + mesh.FaceCentres[half]) * .5f;
        }

        // Finds the shells whose halves lie on one place, among candidateShells or in all when it is
        // null, and cuts each in two.
        static int SplitInHalves(SymmetrySplitMesh mesh, List<UvShell> shells, HashSet<int> candidateShells,
            float separationThreshold, CancellationToken token)
        {
            int totalSplit = 0;
            foreach (var sp in DetectBinarySplits(mesh, shells, candidateShells, token))
                totalSplit += ApplyBinarySplit(mesh, shells, sp.shellIndex, sp.axis, sp.splitThreshold, separationThreshold);
            return totalSplit;
        }

        // The shells to look at: candidateShells, or every one when it is null.
        static List<SplitInfo> DetectBinarySplits(SymmetrySplitMesh mesh, List<UvShell> shells, HashSet<int> candidateShells, CancellationToken token)
        {
            var splits = new List<SplitInfo>();
            var uv0C = mesh.FaceUvCentres;
            var posC = mesh.FaceCentres;
            var uvGeometry = new RemeshNative.Geometry { uv = mesh.Uv0, indices = mesh.Triangles };
            var overlapTest = new UvAtlasDiagnostics.IntersectionTest();
            long looked = 0;

            for (int si = 0; si < shells.Count; si++)
            {
                if (candidateShells != null && !candidateShells.Contains(si))
                    continue;

                var shell = shells[si];
                var faces = shell.faceIndices;
                if (faces.Count < MIN_FACES) continue;
                var thresholds = GetThresholds(mesh.Mode, mesh.Diagonal, shell, si, "DetectBinarySplits");

                var grid = new Dictionary<Vector2Int, List<int>>(GridKeyComparer.Cell2);
                var placed = new List<int>(faces.Count);
                foreach (int f in faces)
                {
                    // A face with no area in UV0 lies on nothing, whatever stands at its place.
                    if (UvAtlasDiagnostics.IntersectionTest.Degenerate(uvGeometry, f)) continue;
                    placed.Add(f);
                    var key = UvCell(uv0C[f], thresholds);
                    if (!grid.TryGetValue(key, out var bucket))
                    {
                        bucket = new List<int>();
                        grid[key] = bucket;
                    }
                    bucket.Add(f);
                }
                // One face in so many is asked for the faces on it; every one while the pairs are few.
                int step = SampleStep(placed, uv0C, grid, thresholds);

                int[] axisVotes = new int[3];
                float[] axisMidpointSum = new float[3];
                bool found = false;

                for (int n = 0; n < placed.Count; n += step)
                {
                    int f = placed[n];
                    var cell = UvCell(uv0C[f], thresholds);

                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        if (!grid.TryGetValue(cell + new Vector2Int(dx, dy), out var bucket)) continue;

                        foreach (int g in bucket)
                        {
                            if ((++looked & 4095) == 0) token.ThrowIfCancellationRequested();
                            // With every face asked, a pair is met from both; in a sample it may be met from one alone.
                            if (step == 1 ? g <= f : g == f) continue;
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
                    $"(threshold={threshold:F3}, {axisVotes[0]}x/{axisVotes[1]}y/{axisVotes[2]}z votes, {faces.Count} faces" +
                    (step > 1 ? $", one in {step} asked)" : ")"));
            }

            return splits;
        }

        static int SampleStep(List<int> faces, Vector2[] uv0C, Dictionary<Vector2Int, List<int>> grid, ThresholdSet thresholds)
        {
            if ((long)faces.Count * faces.Count <= MAX_FACE_PAIRS) return 1;
            long pairs = 0;
            foreach (int f in faces)
            {
                var cell = UvCell(uv0C[f], thresholds);
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                        if (grid.TryGetValue(cell + new Vector2Int(dx, dy), out var bucket)) pairs += bucket.Count;
            }
            // Each pair was counted from both of its faces.
            return pairs / 2 <= MAX_FACE_PAIRS ? 1 : (int)(pairs / MAX_FACE_PAIRS);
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
        static int DetectFoldCount(UvShell shell, SymmetrySplitMesh mesh, out int rotAxis, out Vector3 center,
            out float voteRatio)
        {
            int n = DetectFoldCountCore(shell, mesh,
                out rotAxis, out center, out int bestVotes, out int sampleCount);
            voteRatio = sampleCount > 0 ? (float)bestVotes / sampleCount : 0f;
            return n;
        }

        static int DetectFoldCountCore(UvShell shell, SymmetrySplitMesh mesh, out int rotAxis, out Vector3 center,
            out int bestVotes, out int sampleCount)
        {
            var uv0C = mesh.FaceUvCentres;
            var posC = mesh.FaceCentres;
            rotAxis = 1; // default Y
            center = Vector3.zero;
            bestVotes = 0;
            sampleCount = 0;

            var faces = shell.faceIndices;
            if (faces.Count < 6) return 1;
            // Without the model's size: with Island size the least distance apart will do, as a copy has to
            // lie on the face besides. Held to 3 % of a large model its small turned parts would stay folded.
            var thresholds = GetThresholds(mesh.Mode, 0f, shell, shell.shellId, "DetectFoldCount");

            var uvGeometry = new RemeshNative.Geometry { uv = mesh.Uv0, indices = mesh.Triangles };
            var overlapTest = new UvAtlasDiagnostics.IntersectionTest();

            // Build UV0 centroid spatial hash for this shell
            var grid = new Dictionary<Vector2Int, List<int>>(GridKeyComparer.Cell2);
            foreach (int f in faces)
            {
                if (UvAtlasDiagnostics.IntersectionTest.Degenerate(uvGeometry, f)) continue;
                var key = UvCell(uv0C[f], thresholds);
                if (!grid.TryGetValue(key, out var bucket))
                {
                    bucket = new List<int>();
                    grid[key] = bucket;
                }
                bucket.Add(f);
            }

            // For a sample of faces, count how many "copies" each has
            // (faces on the same place in UV0 but at a different 3D position)
            var copyCounts = new Dictionary<int, int>(); // N → vote count
            int[] axisMinVotes = new int[3]; // votes for rotation axis (axis of MINIMUM separation)

            const int maxSample = 50;
            var over = new List<int>(); // the faces of the shell's other places that lie on the sampled one

            foreach (int f in faces)
            {
                if (sampleCount >= maxSample) break;
                if (UvAtlasDiagnostics.IntersectionTest.Degenerate(uvGeometry, f)) continue;

                var cell = UvCell(uv0C[f], thresholds);

                over.Clear();
                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (!grid.TryGetValue(cell + new Vector2Int(dx, dy), out var bucket)) continue;
                    foreach (int g in bucket)
                    {
                        if (g == f) continue;
                        if (Vector2.Distance(uv0C[f], uv0C[g]) >= thresholds.uvNear) continue;
                        if (Vector3.Distance(posC[f], posC[g]) <= thresholds.posFar) continue;
                        // In a dense shell the neighbours of a copy stand as close in UV0 as the copy
                        // itself, and so do the face's own neighbours on a large model.
                        if (!overlapTest.Overlaps(uvGeometry, f, g)) continue;
                        over.Add(g);

                        // Vote on rotation axis: axis of MINIMUM separation
                        Vector3 sep = posC[f] - posC[g];
                        float sx = Mathf.Abs(sep.x), sy = Mathf.Abs(sep.y), sz = Mathf.Abs(sep.z);
                        if (sx <= sy && sx <= sz) axisMinVotes[0]++;
                        else if (sy <= sz) axisMinVotes[1]++;
                        else axisMinVotes[2]++;
                    }
                }

                if (over.Count > 0)
                {
                    int N = CopiesAmong(over, uvGeometry, overlapTest) + 1;
                    if (!copyCounts.ContainsKey(N)) copyCounts[N] = 0;
                    copyCounts[N]++;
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

        // The copies of the shell that the faces lying on one face belong to: a copy whose quads are cut by
        // the other diagonal lies on it with two triangles, which go on into each other over their edge.
        static int CopiesAmong(List<int> over, RemeshNative.Geometry uvGeometry,
            UvAtlasDiagnostics.IntersectionTest overlapTest)
        {
            int copies = over.Count;
            if (copies < 2) return copies;
            var pieces = new DisjointSet(over.Count);
            var edges = new Dictionary<long, int>(over.Count * 3, PackedKeyComparer.Instance);
            for (int corner = 0; corner < over.Count * 3; corner++)
            {
                int i = corner / 3, e = corner % 3;
                int a = uvGeometry.indices[over[i] * 3 + e], b = uvGeometry.indices[over[i] * 3 + (e + 1) % 3];
                long key = (long)Mathf.Min(a, b) << 32 | (uint)Mathf.Max(a, b);
                // Over a fold line the two faces at an edge lie on each other: two copies.
                if (edges.TryGetValue(key, out int other) && !overlapTest.Overlaps(uvGeometry, over[i], over[other])
                    && pieces.Union(i, other)) copies--;
                edges[key] = i;
            }
            return copies;
        }

        // ═══════════════════════════════════════════════════════════════
        //  N-fold angular sector split
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// Split a shell into N angular sectors around the given rotation axis.
        /// Modifies mesh in-place, updates shell list. Returns 1 on success, 0 on failure.
        /// </summary>
        static int ApplyNFoldSplit(SymmetrySplitMesh mesh, List<UvShell> shells, int shellIndex,
            int N, int rotAxis, Vector3 center)
        {
            var faces = shells[shellIndex].faceIndices;

            // Assign faces to angular sectors
            var sectors = new List<int>[N];
            for (int k = 0; k < N; k++) sectors[k] = new List<int>();

            float sectorAngle = 2f * Mathf.PI / N;
            var folded = FoldedQuads(mesh, faces);

            foreach (int f in faces)
            {
                float angle = ComputeAngle(SideCentre(mesh, f, folded), center, rotAxis);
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

            // For each vertex, find which sectors use it. If used by multiple
            // sectors, keep original index for the lowest-numbered sector and
            // create new indices for higher-numbered sectors.
            int origVertCount = mesh.VertexCount;
            var sectorRemaps = new Dictionary<int, int>[N];
            for (int k = 0; k < N; k++) sectorRemaps[k] = new Dictionary<int, int>();

            var vertexSectorSet = new Dictionary<int, List<int>>();
            for (int k = 0; k < N; k++)
                foreach (int vi in mesh.VerticesOf(sectors[k]))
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
                    sectorRemaps[sects[i]][vi] = mesh.AddCopy(vi);
            }

            if (mesh.VertexCount == origVertCount)
            {
                UvtLog.Verbose($"[SymSplit] NFold: no boundary vertices to duplicate");
                return 0;
            }

            for (int k = 0; k < N; k++)
                mesh.UseCopies(sectors[k], sectorRemaps[k]);

            // Sector 0 replaces the original shell, sectors 1..N-1 are new
            mesh.SetFaces(shells[shellIndex], sectors[0]);
            for (int k = 1; k < N; k++)
            {
                var sector = new UvShell { shellId = shells.Count };
                mesh.SetFaces(sector, sectors[k]);
                shells.Add(sector);
            }

            UvtLog.Info($"[SymSplit] NFold: shell {shellIndex} → {N} sectors, " +
                $"{mesh.VertexCount - origVertCount} boundary verts duplicated ({origVertCount} → {mesh.VertexCount})");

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
                vertex => uv0[vertex]), CancellationToken.None, comparisonBudget: 200000);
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

        static ThresholdSet GetThresholds(ThresholdMode mode, float meshDiag, UvShell shell, int shellIndex, string stageTag)
        {
            if (mode != ThresholdMode.Adaptive)
                return new ThresholdSet { uvNear = UV_NEAR, posFar = POS_FAR, gridCell = GRID_CELL };

            if (!s_adaptiveModeLogged)
            {
                UvtLog.Info("[SymSplit][AdaptiveThresholds] Adaptive threshold mode enabled.");
                s_adaptiveModeLogged = true;
            }

            Vector2 uvSize = shell.boundsMax - shell.boundsMin;
            float uvDiag = uvSize.magnitude;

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

        static Vector2Int UvCell(Vector2 uv, ThresholdSet thresholds) => Vector2Int.FloorToInt(uv / thresholds.gridCell);

        static string AxisName(int axis)
        {
            return axis == 0 ? "X" : axis == 1 ? "Y" : "Z";
        }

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
