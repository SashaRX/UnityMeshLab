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
// the Prepare tab, the menu, Run on First Import, through PrepareJob). In steps, an importer step that
// has its change in steps (ISlicedImporterStep: Fix, Collision) makes it so, the editor drawing
// meanwhile; the plans before the importer steps and the hierarchy's steps after them are a step
// each. Stopped on the way (Cancel), the run is reported as far as it came: what a step changed
// in the model stays.
//
// Tools ▸ Mesh Lab ▸ Prepare ▸ Preview / Apply run each selected target's chain (its recipe's,
// PrepareRecipe) as a job, the progress and Cancel in the editor's Background Tasks and in the
// Mesh Lab window's strip, each result in the log; the Prepare tab (PrepareTool) runs the same
// with its result shown. Apply looks first and asks, as the tab does, before an FBX is replaced
// (PrepareWrites.Agreed).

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
        internal PrepareStepResult(IPrepareStep step, string skipped, PrepareReport report, string deferred = null, bool made = false)
        {
            Step = step; Skipped = skipped; Report = report; Deferred = deferred; Made = made;
        }

        internal IPrepareStep Step { get; }

        /// <summary>Why the step did not act on the target, or null.</summary>
        internal string Skipped { get; }

        internal PrepareReport Report { get; }

        /// <summary>Why a check's errors do not block Apply yet (it checks again once the model is reimported), or null.</summary>
        internal string Deferred { get; }

        /// <summary>Whether the report's changes stand: made and saved. False for a plan, and for what an Apply did not save.</summary>
        internal bool Made { get; }

        /// <summary>Whether the step reports a change, made or planned.</summary>
        internal bool Changes => Report.Count(PrepareLevel.Changed) > 0;

        /// <summary>Whether the step reports a change that was not made: a preview's, or an Apply's that was stopped.</summary>
        internal bool WouldChange => Changes && !Made;

        /// <summary>Whether the step's report blocks Apply: an Error that is not deferred.</summary>
        internal bool BlocksApply => Deferred == null && Report.BlocksApply;

        internal string Summary
        {
            get
            {
                if (Skipped != null) return Skipped.StartsWith(PrepareRunner.NotAppliedWord, StringComparison.Ordinal) ? Skipped : $"skipped: {Skipped}";
                string summary = Report.Level == PrepareLevel.Unchanged ? Step is ICheckStep ? "passed" : "nothing to change" : Report.Summary(Made);
                return Deferred != null && Report.Level == PrepareLevel.Error ? $"{summary} ({Deferred})" : summary;
            }
        }

        /// <summary>This result with its changes told as not made: the edit was not saved.</summary>
        internal PrepareStepResult NotMade() => new PrepareStepResult(Step, Skipped, Report, Deferred);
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

        /// <summary>Why Apply did not go through, or null. What was changed before it stopped stays (<see cref="PartlyApplied"/>).</summary>
        internal string Refused { get; }

        /// <summary>The target of a run that was stopped before its turn: nothing was looked at.</summary>
        internal static PrepareResult NotReached(PrepareTarget target, PrepareChain chain)
            => new PrepareResult(target, chain.Steps.Select(s => new PrepareStepResult(s, NotReachedWord, new PrepareReport(target.Display))).ToList(), false)
                { Reached = false }.From(chain);

        const string NotReachedWord = "not reached";

        /// <summary>False for a target the run was stopped before.</summary>
        internal bool Reached { get; private set; } = true;

        /// <summary>Whether no recipe takes the target: every step was left out for it.</summary>
        internal bool NoRecipe { get; private set; }

        /// <summary>Whether the run only checked (Validate Models): it has no change to make or to leave out.</summary>
        internal bool OnlyChecks => Steps.Count > 0 && Steps.All(s => s.Step is ICheckStep);

        /// <summary>Whether a change was made and stands.</summary>
        internal bool ChangesMade => Steps.Any(s => s.Changes && s.Made);

        /// <summary>An Apply that stopped after some of its steps had changed the model.</summary>
        internal bool PartlyApplied => Refused != null && ChangesMade;

        /// <summary>The recipe the steps are from and why (<see cref="PrepareChain.Match"/>); null when the steps were given.</summary>
        internal string Recipe { get; private set; }

        /// <summary>This result, from the steps of <paramref name="chain"/>.</summary>
        internal PrepareResult From(PrepareChain chain)
        {
            Recipe = chain.Match;
            NoRecipe = chain.Recipe == null && chain.Steps.Count > 0 && chain.Steps.All(s => s is SkippedStep);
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
                    .Select(l => l.level == PrepareLevel.Error && cures.Any(c => PrepareCures.Fixes(c, l)) ? PrepareLevel.Warning : l.level)
                    .DefaultIfEmpty(PrepareLevel.Unchanged).Max());
            }
        }

        internal bool BlocksApply => Steps.Any(s => s.BlocksApply);

        /// <summary>Whether any step reports a change (made, or to make in a preview).</summary>
        internal bool Changes => Steps.Any(s => s.Changes);

        public override string ToString()
        {
            var text = new StringBuilder($"{Target.Display}: {State()}");
            if (Recipe != null) text.Append($"\n  {Recipe}");
            foreach (var step in Steps)
            {
                text.Append($"\n  {step.Step.Name}: {step.Summary}");
                foreach (var line in step.Report.Lines.OrderByDescending(l => l.level))
                    text.Append($"\n    {PrepareReport.Word(line.level, step.Made)}: {line.subject} — {line.check}: {line.message}")
                        .Append(string.Concat(line.details.Select(d => "\n      " + d)));
            }
            return text.ToString();
        }

        /// <summary>
        /// What came of the target in a few words: "applied", "would change", "not applied, nothing was changed: " and why,
        /// "partly applied: " and what was changed before it stopped.
        /// </summary>
        internal string State()
        {
            if (!Reached) return NotReachedWord;
            if (NoRecipe) return "nothing done: no recipe";
            if (Refused != null) return PartlyApplied ? "partly applied: " + Refused : "not applied, nothing was changed: " + Refused;
            if (Applied) return Changes ? "applied" : "already prepared, nothing to change";
            if (OnlyChecks) return BlocksApply ? "errors found: they stop Apply" : Level == PrepareLevel.Warning ? "passed, with warnings" : "passed";
            if (BlocksApply) return "preview: errors would stop Apply";
            return Changes ? "preview: would change" : "preview: nothing to change";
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

        /// <summary>What the reason of a step that an Apply did not come to begins with.</summary>
        internal const string NotAppliedWord = "not applied";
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
        internal static PrepareResult Apply(PrepareTarget target, PrepareChain chain) => Noted(Run(target, chain.Steps, true).From(chain));

        /// <summary>
        /// <see cref="Apply(PrepareTarget, PrepareChain)"/> in the steps of a job's sliced stage, each yielding the run's
        /// progress from 0 to 1. <paramref name="over"/> hears the result: the run's, or, when the steps are stopped
        /// on the way (Cancel, an error), the run as far as it came, not applied.
        /// </summary>
        internal static IEnumerator<float> ApplySteps(PrepareTarget target, PrepareChain chain, Action<PrepareResult> over)
            => Running(target, chain.Steps, true, true, result => over(Noted(result.From(chain))));

        // The parts an Apply added to the FBX are noted: a later export over the file is looked at for them.
        static PrepareResult Noted(PrepareResult result)
        {
            PreparedModels.Applied(result);
            return result;
        }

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
                plans = Defer(Pass(ModelContext(target, steps, output), steps, false));
            string refused = apply ? Refusal(plans) : null;
            if (!apply || refused != null || !HasChanges(plans))
            {
                over(new PrepareResult(target, plans, apply && refused == null, refused));
                yield break;
            }

            var done = new List<PrepareStepResult>();
            using (var pass = ImporterPass(ModelContext(target, steps, null), steps, sliced, done, over))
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
                var context = ModelContext(target, steps, output);
                var rest = steps.Where(s => !(s is IImporterStep)).ToList();
                var waited = rest.Where(s => plans.Any(p => p.Step == s && p.Deferred != null)).ToList();
                var rechecked = Pass(context, waited, false);
                string blocked = Refusal(rechecked, again: true);
                if (blocked != null)
                {
                    string stopped = StoppedAfter(target, steps, done, blocked);
                    done.AddRange(rechecked);
                    done.AddRange(rest.Except(waited).Select(s => LeftOut(target, s, blocked)));
                    Over(NotSaved(new PrepareResult(target, Ordered(steps, done), true), stopped));
                    yield break;
                }
                done.AddRange(rechecked);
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
                Over(NotSaved(new PrepareResult(target, Ordered(steps, done.Concat(Unsaved(hierarchy)).ToList()), true),
                    StoppedAfter(target, steps, done, $"The prefab could not be saved: {error}; apply again to finish")));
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
                string blocked = Refusal(rechecked, again: true);
                if (blocked != null)
                {
                    string stopped = StoppedAfter(target, steps, done, blocked);
                    done.AddRange(rechecked);
                    done.AddRange(rest.Except(waited).Select(s => LeftOut(target, s, blocked)));
                    Over(NotSaved(new PrepareResult(target, Ordered(steps, done), true), stopped));
                    yield break;
                }
                done.AddRange(rechecked);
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
                Over(saved ? result : NotSaved(new PrepareResult(target, Ordered(steps, done.Concat(Unsaved(hierarchy)).ToList()), true),
                    StoppedAfter(target, steps, done, "Unity refused to save the prefab")));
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

        // When an importer step will change the model, a check's plan describes the model before the reimport: it is
        // checked again after it. Its errors wait for that only while a planned step may cure each of them
        // (PrepareCures); one that nothing will take away stops Apply now, before the model's file is written.
        static List<PrepareStepResult> Defer(List<PrepareStepResult> plans)
        {
            var changing = plans.Where(p => p.Step is IImporterStep && p.Changes).ToList();
            if (changing.Count == 0) return plans;
            string deferred = $"checked again once {string.Join(" and ", changing.Select(p => p.Step.Name))} {(changing.Count > 1 ? "have" : "has")} reimported the model";
            return plans.Select(p => p.Step is ICheckStep && p.Skipped == null && PrepareCures.All(p.Report, changing)
                ? new PrepareStepResult(p.Step, null, p.Report, deferred) : p).ToList();
        }

        // A step an Apply did not come to, with why.
        static PrepareStepResult LeftOut(PrepareTarget target, IPrepareStep step, string why)
            => new PrepareStepResult(step, $"{NotAppliedWord}: {why}", new PrepareReport(target.Display));

        static IEnumerable<PrepareStepResult> Unsaved(IEnumerable<PrepareStepResult> results) => results.Select(r => r.NotMade());

        // Why a run stopped once some steps had changed the model: what was changed (it stays), what was not made, then why.
        static string StoppedAfter(PrepareTarget target, IReadOnlyList<IPrepareStep> steps, IEnumerable<PrepareStepResult> done, string why)
        {
            string changed = PrepareWrites.ModelParts(done);
            if (changed == null) return why;
            string left = "";
            if (target.Kind == PrepareTargetKind.SceneObject) left = ", the object was not";
            else if (target.Kind == PrepareTargetKind.PrefabAsset) left = ", the prefab was not";
            else if (steps.OfType<PrefabStep>().Any()) left = ", the prefab was not made";
            return $"{changed}{left}. {why}";
        }

        static PrefabOutput OpenOutput(PrepareTarget target, IReadOnlyList<IPrepareStep> steps)
            => steps.OfType<PrefabStep>().Any() ? PrefabOutput.Open(target.AssetPath, PrefabStep.VariantPath(target.AssetPath)) : null;

        static PrepareContext ModelContext(PrepareTarget target, IReadOnlyList<IPrepareStep> steps, PrefabOutput output)
            => output != null
                ? new PrepareContext(target, output.Root, false, output.Refusal, output)
                : new PrepareContext(target, null, false, NeedsPrefab(steps));

        // An FBX's objects are changed in its prefab: without the Prefab step there is none, and the reason is that step's own.
        static string NeedsPrefab(IReadOnlyList<IPrepareStep> steps)
        {
            string off = steps.OfType<SkippedStep>().FirstOrDefault(s => s.Name == PrefabStep.StepName)?.Reason;
            return off != null
                ? $"an FBX keeps its colliders in its prefab, and the Prefab step is {off}"
                : "an FBX keeps its colliders in its prefab, and this run has no Prefab step";
        }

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
            string blocked = Refusal(rechecked, again: true);
            if (blocked != null)
            {
                // A fix that was not written changed nothing: only the refusal is reported then.
                string stopped = StoppedAfter(context.Target, steps, done, blocked);
                done.AddRange(rechecked);
                done.AddRange(rest.Except(waited).Select(s => LeftOut(context.Target, s, blocked)));
                over(NotSaved(new PrepareResult(context.Target, Ordered(steps, done), true), stopped));
                yield break;
            }
            done.AddRange(rechecked);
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
            var results = steps.Select(s => done.FirstOrDefault(r => r.Step == s) ?? LeftOut(target, s, StoppedEarly)).ToList();
            string changed = HasChanges(done) ? "; what the steps before it changed in the model stays" : "";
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
                    finally { results.Add(new PrepareStepResult(step, skipped, report, made: true)); }
                    if (sliced) yield return (i + 1f) / steps.Count;
                }
            }
            finally { context.ImportPending(); }
        }

        // An Error line in any plan blocks Apply. The checks are named: which errors those are is the first question.
        static string Refusal(IEnumerable<PrepareStepResult> plans, bool again = false)
        {
            var errors = plans.Where(p => p.BlocksApply).Select(p =>
            {
                var checks = p.Report.Lines.Where(l => l.level == PrepareLevel.Error).Select(l => l.check).Distinct().ToList();
                return $"{p.Step.Name} {(again ? "still has" : "found")} errors ({string.Join(", ", checks)})";
            }).ToList();
            return errors.Count > 0 ? $"{string.Join(", ", errors)}; fix them and apply again" : null;
        }

        static bool HasChanges(IEnumerable<PrepareStepResult> results) => results.Any(r => r.Changes);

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
                results.Add(new PrepareStepResult(step, skipped, report, made: apply));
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
        static void PreviewSelection()
        {
            var targets = Selected();
            PrepareJob.Start(PrepareJob.PreviewTitle, targets, false, (outcome, results) => LogRun(PreviewFromMenu, targets.Count, outcome, results, true));
        }

        // Looked at first, as the tab does it: the files an Apply would replace are asked for by name before the first is written.
        [MenuItem(MenuRoot + "Apply", false, 22)]
        static void ApplySelection()
        {
            var targets = Selected();
            var stamp = new PrepareRunStamp(targets);
            PrepareJob.Start(PrepareJob.PreviewTitle, targets, false, (outcome, plans) =>
            {
                if (outcome == UiJobOutcome.Done) UiLater.Run(() => ApplyPlanned(targets, plans, stamp));
                else LogRun(ApplyFromMenu, targets.Count, outcome, plans, true);
            }, log: false);
        }

        const string PreviewFromMenu = "Preview from the menu", ApplyFromMenu = "Apply from the menu";

        // The selection as it is now, each target with its recipe's chain. A menu item runs it as a job: its call returns at
        // once, and a step that takes time (a file read, the Collision step's making) holds the editor no more than it does
        // from the tab. Each result is logged as its target's turn ends, the run in a line at its end.
        static List<(PrepareTarget target, PrepareChain chain)> Selected() => PrepareTarget.FromSelection().Select(target => (target, Chain(target))).ToList();

        // What was planned, applied once the FBX files it replaces are agreed to. A target whose look failed has no plan:
        // the error is logged, and nothing of it is applied unasked.
        static void ApplyPlanned(List<(PrepareTarget target, PrepareChain chain)> targets, IReadOnlyList<PrepareResult> plans, PrepareRunStamp stamp)
        {
            string changed = stamp.Changed();
            if (changed != null)
            {
                UvtLog.Warn($"[{Tag}] {ApplyFromMenu}: nothing was applied, {changed} while Prepare looked at the models. Choose Apply again.");
                return;
            }
            var agreed = PrepareWrites.Of(plans).Agreed(targets.Where(t => plans.Any(plan => plan.Target == t.target)).ToList());
            if (agreed.Count == 0)
            {
                UvtLog.Info($"[{Tag}] {ApplyFromMenu}: nothing was applied.");
                return;
            }
            PrepareJob.Start(PrepareJob.ApplyTitle, agreed, true, (outcome, results) => LogRun(ApplyFromMenu, agreed.Count, outcome, results, false));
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

        /// <summary>"[Prepare] Apply from the menu, cancelled: 2 of 5 models done, 3 not reached, 1 changed, 1 not applied."</summary>
        internal static string RunLine(string what, int asked, UiJobOutcome outcome, IReadOnlyList<PrepareResult> results, bool preview)
            => $"[{Tag}] {PrepareSummary.Headline(what, asked, outcome, results, preview)}"
                + (outcome == UiJobOutcome.Done && results.Count < asked ? " See the lines above for the rest." : "");
    }
}
