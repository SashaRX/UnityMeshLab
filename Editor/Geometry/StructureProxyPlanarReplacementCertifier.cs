using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Guarded = SashaRX.UnityMeshLab.StructureProxyNativeSurfaceSimplifier;
using Source = SashaRX.UnityMeshLab.StructureProxySourceComponents;
using Exact = SashaRX.UnityMeshLab.StructureProxyExactGeometry;
using R = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Exact, finite, oriented planar support equivalence for detached geometry.
    /// No tolerance, fitted plane, area-only heuristic, sampled distance or native QEM claim.
    /// The captured owner/node/material and geometric normal are certified; absent UVs and
    /// authored corner normals are not supplied by this geometry-only contract. Bake donors
    /// must remain retained. Mixed/unknown material domains and ambiguous sheets fail closed.</summary>
    internal sealed class StructureProxyPlanarReplacementCertifier : Guarded.IReplacementCertifier, Guarded.IAssemblyCertifier
    {
        internal enum PayloadScope { CapturedGeometryProvenanceAndMaterial, UvInterpolation, AuthoredCornerNormals, CompleteRenderMesh }
        internal readonly PayloadScope RequestedPayload;
        readonly int maximumFaces, maximumAssemblyFaces, maximumWork;
        internal StructureProxyPlanarReplacementCertifier(PayloadScope requiredPayload, int maximumFaces = 4096, int maximumWork = 2000000,
            int maximumAssemblyFaces = 20000)
        {
            if (maximumFaces < 1 || maximumFaces > 4096 || maximumWork < 0 || maximumAssemblyFaces < 1 || maximumAssemblyFaces > 200000)
                throw new ArgumentException("Invalid bounded planar proof settings.");
            RequestedPayload = requiredPayload; this.maximumFaces = maximumFaces; this.maximumWork = maximumWork; this.maximumAssemblyFaces = maximumAssemblyFaces;
        }

        public Guarded.Certificate Certify(Guarded.ReplacementRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var work = new Exact.WorkBudget(maximumWork, token);
            try {
                CheckPayload(); CheckRequest(request, work);
                if (Guarded.TryExactSourceIds(request.Inventory.Source, request.Component, request.GlobalIndices, out _))
                    { token.ThrowIfCancellationRequested(); return Local(request, Guarded.Gate.ExactSourceUnchanged, "Exact oriented source-index multiset unchanged. Geometry-only: absent UVs/authored normals are NOT certified."); }
                Prove(request, work);
                token.ThrowIfCancellationRequested();
                return Local(request, Guarded.Gate.Certified, "Exact float32 planar support, winding, multiplicity and captured owner/material domain preserved; zero geometric displacement. Geometry-only: absent UVs/authored normals are NOT certified. Work=" + work.Used);
            }
            catch (Exact.ProofRejectedException error) {
                token.ThrowIfCancellationRequested();
                return Local(request, Guarded.Gate.Rejected, error.Message);
            }
        }

        public Guarded.AssemblyCertificate Certify(Guarded.AssemblyRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var work = new Exact.WorkBudget(maximumWork, token);
            try {
                CheckPayload(); Need(request != null && request.Inventory != null, "Missing assembly capture.");
                Need(request.Inventory.Source.FaceCount <= maximumAssemblyFaces, "Assembly face budget exhausted.");
                ValidateInventoryPartition(request.Inventory, work);
                Need(request.Components.Count == request.Inventory.Components.Count, "Incomplete assembly domains.");
                var seen = new HashSet<Source.Component>();
                foreach (var result in request.Components) {
                    work.Step();
                    Need(result != null && seen.Add(result.Component), "Duplicate or missing assembly domain.");
                    Need(result.GlobalIndices.Count > 0 && result.GlobalIndices.Count % 3 == 0 && result.GlobalIndices.Count / 3 <= maximumFaces,
                        "Assembly proposal face budget exhausted before cloning.");
                    var replacement = new Guarded.ReplacementRequest(request.Inventory, result.Component, result.GlobalIndices.ToArray());
                    CheckRequest(replacement, work);
                    bool unchanged = Guarded.TryExactSourceIds(request.Inventory.Source, result.Component, result.GlobalIndices, out _);
                    Need(unchanged || result.Disposition == StructureProxyCoverageLedger.Disposition.NativeReplacement,
                        "RAW domain does not equal its source.");
                    if (!unchanged) Prove(replacement, work);
                }
                token.ThrowIfCancellationRequested();
                // Each owner-labelled oriented closed support is exactly unchanged, including
                // every boundary point. Therefore S_i intersect S_j and S_i intersect any RAW
                // neighbour are identical sets, and complements (holes/mouths) are identical.
                // This implication is about loci, not triangle IDs or counts of contact pairs.
                return Assembly(request, Guarded.Gate.Certified, "Every final domain re-proved or exact RAW: source-relative contact/intersection loci, holes and mouths unchanged by set equality. Geometry-only: absent UVs/authored normals are NOT certified. Work=" + work.Used);
            }
            catch (Exact.ProofRejectedException error) {
                token.ThrowIfCancellationRequested();
                return Assembly(request, Guarded.Gate.Rejected, error.Message);
            }
        }

        static Guarded.Certificate Local(Guarded.ReplacementRequest request, Guarded.Gate gate, string reason) =>
            new Guarded.Certificate(request, gate, gate, gate, gate, reason);
        static Guarded.AssemblyCertificate Assembly(Guarded.AssemblyRequest request, Guarded.Gate gate, string reason) =>
            new Guarded.AssemblyCertificate(request, gate, gate, gate, reason);
        static void Need(bool condition, string reason) { if (!condition) throw new Exact.ProofRejectedException(reason); }

        void CheckPayload() => Need(RequestedPayload == PayloadScope.CapturedGeometryProvenanceAndMaterial,
            "Requested attribute payload absent: UV/authored-normal/full-render equivalence is unavailable.");

        static void ValidateInventoryPartition(Source.Inventory inventory, Exact.WorkBudget work)
        {
            var source = inventory.Source;
            Need(inventory.FaceComponents.Count == source.FaceCount && inventory.PositionSlots.Count == source.VertexCount &&
                inventory.RequiredLocks.Count == source.VertexCount, "Malformed inventory evidence lengths.");
            Need(inventory.Components.Count <= source.FaceCount, "Inventory has more domains than source faces.");
            var seen = new bool[source.FaceCount]; int admitted = 0;
            for (int index = 0; index < inventory.Components.Count; ++index) {
                work.Step(); var component = inventory.Components[index];
                Need(component != null && component.Faces.Count > 0 && component.Faces.Count <= source.FaceCount, "Invalid inventory domain.");
                foreach (int face in component.Faces) {
                    work.Step();
                    Need((uint)face < (uint)source.FaceCount, "Foreign face outside source capture.");
                    Need(!seen[face], "Duplicate source face in inventory partition.");
                    Need(inventory.FaceComponents[face] == index && source.Owner(face) == component.OwnerId && source.Node(face) == component.NodeId,
                        "Foreign owner/node or incorrect source-face component membership.");
                    seen[face] = true; ++admitted;
                }
            }
            Need(admitted == source.FaceCount, "Omitted source faces in inventory partition.");
        }
        void CheckRequest(Guarded.ReplacementRequest request, Exact.WorkBudget work)
        {
            Need(request != null && request.Inventory != null && request.Component != null, "Missing immutable request.");
            Need(request.Inventory.Components.Count <= maximumAssemblyFaces, "Inventory domain budget exhausted.");
            bool member = false;
            foreach (var component in request.Inventory.Components) { work.Step(); member |= ReferenceEquals(component, request.Component); }
            Need(member, "Foreign component capture.");
            Need(request.Inventory.RequiredLocks.Count == request.Inventory.Source.VertexCount, "Malformed source lock evidence.");
            Need(request.Component.Faces.Count > 0 && request.Component.Faces.Count <= maximumFaces, "Component face budget exhausted.");
            foreach (int face in request.Component.Faces) {
                work.Step(); var source = request.Inventory.Source;
                Need((uint)face < (uint)source.FaceCount, "Foreign source face.");
                Need(source.Owner(face) == request.Component.OwnerId && source.Node(face) == request.Component.NodeId, "Foreign source owner/node domain.");
            }
            Need(request.GlobalIndices.Count > 0 && request.GlobalIndices.Count % 3 == 0 &&
                request.GlobalIndices.Count / 3 <= maximumFaces, "Proposal face budget exhausted or invalid index count.");
        }

        void Prove(Guarded.ReplacementRequest request, Exact.WorkBudget work)
        {
            var source = request.Inventory.Source; var component = request.Component;
            var vertices = new HashSet<int>(); var sourceIndices = new List<int>();
            int material = source.Material(component.Faces[0]);
            Need(material >= 0, "Unknown material domain; attribute proof unavailable.");
            foreach (int face in component.Faces) {
                work.Step();
                Need(source.Owner(face) == component.OwnerId && source.Node(face) == component.NodeId && source.Material(face) == material,
                    "Mixed owner/node/material domain; attribute proof unavailable.");
                for (int k = 0; k < 3; ++k) { int v = source.Vertex(face * 3 + k); vertices.Add(v); sourceIndices.Add(v); }
            }
            foreach (int v in request.GlobalIndices) { work.Step(); Need(vertices.Contains(v), "Proposal vertex outside its source ownership domain."); }
            PreserveRequiredStars(request, sourceIndices, work);
            var points = new Dictionary<int, V>();
            foreach (int v in vertices) { work.Step(); var p = source.Position(v); points.Add(v, new V(R.FromFloat(p.x), R.FromFloat(p.y), R.FromFloat(p.z))); }
            V origin = points[sourceIndices[0]];
            V normal = Cross(points[sourceIndices[1]] - origin, points[sourceIndices[2]] - origin);
            Need(!normal.X.IsZero || !normal.Y.IsZero || !normal.Z.IsZero, "Degenerate source face.");
            // Dropping any nonzero normal coordinate is a one-to-one affine map on this plane.
            // We never rotate/normalize/round vertices, including non-axis-aligned float32 data.
            int drop = !normal.Z.IsZero ? 2 : !normal.Y.IsZero ? 1 : 0;
            foreach (var p in points.Values) { work.Step(); Need(Dot(normal, p - origin).IsZero, "Nonplanar float32 source domain."); }
            R firstOrientation = Orient(Project(points[sourceIndices[0]], drop), Project(points[sourceIndices[1]], drop), Project(points[sourceIndices[2]], drop));
            int sign = firstOrientation.Sign;
            var projected = points.ToDictionary(p => p.Key, p => { var q = Project(p.Value, drop); return sign > 0 ? q : new P(-q.X, q.Y); });
            var from = Triangles(sourceIndices, projected, work);
            var to = Triangles(request.GlobalIndices, projected, work);
            NoOverlap(from, work, "Source has overlapping sheets or multiplicity greater than one.");
            NoOverlap(to, work, "Proposal has overlapping sheets or multiplicity greater than one.");
            var coveredFrom = new R[from.Count]; var coveredTo = new R[to.Count];
            for (int i = 0; i < from.Count; ++i) for (int j = 0; j < to.Count; ++j) {
                R area = IntersectionArea2(from[i], to[j], work);
                coveredFrom[i] += area; coveredTo[j] += area;
            }
            for (int i = 0; i < from.Count; ++i) { work.Step(); Need(coveredFrom[i] == from[i].Area2, "Proposal misses finite source support (hole, notch, boundary or shifted footprint)."); }
            for (int i = 0; i < to.Count; ++i) { work.Step(); Need(coveredTo[i] == to[i].Area2, "Proposal adds unsupported finite surface (hole fill, bridge or shifted footprint)."); }
            // Disjoint interiors + per-triangle exact coverage => equality almost everywhere.
            // Finite unions of nondegenerate closed triangles are regular closed sets, so this
            // implies equality at EVERY point, including edges and vertices. Winding makes the
            // oriented normal identical and the sheet multiplicity exactly one on each domain.
        }

        static void PreserveRequiredStars(Guarded.ReplacementRequest request, List<int> original, Exact.WorkBudget work)
        {
            var used = new HashSet<int>(request.GlobalIndices);
            var triangles = new HashSet<(int, int, int)>();
            for (int i = 0; i < request.GlobalIndices.Count; i += 3) { work.Step(); triangles.Add(Key(request.GlobalIndices[i], request.GlobalIndices[i + 1], request.GlobalIndices[i + 2])); }
            for (int i = 0; i < original.Count; i += 3) {
                work.Step(); bool all = true;
                for (int k = 0; k < 3; ++k) {
                    int v = original[i + k]; bool locked = (request.Inventory.RequiredLocks[v] & MeshoptNative.VertexLock) != 0;
                    Need(!locked || used.Contains(v), "Required source contact anchor lost."); all &= locked;
                }
                Need(!all || triangles.Contains(Key(original[i], original[i + 1], original[i + 2])), "Required source contact star changed.");
            }
        }
        static (int, int, int) Key(int a, int b, int c) => a <= b && a <= c ? (a, b, c) : b <= c ? (b, c, a) : (c, a, b);
        readonly struct V
        {
            internal readonly R X, Y, Z;
            internal V(R x, R y, R z) { X = x; Y = y; Z = z; }
            public static V operator -(V a, V b) => new V(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        }
        readonly struct P
        {
            internal readonly R X, Y;
            internal P(R x, R y) { X = x; Y = y; }
            public static P operator +(P a, P b) => new P(a.X + b.X, a.Y + b.Y);
            public static P operator -(P a, P b) => new P(a.X - b.X, a.Y - b.Y);
            public static P operator *(P a, R t) => new P(a.X * t, a.Y * t);
        }
        sealed class Triangle
        {
            internal readonly P[] Points;
            internal readonly R Area2, MinX, MaxX, MinY, MaxY;
            internal Triangle(P a, P b, P c) {
                Points = new[] { a, b, c }; Area2 = Orient(a, b, c);
                Need(Area2.Sign > 0, "Degenerate or flipped geometric normal/winding.");
                MinX = Min(a.X, Min(b.X, c.X)); MaxX = Max(a.X, Max(b.X, c.X));
                MinY = Min(a.Y, Min(b.Y, c.Y)); MaxY = Max(a.Y, Max(b.Y, c.Y));
            }
        }
        static V Cross(V a, V b) => new V(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        static R Dot(V a, V b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        static P Project(V a, int drop) => drop == 2 ? new P(a.X, a.Y) : drop == 1 ? new P(a.X, a.Z) : new P(a.Y, a.Z);
        static R Orient(P a, P b, P c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        static R Min(R a, R b) => a < b ? a : b;
        static R Max(R a, R b) => a > b ? a : b;
        static List<Triangle> Triangles(IReadOnlyList<int> indices, Dictionary<int, P> points, Exact.WorkBudget work)
        {
            var result = new List<Triangle>();
            for (int i = 0; i < indices.Count; i += 3) { work.Step(); result.Add(new Triangle(points[indices[i]], points[indices[i + 1]], points[indices[i + 2]])); }
            return result;
        }
        static void NoOverlap(List<Triangle> triangles, Exact.WorkBudget work, string reason)
        {
            for (int i = 0; i < triangles.Count; ++i) for (int j = i + 1; j < triangles.Count; ++j)
                Need(IntersectionArea2(triangles[i], triangles[j], work).IsZero, reason);
        }
        static R IntersectionArea2(Triangle subject, Triangle clip, Exact.WorkBudget work)
        {
            work.Step();
            if (subject.MaxX <= clip.MinX || clip.MaxX <= subject.MinX || subject.MaxY <= clip.MinY || clip.MaxY <= subject.MinY) return R.Zero;
            var polygon = new List<P>(subject.Points);
            for (int edge = 0; edge < 3 && polygon.Count != 0; ++edge) {
                P a = clip.Points[edge], b = clip.Points[(edge + 1) % 3];
                var next = new List<P>(); P previous = polygon[polygon.Count - 1]; R before = Orient(a, b, previous);
                foreach (P current in polygon) {
                    work.Step(); R after = Orient(a, b, current);
                    if ((before.Sign >= 0) != (after.Sign >= 0)) next.Add(previous + (current - previous) * (before / (before - after)));
                    if (after.Sign >= 0) next.Add(current);
                    previous = current; before = after;
                }
                Need(next.Count <= 12, "Convex clipping vertex budget exhausted."); polygon = next;
            }
            R area = R.Zero;
            for (int i = 1; i + 1 < polygon.Count; ++i) { work.Step(); area += Orient(polygon[0], polygon[i], polygon[i + 1]); }
            Need(area.Sign >= 0, "Unexpected exact clipping orientation."); return area;
        }
    }
}




