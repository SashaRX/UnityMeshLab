#if MESHLAB_UNITY_CLI
// UnityCliCommands.cs — Mesh Lab's commands in the list of the Unity CLI: "unity command meshlab prepare_preview --models
// Assets/Props", and a tool of the same name for an agent that takes the CLI's commands as tools (unity mcp). Compiled
// only in a project with Unity's package com.unity.pipeline; without it the commands are reached through MeshLabAgent.
//
// Each method is one command of the catalogue under its own name with _ for the dot, its arguments under theirs, and does
// nothing itself: it hands them to CommandRuns and gives the answer back. What a command does is said here in a sentence;
// "describe" gives the whole. UnityCliCommandsTests holds this file to the catalogue: a command, an argument or a default
// that is missing here or stands here differently fails there.
//
// What the CLI has and MeshLabAgent does not: a call waits for its run to end. It gives up a little before its own time is
// over, with the run's id and exit code TimedOut, and the run goes on in the editor (wait, status, cancel). Ctrl+C stops
// the run at its next safe point. The CLI gives the editor one call at a time: status and cancel are for a run whose own
// call has come back.
//
// Public, as the CLI's own examples are: it finds commands by their attributes. No script of a project sees the assembly.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Unity.Pipeline.Commands;
using CliEffect = Unity.Pipeline.Commands.CommandEffect;

namespace SashaRX.UnityMeshLab
{
    /// <summary>The commands of <see cref="MeshLabAgent"/> as commands of the Unity CLI.</summary>
    public static class UnityCliCommands
    {
        const string Group = "meshlab";
        // Parts of an answer.
        const string CommandKey = "command", SummaryKey = "summary";
        const string Models = "Models and prefabs (Assets/Props/SM_Chair.fbx), folders, objects of the open scenes (scene:Props/SM_Chair); several parted by ;";
        const string Selection = "Also what is selected in the editor.";
        const string Timeout = "Seconds to wait for the end. The run goes on in the editor after it: wait, status and cancel take its id.";
        const string Run = "The run, as an answer gives it. Left out: the one in flight, else the last.";
        const string RunToStop = "The run, as an answer gives it. Left out: the one in flight.";
        const string Confirm = "The person has seen which files change and agreed. Without it nothing is done.";
        const string OneAtATime = " The CLI makes one call at a time: it is answered once no other call waits.";
        const string OfStatus = "How a run stands or what came of it, without waiting for it." + OneAtATime;
        const string OfWait = "Waits for a run to end and gives what came of it. Ctrl+C ends the waiting, not the run.";
        const string OfCancel = "Asks the run in flight to stop at its next safe point; what is done by then stays done. A run whose own call still waits is stopped with Ctrl+C there." + OneAtATime;

        // What an answer tells the caller to do next, as a command line.
        static readonly CommandWay way = new CommandWay
        {
            Name = NameOf,
            Call = Called,
            Status = run => $"{Line("wait")} --run {run}",
            Cancel = run => $"{Line("cancel")} --run {run}",
            HowToRun = new[]
            {
                $"{Line("<command>")} --name value …; a list is one value parted by ;. {Line("describe")} --command <command> tells all about one.",
                $"A call waits for its run to end, up to --timeout seconds. After that the run goes on: {Line("wait")} --run <run> waits again, {Line("status")} asks how it stands, {Line("cancel")} stops it.",
                "The CLI makes one call at a time: while one waits, no other is answered. Ctrl+C in the call that started a run stops the run.",
            },
        };

        static readonly string readOnly = MeshLabCommand.Word(CommandEffect.ReadOnly);

