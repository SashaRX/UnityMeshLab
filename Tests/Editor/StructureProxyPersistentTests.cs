using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyPersistentTests
    {
        static StructureProxySettings Settings() => new StructureProxySettings {
            Algorithm = StructureProxyAlgorithm.PersistentEnvelope, CellSize = .1f,
            PlaneDistanceTolerance = .005f, ContourTolerance = 0,
            Persistent = new StructureProxyPersistentSettings {
                RequireExteriorEvidence = true, EnableSharedPlaneJoins = false,
                RecoverSourceTransitions = false, PreserveSlabOwners = false
            }
        };

        static StructureProxyInput Capture(StructureProxyAnalyticFixtures.Geometry geometry,
            Vector3 up, int ownerCount = 1)
        {
            int count = geometry.indices.Length / 3;
            var bounds = new Bounds(geometry.positions[0], Vector3.zero);
            foreach (var p in geometry.positions) bounds.Encapsulate(p);
            return new StructureProxyInput {
                Positions = geometry.positions, Indices = geometry.indices, Up = up,
                FaceOwners = Enumerable.Range(0, count).Select(i => i % ownerCount).ToArray(),
                FaceMaterials = new int[count], SourceTriangleIds = Enumerable.Range(0, count).ToArray(),
                Owners = Enumerable.Range(0, ownerCount).Select(i => new StructureProxySourceOwner {
                    NodeId = i, LocalBounds = bounds, LocalToCapture = Matrix4x4.identity }).ToArray(),
                Nodes = Enumerable.Range(0, ownerCount).Select(i => new StructureProxySourceNode {
                    ParentId = i == 0 ? -1 : 0, SiblingIndex = i, RelativePath = "anonymous/" + i }).ToArray()
            };
        }

        static StructureProxyAnalyticFixtures.Geometry CourtyardBuilding()
        {
            var walls = new StructureProxyAnalyticFixtures.Builder();
            foreach (var loop in new[] {
                new[] { new Vector2(0, 0), new Vector2(6, 0), new Vector2(6, 6), new Vector2(0, 6) },
                new[] { new Vector2(2, 2), new Vector2(2, 4), new Vector2(4, 4), new Vector2(4, 2) }
            })
                for (int i = 0; i < loop.Length; i++) {
                    Vector3 a = loop[i], b = loop[(i + 1) % loop.Length];
                    walls.Quad(a, b, b + Vector3.forward * 3, a + Vector3.forward * 3);
                }
            var roof = StructureProxyAnalyticFixtures.Transform(StructureProxyAnalyticFixtures.Courtyard(),
                Matrix4x4.Translate(Vector3.forward * 3));
            var floor = StructureProxyAnalyticFixtures.Courtyard();
            var reverse = (int[])floor.indices.Clone();
            for (int i = 0; i < reverse.Length; i += 3) { int t = reverse[i]; reverse[i] = reverse[i + 1]; reverse[i + 1] = t; }
            return StructureProxyAnalyticFixtures.Combine(walls.Finish(), roof,
                new StructureProxyAnalyticFixtures.Geometry(floor.positions, reverse, floor.parts));
        }

        static bool FrontFacingHit(StructureProxyResult mesh, Vector3 origin, Vector3 direction)
        {
            for (int i = 0; i < mesh.Indices.Length; i += 3) {
                var a = mesh.Positions[mesh.Indices[i]];
                var b = mesh.Positions[mesh.Indices[i + 1]];
                var c = mesh.Positions[mesh.Indices[i + 2]];
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), direction) >= -1e-8f) continue;
                if (StructureProxyAnalyticFixtures.RayHits(mesh.Positions,
                    new[] { mesh.Indices[i], mesh.Indices[i + 1], mesh.Indices[i + 2] }, origin, direction)) return true;
            }
            return false;
        }

        [TestCase(0f)]
        [TestCase(31f)]
        public void LongExteriorReturnKeepsMeasuredAreaWithoutPromotingThinTrim(float angle)
        {
            var b = new StructureProxyAnalyticFixtures.Builder();
            b.Rectangle(0, 0, 1.5f, 16); // 24 square units; narrower than the 3-unit dominant span.
            b.Rectangle(0, 0, .1f, 16, 2, StructureProxyAnalyticFixtures.Role.Decoration);
            b.Rectangle(59, 0, 60, 1); // Establish a scene-relative span without connecting domains.
            var matrix = Matrix4x4.Rotate(Quaternion.Euler(0, 0, angle));
            var input = Capture(StructureProxyAnalyticFixtures.Transform(b.Finish(), matrix), matrix.MultiplyVector(Vector3.up));
            var settings = Settings();
            var result = StructureProxyPersistentBuilder.Build(input, settings);
            Assert.IsTrue(StructureProxyAnalyticFixtures.RayHits(result.Positions, result.Indices,
                matrix.MultiplyPoint3x4(new Vector3(.75f, 8, -1)), matrix.MultiplyVector(Vector3.forward)));
            Assert.IsFalse(StructureProxyAnalyticFixtures.RayHits(result.Positions, result.Indices,
                matrix.MultiplyPoint3x4(new Vector3(.05f, 8, 1)), matrix.MultiplyVector(Vector3.forward)),
                "A thin trim strip does not gain dominant measured support merely from its height.");
            CollectionAssert.DoesNotContain(result.PersistentEvidence.PatchSourceTriangleIds.SelectMany(x => x).ToArray(), 2);
            CollectionAssert.DoesNotContain(result.PersistentEvidence.PatchSourceTriangleIds.SelectMany(x => x).ToArray(), 3);
        }

        [TestCase(0f, 1f)]
        [TestCase(31f, 1f)]
        [TestCase(31f, -1f)]
        public void ExteriorAndCourtyardWallsKeepSourceFacingWinding(float angle, float mirror)
        {
            var matrix = Matrix4x4.TRS(new Vector3(13, -9, 7), Quaternion.Euler(angle, angle * .7f, angle * .3f),
                new Vector3(mirror, 1, 1));
            var source = StructureProxyAnalyticFixtures.Transform(CourtyardBuilding(), matrix);
            var input = Capture(source, matrix.MultiplyVector(Vector3.forward));
            var result = StructureProxyPersistentBuilder.Build(input, Settings());
            Assert.Greater(result.TriangleCount, 0);
            // Rays start in the exterior or open-to-sky courtyard and hit source front faces.
            var origins = new[] { new Vector3(-1, 1, 1.5f), new Vector3(7, 1, 1.5f),
                new Vector3(1, -1, 1.5f), new Vector3(1, 7, 1.5f),
                new Vector3(3, 3, 1.5f), new Vector3(3, 3, 1.5f),
                new Vector3(3, 3, 1.5f), new Vector3(3, 3, 1.5f), new Vector3(1, 1, 5) };
            var directions = new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.down,
                Vector3.left, Vector3.right, Vector3.up, Vector3.down, Vector3.back };
            for (int i = 0; i < origins.Length; i++)
                Assert.IsTrue(FrontFacingHit(result, matrix.MultiplyPoint3x4(origins[i]),
                    matrix.MultiplyVector(directions[i]).normalized), "Source-facing ray " + i);
            Assert.IsFalse(StructureProxyAnalyticFixtures.RayHits(result.Positions, result.Indices,
                matrix.MultiplyPoint3x4(new Vector3(3, 3, 5)), matrix.MultiplyVector(Vector3.back)), "Courtyard stays open");
            // Signed volume independently detects flipped caps or entire inverted components.
            Assert.AreEqual(96, StructureProxyAnalyticFixtures.SignedVolume(result.Positions, result.Indices), 8);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FacadeAggregatesAllHeightsAndOnlyFlattensUnprotectedApertures(bool protect)
        {
            var source = StructureProxyAnalyticFixtures.WindowFrame(StructureProxyAnalyticFixtures.Role.OpaqueRecess);
            var settings = Settings();
            settings.MaximumHoleArea = 8; settings.MaximumHoleDiameter = 4;
            if (protect) settings.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(3, 2, 0), new Vector3(2.2f, 2.2f, .1f)), ProtectOpenings = true
            } };
            var result = StructureProxyPersistentBuilder.Build(Capture(source, Vector3.up), settings);
            Assert.IsTrue(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 1, .5f));
            Assert.IsTrue(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 1, 3.5f));
            Assert.AreEqual(!protect, StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 3, 2));
            Assert.AreEqual(protect ? 20 : 24, StructureProxyAnalyticFixtures.Area(result.Positions, result.Indices), .2);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SmallProtectedSourcePatchIsNotForcedIntoOutputAndOmissionIsReported(bool protect)
        {
            var fixture = new StructureProxyAnalyticFixtures.Builder();
            fixture.Rectangle(0, 0, 10, 10);
            fixture.Rectangle(20, 0, 20.4f, .4f, 1, StructureProxyAnalyticFixtures.Role.ProtectedRupture);
            var settings = Settings();
            if (protect) settings.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(20.2f, .2f, 1), new Vector3(.5f, .5f, .1f)), ProtectOpenings = true
            } };
            var result = StructureProxyPersistentBuilder.Build(Capture(fixture.Finish(), Vector3.up), settings);
            Assert.IsTrue(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 5, 5));
            Assert.IsFalse(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 20.2f, .2f));
            Assert.AreEqual(2, result.OmittedTriangles);
            Assert.AreEqual(protect ? 1 : 0, result.PersistentEvidence.OmittedProtectedPatches);
            Assert.AreEqual(protect ? 2 : 0, result.PersistentEvidence.OmittedProtectedSourceTriangles);
            Assert.AreEqual(protect ? .16f : 0, result.PersistentEvidence.OmittedProtectedSourceArea, .0001f);
        }
        [TestCase(0f, 0f)]
        [TestCase(8f, 0f)]
        [TestCase(0f, 4f)]
        public void PersistentFacadeFillRequiresBothExplicitPositiveLimits(float area, float diameter)
        {
            var settings = Settings();
            settings.MaximumHoleArea = area; settings.MaximumHoleDiameter = diameter;
            var fixture = StructureProxyAnalyticFixtures.WindowFrame(StructureProxyAnalyticFixtures.Role.OpaqueRecess);
            var result = StructureProxyPersistentBuilder.Build(Capture(fixture, Vector3.up), settings);
            Assert.IsFalse(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 3, 2));
            Assert.AreEqual(0, result.FilledHoles);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BoundaryOnlyProtectionAllowsBoundedWindowFillButPreservesOuterRupture(bool strictOpeningProtection)
        {
            // Unit-grid facade: a 1x1 enclosed window and a distinct top-connected rupture.
            // Matching tessellation keeps this independent of T-junction policy.
            var fixture = new StructureProxyAnalyticFixtures.Builder();
            for (int y = 0; y < 5; y++)
                for (int x = 0; x < 7; x++) {
                    if (x == 1 && y == 2 || x == 5 && y >= 3) continue;
                    fixture.Rectangle(x, y, x + 1, y + 1);
                }
            var settings = Settings();
            settings.MaximumHoleArea = 8; settings.MaximumHoleDiameter = 4;
            settings.ContourTolerance = .3f;
            settings.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(3.5f, 2.5f, 0), new Vector3(8, 6, 1)),
                ProtectBoundary = true, ProtectOpenings = strictOpeningProtection
            } };
            var result = StructureProxyPersistentBuilder.Build(Capture(fixture.Finish(), Vector3.up), settings);
            Assert.AreEqual(!strictOpeningProtection,
                StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 1.5f, 2.5f));
            foreach (float y in new[] { 3.05f, 3.5f, 4.5f, 4.95f }) {
                Assert.IsFalse(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 5.5f, y));
                Assert.IsTrue(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 4.95f, y));
                Assert.IsTrue(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 6.05f, y));
            }
            Assert.IsTrue(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 5.5f, 2.95f));
            Assert.AreEqual(strictOpeningProtection ? 32 : 33,
                StructureProxyAnalyticFixtures.Area(result.Positions, result.Indices), .02);
            Assert.AreEqual(strictOpeningProtection ? 0 : 1, result.FilledHoles);
        }
        [TestCase(false)]
        [TestCase(true)]
        public void BoundaryRecoveryRestoresSourceSupportedNarrowReturnOrRoofTransition(bool roof)
        {
            var fixture = new StructureProxyAnalyticFixtures.Builder();
            fixture.Rectangle(-4, 0, 0, 4, 0);
            fixture.Rectangle(0, 0, 4, 4, .4f);
            fixture.Quad(new Vector3(0, 0, 0), new Vector3(0, 4, 0),
                new Vector3(0, 4, .4f), new Vector3(0, 0, .4f));
            var transform = Matrix4x4.Rotate(Quaternion.Euler(roof ? 90 : 0, 0, 0));
            var source = StructureProxyAnalyticFixtures.Transform(fixture.Finish(), transform);
            var settings = Settings();
            settings.Persistent.DominantSpanFraction = .15f;
            settings.Persistent.RecoverSourceTransitions = true;
            var result = StructureProxyPersistentBuilder.Build(Capture(source, transform.MultiplyVector(Vector3.up)), settings);
            Assert.AreEqual(1, result.PersistentEvidence.RecoveredTransitionPatches);
            Assert.GreaterOrEqual(result.PersistentEvidence.RecoveredMissingSourceArea, 1.5f);
            Assert.IsTrue(StructureProxyAnalyticFixtures.RayHits(result.Positions, result.Indices,
                transform.MultiplyPoint3x4(new Vector3(1, 2, .2f)), transform.MultiplyVector(Vector3.left)));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BoundaryRecoveryDoesNotTreatInteriorPlaneContactsAsMissingEnvelope(bool backed)
        {
            var fixture = new StructureProxyAnalyticFixtures.Builder();
            fixture.Rectangle(-4, 0, 4, 4, 0);
            fixture.Rectangle(-4, 0, 4, 4, .4f);
            fixture.Quad(new Vector3(0, 0, 0), new Vector3(0, 4, 0),
                new Vector3(0, 4, .4f), new Vector3(0, 0, .4f));
            if (backed) fixture.Quad(new Vector3(0, 0, -2), new Vector3(0, 4, -2),
                new Vector3(0, 4, 2), new Vector3(0, 0, 2));
            var settings = Settings();
            settings.Persistent.DominantSpanFraction = .15f;
            settings.Persistent.RecoverSourceTransitions = true;
            var result = StructureProxyPersistentBuilder.Build(Capture(fixture.Finish(), Vector3.up), settings);
            Assert.AreEqual(0, result.PersistentEvidence.RecoveredTransitionPatches);
            Assert.AreEqual(0, result.PersistentEvidence.RecoveredMissingSourceArea);
        }

        [Test]
        public void BoundaryRecoveryDoesNotInventSourceEmptyProtectedRupture()
        {
            var fixture = new StructureProxyAnalyticFixtures.Builder();
            fixture.Rectangle(-4, 0, 0, 4, 0);
            fixture.Rectangle(0, 0, 4, 4, .4f);
            var settings = Settings();
            settings.Persistent.DominantSpanFraction = .15f;
            settings.Persistent.RecoverSourceTransitions = true;
            settings.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(0, 2, .2f), new Vector3(.2f, 4.2f, .5f)), ProtectOpenings = true
            } };
            var result = StructureProxyPersistentBuilder.Build(Capture(fixture.Finish(), Vector3.up), settings);
            Assert.AreEqual(0, result.PersistentEvidence.RecoveredTransitionPatches);
            Assert.IsFalse(StructureProxyAnalyticFixtures.RayHits(result.Positions, result.Indices,
                new Vector3(1, 2, .2f), Vector3.left));
        }
        [TestCase(false)]
        [TestCase(true)]
        public void SelectedCoplanarComponentsShareOneBoundedAperturePolicy(bool protectOpening)
        {
            // Both source-edge components qualify independently. A subcell seam separates
            // the lower bar from the upper U; only their combined occupied domain encloses the window.
            var fixture = new StructureProxyAnalyticFixtures.Builder();
            fixture.Rectangle(0, 0, 6, 1);
            fixture.Rectangle(0, 1.02f, 2, 3);
            fixture.Rectangle(4, 1.02f, 6, 3);
            fixture.Rectangle(0, 3, 6, 4);
            var settings = Settings();
            settings.MaximumHoleArea = 8; settings.MaximumHoleDiameter = 4;
            if (protectOpening) settings.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(3, 2, 0), new Vector3(2.1f, 2.1f, .1f)), ProtectOpenings = true
            } };
            var result = StructureProxyPersistentBuilder.Build(Capture(fixture.Finish(), Vector3.up, 3), settings);
            Assert.IsTrue(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 1, .5f));
            Assert.IsTrue(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 1, 3.5f));
            Assert.AreEqual(!protectOpening, StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 3, 2));
            Assert.IsFalse(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, -.05f, 2));
            Assert.IsFalse(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 3, 4.05f));
            Assert.AreEqual(protectOpening ? 20 : 24,
                StructureProxyAnalyticFixtures.Area(result.Positions, result.Indices), .05);
        }
        [TestCase(false)]
        [TestCase(true)]
        public void ConnectedReturnUsesAreaWeightedPositiveObservationsWithoutClaimingOccludedArea(bool fullyOccluded)
        {
            var fixture = new StructureProxyAnalyticFixtures.Builder();
            fixture.Rectangle(-4, 0, 0, 4, 0);
            fixture.Rectangle(0, 0, 4, 4, .4f);
            // Four equal-area triangles make the half-observed threshold independent of seed order.
            for (int y = 0; y < 4; y += 2)
                fixture.Quad(new Vector3(0, y, 0), new Vector3(0, y + 2, 0),
                    new Vector3(0, y + 2, .4f), new Vector3(0, y, .4f));
            // Separate thin decorative screen blocks every sampled front direction for lower
            // centroids, or all centroids. It is not itself a broad primary facade.
            fixture.Quad(new Vector3(.05f, -.2f, -.2f), new Vector3(.05f, fullyOccluded ? 4.2f : 2, -.2f),
                new Vector3(.05f, fullyOccluded ? 4.2f : 2, .6f), new Vector3(.05f, -.2f, .6f));
            var settings = Settings();
            settings.Persistent.DominantSpanFraction = .15f;
            settings.Persistent.RecoverSourceTransitions = true;
            var result = StructureProxyPersistentBuilder.Build(Capture(fixture.Finish(), Vector3.up), settings);
            var diagnostic = result.PersistentEvidence.GapDiagnostics.Single(d => d.SourceTriangleIds.Contains(4));
            Assert.AreEqual(1.6f, diagnostic.MissingSampleArea, .01f);
            Assert.AreEqual(fullyOccluded ? 0 : .8f, diagnostic.ObservedMissingSampleArea, .01f);
            Assert.AreEqual(!fullyOccluded, diagnostic.Decision.StartsWith("admitted source-supported", StringComparison.Ordinal));
            Assert.AreEqual(!fullyOccluded,
                result.PersistentEvidence.PatchSourceTriangleIds.Any(ids => ids.Contains(4)),
                "Source face 4 must be recovered only with positive exterior evidence");
            Assert.AreEqual(!fullyOccluded, result.TrianglePatchIds.Contains(diagnostic.PatchId),
                "Recovery must publish geometry for the supported source domain");
            if (!fullyOccluded)
            {
                var recoveredIndices = Enumerable.Range(0, result.TrianglePatchIds.Length)
                    .Where(i => result.TrianglePatchIds[i] == diagnostic.PatchId)
                    .SelectMany(i => new[] { result.Indices[i * 3], result.Indices[i * 3 + 1], result.Indices[i * 3 + 2] })
                    .ToArray();
                Assert.AreEqual(1.6f, StructureProxyAnalyticFixtures.Area(result.Positions, recoveredIndices), .01f);
            }
            Assert.Less(diagnostic.ObservedMissingSampleArea, diagnostic.MissingSampleArea,
                "Occluded support must not be relabelled as positively observed");
        }
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void StructuralSupportJoinsSubdividedEdgesButNotPointContactsOrGaps(int arrangement)
        {
            var fixture = new StructureProxyAnalyticFixtures.Builder();
            var settings = Settings();
            settings.Persistent.FlattenFacadeOpenings = false;
            if (arrangement == 0) {
                // Duplicated positions model UV seams. One full-height edge meets two shorter edges.
                fixture.Rectangle(0, 0, 1, 4);
                fixture.Rectangle(1, 0, 2, 2);
                fixture.Rectangle(1, 2, 2, 4);
                settings.Persistent.DominantSpanFraction = .4f;
            } else if (arrangement == 1) {
                fixture.Rectangle(0, 0, 1, 1);
                fixture.Rectangle(1, 1, 2, 2);
                settings.Persistent.DominantSpanFraction = .6f;
            } else {
                fixture.Rectangle(0, 0, 1, 2);
                fixture.Rectangle(1.1f, 0, 2.1f, 2);
                settings.Persistent.DominantSpanFraction = .6f;
            }
            var source = fixture.Finish();
            var result = StructureProxyPersistentBuilder.Build(Capture(source, Vector3.up, 3), settings);
            if (arrangement == 0) {
                Assert.AreEqual(8, StructureProxyAnalyticFixtures.Area(result.Positions, result.Indices), .01);
                Assert.IsTrue(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, .5f, .5f));
                Assert.IsTrue(StructureProxyAnalyticFixtures.CoversXY(result.Positions, result.Indices, 1.5f, 3.5f));
                Assert.AreEqual(0, result.OmittedTriangles);
            } else {
                Assert.AreEqual(0, result.TriangleCount, "Independent undersized components cannot borrow each other's span");
                Assert.AreEqual(source.indices.Length / 3, result.OmittedTriangles);
            }
        }

        [Test]
        public void RepeatedDisconnectedCoplanarDetailsCannotBecomeOneDominantFacade()
        {
            var fixture = new StructureProxyAnalyticFixtures.Builder();
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < 4; x++) fixture.Rectangle(x * 4, y * 4, x * 4 + .4f, y * 4 + .4f);
            var result = StructureProxyPersistentBuilder.Build(Capture(fixture.Finish(), Vector3.up), Settings());
            Assert.AreEqual(0, result.TriangleCount);
            Assert.AreEqual(32, result.OmittedTriangles);
        }
        [Test]
        public void PersistentSelectionDoesNotDependOnRendererSplitsOrSourceIdentifierValues()
        {
            var source = StructureProxyAnalyticFixtures.LBuilding();
            var merged = Capture(source, Vector3.forward);
            var split = Capture(source, Vector3.forward, 3);
            split.SourceTriangleIds = split.SourceTriangleIds.Select(i => 10000 + i * 17).ToArray();
            var a = StructureProxyPersistentBuilder.Build(merged, Settings());
            var b = StructureProxyPersistentBuilder.Build(split, Settings());
            CollectionAssert.AreEqual(a.Positions, b.Positions);
            CollectionAssert.AreEqual(a.Indices, b.Indices);
            Assert.AreEqual(a.OmittedTriangles, b.OmittedTriangles);
            CollectionAssert.AreEquivalent(split.SourceTriangleIds,
                b.PersistentEvidence.PatchSourceTriangleIds.SelectMany(x => x).ToArray());
        }
    }
}
