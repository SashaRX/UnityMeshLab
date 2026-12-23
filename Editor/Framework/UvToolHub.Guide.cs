// UvToolHub.Guide.cs — the guide's place in the window: its button in the row of tabs, its
// pane at the right of the tab, and what a lesson points at over the tab.
//
// The pane takes its width from the tab: everything the tab is drawn in is BodyWidth wide,
// never the window's. While the guide is open the controls drawn are remembered by their
// words (UiLandmarks), so the pane can say what the one under the pointer does and a lesson
// can put a frame round the one it is about. Nothing here repaints on its own: the window is
// drawn ten times a second as it is (OnInspectorUpdate), which is what a lesson watches by.
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class UvToolHub
    {
        const float GuideButtonWidth = 60f;
        static readonly GUIContent GuideLabel = new GUIContent("Guide",
            "What this tab does and how, beside it, in English or Russian; the control under the pointer explained; lessons that show the way step by step.");

        GuidePane guide;
        bool guideOpen;
        float guideWidth = UiTheme.GuideWidth;
        // The width taken on the layout pass, kept for the event after it.
        float guideTakes;
        UiLandmark? underPointer;
        // What the lesson points at: the control found, and since when.
        string pointedKey;
        bool pointedReached, pointedClosed;
        GuideStep pointedStep;
        double pointedAt;
        bool revealed;

        /// <summary>The width the tab shown is drawn in: the window's, less the guide's.</summary>
        float BodyWidth => Mathf.Max(0f, position.width - guideTakes);

        GuidePane Guide => guide ??= new GuidePane(SelectToolById, () => SetGuide(false));

        /// <summary>
        /// The width the guide takes of a window this wide: what the user gave it, less where the tab beside it, with a
        /// <paramref name="rightColumn"/> or without, would be left too little to work in.
        /// </summary>
        internal static float GuideWidthFor(float wanted, float window, bool rightColumn = false) =>
            Mathf.Clamp(Mathf.Min(wanted, window - UiTheme.SplitWidth - LeavesTab(rightColumn)), UiTheme.GuideMinWidth, UiTheme.GuideMaxWidth);

        static float LeavesTab(bool rightColumn) =>
            UiTheme.GuideLeaves + (rightColumn ? UiTheme.SplitWidth + UiTheme.RightColumnMinWidth : 0f);

        /// <summary>
        /// The narrowest the window can be made: with the guide open the tab beside it keeps room for its settings, its view
        /// and its right column, where it has one.
        /// </summary>
        internal static float LeastWidth(bool guide, bool rightColumn) =>
            guide ? UiTheme.SplitWidth + UiTheme.GuideMinWidth + LeavesTab(rightColumn) : 800f;

        // Not while the window is being drawn: it may be made wider at once.
        void KeepLeastSize()
        {
            var least = new Vector2(LeastWidth(guideOpen, ActiveTool is IUvToolRightSidebar), 500f);
            if (minSize != least) minSize = least;
        }

        void SetGuide(bool open)
        {
            if (guideOpen == open) return;
            guideOpen = open;
            underPointer = null;
            if (!open) guide?.StopLesson();
            Repaint();
        }

        /// <summary>Opens the guide at a page, or at the page of the tab shown without one.</summary>
        internal void OpenGuide(string page = null)
        {
            SetGuide(true);
            Guide.StopLesson();
            Guide.ShowPage(page, ActiveTool?.ToolId);
        }

        /// <summary>Opens the guide with a lesson in it.</summary>
        internal void OpenLesson(string id)
        {
            SetGuide(true);
            Guide.StartWhenRead(id);
        }

        internal void ChooseGuideLanguage(GuideLanguage language)
        {
            Guide.ChooseLanguage(language);
            Repaint();
        }

        void DrawGuideButton(Rect rect)
        {
            bool now = GUI.Toggle(rect, guideOpen, GuideLabel, EditorStyles.toolbarButton);
            UiLandmarks.Mark(GuideLabel.text, GuideLabel.tooltip, rect);
            if (now != guideOpen) SetGuide(now);
        }

        void BeginGuide(bool layoutPass)
        {
            if (layoutPass)
            {
                guideTakes = guideOpen ? GuideWidthFor(guideWidth, position.width, ActiveTool is IUvToolRightSidebar) + UiTheme.SplitWidth : 0f;
                if (guideOpen)
                {
                    Guide.TakePending();
                    LookAtLesson();
                }
            }
            UiLandmarks.Begin(guideOpen, new Rect(0, 0, position.width, TabRowHeight * 2f));
            UiLandmarks.PressedNow -= OnControlPressed;
            if (guideOpen) UiLandmarks.PressedNow += OnControlPressed;
        }

        // Closing the window: nothing of it is told about controls any more, and nothing is marked for it.
        void ForgetGuide()
        {
            UiLandmarks.PressedNow -= OnControlPressed;
            UiLandmarks.Begin(false, default);
        }

        void OnControlPressed(string key, Vector2? at)
        {
            var run = guide?.Run;
            if (run != null && UiLandmarks.IsPressOf(UiLandmarks.Shown, run.Step.Target, key, at)) run.Pressed(key, EditorApplication.timeSinceStartup);
        }

        // Holds the lesson's step against the window: a step done by what the user did brings the next one.
        void LookAtLesson()
        {
            var run = guide.Run;
            if (run == null) return;
            bool found = UiLandmarks.Find(UiLandmarks.Shown, run.Step.Target, out var mark, out bool reached);
            bool here = run.Step.Tab == null || run.Step.Tab == ActiveTool?.ToolId;
            bool moved = run.Look(new GuideSight
            {
                Tab = ActiveTool?.ToolId,
                Model = ActiveTool is IUvToolOwnModel own ? own.Model != null : ctx.MeshEntries != null && ctx.MeshEntries.Count > 0,
                Busy = UvProgress.IsActive || ToolBusy() || AnyToolWorking(),
                CutShort = UvProgress.CutShort,
                Target = found && reached,
                Missing = here && run.Step.Target.Length > 0 && UiLandmarks.Shown.Count > 0 && !reached && !(found && mark.Closed),
                Time = EditorApplication.timeSinceStartup,
            });
            if (moved) guide.BackToLesson();
        }

        bool AnyToolWorking()
        {
            foreach (var tool in tools)
                if (tool is IUvToolBackground background && background.Working) return true;
            return false;
        }

        void DrawGuide()
        {
            if (guideTakes <= 0f || !guideOpen) return;
            float top = HubToolbarHeight, tall = Mathf.Max(0, position.height - top - ProgressStripsHeight);
            var strip = new Rect(BodyWidth, top, UiTheme.SplitWidth, tall);
            float body = BodyWidth;
            if (UiSplit.VerticalAt(strip, ref body, position.width - UiTheme.GuideWidth - UiTheme.SplitWidth, out _))
                guideWidth = Mathf.Clamp(position.width - body - UiTheme.SplitWidth, UiTheme.GuideMinWidth, UiTheme.GuideMaxWidth);
            TakeUnderPointer();
            Guide.Draw(new Rect(strip.xMax, top, Mathf.Max(0f, position.width - strip.xMax), tall), ActiveTool?.ToolId, ToolNameOf, underPointer);
        }

        string ToolNameOf(string toolId) => tools.Find(tool => tool.ToolId == toolId)?.ToolName ?? toolId;

        // Over the pane itself: right of the tab, under the rows of tabs and over the strips, which are as wide as the window.
        bool OverGuide(Vector2 at) => at.x >= BodyWidth && at.y > HubToolbarHeight && at.y < position.height - ProgressStripsHeight;

        // The control under the pointer; past the tab's edge the last one stays, to be read in the pane.
        void TakeUnderPointer()
        {
            if (Event.current.type != EventType.MouseMove) return;
            if (OverGuide(Event.current.mousePosition)) return;
            if (!UiLandmarks.At(UiLandmarks.Shown, Event.current.mousePosition, out var now)) return;
            if (underPointer.HasValue && underPointer.Value.Key == now.Key && underPointer.Value.Label == now.Label) return;
            underPointer = now;
            Repaint();
        }

        // Last in the window's pass: what the lesson points at is drawn over the tab.
        void EndGuide()
        {
            UiLandmarks.End();
            if (Event.current.type != EventType.Repaint) return;
            var run = guideOpen ? guide?.Run : null;
            // A press that was made asks for nothing more: pressed again, the button would do its work again.
            if (run == null || run.StepDone && run.Step.AsksPress) { pointedKey = null; pointedStep = null; return; }
            var path = PathOf(run.Step, out bool elsewhere);
            int mark = UiLandmarks.Find(UiLandmarks.Shown, path, out bool reached);
            if (mark < 0) { pointedKey = null; return; }
            var target = UiLandmarks.Shown[mark];
            double now = EditorApplication.timeSinceStartup;
            if (pointedKey != target.Key || pointedReached != reached || pointedStep != run.Step)
            {
                pointedKey = target.Key;
                pointedReached = reached;
                pointedStep = run.Step;
                pointedAt = now;
                revealed = false;
            }
            // Opened by the user just now, the title has a box to show.
            else if (pointedClosed && !target.Closed) revealed = false;
            pointedClosed = target.Closed;
            // Scrolled in once for a step; after that the user may scroll it away. A title comes with the box under it: that
            // is what the step tells to read.
            if (!revealed && (!target.OnScreen || reached && target.CutOff))
            {
                UiLandmarks.Reveal(mark);
                revealed = true;
                Repaint();
                return;
            }
            // A tab just opened may still be laying itself out: a control in view for a moment has not had its scroll yet.
            if (now - pointedAt > SettleSeconds) revealed = true;
            if (!target.OnScreen) return;
            float strips = position.height - ProgressStripsHeight;
            var body = new Rect(0, HubToolbarHeight, BodyWidth, Mathf.Max(0f, strips - HubToolbarHeight));
            Rect view = CanvasView();
            // Beside a control of the canvas itself (the switch UV | 3D) the words stay over the picture, off its bars.
            Rect bounds = view.Contains(target.Rect.center) ? view : new Rect(0, 0, BodyWidth, strips);
            GuidePointer.Draw(UiLandmarks.Shown, mark, run.Step.Title, GuideWords.Of(PointerWords(run.Step, target, reached, elsewhere, run.Working)),
                ShadedParts(position.size, BodyWidth, TabRowHeight * 2f, strips), bounds, RoomsFor(target.Rect, target.Column, body, view),
                Event.current.mousePosition, now - pointedAt);
        }

        const double SettleSeconds = .5;

        /// <summary>The few words beside the control the lesson points at.</summary>
        internal static string PointerWords(GuideStep step, UiLandmark target, bool reached, bool elsewhere, bool working)
        {
            // A title the step asks to press is pressed; any other closed one keeps what the step is about.
            if (elsewhere || target.Closed && !(reached && step.AsksPress)) return "Open this first";
            if (reached && working) return "Wait: the work is running";
            if (!target.Enabled) return "It is off now: point at it to read why";
            return reached && step.AsksPress ? "Press this" : "Look here";
        }

        /// <summary>
        /// What the shade falls on: everything but the guide's pane. The rows of tabs and the strips are as wide as the
        /// window, what stands between them as wide as the tab.
        /// </summary>
        internal static Rect[] ShadedParts(Vector2 window, float body, float rows, float strips) => new[]
        {
            new Rect(0, 0, window.x, rows),
            new Rect(0, rows, body, Mathf.Max(0f, strips - rows)),
            new Rect(0, strips, window.x, Mathf.Max(0f, window.y - strips)),
        };

        /// <summary>
        /// Where the lesson's words stand clear of a control's neighbours, the best first: for a tab's button the body under
        /// the rows and then the canvas, for a control of a column the canvas beside it, or in a full-window tab what the
        /// column leaves of the body: of the pane at the right that is what stands left of it, for a control near that edge
        /// (one far into the pane keeps the words at its own side). <paramref name="canvas"/> is empty where the tab has none.
        /// </summary>
        internal static Rect[] RoomsFor(Rect target, Rect column, Rect body, Rect canvas)
        {
            bool hasCanvas = canvas.width > 0f && canvas.height > 0f;
            if (target.center.y <= body.yMin || target.center.y >= body.yMax)
                return hasCanvas ? new[] { body, canvas } : new[] { body };
            if (hasCanvas) return canvas.Contains(target.center) ? Array.Empty<Rect>() : new[] { canvas };
            if (column.xMax < body.xMax - UiTheme.SplitWidth) return new[] { Rect.MinMaxRect(column.xMax, body.yMin, body.xMax, body.yMax) };
            bool nearLeft = column.xMin > body.xMin + UiTheme.SplitWidth && target.xMin - column.xMin < UiTheme.GuideCalloutWidth;
            return nearLeft ? new[] { Rect.MinMaxRect(body.xMin, body.yMin, column.xMin, body.yMax) } : Array.Empty<Rect>();
        }

        // The part of the window the model or its UVs are drawn in, between the canvas's bars; none in a full-window tab.
        Rect CanvasView()
        {
            if (ActiveTool is IUvToolFullWindow) return default;
            bool right = ActiveTool is IUvToolRightSidebar;
            float left = ResolveColumnWidths(BodyWidth, sideW, rightSideW, right).x + SplitterWidth(BodyWidth, right);
            return new Rect(left + canvasArea.x, HubToolbarHeight + columnTop + canvasArea.y, canvasArea.width, canvasArea.height);
        }

        // The way to a step's control: while another tab is shown, that is the step's group and tab.
        IReadOnlyList<string> PathOf(GuideStep step, out bool elsewhere)
        {
            elsewhere = step.Tab != null && step.Tab != ActiveTool?.ToolId && tools.Exists(tool => tool.ToolId == step.Tab);
            if (!elsewhere) return step.Target;
            return new[] { HubTabGroups.Of(step.Tab).Title, ToolNameOf(step.Tab) };
        }
    }
}
