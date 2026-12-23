// GuidePane.cs — the guide beside the tabs: the page of the tab shown, the contents, or a
// lesson being taken, and under them what the control under the pointer does.
//
// The pages are the Markdown files of Documentation~/Guide (GuideLibrary), the same ones a
// reader sees on GitHub, in the language chosen at the pane's top. The hub owns the pane:
// it gives it its place, tells it which tab is shown and draws what a lesson points at.
using System;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class GuidePane
    {
        /// <summary>The page about the window itself: the tabs' rows, the canvas, the save.</summary>
        internal const string WindowPage = "window";
        const float UnderPointerHeight = 120f;

        readonly Action<string> openTab;
        readonly Action close;
        // The introduction of a lesson has a view of its own: over the first step both are laid out at once.
        readonly GuidePageView view = new GuidePageView(), introduction = new GuidePageView();
        Vector2 scroll, pointerScroll;
        // The page the user went to by a link or the contents; null: the page of the tab shown.
        string page;
        string pageTab;
        bool contents;
        // A page or the contents read in the middle of a lesson, which waits.
        bool aside;
        Rect seen;

        internal GuidePane(Action<string> openTab, Action close)
        {
            this.openTab = openTab;
            this.close = close;
        }

        /// <summary>The lesson being taken; null for none.</summary>
        internal GuideLessonRun Run { get; private set; }

        internal void StartLesson(string id)
        {
            var lesson = GuideLibrary.Book?.Find(id);
            if (lesson == null || !lesson.IsLesson || lesson.Steps.Count == 0) return;
            Run = new GuideLessonRun(lesson);
            BackToLesson();
        }

        internal void StopLesson()
        {
            Run = null;
            aside = false;
            scroll = Vector2.zero;
        }

        /// <summary>The lesson going on is shown again, from the top of its step.</summary>
        internal void BackToLesson()
        {
            aside = false;
            contents = false;
            scroll = Vector2.zero;
        }

        /// <summary>
        /// Shows a page, or the page of the tab shown without one; a lesson going on waits. From outside the pane
        /// <paramref name="tab"/> is the tab shown, so that the pane does not take it for one opened since.
        /// </summary>
        internal void ShowPage(string id, string tab = null)
        {
            page = id;
            if (tab != null) pageTab = tab;
            aside = Run != null;
            contents = false;
            scroll = Vector2.zero;
        }

        internal void ShowContents()
        {
            aside = Run != null;
            contents = true;
            scroll = Vector2.zero;
        }

        /// <summary>
        /// Draws the pane in <paramref name="rect"/> of the window. <paramref name="tab"/> is the tab shown and
        /// <paramref name="tabName"/> gives a tab's name by its id; <paramref name="under"/> is the control under the
        /// pointer, or the last one it was over.
        /// </summary>
        internal void Draw(Rect rect, string tab, Func<string, string> tabName, UiLandmark? under)
        {
            // Another tab opened: its page, wherever the user had gone in the guide.
            if (pageTab != tab)
            {
                pageTab = tab;
                if ((Run == null || aside) && !contents) ShowPage(null);
            }
            GUILayout.BeginArea(rect);
            using (UiLandmarks.Off())
            {
                Header();
                var book = GuideLibrary.Book;
                if (book == null || book.Empty)
                    UiStatus.Note(GuideWords.Of(book == null ? "Reading the guide…" : "This copy of the package came without the guide. It is on the package's page on GitHub."));
                else if (Run != null && !aside)
                    Lesson(rect.width, tab, tabName);
                else
                {
                    if (Run != null && UiActions.Button(GuideWords.Of("Back to the lesson"), Run.Lesson.Title, UiRole.Primary)) BackToLesson();
                    if (contents) Contents(book);
                    else Page(book, rect.width);
                }
                if (book != null && !book.Empty && !contents) UnderPointer(book, tab, under);
            }
            GUILayout.EndArea();
        }

        void Header()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                bool lesson = Run != null && !aside;
                if (ToolbarButton("This tab", "The page about the tab shown.", !contents && !lesson && page == null)) ShowPage(null);
                if (ToolbarButton("Contents", "Every page and lesson of the guide.", contents && !lesson)) ShowContents();
                GUILayout.FlexibleSpace();
                LanguageButton("RU", GuideLanguage.Russian);
                LanguageButton("EN", GuideLanguage.English);
                if (GUILayout.Button(UiContent.Temp("\u00d7", GuideWords.Of("Close the guide. The Guide button in the row of tabs opens it again.")),
                        EditorStyles.toolbarButton, GUILayout.Width(UiTheme.RowIconButtonWidth)))
                    close();
            }
        }

        static bool ToolbarButton(string words, string tooltip, bool on) =>
            GUILayout.Toggle(on, UiContent.Temp(GuideWords.Of(words), GuideWords.Of(tooltip)), EditorStyles.toolbarButton, GUILayout.ExpandWidth(false)) && !on;

        void LanguageButton(string words, GuideLanguage language)
        {
            bool on = GuideLibrary.Language == language;
            if (!GUILayout.Toggle(on, UiContent.Temp(words, GuideWords.Of("Language of the guide")), EditorStyles.toolbarButton, GUILayout.ExpandWidth(false)) || on) return;
            ChooseLanguage(language);
        }

        /// <summary>The guide in another language, the lesson going on at its step.</summary>
        internal void ChooseLanguage(GuideLanguage language)
        {
            if (Run != null)
            {
                pendingLesson = Run.Lesson.Id;
                pendingStep = Run.Index;
                pendingAside = aside;
                Run = null;
            }
            GuideLibrary.Language = language;
        }

        // The lesson to go on with once its book in the new language is read.
        string pendingLesson;
        int pendingStep;
        bool pendingAside;

        /// <summary>A lesson that waited for its book goes on. Called on every layout pass.</summary>
        internal void TakePending()
        {
            if (pendingLesson == null || GuideLibrary.Book == null) return;
            string id = pendingLesson;
            bool list = contents;
            pendingLesson = null;
            StartLesson(id);
            Run?.Go(pendingStep);
            if (Run != null && pendingAside)
            {
                aside = true;
                contents = list;
            }
            pendingStep = 0;
            pendingAside = false;
        }

        /// <summary>Starts a lesson as soon as the guide is read.</summary>
        internal void StartWhenRead(string id)
        {
            pendingLesson = id;
            pendingStep = 0;
            pendingAside = false;
        }

        // ── A page ──

        void Page(GuideBook book, float width)
        {
            var shown = (page != null ? book.Find(page) : book.OfTab(pageTab)) ?? book.Find(WindowPage);
            if (shown == null) { Contents(book); return; }
            BeginScroll();
            if (page == null && shown.Tab == null) WithoutPage();
            Title(shown.Title, width);
            var lesson = shown.Tab == null ? null : book.LessonOfTab(shown.Tab);
            if (lesson != null && LessonButton(lesson)) StartLesson(lesson.Id);
            string link = view.Draw(lesson != null ? shown.UnderItsLesson(lesson.Id) : shown.Blocks, TextWidth(width), Seen());
            EndScroll();
            if (link != null) Follow(link);
        }

        // The tab shown has no page: what it is for in a line, over the window's page.
        void WithoutPage()
        {
            var info = HubTabGroups.Info(pageTab);
            if (info == null || pageTab == HubTabGroups.StartId) return;
            UiStatus.Note(info.About + "\n" + GuideWords.Of("The guide has no page about this tab yet. Below is the page about the window."));
        }

        // The lesson's name under the button, where it wraps: on it, a long one would be cut in a narrow pane.
        static bool LessonButton(GuidePage lesson)
        {
            string words = GuideWords.Of("Start the lesson");
            if (lesson.Minutes > 0) words += " (" + GuideWords.Of("{0} min", lesson.Minutes) + ")";
            bool pressed = UiActions.Button(words, GuideWords.Of("Take the job step by step: the lesson points at each control in the window."), UiRole.Primary);
            UiStatus.Note(lesson.Title);
            return pressed;
        }

        // A title as wide as the text under it: measured without the scroll bar, its last word would stand behind it.
        static void Title(string words, float width) =>
            GUILayout.Label(words, GuidePageView.Title, GUILayout.Width(TextWidth(width)));

        void Follow(string link)
        {
            if (link.Contains("://")) { Application.OpenURL(link); return; }
            var target = GuideLibrary.Book?.Find(link);
            if (target == null) return;
            if (target.IsLesson) StartLesson(target.Id);
            else ShowPage(target.Id);
        }

        // ── The contents ──

        void Contents(GuideBook book)
        {
            BeginScroll();
            GUILayout.Label(GuideWords.Of("Pages"), EditorStyles.boldLabel);
            foreach (var entry in book.Pages)
                if (ContentsRow(entry)) ShowPage(entry.Id);
            UiSection.Gap();
            GUILayout.Label(GuideWords.Of("Lessons"), EditorStyles.boldLabel);
            foreach (var lesson in book.Lessons)
                if (ContentsRow(lesson)) StartLesson(lesson.Id);
            EndScroll();
        }

        static bool ContentsRow(GuidePage entry) => UiActions.Pick(false, entry.Title, entry.Summary);

        // ── A lesson ──

        void Lesson(float width, string tab, Func<string, string> tabName)
        {
            var step = Run.Step;
            int count = Run.Lesson.Steps.Count;
            BeginScroll();
            Title(Run.Lesson.Title, width);
            GUILayout.Label(GuideWords.Of("Step {0} of {1}", Run.Index + 1, count), EditorStyles.miniLabel);
            Rect bar = GUILayoutUtility.GetRect(0f, UiTheme.StepProgressHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(bar, UiTheme.TabProgressTrack);
                EditorGUI.DrawRect(HubTabBar.ProgressFill(bar, (Run.Index + 1f) / count), UiTheme.TabProgress);
            }
            UiSection.Gap();
            string link = null;
            // What to take and what is safe to press is said before the first step.
            if (Run.Index == 0 && Run.Lesson.Blocks.Count > 0)
            {
                link = introduction.Draw(Run.Lesson.Blocks, TextWidth(width), Seen());
                UiSection.Gap();
            }
            GUILayout.Label(step.Title, GuidePageView.Term, GUILayout.Width(TextWidth(width)));
            link = view.Draw(step.Blocks, TextWidth(width), Seen()) ?? link;
            if (step.Tab != null && step.Tab != tab)
            {
                UiStatus.Line(UiState.Warning, GuideWords.Of("This step is in the tab {0}.", tabName(step.Tab)));
                if (UiActions.Button(GuideWords.Of("Open the tab"), null)) openTab(step.Tab);
            }
            if (Run.StepDone) UiStatus.Line(UiState.Ok, GuideWords.Of("Done"));
            else if (Run.WorkCutShort) UiStatus.Line(UiState.Warning, GuideWords.Of("The work was cancelled or stopped by an error, so there is no result yet. Press the button again, or go on without it."));
            else if (Run.Missing) UiStatus.Line(UiState.Warning, GuideWords.Of(MissingWords));
            UiSection.Gap();
            StepButtons();
            EndScroll();
            if (link != null) Follow(link);
        }

        // The reasons it can be so: which one it is, the window cannot tell.
        internal const string MissingWords =
            "What this step is about is not in the window now. No model is shown, a step before was left out, or your model does not need this step.";

        // Next draws the eye only where nothing else is to be done first.
        internal static UiRole NextRole(GuideStep step, bool done) =>
            done ? UiRole.Apply : step.Done == GuideStepDone.Next ? UiRole.Primary : UiRole.Neutral;

        void StepButtons()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(Run.Index == 0))
                    if (UiActions.Button(GuideWords.Of("Back"), GuideWords.Of("Go to the step before."))) MoveTo(Run.Index - 1);
                if (Run.Last)
                {
                    if (UiActions.Button(GuideWords.Of("Finish"), null, UiRole.Apply)) { StopLesson(); return; }
                }
                else if (UiActions.Button(GuideWords.Of("Next"), GuideWords.Of("Go to the next step."), NextRole(Run.Step, Run.StepDone))) MoveTo(Run.Index + 1);
            }
            // On the last step Finish does the same.
            if (!Run.Last && UiActions.Button(GuideWords.Of("Stop the lesson"), null)) StopLesson();
        }

        void MoveTo(int step)
        {
            Run.Go(step);
            scroll = Vector2.zero;
        }

        // ── What the control under the pointer does ──

        void UnderPointer(GuideBook book, string tab, UiLandmark? under)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Height(UnderPointerHeight)))
            {
                GUILayout.Label(GuideWords.Of("Under the pointer"), EditorStyles.miniLabel);
                if (under.HasValue) GUILayout.Label(under.Value.Label, EditorStyles.boldLabel);
                pointerScroll = EditorGUILayout.BeginScrollView(pointerScroll);
                GUILayout.Label(under.HasValue ? Explain(book, tab, under.Value) : GuideWords.Of("Point at a control in the window to read what it does."), GuidePageView.Body);
                EditorGUILayout.EndScrollView();
            }
        }

        /// <summary>
        /// What the guide says of a control: the window's page of what the window draws, the tab's page of what the tab
        /// draws, for a button of one name is another thing in each; else the control's own tooltip.
        /// </summary>
        internal static string Explain(GuideBook book, string tab, UiLandmark control)
        {
            var page = control.OfWindow ? book.Find(WindowPage) : book.OfTab(tab);
            if (page != null && page.Controls.TryGetValue(control.Key, out string said)) return said;
            return string.IsNullOrEmpty(control.Tooltip) ? GuideWords.Of("Nothing is written about it yet.") : control.Tooltip;
        }

        // ── Layout ──

        void BeginScroll()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            GUILayout.BeginHorizontal();
            GUILayout.Space(UiTheme.GuidePadding);
            GUILayout.BeginVertical();
            GUILayout.Space(UiTheme.GuidePadding);
        }

        void EndScroll()
        {
            GUILayout.Space(UiTheme.GuidePadding);
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            EditorGUILayout.EndScrollView();
            if (Event.current.type == EventType.Repaint) seen = GUILayoutUtility.GetLastRect();
        }

        // The part of the scrolled column on the screen.
        Rect Seen() => new Rect(0f, scroll.y, seen.width, Mathf.Max(seen.height, 1f));

        static float TextWidth(float pane) => Mathf.Max(60f, pane - 2f * UiTheme.GuidePadding - GUI.skin.verticalScrollbar.fixedWidth - 6f);
    }
}
