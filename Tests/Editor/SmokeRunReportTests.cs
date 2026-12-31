// SmokeRunReportTests.cs — the smoke run's data half (SmokeRunReport.cs): the list of models it takes, read from a
// file or the command line, and the report it writes, as CSV and as Markdown. Nothing here runs a stage.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace SashaRX.MeshLab.Tests
{
    public class SmokeRunReportTests
    {
        [Test]
        public void Parse_KeepsEntriesInOrder_WithoutNotesBlanksOrRepeats()
        {
            var entries = SmokeList.Parse("# a note\n\n  Assets/A.fbx  \r\nAssets\\Props\\\n\"Assets/B.fbx\"\nassets/a.fbx\n");
            Assert.AreEqual(new[] { "Assets/A.fbx", "Assets/Props", "Assets/B.fbx" }, entries);
        }

        [Test]
        public void Template_HasNoEntry()
        {
            Assert.IsEmpty(SmokeList.Parse(SmokeList.Template));
        }

        [Test]
        public void Models_TakesFilesAndFoldersInNameOrder_LeavesOutCopiesOthersAndUnknown()
        {
            var files = new HashSet<string> { "Assets/One.fbx", "Assets/Notes.txt" };
            var folders = new Dictionary<string, string[]>
            {
                ["Assets/Props"] = new[] { "Assets/Props/Zed.fbx", "Assets/Props/Able.FBX", "Assets/Props/Tex.png" },
                ["Assets/MeshLabSmoke"] = new[] { "Assets/MeshLabSmoke/1/01_One/One.fbx" },
            };
            var unknown = new List<string>();
            var models = SmokeList.Models(new[] { "Assets/One.fbx", "Assets/Props", "Assets/Notes.txt", "Assets/MeshLabSmoke", "Assets/Gone" },
                files.Contains, f => folders.TryGetValue(f, out var under) ? under : null, 20, SmokeRun.CopiesRoot, unknown);
            Assert.AreEqual(new[] { "Assets/One.fbx", "Assets/Props/Able.FBX", "Assets/Props/Zed.fbx" }, models);
            Assert.AreEqual(new[] { "Assets/Gone" }, unknown);
        }

        [Test]
        public void Models_StopsAtTheLimit()
        {
            var under = Enumerable.Range(0, 30).Select(i => $"Assets/Props/M{i:00}.fbx").ToArray();
            var models = SmokeList.Models(new[] { "Assets/Props" }, _ => false, _ => under, 5, SmokeRun.CopiesRoot);
            Assert.AreEqual(5, models.Count);
            Assert.AreEqual("Assets/Props/M04.fbx", models[4]);
        }

        [Test]
        public void Under_IsAFolderAndNotANamePrefix()
        {
            Assert.IsTrue(SmokeList.Under("Assets/MeshLabSmoke/x/A.fbx", "Assets/MeshLabSmoke"));
            Assert.IsFalse(SmokeList.Under("Assets/MeshLabSmokeOld/A.fbx", "Assets/MeshLabSmoke"));
            Assert.IsFalse(SmokeList.Under("Assets/A.fbx", null));
        }

        [Test]
        public void ParseArguments_ReadsEveryOption_AndKeepsDefaultsElse()
        {
            var options = SmokeList.ParseArguments(new[] { "Unity.exe", "-batchmode", "-SMOKEMODELS", "Assets/A.fbx;Assets/Props", "-smokeOut", "D:/out",
                "-smokeLimit", "7", "-smokeList", "-quit" });
            Assert.AreEqual(new[] { "Assets/A.fbx", "Assets/Props" }, options.models);
            Assert.AreEqual("D:/out", options.output);
            Assert.AreEqual(7, options.limit);
            Assert.AreEqual(SmokeList.DefaultPath, options.list, "a name followed by another name takes no value");

            var defaults = SmokeList.ParseArguments(new[] { "Unity.exe", "-smokeLimit", "0" });
            Assert.IsNull(defaults.models);
            Assert.AreEqual(SmokeList.DefaultLimit, defaults.limit);
        }

        [Test]
        public void Stage_CountsOnlyHoldsAndGapsOverTheLimit_AndAWarningLogTurnsOkIntoWarning()
        {
            var stage = new SmokeStage { model = "Assets/A.fbx", stage = "UV2" };
            stage.Hold("short", 0.05);
            stage.Hold("long", 0.4);
            stage.Hold("longer", 1.2);
            stage.Gap(0.02);
            stage.Gap(0.3);
            Assert.AreEqual(2, stage.holds.Count);
            Assert.AreEqual("longer", stage.Longest.Value.where);
            Assert.AreEqual(1, stage.gaps.Count);
            Assert.AreEqual(SmokeStatus.Ok, stage.Final);
            stage.Log(false, "a warning\nwith a trace");
            Assert.AreEqual(SmokeStatus.Warning, stage.Final);
            Assert.AreEqual("warning: a warning", stage.quoted.Single());
            stage.status = SmokeStatus.Failed;
            Assert.AreEqual(SmokeStatus.Failed, stage.Final);
        }

        [Test]
        public void Stage_QuotesAFewMessagesAndCountsTheRest()
        {
            var stage = new SmokeStage();
            for (int i = 0; i < 10; i++) stage.Log(true, "error " + i);
            Assert.AreEqual(10, stage.errors);
            Assert.AreEqual(SmokeStage.QuotedMessages, stage.quoted.Count);
        }

        [Test]
        public void Csv_HasAColumnForEveryCell_QuotesCommas_AndWritesNumbersWithAPoint()
        {
            var culture = System.Threading.Thread.CurrentThread.CurrentCulture;
            System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ru-RU");
            try
            {
                var report = Report();
                var lines = report.Csv().TrimEnd('\n').Split('\n');
                Assert.AreEqual(3, lines.Length);
                Assert.AreEqual(string.Join(",", SmokeReport.Columns), lines[0]);
                StringAssert.Contains("\"a, b\"", lines[1]);
                StringAssert.Contains("1.50", lines[1]);
                StringAssert.Contains("0.0500", lines[2], "the UV fault share: 5 of 100 faces");
                Assert.AreEqual(SmokeReport.Columns.Length, Cells(lines[2]));
                StringAssert.Contains("UV faults 5.0", report.Markdown());
            }
            finally { System.Threading.Thread.CurrentThread.CurrentCulture = culture; }
        }

        [Test]
        public void Csv_KeepsAStageOnOneLine_AndANameNoFormula()
        {
            var report = Report();
            report.stages[0].model = "=1+1.fbx";
            report.stages[0].note = "first\nsecond";
            var lines = report.Csv().TrimEnd('\n').Split('\n');
            Assert.AreEqual(3, lines.Length);
            StringAssert.StartsWith("'=1+1.fbx,", lines[1]);
            StringAssert.Contains(",first second,", lines[1]);
        }

        [Test]
        public void Markdown_HasARowPerModel_AndNamesTheProblems()
        {
            var markdown = Report().Markdown();
            StringAssert.Contains("| Model | Prepare | UV2 |", markdown);
            StringAssert.Contains("| A.fbx | ", markdown);
            StringAssert.Contains("## What to look at", markdown);
            StringAssert.Contains("hold 400 ms: job step over budget: Save / Writing", markdown);
            StringAssert.Contains("error: it broke", markdown);
        }

        [Test]
        public void Failed_IsAFailedStageOrAStoppedRun()
        {
            var report = Report();
            Assert.IsTrue(report.Failed, "the UV2 stage failed");
            report.stages[1].status = SmokeStatus.Ok;
            report.stages[1].errors = 0;
            report.stages[1].quoted.Clear();
            Assert.IsFalse(report.Failed);
            report.stopped = true;
            Assert.IsTrue(report.Failed);
        }

        static SmokeReport Report()
        {
            var report = new SmokeReport { started = "now", version = "1.2.3", unity = "6000", copies = "Assets/MeshLabSmoke/x", seconds = 12 };
            var prepare = new SmokeStage { model = "Assets/A.fbx", stage = "Prepare", seconds = 1.5, note = "a, b" };
            var uv2 = new SmokeStage { model = "Assets/A.fbx", stage = "UV2", seconds = 3, status = SmokeStatus.Failed, note = "the pipeline did not complete" };
            uv2.Hold("job step over budget: Save / Writing", 0.4);
            uv2.Log(true, "it broke");
            uv2.uv = new SmokeUvQuality { meshes = 2, faces = 100, stretched = 5, vertices = 50, transferred = 40 };
            report.stages.Add(prepare);
            report.stages.Add(uv2);
            return report;
        }

        // The cells of a CSV line, a quoted cell counted once.
        static int Cells(string line)
        {
            int cells = 1;
            bool quoted = false;
            foreach (char c in line)
            {
                if (c == '"') quoted = !quoted;
                else if (c == ',' && !quoted) cells++;
            }
            return cells;
        }
    }
}
