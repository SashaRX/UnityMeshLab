// PrefabBuilderTool.WithoutLodGroup.cs — LOD Setup with no LODGroup to work on: what to select, or the
// LODGroup added to the selected model in one click, with its meshes as LOD0. And what the two save
// buttons under the tab write.
// Drawn through the shared layer (Editor/Ui, Documentation~/UI_GUIDELINES.md).

using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class PrefabBuilderTool
    {
        string IUvToolSave.SaveNote =>
            "Saves every change made to this model, in any tab, into its FBX. Runs the checks of Check before Saving first.";

        string IUvToolSave.SaveBlockedBy => "Select a model with a mesh first.";

        void DrawWithoutLodGroup()
        {
            // The mesh shown alone can still be looked at: the preview needs no levels.
            if (ctx != null && ctx.StandaloneMesh)
            {
                DrawScenePreview();
                UiSection.Gap();
            }

            var selected = ctx == null ? null : ctx.ShownRoot != null ? ctx.ShownRoot : Selection.activeGameObject;
            if (selected == null)
            {
                UiEmptyState.Draw("Nothing selected",
                    "Select a model in the Hierarchy, or one of its LOD objects. This tab arranges the levels of its LODGroup.");
                return;
            }
            if (EditorUtility.IsPersistent(selected))
            {
                UiEmptyState.Draw($"'{selected.name}' is a file of the project",
                    "Drag it from the Project window into the scene and select it there: this tab works on the object in the scene.");
                return;
            }
            int meshes = StandaloneRendererCount.Of(selected, RepaintAfterCount);
            if (meshes < 0)
            {
                UiStatus.Line(UiState.Running, $"Counting the meshes under '{selected.name}'…");
                return;
            }
            if (meshes == 0)
            {
                UiEmptyState.Draw($"No meshes under '{selected.name}'",
                    "Select a model: an object with visible meshes on it or below it.");
                return;
            }
            if (UiEmptyState.Draw($"'{selected.name}' has no LODGroup",
                    $"This tab arranges the levels of a LODGroup. Add one with {(meshes == 1 ? "its mesh" : $"its {meshes:N0} meshes")} as LOD0, " +
                    "then add levels here, or make lighter meshes for them in LOD Gen.",
                    $"Add LODGroup to '{selected.name}'",
                    $"Add a LODGroup to '{selected.name}' with every mesh below it as LOD0. One Undo step.", ctx.ModelKeptBy))
                AfterThisEvent(() => AddLodGroup(selected));
        }

        void AddLodGroup(GameObject model)
        {
            if (ctx == null || model == null) return;
            var lodGroup = LodHierarchy.CreateFromRenderers(model, 0.5f, requireRenderers: true, out int renderers);
            if (lodGroup == null) return;
            ctx.Refresh(lodGroup);
            OnRefresh();
            UvtLog.Info($"[LOD Setup] Added a LODGroup to '{model.name}' with {Count(renderers, "object", "objects")} as LOD0.");
            requestRepaint?.Invoke();
        }

        void RepaintAfterCount() => requestRepaint?.Invoke();
    }
}
