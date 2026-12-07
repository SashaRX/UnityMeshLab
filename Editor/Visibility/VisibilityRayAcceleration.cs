// VisibilityRayAcceleration.cs — the hook through which Editor/Burst runs a point's lines of sight outside managed code.
// The Burst assembly (com.unity.burst in the project) sets sees; without it the analysis walks the tree in C#. Both give
// the same answer, line for line: the kernel calls TriangleBvh's own ray tests.

using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class VisibilityRayAcceleration
    {
        // One point against a slice of its eyes, as VisibilityAnalysis.Sees tries them: the first eye whose line is clear.
        internal struct Query
        {
            public Vector3 point, normal;
            public float maxDistance;
            public bool backFaces;
            public int start, count;
        }

        internal struct Answer
        {
            // The eye reached (-1: none of the slice) and the point's distance to it.
            public int eye;
            public float length;
            // Lines cast, and of those the ones a recent blocker answered.
            public long rays, hits;
            // Whether the kernel ran compiled (false: Burst fell back to its managed copy).
            public bool native;
        }

        // recent: the object's recent blockers, updated as TriangleBvh.Occluded updates them (null: none).
        internal delegate Answer SeesFunc(TriangleBvh bvh, Vector3[] eyes, int[] sorted, int[] recent, in Query query);

        internal static SeesFunc sees { get; set; }
        internal static Func<bool> enabled { get; set; }
        internal static Func<IDisposable> beginTestScope { get; set; }
        // Tests: the managed loop, to compare with the kernel.
        internal static bool off { get; set; }

        // The kernel to use now, or null for the managed loop.
        internal static SeesFunc Kernel => !off && sees != null && enabled != null && enabled() ? sees : null;

        // The kernel's lines in C#, through TriangleBvh.Occluded: what a kernel answers when it cannot run compiled, and what
        // tests hold it to. Reported as not native.
        internal static Answer ManagedSees(TriangleBvh bvh, Vector3[] eyes, int[] sorted, int[] recent, in Query query)
        {
            var answer = new Answer { eye = -1 };
            for (int i = query.start; i < query.start + query.count; i++)
            {
                int e = sorted[i];
                if (!VisibilityLine.Cast(query.point, query.normal, eyes[e], query.maxDistance, query.backFaces, out var start,
                    out var direction, out float reach, out float length))
                    continue;
                answer.rays++;
                bool blocked = recent != null ? bvh.Occluded(start, direction, reach, recent, ref answer.hits) : bvh.Occluded(start, direction, reach);
                if (blocked) continue;
                answer.eye = e;
                answer.length = length;
                break;
            }
            return answer;
        }
    }

    // The line from a point to an eye as the analysis casts it, managed or in the Burst kernel (a class with no static
    // state, so Burst compiles it as it is).
    internal static class VisibilityLine
    {
        // A point is lifted this far off its face, so its own face (or a coincident one) does not hide it.
        internal const float SurfaceOffset = .01f;

        // False when the eye is out of reach, behind the face unless back faces count, or on the point. The line starts off
        // the face, on the eye's side.
        internal static bool Cast(Vector3 p, Vector3 n, Vector3 eye, float maxDistance, bool backFaces,
            out Vector3 start, out Vector3 direction, out float reach, out float length)
        {
            start = direction = default;
            reach = 0f;
            var toEye = eye - p;
            length = Length(toEye);
            if (length > maxDistance || length < 1e-4f) return false;
            // In double, as TriangleBvh.Watertight: Mono and Burst then round the same sum the same way.
            float facing = (float)((double)n.x * toEye.x + (double)n.y * toEye.y + (double)n.z * toEye.z);
            if (facing <= 0f && !backFaces) return false;
            start = p + (facing >= 0f ? n : -n) * SurfaceOffset;
            var ray = eye - start;
            reach = Length(ray);
            if (reach < 1e-4f) return false;
            direction = ray / reach;
            return true;
        }

        // A vector's length, its squares summed in double: Mono may keep the float sum in double where Burst rounds it to
        // float, so Vector3.magnitude can differ in the last bit between the two.
        static float Length(Vector3 v) => (float)Math.Sqrt((double)v.x * v.x + (double)v.y * v.y + (double)v.z * v.z);
    }
}
