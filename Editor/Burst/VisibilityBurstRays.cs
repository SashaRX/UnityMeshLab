#if MESHLAB_BURST && MESHLAB_COLLECTIONS
using Unity.Burst;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // A point's lines of sight to a slice of its eyes, compiled by Burst: VisibilityAnalysis.Sees and TriangleBvh.Occluded
    // (recent blockers first, then the tree, the children nearest first) step for step, through TriangleBvh's own
    // RayEntersAabb and Watertight, so each line gets the managed answer. A direct call: it runs on the analysis's workers.
    [InitializeOnLoad]
    internal static class VisibilityBurstRays
    {
        // Deeper trees (a pile of coincident triangles) stay with the managed walk: the kernel's stack is on the stack.
        const int MaxDepth = 1024;

        static VisibilityBurstRays()
        {
            VisibilityRayAcceleration.sees = Sees;
            VisibilityRayAcceleration.enabled = () => BurstCompiler.IsEnabled;
            VisibilityRayAcceleration.beginTestScope = () => ReverseUvRasterAcceleration.beginTestScope?.Invoke();
            // Compile the kernel on the main thread, off the load path.
            EditorApplication.delayCall += () => { if (BurstCompiler.IsEnabled) WarmUp(); };
        }

        static void WarmUp()
        {
            var bvh = new TriangleBvh(new[] { Vector3.zero, Vector3.right, Vector3.up }, new[] { 0, 1, 2 });
            var query = new VisibilityRayAcceleration.Query { point = new Vector3(.2f, .2f, -1f), normal = Vector3.back, maxDistance = 10f, count = 1 };
            Sees(bvh, new[] { new Vector3(.2f, .2f, 1f) }, new[] { 0 }, null, in query);
        }

        internal unsafe struct Tree
        {
            public TriangleBvh.Node* nodes;
            public int* order, triangles;
            public Vector3* vertices, eyes;
            // TriangleBvh.Clip as arrays; maskOf null when every triangle is solid.
            public int* maskOf;
            public int maskCount;
            public Vector2* uvs;
            public TriangleAlphaClip.Mask* masks;
            public byte* texels;
        }

        internal struct Result
        {
            public int eye;
            public float length;
            public long rays, hits;
            public byte native;
        }

        static unsafe VisibilityRayAcceleration.Answer Sees(TriangleBvh bvh, Vector3[] eyes, int[] sorted, int[] recent,
            in VisibilityRayAcceleration.Query query)
        {
            int depth = bvh.PathNodes;
            if (depth > MaxDepth) return VisibilityRayAcceleration.ManagedSees(bvh, eyes, sorted, recent, in query);
            var q = query;
            var result = new Result();
            var clip = bvh.Clip;
            // A clip with no holes is left out: the kernel then reads no mask at all.
            bool clipped = clip != null && clip.maskOf.Length > 0 && clip.masks.Length > 0 && clip.texels.Length > 0;
            fixed (TriangleBvh.Node* nodes = bvh.Nodes)
            fixed (int* order = bvh.TriangleOrder, triangles = bvh.Triangles, sortedEyes = sorted, blockers = recent)
            fixed (Vector3* vertices = bvh.Vertices, eyePoints = eyes)
            fixed (int* maskOf = clipped ? clip.maskOf : null)
            fixed (Vector2* uvs = clipped ? clip.uvs : null)
            fixed (TriangleAlphaClip.Mask* masks = clipped ? clip.masks : null)
            fixed (byte* texels = clipped ? clip.texels : null)
            {
                var tree = new Tree
                {
                    nodes = nodes, order = order, triangles = triangles, vertices = vertices, eyes = eyePoints,
                    maskOf = maskOf, maskCount = clipped ? clip.maskOf.Length : 0, uvs = uvs, masks = masks, texels = texels,
                };
                Kernel.Sees(&tree, depth, &q, sortedEyes, blockers, recent?.Length ?? 0, &result);
            }
            return new VisibilityRayAcceleration.Answer
            {
                eye = result.eye, length = result.length, rays = result.rays, hits = result.hits, native = result.native == 1,
            };
        }

        [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard, CompileSynchronously = true)]
        static unsafe class Kernel
        {
            [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard, CompileSynchronously = true)]
            internal static void Sees(Tree* tree, int depth, VisibilityRayAcceleration.Query* query, int* sorted, int* recent,
                int recentLength, Result* result)
            {
                bool native = true;
                Managed(ref native);
                result->native = (byte)(native ? 1 : 0);
                result->eye = -1;
                int* stack = stackalloc int[depth + 2];
                int end = query->start + query->count;
                for (int i = query->start; i < end; i++)
                {
                    int e = sorted[i];
                    if (!VisibilityLine.Cast(query->point, query->normal, tree->eyes[e], query->maxDistance, query->backFaces, out var start,
                        out var direction, out float reach, out float length))
                        continue;
                    result->rays++;
                    if (Occluded(tree, start, direction, reach, recent, recentLength, stack, &result->hits)) continue;
                    result->eye = e;
                    result->length = length;
                    return;
                }
            }

            [BurstDiscard]
            static void Managed(ref bool native) { native = false; }

            // TriangleBvh.Occluded with recent blockers.
            static bool Occluded(Tree* tree, Vector3 origin, Vector3 direction, float maxT, int* recent, int recentLength, int* stack,
                long* hits)
            {
                var frame = new TriangleBvh.RayFrame(direction);
                for (int i = 0; i < recentLength; i++)
                {
                    int f = recent[i];
                    if (f < 0) break;
                    if (!Crosses(tree, in frame, origin, f, maxT)) continue;
                    ToFront(recent, i, f);
                    (*hits)++;
                    return true;
                }
                int blocker = Walk(tree, origin, direction, in frame, maxT, stack);
                if (blocker < 0) return false;
                if (recentLength > 0) ToFront(recent, recentLength - 1, blocker);
                return true;
            }

            static void ToFront(int* recent, int from, int triangle)
            {
                for (int i = from; i > 0; i--) recent[i] = recent[i - 1];
                recent[0] = triangle;
            }

            // TriangleBvh.Blocks: the triangle crosses the line, and not where its mask has a hole (TriangleAlphaClip.Hole).
            static bool Crosses(Tree* tree, in TriangleBvh.RayFrame frame, Vector3 origin, int f, float maxT)
            {
                int a = tree->triangles[f * 3], b = tree->triangles[f * 3 + 1], c = tree->triangles[f * 3 + 2];
                if (!TriangleBvh.Watertight(in frame, origin, tree->vertices[a], tree->vertices[b], tree->vertices[c], maxT, out _, out Vector3 bary))
                    return false;
                if (tree->maskOf == null || f >= tree->maskCount) return true;
                int m = tree->maskOf[f];
                if (m < 0) return true;
                var mask = tree->masks[m];
                return tree->texels[TriangleAlphaClip.Texel(in mask, tree->uvs[a], tree->uvs[b], tree->uvs[c], bary)] >= mask.threshold;
            }

            // TriangleBvh.OccludedBy without recursion: the same nodes in the same order (a node's box tested on entry,
            // the nearer child first), the first crossing triangle or -1.
            static int Walk(Tree* tree, Vector3 origin, Vector3 dir, in TriangleBvh.RayFrame frame, float maxT, int* stack)
            {
                int top = 0;
                stack[top++] = 0;
                while (top > 0)
                {
                    var node = tree->nodes[stack[--top]];
                    if (!TriangleBvh.RayEntersAabb(origin, dir, node.bMin, node.bMax, maxT, out _)) continue;
                    if (node.left == -1)
                    {
                        for (int i = node.triStart; i < node.triStart + node.triCount; i++)
                            if (Crosses(tree, in frame, origin, tree->order[i], maxT)) return tree->order[i];
                        continue;
                    }
                    var l = tree->nodes[node.left];
                    var r = tree->nodes[node.right];
                    bool hitL = TriangleBvh.RayEntersAabb(origin, dir, l.bMin, l.bMax, maxT, out float tL);
                    bool hitR = TriangleBvh.RayEntersAabb(origin, dir, r.bMin, r.bMax, maxT, out float tR);
                    if (hitL && hitR)
                    {
                        bool leftFirst = tL <= tR;
                        stack[top++] = leftFirst ? node.right : node.left;
                        stack[top++] = leftFirst ? node.left : node.right;
                    }
                    else if (hitL) stack[top++] = node.left;
                    else if (hitR) stack[top++] = node.right;
                }
                return -1;
            }
        }
    }
}
#endif
