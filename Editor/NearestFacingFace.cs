// NearestFacingFace.cs — the nearest face of a list among those that face a direction

using System;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// The nearest face to a point among the faces of a list whose normals lie within a limit of
    /// a direction: the one a scan of the list would take, found through a tree. Of faces equally
    /// near the first of the list is taken, whichever the tree meets first: at an edge that two
    /// charts share both faces are as near, and each has a UV of its own. A query is kept in the
    /// object while it runs, so one thread asks at a time.
    /// </summary>
    internal sealed class NearestFacingFace
    {
        internal readonly struct Hit
        {
            /// <summary>The mesh's face, -1 when none faces the direction.</summary>
            internal readonly int face;
            internal readonly float distSq;
            internal readonly Vector3 barycentric;

            internal Hit(int face, float distSq, Vector3 barycentric)
            {
                this.face = face; this.distSq = distSq; this.barycentric = barycentric;
            }

            internal static Hit None => new Hit(-1, float.MaxValue, Vector3.zero);
        }

        // When no more faces than this face the direction, they are measured one by one: a tree
        // knows nothing of normals and would walk to its last leaf for a face it has few of or none.
        const int kFewFaces = 32;

        readonly int[] faces; // the mesh's face of each listed one
        readonly Vector3[] a, b, c; // the corners, by the mesh's faces
        readonly Vector3[] normals; // in the list's order
        readonly TriangleBvh tree; // over the listed faces in the list's order; null when they are few
        readonly float treeReach; // the largest coordinate in the tree
        readonly int[] facing = new int[kFewFaces];
        readonly Predicate<TriangleBvh.HitResult> takeNearer;
        TriangleBvh.HitResult nearest;

        /// <summary>Over the listed faces of a mesh given by its faces' corners and normals.</summary>
        internal NearestFacingFace(int[] listed, Vector3[] a, Vector3[] b, Vector3[] c, Vector3[] faceNormals)
            : this(listed, a, b, c, ListedNormals(listed, faceNormals), listed.Length > kFewFaces ? Tree(listed, a, b, c) : null)
        {
        }

        /// <summary>The same over a tree that exists, with the normals of its faces in the list's order.</summary>
        internal NearestFacingFace(int[] listed, Vector3[] a, Vector3[] b, Vector3[] c, Vector3[] listedNormals, TriangleBvh tree)
        {
            faces = listed; normals = listedNormals;
            this.a = a; this.b = b; this.c = c;
            this.tree = tree;
            if (tree == null) return;
            treeReach = Reach(tree);
            takeNearer = TakeNearer;
        }

        static Vector3[] ListedNormals(int[] listed, Vector3[] faceNormals)
        {
            var normals = new Vector3[listed.Length];
            for (int i = 0; i < listed.Length; i++) normals[i] = faceNormals[listed[i]];
            return normals;
        }

        static TriangleBvh Tree(int[] listed, Vector3[] a, Vector3[] b, Vector3[] c)
        {
            var corners = new Vector3[listed.Length * 3];
            var indices = new int[listed.Length * 3];
            for (int i = 0; i < listed.Length; i++)
            {
                int face = listed[i], corner = i * 3;
                corners[corner] = a[face]; corners[corner + 1] = b[face]; corners[corner + 2] = c[face];
            }
            for (int i = 0; i < indices.Length; i++) indices[i] = i;
            return new TriangleBvh(corners, indices);
        }

        static float Reach(TriangleBvh tree)
            => GroupedShellTransfer.LargestComponent(tree.Nodes[0].bMin, tree.Nodes[0].bMax);

        internal Hit Find(Vector3 point, Vector3 direction, float dotMin)
        {
            int count = 0;
            for (int i = 0; i < normals.Length; i++)
            {
                if (Vector3.Dot(normals[i], direction) < dotMin) continue;
                if (count == kFewFaces) return Search(point, direction, dotMin);
                facing[count++] = i;
            }
            var best = Hit.None;
            for (int i = 0; i < count; i++)
            {
                int face = faces[facing[i]];
                Vector3 closest = TriangleBvh.ClosestPointOnTriangle(point, a[face], b[face], c[face], out var barycentric);
                float distSq = (closest - point).sqrMagnitude;
                if (distSq < best.distSq) best = new Hit(face, distSq, barycentric);
            }
            return best;
        }

        Hit Search(Vector3 point, Vector3 direction, float dotMin)
        {
            nearest = tree.FindNearestNormalFiltered(point, direction, normals, dotMin);
            if (nearest.triangleIndex < 0) return Hit.None;
            // The first of the faces at that distance. The look goes farther by what single
            // precision may take off a distance this far from the origin: a face the tree passed
            // over by its box can still measure as near.
            float reach = Mathf.Sqrt(nearest.distSq)
                + 4e-6f * Mathf.Max(treeReach, GroupedShellTransfer.LargestComponent(point, point));
            long comparisons = 0;
            tree.AnyNormalFilteredWithin(point, direction, normals, dotMin, reach * reach, takeNearer,
                ref comparisons, long.MaxValue, CancellationToken.None);
            return new Hit(faces[nearest.triangleIndex], nearest.distSq, nearest.barycentric);
        }

        // Never asks the walk to stop: it is to see every face within reach.
        bool TakeNearer(TriangleBvh.HitResult hit)
        {
            if (hit.distSq < nearest.distSq || (hit.distSq <= nearest.distSq && hit.triangleIndex < nearest.triangleIndex))
                nearest = hit;
            return false;
        }
    }
}
