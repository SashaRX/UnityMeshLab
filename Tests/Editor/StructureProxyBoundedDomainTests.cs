using System;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyBoundedDomainTests
    {
        static StructureProxyBuilder.Patch Patch(StructureProxyAnalyticFixtures.Geometry geometry)
        {
            var patch = new StructureProxyBuilder.Patch();
            for (int i = 0; i < geometry.indices.Length; i += 3) {
                var a = geometry.positions[geometry.indices[i]];
                var b = geometry.positions[geometry.indices[i + 1]];
                var c = geometry.positions[geometry.indices[i + 2]];
                var cross = Vector3.Cross(b - a, c - a);
                if (i == 0) { patch.Normal = cross.normalized; patch.Distance = Vector3.Dot(patch.Normal, a); }
                patch.Faces.Add(new StructureProxyBuilder.Face { A = a, B = b, C = c,
                    Normal = cross.normalized, Area = cross.magnitude * .5f, SourceIndex = i / 3 });
            }
            patch.U = Vector3.Cross(Vector3.up, patch.Normal).normalized;
            patch.V = Vector3.Cross(patch.Normal, patch.U);
            patch.Report.Id = "analytic-boundary";
            return patch;
        }

        static StructureProxyAnalyticFixtures.Geometry Quad(float warp)
        {
            var b = new StructureProxyAnalyticFixtures.Builder();
            b.Quad(Vector3.zero, new Vector3(4, 0, 0), new Vector3(4, 3, 0), new Vector3(0, 3, warp));
            return b.Finish();
        }

        static StructureProxySettings Settings(float tolerance = .01f) => new StructureProxySettings {
            CellSize = .1f, PlaneDistanceTolerance = .01f, ContourTolerance = tolerance
        };

        [TestCase(1f, 0f)]
        [TestCase(1f, 31f)]
        [TestCase(-1f, 31f)]
        public void MildWarpPreservesCornersAndReportsBoundSeparatelyFromSampleError(float mirror, float angle)
        {
            var transform = Matrix4x4.TRS(new Vector3(100, -50, 20), Quaternion.Euler(angle, angle * .5f, 9),
                new Vector3(mirror, 1, 1));
            var geometry = StructureProxyAnalyticFixtures.Transform(Quad(.003f), transform);
            var patch = Patch(geometry);
            var output = new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyExactDomain.TryEmit(patch, Settings(), output, CancellationToken.None,
                out int corners, out bool bounded, out float bound, out float measured));
            Assert.IsTrue(bounded, "A warped cap must not be reported as exact");
            Assert.AreEqual(4, corners);
            Assert.AreEqual(2, output.Indices.Count / 3);
            Assert.Greater(bound, 0);
            Assert.LessOrEqual(bound, .01f);
            Assert.GreaterOrEqual(measured, 0);
            Assert.LessOrEqual(measured, bound + .0001f);
            foreach (var point in geometry.positions)
                Assert.IsTrue(output.Positions.Any(p => p == point), "Original boundary corner unchanged");
            for (int i = 0; i < output.Indices.Count; i += 3) {
                var a = output.Positions[output.Indices[i]];
                var b = output.Positions[output.Indices[i + 1]];
                var c = output.Positions[output.Indices[i + 2]];
                Assert.Greater(Vector3.Dot(Vector3.Cross(b - a, c - a), patch.Normal), 0, "No folds or reversed faces");
            }
        }

        [TestCase(.003f, 0f)]
        [TestCase(.03f, .01f)]
        [TestCase(.003f, .001f)]
        public void DisabledOrExceededWarpBoundRejectsWithoutPublishingOutput(float warp, float tolerance)
        {
            var output = new StructureProxyGridMesher.Output();
            Assert.IsFalse(StructureProxyExactDomain.TryEmit(Patch(Quad(warp)), Settings(tolerance), output,
                CancellationToken.None, out _, out _, out _, out _));
            Assert.IsEmpty(output.Indices);
            Assert.IsEmpty(output.Positions);
        }

        [Test]
        public void PlanarQuadRemainsExactEvenWhenApproximationIsDisabled()
        {
            var output = new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxyExactDomain.TryEmit(Patch(Quad(0)), Settings(0), output,
                CancellationToken.None, out int corners, out bool bounded, out float bound, out float measured));
            Assert.IsFalse(bounded); Assert.AreEqual(0, bound); Assert.AreEqual(0, measured);
            Assert.AreEqual(4, corners); Assert.AreEqual(2, output.Indices.Count / 3);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ConcavityAndCourtyardCannotBeReplacedByAConvexBoundary(bool courtyard)
        {
            var source = courtyard ? StructureProxyAnalyticFixtures.Courtyard() : StructureProxyAnalyticFixtures.LFootprint();
            var output = new StructureProxyGridMesher.Output();
            Assert.IsFalse(StructureProxyExactDomain.TryEmit(Patch(source), Settings(), output,
                CancellationToken.None, out _, out _, out _, out _));
            Assert.IsEmpty(output.Indices);
            Assert.IsEmpty(output.Positions);
        }
    }
}
