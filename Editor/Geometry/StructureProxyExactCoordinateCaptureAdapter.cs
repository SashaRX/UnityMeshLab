using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using C = SashaRX.UnityMeshLab.StructureProxyExactCoordinateCapture;
using F = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate.Float3;
namespace SashaRX.UnityMeshLab
{
    /// <summary>Opt-in adapter for a detached RemeshSource. Invoke only after completed
    /// capture/readbacks with exclusive ownership (no concurrent source mutation).
    /// All original managed donor channels stay in a deep snapshot. External Unity lightmap
    /// handles are retained as identities, not immutable resource bytes. Never called by defaults.</summary>
    internal static class StructureProxyExactCoordinateCaptureAdapter
    {
        static readonly object authority = new object();
        internal sealed class FrozenSource
        {
            readonly StructureProxyGuardedDonorSnapshot snapshot;
            internal readonly long CopiedArrayBytes;
            internal bool HasExternalLightmapHandles => snapshot.HasExternalLightmapHandles;
            internal FrozenSource(RemeshSource source, long maximumDonorBytes, CancellationToken token = default)
            {
                snapshot = new StructureProxyGuardedDonorSnapshot(source, maximumDonorBytes, token);
                CopiedArrayBytes = snapshot.CopiedArrayBytes;
            }
            internal RemeshSource CreateOriginalDonorCopy(CancellationToken token = default) => snapshot.CreateDetachedCopy(token);
        }
        internal sealed class Result
        {
            readonly FrozenSource source;
            readonly bool authenticated;
            readonly StructureProxySourceOwner[] owners;
            readonly StructureProxySourceNode[] nodes;
            readonly int[] localIds, faceOrdinals;
            readonly Vector3 up;
            internal readonly C.Result Geometry;
            internal readonly C.Request Binding;
            internal readonly int OwnerId, MaterialId;
            internal readonly string SourceMeshId, OwnerGeometrySignature;
            internal int[] OriginalFaceOrdinals => (int[])faceOrdinals.Clone();
            internal bool AppliesTo(FrozenSource candidate) => authenticated && ReferenceEquals(source, candidate) && Geometry.Accepted && Geometry.AppliesTo(Binding);
            internal Result(object key, FrozenSource source, RemeshSource donor, C.Request binding, C.Result geometry, int[] ordinals, int owner, int material)
            {
                authenticated = ReferenceEquals(key, authority); this.source = source; Binding = binding; Geometry = geometry; OwnerId = owner; MaterialId = material;
                faceOrdinals = (int[])ordinals.Clone(); localIds = ordinals.Select(i => donor.faceLocalTriangleIds[i]).ToArray();
                owners = (StructureProxySourceOwner[])donor.structureOwners.Clone();
                nodes = donor.structureNodes == null ? null : (StructureProxySourceNode[])donor.structureNodes.Clone();
                up = donor.groundNormal; SourceMeshId = owners[owner].SourceMeshId; OwnerGeometrySignature = owners[owner].GeometrySignature;
            }
            internal RemeshSource CreateOriginalDonorCopy(CancellationToken token = default) => source.CreateOriginalDonorCopy(token);
            internal StructureProxyInput CreateGeometryInput()
            {
                if (!AppliesTo(source)) throw new InvalidOperationException("Exact-coordinate capture was rejected.");
                return new StructureProxyInput {
                    Positions = Geometry.Positions.Select(p => new Vector3(p.X,p.Y,p.Z)).ToArray(), Indices = Geometry.Indices,
                    SourceTriangleIds = Geometry.SourceFaceIds, FaceLocalTriangleIds = (int[])localIds.Clone(),
                    FaceOwners = Enumerable.Repeat(OwnerId, faceOrdinals.Length).ToArray(), FaceMaterials = Enumerable.Repeat(MaterialId, faceOrdinals.Length).ToArray(),
                    Owners = (StructureProxySourceOwner[])owners.Clone(), Nodes = nodes == null ? null : (StructureProxySourceNode[])nodes.Clone(), Up = up
                };
            }
        }
        internal static Result Capture(FrozenSource source, int[] explicitOriginalFaceOrdinals, int owner, int material,
            string explicitlyBoundedSingleSheetDomain, C.Policy policy, int maximumWork = 10000000, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (source == null || explicitOriginalFaceOrdinals == null || explicitOriginalFaceOrdinals.Length == 0 || explicitOriginalFaceOrdinals.Length > 8192)
                throw new ArgumentException("A frozen source and explicit bounded triangle domain are required.");
            // Copy before examining. All source data below belongs to a detached deep copy.
            int[] selected = (int[])explicitOriginalFaceOrdinals.Clone(); RemeshSource donor = source.CreateOriginalDonorCopy(token);
            if (donor.positions == null || donor.indices == null || donor.indices.Length % 3 != 0 || donor.vertexRenderer == null ||
                donor.vertexRenderer.Length != donor.positions.Length || donor.faceMaterials == null || donor.sourceTriangleIds == null ||
                donor.faceLocalTriangleIds == null || donor.structureOwners == null || (uint)owner >= (uint)donor.structureOwners.Length)
                throw new ArgumentException("Complete authenticated RemeshSource geometry/provenance required.");
            int count = donor.indices.Length / 3;
            if (donor.sourceTriangleCount <= 0 || material < 0 || donor.materials != null && ((uint)material >= (uint)donor.materials.Length || donor.materials[material] == null))
                throw new ArgumentException("Invalid original source triangle count or present material payload.");
            if (donor.structureNodes != null && (uint)donor.structureOwners[owner].NodeId >= (uint)donor.structureNodes.Length)
                throw new ArgumentException("Captured owner node is outside provided node provenance.");
            if (donor.faceMaterials.Length != count || donor.sourceTriangleIds.Length != count || donor.faceLocalTriangleIds.Length != count ||
                string.IsNullOrWhiteSpace(donor.structureOwners[owner].SourceMeshId) || string.IsNullOrWhiteSpace(donor.structureOwners[owner].GeometrySignature))
                throw new ArgumentException("Missing captured owner identity or face provenance.");
            var selectedLocalIds = new HashSet<int>();
            var originalIds = new List<int>(); var points = new List<F>(); var byOriginal = new Dictionary<int,int>();
            var indices = new int[selected.Length*3]; var sourceIds = new int[selected.Length]; var faceOwners = new int[selected.Length]; var materials = new int[selected.Length];
            for (int i = 0; i < selected.Length; ++i) {
                token.ThrowIfCancellationRequested(); int face = selected[i];
                if ((uint)face >= (uint)count || i > 0 && face <= selected[i-1]) throw new ArgumentException("Face ordinals must be distinct and in original capture order.");
                if ((uint)donor.sourceTriangleIds[face] >= (uint)donor.sourceTriangleCount || donor.faceLocalTriangleIds[face] < 0 || !selectedLocalIds.Add(donor.faceLocalTriangleIds[face]))
                    throw new ArgumentException("Selected source IDs must address original triangle stream; local IDs must be nonnegative and unique within owner.");
                sourceIds[i] = donor.sourceTriangleIds[face]; materials[i] = donor.faceMaterials[face]; faceOwners[i] = owner;
                for (int k = 0; k < 3; ++k) {
                    int original = donor.indices[face*3+k];
                    if ((uint)original >= (uint)donor.positions.Length || donor.vertexRenderer[original] != owner)
                        throw new ArgumentException("Foreign owner or unsupported captured triangle index.");
                    if (!byOriginal.TryGetValue(original,out int compact)) {
                        if (points.Count >= 4096) throw new ArgumentException("Bounded domain exceeds original-vertex limit.");
                        compact = points.Count; byOriginal.Add(original,compact); originalIds.Add(original); var p = donor.positions[original]; points.Add(new F(p.x,p.y,p.z));
                    }
                    indices[i*3+k] = compact;
                }
            }
            // This is the ONLY place geometry indices are canonicalized. The donor is untouched.
            var request = new C.Request(points.ToArray(),indices,originalIds.ToArray(),sourceIds,faceOwners,materials,
                owner,material,explicitlyBoundedSingleSheetDomain,policy);
            var geometry = C.Capture(request,maximumWork,token);
            return new Result(authority,source,donor,request,geometry,selected,owner,material);
        }
    }
}
