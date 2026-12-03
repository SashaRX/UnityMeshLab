using System;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using Checker = SashaRX.UnityMeshLab.StructureProxyProfileIntersections;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyProfileIntersectionsTests
    {
        static readonly int[] Triangle = { 0, 1, 2 };
        static Vector3 V(float x, float y, float z = 0) => new Vector3(x, y, z);
        static Vector3[] Flat() => new[] { V(0, 0), V(2, 0), V(0, 2) };
        static Checker.SeamSegment Seam(Vector3 a, Vector3 b) => new Checker.SeamSegment(a, b);
        static Checker.Result Check(Vector3[] a, Vector3[] b, params Checker.SeamSegment[] seams) =>
            Checker.Certify(a, Triangle, b, Triangle, seams);

        [Test]
        public void DisjointTrianglesNeedNoSeamAuthorization()
        {
            var result = Check(Flat(), new[] { V(0, 0, 1), V(2, 0, 1), V(0, 2, 1) });
            Assert.IsTrue(result.Passed, result.Reason);
        }

        [Test]
        public void IdenticalCoplanarTrianglesRejectEvenWithAllEdgesAuthorized()
        {
            var t = Flat();
            var result = Check(t, t, Seam(t[0], t[1]), Seam(t[1], t[2]), Seam(t[2], t[0]));
            Assert.IsFalse(result.Passed);
            StringAssert.Contains("area", result.Reason.ToLowerInvariant());
        }

        [Test]
        public void OppositeFacingCoplanarOverlapAlsoRejects()
        {
            var result = Check(Flat(), new[] { V(0, 0), V(0, 2), V(2, 0) });
            Assert.IsFalse(result.Passed);
            StringAssert.Contains("area", result.Reason.ToLowerInvariant());
        }

        [Test]
        public void PositiveAreaSliverHasNoEpsilonWaiver()
        {
            var result = Check(Flat(), new[] { V(0, 0), V(2, 0), V(1, float.Epsilon) }, Seam(V(0, 0), V(2, 0)));
            Assert.IsFalse(result.Passed);
            StringAssert.Contains("area", result.Reason.ToLowerInvariant());
        }

        [Test]
        public void NoncoplanarInteriorCrossingRejects()
        {
            var result = Check(Flat(), new[] { V(.5f, .5f, -1), V(.5f, .5f, 1), V(.5f, 2, 0) },
                Seam(V(.5f, .5f), V(.5f, 2)));
            Assert.IsFalse(result.Passed);
        }

        [Test]
        public void SharedNoncoplanarBoundaryEdgeRequiresExplicitSeam()
        {
            var upright = new[] { V(0, 0), V(2, 0), V(0, 0, 1) };
            Assert.IsFalse(Check(Flat(), upright).Passed);
            var result = Check(Flat(), upright, Seam(V(0, 0), V(2, 0)));
            Assert.IsTrue(result.Passed, result.Reason);
        }

        [Test]
        public void AdjacentCoplanarBoundaryIsAllowedOnlyOnSeam()
        {
            var result = Check(Flat(), new[] { V(0, 0), V(2, 0), V(0, -2) }, Seam(V(0, 0), V(2, 0)));
            Assert.IsTrue(result.Passed, result.Reason);
        }

        [Test]
        public void AuthorizedSeamUnionMustCoverWholeContactWithoutGaps()
        {
            var upright = new[] { V(0, 0), V(2, 0), V(0, 0, 1) };
            Assert.IsTrue(Check(Flat(), upright, Seam(V(0, 0), V(1, 0)), Seam(V(1, 0), V(2, 0))).Passed);
            Assert.IsFalse(Check(Flat(), upright, Seam(V(0, 0), V(.75f, 0)), Seam(V(1, 0), V(2, 0))).Passed);
        }

        [Test]
        public void PointContactMustBeOnBothBoundariesAndAnAuthorizedSeam()
        {
            var touching = new[] { V(0, 0), V(-1, 0, 1), V(0, -1, 1) };
            Assert.IsFalse(Check(Flat(), touching).Passed);
            Assert.IsTrue(Check(Flat(), touching, Seam(V(0, 0), V(1, 0))).Passed);
            var interior = new[] { V(.5f, .5f), V(.5f, .5f, 1), V(1, .5f, 1) };
            Assert.IsFalse(Check(Flat(), interior, Seam(V(0, .5f), V(1, .5f))).Passed);
        }

        [Test]
        public void SplitBoundaryWithDuplicatedVerticesAcceptsAnUnsplitContact()
        {
            // Three independent triangle vertex sets, with a boundary vertex absent on candidate.
            var existing = new[] { V(0, 0), V(1, 0), V(0, 2), V(1, 0), V(2, 0), V(2, 2), V(1, 0), V(2, 2), V(0, 2) };
            var result = Checker.Certify(new[] { V(0, 0), V(2, 0), V(0, 0, 1) }, Triangle,
                existing, new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 }, new[] { Seam(V(0, 0), V(2, 0)) });
            Assert.IsTrue(result.Passed, result.Reason);
        }

        [Test]
        public void SplitInternalEdgeIsNotMistakenForMeshBoundary()
        {
            var existing = new[] { V(0, 0), V(2, 0), V(2, 2), V(0, 0), V(1, 1), V(0, 2), V(1, 1), V(2, 2), V(0, 2) };
            var result = Checker.Certify(new[] { V(0, 0), V(2, 2), V(0, 0, 1) }, Triangle,
                existing, new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 }, new[] { Seam(V(0, 0), V(2, 2)) });
            Assert.IsFalse(result.Passed);
            StringAssert.Contains("boundary", result.Reason.ToLowerInvariant());
        }

        [Test]
        public void ExistingOverlapAtContactCannotManufactureBoundaryPermission()
        {
            var existing = new[] { V(0, 0), V(2, 0), V(0, 2), V(.25f, .25f), V(1, .25f), V(.25f, 1) };
            var result = Checker.Certify(new[] { V(.25f, .25f), V(1, .25f), V(.25f, .25f, 1) }, Triangle,
                existing, new[] { 0, 1, 2, 3, 4, 5 }, new[] { Seam(V(.25f, .25f), V(1, .25f)) });
            Assert.IsFalse(result.Passed);
            StringAssert.Contains("interior", result.Reason.ToLowerInvariant());
        }

        [Test]
        public void UnrelatedExistingSelfOverlapDoesNotInvalidateDisjointCandidate()
        {
            var existing = new[] { V(0, 0), V(2, 0), V(0, 2), V(0, 0), V(1, 0), V(0, 1) };
            var result = Checker.Certify(new[] { V(0, 0, 2), V(2, 0, 2), V(0, 2, 2) }, Triangle,
                existing, new[] { 0, 1, 2, 3, 4, 5 }, Array.Empty<Checker.SeamSegment>());
            Assert.IsTrue(result.Passed, result.Reason);
        }

        [Test]
        public void CandidateSelfOverlapRejectsEvenAwayFromExistingMesh()
        {
            var candidate = new[] { V(0, 0), V(2, 0), V(0, 2), V(0, 0), V(1, 0), V(0, 1) };
            var result = Checker.Certify(candidate, new[] { 0, 1, 2, 3, 4, 5 },
                new[] { V(0, 0, 2), V(2, 0, 2), V(0, 2, 2) }, Triangle, null);
            Assert.IsFalse(result.Passed);
        }

        [Test]
        public void CandidateNonmanifoldEdgeIncidenceRejects()
        {
            var candidate = new[] { V(0, 0), V(2, 0), V(0, 1), V(0, 0), V(2, 0), V(0, -1), V(0, 0), V(2, 0), V(0, 0, 1) };
            var result = Checker.Certify(candidate, new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 },
                new[] { V(0, 0, 2), V(2, 0, 2), V(0, 2, 2) }, Triangle, null);
            Assert.IsFalse(result.Passed);
        }

        [Test]
        public void ExistingNonmanifoldContactCannotPass()
        {
            var existing = new[] { V(0, 0), V(2, 0), V(0, 1), V(0, 0), V(2, 0), V(0, -1), V(0, 0), V(2, 0), V(0, 0, 1) };
            var result = Checker.Certify(new[] { V(0, 0), V(2, 0), V(0, 1, 1) }, Triangle,
                existing, new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 }, new[] { Seam(V(0, 0), V(2, 0)) });
            Assert.IsFalse(result.Passed);
        }

        [Test]
        public void InvalidMeshesAndSeamsFailClosed()
        {
            Assert.IsFalse(Checker.Certify(null, Triangle, Flat(), Triangle, null).Passed);
            Assert.IsFalse(Checker.Certify(Flat(), Array.Empty<int>(), Flat(), Triangle, null).Passed);
            Assert.IsFalse(Checker.Certify(Flat(), new[] { 0, 1, 99 }, Flat(), Triangle, null).Passed);
            Assert.IsFalse(Checker.Certify(Flat(), new[] { 0, 1 }, Flat(), Triangle, null).Passed);
            Assert.IsFalse(Check(new[] { V(0, 0), V(0, 0), V(1, 0) }, Flat()).Passed);
            Assert.IsFalse(Check(new[] { V(float.NaN, 0), V(2, 0), V(0, 2) }, Flat()).Passed);
            Assert.IsFalse(Check(Flat(), new[] { V(0, 0, 1), V(2, 0, 1), V(0, 2, 1) }, Seam(V(0, 0), V(0, 0))).Passed);
        }

        [Test]
        public void WorkExhaustionAndCancellationCannotPass()
        {
            var result = Checker.Certify(Flat(), Triangle, Flat(), Triangle, null, maxWork: 1);
            Assert.IsFalse(result.Passed);
            Assert.LessOrEqual(result.Work, 1);
            using (var cancellation = new CancellationTokenSource()) {
                cancellation.Cancel();
                var cancelled = Checker.Certify(Flat(), Triangle, Flat(), Triangle, null, cancellationToken: cancellation.Token);
                Assert.IsFalse(cancelled.Passed);
                StringAssert.Contains("cancel", cancelled.Reason.ToLowerInvariant());
            }
        }

        [Test]
        public void ResultsAreDeterministicAndInputsAreImmutable()
        {
            var a = Flat(); var b = new[] { V(0, 0), V(2, 0), V(0, 0, 1) };
            var ac = (Vector3[])a.Clone(); var bc = (Vector3[])b.Clone();
            var first = Check(a, b, Seam(V(0, 0), V(2, 0)));
            var second = Check(a, b, Seam(V(0, 0), V(2, 0)));
            Assert.IsTrue(first.Passed, first.Reason);
            Assert.AreEqual(first.Work, second.Work);
            CollectionAssert.AreEqual(ac, a); CollectionAssert.AreEqual(bc, b);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, Triangle);
        }
    }
}
