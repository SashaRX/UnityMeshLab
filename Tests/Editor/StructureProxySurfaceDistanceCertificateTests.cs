using System;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxySurfaceDistanceCertificateTests
    {
        static readonly int[] Triangle = { 0, 1, 2 };
        static readonly int[] Quad = { 0, 1, 2, 0, 2, 3 };
        static Vector3[] Square(float z = 0) => new[] {
            new Vector3(0, 0, z), new Vector3(1, 0, z),
            new Vector3(1, 1, z), new Vector3(0, 1, z) };
        static Vector3[] Point(float z) => new[] {
            new Vector3(0, 0, z), new Vector3(0, 0, z), new Vector3(0, 0, z) };

        [Test]
        public void IdenticalPlanarMeshesReceiveContinuousBoundAfterSubdivision()
        {
            var result = StructureProxySurfaceDistanceCertificate.Certify(Square(), Quad, Square(), Quad, .1);
            Assert.IsTrue(result.Passed, result.Reason);
            Assert.That(result.UpperBound, Is.GreaterThan(0).And.LessThanOrEqualTo(.1));
            Assert.Greater(result.Depth, 0);
            Assert.Greater(result.Work, 2);
        }

        [Test]
        public void ParallelOffsetMeshesPassWithBoundAboveActualDistance()
        {
            var result = StructureProxySurfaceDistanceCertificate.Certify(Square(), Quad, Square(.125f), Quad, .2);
            Assert.IsTrue(result.Passed, result.Reason);
            Assert.That(result.UpperBound, Is.GreaterThan(.125).And.LessThanOrEqualTo(.2));
        }

        [Test]
        public void HoleInsideSourceTriangleCannotPassFromMatchingVertices()
        {
            var source = new[] { new Vector3(0, 0, 0), new Vector3(3, 0, 0), new Vector3(0, 3, 0) };
            // Each source vertex belongs to the target, but the entire central region is absent.
            var target = new[] { source[0], new Vector3(.1f, 0, 0), new Vector3(0, .1f, 0),
                source[1], new Vector3(2.9f, 0, 0), new Vector3(2.9f, .1f, 0),
                source[2], new Vector3(0, 2.9f, 0), new Vector3(.1f, 2.9f, 0) };
            var result = StructureProxySurfaceDistanceCertificate.Certify(source, Triangle,
                target, new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 }, .2, maxDepth: 8);
            Assert.IsFalse(result.Passed);
            Assert.IsTrue(double.IsPositiveInfinity(result.UpperBound));
        }

        [Test]
        public void AnyTargetTriangleMayProvideWitnessRegardlessOfOrder()
        {
            var target = new[] { new Vector3(50, 50, 50), new Vector3(51, 50, 50),
                new Vector3(50, 51, 50), new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0) };
            var source = new[] { target[3], target[4], target[5] };
            var first = StructureProxySurfaceDistanceCertificate.Certify(source, Triangle,
                target, new[] { 0, 1, 2, 3, 4, 5 }, .2);
            var second = StructureProxySurfaceDistanceCertificate.Certify(source, Triangle,
                target, new[] { 3, 4, 5, 0, 1, 2 }, .2);
            Assert.IsTrue(first.Passed, first.Reason);
            Assert.IsTrue(second.Passed, second.Reason);
            Assert.AreEqual(first.UpperBound, second.UpperBound);
        }

        [Test]
        public void DegeneratePointTrianglesHaveAValidWitness()
        {
            var result = StructureProxySurfaceDistanceCertificate.Certify(Point(0), Triangle,
                Point(.125f), Triangle, .13);
            Assert.IsTrue(result.Passed, result.Reason);
            Assert.That(result.UpperBound, Is.GreaterThan(.125).And.LessThanOrEqualTo(.13));
        }

        [Test]
        public void DegenerateLineTrianglesAreCoveredContinuously()
        {
            var line = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(2, 0, 0) };
            var result = StructureProxySurfaceDistanceCertificate.Certify(line, Triangle, line, Triangle, .1);
            Assert.IsTrue(result.Passed, result.Reason);
            Assert.LessOrEqual(result.UpperBound, .1);
        }

        [Test]
        public void NearlyDegenerateTargetCannotManufactureAnOutsideWitness()
        {
            var source = Point(0);
            for (int i = 0; i < source.Length; ++i) source[i] = new Vector3(1, .1f, 0);
            var target = new[] { new Vector3(0, 0, 0), new Vector3(1, 1e-20f, 0), new Vector3(2, 0, 0) };
            var result = StructureProxySurfaceDistanceCertificate.Certify(source, Triangle, target, Triangle, .09, maxDepth: 3);
            Assert.IsFalse(result.Passed);
        }

        [Test]
        public void RequestedLimitIsNeverInflatedForNumericalReserve()
        {
            var boundary = StructureProxySurfaceDistanceCertificate.Certify(Point(0), Triangle, Point(.25f), Triangle, .25, maxDepth: 0);
            var above = StructureProxySurfaceDistanceCertificate.Certify(Point(0), Triangle, Point(.25f), Triangle, .250001, maxDepth: 0);
            var below = StructureProxySurfaceDistanceCertificate.Certify(Point(0), Triangle, Point(.25f), Triangle, .249999, maxDepth: 0);
            Assert.IsFalse(boundary.Passed, "The outward arithmetic reserve must not be removed from the acceptance test.");
            Assert.IsTrue(above.Passed, above.Reason);
            Assert.Greater(above.UpperBound, .25);
            Assert.IsFalse(below.Passed);
        }

        [Test]
        public void DepthExhaustionDoesNotReturnAPartialCertificate()
        {
            var result = StructureProxySurfaceDistanceCertificate.Certify(Square(), Quad, Square(), Quad, .01, maxDepth: 0);
            Assert.IsFalse(result.Passed);
            StringAssert.Contains("depth", result.Reason.ToLowerInvariant());
            Assert.AreEqual(0, result.Depth);
            Assert.IsTrue(double.IsPositiveInfinity(result.UpperBound));
        }

        [Test]
        public void ExhaustiveTargetQueriesRespectTheWorkCap()
        {
            var result = StructureProxySurfaceDistanceCertificate.Certify(Square(), Quad, Square(), Quad, .001, maxWork: 40);
            Assert.IsFalse(result.Passed);
            StringAssert.Contains("work", result.Reason.ToLowerInvariant());
            Assert.LessOrEqual(result.Work, 40);
            Assert.IsTrue(double.IsPositiveInfinity(result.UpperBound));
        }

        [Test]
        public void CancellationRejectsBeforeStartingWork()
        {
            using (var cancellation = new CancellationTokenSource()) {
                cancellation.Cancel();
                var result = StructureProxySurfaceDistanceCertificate.Certify(Square(), Quad, Square(), Quad,
                    .1, cancellationToken: cancellation.Token);
                Assert.IsFalse(result.Passed);
                StringAssert.Contains("cancel", result.Reason.ToLowerInvariant());
                Assert.AreEqual(0, result.Work);
            }
        }

        [Test]
        public void InvalidAndEmptyMeshesAreRejectedInEitherDirection()
        {
            var valid = Square();
            var vertices = new[] { (Vector3[])null, Array.Empty<Vector3>(), valid, valid, valid, valid,
                new[] { new Vector3(float.NaN, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0) },
                new[] { new Vector3(float.PositiveInfinity, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0) } };
            var indices = new[] { Triangle, Triangle, (int[])null, Array.Empty<int>(), new[] { 0, 1 }, new[] { 0, -1, 4 }, Triangle, Triangle };
            for (int i = 0; i < vertices.Length; ++i) {
                var forward = StructureProxySurfaceDistanceCertificate.Certify(vertices[i], indices[i], valid, Quad, .1);
                var reverse = StructureProxySurfaceDistanceCertificate.Certify(valid, Quad, vertices[i], indices[i], .1);
                Assert.IsFalse(forward.Passed, "source fixture " + i);
                Assert.IsFalse(reverse.Passed, "target fixture " + i);
                Assert.IsTrue(double.IsPositiveInfinity(forward.UpperBound));
                Assert.IsTrue(double.IsPositiveInfinity(reverse.UpperBound));
            }
        }

        [Test]
        public void InvalidLimitsAndBudgetsAreRejected()
        {
            foreach (double limit in new[] { -1, double.NaN, double.PositiveInfinity })
                Assert.IsFalse(StructureProxySurfaceDistanceCertificate.Certify(Square(), Quad, Square(), Quad, limit).Passed);
            Assert.IsFalse(StructureProxySurfaceDistanceCertificate.Certify(Square(), Quad, Square(), Quad, .1, maxWork: 0).Passed);
            Assert.IsFalse(StructureProxySurfaceDistanceCertificate.Certify(Square(), Quad, Square(), Quad, .1, maxDepth: -1).Passed);
            Assert.IsFalse(StructureProxySurfaceDistanceCertificate.Certify(Square(), Quad, Square(), Quad, .1, maxDepth: int.MaxValue).Passed);
        }

        [Test]
        public void LargeTranslatedCoordinatesDoNotLoseTheArithmeticReserve()
        {
            var source = new[] { new Vector3(1e10f, 1e10f, 0), new Vector3(1e10f + 4096, 1e10f, 0), new Vector3(1e10f, 1e10f + 4096, 0) };
            var result = StructureProxySurfaceDistanceCertificate.Certify(source, Triangle, source, Triangle, 500);
            Assert.IsTrue(result.Passed, result.Reason);
            Assert.That(result.UpperBound, Is.GreaterThan(0).And.LessThanOrEqualTo(500));
        }

        [Test]
        public void DirectedCertificateDoesNotImplyTheReverseDirection()
        {
            var source = Point(0);
            var target = new[] { new Vector3(0, 0, 0), new Vector3(2, 0, 0), new Vector3(0, 2, 0) };
            var forward = StructureProxySurfaceDistanceCertificate.Certify(source, Triangle, target, Triangle, .1);
            var reverse = StructureProxySurfaceDistanceCertificate.Certify(target, Triangle, source, Triangle, .1, maxDepth: 5);
            Assert.IsTrue(forward.Passed, forward.Reason);
            Assert.IsFalse(reverse.Passed);
        }

        [Test]
        public void ResultsAreDeterministicAndInputsRemainUnchanged()
        {
            var source = Square(); var target = Square(.125f);
            var sourceCopy = (Vector3[])source.Clone(); var targetCopy = (Vector3[])target.Clone();
            var indices = (int[])Quad.Clone(); var indicesCopy = (int[])indices.Clone();
            var first = StructureProxySurfaceDistanceCertificate.Certify(source, indices, target, indices, .2);
            var second = StructureProxySurfaceDistanceCertificate.Certify(source, indices, target, indices, .2);
            Assert.IsTrue(first.Passed, first.Reason);
            Assert.AreEqual(first.Passed, second.Passed);
            Assert.AreEqual(first.UpperBound, second.UpperBound);
            Assert.AreEqual(first.Work, second.Work);
            Assert.AreEqual(first.Depth, second.Depth);
            CollectionAssert.AreEqual(sourceCopy, source); CollectionAssert.AreEqual(targetCopy, target);
            CollectionAssert.AreEqual(indicesCopy, indices);
        }
    }
}
