using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeOutdoorTests
    {
        private static readonly ProbeBox Region = new ProbeBox(new Vector3(0f, -1f, 0f), new Vector3(40f, 10f, 40f));

        private static ProbeTestGeometry Ground(out int source)
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            source = scene.Source("", true, "Ground", 48f, .1f);
            // Wider than the region, so no column stands on the ground's own edge.
            scene.Quad(new Vector3(-4f, 0f, -4f), new Vector3(-4f, 0f, 44f), new Vector3(44f, 0f, 44f), new Vector3(44f, 0f, -4f), source);
            return scene;
        }

        // A NavMesh triangle pair over x 0..toX of the ground.
        private static List<ProbeTriangle> NavMesh(float toX, float y = 0f)
        {
            Vector3 a = new Vector3(0f, y, 0f), b = new Vector3(0f, y, 40f), c = new Vector3(toX, y, 40f), d = new Vector3(toX, y, 0f);
            return new List<ProbeTriangle> { new ProbeTriangle(a, b, c, Vector3.up, 0, false), new ProbeTriangle(a, c, d, Vector3.up, 0, false) };
        }

        private static ProbeOutdoorSurface Build(ProbeTestGeometry scene, List<ProbeTriangle> navMesh = null, ProbeBox[] interiors = null, ProbeOutdoorSettings settings = null) =>
            ProbeOutdoorSurface.Build(scene.Build(), Region, navMesh, interiors, settings ?? new ProbeOutdoorSettings(), CancellationToken.None);

        private static bool Reachable(ProbeOutdoorSurface surface, Vector3 point)
        {
            int span = surface.SpanAt(point, .2f);
            return span >= 0 && surface.Spans[span].reachable;
        }

        [Test]
        public void OpenGroundIsOneFloorPerColumnUnderTheSky()
        {
            var surface = Build(Ground(out _));
            Assert.AreEqual(81 * 81, surface.ColumnCount);
            Assert.AreEqual(surface.ColumnCount, surface.Spans.Length);
            Assert.IsTrue(surface.Spans.All(span => Mathf.Abs(span.floor) < 1e-3f && float.IsPositiveInfinity(span.ceiling) && span.reachable));
            Assert.IsFalse(surface.Seeded);
            Assert.AreEqual(1, surface.Notes.Count);
        }

        [Test]
        public void ColumnsStandOnWorldMultiplesOfTheirSize()
        {
            var scene = Ground(out _);
            var region = new ProbeBox(new Vector3(3.3f, -1f, 7.1f), new Vector3(12.2f, 10f, 9.9f));
            var surface = ProbeOutdoorSurface.Build(scene.Build(), region, null, null, new ProbeOutdoorSettings(), CancellationToken.None);
            var first = surface.ColumnCenter(0);
            Assert.AreEqual(3.5f, first.x, 1e-4f);
            Assert.AreEqual(7.5f, first.z, 1e-4f);
            Assert.AreEqual(18, surface.SizeX);
            Assert.AreEqual(5, surface.SizeZ);
        }

        [Test]
        public void LowSlabLeavesNoRoomToStandUnderIt()
        {
            var scene = Ground(out int ground);
            scene.Box(new Vector3(10f, 1f, 10f), new Vector3(20f, 1.2f, 20f), ground);
            var surface = Build(scene);
            Assert.Less(surface.SpanAt(new Vector3(15f, 0f, 15f), .2f), 0);
            Assert.GreaterOrEqual(surface.SpanAt(new Vector3(15f, 1.2f, 15f), .2f), 0);
            Assert.GreaterOrEqual(surface.SpanAt(new Vector3(5f, 0f, 5f), .2f), 0);
        }

        [Test]
        public void BridgeGivesTwoFloorsAndTheNavMeshDecidesWhichIsReached()
        {
            var scene = Ground(out int ground);
            scene.Box(new Vector3(10f, 4f, 10f), new Vector3(30f, 4.3f, 30f), ground);

            var open = Build(scene);
            int under = open.SpanAt(new Vector3(20f, 0f, 20f), .2f);
            Assert.GreaterOrEqual(under, 0);
            Assert.AreEqual(4f, open.Spans[under].ceiling, 1e-3f);
            Assert.IsTrue(Reachable(open, new Vector3(20f, 4.3f, 20f)), "a deck of a size with the ground is ground too");

            var seeded = Build(scene, NavMesh(40f));
            Assert.IsTrue(seeded.Seeded);
            Assert.IsTrue(Reachable(seeded, new Vector3(20f, 0f, 20f)));
            Assert.IsFalse(Reachable(seeded, new Vector3(20f, 4.3f, 20f)));
        }

        [Test]
        public void WithoutANavMeshARoofNoStepsLeadToIsNotGround()
        {
            var scene = Ground(out int ground);
            // A kiosk with a flat roof, and a porch of two steps up to a low deck.
            scene.Box(new Vector3(10f, 0f, 10f), new Vector3(14f, 3f, 14f), ground);
            scene.Box(new Vector3(20f, 0f, 20f), new Vector3(26f, .3f, 26f), ground);
            scene.Box(new Vector3(22f, 0f, 22f), new Vector3(26f, .6f, 26f), ground);

            var surface = Build(scene);
            Assert.IsFalse(surface.Seeded);
            Assert.IsTrue(Reachable(surface, new Vector3(5f, 0f, 5f)));
            Assert.IsFalse(Reachable(surface, new Vector3(12f, 3f, 12f)), "the roof");
            Assert.IsTrue(Reachable(surface, new Vector3(24f, .6f, 24f)), "the deck up the steps");
            Assert.AreEqual(1, surface.Notes.Count);
            StringAssert.Contains("1 pieces", surface.Notes[0]);

            var every = Build(scene, settings: new ProbeOutdoorSettings { GroundShare = 0f });
            Assert.IsTrue(Reachable(every, new Vector3(12f, 3f, 12f)));

            // A NavMesh triangle just past the rim, at the height of a roof standing on the rim: not the region's NavMesh, and
            // the floor it touches is still judged with its roof.
            scene.Box(new Vector3(37.2f, 0f, 10.2f), new Vector3(41f, 3f, 13.8f), ground);
            Vector3 a = new Vector3(40.1f, 3f, 11.9f), b = new Vector3(40.1f, 3f, 12.1f), c = new Vector3(40.2f, 3f, 12f);
            var rim = Build(scene, new List<ProbeTriangle> { new ProbeTriangle(a, b, c, Vector3.up, 0, false) });
            Assert.IsFalse(rim.Seeded);
            Assert.IsFalse(Reachable(rim, new Vector3(40f, 3f, 12f)));
            Assert.IsTrue(Reachable(rim, new Vector3(5f, 0f, 5f)));
        }

        [Test]
        public void ReachSpreadsFromTheNavMeshOverStepsAndSlopesButNotOverAWall()
        {
            var scene = Ground(out int ground);
            // A kerb the player steps on, a block too high to step on, and a ramp up to that block.
            scene.Box(new Vector3(20f, 0f, 0f), new Vector3(30f, .3f, 40f), ground);
            scene.Box(new Vector3(30f, 0f, 0f), new Vector3(40f, 1.5f, 20f), ground);
            var surface = Build(scene, NavMesh(10f));
            Assert.IsTrue(Reachable(surface, new Vector3(15f, 0f, 5f)), "past the NavMesh's edge on the same ground");
            Assert.IsTrue(Reachable(surface, new Vector3(25f, .3f, 5f)), "on the kerb");
            Assert.IsFalse(Reachable(surface, new Vector3(35f, 1.5f, 5f)), "on the block");

            // The ramp rises 1.2 m over 2.4 m along z, from the kerb at z 22.4 to the block's edge at z 20.
            scene.Quad(new Vector3(30f, .3f, 22.4f), new Vector3(40f, .3f, 22.4f), new Vector3(40f, 1.5f, 20f), new Vector3(30f, 1.5f, 20f), ground);
            scene.Box(new Vector3(30f, 0f, 22.4f), new Vector3(40f, .3f, 40f), ground);
            var ramped = Build(scene, NavMesh(10f));
            Assert.IsTrue(Reachable(ramped, new Vector3(35f, 1.5f, 5f)), "on the block, up the ramp");
        }

        [Test]
        public void ReachStopsAtAWallThinnerThanAColumn()
        {
            var scene = Ground(out int ground);
            // Between the columns at x 20 and 20.5: no column's ray touches it.
            scene.Box(new Vector3(20.15f, 0f, -4f), new Vector3(20.35f, 3f, 44f), ground);
            var surface = Build(scene, NavMesh(10f));
            Assert.IsTrue(Reachable(surface, new Vector3(20f, 0f, 5f)));
            Assert.IsFalse(Reachable(surface, new Vector3(20.5f, 0f, 5f)));
            Assert.IsFalse(Reachable(surface, new Vector3(30f, 0f, 30f)));

            // A gate in it lets the player through.
            var gated = Ground(out ground);
            gated.Box(new Vector3(20.15f, 0f, -4f), new Vector3(20.35f, 3f, 18f), ground);
            gated.Box(new Vector3(20.15f, 0f, 22f), new Vector3(20.35f, 3f, 44f), ground);
            Assert.IsTrue(Reachable(Build(gated, NavMesh(10f)), new Vector3(30f, 0f, 30f)));

            // A bar across the gate at the height of the chest closes it; one overhead does not.
            gated.Box(new Vector3(20.15f, .9f, 18f), new Vector3(20.35f, 1.1f, 22f), ground);
            Assert.IsFalse(Reachable(Build(gated, NavMesh(10f)), new Vector3(30f, 0f, 30f)));
            var arched = Ground(out ground);
            arched.Box(new Vector3(20.15f, 0f, -4f), new Vector3(20.35f, 3f, 18f), ground);
            arched.Box(new Vector3(20.15f, 0f, 22f), new Vector3(20.35f, 3f, 44f), ground);
            arched.Box(new Vector3(20.15f, 2.1f, 18f), new Vector3(20.35f, 3f, 22f), ground);
            Assert.IsTrue(Reachable(Build(arched, NavMesh(10f)), new Vector3(30f, 0f, 30f)));
        }

        [Test]
        public void LatticeHasTwoProbesAtEveryNodeOfOpenGround()
        {
            var settings = new ProbeOutdoorSettings();
            var surface = Build(Ground(out _), settings: settings);
            var probes = ProbeOutdoorLattice.Generate(surface, null, settings, CancellationToken.None);
            Assert.AreEqual(6 * 6 * 2, probes.Count);
            Assert.AreEqual(36, probes.Count(probe => probe.purpose == ProbeCandidatePurpose.OutdoorLow));
            Assert.IsTrue(probes.All(probe => probe.status == ProbeCandidateStatus.Accepted));
            foreach (var probe in probes)
            {
                Assert.AreEqual(0f, Mathf.Repeat(probe.position.x + .01f, settings.GridStep), .02f);
                Assert.AreEqual(0f, Mathf.Repeat(probe.position.z + .01f, settings.GridStep), .02f);
                Assert.AreEqual(probe.purpose == ProbeCandidatePurpose.OutdoorLow ? settings.LowHeight : settings.HighHeight, probe.position.y, 1e-3f);
            }
        }

        [Test]
        public void LatticeFollowsLevelsCeilingsAndInteriors()
        {
            var settings = new ProbeOutdoorSettings { GroundShare = 0f };
            var scene = Ground(out int ground);
            // A canopy 2.2 m over the node at (8, 8), a bridge over the node at (24, 24), a room around the node at (32, 8).
            scene.Box(new Vector3(6f, 2.2f, 6f), new Vector3(10f, 2.4f, 10f), ground);
            scene.Box(new Vector3(20f, 4f, 20f), new Vector3(28f, 4.3f, 28f), ground);
            var room = new ProbeBox(new Vector3(29f, -.5f, 5f), new Vector3(35f, 3f, 11f));
            var surface = Build(scene, interiors: new[] { room }, settings: settings);
            var probes = ProbeOutdoorLattice.Generate(surface, scene.Build(), settings, CancellationToken.None)
                .Where(probe => probe.status == ProbeCandidateStatus.Accepted).ToList();

            List<ProbeCandidate> At(float x, float z) => probes.Where(probe => Mathf.Abs(probe.position.x - x) < .1f && Mathf.Abs(probe.position.z - z) < .1f)
                .OrderBy(probe => probe.position.y).ToList();

            // Under the canopy and on it: the upper probe under the canopy is lowered to stay clear of it.
            var canopy = At(8f, 8f);
            Assert.AreEqual(4, canopy.Count);
            Assert.AreEqual(2.2f - settings.MinClearance, canopy[1].position.y, 1e-3f);
            Assert.AreEqual(2.4f + settings.LowHeight, canopy[2].position.y, 1e-3f);

            var bridge = At(24f, 24f);
            Assert.AreEqual(4, bridge.Count);
            Assert.AreEqual(settings.HighHeight, bridge[1].position.y, 1e-3f);
            Assert.AreEqual(4.3f + settings.LowHeight, bridge[2].position.y, 1e-3f);

            // The room's own node moves to the nearest place outside the room; nothing stands inside.
            Assert.IsFalse(probes.Any(probe => room.ContainsXZ(probe.position) && probe.position.y < room.max.y));
            int inside = surface.SpanAt(new Vector3(32f, 0f, 8f), .2f);
            Assert.IsTrue(surface.Spans[inside].interior && surface.Spans[inside].reachable);
            Assert.AreEqual(2, At(0f, 0f).Count);
        }

        [Test]
        public void ProbeInsideAModelIsMovedToTheNextFreePlace()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out _);
            var surface = Build(scene, settings: settings);
            // A crate the colliders do not know of stands on the node at (16, 16).
            int crate = scene.Source("", false, "Crate", 1f, 1f);
            scene.Box(new Vector3(15.6f, 0f, 15.6f), new Vector3(16.4f, 1f, 16.4f), crate);
            var probes = ProbeOutdoorLattice.Generate(surface, scene.Build(), settings, CancellationToken.None);
            Assert.IsTrue(probes.All(probe => probe.status == ProbeCandidateStatus.Accepted));
            var moved = probes.Where(probe => Mathf.Abs(probe.position.x - 16f) < 1.1f && Mathf.Abs(probe.position.z - 16f) < 1.1f).ToList();
            Assert.AreEqual(2, moved.Count);
            Assert.IsTrue(moved.All(probe => Mathf.Max(Mathf.Abs(probe.position.x - 16f), Mathf.Abs(probe.position.z - 16f)) > .4f + settings.MinClearance - 1e-3f));
        }

        [Test]
        public void RampBetweenTwoLevelsInOneCellDoesNotJoinThem()
        {
            var settings = new ProbeOutdoorSettings { MaxSlope = 60f };
            var scene = Ground(out int ground);
            // A deck over the western half of the cell of the node at (24, 24) and a ramp from the ground up to it in the eastern.
            scene.Box(new Vector3(20f, 4f, 20f), new Vector3(24f, 4.3f, 28f), ground);
            scene.Quad(new Vector3(28f, 0f, 20f), new Vector3(24f, 4.3f, 20f), new Vector3(24f, 4.3f, 28f), new Vector3(28f, 0f, 28f), ground);
            var surface = Build(scene, settings: settings);
            var inCell = ProbeOutdoorLattice.Generate(surface, null, settings, CancellationToken.None)
                .Where(probe => Mathf.Abs(probe.position.x - 24f) < 4f && Mathf.Abs(probe.position.z - 24f) < 4f).ToList();
            Assert.IsTrue(inCell.Any(probe => Mathf.Abs(probe.position.y - settings.LowHeight) < .05f), "over the ground");
            Assert.IsTrue(inCell.Any(probe => Mathf.Abs(probe.position.y - (4.3f + settings.LowHeight)) < .05f), "over the deck");
        }

        [Test]
        public void HighProbeUnderAHangingModelMovesThePairToAFreePlace()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out _);
            var surface = Build(scene, settings: settings);
            // A sign the colliders do not know of hangs over the node at (16, 16), where the upper probe would stand.
            int sign = scene.Source("", false, "Sign", 1f, 1f);
            scene.Box(new Vector3(15.6f, 2.1f, 15.6f), new Vector3(16.4f, 2.9f, 16.4f), sign);
            var probes = ProbeOutdoorLattice.Generate(surface, scene.Build(), settings, CancellationToken.None);
            Assert.IsTrue(probes.All(probe => probe.status == ProbeCandidateStatus.Accepted));
            Assert.AreEqual(6 * 6 * 2, probes.Count);
            Assert.IsFalse(probes.Any(probe => Mathf.Abs(probe.position.x - 16f) < .4f && Mathf.Abs(probe.position.z - 16f) < .4f));
        }

        [Test]
        public void NavMeshNarrowerThanAColumnStillSeedsAndOneOffTheFloorsSeedsNothing()
        {
            var scene = Ground(out int ground);
            scene.Box(new Vector3(10f, 4f, 10f), new Vector3(30f, 4.3f, 30f), ground);
            // A strip between two columns' centres, x 5.1..5.2.
            Vector3 a = new Vector3(5.1f, 0f, 3.1f), b = new Vector3(5.1f, 0f, 3.4f), c = new Vector3(5.2f, 0f, 3.4f);
            var strip = Build(scene, new List<ProbeTriangle> { new ProbeTriangle(a, b, c, Vector3.up, 0, false) });
            Assert.IsTrue(strip.Seeded);
            Assert.IsTrue(Reachable(strip, new Vector3(35f, 0f, 35f)));
            Assert.IsFalse(Reachable(strip, new Vector3(20f, 4.3f, 20f)), "the bridge is not reached from the ground");

            var lost = Build(scene, NavMesh(40f, 8f));
            Assert.IsTrue(lost.Seeded);
            Assert.AreEqual(0, lost.ReachableCount);
            Assert.AreEqual(1, lost.Notes.Count);

            // A triangle whose box touches the region while it lies outside is no NavMesh of the region.
            var outside = new ProbeTriangle(new Vector3(0f, 0f, 100f), new Vector3(100f, 0f, 100f), new Vector3(100f, 0f, 0f), Vector3.up, 0, false);
            var elsewhere = Build(scene, new List<ProbeTriangle> { outside });
            Assert.IsFalse(elsewhere.Seeded);
            Assert.IsTrue(Reachable(elsewhere, new Vector3(5f, 0f, 5f)));
            // Nor is one just past the rim, in the reach of the rim's columns.
            var past = new ProbeTriangle(new Vector3(39.9f, 2f, 40.3f), new Vector3(40.3f, 2f, 39.9f), new Vector3(40.3f, 2f, 40.3f), Vector3.up, 0, false);
            Assert.IsFalse(Build(scene, new List<ProbeTriangle> { past }).Seeded);
        }

        [Test]
        public void RefinementPutsProbesOnBothSidesOfTheEdgeOfACanopy()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out int ground);
            // A canopy 4 m up over x, z 10.2..19.8: no column stands on its edge.
            scene.Box(new Vector3(10.2f, 4f, 10.2f), new Vector3(19.8f, 4.2f, 19.8f), ground);
            var surface = Build(scene, settings: settings);
            surface.MarkCover(null, settings, CancellationToken.None);
            var lattice = ProbeOutdoorLattice.Generate(surface, scene.Build(), settings, CancellationToken.None);
            var added = ProbeOutdoorLattice.Refine(surface, scene.Build(), settings, lattice, CancellationToken.None, out var counts);

            Assert.IsNotEmpty(added);
            Assert.AreEqual(added.Count, counts.CoverEdges);
            Assert.AreEqual(0, counts.Entrances);
            Assert.IsTrue(added.All(probe => probe.status == ProbeCandidateStatus.Accepted));
            // Only by the edge, 4.8 m from the canopy's middle: the refinement node inside it and the one outside, a step at most away.
            foreach (var probe in added)
            {
                float fromMiddle = Mathf.Max(Mathf.Abs(probe.position.x - 15f), Mathf.Abs(probe.position.z - 15f));
                Assert.That(fromMiddle, Is.InRange(4.8f - settings.RefineStep - .1f, 4.8f + settings.RefineStep + .1f), probe.position.ToString());
                Assert.Less(probe.position.y, 4f);
                Assert.IsTrue(lattice.All(other => (other.position - probe.position).magnitude >= settings.RefineSpacing));
            }
            Assert.IsTrue(added.Any(probe => probe.reason.Contains("under it")));
            Assert.IsTrue(added.Any(probe => probe.reason.Contains("under the sky")));

            settings.RefineStep = 0f;
            Assert.IsEmpty(ProbeOutdoorLattice.Refine(surface, scene.Build(), settings, lattice, CancellationToken.None, out _));
        }

        [Test]
        public void RefinementPutsProbesAtTheDoorOfARoomAndNotAlongItsWalls()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out int ground);
            // A room over x, z 20.1..26.1 with walls 0.3 m thick, a roof and a door 1.6 m wide in the wall at x 20.1.
            scene.Box(new Vector3(20.1f, 0f, 20.1f), new Vector3(20.4f, 3f, 22.2f), ground);
            scene.Box(new Vector3(20.1f, 0f, 23.8f), new Vector3(20.4f, 3f, 26.1f), ground);
            scene.Box(new Vector3(25.8f, 0f, 20.1f), new Vector3(26.1f, 3f, 26.1f), ground);
            scene.Box(new Vector3(20.1f, 0f, 20.1f), new Vector3(26.1f, 3f, 20.4f), ground);
            scene.Box(new Vector3(20.1f, 0f, 25.8f), new Vector3(26.1f, 3f, 26.1f), ground);
            scene.Box(new Vector3(20.1f, 3f, 20.1f), new Vector3(26.1f, 3.2f, 26.1f), ground);
            var room = new ProbeBox(new Vector3(20.1f, -.5f, 20.1f), new Vector3(26.1f, 3.5f, 26.1f));
            var surface = Build(scene, interiors: new[] { room }, settings: settings);
            surface.MarkCover(scene.Build(), settings, CancellationToken.None);

            int doorstep = surface.SpanAt(new Vector3(20f, 0f, 23f), .2f), byTheWall = surface.SpanAt(new Vector3(20f, 0f, 21f), .2f);
            Assert.IsTrue(surface.Spans[doorstep].entrance);
            Assert.IsFalse(surface.Spans[byTheWall].entrance);

            var lattice = ProbeOutdoorLattice.Generate(surface, scene.Build(), settings, CancellationToken.None);
            var added = ProbeOutdoorLattice.Refine(surface, scene.Build(), settings, lattice, CancellationToken.None, out var counts);
            Assert.GreaterOrEqual(counts.Entrances, 2);
            Assert.AreEqual(added.Count, counts.Entrances);
            Assert.AreEqual(0, counts.CoverEdges);
            foreach (var probe in added)
            {
                StringAssert.StartsWith("By the way into a room", probe.reason);
                Assert.IsFalse(room.ContainsXZ(probe.position));
                Assert.Less(new Vector2(probe.position.x - 20.1f, probe.position.z - 23f).magnitude, 2.5f, probe.position.ToString());
            }
        }

        [Test]
        public void NavMeshCaptureOfASceneWithoutOneIsEmpty()
        {
            Assert.AreEqual(0, ProbeNavMeshCapture.Capture(new Bounds(new Vector3(0f, -5000f, 0f), Vector3.one)).Count);
        }

        [Test]
        public void TooManyColumnsIsRefused()
        {
            var scene = Ground(out _);
            Assert.Throws<System.InvalidOperationException>(() => Build(scene, settings: new ProbeOutdoorSettings { MaxColumns = 100 }));
        }
    }
}
