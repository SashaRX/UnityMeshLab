using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeResultSummaryTests
    {
        [Test]
        public void EveryPurposeHasAClass()
        {
            Assert.AreEqual(ProbeClass.Light, ProbeResultSummary.ClassOf(ProbeCandidatePurpose.PortalLow));
            Assert.AreEqual(ProbeClass.Light, ProbeResultSummary.ClassOf(ProbeCandidatePurpose.WindowHigh));
            Assert.AreEqual(ProbeClass.Light, ProbeResultSummary.ClassOf(ProbeCandidatePurpose.WindowOutsideLow));
            Assert.AreEqual(ProbeClass.Corner, ProbeResultSummary.ClassOf(ProbeCandidatePurpose.CornerHigh));
            Assert.AreEqual(ProbeClass.Corner, ProbeResultSummary.ClassOf(ProbeCandidatePurpose.ProtrusionLow));
            Assert.AreEqual(ProbeClass.Props, ProbeResultSummary.ClassOf(ProbeCandidatePurpose.FurnitureEdge));
            Assert.AreEqual(ProbeClass.Fill, ProbeResultSummary.ClassOf(ProbeCandidatePurpose.Isolation));
            Assert.AreEqual(ProbeClass.Fill, ProbeResultSummary.ClassOf(ProbeCandidatePurpose.Coverage));
            Assert.AreEqual(ProbeClass.Manual, ProbeResultSummary.ClassOf(ProbeCandidatePurpose.Manual));
            Assert.AreEqual(ProbeClass.Moving, ProbeResultSummary.ClassOf(ProbeCandidatePurpose.MovingCentre));
        }

        // The line on the whole set names what was found and nothing else: a row of zeros reads as a list of faults.
        [Test]
        public void TheLineOnTheWholeSetNamesOnlyWhatWasFound()
        {
            var report = new ProbeQualityReport { Probes = 2480, Players = 698, PlayersOutside = 9, Objects = 40, ClosePairs = 1 };
            Assert.AreEqual("The whole set as Unity will blend it, 2,480 probes: of 698 places of the player 9 outside the probes; "
                + "1 pair of probes closer than 0.6 m.", ProbeResultSummary.Quality(report));

            report = new ProbeQualityReport { Probes = 8, Players = 698, PlayersOutside = 9, PlayersLeaking = 2, Objects = 40, ObjectsLeaking = 1, ProbesInColliders = 1 };
            Assert.AreEqual("The whole set as Unity will blend it, 8 probes: of 698 places of the player 9 outside the probes and 2 with light from "
                + "behind a wall; of 40 objects lit by the probes 1 with light from behind a wall; 1 probe in colliders.", ProbeResultSummary.Quality(report));

            Assert.AreEqual("The draft as Unity will blend it, 8 probes: nothing to mend at 698 places of the player and 40 objects lit by the probes.",
                ProbeResultSummary.Quality(new ProbeQualityReport { Probes = 8, Players = 698, Objects = 40 }, ProbeResultSummary.DraftSet));

            // Pairs put so on purpose are no fault: nearly every level with a door has them.
            StringAssert.Contains(": nothing to mend at 698 places of the player and 40 objects lit by the probes; 0 pairs",
                ProbeResultSummary.Quality(new ProbeQualityReport { Probes = 8, Players = 698, Objects = 40, OpeningPairs = 3 }));
            StringAssert.DoesNotContain("nothing to mend", ProbeResultSummary.Quality(new ProbeQualityReport { Probes = 8, ClosePairs = 1, OpeningPairs = 3 }));
        }

        // The mark beside a change of a set: the same number of receivers with a problem is not the same problems.
        [Test]
        public void AChangeThatTradesOneKindOfProblemForAnotherIsNotCalledNoWorse()
        {
            var before = new ProbeQualityReport { PlayersOutside = 2, ObjectsLeaking = 1, ProbesInColliders = 1 };
            Assert.IsTrue(ProbeResultSummary.QualityNotWorse(before, new ProbeQualityReport { PlayersOutside = 2, ObjectsLeaking = 1, ProbesInColliders = 1 }));
            Assert.IsTrue(ProbeResultSummary.QualityNotWorse(before, new ProbeQualityReport { PlayersOutside = 1 }), "fewer of every kind");

            var traded = new ProbeQualityReport { PlayersOutside = 1, PlayersLeaking = 1, ObjectsLeaking = 1, ProbesInColliders = 1 };
            Assert.AreEqual(before.Problematic, traded.Problematic, "as many receivers with a problem as before");
            Assert.IsFalse(ProbeResultSummary.QualityNotWorse(before, traded), "a place that leaks now did not before");
            Assert.IsFalse(ProbeResultSummary.QualityNotWorse(before, new ProbeQualityReport { PlayersOutside = 1, ObjectsOutside = 1, ObjectsLeaking = 1 }),
                "an object outside the probes now was not before");
            Assert.IsFalse(ProbeResultSummary.QualityNotWorse(before, new ProbeQualityReport { ProbesInColliders = 2 }), "one more probe in a collider");
        }

        // The open space gives its probes two purposes only, a low and a high one: what a probe of it is for is read from the
        // words its reason starts with, whatever follows them (the support's mark, a length, a place).
        [Test]
        public void AnOpenSpaceProbeIsClassedByItsReason()
        {
            ProbeClass Of(string reason) => ProbeResultSummary.ClassOf(ProbeCandidatePurpose.OutdoorLow, reason);

            Assert.AreEqual(ProbeClass.Corner, Of(ProbeOutdoorPlacement.OuterCornerPrefix + ", at the turn"));
            Assert.AreEqual(ProbeClass.Corner, Of(ProbeOutdoorPlacement.InnerCornerPrefix + ProbeOutdoorPlacement.SupportMark));
            Assert.AreEqual(ProbeClass.Light, Of(ProbeOutdoorPlacement.CoverEdgePrefix + ", the side under it"));
            Assert.AreEqual(ProbeClass.Light, Of(ProbeOutdoorPlacement.SunEdgePrefix + ", the side in the sun"));
            Assert.AreEqual(ProbeClass.Light, Of(ProbeOutdoorPlacement.EntranceReason));
            Assert.AreEqual(ProbeClass.Light, Of(ProbeOutdoorOptimizer.SunGapPrefix + "an edge of 3.0 m"));
            Assert.AreEqual(ProbeClass.Fill, Of(ProbeOutdoorPlacement.FillPrefix + " between the places where the light changes"));
            Assert.AreEqual(ProbeClass.Fill, Of(ProbeOutdoorPlacement.RepairPrefix + "the place was outside the probes"));
            Assert.AreEqual(ProbeClass.Fill, Of(ProbeOutdoorOptimizer.EnvelopeReason + ", low at its side"));
            Assert.AreEqual(ProbeClass.Fill, Of(ProbeOutdoorOptimizer.ComposePrefix + "3 points"));
            Assert.AreEqual(ProbeClass.Fill, Of(null));
            Assert.AreEqual(ProbeClass.Fill, ProbeResultSummary.ClassOf(ProbeCandidatePurpose.OutdoorHigh, "A kind of place nobody classed yet"));
            Assert.IsTrue(ProbeResultSummary.IsOpenSpace(ProbeCandidatePurpose.OutdoorHigh));
            Assert.IsFalse(ProbeResultSummary.IsOpenSpace(ProbeCandidatePurpose.WindowOutsideHigh));
        }

        // The key under a result and the spheres in the scene take a class's colour from one palette: a class added without a
        // colour would index past it, and two classes of one colour could not be told apart.
        [Test]
        public void EveryClassHasAColourOfItsOwn()
        {
            int classes = System.Enum.GetValues(typeof(ProbeClass)).Length;
            Assert.AreEqual(classes, ProbePalette.Classes.Length);
            Assert.AreEqual(classes, ProbePalette.Classes.Distinct().Count());
            Assert.AreEqual(ProbePalette.Classes[(int)ProbeClass.Light], ProbePalette.Class(ProbeClass.Light));
        }

        [Test]
        public void OnlyAcceptedProbesAreCountedByClass()
        {
            var outside = Probe(ProbeCandidatePurpose.OutdoorLow);
            outside.reason = ProbeOutdoorPlacement.OuterCornerPrefix + ", at the turn";
            var counts = ProbeResultSummary.CountByClass(new[]
            {
                Probe(ProbeCandidatePurpose.PortalLow), Probe(ProbeCandidatePurpose.PortalHigh), Probe(ProbeCandidatePurpose.Corner),
                Probe(ProbeCandidatePurpose.Coverage), Probe(ProbeCandidatePurpose.FurnitureTop, ProbeCandidateStatus.Rejected), outside,
            });

            Assert.AreEqual(ProbeResultSummary.ClassCount, counts.Length);
            Assert.AreEqual(2, counts[(int)ProbeClass.Light]);
            Assert.AreEqual(2, counts[(int)ProbeClass.Corner]);
            Assert.AreEqual(1, counts[(int)ProbeClass.Fill]);
            Assert.AreEqual(0, counts[(int)ProbeClass.Props]);
            Assert.AreEqual(5, counts.Sum());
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
            Assert.IsTrue(notes.All(note => note.at == null), "a run room by room keeps no room's box");
        }

        // A closed-off room is found by the tab itself, so the remark says what it is about and where it is.
        [Test]
        public void ARoomWithNowhereToStandSaysWhatToDoAndWhereItIs()
        {
            ProbeSpaceZone Zone(string name, float x, bool stands, bool floor = true) => new ProbeSpaceZone
                { name = name, selected = true, bounds = new Bounds(new Vector3(x, 1f, 0f), Vector3.one * 2f), hasFreeSeed = floor, hasReachSeed = stands };
            var scene = ProbeTestGeometry.Rooms(Matrix4x4.identity);
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f), ProbeSpaceSettings.Prone(), CancellationToken.None);
            var result = new ProbeRunResult { Analysis = space };
            space.Exits.Clear();
            space.Zones.Clear();
            space.Zones.AddRange(new[] { Zone("Area_A", 0f, false), Zone("Area_B", 5f, true), Zone("Area_C", 10f, false), Zone("Area_D", 15f, false, false) });
            result.Candidates.Add(Probe(ProbeCandidatePurpose.Corner, zone: "Area_C"));

            var notes = ProbeResultSummary.RoomNotes(result);

            Assert.AreEqual(new[] { "Area_A", "Area_B", "Area_C", "Area_D" }, notes.Select(note => note.room).ToArray());
            StringAssert.StartsWith("no probes: no place for the player to stand", notes[0].note);
            StringAssert.Contains("needs a collider", notes[0].note);
            StringAssert.StartsWith("fewer than four probes", notes[1].note);
            StringAssert.StartsWith("1 probe: no place", notes[2].note);
            StringAssert.StartsWith("no probes: no drawn floor", notes[3].note);
            StringAssert.DoesNotContain("collider", notes[3].note, "a collider does not bring back a floor that is not there");
            Assert.AreEqual(new Vector3(0f, 1f, 0f), notes[0].at);
            Assert.AreEqual(new Vector3(10f, 1f, 0f), notes[2].at);
        }

        private static ProbeCandidate Probe(ProbeCandidatePurpose purpose, ProbeCandidateStatus status = ProbeCandidateStatus.Accepted, string zone = "Area_A") =>
            new ProbeCandidate { purpose = purpose, status = status, zone = zone };

        private static ProbeUsePoint Point(string zone, float x, bool inside, float leak) =>
            new ProbeUsePoint { position = new Vector3(x, 0f, 0f), zone = zone, inside = inside, leak = leak };
    }
}
