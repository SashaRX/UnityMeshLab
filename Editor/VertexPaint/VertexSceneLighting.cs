// VertexSceneLighting.cs — the scene's light at a model's vertices, for a Lighting fill of the vertex colour
// stack. Captured on the main thread (RemeshBeauty: the realtime and mixed lights, the ambient, the scene's
// shadow casters around the model; each renderer's lightmap region and light probe), read on a worker: the
// direct light is shadowed by the model's own LOD (never by another LOD lying over it) and by the scene.
// Each mesh's light for a set of parts is worked out once and kept.

using System;
using System.Collections.Generic;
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

        readonly object gate = new object();
        readonly Dictionary<int, RemeshBeauty> byLod = new Dictionary<int, RemeshBeauty>();
        readonly Dictionary<(VertexPaintMesh, VertexLightParts), Color[]> kept = new Dictionary<(VertexPaintMesh, VertexLightParts), Color[]>();

        /// <summary>What the capture read, for the tab to show.</summary>
        public string Summary { get; }

        VertexSceneLighting(RemeshBeauty beauty, Matrix4x4 modelToWorld, float diagonal, int[] layers,
            RemeshBeauty.Lightmap[] lightmaps, Color[][] probeGrids, IReadOnlyList<VertexPaintMesh> meshes, string summary)
        {
            this.beauty = beauty;
            this.modelToWorld = modelToWorld;
            this.diagonal = diagonal;
            this.layers = layers;
            this.lightmaps = lightmaps;
            this.probeGrids = probeGrids;
            this.meshes = meshes;
            Summary = summary;
        }

        /// <summary>
        /// Reads the scene's light for a model (main thread): <paramref name="renderers"/>[i] shows
        /// <paramref name="model"/>.meshes[i], whose positions are in <paramref name="root"/>'s frame. Null without a
        /// root. A lightmap that cannot be read is left out, with a warning.
        /// </summary>
        public static VertexSceneLighting Capture(Transform root, IReadOnlyList<Renderer> renderers, VertexPaintModel model)
        {
            if (root == null || model == null || renderers == null) return null;
            float diagonal = Mathf.Max(model.frame.size.magnitude, 1e-3f);
            var beauty = new RemeshBeauty(root.gameObject, diagonal, reflections: false, rootCasts: false);
            int count = model.meshes.Count;
            var layers = new int[count];
            var lightmaps = new RemeshBeauty.Lightmap[count];
            var grids = new Color[count][];
            int lightmapped = 0, probed = 0;
            var probeSet = LightmapSettings.lightProbes;
            bool hasProbes = probeSet != null && probeSet.count > 0;
            for (int i = 0; i < count && i < renderers.Count; i++)
            {
                var renderer = renderers[i];
                if (renderer == null) continue;
                layers[i] = renderer.gameObject.layer;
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
            return new VertexSceneLighting(beauty, root.localToWorldMatrix, diagonal, layers, lightmaps, grids, model.meshes, summary);
        }

        public Color[] Light(VertexPaintMesh mesh, VertexLightParts parts)
        {
            if (mesh == null) return null;
            lock (gate)
                if (kept.TryGetValue((mesh, parts), out var done)) return done;

            int index = IndexOf(mesh);
            var lit = (parts & VertexLightParts.Direct) != 0 ? ShadowedFor(mesh.lodIndex) : beauty;
            var lightmap = index >= 0 ? lightmaps[index] : null;
            var grid = index >= 0 ? probeGrids[index] : null;
            int layer = index >= 0 ? layers[index] : 0;
            bool useLightmap = (parts & VertexLightParts.Lightmap) != 0 && lightmap != null;
            var lightmapUv = mesh.uvs != null && mesh.uvs.Length > 1 ? mesh.uvs[1] : null;
            bool hasNormals = mesh.normals != null && mesh.normals.Length == mesh.VertexCount;

            var result = new Color[mesh.VertexCount];
            for (int v = 0; v < result.Length; v++)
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
            lock (gate) kept[(mesh, parts)] = result;
            return result;
        }

        int IndexOf(VertexPaintMesh mesh)
        {
            for (int i = 0; i < meshes.Count; i++)
                if (ReferenceEquals(meshes[i], mesh)) return i;
            return -1;
        }

        // The capture with the shadow geometry of one LOD's meshes: a LOD is shadowed by itself, never by
        // another LOD standing in the same place.
        RemeshBeauty ShadowedFor(int lod)
        {
            lock (gate)
            {
                if (byLod.TryGetValue(lod, out var bound)) return bound;
                var points = new List<Vector3>();
                var triangles = new List<int>();
                foreach (var m in meshes)
                {
                    if (m == null || m.lodIndex != lod || m.VertexCount == 0) continue;
                    int at = points.Count;
                    points.AddRange(m.positions);
                    foreach (int t in m.AllTriangles) triangles.Add(at + t);
                }
                bound = beauty.ForSpace(modelToWorld, diagonal);
                if (triangles.Count > 0) bound.BindShadows(new TriangleBvh(points.ToArray(), triangles.ToArray()), null);
                byLod[lod] = bound;
                return bound;
            }
        }
    }
}
