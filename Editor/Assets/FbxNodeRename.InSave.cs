// FbxNodeRename.InSave.cs — a node rename carried by another FBX write (Overwrite FBX of generated
// LODs): the node takes its new name in that write's own document, and what uses the model follows
// as after a rename of its own (the mesh keeps its ID, the scenes and prefabs are rebound, the
// sidecar's names and paths follow). The scene the save works in is open with unsaved changes by
// design: it is not reloaded, and the LODGroup the save works on takes the renamed renderers back.

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal static partial class FbxNodeRename
    {
        /// <summary>
        /// Node renames written by another save's document edit. <see cref="Take"/> before the write (main thread),
        /// <see cref="ReadSteps"/> before it too, <see cref="Edit"/> on the document (any thread, no Unity object),
        /// <see cref="BeforeImport"/> once the file is written, <see cref="AfterImport"/> once it is imported.
        /// </summary>
        internal sealed class InSave
        {
            readonly Plan plan;
            Dictionary<(string path, string kind), long> oldIds;
            Dictionary<string, (long id, string name)> oldMeshes;
            FileIdRebind.ProjectFiles files;
            readonly List<(LODGroup group, int level, int slot, Transform instanceRoot, string path)> slots
                = new List<(LODGroup, int, int, Transform, string)>();

            InSave(Plan plan) { this.plan = plan; }

            /// <summary>Each renamed node, old name to new.</summary>
            internal IEnumerable<(string oldName, string newName)> Names => plan.changed.Select(n => (n.oldName, n.newName));

            /// <summary>
            /// The meshes the import will name after their renamed node, old name to new: Unity names a mesh after the
            /// node that shows it.
            /// </summary>
            internal Dictionary<string, string> MeshNames
            {
                get
                {
                    var names = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var mesh in MeshesToRename(plan, oldMeshes).Values) names[mesh.oldName] = mesh.newName;
                    return names;
                }
            }

            /// <summary>
            /// The renames of <paramref name="changes"/> planned on the model at <paramref name="modelPath"/>, and what
            /// they read of it now; null with <paramref name="refusal"/> when they cannot be made. Main thread.
            /// </summary>
            internal static InSave Take(string modelPath, IReadOnlyList<Change> changes, out string refusal)
            {
                // Every check of the plan asks one reading of the project, which the rebind after the import takes too.
                string guid = AssetDatabase.AssetPathToGUID(modelPath);
                var read = string.IsNullOrEmpty(guid) ? null
                    : TakeAhead(guid) ?? FileIdRebind.ProjectFiles.Read(guid, null, CancellationToken.None);
                Plan plan;
                using (read != null ? FileIdRebind.Use(read) : null) plan = MakePlan(modelPath, changes, out refusal);
                if (refusal != null || plan.changed.Count == 0) return null;
                var rename = new InSave(plan) { files = read };
                rename.oldIds = ObjectIds(plan);
                var newPaths = plan.nodes.ToDictionary(n => n.transform, n => n.newPath, SameNode.Instance);
                rename.oldMeshes = NodeMeshes(plan.model, t => newPaths.TryGetValue(t, out string p) ? p : null);
                plan.Take();
                return rename;
            }

            // The project as ReadAhead read it, for the Take of the same step. Held weakly: a save that turns out to rename
            // nothing never asks for it, and the texts of a level's scenes are not kept for that.
            static readonly WeakReference<FileIdRebind.ProjectFiles> ahead = new WeakReference<FileIdRebind.ProjectFiles>(null);

            static FileIdRebind.ProjectFiles TakeAhead(string guid)
            {
                bool there = ahead.TryGetTarget(out var read) && read.guid == guid;
                ahead.SetTarget(null);
                return there ? read : null;
            }

            /// <summary>
            /// Before a save of <paramref name="entries"/> into the model at <paramref name="modelPath"/> is planned: when it
            /// writes new levels beside a mesh with no LOD in its name, which then takes one, the project's files that use the
            /// model read on a worker, for the <see cref="Take"/> of the plan made in the same step. Nothing outside a job,
            /// where Take reads them itself. Main thread.
            /// </summary>
            internal static IEnumerator<float> ReadAhead(string modelPath, IReadOnlyCollection<MeshEntry> entries, float progress)
            {
                bool InFile(MeshEntry e) => e.fbxMesh != null
                    && string.Equals(AssetDatabase.GetAssetPath(e.fbxMesh), modelPath, StringComparison.OrdinalIgnoreCase);
                if (UiJob.Current == null || entries.All(InFile) || !entries.Any(e => InFile(e) && !MeshNaming.HasLodSuffix(e.fbxMesh.name))) yield break;
                string guid = AssetDatabase.AssetPathToGUID(modelPath);
                if (string.IsNullOrEmpty(guid)) yield break;
                FileIdRebind.ProjectFiles read = null;
                using (var reading = UiJob.WaitIf(true, ReadingTheProject, token =>
                    {
                        read = FileIdRebind.ProjectFiles.Read(guid, null, token);
                        read.WorkOutNames(token);
                    }, progress))
                    while (reading.MoveNext()) yield return reading.Current;
                using (var binary = FileIdRebind.ReadBinaryNames(read, WalkStepSeconds, true))
                    while (binary.MoveNext()) yield return progress;
                ahead.SetTarget(read);
            }

            const string ReadingTheProject = "reading the project's files";

            /// <summary>
            /// The project's files that may use the model brought up to date on a worker (<paramref name="sliced"/>) before
            /// the write: the rebind after the import then reads only what was saved since.
            /// </summary>
            internal IEnumerator<float> ReadSteps(bool sliced, float progress)
            {
                if (files == null) yield break;
                using var read = UiJob.WaitIf(sliced, ReadingTheProject, token =>
                {
                    files.Refresh(token);
                    clips = plan.ClipWarning(token);
                }, progress);
                while (read.MoveNext()) yield return read.Current;
            }

            // The clips that name a renamed node by its path (Plan.ClipWarning), for the warnings after the import.
            string clips;

            /// <summary>
            /// The LOD slots of <paramref name="group"/> holding a renderer of a renamed node of an instance of the
            /// model: the import replaces that renderer, and the slot takes the new one (<see cref="AfterImport"/>).
            /// Main thread, before the write.
            /// </summary>
            internal void NoteSlots(LODGroup group)
            {
                slots.Clear();
                if (group == null) return;
                var renamed = plan.changed.ToDictionary(n => n.transform, n => n, SameNode.Instance);
                var lods = group.GetLODs();
                for (int level = 0; level < lods.Length; level++)
                    for (int slot = 0; slot < (lods[level].renderers?.Length ?? 0); slot++)
                    {
                        var renderer = lods[level].renderers[slot];
                        if (renderer == null) continue;
                        var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(renderer.transform);
                        if (source == null || !renamed.TryGetValue(source, out var node)) continue;
                        // The instance's root: as many levels up from the renderer as the node is below the model's root.
                        var root = renderer.transform;
                        for (var t = source; root != null && t != null && t != plan.model.transform; t = t.parent) root = root.parent;
                        if (root != null) slots.Add((group, level, slot, root, node.newPath));
                    }
            }

            /// <summary>Renames the nodes in <paramref name="document"/>, the file the save writes. Touches no Unity object.</summary>
            internal void Edit(FbxSourceDocument document) => EditDocument(document, plan);

            /// <summary>
            /// Once the file is written, before its import: the renamed meshes keep their IDs through the importer's name
            /// table, and the sidecar's paths and mesh names follow. Main thread.
            /// </summary>
            internal void BeforeImport()
            {
                sidecarRenamed = true;
                RenameInSidecar(plan, null);
                var meshes = MeshesToRename(plan, oldMeshes);
                if (meshes.Count == 0) return;
                foreach (var m in meshes.Values) plan.meshNames[m.oldName] = m.newName;
                RenameInSidecar(plan, plan.meshNames);
                var importer = (ModelImporter)AssetImporter.GetAtPath(plan.modelPath);
                KeepMeshIds(importer, meshes);
                EditorUtility.SetDirty(importer);
                AssetDatabase.WriteImportSettingsIfDirty(plan.modelPath);
            }

            bool sidecarRenamed;

            /// <summary>
            /// The written file was put back before its import (a batch stopped): the sidecar's names and paths go back
            /// with it. The importer's name table is in the .meta the batch puts back too. Main thread.
            /// </summary>
            internal void RollBack()
            {
                if (!sidecarRenamed) return;
                sidecarRenamed = false;
                var data = SidecarStore.Load(plan.modelPath);
                if (data == null) return;
                bool changed = plan.meshNames.Count > 0 && RenameMeshes(data, plan.meshNames.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal));
                // Every path, unchanged ones too: a full path that stays keeps RenamePaths from renaming a part of it.
                var paths = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var p in plan.paths) paths[p.Value] = p.Key;
                changed |= RenamePaths(data, paths);
                if (changed) SidecarStore.Save(data);
            }

            /// <summary>
            /// Between the import and <see cref="AfterImport"/>, in the steps of the save's own job: what the rebind makes of
            /// the files that use the model worked out on a worker, so that the step after it only writes it.
            /// </summary>
            internal IEnumerator<float> RebindAhead(float progress)
            {
                if (files == null) yield break;
                using var rebind = FileIdRebind.ApplyAhead(files, files.guid, MovedIds(plan.modelPath, oldIds, new List<string>()), null, progress);
                while (rebind.MoveNext()) yield return rebind.Current;
            }

            /// <summary>
            /// Once the written file is imported: the LOD slots noted take the renamed renderers, and the scenes and
            /// prefabs that use the model are rebound to the renamed objects' new IDs. A loaded scene with unsaved
            /// changes, the one holding <paramref name="sceneRoot"/>, or a prefab open in Prefab Mode, is not rewritten (its file would be reloaded
            /// over its changes): what it refers to beyond the slots is lost and named in a warning. Answers the
            /// files rebound. Main thread.
            /// </summary>
            internal List<string> AfterImport(LODGroup sceneRoot, List<string> warnings)
            {
                RetakeSlots();
                if (clips != null) warnings.Add(clips);
                string guid = AssetDatabase.AssetPathToGUID(plan.modelPath);
                var moved = MovedIds(plan.modelPath, oldIds, warnings);
                var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var scene = SceneManager.GetSceneAt(i);
                    if (!scene.isLoaded || string.IsNullOrEmpty(scene.path)) continue;
                    if (scene.isDirty || (sceneRoot != null && sceneRoot.gameObject.scene == scene)) skip.Add(scene.path);
                }
                // A prefab open in Prefab Mode is not rewritten either: its file would be imported under the stage.
                var stage = PrefabStageUtility.GetCurrentPrefabStage();
                if (stage != null && !string.IsNullOrEmpty(stage.assetPath)) skip.Add(stage.assetPath);
                var held = new List<string>();
                List<string> rebound;
                using (files != null ? FileIdRebind.Use(files) : null)
                    rebound = FileIdRebind.Apply(guid, moved, warnings, null, null, skip, held);
                ImportRewritten(rebound, warnings);
                foreach (string file in held)
                    warnings.Add(file.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
                        ? $"the prefab '{System.IO.Path.GetFileNameWithoutExtension(file)}' open in Prefab Mode refers to {string.Join(", ", plan.changed.Select(n => $"'{n.oldName}'"))}: " +
                          "it was not rewritten, so what it pointed at there is lost; set those references again"
                        : $"the open scene '{System.IO.Path.GetFileNameWithoutExtension(file)}' refers to {string.Join(", ", plan.changed.Select(n => $"'{n.oldName}'"))} " +
                          "and has unsaved changes: its LODGroup took the renamed objects, anything else there that pointed at them lost them");
                UvtLog.Info($"[FBX Rename] '{plan.modelPath}': {string.Join(", ", plan.changed.Select(n => $"'{n.oldName}' -> '{n.newName}'"))} with the save; " +
                    $"{rebound.Count} scene/prefab file(s) rebound");
                return rebound;
            }

            // The import replaced the renamed objects of the instances: each slot noted takes the new renderer.
            void RetakeSlots()
            {
                foreach (var group in slots.Select(s => s.group).Distinct())
                {
                    if (group == null) continue;
                    var lods = group.GetLODs();
                    bool changed = false;
                    foreach (var (_, level, slot, root, path) in slots.Where(s => s.group == group))
                    {
                        if (root == null || level >= lods.Length || slot >= (lods[level].renderers?.Length ?? 0)) continue;
                        var now = CollisionHierarchyAnalyzer.Find(root, path);
                        var renderer = now != null ? now.GetComponent<Renderer>() : null;
                        if (renderer == null || lods[level].renderers[slot] == renderer) continue;
                        lods[level].renderers[slot] = renderer;
                        changed = true;
                    }
                    if (!changed) continue;
                    Undo.RecordObject(group, "Retake Renamed LOD Renderers");
                    group.SetLODs(lods);
                    group.RecalculateBounds();
                    if (PrefabUtility.IsPartOfPrefabInstance(group)) PrefabUtility.RecordPrefabInstancePropertyModifications(group);
                }
            }
        }
    }
}
#endif
