using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    // A scene's areas the project lost (their file deleted, uncommitted changes discarded, another branch) and this computer
    // still has: offered back, taken or left, and never offered where nothing of the user's was lost.
    public sealed class ProbeAreasLostTests
    {
        const string Level = "Assets/Scenes/Level.unity";
        string _folder;

        string Project => Path.Combine(_folder, "Project");
        string Local => Path.Combine(_folder, "Library");
        string ProjectFile => ProbeDraft.PathFor(Project, Level);
        string LocalFile(string ending) => ProbeDraft.PathFor(Local, Level) + ending;

        [SetUp]
        public void SetUp() => _folder = Path.Combine(Path.GetTempPath(), "MeshLabProbeAreasLost_" + Guid.NewGuid().ToString("N"));

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_folder))
                Directory.Delete(_folder, true);
        }

        static ProbeAreaSet With(params string[] names)
        {
            var set = new ProbeAreaSet { scenePath = Level };
            set.areas.AddRange(names.Select(name => new ProbeArea { name = name, namePrefix = name + "_" }));
            return set;
        }

        ProbeAreaSet Load() => ProbeAreaSet.Load(Project, Local, Level);

        static string[] Names(ProbeAreaSet set) => set.areas.Select(area => area.name).ToArray();

        static string[] LostNames(ProbeAreaSet set) => set.LostNow().Select(area => area.name).ToArray();

        // The project's file as another program leaves it.
        void WriteOutside(ProbeAreaSet set) => File.WriteAllText(ProjectFile, JsonUtility.ToJson(set, true));

        [Test]
        public void AreasWhoseFileIsGoneAreOfferedAndTakenBack()
        {
            With("Street", "Market").Save(Project, Local);
            Assert.IsEmpty(Load().LostNow(), "Nothing is lost while the project has them");
            var kept = new DateTime(2026, 12, 25, 10, 14, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(LocalFile(ProbeAreaSet.CopyEnding), kept);
            File.Delete(ProjectFile);

            var set = Load();
            Assert.IsEmpty(set.areas, "Not put back without being asked for");
            Assert.IsFalse(File.Exists(ProjectFile));
            CollectionAssert.AreEqual(new[] { "Street", "Market" }, LostNames(set));
            Assert.AreEqual(kept, set.Lost.KeptAt, "The day they are of, not the day they were missed");
            CollectionAssert.AreEqual(new[] { "Street", "Market" }, LostNames(Load()), "Offered until it is answered");

            set.TakeLost();
            Assert.IsEmpty(set.LostNow());
            set.Save(Project, Local);
            set.LostTaken(Local);
            var read = Load();
            CollectionAssert.AreEqual(new[] { "Street", "Market" }, Names(read));
            Assert.AreEqual("Street_", read.areas[0].namePrefix);
            Assert.IsNull(read.Lost);

            File.Delete(ProjectFile);
            CollectionAssert.AreEqual(new[] { "Street", "Market" }, LostNames(Load()), "Lost once more, offered once more");
        }

        [Test]
        public void TheLastEditIsInWhatIsOffered()
        {
            var set = With("Street");
            set.Save(Project, Local);
            set.areas.Add(new ProbeArea { name = "Yard" });
            set.Save(Project, Local);
            File.Delete(ProjectFile);
            CollectionAssert.AreEqual(new[] { "Street", "Yard" }, LostNames(Load()));
        }

        // Before this version no copy was kept: what is left is the file the areas had under Library/ until they moved.
        [Test]
        public void AreasLostBeforeACopyWasKeptAreOfferedAsTheyMovedIntoTheProject()
        {
            Directory.CreateDirectory(Local);
            File.WriteAllText(LocalFile(".moved"), JsonUtility.ToJson(With("Street")));
            CollectionAssert.AreEqual(new[] { "Street" }, LostNames(Load()));
            CollectionAssert.AreEqual(new[] { "Street" }, LostNames(Load()));
        }

        [Test]
        public void TheOldFileUnderLibraryIsNotOfferedOverANewerCopy()
        {
            With("Street", "Market").Save(Project, Local);
            File.WriteAllText(LocalFile(".moved"), JsonUtility.ToJson(With("Old street")));
            File.Delete(ProjectFile);
            CollectionAssert.AreEqual(new[] { "Street", "Market" }, LostNames(Load()));
            CollectionAssert.AreEqual(new[] { "Street", "Market" }, LostNames(Load()), "Nor by the next read, with the copy taken for the offer");
            var set = Load();
            set.LeaveLost(Local);
            Assert.IsEmpty(Load().LostNow());
        }

        // Calculate puts in the area that reads the rooms of the hierarchy and writes the project's file anew: the offer stands,
        // and what the lost areas said of those rooms wins over what the calculation added by itself.
        [Test]
        public void ACalculationMeanwhileDoesNotEndTheOfferNorDoubleItsArea()
        {
            var before = With("Street");
            Assert.IsTrue(before.TakeStructureByDefault());
            before.areas[1].enabled = false;
            before.structureTickPending = false;
            before.Save(Project, Local);
            File.Delete(ProjectFile);

            var set = Load();
            Assert.IsTrue(set.TakeStructureByDefault());
            set.Save(Project, Local);
            set = Load();
            Assert.AreEqual(1, set.areas.Count);
            Assert.AreEqual(2, set.LostNow().Count);

            set.areas.Add(new ProbeArea { name = "Drawn since" });
            set.TakeLost();
            CollectionAssert.AreEqual(new[] { "Drawn since", "Street", ProbeAreaSet.StructureAreaName }, Names(set));
            Assert.IsFalse(set.areas[2].enabled, "Switched off by the user before");
            Assert.IsTrue(set.structureByDefault);
        }

        [Test]
        public void TheAreaOfACalculationStaysWhereTheLostAreasSayNothingOfTheRooms()
        {
            With("Street").Save(Project, Local);
            File.Delete(ProjectFile);
            var set = Load();
            set.TakeStructureByDefault();
            set.TakeLost();
            CollectionAssert.AreEqual(new[] { ProbeAreaSet.StructureAreaName, "Street" }, Names(set));
        }

        [Test]
        public void WhatACalculationAddsByItselfIsNoLoss()
        {
            var set = new ProbeAreaSet { scenePath = Level };
            set.TakeStructureByDefault();
            set.Save(Project, Local);
            File.Delete(ProjectFile);
            Assert.IsEmpty(Load().LostNow());
            Assert.IsFalse(File.Exists(LocalFile(ProbeAreaSet.LostEnding)));

            set.areas[0].namePrefix = "Flat_";
            set.Save(Project, Local);
            File.Delete(ProjectFile);
            Assert.AreEqual(1, Load().LostNow().Count, "Changed by the user, it is theirs");
        }

        [Test]
        public void AreasTheUserDeletedAreNotOffered()
        {
            var set = With("Street");
            set.Save(Project, Local);
            set.areas.Clear();
            set.Save(Project, Local);
            File.Delete(ProjectFile);
            Assert.IsEmpty(Load().LostNow());
        }

        [Test]
        public void AreasLeftAreNotOfferedAgainUntilOthersAreLost()
        {
            With("Street").Save(Project, Local);
            File.Delete(ProjectFile);
            var set = Load();
            set.LeaveLost(Local);
            Assert.IsNull(set.Lost);
            Assert.IsNull(Load().Lost);
            StringAssert.Contains("Street", File.ReadAllText(LocalFile(ProbeAreaSet.AnsweredEnding)), "Kept for a look");

            // The branch that has them, then the one without: the same question was answered.
            WriteOutside(With("Street"));
            Assert.IsNull(Load().Lost);
            File.Delete(ProjectFile);
            Assert.IsNull(Load().Lost);

            With("Street", "Market").Save(Project, Local);
            File.Delete(ProjectFile);
            CollectionAssert.AreEqual(new[] { "Street", "Market" }, LostNames(Load()));
        }

        // The file came back by itself: put back, the branch with it checked out, or pulled as a teammate changed it.
        [TestCase(false)]
        [TestCase(true)]
        public void TheOfferEndsWhenTheProjectHasTheAreasAgain(bool changed)
        {
            With("Street", "Market").Save(Project, Local);
            File.Delete(ProjectFile);
            Assert.AreEqual(2, Load().LostNow().Count);
            var back = With("Street", "Market", "New");
            if (changed)
                back.areas[1].namePrefix = "SM_Market_";
            WriteOutside(back);
            Assert.IsNull(Load().Lost);
            Assert.IsFalse(File.Exists(LocalFile(ProbeAreaSet.LostEnding)));
            Assert.AreEqual(3, Load().areas.Count);
        }

        [Test]
        public void OtherAreasFromVersionControlDoNotEndTheOffer()
        {
            With("Street", "Market").Save(Project, Local);
            File.Delete(ProjectFile);
            Load();
            WriteOutside(With("Street", "Theirs"));
            var set = Load();
            CollectionAssert.AreEqual(new[] { "Market" }, LostNames(set));
            set.TakeLost();
            CollectionAssert.AreEqual(new[] { "Street", "Theirs", "Market" }, Names(set));
        }

        [Test]
        public void AreasDrawnAfterALossAndLostTooJoinTheOffer()
        {
            With("Street").Save(Project, Local);
            File.Delete(ProjectFile);
            var set = Load();
            // An area of the same name drawn here is no return of the old one.
            set.areas.Add(new ProbeArea { name = "Street", namePrefix = "Road_" });
            set.Save(Project, Local);
            Assert.AreEqual(1, Load().LostNow().Count);
            File.Delete(ProjectFile);
            CollectionAssert.AreEqual(new[] { "Street_", "Road_" }, Load().LostNow().Select(area => area.namePrefix).ToArray());
        }

        [Test]
        public void ADamagedFileOffersTheAreasToo()
        {
            With("Street").Save(Project, Local);
            File.WriteAllText(ProjectFile, "{");
            LogAssert.Expect(LogType.Warning, new Regex("damaged JSON moved"));
            CollectionAssert.AreEqual(new[] { "Street" }, LostNames(Load()));
        }

        // The project's file is there and another program holds it: nothing is lost, and nothing is offered.
        [Test]
        public void AFileThatCannotBeOpenedIsNoLoss()
        {
            With("Street").Save(Project, Local);
            using (new FileStream(ProjectFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                LogAssert.Expect(LogType.Error, new Regex("could not read"));
                Assert.IsNull(Load().Lost);
            }
            Assert.IsFalse(File.Exists(LocalFile(ProbeAreaSet.LostEnding)));
            CollectionAssert.AreEqual(new[] { "Street" }, Names(Load()));
        }

        // The copy is a second chance: a file in its way does not keep the areas from being saved or read.
        [Test]
        public void ACopyThatCannotBeWrittenLeavesTheAreasAlone()
        {
            Directory.CreateDirectory(LocalFile(ProbeAreaSet.CopyEnding));
            With("Street").Save(Project, Local);
            CollectionAssert.AreEqual(new[] { "Street" }, Names(Load()));
        }

        [Test]
        public void TheWordsNameTheAreasAndTheirDay()
        {
            string words = LightProbesTool.LostWords(new[] { "Street", "Market" }, new DateTime(2026, 12, 25, 11, 14, 0));
            StringAssert.Contains("still has 2 areas as of 2026-12-25 11:14: Street, Market.", words);
            StringAssert.Contains(ProbeAreaSet.ProjectFolder, words);
            words = LightProbesTool.LostWords(Enumerable.Range(1, 8).Select(i => "Area " + i).ToArray(), new DateTime(2026, 12, 25));
            StringAssert.EndsWith("Area 6 and 2 more.", words);
        }

        // Every local file of the scene's areas, for the fixtures that save areas in the project they run in.
        internal static void DeleteLocalFiles(string scenePath)
        {
            if (!Directory.Exists(ProbeAreaSet.LocalFolder))
                return;
            foreach (string file in Directory.GetFiles(ProbeAreaSet.LocalFolder, Path.GetFileName(ProbeDraft.PathFor(ProbeAreaSet.LocalFolder, scenePath)) + "*"))
                File.Delete(file);
        }
    }
}
