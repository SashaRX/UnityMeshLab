// ProbeRayAcceleration.cs — the hook through which Editor/Burst answers ProbeGeometryIndex's rays and nearest-surface
// queries outside managed code, where Embree (TriangleRays, the meshlab-rays plugin) does not answer them first. The Burst assembly (com.unity.burst in the project) sets it; without it the index walks the
// tree in C#. Both give the same answer, bit for bit: the kernel visits TriangleBvh's nodes in the managed order and calls
// TriangleBvh's own ray tests, and measures a point's distance to a triangle as the editor's Mono rounds it.

using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class ProbeRayAcceleration
    {
        // One query against an index's tree: a ray (TriangleBvh.RaycastInGroups) or a point (TriangleBvh.FindNearestInGroups).
        internal struct Query
        {
            // The ray's origin and unit direction; for Nearest, origin is the point.
            public Vector3 origin, direction;
            // A ray's length; for Nearest the radius.
            public float reach;
            // A ray's hits nearer than this are the surface it starts on (ProbeGeometryIndex.MinRayDistance).
            public float minDistance;
            // The most nodes on a path from the root to a leaf (TriangleBvh.PathNodes), read once per index.
            public int pathNodes;
            // The source of accept[0]: accept[s - firstSource] tells whether source s takes part (null accept: every source).
            public int firstSource;
        }

        internal struct Answer
        {
            // The triangle met (-1: none), a ray's distance to it, a point's nearest point on it and the squared distance.
            public int triangle;
            public float t;
            public Vector3 point;
            public float distSq;
            // Whether the kernel ran compiled (false: Burst fell back to its managed copy).
            public bool native;
        }

        internal delegate Answer QueryFunc(TriangleBvh bvh, int[] sources, byte[] accept, in Query query);

        internal static QueryFunc ray { get; set; }
        internal static QueryFunc nearest { get; set; }
        internal static Func<bool> enabled { get; set; }
        internal static Func<IDisposable> beginTestScope { get; set; }
        // Tests and benchmarks: the managed walk, to compare with the kernel.
        internal static bool off { get; set; }

        // The kernels to use now, or null for the managed walk.
        internal static QueryFunc Ray => On ? ray : null;
        internal static QueryFunc Nearest => On ? nearest : null;

        private static bool On => !off && ray != null && nearest != null && enabled != null && enabled();

        // The kernels' queries in C#, through TriangleBvh: what a kernel answers when the tree is too deep for its stack, and what
        // tests hold it to. Reported as not native.
        internal static Answer ManagedRay(TriangleBvh bvh, int[] sources, byte[] accept, in Query query)
        {
            var hit = bvh.RaycastInGroups(query.origin, query.direction, query.reach, query.minDistance, sources, Filter(accept, query.firstSource));
            return new Answer { triangle = hit.triangleIndex, t = hit.t };
        }

        internal static Answer ManagedNearest(TriangleBvh bvh, int[] sources, byte[] accept, in Query query)
        {
            var hit = bvh.FindNearestInGroups(query.origin, query.reach, sources, Filter(accept, query.firstSource));
            return new Answer { triangle = hit.triangleIndex, point = hit.point, distSq = hit.distSq };
        }

        private static Func<int, bool> Filter(byte[] accept, int first)
        {
            if (accept == null) return null;
            return source => Accepts(accept, first, source);
        }

        internal static bool Accepts(byte[] accept, int first, int source)
        {
            int at = source - first;
            return at >= 0 && at < accept.Length && accept[at] != 0;
        }
    }
}
