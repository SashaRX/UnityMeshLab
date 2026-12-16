using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    // The paths of a single refinement job, in the draft's physics world. A probe may leave the solid it starts in, but
    // that is not permission to cross another wall before the first free sample. Read-only, on the main thread.
    internal sealed class ProbeRefinePath
    {
        private readonly PhysicsScene physics;
        private readonly ProbeGeometryIndex geometry;
        private readonly Dictionary<MeshCollider, ProbeGeometryIndex> meshes = new Dictionary<MeshCollider, ProbeGeometryIndex>();
        private readonly Dictionary<Collider, bool> exits = new Dictionary<Collider, bool>();
        private RaycastHit[] hits = new RaycastHit[16];

        public ProbeRefinePath(Scene scene, ProbeGeometryIndex geometry)
        {
            Physics.SyncTransforms();
            physics = scene.GetPhysicsScene();
            this.geometry = geometry;
        }

        // Both directions see single-sided mesh walls. Use the same layers and trigger policy as the clearance query.
        public bool Blocked(Vector3 from, Vector3 to)
        {
            var delta = to - from;
            float length = delta.magnitude;
            if (length <= ProbeGeometryIndex.MinRayDistance)
                return false;
            var direction = delta / length;
            return physics.Raycast(from, direction, out _, length, ProbeRun.ClearanceLayers, QueryTriggerInteraction.UseGlobal)
                || physics.Raycast(to, -direction, out _, length, ProbeRun.ClearanceLayers, QueryTriggerInteraction.UseGlobal)
                || geometry != null && !geometry.Visible(from, to);
        }

        // Called only for a probe whose start fails clearance, with a free destination. Clearance alone does not mean the
        // origin is inside a particular collider: a nearby wall must still block the path.
        public bool ExitBlocked(Vector3 from, Vector3 to)
        {
            var delta = to - from;
            float length = delta.magnitude;
            if (length <= ProbeGeometryIndex.MinRayDistance)
                return false;
            var direction = delta / length;
            exits.Clear();
            return CrossesCollider(from, direction, length, from, to) || CrossesCollider(to, -direction, length, from, to)
                || GeometryExitBlocked(geometry, from, to);
        }

        private bool CrossesCollider(Vector3 origin, Vector3 direction, float length, Vector3 from, Vector3 to)
        {
            int count;
            // Results are unordered, and a full buffer may hide a wall. Grow and repeat before examining any hit.
            while ((count = physics.Raycast(origin, direction, hits, length, ProbeRun.ClearanceLayers, QueryTriggerInteraction.UseGlobal)) == hits.Length)
                Array.Resize(ref hits, hits.Length * 2);
            for (int i = 0; i < count; i++)
            {
                var collider = hits[i].collider;
                if (!exits.TryGetValue(collider, out bool allowed))
                {
                    allowed = CanLeave(collider, from, to);
                    exits.Add(collider, allowed);
                }
                if (!allowed)
                    return true;
            }
            return false;
        }

        private bool CanLeave(Collider collider, Vector3 from, Vector3 to)
        {
            if (!collider.bounds.Contains(from))
                return false;
            if (collider is MeshCollider mesh && !mesh.convex)
            {
                if (mesh.sharedMesh == null)
                    return false;
                if (!meshes.TryGetValue(mesh, out var shape))
                {
                    var data = ProbeMeshReader.ReadFlat(mesh.sharedMesh);
                    var triangles = new List<ProbeTriangle>();
                    var matrix = mesh.transform.localToWorldMatrix;
                    ProbeColliderCapture.AddMesh(triangles, data.vertices, data.indices, matrix);
                    if (matrix.determinant < 0f)
                        for (int i = 0; i < triangles.Count; i++)
                        {
                            // Mirrored: the second and third corners change places and the normal turns with them.
                            var face = triangles[i];
                            (face.b, face.c) = (face.c, face.b);
                            face.normal = -face.normal;
                            triangles[i] = face;
                        }
                    shape = new ProbeGeometryIndex(triangles.ToArray(), CancellationToken.None);
                    meshes.Add(mesh, shape);
                }
                // A mesh collider may contain several disconnected solids. Ignoring the whole collider would permit
                // leaving the first solid and passing through the next one with the same collider ID.
                return !shape.IsFree(from, 0f) && !GeometryExitBlocked(shape, from, to);
            }
            // A straight segment from within a convex shape has only one exit. ClosestPoint is supported for these shapes;
            // unsupported colliders fail conservatively instead of being ignored by their bounds alone.
            bool convex = collider is BoxCollider || collider is SphereCollider || collider is CapsuleCollider
                || collider is MeshCollider convexMesh && convexMesh.convex;
            if (!convex || (collider.ClosestPoint(from) - from).sqrMagnitude > 1e-10f)
                return false;
            // ClosestPoint also returns the origin on the surface. Starting on a face and going inward crosses the solid;
            // a short ray from just behind the origin detects that entry without rejecting an outward departure.
            var direction = (to - from).normalized;
            float edge = 4f * ProbeGeometryIndex.MinRayDistance;
            return !collider.Raycast(new Ray(from - direction * edge, direction), out _, edge * 2f);
        }

        // The rendered geometry (or a non-convex collider): permit one outward surface from inside, then require the rest
        // of the segment to be clear, including other faces of the same source. Ambiguous or nested surfaces stay blocked.
        internal static bool GeometryExitBlocked(ProbeGeometryIndex geometry, Vector3 from, Vector3 to)
        {
            if (geometry == null)
                return false;
            var delta = to - from;
            float length = delta.magnitude;
            if (length <= ProbeGeometryIndex.MinRayDistance)
                return false;
            var direction = delta / length;
            float edge = 4f * ProbeGeometryIndex.MinRayDistance;
            if (geometry.Ray(from - direction * edge, direction, edge * 2f, out var boundary)
                && Vector3.Dot(boundary.normal, direction) < 0f)
                return true;
            if (!geometry.Ray(from, direction, length, out var first))
                return false;
            // IsFree also rejects a lone back-facing wall: that is not a containing solid. Require a closed, consistently
            // wound source before treating its outward face as the initial exit.
            if (Vector3.Dot(first.normal, direction) <= 0f || !geometry.IsClosedSource(first.source))
                return true;
            float passed = first.distance + 2f * ProbeGeometryIndex.MinRayDistance;
            return passed < length && geometry.Ray(from + direction * passed, direction, length - passed, out _);
        }
    }
}
