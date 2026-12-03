using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyContourTests
    {
        static StructureProxySettings Settings(float tolerance, float depth = 0) => new StructureProxySettings {
            CellSize = .05f, ContourTolerance = tolerance, ExtrusionDepth = depth,
            SampleVisibility = false, PlaneDistanceTolerance = .001f, FillSmallHoles = false
        };

        static StructureProxyResult Build(StructureProxyAnalyticFixtures.Geometry source, StructureProxySettings settings) =>
            StructureProxyBuilder.Build(source.positions, source.indices, settings);

        static string Key(Vector3 p) => Math.Round(p.x * 100000) + "," + Math.Round(p.y * 100000) + "," + Math.Round(p.z * 100000);

        static Dictionary<string, List<Vector3[]>> Edges(StructureProxyResult mesh)
        {
            var edges = new Dictionary<string, List<Vector3[]>>();
            for (int i = 0; i < mesh.Indices.Length; i += 3)
                for (int j = 0; j < 3; j++) {
                    Vector3 a = mesh.Positions[mesh.Indices[i + j]];
                    Vector3 b = mesh.Positions[mesh.Indices[i + (j + 1) % 3]];
                    string ka = Key(a), kb = Key(b);
                    Assert.AreNotEqual(ka, kb, "No degenerate edges");
                    string key = string.CompareOrdinal(ka, kb) < 0 ? ka + "|" + kb : kb + "|" + ka;
                    if (!edges.TryGetValue(key, out var incident)) edges.Add(key, incident = new List<Vector3[]>());
                    incident.Add(new[] { a, b });
                }
            return edges;
        }

        static Vector3[][] Boundary(StructureProxyResult mesh) => Edges(mesh).Values.Where(e => e.Count == 1).Select(e => e[0]).ToArray();

        static float Distance(Vector3 p, Vector3[] edge)
        {
            Vector3 delta = edge[1] - edge[0];
            return Vector3.Distance(p, edge[0] + delta * Mathf.Clamp01(Vector3.Dot(p - edge[0], delta) / delta.sqrMagnitude));
        }

        static void AssertBoundaryDistance(Vector3[][] from, Vector3[][] to, float maximum, Bounds? region = null)
        {
            Assert.IsNotEmpty(to);
            int samples = 0;
            foreach (var edge in from)
                for (int i = 0; i <= 20; i++) {
                    var point = Vector3.Lerp(edge[0], edge[1], i / 20f);
                    if (region.HasValue && !region.Value.Contains(point)) continue;
                    samples++;
                    Assert.LessOrEqual(to.Min(target => Distance(point, target)), maximum,
                        "Independent boundary sample at " + point);
                }
            Assert.Greater(samples, 0);
        }

        static void Coverage(StructureProxyResult mesh, float x, float y, bool expected) =>
            Assert.AreEqual(expected, StructureProxyAnalyticFixtures.CoversXY(mesh.Positions, mesh.Indices, x, y));

        [Test]
        public void DiagonalConcavityKeepsAreaAndBoundedBidirectionalBoundaryDisplacement()
        {
            var source = StructureProxyAnalyticFixtures.DiagonalConcaveFootprint();
            var exact = Build(source, Settings(0));
            var simplified = Build(source, Settings(.15f));
            Assert.AreEqual(7, StructureProxyAnalyticFixtures.Area(simplified.Positions, simplified.Indices), .75);
            AssertBoundaryDistance(Boundary(exact), Boundary(simplified), .151f);
            AssertBoundaryDistance(Boundary(simplified), Boundary(exact), .151f);
            var transform = Matrix4x4.TRS(new Vector3(5, 2, 0), Quaternion.Euler(0, 0, 30), Vector3.one);
            foreach (var sample in new[] { new Vector3(.5f, 3, 0), new Vector3(3, .5f, 0) }) {
                var p = transform.MultiplyPoint3x4(sample);
                Coverage(simplified, p.x, p.y, true);
            }
            var empty = transform.MultiplyPoint3x4(new Vector3(3, 3, 0));
            Coverage(simplified, empty.x, empty.y, false);
            Assert.Less(simplified.TriangleCount, exact.TriangleCount, "Diagonal staircase must actually simplify");
        }

        [Test]
        public void ProtectedDiagonalBoundaryDoesNotMoveUnderContourSimplification()
        {
            var source = StructureProxyAnalyticFixtures.DiagonalConcaveFootprint();
            var exact = Build(source, Settings(0));
            var settings = Settings(.3f);
            settings.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(5, 4, 0), new Vector3(20, 20, 1)), ProtectOpenings = true
            } };
            var protectedMesh = Build(source, settings);
            AssertBoundaryDistance(Boundary(exact), Boundary(protectedMesh), .0001f);
            AssertBoundaryDistance(Boundary(protectedMesh), Boundary(exact), .0001f);
            Assert.AreEqual(StructureProxyAnalyticFixtures.Area(exact.Positions, exact.Indices),
                StructureProxyAnalyticFixtures.Area(protectedMesh.Positions, protectedMesh.Indices), .001);
        }

        [Test]
        public void ThinProtectedExteriorRuptureStaysOpenAndItsBoundaryDoesNotMove()
        {
            var source = StructureProxyAnalyticFixtures.ThinExteriorRupture();
            var exact = Build(source, Settings(0));
            var settings = Settings(.3f);
            var protection = new Bounds(new Vector3(2.5f, 2.5f, 0), new Vector3(.4f, 3.2f, .1f));
            settings.Regions = new[] { new StructureProxyRegion { Bounds = protection, ProtectOpenings = true } };
            var result = Build(source, settings);
            Coverage(result, 2.5f, 2, false);
            Coverage(result, 2.5f, 3.8f, false);
            Coverage(result, 2.5f, .5f, true);
            Coverage(result, 2.2f, 3, true);
            AssertBoundaryDistance(Boundary(exact), Boundary(result), .0001f, protection);
            Assert.AreEqual(19.4, StructureProxyAnalyticFixtures.Area(result.Positions, result.Indices), .05);
        }

        [Test]
        public void CornerTouchingComponentsDoNotAcquirePositiveAreaConnections()
        {
            var result = Build(StructureProxyAnalyticFixtures.CornerTouchingSquares(), Settings(.15f));
            Assert.AreEqual(2, StructureProxyAnalyticFixtures.Area(result.Positions, result.Indices), .01);
            Coverage(result, .5f, .5f, true);
            Coverage(result, 1.5f, 1.5f, true);
            Coverage(result, .9f, 1.1f, false);
            Coverage(result, 1.1f, .9f, false);
            for (int i = 0; i < result.Indices.Length; i += 3) {
                var a = result.Positions[result.Indices[i]];
                var b = result.Positions[result.Indices[i + 1]];
                var c = result.Positions[result.Indices[i + 2]];
                Assert.Greater(Vector3.Cross(b - a, c - a).z, 0, "Cap winding and positive triangle area");
            }
        }

        [TestCase(0, 0, 4, 0, true)]
        [TestCase(4, 0, 0, 0, true)]
        [TestCase(2, 0, 6, 0, true)]
        [TestCase(4, 0, 6, 2, false)]
        [TestCase(4, 0, 6, 0, false)]
        public void ContourIntersectionRejectsPositiveLengthOverlapButAllowsIsolatedEndpoint(
            int cx, int cy, int dx, int dy, bool expected)
        {
            var method = typeof(StructureProxyContours).GetMethod("Crosses",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(method);
            var actual = (bool)method.Invoke(null, new object[] {
                new Vector2Int(0, 0), new Vector2Int(4, 0), new Vector2Int(cx, cy), new Vector2Int(dx, dy)
            });
            Assert.AreEqual(expected, actual, "Shared endpoints alone are not a positive-length overlap");
        }

        [Test]
        public void SimplifiedOpposingLoopsCannotCollapseTheirGapOntoOneCoincidentSegment()
        {
            // Original components touch at two isolated endpoints. Their facing chains bow
            // away from each other, leaving a positive-area gap; simplification erases it.
            var original = new List<List<Vector2Int>> {
                new List<Vector2Int> { new Vector2Int(0, 0), new Vector2Int(2, 1),
                    new Vector2Int(4, 0), new Vector2Int(4, 4), new Vector2Int(0, 4) },
                new List<Vector2Int> { new Vector2Int(0, -4), new Vector2Int(4, -4),
                    new Vector2Int(4, 0), new Vector2Int(2, -1), new Vector2Int(0, 0) }
            };
            var collapsed = new List<List<Vector2Int>> {
                new List<Vector2Int> { new Vector2Int(0, 0), new Vector2Int(4, 0),
                    new Vector2Int(4, 4), new Vector2Int(0, 4) },
                new List<Vector2Int> { new Vector2Int(0, -4), new Vector2Int(4, -4),
                    new Vector2Int(4, 0), new Vector2Int(0, 0) }
            };
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            var budgetType = typeof(StructureProxyContours).GetNestedType("Budget", flags);
            Assert.IsNotNull(budgetType);
            Func<object> budget = () => {
                var value = Activator.CreateInstance(budgetType, true);
                budgetType.GetField("Limit", flags | System.Reflection.BindingFlags.Instance).SetValue(value, 100000);
                return value;
            };
            var validate = typeof(StructureProxyContours).GetMethod("Validate",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(validate);
            Assert.DoesNotThrow(() => validate.Invoke(null, new object[] { original, original, budget() }),
                "The original isolated point contacts are valid");
            var error = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
                validate.Invoke(null, new object[] { original, collapsed, budget() }));
            Assert.IsInstanceOf<InvalidOperationException>(error.InnerException,
                "Topology-changing simplification must fail explicitly");
        }
        [TestCase(0f)]
        [TestCase(.15f)]
        public void HoleWithIslandExtrusionHasCorrectVolumeAndTwoIncidentFacesPerEdge(float tolerance)
        {
            var island = new StructureProxyAnalyticFixtures.Builder();
            island.Rectangle(2.5f, 2.5f, 3.5f, 3.5f);
            var source = StructureProxyAnalyticFixtures.Combine(StructureProxyAnalyticFixtures.Courtyard(), island.Finish());
            var result = Build(source, Settings(tolerance, .25f));
            Coverage(result, 2.2f, 3, false);
            Coverage(result, 3, 3, true);
            Coverage(result, 1, 3, true);
            Assert.AreEqual(8.25, StructureProxyAnalyticFixtures.SignedVolume(result.Positions, result.Indices), .05);
            Assert.That(Edges(result).Values.Select(e => e.Count), Is.All.EqualTo(2),
                "Closed slabs must not contain cracks or geometric T-junctions");
        }
    }
}
