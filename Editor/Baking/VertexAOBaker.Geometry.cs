// VertexAOBaker.Geometry.cs — what a bake takes from its meshes, read and put together without holding the editor.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public static partial class VertexAOBaker
    {
        /// <summary>
        /// The meshes of a bake as plain arrays, for the CPU bake and the GPU's alike: <see cref="Reading"/> copies each
        /// mesh's arrays on the main thread, a mesh a step; <see cref="Assemble"/> brings them into world space and into
        /// one list for the tree, on a worker. Nothing after the reading asks a Unity object.
        /// </summary>
        internal sealed class BakeGeometry
        {
            internal sealed class Target
            {
                public Mesh mesh;
                public Matrix4x4 xform;
                public Vector3[] verts, norms, worldPos, worldNorm;
                public int[] tris;
            }

            readonly List<Target> targets = new List<Target>();
            readonly List<(Vector3[] verts, int[] tris, Matrix4x4 xform)> occluders =
                new List<(Vector3[] verts, int[] tris, Matrix4x4 xform)>();

            internal IReadOnlyList<Target> Targets => targets;
            /// <summary>The world bounds of the targets, each as it was when it was read.</summary>
            internal Bounds Bounds { get; private set; }
            /// <summary>The vertices of the targets.</summary>
            internal int VertexCount { get; private set; }
            /// <summary>Targets, then occluders, in world space: what the rays meet. Null before <see cref="Assemble"/>.</summary>
            internal Vector3[] AllVerts { get; private set; }
            internal int[] AllTris { get; private set; }

            bool released;

            internal bool Empty => AllVerts == null || AllTris == null || AllVerts.Length == 0 || AllTris.Length == 0;

            /// <summary>
            /// The meshes read, one a step. Main thread. A mesh destroyed before its step is left out. The readable copy of a
            /// mesh that may not be read is gone with its step.
            /// </summary>
            internal IEnumerator<float> Reading(
                List<(Mesh mesh, Matrix4x4 transform)> bake,
                List<(Mesh mesh, Matrix4x4 transform)> around)
            {
                int count = (bake?.Count ?? 0) + (around?.Count ?? 0), read = 0;
                if (bake != null)
                {
                    foreach (var (mesh, xform) in bake)
                    {
                        if (mesh != null) ReadTarget(mesh, xform);
                        yield return (float)++read / count;
                    }
                }
                if (around == null) yield break;
                foreach (var (mesh, xform) in around)
                {
                    if (mesh != null) ReadOccluder(mesh, xform);
                    yield return (float)++read / count;
                }
            }

            void ReadTarget(Mesh mesh, Matrix4x4 xform)
            {
                var readable = MeshAccess.Readable(mesh, out bool isCopy);
                try
                {
                    var around = MeshGeometry.TransformBounds(mesh.bounds, xform);
                    if (targets.Count > 0)
                    {
                        var before = Bounds;
                        before.Encapsulate(around);
                        around = before;
                    }
                    Bounds = around;
                    var target = new Target { mesh = mesh, xform = xform, verts = readable.vertices, tris = readable.triangles, norms = readable.normals };
                    if (target.norms == null || target.norms.Length != target.verts.Length) target.norms = NormalsOf(readable);
                    targets.Add(target);
                    VertexCount += target.verts.Length;
                }
                finally
                {
                    if (isCopy) UnityEngine.Object.DestroyImmediate(readable);
                }
            }

            void ReadOccluder(Mesh mesh, Matrix4x4 xform)
            {
                var readable = MeshAccess.Readable(mesh, out bool isCopy);
                try { occluders.Add((readable.vertices, readable.triangles, xform)); }
                finally
                {
                    if (isCopy) UnityEngine.Object.DestroyImmediate(readable);
                }
            }

            // Unity's own normals, worked out on a copy: the mesh itself stays without them.
            static Vector3[] NormalsOf(Mesh mesh)
            {
                var copy = UnityEngine.Object.Instantiate(mesh);
                try
                {
                    copy.hideFlags = HideFlags.HideAndDontSave;
                    copy.RecalculateNormals();
                    return copy.normals;
                }
                finally { UnityEngine.Object.DestroyImmediate(copy); }
            }

            /// <summary>
            /// World space and the one list for the tree. No Unity object: safe on a worker. A second call does nothing. False
            /// when <paramref name="stop"/>, asked before each mesh, stopped it.
            /// </summary>
            internal bool Assemble(Func<bool> stop)
            {
                if (AllVerts != null || released) return true;
                int vertices = 0, indices = 0;
                foreach (var target in targets) { vertices += target.verts.Length; indices += target.tris.Length; }
                foreach (var occluder in occluders) { vertices += occluder.verts.Length; indices += occluder.tris.Length; }
                var allVerts = new Vector3[vertices];
                var allTris = new int[indices];
                int vertex = 0, index = 0;
                foreach (var target in targets)
                {
                    if (stop()) return false;
                    target.worldPos = new Vector3[target.verts.Length];
                    target.worldNorm = new Vector3[target.verts.Length];
                    for (int v = 0; v < target.verts.Length; v++)
                    {
                        target.worldPos[v] = target.xform.MultiplyPoint3x4(target.verts[v]);
                        target.worldNorm[v] = target.xform.MultiplyVector(target.norms[v]).normalized;
                    }
                    Array.Copy(target.worldPos, 0, allVerts, vertex, target.worldPos.Length);
                    AddTriangles(target.tris, vertex, allTris, ref index);
                    vertex += target.verts.Length;
                }
                foreach (var (verts, tris, xform) in occluders)
                {
                    if (stop()) return false;
                    for (int v = 0; v < verts.Length; v++) allVerts[vertex + v] = xform.MultiplyPoint3x4(verts[v]);
                    AddTriangles(tris, vertex, allTris, ref index);
                    vertex += verts.Length;
                }
                occluders.Clear();
                AllTris = allTris;
                AllVerts = allVerts;
                return true;
            }

            static void AddTriangles(int[] tris, int firstVertex, int[] into, ref int index)
            {
                foreach (int corner in tris) into[index++] = corner + firstVertex;
            }

            /// <summary>
            /// The face-area correction of every target with a baked answer in <paramref name="raw"/>, into
            /// <paramref name="corrected"/>, through <paramref name="rays"/> over the whole geometry. Safe on a worker. False
            /// when <paramref name="stop"/> stopped it.
            /// </summary>
            internal bool Correct(Dictionary<Target, float[]> raw, Dictionary<Target, float[]> corrected, TriangleRays rays,
                Vector3[] directions, VertexAOSettings settings, Func<bool> stop, Action<int, int> report = null)
            {
                float extent = Mathf.Max(Bounds.extents.magnitude, 0.0001f);
                float normalOffset = 0.001f * extent;
                float maxDist = settings.maxRadius > 0 ? settings.maxRadius : float.MaxValue;
                float groundY = settings.GroundY(Bounds);
                for (int i = 0; i < targets.Count; i++)
                {
                    var target = targets[i];
                    if (!raw.TryGetValue(target, out var ao)) continue;
                    corrected[target] = FaceAreaCorrection(ao, target.verts, target.tris, target.xform, rays,
                        directions, maxDist, normalOffset, settings, groundY, stop);
                    report?.Invoke(i + 1, targets.Count);
                    if (stop()) return false;
                }
                return true;
            }

            /// <summary>Answers by mesh; a mesh given twice keeps its last. Main thread.</summary>
            internal Dictionary<Mesh, float[]> ByMesh(Dictionary<Target, float[]> values)
            {
                var result = new Dictionary<Mesh, float[]>();
                foreach (var target in targets)
                    if (values.TryGetValue(target, out var value)) result[target.mesh] = value;
                return result;
            }

            /// <summary>Drops the arrays, once nothing works on them: which target is which mesh stays.</summary>
            internal void Release()
            {
                released = true;
                AllVerts = null;
                AllTris = null;
                occluders.Clear();
                foreach (var target in targets)
                {
                    target.verts = target.norms = target.worldPos = target.worldNorm = null;
                    target.tris = null;
                }
            }
        }
    }
}
