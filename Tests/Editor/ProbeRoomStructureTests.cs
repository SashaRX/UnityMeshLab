using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // A room's probes from the structure of its air (ProbeRoomStructure): the room's corners as the outline's vertices, low and
    // high, every probe of the room inside it.
    public sealed class ProbeRoomStructureTests
    {
        private static readonly Matrix4x4[] Worlds =
        {
            Matrix4x4.identity,
            Matrix4x4.TRS(new Vector3(10f, 1f, -5f), Quaternion.Euler(0f, 37f, 0f), Vector3.one),
        };

        [TestCaseSource(nameof(Worlds))]
        public void ARoomsCornersAreTheVerticesOfItsAir(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.TwoRooms(world);
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            var geometry = scene.Build();
            ProbeCandidateGenerator.MeasureFurniture(scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None);
            var notes = new System.Collections.Generic.List<string>();
            var candidates = ProbeRoomStructure.Place(space, scene.Triangles, geometry, scene.Sources, new ProbeCandidateSettings(), null, null, null, notes,
                CancellationToken.None);
            var own = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.zone == "Area_A").ToList();
            var inverse = world.inverse;
            var local = own.Select(candidate => inverse.MultiplyPoint3x4(candidate.position)).ToList();
            string list = string.Join("\n", own.Select(candidate => $"{inverse.MultiplyPoint3x4(candidate.position)} {candidate.purpose} {candidate.reason}"))
                + "\n" + string.Join("\n", notes);

            Assert.IsNotEmpty(own, list);
            Assert.IsTrue(own.Any(candidate => candidate.reason.StartsWith(ProbeRoomStructure.Prefix)), list);
            // The openings as the generator puts them: the door's pair and the window's both faces.
            Assert.IsTrue(own.Any(candidate => candidate.purpose == ProbeCandidatePurpose.PortalLow || candidate.purpose == ProbeCandidatePurpose.PortalHigh), list);
            Assert.IsTrue(own.Any(candidate => candidate.purpose == ProbeCandidatePurpose.CornerLow), list);
            foreach (var corner in new[] { new Vector2(0f, 0f), new Vector2(4f, 0f), new Vector2(0f, 3f), new Vector2(4f, 3f) })
                Assert.IsTrue(local.Any(point => point.y < 1.3f && Vector2.Distance(new Vector2(point.x, point.z), corner) < .9f),
                    $"No low probe by room A's corner {corner}:\n{list}");
            Assert.IsTrue(local.Any(point => point.y > 1.5f), $"No high probe in room A:\n{list}");
            foreach (var point in own.Where(candidate => candidate.purpose != ProbeCandidatePurpose.WindowOutsideLow
                         && candidate.purpose != ProbeCandidatePurpose.WindowOutsideHigh).Select(candidate => inverse.MultiplyPoint3x4(candidate.position)))
                Assert.IsTrue(point.x > -.05f && point.x < 4.05f && point.z > -.05f && point.z < 3.05f && point.y > 0f && point.y < 2.7f,
                    $"Room A's probe {point} stands outside it:\n{list}");
        }

        // What stands on the floor by a wall is no rise of the floor: the air over a table and in a window's reveal over its
        // sill, and the foot of a standing player's reach rounded up by a wall, give no probes "where the floor rises along
        // the wall" (the probes round every window and piece of furniture on Level_Plan, 2026-12-22). The room's own corners stay.
        [Test]
        public void ATableAndAWindowSillAreNoRiseOfTheFloor([Values(false, true)] bool standing)
        {
            var scene = ProbeTestGeometry.TwoRooms(Matrix4x4.identity);
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f),
                standing ? ProbeSpaceSettings.Stand() : ProbeSpaceSettings.Prone(), CancellationToken.None);
            var candidates = ProbeRoomStructure.Place(space, scene.Triangles, scene.Build(), scene.Sources, new ProbeCandidateSettings(), null, null, null, null,
                CancellationToken.None);
            var rises = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.reason.Contains(ProbeStructurePlacement.RiseWords)).ToList();
            Assert.IsEmpty(rises, string.Join("\n", rises.Select(candidate => $"{candidate.position} {candidate.reason}")));
            Assert.IsTrue(candidates.Any(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.purpose == ProbeCandidatePurpose.CornerLow));
        }

        // The walked floors of a loop, the same wherever the loop starts.
        private static float[] Walked(params float[] floors)
        {
            var walked = ProbeStructurePlacement.WalkedFloors(floors, ProbeRoomStructure.RiseStep, ProbeRoomStructure.RiseSpacing);
            for (int shift = 1; shift < floors.Length; shift++)
                CollectionAssert.AreEqual(walked.Skip(shift).Concat(walked.Take(shift)).ToArray(),
                    ProbeStructurePlacement.WalkedFloors(floors.Skip(shift).Concat(floors.Take(shift)).ToArray(), ProbeRoomStructure.RiseStep, ProbeRoomStructure.RiseSpacing),
                    $"the loop from side {shift}");
            return walked;
        }

        [Test]
        public void AThingOnTheFloorIsTheFloorBesideIt()
        {
            // A table .8 high by the wall, and a sofa: its seat .4 and its back .9.
            CollectionAssert.AreEqual(new float[12], Walked(0f, 0f, 0f, 0f, .8f, .8f, 0f, 0f, 0f, 0f, 0f, 0f));
            CollectionAssert.AreEqual(new float[14], Walked(0f, 0f, 0f, 0f, .4f, .4f, .9f, .9f, .9f, .9f, .9f, 0f, 0f, 0f));
            // A table by one wall of a corner and a window's sill in the other, three sides of floor between them.
            var corner = new System.Collections.Generic.List<float>();
            foreach (var (floor, sides) in new[] { (.05f, 6), (.8f, 1), (.05f, 3), (.95f, 4), (.05f, 50) })
                for (int i = 0; i < sides; i++)
                    corner.Add(floor);
            CollectionAssert.AreEqual(Enumerable.Repeat(.05f, 64).ToArray(), Walked(corner.ToArray()));
            // A sofa's back over its seat, beside a table.
            var things = new[] { 0f, 0f, 0f, 0f, .4f, .4f, .4f, .4f, .9f, .9f, 0f, .8f, .8f, 0f, 0f, 0f, 0f, 0f };
            CollectionAssert.AreEqual(new float[things.Length], Walked(things));
            // A low stage with a thing on it, the stage walked onto by a step: all of it stands under a rise's spacing.
            CollectionAssert.AreEqual(new float[16], Walked(0f, 0f, 0f, 0f, 0f, .2f, .4f, .4f, .4f, .4f, .8f, .4f, .4f, .4f, .4f, .2f));
            // A counter long enough to be a level stretch of its own.
            CollectionAssert.AreEqual(new float[14], Walked(0f, 0f, 0f, 0f, 1.1f, 1.1f, 1.1f, 1.1f, 1.1f, 1.1f, 0f, 0f, 0f, 0f));
        }

        [Test]
        public void TheReachRoundedUpByAWallIsTheFloor()
        {
            // By a corner the foot of a standing player's reach stands .2 - .3 off the floor: reached by no step higher than
            // the walk's, and back on the same floor.
            CollectionAssert.AreEqual(new float[12], Walked(0f, 0f, 0f, 0f, .2f, .3f, .2f, 0f, 0f, 0f, 0f, 0f));
            // A table in that corner.
            CollectionAssert.AreEqual(new float[13], Walked(0f, 0f, 0f, 0f, .2f, .8f, .8f, .3f, .2f, 0f, 0f, 0f, 0f));
        }

        // How many ends of level stretches along a loop are a flight's foot or head.
        private static int Ends(params float[] floors)
        {
            var level = ProbeStructurePlacement.Level(floors.Length, at => floors[at]);
            var climbs = ProbeStructurePlacement.Climbs(floors, level, ProbeRoomStructure.RiseSpacing);
            int ends = 0;
            for (int at = 0; at < floors.Length; at++)
            {
                int back = (at + floors.Length - 1) % floors.Length;
                if (level[at] != level[back] && climbs[level[at] ? back : at])
                    ends++;
            }
            return ends;
        }

        [Test]
        public void OnlyAStretchThatClimbsHasAFootAndAHead()
        {
            // A flight between two landings: its foot and its head.
            Assert.AreEqual(2, Ends(0f, 0f, 0f, 0f, .2f, .4f, .6f, .8f, 1f, 1.2f, 1.2f, 1.2f, 1.2f, 1.2f, 1.2f));
            // A rise of the spacing itself, as floats have it.
            Assert.AreEqual(2, Ends(7.9f, 7.9f, 7.9f, 7.9f, 8.1f, 8.3f, 8.5f, 8.65f, 8.65f, 8.65f, 8.65f, 8.65f));
            // Rubble on a floor, .1 - .6 over it, between two level stretches a step apart.
            Assert.AreEqual(0, Ends(9.36f, 9.36f, 9.36f, 9.36f, 9.52f, 9.84f, 9.84f, 9.44f, 9.6f, 9.44f, 9.44f, 9.44f, 9.44f, 9.44f, 9.44f, 9.44f));
            // A ledge with no floor under it in the loop: two level stretches and what is between them, .99 in all.
            Assert.AreEqual(2, Ends(8.14f, 8.14f, 8.14f, 8.14f, 8.14f, 8.14f, 7.78f, 7.78f, 7.78f, 7.78f, 7.78f, 7.33f, 7.33f, 7.24f, 7.24f, 7.24f, 7.33f, 7.33f, 7.15f, 7.15f, 7.78f, 7.78f, 7.78f));
        }

        [Test]
        public void TheWalkedFloorsAreTheSameWhereverTheLoopStarts()
        {
            var random = new System.Random(1);
            var heights = new[] { 0f, 0f, 0f, .2f, .4f, .8f, 1.2f, 2.4f };
            for (int loop = 0; loop < 400; loop++)
            {
                var floors = new System.Collections.Generic.List<float>();
                while (floors.Count < 24)
                {
                    float floor = heights[random.Next(heights.Length)];
                    for (int run = random.Next(1, 7); run > 0; run--)
                        floors.Add(floor);
                }
                Walked(floors.ToArray());
            }
        }

        [Test]
        public void AFlightKeepsItsFloors()
        {
            // Up a flight between two landings and down the drop behind the upper one: nothing is taken back.
            var flight = new[] { 0f, 0f, 0f, 0f, .2f, .4f, .6f, .8f, 1f, 1.2f, 1.2f, 1.2f, 1.2f, 1.2f };
            CollectionAssert.AreEqual(flight, Walked(flight));
            // A steep flight read two treads to a side, its head at the drop.
            var steep = new[] { 0f, 0f, 0f, 0f, .5f, 1f, 1.5f, 2f };
            CollectionAssert.AreEqual(steep, Walked(steep));
            // Round a diagonal flight (45 degrees, rise .2, a side taking two treads): up one wall, over the head, down the other.
            var round = new System.Collections.Generic.List<float>();
            void Add(float floor, int sides) { for (int i = 0; i < sides; i++) round.Add(floor); }
            Add(30.05f, 3); Add(30.45f, 2); Add(30.9f, 2); Add(31.45f, 2); Add(31.85f, 2); Add(32.3f, 2); Add(32.45f, 12);
            Add(32.3f, 2); Add(31.85f, 2); Add(31.45f, 2); Add(30.9f, 2); Add(30.45f, 2); Add(30.05f, 61);
            CollectionAssert.AreEqual(round.ToArray(), Walked(round.ToArray()));
            // A landing over the floor with its flight: raised at one end only by a step.
            var gallery = new[] { 0f, 0f, 0f, 0f, 2.4f, 2.4f, 2.4f, 2.4f, 2.2f, 2f, 1.8f, 1.6f, 1.4f, 1.2f, 1f, .8f, .6f, .4f, .2f };
            CollectionAssert.AreEqual(gallery, Walked(gallery));
        }

        [Test]
        public void AnOpenGroundRoleTakesARoomsPurpose()
        {
            Assert.AreEqual(ProbeCandidatePurpose.CornerHigh, ProbeRoomStructure.PurposeOf(ProbeRole.Corner, false));
            Assert.AreEqual(ProbeCandidatePurpose.PortalLow, ProbeRoomStructure.PurposeOf(ProbeRole.Opening, true));
            Assert.AreEqual(ProbeCandidatePurpose.FurnitureTop, ProbeRoomStructure.PurposeOf(ProbeRole.ObjectCorner, false));
            Assert.AreEqual(ProbeCandidatePurpose.LightEdgeLow, ProbeRoomStructure.PurposeOf(ProbeRole.ShadowVertex, true));
            Assert.AreEqual(ProbeRole.ShadowVertex, ProbeRoles.Room(ProbeCandidatePurpose.LightEdgeHigh));
        }
    }
}
