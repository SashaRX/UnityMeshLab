// UiFlow.cs — what stands in a pane wider than one column of fields, laid out so
// that the pane's width is used and none of it is left empty beside a narrow block.
//
//   UiFlow.Fields    rows of fields in as many columns as fit the width, the columns
//                    sharing it evenly; a wide field grows with its column
//                    (UiFields.FieldWidth), as in a settings column dragged wider
//   UiFlow.Toolbars  two short rows of buttons: on one line, the first at the left
//                    and the second at the right, where the width holds both, else
//                    one under the other
//
// The rows go down a column before the next one starts, so that neighbours stay
// neighbours; the first columns take the rows that do not divide evenly. The width
// is the caller's to say (UiColumns.ResultWidth in a tab's result pane): a layout
// group does not know its width before it is laid out.
using System;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UiFlow
    {
        /// <summary>How many columns of fields a width holds: never more than there are rows, at least one.</summary>
        internal static int Columns(float width, int rows) =>
            Mathf.Clamp(Mathf.FloorToInt(width / UiTheme.SettingsWidth), 1, Mathf.Max(1, rows));

        /// <summary>The rows of one column out of <paramref name="columns"/>: the first columns take the remainder.</summary>
        internal static int RowsIn(int column, int columns, int rows) => rows / columns + (column < rows % columns ? 1 : 0);

        /// <summary>Whether two toolbars share a line in this width.</summary>
        internal static bool Joined(float width, float joinAt) => width >= joinAt;

        /// <summary>
        /// Draws <paramref name="rows"/> (a field each) in the columns <paramref name="width"/> holds.
        /// </summary>
        internal static void Fields(float width, params Action[] rows)
        {
            int columns = Columns(width, rows.Length);
            float each = Mathf.Floor(width / columns);
            int next = 0;
            using (new EditorGUILayout.HorizontalScope())
                for (int column = 0; column < columns; column++)
                {
                    int count = RowsIn(column, columns, rows.Length);
                    Column(each, rows, next, count);
                    next += count;
                }
        }

        static void Column(float width, Action[] rows, int first, int count)
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.Width(width)))
            {
                float outer = UiFields.BeginColumn(width);
                try
                {
                    for (int i = 0; i < count; i++) rows[first + i]();
                }
                finally
                {
                    UiFields.EndColumn(outer);
                }
            }
        }

        /// <summary>
        /// Two toolbars: <paramref name="left"/> and <paramref name="right"/> on one line with the free room between
        /// them in a width of at least <paramref name="joinAt"/>, else the second under the first, still at the right.
        /// </summary>
        internal static void Toolbars(float width, Action left, Action right, float joinAt = UiTheme.ToolbarJoinWidth)
        {
            if (Joined(width, joinAt))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    left();
                    GUILayout.FlexibleSpace();
                    right();
                }
                return;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                left();
                GUILayout.FlexibleSpace();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                right();
            }
        }
    }
}
