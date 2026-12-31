using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;
using Stage = SashaRX.MeshLab.RemeshPipeline.Stage;

namespace SashaRX.MeshLab.Tests.Editor
{
    /// <summary>What a run of the Remesh &amp; Bake stages keeps, drops and shares: a run that cannot start, one stopped halfway,
    /// two parts asked for at once, and what is made anew or stays.</summary>
    public sealed class RemeshPipelineRunTests
    {
        readonly List<Object> made = new List<Object>();
        RemeshPipeline pipeline;

        [SetUp]
        public void SetUp() => pipeline = new RemeshPipeline();

        [TearDown]
        public void TearDown()
        {
            pipeline.Dispose();
            foreach (var item in made) if (item) Object.DestroyImmediate(item);
            made.Clear();
        }

        GameObject Boxes(params float[] sizes)
        {
            var root = new GameObject("remesh run root"); made.Add(root);
            for (int i = 0; i < sizes.Length; ++i) {
                var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
                part.name = "part " + i;
                part.transform.SetParent(root.transform, false);
                part.transform.localPosition = Vector3.right * (4 * i);
                part.transform.localScale = Vector3.one * sizes[i];
            }
            return root;
        }

        static RemeshSettings BoxSettings() => new RemeshSettings { keepHierarchy = true, sourceShape = RemeshShape.BoundingBox,
            simplify = false, textureResolution = 64, bakeSamples = 1, padding = 1, dilationRadius = 0,
            minPartSize = 0, minRodVoxels = 0, gpuProjection = false, reduceUvFragmentation = false };

        [UnityTest]
        public IEnumerator AnEmptiedSourceFieldStandsForTheModelThatWasRead()
        {
            var root = Boxes(1);
            var settings = BoxSettings();
            var run = pipeline.Run(root, settings, Stage.Prepare, Stage.Remesh);
            while (!run.IsCompleted) yield return null;
            Assert.IsTrue(run.Result, pipeline.Status);
            // A capture setting changed since, so the model is read again, and the field that named it is empty.
            settings.lod0Only = !settings.lod0Only;
            run = pipeline.Run(null, settings, Stage.Remesh, Stage.Remesh);
            while (!run.IsCompleted) yield return null;
            Assert.IsTrue(run.Result, pipeline.Status);
            Assert.AreSame(root, pipeline.CapturedSource);
            Assert.IsTrue(pipeline.Has(Stage.Remesh));
        }

        [UnityTest]
        public IEnumerator ARunThatCannotReadItsModelLeavesTheFinishedResult()
        {
            var root = Boxes(1);
            var settings = BoxSettings();
            var run = pipeline.Run(root, settings, Stage.Prepare, Stage.Bake);
            while (!run.IsCompleted) yield return null;
            Assert.IsTrue(run.Result, pipeline.Status);
            var maps = pipeline.Maps; var mesh = pipeline.ResultMesh;
            Object.DestroyImmediate(root);
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("Select a model in the Hierarchy first"));
            run = pipeline.Run(null, settings, Stage.Prepare, Stage.Bake);
            while (!run.IsCompleted) yield return null;
            Assert.IsFalse(run.Result);
            Assert.AreEqual(Stage.Prepare, pipeline.FailedStage);
            Assert.IsTrue(pipeline.Has(Stage.Bake), "The result outlives its model.");
            Assert.AreSame(maps, pipeline.Maps); Assert.AreSame(mesh, pipeline.ResultMesh); Assert.IsTrue(mesh);
        }

