using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class ForwardSurfaceRecoveryTests
    {
        Mesh source, target, output;

        [SetUp]
        public void Setup()
        {
            var quad = new[] {Vector3.zero, Vector3.right, new Vector3(1, 1), Vector3.up};
            var uv = new[] {Vector2.zero, Vector2.right, Vector2.one, Vector2.up};
            var indices = new[] {0, 1, 2, 0, 2, 3};
            source = new Mesh {
                vertices = quad.Concat(quad.Select(p => p + Vector3.right * 3)).ToArray(),
                triangles = indices.Concat(indices.Select(i => i + 4)).ToArray(),
                uv = uv.Concat(uv.Select(p => p + Vector2.right * 3)).ToArray(),
                uv2 = uv.Select(p => p * .4f + Vector2.one * .05f)
                    .Concat(uv.Select(p => Vector2.Scale(p, new Vector2(.4f, .2f)) + new Vector2(.55f, .05f))).ToArray(),
                colors = Enumerable.Range(0, 8).Select(i => new Color(i, i * .2f, 0, .5f)).ToArray()
            };
            source.RecalculateNormals();
            target = Object.Instantiate(source);
        }

        [TearDown]
        public void Cleanup()
        {
            if (output) Object.DestroyImmediate(output);
            Object.DestroyImmediate(source);
            Object.DestroyImmediate(target);
        }

        Vector2[] OverlappingUv() => source.uv2.Take(4).Concat(source.uv2.Take(4)).ToArray();

        [Test]
        public void RecoveryReplacesOverlappingIsotropicFacesWithValidOrientedDonors()
        {
            var legacy = OverlappingUv();
            var sourceBytes = TransferMeshSnapshot.Capture(source);
            var targetBytes = TransferMeshSnapshot.Capture(target);
            var before = TransferUvQuality.Measure(target, legacy, Vector2.one, Matrix4x4.identity);
            Assert.Greater(before.overlapPairs, 0);
            Assert.That(before.worstAnisotropy, Is.EqualTo(1).Within(1e-5));
            var result = ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, legacy, new int[8],
                256, false, Matrix4x4.identity).GetAwaiter().GetResult();
            output = result.mesh;
            Assert.NotNull(output);
            var after = TransferUvQuality.Measure(output, output.uv2, Vector2.one, Matrix4x4.identity);
            Assert.AreEqual(0, after.overlapPairs + after.degenerateFaces + after.invalidFaces);
            Assert.That(after.worstAnisotropy, Is.EqualTo(2).Within(1e-5));
            Assert.AreEqual(JsonUtility.ToJson(after), JsonUtility.ToJson(result.quality), "The returned measure is the measure of the returned mesh.");
            Assert.IsTrue(result.reference.Matches(output));
            CollectionAssert.AreEqual(target.triangles.Select(i => target.vertices[i]), output.triangles.Select(i => output.vertices[i]));
            CollectionAssert.AreEqual(target.triangles.Select(i => target.colors[i]), output.triangles.Select(i => output.colors[i]));
            CollectionAssert.AreEqual(target.triangles.Select(i => target.normals[i]), output.triangles.Select(i => output.normals[i]));
            CollectionAssert.AreEqual(target.triangles.Select(i => target.uv[i]), output.triangles.Select(i => output.uv[i]));
            CollectionAssert.AreEqual(sourceBytes, TransferMeshSnapshot.Capture(source));
            CollectionAssert.AreEqual(targetBytes, TransferMeshSnapshot.Capture(target));
            for (int c = 0; c < output.triangles.Length; ++c)
            {
                Assert.That(Vector2.Distance(source.uv2[source.triangles[c]], output.uv2[output.triangles[c]]), Is.LessThan(1e-5));
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator AsyncRecoveryMatchesSynchronousRecovery()
        {
            var legacy = OverlappingUv();
            var sync = ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, legacy, new int[8],
                256, false, Matrix4x4.identity).GetAwaiter().GetResult();
            output = sync.mesh;
            Assert.NotNull(output);
            var task = ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, legacy, new int[8],
                256, true, Matrix4x4.identity);
            while (!task.IsCompleted) yield return null;
            var asyncResult = task.GetAwaiter().GetResult();
            try {
                Assert.NotNull(asyncResult.mesh);
                CollectionAssert.AreEqual(TransferMeshSnapshot.Capture(output), TransferMeshSnapshot.Capture(asyncResult.mesh));
                CollectionAssert.AreEqual(sync.sources, asyncResult.sources);
                Assert.IsTrue(asyncResult.reference.Matches(asyncResult.mesh));
            }
            finally {if (asyncResult.mesh) Object.DestroyImmediate(asyncResult.mesh);}
        }

        /// <summary>
        /// A model read anew while a LOD is transferred: the mesh its rescue, or the shared lightmap's fallback,
        /// made for the old entry has no owner and is released, not given to it.
        /// </summary>
        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator AnEntryTheModelNoLongerHasTakesNoMesh([Values(false, true)] bool sharedLightmap)
        {
            var quad = new[] {Vector3.zero, Vector3.right, new Vector3(1, 1), Vector3.up};
            var uv = new[] {Vector2.zero, Vector2.right, Vector2.one, Vector2.up};
            Object.DestroyImmediate(target);
            if (sharedLightmap)
                // The second quad with the first one's UV0: it is laid on the first, and has to go to the surface under it.
                target = new Mesh {vertices = quad.Select(p => p + Vector3.right * 3).ToArray(), triangles = new[] {0, 1, 2, 0, 2, 3}, uv = uv};
            else
            {
                // One island of the target lies on both quads of the source, which are apart in its lightmap.
                var halves = new[] {Vector3.zero, new Vector3(.5f, 0), Vector3.right, Vector3.up, new Vector3(.5f, 1), new Vector3(1, 1)};
                source.vertices = quad.Concat(quad.Select(p => p + Vector3.right)).Select(p => new Vector3(p.x * .5f, p.y)).ToArray();
                source.uv = uv.Concat(uv).ToArray();
                source.uv2 = uv.Select(p => new Vector2(.05f + p.x * .4f, .05f + p.y * .1f))
                    .Concat(uv.Select(p => new Vector2(.55f + p.x * .4f, .05f + p.y * .1f))).ToArray();
                target = new Mesh {vertices = halves, triangles = new[] {0, 1, 4, 0, 4, 3, 1, 2, 5, 1, 5, 4},
                    uv = halves.Select(p => new Vector2(p.x, p.y)).ToArray()};
            }
            var root = new GameObject("Model");
            var group = root.AddComponent<LODGroup>();
            var workflow = new UvTransferWorkflow();
            var canvas = new UvCanvasView();
            const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var transfer = typeof(UvTransferWorkflow).GetMethod("TransferTargetMesh", Private);
            MeshEntry Entry(Mesh mesh, int lod)
            {
                var go = new GameObject(mesh == source ? "Source" : "Target");
                go.transform.SetParent(root.transform, false);
                return new MeshEntry {fbxMesh = mesh, originalMesh = mesh, lodIndex = lod, renderer = go.AddComponent<MeshRenderer>()};
            }
            try
            {
                foreach (bool dropped in new[] {false, true})
                {
                    var context = new UvToolContext();
                    workflow.OnActivate(context, canvas);
                    context.LodGroup = group; context.LodsShareLod0Lightmap = sharedLightmap;
                    var from = Entry(source, 0); from.repackedMesh = source; from.repackedAtlasWidth = from.repackedAtlasHeight = 128;
                    var to = Entry(target, 1); to.renderer.transform.localScale = new Vector3(20, 1, 2);
                    context.MeshEntries.Add(from); context.MeshEntries.Add(to);
                    var task = (System.Threading.Tasks.Task)transfer.Invoke(workflow,
                        new object[] {to, new System.Collections.Generic.List<MeshEntry> {from}, 1, true, null, null});
                    var working = to.originalMesh;
                    if (dropped) context.MeshEntries.Clear();
                    while (!task.IsCompleted) yield return null;
                    var given = to.originalMesh;
                    foreach (var made in new[] {to.transferredMesh, given, working})
                        if (made && made != target) Object.DestroyImmediate(made);
                    if (!dropped) task.GetAwaiter().GetResult();
                    Assert.AreEqual(dropped, task.IsCanceled);
                    Assert.AreEqual(dropped, ReferenceEquals(working, given), "the working mesh is replaced only in an entry of the model");
                }
            }
            finally
            {
                workflow.OnDeactivate(); canvas.Cleanup();
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void RecoveryKeepsAHealthyFacesMetricBound()
        {
            var positions = source.vertices;
            var indices = source.triangles;
            var uv = source.uv;
            var lightmap = source.uv2;
            source.vertices = positions.Concat(positions.Take(4).Select(p => p + Vector3.right * 6)).ToArray();
            source.triangles = indices.Concat(indices.Take(6).Select(i => i + 8)).ToArray();
            source.uv = uv.Concat(uv.Take(4).Select(p => p + Vector2.right * 6)).ToArray();
            source.uv2 = lightmap.Concat(uv.Take(4).Select(p => Vector2.Scale(p, new Vector2(.3f, .1f)) + new Vector2(.05f, .55f))).ToArray();
            source.RecalculateNormals();
            Object.DestroyImmediate(target);
            target = Object.Instantiate(source);
            var legacy = OverlappingUv().Concat(uv.Take(4).Select(p => p * .4f + new Vector2(.55f, .55f))).ToArray();
            var result = ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, legacy, new int[12],
                256, false, Matrix4x4.identity).GetAwaiter().GetResult();
            output = result.mesh;
            Assert.NotNull(output);
            var actual = output.uv2;
            for (int corner = 12; corner < output.triangles.Length; ++corner)
            {
                Assert.AreEqual(legacy[target.triangles[corner]], actual[output.triangles[corner]], "An unaffected face cannot gain stretch.");
            }
        }

        [Test]
        public void RecoveryOverItsBudgetStopsAndLeavesTheTarget()
        {
            var before = TransferMeshSnapshot.Capture(target);
            int meshes = Resources.FindObjectsOfTypeAll<Mesh>().Length;
            var error = Assert.Throws<System.InvalidOperationException>(() => ReverseUvTransfer.RecoverForwardSurfaceAsync(
                source, target, OverlappingUv(), new int[8], 256, false, Matrix4x4.identity, comparisonBudget: 1).GetAwaiter().GetResult());
            StringAssert.Contains("budget", error.Message);
            CollectionAssert.AreEqual(before, TransferMeshSnapshot.Capture(target));
            Assert.AreEqual(meshes, Resources.FindObjectsOfTypeAll<Mesh>().Length);
        }

        [Test]
        public void HealthyAtlasIsLeftUntouched()
        {
            var report = new ReverseUvTransfer.ForwardRescueReport();
            var result = ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, source.uv2, new int[8],
                256, false, Matrix4x4.identity, report: report).GetAwaiter().GetResult();
            output = result.mesh;
            Assert.IsNull(output);
            Assert.AreEqual("no defective face", report.refusal);
        }

        Vector2[] CollapsedSecondQuad() => source.uv2.Take(4).Concat(Enumerable.Repeat(Vector2.zero, 4)).ToArray();

        /// <summary>
        /// A skinned target keeps its triangles: the collapsed quad is projected onto
        /// its donor, only UV seams split, the healthy quad and the skinning stay.
        /// </summary>
        [Test]
        public void KeptFacesRescueACollapsedShellWithoutNewFaces()
        {
            target.bindposes = new[] {Matrix4x4.identity, Matrix4x4.identity};
            target.boneWeights = Enumerable.Range(0, 8).Select(i => new BoneWeight {boneIndex0 = i / 4, weight0 = 1}).ToArray();
            var legacy = CollapsedSecondQuad();
            var report = new ReverseUvTransfer.ForwardRescueReport();
            var result = ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, legacy, new int[8],
                256, false, Matrix4x4.identity, report: report).GetAwaiter().GetResult();
            output = result.mesh;
            Assert.NotNull(output);
            Assert.IsNull(report.refusal);
            Assert.AreEqual((2, 2, 2, 0), (report.defective, report.projected, report.rescued, report.touching));
            Assert.AreEqual("rescued 2 of 2 defective face(s)", report.ToString());
            Assert.AreEqual(0, result.quality.degenerateFaces + result.quality.overlapPairs);
            Assert.IsTrue(result.reference.Matches(output));
            CollectionAssert.AreEqual(target.triangles.Select(i => target.vertices[i]), output.triangles.Select(i => output.vertices[i]),
                "The faces are the target's, corner for corner.");
            CollectionAssert.AreEqual(target.triangles.Select(i => target.boneWeights[i].boneIndex0),
                output.triangles.Select(i => output.boneWeights[i].boneIndex0));
            for (int corner = 0; corner < 6; ++corner)
                Assert.AreEqual(legacy[target.triangles[corner]], output.uv2[output.triangles[corner]], "A healthy face keeps its UVs.");
            for (int corner = 6; corner < 12; ++corner)
                Assert.That(Vector2.Distance(source.uv2[source.triangles[corner]], output.uv2[output.triangles[corner]]), Is.LessThan(1e-5));
        }

        /// <summary>A model imported with its quads is rescued as the same model in triangles is.</summary>
        [Test]
        public void KeptFacesOfAModelWithQuadsAreRescued()
        {
            var expected = target.triangles.Select(i => target.vertices[i]).ToArray();
            var quads = new[] {0, 1, 2, 3, 4, 5, 6, 7};
            source.SetIndices(quads, MeshTopology.Quads, 0);
            target.SetIndices(quads, MeshTopology.Quads, 0);
            var report = new ReverseUvTransfer.ForwardRescueReport();
            var result = ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, CollapsedSecondQuad(), new int[8],
                256, false, Matrix4x4.identity, report: report).GetAwaiter().GetResult();
            output = result.mesh;
            Assert.NotNull(output, report.ToString());
            Assert.AreEqual((2, 2, 2), (report.defective, report.projected, report.rescued));
            Assert.AreEqual(0, result.quality.degenerateFaces + result.quality.overlapPairs);
            CollectionAssert.AreEqual(expected, output.triangles.Select(i => output.vertices[i]));
            Assert.AreEqual((MeshTopology.Quads, MeshTopology.Quads), (source.GetTopology(0), target.GetTopology(0)));
        }

        /// <summary>
        /// A coarser LOD flattens a step of LOD0 into one plane: LOD0 has a 5 cm lip
        /// over a wall set 15 cm back, each on its own chart, and the target is one
        /// 4 m × 1 m face where the lip is. Squashed onto the lip, the face is
        /// rescued onto the wall's chart, which lies past the nearest-chart reach.
        /// </summary>
        [Test]
        public void KeptFacesFlattenedOverAStepAreRescuedOntoTheChartBehind()
        {
            Object.DestroyImmediate(source);
            Object.DestroyImmediate(target);
            Vector3[] Quad(float y0, float y1, float z) =>
                new[] {new Vector3(0, y0, z), new Vector3(4, y0, z), new Vector3(4, y1, z), new Vector3(0, y1, z)};
            Vector2 Wall(Vector3 p) => new Vector2(.05f + p.x * .2f, .05f + p.y * .2f);
            Vector2 Lip(Vector3 p) => new Vector2(.05f + p.x * .2f, .9f + (p.y - .95f) * .2f);
            var wall = Quad(0, .95f, .15f);
            var lip = Quad(.95f, 1, 0);
            var indices = new[] {0, 1, 2, 0, 2, 3};
            source = new Mesh {
                vertices = wall.Concat(lip).ToArray(),
                triangles = indices.Concat(indices.Select(i => i + 4)).ToArray(),
                uv = wall.Concat(lip).Select(p => new Vector2(p.x, p.y)).ToArray(),
                uv2 = wall.Select(Wall).Concat(lip.Select(Lip)).ToArray()
            };
            source.RecalculateNormals();
            var face = Quad(0, 1, 0);
            target = new Mesh {vertices = face, triangles = indices, uv = face.Select(p => new Vector2(p.x, p.y)).ToArray()};
            target.RecalculateNormals();
            // What the transfer gave it: the whole face squashed onto the lip.
            var legacy = face.Select(p => Lip(new Vector3(p.x, .95f + p.y * .05f, 0))).ToArray();
            var report = new ReverseUvTransfer.ForwardRescueReport();
            var result = ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, legacy, new int[4],
                256, false, Matrix4x4.identity, report: report).GetAwaiter().GetResult();
            output = result.mesh;
            Assert.NotNull(output, report.ToString());
            Assert.AreEqual((2, 2), (report.defective, report.rescued), report.ToString());
            Assert.Less(result.quality.worstAnisotropy, 4);
            Assert.AreEqual(0, result.quality.degenerateFaces + result.quality.overlapPairs);
            var wallMin = Wall(Vector3.zero); var wallMax = Wall(new Vector3(4, .95f));
            foreach (int corner in output.triangles)
            {
                var uv = output.uv2[corner];
                Assert.That(uv.x, Is.InRange(wallMin.x - 1e-4f, wallMax.x + 1e-4f));
                Assert.That(uv.y, Is.InRange(wallMin.y - 1e-4f, wallMax.y + 1e-4f), "The face lies on the wall's chart.");
            }
        }

        /// <summary>
        /// The transfer left a strip of two quads with its middle edge 0.01 to the
        /// right and the second quad squashed onto that edge. Rescued onto its
        /// donor, the second quad overlaps the first a little; instead of undoing
        /// the rescue, the first quad's corners at the shared edge are sewn onto
        /// the rescue's, and the strip lies as on the donor.
        /// </summary>
        [Test]
        public void KeptFacesSewALegacyNeighbourToTheRescue()
        {
            Object.DestroyImmediate(source);
            Object.DestroyImmediate(target);
            var positions = new[] {new Vector3(0, 0), new Vector3(1, 0), new Vector3(2, 0),
                new Vector3(0, 1), new Vector3(1, 1), new Vector3(2, 1)};
            var indices = new[] {0, 1, 4, 0, 4, 3, 1, 2, 5, 1, 5, 4};
            var lightmap = positions.Select(p => new Vector2(.1f + p.x * .3f, .1f + p.y * .3f)).ToArray();
            source = new Mesh {vertices = positions, triangles = indices,
                uv = positions.Select(p => new Vector2(p.x, p.y)).ToArray(), uv2 = lightmap};
            source.RecalculateNormals();
            target = Object.Instantiate(source);
            var shift = new Vector2(.01f, 0);
            var legacy = new[] {lightmap[0], lightmap[1] + shift, lightmap[1] + shift,
                lightmap[3], lightmap[4] + shift, lightmap[4] + shift};
            var report = new ReverseUvTransfer.ForwardRescueReport();
            var result = ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, legacy, new int[6],
                256, false, Matrix4x4.identity, report: report).GetAwaiter().GetResult();
            output = result.mesh;
            Assert.NotNull(output, report.ToString());
            Assert.AreEqual(2, report.rescued, report.ToString());
            Assert.AreEqual(0, report.touching, report.ToString());
            Assert.Greater(report.sewn, 0, report.ToString());
            StringAssert.Contains("sewn to a rescue", report.ToString());
            Assert.AreEqual(0, result.quality.overlapPairs + result.quality.degenerateFaces);
            for (int corner = 0; corner < indices.Length; ++corner)
                Assert.That(Vector2.Distance(lightmap[indices[corner]], output.uv2[output.triangles[corner]]), Is.LessThan(1e-5),
                    "The strip lies as on the donor.");
        }

        /// <summary>A rescue landing on another face is undone; with nothing left there is no result.</summary>
        [Test]
        public void KeptFacesAreNeverRescuedOntoAnotherFace()
        {
            var positions = target.vertices;
            for (int i = 4; i < 8; ++i) positions[i] = positions[i - 4];
            target.vertices = positions;
            int meshes = Resources.FindObjectsOfTypeAll<Mesh>().Length;
            var report = new ReverseUvTransfer.ForwardRescueReport();
            var result = ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, CollapsedSecondQuad(), new int[8],
                256, false, Matrix4x4.identity, report: report).GetAwaiter().GetResult();
            output = result.mesh;
            Assert.IsNull(output, "The collapsed copy projects onto the healthy quad it duplicates.");
            Assert.AreEqual((2, 2, 0, 2), (report.defective, report.projected, report.rescued, report.touching));
            Assert.AreEqual("no defective face could be rescued", report.refusal);
            StringAssert.EndsWith("rescued 0 of 2 defective face(s) (2 touching another face)", report.ToString(),
                "The log says why the collapsed faces stay.");
            Assert.AreEqual(meshes, Resources.FindObjectsOfTypeAll<Mesh>().Length);
        }

        /// <summary>A zero-area triangle, which cleanup leaves out of the projection, keeps its UVs.</summary>
        [Test]
        public void KeptFacesKeepTheZeroAreaTrianglesCleanupDrops()
        {
            target.triangles = target.triangles.Concat(new[] {0, 1, 1}).ToArray();
            var legacy = CollapsedSecondQuad();
            var result = ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, legacy, new int[8],
                256, false, Matrix4x4.identity).GetAwaiter().GetResult();
            output = result.mesh;
            Assert.NotNull(output);
            Assert.IsTrue(UvTransferWorkflow.TrialImproves(result.quality,
                TransferUvQuality.Measure(target, legacy, Vector2.one, Matrix4x4.identity)),
                "The workflow publishes the rescue although the zero-area triangle stays degenerate.");
            CollectionAssert.AreEqual(target.triangles.Select(i => target.vertices[i]), output.triangles.Select(i => output.vertices[i]));
            for (int corner = 12; corner < 15; ++corner)
                Assert.AreEqual(legacy[target.triangles[corner]], output.uv2[output.triangles[corner]]);
        }

        // Keep both geometries: a face crossing the donor seam and a mesh with
        // an authored edge at that seam exercise different projection decisions.
        [TestCase(false)]
        [TestCase(true)]
        public void RecoveryDistinguishesCrossingFacesFromAnAuthoredDonorSeam(bool aligned)
        {
            MakeDonorSeamModel(aligned);
            var before = TransferMeshSnapshot.Capture(target);
            var report = new ReverseUvTransfer.ForwardRescueReport();
            var result = ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, new Vector2[target.vertexCount],
                new int[target.vertexCount], 256, false, Matrix4x4.identity, report: report).GetAwaiter().GetResult();
            output = result.mesh;
            CollectionAssert.AreEqual(before, TransferMeshSnapshot.Capture(target));
            if (!aligned) {
                Assert.IsNull(output, "Neither whole target face fits inside one donor chart; do not cut it.");
                Assert.AreEqual(0, report.rescued);
                return;
            }
            Assert.NotNull(output, report.ToString());
            Assert.AreEqual(4, report.rescued);
            Assert.Greater(output.vertexCount, target.vertexCount, "Only the UV seam duplicates vertices.");
            CollectionAssert.AreEqual(target.triangles.Select(i => target.vertices[i]),
                output.triangles.Select(i => output.vertices[i]));
            Assert.AreEqual(0, result.quality.overlapPairs + result.quality.degenerateFaces + result.quality.invalidFaces);
        }

        [Test]
        public void RecoveryAtAnAuthoredSeamKeepsSkinningAndEveryBlendShapeFrame()
        {
            MakeDonorSeamModel(true);
            target.bindposes = new[] {Matrix4x4.identity, Matrix4x4.Translate(Vector3.right)};
            target.boneWeights = Enumerable.Range(0, target.vertexCount).Select(i => new BoneWeight {
                boneIndex0 = i % 2, boneIndex1 = 1 - i % 2, weight0 = .75f, weight1 = .25f}).ToArray();
            for (int frame = 1; frame <= 2; ++frame) {
                var delta = Enumerable.Range(0, target.vertexCount).Select(i => new Vector3(i, i + 1, i + 2) * (frame * .01f)).ToArray();
                target.AddBlendShapeFrame("Bend", frame * 50, delta, delta.Select(v => v * 2).ToArray(), delta.Select(v => v * 3).ToArray());
            }
            var before = TransferMeshSnapshot.Capture(target);
            output = ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, new Vector2[target.vertexCount],
                new int[target.vertexCount], 256, false, Matrix4x4.identity).GetAwaiter().GetResult().mesh;
            Assert.NotNull(output);
            Assert.Greater(output.vertexCount, target.vertexCount, "Exercise duplicated seam vertices, not just a one-to-one copy.");
            CollectionAssert.AreEqual(target.triangles.Select(i => target.vertices[i]), output.triangles.Select(i => output.vertices[i]));
            CollectionAssert.AreEqual(target.bindposes, output.bindposes);
            CollectionAssert.AreEqual(target.triangles.Select(i => target.boneWeights[i]), output.triangles.Select(i => output.boneWeights[i]));
            Assert.AreEqual(1, output.blendShapeCount);
            Assert.AreEqual("Bend", output.GetBlendShapeName(0));
            Assert.AreEqual(2, output.GetBlendShapeFrameCount(0));
            for (int frame = 0; frame < 2; ++frame) {
                Assert.AreEqual(target.GetBlendShapeFrameWeight(0, frame), output.GetBlendShapeFrameWeight(0, frame));
                var from = new[] {new Vector3[target.vertexCount], new Vector3[target.vertexCount], new Vector3[target.vertexCount]};
                var to = new[] {new Vector3[output.vertexCount], new Vector3[output.vertexCount], new Vector3[output.vertexCount]};
                target.GetBlendShapeFrameVertices(0, frame, from[0], from[1], from[2]);
                output.GetBlendShapeFrameVertices(0, frame, to[0], to[1], to[2]);
                for (int channel = 0; channel < 3; ++channel)
                    CollectionAssert.AreEqual(target.triangles.Select(i => from[channel][i]), output.triangles.Select(i => to[channel][i]));
            }
            CollectionAssert.AreEqual(before, TransferMeshSnapshot.Capture(target));
        }

        void MakeDonorSeamModel(bool aligned)
        {
            Object.DestroyImmediate(source); Object.DestroyImmediate(target);
            var quad = new[] {Vector3.zero, Vector3.right, Vector3.right + Vector3.up, Vector3.up};
            var uv = new[] {Vector2.zero, Vector2.right, Vector2.one, Vector2.up};
            source = new Mesh {
                vertices = quad.Select(p => new Vector3(p.x * .5f, p.y, 0))
                    .Concat(quad.Select(p => new Vector3(.5f + p.x * .5f, p.y, 0))).ToArray(),
                triangles = new[] {0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7}, uv = uv.Concat(uv).ToArray(),
                uv2 = uv.Select(p => p * .4f + new Vector2(.05f, .05f))
                    .Concat(uv.Select(p => p * .4f + new Vector2(.55f, .05f))).ToArray()
            };
            var positions = aligned ? new[] {Vector3.zero, new Vector3(.5f, 0, 0), Vector3.right,
                Vector3.up, new Vector3(.5f, 1, 0), Vector3.right + Vector3.up} : quad;
            target = new Mesh {vertices = positions, uv = positions.Select(p => new Vector2(p.x, p.y)).ToArray(),
                triangles = aligned ? new[] {0, 1, 4, 0, 4, 3, 1, 2, 5, 1, 5, 4} : new[] {0, 1, 2, 0, 2, 3}};
            target.RecalculateNormals();
        }

        [Test]
        public void CancelledRecoveryDoesNotAllocateWorkingMeshes()
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            int meshes = Resources.FindObjectsOfTypeAll<Mesh>().Length;
            Assert.Catch<System.OperationCanceledException>(() => ReverseUvTransfer.RecoverForwardSurfaceAsync(
                source, target, OverlappingUv(), new int[8], 256, false, Matrix4x4.identity, cancellation.Token).GetAwaiter().GetResult());
            Assert.AreEqual(meshes, Resources.FindObjectsOfTypeAll<Mesh>().Length);
        }
    }
}
