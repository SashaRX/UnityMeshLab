using System;
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyIntegrationTests
    {
        [Test]
        public void PrimitiveSupplementationDefaultsOffForNewAndSavedSettings()
        {
            Assert.IsFalse(new StructureProxySettings().Persistent.SupplementInstancePrimitives);
            var saved = RemeshSettings.FromSavedJson("{\"sourceShape\":3,\"structureProxy\":{\"Algorithm\":1}}");
            Assert.IsFalse(saved.structureProxy.Persistent.SupplementInstancePrimitives);
        }

        [Test]
        public void CapturedPipelineSupplementsOnlyWhenEnabledAndChecksCombinedBudget()
        {
            var root = new GameObject("supplement-pipeline-test"); var mesh = new Mesh();
            try {
                var prism = StructureProxyInstancePrimitivesTests.Prism();
                mesh.vertices = prism.positions; mesh.triangles = prism.indices;
                mesh.RecalculateNormals(); mesh.RecalculateBounds();
                root.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = root.AddComponent<MeshRenderer>();
                var source = RemeshSource.Capture(Matrix4x4.identity, new[] { renderer }, geometryOnly: true, captureRoot: root.transform);
                var before = (Vector3[])source.positions.Clone();
                var settings = new StructureProxySettings { Algorithm = StructureProxyAlgorithm.PersistentEnvelope };
                settings.Persistent.DominantSpanFraction = .9f; // Thin support is wholly omitted by primary planes.
                settings.Persistent.EnableSharedPlaneJoins = false;
                var primary = StructureProxyPersistentBuilder.Build(source.ToStructureProxyInput(), settings);
                Assert.AreEqual(0, primary.TriangleCount);
                Assert.Throws<InvalidOperationException>(() => RemeshPipeline.ReconstructStructureProxy(source, settings, default, out _));
                settings.Persistent.SupplementInstancePrimitives = true;
                var result = RemeshPipeline.ReconstructStructureProxy(source, settings, default, out var report);
                Assert.AreEqual(12, result.TriangleCount);
                Assert.AreEqual(0, report.OmittedTriangles);
                Assert.AreEqual(result.positions.Length, result.normals.Length);
                Assert.AreEqual(result.positions.Length, result.uv.Length);
                CollectionAssert.AreEqual(before, source.positions);
                settings.MaxTriangleCount = 1;
                StringAssert.Contains("budget exceeded", Assert.Throws<InvalidOperationException>(() =>
                    RemeshPipeline.ReconstructStructureProxy(source, settings, default, out _)).Message);
                settings.MaxTriangleCount = 5000;
                settings.Regions = new[] { new StructureProxyRegion { Bounds = mesh.bounds, ExcludeGeometry = true } };
                StringAssert.Contains("no geometry", Assert.Throws<InvalidOperationException>(() =>
                    RemeshPipeline.ReconstructStructureProxy(source, settings, default, out _)).Message);
                Assert.Throws<OperationCanceledException>(() => RemeshPipeline.ReconstructStructureProxy(source, settings,
                    new CancellationToken(true), out _));
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void PrimitiveOptInCannotChangePlanarPipeline()
        {
            var settings = Settings().structureProxy;
            var before = RemeshPipeline.ReconstructStructureProxy(QuadPositions(), QuadIndices(), settings, default, out _);
            settings.Persistent.SupplementInstancePrimitives = true;
            var after = RemeshPipeline.ReconstructStructureProxy(QuadPositions(), QuadIndices(), settings, default, out _);
            CollectionAssert.AreEqual(before.positions, after.positions);
            CollectionAssert.AreEqual(before.indices, after.indices);
        }

        [Test]
        public void NewShapeIsAppendedWithoutReinterpretingLegacySerializedOrdinals()
        {
            Assert.That((RemeshShape)0, Is.EqualTo(RemeshShape.LOD0));
            Assert.That((RemeshShape)1, Is.EqualTo(RemeshShape.BoundingBox));
            Assert.That((RemeshShape)2, Is.EqualTo(RemeshShape.Hull));
            Assert.That(Enum.TryParse("StructureProxy", out RemeshShape structure), Is.True,
                "The new reconstruction must be a separate mode, not a changed Hull implementation.");
            Assert.That((int)structure, Is.EqualTo(3));
            var defaults = new RemeshSettings();
            Assert.That(defaults.sourceShape, Is.EqualTo(RemeshShape.LOD0));
            Assert.That(defaults.hullResolution, Is.EqualTo(24));
            Assert.That(defaults.hullTriangles, Is.EqualTo(120));
        }

        [Test]
        public void LegacyJsonGetsOnlyNewDefaultsAndNewPolicyRoundTrips()
        {
            var legacy = RemeshSettings.FromSavedJson("{\"sourceShape\":2,\"hullResolution\":32,\"hullTriangles\":240}");
            Assert.That(legacy.sourceShape, Is.EqualTo(RemeshShape.Hull));
            Assert.That(legacy.hullResolution, Is.EqualTo(32));
            Assert.That(legacy.hullTriangles, Is.EqualTo(240));
            Assert.That(legacy.structureProxy, Is.Not.Null);
            Assert.That(legacy.structureProxy.MaxTriangleCount, Is.EqualTo(5000));
            Assert.That(legacy.structureProxy.FillSmallHoles, Is.False);
            Assert.That(legacy.structureProxy.CullOccludedPatches, Is.False);
            var settings = Settings();
            settings.structureProxy.CellSize = .125f;
            settings.structureProxy.FillSmallHoles = true;
            settings.structureProxy.MaximumHoleArea = 4;
            settings.structureProxy.MaximumHoleDiameter = 3;
            settings.structureProxy.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(1, 2, 3), new Vector3(4, 5, 6)), ProtectOpenings = true } };
            var copy = RemeshSettings.FromSavedJson(JsonUtility.ToJson(settings));
            Assert.That(copy.sourceShape, Is.EqualTo(RemeshShape.StructureProxy));
            Assert.That(copy.StructureProxyKey, Is.EqualTo(settings.StructureProxyKey));
            Assert.That(copy.structureProxy, Is.Not.SameAs(settings.structureProxy));
            Assert.DoesNotThrow(copy.Validate);
        }

        [Test]
        public void EveryReconstructionFieldInvalidatesGeometryButCannotChangeLegacyKeys()
        {
            foreach (var field in typeof(StructureProxySettings).GetFields(BindingFlags.Instance | BindingFlags.Public)) {
                var settings = Settings();
                if (field.Name == "Persistent") settings.structureProxy.Algorithm = StructureProxyAlgorithm.PersistentEnvelope;
                if (field.Name == "Hierarchy") settings.structureProxy.Algorithm = StructureProxyAlgorithm.HierarchicalElements;
                string prepare = RemeshPipeline.Key(RemeshPipeline.Stage.Prepare, settings, null);
                string remesh = RemeshPipeline.Key(RemeshPipeline.Stage.Remesh, settings, null);
                string simplify = RemeshPipeline.Key(RemeshPipeline.Stage.Simplify, settings, null);
                ChangeField(settings.structureProxy, field);
                Assert.That(RemeshPipeline.Key(RemeshPipeline.Stage.Prepare, settings, null), Is.Not.EqualTo(prepare), field.Name);
                Assert.That(RemeshPipeline.Key(RemeshPipeline.Stage.Remesh, settings, null), Is.Not.EqualTo(remesh), field.Name);
                Assert.That(RemeshPipeline.Key(RemeshPipeline.Stage.Simplify, settings, null), Is.Not.EqualTo(simplify), field.Name);
                foreach (var shape in new[] { RemeshShape.LOD0, RemeshShape.BoundingBox, RemeshShape.Hull }) {
                    var legacy = new RemeshSettings { sourceShape = shape };
                    foreach (var stage in new[] { RemeshPipeline.Stage.Prepare, RemeshPipeline.Stage.Remesh, RemeshPipeline.Stage.Simplify }) {
                        string before = RemeshPipeline.Key(stage, legacy, null);
                        ChangeField(legacy.structureProxy, field);
                        Assert.That(RemeshPipeline.Key(stage, legacy, null), Is.EqualTo(before), shape + ": " + field.Name);
                    }
                }
            }
        }

        static void ChangeField(object settings, FieldInfo field)
        {
            if (field.FieldType == typeof(float)) field.SetValue(settings, (float)field.GetValue(settings) + .12345f);
            else if (field.FieldType == typeof(int)) field.SetValue(settings, (int)field.GetValue(settings) + 1);
            else if (field.FieldType == typeof(bool)) field.SetValue(settings, !(bool)field.GetValue(settings));
            else if (field.FieldType.IsEnum) field.SetValue(settings, Enum.ToObject(field.FieldType, Convert.ToInt32(field.GetValue(settings)) + 1));
            else if (field.FieldType == typeof(StructureProxyRegion[])) field.SetValue(settings, new[] {
                new StructureProxyRegion { Bounds = new Bounds(Vector3.one, Vector3.one), ProtectOpenings = true } });
            else if (field.FieldType.IsClass && field.FieldType != typeof(string)) {
                var value = field.GetValue(settings);
                Assert.That(value, Is.Not.Null, field.Name);
                var nested = field.FieldType.GetFields(BindingFlags.Instance | BindingFlags.Public);
                Assert.That(nested.Length, Is.GreaterThan(0), field.Name);
                ChangeField(value, nested[0]);
            }
            else Assert.Fail("Add cache coverage for " + field.Name);
        }

        [Test]
        public void PersistentAlgorithmIsOptInAndOldStructureJsonKeepsPlanarReconstruction()
        {
            var field = typeof(StructureProxySettings).GetField("Algorithm");
            Assert.That(field, Is.Not.Null, "Persistent envelope must be an explicit algorithm, not a silent replacement.");
            foreach (var settings in new[] { new RemeshSettings(),
                RemeshSettings.FromSavedJson("{\"sourceShape\":3,\"structureProxy\":{\"CellSize\":0.25}}") }) {
                Assert.That(Convert.ToInt32(field.GetValue(settings.structureProxy)), Is.Zero);
                Assert.That(field.GetValue(settings.structureProxy).ToString(), Is.EqualTo("PlanarReconstruction"));
                Assert.That(typeof(StructureProxySettings).GetField("Persistent").GetValue(settings.structureProxy), Is.Not.Null);
            }
        }

        [Test]
        public void NewPersistentPolicyDisablesUnverifiedAdjacencyRecovery()
        {
            Assert.That(new StructureProxySettings().Persistent.RecoverSourceTransitions, Is.False);
            var missingPolicy = RemeshSettings.FromSavedJson("{\"sourceShape\":3,\"structureProxy\":{\"Algorithm\":1}}");
            Assert.That(missingPolicy.structureProxy.Persistent.RecoverSourceTransitions, Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ExplicitSavedTransitionRecoveryPolicyIsNotOverwritten(bool enabled)
        {
            var settings = Settings();
            settings.structureProxy.Algorithm = StructureProxyAlgorithm.PersistentEnvelope;
            settings.structureProxy.Persistent.RecoverSourceTransitions = enabled;
            var restored = RemeshSettings.FromSavedJson(JsonUtility.ToJson(settings));
            Assert.That(restored.structureProxy.Persistent.RecoverSourceTransitions, Is.EqualTo(enabled));
            Assert.That(restored.StructureProxyKey, Is.EqualTo(settings.StructureProxyKey));
        }

        [Test]
        public void EveryPersistentPolicyFieldInvalidatesGeometryAndSurvivesSerialization()
        {
            var policy = typeof(StructureProxySettings).GetField("Persistent");
            Assert.That(policy, Is.Not.Null);
            foreach (var field in policy.FieldType.GetFields(BindingFlags.Instance | BindingFlags.Public)) {
                var settings = Settings();
                settings.structureProxy.Algorithm = StructureProxyAlgorithm.PersistentEnvelope;
                var stages = new[] { RemeshPipeline.Stage.Prepare, RemeshPipeline.Stage.Remesh, RemeshPipeline.Stage.Simplify };
                var keys = Array.ConvertAll(stages, stage => RemeshPipeline.Key(stage, settings, null));
                ChangeField(policy.GetValue(settings.structureProxy), field);
                for (int i = 0; i < keys.Length; ++i)
                    Assert.That(RemeshPipeline.Key(stages[i], settings, null), Is.Not.EqualTo(keys[i]), field.Name);
                var copy = RemeshSettings.FromSavedJson(JsonUtility.ToJson(settings));
                Assert.That(copy.StructureProxyKey, Is.EqualTo(settings.StructureProxyKey), field.Name);
            }
        }

        [Test]
        public void EnabledPrimitiveCacheIdentityIncludesFitterAndAssemblyRevisions()
        {
            var settings = Settings();
            settings.structureProxy.Persistent.SupplementInstancePrimitives = true;
            Assert.That(settings.StructureProxyKey, Does.Not.Contain("|instance-primitives:"));
            settings.structureProxy.Algorithm = StructureProxyAlgorithm.PersistentEnvelope;
            Assert.That(settings.StructureProxyKey, Does.Contain("|instance-primitives:" + StructureProxyInstancePrimitives.Revision));
            Assert.That(settings.StructureProxyKey, Does.Contain("|instance-assembly:" + StructureProxyInstancePrimitiveAssembly.Revision));
            settings.structureProxy.Persistent.SupplementInstancePrimitives = false;
            Assert.That(settings.StructureProxyKey, Does.Not.Contain("|instance-primitives:"));
        }

        [Test]
        public void ProvenProfilePublicationInvalidatesPreAcceptanceAssemblyCacheIdentity()
        {
            var settings = Settings();
            settings.structureProxy.Algorithm = StructureProxyAlgorithm.PersistentEnvelope;
            settings.structureProxy.Persistent.SupplementInstancePrimitives = true;
            Assert.Greater(StructureProxyInstancePrimitiveAssembly.Revision, 6);
            string oldKey = settings.StructureProxyKey.Replace("|instance-assembly:" + StructureProxyInstancePrimitiveAssembly.Revision,
                "|instance-assembly:6");
            Assert.That(settings.StructureProxyKey, Is.Not.EqualTo(oldKey));
            string rejectedLabelKey=settings.StructureProxyKey.Replace("|instance-assembly:" + StructureProxyInstancePrimitiveAssembly.Revision,
                "|instance-assembly:7");
            Assert.That(settings.StructureProxyKey, Is.Not.EqualTo(rejectedLabelKey));
        }

        [Test]
        public void InactivePersistentPolicyCannotInvalidatePlanarGeometry()
        {
            var settings = Settings();
            string key = settings.StructureProxyKey;
            settings.structureProxy.Persistent.FlattenFacadeOpenings = !settings.structureProxy.Persistent.FlattenFacadeOpenings;
            settings.structureProxy.Persistent.MaximumJoinDistance *= 2;
            Assert.That(settings.StructureProxyKey, Is.EqualTo(key));
        }

        [Test]
        public void PersistentAlgorithmCannotSilentlyUseTheArrayOnlyPlanarRoute()
        {
            var settings = new StructureProxySettings { Algorithm = StructureProxyAlgorithm.PersistentEnvelope };
            var error = Assert.Throws<ArgumentException>(() => RemeshPipeline.ReconstructStructureProxy(
                new[] { Vector3.zero, Vector3.right, Vector3.up }, new[] { 0, 1, 2 }, settings,
                CancellationToken.None, out _));
            Assert.That(error.Message, Does.Contain("captured source provenance"));
            settings.Algorithm = (StructureProxyAlgorithm)999;
            var options = Settings(); options.structureProxy = settings;
            Assert.That(Assert.Throws<ArgumentException>(options.Validate).Message, Does.Contain("Unknown"));
        }

        [Test]
        public void EveryRegionBoundAndPolicyFlagInvalidatesGeometry()
        {
            var changes = new Action<StructureProxyRegion[]>[] {
                r => r[0].Bounds = new Bounds(new Vector3(2, 1, 1), Vector3.one),
                r => r[0].Bounds = new Bounds(new Vector3(1, 2, 1), Vector3.one),
                r => r[0].Bounds = new Bounds(new Vector3(1, 1, 2), Vector3.one),
                r => r[0].Bounds = new Bounds(Vector3.one, new Vector3(2, 1, 1)),
                r => r[0].Bounds = new Bounds(Vector3.one, new Vector3(1, 2, 1)),
                r => r[0].Bounds = new Bounds(Vector3.one, new Vector3(1, 1, 2)),
                r => r[0].ProtectOpenings = true, r => r[0].ExcludeGeometry = true
            };
            foreach (var change in changes) {
                var settings = Settings();
                settings.structureProxy.Regions = new[] { new StructureProxyRegion { Bounds = new Bounds(Vector3.one, Vector3.one) } };
                string key = RemeshPipeline.Key(RemeshPipeline.Stage.Remesh, settings, null);
                change(settings.structureProxy.Regions);
                Assert.That(RemeshPipeline.Key(RemeshPipeline.Stage.Remesh, settings, null), Is.Not.EqualTo(key));
            }
        }

        [Test]
        public void BoundaryProtectionHasIndependentCacheIdentityAndLegacyDefaults()
        {
            var boundary = typeof(StructureProxyRegion).GetField("ProtectBoundary");
            Assert.That(boundary, Is.Not.Null, "Boundary-only protection must not reinterpret ProtectOpenings.");
            Assert.That((bool)boundary.GetValue(new StructureProxyRegion()), Is.False);
            foreach (var algorithm in new[] { StructureProxyAlgorithm.PlanarReconstruction, StructureProxyAlgorithm.PersistentEnvelope }) {
                var options = Settings(); options.structureProxy.Algorithm = algorithm;
                options.structureProxy.Regions = new[] { new StructureProxyRegion { Bounds = new Bounds(Vector3.zero, Vector3.one) } };
                string before = options.StructureProxyKey;
                object region = options.structureProxy.Regions[0]; boundary.SetValue(region, true);
                options.structureProxy.Regions[0] = (StructureProxyRegion)region;
                Assert.That(options.structureProxy.Regions[0].ProtectOpenings, Is.False);
                Assert.That(options.StructureProxyKey, Is.Not.EqualTo(before), algorithm.ToString());
                var restored = RemeshSettings.FromSavedJson(JsonUtility.ToJson(options));
                Assert.That(restored.StructureProxyKey, Is.EqualTo(options.StructureProxyKey));
                Assert.That((bool)boundary.GetValue(restored.structureProxy.Regions[0]), Is.True);
                options.sourceShape = RemeshShape.Hull;
                string legacy = RemeshPipeline.Key(RemeshPipeline.Stage.Prepare, options, null);
                boundary.SetValue(region, false); options.structureProxy.Regions[0] = (StructureProxyRegion)region;
                Assert.That(RemeshPipeline.Key(RemeshPipeline.Stage.Prepare, options, null), Is.EqualTo(legacy));
            }
        }

        [Test]
        public void ReconstructionKeyRetainsFloatPrecisionAndIsCultureIndependent()
        {
            var settings = Settings(); var culture = CultureInfo.CurrentCulture;
            try {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
                string key = settings.StructureProxyKey;
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                Assert.That(settings.StructureProxyKey, Is.EqualTo(key));
                settings.structureProxy.CellSize = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(settings.structureProxy.CellSize) + 1);
                Assert.That(settings.StructureProxyKey, Is.Not.EqualTo(key));
            }
            finally { CultureInfo.CurrentCulture = culture; }
        }

        [Test]
        public void ReconstructionValidationRejectsNonFiniteTolerancesAndNonPositiveLimits()
        {
            foreach (var field in typeof(StructureProxySettings).GetFields(BindingFlags.Instance | BindingFlags.Public)) {
                if (field.FieldType == typeof(float)) {
                    foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, -1f }) {
                        var settings = Settings(); field.SetValue(settings.structureProxy, invalid);
                        Assert.Throws<ArgumentException>(settings.Validate, field.Name);
                    }
                }
                else if (field.FieldType == typeof(int)) {
                    var settings = Settings(); field.SetValue(settings.structureProxy, 0);
                    Assert.Throws<ArgumentException>(settings.Validate, field.Name);
                }
            }
            var missing = Settings(); missing.structureProxy = null;
            Assert.Throws<ArgumentNullException>(missing.Validate);
            missing.sourceShape = RemeshShape.Hull;
            Assert.DoesNotThrow(missing.Validate, "Inactive experimental settings must not invalidate old presets.");
        }

        [Test]
        public void ShapeStageRejectsOverBudgetAndEmptyCandidatesWithoutFallback()
        {
            var settings = Settings().structureProxy;
            settings.MaxTriangleCount = 1;
            var exception = Assert.Throws<InvalidOperationException>(() => RemeshPipeline.ReconstructStructureProxy(
                QuadPositions(), QuadIndices(), settings, CancellationToken.None, out _));
            StringAssert.Contains("budget exceeded", exception.Message);
            settings.MaxTriangleCount = 5000;
            settings.Regions = new[] { new StructureProxyRegion { Bounds = new Bounds(Vector3.zero, Vector3.one * 100), ExcludeGeometry = true } };
            exception = Assert.Throws<InvalidOperationException>(() => RemeshPipeline.ReconstructStructureProxy(
                QuadPositions(), QuadIndices(), settings, CancellationToken.None, out _));
            StringAssert.Contains("no geometry", exception.Message);
        }

        [Test]
        public void ShapeStagePreparesBakeChannelsAndPreservesCancellation()
        {
            var settings = Settings().structureProxy;
            var mesh = RemeshPipeline.ReconstructStructureProxy(QuadPositions(), QuadIndices(), settings, CancellationToken.None, out var report);
            Assert.That(mesh.positions, Is.SameAs(report.Positions));
            Assert.That(mesh.indices, Is.SameAs(report.Indices));
            Assert.That(mesh.normals.Length, Is.EqualTo(mesh.positions.Length));
            Assert.That(mesh.uv.Length, Is.EqualTo(mesh.positions.Length));
            Assert.That(mesh.draftUv, Is.True);
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => RemeshPipeline.ReconstructStructureProxy(
                QuadPositions(), QuadIndices(), settings, cancellation.Token, out _));
        }

        [UnityTest]
        public IEnumerator StructureRouteBypassesClosureAndSimplificationAndRebuildsChangedSettings()
        {
            var root = CreateQuad(out var mesh, out var material);
            var settings = Settings(); settings.planarCap = true; settings.planarCapLoops = "invalid";
            settings.simplify = true; settings.targetTriangles = 1; settings.maximumError = 1;
            settings.pruneSmallParts = true;
            using var pipeline = new RemeshPipeline();
            try {
                var run = pipeline.Run(root, settings, RemeshPipeline.Stage.Remesh, RemeshPipeline.Stage.Simplify);
                while (!run.IsCompleted) yield return null;
                Assert.That(run.Result, Is.True, pipeline.Status);
                Assert.That(pipeline.Primary.support, Is.Null, "The open plane must not enter Cap/Bridge.");
                Assert.That(pipeline.Primary.simplified, Is.SameAs(pipeline.Primary.voxel));
                Assert.That(pipeline.Primary.voxel.TriangleCount, Is.GreaterThan(1), "The generic simplify target must not alter reconstruction.");
                Assert.That(root.GetComponent<MeshFilter>().sharedMesh, Is.SameAs(mesh));
                var previous = pipeline.Primary.voxel;
                int cells = pipeline.Primary.structureProxyReport.Patches[0].OccupiedCells;
                settings.structureProxy.CellSize *= .5f;
                Assert.That(pipeline.FirstStale(RemeshPipeline.Stage.Bake, settings, root), Is.EqualTo(RemeshPipeline.Stage.Prepare));
                run = pipeline.Run(root, settings, RemeshPipeline.Stage.Remesh, RemeshPipeline.Stage.Simplify);
                while (!run.IsCompleted) yield return null;
                Assert.That(run.Result, Is.True, pipeline.Status);
                Assert.That(pipeline.Primary.voxel, Is.Not.SameAs(previous));
                Assert.That(pipeline.Primary.structureProxyReport.Patches[0].OccupiedCells, Is.GreaterThan(cells));
                Assert.That(pipeline.IsStale(RemeshPipeline.Stage.Remesh, settings, root), Is.False);
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); Object.DestroyImmediate(material); }
        }

        [UnityTest]
        public IEnumerator AggregateBudgetFailurePublishesNoHierarchyGeometry()
        {
            var root = new GameObject("structure hierarchy test");
            var first = CreateQuad(out var mesh1, out var material1); first.transform.SetParent(root.transform, false);
            var second = CreateQuad(out var mesh2, out var material2); second.transform.SetParent(root.transform, false);
            second.transform.localPosition = Vector3.right * 5;
            var settings = Settings(); settings.keepHierarchy = true;
            settings.structureProxy.MaxTriangleCount = 2;
            using var pipeline = new RemeshPipeline();
            try {
                LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("Structure proxy aggregate budget exceeded"));
                var run = pipeline.Run(root, settings, RemeshPipeline.Stage.Remesh, RemeshPipeline.Stage.Remesh);
                while (!run.IsCompleted) yield return null;
                Assert.That(run.Result, Is.False);
                Assert.That(pipeline.Has(RemeshPipeline.Stage.Prepare), Is.True);
                Assert.That(pipeline.Has(RemeshPipeline.Stage.Remesh), Is.False);
                Assert.That(pipeline.VoxelMesh, Is.Null);
                Assert.That(pipeline.Keys[(int)RemeshPipeline.Stage.Remesh], Is.Null);
                foreach (var node in pipeline.Nodes) Assert.That(node.voxel, Is.Null);
                StringAssert.Contains("aggregate budget exceeded", pipeline.Status);
            }
            finally {
                Object.DestroyImmediate(root); Object.DestroyImmediate(mesh1); Object.DestroyImmediate(mesh2);
                Object.DestroyImmediate(material1); Object.DestroyImmediate(material2);
            }
        }

        [UnityTest]
        public IEnumerator PipelineCancellationPreservesPreparedSourceWithoutPublishingGeometry()
        {
            var root = CreateQuad(out var mesh, out var material); var settings = Settings();
            using var pipeline = new RemeshPipeline();
            try {
                pipeline.Changed = () => { if (pipeline.RunningStage == RemeshPipeline.Stage.Remesh && pipeline.CanCancel) pipeline.Cancel(); };
                var run = pipeline.Run(root, settings, RemeshPipeline.Stage.Remesh, RemeshPipeline.Stage.Remesh);
                while (!run.IsCompleted) yield return null;
                Assert.That(run.Result, Is.False);
                StringAssert.Contains("Cancelled", pipeline.Status);
                Assert.That(pipeline.Has(RemeshPipeline.Stage.Prepare), Is.True);
                Assert.That(pipeline.Has(RemeshPipeline.Stage.Remesh), Is.False);
                Assert.That(root.GetComponent<MeshFilter>().sharedMesh, Is.SameAs(mesh));
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); Object.DestroyImmediate(material); }
        }

        [UnityTest]
        public IEnumerator CaptureLocalRegionsFollowChildTransformsButNotRootWorldPlacement()
        {
            var root = new GameObject("root transform test");
            root.transform.SetPositionAndRotation(new Vector3(41, -7, 19), Quaternion.Euler(15, 35, 5));
            root.transform.localScale = new Vector3(3, 2, 4);
            var child = CreateQuad(out var mesh, out var material); child.transform.SetParent(root.transform, false);
            child.transform.localPosition = new Vector3(5, 3, 0);
            child.transform.localScale = new Vector3(2, 3, 1);
            var settings = Settings();
            settings.structureProxy.Regions = new[] { new StructureProxyRegion {
                Bounds = new Bounds(new Vector3(6, 4.5f, 0), new Vector3(3, 4, 1)), ProtectOpenings = true } };
            using var pipeline = new RemeshPipeline();
            try {
                var run = pipeline.Run(root, settings, RemeshPipeline.Stage.Remesh, RemeshPipeline.Stage.Remesh);
                while (!run.IsCompleted) yield return null;
                Assert.That(run.Result, Is.True, pipeline.Status);
                Assert.That(pipeline.VoxelMesh.bounds.min.x, Is.EqualTo(5).Within(.26f));
                Assert.That(pipeline.VoxelMesh.bounds.max.x, Is.EqualTo(7).Within(.26f));
                Assert.That(pipeline.VoxelMesh.bounds.min.y, Is.EqualTo(3).Within(.26f));
                Assert.That(pipeline.VoxelMesh.bounds.max.y, Is.EqualTo(6).Within(.26f));
                Assert.That(Vector3.Distance(pipeline.RootScale, new Vector3(3, 2, 4)), Is.LessThan(1e-5f));
                Assert.That(root.transform.position, Is.EqualTo(new Vector3(41, -7, 19)));
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); Object.DestroyImmediate(material); }
        }

        [UnityTest]
        public IEnumerator StructureProjectionRetainsFilteredDetailWithoutChangingLegacyDonorChoice()
        {
            var root = CreateQuad(out var mesh, out var material);
            var detail = CreateQuad(out var detailMesh, out var detailMaterial);
            detail.transform.SetParent(root.transform, false);
            detail.transform.localPosition = new Vector3(.5f, .5f, .01f);
            detail.transform.localScale = Vector3.one * .01f;
            var settings = Settings(); settings.minPartSize = .1f; settings.bakeFilteredParts = false;
            using var pipeline = new RemeshPipeline();
            try {
                var run = pipeline.Run(root, settings, RemeshPipeline.Stage.Prepare, RemeshPipeline.Stage.Prepare);
                while (!run.IsCompleted) yield return null;
                Assert.That(run.Result, Is.True, pipeline.Status);
                var node = pipeline.Primary;
                Assert.That(node.source.indices.Length / 3, Is.EqualTo(2), "Small detail must actually be filtered from reconstruction.");
                Assert.That(pipeline.ProjectionSource(node, settings).indices.Length / 3, Is.EqualTo(4),
                    "Structure Proxy must still project the original detail onto its planes.");
                Assert.That(settings.bakeFilteredParts, Is.False, "Do not mutate the saved legacy preference.");
                string key = RemeshPipeline.Key(RemeshPipeline.Stage.Bake, settings, root);
                settings.bakeFilteredParts = true;
                Assert.That(RemeshPipeline.Key(RemeshPipeline.Stage.Bake, settings, root), Is.EqualTo(key), "The effective donor is already full source.");
                foreach (var shape in new[] { RemeshShape.LOD0, RemeshShape.BoundingBox, RemeshShape.Hull }) {
                    settings.sourceShape = shape; settings.bakeFilteredParts = false;
                    Assert.That(pipeline.ProjectionSource(node, settings), Is.SameAs(node.source));
                    key = RemeshPipeline.Key(RemeshPipeline.Stage.Bake, settings, root);
                    settings.bakeFilteredParts = true;
                    Assert.That(pipeline.ProjectionSource(node, settings).indices.Length / 3, Is.EqualTo(4));
                    Assert.That(RemeshPipeline.Key(RemeshPipeline.Stage.Bake, settings, root), Is.Not.EqualTo(key));
                }
            }
            finally {
                Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); Object.DestroyImmediate(material);
                Object.DestroyImmediate(detailMesh); Object.DestroyImmediate(detailMaterial);
            }
        }

        [UnityTest]
        public IEnumerator ReconstructedPlanesUseExistingXatlasAndCpuBakeStages()
        {
            try { RemeshNative.CheckAvailable(); }
            catch (InvalidOperationException e) when (e.InnerException is DllNotFoundException ||
                e.InnerException is EntryPointNotFoundException || e.InnerException is BadImageFormatException)
                { Assert.Ignore("Native xatlas unavailable: " + e.Message); }
            var root = CreateQuad(out var mesh, out var material); var settings = Settings();
            settings.textureResolution = 64; settings.bakeSamples = 1; settings.padding = 1;
            settings.dilationRadius = 0; settings.gpuProjection = false; settings.reduceUvFragmentation = false;
            using var pipeline = new RemeshPipeline();
            try {
                var run = pipeline.Run(root, settings, RemeshPipeline.Stage.Remesh, RemeshPipeline.Stage.Bake);
                while (!run.IsCompleted) yield return null;
                Assert.That(run.Result, Is.True, pipeline.Status);
                Assert.That(pipeline.Has(RemeshPipeline.Stage.Unwrap), Is.True);
                Assert.That(pipeline.Has(RemeshPipeline.Stage.Bake), Is.True);
                Assert.That(pipeline.Geometry.draftUv, Is.False);
                Assert.That(pipeline.Geometry.chartCount, Is.GreaterThan(0));
                Assert.That(pipeline.Maps.size, Is.EqualTo(64));
                Assert.That(pipeline.Maps.covered, Is.GreaterThan(0));
                Assert.That(pipeline.Maps.misses, Is.EqualTo(0));
                Assert.That(pipeline.Maps.gpu, Is.False);
                Assert.That(root.GetComponent<MeshFilter>().sharedMesh, Is.SameAs(mesh));
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); Object.DestroyImmediate(material); }
        }

        static RemeshSettings Settings() => new RemeshSettings {
            sourceShape = RemeshShape.StructureProxy, minPartSize = 0, minRodVoxels = 0,
            structureProxy = new StructureProxySettings { CellSize = .25f, SampleVisibility = false } };

        static Vector3[] QuadPositions() => new[] { Vector3.zero, Vector3.right, Vector3.one - Vector3.forward, Vector3.up };
        static int[] QuadIndices() => new[] { 0, 1, 2, 0, 2, 3 };

        static GameObject CreateQuad(out Mesh mesh, out Material material)
        {
            mesh = new Mesh { name = "structure integration quad", vertices = QuadPositions(), triangles = QuadIndices(),
                uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up } };
            mesh.RecalculateNormals(); mesh.RecalculateBounds();
            material = new Material(Shader.Find("Standard"));
            var root = new GameObject("structure integration source");
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            root.AddComponent<MeshRenderer>().sharedMaterial = material;
            return root;
        }
    }
}
