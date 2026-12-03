using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyRepeatedOrnamentEvidenceTests
    {
        static Matrix4x4 Translation(float x)
        {
            var matrix = Matrix4x4.identity;
            matrix.m03 = x;
            return matrix;
        }

        static StructureProxyInput Create(Matrix4x4? witnessTransform = null)
        {
            var points = new[] { Vector3.zero, new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(0, 0, .25f) };
            var indices = new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3 };
            var witness = witnessTransform ?? Translation(10);
            return new StructureProxyInput {
                Positions = points.Concat(points.Select(p => witness.MultiplyPoint3x4(p))).ToArray(),
                Indices = indices.Concat(indices.Select(i => i + points.Length)).ToArray(),
                FaceOwners = new[] { 0, 0, 0, 0, 1, 1, 1, 1 },
                FaceLocalTriangleIds = new[] { 0, 1, 2, 3, 0, 1, 2, 3 },
                SourceTriangleIds = new[] { 7, 11, 19, 23, 101, 103, 107, 109 },
                Owners = new[] {
                    new StructureProxySourceOwner { LocalToCapture = Matrix4x4.identity, SourceMeshId = "same-asset", GeometrySignature = "same-complete-local-content" },
                    new StructureProxySourceOwner { LocalToCapture = witness, SourceMeshId = "same-asset", GeometrySignature = "same-complete-local-content" } }
            };
        }

        static StructureProxyRegion[] Protection() => new[] {
            new StructureProxyRegion { ProtectBoundary = true, Bounds = new Bounds(new Vector3(.5f, .5f, .1f), new Vector3(2, 2, 2)) } };

        static bool Certify(StructureProxyInput input, out StructureProxyRepeatedOrnamentEvidence.Evidence evidence,
            Func<int, bool> classifier = null, StructureProxyRegion[] regions = null, int work = 10000,
            CancellationToken token = default) => StructureProxyRepeatedOrnamentEvidence.TryCertify(input, 0, 1,
                regions ?? Protection(), classifier ?? (_ => true), work, token, out evidence);

        [Test]
        public void ExactRepeatedSourceReturnsOnlyItsSortedFaceCorrespondenceWithoutMutation()
        {
            var input = Create(); var original = (Vector3[])input.Positions.Clone(); var calls = new List<int>();
            Assert.IsTrue(Certify(input, out var evidence, owner => { calls.Add(owner); return true; }), evidence.Reason);
            Assert.IsTrue(evidence.Passed);
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, evidence.LocalTriangleIds);
            CollectionAssert.AreEqual(new[] { 7, 11, 19, 23 }, evidence.ProtectedSourceTriangleIds);
            CollectionAssert.AreEqual(new[] { 101, 103, 107, 109 }, evidence.WitnessSourceTriangleIds);
            CollectionAssert.AreEqual(new[] { 0, 1 }, calls);
            CollectionAssert.AreEqual(original, input.Positions);
            Assert.AreEqual(0, evidence.MaximumLocalResidual);
            Assert.AreEqual(0, evidence.MaximumCaptureResidual);
        }

        [Test]
        public void ReorderedCaptureFacesStillMapByLocalIdentity()
        {
            var input = Create();
            for (int c = 0; c < 3; c++) { int old = input.Indices[12 + c]; input.Indices[12 + c] = input.Indices[21 + c]; input.Indices[21 + c] = old; }
            input.FaceLocalTriangleIds[4] = 3; input.FaceLocalTriangleIds[7] = 0;
            input.SourceTriangleIds[4] = 109; input.SourceTriangleIds[7] = 101;
            Assert.IsTrue(Certify(input, out var evidence), evidence.Reason);
            CollectionAssert.AreEqual(new[] { 7, 5, 6, 4 }, evidence.WitnessInputTriangleIndices);
            CollectionAssert.AreEqual(new[] { 101, 103, 107, 109 }, evidence.WitnessSourceTriangleIds);
        }

        [Test]
        public void ProperRotatedScaledInstanceCanProveCorrespondence()
        {
            var m = Translation(10); m.m00 = 0; m.m02 = 2; m.m20 = -2; m.m22 = 0; m.m11 = 3;
            Assert.IsTrue(Certify(Create(m), out var evidence), evidence.Reason);
        }

        [Test]
        public void CaptureRoundingUnderProperAffineTransformDoesNotRequireExactFloatEquality()
        {
            var m = Translation(26.3665848f); m.m00 = -1.00000024f; m.m02 = .0000002384186f;
            m.m20 = -.0000002384186f; m.m22 = -1.00000024f; m.m23 = 12.147689f;
            Assert.IsTrue(Certify(Create(m), out var evidence), evidence.Reason);
            Assert.Greater(evidence.MaximumLocalResidual, 0);
        }

        [Test]
        public void LargeCoordinateRoundoffCannotTurnIntoAWeakerShapeTolerance()
        {
            Assert.IsFalse(Certify(Create(Translation(100000)), out var evidence));
            Assert.IsFalse(evidence.Passed); Assert.IsEmpty(evidence.LocalTriangleIds);
        }

        [Test]
        public void FailedIdentityDoesNotInvokeFacadeClassification()
        {
            var input = Create(); input.Owners[1].GeometrySignature = "fractured-content";
            Assert.IsFalse(Certify(input, out _, _ => throw new InvalidOperationException("Classifier must not be called.")));
        }

        [Test]
        public void OneOwnerCannotWitnessItsOwnProtectionExemption()
        {
            Assert.IsFalse(StructureProxyRepeatedOrnamentEvidence.TryCertify(Create(), 0, 0, Protection(), _ => true, 10000, default, out var evidence));
            Assert.IsEmpty(evidence.ProtectedSourceTriangleIds);
        }

        [TestCase(0)] [TestCase(1)]
        public void BothCopiesRequireIndependentFiniteFacadeClassification(int rejectedOwner)
        {
            Assert.IsFalse(Certify(Create(), out var evidence, owner => owner != rejectedOwner));
            Assert.IsFalse(evidence.Passed);
            Assert.IsEmpty(evidence.ProtectedSourceTriangleIds);
        }

        [Test]
        public void MissingClassifierCannotAuthorizeAnyExemption()
        {
            Assert.IsFalse(StructureProxyRepeatedOrnamentEvidence.TryCertify(Create(), 0, 1, Protection(), null, 10000, default, out var evidence));
            Assert.IsFalse(evidence.Passed);
        }

        [TestCase(true)] [TestCase(false)]
        public void MissingOrMismatchedExactIdentityFailsClosed(bool meshIdentity)
        {
            var input = Create();
            if (meshIdentity) input.Owners[1].SourceMeshId = "other-asset";
            else input.Owners[1].GeometrySignature = "fractured-content";
            Assert.IsFalse(Certify(input, out _));
            input = Create(); input.Owners[0].GeometrySignature = null;
            Assert.IsFalse(Certify(input, out _));
        }

        [TestCase(0)] [TestCase(1)] [TestCase(2)]
        public void MissingDuplicateOrMismatchedLocalFacesFailClosed(int corruption)
        {
            var input = Create();
            if (corruption == 0) input.FaceLocalTriangleIds = null;
            else input.FaceLocalTriangleIds[7] = corruption == 1 ? 2 : 4;
            Assert.IsFalse(Certify(input, out _));
        }

        [Test]
        public void AChangedCornerCannotBorrowAnUnchangedGeometrySignature()
        {
            var input = Create(); input.Positions[4].y += .001f;
            Assert.IsFalse(Certify(input, out var evidence));
            Assert.IsFalse(evidence.Passed);
        }

        [Test]
        public void ReversedOrderedCornersAreNotTrustedLocalFaceCorrespondence()
        {
            var input = Create(); int old = input.Indices[13]; input.Indices[13] = input.Indices[14]; input.Indices[14] = old;
            Assert.IsFalse(Certify(input, out _));
        }

        [TestCase(0)] [TestCase(1)] [TestCase(2)] [TestCase(3)]
        public void SingularMirroredProjectiveAndNonfiniteTransformsFailClosed(int corruption)
        {
            var input = Create(); var m = input.Owners[1].LocalToCapture;
            if (corruption == 0) m.m00 = 0;
            if (corruption == 1) m.m00 = -1;
            if (corruption == 2) m.m30 = .01f;
            if (corruption == 3) m.m03 = float.NaN;
            input.Owners[1].LocalToCapture = m;
            Assert.IsFalse(Certify(input, out _));
        }

        [Test]
        public void ProtectedWitnessCannotWeakenProtection()
        {
            var regions = Protection().Concat(new[] { new StructureProxyRegion { ProtectOpenings = true,
                Bounds = new Bounds(new Vector3(10, 0, 0), Vector3.one) } }).ToArray();
            Assert.IsFalse(Certify(Create(), out _, regions: regions));
        }

        [Test]
        public void ExplicitExclusionIsNeverRefinedAsAnOverbroadPreservationHint()
        {
            var regions = Protection(); regions[0].ExcludeGeometry = true;
            Assert.IsFalse(Certify(Create(), out _, regions: regions));
        }

        [Test]
        public void UnprotectedOriginalProvidesNoProtectionRefinement()
        {
            Assert.IsFalse(Certify(Create(), out _, regions: Array.Empty<StructureProxyRegion>()));
        }

        [TestCase(0)] [TestCase(1)] [TestCase(2)]
        public void InvalidStableIdsIndicesAndCoordinatesFailClosed(int corruption)
        {
            var input = Create();
            if (corruption == 0) input.SourceTriangleIds[7] = input.SourceTriangleIds[0];
            if (corruption == 1) input.Indices[13] = -1;
            if (corruption == 2) input.Positions[4] = new Vector3(float.PositiveInfinity, 0, 0);
            Assert.IsFalse(Certify(input, out _));
        }

        [Test]
        public void BudgetExhaustionAndCancellationCannotReturnPartialEvidence()
        {
            Assert.IsFalse(Certify(Create(), out var evidence, work: 3));
            Assert.IsFalse(evidence.Passed); Assert.IsEmpty(evidence.ProtectedSourceTriangleIds);
            using (var cancel = new CancellationTokenSource()) {
                cancel.Cancel();
                Assert.Throws<OperationCanceledException>(() => Certify(Create(), out _, token: cancel.Token));
            }
        }

        [Test]
        public void CancellationDuringClassificationDoesNotPublishEvidence()
        {
            using (var cancel = new CancellationTokenSource()) {
                StructureProxyRepeatedOrnamentEvidence.Evidence evidence = null;
                Assert.Throws<OperationCanceledException>(() => Certify(Create(), out evidence,
                    owner => { if (owner == 1) cancel.Cancel(); return true; }, token: cancel.Token));
                Assert.IsNotNull(evidence); Assert.IsFalse(evidence.Passed); Assert.IsEmpty(evidence.ProtectedSourceTriangleIds);
            }
        }
    }
}
