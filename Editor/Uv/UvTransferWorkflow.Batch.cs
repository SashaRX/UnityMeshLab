// UvTransferWorkflow.Batch.cs — a model's lightmap UV made with no tab shown: what the Prepare chain's UV2 step runs
// (Editor/Prepare/Uv2Step.cs).
//
// It is UV2 Transfer's own full pipeline (Make Lightmap UVs) and its own save into the FBX, not a second packer: an instance of the model in a
// preview scene of its own (no scene of the user's is touched), a workflow over it that no window shows, with the
// settings saved with the model when it has them (else the tab's defaults), then the pipeline (analyze, weld,
// symmetry, repack of the source LOD, transfer to the other levels, the auto-tune's tries) and MeshAssetOperations.ApplyUv2Steps,
// which stores the new UV2 for the model's import and reimports it.
//
// In the steps of a job (sliced) the pipeline runs as the tab's Run Full Pipeline runs it: its packs and transfers
// on workers, the editor drawing between them, the steps of it that Unity's meshes need on the main thread as they
// are in the tab, Apply's two imports a step each. In one call (batch mode) the same runs where it is called.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SashaRX.MeshLab
{
    public partial class UvTransferWorkflow
    {
        /// <summary>
        /// Makes the lightmap UV of the model at <paramref name="modelPath"/> by UV2 Transfer's Full Pipeline and applies
        /// it, in steps that yield their progress from 0 to 1. <paramref name="sliced"/>: the steps are a job's (the
        /// pipeline awaited between frames); else they run in the call that drains them. <paramref name="over"/> hears the
        /// result; it is not called when the steps are stopped first, and the model is then as it was: Apply is the last step.
        /// </summary>
        internal static IEnumerator<float> MakeForModel(string modelPath, bool sliced, Action<ModelUv2> over)
        {
            var result = new ModelUv2();
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            if (asset == null)
            {
                result.refusal = "the model has no hierarchy";
                over(result);
                yield break;
            }
            var scene = EditorSceneManager.NewPreviewScene();
            GameObject root = null;
            UvToolContext context = null;
            // The entries a refresh replaces (Apply's own does, to show the model as imported): their meshes go with the instance.
            var replaced = new List<MeshEntry>();
            bool locked = false;
            IReadOnlyCollection<string> tried = Array.Empty<string>();
            System.Threading.Tasks.Task<bool> run = null;
            UvTransferWorkflow workflow = null;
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
                var held = context;
                context.BeforeRefresh += () => replaced.AddRange(held.MeshEntries);
                workflow = new UvTransferWorkflow { ctx = context };
                workflow.UpdateSelectedSidecar();
                workflow.TryLoadSettingsFromSidecar();

                // The pipeline awaits its packs on workers and holds meshes it has not handed over: no script reload under it.
                EditorApplication.LockReloadAssemblies();
                locked = true;
                run = workflow.ExecFullPipelineImpl("Prepare", useAsync: sliced);
                // Called in one call (batch mode) the pipeline ran in it: nothing would run its continuations between frames.
                if (!sliced && !run.IsCompleted) throw new InvalidOperationException("The pipeline did not finish in the call that ran it.");
                // The job stays until the pipeline has stopped (its reload lock, its busy state): a Cancel meanwhile is
                // passed on to the pipeline, which watches UvProgress.CancelRequested, and takes the job after it. Ended
                // first, the job would clear the request with its own operation, and the pipeline would run to its end.
                bool stopped;
                using (UiJob.HoldCancel())
                {
                    while (!run.IsCompleted)
                    {
                        UiJob.PassCancelOn();
                        // The pipeline's continuations run between the editor's frames: this frame's slice ends here.
                        UiJob.RestOfFrame();
                        yield return .5f;
                    }
                    stopped = UiJob.Current?.CancelWaiting == true;
                }
                // Complete here: its result, or its own error, is read without a wait.
                if (run.IsFaulted) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(run.Exception.GetBaseException()).Throw();
                // A Cancel that came as the pipeline ended: what it made is not applied.
                bool completed = !stopped && !run.IsCanceled && run.Result;
                EditorApplication.UnlockReloadAssemblies();
                locked = false;
                if (!completed)
                {
                    result.refusal = stopped || workflow.fullPipelineCancelled ? "the pipeline was cancelled" : "the pipeline did not complete (see the Console)";
                    over(result);
                    yield break;
                }
                var included = context.MeshEntries.Where(entry => entry != null && entry.include).ToList();
                result.repacked = included.Count(entry => entry.repackedMesh != null);
                result.transferred = included.Count(entry => entry.repackedMesh == null && entry.transferredMesh != null);
                var totals = GetTransferTotals(included);
                result.shellsRejected = totals.rejected;
                result.overlapsFixed = totals.overlaps;
                if (!CanApplyUv2(context.HasRepack, context.HasTransfer))
                {
                    result.refusal = "the pipeline made no UV2 to apply (see the Console)";
                    over(result);
                    yield break;
                }
                if (sliced) yield return .9f;
                // The new UV2 stored for the import and the model reimported, each import one step: Unity does not split it.
                // With the sidecars off it is on the model as one tried in the tab: kept through a restart of the editor,
                // named in the tab, and gone with the next import.
                Func<IReadOnlyCollection<string>, IDisposable> trying = null;
                if (!ModelUv2.Kept)
                    trying = files =>
                    {
                        tried = files;
                        return UvTransferTriedImports.Begin(files);
                    };
                bool previewApplied = false;
                using (var apply = context.Assets.ApplyUv2Steps(trying, path => previewApplied |= path == modelPath))
                    while (apply.MoveNext())
                        if (sliced) yield return .9f + .1f * apply.Current;
                result.applied = ModelUv2.Kept ? ModelUv2.Has(modelPath) : previewApplied;
                if (!result.applied) result.refusal = "the new UV2 could not be stored (see the Console)";
                over(result);
            }
            finally
            {
                // Stopped or failed before a UV2 was on the model.
                UvTransferTriedImports.Forget(tried.Where(path => UvTransferTriedImports.Entries(path).Count == 0));
                void Release()
                {
                    if (locked) EditorApplication.UnlockReloadAssemblies();
                    ReleaseInstance(context, replaced, root, scene);
                }
                if (run != null && !run.IsCompleted)
                {
                    // Stopped while the pipeline runs by what is no Cancel (an error, the job's watchdog): it is asked to
                    // stop, and what it works on goes once it has.
                    UvProgress.RequestCancel();
                    run.ContinueWith(_ => Release(), System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
                }
                else Release();
            }
        }

        // The instance's working meshes (of its entries now and of those a refresh replaced), its Undo records and its
        // preview scene.
        static void ReleaseInstance(UvToolContext context, List<MeshEntry> replaced, GameObject root, UnityEngine.SceneManagement.Scene scene)
        {
            var entries = context != null ? replaced.Concat(context.MeshEntries) : replaced;
            foreach (var entry in entries.Where(entry => entry != null).Distinct())
            {
                Destroy(entry.repackedMesh);
                Destroy(entry.transferredMesh);
                if (entry.originalMesh != null && entry.originalMesh != entry.fbxMesh && entry.originalMesh != entry.sceneEditMesh)
                    Destroy(entry.originalMesh);
            }
            ModelInstance.ClearUndo(root);
            EditorSceneManager.ClosePreviewScene(scene);
        }

        static void Destroy(Mesh mesh)
        {
            if (mesh != null && !EditorUtility.IsPersistent(mesh)) UnityEngine.Object.DestroyImmediate(mesh);
        }

        /// <summary>
        /// The LOD group the model is read through, on the instance alone: its own, or one made here of every mesh that is
        /// no collision mesh, as its one level (the source LOD takes a new UV2 and there is nothing to transfer). Several
        /// groups, or a mesh the one group leaves out, are refused with the reason.
        /// </summary>
        internal static LODGroup Group(GameObject root, out string refusal) => ModelLods.Group(root, out refusal, "a lightmap UV");
    }
}
