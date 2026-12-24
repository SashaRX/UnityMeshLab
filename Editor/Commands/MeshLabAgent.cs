// MeshLabAgent.cs — the way into Mesh Lab for a program: an AI agent (Codex, Claude Code), a script, a build. Text in,
// JSON out, no type of the package's in between, so that whatever can run a line of C# in the editor can call it: the Unity
// CLI (unity command script eval), an MCP server's own way to run code, a script of the project; and with no editor open,
// -executeMethod (RunBatch).
//
//   MeshLabAgent.Run("help")                                                 what there is, and how to go about it
//   MeshLabAgent.Run("prepare.preview", "{\"models\": [\"Assets/Props\"]}")  a command with its arguments
//   MeshLabAgent.Status(run), MeshLabAgent.Cancel(run)                       a run that goes on after its call has returned
//
// What a command does stands with the command (CommandCatalogue.All); running it, asking after it and its record in
// CommandRuns. This file has no more than the four calls: they are public API and are never renamed, and neither are
// the commands' names and arguments.

using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Runs Mesh Lab's commands for a program. Every call answers with a JSON object and is made on the editor's main thread.</summary>
    public static class MeshLabAgent
    {
        const string CommandArgument = "-meshLabCommand", ArgumentsArgument = "-meshLabArguments", AnswerArgument = "-meshLabAnswer";

        /// <summary>
        /// Runs a command: <paramref name="command"/> by its name ("help" tells them all), <paramref name="arguments"/> as a JSON
        /// object or the path of a .json file that holds one. The answer's "state" is "running" for a command that goes on after
        /// this call: ask with <see cref="Status"/> until it is another. Nothing is thrown: what is wrong stands under "error".
        /// </summary>
        public static string Run(string command, string arguments = "") => Told(() => CommandRuns.Answer(CommandRuns.Start(command, arguments)));

        /// <summary>How the run stands or what came of it, by the "run" of its answer; of the run in flight or the last one when left empty.</summary>
        public static string Status(string run = "") => Told(() => CommandRuns.Status(run));

        /// <summary>Asks the run to stop. It stops at its next safe point: ask with <see cref="Status"/> what it had done by then.</summary>
        public static string Cancel(string run = "") => Told(() => CommandRuns.Cancel(run));

        static string Told(Func<Dictionary<string, object>> answer)
        {
            // Unity's own calls would each fail on another thread, some of them late.
            if (!UnityEditorInternal.InternalEditorUtility.CurrentThreadIsMainThread())
                return JsonText.Write(Wrong("Call it on the editor's main thread."), false);
            try { return JsonText.Write(answer(), false); }
            catch (Exception error)
            {
                UvtLog.Error($"[Command] {error}");
                return JsonText.Write(Wrong($"{error.GetType().Name}: {error.Message}"), false);
            }
        }

        static Dictionary<string, object> Wrong(string why)
            => new Dictionary<string, object> { ["ok"] = false, ["state"] = CommandRun.Word(CommandState.Refused), ["error"] = why };

        /// <summary>
        /// One command with no editor open: Unity -batchmode -projectPath … -executeMethod SashaRX.UnityMeshLab.MeshLabAgent.RunBatch
        /// -meshLabCommand prepare.preview -meshLabArguments arguments.json -meshLabAnswer answer.json. Without -quit: the editor
        /// closes by itself when the command is over, with 0 when everything was done, 1 when not all of it was, 2 when the
        /// command was refused.
        /// </summary>
        public static void RunBatch()
        {
            string[] line = Environment.GetCommandLineArgs();
            string file = Valued(line, AnswerArgument);
            if (Application.isBatchMode && Quits(line))
            {
                // Unity would close at the end of this call, with 0 and with the command hardly begun.
                Over(file, Wrong("Leave -quit out: the command goes on after this call, and the editor closes by itself when it is over."), 2);
                return;
            }
            CommandRun run;
            try { run = CommandRuns.Start(Valued(line, CommandArgument), Valued(line, ArgumentsArgument)); }
            catch (Exception error)
            {
                Over(file, Wrong($"{error.GetType().Name}: {error.Message}"), 2);
                return;
            }
            void Tell(CommandRun over) => Over(file, CommandRuns.Answer(over), over.State == CommandState.Refused ? 2 : over.Ok ? 0 : 1);
            if (run.Over) Tell(run);
            else run.Ended += Tell;
        }

        static void Over(string file, Dictionary<string, object> answer, int code)
        {
            string json = JsonText.Write(answer);
            // Batch mode's log goes to a file or to the output: the answer stands there too.
            if (string.IsNullOrEmpty(file)) Debug.Log(json);
            else
                try
                {
                    WholeFile.WriteAllText(file, json);
                    // Taken from the project's folder, which need not be the one Unity was started in.
                    UvtLog.Info($"[Command] the answer is in '{Path.GetFullPath(file)}' (exit code {code})");
                }
                catch (Exception error)
                {
                    UvtLog.Error($"[Command] the answer was not written to '{file}': {error.Message}\n{json}");
                    code = Math.Max(code, 1);
                }
            if (Application.isBatchMode) EditorApplication.Exit(code);
        }

        /// <summary>Whether the editor started with this command line closes once -executeMethod has returned.</summary>
        internal static bool Quits(string[] line) => Array.Exists(line, argument => string.Equals(argument, "-quit", StringComparison.OrdinalIgnoreCase));

        static string Valued(string[] line, string name)
        {
            int at = Array.FindIndex(line, argument => string.Equals(argument, name, StringComparison.OrdinalIgnoreCase));
            return at >= 0 && at + 1 < line.Length ? line[at + 1] : "";
        }
    }
}
