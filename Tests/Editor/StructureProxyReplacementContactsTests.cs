using System;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using Checker = SashaRX.UnityMeshLab.StructureProxyProfileIntersections;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyReplacementContactsTests
    {
        static readonly int[] Triangle = { 0, 1, 2 };
        static Vector3 V(float x, float y, float z = 0) => new Vector3(x, y, z);
        static Vector3[] Flat() => new[] { V(0, 0), V(2, 0), V(0, 2) };
        static Vector3[] Upright() => new[] { V(0, 0), V(2, 0), V(0, 0, 2) };
        static Checker.NeighborMesh Neighbor(string id, Vector3[] points, int[] indices = null) =>
            new Checker.NeighborMesh(id, points, indices ?? Triangle);
        static Checker.ReplacementContract Capture(Vector3[] original, Checker.NeighborMesh[] neighbors,
            float distance = 0, int[] indices = null)
        {
            var result = Checker.CaptureReplacementContract(original, indices ?? Triangle, neighbors, distance,
                1000000, CancellationToken.None, out var contract);
            Assert.IsTrue(result.Passed, result.Reason); Assert.IsNotNull(contract);
            return contract;
        }
        static Checker.Result Check(Checker.ReplacementContract contract, Vector3[] candidate,
            Checker.NeighborMesh[] neighbors, int[] indices = null) =>
            Checker.CertifyReplacement(contract, candidate, indices ?? Triangle, neighbors, 1000000);

        [Test]
        public void UnchangedBoundaryContactPasses()
        {
            var neighbors = new[] { Neighbor("wall", Upright()) };
            var contract = Capture(Flat(), neighbors);
            Assert.IsTrue(Check(contract, Flat(), neighbors).Passed);
        }

        [TestCase(0f, .25f)]
        [TestCase(.5f, 0f)]
        public void LosingAllOrPartOfOldSegmentFails(float firstX, float height)
        {
            var neighbors = new[] { Neighbor("wall", Upright()) };
            var contract = Capture(Flat(), neighbors);
            var candidate = new[] { V(firstX, height), V(2, height), V(firstX, 2) };
            var result = Check(contract, candidate, neighbors);
            Assert.IsFalse(result.Passed); StringAssert.Contains("contact", result.Reason.ToLowerInvariant());
        }

        [Test]
        public void NewContactAndPositiveAreaOverlapFail()
        {
            var neighbors = new[] { Neighbor("wall", Upright()) };
            var original = new[] { V(0, 1), V(2, 1), V(0, 2) };
            var contract = Capture(original, neighbors);
            Assert.IsFalse(Check(contract, Flat(), neighbors).Passed);
            Assert.IsFalse(Check(contract, Upright(), neighbors).Passed);
        }

        [Test]
        public void IsolatedPointContactCannotDisappear()
        {
            var neighbors = new[] { Neighbor("point", new[] { V(0, 0), V(-1, 0, 1), V(0, -1, 1) }) };
            var contract = Capture(Flat(), neighbors);
            Assert.IsTrue(Check(contract, Flat(), neighbors).Passed);
            Assert.IsFalse(Check(contract, new[] { V(.1f, 0), V(2, 0), V(.1f, 2) }, neighbors).Passed);
        }

        [Test]
        public void RationalPointContactSurvivesWithoutFloatRoundTrip()
        {
            // The edges meet at (1/3, 0, 0), which is not a float32 point.
            var original = new[] { V(0, 0), V(1, 0), V(0, 1) };
            var neighbors = new[] { Neighbor("rational", new[] { V(0, -1, -1), V(1, 2, 2), V(0, -2, 1) }) };
            var contract = Capture(original, neighbors);
            var result = Check(contract, original, neighbors);
            Assert.IsTrue(result.Passed, result.Reason);
            // Exact union equality must succeed before the independent near guard rejects
            // changed contacted geometry. Rounding the 1/3 point would instead lose contact.
            var changed = Check(contract, new[] { V(0, 0), V(1, 0), V(0, 2) }, neighbors);
            Assert.IsFalse(changed.Passed); StringAssert.Contains("near", changed.Reason.ToLowerInvariant());
            Assert.IsFalse(Check(contract, new[] { V(0, float.Epsilon), V(1, float.Epsilon), V(0, 2) }, neighbors).Passed);
        }

        [Test]
        public void SplitSegmentUnionMatchesBeforeConservativeNearGuardRejectsRetriangulation()
        {
            var neighbors = new[] { Neighbor("wall", Upright()) };
            var original = new[] { V(0, 0), V(1, 0), V(0, 2), V(1, 0), V(2, 0), V(0, 2) };
            var contract = Capture(original, neighbors, indices: new[] { 0, 1, 2, 3, 4, 5 });
            var result = Check(contract, Flat(), neighbors);
            Assert.IsFalse(result.Passed); StringAssert.Contains("near", result.Reason.ToLowerInvariant());
        }

        [Test]
        public void CurrentNeighborGeometryIsRecheckedRatherThanTrustingId()
        {
            var contract = Capture(Flat(), new[] { Neighbor("wall", Upright()) });
            var moved = new[] { Neighbor("wall", new[] { V(0, 0, 1), V(2, 0, 1), V(0, 0, 2) }) };
            Assert.IsFalse(Check(contract, Flat(), moved).Passed);
            var overlapping = new[] { Neighbor("wall", Flat()) };
            Assert.IsFalse(Check(contract, Flat(), overlapping).Passed);
        }

        [Test]
        public void ChangedCurrentNeighborWithSameContactIsFrozenByNearGuard()
        {
            var contract = Capture(Flat(), new[] { Neighbor("wall", Upright()) });
            var taller = new[] { Neighbor("wall", new[] { V(0, 0), V(2, 0), V(0, 0, 3) }) };
            var result = Check(contract, Flat(), taller);
            Assert.IsFalse(result.Passed); StringAssert.Contains("near", result.Reason.ToLowerInvariant());
        }

        [Test]
        public void MixedSegmentAndIsolatedPointUnionsPreserveBoth()
        {
            var neighbor = new[] { V(0, 0), V(2, 0), V(0, 0, 2), V(0, 2), V(-1, 2, 1), V(0, 3, 1) };
            var neighbors = new[] { Neighbor("mixed", neighbor, new[] { 0, 1, 2, 3, 4, 5 }) };
            var contract = Capture(Flat(), neighbors);
            var unchanged = Check(contract, Flat(), neighbors);
            Assert.IsTrue(unchanged.Passed, unchanged.Reason);
            var lostPoint = Check(contract, new[] { V(0, 0), V(2, 0), V(0, 1) }, neighbors);
            Assert.IsFalse(lostPoint.Passed); StringAssert.Contains("Lost baseline contact", lostPoint.Reason);
        }

        [Test]
        public void CandidateSelfOverlapCannotPassAnEmptyContactContract()
        {
            var neighbors = Array.Empty<Checker.NeighborMesh>(); var contract = Capture(Flat(), neighbors);
            var overlap = new[] { V(0, 0), V(2, 0), V(0, 2), V(0, 0), V(1, 0), V(0, 1) };
            Assert.IsFalse(Check(contract, overlap, neighbors, new[] { 0, 1, 2, 3, 4, 5 }).Passed);
        }

        [Test]
        public void IdenticalGlobalContactCannotTransferBetweenNeighbors()
        {
            var remote = new[] { V(5, 0), V(7, 0), V(5, 0, 2) };
            var neighbors = new[] { Neighbor("first", Upright()), Neighbor("second", remote) };
            var contract = Capture(Flat(), neighbors);
            var exchanged = new[] { Neighbor("first", remote), Neighbor("second", Upright()) };
            Assert.IsFalse(Check(contract, Flat(), exchanged).Passed);
        }

        [Test]
        public void MissingExtraDuplicateAndEmptyNeighborIdsFailClosed()
        {
            var neighbors = new[] { Neighbor("wall", Upright()) }; var contract = Capture(Flat(), neighbors);
            Assert.IsFalse(Check(contract, Flat(), Array.Empty<Checker.NeighborMesh>()).Passed);
            Assert.IsFalse(Check(contract, Flat(), new[] { neighbors[0], Neighbor("extra", Upright()) }).Passed);
            Assert.IsFalse(Check(contract, Flat(), new[] { neighbors[0], neighbors[0] }).Passed);
            foreach (var invalid in new[] { new[] { neighbors[0], neighbors[0] }, new[] { Neighbor("", Upright()) }, new[] { Neighbor(null, Upright()) } }) {
                var result = Checker.CaptureReplacementContract(Flat(), Triangle, invalid, 0, 1000000, default, out var rejected);
                Assert.IsFalse(result.Passed); Assert.IsNull(rejected);
            }
        }

        [Test]
        public void NearPairCannotChangeEvenWhenThereIsNoExactContact()
        {
            var close = new[] { V(0, 0, .01f), V(2, 0, .01f), V(0, 2, .01f) };
            var neighbors = new[] { Neighbor("near", close) }; var contract = Capture(Flat(), neighbors, .055f);
            Assert.IsTrue(Check(contract, Flat(), neighbors).Passed);
            var result = Check(contract, new[] { V(0, 0), V(1.9f, 0), V(0, 2) }, neighbors);
            Assert.IsFalse(result.Passed); StringAssert.Contains("near", result.Reason.ToLowerInvariant());
            close[0] = V(0, 0, .02f);
            Assert.IsFalse(Check(contract, Flat(), neighbors).Passed);
        }

        [Test]
        public void PreservedPointContactCannotHideAnOpeningApproximateSeam()
        {
            var neighbors = new[] { Neighbor("touch-and-near", new[] { V(0, 0), V(2, -.01f), V(0, -1) }) };
            var contract = Capture(Flat(), neighbors, .055f);
            var result = Check(contract, new[] { V(0, 0), V(2, 1), V(0, 2) }, neighbors);
            Assert.IsFalse(result.Passed);
            StringAssert.Contains("near", result.Reason.ToLowerInvariant());
        }

        [Test]
        public void NewlyIntroducedNearPairFails()
        {
            var neighbors = new[] { Neighbor("remote", new[] { V(0, 0, 1), V(2, 0, 1), V(0, 2, 1) }) };
            var contract = Capture(Flat(), neighbors, .055f);
            var result = Check(contract, new[] { V(0, 0, .99f), V(2, 0, .99f), V(0, 2, .99f) }, neighbors);
            Assert.IsFalse(result.Passed); StringAssert.Contains("near", result.Reason.ToLowerInvariant());
        }

        [TestCase(1, false)]
        [TestCase(2, true)]
        public void NearGuardUsesExactFloatExtremaWithoutAnInwardRoundedExpansion(int separation, bool passes)
        {
            float z = float.Epsilon * separation;
            var neighbors = new[] { Neighbor("tiny-gap", new[] { V(0, 0, z), V(2, 0, z), V(0, 2, z) }) };
            var contract = Capture(Flat(), neighbors, float.Epsilon);
            var result = Check(contract, new[] { V(0, 0), V(1, 0), V(0, 1) }, neighbors);
            Assert.AreEqual(passes, result.Passed, result.Reason);
        }

        [Test]
        public void SnapshotOwnsGeometryAfterCallerArraysMutate()
        {
            var original = Flat(); var wall = Upright(); var indices = new[] { 0, 1, 2 };
            var contract = Capture(original, new[] { Neighbor("wall", wall, indices) });
            original[0] = V(100, 100); wall[0] = V(100, 100); indices[0] = 99;
            var result = Check(contract, Flat(), new[] { Neighbor("wall", Upright()) });
            Assert.IsTrue(result.Passed, result.Reason);
        }

        [Test]
        public void UnsupportedBaselineOverlapOrInteriorContactCannotProduceContract()
        {
            foreach (var neighbor in new[] { Flat(), new[] { V(.5f, .5f, -1), V(.5f, .5f, 1), V(.5f, 2) } }) {
                var result = Checker.CaptureReplacementContract(Flat(), Triangle, new[] { Neighbor("bad", neighbor) }, 0,
                    1000000, default, out var contract);
                Assert.IsFalse(result.Passed); Assert.IsNull(contract);
            }
        }

        [Test]
        public void EmptyRetainedAssemblyAndNeighborOrderingAreSupported()
        {
            var empty = Array.Empty<Checker.NeighborMesh>(); var contract = Capture(Flat(), empty);
            Assert.IsTrue(Check(contract, new[] { V(0, 0), V(1, 0), V(0, 1) }, empty).Passed);
            var neighbors = new[] { Neighbor("wall", Upright()), Neighbor("far", new[] { V(5, 0), V(7, 0), V(5, 2) }) };
            contract = Capture(Flat(), neighbors); Array.Reverse(neighbors);
            Assert.IsTrue(Check(contract, Flat(), neighbors).Passed);
        }

        [Test]
        public void ExhaustionAndCancellationNeverPublishPartialContract()
        {
            var neighbors = new[] { Neighbor("wall", Upright()) };
            var captured = Checker.CaptureReplacementContract(Flat(), Triangle, neighbors, 0, 1, default, out var missing);
            Assert.IsFalse(captured.Passed); Assert.IsNull(missing); Assert.LessOrEqual(captured.Work, 1);
            var contract = Capture(Flat(), neighbors);
            var exhausted = Checker.CertifyReplacement(contract, Flat(), Triangle, neighbors, 1);
            Assert.IsFalse(exhausted.Passed); Assert.LessOrEqual(exhausted.Work, 1);
            var cancelled = Checker.CertifyReplacement(contract, Flat(), Triangle, neighbors, 1000000, new CancellationToken(true));
            Assert.IsFalse(cancelled.Passed); StringAssert.Contains("cancel", cancelled.Reason.ToLowerInvariant());
            Assert.IsTrue(Check(contract, Flat(), neighbors).Passed);
        }

        [Test]
        public void EveryInsufficientCaptureQuotaLeavesContractAbsent()
        {
            var neighbors = new[] { Neighbor("wall", Upright()) };
            var full = Checker.CaptureReplacementContract(Flat(), Triangle, neighbors, 0, 1000000, default, out _);
            Assert.IsTrue(full.Passed, full.Reason);
            for (int quota = 1; quota < full.Work; ++quota) {
                var result = Checker.CaptureReplacementContract(Flat(), Triangle, neighbors, 0, quota, default, out var contract);
                Assert.IsFalse(result.Passed, "Quota " + quota); Assert.IsNull(contract); Assert.LessOrEqual(result.Work, quota);
            }
            var cancelled = Checker.CaptureReplacementContract(Flat(), Triangle, neighbors, 0, 1000000,
                new CancellationToken(true), out var absent);
            Assert.IsFalse(cancelled.Passed); Assert.IsNull(absent); StringAssert.Contains("cancel", cancelled.Reason.ToLowerInvariant());
        }

        [Test]
        public void RepeatedCertificationIsDeterministicAndInputsRemainUntouched()
        {
            var points = Flat(); var wall = Upright(); var indices = new[] { 0, 1, 2 };
            var neighbors = new[] { Neighbor("wall", wall, indices) };
            var contract = Capture(points, neighbors, indices: indices);
            var first = Check(contract, points, neighbors, indices); var second = Check(contract, points, neighbors, indices);
            Assert.IsTrue(first.Passed, first.Reason); Assert.AreEqual(first.Passed, second.Passed); Assert.AreEqual(first.Work, second.Work);
            CollectionAssert.AreEqual(Flat(), points); CollectionAssert.AreEqual(Upright(), wall);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, indices);
        }

        [Test]
        public void MalformedCurrentGeometryAndNullInputsFailClosed()
        {
            var neighbors = new[] { Neighbor("wall", Upright()) }; var contract = Capture(Flat(), neighbors);
            Assert.IsFalse(Checker.CertifyReplacement(null, Flat(), Triangle, neighbors, 1000).Passed);
            Assert.IsFalse(Check(contract, Flat(), null).Passed);
            Assert.IsFalse(Check(contract, Flat(), new[] { Neighbor("wall", Upright(), new[] { 0, 1, 99 }) }).Passed);
            Assert.IsFalse(Check(contract, new[] { V(float.NaN, 0), V(2, 0), V(0, 2) }, neighbors).Passed);
            Assert.IsFalse(Check(contract, Flat(), new[] { Neighbor("wall", Array.Empty<Vector3>()) }).Passed);
        }

        [TestCase(-1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void InvalidNearGuardFailsClosed(float distance)
        {
            var result = Checker.CaptureReplacementContract(Flat(), Triangle, Array.Empty<Checker.NeighborMesh>(), distance,
                1000000, default, out var contract);
            Assert.IsFalse(result.Passed); Assert.IsNull(contract);
        }
    }
}
