using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    // Colliders the player's CharacterController collides with, as world triangles. Reachability (spec §4.2) uses these,
    // because the player is stopped by colliders, not by what is rendered. Read-only, main thread.
    internal static class ProbeColliderCapture
    {
        private const int Around = 12;
        private const int RingsPerHemisphere = 4;

        public sealed class Result
        {
            public ProbeTriangle[] Triangles;
            // ProbeTriangle.source indexes this: the path of the collider's object.
            public List<string> Names = new List<string>();
            public int Meshes;
            public int Boxes;
            public int Spheres;
            public int Capsules;
            public int Skipped;
        }

        // By the project's scene rules: the hand-placed reference probes stay out, the player's layer is the rules'.
        public static Result Capture(Scene scene, Bounds region, ProbeSceneRules rules) =>
            Capture(scene, region, ProbeSceneCapture.ReferenceRoot(scene, rules), rules.playerLayer, rules.Areas);

        // areas: the objects of an excluded area are not read either.
        public static Result Capture(Scene scene, Bounds region, Transform excluded, int playerLayer, ProbeAreaScope areas = null)
        {
            Func<CancellationToken, Result> build = null;
            ProbeHierarchyWalk.Drain(Steps(scene, region, excluded, playerLayer, areas, null, half => build = half));
            return build(default);
        }

        // Capture's half that reads the scene, in steps: what each collider is, its mesh and its place; a step is yielded
        // whenever due says so (null: never), a collider destroyed between two steps is passed over. take gets the other half,
        // plain data safe on a worker: the colliders' triangles in the world, millions of them on a level.
        internal static IEnumerator<float> Steps(Scene scene, Bounds region, Transform excluded, int playerLayer, ProbeAreaScope areas, Func<bool> due,
            Action<Func<CancellationToken, Result>> take)
        {
            ProbeSceneObjects objects = null;
            using (var walk = ProbeSceneObjects.ReadSteps(scene, due, read => objects = read))
                while (walk.MoveNext())
                    yield return .5f * walk.Current;
            using (var steps = Steps(objects, region, excluded, playerLayer, areas, due, take))
                while (steps.MoveNext())
                    yield return .5f + .5f * steps.Current;
        }

        // The same from the scene's objects read before (ProbeSceneObjects), for many regions of one scene.
        internal static IEnumerator<float> Steps(ProbeSceneObjects sceneObjects, Bounds region, Transform excluded, int playerLayer, ProbeAreaScope areas,
            Func<bool> due, Action<Func<CancellationToken, Result>> take)
        {
            var result = new Result();
            // Each collider's triangles by what was read of it, in the order of the names.
            var shapes = new List<Action<List<ProbeTriangle>>>();
            var meshCache = new Dictionary<Mesh, (Vector3[] vertices, int[] indices)>();
            for (int i = 0; i < sceneObjects.Colliders.Count; i++)
            {
                if (due != null && due())
                    yield return (float)i / sceneObjects.Colliders.Count;
                var (collider, bounds) = sceneObjects.Colliders[i];
                if (!region.Intersects(bounds) || collider == null || !StopsPlayer(collider, excluded, playerLayer)
                    || areas != null && areas.IsExcluded(collider.transform))
                    continue;
                shapes.Add(Shape(collider, result, meshCache));
                result.Names.Add(HierarchyPath.Of(collider.transform) + " (" + collider.GetType().Name + ")");
            }
            take(cancel =>
            {
                var triangles = new List<ProbeTriangle>();
                for (int source = 0; source < shapes.Count; source++)
                {
                    cancel.ThrowIfCancellationRequested();
                    int first = triangles.Count;
                    shapes[source]?.Invoke(triangles);
                    for (int i = first; i < triangles.Count; i++)
                    {
                        var triangle = triangles[i];
                        triangle.source = source;
                        triangles[i] = triangle;
                    }
                }
                result.Triangles = triangles.ToArray();
                return result;
            });
        }

        // One collider read, as what adds its triangles (no Unity object in it), and counted; null for a kind that is not read.
        private static Action<List<ProbeTriangle>> Shape(Collider collider, Result result, Dictionary<Mesh, (Vector3[] vertices, int[] indices)> meshCache)
        {
            var matrix = collider.transform.localToWorldMatrix;
            switch (collider)
            {
                case MeshCollider meshCollider when meshCollider.sharedMesh != null:
                    // The raw mesh can be concave; a convex collider fills its hull. Use its conservative local box.
                    if (meshCollider.convex)
                    {
                        var bounds = meshCollider.sharedMesh.bounds;
                        result.Boxes++;
                        return triangles => AddBox(triangles, bounds.center, bounds.size, matrix);
                    }
                    if (!meshCache.TryGetValue(meshCollider.sharedMesh, out var mesh))
                    {
                        mesh = ProbeMeshReader.ReadFlat(meshCollider.sharedMesh);
                        meshCache.Add(meshCollider.sharedMesh, mesh);
                    }
                    result.Meshes++;
                    return triangles => AddMesh(triangles, mesh.vertices, mesh.indices, matrix);
                case BoxCollider box:
                    Vector3 middle = box.center, size = box.size;
                    result.Boxes++;
                    return triangles => AddBox(triangles, middle, size, matrix);
                case SphereCollider sphere:
                    result.Spheres++;
                    return SphereShape(sphere, matrix);
                case CapsuleCollider capsule:
                    result.Capsules++;
                    return CapsuleShape(capsule, matrix);
                default:
                    // Terrain and wheel colliders do not occur in interiors; they are counted so a report shows them.
                    result.Skipped++;
                    return null;
            }
        }

        // Whether a collider of an active object is one the player runs into: enabled, solid, on a layer the player's layer
        // collides with, and not one of the probes placed by hand (under excluded).
        public static bool StopsPlayer(Collider collider, Transform excluded, int playerLayer) =>
            collider.enabled && !collider.isTrigger && !(collider is CharacterController)
            && !Physics.GetIgnoreLayerCollision(playerLayer, collider.gameObject.layer)
            && (excluded == null || !collider.transform.IsChildOf(excluded));

        // A mirrored object's triangles are wound the other way round in the world: turned back, so their normals look out of the
        // solid, a floor's up (ProbeOutdoorSurface takes no other for a floor).
        public static void AddMesh(List<ProbeTriangle> result, Vector3[] vertices, int[] indices, Matrix4x4 matrix)
        {
            bool mirrored = matrix.determinant < 0f;
            var world = new Vector3[vertices.Length];
            for (int i = 0; i < world.Length; i++)
                world[i] = matrix.MultiplyPoint3x4(vertices[i]);
            for (int i = 0; i < indices.Length; i += 3)
                Add(result, world[indices[i]], world[indices[i + 1]], world[indices[i + 2]], mirrored);
        }

        public static void AddBox(List<ProbeTriangle> result, Vector3 center, Vector3 size, Matrix4x4 matrix)
        {
            bool mirrored = matrix.determinant < 0f;
            var corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
            {
                var local = center + Vector3.Scale(size * .5f, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                corners[i] = matrix.MultiplyPoint3x4(local);
            }
            int[][] faces = { new[] { 0, 4, 6, 2 }, new[] { 1, 3, 7, 5 }, new[] { 0, 1, 5, 4 }, new[] { 2, 6, 7, 3 }, new[] { 0, 2, 3, 1 }, new[] { 4, 5, 7, 6 } };
            foreach (var face in faces)
            {
                Add(result, corners[face[0]], corners[face[1]], corners[face[2]], mirrored);
                Add(result, corners[face[0]], corners[face[2]], corners[face[3]], mirrored);
            }
        }

        // A sphere collider as PhysX has it, whatever the scale of its object: a sphere still, its radius by the largest of the
        // three scales. What adds its triangles, no Unity object in it; the capsule's the same.
        internal static Action<List<ProbeTriangle>> SphereShape(SphereCollider sphere, Matrix4x4 matrix)
        {
            var scale = sphere.transform.lossyScale;
            var center = matrix.MultiplyPoint3x4(sphere.center);
            float radius = sphere.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            return triangles => AddCapsule(triangles, center, Vector3.up, radius, 0f);
        }

        // PhysX scales a capsule radius by the larger of the two cross-axis scales and its height by the axis scale.
        internal static Action<List<ProbeTriangle>> CapsuleShape(CapsuleCollider capsule, Matrix4x4 matrix)
        {
            var scale = capsule.transform.lossyScale;
            int axis = capsule.direction;
            float radiusScale = axis == 0 ? Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z))
                : axis == 1 ? Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z))
                : Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y));
            var localAxis = axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;
            Vector3 center = matrix.MultiplyPoint3x4(capsule.center), along = matrix.MultiplyVector(localAxis).normalized;
            float radius = capsule.radius * radiusScale, height = capsule.height * Mathf.Abs(scale[axis]);
            return triangles => AddCapsule(triangles, center, along, radius, height);
        }

        // A sphere is a capsule of zero height. Rings run from pole to pole; the cylinder part joins the two hemispheres.
        public static void AddCapsule(List<ProbeTriangle> result, Vector3 center, Vector3 axis, float radius, float height)
        {
            float half = Mathf.Max(0f, height * .5f - radius);
            var u = Vector3.Cross(axis, Mathf.Abs(axis.y) < .9f ? Vector3.up : Vector3.right).normalized;
            var v = Vector3.Cross(axis, u);
            var rings = new List<Vector3[]>();
            for (int hemisphere = 0; hemisphere < 2; hemisphere++)
            {
                for (int step = 0; step <= RingsPerHemisphere; step++)
                {
                    float latitude = hemisphere == 0
                        ? -Mathf.PI * .5f + step * Mathf.PI * .5f / RingsPerHemisphere
                        : step * Mathf.PI * .5f / RingsPerHemisphere;
                    float ringRadius = Mathf.Cos(latitude) * radius;
                    float along = Mathf.Sin(latitude) * radius + (hemisphere == 0 ? -half : half);
                    var ring = new Vector3[Around];
                    for (int i = 0; i < Around; i++)
                    {
                        float angle = i * Mathf.PI * 2f / Around;
                        ring[i] = center + axis * along + (u * Mathf.Cos(angle) + v * Mathf.Sin(angle)) * ringRadius;
                    }
                    rings.Add(ring);
                }
            }
            for (int r = 0; r + 1 < rings.Count; r++)
            {
                for (int i = 0; i < Around; i++)
                {
                    int j = (i + 1) % Around;
                    Add(result, rings[r][i], rings[r][j], rings[r + 1][j]);
                    Add(result, rings[r][i], rings[r + 1][j], rings[r + 1][i]);
                }
            }
        }

        private static void Add(List<ProbeTriangle> result, Vector3 a, Vector3 b, Vector3 c, bool mirrored = false)
        {
            if (mirrored)
                (b, c) = (c, b);
            var cross = Vector3.Cross(b - a, c - a);
            if (cross.sqrMagnitude < 1e-20f)
                return;
            result.Add(new ProbeTriangle(a, b, c, cross.normalized, 0, false));
        }
    }
}
