// CommandWay.cs — how a caller calls: an answer that says what to do next says it in words the caller can type. The commands
// are the same whichever way they are reached; through MeshLabAgent a program writes C#, in the Unity CLI (Editor/UnityCli)
// it writes a command line, with names of its own.

using System;

namespace SashaRX.UnityMeshLab
{
    internal sealed class CommandWay
    {
        /// <summary>A command's name there, by its id in the catalogue.</summary>
        internal Func<string, string> Name { get; set; }
        /// <summary>A call of a command, by its id and its arguments as a JSON object.</summary>
        internal Func<string, string, string> Call { get; set; }
        /// <summary>The call that asks after a run, by the run's id.</summary>
        internal Func<string, string> Status { get; set; }
        /// <summary>The call that stops a run.</summary>
        internal Func<string, string> Cancel { get; set; }
        /// <summary>How a command is called there and a run asked after, for a caller that has never done it.</summary>
        internal string[] HowToRun { get; set; }

        /// <summary>The call that tells all about a command.</summary>
        internal string Help(string id) => Call(CommandCatalogue.HelpId, With("command", Name(id)));
        /// <summary>The call that carries out a preview, by its run.</summary>
        internal string Apply(string preview) => Call(PrepareCommands.ApplyId, With("preview", preview));
        /// <summary>The call that gives a page of the guide.</summary>
        internal string Guide(string page) => Call(EditorCommands.GuideId, With("page", page));

        static string With(string argument, string value) => $"{{\"{argument}\": \"{value}\"}}";

        /// <summary>Through <see cref="MeshLabAgent"/>.</summary>
        internal static readonly CommandWay Agent = new CommandWay
        {
            Name = id => id,
            Call = (id, arguments) => $"{id} {arguments}",
            Status = run => $"MeshLabAgent.Status(\"{run}\")",
            Cancel = run => $"MeshLabAgent.Cancel(\"{run}\")",
            HowToRun = new[]
            {
                "SashaRX.UnityMeshLab.MeshLabAgent.Run(command, arguments) on the editor's main thread. Arguments are a JSON object as a string, or the path of a .json file that holds one.",
                "While \"state\" is running, ask with MeshLabAgent.Status(run). MeshLabAgent.Cancel(run) stops it.",
            },
        };
    }
}
