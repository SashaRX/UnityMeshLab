using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace SashaRX.MeshLab.Tests
{
    public class ModelFileReadsTests
    {
        string file;

        [SetUp]
        public void SetUp()
        {
            ModelFileReads.Forget();
            file = Path.Combine(Path.GetTempPath(), "meshlab-reads-" + Guid.NewGuid().ToString("N") + ".fbx");
            File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
        }

        [TearDown]
        public void TearDown()
        {
            ModelFileReads.Forget();
            if (File.Exists(file)) File.Delete(file);
        }

        // A file is read once per version: the check on the main thread finds what a worker read ahead.
        [Test]
        public void AFileIsReadOncePerVersion()
        {
            int reads = 0;
            string Reader(string p) { reads++; return "read " + reads; }

            Assert.AreEqual("read 1", ModelFileReads.Read(file, "t", Reader));
            Assert.AreEqual("read 1", ModelFileReads.Read(file, "t", Reader), "the same version is not read again");
            Assert.AreEqual(1, reads);

            File.WriteAllBytes(file, new byte[] { 1, 2, 3, 4 });
            Assert.AreEqual("read 2", ModelFileReads.Read(file, "t", Reader), "a changed file is read again");
            Assert.AreEqual("read 3", ModelFileReads.Read(file, "other", Reader), "each read is kept apart");
        }

        // Fix or LOD writes the FBX after the reads before the plan: read ahead again, the check after them finds the new
        // version read. Only what the checks ask for is read.
        [Test]
        public void AFileAStepWrote_IsReadAheadAgain_ForTheChecksThatAreOn()
        {
            var smoothingOnly = new ModelRequirements { concaveFaces = RequirementLevel.Off };
            int inTheCheck = 0;
            void Check() => ModelFileReads.Read(AssetFilePath.Physical(file), "smoothing", _ => { inTheCheck++; return new Dictionary<string, bool>(); });

            Drain(ModelFileReads.Prefetch(file, smoothingOnly, FbxSceneFaults.None, 0f));
            Check();
            Assert.AreEqual(0, inTheCheck, "found read");

            File.WriteAllBytes(file, new byte[] { 1, 2, 3, 4 });
            Drain(ModelFileReads.Prefetch(file, smoothingOnly, FbxSceneFaults.None, 1f));
            Check();
            Assert.AreEqual(0, inTheCheck, "the new version was read ahead too");

            File.WriteAllBytes(file, new byte[] { 1, 2, 3, 4, 5 });
            Drain(ModelFileReads.Prefetch(file, new ModelRequirements { concaveFaces = RequirementLevel.Off, smoothingGroups = RequirementLevel.Off }, FbxSceneFaults.None, 1f));
            Check();
            Assert.AreEqual(1, inTheCheck, "a check that is off reads nothing");
        }

        static void Drain(IEnumerator<float> steps)
        {
            using (steps)
                while (steps.MoveNext()) { /* each step does its work */ }
        }

        // A read that fails keeps nothing: the next one tries again and the check reports the error.
        [Test]
        public void AFailedReadIsNotKept()
        {
            int reads = 0;
            Assert.Throws<IOException>(() => ModelFileReads.Read<string>(file, "t", _ => { reads++; throw new IOException("locked"); }));
            Assert.AreEqual("ok", ModelFileReads.Read(file, "t", _ => { reads++; return "ok"; }));
            Assert.AreEqual(2, reads);
        }
    }
}
