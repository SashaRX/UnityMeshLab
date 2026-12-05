using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeNavMeshCaptureTests
    {
        private static ProbeTriangle Triangle(int area = 0) => new ProbeTriangle(
            Vector3.zero, new Vector3(0f, 0f, 2f), new Vector3(2f, 0f, 0f), Vector3.up, area, false);

        [TestCase(0, 1, 2)]
        [TestCase(0, 2, 1)]
        [TestCase(1, 0, 2)]
        [TestCase(1, 2, 0)]
        [TestCase(2, 0, 1)]
        [TestCase(2, 1, 0)]
        public void ExistingTriangleIsRemovedRegardlessOfVertexOrderOrWinding(int first, int second, int third)
        {
            // Equal x and y coordinates exercise comparisons on every axis. A global triangulation may renumber
            // vertices and reorder data instances; neither should turn an existing triangle into a new one.
            var cases = new[]
            {
                new[] { new Vector3(0f, 3f, 1f), new Vector3(3f, 0f, 2f), new Vector3(0f, 3f, 4f) },
                new[] { new Vector3(1f, 0f, 1f), new Vector3(1f, 0f, 3f), new Vector3(1f, 2f, 1f) },
            };
            foreach (var vertices in cases)
            {
                var existing = new ProbeTriangle(vertices[0], vertices[1], vertices[2], Vector3.up, 3, false);
                var reordered = new ProbeTriangle(vertices[first], vertices[second], vertices[third], Vector3.down, 3, false);
                var added = Triangle(7);

                var result = ProbeNavMeshCapture.WithoutExisting(
                    new List<ProbeTriangle> { added, reordered }, new List<ProbeTriangle> { existing });

                CollectionAssert.AreEqual(new[] { added }, result);
            }
        }

        [TestCase(1, 2, 1)]
        [TestCase(2, 4, 2)]
        [TestCase(2, 2, 0)]
        public void CoincidentBuiltCopiesSurviveAfterOnlyExistingCopiesAreRemoved(int oldCount, int totalCount, int expected)
        {
            // Several registered data objects can have exactly the same floor. A set difference would discard the
            // new floor too; the number of pre-existing copies, rather than mere membership, must be subtracted.
            var triangle = Triangle();
            var existing = new List<ProbeTriangle>();
            var all = new List<ProbeTriangle>();
            for (int i = 0; i < oldCount; i++) existing.Add(triangle);
            for (int i = 0; i < totalCount; i++) all.Add(triangle);

            var result = ProbeNavMeshCapture.WithoutExisting(all, existing);

            Assert.AreEqual(expected, result.Count);
            foreach (var kept in result) Assert.AreEqual(triangle, kept);
        }

        [Test]
        public void CoincidentTrianglesInDifferentNavMeshAreasAreNotSubtracted()
        {
            var oldArea = Triangle(2);
            var newArea = Triangle(5);

            var result = ProbeNavMeshCapture.WithoutExisting(
                new List<ProbeTriangle> { newArea, oldArea }, new List<ProbeTriangle> { oldArea });

            CollectionAssert.AreEqual(new[] { newArea }, result);
        }

        [Test]
        public void NearCoincidentBuiltTriangleIsKeptUsingExactPositions()
        {
            var existing = Triangle();
            var added = existing;
            added.a.y += .000001f;
            Assert.IsTrue(existing.a == added.a, "The fixture must be within Unity's approximate Vector3 operator equality.");
            Assert.IsFalse(existing.a.Equals(added.a), "These are still distinct positions in the triangulation.");

            var result = ProbeNavMeshCapture.WithoutExisting(
                new List<ProbeTriangle> { added, existing }, new List<ProbeTriangle> { existing });

            CollectionAssert.AreEqual(new[] { added }, result);
        }

        [Test]
        public void EmptyBaselineKeepsAllBuiltTrianglesIncludingDuplicates()
        {
            var triangle = Triangle();
            var all = new List<ProbeTriangle> { triangle, triangle, Triangle(4) };

            var result = ProbeNavMeshCapture.WithoutExisting(all, new List<ProbeTriangle>());

            CollectionAssert.AreEqual(all, result);
        }

        [Test]
        public void SubtractionPreservesInputSnapshotsAndTheOrderOfAddedTriangles()
        {
            var existingTriangle = Triangle();
            var first = Triangle(1);
            var last = Triangle(2);
            var all = new List<ProbeTriangle> { first, existingTriangle, last };
            var existing = new List<ProbeTriangle> { existingTriangle };
            var allBefore = all.ToArray();
            var existingBefore = existing.ToArray();

            var result = ProbeNavMeshCapture.WithoutExisting(all, existing);

            CollectionAssert.AreEqual(new[] { first, last }, result);
            CollectionAssert.AreEqual(allBefore, all);
            CollectionAssert.AreEqual(existingBefore, existing);
        }
    }
}
