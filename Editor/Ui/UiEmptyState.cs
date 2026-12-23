// UiEmptyState.cs — what a tab shows while it has nothing to work on: what is
// missing, how to get it, and a button that does it when one click can.
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UiEmptyState
    {
        static GUIStyle hintStyle;

        static GUIStyle HintStyle
        {
            get
            {
                if (hintStyle == null)
                    hintStyle = new GUIStyle(EditorStyles.wordWrappedLabel) { richText = false };
                return hintStyle;
            }
        }

        /// <summary>
        /// <paramref name="title"/> names what is missing ("No LODGroup selected"),
        /// <paramref name="hint"/> the way to it ("Select a model in the Hierarchy or drag
        /// one here"). True when the action button was pressed; <paramref name="blockedBy"/> is why it is off now.
        /// </summary>
        internal static bool Draw(string title, string hint, string actionLabel = null, string actionTooltip = null,
            string blockedBy = null)
        {
            bool pressed = false;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label(title, EditorStyles.boldLabel);
                UiLandmarks.TextLast(title, EditorStyles.boldLabel);
                if (!string.IsNullOrEmpty(hint))
                {
                    GUILayout.Label(hint, HintStyle);
                    UiLandmarks.TextLast(hint, HintStyle);
                }
                if (!string.IsNullOrEmpty(actionLabel))
                {
                    EditorGUILayout.Space(UiTheme.RowGap);
                    pressed = UiActions.Button(actionLabel, actionTooltip, blockedBy: blockedBy);
                }
            }
            return pressed;
        }
    }
}
