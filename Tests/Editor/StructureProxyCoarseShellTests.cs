using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyCoarseShellTests
    {
        static StructureProxySettings Policy() => new StructureProxySettings {
            PlaneDistanceTolerance = .055f, ContourTolerance = .1f,
            MaxPlaneComparisons = 20000000
        };

        static StructureProxyCoarseShell.Options Enabled(float error = .055f) =>
            new StructureProxyCoarseShell.Options { Enabled = true, MaximumSurfaceError = error };

        static Vector3[] Rectangle(float x0, float y0, float x1, float y1, float z = 0)
        {
            var a = new Vector3(x0, y0, z); var b = new Vector3(x1, y0, z);
            var c = new Vector3(x1, y1, z); var d = new Vector3(x0, y1, z);
            return new[] { a, b, c, a, c, d };
        }

        static Vector3[] Layers(float top = .08f) =>
            Rectangle(0, 0, 1, 1).Concat(Rectangle(0, 0, 1, 1, top)).ToArray();

        static Vector3[] Frame(bool closed, float z)
        {
            var triangles = Rectangle(0, 0, 1, .25f, z)
                .Concat(Rectangle(0, .25f, .25f, 1, z))
                .Concat(Rectangle(.75f, .25f, 1, 1, z));
            if (closed) triangles = triangles.Concat(Rectangle(.25f, .75f, .75f, 1, z));
            return triangles.ToArray();
        }

        static Vector3[] LayeredFrame(bool closed) => Enumerable.Range(0, 4)
            .SelectMany(layer => Frame(closed, layer * .02f)).ToArray();

        static StructureProxyInput Input(Vector3[] triangles)
        {
            int count = triangles.Length / 3;
            return new StructureProxyInput {
                Positions = triangles, Indices = Enumerable.Range(0, triangles.Length).ToArray(),
                FaceOwners = Enumerable.Repeat(7, count).ToArray(),
                FaceMaterials = Enumerable.Repeat(3, count).ToArray(),
                SourceTriangleIds = Enumerable.Range(0, count).Select(i => 1000 + 13 * i).ToArray()
            };
        }

        static StructureProxyCoarseShell.Chart Chart(StructureProxyInput input) =>
            new StructureProxyCoarseShell.Chart {
                Normal = Vector3.forward,
                InputTriangleIndices = Enumerable.Range(0, input.Indices.Length / 3).ToArray(),
                ReferencePositions = (Vector3[])input.Positions.Clone(),
                ReferenceIndices = (int[])input.Indices.Clone()
            };

        static bool Build(StructureProxyInput input, StructureProxyCoarseShell.Chart chart,
            StructureProxySettings policy, StructureProxyCoarseShell.Options options,
            out StructureProxyCoarseShell.Candidate candidate, out StructureProxyCoarseShell.Proof proof) =>
            StructureProxyCoarseShell.TryBuild(input, chart, policy, options,
                CancellationToken.None, out candidate, out proof);

        static void AssertPassed(StructureProxyCoarseShell.Candidate candidate,
            StructureProxyCoarseShell.Proof proof, int before, float error = .055f)
        {
            Assert.IsNotNull(candidate);
            Assert.IsTrue(proof.Passed, proof.Conflict);
            Assert.IsTrue(proof.ExactProjectedFootprint);
            Assert.IsTrue(proof.ProtectedBoundaryPreserved);
            Assert.AreEqual(before, proof.BeforeTriangles);
            Assert.AreEqual(candidate.Indices.Length / 3, proof.AfterTriangles);
            Assert.Less(proof.AfterTriangles, proof.BeforeTriangles);
            Assert.That(proof.SourceToShellUpperBound, Is.GreaterThanOrEqualTo(0).And.LessThanOrEqualTo(error));
            Assert.That(proof.ShellToSourceUpperBound, Is.GreaterThanOrEqualTo(0).And.LessThanOrEqualTo(error));
            Assert.Greater(proof.Work, 0);
        }

        static void AssertRejected(StructureProxyInput input, StructureProxyCoarseShell.Chart chart,
            StructureProxySettings policy, StructureProxyCoarseShell.Options options)
        {
            var snapshot = new Snapshot(input, chart);
            Assert.IsFalse(Build(input, chart, policy, options, out var candidate, out var proof));
            Assert.IsNull(candidate, "A rejected attempt must not expose partial geometry.");
            Assert.IsFalse(proof.Passed);
            Assert.IsNotEmpty(proof.Conflict);
            snapshot.AssertUnchanged(input, chart);
        }

        [Test]
        public void DefaultOptionsKeepCoarseShellDisabled()
        {
            var options = new StructureProxyCoarseShell.Options();
            Assert.IsFalse(options.Enabled);
            Assert.AreEqual(.055f, options.MaximumSurfaceError);
            Assert.AreEqual(20, options.MaximumProofDepth);
            var input = Input(Layers());
            AssertRejected(input, Chart(input), Policy(), options);
        }

        [Test]
        public void SameFacingLayersBecomeOneFreshMidplaneWithBothContinuousBounds()
        {
            var input = Input(Layers()); var chart = Chart(input);
            Assert.IsTrue(Build(input, chart, Policy(), Enabled(), out var candidate, out var proof), proof.Conflict);
            AssertPassed(candidate, proof, 4);
            Assert.AreEqual(2, candidate.Indices.Length / 3);
            Assert.AreEqual(1, Area(candidate), 1e-6);
            foreach (var point in candidate.Positions) Assert.AreEqual(.04f, point.z, 1e-6);
            Assert.GreaterOrEqual(proof.SourceToShellUpperBound, .04f);
            Assert.GreaterOrEqual(proof.ShellToSourceUpperBound, .04f);
            Assert.IsFalse(candidate.Positions.Any(point => input.Positions.Contains(point)),
                "The accepted plane must be rebuilt, not copied from either source layer.");
        }

        [Test]
        public void AdjacentCoplanarQuadsBecomeANewTwoTriangleRectangle()
        {
            var input = Input(Rectangle(0, 0, .5f, 1).Concat(Rectangle(.5f, 0, 1, 1)).ToArray());
            Assert.IsTrue(Build(input, Chart(input), Policy(), Enabled(), out var candidate, out var proof), proof.Conflict);
            AssertPassed(candidate, proof, 4);
            Assert.AreEqual(2, candidate.Indices.Length / 3);
            Assert.AreEqual(1, Area(candidate), 1e-6);
            for (int i = 0; i < candidate.Indices.Length; i += 3) {
                var triangle = Enumerable.Range(0, 3).Select(j => candidate.Positions[candidate.Indices[i + j]]).ToArray();
                Assert.AreEqual(0, triangle.Min(p => p.x)); Assert.AreEqual(1, triangle.Max(p => p.x));
            }
        }

        [TestCase(.12f, .055f)]
        [TestCase(.08f, .039f)]
        public void ThicknessAndExplicitErrorLimitRejectWithoutBorrowingOtherTolerances(float thickness, float error)
        {
            var input = Input(Layers(thickness)); var policy = Policy();
            policy.PlaneDistanceTolerance = 10; policy.ContourTolerance = 10;
            AssertRejected(input, Chart(input), policy, Enabled(error));
            Assert.AreEqual(10, policy.PlaneDistanceTolerance); Assert.AreEqual(10, policy.ContourTolerance);
        }

        [Test]
        public void ExplicitCoarseErrorAllowsConstructionWithoutWideningLegacyPolicy()
        {
            var input = Input(Layers()); var chart = Chart(input); var snapshot = new Snapshot(input, chart);
            var policy = Policy(); policy.PlaneDistanceTolerance = .001f; policy.ContourTolerance = 0;
            var options = Enabled(.055f);
            Assert.IsTrue(Build(input, chart, policy, options, out var candidate, out var proof), proof.Conflict);
            AssertPassed(candidate, proof, 4);
            Assert.AreEqual(2, candidate.Indices.Length / 3);
            foreach (var point in candidate.Positions) Assert.AreEqual(.04f, point.z, 1e-6);
            Assert.AreEqual(.001f, policy.PlaneDistanceTolerance);
            Assert.AreEqual(0, policy.ContourTolerance);
            Assert.AreEqual(20000000, policy.MaxPlaneComparisons);
            Assert.AreEqual(.055f, options.MaximumSurfaceError);
            snapshot.AssertUnchanged(input, chart);
        }

        [Test]
        public void ZeroExplicitErrorIsValidButCannotBypassTheNumericalCertificateFloor()
        {
            var input = Input(Rectangle(0, 0, .5f, 1).Concat(Rectangle(.5f, 0, 1, 1)).ToArray());
            var chart = Chart(input); var snapshot = new Snapshot(input, chart); var policy = Policy();
            var options = Enabled(0);
            Assert.IsFalse(Build(input, chart, policy, options, out var candidate, out var proof));
            Assert.IsNull(candidate); Assert.IsFalse(proof.Passed); Assert.IsNotEmpty(proof.Conflict);
            Assert.AreEqual(4, proof.BeforeTriangles,
                "Zero is a valid requested limit: it must reach geometric proof, not fail option validation.");
            Assert.Greater(proof.Work, 0);
            Assert.AreEqual(0, options.MaximumSurfaceError);
            Assert.AreEqual(.055f, policy.PlaneDistanceTolerance); Assert.AreEqual(.1f, policy.ContourTolerance);
            snapshot.AssertUnchanged(input, chart);
        }

        [Test]
        public void FullSourceProvenanceOwnershipAndMaterialSurviveWithoutMutatingInputs()
        {
            var input = Input(Layers()); var chart = Chart(input);
            chart.InputTriangleIndices = new[] { 3, 0, 2, 1 };
            var snapshot = new Snapshot(input, chart); var policy = Policy(); var options = Enabled();
            Assert.IsTrue(Build(input, chart, policy, options, out var candidate, out var proof), proof.Conflict);
            AssertPassed(candidate, proof, 4);
            CollectionAssert.AreEquivalent(chart.InputTriangleIndices, candidate.InputTriangleIndices);
            CollectionAssert.AreEquivalent(input.SourceTriangleIds, candidate.SourceTriangleIds);
            Assert.AreEqual(7, candidate.OwnerId); Assert.AreEqual(3, candidate.MaterialId);
            Assert.AreNotSame(chart.InputTriangleIndices, candidate.InputTriangleIndices);
            Assert.AreNotSame(input.SourceTriangleIds, candidate.SourceTriangleIds);
            Assert.AreNotSame(input.Positions, candidate.Positions);
            Assert.AreNotSame(chart.ReferencePositions, candidate.Positions);
            Assert.AreNotSame(input.Indices, candidate.Indices);
            snapshot.AssertUnchanged(input, chart);
            Assert.AreEqual(.055f, policy.PlaneDistanceTolerance); Assert.AreEqual(.1f, policy.ContourTolerance);
            Assert.AreEqual(20000000, policy.MaxPlaneComparisons);
            Assert.AreEqual(.055f, options.MaximumSurfaceError); Assert.AreEqual(20, options.MaximumProofDepth);
            candidate.InputTriangleIndices[0] = -1; candidate.SourceTriangleIds[0] = -1;
            candidate.Positions[0] = new Vector3(99, 99, 99); candidate.Indices[0] = -1;
            snapshot.AssertUnchanged(input, chart);
        }

        [TestCase(true, .75f)]
        [TestCase(false, .625f)]
        public void LayeredCourtyardAndOpenNotchRetainTheirExactEmptyFootprints(bool closed, float area)
        {
            var input = Input(LayeredFrame(closed)); var chart = Chart(input);
            Assert.IsTrue(Build(input, chart, Policy(), Enabled(), out var candidate, out var proof), proof.Conflict);
            AssertPassed(candidate, proof, input.Indices.Length / 3);
            Assert.AreEqual(area, Area(candidate), 1e-6);
            Assert.IsFalse(Covered(candidate, .5f, .5f));
            Assert.IsFalse(Covered(candidate, .25001f, .5f));
            Assert.IsTrue(Covered(candidate, .125f, .5f));
            Assert.AreEqual(closed, Covered(candidate, .5f, .875f));
        }

        [Test]
        public void ExtraSourceTriangleCannotCoverACurrentReferenceHole()
        {
            var reference = Input(LayeredFrame(true)); var chart = Chart(reference);
            var input = Input(reference.Positions.Concat(new[] {
                new Vector3(.25f, .25f, .03f), new Vector3(.75f, .25f, .03f),
                new Vector3(.25f, .75f, .03f) }).ToArray());
            chart.InputTriangleIndices = Enumerable.Range(0, input.Indices.Length / 3).ToArray();
            AssertRejected(input, chart, Policy(), Enabled());
        }

        [Test]
        public void ReferenceCannotInventMaterialInsideAnOriginalSourceHole()
        {
            var input = Input(LayeredFrame(true)); var chart = Chart(input);
            chart.ReferencePositions = Enumerable.Range(0, 16)
                .SelectMany(_ => Rectangle(0, 0, 1, 1, .03f)).ToArray();
            chart.ReferenceIndices = Enumerable.Range(0, chart.ReferencePositions.Length).ToArray();
            AssertRejected(input, chart, Policy(), Enabled());
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CurrentReferenceFootprintMustMatchInBothDirections(bool expands)
        {
            var input = Input(Layers()); var chart = Chart(input);
            float right = expands ? 1.00000011920928955078125f : .999999940395355224609375f;
            chart.ReferencePositions = Rectangle(0, 0, right, 1)
                .Concat(Rectangle(0, 0, right, 1, .08f)).ToArray();
            AssertRejected(input, chart, Policy(), Enabled());
        }

        [Test]
        public void ProtectedBoundaryRejectsAnOtherwiseCertifiedMidplaneShift()
        {
            var input = Input(Layers()); var chart = Chart(input); var policy = Policy();
            policy.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(.5f, 0, 0), new Vector3(2, .1f, .01f)),
                ProtectBoundary = true
            } };
            AssertRejected(input, chart, policy, Enabled());
        }

        [Test]
        public void UnchangedProtectedPlaneAcceptsDifferentCollinearBoundarySubdivisions()
        {
            var input = Input(Rectangle(0, 0, .5f, 1).Concat(Rectangle(.5f, 0, 1, 1)).ToArray());
            var chart = Chart(input); var policy = Policy();
            policy.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(.5f, .5f, 0), new Vector3(2, 2, .1f)),
                ProtectBoundary = true
            } };
            Assert.IsTrue(Build(input, chart, policy, Enabled(), out var candidate, out var proof), proof.Conflict);
            AssertPassed(candidate, proof, 4);
            Assert.Greater(proof.ProtectedEdges, 0);
            Assert.AreEqual(2, candidate.Indices.Length / 3);
            Assert.AreEqual(1, Area(candidate), 1e-6);
            foreach (var point in candidate.Positions) Assert.AreEqual(0, point.z);
        }

        [TestCase("owners")]
        [TestCase("source IDs")]
        [TestCase("short owners")]
        [TestCase("short materials")]
        [TestCase("short source IDs")]
        public void MissingRequiredMetadataRejectsInsteadOfInventingProvenance(string missing)
        {
            var input = Input(Layers());
            switch (missing) {
                case "owners": input.FaceOwners = null; break;
                case "source IDs": input.SourceTriangleIds = null; break;
                case "short owners": input.FaceOwners = new[] { 7 }; break;
                case "short materials": input.FaceMaterials = new[] { 3 }; break;
                default: input.SourceTriangleIds = new[] { 1000 }; break;
            }
            AssertRejected(input, Chart(input), Policy(), Enabled());
        }

        [Test]
        public void AbsentOptionalMaterialMetadataRemainsExplicitlyUnknown()
        {
            var input = Input(Layers()); input.FaceMaterials = null;
            Assert.IsTrue(Build(input, Chart(input), Policy(), Enabled(), out var candidate, out var proof), proof.Conflict);
            AssertPassed(candidate, proof, 4);
            Assert.AreEqual(-1, candidate.MaterialId);
            Assert.IsNull(input.FaceMaterials);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void InvalidStableSourceIdentifiersCannotBecomeInventedProvenance(bool duplicate)
        {
            var input = Input(Layers());
            input.SourceTriangleIds[3] = duplicate ? input.SourceTriangleIds[0] : -1;
            AssertRejected(input, Chart(input), Policy(), Enabled());
        }

        [Test]
        public void UnknownOwnerCannotBeConsolidated()
        {
            var input = Input(Layers()); input.FaceOwners[3] = -1;
            AssertRejected(input, Chart(input), Policy(), Enabled());
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MixedOwnershipOrMaterialRejectsInsteadOfMergingBoundaries(bool material)
        {
            var input = Input(Layers());
            if (material) input.FaceMaterials[3] = 4; else input.FaceOwners[3] = 8;
            AssertRejected(input, Chart(input), Policy(), Enabled());
        }

        [TestCase(null)]
        [TestCase(new int[0])]
        [TestCase(new[] { 0, 1, 2, 4 })]
        [TestCase(new[] { 0, 1, 2, 2 })]
        [TestCase(new[] { -1, 1, 2, 3 })]
        public void MissingInvalidOrDuplicatedSelectedProvenanceRejects(int[] sourceTriangles)
        {
            var input = Input(Layers()); var chart = Chart(input);
            chart.InputTriangleIndices = sourceTriangles;
            AssertRejected(input, chart, Policy(), Enabled());
        }

        [Test]
        public void OppositeFacingBackToBackLayersCannotCollapseToASingleSurface()
        {
            var input = Input(Layers());
            for (int i = 6; i < input.Indices.Length; i += 3) {
                int swap = input.Indices[i + 1]; input.Indices[i + 1] = input.Indices[i + 2];
                input.Indices[i + 2] = swap;
            }
            AssertRejected(input, Chart(input), Policy(), Enabled());
        }

        [Test]
        public void NarrowRepresentableGapRemainsEmptyAfterARealReduction()
        {
            var oneLayer = Rectangle(0, 0, .5f, 1).Concat(Rectangle(.5001f, 0, 1, 1)).ToArray();
            var input = Input(oneLayer.Concat(oneLayer).ToArray());
            Assert.IsTrue(Build(input, Chart(input), Policy(), Enabled(), out var candidate, out var proof), proof.Conflict);
            AssertPassed(candidate, proof, 8);
            Assert.AreEqual(4, candidate.Indices.Length / 3);
            Assert.IsFalse(Covered(candidate, .50005f, .5f));
            Assert.AreEqual(.9999, Area(candidate), 1e-6);
        }

        [Test]
        public void SubNumericalGapRejectsAtomicallyRatherThanFilling()
        {
            var oneLayer = Rectangle(-1, 0, 0, 1).Concat(Rectangle(1e-12f, 0, 1, 1)).ToArray();
            var input = Input(oneLayer.Concat(oneLayer).ToArray());
            AssertRejected(input, Chart(input), Policy(), Enabled());
        }

        [Test]
        public void IntentionalHoleFillCannotClaimAGlobalTwoWaySourceCertificate()
        {
            var input = Input(LayeredFrame(true)); var policy = Policy();
            policy.FillSmallHoles = true; policy.MaximumHoleArea = 1; policy.MaximumHoleDiameter = 2;
            AssertRejected(input, Chart(input), policy, Enabled());
        }

        [Test]
        public void IntentionalComponentRemovalCannotClaimAGlobalTwoWaySourceCertificate()
        {
            var oneLayer = Rectangle(0, 0, 1, 1).Concat(Rectangle(2, 0, 2.01f, .01f)).ToArray();
            var input = Input(oneLayer.Concat(oneLayer).ToArray()); var policy = Policy();
            policy.MinimumComponentArea = .001f;
            AssertRejected(input, Chart(input), policy, Enabled());
        }

        [TestCase(0)]
        [TestCase(1)]
        public void ExhaustedBudgetDoesNotPublishPartialGeometry(int budget)
        {
            var input = Input(Layers()); var policy = Policy(); policy.MaxPlaneComparisons = budget;
            AssertRejected(input, Chart(input), policy, Enabled());
        }

        [Test]
        public void AllStagesConsumeOneBudgetInsteadOfReceivingFreshAllowances()
        {
            var input = Input(Layers()); var chart = Chart(input); var policy = Policy();
            Assert.IsTrue(Build(input, chart, policy, Enabled(), out var candidate, out var proof), proof.Conflict);
            AssertPassed(candidate, proof, 4); Assert.LessOrEqual(proof.Work, policy.MaxPlaneComparisons);
            Assert.Greater(proof.Work, 1); Assert.Less(proof.Work, int.MaxValue);
            policy.MaxPlaneComparisons = checked((int)proof.Work - 1);
            AssertRejected(input, chart, policy, Enabled());
        }

        [Test]
        public void CancelledAttemptThrowsBeforePublishingAndLeavesInputsUntouched()
        {
            var input = Input(Layers()); var chart = Chart(input); var snapshot = new Snapshot(input, chart);
            StructureProxyCoarseShell.Candidate candidate = null;
            Assert.Throws<OperationCanceledException>(() => StructureProxyCoarseShell.TryBuild(
                input, chart, Policy(), Enabled(), new CancellationToken(true), out candidate, out _));
            Assert.IsNull(candidate); snapshot.AssertUnchanged(input, chart);
        }

        [Test]
        public void ExactCommonProjectionProofCanSucceedWithoutIntervalSubdivision()
        {
            var input = Input(Layers()); var options = Enabled(); options.MaximumProofDepth = 0;
            Assert.IsTrue(Build(input, Chart(input), Policy(), options, out var candidate, out var proof), proof.Conflict);
            AssertPassed(candidate, proof, 4);
            Assert.IsTrue(proof.UsedCommonProjectionHeightBound);
            Assert.AreEqual((double).04f, proof.SourceToShellUpperBound);
            Assert.AreEqual(proof.SourceToShellUpperBound, proof.ShellToSourceUpperBound);
        }

        [Test]
        public void LocalIntervalFallbackStillHonorsItsDepthLimit()
        {
            var corners = new[] {
                new Vector3(1, -1, -1), new Vector3(-1, 1, -1),
                new Vector3(-1, 1, 1), new Vector3(1, -1, 1)
            };
            var triangles = new List<Vector3>();
            foreach (float offset in new[] { -.06f, .06f })
                for (int i = 0; i < corners.Length; i++) {
                    triangles.Add(corners[i]); triangles.Add(corners[(i + 1) % corners.Length]);
                    triangles.Add(new Vector3(offset, 0, 0));
                }
            var input = Input(triangles.ToArray()); var chart = Chart(input);
            chart.Normal = new Vector3(1, 1, 0); var policy = Policy(); policy.PlaneAngleDegrees = 10;
            Assert.IsTrue(Build(input, chart, policy, Enabled(), out var candidate, out var proof), proof.Conflict);
            AssertPassed(candidate, proof, 8);
            Assert.IsFalse(proof.UsedCommonProjectionHeightBound,
                "The .06 coordinate-fiber range exceeds .055, but local interval witnesses are closer.");
            Assert.AreEqual(2, candidate.Indices.Length / 3);
            var options = Enabled(); options.MaximumProofDepth = 0;
            AssertRejected(input, chart, policy, options);
        }

        [Test]
        public void EqualTriangleCountRejectsInsteadOfCopyingSourceAsFallback()
        {
            var input = Input(Rectangle(0, 0, 1, 1));
            AssertRejected(input, Chart(input), Policy(), Enabled());
        }

        static bool HeightBound(Vector3[] source, Vector3[] candidate, Vector3 normal, float limit,
            out double bound, out long work, int budget = 1000) =>
            StructureProxyCoarseShell.TryCommonProjectionHeightBound(source, candidate, normal, limit,
                budget, CancellationToken.None, out bound, out work);

        [TestCase(0, 1f)]
        [TestCase(1, 8f)]
        [TestCase(2, .125f)]
        [TestCase(0, -1f)]
        [TestCase(1, -8f)]
        [TestCase(2, -.125f)]
        public void ConditionalHeightBoundHandlesSignedScaledObliqueNormalsAndEveryDroppedAxis(int rotation, float scale)
        {
            Func<Vector3, Vector3> rotate = point => rotation == 0 ? point : rotation == 1
                ? new Vector3(point.y, point.z, point.x) : new Vector3(point.z, point.x, point.y);
            var source = new[] { new Vector3(0, 0, 0), new Vector3(-.5f, 1, 0), new Vector3(-.5f, 0, 1) };
            var candidate = source.Select(point => rotate(point + new Vector3(.125f, 0, 0))).ToArray();
            source = source.Select(rotate).ToArray(); var normal = rotate(new Vector3(2, 1, 1)) * scale;
            Assert.IsTrue(HeightBound(source, candidate, normal, .125f, out var bound, out var work));
            Assert.AreEqual(.125, bound); Assert.Greater(work, 0);
            Assert.IsFalse(HeightBound(source, candidate, normal, .11f, out _, out _),
                "Dividing by the normal's length would understate the actual coordinate-fiber distance.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MultilayerHeightBoundUsesBothCrossExtremes(bool reverse)
        {
            var source = new[] { new Vector3(0, 0, -.25f), new Vector3(0, 0, 0), new Vector3(0, 0, .125f) };
            var candidate = new[] { new Vector3(0, 0, -.0625f), new Vector3(0, 0, .0625f) };
            Assert.IsTrue(HeightBound(reverse ? candidate : source, reverse ? source : candidate,
                Vector3.forward, .3125f, out var bound, out _));
            Assert.AreEqual(.3125, bound);
        }

        [Test]
        public void IdenticalNonzeroHeightIntervalsDoNotImplyAZeroConditionalBound()
        {
            var points = new[] { new Vector3(0, 0, -.125f), new Vector3(0, 0, .125f) };
            Assert.IsTrue(HeightBound(points, points, Vector3.forward, .25f, out var bound, out _));
            Assert.AreEqual(.25, bound, "The maximum cross-extreme is required, not distance between the two intervals.");
            Assert.IsFalse(HeightBound(points, points, Vector3.forward, .125f, out bound, out _));
            Assert.IsTrue(double.IsPositiveInfinity(bound));
        }

        [TestCase(.125f, true)]
        [TestCase(.12500001490116119384765625f, false)]
        [TestCase(.124999992549419403076171875f, true)]
        public void ExactHeightThresholdDoesNotAdmitTheNextFloatAboveIt(float height, bool passes)
        {
            Assert.AreEqual(passes, HeightBound(new[] { Vector3.zero }, new[] { new Vector3(0, 0, height) },
                Vector3.forward, .125f, out var bound, out _));
            if (passes) Assert.AreEqual((double)height, bound);
            else Assert.IsTrue(double.IsPositiveInfinity(bound));
        }

        [Test]
        public void NonDyadicHeightQuotientIsReportedUpwardRatherThanRoundedBelowTheExactBound()
        {
            var points = new[] { Vector3.zero, new Vector3(0, 1, 0) };
            Assert.IsTrue(HeightBound(points, points, new Vector3(3, 1, 0), 1f / 3f, out var bound, out _));
            Assert.Greater(bound, 1.0 / 3.0, "The nearest double to one third rounds down and is not a valid upper bound.");
            Assert.LessOrEqual(bound, (double)(1f / 3f));
        }

        [Test]
        public void ExactHeightArithmeticSurvivesHugeTranslatedCancellation()
        {
            var source = new[] { new Vector3(1e10f, -1e10f, 0) };
            var candidate = new[] { new Vector3(1e10f + 1024, -1e10f, 0) };
            Assert.IsTrue(HeightBound(source, candidate, new Vector3(1, 1, 0), 1024, out var bound, out _));
            Assert.AreEqual(1024, bound);
            Assert.IsFalse(HeightBound(source, candidate, new Vector3(1, 1, 0), 1023, out _, out _));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DegenerateProjectedPointsAndSegmentsRetainTheirFullHeightRange(bool segment)
        {
            var source = new[] { Vector3.zero, new Vector3(segment ? 1 : 0, 0, 0) };
            var candidate = source.Select(point => point + new Vector3(0, 0, .125f)).ToArray();
            Assert.IsTrue(HeightBound(source, candidate, Vector3.forward, .125f, out var bound, out _));
            Assert.AreEqual(.125, bound);
        }

        [Test]
        public void ConditionalHeightBoundChargesEveryStageAndRejectsAnExhaustedBudgetAtomically()
        {
            var source = new[] { Vector3.zero, new Vector3(1, 0, 0) };
            var candidate = source.Select(point => point + new Vector3(0, 0, .125f)).ToArray();
            var sourceCopy = (Vector3[])source.Clone(); var candidateCopy = (Vector3[])candidate.Clone();
            Assert.IsTrue(HeightBound(source, candidate, Vector3.forward, .125f, out _, out var needed));
            Assert.Greater(needed, source.Length + candidate.Length);
            Assert.IsFalse(HeightBound(source, candidate, Vector3.forward, .125f,
                out var failedBound, out var used, checked((int)needed - 1)));
            Assert.IsTrue(double.IsPositiveInfinity(failedBound)); Assert.LessOrEqual(used, needed - 1);
            Assert.IsFalse(HeightBound(source, candidate, Vector3.forward, .125f, out failedBound, out used, 0));
            Assert.IsTrue(double.IsPositiveInfinity(failedBound)); Assert.AreEqual(0, used);
            CollectionAssert.AreEqual(sourceCopy, source); CollectionAssert.AreEqual(candidateCopy, candidate);
        }

        [Test]
        public void ConditionalHeightCancellationThrowsWithoutPublishingABound()
        {
            var points = new[] { Vector3.zero }; double bound = double.PositiveInfinity; long work = 0;
            Assert.Throws<OperationCanceledException>(() => StructureProxyCoarseShell.TryCommonProjectionHeightBound(
                points, points, Vector3.forward, .125f, 1000, new CancellationToken(true), out bound, out work));
            Assert.IsTrue(double.IsPositiveInfinity(bound)); Assert.AreEqual(0, work);
            Assert.AreEqual(Vector3.zero, points[0]);
        }

        [Test]
        public void ConditionalHeightSuccessCannotBypassARejectedProjectedFootprint()
        {
            var input = Input(Rectangle(0, 0, .5f, 1).Concat(Rectangle(.5f, 0, 1, 1)).ToArray());
            var chart = Chart(input);
            chart.ReferencePositions = Rectangle(0, 0, 1.125f, 1).Concat(Rectangle(0, 0, 1.125f, 1)).ToArray();
            Assert.IsTrue(HeightBound(input.Positions, chart.ReferencePositions, Vector3.forward, 0, out var bound, out _));
            Assert.AreEqual(0, bound, "The standalone height bound is conditional, not a footprint certificate.");
            Assert.IsFalse(Build(input, chart, Policy(), Enabled(), out var candidate, out var proof));
            Assert.IsNull(candidate); Assert.IsFalse(proof.Passed); Assert.IsFalse(proof.ExactProjectedFootprint);
            Assert.IsFalse(proof.UsedCommonProjectionHeightBound);
            StringAssert.Contains("projected-domain", proof.Conflict);
        }

        static double Area(StructureProxyCoarseShell.Candidate candidate)
        {
            double area = 0;
            for (int i = 0; i < candidate.Indices.Length; i += 3) {
                var a = candidate.Positions[candidate.Indices[i]];
                var b = candidate.Positions[candidate.Indices[i + 1]];
                var c = candidate.Positions[candidate.Indices[i + 2]];
                float cross = Vector3.Cross(b - a, c - a).z;
                Assert.Greater(cross, 0, "Every rebuilt triangle must retain the chart's facing.");
                area += cross * .5;
            }
            return area;
        }

        static bool Covered(StructureProxyCoarseShell.Candidate candidate, float x, float y)
        {
            var point = new Vector3(x, y, 0);
            for (int i = 0; i < candidate.Indices.Length; i += 3) {
                var a = candidate.Positions[candidate.Indices[i]];
                var b = candidate.Positions[candidate.Indices[i + 1]];
                var c = candidate.Positions[candidate.Indices[i + 2]];
                if (Vector3.Cross(b - a, point - a).z >= 0 && Vector3.Cross(c - b, point - b).z >= 0 &&
                    Vector3.Cross(a - c, point - c).z >= 0) return true;
            }
            return false;
        }

        sealed class Snapshot
        {
            readonly Vector3[] positions, referencePositions;
            readonly int[] indices, owners, materials, sourceIds, selected, referenceIndices;
            readonly Vector3 normal;
            internal Snapshot(StructureProxyInput input, StructureProxyCoarseShell.Chart chart)
            {
                positions = Copy(input.Positions); indices = Copy(input.Indices);
                owners = Copy(input.FaceOwners); materials = Copy(input.FaceMaterials);
                sourceIds = Copy(input.SourceTriangleIds); selected = Copy(chart.InputTriangleIndices);
                referencePositions = Copy(chart.ReferencePositions); referenceIndices = Copy(chart.ReferenceIndices);
                normal = chart.Normal;
            }
            internal void AssertUnchanged(StructureProxyInput input, StructureProxyCoarseShell.Chart chart)
            {
                CollectionAssert.AreEqual(positions, input.Positions); CollectionAssert.AreEqual(indices, input.Indices);
                CollectionAssert.AreEqual(owners, input.FaceOwners); CollectionAssert.AreEqual(materials, input.FaceMaterials);
                CollectionAssert.AreEqual(sourceIds, input.SourceTriangleIds);
                CollectionAssert.AreEqual(selected, chart.InputTriangleIndices);
                CollectionAssert.AreEqual(referencePositions, chart.ReferencePositions);
                CollectionAssert.AreEqual(referenceIndices, chart.ReferenceIndices);
                Assert.AreEqual(normal, chart.Normal);
            }
            static T[] Copy<T>(T[] values) => values == null ? null : (T[])values.Clone();
        }
    }
}





