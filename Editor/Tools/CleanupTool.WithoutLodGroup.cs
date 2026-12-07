// CleanupTool.WithoutLodGroup.cs — Cleanup on a model without a LODGroup: a mesh selected
// alone, or every mesh under a selected object (UvToolContext.RefreshStandaloneHierarchy),
// all as LOD0. The mesh checks, the materials, Split / Merge, the colliders and the import
// settings work as on a LODGroup; the LOD checks of the hierarchy need one and are skipped.
// Drawn through the shared layer (Editor/Ui, Documentation~/UI_GUIDELINES.md).

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class CleanupTool
    {
        // The meshes a model without a LODGroup would take from the selection and from its parent,
        // read once per selection, not on every repaint.
        int standaloneSelectionId = -1;
        int standaloneSelectionMeshes;
        int standaloneParentMeshes;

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
            var (meshes, _) = StandaloneSelection(selected);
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
            var (meshes, parentMeshes) = StandaloneSelection(selected);
            var whole = meshes > 1 ? selected : selected.transform.parent != null ? selected.transform.parent.gameObject : null;
            int wholeMeshes = whole == selected ? meshes : parentMeshes;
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

        // The meshes a model without a LODGroup takes from the selection and from its parent.
        (int meshes, int parentMeshes) StandaloneSelection(GameObject selected)
        {
            int id = selected != null ? selected.GetInstanceID() : -1;
            if (id != standaloneSelectionId)
            {
                standaloneSelectionId = id;
                standaloneSelectionMeshes = UvToolContext.StandaloneRenderers(selected).Count;
                var parent = selected != null ? selected.transform.parent : null;
                standaloneParentMeshes = parent != null ? UvToolContext.StandaloneRenderers(parent.gameObject).Count : 0;
            }
            return (standaloneSelectionMeshes, standaloneParentMeshes);
        }
    }
}
