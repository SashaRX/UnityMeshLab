// UvToolHub.Guide.cs — the guide's place in the window: its button in the row of tabs, its
// pane at the right of the tab, and what a lesson points at over the tab.
//
// The pane takes its width from the tab: everything the tab is drawn in is BodyWidth wide,
// never the window's. While the guide is open the controls drawn are remembered by their
// words (UiLandmarks), so the pane can say what the one under the pointer does and a lesson
// can put a frame round the one it is about. Nothing here repaints on its own: the window is
// drawn ten times a second as it is (OnInspectorUpdate), which is what a lesson watches by.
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
        bool pointedReached;
        GuideStep pointedStep;
        double pointedAt;
        bool revealed;

        /// <summary>The width the tab shown is drawn in: the window's, less the guide's.</summary>
        float BodyWidth => Mathf.Max(0f, position.width - guideTakes);

        GuidePane Guide => guide ??= new GuidePane(SelectToolById, () => SetGuide(false));

        /// <summary>
        /// The width the guide takes of a window this wide: what the user gave it, less where the tab beside it would be
        /// left too little to work in.
        /// </summary>
        internal static float GuideWidthFor(float wanted, float window) =>
            Mathf.Clamp(Mathf.Min(wanted, window - UiTheme.SplitWidth - UiTheme.GuideLeaves), UiTheme.GuideMinWidth, UiTheme.GuideMaxWidth);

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
                guideTakes = guideOpen ? GuideWidthFor(guideWidth, position.width) + UiTheme.SplitWidth : 0f;
                if (guideOpen)
                {
                    Guide.TakePending();
                    LookAtLesson();
                }
            }
            UiLandmarks.Begin(guideOpen, new Rect(0, 0, position.width, position.height));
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
            bool found = UiLandmarks.Find(UiLandmarks.Shown, run.Step.Target, out _, out bool reached);
            bool moved = run.Look(new GuideSight
            {
                Tab = ActiveTool?.ToolId,
                Model = ctx.MeshEntries != null && ctx.MeshEntries.Count > 0,
                Busy = UvProgress.IsActive || ToolBusy() || AnyToolWorking(),
                CutShort = UvProgress.CutShort,
                Target = found && reached,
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
            if (run == null) { pointedKey = null; pointedStep = null; return; }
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
            if (!target.OnScreen)
            {
                // Scrolled in once for a step; after that the user may scroll it away.
                if (!revealed) UiLandmarks.Reveal(mark);
                revealed = true;
                return;
            }
            revealed = true;
            GuidePointer.Draw(target.Rect, run.Step.Title, GuideWords.Of(PointerWords(run.Step, elsewhere || !reached)),
                new Rect(0, 0, BodyWidth, position.height), Event.current.mousePosition, now - pointedAt);
        }

        static string PointerWords(GuideStep step, bool onTheWay)
        {
            if (onTheWay) return "Open this first";
            return step.Done == GuideStepDone.Press || step.Done == GuideStepDone.Finish ? "Press this" : "Look here";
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
