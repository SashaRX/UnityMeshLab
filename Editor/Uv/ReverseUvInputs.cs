using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using static SashaRX.MeshLab.FiniteValues;

namespace SashaRX.MeshLab
{
    /// <summary>Detached input preparation. Only exactly zero-area local triangles
    /// are removed; vertex streams, material slots and source face identity survive.</summary>
    internal sealed class ReverseUvInputs : IDisposable
    {
        internal readonly ReverseUvTransfer.Level[] levels;
        readonly List<Mesh> owned = new List<Mesh>();

        ReverseUvInputs(int count) => levels = new ReverseUvTransfer.Level[count];

        internal static ReverseUvInputs Prepare(ReverseUvTransfer.Level[] sources, CancellationToken token = default)
        {
            var result = new ReverseUvInputs(sources.Length);
            try
            {
                foreach (var (level, node) in result.Nodes(sources)) result.Take(sources, level, node, token);
                return result;
            }
            catch { result.Dispose(); throw; }
        }

        /// <summary>The same copies, with the editor's frames between them when <paramref name="useAsync"/> is set.</summary>
        internal static async Task<ReverseUvInputs> PrepareAsync(ReverseUvTransfer.Level[] sources, bool useAsync, CancellationToken token)
        {
            var result = new ReverseUvInputs(sources.Length);
            try
            {
                var slice = System.Diagnostics.Stopwatch.StartNew();
                foreach (var (level, node) in result.Nodes(sources))
                {
                    result.Take(sources, level, node, token);
                    await ReverseUvTransfer.FrameBetweenMeshes(slice, useAsync);
                }
                return result;
            }
            catch { result.Dispose(); throw; }
        }

        // Every node in order, each level made as its first one is asked for.
        IEnumerable<(int level, int node)> Nodes(ReverseUvTransfer.Level[] sources)
        {
            for (int level = 0; level < sources.Length; ++level)
            {
                int count = sources[level].inputs.Length;
                levels[level] = new ReverseUvTransfer.Level { lod = sources[level].lod, inputs = new ReverseUvTransfer.Input[count] };
                for (int node = 0; node < count; ++node) yield return (level, node);
            }
        }

        void Take(ReverseUvTransfer.Level[] sources, int level, int node, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            levels[level].inputs[node] = Clean(sources[level].inputs[node], sources[level].lod, token);
        }