        [UnityTest]
        public IEnumerator AStageCancelledHalfwayIsNotReadyAndTheOneBeforeItStays()
        {
            var root = Boxes(1, 2);
            pipeline.Changed = () => {
                if (pipeline.RunningStage == Stage.Simplify && pipeline.CanCancel && pipeline.Nodes[0].simplified != null) pipeline.Cancel();
            };
            var run = pipeline.Run(root, BoxSettings(), Stage.Prepare, Stage.Simplify);
            while (!run.IsCompleted) yield return null;
            Assert.IsFalse(run.Result);
            Assert.IsNull(pipeline.FailedStage);
            Assert.AreEqual(2, pipeline.Nodes.Count);
            Assert.IsTrue(pipeline.Has(Stage.Remesh)); Assert.IsTrue(pipeline.VoxelMesh);
            Assert.IsFalse(pipeline.Has(Stage.Simplify));
            // The part that was finished before the cancel goes too.
            foreach (var node in pipeline.Nodes) {
                Assert.IsNull(node.simplified);
                Assert.IsFalse(node.simplifiedMesh);
                Assert.IsNull(node.syntheticFaces);
            }
        }

        [UnityTest]
        public IEnumerator ACancelledReadKeepsNothingOfTheModel()
        {
            var root = Boxes(1, 2);
            pipeline.Changed = () => { if (pipeline.Status.StartsWith("Preparing", StringComparison.Ordinal) && pipeline.CanCancel) pipeline.Cancel(); };
            var run = pipeline.Run(root, BoxSettings(), Stage.Prepare, Stage.Prepare);
            while (!run.IsCompleted) yield return null;
            Assert.IsFalse(run.Result);
            Assert.AreEqual(0, pipeline.Nodes.Count);
            Assert.IsFalse(pipeline.Has(Stage.Prepare));
            var whole = typeof(RemeshPipeline).GetField("unfilteredRoot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNull(whole.GetValue(pipeline));
        }

        [UnityTest]
        public IEnumerator SourceTextureWaitCancelsBeforeLateReadbacks([Values] bool lateFailure)
        {
            var first = new System.Threading.Tasks.TaskCompletionSource<bool>();
            var second = new System.Threading.Tasks.TaskCompletionSource<bool>();
            var captures = new[] {
                new RemeshPipeline.Node { source = new RemeshSource { TextureReadbacks = first.Task } },
                new RemeshPipeline.Node { source = new RemeshSource { TextureReadbacks = second.Task } }
            };
            using var cancellation = new System.Threading.CancellationTokenSource();
            var wait = RemeshPipeline.AwaitSourceTextures(captures, cancellation.Token);
            first.SetResult(true);
            Assert.IsFalse(wait.IsCompleted, "All parts must be ready before baking.");
            cancellation.Cancel();
            double deadline = UnityEditor.EditorApplication.timeSinceStartup + 3;
            while (!wait.IsCompleted && UnityEditor.EditorApplication.timeSinceStartup < deadline) yield return null;
            Assert.IsTrue(wait.IsCanceled, "Cancel must not wait for the GPU timeout.");
            Assert.IsFalse(second.Task.IsCompleted, "The pending GPU callback retains cleanup ownership.");
            var next = RemeshPipeline.AwaitSourceTextures(new[] {
                new RemeshPipeline.Node { source = new RemeshSource() }
            }, default);
            Assert.IsTrue(next.IsCompleted && !next.IsFaulted);
            if (lateFailure) second.SetException(new InvalidOperationException("Late readback failure"));
            else second.SetResult(true);
            yield return null;
            Assert.IsTrue(wait.IsCanceled);
            Assert.IsTrue(next.IsCompleted && !next.IsFaulted, "A late result cannot replace the next capture.");
        }

        [Test]
        public void SourceTextureWaitPropagatesFailureBeforeBaking()
        {
            var failure = new InvalidOperationException("Texture readback failed");
            var captures = new[] { new RemeshPipeline.Node { source = new RemeshSource {
                TextureReadbacks = System.Threading.Tasks.Task.FromException(failure) } } };
            var wait = RemeshPipeline.AwaitSourceTextures(captures, default);
            Assert.AreSame(failure, Assert.Throws<InvalidOperationException>(() => wait.GetAwaiter().GetResult()));
        }

        [UnityTest]
        public IEnumerator SharedTextureRetainsEachPartsTintAndUvTransform()
        {
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("Graphics device has no async readback.");
            var root = Boxes(1, 2);
            var texture = new Texture2D(2, 1, TextureFormat.RGBA32, false); made.Add(texture);
            texture.SetPixels(new[] { Color.red, Color.green }); texture.Apply();
            for (int i = 0; i < 2; ++i) {
                var material = new Material(Shader.Find("Standard")); made.Add(material);
                material.mainTexture = texture;
                // At u = 1 the first part reads the red texel and the second the green one; without the scale, each the other's.
                material.mainTextureScale = new Vector2(i == 0 ? .5f : 1.5f, 1);
                material.mainTextureOffset = new Vector2(i == 0 ? -.25f : -.75f, .5f);
                material.color = i == 0 ? Color.white : new Color(.5f, .5f, .5f);
                root.transform.GetChild(i).GetComponent<Renderer>().sharedMaterial = material;
            }
            var run = pipeline.Run(root, BoxSettings(), Stage.Prepare, Stage.Prepare);
            double deadline = UnityEditor.EditorApplication.timeSinceStartup + 30;
            while (!run.IsCompleted && UnityEditor.EditorApplication.timeSinceStartup < deadline) yield return null;
            Assert.IsTrue(run.IsCompleted, "Capture timed out.");
            Assert.IsTrue(run.Result, pipeline.Status);
            var a = pipeline.Nodes[0].source.materials[0]; var b = pipeline.Nodes[1].source.materials[0];
            Assert.AreSame(a.color.image, b.color.image);
            Assert.AreNotSame(a.color, b.color);
            var red = a.color.Sample(Vector2.right, Color.black) * a.tint;
            var green = b.color.Sample(Vector2.right, Color.black) * b.tint;
            Assert.That(red.r, Is.EqualTo(1).Within(.01f)); Assert.That(red.g, Is.LessThan(.01f));
            Assert.That(green.g, Is.EqualTo(Mathf.GammaToLinearSpace(.5f)).Within(.01f)); Assert.That(green.r, Is.LessThan(.01f));
        }

        [UnityTest]
        public IEnumerator OfTwoPartsPickedAtOnceTheLastIsShownAndAloneKeepsTheWholeModel()
        {
            var root = Boxes(3, 2, 1);
            var run = pipeline.Run(root, BoxSettings(), Stage.Prepare, Stage.Prepare);
            while (!run.IsCompleted) yield return null;
            Assert.IsTrue(run.Result, pipeline.Status);
            var first = pipeline.Primary;
            Assert.IsNotNull(first.unfilteredSource, "The part looked at has the whole model in its space already.");
            Assert.AreSame(first.unfilteredSource, pipeline.PreviewSource(true));
            Assert.AreSame(first.source, pipeline.PreviewSource(false));
            var others = pipeline.Nodes.Where(node => node != first).ToArray();
            var picks = new[] { pipeline.ShowPart(others[0]), pipeline.ShowPart(others[1]) };
            while (!Array.TrueForAll(picks, pick => pick.IsCompleted)) yield return null;
            Assert.AreSame(others[1], pipeline.Primary);
            Assert.IsNull(first.unfilteredSource); Assert.IsNull(others[0].unfilteredSource);
            Assert.IsNotNull(others[1].unfilteredSource);
            // The part shown already, picked again while another is brought up: it stays.
            picks = new[] { pipeline.ShowPart(first), pipeline.ShowPart(others[1]) };
            while (!Array.TrueForAll(picks, pick => pick.IsCompleted)) yield return null;
            Assert.AreSame(others[1], pipeline.Primary); Assert.IsNull(first.unfilteredSource);
        }

        [UnityTest]
        public IEnumerator RemeshKeepsThePreviewsItDoesNotChange()
        {
            var root = Boxes(1);
            var settings = BoxSettings();
            var run = pipeline.Run(root, settings, Stage.Prepare, Stage.Prepare);
            while (!run.IsCompleted) yield return null;
            Assert.IsTrue(run.Result, pipeline.Status);
            var source = pipeline.SourceMesh; var closure = pipeline.ClosureMesh; var rims = pipeline.ClosureRims;
            Assert.IsTrue(source); Assert.IsTrue(closure); Assert.IsTrue(rims);
            run = pipeline.Run(root, settings, Stage.Remesh, Stage.Remesh);
            while (!run.IsCompleted) yield return null;
            Assert.IsTrue(run.Result, pipeline.Status);
            Assert.AreSame(source, pipeline.SourceMesh);
            Assert.AreSame(closure, pipeline.ClosureMesh); Assert.AreSame(rims, pipeline.ClosureRims);
        }

        [UnityTest]
        public IEnumerator ACaptureTakesWhatAnotherOfItsRunHasRead()
        {
            var root = Boxes(1, 2);
            var material = new Material(Shader.Find("Standard")); made.Add(material);
            var texture = new Texture2D(4, 4, TextureFormat.RGBA32, false); made.Add(texture);
            material.mainTexture = texture;
            using var reads = new RemeshSource.SharedReads();
            var image = new RemeshSource.Image { width = 4, height = 4, srgb = true };
            reads.images.Add((texture, true, false, false, RemeshNormalFrame.Mode.BuiltIn), image);
            foreach (var renderer in root.GetComponentsInChildren<Renderer>()) {
                renderer.sharedMaterial = material;
                var capture = RemeshSource.CaptureAsync(Matrix4x4.identity, new[] { renderer }, true, root.transform,
                    new List<RemeshSource.LeftOutMesh>(), reads, default);
                while (!capture.IsCompleted) yield return null;
                Assert.IsFalse(capture.IsFaulted, capture.Exception?.ToString());
                Assert.AreSame(image, capture.Result.materials[0].color.image);
                Assert.AreEqual(12, capture.Result.indices.Length / 3);
            }
            Assert.AreEqual(1, reads.meshes.Count, "Both parts show one mesh.");
        }

        [Test]
        public void ARendererLeftOutForAMaterialAsksForNoLightmap()
        {
            var root = Boxes(1, 1);
            var material = new Material(Shader.Find("Standard")); made.Add(material);
            var lightmap = new Texture2D(4, 4, TextureFormat.RGBAFloat, false, true); made.Add(lightmap);
            var half = Object.Instantiate(root.GetComponentInChildren<MeshFilter>().sharedMesh); made.Add(half);
            half.subMeshCount = 2; half.SetTriangles(new[] { 0, 1, 2 }, 1);
            var renderers = root.GetComponentsInChildren<MeshRenderer>();
            renderers[1].GetComponent<MeshFilter>().sharedMesh = half;
            var before = LightmapSettings.lightmaps;
            try {
                LightmapSettings.lightmaps = new[] { new LightmapData { lightmapColor = lightmap } };
                for (int i = 0; i < renderers.Length; ++i) {
                    renderers[i].sharedMaterials = i == 0 ? new[] { material } : new[] { material, null };
                    renderers[i].lightmapIndex = 0; renderers[i].lightmapScaleOffset = new Vector4(.5f, 1, .5f * i, 0);
                }
                var source = RemeshSource.Capture(Matrix4x4.identity, renderers);
                Assert.AreEqual(12, source.indices.Length / 3, "only the first box is read");
                Assert.AreEqual(1, source.lightmapRefs.Length);
                Assert.AreEqual(renderers[0].lightmapScaleOffset, source.lightmapRefs[0].scaleOffset);
            }
            finally { LightmapSettings.lightmaps = before; }
        }

        [UnityTest]
        public IEnumerator AModelReadOverFramesForItsOcclusionIsTheOneReadAtOnce()
        {
            var root = Boxes(1, 2, 3);
            root.transform.position = Vector3.right * 5; root.transform.GetChild(1).localScale = new Vector3(-1, 1, 2);
            var renderers = root.GetComponentsInChildren<Renderer>(); var settings = BoxSettings();
            var atOnce = RemeshSource.Capture(Matrix4x4.identity, renderers, aoOnly: true, aoReadbackSettings: settings, captureRoot: root.transform);
            var read = RemeshSource.CaptureModelAsync(root.transform, renderers, settings, default);
            while (!read.IsCompleted) yield return null;
            Assert.IsFalse(read.IsFaulted, read.Exception?.ToString());
            var source = read.Result;
            CollectionAssert.AreEqual(atOnce.positions, source.positions); CollectionAssert.AreEqual(atOnce.normals, source.normals);
            CollectionAssert.AreEqual(atOnce.indices, source.indices); CollectionAssert.AreEqual(atOnce.faceMaterials, source.faceMaterials);
            Assert.AreEqual(atOnce.materials.Length, source.materials.Length); Assert.AreEqual(atOnce.diagonal, source.diagonal);
            // A model with nothing to read says so, as the capture in one call does.
            read = RemeshSource.CaptureModelAsync(root.transform, Array.Empty<Renderer>(), settings, default);
            while (!read.IsCompleted) yield return null;
            StringAssert.Contains("No source triangles", read.Exception?.InnerException?.Message);
        }

        [UnityTest]
        public IEnumerator APartOfNoSizeIsLeftOutAndTheOthersAreRead()
        {
            var root = Boxes(1, 1);
            var point = new Mesh { vertices = new Vector3[3], uv = new Vector2[3], normals = new[] { Vector3.up, Vector3.up, Vector3.up },
                tangents = new Vector4[3], triangles = new[] { 0, 1, 2 } };
            made.Add(point);
            var part = root.transform.GetChild(1); part.GetComponent<MeshFilter>().sharedMesh = point;
            var run = pipeline.Run(root, BoxSettings(), Stage.Prepare, Stage.Prepare);
            while (!run.IsCompleted) yield return null;
            Assert.IsTrue(run.Result, pipeline.Status);
            CollectionAssert.AreEqual(new[] { "part 0" }, pipeline.Nodes.Select(node => node.name));
            Assert.AreEqual(1, pipeline.LeftOut.Count);
            Assert.AreSame(part.gameObject, pipeline.LeftOut[0].renderer.gameObject);
            Assert.AreEqual(RemeshSource.NothingReason, pipeline.LeftOut[0].reason);
            // A model that is nothing but a point says so.
            var settings = BoxSettings(); settings.keepHierarchy = false;
            run = pipeline.Run(part.gameObject, settings, Stage.Prepare, Stage.Prepare);
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("lies at one place"));
            while (!run.IsCompleted) yield return null;
            Assert.IsFalse(run.Result);
            StringAssert.Contains("lies at one place", pipeline.Status);
        }

