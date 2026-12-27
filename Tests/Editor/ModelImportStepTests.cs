// ModelImportStepTests.cs — Mesh Lab installed in a project without sidecars is no part of the import of its models: Unity
// would import every one of them again as it comes, is updated or goes.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public sealed class ModelImportStepTests
    {
        const string Folder = "Assets/MeshLabImportStepTests";
        const string PackageAssemblies = "SashaRX.UnityMeshLab.", TestAssemblies = PackageAssemblies + "Tests.";
        readonly List<Object> owned = new List<Object>();
        bool sidecarMode;

        [SetUp]
        public void SidecarsOff()
        {
            sidecarMode = PostprocessorDefineManager.IsEnabled();
            if (sidecarMode) PostprocessorDefineManager.SetEnabled(false);
        }

        [TearDown]
        public void Cleanup()
        {
            if (sidecarMode != PostprocessorDefineManager.IsEnabled()) PostprocessorDefineManager.SetEnabled(sidecarMode);
            foreach (var item in owned) if (item != null && !EditorUtility.IsPersistent(item)) Object.DestroyImmediate(item);
            owned.Clear();
            AssetDatabase.DeleteAsset(Folder);
        }

#if !MESHLAB_SIDECAR_IMPORT
        // OnPreprocessAsset is the one callback of an import that Unity leaves out of what the import depends on
        // (AssetPostprocessingInternal.k_NonAutomaticDependencyMethods), and OnPostprocessAllAssets is static.
        [Test]
        public void NoClassOfThePackageHasAMethodThatUnityMakesPartOfAnImport()
        {
            var methods = TypeCache.GetTypesDerivedFrom<AssetPostprocessor>()
                .Where(type => type.Assembly.GetName().Name.StartsWith(PackageAssemblies, StringComparison.Ordinal)
                    && !type.Assembly.GetName().Name.StartsWith(TestAssemblies, StringComparison.Ordinal))
                .SelectMany(type => type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                .Where(method => method.Name.StartsWith("OnPre", StringComparison.Ordinal) || method.Name.StartsWith("OnPost", StringComparison.Ordinal)
                    || method.Name.StartsWith("OnAssign", StringComparison.Ordinal))
                .Where(method => method.Name != "OnPreprocessAsset")
                .Select(method => method.DeclaringType + "." + method.Name);
            CollectionAssert.IsEmpty(methods, "each makes Unity import every model (or texture) of a project again as Mesh Lab is installed");
        }

        // The words Unity itself makes a hash of for each kind of importer: with another hash, it imports every such asset.
        [TestCase("GetMeshProcessorsHashString")]
        [TestCase("GetPrefabProcessorsHashString")]
        [TestCase("GetTexture2DProcessorsHashString")]
        [TestCase("GetTexturePreProcessorsHashString")]
        public void WhatUnityHashesForAnImportDoesNotNameMeshLab(string of)
        {
            var words = typeof(AssetPostprocessor).Assembly.GetType("UnityEditor.AssetPostprocessingInternal")
                ?.GetMethod(of, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assume.That(words, Is.Not.Null, "another Unity names it otherwise");
            string hashed = (string)words.Invoke(null, null);
            // The tests' own postprocessor for models shows that the words are read right.
            if (of == "GetMeshProcessorsHashString") StringAssert.Contains(nameof(SidecarImportForTests), hashed);
            foreach (string part in hashed.Split('|').Where(part => part.Contains("MeshLab")))
                StringAssert.Contains("MeshLab.Tests.", part);
        }

        [Test]
        public void TheCodeOfAProjectWithoutSidecarsHasNoStep() => Assert.IsFalse(PostprocessorDefineManager.InModelImport);
#endif

        [Test]
        public void TheDefineJoinsTheProjectsOwnAndLeavesThemAsTheyWere()
        {
            var own = new[] { "MY_GAME", "OTHER" };
            const string symbol = PostprocessorDefineManager.Symbol;
            var on = PostprocessorDefineManager.With(own, symbol, true);
            CollectionAssert.AreEqual(new[] { "MY_GAME", "OTHER", symbol }, on);
            Assert.AreSame(on, PostprocessorDefineManager.With(on, symbol, true), "there already: nothing to write");
            CollectionAssert.AreEqual(own, PostprocessorDefineManager.With(on, symbol, false));
            Assert.AreSame(own, PostprocessorDefineManager.With(own, symbol, false));
        }

        // ── Without the step ──

        // A square of quads and one of triangles, as a model with Keep Quads on and Read/Write off, its import's default.
        string Model()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "MeshLabImportStepTests");
            var mesh = new Mesh { name = "Squares" }; owned.Add(mesh);
            var corners = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up };
            mesh.vertices = corners.Concat(corners.Select(corner => corner + Vector3.right * 2f)).ToArray();
            mesh.uv = corners.Concat(corners).Select(corner => (Vector2)corner).ToArray();
            mesh.subMeshCount = 2;
            mesh.SetIndices(new[] { 0, 1, 2, 3 }, MeshTopology.Quads, 0);
            mesh.SetIndices(new[] { 4, 5, 6, 4, 6, 7 }, MeshTopology.Triangles, 1);
            mesh.RecalculateNormals();
            var root = new GameObject("Squares"); owned.Add(root);
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            var materials = new[] { "A", "B" }.Select(name => new Material(Shader.Find("Standard")) { name = name }).ToArray();
            owned.AddRange(materials);
            root.AddComponent<MeshRenderer>().sharedMaterials = materials;
            string path = Folder + "/Squares.fbx";
            FbxExport.Write(path, root);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.keepQuads = true; importer.isReadable = false; importer.weldVertices = false; importer.generateSecondaryUV = false;
            importer.meshCompression = ModelImporterMeshCompression.Off; importer.meshOptimizationFlags = 0;
            importer.SaveAndReimport();
            return path;
        }

        static Mesh Imported(string path) => AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single();

        static Vector2[] Uv2(string path)
        {
            var read = MeshAccess.Readable(Imported(path), out bool copy);
            try { return read.uv2; }
            finally { if (copy) Object.DestroyImmediate(read); }
        }

        // The entry of a new UV2 for the model's mesh, and the UV2 itself.
        List<MeshUv2Entry> NewUv2(string path, out Vector2[] uv2)
        {
            var file = MeshAccess.ReadableCopy(Imported(path)); owned.Add(file);
            var made = Object.Instantiate(file); owned.Add(made);
            file.name = made.name = Imported(path).name;
            uv2 = made.vertices.Select(at => new Vector2(at.x, at.y) * .2f + Vector2.one * .1f).ToArray();
            made.uv2 = uv2;
            Assert.IsTrue(SidecarStore.TryBuildEntry(new MeshEntry { fbxMesh = file, originalMesh = file }, made, false, SidecarStore.AoUvTarget.None, out var entry));
            return new List<MeshUv2Entry> { entry };
        }

        static void AssertUv2(Vector2[] expected, Vector2[] shown)
        {
            Assert.AreEqual(expected.Length, shown.Length);
            for (int i = 0; i < expected.Length; i++) Assert.Less(Vector2.Distance(expected[i], shown[i]), 1e-4f, "vertex " + i);
        }

        [Test]
        public void AUv2ForOneImportIsOnTheModelUntilTheNext()
        {
            string path = Model();
            CollectionAssert.IsEmpty(Uv2(path), "the file holds none");
            var entries = NewUv2(path, out var uv2);
            var before = Imported(path);
            Assert.IsFalse(before.isReadable);
            Uv2ForOneImport.Give(path, entries);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            Assert.IsFalse(Uv2ForOneImport.Waits(path), "taken by the import");
            AssertUv2(uv2, Uv2(path));
            var shown = Imported(path);
            CollectionAssert.AreEquivalent(new[] { MeshTopology.Quads, MeshTopology.Triangles },
                Enumerable.Range(0, shown.subMeshCount).Select(shown.GetTopology), "its quads stay quads");
            Assert.IsFalse(EditorUtility.IsDirty(shown), "there is no file to save it to");
            Assert.IsFalse(SidecarStore.Exists(path));

            // As Unity does when another scene is opened.
            EditorUtility.UnloadUnusedAssetsImmediate(true);
            AssertUv2(uv2, Uv2(path));

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            CollectionAssert.IsEmpty(Uv2(path), "the model as its file has it");
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        [Test]
        public void OneImportUv2ExplicitlySavedSurvivesTheNextImport()
        {
            string path = Model();
            var entries = NewUv2(path, out var expected);
            var request = Uv2ForOneImport.Give(path, entries);
            try
            {
                ModelImportPass.Run("try", 1, () => AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate));
                Assert.IsTrue(request.applied);
                var mesh = Imported(path);
                // MarkTriedUv2 names the otherwise clean, Read/Write-disabled asset as an edit.
                var entry = new MeshEntry { fbxMesh = mesh, originalMesh = mesh, writtenChannels = FbxExportIntent.UV1 };
                Assert.IsTrue(FbxChannelWrite.Write(path, new[] { entry }, FbxExportIntent.UV1, null, null));
                Assert.IsFalse(Uv2ForOneImport.Waits(path));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                Assert.IsFalse(SidecarStore.Exists(path));
                AssertUv2(expected, Uv2(path));
            }
            finally { Uv2ForOneImport.Give(path, null); }
        }
