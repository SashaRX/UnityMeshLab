using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab.Tests
{
    public sealed class ProbeGroupsOverviewTests
    {
        private Scene scene;

        [SetUp]
        public void SetUp() => scene = EditorSceneManager.NewPreviewScene();

        [TearDown]
        public void TearDown() => EditorSceneManager.ClosePreviewScene(scene);

        [Test]
        public void EveryGroupIsListedWithItsRoomsAndTheProbesItSharesWithAnother()
        {
            var lobby = Group("Probes_Lobby_GroupsTest", new Vector3(10f, 0f, 0f),
                new[] { new Vector3(0f, 1f, 0f), new Vector3(1f, 1f, 0f), new Vector3(30f, 1f, 0f) });
            // Two of its probes sit on top of the lobby's: an old set left in place.
            var old = Group("Probes_Old_GroupsTest", Vector3.zero,
                new[] { new Vector3(10.05f, 1f, 0f), new Vector3(11f, 1.1f, 0f), new Vector3(50f, 1f, 0f), new Vector3(50.05f, 1f, 0f) });
            var off = Group("Probes_Off_GroupsTest", Vector3.zero, new[] { new Vector3(10f, 1f, 0f) });
            off.gameObject.SetActive(false);
            var rooms = new List<(string room, ProbeTurnedBox box)> { ("Area_Lobby", new Bounds(new Vector3(10.5f, 1f, 0f), new Vector3(4f, 4f, 4f))) };

            var groups = ProbeGroupsOverview.Read(scene, rooms);
            Assert.AreEqual(3, groups.Count);

            var lobbyInfo = groups.Single(info => info.group == lobby);
            Assert.AreEqual(3, lobbyInfo.Count);
            Assert.Less((new Vector3(10f, 1f, 0f) - lobbyInfo.positions[0]).magnitude, 1e-2f, "World positions");
            CollectionAssert.AreEqual(new[] { ("Area_Lobby", 2) }, lobbyInfo.rooms);
            Assert.AreEqual(1, lobbyInfo.outsideRooms);
            Assert.AreEqual(2, lobbyInfo.sharedWithOthers);
            CollectionAssert.AreEqual(new[] { "Probes_Old_GroupsTest" }, lobbyInfo.overlapsWith);

            var oldInfo = groups.Single(info => info.group == old);
            Assert.AreEqual(2, oldInfo.sharedWithOthers);
            Assert.AreEqual(2, oldInfo.duplicatesInside, "Its own two probes 5 cm apart");

            var offInfo = groups.Single(info => info.group == off);
            Assert.IsFalse(offInfo.active);
            Assert.AreEqual(0, offInfo.sharedWithOthers, "A group that is off is not baked and not compared");
            CollectionAssert.DoesNotContain(lobbyInfo.overlapsWith, "Probes_Off_GroupsTest");
        }

        [Test]
        public void GroupsReadInStepsAreDescribedOnAWorkerByWhatWasRead()
        {
            var lobby = Group("Probes_Lobby_StepsTest", Vector3.zero, new[] { new Vector3(0f, 1f, 0f), new Vector3(1f, 1f, 0f) });
            var old = Group("Probes_Old_StepsTest", Vector3.zero, new[] { new Vector3(0.05f, 1f, 0f) });
            List<ProbeGroupInfo> read = null;
            ProbeSceneStructureReader.RunToEnd(ProbeGroupsOverview.GroupsSteps(scene, groups => read = groups));
            Assert.AreEqual(2, read.Count);
            var rooms = new List<(string room, ProbeTurnedBox box)> { ("Area_Lobby", new Bounds(new Vector3(0f, 1f, 0f), Vector3.one)) };

            Dictionary<ProbeGroupInfo, List<int>> copies = null;
            System.Threading.Tasks.Task.Run(() =>
            {
                ProbeGroupsOverview.Describe(read, rooms);
                copies = ProbeGroupsOverview.Duplicates(read);
            }).Wait();

            var lobbyInfo = read.Single(info => info.group == lobby);
            CollectionAssert.AreEqual(new[] { ("Area_Lobby", 1) }, lobbyInfo.rooms);
            CollectionAssert.AreEqual(new[] { "Probes_Old_StepsTest" }, lobbyInfo.overlapsWith);
            CollectionAssert.AreEqual(new[] { 0 }, copies[read.Single(info => info.group == old)]);
        }

        [Test]
        public void AGroupMovedToAnotherSceneDuringTheReadIsNotThisScenes()
        {
            var stays = Group("Probes_Stays_StepsTest", Vector3.zero, new[] { Vector3.zero });
            var leaves = Group("Probes_Leaves_StepsTest", Vector3.zero, new[] { Vector3.one });
            var other = EditorSceneManager.NewPreviewScene();
            try
            {
                List<ProbeGroupInfo> read = null;
                using (var steps = ProbeGroupsOverview.GroupsSteps(scene, groups => read = groups))
                {
                    // The roots are walked first: the group leaves before its probes are read.
                    Assert.IsTrue(steps.MoveNext());
                    SceneManager.MoveGameObjectToScene(leaves.gameObject, other);
                    while (steps.MoveNext()) { }
                }
                CollectionAssert.AreEqual(new[] { stays }, read.Select(info => info.group));

                read = ProbeGroupsOverview.Read(scene, new List<(string room, ProbeTurnedBox box)>());
                Assert.IsTrue(ProbeGroupsOverview.StillIn(scene, read));
                SceneManager.MoveGameObjectToScene(stays.gameObject, other);
                Assert.IsFalse(ProbeGroupsOverview.StillIn(scene, read), "A list with a group gone to another scene is read again");
            }
            finally { EditorSceneManager.ClosePreviewScene(other); }
        }

        [Test]
        public void AReadTakenInAnotherSceneAfterACancelIsReadAgainOnItsOwn()
        {
            var other = EditorSceneManager.NewPreviewScene();
            try
            {
                var tool = new LightProbesTool();
                tool.GroupsReadNotTaken(UiJobOutcome.Cancelled, null, other);
                Assert.IsTrue(tool.DeclinesGroupsOf(other), "A cancelled read is not asked for again by the next frame");

                tool.TakeGroups(scene, new List<ProbeGroupInfo>(), new Dictionary<ProbeGroupInfo, List<int>>());
                Assert.IsFalse(tool.DeclinesGroupsOf(scene), "The list taken in another scene follows its Undo steps again");
                Assert.IsFalse(tool.DeclinesGroupsOf(other));
            }
            finally { EditorSceneManager.ClosePreviewScene(other); }
        }

        [Test]
        public void AGroupWithItsComponentOffCanBeEnabledOnAnActiveObject()
        {
            var group = Group("Probes_ComponentOff_GroupsTest", Vector3.zero, new[] { Vector3.zero });
            group.enabled = false;
            var info = ProbeGroupsOverview.Read(scene, new List<(string room, ProbeTurnedBox box)>()).Single(item => item.group == group);
            Assert.IsFalse(info.active, "The component is off: not baked");

            var tool = new LightProbesTool();
            tool.SetGroupActive(group, true);
            Assert.IsTrue(group.isActiveAndEnabled);
        }

        [Test]
        public void AGroupWithoutProbesIsListedAtItsPlace()
        {
            var empty = Group("Probes_Empty_GroupsTest", new Vector3(3f, 4f, 5f), new Vector3[0]);
            var info = ProbeGroupsOverview.Read(scene, new List<(string room, ProbeTurnedBox box)>()).Single(item => item.group == empty);
            Assert.AreEqual(0, info.Count);
            Assert.Less((new Vector3(3f, 4f, 5f) - info.bounds.center).magnitude, 1e-2f);
            Assert.IsEmpty(info.rooms);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void InactiveParentPreventsChangingTheGroup(bool childActive)
        {
            var parent = new GameObject("Parent");
            SceneManager.MoveGameObjectToScene(parent, scene);
            var group = Group("Child", Vector3.zero, new[] { Vector3.zero });
            group.transform.SetParent(parent.transform);
            group.gameObject.SetActive(childActive);
            group.enabled = false;
            parent.SetActive(false);

            new LightProbesTool().SetGroupActive(group, true);

            Assert.AreEqual(childActive, group.gameObject.activeSelf);
            Assert.IsFalse(group.enabled);
        }

        private LightProbeGroup Group(string name, Vector3 position, Vector3[] local)
        {
            var gameObject = new GameObject(name);
            SceneManager.MoveGameObjectToScene(gameObject, scene);
            gameObject.transform.position = position;
            var group = gameObject.AddComponent<LightProbeGroup>();
            group.probePositions = local;
            return group;
        }

        [Test]
        public void TheGroupsListIsOrderedByTheColumnClicked()
        {
            var few = new ProbeGroupInfo { positions = new Vector3[2] };
            var many = new ProbeGroupInfo { positions = new Vector3[9] };
            var alsoFew = new ProbeGroupInfo { positions = new Vector3[2] };
            var rows = new List<(ProbeGroupInfo info, int index)> { (few, 0), (many, 1), (alsoFew, 2) };

            rows.Sort((a, b) => LightProbesTool.CompareGroups(a, b, new UiSort { by = "Probes", descending = true }));
            CollectionAssert.AreEqual(new[] { 1, 0, 2 }, rows.Select(row => row.index), "The most probes first; equal ones as the scene has them");

            rows.Sort((a, b) => LightProbesTool.CompareGroups(a, b, new UiSort { by = "Probes" }));
            CollectionAssert.AreEqual(new[] { 0, 2, 1 }, rows.Select(row => row.index));

            rows.Sort((a, b) => LightProbesTool.CompareGroups(a, b, default));
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, rows.Select(row => row.index), "Not ordered: as the scene has them");
        }

        // The Groups step names the groups that hold copies from the list it read: one deleted since is left out, not asked.
        [Test]
        public void AGroupDeletedSinceTheListWasReadHoldsNoCopies()
        {
            var stands = new GameObject("Stands").AddComponent<LightProbeGroup>();
            var deleted = new GameObject("Deleted").AddComponent<LightProbeGroup>();
            var copies = new Dictionary<ProbeGroupInfo, List<int>>
            {
                [new ProbeGroupInfo { group = deleted, name = "Deleted" }] = new List<int> { 0 },
                [new ProbeGroupInfo { group = stands, name = "Stands" }] = new List<int> { 1, 2 },
            };
            Object.DestroyImmediate(deleted.gameObject);
            try { CollectionAssert.AreEqual(new[] { ("Stands", 2) }, LightProbesTool.StandingCopies(copies)); }
            finally { Object.DestroyImmediate(stands.gameObject); }
        }
    }
}
