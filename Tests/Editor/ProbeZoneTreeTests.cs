using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeZoneTreeTests
    {
        static List<ProbeZoneNode> Sample() => ProbeZoneTree.Build(new (IReadOnlyList<string>, string)[]
        {
            (new[] { "Level", "SovietBuilding_A" }, "Area_0_1"),
            (new[] { "Level", "SovietBuilding_A" }, "Area_0_2"),
            (new[] { "Level", "Univer_A" }, "Area_0_1"),
            (new string[0], "Area_Service"),
            (new[] { "Area_Service" }, "Area_Service_Inner"),
        });

        [Test]
        public void RoomsSitUnderTheObjectsThatHoldThemInHierarchyOrder()
        {
            var roots = Sample();
            Assert.AreEqual(new[] { "Level", "Area_Service" }, roots.Select(node => node.name).ToArray());
            var level = roots[0];
            Assert.IsNull(level.zone);
            Assert.AreEqual(new[] { "SovietBuilding_A", "Univer_A" }, level.children.Select(node => node.name).ToArray());
            Assert.AreEqual("Level/SovietBuilding_A/Area_0_2", level.children[0].children[1].path);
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
        public void AFoldedGroupHidesItsRows()
        {
            var roots = Sample();
            Assert.AreEqual(9, ProbeZoneTree.Rows(roots, node => false).Count);
            var rows = ProbeZoneTree.Rows(roots, node => node.path == "Level/SovietBuilding_A");
            Assert.AreEqual(7, rows.Count);
            Assert.AreEqual(2, rows.First(row => row.node.path == "Level/Univer_A/Area_0_1").depth);
        }
    }
}
