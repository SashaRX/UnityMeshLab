// PreviewMaterials: a renderer's authored materials under the layers the previews put over them (the
// checker, the shell colours, a tab's mesh swaps, the lightmap preview of every open Mesh Lab window).
// Libraries that save or copy a renderer ask here, never the hub window.
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class PreviewMaterials
    {
        /// <summary>
        /// Resolves checker, shell and lightmap layers across open windows without altering the live preview.
        /// </summary>
        /// <param name="renderer">The renderer whose authored materials are requested.</param>
        /// <param name="forAssetWrite">
        /// When true, preserves later assignments and the live slot count; otherwise uses captured authored slots.
        /// </param>
        /// <returns>Material slots with known preview layers unwound.</returns>
        internal static Material[] Original(Renderer renderer, bool forAssetWrite = false)
        {
            // Different preview systems, and different Mesh Lab windows, can put
            // their layers on one renderer. Collect every layer and unwind them
            // transitively; stopping at the first system can return another
            // preview material as the authored one.
            var layers = new List<PreviewSafetyGuard.MaterialLayer>();
            CheckerTexturePreview.CollectMaterialLayers(renderer, layers);
            ShellColorModelPreview.CollectMaterialLayers(renderer, layers);
            PreviewMeshSwaps.CollectMaterialLayers(renderer, layers);
            if (PreviewSafetyGuard.HasLightmapPreviewLayers)
            {
                foreach (var hub in Resources.FindObjectsOfTypeAll<UvToolHub>())
                    hub.CollectLightmapPreviewLayers(renderer, layers);
            }
            return PreviewSafetyGuard.ResolveOriginalMaterials(renderer.sharedMaterials, layers, forAssetWrite);
        }
    }
}
