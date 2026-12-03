using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// The vertices xatlas gives no chart (faces without area) come back at (0,0). They take
    /// their place from the charted vertices next to them, so no charted face is drawn out
    /// to the atlas corner.
    /// </summary>
    public class XatlasOrphanVertexTests
    {
        static void AssertNear(Vector2 expected, Vector2 actual) =>
            Assert.Less((expected - actual).magnitude, 1e-5f, $"expected {expected}, got {actual}");

        [Test]
        public void AnOrphanGoesToThePlacedCornersOfItsFace()
        {
            var uv = new[] { new Vector2(.6f, .6f), new Vector2(.8f, .6f), Vector2.zero };
            int placed = XatlasRepack.PlaceOrphans(uv, new[] { 0, 1, 2 }, new[] { false, false, true }, out int faces);
            Assert.AreEqual(1, placed);
            Assert.AreEqual(1, faces);
            AssertNear(new Vector2(.7f, .6f), uv[2]);
        }

        [Test]
        public void AFaceOfOrphansDoesNotPullItsNeighbourToTheCorner()
        {
            // Vertex 2 is in a face with two charted corners and in a face of three orphans:
            // the second says nothing of where it belongs.
            var uv = new[] { new Vector2(.6f, .6f), new Vector2(.8f, .6f), Vector2.zero, Vector2.zero, Vector2.zero };
            int placed = XatlasRepack.PlaceOrphans(uv, new[] { 0, 1, 2, 2, 3, 4 },
                new[] { false, false, true, true, true }, out int faces);
            Assert.AreEqual(3, placed);
            Assert.AreEqual(2, faces);
            AssertNear(new Vector2(.7f, .6f), uv[2]);
            // The rest of the orphans follow it in the next pass: nothing is left at the corner.
            AssertNear(uv[2], uv[3]);
            AssertNear(uv[2], uv[4]);
        }

        [Test]
        public void OrphansJoinedToNoChartStayWhereTheyAre()
        {
            var uv = new[] { Vector2.zero, Vector2.zero, Vector2.zero, new Vector2(.5f, .5f) };
            int placed = XatlasRepack.PlaceOrphans(uv, new[] { 0, 1, 2 }, new[] { true, true, true, false }, out int faces);
            Assert.AreEqual(0, placed);
            Assert.AreEqual(1, faces);
            AssertNear(Vector2.zero, uv[0]);
        }

        [Test]
        public void AnOrphanBetweenTwoChartsTakesTheMeanOfItsFaces()
        {
            var uv = new[] { new Vector2(.2f, .2f), new Vector2(.4f, .2f), Vector2.zero, new Vector2(.6f, .8f), new Vector2(.8f, .8f) };
            XatlasRepack.PlaceOrphans(uv, new[] { 0, 1, 2, 2, 3, 4 }, new[] { false, false, true, false, false }, out _);
            AssertNear(new Vector2(.5f, .5f), uv[2]);
        }

        [Test]
        public void AChartWinsOverNoChartForAVertexOfBoth()
        {
            // Mesh vertex 0 comes out of xatlas twice: once in chart 0 (one face), once with no
            // chart (two faces without area). The chart's UV is its UV.
            const uint none = uint.MaxValue;
            uint[] xref = { 0, 1, 2, 0, 3, 4, 5 };
            float[] outUv = { .5f, .5f, .7f, .5f, .5f, .7f, 0, 0, 0, 0, 0, 0, 0, 0 };
            uint[] chart = { 0, 0, 0, none, none, none, none };
            uint[] indices = { 0, 1, 2, 3, 4, 5, 3, 5, 6 };
            int[] tris = { 0, 1, 2, 0, 3, 4, 0, 4, 5 };
            XatlasRepack.AssignUv2(6, 3, tris, 7, xref, outUv, chart, indices.Length, indices,
                out var uv, out var vertexChart, out int conflicts);
            Assert.AreEqual(1, conflicts);
            Assert.AreEqual(0u, vertexChart[0]);
            AssertNear(new Vector2(.5f, .5f), uv[0]);
            Assert.AreEqual(none, vertexChart[3]);
        }
    }
}
