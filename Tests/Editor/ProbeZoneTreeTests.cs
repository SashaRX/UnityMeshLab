using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeZoneTreeTests
    {
        // Each object as (name, sibling index); the identity the tab would pass is made unique per sibling here.
        static IReadOnlyList<(string name, string identity)> Chain(params (string name, int sibling)[] objects) =>
            objects.Select(o => (o.name, "id" + o.sibling + ":" + o.name)).ToList();

        static IReadOnlyList<(string name, string identity)> Ids(params (string name, string identity)[] objects) => objects;

        static List<ProbeZoneNode> Sample() => ProbeZoneTree.Build(new[]
        {
            Chain(("Level", 0), ("SovietBuilding_A", 0), ("Area_0_1", 0)),
            Chain(("Level", 0), ("SovietBuilding_A", 0), ("Area_0_2", 1)),
            Chain(("Level", 0), ("Univer_A", 1), ("Area_0_1", 0)),
            Chain(("Area_Service", 1)),
            Chain(("Area_Service", 1), ("Area_Service_Inner", 0)),
        });

        static ProbeZoneNode Find(IEnumerable<ProbeZoneNode> nodes, string label) =>
            nodes.Select(node => node.label == label ? node : Find(node.children, label)).FirstOrDefault(found => found != null);

        [Test]
        public void RoomsSitUnderTheObjectsThatHoldThemInHierarchyOrder()
        {
            var roots = Sample();
            Assert.AreEqual(new[] { "Level", "Area_Service" }, roots.Select(node => node.name).ToArray());
            var level = roots[0];
            Assert.IsNull(level.zone);
            Assert.AreEqual(new[] { "SovietBuilding_A", "Univer_A" }, level.children.Select(node => node.name).ToArray());
            Assert.AreEqual("Level/SovietBuilding_A/Area_0_2", level.children[0].children[1].label);
            Assert.AreEqual("Area_0_2", level.children[0].children[1].zone);
        }

        [Test]
        public void ARoomCanHoldRooms()
        {
            var service = Sample()[1];
            Assert.AreEqual("Area_Service", service.zone);
            Assert.AreEqual(new[] { "Area_Service", "Area_Service_Inner" }, ProbeZoneTree.ZonesUnder(service).ToArray());
        }

        [Test]
        public void ARoomNameInTwoBuildingsIsTickedOnce()
        {
            Assert.AreEqual(new[] { "Area_0_1", "Area_0_2" }, ProbeZoneTree.ZonesUnder(Sample()[0]).ToArray());
        }

        [Test]
        public void AFilterKeepsMatchingRoomsAndTheGroupsAboveThem()
        {
            var kept = ProbeZoneTree.Filter(Sample(), zone => zone.EndsWith("_2") || zone == "Area_Service_Inner");
            Assert.AreEqual(2, kept.Count);
            Assert.AreEqual(new[] { "SovietBuilding_A" }, kept[0].children.Select(node => node.name).ToArray());
            Assert.AreEqual(new[] { "Area_0_2" }, ProbeZoneTree.ZonesUnder(kept[0]).ToArray());
            Assert.IsNull(kept[1].zone, "a room that fails the filter stays only as the group of the rooms that pass");
            Assert.AreEqual(new[] { "Area_Service_Inner" }, ProbeZoneTree.ZonesUnder(kept[1]).ToArray());
        }

        [Test]
        public void ASlashInANameNeverMakesTwoGroupsOne()
        {
            var roots = ProbeZoneTree.Build(new[]
            {
                Ids(("A/B", "A/B"), ("Area_1", "Area_1")),
                Ids(("A", "A"), ("B", "B"), ("Area_2", "Area_2")),
            });
            Assert.AreEqual(2, roots.Count);
            var slashed = roots[0];
            var nested = roots[1].children[0];
            Assert.AreNotEqual(slashed.path, nested.path);
            var rows = ProbeZoneTree.Rows(roots, node => node.path == slashed.path);
            Assert.IsFalse(rows.Any(row => row.node.zone == "Area_1"));
            Assert.IsTrue(rows.Any(row => row.node.zone == "Area_2"), "folding A/B leaves A > B open");
        }

        [Test]
        public void AFoldStaysWithItsObjectWhenSiblingsAreReordered()
        {
            var before = ProbeZoneTree.Build(new[]
            {
                Ids(("Building", "GID-A"), ("Area_1", "GID-1")),
                Ids(("Building", "GID-B"), ("Area_2", "GID-2")),
            });
            string folded = before[0].path;
            // The same two objects after the second was moved above the first.
            var after = ProbeZoneTree.Build(new[]
            {
                Ids(("Building", "GID-B"), ("Area_2", "GID-2")),
                Ids(("Building", "GID-A"), ("Area_1", "GID-1")),
            });
            var rows = ProbeZoneTree.Rows(after, node => node.path == folded);
            Assert.IsFalse(rows.Any(row => row.node.zone == "Area_1"), "the Building folded before is still folded");
            Assert.IsTrue(rows.Any(row => row.node.zone == "Area_2"), "the other Building stays open");
        }

        [Test]
        public void AFoldedGroupHidesItsRows()
        {
            var roots = Sample();
            Assert.AreEqual(8, ProbeZoneTree.Rows(roots, node => false).Count);
            string folded = Find(roots, "Level/SovietBuilding_A").path;
            var rows = ProbeZoneTree.Rows(roots, node => node.path == folded);
            Assert.AreEqual(6, rows.Count);
            Assert.AreEqual(2, rows.First(row => row.node.label == "Level/Univer_A/Area_0_1").depth);
        }

        [Test]
        public void SiblingsOfOneNameStayTwoGroups()
        {
            var roots = ProbeZoneTree.Build(new[]
            {
                Chain(("Building", 0), ("Area_1", 0)),
                Chain(("Building", 1), ("Area_2", 0)),
            });
            Assert.AreEqual(2, roots.Count, "two objects named Building under the scene root, as in the Hierarchy");
            Assert.AreNotEqual(roots[0].path, roots[1].path);
            Assert.AreEqual(new[] { "Area_1" }, ProbeZoneTree.ZonesUnder(roots[0]).ToArray());
            var rows = ProbeZoneTree.Rows(roots, node => node.path == roots[0].path);
            Assert.IsFalse(rows.Any(row => row.node.zone == "Area_1"));
            Assert.IsTrue(rows.Any(row => row.node.zone == "Area_2"), "folding one Building leaves the other open");
        }
    }
}
