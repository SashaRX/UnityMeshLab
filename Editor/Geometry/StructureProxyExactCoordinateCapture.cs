using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using E = SashaRX.UnityMeshLab.StructureProxyExactGeometry;
using R = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
using F = SashaRX.UnityMeshLab.StructureProxyLocalGraphCertificate.Float3;
using T = SashaRX.UnityMeshLab.StructureProxyOpenSheetTraceCertificate;
namespace SashaRX.UnityMeshLab
{
    /// <summary>Explicit bounded geometry-only quotient, never a render-mesh weld. The caller
    /// must identify a single intended sheet; this helper authenticates captured data and
    /// validates the quotient, but cannot infer authored sheet identity from coincidence.
    /// IEEE float32 bits must match, including zero sign. Mixed signed-zero aliases reject.
    /// Exact corner support is identical; original indexed topology is NOT claimed identical.</summary>
    internal static class StructureProxyExactCoordinateCapture
    {
        static readonly object authority = new object();
        internal enum Policy { PreserveIndexedVertices, GeometryOnlyExactCoordinates }
        internal sealed class Request
        {
            readonly F[] points;
            readonly int[] faces, originalIds, faceIds, owners, materials;
            internal F[] Points => (F[])points.Clone();
            internal int[] Faces => (int[])faces.Clone();
            internal int[] OriginalIds => (int[])originalIds.Clone();
            internal int[] FaceIds => (int[])faceIds.Clone();
            internal int[] Owners => (int[])owners.Clone();
            internal int[] Materials => (int[])materials.Clone();
            internal readonly int Owner, Material;
            internal readonly string Domain;
            // Binds only core geometry, owner/material numbers, selected source IDs and domain.
            // NOT a hash of the complete donor, Unity resources, owner identity or local-face IDs.
            internal readonly string SourceHash;
            internal readonly Policy RequiredPolicy;
            internal Request(F[] points, int[] faces, int[] originalIds, int[] faceIds, int[] owners, int[] materials,
                int owner, int material, string explicitlyBoundedSingleSheetDomain, Policy policy)
            {
                if (points == null || faces == null || points.Length > 4096 || faces.Length > 24576 ||
                    originalIds == null || faceIds == null || owners == null || materials == null ||
                    originalIds.Length > 4096 || faceIds.Length > 8192 || owners.Length > 8192 || materials.Length > 8192 ||
                    explicitlyBoundedSingleSheetDomain != null && explicitlyBoundedSingleSheetDomain.Length > 4096)
                    throw new ArgumentException("Missing or oversized exact-coordinate capture.");
                this.points = (F[])points.Clone(); this.faces = (int[])faces.Clone(); this.originalIds = (int[])originalIds.Clone();
                this.faceIds = (int[])faceIds.Clone(); this.owners = (int[])owners.Clone(); this.materials = (int[])materials.Clone();
                Owner = owner; Material = material; Domain = explicitlyBoundedSingleSheetDomain; RequiredPolicy = policy;
                SourceHash = Hash(writer => {
                    writer.Write("ExactCoordinateSource-v1"); writer.Write((int)policy); writer.Write(owner); writer.Write(material); writer.Write(Domain ?? "");
                    WritePoints(writer, Points); WriteInts(writer, Faces); WriteInts(writer, OriginalIds); WriteInts(writer, FaceIds); WriteInts(writer, Owners); WriteInts(writer, Materials);
                });
            }
        }
        internal sealed class Result
        {
            readonly Request binding;
            readonly F[] points;
            readonly int[] faces, originalToCanonical, faceIds, originalIds;
            readonly int[][] groups;
            internal readonly bool Accepted;
            internal readonly string Reason, SourceHash, CanonicalHash, MappingHash;
            internal readonly int WorkUsed;
            internal F[] Positions => (F[])points.Clone();
            internal int[] Indices => (int[])faces.Clone();
            internal int[] SourceFaceIds => (int[])faceIds.Clone();
            internal int[] OriginalVertexIds => (int[])originalIds.Clone();
            internal int[] OriginalToCanonical => (int[])originalToCanonical.Clone();
            internal int[][] CanonicalToOriginal => groups.Select(g => (int[])g.Clone()).ToArray();
            internal bool AppliesTo(Request request) => Accepted && ReferenceEquals(binding, request);
            internal Result(object key, Request request, string failure, F[] points, int[] faces, int[] mapping, List<List<int>> groups, E.WorkBudget work)
            {
                binding = request; Accepted = ReferenceEquals(key, authority) && failure == null; Reason = failure ?? "Exact float32 corner support retained; connected embedded manifold disk quotient. Geometry only. Original indexed topology and UV/texture equivalence not claimed.";
                this.points = Accepted ? (F[])points.Clone() : Array.Empty<F>(); this.faces = Accepted ? (int[])faces.Clone() : Array.Empty<int>();
                originalToCanonical = Accepted ? (int[])mapping.Clone() : Array.Empty<int>(); this.groups = Accepted ? groups.Select(g => g.ToArray()).ToArray() : Array.Empty<int[]>();
                faceIds = Accepted ? (int[])request.FaceIds.Clone() : Array.Empty<int>(); originalIds = Accepted ? (int[])request.OriginalIds.Clone() : Array.Empty<int>();
                SourceHash = request?.SourceHash; WorkUsed = work.Used;
                CanonicalHash = Accepted ? T.StateHash(this.points, this.faces) : null;
                MappingHash = Accepted ? Hash(writer => { writer.Write("ExactCoordinateMapping-v1"); WriteInts(writer, originalIds); WriteInts(writer, originalToCanonical); foreach (var g in this.groups) WriteInts(writer, g); WriteInts(writer, faceIds); }) : null;
            }
        }
        internal static Result Capture(Request request, int maximumWork = 10000000, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (maximumWork < 0 || maximumWork > 50000000) throw new ArgumentOutOfRangeException(nameof(maximumWork));
            var work = new E.WorkBudget(maximumWork, token);
            try {
                work.Step(); Need(request != null, "Missing capture request.");
                Need(request.RequiredPolicy == Policy.GeometryOnlyExactCoordinates, "Explicit GeometryOnlyExactCoordinates policy required.");
                Need(!string.IsNullOrWhiteSpace(request.Domain), "Explicit bounded single-sheet domain required; sheet identity cannot be inferred.");
                F[] p = request.Points; int[] f = request.Faces, originalIds = request.OriginalIds, faceIds = request.FaceIds, owners = request.Owners, materials = request.Materials; int count = f.Length / 3;
                Need(p.Length > 0 && f.Length > 0 && f.Length % 3 == 0 && originalIds.Length == p.Length &&
                    faceIds.Length == count && owners.Length == count && materials.Length == count,
                    "Unsupported triangle index semantics or provenance lengths.");
                Need(request.Owner >= 0 && request.Material >= 0 && originalIds.All(i => i >= 0) && originalIds.Distinct().Count() == p.Length &&
                    faceIds.All(i => i >= 0) && faceIds.Distinct().Count() == count, "Source IDs must be nonnegative and unique.");
                Need(owners.All(i => i == request.Owner) && materials.All(i => i == request.Material), "Foreign owner or material in explicit source domain.");
                var lookup = new Dictionary<(int, int, int), int>(); var zeroLookup = new Dictionary<(int, int, int), (int, int, int)>();
                var points = new List<F>(); var groups = new List<List<int>>(); var map = new int[p.Length];
                for (int i = 0; i < p.Length; ++i) {
                    work.Step(); R.FromFloat(p[i].X); R.FromFloat(p[i].Y); R.FromFloat(p[i].Z);
                    var key = Key(p[i]); var zeroKey = (Zero(key.Item1), Zero(key.Item2), Zero(key.Item3));
                    if (zeroLookup.TryGetValue(zeroKey, out var previous)) Need(previous == key, "Mixed signed-zero aliases are unsupported; donor bits remain unmodified.");
                    else zeroLookup.Add(zeroKey, key);
                    if (!lookup.TryGetValue(key, out int canonical)) { canonical = points.Count; points.Add(p[i]); groups.Add(new List<int>()); lookup.Add(key, canonical); }
                    map[i] = canonical; groups[canonical].Add(originalIds[i]);
                }
                var indices = new int[f.Length]; var used = new HashSet<int>();
                for (int i = 0; i < f.Length; ++i) {
                    work.Step(); Need((uint)f[i] < (uint)p.Length, "Source triangle index out of range."); used.Add(f[i]); indices[i] = map[f[i]];
                    Need(Key(points[indices[i]]) == Key(p[f[i]]), "Changed source corner float32 bits.");
                }
                Need(used.Count == p.Length, "Unreferenced vertices are outside the bounded face domain.");
                F[] canonicalPoints = points.ToArray(); string state = T.StateHash(canonicalPoints, indices);
                var trace = new T.Request(canonicalPoints, indices, indices, Array.Empty<T.Step>(), state, state);
                var proof = T.Certify(trace, maximumWork - work.Used, token); work.Step(proof.WorkUsed);
                Need(proof.Accepted && proof.AppliesTo(trace), "Invalid quotient topology: " + proof.Reason);
                RequireConnectedDisk(indices, canonicalPoints.Length, work);
                ValidateEmbeddedSupport(canonicalPoints, indices, work);
                token.ThrowIfCancellationRequested(); return new Result(authority, request, null, canonicalPoints, indices, map, groups, work);
            }
            catch (E.ProofRejectedException error) { token.ThrowIfCancellationRequested(); return new Result(authority, request, error.Message, null, null, null, null, work); }
        }
        static void Need(bool valid, string message) { if (!valid) throw new E.ProofRejectedException(message); }
        static int Zero(int bits) => (bits & int.MaxValue) == 0 ? 0 : bits;
        static int Bits(float value) => BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
        static (int, int, int) Key(F p) => (Bits(p.X), Bits(p.Y), Bits(p.Z));
        static void WritePoints(BinaryWriter writer, F[] points) { writer.Write(points.Length); foreach (var p in points) { writer.Write(p.X); writer.Write(p.Y); writer.Write(p.Z); } }
        static void WriteInts(BinaryWriter writer, int[] values) { writer.Write(values.Length); foreach (int i in values) writer.Write(i); }
        static string Hash(Action<BinaryWriter> write) { using (var stream = new MemoryStream()) { using (var writer = new BinaryWriter(stream, Encoding.UTF8, true)) write(writer); using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-", "").ToLowerInvariant(); } }
        static void RequireConnectedDisk(int[] faces, int count, E.WorkBudget work)
        {
            var adjacency = new List<int>[count]; for (int i = 0; i < count; ++i) adjacency[i] = new List<int>();
            var edges = new HashSet<(int, int)>();
            for (int i = 0; i < faces.Length; i += 3) for (int k = 0; k < 3; ++k) { work.Step(); int a = faces[i+k], b = faces[i+(k+1)%3]; adjacency[a].Add(b); adjacency[b].Add(a); edges.Add(a < b ? (a,b) : (b,a)); }
            var seen = new HashSet<int>(); var pending = new Stack<int>(); pending.Push(0); seen.Add(0);
            while (pending.Count > 0) { work.Step(); foreach (int n in adjacency[pending.Pop()]) if (seen.Add(n)) pending.Push(n); }
            Need(seen.Count == count && count - edges.Count + faces.Length / 3 == 1, "Explicit source domain must produce one connected manifold disk.");
        }
        readonly struct V
        {
            internal readonly R X,Y,Z;
            internal V(R x,R y,R z) { X=x;Y=y;Z=z; }
            internal static V From(F p) => new V(R.FromFloat(p.X),R.FromFloat(p.Y),R.FromFloat(p.Z));
            internal static V Cross(V a,V b) => new V(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
            internal static R Dot(V a,V b) => a.X*b.X+a.Y*b.Y+a.Z*b.Z;
            internal static bool Same(V a,V b) => a.X==b.X&&a.Y==b.Y&&a.Z==b.Z;
            public static V operator +(V a,V b) => new V(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
            public static V operator -(V a,V b) => new V(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
            public static V operator *(V a,R r) => new V(a.X*r,a.Y*r,a.Z*r);
        }
        sealed class Triangle
        {
            internal readonly int[] Ids;
            internal readonly V[] P;
            internal readonly V Normal;
            internal readonly float[] Min,Max;
            internal Triangle(F[] points,int[] indices,int offset) {
                Ids = new[]{indices[offset],indices[offset+1],indices[offset+2]}; P=Ids.Select(i=>V.From(points[i])).ToArray(); Normal=V.Cross(P[1]-P[0],P[2]-P[0]);
                Min=new[]{Ids.Min(i=>points[i].X),Ids.Min(i=>points[i].Y),Ids.Min(i=>points[i].Z)};
                Max=new[]{Ids.Max(i=>points[i].X),Ids.Max(i=>points[i].Y),Ids.Max(i=>points[i].Z)};
            }
            internal bool Contains(V point) => V.Dot(Normal,point-P[0]).IsZero && Enumerable.Range(0,3).All(i=>V.Dot(Normal,V.Cross(P[(i+1)%3]-P[i],point-P[i])).Sign>=0);
        }
        static void ValidateEmbeddedSupport(F[] p,int[] f,E.WorkBudget work)
        {
            var triangles=new Triangle[f.Length/3];for(int i=0;i<triangles.Length;++i){work.Step();triangles[i]=new Triangle(p,f,i*3);}
            for(int i=0;i<triangles.Length;++i)for(int j=i+1;j<triangles.Length;++j){
                work.Step();Triangle a=triangles[i],b=triangles[j];if(Enumerable.Range(0,3).Any(k=>a.Max[k]<b.Min[k]||b.Max[k]<a.Min[k]))continue;
                var common=a.Ids.Intersect(b.Ids).Select(id=>V.From(p[id])).ToArray();
                Action<V> contact=point=>{work.Step();Need(common.Length==1?V.Same(point,common[0]):common.Length==2&&OnSegment(point,common[0],common[1]),"Ambiguous cross-layer overlap or nonconforming geometric contact in bounded domain.");};
                bool coplanar=b.P.All(v=>V.Dot(a.Normal,v-a.P[0]).IsZero);
                if(coplanar){
                    foreach(var v in a.P){work.Step();if(b.Contains(v))contact(v);}foreach(var v in b.P){work.Step();if(a.Contains(v))contact(v);}
                    for(int e=0;e<3;++e)for(int g=0;g<3;++g){work.Step();V av=a.P[e],ad=a.P[(e+1)%3]-av,bv=b.P[g],bd=b.P[(g+1)%3]-bv;R denominator=V.Dot(a.Normal,V.Cross(ad,bd));
                        if(denominator.IsZero)continue;R t=V.Dot(a.Normal,V.Cross(bv-av,bd))/denominator,u=V.Dot(a.Normal,V.Cross(bv-av,ad))/denominator;
                        if(t.Sign>=0&&t<=R.One&&u.Sign>=0&&u<=R.One)contact(av+ad*t);
                    }
                }else{IntersectEdges(a,b,contact,work);IntersectEdges(b,a,contact,work);}
            }
        }
        static bool OnSegment(V p,V a,V b) { V d=b-a,q=p-a,c=V.Cross(d,q);R t=V.Dot(d,q),length=V.Dot(d,d);return V.Dot(c,c).IsZero&&t.Sign>=0&&t<=length; }
        static void IntersectEdges(Triangle a,Triangle b,Action<V> contact,E.WorkBudget work)
        {
            for(int i=0;i<3;++i){work.Step();V x=a.P[i],y=a.P[(i+1)%3];R dx=V.Dot(b.Normal,x-b.P[0]),dy=V.Dot(b.Normal,y-b.P[0]);
                if(dx.IsZero&&b.Contains(x))contact(x);if(dy.IsZero&&b.Contains(y))contact(y);
                if(dx.Sign*dy.Sign<0){V hit=x+(y-x)*(dx/(dx-dy));if(b.Contains(hit))contact(hit);}
                // An edge lying in the other plane may cross the other triangle with both endpoints outside.
                if(dx.IsZero&&dy.IsZero)for(int k=0;k<3;++k){work.Step();V v=b.P[k],d=b.P[(k+1)%3]-v,ad=y-x;R den=V.Dot(b.Normal,V.Cross(ad,d));if(den.IsZero)continue;
                    R t=V.Dot(b.Normal,V.Cross(v-x,d))/den,u=V.Dot(b.Normal,V.Cross(v-x,ad))/den;if(t.Sign>=0&&t<=R.One&&u.Sign>=0&&u<=R.One)contact(x+ad*t);}
            }
        }
    }
}
