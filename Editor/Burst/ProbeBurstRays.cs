#if MESHLAB_BURST && MESHLAB_COLLECTIONS
using Unity.Burst;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // ProbeGeometryIndex's rays and nearest-surface queries compiled by Burst: TriangleBvh.RaycastInGroups and
    // FindNearestInGroups step for step (the same nodes in the same order, the nearer child first), so each query gets the
    // managed answer. Rays call TriangleBvh's own RayEntersAabb and Watertight; the distance to a triangle is TriangleBvh's
    // ClosestPointOnTriangle as the editor's Mono evaluates it (below). A direct call: it runs on the probe run's worker.
    [InitializeOnLoad]
    internal static class ProbeBurstRays
    {
        // Deeper trees (a pile of coincident triangles) stay with the managed walk: the kernel's stack is on the stack.
        const int MaxDepth = 1024;

        static ProbeBurstRays()
        {
            ProbeRayAcceleration.ray = Ray;
            ProbeRayAcceleration.nearest = Nearest;
            ProbeRayAcceleration.enabled = () => BurstCompiler.IsEnabled;
            ProbeRayAcceleration.beginTestScope = () => ReverseUvRasterAcceleration.beginTestScope?.Invoke();
            // Compile the kernels on the main thread, off the load path.
            EditorApplication.delayCall += () => { if (BurstCompiler.IsEnabled) WarmUp(); };
        }

        static void WarmUp()
        {
            var bvh = new TriangleBvh(new[] { Vector3.zero, Vector3.right, Vector3.up }, new[] { 0, 1, 2 });
            var sources = new[] { 0 };
            var query = new ProbeRayAcceleration.Query
            {
                origin = new Vector3(.2f, .2f, -1f), direction = Vector3.forward, reach = 10f, pathNodes = bvh.PathNodes,
            };
            Ray(bvh, sources, null, in query);
            Nearest(bvh, sources, new byte[] { 1 }, in query);
        }

        internal unsafe struct Tree
        {
            public TriangleBvh.Node* nodes;
            public int* order, triangles, sources;
            public Vector3* vertices;
            // Per source from firstSource, 1 when the query takes it; null: every source.
            public byte* accept;
            public int acceptLength, firstSource;
        }

        internal struct Result
        {
            public int triangle;
            public float t, distSq;
            public Vector3 point;
            public byte native;
        }

        static ProbeRayAcceleration.Answer Ray(TriangleBvh bvh, int[] sources, byte[] accept, in ProbeRayAcceleration.Query query) =>
            query.pathNodes > MaxDepth ? ProbeRayAcceleration.ManagedRay(bvh, sources, accept, in query) : Run(bvh, sources, accept, in query, false);

        static ProbeRayAcceleration.Answer Nearest(TriangleBvh bvh, int[] sources, byte[] accept, in ProbeRayAcceleration.Query query) =>
            query.pathNodes > MaxDepth ? ProbeRayAcceleration.ManagedNearest(bvh, sources, accept, in query) : Run(bvh, sources, accept, in query, true);

        static unsafe ProbeRayAcceleration.Answer Run(TriangleBvh bvh, int[] sources, byte[] accept, in ProbeRayAcceleration.Query query, bool nearest)
        {
            var q = query;
            var result = new Result();
            fixed (TriangleBvh.Node* nodes = bvh.Nodes)
            fixed (int* order = bvh.TriangleOrder, triangles = bvh.Triangles, groups = sources)
            fixed (Vector3* vertices = bvh.Vertices)
            fixed (byte* table = accept)
            {
                var tree = new Tree
                {
                    nodes = nodes, order = order, triangles = triangles, sources = groups, vertices = vertices,
                    accept = accept == null ? null : table, acceptLength = accept?.Length ?? 0, firstSource = query.firstSource,
                };
                if (nearest) Kernel.Nearest(&tree, &q, &result);
                else Kernel.Ray(&tree, &q, &result);
            }
            return new ProbeRayAcceleration.Answer
            {
                triangle = result.triangle, t = result.t, point = result.point, distSq = result.distSq, native = result.native == 1,
            };
        }

        [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard, CompileSynchronously = true)]
        static unsafe class Kernel
        {
            // TriangleBvh.RaycastInGroups without recursion: a node's box tested on entry against the best distance so far, the
            // nearer child first; the closest crossing beyond minDistance.
            [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard, CompileSynchronously = true)]
            internal static void Ray(Tree* tree, ProbeRayAcceleration.Query* query, Result* result)
            {
                Native(result);
                var origin = query->origin;
                var dir = query->direction;
                var frame = new TriangleBvh.RayFrame(dir);
                float best = query->reach;
                int found = -1;
                int* stack = stackalloc int[query->pathNodes + 2];
                int top = 0;
                stack[top++] = 0;
                while (top > 0)
                {
                    var node = tree->nodes[stack[--top]];
                    if (!TriangleBvh.RayEntersAabb(origin, dir, node.bMin, node.bMax, best, out _)) continue;
                    if (node.left == -1) RayLeaf(tree, &node, in frame, origin, query->minDistance, ref best, ref found);
                    else Push(tree, &node, origin, dir, best, stack, ref top);
                }
                result->triangle = found;
                result->t = best;
            }

            static void RayLeaf(Tree* tree, TriangleBvh.Node* node, in TriangleBvh.RayFrame frame, Vector3 origin, float minDistance,
                ref float best, ref int found)
            {
                for (int i = node->triStart; i < node->triStart + node->triCount; i++)
                {
                    int f = tree->order[i];
                    if (Takes(tree, f) && TriangleBvh.Watertight(in frame, origin, Vertex(tree, f, 0), Vertex(tree, f, 1), Vertex(tree, f, 2), best,
                        out float t, out _) && t > minDistance)
                    {
                        best = t;
                        found = f;
                    }
                }
            }

            // TriangleBvh.OrderChildren: the second child goes on the stack first, so the first is walked first.
            static void Push(Tree* tree, TriangleBvh.Node* node, Vector3 origin, Vector3 dir, float maxT, int* stack, ref int top)
            {
                var l = tree->nodes[node->left];
                var r = tree->nodes[node->right];
                bool hitL = TriangleBvh.RayEntersAabb(origin, dir, l.bMin, l.bMax, maxT, out float tL);
                bool hitR = TriangleBvh.RayEntersAabb(origin, dir, r.bMin, r.bMax, maxT, out float tR);
                if (hitL && hitR)
                {
                    bool leftFirst = tL <= tR;
                    stack[top++] = leftFirst ? node->right : node->left;
                    stack[top++] = leftFirst ? node->left : node->right;
                }
                else if (hitL) stack[top++] = node->left;
                else if (hitR) stack[top++] = node->right;
            }

            // TriangleBvh.FindNearestInGroups without recursion: a node pruned on entry when its box is no nearer than the best
            // so far, the child with the nearer box first.
            [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard, CompileSynchronously = true)]
            internal static void Nearest(Tree* tree, ProbeRayAcceleration.Query* query, Result* result)
            {
                Native(result);
                var p = query->origin;
                float best = query->reach * query->reach;
                int found = -1;
                var point = default(Vector3);
                int* stack = stackalloc int[query->pathNodes + 2];
                int top = 0;
                stack[top++] = 0;
                while (top > 0)
                {
                    var node = tree->nodes[stack[--top]];
                    if (MonoMath.BoxDistSq(node.bMin, node.bMax, p) >= best) continue;
                    if (node.left == -1)
                    {
                        NearestLeaf(tree, &node, p, ref best, ref found, ref point);
                        continue;
                    }
                    var l = tree->nodes[node.left];
                    var r = tree->nodes[node.right];
                    float dL = MonoMath.BoxDistSq(l.bMin, l.bMax, p);
                    float dR = MonoMath.BoxDistSq(r.bMin, r.bMax, p);
                    stack[top++] = dL < dR ? node.right : node.left;
                    stack[top++] = dL < dR ? node.left : node.right;
                }
                result->triangle = found;
                result->distSq = best;
                result->point = point;
            }

            static void NearestLeaf(Tree* tree, TriangleBvh.Node* node, Vector3 p, ref float best, ref int found, ref Vector3 point)
            {
                for (int i = node->triStart; i < node->triStart + node->triCount; i++)
                {
                    int f = tree->order[i];
                    if (!Takes(tree, f)) continue;
                    var closest = MonoMath.Closest(p, Vertex(tree, f, 0), Vertex(tree, f, 1), Vertex(tree, f, 2));
                    float dSq = MonoMath.SqrMagnitude(closest - p);
                    if (dSq < best)
                    {
                        best = dSq;
                        found = f;
                        point = closest;
                    }
                }
            }

            static bool Takes(Tree* tree, int f)
            {
                if (tree->accept == null) return true;
                int at = tree->sources[f] - tree->firstSource;
                return at >= 0 && at < tree->acceptLength && tree->accept[at] != 0;
            }

            static Vector3 Vertex(Tree* tree, int f, int corner) => tree->vertices[tree->triangles[f * 3 + corner]];

            static void Native(Result* result)
            {
                bool native = true;
                Managed(ref native);
                result->native = (byte)(native ? 1 : 0);
            }

            [BurstDiscard]
            static void Managed(ref bool native) { native = false; }
        }

        // TriangleBvh's nearest-point arithmetic as the editor's Mono evaluates float code: each expression in double, rounded
        // to float where Mono stores it (a local, a field, an argument, a return value). A single operation on two floats gives
        // the same float either way; a sum of products does not, so those are written in double here. Burst rounds every float
        // operation to float, which is why the kernel cannot call TriangleBvh.ClosestPointOnTriangle itself.
        static class MonoMath
        {
            internal static float Dot(Vector3 a, Vector3 b) => (float)((double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z);

            internal static float SqrMagnitude(Vector3 v) => (float)((double)v.x * v.x + (double)v.y * v.y + (double)v.z * v.z);

            // TriangleBvh.AabbDistSq.
            internal static float BoxDistSq(Vector3 bMin, Vector3 bMax, Vector3 p)
            {
                float dx = Mathf.Max(0, Mathf.Max(bMin.x - p.x, p.x - bMax.x));
                float dy = Mathf.Max(0, Mathf.Max(bMin.y - p.y, p.y - bMax.y));
                float dz = Mathf.Max(0, Mathf.Max(bMin.z - p.z, p.z - bMax.z));
                return (float)((double)dx * dx + (double)dy * dy + (double)dz * dz);
            }

            // A degenerate triangle: its nearest corner.
            static Vector3 NearestCorner(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
            {
                float da = SqrMagnitude(p - a);
                float db = SqrMagnitude(p - b);
                float dc = SqrMagnitude(p - c);
                if (da <= db && da <= dc) return a;
                return db <= dc ? b : c;
            }

            // TriangleBvh.ClosestPointOnTriangle without the barycentric weights.
            internal static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3 ab = b - a, ac = c - a, ap = p - a;
                float d1 = Dot(ab, ap);
                float d2 = Dot(ac, ap);
                if (d1 <= 0f && d2 <= 0f) return a;

                Vector3 bp = p - b;
                float d3 = Dot(ab, bp);
                float d4 = Dot(ac, bp);
                if (d3 >= 0f && d4 <= d3) return b;

                float vc = (float)((double)d1 * d4 - (double)d3 * d2);
                if (vc <= 0f && d1 >= 0f && d3 <= 0f)
                {
                    float v0 = (float)(d1 / ((double)d1 - d3));
                    return a + v0 * ab;
                }

                Vector3 cp = p - c;
                float d5 = Dot(ab, cp);
                float d6 = Dot(ac, cp);
                if (d6 >= 0f && d5 <= d6) return c;

                float vb = (float)((double)d5 * d2 - (double)d1 * d6);
                if (vb <= 0f && d2 >= 0f && d6 <= 0f)
                {
                    float w0 = (float)(d2 / ((double)d2 - d6));
                    return a + w0 * ac;
                }

                float va = (float)((double)d3 * d6 - (double)d5 * d4);
                double e43 = (double)d4 - d3, e56 = (double)d5 - d6;
                if (va <= 0f && e43 >= 0 && e56 >= 0)
                {
                    float w0 = (float)(e43 / (e43 + e56));
                    return b + w0 * (c - b);
                }

                float denomSum = (float)((double)va + vb + vc);
                if (!(denomSum > 0f)) return NearestCorner(p, a, b, c);
                float denom = 1f / denomSum;
                float sv = vb * denom;
                float sw = vc * denom;
                return a + sv * ab + sw * ac;
            }
        }
    }
}
#endif
