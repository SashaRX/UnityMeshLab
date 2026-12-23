// LightProbesWordsTests.cs — what the Light Probes tab says in the places where a wrong word costs the user a calculation or a
// bake: what Calculate takes, how many probes the Scene view shows, what replaces the draft; and the reading of the render
// pipeline's Light Probe System.

using System;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class LightProbesWordsTests
    {
        static string Shown(int farther = 0, int switchedOff = 0, bool drawn = true, bool throughWalls = true) => LightProbesShown.Words(new LightProbesShown.Facts
        {
            probes = 2633, distance = 40f, farther = farther, switchedOff = switchedOff, drawn = drawn, throughWalls = throughWalls,
        });

        [Test]
        public void NothingIsSaidWhileTheSceneViewShowsEveryProbe()
        {
            Assert.IsNull(Shown());
            Assert.IsNull(LightProbesShown.Words(new LightProbesShown.Facts()), "no probes: nothing to show");
        }

        [Test]
        public void TheProbesLeftOutAreCountedWithTheReason()
        {
            Assert.AreEqual("The Scene view shows 120 of 2,633 probes: the rest are farther than 40 m from the view.", Shown(farther: 2513));
            StringAssert.Contains("of a kind or in a room switched off", Shown(switchedOff: 3));
            StringAssert.Contains("Show in Scene is off", Shown(drawn: false));
        }

        // How many a wall hides is not counted: the number is the most there can be, and the walls are named.
        [Test]
        public void WithThroughWallsOffTheWallsAreNamed()
        {
            StringAssert.Contains("no wall, floor or model in front", Shown(throughWalls: false));
            string words = Shown(farther: 2513, throughWalls: false);
            StringAssert.Contains("at most 120 of 2,633", words);
            StringAssert.Contains("behind walls", words);
        }

        [Test]
        public void CalculateNamesTheRoomsItFindsByItself()
        {
            Assert.AreEqual("Calculate 3 Rooms + Open Ground", LightProbesTool.CalculateLabel(3, true));
            Assert.AreEqual("Calculate 1 Room + Open Ground", LightProbesTool.CalculateLabel(1, false));
            Assert.AreEqual("Calculate Rooms Found + Open Ground", LightProbesTool.CalculateLabel(0, true));
            Assert.AreEqual("Calculate Open Ground", LightProbesTool.CalculateLabel(0, false));

            const string ground = "everything outside the rooms";
            string found = LightProbesTool.CalculateWords(0, false, true, ground);
            StringAssert.StartsWith("Finds the rooms from the geometry first.", found);
            StringAssert.Contains("For the open ground alone turn off Rooms from the geometry.", found);
            StringAssert.Contains("No room is ticked: calculates the open ground alone", LightProbesTool.CalculateWords(0, false, false, ground));
            string ticked = LightProbesTool.CalculateWords(2, true, true, ground);
            StringAssert.Contains("Calculates the 2 ticked rooms and the rooms found that the list does not have", ticked);
            StringAssert.DoesNotContain("turn off", ticked);
            StringAssert.StartsWith("Calculates the 2 ticked rooms, then the open ground", LightProbesTool.CalculateWords(2, false, false, ground));
        }

        [Test]
        public void TheRoomsBoxSaysWhatFindsTheRooms()
        {
            StringAssert.Contains("Only the ticked rooms", LightProbesTool.RoomSourcesWords(false, false));
            StringAssert.Contains("by both", LightProbesTool.RoomSourcesWords(true, true));
            StringAssert.Contains("by the hierarchy", LightProbesTool.RoomSourcesWords(true, false));
            StringAssert.Contains("by the geometry", LightProbesTool.RoomSourcesWords(false, true));
        }

        [Test]
        public void TheOldPlacementIsShownToItsAuthorOrWhileItIsOn()
        {
            Assert.IsFalse(LightProbesTool.PlacementShown(byStructure: true, debug: false));
            Assert.IsTrue(LightProbesTool.PlacementShown(byStructure: false, debug: false), "saved with the old way on: it can be turned off");
            Assert.IsTrue(LightProbesTool.PlacementShown(byStructure: true, debug: true));
        }

        [Test]
        public void AGroupThatReplacesTheDraftSaysWhatKeepsItsProbes()
        {
            string words = LightProbesTool.ReplacedByGroupWords("12 probes", 1, "Hall");
            StringAssert.StartsWith("The draft's 12 probes are replaced by the 1 probe of Hall.", words);
            StringAssert.Contains("A later Take Result replaces these too, except the ones you pin", words);
        }

        [Test]
        public void TheRoomsTickedByACalculationAreSaid()
        {
            Assert.IsNull(LightProbesTool.HierarchyRoomsWords(0, "Rooms"));
            string words = LightProbesTool.HierarchyRoomsWords(12, "Rooms from the hierarchy");
            StringAssert.StartsWith("12 rooms were read from the hierarchy and ticked", words);
            StringAssert.Contains("\"Rooms from the hierarchy\" in step 1", words);
        }

        [Test]
        public void TerrainIsSaidBeforeACalculation()
        {
            Assert.IsNull(LightProbesTool.TerrainWords(0));
            StringAssert.Contains("1 Unity Terrain,", LightProbesTool.TerrainWords(1));
            StringAssert.Contains("Add a mesh or box collider", LightProbesTool.TerrainWords(2));
        }

        [Test]
        public void TheGroundOutsideTheRoomsHasOneNameOnScreen()
        {
            Assert.IsNull(LightProbesTool.OnScreen(null));
            Assert.AreEqual("Open ground: not calculated, reading the open ground", LightProbesTool.OnScreen("Open space: not calculated, reading the open space"));
        }

        // The Universal pipeline's asset keeps the setting at its top, the High Definition one inside its settings.
        sealed class TopLevelPipeline : ScriptableObject
        {
            public enum LightProbeSystem { LightProbeGroups, AdaptiveProbeVolumes }

            [SerializeField] internal LightProbeSystem m_LightProbeSystem;
        }

        sealed class NestedPipeline : ScriptableObject
        {
            [Serializable]
            internal struct Settings
            {
                public TopLevelPipeline.LightProbeSystem lightProbeSystem;
            }

            [SerializeField] internal Settings m_RenderPipelineSettings;
        }

        sealed class OtherPipeline : ScriptableObject
        {
        }

        [Test]
        public void AdaptiveProbeVolumesAreReadFromEitherPipelinesAsset()
        {
            var top = ScriptableObject.CreateInstance<TopLevelPipeline>();
            var nested = ScriptableObject.CreateInstance<NestedPipeline>();
            var other = ScriptableObject.CreateInstance<OtherPipeline>();
            try
            {
                Assert.IsFalse(ProbeVolumesSetting.On(null), "the Built-in pipeline has no asset");
                Assert.IsFalse(ProbeVolumesSetting.On(other), "an asset without the setting is not warned of");
                Assert.IsFalse(ProbeVolumesSetting.On(top));
                Assert.IsFalse(ProbeVolumesSetting.On(nested));
                top.m_LightProbeSystem = TopLevelPipeline.LightProbeSystem.AdaptiveProbeVolumes;
                nested.m_RenderPipelineSettings.lightProbeSystem = TopLevelPipeline.LightProbeSystem.AdaptiveProbeVolumes;
                Assert.IsTrue(ProbeVolumesSetting.On(top));
                Assert.IsTrue(ProbeVolumesSetting.On(nested));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(top);
                UnityEngine.Object.DestroyImmediate(nested);
                UnityEngine.Object.DestroyImmediate(other);
            }
        }
    }
}
