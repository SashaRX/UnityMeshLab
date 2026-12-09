// VertexAOOccluders.cs — what occludes a Vertex AO bake beside the meshes baked: where the
// targets reach for occluders (VertexAOOccluderReach), a renderer's mesh, placement, bounds and
// anchor, the model's collision meshes by their "_COL" names, a BoxCollider as a box mesh, and
// the nearest occluders kept within a part's limits. The Vertex Color Baking tab gathers a part's
// occluders through these; which renderers its model offers and the sidecar's hulls stay its own.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Where a batch's targets reach for occluders: each target its own bounds and radius (its bounds radius times
    /// the Occluder Radius, never past the rays' Max Radius, which nothing farther can be hit within).
    /// </summary>
    internal sealed class VertexAOOccluderReach
    {
        readonly List<Bounds> bounds = new List<Bounds>();
        readonly List<Vector3> anchors = new List<Vector3>();
        readonly List<float> radii = new List<float>();
        Bounds all;
        float widest;

        internal int Count => bounds.Count;

        internal void Add(Bounds targetBounds, Vector3 anchor, float radius)
        {
            if (bounds.Count == 0) all = targetBounds;
            else all.Encapsulate(targetBounds);
            bounds.Add(targetBounds);
            anchors.Add(anchor);
            radii.Add(radius);
            widest = Mathf.Max(widest, radius);
        }

        /// <summary>A reach of one box: what reaches within <paramref name="radius"/> of it.</summary>
        internal static VertexAOOccluderReach Around(Bounds targetBounds, float radius)
        {
            var reach = new VertexAOOccluderReach();
            reach.Add(targetBounds, targetBounds.center, radius);
            return reach;
        }

        /// <summary>Whether a candidate with these world bounds and anchor is within some target's radius.</summary>
        internal bool Reaches(Bounds candidate, Vector3 candidateAnchor)
        {
            if (bounds.Count == 0) return false;
            // The anchors lie inside their bounds: past the widest radius from all the targets nothing reaches.
            if (MeshGeometry.BoundsDistance(all, candidate) > widest) return false;
            for (int i = 0; i < bounds.Count; i++)
            {
                if (MeshGeometry.BoundsDistance(bounds[i], candidate) <= radii[i]) return true;
                if ((anchors[i] - candidateAnchor).sqrMagnitude <= radii[i] * radii[i]) return true;
            }
            return false;
        }

        /// <summary>The distance from the nearest target's bounds to the candidate's.</summary>
        internal float Distance(Bounds candidate)
        {
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < bounds.Count; i++)
                nearest = Mathf.Min(nearest, MeshGeometry.BoundsDistance(bounds[i], candidate));
            return nearest;
        }
    }

    internal static class VertexAOOccluders
    {
        /// <summary>
        /// How far a target with these bounds reaches for occluders: its bounds radius times the Occluder Radius (any
        /// distance in Self Only, where only the other baked meshes occlude), and never past Max Radius, the rays' length.
        /// </summary>
        internal static float ReachOf(Bounds targetBounds, VertexAOSettings settings)
        {
            float radius = settings.occluderMode == VertexAOOccluderMode.SelfOnly
                ? float.PositiveInfinity
                : Mathf.Max(targetBounds.extents.magnitude * settings.occluderRadiusMultiplier, 0.01f);
            if (settings.maxRadius > 0f)
                radius = Mathf.Min(radius, settings.maxRadius * 1.01f + 0.01f);
            return radius;
        }

        /// <summary>The indices of all the mesh's submeshes.</summary>
        internal static ulong IndexCount(Mesh mesh)
        {
            ulong indices = 0;
            for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                indices += mesh.GetIndexCount(submesh);
            return indices;
        }

        // ── renderers ──

        /// <summary>The mesh a renderer draws: a skinned renderer's own, else its MeshFilter's.</summary>
        internal static bool TryGetRendererMesh(Renderer renderer, out Mesh mesh)
        {
            mesh = null;
            if (renderer is SkinnedMeshRenderer smr && smr.sharedMesh != null)
            {
                mesh = smr.sharedMesh;
                return true;
            }

            var mf = renderer.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
            {
                mesh = mf.sharedMesh;
                return true;
            }

            return false;
        }

        /// <summary>A renderer as an occluder: its mesh, placement, world bounds and anchor.</summary>
        internal static bool TryGetRendererOccluderData(
            Renderer renderer,
            out Mesh mesh,
            out Matrix4x4 matrix,
            out Bounds bounds,
            out Vector3 anchor)
        {
            mesh = null;
            matrix = Matrix4x4.identity;
            bounds = default;
            anchor = Vector3.zero;
            if (!TryGetRendererMesh(renderer, out mesh) || mesh == null)
                return false;

            matrix = renderer.transform.localToWorldMatrix;
            bounds = RendererWorldBounds(renderer, mesh, matrix);
            anchor = RendererWorldAnchor(renderer, mesh, matrix);
            return true;
        }

        internal static Bounds RendererWorldBounds(Renderer renderer, Mesh mesh, Matrix4x4 matrix)
        {
            if (renderer is SkinnedMeshRenderer || mesh == null)
                return renderer.bounds;
            return MeshGeometry.TransformBounds(mesh.bounds, matrix);
        }

        internal static Vector3 RendererWorldAnchor(Renderer renderer, Mesh mesh, Matrix4x4 matrix)
        {
            if (renderer is SkinnedMeshRenderer || mesh == null)
                return renderer.bounds.center;
            return MeshWorldAnchor(mesh, matrix);
        }

        /// <summary>The centre of the mesh's bounds placed by <paramref name="matrix"/>.</summary>
        internal static Vector3 MeshWorldAnchor(Mesh mesh, Matrix4x4 matrix)
        {
            if (mesh == null)
                return matrix.MultiplyPoint3x4(Vector3.zero);
            return matrix.MultiplyPoint3x4(mesh.bounds.center);
        }

        // ── collision ──

        // Collision detection is by MESH-NAME suffix "_COL", not by GameObject
        // node name. Walks both MeshCollider.sharedMesh and MeshFilter.
        // sharedMesh; dedups per (GO, mesh) so a GO with both MC+MF pointing
        // at the same asset isn't added twice. Strict trailing-"_COL" rule
        // mirrors the renderer-skip key (mesh name minus "_COL").
        internal static void CollisionMeshCandidates(
            Transform root,
            List<(GameObject go, Mesh mesh)> result)
        {
            if (root == null) return;

            foreach (var mc in root.GetComponentsInChildren<MeshCollider>(true))
            {
                if (mc == null || mc.sharedMesh == null) continue;
                if (!MeshNaming.IsCollision(mc.sharedMesh.name)) continue;
                result.Add((mc.gameObject, mc.sharedMesh));
            }

            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf == null || mf.sharedMesh == null) continue;
                if (!MeshNaming.IsCollision(mf.sharedMesh.name)) continue;

                bool dup = false;
                for (int i = 0; i < result.Count; i++)
                {
                    if (result[i].go == mf.gameObject && result[i].mesh == mf.sharedMesh)
                    { dup = true; break; }
                }
                if (!dup) result.Add((mf.gameObject, mf.sharedMesh));
            }
        }

        /// <summary>
        /// The live collision objects under <paramref name="root"/> within <paramref name="reach"/>, each given to
        /// <paramref name="add"/> with its placement: "_COL" meshes, and a "_COL" BoxCollider without one as a box mesh
        /// made for it, kept in <paramref name="temporaries"/> for its owner to destroy. Returns how many were added.
        /// </summary>
        internal static int LiveCollision(
            GameObject root,
            VertexAOOccluderReach reach,
            List<Mesh> temporaries,
            Action<Mesh, Matrix4x4> add)
        {
            int added = 0;
            var candidates = new List<(GameObject go, Mesh mesh)>();
            CollisionMeshCandidates(root.transform, candidates);
            foreach (var box in root.GetComponentsInChildren<BoxCollider>(true))
            {
                if (!box.gameObject.activeInHierarchy || !MeshNaming.IsCollision(box.name)) continue;
                if (candidates.Any(c => c.go == box.gameObject)) continue;
                // A box out of this part's reach gets no proxy: a scene baked in parts would keep one per part.
                var boxMatrix = box.transform.localToWorldMatrix;
                var boxBounds = MeshGeometry.TransformBounds(new Bounds(box.center, box.size), boxMatrix);
                if (!reach.Reaches(boxBounds, boxMatrix.MultiplyPoint3x4(box.center))) continue;
                var data = CollisionElementPreprocessor.Box(new MeshGeometry.OrientedBounds {
                    origin = box.center, axes = new[] { Vector3.right, Vector3.up, Vector3.forward },
                    min = -box.size * .5f, max = box.size * .5f
                });
                var proxy = new Mesh { name = box.name };
                temporaries.Add(proxy);
                proxy.vertices = data.positions; proxy.triangles = data.indices; proxy.RecalculateBounds();
                candidates.Add((box.gameObject, proxy));
            }
            // CollisionMeshCandidates already dedups per (GO, mesh);
            // don't dedup by mesh ID alone — instanced colliders (same
            // _COL asset at different world positions) must each contribute
            // a distinct occluder in the BVH.
            foreach (var c in candidates)
            {
                if (c.go == null || !c.go.activeInHierarchy) continue;

                var matrix = c.go.transform.localToWorldMatrix;
                var bounds = MeshGeometry.TransformBounds(c.mesh.bounds, matrix);
                var anchor = MeshWorldAnchor(c.mesh, matrix);
                if (!reach.Reaches(bounds, anchor))
                    continue;

                add(c.mesh, matrix);
                added++;
            }
            return added;
        }

        // ── limits ──

        /// <summary>
        /// Keeps the occluders nearest to the targets, as many as fit beside them within the limits (meshes, vertices,
        /// indices); a large one that does not fit is passed over, a smaller one farther on still may. The kept ones,
        /// with their collision flags, replace the lists; returns how many were left out.
        /// </summary>
        internal static int KeepNearest(
            List<(Mesh mesh, Matrix4x4 transform)> targets,
            ref List<(Mesh mesh, Matrix4x4 transform)> occluders,
            ref List<bool> isCollider,
            int maxMeshes, long maxVertices, long maxIndices)
        {
            var reach = new VertexAOOccluderReach();
            long vertices = 0;
            ulong indices = 0;
            foreach (var (mesh, matrix) in targets)
            {
                if (mesh == null) continue;
                var bounds = MeshGeometry.TransformBounds(mesh.bounds, matrix);
                reach.Add(bounds, bounds.center, 0f);
                vertices += mesh.vertexCount;
                indices += IndexCount(mesh);
            }

            var all = occluders;
            var order = Enumerable.Range(0, all.Count)
                .OrderBy(i => all[i].mesh == null
                    ? float.PositiveInfinity
                    : reach.Distance(MeshGeometry.TransformBounds(all[i].mesh.bounds, all[i].transform)))
                .ToList();

            var kept = new List<(Mesh mesh, Matrix4x4 transform)>();
            var keptIsCollider = new List<bool>();
            int meshes = targets.Count;
            foreach (int i in order)
            {
                var mesh = all[i].mesh;
                if (mesh == null) continue;
                long nextVertices = vertices + mesh.vertexCount;
                ulong nextIndices = indices + IndexCount(mesh);
                if (meshes + 1 > maxMeshes)
                    break;
                if (nextVertices > maxVertices || nextIndices > (ulong)maxIndices)
                    continue;
                meshes++;
                vertices = nextVertices;
                indices = nextIndices;
                kept.Add(all[i]);
                keptIsCollider.Add(isCollider[i]);
            }

            int dropped = all.Count - kept.Count;
            occluders = kept;
            isCollider = keptIsCollider;
            return dropped;
        }
    }
}
