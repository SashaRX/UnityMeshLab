// LodSourceRename.cs — the LOD0 name LOD Gen gives a source object in the scene ("X" → "X_LOD0")
// written into its FBX once the save has written the generated levels: the node and its mesh take
// the name through FbxNodeRename, which keeps the meshes' IDs and rebinds the scenes and prefabs
// that use the model.

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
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
            var pending = Find(group);
            if (pending.Count == 0) return group;
            // The rename reloads the scenes it rebinds: a mesh edit not in a file yet would not come back.
            string unsaved = UnsavedMeshEdit();
            if (unsaved != null)
            {
                UvtLog.Warn($"[LOD] LOD0's name waits for its FBX: '{unsaved}' shows a mesh edit not saved to a file, which reloading the scene would lose. Save or drop the edits; the next save of the model writes the name.");
                return group;
            }
            var dirty = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Where(s => s.isLoaded && s.isDirty).ToArray();
            // Asked nothing (a batch's save), a scene left unsaved that holds the model makes the rename refuse: the name waits.
            if (dirty.Length > 0 && askToSaveScenes) EditorSceneManager.SaveModifiedScenesIfUserWantsTo(dirty);
            // Read after the prompt: a scene saved there for the first time has its path only now.
            string scenePath = group.gameObject.scene.path;
            string groupPath = HierarchyPath(group.transform);
            foreach (var model in pending.GroupBy(p => p.modelPath))
            {
                var changes = model.Select(p => p.change).ToList();
                var outcome = FbxNodeRename.Apply(model.Key, changes);
                string names = string.Join(", ", changes.Select(c => $"'{c.name}'"));
                if (outcome.Done) UvtLog.Info($"[LOD] {names} written into '{model.Key}' (node and mesh).");
                else UvtLog.Warn($"[LOD] {names} not written into '{model.Key}': {outcome.refusal}. The scene keeps the name; the next save of the model writes it.");
            }
            if (group != null) return group;
            return FindAgain(scenePath, groupPath);
        }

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
