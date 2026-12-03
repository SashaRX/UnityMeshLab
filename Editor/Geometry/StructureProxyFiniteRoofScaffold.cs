using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
namespace SashaRX.UnityMeshLab
{
    /// <summary>Detached finite-domain roof experiment. Concave outlines come from projected
    /// source triangle arrangements, never a hull. Protected owners remain untouched. One
    /// canonical boundary map coordinates neighboring slope domains and exact retained anchors.
    /// This intentionally does not publish a proxy or certify source equivalence/watertightness.</summary>
    internal static partial class StructureProxyFiniteRoofScaffold
    {
        [Serializable] internal sealed class Options
        {
            public bool Enabled,DiagnosticOnly;
            public float MinimumRoofHeightFraction=.72f,MinimumOwnerAreaFraction=.005f;
            public float PlaneAngleDegrees=3,PlaneDistanceTolerance=.2f;
            public float InterfaceSnapTolerance=.025f,MaximumJointHeightDifference=.35f;
        }
        internal sealed class Part {internal string Kind="FiniteMajorRoof";internal Vector3[] Positions;internal int[] Indices,OwnerIds,SourceTriangleIds;}
        internal sealed class Candidate {internal Vector3[] Positions;internal int[] Indices,ReplacedCurrentTriangles;internal Part[] Parts;}
        [Serializable] internal sealed class Report
        {
            public bool Completed,DiagnosticOnly,GlobalWatertightnessProven,RawSourceEquivalent;
            public int InsertedSharedBoundaryVertices,ExactProtectedInterfaceAnchors,SelectedOwners,ProtectedOwners,ProtectedTrianglesChanged,SourceTriangles,BeforeTriangles,AfterTriangles,PlaneDomains,RebuiltDomains,RetainedDomains,ExactRetainedAnchors,BoundaryEdges,NonManifoldEdges;
            public long Work;
            public double ProjectedAreaChange,MaximumJointMovement,MaximumPlanarityResidual,SampledSourceToCandidate,SampledCandidateToSource,SampledCurrentToCandidate,SampledCandidateToCurrent;
            public string Conflict;
            public string Scope="Finite source roof domains with shared vertices and exact matched retained-current anchors. Protected owners excluded atomically; no rupture closure or convex hull. Source/current distances are vertex/centroid samples. Cornice reconstruction and global assembled-contact proof are not included in this first prototype.";
            public string[] DomainDecisions=Array.Empty<string>();
        }
        sealed class Reject:Exception {internal Reject(string message):base(message){}}
        sealed class Work {internal long Used;internal readonly long Limit;internal readonly CancellationToken Token;internal Work(long limit,CancellationToken token){Limit=limit;Token=token;}internal int Remaining=>(int)Math.Max(0,Limit-Used);internal void Take(long n=1){Token.ThrowIfCancellationRequested();Need(n>=0&&n<=Limit-Used,"Finite roof shared work budget exhausted.");Used+=n;}}
        sealed class Face {internal int Owner,Id;internal Vector3 A,B,C,N;internal double Area,Lo,Hi;}
        sealed class Domain {internal readonly List<Face> Faces=new List<Face>();internal Vector3 N,Center;internal double Area,A,B,C;internal readonly List<List<int>> Loops=new List<List<int>>();internal bool Rebuilt;internal string Reason;}
        sealed class Frame {internal Vector3 Up,U,V,Origin;internal double Scale,Epsilon;internal P Project(Vector3 p){var q=p-Origin;return new P(Vector3.Dot(q,U),Vector3.Dot(q,V));}internal double Height(Vector3 p)=>Vector3.Dot(p-Origin,Up);internal Vector3 Lift(P p,double h)=>Origin+U*(float)p.X+V*(float)p.Y+Up*(float)h;}
        sealed class Node {internal P P;internal double H,Weight,OriginalHeight;internal Vector3? Anchor;internal readonly List<Vector3> Sources=new List<Vector3>();}
        sealed class Pool
        {
            internal readonly List<Node> Nodes=new List<Node>();internal readonly Frame Frame;internal readonly Options Options;internal readonly Vector3[] Anchors;internal readonly Work Work;
            internal Pool(Frame frame,Options options,Vector3[] anchors,Work work){Frame=frame;Options=options;Anchors=anchors;Work=work;}
            internal int Get(Vector3 source,double proposedHeight,double weight)
            {
                var p=Frame.Project(source);double h=Frame.Height(source);Vector3? anchor=null;double best=Options.InterfaceSnapTolerance*Options.InterfaceSnapTolerance;
                foreach(var a in Anchors){Work.Take();double d=(a-source).sqrMagnitude;if(d<=best){best=d;anchor=a;}}
                if(anchor.HasValue){p=Frame.Project(anchor.Value);h=Frame.Height(anchor.Value);proposedHeight=h;}
                for(int i=0;i<Nodes.Count;i++){
                    Work.Take();var n=Nodes[i];if((n.P-p).Length>Frame.Epsilon||Math.Abs(n.OriginalHeight-h)>Options.MaximumJointHeightDifference)continue;
                    if(n.Anchor.HasValue&&anchor.HasValue&&!n.Anchor.Value.Equals(anchor.Value))continue;
                    if(anchor.HasValue){n.Anchor=anchor;n.P=p;n.H=h;}else if(!n.Anchor.HasValue)n.H=(n.H*n.Weight+proposedHeight*weight)/(n.Weight+weight);
                    n.Weight+=weight;n.Sources.Add(source);return i;
                }
                var node=new Node{P=p,H=proposedHeight,Weight=weight,OriginalHeight=h,Anchor=anchor};node.Sources.Add(source);Nodes.Add(node);return Nodes.Count-1;
            }
            internal Vector3 Position(int id)=>Nodes[id].Anchor??Frame.Lift(Nodes[id].P,Nodes[id].H);
        }
        internal static bool TryBuild(StructureProxyInput input,StructureProxyResult current,StructureProxySettings policy,Options options,CancellationToken token,out Candidate candidate,out Report report)
        {
            candidate=null;report=new Report();Work work=null;var domains=new List<Domain>();
            try{
                token.ThrowIfCancellationRequested();Need(options!=null&&options.Enabled&&options.DiagnosticOnly,"Finite roof requires explicit diagnostic-only opt-in.");report.DiagnosticOnly=true;
                Need(policy!=null&&policy.MaxPlaneComparisons>0,"Positive finite roof work budget required.");work=new Work(policy.MaxPlaneComparisons,token);
                Need(input?.Positions!=null&&input.Indices!=null&&input.Indices.Length%3==0&&input.FaceOwners?.Length==input.Indices.Length/3&&input.SourceTriangleIds?.Length==input.Indices.Length/3,"Complete detached source geometry/provenance required.");
                Need(current?.Positions!=null&&current.Indices!=null&&current.TrianglePatchIds?.Length==current.Indices.Length/3&&current.Patches!=null&&current.PersistentEvidence?.PatchOwnerIds?.Length==current.Patches.Length&&current.PersistentEvidence.PatchSourceTriangleIds?.Length==current.Patches.Length,"Complete current patch claims required.");
                var up=input.Up.normalized;Need(up.sqrMagnitude>.9f,"Invalid source up.");var u=Vector3.Cross(up,Math.Abs(up.x)<.8?Vector3.right:Vector3.forward).normalized;var frame=new Frame{Up=up,U=u,V=Vector3.Cross(up,u),Origin=input.Positions[0]};
                var projected=input.Positions.Select(frame.Project).ToArray();frame.Scale=Math.Max(projected.Max(p=>p.X)-projected.Min(p=>p.X),projected.Max(p=>p.Y)-projected.Min(p=>p.Y));frame.Epsilon=Math.Max(frame.Scale*1e-6,1e-6);
                double lo=input.Positions.Min(frame.Height),hi=input.Positions.Max(frame.Height),roofLow=lo+(hi-lo)*options.MinimumRoofHeightFraction;
                var faces=ReadFaces(input,frame,work);var byOwner=faces.GroupBy(f=>f.Owner).ToDictionary(g=>g.Key,g=>g.ToArray());var selected=new HashSet<int>();var protectedOwners=new HashSet<int>();
                foreach(var pair in byOwner){work.Take();var f=pair.Value;double area=f.Sum(t=>t.Area),upArea=f.Where(t=>Vector3.Dot(t.N,up)>.6f).Sum(t=>t.Area);
                    if(f.Min(t=>t.Lo)<roofLow||area<frame.Scale*frame.Scale*options.MinimumOwnerAreaFraction||upArea<area*.72)continue;
                    if(Protected(f.SelectMany(t=>new[]{t.A,t.B,t.C}),policy.Regions)){protectedOwners.Add(pair.Key);continue;}selected.Add(pair.Key);
                }
                report.ProtectedOwners=protectedOwners.Count;
                var patchOwners=new Dictionary<string,int[]>();foreach(var p in current.Patches.Select((p,i)=>(p,i)))patchOwners[p.p.Id]=current.PersistentEvidence.PatchOwnerIds[p.i];
                bool changed=true;while(changed){changed=false;foreach(var owners in patchOwners.Values)if(owners.Any(selected.Contains)&&owners.Any(o=>!selected.Contains(o)))foreach(int o in owners)changed|=selected.Remove(o);}
                Need(selected.Count>0,"No complete unprotected source roof family is replaceable.");
                var source=faces.Where(f=>selected.Contains(f.Owner)).ToArray();var replaced=new List<int>();var retainedAnchors=new List<Vector3>();var protectedAnchors=new HashSet<Vector3>();
                for(int f=0;f<current.Indices.Length/3;f++){
                    work.Take();Need(patchOwners.TryGetValue(current.TrianglePatchIds[f],out var owners),"Unknown current patch.");
                    if(owners.Length>0&&owners.All(selected.Contains)){replaced.Add(f);continue;}
                    var a=current.Positions[current.Indices[f*3]];var b=current.Positions[current.Indices[f*3+1]];var c=current.Positions[current.Indices[f*3+2]];var normal=Vector3.Cross(b-a,c-a).normalized;
                    if(Vector3.Dot(normal,up)>.5&&Math.Max(frame.Height(a),Math.Max(frame.Height(b),frame.Height(c)))>=roofLow){retainedAnchors.AddRange(new[]{a,b,c});if(owners.Any(protectedOwners.Contains)){protectedAnchors.Add(a);protectedAnchors.Add(b);protectedAnchors.Add(c);}}
                }
                Need(replaced.Count>0,"Selected source roof has no current counterpart.");
                double cosine=Math.Cos(options.PlaneAngleDegrees*Math.PI/180);
                foreach(var face in source.OrderByDescending(f=>f.Area)){
                    Domain found=null;foreach(var d in domains){work.Take();if(Vector3.Dot(face.N,d.N)>=cosine&&Math.Abs(Vector3.Dot(d.N,(face.A+face.B+face.C)/3-d.Center))<=options.PlaneDistanceTolerance){found=d;break;}}
                    if(found==null){found=new Domain{N=face.N,Center=(face.A+face.B+face.C)/3};domains.Add(found);}found.Faces.Add(face);found.Area+=face.Area;
                }
                var pool=new Pool(frame,options,retainedAnchors.Distinct().ToArray(),work);
                foreach(var d in domains){Fit(d,frame);try{BuildBoundary(d,pool,work);d.Rebuilt=true;d.Reason="Finite arranged source domain; boundary-only triangulation.";}catch(Reject ex){d.Reason="Source triangulation retained with shared vertices: "+ex.Message;d.Rebuilt=false;}}
                report.InsertedSharedBoundaryVertices=ConformSharedBoundaries(domains,pool,work);
                var usage=new Dictionary<int,int>();foreach(var d in domains.Where(d=>d.Rebuilt))foreach(int id in d.Loops.SelectMany(l=>l).Distinct()){usage.TryGetValue(id,out int count);usage[id]=count+1;}
                foreach(var d in domains.Where(d=>d.Rebuilt))foreach(var loop in d.Loops)RemoveStraight(loop,pool,usage);
                var output=new List<int>();
                foreach(var d in domains){
                    var local=new List<int>();if(d.Rebuilt)foreach(var loop in d.Loops){var points=loop.Select(pool.Position).ToArray();bool ok=StructureProxySimpleDomain.TryTriangulateLoop(points,up,work.Remaining,token,out var ix,out int used,out string reason);work.Take(used);if(!ok){d.Rebuilt=false;d.Reason="Source triangulation retained with shared vertices: "+reason;break;}foreach(int i in ix)local.Add(loop[i]);}
                    if(!d.Rebuilt){local.Clear();foreach(var f in d.Faces)foreach(var p in new[]{f.A,f.B,f.C})local.Add(pool.Get(p,frame.Height(p),f.Area));}
                    output.AddRange(local);
                }
                // Resolve shared heights only after every incident domain has contributed.
                var usedIds=output.Distinct().ToArray();var map=usedIds.Select((id,index)=>(id,index)).ToDictionary(p=>p.id,p=>p.index);var positions=usedIds.Select(pool.Position).ToArray();var indices=output.Select(i=>map[i]).ToArray();
                for(int i=0;i<indices.Length;i+=3)Need(!Protected(new[]{positions[indices[i]],positions[indices[i+1]],positions[indices[i+2]]},policy.Regions),"A proposed roof triangle intersects rupture protection; retain rather than cap.");
                // The whole-family bounding box may span empty courtyards, so evaluate protection
                // per triangle instead of treating the bounding box as filled geometry.
                var ids=input.SourceTriangleIds.Where((id,f)=>selected.Contains(input.FaceOwners[f])).OrderBy(id=>id).ToArray();
                var part=new Part{Positions=positions,Indices=indices,OwnerIds=selected.OrderBy(x=>x).ToArray(),SourceTriangleIds=ids};
                report.SelectedOwners=selected.Count;report.SourceTriangles=source.Length;report.BeforeTriangles=replaced.Count;report.AfterTriangles=indices.Length/3;report.PlaneDomains=domains.Count;report.RebuiltDomains=domains.Count(d=>d.Rebuilt);report.RetainedDomains=domains.Count-report.RebuiltDomains;
                report.ExactRetainedAnchors=usedIds.Count(id=>pool.Nodes[id].Anchor.HasValue);report.ExactProtectedInterfaceAnchors=usedIds.Count(id=>pool.Nodes[id].Anchor.HasValue&&protectedAnchors.Contains(pool.Nodes[id].Anchor.Value));
                foreach(int id in usedIds)foreach(var p in pool.Nodes[id].Sources)report.MaximumJointMovement=Math.Max(report.MaximumJointMovement,(pool.Position(id)-p).magnitude);
                report.ProjectedAreaChange=Math.Abs(ProjectedArea(positions,indices,up)-source.Sum(f=>Vector3.Dot(Vector3.Cross(f.B-f.A,f.C-f.A),up)*.5));
                foreach(var d in domains)foreach(var loop in d.Loops)foreach(int id in loop)report.MaximumPlanarityResidual=Math.Max(report.MaximumPlanarityResidual,Math.Abs(Vector3.Dot(d.N,pool.Position(id)-d.Center)));
                Edges(indices,out report.BoundaryEdges,out report.NonManifoldEdges);
                var original=source.SelectMany(f=>new[]{f.A,f.B,f.C}).ToArray();var old=replaced.SelectMany(f=>new[]{current.Positions[current.Indices[f*3]],current.Positions[current.Indices[f*3+1]],current.Positions[current.Indices[f*3+2]]}).ToArray();
                report.SampledSourceToCandidate=Sample(original,Enumerable.Range(0,original.Length).ToArray(),positions,indices,work);report.SampledCandidateToSource=Sample(positions,indices,original,Enumerable.Range(0,original.Length).ToArray(),work);
                report.SampledCurrentToCandidate=Sample(old,Enumerable.Range(0,old.Length).ToArray(),positions,indices,work);report.SampledCandidateToCurrent=Sample(positions,indices,old,Enumerable.Range(0,old.Length).ToArray(),work);
                candidate=new Candidate{Positions=positions,Indices=indices,Parts=new[]{part},ReplacedCurrentTriangles=replaced.ToArray()};report.Completed=true;report.Conflict="";return true;
            }catch(Reject ex){token.ThrowIfCancellationRequested();report.Conflict=ex.Message;return false;}finally{report.Work=work?.Used??0;report.DomainDecisions=domains.Select(d=>d.Reason).ToArray();}
        }
        static Face[] ReadFaces(StructureProxyInput input,Frame frame,Work work)
        {
            var list=new List<Face>();for(int f=0;f<input.Indices.Length/3;f++){work.Take();var a=input.Positions[input.Indices[f*3]];var b=input.Positions[input.Indices[f*3+1]];var c=input.Positions[input.Indices[f*3+2]];var n=Vector3.Cross(b-a,c-a);double area=n.magnitude*.5;if(area<1e-12)continue;
                list.Add(new Face{A=a,B=b,C=c,N=n.normalized,Area=area,Owner=input.FaceOwners[f],Id=input.SourceTriangleIds[f],Lo=Math.Min(frame.Height(a),Math.Min(frame.Height(b),frame.Height(c))),Hi=Math.Max(frame.Height(a),Math.Max(frame.Height(b),frame.Height(c)))});}return list.ToArray();
        }
        static void Fit(Domain d,Frame frame){var n=Vector3.zero;var c=Vector3.zero;foreach(var f in d.Faces){n+=f.N*(float)f.Area;c+=(f.A+f.B+f.C)*(float)(f.Area/3);}d.N=n.normalized;d.Center=c/(float)d.Area;double up=Vector3.Dot(d.N,frame.Up);Need(up>.1,"Non-upward roof domain.");d.A=-Vector3.Dot(d.N,frame.U)/up;d.B=-Vector3.Dot(d.N,frame.V)/up;d.C=Vector3.Dot(d.N,d.Center-frame.Origin)/up;}
        static bool Protected(IEnumerable<Vector3> points,StructureProxyRegion[] regions){var p=points.ToArray();if(p.Length==0||regions==null)return false;var b=new Bounds(p[0],Vector3.zero);foreach(var q in p)b.Encapsulate(q);return regions.Any(r=>r.ProtectBoundary&&b.Intersects(r.Bounds));}
        static double ProjectedArea(Vector3[] p,int[] ix,Vector3 up){double area=0;for(int i=0;i<ix.Length;i+=3)area+=Vector3.Dot(Vector3.Cross(p[ix[i+1]]-p[ix[i]],p[ix[i+2]]-p[ix[i]]),up)*.5;return area;}
        static void Need(bool value,string reason){if(!value)throw new Reject(reason);}
    }
}



