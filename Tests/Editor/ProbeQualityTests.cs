using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The measure the placements are compared by: an object lit by the probes takes its light at a point inside it, so its own
    // surfaces are no wall between it and the probes; any other separating surface still is.
    public sealed class ProbeQualityTests
    {
        static ProbeSourceFilter Barrier(List<ProbeGeometrySource> sources)
        {
            var settings = new ProbeLayoutSettings();
            return new ProbeSourceFilter(source => ProbeLayout.Separates(sources[source], settings));
        }

        [Test]
        public void AnObjectsOwnShellIsNoWallButAnotherIs()
        {
            var rendered = new ProbeTestGeometry(Matrix4x4.identity);
            // A closed crate whose class separates light (as a car's glass or a pane), and a wall 3 m away.
            int crate = rendered.Source("", true, "Crate", 1f, 1f);
            int wall = rendered.Source("", true, "Wall", 6f, .2f);
            rendered.Box(new Vector3(-.5f, 0f, -.5f), new Vector3(.5f, 1f, .5f), crate);
            rendered.Box(new Vector3(2.9f, -1f, -3f), new Vector3(3.1f, 3f, 3f), wall);
            var geometry = rendered.Build();
            var barrier = Barrier(rendered.Sources);
            var centre = new Vector3(0f, .5f, 0f);
            var own = new HashSet<int> { crate };
            var near = new Vector3(-2f, .5f, 0f);
            var past = new Vector3(5f, .5f, 0f);

            Assert.IsTrue(ProbeQuality.Wall(geometry, barrier, centre, near, null, out _), "as the layouts measured it: its own shell a wall");
            Assert.IsFalse(ProbeQuality.Wall(geometry, barrier, centre, near, own, out _), "its own shell passed through");
            Assert.IsTrue(ProbeQuality.Wall(geometry, barrier, centre, past, own, out _), "the wall past it still separates");
        }

        // An object's own surfaces are its parts in its group of the geometry (a door's glass with its leaf), not those of a group
        // with architecture in it or larger than an object (a room's).
        [Test]
        public void AnObjectsOwnSurfacesAreItsGroupsNotARoomsGroup()
        {
            var sources = new List<ProbeGeometrySource>
            {
                new ProbeGeometrySource { path = "Door/Leaf", rendererId = 1, group = "Door", groupSize = 2.1f },
                new ProbeGeometrySource { path = "Door/Glass", rendererId = 2, group = "Door", groupSize = 2.1f, transparent = true },
                new ProbeGeometrySource { path = "Room/Wall", rendererId = 3, group = "Room", groupSize = 8f, architecture = true },
                new ProbeGeometrySource { path = "Room/Lamp", rendererId = 4, group = "Room", groupSize = 8f },
            };
            var points = new List<(Vector3, int, string)> { (new Vector3(0f, 1f, 0f), 1, "Leaf"), (new Vector3(3f, 2f, 0f), 4, "Lamp") };
            var receivers = ProbeQuality.ObjectReceivers(points, new ProbeBox(new Vector3(-5f, -1f, -5f), new Vector3(5f, 4f, 5f)), sources);

            Assert.AreEqual(2, receivers.Count);
            CollectionAssert.AreEquivalent(new[] { 0, 1 }, receivers[0].own, "the leaf and its glass");
            CollectionAssert.AreEquivalent(new[] { 3 }, receivers[1].own, "the lamp alone: its group is a room's");
        }

        [Test]
        public void ReceiversOutsideTheProbesAndBehindAWallAreCounted()
        {
            var rendered = new ProbeTestGeometry(Matrix4x4.identity);
            int wall = rendered.Source("", true, "Wall", 6f, .2f);
            rendered.Box(new Vector3(-.1f, -1f, -5f), new Vector3(.1f, 4f, 5f), wall);
            var geometry = rendered.Build();
            var barrier = Barrier(rendered.Sources);
            var settings = new ProbeLayoutSettings();
            var left = new List<Vector3> { new Vector3(-1f, 0f, -2f), new Vector3(-1f, 0f, 2f), new Vector3(-1f, 3f, 0f), new Vector3(-4f, 1f, 0f) };
            var inLeft = new ProbeReceiver { position = new Vector3(-1.5f, 1f, 0f), zone = "left" };

            var clean = ProbeQuality.Measure(left, new[] { inLeft }, geometry, barrier, settings, UnityEditor.Lightmapping.Tetrahedralize, null);
            Assert.AreEqual(0, clean.Problematic, "inside its own side's probes");

            // One probe past the wall: a receiver just past the wall blends the left side's; one far off is outside them all.
            var both = left.Concat(new[] { new Vector3(3f, 1f, 0f) }).ToList();
            var receivers = new[]
            {
                new ProbeReceiver { position = new Vector3(.5f, 1f, 0f), zone = "right" },
                new ProbeReceiver { position = new Vector3(20f, 1f, 0f), zone = "far" },
            };
            var report = ProbeQuality.Measure(both, receivers, geometry, barrier, settings, UnityEditor.Lightmapping.Tetrahedralize, null);

            Assert.AreEqual(2, report.Players);
            Assert.AreEqual(1, report.PlayersOutside, "the far one");
            Assert.AreEqual(1, report.PlayersLeaking, "the one past the wall");
            Assert.AreEqual("right", report.Problems.Single(problem => problem.inside).receiver.zone);
        }

        // A room's repairs grow with it: the budget of a small room for each PointsPerBudget use points begun.
        [Test]
        public void TheRepairBudgetGrowsWithTheRoom()
        {
            var settings = new ProbeLayoutSettings { MaxAdded = 40, FixesPerIteration = 8, PointsPerBudget = 500 };
            Assert.AreEqual((40, 8), ProbeLayout.Budget(0, settings));
            Assert.AreEqual((40, 8), ProbeLayout.Budget(500, settings));
            Assert.AreEqual((80, 16), ProbeLayout.Budget(501, settings));
            Assert.AreEqual((400, 80), ProbeLayout.Budget(4712, settings), "the Univer's hall on Level_Plan");
            Assert.AreEqual(0, ProbeLayout.Budget(4712, new ProbeLayoutSettings { MaxAdded = 0 }).maxAdded, "no repairs stay none");
        }

        [Test]
        public void AClosePairOfTwoProbesAtOpeningsIsCountedApart()
        {
            // A door's jambs on its two sides, 0.3 m apart; a room's probe close to one of them only; two fillers 0.2 m apart.
            Vector3 inner = new Vector3(0f, 1f, 0f), outer = new Vector3(0f, 1f, .3f), beside = new Vector3(.4f, 1.2f, -.2f);
            var probes = new[] { inner, outer, beside, new Vector3(5f, 2f, 5f), new Vector3(5.2f, 2f, 5f) };
            var openings = new HashSet<Vector3>(new[] { inner, outer });
            Assert.AreEqual(2, ProbeQuality.ClosePairs(probes, .6f, openings, out int atOpenings), "an opening's probe and another kind are a pair as any");
            Assert.AreEqual(1, atOpenings);
            Assert.AreEqual(3, ProbeQuality.ClosePairs(probes, .6f));

            var settings = new ProbeLayoutSettings();
            var prepared = ProbeQuality.Prepare(probes, settings, UnityEditor.Lightmapping.Tetrahedralize, null, null, openings);
            var report = ProbeQuality.Evaluate(prepared, new ProbeReceiver[0], null, null, settings);
            Assert.AreEqual(2, report.ClosePairs);
            Assert.AreEqual(1, report.OpeningPairs);
            StringAssert.Contains("(1 more on the two sides of one opening", ProbeResultSummary.Quality(report));
            StringAssert.DoesNotContain("one opening", ProbeResultSummary.Quality(new ProbeQualityReport { ClosePairs = 2 }));
            StringAssert.Contains("(1 and 0 more on the two sides of one opening", ProbeResultSummary.QualityChange(report, new ProbeQualityReport()));
            StringAssert.DoesNotContain("one opening", ProbeResultSummary.QualityChange(new ProbeQualityReport(), new ProbeQualityReport()));
        }

        [Test]
        public void ClosePairsAreCountedOnce()
        {
            var probes = new List<Vector3> { Vector3.zero, new Vector3(.5f, 0f, 0f), new Vector3(.55f, 0f, .1f), new Vector3(3f, 0f, 0f) };
            Assert.AreEqual(3, ProbeQuality.ClosePairs(probes, .6f));
        }
    
        // The levels of one LODGroup are one object. On Level_Plan a radiator cover's LOD1, lit by the probes, took its light
        // "from behind a wall" past its own baked LOD0, and a crate's three levels were three objects outside the probes.
        [Test]
        public void TheLevelsOfOneLodGroupAreOneObjectWithTheGeometryOfEveryLevel()
        {
            var sources = new List<ProbeGeometrySource>
            {
                new ProbeGeometrySource { path = "Radiator/Cover_LOD0", rendererId = 10, group = "Radiator", groupSize = 1.2f },
                new ProbeGeometrySource { path = "Room/Wall", rendererId = 3, group = "Room", groupSize = 8f, architecture = true },
            };
            var siblings = new Dictionary<int, int[]>
            {
                { 10, new[] { 10, 11, 12 } }, { 11, new[] { 10, 11, 12 } }, { 12, new[] { 10, 11, 12 } },
                { 20, new[] { 20, 21, 22 } }, { 21, new[] { 20, 21, 22 } }, { 22, new[] { 20, 21, 22 } },
            };
            // The radiator's lower levels read the probes (its LOD0 is baked); none of the crate's levels is in the geometry.
            var points = new List<(Vector3, int, string)>
            {
                (new Vector3(0f, 1f, 0f), 11, "Cover_LOD1"), (new Vector3(0f, 1.01f, 0f), 12, "Cover_LOD2"),
                (new Vector3(3f, .3f, 0f), 20, "Crate_LOD0"), (new Vector3(3f, .3f, .01f), 21, "Crate_LOD1"), (new Vector3(3f, .31f, 0f), 22, "Crate_LOD2"),
            };
            var box = new ProbeBox(new Vector3(-5f, -1f, -5f), new Vector3(5f, 4f, 5f));

            var receivers = ProbeQuality.ObjectReceivers(points, box, sources, siblings);
            Assert.AreEqual(2, receivers.Count, "a model, not its levels");
            CollectionAssert.AreEquivalent(new[] { 0 }, receivers[0].own, "its LOD0 is its own surface, not a wall");
            CollectionAssert.AreEquivalent(new[] { 10 }, receivers[0].ownRenderers);
            CollectionAssert.IsEmpty(receivers[1].own);

            // Without the groups, as before: each level by itself, its own LOD0 a wall.
            var apart = ProbeQuality.ObjectReceivers(points, box, sources);
            Assert.AreEqual(5, apart.Count);
            CollectionAssert.IsEmpty(apart[0].own);
        }

        [Test]
        public void TheLevelsOfOneLodGroupAreOneObjectWhenOnlySomeOfThemStandInAGroup()
        {
            var sources = new List<ProbeGeometrySource>
            {
                new ProbeGeometrySource { path = "Cover_LOD1", rendererId = 11 },
                new ProbeGeometrySource { path = "Radiator/Cover_LOD0", rendererId = 10, group = "Radiator", groupSize = 1.2f },
            };
            var siblings = new Dictionary<int, int[]> { { 10, new[] { 10, 11 } }, { 11, new[] { 10, 11 } } };
            var points = new List<(Vector3, int, string)> { (new Vector3(0f, 1f, 0f), 10, "Cover_LOD0"), (new Vector3(0f, 1.01f, 0f), 11, "Cover_LOD1") };

            var receivers = ProbeQuality.ObjectReceivers(points, new ProbeBox(Vector3.one * -5f, Vector3.one * 5f), sources, siblings);
            Assert.AreEqual(1, receivers.Count, "one model whichever level names the group");
            CollectionAssert.AreEquivalent(new[] { 0, 1 }, receivers[0].own);
        }

        [Test]
        public void AnObjectsOwnGeometryIsFoundAgainInAnotherSnapshot()
        {
            // The check of the assembled set reads the scene again: the same renderers stand at other indices there.
            var first = new List<ProbeGeometrySource>
            {
                new ProbeGeometrySource { path = "Wall", rendererId = 7, kind = ProbeGeometryClass.Architecture },
                new ProbeGeometrySource { path = "Kiosk/Glass", rendererId = 3, kind = ProbeGeometryClass.Glass },
            };
            var receivers = ProbeQuality.ObjectReceivers(new[] { (new Vector3(0f, 1f, 0f), 3, "Kiosk") }, new ProbeBox(Vector3.one * -5f, Vector3.one * 5f), first);
            Assert.AreEqual(1, receivers.Count);
            var point = new ProbeUsePoint { position = receivers[0].position, zone = "Room", name = "Kiosk", own = receivers[0].own, ownRenderers = receivers[0].ownRenderers };
            var second = new List<ProbeGeometrySource>
            {
                new ProbeGeometrySource { path = "Floor", rendererId = 9, kind = ProbeGeometryClass.Architecture },
                new ProbeGeometrySource { path = "Kiosk/Glass", rendererId = 3, kind = ProbeGeometryClass.Glass },
                new ProbeGeometrySource { path = "Wall", rendererId = 7, kind = ProbeGeometryClass.Architecture },
            };
            var again = ProbeLayout.ForMeasure(new[] { point }, second);
            Assert.AreEqual("Kiosk", again[0].name);
            CollectionAssert.AreEquivalent(new[] { 1 }, again[0].own, "The glass at its index in the second snapshot, the wall not.");
        }

        // A calculation takes the measure in two halves (Unity's tetrahedra and the colliders on the main thread, the receivers
        // on a worker): they count as the one call does.
        [Test]
        public void TheMeasureInTwoHalvesCountsAsTheOneCall()
        {
            var rendered = new ProbeTestGeometry(Matrix4x4.identity);
            int wall = rendered.Source("", true, "Wall", 6f, .2f);
            rendered.Box(new Vector3(-.1f, -1f, -5f), new Vector3(.1f, 4f, 5f), wall);
            var geometry = rendered.Build();
            var barrier = Barrier(rendered.Sources);
            var settings = new ProbeLayoutSettings();
            var probes = new List<Vector3>
            {
                new Vector3(-1f, 0f, -2f), new Vector3(-1f, 0f, 2f), new Vector3(-1f, 3f, 0f), new Vector3(-4f, 1f, 0f), new Vector3(3f, 1f, 0f),
            };
            var receivers = new[]
            {
                new ProbeReceiver { position = new Vector3(.5f, 1f, 0f), zone = "right" },
                new ProbeReceiver { position = new Vector3(20f, 1f, 0f), zone = "far" },
            };
            System.Func<Vector3, bool> solid = position => position.x > 2f;

            var whole = ProbeQuality.Measure(probes, receivers, geometry, barrier, settings, UnityEditor.Lightmapping.Tetrahedralize, solid);
            var prepared = ProbeQuality.Prepare(probes, settings, UnityEditor.Lightmapping.Tetrahedralize, solid);
            Assert.IsNotNull(prepared.Hull);
            Assert.AreEqual(1, prepared.ProbesInColliders, "the one past the wall");
            var halves = ProbeQuality.Evaluate(prepared, receivers, geometry, barrier, settings);

            Assert.AreEqual(5, halves.Probes);
            Assert.AreEqual(1, halves.ProbesInColliders);
            Assert.AreEqual(whole.Players, halves.Players);
            Assert.AreEqual(1, halves.PlayersOutside, "the far one");
            Assert.AreEqual(1, halves.PlayersLeaking, "the one past the wall");
            Assert.AreEqual(whole.PlayersOutside, halves.PlayersOutside);
            Assert.AreEqual(whole.PlayersLeaking, halves.PlayersLeaking);
            Assert.AreEqual(whole.ProbesInColliders, halves.ProbesInColliders);
            Assert.AreEqual(whole.ClosePairs, halves.ClosePairs);
            Assert.AreEqual(whole.Problems.Count, halves.Problems.Count);

            // A moving object's centre stands in its model on purpose: counted apart, never as a probe in a collider.
            var onPurpose = ProbeQuality.Prepare(probes, settings, UnityEditor.Lightmapping.Tetrahedralize, solid, new[] { probes[4], new Vector3(99f, 0f, 0f) });
            Assert.AreEqual(0, onPurpose.ProbesInColliders);
            Assert.AreEqual(1, onPurpose.ProbesInMovingObjects, "only those among the probes");
            var apart = ProbeQuality.Evaluate(onPurpose, receivers, geometry, barrier, settings);
            Assert.AreEqual(1, apart.ProbesInMovingObjects);
            StringAssert.Contains("0 probes in colliders (1 more at the centres of moving objects", ProbeResultSummary.Quality(apart));
            StringAssert.DoesNotContain("moving objects", ProbeResultSummary.Quality(halves));

            // Fewer than four probes are no tetrahedron: every receiver is outside them.
            var few = ProbeQuality.Prepare(probes.Take(3).ToList(), settings, UnityEditor.Lightmapping.Tetrahedralize, null);
            Assert.IsNull(few.Hull);
            Assert.AreEqual(0, few.ProbesInColliders);
            Assert.AreEqual(2, ProbeQuality.Evaluate(few, receivers, geometry, barrier, settings).PlayersOutside);
        }

        // The measure's main-thread half in a job's steps (Preparing): the tetrahedra in a step of their own, the colliders asked
        // for when their step comes and a few hundred probes a step, the lookup made after them (a worker's part). What it
        // prepares is what Prepare does in one call.
        [Test]
        public void TheMeasureIsPreparedInStepsAsInOneCall()
        {
            var settings = new ProbeLayoutSettings();
            var probes = new List<Vector3>();
            for (int i = 0; i < 700; i++)
                probes.Add(new Vector3(i % 10, i / 100, i / 10 % 10 + (i % 7) * .01f));
            // One put inside a moving object on purpose stands where the colliders' test says solid: it is not counted as one in a collider.
            var inside = new[] { probes[8], new Vector3(99f, 0f, 0f) };
            var openings = new[] { probes[5], probes[6] };
            System.Func<Vector3, bool> solid = position => position.x > 7.5f;
            // Tetrahedra of a known count, with no editor behind them: four probes in a row each.
            ProbeLayout.Tetrahedralizer rows = (Vector3[] positions, out int[] indices, out Vector3[] outPositions) =>
            {
                outPositions = positions;
                indices = Enumerable.Range(0, positions.Length / 4 * 4).ToArray();
            };

            var whole = ProbeQuality.Prepare(probes, settings, rows, solid, inside, openings);
            int asked = 0, steps = 0, stepsBeforeColliders = -1, tested = 0, testedBefore = 0, mostInAStep = 0;
            var preparing = new ProbeQuality.Preparing(probes, settings, rows, () =>
            {
                asked++;
                return position =>
                {
                    tested++;
                    return solid(position);
                };
            }, inside, openings);
            using (var reading = preparing.Steps())
            {
                while (reading.MoveNext())
                {
                    steps++;
                    if (asked > 0 && stepsBeforeColliders < 0)
                        stepsBeforeColliders = steps - 1;
                    mostInAStep = Mathf.Max(mostInAStep, tested - testedBefore);
                    testedBefore = tested;
                }
                mostInAStep = Mathf.Max(mostInAStep, tested - testedBefore);
            }
            var prepared = preparing.Finish();

            Assert.AreEqual(1, asked, "the colliders' test is made once");
            Assert.GreaterOrEqual(stepsBeforeColliders, 2, "the tetrahedra are a step of their own, before the physics is asked for");
            Assert.GreaterOrEqual(steps, stepsBeforeColliders + 1 + 700 / 256, "the probes in colliders a few hundred a step");
            Assert.LessOrEqual(mostInAStep, 256, "no step asks the colliders of more than a few hundred probes");
            Assert.AreEqual(699, tested, "every probe but the one inside on purpose is asked of the colliders");
            Assert.AreEqual(whole.ProbesInColliders, prepared.ProbesInColliders);
            Assert.AreEqual(139, prepared.ProbesInColliders, "x of 8 and 9 in every row of ten, but the one inside on purpose");
            Assert.AreEqual(whole.ProbesInMovingObjects, prepared.ProbesInMovingObjects);
            Assert.AreEqual(1, prepared.ProbesInMovingObjects);
            Assert.AreEqual(175, prepared.Hull.Tetrahedra.Count);
            Assert.AreEqual(whole.Hull.Tetrahedra.Count, prepared.Hull.Tetrahedra.Count);
            for (int t = 0; t < whole.Hull.Tetrahedra.Count; t++)
                CollectionAssert.AreEqual(whole.Hull.Tetrahedra[t], prepared.Hull.Tetrahedra[t]);
            CollectionAssert.AreEquivalent(whole.AtOpenings, prepared.AtOpenings);
            Assert.AreSame(probes, prepared.Probes);

            // Fewer than four probes are no tetrahedron, and no colliders' test given asks nothing.
            var few = new ProbeQuality.Preparing(probes.Take(3).ToList(), settings, rows, null);
            using (var reading = few.Steps())
            {
                while (reading.MoveNext())
                {
                    // Run to its end.
                }
            }
            Assert.IsNull(few.Finish().Hull);
            Assert.AreEqual(0, few.Finish().ProbesInColliders);
        }

        [Test]
        public void ACancelledMeasureStops()
        {
            var settings = new ProbeLayoutSettings();
            var prepared = ProbeQuality.Prepare(new List<Vector3>(), settings, UnityEditor.Lightmapping.Tetrahedralize, null);
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                Assert.Throws<System.OperationCanceledException>(() =>
                    ProbeQuality.Evaluate(prepared, new[] { new ProbeReceiver { position = Vector3.zero } }, null, null, settings, cancel.Token));
                Assert.Throws<System.OperationCanceledException>(() => ProbeQuality.Evaluate(prepared, new ProbeReceiver[0], null, null, settings, cancel.Token),
                    "with no receiver left to read, before the pairs of probes");
            }
        }

        // What separates light for the measure: the separating surfaces, and the fixed furniture leaves the rooms took as walls.
        [Test]
        public void TheMeasuresWallsAreTheSeparatingSurfacesAndTheRoomsFixedLeaves()
        {
            var sources = new List<ProbeGeometrySource>
            {
                new ProbeGeometrySource { path = "Wall", group = "Wall", architecture = true, kind = ProbeGeometryClass.Architecture },
                new ProbeGeometrySource { path = "Fixed leaf", group = "Fixed", kind = ProbeGeometryClass.Furniture },
                new ProbeGeometrySource { path = "Leaf that opens", group = "Swinging", kind = ProbeGeometryClass.Furniture, opens = true },
                new ProbeGeometrySource { path = "Crate", group = "Crate", kind = ProbeGeometryClass.Furniture },
            };
            var settings = new ProbeLayoutSettings();

            var withLeaves = ProbeQuality.Barrier(sources, settings, new[] { "Fixed", "Swinging" });
            Assert.IsTrue(withLeaves.Accepts(0), "architecture");
            Assert.IsTrue(withLeaves.Accepts(1), "a fixed leaf a room took as its wall");
            Assert.IsFalse(withLeaves.Accepts(2), "a leaf that opens stays out");
            Assert.IsFalse(withLeaves.Accepts(3), "furniture that is no leaf");
            Assert.IsFalse(withLeaves.Accepts(-1));
            Assert.IsFalse(withLeaves.Accepts(4));

            var bare = ProbeQuality.Barrier(sources, settings);
            Assert.IsTrue(bare.Accepts(0));
            Assert.IsFalse(bare.Accepts(1), "no room's leaf: furniture");
        }
    }
}
