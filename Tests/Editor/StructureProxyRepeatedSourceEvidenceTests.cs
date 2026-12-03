using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyRepeatedSourceEvidenceTests
    {
        static Matrix4x4 Translation(float x) { var m = Matrix4x4.identity; m.m03 = x; return m; }
        static StructureProxyInput Create(Matrix4x4? referenceTransform = null)
        {
            var points = new[] { Vector3.zero, new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(0, 0, .25f) };
            var indices = new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3 }; var matrix = referenceTransform ?? Translation(10);
            return new StructureProxyInput {
                Positions = points.Concat(points.Select(p => matrix.MultiplyPoint3x4(p))).ToArray(),
                Indices = indices.Concat(indices.Select(i => i + 4)).ToArray(),
                FaceOwners = new[] { 0, 0, 0, 0, 1, 1, 1, 1 }, FaceLocalTriangleIds = new[] { 0, 1, 2, 3, 0, 1, 2, 3 },
                SourceTriangleIds = new[] { 7, 11, 19, 23, 101, 103, 107, 109 },
                Owners = new[] {
                    new StructureProxySourceOwner { LocalToCapture = Matrix4x4.identity, SourceMeshId = "asset:fixture:1", GeometrySignature = "0123456789abcdef0123456789abcdef" },
                    new StructureProxySourceOwner { LocalToCapture = matrix, SourceMeshId = "asset:fixture:1", GeometrySignature = "0123456789abcdef0123456789abcdef" } }
            };
        }
        static bool Certify(StructureProxyInput input, out StructureProxyRepeatedSourceEvidence.Certificate certificate,
            out StructureProxyRepeatedSourceEvidence.Report report, int work = 10000, CancellationToken token = default) =>
            StructureProxyRepeatedSourceEvidence.TryCertify(input, 0, 1, work, token, out certificate, out report);

        [Test] public void CompleteCaptureProducesImmutableSortedCorrespondenceWithoutPolicyAuthority()
        {
            var input = Create(); var original = (Vector3[])input.Positions.Clone();
            Assert.IsTrue(Certify(input, out var certificate, out var report), report.Reason);
            Assert.IsTrue(report.Passed); Assert.AreEqual(0, certificate.SourceOwnerId); Assert.AreEqual(1, certificate.ReferenceOwnerId);
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, certificate.LocalTriangleIds);
            CollectionAssert.AreEqual(new[] { 7, 11, 19, 23 }, certificate.SourceTriangleIds);
            CollectionAssert.AreEqual(new[] { 101, 103, 107, 109 }, certificate.ReferenceSourceTriangleIds);
            Assert.AreEqual(0, certificate.MaximumLocalResidual); Assert.AreEqual(64, certificate.InputFingerprint.Length);
            Assert.Throws<NotSupportedException>(() => ((IList<int>)certificate.SourceTriangleIds)[0] = 999);
            CollectionAssert.AreEqual(original, input.Positions);
        }
        [Test] public void BindingAcceptsIdenticalRecaptureButRejectsChangedGeometryAndOwnerMetadata()
        {
            Assert.IsTrue(Certify(Create(), out var certificate, out var report), report.Reason);
            var equivalent = Create();
            Assert.IsTrue(StructureProxyRepeatedSourceEvidence.TryValidateInputBinding(equivalent, certificate, 10000, default, out report), report.Reason);
            equivalent.Positions[0].x = .01f;
            Assert.IsFalse(StructureProxyRepeatedSourceEvidence.TryValidateInputBinding(equivalent, certificate, 10000, default, out _));
            equivalent = Create(); equivalent.Owners[1].LocalToCapture.m03 = 11;
            Assert.IsFalse(StructureProxyRepeatedSourceEvidence.TryValidateInputBinding(equivalent, certificate, 10000, default, out _));
            equivalent = Create(); equivalent.SourceTriangleIds[0] = 999;
            Assert.IsFalse(StructureProxyRepeatedSourceEvidence.TryValidateInputBinding(equivalent, certificate, 10000, default, out _));
        }
        [Test] public void BindingAlsoCoversUnusedVerticesAndOptionalCaptureMetadata()
        {
            var input = Create(); input.Positions = input.Positions.Concat(new[] { new Vector3(200, 100, 10) }).ToArray();
            Assert.IsTrue(Certify(input, out var certificate, out var report), report.Reason);
            input.Positions[8].z += 1;
            Assert.IsFalse(StructureProxyRepeatedSourceEvidence.TryValidateInputBinding(input, certificate, 10000, default, out _));
            input = Create(); Assert.IsTrue(Certify(input, out certificate, out report), report.Reason);
            input.FaceMaterials = new int[8];
            Assert.IsFalse(StructureProxyRepeatedSourceEvidence.TryValidateInputBinding(input, certificate, 10000, default, out _));
        }
        [Test] public void ReorderedCapturedFacesStillMapByLocalId()
        {
            var input = Create();
            for (int c = 0; c < 3; c++) { int old = input.Indices[12 + c]; input.Indices[12 + c] = input.Indices[21 + c]; input.Indices[21 + c] = old; }
            input.FaceLocalTriangleIds[4] = 3; input.FaceLocalTriangleIds[7] = 0;
            input.SourceTriangleIds[4] = 109; input.SourceTriangleIds[7] = 101;
            Assert.IsTrue(Certify(input, out var certificate, out var report), report.Reason);
            CollectionAssert.AreEqual(new[] { 7, 5, 6, 4 }, certificate.ReferenceInputTriangleIndices);
        }
        [Test] public void ProperAffineRotationScaleAndCaptureRoundingAreSupported()
        {
            var m = Translation(26.3665848f); m.m00 = -1.00000024f; m.m02 = .0000002384186f;
            m.m20 = -.0000002384186f; m.m22 = -1.00000024f; m.m23 = 12.147689f;
            Assert.IsTrue(Certify(Create(m), out var certificate, out var report), report.Reason);
            Assert.Greater(certificate.MaximumLocalResidual, 0); Assert.Greater(certificate.MaximumLocalUncertainty, 0);
        }
        [Test] public void NonuniformScaleAndOrientationAreExplicitlyReported()
        {
            var matrix = Translation(10); matrix.m00 = 2; matrix.m11 = 3; matrix.m22 = 4;
            Assert.IsTrue(Certify(Create(matrix), out var certificate, out var report), report.Reason);
            Assert.AreEqual(24, certificate.ReferenceDeterminant); Assert.AreEqual(1, certificate.ReferenceOrientationParity);
            CollectionAssert.AreEqual(new[] { 2d, 3d, 4d }, certificate.ReferenceAxisScales);
            Assert.AreEqual(2, certificate.ReferenceScaleAnisotropy);
            Assert.AreEqual(24, report.ReferenceDeterminant); Assert.AreEqual(1, report.ReferenceOrientationParity);
        }
        [Test] public void UnsupportedReflectionReportsNegativeParityWithoutCallingTheMeshDamaged()
        {
            var matrix = Translation(10); matrix.m00 = -1;
            Assert.IsFalse(Certify(Create(matrix), out var certificate, out var report)); Assert.IsNull(certificate);
            Assert.AreEqual(-1, report.ReferenceDeterminant); Assert.AreEqual(-1, report.ReferenceOrientationParity);
            Assert.That(report.Reason, Does.Contain("reflected orientation is unsupported"));
        }
        [TestCase(0)] [TestCase(1)] [TestCase(2)] [TestCase(3)]
        public void MissingDuplicatedMismatchedAndSharedGappedLocalIdsReject(int corruption)
        {
            var input = Create();
            if (corruption == 0) input.FaceLocalTriangleIds = null;
            if (corruption == 1) input.FaceLocalTriangleIds[7] = 2;
            if (corruption == 2) input.FaceLocalTriangleIds[7] = 4;
            if (corruption == 3) { input.FaceLocalTriangleIds[3] = 4; input.FaceLocalTriangleIds[7] = 4; }
            Assert.IsFalse(Certify(input, out var certificate, out _)); Assert.IsNull(certificate);
        }
        [TestCase(0)] [TestCase(1)] [TestCase(2)]
        public void ChangedDamagedOrReversedGeometryCannotBorrowPrototypeIdentity(int corruption)
        {
            var input = Create();
            if (corruption == 0) input.Positions[4].y += .001f;
            if (corruption == 1) input.Owners[1].GeometrySignature = "abcdef0123456789abcdef0123456789";
            if (corruption == 2) { int old = input.Indices[13]; input.Indices[13] = input.Indices[14]; input.Indices[14] = old; }
            Assert.IsFalse(Certify(input, out var certificate, out _)); Assert.IsNull(certificate);
        }
        [TestCase(0)] [TestCase(1)] [TestCase(2)] [TestCase(3)]
        public void SingularMirroredProjectiveOrNonfiniteTransformRejects(int corruption)
        {
            var input = Create(); var m = input.Owners[1].LocalToCapture;
            if (corruption == 0) m.m00 = 0; if (corruption == 1) m.m00 = -1;
            if (corruption == 2) m.m30 = .01f; if (corruption == 3) m.m03 = float.NaN;
            input.Owners[1].LocalToCapture = m; Assert.IsFalse(Certify(input, out var certificate, out _)); Assert.IsNull(certificate);
        }
        [Test] public void InadequateCapturePrecisionAndMissingIdentityReject()
        {
            Assert.IsFalse(Certify(Create(Translation(100000)), out _, out _));
            var input = Create(); input.Owners[0].SourceMeshId = "missing"; input.Owners[1].SourceMeshId = "missing";
            Assert.IsFalse(Certify(input, out _, out _));
            input = Create(); input.Owners[0].GeometrySignature = "not-a-geometry-hash"; input.Owners[1].GeometrySignature = "not-a-geometry-hash";
            Assert.IsFalse(Certify(input, out _, out _));
        }
        [Test] public void DuplicateStableIdsAndInvalidIndicesReject()
        {
            var input = Create(); input.SourceTriangleIds[7] = input.SourceTriangleIds[0]; Assert.IsFalse(Certify(input, out _, out _));
            input = Create(); input.Indices[13] = -1; Assert.IsFalse(Certify(input, out _, out _));
        }
        [Test] public void SelfPairBudgetFailureAndCancellationPublishNoCertificate()
        {
            Assert.IsFalse(StructureProxyRepeatedSourceEvidence.TryCertify(Create(), 0, 0, 10000, default, out var certificate, out _)); Assert.IsNull(certificate);
            Assert.IsFalse(Certify(Create(), out certificate, out _, work: 3)); Assert.IsNull(certificate);
            using (var cancel = new CancellationTokenSource()) { cancel.Cancel(); Assert.Throws<OperationCanceledException>(() => Certify(Create(), out _, out _, token: cancel.Token)); }
        }
        [Test] public void BindingRequiresCertificateAndEnoughWork()
        {
            Assert.IsFalse(StructureProxyRepeatedSourceEvidence.TryValidateInputBinding(Create(), null, 10000, default, out _));
            Assert.IsTrue(Certify(Create(), out var certificate, out var report), report.Reason);
            Assert.IsFalse(StructureProxyRepeatedSourceEvidence.TryValidateInputBinding(Create(), certificate, 1, default, out _));
        }
    }
}
