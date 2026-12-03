using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyPlanarUnionIntegrationTests
    {
        static StructureProxyInput Input(StructureProxyAnalyticFixtures.Geometry geometry)
        {
            int count = geometry.indices.Length / 3;
            var bounds = new Bounds(geometry.positions[0], Vector3.zero);
            foreach (var point in geometry.positions) bounds.Encapsulate(point);
            return new StructureProxyInput {
                Positions = geometry.positions, Indices = geometry.indices, Up = Vector3.up,
                FaceOwners = new int[count], FaceMaterials = new int[count],
                SourceTriangleIds = Enumerable.Range(0, count).ToArray(),
                Owners = new[] { new StructureProxySourceOwner { NodeId = 0, LocalBounds = bounds, LocalToCapture = Matrix4x4.identity } },
                Nodes = new[] { new StructureProxySourceNode { ParentId = -1, RelativePath = "anonymous" } }
            };
        }
        static StructureProxySettings Settings() => new StructureProxySettings {
            Algorithm = StructureProxyAlgorithm.PersistentEnvelope, CellSize = .1f,
            PlaneDistanceTolerance = .01f, ContourTolerance = .02f, MinimumComponentArea = .01f,
            MaximumHoleArea = 5, MaximumHoleDiameter = 3,
            Persistent = new StructureProxyPersistentSettings { RequireExteriorEvidence = true,
                EnableSharedPlaneJoins = false, RecoverSourceTransitions = false, PreserveSlabOwners = false }
        };
        [Test]
        public void OverlappingSourceFacadesBecomeOneNewPlaneWithoutStackedCaps()
        {
            var fixture = new StructureProxyAnalyticFixtures.Builder();
            fixture.Rectangle(0, 0, 4, 4); fixture.Rectangle(2, 0, 6, 4);
            var input = Input(fixture.Finish());
            var before = (Vector3[])input.Positions.Clone(); var indices = (int[])input.Indices.Clone();
            var result = StructureProxyPersistentBuilder.Build(input, Settings());
            Assert.Greater(result.PersistentEvidence.PlanarUnionDomains, 0);
            Assert.AreEqual(2, result.TriangleCount);
            Assert.AreEqual(24, StructureProxyAnalyticFixtures.Area(result.Positions, result.Indices), .001f);
            CollectionAssert.AreEqual(before, input.Positions); CollectionAssert.AreEqual(indices, input.Indices);
        }
        [TestCase(false, false, 16f)]
        [TestCase(true, false, 12f)]
        [TestCase(false, true, 12f)]
        public void OverlappingFrameUsesFiniteAperturePolicyAndProtection(bool protectOpening, bool disableFill, float area)
        {
            var fixture = new StructureProxyAnalyticFixtures.Builder();
            fixture.Rectangle(0, 0, 4, 1); fixture.Rectangle(0, 3, 4, 4);
            fixture.Rectangle(0, 1, 1, 3); fixture.Rectangle(3, 1, 4, 3);
            fixture.Rectangle(0, 0, 1, 4); // Real overlap forces the union path.
            var settings = Settings();
            if (disableFill) settings.MaximumHoleArea = 0;
            settings.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(2, 2, 0), new Vector3(2.1f, 2.1f, .2f)),
                ProtectBoundary = true, ProtectOpenings = protectOpening
            } };
            var result = StructureProxyPersistentBuilder.Build(Input(fixture.Finish()), settings);
            Assert.Greater(result.PersistentEvidence.PlanarUnionDomains, 0);
            Assert.AreEqual(area, StructureProxyAnalyticFixtures.Area(result.Positions, result.Indices), .001f);
            Assert.AreEqual(!protectOpening && !disableFill ? 1 : 0, result.PersistentEvidence.PlanarUnionFilledHoles);
            Assert.IsFalse(result.BudgetExceeded);
        }
    }
}
