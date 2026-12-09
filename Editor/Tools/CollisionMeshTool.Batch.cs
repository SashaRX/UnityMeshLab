// CollisionMeshTool.Batch.cs — a model's collision made by a plan with no tab shown: what the Prepare
// chain's Collision step runs (Editor/Prepare/CollisionStep.cs).
//
// It is the tab's own making and the tab's own save, not a second generator: an instance of the model in a
// preview scene of its own (no scene of the user's is touched), a tool over it that no window shows, then
// PartSources → ReadParts → BuildParts → MakeParts as Generate's job runs them, and the sidecars staged and
// written as Overwrite FBX writes them, with no question asked (the caller chose the file). The parts go
// through the same cache as the tab's (CollisionPartCache), so a model the tab or a preview already built
// is not built again.
//
// In the steps of a job's sliced stage (sliced) nothing holds the editor: the meshes are read a mesh a step,
// the parts are built on a worker, the FBX is read on a worker, and only the write with its import, which
// Unity cannot split, is one step. In one call (batch mode, a test) the same runs where it is called.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class CollisionMeshTool
    {
        // The making as a Prepare step asks for it (a step never names a tab).
        [InitializeOnLoadMethod]
        static void GiveTheMaking() => ModelCollision.Make = MakeForModel;

        /// <summary>
        /// Makes the collision of the model at <paramref name="modelPath"/> by <paramref name="plan"/> and writes it
        /// into the model's FBX, in steps that yield their progress from 0 to 1. <paramref name="sliced"/>: the steps
        /// are a job's (the build and the file's read on workers, the editor drawing meanwhile); else they run in the
        /// call that drains them. <paramref name="over"/> hears the result; it is not called when the steps are
        /// stopped first, and the model is then as it was: its file is written in the last step.
        /// </summary>
        internal static IEnumerator<float> MakeForModel(string modelPath, CollisionPlan.Model plan, bool sliced, Action<ModelCollision> over)
        {
            var result = new ModelCollision();
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            if (asset == null)
            {
                result.refusal = "the model has no hierarchy";
                over(result);
                yield break;
            }
            string file = System.IO.Path.GetFileName(modelPath);
            var scene = EditorSceneManager.NewPreviewScene();
            CollisionMeshTool tool = null;
            var made = new List<Mesh>();
            bool taken = false;
            try
            {
                var root = (GameObject)PrefabUtility.InstantiatePrefab(asset, scene);
                var lods = ModelLods(root);
                if (lods == null)
                {
                    result.refusal = "the model has no mesh to make a collider of";
                    over(result);
                    yield break;
                }
                var context = new UvToolContext();
                context.Refresh(lods);
                // The caller chose the file: the save overwrites it and asks nothing.
                context.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
                tool = new CollisionMeshTool { ctx = context, mode = CollisionMode.Parts, plan = plan, livePreview = false };

                var sources = tool.PartSources(out float modelSize);
                var target = plan.target;
                string planned = JsonUtility.ToJson(plan);
                // The worker reads the plan for the elements it finds: a copy, as in Generate's job.
                var plannedCopy = JsonUtility.FromJson<CollisionPlan.Model>(planned);
                bool wrap = WrapAvailable;
                using (var reading = ReadParts(sources))
                    while (reading.MoveNext())
                        if (sliced) yield return .1f * reading.Current;

                CollisionBudget.Result budget = null;
                if (sliced)
                {
                    using var building = UiJob.Wait("Building the collision of " + file,
                        token => BuildParts(sources, plannedCopy, target, modelSize, wrap, new UiJobWorker(token)), built => budget = built, .1f);
                    while (building.MoveNext()) yield return building.Current;
                }
                else budget = BuildParts(sources, plannedCopy, target, modelSize, wrap, new UiJobWorker(CancellationToken.None));

                var infos = new List<GeneratedCollisionInfo>();
                using (var making = MakeParts(sources, made, infos, new List<Shown>()))
                    while (making.MoveNext())
                        if (sliced) yield return .7f + .1f * making.Current;
                tool.Finish(UiJobOutcome.Done, null, CollisionMode.Simplified, made, infos, sources);
                taken = true;
                tool.RememberParts(sources, planned, modelSize);
                tool.modelBudget = budget;
                result.parts.AddRange(sources.Select(source => source.node));
                result.budget = budget;
                result.colliders = tool.generatedMeshes.Count;
                result.triangles = tool.lastResults.Sum(info => info.resultTriCount);
                if (tool.generatedMeshes.Count == 0)
                {
                    result.refusal = "the plan makes no collider of this model";
                    over(result);
                    yield break;
                }

                if (!tool.TryStartSidecars(out var prepared))
                {
                    result.refusal = "the colliders could not be matched to the nodes of the model's file (see the Console)";
                    over(result);
                    yield break;
                }
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
                // How the file itself names the source nodes: the FBX SDK reads the whole file.
                if (sliced)
                {
                    using var read = UiJob.Wait("Reading " + file, token =>
                    {
                        foreach (var sidecar in prepared)
                        {
                            token.ThrowIfCancellationRequested();
                            ReadDocumentPaths(sidecar);
                        }
                        return true;
                    }, _ => { }, .8f);
                    while (read.MoveNext()) yield return read.Current;
                }
                else
                    foreach (var sidecar in prepared) ReadDocumentPaths(sidecar);
#endif
                if (sliced) yield return .9f;
                var staged = tool.Stage(prepared);
                if (staged == null)
                {
                    result.refusal = "the model's file refused the collision (see the Console)";
                    over(result);
                    yield break;
                }
                try
                {
                    // One step: the FBX written whole and imported, which Unity does not split.
                    result.written = context.Assets.ExportCollisionEntries(context.MeshEntries, staged, true, insideJob: true).Count > 0;
                }
                finally
                {
                    foreach (var data in staged.Values)
                        if (data != null) UnityEngine.Object.DestroyImmediate(data);
                }
                if (!result.written) result.refusal = "the FBX was not written (see the Console)";
                over(result);
            }
            finally
            {
                if (!taken)
                    foreach (var mesh in made)
                        if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
                tool?.DestroyGeneratedMeshes();
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        // The LODGroup the model's meshes are read through: its own (Unity's import makes one of nodes named
        // _LOD{N}), else one made here on the instance alone, of every mesh that is no collision mesh as its one
        // level. Null for a model with no such mesh.
        static LODGroup ModelLods(GameObject root)
        {
            var own = root.GetComponentInChildren<LODGroup>(true);
            if (own != null) return own;
            var renderers = new List<Renderer>();
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                var renderer = filter.GetComponent<MeshRenderer>();
                if (renderer != null && filter.sharedMesh != null && !MeshNaming.IsCollision(filter.name)) renderers.Add(renderer);
            }
            if (renderers.Count == 0) return null;
            var lods = root.AddComponent<LODGroup>();
            lods.SetLODs(new[] { new LOD(.01f, renderers.ToArray()) });
            return lods;
        }
    }
}
