// VisibilityWalls.cs — the colliders that stop the player as triangles in one TriangleRays (Embree when the
// meshlab-rays plugin loads, else a TriangleBvh), for the wall tests of the walking
// read (rooms behind doors joined, parkour climbed): a segment crosses a wall or not. The colliders are read on the main
// thread in short steps (Capture: a root's colliders a step, a mesh's buffers copied once per mesh), the triangles placed in
// the world and the tree built on a worker (Build), and every test after runs on any thread at once: no physics query, so
// nothing waits for the main thread. A collider is a wall by the read's own test (its layer stops the player, it is in no
// excluded area, it is no open door), on every layer, as the physics rays it replaces queried. Its triangles are hit from
// either side (a physics ray misses a mesh collider's back faces and a primitive it starts in): a thin wall stops the
// player whichever way they come.

using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal sealed class VisibilityWalls
    {
        readonly TriangleRays tree;

        VisibilityWalls(TriangleRays tree, int triangles, int colliders)
        {
            this.tree = tree;
            Triangles = triangles;
            Colliders = colliders;
        }

        /// <summary>How many triangles the walls are made of.</summary>
        internal int Triangles { get; }

        /// <summary>How many colliders gave them.</summary>
        internal int Colliders { get; }

        /// <summary>Whether a wall stands on the segment from a to b. Any thread.</summary>
        internal bool Crossed(Vector3 a, Vector3 b)
        {
            if (tree == null) return false;
            var d = b - a;
            float length = d.magnitude;
            if (length < 1e-4f) return false;
            return tree.Occluded(a, d / length, length);
        }

        /// <summary>The walls of the captured colliders, placed and built into a tree; plain data, on a worker.</summary>
        internal static VisibilityWalls Build(Capture capture, CancellationToken cancel = default)
        {
            // A convex collider is its mesh's hull (an open or dented mesh would let a test through where PhysX stops).
            // One hull per mesh: a mesh read once gives the same buffers to every collider using it (keyed by the array).
            var hulls = new Dictionary<Vector3[], (Vector3[] vertices, int[] indices)>();
            foreach (var (meshVertices, meshIndices, matrix) in capture.convex)
            {
                cancel.ThrowIfCancellationRequested();
                if (!hulls.TryGetValue(meshVertices, out var hull))
                {
                    hull = ConvexHull.Build(meshVertices, out var hv, out var ht) ? (hv, ht) : (meshVertices, meshIndices);
                    hulls.Add(meshVertices, hull);
                }
                capture.meshes.Add((hull.vertices, hull.indices, matrix));
            }
            capture.convex.Clear();
            int vertexCount = capture.primitives.Count * 3, indexCount = capture.primitives.Count * 3;
            foreach (var part in capture.meshes)
            {
                vertexCount += part.vertices.Length;
                indexCount += part.indices.Length;
            }
            var vertices = new Vector3[vertexCount];
            var indices = new int[indexCount];
            int v = 0, i = 0;
            foreach (var t in capture.primitives)
            {
                vertices[v] = t.a; vertices[v + 1] = t.b; vertices[v + 2] = t.c;
                indices[i] = v; indices[i + 1] = v + 1; indices[i + 2] = v + 2;
                v += 3; i += 3;
            }
            foreach (var part in capture.meshes)
            {
                cancel.ThrowIfCancellationRequested();
                int first = v;
                var matrix = part.matrix;
                foreach (var p in part.vertices) vertices[v++] = matrix.MultiplyPoint3x4(p);
                foreach (int index in part.indices) indices[i++] = first + index;
            }
            var tree = indices.Length > 0 ? TriangleRays.Build(vertices, indices, cancel) : null;
            return new VisibilityWalls(tree, indices.Length / 3, capture.Colliders);
        }

        /// <summary>
        /// The colliders of the open scenes that the test keeps, read in steps on the main thread: their triangles (box,
        /// sphere, capsule) or their meshes and placements (mesh, terrain), for Build.
        /// </summary>
        internal sealed class Capture
        {
            // A terrain's heights read at most this many samples a side: a wall test needs no finer ground.
            const int TerrainSamples = 257;

            readonly Func<Collider, bool> blocks;
            readonly Dictionary<Mesh, (Vector3[] vertices, int[] indices)> read = new Dictionary<Mesh, (Vector3[] vertices, int[] indices)>();
            internal readonly List<ProbeTriangle> primitives = new List<ProbeTriangle>();
            internal readonly List<(Vector3[] vertices, int[] indices, Matrix4x4 matrix)> meshes = new List<(Vector3[] vertices, int[] indices, Matrix4x4 matrix)>();
            // The meshes of convex colliders: PhysX walls them in by their hull, made on the worker (Build), once per mesh.
            internal readonly List<(Vector3[] vertices, int[] indices, Matrix4x4 matrix)> convex = new List<(Vector3[] vertices, int[] indices, Matrix4x4 matrix)>();

            /// <summary>blocks: whether a collider is a wall (main thread).</summary>
            internal Capture(Func<Collider, bool> blocks) => this.blocks = blocks;

            /// <summary>How many colliders are walls.</summary>
            internal int Colliders { get; private set; }

            /// <summary>How many walls are of a kind that gives no triangles (a wheel).</summary>
            internal int Skipped { get; private set; }

            /// <summary>Every open scene's colliders, a root's a step: due says when the step has had its share.</summary>
            internal IEnumerator<float> Run(Func<bool> due)
            {
                int sceneCount = SceneManager.sceneCount;
                for (int s = 0; s < sceneCount; s++)
                {
                    var scene = SceneManager.GetSceneAt(s);
                    if (!scene.isLoaded) continue;
                    var roots = scene.GetRootGameObjects();
                    for (int r = 0; r < roots.Length; r++)
                    {
                        if (roots[r] == null) continue;
                        foreach (var collider in roots[r].GetComponentsInChildren<Collider>(false))
                        {
                            Add(collider);
                            if (due()) yield return (s + (r + 1f) / roots.Length) / sceneCount;
                        }
                        if (due()) yield return (s + (r + 1f) / roots.Length) / sceneCount;
                    }
                }
            }

            /// <summary>One collider, when it is a wall (main thread).</summary>
            internal void Add(Collider collider)
            {
                // An inactive object's collider (an inactive root's own comes with GetComponentsInChildren) stops no one.
                if (collider == null || !collider.gameObject.activeInHierarchy || !blocks(collider)) return;
                var transform = collider.transform;
                var matrix = transform.localToWorldMatrix;
                switch (collider)
                {
                    case MeshCollider meshCollider when meshCollider.sharedMesh != null:
                        if (!read.TryGetValue(meshCollider.sharedMesh, out var mesh))
                        {
                            mesh = ProbeMeshReader.ReadFlat(meshCollider.sharedMesh);
                            read.Add(meshCollider.sharedMesh, mesh);
                        }
                        if (meshCollider.convex) convex.Add((mesh.vertices, mesh.indices, matrix));
                        else meshes.Add((mesh.vertices, mesh.indices, matrix));
                        break;
                    case BoxCollider box:
                        ProbeColliderCapture.AddBox(primitives, box.center, box.size, matrix);
                        break;
                    case SphereCollider sphere:
                    {
                        var scale = transform.lossyScale;
                        float most = Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
                        ProbeColliderCapture.AddCapsule(primitives, matrix.MultiplyPoint3x4(sphere.center), Vector3.up, sphere.radius * most, 0f);
                        break;
                    }
                    case CapsuleCollider capsule:
                    {
                        // PhysX scales a capsule's radius by the larger of the two cross-axis scales, its height by the axis scale.
                        var scale = transform.lossyScale;
                        int axis = capsule.direction;
                        float radiusScale = axis == 0 ? Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z))
                            : axis == 1 ? Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z))
                            : Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y));
                        var localAxis = axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;
                        ProbeColliderCapture.AddCapsule(primitives, matrix.MultiplyPoint3x4(capsule.center), matrix.MultiplyVector(localAxis).normalized,
                            capsule.radius * radiusScale, capsule.height * Mathf.Abs(scale[axis]));
                        break;
                    }
                    case TerrainCollider terrain when terrain.terrainData != null:
                        AddTerrain(terrain.terrainData, transform.position);
                        break;
                    default:
                        Skipped++;
                        return;
                }
                Colliders++;
            }

            // A terrain's ground as a grid of triangles, its heights read once at no more than TerrainSamples a side.
            void AddTerrain(TerrainData data, Vector3 position)
            {
                int resolution = data.heightmapResolution;
                if (resolution < 2) return;
                int step = Mathf.Max(1, Mathf.CeilToInt((resolution - 1) / (float)(TerrainSamples - 1)));
                int side = (resolution - 1) / step + 1;
                // The far edge too when the step does not divide the heightmap.
                if ((side - 1) * step < resolution - 1) side++;
                var size = data.size;
                var vertices = new Vector3[side * side];
                for (int z = 0; z < side; z++)
                {
                    // Only the rows sampled are read, not the whole heightmap.
                    int hz = Mathf.Min(resolution - 1, z * step);
                    var row = data.GetHeights(0, hz, resolution, 1);
                    for (int x = 0; x < side; x++)
                    {
                        int hx = Mathf.Min(resolution - 1, x * step);
                        vertices[z * side + x] = new Vector3(hx / (float)(resolution - 1) * size.x, row[0, hx] * size.y, hz / (float)(resolution - 1) * size.z);
                    }
                }
                var indices = new int[(side - 1) * (side - 1) * 6];
                int at = 0;
                for (int z = 0; z < side - 1; z++)
                {
                    // Holes: true where the terrain is solid, one per heightmap cell; read a band of rows per row of quads.
                    int z0 = Mathf.Min(resolution - 1, z * step), z1 = Mathf.Min(resolution - 1, (z + 1) * step);
                    var solid = z1 > z0 ? data.GetHoles(0, z0, resolution - 1, z1 - z0) : null;
                    for (int x = 0; x < side - 1; x++)
                    {
                        int x0 = Mathf.Min(resolution - 1, x * step), x1 = Mathf.Min(resolution - 1, (x + 1) * step);
                        // A quad over any hole is left out: an opening in the ground (a cave's mouth) stays open.
                        if (solid != null && AnyHole(solid, x0, x1)) continue;
                        int a = z * side + x, b = a + 1, c = a + side, d = c + 1;
                        indices[at++] = a; indices[at++] = c; indices[at++] = b;
                        indices[at++] = b; indices[at++] = c; indices[at++] = d;
                    }
                }
                if (at < indices.Length) Array.Resize(ref indices, at);
                meshes.Add((vertices, indices, Matrix4x4.Translate(position)));
            }

            // Whether a band of hole rows has a hole in the cells from x0 up to x1.
            static bool AnyHole(bool[,] solid, int x0, int x1)
            {
                for (int z = 0; z < solid.GetLength(0); z++)
                    for (int x = x0; x < x1 && x < solid.GetLength(1); x++)
                        if (!solid[z, x]) return true;
                return false;
            }
        }
    }
}
