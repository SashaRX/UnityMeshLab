// GroupedShellTransfer.Source.cs — the source half of the transfer: everything that
// follows from the source mesh alone, prepared once and read by each of its targets.

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.MeshLab
{
    public static partial class GroupedShellTransfer
    {
        /// <summary>
        /// A source mesh and what the transfer works out from it alone: its shells with their
        /// partitions, transforms, bounds and search trees. Nothing in it depends on a target, so
        /// the targets of one run share it, one target after another: the parts measured on first
        /// use are not guarded against two threads.
        /// </summary>
        internal sealed class TransferSource
        {
            static readonly ParallelOptions ShellTreeOptions = new ParallelOptions { MaxDegreeOfParallelism = System.Math.Max(1, System.Environment.ProcessorCount - 1) };

            internal string Name { get; }
            internal Vector3[] Verts { get; }
            internal int[] Tris { get; }
            internal Vector2[] Uv0 { get; }
            internal Vector2[] Uv2 { get; }
            internal Vector3[] Normals { get; }
            internal int TriCount => Tris.Length / 3;
            internal bool HasBothUvs => Uv0.Length == Verts.Length && Uv2.Length == Verts.Length;

            // Per triangle
            internal Vector3[] TriPosA { get; private set; }
            internal Vector3[] TriPosB { get; private set; }
            internal Vector3[] TriPosC { get; private set; }
            internal Vector2[] TriUv0A { get; private set; }
            internal Vector2[] TriUv0B { get; private set; }
            internal Vector2[] TriUv0C { get; private set; }
            internal Vector2[] TriUv2A { get; private set; }
            internal Vector2[] TriUv2B { get; private set; }
            internal Vector2[] TriUv2C { get; private set; }
            internal Vector3[] TriNormal { get; private set; }
            internal int[] FaceToShell { get; private set; }

            // Per shell
            internal List<UvShell> Shells { get; private set; }
            internal Vector3[] Centroid3D { get; private set; }
            internal float[] Uv0Area { get; private set; }
            internal SpatialPartitioner.ShellPartitionResult[] Partitions { get; private set; }
            internal bool[] IsRibbon { get; private set; }
            internal Vector3[] RibbonAxis { get; private set; }
            internal Vector3[] RibbonAxis2 { get; private set; }
            internal Vector3[] RibbonCentroid { get; private set; }
            /// <summary>[shell][partition]: a tree over the faces of that partition, for shells split into several.</summary>
            internal TriangleBvh2D[][] PartitionBvh { get; private set; }
            /// <summary>[shell][partition]: that partition's own UV0 → UV2 similarity.</summary>
            internal SimilarityTransform[][] PartitionXform { get; private set; }
            internal SimilarityTransform[] Transforms { get; private set; }
            internal bool[] Mirrored { get; private set; }
            internal Vector3[] AabbMin { get; private set; }
            internal Vector3[] AabbMax { get; private set; }
            internal Vector2[] Uv2Min { get; private set; }
            internal Vector2[] Uv2Max { get; private set; }
            internal Vector3[] AvgNormal { get; private set; }
            internal Vector3[] AreaNormal { get; private set; }
            internal TriangleBvh2D[] ShellUv0Bvh { get; private set; }
            internal TriangleBvh[] ShellBvh3D { get; private set; }
            /// <summary>Per shell with a 3D tree: the mesh's face of each of the tree's faces.</summary>
            internal int[][] ShellBvh3DFaceMap { get; private set; }
            internal Vector3[][] ShellBvh3DFaceNormals { get; private set; }
            /// <summary>Per shell in a UV0 overlap group: every shell of that group.</summary>
            internal List<int>[] OverlapMembers { get; private set; }

            // Of the whole mesh
            internal float MeshDiagonal { get; private set; }
            internal float AvgUv0Edge { get; private set; }
            /// <summary>The groups of shells that lie over each other in UV0.</summary>
            internal List<List<int>> OverlapGroups { get; private set; }
            internal int MaxOverlapGroupSize { get; private set; }
            /// <summary>How many sources a target shell may be offered before it is left as it is.</summary>
            internal int MaxRetries { get; private set; }

            bool prepared;
            TriangleBvh2D globalUv0Bvh;
            Dictionary<(Vector3 position, Vector2 uv0), Vector2>[] exactVertices;
            double[] worstStretch;
            bool? atlasRecoveryAllowed;
            NearestFacingFace facingAny;
            NearestFacingFace[] facingInShell;
            NearestFacingFace[][] facingInPartition;
            Vector3[] triCentre;
            readonly Dictionary<List<int>, NearestFacingFace> facingCentres = new Dictionary<List<int>, NearestFacingFace>();
            readonly Dictionary<int, (TriangleBvh tree, int[] faces, Vector3[] normals)> smallShellTrees
                = new Dictionary<int, (TriangleBvh tree, int[] faces, Vector3[] normals)>();

            internal TransferSource(string name, Vector3[] verts, int[] tris, Vector2[] uv0, Vector2[] uv2, Vector3[] normals)
            {
                Name = name; Verts = verts; Tris = tris; Uv0 = uv0; Uv2 = uv2; Normals = normals;
            }

            /// <summary>Reads the mesh: on the editor's main thread only.</summary>
            internal static TransferSource Read(Mesh mesh)
            {
                var uv0 = new List<Vector2>(); mesh.GetUVs(0, uv0);
                var uv2 = new List<Vector2>(); mesh.GetUVs(1, uv2);
                return new TransferSource(mesh.name, mesh.vertices, mesh.triangles, uv0.ToArray(), uv2.ToArray(), mesh.normals);
            }

            /// <summary>
            /// Works out what the targets share, once; safe on a worker. False when the user
            /// cancelled meanwhile, and the next call starts it again.
            /// </summary>
            internal bool Prepare(string targetName)
            {
                if (prepared) return true;
                ReadTriangles();
                Shells = UvShellExtractor.Extract(Uv0, Tris);
                Centroid3D = new Vector3[Shells.Count];
                Uv0Area = new float[Shells.Count];
                FaceToShell = new int[TriCount];
                for (int si = 0; si < Shells.Count; si++)
                {
                    foreach (int f in Shells[si].faceIndices)
                        FaceToShell[f] = si;
                    Centroid3D[si] = ShellCentroid(Shells[si], Verts);
                    Uv0Area[si] = ShellUvArea(Shells[si], Tris, Uv0);
                }
                Partition();

                UvProgress.ReportFromBackground($"'{targetName}' · Phase 1b — transforms ({Shells.Count} src)");
                if (UvProgress.CancelRequested) return false;
                FitTransforms();
                MeasureShells();
                MeasureMesh();
                BuildShellTrees();
                GroupOverlaps();
                prepared = true;
                return true;
            }

            void ReadTriangles()
            {
                int count = TriCount;
                TriPosA = new Vector3[count]; TriPosB = new Vector3[count]; TriPosC = new Vector3[count];
                TriUv0A = new Vector2[count]; TriUv0B = new Vector2[count]; TriUv0C = new Vector2[count];
                TriUv2A = new Vector2[count]; TriUv2B = new Vector2[count]; TriUv2C = new Vector2[count];
                TriNormal = new Vector3[count];
                for (int f = 0; f < count; f++)
                {
                    int i0 = Tris[f * 3], i1 = Tris[f * 3 + 1], i2 = Tris[f * 3 + 2];
                    TriPosA[f] = Verts[i0]; TriPosB[f] = Verts[i1]; TriPosC[f] = Verts[i2];
                    TriUv0A[f] = Uv0[i0];  TriUv0B[f] = Uv0[i1];  TriUv0C[f] = Uv0[i2];
                    TriUv2A[f] = Uv2[i0];  TriUv2B[f] = Uv2[i1];  TriUv2C[f] = Uv2[i2];
                    TriNormal[f] = Vector3.Cross(TriPosB[f] - TriPosA[f], TriPosC[f] - TriPosA[f]).normalized;
                }
            }

            // Splits the shells whose UV0 overlaps itself, and gives each partition a tree and a
            // similarity of its own: each has one UV0 → UV2 mapping, so its transform is clean and
            // keeps aspect ratios, unlike a per-vertex interpolation.
            void Partition()
            {
                int count = Shells.Count;
                Partitions = SpatialPartitioner.PartitionShells(Shells, Uv0, Tris, Verts);
                IsRibbon = new bool[count];
                RibbonAxis = new Vector3[count];
                RibbonAxis2 = new Vector3[count];
                RibbonCentroid = new Vector3[count];
                PartitionBvh = new TriangleBvh2D[count][];
                PartitionXform = new SimilarityTransform[count][];
                for (int si = 0; si < count; si++)
                {
                    var pr = Partitions[si];
                    if (!pr.hasOverlap) continue;
                    IsRibbon[si] = StripParameterization.IsRibbon(Shells[si], Verts, Tris,
                        out RibbonAxis[si], out RibbonAxis2[si], out RibbonCentroid[si]);
                    if (pr.partitionCount <= 1) continue;

                    PartitionBvh[si] = new TriangleBvh2D[pr.partitionCount];
                    PartitionXform[si] = new SimilarityTransform[pr.partitionCount];
                    for (int pi = 0; pi < pr.partitionCount; pi++)
                    {
                        var faces = SpatialPartitioner.GetPartitionFaces(Shells[si], pr, pi);
                        if (faces.Length == 0) continue;
                        PartitionBvh[si][pi] = new TriangleBvh2D(TriUv0A, TriUv0B, TriUv0C, faces);

                        var vertices = new HashSet<int>();
                        foreach (int f in faces)
                        {
                            vertices.Add(Tris[f * 3]);
                            vertices.Add(Tris[f * 3 + 1]);
                            vertices.Add(Tris[f * 3 + 2]);
                        }
                        PartitionXform[si][pi] = FitTransform(vertices, new List<int>(faces), out _);
                    }
                }
            }

            void FitTransforms()
            {
                Transforms = new SimilarityTransform[Shells.Count];
                Mirrored = new bool[Shells.Count];
                for (int si = 0; si < Shells.Count; si++)
                    Transforms[si] = FitTransform(Shells[si].vertexIndices, Shells[si].faceIndices, out Mirrored[si]);
            }

            // Mirrored: the signed areas of UV0 and UV2 disagree.
            SimilarityTransform FitTransform(HashSet<int> vertices, List<int> faces, out bool mirrored)
            {
                var indices = new int[vertices.Count];
                vertices.CopyTo(indices);
                mirrored = ComputeSignedArea(Tris, Uv0, faces) * ComputeSignedArea(Tris, Uv2, faces) < 0f;
                return ComputeSimilarityTransform(Uv0, Uv2, indices, mirrored);
            }

            // The 3D box of each shell, its UV2 box (for the test of a transform that leaves it)
            // and its average normals.
            void MeasureShells()
            {
                int count = Shells.Count;
                AabbMin = new Vector3[count]; AabbMax = new Vector3[count];
                Uv2Min = new Vector2[count]; Uv2Max = new Vector2[count];
                AvgNormal = new Vector3[count]; AreaNormal = new Vector3[count];
                for (int si = 0; si < count; si++)
                {
                    (AabbMin[si], AabbMax[si]) = VertexBounds(Shells[si], Verts);
                    Vector2 min2 = new Vector2(float.MaxValue, float.MaxValue);
                    Vector2 max2 = new Vector2(float.MinValue, float.MinValue);
                    foreach (int vi in Shells[si].vertexIndices)
                    {
                        min2 = Vector2.Min(min2, Uv2[vi]);
                        max2 = Vector2.Max(max2, Uv2[vi]);
                    }
                    Uv2Min[si] = min2; Uv2Max[si] = max2;

                    Vector3 normal = Vector3.zero;
                    foreach (int f in Shells[si].faceIndices)
                        normal += TriNormal[f];
                    AvgNormal[si] = normal.sqrMagnitude > 1e-8f ? normal.normalized : Vector3.up;
                    AreaNormal[si] = ComputeShellAreaNormal(Shells[si], Tris, Verts);
                }
            }

            // The scales the adaptive thresholds are taken from.
            void MeasureMesh()
            {
                // The source's surface: a far vertex no face uses would widen every distance tolerance.
                var (min, max) = MeshGeometry.FaceBounds(Verts, Tris);
                MeshDiagonal = (max - min).magnitude;

                double length = 0; int edges = 0;
                for (int f = 0; f < TriCount; f++)
                {
                    length += (TriUv0B[f] - TriUv0A[f]).magnitude;
                    length += (TriUv0C[f] - TriUv0B[f]).magnitude;
                    length += (TriUv0A[f] - TriUv0C[f]).magnitude;
                    edges += 3;
                }
                AvgUv0Edge = edges > 0 ? (float)(length / edges) : 0.01f;
            }

            // Each shell's trees are its own (built from shared arrays read only), so the shells are built on the cores;
            // a tree is the same whichever thread builds it.
            void BuildShellTrees()
            {
                int count = Shells.Count;
                ShellUv0Bvh = new TriangleBvh2D[count];
                ShellBvh3D = new TriangleBvh[count];
                ShellBvh3DFaceMap = new int[count][];
                ShellBvh3DFaceNormals = new Vector3[count][];
                Parallel.For(0, count, ShellTreeOptions, si =>
                {
                    var faces = Shells[si].faceIndices;
                    bool large = faces.Count > kMinFacesForShellBvh;
                    if (large)
                        ShellUv0Bvh[si] = new TriangleBvh2D(TriUv0A, TriUv0B, TriUv0C, faces.ToArray());
                    if (!large && !Partitions[si].hasOverlap) return;
                    (ShellBvh3D[si], ShellBvh3DFaceMap[si], ShellBvh3DFaceNormals[si]) = ShellTree(faces);
                });
            }

            // A 3D tree over the faces, the mesh's face of each of its own and their normals: for the
            // normal-filtered queries of the overlap projection and of the clean charts' geometric fallbacks.
            (TriangleBvh tree, int[] faces, Vector3[] normals) ShellTree(List<int> faces)
            {
                var corners = new Vector3[faces.Count * 3];
                var indices = new int[faces.Count * 3];
                var normals = new Vector3[faces.Count];
                for (int i = 0; i < faces.Count; i++)
                {
                    int f = faces[i];
                    corners[i * 3]     = TriPosA[f];
                    corners[i * 3 + 1] = TriPosB[f];
                    corners[i * 3 + 2] = TriPosC[f];
                    indices[i * 3]     = i * 3;
                    indices[i * 3 + 1] = i * 3 + 1;
                    indices[i * 3 + 2] = i * 3 + 2;
                    normals[i] = TriNormal[f];
                }
                return (new TriangleBvh(corners, indices), faces.ToArray(), normals);
            }

            /// <summary>
            /// The 3D tree an overlap transfer projects a target onto this shell with. A small shell has none, as the
            /// similarity of its UV0 → UV2 carries the target; where its UV2 strays from that similarity by more than
            /// <paramref name="tolerance"/> (a chart whose stretching was evened out) it gets one, built once.
            /// </summary>
            internal (TriangleBvh tree, int[] faces, Vector3[] normals) ProjectionTree(int shell, float tolerance)
            {
                if (ShellBvh3D[shell] != null || (Transforms[shell].valid && Transforms[shell].residual <= tolerance))
                    return (ShellBvh3D[shell], ShellBvh3DFaceMap[shell], ShellBvh3DFaceNormals[shell]);
                if (!smallShellTrees.TryGetValue(shell, out var small))
                {
                    small = ShellTree(Shells[shell].faceIndices);
                    smallShellTrees.Add(shell, small);
                }
                return small;
            }

            void GroupOverlaps()
            {
                // The overlap detector is quadratic, so never run it for attacker-controlled,
                // highly fragmented meshes.
                bool scan = Shells.Count <= kMaxShellsForOverlapScan;
                OverlapGroups = scan ? UvShellExtractor.FindOverlapGroups(Shells) : new List<List<int>>();
                if (!scan)
                    UvtLog.Warn($"[GroupedTransfer] Skipping quadratic UV overlap scan for {Shells.Count} source shells (limit {kMaxShellsForOverlapScan}).");

                MaxOverlapGroupSize = 0;
                OverlapMembers = new List<int>[Shells.Count];
                foreach (var group in OverlapGroups)
                {
                    MaxOverlapGroupSize = Mathf.Max(MaxOverlapGroupSize, group.Count);
                    foreach (int si in group)
                        OverlapMembers[si] = group;
                }
                // The larger the largest overlap group, the more sources a target may need to try.
                MaxRetries = scan ? Mathf.Clamp(MaxOverlapGroupSize + 2, 5, Shells.Count) : Mathf.Min(5, Shells.Count);
            }

            /// <summary>A UV0 tree over every face; only a merged shell taken from all sources reads it.</summary>
            internal TriangleBvh2D GlobalUv0Bvh => globalUv0Bvh ??= new TriangleBvh2D(TriUv0A, TriUv0B, TriUv0C);

            /// <summary>The nearest face among those listed that faces a direction.</summary>
            internal NearestFacingFace Facing(int[] faces)
                => new NearestFacingFace(faces, TriPosA, TriPosB, TriPosC, TriNormal);

            /// <summary>The same over every face of the source.</summary>
            internal NearestFacingFace FacingAny => facingAny ??= Facing(Enumerable.Range(0, TriCount).ToArray());

            /// <summary>The same over the faces of one shell.</summary>
            internal NearestFacingFace FacingInShell(int shell)
            {
                facingInShell ??= new NearestFacingFace[Shells.Count];
                return facingInShell[shell] ??= ShellBvh3D[shell] != null
                    ? new NearestFacingFace(ShellBvh3DFaceMap[shell], TriPosA, TriPosB, TriPosC, ShellBvh3DFaceNormals[shell], ShellBvh3D[shell])
                    : Facing(Shells[shell].faceIndices.ToArray());
            }

            /// <summary>The same over the faces of one partition of a shell split into several.</summary>
            internal NearestFacingFace FacingInPartition(int shell, int partition)
            {
                facingInPartition ??= new NearestFacingFace[Shells.Count][];
                var partitions = facingInPartition[shell] ??= new NearestFacingFace[Partitions[shell].partitionCount];
                return partitions[partition] ??= Facing(SpatialPartitioner.GetPartitionFaces(Shells[shell], Partitions[shell], partition));
            }

            /// <summary>The same over the faces of a group of shells, each face as near as its middle is.</summary>
            internal NearestFacingFace FacingCentres(List<int> group)
            {
                if (facingCentres.TryGetValue(group, out var facing)) return facing;
                if (triCentre == null)
                {
                    triCentre = new Vector3[TriCount];
                    for (int f = 0; f < triCentre.Length; f++) triCentre[f] = (TriPosA[f] + TriPosB[f] + TriPosC[f]) / 3f;
                }
                facing = new NearestFacingFace(group.SelectMany(si => Shells[si].faceIndices).ToArray(),
                    triCentre, triCentre, triCentre, TriNormal);
                facingCentres.Add(group, facing);
                return facing;
            }

            /// <summary>The UV2 of each of a shell's vertices by its position and UV0, where that is one UV2.</summary>
            internal Dictionary<(Vector3 position, Vector2 uv0), Vector2> ExactVertices(int shell)
            {
                exactVertices ??= new Dictionary<(Vector3 position, Vector2 uv0), Vector2>[Shells.Count];
                return exactVertices[shell] ??= ExactVertexUvs(Shells[shell], Verts, Uv0, Uv2);
            }

            /// <summary>The worst stretch of a source chart's own UV2.</summary>
            internal double WorstStretchOf(int shell)
            {
                if (worstStretch == null)
                {
                    worstStretch = new double[Shells.Count];
                    for (int si = 0; si < worstStretch.Length; si++) worstStretch[si] = -1;
                }
                if (worstStretch[shell] < 0)
                    worstStretch[shell] = WorstStretch(Shells[shell].faceIndices, Tris, Verts, vertex => Uv2[vertex]);
                return worstStretch[shell];
            }

            /// <summary>
            /// Whether the source's own atlas is clean. Only then may a target's layout be replaced
            /// by one placed against it: over a faulty atlas no placement can be shown to be better.
            /// </summary>
            internal bool AtlasRecoveryAllowed => atlasRecoveryAllowed ??= AtlasIsClean();

            bool AtlasIsClean()
            {
                var atlas = UvAtlasDiagnostics.Measure(new RemeshNative.Geometry {
                    uv = Uv2, indices = Tris, charts = new int[Uv2.Length]
                }, CancellationToken.None, comparisonBudget: OverlapScanBudget(TriCount));
                if (!atlas.complete)
                    UvtLog.Info($"[GroupedTransfer] The lightmap UV of '{Name}' lies over itself in too many places to check. "
                        + "Shells that come out stretched or folded are not repaired.");
                return atlas.complete && atlas.pairs == 0
                    && atlas.invalidFaces == 0 && atlas.degenerateFaces == 0
                    && atlas.outOfBoundsVertices == 0;
            }
        }

        /// <summary>
        /// The prepared sources of one run of the transfer. A source serves a target in every LOD, so
        /// what is worked out from it is kept until the run is over. Past the limit a source is
        /// prepared for its target and let go: the ones already kept go on saving their time.
        /// </summary>
        internal sealed class TransferSourceCache
        {
            // A few hundred bytes a face: a run holds some 200 MB at most.
            const int kMaxFaces = 1 << 19;

            readonly Dictionary<Mesh, TransferSource> sources = new Dictionary<Mesh, TransferSource>();
            int faces;

            /// <summary>The source of a mesh, read on the first call: on the editor's main thread only.</summary>
            internal TransferSource Of(Mesh mesh)
            {
                if (sources.TryGetValue(mesh, out var source)) return source;
                source = TransferSource.Read(mesh);
                if (source.TriCount <= kMaxFaces - faces)
                {
                    sources.Add(mesh, source);
                    faces += source.TriCount;
                }
                return source;
            }
        }
    }
}
