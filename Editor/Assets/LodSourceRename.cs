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
            return pending;
        }

        /// <summary>
        /// Writes the LOD0 names of <paramref name="group"/> into their FBX. The rename rewrites the saved
        /// scenes that use the model, so open scenes with unsaved changes are offered to be saved first.
        /// Returns the group, found again when a rebound scene was reloaded.
        /// </summary>
        internal static LODGroup Apply(LODGroup group)
        {
            var pending = Find(group);
            if (pending.Count == 0) return group;
            var dirty = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Where(s => s.isLoaded && s.isDirty).ToArray();
            if (dirty.Length > 0) EditorSceneManager.SaveModifiedScenesIfUserWantsTo(dirty);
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

        static string HierarchyPath(Transform t)
        {
            var parts = new List<string>();
            for (; t != null; t = t.parent) parts.Add(t.name);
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
