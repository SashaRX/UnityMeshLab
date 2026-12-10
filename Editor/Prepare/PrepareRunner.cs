// PrepareRunner.cs — runs a chain of prepare steps on a target. Preview plans every step
// and changes nothing; Apply plans every step first and applies them only when no plan has an
// Error line (an Error blocks Apply), then reports what each step did. The result holds the
// target and one report per step (or why the step was skipped).
//
// A prefab asset's contents are loaded, edited and saved only when a step changed something,
// so a second run over a prepared prefab writes nothing; a scene object is edited with Undo,
// all of one run in one Undo step. A model asset is edited through its prefab variant when the
// chain has the Prefab step (PrefabOutput: the variant's contents, or the model's instance a
// first run saves as the variant), else its hierarchy is left to the steps that need none. Steps
// that change the model itself (IImporterStep: Fix its file, Preset and Materials its importer) apply
// before its variant is opened, and before the other steps of a scene object made from the model.
// A check (ICheckStep: Validate) of a model whose importer they change waits for the reimport: its
// plan's errors do not block Apply, it checks again on the reimported model, and an error then
// stops the steps after it (the importer's changes stay, as a fix towards the requirements).
//
// A run is one call (Apply: batch mode, a test) or the steps of a job's sliced stage (ApplySteps:
// the Prepare tab, the menu, Run on Import, through PrepareJob). In steps, an importer step that
// has its change in steps (ISlicedImporterStep: Fix, Collision) makes it so, the editor drawing
// meanwhile; the plans before the importer steps and the hierarchy's steps after them are a step
// each. Stopped on the way (Cancel), the run is reported as far as it came: what a step changed
// in the model stays.
//
// Tools ▸ Mesh Lab ▸ Prepare ▸ Preview / Apply run each selected target's chain (its recipe's,
// PrepareRecipe) as a job, the progress and Cancel in the editor's Background Tasks and in the
// Mesh Lab window's strip, each result in the log; the Prepare tab (PrepareTool) runs the same
// with its result shown.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>One step's part of a run: its report, or why it was skipped.</summary>
    internal sealed class PrepareStepResult
    {
        internal PrepareStepResult(IPrepareStep step, string skipped, PrepareReport report, string deferred = null)
        {
            Step = step; Skipped = skipped; Report = report; Deferred = deferred;
        }

        internal IPrepareStep Step { get; }

        /// <summary>Why the step did not act on the target, or null.</summary>
        internal string Skipped { get; }

        internal PrepareReport Report { get; }

        /// <summary>Why a check's errors do not block Apply yet (it checks again once the model is reimported), or null.</summary>
        internal string Deferred { get; }

        /// <summary>Whether the step's report blocks Apply: an Error that is not deferred.</summary>
        internal bool BlocksApply => Deferred == null && Report.BlocksApply;

        internal string Summary
        {
            get
            {
                if (Skipped != null) return $"skipped: {Skipped}";
                return Deferred != null ? $"{Report.Summary()} ({Deferred})" : Report.Summary();
            }
        }
    }

    /// <summary>A run over one target: each step's result, and whether the changes were made.</summary>
    internal sealed class PrepareResult
    {
        internal PrepareResult(PrepareTarget target, List<PrepareStepResult> steps, bool applied, string refused = null)
        {
            Target = target; Steps = steps; Applied = applied; Refused = refused;
        }

        internal PrepareTarget Target { get; }
        internal IReadOnlyList<PrepareStepResult> Steps { get; }

        /// <summary>Whether the steps were applied; false for a preview and for a refused Apply.</summary>
        internal bool Applied { get; }

        /// <summary>Why Apply made no change, or null.</summary>
        internal string Refused { get; }

        /// <summary>The recipe the steps are from and why (<see cref="PrepareChain.Match"/>); null when the steps were given.</summary>
        internal string Recipe { get; private set; }

        /// <summary>This result, from the steps of <paramref name="chain"/>.</summary>
        internal PrepareResult From(PrepareChain chain)
        {
            Recipe = chain.Match;
            return this;
        }

        internal PrepareLevel Level => Steps.Count == 0 ? PrepareLevel.Unchanged : Steps.Max(s => s.Report.Level);

        /// <summary>
        /// The level the run is logged at: an error a step of this run is about to cure (a change it
        /// plans on the same subject for the same check, as the Fix step's clamp of a lightmap UV)
        /// is a warning yet, so a preview the Fix step cures is no error. An error that only waits
        /// for a reimport, with nothing planned for it, stays an error: Apply would stop on it.
        /// </summary>
        internal PrepareLevel LogLevel
        {
            get
            {
                if (Steps.Count == 0) return PrepareLevel.Unchanged;
                var cures = Steps.Where(s => s.Step is IImporterStep)
                    .SelectMany(s => s.Report.Lines.Where(l => l.level == PrepareLevel.Changed)).ToList();
                return Steps.Max(s => s.Deferred == null ? s.Report.Level : s.Report.Lines
                    .Select(l => l.level == PrepareLevel.Error && cures.Any(c => Cures(c, l)) ? PrepareLevel.Warning : l.level)
                    .DefaultIfEmpty(PrepareLevel.Unchanged).Max());
            }
        }

        // The same check on the same mesh.
        static bool Cures(PrepareLine change, PrepareLine error)
        {
            string mesh = SubjectMesh(change.subject);
            return change.check == error.check && mesh != null && mesh == SubjectMesh(error.subject);
        }

        // The mesh a subject is about: the one it names ('Other/Seat' (mesh 'Back') → Back), else
        // the one named as its node ('Other/Seat' → Seat); null without a quoted name.
        static string SubjectMesh(string subject)
        {
            var parts = (subject ?? "").Split('\'');
            if (parts.Length > 3) return parts[3];
            return parts.Length > 1 ? parts[1].Substring(parts[1].LastIndexOf('/') + 1) : null;
        }

        internal bool BlocksApply => Steps.Any(s => s.BlocksApply);

        /// <summary>Whether any step reports a change (made, or to make in a preview).</summary>
        internal bool Changes => Steps.Any(s => s.Report.Count(PrepareLevel.Changed) > 0);

        public override string ToString()
        {
            var text = new StringBuilder($"{Target.Display}: {State()}");
            if (Recipe != null) text.Append($"\n  {Recipe}");
            foreach (var step in Steps)
            {
                text.Append($"\n  {step.Step.Name}: {step.Summary}");
                foreach (var line in step.Report.Lines.OrderByDescending(l => l.level))
                    text.Append($"\n    {line.level}: {line.subject} — {line.check}: {line.message}")
                        .Append(string.Concat(line.details.Select(d => "\n      " + d)));
            }
            return text.ToString();
        }

        /// <summary>"applied", "preview", or "not applied, " and why.</summary>
        internal string State()
        {
            if (Refused != null) return "not applied, " + Refused;
            return Applied ? "applied" : "preview";
        }

        /// <summary>The result at its <see cref="LogLevel"/>: errors as errors, warnings as warnings, the rest as info.</summary>
        internal void Log()
        {
            string message = $"[{PrepareRunner.Tag}] {this}";
            if (LogLevel == PrepareLevel.Error) UvtLog.Error(message);
            else if (LogLevel == PrepareLevel.Warning) UvtLog.Warn(message);
            else UvtLog.Info(message);
        }
    }

    internal static class PrepareRunner
    {
        internal const string Tag = "Prepare";
        const string MenuRoot = "Tools/Mesh Lab/Prepare/";

        /// <summary>The chain of the first of the project's recipes that matches <paramref name="target"/>.</summary>
        internal static PrepareChain Chain(PrepareTarget target) => PrepareRecipes.Chain(target, MeshLabProjectSettings.Instance.recipes);

        /// <summary>What each step would change on <paramref name="target"/>; changes nothing.</summary>
        internal static PrepareResult Preview(PrepareTarget target, IReadOnlyList<IPrepareStep> steps) => Run(target, steps, false);

        /// <summary>What the target's chain would change; changes nothing.</summary>
        internal static PrepareResult Preview(PrepareTarget target, PrepareChain chain) => Run(target, chain.Steps, false).From(chain);

        /// <summary>Applies the steps to <paramref name="target"/> unless a plan has an Error line.</summary>
        internal static PrepareResult Apply(PrepareTarget target, IReadOnlyList<IPrepareStep> steps) => Run(target, steps, true);

        /// <summary>Applies the target's chain unless a plan has an Error line.</summary>
        internal static PrepareResult Apply(PrepareTarget target, PrepareChain chain) => Run(target, chain.Steps, true).From(chain);

        /// <summary>
        /// <see cref="Apply(PrepareTarget, PrepareChain)"/> in the steps of a job's sliced stage, each yielding the run's
        /// progress from 0 to 1. <paramref name="over"/> hears the result: the run's, or, when the steps are stopped
        /// on the way (Cancel, an error), the run as far as it came, not applied.
        /// </summary>
        internal static IEnumerator<float> ApplySteps(PrepareTarget target, PrepareChain chain, Action<PrepareResult> over)
            => Running(target, chain.Steps, true, true, result => over(result.From(chain)));

        static PrepareResult Run(PrepareTarget target, IReadOnlyList<IPrepareStep> steps, bool apply)
        {
            PrepareResult result = null;
            using (var run = Running(target, steps, apply, false, r => result = r))
                while (run.MoveNext()) { /* one call: nothing draws between the steps */ }
            return result;
        }

        static IEnumerator<float> Running(PrepareTarget target, IReadOnlyList<IPrepareStep> steps, bool apply, bool sliced, Action<PrepareResult> over)
        {
            switch (target.Kind)
            {
                case PrepareTargetKind.SceneObject: return RunObject(target, steps, apply, sliced, over);
                case PrepareTargetKind.PrefabAsset: return RunPrefab(target, steps, apply, sliced, over);
                default: return RunModel(target, steps, apply, sliced, over);
            }
        }

        // A scene object: its steps in one Undo step. The steps that change its model record no Undo (a file's
        // change has none) and a sliced run gives the editor its frames while they work, so the group opens
        // only around the steps that change the object, which run in one call: nothing the user did meanwhile
        // falls into it.
        static IEnumerator<float> RunObject(PrepareTarget target, IReadOnlyList<IPrepareStep> steps, bool apply, bool sliced, Action<PrepareResult> over)
            => RunSteps(new PrepareContext(target, target.SceneObject, true), steps, apply, sliced, over);

        // A model: the steps that change its importer apply first (the model is reimported), then
        // its prefab variant is opened on the result for the others, and saved when they changed it.
        static IEnumerator<float> RunModel(PrepareTarget target, IReadOnlyList<IPrepareStep> steps, bool apply, bool sliced, Action<PrepareResult> over)
        {
            List<PrepareStepResult> plans;
            using (var output = OpenOutput(target, steps))
                plans = Defer(Pass(ModelContext(target, output), steps, false));
            string refused = apply ? Refusal(plans) : null;
            if (!apply || refused != null || !HasChanges(plans))
            {
                over(new PrepareResult(target, plans, apply && refused == null, refused));
                yield break;
            }

            var done = new List<PrepareStepResult>();
            using (var pass = ImporterPass(ModelContext(target, null), steps, sliced, done, over))
                while (pass.MoveNext()) yield return pass.Current;
            using (var rest = ModelHierarchySteps(target, steps, plans, done, over))
                while (rest.MoveNext()) yield return rest.Current;
        }

        // After a model's importer steps, its variant opened on the reimported model for the rest,
        // in steps: the variant opened and the checks that waited in one, each step that changes
        // the hierarchy in its own, the save in the last (a run that is not sliced drains them in
        // one call). Stopped on the way, the variant is closed unsaved and the result says so.
        static IEnumerator<float> ModelHierarchySteps(PrepareTarget target, IReadOnlyList<IPrepareStep> steps,
            List<PrepareStepResult> plans, List<PrepareStepResult> done, Action<PrepareResult> over)
        {
            bool told = false;
            void Over(PrepareResult result) { told = true; over(result); }
            try
            {
                yield return 1f;
                using var output = OpenOutput(target, steps);
                var context = ModelContext(target, output);
                var rest = steps.Where(s => !(s is IImporterStep)).ToList();
                var waited = rest.Where(s => plans.Any(p => p.Step == s && p.Deferred != null)).ToList();
                var rechecked = Pass(context, waited, false);
                string blocked = Refusal(rechecked);
                done.AddRange(rechecked);
                if (blocked != null)
                {
                    done.AddRange(rest.Except(waited).Select(s => new PrepareStepResult(s, "not applied: " + blocked, new PrepareReport(target.Display))));
                    Over(NotSaved(new PrepareResult(target, Ordered(steps, done), true), $"the model's importer was changed, but {blocked}"));
                    yield break;
                }
                var hierarchy = new List<PrepareStepResult>();
                foreach (var step in rest.Except(waited))
                {
                    yield return 1f;
                    // Kept out of done until the result: a stop before the save leaves these unsaved.
                    hierarchy.AddRange(Pass(context, new[] { step }, true));
                }
                var result = new PrepareResult(target, Ordered(steps, done.Concat(hierarchy).ToList()), true);
                if (output == null || !HasChanges(hierarchy)) { Over(result); yield break; }
                yield return 1f;
                if (output.Save(out string error)) { Over(result); yield break; }
                string imported = HasChanges(done.Except(rechecked)) ? "the model's importer was changed, but " : "";
                Over(NotSaved(result, $"{imported}the prefab variant could not be saved: {error}; apply again to finish"));
            }
            finally
            {
                if (!told) over(Stopped(target, steps, done));
            }
        }

        // A prefab: planned on its contents; the steps that change the model it is made from (its file, its importer)
        // apply while the contents are closed, since the model is reimported; then the contents are opened again on
        // the result for the checks that waited and the steps that change the hierarchy, and saved when those did.
        static IEnumerator<float> RunPrefab(PrepareTarget target, IReadOnlyList<IPrepareStep> steps, bool apply, bool sliced, Action<PrepareResult> over)
        {
            var plans = InContents(target, context => Defer(Pass(context, steps, false)));
            string refused = apply ? Refusal(plans) : null;
            if (!apply || refused != null || !HasChanges(plans))
            {
                over(new PrepareResult(target, plans, apply && refused == null, refused));
                yield break;
            }

            var done = new List<PrepareStepResult>();
            var closed = new PrepareContext(target, null, false, "the prefab's contents are closed while its model is changed");
            using (var pass = ImporterPass(closed, steps, sliced, done, over))
                while (pass.MoveNext()) yield return pass.Current;
            using (var rest = PrefabHierarchySteps(target, steps, plans, done, over))
                while (rest.MoveNext()) yield return rest.Current;
        }

        // RunPrefab's second half in steps: the contents opened and the checks that waited in one,
        // each step that changes the hierarchy in its own, the save in the last; the contents
        // are unloaded however it ends, unsaved when it was stopped on the way.
        static IEnumerator<float> PrefabHierarchySteps(PrepareTarget target, IReadOnlyList<IPrepareStep> steps,
            List<PrepareStepResult> plans, List<PrepareStepResult> done, Action<PrepareResult> over)
        {
            bool told = false;
            void Over(PrepareResult result) { told = true; over(result); }
            GameObject root = null;
            try
            {
                yield return 1f;
                root = OpenContents(target);
                var context = new PrepareContext(target, root, false);
                var rest = steps.Where(s => !(s is IImporterStep)).ToList();
                var waited = rest.Where(s => plans.Any(p => p.Step == s && p.Deferred != null)).ToList();
                var rechecked = Pass(context, waited, false);
                done.AddRange(rechecked);
                string blocked = Refusal(rechecked);
                if (blocked != null)
                {
                    done.AddRange(rest.Except(waited).Select(s => new PrepareStepResult(s, "not applied: " + blocked, new PrepareReport(target.Display))));
                    string changed = HasChanges(done) ? "the model was changed, but " : "";
                    Over(NotSaved(new PrepareResult(target, Ordered(steps, done), true), changed + blocked));
                    yield break;
                }
                var hierarchy = new List<PrepareStepResult>();
                foreach (var step in rest.Except(waited))
                {
                    yield return 1f;
                    // Kept out of done until the result: a stop before the save leaves these unsaved.
                    hierarchy.AddRange(Pass(context, new[] { step }, true));
                }
                var result = new PrepareResult(target, Ordered(steps, done.Concat(hierarchy).ToList()), true);
                if (!HasChanges(hierarchy)) { Over(result); yield break; }
                yield return 1f;
                PrefabUtility.SaveAsPrefabAsset(context.Root, target.AssetPath, out bool saved);
                Over(saved ? result : NotSaved(result, "Unity refused to save the prefab"));
            }
            finally
            {
                if (root != null) PrefabUtility.UnloadPrefabContents(root);
                if (!told) over(Stopped(target, steps, done));
            }
        }

        // A prefab's contents, opened for its plan and for its steps after the model's.
        static GameObject OpenContents(PrepareTarget target) => PrefabUtility.LoadPrefabContents(target.AssetPath);

        static T InContents<T>(PrepareTarget target, Func<PrepareContext, T> body)
        {
            var root = OpenContents(target);
            try { return body(new PrepareContext(target, root, false)); }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        static List<PrepareStepResult> Ordered(IReadOnlyList<IPrepareStep> steps, List<PrepareStepResult> results)
            => steps.Select(s => results.First(r => r.Step == s)).ToList();

        // When an importer step will change the model, a check's plan describes the model before
        // the reimport: its errors wait for the check on the reimported model.
        static List<PrepareStepResult> Defer(List<PrepareStepResult> plans)
        {
            var importers = plans.Where(p => p.Step is IImporterStep && p.Report.Count(PrepareLevel.Changed) > 0).Select(p => p.Step.Name).ToList();
            if (importers.Count == 0) return plans;
            string deferred = $"checked again once {string.Join(" and ", importers)} {(importers.Count > 1 ? "have" : "has")} reimported the model";
            return plans.Select(p => p.Step is ICheckStep && p.Skipped == null ? new PrepareStepResult(p.Step, null, p.Report, deferred) : p).ToList();
        }

        static PrefabOutput OpenOutput(PrepareTarget target, IReadOnlyList<IPrepareStep> steps)
            => steps.OfType<PrefabStep>().Any() ? PrefabOutput.Open(target.AssetPath, PrefabStep.VariantPath(target.AssetPath)) : null;

        static PrepareContext ModelContext(PrepareTarget target, PrefabOutput output)
            => output != null
                ? new PrepareContext(target, output.Root, false, output.Refusal, output)
                : new PrepareContext(target, null, false,
                    "a model's own hierarchy cannot be changed: turn on the recipe's Prefab step, or prepare a prefab or scene object made from it");

        // The hierarchy's changes were made in memory but not written (a model's importer
        // changes, made before, stay: the reason says so, and a second Apply finds them done).
        static PrepareResult NotSaved(PrepareResult result, string why)
            => new PrepareResult(result.Target, result.Steps.ToList(), false, why);

        // A scene object: a step that changes its model's file (Fix) applies first, the
        // checks that waited for the reimport check again, and an error then stops the rest.
        static IEnumerator<float> RunSteps(PrepareContext context, IReadOnlyList<IPrepareStep> steps, bool apply, bool sliced, Action<PrepareResult> over)
        {
            var plans = Defer(Pass(context, steps, false));
            string refused = apply ? Refusal(plans) : null;
            if (!apply || refused != null || !HasChanges(plans))
            {
                over(new PrepareResult(context.Target, plans, apply && refused == null, refused));
                yield break;
            }

            var done = new List<PrepareStepResult>();
            using (var pass = ImporterPass(context, steps, sliced, done, over))
                while (pass.MoveNext()) yield return pass.Current;
            var rest = steps.Where(s => !(s is IImporterStep)).ToList();
            var waited = rest.Where(s => plans.Any(p => p.Step == s && p.Deferred != null)).ToList();
            var rechecked = Pass(context, waited, false);
            done.AddRange(rechecked);
            string blocked = Refusal(rechecked);
            if (blocked != null)
            {
                done.AddRange(rest.Except(waited).Select(s => new PrepareStepResult(s, "not applied: " + blocked, new PrepareReport(context.Target.Display))));
                // A fix that was not written changed nothing: only the refusal is reported then.
                string changed = HasChanges(done) ? "the model's file was changed, but " : "";
                over(NotSaved(new PrepareResult(context.Target, Ordered(steps, done), true), changed + blocked));
                yield break;
            }
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName($"Prepare {context.Target.Name}");
            try { done.AddRange(Pass(context, rest.Except(waited).ToList(), true)); }
            finally { Undo.CollapseUndoOperations(group); }
            over(new PrepareResult(context.Target, Ordered(steps, done), true));
        }

        // The steps that change the model itself, applied into done. Stopped before the end (Cancel in a sliced
        // run, an error), the run is reported as far as it came: the steps reached with what they did, the rest not applied.
        static IEnumerator<float> ImporterPass(PrepareContext context, IReadOnlyList<IPrepareStep> steps, bool sliced,
            List<PrepareStepResult> done, Action<PrepareResult> over)
        {
            bool passed = false;
            try
            {
                using (var pass = Applying(context, steps.Where(s => s is IImporterStep).ToList(), sliced, done))
                    while (pass.MoveNext()) yield return pass.Current;
                passed = true;
            }
            finally
            {
                if (!passed) over(Stopped(context.Target, steps, done));
            }
        }

        const string StoppedEarly = "the run was stopped before its end";

        static PrepareResult Stopped(PrepareTarget target, IReadOnlyList<IPrepareStep> steps, List<PrepareStepResult> done)
        {
            var results = steps.Select(s => done.FirstOrDefault(r => r.Step == s)
                ?? new PrepareStepResult(s, "not applied: " + StoppedEarly, new PrepareReport(target.Display))).ToList();
            string changed = HasChanges(done) ? "; what the steps before changed in the model stays" : "";
            return NotSaved(new PrepareResult(target, results, true), StoppedEarly + changed);
        }

        // Each step applied, one with its change in steps (ISlicedImporterStep) in them when the run is sliced. A
        // step that is stopped on the way still gives its report; the importers the steps changed are imported
        // once at the end, also then: a setting changed and not imported would stand in no file.
        static IEnumerator<float> Applying(PrepareContext context, IReadOnlyList<IPrepareStep> steps, bool sliced, List<PrepareStepResult> results)
        {
            try
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    var step = steps[i];
                    var report = new PrepareReport(context.Target.Display);
                    string skipped = step.SkipReason(context);
                    try
                    {
                        if (skipped != null) continue;
                        if (sliced && step is ISlicedImporterStep inSteps)
                        {
                            using var run = inSteps.ApplySteps(context, report);
                            while (run.MoveNext()) yield return (i + Mathf.Clamp01(run.Current)) / steps.Count;
                        }
                        else step.Apply(context, report);
                    }
                    finally { results.Add(new PrepareStepResult(step, skipped, report)); }
                    if (sliced) yield return (i + 1f) / steps.Count;
                }
            }
            finally { context.ImportPending(); }
        }

        // An Error line in any plan blocks Apply.
        static string Refusal(IEnumerable<PrepareStepResult> plans)
        {
            var errors = plans.Where(p => p.BlocksApply).Select(p => p.Step.Name).ToList();
            return errors.Count > 0 ? $"{string.Join(", ", errors)} reported errors; fix them and apply again" : null;
        }

        static bool HasChanges(IEnumerable<PrepareStepResult> results) => results.Any(r => r.Report.Count(PrepareLevel.Changed) > 0);

        static List<PrepareStepResult> Pass(PrepareContext context, IReadOnlyList<IPrepareStep> steps, bool apply)
        {
            var results = new List<PrepareStepResult>(steps.Count);
            foreach (var step in steps)
            {
                var report = new PrepareReport(context.Target.Display);
                string skipped = step.SkipReason(context);
                if (skipped == null)
                {
                    if (apply) step.Apply(context, report);
                    else step.Plan(context, report);
                }
                results.Add(new PrepareStepResult(step, skipped, report));
            }
            // Preset and Materials both change the importer: one import for the two.
            if (apply) context.ImportPending();
            return results;
        }

        // ── Menu (the Prepare tab runs the same chains with the result shown) ──

        [MenuItem(MenuRoot + "Preview", true)]
        [MenuItem(MenuRoot + "Apply", true)]
        static bool HasSelection() => PrepareTarget.FromSelection().Count > 0;

        [MenuItem(MenuRoot + "Preview", false, 21)]
        static void PreviewSelection() => StartSelection(false);

        [MenuItem(MenuRoot + "Apply", false, 22)]
        static void ApplySelection() => StartSelection(true);

        // The selection as it is now, each target through its recipe's chain, as a job: the menu's call returns at
        // once, and a step that takes time (a file read, the Collision step's making) holds the editor no more than
        // it does from the tab. Each result is logged as its target's turn ends, the run in a line at its end.
        static void StartSelection(bool apply)
        {
            var targets = PrepareTarget.FromSelection().Select(target => (target, Chain(target))).ToList();
            string what = apply ? "Apply" : "Preview";
            PrepareJob.Start(apply ? PrepareJob.ApplyTitle : PrepareJob.PreviewTitle, targets, apply,
                (outcome, results) => LogRun($"{what} from the menu", targets.Count, outcome, results, !apply));
        }

        /// <summary>
        /// A job's run in a line, for a run with no tab to show it: how it ended, how many of its targets it reached
        /// and what came of them. Nothing for one target prepared to its end: its result is the line.
        /// </summary>
        internal static void LogRun(string what, int asked, UiJobOutcome outcome, IReadOnlyList<PrepareResult> results, bool preview)
        {
            if (outcome == UiJobOutcome.Done && asked <= 1) return;
            string line = RunLine(what, asked, outcome, results, preview);
            if (outcome == UiJobOutcome.Done) UvtLog.Info(line);
            else UvtLog.Warn(line);
        }

        /// <summary>"[Prepare] Apply from the menu, cancelled: 2 of 5 targets, 1 with changes, 0 not applied; the rest were not reached".</summary>
        internal static string RunLine(string what, int asked, UiJobOutcome outcome, IReadOnlyList<PrepareResult> results, bool preview)
        {
            string ended = outcome == UiJobOutcome.Done ? "" : outcome == UiJobOutcome.Cancelled ? ", cancelled" : ", stopped by an error";
            int stopped = results.Count(r => r.Refused != null || (preview && r.BlocksApply));
            string reached = results.Count >= asked ? MeshValidation.Plural(asked, "target", "targets")
                : $"{results.Count} of {MeshValidation.Plural(asked, "target", "targets")}";
            string rest = results.Count >= asked ? ""
                : outcome == UiJobOutcome.Done ? "; the rest gave no result (see the lines above)" : "; the rest were not reached";
            return $"[{Tag}] {what}{ended}: {reached}, {results.Count(r => r.Changes)} with changes, "
                + $"{stopped} {(preview ? "blocked" : "not applied")}{rest}";
        }
    }
}
