using System;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxySimpleDomainTests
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

        static StructureProxyAnalyticFixtures.Geometry Concave(float warp)
            => new StructureProxyAnalyticFixtures.Geometry(new[] {
                Vector3.zero, new Vector3(4,0,0), new Vector3(4,1,0),
                new Vector3(1,1,0), new Vector3(1,4,warp), new Vector3(0,4,0)
            }, new[] { 0,1,3, 1,2,3, 0,3,5, 3,4,5 },
                Array.Empty<StructureProxyAnalyticFixtures.Part>());

        [TestCase(1f, 0f, 0f)]
        [TestCase(1f, 31f, 0f)]
        [TestCase(-1f, 31f, 0f)]
        [TestCase(1f, 31f, .003f)]
        [TestCase(-1f, 31f, .003f)]
        public void ConcavityPreservesBoundaryWithoutRasterExpansion(float mirror, float angle, float warp)
        {
            var transform = Matrix4x4.TRS(new Vector3(10,-5,2), Quaternion.Euler(angle, angle*.5f, 9),
                new Vector3(mirror,1,1));
            var source = StructureProxyAnalyticFixtures.Transform(Concave(warp), transform);
            var patch = Patch(source);
            var output = new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxySimpleDomain.TryEmit(patch,
                new StructureProxySettings { PlaneDistanceTolerance = .01f, ContourTolerance = .01f },
                output, CancellationToken.None, out int corners, out bool bounded, out float bound, out _));
            Assert.AreEqual(6, corners);
            Assert.AreEqual(4, output.Indices.Count / 3);
            Assert.AreEqual(warp > 0, bounded);
            Assert.LessOrEqual(bound, .01f);
            foreach (var point in source.positions) Assert.IsTrue(output.Positions.Any(p => p == point));
            float area = 0;
            var missing = transform.MultiplyPoint3x4(new Vector3(2,2,0));
            for (int i = 0; i < output.Indices.Count; i += 3)
            {
                var a = output.Positions[output.Indices[i]];
                var b = output.Positions[output.Indices[i+1]];
                var c = output.Positions[output.Indices[i+2]];
                float turn = Vector3.Dot(Vector3.Cross(b-a,c-a), patch.Normal);
                Assert.Greater(turn, 0);
                area += turn * .5f;
                bool inside = Vector3.Dot(Vector3.Cross(b-a,missing-a),patch.Normal) >= 0 &&
                    Vector3.Dot(Vector3.Cross(c-b,missing-b),patch.Normal) >= 0 &&
                    Vector3.Dot(Vector3.Cross(a-c,missing-c),patch.Normal) >= 0;
                Assert.IsFalse(inside, "Concavity must remain empty");
            }
            Assert.AreEqual(7f, area, .0001f);
        }

        [Test]
        public void UShapeWithSeparatedCollinearEdgesPreservesItsExactBoundary()
        {
            var geometry = new StructureProxyAnalyticFixtures.Geometry(new[] {
                Vector3.zero, new Vector3(4,0,0), new Vector3(4,4,0), new Vector3(3,4,0),
                new Vector3(3,1,0), new Vector3(1,1,0), new Vector3(1,4,0), new Vector3(0,4,0)
            }, new[] { 0,1,5, 1,4,5, 1,2,4, 2,3,4, 0,5,7, 5,6,7 },
                Array.Empty<StructureProxyAnalyticFixtures.Part>());
            var patch = Patch(geometry); var output = new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxySimpleDomain.TryEmit(patch, new StructureProxySettings(),
                output, CancellationToken.None, out int corners));
            Assert.AreEqual(8, corners);
            Assert.AreEqual(6, output.Indices.Count / 3);
            CollectionAssert.AreEquivalent(geometry.positions, output.Positions);
            float area = 0; var notch = new Vector3(2, 3, 0);
            for (int i = 0; i < output.Indices.Count; i += 3) {
                var a = output.Positions[output.Indices[i]];
                var b = output.Positions[output.Indices[i + 1]];
                var c = output.Positions[output.Indices[i + 2]];
                area += Vector3.Dot(Vector3.Cross(b - a, c - a), patch.Normal) * .5f;
                Assert.IsFalse(Vector3.Dot(Vector3.Cross(b - a, notch - a), patch.Normal) >= 0 &&
                    Vector3.Dot(Vector3.Cross(c - b, notch - b), patch.Normal) >= 0 &&
                    Vector3.Dot(Vector3.Cross(a - c, notch - c), patch.Normal) >= 0,
                    "The open notch must remain empty.");
            }
            Assert.AreEqual(10, area, .0001f);
        }

        [TestCase(1, false)]
        [TestCase(2, false)]
        [TestCase(2, true)]
        public void SubdividedConcaveBoundaryRemovesOnlyExactStraightVertices(int levels, bool mirrored)
        {
            var original = Concave(0);
            var mesh = new RemeshNative.IndexedMesh { positions = original.positions, indices = original.indices };
            for (int i = 0; i < levels; i++) mesh = StructureProxyInstancePrimitivesTests.Subdivide(mesh);
            if (mirrored) for (int i = 0; i < mesh.positions.Length; i++) mesh.positions[i].x = -mesh.positions[i].x;
            var patch = Patch(new StructureProxyAnalyticFixtures.Geometry(mesh.positions, mesh.indices,
                Array.Empty<StructureProxyAnalyticFixtures.Part>()));
            var output = new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxySimpleDomain.TryEmit(patch, new StructureProxySettings(), output,
                CancellationToken.None, out int corners, out bool bounded, out float bound, out _));
            Assert.AreEqual(6, corners); Assert.AreEqual(4, output.Indices.Count / 3);
            Assert.IsFalse(bounded); Assert.AreEqual(0, bound);
            foreach (var p in original.positions)
                CollectionAssert.Contains(output.Positions, new Vector3(mirrored ? -p.x : p.x, p.y, p.z));
            var bvh = new TriangleBvh(output.Positions.ToArray(), output.Indices.ToArray());
            Assert.Less(bvh.Raycast(new Vector3(mirrored ? -2 : 2, 2, -1), Vector3.forward, 2).triangleIndex, 0);
            float area = 0;
            for (int i = 0; i < output.Indices.Count; i += 3)
                area += Vector3.Cross(output.Positions[output.Indices[i + 1]] - output.Positions[output.Indices[i]],
                    output.Positions[output.Indices[i + 2]] - output.Positions[output.Indices[i]]).magnitude * .5f;
            Assert.AreEqual(7, area, 1e-6f);
        }

        [Test]
        public void AlmostCollinearBoundaryCornerIsNeverMovedOrRemoved()
        {
            var original = Concave(0);
            var shallow = new Vector3(2, -.0001f, 0);
            var geometry = new StructureProxyAnalyticFixtures.Geometry(original.positions.Concat(new[] { shallow }).ToArray(),
                new[] { 0,6,3, 6,1,3, 1,2,3, 0,3,5, 3,4,5 }, Array.Empty<StructureProxyAnalyticFixtures.Part>());
            var output = new StructureProxyGridMesher.Output();
            Assert.IsTrue(StructureProxySimpleDomain.TryEmit(Patch(geometry), new StructureProxySettings(), output,
                CancellationToken.None, out int corners));
            Assert.AreEqual(7, corners); CollectionAssert.Contains(output.Positions, shallow);
        }

        [Test]
        public void SelfCrossingBoundaryRejectsAtomically()
        {
            // Each source triangle has positive projected area, but their outer loop is a star.
            var geometry = new StructureProxyAnalyticFixtures.Geometry(new[] {
                Vector3.zero, new Vector3(0,3,0), new Vector3(-2,-3,0),
                new Vector3(3,1,0), new Vector3(-3,1,0), new Vector3(2,-3,0)
            }, new[] { 0,1,2, 0,2,3, 0,3,4, 0,4,5, 0,5,1 },
                Array.Empty<StructureProxyAnalyticFixtures.Part>());
            var output = new StructureProxyGridMesher.Output();
            Assert.IsFalse(StructureProxySimpleDomain.TryEmit(Patch(geometry), new StructureProxySettings(),
                output, CancellationToken.None, out _));
            Assert.IsEmpty(output.Positions); Assert.IsEmpty(output.Indices); Assert.IsEmpty(output.PatchIds);
        }

        [Test]
        public void NonadjacentBoundaryTouchRejectsAtomically()
        {
            // Two squares meet only at one boundary vertex. They must not become one simple cap.
            var geometry = new StructureProxyAnalyticFixtures.Geometry(new[] {
                Vector3.zero, new Vector3(1,0,0), new Vector3(1,1,0), new Vector3(0,1,0),
                new Vector3(2,1,0), new Vector3(2,2,0), new Vector3(1,2,0)
            }, new[] { 0,1,2, 0,2,3, 2,4,5, 2,5,6 },
                Array.Empty<StructureProxyAnalyticFixtures.Part>());
            var output = new StructureProxyGridMesher.Output();
            Assert.IsFalse(StructureProxySimpleDomain.TryEmit(Patch(geometry), new StructureProxySettings(),
                output, CancellationToken.None, out _));
            Assert.IsEmpty(output.Positions); Assert.IsEmpty(output.Indices); Assert.IsEmpty(output.PatchIds);
        }
        [TestCase(.03f, 20000000)]
        [TestCase(0f, 1)]
        public void ExceededBoundsRejectAtomically(float warp, int workLimit)
        {
            var output = new StructureProxyGridMesher.Output();
            Assert.IsFalse(StructureProxySimpleDomain.TryEmit(Patch(Concave(warp)),
                new StructureProxySettings { PlaneDistanceTolerance = .01f, ContourTolerance = .01f,
                    MaxPlaneComparisons = workLimit }, output, CancellationToken.None, out _));
            Assert.IsEmpty(output.Positions);
            Assert.IsEmpty(output.Indices);
        }

        [Test]
        public void CancellationPublishesNothing()
        {
            var output = new StructureProxyGridMesher.Output();
            Assert.Throws<OperationCanceledException>(() => StructureProxySimpleDomain.TryEmit(Patch(Concave(0)),
                new StructureProxySettings(), output, new CancellationToken(true), out _));
            Assert.IsEmpty(output.Positions);
            Assert.IsEmpty(output.Indices);
        }

        [Test]
        public void CourtyardRejectsWithoutPublishingOutput()
        {
            var output = new StructureProxyGridMesher.Output();
            Assert.IsFalse(StructureProxySimpleDomain.TryEmit(Patch(StructureProxyAnalyticFixtures.Courtyard()),
                new StructureProxySettings(), output, CancellationToken.None, out _));
            Assert.IsEmpty(output.Positions);
            Assert.IsEmpty(output.Indices);
        }
    }
}
