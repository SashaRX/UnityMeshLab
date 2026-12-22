using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// A file a tab saves is written whole or not at all: a write that fails or is cancelled leaves the file that
    /// was there, and no half of a new one.
    /// </summary>
    public sealed class WholeFileTests
    {
        string folder;

        [SetUp]
        public void SetUp() => folder = Path.Combine(Path.GetTempPath(), "MeshLabWholeFile_" + Guid.NewGuid().ToString("N"));

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }

        string[] Files() => Directory.GetFiles(folder).Select(Path.GetFileName).OrderBy(name => name).ToArray();

        [Test]
        public void ANewFileIsWrittenWithItsFolder()
        {
            string path = Path.Combine(folder, "deep", "report.txt");

            WholeFile.WriteAllText(path, "first");

            Assert.AreEqual("first", File.ReadAllText(path));
            Assert.AreEqual(1, Directory.GetFiles(Path.GetDirectoryName(path)).Length, "No temporary file is left beside it");
        }

        [Test]
        public void AFileThatIsThereIsReplaced()
        {
            string path = Path.Combine(folder, "map.bin");
            WholeFile.WriteAllBytes(path, new byte[] { 1, 2, 3 });

            WholeFile.WriteAllBytes(path, new byte[] { 9 });
            WholeFile.WriteAllLines(Path.Combine(folder, "lines.txt"), new[] { "a", "b" });

            CollectionAssert.AreEqual(new byte[] { 9 }, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(new[] { "a", "b" }, File.ReadAllLines(Path.Combine(folder, "lines.txt")));
            CollectionAssert.AreEqual(new[] { "lines.txt", "map.bin" }, Files());
        }

        [Test]
        public void AWriteThatStopsHalfwayLeavesTheOldFile()
        {
            string path = Path.Combine(folder, "draft.json");
            WholeFile.WriteAllText(path, "the old content");

            Assert.Throws<OperationCanceledException>(() => WholeFile.Write(path, temporary =>
            {
                File.WriteAllText(temporary, "half of the new");
                throw new OperationCanceledException();
            }));

            Assert.AreEqual("the old content", File.ReadAllText(path));
            CollectionAssert.AreEqual(new[] { "draft.json" }, Files(), "The half-written temporary file is gone");
        }

        [Test]
        public void ACancelAskedWhileTheLinesAreWrittenLeavesTheOldFile()
        {
            string path = Path.Combine(folder, "report.txt");
            WholeFile.WriteAllLines(path, new[] { "the old report" });
            using (var cancel = new CancellationTokenSource())
            {
                // The cancel comes with the last line: after any look at the token before the write.
                IEnumerable<string> Lines()
                {
                    yield return "half of";
                    cancel.Cancel();
                    yield return "the new";
                }

                Assert.Throws<OperationCanceledException>(() => WholeFile.WriteAllLines(path, Lines(), cancel.Token));

                CollectionAssert.AreEqual(new[] { "the old report" }, File.ReadAllLines(path));
                CollectionAssert.AreEqual(new[] { "report.txt" }, Files(), "The temporary file is gone");

                // With no cancel asked the lines take the file's place.
                using (var none = new CancellationTokenSource())
                    WholeFile.WriteAllLines(path, new[] { "the new report" }, none.Token);
                CollectionAssert.AreEqual(new[] { "the new report" }, File.ReadAllLines(path));
            }
        }

        [Test]
        public void AWriteThatStopsHalfwayMakesNoNewFile()
        {
            string path = Path.Combine(folder, "new.json");

            Assert.Throws<InvalidOperationException>(() => WholeFile.Write(path, temporary =>
            {
                File.WriteAllText(temporary, "half");
                throw new InvalidOperationException("the disk went away");
            }));

            Assert.IsFalse(File.Exists(path));
            Assert.IsEmpty(Files());
        }

        [Test]
        public void TheTemporaryFileHasAShortNameOfItsOwnBesideTheTarget()
        {
            // A name near the limit of a folder entry must not grow by the temporary file's suffix.
            string path = Path.Combine(folder, new string('a', 60) + ".json");
            string seen = null;

            WholeFile.Write(path, temporary =>
            {
                seen = temporary;
                File.WriteAllText(temporary, "whole");
            });

            Assert.AreEqual(Path.GetFullPath(folder), Path.GetDirectoryName(seen), "On the target's volume: the swap is one step");
            Assert.Less(Path.GetFileName(seen).Length, Path.GetFileName(path).Length);
            StringAssert.EndsWith(".tmp", seen, "Unity does not import it");
            Assert.AreEqual("whole", File.ReadAllText(path));
        }

        [Test]
        public void AFileHeldOpenForAMomentByAnotherReaderIsStillReplaced()
        {
            // Windows refuses to replace a file opened without FileShare.Delete ("Unable to remove the file to be
            // replaced"), as Unity's file watch or an antivirus scan does for a moment after a change: the swap waits.
            string path = Path.Combine(folder, "Variant.prefab");
            WholeFile.WriteAllText(path, "old");
            var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var release = System.Threading.Tasks.Task.Run(async () =>
            {
                await System.Threading.Tasks.Task.Delay(150);
                held.Dispose();
            });

            WholeFile.WriteAllText(path, "rebound");

            release.Wait();
            Assert.AreEqual("rebound", File.ReadAllText(path));
            CollectionAssert.AreEqual(new[] { "Variant.prefab" }, Files(), "No temporary file is left beside it");
        }

        [Test]
        public void AFileHeldOpenForLongerThanTheRetriesLeavesTheOldFileAndThrows()
        {
            string path = Path.Combine(folder, "locked.json");
            WholeFile.WriteAllText(path, "old");
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                // Only Windows locks the file against the replace; elsewhere the write goes through.
                if (Environment.OSVersion.Platform != PlatformID.Win32NT) Assert.Ignore("only Windows holds an open file against a replace");
                Assert.Throws<IOException>(() => WholeFile.WriteAllText(path, "new"));
            }
            Assert.AreEqual("old", File.ReadAllText(path));
            CollectionAssert.AreEqual(new[] { "locked.json" }, Files(), "No temporary file is left beside it");
        }

        [Test]
        public void WithoutOverwriteAFileThatIsThereIsKept()
        {
            string path = Path.Combine(folder, "kept.json");

            Assert.IsTrue(WholeFile.Write(path, temporary => File.WriteAllText(temporary, "first"), overwrite: false));
            Assert.IsFalse(WholeFile.Write(path, temporary => File.WriteAllText(temporary, "second"), overwrite: false));

            Assert.AreEqual("first", File.ReadAllText(path));
            CollectionAssert.AreEqual(new[] { "kept.json" }, Files());
        }
    }
}
