// PreviewMeshSwaps: the previews that put a temporary mesh or material into a scene's MeshFilters and
// renderers while a tab shows its result (a tab registers itself while its swaps stand). Whatever is about
// to save, close or read the scene's meshes as the model's own (PreviewSafetyGuard on a scene or prefab
// save, a scene closing and play mode; UvToolHub before it rebuilds the context after Undo) puts them back
// first through RestoreAll, without naming any tab.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class PreviewMeshSwaps
    {
        static readonly Dictionary<object, Action<bool>> restores = new Dictionary<object, Action<bool>>();
        static readonly Dictionary<object, Action<Renderer, List<PreviewSafetyGuard.MaterialLayer>>> materialLayers =
            new Dictionary<object, Action<Renderer, List<PreviewSafetyGuard.MaterialLayer>>>();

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

        /// <summary>Every registered owner puts the model's own meshes and materials back. With
        /// <paramref name="showAgain"/> (a save, play mode) an owner shows its preview again afterwards; without
        /// it (another preview takes the model, a rebuild) it leaves the model to the caller.</summary>
        /// <summary>The preview materials the owners put on <paramref name="renderer"/> and the slots they
        /// replaced, for UvToolHub.OriginalPreviewMaterials to unwind.</summary>
        internal static void CollectMaterialLayers(Renderer renderer, List<PreviewSafetyGuard.MaterialLayer> layers)
        {
            foreach (var collect in materialLayers.Values.ToList())
                collect(renderer, layers);
        }

        internal static void RestoreAll(bool showAgain)
        {
            foreach (var restore in restores.Values.ToList())
                restore(showAgain);
        }
    }
}
