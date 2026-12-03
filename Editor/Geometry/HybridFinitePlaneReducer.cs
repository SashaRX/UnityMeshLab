using System;
using System.Collections.Generic;
using System.Threading;
using Exact = SashaRX.UnityMeshLab.StructureProxyExactGeometry;
using R = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
using Guarded = SashaRX.UnityMeshLab.StructureProxyNativeSurfaceSimplifier;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Detached geometry-only proposal for one exact finite planar domain.
    /// No hull, fitted plane, epsilon, QEM or input mutation. Unsupported holes remain RAW.
    /// Acceptance is exclusively the production planar replacement certificate, which does
    /// not certify UVs or authored corner normals. Retain original bake donors.</summary>
    internal static class HybridFinitePlaneReducer
    {
        const int MaximumFaces = 4096; // Production certifier's hard per-domain cap.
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
            internal Result(bool accepted, int[] indices, string reason, int work, Guarded.Certificate certificate = null)
            { Accepted=accepted; Indices=indices; Reason=reason; WorkUsed=work; Certificate=certificate; }
        }
        internal static Result Reduce(StructureProxyInput input, int maximumWork, CancellationToken token = default)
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
                int drop=!normal.Z.IsZero?2:!normal.Y.IsZero?1:0;
                var projected=new Dictionary<int,P>();
                foreach(var pair in points) {
                    work.Step(); Need(Dot(normal,pair.Value-origin).IsZero,"Nonplanar exact float32 domain.");
                    projected.Add(pair.Key,Project(pair.Value,drop));
                }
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
                int start=int.MaxValue; foreach(int vertex in next.Keys) { work.Step(); if(vertex<start) start=vertex; }
                var loop=new List<int>(); var visited=new HashSet<int>(); int at=start;
                do {
                    work.Step(); Need(visited.Add(at) && next.ContainsKey(at),"Open or repeated boundary.");
                    loop.Add(at); at=next[at];
                } while(at!=start);
                Need(loop.Count==next.Count,"Multiple boundary loops (holes) unsupported; retain RAW.");
                Coarsen(loop,projected,work);
                ValidateSimple(loop,projected,work);
                var candidate=Triangulate(loop,projected,representative,sign,work);
                Need(candidate.Length<source.FaceCount*3,"No triangle reduction available.");
                int remaining=maximumWork-work.Used;
                Need(remaining>0,"No remaining planar certificate work budget.");
                var request=new Guarded.ReplacementRequest(inventory,component,candidate);
                var certifier=new StructureProxyPlanarReplacementCertifier(StructureProxyPlanarReplacementCertifier.PayloadScope.CapturedGeometryProvenanceAndMaterial,MaximumFaces,remaining);
                var certificate=certifier.Certify(request,token);
                token.ThrowIfCancellationRequested();
                bool accepted=certificate.BoundAndPassed(request);
                return new Result(accepted,accepted?candidate:Array.Empty<int>(),certificate.Reason,maximumWork,certificate);
            }
            catch(Exact.ProofRejectedException error) { token.ThrowIfCancellationRequested(); return Reject(error.Message,work.Used); }
            catch(ArgumentException error) { token.ThrowIfCancellationRequested(); return Reject("Invalid capture: "+error.Message,work.Used); }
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
        static void Coarsen(List<int> loop,Dictionary<int,P> points,Exact.WorkBudget work)
        {
            bool changed=true;
            while(changed && loop.Count>3) {
                changed=false;
                for(int i=0;i<loop.Count && loop.Count>3;++i) {
                    work.Step(); P a=points[loop[(i+loop.Count-1)%loop.Count]],b=points[loop[i]],c=points[loop[(i+1)%loop.Count]];
                    // Exact collinearity AND b lies between a,c. Never erase a reversal.
                    if(Orient(a,b,c).IsZero && Between(a,b,c)) { loop.RemoveAt(i); changed=true; --i; }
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
