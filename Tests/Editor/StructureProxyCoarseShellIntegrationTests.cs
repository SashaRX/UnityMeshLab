using System;
using System.Reflection;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyCoarseShellIntegrationTests
    {
        static RemeshSettings Settings() => new RemeshSettings {
            sourceShape = RemeshShape.StructureProxy,
            structureProxy = new StructureProxySettings { Algorithm = StructureProxyAlgorithm.PersistentEnvelope }
        };

        [TestCase("{}")]
        [TestCase("{\"sourceShape\":3,\"structureProxy\":{\"Algorithm\":1}}")]
        [TestCase("{\"sourceShape\":3,\"structureProxy\":{\"Algorithm\":1,\"Persistent\":{\"RecoverSourceTransitions\":true}}}")]
        public void LegacySettingsKeepCoarseShellDisabledWithExplicitSafeInitialError(string json)
        {
            var settings = RemeshSettings.FromSavedJson(json);
            Assert.IsFalse(settings.structureProxy.Persistent.EnableCoarseShell);
            Assert.AreEqual(.055f, settings.structureProxy.Persistent.MaximumCoarseShellSurfaceError);
            Assert.IsFalse(new StructureProxyPersistentSettings().EnableCoarseShell);
            Assert.AreEqual(.055f, new StructureProxyPersistentSettings().MaximumCoarseShellSurfaceError);
        }

        [TestCase(0f)]
        [TestCase(.023f)]
        [TestCase(.055f)]
        public void ExplicitCoarseShellPolicyRoundTripsWithoutChangingOtherTolerances(float error)
        {
            var settings = Settings(); var policy = settings.structureProxy;
            policy.Persistent.EnableCoarseShell = true;
            policy.Persistent.MaximumCoarseShellSurfaceError = error;
            policy.PlaneDistanceTolerance = .009f; policy.ContourTolerance = .012f;
            policy.Persistent.MaximumJoinDistance = .14f;
            var restored = RemeshSettings.FromSavedJson(JsonUtility.ToJson(settings));
            Assert.IsTrue(restored.structureProxy.Persistent.EnableCoarseShell);
            Assert.AreEqual(error, restored.structureProxy.Persistent.MaximumCoarseShellSurfaceError);
            Assert.AreEqual(.009f, restored.structureProxy.PlaneDistanceTolerance);
            Assert.AreEqual(.012f, restored.structureProxy.ContourTolerance);
            Assert.AreEqual(.14f, restored.structureProxy.Persistent.MaximumJoinDistance);
            Assert.AreEqual(5000, restored.structureProxy.MaxTriangleCount);
            Assert.AreEqual(settings.StructureProxyKey, restored.StructureProxyKey);
            Assert.DoesNotThrow(restored.Validate);
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        [TestCase(-.001f)]
        public void EnabledCoarseShellRejectsInvalidErrorRatherThanInferringAnotherTolerance(float error)
        {
            var settings = Settings();
            settings.structureProxy.Persistent.MaximumCoarseShellSurfaceError = error;
            Assert.DoesNotThrow(settings.Validate, "An inactive new policy cannot invalidate existing reconstruction.");
            settings.structureProxy.Persistent.EnableCoarseShell = true;
            StringAssert.Contains("coarse-shell surface error", Assert.Throws<ArgumentException>(settings.Validate).Message);
        }

        [Test]
        public void CoarseShellPolicyInvalidatesPersistentStageKeysButNotPlanarOrLegacyKeys()
        {
            foreach (var stage in new[] { RemeshPipeline.Stage.Prepare, RemeshPipeline.Stage.Remesh, RemeshPipeline.Stage.Simplify }) {
                var settings = Settings(); string before = RemeshPipeline.Key(stage, settings, null);
                settings.structureProxy.Persistent.EnableCoarseShell = true;
                Assert.AreNotEqual(before, RemeshPipeline.Key(stage, settings, null));
                before = RemeshPipeline.Key(stage, settings, null);
                settings.structureProxy.Persistent.MaximumCoarseShellSurfaceError = .054999f;
                Assert.AreNotEqual(before, RemeshPipeline.Key(stage, settings, null));
                foreach (var shape in new[] { RemeshShape.LOD0, RemeshShape.BoundingBox, RemeshShape.Hull, RemeshShape.StructureProxy }) {
                    settings = Settings(); settings.sourceShape = shape;
                    settings.structureProxy.Algorithm = StructureProxyAlgorithm.PlanarReconstruction;
                    before = RemeshPipeline.Key(stage, settings, null);
                    settings.structureProxy.Persistent.EnableCoarseShell = true;
                    settings.structureProxy.Persistent.MaximumCoarseShellSurfaceError = .12f;
                    Assert.AreEqual(before, RemeshPipeline.Key(stage, settings, null), shape.ToString());
                }
            }
        }

        [Test]
        public void PersistentBuilderRebuildsAdjacentAdmittedPlanesThroughRealIndependentProofs()
        {
            var fixture = new StructureProxyAnalyticFixtures.Builder();
            fixture.Rectangle(0, 0, 2, 4); fixture.Rectangle(2, 0, 4, 4, .02f);
            var geometry = fixture.Finish();
            var input = new StructureProxyInput { Positions = geometry.positions, Indices = geometry.indices,
                FaceOwners = new int[4], FaceMaterials = new int[4], SourceTriangleIds = new[] { 11,19,23,41 },
                Owners = new[] { new StructureProxySourceOwner { NodeId = 0,
                    LocalBounds = new Bounds(new Vector3(2,2,.01f), new Vector3(4,4,.02f)), LocalToCapture = Matrix4x4.identity } },
                Nodes = new[] { new StructureProxySourceNode { ParentId = -1 } } };
            var settings = Settings().structureProxy;
            settings.PlaneDistanceTolerance = .001f; settings.ContourTolerance = 0;
            settings.Persistent.FlattenFacadeOpenings = false;
            settings.Persistent.RequireExteriorEvidence = false;
            settings.Persistent.EnableSharedPlaneJoins = false;
            settings.Persistent.PreserveSlabOwners = false;
            var sourcePositions = input.Positions.ToArray(); var sourceIndices = input.Indices.ToArray();
            var baseline = StructureProxyPersistentBuilder.Build(input, settings);
            Assert.AreEqual(4, baseline.TriangleCount);
            Assert.IsNull(baseline.PersistentEvidence.CoarseShellEvidence);
            settings.Persistent.MaximumCoarseShellSurfaceError = .12f;
            var disabled = StructureProxyPersistentBuilder.Build(input, settings);
            CollectionAssert.AreEqual(baseline.Positions, disabled.Positions);
            CollectionAssert.AreEqual(baseline.Indices, disabled.Indices);
            CollectionAssert.AreEqual(baseline.TrianglePatchIds, disabled.TrianglePatchIds);
            Assert.AreEqual(JsonUtility.ToJson(baseline.PersistentEvidence), JsonUtility.ToJson(disabled.PersistentEvidence));
            settings.Persistent.MaximumCoarseShellSurfaceError = .055f;
            settings.Persistent.EnableCoarseShell = true;
            var rebuilt = StructureProxyPersistentBuilder.Build(input, settings);
            Assert.AreEqual(1, rebuilt.PersistentEvidence.CoarseShellEvidence.AcceptedFamilies,
                string.Join("; ", rebuilt.PersistentEvidence.CoarseShellEvidence.Families.Select(f => f.Decision)));
            Assert.AreEqual(2, rebuilt.TriangleCount);
            CollectionAssert.AreEqual(new[] {11,19,23,41}, rebuilt.PersistentEvidence.PatchSourceTriangleIds.Single());
            Assert.AreEqual(0, rebuilt.OmittedTriangles);
            CollectionAssert.AreEqual(sourcePositions, input.Positions); CollectionAssert.AreEqual(sourceIndices, input.Indices);
            Assert.AreEqual(.001f, settings.PlaneDistanceTolerance); Assert.AreEqual(0, settings.ContourTolerance);
            Assert.AreEqual(5000, settings.MaxTriangleCount);
            settings.MaxTriangleCount = 1;
            var overBudget = StructureProxyPersistentBuilder.Build(input, settings);
            Assert.AreEqual(2, overBudget.TriangleCount); Assert.IsTrue(overBudget.BudgetExceeded);
        }

        [Test]
        public void SupplementationEvidenceCopyPreservesCompleteCoarseCertificate()
        {
            var sentinel = new StructureProxyCoarseShellAssemblyReport { AcceptedFamilies = 2, Work = 123,
                MaximumSourceToShellUpperBound = .054, MaximumShellToSourceUpperBound = .053 };
            var source = new StructureProxyPersistentReport { CoarseShellEvidence = sentinel };
            var method = typeof(StructureProxyInstancePrimitiveAssembly).GetMethod("CopyEvidence", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(method);
            var copy = (StructureProxyPersistentReport)method.Invoke(null, new object[] { source });
            Assert.AreSame(sentinel, copy.CoarseShellEvidence, "Supplementation must not erase accepted coarse-shell bounds, conflicts or work.");
        }

        [Test]
        public void EnabledCacheIdentityIncludesBothCoarseRevisions()
        {
            var settings = Settings();
            Assert.That(settings.StructureProxyKey, Does.Not.Contain("|coarse-shell:"));
            settings.structureProxy.Persistent.EnableCoarseShell = true;
            Assert.That(settings.StructureProxyKey, Does.Contain("|coarse-shell:" + StructureProxyCoarseShell.Revision));
            Assert.That(settings.StructureProxyKey, Does.Contain("|coarse-shell-assembly:" + StructureProxyCoarseShellAssembly.Revision));
        }

        [Test]
        public void CoarseShellOptInDoesNotChangeArrayOnlyPlanarGeometry()
        {
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.one, Vector3.up };
            positions[2] = Vector3.right + Vector3.up;
            var indices = new[] { 0, 1, 2, 0, 2, 3 };
            var settings = new StructureProxySettings();
            var before = RemeshPipeline.ReconstructStructureProxy(positions, indices, settings, default, out _);
            settings.Persistent.EnableCoarseShell = true;
            settings.Persistent.MaximumCoarseShellSurfaceError = .055f;
            var after = RemeshPipeline.ReconstructStructureProxy(positions, indices, settings, default, out _);
            CollectionAssert.AreEqual(before.positions, after.positions);
            CollectionAssert.AreEqual(before.indices, after.indices);
        }
    }
}
