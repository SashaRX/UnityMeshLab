using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    // The test rooms as scene objects, laid out by the default scene rules, far from the origin in whatever scene is open.
    public sealed class ProbeRunTests
    {
        private static readonly Matrix4x4 World = Matrix4x4.Translate(new Vector3(7000f, 7000f, 7000f));

        private readonly List<Object> _created = new List<Object>();
        private Material _material;

        [SetUp]
        public void SetUp()
        {
            _material = Track(new Material(Shader.Find("Hidden/Internal-Colored")) { name = "M_Plaster", renderQueue = 2000 });
            // The runs are advanced in a loop here, with no editor frame between the steps for Unity to end a build of its own in.
            ProbeRun.NavMeshInSteps = false;
        }

        [TearDown]
        public void TearDown()
        {
            ProbeRun.NavMeshInSteps = true;
            foreach (var created in _created.Where(created => created != null))
                Object.DestroyImmediate(created);
            _created.Clear();
        }

        [Test]
        public void OneZoneIsCalculatedOnOneGrid()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            using (var run = new ProbeRun(scene, new ProbeSceneRules(), Settings(), new[] { "Area_A" }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                Assert.IsFalse(run.Cancelled);
                var result = run.Result;
                Assert.IsNotNull(result);
                Assert.IsNull(result.Rooms);
                Assert.IsNotEmpty(result.Accepted);
                Assert.IsNotEmpty(result.Layout.Points);
                Assert.IsNotNull(result.Analysis);
                Assert.IsTrue(result.Analysis.Zones.Any(zone => zone.name == "Area_A" && zone.selected));
                // Every link drawn joins two probes of the result.
                var positions = new HashSet<Vector3>(result.Accepted.Select(candidate => candidate.position));
                Assert.IsTrue(result.Edges.All(edge => positions.Contains(edge.a) && positions.Contains(edge.b)));
                Assert.Greater(result.Seconds, 0.0);
            }
        }

        [Test]
        public void ZonesTooLargeForOneGridGoRoomByRoom()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var settings = Settings();
            var zones = ProbeSceneCapture.Zones(scene, new ProbeSceneRules());
            // A limit one room fits and the two together do not.
            settings.Space.MaxCells = 1_500_000;
            Assert.IsTrue(ProbeRun.FitTogether(zones, new[] { "Area_A" }, settings));
            Assert.IsTrue(ProbeRun.FitTogether(zones, new[] { "Area_B" }, settings));
            Assert.IsFalse(ProbeRun.FitTogether(zones, new[] { "Area_A", "Area_B" }, settings));

            using (var run = new ProbeRun(scene, new ProbeSceneRules(), settings, new[] { "Area_A", "Area_B" }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var result = run.Result;
                Assert.IsNotNull(result);
                Assert.IsFalse(result.Interrupted);
                Assert.AreEqual(2, result.Rooms.Count);
                foreach (var room in result.Rooms)
                {
                    Assert.IsNull(room.Error, room.Error);
                    Assert.IsNotNull(room.Refined, room.Zone);
                    Assert.IsNotNull(room.Final, room.Zone);
                }
                // The links of the one final set are held once, not a copy a room; the second pass reads none.
                Assert.IsNotEmpty(result.Rooms[0].Final.Edges);
                Assert.IsTrue(result.Rooms.All(room => ReferenceEquals(room.Final.Edges, result.Rooms[0].Final.Edges)));
                Assert.IsTrue(result.Rooms.All(room => room.Refined.Edges.Count == 0));
                Assert.IsNotEmpty(result.Candidates);
                Assert.IsTrue(result.Candidates.All(candidate => candidate.status == ProbeCandidateStatus.Accepted));
                Assert.IsTrue(result.Candidates.Any(candidate => candidate.zone == "Area_A"));
                Assert.IsTrue(result.Candidates.Any(candidate => candidate.zone == "Area_B"));
                // No probe twice: the far side of the door comes from both rooms' runs.
                Assert.IsEmpty(ProbeAssembly.Duplicates(result.Candidates.Select(candidate => candidate.position).ToList()));
                Assert.AreEqual(result.Rooms.Sum(room => room.Final.Points.Count), result.Layout.Points.Count);
            }
        }

        // A room alone too large for one grid at the cell asked for is calculated with a coarser cell, and the notes say so;
        // rooms together go one at a time, each coarsened alone and at the same cell in both passes.
        [Test]
        public void ARoomTooLargeForOneGridIsCalculatedWithACoarserCell()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var settings = Settings();
            settings.Space.MaxCells = 300_000;
            using (var run = new ProbeRun(scene, new ProbeSceneRules(), settings, new[] { "Area_A" }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var result = run.Result;
                Assert.IsNotNull(result);
                Assert.IsNotEmpty(result.Accepted);
                Assert.Greater(result.Analysis.Grid.CellSize, settings.Space.CellSize);
                Assert.LessOrEqual((long)result.Analysis.Grid.SizeX * result.Analysis.Grid.SizeY * result.Analysis.Grid.SizeZ, settings.Space.MaxCells);
                Assert.IsTrue(result.Layout.Notes.Any(note => note.StartsWith("Area_A: too large for one grid", System.StringComparison.Ordinal)),
                    string.Join("\n", result.Layout.Notes));
            }

            // Two rooms over the limit go one at a time, each at the cell it needs, in both passes.
            using (var run = new ProbeRun(scene, new ProbeSceneRules(), settings, new[] { "Area_A", "Area_B" }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                Assert.IsNotNull(run.Result);
                Assert.AreEqual(2, run.Result.Rooms.Count);
                Assert.IsTrue(run.Result.Rooms.All(room => room.Error == null), string.Join("\n", run.Result.Rooms.Select(room => room.Error)));
                Assert.IsTrue(run.Result.Layout.Notes.Any(note => note.Contains("too large for one grid")), string.Join("\n", run.Result.Layout.Notes));
            }
        }

        [TestCase(.05f, 59_583_708L, 40_000_000L, .06f)]
        [TestCase(.05f, 587_680_896L, 40_000_000L, .13f)]
        [TestCase(.05f, 30_000_000L, 40_000_000L, .05f)]
        [TestCase(.05f, 0L, 40_000_000L, .05f)]
        [TestCase(.05f, 400_000_000_000L, 40_000_000L, .25f)]
        [TestCase(.05f, 4_800_000_000L, 40_000_000L, .25f)]
        [TestCase(.25f, 50_000_000L, 40_000_000L, .25f)]
        public void TheCoarserCellHoldsTheGridWithinTheLimit(float cell, long cells, long maxCells, float expected)
        {
            Assert.AreEqual(expected, ProbeRun.CoarserCell(cell, cells, maxCells), 1e-5f);
        }

        [Test]
        public void ReadingTheNextRoomAheadGivesTheSameProbes()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var settings = Settings();
            settings.Space.MaxCells = 1_500_000;
            ProbeRunResult Run(bool ahead)
            {
                bool was = ProbeRun.ReadAhead;
                ProbeRun.ReadAhead = ahead;
                try
                {
                    using (var run = new ProbeRun(scene, new ProbeSceneRules(), settings, new[] { "Area_A", "Area_B" }, Lightmapping.Tetrahedralize))
                    {
                        Pump(run);
                        Assert.IsNull(run.Error, run.Error);
                        Assert.IsNotNull(run.Result);
                        return run.Result;
                    }
                }
                finally
                {
                    ProbeRun.ReadAhead = was;
                }
            }

            var alone = Run(false);
            var ahead = Run(true);
            Assert.AreEqual(2, ahead.Rooms.Count);
            CollectionAssert.AreEqual(alone.Candidates.Select(candidate => candidate.position).ToList(),
                ahead.Candidates.Select(candidate => candidate.position).ToList());
            CollectionAssert.AreEqual(alone.Layout.Points.Select(point => point.position).ToList(),
                ahead.Layout.Points.Select(point => point.position).ToList());
            CollectionAssert.AreEqual(alone.Edges, ahead.Edges);
        }

        [Test]
        public void CancellingARoomByRoomRunWithTheNextRoomStartedEndsItCancelled()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var settings = Settings();
            settings.Space.MaxCells = 1_500_000;
            using (var run = new ProbeRun(scene, new ProbeSceneRules(), settings, new[] { "Area_A", "Area_B" }, Lightmapping.Tetrahedralize))
            {
                // Through both rooms' reading: the second room's worker is running when Cancel comes.
                for (int i = 0; i < 4 && run.Advance(); i++) { }
                run.Cancel();
                Pump(run);

                Assert.IsTrue(run.Finished);
                Assert.IsTrue(run.Cancelled);
                Assert.IsNull(run.Error);
                // Room by room, a cancelled run may keep the rooms it finished as an interrupted result.
                Assert.IsTrue(run.Result == null || run.Result.Interrupted, "a cancelled run gives no whole result");
                Assert.IsFalse(run.Waiting);
            }
        }

        [Test]
        public void ClosingWhileTheNextRoomIsReadAheadHandsOverEveryWorker()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var settings = Settings();
            settings.Space.MaxCells = 1_500_000;
            var run = new ProbeRun(scene, new ProbeSceneRules(), settings, new[] { "Area_A", "Area_B" }, Lightmapping.Tetrahedralize);
            // Up to the second pass's first room, then on until its worker has just started (a voxel space takes far longer than
            // a step) and the next room is about to be read.
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (run.Advance() && !(run.Room != null && run.Room.StartsWith("assembly", System.StringComparison.Ordinal)))
                Assert.Less(watch.Elapsed.TotalSeconds, 300.0, "never reached the second pass: " + run.Stage);
            do
                Assert.IsTrue(run.Advance(), run.Error);
            while (!run.Waiting && watch.Elapsed.TotalSeconds < 300.0);

            Assert.IsTrue(run.Waiting, "the room's worker started a step ago is in flight");
            Assert.IsTrue(run.Leave(out var work, out var cancellation));
            try
            {
                // A worker that reads the cancel ends as a cancelled task, and Wait throws for it.
                try { work.Wait(60000); }
                catch (System.AggregateException e) when (e.Flatten().InnerExceptions.All(x => x is System.OperationCanceledException)) { }
                Assert.IsTrue(work.IsCompleted, "the handed-over worker reads the cancel and ends");
            }
            finally
            {
                cancellation.Dispose();
            }
            Assert.IsTrue(run.Cancelled);
        }

        // A large room's checks go on beside the editor, and script reloads are held off for as long as the run stands: cancelled
        // in such a check, a run on one grid is over when its worker is, not before.
        [Test]
        public void CancellingWithAWorkerUnderWayWaitsForItOnOneGridToo()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            using (var run = new ProbeRun(scene, new ProbeSceneRules(), Settings(), new[] { "Area_A" }, Lightmapping.Tetrahedralize))
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (run.Advance() && !run.Stage.StartsWith("Coverage and isolation", System.StringComparison.Ordinal))
                    Assert.Less(watch.Elapsed.TotalSeconds, 300.0, "never reached the room's checks: " + run.Stage);
                Assert.IsFalse(run.Finished, run.Error);
                // Stands for a check that takes as long as the test wants it to.
                var worker = new System.Threading.Tasks.TaskCompletionSource<bool>();
                var started = typeof(ProbeRun).GetField("_started", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                ((List<System.Threading.Tasks.Task>)started.GetValue(run)).Add(worker.Task);

                try
                {
                    run.Cancel();
                    for (int step = 0; step < 5; step++)
                        Assert.IsTrue(run.Advance(), "the run ended before its worker");
                    Assert.IsTrue(run.Waiting);
                    worker.SetResult(true);
                    Pump(run);

                    Assert.IsTrue(run.Cancelled);
                    Assert.IsNull(run.Error);
                    Assert.IsNull(run.Result);
                }
                finally { worker.TrySetResult(true); }
            }
        }

        [Test]
        public void DirectDisposeKeepsEveryWorkerAndItsCancellationSourceUntilCompletion()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var run = new ProbeRun(scene, new ProbeSceneRules(), Settings(), new[] { "Area_A" }, Lightmapping.Tetrahedralize);
            var first = new System.Threading.Tasks.TaskCompletionSource<bool>();
            var second = new System.Threading.Tasks.TaskCompletionSource<bool>();
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var source = (CancellationTokenSource)typeof(ProbeRun).GetField("_cancel", flags).GetValue(run);
            int before = UiJob.LeftBehind;
            try
            {
                Assert.IsTrue(run.Advance());
                ((List<System.Threading.Tasks.Task>)typeof(ProbeRun).GetField("_started", flags).GetValue(run)).Add(first.Task);
                typeof(ProbeRun).GetField("_work", flags).SetValue(run, second.Task);
                run.Dispose();
                Assert.IsTrue(run.Cancelled);
                Assert.IsTrue(run.Finished);
                Assert.IsTrue(source.Token.IsCancellationRequested);
                Assert.AreEqual(before + 1, UiJob.LeftBehind);
                run.Dispose();
                Assert.AreEqual(before + 1, UiJob.LeftBehind, "Dispose is idempotent");
                first.SetResult(true);
                UiJob.WatchLeftBehind();
                Assert.AreEqual(before + 1, UiJob.LeftBehind, "the second worker still owns the token and reload lock");
                second.SetException(new System.InvalidOperationException("late test failure"));
            }
            finally
            {
                first.TrySetResult(true);
                second.TrySetResult(true);
                run.Dispose();
                UiJob.WatchLeftBehind();
            }
            Assert.AreEqual(before, UiJob.LeftBehind);
            Assert.Throws<System.ObjectDisposedException>(() => { var token = source.Token; });
        }

        [Test]
        public void ASceneEditStopsBeforeReadingAnotherSliceAndWaitsForWorkers()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            using (var run = new ProbeRun(scene, new ProbeSceneRules(), Settings(), new[] { "Area_A" }, Lightmapping.Tetrahedralize))
            {
                Assert.IsTrue(run.Advance());
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var work = new System.Threading.Tasks.TaskCompletionSource<bool>();
                ((List<System.Threading.Tasks.Task>)typeof(ProbeRun).GetField("_started", flags).GetValue(run)).Add(work.Task);
                var builder = new ObjectChangeEventStream.Builder(Unity.Collections.Allocator.Temp);
                try
                {
                    var changed = new ChangeSceneEventArgs(scene);
                    builder.PushChangeSceneEvent(ref changed);
                    var stream = builder.ToStream(Unity.Collections.Allocator.Temp);
                    try { typeof(ProbeRun).GetMethod("SceneChanged", flags).Invoke(run, new object[] { stream }); }
                    finally { stream.Dispose(); }
                    for (int i = 0; i < 3; i++) Assert.IsTrue(run.Advance(), "a worker still owns the captured data");
                    Assert.IsNull(run.Result);
                }
                finally
                {
                    builder.Dispose();
                    work.TrySetResult(true);
                }
                Assert.IsFalse(run.Advance());
                StringAssert.Contains("changed during", run.Error);
                Assert.IsNull(run.Result);
            }
        }

        [Test]
        public void DisposingAFailingIteratorStillReleasesTheReloadLock()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var run = new ProbeRun(scene, new ProbeSceneRules(), Settings(), new[] { "Area_A" }, Lightmapping.Tetrahedralize);
            Assert.IsTrue(run.Advance());
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var steps = typeof(ProbeRun).GetField("_steps", flags);
            ((System.IDisposable)steps.GetValue(run)).Dispose();
            IEnumerator<string> FailsOnDispose()
            {
                try { yield return null; }
                finally { throw new System.InvalidOperationException("test iterator cleanup"); }
            }
            var failing = FailsOnDispose();
            Assert.IsTrue(failing.MoveNext());
            steps.SetValue(run, failing);
            Assert.Throws<System.InvalidOperationException>(() => run.Dispose());
            Assert.IsFalse((bool)typeof(ProbeRun).GetField("_locked", flags).GetValue(run));
            Assert.IsNull(steps.GetValue(run));
            Assert.DoesNotThrow(() => run.Dispose());
        }

        [Test]
        public void CancelStopsTheRunWithoutAResult()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            using (var run = new ProbeRun(scene, new ProbeSceneRules(), Settings(), new[] { "Area_A" }, Lightmapping.Tetrahedralize))
            {
                Assert.IsTrue(run.Advance());
                run.Cancel();
                Pump(run);

                Assert.IsTrue(run.Finished);
                Assert.IsTrue(run.Cancelled);
                Assert.IsNull(run.Error);
                Assert.IsNull(run.Result);
                Assert.IsNull(run.Stage);
                Assert.IsFalse(run.Advance());
                // A second Dispose (the using block's is the third) is ignored.
                run.Dispose();
                run.Dispose();
            }
        }

        // The whole set's measure reads the rooms' places of the player, the open ground's and the objects lit by the probes.
        [Test]
        public void TheWholeSetIsMeasuredAtTheRoomsPlacesTheOpenGroundsAndTheObjects()
        {
            var rooms = new[] { new ProbeOutdoorOptimizer.Place { position = new Vector3(1f, 1f, 1f), zone = "Area_A" } };
            var places = new[]
            {
                new ProbeOutdoorOptimizer.Place { position = new Vector3(10f, 0f, 0f) },
                new ProbeOutdoorOptimizer.Place { position = new Vector3(12f, 2f, 0f) },
                // An object the open space's own check read as a place: the measure takes the objects from their own list.
                new ProbeOutdoorOptimizer.Place { position = new Vector3(11f, 1f, 0f), user = "Crate" },
            };
            var objects = new[]
            {
                new ProbeReceiver { position = new Vector3(11f, 1f, 0f), name = "Crate" },
                new ProbeReceiver { position = new Vector3(11f, -30f, 0f), name = "Parked under the ground" },
                new ProbeReceiver { position = new Vector3(11f, 50f, 0f), name = "Parked over the ground" },
            };
            var settings = new ProbeOutdoorSettings { UsersBelow = 10f, UsersAbove = 40f };

            var receivers = ProbeRun.QualityReceivers(rooms, places, objects, settings);
            CollectionAssert.AreEqual(new[] { "Area_A", "Open space", "Open space", null }, receivers.Select(receiver => receiver.zone).ToArray());
            CollectionAssert.AreEqual(new[] { false, false, false, true }, receivers.Select(receiver => receiver.IsObject).ToArray());
            Assert.AreEqual("Crate", receivers[3].name);
            Assert.AreEqual(new Vector3(1f, 1f, 1f), receivers[0].position);

            // No place of the ground to go by: every object stays. No objects read: the places alone.
            Assert.AreEqual(4, ProbeRun.QualityReceivers(rooms, new ProbeOutdoorOptimizer.Place[0], objects, settings).Count);
            Assert.AreEqual(3, ProbeRun.QualityReceivers(rooms, places, null, settings).Count);
        }

        // Calculate: the rooms, then the open space around them, as one run with one progress and one result of both halves.
        [Test]
        public void ACalculationIsTheRoomsThenTheOpenSpaceAroundThem()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var rules = new ProbeSceneRules();
            float shown = 0f;
            bool reachedOpenSpace = false;
            using (var run = ProbeRun.Calculation(scene, rules, Settings(), new[] { "Area_A" }, rules, new ProbeOutdoorSettings(), null, Lightmapping.Tetrahedralize))
            {
                Pump(run, () =>
                {
                    Assert.GreaterOrEqual(run.Progress, shown, "the progress never goes back");
                    shown = run.Progress;
                    reachedOpenSpace |= shown >= ProbeRun.RoomsShare;
                });

                Assert.IsNull(run.Error, run.Error);
                Assert.IsTrue(reachedOpenSpace, "the open space's part of the progress follows the rooms'");
                var result = run.Result;
                Assert.IsNotNull(result);
                Assert.IsNull(result.Outdoor, "one result of both halves, worded as the rooms' with the open space in it");
                Assert.IsNotNull(result.RoomsHalf);
                Assert.IsNotNull(result.OpenSpace);
                Assert.IsNotNull(result.OpenSpace.Outdoor);
                Assert.IsNotEmpty(result.RoomsHalf.Accepted);
                Assert.IsTrue(result.RoomsHalf.Accepted.All(candidate => !ProbeResultSummary.IsOpenSpace(candidate.purpose)));
                Assert.AreEqual(result.RoomsHalf.Candidates.Count + result.OpenSpace.Candidates.Count, result.Candidates.Count);
                Assert.AreEqual(result.RoomsHalf.Layout.Points.Count + result.OpenSpace.Layout.Points.Count, result.Layout.Points.Count);
                Assert.IsTrue(result.Layout.Notes.Any(note => note.StartsWith(ProbeLayoutReport.OpenSpaceNote, System.StringComparison.Ordinal)));
                var report = ProbeRunReport.Lines(result, Settings());
                Assert.IsTrue(report.Any(line => line.Contains("the open space, calculated after the rooms")), string.Join("\n", report));
                Assert.IsTrue(report.Any(line => line.StartsWith("rooms: Area_A", System.StringComparison.Ordinal)));
                Assert.IsTrue(report.Any(line => line.StartsWith("open space", System.StringComparison.Ordinal)));

                // The whole set by the common measure: taken once, at the end of the open space, on the probes of both halves
                // against the rooms' places of the player and the open ground's.
                Assert.IsNotNull(result.Quality);
                Assert.IsNotNull(result.QualityCheck);
                Assert.AreSame(result.OpenSpace.Quality, result.Quality);
                Assert.AreSame(result.OpenSpace.QualityCheck, result.QualityCheck);
                Assert.IsNull(result.RoomsHalf.Quality, "the rooms alone are not the whole set");
                Assert.GreaterOrEqual(result.Quality.Probes, 4);
                Assert.AreEqual(result.QualityCheck.Receivers.Count, result.Quality.Players + result.Quality.Objects);
                int roomPlaces = result.RoomsHalf.Layout.Points.Count(point => point.name == null);
                Assert.Greater(roomPlaces, 0);
                Assert.AreEqual(roomPlaces, result.QualityCheck.Receivers.Count(receiver => !receiver.IsObject && receiver.zone != "Open space"),
                    "every place of the player in the room");
                Assert.GreaterOrEqual(result.Quality.Players, roomPlaces);
                Assert.IsTrue(result.OpenSpace.Layout.Notes.Any(note => note.StartsWith(ProbeResultSummary.WholeSet, System.StringComparison.Ordinal)),
                    string.Join("\n", result.OpenSpace.Layout.Notes));
                Assert.AreEqual(ProbeRunReport.QualityTitle, report[1], "the measure leads the saved report, under its first line");
                StringAssert.StartsWith($"probes: {result.Quality.Probes};", report[2]);
            }

            // No room asked for: the open space alone.
            using (var run = ProbeRun.Calculation(scene, rules, Settings(), new string[0], rules, new ProbeOutdoorSettings(), null, Lightmapping.Tetrahedralize))
            {
                Pump(run);
                Assert.IsNull(run.Error, run.Error);
                Assert.IsNotNull(run.Result.Outdoor);
                Assert.IsNull(run.Result.RoomsHalf);
            }
        }

        [Test]
        public void FailedRoomPlayerPointsAndFixedLeavesJoinTheOpenSpaceGuards()
        {
            var passed = new ProbeUsePoint { position = new Vector3(1f, 1f, 1f), zone = "Passed", inside = true, leak = .03f };
            var failed = new ProbeUsePoint { position = new Vector3(2f, 1f, 1f), zone = "Failed", inside = true, leak = .8f };
            var rooms = new ProbeRunResult
            {
                Layout = new ProbeLayoutReport { Points = new List<ProbeUsePoint> { passed }, DoorLeaves = new List<string> { "SharedLeaf" } },
                Rooms = new List<ProbeRoomRun>
                {
                    // A successful room is already in the combined report and must not be counted again.
                    new ProbeRoomRun { Zone = "Passed", Layout = new ProbeLayoutReport { Points = new List<ProbeUsePoint> { passed } } },
                    new ProbeRoomRun
                    {
                        Zone = "Failed", Error = "tetrahedralization failed",
                        Layout = new ProbeLayoutReport
                        {
                            Points = new List<ProbeUsePoint> { failed, new ProbeUsePoint { position = Vector3.one, zone = "Failed", name = "Object" } },
                            DoorLeaves = new List<string> { "SharedLeaf", "FailedLeaf" },
                        },
                    },
                    // Failure before the lattice was built supplies no invented player points.
                    new ProbeRoomRun { Zone = "Unread", Error = "capture failed" },
                },
            };

            var (points, leaves) = ProbeRun.RoomGuards(rooms);

            CollectionAssert.AreEqual(new[] { passed.position, failed.position }, points.Select(point => point.position));
            CollectionAssert.AreEqual(new[] { "Passed", "Failed" }, points.Select(point => point.zone));
            CollectionAssert.AreEquivalent(new[] { "SharedLeaf", "FailedLeaf" }, leaves);
            Assert.AreNotSame(failed, points[1], "the open space must measure its own copy");
            Assert.IsTrue(points.All(point => point.name == null && !point.inside && point.leak == 0f), "incomplete room measurements are not reused");
            CollectionAssert.AreEqual(new[] { passed }, rooms.Layout.Points, "failed room data is not reported as a completed room calculation");
        }

        [Test]
        public void RebuildingTheRoomGuardsDropsOldPointsAndFixedLeaves()
        {
            var failed = new ProbeRoomRun
            {
                Zone = "Failed", Error = "layout failed",
                Layout = new ProbeLayoutReport
                {
                    Points = new List<ProbeUsePoint> { new ProbeUsePoint { position = Vector3.one, zone = "Failed" } },
                    DoorLeaves = new List<string> { "OldLeaf" },
                },
            };
            var rooms = new ProbeRunResult { Rooms = new List<ProbeRoomRun> { failed } };
            var first = ProbeRun.RoomGuards(rooms);
            // Reports may be rebuilt and their old lists cleared. Already retained checks own their positions.
            failed.Layout.Points[0].position = Vector3.zero;
            failed.Layout.Points.Clear();
            failed.Layout.DoorLeaves.Clear();
            failed.Layout.Points.Add(new ProbeUsePoint { position = Vector3.up, zone = "Failed" });
            failed.Layout.DoorLeaves.Add("NewLeaf");

            var second = ProbeRun.RoomGuards(rooms);

            CollectionAssert.AreEqual(new[] { Vector3.one }, first.points.Select(point => point.position));
            CollectionAssert.AreEqual(new[] { "OldLeaf" }, first.doorLeaves);
            CollectionAssert.AreEqual(new[] { Vector3.up }, second.points.Select(point => point.position));
            CollectionAssert.AreEqual(new[] { "NewLeaf" }, second.doorLeaves);
            failed.Layout = null;
            var empty = ProbeRun.RoomGuards(rooms);
            Assert.IsEmpty(empty.points);
            Assert.IsEmpty(empty.doorLeaves);
        }

        // Inject a real layout failure after its use points exist. The other room finishes and the actual open-space
        // phase measures the failed room's retained lattice too, both with and without a worker reading ahead.
        [TestCase(false)]
        [TestCase(true)]
        public void AFailedRoomStillSuppliesItsPlayerChecksToTheOpenSpace(bool readAhead)
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var settings = Settings();
            settings.Space.MaxCells = 1_500_000;
            var outdoor = new ProbeOutdoorSettings { Optimize = false, Compose = false, MergeDistance = 0f, SunGapRounds = 0, CheckProbeUsers = false };
            bool injected = false;
            var kept = new Dictionary<string, List<(Vector3 position, bool opening)>>();
            void Tetrahedralize(Vector3[] input, out int[] indices, out Vector3[] positions)
            {
                if (!injected)
                {
                    injected = true;
                    // The probes already in the draft survive the failed replacement calculation.
                    kept["Area_A"] = input.Select(position => (position, false)).ToList();
                    throw new System.InvalidOperationException("injected room tetrahedralization failure");
                }
                Lightmapping.Tetrahedralize(input, out indices, out positions);
            }

            bool previous = ProbeRun.ReadAhead;
            ProbeRun.ReadAhead = readAhead;
            try
            {
                if (UvtLog.Current >= UvtLog.Level.Warning && UvtLog.IsCategoryEnabled(UvtLog.Category.General))
                    LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Light probes: Area_A: injected room tetrahedralization failure"));
                var rules = new ProbeSceneRules();
                using (var run = ProbeRun.Calculation(scene, rules, settings, new[] { "Area_A", "Area_B" }, rules, outdoor, null,
                    Tetrahedralize, keptIfFailed: kept))
                {
                    Pump(run);

                    Assert.IsTrue(injected);
                    Assert.IsNull(run.Error, run.Error);
                    Assert.IsFalse(run.Cancelled);
                    Assert.IsNotNull(run.Result.OpenSpace);
                    var rooms = run.Result.RoomsHalf;
                    var failed = rooms.Rooms.Single(room => room.Zone == "Area_A");
                    StringAssert.Contains("injected", failed.Error);
                    Assert.IsNull(failed.Result, "a failed layout commits no new room probes");
                    Assert.IsNotNull(failed.Layout, "the sampled points survive the later failure");
                    int failedPlayers = failed.Layout.Points.Count(point => point.name == null);
                    Assert.Greater(failedPlayers, 0);
                    Assert.IsTrue(rooms.Rooms.Any(room => room.Zone == "Area_B" && room.Error == null && room.Final != null));
                    Assert.IsFalse(rooms.Layout.Points.Any(point => point.zone == "Area_A"), "the combined report still describes only completed rooms");
                    int players = rooms.Layout.Points.Count(point => point.name == null) + failedPlayers;
                    string expected = $"The rooms' player places kept from light through a wall by every step of the open space: {players};";
                    Assert.IsTrue(run.Result.OpenSpace.Layout.Notes.Any(note => note.StartsWith(expected, System.StringComparison.Ordinal)),
                        string.Join("\n", run.Result.OpenSpace.Layout.Notes));
                }
            }
            finally
            {
                ProbeRun.ReadAhead = previous;
            }
        }

        [Test]
        public void CancellingAfterTheRoomPointsAreReadDoesNotStartTheOpenSpace()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var settings = Settings();
            settings.Space.MaxCells = 1_500_000;
            bool sampled = false;
            var rules = new ProbeSceneRules();
            using (var run = ProbeRun.Calculation(scene, rules, settings, new[] { "Area_A", "Area_B" }, rules,
                new ProbeOutdoorSettings(), null, Lightmapping.Tetrahedralize))
            {
                Pump(run, () =>
                {
                    // The first pass of the checks is named after its work: the points it checks are there.
                    if (run.Stage == null || !run.Stage.StartsWith("Coverage and isolation", System.StringComparison.Ordinal))
                        return;
                    sampled = true;
                    run.Cancel();
                });

                Assert.IsTrue(sampled, "the cancellation comes after the room's player lattice exists");
                Assert.IsTrue(run.Cancelled);
                Assert.IsNull(run.Error);
                Assert.IsNotNull(run.Result);
                Assert.IsTrue(run.Result.Interrupted);
                Assert.IsNull(run.Result.OpenSpace);
                Assert.IsEmpty(run.Result.Rooms, "cancellation is not a failed room whose replacement can continue");
                Assert.IsEmpty(ProbeRun.RoomGuards(run.Result).points);
            }
        }

        // Cancelled in the open space: the rooms' result stands, cut short, and says the open space was not calculated.
        [Test]
        public void CancellingACalculationInTheOpenSpaceKeepsTheRooms()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var rules = new ProbeSceneRules();
            using (var run = ProbeRun.Calculation(scene, rules, Settings(), new[] { "Area_A" }, rules, new ProbeOutdoorSettings(), null, Lightmapping.Tetrahedralize))
            {
                Pump(run, () =>
                {
                    if (run.Progress >= ProbeRun.RoomsShare)
                        run.Cancel();
                });

                Assert.IsTrue(run.Cancelled);
                Assert.IsNull(run.Error, run.Error);
                var result = run.Result;
                Assert.IsNotNull(result);
                Assert.IsNull(result.OpenSpace);
                Assert.IsTrue(result.Interrupted);
                Assert.IsNotEmpty(result.Accepted);
                Assert.IsTrue(result.Layout.Notes.Any(note => note.StartsWith("Open space: not calculated", System.StringComparison.Ordinal)),
                    string.Join("\n", result.Layout.Notes));
            }
        }

        [Test]
        public void AZoneTheSceneDoesNotHaveIsAnError()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("Area_Nowhere"));
            using (var run = new ProbeRun(scene, new ProbeSceneRules(), Settings(), new[] { "Area_Nowhere" }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsTrue(run.Finished);
                Assert.IsFalse(run.Cancelled);
                StringAssert.Contains("Area_Nowhere", run.Error);
                Assert.IsNull(run.Result);
            }
        }

        // Ground 37 m wide (a collider alone, under no room) and a hut 6 m wide filed as a room, in the middle of it.
        // Neither has an edge on a column's centre line.
        private GameObject _ground;

        private Transform OpenGround(out Bounds hut)
        {
            var origin = World.MultiplyPoint3x4(Vector3.zero);
            var ground = Track(new GameObject("Ground_Test"));
            ground.transform.position = origin + new Vector3(20f, -.5f, 20f);
            ground.AddComponent<BoxCollider>().size = new Vector3(37.2f, 1f, 37.2f);
            _ground = ground;

            var zone = Track(new GameObject("Area_Hut"));
            var shell = new GameObject("StaticModules");
            shell.transform.SetParent(zone.transform, false);
            var walls = new GameObject("Hut");
            walls.transform.SetParent(shell.transform, false);
            walls.transform.position = origin + new Vector3(16.1f, 1.5f, 16.1f);
            var size = new Vector3(6f, 3f, 6f);
            var mesh = Track(new Mesh { name = "Hut" });
            var corners = Enumerable.Range(0, 8).Select(i => Vector3.Scale(size * .5f, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))).ToList();
            mesh.SetVertices(corners);
            mesh.SetTriangles(new[] { 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6 }, 0);
            mesh.RecalculateBounds();
            walls.AddComponent<MeshFilter>().sharedMesh = mesh;
            walls.AddComponent<MeshRenderer>().sharedMaterial = _material;
            walls.AddComponent<BoxCollider>().size = size;
            Physics.SyncTransforms();
            hut = new Bounds(walls.transform.position, size);
            return zone.transform;
        }

        // Rooms are found in where the player can be, not in a placement: the read places no probe, measures nothing and gives a
        // result that cannot stand as a calculation's (Look for Rooms, the geometry).
        [Test]
        public void ThePlayerSpaceReadForRoomsPlacesNoProbe()
        {
            OpenGround(out _);
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            using (var run = ProbeRun.PlayerSpace(scene, new ProbeSceneRules().WithoutRooms(), new ProbeOutdoorSettings()))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var result = run.Result;
                Assert.IsNotNull(result);
                Assert.IsTrue(result.SpaceOnly);
                Assert.IsNotNull(result.Outdoor?.Surface);
                Assert.IsNotEmpty(result.Outdoor.Surface.Spans);
                Assert.IsEmpty(result.Candidates);
                Assert.IsEmpty(result.Accepted);
                Assert.IsNull(result.Analysis);
                Assert.IsNull(result.Rooms);
                Assert.IsNull(result.Geometry, "the scene's geometry is not held with the rooms");
                Assert.IsEmpty(result.Edges);
                Assert.IsEmpty(result.Layout.Points);
            }
        }

        [Test]
        public void OpenSpaceIsTheGroundOutsideTheRoomsWithALatticeOverIt()
        {
            OpenGround(out var hut);
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            using (var run = ProbeRun.Outdoor(scene, new ProbeSceneRules(), new ProbeOutdoorSettings { GlassIsolates = false }, null, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var result = run.Result;
                Assert.IsNotNull(result);
                Assert.IsNull(result.Analysis);
                Assert.IsNull(result.Rooms);
                Assert.IsNotNull(result.Outdoor);
                Assert.IsFalse(result.GlassIsolates, "the result says of glass what the open space was calculated with");
                CollectionAssert.AreEqual(new[] { "Area_Hut" }, result.Outdoor.Scope.InteriorNames);
                StringAssert.Contains("under no room", result.Outdoor.Scope.From);
                // No lattice: the rim of the ground, the hut's walls and the open ground between get a pair at most 12 m apart, a
                // low and a high probe each, and none in the room's box.
                var accepted = result.Accepted.ToList();
                Assert.IsTrue(accepted.All(candidate => ProbeResultSummary.IsOpenSpace(candidate.purpose)));
                var inside = hut;
                inside.Expand(.01f);
                Assert.IsFalse(accepted.Any(candidate => inside.Contains(candidate.position)));
                float ground = World.MultiplyPoint3x4(Vector3.zero).y;
                Assert.That(accepted.Count(candidate => candidate.position.y < ground + 3f), Is.InRange(12, 120));
                Assert.IsNotEmpty(result.Edges);
                // Checked as the rooms are: places 1 m over the ground every 2 m, none left outside the probes after the repairs.
                Assert.Greater(result.Layout.Points.Count, 200);
                Assert.IsTrue(result.Layout.Points.All(point => point.zone == "Open space"));
                Assert.AreEqual(0, result.Layout.Outside, string.Join("; ", result.Layout.Notes));
                Assert.IsTrue(result.Layout.Notes.Any(note => note.StartsWith("Checked at")));
                Assert.IsNotEmpty(result.Layout.Notes);
                // The open space alone is measured by the common measure too: at the places of its ground.
                Assert.IsNotNull(result.Quality);
                Assert.IsNotNull(result.QualityCheck);
                Assert.Greater(result.QualityCheck.Receivers.Count(receiver => !receiver.IsObject && receiver.zone == "Open space"), 200);
                Assert.AreEqual(result.QualityCheck.Receivers.Count, result.Quality.Players + result.Quality.Objects);
                Assert.IsTrue(result.Layout.Notes.Any(note => note.StartsWith(ProbeResultSummary.WholeSet, System.StringComparison.Ordinal)));
                Assert.AreEqual(ProbeRunReport.QualityTitle, ProbeRunReport.Lines(result, null)[1]);
                StringAssert.StartsWith("Open space: checked only", ProbeResultSummary.Unchecked(result));
                // Measured nowhere: said as not checked, not as checked at a height and a step.
                var unmeasured = new ProbeRunResult { Outdoor = new ProbeOutdoorRun { Settings = new ProbeOutdoorSettings() }, Layout = new ProbeLayoutReport() };
                StringAssert.StartsWith("Open space: not checked", ProbeResultSummary.Unchecked(unmeasured));
                // The report and the numbers word a result without rooms.
                Assert.IsTrue(ProbeRunReport.Lines(result, null).Any(line => line.StartsWith("open space")));
                Assert.IsTrue(ProbeDebugView.Stats(result).Any(line => line.StartsWith("Columns")));
            }
        }

        // A moving door in the doorway between two rooms, its collider and all: its probe stands at its centre, inside it, kept
        // by every check, filed under the first of the rooms whose box holds it. The door takes that probe's light where Unity
        // reads the probes for it, so it is no use point of the rooms' layout. One outside every room is not the rooms'.
        [Test]
        public void AMovingObjectBetweenTwoRoomsGetsAProbeAtItsCentreAndIsNoUsePoint()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var door = MovingCube("Door_Test", World.MultiplyPoint3x4(new Vector3(1.95f, 1.05f, 3.1f)), new Vector3(.9f, 2.1f, .05f));
            MovingCube("Far_Test", World.MultiplyPoint3x4(new Vector3(40f, 1f, 40f)), Vector3.one);
            var rules = new ProbeSceneRules { centreComponents = new List<string> { nameof(AudioSource) } };
            using (var run = new ProbeRun(scene, rules, Settings(), new[] { "Area_A", "Area_B" }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var centres = run.Result.Accepted.Where(candidate => candidate.purpose == ProbeCandidatePurpose.MovingCentre).ToList();
                Assert.AreEqual(1, centres.Count, string.Join("; ", centres.Select(centre => centre.reason)));
                Assert.AreEqual(0f, (centres[0].position - door.position).magnitude, 1e-3f);
                CollectionAssert.Contains(new[] { "Area_A", "Area_B" }, centres[0].zone);
                Assert.IsTrue(run.Result.Layout.Notes.Any(note => note.StartsWith("Moving objects: 1 probes at the centres")));
                Assert.IsFalse(run.Result.Layout.Points.Any(use => use.name == "Door_Test"), "Served by its own probe: no use point of the layout");
                Assert.IsFalse(run.Result.Layout.Points.Any(use => use.name == "Far_Test"));
            }
        }

        // What a run says of itself goes into its report: on a system with a decimal comma its notes, the probes' reasons and
        // their checks are written with a point all the same, by its workers and by its steps.
        [Test]
        public void ARunWritesItsNumbersAsOnEveryOtherComputer()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            AssertNumbersWithAPoint(() => new ProbeRun(scene, new ProbeSceneRules(), Settings(), new[] { "Area_A" }, Lightmapping.Tetrahedralize));
        }

        // The open space's half words its air, its shadow and its places on workers of its own.
        [Test]
        public void ARunOfTheOpenSpaceWritesItsNumbersAsOnEveryOtherComputer()
        {
            OpenGround(out _);
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            AssertNumbersWithAPoint(() => ProbeRun.Outdoor(scene, new ProbeSceneRules(), new ProbeOutdoorSettings { StructurePlacement = true }, null,
                Lightmapping.Tetrahedralize));
        }

        // The runs' texts are searched for a decimal comma, and three digits after one read as a thousand there: they are asked here.
        [Test]
        public void AFractionOfThreeDigitsHasAPointInALongTextToo()
        {
            var before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("ru-RU");
                using (UiNumber.Invariant())
                    Assert.AreEqual("1.234 of 1,234", $"{1.234:0.000} of {1234:N0}");
                Assert.AreEqual("1,234", $"{1.234:0.000}");
            }
            finally { CultureInfo.CurrentCulture = before; }
        }

        private static void AssertNumbersWithAPoint(System.Func<ProbeRun> start)
        {
            var before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("ru-RU");
                using (var run = start())
                {
                    Pump(run);

                    Assert.IsNull(run.Error, run.Error);
                    var said = run.Result.Candidates.SelectMany(candidate => new[] { candidate.reason, candidate.check }).Concat(run.Result.Layout.Notes)
                        .Where(text => text != null).ToList();
                    Assert.IsTrue(said.Any(text => Regex.IsMatch(text, @"\d\.\d")), "the fixture has to word a fraction");
                    // A thousand is 1,000; a comma before one or two digits, or after a lone zero, is the system's decimal comma.
                    var wrong = said.Where(text => Regex.IsMatch(text, @"\d,\d{1,2}(?!\d)|(?<!\d)0,\d|\d[\u00a0\u202f]\d")).ToList();
                    Assert.IsEmpty(wrong, string.Join("\n", wrong));
                }
            }
            finally { CultureInfo.CurrentCulture = before; }
        }

        // A moving door in a room's doorway, its collider and all: its probe stands at its centre, inside it, kept by every
        // check, filed under the room; the draft's checks leave it be.
        [Test]
        public void AMovingObjectInARoomGetsAProbeAtItsCentre()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var door = MovingCube("Door_Test", World.MultiplyPoint3x4(new Vector3(1.95f, 1.05f, 3.1f)), new Vector3(.9f, 2.1f, .05f));
            var rules = new ProbeSceneRules { centreComponents = new List<string> { nameof(AudioSource) } };
            using (var run = new ProbeRun(scene, rules, Settings(), new[] { "Area_A" }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var centres = run.Result.Accepted.Where(candidate => candidate.purpose == ProbeCandidatePurpose.MovingCentre).ToList();
                Assert.AreEqual(1, centres.Count);
                Assert.AreEqual(0f, (centres[0].position - door.position).magnitude, 1e-3f);
                Assert.AreEqual("Area_A", centres[0].zone);
                Assert.IsTrue(run.Result.Layout.Notes.Any(note => note.StartsWith("Moving objects: 1")));
                // In the door's collider and mesh on purpose: the draft's checks leave it be.
                var accepted = run.Result.Accepted.ToList();
                var issues = ProbeDraftChecks.Issues(accepted.Select(candidate => candidate.position).ToList(), run.Result.Analysis, run.Result.Geometry,
                    accepted.Select(candidate => candidate.purpose).ToList());
                Assert.IsFalse(issues.ContainsKey(accepted.IndexOf(centres[0])));
                Assert.IsFalse(run.Result.Layout.Points.Any(use => use.name == "Door_Test"), "Served by its own probe: no use point of the layout");
                Assert.IsTrue(run.Result.Layout.Notes.Any(note => note.StartsWith("Time by stage, the rooms")), "Where the run's time went");
            }
        }

        // The calculation's volume ends the room's probes: a moving door of the room that stands outside it gets none, the run
        // remembers the volume, and nothing accepted lies outside it.
        [Test]
        public void TheVolumeLeavesOutAMovingObjectOfTheRoomThatStandsOutsideIt()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            MovingCube("Door_Test", World.MultiplyPoint3x4(new Vector3(1.95f, 1.05f, 3.1f)), new Vector3(.9f, 2.1f, .05f));
            // The room's middle is in the volume, so the room is calculated; its north wall with the door is not.
            var volume = new Bounds();
            volume.SetMinMax(World.MultiplyPoint3x4(new Vector3(-1f, -1f, -1f)), World.MultiplyPoint3x4(new Vector3(5f, 4f, 2.6f)));
            var areas = new ProbeAreaScope();
            areas.VolumeBoxes.Add(volume);
            var rules = new ProbeSceneRules { centreComponents = new List<string> { nameof(AudioSource) } }.WithAreas(areas);
            using (var run = new ProbeRun(scene, rules, Settings(), new[] { "Area_A" }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                Assert.IsFalse(run.Result.Accepted.Any(candidate => candidate.purpose == ProbeCandidatePurpose.MovingCentre));
                Assert.IsFalse(run.Result.Layout.Notes.Any(note => note.StartsWith("Moving objects:")));
                Assert.IsFalse(run.Result.Layout.Points.Any(point => point.name == "Door_Test"), "Outside the volume: not the room's use point");
                CollectionAssert.AreEqual(new ProbeTurnedBox[] { volume }, run.Result.VolumeBoxes);
                Assert.IsNotEmpty(run.Result.Accepted, "The room's part inside the volume gets probes");
                Assert.IsTrue(run.Result.Accepted.All(candidate => volume.Contains(candidate.position)));
            }
        }

        // A draft is measured where the run calculated: the places outside the run's volume ask for no probe.
        [Test]
        public void ADraftIsMeasuredWithinTheVolumeOfItsRun()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            using (var run = new ProbeRun(scene, new ProbeSceneRules(), Settings(), new[] { "Area_A" }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var result = run.Result;
                Assert.IsNull(result.VolumeBoxes, "A scene with no volume");
                List<ProbeCandidate> Probes() => result.Candidates
                    .Where(candidate => candidate.status == ProbeCandidateStatus.Accepted || candidate.status == ProbeCandidateStatus.Context).ToList();
                var whole = ProbeLayout.Measure(result.Analysis, result.Geometry, result.Sources, Probes(), new ProbeLayoutSettings(), Lightmapping.Tetrahedralize);
                var half = new Bounds();
                half.SetMinMax(World.MultiplyPoint3x4(new Vector3(-1f, -1f, -1f)), World.MultiplyPoint3x4(new Vector3(5f, 4f, 1.5f)));
                int inHalf = whole.Points.Count(point => half.Contains(point.position));
                Assert.That(inHalf, Is.InRange(1, whole.Points.Count - 1), "The fixture: places on both sides of the volume's edge");

                var within = ProbeLayout.Measure(result.Analysis, result.Geometry, result.Sources, Probes(), new ProbeLayoutSettings(), Lightmapping.Tetrahedralize,
                    new ProbeTurnedBox[] { half });
                Assert.AreEqual(inHalf, within.Points.Count);
                Assert.IsTrue(within.Points.All(point => half.Contains(point.position)));
            }
        }

        // The hand-placed probes outside the calculation's volume are not compared: nothing is placed there to match them.
        [Test]
        public void ReferencePointsOutsideTheVolumeAreNotCompared()
        {
            var points = new List<Vector3> { Vector3.zero, new Vector3(50f, 0f, 0f) };
            Assert.AreSame(points, ProbeReferenceMatch.Within(points, null));
            Assert.AreSame(points, ProbeReferenceMatch.Within(points, new ProbeAreaScope()), "No volume: every point");

            var areas = new ProbeAreaScope();
            areas.VolumeBoxes.Add(new Bounds(Vector3.zero, Vector3.one * 10f));
            CollectionAssert.AreEqual(new[] { Vector3.zero }, ProbeReferenceMatch.Within(points, areas));
            Assert.IsEmpty(ProbeReferenceMatch.Within(points, new ProbeAreaScope { VolumeEnabled = true }), "A volume with no box holds nothing");
        }

        // On the street a moving object's probe is the open space's, fixed: the clearance and the budget leave it; one in a
        // room's box is the room's.
        [Test]
        public void AMovingObjectOnTheStreetGetsAProbeAtItsCentreInTheOpenSpace()
        {
            OpenGround(out var hut);
            var origin = World.MultiplyPoint3x4(Vector3.zero);
            var kiosk = MovingCube("Kiosk_Test", origin + new Vector3(6f, 1f, 6f), new Vector3(1f, 2f, 1f));
            MovingCube("Inside_Test", hut.center, Vector3.one);
            var rules = new ProbeSceneRules { centreComponents = new List<string> { nameof(AudioSource) } };
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            using (var run = ProbeRun.Outdoor(scene, rules, new ProbeOutdoorSettings(), null, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var centres = run.Result.Accepted.Where(candidate => candidate.purpose == ProbeCandidatePurpose.MovingCentre).ToList();
                Assert.AreEqual(1, centres.Count, string.Join("; ", centres.Select(centre => centre.reason)));
                Assert.AreEqual(0f, (centres[0].position - kiosk.position).magnitude, 1e-3f);
                Assert.IsTrue(string.IsNullOrEmpty(centres[0].zone));
                Assert.IsTrue(ProbeDraft.OfOpenSpace(centres[0].purpose, centres[0].zone));
                var probes = run.Result.Accepted.Select(candidate => candidate.position).ToList();
                var hull = ProbeLayout.Hull.Build(probes.Select(position => new ProbeCandidate { position = position, status = ProbeCandidateStatus.Accepted }).ToList(),
                    Lightmapping.Tetrahedralize, new ProbeLayoutSettings().HullBucket);
                Assert.GreaterOrEqual(hull.Find(kiosk.position, out _), 0, "The kiosk is inside the probes");
            }
        }

        // Where a run's time went is said by stage, longest first, the figures in a stage's name not splitting it.
        [Test]
        public void TheTimeOfARunIsSaidByStage()
        {
            Assert.AreEqual("round # of #: pairs", ProbeRun.StageKey("round 12 of 40: pairs"));
            Assert.AreEqual("links between the probes", ProbeRun.StageKey("links between the probes"));
            var seconds = new Dictionary<string, double> { ["thinning"] = 2.04, ["reading the room's geometry"] = 31.5, ["round # of #: pairs"] = 7 };
            string note = ProbeRun.StageNote("the rooms", seconds);
            StringAssert.StartsWith("Time by stage, the rooms", note);
            Assert.Less(note.IndexOf("reading the room's geometry", System.StringComparison.Ordinal), note.IndexOf("round # of #: pairs", System.StringComparison.Ordinal));
            Assert.Less(note.IndexOf("round # of #: pairs", System.StringComparison.Ordinal), note.IndexOf("thinning", System.StringComparison.Ordinal));
            StringAssert.Contains("thinning 2.0 s", note);
            StringAssert.DoesNotContain("the other", note);

            // A long run names its longest stages and sums the rest.
            var many = Enumerable.Range(0, ProbeRun.StagesNamed + 3).ToDictionary(i => "stage " + (char)('a' + i), i => (double)(100 - i));
            string longNote = ProbeRun.StageNote("the open space", many);
            StringAssert.Contains("the other 3 stages 249.0 s", longNote);
            StringAssert.DoesNotContain("stage " + (char)('a' + ProbeRun.StagesNamed) + " ", longNote);
        }

        // A stage named before its work is told the time of that work, not the stage named after it: the tetrahedra of the final
        // set, held up here, are counted on its measure, and the last check of a room is made at its own stage. The measure
        // itself is a worker's: the editor gets its frames back while a room is measured.
        [Test]
        public void TheTimeOfWorkIsTheStagesNamedBeforeIt()
        {
            const string final = "coverage and leaks on the final set";
            const double held = .4;
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var settings = Settings();
            settings.Space.MaxCells = 1_500_000;
            var stages = new HashSet<string>();
            int mainThread = Thread.CurrentThread.ManagedThreadId;
            var measurementThreads = new List<int>();
            ProbeRun run = null;
            ProbeLayout.Tetrahedralizer heldUp = (Vector3[] positions, out int[] indices, out Vector3[] corners) =>
            {
                if (run.Stage != null)
                    stages.Add(run.Stage);
                if (run.Stage == final)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    SpinWait.SpinUntil(() => clock.Elapsed.TotalSeconds >= held);
                }
                Lightmapping.Tetrahedralize(positions, out indices, out corners);
            };
            using (run = new ProbeRun(scene, new ProbeSceneRules(), settings, new[] { "Area_A", "Area_B" }, heldUp))
            {
                run.FinalRoomMeasured = () => measurementThreads.Add(Thread.CurrentThread.ManagedThreadId);
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                CollectionAssert.Contains(stages, "Final check");
                Assert.AreEqual(2, measurementThreads.Count, "both rooms were measured on the final set");
                Assert.IsTrue(measurementThreads.All(thread => thread != mainThread), "a room's final measure holds no step of the main thread");
                string note = run.Result.Layout.Notes.Single(line => line.StartsWith("Time by stage, the rooms", System.StringComparison.Ordinal));
                var said = System.Text.RegularExpressions.Regex.Match(note, final + @" (\d+)[.,](\d) s");
                Assert.IsTrue(said.Success, note);
                Assert.GreaterOrEqual(int.Parse(said.Groups[1].Value) * 10 + int.Parse(said.Groups[2].Value), held * 10 - 1e-6, note);
            }
        }

        private Transform MovingCube(string name, Vector3 at, Vector3 size)
        {
            var cube = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            cube.name = name;
            cube.transform.position = at;
            cube.transform.localScale = size;
            cube.AddComponent<AudioSource>();
            Physics.SyncTransforms();
            return cube.transform;
        }

        [TestCase(ProbeOutdoorOptimizer.EnvelopeStage)]
        [TestCase(ProbeOutdoorOptimizer.ClearStage)]
        public void CancellingTheOutdoorRunLeavesNoResultAndTheNextRunFinishes(string stage)
        {
            OpenGround(out _);
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var settings = new ProbeOutdoorSettings { BuildNavMesh = false, MaxProbes = 1, MaxRounds = 1 };
            ProbeRun Start() => ProbeRun.Outdoor(scene, new ProbeSceneRules(), settings, null, Lightmapping.Tetrahedralize);
            using (var run = Start())
            {
                Pump(run, () =>
                {
                    if (run.Stage == stage)
                        run.Cancel();
                });
                Assert.IsTrue(run.Cancelled);
                Assert.IsNull(run.Error);
                Assert.IsNull(run.Result);
            }
            using (var retry = Start())
            {
                Pump(retry);
                Assert.IsNull(retry.Error);
                Assert.IsNotNull(retry.Result);
                var kept = retry.Result.Accepted.ToList();
                Assert.Greater(kept.Count, settings.MaxProbes, "the shell is protected even if it alone exceeds the budget");
                Assert.IsTrue(kept.All(p => p.reason.StartsWith(ProbeOutdoorOptimizer.EnvelopeReason)));
            }
        }

        [Test]
        public void ColliderOnlyStreetStillClearsProbesBeforePublishing()
        {
            bool hitTriggers = Physics.queriesHitTriggers;
            var ground = new GameObject("Clearance test ground");
            GameObject obstacle = null;
            var scene = ground.scene;
            try
            {
                Physics.queriesHitTriggers = true;
                ground.transform.position = World.MultiplyPoint3x4(new Vector3(0f, -.5f, 0f));
                ground.AddComponent<BoxCollider>().size = new Vector3(20f, 1f, 20f);
                Physics.SyncTransforms();
                var settings = new ProbeOutdoorSettings { BuildNavMesh = false };
                ProbeRun Start() => ProbeRun.Outdoor(scene, new ProbeSceneRules(), settings, new[] { ground.transform }, Lightmapping.Tetrahedralize);
                using var before = Start();
                Pump(before);
                Assert.IsNull(before.Error, before.Error);
                Assert.IsNull(before.Result.Geometry);
                Assert.IsNotEmpty(before.Result.Accepted);
                var from = before.Result.Accepted.First().position;

                obstacle = new GameObject("Clearance test trigger");
                obstacle.transform.position = from;
                var box = obstacle.AddComponent<BoxCollider>();
                box.isTrigger = true;
                box.size = Vector3.one * .4f;
                using var after = Start();
                Pump(after);
                Assert.IsNull(after.Error, after.Error);
                Assert.IsNull(after.Result.Geometry);
                Assert.IsNotEmpty(after.Result.Accepted);
                Assert.IsEmpty(after.Result.Layout.Points);
                Assert.IsTrue(after.Result.Layout.Notes.Any(note => note.Contains("moved out")));
                Assert.IsTrue(after.Result.Accepted.All(probe => Vector3.Distance(box.ClosestPoint(probe.position), probe.position) > .05f));            }
            finally
            {
                Physics.queriesHitTriggers = hitTriggers;
                Object.DestroyImmediate(obstacle);
                Object.DestroyImmediate(ground);
            }
        }

        // A level's street filed as a zone of its own under an open-ground container, as rooms are filed under buildings, and
        // two buildings each with a zone of one name.
        [Test]
        public void OpenSpaceTakesTheStreetFiledAsAZoneAndKeepsOutOfEveryRoomOfOneName()
        {
            var zone = OpenGround(out var hut);
            var street = Track(new GameObject("OutdoorArea"));
            var area = new GameObject("Area_0_0");
            area.transform.SetParent(street.transform, false);
            var ground = _ground;
            ground.transform.SetParent(area.transform, true);
            // The street is seen as well: as a room its box would be the whole ground.
            var road = new GameObject("Road");
            road.transform.SetParent(ground.transform, false);
            road.transform.localScale = new Vector3(6f, .05f, 6f);
            road.AddComponent<MeshFilter>().sharedMesh = zone.GetComponentInChildren<MeshFilter>().sharedMesh;
            road.AddComponent<MeshRenderer>().sharedMaterial = _material;
            var second = Track(Object.Instantiate(zone.gameObject));
            second.name = zone.name;
            second.transform.position += new Vector3(16f, 0f, 0f);
            Physics.SyncTransforms();
            var other = new Bounds(hut.center + new Vector3(16f, 0f, 0f), hut.size);

            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var rules = new ProbeSceneRules();
            Assert.IsNull(rules.ZoneOf(ground.transform));
            // The same inside a level filed as a zone of its own.
            var level = Track(new GameObject("Area_Level"));
            street.transform.SetParent(level.transform, true);
            Assert.IsNull(rules.ZoneOf(ground.transform));
            Assert.AreEqual("Area_Level", rules.ZoneOf(level.transform));
            street.transform.SetParent(null, true);
            Assert.IsFalse(ProbeSceneCapture.Zones(scene, rules).ContainsKey("Area_0_0"));
            using (var run = ProbeRun.Outdoor(scene, rules, new ProbeOutdoorSettings(), null, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var scope = run.Result.Outdoor.Scope;
                CollectionAssert.AreEqual(new[] { "Area_Hut", "Area_Hut" }, scope.InteriorNames);
                StringAssert.Contains("under no room", scope.From);
                var accepted = run.Result.Accepted.ToList();
                float floor = World.MultiplyPoint3x4(Vector3.zero).y;
                Assert.Greater(accepted.Count(candidate => candidate.position.y < floor + 3f), 10);
                hut.Expand(.01f);
                other.Expand(.01f);
                Assert.IsFalse(accepted.Any(candidate => hut.Contains(candidate.position) || other.Contains(candidate.position)));
                // No NavMesh: the huts' roofs are not ground.
                // The shell over the level's bounds aside.
                Assert.IsFalse(accepted.Any(candidate => candidate.position.y > hut.max.y && !candidate.reason.StartsWith(ProbeOutdoorOptimizer.EnvelopeReason)));
            }
        }

        // The level's own NavMesh, when it has one, is the open space: its box is the region, the rooms in it are left out.
        [Test]
        public void TheLevelsNavMeshLessTheRoomsIsTheOpenSpace()
        {
            OpenGround(out var hut);
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var origin = World.MultiplyPoint3x4(Vector3.zero);
            // A NavMesh over x, z 2..30 of the ground (two triangles), as a level's bots would walk.
            Vector3 a = origin + new Vector3(2f, 0f, 2f), b = origin + new Vector3(2f, 0f, 30f), c = origin + new Vector3(30f, 0f, 30f), d = origin + new Vector3(30f, 0f, 2f);
            var level = new List<ProbeTriangle> { new ProbeTriangle(a, b, c, Vector3.up, 0, false), new ProbeTriangle(a, c, d, Vector3.up, 0, false) };
            var scope = ProbeOutdoorScope.Read(scene, new ProbeSceneRules(), null, new ProbeOutdoorSettings(), level, "a test NavMesh");
            StringAssert.Contains("NavMesh (a test NavMesh, 2 triangles)", scope.From);
            Assert.AreEqual(a.x, scope.Region.min.x, .01f);
            Assert.AreEqual(c.x, scope.Region.max.x, .01f);
            Assert.AreEqual(c.z, scope.Region.max.z, .01f);
            CollectionAssert.AreEqual(new[] { "Area_Hut" }, scope.InteriorNames);
            // Without one, the colliders under no room as before.
            StringAssert.Contains("under no room", ProbeOutdoorScope.Read(scene, new ProbeSceneRules(), null, new ProbeOutdoorSettings()).From);
        }

        [Test]
        public void ALevelWithoutAPathfindingGraphHasNoNavMeshOfIt()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            Assert.IsEmpty(ProbeAstarCapture.Capture(scene, out string source));
            Assert.IsNull(source);
        }

        [Test]
        public void APathfindingGraphsUnwalkableNodesAreReadApartWhenAskedFor()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var holder = Track(new GameObject("Unwalkable graph fixture"));
            var graph = holder.AddComponent<VisibilityAstarFixture>();
            Vector3 a = new Vector3(6000f, 0f, 6000f), b = new Vector3(6000f, 0f, 6010f), c = new Vector3(6010f, 0f, 6010f), d = new Vector3(6010f, 0f, 6000f);
            var closed = new VisibilityAstarFixture.Node(a, c, d) { Walkable = false };
            graph.data.graphs = new[] { new VisibilityAstarFixture.Graph(new VisibilityAstarFixture.Tile(new VisibilityAstarFixture.Node(a, b, c), closed)) };

            Assert.AreEqual(1, ProbeAstarCapture.Capture(scene, typeof(VisibilityAstarFixture), out _).Count, "walkable nodes only by default");
            var unwalkable = new List<ProbeTriangle>();
            var walkable = ProbeAstarCapture.Capture(scene, typeof(VisibilityAstarFixture), out _, unwalkable);

            Assert.AreEqual(1, walkable.Count);
            Assert.AreEqual(0, walkable[0].source);
            Assert.AreEqual(1, unwalkable.Count);
            Assert.AreEqual(ProbeNavMeshCapture.Unwalkable, unwalkable[0].source);
            Assert.Greater(unwalkable[0].normal.y, .99f);
        }

        // Level_Plan: a second Recast graph with every node unwalkable lay over the bots' graph and closed every room's floor.
        [Test]
        public void AGraphWithNoWalkableNodeDoesNotCloseAnotherGraphsFloor()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var holder = Track(new GameObject("Switched off graph fixture"));
            var graph = holder.AddComponent<VisibilityAstarFixture>();
            Vector3 a = new Vector3(6000f, 0f, 6000f), b = new Vector3(6000f, 0f, 6010f), c = new Vector3(6010f, 0f, 6010f), d = new Vector3(6010f, 0f, 6000f);
            var off = new VisibilityAstarFixture.Graph(new VisibilityAstarFixture.Tile(new VisibilityAstarFixture.Node(a, b, c) { Walkable = false },
                new VisibilityAstarFixture.Node(a, c, d) { Walkable = false }));
            var bots = new VisibilityAstarFixture.Graph(new VisibilityAstarFixture.Tile(new VisibilityAstarFixture.Node(a, b, c),
                new VisibilityAstarFixture.Node(a, c, d) { Walkable = false }));
            graph.data.graphs = new[] { off, bots };

            var unwalkable = new List<ProbeTriangle>();
            var walkable = ProbeAstarCapture.Capture(scene, typeof(VisibilityAstarFixture), out string source, unwalkable);

            Assert.AreEqual(1, walkable.Count);
            Assert.AreEqual(1, unwalkable.Count, "only the walked graph's own unwalkable node");
            StringAssert.Contains("no walkable node left out", source);
        }

        [Test]
        public void OpenSpaceOfTheSelectedObjectsTakesARoomAsOpen()
        {
            var zone = OpenGround(out var hut);
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            using (var run = ProbeRun.Outdoor(scene, new ProbeSceneRules(), new ProbeOutdoorSettings(), new[] { zone }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var scope = run.Result.Outdoor.Scope;
                StringAssert.Contains("selected", scope.From);
                Assert.IsEmpty(scope.InteriorNames);
                Assert.AreEqual(hut.size.x, scope.Region.size.x, .01f);
                // The hut's roof is the only ground of the region, 6 m wide: one place gets its pair, and the check, finding the
                // roof outside two probes, adds pairs until it is inside them.
                Assert.GreaterOrEqual(run.Result.Accepted.Count(), 8);
                Assert.AreEqual(0, run.Result.Layout.Outside);
                // The hut is not static: lit by the probes, it gets a probe by it if it is outside them; the rest stand on its roof.
                Assert.IsTrue(run.Result.Accepted.Where(candidate => !candidate.reason.Contains("Hut was outside the probes")).All(candidate => candidate.position.y > hut.max.y));
            }
        }

        // The sun's shadow is looked at for a sun whose light is baked into the probes, not for a realtime one.
        [Test]
        public void TheSunsShadowIsLookedAtOnlyForASunInTheProbes()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var light = Track(new GameObject("Sun_Test")).AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 50f;
            light.shadowAngle = 2f;
            light.transform.rotation = Quaternion.Euler(45f, 90f, 0f);
            light.shadows = LightShadows.Soft;
            var settings = new ProbeOutdoorSettings();
            // The open scene's own sun would be taken first.
            var previousSun = RenderSettings.sun;
            RenderSettings.sun = light;
            try
            {
                CheckSun(scene, light, settings);
            }
            finally
            {
                RenderSettings.sun = previousSun;
            }
        }

        private static void CheckSun(UnityEngine.SceneManagement.Scene scene, Light light, ProbeOutdoorSettings settings)
        {

            light.lightmapBakeType = LightmapBakeType.Realtime;
            StringAssert.Contains("realtime", ProbeRun.Sun(scene, settings));
            Assert.AreEqual(Vector3.zero, settings.SunDirection);

            light.lightmapBakeType = LightmapBakeType.Baked;
            StringAssert.Contains("Sun_Test", ProbeRun.Sun(scene, settings));
            Assert.Less(Vector3.Angle(-light.transform.forward, settings.SunDirection), .01f);
            Assert.AreEqual(2f, settings.SunAngle);

            light.shadows = LightShadows.Hard;
            ProbeRun.Sun(scene, settings);
            Assert.AreEqual(0f, settings.SunAngle, "hard shadows bake no penumbra");
            var region = new Bounds(Vector3.zero, new Vector3(10f, 10f, 10f));
            var wider = ProbeRun.SunRegion(region, settings);
            Assert.IsTrue(wider.Contains(region.center + settings.SunDirection.normalized * (settings.SunFetch - 1f)), "read towards the sun");
            Assert.AreEqual(region.max.x, wider.max.x, 1e-3f, "not away from it");

            light.shadows = LightShadows.None;
            StringAssert.Contains("casts no shadows", ProbeRun.Sun(scene, settings));
            Assert.AreEqual(Vector3.zero, settings.SunDirection);
            Assert.AreEqual(region, ProbeRun.SunRegion(region, settings), "no sun: the region as it is");

            light.shadows = LightShadows.Soft;
            settings.EdgeSpacing = 0f;
            ProbeRun.Sun(scene, settings);
            Assert.AreEqual(Vector3.zero, settings.SunDirection, "the light's changes are off");
        }

        // The objects lit by the probes over a box, as a run takes them: their points in the scene, with the scene's geometry.
        private static List<ProbeReceiver> LitOver(UnityEngine.SceneManagement.Scene scene, ProbeBox box, ProbeSceneRules rules)
        {
            var region = new Bounds();
            region.SetMinMax(box.min - Vector3.one * 5f, box.max + new Vector3(5f, 60f, 5f));
            var lit = ProbeQuality.ReadLitObjects(scene, rules);
            return ProbeQuality.ObjectReceivers(lit.Points, box, ProbeSceneCapture.Capture(scene, region, rules).Sources, lit.LodSiblings);
        }

        // The objects lit by the probes over the region's footprint at any height; the hand-placed probes' root and an Exclude
        // area's objects are left out.
        [Test]
        public void ProbeUsersAreTakenAtAnyHeightAndExclusionsAreHonoured()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var origin = World.MultiplyPoint3x4(Vector3.zero);
            GameObject Lit(string name, Vector3 at)
            {
                var go = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
                go.name = name;
                go.transform.position = origin + at;
                return go;
            }
            Lit("Sign_UserTest", new Vector3(10f, 30f, 10f));
            Lit("Far_UserTest", new Vector3(40f, 1f, 10f));
            Lit("Custom_UserTest", new Vector3(8f, 1f, 8f)).GetComponent<Renderer>().lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.CustomProvided;
            var excluded = Lit("Excluded_UserTest", new Vector3(12f, 1f, 12f));
            var probes = Track(new GameObject("Probs"));
            Lit("Reference_UserTest", new Vector3(14f, 1f, 14f)).transform.SetParent(probes.transform, true);
            var areas = new ProbeAreaScope();
            areas.Excluded.Add(excluded.transform);
            var rules = new ProbeSceneRules().WithAreas(areas);
            var box = new ProbeBox(origin, origin + new Vector3(20f, 4f, 20f));
            var users = LitOver(scene, box, rules).Select(user => user.name).ToList();
            CollectionAssert.Contains(users, "Sign_UserTest", "30 m up, over the footprint");
            CollectionAssert.DoesNotContain(users, "Far_UserTest", "20 m past the footprint");
            CollectionAssert.DoesNotContain(users, "Excluded_UserTest");
            CollectionAssert.DoesNotContain(users, "Reference_UserTest");
            CollectionAssert.DoesNotContain(users, "Custom_UserTest", "its probe data is its own");
            // A skinned renderer marked Contribute GI is no lightmapped one: it takes the probes.
            var skinned = Track(new GameObject("Skinned_UserTest"));
            skinned.transform.position = origin + new Vector3(6f, 1f, 6f);
            var skin = skinned.AddComponent<SkinnedMeshRenderer>();
            skin.sharedMesh = Track(new Mesh { name = "Skinned_UserTest", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } });
            skin.localBounds = new Bounds(Vector3.zero, Vector3.one);
            UnityEditor.GameObjectUtility.SetStaticEditorFlags(skinned, UnityEditor.StaticEditorFlags.ContributeGI);
            CollectionAssert.Contains(LitOver(scene, box, rules).Select(user => user.name).ToList(), "Skinned_UserTest");
        }

        // A model's renderers are each checked where Unity samples their light, the middle of their own bounds, and share the model's
        // geometry as their own (a car's body and windows): none is lit through another part of the same model.
        [Test]
        public void AModelsRenderersLitByTheProbesShareTheirOwnGeometry()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var origin = World.MultiplyPoint3x4(Vector3.zero);
            var car = Track(new GameObject("Car_UserTest"));
            car.transform.position = origin + new Vector3(5f, 1f, 5f);
            var parts = new List<int>();
            foreach (var x in new[] { -1f, 0f, 1f })
            {
                var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
                part.name = "CarPart_UserTest";
                part.transform.SetParent(car.transform, false);
                part.transform.localPosition = new Vector3(x, 0f, 0f);
                parts.Add(part.GetComponent<Renderer>().SessionId());
            }
            var box = new ProbeBox(origin, origin + new Vector3(20f, 4f, 20f));
            var users = LitOver(scene, box, new ProbeSceneRules()).Where(user => user.name.Contains("_UserTest")).ToList();
            // Each renderer where Unity samples its light, the middle of its own bounds; the whole model its own geometry.
            Assert.AreEqual(3, users.Count);
            foreach (float x in new[] { -1f, 0f, 1f })
                Assert.IsTrue(users.Any(user => Vector3.Distance(car.transform.position + new Vector3(x, 0f, 0f), user.position) < 1e-4f));
            foreach (var user in users)
                CollectionAssert.AreEquivalent(parts, user.ownRenderers, "its three renderers are each one's own geometry");
        }

        // A wall piece and a prop beside it, each in its own object container of one building: two objects, neither the
        // other's own geometry (a prop's line to its probes still stops at the wall).
        [Test]
        public void APropBesideAWallUnderAnotherContainerIsNotTheWallsModel()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var origin = World.MultiplyPoint3x4(Vector3.zero);
            var building = Track(new GameObject("Building_UserTest"));
            building.transform.position = origin + new Vector3(5f, 1f, 5f);
            GameObject Part(string container, string name, float x)
            {
                var holder = new GameObject(container);
                holder.transform.SetParent(building.transform, false);
                var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
                part.name = name;
                part.transform.SetParent(holder.transform, false);
                part.transform.localPosition = new Vector3(x, 0f, 0f);
                return part;
            }
            var wall = Part("StaticModules", "Wall_UserTest", 0f);
            var prop = Part("DynamicProps", "Prop_UserTest", 1.1f);
            var box = new ProbeBox(origin, origin + new Vector3(20f, 4f, 20f));
            var users = LitOver(scene, box, new ProbeSceneRules());
            foreach (var piece in new[] { wall, prop })
                CollectionAssert.AreEquivalent(new[] { piece.GetComponent<Renderer>().SessionId() },
                    users.Single(user => user.name == piece.name).ownRenderers, piece.name);
        }

        [Test]
        public void OnlySpatialProbeUsersAreCollectedAboveCoverage()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var origin = World.MultiplyPoint3x4(Vector3.zero);
            MeshRenderer RendererAt(LightProbeUsage usage, int x)
            {
                var go = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
                go.name = "UsageTest_" + usage;
                go.transform.position = origin + new Vector3(x, 30f, 5f);
                var renderer = go.GetComponent<MeshRenderer>();
                renderer.lightProbeUsage = usage;
                return renderer;
            }

            RendererAt(LightProbeUsage.Off, 2);
            RendererAt(LightProbeUsage.CustomProvided, 6);
            var blend = RendererAt(LightProbeUsage.BlendProbes, 10);
            var anchor = Track(new GameObject("UsageTest_Anchor")).transform;
            anchor.position = blend.bounds.center + Vector3.forward;
            blend.probeAnchor = anchor;
            var proxy = RendererAt(LightProbeUsage.UseProxyVolume, 14);
            var box = new ProbeBox(origin, origin + new Vector3(20f, 4f, 20f));
            var rules = new ProbeSceneRules();
            List<(Vector3 point, string what)> Points() => LitOver(scene, box, rules).Select(user => (user.position, user.name))
                .Where(user => user.name.Contains("UsageTest_")).ToList();

            // A renderer without a proxy component falls back to its anchor or bounds.
            CollectionAssert.AreEquivalent(new[] { (anchor.position, blend.name), (proxy.bounds.center, proxy.name) }, Points());
            var volume = proxy.gameObject.AddComponent<LightProbeProxyVolume>();
            volume.boundingBoxMode = LightProbeProxyVolume.BoundingBoxMode.Custom;
            volume.originCustom = -Vector3.one * 2f;
            volume.sizeCustom = Vector3.one * 4f;
            // boundsGlobal is filled only once the volume renders: the box from its own settings.
            var bounds = new Bounds(proxy.transform.TransformPoint(volume.originCustom), Vector3.Scale(proxy.transform.lossyScale, volume.sizeCustom));
            Assert.AreEqual(bounds.center, ProbeRun.ProxyCorners(volume, proxy)[8]);
            var expected = new List<Vector3> { bounds.center };
            foreach (float x in new[] { bounds.min.x, bounds.max.x })
                foreach (float y in new[] { bounds.min.y, bounds.max.y })
                    foreach (float z in new[] { bounds.min.z, bounds.max.z })
                        expected.Add(new Vector3(x, y, z));
            CollectionAssert.AreEquivalent(expected, Points().Where(user => user.what == proxy.name).Select(user => user.point));
            // Its own geometry is no wall for its volume's points, nor for an anchored renderer's anchor.
            var users = LitOver(scene, box, rules);
            Assert.IsTrue(users.Where(user => user.name == proxy.name).All(user => user.ownRenderers.Contains(proxy.SessionId())));
            Assert.IsTrue(users.Where(user => user.name == blend.name).All(user => user.ownRenderers.Contains(blend.SessionId())));
        }

        // Automatic Local: the box of the renderer and of every renderer under it set to Use Proxy Volume, turned with the
        // volume; as in Unity, a child pointed at another volume is in it too.
        [Test]
        public void AnAutomaticLocalProxyVolumeKeepsItsTurnAndTakesItsRenderers()
        {
            var root = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            root.transform.SetPositionAndRotation(new Vector3(50f, 2f, 50f), Quaternion.Euler(0f, 45f, 0f));
            var renderer = root.GetComponent<MeshRenderer>();
            renderer.lightProbeUsage = LightProbeUsage.UseProxyVolume;
            var volume = root.AddComponent<LightProbeProxyVolume>();
            volume.boundingBoxMode = LightProbeProxyVolume.BoundingBoxMode.AutomaticLocal;
            var child = GameObject.CreatePrimitive(PrimitiveType.Cube);
            child.transform.SetParent(root.transform, false);
            child.transform.localPosition = new Vector3(1f, 0f, 0f);
            child.GetComponent<MeshRenderer>().lightProbeUsage = LightProbeUsage.UseProxyVolume;
            var other = Track(new GameObject("OtherVolume_Test"));
            other.AddComponent<LightProbeProxyVolume>();
            var stranger = GameObject.CreatePrimitive(PrimitiveType.Cube);
            stranger.transform.SetParent(root.transform, false);
            stranger.transform.localPosition = new Vector3(0f, 0f, 10f);
            var strangerRenderer = stranger.GetComponent<MeshRenderer>();
            strangerRenderer.lightProbeUsage = LightProbeUsage.UseProxyVolume;
            strangerRenderer.lightProbeProxyVolumeOverride = other;

            var corners = ProbeRun.ProxyCorners(volume, renderer);
            var local = corners.Select(corner => root.transform.InverseTransformPoint(corner)).ToArray();
            // The box in the volume's space: x -.5..1.5, y -.5...5, z -.5..10.5.
            Assert.AreEqual(-.5f, local.Min(p => p.x), 1e-4f);
            Assert.AreEqual(1.5f, local.Max(p => p.x), 1e-4f);
            Assert.AreEqual(-.5f, local.Min(p => p.z), 1e-4f);
            Assert.AreEqual(10.5f, local.Max(p => p.z), 1e-4f);
            Assert.AreEqual(.5f, local.Max(p => p.y), 1e-4f);
            Assert.AreEqual(root.transform.TransformPoint(new Vector3(.5f, 0f, 5f)).x, corners[8].x, 1e-4f);
        }

        // The ground filed as a room (a yard under a zone): a street area makes it open ground, wherever it lies.
        [Test]
        public void StreetAreaIsTheOpenSpaceWhereverItIsFiled()
        {
            OpenGround(out var hut);
            var yard = Track(new GameObject("Area_Yard"));
            _ground.transform.SetParent(yard.transform, true);
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var areas = new ProbeAreaScope();
            areas.Streets.Add(yard.transform);
            var rules = new ProbeSceneRules().WithAreas(areas);
            Assert.IsNull(rules.ZoneOf(_ground.transform), "A street is no room");
            Assert.AreEqual("Area_Yard", new ProbeSceneRules().ZoneOf(_ground.transform));
            using (var run = ProbeRun.Outdoor(scene, rules, new ProbeOutdoorSettings(), null, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var scope = run.Result.Outdoor.Scope;
                StringAssert.Contains("street areas", scope.From);
                CollectionAssert.AreEqual(new[] { "Area_Hut" }, scope.InteriorNames);
                Assert.Greater(run.Result.Accepted.Count(), 10);
                hut.Expand(.01f);
                Assert.IsFalse(run.Result.Accepted.Any(candidate => hut.Contains(candidate.position)));
            }
        }

        // An excluded box keeps the open space's probes out like a room; an excluded object is not read at all.
        [Test]
        public void ExcludedAreaKeepsProbesOutAndIsNotRead()
        {
            OpenGround(out _);
            var origin = World.MultiplyPoint3x4(Vector3.zero);
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var areas = new ProbeAreaScope();
            var box = new Bounds(origin + new Vector3(30f, 1f, 30f), new Vector3(8f, 6f, 8f));
            areas.ExcludedBoxes.Add(box);
            var rules = new ProbeSceneRules().WithAreas(areas);
            using (var run = ProbeRun.Outdoor(scene, rules, new ProbeOutdoorSettings(), null, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                Assert.Contains("an excluded box", run.Result.Outdoor.Scope.InteriorNames);
                Assert.IsFalse(run.Result.Accepted.Any(candidate => box.Contains(candidate.position)));
            }
            areas.Excluded.Add(_ground.transform);
            Assert.IsTrue(rules.WithAreas(areas).IsIgnored(_ground.transform));
            // A place on the ground away from the hut, whose walls would otherwise be counted.
            var away = origin + new Vector3(32f, 0f, 32f);
            var spot = new ProbeBox(away - Vector3.one, away + Vector3.one);
            Assert.Greater(ProbeColliderCapture.Capture(scene, new Bounds(_ground.transform.position, Vector3.one * 50f), new ProbeSceneRules()).Triangles
                .Count(triangle => triangle.Bounds.Intersects(spot)), 0);
            Assert.AreEqual(0, ProbeColliderCapture.Capture(scene, new Bounds(_ground.transform.position, Vector3.one * 50f), rules.WithAreas(areas)).Triangles
                .Count(triangle => triangle.Bounds.Intersects(spot)));
        }

        // A room area: an object holding no zone is a room of its own; one holding zones names a group of rooms.
        [Test]
        public void RoomAreaMakesAnObjectARoomUnlessItHoldsRooms()
        {
            var shop = Track(new GameObject("Shop_Test"));
            var counter = new GameObject("Counter");
            counter.transform.SetParent(shop.transform, false);
            var block = Track(new GameObject("Block_Test"));
            var flat = new GameObject("Area_Flat");
            flat.transform.SetParent(block.transform, false);
            var areas = new ProbeAreaScope();
            areas.Rooms.Add(shop.transform);
            areas.Rooms.Add(block.transform);
            var rules = new ProbeSceneRules().WithAreas(areas);
            Assert.AreEqual("Shop_Test", rules.ZoneOf(counter.transform));
            Assert.IsFalse(rules.IsZone(block.transform));
            Assert.AreEqual("Area_Flat", rules.ZoneOf(flat.transform));
            Assert.IsNull(new ProbeSceneRules().ZoneOf(counter.transform), "Without the area the shop is no room");
        }

        // Without a baked NavMesh one is built from the colliders, for the player, and its pieces on roofs are left out.
        [Test]
        public void OpenSpaceWithoutABakedNavMeshBuildsOne()
        {
            if (!ProbeNavMeshCapture.Available)
                Assert.Ignore("No AI module in this project.");
            OpenGround(out var hut);
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            using (var run = ProbeRun.Outdoor(scene, new ProbeSceneRules(), new ProbeOutdoorSettings(), null, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var outdoor = run.Result.Outdoor;
                Assert.IsTrue(outdoor.NavMeshBuilt);
                Assert.Greater(outdoor.NavMeshTriangles, 0);
                Assert.IsTrue(run.Result.Layout.Notes.Any(note => note.Contains("built from the colliders")), string.Join("\n", run.Result.Layout.Notes));
                Assert.IsTrue(outdoor.Surface.Seeded);
                Assert.IsFalse(run.Result.Accepted.Any(candidate => candidate.position.y > hut.max.y && !candidate.reason.StartsWith(ProbeOutdoorOptimizer.EnvelopeReason)),
                    "The hut's roof is a piece of its own");
            }
            // Dropped again: the scene keeps no NavMesh of the run.
            Assert.AreEqual(0, ProbeNavMeshCapture.Capture(new Bounds(_ground.transform.position, Vector3.one * 40f)).Count);
        }

        // As the tab runs it: the editor has its frames between the steps, and Unity builds the NavMesh on its own threads.
        [UnityTest]
        public System.Collections.IEnumerator TheNavMeshBuiltBetweenTheEditorsFramesIsTheOneBuiltInOneCall()
        {
            if (!ProbeNavMeshCapture.Available)
                Assert.Ignore("No AI module in this project.");
            OpenGround(out _);
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            // Deliver the fixture's creation/property events before the run starts observing scene changes.
            yield return null;
            yield return null;
            var triangles = new List<int>();
            foreach (bool inSteps in new[] { false, true })
            {
                // No tile of the build before is taken over.
                ProbeNavMeshBuild.ForgetKept();
                ProbeRun.NavMeshInSteps = inSteps;
                using (var run = ProbeRun.Outdoor(scene, new ProbeSceneRules(), new ProbeOutdoorSettings(), null, Lightmapping.Tetrahedralize))
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    while (run.Advance())
                    {
                        Assert.Less(watch.Elapsed.TotalSeconds, 120.0, "the run did not finish: " + run.Stage);
                        yield return null;
                    }
                    Assert.IsNull(run.Error, run.Error);
                    Assert.IsTrue(run.Result.Outdoor.NavMeshBuilt);
                    triangles.Add(run.Result.Outdoor.NavMeshTriangles);
                }
                Assert.AreEqual(0, ProbeNavMeshBuild.Alive, "the build's data went with it");
            }
            Assert.AreEqual(triangles[0], triangles[1]);
        }

        [Test]
        public void OpenSpaceWithoutACollisionToStandOnIsAnError()
        {
            var empty = Track(new GameObject("Nothing_Test"));
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (UvtLog.Current >= UvtLog.Level.Warning && UvtLog.IsCategoryEnabled(UvtLog.Category.General))
                LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("no collider"));
            using (var run = ProbeRun.Outdoor(scene, new ProbeSceneRules(), new ProbeOutdoorSettings(), new[] { empty.transform }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                StringAssert.Contains("no collider", run.Error);
                Assert.IsNull(run.Result);
            }
        }

        [Test]
        public void AGridOverTheLimitSaysSoByItsType()
        {
            // What a run with several zones takes as "go room by room" when its size estimate let the shared grid through.
            var bounds = new Bounds(Vector3.zero, Vector3.one);
            Assert.Throws<ProbeGridTooLargeException>(() => new ProbeVoxelGrid(bounds, .05f, 10));
            Assert.DoesNotThrow(() => new ProbeVoxelGrid(bounds, .05f, 10_000));
        }

        [Test]
        public void SettingsAreCopiedWhenTheRunStarts()
        {
            var settings = Settings();
            var copy = settings.Copy();
            settings.Space.CellSize = 1f;
            settings.Margin = 9f;

            Assert.AreEqual(.05f, copy.Space.CellSize);
            Assert.AreEqual(.3f, copy.Margin);
            Assert.AreEqual(settings.Space.PoseHeight, copy.Space.PoseHeight);
        }

        private static ProbeRunSettings Settings() => new ProbeRunSettings { Margin = .3f, ProxyMaxSize = 0f };

        private static void Pump(ProbeRun run, System.Action afterStep = null)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (run.Advance())
            {
                afterStep?.Invoke();
                Assert.Less(watch.Elapsed.TotalSeconds, 300.0, "the run did not finish: " + run.Stage);
                Thread.Sleep(1);
            }
        }

        // One object per source: zone / container / object, a mesh of its triangles in world space and a collider of the same.
        private UnityEngine.SceneManagement.Scene Spawn(ProbeTestGeometry geometry)
        {
            var triangles = geometry.Triangles;
            var zones = new Dictionary<string, Transform>();
            var containers = new Dictionary<(Transform, bool), Transform>();
            for (int source = 0; source < geometry.Sources.Count; source++)
            {
                var described = geometry.Sources[source];
                string zoneName = described.area ?? "Outside_Test";
                if (!zones.TryGetValue(zoneName, out var zone))
                {
                    zone = Track(new GameObject(zoneName)).transform;
                    zones.Add(zoneName, zone);
                }
                if (!containers.TryGetValue((zone, described.architecture), out var container))
                {
                    container = new GameObject(described.architecture ? "StaticModules" : "StaticProps").transform;
                    container.SetParent(zone, false);
                    containers.Add((zone, described.architecture), container);
                }

                var vertices = new List<Vector3>();
                foreach (var triangle in triangles.Where(triangle => triangle.source == source))
                {
                    bool flipped = Vector3.Dot(Vector3.Cross(triangle.b - triangle.a, triangle.c - triangle.a), triangle.normal) < 0f;
                    vertices.Add(triangle.a);
                    vertices.Add(flipped ? triangle.c : triangle.b);
                    vertices.Add(flipped ? triangle.b : triangle.c);
                }
                if (vertices.Count == 0)
                    continue;
                var mesh = Track(new Mesh { name = described.group });
                mesh.SetVertices(vertices);
                mesh.SetTriangles(Enumerable.Range(0, vertices.Count).ToArray(), 0);
                mesh.RecalculateBounds();

                var node = new GameObject(described.group);
                node.transform.SetParent(container, false);
                node.AddComponent<MeshFilter>().sharedMesh = mesh;
                node.AddComponent<MeshRenderer>().sharedMaterial = _material;
                node.AddComponent<MeshCollider>().sharedMesh = mesh;
            }
            return zones.Values.First().gameObject.scene;
        }

        private T Track<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }
    }
}
