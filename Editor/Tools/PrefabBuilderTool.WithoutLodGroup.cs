// PrefabBuilderTool.WithoutLodGroup.cs — LOD Setup with no LODGroup to work on: what to select, or the
// LODGroup added to the selected model in one click, its meshes at the levels their names say. And what
// the two save buttons under the tab write.
// Drawn through the shared layer (Editor/Ui, Documentation~/Dev/UI_GUIDELINES.md).

using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class PrefabBuilderTool
    {
        string IUvToolSave.SaveNote =>
            "Saves what is on this model's meshes into its FBX. A result another tab still holds is saved from that tab. " +
            "Names, levels and distances stay in the scene or the prefab. Missing meshes and materials are checked first: they stop the save.";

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
            if (meshes == 0 && StandaloneRendererCount.SkinnedOf(selected) > 0)
            {
                UiEmptyState.Draw($"'{selected.name}' has only skinned meshes",
                    "They move with bones: Add LODGroup in this tab takes meshes without bones. Create LODGroup in LOD Gen takes skinned ones too. " +
                    "Collision meshes and the meshes of a LODGroup below it do not count here.");
                return;
            }
            if (meshes == 0)
            {
                UiEmptyState.Draw($"No meshes under '{selected.name}'",
                    "Select a model: an object with visible meshes on it or below it.");
                return;
            }
            if (UiEmptyState.Draw($"'{selected.name}' has no LODGroup",
                    "This tab arranges the levels of a LODGroup. Add one: " +
                    (meshes == 1 ? "its mesh becomes LOD0, and LODs of it that are switched off go to their levels. "
                        : $"of its {UiNumber.Count(meshes)} meshes those named _LOD{{N}} go to LOD N, their switched-off LODs with them; without such names all go to LOD0. ") +
                    "Then add levels here, or make lighter meshes for them in LOD Gen.",
                    $"Add LODGroup to '{selected.name}'", AddLodGroupOptions.AddTooltip, ctx.ModelKeptBy))
                AfterThisEvent(() => AddLodGroup(selected));
            if (meshes > 1) AddLodGroupOptions.DrawCheck();
        }

        void AddLodGroup(GameObject model)
        {
            if (ctx == null || model == null) return;
            var lodGroup = AddLodGroupOptions.AddTo(model, out string words);
            if (lodGroup == null) return;
            ctx.Refresh(lodGroup);
            OnRefresh();
            UvtLog.Info($"[LOD Setup] Added a LODGroup to '{model.name}': {words}.");
            requestRepaint?.Invoke();
        }

        void RepaintAfterCount() => requestRepaint?.Invoke();
    }
}
