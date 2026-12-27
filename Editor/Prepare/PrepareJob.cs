// PrepareJob.cs — a prepare run over several targets as a job: one target after another, each through its
// chain, the editor drawing all along and Cancel stopping at the next step. The Prepare tab runs it as its
// own job (Targets, the steps of a sliced stage); the Prepare menu items and a recipe's Run on First Import, which
// have no tab to show a result, start it as a job of its own (Start) with each result in the log.
//
// A target's turn: the reads its file checks make of the model's FBX on a worker first (ModelFileReads.Prefetch), and
// the checks of its meshes (ModelChecksAhead), then a preview in one step, or an Apply in the runner's steps
// (PrepareRunner.ApplySteps), where a step that changes the model's file and takes time (Fix, Collision) makes its
// change in steps. Stopped on the way, the target in flight gives its result as far as it came; the targets after it
// are not reached.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class PrepareJob
    {
        internal const string ApplyTitle = "Prepare: Apply";
        internal const string PreviewTitle = "Prepare: Preview";

        /// <summary>
        /// The steps of a job's sliced stage: each of <paramref name="targets"/> through its chain, planned or applied,
        /// yielding the run's progress from 0 to 1. <paramref name="each"/> hears a target's result when its turn is
        /// over (a turn stopped on the way: the run as far as it came). With <paramref name="failed"/> given, an error
        /// in one target's turn is handed to it and the targets after it go on; without, the error ends the stage.
        /// </summary>
        internal static IEnumerator<float> Targets(IReadOnlyList<(PrepareTarget target, PrepareChain chain)> targets, bool apply,
            Action<PrepareResult> each, Action<PrepareTarget, Exception> failed = null)
        {
            for (int i = 0; i < targets.Count; i++)
            {
                var (target, chain) = targets[i];
                using (var turn = Turn(target, chain, apply, each))
                    while (Next(turn, target, failed)) yield return (i + Mathf.Clamp01(turn.Current)) / targets.Count;
                // The editor has a frame between two targets, and a cancel stops here.
                yield return (i + 1f) / targets.Count;
            }
        }

        // One step of a target's turn. An error of the turn ends it; a stop asked of the job (Cancel, the watchdog) is
        // never taken for one.
        static bool Next(IEnumerator<float> turn, PrepareTarget target, Action<PrepareTarget, Exception> failed)
        {
            try { return turn.MoveNext(); }
            catch (Exception error) when (failed != null && !(error is OperationCanceledException) && !(error is UiJobStalledException))
            {
                failed(target, error);
                return false;
            }
        }

        static IEnumerator<float> Turn(PrepareTarget target, PrepareChain chain, bool apply, Action<PrepareResult> each)
        {
            if (Removed(target)) yield break;
            try
            {
                // The model's FBX read on a worker first, its meshes checked there: the steps below find both done.
                using (var read = ModelFileReads.Prefetch(target.ModelPath, chain, 0f))
                    while (read.MoveNext()) yield return read.Current;
                if (Removed(target)) yield break;
                using (var meshes = ModelChecksAhead.Steps(target, chain, 0f))
                    while (meshes.MoveNext()) yield return meshes.Current;
                if (Removed(target)) yield break;
                if (!apply)
                {
                    each(PrepareRunner.Preview(target, chain));
                    yield break;
                }
                // In steps: a step that reads or writes the model's file does it with the editor drawing meanwhile.
                using var steps = PrepareRunner.ApplySteps(target, chain, each);
                while (steps.MoveNext()) yield return steps.Current;
            }
            finally
            {
                ModelChecksAhead.Forget();
                ModelUsers.Forget();
            }
        }

        // A scene object removed since the run took it: the editor is live while the run waits its turn, and while the
        // model is read in it.
        static bool Removed(PrepareTarget target)
        {
            if (target.Kind != PrepareTargetKind.SceneObject || target.SceneObject != null) return false;
            UvtLog.Warn($"[{PrepareRunner.Tag}] '{target.Display}' was removed before its turn: it is not prepared");
            return true;
        }

        /// <summary>
        /// The run as a job of its own, not started: each result logged and kept, an error in one target's turn logged
        /// with the targets after it going on. <paramref name="over"/> hears how the job ended and the results of the
        /// targets it reached, in their order. A preview an Apply is asked for after is not logged
        /// (<paramref name="log"/> false): the Apply logs what became of it.
        /// </summary>
        internal static UiJob Make(string title, IReadOnlyList<(PrepareTarget target, PrepareChain chain)> targets, bool apply,
            Action<UiJobOutcome, IReadOnlyList<PrepareResult>> over = null, bool log = true)
        {
            var results = new List<PrepareResult>();
            void Each(PrepareResult result)
            {
                results.Add(result);
                if (log) result.Log();
            }
            return new UiJob(title)
                .InSlices(apply ? "Applying the chain" : "Planning the chain", () => Targets(targets, apply, Each, Failed))
                .Then((outcome, error) => over?.Invoke(outcome, results));
        }

        /// <summary>
        /// Starts <see cref="Make"/>'s job. False when it did not start (another operation holds the editor, or there is
        /// no target): nothing has run then, <paramref name="over"/> is never called, and the reason is logged.
        /// </summary>
        internal static bool Start(string title, IReadOnlyList<(PrepareTarget target, PrepareChain chain)> targets, bool apply,
            Action<UiJobOutcome, IReadOnlyList<PrepareResult>> over = null, bool log = true)
        {
            if (targets.Count == 0) return false;
            if (Make(title, targets, apply, over, log).Start()) return true;
            UvtLog.Warn($"[{PrepareRunner.Tag}] {title} was not started: {UiJob.BusyReason ?? "another operation holds the editor"}");
            return false;
        }

        static void Failed(PrepareTarget target, Exception error)
            => UvtLog.Error($"[{PrepareRunner.Tag}] {target.Display}: preparing it failed; the targets after it go on. {error}");
    }
}