#endif

        [Test]
        public void ARawReadOnTheWayLeavesTheUv2Waiting()
        {
            string path = Model();
            var entries = NewUv2(path, out var uv2);
            Uv2ForOneImport.Give(path, entries);
            try
            {
                FbxExport.ReimportWithoutSidecars(path, () => AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate));
                CollectionAssert.IsEmpty(Uv2(path), "read as the file has it");
                Assert.IsTrue(Uv2ForOneImport.Waits(path));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                AssertUv2(uv2, Uv2(path));
            }
            finally { Uv2ForOneImport.Give(path, null); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ARejectedPreviewNeverReportsSuccess(bool partial)
        {
            string path = Model();
            var entries = NewUv2(path, out _);
            if (!partial) entries.Clear();
            entries.Add(new MeshUv2Entry { meshName = "Missing", uv2 = new[] { Vector2.zero } });
            var groups = new Dictionary<string, List<MeshUv2Entry>> { [path] = entries };
            var error = Assert.Throws<InvalidOperationException>(() => MeshAssetOperations.ImportPreviews(groups, Array.Empty<string>()));
            StringAssert.Contains(path, error.Message);
            Assert.IsFalse(Uv2ForOneImport.Waits(path));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            CollectionAssert.IsEmpty(Uv2(path));
        }

        [Test]
        public void AnotherScriptReloadResumesTheRemainingModelsOnly()
        {
            string first = Model(), second = Folder + "/More.fbx";
            Assert.IsTrue(AssetDatabase.CopyAsset(first, second));
            string[] paths = { first, second };
            try
            {
                using (UvTransferTriedImports.Begin(paths))
                    foreach (string path in paths) UvTransferTriedImports.KeepEntries(path, NewUv2(path, out _));
                string done;
                using (var pass = UvTransferTriedImports.PutBackSteps())
                {
                    Assert.IsTrue(pass.MoveNext());
                    done = pass.Current;
                    Assert.IsNotEmpty(Uv2(done));
                }
                // The first iterator was lost with the scripts. Native meshes and SessionState survived.
                using var resumed = UvTransferTriedImports.PutBackSteps();
                Assert.IsTrue(resumed.MoveNext());
                Assert.AreEqual(paths.Single(path => path != done), resumed.Current);
                Assert.IsNotEmpty(Uv2(resumed.Current));
                Assert.IsFalse(resumed.MoveNext());
            }
            finally { UvTransferTriedImports.Forget(paths); }
        }

        // An editor started again reads the meshes from its import cache, without what was tried on them.
        [Test]
        public void WhatWasTriedIsPutOnTheModelAgainAfterARestart()
        {
            string path = Model();
            var entries = NewUv2(path, out var uv2);
            try
            {
                using (UvTransferTriedImports.Begin(new[] { path }))
                {
                    UvTransferTriedImports.KeepEntries(path, entries);
                    // The meshes as the import has them, the try noted: what a new start of the editor finds.
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                }
                CollectionAssert.IsEmpty(Uv2(path));
                Assert.IsTrue(UvTransferTriedImports.Holds(path));
                using (var models = UvTransferTriedImports.PutBackSteps()) while (models.MoveNext()) Assert.AreEqual(path, models.Current);
                AssertUv2(uv2, Uv2(path));
            }
            finally { UvTransferTriedImports.Forget(new[] { path }); }
        }

        [TestCase("missing")]
        [TestCase("duplicate")]
        [TestCase("unnamed")]
        public void ARejectedRestoreLeavesTheOriginalMeshAndCanBeReplaced(string problem)
        {
            string path = Model();
            string[] paths = { path };
            var entries = NewUv2(path, out var expected);
            string name = problem == "missing" ? "Missing" : "";
            if (problem == "duplicate") name = entries[0].meshName;
            entries.Add(new MeshUv2Entry { meshName = name, uv2 = expected });
            var flags = Imported(path).hideFlags;
            try
            {
                using (UvTransferTriedImports.Begin(paths)) UvTransferTriedImports.KeepEntries(path, entries);
                using (var restore = UvTransferTriedImports.PutBackSteps())
                    while (restore.MoveNext()) { }
                CollectionAssert.IsEmpty(Uv2(path), "a valid first entry cannot commit a partial restore");
                Assert.AreEqual(flags, Imported(path).hideFlags);
                Assert.IsFalse(UvTransferTriedImports.Holds(path));
                using (UvTransferTriedImports.Begin(paths))
                {
                    CollectionAssert.IsEmpty(UvTransferTriedImports.Entries(path));
                    entries.RemoveAt(1);
                    Uv2ForOneImport.Give(path, entries);
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                    UvTransferTriedImports.KeepEntries(path, entries);
                }
                Assert.IsTrue(UvTransferTriedImports.Holds(path));
                AssertUv2(expected, Uv2(path));
            }
            finally
            {
                Uv2ForOneImport.Give(path, null);
                UvTransferTriedImports.Forget(paths);
            }
        }

        [Test]
        public void StartupDoesNotChangeTheRawMeshDuringATry()
        {
            string path = Model();
            string[] paths = { path };
            var entries = NewUv2(path, out var expected);
            try
            {
                using var restore = UvTransferTriedImports.PutBackSteps();
                using (UvTransferTriedImports.Begin(paths))
                {
                    UvTransferTriedImports.KeepEntries(path, entries);
                    Assert.IsTrue(UvTransferTriedImports.AdvanceRestore(restore));
                    CollectionAssert.IsEmpty(Uv2(path));
                }
                Assert.IsTrue(UvTransferTriedImports.AdvanceRestore(restore));
                Assert.AreEqual(path, restore.Current);
                AssertUv2(expected, Uv2(path));
            }
            finally { UvTransferTriedImports.Forget(paths); }
        }

        [Test]
        public void RetainedImportStepRefreshesOnlyFilesWithSavedUvs()
        {
            string path = Model(), other = Folder + "/Other.fbx";
            Assert.IsTrue(AssetDatabase.CopyAsset(path, other));
            byte[] before = File.ReadAllBytes(path);
            SidecarStore.SaveEntries(path, NewUv2(path, out var expected));
            var collision = SidecarStore.LoadOrCreate(other);
            collision.collisionAtRoot.Add("Test_COL");
            SidecarStore.Save(collision);
            var models = new List<string>();
            var sidecars = new[] { SidecarStore.PathFor(path), SidecarStore.PathFor(other) };
            Assert.AreEqual(1, PostprocessorDefineManager.InspectSidecars(sidecars, models));
            CollectionAssert.AreEqual(new[] { path }, models);
            // Exercise the retained postprocessor. The default test assembly supplies its stand-in without the define.
            foreach (bool on in new[] { true, false, true })
            {
                PostprocessorDefineManager.SetEnabled(on);
                ModelReimport.ImportTogether("Sidecar test", models);
                if (on) AssertUv2(expected, Uv2(path));
                else CollectionAssert.IsEmpty(Uv2(path));
                Assert.AreEqual(1, SidecarStore.Load(path).entries.Count);
                CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            }
        }

        // Run on First Import hears of a model with no step in its import.
        [Test]
        public void AModelNewToTheProjectIsNotedAndAReimportIsNot()
        {
            string path = Model(), copy = Folder + "/New.fbx";
            string note = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Library", "MeshLabPrepareOnImport", Hash128.Compute(copy) + ".txt");
            try
            {
                File.Copy(path, copy);
                AssetDatabase.ImportAsset(copy, ImportAssetOptions.ForceSynchronousImport);
                Assert.IsTrue(PrepareOnImport.IsPending(copy));
                File.Delete(note);
                AssetDatabase.ImportAsset(copy, ImportAssetOptions.ForceUpdate);
                Assert.IsFalse(PrepareOnImport.IsPending(copy));
            }
            finally { File.Delete(note); }
        }
    }
}
