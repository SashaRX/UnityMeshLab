using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public class UvTransferInputTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        string folder, path;
        GameObject root;
        UvToolContext ctx;
        UvTransferWorkflow workflow;
        Vector3[] positions;
        Vector2[] uv;
        byte[] fileBytes;

        [SetUp]
        public void CreateImportedFbx()
        {
            folder = "Assets/MeshLabUvInput_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring(7));
            path = folder + "/Input.fbx";
            File.WriteAllText(path, Fbx);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            SetImport(ModelImporterMeshCompression.Off, false, false);
            var mesh = Imported();
            positions = Corners(mesh); uv = UvCorners(mesh);
            fileBytes = File.ReadAllBytes(path);
            root = new GameObject("UV input test");
            var filter = root.AddComponent<MeshFilter>(); filter.sharedMesh = mesh;
            var renderer = root.AddComponent<MeshRenderer>();
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, new Renderer[] { renderer }) });
            ctx = new UvToolContext { LodGroup = group };
            ctx.MeshEntries.Add(new MeshEntry { fbxMesh = mesh, originalMesh = mesh, meshFilter = filter, renderer = renderer });
            workflow = new UvTransferWorkflow();
            typeof(UvTransferWorkflow).GetField("ctx", Private).SetValue(workflow, ctx);
        }

        [TearDown]
        public void Cleanup()
        {
            if (ctx != null)
                foreach (var entry in ctx.MeshEntries)
                {
                    if (entry.repackedMesh) Object.DestroyImmediate(entry.repackedMesh);
                    if (entry.transferredMesh) Object.DestroyImmediate(entry.transferredMesh);
                    if (entry.originalMesh && entry.originalMesh != entry.fbxMesh) Object.DestroyImmediate(entry.originalMesh);
                }
            if (root) Object.DestroyImmediate(root);
            // Both are kept in the project's user settings.
            UvTransferInputPreparation.Keep(new[] { path });
            UvTransferTriedImports.Forget(new[] { path });
            if (folder != null) AssetDatabase.DeleteAsset(folder);
        }

        void SetImport(ModelImporterMeshCompression compression, bool optimize, bool weld)
        {
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.meshCompression = compression;
            importer.meshOptimizationFlags = optimize ? MeshOptimizationFlags.Everything : 0;
            importer.weldVertices = weld;
            importer.isReadable = true;
            importer.generateSecondaryUV = false;
            importer.importNormals = ModelImporterNormals.Import;
            importer.importTangents = ModelImporterTangents.CalculateMikk;
            importer.SaveAndReimport();
        }

        Mesh Imported() => AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single();
        static Vector3[] Corners(Mesh mesh) => mesh.triangles.Select(i => mesh.vertices[i]).ToArray();
        static Vector2[] UvCorners(Mesh mesh) => mesh.triangles.Select(i => mesh.uv[i]).ToArray();

        void AssertFresh()
        {
            var entry = ctx.MeshEntries[0];
            var imported = Imported();
            Assert.AreSame(imported, entry.fbxMesh);
            CollectionAssert.AreEqual(positions, Corners(imported));
            CollectionAssert.AreEqual(uv, UvCorners(imported));
            CollectionAssert.AreEqual(fileBytes, File.ReadAllBytes(path), "Preparation must not rewrite the FBX.");
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            Assert.AreEqual(ModelImporterMeshCompression.Off, importer.meshCompression);
            Assert.AreEqual(0, (int)importer.meshOptimizationFlags);
            Assert.IsFalse(importer.weldVertices);
            Assert.IsTrue(importer.isReadable);
            Assert.AreEqual(ModelImporterNormals.Import, importer.importNormals);
            Assert.AreEqual(ModelImporterTangents.CalculateMikk, importer.importTangents);
        }

        [TestCase(ModelImporterMeshCompression.Off)]
        [TestCase(ModelImporterMeshCompression.Low)]
        [TestCase(ModelImporterMeshCompression.Medium)]
        [TestCase(ModelImporterMeshCompression.High)]
        public void PreparationRestoresUncompressedFbxCornersAndInvalidatesOwnedResults(ModelImporterMeshCompression compression)
        {
            SetImport(compression, true, true);
            var entry = ctx.MeshEntries[0];
            var working = entry.originalMesh = Object.Instantiate(entry.fbxMesh);
            var packed = entry.repackedMesh = Object.Instantiate(working);
            var transferred = entry.transferredMesh = Object.Instantiate(working);
            entry.meshFilter.sharedMesh = transferred;
            entry.wasEdgeWelded = entry.wasSymmetrySplit = true;
            entry.repackedAtlasWidth = 512;
            ctx.HasRepack = ctx.HasTransfer = true;
            Assert.IsTrue(workflow.PrepareTransferInputs());
            AssertFresh();
            Assert.IsFalse(working); Assert.IsFalse(packed); Assert.IsFalse(transferred);
            Assert.AreSame(entry.fbxMesh, entry.originalMesh);
            Assert.AreSame(entry.fbxMesh, entry.meshFilter.sharedMesh);
            Assert.IsFalse(entry.wasEdgeWelded || entry.wasSymmetrySplit || ctx.HasRepack || ctx.HasTransfer);
            Assert.AreEqual(0, entry.repackedAtlasWidth);
            var freshCopy = entry.originalMesh = MeshAccess.ReadableCopy(entry.fbxMesh);
            Assert.IsFalse(workflow.PrepareTransferInputs(), "Clean imports must preserve completed work.");
            Assert.AreSame(freshCopy, entry.originalMesh);
        }

        [Test]
        public void HighCompressionChangesCornersAndPreparationRestoresTheirPrecision()
        {
            SetImport(ModelImporterMeshCompression.High, false, false);
            var compressed = Imported();
            double positionError = Corners(compressed).Zip(positions, (a, b) => (double)(a - b).magnitude).Max();
            double uvError = UvCorners(compressed).Zip(uv, (a, b) => (double)(a - b).magnitude).Max();
            Assert.Greater(Math.Max(positionError, uvError), 1e-6, "This fixture must actually exercise import quantization.");
            Debug.Log($"UV input compression errors: position={positionError:R}, UV0={uvError:R}");
            Assert.IsTrue(workflow.PrepareTransferInputs());
            AssertFresh();
        }

        [Test]
        public void AnalyzeUsesAReadableFreshCopyWithoutChangingReadWriteSetting()
        {
            SetImport(ModelImporterMeshCompression.High, true, true);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.isReadable = false; importer.SaveAndReimport();
            typeof(UvTransferWorkflow).GetMethod("ExecAnalyzeUv0", Private).Invoke(workflow, null);
            var entry = ctx.MeshEntries[0];
            Assert.IsTrue(entry.originalMesh.isReadable);
            Assert.AreNotSame(entry.fbxMesh, entry.originalMesh);
            CollectionAssert.AreEqual(positions, Corners(entry.originalMesh));
            CollectionAssert.AreEqual(uv, UvCorners(entry.originalMesh));
            Assert.IsFalse(((ModelImporter)AssetImporter.GetAtPath(path)).isReadable);
            Assert.IsFalse(Uv2AssetPostprocessor.uvInputPaths.Contains(path));
        }

        [Test]
        public void ExcludedSubassetOfPreparedFileIsReboundWithoutLosingEntrySelection()
        {
            var entry = ctx.MeshEntries[0];
            var excluded = new MeshEntry { fbxMesh = entry.fbxMesh, originalMesh = entry.fbxMesh, include = false, lodIndex = 2 };
            ctx.MeshEntries.Add(excluded);
            ctx.PreviewLod = 2;
            SetImport(ModelImporterMeshCompression.High, false, false);
            Assert.IsTrue(workflow.PrepareTransferInputs());
            Assert.AreSame(entry, ctx.MeshEntries[0]);
            Assert.AreSame(Imported(), excluded.fbxMesh);
            Assert.AreSame(excluded.fbxMesh, excluded.originalMesh);
            Assert.IsFalse(excluded.include);
            Assert.AreEqual(2, ctx.PreviewLod);
        }

        [Test]
        public void ExcludedFileDoesNotChangeImporterOrWorkingMesh()
        {
            SetImport(ModelImporterMeshCompression.High, true, true);
            var entry = ctx.MeshEntries[0]; entry.include = false;
            var working = entry.originalMesh = Object.Instantiate(entry.fbxMesh);
            Assert.IsFalse(workflow.PrepareTransferInputs());
            Assert.AreSame(working, entry.originalMesh);
            Assert.AreEqual(ModelImporterMeshCompression.High, ((ModelImporter)AssetImporter.GetAtPath(path)).meshCompression);
        }

        [Test]
        public void ImportSettingsTurnedOffForARunCanBePutBack()
        {
            SetImport(ModelImporterMeshCompression.Medium, true, true);
            var optimized = ((ModelImporter)AssetImporter.GetAtPath(path)).meshOptimizationFlags;
            CollectionAssert.IsEmpty(UvTransferInputPreparation.TurnedOffHere(new[] { path }), "no run has touched it");
            Assert.IsTrue(workflow.PrepareTransferInputs());
            CollectionAssert.AreEqual(new[] { path }, UvTransferInputPreparation.TurnedOffHere(new[] { path }));
            Assert.AreEqual("Mesh Compression (Medium), Optimize Mesh, Weld Vertices", UvTransferInputPreparation.TurnedOffWords(path));

            UvTransferInputPreparation.PutBack(path);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            Assert.AreEqual(ModelImporterMeshCompression.Medium, importer.meshCompression);
            Assert.AreEqual(optimized, importer.meshOptimizationFlags);
            Assert.IsTrue(importer.weldVertices);
            CollectionAssert.IsEmpty(UvTransferInputPreparation.TurnedOffHere(new[] { path }), "nothing left to put back");
        }

        [Test]
        public void GenerateLightmapUvsTurnedOffForANewUv2IsPutBackAfterARestartToo()
        {
            void Generate(bool on)
            {
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.generateSecondaryUV = on;
                importer.SaveAndReimport();
            }
            UvTransferInputPreparation.Remember(path, (ModelImporter)AssetImporter.GetAtPath(path), generateUv2: true);
            Assert.IsEmpty(UvTransferInputPreparation.TurnedOffWords(path), "nothing was on");
            Generate(true);
            UvTransferInputPreparation.Remember(path, (ModelImporter)AssetImporter.GetAtPath(path), generateUv2: true);
            Assert.IsEmpty(UvTransferInputPreparation.TurnedOffWords(path), "not turned off yet");
            Generate(false);

            // The script domain starts empty after a restart: what is known then is what the settings file holds.
            typeof(UvTransferInputPreparation).GetField("memory", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, null);
            Assert.AreEqual("Generate Lightmap UVs", UvTransferInputPreparation.TurnedOffWords(path));
            UvTransferInputPreparation.PutBack(path);
            Assert.IsTrue(((ModelImporter)AssetImporter.GetAtPath(path)).generateSecondaryUV);
            Assert.IsEmpty(UvTransferInputPreparation.TurnedOffWords(path), "nothing left to put back");
        }

        [Test]
        public void ASettingTurnedOnAgainByHandIsLeftAsItIs()
        {
            SetImport(ModelImporterMeshCompression.High, false, true);
            Assert.IsTrue(workflow.PrepareTransferInputs());
            Assert.AreEqual("Mesh Compression (High), Weld Vertices", UvTransferInputPreparation.TurnedOffWords(path));
            SetImport(ModelImporterMeshCompression.Low, false, false);
            Assert.AreEqual("Weld Vertices", UvTransferInputPreparation.TurnedOffWords(path));
            UvTransferInputPreparation.PutBack(path);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            Assert.AreEqual(ModelImporterMeshCompression.Low, importer.meshCompression, "the user's own choice since");
            Assert.IsTrue(importer.weldVertices);
        }

        [Test]
        public void ATriedUv2IsKnownUntilTheFilesNextImport()
        {
            void Import() => AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            Assert.IsFalse(UvTransferTriedImports.Holds(path));
            UvTransferTriedImports.Try(new[] { path }, Import);
            Assert.IsTrue(UvTransferTriedImports.Holds(path), "the import that puts it on keeps it");
            Import();
            Assert.IsFalse(UvTransferTriedImports.Holds(path), "any other import takes it off");
        }

        [Test]
        public void WhatWasTriedIsKeptAsLongAsTheImportThatShowsIt()
        {
            var entries = new System.Collections.Generic.List<MeshUv2Entry> { new MeshUv2Entry { meshName = "Part_LOD0", uv2 = new[] { new Vector2(.25f, .5f) } } };
            UvTransferTriedImports.KeepEntries(path, entries);
            Assert.IsEmpty(UvTransferTriedImports.Entries(path), "nothing is on the model outside a try");
            UvTransferTriedImports.Try(new[] { path }, () => UvTransferTriedImports.KeepEntries(path, entries));
            var kept = UvTransferTriedImports.Entries(path).Single();
            Assert.AreEqual("Part_LOD0", kept.meshName);
            CollectionAssert.AreEqual(entries[0].uv2, kept.uv2);

            UvTransferTriedImports.Forget(new[] { path });
            Assert.IsEmpty(UvTransferTriedImports.Entries(path));
            UvTransferTriedImports.Try(new[] { path }, () => { });
            Assert.IsEmpty(UvTransferTriedImports.Entries(path), "the next try starts from nothing");
        }

        [Test]
        public void ATriedUv2IsAnEditForASaveIntoTheFbx()
        {
            var entry = ctx.MeshEntries[0];
            entry.hasExistingUv2 = true;
            var read = typeof(UvTransferWorkflow).GetMethod("ReadUv2Place", Private);
            read.Invoke(workflow, null);
            Assert.AreEqual(FbxExportIntent.None, entry.writtenChannels, "a UV2 the file holds is no edit");
            UvTransferTriedImports.Try(new[] { path }, () => { });
            try
            {
                read.Invoke(workflow, null);
                Assert.AreEqual(FbxExportIntent.UV1, entry.writtenChannels, "the asset mesh holds what its file does not");
            }
            finally { UvTransferTriedImports.Forget(new[] { path }); }
        }

        [TestCase("ExecAnalyzeUv0")]
        [TestCase("ExecMeshOptimize")]
        [TestCase("ExecWeldUv0")]
        [TestCase("ExecSymmetrySplit")]
        [TestCase("ExecRepackImpl")]
        public void IndependentStagePreparesInputsBeforeReadingGeometry(string method)
        {
            SetImport(ModelImporterMeshCompression.High, true, true);
            object[] args;
            switch (method)
            {
                case "ExecWeldUv0": args = new object[] { false }; break;
                case "ExecSymmetrySplit": args = new object[] { true, .1f }; break;
                case "ExecRepackImpl": args = new object[] { ctx.MeshEntries, false }; break;
                default: args = Array.Empty<object>(); break;
            }
            var result = typeof(UvTransferWorkflow).GetMethod(method, Private).Invoke(workflow, args);
            if (result is Task task) task.GetAwaiter().GetResult();
            AssertFresh();
        }

        [TestCase("ExecTransferAllImpl", false)]
        [TestCase("ExecTransferLodImpl", true)]
        public void TransferStopsAfterReimportInsteadOfReusingAStaleAtlas(string method, bool singleLod)
        {
            SetImport(ModelImporterMeshCompression.High, false, false);
            var packed = ctx.MeshEntries[0].repackedMesh = Object.Instantiate(ctx.MeshEntries[0].fbxMesh);
            ctx.HasRepack = true;
            var args = singleLod ? new object[] { 1, false } : new object[] { false };
            var task = (Task)typeof(UvTransferWorkflow).GetMethod(method, Private).Invoke(workflow, args);
            var error = Assert.Throws<InvalidOperationException>(() => task.GetAwaiter().GetResult());
            StringAssert.Contains("Make Lightmap UVs", error.Message);
            Assert.IsFalse(packed); Assert.IsFalse(ctx.HasTransfer || ctx.HasRepack);
            AssertFresh();
        }

        [Test]
        public void FullPipelinePreparesCompressedSourceAndCompletesRepack()
        {
            SetImport(ModelImporterMeshCompression.High, true, true);
            ctx.AtlasResolution = 128;
            var task = (Task)typeof(UvTransferWorkflow).GetMethod("ExecFullPipelineImpl", Private)
                .Invoke(workflow, new object[] { "Compressed FBX regression", false });
            task.GetAwaiter().GetResult();
            AssertFresh();
            Assert.IsTrue(ctx.HasRepack);
            Assert.IsNotNull(ctx.MeshEntries[0].repackedMesh);
        }

        /// <summary>
        /// Analyze and the weld run inside the run's own operation: they can be cancelled, and nothing else starts on
        /// the meshes meanwhile. A run stopped there leaves the file's meshes, not some of them welded.
        /// </summary>
        [UnityTest]
        public IEnumerator ACancelBeforeThePackPutsTheFilesMeshesBack(
            [Values("Check Texture UVs (UV0)", "Join False Seams")] string stage)
        {
            var entry = ctx.MeshEntries[0];
            var imported = entry.fbxMesh;
            string busy = null;
            bool cancelable = false;
            void CancelInTheStage()
            {
                // The end of the run is told too, with the request cleared and the last stage still named.
                if (!UvProgress.IsActive || UvProgress.CancelRequested || UvProgress.Current.phase != stage) return;
                busy = UiJob.BusyReason;
                cancelable = UvProgress.CancelableNow;
                UvProgress.RequestCancel();
            }
            UvProgress.OnChanged += CancelInTheStage;
            Task<bool> run;
            try
            {
                run = (Task<bool>)typeof(UvTransferWorkflow).GetMethod("ExecFullPipelineImpl", Private)
                    .Invoke(workflow, new object[] { "Cancelled before the pack", true });
                while (!run.IsCompleted) yield return null;
            }
            finally { UvProgress.OnChanged -= CancelInTheStage; }
            Assert.IsTrue(cancelable, "The strip has no Cancel during the stage.");
            Assert.IsNotNull(busy, "Another tab's job or a save would start on half-welded meshes.");
            Assert.IsFalse(run.GetAwaiter().GetResult(), "The run went on after the Cancel.");
            Assert.IsTrue((bool)typeof(UvTransferWorkflow).GetField("fullPipelineCancelled", Private).GetValue(workflow));
            Assert.IsFalse(UvProgress.IsActive, "The run ends the operation it began.");
            Assert.AreSame(imported, entry.originalMesh);
            Assert.IsFalse(entry.wasEdgeWelded || entry.repackedMesh);
            var outcome = (Array)typeof(UvTransferWorkflow).GetField("stageOutcome", Private).GetValue(workflow);
            for (int i = 1; i < outcome.Length; i++)
                Assert.AreNotEqual("Running", outcome.GetValue(i).ToString(), "stage " + i);
        }

        static bool CaptureIsWhole() => DiagnosticResults.TryGet(DiagnosticGroup.Capture, out var told) && told.path == TransferCaseCapture.LastManifest;

        [UnityTest]
        public IEnumerator ARunKeepsTheNewUv2OfALodThatIsNotTicked([Values(false, true)] bool captured)
        {
            var near = ctx.MeshEntries[0];
            near.meshGroupKey = "Part";
            var lod1 = new GameObject("Part_LOD1");
            lod1.transform.SetParent(root.transform, false);
            var filter = lod1.AddComponent<MeshFilter>(); filter.sharedMesh = near.fbxMesh;
            var made = Object.Instantiate(near.fbxMesh);
            var far = new MeshEntry
            {
                lodIndex = 1, meshGroupKey = "Part", fbxMesh = near.fbxMesh, originalMesh = near.fbxMesh, meshFilter = filter,
                renderer = lod1.AddComponent<MeshRenderer>(), transferredMesh = made, include = false,
            };
            ctx.MeshEntries.Add(far);
            ctx.AtlasResolution = 128;
            string before = TransferCaseCapture.LastManifest;
            try
            {
                var run = (Task)typeof(UvTransferWorkflow).GetMethod(captured ? "ExecCapturedRunAsync" : "ExecRunPipelineAsync", Private).Invoke(workflow, null);
                while (!run.IsCompleted) yield return null;
                run.GetAwaiter().GetResult();
                if (captured)
                {
                    Assert.AreNotEqual(before, TransferCaseCapture.LastManifest, "the run wrote a capture");
                    // The run does not wait for the package's commit: the manifest is written once more when it is known.
                    double deadline = EditorApplication.timeSinceStartup + 60;
                    while (!CaptureIsWhole() && EditorApplication.timeSinceStartup < deadline) yield return null;
                    Assert.IsTrue(CaptureIsWhole(), "the capture is said to be there");
                    var manifest = JsonUtility.FromJson<TransferCaseCapture.Manifest>(File.ReadAllText(TransferCaseCapture.LastManifest));
                    var stage = TransferCaseCapture.ReadDetails<TransferCaseCapture.Stage>(Path.GetDirectoryName(TransferCaseCapture.LastManifest), manifest.stages[0].details);
                    CollectionAssert.AreEqual(new[] { 0 }, stage.meshes.Select(m => m.lod), "of the ticked LOD alone");
                }
            }
            finally
            {
                // The capture of whoever runs the tests stays the last one.
                string mine = TransferCaseCapture.LastManifest;
                TransferCaseCapture.LastManifest = before;
                if (mine != before) Directory.Delete(Path.GetDirectoryName(mine), true);
            }
            Assert.IsFalse(ctx.CaptureNextTransfer);
            Assert.IsTrue(near.repackedMesh, "the ticked LOD is made anew");
            Assert.IsTrue(made, "the one not ticked keeps the UV2 it has");
            Assert.AreSame(made, far.transferredMesh);
            Assert.IsTrue(ctx.HasTransfer, "and it is still there to save");
            Assert.IsFalse(far.include);
            Assert.Greater(near.uv2Run, far.uv2Run, "a save tells the newer UV2 of the mesh by its run");
        }

        [Test]
        public void ACapturedRunIsRefusedForWhatHoldsMakeLightmapUvs()
        {
            ctx.MeshEntries[0].include = false;
            var refused = Assert.Throws<InvalidOperationException>(() => workflow.RunCapturedPipeline());
            Assert.AreEqual("LOD0 is not ticked, and the layout is made from it. Tick it in Fine-tuning ▸ LODs to work on.", refused.Message);
            Assert.IsFalse(ctx.CaptureNextTransfer, "no capture is left armed for a later run");
        }

        [Test]
        public void FullPipelineWithoutLodGroupBuildsANewUv2()
        {
            Object.DestroyImmediate(root.GetComponent<LODGroup>());
            var mesh = ctx.MeshEntries[0].fbxMesh;
            ctx = new UvToolContext();
            ctx.RefreshStandalone(root.GetComponent<MeshRenderer>());
            typeof(UvTransferWorkflow).GetField("ctx", Private).SetValue(workflow, ctx);
            Assert.IsTrue(ctx.StandaloneMesh);
            Assert.IsNull(ctx.LodGroup);
            Assert.AreSame(mesh, ctx.MeshEntries[0].fbxMesh);
            ctx.AtlasResolution = 128;
            var task = (Task)typeof(UvTransferWorkflow).GetMethod("ExecFullPipelineImpl", Private)
                .Invoke(workflow, new object[] { "Without LODGroup", false });
            task.GetAwaiter().GetResult();
            Assert.IsTrue(ctx.HasRepack);
            Assert.IsFalse(ctx.HasTransfer);
            var packed = ctx.MeshEntries[0].repackedMesh;
            Assert.IsNotNull(packed);
            var uv2 = packed.uv2;
            Assert.AreEqual(packed.vertexCount, uv2.Length);
            foreach (var uv in uv2)
                Assert.That(uv.x >= 0f && uv.x <= 1f && uv.y >= 0f && uv.y <= 1f, "UV2 inside the atlas: " + uv);
            CollectionAssert.AreEqual(fileBytes, File.ReadAllBytes(path), "The run does not write the FBX.");
        }

        // A real ASCII FBX fixture, independent of the optional FBX Exporter package.
        const string Fbx = @"; FBX 7.4.0 project file
