using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab.Tests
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
            ProbeOutdoorSurface.Build(scene.Build(), Region, navMesh, interiors?.Select(box => (ProbeTurnedBox)box).ToList(), settings ?? new ProbeOutdoorSettings(), CancellationToken.None);

        private static bool Reachable(ProbeOutdoorSurface surface, Vector3 point)
        {
            int span = surface.SpanAt(point, .2f);
            return span >= 0 && surface.Spans[span].reachable;
        }

        // The columns, what is over them and the air are read on every core and joined in their own order: the ground read whole
        // is its rows of columns read one by one, and the air's cells stand by their places, its volumes in the order the cells
        // meet them, the same at every read.
        [Test]
        public void TheGroundReadOnEveryCoreIsItsRowsReadOneByOne()
        {
            var settings = new ProbeOutdoorSettings { GroundShare = 0f, MinCoverArea = 0f, SunDirection = new Vector3(1f, 1f, 0f).normalized };
            var scene = Ground(out _);
            int made = scene.Source("", true, "Made_Test", 20f, .3f);
            scene.Box(new Vector3(4f, 3f, 6f), new Vector3(16f, 3.2f, 23.2f), made);
            scene.Box(new Vector3(20f, 0f, 3f), new Vector3(20.3f, 4f, 31f), made);
            scene.Box(new Vector3(26f, 0f, 18f), new Vector3(30f, 8f, 22f), made);
            var geometry = scene.Build();
            var rooms = new List<ProbeTurnedBox> { new ProbeBox(new Vector3(2f, -1f, 10f), new Vector3(9f, 4f, 30f)) };
            ProbeOutdoorSurface Read(ProbeBox region)
            {
                var read = ProbeOutdoorSurface.Build(geometry, region, null, rooms, settings, CancellationToken.None);
                read.MarkCover(geometry, settings, CancellationToken.None);
                return read;
            }
            string Said(ProbeOutdoorSpan place) => $"{place.floor:R} {place.ceiling:R} {place.normal:F4} {place.reachable} {place.interior} {place.covered}";

            var whole = Read(Region);
            Assert.IsTrue(whole.Spans.Any(place => place.covered) && whole.Spans.Any(place => place.interior), "a deck over the ground, a room's box under it");
            var rows = new List<string>();
            for (int z = 0; z < whole.SizeZ; z++)
            {
                float at = whole.ColumnCenter(z * whole.SizeX).z;
                var row = Read(new ProbeBox(new Vector3(Region.min.x, Region.min.y, at - .1f), new Vector3(Region.max.x, Region.max.y, at + .1f)));
                Assert.AreEqual((whole.SizeX, 1), (row.SizeX, row.SizeZ));
                rows.AddRange(row.Spans.Select(Said));
            }
            CollectionAssert.AreEqual(rows, whole.Spans.Select(Said));

            var again = Read(Region);
            foreach (var read in new[] { whole, again })
                read.Classify(geometry, scene.Sources, settings, CancellationToken.None);
            CollectionAssert.AreEqual(whole.Start, again.Start);
            CollectionAssert.AreEqual(whole.Spans, again.Spans);

            var air = ProbeAirField.Build(whole, geometry, null, settings, null, CancellationToken.None);
            for (int span = 0; span < whole.Spans.Length; span++)
                for (int cell = air.First[span]; cell < air.First[span + 1]; cell++)
                    Assert.AreEqual((span, cell - air.First[span]), (air.Cells[cell].span, (int)air.Cells[cell].layer));
            Assert.Greater(air.Volumes.Count, 2);
            CollectionAssert.AreEqual(Enumerable.Range(0, air.Volumes.Count), air.Cells.Select(cell => cell.volume).Distinct());
            var second = ProbeAirField.Build(again, geometry, null, settings, null, CancellationToken.None);
            CollectionAssert.AreEqual(air.Cells, second.Cells);
            CollectionAssert.AreEqual(air.Centers, second.Centers);
            CollectionAssert.AreEqual(air.Volumes, second.Volumes);
        }

        // One rule of a wall in rooms and outside: a door that opens is no wall whatever its class, one that never opens is.
        [Test]
        public void WhatOpensIsNoWallWhateverItsClass()
        {
            var layout = new ProbeLayoutSettings();
            Assert.IsTrue(ProbeLayout.Separates(new ProbeGeometrySource { kind = ProbeGeometryClass.Architecture }, layout));
            Assert.IsTrue(ProbeLayout.Separates(new ProbeGeometrySource { kind = ProbeGeometryClass.Architecture, moves = true }, layout), "never opens: a wall");
            Assert.IsFalse(ProbeLayout.Separates(new ProbeGeometrySource { kind = ProbeGeometryClass.Architecture, opens = true }, layout));
            Assert.IsFalse(ProbeLayout.Separates(new ProbeGeometrySource { kind = ProbeGeometryClass.Glass, opens = true }, layout), "a breakable pane");
            Assert.IsFalse(ProbeLayout.Separates(new ProbeGeometrySource { kind = ProbeGeometryClass.Furniture }, layout));
        }

        // An object's own geometry is no wall for its light, any other wall is, also one inside the object's box.
        [Test]
        public void AnObjectsLineToAProbeGoesThroughItsOwnGeometryOnly()
        {
            System.Collections.Generic.IEnumerable<ProbeTriangle> Wall(float x, int source)
            {
                var a = new Vector3(x, -5f, -5f);
                var b = new Vector3(x, 5f, -5f);
                var c = new Vector3(x, 5f, 5f);
                var d = new Vector3(x, -5f, 5f);
                yield return new ProbeTriangle(a, b, c, Vector3.right, source, true);
                yield return new ProbeTriangle(a, c, d, Vector3.right, source, true);
            }
            // Its own glass at x 1 and its body at x 2, a room's wall at x 3.
            var triangles = Wall(1f, 0).Concat(Wall(2f, 1)).Concat(Wall(3f, 2)).ToArray();
            var geometry = new ProbeGeometryIndex(triangles, CancellationToken.None);
            var barrier = new ProbeSourceFilter(source => true);
            var own = new HashSet<int> { 0, 1 };
            Assert.IsTrue(ProbeOutdoorOptimizer.RayPastOwn(geometry, Vector3.zero, Vector3.right, 5f, barrier, own, out var hit));
            Assert.AreEqual(2, hit.source);
            Assert.AreEqual(3f, hit.distance, 1e-3f);
            Assert.IsFalse(ProbeOutdoorOptimizer.RayPastOwn(geometry, Vector3.zero, Vector3.right, 2.5f, barrier, own, out _), "only its own before the probe");
            Assert.IsTrue(ProbeOutdoorOptimizer.RayPastOwn(geometry, Vector3.zero, Vector3.right, 5f, barrier, null, out hit));
            Assert.AreEqual(0, hit.source, "no geometry of its own: its glass stops the line");
            // A wall right behind its own surface, closer than any step past it, still stops the line.
            var tight = new ProbeGeometryIndex(Wall(1f, 0).Concat(Wall(1.0005f, 3)).ToArray(), CancellationToken.None);
            Assert.IsTrue(ProbeOutdoorOptimizer.RayPastOwn(tight, Vector3.zero, Vector3.right, 5f, barrier, own, out hit));
            Assert.AreEqual(3, hit.source);
            Assert.IsTrue(ProbeQuality.Wall(tight, barrier, Vector3.zero, Vector3.right * 5f, own, out hit), "the quality's test alike");
            Assert.AreEqual(3, hit.source);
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

        // A yard walled round, its walls 1 m thick on the columns' lines: a column in a wall's face plane, or down the joint of
        // two walls, finds the floor under the walls (a ray in a face's plane does not hit it). No walk goes through there.
        [Test]
        public void AWalledYardIsNotWalkedIntoAlongTheWallsFaces()
        {
            var scene = Ground(out int ground);
            scene.Box(new Vector3(19f, 0f, 19f), new Vector3(20f, 3f, 31f), ground);
            scene.Box(new Vector3(30f, 0f, 19f), new Vector3(31f, 3f, 31f), ground);
            scene.Box(new Vector3(20f, 0f, 19f), new Vector3(30f, 3f, 20f), ground);
            scene.Box(new Vector3(20f, 0f, 30f), new Vector3(30f, 3f, 31f), ground);
            var surface = Build(scene, NavMesh(15f));
            Assert.IsTrue(Reachable(surface, new Vector3(10f, 0f, 25f)), "the ground outside");
            Assert.IsFalse(Reachable(surface, new Vector3(25f, 0f, 25f)), "the yard");
            Assert.Less(surface.SpanAt(new Vector3(20.5f, 1f, 19f), .1f), 0, "no floor under the wall along its face");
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
            // The inside of the closed kiosk (its floor under its roof) is a piece of its own: no column along its walls' faces
            // joins it to the ground round it.
            Assert.IsFalse(Reachable(surface, new Vector3(12f, 0f, 12f)), "the inside of the kiosk");
            Assert.AreEqual(1, surface.Notes.Count);
            StringAssert.Contains("2 pieces", surface.Notes[0]);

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
        public void NoWalkGoesIntoTheNavMeshsUnwalkablePart()
        {
            var scene = Ground(out _);
            // Walkable over x 0..10; the author made x 20..40 unwalkable; x 10..20 is ground the NavMesh leaves out.
            var navMesh = NavMesh(10f);
            Vector3 a = new Vector3(20f, 0f, 0f), b = new Vector3(20f, 0f, 40f), c = new Vector3(40f, 0f, 40f), d = new Vector3(40f, 0f, 0f);
            navMesh.Add(new ProbeTriangle(a, b, c, Vector3.up, ProbeNavMeshCapture.Unwalkable, false));
            navMesh.Add(new ProbeTriangle(a, c, d, Vector3.up, ProbeNavMeshCapture.Unwalkable, false));

            var surface = Build(scene, navMesh);

            Assert.IsTrue(surface.Seeded);
            Assert.IsTrue(Reachable(surface, new Vector3(15f, 0f, 5f)), "past the walkable part on the same ground");
            Assert.IsFalse(Reachable(surface, new Vector3(30f, 0f, 30f)), "in the unwalkable part");
            Assert.IsFalse(Reachable(surface, new Vector3(20.5f, 0f, 20f)), "just inside its edge");
            Assert.IsTrue(surface.Notes.Any(note => note.StartsWith("The NavMesh's unwalkable part keeps")));
            // A walkable NavMesh over it all (one built from the colliders when the graph has no walkable node) opens nothing.
            var over = NavMesh(40f);
            over.AddRange(navMesh.Skip(2));
            Assert.IsFalse(Reachable(Build(scene, over), new Vector3(30f, 0f, 30f)), "under a walkable NavMesh laid over it");
            // A sliver narrower than a column covers no column's centre: its edges close the columns under it.
            var sliver = NavMesh(10f);
            sliver.Add(new ProbeTriangle(new Vector3(20f, 0f, 30.1f), new Vector3(39f, 0f, 30.3f), new Vector3(39f, 0f, 30.1f), Vector3.up, ProbeNavMeshCapture.Unwalkable, false));
            var closed = Build(scene, sliver);
            Assert.IsFalse(Reachable(closed, new Vector3(25f, 0f, 30.15f)), "under the sliver, far from its middle");
            Assert.IsFalse(Reachable(closed, new Vector3(38f, 0f, 30.2f)), "under the sliver, by its end");
            Assert.IsTrue(Reachable(closed, new Vector3(25f, 0f, 32f)), "beside the sliver");
            // Without a walkable part the ground is walked out of the colliders, still not into the unwalkable part.
            var unwalkableOnly = Build(scene, navMesh.Skip(2).ToList());
            Assert.IsTrue(Reachable(unwalkableOnly, new Vector3(5f, 0f, 5f)));
            Assert.IsFalse(Reachable(unwalkableOnly, new Vector3(30f, 0f, 30f)));
        }

        [Test]
        public void ReachSpreadsFromTheNavMeshOverStepsAndSlopesButNotOverAWall()
        {
            var scene = Ground(out int ground);
            // A kerb the player steps on, a block too high to step on, and a ramp up to that block.
            scene.Box(new Vector3(20f, 0f, 0f), new Vector3(30f, .3f, 40f), ground);
            scene.Box(new Vector3(30f, 0f, 0f), new Vector3(40f, 1.5f, 20f), ground);
            var steps = new ProbeOutdoorSettings { ClimbHeight = 0f };
            var surface = Build(scene, NavMesh(10f), settings: steps);
            Assert.IsTrue(Reachable(surface, new Vector3(15f, 0f, 5f)), "past the NavMesh's edge on the same ground");
            Assert.IsTrue(Reachable(surface, new Vector3(25f, .3f, 5f)), "on the kerb");
            Assert.IsFalse(Reachable(surface, new Vector3(35f, 1.5f, 5f)), "on the block");

            // The ramp rises 1.2 m over 2.4 m along z, from the kerb at z 22.4 to the block's edge at z 20.
            scene.Quad(new Vector3(30f, .3f, 22.4f), new Vector3(40f, .3f, 22.4f), new Vector3(40f, 1.5f, 20f), new Vector3(30f, 1.5f, 20f), ground);
            scene.Box(new Vector3(30f, 0f, 22.4f), new Vector3(40f, .3f, 40f), ground);
            var ramped = Build(scene, NavMesh(10f), settings: steps);
            Assert.IsTrue(Reachable(ramped, new Vector3(35f, 1.5f, 5f)), "on the block, up the ramp");
        }

        // Without a NavMesh a ledge visited before the ground round it is still climbed onto from that ground: the pieces are
        // found by walking, the climbs made from the ground after, whatever order the columns are gone through in.
        [Test]
        public void WithoutANavMeshALedgeFirstInTheGridIsClimbedOntoFromTheGround()
        {
            var scene = Ground(out int ground);
            // A crate 1.5 m high in the region's first columns, a block 3 m high further on.
            scene.Box(new Vector3(0f, 0f, 0f), new Vector3(2f, 1.5f, 2f), ground);
            scene.Box(new Vector3(20f, 0f, 20f), new Vector3(24f, 3f, 24f), ground);
            var surface = Build(scene);
            Assert.IsTrue(Reachable(surface, new Vector3(20f, 0f, 10f)), "the ground");
            Assert.IsTrue(Reachable(surface, new Vector3(1f, 1.5f, 1f)), "the crate's top, climbed onto");
            Assert.IsFalse(Reachable(surface, new Vector3(22f, 3f, 22f)), "the block higher than a climb");
            Assert.IsFalse(Reachable(Build(scene, settings: new ProbeOutdoorSettings { ClimbHeight = 0f }), new Vector3(1f, 1.5f, 1f)),
                "steps alone leave the crate a piece of its own");
        }

        // The player climbs onto a ledge up to ClimbHeight (a truck's bed, and the floor of a container standing on it, open
        // at its end), not onto one higher, nor under a slab that leaves no room to rise, nor where a wall at the top's height
        // stands at the edge.
        [Test]
        public void ThePlayerClimbsOntoALedgeNoHigherThanTheClimbHeight()
        {
            var scene = Ground(out int ground);
            // A truck's bed 1.6 m high, a container on it with its floor at 1.8 m, its roof at 4.4 m, open at the end x 20.
            scene.Box(new Vector3(20f, 0f, 0f), new Vector3(30f, 1.6f, 4f), ground);
            scene.Box(new Vector3(21f, 1.6f, .5f), new Vector3(29f, 1.8f, 3.5f), ground);
            scene.Box(new Vector3(21f, 4.2f, .5f), new Vector3(29f, 4.4f, 3.5f), ground);
            // A block 2.5 m high: higher than a climb.
            scene.Box(new Vector3(20f, 0f, 20f), new Vector3(24f, 2.5f, 24f), ground);
            var surface = Build(scene, NavMesh(10f));
            Assert.IsTrue(Reachable(surface, new Vector3(20.25f, 1.6f, 2f)), "the truck's bed at its end");
            Assert.IsTrue(Reachable(surface, new Vector3(25f, 1.8f, 2f)), "the container's floor, walked to from the bed");
            Assert.IsFalse(Reachable(surface, new Vector3(25f, 4.4f, 2f)), "the container's roof, 2.6 m over the bed");
            Assert.IsFalse(Reachable(surface, new Vector3(22f, 2.5f, 22f)), "the block higher than a climb");
            Assert.Greater(surface.ClimbedCount, 0);
            Assert.IsTrue(surface.Notes.Any(note => note.StartsWith("Reached by climbing")));

            var steps = Build(scene, NavMesh(10f), settings: new ProbeOutdoorSettings { ClimbHeight = 0f });
            Assert.IsFalse(Reachable(steps, new Vector3(25f, 1.8f, 2f)), "steps alone");
            Assert.AreEqual(0, steps.ClimbedCount);

            // A wall along the bed's end at the height of the top: no way over the edge.
            var walled = Ground(out ground);
            walled.Box(new Vector3(20f, 0f, 0f), new Vector3(30f, 1.6f, 4f), ground);
            walled.Box(new Vector3(19.6f, 0f, -1f), new Vector3(19.8f, 4f, 5f), ground);
            walled.Box(new Vector3(30.2f, 0f, -1f), new Vector3(30.4f, 4f, 5f), ground);
            walled.Box(new Vector3(19.6f, 0f, -1.2f), new Vector3(30.4f, 4f, -1f), ground);
            walled.Box(new Vector3(19.6f, 0f, 5f), new Vector3(30.4f, 4f, 5.2f), ground);
            Assert.IsFalse(Reachable(Build(walled, NavMesh(10f)), new Vector3(25f, 1.6f, 2f)), "walled round");

            // The bed sticks out under the container's door by a lip no one stands on (a plate over it faces down, as
            // Level_Plan's trailer's does): the vault reaches past it to the floor, a column on, within ClimbReach.
            var lipped = Ground(out ground);
            // The container is as wide as the bed and walled along its sides: its open end is the only way in.
            lipped.Box(new Vector3(19.8f, 0f, .2f), new Vector3(30f, 1.6f, 3.8f), ground);
            lipped.Quad(new Vector3(19.8f, 1.7f, .2f), new Vector3(20.3f, 1.7f, .2f), new Vector3(20.3f, 1.7f, 3.8f), new Vector3(19.8f, 1.7f, 3.8f), ground);
            lipped.Box(new Vector3(20.3f, 1.6f, .2f), new Vector3(30f, 1.8f, 3.8f), ground);
            lipped.Box(new Vector3(20.3f, 4.2f, .2f), new Vector3(30f, 4.4f, 3.8f), ground);
            lipped.Box(new Vector3(20.3f, 1.8f, .2f), new Vector3(30f, 4.2f, .3f), ground);
            lipped.Box(new Vector3(20.3f, 1.8f, 3.7f), new Vector3(30f, 4.2f, 3.8f), ground);
            lipped.Box(new Vector3(29.9f, 1.8f, .2f), new Vector3(30f, 4.2f, 3.8f), ground);
            var past = Build(lipped, NavMesh(10f));
            Assert.Less(past.SpanAt(new Vector3(20f, 1.6f, 2f), .1f), 0, "no floor on the lip");
            Assert.IsTrue(Reachable(past, new Vector3(25f, 1.8f, 2f)), "the container's floor past the lip");
            Assert.IsFalse(Reachable(Build(lipped, NavMesh(10f), settings: new ProbeOutdoorSettings { ClimbReach = .5f }), new Vector3(25f, 1.8f, 2f)),
                "the next column only");

            // A bot's graph that leaves the container's floor unwalkable (bots do not vault) does not keep the player out of
            // it; the unwalkable ground past the truck, and a block standing on that ground, stay out.
            var graph = NavMesh(10f);
            void Unwalkable(float x0, float x1, float z0, float z1, float y)
            {
                Vector3 a = new Vector3(x0, y, z0), b = new Vector3(x0, y, z1), c = new Vector3(x1, y, z1), d = new Vector3(x1, y, z0);
                graph.Add(new ProbeTriangle(a, b, c, Vector3.up, ProbeNavMeshCapture.Unwalkable, false));
                graph.Add(new ProbeTriangle(a, c, d, Vector3.up, ProbeNavMeshCapture.Unwalkable, false));
            }
            Unwalkable(20.3f, 30f, .2f, 3.8f, 1.8f);
            Unwalkable(32f, 40f, 0f, 40f, 0f);
            lipped.Box(new Vector3(34f, 0f, 10f), new Vector3(36f, 1f, 12f), ground);
            var bots = Build(lipped, graph);
            Assert.IsTrue(Reachable(bots, new Vector3(25f, 1.8f, 2f)), "the container's floor the bots' graph leaves out");
            Assert.IsFalse(Reachable(bots, new Vector3(36f, 0f, 30f)), "the unwalkable ground");
            Assert.IsFalse(Reachable(bots, new Vector3(35f, 1f, 11f)), "a block on the unwalkable ground");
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

        private static List<ProbeCandidate> Place(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings,
            out ProbeOutdoorPlacement.Counts counts)
        {
            surface.MarkCover(geometry, settings, CancellationToken.None);
            return ProbeOutdoorPlacement.Place(surface, geometry, settings, CancellationToken.None, out counts);
        }

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        [Test]
        public void OpenGroundGetsSparseProbesInNoRowsAndNoPlaceFarFromOne()
        {
            var settings = new ProbeOutdoorSettings();
            var surface = Build(Ground(out _), settings: settings);
            var probes = Place(surface, null, settings, out var counts);
            var low = probes.Where(probe => probe.purpose == ProbeCandidatePurpose.OutdoorLow).ToList();

            Assert.IsTrue(probes.All(probe => probe.status == ProbeCandidateStatus.Accepted));
            Assert.AreEqual(low.Count * 2, probes.Count, "a pair at every place");
            Assert.AreEqual(probes.Count, counts.Rims + counts.Fill);
            Assert.AreEqual(0, counts.CoverEdges + counts.Entrances, "nothing overhead, no rooms");
            Assert.IsTrue(low.All(probe => Mathf.Abs(probe.position.y - settings.LowHeight) < 1e-3f));
            // Sparse: no two places nearer than the largest spacing; covered: no place of the ground further than it from one.
            for (int i = 0; i < low.Count; i++)
                for (int j = i + 1; j < low.Count; j++)
                    Assert.GreaterOrEqual(Flat(low[i].position, low[j].position), settings.MaxSpacing - 1e-3f);
            for (int column = 0; column < surface.ColumnCount; column++)
                Assert.Less(low.Min(probe => Flat(probe.position, surface.ColumnCenter(column))), settings.MaxSpacing);
            // A 40 m square has about a dozen places, most along its rim. Those on the open ground stand in no rows.
            Assert.That(low.Count, Is.InRange(6, 30));
            var open = low.Where(probe => probe.reason.StartsWith("Open ground")).ToList();
            Assert.IsNotEmpty(open);
            Assert.AreEqual(open.Count, open.Select(probe => Mathf.RoundToInt(probe.position.x)).Distinct().Count());
            Assert.AreEqual(open.Count, open.Select(probe => Mathf.RoundToInt(probe.position.z)).Distinct().Count());
            // The rim of the region is held, so the probes' tetrahedra reach the ground's edges.
            Assert.IsTrue(low.Any(probe => probe.position.x < 1f) && low.Any(probe => probe.position.x > 39f));

            // The same scene gives the same probes.
            var again = Place(Build(Ground(out _), settings: settings), null, settings, out _);
            CollectionAssert.AreEqual(probes.Select(probe => probe.position).ToList(), again.Select(probe => probe.position).ToList());
        }

        [Test]
        public void ProbesFollowLevelsCeilingsAndInteriors()
        {
            var settings = new ProbeOutdoorSettings { GroundShare = 0f };
            var scene = Ground(out int ground);
            // A canopy 2.2 m up over x, z 6..10, a bridge 4 m up over 20..28, a room over x 29..35, z 5..11.
            scene.Box(new Vector3(6f, 2.2f, 6f), new Vector3(10f, 2.4f, 10f), ground);
            scene.Box(new Vector3(20f, 4f, 20f), new Vector3(28f, 4.3f, 28f), ground);
            var room = new ProbeBox(new Vector3(29f, -.5f, 5f), new Vector3(35f, 3f, 11f));
            var surface = Build(scene, interiors: new[] { room }, settings: settings);
            var probes = Place(surface, scene.Build(), settings, out _).Where(probe => probe.status == ProbeCandidateStatus.Accepted).ToList();

            // The columns on a box's own edge count as under it.
            bool Over(ProbeCandidate probe, float from, float to) =>
                probe.position.x > from - .01f && probe.position.x < to + .01f && probe.position.z > from - .01f && probe.position.z < to + .01f;
            // Under the canopy: the upper probe is lowered to stay clear of it. On it: a pair of its own.
            Assert.IsTrue(probes.Any(probe => Over(probe, 6f, 10f) && probe.purpose == ProbeCandidatePurpose.OutdoorHigh
                && Mathf.Abs(probe.position.y - (2.2f - settings.MinClearance)) < 1e-3f), "under the canopy");
            Assert.IsTrue(probes.Any(probe => Over(probe, 6f, 10f) && Mathf.Abs(probe.position.y - (2.4f + settings.LowHeight)) < 1e-3f), "on the canopy");
            Assert.IsTrue(probes.Any(probe => Over(probe, 20f, 28f) && Mathf.Abs(probe.position.y - (4.3f + settings.LowHeight)) < 1e-3f), "on the bridge");
            Assert.IsTrue(probes.Any(probe => Over(probe, 20f, 28f) && Mathf.Abs(probe.position.y - settings.LowHeight) < 1e-3f), "under the bridge");
            Assert.IsFalse(probes.Any(probe => room.ContainsXZ(probe.position) && probe.position.y < room.max.y), "nothing in the room");
        }

        [Test]
        public void ProbesStayClearOfModelsTheCollidersDoNotKnow()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out _);
            var surface = Build(scene, settings: settings);
            // Crates on the ground and signs at the upper probes' height, every few metres: whatever the places, some are hit.
            int crate = scene.Source("", false, "Crate", 1f, 1f);
            var boxes = new List<Bounds>();
            for (float x = 1.5f; x < 40f; x += 3f)
                for (float z = 1.5f; z < 40f; z += 6f)
                {
                    var box = new Bounds(new Vector3(x, (x + z) % 2f < 1f ? .5f : 2.5f, z), new Vector3(.8f, .8f, .8f));
                    scene.Box(box.min, box.max, crate);
                    boxes.Add(box);
                }
            var probes = Place(surface, scene.Build(), settings, out _);
            var accepted = probes.Where(probe => probe.status == ProbeCandidateStatus.Accepted).ToList();
            Assert.IsNotEmpty(accepted);
            foreach (var probe in accepted)
                Assert.IsFalse(boxes.Any(box => box.SqrDistance(probe.position) < settings.MinClearance * settings.MinClearance), probe.position.ToString());
        }

        [Test]
        public void RampBetweenTwoLevelsDoesNotJoinThem()
        {
            var settings = new ProbeOutdoorSettings { MaxSlope = 60f };
            var scene = Ground(out int ground);
            // A deck over x 20..24, z 20..28 and a ramp from the ground up to it over x 24..28.
            scene.Box(new Vector3(20f, 4f, 20f), new Vector3(24f, 4.3f, 28f), ground);
            scene.Quad(new Vector3(28f, 0f, 20f), new Vector3(24f, 4.3f, 20f), new Vector3(24f, 4.3f, 28f), new Vector3(28f, 0f, 28f), ground);
            var probes = Place(Build(scene, settings: settings), null, settings, out _);
            Assert.IsTrue(probes.Any(probe => Mathf.Abs(probe.position.y - settings.LowHeight) < .05f), "over the ground");
            Assert.IsTrue(probes.Any(probe => Mathf.Abs(probe.position.y - (4.3f + settings.LowHeight)) < .05f), "over the deck");
        }

        [Test]
        public void ProbesGoAlongBothSidesOfTheEdgeOfACanopyAndSparselyElsewhere()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out int ground);
            // A canopy 4 m up over x, z 10.2..19.8: no column stands on its edge.
            scene.Box(new Vector3(10.2f, 4f, 10.2f), new Vector3(19.8f, 4.2f, 19.8f), ground);
            var probes = Place(Build(scene, settings: settings), scene.Build(), settings, out var counts);
            var edge = probes.Where(probe => probe.reason.StartsWith("Edge of a cover")).ToList();

            Assert.IsTrue(probes.All(probe => probe.status == ProbeCandidateStatus.Accepted));
            Assert.AreEqual(edge.Count, counts.CoverEdges);
            Assert.AreEqual(0, counts.Entrances);
            Assert.IsTrue(edge.Any(probe => probe.reason.Contains("under it")));
            Assert.IsTrue(edge.Any(probe => probe.reason.Contains("under the sky")));
            // Right by the edge, 4.8 m from the canopy's middle, and spaced along it on each side.
            foreach (var probe in edge)
            {
                float fromMiddle = Mathf.Max(Mathf.Abs(probe.position.x - 15f), Mathf.Abs(probe.position.z - 15f));
                Assert.That(fromMiddle, Is.InRange(4.8f - settings.ColumnSize - .1f, 4.8f + settings.ColumnSize + .1f), probe.position.ToString());
                Assert.Less(probe.position.y, 4f);
            }
            foreach (var side in edge.Where(probe => probe.purpose == ProbeCandidatePurpose.OutdoorLow).GroupBy(probe => probe.reason))
            {
                var list = side.ToList();
                for (int i = 0; i < list.Count; i++)
                    for (int j = i + 1; j < list.Count; j++)
                        Assert.GreaterOrEqual(Flat(list[i].position, list[j].position), settings.EdgeSpacing - 1e-3f);
            }
            // The 38 m edge of a 9.6 m square, about 6 m apart on each side: a few dozen probes, not one every column.
            Assert.That(counts.CoverEdges, Is.InRange(12, 80));

            settings.EdgeSpacing = 0f;
            Place(Build(scene, settings: settings), scene.Build(), settings, out var plain);
            Assert.AreEqual(0, plain.CoverEdges + plain.Entrances);
        }

        // Level_Plan's gazebo (2026-12-17): the probes chosen by the error start sparse (EdgeSpacing 0), and a small cover got
        // a probe or two. With CoverEdgeSpacing the cover's own side of its edge gets its ring of pairs all the same.
        [Test]
        public void ACoverGetsProbesUnderItsEdgeWhenTheLightsOtherChangesAreLeftToTheCheck()
        {
            var settings = new ProbeOutdoorSettings { EdgeSpacing = 0f, CoverEdgeSpacing = 3f };
            var scene = Ground(out int ground);
            // A gazebo's roof 3 m up over x, z 12.2..16.8.
            scene.Box(new Vector3(12.2f, 3f, 12.2f), new Vector3(16.8f, 3.2f, 16.8f), ground);
            var probes = Place(Build(scene, settings: settings), scene.Build(), settings, out var counts);
            var edge = probes.Where(probe => probe.reason.StartsWith(ProbeOutdoorPlacement.CoverEdgePrefix)).ToList();

            Assert.AreEqual(edge.Count, counts.CoverEdges);
            Assert.AreEqual(0, counts.Entrances + counts.SunEdges);
            Assert.IsTrue(edge.All(probe => probe.reason.Contains("under it")), "the covered side alone");
            Assert.IsTrue(edge.All(probe => probe.position.y < 3f && Mathf.Max(Mathf.Abs(probe.position.x - 14.5f), Mathf.Abs(probe.position.z - 14.5f)) < 2.3f + .1f));
            Assert.IsTrue(edge.All(ProbeOutdoorPlacement.ForTheLightsChange));
            var low = edge.Where(probe => probe.purpose == ProbeCandidatePurpose.OutdoorLow).ToList();
            // A ring round a 4.6 m square, 3 m apart: its sides, not one pair in the middle and not one a column.
            Assert.That(low.Count, Is.InRange(3, 8));
            for (int i = 0; i < low.Count; i++)
                for (int j = i + 1; j < low.Count; j++)
                    Assert.GreaterOrEqual(Flat(low[i].position, low[j].position), settings.CoverEdgeSpacing - 1e-3f);
            Assert.IsTrue(edge.Any(probe => probe.purpose == ProbeCandidatePurpose.OutdoorHigh), "and under the roof");
            StringAssert.Contains("Under what is overhead", ProbeRun.PlacedNote(counts, settings));
        }

        [Test]
        public void CoverInSpecksIsNoEdgeOfLight()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out int ground);
            // A lamp's head 3 m up and a wire 5 m up across the ground, each one column wide, and a canopy 4 m up over x, z
            // 10.2..19.8 with a hole of a column in its middle: none of these is a change of the light.
            int lamp = scene.Source("", false, "Lamp", 1f, 1f);
            scene.Box(new Vector3(30.2f, 3f, 30.2f), new Vector3(30.8f, 3.2f, 30.8f), lamp);
            scene.Box(new Vector3(0f, 5f, 35.1f), new Vector3(40f, 5.05f, 35.9f), lamp);
            scene.Box(new Vector3(10.2f, 4f, 10.2f), new Vector3(14.6f, 4.2f, 19.8f), ground);
            scene.Box(new Vector3(15.4f, 4f, 10.2f), new Vector3(19.8f, 4.2f, 19.8f), ground);
            scene.Box(new Vector3(14.6f, 4f, 10.2f), new Vector3(15.4f, 4.2f, 14.6f), ground);
            scene.Box(new Vector3(14.6f, 4f, 15.4f), new Vector3(15.4f, 4.2f, 19.8f), ground);
            var surface = Build(scene, settings: settings);
            var probes = Place(surface, scene.Build(), settings, out var counts);

            bool Covered(float x, float z) => surface.Spans[surface.SpanAt(new Vector3(x, 0f, z), .2f)].covered;
            Assert.IsFalse(Covered(30.5f, 30.5f), "the lamp");
            Assert.IsFalse(Covered(20f, 35.5f), "the wire");
            Assert.IsTrue(Covered(15f, 15f), "the hole in the canopy");
            Assert.IsTrue(Covered(12f, 12f), "the canopy");
            Assert.IsFalse(probes.Any(probe => probe.reason.StartsWith("Edge of a cover") && probe.position.z > 25f), "no edge by the lamp or the wire");
            Assert.IsFalse(probes.Any(probe => Flat(probe.position, new Vector3(15f, 0f, 15f)) < 2f), "no edge round the hole");
            Assert.Greater(counts.CoverEdges, 0, "the canopy's own edge");
            Assert.IsTrue(surface.Notes.Any(note => note.StartsWith("Cover in specks")));
        }

        // Level_Plan, 2026-12-17: probes bunched along a low brick fence. A narrow shadow has little shadow round every
        // place of its edge, and by the share of shadow its whole straight length was corners, taken first and twice as close.
        // A corner is where the edge turns or ends: the middle of a long wall's shadow has none.
        [Test]
        public void TheStraightEdgeOfANarrowShadowHasNoCorners()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = new Vector3(1f, 1f, 0f).normalized, EdgeSpacing = 0f, ShadowEdgeSpacing = 4f };
            var scene = Ground(out int ground);
            // 3 m tall, 24 m long: with the sun 45° up its shadow is a strip 1.5 m wide at a body's height.
            scene.Box(new Vector3(20f, 0f, 8f), new Vector3(20.5f, 3f, 32f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            Assert.IsTrue(surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None));
            var probes = ProbeOutdoorPlacement.Place(surface, geometry, settings, CancellationToken.None, out _);

            var edge = probes.Where(probe => probe.reason.StartsWith(ProbeOutdoorPlacement.SunEdgePrefix)).ToList();
            var middle = edge.Where(probe => probe.position.z > 14f && probe.position.z < 26f).ToList();
            Assert.Greater(middle.Count, 0, "the straight run has its probes");
            Assert.IsFalse(middle.Any(probe => probe.reason.Contains(ProbeShadowEdges.CornerMark)),
                "a corner on the straight run: " + string.Join("; ", middle.Where(probe => probe.reason.Contains(ProbeShadowEdges.CornerMark)).Select(probe => probe.position.ToString("F1"))));
            Assert.IsTrue(edge.Any(probe => probe.reason.Contains(ProbeShadowEdges.CornerMark)), "the shadow's ends are corners");
        }

        [Test]
        public void TheShadowsEdgeGetsProbesOnBothSidesAtBothHeightsEachInItsOwnLight()
        {
            // The sun 45° up in the east; a tower 10 m tall over x, z 18..22 throws its shadow west. The shadow is a volume:
            // its end stands at x 8.5 half a metre up and at x 10.5 over the player's head.
            var sun = new Vector3(1f, 1f, 0f).normalized;
            var settings = new ProbeOutdoorSettings { SunDirection = sun, EdgeSpacing = 0f, ShadowEdgeSpacing = 4f };
            var scene = Ground(out int ground);
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            Assert.IsTrue(surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None));
            var probes = ProbeOutdoorPlacement.Place(surface, geometry, settings, CancellationToken.None, out var counts);

            var edge = probes.Where(probe => probe.reason.StartsWith(ProbeOutdoorPlacement.SunEdgePrefix)).ToList();
            Assert.AreEqual(edge.Count, counts.SunEdges);
            Assert.IsTrue(edge.All(probe => probe.status == ProbeCandidateStatus.Accepted));
            foreach (var purpose in new[] { ProbeCandidatePurpose.OutdoorLow, ProbeCandidatePurpose.OutdoorHigh })
            {
                Assert.IsTrue(edge.Any(probe => probe.purpose == purpose && probe.reason.Contains("in the sun")), purpose + " in the sun");
                Assert.IsTrue(edge.Any(probe => probe.purpose == purpose && probe.reason.Contains("in the shadow")), purpose + " in the shadow");
            }
            Assert.IsTrue(edge.Any(probe => probe.reason.Contains(ProbeShadowEdges.CornerMark)), "the corners of the shadow's end");
            Assert.IsTrue(edge.Where(probe => probe.reason.Contains(ProbeShadowEdges.CornerMark)).All(ProbeOutdoorPlacement.Pinned));
            // Each stands in the light its side names, at its own height.
            foreach (var probe in edge)
                Assert.AreEqual(probe.reason.Contains("in the shadow"), geometry.Ray(probe.position, sun, 300f, out _), probe.reason + " at " + probe.position);
            // By the shadow and no further from it than the side's offset and the lean of its edge between the heights.
            var shadow = new Bounds(new Vector3(14f, 0f, 20f), new Vector3(16f, 1f, 4f));
            foreach (var probe in edge)
                Assert.Less(Mathf.Sqrt(shadow.SqrDistance(new Vector3(probe.position.x, 0f, probe.position.z))), 3f, probe.position.ToString());

            // Off by default in the calculation's own settings: the tab turns it on.
            var none = new ProbeOutdoorSettings { SunDirection = sun, EdgeSpacing = 0f };
            Assert.IsFalse(ProbeOutdoorPlacement.Place(surface, geometry, none, CancellationToken.None, out _)
                .Any(probe => probe.reason.StartsWith(ProbeOutdoorPlacement.SunEdgePrefix)));
        }

        [Test]
        public void ProbesGoAlongBothSidesOfTheEdgeOfTheSunsShadowButNotAPolesLine()
        {
            // The sun 45° up in the east; a tower 10 m tall over x, z 18..22 throws its shadow west over x 9.5..18; a pole 6 m
            // tall at (30, 30) throws a line a column wide.
            var settings = new ProbeOutdoorSettings { SunDirection = new Vector3(1f, 1f, 0f).normalized };
            var scene = Ground(out int ground);
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
            scene.Box(new Vector3(29.85f, 0f, 29.85f), new Vector3(30.15f, 6f, 30.15f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            Assert.IsTrue(surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None));
            var probes = ProbeOutdoorPlacement.Place(surface, geometry, settings, CancellationToken.None, out var counts);

            bool Shaded(float x, float z) => surface.Spans[surface.SpanAt(new Vector3(x, 0f, z), .2f)].shaded;
            Assert.IsTrue(Shaded(14f, 20f), "in the tower's shadow");
            Assert.IsFalse(Shaded(14f, 10f), "in the sun beside it");
            Assert.IsFalse(Shaded(28f, 30f), "the pole's line is no shadow of its own");
            var edge = probes.Where(probe => probe.status == ProbeCandidateStatus.Accepted && probe.reason.StartsWith("Edge of the sun's shadow")).ToList();
            Assert.AreEqual(edge.Count, counts.SunEdges);
            Assert.IsTrue(edge.Any(probe => probe.reason.Contains("in the sun")) && edge.Any(probe => probe.reason.Contains("in the shadow")));
            // By the outline of the shadow and the tower it falls from (a column on the tower's own face grazes it): x 9.5..22,
            // z 18..22, a column either way.
            var shadow = new Bounds(new Vector3(15.75f, 0f, 20f), new Vector3(12.5f, 1f, 4f));
            foreach (var probe in edge)
            {
                var flat = new Vector3(probe.position.x, 0f, probe.position.z);
                Assert.Less(Mathf.Sqrt(shadow.SqrDistance(flat)), 1.1f, probe.position.ToString());
                Assert.IsFalse(shadow.Contains(flat) && Mathf.Abs(flat.x - 13.75f) < 3f && Mathf.Abs(flat.z - 20f) < 1f, "not in the middle of the shadow");
            }

            // No sun: nothing is marked and no probe goes by a shadow.
            var plain = new ProbeOutdoorSettings();
            var unlit = Build(scene, settings: plain);
            Assert.IsFalse(unlit.MarkSun(geometry, scene.Sources, plain, CancellationToken.None));
            Assert.IsFalse(unlit.Spans.Any(span => span.shaded));
        }

        [Test]
        public void WhatCastsNoBakedShadowMakesNoEdgeOfTheSunsShadow()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = new Vector3(1f, 1f, 0f).normalized };
            var scene = Ground(out _);
            var surface = Build(scene, settings: settings);
            // A tower the colliders do not know of, 10 m tall over x, z 18..22: its renderer casts no shadow; then it moves.
            int tower = scene.Source("", false, "Tower", 4f, 4f);
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), tower);
            var geometry = scene.Build();
            scene.Sources[tower].castsShadows = false;
            Assert.IsTrue(surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None));
            Assert.IsFalse(surface.Spans.Any(span => span.shaded), "casts no shadow");
            scene.Sources[tower].castsShadows = true;
            scene.Sources[tower].moves = true;
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            Assert.IsFalse(surface.Spans.Any(span => span.shaded), "not in the baked lighting");
            scene.Sources[tower].moves = false;
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            Assert.IsTrue(surface.Spans[surface.SpanAt(new Vector3(14f, 0f, 20f), .2f)].shaded, "a static tower that casts shadows");
        }

        [Test]
        public void TheOpenSpaceIsMeasuredEveryTwoMetresAtTheHeightOfABody()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out int ground);
            // A slab 1.5 m up over x, z 30..34: under it the point goes half way up.
            scene.Box(new Vector3(30f, 1.8f, 30f), new Vector3(34f, 2f, 34f), ground);
            var surface = Build(scene, settings: settings);
            var points = surface.MeasurePoints(settings);
            // One point in each square of 2 m, at a column picked by the square, so they stand in no rows.
            var squares = points.Where(point => point.point.y < 1.5f).GroupBy(point => (Mathf.FloorToInt(point.point.x / settings.MeasureStep + 1e-3f),
                Mathf.FloorToInt(point.point.z / settings.MeasureStep + 1e-3f))).ToList();
            Assert.IsTrue(squares.All(square => square.Count() == 1));
            Assert.Greater(points.Select(point => Mathf.Repeat(point.point.x + .01f, settings.MeasureStep)).Select(offset => Mathf.RoundToInt(offset * 10f)).Distinct().Count(), 2);
            Assert.IsTrue(points.Any(point => Mathf.Abs(point.point.y - settings.MeasureHeight) < 1e-3f));
            Assert.IsTrue(points.Any(point => point.point.x > 29.9f && point.point.x < 34.1f && point.point.z > 29.9f && point.point.z < 34.1f
                && Mathf.Abs(point.point.y - .9f) < 1e-3f), "under the slab, half way up");
            Assert.IsTrue(points.All(point => ProbeOutdoorSurface.Open(surface.Spans[point.span])));
        }

        [Test]
        public void TheCheckAddsAPairAtEachFailedPlaceNoTwoClose()
        {
            var settings = new ProbeOutdoorSettings();
            var surface = Build(Ground(out _), settings: settings);
            surface.MarkCover(null, settings, CancellationToken.None);
            var points = surface.MeasurePoints(settings);
            // Every place fails, the outside ones first.
            var failed = points.Select((point, i) => (point.span, outside: i % 7 == 0, leak: .5f)).ToList();
            var added = ProbeOutdoorPlacement.Repair(surface, null, settings, failed, CancellationToken.None);
            var low = added.Where(probe => probe.purpose == ProbeCandidatePurpose.OutdoorLow).ToList();
            Assert.AreEqual(low.Count * 2, added.Count, "a pair each");
            Assert.IsTrue(added.All(probe => probe.reason.StartsWith(ProbeOutdoorPlacement.RepairPrefix)));
            for (int i = 0; i < low.Count; i++)
                for (int j = i + 1; j < low.Count; j++)
                    Assert.GreaterOrEqual(Flat(low[i].position, low[j].position), settings.RepairSpacing - 1e-3f);
            Assert.IsTrue(low.Any(probe => probe.reason.Contains("outside")));
            Assert.IsEmpty(ProbeOutdoorPlacement.Repair(surface, null, settings, new List<(int, bool, float)>(), CancellationToken.None));

            // A place whose own pair stands already: the pair goes to the nearest free place of its side, none on it.
            var one = new List<(int, bool, float)> { failed[1] };
            var at = ProbeOutdoorPlacement.Repair(surface, null, settings, one, CancellationToken.None)[0].position;
            var moved = ProbeOutdoorPlacement.Repair(surface, null, settings, one, CancellationToken.None, null, point => (point - at).sqrMagnitude < .01f);
            Assert.AreEqual(2, moved.Count);
            Assert.Greater(Flat(moved[0].position, at), .1f);
            Assert.Less(Flat(moved[0].position, at), 2f);
        }

        [Test]
        public void AnOpenRoofFiledAsARoomIsOpenSpace()
        {
            var settings = new ProbeOutdoorSettings { GroundShare = 0f };
            var scene = Ground(out int ground);
            // Two "rooms": a building 6 m tall over x, z 10..20 whose box takes its open roof, and a hall with a roof over x, z 25..35.
            scene.Box(new Vector3(10f, 0f, 10f), new Vector3(20f, 6f, 20f), ground);
            scene.Box(new Vector3(25f, 3f, 25f), new Vector3(35f, 3.2f, 35f), ground);
            var building = new ProbeBox(new Vector3(10f, -.5f, 10f), new Vector3(20f, 9f, 20f));
            var hall = new ProbeBox(new Vector3(25f, -.5f, 25f), new Vector3(35f, 3.5f, 35f));
            var surface = Build(scene, interiors: new[] { building, hall }, settings: settings);
            Assert.IsTrue(surface.Spans[surface.SpanAt(new Vector3(15f, 6f, 15f), .2f)].interior, "in the building's box");
            surface.MarkCover(scene.Build(), settings, CancellationToken.None);
            Assert.IsFalse(surface.Spans[surface.SpanAt(new Vector3(15f, 6f, 15f), .2f)].interior, "the open roof is the open space's");
            Assert.IsTrue(surface.Spans[surface.SpanAt(new Vector3(30f, 0f, 30f), .2f)].interior, "the hall under its roof stays a room");
            Assert.IsTrue(surface.Notes.Any(note => note.StartsWith("Places in rooms' boxes with nothing over them")));
        }

        // Level_Plan's arch through Building_D_Ruins: a found room's box over a covered passage its calculation never reached,
        // and the open space left it too, being the room's. A place in a calculated room's box with no room probe near is the
        // open space's; a hall whose calculation put probes stays a room.
        [Test]
        public void APlaceInARoomsBoxThatNoRoomProbeServesIsOpenSpace()
        {
            var settings = new ProbeOutdoorSettings { GroundShare = 0f };
            var scene = Ground(out int ground);
            // Two covered places in rooms' boxes: a passage under a vault over x, z 10..20 and a hall over x, z 25..35.
            scene.Box(new Vector3(10f, 4f, 10f), new Vector3(20f, 4.2f, 20f), ground);
            scene.Box(new Vector3(25f, 3f, 25f), new Vector3(35f, 3.2f, 35f), ground);
            var passage = new ProbeBox(new Vector3(10f, -.5f, 10f), new Vector3(20f, 4.5f, 20f));
            var hall = new ProbeBox(new Vector3(25f, -.5f, 25f), new Vector3(35f, 3.5f, 35f));
            var surface = Build(scene, interiors: new[] { passage, hall }, settings: settings);
            Assert.IsTrue(surface.Spans[surface.SpanAt(new Vector3(15f, 0f, 15f), .2f)].interior, "in the passage's box");
            var hallProbes = new List<Vector3>();
            for (float x = 26f; x < 35f; x += 3f)
                for (float z = 26f; z < 35f; z += 3f)
                    hallProbes.Add(new Vector3(x, .5f, z));

            var calculated = new ProbeTurnedBox[] { new Bounds(new Vector3(15f, 2f, 15f), new Vector3(10f, 5f, 10f)), new Bounds(new Vector3(30f, 1.5f, 30f), new Vector3(10f, 4f, 10f)) };
            Assert.Zero(surface.OpenWithoutRoomProbes(hallProbes, new ProbeTurnedBox[0], CancellationToken.None), "rooms not calculated now keep their boxes");
            Assert.Greater(surface.OpenWithoutRoomProbes(hallProbes, calculated, CancellationToken.None), 0);

            Assert.IsFalse(surface.Spans[surface.SpanAt(new Vector3(15f, 0f, 15f), .2f)].interior, "the passage no room serves is the open space's");
            Assert.IsTrue(surface.Spans[surface.SpanAt(new Vector3(30f, 0f, 30f), .2f)].interior, "the hall its room's probes serve stays a room");
            Assert.IsTrue(surface.Notes.Any(note => note.StartsWith("Places in rooms' boxes with no room probe")));
        }

        // A tower's shadow on open ground, the sun 45° up in the east: the choice by the error adds probes where the blend misses
        // the shadow, ends inside its target or its gain, leaves no place outside, and takes duplicates out.
        [Test]
        public void TheChoiceByTheErrorAddsWhereTheShadowIsMissedAndEndsBetter()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = new Vector3(1f, 1f, 0f).normalized, PairsPerRound = 20, MaxRounds = 12, TargetBadShare = 0f };
            var scene = Ground(out int ground);
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            var start = settings.Copy();
            start.EdgeSpacing = 0f;
            var candidates = ProbeOutdoorPlacement.Place(surface, geometry, start, CancellationToken.None, out _);
            // A copy of the first probe: a duplicate the run takes out.
            var first = candidates.First(candidate => candidate.status == ProbeCandidateStatus.Accepted);
            candidates.Add(new ProbeCandidate { position = first.position + new Vector3(.05f, 0f, 0f), purpose = first.purpose, reason = "copy", status = ProbeCandidateStatus.Accepted });

            var optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None);
            foreach (string _ in optimizer.Run(candidates)) { }

            Assert.GreaterOrEqual(optimizer.Curve.Count, 2);
            var before = optimizer.Curve[0];
            var after = optimizer.Curve[optimizer.Curve.Count - 1];
            Assert.Less(after.Bad, before.Bad, "fewer places fail");
            Assert.AreEqual(0, after.Outside, "no place outside the probes");
            Assert.LessOrEqual(after.SunMean, before.SunMean);
            Assert.AreEqual(1, optimizer.Duplicates);
            Assert.IsTrue(candidates.Any(candidate => candidate.reason.StartsWith(ProbeOutdoorPlacement.RepairPrefix)));
            Assert.IsTrue(candidates.Any(candidate => candidate.reason.Contains("the sun's shadow was off")), "the pairs say what failed");
            // No two of the kept probes on one place.
            var kept = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).Select(candidate => candidate.position).ToList();
            for (int i = 0; i < kept.Count; i++)
                for (int j = i + 1; j < kept.Count; j++)
                    Assert.GreaterOrEqual((kept[i] - kept[j]).magnitude, settings.DuplicateDistance - 1e-3f);
        }

        // The same tower's shadow, the rounds stopped early so long edges cross it: the passes over the edges put pairs across the
        // shadow, a probe of each in the sun and one in the shadow, none on another probe; with a budget there are none.
        [Test]
        public void ThePassesOverTheEdgesPutPairsAcrossTheSunsShadow()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = new Vector3(1f, 1f, 0f).normalized, MaxRounds = 1, PairsPerRound = 4, Prune = false, MergeDistance = 0f };
            var scene = Ground(out int ground);
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            var start = settings.Copy();
            start.EdgeSpacing = 0f;
            var candidates = ProbeOutdoorPlacement.Place(surface, geometry, start, CancellationToken.None, out _);
            var budgeted = candidates.Select(candidate => new ProbeCandidate { position = candidate.position, purpose = candidate.purpose, reason = candidate.reason, status = candidate.status }).ToList();

            var optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None);
            foreach (string _ in optimizer.Run(candidates)) { }

            var across = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.reason.StartsWith(ProbeOutdoorOptimizer.SunGapPrefix)).ToList();
            Assert.That(optimizer.SunGapsAdded, Is.GreaterThan(0));
            Assert.That(across.Count, Is.EqualTo(optimizer.SunGapsAdded));
            Assert.That(across.Count(probe => optimizer.Sun(probe.position) >= .5f), Is.GreaterThan(0), "a probe of the pairs in the sun");
            Assert.That(across.Count(probe => optimizer.Sun(probe.position) < .5f), Is.GreaterThan(0), "a probe of the pairs in the shadow");
            var kept = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).Select(candidate => candidate.position).ToList();
            foreach (var probe in across)
                Assert.That(kept.Count(other => (other - probe.position).magnitude < settings.DuplicateDistance - 1e-3f), Is.EqualTo(1), "no probe on another");

            var withBudget = settings.Copy();
            withBudget.MaxProbes = 10000;
            var budget = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, withBudget, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None);
            foreach (string _ in budget.Run(budgeted)) { }
            Assert.That(budget.SunGapsAdded, Is.EqualTo(0));
        }

        // Level_Plan, 2026-12-17: 40 pairs of probes closer than 0.6 m were a probe at the edge of the sun's shadow and one the
        // pass over the edges put beside it. A crossing by a probe at the shadow's edge is left to that probe.
        [Test]
        public void ThePassesOverTheEdgesLeaveACrossingByAProbeAtTheShadowsEdge()
        {
            var settings = new ProbeOutdoorSettings
            {
                SunDirection = new Vector3(1f, 1f, 0f).normalized, MaxRounds = 1, PairsPerRound = 4, Prune = false, MergeDistance = 0f, ShadowEdgeSpacing = 6f,
            };
            var scene = Ground(out int ground);
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            var start = settings.Copy();
            start.EdgeSpacing = 0f;
            var candidates = ProbeOutdoorPlacement.Place(surface, geometry, start, CancellationToken.None, out _);

            var optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None);
            foreach (string _ in optimizer.Run(candidates)) { }

            var kept = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).ToList();
            var edge = kept.Where(candidate => ProbeOutdoorOptimizer.AtShadowEdge(new[] { candidate })).ToList();
            Assume.That(edge.Count, Is.GreaterThan(0), "the tower's shadow has probes at its edge");
            Assume.That(optimizer.SunGapsAdded + optimizer.SunGapsLeftToTheEdge, Is.GreaterThan(0), "the pass found the shadow crossing an edge");
            // A pair stands SunGapSide either way of its crossing at most.
            float apart = ProbeOutdoorOptimizer.SunGapByAnEdgeProbe - settings.SunGapSide - 1e-3f;
            foreach (var probe in kept.Where(candidate => candidate.reason.StartsWith(ProbeOutdoorOptimizer.SunGapPrefix)))
                Assert.That(edge.Min(other => (other.position - probe.position).magnitude), Is.GreaterThanOrEqualTo(apart),
                    $"a pair's probe at {probe.position} beside a probe at the shadow's edge");
        }

        // A shadow no pair fixes whole: the rounds' pairs stand RoundSpacing apart from the pairs of the rounds before, and the
        // passes' crossings of the shadow SunGapSpacing apart; with both at 0 they stand closer and there are more of them.
        [Test]
        public void PairsOfLaterRoundsAndCrossingsOfTheShadowKeepTheirSpacing()
        {
            List<ProbeCandidate> RunWith(float roundSpacing, float gapSpacing, out ProbeOutdoorOptimizer optimizer)
            {
                var settings = new ProbeOutdoorSettings
                {
                    SunDirection = new Vector3(1f, 1f, 0f).normalized, MaxRounds = 6, PairsPerRound = 40, Prune = false,
                    // Two passes: the second pass's crossings are the ones the spacing leaves out here.
                    RoundSpacing = roundSpacing, SunGapSpacing = gapSpacing, SunGapRounds = 2,
                };
                var scene = Ground(out int ground);
                scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
                scene.Box(new Vector3(8f, 0f, 26f), new Vector3(10f, 1.4f, 30f), ground);
                var surface = Build(scene, settings: settings);
                var geometry = scene.Build();
                surface.MarkCover(geometry, settings, CancellationToken.None);
                surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
                var start = settings.Copy();
                start.EdgeSpacing = 0f;
                var candidates = ProbeOutdoorPlacement.Place(surface, geometry, start, CancellationToken.None, out _);
                optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None);
                foreach (string _ in optimizer.Run(candidates)) { }
                return candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).ToList();
            }
            float Across(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

            var spaced = RunWith(1.5f, 1.5f, out var spacedOptimizer);
            var loose = RunWith(0f, 0f, out var looseOptimizer);

            // A crossing's pair stands SunGapSide either way of it: its middle is the crossing.
            var crossings = spaced.Where(probe => probe.reason.StartsWith(ProbeOutdoorOptimizer.SunGapPrefix)).ToList();
            Assume.That(spacedOptimizer.SunGapsAdded, Is.GreaterThan(0));
            Assert.That(looseOptimizer.SunGapsAdded, Is.GreaterThan(spacedOptimizer.SunGapsAdded), "the spacing leaves crossings out");
            Assert.That(loose.Count, Is.GreaterThan(spaced.Count));
            var middles = new List<Vector3>();
            for (int i = 0; i + 1 < crossings.Count; i++)
                if (Mathf.Abs(Vector3.Distance(crossings[i].position, crossings[i + 1].position) - 2f * new ProbeOutdoorSettings().SunGapSide) < .05f)
                    middles.Add((crossings[i].position + crossings[i + 1].position) * .5f);
            for (int i = 0; i < middles.Count; i++)
                for (int j = i + 1; j < middles.Count; j++)
                    Assert.That(Across(middles[i], middles[j]) >= 1.5f - 1e-3f || Mathf.Abs(middles[i].y - middles[j].y) >= 2f,
                        $"two crossings {Across(middles[i], middles[j]):0.00} m apart");
        }

        // Probes put for different places that end up close become one between them, and no place that passed fails for it (the
        // clean-up off: in this small scene it leaves nothing close).
        [Test]
        public void ProbesThatEndUpCloseAreMergedWhenNoPlaceFailsForIt()
        {
            List<ProbeCandidate> RunWith(float merge, out ProbeOutdoorOptimizer optimizer)
            {
                var settings = new ProbeOutdoorSettings
                {
                    SunDirection = new Vector3(1f, 1f, 0f).normalized, MaxRounds = 6, PairsPerRound = 40,
                    RoundSpacing = 0f, SunGapSpacing = 0f, MergeDistance = merge, Prune = false,
                    // The low wall throws a shadow; its top is no place of the player's here.
                    ClimbHeight = 0f,
                };
                var scene = Ground(out int ground);
                scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
                scene.Box(new Vector3(8f, 0f, 26f), new Vector3(10f, 1.4f, 30f), ground);
                var surface = Build(scene, settings: settings);
                var geometry = scene.Build();
                surface.MarkCover(geometry, settings, CancellationToken.None);
                surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
                var start = settings.Copy();
                start.EdgeSpacing = 0f;
                var candidates = ProbeOutdoorPlacement.Place(surface, geometry, start, CancellationToken.None, out _);
                optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None);
                foreach (string _ in optimizer.Run(candidates)) { }
                return candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).ToList();
            }

            var apart = RunWith(0f, out var apartOptimizer);
            // The rounds here stand a metre apart at the closest.
            var merged = RunWith(1.25f, out var mergedOptimizer);

            Assert.AreEqual(0, apartOptimizer.Merged);
            Assert.Greater(mergedOptimizer.Merged, 0, "close probes were merged");
            Assert.Less(merged.Count, apart.Count);
            Assert.IsTrue(merged.Any(probe => probe.reason.Contains("merged with a probe")), "the kept probe says why it moved");
            Assert.LessOrEqual(mergedOptimizer.Curve[mergedOptimizer.Curve.Count - 1].Bad, apartOptimizer.Curve[apartOptimizer.Curve.Count - 1].Bad,
                "no more places fail");
        }

        // Level_Plan, 2026-12-17: of 841 probes put along the sun's shadow 276 were taken out as "no place needed it" and 75 more
        // merged away or moved off the edge. By priority: the clean-up by the places' measure takes none of them, a corner of
        // the shadow never moves off it, and a probe of the edge goes only into a probe at least as heavy.
        [Test]
        public void TheProbesAlongTheSunsShadowAreKeptByTheirPriority()
        {
            var settings = new ProbeOutdoorSettings
            {
                SunDirection = new Vector3(1f, 1f, 0f).normalized, MaxRounds = 2, PairsPerRound = 20, ShadowEdgeSpacing = 6f,
            };
            var scene = Ground(out int ground);
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            var start = settings.Copy();
            start.EdgeSpacing = 0f;
            var candidates = ProbeOutdoorPlacement.Place(surface, geometry, start, CancellationToken.None, out var counts);
            Assume.That(counts.SunEdges, Is.GreaterThan(0));
            var edge = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && ProbeOutdoorOptimizer.AtShadowEdge(new[] { candidate })).ToList();
            Assert.AreEqual(counts.SunEdges, edge.Count);
            var optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None);
            foreach (string _ in optimizer.Run(candidates)) { }

            var corners = edge.Where(ProbeOutdoorPlacement.Pinned).ToList();
            Assume.That(corners, Is.Not.Empty);
            // A corner of the shadow never moves off its corner; it goes only into a probe as heavy (another corner, a support).
            foreach (var probe in corners)
                StringAssert.DoesNotContain("now between them", probe.reason);
            foreach (var probe in edge)
                StringAssert.DoesNotContain("taken out", probe.reason);
            Assert.GreaterOrEqual(edge.Count(probe => probe.status == ProbeCandidateStatus.Accepted) * 2, edge.Count, "most of them stay");
        }

        [Test]
        public void AnOpenSpaceProbesPriorityIsWhatItWasPutFor()
        {
            float Of(string reason) => ProbeOutdoorPlacement.Priority(new ProbeCandidate { reason = reason });
            float corner = Of(ProbeOutdoorPlacement.SunEdgePrefix + ProbeShadowEdges.CornerMark + ", the side in the sun");
            float edge = Of(ProbeOutdoorPlacement.SunEdgePrefix + ", the side in the shadow");
            float repair = Of(ProbeOutdoorPlacement.RepairPrefix + "the place was outside the probes");
            float fill = Of(ProbeOutdoorPlacement.FillPrefix + " between the places where the light changes");
            Assert.Greater(corner, edge);
            Assert.Greater(edge, repair);
            Assert.Greater(repair, fill);
            Assert.AreEqual(corner, Of(ProbeOutdoorPlacement.OuterCornerPrefix), "a corner of walls as a corner of a shadow");
            Assert.AreEqual(fill, Of(null));
            Assert.IsTrue(ProbeOutdoorPlacement.ForTheLightsChange(new ProbeCandidate { reason = ProbeOutdoorPlacement.CoverEdgePrefix + ", the side under it" }));
            Assert.IsFalse(ProbeOutdoorPlacement.ForTheLightsChange(new ProbeCandidate { reason = ProbeOutdoorPlacement.RepairPrefix + "x" }));
        }

        // One reader of what a probe stands for: a room's by its purpose, the open ground's by its reason, and from the role
        // alone what a merge, a thinning and the budget do with it.
        [Test]
        public void AProbesRoleIsReadInOnePlace()
        {
            Assert.AreEqual(ProbeRole.Support, ProbeRoles.Outdoor(ProbeOutdoorPlacement.RepairPrefix + "the place took light from behind a wall (0.40)" + ProbeOutdoorPlacement.SupportMark));
            Assert.AreEqual(ProbeRole.Repair, ProbeRoles.Outdoor(ProbeOutdoorPlacement.RepairPrefix + "the place was outside the probes"));
            Assert.AreEqual(ProbeRole.ShadowVertex, ProbeRoles.Outdoor(ProbeOutdoorPlacement.SunEdgePrefix + ProbeShadowEdges.CornerMark + ", the side in the sun"));
            Assert.AreEqual(ProbeRole.ShadowRun, ProbeRoles.Outdoor(ProbeOutdoorPlacement.SunEdgePrefix + ", the side in the shadow"));
            Assert.AreEqual(ProbeRole.Corner, ProbeRoles.Outdoor(ProbeOutdoorPlacement.InnerCornerPrefix));
            Assert.AreEqual(ProbeRole.Opening, ProbeRoles.Outdoor(ProbeOutdoorPlacement.EntranceReason));
            Assert.AreEqual(ProbeRole.CoverEdge, ProbeRoles.Outdoor(ProbeOutdoorPlacement.CoverEdgePrefix + ", the side under it"));
            Assert.AreEqual(ProbeRole.Rim, ProbeRoles.Outdoor(ProbeOutdoorPlacement.RimReason));
            Assert.AreEqual(ProbeRole.Fill, ProbeRoles.Outdoor((string)null));
            // Taken out later, a probe is still what it was put for: the words added to its reason change nothing.
            Assert.AreEqual(ProbeRole.Corner, ProbeRoles.Outdoor(ProbeOutdoorPlacement.OuterCornerPrefix + ProbeOutdoorOptimizer.TrimmedOutForced));

            Assert.AreEqual(ProbeRole.Opening, ProbeRoles.Room(ProbeCandidatePurpose.WindowOutsideHigh));
            Assert.AreEqual(ProbeRole.Corner, ProbeRoles.Room(ProbeCandidatePurpose.ProtrusionLow));
            Assert.AreEqual(ProbeRole.Support, ProbeRoles.Room(ProbeCandidatePurpose.Isolation));
            Assert.IsTrue(ProbeRoles.Removable(ProbeRoles.Room(ProbeCandidatePurpose.Coverage)));
            Assert.IsTrue(ProbeRoles.Removable(ProbeRoles.Room(ProbeCandidatePurpose.FurnitureEdge)));
            Assert.IsFalse(ProbeRoles.Removable(ProbeRoles.Room(ProbeCandidatePurpose.Isolation)));
            Assert.IsFalse(ProbeRoles.Removable(ProbeRoles.Room(ProbeCandidatePurpose.FurnitureTop)));
            Assert.IsTrue(float.IsPositiveInfinity(ProbeWeights.OfPurpose(ProbeCandidatePurpose.PortalLow)));
            Assert.Greater(ProbeWeights.OfPurpose(ProbeCandidatePurpose.Corner), ProbeWeights.OfPurpose(ProbeCandidatePurpose.FurnitureTop));
            Assert.Greater(ProbeWeights.OfPurpose(ProbeCandidatePurpose.FurnitureTop), ProbeWeights.OfPurpose(ProbeCandidatePurpose.FurnitureEdge));
            Assert.Greater(ProbeWeights.OfPurpose(ProbeCandidatePurpose.FurnitureEdge), ProbeWeights.OfPurpose(ProbeCandidatePurpose.Fill));
        }

        // Level_Plan, 2026-12-17: a barricade's shadow on the road had no probe. The sun's shadow was read at a body's height
        // alone, where a low thing throws none. Its shadow is a volume too: low probes on both sides of its edge, and none
        // over the player's head, where there is only sun.
        [Test]
        public void ALowThingsShadowGetsLowProbesAlongItsEdge()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = new Vector3(1f, 1f, 0f).normalized, ClimbHeight = 0f, ShadowEdgeSpacing = 6f, EdgeSpacing = 0f };
            var scene = Ground(out int ground);
            // 2 m tall, 3 m long: with the sun 45° up its shadow is half a metre wide at a body's height and 1.5 m at the low probes'.
            scene.Box(new Vector3(20f, 0f, 18.5f), new Vector3(20.5f, 2f, 21.5f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            Assert.IsTrue(surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None));
            var inShadow = surface.Spans[surface.SpanAt(new Vector3(19.25f, 0f, 20f), .2f)];
            Assert.IsFalse(inShadow.shaded, "no shadow of its own at a body's height");
            Assert.IsTrue(inShadow.shadedLow, "in the wall's shadow low over the ground");
            Assert.IsFalse(surface.Spans[surface.SpanAt(new Vector3(16f, 0f, 20f), .2f)].shadedLow, "in the sun past it");

            var probes = ProbeOutdoorPlacement.Place(surface, geometry, settings, CancellationToken.None, out var counts);
            var edge = probes.Where(probe => probe.status == ProbeCandidateStatus.Accepted && ProbeOutdoorOptimizer.AtShadowEdge(new[] { probe })).ToList();
            Assert.Greater(counts.SunEdges, 0);
            Assert.IsTrue(edge.Any(probe => probe.reason.Contains("in the sun")) && edge.Any(probe => probe.reason.Contains("in the shadow")));
            Assert.IsTrue(edge.All(probe => probe.purpose == ProbeCandidatePurpose.OutdoorLow), "over a low shadow there is only sun");
            foreach (var probe in edge)
                Assert.Less(Mathf.Abs(probe.position.x - 19.25f) + Mathf.Abs(probe.position.z - 20f), 6f, probe.position.ToString());
        }

        // Level_Plan, 2026-12-17: 56 wall corners over the whole open space. A corner was read from the columns, which show
        // one only where the walls run along the world's axes. A building turned 30 degrees has its four corners all the same.
        [Test]
        public void ABuildingAslantToTheAxesHasItsCorners()
        {
            var settings = new ProbeOutdoorSettings { OutlineCorners = true };
            var scene = Ground(out int ground);
            var turn = Quaternion.Euler(0f, 30f, 0f);
            var centre = new Vector3(20f, 0f, 20f);
            Vector3 Corner(int k) => centre + turn * new Vector3(k == 0 || k == 3 ? -4f : 4f, 0f, k < 2 ? -4f : 4f);
            for (int k = 0; k < 4; k++)
            {
                Vector3 a = Corner(k), b = Corner((k + 1) % 4);
                scene.Quad(a, a + Vector3.up * 4f, b + Vector3.up * 4f, b, ground);
            }
            // Solid: slabs a metre apart leave no place to stand inside, and its top is out of a climb's reach.
            for (float up = 1f; up <= 4f; up += 1f)
                scene.Quad(Corner(0) + Vector3.up * up, Corner(1) + Vector3.up * up, Corner(2) + Vector3.up * up, Corner(3) + Vector3.up * up, ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();

            var corners = ProbeWallCorners.Corners(surface, surface.ColumnOfSpans(), geometry, settings, null, new HashSet<int>(), CancellationToken.None);
            var at = corners.Select(corner => surface.ColumnCenter(surface.ColumnOfSpans()[corner.span])).ToList();
            for (int k = 0; k < 4; k++)
                Assert.IsTrue(at.Any(point => Flat(point, Corner(k)) < 2f), "the corner at " + Corner(k).ToString("F1") + " of: " + string.Join("; ", at.Select(point => point.ToString("F1"))));
            Assert.IsTrue(at.All(point => Enumerable.Range(0, 4).Any(k => Flat(point, Corner(k)) < 2f)), "a corner along a straight wall: " + string.Join("; ", at.Select(point => point.ToString("F1"))));
            Assert.IsTrue(corners.All(corner => corner.reason.StartsWith(ProbeOutdoorPlacement.OuterCornerPrefix)), "corners that jut out");
        }

        // Sasha, 2026-12-18: the placement reads no slices of layers, no voxels of the air, no volumes of shadow. The air over
        // the ground is read in layers; a tower's shadow is a body of air that ends lower down further out than overhead.
        [Test]
        public void TheAirIsReadInLayersAndItsShadowIsAVolume()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = new Vector3(1f, 1f, 0f).normalized };
            var scene = Ground(out int ground);
            // 10 m tall over x, z 18..22, the sun 45° up in the east: the shadow reaches x 8.5 at the low layer (0.5 m) and x 11 at 3 m.
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);

            var air = ProbeAirField.Build(surface, geometry, null, settings, null, CancellationToken.None);

            Assert.AreEqual(6, air.Layers.Length, "layers from 0.5 m to 3 m, half a metre apart");
            Assert.AreEqual(1f, air.CellSize, 1e-4f);
            int deep = AirCell(air, 14f, 20f, 0), end = AirCell(air, 9.2f, 20f, 0), over = AirCell(air, 9.2f, 20f, 5), open = AirCell(air, 30f, 5f, 0);
            Assert.AreEqual(ProbeAirLight.Shadow, air.Cells[deep].light);
            Assert.AreEqual(ProbeAirLight.Shadow, air.Cells[end].light, "the shadow's end low down");
            Assert.AreEqual(ProbeAirLight.Sun, air.Cells[over].light, "over the shadow's end the sun is seen past the tower's top");
            Assert.AreEqual(ProbeAirLight.Sun, air.Cells[open].light);
            Assert.AreEqual(air.Cells[deep].volume, air.Cells[end].volume, "one shadow, one volume");
            Assert.AreEqual(air.Cells[open].volume, air.Cells[over].volume, "the sun's air is one volume round and over the shadow");
            Assert.AreNotEqual(air.Cells[deep].volume, air.Cells[open].volume);
            var shadow = air.Volumes[air.Cells[deep].volume];
            Assert.Greater(air.Cubic(shadow), 50f);
            Assert.Less(Enumerable.Range(0, air.Cells.Length).Where(cell => air.Cells[cell].volume == air.Cells[deep].volume).Min(cell => air.Centers[cell].x), 9.5f);
            Assert.IsTrue(air.Notes.Any(note => note.StartsWith("The air in layers")));
            Assert.IsTrue(air.Notes.Any(note => note.Contains(ProbeAirField.Words(ProbeAirLight.Shadow))));
        }

        // The cell of a layer nearest a point of the ground.
        private static int AirCell(ProbeAirField air, float x, float z, int layer)
        {
            int best = -1;
            float nearest = float.MaxValue;
            foreach (int cell in air.Layers[layer])
            {
                var c = air.Centers[cell];
                float distance = (c.x - x) * (c.x - x) + (c.z - z) * (c.z - z);
                if (distance < nearest)
                {
                    nearest = distance;
                    best = cell;
                }
            }
            Assert.Less(nearest, 1f, $"a cell of layer {layer} by {x}, {z}");
            return best;
        }

        // The outline of a set of cells: an L with a hole, its loops, its straightened polygon and its six corners.
        [Test]
        public void AnOutlineFindsTheCornersOfASetOfCells()
        {
            var cells = new HashSet<Vector2Int>();
            for (int x = 0; x < 10; x++)
                for (int z = 0; z < 10; z++)
                    if ((x < 4 || z < 4) && !(x >= 1 && x <= 2 && z >= 6 && z <= 7))
                        cells.Add(new Vector2Int(x, z));
            var loops = ProbeTestLoops.Of(cells.Contains, cells);
            Assert.AreEqual(2, loops.Count, "the L and the hole in it");
            var polygons = loops.Select(loop => ProbeOutline.Simplify(loop, .3f)).ToList();
            var outer = polygons.Single(polygon => ProbeOutline.Area(polygon) > 0f);
            var hole = polygons.Single(polygon => ProbeOutline.Area(polygon) < 0f);
            Assert.AreEqual(100f - 36f - 4f + 4f, ProbeOutline.Area(outer), 1e-3f, "the L's area: the hole is its own loop");
            Assert.AreEqual(-4f, ProbeOutline.Area(hole), 1e-3f);
            var corners = ProbeOutline.Vertices(outer, 30f, 1f);
            Assert.AreEqual(6, corners.Count, "an L has six corners: " + string.Join("; ", corners.Select(corner => corner.point.ToString())));
            Assert.AreEqual(5, corners.Count(corner => corner.turn > 0f), "five convex");
            var inner = corners.Single(corner => corner.turn < 0f);
            Assert.AreEqual(new Vector2(4f, 4f), inner.point, "the inner corner of the L");
            Assert.Greater(Vector2.Dot(inner.inward, new Vector2(-1f, -1f).normalized), .9f, "pointing into the cells");
            var round = ProbeOutline.Vertices(hole, 30f, 1f);
            Assert.AreEqual(4, round.Count);
            Assert.IsTrue(round.All(corner => corner.hole && corner.turn < 0f), "a hole's corners: the air is concave round a thing");
            // A staircase of single cells straightens into one slanting face: no corner along it.
            var stairs = new HashSet<Vector2Int>();
            for (int x = 0; x < 12; x++)
                for (int z = 0; z <= x; z++)
                    stairs.Add(new Vector2Int(x, z));
            var triangle = ProbeOutline.Simplify(ProbeTestLoops.Of(stairs.Contains, stairs).Single(), .8f);
            Assert.AreEqual(3, ProbeOutline.Vertices(triangle, 30f, 1f).Count, "the steps of a slanting edge are no corners");
            // Sasha, 2026-12-18: a diagonal stairwell. A flight at 45° to the grid is a band whose sides are steps of one cell;
            // at a room's tolerance (0.3 m over 0.5 m cells: 0.6 of a cell) the steps stayed and their faces were too short to
            // be corners, so the band had no corner at all. Without the steps (Destair) the band has its four corners.
            var flight = new HashSet<Vector2Int>();
            for (int x = 0; x < 20; x++)
                for (int z = x; z < x + 4; z++)
                    flight.Add(new Vector2Int(x, z));
            var flightLoop = ProbeTestLoops.Of(flight.Contains, flight).Single();
            Assert.AreEqual(0, ProbeOutline.Vertices(ProbeOutline.Simplify(flightLoop, .6f), 30f, 1.2f).Count, "no corner under the old tolerance");
            var sides = ProbeOutline.Vertices(ProbeOutline.Simplify(ProbeOutline.Destair(flightLoop), .6f), 30f, 1.2f);
            Assert.AreEqual(4, sides.Count, "the flight's corners: " + string.Join("; ", sides.Select(vertex => vertex.point.ToString())));
            Assert.IsTrue(sides.Any(vertex => vertex.point == new Vector2(0f, 0f)) && sides.Any(vertex => vertex.point == new Vector2(20f, 23f)), "at the band's ends");
            // A notch of one cell keeps its corners: its inner turns stand by turns of the mouth, whose other edge is long.
            var notched = new HashSet<Vector2Int>();
            for (int x = 0; x < 8; x++)
                for (int z = 0; z < 6; z++)
                    notched.Add(new Vector2Int(x, z));
            notched.Remove(new Vector2Int(4, 5));
            var notchLoop = ProbeTestLoops.Of(notched.Contains, notched).Single();
            Assert.AreEqual(8, ProbeOutline.Vertices(ProbeOutline.Simplify(ProbeOutline.Destair(notchLoop), .3f), 30f, 1f).Count, "the notch's corners");
            // A wall standing free inside one set (the air joined round both its ends): its two ends are vertices.
            var yard = new HashSet<Vector2Int>();
            for (int x = 0; x < 8; x++)
                for (int z = 0; z < 8; z++)
                    yard.Add(new Vector2Int(x, z));
            bool Wall(Vector2Int a, Vector2Int b) => Mathf.Min(a.x, b.x) == 2 && Mathf.Max(a.x, b.x) == 3 && a.y == b.y && a.y >= 2 && a.y <= 5;
            var yardLoops = ProbeTestLoops.Of(yard.Contains, Wall, yard);
            Assert.AreEqual(2, yardLoops.Count, "the yard's outline and the wall's");
            var ends = yardLoops.SelectMany(loop => ProbeOutline.Vertices(ProbeOutline.Simplify(loop, .3f), 30f, 1f))
                .Where(vertex => vertex.point.x > 1f && vertex.point.x < 5f && vertex.point.y > 1f && vertex.point.y < 7f).ToList();
            Assert.AreEqual(2, ends.Count, "the wall's two ends: " + string.Join("; ", ends.Select(vertex => vertex.point.ToString())));
            Assert.IsTrue(ends.Any(vertex => vertex.point == new Vector2(3f, 2f) && vertex.inward.y < -.9f), "the lower end, facing away along the wall");
            Assert.IsTrue(ends.Any(vertex => vertex.point == new Vector2(3f, 6f) && vertex.inward.y > .9f), "the upper end");
        }

        // Sasha, 2026-12-18: the new system, probes from the structure. A tower in the sun: its shadow's corners get probes
        // on both sides low and high, the tower's own corners get theirs, and the open ground only a sparse support.
        [Test]
        public void TheStructurePlacesProbesAtTheVerticesOfTheShadowAndTheWalls()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = new Vector3(1f, 1f, 0f).normalized, StructurePlacement = true };
            var scene = Ground(out int ground);
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            var air = ProbeAirField.Build(surface, geometry, null, settings, null, CancellationToken.None);

            var outcome = ProbeStructurePlacement.Place(air, geometry, settings, null, CancellationToken.None);
            var probes = outcome.Candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).ToList();
            string All() => string.Join("; ", probes.Select(probe => $"{probe.position:F1} {ProbeRoles.Outdoor(probe)}"));

            var shadow = probes.Where(probe => ProbeRoles.Outdoor(probe) == ProbeRole.ShadowVertex).ToList();
            Assert.GreaterOrEqual(shadow.Count, 4, "the shadow's corners: " + All());
            Assert.IsTrue(shadow.Any(probe => probe.purpose == ProbeCandidatePurpose.OutdoorLow) && shadow.Any(probe => probe.purpose == ProbeCandidatePurpose.OutdoorHigh),
                "low and high: " + All());
            // The far corners of the shadow at the low layer stand by x 8.5, z 18 and 22.
            Assert.IsTrue(shadow.Any(probe => Flat(probe.position, new Vector3(8.5f, 0f, 18f)) < 2.5f), "a far corner of the shadow: " + All());
            Assert.IsTrue(shadow.Any(probe => probe.reason.Contains("in the sun")) && shadow.Any(probe => probe.reason.Contains("in the shadow")),
                "both sides of the shadow's corner: " + All());
            var walls = probes.Where(probe => ProbeRoles.Outdoor(probe) == ProbeRole.Corner || ProbeRoles.Outdoor(probe) == ProbeRole.ObjectCorner).ToList();
            Assert.IsTrue(walls.Any(probe => Flat(probe.position, new Vector3(22f, 0f, 22f)) < 2.5f), "the tower's sunny corner: " + All());
            // No probe in the tower, no two closer than the report's close pairs (0.6 m).
            Assert.IsFalse(probes.Any(probe => probe.position.x > 18f && probe.position.x < 22f && probe.position.z > 18f && probe.position.z < 22f), All());
            for (int i = 0; i < probes.Count; i++)
                for (int j = i + 1; j < probes.Count; j++)
                    Assert.GreaterOrEqual((probes[i].position - probes[j].position).magnitude, .6f, $"{probes[i].position:F2} and {probes[j].position:F2}");
            // The open ground is the blend's: a sparse support, far fewer probes than its cells. The shadow's volume is
            // counted apart: its top, foot and penumbra pairs over the two far corners, a few each.
            int volume = probes.Count(probe => probe.reason.Contains(ProbeStructurePlacement.VolumeMark));
            Assert.AreEqual(outcome.ShadowVolumes, volume, All());
            Assert.Less(probes.Count - volume, 120, All());
            Assert.LessOrEqual(volume, 24, All());
            Assert.Greater(outcome.Fill, 0, "the sunny ground gets its support");
            Assert.IsTrue(outcome.Notes.Any(note => note.StartsWith("Structure placement")) && outcome.Notes.Any(note => note.StartsWith("The last pass")));
        }

        // Sasha, 2026-12-18: "по объёму нужно и в местах контакта и начала тени, потом по пенумбре". A 10 m tower's shadow as a
        // volume: from its far corners on the ground (the tip) probes at the top of the tower's shadow side, at its foot, and
        // pairs along the slanted side over the air's layers, one in the shadow and one in the sun.
        [Test]
        public void TheShadowsVolumeGetsProbesAtItsTopItsFootAndAlongThePenumbra()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = new Vector3(1f, 1f, 0f).normalized, SunAngle = 4f, StructurePlacement = true };
            var scene = Ground(out int ground);
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            var air = ProbeAirField.Build(surface, geometry, null, settings, null, CancellationToken.None);

            var outcome = ProbeStructurePlacement.Place(air, geometry, settings, null, CancellationToken.None);
            var probes = outcome.Candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).ToList();
            var volume = probes.Where(probe => probe.reason.Contains(ProbeStructurePlacement.VolumeMark)).ToList();
            string All() => string.Join("; ", volume.Select(probe => $"{probe.position:F1} {probe.reason}"));

            Assert.AreEqual(volume.Count, outcome.ShadowVolumes, All());
            var tops = volume.Where(probe => probe.reason.Contains(ProbeStructurePlacement.TopWords)).ToList();
            Assert.IsTrue(tops.Any(probe => probe.position.y > 7f && probe.position.x > 15f && probe.position.x < 18f), "the top on the tower's shadow side: " + All());
            Assert.IsTrue(tops.All(probe => ProbeRoles.Outdoor(probe) == ProbeRole.ShadowVertex), All());
            // Both sides of the top survive the selection, which takes no site within the merge distance of a chosen one (Codex P2).
            Assert.IsTrue(tops.Any(probe => probe.reason.EndsWith("in the shadow")) && tops.Any(probe => probe.reason.EndsWith("in the sun")), "the top's pair: " + All());
            // The foot, where the shadow touches what throws it: a probe low by the tower's shadow side at either far edge. Its
            // own site or the outline's vertex at the tower's base, whichever the selection took (the two stand within the
            // merge distance); a foot that is taken stands there, low or high.
            bool AtFoot(ProbeCandidate probe) => probe.position.y < 1f && probe.position.x > 16f && probe.position.x < 18f
                && (Mathf.Abs(probe.position.z - 18f) < 1.5f || Mathf.Abs(probe.position.z - 22f) < 1.5f);
            Assert.IsTrue(probes.Any(AtFoot), "the foot by the tower: " + string.Join("; ", probes.Where(probe => probe.position.x > 14f && probe.position.y < 3f)
                .Select(probe => $"{probe.position:F1} {probe.reason}")));
            Assert.IsTrue(volume.Where(probe => probe.reason.Contains(ProbeStructurePlacement.FootWords)).All(probe => probe.position.x > 16f && probe.position.x < 18f && probe.position.y < settings.HighHeight + 1f), All());
            var penumbra = volume.Where(probe => probe.reason.Contains(ProbeStructurePlacement.PenumbraWords)).ToList();
            Assert.IsTrue(penumbra.Any(probe => probe.reason.EndsWith("in the shadow")) && penumbra.Any(probe => probe.reason.EndsWith("in the sun")),
                "both sides of the slanted side: " + All());
            Assert.IsTrue(penumbra.All(probe => probe.position.y > settings.HighHeight && ProbeRoles.Outdoor(probe) == ProbeRole.ShadowRun), All());
            // Each side's probe stands in its own light: the sun's side sees the sun past the tower, the shadow's does not.
            foreach (var probe in penumbra.Concat(tops))
                Assert.AreEqual(probe.reason.EndsWith("in the sun"), !geometry.Ray(probe.position, settings.SunDirection, 300f, out _), $"{probe.position:F2} {probe.reason}");
            Assert.IsFalse(volume.Any(probe => probe.position.x > 18f && probe.position.x < 22f && probe.position.z > 18f && probe.position.z < 22f), All());
            // Above 3 m over the floor the run stands further apart. The top at the thing's edge is a corner and stays.
            int ShadowRun(ProbeStructurePlacement.Outcome run) => run.Candidates.Count(probe =>
                probe.status == ProbeCandidateStatus.Accepted && probe.reason.Contains(ProbeStructurePlacement.PenumbraWords)
                && probe.reason.EndsWith("in the shadow"));
            int Tops(ProbeStructurePlacement.Outcome run) => run.Candidates.Count(probe =>
                probe.status == ProbeCandidateStatus.Accepted && probe.reason.Contains(ProbeStructurePlacement.TopWords));
            var dense = ProbeStructurePlacement.Place(air, geometry, settings, new ProbeStructurePlacementSettings { ShadowHighSpacing = 4f }, CancellationToken.None);
            var wide = ProbeStructurePlacement.Place(air, geometry, settings, new ProbeStructurePlacementSettings { ShadowHighSpacing = 12f }, CancellationToken.None);
            var raised = ProbeStructurePlacement.Place(air, geometry, settings, new ProbeStructurePlacementSettings { ShadowHigh = 50f, ShadowHighSpacing = 12f }, CancellationToken.None);
            Assert.Greater(ShadowRun(dense), ShadowRun(wide), "above 3 m over the floor the shadow's probes stand further apart");
            Assert.AreEqual(ShadowRun(dense), ShadowRun(raised), "below ShadowHigh the run keeps the penumbra's own spacing");
            Assert.Greater(ShadowRun(wide), 0, "the run above the floor still has a probe");
            Assert.AreEqual(Tops(dense), Tops(wide), "the top at the thing's edge stays");
            Assert.LessOrEqual(ShadowRun(outcome), ShadowRun(dense));

            // Off: the shadow is read on the ground's two layers only.
            var flat = ProbeStructurePlacement.Place(air, geometry, settings, new ProbeStructurePlacementSettings { PenumbraSpacing = 0f }, CancellationToken.None);
            Assert.AreEqual(0, flat.ShadowVolumes);
            Assert.IsFalse(flat.Candidates.Any(candidate => candidate.reason.Contains(ProbeStructurePlacement.VolumeMark)));
        }

        // The referee after the structure: only a heavy error gets probes, one place within its spacing, at the place: an
        // outside place the column's pair (its own height enclosed, Codex P2 on PR 969), a leaking one a probe.
        [Test]
        public void TheRefereeAddsProbesOnlyForHeavyErrors()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out _);
            var surface = Build(scene, settings: settings);
            var air = ProbeAirField.Build(surface, null, null, settings, null, CancellationToken.None);
            var quality = new ProbeQualityReport();
            ProbeReceiver At(float x, float z) => new ProbeReceiver { position = new Vector3(x, 1f, z), zone = ProbeRun.OutdoorZone };
            quality.Problems.Add((At(10f, 10f), false, 0f, -1));
            quality.Problems.Add((At(11f, 10f), false, 0f, -1));
            quality.Problems.Add((At(30f, 30f), true, .2f, 3));
            quality.Problems.Add((At(20f, 30f), true, .8f, 3));
            // A bridge's floor over the outside place: within the spacing across the ground, but another floor (Codex P2).
            quality.Problems.Add((new ProbeReceiver { position = new Vector3(10f, 7f, 12f), zone = ProbeRun.OutdoorZone }, true, .9f, 3));
            quality.Problems.Add((new ProbeReceiver { position = new Vector3(5f, 1f, 30f), zone = ProbeRun.OutdoorZone, name = "Crate" }, false, 0f, -1));
            var candidates = new List<ProbeCandidate>();

            int added = ProbeStructurePlacement.Referee(quality, air, null, settings, null, candidates, ProbeRun.OutdoorZone);

            Assert.AreEqual(4, added, "a pair for the place outside the probes, once for two a metre apart; one for each heavy leak, the bridge's too; not the light one, not an object");
            var pair = candidates.Where(probe => Flat(probe.position, new Vector3(10f, 0f, 10f)) < 1.5f).ToList();
            Assert.AreEqual(2, pair.Count, "the outside place's column: low and high");
            Assert.IsTrue(pair.Min(probe => probe.position.y) < 1f && pair.Max(probe => probe.position.y) > 1f, "the place's own height between them");
            Assert.IsTrue(candidates.Any(probe => Flat(probe.position, new Vector3(20f, 0f, 30f)) < 1f));
            Assert.IsTrue(candidates.Any(probe => Flat(probe.position, new Vector3(10f, 0f, 12f)) < .1f && Mathf.Abs(probe.position.y - 7f) < .1f), "the bridge's place, over the outside one");
            Assert.IsTrue(candidates.All(probe => probe.reason.StartsWith(ProbeStructurePlacement.RefereePrefix) && ProbeRoles.Outdoor(probe) == ProbeRole.Repair));
            StringAssert.Contains("got 4 probes", ProbeStructurePlacement.RefereeNote(quality, added, settings));
        }

        // A room's player place in the whole set's measure, lit through its wall by the open ground's probes: a heavy leak gets
        // a probe at the place, in the room where the open ground's air is excluded; a light leak, an object and a room's place
        // outside the probes (the room's own) get none (Market on Level_Plan, 2026-12-22).
        [Test]
        public void TheRefereeFixesARoomsPlaceTheOpenGroundLightsThroughItsWall()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out _);
            var surface = ProbeOutdoorSurface.Build(scene.Build(), Region, null, null, settings, CancellationToken.None,
                new List<ProbeTurnedBox> { new ProbeTurnedBox(new Vector3(36f, 1.5f, 20f), new Vector3(2f, 3f, 2f)) });
            var air = ProbeAirField.Build(surface, null, null, settings, null, CancellationToken.None);
            var quality = new ProbeQualityReport();
            ProbeReceiver Room(float x, float z) => new ProbeReceiver { position = new Vector3(x, 1.4f, z), zone = "Market/Area_0_0" };
            quality.Problems.Add((Room(20f, 20f), true, .6f, 3));
            quality.Problems.Add((Room(24f, 20f), true, .2f, 3));
            // In an Exclude area: measured, but no probe goes there (Graphify on PR 995).
            quality.Problems.Add((Room(36f, 20f), true, .8f, 3));
            quality.Problems.Add((Room(28f, 20f), false, 0f, -1));
            quality.Problems.Add((new ProbeReceiver { position = new Vector3(32f, 1.4f, 20f), zone = "Market/Area_0_0", name = "Crate" }, true, .9f, 3));
            var candidates = new List<ProbeCandidate>();

            int added = ProbeStructurePlacement.Referee(quality, air, null, settings, null, candidates, ProbeRun.OutdoorZone);

            Assert.AreEqual(1, added, "only the room's heavy leak outside the Exclude area");
            Assert.Less((candidates[0].position - new Vector3(20f, 1.4f, 20f)).magnitude, .01f, "at the place itself, its own height");
            StringAssert.Contains("Market/Area_0_0", candidates[0].reason);
        }

        // Two rooms' heavy places within the referee's spacing: with a wall between them each gets its probe, in one room
        // the worse one's probe stands for both (a flat's small rooms on a real level, 2026-12-23).
        [Test]
        public void TheRefereesProbeBehindAWallCoversNoPlace()
        {
            var settings = new ProbeOutdoorSettings();
            var open = Ground(out _);
            var air = ProbeAirField.Build(Build(open, settings: settings), null, null, settings, null, CancellationToken.None);
            var walled = Ground(out int ground);
            walled.Box(new Vector3(21f, 0f, 15f), new Vector3(21.2f, 3f, 25f), ground);
            ProbeReceiver Room(float x, string zone) => new ProbeReceiver { position = new Vector3(x, 1.4f, 20f), zone = zone };
            var quality = new ProbeQualityReport();
            quality.Problems.Add((Room(20f, "Flat/Room_A"), true, .6f, 3));
            quality.Problems.Add((Room(22.5f, "Flat/Room_B"), true, .4f, 3));

            var apart = new List<ProbeCandidate>();
            ProbeStructurePlacement.Referee(quality, air, walled.Build(), settings, null, apart, ProbeRun.OutdoorZone);
            var together = new List<ProbeCandidate>();
            ProbeStructurePlacement.Referee(quality, air, open.Build(), settings, null, together, ProbeRun.OutdoorZone);

            Assert.AreEqual(2, apart.Count, "a wall between the two places: each its own probe");
            Assert.AreEqual(1, together.Count, "nothing between them: the worse place's probe stands for both");
        }

        // Places none of which is heavy: eight lit by one probe through a wall get one probe among them; four, whose light
        // together is little, and eight with a light of a probe each get none.
        [Test]
        public void ManyPlacesLitALittleByOneProbeGetOneProbe()
        {
            var settings = new ProbeOutdoorSettings();
            var air = ProbeAirField.Build(Build(Ground(out _), settings: settings), null, null, settings, null, CancellationToken.None);
            var quality = new ProbeQualityReport();
            void Place(float x, float z, Vector3 probe)
            {
                var place = new ProbeReceiver { position = new Vector3(x, 1.4f, z), zone = "Market" };
                quality.Problems.Add((place, true, .2f, 3));
                quality.Behind[place] = new List<(Vector3, float)> { (probe, .2f) };
            }
            for (int i = 0; i < 8; i++)
                Place(16f + i * .5f, 20f, new Vector3(18f, 1f, 26f));
            for (int i = 0; i < 4; i++)
                Place(26f + i * .5f, 20f, new Vector3(27f, 1f, 26f));
            for (int i = 0; i < 8; i++)
                Place(16f + i * .5f, 32f, new Vector3(16f + i, 1f, 38f));
            var candidates = new List<ProbeCandidate>();

            int added = ProbeStructurePlacement.LeakGroups(quality, air, null, settings, null, candidates, ProbeRun.OutdoorZone);

            Assert.AreEqual(1, added);
            Assert.AreEqual(1, candidates.Count);
            Assert.That(candidates[0].position.x, Is.InRange(16f, 19.5f), "among the places of the one probe");
            Assert.AreEqual(20f, candidates[0].position.z, .01f);
            var off = new ProbeStructurePlacementSettings { GroupLeak = 0f };
            Assert.AreEqual(0, ProbeStructurePlacement.LeakGroups(quality, air, null, settings, off, new List<ProbeCandidate>(), ProbeRun.OutdoorZone));
        }

        // Five places whose light together is just enough, the one in the middle in an Exclude area: its light still counts and
        // the probe goes to another of them.
        [Test]
        public void AGroupsPlaceWhereNoProbeCanStandStillCounts()
        {
            var settings = new ProbeOutdoorSettings();
            var surface = ProbeOutdoorSurface.Build(Ground(out _).Build(), Region, null, null, settings, CancellationToken.None,
                new List<ProbeTurnedBox> { new ProbeTurnedBox(new Vector3(20f, 1.5f, 20f), new Vector3(.1f, 3f, .1f)) });
            var air = ProbeAirField.Build(surface, null, null, settings, null, CancellationToken.None);
            var quality = new ProbeQualityReport();
            foreach (float x in new[] { 20f, 16.5f, 18f, 22f, 23.5f })
            {
                var place = new ProbeReceiver { position = new Vector3(x, 1.4f, 20f), zone = "Market" };
                quality.Problems.Add((place, true, .21f, 3));
                quality.Behind[place] = new List<(Vector3, float)> { (new Vector3(20f, 1f, 26f), .21f) };
            }
            var candidates = new List<ProbeCandidate>();

            Assert.AreEqual(0, ProbeStructurePlacement.LeakGroups(quality, air, null, settings, null, candidates, ProbeRun.OutdoorZone), "the ends reach four of the five");
            var wide = new ProbeStructurePlacementSettings { RefereeSpacing = 6f };
            Assert.AreEqual(1, ProbeStructurePlacement.LeakGroups(quality, air, null, settings, wide, candidates, ProbeRun.OutdoorZone));
            Assert.AreNotEqual(20f, candidates[0].position.x);
        }

        // A column by a wall, lit from behind it: a probe beside the column, out of its model, on its own side of the wall. One
        // lit a little gets none, and neither does one an earlier column's probe stands beside.
        [Test]
        public void AnObjectLitFromBehindAWallGetsAProbeOnItsOwnSide()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out int ground);
            scene.Box(new Vector3(15f, 0f, 21f), new Vector3(35f, 5f, 21.4f), ground);
            scene.Box(new Vector3(19.8f, 0f, 19.8f), new Vector3(20.2f, 4f, 20.2f), ground);
            var geometry = scene.Build();
            var air = ProbeAirField.Build(Build(scene, settings: settings), null, null, settings, null, CancellationToken.None);
            ProbeReceiver Column(float x) => new ProbeReceiver { position = new Vector3(x, 2f, 20f), name = "Column" };
            var quality = new ProbeQualityReport();
            quality.Problems.Add((Column(20f), true, .9f, 3));
            quality.Problems.Add((Column(21f), true, .5f, 3));
            quality.Problems.Add((Column(30f), true, .2f, 3));
            var candidates = new List<ProbeCandidate>();

            int added = ProbeStructurePlacement.ObjectProbes(quality, air, geometry, new ProbeSourceFilter(_ => false), settings, null, candidates);

            Assert.AreEqual(1, added);
            var probe = candidates[0].position;
            Assert.IsTrue(geometry.IsFree(probe, settings.MinClearance), "out of the column");
            Assert.Less(probe.z, 21f, "on the column's side of the wall");
            Assert.LessOrEqual((probe - new Vector3(20f, 2f, 20f)).magnitude, 1f, "beside it");
            var before = new ProbeQualityReport();
            before.Problems.Add((Column(20f), true, .9f, 3));
            Assert.AreEqual(0, ProbeStructurePlacement.TakeBackHarm(before, new ProbeQualityReport(), candidates, Reads((20f, candidates[0], .8f)), null, null,
                default, candidates, true), "the object's light got better with it");
        }

        // A probe stands at the nearest air already and did not help: the object's own goes to the next free spot.
        [Test]
        public void AnObjectsProbePassesOverASpotThatIsTaken()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out _);
            var geometry = scene.Build();
            var air = ProbeAirField.Build(Build(scene, settings: settings), null, null, settings, null, CancellationToken.None);
            var quality = new ProbeQualityReport();
            quality.Problems.Add((new ProbeReceiver { position = new Vector3(20f, 2f, 20f), name = "Lamp" }, true, .9f, 3));
            var free = new List<ProbeCandidate>();
            Assert.AreEqual(1, ProbeStructurePlacement.ObjectProbes(quality, air, geometry, new ProbeSourceFilter(_ => false), settings, null, free));
            var candidates = new List<ProbeCandidate> { new ProbeCandidate { position = free[0].position, status = ProbeCandidateStatus.Accepted } };

            Assert.AreEqual(1, ProbeStructurePlacement.ObjectProbes(quality, air, geometry, new ProbeSourceFilter(_ => false), settings, null, candidates));
            Assert.Greater((candidates[1].position - candidates[0].position).magnitude, .1f);
        }

        // An object's probe was taken back: the next round tries half a metre or more from the first, not a step beside it.
        [Test]
        public void AnObjectsSecondProbeStandsAwayFromTheOneTakenBack()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out _);
            var geometry = scene.Build();
            var air = ProbeAirField.Build(Build(scene, settings: settings), null, null, settings, null, CancellationToken.None);
            var quality = new ProbeQualityReport();
            quality.Problems.Add((new ProbeReceiver { position = new Vector3(20f, 2f, 20f), name = "Bed" }, true, .4f, 3));
            var candidates = new List<ProbeCandidate>();
            int Put() => ProbeStructurePlacement.ObjectProbes(quality, air, geometry, new ProbeSourceFilter(_ => false), settings, null, candidates);
            Assert.AreEqual(1, Put());
            Assert.AreEqual(1, ProbeStructurePlacement.TakeBackHarm(quality, quality, candidates, Reads(), null, null, default, candidates, true));

            Assert.AreEqual(1, Put());
            Assert.GreaterOrEqual((candidates[1].position - candidates[0].position).magnitude, .499f);
        }

        // An object at the edge of the calculation's volume: its probe stays inside, though the air outside is as free.
        [Test]
        public void AnObjectsProbeStaysInTheCalculationsVolume()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out int ground);
            scene.Box(new Vector3(19f, 0f, 20.5f), new Vector3(19.6f, 4f, 21f), ground);
            var geometry = scene.Build();
            var volume = new List<ProbeTurnedBox> { new ProbeBox(new Vector3(5f, -1f, 5f), new Vector3(20f, 10f, 35f)) };
            var surface = ProbeOutdoorSurface.Build(geometry, Region, null, null, settings, CancellationToken.None, null, volume);
            var air = ProbeAirField.Build(surface, null, null, settings, null, CancellationToken.None);
            var quality = new ProbeQualityReport();
            quality.Problems.Add((new ProbeReceiver { position = new Vector3(19.9f, 2f, 20f), name = "Lamp" }, true, .9f, 3));
            var candidates = new List<ProbeCandidate>();

            Assert.AreEqual(1, ProbeStructurePlacement.ObjectProbes(quality, air, geometry, new ProbeSourceFilter(_ => false), settings, null, candidates));
            Assert.LessOrEqual(candidates[0].position.x, 20f);
        }

        // Two objects that take their light at one point, and a player's place there: each is held against itself in the two
        // measures, so the probe that helped one of them stays whatever the others' light is.
        [Test]
        public void ReceiversOfOnePointAreHeldEachAgainstItself()
        {
            var point = new Vector3(0f, 1.4f, 0f);
            ProbeReceiver Of(string name) => new ProbeReceiver { position = point, name = name };
            var before = new ProbeQualityReport();
            before.Problems.Add((Of("Lamp"), true, .6f, 3));
            before.Problems.Add((Of("Crate"), true, .2f, 3));
            before.Slight[Of(null)] = .09f;
            before.Slight[Of("Box")] = .01f;
            var after = new ProbeQualityReport();
            after.Problems.Add((Of("Lamp"), true, .28f, 3));
            after.Problems.Add((Of("Crate"), true, .15f, 3));
            after.Problems.Add((Of(null), true, .15f, 3));
            var probe = new ProbeCandidate { position = new Vector3(.3f, 1.4f, 0f), found = new Vector3(5f, 1.4f, 0f), status = ProbeCandidateStatus.Accepted };
            after.Behind[after.Problems[2].receiver] = new List<(Vector3, float)> { (probe.position, .15f) };

            int takenBack = ProbeStructurePlacement.TakeBackHarm(before, after, new List<ProbeCandidate> { probe }, Reads((0f, probe, .5f)), null, null,
                default, new[] { probe }, true);

            Assert.AreEqual(0, takenBack, "the lamp .6 to .28; the player's place only .09 to .15");
        }

        // Two objects of one name at one point, on the two sides of a thin wall: the probe put for one lights the other through
        // the wall, more than it helped, and is taken back; neither its point nor its name makes it the other's own.
        [Test]
        public void AnObjectsProbeAnswersForAnotherObjectAtItsPoint()
        {
            var point = new Vector3(0f, 1.4f, 0f);
            ProbeReceiver Of(string key) => new ProbeReceiver { position = point, name = "Crate", key = key };
            var before = new ProbeQualityReport();
            before.Problems.Add((Of("a"), true, .6f, 3));
            before.Problems.Add((Of("b"), true, .2f, 3));
            var after = new ProbeQualityReport();
            after.Problems.Add((Of("a"), true, .3f, 3));
            after.Problems.Add((Of("b"), true, .8f, 3));
            var probe = new ProbeCandidate { position = new Vector3(.3f, 1.4f, 0f), found = point, status = ProbeCandidateStatus.Accepted };
            after.Behind[after.Problems[1].receiver] = new List<(Vector3, float)> { (probe.position, .8f) };

            int takenBack = ProbeStructurePlacement.TakeBackHarm(before, after, new List<ProbeCandidate> { probe }, Reads((0f, probe, .5f)), null, null,
                default, new[] { probe }, true);

            Assert.AreEqual(1, takenBack, "the one .6 to .3, the other .2 to .8");
        }

        // A shore: the water's surface, one-sided, over the low probe of a place that stands over it. The probe goes up over the
        // water, still under the place; a later round leaves the places inside alone and puts no probe where one stands.
        [Test]
        public void TheRefereesLowProbeStandsOverTheWaterNotUnderIt()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out int ground);
            var air = ProbeAirField.Build(Build(scene, settings: settings), null, null, settings, null, CancellationToken.None);
            scene.Quad(new Vector3(-4f, .7f, -4f), new Vector3(-4f, .7f, 44f), new Vector3(44f, .7f, 44f), new Vector3(44f, .7f, -4f), ground);
            var geometry = scene.Build();
            var quality = new ProbeQualityReport();
            quality.Problems.Add((new ProbeReceiver { position = new Vector3(20f, 1f, 20f), zone = ProbeRun.OutdoorZone }, false, 0f, -1));
            quality.Problems.Add((new ProbeReceiver { position = new Vector3(30f, 1f, 20f), zone = ProbeRun.OutdoorZone }, true, .9f, 3));
            var candidates = new List<ProbeCandidate>();

            int added = ProbeStructurePlacement.Referee(quality, air, geometry, settings, null, candidates, ProbeRun.OutdoorZone, default, true);

            Assert.AreEqual(2, added, "low and high for the place outside; the leaking one is not this round's");
            Assert.That(candidates.Min(probe => probe.position.y), Is.InRange(.74f, 1f), "over the water, under the place");
            Assert.Greater(candidates.Max(probe => probe.position.y), 1f);
            Assert.AreEqual(0, ProbeStructurePlacement.Referee(quality, air, geometry, settings, null, candidates, ProbeRun.OutdoorZone, default, true),
                "the same places again: their probes stand there");
        }

        // What the places at these x read of the probes: the others read none of them.
        private static System.Func<Vector3, List<(Vector3 probe, float weight)>> Reads(params (float x, ProbeCandidate probe, float weight)[] read) =>
            place => read.Where(entry => Mathf.Approximately(entry.x, place.x)).Select(entry => (entry.probe.position, entry.weight)).ToList();

        // The referee's probes measured with the set: one that a place beside it, not its own, now takes light from behind a
        // wall from is taken back; the probe put for the place itself and one its blend does not read stay (Area_4_5 on
        // Level_Plan, 2026-12-22).
        [Test]
        public void TheRefereeTakesBackAProbeThatLightsAPlaceBesideIt()
        {
            var settings = new ProbeOutdoorSettings();
            ProbeReceiver Room(float x, string zone) => new ProbeReceiver { position = new Vector3(x, 1.4f, 0f), zone = zone };
            var harmed = Room(0f, "Area_4_5");
            var own = Room(2f, "Area_4_6");
            var before = new ProbeQualityReport();
            before.Problems.Add((harmed, true, .05f, 3));
            before.Problems.Add((own, true, .4f, 3));
            var after = new ProbeQualityReport();
            after.Problems.Add((Room(0f, "Area_4_5"), true, .45f, 3));
            after.Problems.Add((Room(2f, "Area_4_6"), true, .4f, 3));
            ProbeCandidate Probe(float x, float found) => new ProbeCandidate
            {
                position = new Vector3(x, 1.4f, 0f), found = new Vector3(found, 1.4f, 0f), status = ProbeCandidateStatus.Accepted,
            };
            var forNeighbour = Probe(2f, 2f);
            var forItself = Probe(0.2f, 0f);
            var far = Probe(12f, 12f);
            var added = new List<ProbeCandidate> { forNeighbour, forItself, far };
            after.Behind[after.Problems[0].receiver] = new List<(Vector3, float)>
            {
                (forNeighbour.position, .3f), (forItself.position, .1f), (new Vector3(-1f, 1.4f, 0f), .05f),
            };

            int takenBack = ProbeStructurePlacement.TakeBackHarm(before, after, added, Reads(), null, null);

            Assert.AreEqual(1, takenBack, "the neighbour's probe: .3 against it, nothing for it (Area_4_6's place still leaks .4)");
            Assert.AreEqual(ProbeCandidateStatus.Rejected, forNeighbour.status, "put for Area_4_6, lights Area_4_5");
            Assert.AreEqual(ProbeCandidateStatus.Accepted, forItself.status, "put for the harmed place itself");
            Assert.AreEqual(ProbeCandidateStatus.Accepted, far.status, "no vertex of the harmed place's tetrahedron");
            StringAssert.Contains("1 of them taken back", ProbeStructurePlacement.RefereeNote(before, 3, settings, takenBack));
        }

        // A probe put for no place of the measure (a pair through a wall) stays only where a place's light got better with
        // it: one beside which nothing changed is taken back, one a place came inside the probes with stays.
        [Test]
        public void AProbeThatMustHelpIsTakenBackWhereNoPlaceChanged()
        {
            ProbeReceiver At(float x) => new ProbeReceiver { position = new Vector3(x, 1.4f, 0f), zone = ProbeRun.OutdoorZone };
            var before = new ProbeQualityReport();
            before.Problems.Add((At(0f), true, .4f, 3));
            before.Problems.Add((At(20f), true, .4f, 3));
            var after = new ProbeQualityReport();
            after.Problems.Add((At(20f), true, .4f, 3));
            ProbeCandidate Pair(float x) => new ProbeCandidate
            {
                position = new Vector3(x, 1.4f, 0f), found = new Vector3(x, 1.4f, 1f), status = ProbeCandidateStatus.Accepted,
            };
            var helps = Pair(1f);
            var idle = Pair(21f);
            var referee = Pair(40f);
            var added = new List<ProbeCandidate> { helps, idle, referee };

            int takenBack = ProbeStructurePlacement.TakeBackHarm(before, after, added, Reads((0f, helps, .5f), (20f, idle, .5f)), null, null, default, new[] { helps, idle });

            Assert.AreEqual(1, takenBack);
            Assert.AreEqual(ProbeCandidateStatus.Accepted, helps.status, "the place beside it lost its light from behind a wall");
            Assert.AreEqual(ProbeCandidateStatus.Rejected, idle.status, "the place beside it leaks as before");
            Assert.AreEqual(ProbeCandidateStatus.Accepted, referee.status, "a referee's probe is not asked to show its good");
            StringAssert.Contains("2 probe(s) tried", ProbeWallPairs.Note(new[] { helps, idle }));
            StringAssert.Contains("1 stand", ProbeWallPairs.Note(new[] { helps, idle }));
        }

        // Of two pairs beside a place that got better, the one its blend does not read did nothing for it: the referee's own
        // probe there did (CodeRabbit on PR 1029).
        [Test]
        public void APairIsNotCreditedForWhatAnotherProbeDid()
        {
            ProbeReceiver At(float x) => new ProbeReceiver { position = new Vector3(x, 1.4f, 0f), zone = ProbeRun.OutdoorZone };
            ProbeCandidate Probe(float x) => new ProbeCandidate
            {
                position = new Vector3(x, 1.4f, 0f), found = new Vector3(x, 1.4f, 0f), status = ProbeCandidateStatus.Accepted,
            };
            var before = new ProbeQualityReport();
            before.Problems.Add((At(0f), false, 0f, -1));
            var referee = Probe(.2f);
            var read = Probe(1f);
            var near = Probe(-1.2f);

            int takenBack = ProbeStructurePlacement.TakeBackHarm(before, new ProbeQualityReport(), new List<ProbeCandidate> { referee, read, near },
                Reads((0f, referee, .7f), (0f, read, .1f)), null, null, default, new[] { read, near });

            Assert.AreEqual(1, takenBack);
            Assert.AreEqual(ProbeCandidateStatus.Rejected, near.status, "no corner of the place's tetrahedron");
            Assert.AreEqual(ProbeCandidateStatus.Accepted, read.status);
            Assert.AreEqual(ProbeCandidateStatus.Accepted, referee.status);
        }

        // A place under the measure's threshold before is missing from its problems, its light kept as slight: its rise from
        // just under the threshold to just over it is no harm, and the probe beside it stays (Graphify on PR 995).
        [Test]
        public void TheRefereeKeepsAProbeBesideAPlaceThatJustCrossedTheThreshold()
        {
            float threshold = new ProbeLayoutSettings().LeakThreshold;
            ProbeReceiver Room(float x) => new ProbeReceiver { position = new Vector3(x, 1.4f, 0f), zone = "Area_4_5" };
            var before = new ProbeQualityReport();
            before.Problems.Add((Room(2f), true, .4f, 3));
            before.Slight[Room(0f)] = threshold * .9f;
            var after = new ProbeQualityReport();
            after.Problems.Add((Room(0f), true, threshold * 1.5f, 3));
            after.Problems.Add((Room(2f), true, .4f, 3));
            var probe = new ProbeCandidate { position = new Vector3(2f, 1.4f, 0f), found = new Vector3(2f, 1.4f, 0f), status = ProbeCandidateStatus.Accepted };
            after.Behind[after.Problems[0].receiver] = new List<(Vector3, float)> { (probe.position, threshold * 1.5f) };

            int takenBack = ProbeStructurePlacement.TakeBackHarm(before, after, new List<ProbeCandidate> { probe }, Reads(), null, null);

            Assert.AreEqual(0, takenBack);
            Assert.AreEqual(ProbeCandidateStatus.Accepted, probe.status);
        }

        // Places with no light from behind a wall before, each lit a little by a probe put for another: together they weigh
        // more than its good, unless the place it was put for was far worse than any of them is now (a broken window at .79 of
        // its light, ten places of the room behind it at .17 each: the window was plain to see, they are not).
        [TestCase(.45f, 1)]
        [TestCase(.79f, 0)]
        public void TheRefereeCountsAPlacesWholeRiseFromNoLight(float was, int takenBackCount)
        {
            ProbeReceiver At(float x) => new ProbeReceiver { position = new Vector3(x, 1.4f, 0f), zone = "Area_4_6" };
            var before = new ProbeQualityReport();
            before.Problems.Add((At(0f), true, was, 3));
            var after = new ProbeQualityReport();
            after.Slight[At(0f)] = .07f;
            var probe = new ProbeCandidate { position = new Vector3(0f, 1.4f, .3f), found = new Vector3(0f, 1.4f, 0f), status = ProbeCandidateStatus.Accepted };
            for (int i = 1; i <= 10; i++)
            {
                var place = At(i);
                after.Problems.Add((place, true, .17f, 3));
                after.Behind[place] = new List<(Vector3, float)> { (probe.position, .17f) };
            }

            int takenBack = ProbeStructurePlacement.TakeBackHarm(before, after, new List<ProbeCandidate> { probe }, Reads((0f, probe, 1f)), null, null);

            Assert.AreEqual(takenBackCount, takenBack);
        }

        // A pair through a wall takes a little off three places and lights a fourth through a door past the heavy leak: the
        // fourth outweighs them, though the light moved is less (the entrance of a real level, .22 to .44 against .27 in all).
        [Test]
        public void TheRefereeWeighsAPlaceMadeHeavyOverPlacesLitALittle()
        {
            ProbeReceiver At(float x) => new ProbeReceiver { position = new Vector3(x, 1.4f, 0f), zone = "Area_0_4" };
            var before = new ProbeQualityReport();
            var after = new ProbeQualityReport();
            foreach (float x in new[] { 1f, 2f, 3f })
            {
                before.Problems.Add((At(x), true, .14f, 3));
                after.Slight[At(x)] = .05f;
            }
            before.Problems.Add((At(0f), true, .22f, 3));
            after.Problems.Add((At(0f), true, .44f, 3));
            var pair = new ProbeCandidate { position = new Vector3(2f, 1.4f, 1f), found = new Vector3(2f, 1.4f, 2f), status = ProbeCandidateStatus.Accepted };
            after.Behind[after.Problems[0].receiver] = new List<(Vector3, float)> { (pair.position, .44f) };

            int takenBack = ProbeStructurePlacement.TakeBackHarm(before, after, new List<ProbeCandidate> { pair },
                Reads((1f, pair, .5f), (2f, pair, .5f), (3f, pair, .5f)), null, null, default, new[] { pair });

            Assert.AreEqual(1, takenBack);
        }

        // A place brought inside the probes counts for what it gained: lit there mostly from behind a wall, it is hardly
        // better than outside, and the place the probe lit through a wall outweighs it.
        [TestCase(.8f, 1)]
        [TestCase(.05f, 0)]
        public void APlaceBroughtInsideCountsForWhatItGained(float leak, int takenBackCount)
        {
            ProbeReceiver At(float x) => new ProbeReceiver { position = new Vector3(x, 1.4f, 0f), zone = ProbeRun.OutdoorZone };
            var before = new ProbeQualityReport();
            before.Problems.Add((At(0f), false, 0f, -1));
            var after = new ProbeQualityReport();
            after.Problems.Add((At(1f), true, .65f, 3));
            if (leak > .1f)
                after.Problems.Add((At(0f), true, leak, 3));
            else
                after.Slight[At(0f)] = leak;
            var probe = new ProbeCandidate { position = new Vector3(0f, 1.4f, .3f), found = new Vector3(0f, 1.4f, 0f), status = ProbeCandidateStatus.Accepted };
            after.Behind[after.Problems[0].receiver] = new List<(Vector3, float)> { (probe.position, .65f) };

            Assert.AreEqual(takenBackCount, ProbeStructurePlacement.TakeBackHarm(before, after, new List<ProbeCandidate> { probe }, Reads((0f, probe, .9f)), null, null));
        }

        // A place brought inside the probes is better than outside, however it is lit there: no harm for the probe it reads
        // through a wall.
        [Test]
        public void APlaceBroughtInsideBlamesNoProbe()
        {
            ProbeReceiver At() => new ProbeReceiver { position = new Vector3(0f, 1.4f, 0f), zone = ProbeRun.OutdoorZone };
            var before = new ProbeQualityReport();
            before.Problems.Add((At(), false, 0f, -1));
            var after = new ProbeQualityReport();
            after.Problems.Add((At(), true, .6f, 3));
            var probe = new ProbeCandidate { position = new Vector3(3f, 1.4f, 0f), found = new Vector3(4f, 1.4f, 0f), status = ProbeCandidateStatus.Accepted };
            after.Behind[after.Problems[0].receiver] = new List<(Vector3, float)> { (probe.position, .6f) };

            Assert.AreEqual(0, ProbeStructurePlacement.TakeBackHarm(before, after, new List<ProbeCandidate> { probe }, Reads(), null, null));
        }

        // A probe tried at a place and taken back is not put there again by a later round over the same place.
        [Test]
        public void ALaterRoundDoesNotTryAProbeThatWasTakenBack()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out _);
            var air = ProbeAirField.Build(Build(scene, settings: settings), null, null, settings, null, CancellationToken.None);
            var place = new ProbeReceiver { position = new Vector3(20f, 1f, 20f), zone = ProbeRun.OutdoorZone };
            var quality = new ProbeQualityReport();
            quality.Problems.Add((place, true, .4f, 3));
            var candidates = new List<ProbeCandidate>();
            Assert.AreEqual(1, ProbeStructurePlacement.Referee(quality, air, null, settings, null, candidates, ProbeRun.OutdoorZone));
            // Moved off a collider in between.
            candidates[0].position += new Vector3(.4f, 0f, 0f);
            Assert.AreEqual(1, ProbeStructurePlacement.TakeBackHarm(quality, quality, candidates, Reads(), null, null, default, candidates));

            Assert.AreEqual(0, ProbeStructurePlacement.Referee(quality, air, null, settings, null, candidates, ProbeRun.OutdoorZone));

            // An object's at the same point says nothing of the player's place.
            candidates[0].objectName = "Lamp";
            Assert.AreEqual(1, ProbeStructurePlacement.Referee(quality, air, null, settings, null, candidates, ProbeRun.OutdoorZone));
        }

        // A new probe turns the tetrahedra around it: a place beside it that got worse through a wall, from another probe of
        // its new tetrahedron, does not blame the referee's probe that only stands near (the Level_Plan street, 2026-12-22).
        [Test]
        public void TheRefereeKeepsAProbeThePlaceBesideItDoesNotReadThroughAWall()
        {
            ProbeReceiver At(float x) => new ProbeReceiver { position = new Vector3(x, 1.4f, 0f), zone = ProbeRun.OutdoorZone };
            var before = new ProbeQualityReport();
            before.Problems.Add((At(4f), true, .5f, 3));
            var after = new ProbeQualityReport();
            after.Problems.Add((At(0f), true, .45f, 3));
            var probe = new ProbeCandidate { position = new Vector3(2f, 1.4f, 0f), found = new Vector3(4f, 1.4f, 0f), status = ProbeCandidateStatus.Accepted };
            after.Behind[after.Problems[0].receiver] = new List<(Vector3, float)> { (new Vector3(-2f, 1.4f, 0f), .45f) };

            int takenBack = ProbeStructurePlacement.TakeBackHarm(before, after, new List<ProbeCandidate> { probe }, Reads(), null, null);

            Assert.AreEqual(0, takenBack);
            Assert.AreEqual(ProbeCandidateStatus.Accepted, probe.status);
        }

        // A referee's probe weighed by the light it moves, not by the places it touches: it takes a large leak off its own
        // place and lights three places beside it a little through a wall, and stays.
        [Test]
        public void TheRefereeWeighsAProbeByTheLightItMoves()
        {
            ProbeReceiver At(float x) => new ProbeReceiver { position = new Vector3(x, 1.4f, 0f), zone = ProbeRun.OutdoorZone };
            var before = new ProbeQualityReport();
            before.Problems.Add((At(0f), true, .67f, 3));
            var after = new ProbeQualityReport();
            var probe = new ProbeCandidate { position = new Vector3(0f, 1.4f, 0f), found = new Vector3(0f, 1.4f, 0f), status = ProbeCandidateStatus.Accepted };
            foreach (float x in new[] { 1f, 2f, 3f })
            {
                after.Problems.Add((At(x), true, .25f, 3));
                after.Behind[after.Problems[after.Problems.Count - 1].receiver] = new List<(Vector3, float)> { (probe.position, .15f) };
            }

            int takenBack = ProbeStructurePlacement.TakeBackHarm(before, after, new List<ProbeCandidate> { probe }, Reads((0f, probe, 1f)), null, null);

            Assert.AreEqual(0, takenBack, "three places .15 each against it (.45), its own place .67 to under .1 for it (.57)");
            Assert.AreEqual(ProbeCandidateStatus.Accepted, probe.status);
        }

        // A referee's probe that lights one place through a wall but brings two places inside the probes stays: it does more
        // good than harm (the street's places it keeps from a room's light, Level_Plan 2026-12-22).
        [Test]
        public void TheRefereeKeepsAProbeThatHelpsMoreThanItHarms()
        {
            ProbeReceiver At(float x) => new ProbeReceiver { position = new Vector3(x, 1.4f, 0f), zone = ProbeRun.OutdoorZone };
            var before = new ProbeQualityReport();
            before.Problems.Add((At(0f), true, .05f, 3));
            before.Problems.Add((At(1f), false, 0f, -1));
            before.Problems.Add((At(3f), false, 0f, -1));
            var after = new ProbeQualityReport();
            after.Problems.Add((At(0f), true, .45f, 3));
            var probe = new ProbeCandidate { position = new Vector3(2f, 1.4f, 0f), found = new Vector3(1f, 1.4f, 0f), status = ProbeCandidateStatus.Accepted };
            after.Behind[after.Problems[0].receiver] = new List<(Vector3, float)> { (probe.position, .4f) };

            int takenBack = ProbeStructurePlacement.TakeBackHarm(before, after, new List<ProbeCandidate> { probe }, Reads((1f, probe, .8f), (3f, probe, .8f)), null, null);

            Assert.AreEqual(0, takenBack);
            Assert.AreEqual(ProbeCandidateStatus.Accepted, probe.status);
        }

        // Sasha's picture (2026-12-17): a van on the open ground has probes at the corners of its box. A prop is no wall, so
        // the walls' corners never read it; its box in its own axes gives the four, parked aslant or not.
        [Test]
        public void AnObjectOnTheOpenGroundHasItsCorners()
        {
            var settings = new ProbeOutdoorSettings { ObjectCorners = true };
            var scene = Ground(out _);
            var surface = Build(scene, settings: settings);
            var turn = Quaternion.Euler(0f, 30f, 0f);
            var centre = new Vector3(20f, 1.1f, 20f);
            var extents = new Vector3(1f, 1.1f, 2.5f);
            ProbeGeometrySource Thing(string name, Vector3 half) => new ProbeGeometrySource
            {
                path = name, group = name, kind = ProbeGeometryClass.Furniture, groupCenter = centre, groupRotation = turn, groupExtents = half,
            };
            var van = Thing("Props/Van_A", extents);

            var corners = ProbeObjectCorners.Corners(surface, null, new[] { van, van }, settings, null, new HashSet<int>(), CancellationToken.None);
            Assert.AreEqual(4, corners.Count, "one object, filed twice (two submeshes)");
            var columns = surface.ColumnOfSpans();
            for (int k = 0; k < 4; k++)
            {
                var corner = centre + turn * new Vector3(k == 0 || k == 3 ? -extents.x : extents.x, 0f, k < 2 ? -extents.z : extents.z);
                Assert.IsTrue(corners.Any(place => Flat(surface.ColumnCenter(columns[place.span]), corner) < 2f), "the corner at " + corner.ToString("F1"));
            }
            Assert.IsTrue(corners.All(place => place.reason.StartsWith(ProbeObjectCorners.Prefix) && place.reason.EndsWith("Van_A")));
            Assert.AreEqual(ProbeRole.ObjectCorner, ProbeRoles.Outdoor(corners[0].reason));
            Assert.IsTrue(ProbeOutdoorPlacement.ForTheLightsChange(new ProbeCandidate { reason = corners[0].reason }), "the clean-up by the places' measure leaves it");
            Assert.IsFalse(ProbeOutdoorPlacement.Pinned(new ProbeCandidate { reason = corners[0].reason }), "it gives way to a wall's corner by its weight");

            // A post, a low kerb, a fence the length of a street, a thing that moves, a wall: none is an object with corners.
            var post = Thing("Props/Post", new Vector3(.2f, 2f, .2f));
            var kerb = Thing("Props/Kerb", new Vector3(1f, .2f, 3f));
            var fence = Thing("Props/Fence", new Vector3(1f, 1f, 9f));
            var cart = Thing("Props/Cart", extents);
            cart.moves = true;
            var shell = Thing("Shell/Kiosk", extents);
            var others = new[] { post, kerb, fence, cart, shell };
            Assert.AreEqual(0, ProbeObjectCorners.Corners(surface, null, others, settings, index => index == 4, new HashSet<int>(), CancellationToken.None).Count);
        }

        // Level_Plan's FairStall (2026-12-17): a stall whose calculation put no probe, with a shutter's centre probe in it.
        // That probe kept the stall's places the room's, and nobody put probes inside.
        [Test]
        public void AMovingObjectsCentreIsNoProbeOfTheRoomsCalculation()
        {
            var centre = new Vector3(2f, 1.2f, 3f);
            var kept = new Vector3(8f, 1f, 3f);
            var corner = new Vector3(4f, .5f, 4f);
            var own = ProbeRun.RoomsOwnProbes(new[] { centre, corner, kept },
                new ProbeOutdoorOptimizer.SpatialSet(new[] { centre }, .01f), new ProbeOutdoorOptimizer.SpatialSet(new[] { kept }, .01f));
            CollectionAssert.AreEqual(new[] { corner }, own);
        }

        // Sasha's picture (2026-12-17): probes at the vertices of a shadow's outline, nothing made a corner between them.
        // With the sun off the grid's axes the shadow's sides run aslant over the columns: the steps of a slanting side are
        // no corners (on Level_Plan 775 of 971 probes at the shadow's edge were "corners").
        [Test]
        public void ASlantingShadowHasCornersOnlyAtTheVerticesOfItsOutline()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = new Vector3(1f, 1f, .5f).normalized, EdgeSpacing = 0f, ShadowEdgeSpacing = 6f };
            var scene = Ground(out int ground);
            // A tower 10 m tall over x, z 24..28: at a body's height its shadow runs 9.5 m to the south-west, a six-sided outline.
            scene.Box(new Vector3(24f, 0f, 24f), new Vector3(28f, 10f, 28f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            Assert.IsTrue(surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None));
            var crossings = ProbeShadowEdges.Crossings(surface, surface.ColumnOfSpans(), settings, CancellationToken.None);

            var corners = crossings.Where(crossing => crossing.Corner).ToList();
            Assert.Greater(crossings.Count, 40, "the outline's crossings");
            Assert.GreaterOrEqual(corners.Count, 3, "the far end of the shadow has its vertices");
            Assert.LessOrEqual(corners.Count, 8, "corners: " + string.Join("; ", corners.Select(corner => corner.edge.ToString("F1"))));
            // The far side of the shadow, the tower's top edges thrown on the ground: its two ends are vertices.
            Assert.IsTrue(corners.Any(corner => corner.edge.x < 18f && corner.edge.z < 22f), "the far vertex");
        }

        // Two walls' shadows with a strip of sun a metre wide between them (Codex, PR 964): the crossings of the two edges
        // stand in neighbouring columns and look apart. Each edge is its own chain: the strip's length has no corners.
        [Test]
        public void TwoShadowsAcrossANarrowStripOfSunKeepTheirOwnOutlines()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = new Vector3(0f, 1f, 0f), EdgeSpacing = 0f, ShadowEdgeSpacing = 6f, MinCoverArea = 1000f };
            var scene = Ground(out int ground);
            // Two slabs 5 m up, 6 m wide and 24 m long, a metre apart: the sun overhead leaves a strip x 19.75..20.75 between their shadows (the columns at 20 and 20.5).
            scene.Box(new Vector3(13.75f, 5f, 8f), new Vector3(19.75f, 5.2f, 32f), ground);
            scene.Box(new Vector3(20.75f, 5f, 8f), new Vector3(26.75f, 5.2f, 32f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            Assert.IsTrue(surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None));
            var strip = ProbeShadowEdges.Crossings(surface, surface.ColumnOfSpans(), settings, CancellationToken.None)
                .Where(crossing => crossing.edge.x > 19f && crossing.edge.x < 21f && crossing.edge.z > 12f && crossing.edge.z < 28f).ToList();
            Assert.IsTrue(strip.Any(crossing => crossing.normal.x < 0f) && strip.Any(crossing => crossing.normal.x > 0f), "both shadows' edges along the strip");
            Assert.IsFalse(strip.Any(crossing => crossing.Corner), "corners along the strip: " + string.Join("; ", strip.Where(crossing => crossing.Corner).Select(crossing => crossing.edge.ToString("F1"))));
        }

        // Sasha (2026-12-17): "мягкость учитывается? пенумбра?" Bakery's shadow spread 0.035 is a sun 4 degrees wide: 40 m
        // from the roof that throws it the shadow's edge is a penumbra about 4 m wide over the ground, and a probe 0.75 m
        // off the edge holds half a shadow. Each side's probe stands past the penumbra: in the full sun, or with all of the
        // sun's disc hidden.
        [Test]
        public void UnderASunWithASizeTheEdgesProbesStandPastThePenumbra()
        {
            var towards = new Vector3(1f, 1f, 0f).normalized;
            var settings = new ProbeOutdoorSettings { SunDirection = towards, SunAngle = 4f, EdgeSpacing = 0f, ShadowEdgeSpacing = 4f };
            var scene = Ground(out int ground);
            // A tower 30 m tall east of the region: the end of its shadow lies about x 21 across the region.
            scene.Box(new Vector3(50f, 0f, 10f), new Vector3(54f, 30f, 30f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            Assert.IsTrue(surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None));
            var probes = ProbeOutdoorPlacement.Place(surface, geometry, settings, CancellationToken.None, out _);

            var end = probes.Where(probe => probe.reason.StartsWith(ProbeOutdoorPlacement.SunEdgePrefix) && probe.position.z > 14f && probe.position.z < 26f
                && probe.position.x < 28f).ToList();
            Assert.IsTrue(end.Any(probe => probe.reason.Contains("in the sun")) && end.Any(probe => probe.reason.Contains("in the shadow")), "both sides of the shadow's end");
            var disc = ProbeOutdoorSurface.SunRays(towards, settings.SunAngle);
            foreach (var probe in end)
            {
                bool shaded = probe.reason.Contains("in the shadow");
                int stopped = disc.Count(ray => geometry.Ray(probe.position, ray, 300f, out _));
                Assert.AreEqual(shaded ? disc.Length : 0, stopped, probe.reason + " at " + probe.position.ToString("F2") + ": in the penumbra");
            }
            // With no reach for the penumbra the probes stand by the edge as under a sun with no size.
            settings.ShadowPenumbraReach = 0f;
            var hard = ProbeOutdoorPlacement.Place(surface, geometry, settings, CancellationToken.None, out _)
                .Where(probe => probe.reason.StartsWith(ProbeOutdoorPlacement.SunEdgePrefix) && probe.position.z > 14f && probe.position.z < 26f && probe.position.x < 28f).ToList();
            Assert.IsTrue(hard.Any(probe => disc.Count(ray => geometry.Ray(probe.position, ray, 300f, out _)) % disc.Length != 0), "by the edge: within the penumbra");
        }

        // A tall thing's shadow lower down is the same shadow: its edge gets no second row of probes.
        [Test]
        public void ATallThingsShadowIsNoLowShadowBesides()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = new Vector3(1f, 1f, 0f).normalized, ShadowEdgeSpacing = 6f };
            var scene = Ground(out int ground);
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 10f, 22f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            Assert.IsTrue(surface.Spans.Any(span => span.shaded));
            Assert.IsTrue(surface.Spans.Where(span => span.shaded).All(span => span.shadedLow), "in the shadow lower down too");
            Assert.IsFalse(ProbeShadowEdges.Crossings(surface, surface.ColumnOfSpans(), settings, CancellationToken.None).Any(crossing => crossing.low));
        }

        // A low wall's shadow that runs out from a tower's keeps the crossings of its own edge.
        [Test]
        public void ALowShadowRunningOutFromATallOneKeepsItsEdge()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = new Vector3(1f, .5f, 0f).normalized, ClimbHeight = 0f, ShadowEdgeSpacing = 6f };
            var scene = Ground(out int ground);
            // The sun 27° up. The tower, 6 m tall: its shadow at a body's height x 9..18, lower down x 7..18, z 18..22. The
            // wall, 1.4 m tall, runs out of it to the south: no shadow at a body's height, x 12.2..14 lower down.
            scene.Box(new Vector3(18f, 0f, 18f), new Vector3(22f, 6f, 22f), ground);
            scene.Box(new Vector3(14f, 0f, 10f), new Vector3(14.5f, 1.4f, 18f), ground);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            var low = ProbeShadowEdges.Crossings(surface, surface.ColumnOfSpans(), settings, CancellationToken.None).Where(crossing => crossing.low).ToList();
            Assert.IsTrue(low.Any(crossing => crossing.edge.z < 15f && crossing.edge.x > 11f && crossing.edge.x < 14.5f), "along the wall's own shadow");
            Assert.IsFalse(low.Any(crossing => crossing.edge.z > 19f && crossing.edge.z < 21f), "none along the tower's");
        }

        // A budget smaller than the sparse start: the start is cut to it, the open ground's probes first, and nothing is added.
        [Test]
        public void TheBudgetHoldsAgainstTheStartToo()
        {
            var settings = new ProbeOutdoorSettings { MaxProbes = 10, Envelope = false };
            var scene = Ground(out _);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            var start = settings.Copy();
            start.EdgeSpacing = 0f;
            var candidates = ProbeOutdoorPlacement.Place(surface, geometry, start, CancellationToken.None, out _);
            Assume.That(candidates.Count(candidate => candidate.status == ProbeCandidateStatus.Accepted), Is.GreaterThan(10));
            var optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None);
            foreach (string _ in optimizer.Run(candidates)) { }
            Assert.LessOrEqual(candidates.Count(candidate => candidate.status == ProbeCandidateStatus.Accepted), 10);
            Assert.Greater(optimizer.OverBudget, 0);
        }

        // The shell over the level's bounds: a point high over the ground, where nothing but a jump or debris goes, is inside
        // the probes; the shell is neither pruned nor cut by a budget.
        [Test]
        public void TheEnvelopeHoldsTheLevelsVolume()
        {
            var settings = new ProbeOutdoorSettings { MaxRounds = 1, EnvelopeSpacing = 10f, EnvelopeFarSpacing = 30f };
            var scene = Ground(out _);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            var candidates = ProbeOutdoorPlacement.Place(surface, geometry, settings, CancellationToken.None, out _);
            var optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None);
            foreach (string _ in optimizer.Run(candidates)) { }

            var shell = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.reason.StartsWith(ProbeOutdoorOptimizer.EnvelopeReason)).ToList();
            Assert.AreEqual(optimizer.EnvelopeProbes, shell.Count);
            Assert.IsTrue(shell.Any(probe => probe.position.y > settings.HighHeight + settings.EnvelopeMargin - .1f), "over the highest place");
            var all = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).Select(candidate => candidate.position).ToArray();
            UnityEditor.Lightmapping.Tetrahedralize(all, out var indices, out var positions);
            var high = new Vector3(20f, settings.HighHeight + 2f, 20f);
            bool inside = false;
            for (int t = 0; t + 3 < indices.Length && !inside; t += 4)
                inside = ProbeLayout.Barycentric(new[] { positions[indices[t]], positions[indices[t + 1]], positions[indices[t + 2]], positions[indices[t + 3]] }, high, out _);
            Assert.IsTrue(inside, "a point over the player's head is inside the probes");

            // No two points of one layer of the shell closer than its spacing near the places.
            var tops = shell.Where(probe => probe.position.y > settings.HighHeight).Select(probe => probe.position).ToList();
            Assert.IsTrue(tops.All(a => tops.All(b => a == b || (a - b).magnitude >= settings.EnvelopeSpacing - .01f)));
        }

        [Test]
        public void AVolumeCapsTheEnvelopeAboveFlatGround()
        {
            var settings = new ProbeOutdoorSettings { MaxRounds = 1, Prune = false, MergeDistance = 0f, SunGapRounds = 0 };
            var scene = Ground(out _);
            var geometry = scene.Build();
            var volume = new ProbeBox(Region.min, new Vector3(40f, 3f, 40f));
            var volumeBounds = new Bounds((volume.min + volume.max) * .5f, volume.max - volume.min);
            var surface = ProbeOutdoorSurface.Build(geometry, volume, null, null, settings, CancellationToken.None,
                volume: new ProbeTurnedBox[] { volume });
            surface.MarkCover(geometry, settings, CancellationToken.None);
            var candidates = ProbeOutdoorPlacement.Place(surface, geometry, settings, CancellationToken.None, out _);
            var optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None);

            foreach (string _ in optimizer.Run(candidates)) { }

            var accepted = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).ToList();
            Assert.IsNotEmpty(accepted, "The cap still contains the ground's normal probe pairs");
            Assert.IsTrue(accepted.All(candidate => volumeBounds.Contains(candidate.position)), "Includes the envelope and the optimizer's additions");
            Assert.IsFalse(accepted.Any(candidate => candidate.position.y > 3f), "The default shell would stand at HighHeight + EnvelopeMargin = 6.5 m");
        }

        [Test]
        public void AVolumeBoundsInitialPairsWithoutRenderGeometry()
        {
            var settings = new ProbeOutdoorSettings();
            var volume = new ProbeBox(Region.min, new Vector3(40f, 1.5f, 40f));
            var volumeBounds = new Bounds((volume.min + volume.max) * .5f, volume.max - volume.min);
            var surface = ProbeOutdoorSurface.Build(Ground(out _).Build(), volume, null, null, settings, CancellationToken.None,
                volume: new ProbeTurnedBox[] { volume });
            surface.MarkCover(null, settings, CancellationToken.None);

            var candidates = ProbeOutdoorPlacement.Place(surface, null, settings, CancellationToken.None, out _);

            Assert.IsTrue(candidates.Any(candidate => candidate.status == ProbeCandidateStatus.Accepted), "Low probes still fit");
            Assert.IsTrue(candidates.Any(candidate => candidate.purpose == ProbeCandidatePurpose.OutdoorHigh && candidate.status == ProbeCandidateStatus.Rejected));
            Assert.IsTrue(candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).All(candidate => volumeBounds.Contains(candidate.position)));
        }

        [Test]
        public void ColliderClearanceCannotMoveAnEnvelopeProbeOutOfVolume()
        {
            var settings = new ProbeOutdoorSettings();
            var geometry = Ground(out _).Build();
            var volume = new ProbeBox(Region.min, new Vector3(40f, 3f, 40f));
            var bounded = ProbeOutdoorSurface.Build(geometry, volume, null, null, settings, CancellationToken.None, volume: new ProbeTurnedBox[] { volume });
            var unrestricted = ProbeOutdoorSurface.Build(geometry, volume, null, null, settings, CancellationToken.None);
            foreach (var surface in new[] { unrestricted, bounded })
            {
                var candidate = new ProbeCandidate
                {
                    position = new Vector3(20f, 2.95f, 20f), status = ProbeCandidateStatus.Accepted,
                    purpose = ProbeCandidatePurpose.OutdoorHigh, reason = ProbeOutdoorOptimizer.EnvelopeReason,
                };
                var optimizer = new ProbeOutdoorOptimizer(surface, null, null, settings, null, null, CancellationToken.None)
                {
                    Solid = point => point.y <= 3f,
                };
                foreach (string _ in optimizer.Clear(new List<ProbeCandidate> { candidate })) { }
                if (surface == bounded)
                {
                    Assert.AreEqual(ProbeCandidateStatus.Rejected, candidate.status, "Every free destination is above the Volume cap");
                    Assert.AreEqual(1, optimizer.ClearedOut);
                }
                else
                {
                    Assert.AreEqual(ProbeCandidateStatus.Accepted, candidate.status);
                    Assert.Greater(candidate.position.y, 3f, "Positive control: no Volume permits the upward move");
                }
            }
        }

        // An object lit by the probes off the NavMesh (a sign high on a pole, past the ground): the check puts a probe by it.
        [Test]
        public void AnObjectLitByTheProbesOffTheNavMeshGetsAProbeByIt()
        {
            var settings = new ProbeOutdoorSettings { Envelope = false, MaxRounds = 4 };
            var scene = Ground(out _);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            var candidates = ProbeOutdoorPlacement.Place(surface, geometry, settings, CancellationToken.None, out _);
            var sign = new Vector3(20f, 9f, 20f);
            var optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None,
                new[] { new ProbeReceiver { position = sign, name = "Sign_Test" } });
            foreach (string _ in optimizer.Run(candidates)) { }
            Assert.AreEqual(1, optimizer.Users);
            Assert.AreEqual(1, optimizer.UsersOutsideFirst, "9 m up, over the probes");
            Assert.AreEqual(0, optimizer.UsersOutside, "inside after the check");
            Assert.IsTrue(candidates.Any(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.reason.Contains("Sign_Test was outside the probes")));
            Assert.AreEqual(optimizer.Places.Count - 1, optimizer.Curve[optimizer.Curve.Count - 1].Places, "the ground's counts leave it out");
            Assert.AreEqual(0, optimizer.Curve[optimizer.Curve.Count - 1].UsersOutside);

            // A sign far up does not lift the whole shell: its top is taken from the ground's places.
            var shelled = ProbeOutdoorPlacement.Place(surface, geometry, settings, CancellationToken.None, out _);
            var withShell = settings.Copy();
            withShell.Envelope = true;
            var high = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, withShell, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None,
                new[] { new ProbeReceiver { position = new Vector3(20f, 40f, 20f), name = "Mast_Test" } });
            foreach (string _ in high.Run(shelled)) { }
            Assert.IsTrue(shelled.Where(candidate => candidate.reason.StartsWith(ProbeOutdoorOptimizer.EnvelopeReason)).All(candidate => candidate.position.y < 10f));

            // A model parked far under the level is not the player's: left out, no probe goes down to it.
            var parked = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None,
                new[] { new ProbeReceiver { position = new Vector3(20f, -150f, 20f), name = "Parked_Test" } });
            parked.ReadPlaces();
            Assert.AreEqual(0, parked.Users);
            Assert.AreEqual(1, parked.UsersLeftOut.Count);
        }

        // The shell's bottom is laid at the level's lowest place; where the ground at a side stands higher, that point is in the
        // ground. It rises to the first free height instead of being left out, which left the places by that side outside the
        // probes (Level_Plan's north-east edge).
        [Test]
        public void AShellPointInTheGroundRisesOverIt()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int source = scene.Source("", true, "Ground", 48f, .1f);
            scene.Box(new Vector3(0f, -6f, 0f), new Vector3(10f, 2f, 10f), source);
            var settings = new ProbeOutdoorSettings();
            var optimizer = new ProbeOutdoorOptimizer(null, scene.Build(), scene.Sources, settings, null, null, CancellationToken.None);
            var grid = new[]
            {
                (point: new Vector3(5f, -4.5f, 5f), corner: true, distance: 0f),
                (point: new Vector3(20f, -4.5f, 20f), corner: true, distance: 0f),
            };

            var shell = optimizer.SelectEnvelope(grid, -4.5f, new List<ProbeCandidate>(), 10f);
            Assert.AreEqual(2, shell.Count);
            Assert.That(shell[0].position.y, Is.InRange(2f + settings.MinClearance, 2f + settings.MinClearance + ProbeOutdoorOptimizer.EnvelopeLiftStep), "over the raised ground");
            Assert.AreEqual(-4.5f, shell[1].position.y, 1e-4f, "free where it was laid");
            StringAssert.Contains("low at its side", shell[0].reason);

            Assert.AreEqual(1, optimizer.SelectEnvelope(grid, -4.5f, new List<ProbeCandidate>()).Count, "with no top given, a point in the ground is left out");
        }

        [Test]
        public void EnvelopeCannotLeaveTheExplicitVolume()
        {
            var scene = Ground(out _);
            var settings = new ProbeOutdoorSettings();
            var volume = new[] { new ProbeBox(new Vector3(0f, -1f, 0f), new Vector3(10f, 3f, 10f)),
                new ProbeBox(new Vector3(20f, -1f, 0f), new Vector3(30f, 3f, 10f)) };
            var surface = ProbeOutdoorSurface.Build(scene.Build(), Region, null, null, settings, CancellationToken.None, volume: volume.Select(box => (ProbeTurnedBox)box).ToList());
            var optimizer = new ProbeOutdoorOptimizer(surface, null, scene.Sources, settings, null, null, CancellationToken.None);
            var inside = new Vector3(5f, 2f, 5f);
            var otherBox = new Vector3(25f, 2f, 5f);
            var grid = new[]
            {
                (point: inside, corner: true, distance: 0f),
                (point: otherBox, corner: true, distance: 0f),
                (point: new Vector3(5f, 5f, 5f), corner: true, distance: 0f),
                (point: new Vector3(15f, 2f, 5f), corner: true, distance: 0f),
                (point: new Vector3(-1f, 2f, 5f), corner: true, distance: 0f),
            };
            CollectionAssert.AreEqual(new[] { inside, otherBox }, optimizer.SelectEnvelope(grid, 0f, new List<ProbeCandidate>()).Select(probe => probe.position));
            var unrestricted = ProbeOutdoorSurface.Build(scene.Build(), Region, null, null, settings, CancellationToken.None);
            var control = new ProbeOutdoorOptimizer(unrestricted, null, scene.Sources, settings, null, null, CancellationToken.None);
            Assert.AreEqual(grid.Length, control.SelectEnvelope(grid, 0f, new List<ProbeCandidate>()).Count, "No Volume keeps the existing shell reach");
        }

        [TestCase(LightProbeUsage.Off, false)]
        [TestCase(LightProbeUsage.CustomProvided, false)]
        [TestCase(LightProbeUsage.BlendProbes, true)]
        [TestCase(LightProbeUsage.UseProxyVolume, true)]
        public void OnlySpatialLightingModesNeedCoverage(LightProbeUsage usage, bool needsCoverage)
        {
            Assert.AreEqual(needsCoverage, ProbeRun.UsesSpatialProbes(usage));
        }

        [TestCase(0)]
        [TestCase(2)]
        public void CancellingSelectionStopsAtTheRequestedGridPoint(int acceptedBeforeCancel)
        {
            using var cancel = new CancellationTokenSource();
            var settings = new ProbeOutdoorSettings();
            var optimizer = new ProbeOutdoorOptimizer(null, null, null, settings, null, null, cancel.Token);
            var input = new List<ProbeCandidate>();
            var grid = Enumerable.Range(0, 5).Select(i => (point: Vector3.right * (i * 60f), corner: true, distance: 0f)).ToArray();
            int visited = 0;
            var interrupted = grid.Select(entry =>
            {
                if (visited++ == acceptedBeforeCancel)
                    cancel.Cancel();
                return entry;
            });
            var worker = Task.Run(() => optimizer.SelectEnvelope(interrupted, 0f, input), cancel.Token);
            Assert.IsTrue(SpinWait.SpinUntil(() => worker.IsCompleted, 5000), "the worker did not stop");
            Assert.IsTrue(worker.IsCanceled);
            Assert.AreEqual(acceptedBeforeCancel + 1, visited, "selection read past the cancellation point");
            Assert.IsEmpty(input, "a partial shell reached the caller");

            var next = new ProbeOutdoorOptimizer(null, null, null, settings, null, null, CancellationToken.None);
            CollectionAssert.AreEqual(grid.Select(entry => entry.point), next.SelectEnvelope(grid, 0f, input).Select(probe => probe.position));
        }

        [Test]
        public void OneLongPlanDistanceCanBeCancelled()
        {
            var index = new ProbeOutdoorOptimizer.PlanIndex(new[] { Vector2.zero }, 1f);
            using var cancel = new CancellationTokenSource();
            var search = Task.Run(() =>
            {
                cancel.CancelAfter(25);
                return index.Distance(new Vector2(1500f, 0f), cancel.Token);
            }, cancel.Token);
            Assert.IsTrue(SpinWait.SpinUntil(() => search.IsCompleted, 5000), "still in a single nearest-point query");
            Assert.IsTrue(search.IsCanceled);
            Assert.AreEqual(1f, index.Distance(Vector2.right, CancellationToken.None));
        }

        // The shell's bottom at a side stands over the ground at that side: a basement (an underpass) on one side of the level put
        // the whole rim 4 m under the street on Level_Plan.
        [Test]
        public void TheEnvelopesBottomFollowsTheGroundAtItsSide()
        {
            var settings = new ProbeOutdoorSettings();
            var optimizer = new ProbeOutdoorOptimizer(null, null, null, settings, null, null, CancellationToken.None);
            var places = new List<Vector3> { new Vector3(0f, -3.4f, 0f) };
            for (int x = 20; x <= 80; x += 4)
                places.Add(new Vector3(x, 1f, 0f));
            var ground = new ProbeOutdoorOptimizer.PlanIndex(places, settings.EnvelopeSpacing);
            float street = 1f - settings.MeasureHeight + settings.LowHeight;
            float basement = -3.4f - settings.MeasureHeight + settings.LowHeight;

            var east = new Vector2(90f, 0f);
            Assert.AreEqual(street, optimizer.EnvelopeBottom(ground, east, ground.Distance(east, CancellationToken.None), settings.EnvelopeSpacing), 1e-4f,
                "the street's side keeps the bottom over the street");
            var west = new Vector2(-6f, 0f);
            Assert.AreEqual(basement, optimizer.EnvelopeBottom(ground, west, ground.Distance(west, CancellationToken.None), settings.EnvelopeSpacing), 1e-4f,
                "the basement's side goes down to the basement");
        }

        // The bottom's points differ in height now, and still crowd each other; the top is a layer of its own.
        [Test]
        public void TheEnvelopesBottomPointsAtDifferentHeightsCrowdEachOther()
        {
            var settings = new ProbeOutdoorSettings();
            var optimizer = new ProbeOutdoorOptimizer(null, null, null, settings, null, null, CancellationToken.None);
            var grid = new[]
            {
                (point: new Vector3(0f, .5f, 0f), corner: false, distance: 0f, low: true),
                (point: new Vector3(5f, 1.6f, 0f), corner: false, distance: 0f, low: true),
                (point: new Vector3(0f, 9f, 0f), corner: false, distance: 0f, low: false),
                (point: new Vector3(40f, 2.6f, 0f), corner: false, distance: 0f, low: true),
            };
            var shell = optimizer.SelectEnvelope(grid, new List<ProbeCandidate>(), 12f);
            CollectionAssert.AreEqual(new[] { grid[0].point, grid[2].point, grid[3].point }, shell.Select(probe => probe.position));
            StringAssert.Contains("low at its side", shell[2].reason);
            StringAssert.Contains("over the highest place", shell[1].reason);
        }

        [Test]
        public void ThePlanIndexGivesTheLowestPointWithinARadius()
        {
            var index = new ProbeOutdoorOptimizer.PlanIndex(new[] { new Vector3(0f, 5f, 0f), new Vector3(3f, -2f, 0f), new Vector3(30f, -9f, 0f) }, 4f);
            Assert.AreEqual(5f, index.LowestWithin(Vector2.zero, 2f, CancellationToken.None));
            Assert.AreEqual(-2f, index.LowestWithin(Vector2.zero, 3f, CancellationToken.None), "the radius counts in plan, its edge included");
            Assert.AreEqual(-9f, index.LowestWithin(Vector2.zero, 40f, CancellationToken.None));
            Assert.IsTrue(float.IsPositiveInfinity(index.LowestWithin(new Vector2(100f, 100f), 5f, CancellationToken.None)));
            Assert.IsTrue(float.IsPositiveInfinity(new ProbeOutdoorOptimizer.PlanIndex(Enumerable.Empty<Vector3>(), 4f).LowestWithin(Vector2.zero, 5f, CancellationToken.None)));
        }

        // The nearest point in plan by cells gives what a scan of every point gives.
        [Test]
        public void ThePlanIndexFindsTheNearestPoint()
        {
            var random = new System.Random(7);
            var points = Enumerable.Range(0, 400).Select(_ => new Vector2((float)random.NextDouble() * 300f, (float)random.NextDouble() * 200f)).ToList();
            var index = new ProbeOutdoorOptimizer.PlanIndex(points, 12f);
            for (int i = 0; i < 200; i++)
            {
                var asked = new Vector2((float)random.NextDouble() * 400f - 50f, (float)random.NextDouble() * 300f - 50f);
                Assert.AreEqual(points.Min(point => (point - asked).magnitude), index.Distance(asked, CancellationToken.None), 1e-3f, asked.ToString());
            }
            Assert.IsTrue(float.IsPositiveInfinity(new ProbeOutdoorOptimizer.PlanIndex(Enumerable.Empty<Vector2>(), 12f).Distance(Vector2.zero, CancellationToken.None)));
        }

        [Test]
        public void TheSkyIsSeenWholeOnOpenGroundAndLessByAWall()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out int ground);
            scene.Box(new Vector3(20f, 0f, 0f), new Vector3(21f, 20f, 40f), ground);
            var surface = Build(scene, settings: settings);
            var optimizer = new ProbeOutdoorOptimizer(surface, scene.Build(), scene.Sources, settings, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None);
            float far = optimizer.Sky(new Vector3(0f, 1f, 20f)), near = optimizer.Sky(new Vector3(19.5f, 1f, 20f));
            Assert.Greater(far, .75f, "far from the wall, most of the sky");
            Assert.Less(near, far - .2f, "by the wall, its half of the sky is gone");
            Assert.AreEqual(1f, optimizer.Sun(new Vector3(5f, 1f, 20f)), "no sun to look at: whole");
        }

        // The places' kinds from the geometry: a hut with a roof and walls is a room, a canopy over open sides a covered street,
        // a block's top a roof, a thin deck over the ground a raised street, the rest the street.
        [Test]
        public void PlacesAreTheStreetUnderCoverARoomRaisedOrARoofByTheirGeometry()
        {
            var settings = new ProbeOutdoorSettings { GroundShare = 0f };
            var scene = Ground(out int ground);
            // A hut over x, z 20.1..26.1: walls 3 m tall and a roof, a door in the wall at x 20.1.
            scene.Box(new Vector3(20.1f, 0f, 20.1f), new Vector3(20.4f, 3f, 22.2f), ground);
            scene.Box(new Vector3(20.1f, 0f, 23.8f), new Vector3(20.4f, 3f, 26.1f), ground);
            scene.Box(new Vector3(25.8f, 0f, 20.1f), new Vector3(26.1f, 3f, 26.1f), ground);
            scene.Box(new Vector3(20.1f, 0f, 20.1f), new Vector3(26.1f, 3f, 20.4f), ground);
            scene.Box(new Vector3(20.1f, 0f, 25.8f), new Vector3(26.1f, 3f, 26.1f), ground);
            scene.Box(new Vector3(20.1f, 3f, 20.1f), new Vector3(26.1f, 3.2f, 26.1f), ground);
            // A canopy 4 m up over x 2..10, z 2..10, open at its sides.
            scene.Box(new Vector3(2f, 4f, 2f), new Vector3(10f, 4.2f, 10f), ground);
            // A block 6 m tall over x, z 31..38: its top is a roof.
            int block = scene.Source("", true, "Block", 7f, 7f);
            scene.Sources[block].groupExtents = new Vector3(3.5f, 3f, 3.5f);
            scene.Box(new Vector3(31f, 0f, 31f), new Vector3(38f, 6f, 38f), block);
            // A thin deck 3 m up over x 2..9, z 30..38: raised, on no building.
            int deck = scene.Source("", false, "Deck", 8f, .2f);
            scene.Sources[deck].groupExtents = new Vector3(3.5f, .1f, 4f);
            scene.Box(new Vector3(2f, 2.8f, 30f), new Vector3(9f, 3f, 38f), deck);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.Classify(geometry, scene.Sources, settings, CancellationToken.None);

            ProbePlaceKind KindAt(float x, float y, float z) => surface.Spans[surface.SpanAt(new Vector3(x, y, z), .3f)].kind;
            Assert.AreEqual(ProbePlaceKind.Room, KindAt(23f, 0f, 23f), "in the hut");
            Assert.AreEqual(ProbePlaceKind.CoveredStreet, KindAt(6f, 0f, 6f), "under the canopy");
            Assert.AreEqual(ProbePlaceKind.Roof, KindAt(34.5f, 6f, 34.5f), "on the block");
            Assert.AreEqual(ProbePlaceKind.RaisedStreet, KindAt(5.5f, 3f, 34f), "on the deck");
            Assert.AreEqual(ProbePlaceKind.Street, KindAt(15f, 0f, 15f), "in the open");
        }

        // A roof wider than RaisedReach: in its middle all around is as high, and the reach goes on out to the street.
        [Test]
        public void TheMiddleOfARoofWiderThanTheReachIsARoof()
        {
            var settings = new ProbeOutdoorSettings { GroundShare = 0f };
            var scene = Ground(out _);
            int block = scene.Source("", true, "Block", 32f, 6f);
            scene.Sources[block].groupExtents = new Vector3(16f, 3f, 16f);
            scene.Box(new Vector3(4f, 0f, 4f), new Vector3(36f, 6f, 36f), block);
            var surface = Build(scene, settings: settings);
            var geometry = scene.Build();
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.Classify(geometry, scene.Sources, settings, CancellationToken.None);

            Assert.AreEqual(ProbePlaceKind.Roof, surface.Spans[surface.SpanAt(new Vector3(20f, 6f, 20f), .3f)].kind, "the roof's middle");
            Assert.AreEqual(ProbePlaceKind.Street, surface.Spans[surface.SpanAt(new Vector3(2f, 0f, 20f), .3f)].kind, "the street beside it");
        }

        [Test]
        public void SunRaysSpreadOverItsDisc()
        {
            var toSun = new Vector3(0f, 1f, 1f).normalized;
            Assert.AreEqual(1, ProbeOutdoorSurface.SunRays(toSun, 0f).Length);
            var rays = ProbeOutdoorSurface.SunRays(toSun, 10f);
            Assert.AreEqual(5, rays.Length);
            Assert.IsTrue(rays.Skip(1).All(ray => Mathf.Abs(Vector3.Angle(ray, toSun) - 5f) < .01f));
        }

        [Test]
        public void SkyInSpecksStaysSkyWhereItRunsOutToTheRegionsRim()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out int ground);
            // A canopy 4 m up over x 1.2..39.8, z 30.2..33.8, with two arms past the region's rim at x 0 that leave a strip of sky
            // 1.5 × 2.5 m between them: smaller than a speck, but open to the rim, not a hole in the cover.
            scene.Box(new Vector3(1.2f, 4f, 30.2f), new Vector3(39.8f, 4.2f, 33.8f), ground);
            scene.Box(new Vector3(-1f, 4f, 30.2f), new Vector3(1.2f, 4.2f, 30.8f), ground);
            scene.Box(new Vector3(-1f, 4f, 33.2f), new Vector3(1.2f, 4.2f, 33.8f), ground);
            var surface = Build(scene, settings: settings);
            surface.MarkCover(scene.Build(), settings, CancellationToken.None);
            Assert.IsFalse(surface.Spans[surface.SpanAt(new Vector3(.5f, 0f, 32f), .2f)].covered);
            Assert.IsTrue(surface.Spans[surface.SpanAt(new Vector3(20f, 0f, 32f), .2f)].covered);
        }

        [Test]
        public void APlaceAModelTakesWhollyKeepsOneRejectedProbeToSayWhy()
        {
            var settings = new ProbeOutdoorSettings();
            var scene = Ground(out _);
            // A long low bench the colliders do not know of, 0.2..0.9 m up over z 0..6: no low probe has room over it (the
            // columns on its edge at z 6 included), and the cover it makes reaches only that far.
            var surface = Build(scene, settings: settings);
            int bench = scene.Source("", false, "Bench", 1f, 1f);
            scene.Box(new Vector3(-4f, .2f, -4f), new Vector3(44f, .9f, 6f), bench);
            var probes = Place(surface, scene.Build(), settings, out _);
            var marks = probes.Where(probe => probe.status == ProbeCandidateStatus.Rejected && probe.position.z < 6.1f).ToList();
            Assert.IsNotEmpty(marks);
            Assert.IsTrue(marks.All(probe => probe.purpose == ProbeCandidatePurpose.OutdoorLow));
            Assert.IsFalse(probes.Any(probe => probe.status == ProbeCandidateStatus.Accepted && probe.position.z < 5.9f && probe.position.y < 1f));
            // One mark per place, not one per column tried: they keep the spacing of their kind.
            for (int i = 0; i < marks.Count; i++)
                for (int j = i + 1; j < marks.Count; j++)
                    Assert.GreaterOrEqual(Flat(marks[i].position, marks[j].position), settings.EdgeSpacing - settings.PlaceReach - 1e-3f);
        }

        [Test]
        public void ProbesGoAtTheDoorOfARoomAndNotAlongItsWalls()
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
            var probes = Place(surface, scene.Build(), settings, out var counts);

            int doorstep = surface.SpanAt(new Vector3(20f, 0f, 23f), .2f), byTheWall = surface.SpanAt(new Vector3(20f, 0f, 21f), .2f);
            Assert.IsTrue(surface.Spans[doorstep].entrance);
            Assert.IsFalse(surface.Spans[byTheWall].entrance);
            var door = probes.Where(probe => probe.reason.StartsWith("By the way into a room")).ToList();
            Assert.GreaterOrEqual(counts.Entrances, 2);
            Assert.AreEqual(door.Count, counts.Entrances);
            Assert.AreEqual(0, counts.CoverEdges);
            foreach (var probe in door)
            {
                Assert.IsFalse(room.ContainsXZ(probe.position));
                Assert.Less(new Vector2(probe.position.x - 20.1f, probe.position.z - 23f).magnitude, 2.5f, probe.position.ToString());
            }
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
