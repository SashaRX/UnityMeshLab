using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public sealed class ProbeRunReportTests
    {
        [Test]
        public void TheReportNamesTheSceneTheRoomsAndEveryCandidate()
        {
            var result = Result(out _);
            var lines = ProbeRunReport.Lines(result, new ProbeRunSettings());

            StringAssert.EndsWith("Assets/Flat.unity", lines[0]);
            Assert.AreEqual("rooms: Area_A", lines[1]);
            Assert.IsTrue(lines.Any(line => line.StartsWith("asked for: ")));
            Assert.IsTrue(lines.Any(line => line.StartsWith("Grid ")));
            Assert.IsTrue(lines.Any(line => line.StartsWith("grid origin ")));
            Assert.IsTrue(lines.Any(line => line.StartsWith("colliders that stop the player: ")));
            Assert.AreEqual(result.Candidates.Count, lines.Count(line => line.StartsWith("#")));
            StringAssert.StartsWith($"#{result.Candidates.Count - 1} ", lines[lines.Count - 1]);
            Assert.IsFalse(lines.Any(line => line.StartsWith("the scene was changed")));
        }

        [Test]
        public void AStaleOrInterruptedRunSaysSo()
        {
            var result = Result(out _);
            result.Interrupted = true;
            var lines = ProbeRunReport.Lines(result, null, default, true);

            Assert.IsTrue(lines.Any(line => line.StartsWith("the scene was changed")));
            Assert.IsTrue(lines.Any(line => line.StartsWith("the run was stopped part-way")));
            Assert.IsFalse(lines.Any(line => line.StartsWith("asked for: ")));
        }

        // Rooms and the open space after them (graphify, PR 880): one header and one stale note for the report of both, and the
        // joined layout counts both halves.
        [Test]
        public void TheReportOfRoomsAndOpenSpaceHasOneHeaderAndCountsBoth()
        {
            var rooms = Result(out _);
            rooms.Layout = new ProbeLayoutReport { Merged = 2, Thinned = 1, AddedCoverage = 4, DoorLeaves = { "Door_A" } };
            var open = Result(out _);
            open.Layout = new ProbeLayoutReport { Merged = 3, Thinned = 5, AddedCoverage = 1, DoorLeaves = { "Gate", "Door_A" } };
            var both = rooms.WithOpenSpace(open);

            var lines = ProbeRunReport.Lines(both, null, default, true);

            Assert.AreEqual(1, lines.Count(line => line.EndsWith("Assets/Flat.unity")), string.Join("\n", lines));
            Assert.AreEqual(1, lines.Count(line => line.StartsWith("the scene was changed")));
            Assert.AreEqual(5, both.Layout.Merged);
            Assert.AreEqual(6, both.Layout.Thinned);
            Assert.AreEqual(5, both.Layout.AddedCoverage);
            CollectionAssert.AreEquivalent(new[] { "Door_A", "Gate" }, both.Layout.DoorLeaves);
        }

        // The rooms are measured before the open space's probes stand beside them: a doorway's place outside the rooms' probes alone
        // is inside the whole set, and the joined result goes by the whole set's measure.
        [Test]
        public void ThePlacesOfTheRoomsAreAsTheWholeSetFoundThem()
        {
            ProbeUsePoint Place(float x, bool inside, float leak = 0f, string name = null) =>
                new ProbeUsePoint { position = new Vector3(x, 0f, 0f), zone = "Area_A", inside = inside, leak = leak, name = name };
            var rooms = Result(out _);
            rooms.Layout = new ProbeLayoutReport { Points = { Place(1f, false), Place(2f, false), Place(3f, true, .4f), Place(4f, true), Place(5f, false, name: "Barrel") } };
            var open = Result(out _);
            open.Layout = new ProbeLayoutReport { Points = { new ProbeUsePoint { position = new Vector3(9f, 0f, 0f), zone = "Open space", inside = true } } };
            open.Quality = new ProbeQualityReport();
            open.Quality.Problems.Add((new ProbeReceiver { position = new Vector3(2f, 0f, 0f), zone = "Area_A" }, false, 0f, -1));
            open.Quality.Problems.Add((new ProbeReceiver { position = new Vector3(4f, 0f, 0f), zone = "Area_A" }, true, .3f, -1));
            // A room beside it has a place at the same point: its fault does not stand in for this room's.
            open.Quality.Problems.Add((new ProbeReceiver { position = new Vector3(2f, 0f, 0f), zone = "Area_B" }, true, .2f, -1));
            // The same place of another zone, and an object's: neither is the room's place.
            open.Quality.Problems.Add((new ProbeReceiver { position = new Vector3(1f, 0f, 0f), zone = "Open space" }, false, 0f, -1));
            open.Quality.Problems.Add((new ProbeReceiver { position = new Vector3(3f, 0f, 0f), zone = "Area_A", name = "Barrel" }, false, 0f, -1));

            var both = rooms.WithOpenSpace(open);

            CollectionAssert.AreEqual(new[] { true, false, true, true, false, true }, both.Layout.Points.Select(point => point.inside));
            CollectionAssert.AreEqual(new[] { 0f, 0f, 0f, .3f, 0f, 0f }, both.Layout.Points.Select(point => point.leak));
            Assert.AreEqual(2, both.Layout.Outside, "the place outside the whole set and the object's own");
            Assert.AreEqual(1, both.Layout.Leaking);
            Assert.AreEqual(.3f, both.Layout.MaxLeak);
            Assert.AreEqual(.05f, both.Layout.MeanLeak, 1e-5f);
            Assert.IsFalse(rooms.Layout.Points[0].inside, "the rooms' own half keeps its measure");

            // Nothing measured the whole set: the rooms' places stay as they came out.
            open.Quality = null;
            CollectionAssert.AreEqual(rooms.Layout.Points.Concat(open.Layout.Points), rooms.WithOpenSpace(open).Layout.Points);
        }

        // The rooms' capture is not the geometry around the open space's probes (Codex, PR 880): a click or an Inspect on a result of
        // both goes by the scene, as it does for rooms calculated one at a time.
        [Test]
        public void OnlyARunOfOneGridKeepsTheGeometryAroundEveryProbe()
        {
            var geometry = new ProbeGeometryIndex(System.Array.Empty<ProbeTriangle>(), CancellationToken.None);
            var rooms = Result(out _);
            rooms.Geometry = geometry;
            Assert.AreSame(geometry, rooms.WholeGeometry);
            Assert.IsNull(rooms.WithOpenSpace(Result(out _)).WholeGeometry);
            rooms.Rooms = new List<ProbeRoomRun>();
            Assert.IsNull(rooms.WholeGeometry);
        }

        [Test]
        public void ARunByRoomsLeavesOutTheLastRoomsSpace()
        {
            var result = Result(out _);
            result.Rooms = new List<ProbeRoomRun> { new ProbeRoomRun { Zone = "Area_A", Result = result.Candidates } };
            var lines = ProbeRunReport.Lines(result, null);

            Assert.IsFalse(lines.Any(line => line.StartsWith("grid origin ") || line.StartsWith("colliders that stop") || line.StartsWith("not enclosed: ")), string.Join("\n", lines));
            Assert.AreEqual(result.Candidates.Count, lines.Count(line => line.StartsWith("#")));
        }

        [Test]
        public void AnOpeningWithoutAWayThroughIsListedWithTheCollidersInIt()
        {
            var result = Result(out var scene);
            var space = result.Analysis;
            Assert.That(space.ShellPortals, Is.Not.Empty);
            // The doorway between the two rooms is walked through: it is not reported.
            Assert.That(space.Portals, Is.Not.Empty);
            Assert.That(ProbeRunReport.BlockedOpenings(space, result.Colliders).Count, Is.LessThan(space.ShellPortals.Count));

            // No way through any of them: each wall opening is reported, with what stands in it.
            space.Portals.Clear();
            var blocked = ProbeRunReport.BlockedOpenings(space, result.Colliders);
            Assert.AreEqual(space.ShellPortals.Count, blocked.Count);
            Assert.IsTrue(blocked.All(line => line.Contains(" ↔ ") && line.Contains("colliders in it: ")));
            Assert.IsTrue(ProbeRunReport.Lines(result, null).Any(line => line.StartsWith("opening closed to the player: ")));
            Assert.IsTrue(ProbeRunReport.BlockedOpenings(space, null).All(line => line.Contains("none (")));
        }

        [Test]
        public void CollidersNearABoxAreNamedOnce()
        {
            var colliders = new ProbeColliderCapture.Result
            {
                Triangles = new[]
                {
                    new ProbeTriangle(new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f), Vector3.forward, 0, false),
                    new ProbeTriangle(new Vector3(1f, 0f, 0f), new Vector3(1f, 1f, 0f), new Vector3(0f, 1f, 0f), Vector3.forward, 0, false),
                    new ProbeTriangle(new Vector3(9f, 0f, 0f), new Vector3(10f, 0f, 0f), new Vector3(9f, 1f, 0f), Vector3.forward, 1, false),
                },
                Names = new List<string> { "Door", "Far" },
            };
            var box = new Bounds(new Vector3(.5f, .5f, .2f), new Vector3(1f, 1f, .2f));

            CollectionAssert.AreEqual(new[] { "Door" }, ProbeRunReport.CollidersNear(colliders, box, .3f, 6));
            CollectionAssert.AreEqual(new[] { "Door", "Far" }, ProbeRunReport.CollidersNear(colliders, box, 20f, 6));
            CollectionAssert.AreEqual(new[] { "Door" }, ProbeRunReport.CollidersNear(colliders, box, 20f, 1));
            Assert.IsEmpty(ProbeRunReport.CollidersNear(null, box, 20f, 6));
        }

        [Test]
        public void TheReportIsWrittenAsOneFilePerScene()
        {
            string folder = Path.Combine(Path.GetTempPath(), "MeshLabProbeReportTests-" + System.Guid.NewGuid().ToString("N"));
            try
            {
                string first = ProbeRunReport.Write(folder, "Assets/A/B.unity", new[] { "one", "two" });
                string second = ProbeRunReport.Write(folder, "Assets/A_B.unity", new[] { "three" });

                Assert.AreNotEqual(first, second);
                StringAssert.EndsWith(".txt", first);
                CollectionAssert.AreEqual(new[] { "one", "two" }, File.ReadAllLines(first));
                Assert.AreEqual(first, ProbeRunReport.Write(folder, "Assets/A/B.unity", new[] { "again" }));
                CollectionAssert.AreEqual(new[] { "again" }, File.ReadAllLines(first));
            }
            finally
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
            }
        }

        // What stands around an unenclosed place is read from the scene in steps (ReadNear) and listed under the place by the
        // lines made after it, with no scene in hand: the report a job writes on its worker is the report of one call.
        [Test]
        public void TheRenderersAroundAnUnenclosedPlaceAreReadInStepsAndListedUnderIt()
        {
            var result = Result(out _);
            result.Analysis.Leaks.Clear();
            var place = new Vector3(500f, 500f, 500f);
            result.Analysis.Leaks.Add(new ProbeSpaceLeak { bounds = new Bounds(place, Vector3.one), cells = 3, zone = "Area_A" });
            var root = new GameObject("Report_NearTest");
            try
            {
                var near = new GameObject("Near", typeof(MeshRenderer));
                near.transform.SetParent(root.transform, false);
                near.transform.position = place;
                // More renderers than a step looks at, none of them at the place.
                for (int i = 0; i < 600; i++)
                {
                    var far = new GameObject("Far " + i, typeof(MeshRenderer));
                    far.transform.SetParent(root.transform, false);
                    far.transform.position = place + Vector3.right * (50f + i);
                }

                ProbeRunReport.Near read = null;
                int steps = 0;
                using (var reading = ProbeRunReport.ReadNear(result, root.scene, value => read = value))
                {
                    while (reading.MoveNext())
                        steps++;
                }
                Assert.IsNotNull(read);
                Assert.GreaterOrEqual(steps, 3, "the root's renderers listed, then a few hundred a step");

                var lines = ProbeRunReport.LinesWith(result, null, read);
                int at = lines.FindIndex(line => line.StartsWith("not enclosed: Area_A"));
                Assert.GreaterOrEqual(at, 0, string.Join("\n", lines));
                StringAssert.StartsWith("  near: MeshRenderer Report_NearTest/Near: active, enabled, its path not read by the run", lines[at + 1]);
                Assert.IsFalse(lines.Any(line => line.Contains("Report_NearTest/Far")));
                // In one call: the same report under its first line (the time).
                CollectionAssert.AreEqual(lines.Skip(1).ToList(), ProbeRunReport.Lines(result, null, root.scene).Skip(1).ToList());
                Assert.IsTrue(ProbeRunReport.LinesWith(result, null, read, true)
                    .Any(line => line.StartsWith("  near, as the scene is now: MeshRenderer Report_NearTest/Near")));

                // No scene open: the part is left out.
                ProbeRunReport.Near none = read;
                using (var reading = ProbeRunReport.ReadNear(result, default, value => none = value))
                {
                    while (reading.MoveNext())
                    {
                        // Nothing to read.
                    }
                }
                Assert.IsNull(none);
                Assert.IsFalse(ProbeRunReport.LinesWith(result, null, null).Any(line => line.Contains("Report_NearTest")));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private static ProbeRunResult Result(out ProbeTestGeometry scene)
        {
            scene = ProbeTestGeometry.Rooms(Matrix4x4.identity);
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f), ProbeSpaceSettings.Prone(), CancellationToken.None);
            var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None, out _);
            return new ProbeRunResult
            {
                ScenePath = "Assets/Flat.unity", Zones = new[] { "Area_A" }, Analysis = space, Candidates = candidates, Sources = scene.Sources,
                Colliders = new ProbeColliderCapture.Result { Triangles = scene.Triangles, Names = scene.Sources.Select(source => source.path).ToList() },
            };
        }

        // The whole set by the common measure leads the report, under its first line: its counts, the player's problem places
        // room by room and the objects with a problem.
        [Test]
        public void TheWholeSetsMeasureLeadsTheReport()
        {
            var result = Result(out _);
            var bare = ProbeRunReport.Lines(result, new ProbeRunSettings());
            Assert.IsFalse(bare.Contains(ProbeRunReport.QualityTitle), "a result with no measure of the whole set has no block of it");

            var quality = new ProbeQualityReport
            {
                Probes = 40, ProbesInColliders = 2, ClosePairs = 5, Players = 200, PlayersOutside = 1, PlayersLeaking = 3, Objects = 4, ObjectsOutside = 1, ObjectsLeaking = 1,
            };
            quality.Problems.Add((new ProbeReceiver { position = Vector3.zero, zone = "Area_B" }, true, .3f, 0));
            quality.Problems.Add((new ProbeReceiver { position = Vector3.zero, zone = "Area_A" }, false, 0f, -1));
            quality.Problems.Add((new ProbeReceiver { position = Vector3.zero, zone = "Area_A" }, true, .2f, 0));
            quality.Problems.Add((new ProbeReceiver { position = Vector3.zero, zone = "Area_A" }, true, .5f, 0));
            quality.Problems.Add((new ProbeReceiver { position = new Vector3(1f, 2f, 3f), name = "Crate" }, true, .4f, 0));
            quality.Problems.Add((new ProbeReceiver { position = new Vector3(4f, 5f, 6f), name = "Lamp" }, false, 0f, -1));
            result.Quality = quality;
            result.QualityCheck = new ProbeQualityCheck { Sources = result.Sources };

            var lines = ProbeRunReport.Lines(result, new ProbeRunSettings());
            StringAssert.EndsWith("Assets/Flat.unity", lines[0]);
            Assert.AreEqual(ProbeRunReport.QualityTitle, lines[1]);
            Assert.AreEqual($"probes: 40; in colliders 2; pairs closer than {UiNumber.Of(ProbeQualityReport.PairDistance, "0.#")} m: 5", lines[2]);
            Assert.AreEqual("places of the player: 200; outside the probes 1 (0.5 %), light from behind a wall 3 (1.5 %)", lines[3]);
            Assert.AreEqual("objects lit by the probes: 4; outside the probes 1 (25.0 %), light from behind a wall 1 (25.0 %)", lines[4]);
            Assert.AreEqual("places of the player, Area_A: outside the probes 1, light from behind a wall 2", lines[5], "the room with most first");
            Assert.AreEqual("places of the player, Area_B: outside the probes 0, light from behind a wall 1", lines[6]);
            StringAssert.StartsWith("object Lamp at ", lines[7], "outside the probes before a leak");
            StringAssert.EndsWith(": outside the probes", lines[7]);
            StringAssert.StartsWith("object Crate at ", lines[8]);
            StringAssert.EndsWith($": light from behind a wall 0.40, most of it past {result.Sources[0].path}", lines[8]);
            Assert.AreEqual("", lines[9]);
            // The rest is the report as it was.
            CollectionAssert.AreEqual(bare.Skip(1).ToList(), lines.Skip(10).ToList());
        }

        // A report is sent and compared: the numbers of one written under a system with a decimal comma are those of any other,
        // and the system's own way of writing them is back after it.
        [Test]
        public void TheReportIsTheSameWhateverTheSystemsLanguage()
        {
            var result = Result(out _);
            result.Seconds = 12.3;
            var before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
                var expected = ProbeRunReport.Lines(result, new ProbeRunSettings());
                var stats = ProbeDebugView.Stats(result);
                var russian = new CultureInfo("ru-RU");
                CultureInfo.CurrentCulture = russian;
                CollectionAssert.AreEqual(expected.Skip(1).ToList(), ProbeRunReport.Lines(result, new ProbeRunSettings()).Skip(1).ToList(), "all but the time");
                CollectionAssert.AreEqual(stats, ProbeDebugView.Stats(result));
                CollectionAssert.Contains(expected, "time: 12.3 s");
                Assert.AreSame(russian, CultureInfo.CurrentCulture);
            }
            finally { CultureInfo.CurrentCulture = before; }
        }

        [Test]
        public void TheWholeSetsMeasureListsSoManyObjectsAndCountsTheRest()
        {
            var quality = new ProbeQualityReport { Probes = 8, Objects = ProbeRunReport.QualityListed + 2, ObjectsLeaking = ProbeRunReport.QualityListed + 2 };
            for (int i = 0; i < ProbeRunReport.QualityListed + 2; i++)
                quality.Problems.Add((new ProbeReceiver { position = Vector3.right * i, name = "Object " + i }, true, .2f + i * .01f, 7));

            // No sources given, or a wall's index outside them: the object is listed without the surface.
            var lines = ProbeRunReport.QualityLines(quality, null);
            Assert.AreEqual(ProbeRunReport.QualityListed, lines.Count(line => line.StartsWith("object ")));
            Assert.IsFalse(lines.Any(line => line.Contains("most of it past")));
            StringAssert.StartsWith($"object Object {ProbeRunReport.QualityListed + 1} at ", lines.First(line => line.StartsWith("object ")), "the heaviest leak first");
            Assert.AreEqual("and 2 more objects with a problem", lines[lines.Count - 2]);
            Assert.AreEqual("", lines[lines.Count - 1]);
            // No player's place in the measure: no share of none.
            Assert.IsTrue(lines.Contains("places of the player: 0; outside the probes 0, light from behind a wall 0"));
        }
    }
}
