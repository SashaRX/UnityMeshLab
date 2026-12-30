// RemeshShadowCaster.cs — a renderer of the scene as the shadow rays need it: its triangles, where it stands and its layer.
// Read on the main thread, one renderer at a time, so that a level's casters are read in the steps of whoever asks; put
// together by whoever casts the first ray, on a worker.
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    internal sealed class RemeshShadowCaster
    {
        // The mesh's own, before the placement: the renderers that show one mesh share them.
        readonly Vector3[] vertices;
        readonly int[] triangles;
        readonly Matrix4x4 toSpace;
        readonly bool mirrored;
        readonly int layer;

        internal RemeshShadowCaster(Vector3[] vertices, int[] triangles, Matrix4x4 toSpace, int layer)
        {
            this.vertices = vertices;
            this.triangles = triangles;
            this.toSpace = toSpace;
            this.layer = layer;
            mirrored = toSpace.determinant < 0;
        }

        internal int Triangles => triangles.Length / 3;

        /// <summary>Reads a renderer (main thread); null where it shows no surface, or a mesh that cannot be read.</summary>
        /// <param name="shown">The meshes read so far, by whoever reads many renderers: a mesh shown again is not read again.</param>
        internal static RemeshShadowCaster Read(Renderer renderer, Matrix4x4 worldToSpace, Dictionary<Mesh, RemeshShadowCaster> shown)
        {
            var skin = renderer as SkinnedMeshRenderer;
            Mesh shared = null;
            if (skin) shared = skin.sharedMesh;
            else if (renderer.TryGetComponent<MeshFilter>(out var filter)) shared = filter.sharedMesh;
            if (!shared) return null;
            var toSpace = worldToSpace * renderer.localToWorldMatrix;
            int layer = renderer.gameObject.layer;
            // A skinned mesh is another shape under each renderer: the pose its bones hold.
            if (skin) return ReadMesh(renderer, shared, toSpace, layer);
            if (!shown.TryGetValue(shared, out var read)) shown[shared] = read = ReadMesh(renderer, shared, toSpace, layer);
            return read == null ? null : new RemeshShadowCaster(read.vertices, read.triangles, toSpace, layer);
        }

        static RemeshShadowCaster ReadMesh(Renderer renderer, Mesh shared, Matrix4x4 toSpace, int layer)
        {
            Mesh temporary = null;
            try
            {
                Mesh mesh;
                if (renderer is SkinnedMeshRenderer skin)
                {
                    mesh = temporary = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                    SkinnedMeshPose.Bake(skin, mesh);
                }
                else
                {
                    mesh = MeshAccess.Readable(shared, out bool isCopy);
                    if (isCopy) temporary = mesh;
                }
                var triangles = SurfaceOf(mesh);
                return triangles.Length == 0 ? null : new RemeshShadowCaster(mesh.vertices, triangles, toSpace, layer);
            }
            catch (InvalidOperationException e)
            {
                // One mesh costs its own shadow, not the light of the whole scene.
                UvtLog.Warn("[Lighting] '" + renderer.name + "' casts no shadow here, its mesh cannot be read: " + e.Message);
                return null;
            }
            finally { if (temporary) Object.DestroyImmediate(temporary); }
        }

        // The triangles of the triangle and quad submeshes; lines and points cast no shadow.
        static int[] SurfaceOf(Mesh mesh)
        {
            var surface = new List<int[]>();
            int count = 0;
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                if (!MeshFaces.Is(mesh.GetTopology(sub))) continue;
                var part = MeshFaces.Triangles(mesh, sub);
                surface.Add(part);
                count += part.Length;
            }
            if (surface.Count == 1) return surface[0];
            var all = new int[count];
            int at = 0;
            foreach (var part in surface)
            {
                part.CopyTo(all, at);
                at += part.Length;
            }
            return all;
        }

        /// <summary>The casters as one geometry in the space they were read into, each face with its caster's layer. Any thread.</summary>
        internal static RemeshSource Join(IReadOnlyList<RemeshShadowCaster> casters)
        {
            int vertexCount = 0, indexCount = 0;
            foreach (var caster in casters)
            {
                vertexCount += caster.vertices.Length;
                indexCount += caster.triangles.Length;
            }
            var joined = new RemeshSource
            {
                positions = new Vector3[vertexCount], indices = new int[indexCount],
                vertexRenderer = new int[vertexCount], rendererLayer = new int[casters.Count]
            };
            int vertex = 0, index = 0;
            for (int c = 0; c < casters.Count; c++)
            {
                var caster = casters[c];
                joined.rendererLayer[c] = caster.layer;
                int first = vertex;
                foreach (var p in caster.vertices)
                {
                    joined.vertexRenderer[vertex] = c;
                    joined.positions[vertex++] = caster.toSpace.MultiplyPoint3x4(p);
                }
                // A mirrored placement turns a triangle over: its corners the other way round keep its front in front.
                int second = caster.mirrored ? 2 : 1;
                for (int t = 0; t + 2 < caster.triangles.Length; t += 3)
                {
                    joined.indices[index++] = first + caster.triangles[t];
                    joined.indices[index++] = first + caster.triangles[t + second];
                    joined.indices[index++] = first + caster.triangles[t + 3 - second];
                }
            }
            return joined;
        }
    }
}
