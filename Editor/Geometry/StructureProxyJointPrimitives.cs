using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using Rejected = SashaRX.UnityMeshLab.StructureProxyExactGeometry.ProofRejectedException;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Detached coarse two-wing facade primitives. This is an explicit opaque-facade
    /// policy reconstruction, NOT raw source equivalence. The two wings share actual indexed
    /// corner vertices. Missing masonry is admitted only behind a complete existing opaque wall
    /// projection. Entire source owners intersecting protection are ineligible. Nothing calls this
    /// from production. Callers must supply the immutable source and complete matching current build.</summary>
    internal static class StructureProxyJointPrimitives
    {
        internal const int Revision = 1;
        [Serializable]
        internal sealed class Options
        {
            public bool Enabled, DiagnosticOnly;
            public float MaximumSurfaceError = .055f;
            public float MaximumBackingDepth = .055f;
        }
        internal sealed class Candidate
        {
            internal StructureProxyResult Result;
            internal Vector3[] Positions;
            internal int[] Indices;
            internal string[] TrianglePatchIds, PatchIds;
            internal int[][] PatchSourceTriangleIds, PatchOwnerIds, PatchMaterialIds;
        }
        [Serializable]
        internal sealed class Decision
        {
            public int OwnerId, RepeatedInstances, BeforeTriangles, AfterTriangles;
            public int[] SourceTriangleIds, BackingOwnerIds;
            public string TemplateIdentity, Reason;
            public bool Selected, SharedCorner, ProjectedCurrentCovered, ProjectedPolicySupport, ExternalContactsPreserved;
            public double MaximumCurrentPlaneDisplacement, MaximumBackingDepth;
        }
        [Serializable]
        internal sealed class Report
        {
            public bool Completed, DiagnosticOnly, BudgetExceeded, RawSourceEquivalent;
            public int BeforeTriangles, AfterTriangles, RemovedTriangles, TemplatesBuilt, TemplateReuses;
            public long Work;
            public string Conflict;
            public string CertificateScope = "Joint two-wing opaque-facade policy primitive with exact finite-chart support and exact two-way external contacts. Raw source gaps are not Hausdorff-certified; no material bake, near-gap, global watertightness or publication claim.";
            public Decision[] Decisions = Array.Empty<Decision>();
        }
        sealed class Work
        {
            internal readonly int Limit;
            internal readonly CancellationToken Token;
            internal int Used;
            internal Work(int limit,CancellationToken token) { Limit=limit;Token=token; }
            internal int Remaining => Limit-Used;
            internal void Take(int count=1) { Token.ThrowIfCancellationRequested(); Require(count>=0&&count<=Remaining,"Joint primitive shared work budget exhausted.");Used+=count; }
        }
        sealed class Mesh
        {
            internal Vector3[] P;
            internal int[] I;
        }
        sealed class Patch
        {
            internal string Id;
            internal int[] Sources,Owners,Triangles;
            internal bool Wall;
            internal StructureProxyPatchReport Original;
        }
        sealed class Owner
        {
            internal int Id,Up,A,B;
            internal Matrix4x4 Matrix,Inverse;
            internal List<int> Triangles=new List<int>();
            internal int[] Sources,SourceFaces;
            internal Mesh Current,Local,Replacement;
            internal Bounds Bounds;
            internal string Key;
            internal bool Ambiguous;
        }
        sealed class Data
        {
            internal StructureProxyInput Input;
            internal StructureProxyResult Current;
            internal Patch[] Patches;
            internal Owner[] Owners;
            internal Dictionary<int,int> SourceFaces;
            internal Dictionary<string,Patch> PatchById;
            internal int[] TriangleOwners;
        }

        internal static bool TryBuild(StructureProxyInput input,StructureProxyResult current,
            StructureProxySettings policy,Options options,CancellationToken token,out Candidate candidate,out Report report)
        {
            candidate=null;report=new Report();var decisions=new List<Decision>();Work work=null;
            try {
                token.ThrowIfCancellationRequested();
                Require(options!=null&&options.Enabled,"Joint structural primitives are disabled.");
                report.DiagnosticOnly=options.DiagnosticOnly;
                Require(Finite(options.MaximumSurfaceError)&&options.MaximumSurfaceError>=0&&Finite(options.MaximumBackingDepth)&&options.MaximumBackingDepth>=0,"Invalid joint primitive error or backing-depth limit.");
                Require(options.DiagnosticOnly||(options.MaximumSurfaceError<=.055f&&options.MaximumBackingDepth<=.055f),"Limits above .055 require an explicitly diagnostic proposal.");
                Require(policy!=null&&policy.MaxPlaneComparisons>0&&policy.Persistent!=null&&policy.Persistent.FlattenFacadeOpenings,"Opaque facade policy and positive shared work budget are required.");
                work=new Work(policy.MaxPlaneComparisons,token);
                var data=Read(input,current,work);
                report.BeforeTriangles=report.AfterTriangles=current.TriangleCount;
                var selected=new Dictionary<int,Owner>();
                var templates=new HashSet<string>(StringComparer.Ordinal);
                foreach(var owner in data.Owners.Where(o=>o.Triangles.Count>4).OrderBy(o=>o.Id)) {
                    work.Take();
                    int repeats=data.Owners.Count(o=>!string.IsNullOrEmpty(o.Key)&&o.Key==owner.Key);
                    var d=new Decision { OwnerId=owner.Id,BeforeTriangles=owner.Triangles.Count,AfterTriangles=owner.Triangles.Count,
                        SourceTriangleIds=owner.Sources,TemplateIdentity=owner.Key,RepeatedInstances=repeats };
                    decisions.Add(d);
                    try {
                        Require(!owner.Ambiguous,"Current attribution cannot be uniquely partitioned among complete source owners.");
                        Require(repeats>=2&&!string.IsNullOrEmpty(owner.Key),"Repeated source geometry identity is required.");
                        Require(!Protected(owner.Bounds,policy.Regions)&&!Protected(BoundsOf(owner.Current.P),policy.Regions),"Complete source owner or current geometry intersects protection.");
                        // Reuse only the source-derived frame; instance domains and backing proofs
                        // remain independent. No approximate match authorizes geometry reuse.
                        if(templates.Add(owner.Key))report.TemplatesBuilt++;else report.TemplateReuses++;
                        owner.Replacement=BuildWings(data,owner,policy,options,work,d);
                        Require(owner.Replacement.I.Length/3<owner.Triangles.Count,"No strict complete-owner triangle saving.");
                        selected.Add(owner.Id,owner);d.Selected=true;d.AfterTriangles=owner.Replacement.I.Length/3;
                        d.Reason="Joint source-family two-wing proposal; assembly contact proof pending.";
                    } catch(Rejected ex) { d.Reason=ex.Message; if(work.Remaining==0)throw; }
                }
                // All selected owners are assembled jointly. Failures are removed monotonically,
                // then rechecked against the actual retained mesh, never an optimistic partial set.
                bool changed=true;
                while(changed&&selected.Count>0) {
                    changed=false;
                    foreach(var pair in selected.OrderBy(p=>p.Key).ToArray()) {
                        work.Take(); var owner=pair.Value;
                        var external=Combine(data,selected,owner.Id,work);
                        var proof=StructureProxyProfileIntersections.CertifyJointStructuralContacts(owner.Current.P,owner.Current.I,
                            owner.Replacement.P,owner.Replacement.I,external.P,external.I,work.Remaining,token);
                        work.Take(proof.Work);token.ThrowIfCancellationRequested();
                        var d=decisions.Single(x=>x.OwnerId==owner.Id);
                        if(!proof.Passed) { selected.Remove(owner.Id);d.Selected=false;d.AfterTriangles=d.BeforeTriangles;
                            d.Reason="Joint external contact proof rejected: "+proof.Reason;changed=true; }
                        else d.ExternalContactsPreserved=true;
                    }
                }
                if(selected.Count==0) { report.Completed=true;report.Conflict="No complete repeated two-wing owner passed policy support and joint contact gates.";return false; }
                candidate=Assemble(data,selected,policy,work);
                report.AfterTriangles=candidate.Indices.Length/3;report.RemovedTriangles=report.BeforeTriangles-report.AfterTriangles;
                report.BudgetExceeded=report.AfterTriangles>policy.MaxTriangleCount;
                foreach(var d in decisions.Where(d=>d.Selected))d.Reason=options.DiagnosticOnly?"Selected diagnostic-only joint facade primitive.":"Selected detached joint facade primitive; publication remains separately gated.";
                report.Completed=true;report.Conflict=string.Empty;return true;
            } catch(Rejected ex) { token.ThrowIfCancellationRequested();candidate=null;report.Conflict=ex.Message;return false; }
            finally { report.Work=work?.Used??0;report.Decisions=decisions.ToArray();if(!report.Completed)foreach(var d in decisions){d.Selected=false;d.Reason="Atomic proposal aborted: "+report.Conflict;} }
        }

        static Data Read(StructureProxyInput input,StructureProxyResult current,Work work)
        {
            Require(input?.Positions!=null&&input.Indices!=null&&input.Indices.Length%3==0&&input.Owners!=null&&input.Nodes!=null,"Missing source geometry or hierarchy.");
            int count=input.Indices.Length/3;
            Require(input.SourceTriangleIds?.Length==count&&input.FaceOwners?.Length==count&&(input.FaceMaterials==null||input.FaceMaterials.Length==count),"Missing source provenance.");
            Require(current?.Positions!=null&&current.Indices!=null&&current.Indices.Length%3==0&&current.TrianglePatchIds?.Length==current.Indices.Length/3&&current.Patches!=null,"Missing current mesh or patch identities.");
            var evidence=current.PersistentEvidence;
            Require(evidence?.PatchSourceTriangleIds?.Length==current.Patches.Length&&evidence.PatchOwnerIds?.Length==current.Patches.Length,"Missing current source/owner claims.");
            var lookup=new Dictionary<int,int>();var ownerFaces=new List<int>[input.Owners.Length];
            for(int i=0;i<ownerFaces.Length;i++)ownerFaces[i]=new List<int>();
            for(int f=0;f<count;f++) { work.Take();int id=input.SourceTriangleIds[f],owner=input.FaceOwners[f];
                Require(id>=0&&!lookup.ContainsKey(id)&&owner>=0&&owner<ownerFaces.Length,"Invalid source ID or owner.");lookup.Add(id,f);ownerFaces[owner].Add(f); }
            var patches=new Dictionary<string,Patch>(StringComparer.Ordinal);
            for(int p=0;p<current.Patches.Length;p++) {
                work.Take();var record=current.Patches[p];Require(record!=null&&!string.IsNullOrEmpty(record.Id)&&evidence.PatchSourceTriangleIds[p]!=null&&evidence.PatchOwnerIds[p]!=null,"Missing patch claims.");
                foreach(int id in evidence.PatchSourceTriangleIds[p]) {work.Take();Require(lookup.ContainsKey(id),"Unknown current stable source ID.");}
                int[] claims=evidence.PatchSourceTriangleIds[p].Distinct().OrderBy(x=>x).ToArray();
                int[] owners=claims.Select(s=>input.FaceOwners[lookup[s]]).Distinct().OrderBy(x=>x).ToArray();
                Require(owners.SequenceEqual(evidence.PatchOwnerIds[p].Distinct().OrderBy(x=>x)),"Patch source and owner attribution disagree.");
                bool wall=record.GeometryKind!=null&&record.GeometryKind.StartsWith("OpaquePersistentFacade",StringComparison.Ordinal);
                if(patches.TryGetValue(record.Id,out var old)) { Require(old.Wall==wall,"Aliased patch policy disagrees.");old.Sources=old.Sources.Concat(claims).Distinct().OrderBy(x=>x).ToArray();old.Owners=old.Owners.Concat(owners).Distinct().OrderBy(x=>x).ToArray(); }
                else patches.Add(record.Id,new Patch{Id=record.Id,Sources=claims,Owners=owners,Wall=wall,Original=record});
            }
            var triangleLists=patches.ToDictionary(p=>p.Key,p=>new List<int>(),StringComparer.Ordinal);
            for(int f=0;f<current.TrianglePatchIds.Length;f++) { work.Take();Require(triangleLists.TryGetValue(current.TrianglePatchIds[f],out var list),"Unknown current triangle patch.");list.Add(f); }
            foreach(var p in patches.Values)p.Triangles=triangleLists[p.Id].ToArray();
            var ownersData=new Owner[input.Owners.Length];
            for(int o=0;o<ownersData.Length;o++) {
                work.Take();var captured=input.Owners[o];Require(captured.NodeId>=0&&captured.NodeId<input.Nodes.Length,"Invalid owner hierarchy node.");
                int node=captured.NodeId,steps=0;while(node>=0){work.Take();Require(node<input.Nodes.Length&&steps++<=input.Nodes.Length,"Invalid/cyclic source hierarchy.");node=input.Nodes[node].ParentId;}
                float determinant=captured.LocalToCapture.determinant;
                var source=Extract(input.Positions,input.Indices,ownerFaces[o],work);
                var owner=new Owner{Id=o,Matrix=captured.LocalToCapture,Inverse=captured.LocalToCapture.inverse,SourceFaces=ownerFaces[o].ToArray(),Bounds=BoundsOf(source.P)};
                owner.Key=string.IsNullOrEmpty(captured.GeometrySignature)||string.IsNullOrEmpty(captured.SourceMeshId)?null:captured.SourceMeshId+"|"+captured.GeometrySignature;
                owner.Ambiguous=!Finite(determinant)||Math.Abs(determinant)<1e-10f;
                var up=owner.Inverse.MultiplyVector(input.Up).normalized;owner.Up=Dominant(up);owner.A=(owner.Up+1)%3;owner.B=(owner.Up+2)%3;
                owner.Ambiguous|=Math.Abs(up[owner.Up])<.9999f;
                ownersData[o]=owner;
            }
            var assigned=Enumerable.Repeat(-1,current.TriangleCount).ToArray();
            foreach(var p in patches.Values)foreach(int f in p.Triangles) {
                work.Take();if(p.Wall)continue;
                var tri=Points(current.Positions,current.Indices,f);int matched=-1;
                foreach(int o in p.Owners) {
                    work.Take();var b=ownersData[o].Bounds;b.Expand(.0001f);
                    if(tri.All(v=>b.Contains(v))) {if(matched>=0){matched=-2;break;}matched=o;}
                }
                if(p.Owners.Length==1)matched=p.Owners[0];
                if(matched<0)foreach(int o in p.Owners)ownersData[o].Ambiguous=true;
                else {assigned[f]=matched;ownersData[matched].Triangles.Add(f);}
            }
            foreach(var owner in ownersData) {
                work.Take();owner.Sources=patches.Values.Where(p=>!p.Wall&&p.Owners.Contains(owner.Id)).SelectMany(p=>p.Sources).Where(id=>input.FaceOwners[lookup[id]]==owner.Id).Distinct().OrderBy(x=>x).ToArray();
                owner.Current=Extract(current.Positions,current.Indices,owner.Triangles,work);
                owner.Local=new Mesh{P=owner.Current.P.Select(p=>owner.Inverse.MultiplyPoint3x4(p)).ToArray(),I=(int[])owner.Current.I.Clone()};
                if(patches.Values.Any(p=>p.Wall&&p.Owners.Contains(owner.Id)))owner.Ambiguous=true;
            }
            return new Data{Input=input,Current=current,Patches=patches.Values.ToArray(),Owners=ownersData,SourceFaces=lookup,PatchById=patches,TriangleOwners=assigned};
        }

        static Mesh BuildWings(Data data,Owner owner,StructureProxySettings policy,Options options,Work work,Decision decision)
        {
            int[] axes={owner.A,owner.B};var groups=new[]{new List<int>(),new List<int>()};var signs=new int[2];
            for(int f=0;f<owner.Local.I.Length/3;f++) {
                work.Take();var p=Points(owner.Local.P,owner.Local.I,f);var n=Vector3.Cross(p[1]-p[0],p[2]-p[0]).normalized;int axis=Dominant(n);
                Require(n.sqrMagnitude>.9f&&axis!=owner.Up&&Math.Abs(n[axis])>.9999f,"Owner is not exclusively two orthogonal facade wings; caps/slabs/columns remain unchanged.");
                int wing=axis==axes[0]?0:1;int sign=n[axis]>0?1:-1;Require(signs[wing]==0||signs[wing]==sign,"Opposed wing surfaces are not a two-wing facade primitive.");signs[wing]=sign;groups[wing].Add(f);
            }
            Require(groups.All(g=>g.Count>0),"Both orthogonal wings are required.");
            var meshes=groups.Select(g=>Extract(owner.Local.P,owner.Local.I,g,work)).ToArray();
            var bounds=meshes.Select(m=>BoundsOf(m.P)).ToArray();
            float low=Math.Min(bounds[0].min[owner.Up],bounds[1].min[owner.Up]);
            float high=Math.Max(bounds[0].max[owner.Up],bounds[1].max[owner.Up]);
            var extent=BoundsOf(owner.Local.P).size;
            Require(high-low>=2*Math.Max(extent[owner.A],extent[owner.B]),"Two-wing candidate is not an elongated facade support.");
            // Select the outward envelope, not a fitted average that shrinks the visible corner.
            var corner=Vector3.zero;
            for(int w=0;w<2;w++)corner[axes[w]]=signs[w]>0?bounds[w].max[axes[w]]:bounds[w].min[axes[w]];
            var positions=new List<Vector3>();var indices=new List<int>();var vertexIds=new Dictionary<Vector3,int>();
            var backingOwners=new HashSet<int>();
            for(int w=0;w<2;w++) {
                work.Take();int axis=axes[w],along=axes[1-w];
                float near=corner[along],minimum=bounds[w].min[along],maximum=bounds[w].max[along];
                float far=Math.Abs(near-minimum)>Math.Abs(near-maximum)?minimum:maximum;
                float localScale=owner.Matrix.MultiplyVector(Unit(axis)).magnitude;
                Require(localScale>0&&Finite(localScale),"Invalid primitive transform scale.");
                double planeError=meshes[w].P.Max(p=>Math.Abs((double)p[axis]-corner[axis]))*localScale;
                decision.MaximumCurrentPlaneDisplacement=Math.Max(decision.MaximumCurrentPlaneDisplacement,planeError);
                Require(planeError<=options.MaximumSurfaceError,"Current complete wing displacement exceeds explicit surface limit.");
                Require(Math.Min(Math.Abs(near-minimum),Math.Abs(near-maximum))*owner.Matrix.MultiplyVector(Unit(along)).magnitude<=options.MaximumSurfaceError,"The two planes do not share an existing end corner within the explicit limit.");
                var a=corner;a[along]=far;a[owner.Up]=low;var b=a;b[along]=near;var c=b;c[owner.Up]=high;var d=a;d[owner.Up]=high;
                var local=new Mesh{P=new[]{a,b,c,d},I=new[]{0,1,2,0,2,3}};
                var n=Vector3.Cross(b-a,c-a);if(n[axis]*signs[w]<0)local.I=new[]{0,2,1,0,3,2};
                Require(Covers(local,meshes[w],axis,work,out string forward),"Original wing does not fit the shared primitive projection: "+forward);
                decision.ProjectedCurrentCovered=true;
                var supportPositions=new List<Vector3>(meshes[w].P);var supportIndices=new List<int>(meshes[w].I);
                foreach(var patch in data.Patches.Where(p=>p.Wall&&p.Triangles.Length>0)) {
                    work.Take();if(!CommonAncestor(data.Input,owner.Id,patch.Owners,work))continue;
                    foreach(int face in patch.Triangles) {
                        work.Take();var world=Points(data.Current.Positions,data.Current.Indices,face);
                        var p=world.Select(owner.Inverse.MultiplyPoint3x4).ToArray();var normal=Vector3.Cross(p[1]-p[0],p[2]-p[0]).normalized;
                        if(normal.sqrMagnitude<.9f||normal[axis]*signs[w]<.9999f)continue;
                        double depth=p.Max(v=>Math.Abs((double)v[axis]-corner[axis]))*localScale;
                        if(depth>options.MaximumBackingDepth)continue;
                        // Only the rear of the outward primitive can support intentionally filled gaps.
                        if(p.Any(v=>(v[axis]-corner[axis])*signs[w]>.00001f))continue;
                        int offset=supportPositions.Count;supportPositions.AddRange(p);supportIndices.AddRange(new[]{offset,offset+1,offset+2});
                        foreach(int o in patch.Owners)backingOwners.Add(o);
                        decision.MaximumBackingDepth=Math.Max(decision.MaximumBackingDepth,depth);
                    }
                }
                var support=new Mesh{P=supportPositions.ToArray(),I=supportIndices.ToArray()};
                Require(Covers(support,local,axis,work,out string reverse),"Filled wing area has no complete unchanged opaque-wall support: "+reverse);
                decision.ProjectedPolicySupport=true;
                foreach(int index in local.I) {
                    work.Take();var p=local.P[index];
                    if(!vertexIds.TryGetValue(p,out int id)){id=positions.Count;vertexIds.Add(p,id);positions.Add(p);}indices.Add(id);
                }
            }
            Require(positions.Count==6,"The two wings must use one common indexed corner edge.");
            decision.SharedCorner=true;decision.BackingOwnerIds=backingOwners.OrderBy(x=>x).ToArray();
            var result=new Mesh{P=positions.Select(owner.Matrix.MultiplyPoint3x4).ToArray(),I=indices.ToArray()};
            Require(!Protected(BoundsOf(result.P),policy.Regions),"Proposed common primitive intersects protected geometry.");
            return result;
        }

        static bool Covers(Mesh support,Mesh target,int axis,Work work,out string reason)
        {
            var proof=StructureProxyApertureGuard.Certify(support.P,support.I,target.P,target.I,
                new[]{new StructureProxyApertureGuard.Chart(Unit((axis+1)%3),Unit((axis+2)%3))},work.Remaining,work.Token);
            work.Take(proof.Work);work.Token.ThrowIfCancellationRequested();reason=proof.Reason;return proof.Passed;
        }
        static bool CommonAncestor(StructureProxyInput input,int owner,int[] others,Work work)
        {
            var chain=new HashSet<int>();int node=input.Owners[owner].NodeId;
            while(node>=0){work.Take();chain.Add(node);node=input.Nodes[node].ParentId;}
            foreach(int o in others){node=input.Owners[o].NodeId;while(node>=0){work.Take();if(chain.Contains(node))return true;node=input.Nodes[node].ParentId;}}
            return false;
        }
        static Mesh Combine(Data data,Dictionary<int,Owner> selected,int excluded,Work work)
        {
            var p=new List<Vector3>();var ix=new List<int>();
            for(int f=0;f<data.Current.TriangleCount;f++) {
                work.Take();int owner=data.TriangleOwners[f];if(owner==excluded||selected.ContainsKey(owner))continue;
                int offset=p.Count;p.AddRange(Points(data.Current.Positions,data.Current.Indices,f));ix.AddRange(new[]{offset,offset+1,offset+2});
            }
            foreach(var pair in selected.OrderBy(x=>x.Key))if(pair.Key!=excluded){work.Take();int offset=p.Count;p.AddRange(pair.Value.Replacement.P);ix.AddRange(pair.Value.Replacement.I.Select(i=>offset+i));}
            return new Mesh{P=p.ToArray(),I=ix.ToArray()};
        }
        static Candidate Assemble(Data data,Dictionary<int,Owner> selected,StructureProxySettings policy,Work work)
        {
            var p=new List<Vector3>();var ix=new List<int>();var ids=new List<string>();
            var reports=new List<StructureProxyPatchReport>();var sources=new List<int[]>();var owners=new List<int[]>();var materials=new List<int[]>();
            foreach(var patch in data.Patches) {
                var retained=patch.Triangles.Where(f=>!selected.ContainsKey(data.TriangleOwners[f])).ToArray();if(retained.Length==0)continue;
                var src=patch.Sources.Where(s=>!selected.ContainsKey(data.Input.FaceOwners[data.SourceFaces[s]])).ToArray();
                Require(src.Length>0,"Retained patch lost all attributable source claims.");
                foreach(int f in retained){work.Take();int offset=p.Count;p.AddRange(Points(data.Current.Positions,data.Current.Indices,f));ix.AddRange(new[]{offset,offset+1,offset+2});ids.Add(patch.Id);}
                reports.Add(new StructureProxyPatchReport{Id=patch.Id,Normal=patch.Original.Normal,GeometryKind=patch.Original.GeometryKind,SourceTriangles=src.Length,OutputTriangles=retained.Length});
                sources.Add(src);owners.Add(src.Select(s=>data.Input.FaceOwners[data.SourceFaces[s]]).Distinct().OrderBy(x=>x).ToArray());
                materials.Add(Materials(data.Input,data.SourceFaces,src));
            }
            foreach(var pair in selected.OrderBy(x=>x.Key)) {
                work.Take();var owner=pair.Value;string id="joint-two-wing-owner:"+owner.Id;Require(!data.PatchById.ContainsKey(id),"Generated patch identity collision.");
                int offset=p.Count;p.AddRange(owner.Replacement.P);ix.AddRange(owner.Replacement.I.Select(i=>offset+i));ids.AddRange(Enumerable.Repeat(id,owner.Replacement.I.Length/3));
                reports.Add(new StructureProxyPatchReport{Id=id,GeometryKind="JointTwoWingFacadePolicy",SourceTriangles=owner.Sources.Length,OutputTriangles=owner.Replacement.I.Length/3});
                sources.Add(owner.Sources);owners.Add(new[]{owner.Id});materials.Add(Materials(data.Input,data.SourceFaces,owner.Sources));
            }
            var result=new StructureProxyResult{Positions=p.ToArray(),Indices=ix.ToArray(),TrianglePatchIds=ids.ToArray(),Patches=reports.ToArray(),
                SourceTriangles=data.Current.SourceTriangles,OmittedTriangles=data.Current.OmittedTriangles,FilledHoles=data.Current.FilledHoles,
                BudgetExceeded=ix.Count/3>policy.MaxTriangleCount,PersistentEvidence=new StructureProxyPersistentReport{
                    PatchSourceTriangleIds=sources.ToArray(),PatchOwnerIds=owners.ToArray(),PatchReasons=reports.Select(r=>r.GeometryKind).ToArray()}};
            return new Candidate{Result=result,Positions=result.Positions,Indices=result.Indices,TrianglePatchIds=result.TrianglePatchIds,
                PatchIds=reports.Select(r=>r.Id).ToArray(),PatchSourceTriangleIds=sources.ToArray(),PatchOwnerIds=owners.ToArray(),PatchMaterialIds=materials.ToArray()};
        }
        static int[] Materials(StructureProxyInput input,Dictionary<int,int> lookup,int[] ids)=>input.FaceMaterials==null?Array.Empty<int>():ids.Select(id=>input.FaceMaterials[lookup[id]]).Distinct().OrderBy(x=>x).ToArray();
        static Mesh Extract(Vector3[] positions,int[] indices,IEnumerable<int> faces,Work work)
        {
            var p=new List<Vector3>();foreach(int f in faces){work.Take();p.AddRange(Points(positions,indices,f));}return new Mesh{P=p.ToArray(),I=Enumerable.Range(0,p.Count).ToArray()};
        }
        static Vector3[] Points(Vector3[] p,int[] ix,int face)
        {
            var result=new Vector3[3];for(int j=0;j<3;j++){int i=ix[face*3+j];Require(i>=0&&i<p.Length&&Finite(p[i]),"Invalid mesh point.");result[j]=p[i];}return result;
        }
        static Bounds BoundsOf(Vector3[] p){if(p.Length==0)return new Bounds();var b=new Bounds(p[0],Vector3.zero);foreach(var q in p)b.Encapsulate(q);return b;}
        static bool Protected(Bounds bounds,StructureProxyRegion[] regions)=>regions!=null&&regions.Any(r=>(r.ProtectBoundary||r.ProtectOpenings||r.ExcludeGeometry)&&bounds.Intersects(r.Bounds));
        static Vector3 Unit(int axis){var v=Vector3.zero;v[axis]=1;return v;}
        static int Dominant(Vector3 p)=>Math.Abs(p.x)>=Math.Abs(p.y)&&Math.Abs(p.x)>=Math.Abs(p.z)?0:Math.Abs(p.y)>=Math.Abs(p.z)?1:2;
        static bool Finite(float x)=>!float.IsNaN(x)&&!float.IsInfinity(x);
        static bool Finite(Vector3 p)=>Finite(p.x)&&Finite(p.y)&&Finite(p.z);
        static void Require(bool condition,string reason){if(!condition)throw new Rejected(reason);}
    }
}
