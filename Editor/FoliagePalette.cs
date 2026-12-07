// FoliagePalette.cs — the colours the Foliage Normals tab draws on its model in the 3D view
// that are no state of the interface: the proxy's surface, the normals before and after the
// transfer, the sample points. One place, so the tab's file names a colour and never mixes one.
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class FoliagePalette
    {
        /// <summary>The proxy's (or the Scatter spheres') surface over the model; its alpha is the tab's opacity.</summary>
        internal static Color ProxySurface(float opacity) => new Color(.05f, .8f, 1f, Mathf.Clamp01(opacity));

        /// <summary>A normal as the model had it, and as the transfer leaves it.</summary>
        internal static readonly Color NormalBefore = Color.cyan;
        internal static readonly Color NormalAfter = Color.yellow;

        /// <summary>The points Scatter took on the foliage faces.</summary>
        internal static readonly Color Samples = Color.green;
    }
}
