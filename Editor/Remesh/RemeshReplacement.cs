using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// What replacing a source FBX with the remeshed model takes out of the file, counted in the model as it is imported:
    /// the file is written anew with the remeshed meshes alone, so its LODs, collision and other objects go with it.
    /// </summary>
    internal sealed class RemeshReplacement
    {
        /// <summary>The meshes the result stands in for: LOD0, or the meshes of a model with no levels.</summary>
        internal int meshes;
        /// <summary>The levels under LOD0.</summary>
        internal int lodLevels;
        internal int collisionMeshes, otherObjects, animations;
        /// <summary>A UV2 is saved beside the file for its meshes: the save drops it, since it does not fit the new one.</summary>
        internal bool savedUv2;

        internal static RemeshReplacement Read(string fbxPath)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var found = model ? Read(model.transform) : new RemeshReplacement();
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(fbxPath))
                // Unity adds a hidden clip of its own for the Inspector's preview.
                if (asset is AnimationClip clip && (clip.hideFlags & HideFlags.HideInHierarchy) == 0) ++found.animations;
            var saved = SidecarStore.Load(fbxPath);
            found.savedUv2 = saved != null && saved.entries != null && saved.entries.Count > 0;
            return found;
        }

        internal static RemeshReplacement Read(Transform model)
        {
            var found = new RemeshReplacement(); var levels = new HashSet<int>();
            foreach (var node in model.GetComponentsInChildren<Transform>(true)) {
                var filter = node.GetComponent<MeshFilter>(); var skin = node.GetComponent<SkinnedMeshRenderer>();
                var mesh = filter ? filter.sharedMesh : skin ? skin.sharedMesh : null;
                // The root stands for the file itself.
                if (!mesh) {
                    if (node != model) ++found.otherObjects;
                    continue;
                }
                if (MeshNaming.IsCollision(node.name) || MeshNaming.IsCollision(mesh.name)) { ++found.collisionMeshes; continue; }
                int level = Mathf.Max(MeshNaming.LodIndex(node.name), MeshNaming.LodIndex(mesh.name));
                if (level > 0) levels.Add(level); else ++found.meshes;
            }
            found.lodLevels = levels.Count;
            return found;
        }

        /// <summary>The warning of the question before the write.</summary>
        internal string Words(int newMeshes)
        {
            var gone = new List<string>();
            if (lodLevels > 0) gone.Add(RemeshPipeline.Count(lodLevels, "LOD level"));
            if (collisionMeshes > 0) gone.Add(RemeshPipeline.Count(collisionMeshes, "collision mesh", "collision meshes"));
            if (otherObjects > 0) gone.Add(RemeshPipeline.Count(otherObjects, "other object"));
            if (animations > 0) gone.Add(RemeshPipeline.Count(animations, "animation"));
            if (savedUv2) gone.Add("saved UV2");
            return "This replaces the whole model with the " + (newMeshes == 1 ? "one remeshed mesh" : newMeshes + " remeshed meshes") +
                (meshes > newMeshes ? $", in place of its {UiNumber.Count(meshes)} meshes." : ".") +
                (gone.Count > 0 ? " Removed from the file: " + string.Join(", ", gone) + "." : "") +
                " There is no Undo.";
        }

        /// <summary>The same in a few words, for the file's row in the question.</summary>
        internal string Row(int newMeshes)
        {
            string row = "replaced by " + RemeshPipeline.Count(newMeshes, "mesh", "meshes");
            return lodLevels > 0 && collisionMeshes > 0 ? row + "; LODs and collision removed" :
                lodLevels > 0 ? row + "; LODs removed" : collisionMeshes > 0 ? row + "; collision removed" : row;
        }
    }
}
