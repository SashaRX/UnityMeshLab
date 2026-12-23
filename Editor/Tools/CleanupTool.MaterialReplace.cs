// CleanupTool.MaterialReplace.cs — Replace Material: one material of the model swapped for
// another on every renderer slot that shows it, with Undo. The FBX save (Overwrite FBX /
// Export New FBX) writes a renderer's changed slots into its FBX node (FbxStructureWrite:
// an FBX material named after the Unity material, mapped to it on the importer), so the
// replacement ends up in the file without a rebuild.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class CleanupTool
    {
        const string ReplaceUndo = "Cleanup: Replace Material";

        // The model's materials as last read; null until the box is drawn for a model or Material slots was checked.
        List<Material> modelMaterials;
        int replaceFromIndex;
        Material replaceWith;
        // A model of the selection imports no materials: its FBX save writes no material change.
        bool materialsNotImported;

        void ScanModelMaterials()
        {
            modelMaterials = ModelMaterials(ctx.MeshEntries);
            // A file at a time: a model of a level has thousands of meshes from a few files.
            materialsNotImported = SidecarStore.FbxPaths(ctx.MeshEntries).Any(path => AssetImporter.GetAtPath(path) is ModelImporter importer
                && importer.materialImportMode == ModelImporterMaterialImportMode.None);
            replaceFromIndex = Mathf.Clamp(replaceFromIndex, 0, Mathf.Max(0, modelMaterials.Count - 1));
        }

        void DrawMaterialReplace()
        {
            UiSection.Gap();
            UiSection.Draw("Replace Material", () =>
            {
                if (modelMaterials == null)
                {
                    UiStatus.Note("Reading the model's materials…");
                    // Read after this event: drawing only draws.
                    Later(() =>
                    {
                        if (modelMaterials != null || !HasModel) return;
                        ScanModelMaterials();
                        requestRepaint?.Invoke();
                    });
                    return;
                }
                if (modelMaterials.Count == 0)
                {
                    UiStatus.Note(NothingToChange ?? "The model's objects have no material.");
                    return;
                }
                var names = modelMaterials.Select(m => m != null ? m.name : "(missing)").ToArray();
                replaceFromIndex = UiFields.Popup("Material", "The material to replace, on every object of the model that has it.",
                    Mathf.Clamp(replaceFromIndex, 0, names.Length - 1), names);
                replaceWith = UiFields.Object("Replace with", "A material asset: the slots take it, and Overwrite FBX writes it into the FBX.",
                    replaceWith, false);
                var from = modelMaterials[replaceFromIndex];
                string fromName = from != null ? from.name : "(missing)";
                string blockedBy = from == null ? "This material is gone: press Check on Material slots to list the materials again."
                    : replaceWith == null ? "Pick the material to replace it with."
                    : replaceWith == from ? "Pick another material than the one it replaces."
                    : !EditorUtility.IsPersistent(replaceWith) ? "Pick a material asset: the FBX importer can map only to an asset."
                    : null;
                if (UiActions.Button("Replace", $"Puts the new material in place of '{fromName}' on every object of the model. One Undo step.", UiRole.Apply, blockedBy))
                {
                    var target = replaceWith;
                    Later(() =>
                    {
                        int slots = ReplaceMaterial(ctx.MeshEntries, from, target, ReplaceUndo);
                        UvtLog.Info($"[Cleanup] Replaced '{fromName}' with '{target.name}' in {slots} slot(s). " + ReplaceNote);
                        ScanMaterials();
                        requestRepaint?.Invoke();
                    });
                }
                UiStatus.Note(ReplaceNote);
            }, "Puts one material of the model in place of another.");
        }

        string ReplaceNote => materialsNotImported
            ? "This FBX imports no materials (its import settings), so the replacement stays in the scene. Overwrite FBX writes it once materials are imported."
            : "Overwrite FBX keeps the new material in the file.";

        /// <summary>The distinct materials on the included entries' renderers, in order of first use; a preview shows its original slots.</summary>
        internal static List<Material> ModelMaterials(IEnumerable<MeshEntry> entries)
        {
            var result = new List<Material>();
            if (entries == null) return result;
            foreach (var e in entries)
            {
                if (e == null || !e.include || e.renderer == null) continue;
                foreach (var material in PreviewMaterials.Original(e.renderer))
                    if (material != null && !result.Contains(material)) result.Add(material);
            }
            return result;
        }

        /// <summary>
        /// Puts <paramref name="to"/> into every slot of the included entries' renderers that holds
        /// <paramref name="from"/>, with Undo and prefab-instance modifications; returns the slots changed.
        /// Active previews are restored first, so their materials are neither read nor replaced.
        /// </summary>
        internal static int ReplaceMaterial(IEnumerable<MeshEntry> entries, Material from, Material to, string undoLabel)
        {
            if (entries == null || from == null || to == null || from == to) return 0;
            MeshSplitMerge.RestorePreviews();
            int changed = 0;
            var done = new HashSet<Renderer>();
            foreach (var e in entries)
                if (e != null && e.include && e.renderer != null && done.Add(e.renderer))
                    changed += ReplaceSlots(e.renderer, from, to, undoLabel);
            return changed;
        }

        static int ReplaceSlots(Renderer renderer, Material from, Material to, string undoLabel)
        {
            var materials = renderer.sharedMaterials;
            int changed = 0;
            for (int s = 0; s < materials.Length; s++)
            {
                if (materials[s] != from) continue;
                materials[s] = to;
                changed++;
            }
            if (changed == 0) return 0;
            Undo.RecordObject(renderer, undoLabel);
            renderer.sharedMaterials = materials;
            if (PrefabUtility.IsPartOfPrefabInstance(renderer))
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            return changed;
        }
    }
}
