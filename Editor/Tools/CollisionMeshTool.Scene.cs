// CollisionMeshTool.Scene.cs — the tab and the model: what the Scene view and the 3D view draw of the collision,
// and the row an object picked in the scene is. The picked row's colliders keep their colour and the others fade,
// so that a name in the tree and a shape on the model are found from either side.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class CollisionMeshTool
    {
        // ── The row of what is picked in the scene ──

        // The selection changed: after the window has read the model it may have brought.
        void PickFromScene()
        {
            var selected = Selection.activeTransform;
            if (selected != null && mode == CollisionMode.Parts) Later(() => PickNode(selected));
        }

        /// <summary>Picks the row of an object of the model shown and brings it into view; an object of no row picks none.</summary>
        internal void PickNode(Transform node)
        {
            if (node == null || ctx?.LodGroup == null || !node.IsChildOf(ctx.LodGroup.transform)) return;
            ReadRowsWhenStale();
            var row = RowOf(node);
            if (row == null) return;
            // Every row above it opens, and a search it does not answer to ends.
            foreach (string above in CollisionPlan.Lineage(row.path))
                if (above != row.path) foldedRows.Remove(above);
            ListRows();
            if (!shownRows.Contains(row))
            {
                rowSearch = "";
                ListRows();
            }
            UiKeys.Reveal(ref partsScroll, PartsHeight, shownRows.IndexOf(row));
            PickRow(row.path);
        }

        // The object's own row; for a collision mesh or another LOD level the row of the part of its name beside it;
        // else the first row above it.
        PartRow RowOf(Transform node)
        {
            var root = ctx.LodGroup.transform;
            for (var at = node; at != null; at = at != root ? at.parent : null)
            {
                var row = RowAt(root, at);
                if (row != null) return row;
                if (at.parent == null) continue;
                string key = MeshNaming.GroupKey(CollisionHierarchyAnalyzer.InstanceMesh(at.name) ?? at.name);
                for (int i = 0; i < at.parent.childCount; i++)
                {
                    var beside = at.parent.GetChild(i);
                    if (beside == at || MeshNaming.GroupKey(beside.name) != key) continue;
                    row = RowAt(root, beside);
                    if (row != null) return row;
                }
            }
            return null;
        }

        PartRow RowAt(Transform root, Transform node)
        {
            string path = CollisionPlan.Row(CollisionHierarchyAnalyzer.RelativePath(root, node));
            return partRows.Find(row => row.element < 0 && row.path == path);
        }

        // ── The picked row's colliders ──

        // The rows whose pieces keep their colour, and what they were read of: the pieces, the row, the joins.
        readonly HashSet<string> litRows = new HashSet<string>(StringComparer.Ordinal);
        (object pieces, int count, int result, string row, int joins) litOf;

        // Empty: nothing fades (the model's row is picked, or one with no collider of its own).
        HashSet<string> LitRows(List<Shown> pieces)
        {
            var of = ((object)pieces, pieces.Count, resultVersion, pickedRow, joinsRead);
            if (litOf.Equals(of)) return litRows;
            litOf = of;
            litRows.Clear();
            if (pickedRow.Length == 0) return litRows;
            // An element that goes with its mesh, and a mesh joined into another part, is shown by the collider it went into.
            string row = pickedRow;
            if (CollisionPlan.IsElement(row, out string mesh, out int element) && !CollisionPlan.IsApart(plan, mesh, element)) row = mesh;
            bool joined = hostOf.TryGetValue(row, out string host) && host != row;
            if (joined) row = host;
            foreach (var piece in pieces)
                if (joined ? piece.row == row : CollisionPlan.Lineage(piece.row).Contains(row)) litRows.Add(piece.row);
            return litRows;
        }

        static Color ColourOf(Shown piece, HashSet<string> lit) =>
            lit.Count == 0 || lit.Contains(piece.row) ? CollisionPalette.Of(piece.method) : CollisionPalette.Faded(piece.method);

        // The pieces in the Scene view, each in its method's colour. False when the result is not one of parts.
        bool DrawPiecesInScene()
        {
            var pieces = PiecesShown;
            // A preview that makes nothing is drawn as nothing: the result of the plan before is not drawn in its place.
            if (pieces.Count == 0) return PreviewShown;
            var lit = LitRows(pieces);
            foreach (var piece in pieces)
                using (new Handles.DrawingScope(ColourOf(piece, lit),
                           piece.source != null ? piece.source.localToWorldMatrix : ctx.LodGroup.transform.localToWorldMatrix))
                    Handles.DrawLines(piece.lines);
            return true;
        }

        bool DrawPiecesIn3D(MeshViewport3D view, bool behind)
        {
            var pieces = PiecesShown;
            if (pieces.Count == 0) return PreviewShown;
            var lit = LitRows(pieces);
            for (int i = 0; i < pieces.Count; i++)
            {
                var colour = ColourOf(pieces[i], lit);
                view.DrawLineMesh(ShownWire(i), ctx.PreviewMatrix(pieces[i].source), behind ? CollisionPalette.Behind(colour) : colour);
            }
            return true;
        }

        /// <summary>A piece's edges as the mesh of lines the 3D view draws: made once, the same until the result, or the preview, is given up.</summary>
        internal Mesh ShownWire(int index)
        {
            var piece = PiecesShown[index];
            if (!piece.wire) piece.wire = WireOf(piece.lines);
            return piece.wire;
        }

        // Pairs of points as a mesh of lines: the 3D view builds a piece's ribbons once for it, not on every repaint.
        static Mesh WireOf(Vector3[] lines)
        {
            var indices = new int[lines.Length];
            for (int i = 0; i < indices.Length; i++) indices[i] = i;
            var wire = new Mesh { name = "CollisionPiece_Wire", hideFlags = HideFlags.HideAndDontSave, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            wire.vertices = lines;
            wire.SetIndices(indices, MeshTopology.Lines, 0);
            return wire;
        }

        // ── The picked element ──

        // The picked element's box, where its elements were found: what "Element 7" is, on the model.
        bool PickedElement(out ElementList list, out int element)
        {
            list = null;
            element = -1;
            return mode == CollisionMode.Parts && CollisionPlan.IsElement(pickedRow, out string meshRow, out element) &&
                   elementsOf.TryGetValue(meshRow, out list) && element < list.count;
        }

        void DrawPickedElementInScene()
        {
            if (!PickedElement(out var list, out int element)) return;
            var matrix = list.node != null ? list.node.localToWorldMatrix : ctx.LodGroup.transform.localToWorldMatrix;
            using (new Handles.DrawingScope(UiTheme.TreePicked(true), matrix))
                Handles.DrawWireCube((list.min[element] + list.max[element]) * .5f, list.max[element] - list.min[element]);
        }

        readonly List<Vector3> elementBox = new List<Vector3>(24);

        void DrawPickedElementIn3D(MeshViewport3D view)
        {
            if (!PickedElement(out var list, out int element)) return;
            Vector3 min = list.min[element], max = list.max[element];
            elementBox.Clear();
            // The box's twelve edges: from each corner along each axis it is the low end of.
            for (int corner = 0; corner < 8; corner++)
                for (int axis = 0; axis < 3; axis++)
                {
                    if ((corner & (1 << axis)) != 0) continue;
                    int far = corner | (1 << axis);
                    elementBox.Add(new Vector3((corner & 1) != 0 ? max.x : min.x, (corner & 2) != 0 ? max.y : min.y, (corner & 4) != 0 ? max.z : min.z));
                    elementBox.Add(new Vector3((far & 1) != 0 ? max.x : min.x, (far & 2) != 0 ? max.y : min.y, (far & 4) != 0 ? max.z : min.z));
                }
            view.DrawLines(elementBox, ctx.PreviewMatrix(list.node), UiTheme.TreePicked(true));
        }

        // ── The result as the views draw it ──

        void EnsurePreviewMeshes()
        {
            if (previewMeshes.Count == generatedMeshes.Count) return;
            foreach (var mesh in generatedMeshes)
            {
                var copy = UnityEngine.Object.Instantiate(mesh);
                copy.hideFlags = HideFlags.HideAndDontSave;
                copy.RecalculateNormals();
                previewMeshes.Add(copy);
                previewVertices.Add(mesh.vertices);
                previewEdges.Add(MeshViewport3D.EdgeIndices(mesh).ToArray());
            }
        }

        // The hub's LOD row shows the model's level pressed under the collision's wire, not the hulls alone.
        public void OnPreviewLodPicked(int lod)
        {
            previewSource = true;
        }

        public bool Get3DContent(List<MeshViewport3D.Item> items)
        {
            if (ctx?.LodGroup == null) return false;
            // Under the preview's lines stands the source LOD, before the first Generate too: the result's surfaces
            // are of the plan before, and the window's own choice of level and group is not what the parts are made of.
            bool previewed = PreviewShown;
            if (generatedMeshes.Count == 0 && !previewed) return false;
            EnsurePreviewMeshes();
            if (previewSource || previewed)
            {
                // The level the hub's LOD row shows (the source LOD by default), so the row switches this view too.
                foreach (var entry in ctx.MeshEntries)
                    if (entry.include && entry.lodIndex == ctx.PreviewLod)
                        items.Add(new MeshViewport3D.Item(entry.originalMesh ?? entry.fbxMesh,
                            ctx.PreviewMatrix(entry.renderer ? entry.renderer.transform : null),
                            entry.renderer != null ? entry.renderer.sharedMaterials : null));
            }
            else
            {
                int i = 0;
                foreach (var result in lastResults)
                    for (int h = 0; h < result.hullCount; ++h, ++i)
                        items.Add(new MeshViewport3D.Item(previewMeshes[i], PreviewMatrix(result)));
            }
            return true;
        }

        public void OnDraw3D(MeshViewport3D view)
        {
            // The toolbar's choice is for this view alone: it stands there from the next pass on.
            if (!drawnIn3D && !toolbarIn3D) Repaint();
            drawnIn3D = true;
            if (ctx?.LodGroup == null) return;
            // Over the model the edges are drawn twice: faintly through it first, then in full where nothing stands before
            // them. With the collision alone on screen, or X-Ray on, once is enough.
            bool xray = view.XRay;
            if (!xray && (previewSource || PreviewShown))
            {
                try
                {
                    view.XRay = true;
                    DrawCollisionIn3D(view, true);
                }
                finally { view.XRay = false; }
            }
            DrawCollisionIn3D(view, false);
            DrawPickedElementIn3D(view);
        }

        // A result of parts is drawn piece by piece, each in its method's colour; the other modes' hull by hull.
        void DrawCollisionIn3D(MeshViewport3D view, bool behind)
        {
            if (DrawPiecesIn3D(view, behind)) return;
            int i = 0;
            foreach (var result in lastResults)
                for (int h = 0; h < result.hullCount; ++h, ++i)
                {
                    var colour = UvCanvasView.pal[i % UvCanvasView.pal.Length];
                    view.DrawWire(generatedMeshes[i], PreviewMatrix(result), behind ? CollisionPalette.Behind(colour) : colour);
                }
        }

        public override void OnSceneGUI(SceneView sv)
        {
            if (ctx?.LodGroup == null || Event.current.type != EventType.Repaint) return;
            DrawPickedElementInScene();
            if (DrawPiecesInScene()) return;
            if (generatedMeshes.Count == 0) return;
            EnsurePreviewMeshes();
            int i = 0;
            foreach (var result in lastResults)
                for (int h = 0; h < result.hullCount; ++h, ++i)
                    using (new Handles.DrawingScope(UvCanvasView.pal[i % UvCanvasView.pal.Length], SourceMatrix(result)))
                        Handles.DrawLines(previewVertices[i], previewEdges[i]);
        }

        // ── Toolbar ──

        // Whether the last repaint drew the model and not the UV layout, and what the toolbar goes by in this pass.
        bool drawnIn3D, toolbarIn3D;

        public override void OnDrawToolbarExtra()
        {
            if (Event.current.type == EventType.Layout) toolbarIn3D = drawnIn3D;
            else if (Event.current.type == EventType.Repaint) drawnIn3D = false;
            if (!toolbarIn3D || ctx?.LodGroup == null) return;
            bool previewed = PreviewShown;
            string blocked = previewed ? "The preview is drawn on the model" : generatedMeshes.Count == 0 ? "Nothing is made yet: press Generate" : null;
            bool model = previewed || previewSource;
            using (new EditorGUI.DisabledScope(blocked != null))
            {
                if (UiToolbar.Pick(model, "Model + Collision",
                        UiActions.Tooltip("The model, with the edges of its collision over it: whether the collision follows it.", blocked))) previewSource = true;
                UiToolbarRows.NextPart();
                if (UiToolbar.Pick(!model, "Collision Only",
                        UiActions.Tooltip("The collision meshes alone, as surfaces: what the game will collide with.", blocked))) previewSource = false;
            }
        }
    }
}
