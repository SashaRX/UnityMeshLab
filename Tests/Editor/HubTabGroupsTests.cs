using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    // The hub's two rows of tabs: which tab stands in which group, and what a press on a group opens.
    public class HubTabGroupsTests
    {
        // A project's own tabs are discovered too, and stand in the last group.
        static List<string> DiscoveredIds() => MeshLabModuleRegistry.ToolTypes().Where(type => type.Assembly == typeof(UvToolHub).Assembly)
            .Select(type => MeshLabModuleRegistry.Metadata(type)?.Id).Where(id => id != null).ToList();

        [Test]
        public void EveryTabOfMeshLabHasItsGroup()
        {
            var homeless = DiscoveredIds().Where(id => HubTabGroups.Info(id) == null).ToList();
            Assert.IsEmpty(homeless, "A new tab is added to HubTabGroups with its job in the user's words");
        }

        [Test]
        public void EveryTabTheTableNamesExists()
        {
            var ids = DiscoveredIds();
            var unknown = HubTabGroups.All.SelectMany(group => group.Tabs).Where(tab => !ids.Contains(tab.ToolId)).Select(tab => tab.ToolId).ToList();
            Assert.IsEmpty(unknown);
        }

        [Test]
        public void NoTabAndNoGroupStandsTwice()
        {
            CollectionAssert.AllItemsAreUnique(HubTabGroups.All.Select(group => group.Id).Append(HubTabGroups.OtherId));
            CollectionAssert.AllItemsAreUnique(HubTabGroups.All.SelectMany(group => group.Tabs).Select(tab => tab.ToolId));
        }

        [Test]
        public void EveryTabSaysWhatItIsFor()
        {
            foreach (var tab in HubTabGroups.All.SelectMany(group => group.Tabs))
            {
                Assert.IsNotEmpty(tab.Job, tab.ToolId);
                Assert.IsNotEmpty(tab.About, tab.ToolId);
            }
        }

        [Test]
        public void TheRowsFollowTheTableNotTheHubsOrder()
        {
            var ids = new[] { "visibility", "uv2_transfer", "start", "cleanup" };
            var shown = HubTabGroups.Arrange(ids, _ => false);
            CollectionAssert.AreEqual(new[] { "home", "model", "level" }, shown.Select(group => group.Group.Id));
            CollectionAssert.AreEqual(new[] { 3, 1 }, shown[1].Tools, "Cleanup comes before UV2 Transfer");
        }

        [Test]
        public void AGroupWithNothingToShowIsLeftOut()
        {
            var ids = new[] { "cleanup", "diagnostics" };
            var shown = HubTabGroups.Arrange(ids, index => ids[index] == "diagnostics");
            CollectionAssert.AreEqual(new[] { "model" }, shown.Select(group => group.Group.Id));
        }

        [Test]
        public void ATabOfAProjectsOwnStandsInTheLastGroup()
        {
            var shown = HubTabGroups.Arrange(new[] { "their_tool", "cleanup" }, _ => false);
            Assert.AreEqual(HubTabGroups.OtherId, shown.Last().Group.Id);
            CollectionAssert.AreEqual(new[] { 0 }, shown.Last().Tools);
            Assert.AreEqual(HubTabGroups.OtherId, HubTabGroups.Of("their_tool").Id);
        }

        [Test]
        public void AGroupOpensAtTheTabLastUsedInIt()
        {
            var ids = new[] { "cleanup", "uv2_transfer", "visibility" };
            var model = HubTabGroups.Arrange(ids, _ => false)[0];
            Assert.AreEqual(1, HubTabGroups.Entry(model, ids, "uv2_transfer"));
            Assert.AreEqual(0, HubTabGroups.Entry(model, ids, null));
            Assert.AreEqual(0, HubTabGroups.Entry(model, ids, "visibility"), "A tab of another group is not this one's");
        }
    }
}
