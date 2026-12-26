// EdgeAnalyzerTests.cs — what LOD Setup's Edges preview tells of a mesh's edges.
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class EdgeAnalyzerTests
    {
        const int Side = 3;

        Mesh mesh;

        [TearDown]
        public void TearDown()
        {
            if (mesh != null) Object.DestroyImmediate(mesh);
        }

        // A flat sheet of Side × Side cells, UV0 following the surface. With split its right column of cells has corners of
        // its own; the points of the cut take their UV0 moved by shift there.
        EdgeAnalyzer.EdgeReport OfSheet(bool split, Vector2 shift = default)
        {
            int points = Side + 1;
            var positions = new Vector3[points * points * 2];
            var uv = new Vector2[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                int place = i % (points * points);
                positions[i] = new Vector3(place % points, place / points);
                uv[i] = (Vector2)positions[i] / Side + (i == place ? Vector2.zero : shift);
            }
            var triangles = new int[Side * Side * 6];
            for (int cell = 0; cell < Side * Side; cell++)
            {
                int a = cell / Side * points + cell % Side + (split && cell % Side == Side - 1 ? points * points : 0);
                new[] { a, a + points, a + 1, a + 1, a + points, a + points + 1 }.CopyTo(triangles, cell * 6);
            }
            mesh = new Mesh { vertices = positions, uv = uv, triangles = triangles };
            return EdgeAnalyzer.Analyze(mesh, out _);
        }

        [Test]
        public void AWholeSheetHasOnlyOpenAndInnerEdges()
        {
            var report = OfSheet(split: false);
            Assert.AreEqual(4 * Side, report.borderEdges);
            Assert.AreEqual(report.totalEdges - report.borderEdges, report.interiorEdges);
            Assert.AreEqual(0, report.uvFoldoverEdges);
            Assert.AreEqual(0, report.uvSeamEdges);
        }

        [Test]
        public void AnEdgeOfSplitVerticesWithOneUvIsCountedAsSuch()
        {
            var report = OfSheet(split: true);
            Assert.AreEqual(Side, report.uvFoldoverEdges);
            Assert.AreEqual(0, report.uvSeamEdges);
            Assert.AreEqual(report.totalEdges - report.borderEdges - Side, report.interiorEdges);
        }

        [Test]
        public void AnEdgeWhoseSidesHaveTwoUvsIsASeam()
        {
            var report = OfSheet(split: true, new Vector2(2f, 0f));
            Assert.AreEqual(Side, report.uvSeamEdges);
            Assert.AreEqual(0, report.uvFoldoverEdges);
        }
    }
}
