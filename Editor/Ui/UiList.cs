// UiList.cs — a long list in a tab: a header of column titles, rows of one height,
// and only the rows in view drawn (a level lists thousands of objects).
//
//   UiList.Header(("State", StateColumn), ("Object", 0f), ("Seen", ShareColumn));
//   UiList.Rows(ref scroll, ref viewHeight, listed, DrawRow);
//
// A row draws itself inside UiList.Row(); its buttons are UiActions.Row.
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UiList
    {
        // Rows drawn past the view's edge, so a partly scrolled row is never missing.
        const int Margin = 2;

        /// <summary>The titles over the columns; a width of 0 takes the rest of the row.</summary>
        internal static void Header(params (string title, float width)[] columns)
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                foreach (var (title, width) in columns)
                {
                    if (title == null) GUILayout.Space(width);
                    else if (width > 0f) GUILayout.Label(title, EditorStyles.miniLabel, GUILayout.Width(width));
                    else GUILayout.Label(title, EditorStyles.miniLabel, GUILayout.ExpandWidth(true));
                }
                // The rows end at the list's scrollbar: the titles stay over their columns.
                GUILayout.Space(GUI.skin.verticalScrollbar.fixedWidth);
            }
        }

        /// <summary>The scope of one row, at the list's row height.</summary>
        internal static EditorGUILayout.HorizontalScope Row() => new EditorGUILayout.HorizontalScope(GUILayout.Height(UiTheme.RowHeight));

        /// <summary>
        /// The rows in a scroll view that fills what is left of the window (in a result pane
        /// stacked under the settings, where nothing is left to fill, UiTheme.StackedListHeight).
        /// <paramref name="scroll"/> and <paramref name="viewHeight"/> are the tab's to keep
        /// between draws (the height is measured on repaint).
        /// </summary>
        internal static void Rows<T>(ref Vector2 scroll, ref float viewHeight, IReadOnlyList<T> rows, Action<T> row)
        {
            // Up and down only: a row is made to fit the list's width, its name clipped before its numbers and buttons.
            scroll = EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView,
                UiColumns.ResultStacked ? GUILayout.Height(UiTheme.StackedListHeight) : GUILayout.ExpandHeight(true));
            InView(scroll.y, viewHeight, rows.Count, out int first, out int last);
            GUILayout.Space(first * UiTheme.RowHeight);
            for (int i = first; i < last; i++) row(rows[i]);
            GUILayout.Space((rows.Count - last) * UiTheme.RowHeight);
            EditorGUILayout.EndScrollView();
            if (Event.current.type != EventType.Repaint) return;
            float height = GUILayoutUtility.GetLastRect().height;
            if (height > 1f) viewHeight = height;
        }

        /// <summary>The rows [first, last) a view of this height shows at this scroll offset.</summary>
        internal static void InView(float scrollY, float viewHeight, int count, out int first, out int last)
        {
            first = Mathf.Clamp(Mathf.FloorToInt(scrollY / UiTheme.RowHeight), 0, count);
            int shown = Mathf.CeilToInt(Mathf.Max(0f, viewHeight) / UiTheme.RowHeight) + Margin;
            last = Mathf.Min(count, first + shown);
        }
    }
}
