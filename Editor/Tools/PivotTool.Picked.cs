// PivotTool.Picked.cs — the reStruct tab: the rows picked in the tree, shown on the model in Mesh Lab's 3D view. Their
// meshes are lit over the others and, fainter, through them: a collision mesh lies inside the body or over it, and a pivot's
// cross alone does not say which part is picked.

using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class PivotTool
    {
        // A mesh of more triangles than this is lit without its edges: they would cover it.
        const int PickedEdgesLimit = 4000;

        // The draft's row of each model node, for the draft and the read it was made for.
        readonly Dictionary<Transform, int> rowOf = new Dictionary<Transform, int>();
        (PivotHierarchyDraft draft, PivotTarget target) rowsFor;

        void ReadRows()
        {
            if (ReferenceEquals(rowsFor.draft, draft) && ReferenceEquals(rowsFor.target, target)) return;
            rowsFor = (draft, target);
            rowOf.Clear();
            foreach (var item in draft.Items)
                if (item.source >= 0 && item.source < target.nodes.Count && target.nodes[item.source].model != null)
                    rowOf[target.nodes[item.source].model] = item.id;
        }

        /// <summary>
        /// The meshes (places in <see cref="PivotTarget.shown"/>) of the rows picked in the tree: a row's own and those below
        /// it, as the tree stands now. None where that is no part of the model: its root, or every mesh it has.
        /// </summary>
        internal List<int> PickedMeshes()
        {
            var found = new List<int>();
            if (target == null || draft == null || !ReferenceEquals(draftOf, target)) return found;
            ReadRows();
            for (int k = 0; k < target.shown.Count && k < target.shownSource.Count; k++)
            {
                var source = target.shownSource[k];
                if (target.shown[k].mesh != null && source != null && rowOf.TryGetValue(source, out int row) && UnderPicked(row)) found.Add(k);
            }
            if (found.Count == target.shown.Count) found.Clear();
            return found;
        }

        // The root is no part: with it picked the whole model would be lit all the time.
        bool UnderPicked(int row)
        {
            while (row > 0 && row < draft.Items.Count)
            {
                if (picked.Contains(row)) return true;
                row = draft.Items[row].parent;
            }
            return false;
        }

        // A mesh of another LOD than the one shown is lit too: the row picked is the question, and this says where it is.
        // The pieces' colours say what is picked themselves.
        void DrawPickedIn3D(MeshViewport3D view)
        {
            if (ElementsShown) return;
            bool xray = view.XRay;
            try
            {
                foreach (int k in PickedMeshes())
                {
                    if (ShownHidden(target.shownSource[k])) continue;
                    var (mesh, rootFromNode, _) = target.shown[k];
                    view.XRay = true;
                    view.DrawHighlightMesh(mesh, rootFromNode, PivotPalette.PickedBehind);
                    if (MeshInspection.TriangleCount(mesh) <= PickedEdgesLimit) view.DrawWire(mesh, rootFromNode, PivotPalette.PickedEdge);
                    view.XRay = false;
                    view.DrawHighlightMesh(mesh, rootFromNode, PivotPalette.Picked);
                }
            }
            finally { view.XRay = xray; }
        }
    }
}
