// JsonText.cs — JSON read into and written from plain values: what the commands (Editor/Commands) take from an agent
// and give back. JsonUtility reads and writes only a class it is given, and a command's arguments and results have a
// shape of their own each.
//
//   an object    Dictionary<string, object>, its keys in the order they were read or added
//   an array     List<object>
//   a string, a number (long where it is whole and fits, else double), true, false, null
//
// Written also: any dictionary with string keys, any list, an enum by its name. A number that is not finite is written as
// null: JSON has none. Read strictly, as the standard has it, with the line and the column of what is wrong in the
// message, since whoever wrote the text has to mend it.
//
// Pure: safe on a worker.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SashaRX.UnityMeshLab
{
    internal static class JsonText
    {
        /// <summary>How deep arrays and objects may stand in one another: past it the text is refused, not the stack overrun.</summary>
        internal const int MaxDepth = 64;

        // ── Read ──

        /// <summary>The value <paramref name="text"/> holds; a <see cref="FormatException"/> says where it is no JSON.</summary>
        internal static object Parse(string text)
        {
            var reader = new Reader(text ?? "");
            object value = reader.Value(0);
            reader.End();
            return value;
        }

        /// <summary><see cref="Parse"/> of a text that must hold an object.</summary>
        internal static Dictionary<string, object> ParseObject(string text)
            => Parse(text) as Dictionary<string, object> ?? throw new FormatException("the text is JSON, but no object: it must begin with {");

        sealed class Reader
        {
            readonly string text;
            int at;

            internal Reader(string text) { this.text = text; }

            internal object Value(int depth)
            {
                Space();
                if (at >= text.Length) throw Wrong("a value is missing");
                if (depth > MaxDepth) throw Wrong($"more than {MaxDepth} arrays and objects stand in one another");
                char c = text[at];
                if (c == '{') return ReadObject(depth);
                if (c == '[') return ReadArray(depth);
                if (c == '"') return ReadString();
                if (c == '-' || c >= '0' && c <= '9') return ReadNumber();
                if (Word("true")) return true;
                if (Word("false")) return false;
                if (Word("null")) return null;
                throw Wrong(c == '\'' ? "a string stands in double quotes" : $"'{c}' begins no value");
            }

            internal void End()
            {
                Space();
                if (at < text.Length) throw Wrong("there is text after the value");
            }

            Dictionary<string, object> ReadObject(int depth)
            {
                var result = new Dictionary<string, object>(StringComparer.Ordinal);
                at++;
                Space();
                if (Take('}')) return result;
                while (true)
                {
                    Space();
                    if (at >= text.Length || text[at] != '"') throw Wrong("a name in double quotes is missing");
                    string name = ReadString();
                    Space();
                    if (!Take(':')) throw Wrong($"a ':' is missing after \"{name}\"");
                    object value = Value(depth + 1);
                    if (result.ContainsKey(name)) throw Wrong($"\"{name}\" stands twice in one object");
                    result.Add(name, value);
                    Space();
                    if (Take(',')) continue;
                    if (Take('}')) return result;
                    throw Wrong("a ',' or a '}' is missing");
                }
            }

            List<object> ReadArray(int depth)
            {
                var result = new List<object>();
                at++;
                Space();
                if (Take(']')) return result;
                while (true)
                {
                    result.Add(Value(depth + 1));
                    Space();
                    if (Take(',')) continue;
                    if (Take(']')) return result;
                    throw Wrong("a ',' or a ']' is missing");
                }
            }

            string ReadString()
            {
                var result = new StringBuilder();
                at++;
                while (true)
                {
                    if (at >= text.Length) throw Wrong("a string has no closing quote");
                    char c = text[at++];
                    if (c == '"') return result.ToString();
                    if (c < ' ') { at--; throw Wrong("a line break or a control character stands in a string: write it as an escape (\\n)"); }
                    result.Append(c == '\\' ? Escaped() : c);
                }
            }

            char Escaped()
            {
                if (at >= text.Length) throw Wrong("a string has no closing quote");
                char c = text[at++];
                switch (c)
                {
                    case '"': case '\\': case '/': return c;
                    case 'b': return '\b';
                    case 'f': return '\f';
                    case 'n': return '\n';
                    case 'r': return '\r';
                    case 't': return '\t';
                    case 'u':
                        if (at + 4 <= text.Length && ushort.TryParse(text.Substring(at, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort code))
                        {
                            at += 4;
                            return (char)code;
                        }
                        break;
                }
                at--;
                throw Wrong($"'\\{c}' is no escape of a string (a backslash is written \\\\)");
            }

            object ReadNumber()
            {
                int from = at;
                if (text[at] == '-') at++;
                int whole = at;
                Digits();
                if (at - whole > 1 && text[whole] == '0') { at = from; throw Wrong("a number begins with 0"); }
                bool fraction = false;
                if (at < text.Length && text[at] == '.') { fraction = true; at++; Digits(); }
                if (at < text.Length && (text[at] == 'e' || text[at] == 'E'))
                {
                    fraction = true;
                    at++;
                    if (at < text.Length && (text[at] == '+' || text[at] == '-')) at++;
                    Digits();
                }
                string number = text.Substring(from, at - from);
                if (!fraction && long.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l)) return l;
                double d = double.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture);
                if (double.IsInfinity(d)) { at = from; throw Wrong("a number is too large"); }
                return d;
            }

            void Digits()
            {
                int from = at;
                while (at < text.Length && text[at] >= '0' && text[at] <= '9') at++;
                if (at == from) throw Wrong("a digit is missing");
            }

            bool Word(string word)
            {
                if (string.CompareOrdinal(text, at, word, 0, word.Length) != 0) return false;
                at += word.Length;
                return true;
            }

            bool Take(char c)
            {
                if (at >= text.Length || text[at] != c) return false;
                at++;
                return true;
            }

            void Space()
            {
                while (at < text.Length && (text[at] == ' ' || text[at] == '\t' || text[at] == '\n' || text[at] == '\r' || at == 0 && text[at] == '\uFEFF')) at++;
            }

            FormatException Wrong(string what)
            {
                int line = 1, column = 1;
                for (int i = 0; i < at && i < text.Length; i++)
                    if (text[i] == '\n') { line++; column = 1; }
                    else column++;
                return new FormatException(FormattableString.Invariant($"line {line}, column {column}: {what}"));
            }
        }

        // ── Write ──

        /// <summary>
        /// <paramref name="value"/> as JSON: on lines of its own and indented (<paramref name="indented"/>), or on one line.
        /// </summary>
        internal static string Write(object value, bool indented = true)
        {
            var text = new StringBuilder();
            Write(text, value, indented ? 0 : -1, 0);
            return text.ToString();
        }

        // indent: the depth the value stands at; -1 for one line.
        static void Write(StringBuilder text, object value, int indent, int depth)
        {
            if (depth > MaxDepth) throw new ArgumentException($"more than {MaxDepth} arrays and objects stand in one another");
            switch (value)
            {
                case null: text.Append("null"); break;
                case string s: Quote(text, s); break;
                case char c: Quote(text, c.ToString()); break;
                case bool b: text.Append(b ? "true" : "false"); break;
                case Enum e: Quote(text, e.ToString()); break;
                case float f: Number(text, f, !float.IsNaN(f) && !float.IsInfinity(f), "R"); break;
                case double d: Number(text, d, !double.IsNaN(d) && !double.IsInfinity(d), "R"); break;
                case IDictionary map: Object(text, map, indent, depth); break;
                case IEnumerable list: Array(text, list, indent, depth); break;
                case IFormattable number when IsWhole(value): text.Append(number.ToString(null, CultureInfo.InvariantCulture)); break;
                default: throw new ArgumentException($"a {value.GetType().Name} has no JSON of its own: write its values into a dictionary");
            }
        }

        static bool IsWhole(object value)
            => value is int || value is long || value is uint || value is ulong || value is short || value is ushort || value is byte || value is sbyte || value is decimal;

        static void Number(StringBuilder text, IFormattable number, bool finite, string format)
            => text.Append(finite ? number.ToString(format, CultureInfo.InvariantCulture) : "null");

        static void Object(StringBuilder text, IDictionary map, int indent, int depth)
        {
            if (map.Count == 0) { text.Append("{}"); return; }
            text.Append('{');
            bool first = true;
            foreach (DictionaryEntry entry in map)
            {
                Next(text, ref first, indent);
                Quote(text, entry.Key as string ?? throw new ArgumentException("an object's names are strings"));
                text.Append(indent < 0 ? ":" : ": ");
                Write(text, entry.Value, indent < 0 ? -1 : indent + 1, depth + 1);
            }
            Close(text, '}', indent);
        }

        static void Array(StringBuilder text, IEnumerable list, int indent, int depth)
        {
            text.Append('[');
            bool first = true;
            foreach (object item in list)
            {
                Next(text, ref first, indent);
                Write(text, item, indent < 0 ? -1 : indent + 1, depth + 1);
            }
            if (first) text.Append(']');
            else Close(text, ']', indent);
        }

        static void Next(StringBuilder text, ref bool first, int indent)
        {
            if (!first) text.Append(',');
            first = false;
            if (indent >= 0) text.Append('\n').Append(' ', 2 * (indent + 1));
        }

        static void Close(StringBuilder text, char bracket, int indent)
        {
            if (indent >= 0) text.Append('\n').Append(' ', 2 * indent);
            text.Append(bracket);
        }

        static void Quote(StringBuilder text, string s)
        {
            text.Append('"');
            foreach (char c in s)
                switch (c)
                {
                    case '"': text.Append("\\\""); break;
                    case '\\': text.Append("\\\\"); break;
                    case '\n': text.Append("\\n"); break;
                    case '\r': text.Append("\\r"); break;
                    case '\t': text.Append("\\t"); break;
                    default:
                        // A lone half of a surrogate pair is no text a file can hold: it goes as an escape, like a control character.
                        if (c < ' ' || c == '\u2028' || c == '\u2029' || char.IsSurrogate(c)) text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else text.Append(c);
                        break;
                }
            text.Append('"');
        }
    }
}
