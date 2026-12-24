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
            StringAssert.Contains("An opening of 40 cm is closed", remarks[2]);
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
            StringAssert.StartsWith("Fit: at most 8 mm (0.4% of the size), 1 mm on average; asked for 1 cm", remarks[0]);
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
        public void APlanForABatch_IsTheSavedOneWhenItSetsAnything_ElseTheKindNamed()
        {
            // No plan saved, or one that says nothing (as a sidecar with no plan reads): the kind of object.
            foreach (var saved in new[] { null, new CollisionPlan.Model() })
            {
                var plan = CollisionPresets.PlanFor(saved, "dynamic prop", out bool fromSaved);
                Assert.IsFalse(fromSaved);
                Assert.AreEqual(CollisionPlan.Target.Dynamic, plan.target);
                Assert.AreEqual(CollisionPlan.Method.Compound, CollisionPlan.Resolve(plan, "").method, "the kind is found whatever its case");
                Assert.AreEqual(CollisionPresets.Matching(plan), System.Array.FindIndex(CollisionPresets.All, preset => preset.name == "Dynamic Prop"));
            }

            // A plan that sets a row, one surface, a limit or a body that moves is the model's own.
            var withRow = new CollisionPlan.Model();
            CollisionPlan.Edit(withRow, "").method = CollisionPlan.Method.Wrap;
            var ground = new CollisionPlan.Model { surface = CollisionPlan.OneSurface.Of(CollisionPresets.All[CollisionPresets.All.Length - 1].simplified) };
            foreach (var saved in new[] { withRow, ground, new CollisionPlan.Model { maxTriangles = 200 }, new CollisionPlan.Model { target = CollisionPlan.Target.Dynamic } })
            {
                Assert.AreSame(saved, CollisionPresets.PlanFor(saved, "Static Prop", out bool fromSaved));
                Assert.IsTrue(fromSaved);
            }

            // Neither: the Simplified mode's preset is no plan of parts, an unknown name is none.
            Assert.IsNull(CollisionPresets.PlanFor(null, "Surface", out _));
            Assert.IsNull(CollisionPresets.PlanFor(null, "Bridge", out _));
            CollectionAssert.DoesNotContain(CollisionPresets.Kinds, "Surface");
            CollectionAssert.Contains(CollisionPresets.Kinds, CollisionPresets.All[CollisionPresets.DefaultIndex].name);
            Assert.AreEqual(5, CollisionPresets.Kinds.Count);
        }

        [Test]
        public void EveryPresetIsFoundFromItsOwnSettings()
        {
            for (int i = 0; i < CollisionPresets.All.Length; i++)
            {
                var preset = CollisionPresets.All[i];
                Assert.IsTrue(CollisionSimplifier.ValidSettings(preset.simplified), preset.name);
                if (!preset.OfPlan)
                {
                    Assert.AreEqual(i, CollisionPresets.Matching(preset.simplified), preset.name);
                    continue;
                }
                var plan = new CollisionPlan.Model();
                Assert.IsTrue(CollisionPresets.Apply(preset, plan), preset.name);
                Assert.AreEqual(i, CollisionPresets.Matching(plan), preset.name);
                // What the preset's row comes to is what its method's generator takes.
                var row = CollisionPlan.Resolve(plan, "");
                Assert.IsTrue(CollisionProxy.ValidSettings(CollisionPlan.Proxy(row)), preset.name);
                Assert.IsTrue(CollisionCompound.ValidSettings(CollisionPlan.Compound(row)), preset.name);
                Assert.IsTrue(CollisionWrap.ValidSettings(CollisionPlan.Wrap(row)), preset.name);
            }
        }

        [Test]
        public void TheDefaultPresetIsAProxyAtTheGeneratorsDefaults()
        {
            var preset = CollisionPresets.All[CollisionPresets.DefaultIndex];
            Assert.AreEqual("Static Prop", preset.name);
            var plan = new CollisionPlan.Model();
            CollisionPresets.Apply(preset, plan);
            Assert.AreEqual(CollisionPlan.Target.Static, plan.target);
            var row = CollisionPlan.Resolve(plan, "");
            Assert.AreEqual(CollisionPlan.Method.Proxy, row.method);
            var defaults = CollisionProxy.Settings.Default;
            var made = CollisionPlan.Proxy(row);
            Assert.AreEqual(defaults.tolerance, made.tolerance);
            Assert.AreEqual(defaults.maxTriangles, made.maxTriangles);
            Assert.AreEqual(defaults.minDetail, made.minDetail);
            Assert.AreEqual(defaults.maxVertices, made.maxVertices);
            CollisionPlan.Edit(plan, "").maxTriangles = 200;
            Assert.AreEqual(-1, CollisionPresets.Matching(plan), "A triangle limit is no preset.");
        }

        [Test]
        public void TheSurfacePresetIsTheSimplifiedDefault()
        {
            int surface = System.Array.FindIndex(CollisionPresets.All, p => !p.OfPlan);
            Assert.GreaterOrEqual(surface, 0);
            var preset = CollisionPresets.All[surface];
            Assert.AreEqual("Surface", preset.name);
            Assert.AreEqual("Ground / Shell", preset.Shown, "the window has a group of tabs called Surface");
            Assert.AreEqual(CollisionSimplifier.DefaultTriangles, preset.simplified.targetTriangles);
            Assert.AreEqual(CollisionSimplifier.BudgetMaxError, preset.simplified.maxError);
            Assert.AreEqual(CollisionSimplifier.DefaultFeatureAngle, preset.simplified.featureAngle);
            var changed = preset.simplified;
            changed.targetTriangles = 100;
            Assert.AreEqual(-1, CollisionPresets.Matching(changed), "Another budget is no preset.");
            Assert.IsFalse(CollisionPresets.Apply(preset, new CollisionPlan.Model()), "Surface is no plan of parts");
        }

        [Test]
        public void ThePresetsAreKindsOfObject_EachWithItsMethodAndBody()
        {
            (string name, CollisionPlan.Method method, CollisionPlan.Target target)[] kinds =
            {
                ("Static Prop", CollisionPlan.Method.Proxy, CollisionPlan.Target.Static),
                ("Architecture", CollisionPlan.Method.Proxy, CollisionPlan.Target.Static),
                ("Rubble", CollisionPlan.Method.Wrap, CollisionPlan.Target.Static),
                ("Dynamic Prop", CollisionPlan.Method.Compound, CollisionPlan.Target.Dynamic),
                ("Dynamic Simple", CollisionPlan.Method.Hull, CollisionPlan.Target.Dynamic),
            };
            var plans = System.Array.FindAll(CollisionPresets.All, p => p.OfPlan);
            Assert.AreEqual(kinds.Length, plans.Length);
            for (int i = 0; i < kinds.Length; i++)
            {
                Assert.AreEqual(kinds[i].name, plans[i].name);
                Assert.AreEqual(kinds[i].method, plans[i].row.method, kinds[i].name);
                Assert.AreEqual(kinds[i].target, plans[i].target, kinds[i].name);
            }
            // Architecture keeps what a prop leaves out: a finer tolerance and no piece under 1% dropped.
            Assert.Less(plans[1].row.tolerance, plans[0].row.tolerance);
            Assert.Less(plans[1].row.minDetail, plans[0].row.minDetail);
            Assert.AreEqual(CollisionWrap.Settings.Default.resolution, plans[2].row.resolution);
            Assert.AreEqual(CollisionCompound.Settings.Default.maxShapes, plans[3].row.maxShapes);
        }

        [Test]
        public void ASettingThePresetsMethodDoesNotRead_IsNoDifference()
        {
            int simple = System.Array.FindIndex(CollisionPresets.All, p => p.name == "Dynamic Simple");
            var plan = new CollisionPlan.Model();
            CollisionPresets.Apply(CollisionPresets.All[simple], plan);
            // A hull reads no Max Shapes and no Wrap Cells.
            CollisionPlan.Edit(plan, "").maxShapes = 3;
            CollisionPlan.Edit(plan, "").resolution = 128;
            Assert.AreEqual(simple, CollisionPresets.Matching(plan));
            CollisionPlan.Edit(plan, "").maxVertices = 8;
            Assert.AreEqual(-1, CollisionPresets.Matching(plan), "Corners per Hull is the hull's own");
            CollisionPresets.Apply(CollisionPresets.All[simple], plan);
            CollisionPlan.Edit(plan, "").elements = 2;
            Assert.AreEqual(-1, CollisionPresets.Matching(plan), "a hull per element is another collider");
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
            CollectionAssert.AreEqual(new[] { "Stands up to 25 cm from the model (12.5% of its size): one convex shape closes what is hollow or bent in it" },
                CollisionReport.Remarks(node));
            Assert.IsFalse(CollisionReport.HasWarning(node));
            node.shape = "capsule";
            node.resultTriangles = 144;
            Assert.AreEqual("Chair_LOD0: capsule, 5,200 → 144 tris", CollisionReport.Headline(node));
        }

        [Test]
        public void AToleranceRaisedForTheModelsLimitSaysSo()
        {
            var node = Proxy();
            node.modelLimit = 400;
            node.raisedTo = .045f;
            Assert.IsTrue(CollisionReport.HasWarning(node));
            Assert.AreEqual("Tolerance raised to fit the model's limit of 400 triangles: a piece stands up to 4.5 cm from the model, 1.5× the tolerance",
                CollisionReport.Remarks(node)[1]);
        }

        [Test]
        public void EveryMethodThatMakesAColliderHasAColourOfItsOwn_AndWordsForTheKey()
        {
            var seen = new System.Collections.Generic.HashSet<UnityEngine.Color>();
            foreach (var method in CollisionPalette.Made)
            {
                Assert.IsTrue(seen.Add(CollisionPalette.Of(method)), method + " shares its colour with another method");
                Assert.IsNotEmpty(CollisionPalette.Says(method));
                Assert.IsNotEmpty(CollisionReport.Method(method));
            }
            // Every method of the plan that is built is in the key.
            foreach (CollisionPlan.Method method in System.Enum.GetValues(typeof(CollisionPlan.Method)))
            {
                bool makes = method != CollisionPlan.Method.Inherit && method != CollisionPlan.Method.Auto && method != CollisionPlan.Method.Keep &&
                             method != CollisionPlan.Method.None && method != CollisionPlan.Method.Join;
                Assert.AreEqual(makes, System.Array.IndexOf(CollisionPalette.Made, method) >= 0, method.ToString());
            }
        }

        [Test]
        public void TheModelsTriangleLimitSaysWhatItCameTo()
        {
            Assert.IsFalse(CollisionReport.Says(null));
            var within = new CollisionBudget.Result { limit = 400, before = 380, after = 380 };
            Assert.IsFalse(CollisionReport.Says(within), "met with nothing changed: nothing to say in the result");
            Assert.AreEqual("The model's collider is 380 triangles, within its limit of 400", CollisionReport.Line(within));

            var fitted = new CollisionBudget.Result { limit = 400, before = 1520, after = 396, loosened = 2 };
            Assert.IsTrue(CollisionReport.Says(fitted));
            Assert.AreEqual("The model's collider is 396 triangles, within its limit of 400: 2 parts made looser to fit, 1,520 before", CollisionReport.Line(fitted));

            var over = new CollisionBudget.Result { limit = 400, before = 1520, after = 610, loosened = 1 };
            Assert.IsTrue(CollisionReport.Says(over));
            StringAssert.StartsWith("The model's collider is 610 triangles, over its limit of 400: 1 part made as loose as a proxy goes.", CollisionReport.Line(over));
            var stuck = new CollisionBudget.Result { limit = 400, before = 610, after = 610 };
            Assert.IsTrue(CollisionReport.Says(stuck));
            StringAssert.Contains("no part made here can give triangles", CollisionReport.Line(stuck));

            var text = CollisionReport.Text(new[] { Proxy() }, null, fitted);
            StringAssert.Contains("within its limit of 400", text);
            StringAssert.DoesNotContain("limit", CollisionReport.Text(new[] { Proxy() }));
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
            Assert.AreEqual("Chair_LOD0: proxy of 9 pieces (6 boxes, 1 hull, 2 surfaces), 5,200 → 132 tris", CollisionReport.Headline(node));
            var remarks = CollisionReport.Remarks(node);
            Assert.AreEqual(1, remarks.Count);
            StringAssert.StartsWith("Fit: at most 2 cm (1% of the size), 5 mm on average", remarks[0]);
            StringAssert.EndsWith("; tolerance 3 cm", remarks[0]);
            Assert.IsFalse(CollisionReport.HasWarning(node));
            node.boxes = 1;
            node.hulls = node.surfaces = 0;
            Assert.AreEqual("Chair_LOD0: proxy of 1 piece (1 box), 5,200 → 132 tris", CollisionReport.Headline(node));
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
            Assert.AreEqual("3 pieces smaller than 8 cm left out", remarks[1]);
            Assert.AreEqual("1 piece inside another piece's shape left out", remarks[2]);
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
            Assert.AreEqual("Tolerance raised to fit Max Triangles of 150: a piece stands up to 4.5 cm from the model, 1.5× the tolerance", remarks[1]);
            node.triangleLimit = 100;
            node.raisedTo = .0675f;
            node.overLimit = true;
            remarks = CollisionReport.Remarks(node);
            Assert.AreEqual(3, remarks.Count);
            StringAssert.StartsWith("Still over Max Triangles of 100", remarks[2]);
        }

        [Test]
        public void ALargestDistancePastTheTolerance_IsSaidToLieInsideTheModelMaybe()
        {
            var node = Proxy();
            node.fit = new CollisionFit.Fit { max = .021f, mean = .004f, diagonal = 1 };
            Assert.AreEqual(1, CollisionReport.Remarks(node).Count, "within the tolerance there is nothing to explain");
            node.tolerance = node.raisedTo = .015f;
            Assert.AreEqual("The largest distance can lie inside the model, where nothing touches the collider: go by the average and by the lines on the model",
                CollisionReport.Remarks(node)[1]);
            node.leftOutParts = 2;
            StringAssert.StartsWith("The largest distance can lie at a piece left out, or inside the model, where", CollisionReport.Remarks(node)[1]);
            node.raisedTo = .022f;
            StringAssert.DoesNotContain("The largest distance", string.Join("\n", CollisionReport.Remarks(node)), "the tolerance as it was raised is what it is held to");
            node.raisedTo = .015f;
            node.built = CollisionReport.Built.Wrap;
            StringAssert.Contains("The largest distance", string.Join("\n", CollisionReport.Remarks(node)));
            // A compound closes what is hollow: its largest distance can be a real one.
            node.built = CollisionReport.Built.Compound;
            StringAssert.DoesNotContain("The largest distance", string.Join("\n", CollisionReport.Remarks(node)));
        }

        [Test]
        public void ARowSaysItsMethodOnce_AndItsCountsAsTheReportDoes()
        {
            string Said(string method, CollisionReport.Built built, string shape = null, int hulls = 0) => method + ": " +
                CollisionMeshTool.MadeBy(method, new CollisionReport.Node { built = built, shape = shape, hulls = hulls, resultTriangles = 2480 });
            var culture = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ru-RU");
                Assert.AreEqual("Proxy: 2,480 tris", Said("Proxy", CollisionReport.Built.Proxy));
                Assert.AreEqual("Auto: proxy, 2,480 tris", Said("Auto", CollisionReport.Built.Proxy), "what Auto came to is news");
                Assert.AreEqual("Hull: 2,480 tris", Said("Hull", CollisionReport.Built.Shape, "hull"));
                Assert.AreEqual("Primitive: box, 2,480 tris", Said("Primitive", CollisionReport.Built.Shape, "box"));
                Assert.AreEqual("Compound: 1 convex shape, 2,480 tris", Said("Compound", CollisionReport.Built.Compound, null, 1));
                Assert.AreEqual("LOD: LOD0, 2,480 tris", Said("LOD", CollisionReport.Built.Lod));
            }
            finally { System.Threading.Thread.CurrentThread.CurrentCulture = culture; }
        }

        [Test]
        public void NumbersAreWrittenTheSameInEveryLocale()
        {
            var culture = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ru-RU");
                StringAssert.EndsWith("1,200 → 60 tris", CollisionReport.Headline(Hulls()));
                StringAssert.StartsWith("Fit: at most 2 cm (1% of the size)", CollisionReport.Remarks(Hulls())[0]);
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
            Assert.AreEqual("Cut by planes: 4 groups; by voxels: 1 group, not closed (open edges or holes)", CollisionReport.Engines(node));
            CollectionAssert.Contains(CollisionReport.Remarks(node), CollisionReport.Engines(node));
            node.overBudgetParts = 2;
            StringAssert.EndsWith("; by voxels: 2 groups, of more separate pieces than Max Hulls", CollisionReport.Engines(node));
            node.coacdUnavailable = true;
            StringAssert.Contains("every group of pieces was cut by voxels", CollisionReport.Engines(node));
            StringAssert.EndsWith(NativeLibraryWords.Update, CollisionReport.Engines(node), "what to do about it");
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
                Assert.AreEqual(preset.OfPlan, applied, preset.name);
                Assert.AreEqual(applied ? i : -1, CollisionPresets.Matching(plan), preset.name);
                Assert.AreEqual(CollisionPlan.Method.Primitive, CollisionPlan.Resolve(plan, "Wheel[0]").method, preset.name);
                if (!applied) continue;
                var row = CollisionPlan.Resolve(plan, "");
                Assert.AreEqual(preset.target, plan.target, preset.name);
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
        public void WhatTheKindOfObjectSets_IsNoChangeOfTheUsers()
        {
            var uses = CollisionPlan.Uses(CollisionPlan.Method.Proxy);
            var plan = new CollisionPlan.Model();
            Assert.IsTrue(CollisionPresets.IsTunedAsKind(plan, uses), "nothing is set on Automatic");
            int prop = CollisionPresets.DefaultIndex;
            CollisionPresets.Apply(CollisionPresets.All[prop], plan);
            Assert.IsTrue(CollisionPresets.IsTunedAsKind(plan, uses), "Static Prop sets the corners and the triangles itself");
            CollisionPlan.Edit(plan, "").maxTriangles = 200;
            Assert.IsFalse(CollisionPresets.IsTunedAsKind(plan, uses));
            Assert.AreEqual(-1, CollisionPresets.Matching(plan));
            CollisionPresets.TuneAsKind(plan);
            Assert.IsTrue(CollisionPresets.IsTunedAsKind(plan, uses));
            Assert.AreEqual(prop, CollisionPresets.Matching(plan), "Defaults gives back what the kind set, not a kind without it");
            foreach (var preset in CollisionPresets.All)
            {
                if (!CollisionPresets.Apply(preset, plan)) continue;
                Assert.IsTrue(CollisionPresets.IsTunedAsKind(plan, CollisionPlan.Uses(preset.row.method, preset.target)), preset.name);
            }
            // A method no kind has on this body: what a plan starts with.
            CollisionPresets.Apply(CollisionPresets.All[prop], plan);
            CollisionPlan.Edit(plan, "").method = CollisionPlan.Method.Hull;
            Assert.IsTrue(CollisionPresets.IsTunedAsKind(plan, CollisionPlan.Uses(CollisionPlan.Method.Hull)));
            CollisionPlan.Edit(plan, "").maxVertices = 40;
            Assert.IsFalse(CollisionPresets.IsTunedAsKind(plan, CollisionPlan.Uses(CollisionPlan.Method.Hull)));
            CollisionPresets.TuneAsKind(plan);
            Assert.IsTrue(CollisionPresets.IsTunedAsKind(plan, CollisionPlan.Uses(CollisionPlan.Method.Hull)));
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
            StringAssert.StartsWith("Cells of 5 cm", remarks[0]);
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
        public void AMeshTakenApart_SaysSo_AndAPieceKeptInOneMeshSaysThat()
        {
            var apart = new CollisionReport.Node { path = "Chair", built = CollisionReport.Built.Apart, apart = 7 };
            Assert.AreEqual("Chair: its 7 pieces are parts of their own", CollisionReport.Headline(apart));
            Assert.IsTrue(CollisionReport.Empty(apart));
            Assert.IsEmpty(CollisionReport.Remarks(apart));

            var rest = new CollisionReport.Node { path = "Chair", built = CollisionReport.Built.Proxy, apart = 2, sourceTriangles = 500, resultTriangles = 60, tolerance = .02f, raisedTo = .02f };
            StringAssert.Contains("2 of its pieces are parts of their own", string.Join("\n", CollisionReport.Remarks(rest)));

            var element = new CollisionReport.Node
            {
                path = "Chair ▸ piece 3", built = CollisionReport.Built.Shape, shape = "box", corners = 8, sourceTriangles = 12, resultTriangles = 12,
                size = 1f, inOneMesh = true,
            };
            StringAssert.StartsWith("Chair ▸ piece 3: box", CollisionReport.Headline(element));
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
            StringAssert.Contains("2 pieces smaller than 4 cm left out", said);
            StringAssert.Contains("1 piece inside another's shape left to it", said);

            node.joinedAt = .066f;
            Assert.IsTrue(CollisionReport.Joined(node));
            StringAssert.Contains("Pieces joined to fit Max Shapes of 8: a shape stands up to 6.6 cm from the part, 3.3× the tolerance",
                string.Join("\n", CollisionReport.Remarks(node)));

            var one = new CollisionReport.Node { path = "Crate", built = CollisionReport.Built.Compound, boxes = 1, sourceTriangles = 12, resultTriangles = 12 };
            StringAssert.StartsWith("Crate: compound of 1 convex shape (1 box)", CollisionReport.Headline(one));
        }

        [Test]
        public void APartWithNothingMade_SaysWhichAndWhy_AndCountsNoTriangles()
        {
            var kept = new CollisionReport.Node { path = "Body[0]", built = CollisionReport.Built.Kept, why = "the model already has a collision mesh for it", sourceTriangles = 900 };
            var none = new CollisionReport.Node { path = "Bolt[0]", built = CollisionReport.Built.None, sourceTriangles = 40 };
            var lod = new CollisionReport.Node { path = "Seat[0]", built = CollisionReport.Built.Lod, lod = 2, sourceTriangles = 900, resultTriangles = 120 };
            Assert.AreEqual("Body[0]: the collision mesh already in the model is kept", CollisionReport.Headline(kept));
            CollectionAssert.AreEqual(new[] { "Auto: the model already has a collision mesh for it" }, CollisionReport.Remarks(kept));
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
        public void ACollisionMeshAlreadyInTheModel_IsSaidToLeaveWithTheSave_OrWhyItStays()
        {
            var leaves = new CollisionReport.HandMade { name = "Chair_COL" };
            StringAssert.Contains("'Chair_COL', already in the model, leaves the FBX with the save", CollisionReport.Line(leaves));
            StringAssert.Contains("Make Colliders", CollisionReport.Line(leaves), "what uses its mesh as a collider has to be made again");

            string forNothing = CollisionReport.Line(new CollisionReport.HandMade { name = "Chair_COL", nothingMade = true });
            StringAssert.Contains("leaves the FBX with the save, and nothing is made in its place", forNothing);
            StringAssert.DoesNotContain("takes its place", forNothing);
            StringAssert.DoesNotContain("made here", CollisionReport.Line(new CollisionReport.HandMade { name = "Chair_COL", nothingMade = true, stays = true, holds = "Socket" }));

            var shared = new CollisionReport.HandMade { name = "Table_COL", stays = true, part = "Legs", why = "has no collider" };
            Assert.AreEqual("'Table_COL', already in the model, stays in the FBX beside the collision made here: it is also the collision of Legs, which has no collider",
                CollisionReport.Line(shared));

            var holds = new CollisionReport.HandMade { name = "Crate_COL", stays = true, holds = "Socket" };
            StringAssert.Contains("it holds 'Socket', which is no collision node", CollisionReport.Line(holds));
            var another = new CollisionReport.HandMade { name = "Crate_COL", stays = true, holds = "Lid_COL", holdsCollision = true };
            StringAssert.Contains("it holds 'Lid_COL', which is the collision of another part", CollisionReport.Line(another));

            var node = new CollisionReport.Node { path = "Chair[0]", built = CollisionReport.Built.Lod, lod = 1, sourceTriangles = 900, resultTriangles = 120 };
            string text = CollisionReport.Text(new[] { node }, new[] { leaves, shared });
            StringAssert.Contains("Chair_COL", text);
            StringAssert.Contains("Table_COL", text);
            StringAssert.DoesNotContain("already in the model", CollisionReport.Text(new[] { node }));
        }

        [Test]
        public void ALengthIsSaidInTheUnitAPersonReadsItIn()
        {
            Assert.AreEqual("0 mm", CollisionReport.Length(0));
            Assert.AreEqual("under 0.1 mm", CollisionReport.Length(.00001f));
            Assert.AreEqual("0.4 mm", CollisionReport.Length(.0004f));
            Assert.AreEqual("9.5 mm", CollisionReport.Length(.0095f));
            Assert.AreEqual("1 cm", CollisionReport.Length(.01f));
            Assert.AreEqual("2.1 cm", CollisionReport.Length(.0213f));
            Assert.AreEqual("99 cm", CollisionReport.Length(.99f));
            Assert.AreEqual("1 m", CollisionReport.Length(1f));
            Assert.AreEqual("12.5 m", CollisionReport.Length(12.5f));
        }

        [Test]
        public void ANodeScaledInTheScene_SaysItsLengthsAsTheyLieThere()
        {
            // A mesh drawn in centimetres on a node scaled to a hundredth: its units are no metres.
            var node = new CollisionReport.Node
            {
                mesh = "Crate", built = CollisionReport.Built.Shape, shape = "box", corners = 8, sourceTriangles = 12, resultTriangles = 12,
                air = 2, size = 100, metres = .01f,
            };
            StringAssert.StartsWith("Stands up to 2 cm from the model (2% of its size)", CollisionReport.Remarks(node)[0]);
        }

        [Test]
        public void TheMethodsAreNamedAsTheTabShowsThem()
        {
            Assert.AreEqual("As Above", CollisionReport.Method(CollisionPlan.Method.Inherit));
            Assert.AreEqual("Auto", CollisionReport.Method(CollisionPlan.Method.Auto));
            Assert.AreEqual("LOD", CollisionReport.Method(CollisionPlan.Method.Lod));
            Assert.AreEqual("Keep Existing", CollisionReport.Method(CollisionPlan.Method.Keep));
            Assert.AreEqual("Join", CollisionReport.Method(CollisionPlan.Method.Join));
        }
    }
}
