using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>A strip's UV2 taken over in the plane of its two long axes, from the side of the strip the vertex is on.</summary>
    public class StripParameterizationTests
    {
        sealed class Strip
        {
            internal readonly List<Vector3> Positions = new List<Vector3>();
            internal readonly List<Vector2> Uv2 = new List<Vector2>();
            internal readonly List<int> Triangles = new List<int>();
            internal UvShell Shell;

            // A sheet of cells of the given size, its UV2 the place on it in cells, moved by a step on a further side.
            internal Strip Sheet(int columns, int rows, float cell, Vector3 along, Vector3 across, Vector3 origin, bool turned, float uvShift)
            {
                int first = Positions.Count;
                for (int row = 0; row <= rows; ++row)
                    for (int column = 0; column <= columns; ++column)
                    {
                        Positions.Add(origin + (along * column + across * row) * cell);
                        Uv2.Add(new Vector2(column + uvShift, row));
                    }
                for (int row = 0; row < rows; ++row)
                    for (int column = 0; column < columns; ++column)
                    {
                        int a = first + row * (columns + 1) + column, b = a + 1, c = b + columns + 1, d = c - 1;
                        Triangles.AddRange(turned ? new[] { a, b, c, a, c, d } : new[] { a, c, b, a, d, c });
                    }
                Shell = new UvShell { faceIndices = Enumerable.Range(0, Triangles.Count / 3).ToList(), vertexIndices = new HashSet<int>(Triangles) };
                return this;
            }

            internal bool Axes(out Vector3 along, out Vector3 across, out Vector3 centre) =>
                StripParameterization.IsRibbon(Shell, Positions.ToArray(), Triangles.ToArray(), out along, out across, out centre);
        }

        static Dictionary<int, Vector2> Transfer(Strip source, Vector3[] targets, Vector3[] normals)
        {
            Assert.IsTrue(source.Axes(out var along, out var across, out var centre));
            var target = new UvShell { vertexIndices = new HashSet<int>(Enumerable.Range(0, targets.Length)) };
            return StripParameterization.TransferNormalFiltered(target, source.Shell, targets, normals, source.Positions.ToArray(),
                null, source.Uv2.ToArray(), source.Triangles.ToArray(), null, null, null, along, across, centre);
        }

        // Cells of 5 mm down to a fifth of one, where the square of a face's area is a very small number.
        [TestCase(.005f)]
        [TestCase(.0009f)]
        [TestCase(.0002f)]
        public void AVertexTakesThePlaceItHasOnASmallFace(float cell)
        {
            var strip = new Strip().Sheet(40, 3, cell, Vector3.right, Vector3.forward, Vector3.zero, false, 0f);
            var random = new System.Random(5);
            var places = Enumerable.Range(0, 100).Select(_ => new Vector2((float)random.NextDouble() * 40f, (float)random.NextDouble() * 3f)).ToArray();
            var uv2 = Transfer(strip, places.Select(p => new Vector3(p.x, 0f, p.y) * cell).ToArray(), null);
            Assert.AreEqual(places.Length, uv2.Count);
            for (int i = 0; i < places.Length; ++i)
                Assert.Less(Vector2.Distance(places[i], uv2[i]), .01f, $"vertex {i}");
        }

        // A strip along each axis in each of the planes it can lie in, and one aslant.
        [TestCase(1f, 0f, 0f, 0f, 1f, 0f)]
        [TestCase(1f, 0f, 0f, 0f, 0f, 1f)]
        [TestCase(0f, 1f, 0f, 1f, 0f, 0f)]
        [TestCase(0f, 1f, 0f, 0f, 0f, 1f)]
        [TestCase(0f, 0f, 1f, 1f, 0f, 0f)]
        [TestCase(0f, 0f, 1f, 0f, 1f, 0f)]
        [TestCase(.6f, .8f, 0f, -.8f, .6f, 0f)]
        public void TheAxesLieInTheStrip(float x, float y, float z, float acrossX, float acrossY, float acrossZ)
        {
            Vector3 along = new Vector3(x, y, z), across = new Vector3(acrossX, acrossY, acrossZ);
            var strip = new Strip().Sheet(40, 4, .05f, along, across, Vector3.one, false, 0f);
            Assert.IsTrue(strip.Axes(out var principal, out var secondary, out _));
            Assert.AreEqual(1f, Mathf.Abs(Vector3.Dot(principal, along)), 1e-3f);
            Assert.AreEqual(1f, Mathf.Abs(Vector3.Dot(secondary, across)), 1e-3f);
        }

        [TestCase(.02f)]
        [TestCase(.001f)]
        public void AVertexTakesTheSideItFaces(float cell)
        {
            // A belt: two sheets on one place, facing apart, the lower one's UV2 beside the upper one's.
            var strip = new Strip().Sheet(30, 2, cell, Vector3.right, Vector3.forward, Vector3.zero, false, 0f)
                .Sheet(30, 2, cell, Vector3.right, Vector3.forward, Vector3.down * cell * .1f, true, 100f);
            var upper = MeshGeometry.UnitDirection(Vector3.Cross(strip.Positions[strip.Triangles[1]] - strip.Positions[strip.Triangles[0]],
                strip.Positions[strip.Triangles[2]] - strip.Positions[strip.Triangles[0]]));
            var targets = Enumerable.Range(0, 60).Select(i => new Vector3(i * .5f + .1f, 0f, i % 4 * .5f + .1f) * cell).ToArray();
            var above = Transfer(strip, targets, targets.Select(_ => upper).ToArray());
            var below = Transfer(strip, targets, targets.Select(_ => -upper).ToArray());
            for (int i = 0; i < targets.Length; ++i)
            {
                var place = new Vector2(targets[i].x, targets[i].z) / cell;
                Assert.Less(Vector2.Distance(place, above[i]), .01f, $"vertex {i} from above");
                Assert.Less(Vector2.Distance(place + Vector2.right * 100f, below[i]), .01f, $"vertex {i} from below");
            }
        }

        [Test]
        public void TheFaceFoundIsTheNearestOfThemAll()
        {
            // Loose faces of every size and direction: each on its own, so that no two are equally near.
            var random = new System.Random(11);
            Vector3 Point(float size) => new Vector3((float)random.NextDouble() - .5f, (float)random.NextDouble() - .5f, (float)random.NextDouble() - .5f) * size;
            var source = new Strip();
            for (int f = 0; f < 300; ++f)
            {
                var centre = new Vector3((float)random.NextDouble() * 8f, 0f, 0f) + Point(1f);
                for (int corner = 0; corner < 3; ++corner)
                {
                    source.Positions.Add(centre + Point(.3f));
                    source.Uv2.Add(new Vector2(f, corner));
                    source.Triangles.Add(source.Triangles.Count);
                }
            }
            source.Shell = new UvShell { faceIndices = Enumerable.Range(0, 300).ToList(), vertexIndices = new HashSet<int>(source.Triangles) };
            Assert.IsTrue(source.Axes(out var along, out var across, out var middle));
            var targets = Enumerable.Range(0, 200).Select(_ => new Vector3((float)random.NextDouble() * 9f - .5f, 0f, 0f) + Point(3f)).ToArray();
            var normals = targets.Select((_, i) => i % 5 == 0 ? Vector3.zero : Point(1f).normalized).ToArray();
            var found = Transfer(source, targets, normals);

            Vector2 Flat(Vector3 p) => new Vector2(Vector3.Dot(p - middle, along), Vector3.Dot(p - middle, across));
            for (int i = 0; i < targets.Length; ++i)
            {
                float Distance(int f) => TriangleBvh2D.PointToTri2D(Flat(targets[i]), Flat(source.Positions[f * 3]),
                    Flat(source.Positions[f * 3 + 1]), Flat(source.Positions[f * 3 + 2]), out _, out _, out _);
                var facing = Enumerable.Range(0, 300).Where(f => Vector3.Dot(normals[i], Vector3.Cross(
                    source.Positions[f * 3 + 1] - source.Positions[f * 3], source.Positions[f * 3 + 2] - source.Positions[f * 3])) > 0f).ToList();
                if (facing.Count == 0) facing = Enumerable.Range(0, 300).ToList();
                // UV2's first number is the face the value came from: every corner of a face has it.
                Assert.AreEqual(facing.Min(Distance), Distance(Mathf.RoundToInt(found[i].x)), $"vertex {i}");
            }
        }
    }
}
