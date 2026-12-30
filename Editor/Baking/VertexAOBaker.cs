// VertexAOBaker.cs — Public API, types, and shared helpers.
// Partial classes: Blur (.Blur.cs), GPU (.Gpu.cs), CPU (.Cpu.cs).

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEditor;

namespace SashaRX.MeshLab
{
    public enum AOTargetChannel
    {
        VertexColorR, VertexColorG, VertexColorB, VertexColorA,
        UV0_X, UV0_Y, UV1_X, UV1_Y, UV2_X, UV2_Y,
        UV3_X, UV3_Y, UV4_X, UV4_Y,
        // Append to preserve the existing UV channel values.
        VertexColorRGB = 14
    }

    public enum AOBakeType
    {
        AmbientOcclusion,
        Thickness
    }

    public enum VertexAOOccluderMode
    {
        SelfOnly,
        SameRootNearby
    }

    [Serializable]
    public class VertexAOSettings
    {
        public int sampleCount    = 256;
        // Nothing reads it: the GPU traces rays. It stays for the code that sets it.
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public int depthResolution = 512;
        public float maxRadius    = 10f;
        public float intensity    = 1.0f;
        public bool groundPlane   = true;
        public float groundOffset = 0.01f;
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public bool faceAreaCorrection = false;
        public bool backfaceCulling = true;
        public bool useGPU        = true;
        public bool cosineWeighted = true;
        public bool binaryHit     = false;
        public AOBakeType bakeType = AOBakeType.AmbientOcclusion;
        public VertexAOOccluderMode occluderMode = VertexAOOccluderMode.SameRootNearby;
        public float occluderRadiusMultiplier = 2.0f;
        public bool includeCollisionOccluders = false;

        // The base of the ground plane when a LOD is baked in parts: every part stands on the ground
        // of the whole LOD, not on the lowest point of its own targets. NaN: under the targets baked together.
        [NonSerialized] internal float groundBaseY = float.NaN;

        /// <summary>The ground plane's height under <paramref name="targets"/>; minus infinity without a ground plane.</summary>
        internal float GroundY(Bounds targets) => !groundPlane
            ? float.NegativeInfinity
            : (float.IsNaN(groundBaseY) ? BoxOf(targets).min.y : groundBaseY) - groundOffset;

        // The box of the meshes baked together when some of them only darken the others: a mesh several objects show is
        // baked for one of them. The ground stands by this box, and no target's rays start by a larger one. Null: the targets given.
        [NonSerialized] internal Bounds? targetBox;

        /// <summary>The box a bake of <paramref name="targets"/> is measured by.</summary>
        internal Bounds BoxOf(Bounds targets) => targetBox ?? targets;

        /// <summary>A copy of these settings for targets whose bake is measured by <paramref name="box"/>.</summary>
        internal VertexAOSettings Within(Bounds box)
        {
            var copy = (VertexAOSettings)MemberwiseClone();
            copy.targetBox = box;
            return copy;
        }

        /// <summary>A copy of these settings standing on the ground at <paramref name="baseY"/>.</summary>
        internal VertexAOSettings OnGround(float baseY)
        {
            var copy = (VertexAOSettings)MemberwiseClone();
            copy.groundBaseY = baseY;
            return copy;
        }
    }

    public static partial class VertexAOBaker
    {
        // ── Public API ──

        /// <summary>
        /// Synchronous CPU bake. For GPU path, use StartGPUBake() instead.
        /// </summary>
        public static Dictionary<Mesh, float[]> BakeMultiMesh(
            List<(Mesh mesh, Matrix4x4 transform)> meshes,
            VertexAOSettings settings)
            => BakeMultiMesh(meshes, null, settings);

        /// <summary>
        /// Synchronous CPU bake for target meshes with additional occluder-only geometry.
        /// For GPU path, use StartGPUBake() instead.
        /// </summary>
        public static Dictionary<Mesh, float[]> BakeMultiMesh(
            List<(Mesh mesh, Matrix4x4 transform)> targets,
            List<(Mesh mesh, Matrix4x4 transform)> occluders,
            VertexAOSettings settings)
        {
            if (targets == null || targets.Count == 0)
                return new Dictionary<Mesh, float[]>();

            return BakeMultiMeshCPU(targets, occluders, settings);
        }

