using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeGroupsOverviewTests
    {
        private readonly List<GameObject> _created = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            foreach (var created in _created.Where(created => created != null))
                Object.DestroyImmediate(created);
            _created.Clear();
        }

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
            var rooms = new List<(string room, Bounds box)> { ("Area_Lobby", new Bounds(Far + new Vector3(10.5f, 1f, 0f), new Vector3(4f, 4f, 4f))) };

            var groups = ProbeGroupsOverview.Read(SceneManager.GetActiveScene(), rooms)
                .Where(info => info.path.EndsWith("_GroupsTest")).ToList();

            var lobbyInfo = groups.Single(info => info.group == lobby);
            Assert.AreEqual(3, lobbyInfo.Count);
            Assert.Less((Far + new Vector3(10f, 1f, 0f) - lobbyInfo.positions[0]).magnitude, 1e-2f, "World positions");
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
        public void AGroupWithItsComponentOffIsOffAndADraftRemembersTheGroupItWasOpenedFrom()
        {
            var group = Group("Probes_ComponentOff_GroupsTest", Vector3.zero, new[] { Vector3.zero });
            group.enabled = false;
            var info = ProbeGroupsOverview.Read(SceneManager.GetActiveScene(), new List<(string room, Bounds box)>()).Single(item => item.group == group);
            Assert.IsFalse(info.active, "The component is off: not baked");

            var draft = ProbeDraft.Create(SceneManager.GetActiveScene().path);
            try
            {
                draft.Import(group);
                // The id is the group's; resolving it back needs a saved scene, which the test runner's untitled one is not.
                Assert.AreEqual(GlobalObjectId.GetGlobalObjectIdSlow(group).ToString(), draft.importedFrom);
                draft.Clear();
                Assert.IsEmpty(draft.importedFrom);
                Assert.IsNull(ProbeDraft.GroupOf(draft.importedFrom));
            }
            finally
            {
                Object.DestroyImmediate(draft);
            }
        }

        [Test]
        public void AGroupWithoutProbesIsListedAtItsPlace()
        {
            var empty = Group("Probes_Empty_GroupsTest", new Vector3(3f, 4f, 5f), new Vector3[0]);
            var info = ProbeGroupsOverview.Read(SceneManager.GetActiveScene(), new List<(string room, Bounds box)>()).Single(item => item.group == empty);
            Assert.AreEqual(0, info.Count);
            Assert.Less((Far + new Vector3(3f, 4f, 5f) - info.bounds.center).magnitude, 1e-2f);
            Assert.IsEmpty(info.rooms);
        }

        // Far from anything an open scene may hold, so another group of the scene never comes within the duplicate distance.
        private static readonly Vector3 Far = new Vector3(97531.25f, 4321.5f, -86420.75f);

        private LightProbeGroup Group(string name, Vector3 position, Vector3[] local)
        {
            var gameObject = new GameObject(name);
            _created.Add(gameObject);
            gameObject.transform.position = Far + position;
            var group = gameObject.AddComponent<LightProbeGroup>();
            group.probePositions = local;
            return group;
        }
    }
}
