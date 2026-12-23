// GuideText.cs — the guide's pages, read from their Markdown.
//
// The guide is written once, as the Markdown files under Documentation~/Guide that a
// reader sees on GitHub, and the window shows the same files. What is read is the part of
// Markdown those files use: headings, paragraphs, lists, notes (>), tables, **bold**,
// *italic*, `code` and [links](page.md). An image or a diagram is left to GitHub.
//
// A comment (<!-- name key=value key="two words" -->) carries what the window needs to
// know and a reader does not: the tab a page is about, what a lesson's step points at.
//
// Pure data in and out: runs on a worker.
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace SashaRX.UnityMeshLab
{
    internal enum GuideBlockKind
    {
        Heading,
        Paragraph,
        Bullet,
        Number,
        Note,
        Code,
        /// <summary>A row of a table: what is named in its first cell, the rest after it.</summary>
        Row,
        /// <summary>A comment with values for the window (<see cref="GuideMark"/>); never drawn.</summary>
        Mark,
    }

    /// <summary>A link of a page: the words, and where they lead (a page of the guide, an address).</summary>
    internal readonly struct GuideLink
    {
        internal readonly string Text, Target;
        internal GuideLink(string text, string target) { Text = text; Target = target; }
    }

    /// <summary>What a comment tells the window: its name and its values.</summary>
    internal sealed class GuideMark
    {
        internal readonly string Name;
        readonly Dictionary<string, string> values;

        internal GuideMark(string name, Dictionary<string, string> values)
        {
            Name = name;
            this.values = values;
        }

        internal string this[string key] => values.TryGetValue(key, out string value) ? value : null;

        internal int Int(string key, int otherwise) => int.TryParse(this[key], out int value) ? value : otherwise;
    }

    /// <summary>A piece of a page as it is drawn: one label, wrapped to the pane.</summary>
    internal sealed class GuideBlock
    {
        internal GuideBlockKind Kind;
        /// <summary>A heading's level (1 is the page's title), a list item's depth (0 outermost).</summary>
        internal int Level;
        /// <summary>The words in Unity's rich text.</summary>
        internal string Text = "";
        /// <summary>A numbered item's number, a table row's description.</summary>
        internal string Detail;
        internal GuideMark Mark;
        internal List<GuideLink> Links;
    }

    internal static class GuideText
    {
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
        static readonly Regex Comment = new Regex(@"^\s*<!--\s*([a-z-]+)(.*?)-->\s*$", RegexOptions.None, Timeout);
        static readonly Regex Value = new Regex("([a-z-]+)=(?:\"([^\"]*)\"|(\\S+))", RegexOptions.None, Timeout);
        static readonly Regex Numbered = new Regex(@"^(\s*)(\d+)\.\s+(.*)$", RegexOptions.None, Timeout);
        static readonly Regex Bulleted = new Regex(@"^(\s*)[-*]\s+(.*)$", RegexOptions.None, Timeout);
        static readonly Regex Link = new Regex(@"\[([^\]]+)\]\(([^)\s]+)\)", RegexOptions.None, Timeout);
        static readonly Regex Bold = new Regex(@"\*\*(.+?)\*\*", RegexOptions.None, Timeout);
        static readonly Regex Italic = new Regex(@"(?<![\*\w])\*(?!\s)([^*]+?)\*(?![\*\w])", RegexOptions.None, Timeout);
        static readonly Regex Code = new Regex("`([^`]+)`", RegexOptions.None, Timeout);

        /// <summary>A page's blocks in order.</summary>
        internal static List<GuideBlock> Parse(string markdown)
        {
            var reader = new Reader();
            foreach (string line in (markdown ?? "").Replace("\r\n", "\n").Split('\n')) reader.Read(line);
            return reader.Finish();
        }

        // Line by line: a paragraph (and an item, and a note) goes on until a line of another kind.
        sealed class Reader
        {
            readonly List<GuideBlock> blocks = new List<GuideBlock>();
            readonly StringBuilder text = new StringBuilder();
            GuideBlock open;
            bool fenced, drawn, tableHead = true;

            internal void Read(string line)
            {
                string trimmed = line.Trim();
                if (Fence(trimmed) || CodeLine(line)) return;
                if (trimmed.Length == 0) { Close(); tableHead = true; return; }
                if (MarkLine(line) || Heading(trimmed) || Row(trimmed)) return;
                if (trimmed.StartsWith("![", StringComparison.Ordinal)) { Close(); return; }
                if (trimmed[0] == '>') { Note(trimmed); return; }
                if (Item(line)) return;
                if (open == null) Open(new GuideBlock { Kind = GuideBlockKind.Paragraph });
                Add(trimmed);
            }

            internal List<GuideBlock> Finish()
            {
                Close();
                return blocks;
            }

            bool Fence(string trimmed)
            {
                if (!trimmed.StartsWith("```", StringComparison.Ordinal)) return false;
                Close();
                fenced = !fenced;
                // A diagram's source says nothing to a reader: GitHub draws it, the window leaves it out.
                drawn = fenced && trimmed != "```mermaid";
                return true;
            }

            bool CodeLine(string line)
            {
                if (!fenced) return false;
                if (drawn) blocks.Add(new GuideBlock { Kind = GuideBlockKind.Code, Text = line });
                return true;
            }

            bool MarkLine(string line)
            {
                var match = Comment.Match(line);
                if (!match.Success) return line.TrimStart().StartsWith("<!--", StringComparison.Ordinal);
                Close();
                var values = new Dictionary<string, string>();
                foreach (Match value in Value.Matches(match.Groups[2].Value))
                    values[value.Groups[1].Value] = value.Groups[2].Success ? value.Groups[2].Value : value.Groups[3].Value;
                blocks.Add(new GuideBlock { Kind = GuideBlockKind.Mark, Mark = new GuideMark(match.Groups[1].Value, values) });
                return true;
            }

            bool Heading(string trimmed)
            {
                int level = 0;
                while (level < trimmed.Length && trimmed[level] == '#') level++;
                if (level == 0 || level >= trimmed.Length || trimmed[level] != ' ') return false;
                Close();
                Open(new GuideBlock { Kind = GuideBlockKind.Heading, Level = level });
                Add(trimmed.Substring(level + 1));
                Close();
                return true;
            }

            // The first row of a table names its columns: left out, the pane has no columns to name.
            bool Row(string trimmed)
            {
                if (trimmed[0] != '|') return false;
                Close();
                var cells = Cells(trimmed);
                if (tableHead || cells.TrueForAll(cell => cell.Trim('-', ':', ' ').Length == 0)) { tableHead = false; return true; }
                var block = new GuideBlock { Kind = GuideBlockKind.Row };
                block.Text = Inline(cells[0], block);
                cells.RemoveAt(0);
                block.Detail = Inline(string.Join("\n", cells.FindAll(cell => cell.Length > 0)), block);
                blocks.Add(block);
                return true;
            }

            void Note(string trimmed)
            {
                string words = trimmed.Substring(1).Trim();
                // GitHub's coloured notes ("> [!NOTE]") name their kind on a line of its own.
                if (words.StartsWith("[!", StringComparison.Ordinal)) return;
                if (open == null || open.Kind != GuideBlockKind.Note) { Close(); Open(new GuideBlock { Kind = GuideBlockKind.Note }); }
                Add(words);
            }

            bool Item(string line)
            {
                var number = Numbered.Match(line);
                var bullet = number.Success ? number : Bulleted.Match(line);
                if (!bullet.Success) return false;
                Close();
                Open(new GuideBlock
                {
                    Kind = number.Success ? GuideBlockKind.Number : GuideBlockKind.Bullet,
                    Level = bullet.Groups[1].Length / 2,
                    Detail = number.Success ? number.Groups[2].Value : null,
                });
                Add(bullet.Groups[number.Success ? 3 : 2].Value);
                return true;
            }

            void Open(GuideBlock block)
            {
                open = block;
                text.Clear();
            }

            void Add(string words)
            {
                if (text.Length > 0) text.Append(' ');
                text.Append(words);
            }

            void Close()
            {
                if (open == null) return;
                open.Text = Inline(text.ToString(), open);
                blocks.Add(open);
                open = null;
            }

            static List<string> Cells(string row)
            {
                var cells = new List<string>();
                foreach (string cell in row.Trim('|').Split('|')) cells.Add(cell.Trim());
                return cells;
            }

            // Words with their marks as Unity's rich text; the links also go to the block's list.
            static string Inline(string words, GuideBlock block)
            {
                words = Link.Replace(words, link =>
                {
                    block.Links ??= new List<GuideLink>();
                    block.Links.Add(new GuideLink(Plain(link.Groups[1].Value), link.Groups[2].Value));
                    return LinkOpen + link.Groups[1].Value + LinkClose;
                });
                // What stands in code is kept from the other marks: its stars and underscores are the user's to type.
                words = Code.Replace(words, code => "<b>" + code.Groups[1].Value.Replace("*", Star) + "</b>");
                words = Bold.Replace(words, "<b>$1</b>");
                words = Italic.Replace(words, "<i>$1</i>");
                return words.Replace(Star, "*");
            }
        }

        const string Star = "\u0001";
        const string LinkOpen = "<color=" + UiTheme.GuideLinkHtml + ">", LinkClose = "</color>";

        static readonly Regex Tag = new Regex("</?[a-zA-Z][^>]*>", RegexOptions.None, Timeout);

        /// <summary>Words without their marks, Markdown's or Unity's.</summary>
        internal static string Plain(string words) => Tag.Replace(words ?? "", "").Replace("**", "").Replace("`", "");

        static readonly Regex Named = new Regex("<b>(.+?)</b>", RegexOptions.None, Timeout);

        /// <summary>The controls a table row tells about: every name in bold of its first cell.</summary>
        internal static List<string> Controls(GuideBlock row)
        {
            var names = new List<string>();
            foreach (Match name in Named.Matches(row.Text)) names.Add(Plain(name.Groups[1].Value));
            return names;
        }
    }
}
