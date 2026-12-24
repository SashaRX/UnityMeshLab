// CommandArguments.cs — what a caller gave a command, held against what the command takes before anything runs: an
// argument it does not know, one of another type, a word that is none of its choices and a missing one are each said
// with what would be right, all at once, so that the next call is right.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal sealed class CommandArguments
    {
        readonly Dictionary<string, object> values = new Dictionary<string, object>(StringComparer.Ordinal);

        CommandArguments() { }

        /// <summary>What was given, as it was given: what a run's record keeps.</summary>
        internal Dictionary<string, object> Given { get; private set; }

        /// <summary>
        /// The arguments of <paramref name="command"/> in <paramref name="given"/>, those not given at their defaults. What is
        /// wrong with them goes into <paramref name="problems"/>, a sentence each.
        /// </summary>
        internal static CommandArguments Take(MeshLabCommand command, IReadOnlyDictionary<string, object> given, List<string> problems)
        {
            var arguments = new CommandArguments { Given = new Dictionary<string, object>(StringComparer.Ordinal) };
            foreach (var pair in given)
            {
                arguments.Given[pair.Key] = pair.Value;
                if (command.Parameters.All(p => p.Name != pair.Key)) problems.Add(Unknown(command, pair.Key));
            }
            foreach (var parameter in command.Parameters)
            {
                // A null is an argument left out.
                if (!given.TryGetValue(parameter.Name, out object value) || value == null)
                {
                    if (parameter.Required) problems.Add($"{parameter.Name} is missing: {parameter.About}");
                    else arguments.values[parameter.Name] = parameter.Default;
                    continue;
                }
                string problem = Read(parameter, value, out object read);
                if (problem != null) problems.Add($"{parameter.Name} {problem}");
                arguments.values[parameter.Name] = read;
            }
            return arguments;
        }

        internal string Text(string name) => values.TryGetValue(name, out object value) ? value as string : null;
        internal bool Flag(string name) => values.TryGetValue(name, out object value) && value is true;
        /// <summary>The whole number given; null where none was.</summary>
        internal int? Whole(string name) => values.TryGetValue(name, out object value) && value is long whole ? (int)whole : (int?)null;
        /// <summary>The texts given; none where the argument was left out.</summary>
        internal IReadOnlyList<string> Texts(string name)
            => values.TryGetValue(name, out object value) && value is List<string> texts ? texts : (IReadOnlyList<string>)Array.Empty<string>();
        /// <summary>
        /// The same of a list that means <paramref name="more"/> when it is left out: an empty one (a caller's own filter left
        /// nothing) is refused, never taken for that.
        /// </summary>
        internal IReadOnlyList<string> SomeTexts(string name, string more)
        {
            var texts = Texts(name);
            if (texts.Count == 0 && Has(name)) throw new CommandRefusedException($"{name} is an empty list: name at least one, or leave {name} out, which means {more}.");
            return texts;
        }
        /// <summary>Whether the argument was given, also with nothing in it.</summary>
        internal bool Has(string name) => Given.TryGetValue(name, out object value) && value != null;

        // 3.0 is a whole number, and so is one that lost its last digits on the way.
        const double WholeWithin = 1e-9;

        static string Read(CommandParameter parameter, object value, out object read)
        {
            read = null;
            switch (parameter.Value)
            {
                case CommandValue.Flag:
                    if (!(value is bool)) return $"is {Kind(value)}: it takes true or false";
                    read = value;
                    return null;
                case CommandValue.Whole:
                    if (value is double d && Math.Abs(d) < int.MaxValue && Math.Abs(d - Math.Round(d)) < WholeWithin) value = (long)Math.Round(d);
                    if (!(value is long whole)) return $"is {Kind(value)}: it takes a whole number";
                    long least = Math.Max(parameter.Least, int.MinValue), most = Math.Min(parameter.Most, int.MaxValue);
                    if (whole < least || whole > most) return FormattableString.Invariant($"is {whole}: it takes {least} to {most}");
                    read = whole;
                    return null;
                case CommandValue.Texts:
                    // One text is a list of one: the commonest slip, and no doubt what is meant.
                    var list = value is string one ? new List<object> { one } : value as List<object>;
                    if (list == null || list.Any(item => !(item is string))) return $"is {(list == null ? Kind(value) : "a list with something else in it")}: it takes a list of strings";
                    var texts = new List<string>();
                    foreach (string text in list.Cast<string>())
                    {
                        string chosen = Chosen(parameter, text, out string problem);
                        if (problem != null) return problem;
                        texts.Add(chosen);
                    }
                    read = texts;
                    return null;
                default:
                    if (!(value is string given)) return $"is {Kind(value)}: it takes a string";
                    read = Chosen(parameter, given, out string wrong);
                    return wrong;
            }
        }

        // A word as the choices write it, whatever its case; the text itself where any will do.
        static string Chosen(CommandParameter parameter, string text, out string problem)
        {
            problem = null;
            if (parameter.Choices == null) return text;
            string choice = parameter.Choices.FirstOrDefault(c => string.Equals(c, text.Trim(), StringComparison.OrdinalIgnoreCase));
            if (choice == null) problem = $"has '{text}': it takes {string.Join(", ", parameter.Choices)}";
            return choice;
        }

        static string Unknown(MeshLabCommand command, string name)
        {
            if (command.Parameters.Count == 0) return $"{name} is none of its arguments: {command.Id} takes none";
            string near = Nearest(name, command.Parameters.Select(p => p.Name));
            return near != null
                ? $"{name} is none of its arguments: did you mean {near}?"
                : $"{name} is none of its arguments: it takes {string.Join(", ", command.Parameters.Select(p => p.Name))}";
        }

        /// <summary>The one of <paramref name="names"/> a slip of the pen away from <paramref name="name"/>; null when none is near.</summary>
        internal static string Nearest(string name, IEnumerable<string> names)
        {
            string best = null;
            int least = Math.Max(1, name.Length / 3) + 1;
            foreach (string candidate in names)
            {
                int steps = Steps(name.ToLowerInvariant(), candidate.ToLowerInvariant());
                if (steps < least) { least = steps; best = candidate; }
            }
            return best;
        }

        // How many letters are added, dropped or changed between two words.
        static int Steps(string a, string b)
        {
            var row = Enumerable.Range(0, b.Length + 1).ToArray();
            for (int i = 1; i <= a.Length; i++)
            {
                int corner = row[0];
                row[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int above = row[j];
                    row[j] = Math.Min(Math.Min(above, row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1));
                    corner = above;
                }
            }
            return row[b.Length];
        }

        static string Kind(object value)
        {
            switch (value)
            {
                case string _: return "a string";
                case bool _: return "true or false";
                case long _: case double _: return "a number";
                case List<object> _: return "a list";
                case Dictionary<string, object> _: return "an object";
                default: return "nothing";
            }
        }
    }
}
