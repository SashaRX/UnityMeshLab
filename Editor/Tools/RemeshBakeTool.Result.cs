// RemeshBakeTool.Result.cs — the result of a run: whose it is, how it is saved, and what is left to do after.
//
// A result is only in memory until a save writes it. Until then the tab stays with its model (IUvToolUnsaved),
// a run or a change that would let it go asks first, and the box says how it can be lost.
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class RemeshBakeTool
    {
        const string SaveLabel = "Save as New Model";

        // The last save: its error, or the prefab it wrote. A new run forgets both.
        string saveError, saveNote, savedPrefab, savedAs;
        // The last save wrote over the original's FBX: what was saved holds none of its rotation and scale.
        bool replacedOriginal;
        // Where the save will write, found once per result: it asks the AssetDatabase.
        string saveFolder;
        bool saveFolderKnown;
        // The saved model placed in the scene by this tab: the next tab opens on it.
        GameObject placed;

        void ForgetSave()
        {
            saveError = saveNote = savedPrefab = savedAs = saveFolder = null;
            saveFolderKnown = replacedOriginal = false;
            placed = null;
        }

        // Read at the start of the layout pass, before anything of the column says it: the line under the save button
        // stands over the box Result.
        void FindSaveFolder()
        {
            if (saveFolderKnown || !pipeline.Has(RemeshPipeline.Stage.Bake)) return;
            saveFolder = RemeshExporter.FolderToBe(pipeline.CapturedFbxPath, pipeline.CapturedSource, pipeline.ResultName);
            saveFolderKnown = true;
        }

        // ── Not saved ──

        string IUvToolUnsaved.Unsaved => pipeline.Unsaved ? "the remeshed model" : null;

        // The result is of the original it was made from, whatever the window shows: a root of several meshes without a
        // LODGroup is no model the window can show at all.
        GameObject IUvToolWorkRoot.WorkRoot => pipeline.Unsaved ? pipeline.CapturedSource : null;

        bool IUvToolWorkRoot.OutlivesRoot => true;

        void IUvToolUnsaved.DropUnsaved()
        {
            if (Busy || pipeline.IsRunning) return;
            previews.Invalidate();
            ForgetSave();
            pipeline.ClearFrom(RemeshPipeline.Stage.Prepare);
            // The selection the work kept back is taken now.
            lastSelection = null;
            FollowSelection();
        }

        // Runs `then` at once, or, while a result is held that no save wrote, once the user has said what becomes of it.
        void WhenResultMayGo(Action then)
        {
            if (!pipeline.Unsaved) { then(); return; }
            Later(() =>
            {
                int answer = UiDialogs.Choose("Result Not Saved",
                    $"The remeshed '{pipeline.ResultName}' is only in memory, and " + (AnotherModel ? $"starting over with '{source.name}' drops it." : "this drops it before it makes a new one."),
                    SaveLabel, "Cancel", "Discard");
                if (answer == 0) Save(null, () => Later(() => then()));
                else if (answer == 2) then();
            });
        }

        // ── The box Result ──

        const string ResultFold = "RemeshBake.Result";

        void DrawResult(bool busy)
        {
            using var saving = new EditorGUI.DisabledScope(Busy || busy);
            UiSection.Draw($"Result of '{pipeline.ResultName}'" + (pipeline.Unsaved ? " (not saved)" : ""), DrawResultBody,
                "The new model as the last run made it.", foldKey: ResultFold);
        }

        void DrawResultBody()
        {
            long vertices = 0, triangles = 0;
            foreach (var node in pipeline.Nodes) { vertices += node.mesh.vertexCount; triangles += node.mesh.GetIndexCount(0) / 3; }
            UiStatus.Line(UiState.Ok, (pipeline.IsHierarchy ? RemeshPipeline.Count(pipeline.Nodes.Count, "part") + ", " : "") +
                $"{UiNumber.Count(triangles)} triangles, {UiNumber.Count(vertices)} vertices, {pipeline.Maps.size} px textures.");
            if (AnotherModel) UiStatus.Line(UiState.Warning, $"Source root is now {source.name}: a run starts over with it.");
            else if (OutOfDate(RemeshPipeline.Stage.Bake)) UiStatus.Line(UiState.Stale, "Made with other settings than shown, or before the model changed. Run again, or save it as it is.");
            DrawMissed();
            if (pipeline.Unsaved)
                UiStatus.Line(UiState.Warning, "Not saved yet: it is only in memory. Closing Mesh Lab, Play mode or a script change drops it.");
            settings.normalizeSize = UiFields.Check("Normalize transform",
                "Saves the new model at position 0, rotation 0 and scale 1, with the size it has in the scene now. Off: it keeps the original's rotation and scale on its root object." +
                (pipeline.IsHierarchy ? " A model saved with Keep hierarchy always keeps them." : ""), settings.normalizeSize);
            // Up to date and not saved, the save is the main button over this box.
            if (!pipeline.Unsaved || OutOfDate(RemeshPipeline.Stage.Bake))
            {
                if (UiActions.Button(SaveLabel, SaveTooltip, UiRole.Apply, SaveBlock())) Later(() => Save(null));
                UiStatus.Note(SaveTarget());
            }
            if (UiActions.Button("Replace Source FBX…", ReplaceTooltip, UiRole.Overwrite, SaveBlock() ?? ReplaceBlock())) Later(() => ExportFbx(true));
            UiStatus.Note(ReplaceBlock() ?? "Replaces the whole file: its LODs, collision and other objects are removed. It asks first.");
            DrawSaved();
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (UiActions.Button("FBX Export Settings…", "Opens Project Settings > Mesh Lab: whether FBX files are written as binary or as text.")) MeshLabProjectSettingsPage.Open(MeshLabProjectSettingsPage.Saving);
#endif
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        const string SaveTooltip = "Writes the new model beside the original: an FBX, its textures, a material and a prefab ready to place. The original stays as it is.";
        const string SavedFiles = "FBX, textures, material and prefab";
#else
        const string SaveTooltip = "Writes the new model beside the original: its mesh, textures, a material and a prefab ready to place. The original stays as it is. With the package FBX Exporter it is saved as an FBX.";
        const string SavedFiles = "mesh, textures, material and prefab";
#endif
        const string ReplaceTooltip = "Writes the new model over the original's own FBX, so that every scene and prefab that uses the file shows it. " +
            "What the new model has none of is gone from the file: LODs, collision meshes, other objects, animation, saved UV2. There is no Undo.";

        // The main button while a finished result waits to be saved.
        void DrawSavePrimary()
        {
            if (UiActions.Primary(SaveLabel, SaveTooltip, SaveBlock())) Later(() => Save(null));
            UiStatus.Note(SaveTarget());
        }

        string SaveTarget() => !saveFolderKnown ? null : saveFolder != null ? $"Saves {SavedFiles} to {saveFolder}." :
            $"Saves {SavedFiles} into a folder it asks for: the original has no folder of its own under Assets.";

        string SaveBlock()
        {
            if (pipeline.IsRunning) return RunningBlock;
            if (Busy) return "The save is running.";
            if (UvProgress.IsActive) return UiJob.BusyReason ?? OtherWorkBlock;
            return RemeshExporter.RenderPipelineProblem();
        }

        string ReplaceBlock()
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            return pipeline.CapturedFbxPath == null ? "The original does not come from one FBX file, so there is none to replace." : null;
#else
            return "To write FBX files, install the package FBX Exporter (com.unity.formats.fbx) in the Package Manager.";
#endif
        }

        void DrawSaved()
        {
            UiStatus.Message(UiState.Error, saveError);
            UiStatus.Note(saveNote);
            if (savedPrefab == null) return;
            UiStatus.Line(UiState.Ok, savedAs);
            UiStatus.Note("It has no lightmap UV, LODs or collider yet.");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Show in Project", "Selects the saved prefab in the Project window.")) ShowSaved();
                if (UiActions.Button("Place in Scene", "Puts the saved model where the original stands, to compare them or to replace it. Undo takes it out again.")) Later(() => PlaceSaved());
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("LOD Gen", "Opens LOD Gen on the saved model, to make its lower LODs. It is placed in the scene first.")) Later(() => OpenOnSaved("lod_generation"));
                if (UiActions.Button("UV2 Transfer", "Opens UV2 Transfer on the saved model, to make its lightmap UV. It is placed in the scene first.")) Later(() => OpenOnSaved("uv2_transfer"));
                if (UiActions.Button("Collision", "Opens Collision on the saved model, to make its collider. It is placed in the scene first.")) Later(() => OpenOnSaved("collision_mesh"));
            }
        }

        void ShowSaved()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(savedPrefab);
            if (prefab) SelectToLook(prefab);
        }

        GameObject PlaceSaved()
        {
            if (placed) { SelectToLook(placed); return placed; }
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(savedPrefab);
            if (!prefab) { saveError = "The saved model is no longer at " + savedPrefab + "."; Repaint(); return null; }
            var original = pipeline.CapturedSource;
            // An original taken from the Project window stands in no scene.
            if (original && !original.scene.IsValid()) original = null;
            placed = original ? (GameObject)PrefabUtility.InstantiatePrefab(prefab, original.scene) : (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            if (original) PlaceAsOriginal(placed.transform, original.transform, replacedOriginal);
            Undo.RegisterCreatedObjectUndo(placed, "Place Remeshed Model");
            SelectToLook(placed);
            return placed;
        }

        // A model saved as a new one holds the original's rotation and scale on its root, or none after Normalize
        // transform: it needs the place only. One written over the original's FBX holds neither, since the objects that
        // use the file have them: it takes them from the original.
        internal static void PlaceAsOriginal(Transform model, Transform original, bool replacedFbx)
        {
            model.position = original.position;
            if (!replacedFbx) return;
            model.rotation = original.rotation * model.localRotation;
            model.localScale = Vector3.Scale(original.lossyScale, model.localScale);
        }

        void OpenOnSaved(string tab)
        {
            if (PlaceSaved()) UvToolHub.OpenWithTool(tab);
        }

        // ── The save ──

        public bool CanExportFbx => !pipeline.IsRunning && !Busy && !UvProgress.IsActive && UiJob.BusyReason == null && pipeline.Has(RemeshPipeline.Stage.Bake);

        internal static string SourceFbx(GameObject capturedSource) => MeshAssetOperations.ResolveModelFbx(capturedSource);

        public void ExportFbx(bool overwriteSource)
        {
            if (!CanExportFbx) return;
            string target = null;
            if (overwriteSource)
            {
                target = pipeline.CapturedFbxPath;
                if (target == null || !(AssetImporter.GetAtPath(target) is ModelImporter))
                {
                    saveError = "The original does not come from one FBX file, so there is none to overwrite. Use " + SaveLabel + ".";
                    UvtLog.Warn("[Remesh] " + saveError);
                    Repaint();
                    return;
                }
                var replaced = RemeshReplacement.Read(target);
                int meshes = pipeline.Nodes.Count;
                if (!FbxOverwritePrompt.Ask("Replace Source FBX", "the remeshed model in place of everything in the file; its textures, material and a prefab are saved beside it",
                        new[] { (target, -1) }, partial: false, rewrites: true, changes: replaced.Row(meshes), loses: replaced.Words(meshes)).Contains(target)) return;
            }
            Save(target);
        }

        // `then` runs once the result is written; not after an error, a cancel or a folder nobody chose.
        void Save(string outputFbxPath, Action then = null)
        {
            // What the save comes to is said in the box, also of a folder that cannot be taken: it opens.
            UiFolds.Set(ResultFold, true);
            saveError = saveNote = savedPrefab = savedAs = null;
            replacedOriginal = false;
            string parent = (pipeline.CapturedFbxPath != null ? RemeshExporter.ResolveDefaultFolder(pipeline.CapturedFbxPath)
                : RemeshExporter.ResolveDefaultFolder(pipeline.CapturedSource)) ?? RemeshExporter.PickFolder(out saveError);
            Repaint();
            if (parent == null) return;
            // The save as a job: the maps encoded on a worker, every file written and imported in a step of its own,
            // the editor drawing meanwhile. The stages wait for it (UvProgress is busy), so the nodes stand still.
            string said = null, prefab = null, replaced = null;
            var save = new UiJob("Save Remesh result").InSlices("Saving the result",
                () => RemeshExporter.ExportSteps(pipeline, settings, parent, outputFbxPath, fbxModel: true, words => said = words, sliced: true, path => prefab = path,
                    sourceReplaced: () => replaced = outputFbxPath));
            save.Then((outcome, error) => {
                // Its folder may stand now, also after a failure: the next save gets a number, so it is asked for again.
                saveFolderKnown = false;
                if (error != null || said == null && replaced != null) saveError = SaveErrorWords(replaced, error?.Message ?? "it was cancelled.");
                else if (said == null) saveNote = "The save was cancelled: nothing is written.";
                else Saved(prefab, outputFbxPath, said, then);
                Repaint();
            });
            if (!Run(save)) saveError = UiJob.BusyReason ?? OtherWorkBlock;
            Repaint();
        }

        /// <summary>What a failed save says: also that the original's FBX, <paramref name="replacedFbx"/>, is the new model by then (null when it is not).</summary>
        internal static string SaveErrorWords(string replacedFbx, string message) => replacedFbx == null ? "Not saved: " + message :
            $"{Path.GetFileName(replacedFbx)} is replaced by the new model already, but the save did not finish: {message} " +
            $"The new model is still here: {SaveLabel} writes all of it into a folder of its own.";

        void Saved(string prefab, string replacedFbx, string words, Action then)
        {
            pipeline.MarkSaved();
            replacedOriginal = replacedFbx != null;
            savedPrefab = prefab;
            savedAs = replacedFbx != null ? $"Replaced {Path.GetFileName(replacedFbx)}. {words}" : words;
            placed = null;
            if (then != null) then();
            // The selection made while the result was not saved is taken now.
            else FollowSelection();
        }
    }
}
