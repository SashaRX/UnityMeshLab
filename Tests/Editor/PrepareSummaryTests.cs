// PrepareSummaryTests.cs — a run over several targets as one table: a column per step some target took, in the
// chain's order; each cell what the step came to; the whole target an error when it was not applied; the rows ordered
// by a column; the table as CSV; and the batch's -prepareTable argument.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class PrepareSummaryTests
    {
        // A step that reports what it is told for each target, by the target's name.
        sealed class Says : IPrepareStep
        {
            readonly Dictionary<string, PrepareLevel> levels;
            internal Says(string name, Dictionary<string, PrepareLevel> levels) { Name = name; this.levels = levels; }
            public string Name { get; }
            public string Purpose => "a test's";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report)
            {
                if (levels.TryGetValue(context.Target.Name, out var level))
                    report.Add(level, context.Target.Name, Name, $"{Name}, {level}");
            }
            public void Apply(PrepareContext context, PrepareReport report) => Plan(context, report);
        }

        readonly List<GameObject> owned = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
        }

        PrepareResult Run(string name, params IPrepareStep[] steps) => PrepareRunner.Preview(Target(name), steps);

        PrepareTarget Target(string name)
        {
            var root = new GameObject(name);
            owned.Add(root);
            return PrepareTarget.ForSceneObject(root);
        }

        static Says Step(string name, string target, PrepareLevel level) => new Says(name, new Dictionary<string, PrepareLevel> { [target] = level });

        List<PrepareResult> TwoTargets()
        {
            var fix = new Says("Fix", new Dictionary<string, PrepareLevel> { ["SM_Bench"] = PrepareLevel.Changed });
            var lod = new Says("LOD", new Dictionary<string, PrepareLevel> { ["SM_Crate"] = PrepareLevel.Warning });
            var off = new SkippedStep(new Says("Collision", new Dictionary<string, PrepareLevel>()), "off in the recipe");
            return new List<PrepareResult> { Run("SM_Bench", fix, off, lod), Run("SM_Crate", fix, off, lod) };
        }

        [Test]
        public void TheTable_HasAColumnPerStepTaken_AndACellPerTarget()
        {
            var summary = PrepareSummary.Of(TwoTargets());

            CollectionAssert.AreEqual(new[] { "Fix", "LOD" }, summary.steps, "a step every target left out has no column");
            Assert.AreEqual(2, summary.rows.Count);
            var bench = summary.rows[0];
            Assert.AreEqual("SM_Bench", bench.Name);
            CollectionAssert.AreEqual(new[] { PrepareSummary.Cell.WouldChange, PrepareSummary.Cell.Unchanged }, bench.cells, "a preview changed nothing");
            Assert.AreEqual(PrepareSummary.Cell.WouldChange, bench.overall);
            var crate = summary.rows[1];
            CollectionAssert.AreEqual(new[] { PrepareSummary.Cell.Unchanged, PrepareSummary.Cell.Warning }, crate.cells);
            Assert.AreEqual(PrepareSummary.Cell.Warning, crate.overall);
            StringAssert.StartsWith("1 warning", crate.words[1], "the step's summary first");
            StringAssert.Contains("Warning: SM_Crate: LOD, Warning", crate.words[1], "then each line of its report");
            Assert.AreEqual(1, summary.Count(PrepareSummary.Cell.Warning));
        }

        [Test]
        public void ATargetNotApplied_IsAnErrorAsAWhole()
        {
            var blocks = new Says("Validate", new Dictionary<string, PrepareLevel> { ["SM_Bad"] = PrepareLevel.Error });
            var root = new GameObject("SM_Bad");
            owned.Add(root);
            var applied = PrepareRunner.Apply(PrepareTarget.ForSceneObject(root), new IPrepareStep[] { blocks });

            var summary = PrepareSummary.Of(new[] { applied });

            Assert.IsNotNull(applied.Refused, applied.ToString());
            Assert.AreEqual(PrepareSummary.Cell.Error, summary.rows.Single().overall);
            Assert.AreEqual(PrepareSummary.Cell.Error, summary.rows.Single().cells.Single());
        }

        // A step that changes the model's file and plans the fix of one check on one mesh.
        sealed class Fixes : IImporterStep
        {
            readonly string subject, check;
            internal Fixes(string subject, string check) { this.subject = subject; this.check = check; }
            public string Name => FixStep.StepName;
            public string Purpose => "a test's";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report) => report.Add(PrepareLevel.Changed, subject, check, "clamped");
            public void Apply(PrepareContext context, PrepareReport report) => Plan(context, report);
        }

        sealed class Finds : ICheckStep
        {
            readonly string subject, check;
            internal Finds(string subject, string check) { this.subject = subject; this.check = check; }
            public string Name => ValidateStep.StepName;
            public string Purpose => "a test's";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report) => report.Add(PrepareLevel.Error, subject, check, "outside");
            public void Apply(PrepareContext context, PrepareReport report) => Plan(context, report);
        }

        [Test]
        public void AnErrorAStepOfTheRunMayCure_IsAWarningInTheTable_AsTheHeadlineCountsIt()
        {
            var fix = new Fixes("'Seat'", ModelRequirements.LightmapUvCheck);
            var cured = Run("SM_Bench", new Finds("'Seat'", ModelRequirements.LightmapUvCheck), fix);
            var stops = Run("SM_Bad", new Finds("'Seat'", ModelRequirements.UnitsCheck), fix);

            var summary = PrepareSummary.Of(new[] { cured, stops });

            Assert.AreEqual(PrepareSummary.Cell.Warning, summary.rows[0].overall, "Apply goes on with it");
            CollectionAssert.AreEqual(new[] { PrepareSummary.Cell.Warning, PrepareSummary.Cell.WouldChange }, summary.rows[0].cells);
            StringAssert.Contains("Error: 'Seat'", summary.rows[0].words[0], "what was found reads as it is");
            Assert.AreEqual(PrepareSummary.Cell.Error, summary.rows[1].overall, "nothing in the run cures it");
            Assert.AreEqual(PrepareSummary.Cell.Error, summary.rows[1].cells[0]);
            Assert.AreEqual("Preview: 2 scene objects, 1 would change, 1 would be stopped by errors. Nothing has been changed.",
                PrepareSummary.Headline("Preview", 2, UiJobOutcome.Done, new[] { cured, stops }, true));
        }

        [Test]
        public void Rows_AreComparedByAColumn()
        {
            var summary = PrepareSummary.Of(TwoTargets());
            var bench = summary.rows[0];
            var crate = summary.rows[1];

            Assert.Less(PrepareSummary.Compare(bench, crate, PrepareSummary.NameColumn), 0, "by name");
            Assert.Less(PrepareSummary.Compare(bench, crate, PrepareSummary.ResultColumn), 0, "a change before a warning");
            Assert.Greater(PrepareSummary.Compare(bench, crate, 0), 0, "Fix: a change after nothing to do");
            Assert.Less(PrepareSummary.Compare(bench, crate, 1), 0, "LOD: nothing to do before a warning");
        }

        [Test]
        public void TheCsv_HasARowPerTarget_AndEachStepsWordAndDetails()
        {
            var csv = PrepareSummary.Of(TwoTargets()).Csv().TrimEnd('\n').Split('\n');

            Assert.AreEqual(3, csv.Length);
            Assert.AreEqual("Target,Path,Recipe,Result,Fix,Fix details,LOD,LOD details", csv[0]);
            StringAssert.StartsWith("SM_Bench,", csv[1]);
            StringAssert.Contains(",would change,", csv[1]);
            StringAssert.Contains(",ok,", csv[1]);
            StringAssert.Contains(",warning,", csv[2]);
            StringAssert.Contains("1 warning | Warning: SM_Crate: LOD, Warning", csv[2], "the step's lines beside its cell, on the row's line");
            Assert.AreEqual("", PrepareSummary.Of(new PrepareResult[0]).Csv().Split('\n')[1], "no target: the header alone");
        }

        [Test]
        public void AnApply_SaysChangedWhereAPreviewSaysWouldChange()
        {
            var fix = Step("Fix", "SM_Bench", PrepareLevel.Changed);

            var planned = PrepareRunner.Preview(Target("SM_Bench"), new IPrepareStep[] { fix });
            var made = PrepareRunner.Apply(Target("SM_Bench"), new IPrepareStep[] { fix });

            Assert.AreEqual("would change", PrepareSummary.Of(new[] { planned }).rows.Single().Word);
            StringAssert.Contains("Would change: SM_Bench", planned.ToString());
            Assert.AreEqual("would make 1 change", planned.Steps.Single().Summary);
            Assert.AreEqual("changed", PrepareSummary.Of(new[] { made }).rows.Single().Word);
            StringAssert.Contains("Changed: SM_Bench", made.ToString());
            Assert.AreEqual("1 change made", made.Steps.Single().Summary);
        }

        [Test]
        public void ARefusedApply_TellsItsPlansAsNotDone()
        {
            var blocks = Step("Validate", "SM_Bad", PrepareLevel.Error);
            var fix = Step("Fix", "SM_Bad", PrepareLevel.Changed);

            var refused = PrepareRunner.Apply(Target("SM_Bad"), new IPrepareStep[] { blocks, fix });

            var row = PrepareSummary.Of(new[] { refused }).rows.Single();
            Assert.AreEqual("not applied", row.Word);
            Assert.AreEqual(PrepareSummary.Cell.WouldChange, row.cells[1]);
            StringAssert.StartsWith("not applied, nothing was changed: Validate found errors (Validate)", refused.State());
            Assert.IsFalse(refused.ChangesMade);
            Assert.IsFalse(refused.PartlyApplied);
        }

        [Test]
        public void TheHeadline_CountsWhatCameOfEachModel_AndSaysWhenNothingWasChanged()
        {
            var fix = Step("Fix", "SM_Bench", PrepareLevel.Changed);
            var blocks = Step("Validate", "SM_Bad", PrepareLevel.Error);
            PrepareResult Previewed(string name) => Run(name, blocks, fix);
            PrepareResult Applied(string name) => PrepareRunner.Apply(Target(name), new IPrepareStep[] { blocks, fix });

            Assert.AreEqual("Preview: 3 scene objects, 1 would change, 1 would be stopped by errors, 1 with nothing to change. Nothing has been changed.",
                PrepareSummary.Headline("Preview", 3, UiJobOutcome.Done, new[] { Previewed("SM_Bench"), Previewed("SM_Bad"), Previewed("SM_Crate") }, true));
            Assert.AreEqual("Apply: 3 scene objects, 1 changed, 1 not applied, 1 already prepared.",
                PrepareSummary.Headline("Apply", 3, UiJobOutcome.Done, new[] { Applied("SM_Bench"), Applied("SM_Bad"), Applied("SM_Crate") }, false));
            Assert.AreEqual("Apply, cancelled: 1 of 4 scene objects done, 3 not reached, 1 not applied. Nothing has been changed.",
                PrepareSummary.Headline("Apply", 4, UiJobOutcome.Cancelled, new[] { Applied("SM_Bad") }, false));
        }

        [Test]
        public void ATargetTheRunDidNotReach_AndOneNoRecipeTakes_AreNoSuccess()
        {
            var steps = new IPrepareStep[] { Step("Fix", "SM_Bench", PrepareLevel.Changed) };
            var left = PrepareResult.NotReached(Target("SM_Bench"), new PrepareChain(new PrepareRecipe(), "given", steps));
            var target = Target("Rock");
            var chain = PrepareRecipes.Chain(target, new PrepareRecipe[0]);
            var without = PrepareRunner.Apply(target, chain);

            Assert.AreEqual("not reached", left.State());
            Assert.AreEqual("nothing done: no recipe", without.State());
            var summary = PrepareSummary.Of(new[] { left, without });
            CollectionAssert.AreEqual(new[] { "not reached", "no recipe" }, summary.rows.Select(r => r.Word));
            Assert.IsTrue(summary.rows.All(r => r.overall == PrepareSummary.Cell.Skipped));
            Assert.AreEqual("Apply, cancelled: 1 of 2 scene objects done, 1 not reached, 1 with no recipe. Nothing has been changed.",
                PrepareSummary.Headline("Apply", 2, UiJobOutcome.Cancelled, new[] { left, without }, false));
        }

        [Test]
        public void ARunOfTheChecksAlone_SaysWhatPassed()
        {
            var off = new ModelRequirements();
            foreach (var row in ModelRequirements.Rows) row.Set(off, RequirementLevel.Off);
            var passed = PrepareRunner.Preview(Target("SM_Bench"), new PrepareChain(new PrepareRecipe { requirements = off }, "given", new IPrepareStep[0]).ChecksOnly());

            Assert.IsTrue(passed.OnlyChecks);
            StringAssert.StartsWith("Validate: 1 scene object, 1 ", PrepareSummary.Headline("Validate", 1, UiJobOutcome.Done, new[] { passed }, true));
            StringAssert.StartsWith("passed", passed.State());
        }

        [Test]
        public void Batch_ReadsTheTableArgument()
        {
            var options = PrepareBatch.Parse(new[] { "Unity", "-prepareReport", "out.txt", "-prepareTable", "table.csv" });
            Assert.AreEqual("out.txt", options.report);
            Assert.AreEqual("table.csv", options.table);
            Assert.IsNull(PrepareBatch.Parse(new[] { "Unity" }).table);
        }
    }
}
