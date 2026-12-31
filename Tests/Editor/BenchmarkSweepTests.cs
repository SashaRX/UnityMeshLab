using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.PackageManager;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class BenchmarkSweepTests
    {
        static System.Type SweepType =>
            typeof(UvShellExtractor).Assembly.GetType("SashaRX.MeshLab.BenchmarkSweep");

        static string EscapeCsv(string value)
        {
            var method = SweepType.GetMethod("Csv", BindingFlags.NonPublic | BindingFlags.Static);
            return (string)method.Invoke(null, new object[] { value });
        }

        static List<string> ParseCsvRow(string line)
        {
            var method = SweepType.GetMethod("ParseCsvRow", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(method);
            return (List<string>)method.Invoke(null, new object[] { line });
        }

        [TestCase("=SUM(1,1)", "\"'=SUM(1,1)\"")]
        [TestCase("+cmd", "'+cmd")]
        [TestCase("-2+3", "'-2+3")]
        [TestCase("@SUM(1,1)", "\"'@SUM(1,1)\"")]
        public void Csv_FormulaLeadingValue_PrefixesApostrophe(string value, string expected)
        {
            Assert.AreEqual(expected, EscapeCsv(value));
        }

        [TestCase(null, "\"\"")]
        [TestCase("Chair_LOD0", "\"Chair_LOD0\"")]
        [TestCase("a\tb\r\n", "\"a\\tb\\r\\n\"")]
        [TestCase("\u0001", "\"\\u0001\"")]
        [TestCase("C:\\\"x\"", "\"C:\\\\\\\"x\\\"\"")]
        public void ReportJson_EscapesWhatJsonDoesNotTakeAsItIs(string value, string expected)
            => Assert.AreEqual(expected, ReportJson.Quote(value));

        [Test]
        public void Csv_OrdinaryFilename_RemainsUnchanged()
        {
            Assert.AreEqual("report.csv", EscapeCsv("report.csv"));
        }

        // A cell's CSV as far as the report reads it, named as the recorder names it.
        static string WriteCell(string folder, int resolution, int slivers, System.DateTime written)
        {
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, $"20260101_000000_000_Crate_sweep_res{resolution}_pad2_bdr0_arap0_stretch1p50_os1_symlegacy_LegacyFixed.csv");
            File.WriteAllText(path, "isSourceLod,invertedCount,shellsMatched,verticesTransferred,atlasUtilization,pipelineMs\n0," + slivers + ",3,40,0.5,20\n");
            File.SetLastWriteTimeUtc(path, written);
            return path;
        }

        static void InFolder(System.Action<string> test)
        {
            string root = Path.Combine(Path.GetTempPath(), "meshlab_reports_" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try { test(root); }
            finally { Directory.Delete(root, true); }
        }

        [Test]
        public void ARebuiltReportIsOfOneModel() => InFolder(root =>
        {
            var start = new System.DateTime(2026, 1, 1, 0, 0, 0, System.DateTimeKind.Utc);
            string first = Path.Combine(root, "00_Crate", "legacy"), second = Path.Combine(root, "01_Lid", "legacy");
            for (int i = 0; i < 2; i++)
            {
                WriteCell(first, 256 << i, 0, start.AddSeconds(i));
                WriteCell(second, 256 << i, 5, start.AddSeconds(10 + i));
            }
            // Enough for the most, but for the hours between them.
            WriteCell(first, 1024, 0, start.AddHours(-2));

            string made = BenchmarkSweep.RebuildFromExistingCsvs(root, out string from);

            var rows = File.ReadAllLines(Path.Combine(made, "summary.csv"));
            Assert.AreEqual(3, rows.Length, "a header and the two cells of one model");
            StringAssert.StartsWith(Path.Combine("01_Lid", "legacy"), from, "of as many the newest");
            StringAssert.Contains("one more folder", from);
            Assert.IsTrue(rows[1].Contains("01_Lid") && rows[2].Contains("01_Lid"), rows[1]);
        });

        [Test]
        public void ReportsAfterEachCellEqualOneMadeAtTheEnd() => InFolder(root =>
        {
            var paths = new List<string>();
            var configs = new List<BenchmarkSweep.CellConfig>();
            var read = new Dictionary<string, BenchmarkSweep.RunSummary>();
            string sweep = Path.Combine(root, "sweep_x"), pictures = Path.Combine(sweep, "uv2_png");
            string[] Page() => new[] { "summary.csv", "winner.json", "index.html" }.Select(name => string.Join("\n",
                File.ReadAllLines(Path.Combine(sweep, name)).Where(line => !line.Contains("Generated:") && !line.Contains("Utc")))).ToArray();
            for (int i = 0; i < 4; i++)
            {
                // The third cell gave no file.
                paths.Add(i == 2 ? null : WriteCell(sweep, 128 << i, 4 - i, System.DateTime.UtcNow));
                configs.Add(new BenchmarkSweep.CellConfig { atlasRes = 128 << i });
                Directory.CreateDirectory(pictures);
                File.WriteAllBytes(Path.Combine(pictures, $"Crate_LOD{i}_uv2.png"), new byte[] { 1 });
                BenchmarkSweep.WriteAggregateReport(paths, configs, sweep, read);
            }
            Assert.AreEqual(3, read.Count);
            var each = Page();
            BenchmarkSweep.WriteAggregateReport(paths, configs, sweep);
            CollectionAssert.AreEqual(Page(), each);
            StringAssert.Contains("Crate_LOD3_uv2.png", each[2], "a picture that came with the last cell is on the page");
        });

        // The folder is the project's: git asked there would answer for the project.
        static BenchmarkSweep.InstalledPackage Package(PackageSource source) => new BenchmarkSweep.InstalledPackage
        {
            name = "com.example", version = "1.2.3", source = source, folder = Directory.GetParent(Application.dataPath).FullName,
            commit = "0123abc", revision = "upm",
        };

        [Test]
        public void APackageFromAGitUrlIsAtTheCommitUnityTookItFrom()
        {
            var found = BenchmarkSweep.ResolveProvenance(Package(PackageSource.Git));
            Assert.AreEqual(("com.example", "1.2.3"), (found.pkgName, found.pkgVersion));
            Assert.AreEqual(("0123abc", "upm", false), (found.gitSha, found.gitBranch, found.gitDirty));
        }

        [TestCase(PackageSource.Registry)]
        [TestCase(PackageSource.LocalTarball)]
        public void APackageWithNoRepositoryTakesNoCommitFromTheProject(PackageSource source)
        {
            var found = BenchmarkSweep.ResolveProvenance(Package(source));
            Assert.AreEqual(("", "", false), (found.gitSha, found.gitBranch, found.gitDirty));
        }

        [Test]
        public void ALocalPackageItsRepositoryDoesNotTrackHasNoCommit()
        {
            string folder = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Temp", "meshlab_untracked_" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var package = Package(PackageSource.Local);
                package.folder = folder;
                Assert.AreEqual("", BenchmarkSweep.ResolveProvenance(package).gitSha);
            }
            finally { Directory.Delete(folder, true); }
        }

        // AggregateRun reads reports with File.ReadAllLines and parses each
        // physical line as one record, so an escaped field must never introduce
        // a line break — otherwise every column after it shifts.
        [Test]
        public void Csv_FieldWithLineBreaks_SurvivesLineSplitRoundTrip()
        {
            string row = string.Join(",",
                EscapeCsv("Mesh\r\nLOD0"), EscapeCsv("=1,2"), EscapeCsv("7"));

            var physicalLines = row.Split('\n');
            Assert.AreEqual(1, physicalLines.Length,
                "One logical record must stay on one physical line.");

            var cells = ParseCsvRow(physicalLines[0]);
            Assert.AreEqual(3, cells.Count);
            Assert.AreEqual("Mesh  LOD0", cells[0]);
            Assert.AreEqual("'=1,2", cells[1]);
            Assert.AreEqual("7", cells[2]);
        }
    }
}
