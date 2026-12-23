// GuideLibrary.cs — the guide's pages in the two languages it is written in, read from
// the package (Documentation~/Guide/en and /ru) once, on a worker.
//
//   page     <!-- page tab=cleanup order=20 -->     what a tab does; job=yes: how a whole job is done
//   lesson   <!-- lesson tab=cleanup order=20 -->   the same, step by step in the window (GuideLesson)
//
// A page's id is its file's name, a lesson's the same after "lessons/": cleanup.md and
// lessons/cleanup.md are a tab's page and its lesson. The same file in both languages'
// folders is the same page. The tab's page answers what a control does: every row of its tables names one in bold.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal enum GuideLanguage { English, Russian }

    internal sealed class GuidePage
    {
        internal string Id;
        internal string Title = "";
        /// <summary>The page's first paragraph: what it is about, on its card and in the contents.</summary>
        internal string Summary = "";
        internal string Tab;
        internal int Order;
        internal bool IsLesson;
        /// <summary>The page takes a whole job from its start to its end, over several tabs.</summary>
        internal bool IsJob;
        /// <summary>The minutes a lesson takes, as its author says; 0 when it does not say.</summary>
        internal int Minutes;
        internal List<GuideBlock> Blocks = new List<GuideBlock>();
        internal readonly List<GuideStep> Steps = new List<GuideStep>();
        /// <summary>What the page says of a control, by its label's <see cref="UiLandmarks.Key"/>.</summary>
        internal readonly Dictionary<string, string> Controls = new Dictionary<string, string>();

        List<GuideBlock> underLesson;

        /// <summary>
        /// The page as it stands under the button of its own lesson: without the paragraph before the first heading that
        /// sends a reader on GitHub to that lesson, which the button does here.
        /// </summary>
        internal IReadOnlyList<GuideBlock> UnderItsLesson(string lesson)
        {
            if (underLesson != null) return underLesson;
            int heading = Blocks.FindIndex(block => block.Kind == GuideBlockKind.Heading);
            int sent = Blocks.FindIndex(block => block.Kind == GuideBlockKind.Paragraph && block.Links != null && block.Links.Count == 1
                && GuideLibrary.IdOf(block.Links[0].Target) == GuideLibrary.IdOf(lesson));
            underLesson = new List<GuideBlock>(Blocks);
            if (sent >= 0 && (heading < 0 || sent < heading)) underLesson.RemoveAt(sent);
            return underLesson;
        }

        internal static GuidePage Parse(string id, string markdown)
        {
            var page = new GuidePage { Id = id };
            var blocks = GuideText.Parse(markdown);
            GuideStep step = null;
            foreach (var block in blocks)
            {
                if (block.Kind == GuideBlockKind.Mark) { page.Take(block.Mark, ref step); continue; }
                if (block.Kind == GuideBlockKind.Heading && block.Level == 1 && page.Title.Length == 0)
                {
                    page.Title = GuideText.Plain(block.Text);
                    continue;
                }
                if (page.IsLesson && block.Kind == GuideBlockKind.Heading && block.Level == 2)
                {
                    step = GuideStep.From(null, page.Tab);
                    step.Title = GuideText.Plain(block.Text);
                    page.Steps.Add(step);
                    continue;
                }
                if (page.Summary.Length == 0 && step == null && block.Kind == GuideBlockKind.Paragraph) page.Summary = GuideText.Plain(block.Text);
                if (step != null) step.Blocks.Add(block);
                else page.Blocks.Add(block);
                if (block.Kind == GuideBlockKind.Row) page.Tell(block);
            }
            return page;
        }

        void Take(GuideMark mark, ref GuideStep step)
        {
            switch (mark.Name)
            {
                case "page":
                case "lesson":
                    IsLesson = mark.Name == "lesson";
                    Tab = mark["tab"];
                    Order = mark.Int("order", 1000);
                    IsJob = mark["job"] == "yes";
                    Minutes = mark.Int("minutes", 0);
                    break;
                case "step" when step != null:
                    var marked = GuideStep.From(mark, Tab);
                    marked.Title = step.Title;
                    marked.Blocks.AddRange(step.Blocks);
                    Steps[Steps.Count - 1] = step = marked;
                    break;
            }
        }

        void Tell(GuideBlock row)
        {
            foreach (string name in GuideText.Controls(row))
            {
                string key = UiLandmarks.Key(name);
                if (key.Length > 0 && !Controls.ContainsKey(key)) Controls.Add(key, row.Detail);
            }
        }
    }

    /// <summary>The guide in one language.</summary>
    internal sealed class GuideBook
    {
        readonly Dictionary<string, GuidePage> byId = new Dictionary<string, GuidePage>(StringComparer.OrdinalIgnoreCase);
        /// <summary>The pages and the lessons, each in the guide's order.</summary>
        internal readonly List<GuidePage> Pages = new List<GuidePage>(), Lessons = new List<GuidePage>();

        internal GuideBook(IEnumerable<GuidePage> pages)
        {
            foreach (var page in pages)
            {
                byId[page.Id] = page;
                (page.IsLesson ? Lessons : Pages).Add(page);
            }
            Pages.Sort(ByOrder);
            Lessons.Sort(ByOrder);
        }

        static int ByOrder(GuidePage a, GuidePage b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.CompareOrdinal(a.Id, b.Id);

        internal bool Empty => byId.Count == 0;

        /// <summary>A page by its id or by a link to its file ("collision.md", "../lessons/first-steps.md#save").</summary>
        internal GuidePage Find(string idOrLink)
        {
            if (string.IsNullOrEmpty(idOrLink)) return null;
            int anchor = idOrLink.IndexOf('#');
            string link = anchor >= 0 ? idOrLink.Substring(0, anchor) : idOrLink;
            string name = GuideLibrary.IdOf(link);
            if (byId.TryGetValue(name, out var page)) return page;
            return byId.TryGetValue(GuideLibrary.LessonFolder + "/" + name, out page) ? page : null;
        }

        /// <summary>The page about a tab; null when the guide has none.</summary>
        internal GuidePage OfTab(string toolId) => Pages.Find(page => page.Tab == toolId);

        /// <summary>
        /// A tab's job in the reader's words: the title of its page past the tab's name ("Cleanup: check a model and fix
        /// it"). Null when the guide has no page for it.
        /// </summary>
        internal string JobOfTab(string toolId)
        {
            string title = OfTab(toolId)?.Title;
            if (string.IsNullOrEmpty(title)) return null;
            int colon = title.IndexOf(':');
            string job = colon < 0 ? title : title.Substring(colon + 1).Trim();
            return job.Length == 0 ? title : char.ToUpper(job[0]) + job.Substring(1);
        }

        internal GuidePage LessonOfTab(string toolId) => Lessons.Find(lesson => lesson.Tab == toolId);
    }

    internal static class GuideLibrary
    {
        internal const string Folder = "Documentation~/Guide";
        internal const string LessonFolder = "lessons";
        internal const string FirstLesson = LessonFolder + "/first-steps";
        const string LanguagePref = "MeshLab.Guide.Language";

        static readonly Dictionary<GuideLanguage, GuideBook> books = new Dictionary<GuideLanguage, GuideBook>();
        static readonly Dictionary<GuideLanguage, Task<GuideBook>> reading = new Dictionary<GuideLanguage, Task<GuideBook>>();
        static GuideLanguage? language;

        internal static string FolderOf(GuideLanguage of) => of == GuideLanguage.Russian ? "ru" : "en";

        /// <summary>
        /// The language the guide is read in, the user's to choose; until then the system's (Russian where it is Russian).
        /// </summary>
        internal static GuideLanguage Language
        {
            get
            {
                language ??= (GuideLanguage)EditorPrefs.GetInt(LanguagePref, (int)Default);
                return language.Value;
            }
            set
            {
                if (value == Language) return;
                language = value;
                EditorPrefs.SetInt(LanguagePref, (int)value);
            }
        }

        static GuideLanguage Default =>
            UnityEngine.Application.systemLanguage == UnityEngine.SystemLanguage.Russian ? GuideLanguage.Russian : GuideLanguage.English;

        /// <summary>
        /// The guide in the chosen language; null while it is being read, an empty book when the package came without it.
        /// </summary>
        internal static GuideBook Book => Get(Language);

        static GuideBook Get(GuideLanguage of)
        {
            if (books.TryGetValue(of, out var book)) return book;
            if (!reading.TryGetValue(of, out var task))
            {
                string root = Root;
                reading[of] = Task.Run(() => Read(root, of));
                return null;
            }
            // Taken between two events only: a layout pass and the event after it draw the same.
            if (!task.IsCompleted || UnityEngine.Event.current != null && UnityEngine.Event.current.type != UnityEngine.EventType.Layout) return null;
            reading.Remove(of);
            if (task.IsFaulted) UvtLog.Warn("[Guide] Could not be read: " + task.Exception?.GetBaseException().Message);
            return books[of] = task.IsFaulted ? new GuideBook(Array.Empty<GuidePage>()) : task.Result;
        }

        /// <summary>Drops what was read: the next look reads the files again (they were edited while the window is open).</summary>
        internal static void Forget()
        {
            books.Clear();
            reading.Clear();
        }

        /// <summary>The guide's folder on disk; null when the package was copied into the project's Assets.</summary>
        internal static string Root
        {
            get
            {
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(GuideLibrary).Assembly);
                return package == null || string.IsNullOrEmpty(package.resolvedPath) ? null : Path.Combine(package.resolvedPath, Folder);
            }
        }

        /// <summary>Every page of a language under <paramref name="root"/>. Runs on a worker.</summary>
        internal static GuideBook Read(string root, GuideLanguage of)
        {
            var pages = new List<GuidePage>();
            string folder = root == null ? null : Path.Combine(root, FolderOf(of));
            if (folder != null && Directory.Exists(folder))
                foreach (string file in Directory.GetFiles(folder, "*.md", SearchOption.AllDirectories))
                {
                    // The folder's own list of its pages, for GitHub: the window has its contents.
                    if (!string.Equals(Path.GetFileName(file), "README.md", StringComparison.OrdinalIgnoreCase))
                        pages.Add(GuidePage.Parse(IdOf(file), File.ReadAllText(file)));
                }
            return new GuideBook(pages);
        }

        /// <summary>A page's id by its file or a link to it: its name, after "lessons/" when it stands in that folder.</summary>
        internal static string IdOf(string path)
        {
            string[] parts = path.Replace('\\', '/').Split('/');
            string name = parts[parts.Length - 1];
            if (name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 3);
            bool lesson = parts.Length > 1 && string.Equals(parts[parts.Length - 2], LessonFolder, StringComparison.OrdinalIgnoreCase);
            return lesson ? LessonFolder + "/" + name : name;
        }
    }
}
