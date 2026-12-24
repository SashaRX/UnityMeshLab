// ClipPaths.cs — the animation clips that name a model's nodes by their paths. A clip finds what it animates by the
// names from the Animator down and holds no reference to the model, so the rebind of a rename, a move or a removal
// (FileIdRebind) neither sees nor follows it. The clips the model's users play are looked through for the paths a change
// took away, so that its result can name them; they are not rewritten, since a clip does not say which model it is for.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace SashaRX.UnityMeshLab
{
    internal static class ClipPaths
    {
        const string ClipExtension = ".anim", Key = "path: ";
        // What the engine made of the curves: a path there is a number, the hash of the name.
        const string Bindings = "m_ClipBindingConstant:";
        static readonly string[] Playing = { ClipExtension, ".controller", ".overrideController" };
        // How many clips the warning names.
        const int Named = 3;

        /// <summary>
        /// The clips under Assets/ that the files using the model name, directly or through a controller, as the project's
        /// reference index last read them. Any thread; touches no Unity object.
        /// </summary>
        internal static List<string> Of(string modelGuid)
            => string.IsNullOrEmpty(modelGuid) ? new List<string>()
                : FileIdRebind.ReferenceIndex.With(index => index.Named(index.Users(modelGuid), Playing))
                    .Where(f => f.EndsWith(ClipExtension, StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.Ordinal).ToList();

        /// <summary>The paths a clip's curves name, of its text in <paramref name="lines"/>; the animated object's own (no path) is left out.</summary>
        internal static HashSet<string> In(IEnumerable<string> lines)
        {
            var paths = new HashSet<string>(StringComparer.Ordinal);
            // The value of the last key while it may go on, null outside one.
            StringBuilder value = null;
            int indent = 0, bindings = -1;
            foreach (string line in lines)
            {
                int at = line.Length - line.TrimStart(' ').Length;
                // Unity breaks a long value between two words; what carries it on stands deeper than its key.
                if (value != null && at > indent)
                {
                    value.Append(' ').Append(line.Trim());
                    continue;
                }
                Add(paths, value?.ToString());
                value = null;
                if (bindings >= 0 && at > bindings) continue;
                bindings = string.CompareOrdinal(line, at, Bindings, 0, Bindings.Length) == 0 ? at : -1;
                if (string.CompareOrdinal(line, at, Key, 0, Key.Length) != 0) continue;
                value = new StringBuilder(line.Substring(at + Key.Length).Trim());
                indent = at;
            }
            Add(paths, value?.ToString());
            return paths;
        }

        static void Add(HashSet<string> paths, string value)
        {
            if (!string.IsNullOrEmpty(value)) paths.Add(Unquoted(value));
        }

        static readonly Regex Escape = new Regex(@"\\(?:u([0-9A-Fa-f]{4})|x([0-9A-Fa-f]{2})|(.))", RegexOptions.Compiled, TimeSpan.FromSeconds(5));

        // A value as Unity writes it: bare, in single quotes, or in double ones with every letter beyond ASCII as its code.
        static string Unquoted(string value)
        {
            char quote = value[0];
            if (value.Length < 2 || value[value.Length - 1] != quote) return value;
            string inside = value.Substring(1, value.Length - 2);
            if (quote == '\'') return inside.Replace("''", "'");
            if (quote != '"') return value;
            return Escape.Replace(inside, m =>
            {
                string code = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                return code.Length == 0 ? m.Groups[3].Value
                    : ((char)int.Parse(code, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString();
            });
        }

        /// <summary>The nodes a change took away from their paths, looked up by the path a clip names.</summary>
        internal sealed class Moved
        {
            readonly HashSet<string> moved = new HashSet<string>(StringComparer.Ordinal), stays = new HashSet<string>(StringComparer.Ordinal);
            // A moved node by each end of its path: the names from an Animator below the model's root.
            readonly Dictionary<string, string> byEnd = new Dictionary<string, string>(StringComparer.Ordinal);

            /// <summary><paramref name="before"/>: every node's path as <see cref="CollisionHierarchyAnalyzer.RelativePath"/>
            /// writes it; <paramref name="after"/>: the paths of those still in the model, old to new.</summary>
            internal Moved(IEnumerable<string> before, IReadOnlyDictionary<string, string> after)
            {
                foreach (string path in before)
                {
                    if (path == ".") continue;
                    string plain = Plain(path);
                    if (after.TryGetValue(path, out string now) && Plain(now) == plain)
                    {
                        stays.Add(plain);
                        continue;
                    }
                    if (!moved.Add(plain)) continue;
                    foreach (string end in Ends(plain))
                        if (!byEnd.ContainsKey(end)) byEnd.Add(end, plain);
                }
            }

            internal bool Any => moved.Count > 0;

            /// <summary>
            /// The path from the model's root of the moved node <paramref name="path"/> names, for an Animator on that root,
            /// below it or above it; null when it names none, or, from the root or above, a node that stays.
            /// </summary>
            internal string At(string path)
            {
                if (moved.Contains(path)) return path;
                if (stays.Contains(path)) return null;
                if (byEnd.TryGetValue(path, out string node)) return node;
                string inModel = Ends(path).FirstOrDefault(end => moved.Contains(end) || stays.Contains(end));
                return inModel != null && moved.Contains(inModel) ? inModel : null;
            }

            // The path without its first name, then without the next, down to the last name.
            static IEnumerable<string> Ends(string path)
            {
                for (int slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1)) yield return path.Substring(slash + 1);
            }

            // The names alone: a clip knows no sibling's number.
            static string Plain(string path) => string.Join("/", path.Split('/').Select(CollisionHierarchyAnalyzer.NodeName));
        }

        /// <summary>
        /// The clips among <paramref name="files"/> that name one of <paramref name="moved"/>'s nodes, in the words of a
        /// change's warning; null when none does. Any thread; touches no Unity object.
        /// </summary>
        internal static string Warning(IReadOnlyList<string> files, Moved moved, CancellationToken token)
        {
            if (!moved.Any) return null;
            var found = new List<string>();
            foreach (string file in files)
            {
                token.ThrowIfCancellationRequested();
                var nodes = Paths(file).Select(moved.At).Where(n => n != null).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList();
                if (nodes.Count > 0) found.Add($"'{file}' ({string.Join(", ", nodes.Take(Named).Select(n => $"'{n}'"))}{(nodes.Count > Named ? ", …" : "")})");
            }
            if (found.Count == 0) return null;
            return $"{MeshValidation.Plural(found.Count, "animation clip names", "animation clips name")} a node by a path it has no more: " +
                $"{string.Join(", ", found.Take(Named))}{(found.Count > Named ? $" and {found.Count - Named} more" : "")}. A clip does not say which model " +
                "it is for, so none is changed: if it plays on this model, give its curves the new path in the Animation window";
        }

        static IEnumerable<string> Paths(string file)
        {
            try { return In(File.ReadLines(file)); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // The change goes on without it: the clip is only named in a warning.
                UvtLog.Verbose($"[FBX Rename] '{file}' could not be read for the paths it animates: {ex.Message}");
                return Array.Empty<string>();
            }
        }
    }
}
