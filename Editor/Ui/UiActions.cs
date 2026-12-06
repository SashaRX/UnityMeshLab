// UiActions.cs — the buttons of Mesh Lab's tabs: three heights, coloured by role.
//
//   Primary  30 px, bold, one per screen: the action the tab exists for.
//   Button   24 px: a section's action.
//   Row      18 px mini: a button in a list or table row.
//
// A button that cannot be pressed says why: pass the reason instead of a bare
// `enabled` and it becomes the tooltip (and, under the primary action, a line of text).
using System;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UiActions
    {
        static GUIStyle primaryStyle;

        static GUIStyle PrimaryStyle
        {
            get
            {
                if (primaryStyle == null)
                    primaryStyle = new GUIStyle(GUI.skin.button)
                    {
                        fontSize = UiTheme.PrimaryFontSize,
                        fontStyle = FontStyle.Bold,
                        fixedHeight = UiTheme.PrimaryHeight,
                    };
                return primaryStyle;
            }
        }

        /// <summary>
        /// The tab's main action. <paramref name="blockedBy"/> is what the user has to do
        /// first ("Select a LODGroup"): the button is off and the text stands under it.
        /// </summary>
        internal static bool Primary(string label, string tooltip, string blockedBy = null)
        {
            bool blocked = !string.IsNullOrEmpty(blockedBy);
            bool pressed;
            using (new EditorGUI.DisabledScope(blocked))
            using (new TintScope(UiRole.Primary))
                pressed = GUILayout.Button(Content(label, tooltip, blockedBy), PrimaryStyle);
            if (blocked) GUILayout.Label(blockedBy, EditorStyles.wordWrappedMiniLabel);
            return pressed && !blocked;
        }

        /// <summary>A section's action.</summary>
        internal static bool Button(string label, string tooltip, UiRole role = UiRole.Neutral, string blockedBy = null,
            params GUILayoutOption[] options)
        {
            using (new EditorGUI.DisabledScope(!string.IsNullOrEmpty(blockedBy)))
            using (new TintScope(role))
                return GUILayout.Button(Content(label, tooltip, blockedBy), WithHeight(options, UiTheme.ActionHeight));
        }

        /// <summary>A button in a list or table row.</summary>
        internal static bool Row(string label, string tooltip, float width, UiRole role = UiRole.Neutral, string blockedBy = null)
        {
            using (new EditorGUI.DisabledScope(!string.IsNullOrEmpty(blockedBy)))
            using (new TintScope(role))
                return GUILayout.Button(Content(label, tooltip, blockedBy), EditorStyles.miniButton,
                    GUILayout.Width(width), GUILayout.Height(UiTheme.RowButtonHeight));
        }

        /// <summary>The tooltip of a button: why it is off when it is, what it does otherwise.</summary>
        internal static string Tooltip(string tooltip, string blockedBy) => string.IsNullOrEmpty(blockedBy) ? tooltip : blockedBy;

        static GUIContent Content(string label, string tooltip, string blockedBy) => new GUIContent(label, Tooltip(tooltip, blockedBy));

        static GUILayoutOption[] WithHeight(GUILayoutOption[] options, float height)
        {
            int count = options == null ? 0 : options.Length;
            var all = new GUILayoutOption[count + 1];
            if (count > 0) Array.Copy(options, all, count);
            all[count] = GUILayout.Height(height);
            return all;
        }

        /// <summary>
        /// Tints what is drawn inside by a role and puts the colour back after. For a
        /// control the helpers above do not cover (a toggle styled as a button).
        /// </summary>
        internal readonly struct TintScope : IDisposable
        {
            readonly Color previous;

            internal TintScope(UiRole role)
            {
                previous = GUI.backgroundColor;
                Color? tint = UiTheme.Tint(role);
                if (tint.HasValue) GUI.backgroundColor = tint.Value;
            }

            public void Dispose() => GUI.backgroundColor = previous;
        }
    }
}
