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
                Assert.IsTrue(CollisionProxy.ValidSettings(preset.proxy), preset.name);
                Assert.IsTrue(CollisionConvex.ValidSettings(preset.shape), preset.name);
                Assert.AreEqual(i, CollisionPresets.Matching(preset.method, preset.proxy, preset.simplified, preset.shape), preset.name);
            }
        }

        [Test]
        public void TheDefaultPresetIsTheTabsDefault()
        {
            var preset = CollisionPresets.All[CollisionPresets.DefaultIndex];
            Assert.AreEqual(CollisionPresets.Method.Proxy, preset.method);
            var defaults = CollisionProxy.Settings.Default;
            Assert.AreEqual(defaults.tolerance, preset.proxy.tolerance);
            Assert.AreEqual(defaults.maxTriangles, preset.proxy.maxTriangles);
            Assert.AreEqual(defaults.minDetail, preset.proxy.minDetail);
            Assert.AreEqual(defaults.maxVertices, preset.proxy.maxVertices);
            var changed = preset.proxy;
            changed.tolerance *= 2;
            Assert.AreEqual(-1, CollisionPresets.Matching(preset.method, changed, preset.simplified, preset.shape));
            changed = preset.proxy;
            changed.maxTriangles = 200;
            Assert.AreEqual(-1, CollisionPresets.Matching(preset.method, changed, preset.simplified, preset.shape), "A triangle limit is no preset.");
        }

        [Test]
        public void TheSurfacePresetIsTheSimplifiedDefault()
        {
            int surface = System.Array.FindIndex(CollisionPresets.All, p => p.method == CollisionPresets.Method.Simplified);
            Assert.GreaterOrEqual(surface, 0);
            var preset = CollisionPresets.All[surface];
            Assert.AreEqual(CollisionSimplifier.DefaultTriangles, preset.simplified.targetTriangles);
            Assert.AreEqual(CollisionSimplifier.BudgetMaxError, preset.simplified.maxError);
            Assert.AreEqual(CollisionSimplifier.DefaultFeatureAngle, preset.simplified.featureAngle);
            var changed = preset.simplified;
            changed.targetTriangles = 100;
            Assert.AreEqual(-1, CollisionPresets.Matching(preset.method, preset.proxy, changed, preset.shape), "Another budget is no preset.");
            Assert.AreEqual(-1, CollisionPresets.Matching(CollisionPresets.Method.Convex, preset.proxy, preset.simplified, preset.shape),
                "A convex decomposition has no preset.");
        }

        [Test]
        public void TheDynamicPresetsAreOneShape_TheHullFirst()
        {
            var shapes = System.Array.FindAll(CollisionPresets.All, p => p.method == CollisionPresets.Method.Shape);
            Assert.AreEqual(2, shapes.Length);
            Assert.AreEqual("Dynamic", shapes[0].name);
            var defaults = CollisionConvex.Settings.Default;
            Assert.AreEqual(CollisionConvex.Want.Hull, shapes[0].shape.want);
            Assert.AreEqual(defaults.tolerance, shapes[0].shape.tolerance);
            Assert.AreEqual(defaults.maxVertices, shapes[0].shape.maxVertices);
            Assert.AreEqual(CollisionConvex.Want.Primitive, shapes[1].shape.want);
            var changed = shapes[0].shape;
            changed.want = CollisionConvex.Want.Capsule;
            Assert.AreEqual(-1, CollisionPresets.Matching(CollisionPresets.Method.Shape, shapes[0].proxy, shapes[0].simplified, changed),
                "A shape asked for by name is no preset.");
        }

        [Test]
        public void OneShapeSaysWhatItIsAndHowFarItStands()
        {
            var node = new CollisionReport.Node
            {
                mesh = "Chair_LOD0", built = CollisionReport.Built.Shape, sourceTriangles = 5200, resultTriangles = 24,
                shape = "hull", corners = 14, air = .25f, size = 2,
            };
            Assert.AreEqual("Chair_LOD0: hull of 14 corners, 5,200 → 24 tris", CollisionReport.Headline(node));
            CollectionAssert.AreEqual(new[] { "Stands up to 0.25 units from the model (12.5% of its size): one convex shape closes what is hollow or bent in it" },
                CollisionReport.Remarks(node));
            Assert.IsFalse(CollisionReport.HasWarning(node));
            node.shape = "capsule";
            node.resultTriangles = 144;
            Assert.AreEqual("Chair_LOD0: capsule, 5,200 → 144 tris", CollisionReport.Headline(node));
        }

        static CollisionReport.Node Proxy() => new CollisionReport.Node
        {
            mesh = "Chair_LOD0", built = CollisionReport.Built.Proxy, sourceTriangles = 5200, resultTriangles = 132,
            boxes = 6, hulls = 1, surfaces = 2, tolerance = .03f, raisedTo = .03f, ignoredUnder = .08f,
            fit = new CollisionFit.Fit { max = .02f, mean = .005f, diagonal = 2 },
        };

        [Test]
        public void AProxySaysItsPartsAndTheToleranceAskedFor()
        {
            var node = Proxy();
            Assert.AreEqual("Chair_LOD0: proxy of 9 parts (6 boxes, 1 hull, 2 surfaces), 5,200 → 132 tris", CollisionReport.Headline(node));
            var remarks = CollisionReport.Remarks(node);
            Assert.AreEqual(1, remarks.Count);
            StringAssert.StartsWith("Fit: at most 0.02 units", remarks[0]);
            StringAssert.EndsWith("; tolerance 0.03", remarks[0]);
            Assert.IsFalse(CollisionReport.HasWarning(node));
            node.boxes = 1;
            node.hulls = node.surfaces = 0;
            Assert.AreEqual("Chair_LOD0: proxy of 1 part (1 box), 5,200 → 132 tris", CollisionReport.Headline(node));
        }

        [Test]
        public void AProxySaysThePartsLeftOut()
        {
            var node = Proxy();
            node.leftOutParts = 3;
            node.hiddenParts = 1;
            Assert.IsFalse(CollisionReport.HasWarning(node));
            var remarks = CollisionReport.Remarks(node);
            Assert.AreEqual(3, remarks.Count);
            Assert.AreEqual("3 parts smaller than 0.08 units left out", remarks[1]);
            Assert.AreEqual("1 part inside another part's shape left out", remarks[2]);
        }

        [Test]
        public void AToleranceRaisedForMaxTrianglesIsAWarningThatSaysHowFar()
        {
            var node = Proxy();
            node.triangleLimit = 150;
            node.raisedTo = .045f;
            Assert.IsTrue(CollisionReport.HasWarning(node));
            var remarks = CollisionReport.Remarks(node);
            Assert.AreEqual(2, remarks.Count);
            Assert.AreEqual("Tolerance raised to fit Max Triangles of 150: a part stands up to 0.045 units from the model, 1.5× the tolerance", remarks[1]);
            node.triangleLimit = 100;
            node.raisedTo = .0675f;
            node.overLimit = true;
            remarks = CollisionReport.Remarks(node);
            Assert.AreEqual(3, remarks.Count);
            StringAssert.StartsWith("Still over Max Triangles of 100", remarks[2]);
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

        [Test]
        public void APresetOnAPlanSetsTheModelsRow_AndIsFoundFromIt()
        {
            for (int i = 0; i < CollisionPresets.All.Length; i++)
            {
                var preset = CollisionPresets.All[i];
                var plan = new CollisionPlan.Model();
                // A row below the model's keeps what it set.
                CollisionPlan.Edit(plan, "Wheel[0]").method = CollisionPlan.Method.Primitive;
                bool applied = CollisionPresets.Apply(preset, plan);
                Assert.AreEqual(preset.method == CollisionPresets.Method.Proxy || preset.method == CollisionPresets.Method.Shape, applied, preset.name);
                Assert.AreEqual(applied ? i : -1, CollisionPresets.Matching(plan), preset.name);
                Assert.AreEqual(CollisionPlan.Method.Primitive, CollisionPlan.Resolve(plan, "Wheel[0]").method, preset.name);
                if (!applied) continue;
                var row = CollisionPlan.Resolve(plan, "");
                Assert.AreEqual(preset.method == CollisionPresets.Method.Proxy ? CollisionPlan.Target.Static : CollisionPlan.Target.Dynamic, plan.target, preset.name);
                Assert.IsNull(CollisionPlan.Decide(row, plan.target, new CollisionPlan.Facts { sizeShare = 1, hullAir = -1, lods = 1 }).blocked, preset.name);
            }
        }

        [Test]
        public void APresetReplacesWhatTheModelsRowSetBefore()
        {
            var plan = new CollisionPlan.Model();
            var row = CollisionPlan.Edit(plan, "");
            row.method = CollisionPlan.Method.Wrap;
            row.resolution = 128;
            row.maxTriangles = 300;
            CollisionPresets.Apply(CollisionPresets.All[CollisionPresets.DefaultIndex], plan);
            var resolved = CollisionPlan.Resolve(plan, "");
            Assert.AreEqual(CollisionPlan.Method.Proxy, resolved.method);
            Assert.AreEqual(0, resolved.maxTriangles);
            Assert.AreEqual(CollisionWrap.Settings.Default.resolution, resolved.resolution);
        }

        [Test]
        public void APlanTheUserChanged_IsNoPreset()
        {
            var plan = new CollisionPlan.Model();
            Assert.AreEqual(-1, CollisionPresets.Matching(plan), "Auto is no preset.");
            CollisionPresets.Apply(CollisionPresets.All[CollisionPresets.DefaultIndex], plan);
            CollisionPlan.Edit(plan, "").tolerance = .03f;
            Assert.AreEqual(-1, CollisionPresets.Matching(plan));
            CollisionPresets.Apply(CollisionPresets.All[CollisionPresets.DefaultIndex], plan);
            plan.target = CollisionPlan.Target.Dynamic;
            Assert.AreEqual(-1, CollisionPresets.Matching(plan), "A proxy on a model that moves is no preset.");
        }

        [Test]
        public void AWrapSaysItsPiecesAndItsCells()
        {
            var node = new CollisionReport.Node
            {
                path = "Rubble", built = CollisionReport.Built.Wrap, sourceTriangles = 5000, resultTriangles = 340,
                pieces = 2, cell = .05f, tolerance = .04f, leftOutParts = 3,
            };
            Assert.AreEqual("Rubble: wrap of 2 pieces, 5,000 → 340 tris", CollisionReport.Headline(node));
            var remarks = CollisionReport.Remarks(node);
            Assert.AreEqual(1, remarks.Count);
            StringAssert.StartsWith("Cells of 0.05 units", remarks[0]);
            StringAssert.EndsWith("; 3 pieces smaller than the detail left out", remarks[0]);
            Assert.IsFalse(CollisionReport.HasWarning(node));
        }

        [Test]
        public void APartOfThePlanSaysWhyAutoChoseIt_AndWhatWasJoined()
        {
            var node = new CollisionReport.Node
            {
                path = "Wheels[0]", built = CollisionReport.Built.Shape, shape = "hull", corners = 12, sourceTriangles = 800, resultTriangles = 20,
                air = .01f, size = 1f, why = "a convex shape follows it", members = 4,
            };
            var remarks = CollisionReport.Remarks(node);
            Assert.AreEqual("Auto: a convex shape follows it", remarks[0]);
            Assert.AreEqual("4 meshes joined into it", remarks[1]);
            Assert.AreEqual(3, remarks.Count);
        }

        [Test]
        public void AMeshTakenApart_SaysSo_AndAnElementKeptInOneMeshSaysThat()
        {
            var apart = new CollisionReport.Node { path = "Chair", built = CollisionReport.Built.Apart, apart = 7 };
            Assert.AreEqual("Chair: its 7 elements are parts of their own", CollisionReport.Headline(apart));
            Assert.IsTrue(CollisionReport.Empty(apart));
            Assert.IsEmpty(CollisionReport.Remarks(apart));

            var rest = new CollisionReport.Node { path = "Chair", built = CollisionReport.Built.Proxy, apart = 2, sourceTriangles = 500, resultTriangles = 60, tolerance = .02f, raisedTo = .02f };
            StringAssert.Contains("2 of its elements are parts of their own", string.Join("\n", CollisionReport.Remarks(rest)));

            var element = new CollisionReport.Node
            {
                path = "Chair ▸ element 3", built = CollisionReport.Built.Shape, shape = "box", corners = 8, sourceTriangles = 12, resultTriangles = 12,
                size = 1f, inOneMesh = true,
            };
            StringAssert.StartsWith("Chair ▸ element 3: box", CollisionReport.Headline(element));
            StringAssert.Contains("Kept in one mesh", string.Join("\n", CollisionReport.Remarks(element)));
        }

        [Test]
        public void ACompound_SaysItsShapes_AndHowFarTheLimitJoinedThem()
        {
            var node = new CollisionReport.Node
            {
                path = "Trolley", built = CollisionReport.Built.Compound, boxes = 5, hulls = 3, sourceTriangles = 4200, resultTriangles = 144,
                tolerance = .02f, joinedAt = .02f, shapeLimit = 8, ignoredUnder = .04f, leftOutParts = 2, hiddenParts = 1,
            };
            Assert.AreEqual("Trolley: compound of 8 convex shapes (5 boxes, 3 hulls), 4,200 → 144 tris", CollisionReport.Headline(node));
            Assert.IsFalse(CollisionReport.Joined(node));
            Assert.IsFalse(CollisionReport.Empty(node));
            string said = string.Join("\n", CollisionReport.Remarks(node));
            StringAssert.DoesNotContain("Max Shapes", said);
            StringAssert.Contains("2 elements smaller than 0.04 units left out", said);
            StringAssert.Contains("1 element inside another's shape left to it", said);

            node.joinedAt = .0675f;
            Assert.IsTrue(CollisionReport.Joined(node));
            StringAssert.Contains("Elements joined to fit Max Shapes of 8: a shape stands up to 0.0675 units from the part, 3.4× the tolerance",
                string.Join("\n", CollisionReport.Remarks(node)));

            var one = new CollisionReport.Node { path = "Crate", built = CollisionReport.Built.Compound, boxes = 1, sourceTriangles = 12, resultTriangles = 12 };
            StringAssert.StartsWith("Crate: compound of 1 convex shape (1 box)", CollisionReport.Headline(one));
        }

        [Test]
        public void APartWithNothingMade_SaysWhichAndWhy_AndCountsNoTriangles()
        {
            var kept = new CollisionReport.Node { path = "Body[0]", built = CollisionReport.Built.Kept, why = "a collision mesh made by hand is in the model", sourceTriangles = 900 };
            var none = new CollisionReport.Node { path = "Bolt[0]", built = CollisionReport.Built.None, sourceTriangles = 40 };
            var lod = new CollisionReport.Node { path = "Seat[0]", built = CollisionReport.Built.Lod, lod = 2, sourceTriangles = 900, resultTriangles = 120 };
            Assert.AreEqual("Body[0]: the hand-made collision mesh is kept", CollisionReport.Headline(kept));
            CollectionAssert.AreEqual(new[] { "Auto: a collision mesh made by hand is in the model" }, CollisionReport.Remarks(kept));
            Assert.AreEqual("Bolt[0]: no collider", CollisionReport.Headline(none));
            Assert.IsEmpty(CollisionReport.Remarks(none));
            Assert.AreEqual("Seat[0]: LOD2 as it is, 900 → 120 tris", CollisionReport.Headline(lod));
            Assert.IsTrue(CollisionReport.Empty(kept));
            Assert.IsTrue(CollisionReport.Empty(none));
            Assert.IsFalse(CollisionReport.Empty(lod));
            Assert.IsFalse(CollisionReport.Failed(kept));
            StringAssert.StartsWith("Collision: 3 source node(s), 120 tris", CollisionReport.Text(new[] { kept, none, lod }));
        }

        [Test]
        public void ACollisionMeshMadeByHand_IsSaidToLeaveWithTheSave_OrWhyItStays()
        {
            var leaves = new CollisionReport.HandMade { name = "Chair_COL" };
            StringAssert.Contains("'Chair_COL', made by hand, leaves the FBX with the save", CollisionReport.Line(leaves));
            StringAssert.Contains("Prepare", CollisionReport.Line(leaves), "what uses its mesh as a collider has to be made again");

            var shared = new CollisionReport.HandMade { name = "Table_COL", stays = true, part = "Legs", why = "has no collider" };
            Assert.AreEqual("'Table_COL', made by hand, stays in the FBX beside the collision made here: it is also the collision of Legs, which has no collider",
                CollisionReport.Line(shared));

            var holds = new CollisionReport.HandMade { name = "Crate_COL", stays = true, holds = "Socket" };
            StringAssert.Contains("it holds 'Socket', which is no collision node", CollisionReport.Line(holds));

            var node = new CollisionReport.Node { path = "Chair[0]", built = CollisionReport.Built.Lod, lod = 1, sourceTriangles = 900, resultTriangles = 120 };
            string text = CollisionReport.Text(new[] { node }, new[] { leaves, shared });
            StringAssert.Contains("Chair_COL", text);
            StringAssert.Contains("Table_COL", text);
            StringAssert.DoesNotContain("made by hand", CollisionReport.Text(new[] { node }));
        }

        [Test]
        public void TheMethodsAreNamedAsTheTabShowsThem()
        {
            Assert.AreEqual("As Above", CollisionReport.Method(CollisionPlan.Method.Inherit));
            Assert.AreEqual("Auto", CollisionReport.Method(CollisionPlan.Method.Auto));
            Assert.AreEqual("LOD", CollisionReport.Method(CollisionPlan.Method.Lod));
            Assert.AreEqual("Keep Hand-made", CollisionReport.Method(CollisionPlan.Method.Keep));
            Assert.AreEqual("Join", CollisionReport.Method(CollisionPlan.Method.Join));
        }
    }
}
