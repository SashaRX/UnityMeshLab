using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using UnityEngine;
using A = SashaRX.UnityMeshLab.StructureProxyExactCoordinateCaptureAdapter;
using C = SashaRX.UnityMeshLab.StructureProxyExactCoordinateCapture;
using D = SashaRX.UnityMeshLab.StructureProxyOpenSheetGeometryDiagnostic;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Detached geometry-only source catalog. No Unity objects are read or modified.
    /// Coordinate-edge connectivity is a candidate partition, never proof of authored sheet identity.</summary>
    internal static class StructureProxyPreviewSource
    {
        internal const int MaximumVertices = 1000000;
        internal const int MaximumTriangles = 1000000;
        internal const int MaximumSubmeshes = 1024;
        // Leaves headroom for float32 normals, camera distances and viewport magnitudes.
        internal const float MaximumAbsoluteCoordinate = 100000000f;
        internal const int MaximumDomainVertices = 4096;
        internal const int MaximumDomainTriangles = 8192;
        internal const long MaximumDonorBytes = 256L * 1024 * 1024;
        internal const string ScopeWarning = "Geometry-only capture omits UVs, normals, textures and material payload. Exact-coordinate edge connectivity is not authored sheet identity. Confirm the selected component is one intended sheet; topology and geometry still require certification.";

        internal sealed class Domain
        {
            readonly int[] ordinals;
            internal readonly int Submesh, Component, TriangleCount, OriginalVertexCount;
            internal readonly bool IsWithinLimits;
            internal readonly string Reason;
            internal int[] FaceOrdinals => (int[])ordinals.Clone();
            internal Domain(int submesh, int component, int[] faces, int vertices)
            {
                Submesh = submesh; Component = component; ordinals = (int[])faces.Clone();
                TriangleCount = faces.Length; OriginalVertexCount = vertices;
                IsWithinLimits = TriangleCount <= MaximumDomainTriangles && vertices <= MaximumDomainVertices;
                Reason = IsWithinLimits ? "Bounded candidate; single-sheet declaration and exact topology proof still required."
                    : "Unsupported size: component exceeds 8192 faces or 4096 original vertices. No partial subset is substituted.";
            }
        }

        internal sealed class Catalog
        {
            readonly Vector3[] positions;
            readonly int[] indices;
            readonly Domain[] domains;
            internal readonly A.FrozenSource FrozenSource;
            internal readonly string SourceIdentity, GeometrySignature;
            internal readonly int TriangleCount, VertexCount;
            internal Domain[] Domains => (Domain[])domains.Clone();
            internal Vector3[] Positions => (Vector3[])positions.Clone();
            internal int[] Indices => (int[])indices.Clone();
            internal Catalog(RemeshSource donor, Domain[] domains, string identity, string signature, CancellationToken token)
            {
                positions = (Vector3[])donor.positions.Clone(); indices = (int[])donor.indices.Clone();
                this.domains = (Domain[])domains.Clone(); SourceIdentity = identity; GeometrySignature = signature;
                TriangleCount = indices.Length / 3; VertexCount = positions.Length;
                FrozenSource = new A.FrozenSource(donor, MaximumDonorBytes, token);
            }
            internal void DomainGeometry(int domainIndex, out Vector3[] points, out int[] faces)
            {
                Domain domain = GetDomain(domainIndex);
                var vertices = new List<Vector3>(); var map = new Dictionary<int, int>();
                int[] ordinals = domain.FaceOrdinals; faces = new int[ordinals.Length * 3];
                for (int f = 0; f < ordinals.Length; ++f)
                    for (int k = 0; k < 3; ++k) {
                        int original = indices[ordinals[f] * 3 + k];
                        if (!map.TryGetValue(original, out int compact)) {
                            compact = vertices.Count; map.Add(original, compact); vertices.Add(positions[original]);
                        }
                        faces[f * 3 + k] = compact;
                    }
                points = vertices.ToArray();
            }
            internal D.Request BindDomain(int domainIndex, float distance, int target, bool declaredSingleSheet)
            {
                Domain domain = GetDomain(domainIndex);
                if (!declaredSingleSheet) throw new InvalidOperationException("Explicit single-sheet declaration is required.");
                if (!domain.IsWithinLimits) throw new InvalidOperationException(domain.Reason);
                return new D.Request(FrozenSource, domain.FaceOrdinals, 0, domain.Submesh,
                    SourceIdentity + ":submesh=" + domain.Submesh + ":component=" + domain.Component,
                    C.Policy.GeometryOnlyExactCoordinates, distance, target, D.OptIn.GeometryOnly);
            }
            Domain GetDomain(int index)
            {
                if ((uint)index >= (uint)domains.Length) throw new ArgumentOutOfRangeException(nameof(index));
                return domains[index];
            }
        }

        /// <summary>triangleSubmeshes must contain only triangle topology, verified by the caller before readback.
        /// Clones every input before analysis. Call only with exclusively owned detached arrays.</summary>
        internal static Catalog Capture(Vector3[] positions, int[][] triangleSubmeshes, string sourceIdentity,
            bool exactCoordinateConnectivity = false, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (!exactCoordinateConnectivity) throw new InvalidOperationException("Explicit exact-coordinate geometry-only connectivity policy required.");
            if (positions == null || positions.Length == 0 || positions.Length > MaximumVertices ||
                triangleSubmeshes == null || triangleSubmeshes.Length == 0 || triangleSubmeshes.Length > MaximumSubmeshes ||
                string.IsNullOrWhiteSpace(sourceIdentity) || sourceIdentity.Length > 3000)
                throw new ArgumentException("Missing or oversized geometry capture or source identity.");
            var points = (Vector3[])positions.Clone();
            var submeshes = new int[triangleSubmeshes.Length][];
            int indexCount = 0;
            for (int s = 0; s < submeshes.Length; ++s) {
                token.ThrowIfCancellationRequested(); var source = triangleSubmeshes[s];
                if (source == null || source.Length % 3 != 0 || source.Length > MaximumTriangles * 3 - indexCount)
                    throw new ArgumentException("Triangle submesh is missing, malformed or exceeds the capture limit.");
                submeshes[s] = (int[])source.Clone(); indexCount += source.Length;
            }
            if (indexCount == 0) throw new ArgumentException("The selected mesh has no triangles.");
            int[] canonical = CanonicalVertices(points, token);
            var indices = new int[indexCount]; var materials = new int[indexCount / 3];
            var domains = new List<Domain>(); int offset = 0;
            for (int s = 0; s < submeshes.Length; ++s) {
                token.ThrowIfCancellationRequested(); int[] faces = submeshes[s];
                foreach (int vertex in faces) {
                    token.ThrowIfCancellationRequested();
                    if ((uint)vertex >= (uint)points.Length) throw new ArgumentException("Triangle index is outside the captured vertex array.");
                }
                Array.Copy(faces, 0, indices, offset * 3, faces.Length);
                for (int f = 0; f < faces.Length / 3; ++f) materials[offset + f] = s;
                DiscoverDomains(faces, canonical, s, offset, domains, token); offset += faces.Length / 3;
            }
            string signature = Fingerprint(points, submeshes, token);
            var donor = new RemeshSource {
                positions = points, indices = indices, faceMaterials = materials,
                vertexRenderer = new int[points.Length], sourceTriangleCount = indexCount / 3,
                sourceTriangleIds = Enumerable.Range(0, indexCount / 3).ToArray(),
                faceLocalTriangleIds = Enumerable.Range(0, indexCount / 3).ToArray(),
                structureOwners = new[] {new StructureProxySourceOwner {
                    NodeId = 0, SourceMeshId = sourceIdentity, GeometrySignature = signature, LocalToCapture = Matrix4x4.identity, LocalBounds = LocalBounds(points, token)}},
                structureNodes = new[] {new StructureProxySourceNode {ParentId = -1, SiblingIndex = 0, RelativePath = sourceIdentity}},
                rendererToSpace = new[] {Matrix4x4.identity}, rendererLayer = new[] {0},
                warnings = new[] {ScopeWarning}
            };
            token.ThrowIfCancellationRequested();
            return new Catalog(donor, domains.ToArray(), sourceIdentity, signature, token);
        }

        static Bounds LocalBounds(Vector3[] points, CancellationToken token)
        {
            double minX = points[0].x, minY = points[0].y, minZ = points[0].z;
            double maxX = minX, maxY = minY, maxZ = minZ;
            foreach (var point in points) {
                token.ThrowIfCancellationRequested();
                minX = Math.Min(minX, point.x); minY = Math.Min(minY, point.y); minZ = Math.Min(minZ, point.z);
                maxX = Math.Max(maxX, point.x); maxY = Math.Max(maxY, point.y); maxZ = Math.Max(maxZ, point.z);
            }
            if (maxX - minX > float.MaxValue || maxY - minY > float.MaxValue || maxZ - minZ > float.MaxValue)
                throw new ArgumentException("Source bounds exceed finite float32 preview range.");
            return new Bounds(new Vector3((float)((minX + maxX) * .5), (float)((minY + maxY) * .5), (float)((minZ + maxZ) * .5)),
                new Vector3((float)(maxX - minX), (float)(maxY - minY), (float)(maxZ - minZ)));
        }
        static int[] CanonicalVertices(Vector3[] points, CancellationToken token)
        {
            var lookup = new Dictionary<(int, int, int), int>(); var canonical = new int[points.Length];
            for (int i = 0; i < points.Length; ++i) {
                token.ThrowIfCancellationRequested(); var p = points[i];
                if (!Finite(p.x) || !Finite(p.y) || !Finite(p.z)) throw new ArgumentException("Non-finite source coordinates are unsupported.");
                if (Math.Abs(p.x) > MaximumAbsoluteCoordinate || Math.Abs(p.y) > MaximumAbsoluteCoordinate || Math.Abs(p.z) > MaximumAbsoluteCoordinate)
                    throw new ArgumentException("Source coordinates exceed the diagnostic preview-safe range of ±100,000,000 mesh-local units. No geometry was rescaled or substituted.");
                var key = (Bits(p.x), Bits(p.y), Bits(p.z));
                if (!lookup.TryGetValue(key, out int id)) { id = lookup.Count; lookup.Add(key, id); }
                canonical[i] = id;
            }
            return canonical;
        }
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);

        static void DiscoverDomains(int[] faces, int[] canonical, int submesh, int offset, List<Domain> domains, CancellationToken token)
        {
            int count = faces.Length / 3; var parents = Enumerable.Range(0, count).ToArray();
            var edges = new Dictionary<(int, int), int>();
            for (int f = 0; f < count; ++f) {
                token.ThrowIfCancellationRequested();
                for (int k = 0; k < 3; ++k) {
                    int a = canonical[faces[f * 3 + k]], b = canonical[faces[f * 3 + (k + 1) % 3]];
                    if (a > b) { int swap = a; a = b; b = swap; }
                    // Degenerate triangles remain visible in the catalog and will fail exact capture.
                    if (a == b) continue;
                    if (edges.TryGetValue((a, b), out int previous)) {
                        int left = Root(parents, f), right = Root(parents, previous);
                        parents[Math.Max(left, right)] = Math.Min(left, right);
                    } else edges.Add((a, b), f);
                }
            }
            var groups = new Dictionary<int, List<int>>(); var ordered = new List<List<int>>();
            for (int f = 0; f < count; ++f) {
                token.ThrowIfCancellationRequested(); int root = Root(parents, f);
                if (!groups.TryGetValue(root, out var list)) { list = new List<int>(); groups.Add(root, list); ordered.Add(list); }
                list.Add(f + offset);
            }
            for (int c = 0; c < ordered.Count; ++c) {
                token.ThrowIfCancellationRequested(); var used = new HashSet<int>();
                foreach (int ordinal in ordered[c]) for (int k = 0; k < 3; ++k) used.Add(faces[(ordinal - offset) * 3 + k]);
                domains.Add(new Domain(submesh, c, ordered[c].ToArray(), used.Count));
            }
        }
        static int Root(int[] parents, int value)
        {
            while (parents[value] != value) { parents[value] = parents[parents[value]]; value = parents[value]; }
            return value;
        }
        internal static string Fingerprint(Vector3[] points, int[][] submeshes, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            using (var bytes = new MemoryStream()) using (var writer = new BinaryWriter(bytes)) {
                writer.Write("PreviewSourceGeometry-v1"); writer.Write(points.Length);
                foreach (var point in points) { token.ThrowIfCancellationRequested(); writer.Write(Bits(point.x)); writer.Write(Bits(point.y)); writer.Write(Bits(point.z)); }
                writer.Write(submeshes.Length);
                foreach (var submesh in submeshes) {
                    token.ThrowIfCancellationRequested(); writer.Write(submesh.Length);
                    foreach (int index in submesh) { token.ThrowIfCancellationRequested(); writer.Write(index); }
                }
                writer.Flush(); bytes.Position = 0;
                using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            }
        }
    }
}

