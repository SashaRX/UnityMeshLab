// UiColumns.cs — the layout of a full-window tab: the settings in a column on the
// left, the result in the rest of the window, a divider between them that the user
// drags (UiSplit; a double click gives the column its width back). The column starts
// at one width in every tab and keeps the width a user gave it, per project. A
// window narrower than UiTheme.StackBelowWidth stacks the two, the settings first.
//
// The window is resized at will: the kept width is only limited to what the window
// leaves (never overwritten by it, so it comes back when the window grows again),
// the result takes the rest, and the wide fields of the settings follow their column
// (UiFields.FieldWidth) up to a limit.
//
// What stands in the result pane uses its width (UiFlow, with ResultWidth): a block
// of fields goes into as many columns as fit, never one narrow box beside an empty
// half of the pane.
//
// The settings column scrolls by itself, up and down only; the result pane owns its
// own scrolling (a list draws only the rows in view), so in a wide window it is not
// wrapped. A tab whose settings are long hands its main action as the column's footer:
// it stands under the scrolling part and is never scrolled out of view.
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UiColumns
    {
        /// <summary>
        /// The width of the result pane being drawn, for what lays itself out by it (UiFlow); 0 outside one.
        /// </summary>
        internal static float ResultWidth { get; private set; }

        /// <summary>
        /// The result pane being drawn stands under the settings in one scrolling column (a narrow
        /// window): it has no height of its own to fill, so a list in it takes a fixed one.
        /// </summary>
        internal static bool ResultStacked { get; private set; }

        // The part of the window a tab is drawn in while something else stands beside it (the guide); 0: all of it.
        static float BodyWidth { get; set; }

        /// <summary>
        /// The width a full-window tab has to lay itself out in: the window's, less what stands beside the tab. A tab
        /// reads this and never <see cref="EditorGUIUtility.currentViewWidth"/>.
        /// </summary>
        internal static float WindowWidth => BodyWidth > 0f ? BodyWidth : EditorGUIUtility.currentViewWidth;

        /// <summary>The tab drawn inside has this much of the window's width.</summary>
        internal static BodyScope Body(float width)
        {
            var outer = new BodyScope(BodyWidth);
            BodyWidth = width;
            return outer;
        }

        internal readonly struct BodyScope : IDisposable
        {
            readonly float outer;

            internal BodyScope(float outer) => this.outer = outer;

            public void Dispose() => BodyWidth = outer;
        }

        /// <summary>The result pane's width in a window, beside a settings column this wide or under it.</summary>
        internal static float ResultWidthFor(float windowWidth, float settingsWidth) =>
            Stacked(windowWidth) ? windowWidth : Mathf.Max(0f, windowWidth - settingsWidth - UiTheme.SplitWidth);

        /// <summary>A window this wide puts the result under the settings.</summary>
        internal static bool Stacked(float windowWidth) => windowWidth < UiTheme.StackBelowWidth;

        /// <summary>
        /// The settings column's width in a window: what the user asked for, between what the
        /// settings need and what leaves the result its own minimum.
        /// </summary>
        internal static float SettingsWidthFor(float wanted, float windowWidth)
        {
            float most = Mathf.Max(UiTheme.SettingsMinWidth, windowWidth - UiTheme.SplitWidth - UiTheme.ResultMinWidth);
            return Mathf.Clamp(wanted, UiTheme.SettingsMinWidth, most);
        }

        /// <summary>
        /// Draws <paramref name="settings"/> and <paramref name="result"/> side by side with the
        /// divider between them, or one under the other in a narrow window.
        /// <paramref name="key"/> ("Tab.Columns") is what the column's width is kept under;
        /// <paramref name="scroll"/> is the tab's to keep.
        /// </summary>
        internal static void Draw(string key, ref Vector2 scroll, Action settings, Action result) =>
            Draw(key, ref scroll, settings, result, WindowWidth);

        /// <summary>
        /// As <see cref="Draw(string, ref Vector2, Action, Action)"/>, with <paramref name="footer"/> (the tab's main
        /// action) under the settings, in view however far they are scrolled; in a narrow window it follows them.
        /// </summary>
        internal static void Draw(string key, ref Vector2 scroll, Action settings, Action result, Action footer) =>
            Draw(key, ref scroll, settings, result, WindowWidth, footer);

        /// <summary>
        /// As <see cref="Draw(string, ref Vector2, Action, Action)"/>, in a part of the window
        /// <paramref name="window"/> wide: a step's content beside the list of steps (UiSteps).
        /// </summary>
        internal static void Draw(string key, ref Vector2 scroll, Action settings, Action result, float window, Action footer = null)
        {
            if (Stacked(window))
            {
                scroll = BeginColumn(scroll);
                Settings(settings, window);
                if (footer != null) Settings(footer, window);
                UiSection.Gap();
                Result(result, ResultWidthFor(window, window), true);
                EditorGUILayout.EndScrollView();
                return;
            }
            float width = SettingsWidthFor(UiSizes.Get(key, UiTheme.SettingsWidth), window);
            // The first line of either pane stands clear of the row of tabs or of the toolbar over it.
            GUILayout.Space(UiTheme.PaneTopGap);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (var column = new EditorGUILayout.VerticalScope(GUILayout.Width(width)))
                {
                    Feet.TryGetValue(key, out float foot);
                    using (UiLandmarks.ColumnOf(OverFoot(column.rect, footer == null ? 0f : foot)))
                    {
                        scroll = BeginColumn(scroll);
                        Settings(settings, width);
                        EditorGUILayout.EndScrollView();
                    }
                    if (Event.current.type == EventType.Repaint) Feet[key] = column.rect.yMax - GUILayoutUtility.GetLastRect().yMax;
                    if (footer != null)
                        using (UiLandmarks.ColumnOf(column.rect)) Settings(footer, width);
                }
                bool changed = UiSplit.Vertical(ref width, UiTheme.SettingsWidth, out bool released);
                if (changed || released) UiSizes.Set(key, SettingsWidthFor(width, window), released);
                using (var pane = new EditorGUILayout.VerticalScope())
                using (UiLandmarks.ColumnOf(pane.rect))
                    Result(result, ResultWidthFor(window, width), false);
            }
        }

        // How tall the foot under each settings column stood at the last repaint: its height is known only once it is
        // drawn, and what is scrolled behind it is not on the screen for the guide.
        static readonly Dictionary<string, float> Feet = new Dictionary<string, float>();

        /// <summary>The part of a settings column that scrolls: all of it but the foot.</summary>
        internal static Rect OverFoot(Rect column, float foot) =>
            new Rect(column.x, column.y, column.width, Mathf.Max(0f, column.height - Mathf.Max(0f, foot)));

        static void Result(Action result, float width, bool stacked)
        {
            float outer = ResultWidth;
            bool outerStacked = ResultStacked;
            ResultWidth = width;
            ResultStacked = stacked;
            try { result(); }
            finally
            {
                ResultWidth = outer;
                ResultStacked = outerStacked;
            }
        }

        // The column scrolls up and down only: its fields are made to fit its width.
        static Vector2 BeginColumn(Vector2 scroll) =>
            EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);

        // Unity's own fields inside the column take the layer's label width too, and the layer's wide fields the room
        // of a column wider than the default.
        static void Settings(Action settings, float width)
        {
            float labelWidth = EditorGUIUtility.labelWidth;
            float outer = UiFields.BeginColumn(width);
            EditorGUIUtility.labelWidth = UiTheme.LabelWidth;
            try { settings(); }
            finally
            {
                EditorGUIUtility.labelWidth = labelWidth;
                UiFields.EndColumn(outer);
            }
        }
    }
}
