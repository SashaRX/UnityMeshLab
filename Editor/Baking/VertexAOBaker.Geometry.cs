// VertexAOBaker.Geometry.cs — what a bake takes from its meshes, read and put together without holding the editor.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.MeshLab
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
                /// <summary>The mesh's bounds in world space, as it was when it was read.</summary>
                public Bounds box;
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

            // Far from the origin a position is a coarse float: there the rays start at least 2e-6 of the largest coordinate
            // off their surface, a thousandth of this.
            const float ExtentOfCoordinate = 0.002f;

            /// <summary>
            /// The size the rays of a target go by, half the diagonal of its own box: they start 0.001 of it off the surface and
            /// go on past a hit nearer than 0.003 of it. Not of all the targets together: a mug baked with its room keeps the
            /// shadow where it stands. Never more than that of them all.
            /// </summary>
            internal float RayExtent(Target target, VertexAOSettings settings)
            {
                Vector3 min = target.box.min, max = target.box.max;
                float coordinate = Mathf.Max(Mathf.Abs(min.x), Mathf.Abs(min.y), Mathf.Abs(min.z), Mathf.Abs(max.x), Mathf.Abs(max.y), Mathf.Abs(max.z));
                float own = Mathf.Max(target.box.extents.magnitude, ExtentOfCoordinate * coordinate);
                return Mathf.Max(Mathf.Min(own, settings.BoxOf(Bounds).extents.magnitude), 0.0001f);
            }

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
                    var box = MeshGeometry.TransformBounds(mesh.bounds, xform);
                    var all = box;
                    if (targets.Count > 0)
                    {
                        all = Bounds;
                        all.Encapsulate(box);
                    }
                    Bounds = all;
                    var target = new Target { mesh = mesh, xform = xform, verts = readable.vertices, tris = readable.triangles, norms = readable.normals, box = box };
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
                    // Normals go by the inverse transpose: the matrix itself tilts them on an object scaled unevenly.
                    var normals = Mathf.Abs(target.xform.determinant) > 1e-12f ? target.xform.inverse.transpose : target.xform;
                    for (int v = 0; v < target.verts.Length; v++)
                    {
                        target.worldPos[v] = target.xform.MultiplyPoint3x4(target.verts[v]);
                        target.worldNorm[v] = MeshGeometry.UnitDirection(normals.MultiplyVector(target.norms[v]));
                    }
                    Array.Copy(target.worldPos, 0, allVerts, vertex, target.worldPos.Length);
                    AddTriangles(target.tris, vertex, target.xform.determinant < 0f, allTris, ref index);
                    vertex += target.verts.Length;
                }
                foreach (var (verts, tris, xform) in occluders)
                {
                    if (stop()) return false;
                    for (int v = 0; v < verts.Length; v++) allVerts[vertex + v] = xform.MultiplyPoint3x4(verts[v]);
                    AddTriangles(tris, vertex, xform.determinant < 0f, allTris, ref index);
                    vertex += verts.Length;
                }
                occluders.Clear();
                AllTris = allTris;
                AllVerts = allVerts;
                return true;
            }

            // A mirroring matrix turns every triangle over: its corners go the other way round, so that it still faces out.
            static void AddTriangles(int[] tris, int firstVertex, bool mirrored, int[] into, ref int index)
            {
                int second = mirrored ? 2 : 1;
                for (int t = 0; t < tris.Length; t += 3)
                {
                    into[index++] = tris[t] + firstVertex;
                    into[index++] = tris[t + second] + firstVertex;
                    into[index++] = tris[t + 3 - second] + firstVertex;
                }
            }

            /// <summary>Whether <see cref="Correct"/> casts a ray for any target: without one it needs no tree.</summary>
            internal bool AnyFaceToCorrect(Dictionary<Target, float[]> raw, VertexAOSettings settings)
            {
                if (settings.bakeType == AOBakeType.Thickness) return false;
                foreach (var target in targets)
                    if (raw.TryGetValue(target, out var ao) && VertexAOBaker.HasFaceToCorrect(ao, target.verts, target.tris, target.xform)) return true;
                return false;
            }

            /// <summary>
            /// The face-area correction of every target with a baked answer in <paramref name="raw"/>, into
            /// <paramref name="corrected"/>, through <paramref name="rays"/> over the whole geometry; without rays, for answers
            /// with no <see cref="AnyFaceToCorrect"/>, each target gets a copy of its own. Safe on a worker. False when
            /// <paramref name="stop"/> stopped it.
            /// </summary>
            internal bool Correct(Dictionary<Target, float[]> raw, Dictionary<Target, float[]> corrected, TriangleRays rays,
                Vector3[] directions, VertexAOSettings settings, Func<bool> stop, Action<int, int> report = null)
            {
                float maxDist = settings.maxRadius > 0 ? settings.maxRadius : float.MaxValue;
                float groundY = settings.GroundY(Bounds);
                for (int i = 0; i < targets.Count; i++)
                {
                    var target = targets[i];
                    if (!raw.TryGetValue(target, out var ao)) continue;
                    float normalOffset = 0.001f * RayExtent(target, settings);
                    corrected[target] = rays == null ? (float[])ao.Clone() : FaceAreaCorrection(ao, target.verts, target.tris, target.xform, rays,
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
