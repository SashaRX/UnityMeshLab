using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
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
        // What ExitBlockedOnceRead was asked of and does not know yet (ReadWanted reads it), and whether it is the one asking.
        private readonly HashSet<MeshCollider> wantedMeshes = new HashSet<MeshCollider>();
        private readonly HashSet<int> wantedSources = new HashSet<int>();
        private bool later;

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
                || geometry != null && ExitBlocked(geometry, from, to, IsClosed);
        }

        // ExitBlocked for a plan made in steps. A large mesh collider's triangles with their index, and whether a surface is
        // closed, take up to a second to work out: what is not known yet is noted, not worked out, and the answer is none
        // while Waits says so. After ReadWanted the same way is asked again.
        public bool ExitBlockedOnceRead(Vector3 from, Vector3 to)
        {
            later = true;
            try { return ExitBlocked(from, to); }
            finally { later = false; }
        }

        public bool Waits => wantedMeshes.Count > 0 || wantedSources.Count > 0;

        // Works out what ExitBlockedOnceRead noted, in the steps of a job's sliced stage: a mesh read a step, the rest on a worker.
        public IEnumerator<float> ReadWanted()
        {
            foreach (var mesh in wantedMeshes.ToArray())
            {
                // Gone or emptied since it was asked about: nothing to leave through.
                if (mesh == null || mesh.sharedMesh == null)
                {
                    meshes[mesh] = null;
                    wantedMeshes.Remove(mesh);
                    continue;
                }
                UiJob.Doing("a mesh collider read for the way out of it");
                var (vertices, indices) = ProbeMeshReader.ReadFlat(mesh.sharedMesh);
                var matrix = mesh.transform.localToWorldMatrix;
                yield return 0f;
                using (var made = UiJob.Wait("Looking through a mesh collider", cancel => ReadyShape(vertices, indices, matrix, cancel), shape => meshes[mesh] = shape, 0f))
                    while (made.MoveNext())
                        yield return made.Current;
                wantedMeshes.Remove(mesh);
            }
            foreach (int source in wantedSources.ToArray())
            {
                using (var asked = UiJob.Wait("Looking for a surface's open edges", _ => geometry.IsClosedSource(source), _ => wantedSources.Remove(source), 0f))
                    while (asked.MoveNext())
                        yield return asked.Current;
            }
        }

        private bool IsClosed(int source)
        {
            if (!later)
                return geometry.IsClosedSource(source);
            if (geometry.ClosedSourceKnown(source, out bool closed))
                return closed;
            wantedSources.Add(source);
            return false;
        }

        // A mesh collider's triangles in the world, all of one source (0).
        private static ProbeGeometryIndex Shape(Vector3[] vertices, int[] indices, Matrix4x4 matrix, CancellationToken cancel)
        {
            var triangles = new List<ProbeTriangle>();
            ProbeColliderCapture.AddMesh(triangles, vertices, indices, matrix);
            return new ProbeGeometryIndex(triangles.ToArray(), cancel);
        }

        // With all that the way out asks of it made: its tree, its verdict.
        private static ProbeGeometryIndex ReadyShape(Vector3[] vertices, int[] indices, Matrix4x4 matrix, CancellationToken cancel)
        {
            var shape = Shape(vertices, indices, matrix, cancel);
            shape.Ready();
            shape.IsClosedSource(0);
            return shape;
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
                    if (later)
                    {
                        wantedMeshes.Add(mesh);
                        return false;
                    }
                    var (vertices, indices) = ProbeMeshReader.ReadFlat(mesh.sharedMesh);
                    shape = Shape(vertices, indices, mesh.transform.localToWorldMatrix, CancellationToken.None);
                    meshes.Add(mesh, shape);
                }
                // A mesh collider may contain several disconnected solids. Ignoring the whole collider would permit
                // leaving the first solid and passing through the next one with the same collider ID.
                return shape != null && !shape.IsFree(from, 0f) && !GeometryExitBlocked(shape, from, to);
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
        internal static bool GeometryExitBlocked(ProbeGeometryIndex geometry, Vector3 from, Vector3 to) =>
            geometry != null && ExitBlocked(geometry, from, to, geometry.IsClosedSource);

        // isClosed: whether a source's surface is closed (ProbeGeometryIndex.IsClosedSource).
        private static bool ExitBlocked(ProbeGeometryIndex geometry, Vector3 from, Vector3 to, Func<int, bool> isClosed)
        {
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
            if (Vector3.Dot(first.normal, direction) <= 0f || !isClosed(first.source))
                return true;
            float passed = first.distance + 2f * ProbeGeometryIndex.MinRayDistance;
            return passed < length && geometry.Ray(from + direction * passed, direction, length - passed, out _);
        }
    }
}
