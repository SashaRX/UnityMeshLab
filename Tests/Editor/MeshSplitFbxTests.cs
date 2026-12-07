// MeshSplitFbxTests.cs — Split by Material of an FBX node, saved into the FBX document: each part
// becomes a node of its own, the source node's mesh leaves the file, the scene takes the new nodes.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Fbx;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class MeshSplitFbxTests
    {
        string folder;
        readonly List<UnityEngine.Object> created = new List<UnityEngine.Object>();

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/MeshLabSplitFbx_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in created) if (o) UnityEngine.Object.DestroyImmediate(o);
            created.Clear();
            AssetDatabase.DeleteAsset(folder);
        }

        // Crate: two quads side by side, the first of material Wood, the second of Metal. Other: a
        // quad of its own further away, so the model has a root with two children.
        static void WriteModel(string path)
        {
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "Split");
            var crateMesh = FbxStructureEdit.CreateMesh(scene, "Crate", new FbxMeshData
            {
                controlPoints = new double[] { 0, 0, 0, 100, 0, 0, 100, 100, 0, 0, 100, 0, 200, 0, 0, 200, 100, 0 },
                polygonSizes = new[] { 4, 4 }, polygonVertices = new[] { 0, 1, 2, 3, 1, 4, 5, 2 },
                polygonMaterials = new[] { 0, 1 },
            });
            var otherMesh = FbxStructureEdit.CreateMesh(scene, "Other", new FbxMeshData
            {
                controlPoints = new double[] { 0, 0, 0, 50, 0, 0, 50, 50, 0, 0, 50, 0 },
                polygonSizes = new[] { 4 }, polygonVertices = new[] { 0, 1, 2, 3 }, polygonMaterials = new[] { 0 },
            });
            var wood = FbxSurfacePhong.Create(scene, "Wood");
            var metal = FbxSurfacePhong.Create(scene, "Metal");
            var crate = FbxNode.Create(scene, "Crate");
            crate.SetNodeAttribute(crateMesh);
            crate.AddMaterial(wood);
            crate.AddMaterial(metal);
            scene.GetRootNode().AddChild(crate);
            var other = FbxNode.Create(scene, "Other");
            other.LclTranslation.Set(new FbxDouble3(500, 0, 0));
            other.SetNodeAttribute(otherMesh);
            other.AddMaterial(wood);
            scene.GetRootNode().AddChild(other);
            using var exporter = FbxExporter.Create(manager, "Write");
            int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
            Assert.IsTrue(exporter.Initialize(path, format, io) && exporter.Export(scene));
        }

        (string path, GameObject instance) Model()
        {
            string path = folder + "/model.fbx";
            WriteModel(Path.GetFullPath(path));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.isReadable = true;
            importer.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            importer.SaveAndReimport();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            created.Add(instance);
            return (path, instance);
        }

        static MeshRenderer Renderer(GameObject root, string name)
            => root.GetComponentsInChildren<MeshRenderer>(true).Single(r => r.name == name);

        static void SplitCrate(UvToolContext ctx)
        {
            var report = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(1, report.split.Count, "the crate has two materials");
            Assert.AreEqual(1, MeshSplitMerge.SplitByMaterial(ctx, report.split, "test split"));
        }

        [Test]
        public void SplitInALodGroupWritesThePartsBesideTheNodeAndTheSceneTakesThem()
        {
            var (path, instance) = Model();
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);
            var record = MeshSplitRecords.Find(Renderer(instance, "Crate_Wood").GetComponent<MeshFilter>().sharedMesh, path);
            Assert.IsNotNull(record, "the part knows the node it came from");
            Assert.IsFalse(record.Refused, record.refusal);
            Assert.AreEqual("Crate", record.source.nodeName);
            Assert.IsFalse(record.underSource, "in a LODGroup the parts go beside the node");

            ctx.Assets.ExportFbxPublic(true);

            using (var saved = FbxSourceDocument.Load(Path.GetFullPath(path)))
            {
                Assert.IsEmpty(FbxStructureEdit.FindNodes(saved.Scene, "Crate"), "the split node left the file");
                foreach (var (name, material) in new[] { ("Crate_Wood", "Wood"), ("Crate_Metal", "Metal") })
                {
                    var node = FbxStructureEdit.FindNodes(saved.Scene, name).Single();
                    Assert.AreEqual(1, node.GetMaterialCount(), name);
                    Assert.AreEqual(material, node.GetMaterial(0).GetName(), name);
                    Assert.AreEqual(4, node.GetMesh().GetControlPointsCount(), $"{name}: the one quad of its material");
                }
                Assert.AreEqual(1, FbxStructureEdit.FindNodes(saved.Scene, "Other").Count, "a node the split did not take stays");
            }
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            CollectionAssert.AreEquivalent(new[] { "Crate_Wood", "Crate_Metal", "Other" }, model.GetComponentsInChildren<MeshRenderer>().Select(r => r.name));
            // The scene's parts gave their LOD slots to the imported nodes and went.
            var slots = group.GetLODs()[0].renderers;
            CollectionAssert.AreEquivalent(new[] { "Crate_Wood", "Crate_Metal", "Other" }, slots.Select(r => r.name));
            Assert.IsTrue(slots.All(r => r != null && PrefabUtility.IsPartOfPrefabInstance(r)), "every slot holds a renderer of the model");
            Assert.AreEqual(3, instance.GetComponentsInChildren<MeshRenderer>().Length, "no part left twice");
            foreach (var r in slots)
                Assert.AreEqual(path, AssetDatabase.GetAssetPath(r.GetComponent<MeshFilter>().sharedMesh), r.name);
        }

        [Test]
        public void SplitOfAMeshShownAloneKeepsTheNodeAsTheContainerOfItsParts()
        {
            var (path, instance) = Model();
            var crate = Renderer(instance, "Crate");
            var ctx = new UvToolContext();
            ctx.RefreshStandalone(crate);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);
            Assert.AreSame(crate.gameObject, ctx.StandaloneRoot, "the crate's object holds its parts");
            Assert.AreEqual(path, ctx.SourceFbxPath, "the parts still know their FBX");

            ctx.Assets.ExportFbxPublic(true);

            using (var saved = FbxSourceDocument.Load(Path.GetFullPath(path)))
            {
                var node = FbxStructureEdit.FindNodes(saved.Scene, "Crate").Single();
                Assert.IsNull(node.GetMesh(), "the node stays without its mesh");
                CollectionAssert.AreEquivalent(new[] { "Crate_Wood", "Crate_Metal" },
                    Enumerable.Range(0, node.GetChildCount()).Select(i => node.GetChild(i).GetName()), "its parts are its children");
            }
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var modelCrate = model.transform.Find("Crate");
            Assert.IsNotNull(modelCrate);
            Assert.IsNull(modelCrate.GetComponent<MeshRenderer>(), "the imported crate is a container");
            Assert.AreEqual(2, modelCrate.GetComponentsInChildren<MeshRenderer>().Length);
            var shown = instance.transform.Find("Crate").GetComponentsInChildren<MeshRenderer>(true);
            Assert.AreEqual(2, shown.Length, "the scene holds the imported parts once");
            Assert.IsTrue(shown.All(r => PrefabUtility.IsPartOfPrefabInstance(r)));
            Assert.AreEqual(2, ctx.MeshEntries.Count, "the tab shows the written parts");
        }

        [Test]
        public void TwoPartsOfOneNameAreRefused()
        {
            var plan = new FbxStructurePlan();
            var source = new MeshMergeRecords.Part { meshName = "Crate", nodeName = "Crate" };
            var mesh = new Mesh { name = "Crate_Wood" };
            created.Add(mesh);
            var record = new MeshSplitRecords.Record { part = mesh, fbxPath = folder + "/model.fbx", source = source, name = "Crate_Wood" };
            var method = typeof(FbxStructureWrite).GetMethod("PlanSplitPart", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            method.Invoke(null, new object[] { plan, record, new MeshEntry(), mesh });
            method.Invoke(null, new object[] { plan, record, new MeshEntry(), mesh });
            Assert.AreEqual(1, plan.splits.Count);
            Assert.AreEqual(1, plan.splits[0].parts.Count);
            StringAssert.Contains("two parts named 'Crate_Wood'", plan.refusals.Single());
        }
    }
}
#endif