        ReverseUvTransfer.Input Clean(ReverseUvTransfer.Input source, int lod, CancellationToken token)
        {
            if (source == null || !source.mesh)
                throw new InvalidOperationException("Reverse UV cleanup requires an input mesh.");
            // MeshData cannot retain these CPU-only streams on every unreadable
            // mesh. Keep the attribute-preservation contract instead of stripping
            // skinning/blend shapes through the shared static-mesh readback path.
            if (!source.mesh.isReadable && MeshAccess.IsDeformed(source.mesh))
                throw new InvalidOperationException($"Reverse UV input '{source.key ?? source.mesh.name}' is Read/Write-disabled with skinning or blend shapes. Enable Read/Write to preserve those attributes.");
            var mesh = MeshAccess.Readable(source.mesh, out bool ownsReadable, preserveVertexLayout: true);
            if (ownsReadable) owned.Add(mesh);
            var positions = mesh.vertices;
            var parts = new int[mesh.subMeshCount][];
            var retained = new List<int>(); var removed = new List<int>();
            int face = 0;
            for (int sub = 0; sub < parts.Length; ++sub)
            {
                var topology = mesh.GetTopology(sub);
                if (!MeshFaces.Is(topology))
                {
                    UvtLog.Warn($"[ReverseUV] '{source.key ?? mesh.name}' LOD{lod}: submesh {sub} is {topology}, which has no faces to unwrap. It is left out.");
                    parts[sub] = Array.Empty<int>();
                    continue;
                }
                // Two per quad on a model imported with Keep Quads.
                var indices = mesh.GetTriangles(sub);
                var kept = new List<int>(indices.Length);
                for (int t = 0; t < indices.Length; t += 3, ++face)
                {
                    if ((face & 1023) == 0) token.ThrowIfCancellationRequested();
                    int a = indices[t], b = indices[t + 1], c = indices[t + 2];
                    if (!Finite(positions[a]) || !Finite(positions[b]) || !Finite(positions[c]))
                        throw new InvalidOperationException($"Reverse UV input '{source.key ?? mesh.name}' LOD{lod} face {face} has nonfinite positions; cleanup was not published.");
                    if (!MeshGeometry.HasArea(positions[a], positions[b], positions[c])) { removed.Add(face); continue; }
                    retained.Add(face); kept.Add(a); kept.Add(b); kept.Add(c);
                }
                // Quads that all stay are left as they are in the copy; one lost triangle makes the submesh triangles.
                if (topology == MeshTopology.Quads && kept.Count == indices.Length) continue;
                int baseVertex = checked((int)mesh.GetBaseVertex(sub));
                parts[sub] = kept.Select(index => index - baseVertex).ToArray();
            }
            if (retained.Count == 0)
                throw new InvalidOperationException($"Reverse UV input '{source.key ?? mesh.name}' LOD{lod} has no nonzero-area triangles; cleanup was not published.");
            // Instantiate retains raw streams, skin weights and every blend shape.
            // No vertex compaction: the only mutation is each submesh's index list.
            var copy = ownsReadable ? mesh : UnityEngine.Object.Instantiate(mesh);
            if (!ownsReadable) owned.Add(copy);
            copy.hideFlags = HideFlags.HideAndDontSave;
            copy.name = source.mesh.name + "_reverseInput";
            for (int sub = 0; sub < parts.Length; ++sub)
                if (parts[sub] != null)
                    copy.SetTriangles(parts[sub], sub, false, checked((int)mesh.GetBaseVertex(sub)));
            copy.bounds = source.mesh.bounds;
            MeshUvState.SetDraft(copy, MeshUvState.IsDraft(source.mesh));
            var reference=source.forwardReference;
            if(reference!=null && !reference.Matches(mesh)) reference=null;
            return new ReverseUvTransfer.Input { mesh = copy, key = source.key, toWorld = source.toWorld,
                forwardReference=reference?.RetainFaces(retained.ToArray()),
                usePreparedUv2=source.usePreparedUv2, sourceFaces = retained.ToArray(), removedSourceFaces = removed.ToArray() };
        }

        internal float seedDensity;

        internal int PrepareSeed(int resolution, int padding, float density, CancellationToken token, bool cutNarrowJunctions = false,
            bool rotateCharts = true, bool rotateChartsToAxis = false, bool compact = true, bool rebuildWithUnity = false)
        {
            var inputs = levels[0].inputs;
            var meshes = ReverseUvSeed.Prepare(inputs, resolution, padding, density, token, out int size, cutNarrowJunctions, rotateCharts, rotateChartsToAxis,compact,
                preparedDensity:value=>seedDensity=value,
                preparedTopology:(node,faces,bary)=>{
                    var input=inputs[node];var previous=input.sourceFaces;
                    input.sourceFaces=Array.ConvertAll(faces,f=>previous[f]);
                    input.sourceBarycentrics=bary;
                    var count=new Dictionary<int,int>();
                    foreach(int f in faces) {count.TryGetValue(f,out int n);count[f]=n+1;}
                    foreach(int n in count.Values) if(n>1) ++input.splitSourceFaces;
                },rebuildWithUnity:rebuildWithUnity);
            owned.AddRange(meshes);
            for (int i = 0; i < meshes.Length; ++i) inputs[i].mesh = meshes[i];
            return size;
        }


        public void Dispose()
        {
            foreach (var mesh in owned) if (mesh) UnityEngine.Object.DestroyImmediate(mesh);
            owned.Clear();
        }
    }
}
