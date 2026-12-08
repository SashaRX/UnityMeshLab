// PreviewMeshSwaps: the previews that put a temporary mesh or material into a scene's MeshFilters and
// renderers while a tab shows its result (a tab registers itself while its swaps stand). Whatever is about
// to save, close or read the scene's meshes as the model's own (PreviewSafetyGuard on a scene or prefab
// save, a scene closing and play mode; UvToolHub before it rebuilds the context after Undo) puts them back
// first through RestoreAll, without naming any tab.
using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal static class PreviewMeshSwaps
    {
        static readonly Dictionary<object, Action<bool>> restores = new Dictionary<object, Action<bool>>();

        /// <summary>An owner's swaps stand in the scene; <paramref name="restore"/> puts the model's own back,
        /// and its argument says whether the owner may show its preview again once the caller is done.</summary>
        internal static void Register(object owner, Action<bool> restore)
        {
            if (owner != null && restore != null) restores[owner] = restore;
        }

        /// <summary>An owner's swaps are gone.</summary>
        internal static void Unregister(object owner)
        {
            if (owner != null) restores.Remove(owner);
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
