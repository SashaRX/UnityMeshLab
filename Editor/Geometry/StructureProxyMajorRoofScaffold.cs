using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Detached diagnostic reconstruction of major roof planes and perimeter cornices.
    /// No production caller, mesh mutation, asset-name selector, triangle-budget admission or
    /// raw-source equivalence is implied. All source ownership is carried to the caller, which
    /// must reconcile complete existing patch claims before removing any retained geometry.</summary>
    internal static partial class StructureProxyMajorRoofScaffold
    {
        internal const int Revision = 1;
        [Serializable] internal sealed class Options
        {
            public bool Enabled, DiagnosticOnly;
            public bool BuildHipRoof = true, BuildCornice = true;
            public float PlaneAngleDegrees = 2f;
            public float PlaneDistanceTolerance = .1f;
            public float MinimumPlaneAreaFraction = .06f;
            public float MaximumOverhangFraction = .15f;
        }
        internal sealed class Part
        {
            internal string Kind;
            internal Vector3[] Positions;
            internal int[] Indices, SourceTriangleIds, OwnerIds;
        }
        internal sealed class Candidate
        {
            internal Vector3[] Positions, WallTopRing, EaveRing, CorniceOuterRing;
            internal int[] Indices;
            internal Part[] Parts;
        }
        [Serializable] internal sealed class Report
        {
            public bool Completed, DiagnosticOnly, SharedRidgeEdges, SharedEavePlaneRefit, RawSourceEquivalent, GlobalWatertightnessProven;
            public int RoofPlanes, RoofTriangles, CorniceTriangles, BoundaryEdges, NonManifoldEdges, SkippedCorniceEdges;
            public int SourceSamples, CandidateSamples, UnattributedClosureTriangles, CorniceOutlineSamples;
            public long Work;
            public double SampledSourceToCandidateMaximum, SampledCandidateToSourceMaximum, MaximumRoofPlaneResidual, MaximumSharedEaveRefit, SampledCorniceOutlineToSourceMaximum, MaximumUnattributedCorniceBeyondEave;
            public string Conflict, RoofDecision, CorniceDecision;
            public string SourceDistanceScope = "Vertex and face-centroid samples against complete selected source-owner surfaces; not a continuous Hausdorff certificate.";
            public string CorniceExtentScope = "Outer ring vertices and edge midpoints measured against the complete source top projection; samples only, not continuous silhouette bounds. Unattributed cornice edges are capped at the matching roof eave.";
            public string SkeletonScope = "Indexed edge-incidence checks of this detached scaffold only. Exact wall-ring coordinates are reused. Retained-source contact, T-junction freedom of the assembled building, protection seams and global watertightness are not proven.";
        }
        sealed class Rejected : Exception { internal Rejected(string message):base(message){} }
        sealed class Work
        {
            internal readonly CancellationToken Token;
            internal readonly long Limit;
            internal long Used;
            internal Work(long limit,CancellationToken token) { Limit=limit;Token=token; }
            internal void Take(long count=1) { Token.ThrowIfCancellationRequested();Require(count>=0&&count<=Limit-Used,"Shared scaffold work budget exhausted.");Used+=count; }
        }
        sealed class Frame
        {
            internal Vector3 Origin,U,V,Up;
            internal double Height,Scale,Area;
            internal P2[] Ring;
            internal P2 Project(Vector3 p) { var q=p-Origin;return new P2(Vector3.Dot(q,U),Vector3.Dot(q,V)); }
            internal double Elevation(Vector3 p) => Vector3.Dot(p-Origin,Up);
            internal Vector3 Lift(P2 p,double h) => Origin+U*(float)p.X+V*(float)p.Y+Up*(float)h;
        }
        sealed class SourceFace
        {
            internal int Face,Owner,StableId;
            internal Vector3 A,B,C,Normal;
            internal double Area,MinimumHeight,MaximumHeight;
        }
        sealed class PlaneGroup
        {
            internal Vector3 Normal;
            internal double Distance,Area,A,B,C;
            internal List<SourceFace> Faces=new List<SourceFace>();
            internal double Height(P2 p) => A*p.X+B*p.Y+C;
        }
        internal static bool TryBuild(StructureProxyInput input,Vector3[] wallTopRing,StructureProxySettings policy,
            Options options,CancellationToken token,out Candidate candidate,out Report report)
        {
            candidate=null;report=new Report();Work work=null;
            try {
                token.ThrowIfCancellationRequested();
                Require(options!=null&&options.Enabled,"Major roof reconstruction is disabled.");
                Require(options.DiagnosticOnly,"Major roof reconstruction currently requires explicit diagnostic-only opt-in.");
                report.DiagnosticOnly=true;
                Require(policy!=null&&policy.MaxPlaneComparisons>0,"Positive shared work budget is required.");
                work=new Work(policy.MaxPlaneComparisons,token);
                Require(Finite(options.PlaneAngleDegrees)&&options.PlaneAngleDegrees>0&&options.PlaneAngleDegrees<15&&
                    Finite(options.PlaneDistanceTolerance)&&options.PlaneDistanceTolerance>=0&&
                    Finite(options.MinimumPlaneAreaFraction)&&options.MinimumPlaneAreaFraction>0&&options.MinimumPlaneAreaFraction<.5&&
                    Finite(options.MaximumOverhangFraction)&&options.MaximumOverhangFraction>0&&options.MaximumOverhangFraction<.5,"Invalid scaffold selector options.");
                var frame=ReadFrame(wallTopRing,input?.Up??Vector3.zero,work);
                var faces=ReadFaces(input,frame,work);
                var parts=new List<Part>();Vector3[] eaves=null,outer=null;
                if(options.BuildHipRoof) {
                    try { parts.Add(BuildRoof(input,faces,frame,wallTopRing,policy,options,work,report,out eaves)); }
                    catch(Rejected ex) { eaves=null;report.RoofDecision=ex.Message;if(work.Used>=work.Limit)throw; }
                } else report.RoofDecision="Roof reconstruction was not requested.";
                if(options.BuildCornice) {
                    try { parts.AddRange(BuildCornice(input,faces,frame,wallTopRing,eaves,policy,options,work,report,out outer)); }
                    catch(Rejected ex) { report.CorniceDecision=ex.Message;if(work.Used>=work.Limit)throw; if(eaves!=null) { var closure=BuildEaveClosure(wallTopRing,eaves,frame,policy,work);parts.Add(closure);report.CorniceTriangles+=closure.Indices.Length/3;report.UnattributedClosureTriangles+=closure.Indices.Length/3;report.CorniceDecision+=" A simple shared-index eave closure bridges the wall and roof. This connector has no independent source-owner attribution."; } }
                } else report.CorniceDecision="Cornice reconstruction was not requested.";
                Require(parts.Count>0,"No supported major roof or cornice scaffold. "+report.RoofDecision+" "+report.CorniceDecision);
                CompleteOwnerClaims(input,parts,work);
                var mesh=new MeshBuilder(frame.Scale*1e-6);
                foreach(var part in parts) for(int i=0;i<part.Indices.Length;i+=3) { work.Take();mesh.Triangle(part.Positions[part.Indices[i]],part.Positions[part.Indices[i+1]],part.Positions[part.Indices[i+2]]); }
                var positions=mesh.Points.ToArray();var indices=mesh.Indices.ToArray();
                CountEdges(indices,out report.BoundaryEdges,out report.NonManifoldEdges);
                Require(report.NonManifoldEdges==0,"Scaffold has a non-manifold indexed edge.");
                Measure(parts,faces,work,report);
                candidate=new Candidate{Positions=positions,Indices=indices,WallTopRing=(Vector3[])wallTopRing.Clone(),EaveRing=eaves??Array.Empty<Vector3>(),CorniceOuterRing=outer??Array.Empty<Vector3>(),Parts=parts.ToArray()};
                report.Completed=true;report.Conflict=string.Empty;return true;
            } catch(Rejected ex) { token.ThrowIfCancellationRequested();report.Conflict=ex.Message;candidate=null;return false; }
            finally { report.Work=work?.Used??0; }
        }
        static Frame ReadFrame(Vector3[] ring,Vector3 up,Work work)
        {
            Require(ring!=null&&ring.Length>=3&&ring.Length<=128&&Finite(up)&&up.sqrMagnitude>.5f,"A finite ordered wall-top ring and nonzero up vector are required.");
            up.Normalize();double longest=0;Vector3 u=Vector3.zero;
            for(int i=0;i<ring.Length;i++) {work.Take();Require(Finite(ring[i]),"Nonfinite wall corner.");var d=ring[(i+1)%ring.Length]-ring[i];d-=up*Vector3.Dot(d,up);if(d.sqrMagnitude>longest){longest=d.sqrMagnitude;u=d;}}
            Require(longest>1e-10,"Degenerate footprint.");u.Normalize();var frame=new Frame{Origin=ring[0],U=u,V=Vector3.Cross(up,u),Up=up,Scale=Math.Sqrt(longest)};
            frame.Ring=ring.Select(frame.Project).ToArray();frame.Height=0;frame.Area=Math.Abs(SignedArea(frame.Ring));
            Require(frame.Area>longest*1e-6,"Zero-area footprint.");
            Require(Simple(frame.Ring),"Wall footprint is self-intersecting.");
            Require(ring.All(p=>Math.Abs(frame.Elevation(p))<=frame.Scale*1e-4),"Wall-top ring must share one elevation.");return frame;
        }
        static SourceFace[] ReadFaces(StructureProxyInput input,Frame frame,Work work)
        {
            Require(input?.Positions!=null&&input.Indices!=null&&input.Indices.Length%3==0,"Missing detached source geometry.");int count=input.Indices.Length/3;
            Require(input.FaceOwners?.Length==count&&input.SourceTriangleIds?.Length==count,"Complete source ownership and stable triangle claims are required.");
            var seen=new HashSet<int>();var faces=new List<SourceFace>();
            for(int f=0;f<count;f++) {
                work.Take();int ia=input.Indices[3*f],ib=input.Indices[3*f+1],ic=input.Indices[3*f+2];
                Require(ia>=0&&ib>=0&&ic>=0&&ia<input.Positions.Length&&ib<input.Positions.Length&&ic<input.Positions.Length,"Invalid source index.");
                var a=input.Positions[ia];var b=input.Positions[ib];var c=input.Positions[ic];
                Require(Finite(a)&&Finite(b)&&Finite(c)&&input.FaceOwners[f]>=0&&input.SourceTriangleIds[f]>=0&&seen.Add(input.SourceTriangleIds[f]),"Invalid finite source geometry or unique provenance.");
                var n=Vector3.Cross(b-a,c-a);double twiceArea=n.magnitude;if(twiceArea<=1e-12)continue;
                double ha=frame.Elevation(a),hb=frame.Elevation(b),hc=frame.Elevation(c);
                faces.Add(new SourceFace{Face=f,Owner=input.FaceOwners[f],StableId=input.SourceTriangleIds[f],A=a,B=b,C=c,Normal=n/(float)twiceArea,Area=twiceArea*.5,
                    MinimumHeight=Math.Min(ha,Math.Min(hb,hc)),MaximumHeight=Math.Max(ha,Math.Max(hb,hc))});
            }
            return faces.ToArray();
        }
        static void CompleteOwnerClaims(StructureProxyInput input,List<Part> parts,Work work)
        {
            // Zero-area source triangles are excluded from geometric fitting and distance
            // calculations, but still belong to the immutable complete-owner attribution.
            var ids=new Dictionary<int,List<int>>();
            for(int i=0;i<input.SourceTriangleIds.Length;i++){
                work.Take();int owner=input.FaceOwners[i];if(!ids.TryGetValue(owner,out var list)){list=new List<int>();ids.Add(owner,list);}list.Add(input.SourceTriangleIds[i]);
            }
            foreach(var part in parts)part.SourceTriangleIds=part.OwnerIds.SelectMany(owner=>ids[owner]).Distinct().OrderBy(id=>id).ToArray();
        }
        static bool Protected(Vector3[] p,StructureProxyRegion[] regions)
        {
            if(regions==null||p.Length==0)return false;var bounds=new Bounds(p[0],Vector3.zero);foreach(var q in p)bounds.Encapsulate(q);
            return regions.Any(r=>r.ProtectBoundary&&bounds.Intersects(r.Bounds));
        }
        static Part Finish(string kind,MeshBuilder mesh,IEnumerable<SourceFace> source)
        {
            var faces=source.ToArray();return new Part{Kind=kind,Positions=mesh.Points.ToArray(),Indices=mesh.Indices.ToArray(),
                SourceTriangleIds=faces.Select(f=>f.StableId).Distinct().OrderBy(x=>x).ToArray(),OwnerIds=faces.Select(f=>f.Owner).Distinct().OrderBy(x=>x).ToArray()};
        }
        static bool Finite(float x)=>!float.IsNaN(x)&&!float.IsInfinity(x);
        static bool Finite(Vector3 v)=>Finite(v.x)&&Finite(v.y)&&Finite(v.z);
        static void Require(bool condition,string reason){if(!condition)throw new Rejected(reason);}
    }
}





