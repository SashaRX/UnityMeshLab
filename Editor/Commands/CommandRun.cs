// CommandRun.cs — one run of a command: what was asked, how far it is, what came of it. A command answers at once
// (Answer) or goes on as a job (StartJob), and refuses with a CommandRefusedException while nothing has been done yet.
//
// A run nobody sits before shows no dialog (UiJob.Unattended): a question of its job is answered as Cancel answers it and
// stands in the answer under "questions", so the caller knows what a person would have been asked. The warnings and
// errors logged meanwhile stand in it too, Unity's own beside Mesh Lab's: an import that fails says so only there.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal enum CommandState { Running, Done, Failed, Cancelled, Refused }

    /// <summary>Why a command does not run: what is wrong with what was asked, or with when. Nothing has been changed.</summary>
    internal sealed class CommandRefusedException : InvalidOperationException
    {
        internal CommandRefusedException(string message) : base(message) { }
    }

    internal sealed class CommandRun
    {
        /// <summary>The log lines an answer holds at most, and how long each may be.</summary>
        internal const int LogLines = 60, LogLineLength = 1200;

        readonly object gate = new object();
        readonly List<object> log = new List<object>();
        readonly List<string> questions = new List<string>();
        readonly SortedSet<string> touched = new SortedSet<string>(StringComparer.Ordinal);
        readonly Stopwatch clock = Stopwatch.StartNew();
        int logged;
        bool listens;
        UiJob job;

        internal CommandRun(string id, string command, MeshLabCommand declared, CommandArguments arguments, CommandWay way = null)
        {
            Way = way ?? CommandWay.Agent;
            Id = id;
            CommandId = command;
            Command = declared;
            Arguments = arguments;
        }

        internal string Id { get; }
        /// <summary>The command's id; of one there is not, the name it was asked for by.</summary>
        internal string CommandId { get; }
        internal MeshLabCommand Command { get; }
        internal CommandArguments Arguments { get; }
        /// <summary>How its caller calls: what the answer says to do next is in those words.</summary>
        internal CommandWay Way { get; }

        internal CommandState State { get; private set; } = CommandState.Running;
        /// <summary>Whether it is over and did all it was asked for: a run that is done may still have left a model out.</summary>
        internal bool Ok { get; private set; }
        /// <summary>What came of it, in a sentence.</summary>
        internal string Summary { get; private set; }
        internal string Error { get; private set; }
        /// <summary>The whole result, of plain values (<see cref="JsonText"/>).</summary>
        internal object Result { get; private set; }
        /// <summary>The result in short, for an answer the whole would be too long for; null where there is none.</summary>
        internal Func<object> Brief { get; private set; }
        /// <summary>What the caller does next, when that follows from the result.</summary>
        internal string Next { get; private set; }
        /// <summary>What only the run's record keeps, for a later run (what a preview was made from).</summary>
        internal Dictionary<string, object> Kept { get; } = new Dictionary<string, object>(StringComparer.Ordinal);
        /// <summary>Whether it went on as a job: its record is kept then.</summary>
        internal bool WentOn => job != null;
        internal bool Over => State != CommandState.Running;
        internal double Seconds => clock.Elapsed.TotalSeconds;

        /// <summary>Raised once, when the run is over.</summary>
        internal event Action<CommandRun> Ended;

        // ── What a command does with it ──

        /// <summary>
        /// What the command found or did. The run is over with it, unless its job still goes on: the job's end is the run's.
        /// <paramref name="ok"/>: whether all of it was done.
        /// </summary>
        internal void Answer(string summary, object result, bool ok = true, string next = null, Func<object> brief = null)
        {
            Summary = summary;
            Result = result;
            Next = next;
            Brief = brief;
            Ok = ok;
            if (job == null) End(CommandState.Done);
        }

        /// <summary>
        /// Goes on as <paramref name="work"/>, a job not started yet. <paramref name="over"/> hears how it ended and gives the
        /// <see cref="Answer"/>, also of a job stopped on the way: what it had done by then is part of the truth.
        /// </summary>
        internal void StartJob(UiJob work, Action<UiJobOutcome> over)
        {
            job = work;
            job.Unattended = Asked;
            job.Then((outcome, error) =>
            {
                try { over(outcome); }
                catch (Exception wrong) { error ??= wrong; outcome = UiJobOutcome.Failed; }
                if (error is CommandRefusedException) Refuse(error.Message);
                else if (outcome == UiJobOutcome.Failed) Fail(error);
                else End(outcome == UiJobOutcome.Cancelled ? CommandState.Cancelled : CommandState.Done);
            });
            if (job.Start()) return;
            job = null;
            throw new CommandRefusedException(UiJob.BusyReason ?? "The job did not start.");
        }

        // ── What the runner does with it ──

        internal void Refuse(string why)
        {
            Error = why;
            End(CommandState.Refused);
        }

        internal void Fail(Exception error)
        {
            Error = error == null ? "It failed without saying why." : $"{error.GetBaseException().GetType().Name}: {error.GetBaseException().Message}";
            if (error != null) UvtLog.Error($"[Command] {CommandId}: {error}");
            End(CommandState.Failed);
        }

        // Whether it was asked to stop: it goes on to its next safe point.
        bool stopping;

        internal void Cancel()
        {
            stopping = job != null && !Over;
            job?.Cancel();
        }

        /// <summary>One frame's share of the run's job, given in the call itself.</summary>
        internal void Advance() => job?.Advance();

        internal void Listen()
        {
            if (listens) return;
            listens = true;
            Hear(this, true);
        }

        // Static: what a run changes of the editor's log.
        static void Hear(CommandRun run, bool on)
        {
            if (on) Application.logMessageReceivedThreaded += run.Logged;
            else Application.logMessageReceivedThreaded -= run.Logged;
        }

        void End(CommandState state)
        {
            if (Over) return;
            State = state;
            if (state != CommandState.Done) Ok = false;
            clock.Stop();
            if (listens) Hear(this, false);
            listens = false;
            Ended?.Invoke(this);
        }

        /// <summary>The assets imported or deleted since the run began, whoever wrote them: what a command that writes files looks through.</summary>
        internal IReadOnlyCollection<string> TouchedAssets => touched;

        internal void Touched(IEnumerable<string> imported, IEnumerable<string> deleted)
            => touched.UnionWith(imported.Concat(deleted).Where(path => !Temporary(path)));

        // A copy that a write imports to look at and deletes again is no file of the project.
        static bool Temporary(string path)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            return FbxChannelWrite.IsTemporary(path);
#else
            return false;
#endif
        }

        void Asked(string question)
        {
            lock (gate) questions.Add(question);
            UvtLog.Info($"[Command] {CommandId}: a question was answered with Cancel, nobody sits before the run. {question}");
        }

        // On this thread: what is logged now the answer says itself.
        [ThreadStatic] static bool aside;

        /// <summary>What <paramref name="log"/> logs goes to the Console and not into a run's answer, which says it already.</summary>
        internal static void ToConsole(Action log)
        {
            aside = true;
            try { log(); }
            finally { aside = false; }
        }

        // Any thread.
        void Logged(string message, string trace, LogType type)
        {
            if (type == LogType.Log || aside) return;
            lock (gate)
            {
                logged++;
                if (log.Count >= LogLines) return;
                log.Add(new Dictionary<string, object>
                {
                    ["level"] = type == LogType.Warning ? "warning" : "error",
                    ["text"] = Cut(message ?? "", LogLineLength),
                });
            }
        }

        static string Cut(string text, int length) => text.Length <= length ? text : text.Substring(0, length) + "…";

        // ── As it is given back ──

        internal const string LeftOut = "The whole result is too long for an answer: it is in the file, under \"result\".";

        /// <summary>
        /// The run as an answer holds it; with <paramref name="shorten"/> the result in short, the whole being too long for
        /// one. <paramref name="whole"/>: as its record keeps it, the whole result in any case and what a later run needs of it.
        /// </summary>
        internal Dictionary<string, object> Answered(bool whole, bool shorten, string file)
        {
            var answer = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["ok"] = Ok,
                ["state"] = Word(State),
                ["command"] = CommandId,
            };
            if (WentOn || file != null) answer["run"] = Id;
            if (Summary != null) answer["summary"] = Summary;
            if (Error != null) answer["error"] = Error;
            if (!Over) answer["progress"] = Progress();
            if (WentOn) answer["seconds"] = Math.Round(Seconds, 1);
            if (whole && Arguments != null) answer["arguments"] = Arguments.Given;
            // Before all that can be long: whatever cuts an answer off leaves these.
            if (file != null) answer["file"] = file;
            if (Next != null) answer["next"] = Next;
            else if (!Over && stopping) answer["next"] = $"It was asked to stop and does so at its next safe point. Ask again with {Way.Status(Id)}.";
            else if (!Over) answer["next"] = $"It goes on in the editor. Ask again with {Way.Status(Id)}; {Way.Cancel(Id)} stops it.";
            lock (gate)
            {
                if (questions.Count > 0) answer["questions"] = questions.Distinct().ToList();
                if (log.Count > 0) answer[Log] = log.ToList<object>();
                if (logged > log.Count) answer[Log + PrepareAnswers.LeftOut] = logged - log.Count;
            }
            if (!whole) LogInShort(answer);
            if (Result != null)
            {
                if (!whole && shorten) answer["result_left_out"] = LeftOut;
                if (shorten && Brief != null) answer["result_in_short"] = Brief();
                if (whole || !shorten) answer["result"] = Result;
            }
            if (whole && Kept.Count > 0) answer["kept"] = Kept;
            return answer;
        }

        const string Log = "log";
        const int LogLinesInShort = 10, LogLineInShort = 300;

        /// <summary>Cuts an answer's log to its first lines, with the number of the others; the record in the run's file keeps them.</summary>
        internal static void LogInShort(Dictionary<string, object> answer)
        {
            if (!answer.TryGetValue(Log, out object told) || !(told is List<object> lines)) return;
            answer[Log] = lines.Take(LogLinesInShort).Cast<Dictionary<string, object>>()
                .Select(line => (object)new Dictionary<string, object>(line) { ["text"] = Cut(line["text"] as string ?? "", LogLineInShort) }).ToList();
            if (lines.Count <= LogLinesInShort) return;
            string rest = Log + PrepareAnswers.LeftOut;
            answer[rest] = lines.Count - LogLinesInShort + (answer.TryGetValue(rest, out object before) ? Convert.ToInt32(before) : 0);
        }

        static Dictionary<string, object> Progress()
        {
            var now = UvProgress.Current;
            var progress = new Dictionary<string, object> { ["phase"] = now.phase ?? "" };
            if (now.fraction >= 0f) progress["fraction"] = Math.Round(now.fraction, 3);
            if (!string.IsNullOrEmpty(now.detail)) progress["detail"] = now.detail;
            return progress;
        }

        internal static string Word(CommandState state) => state.ToString().ToLowerInvariant();
    }
}
