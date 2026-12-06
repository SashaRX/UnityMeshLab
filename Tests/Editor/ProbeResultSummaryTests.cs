using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeResultSummaryTests
    {
        [Test]
        public void EveryPurposeHasARole()
        {
            Assert.AreEqual(ProbeRole.Opening, ProbeResultSummary.RoleOf(ProbeCandidatePurpose.PortalLow));
            Assert.AreEqual(ProbeRole.Opening, ProbeResultSummary.RoleOf(ProbeCandidatePurpose.WindowHigh));
            Assert.AreEqual(ProbeRole.Wall, ProbeResultSummary.RoleOf(ProbeCandidatePurpose.CornerHigh));
            Assert.AreEqual(ProbeRole.Wall, ProbeResultSummary.RoleOf(ProbeCandidatePurpose.ProtrusionLow));
            Assert.AreEqual(ProbeRole.Furniture, ProbeResultSummary.RoleOf(ProbeCandidatePurpose.FurnitureEdge));
            Assert.AreEqual(ProbeRole.Added, ProbeResultSummary.RoleOf(ProbeCandidatePurpose.Isolation));
            Assert.AreEqual(ProbeRole.Manual, ProbeResultSummary.RoleOf(ProbeCandidatePurpose.Manual));
            Assert.AreEqual(ProbeRole.Outdoor, ProbeResultSummary.RoleOf(ProbeCandidatePurpose.OutdoorHigh));
        }

        // The key under a result and the spheres in the scene take a role's colour from one palette: a role added without a
        // colour would index past it, and two roles of one colour could not be told apart.
        [Test]
        public void EveryRoleHasAColourOfItsOwn()
        {
            int roles = System.Enum.GetValues(typeof(ProbeRole)).Length;
            Assert.AreEqual(roles, ProbePalette.Roles.Length);
            Assert.AreEqual(roles, ProbePalette.Roles.Distinct().Count());
            Assert.AreEqual(ProbePalette.Roles[(int)ProbeRole.Outdoor], ProbePalette.Role(ProbeRole.Outdoor));
        }

        [Test]
        public void OnlyAcceptedProbesAreCountedByRole()
        {
            var counts = ProbeResultSummary.CountByRole(new[]
            {
                Probe(ProbeCandidatePurpose.PortalLow), Probe(ProbeCandidatePurpose.PortalHigh), Probe(ProbeCandidatePurpose.Corner),
                Probe(ProbeCandidatePurpose.Coverage), Probe(ProbeCandidatePurpose.FurnitureTop, ProbeCandidateStatus.Rejected),
            });

            Assert.AreEqual(ProbeResultSummary.RoleCount, counts.Length);
            Assert.AreEqual(2, counts[(int)ProbeRole.Opening]);
            Assert.AreEqual(1, counts[(int)ProbeRole.Wall]);
            Assert.AreEqual(1, counts[(int)ProbeRole.Added]);
            Assert.AreEqual(0, counts[(int)ProbeRole.Furniture]);
            Assert.AreEqual(4, counts.Sum());
        }

        [Test]
        public void ProblemsAreGroupedByRoomWorstFirst()
        {
            var points = new List<ProbeUsePoint>
            {
                Point("Area_A", 1f, true, .05f),
                Point("Area_A", 2f, true, .3f),
                Point("Area_A", 3f, false, 0f),
                Point("Area_A", 4f, true, .6f),
                Point("Area_B", 5f, false, 0f),
                Point(null, 6f, true, .2f),
                Point("Area_C", 7f, true, .1f),
            };

            var rooms = ProbeResultSummary.Problems(points, .1f);

            Assert.AreEqual(new[] { "Area_A", "Area_B", ProbeResultSummary.NoZone }, rooms.Select(room => room.Room).ToArray());
            var first = rooms[0];
            Assert.AreEqual(1, first.Outside);
            Assert.AreEqual(2, first.Leaking);
            Assert.AreEqual(.6f, first.MaxLeak);
            // Outside the probes first, then the larger leak.
            Assert.AreEqual(new[] { 3f, 4f, 2f }, first.Places.Select(place => place.x).ToArray());
            Assert.AreEqual(1, rooms[1].Outside);
            Assert.AreEqual(0, rooms[1].Leaking);
            Assert.AreEqual(0f, rooms[1].MaxLeak);
        }

        [Test]
        public void ARunOnOneGridHasNoRoomNotes()
        {
            Assert.IsEmpty(ProbeResultSummary.RoomNotes(new ProbeRunResult()));
        }

        [Test]
        public void RoomsNotCalculatedOrNearlyEmptyGetANote()
        {
            var result = new ProbeRunResult
            {
                Rooms = new List<ProbeRoomRun>
                {
                    new ProbeRoomRun { Zone = "Area_A" },
                    new ProbeRoomRun { Zone = "Area_B", Error = "nowhere to stand" },
                    new ProbeRoomRun { Zone = "Area_C" },
                },
            };
            for (int i = 0; i < ProbeResultSummary.FewProbes; i++)
                result.Candidates.Add(Probe(ProbeCandidatePurpose.Corner, zone: "Area_A"));
            result.Candidates.Add(Probe(ProbeCandidatePurpose.Corner, zone: "Area_C"));

            var notes = ProbeResultSummary.RoomNotes(result);

            Assert.AreEqual(new[] { "Area_B", "Area_C" }, notes.Select(note => note.room).ToArray());
            StringAssert.Contains("nowhere to stand", notes[0].note);
            StringAssert.Contains("fewer than four", notes[1].note);
        }

        private static ProbeCandidate Probe(ProbeCandidatePurpose purpose, ProbeCandidateStatus status = ProbeCandidateStatus.Accepted, string zone = "Area_A") =>
            new ProbeCandidate { purpose = purpose, status = status, zone = zone };

        private static ProbeUsePoint Point(string zone, float x, bool inside, float leak) =>
            new ProbeUsePoint { position = new Vector3(x, 0f, 0f), zone = zone, inside = inside, leak = leak };
    }
}
