// GroupedShellTransfer.cs — UV2 transfer via shell-level matching
//
// Algorithm: "Shell-First Matching with Interpolation Primary"
// Phase 1: Extract UV0 shells from source and target
// Phase 1b: Precompute per-source-shell similarity transform (UV0→UV2)
// Phase 2a: Match each target shell → best source shell by 3D centroid
// Phase 2b: Deduplicate — resolve same-source conflicts (one-to-one matching)
// Phase 3: Per-vertex UV0 interpolation (primary, bounded by source UV2).
//          Similarity transform is fallback only when interpolation has
//          strictly more inverted/zero-area triangles.
//
// Interpolation stays within the convex hull of source UV2 triangles,
// preventing extrapolation artifacts. Transform can extrapolate when
// target UV0 differs from source UV0 (always the case on LOD meshes).

using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public static class GroupedShellTransfer
    {
        const string kMethodPartitionXform = "partition-xform";
        const string kMethodFullXform = "full-xform";

        // Keep overlap detection bounded: FindOverlapGroups compares every shell pair.
        // Typical production meshes stay well below this limit; pathological meshes
        // fall back to the original fixed retry count instead of stalling the Editor.
        const int kMaxShellsForOverlapScan = 512;

        // ─── Similarity Transform (4 params: a, b, tx, ty) ───
        public struct SimilarityTransform
        {
            public float a, b, tx, ty;
            public bool mirrored;
            public float residual; // RMS fit error

            public Vector2 Apply(Vector2 uv0)
            {
                if (mirrored)
                    return new Vector2( a * uv0.x + b * uv0.y + tx,
                                        b * uv0.x - a * uv0.y + ty);
                else
                    return new Vector2( a * uv0.x - b * uv0.y + tx,
                                        b * uv0.x + a * uv0.y + ty);
            }

            public bool valid; // false if degenerate (zero-area shell)
        }

        // ─── Shell info for cross-LOD analysis (UI stats) ───
        public class SourceShellInfo
        {
            public int shellId;
            public Vector2 uv0BoundsMin, uv0BoundsMax;
            public Vector2 uv0Centroid;
            public Vector3 worldCentroid;
            public float signedAreaUv0;
            public int vertexCount;
            public int[] vertexIndices;
            public Vector3[] worldPositions;
            public Vector3[] normals;
            public Vector2[] shellUv0;
            public Vector2[] shellUv2;
            public List<int> faceIndices;
        }

        /// <summary>
        /// Per-shell quality classification assigned after transfer.
        /// </summary>
        public enum ShellStatus
        {
            /// <summary>Transfer clean — 0 issues.</summary>
            Accepted = 0,
            /// <summary>Minor issues (&le;30% faces) — usable but imperfect.</summary>
            Degraded = 1,
            /// <summary>Severe issues (&gt;30% faces) — written but likely broken.</summary>
            Poor = 2,
            /// <summary>Rejected (&gt;50% face issues for merged) — UV2 not written.</summary>
            Rejected = 3,
            /// <summary>No source shell matched.</summary>
            Unmatched = 4
        }

        [System.Serializable]
        public class TransferResult
        {
            internal TransferMatchTrace matchTrace;
            public Vector2[] uv2;
            public int shellsMatched;
            public int shellsUnmatched;
            public int shellsTransform;    // shells that used similarity transform
            public int shellsInterpolation; // shells that fell back to interpolation
            public int shellsUv0Aligned; // clean source charts with displaced authored target UV0
            public int shellsGeometryFallback; // clean charts whose UV0 cannot support interpolation
            public int shellsMerged;       // merged shells (multi-source)
            public int consistencyCorrected; // verts where 3D check overrode UV0 in merged shells
            public int verticesTransferred;
            public int verticesTotal;

            // ─── Diagnostics ───
            public int[] vertexToSourceShell;
            public int[] targetShellToSourceShell;
            public int[] targetShellMethod;  // 0=interp, 1=xform, 2=merged
            public int[] faceToTargetShell;  // face index → target UV0 shell index
            public Vector3[] targetShellCentroids;
            public float[] targetShellMatchDistSqr;
            public int dedupConflicts;       // shells reassigned by dedup
            public int fragmentsMerged;      // target shell fragments merged pre-matching
            public ShellStatus[] targetShellStatus; // per-shell quality classification
            public int[] targetShellIssues;  // per-shell issue count (inverted/degenerate faces)
            public int shellsRejected;       // shells where UV2 was not written (too many issues)
            /// <summary>Other shells with 3D area whose UV2 collapsed to a point: like a
            /// rejected shell, every face reads one lightmap texel.</summary>
            public int shellsCollapsedToPoint;
            public int shellsOverlapFixed;   // force3D shells whose UV2 bounds overlap a shell that is not force3D (force3D pairs are not counted); left in place, not relocated

            // ─── Visual-defect counters (added for sweep visibility) ───
            // Captures failure modes that the existing solid-pipeline metrics
            // (shellsRejected, overlapShellPairs, coverage) miss but the user
            // sees on the rendered atlas. See TRANSFER_BENCHMARK.md.
            /// <summary>Pairs of target shells whose quantised UV2 fingerprint hash matches.
            /// Non-zero = two distinct 3D instances bake onto the same atlas region
            /// (lightmap data shared between unrelated geometry).</summary>
            public int uv2DuplicatePairs;
            /// <summary>Target shells whose Phase 3 composite UV2 spilled out of the matched
            /// source UV2 region (compArea &gt; 2× srcArea) and were forced back to a
            /// single-source fallback. Signals a Phase 2 matching miss.</summary>
            public int compositeBrokenCount;
            /// <summary>Target shells whose chosen source is &gt;10% of mesh diagonal away
            /// in 3D — almost always a wrong-source assignment by Phase 2.</summary>
            public int severeMismatchCount;

            // ─── Topology enforcement snapshot (per-target, captured by Transfer) ───
            // Copied from LastTopology* immediately after EnforceShellTopologyOnUv2
            // so multi-mesh runs don't all read the final target's global values.
            public int  topologyIterations;
            public int  topologyFixed;
            public bool topologyCapHit;

            // ─── Cross-LOD overlap hints ───
            // Populated for merged shells to propagate source selection to subsequent LODs.
            public List<OverlapSourceHint> overlapHints;

            // ─── Cross-LOD match hints (for ALL matched targets) ───
            // Records (3D centroid, UV0 centroid) → source shell mapping for every
            // successfully matched target. Passed to the next LOD so heavily-
            // simplified target shells (whose 3D matching becomes ambiguous) can
            // inherit the correct source from their LOD1 counterpart.
            public List<CrossLodMatchHint> matchHints;
        }

        /// <summary>
        /// Records which source shell was chosen for a merged target at a given 3D position.
        /// Used to propagate consistent source selection across LOD levels.
        /// </summary>
        [System.Serializable]
        public struct OverlapSourceHint
        {
            public Vector3 centroid3D;
            public int sourceShellIndex;
        }

        /// <summary>
        /// Records a target shell → source shell match for cross-LOD propagation.
        /// Stores both centroid and UV0 bbox: heavily-simplified targets on later
        /// LODs may retain only a fragment of the original UV0 area (e.g. corner
        /// of a nail pattern), so bbox-overlap matching is more reliable than
        /// centroid distance.
        /// </summary>
        [System.Serializable]
        public struct CrossLodMatchHint
        {
            public Vector3 centroid3D;
            public Vector2 uv0Centroid;
            public Vector2 uv0BoundsMin;
            public Vector2 uv0BoundsMax;
            public int sourceShellIndex;
            public int faceCount;
            public ShellStatus quality;
        }

        // ═══════════════════════════════════════════════════════════
        //  Compute similarity transform from UV0→UV2 pairs
        //  Least-squares fit: UV2 = [a -b; b a] * UV0 + [tx; ty]
        //  For mirrored:      UV2 = [a  b; b -a] * UV0 + [tx; ty]
        // ═══════════════════════════════════════════════════════════

        public static SimilarityTransform ComputeSimilarityTransform(
            Vector2[] uv0, Vector2[] uv2, int[] vertexIndices, bool mirrored)
        {
            var result = new SimilarityTransform { mirrored = mirrored };

            // Collect valid pairs
            int n = 0;
            double mx0 = 0, my0 = 0, mx2 = 0, my2 = 0;
            for (int k = 0; k < vertexIndices.Length; k++)
            {
                int vi = vertexIndices[k];
                if (vi >= uv0.Length || vi >= uv2.Length) continue;
                mx0 += uv0[vi].x; my0 += uv0[vi].y;
                mx2 += uv2[vi].x; my2 += uv2[vi].y;
                n++;
            }

            if (n < 2) return result; // degenerate

            mx0 /= n; my0 /= n; mx2 /= n; my2 /= n;

            // Centered least-squares
            double Sxx = 0, Syy = 0; // sum of x0c^2 + y0c^2
            double Sab_a = 0, Sab_b = 0;

            for (int k = 0; k < vertexIndices.Length; k++)
            {
                int vi = vertexIndices[k];
                if (vi >= uv0.Length || vi >= uv2.Length) continue;

                double x0c = uv0[vi].x - mx0;
                double y0c = uv0[vi].y - my0;
                double x2c = uv2[vi].x - mx2;
                double y2c = uv2[vi].y - my2;

                Sxx += x0c * x0c + y0c * y0c;

                if (mirrored)
                {
                    // UV2 = [a b; b -a] * UV0_centered
                    Sab_a += x0c * x2c - y0c * y2c;
                    Sab_b += x0c * y2c + y0c * x2c;
                }
                else
                {
                    // UV2 = [a -b; b a] * UV0_centered
                    Sab_a += x0c * x2c + y0c * y2c;
                    Sab_b += x0c * y2c - y0c * x2c;
                }
            }

            if (Sxx < 1e-14) return result; // zero-area shell in UV0

            double a = Sab_a / Sxx;
            double b = Sab_b / Sxx;

            // Translation from centroids
            double tx, ty;
            if (mirrored)
            {
                tx = mx2 - a * mx0 - b * my0;
                ty = my2 - b * mx0 + a * my0;
            }
            else
            {
                tx = mx2 - a * mx0 + b * my0;
                ty = my2 - b * mx0 - a * my0;
            }

            result.a = (float)a;
            result.b = (float)b;
            result.tx = (float)tx;
            result.ty = (float)ty;
            result.valid = true;

            // Compute RMS residual
            double sumSqErr = 0;
            for (int k = 0; k < vertexIndices.Length; k++)
            {
                int vi = vertexIndices[k];
                if (vi >= uv0.Length || vi >= uv2.Length) continue;
                Vector2 predicted = result.Apply(uv0[vi]);
                float dx = predicted.x - uv2[vi].x;
                float dy = predicted.y - uv2[vi].y;
                sumSqErr += dx * dx + dy * dy;
            }
            result.residual = (float)System.Math.Sqrt(sumSqErr / n);

            return result;
        }

        static TransferResult CancelTransfer(TransferResult result)
        {
            // A null UV2 array is the existing failure contract consumed by transfer callers.
            result.uv2 = null;
            return result;
        }

        // ═══════════════════════════════════════════════════════════
        //  AnalyzeSource — extract UV0 shells for UI display
        // ═══════════════════════════════════════════════════════════

        public static SourceShellInfo[] AnalyzeSource(Mesh sourceMesh)
        {
            var uv0List = new List<Vector2>();
            var uv2List = new List<Vector2>();
            sourceMesh.GetUVs(0, uv0List);
            sourceMesh.GetUVs(1, uv2List);
            if (uv0List.Count != sourceMesh.vertexCount ||
                uv2List.Count != sourceMesh.vertexCount)
            {
                UvtLog.Error("[GroupedTransfer] Source mesh has missing or incomplete UV0/UV2");
                return null;
            }
            var uv0 = uv0List.ToArray();
            var uv2 = uv2List.ToArray();
            var tris = sourceMesh.triangles;
            var verts = sourceMesh.vertices;
            var norms = sourceMesh.normals;
            bool hasN = norms != null && norms.Length == verts.Length;

            var shells = UvShellExtractor.Extract(uv0, tris);
            var infos = new SourceShellInfo[shells.Count];
            for (int si = 0; si < shells.Count; si++)
            {
                var sh = shells[si];
                var idx = new List<int>(); var pos = new List<Vector3>();
                var nrm = new List<Vector3>(); var u0s = new List<Vector2>();
                var u2s = new List<Vector2>();
                Vector2 u0Sum = Vector2.zero; Vector3 wSum = Vector3.zero; int n = 0;
                foreach (int vi in sh.vertexIndices)
                {
                    if (vi >= uv0.Length || vi >= uv2.Length || vi >= verts.Length) continue;
                    idx.Add(vi); pos.Add(verts[vi]);
                    nrm.Add(hasN ? norms[vi] : Vector3.up);
                    u0s.Add(uv0[vi]); u2s.Add(uv2[vi]);
                    u0Sum += uv0[vi]; wSum += verts[vi]; n++;
                }
                float sa = ComputeSignedArea(tris, uv0, sh.faceIndices);
                infos[si] = new SourceShellInfo
                {
                    shellId = sh.shellId,
                    uv0BoundsMin = sh.boundsMin, uv0BoundsMax = sh.boundsMax,
                    uv0Centroid = n > 0 ? u0Sum / n : Vector2.zero,
                    worldCentroid = n > 0 ? wSum / n : Vector3.zero,
                    signedAreaUv0 = sa, vertexCount = n,
                    vertexIndices = idx.ToArray(), worldPositions = pos.ToArray(),
                    normals = nrm.ToArray(), shellUv0 = u0s.ToArray(),
                    shellUv2 = u2s.ToArray(), faceIndices = sh.faceIndices
                };
            }

            return infos;
        }

        // ═══════════════════════════════════════════════════════════
        //  FindBestSourceShell — match a target shell to the best
        //  source shell by 3D vertex-to-surface distance.
        //  Optionally excludes already-claimed source shells (dedup).
        // ═══════════════════════════════════════════════════════════

        const int kMaxSampleVerts = 32;

        static Vector3 ComputeShellAreaNormal(UvShell shell, int[] triangles, Vector3[] positions)
        {
            double x = 0, y = 0, z = 0, area = 0;
            foreach (int face in shell.faceIndices) {
                int a = triangles[face * 3], b = triangles[face * 3 + 1], c = triangles[face * 3 + 2];
                if (a >= positions.Length || b >= positions.Length || c >= positions.Length) continue;
                var cross = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                x += cross.x; y += cross.y; z += cross.z;
                area += System.Math.Sqrt((double)cross.x * cross.x + (double)cross.y * cross.y + (double)cross.z * cross.z);
            }
            double length = System.Math.Sqrt(x * x + y * y + z * z);
            if (length <= area * 1e-6) return Vector3.zero;
            return new Vector3((float)(x / length), (float)(y / length), (float)(z / length));
        }

        // ═══════════════════════════════════════════════════════════
        //  Cross-LOD hint matching
        // ═══════════════════════════════════════════════════════════

        // A layer's faces face the vertex within ~73°, as in the merged shells' partition match
        const float kFoldLayerFacingDot = 0.3f;

        /// <summary>
        /// The UV0 BVH of the layer of a folded source a target vertex lies on. A source
        /// whose UV0 folds over itself (the two halves of a mirrored panel) gives a
        /// point on each layer for one UV0, and on a flat panel both face the same way:
        /// the nearest source face facing the vertex names the layer. Null when the
        /// source has no layers (<paramref name="layerBvh"/> is null), the vertex has
        /// no normal or no layer is found.
        /// </summary>
        static TriangleBvh2D FoldLayerBvh(SpatialPartitioner.ShellPartitionResult layers, TriangleBvh2D[] layerBvh,
            TriangleBvh shellBvh, int[] faceMap, Vector3[] faceNormals, Vector3 position, Vector3 normal)
        {
            if (layerBvh == null || normal.sqrMagnitude <= 0.5f) return null;
            int layer = SpatialPartitioner.MatchVertexPartition(layers, shellBvh, faceMap, faceNormals,
                kFoldLayerFacingDot, position, normal);
            return layer >= 0 && layer < layerBvh.Length ? layerBvh[layer] : null;
        }

        /// <summary>
        /// Find the best source shell using cross-LOD match hints from a
        /// previous (more detailed) LOD.
        ///
        /// Primary match: UV0 bbox containment/overlap. A target shell whose
        /// UV0 bbox is inside (or substantially overlaps) a hint's UV0 bbox
        /// represents the same logical feature as the hint's target. Works
        /// even when heavy decimation leaves only a fragment of the original
        /// UV0 area (e.g. corner cap of a nail pattern).
        ///
        /// Tie-break: among UV0-compatible hints, prefer those whose source
        /// hasn't already been claimed by another hint-matched target on this
        /// LOD. This is critical for lightmap correctness — symmetric copies
        /// in 3D with identical UV0 must get DIFFERENT sources so they end up
        /// in DIFFERENT UV2 regions (xatlas-packed to distinct atlas slots
        /// by the source LOD). Sharing a source would produce identical UV2
        /// for all copies → identical lightmap on different 3D positions.
        /// Among unclaimed hints, pick the one with closest 3D centroid.
        /// A source is passed over only when <paramref name="sourceTaken"/>
        /// says so: a target that took it overlaps this one in UV0, so sharing
        /// it would stack two surfaces in one UV2 region (the two faces of
        /// GarageDoor_B's frame bar, 6 cm apart with one UV0, both took the
        /// source of the one hint LOD1 left for them). Fragments of one chart
        /// with disjoint UV0 still share their hint. When every matching
        /// source is taken there is no hint: the target is matched by its
        /// surface like any other.
        /// </summary>
        static int FindCrossLodHintSource(
            Vector3 targetCentroid, Vector2 targetUv0Centroid,
            Vector2 targetUv0Min, Vector2 targetUv0Max,
            List<CrossLodMatchHint> hints, int srcShellCount,
            float meshDiagonal,
            System.Predicate<int> sourceTaken,
            out float bestDistSq, out float bestAvg3D)
        {
            bestDistSq = float.MaxValue;
            bestAvg3D = float.MaxValue;

            // 3D tolerance: LOD decimation can shift centroids but not by much
            // for "same feature" matches. Keep tight to avoid cross-side matches
            // (e.g. corner on X+ side matching to LOD1 panel center on X- side).
            float dist3DTol = Mathf.Max(meshDiagonal * 0.10f, 0.03f);

            // Target UV0 bbox area — used to reject hints where the target
            // covers a much larger UV0 region than the source. That indicates
            // the target survives decimation as a "full feature" while the
            // source is just a partial split fragment. Interp would need
            // source UV0 coverage outside the source's actual range → UV2
            // clamped / collapsed to a line (degenerate shells).
            float targetUv0Area = Mathf.Max(
                (targetUv0Max.x - targetUv0Min.x) * (targetUv0Max.y - targetUv0Min.y),
                1e-9f);

            int bestUnclaimedHint = -1;
            float bestUnclaimedScore = float.MaxValue;

            for (int i = 0; i < hints.Count; i++)
            {
                var h = hints[i];
                if (h.sourceShellIndex < 0 || h.sourceShellIndex >= srcShellCount) continue;
                if (h.quality == ShellStatus.Rejected || h.quality == ShellStatus.Unmatched) continue;

                // UV0 compatibility: target bbox must overlap hint bbox, and
                // the target's UV0 centroid must be inside the hint bbox (with
                // a small epsilon margin). This identifies "same UV feature".
                float eps = 0.001f;
                bool centroidInsideHint =
                    targetUv0Centroid.x >= h.uv0BoundsMin.x - eps &&
                    targetUv0Centroid.x <= h.uv0BoundsMax.x + eps &&
                    targetUv0Centroid.y >= h.uv0BoundsMin.y - eps &&
                    targetUv0Centroid.y <= h.uv0BoundsMax.y + eps;

                bool bboxesOverlap =
                    targetUv0Min.x < h.uv0BoundsMax.x + eps &&
                    targetUv0Max.x > h.uv0BoundsMin.x - eps &&
                    targetUv0Min.y < h.uv0BoundsMax.y + eps &&
                    targetUv0Max.y > h.uv0BoundsMin.y - eps;

                if (!centroidInsideHint && !bboxesOverlap) continue;

                // Reject hint if target UV0 region is significantly larger
                // than the hint's. Source (via hint) cannot provide UV0
                // coverage for all target verts → degenerate interp.
                float hintUv0Area = Mathf.Max(
                    (h.uv0BoundsMax.x - h.uv0BoundsMin.x)
                    * (h.uv0BoundsMax.y - h.uv0BoundsMin.y),
                    1e-9f);
                if (targetUv0Area > hintUv0Area * 1.5f) continue;

                float dist3D = (h.centroid3D - targetCentroid).magnitude;
                if (dist3D > dist3DTol) continue;

                // Score: prefer closest 3D (same physical instance), break ties
                // by tighter UV0 centroid proximity (same UV region).
                float uv0Dist = (h.uv0Centroid - targetUv0Centroid).magnitude;
                float score = dist3D + uv0Dist * 0.1f;

                // A source taken by a target overlapping this one in UV0 would give
                // both one UV2 region.
                if (sourceTaken != null && sourceTaken(h.sourceShellIndex)) continue;
                if (score < bestUnclaimedScore)
                {
                    bestUnclaimedScore = score;
                    bestUnclaimedHint = i;
                }
            }

            int chosen = bestUnclaimedHint;
            if (chosen >= 0)
            {
                bestAvg3D = (hints[chosen].centroid3D - targetCentroid).magnitude;
                bestDistSq = bestAvg3D * bestAvg3D;
                return hints[chosen].sourceShellIndex;
            }
            return -1;
        }

        static bool FindBestSourceShell(
            UvShell tShell,
            Vector3[] tVerts,
            List<UvShell> srcShells,
            Vector3[] srcCentroid3D,
            Vector3[] triPosA, Vector3[] triPosB, Vector3[] triPosC,
            TriangleBvh[] shellBvh3D, int[][] shellBvh3DFaceMap,
            Vector3 tCentroid,
            int maxRetries,
            HashSet<int> excludeSources, System.Func<UvShell, int, int, bool> onlyAlternativeCoversUv0,
            out int chosenSrc, out float chosenDistSq, out float chosenAvg3D, out int uncoveredSource,
            Vector3 tgtNormal = default, Vector3[] srcAvgNormal = null,
            TransferMatchTrace.Shell trace = null, string tracePhase = "match",
            Vector3 targetAreaNormal = default, Vector3[] sourceAreaNormals = null, float exactSurfaceToleranceSq = 0,
            int[] targetTriangles = null)
        {
            chosenSrc = -1;
            uncoveredSource = -1;
            chosenDistSq = float.MaxValue;
            chosenAvg3D = float.MaxValue;

            bool useNormal = srcAvgNormal != null && tgtNormal.sqrMagnitude > 0.5f;

            // Rank source shells by 3D centroid distance
            var ranked = new List<(int si, float distSq)>();
            for (int si = 0; si < srcShells.Count; si++)
            {
                if (excludeSources != null && excludeSources.Contains(si)) continue;
                float d = (tCentroid - srcCentroid3D[si]).sqrMagnitude;
                ranked.Add((si, d));
            }
            ranked.Sort((a, b) => a.distSq.CompareTo(b.distSq));

            // Subsample target vertices for large shells
            var vertList = new List<int>(tShell.vertexIndices);
            int step = Mathf.Max(1, vertList.Count / kMaxSampleVerts);

            float bestScore = float.MaxValue;
            float bestDot = 1f;
            float bestCompatibleScore = float.MaxValue;
            float bestSurfaceSq = float.MaxValue, compatibleSurfaceSq = float.MaxValue;
            int compatibleSource = -1;
            float compatibleCentroidDistance = float.MaxValue, compatibleSurfaceDistance = float.MaxValue;
            int tries = Mathf.Min(maxRetries, ranked.Count);
            for (int attempt = 0; attempt < tries; attempt++)
            {
                int si = ranked[attempt].si;
                var srcFaces = srcShells[si].faceIndices;
                bool hasBvh = shellBvh3D != null && si < shellBvh3D.Length && shellBvh3D[si] != null;

                float totalDistSq = 0; int sampled = 0;
                for (int vi_idx = 0; vi_idx < vertList.Count; vi_idx += step)
                {
                    int vi = vertList[vi_idx];
                    if (vi >= tVerts.Length) continue;
                    Vector3 tPos = tVerts[vi];

                    float bestDSq;
                    if (hasBvh)
                    {
                        var hit = shellBvh3D[si].FindNearest(tPos);
                        bestDSq = hit.distSq;
                    }
                    else
                    {
                        bestDSq = float.MaxValue;
                        for (int fi = 0; fi < srcFaces.Count; fi++)
                        {
                            int f = srcFaces[fi];
                            float dSq = PointToTri3D(tPos, triPosA[f], triPosB[f], triPosC[f],
                                out _, out _, out _);
                            if (dSq < bestDSq) bestDSq = dSq;
                        }
                    }
                    totalDistSq += bestDSq;
                    sampled++;
                }

                float avgDist = sampled > 0 ? totalDistSq / sampled : float.MaxValue;

                // Composite score: surface distance × normal factor.
                // Multiplicative factor disambiguates equidistant surfaces
                // (thin belts/straps) without overwhelming clearly-closer matches
                // (small detail shells on kiosks etc.).
                float interiorDistance = -1;
                float score = avgDist;
                // Neighbouring coplanar charts may share every target boundary
                // vertex. Their face interiors distinguish a filled surface
                // from a frame or hole without weakening the vertex evidence.
                if (targetTriangles != null) {
                    interiorDistance = SampleInteriorSurfaceDistance(tShell, targetTriangles, tVerts, srcFaces,
                        hasBvh ? shellBvh3D[si] : null, triPosA, triPosB, triPosC);
                    score = Mathf.Max(score, interiorDistance);
                }
                float surfaceSq = score;
                float candidateDot = 1f;
                if (useNormal && si < srcAvgNormal.Length)
                {
                    candidateDot = Vector3.Dot(tgtNormal, srcAvgNormal[si]);
                    // Factor: 1.0 when aligned (dot=1), 3.0 when opposite (dot=-1).
                    score *= 1f + (1f - candidateDot);
                }

                TransferMatchTrace.RecordCandidate(trace, tracePhase, si, ranked[attempt].distSq, avgDist, candidateDot, score,
                    interiorDistance);
                if (score < bestScore)
                {
                    bestScore = score;
                    bestDot = candidateDot;
                    bestSurfaceSq = surfaceSq;
                    chosenSrc = si;
                    chosenDistSq = ranked[attempt].distSq;
                    chosenAvg3D = avgDist;
                }
                // LOD vertices may move across a thin sheet. Multiplying the
                // wrong-side distance by three still lets the opposite surface
                // win. Override an opposed winner when a compatible normal exists.
                // A curved chart's average normal may be orthogonal to an exact
                // fragment, so it must retain its surface-distance advantage.
                if (candidateDot >= .3f && score < bestCompatibleScore) {
                    bestCompatibleScore = score; compatibleSource = si;
                    compatibleCentroidDistance = ranked[attempt].distSq;
                    compatibleSurfaceDistance = avgDist;
                    compatibleSurfaceSq = surfaceSq;
                }
                // Centroid order is not a lower bound on surface distance. A nearby
                // parallel chart can be "good enough" while a later candidate is exact.
                // Evaluate the complete bounded candidate set before choosing a source.
            }
            // Uneven tessellation can reverse a curved chart's unweighted mean.
            // Retain an exact surface match when area-weighted directions agree;
            // an actual opposite side of a thin sheet still fails this check.
            bool exactAreaMatch = chosenSrc >= 0 && sourceAreaNormals != null
                && chosenSrc < sourceAreaNormals.Length && chosenAvg3D <= exactSurfaceToleranceSq
                && targetAreaNormal.sqrMagnitude > .5f
                && Vector3.Dot(targetAreaNormal, sourceAreaNormals[chosenSrc]) >= .3f;
            // Decimating a panel can move its side strip inboard. The panel can then
            // win by distance even though bounded UV0 interpolation would project
            // the strip onto its edge. Require a nearby, facing donor whose UV
            // triangles cover the strip before overriding that geometric match.
            bool coveredSide = compatibleSource >= 0 && bestDot >= 0f && bestDot < .3f
                && bestSurfaceSq > exactSurfaceToleranceSq && compatibleSurfaceSq <= 4f * bestSurfaceSq
                && sourceAreaNormals != null && Vector3.Dot(targetAreaNormal, sourceAreaNormals[compatibleSource]) >= .9f
                && onlyAlternativeCoversUv0(tShell, chosenSrc, compatibleSource);
            if (coveredSide) uncoveredSource = chosenSrc;
            if ((compatibleSource >= 0 && bestDot < 0f && !exactAreaMatch) || coveredSide) {
                chosenSrc = compatibleSource;
                chosenDistSq = compatibleCentroidDistance;
                chosenAvg3D = compatibleSurfaceDistance;
            }
            return compatibleSource >= 0 && bestDot < 0f && exactAreaMatch;
        }

        static float SampleInteriorSurfaceDistance(UvShell shell, int[] triangles, Vector3[] positions,
            List<int> sourceFaces, TriangleBvh bvh, Vector3[] a, Vector3[] b, Vector3[] c)
        {
            // Bound the extra queries independently of target tessellation size.
            int step = Mathf.Max(1, (shell.faceIndices.Count + kMaxSampleVerts - 1) / kMaxSampleVerts);
            double sum = 0; int count = 0;
            for (int i = 0; i < shell.faceIndices.Count; i += step) {
                int face = shell.faceIndices[i] * 3;
                var point = (positions[triangles[face]] + positions[triangles[face + 1]] + positions[triangles[face + 2]]) / 3f;
                float distance = float.MaxValue;
                if (bvh != null) distance = bvh.FindNearest(point).distSq;
                else foreach (int sourceFace in sourceFaces) {
                    distance = Mathf.Min(distance, PointToTri3D(point, a[sourceFace], b[sourceFace], c[sourceFace], out _, out _, out _));
                }
                sum += distance; ++count;
            }
            return count > 0 ? (float)(sum / count) : 0;
        }

        static float SampleSurfaceDistance(UvShell shell, int[] triangles, Vector3[] positions,
            List<int> sourceFaces, TriangleBvh bvh, Vector3[] a, Vector3[] b, Vector3[] c)
        {
            int step = Mathf.Max(1, (shell.vertexIndices.Count + kMaxSampleVerts - 1) / kMaxSampleVerts);
            double sum = 0;
            int index = 0, count = 0;
            foreach (int vertex in shell.vertexIndices) {
                if (index++ % step != 0) continue;
                float distance = float.MaxValue;
                if (bvh != null) distance = bvh.FindNearest(positions[vertex]).distSq;
                else {
                    foreach (int face in sourceFaces)
                        distance = Mathf.Min(distance, PointToTri3D(positions[vertex], a[face], b[face], c[face], out _, out _, out _));
                }
                sum += distance;
                ++count;
            }
            float vertexDistance = count > 0 ? (float)(sum / count) : float.MaxValue;
            return Mathf.Max(vertexDistance,
                SampleInteriorSurfaceDistance(shell, triangles, positions, sourceFaces, bvh, a, b, c));
        }

        static float SampleInteriorUv0Distance(UvShell shell, int[] triangles, Vector2[] uv,
            List<int> sourceFaces, TriangleBvh2D bvh, Vector2[] a, Vector2[] b, Vector2[] c, bool worst = false)
        {
            int step = Mathf.Max(1, (shell.faceIndices.Count + kMaxSampleVerts - 1) / kMaxSampleVerts);
            double sum = 0; int count = 0;
            for (int i = 0; i < shell.faceIndices.Count; i += step) {
                int face = shell.faceIndices[i] * 3;
                var point = (uv[triangles[face]] + uv[triangles[face + 1]] + uv[triangles[face + 2]]) / 3f;
                float distance = float.MaxValue;
                if (bvh != null) distance = bvh.FindNearest(point).distSq;
                else foreach (int sourceFace in sourceFaces) {
                    distance = Mathf.Min(distance, PointToTri2D(point, a[sourceFace], b[sourceFace], c[sourceFace], out _, out _, out _));
                }
                // The worst sample, for a test that every sampled point is covered.
                if (worst) sum = System.Math.Max(sum, distance); else sum += distance;
                ++count;
            }
            if (count == 0) return 0;
            return worst ? (float)sum : (float)(sum / count);
        }

        /// <summary>
        /// Whether an alternative donor's UV0 holds a narrow side the geometric winner's does not:
        /// the winner misses the side's sampled interiors on average, the alternative covers every
        /// sampled interior and every vertex. One sampled centre in a hole of the alternative's UV0
        /// is enough to keep the winner (an average would let it through).
        /// </summary>
        internal static bool AlternativeAloneCoversUv0(UvShell target, int[] triangles, Vector2[] uv,
            List<int> winnerFaces, TriangleBvh2D winnerBvh, List<int> alternativeFaces, TriangleBvh2D alternativeBvh,
            Vector2[] a, Vector2[] b, Vector2[] c)
        {
            const float uvToleranceSq = 1e-8f;
            return SampleInteriorUv0Distance(target, triangles, uv, winnerFaces, winnerBvh, a, b, c) > uvToleranceSq
                && SampleInteriorUv0Distance(target, triangles, uv, alternativeFaces, alternativeBvh, a, b, c, worst: true) <= uvToleranceSq
                && ComputeUv0CoverageFraction(target, uv, alternativeFaces, a, b, c, alternativeBvh, uvToleranceSq) >= 1f;
        }

        // ═══════════════════════════════════════════════════════════
        //  DetectMergedShell — check if a target shell's UV0 coverage
        //  is too poor for the matched source shell (>30% verts bad).
        // ═══════════════════════════════════════════════════════════

        static bool DetectMergedShell(
            UvShell tShell, Vector2[] tUv0,
            List<int> srcFaces,
            Vector2[] triUv0A, Vector2[] triUv0B, Vector2[] triUv0C,
            TriangleBvh2D shellBvh, float uv0BadThreshold)
        {
            int uv0BadCount = 0;
            foreach (int vi in tShell.vertexIndices)
            {
                if (vi >= tUv0.Length) continue;
                Vector2 tUv = tUv0[vi];

                float bestDSq;
                if (shellBvh != null)
                {
                    var hit = shellBvh.FindNearest(tUv);
                    bestDSq = hit.faceIndex >= 0 ? hit.distSq : float.MaxValue;
                }
                else
                {
                    bestDSq = float.MaxValue;
                    for (int fi = 0; fi < srcFaces.Count; fi++)
                    {
                        int f = srcFaces[fi];
                        float dSq = PointToTri2D(tUv, triUv0A[f], triUv0B[f], triUv0C[f],
                            out _, out _, out _);
                        if (dSq < bestDSq) bestDSq = dSq;
                        if (bestDSq < 1e-8f) break;
                    }
                }
                if (bestDSq > uv0BadThreshold) uv0BadCount++;
            }
            int sv = tShell.vertexIndices.Count;
            return sv > 0 && (float)uv0BadCount / sv > 0.3f;
        }

        // ═══════════════════════════════════════════════════════════
        //  UV0 coverage fraction — same logic as DetectMergedShell
        //  but returns a continuous [0,1] value instead of bool.
        // ═══════════════════════════════════════════════════════════

        static float ComputeUv0CoverageFraction(
            UvShell tShell, Vector2[] tUv0,
            List<int> srcFaces,
            Vector2[] triUv0A, Vector2[] triUv0B, Vector2[] triUv0C,
            TriangleBvh2D shellBvh, float uv0BadThreshold)
        {
            int goodCount = 0;
            int total = 0;
            foreach (int vi in tShell.vertexIndices)
            {
                if (vi >= tUv0.Length) continue;
                total++;
                Vector2 tUv = tUv0[vi];

                float bestDSq;
                if (shellBvh != null)
                {
                    var hit = shellBvh.FindNearest(tUv);
                    bestDSq = hit.faceIndex >= 0 ? hit.distSq : float.MaxValue;
                }
                else
                {
                    bestDSq = float.MaxValue;
                    for (int fi = 0; fi < srcFaces.Count; fi++)
                    {
                        int f = srcFaces[fi];
                        float dSq = PointToTri2D(tUv, triUv0A[f], triUv0B[f], triUv0C[f],
                            out _, out _, out _);
                        if (dSq < bestDSq) bestDSq = dSq;
                        if (bestDSq < 1e-8f) break;
                    }
                }
                if (bestDSq <= uv0BadThreshold) goodCount++;
            }
            return total > 0 ? (float)goodCount / total : 0f;
        }

        // ═══════════════════════════════════════════════════════════
        //  RescoreMergedShells — for shells marked as merged, try all
        //  source shells with a multi-criteria score and un-merge if
        //  a sufficiently good source is found.
        // ═══════════════════════════════════════════════════════════

        static void RescoreMergedShells(
            List<UvShell> tgtShells,
            List<UvShell> srcShells,
            Vector3[] tVerts,
            Vector2[] tUv0,
            int[] tgtTris,
            Vector2[] triUv0A, Vector2[] triUv0B, Vector2[] triUv0C,
            TriangleBvh2D[] shellUv0Bvh,
            Vector3[] triPosA, Vector3[] triPosB, Vector3[] triPosC,
            TriangleBvh[] shellBvh3D,
            Vector3[] srcCentroid3D,
            Vector3[] srcAvgNormal,
            float[] srcUv0Area,
            Vector3[] tgtAvgNormal,
            float[] tgtUv0Area,
            float meshDiagonal,
            float uv0BadThreshold,
            bool[] tgtIsMerged,
            int[] targetShellToSourceShell,
            float[] targetShellMatchDistSqr,
            float[] tgtChosenAvg3D,
            Vector3[] targetShellCentroids,
            bool[] tgtIsFragmentMerged = null)
        {
            const float wArea     = 0.20f;
            const float wNormal   = 0.30f;
            const float wDist     = 0.15f;
            const float wCoverage = 0.35f;
            const float kCoverageAcceptThreshold = 0.70f;

            float diagSq = meshDiagonal * meshDiagonal;
            if (diagSq < 1e-12f) diagSq = 1f;

            int rescued = 0;

            for (int tsi = 0; tsi < tgtShells.Count; tsi++)
            {
                if (!tgtIsMerged[tsi]) continue;

                // Skip fragment-merged shells: they combine tiling copies with
                // identical UV0, so any single source would produce duplicate UV2.
                // Keep them in merged mode so Phase 3 per-face voting assigns
                // each fragment to a different source → unique UV2 regions.
                if (tgtIsFragmentMerged != null && tgtIsFragmentMerged[tsi])
                {
                    UvtLog.Info($"[GroupedTransfer] Rescore: t{tsi} kept merged " +
                        "(fragment-merged, per-face voting needed)");
                    continue;
                }

                var tShell = tgtShells[tsi];
                Vector3 tCentroid = targetShellCentroids[tsi];
                Vector3 tNrm = tgtAvgNormal[tsi];
                float tArea = tgtUv0Area[tsi];

                int bestSrc = -1;
                float bestScore = -1f;
                float bestCoverage = 0f;
                float bestDistSq = float.MaxValue;
                float bestSurfaceDistSq = float.MaxValue;
                int oldSrc = targetShellToSourceShell[tsi];
                float originalSurfaceDistSq = oldSrc >= 0
                    ? SampleSurfaceDistance(tShell, tgtTris, tVerts, srcShells[oldSrc].faceIndices,
                        shellBvh3D[oldSrc], triPosA, triPosB, triPosC)
                    : float.MaxValue;
                // UV0 may move independently of geometry. It can disambiguate
                // nearby donors, but cannot replace an exact surface with a
                // remote chart. Use the same relative/noise allowance as hints.
                float maxSurfaceDistSq = Mathf.Max(originalSurfaceDistSq * 4f,
                    meshDiagonal * meshDiagonal * 1e-10f);

                for (int si = 0; si < srcShells.Count; si++)
                {
                    float surfaceDistSq = si == oldSrc ? originalSurfaceDistSq
                        : SampleSurfaceDistance(tShell, tgtTris, tVerts, srcShells[si].faceIndices,
                            shellBvh3D[si], triPosA, triPosB, triPosC);
                    if (surfaceDistSq > maxSurfaceDistSq) continue;

                    // 1. UV0 area ratio: min/max, 1.0 = same footprint
                    float sArea = srcUv0Area[si];
                    float areaScore = (tArea > 1e-10f && sArea > 1e-10f)
                        ? Mathf.Min(tArea, sArea) / Mathf.Max(tArea, sArea) : 0f;

                    // 2. Normal agreement: remap dot [-1,1] → [0,1]
                    float normalScore;
                    if (tNrm.sqrMagnitude > 0.5f && srcAvgNormal[si].sqrMagnitude > 0.5f)
                        normalScore = (Vector3.Dot(tNrm, srcAvgNormal[si]) + 1f) * 0.5f;
                    else
                        normalScore = 0.5f;

                    // 3. 3D centroid distance (normalized by mesh diagonal)
                    float centDistSq = (tCentroid - srcCentroid3D[si]).sqrMagnitude;
                    float distScore = 1f - Mathf.Clamp01(centDistSq / diagSq);

                    // 4. UV0 coverage fraction
                    float coverage = ComputeUv0CoverageFraction(
                        tShell, tUv0,
                        srcShells[si].faceIndices,
                        triUv0A, triUv0B, triUv0C,
                        shellUv0Bvh[si], uv0BadThreshold);

                    float score = wArea * areaScore
                                + wNormal * normalScore
                                + wDist * distScore
                                + wCoverage * coverage;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestSrc = si;
                        bestCoverage = coverage;
                        bestDistSq = centDistSq;
                        bestSurfaceDistSq = surfaceDistSq;
                    }
                }

                if (bestSrc >= 0 && bestCoverage >= kCoverageAcceptThreshold)
                {
                    tgtIsMerged[tsi] = false;
                    targetShellToSourceShell[tsi] = bestSrc;
                    targetShellMatchDistSqr[tsi] = bestDistSq;
                    tgtChosenAvg3D[tsi] = bestSurfaceDistSq;
                    rescued++;

                    UvtLog.Info($"[GroupedTransfer] Rescore: t{tsi} rescued from merged " +
                        $"(src{oldSrc}→src{bestSrc}, score={bestScore:F3}, " +
                        $"coverage={bestCoverage:F3})");
                }
            }

            if (rescued > 0)
                UvtLog.Info($"[GroupedTransfer] Rescore: {rescued} shells rescued from merged");
        }

        // ═══════════════════════════════════════════════════════════
        //  Transfer: Shell-first matching, interpolation primary
        //
        //  Phase 1:  Extract UV0 shells from source & target
        //  Phase 1b: Precompute similarity transform per source shell
        //  Phase 2a: Match each target shell → source shell by 3D centroid
        //  Phase 2b: Deduplicate — one-to-one source assignment
        //  Phase 3:  Per-vertex UV0 interpolation (primary, bounded).
        //            Similarity transform only if it produces strictly
        //            fewer inverted/zero-area triangles.
        // ═══════════════════════════════════════════════════════════

        static float ComputeUv2PixelMargin(int atlasWidth, int atlasHeight, float pixels, float fallback)
        {
            int w = Mathf.Max(0, atlasWidth);
            int h = Mathf.Max(0, atlasHeight);
            int dim = (w > 0 && h > 0) ? Mathf.Min(w, h) : Mathf.Max(w, h);
            return dim > 0 ? pixels / dim : fallback;
        }

        /// <summary>
        /// Sync entry point — reads mesh data on the calling thread (must be
        /// the editor main thread) then runs the transfer algorithm inline.
        /// Used by tests and any synchronous caller. Interactive UI paths
        /// should call <see cref="TransferAsync"/> so the editor main thread
        /// is free during the algorithm's heavy compute.
        /// </summary>
        public static TransferResult Transfer(Mesh targetMesh, Mesh sourceMesh,
            List<OverlapSourceHint> previousLodHints = null,
            List<CrossLodMatchHint> previousLodMatchHints = null,
            int sourceAtlasWidth = 0,
            int sourceAtlasHeight = 0)
            => TransferWithDiagnostics(targetMesh, sourceMesh, previousLodHints, previousLodMatchHints,
                sourceAtlasWidth, sourceAtlasHeight, null);

        // atlasNeighbours: UV2 corners, three per face, of the other meshes that share the
        // source atlas, which a shell placed outside its source chart must not overlap; null
        // when the source mesh has the atlas to itself.
        internal static TransferResult TransferWithDiagnostics(Mesh targetMesh, Mesh sourceMesh,
            List<OverlapSourceHint> previousLodHints, List<CrossLodMatchHint> previousLodMatchHints,
            int sourceAtlasWidth, int sourceAtlasHeight, TransferMatchTrace trace,
            float boundaryToleranceTexels = UvTransferTolerance.BoundaryTexels, Vector2[] atlasNeighbours = null)
        {
            ExtractMeshData(targetMesh, sourceMesh,
                out var srcVerts, out var srcTris, out var srcUv0, out var srcUv2, out var srcNormals, out var sourceMeshName,
                out var tVerts, out var tNormals, out var tUv0, out var tgtTris, out var vertCount, out var targetMeshName);
            return TransferCore(
                srcVerts, srcTris, srcUv0, srcUv2, srcNormals, sourceMeshName,
                tVerts, tNormals, tUv0, tgtTris, vertCount, targetMeshName,
                previousLodHints, previousLodMatchHints,
                sourceAtlasWidth, sourceAtlasHeight, trace, boundaryToleranceTexels, atlasNeighbours);
        }

        /// <summary>
        /// Async entry point — Mesh data is read synchronously on the editor
        /// main thread (Mesh.* accessors are not thread-safe), then the
        /// pure-compute algorithm body runs on a background thread via
        /// <see cref="Task.Run"/>. The editor main thread is free for the
        /// entire compute, so the hub window keeps repainting and inline
        /// progress updates. <see cref="UvProgress.Report"/> calls inside the
        /// body forward to Unity's Progress API; the calls are wrapped in
        /// try/catch so a non-main-thread Progress.Report no-op cleanly.
        /// </summary>
        public static Task<TransferResult> TransferAsync(Mesh targetMesh, Mesh sourceMesh,
            List<OverlapSourceHint> previousLodHints = null,
            List<CrossLodMatchHint> previousLodMatchHints = null,
            int sourceAtlasWidth = 0,
            int sourceAtlasHeight = 0)
            => TransferAsyncWithDiagnostics(targetMesh, sourceMesh, previousLodHints, previousLodMatchHints,
                sourceAtlasWidth, sourceAtlasHeight, null);

        internal static Task<TransferResult> TransferAsyncWithDiagnostics(Mesh targetMesh, Mesh sourceMesh,
            List<OverlapSourceHint> previousLodHints, List<CrossLodMatchHint> previousLodMatchHints,
            int sourceAtlasWidth, int sourceAtlasHeight, TransferMatchTrace trace,
            float boundaryToleranceTexels = UvTransferTolerance.BoundaryTexels, Vector2[] atlasNeighbours = null)
        {
            ExtractMeshData(targetMesh, sourceMesh,
                out var srcVerts, out var srcTris, out var srcUv0, out var srcUv2, out var srcNormals, out var sourceMeshName,
                out var tVerts, out var tNormals, out var tUv0, out var tgtTris, out var vertCount, out var targetMeshName);
            return Task.Run(() => TransferCore(
                srcVerts, srcTris, srcUv0, srcUv2, srcNormals, sourceMeshName,
                tVerts, tNormals, tUv0, tgtTris, vertCount, targetMeshName,
                previousLodHints, previousLodMatchHints,
                sourceAtlasWidth, sourceAtlasHeight, trace, boundaryToleranceTexels, atlasNeighbours));
        }

        // Main-thread mesh read — splits Mesh API access (Mesh.vertices etc.
        // are not thread-safe) from the pure-compute body so the body can run
        // in <see cref="Task.Run"/>.
        static void ExtractMeshData(Mesh targetMesh, Mesh sourceMesh,
            out Vector3[] srcVerts, out int[] srcTris,
            out Vector2[] srcUv0, out Vector2[] srcUv2,
            out Vector3[] srcNormals, out string sourceMeshName,
            out Vector3[] tVerts, out Vector3[] tNormals,
            out Vector2[] tUv0, out int[] tgtTris,
            out int vertCount, out string targetMeshName)
        {
            srcVerts = sourceMesh.vertices;
            srcTris = sourceMesh.triangles;
            var srcUv0List = new List<Vector2>(); sourceMesh.GetUVs(0, srcUv0List);
            var srcUv2List = new List<Vector2>(); sourceMesh.GetUVs(1, srcUv2List);
            srcUv0 = srcUv0List.ToArray();
            srcUv2 = srcUv2List.ToArray();
            srcNormals = sourceMesh.normals;
            sourceMeshName = sourceMesh.name;

            tVerts = targetMesh.vertices;
            tNormals = targetMesh.normals;
            var tUv0List = new List<Vector2>(); targetMesh.GetUVs(0, tUv0List);
            tUv0 = tUv0List.ToArray();
            vertCount = targetMesh.vertexCount;
            tgtTris = targetMesh.triangles;
            targetMeshName = targetMesh.name;
        }

        // Pure-compute body — operates only on the plain arrays passed in;
        // safe to invoke from a background thread via Task.Run.
        static bool RecoverFinalProjection(TransferResult result,
            (List<UvShell> shells,int[] indices,Vector3[] positions) target,
            (List<UvShell> shells,int[] indices,Vector3[] positions,Vector2[] uv) source,
            TransferMatchTrace trace,int atlasSize,float boundaryToleranceTexels,Vector2[] atlasNeighbours)
        {
            int planarRecovered = PlanarTransferRecovery.Apply(result,target.shells,target.indices,target.positions,
                source.shells,source.indices,source.positions,source.uv,trace,atlasSize,boundaryToleranceTexels);
            if (planarRecovered>0)
            {
                result.shellsGeometryFallback+=planarRecovered;
                UvtLog.Info($"[GroupedTransfer] Recovered {planarRecovered} planar charts in the donor's world metric.");
            }

            if (UvProgress.CancelRequested) return false;
            try
            {
                int bevelRecovered = TargetBevelUvRecovery.Apply(result, target.shells, target.indices, target.positions,
                    source.shells, source.indices, source.uv, atlasSize, boundaryToleranceTexels, trace, atlasNeighbours: atlasNeighbours);
                bevelRecovered += TargetBevelUvRecovery.Apply(result, target.shells, target.indices, target.positions,
                    source.shells, source.indices, source.uv, atlasSize, boundaryToleranceTexels, trace, allowPatch: true, atlasNeighbours: atlasNeighbours);
                bevelRecovered += TargetBevelUvRecovery.Apply(result, target.shells, target.indices, target.positions,
                    source.shells, source.indices, source.uv, atlasSize, boundaryToleranceTexels, trace, allowPatch: true, refine: true, atlasNeighbours: atlasNeighbours);
                if (bevelRecovered > 0)
                {
                    result.shellsGeometryFallback += bevelRecovered;
                    UvtLog.Info($"[GroupedTransfer] Recovered {bevelRecovered} boundary bevel charts within their donor footprints.");
                }
                if (ForwardUvExactFamilyProjection.TryImprove(source.positions,source.uv,source.shells,
                    target.positions,target.indices,result.uv2,result.vertexToSourceShell,out var improved,out _))
                {
                    result.uv2 = improved;
                    UvtLog.Info("[GroupedTransfer] Exact selected-shell vertices recovered complete contact-free UVs without new cuts.");
                }
                return true;
            }
            catch (System.OperationCanceledException)
            {
                return false;
            }
        }

        static TransferResult TransferCore(
            Vector3[] srcVerts, int[] srcTris,
            Vector2[] srcUv0, Vector2[] srcUv2,
            Vector3[] srcNormals, string sourceMeshName,
            Vector3[] tVerts, Vector3[] tNormals,
            Vector2[] tUv0, int[] tgtTris,
            int vertCount, string targetMeshName,
            List<OverlapSourceHint> previousLodHints,
            List<CrossLodMatchHint> previousLodMatchHints,
            int sourceAtlasWidth, int sourceAtlasHeight, TransferMatchTrace trace,
            float boundaryToleranceTexels = UvTransferTolerance.BoundaryTexels, Vector2[] atlasNeighbours = null)
        {
            var result = new TransferResult { matchTrace = trace };
            float uv2OobMargin = ComputeUv2PixelMargin(sourceAtlasWidth, sourceAtlasHeight, 1.25f, 0.005f);
            float uv2BoundsTolerance = ComputeUv2PixelMargin(sourceAtlasWidth, sourceAtlasHeight, 2.5f, 0.01f);
            // The largest RMS residual of a source's UV0 → UV2 similarity for which its UV2 is
            // still that similarity of its UV0 rather than a reparameterization of it
            float similarityResidualTolerance = ComputeUv2PixelMargin(sourceAtlasWidth, sourceAtlasHeight, .5f, .001f);
            if (sourceAtlasWidth > 0 || sourceAtlasHeight > 0)
            {
                UvtLog.Verbose(UvtLog.Category.Match,
                    $"[GroupedTransfer] UV2 tolerances from atlas {sourceAtlasWidth}x{sourceAtlasHeight}: " +
                    $"oobMargin={uv2OobMargin:F6}, boundsTol={uv2BoundsTolerance:F6}");
            }

            if (srcUv0.Length != srcVerts.Length || srcUv2.Length != srcVerts.Length)
            { UvtLog.Error("[GroupedTransfer] Source has missing or incomplete UV0/UV2"); return result; }

            UvProgress.ReportFromBackground($"'{targetMeshName}' ← '{sourceMeshName}'");

            if (tUv0.Length == 0)
            { UvtLog.Error("[GroupedTransfer] Target missing UV0"); return result; }

            result.uv2 = new Vector2[vertCount];
            // A vertex no face uses has nothing to transfer; it is not a miss.
            result.verticesTotal = MeshGeometry.FaceVertexCount(tgtTris, vertCount);
            result.vertexToSourceShell = new int[vertCount];
            for (int i = 0; i < vertCount; i++) result.vertexToSourceShell[i] = -1;

            // ── Pre-compute source triangle data (3D + UV0 + UV2) ──
            int srcTriCount = srcTris.Length / 3;
            var triPosA = new Vector3[srcTriCount];
            var triPosB = new Vector3[srcTriCount];
            var triPosC = new Vector3[srcTriCount];
            var triUv0A = new Vector2[srcTriCount];
            var triUv0B = new Vector2[srcTriCount];
            var triUv0C = new Vector2[srcTriCount];
            var triUv2A = new Vector2[srcTriCount];
            var triUv2B = new Vector2[srcTriCount];
            var triUv2C = new Vector2[srcTriCount];

            for (int f = 0; f < srcTriCount; f++)
            {
                int i0 = srcTris[f * 3], i1 = srcTris[f * 3 + 1], i2 = srcTris[f * 3 + 2];
                triPosA[f] = srcVerts[i0]; triPosB[f] = srcVerts[i1]; triPosC[f] = srcVerts[i2];
                triUv0A[f] = srcUv0[i0];  triUv0B[f] = srcUv0[i1];  triUv0C[f] = srcUv0[i2];
                triUv2A[f] = srcUv2[i0];  triUv2B[f] = srcUv2[i1];  triUv2C[f] = srcUv2[i2];
            }

            // Pre-compute source triangle normals
            var triNormal = new Vector3[srcTriCount];
            for (int f = 0; f < srcTriCount; f++)
            {
                triNormal[f] = Vector3.Cross(triPosB[f] - triPosA[f], triPosC[f] - triPosA[f]).normalized;
            }

            // ── Phase 1: Extract shells ──
            UvProgress.ReportFromBackground($"'{targetMeshName}' · Phase 1 — extract shells");
            if (UvProgress.CancelRequested) return CancelTransfer(result);
            var srcShells = UvShellExtractor.Extract(srcUv0, srcTris);
            var tgtShells = UvShellExtractor.Extract(tUv0, tgtTris);

            // ── Phase 1a: Merge fragment shells ──
            // LOD simplification can split a source UV0 shell into fragments.
            // Detect target shells whose UV0 bbox is fully contained within the
            // same source shell and merge them into virtual shells to prevent
            // same-source conflicts in Phase 2b dedup.
            int fragMergeCount;
            bool[] tgtIsFragmentMerged;
            int[] tgtFragmentMergeSource;
            tgtShells = MergeFragmentShells(
                tgtShells, tUv0, tgtTris, tVerts,
                srcShells, srcUv0, srcTris, srcVerts,
                out fragMergeCount, out tgtIsFragmentMerged,
                out tgtFragmentMergeSource);
            if (fragMergeCount > 0)
                result.fragmentsMerged = fragMergeCount;

            // Build face → source shell lookup
            var faceToSrcShell = new int[srcTriCount];
            for (int si = 0; si < srcShells.Count; si++)
                foreach (int f in srcShells[si].faceIndices)
                    faceToSrcShell[f] = si;

            // Build face → target shell lookup (for overlap diagnostics)
            int tgtTriCount = tgtTris.Length / 3;
            result.faceToTargetShell = new int[tgtTriCount];
            for (int i = 0; i < tgtTriCount; i++) result.faceToTargetShell[i] = -1;
            for (int tsi = 0; tsi < tgtShells.Count; tsi++)
                foreach (int f in tgtShells[tsi].faceIndices)
                    result.faceToTargetShell[f] = tsi;

            // ── Spatial partitioning for overlapping UV0 shells ──
            var srcPartitions = SpatialPartitioner.PartitionShells(
                srcShells, srcUv0, srcTris, srcVerts);

            // Pre-detect ribbon shells in source (for Approach C)
            var srcIsRibbon = new bool[srcShells.Count];
            var srcRibbonAxis = new Vector3[srcShells.Count];
            var srcRibbonAxis2 = new Vector3[srcShells.Count];
            var srcRibbonCentroid = new Vector3[srcShells.Count];
            for (int si = 0; si < srcShells.Count; si++)
            {
                if (srcPartitions[si].hasOverlap)
                {
                    srcIsRibbon[si] = StripParameterization.IsRibbon(
                        srcShells[si], srcVerts, srcTris,
                        out srcRibbonAxis[si], out srcRibbonAxis2[si], out srcRibbonCentroid[si]);
                }
            }

            // Pre-build per-partition BVHs for source shells with overlap
            // partitionBvh[si][pi] = BVH containing only faces of partition pi
            var partitionBvh = new TriangleBvh2D[srcShells.Count][];
            for (int si = 0; si < srcShells.Count; si++)
            {
                var pr = srcPartitions[si];
                if (pr.hasOverlap && pr.partitionCount > 1)
                {
                    partitionBvh[si] = new TriangleBvh2D[pr.partitionCount];
                    for (int pi = 0; pi < pr.partitionCount; pi++)
                    {
                        var faces = SpatialPartitioner.GetPartitionFaces(srcShells[si], pr, pi);
                        if (faces.Length > 0)
                            partitionBvh[si][pi] = new TriangleBvh2D(triUv0A, triUv0B, triUv0C, faces);
                    }
                }
            }

            // Per-partition similarity transforms for overlapping shells
            // Each partition has a unique UV0→UV2 mapping, so we can compute
            // a clean transform that preserves aspect ratios (unlike per-vertex interp).
            var partitionXform = new SimilarityTransform[srcShells.Count][];
            for (int si = 0; si < srcShells.Count; si++)
            {
                var pr = srcPartitions[si];
                if (pr.hasOverlap && pr.partitionCount > 1)
                {
                    partitionXform[si] = new SimilarityTransform[pr.partitionCount];
                    for (int pi = 0; pi < pr.partitionCount; pi++)
                    {
                        var partFaces = SpatialPartitioner.GetPartitionFaces(srcShells[si], pr, pi);
                        if (partFaces.Length == 0) continue;
                        var partVertSet = new HashSet<int>();
                        foreach (int f in partFaces)
                        {
                            partVertSet.Add(srcTris[f * 3]);
                            partVertSet.Add(srcTris[f * 3 + 1]);
                            partVertSet.Add(srcTris[f * 3 + 2]);
                        }
                        var partVertArr = new int[partVertSet.Count];
                        partVertSet.CopyTo(partVertArr);

                        var partFaceList = new List<int>(partFaces);
                        float saUv0p = ComputeSignedArea(srcTris, srcUv0, partFaceList);
                        float saUv2p = ComputeSignedArea(srcTris, srcUv2, partFaceList);
                        bool mirroredP = saUv0p * saUv2p < 0f;

                        partitionXform[si][pi] = ComputeSimilarityTransform(
                            srcUv0, srcUv2, partVertArr, mirroredP);
                    }
                }
            }

            // ── Phase 1b: Precompute similarity transform per source shell ──
            UvProgress.ReportFromBackground($"'{targetMeshName}' · Phase 1b — transforms ({srcShells.Count} src)");
            if (UvProgress.CancelRequested) return CancelTransfer(result);
            var srcTransforms = new SimilarityTransform[srcShells.Count];
            if (trace != null) {
                trace.sourceTransformResiduals = new float[srcShells.Count];
                trace.sourceMirrored = new bool[srcShells.Count];
            }
            for (int si = 0; si < srcShells.Count; si++)
            {
                var sh = srcShells[si];
                var idxArr = new int[sh.vertexIndices.Count];
                sh.vertexIndices.CopyTo(idxArr, 0);

                // Detect mirrored: compare signed areas of UV0 and UV2
                float saUv0 = ComputeSignedArea(srcTris, srcUv0, sh.faceIndices);
                float saUv2 = ComputeSignedArea(srcTris, srcUv2, sh.faceIndices);
                bool mirrored = saUv0 * saUv2 < 0f;

                srcTransforms[si] = ComputeSimilarityTransform(srcUv0, srcUv2, idxArr, mirrored);
                if (trace != null) {
                    trace.sourceTransformResiduals[si] = srcTransforms[si].residual;
                    trace.sourceMirrored[si] = mirrored;
                }
            }

            // Compute 3D centroid + AABB for each source shell
            var srcCentroid3D = new Vector3[srcShells.Count];
            var srcAABBMin = new Vector3[srcShells.Count];
            var srcAABBMax = new Vector3[srcShells.Count];
            for (int si = 0; si < srcShells.Count; si++)
            {
                Vector3 sum = Vector3.zero; int n = 0;
                Vector3 bMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                Vector3 bMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
                foreach (int vi in srcShells[si].vertexIndices)
                {
                    if (vi < srcVerts.Length)
                    {
                        sum += srcVerts[vi]; n++;
                        bMin = Vector3.Min(bMin, srcVerts[vi]);
                        bMax = Vector3.Max(bMax, srcVerts[vi]);
                    }
                }
                srcCentroid3D[si] = n > 0 ? sum / n : Vector3.zero;
                srcAABBMin[si] = bMin;
                srcAABBMax[si] = bMax;
            }

            // Compute UV2 bounding box for each source shell (for xform OOB detection)
            var srcUv2Min = new Vector2[srcShells.Count];
            var srcUv2Max = new Vector2[srcShells.Count];
            for (int si = 0; si < srcShells.Count; si++)
            {
                Vector2 bMin2 = new Vector2(float.MaxValue, float.MaxValue);
                Vector2 bMax2 = new Vector2(float.MinValue, float.MinValue);
                foreach (int vi in srcShells[si].vertexIndices)
                {
                    if (vi < srcUv2.Length)
                    {
                        bMin2 = Vector2.Min(bMin2, srcUv2[vi]);
                        bMax2 = Vector2.Max(bMax2, srcUv2[vi]);
                    }
                }
                srcUv2Min[si] = bMin2;
                srcUv2Max[si] = bMax2;
            }

            // Precompute per-source-shell average face normal + total UV0 area
            var srcAvgNormal = new Vector3[srcShells.Count];
            var srcAreaNormal = new Vector3[srcShells.Count];
            var srcUv0Area = new float[srcShells.Count];
            for (int si = 0; si < srcShells.Count; si++)
            {
                Vector3 nSum = Vector3.zero;
                double areaSum = 0;
                foreach (int f in srcShells[si].faceIndices)
                {
                    nSum += triNormal[f];
                    float cross = (triUv0B[f].x - triUv0A[f].x) * (triUv0C[f].y - triUv0A[f].y)
                                - (triUv0C[f].x - triUv0A[f].x) * (triUv0B[f].y - triUv0A[f].y);
                    areaSum += Mathf.Abs(cross) * 0.5f;
                }
                srcAvgNormal[si] = nSum.sqrMagnitude > 1e-8f ? nSum.normalized : Vector3.up;
                srcAreaNormal[si] = ComputeShellAreaNormal(srcShells[si], srcTris, srcVerts);
                srcUv0Area[si] = (float)areaSum;
            }

            // ── Mesh-scale metrics for adaptive thresholds ──
            // The source's surface: a far vertex no face uses would widen every distance tolerance.
            var (srcBoundsMin, srcBoundsMax) = MeshGeometry.FaceBounds(srcVerts, srcTris);
            float meshDiagonal = (srcBoundsMax - srcBoundsMin).magnitude;

            // Average UV0 triangle edge length
            double totalEdgeLen = 0; int edgeCount = 0;
            for (int f = 0; f < srcTriCount; f++)
            {
                totalEdgeLen += (triUv0B[f] - triUv0A[f]).magnitude;
                totalEdgeLen += (triUv0C[f] - triUv0B[f]).magnitude;
                totalEdgeLen += (triUv0A[f] - triUv0C[f]).magnitude;
                edgeCount += 3;
            }
            float avgUv0Edge = edgeCount > 0 ? (float)(totalEdgeLen / edgeCount) : 0.01f;

            // ── Build BVH structures for accelerated lookups ──
            const int kMinFacesForShellBvh = 16;
            const float kNormalDotMin = 0.0f; // reject backfaces in UV0 lookups

            // Global UV0 2D BVH (for merged all-source transfer)
            var globalUv0Bvh = new TriangleBvh2D(triUv0A, triUv0B, triUv0C);

            // Per-source-shell UV0 2D BVH
            var shellUv0Bvh = new TriangleBvh2D[srcShells.Count];
            for (int si = 0; si < srcShells.Count; si++)
                if (srcShells[si].faceIndices.Count > kMinFacesForShellBvh)
                    shellUv0Bvh[si] = new TriangleBvh2D(triUv0A, triUv0B, triUv0C,
                                                          srcShells[si].faceIndices.ToArray());

            // Per-source-shell 3D BVH (for FindBestSourceShell)
            var shellBvh3D = new TriangleBvh[srcShells.Count];
            var shellBvh3DFaceMap = new int[srcShells.Count][];
            for (int si = 0; si < srcShells.Count; si++)
            {
                var faces = srcShells[si].faceIndices;
                if (faces.Count > kMinFacesForShellBvh || srcPartitions[si].hasOverlap)
                {
                    shellBvh3DFaceMap[si] = faces.ToArray();
                    int fn = faces.Count;
                    var sv = new Vector3[fn * 3];
                    var st = new int[fn * 3];
                    for (int i = 0; i < fn; i++)
                    {
                        int gf = faces[i];
                        sv[i * 3]     = triPosA[gf];
                        sv[i * 3 + 1] = triPosB[gf];
                        sv[i * 3 + 2] = triPosC[gf];
                        st[i * 3]     = i * 3;
                        st[i * 3 + 1] = i * 3 + 1;
                        st[i * 3 + 2] = i * 3 + 2;
                    }
                    shellBvh3D[si] = new TriangleBvh(sv, st);
                }
            }

            // Per-shell local face normals for 3D BVH normal-filtered queries
            // Used by overlap projection and clean-chart geometric fallbacks.
            var shellBvh3DFaceNormals = new Vector3[srcShells.Count][];
            for (int si = 0; si < srcShells.Count; si++)
            {
                if (shellBvh3D[si] != null)
                {
                    var faces = srcShells[si].faceIndices;
                    var localNormals = new Vector3[faces.Count];
                    for (int i = 0; i < faces.Count; i++)
                        localNormals[i] = triNormal[faces[i]];
                    shellBvh3DFaceNormals[si] = localNormals;
                }
            }

            bool OnlyAlternativeCoversUv0(UvShell target, int winner, int alternative)
                => tUv0.Length == tVerts.Length && AlternativeAloneCoversUv0(target, tgtTris, tUv0,
                    srcShells[winner].faceIndices, shellUv0Bvh[winner], srcShells[alternative].faceIndices,
                    shellUv0Bvh[alternative], triUv0A, triUv0B, triUv0C);
            System.Func<UvShell, int, int, bool> onlyAlternativeCoversUv0 = OnlyAlternativeCoversUv0;

            float kRayMaxDist = Mathf.Max(meshDiagonal * 0.1f, 0.01f);

            // Adaptive thresholds
            float kUv0BadThreshold = Mathf.Max(avgUv0Edge * avgUv0Edge, 0.001f);

            // Adaptive kMaxRetries based on overlap group size. The overlap detector is
            // quadratic, so never run it for attacker-controlled, highly fragmented meshes.
            bool scanOverlapGroups = srcShells.Count <= kMaxShellsForOverlapScan;
            var overlapGroups = scanOverlapGroups
                ? UvShellExtractor.FindOverlapGroups(srcShells)
                : new List<List<int>>();
            int maxOverlapGroupSize = 0;
            foreach (var group in overlapGroups)
                maxOverlapGroupSize = Mathf.Max(maxOverlapGroupSize, group.Count);
            int kMaxRetries = scanOverlapGroups
                ? Mathf.Clamp(maxOverlapGroupSize + 2, 5, srcShells.Count)
                : Mathf.Min(5, srcShells.Count);

            if (!scanOverlapGroups)
                UvtLog.Warn($"[GroupedTransfer] Skipping quadratic UV overlap scan for {srcShells.Count} source shells (limit {kMaxShellsForOverlapScan}).");

            // Build overlap group membership: srcShell → list of all group members
            var srcShellOverlapMembers = new List<int>[srcShells.Count];
            foreach (var group in overlapGroups)
                foreach (int si in group)
                    srcShellOverlapMembers[si] = group;

            UvtLog.Verbose($"[GroupedTransfer] Adaptive: meshDiag={meshDiagonal:F4}, " +
                $"avgUv0Edge={avgUv0Edge:F6}, " +
                $"uv0BadThresh={kUv0BadThreshold:F6}, maxRetries={kMaxRetries}, " +
                $"overlapGroups={overlapGroups.Count}(maxSize={maxOverlapGroupSize})");

            // ── Phase 2a: Match each target shell → best source shell ──
            UvProgress.ReportFromBackground($"'{targetMeshName}' · Phase 2a — match {tgtShells.Count} targets");
            if (UvProgress.CancelRequested) return CancelTransfer(result);
            result.targetShellToSourceShell = new int[tgtShells.Count];
            result.targetShellMethod = new int[tgtShells.Count]; // 0=interp, 1=xform, 2=merged
            result.targetShellCentroids = new Vector3[tgtShells.Count];
            result.targetShellMatchDistSqr = new float[tgtShells.Count];
            result.targetShellStatus = new ShellStatus[tgtShells.Count];
            result.targetShellIssues = new int[tgtShells.Count];

            var tgtChosenAvg3D = new float[tgtShells.Count];
            var tgtExactAreaProtected = new bool[tgtShells.Count];
            var tgtIsMerged = new bool[tgtShells.Count];
            var tgtForce3DFallback = new bool[tgtShells.Count];
            // Fragments sharing a source that folds over its own UV0: projected by 3D within it.
            var tgtFoldShare = new bool[tgtShells.Count];

            // Precompute per-target-shell average face normal + total UV0 area
            var tgtAvgNormal = new Vector3[tgtShells.Count];
            var tgtAreaNormal = new Vector3[tgtShells.Count];
            var tgtUv0Area = new float[tgtShells.Count];
            for (int tsi = 0; tsi < tgtShells.Count; tsi++)
            {
                Vector3 nSum = Vector3.zero;
                double areaSum = 0;
                foreach (int f in tgtShells[tsi].faceIndices)
                {
                    int i0 = tgtTris[f * 3], i1 = tgtTris[f * 3 + 1], i2 = tgtTris[f * 3 + 2];
                    if (i0 >= tVerts.Length || i1 >= tVerts.Length || i2 >= tVerts.Length) continue;
                    nSum += Vector3.Cross(tVerts[i1] - tVerts[i0], tVerts[i2] - tVerts[i0]).normalized;
                    if (i0 < tUv0.Length && i1 < tUv0.Length && i2 < tUv0.Length)
                    {
                        float cross = (tUv0[i1].x - tUv0[i0].x) * (tUv0[i2].y - tUv0[i0].y)
                                    - (tUv0[i2].x - tUv0[i0].x) * (tUv0[i1].y - tUv0[i0].y);
                        areaSum += Mathf.Abs(cross) * 0.5f;
                    }
                }
                tgtAvgNormal[tsi] = nSum.sqrMagnitude > 1e-8f ? nSum.normalized : Vector3.up;
                tgtAreaNormal[tsi] = ComputeShellAreaNormal(tgtShells[tsi], tgtTris, tVerts);
                tgtUv0Area[tsi] = (float)areaSum;
            }

            for (int i = 0; i < tgtShells.Count; i++)
            {
                result.targetShellToSourceShell[i] = -1;
                result.targetShellMethod[i] = -1;
                result.targetShellMatchDistSqr[i] = float.MaxValue;
                tgtChosenAvg3D[i] = float.MaxValue;
            }

            // Track which targets matched via cross-LOD hints (preserves them in dedup)
            var tgtHintMatched = new bool[tgtShells.Count];
            // The targets that took each source through a hint on this LOD. A target
            // overlapping one of them in UV0 does not take that source too: symmetric
            // copies with one UV0 would get identical UV2 at distinct 3D places.
            var hintClaimants = new Dictionary<int, List<int>>();

            for (int tsi = 0; tsi < tgtShells.Count; tsi++)
            {
                var tShell = tgtShells[tsi];

                var shellTrace = trace?.ForShell(tsi);

                // Compute target shell 3D centroid
                Vector3 tCentroid = Vector3.zero; int tN = 0;
                foreach (int vi in tShell.vertexIndices)
                {
                    if (vi < tVerts.Length) { tCentroid += tVerts[vi]; tN++; }
                }
                if (tN > 0) tCentroid /= tN;
                result.targetShellCentroids[tsi] = tCentroid;

                // Compute target shell UV0 centroid and bbox (for cross-LOD hint matching)
                Vector2 tUv0Centroid = Vector2.zero;
                Vector2 tUv0Min = new Vector2(float.MaxValue, float.MaxValue);
                Vector2 tUv0Max = new Vector2(float.MinValue, float.MinValue);
                int tUvN = 0;
                foreach (int f in tShell.faceIndices)
                {
                    if (f * 3 + 2 >= tgtTris.Length) continue;
                    int i0 = tgtTris[f * 3], i1 = tgtTris[f * 3 + 1], i2 = tgtTris[f * 3 + 2];
                    if (i0 < tUv0.Length && i1 < tUv0.Length && i2 < tUv0.Length)
                    {
                        tUv0Centroid += (tUv0[i0] + tUv0[i1] + tUv0[i2]) / 3f;
                        tUv0Min = Vector2.Min(tUv0Min, tUv0[i0]);
                        tUv0Min = Vector2.Min(tUv0Min, tUv0[i1]);
                        tUv0Min = Vector2.Min(tUv0Min, tUv0[i2]);
                        tUv0Max = Vector2.Max(tUv0Max, tUv0[i0]);
                        tUv0Max = Vector2.Max(tUv0Max, tUv0[i1]);
                        tUv0Max = Vector2.Max(tUv0Max, tUv0[i2]);
                        tUvN++;
                    }
                }
                if (tUvN > 0) tUv0Centroid /= tUvN;

                // Fragment-merged shells: force to their merge source instead of
                // searching by 3D centroid. The merge was identified by UV0 bbox
                // containment — using a different source breaks the merge logic.
                int chosenSrc;
                float chosenDistSq;
                float chosenAvg3D;
                if (tgtIsFragmentMerged != null && tgtIsFragmentMerged[tsi]
                    && tgtFragmentMergeSource != null && tgtFragmentMergeSource[tsi] >= 0)
                {
                    chosenSrc = tgtFragmentMergeSource[tsi];
                    chosenDistSq = (tCentroid - srcCentroid3D[chosenSrc]).sqrMagnitude;
                    chosenAvg3D = chosenDistSq; // approximate
                    if (shellTrace != null) shellTrace.initialReason = "UV0 fragment containment";
                    UvtLog.Info($"[GroupedTransfer] Phase2a: t{tsi} forced to merge source src{chosenSrc}");
                }
                else
                {
                    // ── Cross-LOD hint matching ──
                    // Heavily-simplified target shells (e.g. 2-face nail remnants on
                    // LOD2) may have 3D centroids collapsed onto an unrelated source
                    // (e.g. the panel they're attached to) while their UV0 still
                    // identifies the correct source (the nail). If the previous LOD
                    // matched a similar target to source X, use X here.
                    int hintedSrc = -1;
                    float hintedDistSq = 0f, hintedAvg3D = 0f;
                    if (previousLodMatchHints != null && previousLodMatchHints.Count > 0)
                    {
                        hintedSrc = FindCrossLodHintSource(
                            tCentroid, tUv0Centroid, tUv0Min, tUv0Max,
                            previousLodMatchHints,
                            srcShells.Count, meshDiagonal,
                            // A merged claimant is rescored and voted by 3D, and dedup does not
                            // count it: it holds no source against this target.
                            src => hintClaimants.TryGetValue(src, out var others) && others.Exists(other =>
                                !tgtIsMerged[other]
                                && CompareShellUvOverlap(tShell, tgtShells[other], tUv0, tgtTris) != ShellUvOverlap.None),
                            out hintedDistSq, out hintedAvg3D);
                    }

                    // Hints identify simplified features, but a previous LOD's
                    // bounding box is not evidence that its source covers this
                    // target. A decimated detail can move onto another surface
                    // while retaining its original UV0 feature. Reject a hint
                    // only when both 3D and UV0 interiors support the alternative.
                    tgtExactAreaProtected[tsi] = FindBestSourceShell(tShell, tVerts, srcShells, srcCentroid3D,
                        triPosA, triPosB, triPosC,
                        shellBvh3D, shellBvh3DFaceMap,
                        tCentroid, kMaxRetries, null, onlyAlternativeCoversUv0,
                        out chosenSrc, out chosenDistSq, out chosenAvg3D, out int uncoveredSource,
                        tgtAvgNormal[tsi], srcAvgNormal, shellTrace,
                        targetAreaNormal: tgtAreaNormal[tsi], sourceAreaNormals: srcAreaNormal,
                        exactSurfaceToleranceSq: meshDiagonal * meshDiagonal * 1e-10f, targetTriangles: tgtTris);
                    // A previous LOD's bounding box cannot restore the panel we just
                    // ruled out on this strip's actual UV0 triangles.
                    if (uncoveredSource >= 0 && hintedSrc == uncoveredSource) hintedSrc = -1;
                    if (uncoveredSource >= 0 && hintedSrc < 0 && shellTrace != null)
                        shellTrace.initialReason = "Facing source covers side strip in UV0";
                    if (hintedSrc >= 0 && chosenSrc >= 0 && hintedSrc != chosenSrc) {
                        float hintInterior = SampleInteriorSurfaceDistance(tShell, tgtTris, tVerts,
                            srcShells[hintedSrc].faceIndices, shellBvh3D[hintedSrc], triPosA, triPosB, triPosC);
                        float chosenInterior = SampleInteriorSurfaceDistance(tShell, tgtTris, tVerts,
                            srcShells[chosenSrc].faceIndices, shellBvh3D[chosenSrc], triPosA, triPosB, triPosC);
                        float hintUvInterior = SampleInteriorUv0Distance(tShell, tgtTris, tUv0,
                            srcShells[hintedSrc].faceIndices, shellUv0Bvh[hintedSrc], triUv0A, triUv0B, triUv0C);
                        float chosenUvInterior = SampleInteriorUv0Distance(tShell, tgtTris, tUv0,
                            srcShells[chosenSrc].faceIndices, shellUv0Bvh[chosenSrc], triUv0A, triUv0B, triUv0C);
                        TransferMatchTrace.RecordCandidate(shellTrace, "hint", hintedSrc, hintedDistSq, -1,
                            Vector3.Dot(tgtAvgNormal[tsi], srcAvgNormal[hintedSrc]), hintInterior, hintInterior, hintUvInterior);
                        bool opposedHint = Vector3.Dot(tgtAreaNormal[tsi], srcAreaNormal[hintedSrc]) < -.3f;
                        if (hintInterior > Mathf.Max(chosenInterior * 4f, meshDiagonal * meshDiagonal * 1e-10f)
                            && hintUvInterior > 1e-8f && (chosenUvInterior <= 1e-8f || opposedHint)) {
                            hintedSrc = -1;
                            if (shellTrace != null) shellTrace.initialReason = opposedHint
                                ? "Cross-LOD hint rejected: opposed surface without UV0 interior coverage"
                                : "Cross-LOD hint rejected by 3D and UV0 face-interior distance";
                        }
                    }
                    if (hintedSrc >= 0)
                    {
                        chosenSrc = hintedSrc;
                        chosenDistSq = hintedDistSq;
                        chosenAvg3D = hintedAvg3D;
                        tgtExactAreaProtected[tsi] = false;
                        tgtHintMatched[tsi] = true;
                        if (!hintClaimants.TryGetValue(hintedSrc, out var hintTakers))
                            hintClaimants[hintedSrc] = hintTakers = new List<int>();
                        hintTakers.Add(tsi);
                        UvtLog.Verbose($"[GroupedTransfer] t{tsi} hint-matched to src{chosenSrc} " +
                            $"(uv0=[{tUv0Min.x:F3},{tUv0Min.y:F3}]-[{tUv0Max.x:F3},{tUv0Max.y:F3}], " +
                            $"dist3D={hintedAvg3D:F4})");
                    }
                }

                if (shellTrace != null) {
                    shellTrace.initialSource = chosenSrc;
                    shellTrace.hintMatched = tgtHintMatched[tsi];
                    shellTrace.fragmentMerged = tgtIsFragmentMerged != null && tgtIsFragmentMerged[tsi];
                    if (shellTrace.initialReason == null) shellTrace.initialReason = shellTrace.hintMatched
                        ? "Cross-LOD hint" : "Sampled surface distance with normal penalty";
                }
                if (chosenSrc < 0) continue;

                result.targetShellToSourceShell[tsi] = chosenSrc;
                result.targetShellMatchDistSqr[tsi] = chosenDistSq;
                tgtChosenAvg3D[tsi] = chosenAvg3D;

                // Fragment-merged shells must stay merged: they combine tiling
                // copies with identical UV0, so single-source interp would produce
                // duplicate UV2 for each fragment part.
                if (tgtIsFragmentMerged != null && tgtIsFragmentMerged[tsi])
                {
                    tgtIsMerged[tsi] = true;
                }
                else
                {
                    // Detect merged shell via UV0 coverage (BVH + adaptive threshold)
                    tgtIsMerged[tsi] = DetectMergedShell(tShell, tUv0,
                        srcShells[chosenSrc].faceIndices, triUv0A, triUv0B, triUv0C,
                        shellUv0Bvh[chosenSrc], kUv0BadThreshold);
                }
            }

            // ── Phase 2a-cov: 3D coverage check (diagnostic only) ──
            // Coverage upgrade disabled: upgrading shells to merged changes their
            // transfer mode from interp to 3D voting, which produces different UV2
            // positions and causes visible UV2 jumps between LODs.
            // Keeping the computation for diagnostics only: it builds a whole-source BVH
            // and queries every target face, so it runs only when its log is shown.
            if (UvtLog.Current >= UvtLog.Level.Verbose && UvtLog.IsCategoryEnabled(UvtLog.Category.General))
            {
                float coverageMaxDist = Mathf.Max(meshDiagonal * 0.05f, 0.01f);
                float coverageMinDot = 0.5f; // ~60°

                var cov3D = CoverageSplitSolver.ComputeShellCoverage3D(
                    tgtShells, tVerts, tNormals, tgtTris,
                    srcShells, srcVerts, srcNormals, srcTris,
                    result.targetShellToSourceShell,
                    coverageMaxDist, coverageMinDot);

                // Log poor coverage shells for diagnostics, but do NOT upgrade to merged.
                for (int tsi = 0; tsi < cov3D.Length; tsi++)
                {
                    if (!tgtIsMerged[tsi] && cov3D[tsi] < 0.7f && cov3D[tsi] > 0f)
                        UvtLog.Verbose($"[CoverageSplit] Shell t{tsi}: 3D coverage " +
                            $"{cov3D[tsi]:P0} < 70% (not upgrading to merged)");
                }
            }

            // ── Phase 2a+: Rescore merged shells with multi-criteria matching ──
            RescoreMergedShells(
                tgtShells, srcShells,
                tVerts, tUv0, tgtTris,
                triUv0A, triUv0B, triUv0C,
                shellUv0Bvh, triPosA, triPosB, triPosC, shellBvh3D, srcCentroid3D,
                srcAvgNormal, srcUv0Area,
                tgtAvgNormal, tgtUv0Area,
                meshDiagonal, kUv0BadThreshold,
                tgtIsMerged,
                result.targetShellToSourceShell,
                result.targetShellMatchDistSqr,
                tgtChosenAvg3D,
                result.targetShellCentroids,
                tgtIsFragmentMerged);

            if (trace != null)
                for (int tsi = 0; tsi < tgtShells.Count; ++tsi) {
                    var shellTrace = trace.ForShell(tsi);
                    if (shellTrace != null) shellTrace.afterRescoreSource = result.targetShellToSourceShell[tsi];
                }

            // ── Phase 2b: Deduplicate — resolve same-source conflicts ──
            UvProgress.ReportFromBackground($"'{targetMeshName}' · Phase 2b — dedup");
            if (UvProgress.CancelRequested) return CancelTransfer(result);
            // When multiple non-merged target shells claim the same source shell
            // (common with overlapping/tiling UV0), keep the best match and
            // reassign others to different source shells at the same 3D location.
            // Hoisted: used by Phase 3 overlap guard for merged shells
            var claimed = new HashSet<int>();
            {
                // Pre-claim sources used by fragment-merged shells — these are
                // locked to their merge source and must not be taken by others.
                for (int tsi = 0; tsi < tgtShells.Count; tsi++)
                {
                    if (tgtIsFragmentMerged != null && tsi < tgtIsFragmentMerged.Length
                        && tgtIsFragmentMerged[tsi])
                    {
                        int src = result.targetShellToSourceShell[tsi];
                        if (src >= 0) claimed.Add(src);
                    }
                }

                // Build reverse map: source → list of non-merged target claimants.
                // Merged shells are excluded from dedup — they use 3D voting and
                // don't need a specific source. Including them would cause merged
                // shells to claim sources and evict non-merged shells, changing
                // their source assignments and causing UV2 position jumps between LODs.
                var srcClaimants = new Dictionary<int, List<(int tsi, float avg3D)>>();
                for (int tsi = 0; tsi < tgtShells.Count; tsi++)
                {
                    int src = result.targetShellToSourceShell[tsi];
                    if (src < 0 || tgtIsMerged[tsi]) continue; // skip unmatched & merged
                    // Fragment-merged shells must keep their original source —
                    // they were identified by UV0 bbox containment in that specific
                    // source. Reassigning breaks the merge and produces garbage UV2.
                    if (tgtIsFragmentMerged != null && tsi < tgtIsFragmentMerged.Length
                        && tgtIsFragmentMerged[tsi]) continue;
                    if (!srcClaimants.TryGetValue(src, out var list))
                    {
                        list = new List<(int, float)>();
                        srcClaimants[src] = list;
                    }
                    list.Add((tsi, tgtChosenAvg3D[tsi]));
                }

                // Identify conflicts and build claimed set
                var needsRematch = new List<int>();
                int dedupConflicts = 0;

                // Sort keys for deterministic iteration order
                var sortedSrcKeys = new List<int>(srcClaimants.Keys);
                sortedSrcKeys.Sort();
                foreach (int srcKey in sortedSrcKeys)
                {
                    var claimants = srcClaimants[srcKey];
                    bool preClaimed = claimed.Contains(srcKey); // pre-claimed by fragment-merged
                    claimed.Add(srcKey); // source is claimed regardless

                    if (preClaimed)
                    {
                        // Source already locked by fragment-merged shell — evict ALL
                        // non-merged claimants (they must find a different source)
                        foreach (var (tsi, _) in claimants)
                        {
                            needsRematch.Add(tsi);
                            dedupConflicts++;
                        }
                        continue;
                    }

                    if (claimants.Count <= 1) continue;

                    // Multiple targets claim same source. Check if they are
                    // non-overlapping UV0 fragments (LOD polygon deletion splits
                    // a shell into pieces that cover different UV0 sub-regions).
                    // If their UV0 triangles don't overlap, each can independently
                    // use standard UV0→UV2 interpolation from the same source —
                    // no conflict, no eviction needed.
                    bool hasUv0Overlap = false;
                    for (int i = 0; i < claimants.Count && !hasUv0Overlap; i++)
                    {
                        var shellA = tgtShells[claimants[i].tsi];
                        for (int j = i + 1; j < claimants.Count && !hasUv0Overlap; j++)
                        {
                            var shellB = tgtShells[claimants[j].tsi];
                            if (CompareShellUvOverlap(shellA, shellB, tUv0, tgtTris) != ShellUvOverlap.None)
                            {
                                hasUv0Overlap = true;
                            }
                        }
                    }

                    if (!hasUv0Overlap)
                    {
                        // Non-overlapping UV0 fragments sharing a source — allow all
                        // to stay. Each fragment covers a distinct UV0 sub-region,
                        // so standard interpolation produces correct UV2 per fragment.
                        UvtLog.Info($"[GroupedTransfer] Dedup: src{srcKey} has " +
                            $"{claimants.Count} non-overlapping UV0 fragments — allowing shared source");
                        continue;
                    }

                    // A source whose own UV0 folds over itself (cloth, a doubled surface)
                    // has fragments that overlap in UV0 just as its layers do. Evicting
                    // them sends them to unrelated sources as merged shells, which are
                    // rejected and left collapsed. They keep the source and take the
                    // merged path, constrained to it (a shared, overlapping source is a
                    // duplicate source), projected by 3D onto the nearest same-facing
                    // face of the whole source: UV0 cannot tell its folded layers apart,
                    // and a partition does not separate every fold.
                    if (srcPartitions[srcKey].hasOverlap && srcPartitions[srcKey].partitionCount > 1)
                    {
                        foreach (var c in claimants)
                        {
                            tgtIsMerged[c.tsi] = true;
                            tgtFoldShare[c.tsi] = true;
                            var foldTrace = trace?.ForShell(c.tsi);
                            if (foldTrace != null) foldTrace.dedupDecision = "Kept shared source: it folds over its own UV0";
                        }
                        UvtLog.Info($"[GroupedTransfer] Dedup: src{srcKey} folds over its own UV0 — " +
                            $"{claimants.Count} fragments overlapping in UV0 share it, projected by 3D");
                        continue;
                    }

                    // Targets overlapping in UV0 never share a source through hints
                    // (FindCrossLodHintSource), so there is no hint-only share to allow.

                    // Truly overlapping UV0 (tiling/symmetric) — evict as before.
                    // Non-merged shells get priority (they need the specific UV0→UV2
                    // mapping); merged shells use 3D voting and work with any source.
                    // Hint-matched shells get even higher priority — the previous
                    // LOD confirmed this source is correct for their UV0+3D region.
                    claimants.Sort((a, b) =>
                    {
                        bool aH = tgtHintMatched[a.tsi];
                        bool bH = tgtHintMatched[b.tsi];
                        if (aH != bH) return aH ? -1 : 1; // hint-matched first
                        bool aM = tgtIsMerged[a.tsi];
                        bool bM = tgtIsMerged[b.tsi];
                        if (aM != bM) return aM ? 1 : -1; // non-merged first
                        return a.avg3D.CompareTo(b.avg3D);
                    });
                    // Only a claimant overlapping one already kept is evicted: a fragment
                    // disjoint in UV0 from every kept one shares the source as above.
                    var kept = new List<int>();
                    foreach (var (tsi, _) in claimants)
                    {
                        if (kept.Exists(k => CompareShellUvOverlap(tgtShells[tsi], tgtShells[k], tUv0, tgtTris)
                                != ShellUvOverlap.None))
                        {
                            needsRematch.Add(tsi);
                            dedupConflicts++;
                        }
                        else kept.Add(tsi);
                    }
                }

                // Re-match evicted targets with exclusion of already-claimed sources
                if (needsRematch.Count > 0)
                {
                    // Adaptive iteration count: log2(conflicts), min 3, max 20
                    int dedupMaxIter = Mathf.Clamp(
                        Mathf.CeilToInt(Mathf.Log(needsRematch.Count + 1, 2)), 3, 20);
                    for (int iteration = 0; iteration < dedupMaxIter && needsRematch.Count > 0; iteration++)
                    {
                        var stillNeedsRematch = new List<int>();

                        foreach (int tsi in needsRematch)
                        {
                            var tShell = tgtShells[tsi];
                            int oldSrc = result.targetShellToSourceShell[tsi];
                            float oldDistSq = result.targetShellMatchDistSqr[tsi];
                            float oldAvg3D = tgtChosenAvg3D[tsi];

                            bool newAreaProtected = FindBestSourceShell(tShell, tVerts, srcShells, srcCentroid3D,
                                triPosA, triPosB, triPosC,
                                shellBvh3D, shellBvh3DFaceMap,
                                result.targetShellCentroids[tsi],
                                kMaxRetries * 3, claimed, onlyAlternativeCoversUv0,
                                out int newSrc, out float newDistSq, out float newAvg3D, out _,
                                tgtAvgNormal[tsi], srcAvgNormal, trace?.ForShell(tsi), "dedup",
                                targetAreaNormal: tgtAreaNormal[tsi], sourceAreaNormals: srcAreaNormal,
                                exactSurfaceToleranceSq: meshDiagonal * meshDiagonal * 1e-10f, targetTriangles: tgtTris);

                            if (newSrc >= 0)
                            {
                                // Guard against catastrophic 3D-distance degradation.
                                // Tiny shells (e.g. 2-face symmetric copies) with a perfect
                                // original match (avg3D ≈ 0) can get reassigned to a far
                                // source in the overlap group when their original source is
                                // claimed. The resulting merged+3D transfer produces
                                // degenerate UV2 (bbox collapsed to a point) → REJECTED.
                                // In that case, keep the original (claimed) source — sharing
                                // it with another target yields valid UV2 via interpolation,
                                // which is always better than degenerate UV2.
                                const float kCatastrophicAbsDist = 0.05f;
                                const float kCatastrophicFactor = 100f;
                                bool catastrophicDegradation =
                                    oldSrc >= 0
                                    && newAvg3D > kCatastrophicAbsDist
                                    && newAvg3D > oldAvg3D * kCatastrophicFactor;

                                if (catastrophicDegradation)
                                {
                                    var dedupTrace = trace?.ForShell(tsi);
                                    if (dedupTrace != null) dedupTrace.dedupDecision = "Kept shared source: alternative surface distance catastrophically worse";
                                    UvtLog.Info($"[GroupedTransfer] Dedup: t{tsi} keeping src{oldSrc} " +
                                        $"(avg3D={oldAvg3D:F4} — new src{newSrc} avg3D={newAvg3D:F4} " +
                                        $"catastrophically worse, sharing source preferred)");
                                    // Target keeps oldSrc (already in claimed). Transfer will
                                    // use interpolation from that good match; multiple targets
                                    // sharing the same source produce valid overlapping UV2.
                                    continue;
                                }

                                // Re-check merged status with new source (BVH + adaptive threshold)
                                tgtExactAreaProtected[tsi] = newAreaProtected;
                                var acceptedDedupTrace = trace?.ForShell(tsi);
                                if (acceptedDedupTrace != null) {
                                    acceptedDedupTrace.dedupReassigned = newSrc != oldSrc;
                                    acceptedDedupTrace.dedupDecision = "Reassigned to an unclaimed source";
                                }
                                bool newIsMerged = DetectMergedShell(tShell, tUv0,
                                    srcShells[newSrc].faceIndices, triUv0A, triUv0B, triUv0C,
                                    shellUv0Bvh[newSrc], kUv0BadThreshold);

                                bool wasMerged = tgtIsMerged[tsi];

                                // If reassignment would make a non-merged shell become merged,
                                // check if the new source is in the same overlap group:
                                // if so, accept the reassignment — each overlap group member
                                // has its own UV2 region, so merged transfer will work correctly.
                                // Only fall back to merged+3D for sources outside overlap groups.
                                bool newSrcInOverlapGroup = oldSrc >= 0
                                    && srcShellOverlapMembers[oldSrc] != null
                                    && srcShellOverlapMembers[newSrc] != null
                                    && srcShellOverlapMembers[oldSrc] == srcShellOverlapMembers[newSrc];

                                if (newIsMerged && !wasMerged && oldSrc >= 0 && !newSrcInOverlapGroup)
                                {
                                    // Use the new (unclaimed) source instead of the
                                    // conflicting old one — merged+3D works from any source.
                                    UvtLog.Info($"[GroupedTransfer] Dedup: t{tsi} → merged+3D " +
                                        $"(src{oldSrc}→src{newSrc}, forced merged)");
                                    result.targetShellToSourceShell[tsi] = newSrc;
                                    result.targetShellMatchDistSqr[tsi] = newDistSq;
                                    tgtChosenAvg3D[tsi] = newAvg3D;
                                    claimed.Add(newSrc);
                                    tgtIsMerged[tsi] = true;
                                    tgtForce3DFallback[tsi] = true;
                                }
                                else if (newIsMerged && !wasMerged && oldSrc >= 0 && newSrcInOverlapGroup)
                                {
                                    // Accept reassignment within overlap group — different
                                    // UV2 region, partition-aware transfer handles it.
                                    UvtLog.Info($"[GroupedTransfer] Dedup: t{tsi} " +
                                        $"reassigned src{oldSrc}→src{newSrc} " +
                                        $"(overlap group, accepted merged)");
                                    result.targetShellToSourceShell[tsi] = newSrc;
                                    result.targetShellMatchDistSqr[tsi] = newDistSq;
                                    tgtChosenAvg3D[tsi] = newAvg3D;
                                    claimed.Add(newSrc);
                                    tgtIsMerged[tsi] = true;
                                }
                                else
                                {
                                    bool isFragMergedLog = tgtIsFragmentMerged != null
                                        && tsi < tgtIsFragmentMerged.Length
                                        && tgtIsFragmentMerged[tsi];
                                    if (wasMerged)
                                        UvtLog.Info($"[GroupedTransfer] Dedup: merged t{tsi} " +
                                            $"reassigned src{oldSrc}→src{newSrc} " +
                                            $"(merged={isFragMergedLog || newIsMerged}" +
                                            (isFragMergedLog ? ", fragMerged" : "") + ")");
                                    result.targetShellToSourceShell[tsi] = newSrc;
                                    result.targetShellMatchDistSqr[tsi] = newDistSq;
                                    tgtChosenAvg3D[tsi] = newAvg3D;
                                    claimed.Add(newSrc);
                                    // Preserve merged status for fragment-merged shells:
                                    // they need per-face voting regardless of UV0 coverage
                                    bool isFragMerged = tgtIsFragmentMerged != null
                                        && tsi < tgtIsFragmentMerged.Length
                                        && tgtIsFragmentMerged[tsi];
                                    tgtIsMerged[tsi] = isFragMerged || newIsMerged;
                                }
                            }
                            else
                            {
                                stillNeedsRematch.Add(tsi);
                            }
                        }

                        needsRematch = stillNeedsRematch;
                    }

                    // Any remaining unmatched — try spreading across overlap group
                    // before falling back to forced merged on original (duplicate) source.
                    int spreadCount = 0;
                    if (needsRematch.Count > 0)
                    {
                        // Count how many targets currently use each source
                        var srcUsage = new Dictionary<int, int>();
                        for (int tsi2 = 0; tsi2 < tgtShells.Count; tsi2++)
                        {
                            int s = result.targetShellToSourceShell[tsi2];
                            if (s >= 0)
                            {
                                srcUsage.TryGetValue(s, out int cnt);
                                srcUsage[s] = cnt + 1;
                            }
                        }

                        var stillUnresolved = new List<int>();
                        foreach (int tsi in needsRematch)
                        {
                            int curSrc = result.targetShellToSourceShell[tsi];
                            if (curSrc < 0 || srcShellOverlapMembers[curSrc] == null)
                            {
                                stillUnresolved.Add(tsi);
                                continue;
                            }

                            // Find overlap group member with minimum usage
                            var group = srcShellOverlapMembers[curSrc];
                            int bestAlt = -1;
                            int bestUsage = int.MaxValue;
                            float bestDist = float.MaxValue;
                            Vector3 tCent = result.targetShellCentroids[tsi];
                            foreach (int gsi in group)
                            {
                                int usage = 0;
                                srcUsage.TryGetValue(gsi, out usage);
                                float dist = (tCent - srcCentroid3D[gsi]).sqrMagnitude;
                                // Prefer lower usage, then closer distance
                                if (usage < bestUsage || (usage == bestUsage && dist < bestDist))
                                {
                                    bestAlt = gsi;
                                    bestUsage = usage;
                                    bestDist = dist;
                                }
                            }

                            if (bestAlt >= 0 && bestAlt != curSrc)
                            {
                                UvtLog.Info($"[GroupedTransfer] Dedup spread: t{tsi} " +
                                    $"src{curSrc}→src{bestAlt} (usage {bestUsage}, overlap group)");
                                // Update usage counts
                                srcUsage.TryGetValue(curSrc, out int oldCnt);
                                srcUsage[curSrc] = Mathf.Max(0, oldCnt - 1);
                                srcUsage.TryGetValue(bestAlt, out int newCnt);
                                srcUsage[bestAlt] = newCnt + 1;

                                result.targetShellToSourceShell[tsi] = bestAlt;
                                result.targetShellMatchDistSqr[tsi] = bestDist;
                                claimed.Add(bestAlt);
                                tgtIsMerged[tsi] = true;
                                spreadCount++;
                            }
                            else
                            {
                                stillUnresolved.Add(tsi);
                            }
                        }
                        needsRematch = stillUnresolved;
                    }

                    // Any truly remaining unmatched — try to find an unclaimed
                    // source to avoid same-source duplicates, then force merged.
                    foreach (int tsi in needsRematch)
                    {
                        Vector3 tCent = result.targetShellCentroids[tsi];
                        int bestUnclaimed = -1;
                        float bestDist = float.MaxValue;
                        for (int s = 0; s < srcShells.Count; s++)
                        {
                            if (claimed.Contains(s)) continue;
                            float d = (tCent - srcCentroid3D[s]).sqrMagnitude;
                            if (d < bestDist) { bestUnclaimed = s; bestDist = d; }
                        }
                        if (bestUnclaimed >= 0)
                        {
                            int oldSrc2 = result.targetShellToSourceShell[tsi];
                            UvtLog.Info($"[GroupedTransfer] Dedup forced-merged: t{tsi} " +
                                $"src{oldSrc2}→src{bestUnclaimed} (unclaimed)");
                            result.targetShellToSourceShell[tsi] = bestUnclaimed;
                            result.targetShellMatchDistSqr[tsi] = bestDist;
                            claimed.Add(bestUnclaimed);
                        }
                        tgtIsMerged[tsi] = true;
                    }

                    result.dedupConflicts = dedupConflicts;
                    if (dedupConflicts > 0)
                        UvtLog.Info($"[GroupedTransfer] Dedup: {dedupConflicts} same-source conflicts, " +
                            $"{spreadCount} spread, {needsRematch.Count} forced merged");
                }
            }

            // Post-dedup diagnostic: check for remaining same-source duplicates.
            // Distinguish allowed shared-source fragments (non-overlapping UV0)
            // from true duplicates (overlapping UV0 — tiling/symmetric).
            // Only true duplicates go into duplicateSources for Phase 3 constraint.
            //
            // Also build fragment-restricted face lists and BVHs for shared sources
            // with non-overlapping UV0 fragments. This prevents cross-fragment
            // interpolation where a target vertex's UV0 is geometrically closer to
            // the wrong fragment's faces, causing UV2 to jump to the wrong region.
            var fragmentRestrictedFaces = new Dictionary<int, List<int>>();
            var fragmentRestrictedBvh = new Dictionary<int, TriangleBvh2D>();
            var duplicateSources = new HashSet<int>();
            var sharedSources = new HashSet<int>();
            var exactSourceVertices = new Dictionary<(Vector3 position, Vector2 uv0), Vector2>[srcShells.Count];
            {
                var srcToTargets = new Dictionary<int, List<int>>();
                for (int tsi = 0; tsi < tgtShells.Count; tsi++)
                {
                    int src = result.targetShellToSourceShell[tsi];
                    if (src < 0) continue;
                    if (!srcToTargets.TryGetValue(src, out var list))
                    {
                        list = new List<int>();
                        srcToTargets[src] = list;
                    }
                    list.Add(tsi);
                }
                foreach (var kv in srcToTargets)
                {
                    if (kv.Value.Count <= 1) continue;
                    sharedSources.Add(kv.Key);

                    // AABB intersections are candidates, not evidence of stacked triangles.
                    var overlap = ShellUvOverlap.None;
                    for (int i = 0; i < kv.Value.Count && overlap != ShellUvOverlap.Confirmed; i++)
                    {
                        var sA = tgtShells[kv.Value[i]];
                        for (int j = i + 1; j < kv.Value.Count && overlap != ShellUvOverlap.Confirmed; j++)
                        {
                            var sB = tgtShells[kv.Value[j]];
                            var pairOverlap = CompareShellUvOverlap(sA, sB, tUv0, tgtTris);
                            if (pairOverlap != ShellUvOverlap.None) overlap = pairOverlap;
                        }
                    }

                    var labels = new List<string>();
                    foreach (int tsi in kv.Value)
                        labels.Add($"t{tsi}(merged={tgtIsMerged[tsi]})");

                    if (overlap != ShellUvOverlap.None)
                    {
                        // A witnessed overlap or an incomplete scan constrains Phase 3.
                        duplicateSources.Add(kv.Key);
                        string diagnostic = overlap == ShellUvOverlap.Confirmed
                            ? "POST-DEDUP DUPLICATE" : "POST-DEDUP overlap check incomplete";
                        UvtLog.Warn($"[GroupedTransfer] {diagnostic}: src{kv.Key} claimed by {string.Join(", ", labels)}");
                    }
                    else
                    {
                        // Non-overlapping UV0 fragments sharing a source — expected
                        UvtLog.Info($"[GroupedTransfer] Shared source (fragments): src{kv.Key} " +
                            $"used by {string.Join(", ", labels)} — non-overlapping UV0, OK");

                        // Build restricted face lists/BVHs so each target only searches
                        // within its own UV0 sub-region of the shared source.
                        // Without this, BVH FindNearest may return a triangle from the
                        // wrong fragment, causing UV2 to jump to the wrong region.
                        var allFaces = srcShells[kv.Key].faceIndices;
                        foreach (int tsi2 in kv.Value)
                        {
                            var ts = tgtShells[tsi2];
                            Vector2 sz = ts.boundsMax - ts.boundsMin;
                            Vector2 pad = new Vector2(
                                Mathf.Max(sz.x * 0.15f, 0.002f),
                                Mathf.Max(sz.y * 0.15f, 0.002f));
                            Vector2 aMin = ts.boundsMin - pad;
                            Vector2 aMax = ts.boundsMax + pad;

                            var restricted = new List<int>();
                            foreach (int f in allFaces)
                            {
                                Vector2 fa = triUv0A[f], fb = triUv0B[f], fc = triUv0C[f];
                                Vector2 fMin = Vector2.Min(fa, Vector2.Min(fb, fc));
                                Vector2 fMax = Vector2.Max(fa, Vector2.Max(fb, fc));
                                if (fMin.x <= aMax.x && fMax.x >= aMin.x &&
                                    fMin.y <= aMax.y && fMax.y >= aMin.y)
                                    restricted.Add(f);
                            }

                            if (restricted.Count > 0 && restricted.Count < allFaces.Count)
                            {
                                fragmentRestrictedFaces[tsi2] = restricted;
                                if (restricted.Count >= kMinFacesForShellBvh)
                                    fragmentRestrictedBvh[tsi2] = new TriangleBvh2D(
                                        triUv0A, triUv0B, triUv0C, restricted.ToArray());
                            }
                        }
                    }
                }
            }

            // Log all target→source assignments for diagnostics
            {
                var sb = new System.Text.StringBuilder();
                sb.Append("[GroupedTransfer] Assignments:");
                for (int tsi = 0; tsi < tgtShells.Count; tsi++)
                {
                    int src = result.targetShellToSourceShell[tsi];
                    sb.Append($" t{tsi}→src{src}");
                    if (tgtIsMerged[tsi]) sb.Append("(M)");
                    if (tgtForce3DFallback[tsi]) sb.Append("(3D)");
                }
                UvtLog.Info(sb.ToString());
            }

            // Log overlap group assignment summary
            if (overlapGroups.Count > 0)
            {
                foreach (var group in overlapGroups)
                {
                    // Count how many unique sources in this group are claimed by targets
                    var groupSrcUsed = new HashSet<int>();
                    int groupTargets = 0;
                    for (int tsi = 0; tsi < tgtShells.Count; tsi++)
                    {
                        int src = result.targetShellToSourceShell[tsi];
                        if (src >= 0 && group.Contains(src))
                        {
                            groupSrcUsed.Add(src);
                            groupTargets++;
                        }
                    }
                    if (groupTargets > 0)
                        UvtLog.Info($"[GroupedTransfer] Overlap group [{string.Join(",", group)}]: " +
                            $"{groupTargets} targets → {groupSrcUsed.Count}/{group.Count} unique sources");
                }
            }

            // ── Phase 3: Transfer UV2 using final source assignments ──
            if (trace != null)
                for (int tsi = 0; tsi < tgtShells.Count; ++tsi) {
                    var shellTrace = trace.ForShell(tsi);
                    if (shellTrace != null) shellTrace.afterDedupSource = result.targetShellToSourceShell[tsi];
                }
            UvProgress.ReportFromBackground($"'{targetMeshName}' · Phase 3 — transfer {vertCount} verts");
            if (UvProgress.CancelRequested) return CancelTransfer(result);
            // Verbose: dump per-shell matching for diagnostics
            for (int tsi = 0; tsi < tgtShells.Count; tsi++)
            {
                int src = result.targetShellToSourceShell[tsi];
                string method = tgtIsMerged[tsi] ? "merged" : "interp";
                int tFaces = tgtShells[tsi].faceIndices.Count;
                int tVtx = tgtShells[tsi].vertexIndices.Count;
                float avg3D = tgtChosenAvg3D[tsi];
                string srcInfo = src >= 0 ? $"src{src}({srcShells[src].faceIndices.Count}f)" : "none";
                UvtLog.Verbose($"[GroupedTransfer]   t{tsi}({tFaces}f,{tVtx}v) → {srcInfo} [{method}] avg3D={avg3D:F6}");
            }

            int transferred = 0;
            int shellsMatched = 0;
            int shellsTransform = 0, shellsInterpolation = 0, shellsMerged = 0;
            var sourceAtlas = UvAtlasDiagnostics.Measure(new RemeshNative.Geometry {
                uv = srcUv2, indices = srcTris, charts = new int[srcUv2.Length]
            }, System.Threading.CancellationToken.None, comparisonBudget: 200000);
            bool sourceAtlasRecoveryAllowed = sourceAtlas.complete && sourceAtlas.pairs == 0
                && sourceAtlas.invalidFaces == 0 && sourceAtlas.degenerateFaces == 0
                && sourceAtlas.outOfBoundsVertices == 0;
            if (trace != null) trace.sourceAtlasRecoveryAllowed = sourceAtlasRecoveryAllowed;

            // Track UV2 AABBs of placed force3D shells to prevent mutual overlap
            var force3DUsedRegions = new List<(Vector2 min, Vector2 max)>();
            // UV2 bounds of merged shells written from the all-source pass, small-shell rescues
            // included: their UV2 may lie away from the source they record
            var allSourceRegions = new List<(Vector2 min, Vector2 max)>();
            // UV2 bounds of shells placed where no source's UV2 lies (small-shell rescues,
            // unclamped similarities), which every later all-source candidate avoids
            var outsideSourceRegions = new List<(Vector2 min, Vector2 max)>();
            // The worst stretch of each source chart's own UV2, measured when first needed
            var sourceWorstStretch = new double[srcShells.Count];
            for (int si = 0; si < sourceWorstStretch.Length; si++) sourceWorstStretch[si] = -1;
            double SourceWorstStretch(int source)
            {
                if (sourceWorstStretch[source] < 0)
                    sourceWorstStretch[source] = WorstStretch(srcShells[source].faceIndices, srcTris, srcVerts, vertex => srcUv2[vertex]);
                return sourceWorstStretch[source];
            }
            // Shells that took the unclamped similarity, with the layout each had without it
            var unclampedFallbacks = new Dictionary<int, (Dictionary<int, Vector2> uv2, int issues,
                bool transform, bool aligned, bool geometric)>();

            // Track which source shells are already claimed by overlap group targets.
            // Prevents multiple targets from mapping to the same source, which causes
            // UV2 overlap (same-src) artifacts. Includes both interp and merged claims.
            var overlapClaimedSources = new HashSet<int>();


            for (int tsi = 0; tsi < tgtShells.Count; tsi++)
            {
                var tShell = tgtShells[tsi];
                int chosenSrc = result.targetShellToSourceShell[tsi];

                // Skip unmatched non-merged shells
                if (chosenSrc < 0 && !tgtIsMerged[tsi]) continue;

                shellsMatched++;
                var srcFacesChosen = chosenSrc >= 0 ? srcShells[chosenSrc].faceIndices : null;

                // Use fragment-restricted faces when this target shares a source
                // with non-overlapping UV0 fragments (prevents cross-fragment UV2 bleed)
                if (fragmentRestrictedFaces.TryGetValue(tsi, out var rFaces))
                    srcFacesChosen = rFaces;

                Dictionary<int, Vector2> chosenUv2;

                // ── Unified overlap transfer for overlapping UV0 shells ──
                // Only for MERGED shells — non-merged shells use standard interp/xform
                // which stays within source UV2 convex hull and works better for normal geometry.
                bool isFragMergedShell = tgtIsFragmentMerged != null
                    && tsi < tgtIsFragmentMerged.Length
                    && tgtIsFragmentMerged[tsi];
                if (tgtIsMerged[tsi] && chosenSrc >= 0 && srcShellOverlapMembers[chosenSrc] != null)
                {
                    // Fragment-merged shells OR duplicate-source shells: restrict to
                    // ONLY their merge source. Fragment-merged need partition-aware
                    // candidate generation but must not try other group members.
                    // Duplicate-source shells share their source with a non-merged
                    // sibling — trying other group members risks mixing UV2 regions
                    // and creating cross-shell stretching artifacts.
                    bool isDuplicateSrc = duplicateSources.Contains(chosenSrc);
                    var groupMembers = (isFragMergedShell || isDuplicateSrc)
                        ? new List<int> { chosenSrc }
                        : srcShellOverlapMembers[chosenSrc];

                    Dictionary<int, Vector2> bestOverlapUv2 = null;
                    int bestOverlapIssues = int.MaxValue;
                    int bestOverlapCoverage = -1;
                    int bestOverlapSrc = chosenSrc;
                    string bestOverlapMethod = "";
                    float bestOverlapCentroidDistSq = float.MaxValue;

                    // Target 3D centroid for distance-based source selection
                    Vector3 tgtCentroid = result.targetShellCentroids[tsi];

                    // Compute target 3D area for area-ratio comparison
                    float tgt3DArea = 0f;
                    foreach (int tfi in tShell.faceIndices)
                    {
                        int ti0 = tgtTris[tfi * 3], ti1 = tgtTris[tfi * 3 + 1], ti2 = tgtTris[tfi * 3 + 2];
                        if (ti0 >= tVerts.Length || ti1 >= tVerts.Length || ti2 >= tVerts.Length) continue;
                        tgt3DArea += Vector3.Cross(tVerts[ti1] - tVerts[ti0], tVerts[ti2] - tVerts[ti0]).magnitude;
                    }
                    tgt3DArea *= 0.5f;

                    // Precompute source 3D area + centroid distance for each group member
                    var srcGroupArea = new float[srcShells.Count];
                    var srcGroupDistSq = new float[srcShells.Count];
                    foreach (int si in groupMembers)
                    {
                        float area = 0f;
                        foreach (int sfi in srcShells[si].faceIndices)
                        {
                            int s0 = srcTris[sfi * 3], s1 = srcTris[sfi * 3 + 1], s2 = srcTris[sfi * 3 + 2];
                            if (s0 >= srcVerts.Length || s1 >= srcVerts.Length || s2 >= srcVerts.Length) continue;
                            area += Vector3.Cross(srcVerts[s1] - srcVerts[s0], srcVerts[s2] - srcVerts[s0]).magnitude;
                        }
                        srcGroupArea[si] = area * 0.5f;
                        srcGroupDistSq[si] = (srcCentroid3D[si] - tgtCentroid).sqrMagnitude;
                    }

                    // ── Pre-pass: 3D face-proximity voting with normal alignment ──
                    // For each target face centroid, find the nearest source face centroid
                    // (across all overlap group members) with aligned normal. Vote for that
                    // source. The source with the most votes is the physically correct one.
                    // This is deterministic across LODs because source faces are fixed.
                    // Also record per-face source for composite UV2 building.
                    var srcVoteCount = new int[srcShells.Count];
                    int totalVotes = 0;
                    var perFaceVoteSrc = new Dictionary<int, int>(); // faceIndex → sourceIndex

                    foreach (int tfi in tShell.faceIndices)
                    {
                        int ti0 = tgtTris[tfi * 3], ti1 = tgtTris[tfi * 3 + 1], ti2 = tgtTris[tfi * 3 + 2];
                        if (ti0 >= tVerts.Length || ti1 >= tVerts.Length || ti2 >= tVerts.Length) continue;

                        Vector3 tFC = (tVerts[ti0] + tVerts[ti1] + tVerts[ti2]) / 3f;
                        Vector3 tFN = Vector3.Cross(tVerts[ti1] - tVerts[ti0], tVerts[ti2] - tVerts[ti0]);
                        if (tFN.sqrMagnitude < 1e-12f) continue;
                        tFN.Normalize();

                        float bestDistSq = float.MaxValue;
                        int bestSrc = -1;

                        foreach (int si in groupMembers)
                        {
                            foreach (int sfi in srcShells[si].faceIndices)
                            {
                                int s0 = srcTris[sfi * 3], s1 = srcTris[sfi * 3 + 1], s2 = srcTris[sfi * 3 + 2];
                                if (s0 >= srcVerts.Length || s1 >= srcVerts.Length || s2 >= srcVerts.Length) continue;

                                Vector3 sFC = (srcVerts[s0] + srcVerts[s1] + srcVerts[s2]) / 3f;
                                float dSq = (tFC - sFC).sqrMagnitude;
                                if (dSq >= bestDistSq) continue;

                                Vector3 sFN = Vector3.Cross(srcVerts[s1] - srcVerts[s0], srcVerts[s2] - srcVerts[s0]);
                                if (sFN.sqrMagnitude < 1e-12f) continue;
                                sFN.Normalize();

                                // Skip backfacing: only match faces pointing in a similar direction
                                if (Vector3.Dot(tFN, sFN) < 0.3f) continue;

                                bestDistSq = dSq;
                                bestSrc = si;
                            }
                        }

                        if (bestSrc >= 0)
                        {
                            srcVoteCount[bestSrc]++;
                            totalVotes++;
                            perFaceVoteSrc[tfi] = bestSrc;
                        }
                    }

                    // Find vote winner — deterministic tie-breaking by 3D centroid
                    // distance ensures stable results across LODs even when vote
                    // counts are identical (common for thin belts/straps).
                    int voteSrc = -1;
                    int voteCount = 0;
                    float voteWinnerDistSq = float.MaxValue;
                    foreach (int si in groupMembers)
                    {
                        int votes = srcVoteCount[si];
                        if (votes < voteCount) continue;
                        float dSq = (srcCentroid3D[si] - tgtCentroid).sqrMagnitude;
                        if (votes > voteCount || dSq < voteWinnerDistSq)
                        {
                            voteCount = votes;
                            voteSrc = si;
                            voteWinnerDistSq = dSq;
                        }
                    }

                    // Check for cross-LOD hint: find nearest previous-LOD merged shell
                    // and prefer its source for consistent cross-LOD appearance.
                    int hintSrc = -1;
                    if (previousLodHints != null && previousLodHints.Count > 0)
                    {
                        float bestHintDistSq = float.MaxValue;
                        foreach (var hint in previousLodHints)
                        {
                            if (!groupMembers.Contains(hint.sourceShellIndex)) continue;
                            float d = (tgtCentroid - hint.centroid3D).sqrMagnitude;
                            if (d < bestHintDistSq)
                            {
                                bestHintDistSq = d;
                                hintSrc = hint.sourceShellIndex;
                            }
                        }
                    }

                    // Collect valid UV2 candidates from all group members.
                    // Each source produces UV2 for the target vertices via its own UV0→UV2 mapping.
                    var validCandidates = new Dictionary<int, OverlapCandidate>();
                    // A fold-share fragment's own UV0: a transform keeps its defects, no more.
                    Dictionary<int, Vector2> ownUv0 = null;
                    if (tgtFoldShare[tsi])
                    {
                        ownUv0 = new Dictionary<int, Vector2>();
                        foreach (int vi in tShell.vertexIndices)
                            if (vi < tUv0.Length) ownUv0[vi] = tUv0[vi];
                    }

                    foreach (int si in groupMembers)
                    {
                        var allCandidates = GenerateOverlapCandidates(
                            tShell, si,
                            tVerts, tNormals, tUv0,
                            srcShells, srcVerts, srcUv0, srcUv2, srcTris,
                            triUv0A, triUv0B, triUv0C,
                            triUv2A, triUv2B, triUv2C, triNormal,
                            shellBvh3D[si], shellBvh3DFaceMap[si], shellBvh3DFaceNormals[si],
                            partitionBvh[si],
                            srcPartitions[si],
                            partitionXform[si],
                            srcTransforms[si],
                            srcIsRibbon[si], srcRibbonAxis[si], srcRibbonAxis2[si], srcRibbonCentroid[si],
                            srcUv2Min, srcUv2Max, groupMembers,
                            kRayMaxDist, uv2BoundsTolerance);

                        var best = SelectBestCandidate(allCandidates, tShell, tgtTris, tVerts, sourceAtlasRecoveryAllowed,
                            preferTransform: tgtFoldShare[tsi], ownUv0: ownUv0);
                        if (best.HasValue)
                        {
                            validCandidates[si] = best.Value;

                            // Track best overall source (for fallback and logging)
                            var b = best.Value;
                            int votes = srcVoteCount[si];
                            float centroidDistSq = srcGroupDistSq[si];

                            bool betterIssues = b.issues < bestOverlapIssues;
                            bool sameIssues = b.issues == bestOverlapIssues;
                            bool isUnclaimed = !overlapClaimedSources.Contains(si);
                            bool bestIsUnclaimed = bestOverlapSrc < 0 || !overlapClaimedSources.Contains(bestOverlapSrc);
                            bool isHintMatch = (si == hintSrc);
                            bool bestIsHintMatch = (bestOverlapSrc == hintSrc);
                            bool isVoteWinner = (si == voteSrc && voteCount > 0);
                            bool bestIsVoteWinner = (bestOverlapSrc == voteSrc && voteCount > 0);
                            bool closerCentroid = centroidDistSq < bestOverlapCentroidDistSq - 1e-8f;

                            // Strong vote: >50% of votes → prioritize over unclaimed/hint
                            bool strongVote = voteCount > 0 && voteCount * 2 > totalVotes;

                            bool wins = betterIssues;
                            if (!wins && sameIssues)
                            {
                                if (strongVote)
                                {
                                    // Strong vote winner takes priority over unclaimed/hint
                                    wins = isVoteWinner && !bestIsVoteWinner;
                                    if (!wins)
                                    {
                                        wins = isVoteWinner == bestIsVoteWinner
                                            && isUnclaimed && !bestIsUnclaimed;
                                        if (!wins)
                                            wins = isVoteWinner == bestIsVoteWinner
                                                && isUnclaimed == bestIsUnclaimed
                                                && closerCentroid;
                                    }
                                }
                                else
                                {
                                    // Weak/no vote: original priority order
                                    wins = isUnclaimed && !bestIsUnclaimed;
                                    if (!wins)
                                        wins = isUnclaimed == bestIsUnclaimed
                                            && isHintMatch && !bestIsHintMatch;
                                    if (!wins)
                                        wins = isUnclaimed == bestIsUnclaimed
                                            && isHintMatch == bestIsHintMatch
                                            && isVoteWinner && !bestIsVoteWinner;
                                    if (!wins)
                                        wins = isUnclaimed == bestIsUnclaimed
                                            && isHintMatch == bestIsHintMatch
                                            && isVoteWinner == bestIsVoteWinner
                                            && votes > srcVoteCount[bestOverlapSrc];
                                    if (!wins)
                                        wins = isUnclaimed == bestIsUnclaimed
                                            && isHintMatch == bestIsHintMatch
                                            && isVoteWinner == bestIsVoteWinner
                                            && votes == srcVoteCount[bestOverlapSrc]
                                            && closerCentroid;
                                }
                            }

                            if (wins)
                            {
                                bestOverlapUv2 = b.uv2;
                                bestOverlapIssues = b.issues;
                                bestOverlapCoverage = b.coverage;
                                bestOverlapSrc = si;
                                bestOverlapMethod = b.method;
                                bestOverlapCentroidDistSq = centroidDistSq;
                            }
                        }
                    }

                    if (bestOverlapUv2 != null && bestOverlapUv2.Count > 0)
                    {
                        // Fragment-merged shells: each source covers only its fragment
                        // (~1/N of faces), so global issue count is always high.
                        // Per-face composite handles this — don't reject the entire path.
                        bool tooManyIssues = !isFragMergedShell
                            && bestOverlapIssues > tShell.faceIndices.Count / 2;

                        // ── Build composite UV2 from per-face voting ──
                        // On lower LODs, one target shell can span multiple source shells
                        // (e.g., belt strap: LOD0 has 13 source shells, LOD2 has 4 target shells).
                        // Instead of picking one source for all vertices, each face gets UV2
                        // from the source that's geometrically closest (per-face vote).
                        // Shared vertices at source boundaries may get reassigned — lightmap
                        // padding handles the resulting micro-seams.
                        var compositeUv2 = new Dictionary<int, Vector2>();
                        var compositeVertSrc = new Dictionary<int, int>(); // vertex → source that set it
                        var compositeUsedSources = new HashSet<int>();
                        int compositeFaces = 0;

                        // Compute max allowed UV2 displacement for shared vertex overwrites.
                        // Vertices shared between faces from different sources should not jump
                        // across UV2 regions — that creates triangular protrusions.
                        Vector2 bsMinC = srcUv2Min[bestOverlapSrc];
                        Vector2 bsMaxC = srcUv2Max[bestOverlapSrc];
                        float bsDiag = (bsMaxC - bsMinC).magnitude;
                        float maxVertJump = bsDiag * 0.5f;

                        foreach (int tfi in tShell.faceIndices)
                        {
                            int ti0 = tgtTris[tfi * 3], ti1 = tgtTris[tfi * 3 + 1], ti2 = tgtTris[tfi * 3 + 2];
                            if (ti0 >= tVerts.Length || ti1 >= tVerts.Length || ti2 >= tVerts.Length) continue;

                            // Try voted source first, then best overall
                            int faceSrc = perFaceVoteSrc.ContainsKey(tfi) ? perFaceVoteSrc[tfi] : -1;
                            bool assigned = false;

                            // Candidate sources in priority order: voted source, then best overall
                            int[] tryOrder = (faceSrc >= 0 && faceSrc != bestOverlapSrc)
                                ? new[] { faceSrc, bestOverlapSrc }
                                : new[] { bestOverlapSrc };

                            foreach (int src in tryOrder)
                            {
                                if (src < 0 || !validCandidates.ContainsKey(src)) continue;
                                // Skip high-issue sources unless fragment-merged (each
                                // source covers only its fragment → high global issues expected)
                                if (!isFragMergedShell
                                    && validCandidates[src].issues > tShell.faceIndices.Count / 2)
                                    continue;
                                var srcUv2Map = validCandidates[src].uv2;
                                if (srcUv2Map.ContainsKey(ti0) && srcUv2Map.ContainsKey(ti1) && srcUv2Map.ContainsKey(ti2))
                                {
                                    // Write vertex UV2, but protect against cross-region jumps:
                                    // if a vertex was already set by a different source and the
                                    // new UV2 is far away, keep the old value to prevent protrusions.
                                    int[] vis = { ti0, ti1, ti2 };
                                    foreach (int vi in vis)
                                    {
                                        if (compositeVertSrc.TryGetValue(vi, out int prevSrc) && prevSrc != src)
                                        {
                                            float jump = (compositeUv2[vi] - srcUv2Map[vi]).magnitude;
                                            if (jump > maxVertJump)
                                                continue; // keep old value
                                        }
                                        compositeUv2[vi] = srcUv2Map[vi];
                                        compositeVertSrc[vi] = src;
                                    }
                                    compositeUsedSources.Add(src);
                                    compositeFaces++;
                                    assigned = true;
                                    break;
                                }
                            }

                            // Last resort: use best overall even if it doesn't have all 3 verts
                            if (!assigned && bestOverlapUv2 != null)
                            {
                                if (bestOverlapUv2.ContainsKey(ti0) && !compositeUv2.ContainsKey(ti0))
                                    { compositeUv2[ti0] = bestOverlapUv2[ti0]; compositeVertSrc[ti0] = bestOverlapSrc; }
                                if (bestOverlapUv2.ContainsKey(ti1) && !compositeUv2.ContainsKey(ti1))
                                    { compositeUv2[ti1] = bestOverlapUv2[ti1]; compositeVertSrc[ti1] = bestOverlapSrc; }
                                if (bestOverlapUv2.ContainsKey(ti2) && !compositeUv2.ContainsKey(ti2))
                                    { compositeUv2[ti2] = bestOverlapUv2[ti2]; compositeVertSrc[ti2] = bestOverlapSrc; }
                                compositeUsedSources.Add(bestOverlapSrc);
                            }
                        }

                        // Fill any remaining gaps from best overall
                        foreach (var kv in bestOverlapUv2)
                            if (!compositeUv2.ContainsKey(kv.Key))
                                compositeUv2[kv.Key] = kv.Value;

                        // ── Per-face outlier rejection ──
                        // When per-face voting assigns faces to different overlap group
                        // sources, some faces may land in a completely different UV2 region
                        // (e.g., front side of belt mapped to back side's UV2). Detect and
                        // replace these outlier faces with the best source's UV2.
                        int outlierFacesFixed = 0;
                        if (compositeUsedSources.Count > 1 && bestOverlapUv2 != null)
                        {
                            Vector2 bsMin = srcUv2Min[bestOverlapSrc];
                            Vector2 bsMax = srcUv2Max[bestOverlapSrc];
                            Vector2 bsSize = bsMax - bsMin;
                            // Pad AABB by 50% of its dimensions to allow some flexibility
                            float padX = bsSize.x * 0.5f;
                            float padY = bsSize.y * 0.5f;
                            Vector2 allowMin = bsMin - new Vector2(padX, padY);
                            Vector2 allowMax = bsMax + new Vector2(padX, padY);

                            foreach (int tfi in tShell.faceIndices)
                            {
                                int ti0 = tgtTris[tfi * 3], ti1 = tgtTris[tfi * 3 + 1], ti2 = tgtTris[tfi * 3 + 2];
                                if (!compositeUv2.ContainsKey(ti0) || !compositeUv2.ContainsKey(ti1) || !compositeUv2.ContainsKey(ti2))
                                    continue;
                                Vector2 uv0 = compositeUv2[ti0], uv1 = compositeUv2[ti1], uv2f = compositeUv2[ti2];
                                Vector2 centroid = (uv0 + uv1 + uv2f) / 3f;

                                if (centroid.x < allowMin.x || centroid.x > allowMax.x ||
                                    centroid.y < allowMin.y || centroid.y > allowMax.y)
                                {
                                    // Face UV2 centroid is outside the allowed region — replace
                                    if (bestOverlapUv2.ContainsKey(ti0)) compositeUv2[ti0] = bestOverlapUv2[ti0];
                                    if (bestOverlapUv2.ContainsKey(ti1)) compositeUv2[ti1] = bestOverlapUv2[ti1];
                                    if (bestOverlapUv2.ContainsKey(ti2)) compositeUv2[ti2] = bestOverlapUv2[ti2];
                                    outlierFacesFixed++;
                                }
                            }
                            if (outlierFacesFixed > 0)
                                UvtLog.Info($"[GroupedTransfer]   t{tsi}: {outlierFacesFixed} outlier faces " +
                                    $"replaced with best source UV2 (src{bestOverlapSrc})");
                        }

                        // ── Spatial coherence check for composite UV2 ──
                        // If the composite UV2 AABB is much larger than the best single
                        // source's UV2 region, the composite is placing faces in different
                        // UV2 regions — this breaks lightmap continuity. Reject and
                        // fall through to single-source transfer.
                        bool compositeSpatiallyBroken = false;
                        if (compositeUsedSources.Count > 1 && compositeUv2.Count > 0)
                        {
                            Vector2 compMin = new Vector2(float.MaxValue, float.MaxValue);
                            Vector2 compMax = new Vector2(float.MinValue, float.MinValue);
                            foreach (var kv in compositeUv2)
                            {
                                compMin = Vector2.Min(compMin, kv.Value);
                                compMax = Vector2.Max(compMax, kv.Value);
                            }
                            float compArea = (compMax.x - compMin.x) * (compMax.y - compMin.y);

                            // Best source's UV2 AABB area
                            Vector2 bsMin2 = srcUv2Min[bestOverlapSrc];
                            Vector2 bsMax2 = srcUv2Max[bestOverlapSrc];
                            float bestSrcUv2Area = (bsMax2.x - bsMin2.x) * (bsMax2.y - bsMin2.y);

                            // If composite AABB > 2× best source UV2 AABB, it's spanning
                            // multiple UV2 regions → reject
                            if (bestSrcUv2Area > 1e-8f && compArea > bestSrcUv2Area * 2.0f)
                            {
                                compositeSpatiallyBroken = true;
                                result.compositeBrokenCount++;
                                UvtLog.Info($"[GroupedTransfer]   t{tsi}: composite spatially broken " +
                                    $"(compArea={compArea:F6} > 2×srcArea={bestSrcUv2Area:F6}), " +
                                    $"falling back to single-source");

                                // Replace composite with best single-source UV2
                                compositeUv2 = bestOverlapUv2;
                                compositeUsedSources.Clear();
                                compositeUsedSources.Add(bestOverlapSrc);
                            }
                        }

                        // ── Composite issue check ──
                        // A shell that is not fragment-merged has a candidate from the best source
                        // that covers it whole. Faces voted to another source take that source's
                        // UV2 while their neighbours keep the best one's, so the vote boundary can
                        // tear the shell. A composite with more issues than the best source alone
                        // is that tear, not a closer fit: keep the single source.
                        bool compositeWorse = false;
                        if (!compositeSpatiallyBroken && !isFragMergedShell && compositeUsedSources.Count > 1)
                        {
                            int compositeIssues = CountShellIssues(tShell.faceIndices, tgtTris, tVerts, compositeUv2);
                            if (compositeIssues > bestOverlapIssues)
                            {
                                compositeWorse = true;
                                UvtLog.Info($"[GroupedTransfer]   t{tsi}: composite has {compositeIssues} issues, " +
                                    $"src{bestOverlapSrc} alone {bestOverlapIssues}; keeping the single source");
                                compositeUv2 = bestOverlapUv2;
                                compositeUsedSources.Clear();
                                compositeUsedSources.Add(bestOverlapSrc);
                            }
                        }

                        // Determine primary source (most faces contributed) for hint/log
                        int primarySrc = bestOverlapSrc;

                        float bestSrcDist = Mathf.Sqrt(bestOverlapCentroidDistSq);
                        float bestAreaR = (tgt3DArea > 1e-8f && srcGroupArea[bestOverlapSrc] > 1e-8f)
                            ? Mathf.Min(srcGroupArea[bestOverlapSrc], tgt3DArea) / Mathf.Max(srcGroupArea[bestOverlapSrc], tgt3DArea)
                            : 0f;
                        string compositeInfo = compositeUsedSources.Count > 1
                            ? $", composite={compositeUsedSources.Count}src/{compositeFaces}f"
                            : "";
                        string fragInfo = isFragMergedShell ? ", fragMerged" : "";
                        string coherenceInfo = compositeSpatiallyBroken ? ", spatial-fix"
                            : compositeWorse ? ", single-source" : "";
                        // ── Per-vertex outlier correction ──
                        // After composite UV2 is built, check each vertex against the
                        // best source's UV2 AABB. Vertices far outside are re-projected
                        // via 3D BVH to prevent protrusions / spikes in the UV layout.
                        int vertexOutliersFixed = 0;
                        if (compositeUv2.Count > 0 && bestOverlapSrc >= 0)
                        {
                            Vector2 sMin = srcUv2Min[bestOverlapSrc];
                            Vector2 sMax = srcUv2Max[bestOverlapSrc];
                            Vector2 sSize = sMax - sMin;
                            // Allow 30% margin beyond source UV2 AABB
                            float marginX = sSize.x * 0.3f;
                            float marginY = sSize.y * 0.3f;
                            Vector2 allowMin = sMin - new Vector2(marginX, marginY);
                            Vector2 allowMax = sMax + new Vector2(marginX, marginY);

                            // Also compute median UV2 to detect outliers relative to shell center
                            var allUvX = new List<float>(compositeUv2.Count);
                            var allUvY = new List<float>(compositeUv2.Count);
                            foreach (var kv in compositeUv2)
                            {
                                allUvX.Add(kv.Value.x);
                                allUvY.Add(kv.Value.y);
                            }
                            allUvX.Sort(); allUvY.Sort();
                            float medX = allUvX[allUvX.Count / 2];
                            float medY = allUvY[allUvY.Count / 2];
                            // Max distance from median: 2× source diagonal
                            float srcDiag = sSize.magnitude;
                            float maxMedianDist = srcDiag * 2.0f;

                            var outlierVerts = new List<int>();
                            foreach (var kv in compositeUv2)
                            {
                                Vector2 uv = kv.Value;
                                bool outsideBounds = uv.x < allowMin.x || uv.x > allowMax.x ||
                                                     uv.y < allowMin.y || uv.y > allowMax.y;
                                bool farFromMedian = srcDiag > 1e-6f &&
                                    new Vector2(uv.x - medX, uv.y - medY).magnitude > maxMedianDist;
                                if (outsideBounds || farFromMedian)
                                    outlierVerts.Add(kv.Key);
                            }

                            if (outlierVerts.Count > 0 && outlierVerts.Count < compositeUv2.Count)
                            {
                                // Re-project outliers via 3D BVH with normal filtering
                                var bvh3D = shellBvh3D[bestOverlapSrc];
                                var fMap3D = shellBvh3DFaceMap[bestOverlapSrc];
                                var fNorm3D = shellBvh3DFaceNormals[bestOverlapSrc];

                                // Adaptive ray distance from source shell extent
                                float srcShellDiag = (srcAABBMax[bestOverlapSrc] - srcAABBMin[bestOverlapSrc]).magnitude;
                                float outlierRayDist = Mathf.Clamp(srcShellDiag * 2f, kRayMaxDist * 0.05f, kRayMaxDist);

                                foreach (int vi in outlierVerts)
                                {
                                    if (vi >= tVerts.Length) continue;
                                    Vector3 tPos = tVerts[vi];
                                    Vector3 tNrm = (tNormals != null && vi < tNormals.Length)
                                        ? tNormals[vi] : Vector3.up;

                                    // Try ray + normal-filtered nearest
                                    int hitFace = -1;
                                    Vector3 hitBary = Vector3.zero;

                                    if (bvh3D != null && tNrm.sqrMagnitude > 0.5f)
                                    {
                                        var rayHit = bvh3D.RaycastBidirectional(
                                            tPos, tNrm.normalized, outlierRayDist);
                                        if (rayHit.triangleIndex >= 0)
                                        {
                                            // Back-face culling: reject hits on opposite-facing triangles
                                            int gfRay = (rayHit.triangleIndex < fMap3D.Length)
                                                ? fMap3D[rayHit.triangleIndex] : -1;
                                            bool facing = gfRay >= 0 && gfRay < triNormal.Length
                                                && Vector3.Dot(triNormal[gfRay], tNrm) > 0f;
                                            if (facing)
                                            {
                                                hitFace = rayHit.triangleIndex;
                                                hitBary = rayHit.barycentric;
                                            }
                                        }
                                    }
                                    if (hitFace < 0 && bvh3D != null && fNorm3D != null)
                                    {
                                        var nearest = bvh3D.FindNearestNormalFiltered(
                                            tPos, tNrm, fNorm3D, 0.3f);
                                        if (nearest.triangleIndex >= 0)
                                        {
                                            hitFace = nearest.triangleIndex;
                                            hitBary = nearest.barycentric;
                                        }
                                    }
                                    // Last resort: pure nearest
                                    if (hitFace < 0 && bvh3D != null)
                                    {
                                        var nearest = bvh3D.FindNearest(tPos);
                                        if (nearest.triangleIndex >= 0)
                                        {
                                            hitFace = nearest.triangleIndex;
                                            hitBary = nearest.barycentric;
                                        }
                                    }

                                    if (hitFace >= 0 && hitFace < fMap3D.Length)
                                    {
                                        int gf = fMap3D[hitFace];
                                        Vector2 reprojected = triUv2A[gf] * hitBary.x
                                                            + triUv2B[gf] * hitBary.y
                                                            + triUv2C[gf] * hitBary.z;
                                        // Only accept if reprojected UV2 is within bounds
                                        if (reprojected.x >= allowMin.x && reprojected.x <= allowMax.x &&
                                            reprojected.y >= allowMin.y && reprojected.y <= allowMax.y)
                                        {
                                            compositeUv2[vi] = reprojected;
                                            vertexOutliersFixed++;
                                        }
                                    }
                                }
                            }
                        }

                        // Compute composite UV2 AABB for diagnostics
                        Vector2 compUv2Min = new Vector2(float.MaxValue, float.MaxValue);
                        Vector2 compUv2Max = new Vector2(float.MinValue, float.MinValue);
                        foreach (var kv in compositeUv2)
                        {
                            compUv2Min = Vector2.Min(compUv2Min, kv.Value);
                            compUv2Max = Vector2.Max(compUv2Max, kv.Value);
                        }
                        Vector2 srcBbMin = srcUv2Min[bestOverlapSrc];
                        Vector2 srcBbMax = srcUv2Max[bestOverlapSrc];
                        string aabbInfo = compositeUv2.Count > 0
                            ? $", uv2bb=[{compUv2Min.x:F3},{compUv2Min.y:F3}]-[{compUv2Max.x:F3},{compUv2Max.y:F3}]" +
                              $" src=[{srcBbMin.x:F3},{srcBbMin.y:F3}]-[{srcBbMax.x:F3},{srcBbMax.y:F3}]"
                            : "";
                        string outlierInfo = vertexOutliersFixed > 0
                            ? $", outliersFix={vertexOutliersFixed}"
                            : "";
                        UvtLog.Info($"[GroupedTransfer]   t{tsi}: overlap unified " +
                            $"(best src{bestOverlapSrc}, {bestOverlapCoverage} cov, " +
                            $"{bestOverlapIssues} issues, " +
                            $"vote=src{voteSrc}({voteCount}/{totalVotes}), " +
                            $"dist3D={bestSrcDist:F4}, areaR={bestAreaR:F2}, " +
                            $"method={bestOverlapMethod}, " +
                            $"tried {groupMembers.Count} shells" +
                            (hintSrc >= 0 ? $", hint=src{hintSrc}" : "") +
                            compositeInfo + fragInfo + coherenceInfo + outlierInfo + aabbInfo +
                            (tooManyIssues ? " → fall-through" : "") + ")");

                        // Recount issues after outlier correction
                        if (vertexOutliersFixed > 0)
                            bestOverlapIssues = CountShellIssues(
                                tShell.faceIndices, tgtTris, tVerts, compositeUv2);

                        if (!tooManyIssues)
                        {
                            foreach (var kv in compositeUv2)
                            {
                                result.uv2[kv.Key] = kv.Value;
                                result.vertexToSourceShell[kv.Key] = primarySrc;
                                transferred++;
                            }
                            result.targetShellToSourceShell[tsi] = primarySrc;
                            result.targetShellIssues[tsi] = bestOverlapIssues;
                            shellsMerged++;
                            result.targetShellMethod[tsi] = 2;
                            foreach (int src in compositeUsedSources)
                                overlapClaimedSources.Add(src);

                            continue;
                        }
                        // Fall through: update chosenSrc to best source from overlap analysis
                        chosenSrc = bestOverlapSrc;
                        srcFacesChosen = srcShells[chosenSrc].faceIndices;
                    }
                }

                if (tgtIsMerged[tsi])
                {
                    // ── Merged shell: try source-constrained first, fall back to all-source ──
                    // Tiling merged: constrained gives 0 issues → stays within one UV2 island.
                    // Genuine merged: constrained gives issues → fallback to all-source search.
                    const float kConsistencyThresh = 0.02f;
                    const float kUv0DistantThresh = 0.05f;
                    const float kBackfaceDot = 0.3f;

                    Dictionary<int, Vector2> bestMergedUv2 = null;
                    int bestMergedIssues = int.MaxValue;
                    int bestMergedConsistencyFixes = 0;
                    bool bestWasConstrained = false;
                    bool smallShellRescue = false;
                    Dictionary<int, int> bestMergedSources = null;

                    // force3D: try all-source first (to find UV2 space in a different
                    // source region), fall back to constrained if overlap guard rejects.
                    // Normal merged: constrained first, all-source fallback (unchanged).
                    // Exception: duplicate-source shells must stay constrained even in
                    // force3D mode — all-source would match the sibling target's faces.
                    bool force3D = tgtForce3DFallback[tsi];
                    bool foldShare = tgtFoldShare[tsi];
                    bool isDupSrc = chosenSrc >= 0 && duplicateSources.Contains(chosenSrc);
                    if (isDupSrc) force3D = false; // force constrained-first for dup sources

                    for (int pass = 0; pass < 2; pass++)
                    {
                        bool constrained;
                        if (force3D)
                        {
                            // pass 0 = all-source, pass 1 = constrained fallback
                            if (pass == 0)
                            {
                                constrained = false;           // all-source first
                            }
                            else
                            {
                                if (bestMergedIssues == 0) break;  // all-source was clean
                                constrained = (srcFacesChosen != null);
                                if (!constrained) break;       // no constrained faces
                            }
                        }
                        else
                        {
                            // Normal merged: pass 0 = constrained, pass 1 = all-source
                            if (pass == 0)
                            {
                                constrained = (srcFacesChosen != null);
                            }
                            else
                            {
                                if (srcFacesChosen == null) break; // pass 0 was already all-source
                                if (bestMergedIssues == 0) break;  // constrained was clean
                                // Small/degenerate shells: stay constrained to avoid
                                // wandering into wrong source's UV2 region, unless the
                                // reject gate below would leave them at (0,0)
                                if (tShell.faceIndices.Count <= 4)
                                {
                                    if (bestMergedIssues <= tShell.faceIndices.Count / 2) break;
                                    smallShellRescue = true;
                                }
                                // Duplicate-source shells share their source with a
                                // sibling target — all-source would find faces from
                                // other shells and drag vertices to wrong UV2 regions.
                                if (chosenSrc >= 0 && duplicateSources.Contains(chosenSrc)) break;
                                constrained = false;               // all-source
                            }
                        }

                        var candidate = new Dictionary<int, Vector2>();
                        int localFixes = 0;
                        // Vertices per source shell for a small shell's rescue, which may leave the matched source
                        var candidateSources = smallShellRescue && !constrained ? new Dictionary<int, int>() : null;

                        // Select BVH for UV0 projection
                        // When source shell has UV0 overlap with partitions,
                        // use PER-VERTEX partition BVH based on each vertex's
                        // normal direction (front→front partition, back→back).
                        TriangleBvh2D defaultUv0Bvh = null;
                        bool hasPartitions = false;
                        SpatialPartitioner.ShellPartitionResult srcPR = null;
                        if (constrained && chosenSrc >= 0)
                        {
                            srcPR = srcPartitions[chosenSrc];
                            hasPartitions = srcPR.hasOverlap && srcPR.partitionCount > 1
                                && partitionBvh[chosenSrc] != null;
                            defaultUv0Bvh = shellUv0Bvh[chosenSrc];
                        }
                        else if (!constrained)
                            defaultUv0Bvh = globalUv0Bvh;

                        // Default face list for 3D search (no partition)
                        List<int> defaultSearchFaces = srcFacesChosen;
                        int defaultSearchCount = constrained && defaultSearchFaces != null
                            ? defaultSearchFaces.Count : srcTriCount;

                        // Pre-compute partition face lists for per-vertex 3D search
                        List<int>[] partFaceLists = null;
                        if (hasPartitions && constrained)
                        {
                            partFaceLists = new List<int>[srcPR.partitionCount];
                            for (int pi = 0; pi < srcPR.partitionCount; pi++)
                            {
                                var faces = SpatialPartitioner.GetPartitionFaces(
                                    srcShells[chosenSrc], srcPR, pi);
                                partFaceLists[pi] = new List<int>(faces);
                            }
                        }

                        // A constrained pass keeps a retained source vertex's UV2, whichever layer of a
                        // folded source the partition match would pick; an all-source pass looks elsewhere on purpose.
                        Dictionary<(Vector3 position, Vector2 uv0), Vector2> exactVertices = null;
                        if (constrained && chosenSrc >= 0)
                        {
                            if (exactSourceVertices[chosenSrc] == null)
                                exactSourceVertices[chosenSrc] = ExactVertexUvs(srcShells[chosenSrc], srcVerts, srcUv0, srcUv2);
                            exactVertices = exactSourceVertices[chosenSrc];
                        }

                        foreach (int vi in tShell.vertexIndices)
                        {
                            if (vi >= tUv0.Length || vi >= tVerts.Length) continue;
                            Vector2 tUv = tUv0[vi];
                            Vector3 tPos = tVerts[vi];
                            Vector3 tNrm = (tNormals != null && vi < tNormals.Length)
                                ? tNormals[vi] : Vector3.up;
                            if (exactVertices != null && exactVertices.TryGetValue((tPos, tUv), out var exactUv))
                            {
                                candidate[vi] = exactUv;
                                continue;
                            }

                            // Per-vertex partition: that of the nearest source face facing the vertex
                            TriangleBvh2D vertexBvh = defaultUv0Bvh;
                            int vertexPid = -1;
                            if (hasPartitions)
                            {
                                vertexPid = SpatialPartitioner.MatchVertexPartition(srcPR,
                                    shellBvh3D[chosenSrc], shellBvh3DFaceMap[chosenSrc], shellBvh3DFaceNormals[chosenSrc],
                                    kBackfaceDot, tPos, tNrm);
                                if (vertexPid >= 0 && partitionBvh[chosenSrc][vertexPid] != null)
                                    vertexBvh = partitionBvh[chosenSrc][vertexPid];
                            }

                            // ── UV0 projection (primary, with BVH + normal filtering) ──
                            float bestDSqUv0;
                            int bestFUv0; float bestU_uv0, bestV_uv0, bestW_uv0;

                            if (vertexBvh != null)
                            {
                                var hitUv0 = tNrm.sqrMagnitude > 0.5f
                                    ? vertexBvh.FindNearestNormalFiltered(tUv, tNrm, triNormal, kBackfaceDot)
                                    : vertexBvh.FindNearest(tUv);
                                bestFUv0 = hitUv0.faceIndex;
                                bestU_uv0 = hitUv0.u; bestV_uv0 = hitUv0.v; bestW_uv0 = hitUv0.w;
                                bestDSqUv0 = hitUv0.distSq;
                            }
                            else
                            {
                                bestDSqUv0 = float.MaxValue;
                                bestFUv0 = -1; bestU_uv0 = 0; bestV_uv0 = 0; bestW_uv0 = 0;
                                var searchFaces = (partFaceLists != null && vertexPid >= 0)
                                    ? partFaceLists[vertexPid] : defaultSearchFaces;
                                int searchCount = constrained && searchFaces != null
                                    ? searchFaces.Count : srcTriCount;
                                for (int fi = 0; fi < searchCount; fi++)
                                {
                                    int f = constrained ? searchFaces[fi] : fi;
                                    float dSq = PointToTri2D(tUv, triUv0A[f], triUv0B[f], triUv0C[f],
                                        out float u, out float v, out float w);
                                    if (dSq < bestDSqUv0)
                                    { bestDSqUv0 = dSq; bestFUv0 = f; bestU_uv0 = u; bestV_uv0 = v; bestW_uv0 = w; }
                                    if (bestDSqUv0 < 1e-8f) break;
                                }
                            }

                            // ── 3D projection — also partition-constrained, except for a fold share,
                            // which takes the nearest same-facing face of any layer ──
                            bool primary3D = force3D || (foldShare && constrained);
                            var search3DFaces = (partFaceLists != null && vertexPid >= 0 && !(foldShare && constrained))
                                ? partFaceLists[vertexPid] : defaultSearchFaces;
                            int search3DCount = constrained && search3DFaces != null
                                ? search3DFaces.Count : srcTriCount;

                            float bestDSq3D = float.MaxValue;
                            int bestF3D = -1; float bestU_3d = 0, bestV_3d = 0, bestW_3d = 0;
                            for (int fi = 0; fi < search3DCount; fi++)
                            {
                                int f = constrained ? search3DFaces[fi] : fi;
                                if (Vector3.Dot(triNormal[f], tNrm) < kBackfaceDot) continue;
                                float dSq = PointToTri3D(tPos, triPosA[f], triPosB[f], triPosC[f],
                                    out float u, out float v, out float w);
                                if (dSq < bestDSq3D) { bestDSq3D = dSq; bestF3D = f; bestU_3d = u; bestV_3d = v; bestW_3d = w; }
                            }

                            // ── Consistency decision ──
                            Vector2 uv2FromUv0 = (bestFUv0 >= 0)
                                ? triUv2A[bestFUv0] * bestU_uv0 + triUv2B[bestFUv0] * bestV_uv0 + triUv2C[bestFUv0] * bestW_uv0
                                : Vector2.zero;
                            Vector2 uv2From3D = (bestF3D >= 0)
                                ? triUv2A[bestF3D] * bestU_3d + triUv2B[bestF3D] * bestV_3d + triUv2C[bestF3D] * bestW_3d
                                : Vector2.zero;

                            int usedFace = -1;
                            if (primary3D && bestF3D >= 0)
                            {
                                // 3D-primary: always prefer 3D projection to avoid
                                // same-source UV2 overlap with dedup siblings.
                                candidate[vi] = uv2From3D;
                                usedFace = bestF3D;
                                if (bestFUv0 >= 0)
                                {
                                    float delta = (uv2FromUv0 - uv2From3D).magnitude;
                                    if (delta > kConsistencyThresh) localFixes++;
                                }
                            }
                            else if (bestFUv0 >= 0 && bestF3D >= 0)
                            {
                                float delta = (uv2FromUv0 - uv2From3D).magnitude;
                                if (bestDSqUv0 > kUv0DistantThresh && delta > kConsistencyThresh)
                                {
                                    candidate[vi] = uv2From3D;
                                    usedFace = bestF3D;
                                    localFixes++;
                                }
                                else
                                {
                                    candidate[vi] = uv2FromUv0;
                                    usedFace = bestFUv0;
                                }
                            }
                            else if (bestFUv0 >= 0)
                            {
                                candidate[vi] = uv2FromUv0;
                                usedFace = bestFUv0;
                            }
                            else if (bestF3D >= 0)
                            {
                                candidate[vi] = uv2From3D;
                                usedFace = bestF3D;
                                localFixes++;
                            }
                            if (candidateSources != null && usedFace >= 0)
                            {
                                int src = faceToSrcShell[usedFace];
                                candidateSources[src] = candidateSources.TryGetValue(src, out int n) ? n + 1 : 1;
                            }
                        }

                        int issues = CountShellIssues(tShell.faceIndices, tgtTris, tVerts, candidate);

                        // Guard: reject candidate if its UV2 AABB overlaps with a claimed
                        // source shell's UV2 region. For force3D, also check the assigned
                        // source (occupied by interp winner) and force3D sibling regions.
                        if (!constrained && candidate.Count > 0 && issues < int.MaxValue)
                        {
                            Vector2 candMin = new Vector2(float.MaxValue, float.MaxValue);
                            Vector2 candMax = new Vector2(float.MinValue, float.MinValue);
                            foreach (var kv in candidate)
                            {
                                candMin = Vector2.Min(candMin, kv.Value);
                                candMax = Vector2.Max(candMax, kv.Value);
                            }
                            for (int si = 0; si < srcShells.Count; si++)
                            {
                                if (si == chosenSrc && !force3D) continue; // force3D: check own source too
                                if (!claimed.Contains(si)) continue;
                                if (candMin.x < srcUv2Max[si].x && candMax.x > srcUv2Min[si].x &&
                                    candMin.y < srcUv2Max[si].y && candMax.y > srcUv2Min[si].y)
                                {
                                    issues = int.MaxValue;
                                    break;
                                }
                            }
                            // Check against UV2 regions used by previously placed force3D siblings
                            if (force3D && issues < int.MaxValue)
                            {
                                foreach (var region in force3DUsedRegions)
                                {
                                    if (candMin.x < region.max.x && candMax.x > region.min.x &&
                                        candMin.y < region.max.y && candMax.y > region.min.y)
                                    {
                                        issues = int.MaxValue;
                                        break;
                                    }
                                }
                            }
                            // Shells placed earlier outside the sources hold UV2 no claimed source covers
                            if (issues < int.MaxValue && MeetsRegions((candMin, candMax), outsideSourceRegions))
                                issues = int.MaxValue;
                        }

                        // A small shell's rescue must not fold over itself, nor reach a source
                        // another target shell is matched to or a merged shell placed elsewhere.
                        if (smallShellRescue && !constrained && issues < int.MaxValue
                            && (CandidateHasOverlap(tShell, tgtTris, candidate)
                                || RescueMeetsPlacedShells(UvBounds(candidate), tsi, result.targetShellToSourceShell,
                                    result.targetShellStatus, srcUv2Min, srcUv2Max,
                                    allSourceRegions, force3DUsedRegions, outsideSourceRegions)))
                            issues = int.MaxValue;

                        // Prefer all-source on tie when both have issues:
                        // UV0 flipped winding causes false positives in CountShellIssues,
                        // so equal non-zero scores mean all-source (wider search) is safer.
                        bool better = (issues < bestMergedIssues) ||
                            (issues == bestMergedIssues && !constrained && bestWasConstrained && issues > 0);
                        if (better)
                        {
                            bestMergedIssues = issues;
                            bestMergedUv2 = candidate;
                            bestMergedConsistencyFixes = localFixes;
                            bestWasConstrained = constrained;
                            bestMergedSources = candidateSources;
                        }
                    }

                    // ── Pass 2: Unified overlap fallback for broken force3D/merged ──
                    // Uses GenerateOverlapCandidates which tries all strategies:
                    // ray+partition, partition-UV0-interp, partition-xform, strip-param, full-xform
                    if (force3D && bestMergedIssues > tShell.faceIndices.Count / 2
                        && chosenSrc >= 0 && srcFacesChosen != null)
                    {
                        var overlapCandidates = GenerateOverlapCandidates(
                            tShell, chosenSrc,
                            tVerts, tNormals, tUv0,
                            srcShells, srcVerts, srcUv0, srcUv2, srcTris,
                            triUv0A, triUv0B, triUv0C,
                            triUv2A, triUv2B, triUv2C, triNormal,
                            shellBvh3D[chosenSrc], shellBvh3DFaceMap[chosenSrc],
                            shellBvh3DFaceNormals[chosenSrc],
                            partitionBvh[chosenSrc],
                            srcPartitions[chosenSrc],
                            partitionXform[chosenSrc],
                            srcTransforms[chosenSrc],
                            srcIsRibbon[chosenSrc], srcRibbonAxis[chosenSrc],
                            srcRibbonAxis2[chosenSrc], srcRibbonCentroid[chosenSrc],
                            srcUv2Min, srcUv2Max, null,
                            kRayMaxDist, uv2BoundsTolerance);

                        var bestOverlap = SelectBestCandidate(
                            overlapCandidates, tShell, tgtTris, tVerts, sourceAtlasRecoveryAllowed);

                        if (bestOverlap.HasValue && bestOverlap.Value.issues < bestMergedIssues)
                        {
                            bestMergedIssues = bestOverlap.Value.issues;
                            bestMergedUv2 = bestOverlap.Value.uv2;
                            bestMergedConsistencyFixes = 0;
                            bestWasConstrained = true;

                            UvtLog.Info($"[GroupedTransfer]   t{tsi}: overlap fallback " +
                                $"({bestOverlap.Value.method}, {bestOverlap.Value.issues} issues)");
                        }

                        // Also try inverted normal filter as last resort
                        // (catches cases where normals oppose source)
                        if (bestMergedIssues > tShell.faceIndices.Count / 2)
                        {
                            var candidateUv0 = new Dictionary<int, Vector2>();
                            TriangleBvh2D uv0Bvh = shellUv0Bvh[chosenSrc];

                            foreach (int vi in tShell.vertexIndices)
                            {
                                if (vi >= tUv0.Length) continue;
                                Vector2 tUv = tUv0[vi];
                                Vector3 tNrm = (tNormals != null && vi < tNormals.Length)
                                    ? tNormals[vi] : Vector3.up;

                                int bestF = -1;
                                float bestU = 0, bestV = 0, bestW = 0;

                                if (uv0Bvh != null)
                                {
                                    var hit = tNrm.sqrMagnitude > 0.5f
                                        ? uv0Bvh.FindNearestNormalFiltered(tUv, -tNrm, triNormal, kBackfaceDot)
                                        : uv0Bvh.FindNearest(tUv);
                                    bestF = hit.faceIndex;
                                    bestU = hit.u; bestV = hit.v; bestW = hit.w;
                                }
                                else
                                {
                                    float bestDSq = float.MaxValue;
                                    for (int fi = 0; fi < srcFacesChosen.Count; fi++)
                                    {
                                        int f = srcFacesChosen[fi];
                                        float dSq = PointToTri2D(tUv, triUv0A[f], triUv0B[f], triUv0C[f],
                                            out float u, out float v, out float w);
                                        if (dSq < bestDSq)
                                        { bestDSq = dSq; bestF = f; bestU = u; bestV = v; bestW = w; }
                                        if (bestDSq < 1e-8f) break;
                                    }
                                }

                                if (bestF >= 0)
                                    candidateUv0[vi] = triUv2A[bestF] * bestU
                                                     + triUv2B[bestF] * bestV
                                                     + triUv2C[bestF] * bestW;
                            }

                            int issuesUv0 = CountShellIssues(tShell.faceIndices, tgtTris, tVerts, candidateUv0);
                            if (issuesUv0 < bestMergedIssues)
                            {
                                bestMergedIssues = issuesUv0;
                                bestMergedUv2 = candidateUv0;
                                bestMergedConsistencyFixes = 0;
                                bestWasConstrained = true;

                                UvtLog.Info($"[GroupedTransfer]   t{tsi}: inverted-normal fallback " +
                                    $"({issuesUv0} issues)");
                            }
                        }
                    }

                    // Record force3D shell's UV2 AABB so later force3D siblings avoid it
                    if (force3D && bestMergedUv2 != null && bestMergedUv2.Count > 0)
                    {
                        Vector2 fMin = new Vector2(float.MaxValue, float.MaxValue);
                        Vector2 fMax = new Vector2(float.MinValue, float.MinValue);
                        foreach (var kv in bestMergedUv2)
                        {
                            fMin = Vector2.Min(fMin, kv.Value);
                            fMax = Vector2.Max(fMax, kv.Value);
                        }
                        force3DUsedRegions.Add((fMin, fMax));
                    }

                    // ── Coherence fix: detect outlier vertices outside matched source's UV2 AABB ──
                    // Some vertices (especially in degenerate/mixed shells) escape the matched
                    // source's UV2 region, creating long diagonal lines in UV2 space.
                    // If the majority of vertices are inside the correct region, re-project
                    // the outliers using the matched source's constrained UV0 lookup.
                    // A small shell's rescue left the matched source on purpose and was
                    // judged as it is.
                    bool smallShellRescued = smallShellRescue && !bestWasConstrained;
                    // The shell records the source most of the rescue's vertices came from; the
                    // safety net, recovery, classification and next LOD's hints read it.
                    if (smallShellRescued && bestMergedSources != null)
                    {
                        int votes = 0;
                        foreach (var kv in bestMergedSources)
                            if (kv.Value > votes || (kv.Value == votes && kv.Key < chosenSrc))
                            { chosenSrc = kv.Key; votes = kv.Value; }
                        result.targetShellMatchDistSqr[tsi] =
                            (result.targetShellCentroids[tsi] - srcCentroid3D[chosenSrc]).sqrMagnitude;
                    }
                    if (bestMergedUv2 != null && bestMergedUv2.Count > 1 && chosenSrc >= 0 && !smallShellRescued)
                    {
                        float kUv2Margin = uv2OobMargin;
                        Vector2 sMin = srcUv2Min[chosenSrc];
                        Vector2 sMax = srcUv2Max[chosenSrc];

                        int insideCount = 0;
                        var outsideVerts = new List<int>();
                        foreach (var kv in bestMergedUv2)
                        {
                            Vector2 uv2 = kv.Value;
                            if (uv2.x >= sMin.x - kUv2Margin && uv2.x <= sMax.x + kUv2Margin &&
                                uv2.y >= sMin.y - kUv2Margin && uv2.y <= sMax.y + kUv2Margin)
                                insideCount++;
                            else
                                outsideVerts.Add(kv.Key);
                        }

                        if (outsideVerts.Count > 0 && insideCount > outsideVerts.Count)
                        {
                            var cBvh = fragmentRestrictedBvh.TryGetValue(tsi, out var crBvh)
                                ? crBvh : shellUv0Bvh[chosenSrc];
                            var cFaces = fragmentRestrictedFaces.TryGetValue(tsi, out var crFaces)
                                ? crFaces : srcShells[chosenSrc].faceIndices;
                            int coherenceFixed = 0;

                            foreach (int vi in outsideVerts)
                            {
                                if (vi >= tUv0.Length) continue;
                                Vector2 tUv = tUv0[vi];
                                int bestF = -1;
                                float bestU = 0, bestV = 0, bestW = 0;

                                if (cBvh != null)
                                {
                                    Vector3 tNrm = (tNormals != null && vi < tNormals.Length)
                                        ? tNormals[vi] : Vector3.zero;
                                    var hit = tNrm.sqrMagnitude > 0.5f
                                        ? cBvh.FindNearestNormalFiltered(tUv, tNrm, triNormal, 0.0f)
                                        : cBvh.FindNearest(tUv);
                                    bestF = hit.faceIndex;
                                    bestU = hit.u; bestV = hit.v; bestW = hit.w;
                                }
                                else
                                {
                                    float bestDSq = float.MaxValue;
                                    for (int fi = 0; fi < cFaces.Count; fi++)
                                    {
                                        int f = cFaces[fi];
                                        float dSq = PointToTri2D(tUv, triUv0A[f], triUv0B[f], triUv0C[f],
                                            out float u, out float v, out float w);
                                        if (dSq < bestDSq)
                                        { bestDSq = dSq; bestF = f; bestU = u; bestV = v; bestW = w; }
                                        if (bestDSq < 1e-8f) break;
                                    }
                                }

                                if (bestF >= 0)
                                {
                                    bestMergedUv2[vi] = triUv2A[bestF] * bestU
                                                      + triUv2B[bestF] * bestV
                                                      + triUv2C[bestF] * bestW;
                                    coherenceFixed++;
                                }
                            }

                            if (coherenceFixed > 0)
                                UvtLog.Info($"[GroupedTransfer]   t{tsi}: coherence fix " +
                                    $"({coherenceFixed}/{outsideVerts.Count} outlier verts " +
                                    $"re-projected to src{chosenSrc})");
                        }
                    }

                    int faceCount = tShell.faceIndices.Count;
                    result.targetShellIssues[tsi] = bestMergedIssues;
                    result.targetShellMethod[tsi] = 2; // merged

                    // Reject gate: if >50% faces have issues, don't write garbage UV2.
                    if (bestMergedIssues > faceCount / 2)
                    {
                        if (force3D && bestMergedUv2 != null && bestMergedUv2.Count > 0)
                        {
                            // Force3D shells: accept degraded UV2 rather than leaving holes.
                            // These were forced to merged+3D by dedup — degenerate UV2 in the
                            // correct region is better than (0,0) which creates lightmap seams.
                            chosenUv2 = bestMergedUv2;
                            result.targetShellStatus[tsi] = ShellStatus.Poor;
                            shellsMerged++;
                            result.consistencyCorrected += bestMergedConsistencyFixes;
                            UvtLog.Warn($"[GroupedTransfer]   t{tsi} force3D-accepted({faceCount}f): " +
                                $"{bestMergedIssues} issues (>{faceCount / 2} threshold) — UV2 written as poor");

                            // ── Edge-based expansion for degenerate UV2 ──
                            // When 3D projection collapses all vertices to a line/point,
                            // expand the degenerate axis using the shell's 3D edge proportions.
                            if (chosenUv2.Count >= 3 && chosenSrc >= 0)
                            {
                                Vector2 dgMin = new Vector2(float.MaxValue, float.MaxValue);
                                Vector2 dgMax = new Vector2(float.MinValue, float.MinValue);
                                foreach (var kv in chosenUv2)
                                {
                                    dgMin = Vector2.Min(dgMin, kv.Value);
                                    dgMax = Vector2.Max(dgMax, kv.Value);
                                }
                                float dgW = dgMax.x - dgMin.x, dgH = dgMax.y - dgMin.y;
                                float dgLong = Mathf.Max(dgW, dgH);
                                float dgShort = Mathf.Min(dgW, dgH);

                                if (dgShort < dgLong * 0.01f && dgLong > 1e-6f)
                                {
                                    bool xIsLong = dgW >= dgH;

                                    // Find vertex pair spanning the non-degenerate axis
                                    int dgA = -1, dgB = -1;
                                    float dgSpan = 0;
                                    var dgKeys = new List<int>(chosenUv2.Keys);
                                    for (int i = 0; i < dgKeys.Count; i++)
                                    for (int j = i + 1; j < dgKeys.Count; j++)
                                    {
                                        float s = xIsLong
                                            ? Mathf.Abs(chosenUv2[dgKeys[i]].x - chosenUv2[dgKeys[j]].x)
                                            : Mathf.Abs(chosenUv2[dgKeys[i]].y - chosenUv2[dgKeys[j]].y);
                                        if (s > dgSpan) { dgSpan = s; dgA = dgKeys[i]; dgB = dgKeys[j]; }
                                    }

                                    if (dgA >= 0 && dgB >= 0 && dgA < tVerts.Length && dgB < tVerts.Length)
                                    {
                                        float width3D = (tVerts[dgB] - tVerts[dgA]).magnitude;
                                        if (width3D > 1e-8f)
                                        {
                                            Vector3 widthDir = (tVerts[dgB] - tVerts[dgA]) / width3D;
                                            Vector3 shellNrm = tgtAvgNormal[tsi];
                                            Vector3 heightDir = Vector3.Cross(shellNrm, widthDir).normalized;
                                            if (heightDir.sqrMagnitude < 0.5f)
                                                heightDir = Vector3.Cross(Vector3.up, widthDir).normalized;

                                            // Project vertices onto height direction
                                            Vector3 c3D = Vector3.zero; int cn3 = 0;
                                            foreach (int vi in tShell.vertexIndices)
                                                if (vi < tVerts.Length) { c3D += tVerts[vi]; cn3++; }
                                            if (cn3 > 0) c3D /= cn3;

                                            float hMin = float.MaxValue, hMax = float.MinValue;
                                            var hProj = new Dictionary<int, float>();
                                            foreach (int vi in tShell.vertexIndices)
                                            {
                                                if (vi >= tVerts.Length || !chosenUv2.ContainsKey(vi)) continue;
                                                float h = Vector3.Dot(tVerts[vi] - c3D, heightDir);
                                                hProj[vi] = h;
                                                hMin = Mathf.Min(hMin, h); hMax = Mathf.Max(hMax, h);
                                            }

                                            float height3D = hMax - hMin;
                                            if (height3D > 1e-8f)
                                            {
                                                // UV2 scale from non-degenerate axis
                                                float uvScale = dgLong / width3D;
                                                float targetShort = height3D * uvScale;

                                                // Clamp to source UV2 shortest edge
                                                Vector2 sMin2 = srcUv2Min[chosenSrc];
                                                Vector2 sMax2 = srcUv2Max[chosenSrc];
                                                float srcShort = Mathf.Min(
                                                    sMax2.x - sMin2.x, sMax2.y - sMin2.y);
                                                targetShort = Mathf.Min(targetShort, srcShort);

                                                float uvCenter = xIsLong
                                                    ? (dgMin.y + dgMax.y) * 0.5f
                                                    : (dgMin.x + dgMax.x) * 0.5f;
                                                float hCenter = (hMin + hMax) * 0.5f;
                                                float hScale = targetShort / height3D;

                                                foreach (int vi in tShell.vertexIndices)
                                                {
                                                    if (!chosenUv2.ContainsKey(vi) ||
                                                        !hProj.ContainsKey(vi)) continue;
                                                    Vector2 uv = chosenUv2[vi];
                                                    float off = (hProj[vi] - hCenter) * hScale;
                                                    if (xIsLong) uv.y = uvCenter + off;
                                                    else         uv.x = uvCenter + off;
                                                    uv.x = Mathf.Clamp(uv.x, sMin2.x, sMax2.x);
                                                    uv.y = Mathf.Clamp(uv.y, sMin2.y, sMax2.y);
                                                    chosenUv2[vi] = uv;
                                                }

                                                UvtLog.Info($"[GroupedTransfer]   t{tsi}: " +
                                                    $"edge-based UV2 expansion " +
                                                    $"(height3D={height3D:F4}, " +
                                                    $"uvExpand={targetShort:F6})");
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        else
                        {
                            chosenUv2 = null; // prevent write
                            result.targetShellStatus[tsi] = ShellStatus.Rejected;
                            result.shellsRejected++;
                            shellsMerged++;
                            result.consistencyCorrected += bestMergedConsistencyFixes;
                            UvtLog.Warn($"[GroupedTransfer]   t{tsi} REJECTED({faceCount}f): " +
                                $"{bestMergedIssues} issues (>{faceCount / 2} threshold) — UV2 not written");
                        }
                    }
                    else
                    {
                        chosenUv2 = bestMergedUv2;
                        shellsMerged++;
                        result.consistencyCorrected += bestMergedConsistencyFixes;
                        if (!bestWasConstrained && !force3D) allSourceRegions.Add(UvBounds(chosenUv2));
                        if (smallShellRescued) outsideSourceRegions.Add(UvBounds(chosenUv2));
                        string mergedLabel = "all-source";
                        if (force3D) mergedLabel = "3D-primary";
                        else if (bestWasConstrained) mergedLabel = "src-constrained";
                        else if (smallShellRescued) mergedLabel = "small-shell rescue";
                        UvtLog.Info($"[GroupedTransfer]   t{tsi} merged({faceCount}f): " +
                            $"{mergedLabel} ({bestMergedIssues} issues)");
                    }
                }
                else
                {
                    // ── Non-merged shell: try similarity transform first ──
                    var xf = srcTransforms[chosenSrc];

                    Dictionary<int, Vector2> uv2_transform = null;
                    int issuesTransform = int.MaxValue;
                    // The similarity before its out-of-bounds vertices are clamped
                    Dictionary<int, Vector2> uv2_transformUnclamped = null;
                    int issuesTransformUnclamped = int.MaxValue;

                    if (xf.valid)
                    {
                        uv2_transform = new Dictionary<int, Vector2>();
                        foreach (int vi in tShell.vertexIndices)
                        {
                            if (vi >= tUv0.Length) continue;
                            uv2_transform[vi] = xf.Apply(tUv0[vi]);
                        }
                        issuesTransform = CountShellIssues(tShell.faceIndices, tgtTris, tVerts, uv2_transform);

                        // Penalize xform if it extrapolates beyond source shell's UV2 bounds.
                        // Extrapolation is the primary cause of cross-source UV2 overlaps,
                        // since interp stays within source UV2 convex hull by construction.
                        float kOobMargin = uv2OobMargin;
                        Vector2 srcBMin2 = srcUv2Min[chosenSrc];
                        Vector2 srcBMax2 = srcUv2Max[chosenSrc];
                        Vector2 xfBMin = new Vector2(float.MaxValue, float.MaxValue);
                        Vector2 xfBMax = new Vector2(float.MinValue, float.MinValue);
                        int xfOob = 0;
                        foreach (var kv in uv2_transform)
                        {
                            Vector2 uv = kv.Value;
                            xfBMin = Vector2.Min(xfBMin, uv);
                            xfBMax = Vector2.Max(xfBMax, uv);
                            if (uv.x < srcBMin2.x - kOobMargin || uv.x > srcBMax2.x + kOobMargin ||
                                uv.y < srcBMin2.y - kOobMargin || uv.y > srcBMax2.y + kOobMargin)
                                xfOob++;
                        }
                        if (xfOob > 0)
                        {
                            // Check if extrapolated region crosses into another source
                            // shell's UV2 AABB — if so, force interp to prevent overlap.
                            bool crossesOther = false;
                            for (int si = 0; si < srcShells.Count; si++)
                            {
                                if (si == chosenSrc) continue;
                                if (xfBMin.x < srcUv2Max[si].x && xfBMax.x > srcUv2Min[si].x &&
                                    xfBMin.y < srcUv2Max[si].y && xfBMax.y > srcUv2Min[si].y)
                                {
                                    crossesOther = true;
                                    issuesTransform = int.MaxValue;
                                    break;
                                }
                            }
                            if (!crossesOther)
                            {
                                uv2_transformUnclamped = new Dictionary<int, Vector2>(uv2_transform);
                                issuesTransformUnclamped = issuesTransform;
                                // Doesn't cross another shell, but still OOB — clamp to source AABB
                                Vector2 cMin = srcBMin2 - new Vector2(kOobMargin, kOobMargin);
                                Vector2 cMax = srcBMax2 + new Vector2(kOobMargin, kOobMargin);
                                var oobKeys = new List<int>();
                                foreach (var kv in uv2_transform)
                                {
                                    Vector2 uv = kv.Value;
                                    if (uv.x < cMin.x || uv.x > cMax.x || uv.y < cMin.y || uv.y > cMax.y)
                                        oobKeys.Add(kv.Key);
                                }
                                foreach (int vi in oobKeys)
                                {
                                    Vector2 uv = uv2_transform[vi];
                                    uv.x = Mathf.Clamp(uv.x, cMin.x, cMax.x);
                                    uv.y = Mathf.Clamp(uv.y, cMin.y, cMax.y);
                                    uv2_transform[vi] = uv;
                                }
                                issuesTransform += xfOob;
                            }
                        }
                    }

                    // Candidate B: per-vertex UV0 interpolation (BVH + normal filtering for thin details)
                    var uv2_interp = new Dictionary<int, Vector2>();
                    bool canRecover = sourceAtlasRecoveryAllowed && !sharedSources.Contains(chosenSrc)
                        && !fragmentRestrictedFaces.ContainsKey(tsi) && !srcPartitions[chosenSrc].hasOverlap;
                    var uv2_unfiltered = new Dictionary<int, Vector2>();
                    int normalFallbackVertices = 0;
                    // Use fragment-restricted BVH when available (shared source with
                    // non-overlapping UV0 fragments) to prevent cross-fragment UV2 bleed
                    var srcBvh = fragmentRestrictedBvh.TryGetValue(tsi, out var rBvh)
                        ? rBvh : shellUv0Bvh[chosenSrc]; // may be null for small shells
                    if (exactSourceVertices[chosenSrc] == null)
                        exactSourceVertices[chosenSrc] = ExactVertexUvs(srcShells[chosenSrc], srcVerts, srcUv0, srcUv2);
                    // A source folding over its own UV0 has a layer per side of the fold
                    var foldLayers = fragmentRestrictedFaces.ContainsKey(tsi) ? null : partitionBvh[chosenSrc];
                    foreach (int vi in tShell.vertexIndices)
                    {
                        if (vi >= tUv0.Length) continue;
                        Vector2 tUv = tUv0[vi];
                        // A retained source vertex needs no projection. UV0 alone may
                        // identify several corners of a fold or a degenerate triangle.
                        if (exactSourceVertices[chosenSrc].TryGetValue((tVerts[vi], tUv), out var exactUv)) {
                            uv2_interp[vi] = exactUv;
                            uv2_unfiltered[vi] = exactUv;
                            continue;
                        }
                        int bestF; float bestU, bestV, bestW;
                        Vector3 vertexNormal = (tNormals != null && vi < tNormals.Length) ? tNormals[vi] : Vector3.zero;
                        var vertexBvh = FoldLayerBvh(srcPartitions[chosenSrc], foldLayers, shellBvh3D[chosenSrc],
                            shellBvh3DFaceMap[chosenSrc], shellBvh3DFaceNormals[chosenSrc], tVerts[vi], vertexNormal) ?? srcBvh;

                        if (vertexBvh != null)
                        {
                            // BVH lookup with normal filtering for thin wall disambiguation
                            Vector3 tNrm = vertexNormal;
                            TriangleBvh2D.HitResult2D hit;
                            if (tNrm.sqrMagnitude > 0.5f)
                                hit = vertexBvh.FindNearestNormalFiltered(tUv, tNrm, triNormal, kNormalDotMin);
                            else
                                hit = vertexBvh.FindNearest(tUv);
                            bestF = hit.faceIndex; bestU = hit.u; bestV = hit.v; bestW = hit.w;
                        }
                        else
                        {
                            // Linear scan for small shells (with inline normal check)
                            float bestDSq = float.MaxValue;
                            float bestDSqFiltered = float.MaxValue;
                            bestF = -1; bestU = 0; bestV = 0; bestW = 0;
                            int bestFFiltered = -1;
                            float bestUF = 0, bestVF = 0, bestWF = 0;
                            Vector3 tNrm = (tNormals != null && vi < tNormals.Length)
                                ? tNormals[vi] : Vector3.zero;
                            bool hasNrm = tNrm.sqrMagnitude > 0.5f;
                            for (int fi = 0; fi < srcFacesChosen.Count; fi++)
                            {
                                int f = srcFacesChosen[fi];
                                float dSq = PointToTri2D(tUv, triUv0A[f], triUv0B[f], triUv0C[f],
                                    out float u, out float v, out float w);
                                if (dSq < bestDSq)
                                { bestDSq = dSq; bestF = f; bestU = u; bestV = v; bestW = w; }
                                if (hasNrm && Vector3.Dot(triNormal[f], tNrm) >= kNormalDotMin && dSq < bestDSqFiltered)
                                { bestDSqFiltered = dSq; bestFFiltered = f; bestUF = u; bestVF = v; bestWF = w; }
                            }
                            // Prefer normal-filtered result
                            if (bestFFiltered >= 0)
                            { bestF = bestFFiltered; bestU = bestUF; bestV = bestVF; bestW = bestWF; }
                        }

                        if (bestF >= 0)
                            uv2_interp[vi] = triUv2A[bestF] * bestU
                                           + triUv2B[bestF] * bestV
                                           + triUv2C[bestF] * bestW;
                        if (!canRecover) continue;
                        int rawFace = -1; float rawU = 0, rawV = 0, rawW = 0;
                        float rawDistance = float.MaxValue;
                        if (srcBvh != null) {
                            var raw = srcBvh.FindNearest(tUv);
                            rawFace = raw.faceIndex; rawU = raw.u; rawV = raw.v; rawW = raw.w; rawDistance = raw.distSq;
                        }
                        else foreach (int face in srcFacesChosen) {
                            float distance = PointToTri2D(tUv, triUv0A[face], triUv0B[face], triUv0C[face], out float u, out float v, out float w);
                            if (distance < rawDistance) { rawFace = face; rawDistance = distance; rawU = u; rawV = v; rawW = w; }
                        }
                        if (rawFace >= 0) {
                            uv2_unfiltered[vi] = triUv2A[rawFace] * rawU + triUv2B[rawFace] * rawV + triUv2C[rawFace] * rawW;
                            float filteredDistance = bestF >= 0
                                ? PointToTri2D(tUv, triUv0A[bestF], triUv0B[bestF], triUv0C[bestF], out _, out _, out _) : float.MaxValue;
                            if (filteredDistance > Mathf.Max(rawDistance * 4f, 1e-8f)) ++normalFallbackVertices;
                        }
                    }

                    int issuesInterp = CountShellIssues(tShell.faceIndices, tgtTris, tVerts, uv2_interp);
                    var interpQuality = TransferCandidateQuality.Measure(tShell, tgtTris, tVerts, uv2_interp, scanOverlap: false);
                    bool recoverQuality = interpQuality.NeedsRecovery;
                    var projectionTrace = trace?.ForShell(tsi);
                    if (projectionTrace != null) projectionTrace.normalFallbackVertices = normalFallbackVertices;

                    // A LOD may move an authored trim strip to another UV0 row.
                    // Raw nearest-UV queries then all land on the source boundary.
                    // Align only a substantially disjoint clean chart, never a
                    // fragment or stacked/shared source whose region is ambiguous.
                    bool alignedInterpolation = false;
                    bool geometricInterpolation = false;
                    if (issuesInterp > 0 && !sharedSources.Contains(chosenSrc)
                        && !fragmentRestrictedBvh.ContainsKey(tsi) && !srcPartitions[chosenSrc].hasOverlap
                        && TryAlignDisplacedUv0(tShell, srcShells[chosenSrc], tUv0, tNormals,
                            srcFacesChosen, srcBvh, triNormal, triUv0A, triUv0B, triUv0C,
                            triUv2A, triUv2B, triUv2C, out var aligned))
                    {
                        int alignedIssues = CountShellIssues(tShell.faceIndices, tgtTris, tVerts, aligned);
                        if (alignedIssues < issuesInterp && !CandidateHasOverlap(tShell, tgtTris, aligned)) {
                            uv2_interp = aligned; issuesInterp = alignedIssues;
                            alignedInterpolation = true;
                        }
                    }

                    if (issuesInterp > 0 && !sharedSources.Contains(chosenSrc)
                        && !fragmentRestrictedFaces.ContainsKey(tsi) && !srcPartitions[chosenSrc].hasOverlap)
                    {
                        var geometric = ProjectCleanChart(tShell, tVerts, tNormals, srcFacesChosen,
                            shellBvh3D[chosenSrc], shellBvh3DFaceMap[chosenSrc], shellBvh3DFaceNormals[chosenSrc],
                            triPosA, triPosB, triPosC, triNormal, triUv2A, triUv2B, triUv2C);
                        int geometricIssues = CountShellIssues(tShell.faceIndices, tgtTris, tVerts, geometric);
                        if (geometricIssues < issuesInterp && !CandidateHasOverlap(tShell, tgtTris, geometric)) {
                            uv2_interp = geometric; issuesInterp = geometricIssues;
                            alignedInterpolation = false; geometricInterpolation = true;
                        }
                    }

                    // Clamping presses the similarity's outside vertices onto the source's UV2
                    // box, as interpolation presses them onto its UV0 boundary, and both collapse
                    // faces there. The unclamped similarity is taken when the source's UV2 is
                    // that similarity of its UV0 within half a texel (a chart reparameterized
                    // in UV2, such as an ARAP-relaxed stretched chart, is not, and its UV0
                    // would bring the stretch back), it has fewer issues, stays in the atlas,
                    // stretches no face past the source chart's worst (or 4:1), does not fold,
                    // its bounds meet no other source (as checked above) nor a shell placed
                    // outside the sources, and its faces overlap no other mesh of the source atlas.
                    var clampedTransform = uv2_transform;
                    int clampedIssues = issuesTransform;
                    bool unclampedSimilarity = false;
                    if (uv2_transformUnclamped != null && xf.residual <= similarityResidualTolerance
                        && issuesTransformUnclamped < issuesInterp && issuesTransformUnclamped < issuesTransform
                        && InUnitSquare(uv2_transformUnclamped, uv2BoundsTolerance)
                        && !MeetsRegions(UvBounds(uv2_transformUnclamped), outsideSourceRegions, allSourceRegions, force3DUsedRegions)
                        && WorstStretch(tShell.faceIndices, tgtTris, tVerts,
                            vertex => uv2_transformUnclamped.TryGetValue(vertex, out var point) ? point : default)
                            <= System.Math.Max(4, SourceWorstStretch(chosenSrc))
                        && !CandidateHasOverlap(tShell, tgtTris, uv2_transformUnclamped)
                        && !MeetsAtlasNeighbours(tShell, tgtTris, uv2_transformUnclamped, atlasNeighbours))
                    {
                        uv2_transform = uv2_transformUnclamped;
                        issuesTransform = issuesTransformUnclamped;
                        unclampedSimilarity = true;
                    }

                    // A corrected curved-chart match can still fold during a
                    // normal-filtered UV0 query. On equal face-issue counts, use
                    // the existing transform only when its overlap scan is clean
                    // and interpolation has overlaps (or cannot certify its scan).
                    bool PrefersTransform(Dictionary<int, Vector2> transform, int issues) => transform != null
                        && (issues < issuesInterp || (issues == issuesInterp && tgtExactAreaProtected[tsi]
                            && !CandidateHasOverlap(tShell, tgtTris, transform)
                            && CandidateHasOverlap(tShell, tgtTris, uv2_interp)));
                    bool preferTransform = PrefersTransform(uv2_transform, issuesTransform);
                    if (preferTransform)
                    {
                        chosenUv2 = uv2_transform;
                        shellsTransform++;
                        result.targetShellMethod[tsi] = 1; // xform
                        result.targetShellIssues[tsi] = issuesTransform;
                        if (unclampedSimilarity) {
                            UvtLog.Info($"[GroupedTransfer] t{tsi}: unclamped similarity of src{chosenSrc} " +
                                $"({issuesTransform} issues, interpolation {issuesInterp})");
                        }
                    }
                    else
                    {
                        chosenUv2 = uv2_interp;
                        shellsInterpolation++;
                        result.targetShellMethod[tsi] = 0; // interp
                        result.targetShellIssues[tsi] = issuesInterp;
                        if (alignedInterpolation) {
                            result.shellsUv0Aligned++;
                            UvtLog.Info($"[GroupedTransfer] t{tsi}: aligned displaced UV0 to src{chosenSrc} ({issuesInterp} issues)");
                        }
                        if (geometricInterpolation) {
                            result.shellsGeometryFallback++;
                            UvtLog.Info($"[GroupedTransfer] t{tsi}: geometry fallback to src{chosenSrc} ({issuesInterp} issues)");
                        }
                    }

                    // Keep the existing candidate on a tradeoff. A replacement must
                    // improve the complete shell without adding collapse, stretch or folds.
                    if (projectionTrace != null) projectionTrace.projectionMethod = preferTransform ? "similarity"
                        : geometricInterpolation ? "geometry" : alignedInterpolation ? "uv0-aligned" : "uv0-filtered";
                    if (recoverQuality && canRecover) {
                        var selectedQuality = TransferCandidateQuality.Measure(tShell, tgtTris, tVerts, chosenUv2);
                        trace?.RecordProjection(projectionTrace, "legacy-selected", chosenSrc, chosenUv2, selectedQuality);
                        if (normalFallbackVertices > 0) {
                            var rawQuality = TransferCandidateQuality.Measure(tShell, tgtTris, tVerts, uv2_unfiltered);
                            trace?.RecordProjection(projectionTrace, "uv0-unfiltered", chosenSrc, uv2_unfiltered, rawQuality);
                            if (rawQuality.Improves(selectedQuality)) {
                                chosenUv2 = uv2_unfiltered; selectedQuality = rawQuality;
                                if (result.targetShellMethod[tsi] == 1) { --shellsTransform; ++shellsInterpolation; }
                                result.targetShellMethod[tsi] = 0;
                                if (projectionTrace != null) projectionTrace.projectionMethod = "uv0-unfiltered";
                            }
                        }
                        var geometryUv = ProjectCleanChart(tShell, tVerts, tNormals, srcFacesChosen,
                            shellBvh3D[chosenSrc], shellBvh3DFaceMap[chosenSrc], shellBvh3DFaceNormals[chosenSrc],
                            triPosA, triPosB, triPosC, triNormal, triUv2A, triUv2B, triUv2C);
                        var geometryQuality = TransferCandidateQuality.Measure(tShell, tgtTris, tVerts, geometryUv);
                        trace?.RecordProjection(projectionTrace, "geometry", chosenSrc, geometryUv, geometryQuality);
                        if (geometryQuality.Improves(selectedQuality)) {
                            chosenUv2 = geometryUv; selectedQuality = geometryQuality;
                            if (result.targetShellMethod[tsi] == 1) { --shellsTransform; ++shellsInterpolation; }
                            result.targetShellMethod[tsi] = 0;
                            if (!geometricInterpolation) ++result.shellsGeometryFallback;
                            if (projectionTrace != null) projectionTrace.projectionMethod = "geometry";
                        }
                        result.targetShellIssues[tsi] = selectedQuality.issues;
                    }
                    // Reserve the unclamped similarity's bounds only if recovery kept it, and
                    // keep the layout the shell had without it for the check of its siblings
                    if (preferTransform && unclampedSimilarity && ReferenceEquals(chosenUv2, uv2_transform))
                    {
                        outsideSourceRegions.Add(UvBounds(uv2_transform));
                        bool clampedWins = PrefersTransform(clampedTransform, clampedIssues);
                        unclampedFallbacks[tsi] = (clampedWins ? clampedTransform : uv2_interp,
                            clampedWins ? clampedIssues : issuesInterp, clampedWins, alignedInterpolation, geometricInterpolation);
                    }
                }

                // Write chosen UV2
                int srcForLog = chosenSrc >= 0 ? chosenSrc : -1;
                if (chosenUv2 != null)
                {
                    // The overlap fall-through may have moved chosenSrc. The AABB safety
                    // net, planar recovery, classification and next-LOD hints read the
                    // shell's source: it is the one its written UV2 came from.
                    result.targetShellToSourceShell[tsi] = chosenSrc;
                    foreach (var kv in chosenUv2)
                    {
                        result.uv2[kv.Key] = kv.Value;
                        result.vertexToSourceShell[kv.Key] = srcForLog;
                        transferred++;
                    }

                    // Claim source for overlap group dedup — prevents other
                    // targets from using the same source and creating UV2 overlap.
                    if (chosenSrc >= 0 && srcShellOverlapMembers[chosenSrc] != null)
                        overlapClaimedSources.Add(chosenSrc);
                }
            }

            // ── An unclamped similarity stays clear of the mesh's other shells ──
            // Shells that share its source chart are interpolated into that chart before or
            // after it, and neither its choice nor the placed regions see them. Once every
            // shell is placed, one that overlaps the others in more face pairs than the
            // layout it had without the similarity takes that layout.
            foreach (var kv in unclampedFallbacks)
            {
                int tsi = kv.Key;
                var fallback = kv.Value;
                var tShell = tgtShells[tsi];
                int pairs = OtherShellPairs(tShell, tsi, tgtTris, result.uv2, result.faceToTargetShell,
                    ShellCandidate(tShell, result.uv2));
                if (pairs == 0) continue;
                // A scan that does not finish cannot certify the similarity: the shell takes its fallback
                bool counted = pairs != int.MaxValue;
                int fallbackPairs = counted
                    ? OtherShellPairs(tShell, tsi, tgtTris, result.uv2, result.faceToTargetShell, fallback.uv2) : 0;
                if (counted && fallbackPairs >= pairs) continue;
                foreach (var point in fallback.uv2) result.uv2[point.Key] = point.Value;
                result.targetShellIssues[tsi] = fallback.issues;
                if (!fallback.transform)
                {
                    result.targetShellMethod[tsi] = 0;
                    --shellsTransform; ++shellsInterpolation;
                    if (fallback.aligned) result.shellsUv0Aligned++;
                    if (fallback.geometric) result.shellsGeometryFallback++;
                    var shellTrace = trace?.ForShell(tsi);
                    if (shellTrace != null) shellTrace.projectionMethod = fallback.geometric ? "geometry"
                        : fallback.aligned ? "uv0-aligned" : "uv0-filtered";
                }
                string overlap = counted ? $"overlaps other shells in {pairs} pairs ({fallbackPairs} without it)"
                    : "overlap scan with other shells did not finish";
                UvtLog.Info($"[GroupedTransfer] t{tsi}: unclamped similarity {overlap}; " +
                    $"kept {(fallback.transform ? "the clamped similarity" : "interpolation")}");
            }

            // ── Post-transfer UV2 AABB safety net for merged shells ──
            // Catch any vertex whose UV2 escaped the matched source's UV2 region.
            // This can happen through multiple code paths (overlap composite, standard
            // merged all-source fallback, 3D projection, etc.). Re-project outlier
            // vertices from the source's UV0 faces to bring them back into the correct region.
            //
            // Each vertex moves on its own while the rest of its faces stay, so a re-projection
            // can turn faces into slivers. A shell's re-projection is therefore judged as one
            // change by the corpus metrics (ShellLayoutScore): through the source's UV0 BVH it is
            // kept unless the transferred layout is no worse in every metric and better in one;
            // a source too small for a BVH is scanned, and its re-projection is kept only when
            // it is that much better than the transferred layout.
            {
                int totalOutlierVerts = 0;
                ShellLayoutScore meshStretch = null;
                int[] faceShell = null;
                var moved = new List<(int vertex, Vector2 uv)>();
                for (int tsi = 0; tsi < tgtShells.Count; tsi++)
                {
                    if (result.targetShellMethod[tsi] != 2) continue; // only merged shells
                    int src = result.targetShellToSourceShell[tsi];
                    if (src < 0) continue;

                    Vector2 sMin = srcUv2Min[src];
                    Vector2 sMax = srcUv2Max[src];
                    Vector2 sSize = sMax - sMin;
                    float padX = sSize.x * 0.2f;
                    float padY = sSize.y * 0.2f;
                    Vector2 allowMin = sMin - new Vector2(padX, padY);
                    Vector2 allowMax = sMax + new Vector2(padX, padY);

                    var tShell = tgtShells[tsi];
                    moved.Clear();

                    foreach (int vi in tShell.vertexIndices)
                    {
                        if (vi >= result.uv2.Length) continue;
                        Vector2 uv = result.uv2[vi];
                        if (uv.x >= allowMin.x && uv.x <= allowMax.x &&
                            uv.y >= allowMin.y && uv.y <= allowMax.y)
                            continue; // within bounds

                        // Outlier: re-project from the source's UV0 faces
                        if (vi < tUv0.Length)
                        {
                            Vector3 tNrm = (tNormals != null && vi < tNormals.Length)
                                ? tNormals[vi] : Vector3.up;
                            int f = NearestSourceUv0Face(tUv0[vi], tNrm, shellUv0Bvh[src], srcShells[src].faceIndices,
                                triNormal, triUv0A, triUv0B, triUv0C, out float hitU, out float hitV, out float hitW);
                            if (f >= 0)
                                moved.Add((vi, triUv2A[f] * hitU + triUv2B[f] * hitV + triUv2C[f] * hitW));
                        }
                    }
                    if (moved.Count == 0) continue;

                    if (faceShell == null)
                    {
                        faceShell = new int[tgtTris.Length / 3];
                        for (int f = 0; f < faceShell.Length; f++) faceShell[f] = -1;
                        for (int s = 0; s < tgtShells.Count; s++)
                            foreach (int f in tgtShells[s].faceIndices) faceShell[f] = s;
                        meshStretch = ShellLayoutScore.MeasureStretch(tgtTris, tVerts, result.uv2);
                    }
                    var neighbours = SafetyNetNeighbours(tsi, tShell, moved, faceShell, tgtTris, result.uv2);
                    var current = ShellLayoutScore.Measure(tShell.faceIndices, tShell.vertexIndices, neighbours,
                        tgtTris, tVerts, result.uv2);
                    for (int i = 0; i < moved.Count; i++)
                    {
                        var move = moved[i];
                        moved[i] = (move.vertex, result.uv2[move.vertex]);
                        result.uv2[move.vertex] = move.uv;
                    }
                    var reprojected = ShellLayoutScore.Measure(tShell.faceIndices, tShell.vertexIndices, neighbours,
                        tgtTris, tVerts, result.uv2);
                    double restWeighted = meshStretch.weightedAnisotropy - current.weightedAnisotropy;
                    double restArea = meshStretch.weightedArea - current.weightedArea;
                    bool indexed = shellUv0Bvh[src] != null;
                    bool keep = indexed
                        ? !ShellLayoutScore.Dominates(current, reprojected, restWeighted, restArea)
                        : ShellLayoutScore.Dominates(reprojected, current, restWeighted, restArea);
                    if (!keep)
                    {
                        foreach (var move in moved) result.uv2[move.vertex] = move.uv;
                        if (indexed)
                            UvtLog.Info($"[GroupedTransfer] Post-fix declined: t{tsi} — keeps its transferred layout, " +
                                $"no worse than re-projecting {moved.Count} outlier verts to src{src}");
                        continue;
                    }
                    meshStretch.weightedAnisotropy = restWeighted + reprojected.weightedAnisotropy;
                    meshStretch.weightedArea = restArea + reprojected.weightedArea;
                    UvtLog.Info($"[GroupedTransfer] Post-fix: t{tsi} — {moved.Count} outlier " +
                        $"verts re-projected to src{src} UV2 AABB");
                    totalOutlierVerts += moved.Count;
                }
                if (totalOutlierVerts > 0)
                    UvtLog.Info($"[GroupedTransfer] Post-fix total: {totalOutlierVerts} outlier verts corrected");
            }

            // ── Post-transfer UV2 overlap detection & reporting ──
            // Force3D fallback shells may land in UV2 regions occupied by other
            // shells. Previously this stage collapsed every offender to its
            // source's UV2 centroid — a "fix" that destroyed the shell: 40
            // faces sharing one UV2 point bake into a single lightmap pixel,
            // far worse than the bleeding the collapse was meant to prevent.
            //
            // We now only DETECT and report the overlap, leaving the shell's
            // 3D-projected UV2 layout intact. The bake gets some bleeding for
            // the offending shells but each face still owns a distinct texel.
            // A proper free-space relocator (preserving shell shape) is the
            // right long-term fix — until then, bleeding beats collapse.
            {
                var shellUv2Min = new Vector2[tgtShells.Count];
                var shellUv2Max = new Vector2[tgtShells.Count];
                var shellHasUv2 = new bool[tgtShells.Count];
                for (int tsi = 0; tsi < tgtShells.Count; tsi++)
                {
                    Vector2 sMin = new Vector2(float.MaxValue, float.MaxValue);
                    Vector2 sMax = new Vector2(float.MinValue, float.MinValue);
                    bool hasAny = false;
                    foreach (int vi in tgtShells[tsi].vertexIndices)
                    {
                        if (vi >= result.uv2.Length) continue;
                        Vector2 uv = result.uv2[vi];
                        if (uv.x == 0f && uv.y == 0f && result.targetShellStatus[tsi] == ShellStatus.Rejected)
                            continue;
                        sMin = Vector2.Min(sMin, uv);
                        sMax = Vector2.Max(sMax, uv);
                        hasAny = true;
                    }
                    shellUv2Min[tsi] = sMin;
                    shellUv2Max[tsi] = sMax;
                    shellHasUv2[tsi] = hasAny;
                }

                int overlapsReported = 0;
                for (int tsi = 0; tsi < tgtShells.Count; tsi++)
                {
                    if (!tgtForce3DFallback[tsi]) continue;
                    if (!shellHasUv2[tsi]) continue;

                    int firstOverlapWith = -1;
                    for (int tsj = 0; tsj < tgtShells.Count; tsj++)
                    {
                        if (tsj == tsi) continue;
                        if (!shellHasUv2[tsj]) continue;
                        if (tgtForce3DFallback[tsj]) continue;

                        if (shellUv2Min[tsi].x < shellUv2Max[tsj].x &&
                            shellUv2Max[tsi].x > shellUv2Min[tsj].x &&
                            shellUv2Min[tsi].y < shellUv2Max[tsj].y &&
                            shellUv2Max[tsi].y > shellUv2Min[tsj].y)
                        {
                            firstOverlapWith = tsj;
                            break;
                        }
                    }

                    if (firstOverlapWith >= 0)
                    {
                        overlapsReported++;
                        result.shellsOverlapFixed++;
                        UvtLog.Warn($"[GroupedTransfer] UV2 overlap: t{tsi} (force3D fallback) " +
                            $"overlaps t{firstOverlapWith} — leaving UV2 untouched " +
                            $"(bleeding > collapse; consider re-unwrapping in DCC)");
                    }
                }
                if (overlapsReported > 0)
                    UvtLog.Warn($"[GroupedTransfer] UV2 overlap: {overlapsReported} force3D shells " +
                        $"have overlapping UV2 with non-fallback shells (lightmap bleeding likely)");
            }

            result.verticesTransferred = transferred;
            result.shellsMatched = shellsMatched;
            result.shellsTransform = shellsTransform;
            result.shellsInterpolation = shellsInterpolation;
            result.shellsMerged = shellsMerged;

            UvtLog.Info($"[GroupedTransfer] '{targetMeshName}': " +
                $"{tgtShells.Count} target → {shellsMatched} matched " +
                $"(xform:{shellsTransform} interp:{shellsInterpolation} merged:{shellsMerged}), " +
                $"{transferred}/{vertCount} verts" +
                (result.dedupConflicts > 0
                    ? $" (dedup:{result.dedupConflicts})"
                    : "") +
                (result.consistencyCorrected > 0
                    ? $" (consistency-corrected:{result.consistencyCorrected})"
                    : ""));
            // Per-shell UV2 fingerprint: hash of UV2 values for cross-branch
            // comparison. Logs centroid + hash so users can diff logs between
            // branches to find which specific shells produce different UV2.
            // Computed pre-topology so the values match the raw Phase 3 output;
            // the post-topology pass below recomputes duplicate-pair counts on
            // the FINAL UV2 (topology can shift a few verts and break the early
            // hash, but it preserves the gross shell placement that this log
            // line is useful for diffing).
            {
                var fpSb = new System.Text.StringBuilder();
                fpSb.Append($"[GroupedTransfer] UV2 fingerprint '{targetMeshName}':");
                for (int tsi2 = 0; tsi2 < tgtShells.Count; tsi2++)
                {
                    var shell = tgtShells[tsi2];
                    float sumX = 0, sumY = 0;
                    int cnt = 0;
                    uint hash = 2166136261u;
                    foreach (int vi in shell.vertexIndices)
                    {
                        if (vi >= result.uv2.Length) continue;
                        var uv = result.uv2[vi];
                        sumX += uv.x; sumY += uv.y; cnt++;
                        // Quantize to 5 decimal places for stable hash
                        int qx = Mathf.RoundToInt(uv.x * 100000f);
                        int qy = Mathf.RoundToInt(uv.y * 100000f);
                        unchecked
                        {
                            hash = (hash ^ (uint)qx) * 16777619u;
                            hash = (hash ^ (uint)qy) * 16777619u;
                        }
                    }
                    if (cnt > 0)
                        fpSb.Append($" t{tsi2}={hash:X8}({sumX / cnt:F4},{sumY / cnt:F4})");
                }
                UvtLog.Info(fpSb.ToString());
            }

            if (trace != null)
                for (int tsi = 0; tsi < tgtShells.Count; ++tsi) {
                    var shellTrace = trace.ForShell(tsi);
                    if (shellTrace != null) shellTrace.beforeTopologyQuality = TransferCandidateQuality.Measure(
                        tgtShells[tsi], tgtTris, tVerts, ShellCandidate(tgtShells[tsi], result.uv2));
                }

            // ── Shell topology consistency: detect & fix displaced vertices ──
            EnforceShellTopologyOnUv2(result.uv2, tVerts, tgtTris, tgtShells);
            // Snapshot the per-call topology counters into the result so downstream
            // consumers (BenchmarkRecorder) get accurate per-target values; the
            // static LastTopology* fields get overwritten on the next Transfer call.
            result.topologyIterations = LastTopologyIterations;
            result.topologyFixed      = LastTopologyFixed;
            result.topologyCapHit     = LastTopologyCapHit;

            if (!RecoverFinalProjection(result,(tgtShells,tgtTris,tVerts),
                (srcShells,srcTris,srcVerts,srcUv2),trace,
                System.Math.Max(sourceAtlasWidth,sourceAtlasHeight),boundaryToleranceTexels,atlasNeighbours))
                return CancelTransfer(result);

            // ── Classify all shells ──
            int statusAccepted = 0, statusDegraded = 0, statusPoor = 0, statusRejected = 0, statusUnmatched = 0;
            for (int tsi = 0; tsi < tgtShells.Count; tsi++)
            {
                // Already classified as Rejected in the merge gate above
                if (result.targetShellStatus[tsi] == ShellStatus.Rejected)
                {
                    statusRejected++;
                    continue;
                }
                if (CollapsedToPoint(tgtShells[tsi], tgtTris, tVerts, result.uv2)) result.shellsCollapsedToPoint++;

                int src = result.targetShellToSourceShell[tsi];
                if (src < 0)
                {
                    result.targetShellStatus[tsi] = ShellStatus.Unmatched;
                    statusUnmatched++;
                    continue;
                }

                var finalUv = ShellCandidate(tgtShells[tsi], result.uv2);
                var finalQuality = TransferCandidateQuality.Measure(tgtShells[tsi], tgtTris, tVerts, finalUv);
                int issues = Mathf.Max(finalQuality.issues, finalQuality.stretchedFaces + finalQuality.invalidFaces);
                if (finalQuality.overlapPairs > 0 || !finalQuality.overlapScanComplete) issues = Mathf.Max(issues, 1);
                result.targetShellIssues[tsi] = issues;
                var shellTrace = trace?.ForShell(tsi);
                if (shellTrace != null) shellTrace.finalQuality = finalQuality;
                int faceCount = tgtShells[tsi].faceIndices.Count;
                float ratio = faceCount > 0 ? (float)issues / faceCount : 0f;

                if (issues == 0)
                {
                    result.targetShellStatus[tsi] = ShellStatus.Accepted;
                    statusAccepted++;
                }
                else if (ratio <= 0.3f)
                {
                    result.targetShellStatus[tsi] = ShellStatus.Degraded;
                    statusDegraded++;
                }
                else
                {
                    result.targetShellStatus[tsi] = ShellStatus.Poor;
                    statusPoor++;
                }
            }

            LogShellQuality(statusAccepted, statusDegraded, statusPoor, statusRejected, statusUnmatched, result.shellsCollapsedToPoint);

            // ── Visual-defect counters (computed on the FINAL UV2) ──
            // Post-topology so duplicate-pair detection runs on the bytes that
            // will actually be written to mesh.uv2 — topology can nudge verts
            // and an early hash would be stale. Severe-mismatch also lives
            // here so all sweep-scoring counters share one consistent snapshot
            // taken after Phase 2 and Phase 3 are fully done.
            {
                // (A) UV2 duplicate-pair count — combinatorial per hash group.
                //     For a group of k shells with identical hash, the number
                //     of colliding pairs is k*(k-1)/2. Previously the code
                //     counted "extras beyond first" (k-1), under-reporting
                //     groups of 3+ shells. Rejected/Unmatched are excluded
                //     so the "empty hash" at (0,0) doesn't inflate the count.
                var hashGroupSize = new Dictionary<uint, int>(tgtShells.Count);
                for (int tsi2 = 0; tsi2 < tgtShells.Count; tsi2++)
                {
                    if (tsi2 < result.targetShellStatus.Length)
                    {
                        var status = result.targetShellStatus[tsi2];
                        if (status == ShellStatus.Rejected || status == ShellStatus.Unmatched)
                            continue;
                    }
                    var shell = tgtShells[tsi2];
                    // Hash the SET of quantized UV2 positions, not the order
                    // we happen to visit verts in. vertexIndices was populated
                    // from a HashSet<int> upstream, so two shells with the
                    // same UV2 layout but different HashSet iteration order
                    // would otherwise hash differently and miss the duplicate.
                    var quantized = new List<(int qx, int qy)>(shell.vertexIndices.Count);
                    foreach (int vi in shell.vertexIndices)
                    {
                        if (vi >= result.uv2.Length) continue;
                        var uv = result.uv2[vi];
                        quantized.Add((Mathf.RoundToInt(uv.x * 100000f),
                                       Mathf.RoundToInt(uv.y * 100000f)));
                    }
                    if (quantized.Count == 0) continue;
                    quantized.Sort((a, b) => a.qx != b.qx ? a.qx.CompareTo(b.qx)
                                                          : a.qy.CompareTo(b.qy));
                    uint hash = 2166136261u;
                    foreach (var p in quantized)
                    {
                        unchecked
                        {
                            hash = (hash ^ (uint)p.qx) * 16777619u;
                            hash = (hash ^ (uint)p.qy) * 16777619u;
                        }
                    }
                    hashGroupSize.TryGetValue(hash, out int k);
                    hashGroupSize[hash] = k + 1;
                }
                int dupPairs = 0;
                foreach (var kv in hashGroupSize)
                {
                    int k = kv.Value;
                    if (k >= 2) dupPairs += k * (k - 1) / 2;
                }
                result.uv2DuplicatePairs = dupPairs;

                // (B) Severe-mismatch count — target shells whose chosen source
                //     is >10% of mesh diagonal away in 3D. Computed late so the
                //     final post-dedup / post-rematch source assignments and
                //     match distances are reflected, not a mid-Phase-2 snapshot.
                float severeThresholdSq = (meshDiagonal * 0.1f) * (meshDiagonal * 0.1f);
                int severe = 0;
                for (int tsi = 0; tsi < tgtShells.Count; tsi++)
                {
                    if (result.targetShellToSourceShell[tsi] < 0) continue;
                    float dsq = result.targetShellMatchDistSqr[tsi];
                    if (dsq >= float.MaxValue || float.IsInfinity(dsq)) continue;
                    if (dsq > severeThresholdSq) severe++;
                }
                result.severeMismatchCount = severe;
            }

            // ── Collapse-to-line diagnostic ──
            // Detect target shells whose UV2 layout has collapsed to a line
            // (one bbox dim near zero) or extreme sliver (UV aspect ≫ 3D
            // aspect) — pure logging, no behaviour change. Especially useful
            // on lower LODs where degenerate parameterisation can ride
            // through similarity-transform / strip-param transfer.
            DiagnoseCollapsedTargetShells(tgtShells, tgtTris, tVerts, result.uv2);

            // UV2 bounds check
            int oob = 0;
            Vector2 uvMin = Vector2.one * float.MaxValue, uvMax = Vector2.one * float.MinValue;
            for (int i = 0; i < result.uv2.Length; i++)
            {
                var uv = result.uv2[i];
                uvMin = Vector2.Min(uvMin, uv); uvMax = Vector2.Max(uvMax, uv);
                if (uv.x < -uv2BoundsTolerance || uv.x > 1f + uv2BoundsTolerance ||
                    uv.y < -uv2BoundsTolerance || uv.y > 1f + uv2BoundsTolerance) oob++;
            }
            if (oob > 0)
                UvtLog.Warn($"[GroupedTransfer] '{targetMeshName}': {oob} verts outside 0-1! " +
                    $"UV2=[{uvMin.x:F3},{uvMin.y:F3}]-[{uvMax.x:F3},{uvMax.y:F3}]");

            // Populate cross-LOD overlap hints for subsequent LODs.
            // Records (3D centroid, source shell) for each merged shell so the next
            // LOD can match the same physical belt/strap to the same source.
            var hints = new List<OverlapSourceHint>();
            for (int tsi = 0; tsi < tgtShells.Count; tsi++)
            {
                if (result.targetShellMethod[tsi] == 2 && result.targetShellToSourceShell[tsi] >= 0)
                {
                    hints.Add(new OverlapSourceHint
                    {
                        centroid3D = result.targetShellCentroids[tsi],
                        sourceShellIndex = result.targetShellToSourceShell[tsi]
                    });
                }
            }
            result.overlapHints = hints;

            // Populate cross-LOD match hints for ALL successfully matched targets.
            // Records (3D centroid, UV0 centroid, source shell) so heavily-simplified
            // target shells on the next LOD can inherit the correct source even when
            // their own 3D matching becomes ambiguous (e.g. 2-face nail remnants
            // whose 3D centroid collapses onto an unrelated panel).
            var matchHints = new List<CrossLodMatchHint>();
            for (int tsi = 0; tsi < tgtShells.Count; tsi++)
            {
                int src = result.targetShellToSourceShell[tsi];
                if (src < 0) continue;
                var status = result.targetShellStatus[tsi];
                if (status == ShellStatus.Rejected || status == ShellStatus.Unmatched) continue;

                // Compute UV0 centroid and bbox for the hint
                var tShell = tgtShells[tsi];
                Vector2 uv0C = Vector2.zero;
                Vector2 uv0Min = new Vector2(float.MaxValue, float.MaxValue);
                Vector2 uv0Max = new Vector2(float.MinValue, float.MinValue);
                int uvN = 0;
                foreach (int f in tShell.faceIndices)
                {
                    if (f * 3 + 2 >= tgtTris.Length) continue;
                    int i0 = tgtTris[f * 3], i1 = tgtTris[f * 3 + 1], i2 = tgtTris[f * 3 + 2];
                    if (i0 < tUv0.Length && i1 < tUv0.Length && i2 < tUv0.Length)
                    {
                        uv0C += (tUv0[i0] + tUv0[i1] + tUv0[i2]) / 3f;
                        uv0Min = Vector2.Min(uv0Min, tUv0[i0]);
                        uv0Min = Vector2.Min(uv0Min, tUv0[i1]);
                        uv0Min = Vector2.Min(uv0Min, tUv0[i2]);
                        uv0Max = Vector2.Max(uv0Max, tUv0[i0]);
                        uv0Max = Vector2.Max(uv0Max, tUv0[i1]);
                        uv0Max = Vector2.Max(uv0Max, tUv0[i2]);
                        uvN++;
                    }
                }
                if (uvN > 0) uv0C /= uvN;

                matchHints.Add(new CrossLodMatchHint
                {
                    centroid3D = result.targetShellCentroids[tsi],
                    uv0Centroid = uv0C,
                    uv0BoundsMin = uv0Min,
                    uv0BoundsMax = uv0Max,
                    sourceShellIndex = src,
                    faceCount = tShell.faceIndices.Count,
                    quality = status
                });
            }
            result.matchHints = matchHints;

            // ── Per-target Transfer summary (TransferDiag category) ──
            // Single concise line + histogram per target LOD so the user can
            // run the identity sanity test and per-LOD ratio sweep from
            // TRANSFER_LOD_QUALITY_PLAN.md without trawling verbose logs.
            // Emitted at Info level under UvtLog.Category.TransferDiag so the
            // existing Log filters toggle lets the user gate it independently
            // of the noisy per-shell Match/Topology output.
            if (UvtLog.Current >= UvtLog.Level.Info
                && UvtLog.IsCategoryEnabled(UvtLog.Category.TransferDiag))
            {
                int accepted = 0, degraded = 0, poor = 0, rejected = 0, unmatched = 0;
                if (result.targetShellStatus != null)
                {
                    for (int i = 0; i < result.targetShellStatus.Length; i++)
                    {
                        switch (result.targetShellStatus[i])
                        {
                            case ShellStatus.Accepted:  accepted++;  break;
                            case ShellStatus.Degraded:  degraded++;  break;
                            case ShellStatus.Poor:      poor++;      break;
                            case ShellStatus.Rejected:  rejected++;  break;
                            case ShellStatus.Unmatched: unmatched++; break;
                        }
                    }
                }

                // Mean / max 3D centroid match distance over matched shells
                double sumDist = 0; float maxDist = 0; int matchedCount = 0;
                if (result.targetShellMatchDistSqr != null
                    && result.targetShellToSourceShell != null)
                {
                    for (int i = 0; i < result.targetShellMatchDistSqr.Length; i++)
                    {
                        if (result.targetShellToSourceShell[i] < 0) continue;
                        float dsq = result.targetShellMatchDistSqr[i];
                        if (float.IsInfinity(dsq) || dsq >= float.MaxValue) continue;
                        float d = Mathf.Sqrt(Mathf.Max(dsq, 0f));
                        sumDist += d;
                        if (d > maxDist) maxDist = d;
                        matchedCount++;
                    }
                }
                float meanDist = matchedCount > 0 ? (float)(sumDist / matchedCount) : 0f;

                int methodInterp = 0, methodXform = 0, methodMerged = 0;
                if (result.targetShellMethod != null)
                {
                    for (int i = 0; i < result.targetShellMethod.Length; i++)
                    {
                        switch (result.targetShellMethod[i])
                        {
                            case 0: methodInterp++; break;
                            case 1: methodXform++;  break;
                            case 2: methodMerged++; break;
                        }
                    }
                }

                UvtLog.Info(UvtLog.Category.TransferDiag,
                    $"'{targetMeshName}' ← '{sourceMeshName}': " +
                    $"shells src={srcShells.Count} tgt={tgtShells.Count} | " +
                    $"matched={result.shellsMatched} unmatched={unmatched} " +
                    $"rejected={result.shellsRejected} atPoint={result.shellsCollapsedToPoint} | " +
                    $"status A={accepted}/D={degraded}/P={poor}/R={rejected}/U={unmatched} | " +
                    $"method interp={methodInterp} xform={methodXform} merged={methodMerged} | " +
                    $"fragMerged={result.fragmentsMerged} dedupConf={result.dedupConflicts} " +
                    $"force3DOverlap={result.shellsOverlapFixed} consistFix={result.consistencyCorrected} | " +
                    $"DUP={result.uv2DuplicatePairs} COMP={result.compositeBrokenCount} SEVERE={result.severeMismatchCount} | " +
                    $"matchDist mean={meanDist:F4} max={maxDist:F4} | " +
                    $"topo iters={result.topologyIterations} fixed={result.topologyFixed} " +
                    $"capHit={(result.topologyCapHit ? 1 : 0)} | " +
                    $"verts={result.verticesTransferred}/{result.verticesTotal}");
            }

            if (trace != null && result.targetShellToSourceShell != null)
                for (int tsi = 0; tsi < result.targetShellToSourceShell.Length; ++tsi) {
                    var shellTrace = trace.ForShell(tsi);
                    if (shellTrace == null) continue;
                    shellTrace.finalSource = result.targetShellToSourceShell[tsi];
                    shellTrace.method = result.targetShellMethod[tsi];
                    shellTrace.status = (int)result.targetShellStatus[tsi];
                    shellTrace.issues = result.targetShellIssues[tsi];
                    shellTrace.force3D = tgtForce3DFallback[tsi];
                    shellTrace.finalSurfaceDistanceSquared = tgtChosenAvg3D[tsi];
                }
            return result;
        }

        // ═══════════════════════════════════════════════════════════
        //  Shell topology consistency: detect & fix displaced vertices
        //  Works on raw UV2 array + UvShell list (independent of TargetTransferState)
        // ═══════════════════════════════════════════════════════════

        // ── Benchmark counters (reset by the caller, read after EnforceShellTopologyOnUv2) ──
        /// <summary>
        /// Number of Laplacian iterations actually executed in the most recent
        /// <see cref="EnforceShellTopologyOnUv2"/> call. Capped at <c>kMaxTopologyIterations</c>.
        /// </summary>
        public static int LastTopologyIterations;
        /// <summary>Total vertices moved by the most recent topology enforcement pass.</summary>
        public static int LastTopologyFixed;
        /// <summary>True when the iteration cap was reached and more fixes were still pending.</summary>
        public static bool LastTopologyCapHit;

        static void EnforceShellTopologyOnUv2(
            Vector2[] uv2, Vector3[] verts, int[] triangles, List<UvShell> shells)
        {
            LastTopologyIterations = 0;
            LastTopologyFixed = 0;
            LastTopologyCapHit = false;
            if (uv2 == null || uv2.Length == 0) return;

            int faceCount = triangles.Length / 3;

            // Build adjacency and face lists
            var vertNeighbors = new Dictionary<int, HashSet<int>>();
            var vertexToFaces = new Dictionary<int, List<int>>();

            for (int f = 0; f < faceCount; f++)
            {
                for (int j = 0; j < 3; j++)
                {
                    int vi = triangles[f * 3 + j];

                    if (!vertexToFaces.TryGetValue(vi, out var fList))
                    {
                        fList = new List<int>();
                        vertexToFaces[vi] = fList;
                    }
                    fList.Add(f);

                    int v0 = vi;
                    int v1 = triangles[f * 3 + (j + 1) % 3];

                    if (!vertNeighbors.TryGetValue(v0, out var n0))
                    {
                        n0 = new HashSet<int>();
                        vertNeighbors[v0] = n0;
                    }
                    n0.Add(v1);

                    if (!vertNeighbors.TryGetValue(v1, out var n1))
                    {
                        n1 = new HashSet<int>();
                        vertNeighbors[v1] = n1;
                    }
                    n1.Add(v0);
                }
            }

            // Compute global UV2 edge-length floor to stabilize disp/scale ratios
            // on simplified LODs where avgNeighborEdge can shrink dramatically.
            // Without a floor, even tiny absolute displacements produce large ratios
            // (e.g. 27+ on LOD2), triggering false-positive "fixes" that damage UV2.
            float globalEdgeSum = 0f;
            int globalEdgeCount = 0;
            for (int f = 0; f < faceCount; f++)
            {
                for (int j = 0; j < 3; j++)
                {
                    int va = triangles[f * 3 + j];
                    int vb = triangles[f * 3 + (j + 1) % 3];
                    if (va < uv2.Length && vb < uv2.Length)
                    {
                        globalEdgeSum += (uv2[va] - uv2[vb]).magnitude;
                        globalEdgeCount++;
                    }
                }
            }
            float globalAvgEdge = globalEdgeCount > 0 ? globalEdgeSum / globalEdgeCount : 0f;
            float edgeFloor = globalAvgEdge * 0.1f; // 10% of global mean edge

            // Iterative Laplacian displacement detection
            int totalFixed = 0;
            const float displacementThreshold = 2.0f;
            const float minAbsoluteDisplacement = 0.002f; // skip sub-pixel nudges
            const int kMaxTopologyIterations = 5;

            for (int iteration = 0; iteration < kMaxTopologyIterations; iteration++)
            {
                var candidates = new List<(int vi, float ratio)>();

                foreach (var kv in vertNeighbors)
                {
                    int vi = kv.Key;
                    var neighbors = kv.Value;

                    if (neighbors.Count < 2) continue;
                    if (vi >= uv2.Length) continue;

                    Vector2 actualUv = uv2[vi];
                    if (float.IsNaN(actualUv.x) || float.IsNaN(actualUv.y)) continue;

                    // Laplacian prediction
                    Vector2 predicted = Vector2.zero;
                    float totalW = 0f;
                    bool hasAdjacentFace = vertexToFaces[vi].Count > 1;
                    foreach (int ni in neighbors)
                    {
                        hasAdjacentFace = hasAdjacentFace || vertexToFaces[ni].Count > 1;
                        float len3D = (verts[vi] - verts[ni]).magnitude;
                        float w = 1f / Mathf.Max(len3D, 1e-6f);
                        predicted += uv2[ni] * w;
                        totalW += w;
                    }
                    // An isolated triangle has no neighbouring face to identify a
                    // displaced corner. Smoothing it slides a valid donor UV along the lip.
                    if (!hasAdjacentFace || totalW < 1e-6f) continue;
                    predicted /= totalW;

                    float displacement = (actualUv - predicted).magnitude;

                    // Local scale: average neighbor-to-neighbor UV edge length (excluding vi)
                    float neighborEdgeSum = 0f;
                    int neighborEdgeCount = 0;
                    foreach (int ni in neighbors)
                    {
                        if (!vertNeighbors.TryGetValue(ni, out var niN)) continue;
                        foreach (int nni in niN)
                        {
                            if (nni == vi) continue;
                            neighborEdgeSum += (uv2[ni] - uv2[nni]).magnitude;
                            neighborEdgeCount++;
                        }
                    }
                    if (neighborEdgeCount == 0) continue;
                    float avgNeighborEdge = Mathf.Max(neighborEdgeSum / neighborEdgeCount, edgeFloor);
                    if (avgNeighborEdge < 1e-8f) continue;

                    // Skip sub-pixel absolute displacements regardless of ratio
                    if (displacement < minAbsoluteDisplacement) continue;

                    float ratio = displacement / avgNeighborEdge;
                    if (ratio > displacementThreshold)
                        candidates.Add((vi, ratio));
                }

                candidates.Sort((a, b) => b.ratio.CompareTo(a.ratio));

                int fixedThisPass = 0;
                foreach (var (vi, _) in candidates)
                {
                    var neighbors = vertNeighbors[vi];

                    // Recompute after previous fixes
                    Vector2 predicted = Vector2.zero;
                    float totalW = 0f;
                    foreach (int ni in neighbors)
                    {
                        float len3D = (verts[vi] - verts[ni]).magnitude;
                        float w = 1f / Mathf.Max(len3D, 1e-6f);
                        predicted += uv2[ni] * w;
                        totalW += w;
                    }
                    if (totalW < 1e-6f) continue;
                    predicted /= totalW;

                    float displacement = (uv2[vi] - predicted).magnitude;

                    float neighborEdgeSum = 0f;
                    int neighborEdgeCount = 0;
                    foreach (int ni in neighbors)
                    {
                        if (!vertNeighbors.TryGetValue(ni, out var niN)) continue;
                        foreach (int nni in niN)
                        {
                            if (nni == vi) continue;
                            neighborEdgeSum += (uv2[ni] - uv2[nni]).magnitude;
                            neighborEdgeCount++;
                        }
                    }
                    if (neighborEdgeCount == 0) continue;
                    float avgNeighborEdge = Mathf.Max(neighborEdgeSum / neighborEdgeCount, edgeFloor);
                    if (avgNeighborEdge < 1e-8f) continue;

                    // Skip sub-pixel absolute displacements regardless of ratio
                    if (displacement < minAbsoluteDisplacement) continue;

                    if (displacement / avgNeighborEdge <= displacementThreshold) continue;

                    // Check neighbors are consistent
                    int consistentCount = 0;
                    foreach (int ni in neighbors)
                    {
                        if (!vertNeighbors.TryGetValue(ni, out var niN)) continue;
                        Vector2 niPred = Vector2.zero;
                        float niW = 0f;
                        foreach (int nni in niN)
                        {
                            if (nni == vi) continue;
                            float len3D = (verts[ni] - verts[nni]).magnitude;
                            float w = 1f / Mathf.Max(len3D, 1e-6f);
                            niPred += uv2[nni] * w;
                            niW += w;
                        }
                        if (niW < 1e-6f) continue;
                        niPred /= niW;
                        float niDisp = (uv2[ni] - niPred).magnitude;
                        if (niDisp < avgNeighborEdge * displacementThreshold)
                            consistentCount++;
                    }

                    if (consistentCount < (neighbors.Count + 1) / 2) continue;

                    // Validate the actual capped move, rather than the uncapped prediction.
                    float maxCorrection = avgNeighborEdge * 3f;
                    Vector2 delta = predicted - uv2[vi];
                    if (delta.magnitude > maxCorrection)
                        predicted = uv2[vi] + delta.normalized * maxCorrection;

                    // A Laplacian prediction lies on the opposite edge of an isolated
                    // triangle. A sign-only test previously accepted that collapse.
                    bool unsafeMove = false;
                    if (vertexToFaces.TryGetValue(vi, out var facesOfVi))
                    {
                        foreach (int f in facesOfVi)
                        {
                            int i0 = triangles[f * 3];
                            int i1 = triangles[f * 3 + 1];
                            int i2 = triangles[f * 3 + 2];

                            Vector2 a = i0 == vi ? predicted : uv2[i0];
                            Vector2 b = i1 == vi ? predicted : uv2[i1];
                            Vector2 c = i2 == vi ? predicted : uv2[i2];

                            if (!TopologyMovePreservesTriangle(verts[i0], verts[i1], verts[i2],
                                uv2[i0], uv2[i1], uv2[i2], a, b, c))
                            {
                                unsafeMove = true;
                                break;
                            }
                        }
                    }
                    if (unsafeMove) continue;

                    UvtLog.Info($"[ShellTopology] iter={iteration} Fixed vertex {vi}: " +
                        $"({uv2[vi].x:F4},{uv2[vi].y:F4}) → ({predicted.x:F4},{predicted.y:F4}) " +
                        $"disp/scale={displacement / avgNeighborEdge:F2}");

                    uv2[vi] = predicted;
                    fixedThisPass++;
                }

                totalFixed += fixedThisPass;
                LastTopologyIterations = iteration + 1;
                UvtLog.Verbose(UvtLog.Category.Topology, $"iter={iteration} fixed={fixedThisPass} candidates={candidates.Count}");
                if (fixedThisPass == 0) break;

                if (iteration == kMaxTopologyIterations - 1 && fixedThisPass > 0)
                {
                    LastTopologyCapHit = true;
                    UvtLog.Warn(UvtLog.Category.Topology, $"Cap reached ({kMaxTopologyIterations} iterations) " +
                        $"with {fixedThisPass} vertices still fixable — consider increasing cap");
                }
            }

            LastTopologyFixed = totalFixed;
            if (totalFixed > 0)
            {
                UvtLog.Info(UvtLog.Category.Topology, $"Shell topology enforcement fixed {totalFixed} displaced vertices");
            }
        }

        internal static bool TopologyMovePreservesTriangle(Vector3 p0, Vector3 p1, Vector3 p2,
            Vector2 a0, Vector2 b0, Vector2 c0, Vector2 a1, Vector2 b1, Vector2 c1)
        {
            double before = UvArea(a0, b0, c0), after = UvArea(a1, b1, c1);
            if (!(before * after > 0) || System.Math.Abs(after) < System.Math.Abs(before) * .1)
                return false;
            double oldStretch = TriangleStretch(p0, p1, p2, a0, b0, c0);
            double newStretch = TriangleStretch(p0, p1, p2, a1, b1, c1);
            return !double.IsNaN(newStretch) && !double.IsInfinity(newStretch)
                && newStretch <= System.Math.Max(1.05, oldStretch * 1.05);
        }

        static double UvArea(Vector2 a, Vector2 b, Vector2 c)
            => ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);

        /// <summary>The UV area a similarity gives per unit of UV0 area.</summary>
        internal static float AreaScale(SimilarityTransform transform)
            => transform.a * transform.a + transform.b * transform.b;

        /// <summary><paramref name="uv"/> with every coordinate times <paramref name="scale"/>.</summary>
        internal static Dictionary<int, Vector2> ScaledUv(Dictionary<int, Vector2> uv, float scale)
        {
            var scaled = new Dictionary<int, Vector2>(uv.Count);
            foreach (var kv in uv) scaled[kv.Key] = kv.Value * scale;
            return scaled;
        }

        static Dictionary<(Vector3 position, Vector2 uv0), Vector2> ExactVertexUvs(
            UvShell shell, Vector3[] positions, Vector2[] uv0, Vector2[] uv2)
        {
            var result = new Dictionary<(Vector3 position, Vector2 uv0), Vector2>();
            var ambiguous = new HashSet<(Vector3 position, Vector2 uv0)>();
            foreach (int vertex in shell.vertexIndices) {
                var key = (positions[vertex], uv0[vertex]);
                if (result.TryGetValue(key, out var previous) && !previous.Equals(uv2[vertex])) ambiguous.Add(key);
                else result[key] = uv2[vertex];
            }
            foreach (var key in ambiguous) result.Remove(key);
            return result;
        }

        static Dictionary<int, Vector2> ProjectCleanChart(UvShell target, Vector3[] positions, Vector3[] normals,
            List<int> faces, TriangleBvh bvh, int[] faceMap, Vector3[] bvhNormals,
            Vector3[] a, Vector3[] b, Vector3[] c, Vector3[] faceNormals, Vector2[] a2, Vector2[] b2, Vector2[] c2)
        {
            var result = new Dictionary<int, Vector2>();
            foreach (int vertex in target.vertexIndices) {
                Vector3 normal = normals != null && vertex < normals.Length ? normals[vertex] : Vector3.zero;
                int face = -1; float u = 0, v = 0, w = 0;
                if (bvh != null)
                    face = FindNearest3DSourceFaceBvh(positions[vertex], normal, bvh, faceMap, bvhNormals, out u, out v, out w);
                else
                    face = FindNearest3DSourceFace(positions[vertex], normal, faces, a, b, c, faceNormals, out u, out v, out w);
                if (face >= 0) result[vertex] = a2[face] * u + b2[face] * v + c2[face] * w;
            }
            return result;
        }

        static int FindNearest3DSourceFaceBvh(Vector3 position, Vector3 normal, TriangleBvh bvh,
            int[] faceMap, Vector3[] bvhNormals, out float u, out float v, out float w)
        {
            var hit = normal.sqrMagnitude > .5f
                ? bvh.FindNearestNormalFiltered(position, normal, bvhNormals, 0)
                : bvh.FindNearest(position);
            if (hit.triangleIndex < 0) hit = bvh.FindNearest(position);
            u = v = w = 0;
            if (hit.triangleIndex < 0) return -1;
            u = hit.barycentric.x; v = hit.barycentric.y; w = hit.barycentric.z;
            return faceMap[hit.triangleIndex];
        }

        static int FindNearest3DSourceFace(Vector3 position, Vector3 normal, List<int> faces,
            Vector3[] a, Vector3[] b, Vector3[] c, Vector3[] faceNormals, out float u, out float v, out float w)
        {
            int face = -1, compatible = -1;
            float best = float.MaxValue, bestCompatible = float.MaxValue;
            float cu = 0, cv = 0, cw = 0;
            u = v = w = 0;
            foreach (int f in faces) {
                float distance = PointToTri3D(position, a[f], b[f], c[f], out float fu, out float fv, out float fw);
                if (distance < best) { best = distance; face = f; u = fu; v = fv; w = fw; }
                if (Vector3.Dot(normal, faceNormals[f]) >= 0 && distance < bestCompatible) {
                    bestCompatible = distance; compatible = f; cu = fu; cv = fv; cw = fw;
                }
            }
            if (compatible >= 0) { face = compatible; u = cu; v = cv; w = cw; }
            return face;
        }

        static bool TryAlignDisplacedUv0(UvShell target, UvShell source, Vector2[] uv0, Vector3[] normals,
            List<int> sourceFaces, TriangleBvh2D bvh, Vector3[] faceNormals,
            Vector2[] a0, Vector2[] b0, Vector2[] c0, Vector2[] a2, Vector2[] b2, Vector2[] c2,
            out Dictionary<int, Vector2> candidate)
        {
            candidate = null;
            Vector2 targetSize = target.boundsMax - target.boundsMin;
            Vector2 sourceSize = source.boundsMax - source.boundsMin;
            if (!(targetSize.x > 0 && targetSize.y > 0 && sourceSize.x > 0 && sourceSize.y > 0)) return false;
            float overlapX = Mathf.Max(0, Mathf.Min(target.boundsMax.x, source.boundsMax.x) - Mathf.Max(target.boundsMin.x, source.boundsMin.x));
            float overlapY = Mathf.Max(0, Mathf.Min(target.boundsMax.y, source.boundsMax.y) - Mathf.Max(target.boundsMin.y, source.boundsMin.y));
            if (overlapX >= Mathf.Min(targetSize.x, sourceSize.x) * .1f
                && overlapY >= Mathf.Min(targetSize.y, sourceSize.y) * .1f) return false;
            candidate = new Dictionary<int, Vector2>();
            foreach (int vertex in target.vertexIndices) {
                Vector2 q = uv0[vertex] - target.boundsMin;
                q = source.boundsMin + new Vector2(q.x * sourceSize.x / targetSize.x, q.y * sourceSize.y / targetSize.y);
                Vector3 normal = normals != null && vertex < normals.Length ? normals[vertex] : Vector3.zero;
                int face = -1; float u = 0, v = 0, w = 0;
                if (bvh != null)
                    face = FindNearest2DSourceFaceBvh(q, normal, bvh, faceNormals, out u, out v, out w);
                else
                    face = FindNearest2DSourceFace(q, normal, sourceFaces, faceNormals, a0, b0, c0, out u, out v, out w);
                if (face >= 0) candidate[vertex] = a2[face] * u + b2[face] * v + c2[face] * w;
            }
            return candidate.Count == target.vertexIndices.Count;
        }

        /// <summary>The source face nearest a UV0 point: through the source's UV0 BVH, or by a
        /// scan of its faces for a source too small for one. Like the BVH, the scan prefers
        /// faces whose normal agrees and falls back to the nearest face of any orientation.</summary>
        internal static int NearestSourceUv0Face(Vector2 point, Vector3 normal, TriangleBvh2D bvh, List<int> faces,
            Vector3[] faceNormals, Vector2[] a, Vector2[] b, Vector2[] c, out float u, out float v, out float w)
        {
            if (bvh != null) return FindNearest2DSourceFaceBvh(point, normal, bvh, faceNormals, out u, out v, out w);
            int face = FindNearest2DSourceFace(point, normal, faces, faceNormals, a, b, c, out u, out v, out w);
            return face >= 0 ? face : FindNearest2DSourceFace(point, Vector3.zero, faces, faceNormals, a, b, c, out u, out v, out w);
        }

        /// <summary>The faces of other shells whose UV2 bounds meet the shell's bounds over both
        /// its current layout and <paramref name="moved"/>: every face either layout could overlap.</summary>
        static List<int> SafetyNetNeighbours(int shellIndex, UvShell shell, List<(int vertex, Vector2 uv)> moved,
            int[] faceShell, int[] triangles, Vector2[] uv)
        {
            Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity), max = -min;
            void Include(Vector2 p)
            {
                if (float.IsNaN(p.x) || float.IsInfinity(p.x) || float.IsNaN(p.y) || float.IsInfinity(p.y)) return;
                min = Vector2.Min(min, p); max = Vector2.Max(max, p);
            }
            foreach (int vertex in shell.vertexIndices) if (vertex < uv.Length) Include(uv[vertex]);
            foreach (var move in moved) Include(move.uv);
            var neighbours = new List<int>();
            for (int f = 0; f < faceShell.Length; f++)
            {
                if (faceShell[f] == shellIndex) continue;
                Vector2 a = uv[triangles[f * 3]], b = uv[triangles[f * 3 + 1]], c = uv[triangles[f * 3 + 2]];
                if (Mathf.Max(a.x, Mathf.Max(b.x, c.x)) < min.x || Mathf.Min(a.x, Mathf.Min(b.x, c.x)) > max.x
                    || Mathf.Max(a.y, Mathf.Max(b.y, c.y)) < min.y || Mathf.Min(a.y, Mathf.Min(b.y, c.y)) > max.y) continue;
                neighbours.Add(f);
            }
            return neighbours;
        }

        static int FindNearest2DSourceFaceBvh(Vector2 point, Vector3 normal, TriangleBvh2D bvh,
            Vector3[] faceNormals, out float u, out float v, out float w)
        {
            var hit = normal.sqrMagnitude > .5f ? bvh.FindNearestNormalFiltered(point, normal, faceNormals, 0) : bvh.FindNearest(point);
            u = hit.u; v = hit.v; w = hit.w;
            return hit.faceIndex;
        }

        static int FindNearest2DSourceFace(Vector2 point, Vector3 normal, List<int> sourceFaces,
            Vector3[] faceNormals, Vector2[] a, Vector2[] b, Vector2[] c, out float u, out float v, out float w)
        {
            int face = -1;
            float best = float.MaxValue;
            u = v = w = 0;
            foreach (int f in sourceFaces) {
                if (normal.sqrMagnitude > .5f && Vector3.Dot(normal, faceNormals[f]) < 0) continue;
                float distance = PointToTri2D(point, a[f], b[f], c[f], out float cu, out float cv, out float cw);
                if (distance < best) { best = distance; face = f; u = cu; v = cv; w = cw; }
            }
            return face;
        }

        internal enum ShellUvOverlap { None, Confirmed, Incomplete }

        internal static ShellUvOverlap CompareShellUvOverlap(UvShell a, UvShell b, Vector2[] uv, int[] triangles,
            int comparisonBudget = 200000)
        {
            if (a.boundsMin.x >= b.boundsMax.x || a.boundsMax.x <= b.boundsMin.x
                || a.boundsMin.y >= b.boundsMax.y || a.boundsMax.y <= b.boundsMin.y)
                return ShellUvOverlap.None;
            var geometry = new RemeshNative.Geometry { uv = uv, indices = triangles };
            var intersection = new UvAtlasDiagnostics.IntersectionTest();
            int comparisons = 0;
            foreach (int faceA in a.faceIndices)
                foreach (int faceB in b.faceIndices)
                {
                    if (++comparisons > comparisonBudget) return ShellUvOverlap.Incomplete;
                    if (intersection.Overlaps(geometry, faceA, faceB)) return ShellUvOverlap.Confirmed;
                }
            return ShellUvOverlap.None;
        }

        static (Vector2 min, Vector2 max) UvBounds(Dictionary<int, Vector2> uv)
        {
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = -min;
            foreach (var point in uv.Values) { min = Vector2.Min(min, point); max = Vector2.Max(max, point); }
            return (min, max);
        }

        /// <summary>Whether bounds meet any of the placed regions.</summary>
        internal static bool MeetsRegions((Vector2 min, Vector2 max) bounds,
            params List<(Vector2 min, Vector2 max)>[] placed)
        {
            foreach (var regions in placed)
                if (regions.Exists(region => bounds.min.x < region.max.x && bounds.max.x > region.min.x
                    && bounds.min.y < region.max.y && bounds.max.y > region.min.y)) return true;
            return false;
        }

        static bool InUnitSquare(Dictionary<int, Vector2> uv, float tolerance)
        {
            foreach (var point in uv.Values)
                if (point.x < -tolerance || point.x > 1f + tolerance
                    || point.y < -tolerance || point.y > 1f + tolerance) return false;
            return true;
        }

        /// <summary>
        /// Whether a rescued shell's UV2 bounds meet the UV2 bounds of a source another target
        /// shell is matched to, or one of the placed regions. A rejected shell wrote no UV2.
        /// </summary>
        internal static bool RescueMeetsPlacedShells((Vector2 min, Vector2 max) bounds, int shell,
            int[] shellSources, ShellStatus[] shellStatus, Vector2[] srcUv2Min, Vector2[] srcUv2Max,
            params List<(Vector2 min, Vector2 max)>[] placed)
        {
            bool Meets(Vector2 min, Vector2 max) => bounds.min.x < max.x && bounds.max.x > min.x
                && bounds.min.y < max.y && bounds.max.y > min.y;
            for (int t = 0; t < shellSources.Length; t++)
            {
                int src = shellSources[t];
                if (t != shell && src >= 0 && shellStatus[t] != ShellStatus.Rejected
                    && Meets(srcUv2Min[src], srcUv2Max[src])) return true;
            }
            return MeetsRegions(bounds, placed);
        }

        /// <summary>A mesh's UV2 corners, three per face: its faces as an atlas neighbour.</summary>
        internal static Vector2[] AtlasCorners(Mesh mesh)
        {
            var uv2 = UvTopology.ReadUv(mesh, 1);
            if (uv2 == null) return System.Array.Empty<Vector2>();
            var triangles = mesh.triangles;
            var corners = new Vector2[triangles.Length];
            for (int i = 0; i < triangles.Length; i++)
                corners[i] = triangles[i] < uv2.Length ? uv2[triangles[i]] : default;
            return corners;
        }

        /// <summary>
        /// Whether a candidate's faces overlap the faces of the other meshes that share the
        /// source atlas (corners three per face). Only the neighbour faces within the
        /// candidate's bounds are scanned; an unfinished scan counts as an overlap.
        /// </summary>
        internal static bool MeetsAtlasNeighbours(UvShell shell, int[] triangles, Dictionary<int, Vector2> candidate,
            Vector2[] neighbours) => AtlasNeighbourPairs(shell, triangles, candidate, neighbours) > 0;

        /// <summary>
        /// The overlapping pairs between a shell laid out as <paramref name="layout"/> and the
        /// faces of the mesh's other shells as <paramref name="uv2"/> places them,
        /// int.MaxValue when the scan does not finish.
        /// </summary>
        internal static int OtherShellPairs(UvShell shell, int shellIndex, int[] triangles, Vector2[] uv2,
            int[] faceToShell, Dictionary<int, Vector2> layout)
        {
            var others = new List<Vector2>();
            for (int f = 0; f < faceToShell.Length; f++)
            {
                if (faceToShell[f] == shellIndex) continue;
                for (int corner = 0; corner < 3; corner++) others.Add(uv2[triangles[f * 3 + corner]]);
            }
            return AtlasNeighbourPairs(shell, triangles, layout, others.ToArray());
        }

        /// <summary>
        /// The overlapping pairs between a candidate's faces and the given faces (corners three
        /// per face), int.MaxValue when the scan does not finish.
        /// </summary>
        static int AtlasNeighbourPairs(UvShell shell, int[] triangles, Dictionary<int, Vector2> candidate,
            Vector2[] neighbours)
        {
            if (neighbours == null || neighbours.Length < 3) return 0;
            var (min, max) = UvBounds(candidate);
            var own = UvAtlasDiagnostics.ShellGeometry(shell.faceIndices, triangles,
                vertex => candidate.TryGetValue(vertex, out var point) ? point : default);
            var uv = new List<Vector2>(own.uv);
            var indices = new List<int>(own.indices);
            for (int i = 0; i + 2 < neighbours.Length; i += 3)
            {
                Vector2 a = neighbours[i], b = neighbours[i + 1], c = neighbours[i + 2];
                if (Mathf.Max(a.x, Mathf.Max(b.x, c.x)) <= min.x || Mathf.Min(a.x, Mathf.Min(b.x, c.x)) >= max.x
                    || Mathf.Max(a.y, Mathf.Max(b.y, c.y)) <= min.y || Mathf.Min(a.y, Mathf.Min(b.y, c.y)) >= max.y) continue;
                for (int corner = 0; corner < 3; corner++)
                {
                    indices.Add(uv.Count);
                    uv.Add(neighbours[i + corner]);
                }
            }
            if (indices.Count == own.indices.Length) return 0;
            // Chart 0 is the candidate and chart 1 its neighbours: only pairs across them count.
            var charts = new int[uv.Count];
            for (int v = own.uv.Length; v < charts.Length; v++) charts[v] = 1;
            var quality = UvAtlasDiagnostics.Measure(
                new RemeshNative.Geometry { uv = uv.ToArray(), indices = indices.ToArray(), charts = charts },
                System.Threading.CancellationToken.None, comparisonBudget: 200000, crossChartOnly: true);
            return quality.complete ? quality.crossChartPairs : int.MaxValue;
        }

        static bool CandidateHasOverlap(UvShell shell, int[] triangles, Dictionary<int, Vector2> candidate)
        {
            var quality = UvAtlasDiagnostics.Measure(UvAtlasDiagnostics.ShellGeometry(shell.faceIndices, triangles,
                vertex => candidate.TryGetValue(vertex, out var point) ? point : default),
                System.Threading.CancellationToken.None, comparisonBudget: 200000);
            return !quality.complete || quality.pairs > 0;
        }

        static void LogShellQuality(int accepted, int degraded, int poor, int rejected, int unmatched, int collapsedToPoint)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append($"[GroupedTransfer] Quality: {accepted} accepted");
            if (degraded > 0) sb.Append($", {degraded} degraded");
            if (poor > 0) sb.Append($", {poor} poor");
            if (rejected > 0) sb.Append($", {rejected} rejected");
            if (unmatched > 0) sb.Append($", {unmatched} unmatched");
            if (collapsedToPoint > 0) sb.Append($"; {collapsedToPoint} of the others collapsed to a point, unlit like rejected ones");
            if (rejected > 0 || poor > 0 || collapsedToPoint > 0) UvtLog.Warn(sb.ToString());
            else UvtLog.Info(sb.ToString());
        }

        /// <summary>A UV2 extent this small in both directions is a point; in one, a line.</summary>
        internal const float CollapsedUvExtent = 1e-5f;

        /// <summary>
        /// Whether a shell with 3D area has its UV2 collapsed to a point, so that
        /// every face reads one lightmap texel. A shell without 3D area has nothing to light.
        /// </summary>
        internal static bool CollapsedToPoint(UvShell shell, int[] triangles, Vector3[] positions, Vector2[] uv2)
        {
            if (shell?.faceIndices == null || uv2 == null) return false;
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = -min;
            bool area = false;
            foreach (int f in shell.faceIndices)
            {
                int t = f * 3;
                if (t + 2 >= triangles.Length) continue;
                for (int k = 0; k < 3; ++k)
                {
                    int v = triangles[t + k];
                    if ((uint)v >= (uint)uv2.Length || (uint)v >= (uint)positions.Length) return false;
                    min = Vector2.Min(min, uv2[v]);
                    max = Vector2.Max(max, uv2[v]);
                }
                area |= MeshGeometry.HasArea(positions[triangles[t]], positions[triangles[t + 1]], positions[triangles[t + 2]]);
            }
            return area && max.x - min.x < CollapsedUvExtent && max.y - min.y < CollapsedUvExtent;
        }

        static Dictionary<int, Vector2> ShellCandidate(UvShell shell, Vector2[] uv)
        {
            var candidate = new Dictionary<int, Vector2>();
            foreach (int vertex in shell.vertexIndices)
                if (vertex < uv.Length) candidate[vertex] = uv[vertex];
            return candidate;
        }

        /// <summary>
        /// The worst anisotropy of the faces whose layout keeps an area; collapsed faces are the
        /// issue count's to judge.
        /// </summary>
        internal static double WorstStretch(List<int> faces, int[] triangles, Vector3[] positions,
            System.Func<int, Vector2> uv)
        {
            double worst = 0;
            foreach (int face in faces)
            {
                int a = triangles[face * 3], b = triangles[face * 3 + 1], c = triangles[face * 3 + 2];
                double stretch = TriangleStretch(positions[a], positions[b], positions[c], uv(a), uv(b), uv(c));
                if (!double.IsInfinity(stretch) && !double.IsNaN(stretch)) worst = System.Math.Max(worst, stretch);
            }
            return worst;
        }

        internal static double TriangleStretch(Vector3 a, Vector3 b, Vector3 c, Vector2 u, Vector2 v, Vector2 w)
        {
            Vector3 e1 = b - a, e2 = c - a;
            double length = e1.magnitude, area = Vector3.Cross(e1, e2).magnitude;
            if (!(length > 0 && area > 0)) return double.PositiveInfinity;
            double x = Vector3.Dot(e1, e2) / length, y = area / length;
            double j00 = ((double)v.x - u.x) / length, j10 = ((double)v.y - u.y) / length;
            double j01 = (((double)w.x - u.x) - j00 * x) / y;
            double j11 = (((double)w.y - u.y) - j10 * x) / y;
            double trace = j00 * j00 + j10 * j10 + j01 * j01 + j11 * j11;
            double det = j00 * j11 - j10 * j01;
            double largest = (trace + System.Math.Sqrt(System.Math.Max(0, trace * trace - 4 * det * det))) * .5;
            return det == 0 ? double.PositiveInfinity : largest / System.Math.Abs(det);
        }

        // ═══════════════════════════════════════════════════════════
        //  Count missing, collapsed and effectively collapsed UV2 triangles
        //  Used to pick between transform and interpolation per shell
        // ═══════════════════════════════════════════════════════════

        static Vector3 ComputeShellAvgNormal(UvShell shell, Vector3[] normals)
        {
            if (normals == null || normals.Length == 0) return Vector3.up;
            Vector3 sum = Vector3.zero;
            foreach (int vi in shell.vertexIndices)
            {
                if (vi < normals.Length)
                    sum += normals[vi];
            }
            return sum.sqrMagnitude > 1e-8f ? sum.normalized : Vector3.up;
        }

        internal static int CountShellIssues(List<int> faceIndices, int[] tris, Vector3[] positions,
            Dictionary<int, Vector2> candidateUv2)
        {
            // Count missing UV2 and collapsed faces as issues.
            // Winding flip (UV0 vs UV2 opposite sign) is normal — UV0 and UV2 are
            // independent coordinate spaces, so different winding is expected.
            int issues = 0;
            foreach (int f in faceIndices)
            {
                int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];
                if (!candidateUv2.TryGetValue(i0, out var a2) ||
                    !candidateUv2.TryGetValue(i1, out var b2) ||
                    !candidateUv2.TryGetValue(i2, out var c2))
                { issues++; continue; }

                float saUv2 = (b2.x - a2.x) * (c2.y - a2.y) - (c2.x - a2.x) * (b2.y - a2.y);
                if (Mathf.Abs(saUv2) < 1e-10f) { issues++; continue; }
                // Float roundoff may leave a tiny nonzero width instead of a line.
                // Compare against geometry so genuine thin 3D triangles stay valid.
                // 10,000:1 is an effectively collapsed mapping, not ordinary stretch.
                Vector3 p0 = positions[i0], p1 = positions[i1], p2 = positions[i2];
                if (Vector3.Cross(p1 - p0, p2 - p0).sqrMagnitude > 0
                    && TriangleStretch(p0, p1, p2, a2, b2, c2) > 10000) issues++;
            }
            return issues;
        }

        static float ComputeShellStretchMedian(List<int> faceIndices, int[] tris, Vector2[] uv0,
            Dictionary<int, Vector2> candidateUv2)
        {
            if (candidateUv2 == null || candidateUv2.Count == 0)
                return float.NaN;

            var ratios = new List<float>(faceIndices.Count);
            foreach (int f in faceIndices)
            {
                int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];
                if (i0 >= uv0.Length || i1 >= uv0.Length || i2 >= uv0.Length) continue;
                if (!candidateUv2.TryGetValue(i0, out var a2) ||
                    !candidateUv2.TryGetValue(i1, out var b2) ||
                    !candidateUv2.TryGetValue(i2, out var c2))
                    continue;

                var a0 = uv0[i0]; var b0 = uv0[i1]; var c0 = uv0[i2];
                float area0 = Mathf.Abs(SignedArea2D(a0, b0, c0));
                if (area0 < 1e-10f) continue;

                float area2 = Mathf.Abs(SignedArea2D(a2, b2, c2));
                ratios.Add(area2 / area0);
            }

            if (ratios.Count == 0)
                return float.NaN;

            ratios.Sort();
            return ratios[ratios.Count / 2];
        }

        // ═══════════════════════════════════════════════════════════
        //  3D point-to-triangle distance (world space)
        // ═══════════════════════════════════════════════════════════

        static float PointToTri3D(Vector3 p, Vector3 a, Vector3 b, Vector3 c,
            out float u, out float v, out float w)
        {
            Vector3 point = TriangleBvh.ClosestPointOnTriangle(p, a, b, c, out Vector3 bary);
            u = bary.x; v = bary.y; w = bary.z;
            return (p - point).sqrMagnitude;
        }

        // ═══════════════════════════════════════════════════════════
        //  2D point-to-triangle distance (UV0 space)
        // ═══════════════════════════════════════════════════════════

        static float PointToTri2D(Vector2 p, Vector2 a, Vector2 b, Vector2 c,
            out float u, out float v, out float w)
        {
            return TriangleBvh2D.PointToTri2D(p, a, b, c, out u, out v, out w);
        }

        static float SignedArea2D(Vector2 a, Vector2 b, Vector2 c)
        {
            return (b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y);
        }

        /// <summary>
        /// Affine UV0→UV2 map through a single source triangle with extrapolation limit.
        /// Computes raw barycentric coords in source UV0 triangle and applies them
        /// to source UV2 triangle. When any barycentric exceeds the extrapolation
        /// limit, clamps all three to prevent thin-shell UV2 from crossing into
        /// neighboring shells.  Preserves winding by construction.
        /// </summary>
        const float kAffineMaxExtrap = 0.5f;
        static Vector2 AffineUv0ToUv2(Vector2 p, Vector2 a0, Vector2 b0, Vector2 c0,
            Vector2 a2, Vector2 b2, Vector2 c2, float invDet)
        {
            float dx = p.x - a0.x, dy = p.y - a0.y;
            float bx = b0.x - a0.x, by = b0.y - a0.y;
            float cx = c0.x - a0.x, cy = c0.y - a0.y;
            float u = (dx * cy - cx * dy) * invDet; // weight for b0/b2
            float v = (bx * dy - dx * by) * invDet; // weight for c0/c2
            float w = 1f - u - v;                   // weight for a0/a2

            // Limit extrapolation to prevent thin-strip overlap
            float minB = Mathf.Min(w, Mathf.Min(u, v));
            float maxB = Mathf.Max(w, Mathf.Max(u, v));
            if (minB < -kAffineMaxExtrap || maxB > 1f + kAffineMaxExtrap)
            {
                // Clamp barycentrics and renormalize
                u = Mathf.Clamp(u, -kAffineMaxExtrap, 1f + kAffineMaxExtrap);
                v = Mathf.Clamp(v, -kAffineMaxExtrap, 1f + kAffineMaxExtrap);
                w = 1f - u - v;
                // If w is also out of range, renormalize all
                if (w < -kAffineMaxExtrap || w > 1f + kAffineMaxExtrap)
                {
                    w = Mathf.Clamp(w, -kAffineMaxExtrap, 1f + kAffineMaxExtrap);
                    float s = u + v + w;
                    if (Mathf.Abs(s) > 1e-8f) { float inv = 1f / s; u *= inv; v *= inv; w *= inv; }
                }
            }

            return a2 * w + b2 * u + c2 * v;
        }

        static float ComputeSignedArea(int[] tris, Vector2[] uvs, List<int> faces)
        {
            double area = 0;
            foreach (int f in faces)
            {
                int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];
                if (i0 >= uvs.Length || i1 >= uvs.Length || i2 >= uvs.Length) continue;
                var a = uvs[i0]; var b = uvs[i1]; var c = uvs[i2];
                area += (b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y);
            }
            return (float)(area * 0.5);
        }

        // ═══════════════════════════════════════════════════════════
        //  Unified overlap candidate generation
        //  Generates ALL candidate UV2 maps for a single source shell
        //  and returns them ranked by quality (issues count).
        // ═══════════════════════════════════════════════════════════

        struct OverlapCandidate
        {
            public Dictionary<int, Vector2> uv2;
            public int issues;
            public int coverage;
            public string method;
            /// <summary>UV area per UV0 area when one similarity maps every vertex of the shell; 0 otherwise.</summary>
            public float areaScale;
        }

        /// <summary>
        /// Generate all overlap-aware UV2 candidates for a target shell
        /// projected onto a single source shell. Tries (in order):
        ///   1. Ray/nearest with partition filtering (3D→UV2)
        ///   2. Partition-constrained UV0 interpolation (UV0→UV2 via partition BVH)
        ///   3. Per-partition similarity transform (UV0→UV2 via partition xform)
        ///   4. Strip parameterization (3D param space→UV2, normal-filtered)
        ///   5. Full-shell similarity transform with cross-source UV2 guard
        /// Returns candidates sorted by quality (ascending issues, descending coverage).
        /// </summary>
        static List<OverlapCandidate> GenerateOverlapCandidates(
            UvShell tShell, int srcIdx,
            // Target mesh data
            Vector3[] tVerts, Vector3[] tNormals, Vector2[] tUv0,
            // Source mesh data
            List<UvShell> srcShells, Vector3[] srcVerts,
            Vector2[] srcUv0, Vector2[] srcUv2, int[] srcTris,
            // Pre-computed triangle arrays
            Vector2[] triUv0A, Vector2[] triUv0B, Vector2[] triUv0C,
            Vector2[] triUv2A, Vector2[] triUv2B, Vector2[] triUv2C,
            Vector3[] triNormal,
            // BVH structures
            TriangleBvh srcBvh3D, int[] faceMap3D, Vector3[] faceNormals3D,
            TriangleBvh2D[] perPartBvh,
            // Partition & transform data
            SpatialPartitioner.ShellPartitionResult srcPR,
            SimilarityTransform[] perPartXform,
            SimilarityTransform fullXform,
            // Ribbon data
            bool isRibbon, Vector3 ribbonAxis, Vector3 ribbonAxis2, Vector3 ribbonCentroid,
            // Cross-source UV2 guard data
            Vector2[] srcUv2Min, Vector2[] srcUv2Max, List<int> overlapGroupMembers,
            // Thresholds
            float kRayMaxDist, float uv2BoundsTolerance)
        {
            var candidates = new List<OverlapCandidate>();
            int[] tgtTris = null; // not needed — issues counted by caller

            bool hasPart = srcPR != null && srcPR.hasOverlap && srcPR.partitionCount > 1
                && perPartBvh != null;

            // Each vertex's partition, shared by the partition-aware candidates: that of the
            // nearest source face facing it.
            var vertexPartition = new Dictionary<int, int>();
            if (hasPart)
                foreach (int vi in tShell.vertexIndices)
                {
                    if (vi >= tVerts.Length) continue;
                    Vector3 tNrm = (tNormals != null && vi < tNormals.Length) ? tNormals[vi] : Vector3.up;
                    vertexPartition[vi] = SpatialPartitioner.MatchVertexPartition(srcPR,
                        srcBvh3D, faceMap3D, faceNormals3D, 0.3f, tVerts[vi], tNrm);
                }

            // ── Candidate 1: Ray/nearest with partition filtering ──
            if (srcBvh3D != null)
            {
                var uv2Map = new Dictionary<int, Vector2>();

                // Compute target shell's 3D extent for adaptive ray distance.
                // Use 2× AABB diagonal so the ray reaches nearby source triangles
                // but doesn't overshoot to distant parts on thin geometry.
                Vector3 tBMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                Vector3 tBMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
                foreach (int vi in tShell.vertexIndices)
                {
                    if (vi >= tVerts.Length) continue;
                    tBMin = Vector3.Min(tBMin, tVerts[vi]);
                    tBMax = Vector3.Max(tBMax, tVerts[vi]);
                }
                float shellDiag = (tBMax - tBMin).magnitude;
                float shellRayDist = Mathf.Clamp(shellDiag * 2f, kRayMaxDist * 0.05f, kRayMaxDist);

                foreach (int vi in tShell.vertexIndices)
                {
                    if (vi >= tVerts.Length) continue;
                    Vector3 tPos = tVerts[vi];
                    Vector3 tNrm = (tNormals != null && vi < tNormals.Length)
                        ? tNormals[vi] : Vector3.up;

                    int vertexPid = hasPart ? vertexPartition[vi] : -1;

                    int hitFace = -1;
                    Vector3 hitBary = Vector3.zero;

                    // Primary: ray along normal (bidirectional) with back-face culling
                    if (tNrm.sqrMagnitude > 0.5f)
                    {
                        var rayHit = srcBvh3D.RaycastBidirectional(
                            tPos, tNrm.normalized, shellRayDist);
                        if (rayHit.triangleIndex >= 0)
                        {
                            int gf = (rayHit.triangleIndex < faceMap3D.Length)
                                ? faceMap3D[rayHit.triangleIndex] : -1;
                            bool partOk = true;
                            // Back-face culling: reject hits on opposite-facing triangles
                            if (gf >= 0 && gf < triNormal.Length
                                && Vector3.Dot(triNormal[gf], tNrm) <= 0f)
                                partOk = false;
                            if (vertexPid >= 0 && gf >= 0 &&
                                srcPR.facePartitionId.TryGetValue(gf, out int fp) &&
                                fp != vertexPid)
                                partOk = false;

                            if (partOk)
                            {
                                hitFace = rayHit.triangleIndex;
                                hitBary = rayHit.barycentric;
                            }
                        }
                    }

                    // Fallback: nearest-point with normal filter (dot > 0.3)
                    if (hitFace < 0 && faceNormals3D != null)
                    {
                        var nearest = srcBvh3D.FindNearestNormalFiltered(
                            tPos, tNrm, faceNormals3D, 0.3f);
                        if (nearest.triangleIndex >= 0)
                        {
                            int gf = (nearest.triangleIndex < faceMap3D.Length)
                                ? faceMap3D[nearest.triangleIndex] : -1;
                            bool partOk = true;
                            if (vertexPid >= 0 && gf >= 0 &&
                                srcPR.facePartitionId.TryGetValue(gf, out int fp2) &&
                                fp2 != vertexPid)
                                partOk = false;

                            if (partOk)
                            {
                                hitFace = nearest.triangleIndex;
                                hitBary = nearest.barycentric;
                            }
                        }
                    }

                    // Partition-constrained UV0-interp fallback for rejected vertices
                    if (hitFace < 0 && vertexPid >= 0 && vi < tUv0.Length
                        && perPartBvh[vertexPid] != null)
                    {
                        var hit = perPartBvh[vertexPid].FindNearest(tUv0[vi]);
                        if (hit.faceIndex >= 0)
                        {
                            uv2Map[vi] = triUv2A[hit.faceIndex] * hit.u
                                       + triUv2B[hit.faceIndex] * hit.v
                                       + triUv2C[hit.faceIndex] * hit.w;
                            continue;
                        }
                    }

                    if (hitFace >= 0 && hitFace < faceMap3D.Length)
                    {
                        int globalFace = faceMap3D[hitFace];
                        uv2Map[vi] = triUv2A[globalFace] * hitBary.x
                                   + triUv2B[globalFace] * hitBary.y
                                   + triUv2C[globalFace] * hitBary.z;
                    }
                }

                if (uv2Map.Count > 0)
                    candidates.Add(new OverlapCandidate
                    {
                        uv2 = uv2Map, issues = -1, coverage = uv2Map.Count,
                        method = "ray+partition"
                    });
            }

            // ── Candidate 2: Partition-constrained UV0 interpolation ──
            if (hasPart)
            {
                var uv2Map = new Dictionary<int, Vector2>();

                foreach (int vi in tShell.vertexIndices)
                {
                    if (vi >= tUv0.Length || vi >= tVerts.Length) continue;
                    int pid = vertexPartition[vi];
                    if (pid < 0 || perPartBvh[pid] == null) continue;

                    var hit = perPartBvh[pid].FindNearest(tUv0[vi]);
                    if (hit.faceIndex >= 0)
                    {
                        uv2Map[vi] = triUv2A[hit.faceIndex] * hit.u
                                   + triUv2B[hit.faceIndex] * hit.v
                                   + triUv2C[hit.faceIndex] * hit.w;
                    }
                }

                if (uv2Map.Count > 0)
                    candidates.Add(new OverlapCandidate
                    {
                        uv2 = uv2Map, issues = -1, coverage = uv2Map.Count,
                        method = "partition-uv0-interp"
                    });
            }

            // ── Candidate 3: Per-partition similarity transform ──
            if (hasPart && perPartXform != null)
            {
                var uv2Map = new Dictionary<int, Vector2>();
                int onePid = -1; bool severalPids = false;

                foreach (int vi in tShell.vertexIndices)
                {
                    if (vi >= tUv0.Length || vi >= tVerts.Length) continue;
                    int pid = vertexPartition[vi];
                    if (pid < 0 || !perPartXform[pid].valid) continue;

                    severalPids |= onePid >= 0 && pid != onePid;
                    onePid = pid;
                    uv2Map[vi] = perPartXform[pid].Apply(tUv0[vi]);
                }

                // Reject if any vertex goes outside 0-1 range
                bool partXfRejected = false;
                if (uv2Map.Count > 0)
                {
                    Vector2 pxMin = new Vector2(float.MaxValue, float.MaxValue);
                    Vector2 pxMax = new Vector2(float.MinValue, float.MinValue);
                    foreach (var kv in uv2Map)
                    {
                        Vector2 uv = kv.Value;
                        if (uv.x < -uv2BoundsTolerance || uv.x > 1f + uv2BoundsTolerance ||
                            uv.y < -uv2BoundsTolerance || uv.y > 1f + uv2BoundsTolerance)
                        {
                            partXfRejected = true;
                            break;
                        }
                        pxMin = Vector2.Min(pxMin, uv);
                        pxMax = Vector2.Max(pxMax, uv);
                    }

                    // Reject if result extends too far beyond source's UV2 AABB.
                    // Transform can extrapolate when target UV0 differs from source UV0,
                    // placing vertices outside the source's UV2 region → protrusions.
                    if (!partXfRejected && srcUv2Min != null && srcUv2Max != null)
                    {
                        Vector2 sMin = srcUv2Min[srcIdx];
                        Vector2 sMax = srcUv2Max[srcIdx];
                        Vector2 sSize = sMax - sMin;
                        float margin = Mathf.Max(sSize.x, sSize.y) * 0.3f;
                        if (pxMin.x < sMin.x - margin || pxMax.x > sMax.x + margin ||
                            pxMin.y < sMin.y - margin || pxMax.y > sMax.y + margin)
                            partXfRejected = true;
                    }

                    // Reject if result overlaps another overlap-group member's UV2 region
                    if (!partXfRejected && overlapGroupMembers != null)
                    {
                        foreach (int si in overlapGroupMembers)
                        {
                            if (si == srcIdx) continue;
                            if (pxMin.x < srcUv2Max[si].x && pxMax.x > srcUv2Min[si].x &&
                                pxMin.y < srcUv2Max[si].y && pxMax.y > srcUv2Min[si].y)
                            {
                                partXfRejected = true;
                                break;
                            }
                        }
                    }
                }

                if (!partXfRejected && uv2Map.Count > 0)
                    candidates.Add(new OverlapCandidate
                    {
                        uv2 = uv2Map, issues = -1, coverage = uv2Map.Count,
                        method = kMethodPartitionXform,
                        areaScale = severalPids || uv2Map.Count < tShell.vertexIndices.Count
                            ? 0f : AreaScale(perPartXform[onePid])
                    });
            }

            // ── Candidate 4: Strip parameterization (ribbons only) ──
            if (isRibbon && srcPR != null && srcPR.hasOverlap)
            {
                var uv2Map = StripParameterization.TransferNormalFiltered(
                    tShell, srcShells[srcIdx],
                    tVerts, tNormals, srcVerts, srcUv0, srcUv2, srcTris,
                    triUv2A, triUv2B, triUv2C,
                    ribbonAxis, ribbonAxis2, ribbonCentroid);

                if (uv2Map != null && uv2Map.Count > 0)
                    candidates.Add(new OverlapCandidate
                    {
                        uv2 = uv2Map, issues = -1, coverage = uv2Map.Count,
                        method = "strip-param"
                    });
            }

            // ── Candidate 5: Full-shell similarity transform with cross-source guard ──
            if (fullXform.valid)
            {
                var uv2Map = new Dictionary<int, Vector2>();
                foreach (int vi in tShell.vertexIndices)
                {
                    if (vi >= tUv0.Length) continue;
                    uv2Map[vi] = fullXform.Apply(tUv0[vi]);
                }

                // Guard: reject if xform result goes outside source shell's UV2 AABB
                // (with margin) or outside 0-1 range, or overlaps another source's UV2
                bool rejected = false;
                if (uv2Map.Count > 0)
                {
                    Vector2 xfMin = new Vector2(float.MaxValue, float.MaxValue);
                    Vector2 xfMax = new Vector2(float.MinValue, float.MinValue);
                    foreach (var kv in uv2Map)
                    {
                        xfMin = Vector2.Min(xfMin, kv.Value);
                        xfMax = Vector2.Max(xfMax, kv.Value);
                    }

                    // Reject if result goes outside 0-1 range (catches wild extrapolation)
                    if (xfMin.x < -uv2BoundsTolerance || xfMax.x > 1f + uv2BoundsTolerance ||
                        xfMin.y < -uv2BoundsTolerance || xfMax.y > 1f + uv2BoundsTolerance)
                        rejected = true;

                    // Reject if result extends too far beyond source's UV2 AABB
                    if (!rejected && srcUv2Min != null && srcUv2Max != null)
                    {
                        Vector2 sMin = srcUv2Min[srcIdx];
                        Vector2 sMax = srcUv2Max[srcIdx];
                        Vector2 sSize = sMax - sMin;
                        float margin = Mathf.Max(sSize.x, sSize.y) * 0.3f;
                        if (xfMin.x < sMin.x - margin || xfMax.x > sMax.x + margin ||
                            xfMin.y < sMin.y - margin || xfMax.y > sMax.y + margin)
                            rejected = true;
                    }

                    // Reject if result overlaps another overlap-group member's UV2 region.
                    // Only check shells in same overlap group (same UV0, different UV2) —
                    // checking all source shells causes false positives from unrelated
                    // shells that happen to be adjacent in UV2 packing.
                    if (!rejected && overlapGroupMembers != null)
                    {
                        foreach (int si in overlapGroupMembers)
                        {
                            if (si == srcIdx) continue;
                            if (xfMin.x < srcUv2Max[si].x && xfMax.x > srcUv2Min[si].x &&
                                xfMin.y < srcUv2Max[si].y && xfMax.y > srcUv2Min[si].y)
                            {
                                rejected = true;
                                break;
                            }
                        }
                    }
                }

                if (!rejected && uv2Map.Count > 0)
                    candidates.Add(new OverlapCandidate
                    {
                        uv2 = uv2Map, issues = -1, coverage = uv2Map.Count,
                        method = kMethodFullXform,
                        areaScale = uv2Map.Count < tShell.vertexIndices.Count ? 0f : AreaScale(fullXform)
                    });
            }

            return candidates;
        }

        /// <summary>
        /// Preserve the legacy issue/coverage choice, then compare recovery candidates
        /// with the same geometry score used for clean-chart projection.
        /// Ties broken by coverage (more vertices covered wins).
        /// Xform candidates only win on strictly fewer issues (not equal), unless
        /// <paramref name="preferTransform"/>: a fragment kept on a source that folds over its
        /// UV0 takes a transform on a tie, or when its issues are no more than those of its own UV0
        /// (<paramref name="ownUv0"/>), at the scale of the similarity if one maps it all, and stay
        /// below half of its faces.
        /// The transform keeps the fragment's own UV0 layout, defects included; interpolation and
        /// strip parameterisation over the folded source mend those faces but lay its fragments
        /// onto one another, and the issue count does not see overlaps.
        /// </summary>
        static OverlapCandidate? SelectBestCandidate(
            List<OverlapCandidate> candidates,
            UvShell shell, int[] tgtTris, Vector3[] positions, bool allowQualityRecovery,
            bool preferTransform = false, Dictionary<int, Vector2> ownUv0 = null)
        {
            if (candidates == null || candidates.Count == 0) return null;

            // Score all candidates
            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                c.issues = CountShellIssues(shell.faceIndices, tgtTris, positions, c.uv2);
                candidates[i] = c;
            }

            // Find best: fewest issues, then most coverage
            // Xform-based methods must be strictly better to win over interp-based
            int bestIdx = 0;
            for (int i = 1; i < candidates.Count; i++)
            {
                var curr = candidates[i];
                var best = candidates[bestIdx];

                bool currIsXform = curr.method == kMethodFullXform || curr.method == kMethodPartitionXform;
                bool bestIsXform = best.method == kMethodFullXform || best.method == kMethodPartitionXform;

                if (curr.issues < best.issues)
                {
                    bestIdx = i;
                }
                else if (curr.issues == best.issues)
                {
                    // On equal issues: interp-based methods are preferred over xform
                    // because interp stays within source UV2 convex hull, unless the
                    // caller prefers a transform. Among same-type methods, prefer more coverage.
                    if (currIsXform != bestIsXform)
                    {
                        if (currIsXform == preferTransform) bestIdx = i;
                    }
                    else if (curr.coverage > best.coverage)
                    {
                        bestIdx = i;
                    }
                }
            }

            if (preferTransform && ownUv0 != null)
            {
                // No worse than the best candidate is settled above; here a transform may also
                // carry the fragment's own UV0 defects, no more. Under one similarity they are
                // counted at its scale: the zero-area test is absolute, so a similarity that
                // shrinks the UV0 turns its smallest faces into defects it did not make. Vertices
                // split between partitions' transforms bend the faces between them; those
                // defects are the transform's own, so the UV0 is then counted as it is.
                int transformIdx = -1;
                for (int i = 0; i < candidates.Count; i++)
                {
                    var c = candidates[i];
                    if (c.method != kMethodFullXform && c.method != kMethodPartitionXform) continue;
                    if (c.issues * 2 >= shell.faceIndices.Count) continue;
                    if (c.issues > CountShellIssues(shell.faceIndices, tgtTris, positions,
                            c.areaScale > 0 ? ScaledUv(ownUv0, Mathf.Sqrt(c.areaScale)) : ownUv0)) continue;
                    var t = transformIdx >= 0 ? candidates[transformIdx] : c;
                    if (transformIdx < 0 || c.issues < t.issues || (c.issues == t.issues && c.coverage > t.coverage))
                        transformIdx = i;
                }
                if (transformIdx >= 0) bestIdx = transformIdx;
            }

            var selected = candidates[bestIdx];
            var quality = TransferCandidateQuality.Measure(shell, tgtTris, positions, selected.uv2, scanOverlap: false);
            if (allowQualityRecovery && quality.NeedsRecovery) {
                quality = TransferCandidateQuality.Measure(shell, tgtTris, positions, selected.uv2);
                foreach (var candidate in candidates) {
                    // Extrapolating transforms retain their existing coverage gate.
                    if (candidate.method == kMethodFullXform || candidate.method == kMethodPartitionXform
                        || candidate.coverage < selected.coverage) continue;
                    var alternative = TransferCandidateQuality.Measure(shell, tgtTris, positions, candidate.uv2);
                    if (!alternative.Improves(quality)) continue;
                    selected = candidate; quality = alternative;
                }
            }
            return selected;
        }

        // Legacy overload
        public static TransferResult Transfer(Mesh targetMesh, SourceShellInfo[] sourceInfos)
        {
            return new TransferResult { uv2 = new Vector2[targetMesh.vertexCount], verticesTotal = targetMesh.vertexCount };
        }

        // ─── Pre-matching fragment merger ───────────────────────────────
        // When LOD simplification splits a UV0 shell into fragments (e.g. a
        // strip becomes two shorter strips), shell matching sees 2 targets →
        // 1 source → same-source conflict. This method detects and merges
        // such fragments into virtual shells BEFORE matching, eliminating the
        // conflict at the source.

        /// <summary>
        /// Detect target shells that are UV0-contained fragments of a single source
        /// shell and merge them into virtual shells. Returns a new shell list
        /// (may be smaller than input). Sets mergeCount to number of fragments merged.
        /// isFragmentMerged[i] is true for shells created by merging multiple fragments.
        /// </summary>
        static List<UvShell> MergeFragmentShells(
            List<UvShell> tgtShells, Vector2[] tUv0, int[] tgtTris, Vector3[] tVerts,
            List<UvShell> srcShells, Vector2[] srcUv0, int[] srcTris, Vector3[] srcVerts,
            out int mergeCount, out bool[] isFragmentMerged,
            out int[] fragmentMergeSource)
        {
            mergeCount = 0;
            isFragmentMerged = null;
            fragmentMergeSource = null;
            int tgtCount = tgtShells.Count;
            int srcCount = srcShells.Count;
            if (tgtCount < 2 || srcCount == 0) return tgtShells;

            // Precompute source 3D centroids + UV0 areas
            var srcCentroid3D = new Vector3[srcCount];
            var srcUv0Area = new float[srcCount];
            for (int si = 0; si < srcCount; si++)
            {
                Vector3 c = Vector3.zero; int n = 0;
                foreach (int vi in srcShells[si].vertexIndices)
                    if (vi < srcVerts.Length) { c += srcVerts[vi]; n++; }
                if (n > 0) srcCentroid3D[si] = c / n;

                double area = 0;
                foreach (int f in srcShells[si].faceIndices)
                {
                    int i0 = srcTris[f * 3], i1 = srcTris[f * 3 + 1], i2 = srcTris[f * 3 + 2];
                    if (i0 >= srcUv0.Length || i1 >= srcUv0.Length || i2 >= srcUv0.Length) continue;
                    float cross = (srcUv0[i1].x - srcUv0[i0].x) * (srcUv0[i2].y - srcUv0[i0].y)
                                - (srcUv0[i2].x - srcUv0[i0].x) * (srcUv0[i1].y - srcUv0[i0].y);
                    area += Mathf.Abs(cross) * 0.5f;
                }
                srcUv0Area[si] = (float)area;
            }

            // Precompute target 3D centroids + UV0 areas
            var tgtCentroid3D = new Vector3[tgtCount];
            var tgtUv0Area = new float[tgtCount];
            for (int ti = 0; ti < tgtCount; ti++)
            {
                Vector3 c = Vector3.zero; int n = 0;
                foreach (int vi in tgtShells[ti].vertexIndices)
                    if (vi < tVerts.Length) { c += tVerts[vi]; n++; }
                if (n > 0) tgtCentroid3D[ti] = c / n;

                double area = 0;
                foreach (int f in tgtShells[ti].faceIndices)
                {
                    int i0 = tgtTris[f * 3], i1 = tgtTris[f * 3 + 1], i2 = tgtTris[f * 3 + 2];
                    if (i0 >= tUv0.Length || i1 >= tUv0.Length || i2 >= tUv0.Length) continue;
                    float cross = (tUv0[i1].x - tUv0[i0].x) * (tUv0[i2].y - tUv0[i0].y)
                                - (tUv0[i2].x - tUv0[i0].x) * (tUv0[i1].y - tUv0[i0].y);
                    area += Mathf.Abs(cross) * 0.5f;
                }
                tgtUv0Area[ti] = (float)area;
            }

            // For each target shell, find the best-matching source shell whose UV0
            // bbox fully contains the target's UV0 bbox. Use 3D centroid distance
            // as tiebreaker when multiple sources contain the target.
            const float bboxPad = 0.002f; // small padding for float imprecision
            var tgtToSrcContainer = new int[tgtCount];
            for (int ti = 0; ti < tgtCount; ti++) tgtToSrcContainer[ti] = -1;

            for (int ti = 0; ti < tgtCount; ti++)
            {
                var t = tgtShells[ti];
                int bestSrc = -1;
                float bestDist = float.MaxValue;

                for (int si = 0; si < srcCount; si++)
                {
                    var s = srcShells[si];
                    // UV0 bbox containment: target fully inside source
                    if (t.boundsMin.x < s.boundsMin.x - bboxPad) continue;
                    if (t.boundsMin.y < s.boundsMin.y - bboxPad) continue;
                    if (t.boundsMax.x > s.boundsMax.x + bboxPad) continue;
                    if (t.boundsMax.y > s.boundsMax.y + bboxPad) continue;

                    float dist = Vector3.SqrMagnitude(tgtCentroid3D[ti] - srcCentroid3D[si]);
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestSrc = si;
                    }
                }
                tgtToSrcContainer[ti] = bestSrc;
            }

            // Group target shells by their containing source shell
            var srcToFragments = new Dictionary<int, List<int>>();
            for (int ti = 0; ti < tgtCount; ti++)
            {
                int src = tgtToSrcContainer[ti];
                if (src < 0) continue;
                if (!srcToFragments.TryGetValue(src, out var list))
                {
                    list = new List<int>();
                    srcToFragments[src] = list;
                }
                list.Add(ti);
            }

            // Identify mergeable groups: ≥2 target shells contained by the same source.
            // Validate: combined UV0 area should be roughly comparable to source area.
            // LOD simplification reduces geometry, so allow generous tolerance.
            //
            // IMPORTANT: Skip source shells whose UV0 bbox overlaps with another
            // source shell. Overlapping UV0 means the source has front/back or
            // tiling geometry — target shells inside it may belong to DIFFERENT
            // physical sides and must NOT be merged into one virtual shell.
            var srcHasUv0Overlap = new bool[srcCount];
            for (int si = 0; si < srcCount; si++)
            {
                for (int sj = si + 1; sj < srcCount; sj++)
                {
                    if (srcShells[si].boundsMin.x < srcShells[sj].boundsMax.x + bboxPad &&
                        srcShells[si].boundsMax.x > srcShells[sj].boundsMin.x - bboxPad &&
                        srcShells[si].boundsMin.y < srcShells[sj].boundsMax.y + bboxPad &&
                        srcShells[si].boundsMax.y > srcShells[sj].boundsMin.y - bboxPad)
                    {
                        srcHasUv0Overlap[si] = true;
                        srcHasUv0Overlap[sj] = true;
                    }
                }
            }

            const float kMaxFragSpreadFactor = 2.0f;
            var mergeGroups = new List<(int srcIdx, List<int> fragments)>();
            foreach (var kv in srcToFragments)
            {
                var group = kv.Value;
                if (group.Count < 2) continue;

                // Source UV0 overlaps with other source shells (front/back belt,
                // tiling). Fragments from different physical sides must NOT be
                // merged — they need unique UV2 regions. Skip this group entirely;
                // the multiplicative normal penalty in FindBestSourceShell ensures each
                // fragment matches the correct side, and dedup shared-source logic
                // handles the rest.
                if (srcHasUv0Overlap[kv.Key])
                {
                    UvtLog.Info($"[GroupedTransfer] Fragment merge: skipping src#{kv.Key} group " +
                        $"({group.Count} shells) — UV0 overlap, individual matching preferred");
                    continue;
                }

                float combinedArea = 0;
                for (int i = 0; i < group.Count; i++)
                    combinedArea += tgtUv0Area[group[i]];

                float srcArea = srcUv0Area[kv.Key];
                if (srcArea > 1e-8f && combinedArea > 1e-8f)
                {
                    float ratio = combinedArea / srcArea;
                    if (ratio < 0.15f || ratio > 3.0f) continue; // area mismatch → not fragments
                }

                // Guard: reject physically distant candidates (tiling instances, not fragments).
                // True fragments from LOD splitting are near their parent source shell.
                // Tiling instances share UV0 bbox but are far apart in 3D.
                float maxFragDist = 0;
                for (int i = 0; i < group.Count; i++)
                    for (int j = i + 1; j < group.Count; j++)
                    {
                        float d = Vector3.Distance(tgtCentroid3D[group[i]], tgtCentroid3D[group[j]]);
                        if (d > maxFragDist) maxFragDist = d;
                    }

                // Reference: source shell 3D bounding sphere diameter
                Vector3 srcC = srcCentroid3D[kv.Key];
                float maxR = 0;
                foreach (int vi in srcShells[kv.Key].vertexIndices)
                    if (vi < srcVerts.Length)
                        maxR = Mathf.Max(maxR, Vector3.Distance(srcVerts[vi], srcC));
                float srcDiameter = maxR * 2f;

                if (srcDiameter > 1e-6f && maxFragDist > srcDiameter * kMaxFragSpreadFactor)
                {
                    UvtLog.Info($"[GroupedTransfer] Fragment merge: skipping src#{kv.Key} group " +
                        $"({group.Count} shells) — fragment spread {maxFragDist:F4} > " +
                        $"{kMaxFragSpreadFactor}× source diameter {srcDiameter:F4}");
                    continue;
                }

                mergeGroups.Add((kv.Key, group));
            }

            if (mergeGroups.Count == 0) return tgtShells;

            // Build merged shell list
            var mergedSet = new HashSet<int>();
            var newShells = new List<UvShell>();

            for (int gi = 0; gi < mergeGroups.Count; gi++)
            {
                int srcIdx = mergeGroups[gi].srcIdx;
                var group = mergeGroups[gi].fragments;

                // Create merged virtual shell from all fragments in this group
                var merged = new UvShell();
                merged.faceIndices = new List<int>();
                merged.vertexIndices = new HashSet<int>();
                Vector2 mn = new Vector2(float.MaxValue, float.MaxValue);
                Vector2 mx = new Vector2(float.MinValue, float.MinValue);

                float combinedArea = 0;
                for (int i = 0; i < group.Count; i++)
                {
                    int ti = group[i];
                    mergedSet.Add(ti);
                    var frag = tgtShells[ti];
                    merged.faceIndices.AddRange(frag.faceIndices);
                    merged.vertexIndices.UnionWith(frag.vertexIndices);
                    mn = Vector2.Min(mn, frag.boundsMin);
                    mx = Vector2.Max(mx, frag.boundsMax);
                    combinedArea += tgtUv0Area[ti];
                }

                merged.boundsMin = mn;
                merged.boundsMax = mx;
                merged.bboxArea = Mathf.Max(0f, (mx.x - mn.x) * (mx.y - mn.y));
                newShells.Add(merged);
                mergeCount += group.Count;

                // Log fragment IDs being merged
                var fragIds = new System.Text.StringBuilder();
                for (int i = 0; i < group.Count; i++)
                {
                    if (i > 0) fragIds.Append(',');
                    fragIds.Append(tgtShells[group[i]].shellId);
                }
                float areaRatio = srcUv0Area[srcIdx] > 1e-8f
                    ? combinedArea / srcUv0Area[srcIdx] : 0f;
                UvtLog.Info($"[GroupedTransfer] Merged {group.Count} fragment shells " +
                    $"(IDs: {fragIds}) into virtual shell (src#{srcIdx}, " +
                    $"area ratio: {areaRatio:F2})");
            }

            // Add unmerged shells
            for (int ti = 0; ti < tgtCount; ti++)
            {
                if (!mergedSet.Contains(ti))
                    newShells.Add(tgtShells[ti]);
            }

            // Reassign shell IDs for consistency
            for (int i = 0; i < newShells.Count; i++)
                newShells[i].shellId = i;

            UvtLog.Info($"[GroupedTransfer] Fragment merge: {mergeGroups.Count} group(s), " +
                $"{mergeCount} fragments merged, shells {tgtCount} → {newShells.Count}");

            // Mark which output shells are fragment-merged (they appear first)
            // and record which source shell each merged group belongs to.
            isFragmentMerged = new bool[newShells.Count];
            fragmentMergeSource = new int[newShells.Count];
            for (int i = 0; i < newShells.Count; i++)
                fragmentMergeSource[i] = -1;
            for (int i = 0; i < mergeGroups.Count; i++)
            {
                isFragmentMerged[i] = true;
                fragmentMergeSource[i] = mergeGroups[i].srcIdx;
            }

            return newShells;
        }

        /// <summary>
        /// Post-transfer diagnostic: scan target shells for UV2 layouts that
        /// have collapsed to a line / extreme sliver. Detection compares each
        /// triangle's UV2 metric to its 3D metric, independent of rotation and
        /// the source/transfer path that produced the UV2. Pure logging — no
        /// modifications to uv2.
        ///
        /// Triangle anisotropy must first be ≥ 5. A thin rectangle can have a square
        /// world AABB just because it is rotated. Its UV AABB describes the warning
        /// (line, low fill or sliver), not the validity of the mapping.
        /// </summary>
        internal static int DiagnoseCollapsedTargetShells(
            List<UvShell> tgtShells, int[] tgtTris, Vector3[] tVerts, Vector2[] uv2)
        {
            if (tgtShells == null || tgtTris == null || tVerts == null || uv2 == null) return 0;
            const float LINE_EPS = CollapsedUvExtent;
            const float STRETCH_RATIO_THRESHOLD = 5f;
            const float FILL_RATIO_THRESHOLD = 0.05f;
            int reported = 0;
            const int MAX_REPORTS = 15;

            int totalCollapsed = 0;
            for (int si = 0; si < tgtShells.Count; si++)
            {
                var shell = tgtShells[si];
                if (shell?.vertexIndices == null || shell.vertexIndices.Count == 0) continue;
                if (shell.faceIndices == null || shell.faceIndices.Count == 0) continue;

                // UV2 bbox + triangle area
                Vector2 mn = new Vector2(float.MaxValue, float.MaxValue);
                Vector2 mx = new Vector2(float.MinValue, float.MinValue);
                foreach (int v in shell.vertexIndices)
                {
                    if ((uint)v >= (uint)uv2.Length) continue;
                    mn = Vector2.Min(mn, uv2[v]);
                    mx = Vector2.Max(mx, uv2[v]);
                }
                Vector2 sz = mx - mn;
                if (sz.x < 0f || sz.y < 0f) continue;

                double triAreaUv2 = 0.0;
                double triArea3D = 0.0;
                double worstStretch = 1.0;
                foreach (int f in shell.faceIndices)
                {
                    int t = f * 3;
                    if ((uint)(t + 2) >= (uint)tgtTris.Length) continue;
                    int i0 = tgtTris[t], i1 = tgtTris[t + 1], i2 = tgtTris[t + 2];
                    if ((uint)i0 >= (uint)uv2.Length || (uint)i1 >= (uint)uv2.Length || (uint)i2 >= (uint)uv2.Length) continue;
                    Vector2 a = uv2[i0], b = uv2[i1], c = uv2[i2];
                    triAreaUv2 += System.Math.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)) * 0.5;
                    if ((uint)i0 < (uint)tVerts.Length && (uint)i1 < (uint)tVerts.Length && (uint)i2 < (uint)tVerts.Length)
                    {
                        Vector3 p0 = tVerts[i0], p1 = tVerts[i1], p2 = tVerts[i2];
                        double area3D = Vector3.Cross(p1 - p0, p2 - p0).magnitude * 0.5;
                        triArea3D += area3D;
                        if (area3D > 0) worstStretch = System.Math.Max(worstStretch, TriangleStretch(p0, p1, p2, a, b, c));
                    }
                }

                if (triArea3D <= 0 || worstStretch < STRETCH_RATIO_THRESHOLD) continue;
                string reason;

                bool collapsedToLine = sz.x < LINE_EPS || sz.y < LINE_EPS;
                if (collapsedToLine)
                {
                    reason = "line (bbox dim ≈ 0)";
                }
                else
                {
                    float bboxAreaUv2 = sz.x * sz.y;
                    double fill = bboxAreaUv2 > 0 ? triAreaUv2 / bboxAreaUv2 : 0;
                    reason = fill < FILL_RATIO_THRESHOLD
                        ? $"degenerate (fill {fill * 100:F1}%, triangle anisotropy {worstStretch:F1}:1)"
                        : $"sliver (triangle anisotropy {worstStretch:F1}:1)";
                }

                totalCollapsed++;
                if (reported < MAX_REPORTS)
                {
                    UvtLog.Warn(UvtLog.Category.Validation,
                        $"[CollapseDiag] target shell #{si} ({shell.faceIndices.Count}f, {shell.vertexIndices.Count}v) UV2 bbox=({sz.x:F5}, {sz.y:F5}) area={triAreaUv2:F6} — {reason}");
                    reported++;
                }
            }
            if (totalCollapsed > 0)
                UvtLog.Warn(UvtLog.Category.Validation,
                    $"[CollapseDiag] {totalCollapsed} target shell(s) flagged as collapsed/sliver/degenerate (first {Mathf.Min(totalCollapsed, MAX_REPORTS)} logged above)");
            return totalCollapsed;
        }
    }
}
