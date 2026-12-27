using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>Flat areas of a collision mesh are rebuilt as a constrained Delaunay triangulation.</summary>
    public class CollisionPlanarRegionsTests
    {
        static readonly CollisionPlanarRegions.Settings Flat = new CollisionPlanarRegions.Settings { angle = 1, planeTolerance = 1e-4f };

        // A flat 24-gon fanned from one corner, as meshoptimizer leaves a flat area.
        static void Fan(out Vector3[] positions, out int[] indices)
        {
            const int n = 24;
            positions = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                float t = 2 * Mathf.PI * i / n;
                positions[i] = new Vector3(2 * Mathf.Cos(t), 0, Mathf.Sin(t));
            }
            var tris = new List<int>();
            for (int i = 1; i < n - 1; i++) tris.AddRange(new[] { 0, i + 1, i });
            indices = tris.ToArray();
        }

        static float MinAngle(Vector3[] p, int[] t)
        {
            float min = 180;
            for (int f = 0; f < t.Length; f += 3) min = Mathf.Min(min, CollisionTestShapes.MinAngle(p[t[f]], p[t[f + 1]], p[t[f + 2]]));
            return min;
        }

        static double Area(Vector3[] p, int[] t)
        {
            double area = 0;
            for (int f = 0; f < t.Length; f += 3) area += Vector3.Cross(p[t[f + 1]] - p[t[f]], p[t[f + 2]] - p[t[f]]).magnitude * .5;
            return area;
        }

        static HashSet<(Vector3, Vector3)> OpenEdges(Vector3[] p, int[] t)
        {
            var directed = new HashSet<(Vector3, Vector3)>();
            for (int f = 0; f < t.Length; f += 3)
                for (int k = 0; k < 3; k++) directed.Add((p[t[f + k]], p[t[f + (k + 1) % 3]]));
            var open = new HashSet<(Vector3, Vector3)>();
            foreach (var edge in directed) if (!directed.Contains((edge.Item2, edge.Item1))) open.Add(edge);
            return open;
        }

        [Test]
        public void FannedFaceGetsLargerAnglesWithTheSameAreaAndOutline()
        {
            Fan(out var positions, out var indices);
            Assert.Greater(CollisionPlanarRegions.NonDelaunayEdges(positions, indices, Flat), 0);
            CollisionPlanarRegions.Rebuild(positions, indices, Flat, out var rebuilt, out var tris, out var stats);
            Assert.Greater(stats.flips, 0);
            Assert.AreEqual(indices.Length, tris.Length);
            Assert.Greater(MinAngle(rebuilt, tris), MinAngle(positions, indices) * 2);
            Assert.Greater(MinAngle(rebuilt, tris), 10f);
            Assert.AreEqual(Area(positions, indices), Area(rebuilt, tris), 1e-5);
            CollectionAssert.AreEquivalent(OpenEdges(positions, indices), OpenEdges(rebuilt, tris));
            Assert.AreEqual(0, CollisionPlanarRegions.NonDelaunayEdges(rebuilt, tris, Flat));
        }

        [Test]
        public void FlatInnerAndStraightOutlineVerticesGoWithoutTJunctions()
        {
            // A subdivided box: points inside each side and along its edges, all flat.
            CollisionTestShapes.GridBox(new Vector3(2, 1, 1), 6, out var positions, out var indices);
            CollisionPlanarRegions.Rebuild(positions, indices, Flat, out var rebuilt, out var tris, out var stats);
            Assert.AreEqual(8, rebuilt.Length);
            Assert.AreEqual(12, tris.Length / 3);
            Assert.AreEqual(6, stats.regions);
            Assert.IsTrue(CollisionTestShapes.Watertight(rebuilt, tris, out string reason), reason);
        }

        [Test]
        public void BarrierEndsHaveNoNeedlesAndEveryFlatEdgeIsDelaunay()
        {
            CollisionTestShapes.Barrier(3, out var positions, out var indices);
            var result = CollisionSimplifier.Simplify(positions, indices, CollisionSimplifier.Settings.Default);
            Assert.IsTrue(result.ok, result.error);
            Assert.IsTrue(CollisionTestShapes.Watertight(result.positions, result.indices, out string reason), reason);
            Assert.AreEqual(0, CollisionPlanarRegions.NonDelaunayEdges(result.positions, result.indices, Flat));
            // The ends: two 14-corner outlines less their two straight points, 10 faces each.
            int ends = 0;
            float endAngle = 180;
            for (int f = 0; f < result.indices.Length; f += 3)
            {
                Vector3 a = result.positions[result.indices[f]], b = result.positions[result.indices[f + 1]], c = result.positions[result.indices[f + 2]];
                if (Mathf.Abs(Vector3.Cross(b - a, c - a).normalized.z) < .9f) continue;
                ends++;
                endAngle = Mathf.Min(endAngle, CollisionTestShapes.MinAngle(a, b, c));
            }
            Assert.AreEqual(20, ends);
            Assert.Greater(endAngle, 15f);
            // Each wall a rectangle in two faces: 12 walls, 24 faces.
            Assert.AreEqual(44, result.indices.Length / 3);
            Assert.AreEqual(24, result.positions.Length);
        }

        [Test]
        public void SubdividedBarrierAloneLosesOnlyFlatPoints()
        {
            CollisionTestShapes.Barrier(2, out var positions, out var indices);
            CollisionPlanarRegions.Rebuild(positions, indices, Flat, out var rebuilt, out var tris, out _);
            Assert.AreEqual(24, rebuilt.Length);
            Assert.AreEqual(44, tris.Length / 3);
            Assert.IsTrue(CollisionTestShapes.Watertight(rebuilt, tris, out string reason), reason);
            Assert.AreEqual(Area(positions, indices), Area(rebuilt, tris), 1e-4);
        }

        [Test]
        public void CurvedSurfaceIsLeftAlone()
        {
            var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            try
            {
                var mesh = sphere.GetComponent<MeshFilter>().sharedMesh;
                var source = mesh.vertices;
                var slots = MeshGeometry.WeldPositions(source, out int count);
                var welded = new Vector3[count];
                for (int v = 0; v < source.Length; v++) welded[slots[v]] = source[v];
                var tris = mesh.triangles;
                for (int i = 0; i < tris.Length; i++) tris[i] = slots[tris[i]];
                var kept = new List<int>();
                for (int f = 0; f < tris.Length; f += 3)
                    if (MeshGeometry.HasArea(welded[tris[f]], welded[tris[f + 1]], welded[tris[f + 2]])) kept.AddRange(new[] { tris[f], tris[f + 1], tris[f + 2] });
                CollisionPlanarRegions.Rebuild(welded, kept.ToArray(), Flat, out _, out var rebuilt, out var stats);
                Assert.AreEqual(kept.Count, rebuilt.Length);
                Assert.AreEqual(0, stats.removedVertices);
            }
            finally { Object.DestroyImmediate(sphere); }
        }

        [Test]
        public void HullFacesAreDelaunay()
        {
            var cylinder = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            var hulls = new List<Mesh>();
            try
            {
                var settings = CollisionMeshBuilder.ConvexDecompSettings.Default;
                settings.maxHulls = 1;
                settings.resolution = 10000;
                var result = CollisionMeshBuilder.BuildConvexDecomposition(cylinder.GetComponent<MeshFilter>().sharedMesh, settings);
                hulls.AddRange(result.hulls);
                Assert.IsTrue(result.ok, result.error);
                foreach (var hull in result.hulls)
                {
                    Assert.AreEqual(0, CollisionPlanarRegions.NonDelaunayEdges(hull.vertices, hull.triangles,
                        new CollisionPlanarRegions.Settings { angle = 1, planeTolerance = hull.bounds.size.magnitude * 1e-4f }));
                    Assert.LessOrEqual(hull.triangles.Length / 3, CollisionMeshBuilder.MaxConvexTriangles);
                    Physics.BakeMesh(SessionIds.UnityId(hull.SessionId()), true);
                }
            }
            finally
            {
                foreach (var hull in hulls) Object.DestroyImmediate(hull);
                Object.DestroyImmediate(cylinder);
            }
        }

        [Test]
        public void SameInputGivesTheSameTriangles()
        {
            Fan(out var positions, out var indices);
            CollisionPlanarRegions.Rebuild(positions, indices, Flat, out var a, out var first, out _);
            CollisionPlanarRegions.Rebuild(positions, indices, Flat, out var b, out var second, out _);
            CollectionAssert.AreEqual(a, b);
            CollectionAssert.AreEqual(first, second);
        }

        [Test]
        public void ADenseCurvedOutlineStaysWithinTheTolerance()
        {
            // A disc of 1,000 rim points fanned from one: taking rim points out one after another
            // must not let the outline drift from the rim by more than the tolerance in all.
            const int count = 1000;
            var positions = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                float t = 2 * Mathf.PI * i / count;
                positions[i] = new Vector3(Mathf.Cos(t), 0, Mathf.Sin(t));
            }
            var indices = new System.Collections.Generic.List<int>();
            for (int i = 1; i < count - 1; i++) indices.AddRange(new[] { 0, i + 1, i });
            var settings = new CollisionPlanarRegions.Settings { angle = 1, planeTolerance = 1e-3f };
            CollisionPlanarRegions.Rebuild(positions, indices.ToArray(), settings, out var rebuilt, out var tris, out var stats);
            Assert.Greater(stats.removedVertices, 0);
            Assert.LessOrEqual(CollisionTestShapes.SampledDistance(positions, indices.ToArray(), rebuilt, tris), 1e-3f + 1e-5f);
        }

        [Test]
        public void ACreaseInsideASeedsAngleStaysAnEdge()
        {
            // Every face is within 0.5° of the first, but the two faces on the edge from the centre
            // to the fifth rim point turn by about 0.6°: that edge is kept, the centre too.
            float h = Mathf.Tan(0.3f * Mathf.Deg2Rad);
            var positions = new[]
            {
                Vector3.zero, new Vector3(1, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1),
                new Vector3(-1, h, 0), new Vector3(0, -h, -1), new Vector3(1, 0, -1),
            };
            var indices = new List<int>();
            for (int i = 0; i < 6; i++) indices.AddRange(new[] { 0, 1 + (i + 1) % 6, 1 + i });
            var settings = new CollisionPlanarRegions.Settings { angle = 0.5f, planeTolerance = 0.1f };
            CollisionPlanarRegions.Rebuild(positions, indices.ToArray(), settings, out var rebuilt, out var tris, out _);
            Assert.IsTrue(HasEdge(rebuilt, tris, Vector3.zero, positions[5]), "the crease edge is gone");
        }

        [Test]
        public void AThinLoneFaceIsNotErased()
        {
            // A box and, nine units away, one thin triangle whose middle corner lies within the
            // tolerance of the line through the other two: the triangle is kept.
            CollisionTestShapes.GridBox(Vector3.one, 1, out var box, out var boxIndices);
            var positions = new List<Vector3>(box) { new Vector3(-1, 0, 10), new Vector3(0, 0.0001f, 10), new Vector3(1, 0, 10) };
            var indices = new List<int>(boxIndices) { box.Length, box.Length + 1, box.Length + 2 };
            var settings = new CollisionPlanarRegions.Settings { angle = 1, planeTolerance = 1e-3f };
            CollisionPlanarRegions.Rebuild(positions.ToArray(), indices.ToArray(), settings, out var rebuilt, out var tris, out _);
            bool kept = false;
            foreach (int v in tris) kept |= rebuilt[v].z > 5;
            Assert.IsTrue(kept, "the lone triangle was erased");
        }

        static bool HasEdge(Vector3[] p, int[] t, Vector3 a, Vector3 b)
        {
            for (int f = 0; f < t.Length; f += 3)
                for (int k = 0; k < 3; k++)
                {
                    Vector3 from = p[t[f + k]], to = p[t[f + (k + 1) % 3]];
                    if ((from == a && to == b) || (from == b && to == a)) return true;
                }
            return false;
        }
    }
}
