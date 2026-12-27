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

        string[] Replaced() => Directory.GetFiles(Local, "*" + ProbeAreaSet.ReplacedEnding + ".*");

        // A file as another program holds it.
        static FileStream Held(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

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
            Assert.IsFalse(File.Exists(LocalFile(ProbeAreaSet.LostEnding)));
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
            CollectionAssert.AreEqual(new[] { "Street" }, LostNames(Load()), "From the offer's own file by now");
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

        // The rooms of the hierarchy switched off, or their area deleted, after the loss: what the user did last stands.
        [TestCase(false)]
        [TestCase(true)]
        public void TheAreaOfACalculationDoesNotComeBackOverTheUsersChoice(bool deleted)
        {
            var before = With("Street");
            before.TakeStructureByDefault();
            before.Save(Project, Local);
            File.Delete(ProjectFile);

            var set = Load();
            set.TakeStructureByDefault();
            if (deleted)
                set.areas.Clear();
            else
                set.areas[0].enabled = false;
            set.Save(Project, Local);
            set = Load();
            CollectionAssert.AreEqual(new[] { "Street" }, LostNames(set));
            set.TakeLost();
            Assert.IsFalse(set.areas.Any(area => area.structure && area.enabled));
            Assert.AreEqual(deleted ? 1 : 2, set.areas.Count);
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

            // Nor with the area a calculation added to them since.
            var calculated = With("Street");
            calculated.TakeStructureByDefault();
            WriteOutside(calculated);
            Load();
            File.Delete(ProjectFile);
            Assert.IsNull(Load().Lost);

            With("Market").Save(Project, Local);
            File.Delete(ProjectFile);
            set = Load();
            CollectionAssert.AreEqual(new[] { "Market" }, LostNames(set));
            set.LeaveLost(Local);
            WriteOutside(With("Street"));
            Load();
            File.Delete(ProjectFile);
            Assert.IsNull(Load().Lost, "The second answer does not take the first one's place");

            With("Street", "Market", "Yard").Save(Project, Local);
            File.Delete(ProjectFile);
            CollectionAssert.AreEqual(new[] { "Street", "Market", "Yard" }, LostNames(Load()));
        }

        // The answer was written, and the offer's file could not be deleted with it (another program held it).
        [TestCase(false)]
        [TestCase(true)]
        public void AnAnswerStandsWhereTheOffersFileStayed(bool withAreasSince)
        {
            With("Street").Save(Project, Local);
            File.Delete(ProjectFile);
            var set = Load();
            string offer = File.ReadAllText(LocalFile(ProbeAreaSet.LostEnding));
            set.LeaveLost(Local);
            if (withAreasSince)
                With("Market").Save(Project, Local);
            File.WriteAllText(LocalFile(ProbeAreaSet.LostEnding), offer);
            Assert.IsNull(Load().Lost);
            Assert.IsFalse(File.Exists(LocalFile(ProbeAreaSet.LostEnding)));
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
                back.areas[1].enabled = false;
            WriteOutside(back);
            var set = Load();
            Assert.IsNull(set.Lost);
            Assert.AreEqual(changed, set.ReplacedKept, "The state it was lost in is kept aside");
            Assert.IsFalse(File.Exists(LocalFile(ProbeAreaSet.LostEnding)));
            Assert.AreEqual(3, Load().areas.Count);
        }

        // The first street anyone draws is "Street 1".
        [Test]
        public void ATeammatesAreaOfTheSameNameIsNoReturnOfMine()
        {
            var mine = With("Street 1");
            mine.areas[0].namePrefix = "SM_Road";
            mine.Save(Project, Local);
            File.Delete(ProjectFile);
            Load();
            WriteOutside(With("Street 1"));
            Assert.AreEqual("SM_Road", Load().LostNow().Single().namePrefix);
        }

        [Test]
        public void AnAreaThatCameBackIsNotOfferedAgainOnceItIsEditedOrDeleted()
        {
            With("Street", "Market").Save(Project, Local);
            File.Delete(ProjectFile);
            Load();
            WriteOutside(With("Street"));
            var set = Load();
            CollectionAssert.AreEqual(new[] { "Market" }, LostNames(set));
            set.areas[0].namePrefix = "SM_Road";
            set.Save(Project, Local);
            CollectionAssert.AreEqual(new[] { "Market" }, LostNames(set));
            set.areas.Clear();
            set.Save(Project, Local);
            CollectionAssert.AreEqual(new[] { "Market" }, LostNames(set));
            CollectionAssert.AreEqual(new[] { "Market" }, LostNames(Load()));
        }

        // Changes discarded and a teammate's file pulled before the window looked: no moment without a file, so no offer. What
        // was here is not written over all the same.
        [Test]
        public void AnotherFileInThePlaceOfMineLeavesMineAside()
        {
            With("Street", "Market").Save(Project, Local);
            Assert.IsFalse(Load().ReplacedKept);
            WriteOutside(With("Street", "Theirs"));
            var set = Load();
            Assert.IsNull(set.Lost);
            Assert.IsTrue(set.ReplacedKept);
            StringAssert.Contains("Market", File.ReadAllText(Replaced().Single()));

            WriteOutside(With("Street", "Theirs", "More"));
            Assert.IsFalse(Load().ReplacedKept, "Nothing went");
        }

        // The copy held by another program at that very moment: the next save puts it aside before it writes over it.
        [Test]
        public void ACopyHeldWhileAnotherFileCameIsPutAsideByTheNextSave()
        {
            With("Street", "Market").Save(Project, Local);
            WriteOutside(With("Street", "Theirs"));
            ProbeAreaSet set;
            using (Held(LocalFile(ProbeAreaSet.CopyEnding)))
                set = Load();
            CollectionAssert.AreEqual(new[] { "Street", "Theirs" }, Names(set));
            Assert.IsEmpty(Replaced());
            Assert.IsFalse(set.ReplacedKept);

            set.areas.Add(new ProbeArea { name = "Yard" });
            set.Save(Project, Local);
            StringAssert.Contains("Market", File.ReadAllText(Replaced().Single()));
            StringAssert.Contains("Yard", File.ReadAllText(LocalFile(ProbeAreaSet.CopyEnding)));
            set.areas.RemoveAt(0);
            set.Save(Project, Local);
            Assert.AreEqual(1, Replaced().Length, "Once");
        }

        // An edit made since is no reason to put anything aside: the copy is held against the areas as they were read.
        [Test]
        public void ACopyHeldThatLacksNothingIsNotPutAside()
        {
            With("Street").Save(Project, Local);
            WriteOutside(With("Street", "Theirs"));
            ProbeAreaSet set;
            using (Held(LocalFile(ProbeAreaSet.CopyEnding)))
                set = Load();
            set.areas.RemoveAt(0);
            set.Save(Project, Local);
            Assert.IsEmpty(Replaced());
        }

        // An older version left a file with no areas under Library/: it takes no one's place.
        [Test]
        public void AnEmptyOldFileDoesNotHideALoss()
        {
            Directory.CreateDirectory(Local);
            File.WriteAllText(LocalFile(""), JsonUtility.ToJson(With()));
            var set = Load();
            set.areas.Add(new ProbeArea { name = "Street" });
            set.Save(Project, Local);
            File.Delete(ProjectFile);
            CollectionAssert.AreEqual(new[] { "Street" }, LostNames(Load()));
        }

        // An Undo of the restore: offered again, on disk too, and a Redo ends the offer.
        [Test]
        public void ARestoreTakenBackIsOfferedAgain()
        {
            With("Street").Save(Project, Local);
            File.Delete(ProjectFile);
            var set = Load();
            set.TakeLost();
            set.areas[0].enabled = false;
            set.Save(Project, Local);

            set.areas.Clear();
            set.LostIsTaken = false;
            set.Save(Project, Local);
            Assert.IsTrue(set.LostNow().Single().enabled, "As it was lost, not as it was edited after");
            CollectionAssert.AreEqual(new[] { "Street" }, LostNames(Load()));

            set.TakeLost();
            set.Save(Project, Local);
            Assert.IsNull(Load().Lost);
        }

        // The last word counts: areas left once and taken back later, by a Redo or with others lost after them, are the user's again.
        [TestCase(false)]
        [TestCase(true)]
        public void AreasTakenBackAfterTheyWereLeftAreOfferedWhenLostAgain(bool byRedo)
        {
            With("Street").Save(Project, Local);
            File.Delete(ProjectFile);
            var set = Load();
            set.LeaveLost(Local);
            if (byRedo)
            {
                // What a Redo of the restore, undone before the answer, puts into the set.
                set.areas.AddRange(With("Street").areas);
                set.LostIsTaken = true;
                set.Save(Project, Local);
                set.areas.Clear();
                set.LostIsTaken = false;
                CollectionAssert.AreEqual(new[] { "Street" }, LostNames(set), "Undone once more, offered once more");
                set.TakeLost();
            }
            else
            {
                With("Street", "Yard").Save(Project, Local);
                File.Delete(ProjectFile);
                set = Load();
                set.TakeLost();
                set.areas.RemoveAt(1);
            }
            set.Save(Project, Local);
            Assert.IsFalse(File.Exists(LocalFile(ProbeAreaSet.AnsweredEnding)));
            File.Delete(ProjectFile);
            CollectionAssert.AreEqual(new[] { "Street" }, LostNames(Load()));
        }

        // Undone while another program held the copy the restore had just written, or an earlier answer: the offer is on disk
        // all the same.
        [TestCase(ProbeAreaSet.CopyEnding)]
        [TestCase(ProbeAreaSet.AnsweredEnding)]
        public void ARestoreTakenBackWhileAFileIsHeldIsOfferedAgain(string held)
        {
            With("Old").Save(Project, Local);
            File.Delete(ProjectFile);
            Load().LeaveLost(Local);
            With("Street").Save(Project, Local);
            File.Delete(ProjectFile);
            var set = Load();
            set.TakeLost();
            set.Save(Project, Local);
            set.areas.Clear();
            set.LostIsTaken = false;
            if (held == ProbeAreaSet.AnsweredEnding)
                LogAssert.Expect(LogType.Error, new Regex("could not read"));
            using (Held(LocalFile(held)))
                set.Save(Project, Local);
            CollectionAssert.AreEqual(new[] { "Street" }, LostNames(Load()));
        }

        // Put back, undone, left, put back by a Redo whose save met a held file, and undone again: the offer that stands is one
        // the earlier answer says nothing of.
        [TestCase(false)]
        [TestCase(true)]
        public void AnOfferAnUndoBroughtBackOutlivesTheEarlierAnswer(bool projectHeld)
        {
            With("Street").Save(Project, Local);
            File.Delete(ProjectFile);
            var set = Load();
            set.Save(Project, Local);
            set.LeaveLost(Local);
            set.areas.AddRange(With("Street").areas);
            set.LostIsTaken = true;
            using (Held(projectHeld ? ProjectFile : LocalFile(ProbeAreaSet.CopyEnding)))
            {
                if (projectHeld)
                    Assert.That(() => set.Save(Project, Local), Throws.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>());
                else
                    set.Save(Project, Local);
            }
            set.areas.Clear();
            set.LostIsTaken = false;
            set.Save(Project, Local);
            CollectionAssert.AreEqual(new[] { "Street" }, LostNames(set));
            CollectionAssert.AreEqual(new[] { "Street" }, LostNames(Load()));
        }

        // The restored areas are in the project and not in the copy yet: until they are, the offer's file keeps them for a
        // second loss.
        [Test]
        public void AreasPutBackWhileTheCopyIsHeldAreStillHereWhenLostAgain()
        {
            With("Street").Save(Project, Local);
            File.Delete(ProjectFile);
            var set = Load();
            set.areas.AddRange(With("Yard").areas);
            set.Save(Project, Local);
            using (Held(LocalFile(ProbeAreaSet.CopyEnding)))
            {
                set.TakeLost();
                set.Save(Project, Local);
                Assert.IsNull(Load().Lost, "The project has them");
            }
            File.Delete(ProjectFile);
            CollectionAssert.AreEquivalent(new[] { "Street", "Yard" }, LostNames(Load()));
        }

        // Restored while the project's file could not be written: the next save that goes through ends the offer.
        [Test]
        public void ARestoreSavedLaterEndsTheOfferToo()
        {
            With("Street").Save(Project, Local);
            File.Delete(ProjectFile);
            var set = Load();
            Directory.CreateDirectory(ProjectFile);
            set.TakeLost();
            Assert.That(() => set.Save(Project, Local), Throws.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>());
            Assert.IsTrue(File.Exists(LocalFile(ProbeAreaSet.LostEnding)));

            Directory.Delete(ProjectFile);
            set.Save(Project, Local);
            set.areas.Clear();
            Assert.IsEmpty(set.LostNow());
            set.Save(Project, Local);
            Assert.IsNull(Load().Lost, "Deleted by the user after the restore");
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
            using (Held(ProjectFile))
            {
                LogAssert.Expect(LogType.Error, new Regex("could not read"));
                Assert.IsNull(Load().Lost);
            }
            Assert.IsFalse(File.Exists(LocalFile(ProbeAreaSet.LostEnding)));
            CollectionAssert.AreEqual(new[] { "Street" }, Names(Load()));
        }

        // The copy held by another program as the scene is opened: a save of the scene without the areas does not take its place.
        [Test]
        public void ACopyHeldWhileItWasAskedForIsOfferedByTheNextSave()
        {
            With("Street").Save(Project, Local);
            File.Delete(ProjectFile);
            ProbeAreaSet set;
            using (Held(LocalFile(ProbeAreaSet.CopyEnding)))
            {
                LogAssert.Expect(LogType.Error, new Regex("could not read"));
                set = Load();
                Assert.IsNull(set.Lost);
            }
            set.TakeStructureByDefault();
            set.Save(Project, Local);
            CollectionAssert.AreEqual(new[] { "Street" }, LostNames(set));
            CollectionAssert.AreEqual(new[] { "Street" }, LostNames(Load()));
        }

        // The project's file held as the scene is opened, then put aside by a save: its areas are offered from the copy.
        [Test]
        public void AFilePutAsideUnreadIsALoss()
        {
            With("Street").Save(Project, Local);
            ProbeAreaSet set;
            using (Held(ProjectFile))
            {
                LogAssert.Expect(LogType.Error, new Regex("could not read"));
                set = Load();
            }
            set.TakeStructureByDefault();
            set.Save(Project, Local);
            CollectionAssert.AreEqual(new[] { "Street" }, LostNames(set));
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
