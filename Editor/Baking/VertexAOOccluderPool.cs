// VertexAOOccluderPool.cs: what one root of a scene offers to darken a Vertex AO bake, read once for all the parts of the
// bake: the renderers shown under it and its "_COL" objects, each with its place in the world as it stood then. A part
// takes from it what is within its own reach.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed class VertexAOOccluderPool
    {
        // Objects read a step: a level's root holds tens of thousands.
        const int ObjectsAStep = 32;
        const int NamesAStep = 1024;

        // A mesh in its place; id is its renderer's, or its object's for a collision mesh.
        readonly struct Occluder
        {
            internal readonly int id;
            internal readonly Mesh mesh;
            internal readonly Matrix4x4 matrix;
            internal readonly Bounds bounds;
            internal readonly Vector3 anchor;

            internal Occluder(int id, Mesh mesh, Matrix4x4 matrix, Bounds bounds, Vector3 anchor)
            {
                this.id = id;
                this.mesh = mesh;
                this.matrix = matrix;
                this.bounds = bounds;
                this.anchor = anchor;
            }
        }

        // A "_COL" BoxCollider, which each part it reaches gets a mesh of its own for.
        readonly struct Box
        {
            internal readonly int id;
            internal readonly string name;
            internal readonly Vector3 center, size;
            internal readonly Matrix4x4 matrix;

            internal Box(BoxCollider collider)
            {
                id = collider.gameObject.SessionId();
                name = collider.name;
                center = collider.center;
                size = collider.size;
                matrix = collider.transform.localToWorldMatrix;
            }
        }

        readonly GameObject root;
        readonly bool collision;
        readonly Func<MeshFilter, Mesh> meshOf;
        readonly List<Renderer> shown = new List<Renderer>();
        readonly List<Occluder> renderers = new List<Occluder>();
        readonly List<Occluder> colliderMeshes = new List<Occluder>(), filterMeshes = new List<Occluder>();
        readonly List<Box> boxes = new List<Box>();
        // The objects with a "_COL" mesh, on or off, and the names of the meshes such a mesh stands in for.
        readonly HashSet<int> collisionObjects = new HashSet<int>();
        readonly HashSet<string> covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <param name="root">What it is read from, the objects turned off under it too.</param>
        /// <param name="collision">The "_COL" objects darken too, each in place of the renderer its mesh is named after.</param>
        /// <param name="meshOf">The mesh a filter shows, or the model's own where a preview's stands in it.</param>
        internal VertexAOOccluderPool(GameObject root, bool collision, Func<MeshFilter, Mesh> meshOf)
        {
            this.root = root;
            this.collision = collision;
            this.meshOf = meshOf;
        }

        /// <summary>The renderers that are on, in the hierarchy's order.</summary>
        internal IReadOnlyList<Renderer> Shown => shown;

        /// <summary>Reads the root, a few objects a step, in the hierarchy's order. Main thread.</summary>
        internal IEnumerator<bool> Reading()
        {
            var stack = new Stack<Transform>();
            if (root != null) stack.Push(root.transform);
            int read = 0;
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (++read % ObjectsAStep == 0) yield return true;
                // Deleted since. An object turned off has everything under it off, and is of use for its "_COL" names alone.
                if (node == null) continue;
                bool on = node.gameObject.activeInHierarchy;
                if (!on && !collision) continue;
                for (int child = node.childCount - 1; child >= 0; child--) stack.Push(node.GetChild(child));
                if (on) ReadRenderers(node);
                if (collision) ReadCollision(node, on);
            }
            if (covered.Count == 0) yield break;
            int kept = 0;
            for (int i = 0; i < renderers.Count; i++)
            {
                if ((i + 1) % NamesAStep == 0) yield return true;
                var occluder = renderers[i];
                if (occluder.mesh != null && !covered.Contains(occluder.mesh.name)) renderers[kept++] = occluder;
            }
            renderers.RemoveRange(kept, renderers.Count - kept);
        }

        void ReadRenderers(Transform node)
        {
            foreach (var renderer in node.GetComponents<Renderer>())
            {
                if (!renderer.enabled) continue;
                shown.Add(renderer);
                var mesh = MeshOf(renderer);
                if (mesh == null || MeshNaming.IsCollision(renderer.name)) continue;
                var matrix = node.localToWorldMatrix;
                renderers.Add(new Occluder(renderer.SessionId(), mesh, matrix,
                    VertexAOOccluders.RendererWorldBounds(renderer, mesh, matrix), VertexAOOccluders.RendererWorldAnchor(renderer, mesh, matrix)));
            }
        }

        Mesh MeshOf(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skinned && skinned.sharedMesh != null) return skinned.sharedMesh;
            return renderer.TryGetComponent<MeshFilter>(out var filter) ? meshOf(filter) : null;
        }

        // By the name of the mesh, not of the object: a MeshCollider's, and a MeshFilter's unless a collider beside it has it.
        void ReadCollision(Transform node, bool on)
        {
            var taken = new HashSet<Mesh>();
            foreach (var collider in node.GetComponents<MeshCollider>())
                if (TakeCollision(node, collider.sharedMesh, on, colliderMeshes)) taken.Add(collider.sharedMesh);
            if (node.TryGetComponent<MeshFilter>(out var filter) && meshOf(filter) is Mesh shownMesh && !taken.Contains(shownMesh))
                TakeCollision(node, shownMesh, on, filterMeshes);
            if (!on || !MeshNaming.IsCollision(node.name)) return;
            foreach (var box in node.GetComponents<BoxCollider>()) boxes.Add(new Box(box));
        }

        bool TakeCollision(Transform node, Mesh mesh, bool on, List<Occluder> into)
        {
            if (mesh == null || !MeshNaming.IsCollision(mesh.name)) return false;
            collisionObjects.Add(node.gameObject.SessionId());
            string of = MeshNaming.StripCollision(mesh.name);
            if (!string.IsNullOrEmpty(of)) covered.Add(of);
            var matrix = node.localToWorldMatrix;
            if (on)
                into.Add(new Occluder(node.gameObject.SessionId(), mesh, matrix,
                    MeshGeometry.TransformBounds(mesh.bounds, matrix), VertexAOOccluders.MeshWorldAnchor(mesh, matrix)));
            return true;
        }

        // ── What a part takes ──

        /// <summary>The renderers within <paramref name="reach"/> but those in <paramref name="left"/>, by instance ID.</summary>
        internal void TakeRenderers(VertexAOOccluderReach reach, HashSet<int> left, Action<Mesh, Matrix4x4> take)
        {
            foreach (var occluder in renderers)
                if (reach.Reaches(occluder.bounds, occluder.anchor) && !left.Contains(occluder.id) && occluder.mesh != null)
                    take(occluder.mesh, occluder.matrix);
        }

        /// <summary>
        /// The collision objects within <paramref name="reach"/>: the "_COL" meshes, each object with one mesh in its own
        /// place, and a "_COL" BoxCollider without one as a box mesh made for this call, kept in <paramref name="temporaries"/>
        /// for its owner to destroy. Returns how many were taken.
        /// </summary>
        internal int TakeCollision(VertexAOOccluderReach reach, List<Mesh> temporaries, Action<Mesh, Matrix4x4> take)
        {
            int taken = 0;
            foreach (var meshes in new[] { colliderMeshes, filterMeshes })
                foreach (var occluder in meshes)
                {
                    if (!reach.Reaches(occluder.bounds, occluder.anchor) || occluder.mesh == null) continue;
                    take(occluder.mesh, occluder.matrix);
                    taken++;
                }
            // One box an object, the first within reach.
            var boxed = new HashSet<int>();
            foreach (var box in boxes)
            {
                if (collisionObjects.Contains(box.id) || boxed.Contains(box.id)) continue;
                var bounds = MeshGeometry.TransformBounds(new Bounds(box.center, box.size), box.matrix);
                if (!reach.Reaches(bounds, box.matrix.MultiplyPoint3x4(box.center))) continue;
                boxed.Add(box.id);
                var mesh = MeshOf(box);
                temporaries.Add(mesh);
                take(mesh, box.matrix);
                taken++;
            }
            return taken;
        }

        static Mesh MeshOf(in Box box)
        {
            var data = CollisionElementPreprocessor.Box(new MeshGeometry.OrientedBounds
            {
                origin = box.center, axes = new[] { Vector3.right, Vector3.up, Vector3.forward },
                min = -box.size * .5f, max = box.size * .5f
            });
            var mesh = new Mesh { name = box.name, vertices = data.positions, triangles = data.indices };
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
