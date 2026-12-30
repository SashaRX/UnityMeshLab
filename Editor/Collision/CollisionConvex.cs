using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// A model, or a part of one, as a single convex shape, the collider of what moves: its hull
    /// on a few corners (a box where a box follows it), or the primitive that stands closest to
    /// it, a box, a capsule or a sphere, each around all of its points. Nothing is cut and nothing
    /// is decomposed: a shape that needs more than one is the proxy's or a set of parts each given
    /// its own. One measure (<see cref="CollisionAir"/>) says how far the shape stands from the
    /// model, and the result carries it. Arrays in, arrays out; safe on a worker.
    /// </summary>
    internal static class CollisionConvex
    {
        internal enum Kind { Hull, Box, Capsule, Sphere }

        /// <summary>What is asked for: the hull, the primitive that stands closest, or one primitive by name.</summary>
        internal enum Want { Hull, Primitive, Box, Capsule, Sphere }

        internal struct Settings
        {
            internal Want want;
            /// <summary>
            /// A fraction of the model's diagonal: a hull keeps its corners within half of it, and a
            /// box takes the hull's place where it stands no farther than this from the model.
            /// </summary>
            internal float tolerance;
            /// <summary>Corners of a hull at most.</summary>
            internal int maxVertices;

            internal static Settings Default => new Settings { want = Want.Hull, tolerance = .02f, maxVertices = 16 };
        }

        internal sealed class Result
        {
            internal bool ok;
            internal string error;
            internal Kind kind;
            /// <summary>The shape as a closed mesh, triangles facing outwards.</summary>
            internal Vector3[] positions;
            internal int[] indices;
            /// <summary>A box, a capsule, a sphere: its centre.</summary>
            internal Vector3 center;
            /// <summary>A box: its axes and its size along them. A capsule: its axis is the first.</summary>
            internal Vector3[] axes;
            internal Vector3 size;
            /// <summary>A capsule, a sphere: the radius; a capsule's height is from tip to tip.</summary>
            internal float radius, height;
            /// <summary>Model units: how far the shape stands from the model at most, and the model's diagonal.</summary>
            internal float air, diagonal;
            internal int triangles;
        }

        internal static bool ValidSettings(Settings settings) =>
            settings.tolerance > 0 && settings.tolerance <= .25f && settings.maxVertices >= 4 && settings.maxVertices <= 255;

        // A sphere's and a capsule's mesh: sides around, a multiple of four so that the mesh reaches
        // its bounds along both axes across, and rings from pole to equator.
        internal const int Sides = 12;
        internal const int CapRings = 3;

        static readonly Vector3[] Frame = { Vector3.right, Vector3.up, Vector3.forward };

        internal static Result Build(Vector3[] positions, int[] indices, Settings settings, CancellationToken cancel = default)
        {
            var result = new Result();
            if (!ValidSettings(settings)) { result.error = "Tolerance must be over 0 and at most 25% of the size, corners 4-255"; return result; }
            var repaired = CollisionOpenRepair.Repair(positions, indices, CollisionMeshBuilder.OpenMeshes.CloseHoles, 0, cancel: cancel);
            if (!CollisionShapes.HasArea(repaired.positions, repaired.indices)) { result.error = "The mesh has no faces with area"; return result; }
            // In the node's own space: a box or a capsule lies along the node's axes unless one turned against them is far
            // smaller, and a model of no flat faces (a pram) has no frame of its own worth a tilted box.
            var local = repaired.positions;
            float diagonal = CollisionSimplifier.Diagonal(local);
            if (!(diagonal > 0)) { result.error = "The mesh has no size"; return result; }
            float tolerance = settings.tolerance * diagonal;
            result.diagonal = diagonal;
            var piece = new CollisionPiece(local, repaired.indices);
            var air = new CollisionAir(local, repaired.indices, CollisionPiece.ClosedTriangles(local.Length, repaired.indices));
            var frames = Frames(piece, CollisionFrame.Axes(local, repaired.indices));
            cancel.ThrowIfCancellationRequested();

            Made made;
            switch (settings.want)
            {
                case Want.Hull: made = Hull(piece, air, tolerance, settings.maxVertices); break;
                case Want.Box: made = Box(piece, frames, tolerance); break;
                case Want.Capsule: made = Capsule(piece, frames); break;
                case Want.Sphere: made = Sphere(piece); break;
                default: made = Closest(piece, frames, air, tolerance, cancel); break;
            }
            if (made == null || made.indices.Length == 0) { result.error = "No convex shape could be made of the mesh"; return result; }
            cancel.ThrowIfCancellationRequested();

            result.kind = made.kind;
            result.positions = made.positions;
            result.indices = made.indices;
            result.center = made.center;
            result.axes = made.axes;
            result.size = made.size;
            result.radius = made.radius;
            result.height = made.height;
            result.air = air.Measure(made.positions, made.indices, tolerance, diagonal * 4, true);
            result.triangles = made.indices.Length / 3;
            result.ok = true;
            return result;
        }

        // A shape as it is made.
        sealed class Made
        {
            internal Kind kind;
            internal Vector3[] positions;
            internal int[] indices;
            /// <summary>A round shape's corners on the shape itself, where its mesh stands around it: what the shape is measured by.</summary>
            internal Vector3[] onShape;
            internal Vector3 center, size;
            internal Vector3[] axes = Frame;
            internal float radius, height;
            internal double volume;
        }

        static Made Of(CollisionShapes.Shape shape)
        {
            if (shape == null) return null;
            return new Made
            {
                kind = shape.kind == CollisionShapes.Kind.Box ? Kind.Box : Kind.Hull,
                positions = shape.positions, indices = shape.indices, center = shape.center, size = shape.size, axes = shape.axes ?? Frame,
                volume = (double)shape.size.x * shape.size.y * shape.size.z,
            };
        }

        static Made Hull(CollisionPiece piece, CollisionAir air, float tolerance, int maxVertices) =>
            Of(CollisionShapes.Finish(piece, air, tolerance, maxVertices));

        // The points a shape has to hold: the hull's corners, or every point of a piece without volume.
        static Vector3[] Cloud(CollisionPiece piece) => piece.Flat ? piece.points : piece.hullPoints;

        // The frames a box or a capsule is tried along: the node's, then the model's flat faces and the hull's where they
        // are turned against it.
        static List<Vector3[]> Frames(CollisionPiece piece, Vector3[] model)
        {
            var frames = new List<Vector3[]> { Frame };
            if (!CollisionFrame.IsNodeFrame(model)) frames.Add(model);
            if (piece.Flat) return frames;
            var own = CollisionFrame.Axes(piece.hullPoints, piece.hullTriangles);
            if (!CollisionFrame.IsNodeFrame(own)) frames.Add(own);
            return frames;
        }

        // Of a frame that is not the node's, how much smaller a shape along it has to be to be taken: under this share of
        // the volume. A plank turned in its node is a tenth of its box along the node's axes; a wedge (a pallet truck, a
        // ramp) fits a tilted box a little better, and a tilted box under what stands on the ground is no collider for it.
        const double TurnedShare = .5;

        // The box along the node's axes, or one along a turned frame where that is far smaller.
        static Made Box(CollisionPiece piece, List<Vector3[]> frames, float tolerance)
        {
            var cloud = Cloud(piece);
            if (cloud.Length < 3) return null;
            float thickness = piece.Flat ? tolerance * .5f : 0;
            Made best = null;
            foreach (var frame in frames)
            {
                var box = Of(CollisionShapes.Box(cloud, frame, thickness));
                if (best == null || box.volume < best.volume * TurnedShare) best = box;
            }
            return best;
        }

        // The capsule of least volume among those along the node's axes (along a turned frame's where far smaller):
        // around the smallest circle that holds the points seen along the axis, as long as its round ends need to hold them all.
        static Made Capsule(CollisionPiece piece, List<Vector3[]> frames)
        {
            var cloud = Cloud(piece);
            if (cloud.Length < 2) return null;
            Made best = null;
            foreach (var frame in frames)
            {
                Made along = null;
                for (int k = 0; k < 3; k++)
                {
                    var capsule = Capsule(cloud, frame[k], frame[(k + 1) % 3], frame[(k + 2) % 3]);
                    if (capsule != null && (along == null || capsule.volume < along.volume * .99)) along = capsule;
                }
                if (along != null && (best == null || along.volume < best.volume * TurnedShare)) best = along;
            }
            return best;
        }

        static Made Capsule(Vector3[] cloud, Vector3 along, Vector3 side, Vector3 up)
        {
            var seen = new Vector3[cloud.Length];
            for (int i = 0; i < cloud.Length; i++) seen[i] = new Vector3(Vector3.Dot(cloud[i], side), Vector3.Dot(cloud[i], up), 0);
            var circle = Enclosing(seen);
            double radius = Math.Sqrt(circle.r2);
            if (!(radius > 0)) return null;
            // A point at d from the axis is held by an end whose centre is within sqrt(r² − d²) of it along the axis.
            double low = double.MaxValue, high = double.MinValue;
            for (int i = 0; i < cloud.Length; i++)
            {
                double dx = seen[i].x - circle.x, dy = seen[i].y - circle.y;
                double reach = Math.Sqrt(Math.Max(0, circle.r2 - dx * dx - dy * dy));
                double at = Vector3.Dot(cloud[i], along);
                low = Math.Min(low, at + reach);
                high = Math.Max(high, at - reach);
            }
            if (low > high) low = high = (low + high) * .5;
            var axis = side * (float)circle.x + up * (float)circle.y;
            Vector3 from = axis + along * (float)low, to = axis + along * (float)high;
            float r = (float)radius;
            var made = new Made
            {
                kind = Kind.Capsule, center = (from + to) * .5f, axes = new[] { along, side, up },
                radius = r, height = (float)(high - low) + r * 2,
                volume = Math.PI * radius * radius * (high - low) + 4.0 / 3.0 * Math.PI * radius * radius * radius,
            };
            RoundMesh(made, from, to, r, along, side, up);
            return made;
        }

        static Made Sphere(CollisionPiece piece)
        {
            var cloud = Cloud(piece);
            if (cloud.Length < 2) return null;
            var ball = Enclosing(cloud);
            float r = (float)Math.Sqrt(ball.r2);
            if (!(r > 0)) return null;
            var center = new Vector3((float)ball.x, (float)ball.y, (float)ball.z);
            var made = new Made { kind = Kind.Sphere, center = center, radius = r, height = r * 2, volume = 4.0 / 3.0 * Math.PI * ball.r2 * r };
            RoundMesh(made, center, center, r, Vector3.up, Vector3.forward, Vector3.right);
            return made;
        }

        // Of the box's air, the share a round shape has to stand within to be taken in its place: a ball and a rod stand
        // at a few hundredths of it, a pram at nine tenths, and what rests on the ground rests on a box, not on a ball.
        const float RoundShare = .75f;

        // The primitive that stands closest to the model over its whole surface (the largest distance, at one corner
        // of each, tells a box around a chair from a sphere around it badly): the box unless a round one stands
        // clearly closer, the sphere before the capsule (around a ball the capsule is the sphere again).
        // A round shape is measured as the shape, by corners on it, not by the mesh that stands around it.
        static Made Closest(CollisionPiece piece, List<Vector3[]> frames, CollisionAir air, float tolerance, CancellationToken cancel)
        {
            Made best = null;
            float least = float.MaxValue;
            foreach (var made in new[] { Box(piece, frames, tolerance), Sphere(piece), Capsule(piece, frames) })
            {
                cancel.ThrowIfCancellationRequested();
                if (made == null) continue;
                float mean = air.Mean(made.onShape ?? made.positions, made.indices, tolerance);
                if (best != null && mean >= least * (best.kind == Kind.Box ? RoundShare : .95f)) continue;
                best = made;
                least = mean;
            }
            return best;
        }

        // ── A sphere's and a capsule's mesh ──

        // The round shape as a mesh that holds all of it, so all of the model: corners on the shape would leave the
        // faces between them inside it, and a point of the model outside the mesh. The corners stand out by as much as
        // brings the nearest face out to the shape (the faces' distance grows with the corners').
        static void RoundMesh(Made made, Vector3 from, Vector3 to, float radius, Vector3 along, Vector3 side, Vector3 up)
        {
            Rings(made, from, to, radius, along, side, up);
            made.onShape = made.positions;
            float inside = float.MaxValue;
            for (int i = 0; i + 2 < made.indices.Length; i += 3)
            {
                Vector3 a = made.positions[made.indices[i]], b = made.positions[made.indices[i + 1]], c = made.positions[made.indices[i + 2]];
                var normal = Vector3.Cross(b - a, c - a);
                float length = normal.magnitude;
                if (!(length > 0)) continue;
                inside = Mathf.Min(inside, Mathf.Min(Vector3.Dot(a - from, normal), Vector3.Dot(a - to, normal)) / length);
            }
            if (inside > 0 && inside < radius) Rings(made, from, to, radius * radius / inside, along, side, up);
        }

        // Rings around the axis from one tip to the other: a cap's rings, the other cap's, a sphere's equator once.
        static void Rings(Made made, Vector3 from, Vector3 to, float radius, Vector3 along, Vector3 side, Vector3 up)
        {
            bool sphere = (to - from).sqrMagnitude <= radius * radius * 1e-10f;
            var points = new List<Vector3> { to + along * radius };
            var rings = new List<int>();
            void Ring(Vector3 center, float polar)
            {
                rings.Add(points.Count);
                float across = Mathf.Sin(polar) * radius, forward = Mathf.Cos(polar) * radius;
                for (int s = 0; s < Sides; s++)
                {
                    float turn = Mathf.PI * 2 * s / Sides;
                    points.Add(center + along * forward + (side * Mathf.Cos(turn) + up * Mathf.Sin(turn)) * across);
                }
            }
            for (int ring = 1; ring <= CapRings; ring++) Ring(to, Mathf.PI * .5f * ring / CapRings);
            for (int ring = sphere ? CapRings - 1 : CapRings; ring >= 1; ring--) Ring(from, Mathf.PI - Mathf.PI * .5f * ring / CapRings);
            int last = points.Count;
            points.Add(from - along * radius);

            var faces = new List<int>();
            for (int s = 0; s < Sides; s++)
            {
                int next = (s + 1) % Sides;
                faces.Add(0); faces.Add(rings[0] + s); faces.Add(rings[0] + next);
                for (int ring = 0; ring + 1 < rings.Count; ring++)
                {
                    int a = rings[ring] + s, b = rings[ring] + next, c = rings[ring + 1] + s, d = rings[ring + 1] + next;
                    faces.Add(a); faces.Add(c); faces.Add(d);
                    faces.Add(a); faces.Add(d); faces.Add(b);
                }
                int end = rings[rings.Count - 1];
                faces.Add(last); faces.Add(end + next); faces.Add(end + s);
            }
            made.positions = points.ToArray();
            made.indices = faces.ToArray();
            Outwards(made.positions, made.indices, (from + to) * .5f);
        }

        // Every triangle of a convex shape facing away from a point inside it.
        static void Outwards(Vector3[] positions, int[] indices, Vector3 inside)
        {
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                Vector3 a = positions[indices[i]], b = positions[indices[i + 1]], c = positions[indices[i + 2]];
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), (a + b + c) / 3f - inside) >= 0) continue;
                int swap = indices[i + 1];
                indices[i + 1] = indices[i + 2];
                indices[i + 2] = swap;
            }
        }

        // ── The smallest sphere around points ──

        internal struct Ball
        {
            internal double x, y, z, r2;
        }

        /// <summary>
        /// The smallest sphere that holds every point (for points on one plane, the smallest circle
        /// as a sphere's equator): the points taken in a fixed shuffled order, a point outside the
        /// sphere so far put on the surface of the next. Linear in the points on average.
        /// </summary>
        internal static Ball Enclosing(IReadOnlyList<Vector3> points)
        {
            int n = points.Count;
            if (n == 0) return default;
            var p = new double[n][];
            for (int i = 0; i < n; i++) p[i] = new double[] { points[i].x, points[i].y, points[i].z };
            var random = new System.Random(20261209);
            for (int i = n - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                var swap = p[i]; p[i] = p[j]; p[j] = swap;
            }
            var ball = Through(p[0]);
            for (int i = 1; i < n; i++)
            {
                if (Holds(ball, p[i])) continue;
                ball = Through(p[i]);
                for (int j = 0; j < i; j++)
                {
                    if (Holds(ball, p[j])) continue;
                    ball = Through(p[i], p[j]);
                    for (int k = 0; k < j; k++)
                    {
                        if (Holds(ball, p[k])) continue;
                        ball = Through(p[i], p[j], p[k]);
                        for (int l = 0; l < k; l++)
                            if (!Holds(ball, p[l])) ball = Through(p[i], p[j], p[k], p[l], ball);
                    }
                }
            }
            // Rounding leaves a point a hair outside: the sphere grows to the farthest.
            foreach (var q in p) ball.r2 = Math.Max(ball.r2, Distance2(ball, q));
            return ball;
        }

        static double Distance2(Ball ball, double[] q)
        {
            double dx = q[0] - ball.x, dy = q[1] - ball.y, dz = q[2] - ball.z;
            return dx * dx + dy * dy + dz * dz;
        }

        static bool Holds(Ball ball, double[] q) => Distance2(ball, q) <= ball.r2 * (1 + 1e-10) + 1e-30;

        static Ball Through(double[] a) => new Ball { x = a[0], y = a[1], z = a[2], r2 = 0 };

        static Ball Through(double[] a, double[] b)
        {
            var ball = new Ball { x = (a[0] + b[0]) * .5, y = (a[1] + b[1]) * .5, z = (a[2] + b[2]) * .5 };
            ball.r2 = Distance2(ball, a);
            return ball;
        }

        static Ball Through(double[] a, double[] b, double[] c)
        {
            double ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2];
            double vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
            double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
            double n2 = nx * nx + ny * ny + nz * nz, u2 = ux * ux + uy * uy + uz * uz, v2 = vx * vx + vy * vy + vz * vz;
            if (n2 <= 1e-24 * u2 * v2 || n2 <= 0) return Widest(a, b, c);
            // a + (|v|² (n × u) + |u|² (v × n)) / (2 |n|²): the circle's centre in the points' plane.
            double px = ny * uz - nz * uy, py = nz * ux - nx * uz, pz = nx * uy - ny * ux; // n × u
            double qx = vy * nz - vz * ny, qy = vz * nx - vx * nz, qz = vx * ny - vy * nx; // v × n
            double s = .5 / n2;
            var ball = new Ball
            {
                x = a[0] + (px * v2 + qx * u2) * s,
                y = a[1] + (py * v2 + qy * u2) * s,
                z = a[2] + (pz * v2 + qz * u2) * s,
            };
            ball.r2 = Distance2(ball, a);
            return ball;
        }

        // Three points on one line: the sphere through the two farthest apart.
        static Ball Widest(double[] a, double[] b, double[] c)
        {
            var ab = Through(a, b);
            var ac = Through(a, c);
            var bc = Through(b, c);
            return ab.r2 >= ac.r2 && ab.r2 >= bc.r2 ? ab : ac.r2 >= bc.r2 ? ac : bc;
        }

        // Through four points; on one plane they have no sphere of their own: the one so far, grown to hold the fourth.
        static Ball Through(double[] a, double[] b, double[] c, double[] d, Ball before)
        {
            double ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2];
            double vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
            double wx = d[0] - a[0], wy = d[1] - a[1], wz = d[2] - a[2];
            double u2 = ux * ux + uy * uy + uz * uz, v2 = vx * vx + vy * vy + vz * vz, w2 = wx * wx + wy * wy + wz * wz;
            // v × w, w × u, u × v
            double ax = vy * wz - vz * wy, ay = vz * wx - vx * wz, az = vx * wy - vy * wx;
            double bx = wy * uz - wz * uy, by = wz * ux - wx * uz, bz = wx * uy - wy * ux;
            double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
            double det = ux * ax + uy * ay + uz * az;
            if (Math.Abs(det) <= 1e-12 * Math.Sqrt(u2 * v2 * w2))
            {
                before.r2 = Math.Max(before.r2, Distance2(before, d));
                return before;
            }
            double s = .5 / det;
            var ball = new Ball
            {
                x = a[0] + (ax * u2 + bx * v2 + cx * w2) * s,
                y = a[1] + (ay * u2 + by * v2 + cy * w2) * s,
                z = a[2] + (az * u2 + bz * v2 + cz * w2) * s,
            };
            ball.r2 = Distance2(ball, a);
            return ball;
        }
    }
}
