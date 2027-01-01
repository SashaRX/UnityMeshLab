// PreviewMeshSwaps: the previews that put a temporary mesh or material into a scene's MeshFilters and
// renderers while a tab shows its result (a tab registers itself while its swaps stand). Whatever is about
// to save, close or read the scene's meshes as the model's own (PreviewSafetyGuard on a scene or prefab
// save, a scene closing and play mode; UvToolHub before it rebuilds the context after Undo) puts them back
// first through RestoreAll, without naming any tab.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class PreviewMeshSwaps
    {
        static readonly Dictionary<object, Action<bool>> restores = new Dictionary<object, Action<bool>>();
        static readonly Dictionary<object, Action<Renderer, List<PreviewSafetyGuard.MaterialLayer>>> materialLayers =
            new Dictionary<object, Action<Renderer, List<PreviewSafetyGuard.MaterialLayer>>>();

        /// <summary>
        /// The mesh a preview put into the entry's MeshFilter over <paramref name="own"/>, the mesh the window shows for it:
        /// the same surface with the preview's colours (Baking's result). Null while no preview stands there, or for a mesh
        /// whose submeshes are others: its materials would fall on the wrong ones.
        /// </summary>
        internal static Mesh Worn(MeshEntry entry, Mesh own)
        {
            if (restores.Count == 0 || !own || entry == null || !entry.meshFilter) return null;
            var worn = entry.meshFilter.sharedMesh;
            // A preview's copy is saved nowhere; a tool's working mesh is the entry's own and stands in one of its fields.
            if (!worn || worn == own || !SavedNowhere(worn) || IsOwn(entry, worn)) return null;
            return worn.subMeshCount == own.subMeshCount ? worn : null;
        }

        static bool SavedNowhere(Mesh mesh) => (mesh.hideFlags & HideFlags.HideAndDontSave) == HideFlags.HideAndDontSave;

        static bool IsOwn(MeshEntry entry, Mesh mesh) => mesh == entry.originalMesh || mesh == entry.repackedMesh
            || mesh == entry.transferredMesh || mesh == entry.fbxMesh || mesh == entry.sceneEditMesh;

        /// <summary>
        /// Whether the entry's MeshFilter shows <paramref name="shown"/> as when it was read, or only what a preview or the
        /// window put there since. False once somebody else gave it another mesh, or none,
        /// or took the filter away.
        /// </summary>
        internal static bool StillShows(MeshEntry entry, Mesh shown)
        {
            // A mesh that was shown and is destroyed is no mesh that never was: only the reference tells them apart.
            var now = entry != null && entry.meshFilter ? entry.meshFilter.sharedMesh : null;
            if (!now) return ReferenceEquals(shown, null);
            return now == shown || SavedNowhere(now) || IsOwn(entry, now);
        }

        /// <summary>An owner's swaps stand in the scene; <paramref name="restore"/> puts the model's own back,
        /// and its argument says whether the owner may show its preview again once the caller is done.</summary>
        internal static void Register(object owner, Action<bool> restore,
            Action<Renderer, List<PreviewSafetyGuard.MaterialLayer>> collectMaterialLayers = null)
        {
            if (owner == null || restore == null) return;
            restores[owner] = restore;
            if (collectMaterialLayers != null) materialLayers[owner] = collectMaterialLayers;
        }

        /// <summary>An owner's swaps are gone.</summary>
        internal static void Unregister(object owner)
        {
            if (owner == null) return;
            restores.Remove(owner);
            materialLayers.Remove(owner);
        }

        /// <summary>The preview materials the owners put on <paramref name="renderer"/> and the slots they
        /// replaced, for PreviewMaterials.Original to unwind.</summary>
        internal static void CollectMaterialLayers(Renderer renderer, List<PreviewSafetyGuard.MaterialLayer> layers)
        {
            foreach (var collect in materialLayers.Values.ToList())
                collect(renderer, layers);
        }

        /// <summary>Every registered owner puts the model's own meshes and materials back. With
        /// <paramref name="showAgain"/> (a save, play mode) an owner shows its preview again afterwards; without
        /// it (another preview takes the model, a rebuild) it leaves the model to the caller.</summary>
        internal static void RestoreAll(bool showAgain)
        {
            foreach (var restore in restores.Values.ToList())
                restore(showAgain);
        }
    }
}
