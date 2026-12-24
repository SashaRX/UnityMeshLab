// PrefabBuilderPalette.cs — the colours LOD Setup's Edges and Problems previews draw on the model
// (PrefabBuilderPreview), the ones the tab's legend names them by. They are no state of a row (UiTheme
// colours those): an edge kind or a problem stands out on any mesh.
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class PrefabBuilderPalette
    {
        // Edges preview: whole here, as the legend shows them; the lines on the model let it through
        internal static readonly Color Border = new Color(1f, 1f, 1f);
        internal static readonly Color UvSeam = new Color(1f, .9f, .2f);
        internal static readonly Color HardEdge = new Color(.3f, .5f, 1f);
        internal static readonly Color NonManifold = new Color(1f, .2f, .2f);
        internal static readonly Color UvFoldover = new Color(1f, .3f, .9f);
        internal static readonly Color Interior = new Color(.4f, .4f, .4f);

        // Problems preview: written into the vertices' colours
        internal static readonly Color32 Healthy = new Color32(60, 180, 80, 255);
        internal static readonly Color32 Degenerate = new Color32(255, 40, 40, 255);
        internal static readonly Color32 Weld = new Color32(40, 220, 220, 255);
        internal static readonly Color32 SmallFace = new Color32(255, 150, 30, 255);
        internal static readonly Color32 ShortEdge = new Color32(230, 60, 230, 255);

        // and the dot on a vertex no face uses
        internal static readonly Color UnusedVertex = new Color(1f, .86f, .16f);
    }
}
