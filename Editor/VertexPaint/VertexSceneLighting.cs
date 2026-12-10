// VertexSceneLighting.cs — the scene's light at a model's vertices, for a Lighting fill of the vertex colour
// stack. Captured on the main thread (RemeshBeauty: the realtime and mixed lights, the ambient, the scene's
// shadow casters around the model; each renderer's lightmap region and light probe), read on a worker: the
// direct light is shadowed by the model's own LOD (never by another LOD lying over it) and by the scene.
// The model's shadow geometry is read from its renderers as the scene shows them, painted or not: a renderer's
// LOD is the one its LODGroup lists it under (a renderer in no LODGroup is shown with every LOD), and each
// face keeps its renderer's layer for the lights' culling masks.
// Each mesh's light for a set of parts is worked out once and kept.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    internal sealed class VertexSceneLighting : IVertexLighting
    {
        readonly RemeshBeauty beauty;
        readonly Matrix4x4 modelToWorld;
        readonly float diagonal;
        // By the model's mesh index: the renderer's layer, its lightmap region (null: none), its probe's grid.
        readonly int[] layers;
        readonly RemeshBeauty.Lightmap[] lightmaps;
        readonly Color[][] probeGrids;
        readonly IReadOnlyList<VertexPaintMesh> meshes;
        // By the model's mesh index: the LOD its renderer is shown with (-1: in no LODGroup).
        readonly int[] meshLods;
        // By LOD (-1: renderers in no LODGroup, shown with LOD0): the model's casters shown with it, in its frame.
        readonly Dictionary<int, RemeshSource> casters;

        readonly object gate = new object();
        readonly Dictionary<int, RemeshBeauty> byLod = new Dictionary<int, RemeshBeauty>();
        readonly Dictionary<(VertexPaintMesh, VertexLightParts), Color[]> kept = new Dictionary<(VertexPaintMesh, VertexLightParts), Color[]>();

        /// <summary>What the capture read, for the tab to show.</summary>
        public string Summary { get; }

        VertexSceneLighting(RemeshBeauty beauty, Matrix4x4 modelToWorld, float diagonal, int[] layers,
            RemeshBeauty.Lightmap[] lightmaps, Color[][] probeGrids, IReadOnlyList<VertexPaintMesh> meshes,
            int[] meshLods, Dictionary<int, RemeshSource> casters, string summary)
        {
            this.beauty = beauty;
            this.modelToWorld = modelToWorld;
            this.diagonal = diagonal;
            this.layers = layers;
            this.lightmaps = lightmaps;
            this.probeGrids = probeGrids;
            this.meshes = meshes;
            this.meshLods = meshLods;
            this.casters = casters;
            Summary = summary;
        }

        /// <summary>
        /// Reads the scene's light for a model (main thread): <paramref name="renderers"/>[i] shows
        /// <paramref name="model"/>.meshes[i], whose positions are in <paramref name="root"/>'s frame. Null without a
        /// root. A lightmap that cannot be read is left out, with a warning.
        /// </summary>
        public static VertexSceneLighting Capture(Transform root, IReadOnlyList<Renderer> renderers, VertexPaintModel model)
            => root == null ? null : Capture(root, root.localToWorldMatrix, renderers, model);

        /// <summary>
        /// As <see cref="Capture(Transform, IReadOnlyList{Renderer}, VertexPaintModel)"/>, with the model's positions
        /// in the frame <paramref name="modelToWorld"/> maps to the world (the identity for a model read in world
        /// space); <paramref name="root"/> is the object whose renderers are the model's own.
        /// </summary>
        public static VertexSceneLighting Capture(Transform root, Matrix4x4 modelToWorld, IReadOnlyList<Renderer> renderers,
            VertexPaintModel model)
        {
            if (root == null || model == null || renderers == null) return null;
            float diagonal = Mathf.Max(model.frame.size.magnitude, 1e-3f);
            var beauty = new RemeshBeauty(root.gameObject, diagonal, reflections: false, rootCasts: false);
            int count = model.meshes.Count;
            var layers = new int[count];
            var lightmaps = new RemeshBeauty.Lightmap[count];
            var grids = new Color[count][];
            var lodOf = LodsUnder(root);
            var meshLods = new int[count];
            for (int i = 0; i < count; i++) meshLods[i] = -1;
            int lightmapped = 0, probed = 0;
            var probeSet = LightmapSettings.lightProbes;
            bool hasProbes = probeSet != null && probeSet.count > 0;
            for (int i = 0; i < count && i < renderers.Count; i++)
            {
                var renderer = renderers[i];
                if (renderer == null) continue;
                layers[i] = renderer.gameObject.layer;
                meshLods[i] = lodOf.TryGetValue(renderer, out var lods) ? lods[0] : -1;
                int index = renderer.lightmapIndex;
                if (index >= 0 && index < LightmapSettings.lightmaps.Length && LightmapSettings.lightmaps[index].lightmapColor != null)
                {
                    var data = LightmapSettings.lightmaps[index];
                    try
                    {
                        lightmaps[i] = RemeshBeauty.ReadLightmap(data.lightmapColor, data.lightmapDir, renderer.lightmapScaleOffset);
                        lightmapped++;
                    }
                    catch (Exception ex)
                    {
                        UvtLog.Warn($"[Vertex Colors] The lightmap of '{renderer.name}' could not be read: {ex.Message}");
                    }
                }
                if (hasProbes)
                {
                    LightProbes.GetInterpolatedProbe(renderer.bounds.center, renderer, out SphericalHarmonicsL2 sh);
                    grids[i] = RemeshBeauty.AmbientGrid(sh);
                    probed++;
                }
            }
            string summary = $"{lightmapped} of {count} mesh(es) lightmapped, {probed} with a light probe" +
                             (string.IsNullOrEmpty(beauty.occluderSummary) ? "" : "; " + beauty.occluderSummary);
            var casters = CaptureOwnCasters(root, modelToWorld.inverse, lodOf, meshLods);
            return new VertexSceneLighting(beauty, modelToWorld, diagonal, layers, lightmaps, grids, model.meshes,
                meshLods, casters, summary);
        }

        // Each renderer under the root with every LOD its LODGroup lists it under, lowest first (a renderer
        // shared by LOD0 and LOD1 shows with both).
        static Dictionary<Renderer, List<int>> LodsUnder(Transform root)
        {
            var lodOf = new Dictionary<Renderer, List<int>>();
            foreach (var group in root.GetComponentsInChildren<LODGroup>(true))
            {
                var lods = group.GetLODs();
                for (int k = 0; k < lods.Length; k++)
                    foreach (var r in lods[k].renderers)
                    {
                        if (r == null) continue;
                        if (!lodOf.TryGetValue(r, out var list)) lodOf[r] = list = new List<int>();
                        if (!list.Contains(k)) list.Add(k);
                    }
            }
            return lodOf;
        }

        // The model's own shadow casters (main thread): the renderers under the root that the scene's capture
        // leaves out (rootCasts off), grouped by the LOD they are shown with, in the model's frame.
        static Dictionary<int, RemeshSource> CaptureOwnCasters(Transform root, Matrix4x4 worldToModel,
            Dictionary<Renderer, List<int>> lodOf, int[] meshLods)
        {
            var own = new List<Renderer>();
            foreach (var r in RemeshSource.CollectSceneShadowCasters(includeHigherLods: true))
                if (r.transform.IsChildOf(root)) own.Add(r);
            var keys = new HashSet<int>(meshLods);
            foreach (var r in own)
            {
                if (lodOf.TryGetValue(r, out var lods)) keys.UnionWith(lods);
                else keys.Add(-1);
            }
            var result = new Dictionary<int, RemeshSource>();
            foreach (int key in keys)
            {
                // A LOD shows with the renderers in no LODGroup; those show with LOD0.
                int with = key < 0 ? 0 : -1;
                var chosen = own.FindAll(r =>
                {
                    if (!lodOf.TryGetValue(r, out var lods)) return true; // in no LODGroup: shown with every LOD
                    return lods.Contains(key) || lods.Contains(with);
                });
                if (chosen.Count == 0) continue;
                try { result[key] = RemeshSource.Capture(worldToModel, chosen, required: false, geometryOnly: true); }
                catch (InvalidOperationException) { /* nothing capturable: that LOD casts no shadow of its own */ }
            }
            return result;
        }

        /// <summary>
        /// The same capture for another reading of the same model (its meshes in the same order, as each variant of
        /// an export batch reads its own copies): the scene is read once for the batch, so a light changed while the
        /// batch runs does not reach the variants still to come. Null when the model has a different mesh count.
        /// </summary>
        public VertexSceneLighting For(VertexPaintModel model)
        {
            if (model == null || model.meshes.Count != meshes.Count) return null;
            return new VertexSceneLighting(beauty, modelToWorld, diagonal, layers, lightmaps, probeGrids, model.meshes,
                meshLods, casters, Summary);
        }

        // Vertices below this are lit on the calling thread: spreading them costs more than it saves.
        const int ParallelFrom = 2048;

        public Color[] Light(VertexPaintMesh mesh, VertexLightParts parts)
        {
            if (mesh == null) return null;
            lock (gate)
            {
                if (kept.TryGetValue((mesh, parts), out var done)) return done;
            }

            int index = IndexOf(mesh);
            // Always the capture bound to the model's frame (its normals turn through it for every part);
            // the shadow geometry it carries is used by Direct alone.
            var lit = ShadowedFor(index >= 0 ? meshLods[index] : mesh.lodIndex);
            var lightmap = index >= 0 ? lightmaps[index] : null;
            var grid = index >= 0 ? probeGrids[index] : null;
            int layer = index >= 0 ? layers[index] : 0;
            bool useLightmap = (parts & VertexLightParts.Lightmap) != 0 && lightmap != null;
            var lightmapUv = mesh.uvs != null && mesh.uvs.Length > 1 ? mesh.uvs[1] : null;
            bool hasNormals = mesh.normals != null && mesh.normals.Length == mesh.VertexCount;

            var result = new Color[mesh.VertexCount];
            // Each vertex on its own (the capture answers from any thread): spread over the cores, the answer as one by one.
            void At(int v)
            {
                var p = mesh.positions[v];
                var n = hasNormals ? mesh.normals[v] : Vector3.up;
                var c = Color.black;
                if ((parts & VertexLightParts.Direct) != 0) c += lit.Direct(p, n, layer, useLightmap);
                if ((parts & VertexLightParts.Ambient) != 0) c += lit.Ambient(n);
                if ((parts & VertexLightParts.Probes) != 0 && grid != null) c += lit.AmbientFrom(grid, n);
                if (useLightmap && lightmapUv != null && v < lightmapUv.Length) c += lit.SampleLightmap(lightmap, lightmapUv[v], n);
                c.a = 1f;
                result[v] = c;
            }
            if (result.Length >= ParallelFrom)
                Parallel.For(0, result.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, At);
            else
                for (int v = 0; v < result.Length; v++) At(v);
            lock (gate) kept[(mesh, parts)] = result;
            return result;
        }

        int IndexOf(VertexPaintMesh mesh)
        {
            for (int i = 0; i < meshes.Count; i++)
                if (ReferenceEquals(meshes[i], mesh)) return i;
            return -1;
        }

        // The capture with the shadow geometry of the model's renderers shown with one LOD: a LOD is shadowed by
        // itself, never by another LOD standing in the same place.
        RemeshBeauty ShadowedFor(int lod)
        {
            lock (gate)
            {
                if (byLod.TryGetValue(lod, out var bound)) return bound;
                bound = beauty.ForSpace(modelToWorld, diagonal);
                if (casters.TryGetValue(lod, out var source) && source != null && source.indices.Length > 0)
                    bound.BindShadows(new TriangleBvh(source.positions, source.indices), source);
                byLod[lod] = bound;
                return bound;
            }
        }
    }
}
