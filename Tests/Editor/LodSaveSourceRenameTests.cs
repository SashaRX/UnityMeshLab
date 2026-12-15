// LodSaveSourceRenameTests.cs — LOD Gen on a model whose nodes have no LOD suffix (CafeTable_Leg),
// then Overwrite FBX: the save is an edit of the file, not a rebuild. The source node takes _LOD0
// in the same write (its quads kept, its mesh's ID kept), the levels stand beside it under their
// own names, the scene's LODGroup holds the renamed renderer, and a prefab using the model follows.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Fbx;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class LodSaveSourceRenameTests
    {
        string folder;
        string model;

        [SetUp]
        public void SetUp()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            Assume.That(FileIdRebind.ProjectIsText, "the rebind needs Force Text");
            folder = "Assets/MeshLabLodRename_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            model = folder + "/Table.fbx";
            WriteModel(Path.GetFullPath(model));
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(model);
            importer.isReadable = true;
            importer.keepQuads = true;
            importer.weldVertices = false;
            importer.meshCompression = ModelImporterMeshCompression.Off;
            importer.generateSecondaryUV = false;
            importer.SaveAndReimport();
        }

        [TearDown]
        public void TearDown()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (folder != null) AssetDatabase.DeleteAsset(folder);
        }

        // Table: Table_Leg and Table_Top beside each other, each a torus of quads with a UV set.
        static void WriteModel(string path)
        {
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "Table");
            var root = scene.GetRootNode();
            foreach (var (name, x, major) in new[] { ("Table_Leg", 0.0, 40.0), ("Table_Top", 200.0, 60.0) })
            {
                var node = FbxNode.Create(scene, name);
                node.LclTranslation.Set(new FbxDouble3(x, 0, 0));
                node.SetNodeAttribute(FbxStructureEdit.CreateMesh(scene, name, Torus(major, major / 3, 24, 12)));
                root.AddChild(node);
            }
            using var exporter = FbxExporter.Create(manager, "Write");
            int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
            Assert.IsTrue(exporter.Initialize(path, format, io) && exporter.Export(scene));
        }

        static FbxMeshData Torus(double major, double minor, int around, int across)
        {
            var points = new List<double>();
            for (int i = 0; i < around; i++)
                for (int j = 0; j < across; j++)
                {
                    double u = 2 * Math.PI * i / around, v = 2 * Math.PI * j / across;
                    double r = major + minor * Math.Cos(v);
                    points.AddRange(new[] { r * Math.Cos(u), minor * Math.Sin(v), r * Math.Sin(u) });
                }
            var sizes = new List<int>();
            var corners = new List<int>();
            var uvs = new List<double>();
            for (int i = 0; i < around; i++)
                for (int j = 0; j < across; j++)
                {
                    int i1 = (i + 1) % around, j1 = (j + 1) % across;
                    sizes.Add(4);
                    corners.AddRange(new[] { i * across + j, i * across + j1, i1 * across + j1, i1 * across + j });
                    uvs.AddRange(new[] { (double)i / around, (double)j / across, (double)i / around, (j + 1.0) / across,
                        (i + 1.0) / around, (j + 1.0) / across, (i + 1.0) / around, (double)j / across });
                }
            var data = new FbxMeshData { controlPoints = points.ToArray(), polygonSizes = sizes.ToArray(), polygonVertices = corners.ToArray() };
            data.uvNames.Add("map1");
            data.uvs.Add(uvs.ToArray());
            return data;
        }

        static long IdOf(UnityEngine.Object o)
        {
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out _, out long id));
            return id;
        }

        static Mesh MeshAt(string path, string name) => AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().SingleOrDefault(m => m.name == name);

        [Test]
        public void GeneratedLevelsOfUnsuffixedNodes_AreWrittenAsAnEdit_TheSourcesTakeLod0_AndWhatUsesTheModelFollows()
        {
            long legMeshId = IdOf(MeshAt(model, "Table_Leg"));

            // A prefab that uses the model, with a LODGroup on its Leg: it must follow the rename.
            var forPrefab = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(model));
            var prefabLeg = forPrefab.transform.Find("Table_Leg").GetComponent<Renderer>();
            forPrefab.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { prefabLeg }) });
            string prefabPath = folder + "/Table.prefab";
            PrefabUtility.SaveAsPrefabAsset(forPrefab, prefabPath);
            UnityEngine.Object.DestroyImmediate(forPrefab);

            // The model in the open scene, as Setup leaves it: one LODGroup over both parts.
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(model));
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, instance.GetComponentsInChildren<Renderer>()) });
            group.RecalculateBounds();
            var context = new UvToolContext();
            context.Refresh(group);
            var generated = LodPipelineOps.Generate(context, 1, new LodPipelineOps.Options
            {
                count = 1, ratios = new[] { .5f }, core = LodPipelineOps.CoreOptions.Default,
            });
            Assert.IsTrue(generated.ok, generated.error);
            // LOD Gen rebuilds a LODGroup the model does not own: the instance holds a new one.
            group = instance.GetComponent<LODGroup>();
            CollectionAssert.AreEquivalent(new[] { "Table_Leg_LOD0", "Table_Top_LOD0" },
                group.GetLODs()[0].renderers.Select(r => r.name), "LOD Gen named the sources in the scene");

            context.Assets.ToolExportPathChooser = (path, intent, overwrite) => path;
            IReadOnlyList<string> written = null;
            using (var save = context.Assets.SaveModelSteps(true, files => written = files))
                while (save.MoveNext()) { }

            CollectionAssert.AreEqual(new[] { model }, written);
            // An edit of the file: the source's quads as they were, nothing triangulated.
            using (var document = FbxSourceDocument.Load(Path.GetFullPath(model)))
            {
                var names = new List<string>();
                var rootNode = document.Scene.GetRootNode();
                for (int i = 0; i < rootNode.GetChildCount(); i++) names.Add(rootNode.GetChild(i).GetName());
                CollectionAssert.AreEquivalent(new[] { "Table_Leg_LOD0", "Table_Top_LOD0", "Table_Leg_LOD1", "Table_Top_LOD1" }, names);
                var leg = FbxStructureEdit.FindNodes(document.Scene, "Table_Leg_LOD0").Single().GetMesh();
                Assert.AreEqual(24 * 12, leg.GetPolygonCount(), "the source's polygons as the file had them");
                for (int p = 0; p < leg.GetPolygonCount(); p++) Assert.AreEqual(4, leg.GetPolygonSize(p), "quads stay quads");
            }
            var legMesh = MeshAt(model, "Table_Leg_LOD0");
            Assert.IsNotNull(legMesh, "the import names the mesh after its renamed node");
            Assert.AreEqual(legMeshId, IdOf(legMesh), "the renamed mesh keeps its ID");
            Assert.IsNull(MeshAt(model, "Table_Leg"));

            group = instance.GetComponent<LODGroup>();
            Assert.IsNotNull(group, "the scene keeps its LODGroup");
            var lods = group.GetLODs();
            Assert.AreEqual(2, lods.Length);
            foreach (var lod in lods)
                Assert.IsTrue(lod.renderers.All(r => r != null), "every slot holds a renderer");
            CollectionAssert.AreEquivalent(new[] { "Table_Leg_LOD0", "Table_Top_LOD0" }, lods[0].renderers.Select(r => r.name));
            CollectionAssert.AreEquivalent(new[] { "Table_Leg_LOD1", "Table_Top_LOD1" }, lods[1].renderers.Select(r => r.name));
            Assert.IsTrue(lods.SelectMany(l => l.renderers).All(r => PrefabUtility.IsPartOfPrefabInstance(r)), "the imported nodes, not scene copies");
            Assert.AreEqual(4, instance.GetComponentsInChildren<Renderer>().Length, "one object per node, none left over");

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            var prefabSlot = prefab.GetComponent<LODGroup>().GetLODs()[0].renderers.Single();
            Assert.IsNotNull(prefabSlot, "the prefab's slot follows the renamed node");
            Assert.AreEqual("Table_Leg_LOD0", prefabSlot.name);
        }
    }
}
#endif
