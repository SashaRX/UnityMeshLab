using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using UnityEngine;
using Budget = SashaRX.UnityMeshLab.StructureProxyExactGeometry.WorkBudget;
using Rejected = SashaRX.UnityMeshLab.StructureProxyExactGeometry.ProofRejectedException;

namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyPersistentBuilder
    {
        // Shared immutable parent attribution avoids copying a merged facade's complete source
        // list separately for every empty-band seed (quadratic diagnostic memory growth).
        internal sealed class FastPatchSnapshot
        {
            readonly StructureProxyPatchReport report;
            readonly int[] sources, owners;
            internal FastPatchSnapshot(StructureProxyBuilder.Patch patch,StructureProxyInput input,CancellationToken token)
            {
                report=Snapshot(patch.Report);var sourceSet=new HashSet<int>();var ownerSet=new HashSet<int>();
                foreach(var face in patch.Faces){token.ThrowIfCancellationRequested();sourceSet.Add(input.SourceTriangleIds[face.SourceIndex]);ownerSet.Add(input.FaceOwners[face.SourceIndex]);}
                sources=Sorted(sourceSet);owners=Sorted(ownerSet);
            }
            FastPatchSnapshot(FastPatchSnapshot original,StructureProxyPatchReport finalReport)
            { sources=original.sources;owners=original.owners;report=Snapshot(finalReport); }
            internal FastPatchSnapshot WithFinalReport(StructureProxyPatchReport finalReport)=>new FastPatchSnapshot(this,finalReport);
            internal StructureProxyPatchReport CopyReport()=>Snapshot(report);
            internal int[] CopySourceIds()=>(int[])sources.Clone();
            internal int[] CopyOwnerIds()=>(int[])owners.Clone();
            internal bool SameKind(string kind)=>kind==report.GeometryKind;
            internal bool SameAttribution(int[] sourceIds,int[] ownerIds,Budget budget)=>SameIds(sources,sourceIds,budget)&&SameIds(owners,ownerIds,budget);
        }

        /// <summary>Transient diagnostic seed, not a replacement or contact certificate.
        /// A patch may contain multiple empty-band domains, so identity includes the final
        /// reconstruction domain ordinal. Private snapshots never retain caller-owned arrays,
        /// faces, policies or reports; all mutable exports are fresh detached copies.</summary>
        internal sealed class FastDomainSeed
        {
            internal string Id { get; }
            internal string PatchId { get; }
            internal int DomainOrdinal { get; }
            internal int RecoveryPass { get; }
            internal bool FromExactDomain { get; }
            internal bool Bounded { get; }
            internal float ErrorBound { get; }
            internal float MeasuredSampleError { get; }
            internal float ProposedBoundaryErrorLimit { get; }
            internal int TriangleCount => indices.Length / 3;
            readonly StructureProxyBuilder.Patch source;
            readonly StructureProxySettings policy;
            readonly FastPatchSnapshot parentSnapshot;
            readonly Vector3[] positions;
            readonly int[] indices, domainSourceIds, faceOwners, faceMaterials, faceLocalIds;

            internal FastDomainSeed(int ordinal, int pass, bool exact,
                StructureProxyBuilder.Patch domain, FastPatchSnapshot parent, StructureProxyInput input,
                StructureProxySettings sourcePolicy, float proposedLimit, StructureProxyGridMesher.Output emitted,
                int firstPosition, int firstIndex, bool bounded, float error, float sampled, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                DomainOrdinal=ordinal;RecoveryPass=pass;FromExactDomain=exact;PatchId=domain.Report.Id;
                Id="fast-domain:"+ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture)+":"+PatchId;
                Bounded=bounded;ErrorBound=error;MeasuredSampleError=sampled;ProposedBoundaryErrorLimit=proposedLimit;
                source=ClonePatch(domain,token);policy=Snapshot(sourcePolicy);parentSnapshot=parent;
                positions=new Vector3[emitted.Positions.Count-firstPosition];indices=new int[emitted.Indices.Count-firstIndex];
                for(int i=0;i<positions.Length;i++){token.ThrowIfCancellationRequested();positions[i]=emitted.Positions[firstPosition+i];}
                for(int i=0;i<indices.Length;i++)
                {
                    token.ThrowIfCancellationRequested();int id=emitted.Indices[firstIndex+i]-firstPosition;
                    if(id<0||id>=positions.Length)throw new InvalidOperationException("Fast diagnostic emission is not a detached domain slice.");
                    indices[i]=id;
                }
                domainSourceIds=new int[domain.Faces.Count];faceOwners=new int[domain.Faces.Count];faceMaterials=new int[domain.Faces.Count];
                faceLocalIds=input.FaceLocalTriangleIds==null?Array.Empty<int>():new int[domain.Faces.Count];
                for(int i=0;i<domain.Faces.Count;i++)
                {
                    token.ThrowIfCancellationRequested();int id=domain.Faces[i].SourceIndex;
                    domainSourceIds[i]=input.SourceTriangleIds[id];faceOwners[i]=input.FaceOwners[id];faceMaterials[i]=input.FaceMaterials[id];
                    if(faceLocalIds.Length>0)faceLocalIds[i]=input.FaceLocalTriangleIds[id];
                }

            }
            FastDomainSeed(FastDomainSeed original,FastPatchSnapshot finalParent)
            {
                Id=original.Id;PatchId=original.PatchId;DomainOrdinal=original.DomainOrdinal;RecoveryPass=original.RecoveryPass;
                FromExactDomain=original.FromExactDomain;Bounded=original.Bounded;ErrorBound=original.ErrorBound;
                MeasuredSampleError=original.MeasuredSampleError;ProposedBoundaryErrorLimit=original.ProposedBoundaryErrorLimit;
                source=original.source;policy=original.policy;positions=original.positions;indices=original.indices;
                domainSourceIds=original.domainSourceIds;faceOwners=original.faceOwners;faceMaterials=original.faceMaterials;
                faceLocalIds=original.faceLocalIds;parentSnapshot=finalParent;
            }
            internal FastDomainSeed WithFinalParent(FastPatchSnapshot finalParent)=>new FastDomainSeed(this,finalParent);
            internal StructureProxyBuilder.Patch CopyDomain(CancellationToken token=default) => ClonePatch(source,token);
            internal StructureProxySettings CopyPolicy() => Snapshot(policy);
            internal StructureProxyGridMesher.Output CopyOutput()
            {
                var result=new StructureProxyGridMesher.Output();result.Positions.AddRange(positions);result.Indices.AddRange(indices);
                for(int i=0;i<indices.Length;i+=3)result.PatchIds.Add(PatchId);return result;
            }
            internal StructureProxyPatchReport CopyParentReport() => parentSnapshot.CopyReport();
            internal Vector3[] CopyPositions() => (Vector3[])positions.Clone();
            internal int[] CopyIndices() => (int[])indices.Clone();
            // The following per-face arrays align with CopyDomain().Faces, not sorted IDs.
            internal int[] CopyDomainSourceTriangleIds() => (int[])domainSourceIds.Clone();
            internal int[] CopyFaceOwners() => (int[])faceOwners.Clone();
            internal int[] CopyFaceMaterials() => (int[])faceMaterials.Clone();
            internal int[] CopyFaceLocalTriangleIds() => (int[])faceLocalIds.Clone();
            internal int[] CopyParentSourceTriangleIds() => parentSnapshot.CopySourceIds();
            internal int[] CopyParentOwnerIds() => parentSnapshot.CopyOwnerIds();

            /// <summary>Eligibility only: exact oriented geometry AND complete parent source/
            /// owner attribution must remain unchanged. Missing, modified or ambiguous matches
            /// reject. The caller must use an assembly derived from the same source capture;
            /// StructureProxyResult has no source-geometry/material fingerprint. This does not
            /// certify a proposed replacement's contacts, policy or safety.</summary>
            internal bool TryMatchUnchanged(StructureProxyResult assembly,int maximumWork,CancellationToken token,
                out int[] triangleOrdinals,out int work,out string reason)
            {
                token.ThrowIfCancellationRequested();triangleOrdinals=Array.Empty<int>();work=0;reason=null;
                if(maximumWork<=0){reason="Diagnostic matching work exhausted.";return false;}
                var budget=new Budget(maximumWork,token);
                try
                {
                    if(assembly==null||assembly.Positions==null||assembly.Indices==null||assembly.Indices.Length%3!=0||
                        assembly.TrianglePatchIds==null||assembly.TrianglePatchIds.Length!=assembly.Indices.Length/3||
                        assembly.Patches==null||assembly.PersistentEvidence==null)
                        throw new Rejected("Complete assembly geometry and attribution are required.");
                    var evidence=assembly.PersistentEvidence;
                    if(evidence.PatchSourceTriangleIds==null||evidence.PatchOwnerIds==null||
                        evidence.PatchSourceTriangleIds.Length!=assembly.Patches.Length||evidence.PatchOwnerIds.Length!=assembly.Patches.Length)
                        throw new Rejected("Assembly patch attribution is incomplete.");
                    int report=-1;
                    for(int i=0;i<assembly.Patches.Length;i++)
                    {
                        budget.Step();if(assembly.Patches[i]==null||assembly.Patches[i].Id!=PatchId)continue;
                        if(report>=0)throw new Rejected("Ambiguous assembly patch identity.");report=i;
                    }
                    if(report<0)throw new Rejected("Original patch identity was removed or replaced.");
                    if(!parentSnapshot.SameKind(assembly.Patches[report].GeometryKind))
                        throw new Rejected("Original patch role or reconstruction kind changed.");
                    if(!parentSnapshot.SameAttribution(evidence.PatchSourceTriangleIds[report],evidence.PatchOwnerIds[report],budget))
                        throw new Rejected("Complete parent source or owner attribution changed.");
                    var required=new Dictionary<OrientedTriangle,int>();
                    for(int i=0;i<indices.Length;i+=3)
                    {
                        budget.Step();var key=new OrientedTriangle(positions[indices[i]],positions[indices[i+1]],positions[indices[i+2]]);
                        if(required.ContainsKey(key))throw new Rejected("Seed has ambiguous duplicate triangles.");required.Add(key,i/3);
                    }
                    var found=new int[indices.Length/3];for(int i=0;i<found.Length;i++)found[i]=-1;
                    for(int i=0;i<assembly.Indices.Length;i+=3)
                    {
                        budget.Step();int a=assembly.Indices[i],b=assembly.Indices[i+1],c=assembly.Indices[i+2];
                        if(a<0||b<0||c<0||a>=assembly.Positions.Length||b>=assembly.Positions.Length||c>=assembly.Positions.Length)
                            throw new Rejected("Malformed assembly triangle.");
                        var key=new OrientedTriangle(assembly.Positions[a],assembly.Positions[b],assembly.Positions[c]);
                        if(!required.TryGetValue(key,out int seedTriangle))continue;
                        // Even an identical triangle attributed elsewhere makes removal ambiguous.
                        if(found[seedTriangle]>=0||assembly.TrianglePatchIds[i/3]!=PatchId)
                            throw new Rejected("Ambiguous or reattributed emitted triangle.");
                        found[seedTriangle]=i/3;
                    }
                    foreach(int i in found){budget.Step();if(i<0)throw new Rejected("Emitted oriented geometry changed after capture.");}
                    token.ThrowIfCancellationRequested();triangleOrdinals=found;return true;
                }
                catch(Rejected error){token.ThrowIfCancellationRequested();reason=error.Message;return false;}
                finally{work=budget.Used;}
            }
        }

        static bool SameIds(int[] expected,int[] actual,Budget budget)
        {
            if(actual==null||actual.Length!=expected.Length)return false;
            for(int i=0;i<expected.Length;i++){budget.Step();if(expected[i]!=actual[i])return false;}
            return true;
        }
        static StructureProxyBuilder.Patch ClonePatch(StructureProxyBuilder.Patch original,CancellationToken token)
        {
            var clone=new StructureProxyBuilder.Patch{Normal=original.Normal,U=original.U,V=original.V,Distance=original.Distance};
            CopySnapshotFields(original.Report,clone.Report);
            foreach(var f in original.Faces)
            {
                token.ThrowIfCancellationRequested();clone.Faces.Add(new StructureProxyBuilder.Face{A=f.A,B=f.B,C=f.C,Normal=f.Normal,
                    Area=f.Area,Distance=f.Distance,SourceIndex=f.SourceIndex});
            }
            return clone;
        }
        // Diagnostic-only structured snapshots. All current fields are values, strings, value
        // arrays or the nested persistent policy. Unknown mutable fields reject instead of aliasing.
        static T Snapshot<T>(T original) where T:class,new()
        {
            if(original==null)return null;var clone=new T();CopySnapshotFields(original,clone);return clone;
        }
        static void CopySnapshotFields<T>(T original,T clone) where T:class
        {
            foreach(var field in typeof(T).GetFields(BindingFlags.Instance|BindingFlags.Public))
            {
                object value=field.GetValue(original);
                if(value is StructureProxyPersistentSettings persistent)value=Snapshot(persistent);
                else if(value is StructureProxyHierarchySettings hierarchy)value=Snapshot(hierarchy);
                else if(value is Array array)
                {
                    var element=array.GetType().GetElementType();
                    if(!element.IsValueType&&element!=typeof(string))throw new InvalidOperationException("Unsupported mutable diagnostic array.");
                    value=array.Clone();
                }
                else if(value!=null&&!value.GetType().IsValueType&&!(value is string))
                    throw new InvalidOperationException("Unsupported mutable diagnostic field.");
                field.SetValue(clone,value);
            }
        }
        readonly struct FloatPoint:IEquatable<FloatPoint>,IComparable<FloatPoint>
        {
            readonly int x,y,z;
            internal FloatPoint(Vector3 point)
            {
                if(!Finite(point.x)||!Finite(point.y)||!Finite(point.z))throw new Rejected("Nonfinite diagnostic geometry.");
                x=BitConverter.ToInt32(BitConverter.GetBytes(point.x),0);y=BitConverter.ToInt32(BitConverter.GetBytes(point.y),0);z=BitConverter.ToInt32(BitConverter.GetBytes(point.z),0);
            }
            public int CompareTo(FloatPoint other){int c=x.CompareTo(other.x);if(c!=0)return c;c=y.CompareTo(other.y);return c!=0?c:z.CompareTo(other.z);}
            public bool Equals(FloatPoint other)=>x==other.x&&y==other.y&&z==other.z;
            public override bool Equals(object other)=>other is FloatPoint p&&Equals(p);
            public override int GetHashCode()=>unchecked((x*397^y)*397^z);
        }
        readonly struct OrientedTriangle:IEquatable<OrientedTriangle>
        {
            readonly FloatPoint a,b,c;
            internal OrientedTriangle(Vector3 x,Vector3 y,Vector3 z)
            {
                var p=new FloatPoint(x);var q=new FloatPoint(y);var r=new FloatPoint(z);
                // Only cyclic rotations are equivalent. Reversed winding never matches.
                if(q.CompareTo(p)<0&&q.CompareTo(r)<=0){a=q;b=r;c=p;}
                else if(r.CompareTo(p)<0&&r.CompareTo(q)<0){a=r;b=p;c=q;}
                else{a=p;b=q;c=r;}
            }
            public bool Equals(OrientedTriangle other)=>a.Equals(other.a)&&b.Equals(other.b)&&c.Equals(other.c);
            public override bool Equals(object other)=>other is OrientedTriangle t&&Equals(t);
            public override int GetHashCode()=>unchecked((a.GetHashCode()*397^b.GetHashCode())*397^c.GetHashCode());
        }
    }
}