        /// <summary>
        /// Apply face-area correction as a post-pass on already-baked AO values.
        /// Builds a BVH once and corrects dark vertices on large triangles.
        /// </summary>
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public static Dictionary<Mesh, float[]> ApplyFaceAreaCorrection(
            Dictionary<Mesh, float[]> rawAO,
            List<(Mesh mesh, Matrix4x4 transform)> meshes,
            VertexAOSettings settings)
            => ApplyFaceAreaCorrection(rawAO, meshes, null, settings);

        /// <summary>
        /// Apply face-area correction using the same occlusion context as the bake:
        /// target meshes receive the correction, while the BVH includes both targets
        /// and occluder-only geometry.
        /// </summary>
        public static Dictionary<Mesh, float[]> ApplyFaceAreaCorrection(
            Dictionary<Mesh, float[]> rawAO,
            List<(Mesh mesh, Matrix4x4 transform)> targets,
            List<(Mesh mesh, Matrix4x4 transform)> occluders,
            VertexAOSettings settings)
        {
            if (rawAO == null || rawAO.Count == 0)
                return rawAO;

            var geometry = new BakeGeometry();
            try
            {
                using (var reading = geometry.Reading(targets, occluders))
                    while (reading.MoveNext()) { /* every mesh in this call */ }
                geometry.Assemble(() => false);
                if (geometry.Empty)
                    return rawAO;

                var raw = new Dictionary<BakeGeometry.Target, float[]>();
                foreach (var target in geometry.Targets)
                    if (rawAO.TryGetValue(target.mesh, out var ao)) raw[target] = ao;
                // The meshlab-rays plugin when it loads, else TriangleBvh.
                using var rays = TriangleRays.Build(geometry.AllVerts, geometry.AllTris);
                var corrected = new Dictionary<BakeGeometry.Target, float[]>();
                geometry.Correct(raw, corrected, rays, MeshGeometry.SphereDirections(settings.sampleCount), settings,
                    () => UvProgress.CancelRequested);
                // A cancel leaves the targets after it as they were baked.
                foreach (var left in raw)
                    if (!corrected.ContainsKey(left.Key)) corrected[left.Key] = (float[])left.Value.Clone();
                return geometry.ByMesh(corrected);
            }
            finally { geometry.Release(); }
        }

        /// <summary>
        /// Store baked AO into the selected channel. Both paths clamp to
        /// [0,1]: the vertex-color write remaps to byte [0..255], the UV
        /// write keeps the raw float. AO values are treated as LINEAR — no
        /// gamma encoding is applied. Shaders reading the channel must
        /// interpret it in linear space (URP / Built-in vertex colors are
        /// already handled linearly when the project is in Linear color
        /// space).
        /// </summary>
        public static void WriteToChannel(Mesh mesh, float[] aoValues, AOTargetChannel channel)
            => VertexChannels.Write(mesh, aoValues, channel, "Write AO Channel");

        // ── Face-area AO correction ──

        // A face is measured when it is this many times the median area and its corners average no more than this AO: a
        // brighter one is an ordinary gradient.
        const float LargeFace = 4f, DarkFace = 0.15f;

        static bool IsDark(float[] ao, int[] tris, int t) => (ao[tris[t]] + ao[tris[t + 1]] + ao[tris[t + 2]]) / 3f <= DarkFace;

        static bool HasDarkFace(float[] ao, int[] tris)
        {
            for (int t = 0; t < tris.Length; t += 3)
                if (IsDark(ao, tris, t)) return true;
            return false;
        }

        /// <summary>
        /// Whether the correction has a face to measure in these answers: a dark one that is large. The dark ones are looked
        /// for first, since a model with light on it often has none and its areas need no sorting then.
        /// </summary>
        internal static bool HasFaceToCorrect(float[] ao, Vector3[] verts, int[] tris, Matrix4x4 xform)
        {
            if (!HasDarkFace(ao, tris)) return false;
            float large = LargeFace * ComputeMedianTriArea(verts, tris, xform);
            for (int t = 0; t < tris.Length; t += 3)
                if (IsDark(ao, tris, t) && TriArea(verts, tris, t, xform) >= large) return true;
            return false;
        }

        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public static float[] FaceAreaCorrection(
            float[] ao, Mesh mesh, Matrix4x4 xform,
            TriangleBvh bvh, Vector3[] directions, float maxDist,
            float normalOffset, VertexAOSettings settings, float groundY)
            => FaceAreaCorrection(ao, mesh.vertices, mesh.triangles, xform, TriangleRays.Of(bvh), directions, maxDist, normalOffset, settings,
                groundY, () => UvProgress.CancelRequested);

