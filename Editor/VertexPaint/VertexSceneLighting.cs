// VertexSceneLighting.cs — the scene's light at a model's vertices, for a Lighting fill of the vertex colour
// stack. Captured on the main thread, a renderer a step (RemeshBeauty: the realtime and mixed lights, the ambient, the
// scene's shadow casters around the model; each renderer's light probe, and its lightmap region where a layer fills with
// it), read on a worker: the direct light is shadowed by the model's own LOD (never by another LOD lying over it) and by
// the scene.
// The model's shadow geometry is read from its renderers as the scene shows them, painted or not: a renderer's
// LOD is the one its LODGroup lists it under (a renderer in no LODGroup is shown with every LOD), and each
// face keeps its renderer's layer for the lights' culling masks.
// Each mesh's light for a set of parts is worked out once and kept.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
{
    internal sealed class VertexSceneLighting : IVertexLighting
    {
        // What was read from the scene: one for every reading of the model (For).
        sealed class Scene
        {
            internal RemeshBeauty beauty;
            internal Matrix4x4 modelToWorld;
            internal float diagonal;
            // By the model's mesh index: the renderer's layer, its probe's grid, the LOD it is shown with (-1: in no LODGroup).
            internal int[] layers, meshLods;
            internal Color[][] probeGrids;
            // And its lightmap region (null: it has none); null while no part of the light asked for them.
            internal RemeshBeauty.Lightmap[] lightmaps;
            // By LOD (-1: renderers in no LODGroup, shown with LOD0): the model's casters shown with it, in its frame.
            internal Dictionary<int, List<RemeshShadowCaster>> casters;
            internal string summary;
            // By LOD: the capture with that LOD's casters bound, made with its first shadow ray.
            internal readonly Dictionary<int, RemeshBeauty> byLod = new Dictionary<int, RemeshBeauty>();
        }

        readonly Scene scene;
        readonly IReadOnlyList<VertexPaintMesh> meshes;

        readonly object gate = new object();
        readonly Dictionary<(VertexPaintMesh mesh, VertexLightParts parts), Color[]> kept = new Dictionary<(VertexPaintMesh mesh, VertexLightParts parts), Color[]>();

        /// <summary>What the capture read, for the tab to show.</summary>
        public string Summary => scene.summary;

        /// <summary>The renderers' lightmaps are read: the Lightmap part can be asked for.</summary>
        internal bool HasLightmaps => scene.lightmaps != null;

        VertexSceneLighting(Scene scene, IReadOnlyList<VertexPaintMesh> meshes)
        {
            this.scene = scene;
            this.meshes = meshes;
        }

        /// <summary>
        /// Reads the scene's light for a model (main thread): <paramref name="renderers"/>[i] shows
        /// <paramref name="model"/>.meshes[i], whose positions are in the frame <paramref name="modelToWorld"/> maps to the
        /// world (the identity for a model read in world space); <paramref name="root"/> is the object whose renderers are
        /// the model's own. Null without a root. The lightmaps are read only where <paramref name="parts"/> hold Lightmap;
        /// one that cannot be read is left out, with a warning.
        /// </summary>
        public static VertexSceneLighting Capture(Transform root, Matrix4x4 modelToWorld, IReadOnlyList<Renderer> renderers,
            VertexPaintModel model, VertexLightParts parts)
        {
            VertexSceneLighting captured = null;
            using (var steps = CaptureSteps(root, modelToWorld, renderers, model, parts, read => captured = read))
                while (steps.MoveNext()) { /* every step at once */ }
            return captured;
        }

        /// <summary>
        /// <see cref="Capture"/> in the steps of a job or of a preview's ticks: a renderer of the scene or one of the model's
        /// at a time. <paramref name="take"/> gets the light with the last step; never without a root.
        /// </summary>
        internal static IEnumerator<bool> CaptureSteps(Transform root, Matrix4x4 modelToWorld, IReadOnlyList<Renderer> renderers,
            VertexPaintModel model, VertexLightParts parts, Action<VertexSceneLighting> take)
        {
            if (root == null || model == null || renderers == null) yield break;
            float diagonal = Mathf.Max(model.frame.size.magnitude, 1e-3f);
            var beauty = new RemeshBeauty(root.gameObject, diagonal, reflections: false, rootCasts: false, sceneCasts: false);
            yield return true;
            using (var around = beauty.SceneCasterSteps(root.gameObject, rootCasts: false))
                while (around.MoveNext()) yield return true;

            int count = model.meshes.Count;
            var layers = new int[count];
            var grids = new Color[count][];
            var lodOf = new Dictionary<Renderer, List<int>>();
            foreach (var group in root.GetComponentsInChildren<LODGroup>(true))
            {
                AddLods(group, lodOf);
                yield return true;
            }
            var meshLods = new int[count];
            for (int i = 0; i < count; i++) meshLods[i] = -1;
            int lightmapped = 0, probed = 0;
            var maps = LightmapSettings.lightmaps;
            var probeSet = LightmapSettings.lightProbes;
            bool hasProbes = probeSet != null && probeSet.count > 0;
            for (int i = 0; i < count && i < renderers.Count; i++)
            {
                yield return true;
                var renderer = renderers[i];
                if (renderer == null) continue;
                layers[i] = renderer.gameObject.layer;
                meshLods[i] = lodOf.TryGetValue(renderer, out var lods) ? lods[0] : -1;
                if (IsLightmapped(renderer, maps)) lightmapped++;
                if (hasProbes)
                {
                    LightProbes.GetInterpolatedProbe(renderer.bounds.center, renderer, out SphericalHarmonicsL2 sh);
                    grids[i] = RemeshBeauty.AmbientGrid(sh);
                    probed++;
                }
            }
            string summary = $"{lightmapped} of {count} mesh(es) lightmapped, {probed} with a light probe" +
                             (string.IsNullOrEmpty(beauty.occluderSummary) ? "" : "; " + beauty.occluderSummary);

            var own = new List<(RemeshShadowCaster caster, List<int> lods)>();
            using (var steps = OwnCasterSteps(root, modelToWorld.inverse, lodOf, own))
                while (steps.MoveNext()) yield return true;
            var captured = new VertexSceneLighting(new Scene
            {
                beauty = beauty, modelToWorld = modelToWorld, diagonal = diagonal, layers = layers, meshLods = meshLods,
                probeGrids = grids, casters = ByLod(own, meshLods), summary = summary,
            }, model.meshes);
            if ((parts & VertexLightParts.Lightmap) != 0)
                using (var steps = captured.LightmapSteps(renderers))
                    while (steps.MoveNext()) yield return true;
            take(captured);
        }

        /// <summary>
        /// Reads the lightmaps for a capture made without them (main thread, while no worker asks it for light), a renderer
        /// a step: the rest of the scene stays as it was captured.
        /// </summary>
        internal IEnumerator<bool> LightmapSteps(IReadOnlyList<Renderer> renderers)
        {
            var read = new RemeshBeauty.Lightmap[meshes.Count];
            var maps = LightmapSettings.lightmaps;
            for (int i = 0; i < read.Length && i < renderers.Count; i++)
            {
                yield return true;
                if (renderers[i] != null) read[i] = LightmapOf(renderers[i], maps);
            }
            scene.lightmaps = read;
        }

        static bool IsLightmapped(Renderer renderer, LightmapData[] maps)
            => renderer.lightmapIndex >= 0 && renderer.lightmapIndex < maps.Length && maps[renderer.lightmapIndex].lightmapColor != null;

        // The part of its lightmap a renderer lies on; null where it has none or it cannot be read.
        static RemeshBeauty.Lightmap LightmapOf(Renderer renderer, LightmapData[] maps)
        {
            if (!IsLightmapped(renderer, maps)) return null;
            var map = maps[renderer.lightmapIndex];
            try { return RemeshBeauty.ReadLightmap(map.lightmapColor, map.lightmapDir, renderer.lightmapScaleOffset); }
            catch (Exception ex)
            {
                UvtLog.Warn($"[Vertex Colors] The lightmap of '{renderer.name}' could not be read: {ex.Message}");
                return null;
            }
        }

        // Each renderer of a LODGroup with every LOD it lists it under, lowest first (a renderer shared by LOD0 and LOD1 shows
        // with both).
        static void AddLods(LODGroup group, Dictionary<Renderer, List<int>> lodOf)
        {
            if (group == null) return;
            var lods = group.GetLODs();
            for (int k = 0; k < lods.Length; k++)
                foreach (var r in lods[k].renderers)
                {
                    if (r == null) continue;
                    if (!lodOf.TryGetValue(r, out var list)) lodOf[r] = list = new List<int>();
                    if (!list.Contains(k)) list.Add(k);
                }
        }

        // The model's own shadow casters (main thread), a renderer a step, in the model's frame: the renderers under the root
        // that the scene's capture leaves out (rootCasts off), each read once with the LODs it is shown with (null: in no
        // LODGroup).
        static IEnumerator<bool> OwnCasterSteps(Transform root, Matrix4x4 worldToModel, Dictionary<Renderer, List<int>> lodOf,
            List<(RemeshShadowCaster caster, List<int> lods)> own)
        {
            var casting = new List<Renderer>();
            foreach (bool step in RemeshSource.CollectSceneShadowCasterSteps(casting, includeHigherLods: true)) yield return step;
            var shown = new Dictionary<Mesh, RemeshShadowCaster>();
            foreach (var renderer in casting)
            {
                yield return true;
                if (renderer == null || !renderer.transform.IsChildOf(root)) continue;
                var caster = RemeshShadowCaster.Read(renderer, worldToModel, shown);
                if (caster != null) own.Add((caster, lodOf.TryGetValue(renderer, out var lods) ? lods : null));
            }
        }

        // The casters shown with each LOD of the meshes and of the casters. A LOD shows with the renderers in no LODGroup (-1);
        // those show with LOD0.
        static Dictionary<int, List<RemeshShadowCaster>> ByLod(List<(RemeshShadowCaster caster, List<int> lods)> own, int[] meshLods)
        {
            var keys = new HashSet<int>(meshLods);
            foreach (var (_, lods) in own)
                if (lods != null) keys.UnionWith(lods);
                else keys.Add(-1);
            var result = new Dictionary<int, List<RemeshShadowCaster>>();
            foreach (int key in keys)
            {
                var with = new List<RemeshShadowCaster>();
                foreach (var (caster, lods) in own)
                    if (lods == null || lods.Contains(Mathf.Max(0, key))) with.Add(caster);
                if (with.Count > 0) result[key] = with;
            }
            return result;
        }

        /// <summary>
        /// The same capture for another reading of the same model (its meshes in the same order, as each variant of
        /// an export batch reads its own copies): the scene is read once for the batch, so a light changed while the
        /// batch runs does not reach the variants still to come, the shadow trees are built once, and a mesh whose vertices
        /// stand as they stood keeps the light worked out for it. Null when the model has a different mesh count.
        /// </summary>
        public VertexSceneLighting For(VertexPaintModel model)
        {
            if (!Fits(model)) return null;
            var next = new VertexSceneLighting(scene, model.meshes);
            lock (gate)
                foreach (var done in kept)
                {
                    int i = IndexOf(done.Key.mesh);
                    if (i >= 0 && IsLitAlike(meshes[i], model.meshes[i])) next.kept[(model.meshes[i], done.Key.parts)] = done.Value;
                }
            return next;
        }

        /// <summary>Whether <see cref="For"/> answers for this reading: it has as many meshes.</summary>
        internal bool Fits(VertexPaintModel model) => model != null && model.meshes.Count == meshes.Count;

        // The light at a vertex hangs on its place, its normal and its lightmap UV; the rest of it is the renderer's.
        static bool IsLitAlike(VertexPaintMesh a, VertexPaintMesh b)
            => Same(a.positions, b.positions) && Same(a.normals, b.normals) && Same(LightmapUv(a), LightmapUv(b));

        static bool Same<T>(T[] a, T[] b) where T : struct, IEquatable<T>
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (!a[i].Equals(b[i])) return false;
            return true;
        }

        static Vector2[] LightmapUv(VertexPaintMesh mesh) => mesh.uvs != null && mesh.uvs.Length > 1 ? mesh.uvs[1] : null;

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
            var lit = ShadowedFor(index >= 0 ? scene.meshLods[index] : mesh.lodIndex);
            var lightmap = index >= 0 ? scene.lightmaps?[index] : null;
            var grid = index >= 0 ? scene.probeGrids[index] : null;
            int layer = index >= 0 ? scene.layers[index] : 0;
            bool useLightmap = (parts & VertexLightParts.Lightmap) != 0 && lightmap != null;
            var lightmapUv = LightmapUv(mesh);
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
            lock (scene.byLod)
            {
                if (scene.byLod.TryGetValue(lod, out var bound)) return bound;
                bound = scene.beauty.ForSpace(scene.modelToWorld, scene.diagonal);
                if (scene.casters.TryGetValue(lod, out var own)) bound.BindShadows(new RemeshBeauty.SceneShadows(own));
                scene.byLod[lod] = bound;
                return bound;
            }
        }
    }
}
