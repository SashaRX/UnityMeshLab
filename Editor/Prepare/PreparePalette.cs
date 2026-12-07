// PreparePalette.cs — the Prepare tab's Scene view colours that are no state: a finding drawn on the model.

using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class PreparePalette
    {
        /// <summary>The faces a finding is about, and their outline, its edges and its vertices.</summary>
        internal static readonly Color FindingFill = new Color(1f, .15f, .15f, .45f);
        internal static readonly Color FindingLine = new Color(1f, .9f, .1f, 1f);
    }
}
