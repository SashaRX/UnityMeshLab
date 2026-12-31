using System;
using System.Collections.Generic;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public sealed class ToolAssetSaveTests
    {
        const string Folder = "Assets/MeshLabToolSaveTests";
        readonly List<Object> owned = new List<Object>();
        bool previousSidecarMode;
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
        static void Set(object target, string name, object value) => target.GetType().GetField(name, Fields).SetValue(target, value);
        static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, Fields).GetValue(target);

        [SetUp]
        public void RememberSidecarMode() => previousSidecarMode = PostprocessorDefineManager.IsEnabled();

        internal static bool SaveCollisionSidecarFixture(CollisionMeshTool tool)
        {
            var staged = tool.PrepareSidecars();
            if (staged == null) return false;
            try
            {
                foreach (var pair in staged)
                {
                    var data = SidecarStore.LoadOrCreate(pair.Key);
                    data.collisionEntries = new List<CollisionMeshEntry>(pair.Value.collisionEntries);
                    SidecarStore.Save(data);
                }
                return staged.Count > 0;
            }
            finally { foreach (var data in staged.Values) Object.DestroyImmediate(data); }
        }

        Mesh Triangle(string name)
        {
            var mesh = new Mesh { name = name, vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
            mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.up };
            mesh.uv2 = new[] { new Vector2(.1f,.1f), new Vector2(.3f,.1f), new Vector2(.1f,.3f) };
            mesh.colors32 = Enumerable.Repeat(new Color32(20,40,60,255), 3).ToArray();
            mesh.RecalculateNormals(); mesh.RecalculateTangents(); owned.Add(mesh); return mesh;
        }

        [TearDown]
        public void Cleanup()
        {
            if (PostprocessorDefineManager.IsEnabled() != previousSidecarMode) PostprocessorDefineManager.SetEnabled(previousSidecarMode);
            foreach (var item in owned) if (item != null && !EditorUtility.IsPersistent(item)) Object.DestroyImmediate(item);
            owned.Clear();
            if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
        }

        [TestCase(typeof(VertexColorBakingTool))]
        [TestCase(typeof(PrefabBuilderTool))]
        [TestCase(typeof(RemeshBakeTool))]
        [TestCase(typeof(FoliageNormalsTool))]
        [TestCase(typeof(CollisionMeshTool))]
        public void PrivateResultsUseTheSharedFbxSaveAction(Type tool)
        {
            Assert.IsTrue(typeof(IUvToolFbxExport).IsAssignableFrom(tool));
        }

        [Test]
        public void VertexAoSaveUsesComputedValuesWithoutMutatingTheSource()
        {
            var context = new UvToolContext(); var seed = Triangle("Body");
            context.MeshEntries.Add(new MeshEntry { originalMesh = seed, fbxMesh = seed });
            var tool = new VertexColorBakingTool(); Set(tool, "ctx", context);
            Set(tool, "channelType", 0); Set(tool, "channelComp", 0);
            Set(tool, "bakedFinalAO", new Dictionary<Mesh, float[]> { [seed] = new[] { .25f, .5f, .75f } });
            var clones = new List<Mesh>(); var before = seed.colors32;
            try
            {
                var output = tool.SaveEntries(clones).Single().originalMesh;
                Assert.AreNotSame(seed, output);
                Assert.That(output.colors32[0].r, Is.EqualTo(64).Within(1));
                Assert.AreEqual(40, output.colors32[0].g);
                CollectionAssert.AreEqual(before, seed.colors32);
            }
            finally { foreach (var clone in clones) Object.DestroyImmediate(clone); }
        }

        [Test]
        public void ObjectsShowingOneMeshSaveOneCopyOfItAndAFileLeftOutGetsNone()
        {
            var context = new UvToolContext(); Mesh shared = Triangle("Crate"), other = Triangle("Barrel");
            for (int i = 0; i < 3; i++) context.MeshEntries.Add(new MeshEntry { originalMesh = shared, fbxMesh = shared, lodIndex = i });
            var leftOut = new MeshEntry { originalMesh = other, fbxMesh = other };
            context.MeshEntries.Add(leftOut);
            var tool = new VertexColorBakingTool(); Set(tool, "ctx", context);
            Set(tool, "channelType", 0); Set(tool, "channelComp", 0);
            var values = new[] { .25f, .5f, .75f };
            Set(tool, "bakedFinalAO", new Dictionary<Mesh, float[]> { [shared] = values, [other] = values });
            var clones = new List<Mesh>();
            try
            {
                var saved = tool.SaveEntries(clones, entry => entry != leftOut);
                Assert.AreEqual(1, clones.Count, "a copy per object, or one for a file that is not saved");
                CollectionAssert.AreEqual(new[] { 0, 1, 2 }, saved.Select(entry => entry.lodIndex));
                Assert.IsTrue(saved.All(entry => entry.originalMesh == clones[0]), "each object keeps an entry of its own");
                Assert.That(clones[0].colors32[0].r, Is.EqualTo(64).Within(1));
            }
            finally { foreach (var clone in clones) Object.DestroyImmediate(clone); }
        }

        [Test]
        public void CollisionExportRequiresGeneratedResultsAndCannotFallBackAfterClear()
        {
            var context = new UvToolContext();
            context.MeshEntries.Add(new MeshEntry { originalMesh = Triangle("Unrelated") });
            var tool = new CollisionMeshTool(); Set(tool, "ctx", context);
            int writes = 0; context.Assets.BeforeWrite = () => writes++;
            Assert.IsFalse(tool.CanExportFbx);
            tool.ExportFbx(true); tool.ExportFbx(false); Assert.AreEqual(0, writes);
            var generated = Get<List<Mesh>>(tool, "generatedMeshes");
            generated.Add(Triangle("Collision")); Assert.IsFalse(tool.CanExportFbx, "Incomplete collision metadata must also refuse export.");
            generated.Clear(); Assert.IsFalse(tool.CanExportFbx);
            tool.ExportFbx(true); Assert.AreEqual(0, writes);
        }

        // The tab waits for the end of its save, whichever way it comes: a failure is told to it, with the previews back.
        [Test]
        public void AnApplyThatFailsTellsWhoStartedIt()
        {
            var context = new UvToolContext(); var seed = Triangle("Body");
            context.MeshEntries.Add(new MeshEntry { originalMesh = seed, fbxMesh = seed });
            context.Assets.ToolExportPathChooser = (path, intent, overwrite) => path;
            context.Assets.BeforeWrite = () => throw new InvalidOperationException("Injected failure");
            int previewsBack = 0; context.Assets.WriteFinished = () => previewsBack++;
            var ended = new List<(UiJobOutcome outcome, string error)>();
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("Save UV2.*Injected failure"));
            context.Assets.ApplyUv2("Save UV2", null, (outcome, error) => ended.Add((outcome, error?.Message)));
            CollectionAssert.AreEqual(new[] { (UiJobOutcome.Failed, "Injected failure") }, ended);
            Assert.AreEqual(1, previewsBack);
            Assert.IsFalse(context.Assets.Saving);
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        [Test]
        public void ModelReplacementInvalidatesOnlyUvSidecarBeforeFailingFirstImport()
        {
            var source = Source("Replacement");
            var data = SidecarStore.LoadOrCreate(source.path);
            string meshName = source.entry.fbxMesh.name;
            data.Set(meshName, new[] { Vector2.zero, Vector2.right, Vector2.up });
            data.toolSettings = new ToolSettings { saved = true };   // as SaveSettings leaves them
            SidecarStore.Save(data);
            var before = File.ReadAllBytes(source.path);
            int committed = 0, imports = 0;
            var replacement = new GameObject("NewGeometry"); owned.Add(replacement);
            replacement.AddComponent<MeshFilter>().sharedMesh = Triangle("Changed");
            replacement.AddComponent<MeshRenderer>().sharedMaterial = source.instance.GetComponentInChildren<MeshRenderer>().sharedMaterial;
            Assert.Throws<IOException>(() => MeshAssetOperations.WriteModelResult(source.path, replacement,
                Array.Empty<Material>(), false, () => committed++, (path, options) => {
                    ++imports;
                    Assert.IsNull(SidecarStore.Load(path).Find(meshName));
                    throw new IOException("Injected first import failure");
                }));
            Assert.AreEqual(1, committed); Assert.AreEqual(1, imports);
            CollectionAssert.AreNotEqual(before, File.ReadAllBytes(source.path));
            Assert.IsEmpty(SidecarStore.Load(source.path).entries);
            Assert.IsNotNull(SidecarStore.Load(source.path).toolSettings);
        }

        // With Parallel Import on, Unity imports models in import workers, whose domains never saw the editor's
        // static sets: the UV2 handed over for one import is put on the model wherever Unity imported it.
        // Workers run only in an editor with a window that started with Parallel Import on: in batch mode (CI) this
        // checks the batch in the editor's own import.
        [TestCase(false)]
        [TestCase(true)]
        public void TransientReplayReachesTheImportsOfABatch(bool parallel)
        {
            PostprocessorDefineManager.SetEnabled(false);
            var mode = EditorSettings.refreshImportMode;
            var sources = new[] { Source("BatchA"), Source("BatchB"), Source("BatchC") };
            var expected = new Dictionary<string, Vector2[]>();
            static int Held() => Resources.FindObjectsOfTypeAll<Uv2DataAsset>().Count(data => !EditorUtility.IsPersistent(data));
            int heldBefore = Held();
            try
            {
                EditorSettings.refreshImportMode = parallel ? AssetDatabase.RefreshImportMode.OutOfProcessPerQueue : AssetDatabase.RefreshImportMode.InProcess;
                foreach (var source in sources)
                {
                    var mesh = source.entry.fbxMesh;
                    var working = Object.Instantiate(mesh); owned.Add(working);
                    working.name = mesh.name;
                    working.uv2 = mesh.uv.Select(uv => uv * .5f + new Vector2(.25f, .4f)).ToArray();
                    Assert.IsTrue(SidecarStore.TryBuildEntry(source.entry, working, false, SidecarStore.AoUvTarget.None, out var saved));
                    SidecarStore.ArmTransientReplay(source.path, new List<MeshUv2Entry> { saved });
                    expected[source.path] = working.uv2;
                }
                AssetDatabase.StartAssetEditing();
                try { foreach (var source in sources) AssetDatabase.ImportAsset(source.path, ImportAssetOptions.ForceUpdate); }
                finally { AssetDatabase.StopAssetEditing(); }
                foreach (var source in sources)
                {
                    var imported = AssetDatabase.LoadAllAssetsAtPath(source.path).OfType<Mesh>().Single();
                    var uv2 = imported.uv2;
                    Assert.AreEqual(expected[source.path].Length, uv2.Length, source.path);
                    for (int i = 0; i < uv2.Length; i++)
                        Assert.Less(Vector2.Distance(expected[source.path][i], uv2[i]), 1e-4f, $"{source.path}: UV2 {i} replayed");
                    Assert.IsFalse(Uv2ForOneImport.Waits(source.path), "The import took the UV2 handed over.");
                }
                Assert.LessOrEqual(Held(), heldBefore, "The UV2 handed over is let go of with the import.");
            }
            finally
            {
                EditorSettings.refreshImportMode = mode;
                foreach (var source in sources) Uv2ForOneImport.Give(source.path, null);
            }
        }

        // A model of several files: SaveModelSteps writes every file first, imports them together, then relinks.
        // Stopped before that import (Cancel), every file written so far is put back, bytes and .meta alike.
        [TestCase(false)]
        [TestCase(true)]
        public void SaveOfSeveralFilesImportsThemTogetherAndAStopBeforeTheImportPutsThemBack(bool stop)
        {
            var sources = new[] { Source("TogetherA"), Source("TogetherB") };
            var context = new UvToolContext();
            var before = new Dictionary<string, (byte[] file, byte[] meta)>();
            foreach (var source in sources)
            {
                var working = Object.Instantiate(source.entry.fbxMesh); owned.Add(working);
                working.name = source.entry.fbxMesh.name;
                working.colors32 = Enumerable.Repeat(new Color32(200, 10, 30, 255), working.vertexCount).ToArray();
                source.entry.originalMesh = working;
                source.entry.meshFilter.sharedMesh = working;
                context.MeshEntries.Add(source.entry);
                before[source.path] = (File.ReadAllBytes(source.path), File.ReadAllBytes(source.path + ".meta"));
            }
            context.Assets.ToolExportPathChooser = (path, intent, overwrite) => path;
            IReadOnlyList<string> written = null;
            bool Changed(string path) => !File.ReadAllBytes(path).SequenceEqual(before[path].file);
            using (var save = context.Assets.SaveModelSteps(true, files => written = files))
            {
                while (save.MoveNext())
                {
                    if (!stop || !sources.All(s => Changed(s.path))) continue;
                    // Both files are on disk and wait for their import: the second file's steps have just parked.
                    foreach (var source in sources)
                        Assert.AreEqual(new Color32(20, 40, 60, 255), AssetDatabase.LoadAllAssetsAtPath(source.path).OfType<Mesh>().Single().colors32[0],
                            "Not imported yet: the files are imported together after the last write.");
                    break;
                }
            }
            foreach (var source in sources)
            {
                var imported = AssetDatabase.LoadAllAssetsAtPath(source.path).OfType<Mesh>().Single();
                if (stop)
                {
                    CollectionAssert.AreEqual(before[source.path].file, File.ReadAllBytes(source.path), "Put back as it was.");
                    CollectionAssert.AreEqual(before[source.path].meta, File.ReadAllBytes(source.path + ".meta"), "Its .meta too.");
                    Assert.AreEqual(new Color32(20, 40, 60, 255), imported.colors32[0]);
                }
                else
                {
                    Assert.AreEqual(new Color32(200, 10, 30, 255), imported.colors32[0], $"{source.path}: written and imported");
                }
            }
            if (stop) Assert.IsNull(written, "A save stopped before its end reports nothing.");
            else CollectionAssert.AreEquivalent(sources.Select(s => s.path), written);
        }

        [TestCase(false, false)] [TestCase(true, false)]
        [TestCase(false, true)] [TestCase(true, true)]
        public void ContextRefreshRestoresOnlyMatchingReverseProvenance(bool lod, bool staleUv)
        {
            var source = Source("ReverseHistory"); var mesh = source.entry.fbxMesh;
            mesh.uv2 = mesh.uv;
            var entry = source.entry; entry.reverseTransferJson = ReverseHistory(mesh);
            Assert.IsTrue(SidecarStore.TryBuildEntry(entry, mesh, false, SidecarStore.AoUvTarget.None, out var saved));
            var data = SidecarStore.LoadOrCreate(source.path); data.Set(saved); SidecarStore.Save(data);
            SidecarStore.ArmTransientReplay(source.path, new List<MeshUv2Entry> { saved });
            AssetDatabase.ImportAsset(source.path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            mesh = source.entry.meshFilter.sharedMesh;
            if (staleUv) mesh.uv2 = mesh.uv.Select(uv => uv * .5f).ToArray();
            var context = new UvToolContext();
            if (lod)
            {
                var group = source.instance.AddComponent<LODGroup>();
                group.SetLODs(new[] { new LOD(.5f, new[] { source.entry.renderer }) });
                context.Refresh(group);
            }
            else context.RefreshStandalone((MeshRenderer)source.entry.renderer);
            Assert.AreEqual(staleUv ? null : entry.reverseTransferJson, context.MeshEntries.Single().reverseTransferJson);
            if (!staleUv) Assert.AreEqual(128, context.MeshEntries.Single().repackedAtlasWidth);
            Assert.AreEqual(entry.reverseTransferJson, data.entries.Single().reverseTransferJson);
        }

        [Test]
        public void PartialReverseApplyPreservesOmittedMeshesFromTheSameFbx()
        {
            PostprocessorDefineManager.SetEnabled(true);
            var source = Source("PartialReverse", secondMesh: true);
            var renderers = source.instance.GetComponentsInChildren<MeshRenderer>();
            var group = source.instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, renderers) });
            var context = new UvToolContext(); context.Refresh(group);
            var saved = new List<MeshUv2Entry>();
            foreach (var entry in context.MeshEntries) {
                entry.reverseTransferJson = ReverseHistory(entry.fbxMesh);
                Assert.IsTrue(SidecarStore.TryBuildEntry(entry, entry.fbxMesh, false, SidecarStore.AoUvTarget.None, out var item));
                saved.Add(item);
            }
            SidecarStore.SaveEntries(source.path, saved); context.Refresh(group);
            var included = context.MeshEntries.Single(entry => entry.fbxMesh.name == source.entry.fbxMesh.name);
            var omitted = context.MeshEntries.Single(entry => entry != included);
            omitted.include = false;
            string omittedName = omitted.fbxMesh.name, expected = omitted.reverseTransferJson;
            Assert.IsNotNull(expected);
            var result = Object.Instantiate(included.fbxMesh); owned.Add(result);
            result.uv2 = result.uv2.Select(uv => uv * .75f).ToArray(); included.repackedMesh = result;
            var before = File.ReadAllBytes(source.path);
            context.Assets.AfterWrite = () => {
                var current = context.MeshEntries.Single(entry => entry.fbxMesh.name == omittedName);
                Assert.AreEqual(expected, current.reverseTransferJson);
                Assert.AreEqual(128u, current.repackedAtlasWidth);
            };
            context.Assets.ApplyUv2Public();
            CollectionAssert.AreEqual(before, File.ReadAllBytes(source.path));
            Assert.AreEqual(expected, SidecarStore.Load(source.path).Find(omittedName).reverseTransferJson);
        }

        static string ReverseHistory(Mesh mesh, bool overlap = false)
        {
            var faces = Enumerable.Range(0, mesh.triangles.Length / 3).Select(face => new ReverseUvTransfer.Face {
                chart = 0, layer = face, inherited = true, intentionalOverlap = overlap && face > 0 }).ToArray();
            var history = ReverseUvAudit.ProvenanceEntry.Of(0, mesh.name, faces);
            history.atlasSize = 128; history.seedResolution = 128; history.texelsPerUnit = 32;
            history.chain = new[] { new ReverseUvAudit.NodeKey { lod = 0, node = 0, key = mesh.name } };
            history.overlaps = overlap ? new[] { new ReverseUvTransfer.OverlapRelation {
                lod = 0, underMesh = 0, overMesh = 0, underFace = 0, overFace = 1 } } : Array.Empty<ReverseUvTransfer.OverlapRelation>();
            return JsonUtility.ToJson(history);
        }

        [TestCase(false, false)] [TestCase(true, false)]
        [TestCase(false, true)] [TestCase(true, true)]
        public void ReverseApplyRestoresCurrentProvenanceAfterOneShotImport(bool lod, bool persistent)
        {
            PostprocessorDefineManager.SetEnabled(persistent);
            var source = Source("ReverseApply"); var mesh = source.entry.fbxMesh;
            source.entry.reverseTransferJson = ReverseHistory(mesh);
            Assert.IsTrue(SidecarStore.TryBuildEntry(source.entry, mesh, false, SidecarStore.AoUvTarget.None, out var previous));
            SidecarStore.SaveEntries(source.path, new[] { previous });
            var context = new UvToolContext();
            if (lod) {
                var group = source.instance.AddComponent<LODGroup>();
                group.SetLODs(new[] { new LOD(.5f, new[] { source.entry.renderer }) }); context.Refresh(group);
            }
            else context.RefreshStandalone((MeshRenderer)source.entry.renderer);
            var entry = context.MeshEntries.Single();
            var result = Object.Instantiate(mesh); owned.Add(result);
            result.uv2 = mesh.uv2.Select(uv => uv * .75f).ToArray(); entry.repackedMesh = result;
            var history = JsonUtility.FromJson<ReverseUvAudit.ProvenanceEntry>(ReverseHistory(result));
            history.key = mesh.name; history.chain[0].key = mesh.name; history.texelsPerUnit = 24;
            entry.reverseTransferJson = JsonUtility.ToJson(history);
            string expected = entry.reverseTransferJson;
            var bytes = File.ReadAllBytes(source.path); var guid = AssetDatabase.AssetPathToGUID(source.path);
            context.Assets.AfterWrite = () => Assert.AreEqual(expected, context.MeshEntries.Single().reverseTransferJson);
            context.Assets.ApplyUv2Public();
            var current = context.MeshEntries.Single();
            CollectionAssert.AreEqual(result.uv2, current.fbxMesh.uv2);
            Assert.AreEqual(expected, current.reverseTransferJson);
            Assert.AreEqual(128, current.repackedAtlasWidth);
            Assert.AreEqual(persistent ? expected : previous.reverseTransferJson, SidecarStore.Load(source.path).entries.Single().reverseTransferJson);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(source.path));
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(source.path));
            // Returning to ordinary UV can deliberately reuse the old layout. Its
            // matching disk sidecar must not revive old reverse permissions.
            var ordinary = Object.Instantiate(current.fbxMesh); owned.Add(ordinary);
            ordinary.uv2 = previous.uv2; current.repackedMesh = ordinary; current.reverseTransferJson = null;
            context.Assets.AfterWrite = () => Assert.IsNull(context.MeshEntries.Single().reverseTransferJson);
            context.Assets.ApplyUv2Public();
            Assert.AreEqual(0, context.MeshEntries.Single().repackedAtlasWidth);
        }

        [TestCase(false, false, false)] [TestCase(false, true, false)]
        [TestCase(true, false, false)] [TestCase(true, true, false)]
        [TestCase(true, false, true)] [TestCase(true, true, true)]
        public void AppliedTransferWritesItsUvsFromAWorkingCopyIntoTheFbx(bool persistent, bool overwrite, bool regenerate)
        {
            PostprocessorDefineManager.SetEnabled(persistent);
            var source = Source("AppliedTransfer");
            var context = new UvToolContext();
            context.RefreshStandalone((MeshRenderer)source.entry.renderer);
            var entry = context.MeshEntries.Single();
            var transferred = Object.Instantiate(entry.fbxMesh); owned.Add(transferred);
            var expected = new[] { new Vector2(.2f, .4f), new Vector2(.6f, .4f), new Vector2(.2f, .8f) };
            transferred.uv2 = expected;
            entry.transferredMesh = transferred;
            var bytes = File.ReadAllBytes(source.path);
            string guid = AssetDatabase.AssetPathToGUID(source.path);
            context.Assets.ApplyUv2Public();
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(source.path), "Apply does not change the FBX document.");
            if (regenerate)
            {
                var importer = (ModelImporter)AssetImporter.GetAtPath(source.path);
                importer.generateSecondaryUV = true;
                importer.SaveAndReimport();
                Assert.IsTrue(importer.generateSecondaryUV, "Sidecar replay does not change the importer setting.");
            }
            entry = context.MeshEntries.Single();
            CollectionAssert.AreEqual(expected, entry.fbxMesh.uv2);

            // Tools can hold a copy of an already-applied import. Equal UVs in that
            // import do not mean they are present in the FBX bytes on disk.
            var working = Object.Instantiate(entry.fbxMesh); owned.Add(working);
            string output = overwrite ? source.path : Folder + "/saved-transfer.fbx";
            var written = context.Assets.ExportToolEntries(new[] { entry.PreviewCopy(working) }, FbxExportIntent.UV1,
                overwrite, (path, intent, replace) => output);
            Assert.That(written, Has.Count.EqualTo(1));
            Assert.IsTrue(File.Exists(output));
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(source.path));
            if (!overwrite) CollectionAssert.AreEqual(bytes, File.ReadAllBytes(source.path));
            for (int pass = 0; pass < 2; pass++)
            {
                FbxExport.ReimportWithoutSidecars(output, () => AssetDatabase.ImportAsset(output,
                    ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate));
                var imported = AssetDatabase.LoadAllAssetsAtPath(output).OfType<Mesh>().Single();
                CollectionAssert.AreEqual(expected, imported.uv2, "The FBX itself keeps the transferred UVs without sidecar replay.");
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ApplyWithoutLodGroupWritesEveryMeshOfTheModelAndKeepsIt(bool persistent)
        {
            PostprocessorDefineManager.SetEnabled(persistent);
            var source = Source("NoLods", secondMesh: true);
            Assert.IsNull(source.instance.GetComponentInChildren<LODGroup>());
            var context = new UvToolContext();
            context.RefreshStandaloneHierarchy(source.instance);
            Assert.IsTrue(context.StandaloneMesh);
            Assert.AreSame(source.instance, context.StandaloneRoot);
            Assert.AreEqual(2, context.MeshEntries.Count);
            var expected = new Dictionary<string, Vector2[]>();
            float shift = 0f;
            foreach (var entry in context.MeshEntries)
            {
                Assert.AreEqual(0, entry.lodIndex);
                var packed = Object.Instantiate(entry.fbxMesh); owned.Add(packed);
                var uv2 = new[] { new Vector2(.1f + shift, .1f), new Vector2(.4f + shift, .1f), new Vector2(.1f + shift, .4f) };
                packed.uv2 = uv2; entry.repackedMesh = packed;
                expected[entry.fbxMesh.name] = uv2;
                shift += .5f;
            }
            context.HasRepack = true;
            var bytes = File.ReadAllBytes(source.path);
            context.Assets.ApplyUv2Public();
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(source.path), "Apply does not change the FBX document.");
            Assert.IsTrue(context.StandaloneMesh, "The model stays in Mesh Lab after Apply.");
            Assert.AreSame(source.instance, context.StandaloneRoot);
            Assert.AreEqual(2, context.MeshEntries.Count);
            foreach (var entry in context.MeshEntries)
            {
                CollectionAssert.AreEqual(expected[entry.fbxMesh.name], entry.fbxMesh.uv2);
                Assert.AreSame(entry.fbxMesh, entry.meshFilter.sharedMesh);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ApplyTakesANewUv2WhoseMeshWasUntickedSince(bool persistent)
        {
            PostprocessorDefineManager.SetEnabled(persistent);
            var source = Source("Unticked", secondMesh: true);
            var context = new UvToolContext();
            context.RefreshStandaloneHierarchy(source.instance);
            var expected = new Dictionary<string, Vector2[]>();
            foreach (var entry in context.MeshEntries) expected[entry.fbxMesh.name] = NewUv2(entry, .5f * expected.Count);
            context.MeshEntries[1].include = false;
            context.Assets.ApplyUv2Public();
            Assert.AreEqual(2, expected.Count);
            foreach (var entry in context.MeshEntries)
                CollectionAssert.AreEqual(expected[entry.fbxMesh.name], entry.fbxMesh.uv2, entry.fbxMesh.name);
        }

        [Test]
        public void ARefusedSecondMeshLeavesBothImportedMeshesAlone()
        {
            PostprocessorDefineManager.SetEnabled(false);
            var source = Source("RefusedSecond", secondMesh: true);
            var meshes = Uv2AssetPostprocessor.MeshesOf(AssetDatabase.LoadAssetAtPath<GameObject>(source.path));
            Assert.AreEqual(2, meshes.Count);
            var before = meshes.Select(mesh => mesh.uv2).ToArray();
            var first = new MeshEntry { fbxMesh = meshes[0], originalMesh = meshes[0] };
            var changed = NewUv2(first, .5f);
            CollectionAssert.AreNotEqual(before[0], changed);
            Assert.IsTrue(SidecarStore.TryBuildEntry(first, first.repackedMesh, false, SidecarStore.AoUvTarget.None, out var entry));
            var missingData = new MeshUv2Entry { meshName = meshes[1].name, uv2 = null };
            Assert.IsFalse(Uv2ForOneImport.Put(source.path, new List<MeshUv2Entry> { entry, missingData }));
            for (int i = 0; i < meshes.Count; i++) CollectionAssert.AreEqual(before[i], meshes[i].uv2);
        }

        [Test]
        public void TryingOneMeshLeavesItsIdenticalNeighbourAlone()
        {
            PostprocessorDefineManager.SetEnabled(false);
            var source = Source("Twins", secondMesh: true);
            var selected = source.entry.fbxMesh;
            var other = AssetDatabase.LoadAllAssetsAtPath(source.path).OfType<Mesh>().Single(mesh => mesh != selected);
            Assert.IsTrue(MeshFingerprint.Compute(selected).Matches(MeshFingerprint.Compute(other)));
            string first = selected.name, second = other.name;
            var original = other.uv2;
            var expected = NewUv2(source.entry, .25f);
            Assert.IsTrue(SidecarStore.TryBuildEntry(source.entry, source.entry.repackedMesh, false,
                SidecarStore.AoUvTarget.None, out var entry));
            var groups = new Dictionary<string, List<MeshUv2Entry>> { [source.path] = new List<MeshUv2Entry> { entry } };
            MeshAssetOperations.ImportPreviews(groups, Array.Empty<string>());
            var after = AssetDatabase.LoadAllAssetsAtPath(source.path).OfType<Mesh>().ToDictionary(mesh => mesh.name);
            CollectionAssert.AreEqual(expected, after[first].uv2);
            CollectionAssert.AreEqual(original, after[second].uv2);
        }

        [Test]
        public void AnotherTryKeepsTheUv2TriedOnTheOtherMeshes()
        {
            PostprocessorDefineManager.SetEnabled(false);
            var source = Source("TriedTwice", secondMesh: true);
            var context = new UvToolContext();
            context.RefreshStandaloneHierarchy(source.instance);
            var expected = new Dictionary<string, Vector2[]>();
            foreach (var entry in context.MeshEntries) expected[entry.fbxMesh.name] = NewUv2(entry, .5f * expected.Count);
            try
            {
                UvTransferTriedImports.Try(new[] { source.path }, context.Assets.ApplyUv2Public);
                var again = context.MeshEntries[0];
                expected[again.fbxMesh.name] = NewUv2(again, .25f);
                UvTransferTriedImports.Try(new[] { source.path }, context.Assets.ApplyUv2Public);
                Assert.AreEqual(2, context.MeshEntries.Count);
                foreach (var entry in context.MeshEntries)
                    CollectionAssert.AreEqual(expected[entry.fbxMesh.name], entry.fbxMesh.uv2, entry.fbxMesh.name);
                Assert.AreEqual(2, UvTransferTriedImports.Entries(source.path).Count, "a third try knows of both");
            }
            finally { UvTransferTriedImports.Forget(new[] { source.path }); }
        }

        // Save UV2 is a job over the model's files: a Cancel before the first import leaves them alone, one after it waits
        // until every file has its new UV2, since they show none in between.
        [TestCase(false)]
        [TestCase(true)]
        public void ACancelOfAnApplyWaitsOnceTheFilesAreImportedRaw(bool raw)
        {
            PostprocessorDefineManager.SetEnabled(true);
            var first = Source("ApplyJobA"); var second = Source("ApplyJobB");
            var root = new GameObject("ApplyJobModel"); owned.Add(root);
            first.instance.transform.SetParent(root.transform); second.instance.transform.SetParent(root.transform);
            var context = new UvToolContext();
            context.RefreshStandaloneHierarchy(root);
            Assert.AreEqual(2, context.MeshEntries.Count);
            var before = context.MeshEntries.ToDictionary(entry => entry.fbxMesh.name, entry => entry.fbxMesh.uv2);
            var made = context.MeshEntries.ToDictionary(entry => entry.fbxMesh.name, entry => NewUv2(entry, entry.fbxMesh.name.EndsWith("A", StringComparison.Ordinal) ? 0f : .5f));
            UiJobOutcome? ended = null;
            var job = new UiJob("Save UV2 test").InSlices("Importing", () => context.Assets.ApplyUv2Steps()).Then((outcome, error) => ended = outcome);
            Assert.IsTrue(job.Start(pump: false));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // The hold begins with the raw import and is seen in the frame after it: that frame ends before the next import.
            do job.Advance(); while (raw && job.IsRunning && !job.CancelHeld && clock.ElapsedMilliseconds < 60000);
            Assert.AreEqual(raw, job.CancelHeld);
            job.Cancel();
            while (job.IsRunning && clock.ElapsedMilliseconds < 60000) job.Advance();
            Assert.AreEqual(UiJobOutcome.Cancelled, ended);
            foreach (var entry in context.MeshEntries)
            {
                string name = entry.fbxMesh.name;
                CollectionAssert.AreEqual((raw ? made : before)[name], entry.fbxMesh.uv2, name);
                Assert.AreEqual(raw, SidecarStore.Exists(AssetDatabase.GetAssetPath(entry.fbxMesh)), name);
                Assert.AreEqual(!raw, entry.HasNewUv2, name);
            }
        }

        // The meshes with the new UV2 go while it is being stored: the files were imported without the UV2 they had.
        [TestCase(false)]
        [TestCase(true)]
        public void AnApplyThatFailsHalfWayPutsTheUv2TheModelHadBack(bool persistent)
        {
            PostprocessorDefineManager.SetEnabled(persistent);
            var source = Source("ApplyFails", secondMesh: true);
            var context = new UvToolContext();
            context.RefreshStandaloneHierarchy(source.instance);
            var expected = new Dictionary<string, Vector2[]>();
            foreach (var entry in context.MeshEntries) expected[entry.fbxMesh.name] = NewUv2(entry, .5f * expected.Count);
            try
            {
                UvTransferTriedImports.Try(persistent ? Array.Empty<string>() : new[] { source.path }, context.Assets.ApplyUv2Public);
                foreach (var entry in context.MeshEntries) NewUv2(entry, .25f);
                using (UvTransferTriedImports.Begin(persistent ? Array.Empty<string>() : new[] { source.path }))
                using (var apply = context.Assets.ApplyUv2Steps())
                    Assert.Throws<InvalidOperationException>(() =>
                    {
                        while (apply.MoveNext())
                            // Past the raw import, one mesh stored.
                            if (apply.Current > .4f)
                                foreach (var entry in context.MeshEntries) Object.DestroyImmediate(entry.repackedMesh);
                    });
                Assert.AreEqual(2, context.MeshEntries.Count);
                foreach (var entry in context.MeshEntries)
                    CollectionAssert.AreEqual(expected[entry.fbxMesh.name], entry.fbxMesh.uv2, entry.fbxMesh.name);
            }
            finally { UvTransferTriedImports.Forget(new[] { source.path }); }
        }

        // What a run of UV2 works from is the file's own mesh: the saved UV2 is not on it, and is back with the next import.
        [Test]
        public void TheInputOfARunIsReadWithoutTheSavedUv2()
        {
            PostprocessorDefineManager.SetEnabled(true);
            var source = Source("RunInput");
            var context = new UvToolContext();
            context.RefreshStandaloneHierarchy(source.instance);
            Vector2[] Imported() => AssetDatabase.LoadAssetAtPath<Mesh>(source.path).uv2;
            var ofTheFile = Imported();
            var saved = NewUv2(context.MeshEntries.Single(), .4f);
            context.Assets.ApplyUv2Public();
            CollectionAssert.AreEqual(saved, Imported());
            try
            {
                UvTransferInputPreparation.Reimport(context.MeshEntries, new List<string> { source.path });
                CollectionAssert.AreEquivalent(ofTheFile, Imported());
                AssetDatabase.ImportAsset(source.path, ImportAssetOptions.ForceUpdate);
                CollectionAssert.AreEquivalent(saved, Imported());
            }
            finally { UvTransferInputPreparation.Keep(new[] { source.path }); }
        }

        // Two files, one of them saved: the scene shows the files' meshes after it, and Try UV2 finds the other's entry by
        // its imported mesh, which a working copy left on the renderer would take the place of.
        [Test]
        public void AFileLeftOutOfASaveStillTakesItsUv2()
        {
            PostprocessorDefineManager.SetEnabled(false);
            var first = Source("PartialFirst"); var second = Source("PartialSecond");
            var root = new GameObject("PartialModel"); owned.Add(root);
            first.instance.transform.SetParent(root.transform); second.instance.transform.SetParent(root.transform);
            var context = new UvToolContext();
            context.RefreshStandaloneHierarchy(root);
            Assert.AreEqual(2, context.MeshEntries.Count);
            MeshEntry Of(string path) => context.MeshEntries.Single(entry => AssetDatabase.GetAssetPath(entry.fbxMesh) == path);
            var expected = new Dictionary<string, Vector2[]>();
            foreach (var entry in context.MeshEntries)
            {
                expected[AssetDatabase.GetAssetPath(entry.fbxMesh)] = NewUv2(entry, .5f * expected.Count);
                entry.originalMesh = Object.Instantiate(entry.fbxMesh); owned.Add(entry.originalMesh);
            }
            context.Assets.ToolExportPathChooser = (path, intent, overwrite) => path == first.path ? path : null;
            try
            {
                context.Assets.ExportFbxPublic(true);
                // By Unity's own equality: an import can bring a mesh back as another C# object of the same asset.
                foreach (var entry in context.MeshEntries) Assert.IsTrue(entry.fbxMesh == entry.meshFilter.sharedMesh, entry.meshFilter.name);
                Assert.IsNotNull(Of(second.path).repackedMesh, "The other file's work is still there.");
                context.Assets.ApplyUv2Public();
                CollectionAssert.AreEqual(expected[second.path], Of(second.path).fbxMesh.uv2);
            }
            finally { UvTransferTriedImports.Forget(new[] { first.path, second.path }); }
        }

        // A run whose lightmap UV comes out as the file has it: only an import without the sidecar tells, in the write itself.
        // That file is saved as it is, and the save of the other one finishes for both.
        [Test]
        public void AFileThatHoldsItsResultAlreadyIsNoUnsavedWork()
        {
            PostprocessorDefineManager.SetEnabled(false);
            var same = Source("SameResult"); var changed = Source("NewResult");
            var root = new GameObject("TwoFiles"); owned.Add(root);
            same.instance.transform.SetParent(root.transform); changed.instance.transform.SetParent(root.transform);
            var context = new UvToolContext();
            context.RefreshStandaloneHierarchy(root);
            MeshEntry Of(string path) => context.MeshEntries.Single(entry => AssetDatabase.GetAssetPath(entry.fbxMesh) == path);
            var again = Object.Instantiate(Of(same.path).fbxMesh); owned.Add(again);
            Of(same.path).repackedMesh = again;
            var expected = NewUv2(Of(changed.path), .3f);
            var before = File.ReadAllBytes(same.path);
            context.Assets.ToolExportPathChooser = (path, intent, overwrite) => path;
            context.Assets.ExportFbxPublic(true);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(same.path), "Nothing to write into it.");
            CollectionAssert.AreEqual(expected, Of(changed.path).fbxMesh.uv2);
            foreach (var entry in context.MeshEntries)
            {
                Assert.IsNull(entry.repackedMesh, entry.fbxMesh.name + ": the model is read again, no work left over.");
                Assert.AreSame(entry.fbxMesh, entry.meshFilter.sharedMesh);
            }
        }

        // A new lightmap UV of the entry's triangle, as a run leaves it.
        Vector2[] NewUv2(MeshEntry entry, float shift)
        {
            var packed = Object.Instantiate(entry.fbxMesh); owned.Add(packed);
            var uv2 = new[] { new Vector2(.1f + shift, .1f), new Vector2(.4f + shift, .1f), new Vector2(.1f + shift, .4f) };
            packed.uv2 = uv2; entry.repackedMesh = packed;
            return uv2;
        }

        [TestCase("geometry")] [TestCase("face order")] [TestCase("winding")]
        [TestCase("uv channel")] [TestCase("corrupt JSON")] [TestCase("surface identity")]
        [TestCase("face count")] [TestCase("valid")] [TestCase("vertex order")]
        [TestCase("unreadable")] [TestCase("reimport")]
        public void ReverseRefreshDoesNotReusePermissionsForChangedFaces(string change)
        {
            var geometry = Triangle("ReversePair");
            var positions = geometry.vertices; var uv = geometry.uv; var lightmap = geometry.uv2;
            geometry.vertices = positions.Concat(positions.Select(v => v + Vector3.forward)).ToArray();
            geometry.uv = uv.Concat(uv).ToArray(); geometry.uv2 = lightmap.Concat(lightmap).ToArray();
            geometry.triangles = new[] { 0, 1, 2, 3, 4, 5 }; geometry.RecalculateNormals(); geometry.RecalculateBounds();
            var source = Source("ReversePair", modelMesh: geometry); var mesh = source.entry.fbxMesh;
            source.entry.reverseTransferJson = ReverseHistory(mesh, overlap: true);
            Assert.IsTrue(SidecarStore.TryBuildEntry(source.entry, mesh, false, SidecarStore.AoUvTarget.None, out var saved));
            var data = SidecarStore.LoadOrCreate(source.path); data.Set(saved); SidecarStore.Save(data);
            saved = data.Find(mesh.name);
            bool valid = change == "valid" || change == "vertex order" || change == "unreadable" || change == "reimport";
            if (change == "vertex order") {
                mesh.vertices = mesh.vertices.Reverse().ToArray(); mesh.uv = mesh.uv.Reverse().ToArray();
                mesh.uv2 = mesh.uv2.Reverse().ToArray(); mesh.normals = mesh.normals.Reverse().ToArray();
                mesh.triangles = mesh.triangles.Select(index => mesh.vertexCount - 1 - index).ToArray();
            }
            if (change == "unreadable") mesh.UploadMeshData(true);
            if (change == "reimport") {
                SidecarStore.ArmTransientReplay(source.path, new List<MeshUv2Entry> { saved });
                AssetDatabase.ImportAsset(source.path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                mesh = source.entry.meshFilter.sharedMesh;
            }
            if (change == "geometry") { var v = mesh.vertices; v[0] += Vector3.right * .1f; mesh.vertices = v; }
            if (change == "face order") mesh.triangles = mesh.triangles.Skip(3).Concat(mesh.triangles.Take(3)).ToArray();
            if (change == "winding") { var t = mesh.triangles; (t[0], t[1]) = (t[1], t[0]); mesh.triangles = t; }
            if (change == "uv channel") saved.targetUvChannel = 0;
            if (change == "corrupt JSON") saved.reverseTransferJson = "not JSON";
            if (change == "surface identity" || change == "face count") {
                var report = JsonUtility.FromJson<ReverseUvAudit.ProvenanceEntry>(saved.reverseTransferJson);
                if (change == "surface identity") report.key = "Other";
                else { report.faceCount = 1; report.faceFlags = report.faceFlags.Take(1).ToArray(); report.faceChart = report.faceChart.Take(1).ToArray(); }
                saved.reverseTransferJson = JsonUtility.ToJson(report);
            }
            var context = new UvToolContext(); context.RefreshStandalone((MeshRenderer)source.entry.renderer);
            var restored = context.MeshEntries.Single();
            Assert.AreEqual(valid ? saved.reverseTransferJson : null, restored.reverseTransferJson);
            var readable = MeshAccess.Readable(mesh, out bool owns);
            try {
            var quality = LightmapUvQuality.Measure(new[] { new LightmapUvQuality.Part {
                positions = readable.vertices, uv = readable.uv2, triangles = readable.triangles, key = mesh.name,
                provenance = restored.reverseTransferJson == null ? null : JsonUtility.FromJson<ReverseUvAudit.ProvenanceEntry>(restored.reverseTransferJson) } });
            Assert.AreEqual(valid ? 1 : 0, quality.allowedOverlapPairs);
            Assert.AreEqual(valid ? 0 : 1, quality.unexpectedOverlapPairs);
            }
            finally { if (owns) Object.DestroyImmediate(readable); }
        }

        (string path, GameObject instance, MeshEntry entry) Source(string name, bool nested = false, Mesh modelMesh = null, bool secondMesh = false)
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "MeshLabToolSaveTests");
            var root = new GameObject(nested ? name + "_Model" : name); owned.Add(root);
            var geometry = nested ? new GameObject(name) : root;
            if (nested) geometry.transform.SetParent(root.transform);
            geometry.AddComponent<MeshFilter>().sharedMesh = modelMesh ? modelMesh : Triangle(name);
            geometry.AddComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Standard"));
            owned.Add(geometry.GetComponent<MeshRenderer>().sharedMaterial);
            if (secondMesh) {
                var other = new GameObject(name + "_Other"); other.transform.SetParent(root.transform);
                other.AddComponent<MeshFilter>().sharedMesh = Triangle(other.name);
                other.AddComponent<MeshRenderer>().sharedMaterial = geometry.GetComponent<MeshRenderer>().sharedMaterial;
            }
            string path = Folder + "/" + name + ".fbx";
            FbxExport.Write(path, root);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.isReadable = true; importer.meshCompression = ModelImporterMeshCompression.Off;
            importer.generateSecondaryUV = false; importer.importNormals = ModelImporterNormals.Import;
            importer.importTangents = ModelImporterTangents.Import; importer.SaveAndReimport();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path)); owned.Add(instance);
            var filter = instance.GetComponentInChildren<MeshFilter>();
            return (path, instance, new MeshEntry { fbxMesh = filter.sharedMesh, originalMesh = filter.sharedMesh,
                meshFilter = filter, renderer = filter.GetComponent<MeshRenderer>() });
        }

        // A solid colour is the Colours stack of one solid layer: it saves what Apply wrote, while the mesh is as
        // Apply left it.
        [TestCase(false)]
        [TestCase(true)]
        public void SolidColorSaveRequiresAppliedStack(bool hierarchy)
        {
            var source = Source("SolidColor");
            var context = new UvToolContext(); context.MeshEntries.Add(source.entry);
            var tool = new VertexColorBakingTool(); Set(tool, "ctx", context);
            Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.Layers);
            Set(tool, "hierarchyMode", hierarchy);
            if (hierarchy) Set(tool, "hierarchyEntries", new List<MeshEntry> { source.entry });
            Assert.IsFalse(tool.CanExportFbx);
            var clones = new List<Mesh>();
            void Apply(Color color)
            {
                var stack = VertexColorStack.Solid(color);
                Set(tool, "layerStack", stack);
                tool.CheckLayerTargetsNow();
                var model = tool.ReadLayerModel();
                Set(tool, "layerModel", model);
                Set(tool, "layerColors", VertexColorStackEval.Evaluate(stack, model));
                Set(tool, "layerDirty", false);
                tool.GetType().GetMethod("ApplyLayers", Fields).Invoke(tool, null);
                while (UiJob.Current != null) UiJob.Current.Advance();
            }
            try
            {
                Assert.IsEmpty(tool.SaveEntries(clones));
                Apply(Color.red);
                Assert.IsTrue(tool.CanExportFbx);
                var red = tool.SaveEntries(clones).Single().originalMesh;
                Assert.That(red.colors32, Is.All.EqualTo(new Color32(255, 0, 0, 255)));
                Apply(Color.green);
                Assert.IsTrue(tool.CanExportFbx);
                var green = tool.SaveEntries(clones).Single().originalMesh;
                Assert.That(green.colors32, Is.All.EqualTo(new Color32(0, 255, 0, 255)));
                VertexChannels.FillColors(source.entry.originalMesh, Color.blue, "External color edit");
                Assert.IsFalse(tool.CanExportFbx);
                Assert.IsEmpty(tool.SaveEntries(clones), "A changed mesh invalidates the applied colours.");
            }
            finally
            {
                tool.GetType().GetMethod("ForgetLayers", Fields).Invoke(tool, null);
                foreach (var clone in clones) Object.DestroyImmediate(clone);
            }
        }

        [Test]
        public void CancelledPrivateSaveDoesNotTouchSourceOrWorkingCopy()
        {
            var source = Source("Cancelled"); var clone = Object.Instantiate(source.entry.originalMesh); owned.Add(clone);
            clone.uv2 = Enumerable.Repeat(Vector2.one, clone.vertexCount).ToArray();
            var before = File.ReadAllBytes(source.path);
            var context = new UvToolContext();
            Assert.IsEmpty(context.Assets.ExportToolEntries(new[] { source.entry.PreviewCopy(clone) }, FbxExportIntent.UV1, true,
                (path,intent,replace) => null));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(source.path)); Assert.IsTrue(clone != null);
        }

        [TestCase(0, 0, FbxExportIntent.VertexColors)]
        [TestCase(2, 1, FbxExportIntent.UV1)]
        public void VertexToolExportsTheActualBakeWithoutApply(int type, int component, FbxExportIntent expectedIntent)
        {
            var source = Source("VertexOutput"); var seed = source.entry.originalMesh;
            var colors = seed.colors32; var uv0 = seed.uv;
            var context = new UvToolContext(); context.MeshEntries.Add(source.entry);
            var tool = new VertexColorBakingTool(); Set(tool, "ctx", context);
            Set(tool, "channelType", type); Set(tool, "channelComp", component);
            Set(tool, "bakedFinalAO", new Dictionary<Mesh,float[]> { [seed] = new[] { .25f,.5f,.75f } });
            context.Assets.ToolExportPathChooser = (path,intent,overwrite) =>
            { Assert.AreEqual(expectedIntent,intent); return ""; };
            tool.ExportFbx(true);
            var fresh = AssetDatabase.LoadAssetAtPath<GameObject>(source.path).GetComponentInChildren<MeshFilter>().sharedMesh;
            CollectionAssert.AreEqual(uv0, fresh.uv);
            if (type == 0)
            {
                Assert.That(fresh.colors32[0].r, Is.EqualTo(64).Within(1)); Assert.AreEqual(colors[0].g,fresh.colors32[0].g);
            }
            else
            {
                Assert.AreEqual(.25f,fresh.uv2[0].y); CollectionAssert.AreEqual(colors,fresh.colors32);
            }
            Assert.AreSame(fresh,source.entry.meshFilter.sharedMesh);
        }

        [Test]
        public void CollisionSaveGroupsResultsByTheirOwnFbx()
        {
            var first = Source("First_LOD0"); var second = Source("Second_LOD0");
            var root = new GameObject("CollisionRoot"); owned.Add(root);
            first.instance.transform.SetParent(root.transform); second.instance.transform.SetParent(root.transform);
            var lod = root.AddComponent<LODGroup>();
            lod.SetLODs(new[] { new LOD(.1f, new[] { first.entry.renderer, second.entry.renderer }) });
            var context = new UvToolContext { LodGroup = lod };
            context.MeshEntries.Add(first.entry); context.MeshEntries.Add(second.entry);
            var tool = new CollisionMeshTool(); Set(tool,"ctx",context);
            var hulls = Get<List<Mesh>>(tool,"generatedMeshes"); hulls.Add(Triangle("First_COL")); hulls.Add(Triangle("Second_COL"));
            var results = (System.Collections.IList)tool.GetType().GetField("lastResults",Fields).GetValue(tool);
            var resultType = tool.GetType().GetNestedType("GeneratedCollisionInfo",BindingFlags.NonPublic);
            foreach (var entry in new[] { first.entry,second.entry })
            {
                var result = Activator.CreateInstance(resultType);
                resultType.GetField("meshName").SetValue(result,entry.fbxMesh.name);
                resultType.GetField("sourceTransform").SetValue(result,entry.renderer.transform);
                resultType.GetField("hullCount").SetValue(result,1); results.Add(result);
            }
            Assert.IsTrue(SaveCollisionSidecarFixture(tool));
            foreach (string path in new[] { first.path,second.path })
            {
                var sidecar = SidecarStore.Load(path);
                Assert.AreEqual(1,sidecar.collisionEntries.Count);
                Assert.AreEqual(Path.GetFileNameWithoutExtension(path),sidecar.collisionEntries[0].sourceMeshName);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CollisionBatchRefusesInvalidLaterGroupBeforeChangingAnySidecar(bool existingSidecars)
        {
            var sources = new[] { Source("First_LOD0"), Source("Invalid_LOD0"), Source("Last_LOD0") };
            var root = new GameObject("CollisionRoot"); owned.Add(root);
            foreach (var source in sources) source.instance.transform.SetParent(root.transform);
            var lod = root.AddComponent<LODGroup>();
            lod.SetLODs(new[] { new LOD(.1f, sources.Select(source => source.entry.renderer).ToArray()) });
            var context = new UvToolContext { LodGroup = lod };
            context.MeshEntries.AddRange(sources.Select(source => source.entry));
            PrefabUtility.UnpackPrefabInstance(sources[1].instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            var tool = new CollisionMeshTool(); Set(tool, "ctx", context);
            var before = new Dictionary<string, byte[]>();
            foreach (var source in sources)
            {
                if (existingSidecars)
                {
                    var data = SidecarStore.LoadOrCreate(source.path);
                    data.collisionEntries.Add(new CollisionMeshEntry { meshGroupKey = "Existing", sourceMeshName = "Existing" });
                    SidecarStore.Save(data);
                    foreach (var path in new[] { SidecarStore.PathFor(source.path), SidecarStore.PathFor(source.path) + ".meta" })
                        before[path] = File.ReadAllBytes(path);
                }
                before[source.path] = File.ReadAllBytes(source.path);
                before[source.path + ".meta"] = File.ReadAllBytes(source.path + ".meta");
                AddCollisionResult(tool, source.entry, source.path == sources[1].path ? "MissingSource" : source.entry.fbxMesh.name);
            }
            int writes = 0; context.Assets.BeforeWrite = () => writes++;
            context.Assets.ToolExportPathChooser = (path, intent, overwrite) => throw new InvalidOperationException("No FBX write expected.");
            // A manually edited source has neither prefab identity nor a matching
            // imported FBX node. The earlier and later groups are valid.
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Cannot identify source instance 'MissingSource'.*sidecar was not changed"));
            tool.ExportFbx(true);
            Assert.AreEqual(0, writes);
            foreach (var file in before) CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(file.Key), file.Key);
            foreach (var source in sources)
            {
                var sidecar = SidecarStore.Load(source.path);
                if (existingSidecars) Assert.AreEqual("Existing", sidecar.collisionEntries.Single().meshGroupKey);
                else Assert.IsNull(sidecar, "A refused batch must not create an earlier or later sidecar.");
            }
        }

        void AddCollisionResult(CollisionMeshTool tool, MeshEntry entry, string meshName)
        {
            Get<List<Mesh>>(tool, "generatedMeshes").Add(Triangle(meshName + "_COL"));
            var results = (IList)tool.GetType().GetField("lastResults", Fields).GetValue(tool);
            var resultType = tool.GetType().GetNestedType("GeneratedCollisionInfo", BindingFlags.NonPublic);
            var result = Activator.CreateInstance(resultType);
            resultType.GetField("meshName").SetValue(result, meshName);
            resultType.GetField("sourceTransform").SetValue(result, entry.renderer.transform);
            resultType.GetField("hullCount").SetValue(result, 1);
            results.Add(result);
        }

        (CollisionMeshTool tool, UvToolContext context) CollisionTool(MeshEntry entry, GameObject instance)
        {
            var lod = instance.AddComponent<LODGroup>();
            lod.SetLODs(new[] { new LOD(.1f, new[] { entry.renderer }) });
            var context = new UvToolContext { LodGroup = lod };
            context.MeshEntries.Add(entry);
            var tool = new CollisionMeshTool(); Set(tool, "ctx", context);
            return (tool, context);
        }

        Dictionary<string, byte[]> SaveFileSnapshot(string path)
        {
            var snapshot = new Dictionary<string, byte[]>();
            foreach (string file in new[] { path, path + ".meta", SidecarStore.PathFor(path), SidecarStore.PathFor(path) + ".meta" })
                if (File.Exists(file)) snapshot.Add(file, File.ReadAllBytes(file));
            return snapshot;
        }

        static void AssertFilesUnchanged(Dictionary<string, byte[]> before)
        {
            foreach (var file in before) CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(file.Key), file.Key);
        }

        // A file with nothing to write is left before any import: no lightmap UV baseline (an import of the whole file)
        // is made only to find that out, and the full save does not queue it.
        [Test]
        public void AFileWithNothingToWriteIsLeftBeforeAnyImport()
        {
            var source = Source("Unedited_LOD0");
            FbxImportCache.Clear();
            Assert.IsFalse(FbxChannelWrite.MayWriteChannels(source.path, new[] { source.entry }, FbxChannelWrite.Supported));
            var before = File.ReadAllBytes(source.path);
            var run = new FbxChannelWrite.WriteRun();
            using (var steps = FbxChannelWrite.WriteSteps(source.path, new[] { source.entry }, FbxExportIntent.UV1, null, null, null, null,
                false, null, run, false))
                while (steps.MoveNext()) { }
            Assert.AreEqual(FbxWriteOutcome.NotWritten, run.outcome);
            Assert.AreEqual(0, FbxImportCache.Count, "No baseline import was made.");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(source.path));

            var clone = Object.Instantiate(source.entry.originalMesh); owned.Add(clone);
            clone.uv2 = Enumerable.Repeat(Vector2.one, clone.vertexCount).ToArray();
            Assert.IsTrue(FbxChannelWrite.MayWriteChannels(source.path, new[] { source.entry.PreviewCopy(clone) }, FbxChannelWrite.Supported));
        }

        // A tab hands its save the objects its entries are made of: the save frees them once, when it is over, whether
        // it wrote, chose no path or had nothing to save.
        [Test]
        public void ATabSaveReleasesWhatItWasHandedOnceWhenItEnds()
        {
            var source = Source("Release_LOD0"); var clone = Object.Instantiate(source.entry.originalMesh); owned.Add(clone);
            clone.uv2 = Enumerable.Repeat(Vector2.one, clone.vertexCount).ToArray();
            var edited = source.entry.PreviewCopy(clone);
            var context = new UvToolContext();
            int released = 0, chosen = 0;
            IReadOnlyList<string> written = null;
            context.Assets.ToolExportPathChooser = (path, intent, overwrite) => { chosen++; return null; };
            Assert.IsFalse(context.Assets.SaveToolEntries(new[] { edited }, FbxExportIntent.UV1, true,
                () => released++, w => written = w), "With the paths chosen by a tool the save runs in the call.");
            Assert.AreEqual(1, chosen);
            Assert.AreEqual(1, released);
            CollectionAssert.IsEmpty(written);

            written = null;
            Assert.IsFalse(context.Assets.SaveToolEntries(new[] { edited }, FbxExportIntent.None, true,
                () => released++, w => written = w));
            Assert.AreEqual(1, chosen, "Nothing to save asks no path.");
            Assert.AreEqual(2, released);
            CollectionAssert.IsEmpty(written);

            Assert.IsFalse(context.Assets.SaveToolEntries(null, FbxExportIntent.UV1, true, () => released++));
            Assert.AreEqual(3, released);
        }

        [Test]
        public void CollisionExportRequiresGeneratedResultsAndDisablesAfterClear()
        {
            var source = Source("Availability_LOD0");
            var (tool, context) = CollisionTool(source.entry, source.instance);
            int requested = 0;
            context.Assets.ToolExportPathChooser = (path, intent, overwrite) => { requested++; return null; };
            Assert.IsFalse(tool.CanExportFbx);
            tool.ExportFbx(true);
            Assert.AreEqual(0, requested);
            AddCollisionResult(tool, source.entry, source.entry.fbxMesh.name);
            Assert.IsTrue(tool.CanExportFbx);
            tool.OnRefresh();
            Assert.IsFalse(tool.CanExportFbx);
            tool.ExportFbx(true);
            Assert.AreEqual(0, requested);
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void CancelledCollisionExportLeavesFbxSidecarAndPendingUvUntouched(bool existingSidecar, bool overwrite)
        {
            var source = Source("CancelledCollision_LOD0");
            var (tool, context) = CollisionTool(source.entry, source.instance);
            if (existingSidecar)
            {
                var data = SidecarStore.LoadOrCreate(source.path);
                data.collisionEntries.Add(new CollisionMeshEntry { meshGroupKey = "Existing", sourceMeshName = "Existing" });
                SidecarStore.Save(data);
            }
            var pending = Object.Instantiate(source.entry.originalMesh); owned.Add(pending);
            pending.uv2 = Enumerable.Repeat(Vector2.one, pending.vertexCount).ToArray();
            source.entry.transferredMesh = pending;
            AddCollisionResult(tool, source.entry, source.entry.fbxMesh.name);
            var before = SaveFileSnapshot(source.path);
            var beforeMesh = source.entry.meshFilter.sharedMesh;
            int requested = 0;
            context.Assets.ToolExportPathChooser = (path, intent, replace) =>
            {
                Assert.AreEqual(FbxExportIntent.Collision, intent); Assert.AreEqual(overwrite, replace);
                requested++; return null;
            };
            tool.ExportFbx(overwrite);
            Assert.AreEqual(1, requested); AssertFilesUnchanged(before);
            Assert.AreSame(pending, source.entry.transferredMesh);
            Assert.AreSame(beforeMesh, source.entry.meshFilter.sharedMesh);
            Assert.IsTrue(tool.CanExportFbx, "Cancel retains the generated result for retry.");
            if (!existingSidecar) Assert.IsNull(SidecarStore.Load(source.path));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FailedCollisionWriteDoesNotCommitSidecar(bool existingSidecar)
        {
            var source = Source("FailedCollision_LOD0", nested: true);
            var (tool, context) = CollisionTool(source.entry, source.instance);
            if (existingSidecar)
            {
                AddCollisionResult(tool, source.entry, source.entry.fbxMesh.name);
                Assert.IsTrue(SaveCollisionSidecarFixture(tool));
                Get<List<Mesh>>(tool, "generatedMeshes").Single().vertices = new[] { Vector3.zero, Vector3.right * 2, Vector3.up * 2 };
            }
            else AddCollisionResult(tool, source.entry, source.entry.fbxMesh.name);
            var before = SaveFileSnapshot(source.path);
            // An existing FBX file cannot also be the parent directory of the output.
            context.Assets.ToolExportPathChooser = (path, intent, overwrite) => path + "/invalid.fbx";
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("\\[FBX Export\\].*was not written:"));
            tool.ExportFbx(false);
            AssertFilesUnchanged(before);
            Assert.IsTrue(tool.CanExportFbx);
            if (!existingSidecar) Assert.IsNull(SidecarStore.Load(source.path));
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void CollisionExportCommitsOnlyCollisionAndOnlyToWrittenFile(bool overwrite, bool previewWorkingMesh)
        {
            var source = Source("CollisionOnly_LOD0", nested: true);
            var (tool, context) = CollisionTool(source.entry, source.instance);
            var pending = Object.Instantiate(source.entry.originalMesh); owned.Add(pending);
            pending.uv2 = Enumerable.Repeat(Vector2.one, pending.vertexCount).ToArray();
            source.entry.transferredMesh = pending;
            if (previewWorkingMesh) source.entry.meshFilter.sharedMesh = pending;
            var originalUv = source.entry.originalMesh.uv2;
            var originalVertices = source.entry.originalMesh.vertices;
            string meshName = source.entry.originalMesh.name;
            var guid = AssetDatabase.AssetPathToGUID(source.path);
            AddCollisionResult(tool, source.entry, source.entry.fbxMesh.name);
            var before = SaveFileSnapshot(source.path);
            string target = overwrite ? source.path : Folder + "/CollisionVariant.fbx";
            context.Assets.ToolExportPathChooser = (path, intent, replace) =>
            { Assert.AreEqual(FbxExportIntent.Collision, intent); return target; };
            tool.ExportFbx(overwrite);
            var fresh = AssetDatabase.LoadAllAssetsAtPath(target).OfType<Mesh>().Single(mesh => mesh.name == meshName);
            CollectionAssert.AreEqual(originalVertices, fresh.vertices);
            CollectionAssert.AreEqual(originalUv, fresh.uv2, "Collision export must not save pending Reverse/Forward UV work.");
            Assert.AreSame(pending, source.entry.transferredMesh);
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(source.path));
            // FBX mode keeps the collision in the file only; sidecar mode also records it in the sidecar.
            if (PostprocessorDefineManager.IsEnabled()) Assert.AreEqual(1, SidecarStore.Load(target).collisionEntries.Count);
            else Assert.IsNull(SidecarStore.Load(target), "FBX mode must not create a sidecar for saved collision.");
            Assert.IsTrue(AssetDatabase.LoadAllAssetsAtPath(target).OfType<Mesh>().Any(mesh => MeshNaming.IsCollision(mesh.name)));
            if (previewWorkingMesh) Assert.AreSame(pending, source.entry.meshFilter.sharedMesh);
            else if (overwrite) Assert.AreSame(fresh, source.entry.meshFilter.sharedMesh);
            if (!overwrite) { AssertFilesUnchanged(before); Assert.IsNull(SidecarStore.Load(source.path)); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CollisionBatchCommitsOnlyTheSuccessfulFile(bool cancelFirst)
        {
            var first = Source("BatchFirst_LOD0", nested: true);
            var second = Source("BatchSecond_LOD0", nested: true);
            var root = new GameObject("CollisionRoot"); owned.Add(root);
            first.instance.transform.SetParent(root.transform); second.instance.transform.SetParent(root.transform);
            var lod = root.AddComponent<LODGroup>();
            lod.SetLODs(new[] { new LOD(.1f, new[] { first.entry.renderer, second.entry.renderer }) });
            var context = new UvToolContext { LodGroup = lod };
            context.MeshEntries.Add(first.entry); context.MeshEntries.Add(second.entry);
            var tool = new CollisionMeshTool(); Set(tool, "ctx", context);
            AddCollisionResult(tool, first.entry, first.entry.fbxMesh.name);
            AddCollisionResult(tool, second.entry, second.entry.fbxMesh.name);
            string cancelled = cancelFirst ? first.path : second.path;
            string saved = cancelFirst ? second.path : first.path;
            var before = SaveFileSnapshot(cancelled);
            context.Assets.ToolExportPathChooser = (path, intent, overwrite) => path == cancelled ? null : "";
            tool.ExportFbx(true);
            AssertFilesUnchanged(before); Assert.IsNull(SidecarStore.Load(cancelled));
            if (PostprocessorDefineManager.IsEnabled()) Assert.AreEqual(1, SidecarStore.Load(saved).collisionEntries.Count);
            else Assert.IsNull(SidecarStore.Load(saved), "FBX mode must not create a sidecar for saved collision.");
            Assert.IsTrue(AssetDatabase.LoadAllAssetsAtPath(saved).OfType<Mesh>().Any(mesh => MeshNaming.IsCollision(mesh.name)));
            Assert.IsTrue(tool.CanExportFbx, "The skipped result remains available for retry.");
        }

        [Test]
        public void PrivateOverwriteRelinksUnselectedInactiveAndSkinnedInstancesOfTheSameFbx()
        {
            var source = Source("SharedBody");
            var imported = source.entry.fbxMesh;
            var extra = new GameObject("Arbitrary scene name"); owned.Add(extra); extra.SetActive(false);
            var filter = extra.AddComponent<MeshFilter>(); filter.sharedMesh = imported;
            var skin = extra.AddComponent<SkinnedMeshRenderer>(); skin.sharedMesh = imported;
            var collider = extra.AddComponent<MeshCollider>(); collider.sharedMesh = imported;
            var unrelated = Source("OtherBody");
            var unrelatedMesh = unrelated.entry.meshFilter.sharedMesh;
            var working = new GameObject("Unsaved sibling"); owned.Add(working);
            var workingFilter = working.AddComponent<MeshFilter>(); workingFilter.sharedMesh = Triangle("SharedBody");
            var pending = workingFilter.sharedMesh;
            var context = new UvToolContext();
            context.MeshEntries.Add(new MeshEntry { fbxMesh = imported, originalMesh = pending, meshFilter = workingFilter, include = false });
            var packed = Object.Instantiate(imported); owned.Add(packed);
            packed.uv2 = new[] { new Vector2(.2f, .3f), new Vector2(.6f, .3f), new Vector2(.2f, .7f) };
            Assert.AreEqual(1, context.Assets.ExportToolEntries(new[] { source.entry.PreviewCopy(packed) }, FbxExportIntent.UV1, true,
                (path, intent, overwrite) => "").Count);
            var fresh = AssetDatabase.LoadAllAssetsAtPath(source.path).OfType<Mesh>().Single();
            Assert.AreSame(fresh, source.entry.meshFilter.sharedMesh);
            Assert.AreSame(fresh, filter.sharedMesh); Assert.AreSame(fresh, skin.sharedMesh); Assert.AreSame(fresh, collider.sharedMesh);
            Assert.AreSame(unrelatedMesh, unrelated.entry.meshFilter.sharedMesh);
            Assert.AreSame(pending, workingFilter.sharedMesh);
            CollectionAssert.AreEqual(packed.uv2, fresh.uv2);
        }

        [Test]
        public void RelinkUsesNamesCapturedBeforeReferencesBecomeMissingAndSupportsUndo()
        {
            var source = Source("RememberedMesh");
            var extra = new GameObject("Name differs from FBX mesh"); owned.Add(extra);
            var filter = extra.AddComponent<MeshFilter>(); filter.sharedMesh = source.entry.fbxMesh;
            var skin = extra.AddComponent<SkinnedMeshRenderer>(); skin.sharedMesh = source.entry.fbxMesh;
            var collider = extra.AddComponent<MeshCollider>(); collider.sharedMesh = source.entry.fbxMesh;
            var bindings = FbxExport.CaptureSceneMeshReferences(source.path, Array.Empty<MeshEntry>());
            filter.sharedMesh = null; skin.sharedMesh = null; collider.sharedMesh = null;
            bindings.Relink(source.path);
            Assert.AreSame(source.entry.fbxMesh, filter.sharedMesh);
            Assert.AreSame(source.entry.fbxMesh, skin.sharedMesh); Assert.AreSame(source.entry.fbxMesh, collider.sharedMesh);
            Undo.FlushUndoRecordObjects(); Undo.PerformUndo();
            Assert.IsNull(filter.sharedMesh); Assert.IsNull(skin.sharedMesh); Assert.IsNull(collider.sharedMesh);
        }

        [UnityTest]
        public IEnumerator RemeshCaptureKeepsOriginalFbxWhenSceneMeshChanges()
        {
            var first = Source("CapturedSource"); var second = Source("LaterSelection");
            var root = new GameObject("ManualCapture"); owned.Add(root);
            var filter = root.AddComponent<MeshFilter>(); filter.sharedMesh = first.entry.fbxMesh;
            root.AddComponent<MeshRenderer>().sharedMaterial = first.entry.renderer.sharedMaterial;
            using var pipeline = new RemeshPipeline();
            var settings = new RemeshSettings { sourceShape = RemeshShape.BoundingBox, minPartSize = 0, minRodVoxels = 0 };
            var run = pipeline.Run(root, settings, RemeshPipeline.Stage.Prepare, RemeshPipeline.Stage.Prepare);
            while (!run.IsCompleted) yield return null;
            Assert.IsTrue(run.Result, pipeline.Status);
            Assert.AreEqual(first.path, pipeline.CapturedFbxPath);
            filter.sharedMesh = second.entry.fbxMesh;
            Assert.AreEqual(second.path, MeshAssetOperations.ResolveModelFbx(root));
            Assert.AreEqual(first.path, pipeline.CapturedFbxPath, "Overwrite must use the captured FBX rather than the changed scene mesh.");
        }

        [Test]
        public void RemeshOverwriteWritesBakedGeometryMapsAndMaterialsAndKeepsGuid()
        {
            var source = Source("RemeshSource"); string guid = AssetDatabase.AssetPathToGUID(source.path);
            var manual = new GameObject("Unpacked reference"); owned.Add(manual);
            var manualFilter = manual.AddComponent<MeshFilter>(); manualFilter.sharedMesh = source.entry.fbxMesh;
            Assert.AreEqual(source.path, RemeshBakeTool.SourceFbx(source.instance));
            using var pipeline = new RemeshPipeline();
            var result = Triangle("Result"); result.vertices = new[] { Vector3.zero, Vector3.right * 2, Vector3.up * 2 }; result.RecalculateBounds();
            var maps = BakedMaps(new Color32(180,100,50,255));
            ((List<RemeshPipeline.Node>)pipeline.Nodes).Add(new RemeshPipeline.Node { name = "BakedBody", mesh = result, maps = maps });
            typeof(RemeshPipeline).GetProperty("ResultName").SetValue(pipeline, "BakedBody");
            RemeshExporter.Export(pipeline, new RemeshSettings(), Folder, source.path);
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(source.path));
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(source.path);
            var filter = model.GetComponentInChildren<MeshFilter>();
            Assert.AreEqual(3, filter.sharedMesh.vertexCount);
            Assert.That(filter.sharedMesh.bounds.size.magnitude, Is.EqualTo(result.bounds.size.magnitude).Within(.001f));
            var material = filter.GetComponent<MeshRenderer>().sharedMaterial;
            Assert.IsTrue(EditorUtility.IsPersistent(material)); Assert.IsNotNull(material.mainTexture);
            Assert.IsNotNull(manualFilter.sharedMesh, "Stable sub-asset name must keep unpacked scene references valid.");
            Assert.That(manualFilter.sharedMesh.bounds.size.magnitude, Is.EqualTo(result.bounds.size.magnitude).Within(.001f));
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(Folder + "/BakedBody_Remesh/BakedBody.prefab"));
        }

        // A save makes a folder of its own in the one it is given.
        static void MakeFolder()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", Path.GetFileName(Folder));
        }

        static RemeshBaker.Maps BakedMaps(Color32 color)
        {
            const int size = 32;
            var pixels = Enumerable.Repeat(color, size * size).ToArray();
            return new RemeshBaker.Maps { size = size, color = pixels, normal = pixels, metal = pixels, ao = pixels,
                emission = Enumerable.Repeat(new Color(0, 2, 0, 1), size * size).ToArray() };
        }

        [UnityTest]
        public IEnumerator SavedRemeshMapsAreTheBakedOnesUnderTheirOwnSettings([Values] bool sliced)
        {
            MakeFolder();
            using var pipeline = new RemeshPipeline();
            var baked = new Color32(180, 100, 50, 255);
            ((List<RemeshPipeline.Node>)pipeline.Nodes).Add(new RemeshPipeline.Node { name = "Baked", mesh = Triangle("Result"), maps = BakedMaps(baked) });
            typeof(RemeshPipeline).GetProperty("ResultName").SetValue(pipeline, "Baked");
            using (var steps = RemeshExporter.ExportSteps(pipeline, new RemeshSettings(), Folder, null, true, null, sliced))
                while (steps.MoveNext()) yield return null;
            foreach (string name in new[] { "BaseColor", "Normal", "MetallicSmoothness", "Occlusion", "Emission" }) {
                string path = Folder + "/Baked_Remesh/" + name + (name == "Emission" ? ".exr" : ".png");
                var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                Assert.IsNotNull(texture, path);
                Assert.AreEqual(32, texture.width, "The whole map, not what held its place: " + name);
                var importer = (TextureImporter)AssetImporter.GetAtPath(path);
                Assert.AreEqual(name == "BaseColor", importer.sRGBTexture, name);
                Assert.AreEqual(name == "Normal" ? TextureImporterType.NormalMap : TextureImporterType.Default, importer.textureType, name);
            }
            var color = TextureAssets.ReadImage(Folder + "/Baked_Remesh/BaseColor.png", out _, out _);
            Assert.IsTrue(color.All(texel => texel.Equals(baked)));
        }

        [Test]
        public void AResultThatGivesNoLightIsSavedWithoutAnEmission()
        {
            MakeFolder();
            using var pipeline = new RemeshPipeline();
            var maps = BakedMaps(new Color32(180, 100, 50, 255));
            maps.emission = Enumerable.Repeat(Color.black, maps.emission.Length).ToArray();
            ((List<RemeshPipeline.Node>)pipeline.Nodes).Add(new RemeshPipeline.Node { name = "Dark", mesh = Triangle("Result"), maps = maps });
            typeof(RemeshPipeline).GetProperty("ResultName").SetValue(pipeline, "Dark");
            RemeshExporter.Export(pipeline, new RemeshSettings(), Folder, fbxModel: true);
            Assert.IsTrue(File.Exists(Folder + "/Dark_Remesh/Occlusion.png"));
            Assert.IsFalse(File.Exists(Folder + "/Dark_Remesh/Emission.exr"));
            var material = AssetDatabase.LoadAssetAtPath<GameObject>(Folder + "/Dark_Remesh/Dark.prefab").GetComponentInChildren<MeshRenderer>().sharedMaterial;
            Assert.IsNull(material.GetTexture("_EmissionMap"));
            Assert.IsFalse(material.IsKeywordEnabled("_EMISSION"));
        }

        [Test]
        public void ASaveIntoAFolderThatIsGoneWritesNothing()
        {
            using var pipeline = new RemeshPipeline();
            ((List<RemeshPipeline.Node>)pipeline.Nodes).Add(new RemeshPipeline.Node { name = "Lost", mesh = Triangle("Result"),
                maps = BakedMaps(new Color32(180, 100, 50, 255)) });
            typeof(RemeshPipeline).GetProperty("ResultName").SetValue(pipeline, "Lost");
            // Unity says that it could not make the folder, and the save that it stopped.
            LogAssert.ignoreFailingMessages = true;
            try { Assert.Throws<IOException>(() => RemeshExporter.Export(pipeline, new RemeshSettings(), Folder)); }
            finally { LogAssert.ignoreFailingMessages = false; }
            Assert.IsFalse(AssetDatabase.IsValidFolder(Folder));
        }

        // The parts of a hierarchy stand in the source's order, not in the alphabet's, and the FBX changes the name with a space.
        [Test]
        public void EachPartOfASavedHierarchyHasItsOwnMaterial()
        {
            MakeFolder();
            using var pipeline = new RemeshPipeline();
            var names = new[] { "Wheel", "Body 01", "Door" };
            for (int i = 0; i < names.Length; ++i) {
                var mesh = Triangle(names[i]);
                mesh.vertices = mesh.vertices.Select(v => v * (i + 1)).ToArray(); mesh.RecalculateBounds();
                ((List<RemeshPipeline.Node>)pipeline.Nodes).Add(new RemeshPipeline.Node { name = names[i], mesh = mesh,
                    maps = BakedMaps(new Color32((byte)(i * 100), 0, 0, 255)) });
            }
            typeof(RemeshPipeline).GetProperty("ResultName").SetValue(pipeline, "Cart");
            typeof(RemeshPipeline).GetField("hierarchy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(pipeline, true);
            RemeshExporter.Export(pipeline, new RemeshSettings { normalizeSize = false }, Folder, fbxModel: true);
            var saved = AssetDatabase.LoadAssetAtPath<GameObject>(Folder + "/Cart_Remesh/Cart.prefab");
            var parts = saved.GetComponentsInChildren<MeshFilter>(true);
            Assert.AreEqual(names.Length, parts.Length);
            foreach (var part in parts) {
                // Told by its size: the first triangle is a unit long, the second two, the third three.
                int which = Mathf.RoundToInt(part.sharedMesh.bounds.size.x) - 1;
                Assert.AreEqual(Folder + "/Cart_Remesh/" + names[which] + ".mat",
                    AssetDatabase.GetAssetPath(part.GetComponent<MeshRenderer>().sharedMaterial), part.name);
            }
        }

        [UnityTest]
        public IEnumerator RemeshMaterialLinksSurviveReorderedImportAndCollidingNames([Values] bool reorder)
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "MeshLabToolSaveTests");
            using var pipeline = new RemeshPipeline();
            var names = new[] { "Wheel", "Body 01", "Body.01", "Body_01", "Part", "Part", "Крыло" };
            var files = new[] { "Wheel", "Body 01", "Body.01", "Body_01", "Part", "Part_2", "Крыло" };
            for (int i = 0; i < names.Length; ++i) {
                var mesh = Triangle(names[i]);
                mesh.vertices = mesh.vertices.Select(v => v * (i + 1)).ToArray(); mesh.RecalculateBounds();
                ((List<RemeshPipeline.Node>)pipeline.Nodes).Add(new RemeshPipeline.Node { name = names[i], mesh = mesh,
                    maps = BakedMaps(new Color32((byte)(i * 30), 0, 0, 255)) });
            }
            typeof(RemeshPipeline).GetProperty("ResultName").SetValue(pipeline, "Identity");
            Set(pipeline, "hierarchy", true);
            const string fbxPath = Folder + "/Identity_Remesh/Identity.fbx";
            bool changed = false;
            using (var steps = RemeshExporter.ExportSteps(pipeline, new RemeshSettings { normalizeSize = false },
                       Folder, null, true, null, sliced: false)) {
                while (steps.MoveNext()) {
                    // The import is complete; change only its traversal order before ExportFbxSteps saves the prefab.
                    if (reorder && !changed && steps.Current >= .905f - .00001f) {
                        var importer = (ModelImporter)AssetImporter.GetAtPath(fbxPath);
                        Assert.IsNotNull(importer);
                        importer.sortHierarchyByName = true;
                        importer.SaveAndReimport();
                        changed = true;
                    }
                    yield return null;
                }
            }
            Assert.AreEqual(reorder, changed);
            foreach (string extension in new[] { ".fbx", ".prefab" }) {
                var saved = AssetDatabase.LoadAssetAtPath<GameObject>(Folder + "/Identity_Remesh/Identity" + extension);
                var parts = saved.GetComponentsInChildren<MeshFilter>(true);
                Assert.AreEqual(names.Length, parts.Length);
                if (reorder) Assert.AreNotEqual(1f, parts[0].sharedMesh.bounds.size.x, "The fixture must change renderer order.");
                foreach (var part in parts) {
                    int which = Mathf.RoundToInt(part.sharedMesh.bounds.size.x) - 1;
                    Assert.That(which, Is.InRange(0, files.Length - 1));
                    var material = part.GetComponent<MeshRenderer>().sharedMaterial;
                    Assert.AreEqual(Folder + "/Identity_Remesh/" + files[which] + ".mat", AssetDatabase.GetAssetPath(material));
                    Assert.AreEqual(files[which], material.name, "A material is named as its file.");
                    Assert.AreEqual(Folder + "/Identity_Remesh/" + files[which] + "_BaseColor.png", AssetDatabase.GetAssetPath(material.mainTexture));
                }
            }
        }

        [UnityTest]
        public IEnumerator CancelBeforeFbxWriteRollsBackFolderAndKeepsBakedResult([Values] bool sliced)
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "MeshLabToolSaveTests");
            using var pipeline = new RemeshPipeline();
            var mesh = Triangle("Result");
            var maps = BakedMaps(new Color32(100, 20, 30, 255));
            ((List<RemeshPipeline.Node>)pipeline.Nodes).Add(new RemeshPipeline.Node { name = "Cancel", mesh = mesh, maps = maps });
            typeof(RemeshPipeline).GetProperty("ResultName").SetValue(pipeline, "Cancel");
            bool saved = false, reached = false;
            using (var steps = RemeshExporter.ExportSteps(pipeline, new RemeshSettings(), Folder, null, true, null,
                       sliced, saved: _ => saved = true)) {
                while (steps.MoveNext()) {
                    if (steps.Current >= .35f) { reached = true; break; }
                    yield return null;
                }
            }
            Assert.IsTrue(reached);
            Assert.IsFalse(saved);
            Assert.IsFalse(AssetDatabase.IsValidFolder(Folder + "/Cancel_Remesh"));
            Assert.IsFalse(File.Exists(Folder + "/Cancel_Remesh/Cancel.fbx"));
            Assert.IsTrue(mesh);
            Assert.AreSame(maps, pipeline.Nodes[0].maps);
            Assert.IsTrue(pipeline.Has(RemeshPipeline.Stage.Bake));
        }

        [Test]
        public void EqualRendererCountDoesNotAcceptMissingOrRepeatedMaterialLinks()
        {
            var root = new GameObject("Imported"); owned.Add(root);
            var expected = new[] { new Material(Shader.Find("Standard")), new Material(Shader.Find("Standard")) };
            owned.AddRange(expected);
            var renderers = new MeshRenderer[2];
            for (int i = 0; i < 2; ++i) {
                var part = new GameObject("same name"); part.transform.SetParent(root.transform, false);
                part.AddComponent<MeshFilter>().sharedMesh = Triangle("same mesh name");
                renderers[i] = part.AddComponent<MeshRenderer>(); renderers[i].sharedMaterial = expected[1 - i];
            }
            Assert.DoesNotThrow(() => RemeshExporter.ValidateImportedMaterials(root, expected));
            renderers[1].sharedMaterial = expected[1];
            Assert.Throws<IOException>(() => RemeshExporter.ValidateImportedMaterials(root, expected));
            renderers[1].sharedMaterial = null;
            Assert.Throws<IOException>(() => RemeshExporter.ValidateImportedMaterials(root, expected));
            renderers[1].sharedMaterials = new[] { expected[0], expected[1] };
            Assert.Throws<IOException>(() => RemeshExporter.ValidateImportedMaterials(root, expected));
        }

        [Test]
        public void WholeModelWriterFailureKeepsTheOriginalFbxAndGuid()
        {
            var source = Source("Rollback"); var before = File.ReadAllBytes(source.path);
            string guid = AssetDatabase.AssetPathToGUID(source.path);
            Assert.Throws<InvalidOperationException>(() => FbxExport.ReplaceAtomically(source.path, path =>
            { File.WriteAllBytes(path, new byte[] { 1, 2, 3 }); throw new InvalidOperationException("failed writer"); }));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(source.path));
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(source.path));
        }
#endif
    }
}
