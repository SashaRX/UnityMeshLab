using System.Collections.Generic;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    // A model's collision as a plan over its parts: a row sets only what it wants different and
    // takes the rest from the row above, Auto decides a part's method from what the part is, and
    // a part set to Join gives its geometry to the nearest row above that is not joined.
    public class CollisionPlanTests
    {
        const string Body = "Body[0]";
        const string Wheels = "Wheels[0]";
        const string Left = "Wheels[0]/Wheel[0]";
        const string Right = "Wheels[0]/Wheel[1]";
        const string Bolt = "Wheels[0]/Wheel[1]/Bolt[0]";

        static CollisionPlan.Model Plan(params CollisionPlan.Choice[] rows) =>
            new CollisionPlan.Model { rows = new List<CollisionPlan.Choice>(rows) };

        static CollisionPlan.Choice Row(string path, CollisionPlan.Method method = CollisionPlan.Method.Inherit) =>
            new CollisionPlan.Choice { path = path, method = method };

        // ── Rows ──

        [Test]
        public void EmptyPlan_EveryRowIsAutoAtTheDefaults_NothingItsOwn()
        {
            var plan = Plan();
            foreach (string path in new[] { "", Body, Bolt })
            {
                var row = CollisionPlan.Resolve(plan, path);
                Assert.That(row.method, Is.EqualTo(CollisionPlan.Method.Auto), path);
                Assert.That(row.tolerance, Is.EqualTo(CollisionProxy.Settings.Default.tolerance), path);
                Assert.That(row.minDetail, Is.EqualTo(CollisionProxy.Settings.Default.minDetail), path);
                Assert.That(row.maxVertices, Is.EqualTo(CollisionProxy.Settings.Default.maxVertices), path);
                Assert.That(row.maxTriangles, Is.EqualTo(0), path);
                Assert.That(row.resolution, Is.EqualTo(CollisionWrap.Settings.Default.resolution), path);
                Assert.That(row.primitive, Is.EqualTo(CollisionConvex.Want.Primitive), path);
                Assert.That(row.own, Is.EqualTo(CollisionPlan.Sets.None), path);
            }
        }

        [Test]
        public void Lineage_IsTheModelThenEachRowDownToTheRow()
        {
            Assert.That(CollisionPlan.Lineage(""), Is.EqualTo(new[] { "" }));
            Assert.That(CollisionPlan.Lineage(null), Is.EqualTo(new[] { "" }));
            Assert.That(CollisionPlan.Lineage(Body), Is.EqualTo(new[] { "", Body }));
            Assert.That(CollisionPlan.Lineage(Bolt), Is.EqualTo(new[] { "", Wheels, Right, Bolt }));
            Assert.That(CollisionPlan.Above(Bolt), Is.EqualTo(Right));
            Assert.That(CollisionPlan.Above(Wheels), Is.EqualTo(""));
            Assert.That(CollisionPlan.Above(""), Is.Null);
        }

        [Test]
        public void Row_TheRootOfTheModelIsTheModelsRow()
        {
            Assert.That(CollisionPlan.Row("."), Is.EqualTo(""));
            Assert.That(CollisionPlan.Row(null), Is.EqualTo(""));
            Assert.That(CollisionPlan.Row(Left), Is.EqualTo(Left));
        }

        [Test]
        public void WhatTheModelSets_EveryRowTakes()
        {
            var model = Row("", CollisionPlan.Method.Wrap);
            model.tolerance = .05f;
            model.resolution = 96;
            var plan = Plan(model);

            var row = CollisionPlan.Resolve(plan, Bolt);
            Assert.That(row.method, Is.EqualTo(CollisionPlan.Method.Wrap));
            Assert.That(row.tolerance, Is.EqualTo(.05f));
            Assert.That(row.resolution, Is.EqualTo(96));
            Assert.That(row.minDetail, Is.EqualTo(CollisionProxy.Settings.Default.minDetail), "what the model does not set stays at the default");
            Assert.That(row.own, Is.EqualTo(CollisionPlan.Sets.None), "taken from above: not the row's own");

            var top = CollisionPlan.Resolve(plan, "");
            Assert.That(top.own, Is.EqualTo(CollisionPlan.Sets.Method | CollisionPlan.Sets.Tolerance | CollisionPlan.Sets.Resolution));
        }

        [Test]
        public void TheNearestRowAboveThatSets_Decides_OneSettingAtATime()
        {
            var model = Row("", CollisionPlan.Method.Proxy);
            model.tolerance = .05f;
            var wheels = Row(Wheels, CollisionPlan.Method.Primitive);
            wheels.primitive = (int)CollisionConvex.Want.Capsule;
            var right = Row(Right);
            right.tolerance = .01f;
            var plan = Plan(right, model, wheels);

            var body = CollisionPlan.Resolve(plan, Body);
            Assert.That(body.method, Is.EqualTo(CollisionPlan.Method.Proxy));
            Assert.That(body.tolerance, Is.EqualTo(.05f));

            var left = CollisionPlan.Resolve(plan, Left);
            Assert.That(left.method, Is.EqualTo(CollisionPlan.Method.Primitive));
            Assert.That(left.primitive, Is.EqualTo(CollisionConvex.Want.Capsule));
            Assert.That(left.tolerance, Is.EqualTo(.05f), "the group sets no tolerance: the model's");
            Assert.That(left.own, Is.EqualTo(CollisionPlan.Sets.None));

            var mine = CollisionPlan.Resolve(plan, Right);
            Assert.That(mine.method, Is.EqualTo(CollisionPlan.Method.Primitive), "the row sets no method: the group's");
            Assert.That(mine.tolerance, Is.EqualTo(.01f));
            Assert.That(mine.own, Is.EqualTo(CollisionPlan.Sets.Tolerance));

            Assert.That(CollisionPlan.Resolve(plan, Bolt).tolerance, Is.EqualTo(.01f), "and what is below the row takes the row's");
        }

        [Test]
        public void ARowOfAnotherBranch_SetsNothingHere()
        {
            // "Wheels[0]/Wheel[1]" is no row above "Wheels[0]/Wheel[10]", though its path begins with it.
            var plan = Plan(Row(Right, CollisionPlan.Method.None));
            Assert.That(CollisionPlan.Resolve(plan, "Wheels[0]/Wheel[10]").method, Is.EqualTo(CollisionPlan.Method.Auto));
            Assert.That(CollisionPlan.Resolve(plan, Left).method, Is.EqualTo(CollisionPlan.Method.Auto));
        }

        [Test]
        public void Reset_TheRowIsAsTheRowAboveAgain()
        {
            var plan = Plan(Row(Wheels, CollisionPlan.Method.Hull), Row(Right, CollisionPlan.Method.None));
            CollisionPlan.Reset(plan, Right);
            Assert.That(CollisionPlan.Find(plan, Right), Is.Null);
            Assert.That(CollisionPlan.Resolve(plan, Right).method, Is.EqualTo(CollisionPlan.Method.Hull));
            Assert.That(CollisionPlan.Resolve(plan, Right).own, Is.EqualTo(CollisionPlan.Sets.None));
        }

        [Test]
        public void Edit_AddsTheRowOnce_TidyDropsRowsThatSetNothing()
        {
            var plan = Plan();
            var row = CollisionPlan.Edit(plan, Left);
            Assert.That(CollisionPlan.Edit(plan, Left), Is.SameAs(row));
            Assert.That(plan.rows, Has.Count.EqualTo(1));

            CollisionPlan.Tidy(plan);
            Assert.That(plan.rows, Is.Empty, "a row that sets nothing is not kept");

            row = CollisionPlan.Edit(plan, Left);
            row.resolution = 32;
            CollisionPlan.Edit(plan, Body);
            CollisionPlan.Tidy(plan);
            Assert.That(plan.rows, Has.Count.EqualTo(1));
            Assert.That(CollisionPlan.Find(plan, Left).resolution, Is.EqualTo(32));
        }

        // ── The rule ──

        static CollisionPlan.Facts Part(float sizeShare = .5f, float hullAir = .2f, bool handMade = false, int lods = 1) =>
            new CollisionPlan.Facts { sizeShare = sizeShare, hullAir = hullAir, handMade = handMade, lods = lods };

        static CollisionPlan.Decision Auto(CollisionPlan.Facts facts, CollisionPlan.Target target = CollisionPlan.Target.Static) =>
            CollisionPlan.Decide(CollisionPlan.Defaults, target, facts);

        static CollisionPlan.Decision Named(CollisionPlan.Method method, CollisionPlan.Facts facts, CollisionPlan.Target target = CollisionPlan.Target.Static, int lod = 1)
        {
            var row = CollisionPlan.Defaults;
            row.method = method;
            row.lod = lod;
            return CollisionPlan.Decide(row, target, facts);
        }

        [Test]
        public void Auto_APartWithACollisionMeshMadeByHand_KeepsIt()
        {
            // Before every other reason: the artist's mesh is the answer even for a crumb or a box.
            var decision = Auto(Part(sizeShare: .01f, hullAir: 0, handMade: true), CollisionPlan.Target.Dynamic);
            Assert.That(decision.method, Is.EqualTo(CollisionPlan.Method.Keep));
            Assert.That(decision.why, Is.Not.Empty);
            Assert.That(decision.blocked, Is.Null);
        }

        [Test]
        public void Auto_APartSmallerThanTheDetail_GetsNone()
        {
            Assert.That(Auto(Part(sizeShare: .03f, hullAir: 0)).method, Is.EqualTo(CollisionPlan.Method.None));
            Assert.That(Auto(Part(sizeShare: .04f, hullAir: 0)).method, Is.EqualTo(CollisionPlan.Method.Hull), "a part of the detail's size itself stays");
        }

        [Test]
        public void Auto_APartItsHullFollows_IsThatHull_StillOrMoving()
        {
            Assert.That(Auto(Part(hullAir: .02f)).method, Is.EqualTo(CollisionPlan.Method.Hull));
            Assert.That(Auto(Part(hullAir: .02f), CollisionPlan.Target.Dynamic).method, Is.EqualTo(CollisionPlan.Method.Hull));
        }

        [Test]
        public void Auto_TheRest_AProxyWhereTheModelStandsStill_ACompoundWhereItMoves()
        {
            Assert.That(Auto(Part(hullAir: .021f)).method, Is.EqualTo(CollisionPlan.Method.Proxy));
            Assert.That(Auto(Part(hullAir: .021f), CollisionPlan.Target.Dynamic).method, Is.EqualTo(CollisionPlan.Method.Compound));
            Assert.That(Auto(Part(hullAir: -1)).method, Is.EqualTo(CollisionPlan.Method.Proxy), "a hull that was not measured follows nothing");
        }

        [Test]
        public void Auto_SaysWhy_ANamedMethodDoesNot()
        {
            Assert.That(Auto(Part()).why, Is.Not.Empty);
            Assert.That(Auto(Part(sizeShare: .01f)).why, Does.Contain("4%"));
            Assert.That(Named(CollisionPlan.Method.Wrap, Part()).why, Is.Null);
        }

        [Test]
        public void ANamedMethod_Stays_WhateverThePartIs()
        {
            foreach (var method in new[] { CollisionPlan.Method.Proxy, CollisionPlan.Method.Wrap, CollisionPlan.Method.Hull, CollisionPlan.Method.Primitive, CollisionPlan.Method.None, CollisionPlan.Method.Join })
            {
                var decision = Named(method, Part(sizeShare: .01f, hullAir: 0, handMade: true));
                Assert.That(decision.method, Is.EqualTo(method));
                Assert.That(decision.blocked, Is.Null, method.ToString());
            }
        }

        [Test]
        public void MaxShapes_IsTheDefaultUntilARowSetsIt_AndGoesDownFromThere()
        {
            var plan = Plan(Row("", CollisionPlan.Method.Compound));
            Assert.That(CollisionPlan.Resolve(plan, Bolt).maxShapes, Is.EqualTo(CollisionCompound.Settings.Default.maxShapes));
            Assert.That(CollisionPlan.Resolve(plan, "").own, Is.EqualTo(CollisionPlan.Sets.Method), "a plan saved before the setting was there sets none");

            CollisionPlan.Edit(plan, "").maxShapes = 4;
            var row = CollisionPlan.Resolve(plan, Bolt);
            Assert.That(row.maxShapes, Is.EqualTo(4));
            Assert.That(row.own, Is.EqualTo(CollisionPlan.Sets.None));
            Assert.That(CollisionPlan.Resolve(plan, "").own & CollisionPlan.Sets.MaxShapes, Is.Not.EqualTo(CollisionPlan.Sets.None));
        }

        [Test]
        public void AMeshOnAModelThatMoves_IsRefused_AConvexShapeIsNot()
        {
            foreach (var method in new[] { CollisionPlan.Method.Proxy, CollisionPlan.Method.Wrap, CollisionPlan.Method.Lod })
            {
                Assert.That(CollisionPlan.IsMesh(method), Is.True);
                var decision = Named(method, Part(lods: 3), CollisionPlan.Target.Dynamic);
                Assert.That(decision.method, Is.EqualTo(method), "the choice stays: only its reason is shown");
                Assert.That(decision.blocked, Does.Contain("Stands Still"), method.ToString());
            }
            foreach (var method in new[] { CollisionPlan.Method.Compound, CollisionPlan.Method.Hull, CollisionPlan.Method.Primitive, CollisionPlan.Method.None })
            {
                Assert.That(CollisionPlan.IsMesh(method), Is.False);
                Assert.That(Named(method, Part(), CollisionPlan.Target.Dynamic).blocked, Is.Null, method.ToString());
            }
        }

        [Test]
        public void ALodThePartDoesNotHave_IsRefused()
        {
            Assert.That(Named(CollisionPlan.Method.Lod, Part(lods: 3), lod: 2).blocked, Is.Null);
            Assert.That(Named(CollisionPlan.Method.Lod, Part(lods: 3), lod: 3).blocked, Does.Contain("LOD2"));
            Assert.That(Named(CollisionPlan.Method.Lod, Part(lods: 1), lod: 1).blocked, Does.Contain("no other LOD"));
        }

        [Test]
        public void KeepWithNoMeshMadeByHand_IsRefused()
        {
            Assert.That(Named(CollisionPlan.Method.Keep, Part(handMade: true)).blocked, Is.Null);
            Assert.That(Named(CollisionPlan.Method.Keep, Part()).blocked, Does.Contain("no collision mesh for this part"));
        }

        // ── The generators' settings ──

        [Test]
        public void ARowsSettingsAreTheGeneratorsSettings()
        {
            var row = CollisionPlan.Defaults;
            row.tolerance = .03f;
            row.minDetail = .05f;
            row.maxVertices = 12;
            row.maxTriangles = 200;
            row.resolution = 48;

            var proxy = CollisionPlan.Proxy(row);
            Assert.That((proxy.tolerance, proxy.minDetail, proxy.maxVertices, proxy.maxTriangles), Is.EqualTo((.03f, .05f, 12, 200)));
            row.maxShapes = 5;
            var compound = CollisionPlan.Compound(row);
            Assert.That((compound.tolerance, compound.minDetail, compound.maxVertices, compound.maxShapes), Is.EqualTo((.03f, .05f, 12, 5)));
            Assert.That(CollisionCompound.ValidSettings(compound), Is.True);
            Assert.That(CollisionPlan.Compound(CollisionPlan.Defaults).maxShapes, Is.EqualTo(CollisionCompound.Settings.Default.maxShapes));
            Assert.That(CollisionProxy.ValidSettings(proxy), Is.True);

            var wrap = CollisionPlan.Wrap(row);
            Assert.That((wrap.resolution, wrap.tolerance, wrap.minDetail), Is.EqualTo((48, .03f, .05f)));
            Assert.That(CollisionWrap.ValidSettings(wrap), Is.True);

            var hull = CollisionPlan.Shape(row, CollisionPlan.Method.Hull);
            Assert.That((hull.want, hull.tolerance, hull.maxVertices), Is.EqualTo((CollisionConvex.Want.Hull, .03f, 12)));

            Assert.That(CollisionPlan.Shape(row, CollisionPlan.Method.Primitive).want, Is.EqualTo(CollisionConvex.Want.Primitive), "the closest where the row names none");
            row.primitive = CollisionConvex.Want.Capsule;
            Assert.That(CollisionPlan.Shape(row, CollisionPlan.Method.Primitive).want, Is.EqualTo(CollisionConvex.Want.Capsule));
            Assert.That(CollisionPlan.Shape(row, CollisionPlan.Method.Hull).want, Is.EqualTo(CollisionConvex.Want.Hull), "a hull is a hull whatever primitive the row names");
            row.primitive = CollisionConvex.Want.Hull;
            Assert.That(CollisionPlan.Shape(row, CollisionPlan.Method.Primitive).want, Is.EqualTo(CollisionConvex.Want.Primitive), "a hull is no primitive");
        }

        [Test]
        public void AMethodUsesItsOwnSettingsOnly()
        {
            Assert.That(CollisionPlan.Uses(CollisionPlan.Method.Proxy), Is.EqualTo(CollisionPlan.Uses(CollisionPlan.Method.Auto)));
            Assert.That(CollisionPlan.Uses(CollisionPlan.Method.Wrap) & CollisionPlan.Sets.Resolution, Is.Not.EqualTo(CollisionPlan.Sets.None));
            Assert.That(CollisionPlan.Uses(CollisionPlan.Method.Proxy) & CollisionPlan.Sets.Resolution, Is.EqualTo(CollisionPlan.Sets.None));
            Assert.That(CollisionPlan.Uses(CollisionPlan.Method.Primitive), Is.EqualTo(CollisionPlan.Sets.Primitive | CollisionPlan.Sets.Elements));
            Assert.That(CollisionPlan.Uses(CollisionPlan.Method.Lod), Is.EqualTo(CollisionPlan.Sets.Lod));
            Assert.That(CollisionPlan.Uses(CollisionPlan.Method.Compound) & CollisionPlan.Sets.MaxShapes, Is.Not.EqualTo(CollisionPlan.Sets.None));
            Assert.That(CollisionPlan.Uses(CollisionPlan.Method.Compound) & CollisionPlan.Sets.MaxTriangles, Is.EqualTo(CollisionPlan.Sets.None));
            Assert.That(CollisionPlan.Uses(CollisionPlan.Method.Auto, CollisionPlan.Target.Dynamic), Is.EqualTo(CollisionPlan.Uses(CollisionPlan.Method.Compound)),
                "Auto on a model that moves shows what its compound reads");
            foreach (var method in new[] { CollisionPlan.Method.Keep, CollisionPlan.Method.None, CollisionPlan.Method.Join })
                Assert.That(CollisionPlan.Uses(method), Is.EqualTo(CollisionPlan.Sets.None), method.ToString());
        }

        // ── Elements ──

        [Test]
        public void AnElementsRow_IsUnderItsMeshsRow()
        {
            string third = CollisionPlan.Element(Right, 2);
            Assert.That(third, Is.EqualTo(Right + "#2"));
            Assert.That(CollisionPlan.Above(third), Is.EqualTo(Right));
            Assert.That(CollisionPlan.Lineage(third), Is.EqualTo(new[] { "", Wheels, Right, third }));
            Assert.That(CollisionPlan.IsElement(third, out string mesh, out int index), Is.True);
            Assert.That(mesh, Is.EqualTo(Right));
            Assert.That(index, Is.EqualTo(2));
            Assert.That(CollisionPlan.IsElement(Right, out _, out _), Is.False);
            // The model's own mesh has elements too.
            string ofModel = CollisionPlan.Element("", 0);
            Assert.That(CollisionPlan.Above(ofModel), Is.EqualTo(""));
            Assert.That(CollisionPlan.Lineage(ofModel), Is.EqualTo(new[] { "", ofModel }));
        }

        [Test]
        public void AnElement_GoesWithItsMesh_UnlessItsRowNamesAMethod()
        {
            var plan = Plan(Row(CollisionPlan.Element(Body, 1), CollisionPlan.Method.Hull), Row(CollisionPlan.Element(Body, 3), CollisionPlan.Method.None));
            Assert.That(CollisionPlan.Apart(plan, Body, 5), Is.EqualTo(new[] { false, true, false, true, false }));
            Assert.That(CollisionPlan.IsApart(plan, Body, 1), Is.True);
            Assert.That(CollisionPlan.IsApart(plan, Body, 2), Is.False);
            Assert.That(CollisionPlan.LooksAtElements(plan, Body), Is.True);
            Assert.That(CollisionPlan.LooksAtElements(plan, Left), Is.False, "another mesh's elements are not looked at");
            Assert.That(CollisionPlan.ElementRows(plan, Body), Is.EqualTo(new[] { 1, 3 }));
            Assert.That(CollisionPlan.ElementRows(plan, Left), Is.Empty);
            // A row that only sets a tolerance names no method: the element stays with its mesh.
            var tuned = Plan(new CollisionPlan.Choice { path = CollisionPlan.Element(Body, 0), tolerance = .01f });
            Assert.That(CollisionPlan.Apart(tuned, Body, 1), Is.EqualTo(new[] { false }));
            Assert.That(CollisionPlan.LooksAtElements(tuned, Body), Is.False);
        }

        [Test]
        public void ElementsApart_IsTakenFromTheRowAbove_AndAnElementCanGoBackToItsMesh()
        {
            // The model takes every mesh's elements apart; the wheels group keeps its meshes whole.
            var plan = Plan(new CollisionPlan.Choice { path = "", method = CollisionPlan.Method.Hull, elements = 2 },
                new CollisionPlan.Choice { path = Wheels, elements = 1 },
                Row(CollisionPlan.Element(Body, 0), CollisionPlan.Method.Join));
            Assert.That(CollisionPlan.Resolve(plan, Body).apart, Is.True);
            Assert.That(CollisionPlan.Resolve(plan, Body).own & CollisionPlan.Sets.Elements, Is.EqualTo(CollisionPlan.Sets.None));
            Assert.That(CollisionPlan.Resolve(plan, Left).apart, Is.False);
            Assert.That(CollisionPlan.Resolve(plan, Wheels).own, Is.EqualTo(CollisionPlan.Sets.Elements));
            Assert.That(CollisionPlan.Apart(plan, Body, 3), Is.EqualTo(new[] { false, true, true }), "the first was put back with its mesh");
            Assert.That(CollisionPlan.Apart(plan, Left, 2), Is.EqualTo(new[] { false, false }));
            Assert.That(CollisionPlan.LooksAtElements(plan, Body), Is.True);
            Assert.That(CollisionPlan.LooksAtElements(plan, Left), Is.False);
            // An element taken apart is made by its mesh's method and settings unless its own row says otherwise.
            Assert.That(CollisionPlan.Resolve(plan, CollisionPlan.Element(Body, 1)).method, Is.EqualTo(CollisionPlan.Method.Hull));
        }

        [Test]
        public void AJoinedMeshsElements_GoWithIt_ButOneNamedIsItsOwn()
        {
            var plan = Plan(new CollisionPlan.Choice { path = "", elements = 2 }, Row(Left, CollisionPlan.Method.Join),
                Row(CollisionPlan.Element(Left, 1), CollisionPlan.Method.Primitive));
            Assert.That(CollisionPlan.Apart(plan, Left, 3), Is.EqualTo(new[] { false, true, false }));
            Assert.That(CollisionPlan.LooksAtElements(plan, Left), Is.True);
        }

        [Test]
        public void ARowThatOnlySetsElements_IsKept_OneThatSetsNothingIsNot()
        {
            var plan = Plan(new CollisionPlan.Choice { path = Body, elements = 2 }, new CollisionPlan.Choice { path = Left });
            CollisionPlan.Tidy(plan);
            Assert.That(plan.rows.Count, Is.EqualTo(1));
            Assert.That(plan.rows[0].path, Is.EqualTo(Body));
            // A plan saved before the setting was there reads its rows with 0: not set.
            Assert.That(new CollisionPlan.Choice().elements, Is.EqualTo(0));
            Assert.That(CollisionPlan.Resolve(Plan(), Body).apart, Is.False);
        }

        [Test]
        public void AnElement_HasNoLodAndNoHandMadeMeshOfItsOwn()
        {
            var element = new CollisionPlan.Facts { element = true, lods = 1, sizeShare = .3f, hullAir = -1 };
            Assert.That(Named(CollisionPlan.Method.Lod, element).blocked, Does.Contain("mesh's row"));
            Assert.That(Named(CollisionPlan.Method.Keep, element).blocked, Does.Contain("mesh's row"));
            Assert.That(Named(CollisionPlan.Method.Hull, element).blocked, Is.Null);
            string moving = Named(CollisionPlan.Method.Proxy, element, CollisionPlan.Target.Dynamic).blocked;
            Assert.That(moving, Does.Contain("choose Hull or Primitive"));
            Assert.That(moving, Does.Not.Contain("Compound"), "a piece's row does not offer it");
            Assert.That(Named(CollisionPlan.Method.Proxy, Part(), CollisionPlan.Target.Dynamic).blocked, Does.Contain("choose Compound, Hull or Primitive"));
            // Auto on an element: none for a small one, its hull where one follows it, else by the model's body.
            element.sizeShare = .01f;
            Assert.That(Auto(element).method, Is.EqualTo(CollisionPlan.Method.None));
            element.sizeShare = .3f;
            element.hullAir = .005f;
            Assert.That(Auto(element).method, Is.EqualTo(CollisionPlan.Method.Hull));
            element.hullAir = .2f;
            Assert.That(Auto(element).method, Is.EqualTo(CollisionPlan.Method.Proxy));
            Assert.That(Auto(element, CollisionPlan.Target.Dynamic).method, Is.EqualTo(CollisionPlan.Method.Compound));
        }

        // ── Parts ──

        static readonly string[] Meshes = { Body, Left, Right, Bolt };

        static string Words(List<CollisionPlan.Part> parts)
        {
            var words = new List<string>();
            foreach (var part in parts) words.Add("'" + part.host + "' <- " + string.Join(" + ", part.members));
            return string.Join("; ", words);
        }

        [Test]
        public void NothingJoined_EveryMeshIsAPartOfItsOwn()
        {
            Assert.That(Words(CollisionPlan.Parts(Plan(), Meshes)),
                Is.EqualTo($"'{Body}' <- {Body}; '{Left}' <- {Left}; '{Right}' <- {Right}; '{Bolt}' <- {Bolt}"));
        }

        [Test]
        public void AMeshSetToJoin_GoesToTheRowAbove_AGroupOrAMesh()
        {
            // The bolt into its wheel (a mesh row), the left wheel into the group (no mesh of its own).
            var plan = Plan(Row(Bolt, CollisionPlan.Method.Join), Row(Left, CollisionPlan.Method.Join));
            Assert.That(Words(CollisionPlan.Parts(plan, Meshes)),
                Is.EqualTo($"'{Body}' <- {Body}; '{Wheels}' <- {Left}; '{Right}' <- {Right} + {Bolt}"));
        }

        [Test]
        public void AGroupSetToJoin_EverythingBelowItGoesAboveIt()
        {
            var plan = Plan(Row(Wheels, CollisionPlan.Method.Join));
            Assert.That(Words(CollisionPlan.Parts(plan, Meshes)),
                Is.EqualTo($"'{Body}' <- {Body}; '' <- {Left} + {Right} + {Bolt}"));
        }

        [Test]
        public void ARowBelowAJoinedGroupThatNamesItsMethod_IsItsOwnPartAgain()
        {
            var plan = Plan(Row(Wheels, CollisionPlan.Method.Join), Row(Right, CollisionPlan.Method.Hull));
            Assert.That(Words(CollisionPlan.Parts(plan, Meshes)),
                Is.EqualTo($"'{Body}' <- {Body}; '' <- {Left}; '{Right}' <- {Right}; '{Bolt}' <- {Bolt}"));
            Assert.That(CollisionPlan.Resolve(plan, Bolt).method, Is.EqualTo(CollisionPlan.Method.Hull), "the bolt takes the wheel's method, not the group's Join");
        }

        [Test]
        public void TheModelSetToJoin_IsOnePartOfEverything_MadeByTheRule()
        {
            var plan = Plan(Row("", CollisionPlan.Method.Join));
            Assert.That(Words(CollisionPlan.Parts(plan, Meshes)), Is.EqualTo($"'' <- {Body} + {Left} + {Right} + {Bolt}"));
            Assert.That(CollisionPlan.HostSettings(plan, "").method, Is.EqualTo(CollisionPlan.Method.Auto));
        }

        [Test]
        public void APartsSettingsAreItsHosts()
        {
            var wheels = Row(Wheels, CollisionPlan.Method.Wrap);
            wheels.resolution = 32;
            var plan = Plan(wheels, Row(Left, CollisionPlan.Method.Join), Row(Right, CollisionPlan.Method.Join));
            var parts = CollisionPlan.Parts(plan, Meshes);
            // The bolt below the right wheel sets nothing: it is joined as its wheel is.
            Assert.That(Words(parts), Is.EqualTo($"'{Body}' <- {Body}; '{Wheels}' <- {Left} + {Right} + {Bolt}"));
            var host = CollisionPlan.HostSettings(plan, parts[1].host);
            Assert.That(host.method, Is.EqualTo(CollisionPlan.Method.Wrap));
            Assert.That(host.resolution, Is.EqualTo(32));
        }
    }
}