        /// <summary>
        /// The correction over the mesh's arrays: no Unity object is read, so it runs on a worker. <paramref name="stop"/> is
        /// asked between faces; once it answers true the pass is dropped and the input comes back unchanged. Rays are cast from
        /// the dark large faces alone (<see cref="HasFaceToCorrect"/>). Thickness has none to correct.
        /// </summary>
        internal static float[] FaceAreaCorrection(
            float[] ao, Vector3[] verts, int[] tris, Matrix4x4 xform,
            TriangleRays bvh, Vector3[] directions, float maxDist,
            float normalOffset, VertexAOSettings settings, float groundY, Func<bool> stop)
        {
            // Black is a thick place in a Thickness bake, no fault of a buried corner.
            if (settings.bakeType == AOBakeType.Thickness || !HasDarkFace(ao, tris)) return (float[])ao.Clone();
            int vertCount = verts.Length;
            // The bake's minHitDist: a sample on an edge starts on the plane of the face beside it, which is no occluder.
            float skip = 3f * normalOffset;

            // Per-vertex correction accumulator (weighted sum) — use double for atomic add
            var correction  = new double[vertCount];
            var totalWeight = new double[vertCount];

            // Median area to define "large" triangle threshold. Degenerate triangles are
            // ignored: they describe no surface, and a mesh padded with zero-area faces
            // would otherwise drive the threshold to 0 and make every face "large".
            float medianArea = ComputeMedianTriArea(verts, tris, xform);
            if (medianArea <= 0f || float.IsNaN(medianArea) || float.IsInfinity(medianArea))
                return (float[])ao.Clone();

            float largeThreshold = medianArea * LargeFace;

            int triCount = tris.Length / 3;
            // Parallel.For's loopState.Stop() only prevents new iterations; the ones
            // that already ran have written into correction/totalWeight. Applying
            // that partial accumulation would brighten an essentially random subset
            // of vertices, so record the cancellation and discard the whole pass.
            bool cancelled = false;
            // The mesh's own corner order, which a mirroring matrix turns over: the face still looks out.
            float outwards = xform.determinant < 0f ? -1f : 1f;
            Parallel.For(0, triCount, (ti, loopState) =>
            {
                if (stop()) { cancelled = true; loopState.Stop(); return; }

                int t = ti * 3;
                if (!IsDark(ao, tris, t)) return;
                int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                Vector3 p0 = xform.MultiplyPoint3x4(verts[i0]);
                Vector3 p1 = xform.MultiplyPoint3x4(verts[i1]);
                Vector3 p2 = xform.MultiplyPoint3x4(verts[i2]);

                float area = Vector3.Cross(p1 - p0, p2 - p0).magnitude * 0.5f;
                if (area < largeThreshold) return;

                Vector3 faceNorm = Vector3.Cross(p1 - p0, p2 - p0).normalized * outwards;
                if (faceNorm.sqrMagnitude < 0.001f) return;

                // Sample points inside triangle: centroid + 3 edge midpoints
                var samplePoints = new Vector3[]
                {
                    (p0 + p1 + p2) / 3f,
                    (p0 + p1) * 0.5f,
                    (p1 + p2) * 0.5f,
                    (p2 + p0) * 0.5f
                };

                float surfaceAO = 0;
                int surfaceSamples = 0;

                foreach (var pt in samplePoints)
                {
                    Vector3 origin = pt + faceNorm * normalOffset;
                    float occW = 0f, totW = 0f;

                    for (int d = 0; d < directions.Length; d++)
                    {
                        if ((d & 63) == 0 && stop())
                        {
                            cancelled = true;
                            loopState.Stop();
                            return;
                        }

                        float ndot = Vector3.Dot(directions[d], faceNorm);
                        if (ndot <= 0) continue;
                        totW += ndot;
                        // Only whether something is in the way counts: an occlusion query, which stops at the first hit.
                        if (bvh.Occluded(origin + directions[d] * skip, directions[d], maxDist - skip)) { occW += ndot; continue; }
                        if (settings.groundPlane && directions[d].y < -0.001f)
                        {
                            float tt = (groundY - origin.y) / directions[d].y;
                            if (tt > 0 && tt < maxDist) occW += ndot;
                        }
                    }

                    if (totW > 0)
                    {
                        surfaceAO += 1f - occW / totW;
                        surfaceSamples++;
                    }
                }

                if (surfaceSamples == 0) return;
                surfaceAO /= surfaceSamples;
                surfaceAO = Mathf.Pow(Mathf.Clamp01(surfaceAO), settings.intensity);

                float vertexAvgAO = (ao[i0] + ao[i1] + ao[i2]) / 3f;
                // Surface must be significantly brighter than the dark vertices
                if (surfaceAO <= vertexAvgAO + 0.1f) return;

                double weight = (double)area / medianArea;
                double sao = surfaceAO;

                // Only correct vertices that are very dark (< 0.2)
                int[] faceVerts = { i0, i1, i2 };
                foreach (int vi in faceVerts)
                {
                    if (ao[vi] >= 0.2f) continue; // normal AO, don't touch
                    InterlockedAddDouble(ref correction[vi], sao * weight);
                    InterlockedAddDouble(ref totalWeight[vi], weight);
                }
            });

            // Cancelled mid-pass: correction/totalWeight cover only the triangles
            // that happened to finish, so return the input untouched.
            if (cancelled)
            {
                UvtLog.Info("[Vertex AO] Face-area correction cancelled — AO left unchanged.");
                return (float[])ao.Clone();
            }

            // Apply corrections
            var correctedAO = (float[])ao.Clone();
            int correctedCount = 0;
            for (int v = 0; v < vertCount; v++)
            {
                if (totalWeight[v] <= 0) continue;
                float targetAO = (float)(correction[v] / totalWeight[v]);
                // Only brighten, never darken
                if (targetAO > correctedAO[v])
                {
                    float blend = Mathf.Clamp01((float)(totalWeight[v] / (totalWeight[v] + 1.0)));
                    correctedAO[v] = Mathf.Lerp(correctedAO[v], targetAO, blend);
                    correctedCount++;
                }
            }

            if (correctedCount > 0)
                UvtLog.Info($"[Vertex AO] Face-area correction: {correctedCount} vertices adjusted.");

            return correctedAO;
        }

