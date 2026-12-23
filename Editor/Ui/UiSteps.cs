// UiSteps.cs — a tab that works in steps: the steps in a list on the left, each with
// its state, what it holds now and the action that belongs to it, and the chosen step
// in the rest of the window. Between the list and the step stands a divider the user
// drags (UiSplit; the list's width is kept per project, a double click gives the
// default back). A window too narrow for the list beside a step's own two columns
// has the steps as a row of tabs over the step.
//
//   UiSteps.Draw("LightProbes.Steps", steps, current, Select, RunAction,
//       width => UiColumns.Draw("LightProbes.Columns", ref scroll, Settings, Result, width));
//
// The chosen step is the pressed one, as a chip or a segment is: never a tint, colour
// says what a button does. A step's state is the icon before its name (UiState). The
// step lays itself out by the width it is handed, and owns its scrolling.
//
// A click is answered after the step was drawn: the step on screen does not change
// in the middle of an event. Up / Down choose the step above or below, Home / End the
// first and the last (UiKeys), once the list was clicked or while no other list was.
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>One step of a tab that works in steps, as the list shows it.</summary>
    internal struct UiStep
    {
        /// <summary>The step's name, with its number when the steps follow each other ("2  Rooms").</summary>
        public string Title;
        /// <summary>What the step holds now, under its name ("12 ticked, result 340").</summary>
        public string Summary;
        /// <summary>What the step is for.</summary>
        public string Tooltip;
        /// <summary>The icon before the name; null for a step that has no state (a view, not a stage of the work).</summary>
        public UiState? State;
        /// <summary>Stands apart from the steps before it: not one of the numbered ones.</summary>
        public bool Apart;
        /// <summary>The step's action as a small button under it (null: none), with what it does and why it is off.</summary>
        public string Action, ActionTooltip, ActionBlockedBy;
        /// <summary>
        /// The step's work in flight, 0..1, below 0 while it is not known; null while none runs. Drawn on the step's
        /// button in the colour of its state, beside the strip at the bottom of the window, which has the Cancel.
        /// </summary>
        public float? Progress;
    }

    internal static class UiSteps
    {
        static readonly Dictionary<string, Vector2> Scrolls = new Dictionary<string, Vector2>();
        static GUIStyle stepStyle;
        // The list whose chosen step is to be scrolled into view on the next repaint (a key chose it).
        static string reveal;

        // A step's name in bold over its summary, room for the state's icon before them.
        static GUIStyle StepStyle
        {
            get
            {
                if (stepStyle == null)
                    stepStyle = new GUIStyle(GUI.skin.button)
                    {
                        alignment = TextAnchor.MiddleLeft,
                        richText = true,
                        wordWrap = true,
                        fixedHeight = 0f,
                        padding = new RectOffset(IconRoom, 6, 6, 6),
                    };
                return stepStyle;
            }
        }

        static int IconRoom => Mathf.RoundToInt(UiTheme.StateIconWidth) + 8;

        /// <summary>Whether a window this wide has the list beside the step (else the steps are a row of tabs).</summary>
        internal static bool Beside(float windowWidth) => windowWidth >= UiTheme.StepsBesideWidth;

        /// <summary>
        /// The list's width in a window: what the user asked for, between what a step's name
        /// needs and what leaves the step its two columns.
        /// </summary>
        internal static float ListWidthFor(float wanted, float windowWidth)
        {
            float most = Mathf.Max(UiTheme.StepsMinWidth, windowWidth - UiTheme.SplitWidth - UiTheme.StepColumnsWidth);
            return Mathf.Clamp(wanted, UiTheme.StepsMinWidth, most);
        }

        /// <summary>The width a step is drawn in: the window's beside a list this wide, or the whole of it.</summary>
        internal static float ContentWidthFor(float windowWidth, float listWidth) =>
            Beside(windowWidth) ? Mathf.Max(0f, windowWidth - listWidth - UiTheme.SplitWidth) : windowWidth;

        /// <summary>A step in the list: its name in bold, what it holds now in small text under it.</summary>
        internal static string StepText(UiStep step) => string.IsNullOrEmpty(step.Summary)
            ? "<b>" + step.Title + "</b>"
            : "<b>" + step.Title + "</b>\n<size=" + UiTheme.StepSummaryFontSize + ">" + step.Summary + "</size>";

        /// <summary>A step in the row of tabs: its name; what it is for and what it holds now are the tooltip.</summary>
        internal static string TabTooltip(UiStep step) => string.IsNullOrEmpty(step.Summary) ? step.Tooltip : step.Tooltip + ": " + step.Summary;

        /// <summary>
        /// Draws the steps and the chosen one. <paramref name="key"/> ("Tab.Steps") is what the
        /// list's width is kept under. <paramref name="select"/> is told the step clicked,
        /// <paramref name="act"/> the step whose action was pressed (the tab chooses that step and
        /// starts the work), both after <paramref name="content"/> drew the current step in the
        /// width it is handed.
        /// </summary>
        internal static void Draw(string key, IReadOnlyList<UiStep> steps, int current, Action<int> select, Action<int> act, Action<float> content)
        {
            float window = UiColumns.WindowWidth;
            int picked = -1, acted = -1;
            if (!Beside(window))
            {
                picked = Tabs(steps, current);
                content(window);
            }
            else
            {
                float width = ListWidthFor(UiSizes.Get(key, UiTheme.StepsWidth), window);
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUILayout.VerticalScope(GUILayout.Width(width)))
                        List(key, steps, current, out picked, out acted);
                    bool changed = UiSplit.Vertical(ref width, UiTheme.StepsWidth, out bool released);
                    if (changed || released) UiSizes.Set(key, ListWidthFor(width, window), released);
                    using (new EditorGUILayout.VerticalScope())
                        content(ContentWidthFor(window, width));
                }
            }
            if (picked >= 0)
            {
                UiKeys.Claim(KeysOf(key));
                UiLandmarks.Pressed(steps[picked].Title);
            }
            else picked = KeyPicked(key, steps.Count, current);
            if (acted >= 0) act(acted);
            else if (picked >= 0 && picked != current) select(picked);
        }

        static string KeysOf(string key) => "Steps:" + key;

        // Up / Down (Left / Right in the row of tabs too) choose the step above or below, Home / End the first and the last,
        // as in a list: the list shown is scrolled to the step chosen.
        static int KeyPicked(string key, int count, int current)
        {
            string list = KeysOf(key);
            var pressed = UiKeys.Read(list);
            if (pressed == UiKey.Left) pressed = UiKey.Up;
            else if (pressed == UiKey.Right) pressed = UiKey.Down;
            if (!UiKeys.Moves(pressed)) return -1;
            UiKeys.Use(list);
            int next = UiKeys.Step(pressed, current, count, 1);
            if (next != current) reveal = key;
            return next;
        }

        static int Tabs(IReadOnlyList<UiStep> steps, int current)
        {
            var labels = new GUIContent[steps.Count];
            for (int i = 0; i < steps.Count; i++) labels[i] = new GUIContent(steps[i].Title, TabTooltip(steps[i]));
            int picked = GUILayout.Toolbar(current, labels);
            if (Event.current.type == EventType.Repaint)
            {
                Rect row = GUILayoutUtility.GetLastRect();
                for (int i = 0; i < steps.Count; i++)
                {
                    DrawProgress(TabRect(row, i, steps.Count), steps[i]);
                    int mark = UiLandmarks.Mark(steps[i].Title, steps[i].Tooltip, TabRect(row, i, steps.Count));
                    if (i != current) UiLandmarks.Ends(mark);
                }
            }
            return picked == current ? -1 : picked;
        }

        static void List(string key, IReadOnlyList<UiStep> steps, int current, out int picked, out int acted)
        {
            picked = -1;
            acted = -1;
            Scrolls.TryGetValue(key, out Vector2 scroll);
            // Up and down only: a step's text wraps inside the list's width.
            scroll = EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            for (int i = 0; i < steps.Count; i++)
            {
                if (steps[i].Apart) GUILayout.Space(UiTheme.StepsApartGap);
                if (Step(steps[i], i == current, reveal == key, out int mark)) picked = i;
                if (StepAction(steps[i])) acted = i;
                // What the chosen step holds stands in the pane after the list; the others hold their action only.
                if (i != current) UiLandmarks.Ends(mark);
                GUILayout.Space(UiTheme.RowGap);
            }
            EditorGUILayout.EndScrollView();
            if (reveal == key && Event.current.type == EventType.Repaint) reveal = null;
            Scrolls[key] = scroll;
        }

        // The step as a button that stays pressed while it is the chosen one. True when it was clicked.
        static bool Step(UiStep step, bool chosen, bool revealChosen, out int mark)
        {
            var text = new GUIContent(StepText(step), step.Tooltip);
            Rect row = GUILayoutUtility.GetRect(text, StepStyle, GUILayout.ExpandWidth(true));
            if (chosen && revealChosen && Event.current.type == EventType.Repaint)
            {
                // The scroll view takes the new place on the next pass: one more repaint brings it.
                GUI.ScrollTo(row);
                EditorWindow.focusedWindow?.Repaint();
            }
            bool clicked = GUI.Toggle(row, chosen, text, StepStyle) != chosen;
            if (step.State.HasValue && Event.current.type == EventType.Repaint)
                UiStatus.Icon(new Rect(row.x + UiTheme.RowGap, row.y, IconRoom, row.height), step.State.Value);
            if (Event.current.type == EventType.Repaint) DrawProgress(row, step);
            mark = UiLandmarks.Mark(step.Title, step.Tooltip, row);
            return clicked;
        }

        /// <summary>The button of step <paramref name="index"/> in the row of tabs: the row in equal parts.</summary>
        internal static Rect TabRect(Rect row, int index, int count)
        {
            float width = count > 0 ? row.width / count : 0f;
            return new Rect(row.x + index * width, row.y, width, row.height);
        }

        /// <summary>The part of a step's button its work has done: all of it while the fraction is not known.</summary>
        internal static Rect ProgressDone(Rect button, float fraction)
        {
            float share = fraction < 0f ? 1f : Mathf.Clamp01(fraction);
            return new Rect(button.x + 1f, button.y + 1f, Mathf.Max(0f, button.width - 2f) * share, Mathf.Max(0f, button.height - 2f));
        }

        // The step's work in flight on its button: the done part washed in the state's colour, pulsing as a working
        // tab's button does, over a bar along the lower edge. Nothing repaints for it: the hub repaints the window
        // ten times a second while it lives.
        static void DrawProgress(Rect button, UiStep step) => DrawProgress(button, step.State, step.Progress);

        /// <summary>Work in flight on a button (a step's, a stage's action): nothing while <paramref name="progress"/> is null. Call on repaint.</summary>
        internal static void DrawProgress(Rect button, UiState? state, float? progress)
        {
            if (!progress.HasValue) return;
            Rect done = ProgressDone(button, progress.Value);
            EditorGUI.DrawRect(done, UiTheme.StepProgressWash(state, HubTabBar.Pulse(EditorApplication.timeSinceStartup)));
            EditorGUI.DrawRect(new Rect(done.x, done.yMax - UiTheme.StepProgressHeight, done.width, UiTheme.StepProgressHeight), UiTheme.StepProgress(state));
        }

        static bool StepAction(UiStep step)
        {
            if (string.IsNullOrEmpty(step.Action)) return false;
            bool pressed;
            using (new EditorGUI.DisabledScope(!string.IsNullOrEmpty(step.ActionBlockedBy)))
            {
                pressed = GUILayout.Button(new GUIContent(step.Action, UiActions.Tooltip(step.ActionTooltip, step.ActionBlockedBy)), EditorStyles.miniButton);
                UiLandmarks.MarkLast(step.Action, step.ActionTooltip);
            }
            if (pressed) UiLandmarks.Pressed(step.Action);
            return pressed;
        }
    }
}
