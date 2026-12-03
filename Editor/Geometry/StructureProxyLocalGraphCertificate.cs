using System;
using System.Collections.Generic;
using System.Threading;
using Exact = SashaRX.UnityMeshLab.StructureProxyExactGeometry;
using R = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Detached finite open-sheet graph proof. No acceptance/apply/native integration.
    /// Captured float32 coordinates are exact. No UV, normal, material, thickness, visibility,
    /// external-contact or entire-lineage claim. The source provenance label is not authenticated.</summary>
    internal static class StructureProxyLocalGraphCertificate
    {
        static readonly object proofAuthority = new object();
        internal enum Capability { LocalOpenSheetGeometryOnly, CompleteRenderMesh, SolidThickness }
        internal readonly struct Float3
        {
            internal readonly float X, Y, Z;
            internal Float3(float x, float y, float z) { X = x; Y = y; Z = z; }
        }
        internal sealed class Request
        {
            // Never return mutable arrays. Identity binds both captures, the projection and policy.
            readonly Float3[] positions;
            readonly int[] oldIndices, newIndices;
            internal readonly Float3 ProjectionU, ProjectionV;
            internal readonly float AllowedDistance;
            internal readonly int Orientation;
            internal readonly Capability RequiredCapability;
            internal readonly string SourceProvenance, ProposalProvenance;
            internal int VertexCount => positions.Length;
            internal int OldCount => oldIndices.Length;
            internal int NewCount => newIndices.Length;
            internal Float3 Position(int index) => positions[index];
            internal int OldIndex(int index) => oldIndices[index];
            internal int NewIndex(int index) => newIndices[index];
            internal Request(Float3[] vertices, int[] oldFaces, int[] newFaces, Float3 projectionU,
                Float3 projectionV, int orientation, float allowedDistance, string sourceProvenance,
                string proposalProvenance, Capability requiredCapability = Capability.LocalOpenSheetGeometryOnly)
            {
                // Hard caps before copying: this is a bounded local primitive, not a whole-mesh API.
                if (vertices == null || vertices.Length == 0 || vertices.Length > 4096 ||
                    oldFaces == null || oldFaces.Length == 0 || oldFaces.Length > 1536 || oldFaces.Length % 3 != 0 ||
                    newFaces == null || newFaces.Length == 0 || newFaces.Length > 1536 || newFaces.Length % 3 != 0)
                    throw new ArgumentException("Invalid or oversized local capture.");
                if (string.IsNullOrEmpty(sourceProvenance) || sourceProvenance.Length > 4096 ||
                    string.IsNullOrEmpty(proposalProvenance) || proposalProvenance.Length > 4096)
                    throw new ArgumentException("Missing or oversized capture provenance.");
                positions = (Float3[])vertices.Clone(); oldIndices = (int[])oldFaces.Clone(); newIndices = (int[])newFaces.Clone();
                ProjectionU = projectionU; ProjectionV = projectionV; Orientation = orientation;
                AllowedDistance = allowedDistance; SourceProvenance = sourceProvenance;
                ProposalProvenance = proposalProvenance; RequiredCapability = requiredCapability;
            }
        }
        internal sealed class Certificate
        {
            readonly Request binding;
            internal readonly bool Accepted;
            internal readonly string Reason;
            internal readonly R MaximumSquaredDistance, AllowedSquaredDistance;
            internal readonly int WorkUsed, CommonCells;
            internal Capability? GrantedCapability => Accepted ? Capability.LocalOpenSheetGeometryOnly : (Capability?)null;
            internal bool AppliesTo(Request request) => Accepted && ReferenceEquals(binding, request);
            internal Certificate(object authority, Request request, bool accepted, string reason, R maximum, R allowed, int work, int cells)
            { binding = request; Accepted = accepted && ReferenceEquals(authority, proofAuthority); Reason = reason; MaximumSquaredDistance = maximum; AllowedSquaredDistance = allowed; WorkUsed = work; CommonCells = cells; }
        }

        internal static Certificate Certify(Request request, int maximumWork = 2000000, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (maximumWork < 0 || maximumWork > 10000000) throw new ArgumentOutOfRangeException(nameof(maximumWork));
            var work = new Exact.WorkBudget(maximumWork, token);
            R allowed = R.Zero, maximum = R.Zero; int cells = 0;
            try {
                work.Step(); Need(request != null, "Missing immutable request.");
                Need(request.RequiredCapability == Capability.LocalOpenSheetGeometryOnly, "Only local open-sheet geometry is supported.");
                Need(request.Orientation == 1 || request.Orientation == -1, "Orientation must be explicit +1 or -1.");
                R distance = R.FromFloat(request.AllowedDistance); Need(distance.Sign >= 0, "Negative displacement policy.");
                allowed = distance * distance;
                V u = Convert(request.ProjectionU), v = Convert(request.ProjectionV), axis = Cross(u, v);
                R metric = Dot(axis, axis); Need(metric.Sign > 0, "Degenerate projection axes.");
                // (u.p,v.p) is the projection. Its exact kernel is span(u cross v), without
                // assuming that rounded basis vectors are orthogonal or unit length.
                var projected = new Vertex[request.VertexCount];
                for (int i = 0; i < projected.Length; ++i) {
                    work.Step(); V p = Convert(request.Position(i));
                    projected[i] = new Vertex(new P(Dot(u, p) * request.Orientation, Dot(v, p)), Dot(axis, p) / metric);
                }
                var from = Triangles(request, projected, true, work);
                var to = Triangles(request, projected, false, work);
                // No area overlap AND exact equality of heights on ALL contacts is essential.
                // An edge-only or area-only check would admit vertical cracks at zero-area contacts.
                var oldBoundary = GraphAndBoundary(from, work);
                var newBoundary = GraphAndBoundary(to, work);
                var coveredOld = new R[from.Count]; var coveredNew = new R[to.Count];
                for (int i = 0; i < from.Count; ++i) for (int j = 0; j < to.Count; ++j) {
                    var polygon = Intersection(from[i], to[j], work); R area = Area2(polygon, work);
                    coveredOld[i] += area; coveredNew[j] += area;
                    if (area.Sign > 0) ++cells;
                    // Affine difference attains its extrema at common-cell vertices. Squared
                    // distance is delta-height squared times the EXACT squared axis norm.
                    foreach (P p in polygon) {
                        work.Step(); R delta = from[i].Height(p) - to[j].Height(p);
                        R squared = delta * delta * metric; if (squared > maximum) maximum = squared;
                    }
                }
                for (int i = 0; i < from.Count; ++i) { work.Step(); Need(coveredOld[i] == from[i].Area2, "Changed finite footprint: missing source support, hole or boundary."); }
                for (int i = 0; i < to.Count; ++i) { work.Step(); Need(coveredNew[i] == to[i].Area2, "Changed finite footprint: added support, filled hole or bridge."); }
                // Finite unions of nondegenerate closed triangles are regular closed, so
                // exact area equality per triangle proves closed support equality, not just a.e.
                PreserveBoundary(oldBoundary, to, work); PreserveBoundary(newBoundary, from, work);
                Need(maximum <= allowed, "Exact squared displacement exceeds policy.");
                token.ThrowIfCancellationRequested();
                return new Certificate(proofAuthority, request, true, "Exact continuous local graph bound; identical finite projected domain and fixed 3D boundary. Geometry only; no global lineage or external-contact proof.", maximum, allowed, work.Used, cells);
            }
            catch (Exact.ProofRejectedException error) {
                token.ThrowIfCancellationRequested();
                return new Certificate(proofAuthority, request, false, error.Message, maximum, allowed, work.Used, cells);
            }
        }

        static void Need(bool condition, string reason) { if (!condition) throw new Exact.ProofRejectedException(reason); }
        readonly struct V
        {
            internal readonly R X, Y, Z;
            internal V(R x, R y, R z) { X = x; Y = y; Z = z; }
        }
        readonly struct P : IEquatable<P>
        {
            internal readonly R X, Y;
            internal P(R x, R y) { X = x; Y = y; }
            public static P operator +(P a, P b) => new P(a.X + b.X, a.Y + b.Y);
            public static P operator -(P a, P b) => new P(a.X - b.X, a.Y - b.Y);
            public static P operator *(P a, R b) => new P(a.X * b, a.Y * b);
            public bool Equals(P p) => X == p.X && Y == p.Y;
            public override bool Equals(object value) => value is P p && Equals(p);
            public override int GetHashCode() => unchecked(X.GetHashCode() * 397 ^ Y.GetHashCode());
        }
        readonly struct Vertex
        {
            internal readonly P Point;
            internal readonly R Height;
            internal Vertex(P p, R h) { Point = p; Height = h; }
        }
        sealed class Triangle
        {
            internal readonly Vertex[] Vertices;
            internal readonly R Area2, MinX, MaxX, MinY, MaxY;
            internal Triangle(Vertex a, Vertex b, Vertex c)
            {
                Vertices = new[] { a, b, c }; Area2 = Orient(a.Point, b.Point, c.Point);
                Need(Area2.Sign > 0, "Degenerate projection, folded graph or flipped winding.");
                MinX = Min(a.Point.X, Min(b.Point.X, c.Point.X)); MaxX = Max(a.Point.X, Max(b.Point.X, c.Point.X));
                MinY = Min(a.Point.Y, Min(b.Point.Y, c.Point.Y)); MaxY = Max(a.Point.Y, Max(b.Point.Y, c.Point.Y));
            }
            internal R Height(P p) => (Orient(p, Vertices[1].Point, Vertices[2].Point) * Vertices[0].Height +
                Orient(Vertices[0].Point, p, Vertices[2].Point) * Vertices[1].Height +
                Orient(Vertices[0].Point, Vertices[1].Point, p) * Vertices[2].Height) / Area2;
        }
        readonly struct Edge
        {
            internal readonly Vertex A, B;
            internal Edge(Vertex a, Vertex b) { A = a; B = b; }
        }
        static V Convert(Float3 v) => new V(R.FromFloat(v.X), R.FromFloat(v.Y), R.FromFloat(v.Z));
        static V Cross(V a, V b) => new V(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        static R Dot(V a, V b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        static R Orient(P a, P b, P c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        static R Min(R a, R b) => a < b ? a : b;
        static R Max(R a, R b) => a > b ? a : b;
        static List<Triangle> Triangles(Request request, Vertex[] points, bool old, Exact.WorkBudget work)
        {
            int count = old ? request.OldCount : request.NewCount;
            var result = new List<Triangle>();
            for (int i = 0; i < count; i += 3) {
                work.Step(); var vertices = new Vertex[3];
                for (int k = 0; k < 3; ++k) {
                    int index = old ? request.OldIndex(i + k) : request.NewIndex(i + k);
                    Need((uint)index < (uint)points.Length, "Index outside immutable source vertex capture."); vertices[k] = points[index];
                }
                result.Add(new Triangle(vertices[0], vertices[1], vertices[2]));
            }
            return result;
        }

        static List<Edge> GraphAndBoundary(List<Triangle> triangles, Exact.WorkBudget work)
        {
            for (int i = 0; i < triangles.Count; ++i) for (int j = i + 1; j < triangles.Count; ++j) {
                var polygon = Intersection(triangles[i], triangles[j], work);
                Need(Area2(polygon, work).IsZero, "Positive-area projected self-overlap or opposing/multiple layers.");
                foreach (P p in polygon) {
                    work.Step(); Need(triangles[i].Height(p) == triangles[j].Height(p), "Multivalued graph at boundary contact.");
                }
                CheckConformingContact(triangles[i], triangles[j], polygon, work);
            }
            var directed = new Dictionary<(P, P), Edge>();
            foreach (var triangle in triangles) for (int i = 0; i < 3; ++i) {
                work.Step(); var edge = new Edge(triangle.Vertices[i], triangle.Vertices[(i + 1) % 3]);
                var key = (edge.A.Point, edge.B.Point);
                Need(!directed.ContainsKey(key), "Repeated oriented edge."); directed.Add(key, edge);
            }
            var boundary = new List<Edge>();
            foreach (var edge in directed.Values) {
                work.Step(); if (!directed.ContainsKey((edge.B.Point, edge.A.Point))) boundary.Add(edge);
            }
            return boundary;
        }
        static void CheckConformingContact(Triangle a, Triangle b, List<P> intersection, Exact.WorkBudget work)
        {
            // Bounded supported domain: each input is a conforming finite triangle complex.
            // T junctions fail closed instead of silently misidentifying its boundary.
            var points = new HashSet<P>(intersection); if (points.Count == 0) return;
            var common = new HashSet<P>();
            foreach (var x in a.Vertices) foreach (var y in b.Vertices) { work.Step(); if (x.Point.Equals(y.Point)) common.Add(x.Point); }
            Need(points.SetEquals(common), "Unsupported nonconforming contact or T junction.");
        }
        static void PreserveBoundary(List<Edge> boundary, List<Triangle> other, Exact.WorkBudget work)
        {
            foreach (var edge in boundary) foreach (var triangle in other) {
                work.Step(); R low = R.Zero, high = R.One;
                for (int k = 0; k < 3 && low <= high; ++k) {
                    work.Step(); P a = triangle.Vertices[k].Point, b = triangle.Vertices[(k + 1) % 3].Point;
                    R first = Orient(a, b, edge.A.Point), last = Orient(a, b, edge.B.Point);
                    if (first.Sign < 0 && last.Sign < 0) { low = 1; high = 0; }
                    else if (first.Sign < 0) low = Max(low, first / (first - last));
                    else if (last.Sign < 0) high = Min(high, first / (first - last));
                }
                if (low > high) continue;
                BoundaryPoint(edge, triangle, low, work); BoundaryPoint(edge, triangle, high, work);
            }
        }
        static void BoundaryPoint(Edge edge, Triangle triangle, R parameter, Exact.WorkBudget work)
        {
            work.Step(); P point = edge.A.Point + (edge.B.Point - edge.A.Point) * parameter;
            R height = edge.A.Height + (edge.B.Height - edge.A.Height) * parameter;
            Need(height == triangle.Height(point), "3D domain boundary moved; unsupported local patch gluing.");
        }
        static List<P> Intersection(Triangle subject, Triangle clip, Exact.WorkBudget work)
        {
            work.Step(); var polygon = new List<P>();
            // Strict inequalities intentionally preserve zero-area edge and vertex contacts.
            if (subject.MaxX < clip.MinX || clip.MaxX < subject.MinX || subject.MaxY < clip.MinY || clip.MaxY < subject.MinY) return polygon;
            foreach (var vertex in subject.Vertices) polygon.Add(vertex.Point);
            for (int edge = 0; edge < 3 && polygon.Count != 0; ++edge) {
                P a = clip.Vertices[edge].Point, b = clip.Vertices[(edge + 1) % 3].Point;
                var next = new List<P>(); P previous = polygon[polygon.Count - 1]; R before = Orient(a, b, previous);
                foreach (P current in polygon) {
                    work.Step(); R after = Orient(a, b, current);
                    if ((before.Sign >= 0) != (after.Sign >= 0)) next.Add(previous + (current - previous) * (before / (before - after)));
                    if (after.Sign >= 0) next.Add(current);
                    previous = current; before = after;
                }
                Need(next.Count <= 16, "Convex clipping vertex budget exhausted."); polygon = next;
            }
            return polygon;
        }
        static R Area2(List<P> polygon, Exact.WorkBudget work)
        {
            R area = R.Zero;
            for (int i = 1; i + 1 < polygon.Count; ++i) { work.Step(); area += Orient(polygon[0], polygon[i], polygon[i + 1]); }
            Need(area.Sign >= 0, "Unexpected exact clipping orientation."); return area;
        }
    }
}
