// UvToolHub.MeshGroups.cs — the list of meshes beside the canvas while UV2 Transfer packs an atlas per mesh.
//
// With "Atlas per mesh" on (UvToolContext.RepackPerMesh) every mesh, its LODs together, has a UV2
// atlas of its own over the whole [0,1] square, so the canvas would draw them all on top of each
// other. The list at the right of the canvas picks the one atlas to look at, or all of them. It
// stands behind a divider the user drags (UiSplit, the width kept per project by UiSizes), and the
// window never pushes it out: a narrow canvas column shares itself between the canvas and the list.
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class UvToolHub
    {
        internal const string MeshGroupPanelKey = "Hub.MeshGroups";
        internal const float MeshGroupPanelDefault = 230f;
        internal const float MeshGroupPanelMin = 110f;
        internal const float MeshGroupPanelMax = 480f;
        // The canvas keeps this much beside the list while the column has room for both.
        internal const float MeshGroupCanvasMin = 160f;

        const string MeshGroupPanelTooltip =
            "Atlas per mesh is on (UV2 Transfer, over the Meshes list): every mesh, its LODs together, has a UV2 atlas of its own "
            + "over the whole [0,1] square, so the canvas would draw them on top of each other. "
            + "Pick a mesh to see its atlas alone, or All to see them together. "
            + "Turn Atlas per mesh off to pack every mesh into one shared atlas; the list then goes.";

        Vector2 meshGroupScroll;
        const string MeshGroupKeys = "Hub.MeshGroups";
        // The mesh to scroll into view at the next repaint (a key picked it); -1: none.
        int meshGroupReveal = -1;

        static float MeshGroupPanelWanted => UiSizes.Get(MeshGroupPanelKey, MeshGroupPanelDefault);

        /// <summary>
        /// The list's width in a canvas column <paramref name="column"/> wide, the user having asked for
        /// <paramref name="wanted"/>: what they asked within its limits, as much as leaves the canvas its
        /// least; in a column too narrow for both, half of it. Never nothing while the column has width.
        /// </summary>
        internal static float MeshGroupPanelWidth(float column, float wanted)
        {
            float width = Mathf.Clamp(wanted, MeshGroupPanelMin, MeshGroupPanelMax);
            float room = column - UiTheme.SplitWidth - MeshGroupCanvasMin;
            if (room >= MeshGroupPanelMin) return Mathf.Min(width, room);
            return Mathf.Max(0f, Mathf.Min(width, (column - UiTheme.SplitWidth) * .5f));
        }

        /// <summary>The canvas's width beside a list <paramref name="panel"/> wide: the rest of the column.</summary>
        internal static float MeshGroupCanvasWidth(float column, float panel) =>
            Mathf.Max(0f, column - UiTheme.SplitWidth - panel);

        // The divider between the canvas and the list. It reads the canvas's width (the pane on its left)
        // and keeps the list's, so the list keeps its width while the window changes.
        void DrawMeshGroupDivider(float column, float panel)
        {
            float canvasWidth = MeshGroupCanvasWidth(column, panel);
            float reset = MeshGroupCanvasWidth(column, MeshGroupPanelDefault);
            bool changed = UiSplit.Vertical(ref canvasWidth, reset, out bool released);
            if (!changed && !released) return;
            float wanted = changed ? column - UiTheme.SplitWidth - canvasWidth : panel;
            UiSizes.Set(MeshGroupPanelKey, Mathf.Clamp(wanted, MeshGroupPanelMin, MeshGroupPanelMax), released);
            Repaint();
        }

        void DrawMeshGroupPanel(float width)
        {
            var groupKeys = ctx.BuildGroupKeys(ctx.PreviewLod);
            if (groupKeys.Count <= 1) { ctx.IsolatedMeshGroup = -1; return; }

            // The stored key → its index in this LOD (-1 when the LOD has no such mesh: All).
            if (!string.IsNullOrEmpty(ctx.IsolatedMeshGroupKey))
                ctx.IsolatedMeshGroup = groupKeys.IndexOf(ctx.IsolatedMeshGroupKey);

            using (new EditorGUILayout.VerticalScope(GUILayout.Width(width), GUILayout.ExpandHeight(true)))
            {
                GUILayout.Label(new GUIContent("Atlas per mesh", MeshGroupPanelTooltip), EditorStyles.boldLabel);
                UiStatus.Note(groupKeys.Count + " meshes, a UV2 atlas each. Pick one to see it alone.");
                EditorGUILayout.Space(UiTheme.RowGap);

                float chipWidth = Mathf.Max(0f, width - UiTheme.SwatchSize - 2f * UiTheme.RowGap - GUI.skin.verticalScrollbar.fixedWidth);
                bool all = ctx.IsolatedMeshGroup < 0;
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(UiTheme.SwatchSize + UiTheme.RowGap);
                    if (UiActions.Chip(ref all, "All", "Every mesh's atlas together, on top of each other.", width: chipWidth) && all)
                    {
                        UiKeys.Claim(MeshGroupKeys);
                        IsolateMeshGroup(-1, null);
                    }
                }

                meshGroupScroll = EditorGUILayout.BeginScrollView(meshGroupScroll);
                for (int i = 0; i < groupKeys.Count; i++)
                {
                    string key = groupKeys[i];
                    bool on = ctx.IsolatedMeshGroup == i;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        // The mesh's colour, as LOD Setup's hierarchy shows the same mesh.
                        Rect swatch = GUILayoutUtility.GetRect(UiTheme.SwatchSize, UiTheme.RowButtonHeight,
                            GUILayout.Width(UiTheme.SwatchSize));
                        if (Event.current.type == EventType.Repaint)
                            EditorGUI.DrawRect(new Rect(swatch.x, swatch.y + (swatch.height - UiTheme.SwatchSize) * .5f,
                                UiTheme.SwatchSize, UiTheme.SwatchSize), MeshGroupColors.GetColor(key));
                        GUILayout.Space(UiTheme.RowGap);
                        if (UiActions.Chip(ref on, key, key + ": its atlas alone. Click again for All. Up / Down: the mesh above or below.", width: chipWidth))
                        {
                            UiKeys.Claim(MeshGroupKeys);
                            IsolateMeshGroup(on ? i : -1, on ? key : null);
                        }
                    }
                    // A mesh picked by a key is scrolled into view; the scroll view takes it on the next pass.
                    if (i == meshGroupReveal && Event.current.type == EventType.Repaint)
                    {
                        GUI.ScrollTo(GUILayoutUtility.GetLastRect());
                        meshGroupReveal = -1;
                        Repaint();
                    }
                }
                EditorGUILayout.EndScrollView();
                // Up / Down walk the meshes, All standing above the first; Home is All, End the last mesh.
                var pressed = UiKeys.Read(MeshGroupKeys);
                if (UiKeys.Moves(pressed))
                {
                    int next = UiKeys.Step(pressed, ctx.IsolatedMeshGroup + 1, groupKeys.Count + 1, 10) - 1;
                    if (next != ctx.IsolatedMeshGroup)
                    {
                        IsolateMeshGroup(next, next >= 0 ? groupKeys[next] : null);
                        meshGroupReveal = next;
                        if (next < 0) meshGroupScroll.y = 0f;
                    }
                    UiKeys.Use(MeshGroupKeys);
                }
            }
        }

        void IsolateMeshGroup(int index, string key)
        {
            ctx.IsolatedMeshGroup = index;
            ctx.IsolatedMeshGroupKey = key;
            Repaint();
        }
    }
}
