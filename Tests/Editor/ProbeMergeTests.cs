using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeMergeTests
    {
        private static ProbeCandidate Probe(float x, float y = .5f, float z = 0f,
            ProbeCandidatePurpose purpose = ProbeCandidatePurpose.OutdoorLow, string reason = "merge test") => new ProbeCandidate
        {
            position = new Vector3(x, y, z), purpose = purpose, reason = reason, status = ProbeCandidateStatus.Accepted,
        };

        private static ProbeOutdoorSettings Settings() => new ProbeOutdoorSettings { MergeRounds = 1, PrunePutBacks = 1 };

        // Spacing tests have no measurement places. They exercise Merge itself without depending on Unity's choice of
        // Delaunay tetrahedra; quality tests below supply valid tetrahedra made only from the current input probes.
        private static void NoTetrahedra(Vector3[] input, out int[] indices, out Vector3[] positions)
        {
            indices = Array.Empty<int>();
            positions = input;
        }

        private static ProbeOutdoorOptimizer Optimizer(ProbeOutdoorSettings settings, IEnumerable<Vector3> rooms = null,
            ProbeGeometryIndex geometry = null, ProbeOutdoorSurface surface = null, ProbeLayout.Tetrahedralizer tetrahedralize = null) =>
            new ProbeOutdoorOptimizer(surface, geometry, null, settings, tetrahedralize ?? NoTetrahedra, rooms, CancellationToken.None);

        private static void Merge(ProbeOutdoorOptimizer optimizer, List<ProbeCandidate> probes)
        {
            foreach (string _ in optimizer.Merge(probes)) { }
        }

        private static Vector3[] Accepted(IEnumerable<ProbeCandidate> probes) => probes
            .Where(probe => probe.status == ProbeCandidateStatus.Accepted).Select(probe => probe.position).ToArray();

        private static void AssertSpacing(IEnumerable<ProbeCandidate> probes, ProbeOutdoorSettings settings, IEnumerable<Vector3> rooms = null)
        {
            var positions = Accepted(probes).Concat(rooms ?? Enumerable.Empty<Vector3>()).ToArray();
            for (int i = 0; i < positions.Length; i++)
                for (int j = i + 1; j < positions.Length; j++)
                    Assert.That(Vector3.Distance(positions[i], positions[j]), Is.GreaterThanOrEqualTo(settings.DuplicateDistance - 1e-5f),
                        $"accepted probes {i} and {j} must stay apart");
        }

        [TestCase(0f, false)]
        [TestCase(.2f, false)]
        [TestCase(.249f, false)]
        [TestCase(.25f, true)]
        [TestCase(.251f, true)]
        public void MergeRespectsDistanceToFixedRoomProbes(float distance, bool allowed)
        {
            var settings = Settings();
            var probes = new List<ProbeCandidate> { Probe(0f), Probe(1f) };
            var original = Accepted(probes);
            var rooms = new[] { new Vector3(.5f, .5f, distance) };
            var optimizer = Optimizer(settings, rooms);
            Assert.That(optimizer.RemoveDuplicates(probes), Is.Zero, "the inputs are not duplicates");

            Merge(optimizer, probes);

            Assert.That(optimizer.Merged, Is.EqualTo(allowed ? 1 : 0));
            if (allowed)
                CollectionAssert.AreEqual(new[] { new Vector3(.5f, .5f, 0f) }, Accepted(probes));
            else
                CollectionAssert.AreEqual(original, Accepted(probes));
            CollectionAssert.AreEqual(new[] { new Vector3(.5f, .5f, distance) }, rooms, "room probes never move");
            AssertSpacing(probes, settings, rooms);
        }

        [Test]
        public void ExemptingOwnSourcesDoesNotRemoveAFixedRoomProbeAtTheSamePosition()
        {
            var probes = new List<ProbeCandidate> { Probe(0f), Probe(.4f) };
            var original = Accepted(probes);
            var rooms = new[] { original[0] };
            var optimizer = Optimizer(Settings(), rooms);

            // Deliberately exercise Merge directly with a pre-existing overlap: exempting the candidate at zero must
            // leave the separate room probe there, which is only .2 m from the proposed destination.
            Merge(optimizer, probes);

            Assert.That(optimizer.Merged, Is.Zero);
            CollectionAssert.AreEqual(original, Accepted(probes));
            CollectionAssert.AreEqual(new[] { original[0] }, rooms);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MergeRespectsOtherAcceptedProbesIncludingTheEnvelope(bool envelope)
        {
            var settings = Settings();
            // This nearby probe is on another merge level, so it cannot win the closest-pair selection itself.
            settings.LevelGap = .2f;
            var obstacle = Probe(.5f, .65f, reason: envelope ? ProbeOutdoorOptimizer.EnvelopeReason : "another level");
            var probes = new List<ProbeCandidate> { Probe(0f), Probe(1f), obstacle };
            var original = Accepted(probes);
            var optimizer = Optimizer(settings);
            Assert.That(optimizer.RemoveDuplicates(probes), Is.Zero);

            Merge(optimizer, probes);

            Assert.That(optimizer.Merged, Is.Zero);
            CollectionAssert.AreEqual(original, Accepted(probes));
            AssertSpacing(probes, settings);
        }

        [Test]
        public void RejectedProbeDoesNotBlockAFreeDestination()
        {
            var rejected = Probe(.5f);
            rejected.status = ProbeCandidateStatus.Rejected;
            var probes = new List<ProbeCandidate> { Probe(0f), Probe(1f), rejected };
            var settings = Settings();
            var optimizer = Optimizer(settings);

            Merge(optimizer, probes);

            Assert.That(optimizer.Merged, Is.EqualTo(1));
            CollectionAssert.AreEqual(new[] { new Vector3(.5f, .5f, 0f) }, Accepted(probes));
            Assert.That(rejected.status, Is.EqualTo(ProbeCandidateStatus.Rejected));
            AssertSpacing(probes, settings);
        }

        [Test]
        public void FreeMergeIgnoresItsOwnUnitsAndMovesLowHighPairsTogether()
        {
            var settings = Settings();
            var probes = new List<ProbeCandidate>
            {
                Probe(0f), Probe(0f, 2.5f, purpose: ProbeCandidatePurpose.OutdoorHigh),
                Probe(.3f), Probe(.3f, 2.5f, purpose: ProbeCandidatePurpose.OutdoorHigh),
            };
            var optimizer = Optimizer(settings);
            Assert.That(optimizer.RemoveDuplicates(probes), Is.Zero);

            Merge(optimizer, probes);

            Assert.That(optimizer.Merged, Is.EqualTo(2));
            // Each destination is only .15 m from its source, less than DuplicateDistance: the replaced units are exempt.
            CollectionAssert.AreEqual(new[] { new Vector3(.15f, .5f, 0f), new Vector3(.15f, 2.5f, 0f) }, Accepted(probes));
            Assert.That(probes[0].purpose, Is.EqualTo(ProbeCandidatePurpose.OutdoorLow));
            Assert.That(probes[1].purpose, Is.EqualTo(ProbeCandidatePurpose.OutdoorHigh));
            AssertSpacing(probes, settings);
        }

        // Level_Plan's gazebo (2026-12-17): the pair of a place under the roof merged into a heavier low probe that stood alone,
        // and the probe under the roof went with it. A height the unit kept has no probe at is carried over it.
        [Test]
        public void APairMergedIntoAProbeAloneLeavesItsHighProbeOverIt()
        {
            var settings = Settings();
            var alone = Probe(0f, reason: ProbeOutdoorPlacement.SunEdgePrefix + ", the side in the sun");
            var low = Probe(.6f);
            var high = Probe(.6f, 2.5f, purpose: ProbeCandidatePurpose.OutdoorHigh);
            var probes = new List<ProbeCandidate> { alone, low, high };
            var optimizer = Optimizer(settings);

            Merge(optimizer, probes);

            Assert.That(optimizer.Merged, Is.EqualTo(1));
            Assert.That(low.status, Is.EqualTo(ProbeCandidateStatus.Rejected));
            Assert.That(high.status, Is.EqualTo(ProbeCandidateStatus.Accepted));
            CollectionAssert.AreEquivalent(new[] { new Vector3(0f, .5f, 0f), new Vector3(0f, 2.5f, 0f) }, Accepted(probes));
            StringAssert.Contains("now over that probe", high.reason);
            AssertSpacing(probes, settings);
        }

        // Level_Plan's plinth (2026-12-17): each place by a wall asked for its own support, a row of pairs half a metre apart.
        // A light leak is left to the support that stands by it; a heavy one, a slab's, or one further along gets its own.
        [Test]
        public void ALightLeakByASupportThatStandsIsLeftToIt()
        {
            var settings = Settings();
            settings.SupportSpacing = 1.5f;
            var optimizer = Optimizer(settings);
            var probes = new List<ProbeCandidate>
            {
                Probe(0f, reason: "Added by the check: the place took light from behind a wall (0.25)" + ProbeOutdoorPlacement.SupportMark),
                Probe(.7f, z: 3f, reason: "Added by the check: the sun's shadow was off by 0.4"),
            };
            var supports = optimizer.SupportsStanding(probes);
            ProbeOutdoorOptimizer.Place By(float x, float z, float leak, bool slab = false) => new ProbeOutdoorOptimizer.Place
            {
                position = new Vector3(x, .9f, z + .5f), leakHit = new Vector3(x, .9f, z - settings.CornerOffset), leakFace = Vector3.forward, leak = leak, leakSlab = slab,
            };

            Assert.IsTrue(optimizer.LeftToASupport(supports, By(.7f, 0f, .25f)), "a light leak 0.7 m along the wall");
            Assert.IsFalse(optimizer.LeftToASupport(supports, By(.7f, 0f, .6f)), "most of the place's light");
            Assert.IsFalse(optimizer.LeftToASupport(supports, By(.7f, 0f, .25f, slab: true)), "through a slab");
            Assert.IsFalse(optimizer.LeftToASupport(supports, By(2f, 0f, .25f)), "further along the wall");
            Assert.IsFalse(optimizer.LeftToASupport(supports, By(.7f, 3f, .25f)), "by a pair that is no support");
            probes[0].status = ProbeCandidateStatus.Rejected;
            Assert.IsFalse(optimizer.LeftToASupport(optimizer.SupportsStanding(probes), By(.7f, 0f, .25f)), "the support went");
            settings.SupportSpacing = 0f;
            Assert.IsNull(Optimizer(settings).SupportsStanding(probes));
        }

        // Sasha's rule (2026-12-17): probes stand only at the important places, the rest is their blend. A place a little
        // off between them gets no pair of a round; a heavy error, a place outside the probes or light through a slab does.
        [Test]
        public void APlaceALittleOffIsLeftToTheBlendOfTheProbesThatStand()
        {
            var settings = Settings();
            settings.RepairFrom = 2f;
            var optimizer = Optimizer(settings);
            ProbeOutdoorOptimizer.Place Off(float score, bool inside = true, bool slab = false) =>
                new ProbeOutdoorOptimizer.Place { score = score, inside = inside, leakSlab = slab };

            Assert.IsTrue(optimizer.LeftToTheBlend(Off(1.5f)), "off by half over the tolerance");
            Assert.IsFalse(optimizer.LeftToTheBlend(Off(2.5f)), "a heavy error");
            Assert.IsFalse(optimizer.LeftToTheBlend(Off(1.5f, inside: false)), "outside the probes");
            Assert.IsFalse(optimizer.LeftToTheBlend(Off(1.5f, slab: true)), "light through a slab");
            settings.RepairFrom = 1f;
            Assert.IsFalse(Optimizer(settings).LeftToTheBlend(Off(1.5f)), "every failing place");
        }

        [Test]
        public void DestinationsOfDifferentMergesCannotCoincide()
        {
            var settings = Settings();
            // The short horizontal pair is picked before either cross-pair. The remaining vertical pair would have the
            // very same midpoint, although that midpoint is clear of every original probe of the other pair.
            var probes = new List<ProbeCandidate> { Probe(-.3f), Probe(.3f), Probe(0f, z: -.6f), Probe(0f, z: .6f) };
            var optimizer = Optimizer(settings);
            Assert.That(optimizer.RemoveDuplicates(probes), Is.Zero);

            Merge(optimizer, probes);

            Assert.That(optimizer.Merged, Is.EqualTo(1));
            CollectionAssert.AreEqual(new[] { new Vector3(0f, .5f, 0f), new Vector3(0f, .5f, -.6f), new Vector3(0f, .5f, .6f) }, Accepted(probes));
            AssertSpacing(probes, settings);
        }

        [Test]
        public void MergeReservesPositionsThatAnotherMergeMayRestore()
        {
            var settings = Settings();
            var probes = new List<ProbeCandidate> { Probe(-.25f), Probe(.25f), Probe(.25f, z: -.55f), Probe(.25f, z: .55f) };
            var optimizer = Optimizer(settings);

            Merge(optimizer, probes);

            // The second midpoint is exactly DuplicateDistance from the first, but coincides with the first pair's
            // dropped probe. It must remain reserved because a later quality check can undo only the first merge.
            Assert.That(optimizer.Merged, Is.EqualTo(1));
            CollectionAssert.AreEqual(new[] { new Vector3(0f, .5f, 0f), new Vector3(.25f, .5f, -.55f), new Vector3(.25f, .5f, .55f) }, Accepted(probes));
            AssertSpacing(probes, settings);
        }

        [Test]
        public void AConflictAtTheHighDestinationRejectsTheWholePair()
        {
            var settings = Settings();
            var probes = new List<ProbeCandidate>
            {
                Probe(0f), Probe(0f, 2.5f, purpose: ProbeCandidatePurpose.OutdoorHigh), Probe(1f),
            };
            var original = Accepted(probes);
            var rooms = new[] { new Vector3(.5f, 2.5f, 0f) };
            var optimizer = Optimizer(settings, rooms);

            Merge(optimizer, probes);

            Assert.That(optimizer.Merged, Is.Zero);
            CollectionAssert.AreEqual(original, Accepted(probes));
            AssertSpacing(probes, settings, rooms);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ChangedTetrahedronBlamesMovedProbeBeforeNearestMerge(bool roomCheck)
        {
            AssertQualityRollback(false, roomCheck);
        }

        [Test]
        public void PreviousTetrahedronStillBlamesTheOriginalProbe()
        {
            AssertQualityRollback(true, false);
        }

        private static void AssertQualityRollback(bool originalCorner, bool roomCheck)
        {
            var settings = Settings();
            settings.SunDirection = Vector3.up;
            settings.SkyTolerance = 1f;
            var probes = new List<ProbeCandidate> { Probe(-.5f), Probe(.5f), Probe(9.5f), Probe(10.5f) };
            var harmfulDestination = new Vector3(10f, .5f, 0f);
            var rooms = new[]
            {
                new Vector3(-10f, -10f, -10f), new Vector3(-10f, 10f, -10f), new Vector3(-10f, 0f, 10f), new Vector3(12f, .5f, 0f),
            };
            // Only the moved probe lies in this small canopy's shadow. The original probes and the measured place see sun.
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int source = scene.Source("", true, "Canopy", .4f, .01f);
            scene.Quad(new Vector3(9.8f, 5f, -.2f), new Vector3(10.2f, 5f, -.2f),
                new Vector3(10.2f, 5f, .2f), new Vector3(9.8f, 5f, .2f), source);
            int changedTetrahedra = 0;
            void Tetrahedralize(Vector3[] input, out int[] indices, out Vector3[] positions)
            {
                bool moved = input.Contains(harmfulDestination);
                if (moved)
                    changedTetrahedra++;
                var apex = moved ? harmfulDestination : originalCorner ? new Vector3(9.5f, .5f, 0f) : rooms[3];
                positions = input;
                indices = new[] { Array.IndexOf(input, rooms[0]), Array.IndexOf(input, rooms[1]), Array.IndexOf(input, rooms[2]), Array.IndexOf(input, apex) };
                Assert.That(indices.All(index => index >= 0), Is.True, "every tetrahedron corner is an actual input probe");
            }
            var optimizer = Optimizer(settings, rooms, scene.Build(), tetrahedralize: Tetrahedralize);
            var place = optimizer.PlaceAt(new Vector3(0f, 1f, 0f), 0);
            (roomCheck ? optimizer.RoomChecks : optimizer.Places).Add(place);
            optimizer.Measure(Accepted(probes));
            Assert.That(place.inside, Is.True);
            Assert.That(place.Fails, Is.False);
            Assert.That(place.corners.Contains(new Vector3(9.5f, .5f, 0f)), Is.EqualTo(originalCorner));
            Assert.That(optimizer.Sun(harmfulDestination), Is.Zero);
            Assert.That(optimizer.Sun(probes[2].position), Is.EqualTo(1f));

            Merge(optimizer, probes);

            Assert.That(changedTetrahedra, Is.EqualTo(1), "one targeted rollback must suffice; no nearest-merge detour");
            Assert.That(optimizer.Merged, Is.EqualTo(1), "the useful, nearer merge survives the single put-back budget");
            CollectionAssert.AreEqual(new[] { new Vector3(0f, .5f, 0f), new Vector3(9.5f, .5f, 0f), new Vector3(10.5f, .5f, 0f) }, Accepted(probes));
            Assert.That(place.inside, Is.True);
            Assert.That(place.Fails, Is.False, "the affected outdoor or room point passes again");
            Assert.That(place.sunError, Is.LessThanOrEqualTo(settings.SunTolerance));
            Assert.That(probes[0].reason, Does.Contain("merged with a probe"));
            Assert.That(probes[2].reason, Is.EqualTo("merge test"), "undone moves are not reported as merged");
            Assert.That(probes[3].reason, Is.EqualTo("merge test"));
            AssertSpacing(probes, settings, rooms);
        }

        [Test]
        public void MergeCannotCrossAWallEvenWhenTheDestinationIsFree()
        {
            var settings = Settings();
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int source = scene.Source("", true, "Wall", 2f, .01f);
            scene.Quad(new Vector3(.2f, 0f, -1f), new Vector3(.2f, 2f, -1f), new Vector3(.2f, 2f, 1f), new Vector3(.2f, 0f, 1f), source);
            var geometry = scene.Build();
            var probes = new List<ProbeCandidate> { Probe(0f), Probe(1f) };
            var original = Accepted(probes);
            var optimizer = Optimizer(settings, geometry: geometry);
            Assert.That(geometry.IsFree(new Vector3(.5f, .5f, 0f), settings.MinClearance), Is.True);

            Merge(optimizer, probes);

            Assert.That(optimizer.Merged, Is.Zero);
            CollectionAssert.AreEqual(original, Accepted(probes));
        }

        [Test]
        public void MergeKeepsMinimumClearanceAtItsDestination()
        {
            var settings = Settings();
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int source = scene.Source("", true, "LowCanopy", .2f, .01f);
            scene.Quad(new Vector3(.45f, .6f, -.1f), new Vector3(.55f, .6f, -.1f),
                new Vector3(.55f, .6f, .1f), new Vector3(.45f, .6f, .1f), source);
            var geometry = scene.Build();
            var probes = new List<ProbeCandidate> { Probe(0f), Probe(1f) };
            var original = Accepted(probes);
            var optimizer = Optimizer(settings, geometry: geometry);
            Assert.That(original.All(point => geometry.IsFree(point, settings.MinClearance)), Is.True);
            Assert.That(geometry.IsFree(new Vector3(.5f, .5f, 0f), settings.MinClearance), Is.False);

            Merge(optimizer, probes);

            Assert.That(optimizer.Merged, Is.Zero);
            CollectionAssert.AreEqual(original, Accepted(probes));
        }

        [Test]
        public void MergeKeepsSolidDestinationsOut()
        {
            var probes = new List<ProbeCandidate> { Probe(0f), Probe(1f) };
            var original = Accepted(probes);
            var optimizer = Optimizer(Settings());
            optimizer.Solid = point => point.x > .4f && point.x < .6f;

            Merge(optimizer, probes);

            Assert.That(optimizer.Merged, Is.Zero);
            CollectionAssert.AreEqual(original, Accepted(probes));
        }

        [Test]
        public void MergeKeepsExcludedDestinationsOut()
        {
            var settings = Settings();
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int source = scene.Source("", true, "Ground", 4f, .01f);
            scene.Quad(new Vector3(-2f, 0f, -2f), new Vector3(-2f, 0f, 2f), new Vector3(2f, 0f, 2f), new Vector3(2f, 0f, -2f), source);
            var geometry = scene.Build();
            var excluded = new ProbeBox(new Vector3(.4f, 0f, -.1f), new Vector3(.6f, 1f, .1f));
            var surface = ProbeOutdoorSurface.Build(geometry, new ProbeBox(new Vector3(-1f, -1f, -1f), new Vector3(2f, 3f, 1f)),
                null, null, settings, CancellationToken.None, new ProbeTurnedBox[] { excluded });
            var probes = new List<ProbeCandidate> { Probe(0f), Probe(1f) };
            var original = Accepted(probes);
            var optimizer = Optimizer(settings, geometry: geometry, surface: surface);
            Assert.That(surface.InExcluded(new Vector3(.5f, .5f, 0f)), Is.True);

            Merge(optimizer, probes);

            Assert.That(optimizer.Merged, Is.Zero);
            CollectionAssert.AreEqual(original, Accepted(probes));
        }

        [Test]
        public void MergeKeepsDifferentStoreysSeparate()
        {
            var probes = new List<ProbeCandidate> { Probe(0f), Probe(.2f, 2.5f) };
            var original = Accepted(probes);
            var optimizer = Optimizer(Settings());

            Merge(optimizer, probes);

            Assert.That(optimizer.Merged, Is.Zero);
            CollectionAssert.AreEqual(original, Accepted(probes));
        }
    }
}
