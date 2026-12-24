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
        internal const int RequiredNativeVersion = 3;

        internal struct Pass
        {
            public int ceiling;
            public float error;
            public bool lockCorners;
            public bool prune;
            public LodRegularize regularize;
            public float normalWeight;
            /// <summary>Move the kept vertices (and their normals) to where they fit the source best.</summary>
            public bool update;
            /// <summary>Keep fold lines between opposite-facing triangles (thin walls, signs).</summary>
            public bool preserveFolds;
            /// <summary>The normals' cost clamped to the error's scale: a bent normal cannot hold a level where the surface is flat.</summary>
            public bool clampAttributes;
        }

        internal struct Outcome
        {
            /// <summary>The kept triangles over the reduction's vertices (<see cref="LodFeatures.workIndices"/>).</summary>
            public uint[] indices;
            public int triangles;
            /// <summary>meshoptimizer's own estimate of the distance from the source, in the mesh's units.</summary>
            public float error;
            /// <summary>With <see cref="Pass.update"/>: every reduction vertex's position and normal after the run; else null.</summary>
            public Vector3[] positions, normals;
        }

        readonly LodFeatures features;
        readonly byte[] positions;
        readonly float[] packedPositions;
        readonly float[] attributes;
        readonly int attributeCount;
        readonly float extent;
        int runs;

        /// <summary>The runs so far; runs of one reducer may go side by side.</summary>
        internal int Runs => Volatile.Read(ref runs);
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
            packedPositions = packed;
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
            catch (DllNotFoundException) { reason = NativeLibraryWords.Missing; return false; }
            if (version >= RequiredNativeVersion) { reason = null; return true; }
            reason = NativeLibraryWords.OtherVersion("LOD generator", version, RequiredNativeVersion);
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
            if (pass.preserveFolds) options |= MeshoptNative.SimplifyPreserveFolds;
            if (pass.clampAttributes && attributeCount > 0) options |= MeshoptNative.SimplifyErrorClamped;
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
            if (pass.update) return Updated(input, flags, weights, ratio, pass.error, options);
            int status = MeshoptNative.meshoptSimplifyConstrained(
                positions, (uint)features.workSource.Length, 12u,
                input, (uint)input.Length,
                weights != null ? attributes : null, (uint)(attributeCount * 4),
                weights, (uint)(weights?.Length ?? 0),
                flags, (uint)flags.Length,
                ratio, pass.error, options,
                output, out uint count, out float error);
            Interlocked.Increment(ref runs);
            if (status != 0) throw new InvalidOperationException($"meshoptimizer refused the reduction (status {status}).");
            Array.Resize(ref output, (int)count);
            return new Outcome { indices = output, triangles = (int)count / 3, error = error };
        }

        /// <summary>The run through meshopt_simplifyWithUpdate, on copies: the kept vertices moved, the source untouched.</summary>
        Outcome Updated(uint[] input, byte[] flags, float[] weights, float ratio, float error, uint options)
        {
            var indices = (uint[])input.Clone();
            var moved = (float[])packedPositions.Clone();
            var bent = weights != null ? (float[])attributes.Clone() : null;
            int status = MeshoptNative.meshoptSimplifyConstrainedUpdate(
                moved, (uint)features.workSource.Length, indices, (uint)indices.Length,
                bent, weights, (uint)(weights?.Length ?? 0), flags,
                ratio, error, options, out uint count, out float result);
            Interlocked.Increment(ref runs);
            if (status != 0) throw new InvalidOperationException($"meshoptimizer refused the reduction (status {status}).");
            Array.Resize(ref indices, (int)count);
            var outcome = new Outcome { indices = indices, triangles = (int)count / 3, error = result,
                positions = new Vector3[features.workSource.Length] };
            for (int w = 0; w < outcome.positions.Length; w++)
                outcome.positions[w] = new Vector3(moved[w * 3], moved[w * 3 + 1], moved[w * 3 + 2]);
            if (bent != null)
            {
                outcome.normals = new Vector3[features.workSource.Length];
                for (int w = 0; w < outcome.normals.Length; w++)
                {
                    var n = new Vector3(bent[w * 3], bent[w * 3 + 1], bent[w * 3 + 2]);
                    outcome.normals[w] = n.sqrMagnitude > 1e-12f ? n.normalized : features.workNormals[w];
                }
            }
            return outcome;
        }

        /// <summary>
        /// An outcome as a mesh of its own: the reduction vertices its triangles use, in the
        /// order of first use, each with its source vertex and normal, and the triangles over
        /// them one list per submesh. The same input gives the same lists.
        /// </summary>
        internal LodMesh Mesh(Outcome outcome) => Mesh(outcome.indices, outcome.positions, outcome.normals);

        internal LodMesh Mesh(uint[] indices, Vector3[] movedPositions = null, Vector3[] movedNormals = null)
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
                positions = movedPositions != null ? new Vector3[source.Count] : null,
                submeshes = new int[submeshes][]
            };
            var normals = movedNormals ?? features.workNormals;
            for (int v = 0; v < source.Count; v++)
            {
                mesh.vertexSource[v] = features.workSource[source[v]];
                if (mesh.normals != null) mesh.normals[v] = normals[source[v]];
                if (mesh.positions != null) mesh.positions[v] = movedPositions[source[v]];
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
        /// <summary>The vertices' own positions where the reduction moved them; null: the source vertices'.</summary>
        public Vector3[] positions;
        public int[][] submeshes;

        internal Vector3[] Positions(LodSurface source)
        {
            if (this.positions != null) return (Vector3[])this.positions.Clone();
            var positions = new Vector3[vertexSource.Length];
            for (int v = 0; v < positions.Length; v++) positions[v] = source.positions[vertexSource[v]];
            return positions;
        }

        /// <summary>Submesh s takes the faces of s + <paramref name="count"/> behind its own, and those submeshes go.</summary>
        internal void JoinSubmeshes(int count)
        {
            var joined = new int[count][];
            for (int s = 0; s < count; s++)
            {
                var list = new List<int>(submeshes[s]);
                for (int other = s + count; other < submeshes.Length; other += count) list.AddRange(submeshes[other]);
                joined[s] = list.ToArray();
            }
            submeshes = joined;
        }

        /// <summary>Every list of the level's submeshes as one list.</summary>
        internal int[] AllTriangles()
        {
            var all = new List<int>();
            foreach (var list in submeshes) all.AddRange(list);
            return all.ToArray();
        }

        /// <summary>
        /// <paramref name="tangent"/> made square to <paramref name="normal"/> (Gram-Schmidt), its
        /// handedness kept; a tangent along the normal becomes any direction square to it.
        /// </summary>
        internal static Vector4 Orthogonal(Vector4 tangent, Vector3 normal)
        {
            if (normal.sqrMagnitude < 1e-12f) return tangent;
            normal = normal.normalized;
            var t = new Vector3(tangent.x, tangent.y, tangent.z);
            t -= normal * Vector3.Dot(normal, t);
            if (t.sqrMagnitude < 1e-12f)
                t = Vector3.Cross(normal, Mathf.Abs(normal.y) < .9f ? Vector3.up : Vector3.right);
            t = t.normalized;
            return new Vector4(t.x, t.y, t.z, tangent.w < 0 ? -1 : 1);
        }
    }
}
