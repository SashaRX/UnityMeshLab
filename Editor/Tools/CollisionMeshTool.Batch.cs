// CollisionMeshTool.Batch.cs — a model's collision made by a plan with no tab shown: what the Prepare
// chain's Collision step runs (Editor/Prepare/CollisionStep.cs).
//
// It is the tab's own making and the tab's own save, not a second generator: an instance of the model in a
// preview scene of its own (no scene of the user's is touched), a tool over it that no window shows, then
// PartSources → ReadParts → BuildParts → MakeParts as Generate's job runs them (or One Surface, where the plan says so), and the sidecars staged and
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
                var lods = ModelLods(root, out result.refusal);
                if (lods == null)
                {
                    over(result);
                    yield break;
                }
                var context = new UvToolContext();
                context.Refresh(lods);
                // The caller chose the file: the save overwrites it and asks nothing.
                context.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
                tool = new CollisionMeshTool { ctx = context, mode = CollisionMode.Parts, plan = plan, livePreview = false };

                string planned = JsonUtility.ToJson(plan);
                bool surface = CollisionPlan.IsSurface(plan);
                float modelSize = 0f;
                List<Source> sources;
                if (surface)
                {
                    tool.TakeSurface();
                    sources = tool.SourceMeshes();
                    tool.MakeEachItsPart(sources);
                }
                else sources = tool.PartSources(out modelSize);
                using (var reading = surface ? ReadSources(sources) : ReadParts(sources))
                    while (reading.MoveNext())
                        if (sliced) yield return .1f * reading.Current;

                var target = plan.target;
                // The worker reads the plan for the elements it finds: a copy, as in Generate's job.
                var plannedCopy = JsonUtility.FromJson<CollisionPlan.Model>(planned);
                var simplified = tool.SimplifiedSettings();
                bool wrap = WrapAvailable;
                CollisionBudget.Result Build(CancellationToken token)
                {
                    if (!surface) return BuildParts(sources, plannedCopy, target, modelSize, wrap, new UiJobWorker(token));
                    SimplifyAll(sources, simplified, new UiJobWorker(token));
                    return null;
                }
                using (var building = OnWorkerIf(sliced, "Building the collision of " + file, Build, built => result.budget = built, .1f))
                    while (building.MoveNext()) yield return building.Current;

                var infos = new List<GeneratedCollisionInfo>();
                using (var making = surface ? MakeSimplified(sources, made, infos) : MakeParts(sources, made, infos, new List<Shown>()))
                    while (making.MoveNext())
                        if (sliced) yield return .7f + .1f * making.Current;
                tool.Finish(UiJobOutcome.Done, null, CollisionMode.Simplified, made, infos, sources);
                taken = true;
                if (surface)
                {
                    tool.RememberHandMade(sources);
                    tool.RememberOtherLevels(sources);
                    tool.madeWay = planned;
                }
                else
                {
                    tool.RememberParts(sources, planned, modelSize);
                    tool.modelBudget = result.budget;
                }
                result.parts.AddRange(sources.Select(source => source.node));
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
                using (var read = OnWorkerIf(sliced, "Reading " + file, token =>
                {
                    foreach (var sidecar in prepared)
                    {
                        token.ThrowIfCancellationRequested();
                        ReadDocumentPaths(sidecar);
                    }
                    return true;
                }, _ => { }, .8f))
                    while (read.MoveNext()) yield return read.Current;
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
                    context.Assets.ExportCollisionEntries(context.MeshEntries, staged, true, insideJob: true);
                    // Also a file written without an import setting it needs holds the collision: the Console names the setting.
                    result.written = Done(context.Assets.LastToolSave).Count > 0;
                }
                finally { DestroyAll(staged.Values); }
                if (!result.written) result.refusal = "the FBX was not written (see the Console)";
                over(result);
            }
            finally
            {
                if (!taken) DestroyAll(made);
                tool?.DestroyGeneratedMeshes();
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        // Work off the main thread where the steps are a job's (the job waits for it, the editor drawing
        // meanwhile), in the call that drains them else.
        static IEnumerator<float> OnWorkerIf<T>(bool sliced, string phase, Func<CancellationToken, T> work, Action<T> take, float progress)
        {
            if (!sliced)
            {
                take(work(CancellationToken.None));
                yield break;
            }
            using var waiting = UiJob.Wait(phase, work, take, progress);
            while (waiting.MoveNext()) yield return waiting.Current;
        }

        static void DestroyAll(IEnumerable<UnityEngine.Object> objects)
        {
            foreach (var one in objects.Where(o => o != null)) UnityEngine.Object.DestroyImmediate(one);
        }

        // The LODGroup the model's meshes are read through, on the instance alone. A model with none: one made
        // here of every mesh that is no collision mesh, as its one level. A model with one (Unity's import makes
        // it of the nodes named _LOD{N}): its own, and a mesh it leaves out, which is drawn at every level, read
        // with its first one. What would give a collider of a part of the model only is refused with the reason
        // (several groups, a left-out mesh that is not under the group's node: a part is named by its path
        // under that node), since the step leaves a model that has collision as it is from then on.
        internal static LODGroup ModelLods(GameObject root, out string refusal)
        {
            refusal = null;
            var meshes = root.GetComponentsInChildren<MeshFilter>(true)
                .Where(filter => filter.sharedMesh != null && !MeshNaming.IsCollision(filter.name))
                .Select(filter => filter.GetComponent<MeshRenderer>()).Where(renderer => renderer != null)
                .Cast<Renderer>().ToList();
            if (meshes.Count == 0)
            {
                refusal = "the model has no mesh to make a collider of";
                return null;
            }
            var groups = root.GetComponentsInChildren<LODGroup>(true);
            if (groups.Length == 0)
            {
                var made = root.AddComponent<LODGroup>();
                made.SetLODs(new[] { new LOD(.01f, meshes.ToArray()) });
                return made;
            }
            if (groups.Length > 1)
            {
                refusal = $"the model has {groups.Length} LOD groups; a batch makes the collision of a model with one or none";
                return null;
            }
            var own = groups[0];
            var levels = own.GetLODs();
            var held = new HashSet<Renderer>(levels.SelectMany(level => level.renderers ?? Array.Empty<Renderer>()).Where(renderer => renderer != null));
            var leftOut = meshes.Where(renderer => !held.Contains(renderer)).ToList();
            if (leftOut.Count == 0) return own;
            var apart = leftOut.FirstOrDefault(renderer => !renderer.transform.IsChildOf(own.transform));
            if (apart != null)
            {
                refusal = $"the model's LOD group ('{own.name}') does not hold '{apart.name}', which is not under it; a batch makes the collision of a model whose meshes are under its one LOD group";
                return null;
            }
            if (levels.Length == 0) levels = new[] { new LOD(.01f, Array.Empty<Renderer>()) };
            levels[0].renderers = (levels[0].renderers ?? Array.Empty<Renderer>()).Concat(leftOut).ToArray();
            own.SetLODs(levels);
            return own;
        }
    }
}
