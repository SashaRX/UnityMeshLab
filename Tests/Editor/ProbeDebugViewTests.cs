using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeDebugViewTests
    {
        private static readonly Matrix4x4[] Worlds =
        {
            Matrix4x4.identity,
            Matrix4x4.TRS(new Vector3(10f, 1f, -5f), Quaternion.Euler(0f, 37f, 0f), Vector3.one),
        };

        [TestCaseSource(nameof(Worlds))]
        public void ASliceColoursACellByWhatItIs(Matrix4x4 world)
        {
            var (scene, space) = Analyse(world);
            var grid = space.Grid;
            // The open middle of room A at chest height, and the inner face of its west wall at the same height.
            Assert.IsTrue(grid.TryCell(scene.At(new Vector3(2.8f, 1.2f, 1.6f)), out int open));
            Assert.IsTrue(grid.TryCell(scene.At(new Vector3(-.01f, 1.2f, 1.6f)), out int wall));
            grid.Coordinates(open, out _, out int layer, out _);
            var all = ProbeDebugView.Slice(space, layer, ProbeSliceLayers.All);

            Assert.AreEqual(grid.SizeX * grid.SizeZ, all.Length);
            Assert.AreEqual(ProbeDebugView.ReachableColor, all[open - layer * grid.LayerStride]);
            Assert.AreEqual(ProbeDebugView.ArchitectureColor, ProbeDebugView.CellColor(space, wall, ProbeSliceLayers.All));
            Assert.AreEqual(ProbeDebugView.FreeColor, ProbeDebugView.CellColor(space, open, ProbeSliceLayers.Free));
            Assert.AreEqual(ProbeDebugView.Empty, ProbeDebugView.CellColor(space, open, ProbeSliceLayers.Geometry));
            Assert.AreEqual(ProbeDebugView.Empty, ProbeDebugView.CellColor(space, wall, ProbeSliceLayers.None));
        }

        [Test]
        public void ALayerOutsideTheGridIsClamped()
        {
            var (_, space) = Analyse(Matrix4x4.identity);

            CollectionAssert.AreEqual(ProbeDebugView.Slice(space, 0, ProbeSliceLayers.All), ProbeDebugView.Slice(space, -5, ProbeSliceLayers.All));
            CollectionAssert.AreEqual(ProbeDebugView.Slice(space, space.Grid.SizeY - 1, ProbeSliceLayers.All), ProbeDebugView.Slice(space, 100000, ProbeSliceLayers.All));
        }

        [TestCaseSource(nameof(Worlds))]
        public void TheDefaultLayerIsAMetreAboveTheRoomsFloor(Matrix4x4 world)
        {
            var (scene, space) = Analyse(world);
            int layer = ProbeDebugView.DefaultLayer(space);
            float height = ProbeDebugView.LayerHeight(space.Grid, layer);
            float floor = scene.At(Vector3.zero).y;

            Assert.That(layer, Is.InRange(0, space.Grid.SizeY - 1));
            Assert.That(height - floor, Is.InRange(.5f, 1.5f));
        }

        [Test]
        public void TheStatsNameTheGridTheRoomsAndTheCandidates()
        {
            var (scene, space) = Analyse(Matrix4x4.identity);
            var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None, out _);
            var result = new ProbeRunResult { Analysis = space, Candidates = candidates };
            var lines = ProbeDebugView.Stats(result);

            Assert.IsTrue(lines[0].StartsWith("Grid "), lines[0]);
            Assert.IsTrue(lines.Any(line => line.Contains("Area_A")));
            Assert.IsTrue(lines.Any(line => line.StartsWith("Candidates: " + candidates.Count)));
            Assert.IsTrue(lines.Any(line => line.StartsWith("Layout: ")));
            // A run by rooms keeps no one space: the numbers of the whole run are still there.
            Assert.IsTrue(ProbeDebugView.Stats(new ProbeRunResult { Candidates = candidates })[0].StartsWith("Candidates: "));
        }

        [Test]
        public void ARunByRoomsIsNotDescribedByItsLastRoomsGrid()
        {
            var (scene, space) = Analyse(Matrix4x4.identity);
            var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None, out _);
            var rooms = new System.Collections.Generic.List<ProbeRoomRun>
            {
                new ProbeRoomRun { Zone = "Area_A", Result = candidates },
                new ProbeRoomRun { Zone = "Area_B", Error = "too large" },
            };
            var lines = ProbeDebugView.Stats(new ProbeRunResult { Analysis = space, Candidates = candidates, Rooms = rooms });

            Assert.IsFalse(lines.Any(line => line.StartsWith("Grid ")), string.Join("\n", lines));
            Assert.IsTrue(lines[0].StartsWith("Rooms calculated one at a time: 2"), lines[0]);
            Assert.IsTrue(lines.Any(line => line.Contains("Area_B: not calculated, too large")));
            Assert.IsTrue(lines.Any(line => line.Contains("Area_A: " + candidates.Count(candidate => candidate.status == ProbeCandidateStatus.Accepted))));
        }

        [Test]
        public void AnEmptyRoomSaysWhyInTheListOfRooms()
        {
            var layout = new ProbeLayoutReport();
            layout.Notes.Add("FairStall: no probes: the player stands nowhere under its free air (12 standing cells elsewhere).");
            var rooms = new System.Collections.Generic.List<ProbeRoomRun>
            {
                new ProbeRoomRun { Zone = "FairStall", Result = new System.Collections.Generic.List<ProbeCandidate>(), Layout = layout,
                    Empty = ProbeRun.EmptyReason("FairStall", layout) },
            };
            var lines = ProbeDebugView.Stats(new ProbeRunResult { Candidates = new System.Collections.Generic.List<ProbeCandidate>(), Rooms = rooms });

            Assert.IsTrue(lines.Any(line => line == "  FairStall: 0 probes of its own (no probes: the player stands nowhere under its free air (12 standing cells elsewhere))"),
                string.Join("\n", lines));
        }

        [Test]
        public void AnEmptyRoomWithNoNoteStillSaysItGaveNoReason()
        {
            StringAssert.StartsWith("Area_Service: no probes, and its calculation gave no reason", ProbeRun.EmptyReason("Area_Service", new ProbeLayoutReport()));
            StringAssert.StartsWith("Area_Service: no probes, and its calculation gave no reason", ProbeRun.EmptyReason("Area_Service", null));
        }

        [Test]
        public void ARoomTheSecondPassGaveProbesIsNoEmptyRoom()
        {
            var committed = new List<ProbeCandidate>
            {
                new ProbeCandidate { zone = "Area_A", status = ProbeCandidateStatus.Accepted },
                new ProbeCandidate { zone = "Area_B", status = ProbeCandidateStatus.Rejected },
            };

            Assert.IsTrue(ProbeRun.HasProbes(committed, "Area_A"));
            Assert.IsFalse(ProbeRun.HasProbes(committed, "Area_B"), "a probe turned down is no probe of the room");
            Assert.IsFalse(ProbeRun.HasProbes(committed, "Area_C"));
            Assert.IsFalse(ProbeRun.HasProbes(null, "Area_A"));
        }

        [Test]
        public void ACandidateIsDescribedWithItsCheckAndItsPair()
        {
            var candidate = new ProbeCandidate
            {
                position = new Vector3(1f, 1f, 1f), found = new Vector3(1f, 1f, 1.5f), purpose = ProbeCandidatePurpose.PortalLow, status = ProbeCandidateStatus.Rejected,
                zone = "Area_A", reason = "by the door", check = "too close", pair = 7,
            };
            string text = ProbeDebugView.Describe(candidate, 3);

            StringAssert.StartsWith("#3 PortalLow, Rejected, room Area_A", text);
            StringAssert.Contains("Check: too close", text);
            StringAssert.Contains($"moved {.5f:0.000} m", text);
            StringAssert.Contains("Pair: #7", text);
        }

        private static (ProbeTestGeometry scene, ProbeSpaceAnalysis space) Analyse(Matrix4x4 world)
        {
            var scene = ProbeTestGeometry.Rooms(world);
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f), ProbeSpaceSettings.Prone(), CancellationToken.None);
            return (scene, space);
        }
    }
}
