// LightProbesWordsTests.cs — what the Light Probes tab says in the places where a wrong word costs the user a calculation or a
// bake: what Calculate takes, how many probes the Scene view shows, what replaces the draft; and the reading of the render
// pipeline's Light Probe System.

using System;
using System.IO;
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

        // The room chosen for the list of missing probes limits the refinement: its button says which one, and how to refine all.
        [Test]
        public void ARefinementOfOneRoomNamesIt()
        {
            string words = LightProbesTool.RefinesOneRoomWords("Kitchen");
            StringAssert.Contains("Kitchen", words);
            StringAssert.Contains("Every room", words);
            StringAssert.StartsWith("Only the probes in no room are refined.", LightProbesTool.RefinesOneRoomWords(BakedProbeCheck.Room.Outside.label),
                "The list's entry for the probes outside every room is no room's name");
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
        public void ARunSaysItsStageAsASentence()
        {
            const string rest = ". The editor is not blocked; Cancel stops it.";
            Assert.AreEqual("Reading the triangles" + rest, LightProbesTool.StageWords(null, ProbeRun.TrianglesStage));
            Assert.AreEqual("Preparing" + rest, LightProbesTool.StageWords("", null));
            Assert.AreEqual("Room 3 of 12 (hall_01): placing probes" + rest, LightProbesTool.StageWords("room 3 of 12 (hall_01)", "placing probes"),
                "the room's own name stays as it is");
        }

        [Test]
        public void ADraftsFaultIsCountedInWords()
        {
            Assert.AreEqual("1 duplicate", LightProbesTool.IssueWords(ProbeDraftIssueKind.Duplicate, 1));
            Assert.AreEqual("3 duplicates", LightProbesTool.IssueWords(ProbeDraftIssueKind.Duplicate, 3));
            Assert.AreEqual("1 where the player cannot be", LightProbesTool.IssueWords(ProbeDraftIssueKind.Unreachable, 1));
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

        // The guide knows the button by one name whatever its words are: the tab's page tells about it under that name.
        [TestCase(false)]
        [TestCase(true)]
        public void TheGuidesPageTellsAboutTheCalculateButton(bool russian)
        {
            string package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(LightProbesTool).Assembly).resolvedPath;
            var book = GuideLibrary.Read(Path.Combine(package, GuideLibrary.Folder), russian ? GuideLanguage.Russian : GuideLanguage.English);
            CollectionAssert.Contains(book.OfTab("light_probes").Controls.Keys, UiLandmarks.Key(LightProbesTool.CalculateFound));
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

        // A ground chosen that has nothing to take is not left out in silence: what is calculated in its place is said.
        [Test]
        public void SelectionWithNothingSelectedSaysWhatIsCalculatedInstead()
        {
            const int selection = (int)LightProbesTool.OutdoorScope.Selection, streets = (int)LightProbesTool.OutdoorScope.Streets,
                outside = (int)LightProbesTool.OutdoorScope.OutsideRooms;
            Assert.AreEqual(LightProbesTool.OutdoorScope.Selection, LightProbesTool.EffectiveScope(selection, streets: true, selected: 2));
            Assert.IsNull(LightProbesTool.GroundFallback(selection, streets: true, selected: 2));
            Assert.IsNull(LightProbesTool.GroundFallback(selection, streets: false, selected: 2), "the selection is calculated, not the whole ground");

            Assert.AreEqual(LightProbesTool.OutdoorScope.Streets, LightProbesTool.EffectiveScope(selection, streets: true, selected: 0));
            StringAssert.Contains("the Street areas of step 1 are calculated", LightProbesTool.GroundFallback(selection, streets: true, selected: 0));
            Assert.AreEqual(LightProbesTool.OutdoorScope.OutsideRooms, LightProbesTool.EffectiveScope(selection, streets: false, selected: 0));
            StringAssert.Contains("the whole open ground outside the rooms is calculated", LightProbesTool.GroundFallback(selection, streets: false, selected: 0));

            Assert.AreEqual(LightProbesTool.OutdoorScope.OutsideRooms, LightProbesTool.EffectiveScope(streets, streets: false, selected: 0));
            StringAssert.StartsWith("No Street area in step 1", LightProbesTool.GroundFallback(streets, streets: false, selected: 0));
            Assert.AreEqual(LightProbesTool.OutdoorScope.Streets, LightProbesTool.EffectiveScope(-1, streets: true, selected: 0), "nothing chosen yet");
            Assert.IsNull(LightProbesTool.GroundFallback(outside, streets: true, selected: 0));
        }

        [Test]
        public void AResultNotTakenSaysEverythingThatDropsIt()
        {
            string words = LightProbesNext.Words(LightProbesNext.Kind.Take, new LightProbesNext.Facts());
            foreach (string end in new[] { "the window closes", "another scene is opened", "Play starts", "scripts compile" })
                StringAssert.Contains(end, words);
        }

        [Test]
        public void WithNoRoomNamePrefixNoNameIsShown()
        {
            Assert.AreEqual(" (Area_*)", LightProbesTool.ByPrefix("Area_"));
            Assert.AreEqual("", LightProbesTool.ByPrefix(""));
            Assert.AreEqual("", LightProbesTool.ByPrefix(null));
            StringAssert.StartsWith("The objects named Area_* (Scene Rules), the rooms of your areas", LightProbesTool.RoomCountHelp("Area_"));
            StringAssert.StartsWith("The rooms of your areas", LightProbesTool.RoomCountHelp(null));
        }

        [Test]
        public void ADraftIsRefinedOnlyWhileItHoldsWhatWasBaked()
        {
            StringAssert.StartsWith("The draft is empty", LightProbesTool.DraftNotBakedWords(0, 0));
            Assert.IsNull(LightProbesTool.DraftNotBakedWords(100, 100));
            Assert.IsNull(LightProbesTool.DraftNotBakedWords(100, 50), "edited after the bake, still that group");
            StringAssert.Contains("12 of its 100 probes stand where a baked one does", LightProbesTool.DraftNotBakedWords(100, 12));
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
