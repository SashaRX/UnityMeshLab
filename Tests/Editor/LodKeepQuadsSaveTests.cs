// LodKeepQuadsSaveTests.cs — LOD Gen on a model imported with Keep Quads, saved into its FBX: the level is written as
// quads, and in the scene every submesh of the file's meshes is drawn in the material the file gives its faces.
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
    public sealed class LodKeepQuadsSaveTests
    {
        const int Sides = 32, Rings = 24;
        string folder;
        string model;

        [SetUp]
        public void SetUp()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            folder = "Assets/MeshLabLodQuads_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            model = folder + "/Column.fbx";
        }

        [TearDown]
        public void TearDown()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (folder != null) AssetDatabase.DeleteAsset(folder);
        }

        // Column: a turned shape around y, its side in quads, Metal below the middle and Wood above it, with a cap of
        // triangles in Wood on top. Its import with Keep Quads has three submeshes, two of them Wood. Base stands beside
        // it, so the model has a root with two children.
        static void WriteModel(string path)
        {
            var points = new List<double>();
            for (int r = 0; r <= Rings; r++)
                for (int s = 0; s < Sides; s++)
                {
                    double y = (double)r / Rings, angle = 2 * Math.PI * s / Sides, wide = 40 + 12 * Math.Sin(y * Math.PI * 3);
                    points.AddRange(new[] { Math.Cos(angle) * wide, y * 200 - 100, Math.Sin(angle) * wide });
                }
            int top = points.Count / 3;
            points.AddRange(new double[] { 0, 100, 0 });
            var corners = new List<int>();
            var sizes = new List<int>();
            var materials = new List<int>();
            var uvs = new List<double>();
            for (int r = 0; r < Rings; r++)
                for (int s = 0; s < Sides; s++)
                {
                    int next = (s + 1) % Sides;
                    corners.AddRange(new[] { r * Sides + s, (r + 1) * Sides + s, (r + 1) * Sides + next, r * Sides + next });
                    sizes.Add(4);
                    materials.Add(r < Rings / 2 ? 1 : 0);
                    double u = (double)s / Sides, u1 = (s + 1.0) / Sides, v = (double)r / Rings, v1 = (r + 1.0) / Rings;
                    uvs.AddRange(new[] { u, v, u, v1, u1, v1, u1, v });
                }
            for (int s = 0; s < Sides; s++)
            {
                int next = (s + 1) % Sides;
                foreach (int p in new[] { top, Rings * Sides + next, Rings * Sides + s })
                {
                    corners.Add(p);
                    uvs.AddRange(new[] { points[p * 3] / 200 + .5, points[p * 3 + 2] / 200 + .5 });
                }
                sizes.Add(3);
                materials.Add(0);
            }
            var data = new FbxMeshData
            {
                controlPoints = points.ToArray(), polygonSizes = sizes.ToArray(), polygonVertices = corners.ToArray(), polygonMaterials = materials.ToArray(),
            };
            data.uvNames.Add("map1");
            data.uvs.Add(uvs.ToArray());

            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "Column");
            var wood = FbxSurfacePhong.Create(scene, "Wood");
            var metal = FbxSurfacePhong.Create(scene, "Metal");
            foreach (var (name, x) in new[] { ("Column", 0.0), ("Base", 300.0) })
            {
                var node = FbxNode.Create(scene, name);
                node.LclTranslation.Set(new FbxDouble3(x, 0, 0));
                node.SetNodeAttribute(FbxStructureEdit.CreateMesh(scene, name, data));
                node.AddMaterial(wood);
                node.AddMaterial(metal);
                scene.GetRootNode().AddChild(node);
            }
            using var exporter = FbxExporter.Create(manager, "Write");
            int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
            Assert.IsTrue(exporter.Initialize(path, format, io) && exporter.Export(scene));
        }

        GameObject Import(bool keepQuads)
        {
            WriteModel(Path.GetFullPath(model));
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(model);
            importer.isReadable = true;
            importer.keepQuads = keepQuads;
            importer.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            importer.meshCompression = ModelImporterMeshCompression.Off;
            importer.generateSecondaryUV = false;
            importer.SaveAndReimport();
            return (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(model));
        }

        // Every submesh with the material its faces have in the file: Metal below the middle, Wood above it.
        static void AssertDrawnAsInTheFile(GameObject instance)
        {
            var renderers = instance.GetComponentsInChildren<MeshRenderer>();
            foreach (var renderer in renderers)
            {
                var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                var materials = renderer.sharedMaterials;
                Assert.AreEqual(mesh.subMeshCount, materials.Length, $"{renderer.name}: a material for each submesh, and none over");
                var points = mesh.vertices;
                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    // A level in the scene holds a material's faces in the first of its submeshes; the file has no empty one.
                    if (mesh.GetIndexCount(s) == 0) continue;
                    float height = mesh.GetTriangles(s).Average(v => points[v].y);
                    Assert.AreEqual(height < 0 ? "Metal" : "Wood", materials[s].name, $"{renderer.name}, submesh {s} ({mesh.GetTopology(s)})");
                }
            }
        }

        static void GenerateAndSave(GameObject instance)
        {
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
            AssertDrawnAsInTheFile(instance);
            context.Assets.ToolExportPathChooser = (path, intent, overwrite) => path;
            IReadOnlyList<string> written = null;
            using (var save = context.Assets.SaveModelSteps(true, files => written = files))
                while (save.MoveNext()) { }
            Assert.IsNotNull(written);
            Assert.AreEqual(1, written.Count);
        }

        // The polygons of a node's mesh in the file, by their corners.
        (int quads, int triangles) Polygons(string node)
        {
            using var document = FbxSourceDocument.Load(Path.GetFullPath(model));
            var mesh = FbxStructureEdit.FindNodes(document.Scene, node).Single().GetMesh();
            var sizes = Enumerable.Range(0, mesh.GetPolygonCount()).Select(mesh.GetPolygonSize).ToList();
            return (sizes.Count(n => n == 4), sizes.Count(n => n == 3));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ALevelOfAModelWithQuadsIsWrittenAsQuads_AndDrawnInItsMaterials(bool connected)
        {
            var instance = Import(keepQuads: true);
            var column = instance.transform.Find("Column").GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(3, column.subMeshCount, "the fixture: quads and triangles of Wood, quads of Metal");
            AssertDrawnAsInTheFile(instance);
            if (!connected) PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);

            GenerateAndSave(instance);

            Assert.AreEqual((Sides * Rings, Sides), Polygons("Column_LOD0"), "the source's polygons as the file had them");
            var (quads, triangles) = Polygons("Column_LOD1");
            Assert.Greater(quads * 2, triangles, "most of the level is quads");
            Assert.Less(quads * 2 + triangles, 2 * Sides * Rings + Sides);
            Assert.AreEqual(4, instance.GetComponentsInChildren<MeshRenderer>().Length);
            AssertDrawnAsInTheFile(instance);
        }

        [Test]
        public void AModelImportedAsTrianglesGetsTheTrianglesOfItsLevel()
        {
            var instance = Import(keepQuads: false);
            GenerateAndSave(instance);
            Assert.AreEqual(0, Polygons("Column_LOD1").quads, "a quad would be cut along a diagonal nobody looked at");
            Assert.AreEqual((Sides * Rings, Sides), Polygons("Column_LOD0"));
            AssertDrawnAsInTheFile(instance);
        }
    }
}
#endif
