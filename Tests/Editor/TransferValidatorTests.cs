using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>The check of a lightmap UV for charts that lie on one another.</summary>
    public class TransferValidatorTests
    {
        sealed class Layout
        {
            readonly List<Vector2> uv = new List<Vector2>();
            readonly List<int> triangles = new List<int>();

            internal int Faces => triangles.Count / 3;

            // A square chart of side x side cells of two faces each, turned round its corner.
            internal Layout Chart(Vector2 corner, float size, int side, float degrees = 0f, int columns = 0)
            {
                if (columns == 0) columns = side;
                float cos = Mathf.Cos(degrees * Mathf.Deg2Rad), sin = Mathf.Sin(degrees * Mathf.Deg2Rad);
                int first = uv.Count;
                for (int y = 0; y <= side; y++)
                    for (int x = 0; x <= columns; x++)
                    {
                        var p = new Vector2(x, y) * (size / side);
                        uv.Add(corner + new Vector2(p.x * cos - p.y * sin, p.x * sin + p.y * cos));
                    }
                for (int y = 0; y < side; y++)
                    for (int x = 0; x < columns; x++)
                    {
                        int a = first + y * (columns + 1) + x, b = a + 1, c = b + columns + 1, d = c - 1;
                        triangles.AddRange(new[] { a, b, c, a, c, d });
                    }
                return this;
            }

            // Every row of cells with vertices of its own, as hard edges between the rows leave a chart.
            internal Layout WithRowsCutApart(int side)
            {
                var shared = uv.ToArray(); var corners = triangles.ToArray();
                uv.Clear();
                int perRow = corners.Length / side;
                for (int row = 0; row < side; row++)
                {
                    var own = new Dictionary<int, int>();
                    for (int i = row * perRow; i < (row + 1) * perRow; i++)
                    {
                        if (!own.TryGetValue(corners[i], out int vertex))
                        {
                            vertex = uv.Count;
                            own.Add(corners[i], vertex);
                            uv.Add(shared[corners[i]]);
                        }
                        triangles[i] = vertex;
                    }
                }
                return this;
            }

            internal TransferValidator.ValidationReport Check(GroupedShellTransfer.TransferResult transfer = null)
            {
                var positions = uv.Select(p => new Vector3(p.x, p.y, 0f)).ToArray();
                var report = TransferValidator.Validate(triangles.ToArray(), positions, uv.ToArray(), uv.ToArray(), transfer);
                TransferValidator.DetectUv2Overlaps(triangles.ToArray(), uv.ToArray(), report, transfer, false, default);
                return report;
            }
        }

        [TestCase(20)]
        [TestCase(24)]
        public void TwoLargeChartsOnOneAnotherAreFound(int side)
        {
            var layout = new Layout().Chart(new Vector2(.1f, .1f), .5f, side).Chart(new Vector2(.1f, .1f), .5f, side);
            var report = layout.Check();
            Assert.AreEqual(1, report.overlapShellPairs);
            Assert.AreEqual(2 * 2 * side * side, report.overlapTriangleCount);
            Assert.AreEqual(0, report.cleanCount);
            Assert.IsFalse(report.overlapScanUnfinished);
        }

        [Test]
        public void OnlyTheFacesThatLieOnOneAnotherAreMarked()
        {
            // The second chart starts on the last column of cells of the first.
            var report = new Layout().Chart(Vector2.zero, .4f, 4).Chart(new Vector2(.31f, 0f), .4f, 4).Check();
            Assert.AreEqual(1, report.overlapShellPairs);
            Assert.AreEqual(8 + 8, report.overlapTriangleCount);
            Assert.AreEqual(2 * 32 - 16, report.cleanCount);
        }

        [TestCase(0f)]
        [TestCase(17f)]
        [TestCase(33f)]
        public void ChartCutByHardEdgesDoesNotLieOnItself(float degrees)
        {
            const int side = 16;
            var layout = new Layout().Chart(new Vector2(.4f, .1f), .5f, side, degrees).WithRowsCutApart(side);
            var report = layout.Check();
            Assert.AreEqual(0, report.overlapShellPairs + report.overlapSameSrcPairs);
            Assert.AreEqual(layout.Faces, report.cleanCount);
        }

        [Test]
        public void ChartsOfOneSourceChartAreCountedApart()
        {
            var corner = new Vector2(.1f, .1f);
            var layout = new Layout().Chart(corner, .4f, 2).Chart(corner, .4f, 2).Chart(corner, .4f, 2).Chart(new Vector2(.6f, .6f), .3f, 2);
            var transfer = new GroupedShellTransfer.TransferResult
            {
                faceToTargetShell = Enumerable.Range(0, layout.Faces).Select(f => f / 8).ToArray(),
                targetShellToSourceShell = new[] { 5, 5, 2, 5 },
                targetShellMethod = new[] { 0, 1, 2, 0 },
            };
            var report = layout.Check(transfer);
            Assert.AreEqual(2, report.overlapShellPairs, "the third chart on each of the two before it");
            Assert.AreEqual(24, report.overlapTriangleCount);
            Assert.AreEqual(1, report.overlapSameSrcPairs, "the first two, which came from one source chart");
            Assert.AreEqual(16, report.overlapSameSrcTriCount);
        }

        [Test]
        public void AHeapOfFacesIsNotCalledFullyChecked()
        {
            var layout = new Layout();
            for (int i = 0; i < 1100; i++) layout.Chart(new Vector2(.1f, .1f), .4f, 1);
            var report = layout.Check();
            Assert.IsTrue(report.overlapScanUnfinished);
            Assert.Greater(report.overlapShellPairs, 0, "what was found is still told");
        }
    }
}
