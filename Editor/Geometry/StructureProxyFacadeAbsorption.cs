using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using Q = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
using Rejected = SashaRX.UnityMeshLab.StructureProxyExactGeometry.ProofRejectedException;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Detached hierarchy-level facade absorption, never a production stage. The admitted
    /// opaque wall is an immutable policy reference: no triangle or vertex is created or moved.
    /// Complete source AND emitted detail projections must lie in that wall, and exact fiber-height
    /// bounds cover their full surfaces. Removed details are considered jointly before retained-contact
    /// diagnostics. A reverse raw-source certificate is NOT inferred from the existing window-fill policy.
    /// Caller precondition: source and current are the trusted immutable complete pipeline capture
    /// from the same build. Consistency checks do not authenticate caller-forged provenance.
    /// A passed result is an auditable proposal, not publication, bake, or global watertight approval.</summary>
    internal static class StructureProxyFacadeAbsorption
    {
        internal const int Revision = 1;
        [Serializable]
        internal sealed class Options
        {
            public bool Enabled, DiagnosticOnly;
            public float MaximumRecessDepth = .055f;
            public float MaximumOutwardDepth = .055f;
            // Geometric owner thickness is separate from distance behind its backing wall.
            public float MaximumOwnerThickness = .08f;
        }
        internal sealed class Candidate
        {
            internal Vector3[] Positions;
            internal int[] Indices;
            internal string[] TrianglePatchIds, PatchIds;
            internal int[][] PatchSourceTriangleIds, PatchOwnerIds, PatchMaterialIds;
        }
        [Serializable]
        internal sealed class Decision
        {
            public string DetailPatchId, BackingPatchId, Reason;
            public int[] SourceTriangleIds, OwnerIds, MaterialIds, WholeOwnerSourceTriangleIds;
            public int RemovedTriangles, CommonAncestorNode = -1, RepeatedOwnerCount;
            public double SourceRecessUpperBound, SourceOutwardUpperBound, CurrentRecessUpperBound, CurrentOutwardUpperBound;
            public bool ExactProjectedSourceCoverage, ExactProjectedCurrentCoverage, Selected;
            public double WholeOwnerThicknessUpperBound;
            public bool ExternalDetailContactsPreserved;
            public string ExternalDetailContactDiagnostic;
        }
        [Serializable]
        internal sealed class Report
        {
            public int BeforeTriangles, AfterTriangles, RemovedTriangles;
            public long Work;
            public bool Completed, DiagnosticOnly, RawSourceReverseRecertified;
            public string Conflict;
            public double WallDisplacement, OriginalToCandidateUpperBound, CandidateToOriginalUpperBound;
            public string CertificateScope = "Complete captured source-owner and removed-current surfaces to unchanged opaque wall policy reference; retained output is an exact subset. No new raw-source reverse, material bake, visibility, or global watertight certificate.";
            public Decision[] Decisions = Array.Empty<Decision>();
        }
        sealed class Work
        {
            internal readonly int Limit;
            internal readonly CancellationToken Token;
            internal int Used;
            internal Work(int limit, CancellationToken token) { Limit = limit; Token = token; }
            internal int Remaining => Limit - Used;
            internal void Take(int count = 1)
            {
                Token.ThrowIfCancellationRequested();
                Require(count >= 0 && count <= Remaining,"Shared facade-absorption work budget exhausted.");
                Used += count;
            }
            internal void Charge(int count) { Take(count); }
        }
        sealed class Mesh
        {
            internal Vector3[] Positions;
            internal int[] Indices;
        }
        sealed class Patch
        {
            internal int Index, RepeatedOwnerCount;
            internal string Id;
            internal Vector3 Normal;
            internal bool Wall, Protected, CrossClaimed;
            internal int[] Sources, Owners, Materials, Ancestors;
            internal Mesh Current, Source;
            internal Mesh[] WholeOwners;
            internal int[] WholeOwnerSources;
        }

        internal static bool TryBuild(StructureProxyInput input, StructureProxyResult current,
            StructureProxySettings policy, Options options, CancellationToken token,
            out Candidate candidate, out Report report)
        {
            token.ThrowIfCancellationRequested(); candidate = null; report = new Report();
            var decisions = new List<Decision>(); Work work = null;
            try {
                Require(options != null && options.Enabled,"Facade absorption is disabled.");
                report.DiagnosticOnly = options.DiagnosticOnly;
                Require(Finite(options.MaximumRecessDepth) && options.MaximumRecessDepth >= 0 &&
                    Finite(options.MaximumOutwardDepth) && options.MaximumOutwardDepth >= 0 &&
                    Finite(options.MaximumOwnerThickness) && options.MaximumOwnerThickness >= 0,"Invalid depth limit.");
                Require(options.DiagnosticOnly || (options.MaximumRecessDepth <= .055f && options.MaximumOutwardDepth <= .055f),
                    "A depth above .055 requires an explicitly diagnostic proposal; it is not a production tolerance.");
                Require(policy != null && policy.MaxPlaneComparisons > 0,"Missing positive shared work budget.");
                Require(policy.Persistent != null && policy.Persistent.FlattenFacadeOpenings,
                    "Opaque-facade window baking policy is disabled.");
                work = new Work(policy.MaxPlaneComparisons,token); work.Take();
                var patches = Read(input,current,policy,work);
                report.BeforeTriangles = report.AfterTriangles = current.Indices.Length / 3;
                var walls = patches.Where(p => p.Wall).OrderBy(p => p.Id,StringComparer.Ordinal).ToArray();
                var selected = new Dictionary<int,Decision>();
                var backing = new Dictionary<int,int>();
                foreach (var detail in patches.Where(p => !p.Wall && p.Current.Indices.Length > 0)) {
                    work.Take();
                    if (detail.Protected) { decisions.Add(RejectedDecision(detail,"Removed current detail or complete source owner intersects a protected/excluded region.")); continue; }
                    if (detail.CrossClaimed) { decisions.Add(RejectedDecision(detail,"Source provenance is shared by another current patch; complete absorption scope is ambiguous.")); continue; }
                    if (detail.RepeatedOwnerCount < 2) { decisions.Add(RejectedDecision(detail,"Every removed owner requires repeated nonempty geometry identity on at least two captured owners.")); continue; }
                    foreach (var wall in walls) {
                        work.Take();
                        int ancestor = CommonAncestor(detail,wall,work);
                        if (ancestor < 0) continue;
                        // Coordinate-fiber AABB containment is necessary, never the footprint proof.
                        int axis = Dominant(wall.Normal);
                        if (!ProjectedBoundsContain(wall.Current,detail.Current,axis,work) ||
                            !ProjectedBoundsContain(wall.Current,detail.Source,axis,work)) continue;
                        var decision = RejectedDecision(detail,null); decision.BackingPatchId = wall.Id;
                        decision.CommonAncestorNode = ancestor;
                        decision.RepeatedOwnerCount = detail.RepeatedOwnerCount;
                        decisions.Add(decision);
                        decision.WholeOwnerThicknessUpperBound = OwnerThickness(detail,wall.Normal,work);
                        if (decision.WholeOwnerThicknessUpperBound > options.MaximumOwnerThickness) {
                            decision.Reason = "Complete source owner is too thick to classify as shallow facade detail; preserve structural primitive."; continue;
                        }
                        var completeOwner = Combine(detail.WholeOwners,work);
                        HeightBounds(completeOwner,wall.Current,wall.Normal,options,work,
                            out double sr,out double so,out bool sourceDepth);
                        HeightBounds(detail.Current,wall.Current,wall.Normal,options,work,
                            out double cr,out double co,out bool currentDepth);
                        decision.SourceRecessUpperBound = sr; decision.SourceOutwardUpperBound = so;
                        decision.CurrentRecessUpperBound = cr; decision.CurrentOutwardUpperBound = co;
                        if (!sourceDepth || !currentDepth) { decision.Reason = "Complete source/current backing depth exceeds the explicit recess or outward limit."; continue; }
                        var charts = new[] { Projection(axis) };
                        if (!Coverage(wall.Current,completeOwner,charts,work,out string sourceReason)) {
                            decision.Reason = "Complete source-owner projection is not backed by the opaque wall: " + sourceReason; continue;
                        }
                        decision.ExactProjectedSourceCoverage = true;
                        if (!Coverage(wall.Current,detail.Current,charts,work,out string currentReason)) {
                            decision.Reason = "Current detail projection is not backed by the opaque wall: " + currentReason; continue;
                        }
                        decision.ExactProjectedCurrentCoverage = true;
                        decision.Selected = true; decision.Reason = "Joint detail absorption proposed; absorbed-detail contact diagnostic pending.";
                        selected.Add(detail.Index,decision); backing.Add(detail.Index,wall.Index); break;
                    }
                }
                // Absorbed-detail contacts are intentionally allowed to disappear under the window-bake
                // policy. Audit them, but never reintroduce the singleton near-contact freeze. All mutual
                // contacts of retained walls/columns/scaffolds are unchanged by exact subset construction.
                foreach (int detailIndex in selected.Keys.OrderBy(i => i)) {
                    work.Take(); int wallIndex = backing[detailIndex];
                    var retained = Combine(patches.Where(p => p.Index != wallIndex && !selected.ContainsKey(p.Index)).Select(p => p.Current),work);
                    var decision = selected[detailIndex];
                    if (retained.Indices.Length == 0) {
                        decision.ExternalDetailContactsPreserved = true;
                        decision.ExternalDetailContactDiagnostic = "No retained non-backing domain."; continue;
                    }
                    var detail = patches[detailIndex]; var wall = patches[wallIndex];
                    var contact = StructureProxyProfileIntersections.CertifyAbsorptionContacts(
                        detail.Current.Positions,detail.Current.Indices,retained.Positions,retained.Indices,
                        wall.Current.Positions,wall.Current.Indices,Math.Min(work.Remaining,100000),token);
                    work.Charge(contact.Work); token.ThrowIfCancellationRequested();
                    decision.ExternalDetailContactsPreserved = contact.Passed;
                    decision.ExternalDetailContactDiagnostic = contact.Passed ? "Existing removed-detail external contacts also lie on the retained wall." :
                        "Absorbed-detail contact diagnostic only, not a raw-equivalence claim: " + contact.Reason;
                }
                if (selected.Count == 0) {
                    report.Completed = true; report.Conflict = "No complete detail group passed coverage, explicit depth, protection, hierarchy and source-owner gates."; return false;
                }
                var indices = new List<int>(); var triangleIds = new List<string>();
                var patchIndex = patches.ToDictionary(p => p.Id,p => p.Index,StringComparer.Ordinal);
                for (int face = 0; face < current.TrianglePatchIds.Length; ++face) {
                    work.Take(); string id = current.TrianglePatchIds[face]; if (selected.ContainsKey(patchIndex[id])) continue;
                    indices.Add(current.Indices[face*3]); indices.Add(current.Indices[face*3+1]); indices.Add(current.Indices[face*3+2]); triangleIds.Add(id);
                }
                var retainedPatches = patches.Where(p => !selected.ContainsKey(p.Index)).ToArray();
                var sourceLists = new List<int[]>(); var ownerLists = new List<int[]>(); var materialLists = new List<int[]>();
                foreach (var patch in retainedPatches) {
                    work.Take(); var group = new List<Patch> { patch };
                    foreach (var pair in backing) { work.Take(); if (pair.Value == patch.Index) group.Add(patches[pair.Key]); }
                    sourceLists.Add(group.SelectMany(p => p.Sources).Distinct().OrderBy(i => i).ToArray());
                    ownerLists.Add(group.SelectMany(p => p.Owners).Distinct().OrderBy(i => i).ToArray());
                    materialLists.Add(group.SelectMany(p => p.Materials).Distinct().OrderBy(i => i).ToArray());
                }
                work.Take(current.Positions.Length);
                var proposal = new Candidate { Positions = (Vector3[])current.Positions.Clone(),Indices = indices.ToArray(),
                    TrianglePatchIds = triangleIds.ToArray(),PatchIds = retainedPatches.Select(p => p.Id).ToArray(),
                    PatchSourceTriangleIds = sourceLists.ToArray(),PatchOwnerIds = ownerLists.ToArray(),PatchMaterialIds = materialLists.ToArray() };
                foreach (var decision in selected.Values) {
                    work.Take(); decision.Reason = options.DiagnosticOnly ? "Selected in diagnostic-only joint facade proposal." : "Selected in detached joint facade proposal; production and bake acceptance are separate.";
                    report.OriginalToCandidateUpperBound = Math.Max(report.OriginalToCandidateUpperBound,
                        Math.Max(decision.CurrentRecessUpperBound,decision.CurrentOutwardUpperBound));
                }
                token.ThrowIfCancellationRequested();
                report.AfterTriangles = proposal.Indices.Length/3; report.RemovedTriangles = report.BeforeTriangles-report.AfterTriangles;
                Require(report.RemovedTriangles > 0,"No strict joint-group triangle saving.");
                report.Completed = true; report.Conflict = string.Empty; candidate = proposal; return true;
            }
            catch (Rejected ex) { token.ThrowIfCancellationRequested(); report.Conflict = ex.Message; return false; }
            catch (InvalidOperationException ex) when (ex.InnerException is Rejected || ex.InnerException is OperationCanceledException) {
                token.ThrowIfCancellationRequested(); report.Conflict = ex.InnerException.Message; return false;
            }
            finally {
                report.Work = work?.Used ?? 0; report.Decisions = decisions.ToArray();
                if (!report.Completed) foreach (var decision in decisions) if (decision.Selected) {
                    decision.Selected = false; decision.Reason = "Atomic analysis aborted: " + report.Conflict;
                }
            }
        }

        static Patch[] Read(StructureProxyInput input,StructureProxyResult current,StructureProxySettings policy,Work work)
        {
            Require(input != null && input.Positions != null && input.Indices != null && input.Indices.Length%3 == 0,
                "Missing detached source mesh.");
            int count = input.Indices.Length/3;
            Require(input.SourceTriangleIds != null && input.SourceTriangleIds.Length == count && input.FaceOwners != null && input.FaceOwners.Length == count &&
                (input.FaceMaterials == null || input.FaceMaterials.Length == count),"Missing complete source provenance.");
            Require(input.Owners != null && input.Nodes != null && input.Nodes.Length > 0,"Missing detached owner hierarchy.");
            Require(current != null && current.Positions != null && current.Indices != null && current.Indices.Length%3 == 0 &&
                current.TrianglePatchIds != null && current.TrianglePatchIds.Length == current.Indices.Length/3 && current.Patches != null,
                "Invalid current complete result.");
            var evidence = current.PersistentEvidence;
            Require(evidence != null && evidence.PatchSourceTriangleIds != null && evidence.PatchSourceTriangleIds.Length == current.Patches.Length &&
                evidence.PatchOwnerIds != null && evidence.PatchOwnerIds.Length == current.Patches.Length,"Missing aligned complete patch provenance.");
            var sourceMap = new Dictionary<int,int>(); var ownerFaces = new Dictionary<int,List<int>>();
            var ownerMeshes = new Dictionary<int,Mesh>(); var ownerSourceIds = new Dictionary<int,int[]>();
            for (int i = 0; i < count; ++i) {
                work.Take(); Require(input.SourceTriangleIds[i] >= 0 && !sourceMap.ContainsKey(input.SourceTriangleIds[i]),"Invalid or duplicate stable source ID.");
                sourceMap.Add(input.SourceTriangleIds[i],i);
                int owner = input.FaceOwners[i]; Require(owner >= 0 && owner < input.Owners.Length,"Invalid captured source owner.");
                if (!ownerFaces.TryGetValue(owner,out var list)) { list = new List<int>(); ownerFaces.Add(owner,list); }
                list.Add(i);
            }
            var identityCounts = new Dictionary<(string signature,string mesh),int>();
            foreach (int owner in ownerFaces.Keys) {
                work.Take(); var item = input.Owners[owner]; if (string.IsNullOrEmpty(item.GeometrySignature)) continue;
                var key = (item.GeometrySignature,item.SourceMeshId ?? string.Empty); identityCounts.TryGetValue(key,out int matches); identityCounts[key] = matches+1;
            }
            ValidateRegions(policy.Regions,work);
            var result = new Patch[current.Patches.Length]; var byId = new Dictionary<string,int>(StringComparer.Ordinal);
            var faces = new List<int>[result.Length];
            for (int i = 0; i < result.Length; ++i) {
                work.Take(); var report = current.Patches[i];
                Require(report != null && !string.IsNullOrEmpty(report.Id) && !byId.ContainsKey(report.Id),"Missing or duplicate current patch identity.");
                byId.Add(report.Id,i); faces[i] = new List<int>();
            }
            for (int i = 0; i < current.TrianglePatchIds.Length; ++i) {
                work.Take(); Require(current.TrianglePatchIds[i] != null && byId.TryGetValue(current.TrianglePatchIds[i],out _),"Unknown emitted patch identity.");
                faces[byId[current.TrianglePatchIds[i]]].Add(i);
            }
            for (int i = 0; i < result.Length; ++i) {
                work.Take(); var report = current.Patches[i]; var sources = evidence.PatchSourceTriangleIds[i]; var owners = evidence.PatchOwnerIds[i];
                Require(sources != null && owners != null && (faces[i].Count == 0 || (sources.Length > 0 && owners.Length > 0)),
                    "Missing complete patch geometry or provenance.");
                Require(report.SourceTriangles == sources.Length,"Patch source count disagrees with complete provenance.");
                Require(report.OutputTriangles == faces[i].Count,"Patch triangle count disagrees with current complete result.");
                var inputFaces = new List<int>(); var sourceSet = new HashSet<int>(); var ownerSet = new HashSet<int>(); var materials = new HashSet<int>();
                foreach (int id in sources) {
                    work.Take(); Require(sourceSet.Add(id) && sourceMap.TryGetValue(id,out _),"Invalid, missing or duplicate patch source ID.");
                    int face = sourceMap[id]; inputFaces.Add(face); int owner = input.FaceOwners[face];
                    Require(owner >= 0 && owner < input.Owners.Length,"Invalid source owner."); ownerSet.Add(owner);
                    materials.Add(input.FaceMaterials == null ? -1 : input.FaceMaterials[face]);
                }
                Require(owners.Length == ownerSet.Count && new HashSet<int>(owners).SetEquals(ownerSet),"Patch owner attribution differs from complete source ownership.");
                var ancestry = new HashSet<int>();
                foreach (int owner in owners) {
                    int node = input.Owners[owner].NodeId; var visited = new HashSet<int>();
                    while (node >= 0) {
                        work.Take(); Require(node < input.Nodes.Length && visited.Add(node),"Invalid or cyclic owner hierarchy.");
                        ancestry.Add(node); node = input.Nodes[node].ParentId;
                    }
                }
                var fullOwnerClaims = new HashSet<int>(); int repeated = int.MaxValue;
                foreach (int owner in owners) {
                    work.Take();
                    if (!ownerSourceIds.TryGetValue(owner,out var sourceIds)) {
                        var values = new List<int>();
                        foreach (int face in ownerFaces[owner]) { work.Take(); values.Add(input.SourceTriangleIds[face]); }
                        values.Sort((a,b) => { work.Take(); return a.CompareTo(b); });
                        sourceIds = values.ToArray(); ownerSourceIds.Add(owner,sourceIds);
                    }
                    foreach (int id in sourceIds) { work.Take(); fullOwnerClaims.Add(id); }
                    var item = input.Owners[owner]; int matches = 0;
                    if (!string.IsNullOrEmpty(item.GeometrySignature)) identityCounts.TryGetValue((item.GeometrySignature,item.SourceMeshId ?? string.Empty),out matches);
                    repeated = Math.Min(repeated,matches);
                }
                var sortedOwnerClaims = new List<int>(fullOwnerClaims); sortedOwnerClaims.Sort((a,b) => { work.Take(); return a.CompareTo(b); });
                var wholeOwners = new List<Mesh>();
                bool isWall = report.GeometryKind != null && report.GeometryKind.StartsWith("OpaquePersistentFacade",StringComparison.Ordinal);
                if (!isWall && faces[i].Count > 0) foreach (int owner in owners) {
                    work.Take(); if (!ownerMeshes.TryGetValue(owner,out var mesh)) {
                        mesh = Extract(input.Positions,input.Indices,ownerFaces[owner],work,false); ownerMeshes.Add(owner,mesh);
                    }
                    wholeOwners.Add(mesh);
                }
                var patch = new Patch { Index = i, Id = report.Id, Normal = report.Normal, WholeOwners = wholeOwners.ToArray(),
                    WholeOwnerSources = sortedOwnerClaims.ToArray(), RepeatedOwnerCount = repeated == int.MaxValue ? 0 : repeated,
                    Wall = faces[i].Count > 0 && isWall,
                    Sources = sources.OrderBy(x=>x).ToArray(), Owners = owners.OrderBy(x=>x).ToArray(), Materials = materials.OrderBy(x=>x).ToArray(),
                    Ancestors = ancestry.OrderBy(x=>x).ToArray(),
                    Current = Extract(current.Positions,current.Indices,faces[i],work,true,true),Source = Extract(input.Positions,input.Indices,inputFaces,work,true,faces[i].Count == 0) };
                if (patch.Wall) Require(Finite(patch.Normal) && patch.Normal.sqrMagnitude > 0,"Invalid opaque-wall normal.");
                patch.Protected = IntersectsProtection(patch.Current,policy.Regions,work) || IntersectsProtection(patch.Source,policy.Regions,work) ||
                    patch.WholeOwners.Any(mesh => IntersectsProtection(mesh,policy.Regions,work));
                result[i] = patch;
            }
            var claims = new Dictionary<int,Patch>();
            foreach (var patch in result) foreach (int id in patch.Sources) {
                work.Take(); if (claims.TryGetValue(id,out var prior)) { patch.CrossClaimed = true; prior.CrossClaimed = true; } else claims.Add(id,patch);
            }
            return result;
        }
        static Mesh Extract(Vector3[] positions,int[] indices,IEnumerable<int> faces,Work work,bool limited = true,bool allowEmpty = false)
        {
            var points = new List<Vector3>(); var result = new List<int>(); var map = new Dictionary<int,int>();
            foreach (int face in faces) for (int j = 0; j < 3; ++j) {
                work.Take(); int old = indices[face*3+j]; Require(old >= 0 && old < positions.Length && Finite(positions[old]),"Invalid mesh vertex.");
                if (!map.TryGetValue(old,out int id)) { id = points.Count; map.Add(old,id); points.Add(positions[old]); }
                result.Add(id);
            }
            Require((allowEmpty || result.Count > 0) && (!limited || result.Count/3 <= 10000),"Unsupported empty or oversized complete domain.");
            return new Mesh { Positions = points.ToArray(),Indices = result.ToArray() };
        }
        static Mesh Combine(IEnumerable<Mesh> meshes,Work work)
        {
            var positions = new List<Vector3>(); var indices = new List<int>();
            foreach (var mesh in meshes) {
                work.Take(mesh.Positions.Length+mesh.Indices.Length); int offset = positions.Count; positions.AddRange(mesh.Positions);
                foreach (int i in mesh.Indices) indices.Add(offset+i);
            }
            return new Mesh { Positions = positions.ToArray(),Indices = indices.ToArray() };
        }
        static Decision RejectedDecision(Patch detail,string reason) => new Decision { DetailPatchId = detail.Id,
            SourceTriangleIds = (int[])detail.Sources.Clone(),OwnerIds = (int[])detail.Owners.Clone(),MaterialIds = (int[])detail.Materials.Clone(),
            WholeOwnerSourceTriangleIds = (int[])detail.WholeOwnerSources.Clone(), RepeatedOwnerCount = detail.RepeatedOwnerCount,
            RemovedTriangles = detail.Current.Indices.Length/3,Reason = reason };
        static int CommonAncestor(Patch detail,Patch wall,Work work)
        {
            foreach (int ancestor in detail.Ancestors) { work.Take(); if (Array.BinarySearch(wall.Ancestors,ancestor) >= 0) return ancestor; }
            return -1;
        }
        static int Dominant(Vector3 n) => Math.Abs(n.x) >= Math.Abs(n.y) && Math.Abs(n.x) >= Math.Abs(n.z) ? 0 : Math.Abs(n.y) >= Math.Abs(n.z) ? 1 : 2;
        static float Component(Vector3 p,int axis) => axis == 0 ? p.x : axis == 1 ? p.y : p.z;
        static StructureProxyApertureGuard.Chart Projection(int axis) => axis == 0 ? new StructureProxyApertureGuard.Chart(Vector3.up,Vector3.forward) :
            axis == 1 ? new StructureProxyApertureGuard.Chart(Vector3.right,Vector3.forward) : new StructureProxyApertureGuard.Chart(Vector3.right,Vector3.up);
        static bool ProjectedBoundsContain(Mesh wall,Mesh detail,int dropped,Work work)
        {
            for (int axis = 0; axis < 3; ++axis) if (axis != dropped) {
                float min = float.PositiveInfinity,max = float.NegativeInfinity;
                foreach (var p in wall.Positions) { work.Take(); min = Math.Min(min,Component(p,axis)); max = Math.Max(max,Component(p,axis)); }
                foreach (var p in detail.Positions) { work.Take(); float value = Component(p,axis); if (value < min || value > max) return false; }
            }
            return true;
        }
        static bool Coverage(Mesh wall,Mesh detail,StructureProxyApertureGuard.Chart[] charts,Work work,out string reason)
        {
            var proof = StructureProxyApertureGuard.Certify(wall.Positions,wall.Indices,detail.Positions,detail.Indices,charts,work.Remaining,work.Token);
            work.Charge(proof.Work); work.Token.ThrowIfCancellationRequested(); reason = proof.Reason;
            if (!proof.Passed && work.Remaining == 0) throw new Rejected("Shared facade-absorption work budget exhausted.");
            return proof.Passed;
        }
        static double OwnerThickness(Patch detail,Vector3 normal,Work work)
        {
            Q divisor = Q.FromFloat(Math.Abs(Component(normal,Dominant(normal)))); double maximum = 0;
            foreach (var owner in detail.WholeOwners) {
                Heights(owner,normal,work,out Q low,out Q high); maximum = Math.Max(maximum,Upward((high-low)/divisor,work));
            }
            return maximum;
        }
        static void HeightBounds(Mesh detail,Mesh wall,Vector3 normal,Options options,Work work,
            out double recess,out double outward,out bool passed)
        {
            Heights(detail,normal,work,out Q low,out Q high); Heights(wall,normal,work,out Q wallLow,out Q wallHigh);
            Q divisor = Q.FromFloat(Math.Abs(Component(normal,Dominant(normal))));
            Q r = (wallHigh-low)/divisor, o = (high-wallLow)/divisor;
            if (r < 0) r = 0; if (o < 0) o = 0;
            recess = Upward(r,work); outward = Upward(o,work);
            passed = r <= Q.FromFloat(options.MaximumRecessDepth) && o <= Q.FromFloat(options.MaximumOutwardDepth) &&
                recess <= options.MaximumRecessDepth && outward <= options.MaximumOutwardDepth;
        }
        static void Heights(Mesh mesh,Vector3 normal,Work work,out Q low,out Q high)
        {
            Q nx = Q.FromFloat(normal.x),ny = Q.FromFloat(normal.y),nz = Q.FromFloat(normal.z); low = high = 0;
            for (int i = 0; i < mesh.Positions.Length; ++i) {
                work.Take(); var p = mesh.Positions[i]; Q value = nx*Q.FromFloat(p.x)+ny*Q.FromFloat(p.y)+nz*Q.FromFloat(p.z);
                if (i == 0 || value < low) low = value; if (i == 0 || value > high) high = value;
            }
        }
        static double Upward(Q value,Work work)
        {
            double result = value.ToDouble(); Require(Finite(result) && result >= 0,"Unrepresentable fiber-height bound.");
            for (int i = 0; i < 8; ++i) {
                work.Take(); if (Q.FromDouble(result) >= value) return result;
                result = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(result)+1);
            }
            throw new Rejected("Could not report an upward-rounded exact fiber-height bound.");
        }
        static void ValidateRegions(StructureProxyRegion[] regions,Work work)
        {
            if (regions == null) return;
            foreach (var region in regions) {
                work.Take(); var size = region.Bounds.size;
                Require(Finite(region.Bounds.center) && Finite(size) && size.x >= 0 && size.y >= 0 && size.z >= 0,"Invalid protection region.");
            }
        }
        static bool IntersectsProtection(Mesh mesh,StructureProxyRegion[] regions,Work work)
        {
            if (regions == null) return false;
            foreach (var region in regions) {
                work.Take(); if (!region.ProtectBoundary && !region.ProtectOpenings && !region.ExcludeGeometry) continue;
                var min = region.Bounds.min; var max = region.Bounds.max;
                for (int face = 0; face < mesh.Indices.Length; face += 3) {
                    work.Take(); bool overlap = true;
                    for (int axis = 0; axis < 3; ++axis) {
                        float a = Component(mesh.Positions[mesh.Indices[face]],axis),b = Component(mesh.Positions[mesh.Indices[face+1]],axis),c = Component(mesh.Positions[mesh.Indices[face+2]],axis);
                        if (Math.Max(a,Math.Max(b,c)) < Component(min,axis) || Math.Min(a,Math.Min(b,c)) > Component(max,axis)) { overlap = false; break; }
                    }
                    if (overlap) return true;
                }
            }
            return false;
        }
        static bool Finite(Vector3 p) => Finite(p.x) && Finite(p.y) && Finite(p.z);
        static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        static void Require(bool condition,string reason) { if (!condition) throw new Rejected(reason); }
    }
}
