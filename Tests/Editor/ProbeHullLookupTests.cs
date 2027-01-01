using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // The lookup of Unity's tetrahedra is made lazily and reused on an unchanged set. These compare it with the lookup as it was
    // (every cell of every box filled on each build, nothing reused): the same tetrahedron, the same corner probes and the same
    // float weights for every point, and the same layout and report for whole calculations.
    public sealed class ProbeHullLookupTests
    {
        [TearDown]
        public void Reference() => ProbeLayout.ReferenceLookup = false;

        // A dense room kilometres from the origin with a few probes tens of metres off (long tetrahedra over many cells), a corridor
        // half a metre wide, and two floors on one footprint, one over the other.
        private static IEnumerable<TestCaseData> Sets()
        {
            var room = new List<Vector3>();
            for (int x = 0; x < 6; x++)
                for (int y = 0; y < 3; y++)
                    for (int z = 0; z < 5; z++)
                        room.Add(new Vector3(1800f + x * 1.3f + .07f * y, 40f + y * 1.1f, -2400f + z * 1.7f + .05f * x));
            // Far enough to stretch tetrahedra over thousands of cells, near enough for the filled lookup to be made at all.
            room.Add(new Vector3(1760f, 20f, -2360f));
            room.Add(new Vector3(1850f, 70f, -2430f));
            room.Add(new Vector3(1770f, 75f, -2440f));
            yield return new TestCaseData(room, true).SetName("Large coordinates and level-wide tetrahedra");

            var corridor = new List<Vector3>();
            for (int i = 0; i < 24; i++)
                foreach (float side in new[] { 0f, .5f })
                    foreach (float height in new[] { .3f, 2.4f })
                        corridor.Add(new Vector3(i * .9f, height, side + .01f * (i % 3)));
            yield return new TestCaseData(corridor, false).SetName("Corridor half a metre wide");

            var floors = new List<Vector3>();
            for (int x = 0; x < 5; x++)
                for (int z = 0; z < 4; z++)
                    foreach (float y in new[] { .2f, 2.7f, 3.1f, 5.8f })
                        floors.Add(new Vector3(x * 2f + .1f * z, y, z * 2.5f));
            yield return new TestCaseData(floors, false).SetName("Two floors on one footprint");
        }

        [TestCaseSource(nameof(Sets))]
        public void LazyLookupFindsWhatTheFilledOneFinds(List<Vector3> positions, bool longTetrahedra)
        {
            var probes = positions.Select(position => new ProbeCandidate { position = position, status = ProbeCandidateStatus.Accepted }).ToList();
            var eager = ProbeLayout.Hull.Build(probes, Lightmapping.Tetrahedralize, 1f, eager: true);
            var lazy = ProbeLayout.Hull.Build(probes, Lightmapping.Tetrahedralize, 1f);
            Assert.AreEqual(eager.Tetrahedra.Count, lazy.Tetrahedra.Count);

            // Inside, on the probes, on the middles of edges and faces (where tetrahedra meet and the first match decides), and
            // outside the hull.
            var points = new List<Vector3>();
            foreach (var tetrahedron in eager.Tetrahedra)
            {
                points.Add((tetrahedron[0] + tetrahedron[1] + tetrahedron[2] + tetrahedron[3]) / 4f);
                points.Add((tetrahedron[0] + tetrahedron[1]) / 2f);
                points.Add((tetrahedron[1] + tetrahedron[2] + tetrahedron[3]) / 3f);
            }
            points.AddRange(positions);
            var bounds = new Bounds(positions[0], Vector3.zero);
            foreach (var position in positions)
                bounds.Encapsulate(position);
            var random = new System.Random(7);
            for (int i = 0; i < 400; i++)
                points.Add(bounds.min - Vector3.one + Vector3.Scale(bounds.size + 2f * Vector3.one,
                    new Vector3((float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble())));

            int inside = 0;
            foreach (var point in points)
            {
                int a = eager.Find(point, out var wa);
                int b = lazy.Find(point, out var wb);
                Assert.AreEqual(a, b, $"tetrahedron at {point:F4}");
                if (a < 0)
                    continue;
                inside++;
                CollectionAssert.AreEqual(eager.Vertices[a], lazy.Vertices[b]);
                for (int k = 0; k < 4; k++)
                    Assert.AreEqual(BitConverter.SingleToInt32Bits(wa[k]), BitConverter.SingleToInt32Bits(wb[k]), $"weight {k} at {point:F4}");
            }
            Assert.Greater(inside, eager.Tetrahedra.Count, "most points are inside");
            // Where tetrahedra are long the filled lookup holds cells no point falls in; the lazy one only those asked about.
            if (longTetrahedra)
                Assert.Less(lazy.Cells, eager.Cells, "the lazy lookup fills only the cells it was asked about");
        }

        // Points over the whole of a large set, each in a cell of its own: past the first cells the lookup goes by blocks of cells,
        // the wide tetrahedra apart. The tetrahedra are no real triangulation: many overlap, so the first match decides.
        [Test]
        public void ManyCellsFindWhatTheFilledLookupFinds()
        {
            var random = new System.Random(11);
            float Next(float from, float to) => from + (float)random.NextDouble() * (to - from);
            var positions = new List<Vector3>();
            for (int i = 0; i < 700; i++)
            {
                // Mostly a few metres across, one in twenty over the whole set.
                float reach = i % 20 == 0 ? 25f : Next(.5f, 4f);
                var middle = i % 20 == 0 ? Vector3.zero : new Vector3(Next(-25f, 25f), Next(-6f, 6f), Next(-25f, 25f));
                for (int corner = 0; corner < 4; corner++)
                    positions.Add(middle + new Vector3(Next(-reach, reach), Next(-reach, reach) * .4f, Next(-reach, reach)));
            }
            var probes = positions.Select(position => new ProbeCandidate { position = position, status = ProbeCandidateStatus.Accepted }).ToList();
            var indices = Enumerable.Range(0, positions.Count).ToArray();
            var eager = ProbeLayout.Hull.Build(probes, indices, positions.ToArray(), 1f, eager: true);
            var lazy = ProbeLayout.Hull.Build(probes, indices, positions.ToArray());

            int inside = 0;
            for (int i = 0; i < 4000; i++)
            {
                var point = new Vector3(Next(-30f, 30f), Next(-10f, 10f), Next(-30f, 30f));
                int found = eager.Find(point, out var expected);
                Assert.AreEqual(found, lazy.Find(point, out var weights), $"tetrahedron at {point:F4}");
                Assert.AreEqual(expected, weights, $"weights at {point:F4}");
                if (found >= 0)
                    inside++;
            }
            Assert.Greater(inside, 400);
            Assert.Greater(lazy.Cells, 1000);
        }

        [Test]
        public void AnUnchangedSetIsTetrahedralizedOnce()
        {
            int calls = 0;
            ProbeLayout.Tetrahedralizer counting = (Vector3[] positions, out int[] indices, out Vector3[] output) =>
            {
                calls++;
                Lightmapping.Tetrahedralize(positions, out indices, out output);
            };
            var probes = Sets().Skip(1).First().Arguments[0] is List<Vector3> corridor
                ? corridor.Select(position => new ProbeCandidate { position = position, status = ProbeCandidateStatus.Accepted }).ToList() : null;
            var memo = new ProbeLayout.HullMemo();
            var first = memo.Get(probes, counting, 1f);
            Assert.AreSame(first, memo.Get(new List<ProbeCandidate>(probes), counting, 1f));
            Assert.AreEqual(1, calls);

            probes[3].position += Vector3.up * .01f;
            Assert.AreNotSame(first, memo.Get(probes, counting, 1f), "a probe moved");
            probes.RemoveAt(5);
            memo.Get(probes, counting, 1f);
            (probes[0], probes[1]) = (probes[1], probes[0]);
            memo.Get(probes, counting, 1f);
            Assert.AreEqual(4, calls, "a removed probe and another order are another set");
        }

        // A whole layout of two rooms, then their final check measured on the set prepared once: both the same as with the
        // lookup as it was.
        [Test]
        public void LayoutAndFinalCheckAreTheSameAsBefore()
        {
            var reference = Layout(true);
            var faster = Layout(false);
            AssertSame(reference.candidates, faster.candidates);
            AssertSame(reference.report, faster.report);
            AssertSame(reference.final, faster.final);
        }

        // A large check goes on beside the main thread once it has Unity's tetrahedra, which are made on the main thread only: the
        // same layout as with every check done in its step.
        [Test]
        public void ALayoutWithItsChecksBesideTheMainThreadIsTheSame()
        {
            var plain = Layout(false);
            int main = Thread.CurrentThread.ManagedThreadId, aside = 0;
            var elsewhere = new HashSet<int>();
            IEnumerable<string> Aside(Action work)
            {
                aside++;
                var running = Task.Run(() =>
                {
                    lock (elsewhere)
                        elsewhere.Add(Thread.CurrentThread.ManagedThreadId);
                    work();
                });
                while (!running.IsCompleted)
                    yield return null;
                running.GetAwaiter().GetResult();
            }
            var (scene, space, candidates, geometry) = Rooms();
            var settings = new ProbeLayoutSettings { AsideProbes = 0 };
            var report = new ProbeLayoutReport();
            ProbeLayout.Tetrahedralizer onMain = (Vector3[] positions, out int[] indices, out Vector3[] output) =>
            {
                Assert.AreEqual(main, Thread.CurrentThread.ManagedThreadId);
                Lightmapping.Tetrahedralize(positions, out indices, out output);
            };
            var room = ProbeLayout.ReadRoom(space, geometry, scene.Sources, settings);
            int waits = ProbeLayout.Steps(room, candidates, new ProbeCandidateSettings(), onMain, report, Aside).Count(step => step == null);

            Assert.Greater(aside, 1);
            Assert.Greater(waits, 0);
            CollectionAssert.DoesNotContain(elsewhere, main);
            AssertSame(plain.candidates, candidates);
            AssertSame(plain.report, report);
        }

        private static void AssertSame(List<ProbeCandidate> expected, List<ProbeCandidate> actual)
        {
            Assert.AreEqual(expected.Count, actual.Count);
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.AreEqual(expected[i].position, actual[i].position, $"candidate {i}");
                Assert.AreEqual(expected[i].status, actual[i].status, $"candidate {i}: {actual[i].check}");
                Assert.AreEqual(expected[i].check, actual[i].check, $"candidate {i}");
            }
        }

        private static void AssertSame(ProbeLayoutReport a, ProbeLayoutReport b)
        {
            Assert.AreEqual(a.Thinned, b.Thinned);
            Assert.AreEqual(a.Optimized, b.Optimized);
            Assert.AreEqual(a.AddedCoverage, b.AddedCoverage);
            Assert.AreEqual(a.AddedIsolation, b.AddedIsolation);
            Assert.AreEqual(a.Tetrahedra, b.Tetrahedra);
            Assert.AreEqual(a.Stretched, b.Stretched);
            Assert.AreEqual(a.EdgesThroughWalls, b.EdgesThroughWalls);
            Assert.AreEqual(a.Outside, b.Outside);
            Assert.AreEqual(a.Leaking, b.Leaking);
            Assert.AreEqual(BitConverter.SingleToInt32Bits(a.MaxLeak), BitConverter.SingleToInt32Bits(b.MaxLeak));
            Assert.AreEqual(BitConverter.SingleToInt32Bits(a.MeanLeak), BitConverter.SingleToInt32Bits(b.MeanLeak));
            CollectionAssert.AreEqual(a.Edges, b.Edges);
            CollectionAssert.AreEqual(a.Points.Select(point => (point.inside, BitConverter.SingleToInt32Bits(point.leak), point.worst)),
                b.Points.Select(point => (point.inside, BitConverter.SingleToInt32Bits(point.leak), point.worst)));
            CollectionAssert.AreEqual(a.Notes, b.Notes);
        }

        // The final check measures each room on the links of the whole set against the walls round that room: a link through the
        // wall two rooms share is met in both, and is one link of the rooms put together.
        [Test]
        public void ALinkThroughTheWallTwoRoomsShareIsCountedOnce()
        {
            var random = new System.Random(3);
            var probes = new List<ProbeCandidate>();
            foreach (float x in new[] { -4f, -1.5f, 1.5f, 4f })
                foreach (float y in new[] { 0f, 2f })
                    foreach (float z in new[] { 0f, 2f })
                        probes.Add(new ProbeCandidate { status = ProbeCandidateStatus.Accepted, position = new Vector3(x, y, z) + Vector3.one * ((float)random.NextDouble() * .1f) });
            var settings = new ProbeLayoutSettings();
            var set = ProbeLayout.Prepare(probes, settings, Lightmapping.Tetrahedralize);
            var sources = new[] { new ProbeGeometrySource { kind = ProbeGeometryClass.Architecture, architecture = true } };
            ProbeLayoutReport Between(params float[] walls)
            {
                var triangles = new List<ProbeTriangle>();
                foreach (float x in walls)
                    ProbeColliderCapture.AddBox(triangles, new Vector3(x, 1f, 1f), new Vector3(.2f, 20f, 20f), Matrix4x4.identity);
                return ProbeLayout.MeasureAt(new ProbeUsePoint[0], new ProbeGeometryIndex(triangles.ToArray(), CancellationToken.None), sources, new string[0], set, settings);
            }

            // Two rooms side by side: the wall at 0 is both rooms', each has another of its own.
            var left = Between(-2.7f, 0f);
            var right = Between(0f, 2.7f);
            int whole = Between(-2.7f, 0f, 2.7f).EdgesThroughWalls;
            Assert.Greater(left.EdgesThroughWalls + right.EdgesThroughWalls, whole, "some links cross the wall both rooms have");
            var rooms = new List<ProbeRoomRun> { new ProbeRoomRun { Final = left }, new ProbeRoomRun { Final = right } };
            Assert.AreEqual(whole, ProbeRun.LinksThroughWalls(rooms));

            // Stopped before its final check, a room has the links of its own calculation: other links than the set's.
            rooms.Add(new ProbeRoomRun { Layout = new ProbeLayoutReport { EdgesThroughWalls = 5 }, Refined = new ProbeLayoutReport { EdgesThroughWalls = 2 } });
            Assert.AreEqual(whole + 2, ProbeRun.LinksThroughWalls(rooms));
        }

        // Two rooms turned and moved in the world, with what the generator puts in them.
        private static (ProbeTestGeometry scene, ProbeSpaceAnalysis space, List<ProbeCandidate> candidates, ProbeGeometryIndex geometry) Rooms()
        {
            var scene = ProbeTestGeometry.Rooms(Matrix4x4.TRS(new Vector3(10f, 1f, -5f), Quaternion.Euler(0f, 37f, 0f), Vector3.one));
            var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A", "Area_B" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None, out var geometry);
            return (scene, space, candidates, geometry);
        }

        private static (List<ProbeCandidate> candidates, ProbeLayoutReport report, ProbeLayoutReport final) Layout(bool reference)
        {
            ProbeLayout.ReferenceLookup = reference;
            try
            {
                var (scene, space, candidates, geometry) = Rooms();
                var settings = new ProbeLayoutSettings();
                var report = ProbeLayout.Run(space, geometry, scene.Sources, candidates, new ProbeCandidateSettings(), settings, Lightmapping.Tetrahedralize);
                // The reference: the room's own places measured straight on the probes, with no set prepared.
                var final = reference
                    ? ProbeLayout.Measure(space, geometry, scene.Sources, candidates, settings, Lightmapping.Tetrahedralize)
                    : ProbeLayout.MeasureAt(report.Points, geometry, scene.Sources, report.DoorLeaves, ProbeLayout.Prepare(candidates, settings, Lightmapping.Tetrahedralize), settings);
                return (candidates, report, final);
            }
            finally
            {
                ProbeLayout.ReferenceLookup = false;
            }
        }
    }
}
