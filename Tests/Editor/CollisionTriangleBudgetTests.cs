using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>Simplified collision by a triangle budget, Max Error as its cap, and the words of the estimate before Generate.</summary>
    public class CollisionTriangleBudgetTests
    {
        // A closed UV sphere of radius 1: smooth, so only the budget or the error stops the simplification.
        static void Sphere(int around, int up, out Vector3[] positions, out int[] indices)
        {
            var points = new List<Vector3> { Vector3.up };
            for (int j = 1; j < up; j++)
                for (int i = 0; i < around; i++)
                {
                    float t = Mathf.PI * j / up, a = 2 * Mathf.PI * i / around;
                    points.Add(new Vector3(Mathf.Sin(t) * Mathf.Cos(a), Mathf.Cos(t), Mathf.Sin(t) * Mathf.Sin(a)));
                }
            points.Add(Vector3.down);
            int bottom = points.Count - 1;
            var tris = new List<int>();
            for (int i = 0; i < around; i++)
            {
                int n = (i + 1) % around;
                tris.AddRange(new[] { 0, 1 + n, 1 + i });
                int last = 1 + (up - 2) * around;
                tris.AddRange(new[] { bottom, last + i, last + n });
            }
            for (int j = 0; j < up - 2; j++)
                for (int i = 0; i < around; i++)
                {
                    int n = (i + 1) % around, a = 1 + j * around;
                    tris.AddRange(new[] { a + i, a + n, a + around + i, a + n, a + around + n, a + around + i });
                }
            positions = points.ToArray();
            indices = tris.ToArray();
        }

        [Test]
        public void TheBudgetIsReachedWhereTheErrorAllows()
        {
            Sphere(48, 24, out var positions, out var indices);
            var result = CollisionSimplifier.Simplify(positions, indices,
                new CollisionSimplifier.Settings { targetTriangles = 200, maxError = .05f, featureAngle = 60 });
            Assert.IsTrue(result.ok, result.error);
            Assert.LessOrEqual(result.indices.Length / 3, 220);
            Assert.Greater(result.indices.Length / 3, 100, "Stops at the budget, not at as few as the error allows.");
        }

        [Test]
        public void MaxErrorStopsBeforeTheBudget()
        {
            Sphere(48, 24, out var positions, out var indices);
            var result = CollisionSimplifier.Simplify(positions, indices,
                new CollisionSimplifier.Settings { targetTriangles = 50, maxError = .0005f, featureAngle = 60 });
            Assert.IsTrue(result.ok, result.error);
            Assert.Greater(result.indices.Length / 3, 50 * 1.1f + 2, "A sphere within 0.05% of its size needs more than 50 triangles.");
            var line = new CollisionSimplifiedEstimate.Line { mesh = "Ball", sourceTriangles = result.sourceTriangles, resultTriangles = result.indices.Length / 3 };
            Assert.IsTrue(CollisionSimplifiedEstimate.OverBudget(line, new CollisionSimplifier.Settings { targetTriangles = 50 }));
        }

        [Test]
        public void TheRatioIsTheTighterOfRatioAndBudget()
        {
            Assert.AreEqual(.25f, CollisionSimplifier.TargetRatio(new CollisionSimplifier.Settings { targetTriangles = 250 }, 1000), 1e-6f);
            Assert.AreEqual(.1f, CollisionSimplifier.TargetRatio(new CollisionSimplifier.Settings { targetTriangles = 250, targetRatio = .1f }, 1000), 1e-6f);
            Assert.AreEqual(1f, CollisionSimplifier.TargetRatio(new CollisionSimplifier.Settings { targetTriangles = 5000 }, 1000), "A mesh under the budget keeps its triangles.");
            Assert.AreEqual(0f, CollisionSimplifier.TargetRatio(new CollisionSimplifier.Settings(), 1000), "No budget: as few as the error allows.");
            Assert.IsFalse(CollisionSimplifier.ValidSettings(new CollisionSimplifier.Settings { targetTriangles = -1 }));
        }

        [Test]
        public void TheEstimateSaysTheTrianglesBeforeGenerate()
        {
            var settings = new CollisionSimplifier.Settings { targetTriangles = 256 };
            var lines = new List<CollisionSimplifiedEstimate.Line>
            {
                new CollisionSimplifiedEstimate.Line { mesh = "Wall", sourceTriangles = 12000, resultTriangles = 250, error = .012f },
                new CollisionSimplifiedEstimate.Line { mesh = "Pipe", sourceTriangles = 3000, resultTriangles = 900, error = .02f },
                new CollisionSimplifiedEstimate.Line { mesh = "Glass", failure = "Mesh has no faces with area" },
            };
            var words = CollisionSimplifiedEstimate.Words(lines, settings);
            Assert.AreEqual((UiState.Warning, "1,150 triangles in 2 meshes (from 15,000), at most 0.02 units off"), words[0]);
            StringAssert.StartsWith("1 mesh needs more than 256 triangles", words[1].text);
            Assert.AreEqual((UiState.Ok, "Wall: 12,000 → 250 triangles"), words[2]);
            Assert.AreEqual((UiState.Warning, "Pipe: 3,000 → 900 triangles"), words[3]);
            Assert.AreEqual((UiState.Error, "Glass: Mesh has no faces with area"), words[4]);
            Assert.IsEmpty(CollisionSimplifiedEstimate.Words(null, settings));
        }
    }
}
