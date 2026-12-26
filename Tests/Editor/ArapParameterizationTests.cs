using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>What the as-rigid-as-possible unwrap makes of a chart, on plain arrays.</summary>
    public sealed class ArapParameterizationTests
    {
        /// <summary>A sheet of nx by ny quads: at (x, y) of the unit square it lies at `at(x, y)`, with that texture UV.</summary>
        sealed class Sheet
        {
            readonly Vector3[] positions;
            readonly int[] triangles;
            readonly float[] uv;

            internal Sheet(int nx, int ny, Func<float, float, Vector3> at, Func<float, float, Vector2> texture, int firstCorner = 0)
            {
                positions = new Vector3[(nx + 1) * (ny + 1)];
                uv = new float[positions.Length * 2];
                for (int v = 0; v < positions.Length; v++)
                {
                    float x = v % (nx + 1) / (float)nx, y = v / (nx + 1) / (float)ny;
                    positions[v] = at(x, y);
                    var t = texture(x, y);
                    uv[v * 2] = t.x; uv[v * 2 + 1] = t.y;
                }
                var list = new List<int>();
                for (int y = 0; y < ny; y++)
                    for (int x = 0; x < nx; x++)
                    {
                        int a = y * (nx + 1) + x, b = a + 1, c = a + nx + 1, d = c + 1;
                        foreach (var face in new[] { new[] { a, b, c }, new[] { b, d, c } })
                            for (int corner = 0; corner < 3; corner++) list.Add(face[(corner + firstCorner) % 3]);
                    }
                triangles = list.ToArray();
            }

            internal bool Unwrap(int iterations) => ArapParameterization.Reparameterize(positions, triangles,
                Enumerable.Range(0, triangles.Length / 3).ToArray(), Enumerable.Range(0, positions.Length).ToArray(),
                uv, iterations, out _);

            /// <summary>The longest edge of the layout against the shortest, each measured by its length on the sheet: 1 is the sheet itself.</summary>
            internal double Stretch()
            {
                double least = double.MaxValue, most = 0;
                for (int i = 0; i < triangles.Length; i++)
                {
                    int a = triangles[i], b = triangles[i % 3 == 2 ? i - 2 : i + 1];
                    double length = Math.Sqrt(Math.Pow(uv[a * 2] - uv[b * 2], 2) + Math.Pow(uv[a * 2 + 1] - uv[b * 2 + 1], 2))
                        / (positions[a] - positions[b]).magnitude;
                    least = Math.Min(least, length); most = Math.Max(most, length);
                }
                return most / least;
            }
        }

        static Vector3 Flat(float x, float y) => new Vector3(x, y, 0);

        [TestCase(.02f)]
        [TestCase(.1f)]
        [TestCase(1f)]
        [TestCase(30f)]
        public void AStretchedChartIsLaidOutAtAnySizeOfTheModel(float size)
        {
            var plate = new Sheet(10, 10, (x, y) => Flat(x, y) * size, (x, y) => new Vector2(x, y * .5f));
            Assert.IsTrue(plate.Unwrap(10));
            Assert.Less(plate.Stretch(), 1.01);
        }

        [Test]
        public void ACollapsedChartUnfoldsWhicheverCornerItsTrianglesStartAt([Values(0, 1, 2)] int firstCorner)
        {
            var sheet = new Sheet(10, 10, Flat, (x, y) => new Vector2(x, .5f), firstCorner);
            Assert.IsTrue(sheet.Unwrap(25));
            Assert.Less(sheet.Stretch(), 1.01);
        }

        [Test]
        public void AMirroredChartWithACollapsedFaceIsLaidFlatWhicheverCornerItsTrianglesStartAt([Values(0, 1, 2)] int firstCorner)
        {
            const int cells = 40;
            Vector2 Mirrored(float x, float y) => new Vector2(-(x > .99f && y > .99f ? (cells - 1) / (float)cells : x), y * 2);
            var sheet = new Sheet(cells, cells, (x, y) => new Vector3(x, y, Mathf.Sin(x * 3) * .2f), Mirrored, firstCorner);
            Assert.IsTrue(sheet.Unwrap(10));
            Assert.Less(sheet.Stretch(), 1.05);
        }
    }
}
