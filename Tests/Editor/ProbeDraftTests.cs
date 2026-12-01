using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeDraftTests
    {
        private readonly List<Object> _created = new List<Object>();
        private string _folder;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "MeshLabProbeDraft_" + System.Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var created in _created.Where(created => created != null))
                Object.DestroyImmediate(created);
            _created.Clear();
            if (Directory.Exists(_folder))
                Directory.Delete(_folder, true);
        }

        [Test]
        public void TheDraftRemembersTheCalculationItTookUntilItIsClearedOrLoadedFromAGroup()
        {
            var draft = Draft();
            Assert.IsTrue(string.IsNullOrEmpty(draft.takenResultId));
            draft.TakeResult(new[] { At(0f), At(1f) }, resultId: "result A");
            Assert.AreEqual("result A", draft.takenResultId);

            var group = new GameObject("Group_TakenTest").AddComponent<LightProbeGroup>();
            _created.Add(group.gameObject);
            group.probePositions = new[] { Vector3.zero, Vector3.one };
            draft.Import(group);
            Assert.IsTrue(string.IsNullOrEmpty(draft.takenResultId), "Loaded from a group: no calculation's probes");

            draft.TakeResult(new[] { At(0f) }, resultId: "result B");
            draft.Clear();
            Assert.IsTrue(string.IsNullOrEmpty(draft.takenResultId));
        }

        [Test]
        public void ARecalculationReplacesOnlyUntouchedGeneratedProbes()
        {
            var draft = Draft();
            Assert.AreEqual(4, draft.TakeResult(new[] { At(0f), At(1f), At(2f), At(3f) }));

            draft.Move(new[] { 1 }, new Vector3(0f, 0f, 5f));
            draft.TogglePin(new[] { 2 });
            int added = draft.Add(new Vector3(9f, 0f, 0f), "Area_A");
            draft.Delete(new[] { 3 });

            // The same places again and one new: 0 is replaced, 1 stays moved, 2 stays pinned, 3 stays empty, 4 comes in.
            Assert.AreEqual(2, draft.TakeResult(new[] { At(0f), At(1f), At(2f), At(3f), At(4f) }));

            Assert.AreEqual(5, draft.probes.Count);
            Assert.AreEqual(1, draft.Count(ProbeDraftOrigin.Moved));
            Assert.AreEqual(1, draft.Count(ProbeDraftOrigin.Added));
            Assert.AreEqual(3, draft.Count(ProbeDraftOrigin.Generated));
            Assert.AreEqual(new Vector3(1f, 0f, 5f), draft.probes.Single(probe => probe.origin == ProbeDraftOrigin.Moved).position);
            Assert.IsTrue(draft.probes.Single(probe => probe.position == new Vector3(2f, 0f, 0f)).pinned);
            Assert.IsFalse(draft.probes.Any(probe => probe.position == new Vector3(3f, 0f, 0f)));
            Assert.IsTrue(draft.probes.Any(probe => probe.position == new Vector3(4f, 0f, 0f)));
            Assert.IsTrue(draft.probes.Any(probe => probe.position == new Vector3(9f, 0f, 0f) && probe.pinned));
            Assert.AreEqual(4, added);
        }

        [Test]
        public void TheRoomsAndTheOpenSpaceReplaceOnlyTheirOwnProbes()
        {
            var draft = Draft();
            ProbeCandidate Open(float x) => new ProbeCandidate { position = new Vector3(x, 0f, 50f), purpose = ProbeCandidatePurpose.OutdoorLow };
            draft.TakeResult(new[] { At(0f), At(1f) });
            Assert.AreEqual(2, draft.TakeResult(new[] { Open(0f), Open(8f) }, true));
            Assert.AreEqual(4, draft.probes.Count);

            // A new lattice leaves the rooms' probes, a new calculation of the rooms leaves the lattice.
            Assert.AreEqual(1, draft.TakeResult(new[] { Open(16f) }, true));
            Assert.AreEqual(3, draft.probes.Count);
            Assert.AreEqual(1, draft.TakeResult(new[] { At(5f) }));
            Assert.AreEqual(2, draft.probes.Count);
            Assert.IsTrue(draft.probes.Any(probe => probe.position == new Vector3(16f, 0f, 50f)));
            Assert.IsTrue(draft.probes.Any(probe => probe.position == new Vector3(5f, 0f, 0f)));
        }

        [Test]
        public void ADeletedProbeLeavesEveryPlaceItStoodEmpty()
        {
            var draft = Draft();
            draft.TakeResult(new[] { At(0f) });
            draft.Move(new[] { 0 }, new Vector3(0f, 2f, 0f));
            draft.Delete(new[] { 0 });

            Assert.AreEqual(0, draft.TakeResult(new[] { At(0f), new ProbeCandidate { position = new Vector3(0f, 2.05f, 0f) } }));
            Assert.IsEmpty(draft.probes);

            draft.Clear();
            Assert.AreEqual(1, draft.TakeResult(new[] { At(0f) }));
        }

        [Test]
        public void PinTogglesTheChosenProbesTogether()
        {
            var draft = Draft();
            draft.TakeResult(new[] { At(0f), At(1f) });
            int version = draft.version;

            draft.TogglePin(new[] { 0 });
            draft.TogglePin(new[] { 0, 1 });
            Assert.IsTrue(draft.probes.All(probe => probe.pinned));
            draft.TogglePin(new[] { 0, 1 });
            Assert.IsTrue(draft.probes.All(probe => !probe.pinned));
            Assert.AreEqual(version + 3, draft.version);
        }

        [Test]
        public void TheDraftIsWrittenToANewGroupInOneUndoStep()
        {
            var draft = Draft();
            draft.TakeResult(new[] { At(0f), At(1f), At(2f) });

            string line = draft.Write("Probes_Test", out var written);
            _created.Add(written.gameObject);

            Assert.AreEqual("Probes_Test", written.name);
            StringAssert.Contains("3 probes", line);
            CollectionAssert.AreEqual(draft.probes.Select(probe => probe.position).ToArray(), World(written));

            Undo.PerformUndo();
            Assert.IsTrue(written == null);
            Assert.IsTrue(draft.writeTarget == null);
            Undo.PerformRedo();
            Assert.IsTrue(draft.writeTarget != null);
            _created.Add(draft.writeTarget.gameObject);
            CollectionAssert.AreEqual(draft.probes.Select(probe => probe.position), World(draft.writeTarget));
        }

        [Test]
        public void AnExistingGroupTakesTheDraftInItsOwnSpace()
        {
            var group = Group("Probes_Old", new Vector3(100f, 0f, 0f), new[] { Vector3.zero, Vector3.up });
            var draft = Draft();
            draft.Import(group);
            Assert.AreEqual(2, draft.Count(ProbeDraftOrigin.Imported));
            Assert.AreEqual(new Vector3(100f, 1f, 0f), draft.probes[1].position);

            draft.Add(new Vector3(100f, 2f, 0f), null);
            draft.Write(null, out var written);

            Assert.AreSame(group, written);
            Assert.AreEqual(3, group.probePositions.Length);
            Assert.AreEqual(new Vector3(0f, 2f, 0f), group.probePositions[2]);

            Undo.PerformUndo();
            Assert.AreEqual(2, group.probePositions.Length);
        }

        [Test]
        public void AnEmptyDraftOrAnotherScenesDraftIsNotWritten()
        {
            var group = Group("Probes_Old", Vector3.zero, new[] { Vector3.zero });
            var empty = Draft();
            empty.writeTarget = group;
            Assert.Throws<System.InvalidOperationException>(() => empty.Write(null, out _));

            var other = Track(ProbeDraft.Create("Assets/Somewhere/Else.unity"));
            other.Add(Vector3.zero, null);
            Assert.IsNotNull(other.WriteTargetError(group));
            Assert.IsNotNull(other.WriteTargetError(null));
            other.writeTarget = group;
            Assert.Throws<System.InvalidOperationException>(() => other.Write(null, out _));
            Assert.AreEqual(1, group.probePositions.Length);
        }

        [Test]
        public void GroupsWithProbesInsideTheAreaAreFound()
        {
            var inside = Group("Probes_Inside", new Vector3(7001f, 0f, 0f), new[] { Vector3.zero });
            var target = Group("Probes_Target", new Vector3(7001f, 0f, 0f), new[] { Vector3.zero });
            Group("Probes_Far", new Vector3(7100f, 0f, 0f), new[] { Vector3.zero });
            var switchedOff = Group("Probes_Off", new Vector3(7001f, 0f, 0f), new[] { Vector3.zero });
            switchedOff.gameObject.SetActive(false);

            var draft = Draft();
            draft.TakeResult(new[] { new ProbeCandidate { position = new Vector3(7000f, 0f, 0f) }, new ProbeCandidate { position = new Vector3(7002f, 0f, 0f) } });

            var found = ProbeDraft.Overlapping(SceneManager.GetActiveScene(), draft.Area(), target);
            CollectionAssert.AreEqual(new[] { inside }, found);
        }

        [Test]
        public void TheDraftSurvivesASaveAndALoad()
        {
            var draft = Track(ProbeDraft.Create("Assets/Scenes/Level: one.unity"));
            draft.TakeResult(new[] { new ProbeCandidate { position = new Vector3(1f, 2f, 3f), purpose = ProbeCandidatePurpose.PortalLow, zone = "Area_A", reason = "door" }, At(5f) });
            draft.Move(new[] { 0 }, Vector3.up);
            draft.Delete(new[] { 1 });
            draft.Save(_folder);
            draft.Save(_folder);

            var loaded = Track(ProbeDraft.Load(_folder, draft.scenePath));

            Assert.AreEqual(draft.scenePath, loaded.scenePath);
            Assert.AreEqual(1, loaded.probes.Count);
            Assert.AreEqual(new Vector3(1f, 3f, 3f), loaded.probes[0].position);
            Assert.AreEqual(new Vector3(1f, 2f, 3f), loaded.probes[0].generatedAt);
            Assert.AreEqual(ProbeCandidatePurpose.PortalLow, loaded.probes[0].purpose);
            Assert.AreEqual(ProbeDraftOrigin.Moved, loaded.probes[0].origin);
            Assert.AreEqual("Area_A", loaded.probes[0].zone);
            Assert.AreEqual("door", loaded.probes[0].reason);
            CollectionAssert.AreEqual(draft.deleted, loaded.deleted);
            Assert.AreEqual(1, Directory.GetFiles(_folder).Length);
        }

        [TestCase("")]
        [TestCase("\"takenResult\":638900000000000000,")]
        public void OlderDraftsKeepTheirProbesWithoutClaimingTheNextRun(string oldMarker)
        {
            const string scene = "Assets/Scenes/Legacy.unity";
            Directory.CreateDirectory(_folder);
            File.WriteAllText(ProbeDraft.PathFor(_folder, scene), "{" + oldMarker
                + "\"probes\":[{\"position\":{\"x\":3,\"y\":0,\"z\":0},\"origin\":2,\"pinned\":true}],\"deleted\":[{\"x\":0,\"y\":1,\"z\":0}]}");
            var draft = Track(ProbeDraft.Load(_folder, scene));
            Assert.IsTrue(string.IsNullOrEmpty(draft.takenResultId));
            var probe = draft.probes.Single();
            Assert.AreEqual(ProbeDraftOrigin.Moved, probe.origin);
            Assert.AreEqual(Vector3.right * 3, probe.position);
            Assert.IsTrue(probe.pinned);
            CollectionAssert.AreEqual(new[] { Vector3.up }, draft.deleted);
        }

        [Test]
        public void ASceneWithoutASavedDraftStartsEmpty()
        {
            var loaded = Track(ProbeDraft.Load(_folder, "Assets/Scenes/New.unity"));

            Assert.IsEmpty(loaded.probes);
            Assert.IsEmpty(loaded.deleted);
            Assert.AreEqual("Assets/Scenes/New.unity", loaded.scenePath);
        }

        [Test]
        public void ADamagedFileIsSetAsideAndTheDraftStartsEmpty()
        {
            const string scene = "Assets/Scenes/Broken.unity";
            string path = ProbeDraft.PathFor(_folder, scene);
            Directory.CreateDirectory(_folder);
            File.WriteAllText(path, "{ \"probes\": 5 }");

            var loaded = Track(ProbeDraft.Load(_folder, scene));

            Assert.IsEmpty(loaded.probes);
            Assert.IsFalse(File.Exists(path));
            Assert.IsTrue(File.Exists(path + ".corrupt"));
        }

        [Test]
        public void ScenesWhosePathsDifferOnlyBySeparatorsKeepSeparateDrafts()
        {
            Assert.AreNotEqual(ProbeDraft.PathFor(_folder, "Assets/A/B.unity"), ProbeDraft.PathFor(_folder, "Assets/A_B.unity"));
            Assert.AreEqual(ProbeDraft.PathFor(_folder, "Assets/A/B.unity"), ProbeDraft.PathFor(_folder, "Assets/A/B.unity"));
            Assert.AreEqual(_folder, Path.GetDirectoryName(ProbeDraft.PathFor(_folder, "Assets/A/B: c?.unity")));
        }

        [Test]
        public void AFileThatCouldNotBeReadIsKeptAsideByTheFirstSave()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor)
                Assert.Ignore("An open file stops a read only on Windows.");
            const string scene = "Assets/Scenes/Held.unity";
            var saved = Track(ProbeDraft.Create(scene));
            saved.Add(new Vector3(1f, 2f, 3f), null);
            saved.Save(_folder);
            string path = ProbeDraft.PathFor(_folder, scene);

            ProbeDraft loaded;
            UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("could not read"));
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                loaded = Track(ProbeDraft.Load(_folder, scene));
            Assert.IsEmpty(loaded.probes);

            loaded.Add(Vector3.zero, null);
            loaded.Save(_folder);
            loaded.Save(_folder);

            Assert.AreEqual(1, Track(ProbeDraft.Load(_folder, scene)).probes.Count);
            var kept = Directory.GetFiles(_folder, "*.unread");
            Assert.AreEqual(1, kept.Length);
            StringAssert.Contains("\"x\": 1.0", File.ReadAllText(kept[0]));
        }

        [Test]
        public void AnArrayFieldIsRequiredWhereverItStands()
        {
            Assert.DoesNotThrow(() => ProbeJsonFile.RequireArray("{ \"name\": \"probes\", \"probes\" :\n [ ] }", "probes"));
            Assert.Throws<InvalidDataException>(() => ProbeJsonFile.RequireArray("{ \"probes\": 5 }", "probes"));
            Assert.Throws<InvalidDataException>(() => ProbeJsonFile.RequireArray("{ \"deleted\": [] }", "probes"));
        }

        [Test]
        public void AnUnsavedScenesDraftIsNotKeptOnDisk()
        {
            var draft = Track(ProbeDraft.Create(""));
            draft.Add(Vector3.one, null);
            draft.Save(_folder);

            Assert.IsFalse(Directory.Exists(_folder));
            Assert.IsEmpty(Track(ProbeDraft.Load(_folder, "")).probes);
        }

        private ProbeDraft Draft() => Track(ProbeDraft.Create(SceneManager.GetActiveScene().path));

        private static ProbeCandidate At(float x) => new ProbeCandidate { position = new Vector3(x, 0f, 0f), purpose = ProbeCandidatePurpose.Corner };

        private static Vector3[] World(LightProbeGroup group) => group.probePositions.Select(local => group.transform.TransformPoint(local)).ToArray();

        private LightProbeGroup Group(string name, Vector3 position, Vector3[] probes)
        {
            var gameObject = Track(new GameObject(name));
            gameObject.transform.position = position;
            var group = gameObject.AddComponent<LightProbeGroup>();
            group.probePositions = probes;
            return group;
        }

        private T Track<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }
    }
}
