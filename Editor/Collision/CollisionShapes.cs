using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// A model's collider as a few simple convex shapes, built the way it is built by hand: the
    /// model's separate elements, each one shape while a convex shape follows it, cut by planes
    /// along the model's own axes where it does not, the pieces joined again wherever one shape
    /// follows both. One measure decides every step (<see cref="CollisionAir"/>: how far a shape
    /// stands in the air around the model) against one tolerance, so a gap narrower than twice the
    /// tolerance is closed and a wider one stays open. A shape is a box along the model's axes when
    /// a box follows the piece, else a convex hull of a few corners. Arrays in, arrays out, no
    /// native code: safe on a worker.
    /// </summary>
    internal static class CollisionShapes
    {
        internal struct Settings
        {
            /// <summary>How far a shape may stand from the model, as a fraction of the model's diagonal.</summary>
            internal float tolerance;
            /// <summary>Shapes at most; over it the nearest are joined beyond the tolerance, and the result says how far.</summary>
            internal int maxShapes;
            /// <summary>Parts smaller than this fraction of the diagonal get no shape of their own.</summary>
            internal float minDetail;
            /// <summary>Corners of a hull at most.</summary>
            internal int maxVertices;

            internal static Settings Default => new Settings { tolerance = .015f, maxShapes = 32, minDetail = .04f, maxVertices = 16 };
        }

        internal enum Kind { Box, Hull }

        internal sealed class Shape
        {
            internal Kind kind;
            /// <summary>The shape as a closed mesh, triangles facing outwards.</summary>
            internal Vector3[] positions;
            internal int[] indices;
            /// <summary>A box: its centre, its size along <see cref="axes"/>.</summary>
            internal Vector3 center, size;
            internal Vector3[] axes;
        }

        internal sealed class Result
        {
            internal bool ok;
            internal string error;
            internal List<Shape> shapes = new List<Shape>();
            /// <summary>Separate elements of the model, pieces after the cuts, pieces inside another's shape, small parts left out.</summary>
            internal int elements, pieces, absorbed, leftOut;
            /// <summary>Model units: the tolerance asked for, and the one the shapes were joined at to fit Max Shapes.</summary>
            internal float tolerance, joinedAt;
            internal int boxes, hulls, triangles;
        }

        internal static bool ValidSettings(Settings settings) =>
            settings.tolerance > 0 && settings.tolerance <= .25f && settings.maxShapes >= 1 &&
            settings.minDetail >= 0 && settings.minDetail <= .5f && settings.maxVertices >= 4 && settings.maxVertices <= 255;

        // Pieces of one element at most while cutting: past it a piece is taken as it is.
        const int MaxPieces = 200;

        /// <param name="progress">Called with 0-1 as the stages pass, from the calling thread.</param>
        internal static Result Build(Vector3[] positions, int[] indices, Settings settings, CancellationToken cancel = default, Action<float> progress = null)
        {
            var result = new Result();
            if (!ValidSettings(settings)) { result.error = "Tolerance must be over 0 and at most 25% of the size, Max Shapes 1 or more, corners 4-255"; return result; }
            var mesh = CollisionFramed.Read(positions, indices, cancel);
            if (mesh.error != null) { result.error = mesh.error; return result; }
            var air = mesh.air;
            float diagonal = mesh.diagonal, tolerance = settings.tolerance * diagonal;
            result.tolerance = result.joinedAt = tolerance;

            progress?.Invoke(.05f);
            var elements = CollisionPiece.Islands(mesh.positions, mesh.indices);
            result.elements = elements.Count;
            var pieces = Split(elements, air, tolerance, cancel);
            result.pieces = pieces.Count;
            progress?.Invoke(.5f);

            float detail = settings.minDetail * diagonal;
            result.absorbed = Absorb(pieces, tolerance);
            Join(pieces, air, tolerance, tolerance, detail, cancel);
            // Only when every part is small is the model made of its small parts.
            if (pieces.Exists(p => p.Diagonal >= detail))
                result.leftOut = pieces.RemoveAll(p => p.Diagonal < detail);
            float limit = tolerance;
            while (pieces.Count > settings.maxShapes && limit < diagonal)
            {
                cancel.ThrowIfCancellationRequested();
                limit *= 1.5f;
                Join(pieces, air, tolerance, limit, 0, cancel, settings.maxShapes);
                result.joinedAt = limit;
            }

            progress?.Invoke(.9f);
            foreach (var piece in pieces)
            {
                cancel.ThrowIfCancellationRequested();
                var shape = Finish(piece, air, tolerance, settings.maxVertices);
                if (shape == null) continue;
                ToNode(shape, mesh.axes);
                result.shapes.Add(shape);
                if (shape.kind == Kind.Box) result.boxes++; else result.hulls++;
                result.triangles += shape.indices.Length / 3;
            }
            result.ok = result.shapes.Count > 0;
            if (!result.ok) result.error = "No shape could be made of the mesh";
            return result;
        }

        internal static bool HasArea(Vector3[] positions, int[] indices)
        {
            float diagonal = CollisionSimplifier.Diagonal(positions);
            for (int i = 0; i + 2 < indices.Length; i += 3)
                if (Vector3.Cross(positions[indices[i + 1]] - positions[indices[i]], positions[indices[i + 2]] - positions[indices[i]]).magnitude > diagonal * diagonal * 1e-10f) return true;
            return false;
        }

        /// <summary>A point along the axes, and back in the frame the axes are given in.</summary>
        internal static Vector3 Local(Vector3 p, Vector3[] axes) => new Vector3(Vector3.Dot(p, axes[0]), Vector3.Dot(p, axes[1]), Vector3.Dot(p, axes[2]));
        internal static Vector3 World(Vector3 p, Vector3[] axes) => axes[0] * p.x + axes[1] * p.y + axes[2] * p.z;
        internal static Vector3 WorldDirection(Vector3 d, Vector3[] axes) => MeshGeometry.UnitDirection(World(d, axes));

        /// <summary>A shape made along the axes, put into the frame they are given in: the node's.</summary>
        internal static void ToNode(Shape shape, Vector3[] axes)
        {
            for (int v = 0; v < shape.positions.Length; v++) shape.positions[v] = World(shape.positions[v], axes);
            shape.center = World(shape.center, axes);
            shape.axes = Array.ConvertAll(shape.axes, axis => WorldDirection(axis, axes));
        }

        // ── Cutting ──

        internal static bool Follows(CollisionPiece piece, CollisionAir air, float tolerance)
        {
            if (piece.Diagonal <= tolerance * 2) return true;
            if (piece.air < 0) piece.air = Air(piece, air, tolerance, tolerance, tolerance);
            return piece.air <= tolerance;
        }

        static bool FollowsQuick(CollisionPiece piece, CollisionAir air, float tolerance) =>
            piece.Diagonal <= tolerance * 2 || Air(piece, air, tolerance, tolerance, tolerance, false, true) <= tolerance;

        /// <summary>
        /// The air under the shape a piece takes: its hull, or for a piece without volume (a card, an
        /// L-shaped plate without thickness) the thin box it becomes, which stands in the air over
        /// whatever the plate leaves open.
        /// </summary>
        internal static float Air(CollisionPiece piece, CollisionAir air, float tolerance, float spacing, float limit, bool whole = false, bool quick = false)
        {
            if (!piece.Flat) return air.Measure(piece.hullPoints, piece.hullTriangles, spacing, limit, whole, quick);
            var sheet = Sheet(piece, tolerance);
            return sheet == null ? 0 : air.Measure(sheet.positions, sheet.indices, spacing, limit, whole, quick);
        }

        // Every index on the pool's threads. A cancel ends it as one OperationCanceledException, whichever
        // body saw it first: the loop wraps what its bodies throw.
        internal static void Each(int count, CancellationToken cancel, Action<int> body)
        {
            try
            {
                Parallel.For(0, count, new ParallelOptions { CancellationToken = cancel }, body);
            }
            catch (AggregateException) when (cancel.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancel);
            }
            catch (AggregateException failed)
            {
                var causes = failed.Flatten().InnerExceptions;
                ExceptionDispatchInfo.Capture(causes.FirstOrDefault(cause => cause is OperationCanceledException) ?? causes[0]).Throw();
            }
        }

        // Long work of uneven length, a part or a mesh of the model: each item started in the order given as a core gets
        // free, one core left to the editor; in turn on this thread for work of which two may not run at once. What a body
        // throws comes out as it was thrown, a cancel before anything else: a cancel stays a cancel, a stall a stall.
        internal static void EachLong(IEnumerable<int> items, CancellationToken cancel, Action<int> body, bool inTurn = false)
        {
            if (inTurn)
            {
                foreach (int item in items)
                {
                    cancel.ThrowIfCancellationRequested();
                    body(item);
                }
                cancel.ThrowIfCancellationRequested();
                return;
            }
            var options = new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Mathf.Max(1, Environment.ProcessorCount - 1) };
            try
            {
                Parallel.ForEach(Partitioner.Create(items, EnumerablePartitionerOptions.NoBuffering), options, item =>
                {
                    cancel.ThrowIfCancellationRequested();
                    body(item);
                });
                cancel.ThrowIfCancellationRequested();
            }
            catch (AggregateException) when (cancel.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancel);
            }
            catch (AggregateException failed)
            {
                var causes = failed.Flatten().InnerExceptions;
                ExceptionDispatchInfo.Capture(causes.FirstOrDefault(cause => cause is OperationCanceledException) ?? causes[0]).Throw();
            }
        }

        // Elements are cut apart from each other, each on a thread of the pool; the pieces come back in the elements' order.
        static List<CollisionPiece> Split(List<CollisionPiece> elements, CollisionAir air, float tolerance, CancellationToken cancel)
        {
            var parts = new List<CollisionPiece>[elements.Count];
            Each(elements.Count, cancel, e => parts[e] = Split(elements[e], air, tolerance, MaxPieces, cancel));
            var done = new List<CollisionPiece>();
            foreach (var list in parts) done.AddRange(list);
            return done;
        }

        static List<CollisionPiece> Split(CollisionPiece element, CollisionAir air, float tolerance, int budget, CancellationToken cancel)
        {
            var done = new List<CollisionPiece>();
            var open = new Stack<CollisionPiece>();
            open.Push(element);
            while (open.Count > 0)
            {
                cancel.ThrowIfCancellationRequested();
                var piece = open.Pop();
                if (Follows(piece, air, tolerance) || done.Count + open.Count >= budget || !Cut(piece, air, tolerance, out var low, out var high))
                {
                    done.Add(piece);
                    continue;
                }
                var parts = CollisionPiece.Islands(high.points, high.triangles);
                parts.AddRange(CollisionPiece.Islands(low.points, low.triangles));
                foreach (var part in parts) open.Push(part);
            }
            return done;
        }

        /// <summary>
        /// One cut of a piece no convex shape follows. First the largest slab at one of its six
        /// sides that a shape does follow (a wall, a top, a leg's length): the cut a modeller makes.
        /// With no such slab, the cut through the middle that leaves the least air.
        /// </summary>
        static bool Cut(CollisionPiece piece, CollisionAir air, float tolerance, out CollisionPiece low, out CollisionPiece high)
        {
            low = high = null;
            float epsilon = tolerance * .05f;
            float bestArea = 0;
            var places = new List<float>[3];
            for (int axis = 0; axis < 3; axis++)
            {
                var at = places[axis] = Places(piece, axis, tolerance);
                if (at.Count == 0) continue;
                for (int end = 0; end < 2; end++)
                {
                    // The farthest place from this end whose slab a shape still follows.
                    int from = 0, to = at.Count - 1, found = -1;
                    CollisionPiece slab = null, rest = null;
                    while (from <= to)
                    {
                        int middle = (from + to) / 2;
                        int place = end == 0 ? middle : at.Count - 1 - middle;
                        piece.Cut(axis, at[place], epsilon, out var a, out var b);
                        var near = end == 0 ? a : b;
                        var far = end == 0 ? b : a;
                        if (near != null && far != null && FollowsQuick(near, air, tolerance))
                        {
                            found = middle; slab = near; rest = far;
                            from = middle + 1;
                        }
                        else to = middle - 1;
                    }
                    // The search looked at a few points: the slab it found is measured in full.
                    if (found < 0 || !Follows(slab, air, tolerance)) continue;
                    float area = slab.Area();
                    if (area > bestArea) { bestArea = area; low = slab; high = rest; }
                }
            }
            if (low != null) return true;

            float best = float.MaxValue;
            var size = piece.max - piece.min;
            for (int axis = 0; axis < 3; axis++)
            {
                if (size[axis] <= tolerance) continue;
                float middle = (piece.min[axis] + piece.max[axis]) * .5f;
                float at = middle;
                float nearest = float.MaxValue;
                foreach (float place in places[axis])
                    if (Mathf.Abs(place - middle) < nearest) { nearest = Mathf.Abs(place - middle); at = place; }
                // A place far off the middle cuts a sliver: the middle itself then.
                if (nearest > size[axis] * .25f) at = middle;
                piece.Cut(axis, at, epsilon, out var a, out var b);
                if (a == null || b == null) continue;
                float left = Air(a, air, tolerance, tolerance * 2, tolerance, true);
                float right = Air(b, air, tolerance, tolerance * 2, tolerance, true);
                // The longer side first among equals: a cut across the length halves the piece.
                float score = Mathf.Max(left, right) - size[axis] * 1e-3f;
                if (score < best) { best = score; low = a; high = b; }
            }
            return low != null;
        }

        /// <summary>Where a piece may be cut across an axis: at its own vertices, apart from its two ends.</summary>
        static List<float> Places(CollisionPiece piece, int axis, float tolerance)
        {
            var all = new List<float>(piece.points.Length);
            float margin = tolerance * .5f;
            foreach (var p in piece.points)
                if (p[axis] > piece.min[axis] + margin && p[axis] < piece.max[axis] - margin) all.Add(p[axis]);
            all.Sort();
            var places = new List<float>();
            float apart = tolerance * .25f;
            foreach (float value in all)
                if (places.Count == 0 || value - places[places.Count - 1] > apart) places.Add(value);
            return places;
        }

        // ── Joining ──

        /// <summary>Pieces that lie inside a larger piece's hull (a bolt in a plate) go: its shape covers them.</summary>
        internal static int Absorb(List<CollisionPiece> pieces, float tolerance)
        {
            pieces.Sort((a, b) => b.volume.CompareTo(a.volume));
            var dead = new bool[pieces.Count];
            int absorbed = 0;
            for (int i = 0; i < pieces.Count; i++)
            {
                if (dead[i] || pieces[i].Flat) continue;
                var planes = Planes(pieces[i].hullPoints, pieces[i].hullTriangles);
                for (int j = i + 1; j < pieces.Count; j++)
                {
                    if (dead[j] || Gap(pieces[i], pieces[j]) > 0) continue;
                    var points = pieces[j].Flat ? pieces[j].points : pieces[j].hullPoints;
                    bool inside = true;
                    foreach (var p in points)
                        if (Outside(planes, p) > tolerance) { inside = false; break; }
                    if (inside) { dead[j] = true; absorbed++; }
                }
            }
            for (int i = pieces.Count - 1; i >= 0; i--) if (dead[i]) pieces.RemoveAt(i);
            return absorbed;
        }

        sealed class Pair
        {
            internal int a, b;
            internal float air;
            internal double added;
            internal CollisionPiece joined;
        }

        /// <summary>
        /// Joins two pieces while one shape follows both within <paramref name="limit"/>, the pair
        /// with the least air first. A part smaller than <paramref name="detail"/> joins only another
        /// small part, so a bolt does not bend the box of its plate. With <paramref name="stopAt"/>,
        /// stops once that many pieces are left.
        /// </summary>
        internal static void Join(List<CollisionPiece> pieces, CollisionAir air, float spacing, float limit, float detail, CancellationToken cancel, int stopAt = 0)
        {
            var all = new List<CollisionPiece>(pieces);
            var alive = new List<bool>(all.Count);
            for (int i = 0; i < all.Count; i++) alive.Add(true);
            int left = all.Count;
            var pairs = new List<Pair>();
            var near = new List<(int, int)>();
            for (int i = 0; i < all.Count; i++)
                for (int j = i + 1; j < all.Count; j++)
                    if (MayJoin(all[i], all[j])) near.Add((i, j));
            var first = new Pair[near.Count];
            Each(near.Count, cancel, n => first[n] = Joined(near[n].Item1, near[n].Item2));
            foreach (var pair in first) if (pair != null) pairs.Add(pair);
            while (pairs.Count > 0 && (stopAt == 0 || left > stopAt))
            {
                cancel.ThrowIfCancellationRequested();
                int pick = -1;
                for (int i = 0; i < pairs.Count; i++)
                {
                    var pair = pairs[i];
                    if (!alive[pair.a] || !alive[pair.b]) continue;
                    if (pick < 0 || pair.air < pairs[pick].air || pair.air == pairs[pick].air && pair.added < pairs[pick].added) pick = i;
                }
                if (pick < 0) break;
                var best = pairs[pick];
                alive[best.a] = alive[best.b] = false;
                pairs.RemoveAll(p => !alive[p.a] || !alive[p.b]);
                int index = all.Count;
                all.Add(best.joined);
                alive.Add(true);
                left--;
                // The new piece against every piece left, measured on the pool's threads (the measures are the
                // join's time) and added in the pieces' order, so the pick among equals stays as it was.
                near.Clear();
                for (int k = 0; k < index; k++) if (alive[k] && MayJoin(all[k], all[index])) near.Add((k, index));
                var next = new Pair[near.Count];
                if (next.Length == 1) next[0] = Joined(near[0].Item1, near[0].Item2);
                else Each(next.Length, cancel, n => next[n] = Joined(near[n].Item1, near[n].Item2));
                foreach (var pair in next) if (pair != null) pairs.Add(pair);
            }
            pieces.Clear();
            for (int i = 0; i < all.Count; i++) if (alive[i]) pieces.Add(all[i]);

            bool MayJoin(CollisionPiece a, CollisionPiece b) =>
                Gap(a, b) <= limit * 2 && !(detail > 0 && (a.Diagonal < detail) != (b.Diagonal < detail));

            Pair Joined(int i, int j)
            {
                var a = all[i];
                var b = all[j];
                var points = new List<Vector3>(a.Flat ? a.points : a.hullPoints);
                points.AddRange(b.Flat ? b.points : b.hullPoints);
                var joined = new CollisionPiece(points.ToArray(), Array.Empty<int>());
                float measured = Air(joined, air, spacing, spacing, limit);
                if (measured > limit) return null;
                joined.air = measured;
                return new Pair { a = i, b = j, air = measured, added = joined.volume - a.volume - b.volume, joined = joined };
            }
        }

        static float Gap(CollisionPiece a, CollisionPiece b)
        {
            float gap = 0;
            for (int axis = 0; axis < 3; axis++)
                gap = Mathf.Max(gap, Mathf.Max(a.min[axis] - b.max[axis], b.min[axis] - a.max[axis]));
            return gap;
        }

        static Vector4[] Planes(Vector3[] points, int[] triangles)
        {
            var planes = new Vector4[triangles.Length / 3];
            for (int t = 0; t < planes.Length; t++)
            {
                var a = points[triangles[t * 3]];
                var n = MeshGeometry.UnitDirection(Vector3.Cross(points[triangles[t * 3 + 1]] - a, points[triangles[t * 3 + 2]] - a));
                planes[t] = new Vector4(n.x, n.y, n.z, Vector3.Dot(n, a));
            }
            return planes;
        }

        /// <summary>How far outside the planes a point is; 0 or less inside.</summary>
        static float Outside(Vector4[] planes, Vector3 p)
        {
            float outside = float.MinValue;
            foreach (var plane in planes)
                outside = Mathf.Max(outside, plane.x * p.x + plane.y * p.y + plane.z * p.z - plane.w);
            return outside;
        }

        // ── Shapes ──

        static readonly Vector3[] Frame = { Vector3.right, Vector3.up, Vector3.forward };

        internal static Shape Finish(CollisionPiece piece, CollisionAir air, float tolerance, int maxVertices)
        {
            if (piece.Flat) return Sheet(piece, tolerance);
            // A box along the model's axes, then one along the piece's own flat faces.
            var box = Box(piece.hullPoints, Frame, 0);
            if (air.Measure(box.positions, box.indices, tolerance, tolerance) <= tolerance) return box;
            var own = CollisionFrame.Axes(piece.hullPoints, piece.hullTriangles);
            if (!CollisionFrame.IsNodeFrame(own))
            {
                box = Box(piece.hullPoints, own, 0);
                if (air.Measure(box.positions, box.indices, tolerance, tolerance) <= tolerance) return box;
            }
            return Hull(piece, tolerance, maxVertices);
        }

        /// <summary>
        /// A piece without volume (a card, a plane) as a thin box in its own plane: along the model's
        /// axes when its outline lies along them, else the rectangle of least area around the outline.
        /// </summary>
        static Shape Sheet(CollisionPiece piece, float tolerance)
        {
            var points = piece.points;
            if (points.Length < 3) return null;
            var size = piece.max - piece.min;
            int thin = size.x <= size.y ? 0 : 1;
            if (size.z < size[thin]) thin = 2;
            Vector3 normal;
            if (size[thin] <= tolerance * .1f)
            {
                normal = Frame[thin];
                var along = Box(points, Frame, tolerance * .5f);
                var least = MinimalBox.AlongSide(points, normal);
                if (least.axes == null) return along;
                // The model's axes unless a turned rectangle is clearly smaller.
                var turned = least.Size;
                float area = size[(thin + 1) % 3] * size[(thin + 2) % 3];
                return turned.x * turned.z < area * .99f ? Box(points, least.axes, tolerance * .5f) : along;
            }
            // Not across an axis: its plane from the two points farthest apart and the one farthest from their line.
            Vector3 a = points[0], b = points[0];
            foreach (var p in points) if ((p - a).sqrMagnitude > (b - a).sqrMagnitude) b = p;
            foreach (var p in points) if ((p - b).sqrMagnitude > (a - b).sqrMagnitude) a = p;
            var line = MeshGeometry.UnitDirection(b - a);
            normal = Vector3.zero;
            foreach (var p in points)
            {
                var n = Vector3.Cross(line, p - a);
                if (n.sqrMagnitude > normal.sqrMagnitude) normal = n;
            }
            normal = MeshGeometry.UnitDirection(normal);
            if (line == Vector3.zero || normal == Vector3.zero) return null;
            var box = MinimalBox.AlongSide(points, normal);
            return box.axes == null ? null : Box(points, box.axes, tolerance * .5f);
        }

        /// <summary>The points' box along the axes, no side thinner than <paramref name="thickness"/>.</summary>
        internal static Shape Box(IReadOnlyList<Vector3> points, Vector3[] axes, float thickness)
        {
            var bounds = CollisionFrame.Bounds(points, axes);
            var center = (bounds.min + bounds.max) * .5f;
            var half = Vector3.Max((bounds.max - bounds.min) * .5f, Vector3.one * (thickness * .5f));
            var corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
                corners[i] = bounds.Point(center + new Vector3((i & 1) == 0 ? -half.x : half.x, (i & 2) == 0 ? -half.y : half.y, (i & 4) == 0 ? -half.z : half.z));
            return new Shape { kind = Kind.Box, positions = corners, indices = (int[])BoxTriangles.Clone(), center = bounds.Point(center), size = half * 2, axes = axes };
        }

        // Outwards for right-handed axes (Cross(b − a, c − a) away from the centre).
        static readonly int[] BoxTriangles =
        {
            0, 4, 6, 0, 6, 2, // −x
            1, 3, 7, 1, 7, 5, // +x
            0, 1, 5, 0, 5, 4, // −y
            2, 6, 7, 2, 7, 3, // +y
            0, 2, 3, 0, 3, 1, // −z
            4, 5, 7, 4, 7, 6, // +z
        };

        /// <summary>
        /// Four corners of the piece's hull that span a volume: the two farthest apart along its longest
        /// side, the corner farthest from their line, the corner farthest from the plane of the three.
        /// </summary>
        static List<int> Spanning(CollisionPiece piece)
        {
            var all = piece.hullPoints;
            var extent = piece.max - piece.min;
            int axis = extent.x >= extent.y ? 0 : 1;
            if (extent.z > extent[axis]) axis = 2;
            int first = 0, second = 0;
            for (int v = 1; v < all.Length; v++)
            {
                if (all[v][axis] < all[first][axis]) first = v;
                if (all[v][axis] > all[second][axis]) second = v;
            }
            var four = new List<int> { first };
            if (second != first) four.Add(second);
            var line = MeshGeometry.UnitDirection(all[second] - all[first]);
            int third = -1, fourth = -1;
            float farthest = 0;
            for (int v = 0; v < all.Length; v++)
            {
                float off = Vector3.Cross(line, all[v] - all[first]).sqrMagnitude;
                if (off > farthest) { farthest = off; third = v; }
            }
            if (third < 0) return four;
            four.Add(third);
            var normal = MeshGeometry.UnitDirection(Vector3.Cross(line, all[third] - all[first]));
            farthest = 0;
            for (int v = 0; v < all.Length; v++)
            {
                float off = Mathf.Abs(Vector3.Dot(normal, all[v] - all[first]));
                if (off > farthest) { farthest = off; fourth = v; }
            }
            if (fourth >= 0) four.Add(fourth);
            return four;
        }

        /// <summary>
        /// The piece's hull on as few of its corners as keep the others within half the tolerance, and
        /// never more than <paramref name="maxVertices"/>: from the corners farthest along the model's
        /// axes (the hull then reaches as far as the piece along each), the corner left farthest
        /// outside is added.
        /// </summary>
        static Shape Hull(CollisionPiece piece, float tolerance, int maxVertices)
        {
            var all = piece.hullPoints;
            var seed = new List<int>();
            for (int axis = 0; axis < 3; axis++)
                for (int end = 0; end < 2; end++)
                {
                    int pick = 0;
                    for (int v = 1; v < all.Length; v++)
                        if (end == 0 ? all[v][axis] < all[pick][axis] : all[v][axis] > all[pick][axis]) pick = v;
                    if (!seed.Contains(pick)) seed.Add(pick);
                }
            // Fewer corners allowed than the axes have ends: four that span a volume.
            if (seed.Count > maxVertices) seed = Spanning(piece);
            var chosen = new List<Vector3>();
            var taken = new bool[all.Length];
            foreach (int pick in seed) { taken[pick] = true; chosen.Add(all[pick]); }
            Vector3[] points;
            int[] triangles;
            while (true)
            {
                bool built = ConvexHull.Build(chosen, out var hullPoints, out var hullTriangles);
                int far = -1;
                float distance = built ? tolerance * .5f : -1;
                if (built)
                {
                    var planes = Planes(hullPoints, hullTriangles);
                    for (int v = 0; v < all.Length; v++)
                    {
                        if (taken[v]) continue;
                        float outside = Outside(planes, all[v]);
                        if (outside > distance) { distance = outside; far = v; }
                    }
                    if (far < 0 || chosen.Count >= maxVertices) { points = hullPoints; triangles = hullTriangles; break; }
                }
                else
                {
                    // The corners so far span no volume a hull can be built on: any corner off them, and
                    // where the corners allowed give no hull at all (a piece a hair thick), the piece's box.
                    for (int v = 0; v < all.Length && far < 0; v++) if (!taken[v]) far = v;
                    if (far < 0 || chosen.Count >= maxVertices) return Box(all, Frame, 0);
                }
                taken[far] = true;
                chosen.Add(all[far]);
            }
            var center = (piece.min + piece.max) * .5f;
            return new Shape { kind = Kind.Hull, positions = (Vector3[])points.Clone(), indices = (int[])triangles.Clone(), center = center, size = piece.max - piece.min, axes = Frame };
        }
    }
}
