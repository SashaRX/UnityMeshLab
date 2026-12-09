// MeshElementsTests.cs — a mesh's elements: polygons sharing a point are one element, numbered by first polygon.
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class MeshElementsTests
    {
        [Test]
        public void PolygonsSharingAPointAreOneElementNumberedInOrder()
        {
            // A quad and a triangle sharing point 2; a lone triangle; a quad touching the first quad through point 0.
            var sizes = new[] { 4, 3, 3, 4 };
            var corners = new[] { 0, 1, 2, 3, 2, 4, 5, 6, 7, 8, 9, 0, 10, 11 };
            var groups = MeshElements.PolygonGroups(sizes, corners, 12, out int count);
            Assert.AreEqual(2, count);
            CollectionAssert.AreEqual(new[] { 0, 0, 1, 0 }, groups);
        }

        [Test]
        public void UnusedPointsMakeNoElement()
        {
            var groups = MeshElements.PolygonGroups(new[] { 3, 3 }, new[] { 0, 1, 2, 5, 6, 7 }, 10, out int count);
            Assert.AreEqual(2, count);
            CollectionAssert.AreEqual(new[] { 0, 1 }, groups);
        }
    }
}