        static void InterlockedAddDouble(ref double location, double value)
        {
            double initial, computed;
            do
            {
                initial = location;
                computed = initial + value;
            }
            while (BitConverter.DoubleToInt64Bits(initial) !=
                   BitConverter.DoubleToInt64Bits(Interlocked.CompareExchange(ref location, computed, initial)));
        }

        // In world space, of the triangle whose corners start at t.
        static float TriArea(Vector3[] verts, int[] tris, int t, Matrix4x4 xform)
        {
            Vector3 p0 = xform.MultiplyPoint3x4(verts[tris[t]]);
            Vector3 p1 = xform.MultiplyPoint3x4(verts[tris[t + 1]]);
            Vector3 p2 = xform.MultiplyPoint3x4(verts[tris[t + 2]]);
            return Vector3.Cross(p1 - p0, p2 - p0).magnitude * 0.5f;
        }

        static float ComputeMedianTriArea(Vector3[] verts, int[] tris, Matrix4x4 xform)
        {
            int triCount = tris.Length / 3;
            if (triCount == 0) return 0f;
            var areas = new List<float>(triCount);
            for (int t = 0; t < triCount; t++)
            {
                float area = TriArea(verts, tris, t * 3, xform);
                // Degenerate / non-finite faces carry no scale information.
                if (area > 0f && !float.IsNaN(area) && !float.IsInfinity(area))
                    areas.Add(area);
            }
            if (areas.Count == 0) return 0f;
            areas.Sort();
            return areas[areas.Count / 2];
        }
    }
}
