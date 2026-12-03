using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using Q = SashaRX.UnityMeshLab.StructureProxyExactGeometry.Rational;
using Budget = SashaRX.UnityMeshLab.StructureProxyExactGeometry.WorkBudget;
using Rejected = SashaRX.UnityMeshLab.StructureProxyExactGeometry.ProofRejectedException;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Exact float32 contact authority. No positive-area overlap is permitted, in
    /// either orientation. All remaining contact must be contained in explicitly authorized
    /// seams and in the geometric boundary of both complete meshes. Collinear split edges
    /// and duplicated vertex indices are handled by an exact line-interval sweep.
    /// The shared scalar rejects integers exceeding 4096 bits. Work and memory are bounded;
    /// any exhaustion or uncertainty fails closed. Inputs must remain stable during the call.</summary>
    internal static partial class StructureProxyProfileIntersections
    {
        internal readonly struct SeamSegment
        {
            internal readonly Vector3 A, B;
            internal SeamSegment(Vector3 a, Vector3 b) { A = a; B = b; }
        }
        internal sealed class Result
        {
            internal bool Passed { get; }
            internal int Work { get; }
            internal string Reason { get; }
            internal int CandidateTriangle { get; }
            internal int ExistingTriangle { get; }
            internal Result(bool passed, int work, string reason, int candidate = -1, int existing = -1)
            { Passed = passed; Work = work; Reason = reason; CandidateTriangle = candidate; ExistingTriangle = existing; }
        }
        const int MaximumCells = 65536;
        const int MaximumClipVertices = 8;

        readonly struct P : IEquatable<P>
        {
            internal readonly Q X, Y, Z;
            internal P(Q x, Q y, Q z) { X = x; Y = y; Z = z; }
            internal P(Vector3 p) : this(Q.FromFloat(p.x), Q.FromFloat(p.y), Q.FromFloat(p.z)) { }
            internal Q At(int axis) => axis == 0 ? X : axis == 1 ? Y : Z;
            internal bool Zero => X.IsZero && Y.IsZero && Z.IsZero;
            public bool Equals(P other) => X == other.X && Y == other.Y && Z == other.Z;
            public override bool Equals(object obj) => obj is P other && Equals(other);
            public override int GetHashCode() => unchecked((X.GetHashCode() * 397 ^ Y.GetHashCode()) * 397 ^ Z.GetHashCode());
            public static P operator +(P a, P b) => new P(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
            public static P operator -(P a, P b) => new P(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            public static P operator *(P a, Q b) => new P(a.X * b, a.Y * b, a.Z * b);
        }
        readonly struct Segment
        {
            internal readonly P A, B;
            internal Segment(P a, P b) { A = a; B = b; }
        }
        sealed class Triangle
        {
            internal readonly P[] Points;
            internal readonly P Normal;
            internal readonly double MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
            internal Triangle(Vector3 a, Vector3 b, Vector3 c, P pa, P pb, P pc)
            {
                Points = new[] { pa, pb, pc }; Normal = Cross(pb - pa, pc - pa);
                if (Normal.Zero) throw new Rejected("Degenerate triangle in contact proof.");
                MinX = Math.Min(a.x, Math.Min(b.x, c.x)); MaxX = Math.Max(a.x, Math.Max(b.x, c.x));
                MinY = Math.Min(a.y, Math.Min(b.y, c.y)); MaxY = Math.Max(a.y, Math.Max(b.y, c.y));
                MinZ = Math.Min(a.z, Math.Min(b.z, c.z)); MaxZ = Math.Max(a.z, Math.Max(b.z, c.z));
            }
            internal Segment[] Edges => new[] { new Segment(Points[0], Points[1]), new Segment(Points[1], Points[2]), new Segment(Points[2], Points[0]) };
            internal Q Distance(P p) => Dot(Normal, p - Points[0]);
        }
        readonly struct Line : IEquatable<Line>
        {
            internal readonly P Direction, Origin;
            internal readonly int Axis;
            internal Line(Segment edge)
            {
                var d = edge.B - edge.A; Axis = FirstAxis(d);
                Direction = d * (Q.One / d.At(Axis));
                Origin = edge.A - Direction * edge.A.At(Axis);
            }
            public bool Equals(Line other) => Direction.Equals(other.Direction) && Origin.Equals(other.Origin);
            public override bool Equals(object obj) => obj is Line other && Equals(other);
            public override int GetHashCode() => unchecked(Direction.GetHashCode() * 397 ^ Origin.GetHashCode());
            internal P Point(Q value) => Origin + Direction * value;
        }
        readonly struct Event
        {
            internal readonly Q Position;
            internal readonly int Delta;
            internal Event(Q position, int delta) { Position = position; Delta = delta; }
        }
        readonly struct Range
        {
            internal readonly Q Low, High;
            internal Range(Q a, Q b) { Low = Min(a, b); High = Max(a, b); }
        }
        sealed class Boundary
        {
            internal readonly List<Segment> Edges = new List<Segment>();
            internal readonly List<Segment> Nonmanifold = new List<Segment>();
        }
        sealed class Contact
        {
            internal bool Area;
            internal Segment Span;
        }

        internal static Result Certify(Vector3[] candidateVertices, int[] candidateIndices,
            Vector3[] existingVertices, int[] existingIndices, SeamSegment[] allowedSeams,
            int maxWork = 1000000, CancellationToken cancellationToken = default)
        {
            if (maxWork <= 0) return new Result(false, 0, "Invalid work budget.");
            var budget = new Budget(maxWork, cancellationToken);
            int candidateIndex = -1, existingIndex = -1;
            try {
                budget.Step(0);
                var candidate = ReadMesh(candidateVertices, candidateIndices, budget);
                var existing = ReadMesh(existingVertices, existingIndices, budget);
                var seams = ReadSeams(allowedSeams, budget);
                ValidateCandidate(candidate, budget);
                var candidateBoundary = FindBoundary(candidate, budget);
                if (candidateBoundary.Nonmanifold.Count != 0) throw new Rejected("Candidate has a nonmanifold edge.");
                var existingBoundary = FindBoundary(existing, budget);
                for (int i = 0; i < candidate.Length; ++i) {
                    candidateIndex = i;
                    for (int j = 0; j < existing.Length; ++j) {
                        existingIndex = j; budget.Step();
                        var contact = Intersect(candidate[i], existing[j], budget);
                        if (contact == null) continue;
                        if (contact.Area) throw new Rejected("Positive-area candidate/existing overlap.");
                        if (!Covered(contact.Span, seams, budget)) throw new Rejected("Contact lies outside the authorized seam union.");
                        if (!Covered(contact.Span, candidateBoundary.Edges, budget) || !Covered(contact.Span, existingBoundary.Edges, budget))
                            throw new Rejected("Contact is not on the boundary of both complete meshes.");
                        ValidateExistingContact(contact.Span, existing, existingBoundary, budget);
                    }
                }
                budget.Step(0);
                return new Result(true, budget.Used, string.Empty);
            }
            catch (Rejected ex) { return new Result(false, budget.Used, ex.Message, candidateIndex, existingIndex); }
            // List.Sort wraps exceptions from its bounded comparison callback.
            catch (InvalidOperationException ex) when (ex.InnerException is Rejected) {
                return new Result(false, budget.Used, ex.InnerException.Message, candidateIndex, existingIndex);
            }
        }

        static Triangle[] ReadMesh(Vector3[] vertices, int[] indices, Budget budget)
        {
            if (vertices == null || vertices.Length == 0 || indices == null || indices.Length == 0 || indices.Length % 3 != 0)
                throw new Rejected("Invalid or empty contact mesh.");
            if (vertices.Length > MaximumCells || indices.Length / 3 > MaximumCells)
                throw new Rejected("Contact mesh cell budget exhausted.");
            var points = new P[vertices.Length];
            for (int i = 0; i < points.Length; ++i) { budget.Step(); points[i] = new P(vertices[i]); }
            var triangles = new Triangle[indices.Length / 3];
            for (int i = 0; i < triangles.Length; ++i) {
                budget.Step();
                int a = indices[3 * i], b = indices[3 * i + 1], c = indices[3 * i + 2];
                if (a < 0 || b < 0 || c < 0 || a >= points.Length || b >= points.Length || c >= points.Length)
                    throw new Rejected("Invalid contact mesh triangle index.");
                triangles[i] = new Triangle(vertices[a], vertices[b], vertices[c], points[a], points[b], points[c]);
            }
            return triangles;
        }

        static List<Segment> ReadSeams(SeamSegment[] seams, Budget budget)
        {
            var result = new List<Segment>();
            if (seams == null) return result;
            if (seams.Length > MaximumCells) throw new Rejected("Seam cell budget exhausted.");
            foreach (var seam in seams) {
                budget.Step(); var a = new P(seam.A); var b = new P(seam.B);
                if (a.Equals(b)) throw new Rejected("Zero-length authorized seam.");
                result.Add(new Segment(a, b));
            }
            return result;
        }

        static void ValidateCandidate(Triangle[] triangles, Budget budget)
        {
            for (int i = 0; i < triangles.Length; ++i)
                for (int j = i + 1; j < triangles.Length; ++j) {
                    budget.Step(); var contact = Intersect(triangles[i], triangles[j], budget);
                    if (contact == null) continue;
                    if (contact.Area) throw new Rejected("Candidate self-overlap has positive area.");
                    if (!Covered(contact.Span, triangles[i].Edges, budget) || !Covered(contact.Span, triangles[j].Edges, budget))
                        throw new Rejected("Candidate triangles cross through their interiors.");
                }
        }

        static Boundary FindBoundary(Triangle[] triangles, Budget budget)
        {
            var groups = new Dictionary<Line, List<Event>>();
            // Dictionary insertion order is not used for any geometric decision.
            var order = new List<Line>();
            foreach (var triangle in triangles)
                foreach (var edge in triangle.Edges) {
                    budget.Step(); var line = new Line(edge);
                    if (!groups.TryGetValue(line, out var events)) {
                        if (groups.Count >= MaximumCells) throw new Rejected("Boundary line cell budget exhausted.");
                        events = new List<Event>(); groups.Add(line, events); order.Add(line);
                    }
                    var range = new Range(edge.A.At(line.Axis), edge.B.At(line.Axis));
                    if (events.Count >= MaximumCells - 2) throw new Rejected("Boundary event cell budget exhausted.");
                    events.Add(new Event(range.Low, 1)); events.Add(new Event(range.High, -1));
                }
            var result = new Boundary();
            foreach (var line in order) {
                var events = groups[line];
                events.Sort((a, b) => { budget.Step(); return a.Position.CompareTo(b.Position); });
                int active = 0, index = 0; Q previous = events[0].Position;
                while (index < events.Count) {
                    budget.Step(); Q position = events[index].Position;
                    if (previous < position && (active == 1 || active > 2)) {
                        if (result.Edges.Count + result.Nonmanifold.Count >= MaximumCells) throw new Rejected("Boundary segment cell budget exhausted.");
                        var segment = new Segment(line.Point(previous), line.Point(position));
                        if (active == 1) result.Edges.Add(segment); else result.Nonmanifold.Add(segment);
                    }
                    while (index < events.Count && events[index].Position == position) {
                        budget.Step(); active += events[index].Delta; ++index;
                    }
                    previous = position;
                }
                if (active != 0) throw new Rejected("Uncertain boundary incidence.");
            }
            return result;
        }

        static void ValidateExistingContact(Segment contact, Triangle[] existing, Boundary boundary, Budget budget)
        {
            foreach (var edge in boundary.Nonmanifold) {
                budget.Step();
                if (SegmentsTouch(contact, edge)) throw new Rejected("Contact reaches a nonmanifold existing boundary.");
            }
            // An unrelated existing crossing is untouched. At the actual new contact, however,
            // an edge of one existing patch cannot authorize entering another patch's interior.
            foreach (var triangle in existing) {
                budget.Step();
                if (EntersInterior(contact, triangle, budget))
                    throw new Rejected("Contact enters an existing triangle interior, not its mesh boundary.");
            }
        }

        static bool BoxesOverlap(Triangle a, Triangle b) =>
            a.MinX <= b.MaxX && b.MinX <= a.MaxX && a.MinY <= b.MaxY && b.MinY <= a.MaxY && a.MinZ <= b.MaxZ && b.MinZ <= a.MaxZ;

        static Contact Intersect(Triangle a, Triangle b, Budget budget)
        {
            if (!BoxesOverlap(a, b)) return null; // Min/max of the original floats, no rounded arithmetic.
            budget.Step();
            var line = Cross(a.Normal, b.Normal);
            if (line.Zero) return a.Distance(b.Points[0]).IsZero ? Coplanar(a, b, budget) : null;
            var ac = PlaneCut(a, b, budget); var bc = PlaneCut(b, a, budget);
            if (ac.Count == 0 || bc.Count == 0) return null;
            int axis = FirstAxis(line);
            var ar = new Range(ac[0].At(axis), ac[ac.Count - 1].At(axis));
            var br = new Range(bc[0].At(axis), bc[bc.Count - 1].At(axis));
            Q low = Max(ar.Low, br.Low), high = Min(ar.High, br.High);
            if (low > high) return null;
            return new Contact { Span = new Segment(OnCut(ac, axis, low), OnCut(ac, axis, high)) };
        }

        static List<P> PlaneCut(Triangle source, Triangle plane, Budget budget)
        {
            var result = new List<P>();
            for (int i = 0; i < 3; ++i) {
                budget.Step(); var a = source.Points[i]; var b = source.Points[(i + 1) % 3];
                Q da = plane.Distance(a), db = plane.Distance(b);
                if (da.IsZero) AddUnique(result, a);
                if (da.Sign * db.Sign < 0) AddUnique(result, a + (b - a) * (da / (da - db)));
            }
            if (result.Count > 2) throw new Rejected("Uncertain noncoplanar plane cut.");
            return result;
        }
        static P OnCut(List<P> points, int axis, Q coordinate)
        {
            if (points.Count == 1) return points[0];
            return points[0] + (points[1] - points[0]) * ((coordinate - points[0].At(axis)) / (points[1].At(axis) - points[0].At(axis)));
        }

        static Contact Coplanar(Triangle a, Triangle b, Budget budget)
        {
            int dropped = FirstAxis(a.Normal);
            int orientation = Orient(a.Points[0], a.Points[1], a.Points[2], dropped).Sign;
            var polygon = new List<P>(b.Points);
            for (int edge = 0; edge < 3 && polygon.Count != 0; ++edge) {
                var next = new List<P>(); var first = a.Points[edge]; var second = a.Points[(edge + 1) % 3];
                for (int i = 0; i < polygon.Count; ++i) {
                    budget.Step(); var p = polygon[i]; var q = polygon[(i + 1) % polygon.Count];
                    Q dp = Orient(first, second, p, dropped) * orientation;
                    Q dq = Orient(first, second, q, dropped) * orientation;
                    if (dp.Sign >= 0) AddUnique(next, p);
                    if (dp.Sign * dq.Sign < 0) AddUnique(next, p + (q - p) * (dp / (dp - dq)));
                }
                if (next.Count > MaximumClipVertices) throw new Rejected("Triangle clip cell budget exhausted.");
                polygon = next;
            }
            if (polygon.Count == 0) return null;
            Q area = 0;
            for (int i = 1; i + 1 < polygon.Count; ++i) { budget.Step(); area += Orient(polygon[0], polygon[i], polygon[i + 1], dropped); }
            if (!area.IsZero) return new Contact { Area = true };
            var origin = polygon[0]; P end = origin;
            foreach (var p in polygon) if (!p.Equals(origin)) { end = p; break; }
            if (origin.Equals(end)) return new Contact { Span = new Segment(origin, origin) };
            int axis = FirstAxis(end - origin); P low = origin, high = origin;
            foreach (var p in polygon) { if (p.At(axis) < low.At(axis)) low = p; if (p.At(axis) > high.At(axis)) high = p; }
            return new Contact { Span = new Segment(low, high) };
        }

        static bool Covered(Segment contact, IEnumerable<Segment> boundary, Budget budget)
        {
            bool point = contact.A.Equals(contact.B);
            if (point) {
                foreach (var edge in boundary) { budget.Step(); if (Contains(edge, contact.A)) return true; }
                return false;
            }
            int axis = FirstAxis(contact.B - contact.A);
            var wanted = new Range(contact.A.At(axis), contact.B.At(axis)); var ranges = new List<Range>();
            foreach (var edge in boundary) {
                budget.Step();
                if (!Collinear(contact, edge)) continue;
                var range = new Range(edge.A.At(axis), edge.B.At(axis));
                Q low = Max(wanted.Low, range.Low), high = Min(wanted.High, range.High);
                if (low <= high) ranges.Add(new Range(low, high));
                if (ranges.Count > MaximumCells) throw new Rejected("Contact coverage cell budget exhausted.");
            }
            ranges.Sort((a, b) => { budget.Step(); return a.Low.CompareTo(b.Low); });
            Q cursor = wanted.Low;
            foreach (var range in ranges) {
                budget.Step(); if (range.Low > cursor) return false;
                cursor = Max(cursor, range.High); if (cursor >= wanted.High) return true;
            }
            return false;
        }

        static bool EntersInterior(Segment segment, Triangle triangle, Budget budget)
        {
            Q da = triangle.Distance(segment.A), db = triangle.Distance(segment.B);
            if (da.Sign * db.Sign > 0) return false;
            if (!da.IsZero || !db.IsZero) {
                var point = segment.A + (segment.B - segment.A) * (da / (da - db));
                return StrictlyInside(point, triangle);
            }
            int dropped = FirstAxis(triangle.Normal);
            int orientation = Orient(triangle.Points[0], triangle.Points[1], triangle.Points[2], dropped).Sign;
            Q low = 0, high = 1;
            for (int i = 0; i < 3; ++i) {
                budget.Step(); var a = triangle.Points[i]; var b = triangle.Points[(i + 1) % 3];
                Q x = Orient(a, b, segment.A, dropped) * orientation, y = Orient(a, b, segment.B, dropped) * orientation;
                if (x.Sign < 0 && y.Sign < 0) return false;
                if (x.Sign < 0) low = Max(low, x / (x - y));
                if (y.Sign < 0) high = Min(high, x / (x - y));
            }
            if (low > high) return false;
            return StrictlyInside(segment.A + (segment.B - segment.A) * ((low + high) / 2), triangle);
        }
        static bool StrictlyInside(P point, Triangle triangle)
        {
            int dropped = FirstAxis(triangle.Normal);
            int orientation = Orient(triangle.Points[0], triangle.Points[1], triangle.Points[2], dropped).Sign;
            for (int i = 0; i < 3; ++i)
                if (Orient(triangle.Points[i], triangle.Points[(i + 1) % 3], point, dropped).Sign * orientation <= 0) return false;
            return true;
        }

        static bool Contains(Segment edge, P point)
        {
            var direction = edge.B - edge.A;
            if (!Cross(direction, point - edge.A).Zero) return false;
            int axis = FirstAxis(direction); var range = new Range(edge.A.At(axis), edge.B.At(axis));
            return point.At(axis) >= range.Low && point.At(axis) <= range.High;
        }
        static bool Collinear(Segment a, Segment b) =>
            Cross(a.B - a.A, b.A - a.A).Zero && Cross(a.B - a.A, b.B - a.A).Zero;
        static bool SegmentsTouch(Segment a, Segment b)
        {
            if (a.A.Equals(a.B)) return Contains(b, a.A);
            var u = a.B - a.A; var v = b.B - b.A; var normal = Cross(u, v);
            if (!normal.Zero) {
                var offset = b.A - a.A;
                if (!Dot(offset, normal).IsZero) return false;
                Q denominator = Dot(normal, normal);
                Q first = Dot(Cross(offset, v), normal) / denominator;
                Q second = Dot(Cross(offset, u), normal) / denominator;
                return first >= 0 && first <= 1 && second >= 0 && second <= 1;
            }
            if (!Collinear(a, b)) return false;
            int axis = FirstAxis(u);
            var x = new Range(a.A.At(axis), a.B.At(axis)); var y = new Range(b.A.At(axis), b.B.At(axis));
            return Max(x.Low, y.Low) <= Min(x.High, y.High);
        }
        static void AddUnique(List<P> points, P point)
        {
            foreach (var p in points) if (p.Equals(point)) return;
            points.Add(point);
        }
        static int FirstAxis(P direction)
        {
            if (!direction.X.IsZero) return 0;
            if (!direction.Y.IsZero) return 1;
            if (!direction.Z.IsZero) return 2;
            throw new Rejected("Zero-length exact direction.");
        }
        static Q Orient(P a, P b, P p, int dropped)
        {
            int x = (dropped + 1) % 3, y = (dropped + 2) % 3;
            return (b.At(x) - a.At(x)) * (p.At(y) - a.At(y)) - (b.At(y) - a.At(y)) * (p.At(x) - a.At(x));
        }
        static Q Dot(P a, P b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        static P Cross(P a, P b) => new P(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        static Q Min(Q a, Q b) => a <= b ? a : b;
        static Q Max(Q a, Q b) => a >= b ? a : b;
    }
}
