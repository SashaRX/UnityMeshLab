using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Exact = SashaRX.UnityMeshLab.StructureProxyExactGeometry;
using R = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
using Guarded = SashaRX.UnityMeshLab.StructureProxyNativeSurfaceSimplifier;
using Graph = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Detached finite-contour reconstruction, with holes retained by default.
    /// Exact planes use the production finite-support certificate. Explicit near-plane opt-in
    /// uses a continuous graph certificate with fixed 3D boundaries. A separate receiver
    /// proposal certifies source PLUS declared aperture patches, never unchanged source.
    /// No QEM, scene changes, material/bake acceptance or input mutation. Retain all donors.</summary>
    internal static class PerforatedFacadeReducer
    {
        const int MaximumFaces = 4096; // Production certifier's hard per-domain cap.
        internal sealed class ReceiverProposal
        {
            internal bool Built, AugmentedSupportExact;
            internal int[] Indices=Array.Empty<int>(), AddedApertureIndices=Array.Empty<int>();
            internal string Reason, AddedProjectedArea2, MaximumSquaredDistance;
            internal int WorkUsed;
            internal bool OriginalSupportPreserved=>false;
            internal bool MayPublish=>false;
        }
        // Explicit semantic proposal: the reference is ORIGINAL SOURCE PLUS DECLARED APERTURE
        // PATCHES. Even a zero-error proof here never certifies unchanged original support.
        internal static ReceiverProposal ProposeReceiver(StructureProxyInput input,int[] fillLoops,int maximumWork,CancellationToken token=default)
        {
            token.ThrowIfCancellationRequested();var result=new ReceiverProposal();
            if(maximumWork<2){result.Reason="Receiver proposal work budget exhausted.";return result;}
            var original=Reduce(input,maximumWork/2,token,true,.0002f);result.WorkUsed=original.WorkUsed;
            if(!original.Accepted){result.Reason="Original finite domain is not certified: "+original.Reason;return result;}
            var work=new Exact.WorkBudget(maximumWork-original.WorkUsed,token);
            try {
                Need(fillLoops!=null&&fillLoops.Length>0&&fillLoops.Distinct().Count()==fillLoops.Length,"Explicit unique aperture selection required.");
                var selected=new HashSet<int>(fillLoops);foreach(int i in selected)Need(i>=0&&i<original.BoundaryLoops.Length&&original.BoundarySigns[i]<0,"Only declared inner apertures may be filled.");
                var points=new Dictionary<int,P>();var representatives=new Dictionary<int,int>();
                for(int i=0;i<input.Positions.Length;++i){work.Step();var v=input.Positions[i];points[i]=Project(new V(R.FromFloat(v.x),R.FromFloat(v.y),R.FromFloat(v.z)),original.ProjectionDrop);representatives[i]=i;}
                int sign=Orient(points[input.Indices[0]],points[input.Indices[1]],points[input.Indices[2]]).Sign;
                var remaining=new List<List<int>>();var additions=new List<int>();R addedArea=0;
                for(int i=0;i<original.BoundaryLoops.Length;++i){var loop=new List<int>(original.BoundaryLoops[i]);if(!selected.Contains(i)){remaining.Add(loop);continue;}
                    addedArea+=Abs(Area2(loop,points));loop=new List<int>(original.OriginalBoundaryLoops[i]);loop.Reverse();additions.AddRange(Triangulate(loop,points,representatives,sign,work));}
                ValidateContours(remaining,points,sign,work,out int outer);int[] candidate=Triangulate(Bridge(remaining,outer,points,work),points,representatives,sign,work);
                int[] augmented=input.Indices.Concat(additions).ToArray();int faces=augmented.Length/3;
                int available=maximumWork-original.WorkUsed-work.Used;Need(available>0,"No receiver certification work remains.");
                if(original.Exact){
                    int first=input.SourceTriangleIds.Max()+1;var augmentedInput=new StructureProxyInput{Positions=input.Positions,Indices=augmented,FaceOwners=input.FaceOwners.Concat(Enumerable.Repeat(input.FaceOwners[0],additions.Count/3)).ToArray(),FaceMaterials=input.FaceMaterials.Concat(Enumerable.Repeat(input.FaceMaterials[0],additions.Count/3)).ToArray(),SourceTriangleIds=input.SourceTriangleIds.Concat(Enumerable.Range(first,additions.Count/3)).ToArray(),Owners=input.Owners,Nodes=input.Nodes};
                    var inventory=StructureProxySourceComponents.Build(augmentedInput,MaximumFaces,token);Need(inventory.Components.Count==1,"Augmented aperture domain is disconnected.");
                    var request=new Guarded.ReplacementRequest(inventory,inventory.Components[0],candidate);var proof=new StructureProxyPlanarReplacementCertifier(StructureProxyPlanarReplacementCertifier.PayloadScope.CapturedGeometryProvenanceAndMaterial,MaximumFaces,available).Certify(request,token);
                    Need(proof.BoundAndPassed(request),"Source-plus-apertures support certificate rejected: "+proof.Reason);result.AugmentedSupportExact=true;result.MaximumSquaredDistance="0";result.WorkUsed=maximumWork;
                }else{
                    var vertices=input.Positions.Select(v=>new Graph.Float3(v.x,v.y,v.z)).ToArray();int drop=original.ProjectionDrop;var u=drop==0?new Graph.Float3(0,1,0):new Graph.Float3(1,0,0);var v=drop==2?new Graph.Float3(0,1,0):new Graph.Float3(0,0,1);
                    var request=new Graph.Request(vertices,augmented,candidate,u,v,sign,.0002f,"source-plus-explicit-aperture-patches","recessed-window-receiver-r1");var proof=Graph.Certify(request,Math.Min(10000000,available),token);
                    Need(proof.AppliesTo(request),"Source-plus-apertures graph certificate rejected: "+proof.Reason);result.MaximumSquaredDistance=proof.MaximumSquaredDistance.ToString();result.WorkUsed=original.WorkUsed+work.Used+proof.WorkUsed;
                }
                result.Built=true;result.Indices=candidate;result.AddedApertureIndices=additions.ToArray();result.AddedProjectedArea2=addedArea.ToString();result.Reason="Distinct unbaked receiver proposal. Finite source plus explicitly listed aperture patches certified; original support intentionally changed. Full donors required. No scene publication authority.";return result;
            }catch(Exact.ProofRejectedException error){token.ThrowIfCancellationRequested();result.Reason=error.Message;result.WorkUsed=original.WorkUsed+work.Used;return result;}
            catch(ArgumentException error){token.ThrowIfCancellationRequested();result.Reason="Invalid receiver capture: "+error.Message;return result;}
        }
        internal sealed class Result
        {
            internal readonly bool Accepted;
            internal readonly int[] Indices;
            internal readonly string Reason;
            // Conservative budget charge, not elapsed time or an exact instruction count.
            // The production certifier does not expose Used on rejected proofs, so its
            // entire remaining allocation is charged whenever certification is attempted.
            internal readonly int WorkUsed;
            internal readonly Guarded.Certificate Certificate;
            internal int[][] BoundaryLoops;
            internal int[][] OriginalBoundaryLoops;
            internal int[] BoundarySigns;
            internal string[] BoundaryArea2;
            internal int ProjectionDrop;
            internal Graph.Request GraphBinding;
            internal Graph.Certificate GraphProof;
            internal bool Exact;
            internal Result(bool accepted, int[] indices, string reason, int work, Guarded.Certificate certificate = null)
            { Accepted=accepted; Indices=indices; Reason=reason; WorkUsed=work; Certificate=certificate; }
        }
        internal static Result Reduce(StructureProxyInput input, int maximumWork, CancellationToken token = default, bool allowBoundedGraph = false, float allowedDistance = 0.0002f)
        {
            token.ThrowIfCancellationRequested();
            if (maximumWork < 0) return Reject("Negative work budget.", 0);
            var work = new Exact.WorkBudget(maximumWork, token);
            try {
                Need(input != null && input.Positions != null && input.Indices != null && input.Indices.Length > 0 && input.Indices.Length % 3 == 0, "Missing or malformed source.");
                int faces = input.Indices.Length / 3;
                Need(faces <= MaximumFaces && input.Positions.Length <= MaximumFaces * 3, "Production planar certificate input cap exceeded (4096 faces / compact vertices).");
                // Charge bounded capture/inventory construction before cloning or hashing.
                work.Step(input.Positions.Length + faces * 16);
                var inventory = StructureProxySourceComponents.Build(input, MaximumFaces, token);
                Need(inventory.Components.Count == 1, "Expected one owner-scoped edge-connected domain.");
                var source = inventory.Source; var component = inventory.Components[0];
                int material = source.Material(0);
                Need(material >= 0, "Unknown material domain.");
                for (int f=0; f<faces; ++f) { work.Step(); Need(source.Material(f)==material, "Mixed material domain."); }
                var points = new Dictionary<int,V>();
                var representative = new Dictionary<int,int>();
                for (int corner=0; corner<source.FaceCount*3; ++corner) {
                    work.Step(); int vertex=source.Vertex(corner), slot=inventory.PositionSlots[vertex];
                    if (points.ContainsKey(slot)) continue;
                    var p=source.Position(vertex);
                    points.Add(slot,new V(R.FromFloat(p.x),R.FromFloat(p.y),R.FromFloat(p.z)));
                    representative.Add(slot,vertex);
                }
                int s0=inventory.PositionSlots[source.Vertex(0)],s1=inventory.PositionSlots[source.Vertex(1)],s2=inventory.PositionSlots[source.Vertex(2)];
                V origin=points[s0], normal=Cross(points[s1]-origin,points[s2]-origin);
                Need(!normal.X.IsZero || !normal.Y.IsZero || !normal.Z.IsZero,"Degenerate source face.");
                int drop=Abs(normal.Z)>=Abs(normal.X)&&Abs(normal.Z)>=Abs(normal.Y)?2:Abs(normal.Y)>=Abs(normal.X)?1:0;
                bool exact=true;
                var projected=new Dictionary<int,P>();
                foreach(var pair in points) {
                    work.Step(); exact&=Dot(normal,pair.Value-origin).IsZero;
                    projected.Add(pair.Key,Project(pair.Value,drop));
                }
                Need(exact||allowBoundedGraph,"Nonplanar exact float32 domain.");
                Need(exact||faces<=512,"Bounded graph certificate input cap exceeded (512 faces).");
                int sign=Orient(projected[s0],projected[s1],projected[s2]).Sign;
                var edges=new Dictionary<(int,int),Edge>();
                for(int f=0;f<faces;++f) {
                    work.Step(); int a=inventory.PositionSlots[source.Vertex(f*3)],b=inventory.PositionSlots[source.Vertex(f*3+1)],c=inventory.PositionSlots[source.Vertex(f*3+2)];
                    Need(Orient(projected[a],projected[b],projected[c]).Sign==sign,"Degenerate or opposing planar layers.");
                    AddEdge(edges,a,b); AddEdge(edges,b,c); AddEdge(edges,c,a);
                }
                var next=new Dictionary<int,int>(); var incoming=new HashSet<int>();
                foreach(var pair in edges) {
                    work.Step(); var edge=pair.Value;
                    if(edge.Count==2) continue;
                    Need(!next.ContainsKey(edge.A) && incoming.Add(edge.B),"Nonmanifold or touching boundary.");
                    next.Add(edge.A,edge.B);
                }
                Need(next.Count>=3,"No finite simple boundary.");
                var loops=new List<List<int>>();var originalLoops=new List<List<int>>(); var visited=new HashSet<int>();
                var starts=new List<int>(next.Keys); starts.Sort();
                foreach(int start in starts) {
                    work.Step(); if(visited.Contains(start))continue;
                    var loop=new List<int>();int at=start;
                    do {work.Step();Need(visited.Add(at)&&next.ContainsKey(at),"Open or repeated boundary.");loop.Add(at);at=next[at];}while(at!=start);
                    work.Step(loop.Count);originalLoops.Add(new List<int>(loop));Coarsen(loop,projected,points,work);ValidateSimple(loop,projected,work);loops.Add(loop);
                }
                ValidateContours(loops,projected,sign,work,out int outer);
                var joined=Bridge(loops,outer,projected,work);
                var candidate=Triangulate(joined,projected,representative,sign,work);
                Need(candidate.Length<source.FaceCount*3,"No triangle reduction available.");
                int remaining=maximumWork-work.Used;
                Need(remaining>0,"No remaining planar certificate work budget.");
                if(!exact) {
                    var vertices=new Graph.Float3[input.Positions.Length];for(int i=0;i<vertices.Length;++i){var p=input.Positions[i];vertices[i]=new Graph.Float3(p.x,p.y,p.z);}
                    var u=drop==0?new Graph.Float3(0,1,0):new Graph.Float3(1,0,0);
                    var v=drop==2?new Graph.Float3(0,1,0):new Graph.Float3(0,0,1);
                    var binding=new Graph.Request(vertices,input.Indices,candidate,u,v,sign,allowedDistance,component.Fingerprint,"perforated-contour-graph-r1");
                    var proof=Graph.Certify(binding,Math.Min(10000000,remaining),token);
                    var bounded=new Result(proof.AppliesTo(binding),proof.AppliesTo(binding)?candidate:Array.Empty<int>(),proof.Reason,work.Used+proof.WorkUsed);
                    bounded.GraphBinding=binding;bounded.GraphProof=proof;bounded.Exact=false;
                    Describe(bounded,loops,originalLoops,projected,representative,sign,drop);return bounded;
                }
                var request=new Guarded.ReplacementRequest(inventory,component,candidate);
                var certifier=new StructureProxyPlanarReplacementCertifier(StructureProxyPlanarReplacementCertifier.PayloadScope.CapturedGeometryProvenanceAndMaterial,MaximumFaces,remaining);
                var certificate=certifier.Certify(request,token);
                token.ThrowIfCancellationRequested();
                bool accepted=certificate.BoundAndPassed(request);
                var result=new Result(accepted,accepted?candidate:Array.Empty<int>(),certificate.Reason,maximumWork,certificate);
                result.Exact=true;Describe(result,loops,originalLoops,projected,representative,sign,drop);
                return result;
            }
            catch(Exact.ProofRejectedException error) { token.ThrowIfCancellationRequested(); return Reject(error.Message,work.Used); }
            catch(ArgumentException error) { token.ThrowIfCancellationRequested(); return Reject("Invalid capture: "+error.Message,work.Used); }
        }
        static R Abs(R value)=>value.Sign<0?-value:value;
        static void Describe(Result result,List<List<int>> loops,List<List<int>> originalLoops,Dictionary<int,P> projected,Dictionary<int,int> representative,int sign,int drop)
        {
            result.BoundaryLoops=loops.ConvertAll(l=>l.ConvertAll(v=>representative[v]).ToArray()).ToArray();
            result.OriginalBoundaryLoops=originalLoops.ConvertAll(l=>l.ConvertAll(v=>representative[v]).ToArray()).ToArray();
            result.BoundarySigns=loops.ConvertAll(l=>Area2(l,projected).Sign*sign).ToArray();
            result.BoundaryArea2=loops.ConvertAll(l=>Area2(l,projected).ToString()).ToArray();result.ProjectionDrop=drop;
        }
        static Result Reject(string reason,int work) => new Result(false,Array.Empty<int>(),reason,work);
        static void Need(bool value,string reason) { if(!value) throw new Exact.ProofRejectedException(reason); }
        sealed class Edge { internal int A,B,Count; internal Edge(int a,int b) { A=a;B=b;Count=1; } }
        static void AddEdge(Dictionary<(int,int),Edge> edges,int a,int b)
        {
            Need(a!=b,"Degenerate edge."); var key=(Math.Min(a,b),Math.Max(a,b));
            if(!edges.TryGetValue(key,out var edge)) { edges.Add(key,new Edge(a,b)); return; }
            Need(edge.Count==1 && edge.A==b && edge.B==a,"Nonmanifold, overlapping or inconsistent edge orientation."); ++edge.Count;
        }
        static void Coarsen(List<int> loop,Dictionary<int,P> points,Dictionary<int,V> points3,Exact.WorkBudget work)
        {
            bool changed=true;
            while(changed && loop.Count>3) {
                changed=false;
                for(int i=0;i<loop.Count && loop.Count>3;++i) {
                    work.Step(); P a=points[loop[(i+loop.Count-1)%loop.Count]],b=points[loop[i]],c=points[loop[(i+1)%loop.Count]];
                    // Exact collinearity AND b lies between a,c. Never erase a reversal.
                    V cross=Cross(points3[loop[i]]-points3[loop[(i+loop.Count-1)%loop.Count]],points3[loop[(i+1)%loop.Count]]-points3[loop[(i+loop.Count-1)%loop.Count]]);
                    if(cross.X.IsZero&&cross.Y.IsZero&&cross.Z.IsZero&&Orient(a,b,c).IsZero && Between(a,b,c)) { loop.RemoveAt(i); changed=true; --i; }
                }
            }
        }
        static bool Between(P a,P b,P c) => (b.X-a.X)*(b.X-c.X)+(b.Y-a.Y)*(b.Y-c.Y)<=R.Zero;
        static void ValidateSimple(List<int> loop,Dictionary<int,P> points,Exact.WorkBudget work)
        {
            for(int i=0;i<loop.Count;++i) for(int j=i+1;j<loop.Count;++j) {
                work.Step(); int ni=(i+1)%loop.Count,nj=(j+1)%loop.Count;
                if(ni==j || nj==i) continue;
                Need(!Intersects(points[loop[i]],points[loop[ni]],points[loop[j]],points[loop[nj]]),"Self-intersecting boundary unsupported.");
            }
        }
        static bool Intersects(P a,P b,P c,P d)
        {
            R x=Orient(a,b,c),y=Orient(a,b,d),z=Orient(c,d,a),w=Orient(c,d,b);
            return x.IsZero && Between(a,c,b) || y.IsZero && Between(a,d,b) || z.IsZero && Between(c,a,d) || w.IsZero && Between(c,b,d) || x.Sign*y.Sign<0 && z.Sign*w.Sign<0;
        }

        static R Area2(List<int> loop,Dictionary<int,P> points) { R sum=0; for(int i=0;i<loop.Count;++i){var a=points[loop[i]];var b=points[loop[(i+1)%loop.Count]];sum+=a.X*b.Y-a.Y*b.X;}return sum; }
        static bool Inside(P p,List<int> loop,Dictionary<int,P> points,Exact.WorkBudget work)
        {
            int winding=0;
            for(int i=0;i<loop.Count;++i){work.Step();P a=points[loop[i]],b=points[loop[(i+1)%loop.Count]];R o=Orient(a,b,p);
                if(o.IsZero&&Between(a,p,b))return false;
                if(a.Y<=p.Y&&b.Y>p.Y&&o.Sign>0)++winding;
                if(a.Y>p.Y&&b.Y<=p.Y&&o.Sign<0)--winding;
            }return winding!=0;
        }
        static void ValidateContours(List<List<int>> loops,Dictionary<int,P> p,int sign,Exact.WorkBudget work,out int outer)
        {
            outer=-1;
            for(int i=0;i<loops.Count;++i){work.Step();int s=Area2(loops[i],p).Sign*sign;Need(s!=0,"Zero-area contour.");
                if(s>0){Need(outer<0,"Multiple outer contours not one connected finite domain.");outer=i;}
            }
            Need(outer>=0,"No outer finite contour.");
            for(int i=0;i<loops.Count;++i)for(int j=i+1;j<loops.Count;++j)
                foreach(int ai in System.Linq.Enumerable.Range(0,loops[i].Count))foreach(int bi in System.Linq.Enumerable.Range(0,loops[j].Count)){
                    work.Step();Need(!Intersects(p[loops[i][ai]],p[loops[i][(ai+1)%loops[i].Count]],p[loops[j][bi]],p[loops[j][(bi+1)%loops[j].Count]]),"Touching or crossing contours unsupported.");
                }
            for(int i=0;i<loops.Count;++i)if(i!=outer){Need(Inside(p[loops[i][0]],loops[outer],p,work),"Hole outside finite outer contour.");
                for(int j=0;j<loops.Count;++j)if(j!=i&&j!=outer)Need(!Inside(p[loops[i][0]],loops[j],p,work),"Nested hole contours unsupported.");
            }
        }
        static bool ClearBridge(int a,int b,List<List<int>> contours,List<(int,int)> bridges,Dictionary<int,P> p,Exact.WorkBudget work)
        {
            if(a==b)return false;
            foreach(var loop in contours)for(int i=0;i<loop.Count;++i){work.Step();int c=loop[i],d=loop[(i+1)%loop.Count];
                if(a==c||a==d||b==c||b==d){int other=(a==c||b==c)?d:c;if(Orient(p[a],p[b],p[other]).IsZero)return false;continue;}
                if(Intersects(p[a],p[b],p[c],p[d]))return false;
            }
            foreach(var e in bridges){work.Step();if(a==e.Item1||a==e.Item2||b==e.Item1||b==e.Item2){int other=a==e.Item1||b==e.Item1?e.Item2:e.Item1;if(Orient(p[a],p[b],p[other]).IsZero)return false;continue;}if(Intersects(p[a],p[b],p[e.Item1],p[e.Item2]))return false;}
            return true;
        }
        static bool LocallyInside(List<int> joined,int i,int b,Dictionary<int,P> p,int sign)
        {
            P prev=p[joined[(i+joined.Count-1)%joined.Count]],a=p[joined[i]],next=p[joined[(i+1)%joined.Count]],target=p[b];
            bool leftOutgoing=Orient(a,next,target).Sign*sign>0,leftIncoming=Orient(prev,a,target).Sign*sign>0;
            return Orient(prev,a,next).Sign*sign>0?leftOutgoing&&leftIncoming:leftOutgoing||leftIncoming;
        }
        static List<int> Bridge(List<List<int>> loops,int outer,Dictionary<int,P> p,Exact.WorkBudget work)
        {
            var joined=new List<int>(loops[outer]);var bridges=new List<(int,int)>();int sign=Area2(loops[outer],p).Sign;
            for(int h=0;h<loops.Count;++h)if(h!=outer){
                int bestI=-1,bestJ=-1;R best=0;
                for(int i=0;i<joined.Count;++i)for(int j=0;j<loops[h].Count;++j){work.Step();int a=joined[i],b=loops[h][j];
                    R dx=p[a].X-p[b].X,dy=p[a].Y-p[b].Y,d=dx*dx+dy*dy;
                    if(bestI>=0&&d>=best)continue;
                    if(!LocallyInside(joined,i,b,p,sign)||!ClearBridge(a,b,loops,bridges,p,work))continue;
                    P mid=new P((p[a].X+p[b].X)/2,(p[a].Y+p[b].Y)/2);
                    if(!Inside(mid,loops[outer],p,work))continue;
                    bool inHole=false;for(int k=0;k<loops.Count;++k)if(k!=outer&&Inside(mid,loops[k],p,work)){inHole=true;break;}
                    if(inHole)continue;best=d;bestI=i;bestJ=j;
                }
                Need(bestI>=0,"No exact visible contour bridge; retain RAW.");
                var combined=new List<int>();combined.AddRange(joined.GetRange(0,bestI+1));
                for(int j=0;j<=loops[h].Count;++j)combined.Add(loops[h][(bestJ+j)%loops[h].Count]);
                combined.Add(joined[bestI]);combined.AddRange(joined.GetRange(bestI+1,joined.Count-bestI-1));
                bridges.Add((joined[bestI],loops[h][bestJ]));joined=combined;
            }return joined;
        }
        static int[] Triangulate(List<int> boundary,Dictionary<int,P> points,Dictionary<int,int> representative,int sign,Exact.WorkBudget work)
        {
            var loop=new List<int>(boundary); var indices=new List<int>();
            while(loop.Count>3) {
                bool cut=false;
                for(int i=0;i<loop.Count;++i) {
                    work.Step(); int a=loop[(i+loop.Count-1)%loop.Count],b=loop[i],c=loop[(i+1)%loop.Count];
                    if(Orient(points[a],points[b],points[c]).Sign!=sign) continue;
                    bool blocked=false;
                    for(int j=0;j<loop.Count;++j) {
                        work.Step(); int v=loop[j]; if(v==a || v==b || v==c) continue;
                        if(Orient(points[a],points[b],points[v]).Sign*sign>=0 && Orient(points[b],points[c],points[v]).Sign*sign>=0 && Orient(points[c],points[a],points[v]).Sign*sign>=0) { blocked=true; break; }
                    }
                    if(blocked) continue;
                    indices.Add(representative[a]); indices.Add(representative[b]); indices.Add(representative[c]); loop.RemoveAt(i); cut=true; break;
                }
                Need(cut,"Exact polygon ear clipping stalled; retain RAW.");
            }
            work.Step(); Need(Orient(points[loop[0]],points[loop[1]],points[loop[2]]).Sign==sign,"Degenerate final ear.");
            foreach(int v in loop) indices.Add(representative[v]); return indices.ToArray();
        }
        readonly struct V
        {
            internal readonly R X,Y,Z;
            internal V(R x,R y,R z) { X=x;Y=y;Z=z; }
            public static V operator -(V a,V b) => new V(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
        }
        readonly struct P { internal readonly R X,Y; internal P(R x,R y) { X=x;Y=y; } }
        static V Cross(V a,V b) => new V(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
        static R Dot(V a,V b) => a.X*b.X+a.Y*b.Y+a.Z*b.Z;
        static P Project(V a,int drop) => drop==2?new P(a.X,a.Y):drop==1?new P(a.X,a.Z):new P(a.Y,a.Z);
        static R Orient(P a,P b,P c) => (b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
    }
}
