using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Conservative directed distance certificate for the entire source triangle surface.
    /// For each adaptive cell, d(center, target witness) + max d(center, cell vertex)
    /// bounds every point by the triangle inequality (distance to a set is 1-Lipschitz).
    /// This is a continuous cover, not a claim based on dense point samples.
    /// All bounds use outward-rounded double arithmetic, including subdivision error.
    /// A failed result is inconclusive, never a partial global certificate. Invoke in both
    /// directions for a symmetric certificate. Input arrays must stay stable during the call.
    /// </summary>
    internal static class StructureProxySurfaceDistanceCertificate
    {
        internal sealed class Result
        {
            internal bool Passed { get; }
            /// <summary>Includes the arithmetic reserve; positive infinity unless all cells pass.</summary>
            internal double UpperBound { get; }
            /// <summary>Validation elements, visited cells, and target triangle queries.</summary>
            internal int Work { get; }
            internal int Depth { get; }
            internal string Reason { get; }

            internal Result(bool passed, double upperBound, int work, int depth, string reason)
            { Passed = passed; UpperBound = upperBound; Work = work; Depth = depth; Reason = reason; }
        }

        // A bounded depth also bounds the DFS stack to at most 3 * depth + 1 cells.
        const int MaximumDepth = 48;

        sealed class Budget
        {
            internal int Used, Depth;
            internal readonly int Limit;
            internal readonly CancellationToken Token;
            internal string Failure;
            internal Budget(int limit, CancellationToken token) { Limit = limit; Token = token; }
            internal bool Take()
            {
                if (Token.IsCancellationRequested) { Failure = "Cancelled."; return false; }
                if (Used >= Limit) { Failure = "Work limit reached before the continuous proof completed."; return false; }
                ++Used;
                return true;
            }
            internal Result Reject(string reason = null) =>
                new Result(false, double.PositiveInfinity, Used, Depth, reason ?? Failure);
        }

        struct Point
        {
            internal double X, Y, Z;
            internal Point(double x, double y, double z) { X = x; Y = y; Z = z; }
            internal Point(Vector3 v) : this(v.x, v.y, v.z) { }
            public static Point operator +(Point a, Point b) => new Point(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
            public static Point operator -(Point a, Point b) => new Point(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            public static Point operator *(Point a, double b) => new Point(a.X * b, a.Y * b, a.Z * b);
        }

        // Each interval contains the exact-real value of its expression. Inputs are floats,
        // which convert exactly to double. One adjacent double beyond each rounded result
        // provides a scale-dependent arithmetic reserve, including gradual underflow.
        struct Interval
        {
            internal double Low, High;
            internal Interval(double low, double high) { Low = low; High = high; }
            internal Interval(double value) : this(value, value) { }
            internal static Interval Add(Interval a, Interval b) =>
                new Interval(Down(a.Low + b.Low), Up(a.High + b.High));
            internal static Interval Subtract(Interval a, Interval b) =>
                new Interval(Down(a.Low - b.High), Up(a.High - b.Low));
            internal static Interval Scale(Interval a, double nonnegative) =>
                new Interval(Down(a.Low * nonnegative), Up(a.High * nonnegative));
            internal static Interval Lerp(Interval a, Interval b, double t)
            {
                if (t == 0) return a;
                if (t == 1) return b;
                return Add(a, Scale(Subtract(b, a), t));
            }
            internal double DistanceUpper(double p) => Math.Max(Math.Abs(Down(Low - p)), Math.Abs(Up(High - p)));
            internal double Center => Low * .5 + High * .5;
        }

        struct Box
        {
            internal Interval X, Y, Z;
            internal Box(Point p) { X = new Interval(p.X); Y = new Interval(p.Y); Z = new Interval(p.Z); }
            internal Box(Interval x, Interval y, Interval z) { X = x; Y = y; Z = z; }
            internal Point Center => new Point(X.Center, Y.Center, Z.Center);
            internal static Box Midpoint(Box a, Box b) => new Box(
                Interval.Scale(Interval.Add(a.X, b.X), .5),
                Interval.Scale(Interval.Add(a.Y, b.Y), .5),
                Interval.Scale(Interval.Add(a.Z, b.Z), .5));
            internal static Box Lerp(Box a, Box b, double t) => new Box(
                Interval.Lerp(a.X, b.X, t), Interval.Lerp(a.Y, b.Y, t), Interval.Lerp(a.Z, b.Z, t));
            internal double DistanceUpper(Point p) =>
                NormUpper(X.DistanceUpper(p.X), Y.DistanceUpper(p.Y), Z.DistanceUpper(p.Z));
        }

        struct Cell
        {
            internal Box A, B, C;
            internal int Depth;
            internal Cell(Box a, Box b, Box c, int depth) { A = a; B = b; C = c; Depth = depth; }
        }

        internal static Result Certify(Vector3[] sourceVertices, int[] sourceIndices,
            Vector3[] targetVertices, int[] targetIndices, double requestedLimit,
            int maxWork = 1000000, int maxDepth = 20, CancellationToken cancellationToken = default)
        {
            var budget = new Budget(maxWork, cancellationToken);
            if (cancellationToken.IsCancellationRequested) return budget.Reject("Cancelled.");
            if (!Finite(requestedLimit) || requestedLimit < 0 || maxWork <= 0 || maxDepth < 0 || maxDepth > MaximumDepth)
                return budget.Reject("Invalid requested limit, work budget, or depth budget.");
            if (!ValidMesh(sourceVertices, sourceIndices, budget) || !ValidMesh(targetVertices, targetIndices, budget))
                return budget.Reject();

            double upperBound = 0;
            var pending = new Stack<Cell>();
            for (int triangle = 0; triangle < sourceIndices.Length; triangle += 3) {
                pending.Push(new Cell(new Box(new Point(sourceVertices[sourceIndices[triangle]])),
                    new Box(new Point(sourceVertices[sourceIndices[triangle + 1]])),
                    new Box(new Point(sourceVertices[sourceIndices[triangle + 2]])), 0));
                while (pending.Count != 0) {
                    var cell = pending.Pop();
                    budget.Depth = Math.Max(budget.Depth, cell.Depth);
                    if (!budget.Take()) return budget.Reject();
                    // The center need not be exact or lie on the source: outward radii below
                    // enclose every exact source vertex about this same chosen double point.
                    var center = (cell.A.Center + cell.B.Center + cell.C.Center) * (1.0 / 3);
                    double radius = Math.Max(cell.A.DistanceUpper(center),
                        Math.Max(cell.B.DistanceUpper(center), cell.C.DistanceUpper(center)));
                    if (!NearestWitnessUpper(center, targetVertices, targetIndices, budget, out double distance))
                        return budget.Reject();
                    double cellBound = Up(distance + radius);
                    if (!Finite(cellBound)) return budget.Reject("Numerical uncertainty in the continuous bound.");
                    if (cellBound <= requestedLimit) { upperBound = Math.Max(upperBound, cellBound); continue; }
                    if (cell.Depth >= maxDepth)
                        return budget.Reject("Depth limit reached before the continuous proof completed.");
                    Subdivide(cell, pending);
                }
            }
            if (cancellationToken.IsCancellationRequested) return budget.Reject("Cancelled.");
            return new Result(true, upperBound, budget.Used, budget.Depth, string.Empty);
        }

        static bool ValidMesh(Vector3[] vertices, int[] indices, Budget budget)
        {
            if (vertices == null || vertices.Length == 0 || indices == null || indices.Length == 0 || indices.Length % 3 != 0) {
                budget.Failure = "Invalid or empty mesh.";
                return false;
            }
            foreach (var vertex in vertices) {
                if (!budget.Take()) return false;
                if (!Finite(vertex.x) || !Finite(vertex.y) || !Finite(vertex.z)) {
                    budget.Failure = "Invalid nonfinite mesh vertex.";
                    return false;
                }
            }
            foreach (int index in indices) {
                if (!budget.Take()) return false;
                if (index < 0 || index >= vertices.Length) {
                    budget.Failure = "Invalid mesh triangle index.";
                    return false;
                }
            }
            return true;
        }

        static void Subdivide(Cell cell, Stack<Cell> pending)
        {
            var ab = Box.Midpoint(cell.A, cell.B);
            var bc = Box.Midpoint(cell.B, cell.C);
            var ca = Box.Midpoint(cell.C, cell.A);
            int depth = cell.Depth + 1;
            // Fixed DFS order, with shared interval midpoints covering all four exact children.
            pending.Push(new Cell(ab, bc, ca, depth));
            pending.Push(new Cell(ca, bc, cell.C, depth));
            pending.Push(new Cell(ab, cell.B, bc, depth));
            pending.Push(new Cell(cell.A, ab, ca, depth));
        }

        static bool NearestWitnessUpper(Point p, Vector3[] vertices, int[] indices, Budget budget, out double nearest)
        {
            nearest = double.PositiveInfinity;
            for (int triangle = 0; triangle < indices.Length; triangle += 3) {
                if (!budget.Take()) return false;
                var a = new Point(vertices[indices[triangle]]);
                var b = new Point(vertices[indices[triangle + 1]]);
                var c = new Point(vertices[indices[triangle + 2]]);
                double bound = TriangleWitnessUpper(p, a, b, c);
                if (!Finite(bound)) { budget.Failure = "Numerical uncertainty in a target witness."; return false; }
                nearest = Math.Min(nearest, bound);
            }
            return true;
        }

        static double TriangleWitnessUpper(Point p, Point a, Point b, Point c)
        {
            // Segment witnesses cover every degenerate triangle, including a single point.
            double best = Math.Min(SegmentWitnessUpper(p, a, b),
                Math.Min(SegmentWitnessUpper(p, b, c), SegmentWitnessUpper(p, c, a)));
            var ab = b - a; var ac = c - a; var ap = p - a;
            var normal = Cross(ab, ac);
            double denominator = Dot(normal, normal);
            if (!(denominator > 0) || !Finite(denominator)) return best;
            double v = Dot(Cross(ap, ac), normal) / denominator;
            double w = Dot(Cross(ab, ap), normal) / denominator;
            double sum = v + w;
            if (!Finite(v) || !Finite(w) || v < 0 || w < 0 || sum > 1) return best;
            // The floating-point closest-point calculation selects a candidate only.
            // Reconstruct it by nested lerps with explicit [0,1] parameters. In exact
            // arithmetic its barycentrics are (1-s, s*(1-t), s*t), nonnegative and summing
            // to one, even if the approximate closest-point calculation was ill-conditioned.
            // Its interval enclosure, rather than an approximate plane distance, is the proof.
            double s = Clamp01(sum);
            double t = sum > 0 ? Clamp01(w / sum) : 0;
            var witness = Box.Lerp(new Box(a), Box.Lerp(new Box(b), new Box(c), t), s);
            return Math.Min(best, witness.DistanceUpper(p));
        }

        static double SegmentWitnessUpper(Point p, Point a, Point b)
        {
            var edge = b - a;
            double denominator = Dot(edge, edge);
            double t = denominator > 0 ? Clamp01(Dot(p - a, edge) / denominator) : 0;
            return Box.Lerp(new Box(a), new Box(b), t).DistanceUpper(p);
        }

        static double Dot(Point a, Point b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        static Point Cross(Point a, Point b) => new Point(
            a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        static double Clamp01(double value) => Math.Max(0, Math.Min(1, value));
        static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        static double NormUpper(double x, double y, double z)
        {
            double squared = Up(Up(Up(x * x) + Up(y * y)) + Up(z * z));
            return Up(Math.Sqrt(squared));
        }

        // Math.BitIncrement is not available in every supported Unity profile.
        static double Up(double value)
        {
            if (double.IsNaN(value) || value == double.PositiveInfinity) return value;
            if (value == 0) return double.Epsilon;
            long bits = BitConverter.DoubleToInt64Bits(value);
            return BitConverter.Int64BitsToDouble(value > 0 ? bits + 1 : bits - 1);
        }
        static double Down(double value) => -Up(-value);
    }
}
