// CleanupPalette.cs — the colours Cleanup draws on the model in the 3D and UV previews, where
// Show puts a check row's problems. They are no state of a row (UiTheme colours those): a
// problem's edges and points stand out on any mesh.
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class CleanupPalette
    {
        /// <summary>A problem's edges and faces.</summary>
        internal static readonly Color ProblemLine = new Color(1f, .25f, .2f, 1f);
        /// <summary>A problem's vertices.</summary>
        internal static readonly Color ProblemPoint = new Color(1f, .85f, .1f, 1f);
    }
}
