using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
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
            Assert.AreEqual(reference.candidates.Count, faster.candidates.Count);
            for (int i = 0; i < reference.candidates.Count; i++)
            {
                Assert.AreEqual(reference.candidates[i].position, faster.candidates[i].position, $"candidate {i}");
                Assert.AreEqual(reference.candidates[i].status, faster.candidates[i].status, $"candidate {i}: {faster.candidates[i].check}");
                Assert.AreEqual(reference.candidates[i].check, faster.candidates[i].check, $"candidate {i}");
            }
            foreach (var (a, b) in new[] { (reference.report, faster.report), (reference.final, faster.final) })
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
        }

        private static (List<ProbeCandidate> candidates, ProbeLayoutReport report, ProbeLayoutReport final) Layout(bool reference)
        {
            ProbeLayout.ReferenceLookup = reference;
            try
            {
                var scene = ProbeTestGeometry.Rooms(Matrix4x4.TRS(new Vector3(10f, 1f, -5f), Quaternion.Euler(0f, 37f, 0f), Vector3.one));
                var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A", "Area_B" }, scene.WorldBounds(.3f),
                    ProbeSpaceSettings.Prone(), CancellationToken.None);
                var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None, out var geometry);
                var settings = new ProbeLayoutSettings();
                var report = ProbeLayout.Run(space, geometry, scene.Sources, candidates, new ProbeCandidateSettings(), settings, Lightmapping.Tetrahedralize);
                var final = reference
                    ? ProbeLayout.MeasureAt(report.Points, geometry, scene.Sources, report.DoorLeaves, candidates, settings, Lightmapping.Tetrahedralize)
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
