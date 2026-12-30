using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>Simplified collision keeps the shape edges and the error is in model units.</summary>
    public class CollisionSimplifierTests
    {
        [Test]
        public void GridBoxBecomesTwelveTrianglesOnItsEightCorners()
        {
            CollisionTestShapes.GridBox(new Vector3(2, 1, 1), 10, out var positions, out var indices);
            var result = CollisionSimplifier.Simplify(positions, indices, CollisionSimplifier.Settings.Default);
            Assert.IsTrue(result.ok, result.error);
            Assert.AreEqual(12, result.indices.Length / 3);
            Assert.AreEqual(8, result.positions.Length);
            foreach (var p in result.positions)
                Assert.AreEqual(new Vector3(1, .5f, .5f), new Vector3(Mathf.Abs(p.x), Mathf.Abs(p.y), Mathf.Abs(p.z)));
            Assert.IsTrue(CollisionTestShapes.Watertight(result.positions, result.indices, out string reason), reason);
            Assert.AreEqual(6, result.regions);
        }

        [Test]
        public void BarrierKeepsEveryShapeEdgeAndStaysWatertight()
        {
            CollisionTestShapes.Barrier(3, out var positions, out var indices);
            var result = CollisionSimplifier.Simplify(positions, indices, CollisionSimplifier.Settings.Default);
            Assert.IsTrue(result.ok, result.error);
            Assert.IsTrue(CollisionTestShapes.Watertight(result.positions, result.indices, out string reason), reason);
            var profile = CollisionTestShapes.BarrierProfile;
            int n = profile.Length;
            float length = CollisionTestShapes.BarrierLength;
            for (int i = 0; i < n; i++)
            {
                if (System.Array.IndexOf(CollisionTestShapes.BarrierStraight, i) >= 0) continue;
                // The shape edge along the barrier at each corner of the profile.
                Vector3 a = new Vector3(profile[i].x, profile[i].y, 0), b = new Vector3(profile[i].x, profile[i].y, length);
                Assert.AreEqual(1, CollisionTestShapes.EdgeCoverage(result.positions, result.indices, a, b, 1e-4f), 1e-3f, $"corner {i}");
            }
            for (int i = 0; i < n; i++)
            {
                // The outline of both ends, cut-out included.
                var p = profile[i];
                var q = profile[(i + 1) % n];
                foreach (float z in new[] { 0f, length })
                    Assert.AreEqual(1, CollisionTestShapes.EdgeCoverage(result.positions, result.indices,
                        new Vector3(p.x, p.y, z), new Vector3(q.x, q.y, z), 1e-4f), 1e-3f, $"outline {i} at z {z}");
            }
            float diagonal = CollisionSimplifier.Diagonal(positions);
            Assert.LessOrEqual(CollisionTestShapes.SampledDistance(positions, indices, result.positions, result.indices),
                CollisionSimplifier.DefaultMaxError * diagonal);
            // 12 walls and two ends of 12 corners: about 44 faces, never hundreds.
            Assert.LessOrEqual(result.indices.Length / 3, 60);
            Assert.Less(result.indices.Length, indices.Length / 20);
        }

        [Test]
        public void OpenGridKeepsItsBorder()
        {
            CollisionTestShapes.GridBox(new Vector3(2, 1, 1), 8, out var positions, out var indices);
            // The top face alone: an open square.
            var top = new System.Collections.Generic.List<int>();
            for (int f = 0; f < indices.Length; f += 3)
                if (positions[indices[f]].y > .49f && positions[indices[f + 1]].y > .49f && positions[indices[f + 2]].y > .49f)
                    top.AddRange(new[] { indices[f], indices[f + 1], indices[f + 2] });
            var result = CollisionSimplifier.Simplify(positions, top.ToArray(), CollisionSimplifier.Settings.Default);
            Assert.IsTrue(result.ok, result.error);
            Assert.AreEqual(2, result.indices.Length / 3);
            Assert.AreEqual(1, CollisionTestShapes.EdgeCoverage(result.positions, result.indices, new Vector3(-1, .5f, -.5f), new Vector3(1, .5f, -.5f), 1e-4f), 1e-3f);
        }

        [TestCase(.005f)]
        [TestCase(.05f)]
        public void AnOpenRimStaysOpenAndOnTheSourceRim(float maxError)
        {
            // An open hemisphere: its rim is the circle of radius 1 at y = 0.
            const int around = 48, up = 16;
            var positions = new Vector3[around * (up + 1)];
            for (int j = 0; j <= up; j++)
                for (int i = 0; i < around; i++)
                {
                    float t = Mathf.PI * .5f * j / up, a = 2 * Mathf.PI * i / around;
                    positions[j * around + i] = j == up ? Vector3.up : new Vector3(Mathf.Cos(t) * Mathf.Cos(a), Mathf.Sin(t), Mathf.Cos(t) * Mathf.Sin(a));
                }
            var indices = new System.Collections.Generic.List<int>();
            for (int j = 0; j < up; j++)
                for (int i = 0; i < around; i++)
                {
                    int a = j * around + i, b = j * around + (i + 1) % around;
                    indices.AddRange(new[] { a, a + around, b, b, a + around, b + around });
                }
            var result = CollisionSimplifier.Simplify(positions, indices.ToArray(), new CollisionSimplifier.Settings { maxError = maxError, featureAngle = 20, openMeshes = CollisionMeshBuilder.OpenMeshes.Leave });
            Assert.IsTrue(result.ok, result.error);
            Assert.Less(result.indices.Length, indices.Count);
            int open = 0;
            foreach (var edge in CollisionSurfaceRegions.EdgeFaces(result.indices))
            {
                if (edge.Value.Count != 1) continue;
                open++;
                foreach (int v in new[] { edge.Key.a, edge.Key.b })
                {
                    var p = result.positions[v];
                    Assert.AreEqual(0, p.y, 1e-5f);
                    Assert.AreEqual(1, new Vector2(p.x, p.z).magnitude, 1e-5f);
                }
            }
            Assert.GreaterOrEqual(open, 3);
        }

        [Test]
        public void ErrorIsAFractionOfTheDiagonalNotOfTheTriangles()
        {
            var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            try
            {
                var mesh = sphere.GetComponent<MeshFilter>().sharedMesh;
                var positions = mesh.vertices;
                var indices = mesh.triangles;
                var fine = CollisionSimplifier.Simplify(positions, indices, new CollisionSimplifier.Settings { maxError = .002f, featureAngle = 20 });
                var coarse = CollisionSimplifier.Simplify(positions, indices, new CollisionSimplifier.Settings { maxError = .05f, featureAngle = 20 });
                Assert.IsTrue(fine.ok, fine.error);
                Assert.IsTrue(coarse.ok, coarse.error);
                Assert.Less(coarse.indices.Length, fine.indices.Length);
                float diagonal = CollisionSimplifier.Diagonal(positions);
                Assert.LessOrEqual(fine.resultError, .002f * diagonal + diagonal * 2e-6f);
                Assert.LessOrEqual(CollisionTestShapes.SampledDistance(positions, indices, coarse.positions, coarse.indices), .05f * diagonal * 1.5f);
            }
            finally { Object.DestroyImmediate(sphere); }
        }

        [Test]
        public void TheEarlierPublicEntryPointStillWorks()
        {
            // Code outside the package may call BuildSimplified(Mesh, ratio, error); it is kept.
            var method = typeof(CollisionMeshBuilder).GetMethod("BuildSimplified",
                new[] { typeof(Mesh), typeof(float), typeof(float) });
            Assert.IsNotNull(method);
            Assert.IsTrue(method.IsPublic);
            CollisionTestShapes.GridBox(new Vector3(2, 1, 1), 6, out var positions, out var indices);
            var mesh = new Mesh();
            mesh.SetVertices(positions);
            mesh.SetTriangles(indices, 0);
            try
            {
                var result = (CollisionMeshBuilder.SimplifiedResult)method.Invoke(null, new object[] { mesh, 0f, .005f });
                Assert.IsTrue(result.ok, result.error);
                Assert.AreEqual(12, result.resultTriCount);
                Object.DestroyImmediate(result.mesh);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void SameInputGivesTheSameMesh()
        {
            CollisionTestShapes.Barrier(2, out var positions, out var indices);
            var first = CollisionSimplifier.Simplify(positions, indices, CollisionSimplifier.Settings.Default);
            var second = CollisionSimplifier.Simplify(positions, indices, CollisionSimplifier.Settings.Default);
            CollectionAssert.AreEqual(first.positions, second.positions);
            CollectionAssert.AreEqual(first.indices, second.indices);
        }

        [Test]
        public void ACancelEndsTheSimplificationBeforeItsRepair()
        {
            CollisionTestShapes.Barrier(4, out var positions, out var indices);
            // A face missing: a closed mesh needs no repair.
            indices = indices[3..];
            CollisionOpenRepair.ForgetRepairs();
            using var cancel = new System.Threading.CancellationTokenSource();
            cancel.Cancel();
            Assert.Throws<System.OperationCanceledException>(() => CollisionSimplifier.Simplify(positions, indices,
                new CollisionSimplifier.Settings { maxError = .01f, featureAngle = 30 }, cancel.Token));
        }

        // A mesh made ready once and reduced to several errors gives what each error gives by itself.
        [Test]
        public void AMeshPreparedOnceIsReducedToAnyError()
        {
            CollisionTestShapes.Barrier(4, out var positions, out var indices);
            var settings = new CollisionSimplifier.Settings { featureAngle = 180, openMeshes = CollisionMeshBuilder.OpenMeshes.Leave };
            var prepared = CollisionSimplifier.Prepare(positions, indices, settings);
            foreach (float error in new[] { .05f, .001f, .02f })
            {
                settings.maxError = error;
                var alone = CollisionSimplifier.Simplify(positions, indices, settings);
                var reduced = CollisionSimplifier.Reduce(prepared, error);
                Assert.IsTrue(alone.ok && reduced.ok, reduced.error);
                Assert.That(reduced.positions, Is.EqualTo(alone.positions), $"error {error}");
                Assert.That(reduced.indices, Is.EqualTo(alone.indices), $"error {error}");
                Assert.That(reduced.resultError, Is.EqualTo(alone.resultError), $"error {error}");
            }
        }

        [Test]
        public void AShapeEdgeBelowOneDegreeSurvivesTheFlatCleanup()
        {
            // A roof whose two sides meet at 0.6°: a shape edge at a 0.5° setting, one plane at the flat pass's 1°.
            float ridge = Mathf.Tan(.3f * Mathf.Deg2Rad);
            const int rows = 5;
            var positions = new Vector3[3 * rows];
            for (int x = 0; x < 3; x++)
                for (int z = 0; z < rows; z++)
                    positions[x * rows + z] = new Vector3(x, x == 1 ? ridge : 0, z * .25f);
            var indices = new List<int>();
            for (int x = 0; x < 2; x++)
                for (int z = 0; z < rows - 1; z++)
                {
                    int a = x * rows + z, b = (x + 1) * rows + z;
                    indices.AddRange(new[] { a, a + 1, b + 1, a, b + 1, b });
                }
            var result = CollisionSimplifier.Simplify(positions, indices.ToArray(),
                new CollisionSimplifier.Settings { maxError = .05f, featureAngle = .5f });
            Assert.IsTrue(result.ok, result.error);
            float top = 0;
            foreach (int i in result.indices) top = Mathf.Max(top, result.positions[i].y);
            Assert.AreEqual(ridge, top, 1e-6f);
        }

        [Test]
        public void FlatCleanupStaysWithinTheRequestedError()
        {
            var flat = CollisionSimplifier.FlatSettings(1f, .8f, 20f);
            Assert.LessOrEqual(flat.planeTolerance, .1f + 1e-6f);
            Assert.LessOrEqual(flat.angle, CollisionPlanarRegions.DefaultAngle);
            Assert.AreEqual(.5f, CollisionSimplifier.FlatSettings(1f, 0f, .5f).angle);
            var moved = new CollisionPlanarRegions.Stats { removedVertices = 3 };
            Assert.LessOrEqual(CollisionSimplifier.FinalError(.8f, flat, moved), 1f + 1e-5f);
            Assert.AreEqual(.8f, CollisionSimplifier.FinalError(.8f, flat, default));
            var flipped = new CollisionPlanarRegions.Stats { flips = 1 };
            Assert.Greater(CollisionSimplifier.FinalError(.8f, flat, flipped), .8f, "a flip moves the surface within the tolerance too");
            Assert.AreEqual(0f, CollisionSimplifier.FlatSettings(0f, 0f, 20f).planeTolerance, "no error budget, no cleanup");
            Assert.AreEqual(0f, CollisionSimplifier.FlatSettings(1f, 1f, 20f).planeTolerance, "meshoptimizer used the whole budget");
        }

        [TestCase(-.1f, 20f, 0f)]
        [TestCase(.01f, 200f, 0f)]
        [TestCase(.01f, 20f, 2f)]
        [TestCase(float.NaN, 20f, 0f)]
        public void InvalidSettingsAreRefused(float error, float angle, float ratio)
        {
            CollisionTestShapes.GridBox(Vector3.one, 2, out var positions, out var indices);
            var result = CollisionSimplifier.Simplify(positions, indices, new CollisionSimplifier.Settings { maxError = error, featureAngle = angle, targetRatio = ratio });
            Assert.IsFalse(result.ok);
            Assert.IsNotEmpty(result.error);
        }
    }
}
