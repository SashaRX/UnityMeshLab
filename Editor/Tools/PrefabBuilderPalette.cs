// PrefabBuilderPalette.cs — the colours Prefab Builder's Scene previews draw on the model, named in
// the tab's legend. They are no state of a row (UiTheme colours those): an edge kind or a problem
// stands out on any mesh.
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class PrefabBuilderPalette
    {
        // Edges preview
        internal static readonly Color Border = new Color(1f, 1f, 1f);
        internal static readonly Color UvSeam = new Color(1f, .9f, .2f);
        internal static readonly Color HardEdge = new Color(.3f, .5f, 1f);
        internal static readonly Color NonManifold = new Color(1f, .2f, .2f);
        internal static readonly Color UvFoldover = new Color(1f, .3f, .9f);
        internal static readonly Color Interior = new Color(.4f, .4f, .4f);

        // Problems preview
        internal static readonly Color Degenerate = new Color(1f, .16f, .16f);
        internal static readonly Color Weld = new Color(.16f, .86f, .86f);
        internal static readonly Color UnusedVertex = new Color(1f, .86f, .16f);
        internal static readonly Color Healthy = new Color(.24f, .71f, .31f);
    }
}
