using System;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyBuilderTests
    {
        static StructureProxySettings Settings() => new StructureProxySettings
        {
            CellSize = .1f,
            PlaneDistanceTolerance = .001f,
            PlaneAngleDegrees = 1f,
            FillSmallHoles = false,
            MinimumComponentArea = 0,
            ExtrusionDepth = 0,
            SampleVisibility = false,
            CullOccludedPatches = false,
            MaxTriangleCount = 5000
        };

        static StructureProxyResult Build(StructureProxyAnalyticFixtures.Geometry fixture,
            StructureProxySettings settings = null) =>
            StructureProxyBuilder.Build(fixture.positions, fixture.indices, settings ?? Settings());

        static void AssertCoverage(StructureProxyResult result, float x, float y, bool expected)
        {
            Assert.AreEqual(expected, StructureProxyAnalyticFixtures.CoversXY(
                result.Positions, result.Indices, x, y), $"Coverage at ({x}, {y})");
        }

        static int[] OnFrontPlane(StructureProxyResult result)
        {
            return Enumerable.Range(0, result.Indices.Length / 3)
                .Where(face => Enumerable.Range(0, 3).All(corner =>
                    Mathf.Abs(result.Positions[result.Indices[face * 3 + corner]].z) < .002f))
                .SelectMany(face => new[] {
                    result.Indices[face * 3], result.Indices[face * 3 + 1], result.Indices[face * 3 + 2]
                }).ToArray();
        }

        [Test]
        public void AnalyticFixturesHaveKnownAreasAndExteriorVoids()
        {
            var l = StructureProxyAnalyticFixtures.LFootprint();
            var courtyard = StructureProxyAnalyticFixtures.Courtyard();
            var broken = StructureProxyAnalyticFixtures.BrokenFacade();
            Assert.AreEqual(7, StructureProxyAnalyticFixtures.Area(l.positions, l.indices), 1e-5);
            Assert.AreEqual(32, StructureProxyAnalyticFixtures.Area(courtyard.positions, courtyard.indices), 1e-5);
            Assert.AreEqual(22.15, StructureProxyAnalyticFixtures.Area(broken.positions, broken.indices), 1e-5);
            Assert.IsFalse(StructureProxyAnalyticFixtures.CoversXY(l.positions, l.indices, 3, 3));
            Assert.IsFalse(StructureProxyAnalyticFixtures.CoversXY(courtyard.positions, courtyard.indices, 3, 3));
            Assert.IsFalse(StructureProxyAnalyticFixtures.CoversXY(broken.positions, broken.indices, 3.5f, 3));
        }

        [Test]
        public void LFootprintIsNotReplacedWithItsConvexHull()
        {
            var result = Build(StructureProxyAnalyticFixtures.LFootprint());
            AssertCoverage(result, .5f, 3, true);
            AssertCoverage(result, 3, .5f, true);
            AssertCoverage(result, 3, 3, false);
            Assert.AreEqual(7, StructureProxyAnalyticFixtures.Area(result.Positions, result.Indices), .2);
        }

        [Test]
        public void LBuildingPreservesExteriorConcavityAcrossMultiplePlanes()
        {
            var result = Build(StructureProxyAnalyticFixtures.LBuilding());
            AssertCoverage(result, .5f, 3, true);
            AssertCoverage(result, 3, .5f, true);
            AssertCoverage(result, 3, 3, false);
        }

        [Test]
        public void ConcaveCourtyardRemainsOpenByDefault()
        {
            var result = Build(StructureProxyAnalyticFixtures.Courtyard());
            AssertCoverage(result, 3, 3, false);
            AssertCoverage(result, 1, 3, true);
            AssertCoverage(result, 5, 3, true);
            Assert.AreEqual(32, StructureProxyAnalyticFixtures.Area(result.Positions, result.Indices), .4);
            Assert.AreEqual(0, result.FilledHoles);
        }

        [Test]
        public void BoundedOpaqueRecessPolicyCreatesAFlatFrontSurface()
        {
            var settings = Settings();
            settings.FillSmallHoles = true;
            settings.MaximumHoleArea = 4.5f;
            settings.MaximumHoleDiameter = 3.2f;
            var result = Build(StructureProxyAnalyticFixtures.OpaqueWindowRecess(), settings);
            int[] front = OnFrontPlane(result);
            Assert.IsTrue(StructureProxyAnalyticFixtures.CoversXY(result.Positions, front, 3, 2));
            Assert.GreaterOrEqual(result.FilledHoles, 1);
            Assert.AreEqual(24, StructureProxyAnalyticFixtures.Area(result.Positions, front), .3);
        }

        [Test]
        public void ProtectedOpeningOverridesAnOtherwisePermissiveFillPolicy()
        {
            var settings = Settings();
            settings.FillSmallHoles = true;
            settings.MaximumHoleArea = 100;
            settings.MaximumHoleDiameter = 100;
            settings.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(3, 2, 0), new Vector3(2.2f, 2.2f, 1)),
                ProtectOpenings = true
            } };
            var fixture = StructureProxyAnalyticFixtures.WindowFrame(
                StructureProxyAnalyticFixtures.Role.ProtectedRupture);
            var result = Build(fixture, settings);
            AssertCoverage(result, 3, 2, false);
            AssertCoverage(result, 1, 2, true);
            Assert.AreEqual(0, result.FilledHoles);
        }

        [TestCase(1f, 100f)]
        [TestCase(100f, 1f)]
        public void BothAreaAndDiameterLimitsMustPermitAnOpeningFill(float area, float diameter)
        {
            var settings = Settings();
            settings.FillSmallHoles = true;
            settings.MaximumHoleArea = area;
            settings.MaximumHoleDiameter = diameter;
            var result = Build(StructureProxyAnalyticFixtures.WindowFrame(
                StructureProxyAnalyticFixtures.Role.OpaqueRecess), settings);
            AssertCoverage(result, 3, 2, false);
            Assert.AreEqual(0, result.FilledHoles);
        }

        [Test]
        public void ExteriorFractureNotchIsNeverTreatedAsAnEnclosedWindow()
        {
            var settings = Settings();
            settings.FillSmallHoles = true;
            settings.MaximumHoleArea = 100;
            settings.MaximumHoleDiameter = 100;
            var result = Build(StructureProxyAnalyticFixtures.BrokenFacade(), settings);
            AssertCoverage(result, 3.5f, 3, false);
            AssertCoverage(result, 3.5f, 1, true);
            AssertCoverage(result, 3.5f, 2.1f, true);
            Assert.AreEqual(0, result.FilledHoles);
        }

        [Test]
        public void DisconnectedVolumesDoNotAcquireABridge()
        {
            var result = Build(StructureProxyAnalyticFixtures.DisconnectedVolumes());
            AssertCoverage(result, .5f, .5f, true);
            AssertCoverage(result, 3.5f, .5f, true);
            AssertCoverage(result, 2, .5f, false);
        }

        [Test]
        public void ExplicitDecorationExclusionDoesNotRemoveTheStructuralWall()
        {
            var settings = Settings();
            settings.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(5.01f, 1.5f, 0), new Vector3(.05f, 3.1f, .1f)),
                ExcludeGeometry = true
            } };
            var result = Build(StructureProxyAnalyticFixtures.WallWithThinDecoration(), settings);
            AssertCoverage(result, 2, 2, true);
            AssertCoverage(result, 5.01f, 1.5f, false);
            Assert.AreEqual(2, result.OmittedTriangles);
        }

        [Test]
        public void ARegionTouchingOnlyPartOfAFaceDoesNotDeleteThatFace()
        {
            var settings = Settings();
            settings.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(2, 2, 0), new Vector3(.1f, .1f, .1f)),
                ExcludeGeometry = true
            } };
            var result = Build(StructureProxyAnalyticFixtures.WallWithThinDecoration(), settings);
            AssertCoverage(result, 1, 1, true);
            Assert.AreEqual(0, result.OmittedTriangles);
        }

        [TestCase(2f, 3f, .5f)]
        [TestCase(-2f, 3f, .5f)]
        public void RotatedNonuniformAndMirroredInputsPreserveConcavity(float x, float y, float z)
        {
            var matrix = Matrix4x4.TRS(new Vector3(13, -7, 5), Quaternion.Euler(23, 37, -11),
                new Vector3(x, y, z));
            var input = StructureProxyAnalyticFixtures.Transform(StructureProxyAnalyticFixtures.LFootprint(), matrix);
            var settings = Settings();
            settings.CellSize = .025f;
            var result = Build(input, settings);
            Vector3 normal = matrix.inverse.transpose.MultiplyVector(Vector3.forward).normalized;
            foreach (var sample in new[] { new Vector3(.5f, 3, 0), new Vector3(3, .5f, 0) })
                Assert.IsTrue(StructureProxyAnalyticFixtures.RayHits(result.Positions, result.Indices,
                    matrix.MultiplyPoint3x4(sample) + normal * 20, -normal));
            Assert.IsFalse(StructureProxyAnalyticFixtures.RayHits(result.Positions, result.Indices,
                matrix.MultiplyPoint3x4(new Vector3(3, 3, 0)) + normal * 20, -normal));
            for (int i = 0; i < result.Indices.Length; i += 3)
            {
                Vector3 a = result.Positions[result.Indices[i]];
                Vector3 b = result.Positions[result.Indices[i + 1]];
                Vector3 c = result.Positions[result.Indices[i + 2]];
                Assert.Greater(Vector3.Dot(Vector3.Cross(b - a, c - a).normalized, normal), .99f);
            }
        }

        [Test]
        public void MirroredFixtureCorrectsWindingAndScalesKnownVolume()
        {
            var source = StructureProxyAnalyticFixtures.LBuilding();
            var matrix = Matrix4x4.TRS(new Vector3(3, 2, -4), Quaternion.Euler(12, 29, 5),
                new Vector3(-2, 3, .5f));
            var transformed = StructureProxyAnalyticFixtures.Transform(source, matrix);
            Assert.AreEqual(21, StructureProxyAnalyticFixtures.SignedVolume(source.positions, source.indices), 1e-4);
            Assert.AreEqual(63, StructureProxyAnalyticFixtures.SignedVolume(
                transformed.positions, transformed.indices), .002);
        }

        [Test]
        public void BudgetFailureReportsActualOutputWithoutDeletingProtectedStructure()
        {
            var settings = Settings();
            settings.MaxTriangleCount = 1;
            var result = Build(StructureProxyAnalyticFixtures.Courtyard(), settings);
            Assert.AreEqual(result.Indices.Length / 3, result.TriangleCount);
            Assert.Greater(result.TriangleCount, settings.MaxTriangleCount);
            Assert.IsTrue(result.BudgetExceeded);
            Assert.AreEqual(8, result.SourceTriangles);
            AssertCoverage(result, 1, 3, true);
            AssertCoverage(result, 3, 3, false);
        }

        [Test]
        public void ExplicitExtrusionIsClosedAndKeepsTheCourtyardVoid()
        {
            var settings = Settings();
            settings.ExtrusionDepth = .25f;
            var result = Build(StructureProxyAnalyticFixtures.Courtyard(), settings);
            AssertCoverage(result, 3, 3, false);
            AssertCoverage(result, 1, 3, true);
            var edges = new System.Collections.Generic.Dictionary<string, int>();
            System.Func<Vector3, string> key = p =>
                Math.Round(p.x * 100000) + "," + Math.Round(p.y * 100000) + "," + Math.Round(p.z * 100000);
            for (int face = 0; face < result.Indices.Length; face += 3)
                for (int edge = 0; edge < 3; edge++)
                {
                    string a = key(result.Positions[result.Indices[face + edge]]);
                    string b = key(result.Positions[result.Indices[face + (edge + 1) % 3]]);
                    Assert.AreNotEqual(a, b, "No zero-length slab edges");
                    string pair = string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a;
                    edges[pair] = edges.TryGetValue(pair, out int count) ? count + 1 : 1;
                }
            Assert.That(edges.Values, Is.All.EqualTo(2), "Every geometric slab edge must have two incident faces");
            Assert.AreEqual(8, StructureProxyAnalyticFixtures.SignedVolume(result.Positions, result.Indices), .2);
        }

        [Test]
        public void PatchReportsAccountForEveryOutputTriangle()
        {
            var result = Build(StructureProxyAnalyticFixtures.LBuilding());
            Assert.AreEqual(result.TriangleCount, result.Patches.Sum(p => p.OutputTriangles));
            Assert.AreEqual(result.TriangleCount, result.TrianglePatchIds.Length);
            var patchIds = result.Patches.Select(p => p.Id).ToArray();
            Assert.That(result.TrianglePatchIds, Is.All.Matches<string>(id => patchIds.Contains(id)));
            Assert.AreEqual(20, result.SourceTriangles);
        }
        [Test]
        public void BuildDoesNotMutateCallerOwnedGeometry()
        {
            var fixture = StructureProxyAnalyticFixtures.LBuilding();
            var positions = (Vector3[])fixture.positions.Clone();
            var indices = (int[])fixture.indices.Clone();
            Build(fixture);
            CollectionAssert.AreEqual(positions, fixture.positions);
            CollectionAssert.AreEqual(indices, fixture.indices);
        }

        [Test]
        public void CancellationIsObservedBeforeConstruction()
        {
            var fixture = StructureProxyAnalyticFixtures.Courtyard();
            Assert.Throws<OperationCanceledException>(() => StructureProxyBuilder.Build(
                fixture.positions, fixture.indices, Settings(), new CancellationToken(true)));
        }

        [Test]
        public void GridLimitFailsExplicitlyInsteadOfReturningAPartialProxy()
        {
            var fixture = StructureProxyAnalyticFixtures.Courtyard();
            var settings = Settings();
            settings.CellSize = .01f;
            settings.MaxGridCells = 16;
            Assert.Throws<InvalidOperationException>(() => Build(fixture, settings));
        }

        // Independent linear oracle for the indexed candidate search. Compare exact memberships,
        // not merely patch count, so a changed first-eligible-seed policy cannot pass unnoticed.
        static void AssertIndexedGroupingMatchesLinear(
            StructureProxyAnalyticFixtures.Geometry geometry, StructureProxySettings settings)
        {
            var faces = new System.Collections.Generic.List<StructureProxyBuilder.Face>();
            for (int i = 0; i < geometry.indices.Length; i += 3)
            {
                var a = geometry.positions[geometry.indices[i]];
                var b = geometry.positions[geometry.indices[i + 1]];
                var c = geometry.positions[geometry.indices[i + 2]];
                var cross = Vector3.Cross(b - a, c - a);
                faces.Add(new StructureProxyBuilder.Face { A = a, B = b, C = c,
                    Normal = cross.normalized, Area = cross.magnitude * .5f,
                    Distance = Vector3.Dot(cross.normalized, a), SourceIndex = i / 3 });
            }
            faces.Sort((a, b) => {
                int area = b.Area.CompareTo(a.Area);
                return area != 0 ? area : a.SourceIndex.CompareTo(b.SourceIndex);
            });
            var expected = new System.Collections.Generic.List<System.Collections.Generic.List<StructureProxyBuilder.Face>>();
            float cosine = Mathf.Cos(settings.PlaneAngleDegrees * Mathf.Deg2Rad);
            foreach (var face in faces)
            {
                var selected = expected.FirstOrDefault(group => {
                    var seed = group[0];
                    return Vector3.Dot(face.Normal, seed.Normal) >= cosine &&
                        Mathf.Abs(Vector3.Dot(face.A, seed.Normal) - seed.Distance) <= settings.PlaneDistanceTolerance &&
                        Mathf.Abs(Vector3.Dot(face.B, seed.Normal) - seed.Distance) <= settings.PlaneDistanceTolerance &&
                        Mathf.Abs(Vector3.Dot(face.C, seed.Normal) - seed.Distance) <= settings.PlaneDistanceTolerance;
                });
                if (selected == null) {
                    selected = new System.Collections.Generic.List<StructureProxyBuilder.Face>();
                    expected.Add(selected);
                }
                selected.Add(face);
            }
            var method = typeof(StructureProxyBuilder).GetMethod("GroupPlanes",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(method);
            var actual = (System.Collections.Generic.List<StructureProxyBuilder.Patch>)method.Invoke(
                null, new object[] { faces, settings, CancellationToken.None });
            Assert.AreEqual(expected.Count, actual.Count, "Indexed grouping must not miss a compatible seed");
            for (int i = 0; i < expected.Count; i++)
                CollectionAssert.AreEqual(expected[i].Select(f => f.SourceIndex).ToArray(),
                    actual[i].Faces.Select(f => f.SourceIndex).ToArray(), "First-match membership at patch " + i);
            Assert.Less(expected.Count, faces.Count, "Fixture must exercise successful candidate matches");
            Assert.Greater(expected.Count, 1, "Fixture must exercise rejected candidates too");
        }

        static void AddTiltedTriangle(StructureProxyAnalyticFixtures.Builder builder,
            float degrees, float depth, Vector3 translation, float size = 1)
        {
            var rotation = Quaternion.Euler(0, degrees, 0);
            var origin = translation + new Vector3(0, 0, depth);
            builder.Triangle(origin, origin + rotation * (Vector3.right * size),
                origin + rotation * (Vector3.up * size));
        }

        [Test]
        public void IndexedPlaneGroupingMatchesLinearAcrossNormalBinBoundaries()
        {
            var settings = Settings();
            settings.PlaneAngleDegrees = 3;
            settings.PlaneDistanceTolerance = .1f;
            var builder = new StructureProxyAnalyticFixtures.Builder();
            foreach (float angle in new[] { -6.01f, -5.99f, -3.01f, -2.99f, -.01f,
                .01f, 2.99f, 3.01f, 5.99f, 6.01f, 8.99f, 9.01f })
                AddTiltedTriangle(builder, angle, 0, Vector3.zero);
            AssertIndexedGroupingMatchesLinear(builder.Finish(), settings);
        }

        [Test]
        public void IndexedPlaneGroupingMatchesLinearAcrossDistanceBinBoundaries()
        {
            var settings = Settings();
            settings.PlaneAngleDegrees = 0;
            settings.PlaneDistanceTolerance = .02f;
            var builder = new StructureProxyAnalyticFixtures.Builder();
            foreach (float depth in new[] { 0f, .01999f, .02001f, .03999f, .04001f,
                -.01999f, -.02001f, -.03999f, -.04001f, .05999f, .06001f })
                AddTiltedTriangle(builder, 0, depth, Vector3.zero);
            AssertIndexedGroupingMatchesLinear(builder.Finish(), settings);
        }

        [TestCase(0f)]
        [TestCase(10000f)]
        [TestCase(-10000f)]
        public void IndexedPlaneGroupingPreservesLinearSemanticsForTranslatedAngledPlanes(float offset)
        {
            var settings = Settings();
            settings.PlaneAngleDegrees = 3;
            settings.PlaneDistanceTolerance = .08f;
            var translation = new Vector3(offset, -offset, offset);
            var builder = new StructureProxyAnalyticFixtures.Builder();
            // Nearby angled planes have drastically different world-space d at far origins.
            // Multiple eligible seeds must still select the earliest area-sorted seed.
            foreach (float depth in new[] { 0f, .2f, .07f, -.07f, .13f })
                foreach (float angle in new[] { 0f, 1f, -1f, 2.5f, 5f })
                    AddTiltedTriangle(builder, angle, depth, translation);
            AssertIndexedGroupingMatchesLinear(builder.Finish(), settings);
        }
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void EmptyBandPartitionPreservesRingWithInnerIslandHolePolicy(bool fill, bool protect)
        {
            var island = new StructureProxyAnalyticFixtures.Builder();
            island.Rectangle(2.5f, 2.5f, 3.5f, 3.5f);
            var source = StructureProxyAnalyticFixtures.Combine(
                StructureProxyAnalyticFixtures.Courtyard(), island.Finish());
            var settings = Settings();
            settings.FillSmallHoles = fill;
            settings.MaximumHoleArea = 3.5f;
            settings.MaximumHoleDiameter = 3;
            if (protect) settings.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(3, 3, 0), new Vector3(2, 2, .1f)),
                ProtectOpenings = true
            } };
            var result = Build(source, settings);
            AssertCoverage(result, 1, 3, true);
            AssertCoverage(result, 3, 3, true);
            AssertCoverage(result, 2.2f, 3, fill && !protect);
            AssertCoverage(result, 3.8f, 3, fill && !protect);
            AssertCoverage(result, 7, 3, false);
            Assert.AreEqual(fill && !protect ? 36 : 33,
                StructureProxyAnalyticFixtures.Area(result.Positions, result.Indices), .4);
            Assert.AreEqual(fill && !protect ? 1 : 0, result.FilledHoles);
            Assert.AreEqual(1, result.Patches.Length, "Partition must not duplicate plane reports");
            Assert.AreEqual(result.TriangleCount, result.Patches.Sum(p => p.OutputTriangles));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EmptyBandPartitionSeparatesDistantSlabsWithoutBridgingOrLosingFaces(bool fill)
        {
            var source = new StructureProxyAnalyticFixtures.Builder();
            source.Rectangle(0, 0, 2, 2);
            source.Rectangle(1000, 0, 1002, 2);
            source.Rectangle(0, 1000, 2, 1002);
            var settings = Settings();
            settings.MaxGridCells = 1000;
            settings.MaxTotalGridCells = 3000;
            settings.FillSmallHoles = fill;
            settings.MaximumHoleArea = 2000000;
            settings.MaximumHoleDiameter = 2000;
            var result = Build(source.Finish(), settings);
            foreach (var sample in new[] { new Vector2(1, 1), new Vector2(1001, 1), new Vector2(1, 1001) })
                AssertCoverage(result, sample.x, sample.y, true);
            foreach (var sample in new[] { new Vector2(500, 1), new Vector2(1, 500), new Vector2(500, 500) })
                AssertCoverage(result, sample.x, sample.y, false);
            Assert.AreEqual(12, StructureProxyAnalyticFixtures.Area(result.Positions, result.Indices), .1);
            Assert.AreEqual(0, result.FilledHoles);
            Assert.AreEqual(0, result.OmittedTriangles);
            Assert.AreEqual(6, result.SourceTriangles);
            Assert.AreEqual(1, result.Patches.Length);
            Assert.AreEqual(6, result.Patches[0].SourceTriangles);
            Assert.AreEqual(result.TriangleCount, result.Patches[0].OutputTriangles);
            Assert.That(result.TrianglePatchIds, Is.All.EqualTo(result.Patches[0].Id));
        }

        [TestCase(0f)]
        [TestCase(10000f)]
        public void ZeroAngleIndexedGroupingMatchesFloatLinearPredicateForNearlyParallelFaces(float offset)
        {
            var settings = Settings();
            settings.PlaneAngleDegrees = 0;
            settings.PlaneDistanceTolerance = .05f;
            var builder = new StructureProxyAnalyticFixtures.Builder();
            foreach (float depth in new[] { 0f, .2f })
                foreach (float angle in new[] { 0f, .001f, .005f, .01f, .02f, .03f })
                    AddTiltedTriangle(builder, angle, depth, new Vector3(offset, -offset, offset), 4);
            AssertIndexedGroupingMatchesLinear(builder.Finish(), settings);
        }
        static StructureProxyAnalyticFixtures.Geometry EnclosedPanel()
        {
            var panel = new StructureProxyAnalyticFixtures.Builder();
            panel.Rectangle(.1f, .1f, .9f, .9f, 1.5f);
            return StructureProxyAnalyticFixtures.Combine(
                StructureProxyAnalyticFixtures.LBuilding(), panel.Finish());
        }

        [Test]
        public void OptInVisibilityCullRemovesAnEnclosedPanelButPreservesExteriorPatches()
        {
            var settings = Settings();
            settings.SampleVisibility = true;
            settings.CullOccludedPatches = true;
            var result = Build(EnclosedPanel(), settings);
            var culled = result.Patches.Where(p => p.CulledByVisibilitySamples).ToArray();
            Assert.AreEqual(1, culled.Length);
            Assert.AreEqual(2, culled[0].SourceTriangles);
            Assert.AreEqual(0, culled[0].OutputTriangles);
            Assert.AreEqual(0, culled[0].ExteriorSamples);
            Assert.Greater(culled[0].ThicknessSamples, 0);
            Assert.AreEqual(1.5f, culled[0].EstimatedThickness, .01f,
                "This fixture has known panel separation; the diagnostic is not a universal thickness certificate");
            Assert.AreEqual(2, result.OmittedTriangles);
            AssertCoverage(result, .5f, 3, true);
            AssertCoverage(result, 3, .5f, true);
            AssertCoverage(result, 3, 3, false);
            Assert.That(result.Patches.Where(p => !p.CulledByVisibilitySamples)
                .Select(p => p.ExteriorSamples), Is.All.GreaterThan(0));
        }

        [Test]
        public void ProtectionInsideFaceInteriorPreventsSampleBasedPatchCulling()
        {
            var settings = Settings();
            settings.CullOccludedPatches = true;
            settings.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(.5f, .5f, 1.5f), Vector3.one * .05f),
                ProtectOpenings = true
            } };
            var result = Build(EnclosedPanel(), settings);
            Assert.IsFalse(result.Patches.Any(p => p.CulledByVisibilitySamples));
            Assert.AreEqual(0, result.OmittedTriangles);
            var panel = result.Patches.Single(p => p.ExteriorSamples == 0);
            Assert.Greater(panel.OutputTriangles, 0);
            Assert.Greater(panel.VisibilitySamples, 0);
        }
        [Test]
        public void OutOfRangeIndicesAreRejected()
        {
            Assert.Throws<ArgumentException>(() => StructureProxyBuilder.Build(
                new[] { Vector3.zero, Vector3.right, Vector3.up }, new[] { 0, 1, 99 }, Settings()));
        }
    }
}

