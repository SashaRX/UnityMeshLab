using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    public static partial class VertexAOBaker
    {
        // ── CPU Fallback ──

        // The bake in the caller's call, for code and tests: the tab bakes through CpuBake in a job. It owns no
        // progress: under an operation that does, it reports to it and stops at its Cancel.
        static Dictionary<Mesh, float[]> BakeMultiMeshCPU(
            List<(Mesh mesh, Matrix4x4 transform)> targets,
            List<(Mesh mesh, Matrix4x4 transform)> occluders,
            VertexAOSettings settings)
        {
            UvtLog.Info("[Vertex AO] Using CPU mode (BVH ray tracing).");
            bool reports = UvProgress.IsActive;
            var bake = CpuBake.Read(targets, occluders, settings);
            try
            {
                bake.Bake(() => reports && UvProgress.CancelRequested,
                    (done, total) => { if (reports) UvProgress.Report((float)done / Mathf.Max(1, total), $"Mesh {done}/{total} vertices"); });
                return bake.Raw();
            }
            finally
            {
                // The tree (a native scene with Embree) goes now, cancelled, failed or done: only the answers stay.
                bake.Release();
            }
        }

        /// <summary>
        /// A CPU bake in the three parts a job runs: <see cref="Read"/> on the main thread (the meshes into arrays, in world
        /// space), <see cref="Bake"/> and <see cref="Correct"/> on a worker (rays through one BVH of the targets and the
        /// occluders, then the face-area correction over the same BVH), <see cref="Raw"/> / <see cref="Face"/> on the main
        /// thread (the answers by mesh). The answers are those of BakeMultiMesh and ApplyFaceAreaCorrection.
        /// </summary>
        internal sealed class CpuBake
        {
            sealed class Target
            {
                public Mesh mesh;
                public Matrix4x4 xform;
                public Vector3[] verts, worldPos, worldNorm;
                public int[] tris;
                public float[] raw, face;
            }

            readonly List<Target> targets = new List<Target>();
            readonly VertexAOSettings settings;
            Vector3[] allVerts;
            int[] allTris;
            Bounds bounds;
            TriangleRays bvh;
            Vector3[] directions;

            CpuBake(VertexAOSettings settings) { this.settings = settings; }

            /// <summary>The vertices of the targets: what Bake works through.</summary>
            internal int VertexCount { get; private set; }

            /// <summary>Reads the meshes. Main thread; the readable copies it makes are gone when it returns.</summary>
            internal static CpuBake Read(
                List<(Mesh mesh, Matrix4x4 transform)> targets,
                List<(Mesh mesh, Matrix4x4 transform)> occluders,
                VertexAOSettings settings)
            {
                var bake = new CpuBake(settings);
                var copies = new List<Mesh>();
                try
                {
                    var verts = new List<Vector3>();
                    var tris = new List<int>();
                    AppendGeometryBuffers(targets, verts, tris, copies);
                    AppendGeometryBuffers(occluders, verts, tris, copies);
                    bake.allVerts = verts.ToArray();
                    bake.allTris = tris.ToArray();
                    if (targets == null) return bake;
                    bake.bounds = ComputeCombinedBounds(targets);

                    foreach (var (mesh, xform) in targets)
                    {
                        var readable = EnsureReadable(mesh);
                        try
                        {
                            var local = readable.vertices;
                            var norms = readable.normals;
                            if (norms == null || norms.Length != local.Length)
                            {
                                readable.RecalculateNormals();
                                norms = readable.normals;
                            }
                            var target = new Target
                            {
                                mesh = mesh, xform = xform, verts = local, tris = readable.triangles,
                                worldPos = new Vector3[local.Length], worldNorm = new Vector3[local.Length],
                            };
                            for (int v = 0; v < local.Length; v++)
                            {
                                target.worldPos[v] = xform.MultiplyPoint3x4(local[v]);
                                target.worldNorm[v] = xform.MultiplyVector(norms[v]).normalized;
                            }
                            bake.targets.Add(target);
                            bake.VertexCount += local.Length;
                        }
                        finally
                        {
                            if (readable != mesh) UnityEngine.Object.DestroyImmediate(readable);
                        }
                    }
                }
                finally
                {
                    foreach (var copy in copies)
                        if (copy != null) UnityEngine.Object.DestroyImmediate(copy);
                }
                return bake;
            }

            bool Empty => allVerts == null || allTris == null || allVerts.Length == 0 || allTris.Length == 0;

            /// <summary>
            /// The AO of every target vertex. No Unity object: safe on a worker. <paramref name="report"/> is told the
            /// vertices done of all after each mesh. False when <paramref name="stop"/> stopped it: the targets after the
            /// one it stopped in have no answer.
            /// </summary>
            internal bool Bake(Func<bool> stop, Action<int, int> report = null)
            {
                if (Empty) return true;
                // Embree (meshlab-rays) when the plugin loads, else TriangleBvh. A bake run again builds a new tree and
                // frees the one before at once.
                bvh?.Dispose();
                bvh = null;
                bvh = TriangleRays.Build(allVerts, allTris);
                directions = MeshGeometry.SphereDirections(settings.sampleCount);
                // Face normals for backface culling
                Vector3[] faceNormals = settings.backfaceCulling ? MeshGeometry.FaceNormals(allVerts, allTris) : null;

                float extent = Mathf.Max(bounds.extents.magnitude, 0.0001f);
                float normalOffset = 0.001f * extent;
                float minHitDist   = 0.003f * extent; // skip self-intersection on sharp edges
                float groundY = settings.GroundY(bounds);
                float maxDist = settings.maxRadius > 0 ? settings.maxRadius : float.MaxValue;
                bool isThickness = settings.bakeType == AOBakeType.Thickness;

                int processed = 0;
                foreach (var target in targets)
                {
                    var worldPos = target.worldPos;
                    var worldNorm = target.worldNorm;
                    var ao = new float[worldPos.Length];
                    target.raw = ao;
                    bool cancelled = false;

                    // Parallel bake — BVH is read-only, each vertex is independent
                    Parallel.For(0, worldPos.Length, (v, loopState) =>
                    {
                        if (cancelled || ((v & 255) == 0 && stop())) { cancelled = true; loopState.Stop(); return; }

                        // Thickness: flip hemisphere — rays go into the mesh
                        Vector3 hemisphereNorm = isThickness ? -worldNorm[v] : worldNorm[v];
                        // Thickness: offset inward; AO: offset outward
                        Vector3 origin = worldPos[v] + hemisphereNorm * normalOffset;

                        // Per-vertex jitter: rotate all directions by a small random angle
                        // to break banding artifacts with low sample counts
                        float jitterAngle = (v * 2654435761u % 360) * Mathf.Deg2Rad;
                        float jCos = Mathf.Cos(jitterAngle), jSin = Mathf.Sin(jitterAngle);

                        bool cosW = settings.cosineWeighted;
                        bool binaryHit = settings.binaryHit;
                        float occludedWeight = 0f, totalWeight = 0f;
                        for (int d = 0; d < directions.Length; d++)
                        {
                            // Apply Y-axis rotation jitter
                            var dir = directions[d];
                            float rx = dir.x * jCos - dir.z * jSin;
                            float rz = dir.x * jSin + dir.z * jCos;
                            var jitteredDir = new Vector3(rx, dir.y, rz);

                            float ndot = Vector3.Dot(jitteredDir, hemisphereNorm);
                            if (ndot <= 0) continue;

                            // Cosine-weighted: rays near normal contribute more;
                            // uniform: all hemisphere directions contribute equally.
                            float weight = cosW ? ndot : 1f;
                            totalWeight += weight;

                            // Hits nearer than minHitDist are the faces beside the vertex (an edge, a corner): the ray
                            // goes on past them, so a sharp edge's own faces neither stop it nor hide what stands behind.
                            // Without it Embree and the tree split the tie where the ray starts on a neighbour's plane.
                            var hit = bvh.Raycast(origin, jitteredDir, maxDist, minHitDist, null);
                            if (hit.triangleIndex >= 0 && hit.t > minHitDist)
                            {
                                // Backface culling: skip if ray hit the back side of a triangle
                                // (skip for thickness — we want all inward hits)
                                if (!isThickness && faceNormals != null &&
                                    Vector3.Dot(jitteredDir, faceNormals[hit.triangleIndex]) > 0)
                                {
                                    // Hit backface — treat as no geometry (fall through to ground check)
                                }
                                else
                                {
                                    // Binary: any hit fully occludes (Fewes-style, harder corners).
                                    // Falloff: closer hits occlude more (default, softer).
                                    float falloff = binaryHit ? 1f : (1f - hit.t / maxDist);
                                    occludedWeight += weight * falloff;
                                    continue;
                                }
                            }

                            // Ground plane only for AO, not thickness
                            if (!isThickness && settings.groundPlane && jitteredDir.y < -0.001f)
                            {
                                float t = (groundY - origin.y) / jitteredDir.y;
                                if (t > 0 && t < maxDist)
                                {
                                    float falloff = binaryHit ? 1f : (1f - t / maxDist);
                                    occludedWeight += weight * falloff;
                                }
                            }
                        }

                        float aoVal = totalWeight > 0 ? 1f - occludedWeight / totalWeight : 1f;
                        // Thickness: invert so closer hits = brighter (1=thin, 0=thick)
                        if (isThickness) aoVal = 1f - aoVal;
                        ao[v] = Mathf.Pow(Mathf.Clamp01(aoVal), settings.intensity);
                    });

                    processed += worldPos.Length;
                    report?.Invoke(processed, VertexCount);
                    if (cancelled || stop()) return false;
                }
                return true;
            }

            /// <summary>
            /// The face-area correction of every baked target, over the BVH Bake built. Safe on a worker. False when
            /// <paramref name="stop"/> stopped it.
            /// </summary>
            internal bool Correct(Func<bool> stop, Action<int, int> report = null)
            {
                if (Empty || bvh == null) return true;
                float extent = Mathf.Max(bounds.extents.magnitude, 0.0001f);
                float normalOffset = 0.001f * extent;
                float maxDist = settings.maxRadius > 0 ? settings.maxRadius : float.MaxValue;
                float groundY = settings.GroundY(bounds);
                for (int i = 0; i < targets.Count; i++)
                {
                    var target = targets[i];
                    if (target.raw == null) continue;
                    target.face = FaceAreaCorrection(target.raw, target.verts, target.tris, target.xform, bvh,
                        directions, maxDist, normalOffset, settings, groundY, stop);
                    report?.Invoke(i + 1, targets.Count);
                    if (stop()) return false;
                }
                return true;
            }

            /// <summary>
            /// Drops the geometry and the tree once Bake and Correct are done, or after either stopped or threw: only the
            /// results stay. Any thread, once no Bake or Correct of this bake is running; a second call does nothing.
            /// </summary>
            internal void Release()
            {
                allVerts = null;
                allTris = null;
                bvh?.Dispose();
                bvh = null;
                directions = null;
                foreach (var target in targets)
                {
                    target.verts = target.worldPos = target.worldNorm = null;
                    target.tris = null;
                }
            }

            /// <summary>The baked AO by mesh (a mesh given twice keeps its last). Main thread.</summary>
            internal Dictionary<Mesh, float[]> Raw() => ByMesh(t => t.raw);

            /// <summary>The corrected AO by mesh. Main thread.</summary>
            internal Dictionary<Mesh, float[]> Face() => ByMesh(t => t.face);

            Dictionary<Mesh, float[]> ByMesh(Func<Target, float[]> values)
            {
                var result = new Dictionary<Mesh, float[]>();
                foreach (var target in targets)
                {
                    var value = values(target);
                    if (value != null) result[target.mesh] = value;
                }
                return result;
            }
        }
    }
}
