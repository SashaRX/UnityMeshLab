// VisibilityWalls.cs — the colliders that stop the player as triangles in one TriangleRays (native when the
// meshlab-rays plugin loads, else a TriangleBvh), for the wall tests of the walking
// read (rooms behind doors joined, parkour climbed): a segment crosses a wall or not. The colliders are read on the main
// thread in short steps (Capture: a root's colliders a step, a mesh's buffers copied once per mesh), the triangles placed in
// the world and the tree built on a worker (Build), and every test after runs on any thread at once: no physics query, so
// nothing waits for the main thread. A collider is a wall by the read's own test (its layer stops the player, it is in no
// excluded area, it is no open door), on every layer, as the physics rays it replaces queried. Its triangles are hit from
// either side (a physics ray misses a mesh collider's back faces and a primitive it starts in): a thin wall stops the
// player whichever way they come.
// A collider's mesh is read once and kept across reads while the mesh stands as it was (its dirty count and vertex count),
// its hull too: a read after an edit copies only the meshes that changed. The walls' triangles are also hashed by columns
// of the ground (Cells), so a test that was answered before is known to stand where no wall changed (VisibilityWalkingMemo).

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    // Owns its tree: Dispose frees the native scene at once (VisibilityScene.Reading disposes it when the read ends, after
    // the last worker that tests it), not when the finalizer finds it.
    internal sealed class VisibilityWalls : IDisposable
    {
        readonly TriangleRays tree;

        /// <summary>Frees the tree; Crossed must not be asked after it.</summary>
        public void Dispose() => tree?.Dispose();

        VisibilityWalls(TriangleRays tree, int triangles, int colliders, VisibilityCellHashes cells)
        {
            this.tree = tree;
            Triangles = triangles;
            Colliders = colliders;
            Cells = cells;
        }

        /// <summary>The walls' triangles hashed by columns of the ground: what changed between two reads, and where.</summary>
        internal VisibilityCellHashes Cells { get; }

        // A collider mesh's buffers as read, kept across reads by the mesh's instance while its dirty count and vertex count
        // stand: main thread. Dropped whole past MostKeptVertices, and when an asset a collider is made of is imported.
        static readonly Dictionary<int, (int dirty, int vertexCount, Bounds bounds, Vector3[] vertices, int[] indices)> MeshReads =
            new Dictionary<int, (int dirty, int vertexCount, Bounds bounds, Vector3[] vertices, int[] indices)>();
        static long keptVertices;
        const long MostKeptVertices = 16L << 20;
        // A convex mesh's hull, by the buffers it was made of: any thread.
        static readonly ConditionalWeakTable<Vector3[], Tuple<Vector3[], int[]>> Hulls = new ConditionalWeakTable<Vector3[], Tuple<Vector3[], int[]>>();

        /// <summary>Whether the mesh was read as a collider's: an edit of it touches the walls (main thread).</summary>
        internal static bool ReadColliderMesh(Mesh mesh) => mesh != null && MeshReads.ContainsKey(mesh.GetInstanceID());

        /// <summary>Forgets the meshes read (an asset a collider is made of was imported): main thread.</summary>
        internal static void ForgetMeshes()
        {
            MeshReads.Clear();
            keptVertices = 0;
        }

        /// <summary>
        /// Marks one mesh's read out of date: it was edited in memory (main thread). The entry stays, so ReadColliderMesh
        /// still says the walls were read from it, whichever handler of the same change asks first.
        /// </summary>
        internal static void ForgetMesh(Mesh mesh)
        {
            if (mesh == null || !MeshReads.TryGetValue(mesh.GetInstanceID(), out var kept)) return;
            kept.dirty = Stale;
            MeshReads[mesh.GetInstanceID()] = kept;
        }

        // A dirty count no mesh has: the kept read is out of date.
        const int Stale = int.MinValue;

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
            // Kept across reads with the buffers (MeshOf gives the same arrays while the mesh stands).
            foreach (var (meshVertices, meshIndices, matrix) in capture.convex)
            {
                cancel.ThrowIfCancellationRequested();
                if (!Hulls.TryGetValue(meshVertices, out var hull))
                {
                    hull = ConvexHull.Build(meshVertices, out var hv, out var ht) ? Tuple.Create(hv, ht) : Tuple.Create(meshVertices, meshIndices);
                    // Another worker may have made it meanwhile: either is the same hull.
                    try { Hulls.Add(meshVertices, hull); }
                    catch (ArgumentException) { /* made by another read */ }
                }
                capture.meshes.Add((hull.Item1, hull.Item2, matrix));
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
            var cells = new VisibilityCellHashes(VisibilityCellHashes.WallCell);
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                if ((t & 16383) == 0) cancel.ThrowIfCancellationRequested();
                cells.Add(vertices[indices[t]], vertices[indices[t + 1]], vertices[indices[t + 2]]);
            }
            // The tree last: a cancel after it was built would leave its native scene with no one to free it.
            var tree = indices.Length > 0 ? TriangleRays.Build(vertices, indices, cancel) : null;
            return new VisibilityWalls(tree, indices.Length / 3, capture.Colliders, cells);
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
            internal readonly List<ProbeTriangle> primitives = new List<ProbeTriangle>();
            internal readonly List<(Vector3[] vertices, int[] indices, Matrix4x4 matrix)> meshes = new List<(Vector3[] vertices, int[] indices, Matrix4x4 matrix)>();
            // The meshes of convex colliders: PhysX walls them in by their hull, made on the worker (Build), once per mesh.
            internal readonly List<(Vector3[] vertices, int[] indices, Matrix4x4 matrix)> convex = new List<(Vector3[] vertices, int[] indices, Matrix4x4 matrix)>();

            /// <summary>blocks: whether a collider is a wall (main thread).</summary>
            internal Capture(Func<Collider, bool> blocks) => this.blocks = blocks;

            // A collider mesh's buffers: the ones kept while the mesh stands as it was, else read now (main thread).
            static (Vector3[] vertices, int[] indices) MeshOf(Mesh mesh)
            {
                int id = mesh.GetInstanceID(), dirty = EditorUtility.GetDirtyCount(mesh), count = mesh.vertexCount;
                var bounds = mesh.bounds;
                // The dirty count alone can come back to a kept value after a save: the vertex count and bounds must match too.
                if (MeshReads.TryGetValue(id, out var kept) && kept.dirty == dirty && kept.vertexCount == count && kept.bounds == bounds)
                    return (kept.vertices, kept.indices);
                var read = ProbeMeshReader.ReadFlat(mesh);
                if (kept.vertices != null) keptVertices -= kept.vertices.Length;
                if (keptVertices + read.vertices.Length > MostKeptVertices) ForgetMeshes();
                MeshReads[id] = (dirty, count, bounds, read.vertices, read.indices);
                keptVertices += read.vertices.Length;
                return read;
            }

            /// <summary>How many colliders are walls.</summary>
            internal int Colliders { get; private set; }

            /// <summary>Every open scene's colliders, one after another, a terrain's row by row: due says when the step has had its share.</summary>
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
                        float share = (s + (r + 1f) / roots.Length) / sceneCount;
                        foreach (var collider in roots[r].GetComponentsInChildren<Collider>(false))
                        {
                            if (collider is TerrainCollider terrain && IsWall(terrain) && terrain.terrainData != null)
                            {
                                var rows = AddTerrain(terrain.terrainData, terrain.transform.position, due);
                                while (rows.MoveNext()) yield return share;
                            }
                            else Add(collider);
                            if (due()) yield return share;
                        }
                        if (due()) yield return share;
                    }
                }
            }

            // An inactive object's collider (an inactive root's own comes with GetComponentsInChildren) stops no one.
            bool IsWall(Collider collider) => collider != null && collider.gameObject.activeInHierarchy && blocks(collider);

            /// <summary>One collider, when it is a wall, in one call (main thread).</summary>
            internal void Add(Collider collider)
            {
                if (!IsWall(collider)) return;
                var transform = collider.transform;
                var matrix = transform.localToWorldMatrix;
                switch (collider)
                {
                    case MeshCollider meshCollider when meshCollider.sharedMesh != null:
                        var mesh = MeshOf(meshCollider.sharedMesh);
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
                        ProbeHierarchyWalk.Drain(AddTerrain(terrain.terrainData, transform.position, () => false));
                        return;
                    default:
                        return;
                }
                Colliders++;
            }

            // A terrain's ground as a grid of triangles, its heights read once at no more than TerrainSamples a side, a row at a
            // time: due says when the step has had its share. One destroyed or resized between two steps is left out.
            IEnumerator<float> AddTerrain(TerrainData data, Vector3 position, Func<bool> due)
            {
                int resolution = data.heightmapResolution;
                if (resolution < 2) yield break;
                bool Changed() => data == null || data.heightmapResolution != resolution;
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
                    if (!due()) continue;
                    yield return z / (2f * side);
                    if (Changed()) yield break;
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
                        if (solid != null && VisibilityScene.AnyHole(solid, 0, z1 - z0, x0, x1)) continue;
                        int a = z * side + x, b = a + 1, c = a + side, d = c + 1;
                        indices[at++] = a; indices[at++] = c; indices[at++] = b;
                        indices[at++] = b; indices[at++] = c; indices[at++] = d;
                    }
                    if (!due()) continue;
                    yield return .5f + z / (2f * side);
                    if (Changed()) yield break;
                }
                if (at < indices.Length) Array.Resize(ref indices, at);
                meshes.Add((vertices, indices, Matrix4x4.Translate(position)));
                Colliders++;
            }
        }
    }
}
