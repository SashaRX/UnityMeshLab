using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>How hard the reducer evens out triangle shapes.</summary>
    internal enum LodRegularize { Off, Light, Full }

    /// <summary>
    /// One level's reduction through meshoptimizer: the vertices of the shape edges and the
    /// kept seams protected (they move only along their edge, <c>SimplifyVertex_Protect</c>
    /// with <c>SimplifyPermissive</c>), corners locked when asked, the error an absolute
    /// distance in the mesh's units. Pure data in and out: runs on a worker.
    /// </summary>
    internal sealed class LodReducer
    {
        /// <summary>The native plugin's version of the constrained call that this code needs.</summary>
        internal const int RequiredNativeVersion = 2;

        internal struct Pass
        {
            public int ceiling;
            public float error;
            public bool lockCorners;
            public bool prune;
            public LodRegularize regularize;
            public float normalWeight;
        }

        internal struct Outcome
        {
            /// <summary>The kept triangles over the reduction's vertices (<see cref="LodFeatures.workIndices"/>).</summary>
            public uint[] indices;
            public int triangles;
            /// <summary>meshoptimizer's own estimate of the distance from the source, in the mesh's units.</summary>
            public float error;
        }

        readonly LodFeatures features;
        readonly byte[] positions;
        readonly float[] attributes;
        readonly int attributeCount;
        readonly float extent;
        int runs;

        internal int Runs => runs;
        internal LodSurface Surface => features.surface;

        internal LodReducer(LodFeatures features)
        {
            this.features = features;
            var surface = features.surface;
            var work = features.workSource;
            var packed = new float[work.Length * 3];
            for (int w = 0; w < work.Length; w++)
            {
                var p = surface.positions[work[w]];
                packed[w * 3] = p.x; packed[w * 3 + 1] = p.y; packed[w * 3 + 2] = p.z;
            }
            positions = new byte[packed.Length * 4];
            Buffer.BlockCopy(packed, 0, positions, 0, positions.Length);
            if (features.workNormals != null)
            {
                attributeCount = 3;
                attributes = new float[work.Length * 3];
                for (int w = 0; w < work.Length; w++)
                {
                    var n = features.workNormals[w];
                    attributes[w * 3] = n.x; attributes[w * 3 + 1] = n.y; attributes[w * 3 + 2] = n.z;
                }
            }
            extent = Mathf.Max(surface.Size, 1e-6f);
        }

        /// <summary>Whether the loaded plugin has the constrained call with the options this code passes.</summary>
        internal static bool NativeReady(out string reason)
        {
            int version;
            try { version = MeshoptNative.meshoptConstraintVersion(); }
            catch (EntryPointNotFoundException) { version = 0; }
            catch (DllNotFoundException) { reason = "The xatlas-unity native plugin is not loaded."; return false; }
            if (version >= RequiredNativeVersion) { reason = null; return true; }
            reason = $"The xatlas-unity native plugin is too old for the LOD generator (version {version}, needs {RequiredNativeVersion}). Rebuild it from Native~ (build-native workflow).";
            return false;
        }

        internal Outcome Run(Pass pass, byte[] flags, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var input = features.workIndices;
            var output = new uint[input.Length];
            uint options = MeshoptNative.SimplifyErrorAbsolute | MeshoptNative.SimplifyPermissive;
            if (pass.prune) options |= MeshoptNative.SimplifyPrune;
            if (pass.regularize == LodRegularize.Light) options |= MeshoptNative.SimplifyRegularizeLight;
            else if (pass.regularize == LodRegularize.Full) options |= MeshoptNative.SimplifyRegularize;
            float[] weights = null;
            if (attributeCount > 0)
            {
                // meshoptimizer weighs attributes against positions scaled to a unit box: a normal
                // turned by about 30 degrees costs as much as moving the surface by the error.
                float weight = pass.normalWeight * pass.error / extent / .5f;
                weights = new[] { weight, weight, weight };
            }
            int triangles = input.Length / 3;
            // The native side takes the target as a share and rounds it down to whole triangles.
            float ratio = Mathf.Clamp01((Mathf.Clamp(pass.ceiling, 1, triangles) + .5f) / triangles);
            int status = MeshoptNative.meshoptSimplifyConstrained(
                positions, (uint)features.workSource.Length, 12u,
                input, (uint)input.Length,
                weights != null ? attributes : null, (uint)(attributeCount * 4),
                weights, (uint)(weights?.Length ?? 0),
                flags, (uint)flags.Length,
                ratio, pass.error, options,
                output, out uint count, out float error);
            runs++;
            if (status != 0) throw new InvalidOperationException($"meshoptimizer refused the reduction (status {status}).");
            Array.Resize(ref output, (int)count);
            return new Outcome { indices = output, triangles = (int)count / 3, error = error };
        }

        /// <summary>
        /// An outcome as a mesh of its own: the reduction vertices its triangles use, in the
        /// order of first use, each with its source vertex and normal, and the triangles over
        /// them one list per submesh. The same input gives the same lists.
        /// </summary>
        internal LodMesh Mesh(uint[] indices)
        {
            int submeshes = features.surface.submeshes.Length;
            var compact = new Dictionary<uint, int>();
            var source = new List<int>();
            var lists = new List<int>[submeshes];
            for (int s = 0; s < submeshes; s++) lists[s] = new List<int>();
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                var list = lists[features.workSubmesh[indices[i]]];
                for (int k = 0; k < 3; k++)
                {
                    uint w = indices[i + k];
                    if (!compact.TryGetValue(w, out int vertex))
                    {
                        vertex = source.Count;
                        compact.Add(w, vertex);
                        source.Add((int)w);
                    }
                    list.Add(vertex);
                }
            }
            var mesh = new LodMesh
            {
                vertexSource = new int[source.Count],
                normals = features.workNormals != null ? new Vector3[source.Count] : null,
                submeshes = new int[submeshes][]
            };
            for (int v = 0; v < source.Count; v++)
            {
                mesh.vertexSource[v] = features.workSource[source[v]];
                if (mesh.normals != null) mesh.normals[v] = features.workNormals[source[v]];
            }
            for (int s = 0; s < submeshes; s++) mesh.submeshes[s] = lists[s].ToArray();
            return mesh;
        }
    }

    /// <summary>
    /// A generated level's own vertices and triangles: each vertex is a source vertex
    /// (every channel copied from it) with its own normal, the average of the source
    /// normals merged into it.
    /// </summary>
    internal sealed class LodMesh
    {
        public int[] vertexSource;
        public Vector3[] normals;
        public int[][] submeshes;

        internal Vector3[] Positions(LodSurface source)
        {
            var positions = new Vector3[vertexSource.Length];
            for (int v = 0; v < positions.Length; v++) positions[v] = source.positions[vertexSource[v]];
            return positions;
        }

        internal int[] AllTriangles() => LodMeasure.Flatten(submeshes);

        /// <summary>The level as a surface of its own, its channels taken from the source.</summary>
        internal LodSurface Surface(LodSurface source)
        {
            int count = vertexSource.Length;
            return new LodSurface(Positions(source), submeshes, normals,
                Pick(source.uv0, count), Pick(source.uv2, count), Pick(source.colors, count));

            T[] Pick<T>(T[] values, int n)
            {
                if (values == null) return null;
                var picked = new T[n];
                for (int v = 0; v < n; v++) picked[v] = values[vertexSource[v]];
                return picked;
            }
        }
    }
}
