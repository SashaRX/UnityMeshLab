// UiSection.cs — how a tab groups its settings: a titled box, a fold whose header
// says what is inside while it is closed, Fine-tuning with "(changed)" and Defaults,
// and the Debug fold that only shows with Show Debug UI on.
//
// Every titled box folds by a click on its title. A fold opened or closed by key
// stays so between sessions (UiFolds); a fold by `ref bool` leaves keeping it to
// the tab's own preferences.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class UiSection
    {
        internal const string TuningTitle = "Fine-tuning";
        const string TuningHelp = "Settings that are right in most cases as they stand. The title says (changed) while one of them is not at its default.";
        const string DefaultsLabel = "Defaults";
        const string DefaultsHelp = "Put every value of this section back to its default.";
        internal const string DebugTitle = "Debug";

        /// <summary>
        /// A group of settings in a box under its title (no title: the box alone);
        /// <paramref name="tooltip"/> says on the title what the group decides.
        /// A titled box folds: a click on its title closes it to the title alone, and it
        /// stays as the user left it, per project (<see cref="UiFolds"/>), under
        /// <paramref name="foldKey"/> or, without one, under the place it is drawn from
        /// and its title (<see cref="BoxKey"/>). A box whose title names a changing thing
        /// (an object, a count past its colon is fine) passes a <paramref name="foldKey"/>.
        /// </summary>
        internal static void Draw(string title, Action body, string tooltip = null, string foldKey = null,
            [CallerFilePath] string file = "", [CallerMemberName] string member = "")
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (string.IsNullOrEmpty(title)) { body(); return; }
                string key = foldKey ?? BoxKey(file, member, title);
                BoxFold(key, new GUIContent(title, tooltip), UiFolds.Get(key, true), body);
            }
        }

        /// <summary>A box's title as a fold, inside the box; open, the body under it.</summary>
        static bool BoxFold(string key, GUIContent header, bool open, Action body)
        {
            bool now = Foldout(open, header, BoxTitleStyle);
            int title = UiLandmarks.MarkLast(header.text, header.tooltip);
            UiFolds.Set(key, now);
            if (now) body();
            UiLandmarks.Ends(title, closed: !now);
            return now;
        }

        /// <summary>
        /// A fold's header, a click anywhere on it. Unity draws the words of its own only as far as a field's label
        /// goes (<see cref="EditorGUIUtility.labelWidth"/>) and cuts the rest: these take the whole of <paramref name="row"/>.
        /// </summary>
        internal static bool Foldout(Rect row, bool open, GUIContent header, GUIStyle style)
        {
            float label = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = Mathf.Max(1f, row.width);
            try { return EditorGUI.Foldout(row, open, header, true, style); }
            finally { EditorGUIUtility.labelWidth = label; }
        }

        static bool Foldout(bool open, GUIContent header, GUIStyle style)
        {
            float least = EditorGUIUtility.fieldWidth, line = EditorGUIUtility.singleLineHeight;
            return Foldout(GUILayoutUtility.GetRect(least, least, line, line, style, GUILayout.ExpandWidth(true)), open, header, style);
        }

        static readonly UiStyle boxTitleStyle = new UiStyle(() => new GUIStyle(EditorStyles.foldout) { fontStyle = FontStyle.Bold, clipping = TextClipping.Clip });

        /// <summary>A box's title: bold as a section's title, with the fold's arrow before it.</summary>
        static GUIStyle BoxTitleStyle => boxTitleStyle.Value;

        // A header longer than its place ends there: over the Defaults beside it, or past the pane, neither is read.
        static readonly UiStyle headerStyle = new UiStyle(() => new GUIStyle(EditorStyles.foldoutHeader) { clipping = TextClipping.Clip });
        static GUIStyle HeaderStyle => headerStyle.Value;

        // Closed, the header may be cut in a narrow pane: the tooltip has the whole of it.
        static GUIContent Header(string title, string summary, bool open)
        {
            string text = HeaderText(title, summary, open);
            return new GUIContent(text, open || string.IsNullOrEmpty(summary) ? null : text);
        }

        /// <summary>
        /// Where a box's fold is kept when the caller names no key: the file and member
        /// that draw it and the title's fixed part (what stands before a colon or a ▸,
        /// without digits), so "Areas: 3" and "Areas: 4" are one fold.
        /// </summary>
        internal static string BoxKey(string file, string member, string title)
        {
            string name = file ?? "";
            int slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
            if (slash >= 0) name = name.Substring(slash + 1);
            if (name.EndsWith(".cs", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 3);

            string fixedPart = title ?? "";
            int cut = fixedPart.IndexOfAny(TitleBreaks);
            if (cut >= 0) fixedPart = fixedPart.Substring(0, cut);
            var sb = new StringBuilder(fixedPart.Length);
            foreach (char c in fixedPart)
                if (!char.IsDigit(c)) sb.Append(c);
            return "Box." + name + "." + member + "." + sb.ToString().Trim();
        }

        static readonly char[] TitleBreaks = { ':', '\u25B8' };

        /// <summary>The space between two sections.</summary>
        internal static void Gap() => EditorGUILayout.Space(UiTheme.SectionGap);

        /// <summary>A fold; closed, its header carries the summary of what is inside.</summary>
        internal static bool Fold(ref bool open, string title, string summary = null)
        {
            open = Foldout(open, Header(title, summary, open), HeaderStyle);
            int mark = UiLandmarks.MarkLast(title);
            if (!open) UiLandmarks.Ends(mark);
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
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                bool open = UiFolds.Get(key, openByDefault);
                return BoxFold(key, Header(title, open ? null : summary?.Invoke(), open), open, body);
            }
        }

        /// <summary>
        /// The same box with a way back: Defaults at the right of its title
        /// puts the box's values back, and the closed header says "(changed)" while one of them differs.
        /// </summary>
        internal static bool FoldBox(string key, string title, Func<string> summary, Action body, bool isDefault, Action reset,
            bool openByDefault = true)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                bool open = UiFolds.Get(key, openByDefault), now;
                int mark;
                using (new EditorGUILayout.HorizontalScope())
                {
                    now = Foldout(open, Header(BoxText(title, isDefault, open), open ? null : summary?.Invoke(), open), BoxTitleStyle);
                    mark = UiLandmarks.MarkLast(title);
                    DefaultsButton(isDefault, reset);
                }
                UiFolds.Set(key, now);
                if (now) body();
                UiLandmarks.Ends(mark, closed: !now);
                return now;
            }
        }

        // Always there, off while nothing differs: a control that came and went would move the keyboard's field while a value is typed.
        static void DefaultsButton(bool isDefault, Action reset, string blockedBy = null)
        {
            string help = isDefault ? "Every value of this section is at its default." : blockedBy ?? DefaultsHelp;
            using (new EditorGUI.DisabledScope(isDefault || blockedBy != null))
            {
                bool pressed = GUILayout.Button(new GUIContent(DefaultsLabel, help), EditorStyles.miniButton, GUILayout.Width(UiTheme.DefaultsWidth));
                UiLandmarks.MarkLast(DefaultsLabel, help);
                if (!pressed) return;
                UiLandmarks.Pressed(DefaultsLabel);
                // The field being typed in would write its text back over the default.
                GUIUtility.keyboardControl = 0;
                reset();
                GUI.changed = true;
            }
        }

        /// <summary>A box's title, with "(changed)" while it is closed over a value that is not its default.</summary>
        internal static string BoxText(string title, bool isDefault, bool open) => isDefault || open ? title : title + " (changed)";

        /// <summary>
        /// The fold for what rarely changes. Its header says "(changed)" while a value
        /// differs from the defaults, and Defaults puts them back.
        /// </summary>
        internal static bool Tuning(ref bool open, bool isDefault, Action reset, string blockedBy = null)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                open = Foldout(open, new GUIContent(TuningText(isDefault)), HeaderStyle);
                int title = UiLandmarks.MarkLast(TuningTitle, TuningHelp);
                if (!open) UiLandmarks.Ends(title);
                DefaultsButton(isDefault, reset, blockedBy);
            }
            return open;
        }

        /// <summary><see cref="Tuning(ref bool, bool, Action, string)"/> kept between sessions under <paramref name="key"/>.</summary>
        internal static bool Tuning(string key, bool isDefault, Action reset, string blockedBy = null)
        {
            bool open = UiFolds.Get(key, false);
            bool now = Tuning(ref open, isDefault, reset, blockedBy);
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
            open = Foldout(open, new GUIContent(title), HeaderStyle);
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
