// LodSourceRename.cs — the LOD0 name LOD Gen gives a source object in the scene ("X" → "X_LOD0")
// written into its FBX once the save has written the generated levels: the node and its mesh take
// the name through FbxNodeRename, which keeps the meshes' IDs and rebinds the scenes and prefabs
// that use the model.

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal static class LodSourceRename
    {
        /// <summary>A LOD0 object of the group named as a level in the scene whose model node still has its old name.</summary>
        internal readonly struct Pending
        {
            internal readonly string modelPath;
            internal readonly FbxNodeRename.Change change;
            internal Pending(string modelPath, FbxNodeRename.Change change) { this.modelPath = modelPath; this.change = change; }
        }

        /// <summary>
        /// The LOD0 objects of <paramref name="group"/> that come from an FBX node whose name carries no
        /// LOD suffix while the scene's does: the rename LOD Gen made. The model's root takes the file's
        /// name and is left out.
        /// </summary>
        internal static List<Pending> Find(LODGroup group)
        {
            var pending = new List<Pending>();
            var lods = group != null ? group.GetLODs() : null;
            if (lods == null || lods.Length == 0 || lods[0].renderers == null) return pending;
            foreach (var renderer in lods[0].renderers)
            {
                if (renderer == null) continue;
                var go = renderer.gameObject;
                var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(go);
                if (source == null || source == go || source.name == go.name) continue;
                if (!MeshNaming.HasLodSuffix(go.name) || MeshNaming.HasLodSuffix(source.name)) continue;
                string modelPath = AssetDatabase.GetAssetPath(source);
                if (!modelPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) continue;
                var root = source.transform.root;
                if (source.transform == root) continue;
                pending.Add(new Pending(modelPath, new FbxNodeRename.Change(CollisionHierarchyAnalyzer.RelativePath(root, source.transform), go.name)));
            }
            // Several instances of one node ask for it once; instances that ask for different names leave it as it is.
            var result = new List<Pending>();
            foreach (var node in pending.GroupBy(p => (p.modelPath, p.change.path)))
            {
                var names = node.Select(p => p.change.name).Distinct(StringComparer.Ordinal).ToList();
                if (names.Count == 1) result.Add(node.First());
                else UvtLog.Warn($"[LOD] '{node.Key.path}' in '{node.Key.modelPath}' is named {string.Join(" and ", names.Select(n => $"'{n}'"))} by its instances; its node keeps its name.");
            }
            return result;
        }

        /// <summary>
        /// Writes the LOD0 names of <paramref name="group"/> into their FBX. The rename rewrites the saved
        /// scenes that use the model, so open scenes with unsaved changes are offered to be saved first
        /// (<paramref name="askToSaveScenes"/>; else one of them that holds the model makes the rename wait).
        /// Returns the group, found again when a rebound scene was reloaded.
        /// </summary>
        internal static LODGroup Apply(LODGroup group, bool askToSaveScenes = true)
        {
            var now = group;
            UiJob.RunToEnd(ApplySteps(group, askToSaveScenes, sliced: false, found => now = found));
            return now;
        }

        /// <summary>
        /// <see cref="Apply"/> in the steps of a job (<paramref name="sliced"/>): each file renamed through
        /// <see cref="FbxNodeRename.Steps"/>, the project's files read and the FBX edited on workers. <paramref name="found"/>
        /// hears the group after each file, in the step that may have reloaded its scene. <paramref name="stop"/> is asked
        /// between two steps until a file is replaced: true leaves that name and the ones after it to the next save.
        /// </summary>
        internal static IEnumerator<float> ApplySteps(LODGroup group, bool askToSaveScenes, bool sliced, Action<LODGroup> found, Func<bool> stop = null)
        {
            var pending = Find(group);
            if (pending.Count == 0) yield break;
            // The rename reloads the scenes it rebinds: a mesh edit not in a file yet would not come back.
            string unsaved = UnsavedMeshEdit();
            if (unsaved != null)
            {
                UvtLog.Warn($"[LOD] LOD0's name waits for its FBX: {WouldBeLost(unsaved)}. Save or drop the edits; the next save of the model writes the name.");
                yield break;
            }
            // A Cancel pressed while the steps before this one ran: no question about the scenes then.
            if (stop?.Invoke() == true)
            {
                foreach (var model in pending.GroupBy(p => p.modelPath)) Stopped(NamesOf(model), model.Key);
                yield break;
            }
            // Asked nothing (a batch's save), a scene left unsaved that holds the model makes the rename refuse: the name waits.
            if (askToSaveScenes) AskToSaveScenes();
            // Read after the prompt: a scene saved there for the first time has its path only now.
            var place = PlaceOf(group);
            var models = pending.GroupBy(p => p.modelPath).ToList();
            for (int m = 0; m < models.Count; m++)
            {
                string modelPath = models[m].Key;
                var changes = models[m].Select(p => p.change).ToList();
                FbxNodeRename.Outcome outcome = null;
                if (!sliced) outcome = FbxNodeRename.Apply(modelPath, changes);
                else
                    // Planned again right before the file is replaced: a mesh edit made in the frames before it (an Undo that brought one back) is found there.
                    using (var naming = FbxNodeRename.Steps(modelPath, "Naming LOD0 in " + Path.GetFileName(modelPath),
                        () => UnsavedMeshEdit() is string edit ? new FbxNodeRename.Outcome { refusal = WouldBeLost(edit) } : FbxNodeRename.Apply(modelPath, changes),
                        o => outcome = o, true, stop))
                        while (naming.MoveNext())
                        {
                            yield return (m + naming.Current) / models.Count;
                            // Where it stands now: the user may move it in a frame between, and the reload comes in a step of the naming.
                            if (group != null) place = PlaceOf(group);
                        }
                string names = NamesOf(models[m]);
                if (outcome == null)
                {
                    Stopped(names, modelPath);
                    yield break;
                }
                if (outcome.Done) UvtLog.Info($"[LOD] {names} written into '{modelPath}' (node and mesh).");
                else UvtLog.Warn($"[LOD] {names} not written into '{modelPath}': {outcome.refusal}. The scene keeps the name; the next save of the model writes it.");
                if (group == null) group = FindAgain(place.scene, place.path);
                found(group);
            }
        }

        static string NamesOf(IEnumerable<Pending> pending) => string.Join(", ", pending.Select(p => $"'{p.change.name}'"));

        static void Stopped(string names, string modelPath)
            => UvtLog.Warn($"[LOD] {names} not written into '{modelPath}': stopped by Cancel. The scene keeps the name; the next save of the model writes it.");

        static string WouldBeLost(string shownBy) => $"'{shownBy}' shows a mesh edit not saved to a file, which reloading the scene would lose";

        // The open scenes with unsaved changes, offered to be saved: the time of the answer is the user's, no hold of the editor.
        internal static void AskToSaveScenes()
        {
            // This Unity dialog bypasses UiDialogs. A command or batch run has nobody to answer it;
            // leave dirty scenes alone and let the rebind's existing unsaved-scene checks refuse the write.
            var hears = UiJob.AskedInstead;
            if (Application.isBatchMode && hears == null) return;
            var dirty = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Where(s => s.isLoaded && s.isDirty).ToArray();
            if (dirty.Length == 0) return;
            if (hears != null)
            {
                hears("LOD0 rename: save modified scenes before rebinding the model");
                return;
            }
            UiHoldMeter.WhileUserAnswers(() => EditorSceneManager.SaveModifiedScenesIfUserWantsTo(dirty));
        }

        static (string scene, string path) PlaceOf(LODGroup group) => (group.gameObject.scene.path, HierarchyPath(group.transform));

        // An object of a loaded scene showing a mesh edit of an FBX mesh that no file holds yet: what
        // FbxSceneSaveGuard keeps out of a scene's file, so a reload would show the imported mesh instead.
        static string UnsavedMeshEdit()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
                    {
                        var edit = filter.sharedMesh;
                        if (edit == null || EditorUtility.IsPersistent(edit)) continue;
                        if (SceneEditRegistry.TryGetImported(filter, edit, out var imported) && imported != null) return filter.name;
                    }
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var collider in root.GetComponentsInChildren<MeshCollider>(true))
                        if (FbxSceneSaveGuard.HoldsUnsavedEdit(collider)) return collider.name;
            }
            return null;
        }

        // Names with sibling indices: two objects of one name under one parent stay apart.
        static string HierarchyPath(Transform t)
        {
            var parts = new List<string>();
            for (; t != null; t = t.parent) parts.Add($"{t.name}#{t.GetSiblingIndex()}");
            parts.Reverse();
            return string.Join("/", parts);
        }

        static LODGroup FindAgain(string scenePath, string groupPath)
        {
            var scene = SceneManager.GetSceneByPath(scenePath);
            if (!scene.IsValid() || !scene.isLoaded) return null;
            foreach (var root in scene.GetRootGameObjects())
                foreach (var lodGroup in root.GetComponentsInChildren<LODGroup>(true))
                    if (HierarchyPath(lodGroup.transform) == groupPath) return lodGroup;
            return null;
        }
    }
}
#endif