        // The commands that stand for MeshLabAgent's Status and Cancel: the catalogue does not have them.
        static readonly Dictionary<string, (string about, string effect, Dictionary<string, object> takes)> aboutARun = new Dictionary<string, (string, string, Dictionary<string, object>)>(StringComparer.Ordinal)
        {
            ["status"] = (OfStatus, readOnly, new Dictionary<string, object> { ["run"] = Run }),
            ["wait"] = (OfWait, readOnly, new Dictionary<string, object> { ["run"] = Run, ["timeout"] = Timeout }),
            ["cancel"] = (OfCancel, "stops_a_run", new Dictionary<string, object> { ["run"] = RunToStop }),
        };

        static string Line(string name) => $"unity command {Group} {name}";
        static string NameOf(string id) => id == CommandCatalogue.HelpId ? "describe" : id.Replace('.', '_');

        // A call written as JSON (an example of the catalogue) as a command line.
        static string Called(string id, string arguments)
        {
            var line = new StringBuilder(Line(NameOf(id)));
            foreach (var argument in JsonText.ParseObject(arguments))
            {
                string value = argument.Value is List<object> several ? string.Join(";", several) : Convert.ToString(argument.Value, CultureInfo.InvariantCulture);
                line.Append($" --{argument.Key} ").Append(value.All(c => char.IsLetterOrDigit(c) || "_-./:".IndexOf(c) >= 0) ? value : $"\"{value}\"");
            }
            return id == PrepareCommands.ApplyId ? line.Append(" --confirm").ToString() : line.ToString();
        }

        // What the catalogue says of its commands, with their names as they are here. Only for its own words: a name in a
        // project may hold a command's (Assets/prepare.preview.fbx). An error names commands through the CommandWay.
        static object Renamed(object told)
        {
            switch (told)
            {
                case string text: return CommandCatalogue.All.Where(c => c.Id != CommandCatalogue.HelpId).Aggregate(text, (t, c) => t.Replace(c.Id, NameOf(c.Id)));
                case Dictionary<string, object> one: return one.ToDictionary(p => p.Key, p => Renamed(p.Value));
                case IEnumerable several: return several.Cast<object>().Select(Renamed).ToList();
                default: return told;
            }
        }

        // As long as a preview or an Apply of a folder may take; a single model is done in seconds.
        const double Patience = 600;

        // ── Looking ──

        [CliGroupCommand(Group, "What Mesh Lab does, its commands, and the jobs that only a person does in its window. With --command all about one: what it takes, gives and changes. Read it first.",
            Name = "describe", Effect = CliEffect.ReadOnly)]
        public static ExitCode Describe(CommandContext cmd,
            [CliArg("command", "The command to tell all about, as prepare_preview.")] string command = "")
        {
            string name = (command ?? "").Trim().ToLowerInvariant();
            if (aboutARun.TryGetValue(name, out var one))
            {
                return Told(cmd, new Dictionary<string, object>
                {
                    ["ok"] = true, ["state"] = CommandRun.Word(CommandState.Done), [CommandKey] = name,
                    ["result"] = new Dictionary<string, object> { ["does"] = one.about, ["effect"] = one.effect, ["arguments"] = one.takes },
                });
            }
            // "prepare_preview" here is "prepare.preview" to the catalogue; what is neither stays as it was typed.
            string id = CommandCatalogue.All.FirstOrDefault(c => NameOf(c.Id) == name)?.Id ?? name;
            var answer = CommandRuns.Answer(CommandRuns.Start(CommandCatalogue.HelpId, new FlatArguments().Text("command", id).Json, way));
            if (answer.TryGetValue("result", out object result))
            {
                answer[SummaryKey] = Renamed(answer[SummaryKey]);
                var described = AsHere(id, (Dictionary<string, object>)Renamed(result));
                answer["result"] = described;
                if (described.TryGetValue("commands", out object listed) && listed is List<object> commands)
                {
                    commands.AddRange(aboutARun.Select(c => (object)new Dictionary<string, object>
                    {
                        [CommandKey] = c.Key, ["does"] = c.Value.about, ["effect"] = c.Value.effect,
                        ["arguments"] = string.Join(", ", c.Value.takes.Keys.Select(a => a + "?")),
                    }));
                    answer[SummaryKey] = $"Mesh Lab {EditorCommands.Version}: {commands.Count} commands.";
                }
            }
            return Told(cmd, answer);
        }

