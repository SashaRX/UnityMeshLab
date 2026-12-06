// UiColumns.cs — the layout of a full-window tab: the settings in a column on the
// left, at one width in every tab, and the result in the rest of the window. A
// window narrower than UiTheme.StackBelowWidth stacks them, the settings first.
//
// The settings column scrolls by itself; the result pane owns its own scrolling
// (a list draws only the rows in view), so in a wide window it is not wrapped.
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
        /// Draws <paramref name="settings"/> and <paramref name="result"/> side by side, or one
        /// under the other in a narrow window. <paramref name="scroll"/> is the tab's to keep.
        /// </summary>
        internal static void Draw(ref Vector2 scroll, Action settings, Action result)
        {
            if (Stacked(EditorGUIUtility.currentViewWidth))
            {
                scroll = BeginColumn(scroll);
                Settings(settings);
                UiSection.Gap();
                result();
                EditorGUILayout.EndScrollView();
                return;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(UiTheme.SettingsWidth)))
                {
                    scroll = BeginColumn(scroll);
                    Settings(settings);
                    EditorGUILayout.EndScrollView();
                }
                GUILayout.Space(UiTheme.SectionGap);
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
