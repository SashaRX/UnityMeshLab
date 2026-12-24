using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// What quads give a level that triangles do not: their edge loops, the rings and columns the surface was modelled
    /// in. A loop taken out whole joins the quads on its two sides and leaves quads, evenly spaced, where the reducer
    /// takes vertices one at a time and leaves triangles of any shape. A loop goes while every point taken out with it
    /// stays within the error of the edge in its place, the flattest first, and its neighbours wait for the next round, so
    /// a turned leg loses every second ring and not all of them on one side. A loop goes only where it runs through quads
    /// all the way, round to its start or from one open border to another, and no shape edge or seam lies along it; it may
    /// cross them. The reducer goes on from what is left (<see cref="LodChain"/>). Pure data: runs on a worker.
    /// </summary>
    internal sealed class LodQuadLoops
    {
        internal struct Result
        {
            /// <summary>The mesh without the loops, its vertices the features' own (<see cref="LodFeatures.workSource"/>), all of them.</summary>
            public LodSurface surface;
            public int loops;
        }

        // Four corners a face, as the features' vertices; the fourth of a triangle is -1.
        readonly LodFeatures features;
        readonly int[] corners;
        readonly int[] materials;
        readonly int faceCount;
        readonly HashSet<long> shape = new HashSet<long>(PackedKeyComparer.Instance);

        /// <summary>Whether the source has quads at all.</summary>
        internal static bool HasQuads(LodFeatures features) => Array.IndexOf(features.firstHalf, true) >= 0;

        internal LodQuadLoops(LodFeatures features)
        {
            this.features = features;
            var faces = new List<int>(features.workIndices.Length);
            var of = new List<int>(features.firstHalf.Length);
            var w = features.workIndices;
            // A quad's two triangles are passed in one step.
            for (int t = 0; t < features.firstHalf.Length; t += features.firstHalf[t] ? 2 : 1)
            {
                int at = t * 3;
                of.Add(features.workSubmesh[w[at]]);
                // The halves of a quad are its corners 0 1 2 and 0 2 3.
                faces.Add((int)w[at]); faces.Add((int)w[at + 1]); faces.Add((int)w[at + 2]);
                faces.Add(features.firstHalf[t] ? (int)w[at + 5] : -1);
            }
            corners = faces.ToArray();
            materials = of.ToArray();
            faceCount = materials.Length;
            foreach (var (a, b) in features.shapeEdges) shape.Add(Key(a, b));
        }

        /// <summary>
        /// The loops within <paramref name="error"/> taken out until <paramref name="ceiling"/> triangles are left; the
        /// loops' count is zero when none may go.
        /// </summary>
        internal Result Take(float error, int ceiling, CancellationToken cancel)
        {
            var run = new Taking(this, error, cancel);
            int loops = run.Go(ceiling);
            return new Result { loops = loops, surface = loops > 0 ? run.Surface() : null };
        }

        static long Key(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

        /// <summary>The first two faces of an edge and how many there are.</summary>
        struct Sides { public int first, second, count; }

        sealed class Loop
        {
            /// <summary>The vertices along it, by welded position.</summary>
            public readonly List<int> along = new List<int>();
            public readonly List<(int left, int right)> faces = new List<(int, int)>();
            /// <summary>Across it at each vertex: the ends of the edges on its left and on its right.</summary>
            public readonly List<(int left, int right)> across = new List<(int, int)>();
            public bool closed;
            public float error;
            public int order;
        }

        // One taking-out, on copies.
        sealed class Taking
        {
            readonly LodQuadLoops from;
            readonly LodFeatures features;
            readonly int[] corners;
            readonly bool[] gone;
            readonly HashSet<long> shape;
            readonly float error;
            readonly CancellationToken cancel;
            readonly Dictionary<long, Sides> edges = new Dictionary<long, Sides>(PackedKeyComparer.Instance);
            /// <summary>The points taken out between the ends of an edge that is not the source's.</summary>
            readonly Dictionary<long, List<Vector3>> taken = new Dictionary<long, List<Vector3>>(PackedKeyComparer.Instance);
            int triangles;

            internal Taking(LodQuadLoops from, float error, CancellationToken cancel)
            {
                this.from = from; this.error = error; this.cancel = cancel;
                features = from.features;
                corners = (int[])from.corners.Clone();
                gone = new bool[from.faceCount];
                shape = new HashSet<long>(from.shape, PackedKeyComparer.Instance);
                triangles = features.firstHalf.Length;
            }

            int Slot(int face, int corner) => features.workSlot[corners[face * 4 + corner]];
            int Corners(int face) => corners[face * 4 + 3] < 0 ? 3 : 4;
            Vector3 At(int slot) => features.slotPositions[slot];

            internal int Go(int ceiling)
            {
                int loops = 0;
                var busy = new bool[from.faceCount];
                while (triangles > ceiling)
                {
                    cancel.ThrowIfCancellationRequested();
                    CollectEdges();
                    var found = Find();
                    if (found.Count == 0) break;
                    found.Sort((x, y) =>
                    {
                        int byError = x.error.CompareTo(y.error);
                        return byError != 0 ? byError : x.order.CompareTo(y.order);
                    });
                    Array.Clear(busy, 0, busy.Length);
                    int before = loops;
                    foreach (var loop in found)
                    {
                        if (triangles <= ceiling) break;
                        if (loop.faces.Exists(f => busy[f.left] || busy[f.right])) continue;
                        // The loops beside it lie on the edges this one lengthens: their error is another now.
                        foreach (var (left, right) in loop.faces) { MarkAround(left, busy); MarkAround(right, busy); }
                        TakeOut(loop);
                        loops++;
                    }
                    if (loops == before) break;
                }
                return loops;
            }

            void MarkAround(int face, bool[] busy)
            {
                busy[face] = true;
                for (int k = 0; k < 4; k++)
                {
                    var sides = edges[Key(Slot(face, k), Slot(face, (k + 1) % 4))];
                    busy[sides.first] = true;
                    if (sides.count > 1) busy[sides.second] = true;
                }
            }

            void CollectEdges()
            {
                edges.Clear();
                for (int f = 0; f < gone.Length; f++)
                {
                    if (gone[f]) continue;
                    int count = Corners(f);
                    for (int k = 0; k < count; k++)
                    {
                        long key = Key(Slot(f, k), Slot(f, (k + 1) % count));
                        edges.TryGetValue(key, out var sides);
                        if (sides.count == 0) sides.first = f; else if (sides.count == 1) sides.second = f;
                        sides.count++;
                        edges[key] = sides;
                    }
                }
            }

            // Every loop that may go, each edge asked once.
            List<Loop> Find()
            {
                var found = new List<Loop>();
                var seen = new HashSet<long>(PackedKeyComparer.Instance);
                for (int f = 0; f < gone.Length; f++)
                {
                    if ((f & 1023) == 0) cancel.ThrowIfCancellationRequested();
                    if (gone[f] || Corners(f) < 4) continue;
                    for (int k = 0; k < 4; k++)
                    {
                        int a = Slot(f, k), b = Slot(f, (k + 1) % 4);
                        if (!seen.Add(Key(a, b)) || !Passable(a, b)) continue;
                        var loop = Trace(a, b, seen);
                        if (loop == null || !Fits(loop)) continue;
                        loop.order = found.Count;
                        found.Add(loop);
                    }
                }
                return found;
            }

            // An edge between two quads with nothing along it: one smooth surface in one material, no seam.
            bool Passable(int a, int b)
            {
                if (a == b || shape.Contains(Key(a, b)) || !edges.TryGetValue(Key(a, b), out var sides) || sides.count != 2) return false;
                if (sides.first == sides.second || Corners(sides.first) < 4 || Corners(sides.second) < 4) return false;
                return CornerAt(sides.first, a) == CornerAt(sides.second, a) && CornerAt(sides.first, b) == CornerAt(sides.second, b);
            }

            int CornerAt(int face, int slot)
            {
                for (int k = 0; k < 4; k++) if (corners[face * 4 + k] >= 0 && Slot(face, k) == slot) return corners[face * 4 + k];
                return -1;
            }

            // The other neighbour of a quad's corner than the one along the loop.
            int Across(int face, int slot, int along)
            {
                for (int k = 0; k < 4; k++)
                {
                    if (Slot(face, k) != slot) continue;
                    int next = Slot(face, (k + 1) % 4);
                    return next != along ? next : Slot(face, (k + 3) % 4);
                }
                return -1;
            }

            int Other(long key, int face)
            {
                var sides = edges[key];
                return sides.count != 2 ? -1 : sides.first == face ? sides.second : sides.first;
            }

            enum Step { Next, Border, Stop }

            // From b on, where the loop came a → b between two faces: the edge opposite it at b.
            Step Follow(int a, int b, ref int left, ref int right, out int next)
            {
                next = -1;
                long acrossLeft = Key(b, Across(left, b, a)), acrossRight = Key(b, Across(right, b, a));
                if (acrossLeft == acrossRight) return Step.Stop;
                int countLeft = edges[acrossLeft].count, countRight = edges[acrossRight].count;
                if (countLeft == 1 && countRight == 1) return Step.Border;
                if (countLeft != 2 || countRight != 2) return Step.Stop;
                int onLeft = Other(acrossLeft, left), onRight = Other(acrossRight, right);
                if (onLeft == onRight || Corners(onLeft) < 4 || Corners(onRight) < 4) return Step.Stop;
                next = Across(onLeft, b, Across(left, b, a));
                if (next != Across(onRight, b, Across(right, b, a)) || !Passable(b, next)) return Step.Stop;
                left = onLeft; right = onRight;
                return Step.Next;
            }

            // The whole loop through an edge; null when it ends inside the surface. Its edges are marked seen either way.
            Loop Trace(int a, int b, HashSet<long> seen)
            {
                var sides = edges[Key(a, b)];
                var loop = new Loop();
                loop.along.Add(a); loop.along.Add(b);
                loop.faces.Add((sides.first, sides.second));
                bool whole = true;
                var on = new HashSet<int> { a, b };
                for (int way = 0; way < 2 && !loop.closed; way++)
                {
                    int previous = way == 0 ? a : b, to = way == 0 ? b : a;
                    int left = sides.first, right = sides.second;
                    while (true)
                    {
                        var step = Follow(previous, to, ref left, ref right, out int next);
                        if (step == Step.Border) break;
                        if (step == Step.Stop) { whole = false; break; }
                        seen.Add(Key(to, next));
                        if (!on.Add(next))
                        {
                            // Round to its start, on the sides it started with; anything else crosses itself.
                            loop.closed = way == 0 && next == a;
                            whole &= loop.closed;
                            if (loop.closed) loop.faces.Add((left, right));
                            break;
                        }
                        if (way == 0) { loop.along.Add(next); loop.faces.Add((left, right)); }
                        else { loop.along.Insert(0, next); loop.faces.Insert(0, (left, right)); }
                        previous = to; to = next;
                    }
                    if (!whole) return null;
                }
                // A strip twisted once comes back with its sides changed: no left and right to join.
                if (loop.closed)
                {
                    int left = loop.faces[loop.faces.Count - 1].left, right = loop.faces[loop.faces.Count - 1].right;
                    int last = loop.along[loop.along.Count - 1];
                    if (Follow(last, a, ref left, ref right, out int next) != Step.Next || next != b || left != sides.first) return null;
                }
                return loop;
            }

            // Whether the loop may go: its faces are its own, the edges in its place are new, and every point taken out,
            // now or before, is within the error of them.
            bool Fits(Loop loop)
            {
                var own = new HashSet<int>();
                foreach (var (left, right) in loop.faces)
                    if (!own.Add(left) || !own.Add(right)) return false;
                for (int i = 0; i < loop.along.Count; i++)
                {
                    // The edge that starts here, or for the last vertex of an open loop the one that ends here.
                    int edge = Math.Min(i, loop.faces.Count - 1);
                    int slot = loop.along[i], along = edge == i ? loop.along[(i + 1) % loop.along.Count] : loop.along[i - 1];
                    int left = Across(loop.faces[edge].left, slot, along), right = Across(loop.faces[edge].right, slot, along);
                    if (left == right || edges.ContainsKey(Key(left, right))) return false;
                    loop.across.Add((left, right));
                    Vector3 a = At(left), b = At(right);
                    loop.error = Mathf.Max(loop.error, Distance(At(slot), a, b));
                    loop.error = Mathf.Max(loop.error, Mathf.Max(Farthest(Key(slot, left), a, b), Farthest(Key(slot, right), a, b)));
                    if (!(loop.error <= error)) return false;
                }
                return true;
            }

            float Farthest(long edge, Vector3 a, Vector3 b)
            {
                float farthest = 0;
                if (taken.TryGetValue(edge, out var points))
                    foreach (var point in points) farthest = Mathf.Max(farthest, Distance(point, a, b));
                return farthest;
            }

            static float Distance(Vector3 point, Vector3 a, Vector3 b)
            {
                var edge = b - a;
                float t = edge.sqrMagnitude > 0 ? Mathf.Clamp01(Vector3.Dot(point - a, edge) / edge.sqrMagnitude) : 0;
                return (point - (a + edge * t)).magnitude;
            }

            // Each pair of quads along the loop becomes one, the left one: its two corners on the loop are now the right one's far corners.
            void TakeOut(Loop loop)
            {
                for (int i = 0; i < loop.along.Count; i++)
                {
                    int slot = loop.along[i];
                    var (left, right) = loop.across[i];
                    var points = new List<Vector3> { At(slot) };
                    foreach (long half in new[] { Key(slot, left), Key(slot, right) })
                    {
                        if (taken.TryGetValue(half, out var before)) points.AddRange(before);
                        taken.Remove(half);
                        if (shape.Contains(half)) shape.Add(Key(left, right));
                    }
                    taken[Key(left, right)] = points;
                }
                for (int e = 0; e < loop.faces.Count; e++)
                {
                    var (left, right) = loop.faces[e];
                    int next = (e + 1) % loop.along.Count;
                    int atStart = CornerAt(right, loop.across[e].right), atEnd = CornerAt(right, loop.across[next].right);
                    for (int k = 0; k < 4; k++)
                    {
                        int slot = Slot(left, k);
                        if (slot == loop.along[e]) corners[left * 4 + k] = atStart;
                        else if (slot == loop.along[next]) corners[left * 4 + k] = atEnd;
                    }
                    gone[right] = true;
                    triangles -= 2;
                }
            }

            /// <summary>What is left as a source of its own, its quads marked, over all of the features' vertices.</summary>
            internal LodSurface Surface()
            {
                var source = features.surface;
                int submeshes = source.submeshes.Length;
                // A material's quads stand in its first submesh and its triangles behind all of the source's.
                var lists = new List<int>[submeshes * 2];
                for (int s = 0; s < lists.Length; s++) lists[s] = new List<int>();
                for (int f = 0; f < gone.Length; f++)
                {
                    if (gone[f]) continue;
                    int a = corners[f * 4], b = corners[f * 4 + 1], c = corners[f * 4 + 2], d = corners[f * 4 + 3];
                    var list = lists[from.materials[f] + (d < 0 ? submeshes : 0)];
                    list.Add(a); list.Add(b); list.Add(c);
                    if (d >= 0) { list.Add(a); list.Add(c); list.Add(d); }
                }
                var materialOf = new int[lists.Length];
                var quads = new bool[lists.Length];
                for (int s = 0; s < lists.Length; s++) { materialOf[s] = s % submeshes; quads[s] = s < submeshes; }
                var of = features.workSource;
                return new LodSurface(Pick(source.positions, of), Array.ConvertAll(lists, l => l.ToArray()), features.workNormals,
                    Pick(source.uv0, of), Pick(source.uv2, of), Pick(source.colors, of), Pick(source.extra, of), materialOf, quads);
            }

            static T[] Pick<T>(T[] values, int[] of) => values == null ? null : Array.ConvertAll(of, v => values[v]);
        }
    }
}
