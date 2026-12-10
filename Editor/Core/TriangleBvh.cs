// TriangleBvh.cs — the package's triangle BVH: binned-SAH build (Wald 2007, 8 bins
// per axis, SAH-terminated leaves), ordered ray traversal with the watertight
// two-sided ray–triangle test (Woop, Benthin, Wald 2013), nearest-point queries with
// optional normal / facing / either-side / group filters. GetGPUData hands the same tree to
// Shaders/BvhTraversal.hlsl, which mirrors every test here.

using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public class TriangleBvh
    {
        internal struct Node
        {
            public Vector3 bMin, bMax;
            public int left;   // child index or -1
            public int right;  // child index or -1
            public int triStart;
            public int triCount;
        }

        Node[] nodes;
        int[] triIndices;
        Vector3[] verts;
        int[] tris;
        int nodeCount;
        int levels = -1;

        // The tree as arrays, for a kernel that walks it outside managed code (Editor/Burst): read only.
        internal Node[] Nodes => nodes;
        internal int[] TriangleOrder => triIndices;
        internal Vector3[] Vertices => verts;
        internal int[] Triangles => tris;

        // The most nodes on a path from the root to a leaf.
        internal int PathNodes => Depth + 1;

        /// <summary>
        /// Triangles with holes (alpha-tested materials) for the line-of-sight queries (Occluded): a ray crossing one where
        /// its mask is open passes on. Null: every triangle is solid. The closest-hit queries do not read it.
        /// </summary>
        internal TriangleAlphaClip Clip { get; set; }

        // Leaves: the SAH decides (a split must beat C_INT × count), with a hard cap so
        // piles of coincident triangles still terminate; below MIN_SPLIT nothing is tried.
        const int MAX_LEAF = 8, MIN_SPLIT = 3, BINS = 8;
        const float C_TRAV = 1f, C_INT = 1f;

        // Per face, for the build only: bounds and centroid (each builder keeps its SAH bin scratch).
        readonly Vector3[] faceMin, faceMax, faceCentroid;

        // Checked at every node of the build, so a caller on a worker can give a large build up.
        readonly System.Threading.CancellationToken buildCancel;

        public TriangleBvh(Vector3[] vertices, int[] triangles) : this(vertices, triangles, default) { }

        // The build throws OperationCanceledException once cancel is requested.
        internal TriangleBvh(Vector3[] vertices, int[] triangles, System.Threading.CancellationToken cancel)
        {
            buildCancel = cancel;
            verts = vertices;
            tris = triangles;
            int faceCount = triangles.Length / 3;

            triIndices = new int[faceCount];
            faceMin = new Vector3[faceCount]; faceMax = new Vector3[faceCount]; faceCentroid = new Vector3[faceCount];
            for (int f = 0; f < faceCount; f++)
            {
                triIndices[f] = f;
                Vector3 a = verts[tris[f * 3]], b = verts[tris[f * 3 + 1]], c = verts[tris[f * 3 + 2]];
                faceMin[f] = Vector3.Min(a, Vector3.Min(b, c));
                faceMax[f] = Vector3.Max(a, Vector3.Max(b, c));
                faceCentroid[f] = (a + b + c) * (1f / 3f);
            }

            nodes = new Node[Math.Max(1, faceCount * 2)];
            nodeCount = 0;
            if (faceCount == 0) { nodes[nodeCount++] = new Node { left = -1, right = -1, triStart = 0, triCount = 0 }; }
            else if (BuildOnCores && faceCount >= ParallelFaces && Environment.ProcessorCount > 1) BuildParallel(faceCount);
            else { var builder = new Builder(this, nodes); builder.Build(0, faceCount); nodeCount = builder.count; }
            faceMin = faceMax = faceCentroid = null;
        }
        // Broad phase for proposed LOD faces. Returns local triangle IDs.
        internal void CollectOverlapping(Bounds bounds, System.Collections.Generic.List<int> output)
            => CollectOverlapping(0, bounds.min, bounds.max, output);

        /// <summary>Exact box corners, without the center/extent rounding of Bounds.
        /// Inclusive: a triangle whose bounds touch the box is returned.</summary>
        internal void CollectOverlapping(Vector3 min, Vector3 max, System.Collections.Generic.List<int> output)
            => CollectOverlapping(0, min, max, output);

        void CollectOverlapping(int nodeIndex, Vector3 min, Vector3 max, System.Collections.Generic.List<int> output)
        {
            var node = nodes[nodeIndex];
            if (node.bMax.x < min.x || node.bMin.x > max.x || node.bMax.y < min.y || node.bMin.y > max.y || node.bMax.z < min.z || node.bMin.z > max.z) return;
            if (node.left < 0)
            {
                for (int i = 0; i < node.triCount; i++) output.Add(triIndices[node.triStart + i]);
                return;
            }
            CollectOverlapping(node.left, min, max, output);
            CollectOverlapping(node.right, min, max, output);
        }

        // ─── Nearest point on any triangle ───
        /// <summary>Whether any surface lies within reach of a triangle, including
        /// edge-to-edge approaches and intersecting triangles. Bounds prune traversal.</summary>
        internal bool HasTriangleWithin(Vector3 a, Vector3 b, Vector3 c, float reach)
        {
            var min = Vector3.Min(a, Vector3.Min(b, c)) - Vector3.one * reach;
            var max = Vector3.Max(a, Vector3.Max(b, c)) + Vector3.one * reach;
            return TriangleWithinRecursive(0, a, b, c, min, max, reach * reach);
        }

        bool TriangleWithinRecursive(int nodeIndex, Vector3 a, Vector3 b, Vector3 c, Vector3 min, Vector3 max, float reachSq)
        {
            ref Node node = ref nodes[nodeIndex];
            if (node.bMin.x > max.x || node.bMax.x < min.x ||
                node.bMin.y > max.y || node.bMax.y < min.y ||
                node.bMin.z > max.z || node.bMax.z < min.z) return false;
            if (node.left != -1)
                return TriangleWithinRecursive(node.left, a, b, c, min, max, reachSq) ||
                    TriangleWithinRecursive(node.right, a, b, c, min, max, reachSq);
            for (int i = node.triStart; i < node.triStart + node.triCount; i++)
            {
                int f = triIndices[i] * 3;
                if (MeshGeometry.TrianglesWithin(a, b, c, verts[tris[f]], verts[tris[f + 1]], verts[tris[f + 2]], reachSq)) return true;
            }
            return false;
        }

        public struct HitResult
        {
            public int triangleIndex;
            public Vector3 point;
            public Vector3 barycentric;
            public float distSq;
        }

        public HitResult FindNearest(Vector3 queryPoint)
        {
            var best = new HitResult { triangleIndex = -1, distSq = float.MaxValue };
            FindNearestRecursive(0, queryPoint, ref best);
            return best;
        }

        public HitResult FindNearest(Vector3 queryPoint, float maxDist)
        {
            var best = new HitResult { triangleIndex = -1, distSq = maxDist * maxDist };
            FindNearestRecursive(0, queryPoint, ref best);
            return best;
        }

        /// <summary>Whether some triangle comes nearer to the point than the square root of
        /// <paramref name="distanceSq"/>: what <see cref="FindNearest(Vector3, float)"/> finds a triangle
        /// for, answered at the first such triangle instead of the nearest.</summary>
        internal bool AnyWithin(Vector3 point, float distanceSq) => nodes != null && nodes.Length > 0 && AnyWithinRecursive(0, point, distanceSq);

        /// <summary>
        /// <see cref="AnyWithin(Vector3, float)"/> for a walk of points one after another: the triangle the
        /// last answer found (<paramref name="hint"/>, -1 for none) is tried first, and the one found is kept
        /// there, so a point beside the last one is mostly answered by one triangle. Same answer.
        /// </summary>
        internal bool AnyWithin(Vector3 point, float distanceSq, ref int hint)
        {
            if (nodes == null || nodes.Length == 0) return false;
            if (hint >= 0 && hint * 3 + 2 < tris.Length)
            {
                int i0 = tris[hint * 3], i1 = tris[hint * 3 + 1], i2 = tris[hint * 3 + 2];
                if ((ClosestPointOnTriangle(point, verts[i0], verts[i1], verts[i2], out _) - point).sqrMagnitude < distanceSq) return true;
            }
            int found = AnyWithinFound(0, point, distanceSq);
            if (found >= 0) hint = found;
            return found >= 0;
        }

        int AnyWithinFound(int index, Vector3 point, float distanceSq)
        {
            ref Node node = ref nodes[index];
            if (AabbDistSq(node.bMin, node.bMax, point) >= distanceSq) return -1;
            if (node.left != -1)
            {
                int near = node.left, far = node.right;
                if (AabbDistSq(nodes[far].bMin, nodes[far].bMax, point) < AabbDistSq(nodes[near].bMin, nodes[near].bMax, point))
                    (near, far) = (far, near);
                int found = AnyWithinFound(near, point, distanceSq);
                return found >= 0 ? found : AnyWithinFound(far, point, distanceSq);
            }
            for (int i = node.triStart; i < node.triStart + node.triCount; i++)
            {
                int f = triIndices[i];
                int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];
                if ((ClosestPointOnTriangle(point, verts[i0], verts[i1], verts[i2], out _) - point).sqrMagnitude < distanceSq) return f;
            }
            return -1;
        }

        bool AnyWithinRecursive(int index, Vector3 point, float distanceSq)
        {
            ref Node node = ref nodes[index];
            if (AabbDistSq(node.bMin, node.bMax, point) >= distanceSq) return false;
            if (node.left != -1)
            {
                // The nearer box first: a triangle there ends the search soonest.
                int near = node.left, far = node.right;
                if (AabbDistSq(nodes[far].bMin, nodes[far].bMax, point) < AabbDistSq(nodes[near].bMin, nodes[near].bMax, point))
                    (near, far) = (far, near);
                return AnyWithinRecursive(near, point, distanceSq) || AnyWithinRecursive(far, point, distanceSq);
            }
            for (int i = node.triStart; i < node.triStart + node.triCount; i++)
            {
                int f = triIndices[i];
                int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];
                if ((ClosestPointOnTriangle(point, verts[i0], verts[i1], verts[i2], out _) - point).sqrMagnitude < distanceSq) return true;
            }
            return false;
        }

        internal HitResult FindNearestExceptTriangle(Vector3 queryPoint, int excludedTriangle)
        {
            var best = new HitResult { triangleIndex = -1, distSq = float.MaxValue };
            FindNearestRecursive(0, queryPoint, ref best, excludedTriangle);
            return best;
        }

        /// <summary>
        /// Nearest point within maxDist among the triangles of accepted groups:
        /// groups is indexed by local face index and accept decides per group
        /// (a null accept takes every triangle). One tree serves any subset.
        /// </summary>
        internal HitResult FindNearestInGroups(Vector3 queryPoint, float maxDist, int[] groups, Func<int, bool> accept)
        {
            var best = new HitResult { triangleIndex = -1, distSq = maxDist * maxDist };
            FindNearestInGroupsRecursive(0, queryPoint, groups, accept, ref best);
            return best;
        }

        /// <summary>
        /// Find nearest triangle whose face normal has dot >= normalDotMin with queryNormal.
        /// faceNormals is indexed by local face index (same as returned triangleIndex).
        /// </summary>
        public HitResult FindNearestNormalFiltered(Vector3 queryPoint, Vector3 queryNormal,
            Vector3[] faceNormals, float normalDotMin)
            => FindNearestNormalFiltered(queryPoint, queryNormal, faceNormals, normalDotMin, float.MaxValue);

        /// <summary>Normal-filtered nearest triangle within maxDist; triangleIndex -1 when none qualifies.
        /// eitherSide (optional, per face): a two-sided face passes the test with |dot|,
        /// its back counting as front.</summary>
        public HitResult FindNearestNormalFiltered(Vector3 queryPoint, Vector3 queryNormal,
            Vector3[] faceNormals, float normalDotMin, float maxDist, bool[] eitherSide = null)
        {
            var best = new HitResult { triangleIndex = -1, distSq = maxDist >= float.MaxValue ? float.MaxValue : maxDist * maxDist };
            FindNearestNormFiltRecursive(0, queryPoint, queryNormal, faceNormals, normalDotMin, eitherSide, ref best);
            return best;
        }

        // ─── Raycast ───

        /// <summary>Bounded tie scan. A shared edge need not be ambiguous: the caller
        /// decides whether a qualifying face represents a different correspondence.</summary>
        internal bool AnyNormalFilteredWithin(Vector3 point, Vector3 normal, Vector3[] faceNormals,
            float normalDotMin, float distanceSq, Predicate<HitResult> predicate,
            ref long comparisons, long budget, System.Threading.CancellationToken token)
            => AnyNormalFilteredRecursive(0, point, normal, faceNormals, normalDotMin, distanceSq,
                predicate, ref comparisons, budget, token);

        bool AnyNormalFilteredRecursive(int index, Vector3 point, Vector3 normal, Vector3[] normals,
            float dotMin, float distanceSq, Predicate<HitResult> predicate,
            ref long comparisons, long budget, System.Threading.CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ref Node node = ref nodes[index];
            if (AabbDistSq(node.bMin, node.bMax, point) > distanceSq) return false;
            if (node.left != -1)
                return AnyNormalFilteredRecursive(node.left, point, normal, normals, dotMin, distanceSq, predicate, ref comparisons, budget, token)
                    || AnyNormalFilteredRecursive(node.right, point, normal, normals, dotMin, distanceSq, predicate, ref comparisons, budget, token);
            for (int i = node.triStart; i < node.triStart + node.triCount; ++i)
            {
                if (++comparisons > budget) throw new InvalidOperationException("Reverse UV donor tie comparison budget exceeded.");
                int face = triIndices[i];
                if (face < normals.Length && Vector3.Dot(normals[face], normal) < dotMin) continue;
                int t = face * 3;
                var closest = ClosestPointOnTriangle(point, verts[tris[t]], verts[tris[t + 1]], verts[tris[t + 2]], out var bary);
                float d = (closest - point).sqrMagnitude;
                if (d <= distanceSq && predicate(new HitResult { triangleIndex = face, distSq = d, point = closest, barycentric = bary })) return true;
            }
            return false;
        }

        public struct RayHit
        {
            public int triangleIndex;
            public float t;            // distance along ray
            public Vector3 barycentric; // (u, v, w) where u = 1-v-w
        }

        /// <summary>
        /// Cast a ray and find the closest triangle intersection.
        /// Returns RayHit with triangleIndex = -1 if no hit.
        /// </summary>
        public RayHit Raycast(Vector3 origin, Vector3 direction, float maxDist)
        {
            var best = new RayHit { triangleIndex = -1, t = maxDist };
            var frame = new RayFrame(direction);
            RaycastRecursive(0, origin, direction, in frame, ref best);
            return best;
        }

        /// <summary>
        /// Whether any triangle crosses the ray before maxDist: the traversal stops at the first
        /// hit, so a line-of-sight test does not pay for finding the closest one.
        /// </summary>
        internal bool Occluded(Vector3 origin, Vector3 direction, float maxDist)
        {
            var frame = new RayFrame(direction);
            return OccludedRecursive(0, origin, direction, in frame, maxDist);
        }

        /// <summary>
        /// Occluded, trying first the triangles that blocked lately (indices, -1 for none; the walls around a place block
        /// most of the lines from it): the one that blocks, or the one the traversal finds, moves to the front. The same
        /// answer as without them, each triangle tested as the traversal tests it; hits counts the answers they gave.
        /// </summary>
        internal bool Occluded(Vector3 origin, Vector3 direction, float maxDist, int[] recent, ref long hits)
        {
            var frame = new RayFrame(direction);
            for (int i = 0; i < recent.Length; i++)
            {
                int f = recent[i];
                if (f < 0) break;
                if (!Blocks(in frame, origin, f, maxDist))
                    continue;
                ToFront(recent, i, f);
                hits++;
                return true;
            }
            int blocker = OccludedBy(0, origin, direction, in frame, maxDist);
            if (blocker < 0) return false;
            if (recent.Length > 0) ToFront(recent, recent.Length - 1, blocker);
            return true;
        }

        // Whether triangle f stops the ray before maxT: it crosses it, and not where the clip's mask has a hole.
        bool Blocks(in RayFrame frame, Vector3 origin, int f, float maxT)
        {
            int a = tris[f * 3], b = tris[f * 3 + 1], c = tris[f * 3 + 2];
            if (!Watertight(in frame, origin, verts[a], verts[b], verts[c], maxT, out _, out Vector3 bary)) return false;
            return Clip == null || !Clip.Hole(f, a, b, c, bary);
        }

        static void ToFront(int[] recent, int from, int triangle)
        {
            Array.Copy(recent, 0, recent, 1, from);
            recent[0] = triangle;
        }

        // The first triangle found that crosses the ray before maxT; -1 when none does.
        int OccludedBy(int nodeIdx, Vector3 origin, Vector3 dir, in RayFrame frame, float maxT)
        {
            ref Node node = ref nodes[nodeIdx];
            if (!RayEntersAabb(origin, dir, node.bMin, node.bMax, maxT, out _))
                return -1;
            if (node.left == -1)
            {
                for (int i = node.triStart; i < node.triStart + node.triCount; i++)
                {
                    int f = triIndices[i];
                    if (Blocks(in frame, origin, f, maxT))
                        return f;
                }
                return -1;
            }
            OrderChildren(node, origin, dir, maxT, out int first, out int second);
            int hit = first >= 0 ? OccludedBy(first, origin, dir, in frame, maxT) : -1;
            return hit >= 0 || second < 0 ? hit : OccludedBy(second, origin, dir, in frame, maxT);
        }

        /// <summary>
        /// Closest intersection farther than minDist among the triangles of accepted
        /// groups (see FindNearestInGroups). minDist lets a ray leave the surface its
        /// origin lies on.
        /// </summary>
        internal RayHit RaycastInGroups(Vector3 origin, Vector3 direction, float maxDist, float minDist, int[] groups, Func<int, bool> accept)
        {
            var best = new RayHit { triangleIndex = -1, t = maxDist };
            var frame = new RayFrame(direction);
            RaycastInGroupsRecursive(0, origin, direction, in frame, minDist, groups, accept, ref best);
            return best;
        }

        /// <summary>
        /// Closest intersection with a triangle whose face normal OPPOSES the ray
        /// direction (the surfaces the ray can "see"): dot(faceNormal, direction) &lt;= 0.
        /// Bake-style projection through thin geometry needs this — an unfiltered ray
        /// pierces the wall and samples the far side's texture.
        /// faceNormals is indexed by local face index (same as returned triangleIndex).
        /// </summary>
        public RayHit RaycastFacingFiltered(Vector3 origin, Vector3 direction, float maxDist, Vector3[] faceNormals, bool[] eitherSide = null)
        {
            var best = new RayHit { triangleIndex = -1, t = maxDist };
            var frame = new RayFrame(direction);
            RaycastFacingRecursive(0, origin, direction, in frame, faceNormals, eitherSide, ref best);
            return best;
        }

        /// <summary>
        /// Intersection on [0, maxDist) closest to origin + direction * preferredT.
        /// Facing eligibility is unchanged: faceNormals, when supplied, must oppose
        /// direction, except either-side faces. The returned t is the actual ray
        /// parameter, not the distance from preferredT. Nonpositive preferredT keeps
        /// the ordinary first-hit behavior used by proxy and visibility queries.
        /// </summary>
        public RayHit RaycastClosestToTarget(Vector3 origin, Vector3 direction, float maxDist, float preferredT,
            Vector3[] faceNormals = null, bool[] eitherSide = null)
        {
            if (!(preferredT > 0f))
                return faceNormals == null ? Raycast(origin, direction, maxDist)
                    : RaycastFacingFiltered(origin, direction, maxDist, faceNormals, eitherSide);
            var best = new RayHit { triangleIndex = -1, t = maxDist };
            if (!(maxDist > 0f)) return best;
            preferredT = Mathf.Min(preferredT, maxDist);
            float distance = Mathf.Max(preferredT, maxDist - preferredT);
            var frame = new RayFrame(direction);
            if (!RayTargetAabb(origin, direction, nodes[0].bMin, nodes[0].bMax, maxDist, preferredT, out float rootBound)) return best;
            RaycastTargetRecursive(0, rootBound, origin, direction, in frame, maxDist, preferredT,
                faceNormals, eitherSide, ref distance, ref best);
            return best;
        }

        /// <summary>
        /// Ray-along-normal projection: shoots ray in both directions (+normal, -normal).
        /// Always prefers forward hit (along normal = same side of thin geometry).
        /// Backward hit is only used when forward misses entirely.
        /// </summary>
        public RayHit RaycastBidirectional(Vector3 origin, Vector3 normal, float maxDist)
        {
            var fwd = Raycast(origin, normal, maxDist);
            if (fwd.triangleIndex >= 0) return fwd;
            return Raycast(origin, -normal, maxDist);
        }

        // ─── Build ───
        // Binned SAH (Wald 2007): BINS bins along each axis over the centroid bounds,
        // the cheapest plane by surface-area heuristic; the split only happens when it
        // beats testing the whole node. A midpoint split keeps the tree balanced where
        // the SAH finds nothing (coincident centroids).
        // A large build: the top levels split on this thread, the subtrees below them built on
        // the cores, each by its own builder over its own range of faces (a split only reorders
        // the faces of its range), then laid out in the order one thread gives them. Every split
        // is the one a single thread would make, so the tree is the same node for node.
        const int ParallelFaces = 1 << 16, ParallelDepth = 4, JobFaces = 1 << 13;

        // Off: every build on the calling thread (the tests compare the two trees).
        internal static bool BuildOnCores { get; set; } = true;

        sealed class Part
        {
            internal int start, count, topIndex = -1;
            internal Part left, right;
            internal Builder job;
        }

        void BuildParallel(int faceCount)
        {
            var top = new Builder(this, new Node[64]);
            var jobs = new System.Collections.Generic.List<Part>();
            var root = Plan(top, 0, faceCount, 0, jobs);
            var options = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
            try
            {
                System.Threading.Tasks.Parallel.ForEach(jobs, options, part =>
                {
                    part.job = new Builder(this, new Node[part.count]);
                    part.job.Build(part.start, part.count);
                });
            }
            catch (AggregateException e)
            {
                // A cancel reads as on one thread: the OperationCanceledException itself.
                Exception first = e.InnerExceptions[0];
                foreach (var inner in e.InnerExceptions) if (inner is OperationCanceledException) { first = inner; break; }
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
            }
            nodeCount = 0;
            Emit(root, top);
        }

        Part Plan(Builder top, int start, int count, int depth, System.Collections.Generic.List<Part> jobs)
        {
            var part = new Part { start = start, count = count };
            if (depth >= ParallelDepth || count < JobFaces) { jobs.Add(part); return part; }
            part.topIndex = top.Alloc();
            if (!top.Split(part.topIndex, start, count, out int mid)) return part;
            part.left = Plan(top, start, mid - start, depth + 1, jobs);
            part.right = Plan(top, mid, start + count - mid, depth + 1, jobs);
            return part;
        }

        int Emit(Part part, Builder top)
        {
            if (part.job != null)
            {
                int offset = nodeCount;
                var built = part.job.nodes;
                for (int i = 0; i < part.job.count; i++)
                {
                    Node node = built[i];
                    if (node.left != -1) { node.left += offset; node.right += offset; }
                    nodes[offset + i] = node;
                }
                nodeCount += part.job.count;
                return offset;
            }
            int idx = nodeCount++;
            nodes[idx] = top.nodes[part.topIndex];
            if (part.left != null)
            {
                int left = Emit(part.left, top);
                int right = Emit(part.right, top);
                nodes[idx].left = left; nodes[idx].right = right;
            }
            return idx;
        }

        // One builder per thread of the build: its own SAH scratch and its own nodes, numbered
        // from 0 in the order a build from its range alone would give them (depth first, a node
        // before its left subtree, the left before the right).
        sealed class Builder
        {
            internal Node[] nodes;
            internal int count;
            readonly int[] triIndices;
            readonly Vector3[] faceMin, faceMax, faceCentroid;
            readonly System.Threading.CancellationToken cancel;
            readonly int[] binCount = new int[BINS], leftCount = new int[BINS - 1], rightCount = new int[BINS - 1];
            readonly float[] leftArea = new float[BINS - 1], rightArea = new float[BINS - 1];
            readonly Vector3[] binMin = new Vector3[BINS], binMax = new Vector3[BINS];
            readonly int[] axisCount = new int[3 * BINS];
            readonly Vector3[] axisMin = new Vector3[3 * BINS], axisMax = new Vector3[3 * BINS];

            internal Builder(TriangleBvh tree, Node[] nodes)
            {
                this.nodes = nodes;
                triIndices = tree.triIndices;
                faceMin = tree.faceMin; faceMax = tree.faceMax; faceCentroid = tree.faceCentroid;
                cancel = tree.buildCancel;
            }

            internal int Alloc()
            {
                if (count == nodes.Length) Array.Resize(ref nodes, nodes.Length * 2);
                return count++;
            }

            internal int Build(int start, int count)
            {
                int idx = Alloc();
                if (!Split(idx, start, count, out int mid)) return idx;
                int left = Build(start, mid - start);
                int right = Build(mid, start + count - mid);
                nodes[idx].left = left; nodes[idx].right = right;
                return idx;
            }

            // Node idx over the faces [start, start + count): its bounds, and either a leaf (false)
            // or, its faces partitioned, the split at mid with its children still to build (true).
            internal bool Split(int idx, int start, int count, out int mid)
            {
            cancel.ThrowIfCancellationRequested();
            ref Node node = ref nodes[idx];
            ComputeBounds(start, count, out node.bMin, out node.bMax, out Vector3 cMin, out Vector3 cMax);
            node.left = -1; node.right = -1;
            mid = start;
            if (count < MIN_SPLIT) { node.triStart = start; node.triCount = count; return false; }

            int bestAxis = -1, bestBin = -1; float bestCost = float.MaxValue;
            Vector3 cExtent = cMax - cMin;
            // The faces binned along the three axes in one pass over them: each axis's bins take
            // the faces in the same order as a pass of their own would, so every bin is as it was.
            bool binX = cExtent.x > 0f, binY = cExtent.y > 0f, binZ = cExtent.z > 0f;
            float scaleX = BINS / cExtent.x, scaleY = BINS / cExtent.y, scaleZ = BINS / cExtent.z;
            for (int b = 0; b < 3 * BINS; b++) { axisCount[b] = 0; axisMin[b] = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue); axisMax[b] = new Vector3(float.MinValue, float.MinValue, float.MinValue); }
            for (int i = start; i < start + count; i++)
            {
                int f = triIndices[i];
                Vector3 centroid = faceCentroid[f], fMin = faceMin[f], fMax = faceMax[f];
                if (binX) Bin(Math.Min(BINS - 1, (int)((centroid.x - cMin.x) * scaleX)), in fMin, in fMax);
                if (binY) Bin(BINS + Math.Min(BINS - 1, (int)((centroid.y - cMin.y) * scaleY)), in fMin, in fMax);
                if (binZ) Bin(2 * BINS + Math.Min(BINS - 1, (int)((centroid.z - cMin.z) * scaleZ)), in fMin, in fMax);
            }
            for (int axis = 0; axis < 3; axis++)
            {
                float extent = GetComponent(cExtent, axis);
                if (extent <= 0f) continue;
                Array.Copy(axisCount, axis * BINS, binCount, 0, BINS);
                Array.Copy(axisMin, axis * BINS, binMin, 0, BINS);
                Array.Copy(axisMax, axis * BINS, binMax, 0, BINS);
                // Sweep from both ends: area and count of everything left / right of each plane.
                Vector3 lMin = binMin[0], lMax = binMax[0]; int lCount = 0;
                for (int b = 0; b < BINS - 1; b++)
                {
                    lCount += binCount[b];
                    if (b > 0) { lMin = Vector3.Min(lMin, binMin[b]); lMax = Vector3.Max(lMax, binMax[b]); }
                    leftCount[b] = lCount; leftArea[b] = lCount > 0 ? HalfArea(lMin, lMax) : 0f;
                }
                Vector3 rMin = binMin[BINS - 1], rMax = binMax[BINS - 1]; int rCount = 0;
                for (int b = BINS - 1; b > 0; b--)
                {
                    rCount += binCount[b];
                    if (b < BINS - 1) { rMin = Vector3.Min(rMin, binMin[b]); rMax = Vector3.Max(rMax, binMax[b]); }
                    rightCount[b - 1] = rCount; rightArea[b - 1] = rCount > 0 ? HalfArea(rMin, rMax) : 0f;
                }
                for (int b = 0; b < BINS - 1; b++)
                {
                    if (leftCount[b] == 0 || rightCount[b] == 0) continue;
                    float cost = leftArea[b] * leftCount[b] + rightArea[b] * rightCount[b];
                    if (cost < bestCost) { bestCost = cost; bestAxis = axis; bestBin = b; }
                }
            }

            float nodeArea = HalfArea(node.bMin, node.bMax);
            bool split = bestAxis >= 0 && nodeArea > 0f && C_TRAV + C_INT * bestCost / nodeArea < C_INT * count;
            if (split)
            {
                float plane = GetComponent(cMin, bestAxis) + (bestBin + 1) * GetComponent(cExtent, bestAxis) / BINS;
                mid = Partition(start, count, bestAxis, plane);
                if (mid == start || mid == start + count) split = false;
            }
            if (!split)
            {
                if (count <= MAX_LEAF) { node.triStart = start; node.triCount = count; return false; }
                // Forced split for oversize leaves the SAH would not cut: the middle of
                // the longest centroid axis, or the middle of the range when all coincide.
                int axis = 0;
                if (cExtent.y > cExtent.x) axis = 1;
                if (cExtent.z > GetComponent(cExtent, axis)) axis = 2;
                mid = Partition(start, count, axis, GetComponent(cMin, axis) + GetComponent(cExtent, axis) * 0.5f);
                if (mid == start || mid == start + count) mid = start + count / 2;
            }
            node.triStart = -1; node.triCount = 0;
            return true;
        }

        void Bin(int b, in Vector3 fMin, in Vector3 fMax)
        {
            axisCount[b]++;
            Grow(ref axisMin[b], ref axisMax[b], in fMin, in fMax);
        }

        int Partition(int start, int count, int axis, float splitVal)
        {
            int lo = start, hi = start + count - 1;
            while (lo <= hi)
            {
                float c = GetComponent(faceCentroid[triIndices[lo]], axis);
                if (c < splitVal)
                    lo++;
                else
                {
                    int tmp = triIndices[lo];
                    triIndices[lo] = triIndices[hi];
                    triIndices[hi] = tmp;
                    hi--;
                }
            }
            return lo;
        }

        void ComputeBounds(int start, int count, out Vector3 bMin, out Vector3 bMax, out Vector3 cMin, out Vector3 cMax)
        {
            bMin = cMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            bMax = cMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            for (int i = start; i < start + count; i++)
            {
                int f = triIndices[i];
                Grow(ref bMin, ref bMax, in faceMin[f], in faceMax[f]);
                Grow(ref cMin, ref cMax, in faceCentroid[f], in faceCentroid[f]);
            }
        }
        }

        // Vector3.Min / Vector3.Max in place, component by component as Mathf.Min / Mathf.Max
        // compare (a < b ? a : b), so a box grows to the same floats, NaN included, without the copies.
        static void Grow(ref Vector3 min, ref Vector3 max, in Vector3 lo, in Vector3 hi)
        {
            min.x = min.x < lo.x ? min.x : lo.x; min.y = min.y < lo.y ? min.y : lo.y; min.z = min.z < lo.z ? min.z : lo.z;
            max.x = max.x > hi.x ? max.x : hi.x; max.y = max.y > hi.y ? max.y : hi.y; max.z = max.z > hi.z ? max.z : hi.z;
        }

        static float HalfArea(Vector3 min, Vector3 max)
        {
            Vector3 e = max - min;
            return e.x * e.y + e.y * e.z + e.z * e.x;
        }

        void FindNearestRecursive(int nodeIdx, Vector3 q, ref HitResult best, int excludedTriangle = -1)
        {
            ref Node node = ref nodes[nodeIdx];

            // AABB distance check — prune if box is farther than current best
            float boxDistSq = AabbDistSq(node.bMin, node.bMax, q);
            if (boxDistSq >= best.distSq) return;

            // Leaf
            if (node.left == -1)
            {
                for (int i = node.triStart; i < node.triStart + node.triCount; i++)
                {
                    int f = triIndices[i];
                    if (f == excludedTriangle) continue;
                    int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];

                    Vector3 closest = ClosestPointOnTriangle(q, verts[i0], verts[i1], verts[i2],
                                                              out Vector3 bary);
                    float dSq = (closest - q).sqrMagnitude;
                    if (dSq < best.distSq)
                    {
                        best.distSq = dSq;
                        best.triangleIndex = f;
                        best.point = closest;
                        best.barycentric = bary;
                    }
                }
                return;
            }

            // Traverse closer child first
            float dL = AabbDistSq(nodes[node.left].bMin, nodes[node.left].bMax, q);
            float dR = AabbDistSq(nodes[node.right].bMin, nodes[node.right].bMax, q);

            if (dL < dR)
            {
                FindNearestRecursive(node.left, q, ref best, excludedTriangle);
                FindNearestRecursive(node.right, q, ref best, excludedTriangle);
            }
            else
            {
                FindNearestRecursive(node.right, q, ref best, excludedTriangle);
                FindNearestRecursive(node.left, q, ref best, excludedTriangle);
            }
        }

        void FindNearestInGroupsRecursive(int nodeIdx, Vector3 q, int[] groups, Func<int, bool> accept, ref HitResult best)
        {
            ref Node node = ref nodes[nodeIdx];
            if (AabbDistSq(node.bMin, node.bMax, q) >= best.distSq) return;

            if (node.left == -1)
            {
                for (int i = node.triStart; i < node.triStart + node.triCount; i++)
                {
                    int f = triIndices[i];
                    if (accept != null && !accept(groups[f])) continue;
                    Vector3 closest = ClosestPointOnTriangle(q, verts[tris[f * 3]], verts[tris[f * 3 + 1]], verts[tris[f * 3 + 2]],
                                                              out Vector3 bary);
                    float dSq = (closest - q).sqrMagnitude;
                    if (dSq < best.distSq)
                    {
                        best.distSq = dSq;
                        best.triangleIndex = f;
                        best.point = closest;
                        best.barycentric = bary;
                    }
                }
                return;
            }

            float dL = AabbDistSq(nodes[node.left].bMin, nodes[node.left].bMax, q);
            float dR = AabbDistSq(nodes[node.right].bMin, nodes[node.right].bMax, q);
            int first = dL < dR ? node.left : node.right;
            int second = dL < dR ? node.right : node.left;
            FindNearestInGroupsRecursive(first, q, groups, accept, ref best);
            FindNearestInGroupsRecursive(second, q, groups, accept, ref best);
        }

        // ─── Normal-filtered nearest-point query ───
        void FindNearestNormFiltRecursive(int nodeIdx, Vector3 q, Vector3 qNrm,
            Vector3[] fNrm, float dotMin, bool[] eitherSide, ref HitResult best)
        {
            ref Node node = ref nodes[nodeIdx];

            float boxDistSq = AabbDistSq(node.bMin, node.bMax, q);
            if (boxDistSq >= best.distSq) return;

            if (node.left == -1)
            {
                for (int i = node.triStart; i < node.triStart + node.triCount; i++)
                {
                    int f = triIndices[i];
                    if (f < fNrm.Length) {
                        float dot = Vector3.Dot(fNrm[f], qNrm);
                        if (eitherSide != null && f < eitherSide.Length && eitherSide[f]) dot = Mathf.Abs(dot);
                        if (dot < dotMin) continue;
                    }

                    int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];
                    Vector3 closest = ClosestPointOnTriangle(q, verts[i0], verts[i1], verts[i2],
                                                              out Vector3 bary);
                    float dSq = (closest - q).sqrMagnitude;
                    if (dSq < best.distSq)
                    {
                        best.distSq = dSq;
                        best.triangleIndex = f;
                        best.point = closest;
                        best.barycentric = bary;
                    }
                }
                return;
            }

            float dL = AabbDistSq(nodes[node.left].bMin, nodes[node.left].bMax, q);
            float dR = AabbDistSq(nodes[node.right].bMin, nodes[node.right].bMax, q);

            if (dL < dR)
            {
                FindNearestNormFiltRecursive(node.left, q, qNrm, fNrm, dotMin, eitherSide, ref best);
                FindNearestNormFiltRecursive(node.right, q, qNrm, fNrm, dotMin, eitherSide, ref best);
            }
            else
            {
                FindNearestNormFiltRecursive(node.right, q, qNrm, fNrm, dotMin, eitherSide, ref best);
                FindNearestNormFiltRecursive(node.left, q, qNrm, fNrm, dotMin, eitherSide, ref best);
            }
        }

        // ─── Raycast query ───
        // Both traversals visit the nearer child first: once a hit shrinks best.t the far
        // child is culled by the slab test, which matters for long rays (a proxy texel
        // looking through a whole building, a shadow ray across a scene).
        void RaycastRecursive(int nodeIdx, Vector3 origin, Vector3 dir, in RayFrame frame, ref RayHit best)
        {
            ref Node node = ref nodes[nodeIdx];
            if (!RayEntersAabb(origin, dir, node.bMin, node.bMax, best.t, out _))
                return;

            // Leaf: test triangles
            if (node.left == -1)
            {
                for (int i = node.triStart; i < node.triStart + node.triCount; i++)
                {
                    int f = triIndices[i];
                    int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];
                    if (Watertight(in frame, origin, verts[i0], verts[i1], verts[i2], best.t, out float t, out Vector3 bary))
                    {
                        best.t = t;
                        best.triangleIndex = f;
                        best.barycentric = bary;
                    }
                }
                return;
            }

            OrderChildren(node, origin, dir, best.t, out int first, out int second);
            if (first >= 0) RaycastRecursive(first, origin, dir, in frame, ref best);
            if (second >= 0) RaycastRecursive(second, origin, dir, in frame, ref best);
        }

        bool OccludedRecursive(int nodeIdx, Vector3 origin, Vector3 dir, in RayFrame frame, float maxT)
        {
            ref Node node = ref nodes[nodeIdx];
            if (!RayEntersAabb(origin, dir, node.bMin, node.bMax, maxT, out _))
                return false;
            if (node.left == -1)
            {
                for (int i = node.triStart; i < node.triStart + node.triCount; i++)
                {
                    int f = triIndices[i];
                    if (Blocks(in frame, origin, f, maxT))
                        return true;
                }
                return false;
            }
            OrderChildren(node, origin, dir, maxT, out int first, out int second);
            return first >= 0 && OccludedRecursive(first, origin, dir, in frame, maxT)
                || second >= 0 && OccludedRecursive(second, origin, dir, in frame, maxT);
        }

        void RaycastInGroupsRecursive(int nodeIdx, Vector3 origin, Vector3 dir, in RayFrame frame, float minDist, int[] groups, Func<int, bool> accept, ref RayHit best)
        {
            ref Node node = ref nodes[nodeIdx];
            if (!RayEntersAabb(origin, dir, node.bMin, node.bMax, best.t, out _))
                return;

            if (node.left == -1)
            {
                for (int i = node.triStart; i < node.triStart + node.triCount; i++)
                {
                    int f = triIndices[i];
                    if (accept != null && !accept(groups[f])) continue;
                    if (Watertight(in frame, origin, verts[tris[f * 3]], verts[tris[f * 3 + 1]], verts[tris[f * 3 + 2]], best.t, out float t, out Vector3 bary)
                        && t > minDist)
                    {
                        best.t = t;
                        best.triangleIndex = f;
                        best.barycentric = bary;
                    }
                }
                return;
            }

            OrderChildren(node, origin, dir, best.t, out int first, out int second);
            if (first >= 0) RaycastInGroupsRecursive(first, origin, dir, in frame, minDist, groups, accept, ref best);
            if (second >= 0) RaycastInGroupsRecursive(second, origin, dir, in frame, minDist, groups, accept, ref best);
        }

        void RaycastFacingRecursive(int nodeIdx, Vector3 origin, Vector3 dir, in RayFrame frame, Vector3[] fNrm, bool[] eitherSide, ref RayHit best)
        {
            ref Node node = ref nodes[nodeIdx];
            if (!RayEntersAabb(origin, dir, node.bMin, node.bMax, best.t, out _))
                return;

            if (node.left == -1)
            {
                for (int i = node.triStart; i < node.triStart + node.triCount; i++)
                {
                    int f = triIndices[i];
                    if (Vector3.Dot(fNrm[f], dir) > 0f && !(eitherSide != null && f < eitherSide.Length && eitherSide[f])) continue; // facing away from the ray origin
                    int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];
                    if (Watertight(in frame, origin, verts[i0], verts[i1], verts[i2], best.t, out float t, out Vector3 bary))
                    {
                        best.t = t;
                        best.triangleIndex = f;
                        best.barycentric = bary;
                    }
                }
                return;
            }

            OrderChildren(node, origin, dir, best.t, out int first, out int second);
            if (first >= 0) RaycastFacingRecursive(first, origin, dir, in frame, fNrm, eitherSide, ref best);
            if (second >= 0) RaycastFacingRecursive(second, origin, dir, in frame, fNrm, eitherSide, ref best);
        }

        // bound: the node's RayTargetAabb distance, as its parent (or the caller, for the root) worked it out
        // for the node's box, which the ray enters: the test is the same on the way in, so it is not made twice.
        void RaycastTargetRecursive(int nodeIdx, float bound, Vector3 origin, Vector3 dir, in RayFrame frame,
            float maxT, float preferredT, Vector3[] fNrm, bool[] eitherSide, ref float distance, ref RayHit best)
        {
            ref Node node = ref nodes[nodeIdx];
            if (bound > distance) return;
            if (node.left == -1) {
                for (int i = node.triStart; i < node.triStart + node.triCount; ++i) {
                    int f = triIndices[i];
                    if (fNrm != null && Vector3.Dot(fNrm[f], dir) > 0f
                        && !(eitherSide != null && f < eitherSide.Length && eitherSide[f])) continue;
                    int a = tris[f * 3], b = tris[f * 3 + 1], c = tris[f * 3 + 2];
                    // best.t cannot bound this test: a later intersection may be
                    // closer to the target than the current outer-layer hit.
                    if (!Watertight(in frame, origin, verts[a], verts[b], verts[c], maxT, out float t, out Vector3 bary)) continue;
                    float candidate = Mathf.Abs(t - preferredT);
                    int distanceOrder = candidate.CompareTo(distance);
                    int hitOrder = t.CompareTo(best.t);
                    if (distanceOrder > 0 || (distanceOrder == 0 && best.triangleIndex >= 0
                        && (hitOrder > 0 || (hitOrder == 0 && f >= best.triangleIndex)))) continue;
                    distance = candidate;
                    best = new RayHit { triangleIndex = f, t = t, barycentric = bary };
                }
                return;
            }
            ref Node left = ref nodes[node.left]; ref Node right = ref nodes[node.right];
            bool hitL = RayTargetAabb(origin, dir, left.bMin, left.bMax, maxT, preferredT, out float dl);
            bool hitR = RayTargetAabb(origin, dir, right.bMin, right.bMax, maxT, preferredT, out float dr);
            if (hitL && hitR) {
                bool rightFirst = dr < dl;
                RaycastTargetRecursive(rightFirst ? node.right : node.left, rightFirst ? dr : dl, origin, dir, in frame, maxT, preferredT, fNrm, eitherSide, ref distance, ref best);
                RaycastTargetRecursive(rightFirst ? node.left : node.right, rightFirst ? dl : dr, origin, dir, in frame, maxT, preferredT, fNrm, eitherSide, ref distance, ref best);
            }
            else if (hitL) RaycastTargetRecursive(node.left, dl, origin, dir, in frame, maxT, preferredT, fNrm, eitherSide, ref distance, ref best);
            else if (hitR) RaycastTargetRecursive(node.right, dr, origin, dir, in frame, maxT, preferredT, fNrm, eitherSide, ref distance, ref best);
        }

        // A box covers an interval on the segment; its lower bound is the distance
        // from preferredT to that interval, rather than distance from the ray origin.
        // Strict '>' pruning retains exact target hits and deterministic equal-distance
        // ties (outer hit, then face index). Only an exactly zero component is
        // parallel: a small nonzero direction can enter a thin/nearby slab.
        static bool RayTargetAabb(Vector3 origin, Vector3 dir, Vector3 bMin, Vector3 bMax,
            float maxT, float preferredT, out float distance)
        {
            float loT = 0f, hiT = maxT;
            distance = 0f;
            // The three slabs in turn, each as the others: the same arithmetic as a loop over the axes, unrolled.
            if (!TargetSlab(origin.x, dir.x, bMin.x, bMax.x, ref loT, ref hiT)
                || !TargetSlab(origin.y, dir.y, bMin.y, bMax.y, ref loT, ref hiT)
                || !TargetSlab(origin.z, dir.z, bMin.z, bMax.z, ref loT, ref hiT)) return false;
            distance = Mathf.Max(0f, Mathf.Max(loT - preferredT, preferredT - hiT));
            return true;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        static bool TargetSlab(float o, float d, float lo, float hi, ref float loT, ref float hiT)
        {
            if (d == 0f) return !(o < lo || o > hi);
            float a = (lo - o) / d, b = (hi - o) / d;
            loT = Mathf.Max(loT, Mathf.Min(a, b)); hiT = Mathf.Min(hiT, Mathf.Max(a, b));
            return !(loT > hiT);
        }

        // The children the ray enters, nearer entry first; -1 for a child the ray misses
        // or that lies beyond the current best hit.
        void OrderChildren(in Node node, Vector3 origin, Vector3 dir, float maxT, out int first, out int second)
        {
            ref Node l = ref nodes[node.left];
            ref Node r = ref nodes[node.right];
            bool hitL = RayEntersAabb(origin, dir, l.bMin, l.bMax, maxT, out float tL);
            bool hitR = RayEntersAabb(origin, dir, r.bMin, r.bMax, maxT, out float tR);
            if (hitL && hitR) { if (tL <= tR) { first = node.left; second = node.right; } else { first = node.right; second = node.left; } }
            else if (hitL) { first = node.left; second = -1; }
            else if (hitR) { first = node.right; second = -1; }
            else { first = second = -1; }
        }

        // ─── Geometry helpers ───

        static float AabbDistSq(Vector3 bMin, Vector3 bMax, Vector3 p)
        {
            float dx = Mathf.Max(0, Mathf.Max(bMin.x - p.x, p.x - bMax.x));
            float dy = Mathf.Max(0, Mathf.Max(bMin.y - p.y, p.y - bMax.y));
            float dz = Mathf.Max(0, Mathf.Max(bMin.z - p.z, p.z - bMax.z));
            return dx * dx + dy * dy + dz * dz;
        }

        // Slab test that also reports the entry distance (0 when the origin is inside).
        internal static bool RayEntersAabb(Vector3 origin, Vector3 dir, Vector3 bMin, Vector3 bMax, float maxT, out float tEnter)
        {
            float tmin = 0f;
            float tmax = maxT;
            tEnter = 0f;
            // The three slabs in turn: the same arithmetic as a loop over the axes, unrolled.
            if (!EnterSlab(origin.x, dir.x, bMin.x, bMax.x, ref tmin, ref tmax)
                || !EnterSlab(origin.y, dir.y, bMin.y, bMax.y, ref tmin, ref tmax)
                || !EnterSlab(origin.z, dir.z, bMin.z, bMax.z, ref tmin, ref tmax)) return false;
            tEnter = tmin;
            return true;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        static bool EnterSlab(float o, float d, float lo, float hi, ref float tmin, ref float tmax)
        {
            // Ray parallel to slab — check if origin is within
            if (Mathf.Abs(d) < 1e-8f) return !(o < lo || o > hi);
            // In double, as Mono evaluates it: the Burst kernel calls this too (see Watertight).
            float invD = 1f / d;
            float t1 = (float)(((double)lo - o) * invD);
            float t2 = (float)(((double)hi - o) * invD);
            if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; }
            tmin = Mathf.Max(tmin, t1);
            tmax = Mathf.Min(tmax, t2);
            return !(tmin > tmax);
        }

        /// <summary>
        /// Möller–Trumbore ray-triangle intersection.
        /// Returns true if hit, with t (distance), u, v (barycentric of B, C).
        /// </summary>
        /// <summary>
        /// Per-ray part of the watertight ray–triangle test (Woop, Benthin, Wald, JCGT
        /// 2013): the ray's dominant axis kz, the other two in winding-preserving order
        /// (swapped when the ray points down kz), and the shear that maps the ray onto
        /// the unit ray (0,0,1).
        /// </summary>
        public readonly struct RayFrame
        {
            public readonly int kx, ky, kz;
            public readonly float sx, sy, sz;

            public RayFrame(Vector3 dir)
            {
                Vector3 a = new Vector3(Mathf.Abs(dir.x), Mathf.Abs(dir.y), Mathf.Abs(dir.z));
                kz = a.x > a.y ? (a.x > a.z ? 0 : 2) : (a.y > a.z ? 1 : 2);
                kx = kz + 1; if (kx == 3) kx = 0;
                ky = kx + 1; if (ky == 3) ky = 0;
                if (GetComponent(dir, kz) < 0f) { int t = kx; kx = ky; ky = t; }
                float dz = GetComponent(dir, kz);
                if (dz == 0f) dz = 1e-30f;   // a zero direction hits nothing anyway
                sx = GetComponent(dir, kx) / dz;
                sy = GetComponent(dir, ky) / dz;
                sz = 1f / dz;
            }
        }

        /// <summary>
        /// Watertight two-sided ray–triangle test (Woop, Benthin, Wald 2013). Vertices
        /// are translated to the ray origin, sheared so the ray becomes (0,0,1), and
        /// tested with three 2D edge functions, evaluated in double precision; a 0 counts as inside, so
        /// adjacent triangles never leak a ray between them (no cracks along shared
        /// edges or at shared vertices, which Möller–Trumbore does not guarantee). The
        /// hit is accepted when 0 ≤ t &lt; maxT; bary holds the weights of a, b, c.
        /// </summary>
        // Every expression of more than one operation is written in double and rounded to float where it is stored: the
        // way the editor's Mono evaluates float arithmetic, so the Burst kernel (Editor/Burst), which calls this same code,
        // reaches the same answer on a grazing line.
        public static bool Watertight(in RayFrame k, Vector3 origin, Vector3 a, Vector3 b, Vector3 c, float maxT, out float t, out Vector3 bary)
        {
            t = 0f; bary = default;
            a -= origin; b -= origin; c -= origin;
            float az = GetComponent(a, k.kz), bz = GetComponent(b, k.kz), cz = GetComponent(c, k.kz);
            float ax = (float)(GetComponent(a, k.kx) - (double)k.sx * az), ay = (float)(GetComponent(a, k.ky) - (double)k.sy * az);
            float bx = (float)(GetComponent(b, k.kx) - (double)k.sx * bz), by = (float)(GetComponent(b, k.ky) - (double)k.sy * bz);
            float cx = (float)(GetComponent(c, k.kx) - (double)k.sx * cz), cy = (float)(GetComponent(c, k.ky) - (double)k.sy * cz);
            float U = (float)((double)cx * by - (double)cy * bx);
            float V = (float)((double)ax * cy - (double)ay * cx);
            float W = (float)((double)bx * ay - (double)by * ax);
            if ((U < 0f || V < 0f || W < 0f) && (U > 0f || V > 0f || W > 0f)) return false;
            float det = (float)((double)U + V + W);
            if (det == 0f) return false;   // ray in the triangle's plane, or a degenerate triangle
            float T = (float)(U * ((double)k.sz * az) + V * ((double)k.sz * bz) + W * ((double)k.sz * cz));
            // Scaled depth test with the determinant's sign folded in (two-sided).
            float sign = det < 0f ? -1f : 1f;
            float Ts = T * sign, dets = det * sign;
            if (Ts < 0f || Ts >= (double)maxT * dets) return false;
            float rcp = 1f / det;
            t = T * rcp;
            bary = new Vector3(U * rcp, V * rcp, W * rcp);
            return true;
        }

        /// <summary>
        /// Closest point on triangle ABC to point P, returns barycentric coords.
        /// Standard Ericson/Real-Time Collision Detection algorithm.
        /// </summary>
        public static Vector3 ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c,
                                                      out Vector3 bary)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap);
            float d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) { bary = new Vector3(1, 0, 0); return a; }

            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp);
            float d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) { bary = new Vector3(0, 1, 0); return b; }

            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f)
            {
                float v0 = d1 / (d1 - d3);
                bary = new Vector3(1 - v0, v0, 0);
                return a + v0 * ab;
            }

            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp);
            float d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) { bary = new Vector3(0, 0, 1); return c; }

            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f)
            {
                float w0 = d2 / (d2 - d6);
                bary = new Vector3(1 - w0, 0, w0);
                return a + w0 * ac;
            }

            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
            {
                float w0 = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                bary = new Vector3(0, 1 - w0, w0);
                return b + w0 * (c - b);
            }

            float denomSum = va + vb + vc;
            // This denominator scales with the fourth power of edge length. An
            // absolute cutoff classified valid millimetre triangles as degenerate,
            // returning a vertex instead of the surface and exceeding the trim reach.
            if (!(denomSum > 0f))
            {
                // Degenerate triangle — return nearest vertex
                float da = (p - a).sqrMagnitude;
                float db = (p - b).sqrMagnitude;
                float dc = (p - c).sqrMagnitude;
                if (da <= db && da <= dc) { bary = new Vector3(1, 0, 0); return a; }
                if (db <= dc) { bary = new Vector3(0, 1, 0); return b; }
                bary = new Vector3(0, 0, 1); return c;
            }
            float denom = 1f / denomSum;
            float sv = vb * denom;
            float sw = vc * denom;
            bary = new Vector3(1 - sv - sw, sv, sw);
            return a + sv * ab + sw * ac;
        }

        static float GetComponent(Vector3 v, int axis)
        {
            if (axis == 0) return v.x;
            if (axis == 1) return v.y;
            return v.z;
        }

        // ── GPU Serialization ──

        /// <summary>
        /// GPU-friendly BVH node (matches compute shader BVHNode struct).
        /// 10 floats + 4 ints = 56 bytes per node.
        /// </summary>
        public struct GPUNode
        {
            public Vector3 bMin;
            public Vector3 bMax;
            public int left;
            public int right;
            public int triStart;
            public int triCount;
        }

        /// <summary>
        /// Serialize BVH data for GPU compute shader.
        /// Returns: nodes array, triangle index remapping, vertices, triangle indices.
        /// </summary>
        /// <summary>Levels below the root (0 for a lone root). The GPU traversal keeps a
        /// fixed stack and drops what it cannot push, so <see cref="GpuBvh"/> checks this.</summary>
        public int Depth
        {
            get
            {
                lock (nodes)
                {
                    if (levels < 0) levels = Levels();
                    return levels;
                }
            }
        }

        int Levels()
        {
            int depth = 0;
            var pending = new System.Collections.Generic.Stack<(int node, int level)>();
            pending.Push((0, 0));
            while (pending.Count > 0)
            {
                var (node, level) = pending.Pop();
                depth = Math.Max(depth, level);
                if (nodes[node].left >= 0) pending.Push((nodes[node].left, level + 1));
                if (nodes[node].right >= 0) pending.Push((nodes[node].right, level + 1));
            }
            return depth;
        }

        public void GetGPUData(out GPUNode[] gpuNodes, out int[] gpuTriIndices,
            out Vector3[] gpuVerts, out int[] gpuTris)
        {
            gpuNodes = new GPUNode[nodeCount];
            for (int i = 0; i < nodeCount; i++)
            {
                gpuNodes[i] = new GPUNode
                {
                    bMin = nodes[i].bMin,
                    bMax = nodes[i].bMax,
                    left = nodes[i].left,
                    right = nodes[i].right,
                    triStart = nodes[i].triStart,
                    triCount = nodes[i].triCount
                };
            }
            gpuTriIndices = (int[])triIndices.Clone();
            gpuVerts = verts;  // already world-space
            gpuTris = tris;
        }
    }
}
