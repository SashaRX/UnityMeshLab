// ModelLods.cs — a model's LOD levels made by the LOD core and written into its FBX with no tab shown: what the
// Prepare chain's LOD step runs (Editor/Prepare/LodStep.cs).
//
// It is LOD Gen's own making and the hub's own save, not a second generator: an instance of the model in a
// preview scene of its own (no scene of the user's is touched), a context over it that no window shows, then
// LodPipelineOps.Run (Plan → Read → Reduce → Build → Commit) as LOD Gen's Generate job runs it, and the levels
// written into the FBX as Overwrite FBX writes them (MeshAssetOperations.SaveModelSteps), with no question asked:
// the caller chose the file.
//
// In the steps of a job's sliced stage (sliced) nothing holds the editor: the sources are read a mesh a step, the
// levels are made on a worker, the meshes are built a mesh a step, the FBX is read on a worker, and only the write
// with its import, which Unity cannot split, is one step. In one call (batch mode, a test) the same runs where it
// is called.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>What making a model's LOD levels came to.</summary>
    internal sealed class ModelLods
    {
        /// <summary>Why nothing was written, or null. The model is as it was.</summary>
        internal string refusal;
        /// <summary>The model's FBX holds the levels now.</summary>
        internal bool written;
        /// <summary>
        /// The FBX holds the levels but the import made no LOD group of them: LOD0's node did not take its _LOD0 name
        /// (the rename waits, the reason in the Console), so the levels all show until it does.
        /// </summary>
        internal bool ungrouped;
        /// <summary>The source nodes given the _LOD0 name in the file before the levels were made, also when no level was written then.</summary>
        internal readonly List<string> renamed = new List<string>();
        /// <summary>Each level made of each source mesh, with what it came to; also when nothing was written.</summary>
        internal readonly List<LodPipelineOps.LodInfo> levels = new List<LodPipelineOps.LodInfo>();

        /// <summary>The levels the LOD step makes by default: LOD Gen's own.</summary>
        internal const int DefaultCount = 2;

        /// <summary>LOD Gen's settings for <paramref name="count"/> levels from LOD1 on: its ceilings, its pixel errors, its core.</summary>
        internal static LodPipelineOps.Options Options(int count)
        {
            count = Mathf.Clamp(count, 1, 4);
            return new LodPipelineOps.Options
            {
                count = count,
                ratios = new[] { 1f / 3, 1f / 9, 1f / 27, 1f / 81 },
                pixelErrors = new[] { 1f, 1f, 1f, 1f },
                core = LodPipelineOps.CoreOptions.Default,
            };
        }

        /// <summary>
        /// Whether the model at <paramref name="modelPath"/> has LOD levels: a LOD group with more than one level, or a
        /// node named as a level after the first (<see cref="MeshNaming.LodIndex"/> above 0). <paramref name="levels"/>:
        /// how many it has (1 with none).
        /// </summary>
        internal static bool Has(string modelPath, out int levels)
        {
            levels = 1;
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            if (asset == null) return false;
            foreach (var group in asset.GetComponentsInChildren<LODGroup>(true))
                levels = Mathf.Max(levels, group.GetLODs().Length);
            foreach (var renderer in asset.GetComponentsInChildren<Renderer>(true))
                levels = Mathf.Max(levels, MeshNaming.LodIndex(renderer.name) + 1);
            return levels > 1;
        }

        /// <summary>
        /// Makes <paramref name="options"/>' levels of the model at <paramref name="modelPath"/> and writes them into its FBX,
        /// in steps that yield their progress from 0 to 1. <paramref name="sliced"/>: the steps are a job's (the levels made
        /// and the file read on workers, the editor drawing meanwhile); else they run in the call that drains them.
        /// <paramref name="over"/> hears the result at the end; where source nodes were renamed in the file first, it hears it
        /// then too, as far as it came. When the steps are stopped, what it heard last is what became of the model: nothing
        /// heard, and the model is as it was, since the levels are written in the last steps.
        /// </summary>
        internal static IEnumerator<float> Make(string modelPath, LodPipelineOps.Options options, bool sliced, Action<ModelLods> over)
        {
            var result = new ModelLods();
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            if (asset == null)
            {
                result.refusal = "the model has no hierarchy";
                over(result);
                yield break;
            }
#if !LIGHTMAP_UV_TOOL_FBX_EXPORTER
            result.refusal = "the FBX Exporter package is not installed: the file cannot be written";
            over(result);
            yield break;
#else
            string file = System.IO.Path.GetFileName(modelPath);
            // The levels are written beside their source node, which the write groups with them only under one base name
            // with _LOD<N> suffixes: a source node with none takes _LOD0 in the file first (FbxNodeRename keeps the meshes'
            // IDs and rebinds what uses the model), so the new levels are its siblings and the import groups them.
            var renames = SourceRenames(asset, out result.refusal);
            if (renames == null)
            {
                over(result);
                yield break;
            }
            if (renames.Count > 0)
            {
                FbxNodeRename.Outcome renamed = null;
                using (var renaming = FbxNodeRename.Steps(modelPath, "Naming LOD0 in " + file, () => FbxNodeRename.Apply(modelPath, renames),
                    outcome => renamed = outcome, sliced))
                    while (renaming.MoveNext())
                        if (sliced) yield return .1f * renaming.Current;
                if (renamed == null || !renamed.Done)
                {
                    result.refusal = $"its source {(renames.Count == 1 ? "node" : "nodes")} could not take the _LOD0 name the levels are grouped by: "
                        + (renamed?.refusal ?? "see the Console");
                    over(result);
                    yield break;
                }
                result.renamed.AddRange(renames.Select(change => change.name));
                over(result);
                asset = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
                if (asset == null)
                {
                    result.refusal = "the model has no hierarchy after its source nodes were renamed";
                    over(result);
                    yield break;
                }
            }
            var scene = EditorSceneManager.NewPreviewScene();
            UvToolContext context = null;
            LodPipelineOps.Run run = null;
            GameObject root = null;
            try
            {
                root = (GameObject)PrefabUtility.InstantiatePrefab(asset, scene);
                var group = Group(root, out result.refusal);
                if (group == null)
                {
                    over(result);
                    yield break;
                }
                context = new UvToolContext();
                context.Refresh(group);
                // The caller chose the file: the save overwrites it and asks nothing.
                context.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
                int start = context.SourceLodIndex + 1;
                run = LodPipelineOps.Run.Plan(context, start, options, replaceGenerated: false, out string error);
                if (run == null)
                {
                    result.refusal = error;
                    over(result);
                    yield break;
                }
                run.Quiet = true;
                using (var reading = run.Read())
                    while (reading.MoveNext())
                        if (sliced) yield return .1f + .05f * reading.Current;
                using (var reducing = OnWorkerIf(sliced, "Making the LOD levels of " + file, token =>
                {
                    run.Reduce(token, (fraction, words) => { });
                    return true;
                }, .15f))
                    while (reducing.MoveNext()) yield return reducing.Current;
                using (var building = run.Build())
                    while (building.MoveNext())
                        if (sliced) yield return .5f + .1f * building.Current;
                var committed = run.Commit(null, ownProgress: false);
                result.levels.AddRange(committed.perLod);
                if (!committed.ok)
                {
                    result.refusal = committed.error ?? "the levels could not be added to the model";
                    over(result);
                    yield break;
                }
                if (sliced) yield return .6f;
                IReadOnlyList<string> saved = Array.Empty<string>();
                using (var saving = context.Assets.SaveModelSteps(sliced, files => saved = files))
                    while (saving.MoveNext())
                        if (sliced) yield return .6f + .4f * saving.Current;
                result.written = saved.Any(path => string.Equals(path, modelPath, StringComparison.OrdinalIgnoreCase));
                if (!result.written) result.refusal = "the FBX was not written (see the Console)";
                else
                {
                    var imported = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
                    result.ungrouped = imported != null && imported.GetComponentsInChildren<LODGroup>(true).Length == 0;
                }
                over(result);
            }
            finally
            {
                run?.DropBuilt();
                if (context != null)
                {
                    // The levels and their meshes are the instance's: no Undo of the user's should step back into them.
                    foreach (var mesh in context.GeneratedLodMeshes.Values.Where(mesh => mesh != null))
                    {
                        Undo.ClearUndo(mesh);
                        UnityEngine.Object.DestroyImmediate(mesh);
                    }
                    context.GeneratedLodMeshes.Clear();
                    context.GeneratedLodObjects.Clear();
                }
                if (root != null)
                    foreach (var part in root.GetComponentsInChildren<Transform>(true))
                    {
                        Undo.ClearUndo(part.gameObject);
                        foreach (var component in part.GetComponents<Component>()) if (component != null) Undo.ClearUndo(component);
                    }
                EditorSceneManager.ClosePreviewScene(scene);
            }
#endif
        }

        /// <summary>
        /// Why levels cannot be made of the model at <paramref name="modelPath"/>, as far as its hierarchy tells before the
        /// making starts; null when nothing speaks against it. <paramref name="rootMeshGetsNode"/>: Preserve Hierarchy is
        /// turned on before the making, so a mesh on the model's root is none by then.
        /// </summary>
        internal static string Refusal(string modelPath, bool rootMeshGetsNode = false)
        {
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            if (asset == null) return null;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (SourceRenames(asset, out string named, rootMeshGetsNode) == null) return named;
#endif
            Sources(asset, out _, out string refusal, "levels");
            return refusal;
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        /// <summary>
        /// The renames the model's source nodes need before levels can be written beside them: each mesh node the levels are
        /// made of whose name has no LOD suffix takes "_LOD0", as LOD Gen names it in the scene. Null with
        /// <paramref name="refusal"/> when a mesh is on the model's root (the root stands for the file: no node to rename, no
        /// sibling to write), or when a source is named as another level than LOD0.
        /// </summary>
        internal static List<FbxNodeRename.Change> SourceRenames(GameObject asset, out string refusal, bool rootMeshGetsNode = false)
        {
            refusal = null;
            var renames = new List<FbxNodeRename.Change>();
            var root = asset.transform;
            foreach (var filter in asset.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null || MeshNaming.IsCollision(filter.name) || filter.GetComponent<MeshRenderer>() == null) continue;
                if (filter.transform == root)
                {
                    if (rootMeshGetsNode) continue;
                    refusal = $"its mesh is on the model's root ('{asset.name}'), which stands for the file: levels are written beside a node under it. Turn on Preserve Hierarchy in the FBX's import settings, which makes the mesh a node of its own";
                    return null;
                }
                int level = MeshNaming.LodIndex(filter.name);
                if (level == 0) continue;
                if (level > 0)
                {
                    refusal = $"'{filter.name}' is named as LOD{level} while the model has no LOD group";
                    return null;
                }
                renames.Add(new FbxNodeRename.Change(CollisionHierarchyAnalyzer.RelativePath(root, filter.transform), MeshNaming.LodName(filter.name, 0)));
            }
            return renames;
        }
#endif

        // Work off the main thread where the steps are a job's (the job waits for it, the editor drawing meanwhile), in
        // the call that drains them else.
        static IEnumerator<float> OnWorkerIf(bool sliced, string phase, Func<System.Threading.CancellationToken, bool> work, float progress)
        {
            if (!sliced)
            {
                work(System.Threading.CancellationToken.None);
                yield break;
            }
            using var waiting = UiJob.Wait(phase, work, _ => { }, progress);
            while (waiting.MoveNext()) yield return waiting.Current;
        }

        /// <summary>
        /// The LOD group the levels are made in, on the instance alone. A model with none: one made here of every mesh
        /// that is no collision mesh, as its one level. A model with one level in one group: that group. Anything else
        /// (several groups, a mesh the one group leaves out) is refused with the reason: a model with levels is left as it is.
        /// </summary>
        internal static LODGroup Group(GameObject root, out string refusal, string what = "levels")
        {
            var own = Sources(root, out var meshes, out refusal, what);
            if (refusal != null || own != null) return own;
            var made = root.AddComponent<LODGroup>();
            made.SetLODs(new[] { new LOD(.01f, meshes.ToArray()) });
            return made;
        }

        // What the levels are made of, changing nothing: the meshes, and the one LOD group that holds them (null: there is
        // none yet), or the refusal.
        static LODGroup Sources(GameObject root, out List<Renderer> meshes, out string refusal, string what)
        {
            refusal = null;
            meshes = root.GetComponentsInChildren<MeshFilter>(true)
                .Where(filter => filter.sharedMesh != null && !MeshNaming.IsCollision(filter.name))
                .Select(filter => filter.GetComponent<MeshRenderer>()).Where(renderer => renderer != null)
                .Cast<Renderer>().ToList();
            if (meshes.Count == 0)
            {
                refusal = $"the model has no mesh to make {what} of";
                return null;
            }
            var groups = root.GetComponentsInChildren<LODGroup>(true);
            if (groups.Length == 0) return null;
            if (groups.Length > 1)
            {
                refusal = $"the model has {groups.Length} LOD groups; a batch makes {what} of a model with one or none";
                return null;
            }
            var own = groups[0];
            var levels = own.GetLODs();
            var held = new HashSet<Renderer>(levels.SelectMany(level => level.renderers ?? Array.Empty<Renderer>()).Where(renderer => renderer != null));
            var leftOut = meshes.FirstOrDefault(renderer => !held.Contains(renderer));
            if (leftOut != null)
            {
                refusal = $"the model's LOD group ('{own.name}') does not hold '{leftOut.name}'; a batch makes {what} of a model whose meshes its one LOD group holds";
                return null;
            }
            return own;
        }
    }
}
