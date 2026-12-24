// MeshLabCommand.cs — one thing Mesh Lab does for a caller that is no person at the window: an AI agent (Codex, Claude
// Code) through the Unity CLI or an MCP server, a script, a batch run. A command says of itself what the caller has to
// know before it runs it: what it does, what it takes (a JSON Schema), what comes back, what it changes in the project and
// how that is taken back. MeshLabAgent is the way in, CommandCatalogue the list, CommandRuns what runs them.
//
// A command is a thin way to code that has no tab in it (the Prepare chain, a model's facts); it never names a tab and
// never calculates anything itself. What takes time goes on as a UiJob, exactly as a button would start it.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    /// <summary>What a command leaves changed: what a caller needs to know before it may run it unasked.</summary>
    internal enum CommandEffect
    {
        /// <summary>Nothing of the project: at most its own answer is kept under Library/.</summary>
        ReadOnly,
        /// <summary>What the editor shows (a tab, the selection); no file.</summary>
        Window,
        /// <summary>Files of the project.</summary>
        WritesFiles,
    }

    internal enum CommandValue { Text, Texts, Flag, Whole }

    /// <summary>One argument of a command.</summary>
    internal sealed class CommandParameter
    {
        internal readonly string Name;
        internal readonly CommandValue Value;
        /// <summary>What it is and what it does to the run, in a sentence or two.</summary>
        internal readonly string About;
        internal bool Required { get; private set; }
        /// <summary>What holds when it is not given; null where that is nothing.</summary>
        internal object Default { get; private set; }
        /// <summary>The words it takes, when it takes no others.</summary>
        internal IReadOnlyList<string> Choices { get; private set; }
        internal long Least { get; private set; } = long.MinValue;
        internal long Most { get; private set; } = long.MaxValue;

        CommandParameter(string name, CommandValue value, string about) { Name = name; Value = value; About = about; }

        internal static CommandParameter Text(string name, string about) => new CommandParameter(name, CommandValue.Text, about);
        internal static CommandParameter Texts(string name, string about) => new CommandParameter(name, CommandValue.Texts, about);
        internal static CommandParameter Flag(string name, string about, bool otherwise) => new CommandParameter(name, CommandValue.Flag, about) { Default = otherwise };
        internal static CommandParameter Whole(string name, string about, long least, long most) => new CommandParameter(name, CommandValue.Whole, about) { Least = least, Most = most };

        internal CommandParameter Needed() { Required = true; return this; }
        internal CommandParameter Otherwise(object value) { Default = value; return this; }
        internal CommandParameter OneOf(IEnumerable<string> choices) { Choices = choices.ToList(); return this; }

        /// <summary>The parameter as a JSON Schema has it.</summary>
        internal Dictionary<string, object> Schema()
        {
            var schema = new Dictionary<string, object> { ["type"] = TypeOf(Value) };
            if (Value == CommandValue.Texts)
            {
                var items = new Dictionary<string, object> { ["type"] = "string" };
                if (Choices != null) items["enum"] = Choices;
                schema["items"] = items;
            }
            else if (Choices != null) schema["enum"] = Choices;
            if (Least != long.MinValue) schema["minimum"] = Least;
            if (Most != long.MaxValue) schema["maximum"] = Most;
            schema["description"] = About;
            if (Default != null) schema["default"] = Default;
            return schema;
        }

        static string TypeOf(CommandValue value)
        {
            switch (value)
            {
                case CommandValue.Texts: return "array";
                case CommandValue.Flag: return "boolean";
                case CommandValue.Whole: return "integer";
                default: return "string";
            }
        }
    }

    internal sealed class MeshLabCommand
    {
        /// <summary>Its name: the subject, a dot, the verb ("prepare.preview"). A caller keeps it: it is never renamed.</summary>
        internal readonly string Id;
        /// <summary>What it does and when to use it.</summary>
        internal readonly string About;
        internal readonly CommandEffect Effect;
        internal readonly IReadOnlyList<CommandParameter> Parameters;
        internal readonly Action<CommandRun> Run;

        /// <summary>What comes back as its result.</summary>
        internal string Gives = "";
        /// <summary>What it changes and how that is taken back; empty for one that only reads.</summary>
        internal string Changes = "";
        /// <summary>The guide's page about it (guide.read), by its id.</summary>
        internal string Guide;
        /// <summary>Arguments of a typical call, as JSON.</summary>
        internal string Example;
        /// <summary>Whether it goes on after its call has returned, as a job with progress and a cancel.</summary>
        internal bool TakesTime;
        /// <summary>Whether it waits until the editor plays no scene and compiles nothing.</summary>
        internal bool NeedsIdleEditor;

        internal MeshLabCommand(string id, string about, CommandEffect effect, Action<CommandRun> run, params CommandParameter[] parameters)
        {
            Id = id;
            About = about;
            Effect = effect;
            Run = run;
            Parameters = parameters;
        }

        /// <summary>Its arguments as a JSON Schema has them: what an MCP server gives for a tool.</summary>
        internal Dictionary<string, object> Schema() => new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = Parameters.ToDictionary(p => p.Name, p => (object)p.Schema()),
            ["required"] = Parameters.Where(p => p.Required).Select(p => p.Name).ToList(),
            ["additionalProperties"] = false,
        };

        /// <summary>The effect as the answers word it.</summary>
        internal static string Word(CommandEffect effect)
        {
            switch (effect)
            {
                case CommandEffect.WritesFiles: return "writes_files";
                case CommandEffect.Window: return "changes_what_the_editor_shows";
                default: return "read_only";
            }
        }
    }
}
