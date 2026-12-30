// StartTool.cs — the Start tab: the first thing a new user sees.
//
// It answers "which tab do I need?": every job Mesh Lab does as a card, in the groups of
// the window's first row, with the tab that does it and the lesson that shows how. Over
// the cards, what the window works on now, since most tabs do nothing without a model.
//
// The words of a card are the guide's (the title and the first paragraph of the tab's
// page), in the language the guide is read in; without a guide, HubTabGroups' own.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    [MeshLabTool(HubTabGroups.StartId, MeshLabLibraries.Core)]
    internal sealed class StartTool : MeshLabTab, IUvToolFullWindow
    {
        public override string ToolName => "Start";
        public override string ToolId => HubTabGroups.StartId;
        public override int ToolOrder => -100;

        // Why a tab is not there to open, by its id: a tab turned off in the settings. Read when the tab is opened.
        readonly Dictionary<string, string> unavailable = new Dictionary<string, string>();
        Vector2 scroll;

        static readonly UiStyle titleStyle = new UiStyle(() => new GUIStyle(EditorStyles.boldLabel) { fontSize = UiTheme.GuideTitleFontSize });
        static readonly UiStyle cardTitleStyle = new UiStyle(() => new GUIStyle(EditorStyles.boldLabel) { wordWrap = true });
        static readonly UiStyle cardTextStyle = new UiStyle(() => new GUIStyle(EditorStyles.wordWrappedMiniLabel));
        static GUIStyle TitleStyle => titleStyle.Value;
        static GUIStyle CardTitleStyle => cardTitleStyle.Value;
        static GUIStyle CardTextStyle => cardTextStyle.Value;

        protected override void OnActivated()
        {
            unavailable.Clear();
            var settings = MeshLabProjectSettings.Instance;
            var registry = new MeshLabModuleRegistry(settings.disabledToolIds, settings.disabledLibraryIds);
            foreach (var type in MeshLabModuleRegistry.ToolTypes())
            {
                string id = MeshLabModuleRegistry.Metadata(type)?.Id;
                string reason = registry.ToolUnavailableReason(type);
                if (id != null && reason != null) unavailable[id] = reason;
            }
        }

        public void OnDrawWindowContent()
        {
            var book = GuideLibrary.Book;
            float width = UiColumns.WindowWidth - UiTheme.SettingsChrome;
            scroll = EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            UiSection.Gap();
            ShownModel();
            UiSection.Gap();
            FirstTime();
            UiSection.Gap();
            GUILayout.Label(GuideWords.Of("What do you want to do?"), TitleStyle);
            foreach (var group in HubTabGroups.All)
                if (group.Id != "home" && group.Id != "developer") Group(group, book, width);
            Jobs(book, width);
            UiSection.Gap();
            EditorGUILayout.EndScrollView();
        }

        // ── What the window works on ──

        void ShownModel()
        {
            var entries = Context?.MeshEntries;
            if (entries == null || entries.Count == 0)
            {
                NoModel(Selection.activeGameObject);
                return;
            }
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                UiStatus.Line(UiState.Ok, GuideWords.Of("Shown now: {0}", ModelName()));
                UiStatus.Line(UiState.NotRun, Context.LodGroup != null && Context.LodCount > 0
                    ? GuideWords.Of("LOD levels: {0}", Context.LodCount) : GuideWords.Of("No LOD levels"));
                string fbx = Context.SourceFbxPath;
                UiStatus.Line(UiState.NotRun, string.IsNullOrEmpty(fbx)
                    ? GuideWords.Of("No FBX file: results stay in the scene") : GuideWords.Of("FBX: {0}", fbx));
            }
        }

        // Nothing is shown: one mesh or a LODGroup shows itself when it is selected, several meshes without one wait for a word.
        void NoModel(GameObject selected)
        {
            int meshes = StandaloneRendererCount.Of(selected, Repaint);
            if (meshes < 1)
            {
                UiEmptyState.Draw(GuideWords.Of("No model is shown"),
                    GuideWords.Of("Select an object with a mesh or a LODGroup in the Hierarchy. The tabs of Model and Surface work on it."));
                return;
            }
            if (!UiEmptyState.Draw(GuideWords.Of("'{0}' has no LODGroup", selected.name),
                    GuideWords.Of("Its meshes can be shown together as they are, as one level."),
                    GuideWords.Of("Show Its Meshes ({0})", meshes), blockedBy: Context?.ModelKeptBy)) return;
            Later(() => ShowMeshesOf(selected));
        }

        // Work may have begun since the press: the button is off then, and says why.
        void ShowMeshesOf(GameObject selected)
        {
            if (selected != null && Context.ModelKeptBy == null) Context.RefreshStandaloneHierarchy(selected);
            Repaint();
        }

        string ModelName()
        {
            if (Context.StandaloneRoot != null) return Context.StandaloneRoot.name;
            if (Context.LodGroup != null) return Context.LodGroup.name;
            var renderer = Context.MeshEntries[0].renderer;
            return renderer != null ? renderer.name : "?";
        }

        // ── A new user ──

        void FirstTime()
        {
            UiSection.Draw(GuideWords.Of("New here?"), () =>
            {
                UiStatus.Note(GuideWords.Of("Five minutes: how to show a model, find a tab, check a result and save it."));
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Button(GuideWords.Of("Take the tour of the window"), null, UiRole.Primary, null, GUILayout.ExpandWidth(false)))
                        Later(() => Hub().OpenLesson(GuideLibrary.FirstLesson));
                    if (UiActions.Button(GuideWords.Of("Read the guide"), GuideWords.Of("The guide opens beside the tabs and follows the one you are in."),
                            UiRole.Neutral, null, GUILayout.ExpandWidth(false)))
                        Later(() => Hub().OpenGuide());
                    GUILayout.FlexibleSpace();
                    int language = UiActions.Segments((int)GuideLibrary.Language, LanguageLabels);
                    if (language != (int)GuideLibrary.Language) Later(() => Hub().ChooseGuideLanguage((GuideLanguage)language));
                }
            }, foldKey: "Start.New");
        }

        static readonly GUIContent[] LanguageLabels =
        {
            new GUIContent("English", "The language of the guide, the lessons and this tab. The tabs themselves are in English."),
            new GUIContent("Русский", "Язык руководства, уроков и этой вкладки. Сами вкладки остаются на английском."),
        };

        static UvToolHub Hub() => UvToolHub.OpenWithTool(null);

        // ── The cards ──

        void Group(HubTabGroup group, GuideBook book, float width)
        {
            UiSection.Gap();
            GUILayout.Label(new GUIContent(group.Title, group.Tooltip), EditorStyles.boldLabel);
            Cards(group.Tabs.Length, width, i => TabCard(group.Tabs[i], book));
        }

        void Jobs(GuideBook book, float width)
        {
            var jobs = book?.Pages.FindAll(page => page.IsJob);
            if (jobs == null || jobs.Count == 0) return;
            UiSection.Gap();
            GUILayout.Label(GuideWords.Of("Whole jobs"), EditorStyles.boldLabel);
            Cards(jobs.Count, width, i => JobCard(jobs[i]));
        }

        /// <summary>How many cards stand side by side in this width.</summary>
        internal static int CardColumns(float width) => Mathf.Clamp(Mathf.FloorToInt(width / UiTheme.CardMinWidth), 1, 4);

        // A card before it is drawn: its colour, its words and what stands under them.
        struct CardFace
        {
            internal Color Accent;
            internal string Title, Text;
            internal Action Buttons;

            internal float WordsHeight(float width)
            {
                float room = Mathf.Max(1f, width - EditorStyles.helpBox.padding.horizontal - CardTextStyle.margin.horizontal);
                return CardTitleStyle.CalcHeight(new GUIContent(Title), room) + CardTextStyle.CalcHeight(new GUIContent(Text), room);
            }
        }

        // The cards of a row are as tall as its tallest, their buttons on one line.
        static void Cards(int count, float width, Func<int, CardFace> face)
        {
            int columns = CardColumns(width);
            float each = Mathf.Floor(width / columns);
            for (int first = 0; first < count; first += columns)
            {
                var row = Enumerable.Range(first, Mathf.Min(columns, count - first)).Select(face).ToList();
                float tallest = row.Max(card => card.WordsHeight(each));
                using (new EditorGUILayout.HorizontalScope())
                {
                    foreach (var card in row) Card(card, each, tallest);
                    GUILayout.FlexibleSpace();
                }
            }
        }

        CardFace TabCard(HubTabInfo tab, GuideBook book)
        {
            string id = tab.ToolId;
            unavailable.TryGetValue(id, out string blockedBy);
            var lesson = book?.LessonOfTab(id);
            return new CardFace
            {
                Accent = UiTheme.TabAccent(id),
                Title = book?.JobOfTab(id) ?? tab.Job,
                Text = book?.OfTab(id)?.Summary ?? tab.About,
                Buttons = () =>
                {
                    if (UiActions.Button(GuideWords.Of("Open"), tab.About, UiRole.Neutral, blockedBy))
                        Later(() => UvToolHub.OpenWithTool(id));
                    if (lesson != null && UiActions.Button(GuideWords.Of("Lesson"), lesson.Title, UiRole.Neutral, blockedBy))
                        Later(() => UvToolHub.OpenWithTool(id).OpenLesson(lesson.Id));
                },
            };
        }

        CardFace JobCard(GuidePage job) => new CardFace
        {
            Accent = UiTheme.TabAccent(ToolId),
            Title = job.Title,
            Text = job.Summary,
            Buttons = () =>
            {
                if (UiActions.Button(GuideWords.Of("Read"), job.Title)) Later(() => Hub().OpenGuide(job.Id));
            },
        };

        static void Card(CardFace card, float width, float words)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(width), GUILayout.ExpandHeight(true)))
            {
                Rect bar = GUILayoutUtility.GetRect(0f, UiTheme.CardBarHeight, GUILayout.ExpandWidth(true));
                if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(bar, card.Accent);
                GUILayout.Label(card.Title, CardTitleStyle);
                // No minimum height: Unity then shrinks wrapped text to it, its last line cut, with room left under it.
                GUILayout.Label(card.Text, CardTextStyle);
                GUILayout.Space(Mathf.Max(0f, words - card.WordsHeight(width)));
                using (new EditorGUILayout.HorizontalScope()) card.Buttons();
            }
        }
    }
}
