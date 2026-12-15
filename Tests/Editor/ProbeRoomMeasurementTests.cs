using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // A new optimizer is the full-measure oracle: none of its room points have a measurement to reuse. The reused optimizer
    // must agree on the actual interpolation and guard verdict, not just on whether an old tetrahedron is still Delaunay.
    public sealed class ProbeRoomMeasurementTests
    {
        private static readonly Vector3[] Cube = Enumerable.Range(0, 8).Select(i =>
            new Vector3((i & 1) * 2f, ((i >> 1) & 1) * 2f, ((i >> 2) & 1) * 2f)).ToArray();
        private static readonly Vector3 Capsule = new Vector3(.7f, .6f, .4f);
        private static readonly Vector3 Far = new Vector3(30f, 30f, 30f);
        private static readonly int[] Split = { 0, 7, 1, 3, 0, 7, 3, 2, 0, 7, 2, 6, 0, 7, 6, 4, 0, 7, 4, 5, 0, 7, 5, 1 };

        // These are two valid splits of a co-spherical cube. Reordering the input or adding a remote point can make a
        // tetrahedralizer break the tie differently. The delegate makes that transition deterministic on every Unity version.
        private static void CubeSplit(Vector3[] input, out int[] indices, out Vector3[] positions)
        {
            positions = input;
            bool flip = !input[0].Equals(Cube[0]) || input.Contains(Far);
            indices = Split.Select(i => Array.IndexOf(input, Cube[flip ? i ^ 1 : i])).ToArray();
        }

        private static ProbeGeometryIndex Wall()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int source = scene.Source("", true, "Short wall", 2f, .01f);
            scene.Quad(new Vector3(1f, 0f, 0f), new Vector3(1f, .7f, 0f),
                new Vector3(1f, .7f, 1f), new Vector3(1f, 0f, 1f), source);
            return scene.Build();
        }

        private static ProbeOutdoorOptimizer Optimizer(ProbeGeometryIndex geometry, IEnumerable<Vector3> capsules,
            ProbeLayout.Tetrahedralizer tetrahedralize) => new ProbeOutdoorOptimizer(null, geometry, null,
                new ProbeOutdoorSettings(), tetrahedralize, Array.Empty<Vector3>(), CancellationToken.None,
                roomUsePoints: capsules.Select(point => new ProbeUsePoint { position = point, zone = "Room" }));

        [TestCase(false)]
        [TestCase(true)]
        public void AChangedCosphericalSplitIsMeasuredEvenOutsideTheInsertionCavity(bool remoteInsertion)
        {
            var geometry = Wall();
            var probes = Cube.ToList();
            var optimizer = Optimizer(geometry, new[] { Capsule }, CubeSplit);
            optimizer.Measure(probes);
            var before = optimizer.ComposeChecks[0].Snapshot();
            Assert.That(before.leak, Is.EqualTo(.05f).Within(1e-5f));
            Assert.That(before.Fails, Is.False);

            if (remoteInsertion)
            {
                Assert.That(ProbeOutdoorOptimizer.InCircumsphere(before.corners, Far), Is.False);
                probes.Add(Far);
            }
            else
                probes.Reverse();

            var quality = AssertFullMeasure(optimizer, geometry, new[] { Capsule }, probes, CubeSplit, "changed split");
            Assert.That(optimizer.ComposeChecks[0].leak, Is.EqualTo(.35f).Within(1e-5f));
            Assert.That(optimizer.ComposeChecks[0].Fails, Is.True, "the same 0.1 LeakTolerance now rejects this room point");
            Assert.That(quality.RoomCapsulesLeaking, Is.EqualTo(1));

            if (remoteInsertion)
                Assert.That(probes.Remove(Far), Is.True, "take the actual inserted probe back out");
            else
                probes.Reverse();
            AssertFullMeasure(optimizer, geometry, new[] { Capsule }, probes, CubeSplit, "rollback");
            AssertMeasurement(before, optimizer.ComposeChecks[0], "rollback restores every measured field");
        }

        [Test]
        public void RestoringAPlaceAfterTakingTheProbeBackMatchesAFullMeasure()
        {
            var geometry = Wall();
            var probes = Cube.ToList();
            var optimizer = Optimizer(geometry, new[] { Capsule }, CubeSplit);
            optimizer.Measure(probes);
            var point = optimizer.ComposeChecks[0];
            var saved = point.Snapshot();
            var savedCorners = saved.corners.ToArray();

            probes.Add(Far);
            optimizer.Measure(probes);
            Assert.That(point.Fails, Is.True, "the attempted set really changed the room measurement");
            CollectionAssert.AreEqual(savedCorners, saved.corners, "the snapshot owns its corners");
            Assert.That(probes.Remove(Far), Is.True);
            point.Restore(saved);

            var full = Optimizer(geometry, new[] { Capsule }, CubeSplit);
            full.Measure(probes);
            AssertMeasurement(full.ComposeChecks[0], point, "restored place versus fresh full measure");
            AssertFullMeasure(optimizer, geometry, new[] { Capsule }, probes, CubeSplit, "next measure after restore");
        }

        [Test]
        public void APointOnASharedFaceUsesTheSameFirstTetrahedronAsTheFullMeasure()
        {
            bool reverse = false;
            void Tetrahedra(Vector3[] input, out int[] indices, out Vector3[] positions)
            {
                positions = input;
                var order = Enumerable.Range(0, Split.Length / 4);
                if (reverse) order = order.Reverse();
                indices = order.SelectMany(t => Split.Skip(t * 4).Take(4)).ToArray();
            }
            var capsules = new[] { Vector3.one, new Vector3(1f, 1f + 1e-5f, 1f) };
            var optimizer = Optimizer(null, capsules, Tetrahedra);
            optimizer.Measure(Cube);
            var before = optimizer.ComposeChecks[0].corners.ToArray();
            reverse = true;

            AssertFullMeasure(optimizer, null, capsules, Cube, Tetrahedra, "same tetrahedra in another order");
            CollectionAssert.AreNotEqual(before, optimizer.ComposeChecks[0].corners,
                "even when the old tetrahedron still exists, the full lookup can select another on a shared face");
        }

        [Test]
        public void LosingAndRecoveringTheHullClearsEveryOldMeasurement()
        {
            void Tetrahedra(Vector3[] input, out int[] indices, out Vector3[] positions)
            {
                if (input.All(point => point.y == 0f))
                {
                    positions = input;
                    indices = Array.Empty<int>();
                    return;
                }
                CubeSplit(input, out indices, out positions);
            }
            var geometry = Wall();
            var capsules = new[] { Capsule, new Vector3(5f, .6f, .4f) };
            var optimizer = Optimizer(geometry, capsules, Tetrahedra);
            AssertFullMeasure(optimizer, geometry, capsules, Cube, Tetrahedra, "initial hull");
            AssertFullMeasure(optimizer, geometry, capsules, Cube.Take(3).ToArray(), Tetrahedra, "three probes");
            Assert.That(optimizer.ComposeChecks.All(point => !point.inside && point.leak == 0f && point.leakCorner == -1), Is.True);
            AssertFullMeasure(optimizer, geometry, capsules, Cube.Reverse().ToArray(), Tetrahedra, "recovered hull");
            var flat = new[] { Vector3.zero, Vector3.right, Vector3.forward, Vector3.right + Vector3.forward };
            AssertFullMeasure(optimizer, geometry, capsules, flat, Tetrahedra, "four coplanar probes, no tetrahedra");
            Assert.That(optimizer.ComposeChecks.All(point => !point.inside && point.leak == 0f && point.leakCorner == -1), Is.True);
            AssertFullMeasure(optimizer, geometry, capsules, Array.Empty<Vector3>(), Tetrahedra, "empty hull");
            AssertFullMeasure(optimizer, geometry, capsules, Cube, Tetrahedra, "restored hull");
        }

        // The same tetrahedra with each one's corners in another order: the exact-corner reuse misses, the place is measured
        // again in the new order, bit for bit as a fresh measure, and every line to a probe is one it has met: no ray.
        [Test]
        public void TheSameTetrahedronWithItsCornersTurnedCastsNoNewLine()
        {
            bool turned = false;
            void Tetrahedra(Vector3[] input, out int[] indices, out Vector3[] positions)
            {
                CubeSplit(input, out indices, out positions);
                if (!turned)
                    return;
                var order = indices;
                indices = Enumerable.Range(0, order.Length).Select(i => order[i - i % 4 + (i % 4 + 1) % 4]).ToArray();
            }
            var geometry = Wall();
            var optimizer = Optimizer(geometry, new[] { Capsule }, Tetrahedra);
            optimizer.Measure(Cube);
            var before = optimizer.ComposeChecks[0].corners.ToArray();
            Assert.That(optimizer.ComposeChecks[0].leak, Is.GreaterThan(0f), "a probe behind the wall: a line is cast");
            long rays = optimizer.WallRays;
            Assert.That(rays, Is.GreaterThan(0));

            turned = true;
            AssertFullMeasure(optimizer, geometry, new[] { Capsule }, Cube, Tetrahedra, "corners turned");
            CollectionAssert.AreNotEqual(before, optimizer.ComposeChecks[0].corners, "the exact-corner reuse missed");
            CollectionAssert.AreEquivalent(before, optimizer.ComposeChecks[0].corners, "the same tetrahedron");
            Assert.That(optimizer.WallRays, Is.EqualTo(rays), "no line cast again");
        }

        // A probe put in by the place: its new tetrahedron is measured as a fresh one, and a line is cast to each probe it
        // has not met before, to none it has.
        [Test]
        public void ANewProbeByAPlaceCastsLinesOnlyToTheProbesItHasNotMet()
        {
            var geometry = Wall();
            var probes = Cube.ToList();
            var optimizer = Optimizer(geometry, new[] { Capsule }, UnityEditor.Lightmapping.Tetrahedralize);
            optimizer.Measure(probes);
            var met = new HashSet<Vector3>(optimizer.ComposeChecks[0].corners);
            long rays = optimizer.WallRays;

            probes.Add(Capsule + new Vector3(.05f, .02f, .03f));
            AssertFullMeasure(optimizer, geometry, new[] { Capsule }, probes, UnityEditor.Lightmapping.Tetrahedralize, "a probe put in");
            var now = optimizer.ComposeChecks[0].corners;
            Assert.That(now, Does.Contain(probes[probes.Count - 1]), "the place's tetrahedron changed");
            Assert.That(optimizer.WallRays - rays, Is.EqualTo(now.Distinct().Count(corner => !met.Contains(corner))),
                "a line to each new probe only");
        }

        [Test]
        public void IncrementalAndFullMeasurementsAgreeOnUnitysCosphericalGrid()
        {
            var geometry = Wall();
            var capsules = new[] { Capsule, Vector3.one, new Vector3(1f, 1f + 1e-5f, 1f), new Vector3(-.2f, .5f, .5f) };
            var probes = Enumerable.Range(0, 27).Select(i => new Vector3(i % 3, (i / 3) % 3, i / 9)).ToList();
            var original = probes.ToArray();
            var optimizer = Optimizer(geometry, capsules, UnityEditor.Lightmapping.Tetrahedralize);
            void Check(string stage) => AssertFullMeasure(optimizer, geometry, capsules, probes, UnityEditor.Lightmapping.Tetrahedralize, stage);

            Check("grid");
            probes.Reverse();
            Check("same grid reordered");
            probes.Add(Far);
            Check("remote insertion");
            Assert.IsTrue(probes.Remove(Far));
            Check("insertion rolled back");
            Assert.IsTrue(probes.Remove(Vector3.one));
            Check("centre removed");
            probes[0] += new Vector3(.031f, -.017f, .023f);
            Check("probe moved");
            probes.Clear();
            probes.AddRange(original);
            Check("original set restored");
        }

        [Test]
        public void IncrementalAndFullMeasurementsAgreeAfterRandomInsertDeleteMoveAndRollback()
        {
            var random = new System.Random(29);
            Vector3 Next() => new Vector3((float)random.NextDouble() * 2f, (float)random.NextDouble() * 2f, (float)random.NextDouble() * 2f);
            var geometry = Wall();
            var capsules = Enumerable.Range(0, 160).Select(_ => Next()).ToArray();
            var probes = Cube.Concat(Enumerable.Range(0, 40).Select(_ => Next())).ToList();
            var optimizer = Optimizer(geometry, capsules, UnityEditor.Lightmapping.Tetrahedralize);
            AssertFullMeasure(optimizer, geometry, capsules, probes, UnityEditor.Lightmapping.Tetrahedralize, "initial random set");
            for (int trial = 0; trial < 8; trial++)
            {
                var before = probes.ToArray();
                probes.RemoveAt(random.Next(8, probes.Count));
                probes.Add(Next());
                probes[random.Next(8, probes.Count)] = Next();
                AssertFullMeasure(optimizer, geometry, capsules, probes, UnityEditor.Lightmapping.Tetrahedralize, $"trial {trial}");
                probes.Clear();
                probes.AddRange(before);
                AssertFullMeasure(optimizer, geometry, capsules, probes, UnityEditor.Lightmapping.Tetrahedralize, $"rollback {trial}");
            }
        }

        private static ProbeOutdoorOptimizer.Quality AssertFullMeasure(ProbeOutdoorOptimizer optimizer, ProbeGeometryIndex geometry,
            IEnumerable<Vector3> capsules, IReadOnlyCollection<Vector3> probes, ProbeLayout.Tetrahedralizer tetrahedralize, string stage)
        {
            var actual = optimizer.Measure(probes);
            var full = Optimizer(geometry, capsules, tetrahedralize);
            var expected = full.Measure(probes);
            Assert.That(actual, Is.EqualTo(expected), stage + ": every Quality field");
            for (int i = 0; i < full.ComposeChecks.Count; i++)
                AssertMeasurement(full.ComposeChecks[i], optimizer.ComposeChecks[i], $"{stage}, capsule {i}");
            return actual;
        }

        private static void AssertMeasurement(ProbeOutdoorOptimizer.Place expected, ProbeOutdoorOptimizer.Place actual, string context)
        {
            Assert.That(actual.inside, Is.EqualTo(expected.inside), context + ": inside");
            Assert.That(actual.Fails, Is.EqualTo(expected.Fails), context + ": guard verdict");
            Assert.That(actual.leak, Is.EqualTo(expected.leak), context + ": leak");
            Assert.That(actual.score, Is.EqualTo(expected.score), context + ": score");
            Assert.That(actual.sunError, Is.EqualTo(expected.sunError), context + ": sun error");
            Assert.That(actual.skyError, Is.EqualTo(expected.skyError), context + ": sky error");
            Assert.That(actual.sunBlend, Is.EqualTo(expected.sunBlend), context + ": sun blend");
            Assert.That(actual.leakCorner, Is.EqualTo(expected.leakCorner), context + ": heaviest corner");
            Assert.That(actual.leakHit, Is.EqualTo(expected.leakHit), context + ": wall hit");
            Assert.That(actual.leakFace, Is.EqualTo(expected.leakFace), context + ": wall face");
            Assert.That(actual.leakSlab, Is.EqualTo(expected.leakSlab), context + ": slab");
            CollectionAssert.AreEqual(expected.corners, actual.corners, context + ": ordered corners");
        }
    }
}
