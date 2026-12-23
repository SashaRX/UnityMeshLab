using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    // The one question before a save overwrites FBX files: the rows it lists and what each answer saves.
    public class FbxOverwritePromptTests
    {
        [TearDown]
        public void ForgetAnswer() => FbxOverwritePrompt.Answer = null;

        static FbxOverwriteRow Row(string path, int meshes, params string[] placed)
            => new FbxOverwriteRow { path = path, meshes = meshes, instances = placed.ToList() };

        [Test]
        public void AFileListedTwiceIsOneRowWithItsMeshesAddedUp()
        {
            // Both groups of one file are given the one list the look at the scenes found for it.
            var placed = new List<string> { "A (Level)", "A (1) (Level)" };
            var choice = new FbxOverwriteChoice(new[]
            {
                new FbxOverwriteRow { path = "Assets/A.fbx", meshes = 2, instances = placed },
                new FbxOverwriteRow { path = "assets/a.FBX", meshes = 3, instances = placed },
                Row("Assets/B.fbx", 1),
            });
            Assert.AreEqual(2, choice.rows.Count);
            var a = choice.rows.Single(r => r.FileName == "A.fbx");
            Assert.AreEqual(5, a.meshes);
            Assert.AreEqual(2, a.instances.Count);
            Assert.IsTrue(a.SeveralInstances);
        }

        [Test]
        public void TwoObjectsOfOneNameStayTwoPlacements()
        {
            var placed = new List<string> { "Chair (Level)", "Chair (Level)" };
            var choice = new FbxOverwriteChoice(new[]
            {
                new FbxOverwriteRow { path = "Assets/Chair.fbx", meshes = 1, instances = placed },
                new FbxOverwriteRow { path = "Assets/Chair.fbx", meshes = 1, instances = placed },
            });
            Assert.AreEqual(2, choice.rows.Single().instances.Count);
            Assert.IsTrue(choice.rows.Single().SeveralInstances);
        }

        [Test]
        public void AnUncountedFileStaysUncountedWhenMerged()
        {
            var choice = new FbxOverwriteChoice(new[] { Row("Assets/A.fbx", -1), Row("Assets/A.fbx", 4) });
            Assert.AreEqual(-1, choice.rows.Single().meshes);
        }

        [Test]
        public void EveryFileStartsTickedAndTheTicksDecideSaveSelected()
        {
            var choice = new FbxOverwriteChoice(new[] { Row("Assets/A.fbx", 1), Row("Assets/B.fbx", 1), Row("Assets/C.fbx", 1) });
            Assert.IsTrue(choice.AllPicked);
            Assert.IsNull(choice.SelectedBlockedBy);
            choice.rows[1].save = false;
            Assert.AreEqual(2, choice.Picked);
            CollectionAssert.AreEquivalent(new[] { "Assets/A.fbx", "Assets/C.fbx" }, choice.Selected());
            CollectionAssert.AreEquivalent(new[] { "Assets/A.fbx", "Assets/B.fbx", "Assets/C.fbx" }, choice.All());

            choice.PickAll(false);
            Assert.AreEqual(0, choice.Picked);
            Assert.IsNotNull(choice.SelectedBlockedBy, "Save Selected is off with nothing ticked");
            Assert.IsEmpty(choice.Selected());
            choice.PickAll(true);
            Assert.IsTrue(choice.AllPicked);
        }

        [Test]
        public void TheSummaryNamesTheFilesPlacedSeveralTimes()
        {
            var one = new FbxOverwriteChoice(new[] { Row("Assets/A.fbx", 1, "A (L)") });
            StringAssert.Contains("1 FBX file", one.Summary);
            StringAssert.DoesNotContain("several", one.Summary);

            var several = new FbxOverwriteChoice(new[] { Row("Assets/A.fbx", 1, "A (L)", "A (1) (L)"), Row("Assets/B.fbx", 1) });
            StringAssert.Contains("2 FBX files", several.Summary);
            StringAssert.Contains("placed several times", several.Summary);

            // A colour variant may have only its prefab there.
            var prefab = new FbxOverwriteChoice(new[] { Row("Assets/A.fbx", 1), Row("Assets/A_Red.prefab", 1) });
            StringAssert.Contains("replaces 2 files on disk", prefab.Summary);
        }

        [Test]
        public void AskReturnsWhatTheAnswerPicksAndNothingOnCancel()
        {
            FbxOverwriteChoice offered = null;
            FbxOverwritePrompt.Answer = choice => { offered = choice; return new HashSet<string> { "Assets/B.fbx" }; };
            var picked = FbxOverwritePrompt.Ask("Overwrite FBX", "UV2", new[] { ("Assets/A.fbx", 2), ("Assets/B.fbx", 3) });
            Assert.AreEqual(2, offered.rows.Count);
            CollectionAssert.AreEquivalent(new[] { "Assets/B.fbx" }, picked);

            FbxOverwritePrompt.Answer = _ => null;
            Assert.IsEmpty(FbxOverwritePrompt.Ask("Overwrite FBX", "UV2", new[] { ("Assets/A.fbx", 2) }));
        }

        [Test]
        public void AskWithNoFilesAsksNothing()
        {
            bool asked = false;
            FbxOverwritePrompt.Answer = _ => { asked = true; return null; };
            Assert.IsEmpty(FbxOverwritePrompt.Ask("Overwrite FBX", "UV2", new (string, int)[0]));
            Assert.IsFalse(asked);
        }

        [Test]
        public void AWholeSaveOffersNoPickAndTakesEveryFileOrNone()
        {
            FbxOverwriteChoice offered = null;
            FbxOverwritePrompt.Answer = choice => { offered = choice; return choice.Selected(); };
            var files = new[] { ("Assets/A.fbx", 1), ("Assets/B.fbx", 1) };
            var picked = FbxOverwritePrompt.Ask("Overwrite FBX", "normals", files, partial: false);
            Assert.IsFalse(offered.Picks);
            CollectionAssert.AreEquivalent(new[] { "Assets/A.fbx", "Assets/B.fbx" }, picked);

            // An answer of some files only is no answer a whole save can take: it saves none.
            FbxOverwritePrompt.Answer = _ => new HashSet<string> { "Assets/A.fbx" };
            Assert.IsEmpty(FbxOverwritePrompt.Ask("Overwrite FBX", "normals", files, partial: false));
        }

        [Test]
        public void OneFileAloneIsNoPick()
        {
            Assert.IsFalse(new FbxOverwriteChoice(new[] { Row("Assets/A.fbx", 1) }).Picks, "Save Selected (1) beside Save All (1) would say one thing twice");
            Assert.IsTrue(new FbxOverwriteChoice(new[] { Row("Assets/A.fbx", 1), Row("Assets/B.fbx", 1) }).Picks);
        }

        [Test]
        public void WhatASaveTakesOutOfTheFileReachesTheQuestion()
        {
            FbxOverwriteChoice offered = null;
            FbxOverwritePrompt.Answer = choice => { offered = choice; return null; };
            FbxOverwritePrompt.Ask("Overwrite FBX", "one mesh", new[] { ("Assets/A.fbx", -1) }, loses: "Removed from the file: 2 LOD levels.");
            Assert.AreEqual("Removed from the file: 2 LOD levels.", offered.Loses);
            FbxOverwritePrompt.Ask("Overwrite FBX", "UV2", new[] { ("Assets/A.fbx", 1) });
            Assert.IsNull(offered.Loses, "A save that takes nothing out says nothing");
        }

        [Test]
        public void AModelNotPlacedInTheOpenScenesHasNoInstances()
        {
            var found = FbxOverwritePrompt.InstancesInOpenScenes(new[] { "Assets/__NoSuchModel__.fbx" });
            Assert.IsFalse(found.ContainsKey("Assets/__NoSuchModel__.fbx"));
        }
    }
}
