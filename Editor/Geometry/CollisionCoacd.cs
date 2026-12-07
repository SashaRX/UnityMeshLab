// CollisionCoacd.cs — CoACD convex decomposition (plane cuts guided by concavity, no voxels).
// Built without CoACD's voxel preprocessing, it takes a closed mesh only: CoACD's own rule,
// every directed edge once and its reverse present. Anything else is answered NotClosed and
// the caller decomposes it with V-HACD. No Unity object is touched: safe on a worker.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class CollisionCoacd
    {
        internal enum Status { Ok = 0, BadInput = 1, NotClosed = 2, Failed = 3 }

        /// <summary>The largest concavity a part may keep, relative to the mesh's size: CoACD's own default.</summary>
        internal const float DefaultConcavity = .05f;
        internal const float MinConcavity = .01f;
        internal const float MaxConcavity = 1f;

        internal struct Hull
        {
            internal Vector3[] positions;
            internal int[] indices;
        }

        /// <summary>0 (a settings struct made without its defaults) means the default.</summary>
        internal static float Concavity(float value) => value > 0 ? value : DefaultConcavity;

        internal static bool ValidConcavity(float value) =>
            !float.IsNaN(value) && !float.IsInfinity(value) && value >= 0 && value <= MaxConcavity;

        /// <summary>
        /// Positions welded where they are bit for bit equal (a model's vertices split at UV
        /// seams and hard edges), faces without three distinct corners left out.
        /// </summary>
        internal static void Weld(Vector3[] positions, int[] indices, out Vector3[] welded, out int[] faces)
        {
            var slots = MeshGeometry.WeldPositions(positions, out int count);
            welded = new Vector3[count];
            for (int v = 0; v < positions.Length; v++) welded[slots[v]] = positions[v];
            var kept = new List<int>(indices.Length);
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                int a = slots[indices[t]], b = slots[indices[t + 1]], c = slots[indices[t + 2]];
                if (a == b || b == c || a == c) continue;
                kept.Add(a);
                kept.Add(b);
                kept.Add(c);
            }
            faces = kept.ToArray();
        }

        /// <summary>CoACD's rule for its input: every directed edge once, its reverse present.</summary>
        internal static bool Closed(int[] faces)
        {
            if (faces.Length < 12) return false;
            var edges = new HashSet<(int, int)>();
            for (int t = 0; t + 2 < faces.Length; t += 3)
                for (int k = 0; k < 3; k++)
                    if (!edges.Add((faces[t + k], faces[t + (k + 1) % 3]))) return false;
            foreach (var (a, b) in edges)
                if (!edges.Contains((b, a))) return false;
            return true;
        }

        /// <summary>
        /// The hulls of a closed mesh. <paramref name="maxHulls"/> caps their number, and each
        /// keeps at most <paramref name="maxVertsPerHull"/> corners. The seed is fixed: one mesh,
        /// one answer.
        /// </summary>
        internal static Status Decompose(Vector3[] positions, int[] indices, float concavity,
            int maxHulls, int maxVertsPerHull, out List<Hull> hulls)
        {
            hulls = new List<Hull>();
            if (!ValidConcavity(concavity)) return Status.BadInput;
            Weld(positions, indices, out var welded, out var faces);
            if (!Closed(faces)) return Status.NotClosed;
            var flat = new float[welded.Length * 3];
            for (int v = 0; v < welded.Length; v++)
            {
                flat[v * 3] = welded[v].x;
                flat[v * 3 + 1] = welded[v].y;
                flat[v * 3 + 2] = welded[v].z;
            }
            var ctx = ConvexDecompNative.CoACD_Compute(flat, welded.Length, faces, faces.Length,
                Mathf.Clamp(Concavity(concavity), MinConcavity, MaxConcavity), maxHulls, maxVertsPerHull, 0, out int status);
            if (ctx == IntPtr.Zero) return status == (int)Status.Ok ? Status.Failed : (Status)status;
            try
            {
                int count = ConvexDecompNative.ConvexDecomp_GetHullCount(ctx);
                for (int h = 0; h < count; h++) hulls.Add(ReadHull(ctx, h));
                return Status.Ok;
            }
            finally { ConvexDecompNative.ConvexDecomp_Destroy(ctx); }
        }

        static Hull ReadHull(IntPtr ctx, int h)
        {
            int vertexCount = ConvexDecompNative.ConvexDecomp_GetHullVertexCount(ctx, h);
            int indexCount = ConvexDecompNative.ConvexDecomp_GetHullIndexCount(ctx, h);
            var flat = new float[vertexCount * 3];
            var indices = new int[indexCount];
            ConvexDecompNative.ConvexDecomp_GetHullVertices(ctx, h, flat, flat.Length);
            ConvexDecompNative.ConvexDecomp_GetHullIndices(ctx, h, indices, indices.Length);
            var positions = new Vector3[vertexCount];
            for (int v = 0; v < vertexCount; v++) positions[v] = new Vector3(flat[v * 3], flat[v * 3 + 1], flat[v * 3 + 2]);
            return new Hull { positions = positions, indices = indices };
        }
    }
}
