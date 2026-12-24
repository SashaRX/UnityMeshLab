// FlatArguments.cs — a command's arguments from a caller whose values are single words, numbers and switches, as those of a
// command line are (the Unity CLI): put together as the JSON object CommandRuns takes. A value that says nothing (an empty
// text, a 0 where the number is the recipe's) is an argument left out; a list with nothing in it (; or []) is an empty list.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal sealed class FlatArguments
    {
        readonly Dictionary<string, object> given = new Dictionary<string, object>(StringComparer.Ordinal);

        internal string Json => JsonText.Write(given, false);

        internal FlatArguments Text(string name, string value) => Set(name, string.IsNullOrWhiteSpace(value) ? null : value.Trim());

        /// <summary>A list in one value: parted by semicolons, which no path of a project needs, or a JSON array.</summary>
        internal FlatArguments Texts(string name, string value) => Set(name, Listed(value));

        internal FlatArguments Flag(string name, bool value) => Set(name, value);

        internal FlatArguments Whole(string name, int value) => Set(name, value == 0 ? null : (object)(long)value);

        FlatArguments Set(string name, object value)
        {
            if (value != null) given[name] = value;
            return this;
        }

        static List<object> Listed(string value)
        {
            value = (value ?? "").Trim();
            if (value.StartsWith("[", StringComparison.Ordinal))
                try { return JsonText.Parse(value) as List<object>; }
                catch (FormatException) { /* A name in brackets, not a JSON array: taken as it stands. */ }
            return value.Length == 0 ? null : value.Split(';').Select(text => text.Trim()).Where(text => text.Length > 0).ToList<object>();
        }
    }
}
