using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Exact = SashaRX.UnityMeshLab.StructureProxyExactGeometry;
using R = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
using Graph = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate;
using F = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate.Float3;
namespace SashaRX.UnityMeshLab
{
    // Detached geometry certificate. No production adapter, live capture, apply, or render guarantee.
    internal static class StructureProxyOpenSheetTraceCertificate
    {
        static readonly object authority = new object();
        internal sealed class Step
        {
            readonly int[] oldFaces, newFaces;
            internal readonly int Number, RemovedVertex;
            internal readonly F U, V;
            internal readonly string Before, After;
            internal int[] OldFaces => (int[])oldFaces.Clone();
            internal int[] NewFaces => (int[])newFaces.Clone();
            internal Step(int number, int removed, int[] oldFaces, int[] newFaces, F u, F v, string before, string after)
            {
                Need(oldFaces != null && newFaces != null && oldFaces.Length <= 1536 && newFaces.Length <= 1536, "Invalid patch capture.");
                Number = number; RemovedVertex = removed; this.oldFaces = (int[])oldFaces.Clone(); this.newFaces = (int[])newFaces.Clone();
                U = u; V = v; Before = before; After = after;
            }
        }
        internal sealed class Request
        {
            readonly F[] positions;
            readonly int[] source, target;
            readonly Step[] steps;
            internal readonly string SourceHash, TargetHash;
            internal F[] Positions => (F[])positions.Clone();
            internal int[] Source => (int[])source.Clone();
            internal int[] Target => (int[])target.Clone();
            internal int StepCount => steps.Length;
            internal Step Operation(int i) => steps[i];
            internal Request(F[] positions, int[] source, int[] target, Step[] steps, string sourceHash, string targetHash)
            {
                Need(positions != null && positions.Length > 0 && positions.Length <= 4096 && source != null && target != null &&
                    source.Length > 0 && target.Length > 0 && source.Length <= 24576 && target.Length <= 24576 &&
                    steps != null && steps.Length <= 2048, "Invalid or oversized trace capture.");
                this.positions = (F[])positions.Clone(); this.source = (int[])source.Clone(); this.target = (int[])target.Clone();
                this.steps = (Step[])steps.Clone(); SourceHash = sourceHash; TargetHash = targetHash;
            }
        }
        internal sealed class StepResult
        {
            internal readonly int Number, OldTriangles, NewTriangles, WorkUsed, CommonCells;
            internal readonly string Before, After;
            internal readonly R SquaredLocal, LocalBound, PrefixSum, PrefixPropagated;
            internal StepResult(int number, int oldCount, int newCount, int work, int cells, string before, string after, R squared, R local, R sum, R propagated)
            { Number = number; OldTriangles = oldCount; NewTriangles = newCount; WorkUsed = work; CommonCells = cells; Before = before; After = after; SquaredLocal = squared; LocalBound = local; PrefixSum = sum; PrefixPropagated = propagated; }
        }
        internal sealed class Certificate
        {
            readonly Request binding;
            readonly StepResult[] rows;
            readonly R[] faceBounds;
            internal readonly bool Accepted;
            internal readonly string Reason;
            internal readonly R SumBound, PropagatedBound;
            internal readonly int WorkUsed, FirstBadStep;
            internal int CertifiedSteps => rows.Length;
            internal StepResult Row(int i) => rows[i];
            internal int FinalFaceCount => faceBounds.Length;
            internal R FinalFaceBound(int i) => faceBounds[i];
            internal bool AppliesTo(Request request) => Accepted && ReferenceEquals(binding, request);
            internal Certificate(object token, Request request, bool accepted, string reason, R sum, R propagated, int work, int firstBad, List<StepResult> rows, List<R> bounds)
            { binding = request; Accepted = accepted && ReferenceEquals(token, authority); Reason = reason; SumBound = Accepted ? sum : R.Zero; PropagatedBound = Accepted ? propagated : R.Zero;
                WorkUsed = work; FirstBadStep = firstBad; this.rows = rows.ToArray(); faceBounds = Accepted ? bounds.ToArray() : Array.Empty<R>(); }
        }
        static void Need(bool test, string reason) { if (!test) throw new Exact.ProofRejectedException(reason); }
        internal static R OutwardRoot(R squared) => OutwardRoot(squared, new Exact.WorkBudget(10000, default));
        static R OutwardRoot(R squared, Exact.WorkBudget work)
        {
            Need(squared.Sign >= 0, "Negative squared distance.");
            BigInteger scale = 1000000000, low = 0, high = 1;
            while (true) { work.Step(); R candidate = new R(high, scale); if (candidate * candidate >= squared) break; high *= 2; }
            while (low < high) { work.Step(); BigInteger middle = (low + high) / 2; R value = new R(middle, scale); if (value * value >= squared) high = middle; else low = middle + 1; }
            return new R(low, scale);
        }
        internal static string StateHash(F[] positions, int[] faces)
        {
            using (var stream = new MemoryStream()) using (var writer = new BinaryWriter(stream, Encoding.UTF8, true)) {
                writer.Write(Encoding.ASCII.GetBytes("OpenSheetState-v1\0")); writer.Write(positions.Length);
                foreach (F p in positions) { writer.Write(p.X); writer.Write(p.Y); writer.Write(p.Z); }
                writer.Write(faces.Length); foreach (int index in faces) writer.Write(index); writer.Flush();
                using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(stream.ToArray())).Replace("-", "").ToLowerInvariant();
            }
        }
        internal static Certificate Certify(Request request, int maximumWork = 10000000, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (maximumWork < 0 || maximumWork > 50000000) throw new ArgumentOutOfRangeException(nameof(maximumWork));
            var work = new Exact.WorkBudget(maximumWork, token); var rows = new List<StepResult>(); var bounds = new List<R>();
            R sum = R.Zero, propagated = R.Zero; int stepNumber = -1;
            try {
                work.Step(); Need(request != null, "Missing immutable trace request.");
                F[] points = request.Positions; int[] faces = request.Source;
                foreach (F p in points) { work.Step(); R.FromFloat(p.X); R.FromFloat(p.Y); R.FromFloat(p.Z); }
                Need(StateHash(points, faces) == request.SourceHash, "Source state authentication failed.");
                Need(StateHash(points, request.Target) == request.TargetHash, "Target state authentication failed.");
                Topology sourceTopology = InspectTopology(faces, points.Length, work);
                for (int i = 0; i < faces.Length; i += 3) {
                    work.Step(); V3 a = V3.From(points[faces[i]]), b = V3.From(points[faces[i + 1]]), c = V3.From(points[faces[i + 2]]);
                    V3 cross = V3.Cross(new V3(b.X-a.X,b.Y-a.Y,b.Z-a.Z), new V3(c.X-a.X,c.Y-a.Y,c.Z-a.Z));
                    Need(V3.Dot(cross,cross).Sign > 0, "Degenerate 3D source triangle.");
                }
                for (int i = 0; i < faces.Length / 3; ++i) bounds.Add(R.Zero);
                for (stepNumber = 0; stepNumber < request.StepCount; ++stepNumber) {
                    int startWork = work.Used; Step op = request.Operation(stepNumber); work.Step();
                    Need(op != null && op.Number == stepNumber, "Missing, skipped or reordered operation number.");
                    Need(StateHash(points, faces) == op.Before, "Stale or reordered operation: before-state mismatch.");
                    int[] old = op.OldFaces, next = op.NewFaces;
                    var remove = new List<int>(); var actual = new List<int>(); var kept = new List<int>(); var keptBounds = new List<R>();
                    for (int i = 0; i < faces.Length / 3; ++i) {
                        work.Step(); bool hit = faces[i * 3] == op.RemovedVertex || faces[i * 3 + 1] == op.RemovedVertex || faces[i * 3 + 2] == op.RemovedVertex;
                        if (hit) { remove.Add(i); actual.AddRange(new[] { faces[i * 3], faces[i * 3 + 1], faces[i * 3 + 2] }); }
                        else { kept.AddRange(new[] { faces[i * 3], faces[i * 3 + 1], faces[i * 3 + 2] }); keptBounds.Add(bounds[i]); }
                    }
                    Need(remove.Count > 0 && actual.SequenceEqual(old), "Removed patch is not the exact complete current vertex star.");
                    var localVertices = new HashSet<int>(old);
                    Need(next.All(v => localVertices.Contains(v) && v != op.RemovedVertex), "Replacement introduces an unrepresented vertex or retains removed vertex.");
                    Topology oldTopology = InspectTopology(old, points.Length, work), newTopology = InspectTopology(next, points.Length, work);
                    Need(oldTopology.Components == 1 && oldTopology.Euler == 1 && oldTopology.BoundaryLoops == 1 &&
                        newTopology.Components == 1 && newTopology.Euler == 1 && newTopology.BoundaryLoops == 1, "Only connected manifold disk stars are supported.");
                    Need(oldTopology.Boundary.SetEquals(newTopology.Boundary), "Changed indexed patch boundary.");
                    kept.AddRange(next); int[] after = kept.ToArray();
                    Need(StateHash(points, after) == op.After, "Operation after-state authentication failed.");
                    Topology afterTopology = InspectTopology(after, points.Length, work);
                    Need(sourceTopology.Boundary.SetEquals(afterTopology.Boundary) && sourceTopology.Components == afterTopology.Components && sourceTopology.Euler == afterTopology.Euler,
                        "Natural boundary or global manifold topology changed.");
                    var local = new Graph.Request(points, old, next, op.U, op.V, 1, float.MaxValue, op.Before, op.After);
                    var proof = Graph.Certify(local, Math.Min(10000000, maximumWork - work.Used), token); work.Step(proof.WorkUsed);
                    Need(proof.Accepted && proof.AppliesTo(local), "Local exact proof rejected: " + proof.Reason);
                    R outward = OutwardRoot(proof.MaximumSquaredDistance, work); sum += outward;
                    R[] oldBounds = remove.Select(i => bounds[i]).ToArray();
                    R[] nextBounds = Propagate(local, proof, oldBounds, work);
                    keptBounds.AddRange(nextBounds); bounds = keptBounds; faces = after;
                    propagated = Max(bounds);
                    rows.Add(new StepResult(stepNumber, old.Length / 3, next.Length / 3, work.Used - startWork, proof.CommonCells, op.Before, op.After,
                        proof.MaximumSquaredDistance, outward, sum, propagated));
                }
                work.Step(); Need(faces.SequenceEqual(request.Target) && StateHash(points, faces) == request.TargetHash, "Missing operations or final state mismatch.");
                token.ThrowIfCancellationRequested();
                return new Certificate(authority, request, true, "Authenticated continuous bidirectional graph-composition bound. Abstract topology and fixed natural boundary preserved. Geometry only; external contact and ambient embedding not certified.", sum, propagated, work.Used, -1, rows, bounds);
            }
            catch (Exact.ProofRejectedException error) {
                token.ThrowIfCancellationRequested();
                return new Certificate(authority, request, false, error.Message, sum, propagated, work.Used, stepNumber, rows, bounds);
            }
        }
        // Proposal aid only. Final replay independently rebuilds the complete bound state.
        internal static R[] PropagateForProposal(Graph.Request request, Graph.Certificate certificate,
            R[] oldBounds, Exact.WorkBudget work)
        {
            Need(oldBounds != null && oldBounds.All(b => b.Sign >= 0), "Invalid proposal predecessor bounds.");
            return Propagate(request, certificate, oldBounds, work);
        }
        internal static int[] SingleDiskBoundary(int[] faces, int vertexCount, Exact.WorkBudget work)
        {
            Topology topology = InspectTopology(faces, vertexCount, work);
            Need(topology.Components == 1 && topology.Euler == 1 && topology.BoundaryLoops == 1,
                "Proposer supports one connected manifold open disk, not holes, closed shells or multiple sheets.");
            return topology.Boundary.SelectMany(e => new[] { e.Item1, e.Item2 }).Distinct().OrderBy(v => v).ToArray();
        }
        static R Max(IEnumerable<R> values) { R result = R.Zero; foreach (R v in values) if (v > result) result = v; return result; }
        sealed class Topology { internal HashSet<(int, int)> Boundary; internal int Components, Euler, BoundaryLoops; }
        static Topology InspectTopology(int[] faces, int vertexCount, Exact.WorkBudget work)
        {
            Need(faces.Length > 0 && faces.Length % 3 == 0, "Missing or incomplete triangle indices.");
            var edges = new Dictionary<(int, int), List<(int, int)>>(); var links = new Dictionary<int, Dictionary<int, HashSet<int>>>();
            var adjacency = new Dictionary<int, HashSet<int>>(); var triangles = new HashSet<string>();
            for (int i = 0; i < faces.Length; i += 3) {
                work.Step(); int[] t = { faces[i], faces[i + 1], faces[i + 2] };
                Need(t.All(v => v >= 0 && v < vertexCount) && t.Distinct().Count() == 3, "Invalid or collapsed triangle index.");
                Need(triangles.Add(string.Join(",", t.OrderBy(v => v))), "Duplicate indexed triangle.");
                for (int j = 0; j < 3; ++j) {
                    work.Step(); int a = t[j], b = t[(j + 1) % 3], c = t[(j + 2) % 3]; var key = a < b ? (a,b) : (b,a);
                    if (!edges.TryGetValue(key, out var list)) edges[key] = list = new List<(int,int)>(); list.Add((a,b));
                    if (!links.TryGetValue(a, out var link)) links[a] = link = new Dictionary<int, HashSet<int>>();
                    Connect(link, b, c); if (!adjacency.TryGetValue(a, out var neighbors)) adjacency[a] = neighbors = new HashSet<int>(); neighbors.Add(b); neighbors.Add(c);
                }
            }
            var boundary = new HashSet<(int,int)>(); var rim = new Dictionary<int, HashSet<int>>();
            foreach (var list in edges.Values) {
                work.Step(); Need(list.Count == 1 || (list.Count == 2 && list[0].Item1 == list[1].Item2 && list[0].Item2 == list[1].Item1), "Nonmanifold edge or inconsistent winding.");
                if (list.Count == 1) { boundary.Add(list[0]); Connect(rim, list[0].Item1, list[0].Item2); }
            }
            foreach (var item in links) {
                work.Step(); var link = item.Value; int ends = link.Count(p => p.Value.Count == 1);
                Need(link.All(p => p.Value.Count == 1 || p.Value.Count == 2) && (ends == 0 || ends == 2) && Components(link, work) == 1,
                    "Nonmanifold or disconnected vertex link.");
                bool isBoundary = rim.ContainsKey(item.Key);
                Need(isBoundary ? (rim[item.Key].Count == 2 && ends == 2) : ends == 0, "Vertex link and boundary disagree.");
            }
            return new Topology { Boundary = boundary, Euler = links.Count - edges.Count + faces.Length / 3,
                Components = Components(adjacency, work), BoundaryLoops = Components(rim, work) };
        }
        static void Connect(Dictionary<int, HashSet<int>> graph, int a, int b)
        { if (!graph.TryGetValue(a, out var x)) graph[a] = x = new HashSet<int>(); if (!graph.TryGetValue(b, out var y)) graph[b] = y = new HashSet<int>(); x.Add(b); y.Add(a); }
        static int Components(Dictionary<int, HashSet<int>> graph, Exact.WorkBudget work)
        {
            var seen = new HashSet<int>(); int count = 0;
            foreach (int start in graph.Keys) if (seen.Add(start)) { ++count; var pending = new Stack<int>(); pending.Push(start);
                while (pending.Count > 0) { work.Step(); foreach (int v in graph[pending.Pop()]) if (seen.Add(v)) pending.Push(v); } }
            return count;
        }
        // Each cell enumerates actual predecessor points, not a lineage-label union. The accepted
        // local proof establishes domain equality, continuity, bijectivity and fixed boundary.
        // For x in new triangle j and old triangle i sharing its projected cell: |x-F_0^-1(x)|
        // <= |x-previous(x)| + oldBound[i]. Taking every closed cell preserves both directions.
        static R[] Propagate(Graph.Request request, Graph.Certificate certificate, R[] oldBounds, Exact.WorkBudget work)
        {
            Need(certificate.AppliesTo(request) && oldBounds.Length == request.OldCount / 3, "Stale local certificate or face-bound state.");
            V3 u = V3.From(request.ProjectionU), v = V3.From(request.ProjectionV), axis = V3.Cross(u,v); R metric = V3.Dot(axis,axis);
            var vertices = new Vertex[request.VertexCount];
            for (int i = 0; i < vertices.Length; ++i) { work.Step(); V3 p = V3.From(request.Position(i)); vertices[i] = new Vertex(new P(V3.Dot(u,p) * request.Orientation,V3.Dot(v,p)),V3.Dot(axis,p)/metric); }
            // Distinct indexed patch vertices must stay distinct in the projection. Together with
            // the helper's conforming contacts/no-overlap, this makes each abstract patch
            // realization an embedded simplicial disk, not merely an equal graph set.
            var used = new HashSet<int>();
            for (int i = 0; i < request.OldCount; ++i) used.Add(request.OldIndex(i));
            for (int i = 0; i < request.NewCount; ++i) used.Add(request.NewIndex(i));
            var projectedIds = new HashSet<(R,R)>();
            foreach (int id in used) { work.Step(); Need(projectedIds.Add((vertices[id].Point.X,vertices[id].Point.Y)), "Distinct patch vertices share an exact projection."); }
            var old = MakeTriangles(request, vertices, true); var next = MakeTriangles(request, vertices, false);
            var result = new R[next.Length]; var coveredOld = new R[old.Length]; var coveredNew = new R[next.Length]; R maximum = R.Zero;
            for (int i = 0; i < old.Length; ++i) for (int j = 0; j < next.Length; ++j) {
                List<P> polygon = Clip(old[i],next[j],work); if (polygon.Count == 0) continue;
                R area = Area(polygon,work); coveredOld[i] += area; coveredNew[j] += area; R squared = R.Zero;
                foreach (P point in polygon) { work.Step(); R delta = old[i].Height(point) - next[j].Height(point); R value = delta * delta * metric; if (value > squared) squared = value; }
                if (squared > maximum) maximum = squared;
                R bound = oldBounds[i] + OutwardRoot(squared,work); if (bound > result[j]) result[j] = bound;
            }
            for (int i = 0; i < old.Length; ++i) { work.Step(); Need(coveredOld[i] == old[i].Area, "Independent common-cell source coverage mismatch."); }
            for (int j = 0; j < next.Length; ++j) { work.Step(); Need(coveredNew[j] == next[j].Area, "Independent common-cell target coverage mismatch."); }
            Need(maximum == certificate.MaximumSquaredDistance, "Independent common-cell distance mismatch.");
            return result;
        }
        readonly struct V3 { internal readonly R X,Y,Z; internal V3(R x,R y,R z){X=x;Y=y;Z=z;}
            internal static V3 From(F f)=>new V3(R.FromFloat(f.X),R.FromFloat(f.Y),R.FromFloat(f.Z));
            internal static V3 Cross(V3 a,V3 b)=>new V3(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
            internal static R Dot(V3 a,V3 b)=>a.X*b.X+a.Y*b.Y+a.Z*b.Z; }
        readonly struct P { internal readonly R X,Y;internal P(R x,R y){X=x;Y=y;} public static P operator +(P a,P b)=>new P(a.X+b.X,a.Y+b.Y);public static P operator -(P a,P b)=>new P(a.X-b.X,a.Y-b.Y);public static P operator *(P a,R r)=>new P(a.X*r,a.Y*r); }
        readonly struct Vertex { internal readonly P Point;internal readonly R Height;internal Vertex(P p,R h){Point=p;Height=h;} }
        sealed class Triangle {internal readonly Vertex A,B,C;internal readonly R Area;internal Triangle(Vertex a,Vertex b,Vertex c){A=a;B=b;C=c;Area=Orient(a.Point,b.Point,c.Point);Need(Area.Sign>0,"Nonpositive independent projected triangle.");}
            internal R Height(P p)=>(Orient(p,B.Point,C.Point)*A.Height+Orient(A.Point,p,C.Point)*B.Height+Orient(A.Point,B.Point,p)*C.Height)/Area;
            internal P Point(int i)=>i==0?A.Point:i==1?B.Point:C.Point; }
        static R Orient(P a,P b,P c)=>(b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
        static Triangle[] MakeTriangles(Graph.Request r,Vertex[] p,bool old){int n=(old?r.OldCount:r.NewCount)/3;var result=new Triangle[n];for(int i=0;i<n;++i){int a=old?r.OldIndex(i*3):r.NewIndex(i*3),b=old?r.OldIndex(i*3+1):r.NewIndex(i*3+1),c=old?r.OldIndex(i*3+2):r.NewIndex(i*3+2);result[i]=new Triangle(p[a],p[b],p[c]);}return result;}
        static List<P> Clip(Triangle subject,Triangle clip,Exact.WorkBudget work){work.Step();var polygon=new List<P>{subject.A.Point,subject.B.Point,subject.C.Point};for(int edge=0;edge<3&&polygon.Count>0;++edge){var next=new List<P>();P a=clip.Point(edge),b=clip.Point((edge+1)%3),previous=polygon[polygon.Count-1];R before=Orient(a,b,previous);foreach(P current in polygon){work.Step();R after=Orient(a,b,current);if((before.Sign>=0)!=(after.Sign>=0))next.Add(previous+(current-previous)*(before/(before-after)));if(after.Sign>=0)next.Add(current);previous=current;before=after;}Need(next.Count<=16,"Independent clipping vertex budget exhausted.");polygon=next;}return polygon;}
        static R Area(List<P> p,Exact.WorkBudget work){R area=R.Zero;for(int i=1;i+1<p.Count;++i){work.Step();area+=Orient(p[0],p[i],p[i+1]);}Need(area.Sign>=0,"Independent clipping orientation mismatch.");return area;}
    }
}