FBXHeaderExtension: {
    FBXHeaderVersion: 1003
    FBXVersion: 7400
}
GlobalSettings: {
    Version: 1000
    Properties70: {
        P: ""UpAxis"", ""int"", ""Integer"", """", 1
        P: ""UpAxisSign"", ""int"", ""Integer"", """", 1
        P: ""FrontAxis"", ""int"", ""Integer"", """", 2
        P: ""FrontAxisSign"", ""int"", ""Integer"", """", -1
        P: ""CoordAxis"", ""int"", ""Integer"", """", 0
        P: ""CoordAxisSign"", ""int"", ""Integer"", """", 1
        P: ""UnitScaleFactor"", ""double"", ""Number"", """", 100
    }
}
Definitions: {
    Version: 100
    Count: 2
    ObjectType: ""Model"" {
        Count: 1
    }
    ObjectType: ""Geometry"" {
        Count: 1
    }
}
Objects: {
    Geometry: 100, ""Geometry::Part_LOD0"", ""Mesh"" {
        Vertices: *9 {
            a: 0.123456789,0.234567891,0,1.135791113,0.345678912,0,0.246813579,1.987654321,0
        }
        PolygonVertexIndex: *3 {
            a: 0,1,-3
        }
        GeometryVersion: 124
        LayerElementNormal: 0 {
            Version: 101
            Name: """"
            MappingInformationType: ""ByPolygonVertex""
            ReferenceInformationType: ""Direct""
            Normals: *9 {
                a: 0,0,1,0,0,1,0,0,1
            }
        }
        LayerElementUV: 0 {
            Version: 101
            Name: ""map1""
            MappingInformationType: ""ByPolygonVertex""
            ReferenceInformationType: ""Direct""
            UV: *6 {
                a: 0.123456789,0.234567891,0.987654321,0.345678912,0.246813579,0.876543219
            }
        }
        Layer: 0 {
            Version: 100
            LayerElement: {
                Type: ""LayerElementNormal""
                TypedIndex: 0
            }
            LayerElement: {
                Type: ""LayerElementUV""
                TypedIndex: 0
            }
        }
    }
    Model: 200, ""Model::Part_LOD0"", ""Mesh"" {
        Version: 232
        Properties70: {
            P: ""Lcl Translation"", ""Lcl Translation"", """", ""A"",0,0,0
            P: ""Lcl Rotation"", ""Lcl Rotation"", """", ""A"",0,0,0
            P: ""Lcl Scaling"", ""Lcl Scaling"", """", ""A"",1,1,1
        }
        Shading: T
        Culling: ""CullingOff""
    }
}
Connections: {
    C: ""OO"",100,200
    C: ""OO"",200,0
}
";
    }
}
