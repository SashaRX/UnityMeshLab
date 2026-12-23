// CommandCatalogue.cs — every command there is, and Mesh Lab as a caller that has never seen it needs it told: what the
// package does, which of it runs as a command and which only a person at the window can do, how a run goes. The first
// command, help, gives all of it; with a command's name, everything about that one. A command stands in one list
// here (All): what it says of itself is what every way in shows of it.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class CommandCatalogue
    {
        internal const string HelpId = "help";

        static List<MeshLabCommand> all;

        /// <summary>The commands in the order they are used: look round, find, look at a model, check, plan, change.</summary>
        internal static IReadOnlyList<MeshLabCommand> All => all ??= new[] { Help() }
            .Concat(EditorCommands.All()).Concat(ModelCommands.All()).Concat(PrepareCommands.All()).ToList();

        internal static MeshLabCommand Find(string id) => All.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

        internal static string NoSuch(string id)
        {
            string near = CommandArguments.Nearest(id, All.Select(c => c.Id));
            return $"There is no command '{id}'{(near == null ? "" : $": did you mean {near}?")} The commands are {string.Join(", ", All.Select(c => c.Id))}.";
        }

        static MeshLabCommand Help() => new MeshLabCommand(HelpId,
            "What Mesh Lab does, which commands there are and how a run goes. With a command's name: all about that command, with the JSON Schema of its arguments. Read it first.",
            CommandEffect.ReadOnly, Tell,
            CommandParameter.Text("command", "The command to tell all about; none for the list."))
        {
            Gives = "The list of commands with what each does and changes, and the jobs that are done only in the window; or one command.",
            Example = "{\"command\": \"prepare.preview\"}",
        };

        static void Tell(CommandRun run)
        {
            string asked = run.Arguments.Text("command");
            if (string.IsNullOrWhiteSpace(asked))
            {
                run.Answer($"Mesh Lab {EditorCommands.Version}: {All.Count} commands.", Overview());
                return;
            }
            var command = Find(asked.Trim());
            if (command == null) throw new CommandRefusedException(NoSuch(asked));
            run.Answer(command.About, Described(command));
        }

        internal static Dictionary<string, object> Described(MeshLabCommand command)
        {
            var told = new Dictionary<string, object>
            {
                ["command"] = command.Id,
                ["does"] = command.About,
                ["effect"] = MeshLabCommand.Word(command.Effect),
                ["arguments"] = command.Schema(),
                ["gives"] = command.Gives,
            };
            if (command.Changes.Length > 0) told["changes"] = command.Changes;
            if (command.TakesTime) told["takes_time"] = "It may go on after its call has returned: ask with MeshLabAgent.Status until \"state\" is no longer \"running\".";
            if (command.NeedsIdleEditor) told["needs"] = "An editor that is not in Play mode and compiles nothing.";
            if (command.Example != null) told["example"] = $"MeshLabAgent.Run(\"{command.Id}\", …) with {command.Example}";
            if (command.Guide != null) told["guide"] = $"guide.read {{\"page\": \"{command.Guide}\"}}";
            return told;
        }

        static Dictionary<string, object> Overview() => new Dictionary<string, object>
        {
            ["about"] = "Mesh Lab is a Unity editor package that gets 3D models ready for a game: it checks and repairs FBX files, makes LODs, lightmap UVs and "
                + "colliders, and works on a level's light probes and visibility. A person works with it in its window (Tools > Mesh Lab > Open Mesh Lab); these commands run without the window.",
            ["how_to_run"] = new[]
            {
                "SashaRX.UnityMeshLab.MeshLabAgent.Run(command, arguments) on the editor's main thread. Arguments are a JSON object as a string, or the path of a .json file that holds one.",
                "The answer is JSON. \"state\": done, running, failed, cancelled or refused (nothing was run: \"error\" says what to mend). \"ok\" is true only when everything asked for was done.",
                "While \"state\" is running, ask with MeshLabAgent.Status(run). MeshLabAgent.Cancel(run) stops it. The run's file, given as \"file\", holds the whole result once it is over.",
                "One long run at a time. A question a person would be asked is never shown: it is answered with Cancel and stands under \"questions\".",
            },
            ["how_to_change_models"] = new[]
            {
                "1. models.find, or the paths you know. 2. model.validate or model.inspect to see what is there. 3. prepare.preview: what would change and which files would be written; nothing is written.",
                "4. Tell the person which files change, and get their consent: an FBX has no Undo. 5. prepare.apply with the preview's run. 6. Report what \"files\" says was written, and where the copies are.",
            },
            ["commands"] = All.Select(c => (object)new Dictionary<string, object>
            {
                ["command"] = c.Id,
                ["does"] = c.About,
                ["effect"] = MeshLabCommand.Word(c.Effect),
                ["arguments"] = c.Parameters.Count == 0 ? "none" : string.Join(", ", c.Parameters.Select(p => p.Required ? p.Name : p.Name + "?")),
            }).ToList(),
            ["jobs_of_the_window"] = Jobs(),
        };

        // What of a tab's work a command does; a tab that is not named here is for a person at the window.
        static readonly Dictionary<string, string> byCommand = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["prepare"] = "prepare.preview and prepare.apply do all of it",
            ["cleanup"] = "in part: model.validate finds what is wrong with a model, the step Fix of prepare.apply repairs what can be repaired in the file",
            ["lod_generation"] = "in part: the step LOD of prepare.apply makes LODs for a model that has none",
            ["uv2_transfer"] = "in part: the step UV2 of prepare.apply makes the lightmap UV for a model that has none made by Mesh Lab and kept beside its FBX",
            ["collision_mesh"] = "in part: the step Collision of prepare.apply makes the collision for a model that has none",
        };

        // Every job of the window by its tab, so that a caller knows what to send a person to.
        static List<object> Jobs() => HubTabGroups.All.Where(g => g.Id != "home" && g.Id != "developer").SelectMany(g => g.Tabs).Select(tab => (object)new Dictionary<string, object>
        {
            ["tab"] = tab.ToolId,
            ["job"] = tab.Job,
            ["does"] = tab.About,
            ["by_command"] = byCommand.TryGetValue(tab.ToolId, out string how) ? how : "no: a person does it in the window (window.open shows them the tab)",
        }).ToList();
    }
}
