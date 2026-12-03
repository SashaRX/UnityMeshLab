using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxySimpleDomainLoopTests
    {
        static Vector3[] Concave() => new[] {
            Vector3.zero, new Vector3(4, 0, 0), new Vector3(4, 1, 0),
            new Vector3(1, 1, 0), new Vector3(1, 4, 0), new Vector3(0, 4, 0)
        };

        static int[] Triangulate(Vector3[] points, Vector3 normal)
        {
            Assert.IsTrue(StructureProxySimpleDomain.TryTriangulateLoop(points, normal, 1000000,
                CancellationToken.None, out var indices, out int work, out string reason), reason);
            Assert.Greater(work, 0);
            Assert.IsTrue(string.IsNullOrEmpty(reason));
            Assert.AreEqual((points.Length - 2) * 3, indices.Length);
            CollectionAssert.AreEquivalent(Enumerable.Range(0, points.Length), indices.Distinct());
            for (int i = 0; i < indices.Length; i += 3)
            {
                var cross = Vector3.Cross(points[indices[i + 1]] - points[indices[i]],
                    points[indices[i + 2]] - points[indices[i]]);
                Assert.Greater(Vector3.Dot(cross, normal), 0);
                Assert.AreEqual(1, cross.normalized.sqrMagnitude, .00001f);
            }
            // Every original boundary segment must survive, including collinear seams.
            var counts = new Dictionary<(int, int), int>();
            for (int i = 0; i < indices.Length; i += 3)
                for (int j = 0; j < 3; j++)
                {
                    int a = indices[i + j], b = indices[i + (j + 1) % 3];
                    var key = (Math.Min(a, b), Math.Max(a, b));
                    counts.TryGetValue(key, out int count); counts[key] = count + 1;
                }
            for (int i = 0; i < points.Length; i++)
            {
                int next = (i + 1) % points.Length;
                Assert.AreEqual(1, counts[(Math.Min(i, next), Math.Max(i, next))]);
            }
            Assert.AreEqual(points.Length, counts.Values.Count(count => count == 1));
            Assert.IsTrue(counts.Values.All(count => count == 1 || count == 2));
            return indices;
        }

        [TestCase(false, 1f)]
        [TestCase(true, 1f)]
        [TestCase(false, -1f)]
        [TestCase(true, -1f)]
        public void ConcavityAndOriginalCornersSurviveEitherWinding(bool reverse, float normalSign)
        {
            var points = Concave(); if (reverse) Array.Reverse(points);
            var original = (Vector3[])points.Clone();
            var indices = Triangulate(points, Vector3.forward * normalSign);
            CollectionAssert.AreEqual(original, points);
            float area = 0;
            var notch = new Vector3(2, 2, 0);
            for (int i = 0; i < indices.Length; i += 3)
            {
                var a = points[indices[i]]; var b = points[indices[i + 1]]; var c = points[indices[i + 2]];
                area += Math.Abs(Vector3.Cross(b - a, c - a).z) * .5f;
                Assert.IsFalse(Vector3.Cross(b - a, notch - a).z * normalSign >= 0 &&
                    Vector3.Cross(c - b, notch - b).z * normalSign >= 0 &&
                    Vector3.Cross(a - c, notch - c).z * normalSign >= 0);
            }
            Assert.AreEqual(7f, area, .00001f);
        }

        [TestCase(1f)]
        [TestCase(-1f)]
        public void TransformedAndMirroredLoopsRetainOriginalIndices(float mirror)
        {
            var transform = Matrix4x4.TRS(new Vector3(17, -12, 4), Quaternion.Euler(31, 17, 9),
                new Vector3(mirror, 1, 1));
            var points = Concave().Select(transform.MultiplyPoint3x4).ToArray();
            Triangulate(points, transform.MultiplyVector(Vector3.forward));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CollinearProjectedCornersAndRealHeightsRemainMandatory(bool reverse)
        {
            var points = new[] { Vector3.zero, new Vector3(1, 0, .003f), new Vector3(2, 0, 0),
                new Vector3(3, 0, .001f), new Vector3(3, 1, 0), new Vector3(3, 2, .002f),
                new Vector3(2, 2, 0), new Vector3(1, 2, .001f), new Vector3(0, 2, 0), new Vector3(0, 1, .002f) };
            if (reverse) Array.Reverse(points);
            Triangulate(points, Vector3.forward);
        }

        [Test]
        public void SeparatedCollinearEdgesDoNotCloseAnOpenNotch()
        {
            Triangulate(new[] { Vector3.zero, new Vector3(4, 0, 0), new Vector3(4, 4, 0),
                new Vector3(3, 4, 0), new Vector3(3, 1, 0), new Vector3(1, 1, 0),
                new Vector3(1, 4, 0), new Vector3(0, 4, 0) }, Vector3.forward);
        }

        static void Reject(Vector3[] points, Vector3 normal)
        {
            Assert.IsFalse(StructureProxySimpleDomain.TryTriangulateLoop(points, normal, 1000000,
                CancellationToken.None, out var indices, out _, out string reason));
            Assert.IsEmpty(indices);
            Assert.IsNotEmpty(reason);
        }

        [Test]
        public void RejectsCrossingTouchingAndOverlappingEdges()
        {
            Reject(new[] { Vector3.zero, new Vector3(3, 3, 0), new Vector3(0, 3, 0),
                new Vector3(3, 0, 0) }, Vector3.forward);
            Reject(new[] { Vector3.zero, new Vector3(4, 0, 0), new Vector3(4, 4, 0),
                new Vector3(2, 0, 0), new Vector3(0, 4, 0) }, Vector3.forward);
            Reject(new[] { Vector3.zero, new Vector3(4, 0, 0), new Vector3(4, 2, 0),
                new Vector3(1, 2, 0), new Vector3(1, 0, 0), new Vector3(3, 0, 0),
                new Vector3(3, 3, 0), new Vector3(0, 3, 0) }, Vector3.forward);
            Reject(new[] { Vector3.zero, new Vector3(4, 0, 0), new Vector3(2, 0, .001f),
                new Vector3(2, 3, 0), new Vector3(0, 3, 0) }, Vector3.forward);
        }

        [Test]
        public void RejectsRepeatedPointsAndProjectionCollapsedEdges()
        {
            Reject(new[] { Vector3.zero, Vector3.right, Vector3.right, Vector3.up }, Vector3.forward);
            Reject(new[] { Vector3.zero, Vector3.right, Vector3.one, Vector3.zero, Vector3.up }, Vector3.forward);
            Reject(new[] { Vector3.zero, Vector3.forward, Vector3.right, Vector3.up }, Vector3.forward);
        }

        [Test]
        public void RejectsInvalidCoordinatesNormalsAndVertexCounts()
        {
            Reject(null, Vector3.forward);
            Reject(new[] { Vector3.zero, Vector3.right }, Vector3.forward);
            Reject(new Vector3[513], Vector3.forward);
            Reject(new[] { Vector3.zero, Vector3.right, new Vector3(float.NaN, 1, 0) }, Vector3.forward);
            Reject(new[] { Vector3.zero, Vector3.right, new Vector3(0, float.PositiveInfinity, 0) }, Vector3.forward);
            Reject(Concave(), Vector3.zero);
            Reject(Concave(), new Vector3(0, 0, float.PositiveInfinity));
            Reject(Concave(), Vector3.forward * 1e-30f);
            Reject(Concave(), Vector3.forward * float.MaxValue);
            Reject(new[] { Vector3.zero, Vector3.right, Vector3.right * 2 }, Vector3.forward);
        }

        [TestCase(.001f)]
        [TestCase(1e-12f)]
        [TestCase(1e-24f)]
        [TestCase(1e20f)]
        public void RejectsFloatDegenerateOrOverflowedOutputNormals(float scale)
        {
            Reject(new[] { Vector3.zero, Vector3.right * scale, Vector3.up * scale }, Vector3.forward);
        }

        [Test]
        public void WorkLimitIsExactAndFailurePublishesNoPartialTriangles()
        {
            var points = Concave();
            Assert.IsTrue(StructureProxySimpleDomain.TryTriangulateLoop(points, Vector3.forward, 1000000,
                CancellationToken.None, out var expected, out int needed, out _));
            Assert.IsTrue(StructureProxySimpleDomain.TryTriangulateLoop(points, Vector3.forward, needed,
                CancellationToken.None, out var actual, out int used, out _));
            Assert.AreEqual(needed, used); CollectionAssert.AreEqual(expected, actual);
            Assert.IsFalse(StructureProxySimpleDomain.TryTriangulateLoop(points, Vector3.forward, needed - 1,
                CancellationToken.None, out var partial, out used, out string reason));
            Assert.IsEmpty(partial); Assert.LessOrEqual(used, needed - 1); StringAssert.Contains("work", reason);
            Assert.IsFalse(StructureProxySimpleDomain.TryTriangulateLoop(points, Vector3.forward, 0,
                CancellationToken.None, out partial, out used, out _));
            Assert.IsEmpty(partial); Assert.AreEqual(0, used);
        }

        [Test]
        public void CancellationIsNotConvertedIntoInvalidGeometry()
        {
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                Assert.Throws<OperationCanceledException>(() => StructureProxySimpleDomain.TryTriangulateLoop(
                    Concave(), Vector3.forward, 1000000, cancellation.Token, out _, out _, out _));
            }
        }
    }
}