        // The arguments that only the CLI has.
        static Dictionary<string, object> AsHere(string id, Dictionary<string, object> described)
        {
            var command = id.Length == 0 ? null : CommandCatalogue.Find(id);
            if (command == null) return described;
            var also = new Dictionary<string, object>();
            if (command.Effect == CommandEffect.WritesFiles) also["confirm"] = Confirm;
            if (command.TakesTime) also["timeout"] = Timeout;
            if (also.Count > 0) described["also_takes"] = also;
            if (command.Parameters.Count > 0) described["on_the_command_line"] = "Each argument is --name value; a list is one value parted by ;.";
            return described;
        }

        [CliGroupCommand(Group, "Whether Mesh Lab is free to start, what runs, the open scenes and unsaved changes, what is selected. Ask it before you start.",
            Name = "editor_status", Effect = CliEffect.ReadOnly)]
        public static Task<ExitCode> EditorStatus(CommandContext cmd) => Carry(cmd, "editor.status", new FlatArguments());

        [CliGroupCommand(Group, "A page of Mesh Lab's guide as Markdown, or the list of pages: what a tab does, when to use it, what to do when something goes wrong.",
            Name = "guide_read", Effect = CliEffect.ReadOnly)]
        public static Task<ExitCode> GuideRead(CommandContext cmd,
            [CliArg("page", "The page, as the list names it. Left out: the list.")] string page = "",
            [CliArg("language", "en or ru.")] string language = "en")
            => Carry(cmd, "guide.read", new FlatArguments().Text("page", page).Text("language", language));

        [CliGroupCommand(Group, "Opens a tab of the Mesh Lab window for the person, with a model or an object selected: for what no command does.",
            Name = "window_open", Effect = CliEffect.Idempotent)]
        public static Task<ExitCode> WindowOpen(CommandContext cmd,
            [CliArg("tab", "The tab, as describe names it.", Required = true)] string tab,
            [CliArg("select", "A model or prefab (Assets/…) or an object of an open scene (scene:Root/Child) to select.")] string select = "")
            => Carry(cmd, "window.open", new FlatArguments().Text("tab", tab).Text("select", select));

        [CliGroupCommand(Group, "Lists the models of a folder, each with the Prepare recipe that takes it.",
            Name = "models_find", Effect = CliEffect.ReadOnly)]
        public static Task<ExitCode> ModelsFind(CommandContext cmd,
            [CliArg("folder", "The folder to look in, with all under it.")] string folder = "Assets",
            [CliArg("name", "Only models of this name: * stands for any characters, ; parts several, as SM_*;PR_*.")] string name = "",
            [CliArg("limit", "The most to list; all are counted.")] int limit = 200,
            [CliArg("timeout", Timeout)] double timeout = Patience)
            => Carry(cmd, "models.find", new FlatArguments().Text("folder", folder).Text("name", name).Whole("limit", limit), timeout);

        [CliGroupCommand(Group, "What a model is made of: meshes, triangles, UVs, LODs, colliders, materials, size, import settings, its recipe.",
            Name = "model_inspect", Effect = CliEffect.ReadOnly)]
        public static Task<ExitCode> ModelInspect(CommandContext cmd,
            [CliArg("model", "A model or a prefab (Assets/…), or an object of an open scene (scene:Root/Child).", Required = true)] string model,
            [CliArg("timeout", Timeout)] double timeout = Patience)
            => Carry(cmd, "model.inspect", new FlatArguments().Text("model", model), timeout);

