// CommandRuns.cs — runs the commands of the catalogue and keeps what came of them. A run is refused before it starts
// when its command does not exist, an argument is wrong, the editor plays or compiles, or another long operation holds
// Mesh Lab: the answer says which, and nothing has happened. One long run at a time, as with the buttons of the window.
//
// A run that takes time gives its call back at once with its id and goes on in the editor; it is asked after by the id. Its
// record is a file under Library/MeshLab/Commands/, written when it starts and when it is over: it holds the whole result,
// which an answer may be too short for, and it outlives a reload of the scripts, which drops everything in memory. A record
// that says "running" with no such run in memory is of one that a reload or a crash ended.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class CommandRuns
    {
        internal const string Folder = "Library/MeshLab/Commands";

        /// <summary>The longest result an answer holds, in characters of JSON; a longer one is given in short, with the file it is in.</summary>
        internal const int AnswerLength = 24000;

        /// <summary>
        /// How many records are kept, and how many folders of copies however old, and for how many days each: the oldest go
        /// when a run that writes files begins.
        /// </summary>
        internal const int RecordsKept = 50, CopiesKept = 10, CopiesKeptDays = 7;

        // A job's first frames are given in the call that starts it: a short read is over by then, and the caller needs no
        // second call. No longer in all than one step of a job may take.
        const double FirstFramesSeconds = UiJob.StepBudgetSeconds;

        // The runs in memory: the one in flight and a few that are over, the others by their records.
        const int RunsHeld = 8;
        static readonly Dictionary<string, CommandRun> known = new Dictionary<string, CommandRun>(StringComparer.Ordinal);
        static readonly Queue<string> order = new Queue<string>();

        /// <summary>The run in flight as a job; null with none. A command that answers at once is never it, also one asked meanwhile.</summary>
        internal static CommandRun Current { get; private set; }

        /// <summary>The run that went on as a job last, since the scripts were loaded; null before the first.</summary>
        internal static CommandRun Last { get; private set; }

        static string lastId;

        /// <summary>
        /// Runs the command named with the arguments of <paramref name="json"/>: a JSON object, nothing for none, or the path
        /// of a file that holds one. The run given back is over, or goes on by itself. <paramref name="way"/>: how the caller
        /// calls, through <see cref="MeshLabAgent"/> when left out.
        /// </summary>
        internal static CommandRun Start(string command, string json, CommandWay way = null)
        {
            command = (command ?? "").Trim();
            if (command.Length == 0) command = CommandCatalogue.HelpId;
            return Start(command, CommandCatalogue.Find(command), json, way);
        }

        /// <summary>As above, of the command as it is <paramref name="declared"/>; null: there is none of the name.</summary>
        internal static CommandRun Start(string command, MeshLabCommand declared, string json, CommandWay way = null)
        {
            way ??= CommandWay.Agent;
            CommandArguments arguments = null;
            var problems = new List<string>();
            if (declared == null) problems.Add(CommandCatalogue.NoSuch(command, way));
            else
                try { arguments = CommandArguments.Take(declared, ArgumentsIn(json), problems); }
                catch (Exception error) when (error is FormatException || error is IOException || error is UnauthorizedAccessException)
                {
                    problems.Add($"The arguments could not be read: {error.Message}");
                }

            var run = new CommandRun(NewId(), declared?.Id ?? command, declared, arguments, way);
            run.Ended += Over;
            if (problems.Count > 0)
            {
                run.Refuse(string.Join(" ", problems.Select(Sentence)) + (declared == null ? "" : $" {way.Help(declared.Id)} tells what it takes."));
                return run;
            }
            string busy = NotNow(declared, way);
            if (busy != null)
            {
                run.Refuse(busy);
                return run;
            }
            run.Listen();
            try { declared.Run(run); }
            catch (CommandRefusedException refused) { run.Refuse(refused.Message); }
            catch (Exception error) { run.Fail(error); }
            if (run.WentOn && !run.Over)
            {
                UvtLog.Info($"[Command] {command} started (run {run.Id})");
                Current = Last = run;
                Hold(run);
                Keep(run);
                var first = Stopwatch.StartNew();
                while (!run.Over && first.Elapsed.TotalSeconds < FirstFramesSeconds)
                {
                    run.Advance();
                    // A worker stage needs the processor more than this loop.
                    Thread.Yield();
                }
            }
            else if (!run.Over) run.Fail(new InvalidOperationException("the command gave no answer"));
            return run;
        }

        static void Hold(CommandRun run)
        {
            known[run.Id] = run;
            order.Enqueue(run.Id);
            while (order.Count > RunsHeld) known.Remove(order.Dequeue());
        }

        static string Sentence(string problem)
        {
            string text = char.ToUpperInvariant(problem[0]) + problem.Substring(1);
            return ".?!".IndexOf(text[text.Length - 1]) >= 0 ? text : text + ".";
        }

        static IReadOnlyDictionary<string, object> ArgumentsIn(string json)
        {
            json = (json ?? "").Trim();
            if (json.Length == 0) return new Dictionary<string, object>();
            // A path is easier to pass through a shell than a JSON with its quotes.
            if (json[0] != '{' && json[0] != '[' && json.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) json = File.ReadAllText(json);
            return JsonText.ParseObject(json);
        }

        /// <summary>Why the command cannot run now, or null.</summary>
        static string NotNow(MeshLabCommand command, CommandWay way)
        {
            if (!command.NeedsIdleEditor && !command.TakesTime) return null;
            if (command.NeedsIdleEditor && EditorApplication.isPlayingOrWillChangePlaymode) return "The editor is in Play mode: stop it, then ask again.";
            if (command.NeedsIdleEditor && (EditorApplication.isCompiling || EditorApplication.isUpdating)) return "The editor compiles scripts or imports assets: ask again once it is done.";
            string busy = UiJob.BusyReason;
            return busy == null || Current == null ? busy : $"{busy} It is the run {Current.Id} ({way.Name(Current.CommandId)}): {way.Status(Current.Id)} asks after it, {way.Cancel(Current.Id)} stops it.";
        }

        static string NewId()
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            int count = 1;
            while (lastId == Id(stamp, count) || known.ContainsKey(Id(stamp, count)) || File.Exists(FileOf(Id(stamp, count)))) count++;
            return lastId = Id(stamp, count);
        }

        static string Id(string stamp, int count) => FormattableString.Invariant($"{stamp}-{count}");

        // ── The records ──

        internal static string FileOf(string id) => $"{Folder}/{id}.json";

        /// <summary>Where a run keeps copies of the files it is about to change.</summary>
        internal static string CopiesOf(string id) => $"{Folder}/{id}";

        static void Over(CommandRun run)
        {
            if (Current == run) Current = null;
            if (!run.WentOn) return;
            Keep(run);
            string line = $"[Command] {run.CommandId} {CommandRun.Word(run.State)} (run {run.Id}): {run.Error ?? run.Summary}";
            if (run.Ok) UvtLog.Info(line);
            else UvtLog.Warn(line);
        }

        static void Keep(CommandRun run)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                WholeFile.WriteAllText(FileOf(run.Id), JsonText.Write(run.Answered(true, TooLong(run.Result), FileOf(run.Id))));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Warn($"[Command] the record of run {run.Id} was not written: {error.Message}");
            }
        }

        /// <summary>
        /// Deletes the oldest records and copies past what is kept, but never the record of <paramref name="needed"/>, the
        /// run the one that begins is carrying on. Files only, no Unity object: a run's worker stage calls it, since the
        /// copies of many models take a while.
        /// </summary>
        internal static void DropOld(string needed)
        {
            if (!Directory.Exists(Folder)) return;
            try
            {
                // An id begins with its time: the order of the names is that of the runs.
                foreach (string file in Directory.GetFiles(Folder, "*.json").OrderByDescending(f => f, StringComparer.Ordinal).Skip(RecordsKept))
                    if (Path.GetFileNameWithoutExtension(file) != needed) File.Delete(file);
                // The copies of one task's runs, told to a person as the way back, outlive the task.
                var old = DateTime.UtcNow.AddDays(-CopiesKeptDays);
                foreach (string copies in Directory.GetDirectories(Folder).OrderByDescending(f => f, StringComparer.Ordinal).Skip(CopiesKept))
                    if (Directory.GetLastWriteTimeUtc(copies) < old) Directory.Delete(copies, true);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                // One open in another program goes the next time.
                UvtLog.Verbose($"[Command] an old record was not deleted: {error.Message}");
            }
        }

        // ── Asked after ──

        /// <summary>The answer of a run: itself, its result in short where it is too long for one.</summary>
        internal static Dictionary<string, object> Answer(CommandRun run)
        {
            bool kept = run.WentOn;
            if (run.Result == null || !run.Over) return run.Answered(false, false, kept ? FileOf(run.Id) : null);
            bool shorten = TooLong(run.Result);
            // A long result of a command that answered at once has no file yet.
            if (shorten && !kept) Keep(run);
            return run.Answered(false, shorten, kept || shorten ? FileOf(run.Id) : null);
        }

        /// <summary>The run with this id while it is in memory, with none the one in flight or the last; null for one that only its record tells of.</summary>
        internal static CommandRun Held(string id)
        {
            id = (id ?? "").Trim();
            return id.Length == 0 ? Current ?? Last : known.TryGetValue(id, out var found) ? found : null;
        }

        /// <summary>The answer of the run with this id, from memory or from its record; of the one in flight, or the last, for none.</summary>
        internal static Dictionary<string, object> Status(string id)
        {
            id = (id ?? "").Trim();
            var run = Held(id);
            if (run != null) return Answer(run);
            if (id.Length == 0) return Unknown($"No command that takes time has run since the scripts were loaded: give the run's id. The last {RecordsKept} runs are in {Folder}, a .json file each, named by date and time.");
            var record = Record(id);
            if (record == null) return Unknown($"There is no run {id}. The last {RecordsKept} are kept in {Folder}.");
            if (record.TryGetValue("result", out object result))
            {
                if (TooLong(result))
                {
                    record.Remove("result");
                    record["result_left_out"] = CommandRun.LeftOut;
                }
                else record.Remove("result_in_short");
            }
            record.Remove("kept");
            CommandRun.LogInShort(record);
            return record;
        }

        static bool TooLong(object result) => result != null && JsonText.Write(result, false).Length > AnswerLength;

        static Dictionary<string, object> Unknown(string why) => new Dictionary<string, object> { ["ok"] = false, ["state"] = CommandRun.Word(CommandState.Refused), ["error"] = why };

        /// <summary>
        /// The record of the run with this id, whole; null when there is none that can be read. One that was still going on when
        /// the scripts were reloaded or the editor closed says so.
        /// </summary>
        internal static Dictionary<string, object> Record(string id)
        {
            // An id is no path: nothing outside the folder is read by it.
            if (string.IsNullOrEmpty(id) || !id.All(c => char.IsLetterOrDigit(c) || c == '-') || !File.Exists(FileOf(id))) return null;
            Dictionary<string, object> record;
            try { record = JsonText.ParseObject(File.ReadAllText(FileOf(id))); }
            catch (Exception error) when (error is FormatException || error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Warn($"[Command] the record of run {id} could not be read: {error.Message}");
                return null;
            }
            if (record.TryGetValue("state", out object state) && state as string == CommandRun.Word(CommandState.Running) && !known.ContainsKey(id))
            {
                record["state"] = CommandRun.Word(CommandState.Failed);
                record["error"] = "The editor reloaded its scripts or was closed while it ran: it did not end, and what it had done by then is not known. Look at the project's changed files."
                    + (Directory.Exists(CopiesOf(id)) ? $" The files as they were before it are in {CopiesOf(id)}; README.txt there says how to put them back." : "");
                record.Remove("progress");
                record.Remove("next");
            }
            return record;
        }

        /// <summary>The editor imported and deleted these assets: the run in flight is told, for the list of the files it wrote.</summary>
        internal static void AfterImports(string[] imported, string[] deleted) => Current?.Touched(imported, deleted);

        /// <summary>Asks the run in flight with this id (the one in flight for none) to stop; the answer says how it stands.</summary>
        internal static Dictionary<string, object> Cancel(string id)
        {
            id = (id ?? "").Trim();
            var run = id.Length == 0 ? Current : known.TryGetValue(id, out var found) ? found : null;
            if (run == null || run.Over) return id.Length == 0 ? Unknown("No command is running.") : Status(id);
            run.Cancel();
            return Answer(run);
        }
    }
}
