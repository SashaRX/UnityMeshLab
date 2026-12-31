using System;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class RemeshNative
    {
        const string Library = "xatlas-unity";
        const int AbiVersion = 3;
        internal const int VoxelRevision = 2;
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int meshLabRemeshVersion();
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void meshLabRemeshDestroy(IntPtr handle);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int meshLabVoxelRemesh(float[] positions, uint vertexCount, int[] indices, uint indexCount,
            int resolution, uint flags, out IntPtr handle, out uint vertices, out uint outputIndices);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int meshLabVoxelRemeshManifold(float[] positions, uint vertexCount, int[] indices, uint indexCount,
            int resolution, out IntPtr handle, out uint vertices, out uint outputIndices);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int meshLabUnwrap(float[] positions, uint vertexCount, int[] indices, uint indexCount,
            float crease, float smoothing, float[] options, uint optionCount,
            out IntPtr handle, out uint vertices, out uint outputIndices, out uint charts);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int meshLabUnwrapCopy(IntPtr handle, [Out] float[] vertices, uint vertexCapacity,
            [Out] int[] indices, uint indexCapacity, [Out] int[] charts);

        /// <summary>Indexed positions produced by the voxel and simplify stages.</summary>
        internal sealed class IndexedMesh
        {
            public Vector3[] positions;
            public Vector3[] normals;
            public Vector2[] uv;
            public bool draftUv; // temporary planar UV0, not a completed unwrap
            public int[] indices;
            public int TriangleCount => indices.Length / 3;
            // What the check of the whole surface found, where the stage that made it checked it: not scanned again for the log.
            internal string checkedTopology;

            internal IndexedMesh Checked(RemeshTopology.Snapshot topology) { checkedTopology = topology.Description; return this; }

            internal IndexedMesh PrepareChannels(CancellationToken token = default)
            {
                normals = MeshGeometry.AveragedNormals(positions, indices, token);
                if (uv == null || uv.Length != positions.Length) {
                    uv = MeshGeometry.NormalizedXYUv(positions, token);
                    draftUv = true;
                }
                return this;
            }
        }

        /// <summary>Unwrapped result: split vertices with normals, UV0, meshoptimizer tangents and xatlas chart ids.</summary>
        internal sealed class Geometry
        {
            public Vector3[] positions, normals;
            public Vector2[] uv;
            public Vector4[] tangents;
            public int[] indices, charts;
            // Physical half-edge neighbours from the indexed mesh, before UV/normal splits.
            public int[] surfaceNeighbors;
            public RemeshNormalFrame.Mode normalFrameMode;
            public int chartCount;
            public bool draftUv;
            public int originalChartCount, originalSmallChartCount, smallChartCount;
        }

        public static void CheckAvailable()
            => CheckAvailable(XatlasNative.CheckPreserveShapeAvailable);

        internal static void CheckAvailable(Action requiredExports)
        {
            try {
                int native = meshLabRemeshVersion();
                if (native != AbiVersion)
                    throw new InvalidOperationException(NativeLibraryWords.OtherVersion("remesh", native, AbiVersion));
                requiredExports();
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException || e is BadImageFormatException) {
                throw new InvalidOperationException(NativeLibraryWords.Missing, e);
            }
        }

        /// <summary>resolutionField: the field of the caller's tab that sets the resolution, as a message names it.</summary>
        internal static IndexedMesh Voxelize(Vector3[] positions, int[] indices, RemeshSettings settings, CancellationToken token, string resolutionField)
            => VoxelizeCaptured(positions, indices, settings, token, "", resolutionField: resolutionField);

        public static IndexedMesh Voxelize(Vector3[] positions, int[] indices, RemeshSettings settings, CancellationToken token)
            => Voxelize(positions, indices, settings, token, AnyResolution);

        internal static IndexedMesh VoxelizeCaptured(Vector3[] positions, int[] indices, RemeshSettings settings,
            CancellationToken token, string node, Vector3[] donorPositions = null, int[] donorIndices = null,
            RemeshPlanarCap.Support support = null, string resolutionField = AnyResolution)
        {
            settings.Validate();
            token.ThrowIfCancellationRequested();
            uint flags = (settings.solve ? 1u : 0u) | (settings.shell ? 2u : 0u);
            int resolution = settings.voxelResolution;
            var result = VoxelizeRaw(positions, indices, resolution, flags, token, resolutionField);
            return GuardVoxelSolid(result, flags, resolution, token,
                retryFlags => VoxelizeRaw(positions, indices, resolution, retryFlags, token, resolutionField),
                (first, rejected, rejectedFlags, reason) => RemeshGeometryDiagnostics.CaptureFailure(
                    donorPositions ?? positions, donorIndices ?? indices, first, rejected, settings, "Voxel solid preflight", node, reason,
                    resolution, flags, rejectedFlags, support),
                () => VoxelizeRaw(positions, indices, resolution, 0, token, resolutionField, manifold: true)).PrepareChannels(token);
        }

        // A raw solid voxel result must be closed BEFORE source trimming. Otherwise
        // Simplify would treat native cleanup's missing triangle as an authored border.
        // The injected factory also lets managed tests verify retry flags and failure
        // handling without loading the plugin or changing serialized settings.
        internal static IndexedMesh GuardVoxelSolid(IndexedMesh result, uint flags, int resolution, CancellationToken token,
            Func<uint, IndexedMesh> retryWithoutSolve,
            Action<IndexedMesh, IndexedMesh, uint, string> captureFailure = null,
            Func<IndexedMesh> retryManifold = null)
        {
            token.ThrowIfCancellationRequested();
            if ((flags & 2u) != 0) return result;
            var topology = RemeshTopology.Inspect(result.positions, result.indices, token);
            if (result.TriangleCount > 0 && topology.Valid && topology.boundary.Count == 0) return result.Checked(topology);
            var repaired = RepairVoxelFins(result,token);
            if (!ReferenceEquals(repaired,result)) return repaired;
            if ((flags & 1u) == 0) {
                if (retryManifold != null) return RetryManifoldSolid(result, result, resolution, token, retryManifold, captureFailure);
                captureFailure?.Invoke(result, result, flags, topology.Description);
                throw new InvalidOperationException($"Solid voxel remesh is not a valid closed surface before trim ({topology.Description}). " +
                    "Source trimming and Simplify were not run on this result.");
            }
            UvtLog.Warn($"[Remesh] Source-fitted solid voxel output is not a valid closed surface before trim ({topology.Description}). " +
                $"Retrying voxel resolution {resolution} without source fitting; settings are unchanged.");
            var retry = retryWithoutSolve(flags & ~1u);
            token.ThrowIfCancellationRequested();
            var after = RemeshTopology.Inspect(retry.positions, retry.indices, token);
            if (retry.TriangleCount == 0 || !after.Valid || after.boundary.Count != 0) {
                repaired = RepairVoxelFins(retry,token);
                if (!ReferenceEquals(repaired,retry)) return repaired;
                if (retryManifold != null) return RetryManifoldSolid(result, retry, resolution, token, retryManifold, captureFailure);
                captureFailure?.Invoke(result, retry, flags & ~1u, after.Description);
                throw new InvalidOperationException($"Solid voxel retry without source fitting is not a valid closed surface before trim ({after.Description}). " +
                    "Source trimming and Simplify were not run on this result.");
            }
            UvtLog.Info(UvtLog.Category.RemeshDiag, $"Solid voxel fallback accepted at resolution {resolution}: " +
                $"{result.TriangleCount} → {retry.TriangleCount} faces, boundary {topology.boundary.Count} → 0; source fitting disabled for this native attempt only.");
            return retry.Checked(after);
        }

        static IndexedMesh RetryManifoldSolid(IndexedMesh first, IndexedMesh rejected, int resolution, CancellationToken token,
            Func<IndexedMesh> factory, Action<IndexedMesh, IndexedMesh, uint, string> captureFailure)
        {
            token.ThrowIfCancellationRequested();
            UvtLog.Warn($"[Remesh] Corner-based solid voxel output remains invalid at resolution {resolution}. " +
                "Retrying the same occupancy grid with a tetrahedral isosurface, without source fitting for this attempt; settings are unchanged.");
            var candidate = factory();
            token.ThrowIfCancellationRequested();
            var topology = RemeshTopology.Inspect(candidate.positions, candidate.indices, token);
            bool valid = candidate.TriangleCount > 0 && topology.Valid && topology.boundary.Count == 0;
            if (valid) {
                foreach (bool closed in RemeshTopology.ClosedVolumeFaces(candidate.positions, candidate.indices, token)) {
                    if (!closed) { valid = false; break; }
                }
            }
            if (!valid) {
                string reason = "Occupancy tetrahedra: " + topology.Description + "; nonzero component volumes required";
                captureFailure?.Invoke(first, candidate, 0, reason);
                throw new InvalidOperationException($"Solid occupancy fallback is not a valid closed volume ({reason}). " +
                    "Source trimming and Simplify were not run on this result.");
            }
            UvtLog.Info(UvtLog.Category.RemeshDiag, $"Solid occupancy fallback accepted at resolution {resolution}: " +
                $"{rejected.TriangleCount} → {candidate.TriangleCount} faces; closed topology and component volumes verified.");
            return candidate.Checked(topology);
        }

        static IndexedMesh RepairVoxelFins(IndexedMesh result, CancellationToken token)
        {
            var candidate = RemeshTopology.RemoveCollapsedFinPatches(result,token,out int removed);
            if (removed == 0) return result;
            var topology = RemeshTopology.Inspect(candidate.positions,candidate.indices,token);
            if (!topology.Valid || topology.boundary.Count != 0) return result;
            foreach (bool closed in RemeshTopology.ClosedVolumeFaces(candidate.positions,candidate.indices,token)) if (!closed) return result;
            UvtLog.Info(UvtLog.Category.RemeshDiag,$"Solid voxel cleanup removed {removed} coincident opposing fin patch faces; retained {candidate.TriangleCount} faces, closed topology verified.");
            return candidate.Checked(topology).PrepareChannels(token);
        }

        static IndexedMesh VoxelizeRaw(Vector3[] positions, int[] indices, int resolution, uint flags, CancellationToken token,
            string resolutionField, bool manifold = false)
        {
            IntPtr handle = IntPtr.Zero;
            try {
                var packed = MeshSimplifier.PackPositions(positions);
                uint vertexCount, indexCount;
                int code = manifold ? meshLabVoxelRemeshManifold(packed, (uint)positions.Length, indices, (uint)indices.Length,
                    resolution, out handle, out vertexCount, out indexCount) :
                    meshLabVoxelRemesh(packed, (uint)positions.Length, indices, (uint)indices.Length,
                    resolution, flags, out handle, out vertexCount, out indexCount);
                token.ThrowIfCancellationRequested();
                if (code != 0) throw new InvalidOperationException(VoxelError(code, resolutionField));
                return CopyMesh(handle, vertexCount, indexCount);
            }
            catch (EntryPointNotFoundException e) when (manifold) {
                throw new InvalidOperationException(NativeLibraryWords.Missing, e);
            }
            finally { if (handle != IntPtr.Zero) MeshSimplifier.meshLabMeshDestroy(handle); }
        }

        public static IndexedMesh Simplify(IndexedMesh input, RemeshSettings settings, CancellationToken token, out float error)
        {
            settings.Validate();
            var options = new MeshSimplifier.GeometrySettings {
                targetTriangles = settings.targetTriangles,
                maximumError = settings.maximumError,
                flags = (settings.regularize == RemeshRegularize.Light ? 1u : 0u) |
                    (settings.regularize == RemeshRegularize.Strong ? 2u : 0u) |
                    (settings.preserveFolds ? 4u : 0u) | (settings.pruneSmallParts ? 16u : 0u)
            };
            var topology = RemeshTopology.Inspect(input.positions, input.indices, token);
            if (!topology.Valid)
                throw new InvalidOperationException("Simplify input has invalid topology (" + topology.Description + "). Rerun Remesh or repair the source.");
            // Keep real sheet borders fixed. This also lets the postflight distinguish
            // existing openings from holes introduced by native area cleanup.
            if (topology.boundary.Count > 0) options.flags |= 8u;
            for (int attempt = 0; attempt < 6; attempt++) {
                var result = MeshSimplifier.SimplifyGeometry(input.positions, input.indices, options, token, out error, allowEmpty: true);
                if (result != null) {
                    var candidate = RemeshTopology.RemoveCollapsedFins(new IndexedMesh { positions = result.positions, indices = result.indices }, token, out int fins);
                    var after = RemeshTopology.Inspect(candidate.positions, candidate.indices, token);
                    if (after.Valid && after.PreservesBoundary(topology) && after.PreservesComponents(topology, settings.pruneSmallParts)) {
                        if (fins > 0 || attempt > 0)
                            UvtLog.Info(UvtLog.Category.RemeshDiag, $"Simplify topology: removed {fins} collapsed fin faces; retry {attempt}; " + after.Description);
                        return candidate.PrepareChannels(token);
                    }
                    UvtLog.Warn($"[Remesh] Simplify candidate rejected ({after.Description}; boundary preserved {after.PreservesBoundary(topology)}; component topology preserved {after.PreservesComponents(topology, settings.pruneSmallParts)}). Retrying with less collapse.");
                }
                else UvtLog.Warn("[Remesh] Simplify candidate was empty. Retrying with less collapse.");
                options.maximumError *= .5f;
                options.targetTriangles = Math.Max(options.targetTriangles, Math.Max(1, input.TriangleCount / (1 << (5 - attempt))));
            }
            // A reversible fallback preserves every input face rather than deleting a
            // bad triangle and leaving a new hole. Report zero error for this snapshot.
            error = 0;
            UvtLog.Warn("[Remesh] No topologically valid simplification found; retaining the remesh geometry. Increase the triangle budget or repair thin features.");
            return new IndexedMesh { positions = (Vector3[])input.positions.Clone(), indices = (int[])input.indices.Clone() }.PrepareChannels(token);
        }

        public static Geometry Unwrap(IndexedMesh input, RemeshSettings settings, CancellationToken token)
        {
            settings.Validate();
            token.ThrowIfCancellationRequested();
            // Matches ParseUnwrapOptions in Native~/src/remesh.cpp.
            UvAtlasDiagnostics.CaptureInput(input, settings);
            if (settings.unwrapper == RemeshUnwrapper.Foil) {
                // foil chooses its own seams and packing: the xatlas chart options and
                // the fragmentation search below do not apply to it.
                var foil = FoilUnwrap.Unwrap(input, settings, token);
                var measured = UvChartQuality.Measure(foil, token);
                return FinishUnwrap(input, foil, measured, settings, token);
            }
            float[] options = {
                settings.maxChartArea, settings.maxChartBoundary, settings.chartNormalDeviation, settings.chartRoundness,
                settings.chartStraightness, settings.chartNormalSeam, 0.5f, settings.chartMaxCost, settings.chartIterations,
                settings.textureResolution, settings.padding, 0, 1,
                settings.packBlockAlign ? 1 : 0, settings.packBruteForce ? 1 : 0, settings.packRotate ? 1 : 0, settings.packRotate ? 1 : 0,
            };
            var result = UnwrapWithOptions(input, options, token);
            var original = UvChartQuality.Measure(result, token);
            var best = original;
            if (settings.reduceUvFragmentation && result.chartCount > 1) {
                // More iterations or a larger maxCost alone can create MORE slivers
                // after parameterization. Compare actual output instead. Keep the
                // user's chart-size limits and packing in every trial. Final normal
                // settings never change the charting input.
                foreach (float straightness in new[] { 6f, 10f }) {
                    var trial = (float[])options.Clone();
                    trial[2] = 2; trial[3] = .01f; trial[4] = straightness;
                    // 1000 is xatlas's explicit seam constraint, not a preference.
                    trial[5] = options[5] >= 1000 ? options[5] : 4;
                    trial[7] = 5; trial[8] = 1;
                    bool same = true;
                    for (int i = 0; i < options.Length; ++i) if (!Mathf.Approximately(trial[i], options[i])) { same = false; break; }
                    if (same) continue;
                    token.ThrowIfCancellationRequested();
                    Geometry candidate;
                    try { candidate = UnwrapWithOptions(input, trial, token); }
                    catch (InvalidOperationException error) {
                        UvtLog.Warn("[Remesh] UV fragmentation alternative failed; keeping the current unwrap. " + error.Message);
                        continue;
                    }
                    var quality = UvChartQuality.Measure(candidate, token);
                    if (!quality.Improves(best, original)) continue;
                    result = candidate; best = quality;
                }
            }
            return FinishUnwrap(input, result, original, settings, token);
        }

        // Everything after the raw unwrap, the same for xatlas and foil: overlap
        // repair, optional chart merging, final normals, surface neighbours.
        static Geometry FinishUnwrap(IndexedMesh input, Geometry result, UvChartQuality original,
            RemeshSettings settings, CancellationToken token) {
            // Repair may return a new geometry: the counts go onto the one returned.
            result = UvChartRepair.Apply(result, settings, token);
            result.originalChartCount = original.charts;
            result.originalSmallChartCount = original.smallCharts;
            var best = UvChartQuality.Measure(result, token);
            result.smallChartCount = best.smallCharts;
            if (settings.mergeCharts && result.chartCount > 1 && !result.draftUv)
                UvChartMerge.Apply(result, best, settings, token);
            RemeshNormals.ApplyFinal(result, settings, token);
            result.surfaceNeighbors = RemeshSurfaceTopology.Transfer(input.positions, input.indices, result, token);
            UvAtlasDiagnostics.Log(result, $"unwrap-final mergeCharts={settings.mergeCharts}", token);
            return result;
        }

        static Geometry UnwrapWithOptions(IndexedMesh input, float[] options, CancellationToken token)
        {
            IntPtr handle = IntPtr.Zero;
            try {
                int code = meshLabUnwrap(MeshSimplifier.PackPositions(input.positions), (uint)input.positions.Length, input.indices, (uint)input.indices.Length,
                    Mathf.PI, 0f,
                    options, (uint)options.Length, out handle, out uint vertexCount, out uint indexCount, out uint charts);
                token.ThrowIfCancellationRequested();
                if (code != 0) throw new InvalidOperationException(UnwrapError(code));
                // Vertex layout is sixteen float32: position, normal, UV0, tangent.
                var data = new float[checked((int)vertexCount * 16)];
                var result = new Geometry { positions = new Vector3[vertexCount], normals = new Vector3[vertexCount],
                    uv = new Vector2[vertexCount], tangents = new Vector4[vertexCount],
                    indices = new int[indexCount], charts = new int[vertexCount], chartCount = (int)charts };
                if (meshLabUnwrapCopy(handle, data, vertexCount, result.indices, indexCount, result.charts) != 0)
                    throw new InvalidOperationException("UV unwrap output copy failed.");
                for (int i = 0; i < vertexCount; ++i) {
                    result.positions[i] = new Vector3(data[i * 16], data[i * 16 + 1], data[i * 16 + 2]);
                    result.normals[i] = new Vector3(data[i * 16 + 3], data[i * 16 + 4], data[i * 16 + 5]);
                    result.uv[i] = new Vector2(data[i * 16 + 6], data[i * 16 + 7]);
                    result.tangents[i] = new Vector4(data[i * 16 + 8], data[i * 16 + 9], data[i * 16 + 10], data[i * 16 + 11]);
                }
                // Native charting always uses averaged normals (crease PI).
                // Final normal weighting, crease splits and smoothing run once,
                // after the best UV result has been selected.
                return result;
            }
            finally { if (handle != IntPtr.Zero) meshLabRemeshDestroy(handle); }
        }

        // Regenerates vertex normals from the split geometry after the UV cut.
        // xatlas splits vertices along chart borders. RemeshNormals adds crease
        // splits only AFTER charting, then supplies the corner-fan normal groups.
        // Weighting follows the Blender
        // Weighted Normal analog: face area (meshopt's own accumulation),
        // corner angle, or both multiplied together.
        // The degeneracy gate is RELATIVE to the strongest accumulation on the
        // mesh: real captures are ~5 mm models whose raw crosses sit near 1e-7,
        // and an absolute floor there classified valid smooth vertices as
        // degenerate (the all-zero-normal regression on face-area weighting).
        // Every output vertex is its own group: hard across every split (chart borders
        // and creases alike) — the UV-island hard-edge modes.
        internal static void GenerateSplitNormals(Geometry geometry, RemeshNormalWeighting weighting)
            => GenerateSplitNormals(geometry, weighting, null);

        // With smoothAcross given (the native averaged normals), vertices that xatlas
        // duplicated along chart borders are accumulated together again: copies at one
        // position whose native normals agree share one normal, so Smooth stays
        // smooth across islands. Angle uses explicit corner-fan groups instead.
        // Returns the per-vertex normal group (null when every vertex is its own).
        internal static int[] GenerateSplitNormals(Geometry geometry, RemeshNormalWeighting weighting, Vector3[] smoothAcross)
        {
            var p = geometry.positions;
            int[] group = null;
            int groups = p.Length;
            if (smoothAcross != null) {
                group = new int[p.Length];
                var map = new System.Collections.Generic.Dictionary<(int, int, int, int, int, int), int>(p.Length);
                groups = 0;
                for (int i = 0; i < p.Length; ++i) {
                    var n = smoothAcross[i];
                    var key = (BitConverter.SingleToInt32Bits(p[i].x), BitConverter.SingleToInt32Bits(p[i].y), BitConverter.SingleToInt32Bits(p[i].z),
                        Mathf.RoundToInt(n.x * 1024f), Mathf.RoundToInt(n.y * 1024f), Mathf.RoundToInt(n.z * 1024f));
                    if (!map.TryGetValue(key, out int g)) { g = groups++; map[key] = g; }
                    group[i] = g;
                }
            }
            GenerateGroupedNormals(geometry, weighting, group);
            return group;
        }

        internal static void GenerateGroupedNormals(Geometry geometry, RemeshNormalWeighting weighting, int[] group)
        {
            var p = geometry.positions;
            int groups = p.Length;
            if (group != null) {
                groups = 0;
                foreach (int g in group) groups = Math.Max(groups, g + 1);
            }
            int G(int v) => group == null ? v : group[v];
            var sum = new Vector3[groups];
            var strongestFace = new Vector3[groups];
            void KeepFace(int g, Vector3 face)
            {
                if (face.sqrMagnitude > strongestFace[g].sqrMagnitude) strongestFace[g] = face;
            }
            bool byArea = weighting != RemeshNormalWeighting.CornerAngle;
            bool byAngle = weighting != RemeshNormalWeighting.FaceArea;
            for (int i = 0; i < geometry.indices.Length; i += 3) {
                int a = geometry.indices[i], b = geometry.indices[i + 1], c = geometry.indices[i + 2];
                int ga = G(a), gb = G(b), gc = G(c);
                Vector3 ab = p[b] - p[a], ac = p[c] - p[a], bc = p[c] - p[b];
                Vector3 n = Vector3.Cross(ab, ac); // |n| = 2 * face area
                KeepFace(ga, n); KeepFace(gb, n); KeepFace(gc, n);
                if (!byAngle) { sum[ga] += n; sum[gb] += n; sum[gc] += n; continue; }
                Vector3 face = n.sqrMagnitude > 1e-30f ? MeshGeometry.UnitDirection(n) : Vector3.zero;
                float angleA = CornerAngle(ab, ac), angleB = CornerAngle(-ab, bc), angleC = CornerAngle(-ac, -bc);
                if (byArea) { sum[ga] += n * angleA; sum[gb] += n * angleB; sum[gc] += n * angleC; }
                else { sum[ga] += face * angleA; sum[gb] += face * angleB; sum[gc] += face * angleC; }
            }
            float maxSq = 0f;
            for (int i = 0; i < sum.Length; ++i) {
                float sq = sum[i].sqrMagnitude;
                if (sq > maxSq) maxSq = sq;
            }
            float floor = maxSq * 1e-12f;
            for (int i = 0; i < p.Length; ++i) {
                int g = G(i);
                if (sum[g].sqrMagnitude > floor) geometry.normals[i] = MeshGeometry.UnitDirection(sum[g]);
                // Preserve a usable native normal when the weighted sum cancels.
                // If that is also zero, use the largest incident face of this split
                // group. A valid sliver must not inherit zero merely because another
                // face on the mesh is much larger. Truly degenerate faces stay zero.
                else if (geometry.normals[i].sqrMagnitude < 1e-12f)
                    geometry.normals[i] = MeshGeometry.UnitDirection(strongestFace[g]);
            }
        }

        // Gram-Schmidt every tangent against the final vertex normal, keeping its
        // handedness. Missing/parallel tangents need the same perpendicular fallback
        // as the bake's Basis(), so the saved mesh and baked map use the same frame.
        internal static void OrthogonalizeTangents(Geometry geometry)
        {
            if (geometry.tangents == null) return;
            for (int i = 0; i < geometry.tangents.Length; ++i) {
                var t4 = geometry.tangents[i];
                var n = geometry.normals[i];
                var t = new Vector3(t4.x, t4.y, t4.z);
                t -= n * Vector3.Dot(t, n);
                if (t.sqrMagnitude < 1e-12f) {
                    if (n.sqrMagnitude < 1e-12f) continue;
                    t = Vector3.Cross(n, Mathf.Abs(n.y) < .9f ? Vector3.up : Vector3.right);
                }
                t = MeshGeometry.UnitDirection(t);
                geometry.tangents[i] = new Vector4(t.x, t.y, t.z, t4.w < 0 ? -1 : 1);
            }
        }

        // Angle between two edge directions meeting at a corner, in radians.
        static float CornerAngle(Vector3 u, Vector3 v)
        {
            return MeshGeometry.CornerAngle(u, v);
        }

        // Port of meshopt's generateNormals smoothing pass, run on the split unwrap
        // output where every vertex is its own normal group. Each pass averages the
        // alignment-weighted normal deltas across mesh edges (aligned neighbours pull
        // more, opposing ones not at all), so smoothing flows along the surface and
        // stops at every hard edge — crease splits and UV chart borders alike.
        internal static void SmoothNormals(Geometry geometry, float smoothing)
            => SmoothNormals(geometry, smoothing, null);

        // With a normal group per vertex (see GenerateSplitNormals) the pass runs over
        // the group-welded connectivity, so it flows through chart borders that are not
        // hard edges instead of letting the copies drift apart, and every member of a
        // group ends with the same normal.
        internal static void SmoothNormals(Geometry geometry, float smoothing, int[] group)
        {
            if (smoothing <= 0) return;
            if (group != null) {
                int groups = 0;
                foreach (int g in group) groups = Math.Max(groups, g + 1);
                var welded = new Geometry { normals = new Vector3[groups], indices = new int[geometry.indices.Length] };
                for (int i = 0; i < group.Length; ++i) welded.normals[group[i]] = geometry.normals[i];
                for (int i = 0; i < geometry.indices.Length; ++i) welded.indices[i] = group[geometry.indices[i]];
                SmoothNormals(welded, smoothing, null);
                for (int i = 0; i < group.Length; ++i) geometry.normals[i] = welded.normals[group[i]];
                return;
            }
            int passes = Math.Min(10, (int)Math.Ceiling(smoothing));
            var normals = geometry.normals;
            var indices = geometry.indices;
            var delta = new Vector3[normals.Length];
            var edges = new float[normals.Length];
            for (int pass = 0; pass < passes; ++pass) {
                float alpha = 0.5f * Mathf.Min(1f, smoothing - pass);
                Array.Clear(delta, 0, delta.Length);
                Array.Clear(edges, 0, edges.Length);
                for (int i = 0; i < indices.Length; i += 3) {
                    SmoothEdge(normals, delta, edges, indices[i], indices[i + 1]);
                    SmoothEdge(normals, delta, edges, indices[i + 1], indices[i + 2]);
                    SmoothEdge(normals, delta, edges, indices[i + 2], indices[i]);
                }
                for (int i = 0; i < normals.Length; ++i) {
                    if (edges[i] <= 0) continue;
                    Vector3 n = normals[i] + delta[i] * (alpha / edges[i]);
                    float length = n.magnitude;
                    if (length > 1e-12f) normals[i] = n / length;
                }
            }
        }

        static void SmoothEdge(Vector3[] normals, Vector3[] delta, float[] edges, int a, int b)
        {
            float dp = Vector3.Dot(normals[a], normals[b]);
            float w = dp > 0f ? dp * dp : 0f;
            Vector3 d = (normals[b] - normals[a]) * w;
            delta[a] += d; edges[a] += 1f;
            delta[b] -= d; edges[b] += 1f;
        }

        static IndexedMesh CopyMesh(IntPtr handle, uint vertexCount, uint indexCount)
        {
            var result = MeshSimplifier.CopyGeometry(handle, vertexCount, indexCount);
            return new IndexedMesh { positions = result.positions, indices = result.indices };
        }

        // A caller with no field of its own for the resolution.
        const string AnyResolution = "the voxel resolution";

        // The codes of Native~/src/remesh.cpp.
        const int BadInput = 1, TooManyTriangles = 2, NothingLeft = 3, UnwrapRefused = 4, SeveralAtlases = 5, NoAtlas = 7, PointsWithoutUv = 8;

        /// <summary>Why no surface was made of a model, and the field to change.</summary>
        internal static string VoxelError(int code, string resolutionField)
        {
            switch (code) {
                case BadInput: return "The new surface could not be made: the mesh it is made from has no size, points that are no numbers, or more than five million triangles.";
                case TooManyTriangles: return $"The new surface needs more than five million triangles. Lower {resolutionField}.";
                case NothingLeft: return $"The new surface came out empty. Raise {resolutionField}.";
                default: return "The new surface could not be made: the memory ran out, or Mesh Lab's library stopped on an error.";
            }
        }

        /// <summary>Why the new mesh got no UVs, and the fields of Remesh &amp; Bake to change.</summary>
        internal static string UnwrapError(int code)
        {
            switch (code) {
                case BadInput: return "The unwrap stopped: the mesh has no size, points that are no numbers, or more than five million triangles.";
                case NothingLeft: return "The mesh has no faces left to unwrap. Lower 'Maximum error' in Simplify.";
                case UnwrapRefused: return "The unwrap does not take this mesh. Change the settings of Remesh or Simplify, and run again.";
                case SeveralAtlases: return "The islands do not fit into one texture. Lower 'Space between islands' in Normals & UV, or take a larger 'Texture size'.";
                case NoAtlas: return "The unwrap gave no UVs that can be used. Change the settings of Normals & UV, and run again.";
                case PointsWithoutUv: return "The unwrap left a part of the mesh without UVs. Change the settings of Normals & UV, and run again.";
                default: return "The unwrap stopped: the memory ran out, or Mesh Lab's library stopped on an error.";
            }
        }
    }
}
