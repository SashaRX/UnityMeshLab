#if MESHLAB_BURST && MESHLAB_COLLECTIONS
using Unity.Burst;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // TriangleBvhAcceleration.WorstManaged compiled by Burst: for each point, TriangleBvh.AnyWithin against the largest so far,
    // then TriangleBvh.FindNearest, without recursion, the distance to a triangle as the editor's Mono evaluates it
    // (ProbeBurstRays.MonoMath), so the largest is the managed one to the bit. LOD Gen's level distance (LodDistance) runs
    // through it, a range of points per call on the caller's worker threads.
    [InitializeOnLoad]
    internal static class TriangleBvhBurstQueries
    {
        // Deeper trees (a pile of coincident triangles) stay with the managed walk: the kernel's stack is on the stack.
        const int MaxDepth = 1024;

        static TriangleBvhBurstQueries()
        {
            TriangleBvhAcceleration.worst = Worst;
            TriangleBvhAcceleration.enabled = () => BurstCompiler.IsEnabled;
            // Compile the kernel on the main thread, off the load path.
            EditorApplication.delayCall += () => { if (BurstCompiler.IsEnabled) WarmUp(); };
        }

        static void WarmUp()
        {
            var bvh = new TriangleBvh(new[] { Vector3.zero, Vector3.right, Vector3.up }, new[] { 0, 1, 2 });
            long compiled = TriangleBvhAcceleration.CompiledCalls;
            Worst(bvh, new[] { new Vector3(.2f, .2f, -1f), new Vector3(2f, 0, 0) }, 0, 2, 0, null, null);
            if (TriangleBvhAcceleration.CompiledCalls == compiled)
                UvtLog.Warn("[LOD distance] The Burst kernel did not compile; LOD Gen measures levels in C#.");
        }

        internal unsafe struct Tree
        {
            public TriangleBvh.Node* nodes;
            public int* order, triangles;
            public Vector3* vertices;
            public int pathNodes;
        }

        internal unsafe struct Range
        {
            public Vector3* points;
            public float* radius;
            public int* pieceOf;
            public int start, end;
            // In: the largest so far. Out: the largest after the range.
            public float largest;
            public byte native;
        }

        static unsafe float Worst(TriangleBvh tree, Vector3[] points, int start, int end, float largest, float[] radius, int[] pieceOf)
        {
            int pathNodes = tree.PathNodes;
            if (pathNodes > MaxDepth || tree.Nodes == null || tree.Nodes.Length == 0)
                return TriangleBvhAcceleration.WorstManaged(tree, points, start, end, largest, radius, pieceOf);
            var range = new Range { start = start, end = end, largest = largest };
            fixed (TriangleBvh.Node* nodes = tree.Nodes)
            fixed (int* order = tree.TriangleOrder, triangles = tree.Triangles, pieces = pieceOf)
            fixed (Vector3* vertices = tree.Vertices, at = points)
            fixed (float* radii = radius)
            {
                var t = new Tree { nodes = nodes, order = order, triangles = triangles, vertices = vertices, pathNodes = pathNodes };
                range.points = at;
                range.radius = radius == null ? null : radii;
                range.pieceOf = radius == null ? null : pieces;
                Kernel.Worst(&t, &range);
            }
            TriangleBvhAcceleration.Ran(range.native != 0);
            return range.largest;
        }

        [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard, CompileSynchronously = true)]
        internal static unsafe class Kernel
        {
            [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard, CompileSynchronously = true)]
            internal static void Worst(Tree* tree, Range* range)
            {
                range->native = BurstBvh.Native();
                int* stack = stackalloc int[tree->pathNodes + 2];
                float largest = range->largest;
                int hint = -1;   // the triangle that last answered, tried first (TriangleBvhAcceleration.WorstManaged)
                for (int i = range->start; i < range->end; i++)
                {
                    var p = range->points[i];
                    float cap = float.PositiveInfinity;
                    if (range->radius != null) { float r = range->radius[range->pieceOf[i]]; cap = r * r; }
                    if (cap <= largest || largest > 0 && AnyWithin(tree, stack, p, largest, ref hint)) continue;
                    float distSq = Nearest(tree, stack, p, out int nearest);
                    if (nearest >= 0) hint = nearest;
                    largest = Mathf.Max(largest, range->radius != null ? Mathf.Min(distSq, cap) : distSq);
                }
                range->largest = largest;
            }

            // TriangleBvh.AnyWithin(point, distanceSq, ref hint): whether a triangle's nearest point is strictly within
            // distanceSq, the hinted triangle tried first and the one found kept as the hint.
            static bool AnyWithin(Tree* tree, int* stack, Vector3 p, float distanceSq, ref int hint)
            {
                if (hint >= 0)
                {
                    var near = ProbeBurstRays.MonoMath.Closest(p, Vertex(tree, hint, 0), Vertex(tree, hint, 1), Vertex(tree, hint, 2));
                    if (ProbeBurstRays.MonoMath.SqrMagnitude(near - p) < distanceSq) return true;
                }
                int top = 0;
                stack[top++] = 0;
                while (top > 0)
                {
                    var node = tree->nodes[stack[--top]];
                    if (ProbeBurstRays.MonoMath.BoxDistSq(node.bMin, node.bMax, p) >= distanceSq) continue;
                    if (node.left != -1)
                    {
                        int near = node.left, far = node.right;
                        var l = tree->nodes[near];
                        var r = tree->nodes[far];
                        if (ProbeBurstRays.MonoMath.BoxDistSq(r.bMin, r.bMax, p) < ProbeBurstRays.MonoMath.BoxDistSq(l.bMin, l.bMax, p))
                        {
                            int swap = near; near = far; far = swap;
                        }
                        stack[top++] = far;
                        stack[top++] = near;
                        continue;
                    }
                    for (int i = node.triStart; i < node.triStart + node.triCount; i++)
                    {
                        int f = tree->order[i];
                        var closest = ProbeBurstRays.MonoMath.Closest(p, Vertex(tree, f, 0), Vertex(tree, f, 1), Vertex(tree, f, 2));
                        if (ProbeBurstRays.MonoMath.SqrMagnitude(closest - p) < distanceSq) { hint = f; return true; }
                    }
                }
                return false;
            }

            // TriangleBvh.FindNearest's squared distance: a node pruned when its box is no nearer than the best so far, the
            // child with the nearer box first.
            static float Nearest(Tree* tree, int* stack, Vector3 p, out int triangle)
            {
                float best = float.MaxValue;
                triangle = -1;
                int top = 0;
                stack[top++] = 0;
                while (top > 0)
                {
                    var node = tree->nodes[stack[--top]];
                    if (ProbeBurstRays.MonoMath.BoxDistSq(node.bMin, node.bMax, p) >= best) continue;
                    if (node.left == -1)
                    {
                        for (int i = node.triStart; i < node.triStart + node.triCount; i++)
                        {
                            int f = tree->order[i];
                            var closest = ProbeBurstRays.MonoMath.Closest(p, Vertex(tree, f, 0), Vertex(tree, f, 1), Vertex(tree, f, 2));
                            float dSq = ProbeBurstRays.MonoMath.SqrMagnitude(closest - p);
                            if (dSq < best) { best = dSq; triangle = f; }
                        }
                        continue;
                    }
                    var l = tree->nodes[node.left];
                    var r = tree->nodes[node.right];
                    float dL = ProbeBurstRays.MonoMath.BoxDistSq(l.bMin, l.bMax, p);
                    float dR = ProbeBurstRays.MonoMath.BoxDistSq(r.bMin, r.bMax, p);
                    stack[top++] = dL < dR ? node.right : node.left;
                    stack[top++] = dL < dR ? node.left : node.right;
                }
                return best;
            }

            static Vector3 Vertex(Tree* tree, int f, int corner) => tree->vertices[tree->triangles[f * 3 + corner]];
        }
    }
}
#endif
