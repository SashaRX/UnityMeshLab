// UiList.cs — a long list in a tab: a header of column titles, rows of one height,
// and only the rows in view drawn (a level lists thousands of objects).
//
//   UiList.Header(("State", StateColumn), ("Object", 0f), ("Seen", ShareColumn));
//   UiList.Rows(ref scroll, ref viewHeight, listed, DrawRow);
//
// A row draws itself inside UiList.Row(); its buttons are UiActions.Row.
//
// A list of more than a few rows is ordered by its columns: the header takes the
// tab's UiSort, a title that orders is a button with ↕ after it, ▲ or ▼ while the
// list is ordered by it (a click: ascending, again: descending, a third: the
// list's own order back), and the tab compares two rows through UiSort.Order.
//
//   if (UiList.Header(ref state.sort, ("State", StateColumn, true), ("Object", 0f, true), (null, ActionsColumn, false)))
//       listDirty = true;
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// What a list is ordered by: a column, named by its title (a list has other columns in a narrow pane than in a wide
    /// one), and the direction. The default is the list's own order. A tab keeps it with its preferences.
    /// </summary>
    [Serializable]
    internal struct UiSort
    {
        internal const string Unsorted = "↕", Ascending = "▲", Descending = "▼";

        /// <summary>The title of the column the list is ordered by; empty: the list's own order.</summary>
        public string by;
        public bool descending;

        internal bool Active => !string.IsNullOrEmpty(by);

        internal bool By(string title) => Active && by == title;

        /// <summary>A click on a column's title: ascending by it, a second click descending, a third the list's own order.</summary>
        internal UiSort Clicked(string title)
        {
            if (!By(title)) return new UiSort { by = title };
            return descending ? default : new UiSort { by = title, descending = true };
        }

        /// <summary>A comparison of two rows by the column, turned for the direction.</summary>
        internal int Order(int comparison) => descending ? -comparison : comparison;

        /// <summary>What stands after a title that orders: ▲ or ▼ while the list is ordered by it, ↕ otherwise.</summary>
        internal string Mark(string title)
        {
            if (!By(title)) return Unsorted;
            return descending ? Descending : Ascending;
        }
    }

    internal static class UiList
    {
        // Rows drawn past the view's edge, so a partly scrolled row is never missing.
        const int Margin = 2;

        const string SortHelp = "Click: order the list by this column. Again: the other way round. A third time: the list's own order.";

        static GUIStyle sortStyle;

        // A title that orders the list is a button of the header's toolbar, its text at the left as a plain title's.
        static GUIStyle SortStyle
        {
            get
            {
                if (sortStyle == null)
                    sortStyle = new GUIStyle(EditorStyles.toolbarButton) { alignment = TextAnchor.MiddleLeft, fontSize = EditorStyles.miniLabel.fontSize };
                return sortStyle;
            }
        }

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

        /// <summary>
        /// The titles over the columns of a list the user orders: a column that <c>sorts</c> has a button for its title,
        /// with what the list is ordered by marked after it. True when a click changed <paramref name="sort"/>: the tab
        /// orders its rows again.
        /// </summary>
        internal static bool Header(ref UiSort sort, params (string title, float width, bool sorts)[] columns) =>
            Header(ref sort, Array.ConvertAll(columns, column => (column.title, column.width, column.sorts, (string)null)));

        /// <summary>
        /// The same header with a tooltip that says what a column holds, for a column its title alone does not explain;
        /// null: none.
        /// </summary>
        internal static bool Header(ref UiSort sort, params (string title, float width, bool sorts, string tooltip)[] columns)
        {
            UiSort before = sort;
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                foreach (var (title, width, sorts, tooltip) in columns)
                {
                    GUILayoutOption wide = width > 0f ? GUILayout.Width(width) : GUILayout.ExpandWidth(true);
                    if (title == null) GUILayout.Space(width);
                    else if (!sorts) GUILayout.Label(new GUIContent(title, tooltip), EditorStyles.miniLabel, wide);
                    else if (GUILayout.Button(new GUIContent(title + " " + sort.Mark(title), ColumnHelp(tooltip)), SortStyle, wide)) sort = sort.Clicked(title);
                }
                GUILayout.Space(GUI.skin.verticalScrollbar.fixedWidth);
            }
            return sort.by != before.by || sort.descending != before.descending;
        }

        /// <summary>A column title's tooltip: what the column holds, then what a click does.</summary>
        internal static string ColumnHelp(string tooltip) => string.IsNullOrEmpty(tooltip) ? SortHelp : tooltip + "\n\n" + SortHelp;

        /// <summary>The scope of one row, at the list's row height.</summary>
        internal static EditorGUILayout.HorizontalScope Row() => new EditorGUILayout.HorizontalScope(GUILayout.Height(UiTheme.RowHeight));

        /// <summary>
        /// The scope of one row, on the selection's band while it is the picked row (blue while the window has the focus,
        /// grey without it, as in the Hierarchy): the row the keys move.
        /// </summary>
        internal static EditorGUILayout.HorizontalScope Row(bool picked, bool focused)
        {
            var scope = Row();
            if (picked && Event.current.type == EventType.Repaint) EditorGUI.DrawRect(scope.rect, UiTheme.TreePicked(focused));
            return scope;
        }

        /// <summary>
        /// The band of the focused row of a list with ticks, drawn behind a row laid out by hand (a tree's): the row the keys
        /// move and Space ticks, on the selection's colour as in the Hierarchy. Call before the row's controls, on any event.
        /// </summary>
        internal static void Focus(Rect row, bool focused)
        {
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(row, UiTheme.TreePicked(focused));
        }

        /// <summary>
        /// A press of the mouse on a row of <paramref name="list"/>: the list hears the keys from now on. True when the row
        /// was pressed (the tab makes it the focused row); the press is left to the row's own controls.
        /// </summary>
        internal static bool Pressed(string list, Rect row)
        {
            var e = Event.current;
            if (e.type != EventType.MouseDown || !row.Contains(e.mousePosition)) return false;
            UiKeys.Claim(list);
            return true;
        }

        /// <summary>
        /// The keys of a short list with ticks drawn in the column itself (no scroll view of its own): Up / Down, Home / End
        /// move <paramref name="focus"/> (the focused row's index, -1 for none) and are answered here. Space and Enter come
        /// back for the tab only while a row is focused, unanswered: it calls UiKeys.Use when it acts. None otherwise.
        /// </summary>
        internal static UiKey TickKeys(string list, int count, ref int focus)
        {
            var key = UiKeys.Read(list);
            if (key == UiKey.None || count <= 0) return UiKey.None;
            if (UiKeys.Moves(key))
            {
                focus = UiKeys.Step(key, focus, count, 5);
                UiKeys.Use(list);
                return key;
            }
            bool onRow = focus >= 0 && focus < count;
            return onRow && (key == UiKey.Toggle || key == UiKey.Enter) ? key : UiKey.None;
        }

        /// <summary>
        /// The keys of a list whose rows the tab picks (UiKeys), read after the rows were drawn. Up / Down, a page, Home and
        /// End move <paramref name="picked"/> (the row's index, -1 for none) and scroll it into view; the key is answered and
        /// returned when the pick moved. Any other key (F, Delete, Enter, ...) is returned unanswered for the tab: it calls
        /// UiKeys.Use when it acts on it. <paramref name="pickedNow"/> reads the picked row only when a key was pressed.
        /// </summary>
        internal static UiKey Keys(string list, ref Vector2 scroll, float viewHeight, int count, Func<int> pickedNow, out int picked)
        {
            picked = -1;
            var key = UiKeys.Read(list);
            if (key == UiKey.None) return key;
            int before = pickedNow();
            picked = before;
            if (!UiKeys.Moves(key)) return key;
            UiKeys.Use(list);
            picked = UiKeys.Step(key, before, count, UiKeys.Page(viewHeight));
            if (picked == before) return UiKey.None;
            UiKeys.Reveal(ref scroll, viewHeight, picked);
            return key;
        }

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
