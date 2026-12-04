using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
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
        public static Result Capture(Scene scene, Bounds region, Transform excluded, int playerLayer, ProbeAreaScope areas = null,
            Func<Collider, bool> include = null)
        {
            var triangles = new List<ProbeTriangle>();
            var result = new Result();
            var meshCache = new Dictionary<Mesh, (Vector3[] vertices, int[] indices)>();
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var collider in root.GetComponentsInChildren<Collider>(false))
                {
                    if (!StopsPlayer(collider, excluded, playerLayer) || !region.Intersects(collider.bounds) || areas != null && areas.IsExcluded(collider.transform)
                        || include != null && !include(collider))
                        continue;

                    var matrix = collider.transform.localToWorldMatrix;
                    int first = triangles.Count;
                    switch (collider)
                    {
                        case MeshCollider meshCollider when meshCollider.sharedMesh != null:
                            // The raw mesh can be concave; a convex collider fills its hull. Use its conservative local box.
                            if (meshCollider.convex)
                            {
                                var bounds = meshCollider.sharedMesh.bounds;
                                AddBox(triangles, bounds.center, bounds.size, matrix);
                                result.Boxes++;
                                break;
                            }
                            if (!meshCache.TryGetValue(meshCollider.sharedMesh, out var mesh))
                            {
                                mesh = ProbeMeshReader.ReadFlat(meshCollider.sharedMesh);
                                meshCache.Add(meshCollider.sharedMesh, mesh);
                            }
                            AddMesh(triangles, mesh.vertices, mesh.indices, matrix);
                            result.Meshes++;
                            break;
                        case BoxCollider box:
                            AddBox(triangles, box.center, box.size, matrix);
                            result.Boxes++;
                            break;
                        case SphereCollider sphere:
                            AddCapsule(triangles, matrix.MultiplyPoint3x4(sphere.center), Vector3.up, sphere.radius * MaxAbs(collider.transform.lossyScale), 0f);
                            result.Spheres++;
                            break;
                        case CapsuleCollider capsule:
                            AddCapsule(triangles, capsule, matrix);
                            result.Capsules++;
                            break;
                        default:
                            // Terrain and wheel colliders do not occur in interiors; they are counted so a report shows them.
                            result.Skipped++;
                            break;
                    }
                    for (int i = first; i < triangles.Count; i++)
                    {
                        var triangle = triangles[i];
                        triangle.source = result.Names.Count;
                        triangles[i] = triangle;
                    }
                    result.Names.Add(PathOf(collider.transform) + " (" + collider.GetType().Name + ")");
                }
            }
            result.Triangles = triangles.ToArray();
            return result;
        }

        // Whether a collider of an active object is one the player runs into: enabled, solid, on a layer the player's layer
        // collides with, and not one of the probes placed by hand (under excluded).
        public static bool StopsPlayer(Collider collider, Transform excluded, int playerLayer) =>
            collider.enabled && !collider.isTrigger && !(collider is CharacterController)
            && !Physics.GetIgnoreLayerCollision(playerLayer, collider.gameObject.layer)
            && (excluded == null || !collider.transform.IsChildOf(excluded));

        private static string PathOf(Transform transform) =>
            transform.parent == null ? transform.name : PathOf(transform.parent) + "/" + transform.name;

        public static void AddMesh(List<ProbeTriangle> result, Vector3[] vertices, int[] indices, Matrix4x4 matrix)
        {
            var world = new Vector3[vertices.Length];
            for (int i = 0; i < world.Length; i++)
                world[i] = matrix.MultiplyPoint3x4(vertices[i]);
            for (int i = 0; i < indices.Length; i += 3)
                Add(result, world[indices[i]], world[indices[i + 1]], world[indices[i + 2]]);
        }

        public static void AddBox(List<ProbeTriangle> result, Vector3 center, Vector3 size, Matrix4x4 matrix)
        {
            var corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
            {
                var local = center + Vector3.Scale(size * .5f, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                corners[i] = matrix.MultiplyPoint3x4(local);
            }
            int[][] faces = { new[] { 0, 4, 6, 2 }, new[] { 1, 3, 7, 5 }, new[] { 0, 1, 5, 4 }, new[] { 2, 6, 7, 3 }, new[] { 0, 2, 3, 1 }, new[] { 4, 5, 7, 6 } };
            foreach (var face in faces)
            {
                Add(result, corners[face[0]], corners[face[1]], corners[face[2]]);
                Add(result, corners[face[0]], corners[face[2]], corners[face[3]]);
            }
        }

        // PhysX scales a capsule radius by the larger of the two cross-axis scales and its height by the axis scale.
        private static void AddCapsule(List<ProbeTriangle> result, CapsuleCollider capsule, Matrix4x4 matrix)
        {
            var scale = capsule.transform.lossyScale;
            int axis = capsule.direction;
            float radiusScale = axis == 0 ? Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z))
                : axis == 1 ? Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z))
                : Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y));
            var localAxis = axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;
            AddCapsule(result, matrix.MultiplyPoint3x4(capsule.center), matrix.MultiplyVector(localAxis).normalized,
                capsule.radius * radiusScale, capsule.height * Mathf.Abs(scale[axis]));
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

        private static void Add(List<ProbeTriangle> result, Vector3 a, Vector3 b, Vector3 c)
        {
            var cross = Vector3.Cross(b - a, c - a);
            if (cross.sqrMagnitude < 1e-20f)
                return;
            result.Add(new ProbeTriangle(a, b, c, cross.normalized, 0, false));
        }

        private static float MaxAbs(Vector3 value) => Math.Max(Math.Abs(value.x), Math.Max(Math.Abs(value.y), Math.Abs(value.z)));
    }
}
