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
        const float UnderPointerHeight = 104f;

        readonly Action<string> openTab;
        readonly Action close;
        readonly GuidePageView view = new GuidePageView();
        Vector2 scroll, pointerScroll;
        // The page the user went to by a link or the contents; null: the page of the tab shown.
        string page;
        string pageTab;
        bool contents;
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
            scroll = Vector2.zero;
            contents = false;
        }

        internal void StopLesson()
        {
            Run = null;
            scroll = Vector2.zero;
        }

        internal void ShowPage(string id)
        {
            page = id;
            contents = false;
            scroll = Vector2.zero;
        }

        internal void ShowContents()
        {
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
                if (Run == null && !contents) ShowPage(null);
            }
            GUILayout.BeginArea(rect);
            using (UiLandmarks.Off())
            {
                Header();
                var book = GuideLibrary.Book;
                if (book == null || book.Empty)
                    UiStatus.Note(GuideWords.Of(book == null ? "Reading the guide…" : "This copy of the package came without the guide. It is on the package's page on GitHub."));
                else if (Run != null)
                    Lesson(rect.width, tab, tabName);
                else if (contents)
                    Contents(book);
                else
                    Page(book, rect.width);
                if (book != null && !book.Empty && !contents) UnderPointer(book, tab, under);
            }
            GUILayout.EndArea();
        }

        void Header()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                bool lesson = Run != null;
                if (ToolbarButton("This tab", "The page about the tab shown.", !contents && !lesson && page == null))
                {
                    StopLesson();
                    ShowPage(null);
                }
                if (ToolbarButton("Contents", "Every page and lesson of the guide.", contents && !lesson))
                {
                    StopLesson();
                    ShowContents();
                }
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
            string lesson = Run?.Lesson.Id;
            int step = Run?.Index ?? 0;
            GuideLibrary.Language = language;
            Run = null;
            pendingLesson = lesson;
            pendingStep = step;
        }

        // The lesson to go on with once its book in the new language is read.
        string pendingLesson;
        int pendingStep;

        /// <summary>A lesson that waited for its book goes on. Called on every layout pass.</summary>
        internal void TakePending()
        {
            if (pendingLesson == null || GuideLibrary.Book == null) return;
            string id = pendingLesson;
            pendingLesson = null;
            StartLesson(id);
            Run?.Go(pendingStep);
            pendingStep = 0;
        }

        /// <summary>Starts a lesson as soon as the guide is read.</summary>
        internal void StartWhenRead(string id)
        {
            pendingLesson = id;
            pendingStep = 0;
        }

        // ── A page ──

        void Page(GuideBook book, float width)
        {
            var shown = (page != null ? book.Find(page) : book.OfTab(pageTab)) ?? book.Find(WindowPage);
            if (shown == null) { Contents(book); return; }
            BeginScroll();
            GUILayout.Label(shown.Title, GuidePageView.Title);
            var lesson = shown.Tab == null ? null : book.LessonOfTab(shown.Tab);
            if (lesson != null && LessonButton(lesson)) StartLesson(lesson.Id);
            string link = view.Draw(shown.Blocks, TextWidth(width), Seen());
            EndScroll();
            if (link != null) Follow(link);
        }

        static bool LessonButton(GuidePage lesson)
        {
            string words = GuideWords.Of("Lesson") + ": " + lesson.Title;
            if (lesson.Minutes > 0) words += " (" + GuideWords.Of("{0} min", lesson.Minutes) + ")";
            return UiActions.Button(words, GuideWords.Of("Take the job step by step: the lesson points at each control in the window."), UiRole.Primary);
        }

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
            GUILayout.Label(Run.Lesson.Title, GuidePageView.Title);
            GUILayout.Label(GuideWords.Of("Step {0} of {1}", Run.Index + 1, count), EditorStyles.miniLabel);
            Rect bar = GUILayoutUtility.GetRect(0f, UiTheme.StepProgressHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(bar, UiTheme.TabProgressTrack);
                EditorGUI.DrawRect(HubTabBar.ProgressFill(bar, (Run.Index + 1f) / count), UiTheme.TabProgress);
            }
            UiSection.Gap();
            GUILayout.Label(step.Title, EditorStyles.boldLabel);
            string link = view.Draw(step.Blocks, TextWidth(width), Seen());
            if (step.Tab != null && step.Tab != tab)
            {
                UiStatus.Line(UiState.Warning, GuideWords.Of("This step is in the tab {0}.", tabName(step.Tab)));
                if (UiActions.Button(GuideWords.Of("Open the tab"), null)) openTab(step.Tab);
            }
            if (Run.StepDone) UiStatus.Line(UiState.Ok, GuideWords.Of("Done"));
            UiSection.Gap();
            StepButtons();
            EndScroll();
            if (link != null) Follow(link);
        }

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
                else if (UiActions.Button(GuideWords.Of("Next"), GuideWords.Of("Go to the next step."), Run.StepDone ? UiRole.Apply : UiRole.Primary)) MoveTo(Run.Index + 1);
            }
            if (UiActions.Button(GuideWords.Of("Stop the lesson"), null)) StopLesson();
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
                GUILayout.Label(under.HasValue ? under.Value.Label : GuideWords.Of("Under the pointer"), EditorStyles.boldLabel);
                pointerScroll = EditorGUILayout.BeginScrollView(pointerScroll);
                GUILayout.Label(under.HasValue ? Explain(book, tab, under.Value) : GuideWords.Of("Point at a control of the tab to read what it does."), GuidePageView.Body);
                EditorGUILayout.EndScrollView();
            }
        }

        /// <summary>What the guide says of a control: the tab's page, the window's, else the control's own tooltip.</summary>
        internal static string Explain(GuideBook book, string tab, UiLandmark control)
        {
            if (book.OfTab(tab) is GuidePage own && own.Controls.TryGetValue(control.Key, out string said)) return said;
            if (book.Find(WindowPage) is GuidePage window && window.Controls.TryGetValue(control.Key, out said)) return said;
            return control.Tooltip ?? "";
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
