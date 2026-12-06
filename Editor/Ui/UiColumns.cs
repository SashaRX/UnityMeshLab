// UiColumns.cs — the layout of a full-window tab: the settings in a column on the
// left, the result in the rest of the window, a divider between them that the user
// drags (UiSplit; a double click gives the column its width back). The column starts
// at one width in every tab and keeps the width a user gave it, per project. A
// window narrower than UiTheme.StackBelowWidth stacks the two, the settings first.
//
// The settings column scrolls by itself, up and down only; the result pane owns its
// own scrolling (a list draws only the rows in view), so in a wide window it is not
// wrapped.
using System;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UiColumns
    {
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
        internal static void Draw(string key, ref Vector2 scroll, Action settings, Action result)
        {
            float window = EditorGUIUtility.currentViewWidth;
            if (Stacked(window))
            {
                scroll = BeginColumn(scroll);
                Settings(settings);
                UiSection.Gap();
                result();
                EditorGUILayout.EndScrollView();
                return;
            }
            float width = SettingsWidthFor(UiSizes.Get(key, UiTheme.SettingsWidth), window);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(width)))
                {
                    scroll = BeginColumn(scroll);
                    Settings(settings);
                    EditorGUILayout.EndScrollView();
                }
                bool changed = UiSplit.Vertical(ref width, UiTheme.SettingsWidth, out bool released);
                if (changed || released) UiSizes.Set(key, SettingsWidthFor(width, window), released);
                using (new EditorGUILayout.VerticalScope())
                    result();
            }
        }

        // The column scrolls up and down only: its fields are made to fit its width.
        static Vector2 BeginColumn(Vector2 scroll) =>
            EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);

        // Unity's own fields inside the column take the layer's label width too.
        static void Settings(Action settings)
        {
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = UiTheme.LabelWidth;
            try { settings(); }
            finally { EditorGUIUtility.labelWidth = labelWidth; }
        }
    }
}