        [CliGroupCommand(Group, "Checks models: broken faces, flipped normals, UVs, vertex limit, scale, LOD chain, names. Says why each finding matters. Changes nothing.",
            Name = "model_validate", Effect = CliEffect.ReadOnly)]
        public static Task<ExitCode> ModelValidate(CommandContext cmd,
            [CliArg("models", Models)] string models = "",
            [CliArg("selection", Selection)] bool selection = false,
            [CliArg("timeout", Timeout)] double timeout = Patience)
            => Carry(cmd, "model.validate", new FlatArguments().Texts("models", models).Flag("selection", selection), timeout);

        // ── Preparing ──

        [CliGroupCommand(Group, "The project's Prepare recipes: which models each takes, its steps and requirements.",
            Name = "prepare_recipes", Effect = CliEffect.ReadOnly)]
        public static Task<ExitCode> PrepareRecipes(CommandContext cmd) => Carry(cmd, "prepare.recipes", new FlatArguments());

        [CliGroupCommand(Group, "What Prepare would do to models and which files it would write; changes nothing. Its run is what prepare_apply carries out. LOD, UV2 and Collision are off in most recipes: ask for them with --with.",
            Name = "prepare_preview", Effect = CliEffect.ReadOnly)]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
            Justification = "Each parameter is an argument of the command line: the CLI reads them off the method.")]
        public static Task<ExitCode> PreparePreview(CommandContext cmd,
            [CliArg("models", Models)] string models = "",
            [CliArg("selection", Selection)] bool selection = false,
            [CliArg("recipe", "The recipe for all of them, by its name. Left out: each model's own.")] string recipe = "",
            [CliArg("only", "Only these steps, parted by ;.")] string only = "",
            [CliArg("with", "These steps too, though the recipe has them off, as LOD;UV2;Collision.")] string with = "",
            [CliArg("without", "The recipe's steps but these, parted by ;.")] string without = "",
            [CliArg("lod_count", "How many levels LOD makes after the model itself, 1 to 4. 0: the recipe's number.")] int lodCount = 0,
            [CliArg("collision_kind", "What Collision takes the model for; describe gives the words. Left out: the recipe's.")] string collisionKind = "",
            [CliArg("timeout", Timeout)] double timeout = Patience)
            => Carry(cmd, "prepare.preview", new FlatArguments().Texts("models", models).Flag("selection", selection).Text("recipe", recipe).Texts("only", only)
                .Texts("with", with).Texts("without", without).Whole("lod_count", lodCount == 0 ? (int?)null : lodCount).Text("collision_kind", collisionKind), timeout);

        [CliGroupCommand(Group, "Carries out a preview: overwrites FBX files, import settings and prefabs, which have no Undo (they are copied first). Needs --confirm: show the person the preview's files and get their consent first.",
            Name = "prepare_apply", Effect = CliEffect.Destructive)]
        public static Task<ExitCode> PrepareApply(CommandContext cmd,
            [CliArg("preview", "The run of the prepare_preview to carry out.", Required = true)] string preview,
            [CliArg("models", "Only these of the preview's models, parted by ;. Left out or empty: all of them.")] string models = "",
            [CliArg("copies", "Whether the files are copied before they are changed.")] bool copies = true,
            [CliArg("confirm", Confirm)] bool confirm = false,
            [CliArg("timeout", Timeout)] double timeout = Patience)
        {
            if (confirm) return Carry(cmd, "prepare.apply", new FlatArguments().Text("preview", preview).Texts("models", models).Flag("copies", copies), timeout);
            cmd.Log.Error("Nothing was done: files would be overwritten. Show the person what the preview says would be written (writes, also), get their consent, then pass --confirm.");
            return Task.FromResult(ExitCode.InvalidUsage);
        }

        // ── A run that goes on ──

        [CliGroupCommand(Group, OfStatus, Name = "status", Effect = CliEffect.ReadOnly)]
        public static ExitCode Status(CommandContext cmd, [CliArg("run", Run)] string run = "")
        {
            var answer = CommandRuns.Status(run);
            // It is the question that was answered, whatever came of the run; only a run that is not known is a failure of it.
            if (answer.ContainsKey(CommandKey)) { Write(cmd, answer); return ExitCode.Success; }
            return Told(cmd, answer);
        }

        [CliGroupCommand(Group, OfWait, Name = "wait", Effect = CliEffect.ReadOnly)]
        public static async Task<ExitCode> Wait(CommandContext cmd, [CliArg("run", Run)] string run = "", [CliArg("timeout", Timeout)] double timeout = Patience)
        {
            var held = CommandRuns.Held(run);
            // Ctrl+C ends the waiting: the run is another call's.
            if (held != null) await Ended(cmd, held, timeout, Stopwatch.StartNew(), stops: false);
            return Told(cmd, CommandRuns.Status(held?.Id ?? run));
        }

        [CliGroupCommand(Group, OfCancel, Name = "cancel", Effect = CliEffect.Idempotent)]
        public static ExitCode Cancel(CommandContext cmd, [CliArg("run", RunToStop)] string run = "")
        {
            var answer = CommandRuns.Cancel(run);
            if (answer.ContainsKey(CommandKey)) { Write(cmd, answer); return ExitCode.Success; }
            return Told(cmd, answer);
        }

        // ── How a call goes ──

        static async Task<ExitCode> Carry(CommandContext cmd, string command, FlatArguments arguments, double timeout = Patience)
        {
            // The CLI's time runs from here: starting a run takes some of it.
            var waited = Stopwatch.StartNew();
            var run = CommandRuns.Start(command, arguments.Json, way);
            await Ended(cmd, run, timeout, waited, stops: true);
            return Told(cmd, CommandRuns.Answer(run));
        }

        // Lets the editor work, a frame at a time, until the run is over or the caller's patience is.
        static async Task Ended(CommandContext cmd, CommandRun run, double timeout, Stopwatch waited, bool stops)
        {
            // The CLI answers for a command that uses its whole time, without what the command knows, and cancels it: it ends a
            // little before, so that a cancel is always the caller's own.
            double patience = timeout - Math.Min(2, timeout / 10);
            double cancelled = double.PositiveInfinity;
            // Noted as it comes: the editor may be held by one call of Unity's until the patience is over.
            using (cmd.CancellationToken.Register(() => cancelled = waited.Elapsed.TotalSeconds))
                while (!run.Over && waited.Elapsed.TotalSeconds < patience && cancelled > patience) await Task.Yield();
            if (!stops || run.Over || cancelled > patience) return;
            run.Cancel();
            while (!run.Over && waited.Elapsed.TotalSeconds < patience) await Task.Yield();
        }

        // The answer names its command as it is called here; a run's record keeps the catalogue's name.
        static void Write(CommandContext cmd, Dictionary<string, object> answer)
        {
            if (answer.TryGetValue(CommandKey, out object command) && command is string id && CommandCatalogue.Find(id) != null) answer[CommandKey] = NameOf(id);
            cmd.Result.Write(answer);
        }

        // The answer as the call's result, also of one that failed: what was done by then is part of it.
        static ExitCode Told(CommandContext cmd, Dictionary<string, object> answer)
        {
            Write(cmd, answer);
            string state = answer["state"] as string;
            if (state == CommandRun.Word(CommandState.Done) && answer["ok"] is true) return ExitCode.Success;
            cmd.Log.Error(answer.TryGetValue("error", out object error) ? (string)error
                : state == CommandRun.Word(CommandState.Running) ? $"It is not over yet: {answer["next"]}"
                : answer.TryGetValue(SummaryKey, out object summary) ? (string)summary : $"The run is {state}.");
            return state == CommandRun.Word(CommandState.Running) ? ExitCode.TimedOut
                : state == CommandRun.Word(CommandState.Cancelled) ? ExitCode.Cancelled : ExitCode.Failed;
        }
    }
}
#endif
