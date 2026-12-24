// CollisionMeshBuilder.cs — High-level API for collision mesh generation.
// Simplified mode: CollisionSimplifier (meshoptimizer, shape edges kept); Convex Decomposition uses CoACD (CollisionCoacd) or V-HACD via ConvexDecompNative.

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    public static class CollisionMeshBuilder
    {
        // V-HACD's intermediate hull count grows exponentially with recursion depth and
        // its merge phase allocates O(n²) work. Keep the historical V-HACD default as
        // a hard work-budget boundary; the native bridge enforces the same limit.
        public const int MaxConvexRecursionDepth = 10;
        // A closed triangulated convex polyhedron has 2V - 4 faces. Unity allows
        // 255 triangles per convex collider, so 128 vertices gives at most 252.
        public const int MaxConvexVertices = 128;
        public const int MaxConvexTriangles = 255;

        // ── Simplified mode ──

        public struct SimplifiedResult
        {
            public bool ok;
            public string error;
            public Mesh mesh;
            public int sourceTriCount;
            public int resultTriCount;
            public float resultError;
        }

        /// <summary>
        /// The earlier entry point, kept for code outside the package: <paramref name="targetError"/>
        /// (meshoptimizer's relative error, a fraction of the mesh's size) is taken as the fraction
        /// of the bounds diagonal, with the default shape edge angle and the triangle ratio as a target.
        /// New code takes the overload with <see cref="CollisionSimplifier.Settings"/>.
        /// </summary>
        public static SimplifiedResult BuildSimplified(Mesh sourceMesh, float targetRatio, float targetError) =>
            BuildSimplified(sourceMesh, new CollisionSimplifier.Settings
            {
                maxError = Mathf.Clamp01(targetError),
                featureAngle = CollisionSimplifier.DefaultFeatureAngle,
                targetRatio = Mathf.Clamp01(targetRatio),
            });

        /// <summary>
        /// A simplified non-convex collision mesh: positions only, welded, reduced within
        /// <see cref="CollisionSimplifier.Settings.maxError"/> of the bounds diagonal while
        /// every shape edge (a turn sharper than the feature angle, an open edge) stays an edge.
        /// </summary>
        internal static SimplifiedResult BuildSimplified(Mesh sourceMesh, CollisionSimplifier.Settings settings)
        {
            Mesh readable = null;
            bool isCopy = false;
            try
            {
                readable = MeshAccess.Readable(sourceMesh, out isCopy);
                return BuildSimplifiedReadable(readable, settings);
            }
            catch (InvalidOperationException e) when (IsNativeLoadFailure(e.InnerException))
            {
                return new SimplifiedResult { error = LibraryMissing(e.InnerException) };
            }
            finally { if (isCopy && readable != null) UnityEngine.Object.DestroyImmediate(readable); }
        }

        static SimplifiedResult BuildSimplifiedReadable(Mesh sourceMesh, CollisionSimplifier.Settings settings)
        {
            var result = new SimplifiedResult();
            if (sourceMesh == null) { result.error = "Source mesh is null"; return result; }
            if (!ValidateSource(sourceMesh, out string error)) { result.error = error; return result; }

            ExtractMeshData(sourceMesh, out var positions, out var triangles);
            var simplified = CollisionSimplifier.Simplify(positions, triangles, settings);
            result.sourceTriCount = simplified.sourceTriangles;
            if (!simplified.ok) { result.error = simplified.error; return result; }
            result.ok = true;
            result.resultTriCount = simplified.indices.Length / 3;
            result.resultError = simplified.resultError;
            result.mesh = CreateMesh(sourceMesh.name + "_collision", simplified.positions, simplified.indices);
            return result;
        }

        internal static Mesh CreateMesh(string name, Vector3[] positions, int[] indices)
        {
            var mesh = new Mesh { name = name, indexFormat = positions.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(positions);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        // ── Convex Decomposition mode ──

        /// <summary>
        /// CoACD cuts a closed mesh by planes where it is concave (no voxels); V-HACD voxelises.
        /// With CoACD a part that is not closed is decomposed by V-HACD.
        /// </summary>
        public enum ConvexEngine { CoACD, VHACD }

        /// <summary>
        /// What happens to a piece that is not closed before it is simplified or decomposed
        /// (<see cref="CollisionOpenRepair"/>): its holes closed by flat caps; or caps and, where a
        /// cap cannot close a hole, a voxel remesh into a closed solid; or left open (CoACD then
        /// gives it to V-HACD). A sheet without thickness is always kept as it is.
        /// </summary>
        public enum OpenMeshes { CloseHoles, Remesh, Leave }

        public struct ConvexDecompSettings
        {
            public ConvexEngine engine;
            /// <summary>A part that is not closed: caps, caps and remesh, or left open (<see cref="CollisionOpenRepair"/>).</summary>
            public OpenMeshes openMeshes;
            /// <summary>CoACD: the largest concavity a hull may keep, relative to the part's size; 0 = 0.05.</summary>
            public float concavity;
            public int   maxHulls;
            public int   resolution;
            public int   maxVertsPerHull;
            /// <summary>Allowed volume error (%) relative to occupied voxels, not a minimum hull volume.</summary>
            public float minVolumePerHull;
            public int   maxRecursionDepth;
            public bool  shrinkWrap;
            public int   fillMode;        // 0=FloodFill, 1=SurfaceOnly, 2=RaycastFill
            public int   minEdgeLength;
            public bool  findBestPlane;
            public bool  groupNearbyParts;
            public float partMergeDistance; // fraction of source bounds diagonal; 0 = disconnected pieces only
            public float partMergeAngle;    // principal-plane angle in degrees
            public bool prepareElements;
            public float boxFillThreshold;  // closed volume / oriented bounding box volume
            public float elementFitError;   // sampled distance / element bounds diagonal
            public int elementRemeshResolution;
            public int elementTargetTriangles;
            public bool preferSimpleShapes;
            public float shapeFitError; // sampled distance / group bounds diagonal
            public float projectionThicknessRatio;
            /// <summary>
            /// Model units. An opening wider than this is not closed by a fitted box or profile,
            /// by an element's replacement or by a hull (CollisionOpeningGuard); 0 sets no limit.
            /// </summary>
            public float maxClosedGap;

            public static ConvexDecompSettings Default => new ConvexDecompSettings
            {
                engine            = ConvexEngine.CoACD,
                concavity         = CollisionCoacd.DefaultConcavity,
                maxHulls          = 16,
                resolution        = 100000,
                maxVertsPerHull   = 64,
                minVolumePerHull  = 1f,
                maxRecursionDepth = 10,
                shrinkWrap        = true,
                fillMode          = 0,
                minEdgeLength     = 2,
                findBestPlane     = false,
                partMergeDistance = .02f,
                partMergeAngle    = 50f,
                boxFillThreshold  = .9f,
                elementFitError   = .02f,
                elementRemeshResolution = 32,
                elementTargetTriangles = 64,
                shapeFitError = .035f,
                projectionThicknessRatio = .25f
            };

            /// <summary>Coarse prop colliders: close small detail within similarly oriented parts.</summary>
            public static ConvexDecompSettings CoarseParts
            {
                get
                {
                    var settings = Default;
                    settings.maxHulls = 8;
                    settings.maxVertsPerHull = 16;
                    settings.minVolumePerHull = 85f;
                    settings.groupNearbyParts = true;
                    settings.prepareElements = true;
                    return settings;
                }
            }

            public static ConvexDecompSettings Structural
            {
                get { var s = CoarseParts; s.preferSimpleShapes = true; s.shapeFitError = .075f; return s; }
            }
        }

        public enum ShapeKind { ConvexMesh, Box, Projected }

        [Serializable]
        public struct ShapeReport
        {
            public ShapeKind kind;
            public int groupIndex;
            public Vector3 center, size, projectionNormal;
            public Quaternion rotation;
            public int profileVertices;
            public float sampledError;
            public string detail;
        }

        public enum ElementPreparation { Source, Box, RemeshDecimate, Decimate }

        public struct ElementReport
        {
            public int groupIndex, elementIndex, sourceTriangles, preparedTriangles;
            public Vector3 principalSize;
            public float boxFill; // -1 when the source has no valid closed volume
            public float sampledError; // relative to the element bounds diagonal
            public ElementPreparation preparation;
            public string detail;
        }

        public struct ConvexDecompResult
        {
            public bool ok;
            public string error;
            public List<Mesh> hulls;
            /// <summary>
            /// The hulls as plain data, while the decomposition runs (on a worker, see <see cref="Decompose"/>):
            /// <see cref="Materialize"/> turns them into <see cref="hulls"/> on the main thread.
            /// </summary>
            internal List<Piece> pieces;
            public int sourceTriCount;
            /// <summary>Part groups found before any were joined to fit Max Hulls.</summary>
            public int partGroupCount;
            /// <summary>Part groups joined into their nearest neighbours so the hulls fit Max Hulls.</summary>
            public int mergedPartGroups;
            /// <summary>
            /// The widest opening (model units) a hull still closes although it is wider than
            /// the settings' largest closed gap. 0 = none.
            /// </summary>
            public float closedOpening;
            /// <summary>Whether the hulls that close <see cref="closedOpening"/> had reached Max Hulls.</summary>
            public bool closedAtHullLimit;
            /// <summary>Parts decomposed by CoACD, and by V-HACD.</summary>
            public int coacdParts, vhacdParts;
            /// <summary>Parts CoACD could not take (not closed) and V-HACD decomposed instead.</summary>
            public int notClosedParts;
            /// <summary>Pieces that were not closed and were made closed: by caps on their holes, by a remesh.</summary>
            public int cappedParts, remeshedParts;
            /// <summary>Open pieces kept as they are: sheets without thickness, and pieces no repair closed.</summary>
            public int sheetParts, openParts;
            /// <summary>Why the first piece left open stays open.</summary>
            public string openReason;
            /// <summary>Parts CoACD split into more hulls than the budget (pieces apart it cannot join): V-HACD took them.</summary>
            public int overBudgetParts;
            /// <summary>CoACD was asked for but the native plugin is a build without it: V-HACD ran.</summary>
            public bool coacdUnavailable;
            public List<ElementReport> elementReports;
            public List<ShapeReport> shapeReports;
        }

        /// <summary>
        /// A mesh as the decomposition works on it: a name, positions and one triangle list. Plain data: the
        /// decomposition runs on a worker, and a Unity Mesh is made of it only at the end, on the main thread.
        /// </summary>
        internal sealed class Piece
        {
            internal string name;
            internal Vector3[] positions;
            internal int[] indices;

            internal Piece(string name, Vector3[] positions, int[] indices)
            {
                this.name = name;
                this.positions = positions;
                this.indices = indices;
            }
        }

        /// <summary>
        /// Decompose a mesh into convex hulls with the settings' engine (CoACD, a part that is not
        /// closed by V-HACD). Returns one Mesh per convex hull. Main thread; the work is
        /// <see cref="Decompose"/>, which a job runs on a worker.
        /// </summary>
        public static ConvexDecompResult BuildConvexDecomposition(Mesh sourceMesh, ConvexDecompSettings settings)
        {
            if (sourceMesh == null)
                return new ConvexDecompResult { hulls = new List<Mesh>(), partGroupCount = 1, error = "Source mesh is null" };
            Mesh readable = null;
            bool isCopy = false;
            try
            {
                readable = MeshAccess.Readable(sourceMesh, out isCopy);
                if (readable == null)
                    return new ConvexDecompResult { hulls = new List<Mesh>(), partGroupCount = 1, error = "Source mesh is null" };
                if (!ValidateSource(readable, out string error))
                    return new ConvexDecompResult { hulls = new List<Mesh>(), partGroupCount = 1, error = error };
                ExtractMeshData(readable, out var positions, out var indices);
                var result = Decompose(sourceMesh.name, positions, indices, settings);
                Materialize(ref result);
                return result;
            }
            finally { if (isCopy && readable != null) UnityEngine.Object.DestroyImmediate(readable); }
        }

        /// <summary>
        /// The decomposition on plain data (a source checked by <see cref="ValidateSource"/> and read by
        /// <see cref="ExtractMeshData"/>), safe on a worker: the hulls come back as
        /// <see cref="ConvexDecompResult.pieces"/>, for <see cref="Materialize"/> on the main thread.
        /// </summary>
        internal static ConvexDecompResult Decompose(string name, Vector3[] positions, int[] indices, ConvexDecompSettings settings)
        {
            var source = new Piece(name, positions, indices);
            try
            {
                // The grouped path keeps openings per part group; the whole mesh is one decomposition.
                bool grouped = settings.groupNearbyParts || settings.prepareElements || settings.preferSimpleShapes;
                var result = grouped
                    ? DecomposePiece(source, settings)
                    : DecomposeKeepingOpenings(source, source, settings);
                if (result.ok) RebuildFlatHullFaces(result.pieces);
                return result;
            }
            catch (Exception e) when (IsNativeLoadFailure(e))
            {
                return new ConvexDecompResult { pieces = new List<Piece>(), error = LibraryMissing(e) };
            }
        }

        /// <summary>
        /// The result's hulls as Unity meshes (<see cref="ConvexDecompResult.hulls"/>), from its pieces. Main thread.
        /// </summary>
        internal static void Materialize(ref ConvexDecompResult result)
        {
            var hulls = new List<Mesh>();
            if (result.ok && result.pieces != null)
                foreach (var piece in result.pieces) hulls.Add(CreateMesh(piece.name, piece.positions, piece.indices));
            result.hulls = hulls;
            result.pieces = null;
        }

        /// <summary>
        /// A hull's coplanar faces are one flat area: its inner points go and its triangles are
        /// flipped to the Delaunay ones, so a hull face has no needles (CollisionPlanarRegions).
        /// </summary>
        static void RebuildFlatHullFaces(List<Piece> hulls)
        {
            foreach (var hull in hulls)
            {
                var positions = hull.positions;
                var triangles = (int[])hull.indices.Clone();
                var slots = MeshGeometry.WeldPositions(positions, out int count);
                var welded = new Vector3[count];
                for (int v = 0; v < positions.Length; v++) welded[slots[v]] = positions[v];
                for (int i = 0; i < triangles.Length; i++) triangles[i] = slots[triangles[i]];
                var flat = new CollisionPlanarRegions.Settings { angle = CollisionPlanarRegions.DefaultAngle,
                    planeTolerance = CollisionSimplifier.Diagonal(welded) * HullPlaneTolerance };
                CollisionPlanarRegions.Rebuild(welded, triangles, flat, out var rebuilt, out var indices, out _);
                if (indices.Length < 12) continue;
                hull.positions = rebuilt;
                hull.indices = indices;
            }
        }

        // A hull's points are a convex hull's corners in floats: a face's are coplanar to
        // about a ten-thousandth of the hull's size.
        const float HullPlaneTolerance = 1e-4f;

        internal static bool IsNativeLoadFailure(Exception e) => e is DllNotFoundException ||
            e is EntryPointNotFoundException || e is BadImageFormatException;

        // A result says what to do about a missing library; which one and which call of it goes to the Console.
        static string LibraryMissing(Exception e)
        {
            UvtLog.Warn("[Collision] " + e.Message);
            return NativeLibraryWords.Missing;
        }

        internal static bool ValidateSource(Mesh mesh, out string error)
        {
            error = null;
            var vertices = mesh.vertices;
            if (vertices.Length == 0) { error = "Mesh has no vertices"; return false; }
            foreach (var v in vertices)
                if (float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
                    float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z))
                { error = "Mesh contains non-finite positions"; return false; }
            int count = 0;
            for (int s = 0; s < mesh.subMeshCount; ++s)
            {
                if (!MeshFaces.Is(mesh.GetTopology(s)))
                { error = "Collision generation requires submeshes of triangles or quads"; return false; }
                var indices = mesh.GetTriangles(s);
                if (indices.Length % 3 != 0) { error = "Invalid triangle count"; return false; }
                foreach (int index in indices)
                    if (index < 0 || index >= vertices.Length)
                    { error = "Triangle index out of bounds"; return false; }
                count += indices.Length;
            }
            if (count < 3) { error = "Mesh has no triangles"; return false; }
            return true;
        }

        // The checks of ValidateSource that a piece made by the decomposition itself can fail.
        static bool ValidatePiece(Piece piece, out string error)
        {
            error = null;
            if (piece.positions.Length == 0) { error = "Mesh has no vertices"; return false; }
            foreach (var v in piece.positions)
                if (float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
                    float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z))
                { error = "Mesh contains non-finite positions"; return false; }
            if (piece.indices.Length % 3 != 0) { error = "Invalid triangle count"; return false; }
            foreach (int index in piece.indices)
                if (index < 0 || index >= piece.positions.Length)
                { error = "Triangle index out of bounds"; return false; }
            if (piece.indices.Length < 3) { error = "Mesh has no triangles"; return false; }
            return true;
        }

        static ConvexDecompResult DecomposePiece(Piece source, ConvexDecompSettings settings)
        {
            var result = new ConvexDecompResult { pieces = new List<Piece>(), partGroupCount = 1 };

            if (source == null)
            {
                result.error = "Source mesh is null";
                return result;
            }

            if (!ValidatePiece(source, out string error))
            {
                result.error = error;
                return result;
            }

            if (float.IsNaN(settings.minVolumePerHull) || float.IsInfinity(settings.minVolumePerHull) || settings.minVolumePerHull < 0)
            {
                result.error = "Volume error threshold must be finite and non-negative";
                return result;
            }

            if (!CollisionCoacd.ValidConcavity(settings.concavity))
            {
                result.error = "Concavity must be 0.01-1";
                return result;
            }

            if (!CollisionOpeningGuard.Valid(settings.maxClosedGap))
            {
                result.error = "The largest gap a collider may close must be finite and non-negative";
                return result;
            }

            if (settings.groupNearbyParts || settings.prepareElements || settings.preferSimpleShapes)
            {
                if (!ValidPartSettings(settings))
                {
                    result.error = "Part gap must be 0 or 0.0001-10% of bounds diagonal; part angle must be 0-90 degrees";
                    return result;
                }
                if (settings.prepareElements && !CollisionElementPreprocessor.ValidSettings(settings))
                {
                    result.error = "Invalid settings for preparing pieces: fill 50-100%, fit error 0.01-10%, voxel resolution 16-256, triangle budget 12-4096";
                    return result;
                }
                if (settings.preferSimpleShapes && !CollisionShapeFitter.ValidSettings(settings))
                {
                    result.error = "Shape fit must be 0.01-10%; projection thickness ratio must be 1-100%";
                    return result;
                }
                return BuildGroupedDecomposition(source, settings);
            }

            Vector3[] positions = source.positions;
            int vertexCount = positions.Length;

            // Flatten positions to float[] (x,y,z interleaved)
            float[] flatVerts = new float[vertexCount * 3];
            for (int i = 0; i < vertexCount; i++)
            {
                flatVerts[i * 3 + 0] = positions[i].x;
                flatVerts[i * 3 + 1] = positions[i].y;
                flatVerts[i * 3 + 2] = positions[i].z;
            }

            int[] indices = source.indices;
            result.sourceTriCount = indices.Length / 3;

            if (settings.engine == ConvexEngine.CoACD && DecomposeWithCoacd(source.name, positions, indices, settings, ref result))
                return result;

            // Bound vertices by the triangle budget, not PhysX's vertex limit.
            int maxVPH = Mathf.Clamp(settings.maxVertsPerHull, 8, MaxConvexVertices);
            int maxRecursionDepth = Mathf.Clamp(settings.maxRecursionDepth, 1, MaxConvexRecursionDepth);

            IntPtr ctx = IntPtr.Zero;
            try
            {
                ctx = ConvexDecompNative.ConvexDecomp_Compute(
                    flatVerts, vertexCount,
                    indices, indices.Length,
                    Mathf.Clamp(settings.maxHulls, 1, 64),
                    Mathf.Clamp(settings.resolution, 10000, 1000000),
                    maxVPH,
                    settings.minVolumePerHull,
                    maxRecursionDepth,
                    settings.shrinkWrap ? 1 : 0,
                    Mathf.Clamp(settings.fillMode, 0, 2),
                    Mathf.Clamp(settings.minEdgeLength, 1, 8),
                    settings.findBestPlane ? 1 : 0);

                if (ctx == IntPtr.Zero)
                {
                    result.error = "V-HACD computation failed";
                    return result;
                }

                int hullCount = ConvexDecompNative.ConvexDecomp_GetHullCount(ctx);
                if (hullCount == 0)
                {
                    result.error = "V-HACD produced zero hulls";
                    return result;
                }

                for (int h = 0; h < hullCount; h++)
                {
                    int vCount = ConvexDecompNative.ConvexDecomp_GetHullVertexCount(ctx, h);
                    int iCount = ConvexDecompNative.ConvexDecomp_GetHullIndexCount(ctx, h);
                    if (vCount < 4 || vCount > MaxConvexVertices || iCount < 12 ||
                        iCount % 3 != 0 || iCount / 3 > MaxConvexTriangles)
                    {
                        result.error = $"Hull {h} exceeds Unity's convex budget or has no closed volume ({vCount} vertices, {iCount / 3} triangles)";
                        return result;
                    }

                    float[] hullVerts = new float[vCount * 3];
                    int[]   hullIdx   = new int[iCount];

                    ConvexDecompNative.ConvexDecomp_GetHullVertices(ctx, h, hullVerts, hullVerts.Length);
                    ConvexDecompNative.ConvexDecomp_GetHullIndices(ctx, h, hullIdx, hullIdx.Length);

                    var hullPositions = new Vector3[vCount];
                    for (int v = 0; v < vCount; v++)
                    {
                        hullPositions[v] = new Vector3(
                            hullVerts[v * 3 + 0],
                            hullVerts[v * 3 + 1],
                            hullVerts[v * 3 + 2]);
                    }

                    result.pieces.Add(new Piece(source.name + "_hull" + h, hullPositions, hullIdx));
                }

                result.vhacdParts = 1;
                result.ok = true;
            }
            finally
            {
                if (ctx != IntPtr.Zero)
                    ConvexDecompNative.ConvexDecomp_Destroy(ctx);
                if (!result.ok) result.pieces.Clear();
            }

            return result;
        }

        /// <summary>
        /// CoACD on a closed mesh. False when the mesh is not closed: the caller runs V-HACD.
        /// True when CoACD answered, the hulls or the error in <paramref name="result"/>.
        /// </summary>
        static bool DecomposeWithCoacd(string name, Vector3[] positions, int[] indices,
            ConvexDecompSettings settings, ref ConvexDecompResult result)
        {
            CollisionCoacd.Status status;
            List<CollisionCoacd.Hull> hulls;
            try
            {
                status = CollisionCoacd.Decompose(positions, indices, settings.concavity,
                    Mathf.Clamp(settings.maxHulls, 1, 64), Mathf.Clamp(settings.maxVertsPerHull, 8, MaxConvexVertices), out hulls);
            }
            catch (EntryPointNotFoundException)
            {
                // A plugin built before CoACD: V-HACD takes the part, the result says so.
                result.coacdUnavailable = true;
                return false;
            }
            if (status == CollisionCoacd.Status.NotClosed)
            {
                result.notClosedParts = 1;
                return false;
            }
            if (status != CollisionCoacd.Status.Ok) { result.error = $"CoACD failed ({status})"; return true; }
            if (hulls.Count > Mathf.Clamp(settings.maxHulls, 1, 64))
            {
                // CoACD joins only hulls that touch: pieces apart from each other stay one hull each.
                result.overBudgetParts = 1;
                return false;
            }
            for (int h = 0; h < hulls.Count; h++)
            {
                var hull = hulls[h];
                int triangles = hull.indices.Length / 3;
                if (hull.positions.Length < 4 || hull.positions.Length > MaxConvexVertices || triangles < 4 || triangles > MaxConvexTriangles)
                {
                    result.error = $"Hull {h} exceeds Unity's convex budget or has no closed volume ({hull.positions.Length} vertices, {triangles} triangles)";
                    result.pieces.Clear();
                    return true;
                }
                result.pieces.Add(new Piece($"{name}_hull{h}", hull.positions, hull.indices));
            }
            result.coacdParts = 1;
            result.ok = result.pieces.Count > 0;
            if (!result.ok) result.error = "CoACD produced zero hulls";
            return true;
        }

        static bool ValidPartSettings(ConvexDecompSettings settings) =>
            !float.IsNaN(settings.partMergeDistance) && !float.IsInfinity(settings.partMergeDistance) &&
            (settings.partMergeDistance == 0 || settings.partMergeDistance >= .000001f && settings.partMergeDistance <= .1f) &&
            !float.IsNaN(settings.partMergeAngle) && !float.IsInfinity(settings.partMergeAngle) &&
            settings.partMergeAngle >= 0 && settings.partMergeAngle <= 90;

        static ConvexDecompResult BuildGroupedDecomposition(Piece source, ConvexDecompSettings settings)
        {
            var positions = source.positions;
            var indices = source.indices;
            var parts = CollisionPartGrouper.Group(positions, indices, settings.groupNearbyParts ? settings.partMergeDistance : 0, settings.partMergeAngle);
            var result = new ConvexDecompResult {
                pieces = new List<Piece>(), sourceTriCount = indices.Length / 3, partGroupCount = parts.Count,
                elementReports = new List<ElementReport>(), shapeReports = new List<ShapeReport>()
            };
            int budget = Mathf.Clamp(settings.maxHulls, 1, 64);
            // Fewer hulls than groups: the nearest groups share a hull, never an error.
            parts = CollisionPartGrouper.MergeToBudget(parts, budget, out result.mergedPartGroups);
            if (result.mergedPartGroups > 0)
                UvtLog.Info($"Collision: {source.name} has {result.partGroupCount} part groups for Max Hulls {budget}; joined the nearest into {parts.Count}.");
            var prepared = new List<Piece>();
            var outputs = new List<ConvexDecompResult>();
            var rawPieces = new List<Piece>();
            var fitReasons = new string[parts.Count];
            var limits = new int[parts.Count];
            bool prepareElements = settings.prepareElements;
            bool simpleShapes = settings.preferSimpleShapes;
            settings.groupNearbyParts = false;
            settings.prepareElements = false;
            settings.preferSimpleShapes = false;
            for (int i = 0; i < parts.Count; i++)
            {
                rawPieces.Add(BuildPartPiece(source.name, positions, parts[i].indices));
                prepared.Add(null);
                limits[i] = budget / parts.Count + (i < budget % parts.Count ? 1 : 0);
                settings.maxHulls = limits[i];
                var output = BuildGroupOutput(i);
                outputs.Add(output);
                if (!output.ok) { result.error = $"Part group {i}: {output.error}"; return result; }
            }
            // Simple parts may use fewer hulls than their share. Give that unused
            // budget only to groups that still hit their limit, never across groups.
            while (true)
            {
                int used = 0;
                var capped = new List<int>();
                for (int i = 0; i < outputs.Count; i++)
                {
                    used += outputs[i].pieces.Count;
                    if (outputs[i].pieces.Count == limits[i]) capped.Add(i);
                }
                int spare = budget - used;
                if (spare <= 0 || capped.Count == 0) break;
                for (int n = 0; n < capped.Count && n < spare; n++)
                {
                    int i = capped[n];
                    limits[i] += spare / capped.Count + (n < spare % capped.Count ? 1 : 0);
                    settings.maxHulls = limits[i];
                    var output = BuildGroupOutput(i);
                    outputs[i] = output;
                    if (!output.ok) { result.error = $"Part group {i}: {output.error}"; return result; }
                }
            }
            for (int i = 0; i < outputs.Count; i++)
            {
                var output = outputs[i];
                foreach (var hull in output.pieces)
                {
                    hull.name = source.name + "_hull" + result.pieces.Count;
                    result.pieces.Add(hull);
                }
                result.coacdParts += output.coacdParts;
                result.vhacdParts += output.vhacdParts;
                result.notClosedParts += output.notClosedParts;
                result.overBudgetParts += output.overBudgetParts;
                result.cappedParts += output.cappedParts;
                result.remeshedParts += output.remeshedParts;
                result.sheetParts += output.sheetParts;
                result.openParts += output.openParts;
                result.openReason ??= output.openReason;
                result.coacdUnavailable |= output.coacdUnavailable;
                if (output.closedOpening > result.closedOpening)
                {
                    result.closedOpening = output.closedOpening;
                    result.closedAtHullLimit = output.closedAtHullLimit;
                }
                if (output.shapeReports != null) result.shapeReports.AddRange(output.shapeReports);
                else foreach (var hull in output.pieces) result.shapeReports.Add(new ShapeReport {
                    kind = ShapeKind.ConvexMesh, groupIndex = i, sampledError = -1,
                    detail = fitReasons[i] ?? "3D decomposition requested." });
            }
            result.elementReports.RemoveAll(r => outputs[r.groupIndex].shapeReports != null);
            for (int i = 0; i < result.elementReports.Count; i++) {
                var report = result.elementReports[i]; report.elementIndex = i; result.elementReports[i] = report;
            }
            result.ok = true;
            return result;

            ConvexDecompResult BuildGroupOutput(int i)
            {
                if (simpleShapes) {
                    if (CollisionShapeFitter.TryBuild(rawPieces[i], settings, i, out var fitted)) return fitted;
                    fitReasons[i] = fitted.error;
                }
                if (prepared[i] == null && prepareElements)
                    prepared[i] = BuildPreparedPartPiece(source.name, positions, parts[i], settings, i, result.elementReports);
                return DecomposeKeepingOpenings(prepared[i] ?? rawPieces[i], rawPieces[i], settings);
            }
        }

        /// <summary>
        /// A retry's result with the first run's reason for V-HACD: a retry runs as V-HACD
        /// outright and knows neither that the part was open nor that CoACD was missing.
        /// </summary>
        static ConvexDecompResult KeepingWhyVhacd(ConvexDecompResult finer, ConvexDecompResult first)
        {
            finer.notClosedParts = first.notClosedParts;
            finer.overBudgetParts = first.overBudgetParts;
            finer.cappedParts = first.cappedParts;
            finer.remeshedParts = first.remeshedParts;
            finer.sheetParts = first.sheetParts;
            finer.openParts = first.openParts;
            finer.openReason = first.openReason;
            finer.coacdUnavailable = first.coacdUnavailable;
            return finer;
        }

        /// <summary>
        /// The settings' engine on <paramref name="mesh"/>, split further while a hull stands in space
        /// <paramref name="model"/> leaves empty wider than the settings' largest closed gap.
        /// A coarser volume error (V-HACD) or concavity (CoACD) stops splitting early and bridges
        /// the model's openings; each retry lowers the one the engine that ran reads, and the result whose hulls lie closest
        /// to the model is kept.
        /// </summary>
        static ConvexDecompResult DecomposeKeepingOpenings(Piece mesh, Piece model, ConvexDecompSettings settings)
        {
            // A part that is not closed is closed first (caps, or a remesh when asked), so CoACD takes
            // it and the opening guard measures against a surface without a missing underside.
            var repair = CollisionOpenRepair.Repair(mesh.positions, mesh.indices, settings.openMeshes, settings.maxClosedGap);
            var repaired = repair.pieces.Changed > 0 ? new Piece(mesh.name, repair.positions, repair.indices) : null;
            // The part is the model: its repair is the guard's surface too, never remeshed twice.
            TriangleBvh surface = null;
            if (ReferenceEquals(mesh, model) && settings.maxClosedGap > 0)
                surface = repaired != null ? new TriangleBvh(repair.positions, repair.indices) : new TriangleBvh(mesh.positions, mesh.indices);
            var result = DecomposeGuarded(repaired ?? mesh, model, settings, surface);
            result.cappedParts = repair.pieces.capped;
            result.remeshedParts = repair.pieces.remeshed;
            result.sheetParts = repair.pieces.sheets;
            result.openParts = repair.pieces.open;
            result.openReason = repair.pieces.openReason;
            return result;
        }

        /// <summary>
        /// The surface the opening guard measures against: the model, closed as the part was, so a
        /// cap over a missing underside is model surface and not an opening.
        /// </summary>
        static TriangleBvh GuardSurface(Piece model, ConvexDecompSettings settings)
        {
            var repair = CollisionOpenRepair.Repair(model.positions, model.indices, settings.openMeshes, settings.maxClosedGap);
            return repair.pieces.Changed > 0
                ? new TriangleBvh(repair.positions, repair.indices)
                : new TriangleBvh(model.positions, model.indices);
        }

        static ConvexDecompResult DecomposeGuarded(Piece mesh, Piece model, ConvexDecompSettings settings, TriangleBvh surface)
        {
            var result = DecomposePiece(mesh, settings);
            if (!result.ok || !(settings.maxClosedGap > 0)) return result;
            surface ??= GuardSurface(model, settings);
            float limit = settings.maxClosedGap * .5f;
            float span = OpenSpan(result.pieces, surface);
            // Retry with the engine that ran: a part CoACD gave back to V-HACD goes to V-HACD again.
            var ran = settings;
            if (result.coacdParts == 0) ran.engine = ConvexEngine.VHACD;
            foreach (var finerSettings in CollisionOpeningGuard.Finer(ran))
            {
                if (span <= limit) break;
                // A failed run leaves no hulls; the result so far stands.
                var finer = DecomposePiece(mesh, finerSettings);
                if (!finer.ok) break;
                float finerSpan = OpenSpan(finer.pieces, surface);
                if (finerSpan < span) { result = KeepingWhyVhacd(finer, result); span = finerSpan; }
            }
            // No finer split opened it: say so, and whether the hull budget was the cause; the hulls stand.
            if (span > limit)
            {
                result.closedOpening = span * 2;
                result.closedAtHullLimit = result.pieces.Count >= Mathf.Clamp(settings.maxHulls, 1, 64);
            }
            return result;
        }

        static float OpenSpan(List<Piece> hulls, TriangleBvh surface)
        {
            float span = 0;
            foreach (var hull in hulls)
                span = Mathf.Max(span, CollisionOpeningGuard.OpenSpan(hull.positions, hull.indices, surface));
            return span;
        }

        static Piece BuildPreparedPartPiece(string name, Vector3[] positions, CollisionPartGrouper.Part part,
            ConvexDecompSettings settings, int group, List<ElementReport> reports)
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            foreach (var element in part.Elements)
            {
                var prepared = CollisionElementPreprocessor.Prepare(positions, element.indices, settings, out var report);
                report.groupIndex = group;
                report.elementIndex = reports.Count;
                reports.Add(report);
                int offset = vertices.Count;
                vertices.AddRange(prepared.positions);
                foreach (int index in prepared.indices) triangles.Add(offset + index);
            }
            return new Piece(name, vertices.ToArray(), triangles.ToArray());
        }

        static Piece BuildPartPiece(string name, Vector3[] positions, List<int> indices)
        {
            var remap = new Dictionary<int, int>();
            var vertices = new List<Vector3>();
            var triangles = new int[indices.Count];
            for (int i = 0; i < indices.Count; i++)
            {
                int source = indices[i];
                if (!remap.TryGetValue(source, out int index))
                {
                    index = vertices.Count;
                    remap.Add(source, index);
                    vertices.Add(positions[source]);
                }
                triangles[i] = index;
            }
            return new Piece(name, vertices.ToArray(), triangles);
        }

        public static void ExtractMeshData(Mesh mesh, out Vector3[] positions, out int[] triangles)
        {
            positions = mesh.vertices;
            var allTris = new List<int>();
            for (int s = 0; s < mesh.subMeshCount; s++)
                allTris.AddRange(mesh.GetTriangles(s));
            triangles = allTris.ToArray();
        }
    }
}
