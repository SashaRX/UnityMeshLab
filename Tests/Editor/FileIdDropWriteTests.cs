using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    // The production write/report boundary, using disposable files outside Assets. Planned losses are deliberately
    // present before the write: a failed write must never turn those into a report of completed cleanup.
    public sealed class FileIdDropWriteTests
    {
        const string Model = "0123456789abcdef0123456789abcdef";
        const string FileGuid = "fedcba9876543210fedcba9876543210";
        string folder;

        [SetUp]
        public void SetUp()
        {
            folder = Path.Combine(Path.GetTempPath(), "MeshLabDropWrite_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        static string Before => "%YAML 1.1\n--- !u!114 &970\nMonoBehaviour:\n"
            + "  m_GameObject: {fileID: 0}\n"
            + $"  removed: {{fileID: 40, guid: {Model}, type: 3}}\n"
            + $"  kept: {{fileID: 80, guid: {Model}, type: 3}}\n"
            + "  note: 'Example: {fileID: 40}'\n";

        static string After => "%YAML 1.1\n--- !u!114 &970\nMonoBehaviour:\n"
            + "  m_GameObject: {fileID: 0}\n"
            + "  removed: {fileID: 0}\n"
            + $"  kept: {{fileID: 80, guid: {Model}, type: 3}}\n"
            + "  note: 'Example: {fileID: 40}'\n";

        static string Plan(out FileIdRebind.Dropped count)
        {
            count = new FileIdRebind.Dropped();
            string planned = FileIdRebind.Drop(Before, Model, new HashSet<long> { 40 }, count, out var gone);
            Assert.AreEqual(After, planned);
            Assert.IsEmpty(gone, "No local object or its FileID is removed by clearing an external reference");
            return planned;
        }

        [Test]
        public void SuccessfulCleanupReportsWrittenLossesAndPreservesGuidAndKeptFileIds()
        {
            string file = Path.Combine(folder, "Variant.prefab");
            File.WriteAllText(file, Before);
            File.WriteAllText(file + ".meta", "fileFormatVersion: 2\nguid: " + FileGuid + "\n");
            byte[] meta = File.ReadAllBytes(file + ".meta");
            string planned = Plan(out var count);
            var failed = new List<string>();
            var words = new List<string>();
            var written = FileIdRebind.WriteChanged(new HashSet<string> { file },
                new Dictionary<string, string> { [file] = planned }, failed,
                new Dictionary<string, FileIdRebind.Dropped> { [file] = count }, words);

            CollectionAssert.AreEqual(new[] { file }, written);
            Assert.IsEmpty(failed);
            Assert.AreEqual(After, File.ReadAllText(file), "Kept GUID/FileID references, local header and text stay byte-for-byte");
            CollectionAssert.AreEqual(meta, File.ReadAllBytes(file + ".meta"));
            CollectionAssert.AreEqual(new[] { $"'{file}' lost what it set on the removed nodes: 1 reference(s) cleared" }, words);
            Assert.IsEmpty(Directory.GetFiles(folder, "*.tmp"));
        }

        [Test]
        public void FailedCleanupDoesNotReportCompletedLossesAndOtherFilesStillWrite()
        {
            // A directory occupies the destination. This fails the real atomic swap on every OS, even when a test
            // process can bypass read-only permissions. Its existing contents must survive the failed write.
            string blocked = Path.Combine(folder, "A_Blocked.prefab");
            Directory.CreateDirectory(blocked);
            string marker = Path.Combine(blocked, "existing.bin");
            byte[] bytes = { 7, 0, 255, 19 };
            File.WriteAllBytes(marker, bytes);
            string writable = Path.Combine(folder, "Z_Writable.prefab");
            File.WriteAllText(writable, Before);
            string planned = Plan(out var blockedCount);
            Plan(out var writableCount);
            var failed = new List<string>();
            var words = new List<string>();

            var written = FileIdRebind.WriteChanged(new HashSet<string> { blocked, writable },
                new Dictionary<string, string> { [blocked] = planned, [writable] = planned }, failed,
                new Dictionary<string, FileIdRebind.Dropped> { [blocked] = blockedCount, [writable] = writableCount }, words);

            CollectionAssert.AreEqual(new[] { writable }, written);
            Assert.AreEqual(After, File.ReadAllText(writable));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(marker));
            Assert.AreEqual(1, failed.Count);
            StringAssert.Contains("could not be written", failed[0]);
            StringAssert.DoesNotContain("renamed", failed[0]);
            string blockedReport = words.Single(w => w.StartsWith("'" + blocked + "'", StringComparison.Ordinal));
            StringAssert.Contains("cleanup was not applied", blockedReport);
            StringAssert.Contains("references and overrides of the removed objects remain", blockedReport);
            StringAssert.DoesNotContain("lost what", blockedReport);
            StringAssert.DoesNotContain("reference(s) cleared", blockedReport);
            StringAssert.Contains("lost what", words.Single(w => w.StartsWith("'" + writable + "'", StringComparison.Ordinal)));
            Assert.IsEmpty(Directory.GetFiles(folder, "*.tmp", SearchOption.AllDirectories));
        }

        [Test]
        public void AWindowsLockedPrefabAndItsMetaStayByteForByteWhenCleanupCannotBeWritten()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                Assert.Ignore("Windows file sharing is required to prevent replacing an existing destination");
            string file = Path.Combine(folder, "Locked.prefab");
            File.WriteAllText(file, Before);
            File.WriteAllText(file + ".meta", "fileFormatVersion: 2\nguid: " + FileGuid + "\n");
            byte[] original = File.ReadAllBytes(file), meta = File.ReadAllBytes(file + ".meta");
            string planned = Plan(out var count);
            var failed = new List<string>();
            var words = new List<string>();
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                Assert.IsEmpty(FileIdRebind.WriteChanged(new HashSet<string> { file },
                    new Dictionary<string, string> { [file] = planned }, failed,
                    new Dictionary<string, FileIdRebind.Dropped> { [file] = count }, words));
            }

            Assert.AreEqual(1, failed.Count);
            Assert.AreEqual(1, words.Count);
            StringAssert.Contains("cleanup was not applied", words[0]);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(file));
            CollectionAssert.AreEqual(meta, File.ReadAllBytes(file + ".meta"));
            Assert.IsEmpty(Directory.GetFiles(folder, "*.tmp"));
        }
    }
}
