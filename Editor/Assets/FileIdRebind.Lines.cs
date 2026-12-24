// FileIdRebind.Lines.cs — the lines of a text asset as the drop and the rebind read them. A level's scene is millions of
// lines of which a change touches a handful: a string made of each line and a dozen patterns tried on it held the editor
// 23 s on one scene of 77 MB. The text is walked through once, noting where each line starts and which of the few characters
// that matter it holds; a line is looked at where it stands, and becomes a string only when a pattern has something to find.

using System;
using System.Collections.Generic;
using System.Text;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FileIdRebind
    {
        const string FileIdStart = "{fileID: ", GuidStart = ", guid: ", HeaderStart = "--- !u!";

        /// <summary>A line where it stands in its text: looked at without a string made of it. Ends before its '\n'; a '\r' before that is its last character.</summary>
        readonly struct Line
        {
            readonly string text;
            readonly int start;

            internal Line(string text, int start, int length)
            {
                this.text = text;
                this.start = start;
                Length = length;
            }

            internal int Length { get; }

            internal char this[int i] => text[start + i];

            /// <summary>As it is, without the '\r' it may end with.</summary>
            internal Line Trimmed
            {
                get
                {
                    int length = Length;
                    while (length > 0 && text[start + length - 1] == '\r') length--;
                    return new Line(text, start, length);
                }
            }

            internal int Indent
            {
                get
                {
                    int at = 0;
                    while (at < Length && text[start + at] == ' ') at++;
                    return at;
                }
            }

            /// <summary>Where the line's first character that is no white space stands; its length when it has none.</summary>
            internal int First
            {
                get
                {
                    int at = 0;
                    while (at < Length && char.IsWhiteSpace(text[start + at])) at++;
                    return at;
                }
            }

            internal bool IsBlank => First == Length;

            internal bool HasDigit(int at) => at < Length && text[start + at] >= '0' && text[start + at] <= '9';

            internal bool Has(int at, string what)
                => at + what.Length <= Length && string.CompareOrdinal(text, start + at, what, 0, what.Length) == 0;

            /// <summary>Where <paramref name="c"/> stands next from <paramref name="at"/> on; negative when it does not.</summary>
            internal int Next(char c, int at) => at < Length ? text.IndexOf(c, start + at, Length - at) - start : -1;

            /// <summary>
            /// The number at a place of the line, a dash before it; <paramref name="end"/> stands after it. False where there
            /// is none, or one no object has (past 64 bits).
            /// </summary>
            internal bool Number(int at, out long number, out int end)
            {
                bool negative = at < Length && this[at] == '-';
                int digits = end = negative ? at + 1 : at;
                ulong value = 0;
                bool fits = true;
                ulong most = negative ? 1UL << 63 : long.MaxValue;
                for (; HasDigit(end); end++)
                {
                    ulong digit = (ulong)(this[end] - '0');
                    if (!fits || value > (most - digit) / 10) fits = false;
                    else value = value * 10 + digit;
                }
                number = negative ? unchecked(-(long)value) : (long)value;
                if (fits && end > digits) return true;
                number = 0;
                return false;
            }

            public override string ToString() => text.Substring(start, Length);
        }

        /// <summary>A text by its lines (split at '\n', a '\r' before it part of the line): none is copied until it is asked for as a string or set.</summary>
        sealed class YamlLines
        {
            [Flags] enum Holds : byte { None = 0, Quote = 1, Block = 2, Brace = 4 }

            readonly string text;
            // Where each line starts; one more entry, past the end, so that a line ends one before the next one's start.
            readonly int[] starts;
            readonly Holds[] holds;
            readonly Dictionary<int, string> set = new Dictionary<int, string>();

            /// <summary>How many times a line was set.</summary>
            internal int Sets { get; private set; }

            internal YamlLines(string text)
            {
                this.text = text;
                // Unity's lines are some 40 characters long: grown from there.
                var at = new int[text.Length / 32 + 16];
                var held = new Holds[at.Length];
                int count = 0;
                var now = Holds.None;
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    // Letters and what stands past them are most of a text.
                    if (c > '>' && c < '{') continue;
                    switch (c)
                    {
                        case '\n':
                            held[count++] = now;
                            now = Holds.None;
                            if (count == at.Length - 1)
                            {
                                Array.Resize(ref at, at.Length * 2);
                                Array.Resize(ref held, at.Length);
                            }
                            at[count] = i + 1;
                            break;
                        case '\'':
                        case '"': now |= Holds.Quote; break;
                        case '|':
                        case '>': now |= Holds.Block; break;
                        case '{': now |= Holds.Brace; break;
                    }
                }
                held[count++] = now;
                at[count] = text.Length + 1;
                Count = count;
                starts = at;
                holds = held;
            }

            internal int Count { get; }

            /// <summary>The line as it stands, or as it was set.</summary>
            internal Line At(int i)
                => set.Count > 0 && set.TryGetValue(i, out string line) ? new Line(line, 0, line.Length) : new Line(text, starts[i], starts[i + 1] - 1 - starts[i]);

            /// <summary>As <see cref="At"/>, without the '\r' it may end with.</summary>
            internal Line Trimmed(int i) => At(i).Trimmed;

            internal string this[int i]
            {
                get => At(i).ToString();
                set
                {
                    set[i] = value;
                    Sets++;
                }
            }

            // What the line held when the text was read: nothing a change of ours adds.
            internal bool HoldsQuote(int i) => (holds[i] & Holds.Quote) != 0;
            internal bool HoldsBlock(int i) => (holds[i] & Holds.Block) != 0;
            internal bool HoldsBrace(int i) => (holds[i] & Holds.Brace) != 0;

            /// <summary>The lines together again without those <paramref name="cut"/> (null for none): the text itself when nothing changed.</summary>
            internal string Text(bool[] cut = null)
            {
                if (set.Count == 0 && (cut == null || Array.IndexOf(cut, true) < 0)) return text;
                var kept = new StringBuilder(text.Length + 256);
                bool first = true;
                int i = 0;
                while (i < Count)
                {
                    if (cut != null && cut[i]) { i++; continue; }
                    if (!first) kept.Append('\n');
                    first = false;
                    if (set.TryGetValue(i, out string line))
                    {
                        kept.Append(line);
                        i++;
                        continue;
                    }
                    // The lines after it that stand as they were, in one piece.
                    int from = i++;
                    while (i < Count && !(cut != null && cut[i]) && (set.Count == 0 || !set.ContainsKey(i))) i++;
                    kept.Append(text, starts[from], starts[i] - 1 - starts[from]);
                }
                return kept.ToString();
            }
        }

        // A document's first line: "--- !u!<class> &<ID>", what follows ("stripped") left unread.
        static bool HeaderAt(Line line, out int type, out long id)
        {
            type = 0;
            id = 0;
            if (line.Length == 0 || line[0] != '-' || !line.Has(0, HeaderStart)) return false;
            if (!line.HasDigit(HeaderStart.Length)) return false;
            bool known = line.Number(HeaderStart.Length, out long number, out int end);
            if (!line.Has(end, " &")) return false;
            int from = end + 2;
            if (!line.HasDigit(from) && !(line.Has(from, "-") && line.HasDigit(from + 1))) return false;
            type = known && number <= int.MaxValue ? (int)number : 0;
            line.Number(from, out id, out _);
            return true;
        }

        /// <summary>
        /// Whether line i may name one of the objects looked for: one of this file by <paramref name="local"/>
        /// ("{fileID: 5}"), or one of the asset <paramref name="source"/> by <paramref name="ofSource"/> ("{fileID: 5, guid:
        /// …", also with the GUID on the next line). Only then a pattern is worth a try on it; a mention inside a string
        /// counts too, for the pattern to judge.
        /// </summary>
        static bool MayName(YamlLines lines, int i, string source, Func<long, bool> local, Func<long, bool> ofSource)
        {
            var line = lines.At(i);
            for (int at = line.Next('{', 0); at >= 0; at = line.Next('{', at + 1))
            {
                if (!line.Has(at, FileIdStart) || !line.Number(at + FileIdStart.Length, out long id, out int end)) continue;
                if (line.Has(end, "}") ? local(id) : NamesAsset(lines, i, end, source) && ofSource(id)) return true;
            }
            return false;
        }

        // Whether the reference of line i whose ID ends there goes on with the asset's GUID, on the line or on the next.
        static bool NamesAsset(YamlLines lines, int i, int end, string source)
        {
            var line = lines.At(i);
            if (line.Has(end, GuidStart)) return line.Has(end + GuidStart.Length, source);
            if (!line.Has(end, ",") || !GoesOn(line) || i + 1 >= lines.Count) return false;
            var next = lines.At(i + 1);
            int guid = next.First;
            return next.Has(guid, "guid: ") && next.Has(guid + "guid: ".Length, source);
        }

        // Whether the line ends in the comma of a mapping that Unity broke there.
        static bool GoesOn(Line line)
        {
            int end = line.Length;
            while (end > 0 && char.IsWhiteSpace(line[end - 1])) end--;
            return end > 0 && line[end - 1] == ',';
        }
    }
}
