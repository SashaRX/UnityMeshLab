// UiStageRow.cs — a stage of a pipeline in a sidebar tab (Remesh & Bake, Foliage Normals,
// UV2 Transfer): one look for a stage everywhere. Its header carries the number, the
// state's icon, the title and what the stage holds now ("2,340 tris"), "(settings changed)"
// while the result was made with other settings, and folds what is under it (kept per
// project); a stage that can be turned off has its switch in the header. Under the header
// stand the stage's settings, then its action: a button with the stage's work in flight
// drawn on it, in the state's colour. Progress and Cancel stand in the strip at the bottom
// of the window as for every tab.
//
//   var stage = new UiStage { Number = 2, Title = "Simplify", State = ..., Summary = ... };
//   if (UiStageRow.Header("Remesh.Simplify", stage)) {
//       ...settings through UiFields...
//       if (UiStageRow.Action("Simplify", "Reduce the remeshed surface.", stage, blockedBy)) Start(...);
//   }
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>A stage of a pipeline as its row shows it.</summary>
    internal struct UiStage
    {
        /// <summary>The stage's place in the pipeline, from 1; 0 for none.</summary>
        public int Number;
        public string Title;
        /// <summary>What the stage does.</summary>
        public string Tooltip;
        /// <summary>What the stage holds now, after its title ("2,340 tris, error 0.002"); null before a run.</summary>
        public string Summary;
        /// <summary>The icon before the title. <see cref="UiState.Stale"/>: a result made with other settings.</summary>
        public UiState State;
        /// <summary>The stage's work in flight, 0..1, below 0 while not known; null while none runs.</summary>
        public float? Progress;
        /// <summary>
        /// Why a <see cref="UiState.Stale"/> result is out of date, in brackets after the header; null for the usual reason,
        /// its own settings changed. A stage whose settings stand but whose input is out of date says so here.
        /// </summary>
        public string StaleWords;
    }

    internal static class UiStageRow
    {
        internal const string StaleWords = " (settings changed)";

        /// <summary>A stage's header text: number, title, what it holds, and whether its settings changed since.</summary>
        internal static string HeaderText(UiStage stage)
        {
            string text = stage.Number > 0 ? stage.Number + "  " + stage.Title : stage.Title;
            if (!string.IsNullOrEmpty(stage.Summary)) text += ": " + stage.Summary;
            if (stage.State == UiState.Stale) text += string.IsNullOrEmpty(stage.StaleWords) ? StaleWords : " (" + stage.StaleWords + ")";
            return text;
        }

        /// <summary>
        /// The stage's header, a fold kept per project under <paramref name="key"/>. True while it is open: the
        /// stage's settings and its action follow.
        /// </summary>
        internal static bool Header(string key, UiStage stage, bool openByDefault = true)
        {
            bool enabled = true;
            return Draw(key, stage, ref enabled, false, openByDefault);
        }

        /// <summary>
        /// The header of a stage the user can turn off, the switch before its title. True while it is on and open;
        /// a stage turned off shows its header only.
        /// </summary>
        internal static bool Header(string key, UiStage stage, ref bool enabled, bool openByDefault = true) =>
            Draw(key, stage, ref enabled, true, openByDefault) && enabled;

        /// <summary>
        /// The header of a stage the user can turn off, with no fold: the switch, the state and the title. True while it
        /// is on: its settings follow at once, with no click to open them (a pipeline whose stages are short).
        /// </summary>
        internal static bool Switch(UiStage stage, ref bool enabled)
        {
            GUILayout.Space(UiTheme.RowGap);
            Rect row = GUILayoutUtility.GetRect(0f, UiTheme.StageHeaderHeight, GUILayout.ExpandWidth(true));
            var icon = new Rect(row.x, row.y, UiTheme.StateIconWidth, row.height);
            var check = new Rect(icon.xMax + UiTheme.RowGap, row.y, UiTheme.CheckWidth, row.height);
            enabled = EditorGUI.Toggle(check, GUIContent.none, enabled);
            if (Event.current.type == EventType.Repaint)
                UiStatus.Icon(icon, enabled ? stage.State : UiState.Skipped);
            float x = check.xMax + UiTheme.RowGap;
            var title = new Rect(x, row.y, Mathf.Max(0f, row.xMax - x), row.height);
            using (new EditorGUI.DisabledScope(!enabled))
                GUI.Label(title, new GUIContent(HeaderText(stage), stage.Tooltip), EditorStyles.boldLabel);
            int mark = UiLandmarks.Mark(stage.Title, stage.Tooltip, row);
            if (!enabled) UiLandmarks.Ends(mark);
            return enabled;
        }

        static bool Draw(string key, UiStage stage, ref bool enabled, bool switchable, bool openByDefault)
        {
            GUILayout.Space(UiTheme.SectionGap);
            Rect row = GUILayoutUtility.GetRect(0f, UiTheme.StageHeaderHeight, GUILayout.ExpandWidth(true));
            var icon = new Rect(row.x, row.y, UiTheme.StateIconWidth, row.height);
            float x = icon.xMax + UiTheme.RowGap;
            if (switchable)
            {
                var check = new Rect(x, row.y, UiTheme.CheckWidth, row.height);
                enabled = EditorGUI.Toggle(check, GUIContent.none, enabled);
                x = check.xMax + UiTheme.RowGap;
            }
            if (Event.current.type == EventType.Repaint)
                UiStatus.Icon(icon, switchable && !enabled ? UiState.Skipped : stage.State);
            var title = new Rect(x, row.y, Mathf.Max(0f, row.xMax - x), row.height);
            bool open = UiFolds.Get(key, openByDefault);
            using (new EditorGUI.DisabledScope(switchable && !enabled))
                open = EditorGUI.Foldout(title, open, new GUIContent(HeaderText(stage), stage.Tooltip), true, EditorStyles.foldoutHeader);
            int mark = UiLandmarks.Mark(stage.Title, stage.Tooltip, row);
            if (!open || !enabled) UiLandmarks.Ends(mark);
            UiFolds.Set(key, open);
            return open;
        }

        /// <summary>
        /// The stage's action under its settings; while the stage's work is in flight, its progress on the button
        /// in the state's colour. <paramref name="blockedBy"/> says why it is off.
        /// </summary>
        internal static bool Action(string label, string tooltip, UiStage stage, string blockedBy = null, UiRole role = UiRole.Neutral)
        {
            bool pressed = UiActions.Button(label, tooltip, role, blockedBy);
            if (Event.current.type == EventType.Repaint)
                UiSteps.DrawProgress(GUILayoutUtility.GetLastRect(), stage.State, stage.Progress);
            return pressed;
        }
    }
}
