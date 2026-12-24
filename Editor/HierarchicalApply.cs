// HierarchicalApply.cs — Stage 6 driver: take the per-LOD Result the
// hier pipeline produced, clone the LOD meshes with the new uv2 baked
// in (BuildFinalMeshes on HierarchicalRepack), then swap the clones
// into the LODGroup's MeshFilters under one Undo group so a single
// Ctrl+Z reverts the whole apply.
//
// Mesh-mutation safety rules (per unity-undo-prefab-safety):
//   1. New Mesh() — register with Undo.RegisterCreatedObjectUndo after
//      the assignment, so Undo destroys the clone on revert.
//   2. mf.sharedMesh = clone — Undo.RecordObject(mf, …) BEFORE the
//      mutation. Never touch mf.mesh in edit mode (clones + leaks).
//   3. If MeshFilter is on a prefab instance, follow up with
//      PrefabUtility.RecordPrefabInstancePropertyModifications(mf).
//   4. Group everything via Undo.IncrementCurrentGroup +
//      CollapseUndoOperations so a single Ctrl+Z reverses the whole
//      apply.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class HierarchicalApply
    {
        const string kMenuPath = DiagnosticsMenu.Root + "Hierarchical UV2 to Selected LODGroup";

        [MenuItem(kMenuPath, false, DiagnosticsMenu.Reports + 3)]
        static void ApplyToSelectedLodGroup()
        {
            var sel = Selection.activeGameObject;
            if (sel == null)
            {
                UiDialogs.Ask("Hier UV2",
                    "Select a GameObject that's part of a LODGroup, then run the menu again.",
                    "OK");
                return;
            }
            var lg = sel.GetComponentInParent<LODGroup>();
            if (lg == null)
            {
                UiDialogs.Ask("Hier UV2",
                    $"'{sel.name}' has no LODGroup in its parent chain.",
                    "OK");
                return;
            }

            string busy = UiJob.BusyReason;
            if (busy != null)
            {
                UiDialogs.Ask("Hier UV2", busy, "OK");
                return;
            }
            // A job: the build reads the meshes and works on what it read off the main
            // thread, and the job's step waits for it a frame at a time, so the editor
            // keeps repainting and the strip's Cancel stays reachable. The meshes are
            // swapped in one step at the end, under one Undo group.
            new UiJob($"Hier UV2 ({lg.name})")
                .InSlices("Building the atlas", () => Applying(lg))
                .Start();
        }

        static IEnumerator<float> Applying(LODGroup lg)
        {
            var build = HierarchicalRepack.BuildAsync(lg, HierarchicalRepack.Options.Default);
            // The job stays until the build is over (its reload lock, its busy state): a Cancel meanwhile is passed on
            // to the build, which watches UvProgress.CancelRequested, and takes the job once the build has stopped.
            using (UiJob.HoldCancel())
            {
                while (!build.IsCompleted)
                {
                    UiJob.PassCancelOn();
                    // The build's continuations run between the editor's frames: this frame's slice ends here.
                    UiJob.RestOfFrame();
                    yield return .5f;
                }
                // A Cancel that waited: what the build made is never applied.
                if (UiJob.Current?.CancelWaiting == true)
                {
                    UvtLog.Warn(UvtLog.Category.Benchmark, $"[HierRepack] Apply cancelled on '{lg.name}' — nothing applied.");
                    yield break;
                }
            }
            Apply(lg, build);
        }

        static void Apply(LODGroup lg, System.Threading.Tasks.Task<HierarchicalRepack.Result> build)
        {
            try
            {
                if (build.IsFaulted) throw build.Exception.GetBaseException();
                if (build.IsCanceled || lg == null) return;
                // Complete here: read without a wait.
                var result = build.Result;

                // A cancelled pack makes later stages skip with warnings but no
                // error string — never apply a partial atlas to the scene.
                if (UvProgress.CancelRequested)
                {
                    UvtLog.Warn(UvtLog.Category.Benchmark,
                        $"[HierRepack] Apply cancelled on '{lg.name}' — nothing applied.");
                    return;
                }
                if (!string.IsNullOrEmpty(result.error))
                {
                    UiDialogs.Ask("Hier UV2",
                        $"Build failed on '{lg.name}':\n{result.error}",
                        "OK");
                    return;
                }

                HierarchicalRepack.BuildFinalMeshes(result);
                int applyCount = ApplyFinalMeshesToLodGroup(lg, result);

                if (applyCount == 0)
                {
                    UiDialogs.Ask("Hier UV2",
                        "No final meshes were produced for any LOD on this group.\n" +
                        "Check the Console for stage-specific warnings.",
                        "OK");
                    return;
                }

                // Stage E3 headline so the operator sees atlas quality without
                // digging through the Console (full table: stage_e_metrics.csv
                // in benchmark runs, per-LOD lines in the log).
                string e3Note = "";
                if (result.stageEMetrics != null)
                {
                    int overlapPx = 0, unplaced = 0, misaligned = 0;
                    foreach (var m in result.stageEMetrics)
                    {
                        overlapPx += m.overlapTexels;
                        unplaced += m.unplacedFaces;
                        misaligned += m.misalignedGroups;
                    }
                    e3Note = $"\nAtlas check: overlap {overlapPx} texel(s), " +
                        $"unplaced faces {unplaced}, misaligned domains {misaligned}." +
                        (unplaced > 0 || misaligned > 0
                            ? "\nWARNING: non-zero defects — see Console for per-LOD detail."
                            : "");
                }

                UvtLog.Info(UvtLog.Category.Benchmark,
                    $"[HierRepack] Applied UV2 to '{lg.name}' ({applyCount} LODs). Ctrl+Z to revert.");
                UiDialogs.Ask("Hier UV2",
                    $"Applied hierarchical UV2 to {applyCount} LOD(s) on '{lg.name}'.\n" +
                    "Use Ctrl+Z to revert." + e3Note,
                    "OK");
            }
            catch (Exception ex)
            {
                UvtLog.Error($"[HierRepack] Apply failed on '{lg.name}': {ex.Message}");
                UiDialogs.Ask("Hier UV2",
                    $"Apply failed on '{lg.name}':\n{ex.Message}",
                    "OK");
                throw;
            }
        }

        [MenuItem(kMenuPath, true)]
        static bool ApplyToSelectedLodGroupValidate()
        {
            if (!DebugUi.Enabled) return false;
            var sel = Selection.activeGameObject;
            return sel != null && sel.GetComponentInParent<LODGroup>() != null;
        }

        static bool Holds(LOD level, MeshFilter filter)
            => level.renderers != null && Array.Exists(level.renderers, r => r != null && r.gameObject == filter.gameObject);

        /// <summary>Swap each fine LOD's MeshFilter.sharedMesh for the
        /// matching <c>result.finalMeshes[li]</c>. All swaps land in one
        /// Undo group named after the LODGroup so a single Ctrl+Z reverts
        /// the apply. Returns the count of LODs actually swapped.</summary>
        internal static int ApplyFinalMeshesToLodGroup(LODGroup lg,
            HierarchicalRepack.Result result)
        {
            if (lg == null || result.finalMeshes == null) return 0;

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName($"Apply Hier UV2 ({lg.name})");

            int applied = 0;
            var levels = lg.GetLODs();
            try
            {
                for (int li = 0; li < result.finalMeshes.Length; li++)
                {
                    var clone = result.finalMeshes[li];
                    if (clone == null) continue;
                    // The renderer the UV2 was built for, not another of the same LOD.
                    var mf = result.source.lods[li].filter;
                    if (li >= levels.Length || !Holds(levels[li], mf))
                    {
                        UvtLog.Warn(UvtLog.Category.Benchmark,
                            $"[HierRepack] '{mf.name}' left LOD{li} of '{lg.name}' during the build — left as it is.");
                        UnityEngine.Object.DestroyImmediate(clone);
                        result.finalMeshes[li] = null;
                        continue;
                    }

                    // Register the new mesh first — RegisterCreatedObjectUndo
                    // attaches it to the current undo group so Ctrl+Z
                    // destroys the clone alongside reverting the MF swap.
                    Undo.RegisterCreatedObjectUndo(clone, "Apply Hier UV2 (mesh)");

                    // Snapshot the MeshFilter's state BEFORE mutation so
                    // Undo restores the original sharedMesh reference.
                    Undo.RecordObject(mf, "Apply Hier UV2 (filter)");
                    mf.sharedMesh = clone;

                    // Persist as a prefab-instance override when relevant.
                    if (PrefabUtility.IsPartOfPrefabInstance(mf))
                        PrefabUtility.RecordPrefabInstancePropertyModifications(mf);

                    applied++;
                }
            }
            finally
            {
                Undo.CollapseUndoOperations(undoGroup);
            }
            return applied;
        }
    }
}
