using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>Where a shell would part along its hard edges, by the angles between its faces and not by their size.</summary>
    public class HardEdgeShellAnalyzerTests
    {
        // A strip of quads along X, turned by the given angle after the middle column.
        static (Vector3[] positions, int[] triangles) Strip(int cells, float size, float angle)
        {
            var positions = new List<Vector3>(); var triangles = new List<int>();
            var along = Vector3.right * size; var at = Vector3.zero;
            for (int i = 0; i <= cells; ++i)
            {
                positions.Add(at); positions.Add(at + Vector3.up * size);
                if (i == cells / 2) along = Quaternion.AngleAxis(angle, Vector3.up) * along;
                at += along;
                if (i == cells) continue;
                int v = i * 2;
                triangles.AddRange(new[] { v, v + 1, v + 2, v + 2, v + 1, v + 3 });
            }
            return (positions.ToArray(), triangles.ToArray());
        }

        static HardEdgeShellAnalyzer.AnalysisResult Analyze(Vector3[] positions, int[] triangles) =>
            HardEdgeShellAnalyzer.Analyze(UvShellExtractor.Extract(new Vector2[positions.Length], triangles), triangles, positions);

        // Cells down to under a millimetre: a face's normal does not depend on how small the face is.
        [TestCase(0.009f)]
        [TestCase(0.0027f)]
        [TestCase(0.0009f)]
        public void AFlatStripHasNoHardEdges(float size)
        {
            var (positions, triangles) = Strip(8, size, 0f);
            Assert.AreEqual(0, Analyze(positions, triangles).shellsWithHardEdges);
        }

        [TestCase(0.009f)]
        [TestCase(0.0009f)]
        public void ACornerPartsTheShellInTwo(float size)
        {
            var (positions, triangles) = Strip(8, size, 90f);
            var result = Analyze(positions, triangles);
            Assert.AreEqual(1, result.shellsWithHardEdges);
            Assert.AreEqual(1, result.shellsSplittable);
        }

        [Test]
        public void AFaceWithoutAreaDoesNotPartTheShell()
        {
            // Two quads joined only through a triangle whose three corners stand on one line.
            var positions = new[]
            {
                new Vector3(0, 0, 0), new Vector3(0, 2, 0), new Vector3(-1, 0, 0), new Vector3(-1, 2, 0), new Vector3(0, 1, 0),
                new Vector3(1, 0, 0), new Vector3(1, 1, 0),
            };
            var triangles = new[] { 2, 3, 0, 3, 1, 0, 0, 1, 4, 0, 4, 5, 5, 4, 6 };
            var result = Analyze(positions, triangles);
            Assert.AreEqual(0, result.shellsWithHardEdges);
            Assert.AreEqual(0, result.shellsSplittable);
        }
    }
}
