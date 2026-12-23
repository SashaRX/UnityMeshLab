// VisibilityRendererSwitch.cs — how the Visibility tab takes an object out of the picture and brings it back: its renderer
// turned off, or, to keep a roof keeping the sun out, left on as a caster of shadows only (Cast Shadows: Shadows Only, which
// a run leaves out as it does a renderer turned off). Undo and the prefab override are the caller's.

using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    internal static class VisibilityRendererSwitch
    {
        /// <summary>Whether the renderer draws its mesh: on, and not there for its shadow alone.</summary>
        internal static bool Shows(Renderer renderer) =>
            renderer != null && renderer.enabled && renderer.shadowCastingMode != ShadowCastingMode.ShadowsOnly;

        /// <summary>Takes the renderer's mesh out of the picture; with keepShadow, one that casts a shadow goes on casting it.</summary>
        internal static void Hide(Renderer renderer, bool keepShadow)
        {
            if (keepShadow && renderer.enabled && renderer.shadowCastingMode != ShadowCastingMode.Off)
                renderer.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            else renderer.enabled = false;
        }

        /// <summary>
        /// Shows the renderer again. former: the shadow mode it had before Hide kept its shadow alone; not known
        /// (Shadows Only itself): the usual one, On.
        /// </summary>
        internal static void Show(Renderer renderer, ShadowCastingMode former)
        {
            renderer.enabled = true;
            if (renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                renderer.shadowCastingMode = former == ShadowCastingMode.ShadowsOnly ? ShadowCastingMode.On : former;
        }
    }
}
