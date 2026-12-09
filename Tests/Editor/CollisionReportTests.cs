using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>The Collision tab's report: a node a source mesh, in words; and its presets.</summary>
    public class CollisionReportTests
    {
        static CollisionReport.Node Hulls() => new CollisionReport.Node
        {
            path = "Barrier/Barrier_LOD0", mesh = "Barrier_LOD0", built = CollisionReport.Built.Hulls,
            sourceTriangles = 1200, resultTriangles = 60, hulls = 3, boxes = 1, profiles = 2,
            partGroups = 5, mergedGroups = 2, closedOpening = .4f,
            fit = new CollisionFit.Fit { max = .02f, mean = .005f, diagonal = 2 },
        };

        [Test]
        public void HullsSayWhatWasBuiltAndWhatWasGivenUp()
        {
            var node = Hulls();
            Assert.AreEqual("Barrier/Barrier_LOD0: 3 hulls (1 box, 2 profiles), 1,200 → 60 tris", CollisionReport.Headline(node));
            var remarks = CollisionReport.Remarks(node);
            Assert.AreEqual(3, remarks.Count);
            StringAssert.Contains("1%", remarks[0]);
            StringAssert.Contains("2 joined", remarks[1]);
            StringAssert.Contains("0.4", remarks[2]);
            Assert.IsTrue(CollisionReport.HasWarning(node));
            Assert.IsFalse(CollisionReport.Failed(node));
        }

        [Test]
        public void ASimplifiedMeshSaysTheErrorAskedFor()
        {
            var node = new CollisionReport.Node
            {
                mesh = "Wall", built = CollisionReport.Built.Simplified, sourceTriangles = 800, resultTriangles = 12,
                requestedError = .01f, fit = new CollisionFit.Fit { max = .008f, mean = .001f, diagonal = 2 },
            };
            Assert.AreEqual("Wall: simplified mesh, 800 → 12 tris", CollisionReport.Headline(node));
            var remarks = CollisionReport.Remarks(node);
            Assert.AreEqual(1, remarks.Count);
            StringAssert.Contains("asked for 0.01", remarks[0]);
            Assert.IsFalse(CollisionReport.HasWarning(node));
        }

        [Test]
        public void AFailedNodeSaysWhy()
        {
            var node = new CollisionReport.Node { mesh = "Flat", built = CollisionReport.Built.Failed, error = "Mesh has no faces with area" };
            Assert.AreEqual("Flat: not built", CollisionReport.Headline(node));
            CollectionAssert.AreEqual(new[] { "Mesh has no faces with area" }, CollisionReport.Remarks(node));
            Assert.IsTrue(CollisionReport.Failed(node));
            string text = CollisionReport.Text(new[] { Hulls(), node });
            StringAssert.StartsWith("Collision: 2 source node(s), 60 tris, 1 not built", text);
            StringAssert.Contains("  Mesh has no faces with area", text);
        }

        [Test]
        public void EveryPresetIsFoundFromItsOwnSettings()
        {
            for (int i = 0; i < CollisionPresets.All.Length; i++)
            {
                var preset = CollisionPresets.All[i];
                Assert.IsTrue(CollisionSimplifier.ValidSettings(preset.simplified), preset.name);
                var hulls = preset.hulls;
                hulls.maxClosedGap = .5f;
                hulls.prepareElements = false;
                Assert.AreEqual(i, CollisionPresets.Matching(preset.convex, preset.simplified, hulls), preset.name);
            }
        }

        [Test]
        public void TheDefaultPresetIsTheTabsDefault()
        {
            var preset = CollisionPresets.All[CollisionPresets.DefaultIndex];
            Assert.IsFalse(preset.convex);
            Assert.AreEqual(CollisionSimplifier.DefaultTriangles, preset.simplified.targetTriangles);
            Assert.AreEqual(CollisionSimplifier.BudgetMaxError, preset.simplified.maxError);
            Assert.AreEqual(CollisionSimplifier.DefaultFeatureAngle, preset.simplified.featureAngle);
            var changed = preset.simplified;
            changed.maxError *= 2;
            Assert.AreEqual(-1, CollisionPresets.Matching(false, changed, preset.hulls));
            changed = preset.simplified;
            changed.targetTriangles = 100;
            Assert.AreEqual(-1, CollisionPresets.Matching(false, changed, preset.hulls), "Another budget is no preset.");
        }

        [Test]
        public void NumbersAreWrittenTheSameInEveryLocale()
        {
            var culture = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ru-RU");
                StringAssert.EndsWith("1,200 → 60 tris", CollisionReport.Headline(Hulls()));
                StringAssert.StartsWith("Fit: at most 0.02 units (1% of the size)", CollisionReport.Remarks(Hulls())[0]);
            }
            finally { System.Threading.Thread.CurrentThread.CurrentCulture = culture; }
        }

        [Test]
        public void TheEngineLineSaysWhichPartsVhacdTookAndWhy()
        {
            var node = Hulls();
            Assert.IsNull(CollisionReport.Engines(node), "V-HACD asked for: no line.");
            node.coacdParts = 4;
            node.notClosedParts = 1;
            Assert.AreEqual("CoACD: 4 parts; V-HACD: 1 part not closed (open edges or holes)", CollisionReport.Engines(node));
            CollectionAssert.Contains(CollisionReport.Remarks(node), CollisionReport.Engines(node));
            node.overBudgetParts = 2;
            StringAssert.EndsWith("; V-HACD: 2 parts of pieces apart, more than Max Hulls", CollisionReport.Engines(node));
            node.coacdUnavailable = true;
            StringAssert.Contains("V-HACD decomposed every part", CollisionReport.Engines(node));
        }
    }
}
