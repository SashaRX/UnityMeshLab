using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using E = SashaRX.UnityMeshLab.StructureProxyExactGeometry;
using R = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
using G = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate;
using F = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate.Float3;
using T = SashaRX.UnityMeshLab.StructureProxyOpenSheetTraceCertificate;
namespace SashaRX.UnityMeshLab
{
    /// <summary>Detached bounded generator for a captured indexed open disk. Source positions
    /// and natural boundary never move. No QEM, weld, caps, UV/bake or solid-thickness claims.
    /// The certificate proves continuous bidirectional distance and abstract topology,
    /// NOT global embedding or external contact. Different stars can use different charts.</summary>
    internal static class StructureProxyOpenSheetProposer
    {
        static readonly object authority = new object();
        internal enum Capability { OpenSheetGeometryOnly, RenderMesh, SolidThickness }
        internal sealed class Request
        {
            readonly F[] points;
            readonly int[] faces;
            internal readonly float AllowedDistance;
            internal readonly int TargetTriangles;
            internal readonly string Provenance;
            internal readonly Capability RequiredCapability;
            internal F[] Positions => (F[])points.Clone();
            internal int[] Indices => (int[])faces.Clone();
            internal Request(F[] vertices, int[] indices, float allowedDistance, int targetTriangles,
                string provenance, Capability capability = Capability.OpenSheetGeometryOnly)
            {
                if (vertices == null || vertices.Length == 0 || vertices.Length > 4096 || indices == null ||
                    indices.Length == 0 || indices.Length > 24576 || indices.Length % 3 != 0)
                    throw new ArgumentException("Invalid or oversized open-sheet capture.");
                if (float.IsNaN(allowedDistance) || float.IsInfinity(allowedDistance) || allowedDistance < 0 ||
                    targetTriangles < 1 || string.IsNullOrEmpty(provenance) || provenance.Length > 4096)
                    throw new ArgumentException("Explicit finite source-unit distance, triangle target and provenance are required.");
                points = (F[])vertices.Clone(); faces = (int[])indices.Clone(); AllowedDistance = allowedDistance;
                TargetTriangles = targetTriangles; Provenance = provenance; RequiredCapability = capability;
            }
        }
        internal sealed class Result
        {
            readonly int[] indices;
            readonly Request binding;
            internal readonly bool Accepted;
            internal readonly string Reason;
            internal readonly T.Certificate Certificate;
            internal readonly T.Request Trace;
            internal readonly int WorkUsed, AttemptedStars, LocalProofs, RejectedBudget, RejectedCharts;
            internal readonly bool TargetReached;
            internal int[] Indices => (int[])indices.Clone();
            internal bool AppliesTo(Request request) => Accepted && ReferenceEquals(binding, request);
            internal Result(object token, Request request, bool accepted, string reason, int[] output, T.Request trace,
                T.Certificate certificate, E.WorkBudget work, Counters counts)
            {
                binding = request; Accepted = accepted && ReferenceEquals(token,authority); Reason = reason; indices = (int[])output.Clone();
                Trace = trace; Certificate = certificate; WorkUsed = work.Used; AttemptedStars = counts.Attempts;
                LocalProofs = counts.Proofs; RejectedBudget = counts.Budget; RejectedCharts = counts.Charts;
                TargetReached = output.Length / 3 <= request.TargetTriangles;
            }
        }
        internal sealed class Counters { internal int Attempts, Proofs, Budget, Charts; }
        sealed class Star
        {
            internal int Vertex;
            internal int[] FaceIds, Faces, Ring;
            internal F U, V;
            internal double Score;
        }
        readonly struct P2
        {
            internal readonly R X, Y;
            internal P2(R x, R y) { X = x; Y = y; }
        }
        readonly struct D3
        {
            internal readonly double X, Y, Z;
            internal D3(double x, double y, double z) { X = x; Y = y; Z = z; }
            internal static D3 From(F p) => new D3(p.X,p.Y,p.Z);
            public static D3 operator +(D3 a,D3 b) => new D3(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
            public static D3 operator -(D3 a,D3 b) => new D3(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
            public static D3 operator /(D3 a,double b) => new D3(a.X/b,a.Y/b,a.Z/b);
            internal static D3 Cross(D3 a,D3 b) => new D3(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
            internal static double Dot(D3 a,D3 b) => a.X*b.X+a.Y*b.Y+a.Z*b.Z;
            internal double Length => Math.Sqrt(Dot(this,this));
            internal F Float => new F((float)X,(float)Y,(float)Z);
        }
        static void Need(bool condition, string reason) { if (!condition) throw new E.ProofRejectedException(reason); }
        static (int,int) Edge(int a,int b) => a < b ? (a,b) : (b,a);
        internal static Result Generate(Request request, int maximumWork = 50000000,
            int maximumAttempts = 20000, int maximumSteps = 2048, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (maximumWork < 0 || maximumWork > 50000000 || maximumAttempts < 0 || maximumAttempts > 100000 ||
                maximumSteps < 0 || maximumSteps > 2048) throw new ArgumentOutOfRangeException(nameof(maximumWork));
            token.ThrowIfCancellationRequested();
            var work = new E.WorkBudget(maximumWork,token); var counts = new Counters();
            F[] points = request.Positions; int[] source = request.Indices, faces = source;
            var steps = new List<T.Step>(); var bounds = new R[source.Length / 3];
            string sourceHash = T.StateHash(points,source);
            try {
                work.Step(); Need(request.RequiredCapability == Capability.OpenSheetGeometryOnly, "Only open-sheet geometry is supported.");
                var identity = new T.Request(points,source,source,Array.Empty<T.Step>(),sourceHash,sourceHash);
                T.Certificate initial = T.Certify(identity,maximumWork-work.Used,token); work.Step(initial.WorkUsed);
                Need(initial.Accepted,"Unsupported source: " + initial.Reason);
                var locked = new HashSet<int>(T.SingleDiskBoundary(source,points.Length,work));
                R allowed = R.FromFloat(request.AllowedDistance);
                while (faces.Length / 3 > request.TargetTriangles) {
                    work.Step();
                    var incidence = Incidence(faces,work); var candidates = new List<Star>();
                    foreach (int vertex in incidence.Keys.OrderBy(v=>points[v].X).ThenBy(v=>points[v].Y).ThenBy(v=>points[v].Z).ThenBy(v=>v)) {
                        work.Step(); if (locked.Contains(vertex)) continue;
                        Star star = MakeStar(vertex,incidence[vertex],faces,points,work);
                        if (star != null) candidates.Add(star); else ++counts.Charts;
                    }
                    candidates = candidates.OrderBy(s=>s.Score).ThenBy(s=>points[s.Vertex].X).ThenBy(s=>points[s.Vertex].Y).ThenBy(s=>points[s.Vertex].Z).ThenBy(s=>s.Vertex).ToList();
                    bool changed = false;
                    foreach (Star seed in candidates) {
                        if (faces.Length / 3 <= request.TargetTriangles) break;
                        work.Step(); Need(counts.Attempts < maximumAttempts,"Candidate-attempt budget exhausted; return RAW."); ++counts.Attempts;
                        var ids = new List<int>();
                        for (int i=0;i<faces.Length/3;++i) { work.Step(); if(faces[i*3]==seed.Vertex||faces[i*3+1]==seed.Vertex||faces[i*3+2]==seed.Vertex) ids.Add(i); }
                        if (ids.Count==0) continue;
                        Star star = MakeStar(seed.Vertex,ids,faces,points,work);
                        if (star == null) { ++counts.Charts; continue; }
                        int[] next = Triangulate(star,points,work);
                        if (next == null || !NewEdgesAreLocal(star,next,faces,work)) { ++counts.Charts; continue; }
                        string before = T.StateHash(points,faces);
                        var local = new G.Request(points,star.Faces,next,star.U,star.V,1,request.AllowedDistance,before,request.Provenance);
                        ++counts.Proofs;
                        var proof = G.Certify(local,Math.Min(10000000,maximumWork-work.Used),token); work.Step(proof.WorkUsed);
                        if (!proof.Accepted) {
                            Need(!proof.Reason.Contains("budget"),proof.Reason + "; return RAW.");
                            ++counts.Charts; continue;
                        }
                        R[] nextBounds = T.PropagateForProposal(local,proof,star.FaceIds.Select(i=>bounds[i]).ToArray(),work);
                        if (nextBounds.Any(b=>b>allowed)) { ++counts.Budget; continue; }
                        Need(steps.Count < maximumSteps,"Operation budget exhausted; return RAW.");
                        var removed = new HashSet<int>(star.FaceIds); var kept = new List<int>(); var keptBounds = new List<R>();
                        for (int i=0;i<faces.Length/3;++i) { work.Step(); if (!removed.Contains(i)) { kept.Add(faces[i*3]); kept.Add(faces[i*3+1]); kept.Add(faces[i*3+2]); keptBounds.Add(bounds[i]); } }
                        kept.AddRange(next); keptBounds.AddRange(nextBounds); int[] after = kept.ToArray();
                        steps.Add(new T.Step(steps.Count,star.Vertex,star.Faces,next,star.U,star.V,before,T.StateHash(points,after)));
                        faces=after; bounds=keptBounds.ToArray(); changed=true;
                    }
                    if (!changed) break;
                }
                var trace = new T.Request(points,source,faces,steps.ToArray(),sourceHash,T.StateHash(points,faces));
                var certificate = T.Certify(trace,maximumWork-work.Used,token); work.Step(certificate.WorkUsed);
                Need(certificate.Accepted && certificate.AppliesTo(trace),"Final trace rejected: " + certificate.Reason);
                Need(certificate.PropagatedBound<=allowed,"Final continuous source-unit error exceeds explicit policy.");
                Need(certificate.FinalFaceCount==bounds.Length && Enumerable.Range(0,bounds.Length).All(i=>certificate.FinalFaceBound(i)==bounds[i]),"Incremental and final face bounds disagree.");
                token.ThrowIfCancellationRequested();
                return new Result(authority,request,steps.Count>0,steps.Count>0 ? "Generated and exactly certified. Geometry only; external contact, ambient embedding, thickness and render semantics unsupported." : "No admissible reduction; return RAW.",faces,trace,certificate,work,counts);
            }
            catch(E.ProofRejectedException error) {
                token.ThrowIfCancellationRequested();
                return new Result(authority,request,false,error.Message,source,null,null,work,counts);
            }
        }
        static Dictionary<int,List<int>> Incidence(int[] faces,E.WorkBudget work)
        {
            var result=new Dictionary<int,List<int>>();
            for(int i=0;i<faces.Length/3;++i) for(int j=0;j<3;++j) { work.Step(); int vertex=faces[i*3+j]; if(!result.TryGetValue(vertex,out var list)) result[vertex]=list=new List<int>(); list.Add(i); }
            return result;
        }
        static Star MakeStar(int vertex,List<int> ids,int[] faces,F[] points,E.WorkBudget work)
        {
            if(ids.Count<3||ids.Count>32) return null;
            var old=new List<int>(); var successor=new Dictionary<int,int>(); var normals=new List<D3>(); D3 area=default, unitSum=default;
            foreach(int id in ids) {
                work.Step(); int[] t={faces[id*3],faces[id*3+1],faces[id*3+2]}; old.AddRange(t);
                int k=Array.IndexOf(t,vertex),a=t[(k+1)%3],b=t[(k+2)%3]; if(successor.ContainsKey(a)) return null; successor[a]=b;
                D3 n=D3.Cross(D3.From(points[t[1]])-D3.From(points[t[0]]),D3.From(points[t[2]])-D3.From(points[t[0]]));
                if(!(n.Length>0)) return null; area+=n; n/=n.Length; unitSum+=n; normals.Add(n);
            }
            int start=successor.Keys.OrderBy(v=>points[v].X).ThenBy(v=>points[v].Y).ThenBy(v=>points[v].Z).ThenBy(v=>v).First();
            var ring=new List<int>(); int current=start;
            do { work.Step(); if(ring.Contains(current)||!successor.TryGetValue(current,out int next)) return null; ring.Add(current); current=next; } while(current!=start);
            if(ring.Count!=ids.Count) return null;
            double best=double.NegativeInfinity; D3 normal=default;
            foreach(D3 candidate in new[]{area,unitSum}.Concat(normals)) {
                work.Step(); double length=candidate.Length; if(!(length>0)) continue; D3 n=candidate/length;
                double margin=normals.Min(p=>D3.Dot(p,n)); if(margin>best) { best=margin; normal=n; }
            }
            // Floating arithmetic only ranks/filters proposals. Exact predicates/proof decide acceptance.
            if(!(best>.01)) return null;
            D3 axis=Math.Abs(normal.X)<=Math.Abs(normal.Y)&&Math.Abs(normal.X)<=Math.Abs(normal.Z)?new D3(1,0,0):Math.Abs(normal.Y)<=Math.Abs(normal.Z)?new D3(0,1,0):new D3(0,0,1);
            D3 u=D3.Cross(axis,normal); u/=u.Length; D3 v=D3.Cross(normal,u); v/=v.Length;
            double score=ring.Max(i=>Math.Abs(D3.Dot(D3.From(points[i])-D3.From(points[vertex]),normal)));
            return new Star { Vertex=vertex,FaceIds=ids.ToArray(),Faces=old.ToArray(),Ring=ring.ToArray(),U=u.Float,V=v.Float,Score=score };
        }
        static P2 Project(F p,F u,F v) => new P2(R.FromFloat(p.X)*R.FromFloat(u.X)+R.FromFloat(p.Y)*R.FromFloat(u.Y)+R.FromFloat(p.Z)*R.FromFloat(u.Z),R.FromFloat(p.X)*R.FromFloat(v.X)+R.FromFloat(p.Y)*R.FromFloat(v.Y)+R.FromFloat(p.Z)*R.FromFloat(v.Z));
        static R Orient(P2 a,P2 b,P2 c) => (b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
        static int[] Triangulate(Star star,F[] points,E.WorkBudget work)
        {
            var projected=new Dictionary<int,P2>(); foreach(int id in star.Faces.Distinct()) { work.Step(); projected[id]=Project(points[id],star.U,star.V); }
            for(int i=0;i<star.Faces.Length;i+=3) { work.Step(); if(Orient(projected[star.Faces[i]],projected[star.Faces[i+1]],projected[star.Faces[i+2]]).Sign<=0) return null; }
            var remaining=new List<int>(star.Ring); var triangles=new List<int>();
            while(remaining.Count>3) {
                bool clipped=false;
                for(int i=0;i<remaining.Count;++i) {
                    work.Step(); int a=remaining[(i+remaining.Count-1)%remaining.Count],b=remaining[i],c=remaining[(i+1)%remaining.Count];
                    if(Orient(projected[a],projected[b],projected[c]).Sign<=0) continue;
                    bool blocked=false;
                    foreach(int k in remaining) { work.Step(); if(k==a||k==b||k==c) continue;
                        if(Orient(projected[a],projected[b],projected[k]).Sign>=0&&Orient(projected[b],projected[c],projected[k]).Sign>=0&&Orient(projected[c],projected[a],projected[k]).Sign>=0) { blocked=true; break; } }
                    if(blocked) continue;
                    triangles.Add(a); triangles.Add(b); triangles.Add(c); remaining.RemoveAt(i); clipped=true; break;
                }
                if(!clipped) return null;
            }
            work.Step(); if(Orient(projected[remaining[0]],projected[remaining[1]],projected[remaining[2]]).Sign<=0) return null;
            triangles.AddRange(remaining); return triangles.ToArray();
        }
        static bool NewEdgesAreLocal(Star star,int[] next,int[] faces,E.WorkBudget work)
        {
            var rim=new HashSet<(int,int)>(); for(int i=0;i<star.Ring.Length;++i) rim.Add(Edge(star.Ring[i],star.Ring[(i+1)%star.Ring.Length]));
            var newEdges=new HashSet<(int,int)>(); for(int i=0;i<next.Length;i+=3) for(int j=0;j<3;++j) { work.Step(); var e=Edge(next[i+j],next[i+(j+1)%3]); if(!rim.Contains(e)) newEdges.Add(e); }
            var removed=new HashSet<int>(star.FaceIds);
            for(int i=0;i<faces.Length/3;++i) if(!removed.Contains(i)) for(int j=0;j<3;++j) { work.Step(); if(newEdges.Contains(Edge(faces[i*3+j],faces[i*3+(j+1)%3]))) return false; }
            return true;
        }
    }
}