        [UnityTest]
        public IEnumerator PartsWithOneMaterialShareTheTexturesTheyShow()
        {
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("Graphics device has no async readback.");
            var root = Boxes(1, 2);
            var material = new Material(Shader.Find("Standard")); made.Add(material);
            var texture = new Texture2D(4, 4, TextureFormat.RGBA32, false); made.Add(texture);
            texture.SetPixels(Enumerable.Repeat(Color.red, 16).ToArray()); texture.Apply();
            material.mainTexture = texture;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>()) renderer.sharedMaterial = material;
            var run = pipeline.Run(root, BoxSettings(), Stage.Prepare, Stage.Prepare);
            while (!run.IsCompleted) yield return null;
            Assert.IsTrue(run.Result, pipeline.Status);
            var images = pipeline.Nodes.Select(node => node.source.materials[0].color.image).ToArray();
            Assert.AreEqual(2, images.Length);
            Assert.IsNotNull(images[0]); Assert.IsNotNull(images[0].pixels);
            Assert.AreSame(images[0], images[1]);
        }

        [UnityTest]
        public IEnumerator APartBakesFromItsSurroundingsAsFromTheWholeModel([Values(RemeshShape.BoundingBox, RemeshShape.LOD0)] RemeshShape shape, [Values] bool occlusion)
        {
            var root = Boxes(1, 2, 1, 3, 1, 1);
            // Turned, mirrored and scaled parts, some of them near their neighbours, and round: a ray that meets two faces at
            // their shared edge may take either of them.
            var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere); made.Add(ball);
            for (int i = 0; i < root.transform.childCount; ++i) {
                var part = root.transform.GetChild(i);
                part.localPosition = new Vector3(1.6f * i, .2f * i, 0); part.localRotation = Quaternion.Euler(10 * i, 25 * i, 0);
                part.GetComponent<MeshFilter>().sharedMesh = ball.GetComponent<MeshFilter>().sharedMesh;
                if (i == 2) part.localScale = new Vector3(-1, 1, 1.5f);
                part.GetComponent<Renderer>().sharedMaterial = new Material(Shader.Find("Standard")) { color = new Color(.1f * i, .5f, 1 - .1f * i) };
                made.Add(part.GetComponent<Renderer>().sharedMaterial);
            }
            var settings = BoxSettings();
            settings.sourceShape = shape; settings.voxelResolution = 16; settings.bakeFilteredParts = true; settings.bakeSamples = 4;
            settings.bakeSourceAO = occlusion; settings.sourceAO = new SourceAoSettings { samples = 16, radius = .3f };
            var run = pipeline.Run(root, settings, Stage.Prepare, Stage.Bake);
            while (!run.IsCompleted) yield return null;
            Assert.IsTrue(run.Result, pipeline.Status);
            int cut = 0;
            foreach (var node in pipeline.Nodes) {
                var whole = pipeline.ProjectionSource(node, true);
                var donor = RemeshPipeline.BakeDonor(node, whole.InSpace(node.LocalToRoot, whole.diagonal), 1,
                    RemeshBaker.SourceReach(node.source.diagonal, settings, false));
                if (donor.indices.Length < whole.indices.Length) ++cut;
                var expected = RemeshBaker.Bake(whole, node.geometry, node.tangents, settings, default, null, node.support);
                Assert.AreEqual(expected.misses, node.maps.misses); Assert.AreEqual(expected.facingFilter, node.maps.facingFilter);
                CollectionAssert.AreEqual(expected.color, node.maps.color); CollectionAssert.AreEqual(expected.normal, node.maps.normal);
                CollectionAssert.AreEqual(expected.metal, node.maps.metal); CollectionAssert.AreEqual(expected.ao, node.maps.ao);
                CollectionAssert.AreEqual(expected.emission, node.maps.emission);
            }
            Assert.Greater(cut, 0, "A part far from the others bakes from less than the model.");
        }

        [Test]
        public void ABakeThatAsksAboutTheWholeModelIsNotCut()
        {
            var settings = BoxSettings();
            Assert.That(RemeshBaker.SourceReach(2, settings, false), Is.EqualTo(2 * settings.proxyDepth).Within(5).Percent);
            Assert.That(RemeshBaker.SourceReach(2, settings, true), Is.EqualTo(float.PositiveInfinity), "Everything shadows the light.");
            settings.transferVertexColor = true;
            Assert.That(RemeshBaker.SourceReach(2, settings, false), Is.EqualTo(float.PositiveInfinity));
            settings.transferVertexColor = false; settings.bakeSourceAO = true; settings.sourceAO.groundPlane = true;
            Assert.That(RemeshBaker.SourceReach(2, settings, false), Is.EqualTo(float.PositiveInfinity));
        }

        [Test]
        public void ACutKeepsWhatReachesIntoTheBoxAndNeverNothing()
        {
            var source = new RemeshSource {
                positions = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(9, 0, 0), new Vector3(10, 0, 0), new Vector3(9, 1, 0) },
                normals = new Vector3[6], tangents = new Vector4[6], uv = new Vector2[6], uv2 = new Vector2[6], colors = new Color[6], vertexRenderer = new[] { 0, 0, 0, 1, 1, 1 },
                indices = new[] { 0, 1, 2, 3, 4, 5 }, faceMaterials = new[] { 0, 1 }, faceLightmaps = new[] { -1, 0 } };
            var near = source.Near(new Bounds(new Vector3(8.5f, .5f, 0), Vector3.one * 1.2f));
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, near.indices); CollectionAssert.AreEqual(source.positions.Skip(3), near.positions);
            CollectionAssert.AreEqual(new[] { 1 }, near.faceMaterials); CollectionAssert.AreEqual(new[] { 0 }, near.faceLightmaps);
            CollectionAssert.AreEqual(new[] { 1, 1, 1 }, near.vertexRenderer);
            Assert.AreEqual(1, source.Near(new Bounds(Vector3.one * 100, Vector3.one)).indices.Length / 3);
            Assert.AreEqual(2, source.indices.Length / 3, "The snapshot itself stays.");
        }

        [Test]
        public void APickRepaintsTheLidsOnTheSameMesh()
        {
            var mesh = new RemeshNative.IndexedMesh {
                positions = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.one }, indices = new[] { 0, 1, 2, 1, 3, 2 } }.PrepareChannels();
            var labels = new[] { 0, 1 };
            var built = RemeshSyntheticFaces.Preview("lids", mesh, labels, new bool[2]);
            var picked = new[] { false, true };
            var expected = RemeshSyntheticFaces.Preview("lids", mesh, labels, picked);
            CollectionAssert.AreNotEqual(expected.colors, built.colors);
            RemeshSyntheticFaces.Paint(built.colors, labels, picked);
            CollectionAssert.AreEqual(expected.colors, built.colors);
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 1, 3, 2 }.Select(v => mesh.positions[v]), built.positions);
        }

        [UnityTest]
        public IEnumerator PickingALidKeepsTheMaskMeshAndSaysItWasPaintedAnew()
        {
            var root = new GameObject("open box"); made.Add(root);
            var open = new Mesh { name = "open box" }; made.Add(open);
            open.vertices = new[] { new Vector3(-1,-1,-1), new Vector3(1,-1,-1), new Vector3(1,1,-1), new Vector3(-1,1,-1),
                new Vector3(-1,-1,1), new Vector3(1,-1,1), new Vector3(1,1,1), new Vector3(-1,1,1) };
            open.triangles = new[] { 0,1,5,0,5,4, 3,7,6,3,6,2, 0,4,7,0,7,3, 1,2,6,1,6,5, 0,3,2,0,2,1 };
            open.uv = open.vertices.Select(p => new Vector2((p.x + 1) * .5f, (p.y + p.z + 2) * .25f)).ToArray();
            open.RecalculateNormals();
            var material = new Material(Shader.Find("Standard")); made.Add(material);
            root.AddComponent<MeshFilter>().sharedMesh = open; root.AddComponent<MeshRenderer>().sharedMaterial = material;
            var settings = BoxSettings();
            settings.sourceShape = RemeshShape.LOD0; settings.keepHierarchy = false; settings.voxelResolution = 32;
            settings.planarCap = true; settings.planarCapLoops = "all"; settings.shell = false;
            var run = pipeline.Run(root, settings, Stage.Prepare, Stage.Simplify);
            while (!run.IsCompleted) yield return null;
            Assert.IsTrue(run.Result, pipeline.Status);
            var node = pipeline.Primary; var mask = pipeline.SyntheticMaskMesh;
            Assert.IsTrue(mask); Assert.IsNotNull(node.syntheticRegions);
            int lid = Array.FindIndex(node.syntheticFaces, face => face > 0);
            Assert.GreaterOrEqual(lid, 0, "The hole was closed by a lid.");
            var before = mask.colors[lid * 3]; int paint = pipeline.SyntheticPaint;
            node.selectedSyntheticFaces[lid] = true;
            pipeline.PaintPickedLids();
            Assert.AreSame(mask, pipeline.SyntheticMaskMesh);
            Assert.AreNotEqual(before, mask.colors[lid * 3]);
            Assert.AreNotEqual(paint, pipeline.SyntheticPaint);
            // The regions measured by the stage come back with the lids.
            var regions = node.syntheticRegions; var whole = node.simplified;
            var edit = pipeline.RemoveSelectedSyntheticFaces();
            while (!edit.IsCompleted) yield return null;
            Assert.IsTrue(edit.Result);
            Assert.AreEqual(whole.TriangleCount - 1, node.simplified.TriangleCount);
            Assert.AreEqual(node.simplified.TriangleCount, node.simplifiedMesh.triangles.Length / 3);
            Assert.AreEqual(node.simplified.TriangleCount, pipeline.SyntheticMaskMesh.triangles.Length / 3);
            edit = pipeline.RestoreSyntheticFaces();
            while (!edit.IsCompleted) yield return null;
            Assert.IsTrue(edit.Result);
            Assert.AreSame(whole, node.simplified); Assert.AreSame(regions, node.syntheticRegions);
        }

        [UnityTest]
        public IEnumerator LightmapRegionsReadOverFramesAreTheOnesReadAtOnce()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) Assert.Ignore("Requires a graphics-enabled Editor");
            var texture = new Texture2D(8, 8, TextureFormat.RGBAFloat, false, true); made.Add(texture);
            texture.SetPixels(Enumerable.Range(0, 64).Select(i => new Color(i * .1f, 1 - i * .01f, i % 8, 1)).ToArray()); texture.Apply();
            var direction = new Texture2D(8, 8, TextureFormat.RGBA32, false, true); made.Add(direction);
            direction.SetPixels(Enumerable.Range(0, 64).Select(i => new Color(i / 64f, .5f, 1 - i / 64f, 1)).ToArray()); direction.Apply();
            var refs = Enumerable.Range(0, 4).Select(i => new RemeshSource.LightmapRef {
                color = texture, direction = i > 1 ? direction : null, scaleOffset = new Vector4(.5f, .5f, (i & 1) * .5f, (i >> 1) * .5f) }).ToArray();
            var atOnce = new RemeshSource { lightmapRefs = refs }; var stepped = new RemeshSource { lightmapRefs = refs };
            atOnce.ReadLightmaps();
            var read = stepped.ReadLightmapsAsync(default);
            while (!read.IsCompleted) yield return null;
            Assert.IsFalse(read.IsFaulted, read.Exception?.ToString());
            Assert.AreEqual(refs.Length, stepped.lightmaps.Length);
            for (int i = 0; i < refs.Length; ++i) {
                Assert.AreEqual(atOnce.lightmaps[i].st, stepped.lightmaps[i].st);
                CollectionAssert.AreEqual(atOnce.lightmaps[i].pixels, stepped.lightmaps[i].pixels);
                Assert.AreEqual(i > 1, stepped.lightmaps[i].hasDir);
                CollectionAssert.AreEqual(atOnce.lightmaps[i].dirPixels, stepped.lightmaps[i].dirPixels);
            }
            // The first region, the left bottom quarter of the map with a texel around it, holds what the map holds there, as linear light.
            var region = atOnce.lightmaps[0]; var there = texture.GetPixels(0, 0, region.width, region.height);
            for (int i = 0; i < there.Length; ++i) {
                Color light = QualitySettings.activeColorSpace == ColorSpace.Gamma ? there[i].linear : there[i];
                Vector4 difference = light - region.pixels[i];
                Assert.Less(difference.magnitude, .02f * Mathf.Max(1, light.maxColorComponent), $"texel {i}: {region.pixels[i]} for {light}");
            }
            // Without asynchronous readback these few regions are there before anyone can cancel.
            if (!SystemInfo.supportsAsyncGPUReadback) yield break;
            using var cancellation = new System.Threading.CancellationTokenSource();
            var cancelled = new RemeshSource { lightmapRefs = refs }; read = cancelled.ReadLightmapsAsync(cancellation.Token);
            cancellation.Cancel();
            while (!read.IsCompleted) yield return null;
            Assert.IsTrue(read.IsCanceled, read.Exception?.ToString()); Assert.IsNull(cancelled.lightmaps);
        }
    }
}
