// UiCheckRow.cs — a check of a tab that checks and fixes (Cleanup, LOD Setup): one look
// for a check everywhere. A row holds the state's icon, the check's name, what its last run
// found ("not checked", "OK", "3 meshes", "(out of date)" after a fix that may have changed
// it), Show where the problems have a place on the model, and one button: Check, which reads
// and changes nothing, turning into Fix once the check found something a fix can mend. What
// a row found in detail stands under it as lines (UiStatus.Line); a group of rows is a fold
// whose closed header counts them (Summary).
//
//   var row = new UiCheck { Name = "Colliders", Tooltip = "...", Run = UiCheckRun.Checked, Found = 2, Level = UiState.Error,
//                           Status = "2 objects", Fixable = true, FixTooltip = "..." };
//   switch (UiCheckRow.Draw(row, UiJob.BusyReason)) { case UiCheckPress.Check: ...; case UiCheckPress.Fix: ...; }
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Whether a check has run on what is shown.</summary>
    internal enum UiCheckRun
    {
        NotChecked,
        Checked,
        /// <summary>Checked before a change that may have changed what it found.</summary>
        Stale,
    }

    /// <summary>What a press on a check row asks for.</summary>
    internal enum UiCheckPress { None, Check, Fix, Show, Hide }

    /// <summary>A check as its row shows it.</summary>
    internal struct UiCheck
    {
        public string Name;
        /// <summary>What the check looks for.</summary>
        public string Tooltip;
        public UiCheckRun Run;
        /// <summary>How many problems the last run found; 0 is OK.</summary>
        public int Found;
        /// <summary>The state of a row with problems: <see cref="UiState.Error"/> or <see cref="UiState.Warning"/>.</summary>
        public UiState Level;
        /// <summary>What the run found, in words ("3 meshes, 120 faces"); null for "OK" or the count.</summary>
        public string Status;
        /// <summary>
        /// Why the run read nothing at all ("nothing read: skinned meshes"), said instead of OK, which would promise a check
        /// that did not take place; null where it read something.
        /// </summary>
        public string NothingRead;
        /// <summary>The status's tooltip; null for the check's.</summary>
        public string StatusTooltip;
        /// <summary>The problems have a place on the model that Show draws.</summary>
        public bool Shows;
        /// <summary>Show is on.</summary>
        public bool Shown;
        /// <summary>What Show does besides, a sentence more in its tooltip; null for nothing.</summary>
        public string ShowNote;
        /// <summary>A fix exists for what the run found: the button is Fix.</summary>
        public bool Fixable;
        public string FixTooltip;
        /// <summary>The words on the button while it fixes, where Fix alone would hide what it does ("Fix in FBX…"); null for Fix.</summary>
        public string FixLabel;
        /// <summary>The fix writes a file at once, with no Undo: its button has the colour of an overwrite.</summary>
        public bool FixOverwrites;
        /// <summary>What Check checks, where one run fills several rows; null for this row only.</summary>
        public string CheckTooltip;
        /// <summary>The row has no button of its own: one button over several rows runs their check.</summary>
        public bool NoButton;
    }

    internal static class UiCheckRow
    {
        internal const string NotCheckedWords = "not checked";
        internal const string OkWords = "OK";
        internal const string NothingReadWords = "nothing read";
        internal const string StaleWords = " (out of date)";
        internal const string FixWords = "Fix";
        const string CheckWords = "Check";
        const string CheckTooltip = "Check this row only: reads and changes nothing.";
        const string StaleTooltip = "A change made after this check may have changed what it found. The row's button checks it again first.";
        const string ShowTooltip = "Highlight these problems in the 3D and UV previews of this window; the Scene view does not show them.";

        static GUIStyle statusStyle;

        /// <summary>The row's icon: not checked, out of date, its level with problems, OK without, left out when nothing was read.</summary>
        internal static UiState State(UiCheck check) => check.Run switch
        {
            UiCheckRun.NotChecked => UiState.NotRun,
            UiCheckRun.Stale => UiState.Stale,
            _ when check.Found > 0 => check.Level,
            _ => check.NothingRead != null ? UiState.Skipped : UiState.Ok,
        };

        /// <summary>The row's status words.</summary>
        internal static string StatusText(UiCheck check)
        {
            if (check.Run == UiCheckRun.NotChecked) return NotCheckedWords;
            string text = check.Found == 0 ? check.NothingRead ?? OkWords : check.Status ?? check.Found.ToString("N0");
            return check.Run == UiCheckRun.Stale ? text + StaleWords : text;
        }

        /// <summary>The row's button fixes: the last run found something a fix can mend.</summary>
        internal static bool OffersFix(UiCheck check) => check.Fixable && check.Found > 0 && check.Run != UiCheckRun.NotChecked;

        /// <summary>The words on the row's button.</summary>
        internal static string ButtonLabel(UiCheck check) => OffersFix(check) ? check.FixLabel ?? FixWords : CheckWords;

        /// <summary>
        /// The row. Its button is Fix while the check's last run found something <see cref="UiCheck.Fixable"/>, else
        /// Check; <paramref name="blockedBy"/> turns it off with the reason. The press comes back for the caller to act
        /// on after the event.
        /// </summary>
        internal static UiCheckPress Draw(UiCheck check, string blockedBy = null)
        {
            statusStyle ??= new GUIStyle(EditorStyles.miniLabel) { clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft };
            var state = State(check);
            string statusTip = check.Run == UiCheckRun.Stale ? StaleTooltip : check.StatusTooltip ?? check.Tooltip;
            var press = UiCheckPress.None;

            EditorGUILayout.BeginHorizontal();
            UiStatus.Icon(state, statusTip);
            EditorGUILayout.LabelField(new GUIContent(check.Name, check.Tooltip), GUILayout.Width(UiTheme.CheckNameWidth));
            int name = UiLandmarks.MarkLast(check.Name, check.Tooltip);
            // The status takes what the row leaves and is cut there: long words never widen the sidebar.
            var status = new GUIContent(StatusText(check), statusTip);
            // The row's height, so the small text stands level with the name.
            var statusRect = GUILayoutUtility.GetRect(GUIContent.none, statusStyle,
                GUILayout.Height(EditorGUIUtility.singleLineHeight), GUILayout.ExpandWidth(true));
            GUI.Label(statusRect, status, statusStyle);

            // Show only once the run found problems that have a place on the model: an idle chip would only
            // take the status's room.
            if (check.Shows && check.Run != UiCheckRun.NotChecked && check.Found > 0)
            {
                bool show = check.Shown;
                if (UiActions.Chip(ref show, "Show", ShowTooltip + check.ShowNote))
                    press = show ? UiCheckPress.Show : UiCheckPress.Hide;
            }

            if (!check.NoButton)
            {
                bool fix = OffersFix(check);
                string label = ButtonLabel(check);
                float width = Mathf.Max(UiTheme.RowButtonWidth, EditorStyles.miniButton.CalcSize(UiContent.Temp(label, null)).x);
                var role = !fix ? UiRole.Check : check.FixOverwrites ? UiRole.Overwrite : UiRole.Apply;
                if (UiActions.Row(label, fix ? check.FixTooltip : check.CheckTooltip ?? CheckTooltip, width, role, blockedBy))
                    press = fix ? UiCheckPress.Fix : UiCheckPress.Check;
            }
            EditorGUILayout.EndHorizontal();
            UiLandmarks.EndsRow(name);
            return press;
        }

        /// <summary>
        /// A group's summary for its closed header: "not checked" before any row ran, else the rows with
        /// problems by level ("1 error, 2 observations"), "OK", or "nothing read" when no row that ran read anything.
        /// </summary>
        internal static string Summary(params UiCheck[] checks)
        {
            int errors = 0, observations = 0;
            bool any = false, read = false;
            foreach (var check in checks)
            {
                if (check.Run == UiCheckRun.NotChecked) continue;
                any = true;
                read |= check.Found > 0 || check.NothingRead == null;
                if (check.Found == 0) continue;
                if (check.Level == UiState.Error) errors++;
                else observations++;
            }
            if (!any) return NotCheckedWords;
            return read ? Counted(errors, observations) : NothingReadWords;
        }

        /// <summary>"2 errors, 1 observation", "OK" when there is neither.</summary>
        internal static string Counted(int errors, int observations)
        {
            if (errors == 0 && observations == 0) return OkWords;
            string e = errors == 1 ? "1 error" : errors + " errors";
            string o = observations == 1 ? "1 observation" : observations + " observations";
            if (errors == 0) return o;
            return observations == 0 ? e : e + ", " + o;
        }
    }
}
