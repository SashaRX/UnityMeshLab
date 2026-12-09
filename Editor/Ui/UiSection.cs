// UiSection.cs — how a tab groups its settings: a titled box, a fold whose header
// says what is inside while it is closed, Fine-tuning with "(changed)" and Defaults,
// and the Debug fold that only shows with Show Debug UI on.
//
// A fold opened or closed by key stays so between sessions (UiFolds); a fold by
// `ref bool` leaves keeping it to the tab's own preferences.
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UiSection
    {
        internal const string TuningTitle = "Fine-tuning";
        internal const string DebugTitle = "Debug";

        /// <summary>
        /// A group of settings in a box under its title (no title: the box alone);
        /// <paramref name="tooltip"/> says on the title what the group decides.
        /// </summary>
        internal static void Draw(string title, Action body, string tooltip = null)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (!string.IsNullOrEmpty(title)) GUILayout.Label(new GUIContent(title, tooltip), EditorStyles.boldLabel);
                body();
            }
        }

        /// <summary>The space between two sections.</summary>
        internal static void Gap() => EditorGUILayout.Space(UiTheme.SectionGap);

        /// <summary>A fold; closed, its header carries the summary of what is inside.</summary>
        internal static bool Fold(ref bool open, string title, string summary = null)
        {
            open = EditorGUILayout.Foldout(open, HeaderText(title, summary, open), true, EditorStyles.foldoutHeader);
            return open;
        }

        /// <summary>A fold kept between sessions under <paramref name="key"/> ("Tab.Section").</summary>
        internal static bool Fold(string key, string title, bool openByDefault, string summary = null)
        {
            bool open = UiFolds.Get(key, openByDefault);
            bool now = Fold(ref open, title, summary);
            UiFolds.Set(key, now);
            return now;
        }

        /// <summary>
        /// A titled box of settings that folds: the header is a fold kept between sessions under
        /// <paramref name="key"/> ("Tab.Section"), closed it carries the summary of what is inside.
        /// </summary>
        internal static bool FoldBox(string key, string title, Func<string> summary, Action body, bool openByDefault = true)
        {
            bool open = UiFolds.Get(key, openByDefault);
            if (Fold(key, title, openByDefault, open ? null : summary?.Invoke()))
            {
                Draw(null, body);
                return true;
            }
            return false;
        }

        /// <summary>
        /// The fold for what rarely changes. Its header says "(changed)" while a value
        /// differs from the defaults, and Defaults puts them back.
        /// </summary>
        internal static bool Tuning(ref bool open, bool isDefault, Action reset)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                open = EditorGUILayout.Foldout(open, TuningText(isDefault), true, EditorStyles.foldoutHeader);
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(isDefault))
                    if (GUILayout.Button(new GUIContent("Defaults", "Put every value of this section back to its default."),
                            EditorStyles.miniButton, GUILayout.Width(UiTheme.DefaultsWidth)))
                        reset();
            }
            return open;
        }

        /// <summary><see cref="Tuning(ref bool, bool, Action)"/> kept between sessions under <paramref name="key"/>.</summary>
        internal static bool Tuning(string key, bool isDefault, Action reset)
        {
            bool open = UiFolds.Get(key, false);
            bool now = Tuning(ref open, isDefault, reset);
            UiFolds.Set(key, now);
            return now;
        }

        /// <summary>
        /// The fold for what the tool's author looks at. Not drawn and false while
        /// Show Debug UI is off; open, it starts with the DEBUG banner.
        /// </summary>
        internal static bool Debug(ref bool open, string title = DebugTitle)
        {
            if (!DebugUi.Enabled) return false;
            open = EditorGUILayout.Foldout(open, title, true, EditorStyles.foldoutHeader);
            if (open) DebugUi.Banner();
            return open;
        }

        /// <summary>A fold's header: the title, and the summary after it while the fold is closed.</summary>
        internal static string HeaderText(string title, string summary, bool open)
            => open || string.IsNullOrEmpty(summary) ? title : title + ": " + summary;

        internal static string TuningText(bool isDefault) => isDefault ? TuningTitle : TuningTitle + " (changed)";
    }

    /// <summary>
    /// Which folds are open, per project and between sessions. Read from EditorPrefs
    /// once per key and written only on a change, so drawing a fold costs a dictionary lookup.
    /// </summary>
    internal static class UiFolds
    {
        static readonly Dictionary<string, bool> Open = new Dictionary<string, bool>();

        internal static bool Get(string key, bool openByDefault)
        {
            if (Open.TryGetValue(key, out bool open)) return open;
            open = EditorPrefs.GetBool(PrefsKey(key), openByDefault);
            Open[key] = open;
            return open;
        }

        internal static void Set(string key, bool open)
        {
            if (Open.TryGetValue(key, out bool known) && known == open) return;
            Open[key] = open;
            EditorPrefs.SetBool(PrefsKey(key), open);
        }

        /// <summary>Forgets a key: the fold goes back to its default. For tests and a tab's Reset.</summary>
        internal static void Forget(string key)
        {
            Open.Remove(key);
            EditorPrefs.DeleteKey(PrefsKey(key));
        }

        internal static string PrefsKey(string key) => MeshLabWindowPreferences.Key("Fold." + key);
    }
}
