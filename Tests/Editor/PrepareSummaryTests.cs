// PrepareSummaryTests.cs — a run over several targets as one table: a column per step some target took, in the
// chain's order; each cell what the step came to; the whole target an error when it was not applied; the rows ordered
// by a column; the table as CSV; and the batch's -prepareTable argument.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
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

        PrepareResult Run(string name, params IPrepareStep[] steps)
        {
            var root = new GameObject(name);
            owned.Add(root);
            return PrepareRunner.Preview(PrepareTarget.ForSceneObject(root), steps);
        }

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
            CollectionAssert.AreEqual(new[] { PrepareSummary.Cell.Changed, PrepareSummary.Cell.Unchanged }, bench.cells);
            Assert.AreEqual(PrepareSummary.Cell.Changed, bench.overall);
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

        [Test]
        public void Rows_AreComparedByAColumn()
        {
            var summary = PrepareSummary.Of(TwoTargets());
            var bench = summary.rows[0];
            var crate = summary.rows[1];

            Assert.Less(PrepareSummary.Compare(bench, crate, PrepareSummary.NameColumn), 0, "by name");
            Assert.Less(PrepareSummary.Compare(bench, crate, PrepareSummary.ResultColumn), 0, "changed before a warning");
            Assert.Greater(PrepareSummary.Compare(bench, crate, 0), 0, "Fix: changed after as it was");
            Assert.Less(PrepareSummary.Compare(bench, crate, 1), 0, "LOD: as it was before a warning");
        }

        [Test]
        public void TheCsv_HasARowPerTarget_AndEachStepsWordAndDetails()
        {
            var csv = PrepareSummary.Of(TwoTargets()).Csv().TrimEnd('\n').Split('\n');

            Assert.AreEqual(3, csv.Length);
            Assert.AreEqual("Target,Path,Recipe,Result,Fix,Fix details,LOD,LOD details", csv[0]);
            StringAssert.StartsWith("SM_Bench,", csv[1]);
            StringAssert.Contains(",changed,", csv[1]);
            StringAssert.Contains(",warning,", csv[2]);
            StringAssert.Contains("1 warning | Warning: SM_Crate: LOD, Warning", csv[2], "the step's lines beside its cell, on the row's line");
            Assert.AreEqual("", PrepareSummary.Of(new PrepareResult[0]).Csv().Split('\n')[1], "no target: the header alone");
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
