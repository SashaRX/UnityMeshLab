// CleanupTool.WithoutLodGroup.cs — Cleanup on a model without a LODGroup: a mesh selected
// alone, or every mesh under a selected object (UvToolContext.RefreshStandaloneHierarchy),
// all as LOD0. The mesh checks, the materials, Split / Merge, the colliders and the import
// settings work as on a LODGroup; the LOD checks of the hierarchy need one and are skipped.
// Drawn through the shared layer (Editor/Ui, Documentation~/Dev/UI_GUIDELINES.md).

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class CleanupTool
    {
        /// <summary>
        /// The model the tab works on: the LODGroup's object, or without one the object whose meshes
        /// it shows (the mesh itself when one is shown alone); null when nothing is shown.
        /// </summary>
        Transform ModelRoot
        {
            get
            {
                if (ctx == null) return null;
                if (ctx.LodGroup != null) return ctx.LodGroup.transform;
                if (!ctx.StandaloneMesh) return null;
                if (ctx.StandaloneRoot != null) return ctx.StandaloneRoot.transform;
                var shown = ctx.MeshEntries.Find(e => e?.renderer != null);
                return shown != null ? shown.renderer.transform : null;
            }
        }

        bool HasModel => ModelRoot != null;

        // Nothing shown: the selection's meshes can be taken as they are, or a LODGroup added first.
        void DrawNoModel(GameObject selected)
        {
            if (selected == null)
            {
                UiEmptyState.Draw("Nothing selected",
                    "Select a model or a mesh in the Hierarchy. Cleanup works on a LODGroup and on meshes without one.");
                return;
            }
            int meshes = StandaloneRendererCount.Of(selected, RepaintAfterCount);
            if (meshes < 0)
            {
                UiStatus.Line(UiState.Running, "Counting the meshes under '" + selected.name + "'…");
                return;
            }
            if (meshes == 0)
            {
                UiEmptyState.Draw("No meshes under '" + selected.name + "'",
                    "Select a model or a mesh: an active renderer with a mesh, outside a LODGroup and not a collision mesh.");
                return;
            }
            if (UiEmptyState.Draw("'" + selected.name + "' has no LODGroup",
                    "Cleanup checks its " + MeshCount(meshes) + " as they are, all as LOD0. The LOD checks of the hierarchy need a LODGroup.",
                    "Clean Up " + MeshCount(meshes), TakeWithoutLodGroupTooltip(selected)))
                TakeWithoutLodGroup(selected);
            DrawAddLodGroup(selected);
        }

        // A model without a LODGroup shown: what it holds, and the way to a LODGroup or to the whole model.
        void DrawWithoutLodGroup()
        {
            var root = ctx.StandaloneRoot;
            var model = ModelRoot;
            UiStatus.Line(UiState.Ok, "Without LODGroup: '" + model.name + "', " + MeshCount(ctx.MeshEntries.Count) + " as LOD0",
                "The mesh checks, the materials, Split / Merge, the colliders and the import settings work on these meshes. " +
                "The LOD checks of the hierarchy need a LODGroup and are skipped.");
            var selected = Selection.activeGameObject;
            if (root != null)
            {
                if (selected == root) DrawAddLodGroup(root);
                return;
            }
            // One mesh shown: a LODGroup on it, or the meshes of the model it belongs to, the selection's or its parent's.
            if (selected == null) return;
            if (ctx.ShowsStandalone(selected)) DrawAddLodGroup(selected);
            var (whole, wholeMeshes) = StandaloneSelection(selected);
            // Still counted: which of the two the button would take, or how many it would take, is not known yet.
            if (wholeMeshes < 0) return;
            if (whole != null && wholeMeshes > 1
                && UiActions.Button("All " + wholeMeshes + " Meshes Under '" + whole.name + "'", TakeWithoutLodGroupTooltip(whole)))
                TakeWithoutLodGroup(whole);
        }

        void DrawAddLodGroup(GameObject selected)
        {
            if (selected.GetComponent<LODGroup>() != null) return;
            if (!UiActions.Button("Add LODGroup to '" + selected.name + "'",
                    "Add a LODGroup to '" + selected.name + "' with every renderer below it as LOD0; the LOD checks of the hierarchy then run too."))
                return;
            // Every renderer below the root becomes LOD0.
            var lodGroup = LodHierarchy.CreateFromRenderers(selected, 0.5f, requireRenderers: false, out int rendererCount);
            ctx.Refresh(lodGroup);
            OnRefresh();
            requestRepaint?.Invoke();
            UvtLog.Info($"Added LODGroup to {selected.name} with {rendererCount} renderer(s)");
            GUIUtility.ExitGUI();
        }

        static string MeshCount(int meshes) => meshes + " mesh" + (meshes == 1 ? "" : "es");

        static string TakeWithoutLodGroupTooltip(GameObject selected) =>
            "Take every active mesh under '" + selected.name + "' outside a LODGroup, collision meshes left out, " +
            "as one model without LODs, and clean it up as it is.";

        void TakeWithoutLodGroup(GameObject selected)
        {
            ctx.RefreshStandaloneHierarchy(selected);
            UvtLog.Info($"[Cleanup] '{selected.name}' without a LODGroup: {MeshCount(ctx.MeshEntries.Count)}.");
            OnRefresh();
            requestRepaint?.Invoke();
            GUIUtility.ExitGUI();
        }

        // What a model without a LODGroup would take: the selection when it holds more than one mesh, else its parent,
        // with the meshes it holds; -1 while either is counted (StandaloneRendererCount, a few objects a tick: a level's
        // root took 140–310 ms of a frame). The parent is counted only when the selection holds one mesh or none.
        (GameObject whole, int meshes) StandaloneSelection(GameObject selected)
        {
            int meshes = StandaloneRendererCount.Of(selected, RepaintAfterCount);
            if (meshes < 0 || meshes > 1) return (selected, meshes);
            var parent = selected.transform.parent;
            return parent == null ? (null, 0) : (parent.gameObject, StandaloneRendererCount.Of(parent.gameObject, RepaintAfterCount));
        }

        void RepaintAfterCount() => requestRepaint?.Invoke();
    }
}
