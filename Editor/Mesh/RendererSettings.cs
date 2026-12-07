// RendererSettings.cs — copying a renderer's rendering settings onto another renderer,
// the one implementation behind the FBX export hierarchy, LOD generation and
// split/merge (each used to carry its own subset).
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class RendererSettings
    {
        /// <summary>
        /// Copies shadows, probes, motion vectors, occlusion, layers, priority and (for
        /// MeshRenderers) the lightmap settings from <paramref name="src"/> to
        /// <paramref name="dst"/>. With <paramref name="includeMaterials"/> the material
        /// array comes along too, unless the source currently wears a preview shader (a
        /// checker or shell-colour preview must never end up in a saved asset).
        /// </summary>
        internal static void Copy(Renderer src, Renderer dst, bool includeMaterials = true)
        {
            if (src == null || dst == null) return;

            if (includeMaterials)
            {
                var srcMats = src.sharedMaterials;
                bool hasPreviewMat = false;
                for (int i = 0; i < srcMats.Length; i++)
                {
                    var m = srcMats[i];
                    string shaderName = m != null && m.shader != null ? m.shader.name : null;
                    if (CheckerTexturePreview.IsPreviewShader(shaderName)) { hasPreviewMat = true; break; }
                }
                if (!hasPreviewMat) dst.sharedMaterials = srcMats;
            }

            Capture(src)(dst);
        }

        /// <summary>
        /// Whether two renderers draw alike: the same layer and static flags on their objects and the
        /// same shadow, probe, motion vector, occlusion, rendering layer, priority and GI settings.
        /// Each renderer's own place in the lightmaps and its probe anchor are not compared.
        /// </summary>
        internal static bool DrawAlike(Renderer a, Renderer b)
        {
            if (a.gameObject.layer != b.gameObject.layer
                || UnityEditor.GameObjectUtility.GetStaticEditorFlags(a.gameObject) != UnityEditor.GameObjectUtility.GetStaticEditorFlags(b.gameObject))
                return false;
            if (a.shadowCastingMode != b.shadowCastingMode || a.receiveShadows != b.receiveShadows
                || a.lightProbeUsage != b.lightProbeUsage || a.reflectionProbeUsage != b.reflectionProbeUsage
                || a.motionVectorGenerationMode != b.motionVectorGenerationMode || a.allowOcclusionWhenDynamic != b.allowOcclusionWhenDynamic
                || a.renderingLayerMask != b.renderingLayerMask || a.rendererPriority != b.rendererPriority)
                return false;
            return !(a is MeshRenderer ma && b is MeshRenderer mb) || (ma.receiveGI == mb.receiveGI && ma.stitchLightmapSeams == mb.stitchLightmapSeams);
        }

        /// <summary>
        /// The settings <see cref="Copy"/> carries (materials aside), read from <paramref name="src"/>
        /// now: the returned action gives them to a renderer later, after <paramref name="src"/> may be gone.
        /// </summary>
        internal static System.Action<Renderer> Capture(Renderer src)
        {
            var shadowCastingMode = src.shadowCastingMode;
            bool receiveShadows = src.receiveShadows, allowOcclusionWhenDynamic = src.allowOcclusionWhenDynamic;
            var lightProbeUsage = src.lightProbeUsage;
            var reflectionProbeUsage = src.reflectionProbeUsage;
            var probeAnchor = src.probeAnchor;
            var motionVectorGenerationMode = src.motionVectorGenerationMode;
            uint renderingLayerMask = src.renderingLayerMask;
            int rendererPriority = src.rendererPriority, lightmapIndex = src.lightmapIndex, realtimeLightmapIndex = src.realtimeLightmapIndex;
            var mesh = src as MeshRenderer;
            // Read now: the source may be gone (a prefab's contents unloaded) when the action runs.
            bool isMesh = mesh != null;
            var receiveGI = mesh != null ? mesh.receiveGI : default;
            float scaleInLightmap = mesh != null ? mesh.scaleInLightmap : 1f;
            bool stitchLightmapSeams = mesh != null && mesh.stitchLightmapSeams;
            var lightmapScaleOffset = mesh != null ? mesh.lightmapScaleOffset : default;
            var realtimeLightmapScaleOffset = mesh != null ? mesh.realtimeLightmapScaleOffset : default;
            return dst =>
            {
                dst.shadowCastingMode = shadowCastingMode;
                dst.receiveShadows = receiveShadows;
                dst.lightProbeUsage = lightProbeUsage;
                dst.reflectionProbeUsage = reflectionProbeUsage;
                dst.probeAnchor = probeAnchor;
                dst.motionVectorGenerationMode = motionVectorGenerationMode;
                dst.allowOcclusionWhenDynamic = allowOcclusionWhenDynamic;
                dst.renderingLayerMask = renderingLayerMask;
                dst.rendererPriority = rendererPriority;
                dst.lightmapIndex = lightmapIndex;
                dst.realtimeLightmapIndex = realtimeLightmapIndex;
                if (isMesh && dst is MeshRenderer dstMr)
                {
                    dstMr.receiveGI = receiveGI;
                    dstMr.scaleInLightmap = scaleInLightmap;
                    dstMr.stitchLightmapSeams = stitchLightmapSeams;
                    dstMr.lightmapScaleOffset = lightmapScaleOffset;
                    dstMr.realtimeLightmapScaleOffset = realtimeLightmapScaleOffset;
                }
            };
        }
    }
}
