using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class LodGroupTransitionTests
    {
        static void AssertHeights(float[] expected, float[] actual)
        {
            Assert.AreEqual(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++) Assert.AreEqual(expected[i], actual[i], 1e-6f, $"level {i}");
        }

        [Test]
        public void TheLastAppendedLevelTakesTheHeightTheModelWasCulledAt()
        {
            // An auto-created group: LOD0 at 0.01, rewritten to 0.5 before levels are appended.
            AssertHeights(new[] { .5f, .25f, .01f }, LodGroupUtility.AppendedTransitions(new[] { .5f }, .01f, 2));
            AssertHeights(new[] { .5f, .01f }, LodGroupUtility.AppendedTransitions(new[] { .5f }, .01f, 1));
            AssertHeights(new[] { .5f, .25f, .125f, .01f }, LodGroupUtility.AppendedTransitions(new[] { .5f }, .01f, 3));
        }

        [Test]
        public void ALevelThatWasLastBecomesASwitchAndItsCullMovesToTheNewLastLevel()
        {
            // LOD1 at 0.01 was the cull. Left there, an appended LOD2 would show only between 0.5% and 1%.
            AssertHeights(new[] { .25f, .125f, .01f }, LodGroupUtility.AppendedTransitions(new[] { .25f, .01f }, .01f, 1));
            AssertHeights(new[] { .4f, .2f, .05f }, LodGroupUtility.AppendedTransitions(new[] { .4f, .05f }, .05f, 1));
            // A last level already above half of the one before it keeps its height.
            AssertHeights(new[] { .6f, .4f, .2f }, LodGroupUtility.AppendedTransitions(new[] { .6f, .4f }, .4f, 1));
        }

        [Test]
        public void AnAuthoredSingleLevelKeepsItsHeightAndTheNewLevelsStayBelowIt()
        {
            AssertHeights(new[] { .3f, .15f, .075f }, LodGroupUtility.AppendedTransitions(new[] { .3f }, .3f, 2));
            AssertHeights(new[] { .5f, .25f }, LodGroupUtility.AppendedTransitions(new float[0], 0, 2));
            AssertHeights(new[] { .5f, .2f }, LodGroupUtility.AppendedTransitions(new[] { .5f, .2f }, .2f, 0));
        }

        [Test]
        public void RemovingTheLastLevelsGivesTheCullBackToTheLastLevelKept()
        {
            AssertHeights(new[] { .01f }, LodGroupUtility.TransitionsAfterRemoval(new[] { .5f, .25f, .01f }, new[] { true, false, false }));
            AssertHeights(new[] { .25f, .01f }, LodGroupUtility.TransitionsAfterRemoval(new[] { .25f, .125f, .01f }, new[] { true, true, false }));
            // The last level stays: nothing moves.
            AssertHeights(new[] { .5f, .01f }, LodGroupUtility.TransitionsAfterRemoval(new[] { .5f, .25f, .01f }, new[] { true, false, true }));
            AssertHeights(new float[0], LodGroupUtility.TransitionsAfterRemoval(new[] { .5f, .01f }, new[] { false, false }));
        }

        [Test]
        public void AppendingThenRemovingRestoresTheGroup()
        {
            var appended = LodGroupUtility.AppendedTransitions(new[] { .25f, .01f }, .01f, 2);
            AssertHeights(new[] { .25f, .125f, .0625f, .01f }, appended);
            // The switch LOD1 was given stays; the cull returns to it.
            AssertHeights(new[] { .25f, .01f }, LodGroupUtility.TransitionsAfterRemoval(appended, new[] { true, true, false, false }));
        }

        [Test]
        public void ALevelIsSizedAtTheHeightOfTheLevelBeforeItInTheGroupTheRunEndsWith()
        {
            // LOD0 at 0.25 and LOD1 at 0.01, one level appended: LOD2 starts to show at LOD1's new
            // height, 0.125, not at the 0.01 LOD1 had while it was the last level.
            var existing = new System.Collections.Generic.List<LOD> { new LOD(.25f, null), new LOD(.01f, null) };
            var planned = LodPipelineOps.PlannedTransitions(existing, .01f, 2, 1);
            AssertHeights(new[] { .25f, .125f, .01f }, planned);
            Assert.AreEqual(.125f, LodPipelineOps.EntryHeight(planned, 2), 1e-6f);
            Assert.AreEqual(.25f, LodPipelineOps.EntryHeight(planned, 1), 1e-6f);
            Assert.AreEqual(1f, LodPipelineOps.EntryHeight(planned, 0), "The first level shows at any size.");
            // A run that replaces existing slots appends nothing: their heights stand.
            AssertHeights(new[] { .25f, .01f }, LodPipelineOps.PlannedTransitions(existing, .01f, 1, 1));
        }

        [Test]
        public void ACorrectedHeightLeavesTheLevelItsCrossFade()
        {
            LOD Level(float height, float fade) => new LOD(height, null) { fadeTransitionWidth = fade };
            // The first above the screen's height, one as high as the level before it, the last never culled.
            var levels = LodGroupUtility.NormalizeTransitions(new[] { Level(2f, .1f), Level(.5f, .2f), Level(.5f, .3f), Level(0f, .4f) });

            AssertHeights(new[] { 1f, .5f, .25f, .001f }, System.Array.ConvertAll(levels, level => level.screenRelativeTransitionHeight));
            AssertHeights(new[] { .1f, .2f, .3f, .4f }, System.Array.ConvertAll(levels, level => level.fadeTransitionWidth));
        }

        [Test]
        public void StoredRatiosAreTakenOnlyAsTheSlidersCanLeaveThem()
        {
            Assert.IsTrue(LodGenerationTool.ValidRatios(new[] { .5f, .25f, .1f, .05f }, 4));
            Assert.IsFalse(LodGenerationTool.ValidRatios(null, 4));
            Assert.IsFalse(LodGenerationTool.ValidRatios(new[] { .5f, .25f }, 4), "Another count.");
            Assert.IsFalse(LodGenerationTool.ValidRatios(new[] { .5f, 0f, .1f, .05f }, 4));
            Assert.IsFalse(LodGenerationTool.ValidRatios(new[] { .5f, float.NaN, .1f, .05f }, 4));
            Assert.IsFalse(LodGenerationTool.ValidRatios(new[] { 1.5f, .25f, .1f, .05f }, 4));
        }

        // The placement tests need Unity's transforms; they do not run outside the editor.

        static void AssertSamePlace(Transform expected, Transform actual)
        {
            var a = expected.localToWorldMatrix;
            var b = actual.localToWorldMatrix;
            for (int i = 0; i < 16; i++) Assert.AreEqual(a[i], b[i], 1e-4f, $"matrix element {i}");
        }

        [Test]
        public void AGeneratedLevelStandsOnItsSourceWhenTheSourceIsTheGroupsOwnObject()
        {
            var root = new GameObject("Model");
            var level = new GameObject("Model_LOD1");
            try
            {
                root.transform.SetPositionAndRotation(new Vector3(3, 1, -2), Quaternion.Euler(-90, 30, 0));
                root.transform.localScale = Vector3.one * 2;
                LodPipelineOps.PlaceLikeSource(level.transform, root.transform, root.transform);
                Assert.AreSame(root.transform, level.transform.parent);
                AssertSamePlace(root.transform, level.transform);
            }
            finally
            {
                Object.DestroyImmediate(level);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void AGeneratedLevelKeepsTheTransformOfAContainerBetweenItsSourceAndTheGroup()
        {
            var root = new GameObject("Model");
            var container = new GameObject("Parts");
            var source = new GameObject("Part");
            var level = new GameObject("Part_LOD1");
            try
            {
                root.transform.SetPositionAndRotation(new Vector3(5, 0, 1), Quaternion.Euler(0, 45, 0));
                container.transform.SetParent(root.transform, false);
                container.transform.localPosition = new Vector3(0, 2, 0);
                container.transform.localRotation = Quaternion.Euler(-90, 0, 0);
                container.transform.localScale = Vector3.one * .5f;
                source.transform.SetParent(container.transform, false);
                source.transform.localPosition = new Vector3(1, 0, 3);
                source.transform.localRotation = Quaternion.Euler(0, 0, 20);
                LodPipelineOps.PlaceLikeSource(level.transform, source.transform, root.transform);
                Assert.AreSame(root.transform, level.transform.parent);
                AssertSamePlace(source.transform, level.transform);
            }
            finally
            {
                Object.DestroyImmediate(level);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void AGeneratedLevelOfADirectChildTakesItsLocalTransformUnchanged()
        {
            var root = new GameObject("Model");
            var source = new GameObject("Part");
            var level = new GameObject("Part_LOD1");
            try
            {
                root.transform.SetPositionAndRotation(new Vector3(100, 0, 100), Quaternion.Euler(10, 20, 30));
                source.transform.SetParent(root.transform, false);
                source.transform.localPosition = new Vector3(.25f, .5f, .75f);
                source.transform.localRotation = Quaternion.Euler(-90, 0, 0);
                source.transform.localScale = new Vector3(1, 2, 3);
                LodPipelineOps.PlaceLikeSource(level.transform, source.transform, root.transform);
                Assert.AreEqual(source.transform.localPosition, level.transform.localPosition);
                Assert.AreEqual(source.transform.localRotation, level.transform.localRotation);
                Assert.AreEqual(source.transform.localScale, level.transform.localScale);
            }
            finally
            {
                Object.DestroyImmediate(level);
                Object.DestroyImmediate(root);
            }
        }
    }
}
