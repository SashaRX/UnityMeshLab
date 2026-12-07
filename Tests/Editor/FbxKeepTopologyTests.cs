// FbxKeepTopologyTests.cs — saves that change a mesh's faces or move a collision node keep the
// file's polygons: quads stay quads, a polygon of more than four corners is cut as Unity's
// import cut it, and only faces that changed are written from Unity's triangles.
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
    public class FbxKeepTopologyTests
    {
        string folder;
        readonly List<UnityEngine.Object> created = new List<UnityEngine.Object>();

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/MeshLabKeepTopology_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in created) if (o) UnityEngine.Object.DestroyImmediate(o);
            created.Clear();
            AssetDatabase.DeleteAsset(folder);
        }

        static void Write(string path, Action<FbxScene> build)
        {
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "Topology");
            build(scene);
            using var exporter = FbxExporter.Create(manager, "Write");
            int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
            Assert.IsTrue(exporter.Initialize(Path.GetFullPath(path), format, io) && exporter.Export(scene));
        }

        static FbxNode Node(FbxScene scene, FbxNode parent, string name, FbxMeshData data)
        {
            var node = FbxNode.Create(scene, name);
            if (data != null) node.SetNodeAttribute(FbxStructureEdit.CreateMesh(scene, name, data));
            parent.AddChild(node);
            return node;
        }

        string Import(string name, Action<FbxScene> build)
        {
            string path = folder + "/" + name + ".fbx";
            Write(path, build);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.isReadable = true;
            importer.SaveAndReimport();
            return path;
        }

        static int[] Sizes(FbxMesh mesh) => Enumerable.Range(0, mesh.GetPolygonCount()).Select(mesh.GetPolygonSize).OrderBy(s => s).ToArray();

        // Three quads in a strip and a pentagon after them, with a UV set.
        static FbxMeshData Plate()
        {
            var points = new List<double>();
            for (int row = 0; row < 2; row++)
                for (int x = 0; x < 4; x++) points.AddRange(new double[] { x * 10, row * 10, 0 });
            points.AddRange(new double[] { 40, 0, 0, 45, 5, 0, 40, 10, 0 });
            var corners = new List<int>();
            for (int q = 0; q < 3; q++) corners.AddRange(new[] { q, q + 1, 5 + q, 4 + q });
            corners.AddRange(new[] { 3, 8, 9, 10, 7 });
            var data = new FbxMeshData
            {
                controlPoints = points.ToArray(),
                polygonSizes = new[] { 4, 4, 4, 5 },
                polygonVertices = corners.ToArray(),
            };
            data.uvNames.Add("map1");
            data.uvs.Add(corners.SelectMany(c => new[] { points[c * 3] / 45, points[c * 3 + 1] / 10 }).ToArray());
            return data;
        }

        // A triangle's centre along the plate in the file's units (0 to 45): the import mirrors x and scales the file.
        static float Along(Mesh mesh, int[] triangles, int t)
        {
            var vertices = mesh.vertices;
            float length = vertices.Max(v => Mathf.Abs(v.x));
            float x = Mathf.Abs((vertices[triangles[t * 3]].x + vertices[triangles[t * 3 + 1]].x + vertices[triangles[t * 3 + 2]].x) / 3);
            return x / length * 45;
        }

        [Test]
        public void AFaceEditKeepsTheFilesOtherPolygonsAsTheyAre()
        {
            string path = Import("plate", scene => Node(scene, scene.GetRootNode(), "Plate", Plate()));
            var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Plate");
            var edited = UnityEngine.Object.Instantiate(imported);
            edited.name = "Plate";
            created.Add(edited);
            // The third quad's faces removed.
            var triangles = edited.triangles;
            var left = new List<int>();
            for (int t = 0; t < triangles.Length; t += 3)
            {
                float x = Along(edited, triangles, t / 3);
                if (x > 20 && x < 30) continue;
                left.AddRange(new[] { triangles[t], triangles[t + 1], triangles[t + 2] });
            }
            Assert.AreEqual(triangles.Length - 6, left.Count, "the fixture's third quad is two triangles");
            edited.SetTriangles(left, 0);

            Assert.AreEqual(FbxWriteOutcome.Written, FbxExport.WriteRepairs(path, null, new[] { edited }));

            using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
            var plate = FbxStructureEdit.FindNodes(saved.Scene, "Plate").Single().GetMesh();
            CollectionAssert.AreEqual(new[] { 3, 3, 3, 4, 4 }, Sizes(plate), "two quads as quads, the pentagon cut as Unity cut it, the removed quad gone");
            Assert.AreEqual(new List<string> { "map1" }, saved.UvSetNames("Plate"), "the UV set keeps its name");
        }

        // A file without normals cannot hold edited ones beside its polygons: the mesh is written whole, with them.
        [Test]
        public void EditedNormalsOfAFileWithoutNormalsAreWrittenWithTheWholeMesh()
        {
            string path = Import("plate", scene => Node(scene, scene.GetRootNode(), "Plate", Plate()));
            var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Plate");
            var edited = UnityEngine.Object.Instantiate(imported);
            edited.name = "Plate";
            created.Add(edited);
            edited.normals = edited.normals.Select(n => (n + new Vector3(0.3f, 0.2f, 0)).normalized).ToArray();

            Assert.AreEqual(FbxWriteOutcome.Written, FbxExport.WriteRepairs(path, null, new[] { edited }));

            using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
            var plate = FbxStructureEdit.FindNodes(saved.Scene, "Plate").Single().GetMesh();
            Assert.IsNotNull(FbxLayerChannels.NormalElement(plate), "the edited normals are in the file");
        }

        [Test]
        public void AFaceAddedByAnEditIsWrittenBesideTheKeptPolygons()
        {
            string path = Import("plate", scene => Node(scene, scene.GetRootNode(), "Plate", Plate()));
            var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Plate");
            var edited = UnityEngine.Object.Instantiate(imported);
            edited.name = "Plate";
            created.Add(edited);
            // One face of the first quad turned around: that quad is changed, the rest is not.
            var triangles = edited.triangles;
            int first = Enumerable.Range(0, triangles.Length / 3).First(t => Along(edited, triangles, t) < 10);
            (triangles[first * 3 + 1], triangles[first * 3 + 2]) = (triangles[first * 3 + 2], triangles[first * 3 + 1]);
            edited.SetTriangles(triangles, 0);

            Assert.AreEqual(FbxWriteOutcome.Written, FbxExport.WriteRepairs(path, null, new[] { edited }));

            using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
            var plate = FbxStructureEdit.FindNodes(saved.Scene, "Plate").Single().GetMesh();
            CollectionAssert.AreEqual(new[] { 3, 3, 3, 3, 3, 4, 4 }, Sizes(plate), "the untouched quads stay, the changed quad's two faces are triangles");
            Assert.AreEqual(Plate().controlPoints.Length / 3, plate.GetControlPointsCount(), "the changed faces share the kept quads' corners: no seam, no doubled points");
        }

        [Test]
        public void AFileShadedBySmoothingAloneIsWrittenWithTheWholeMesh()
        {
            // The plate as ASCII, given smoothing groups by polygon and no normals.
            string path = folder + "/smoothed.fbx";
            using (var manager = FbxManager.Create())
            {
                var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
                manager.SetIOSettings(io);
                var scene = FbxScene.Create(manager, "Topology");
                Node(scene, scene.GetRootNode(), "Plate", Plate());
                using var exporter = FbxExporter.Create(manager, "Write");
                int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX ascii (*.fbx)");
                Assert.IsTrue(exporter.Initialize(Path.GetFullPath(path), format, io) && exporter.Export(scene));
            }
            string text = File.ReadAllText(Path.GetFullPath(path));
            int layer = text.IndexOf("Layer: 0 {", StringComparison.Ordinal);
            Assert.Greater(layer, 0, "the ASCII file has a layer");
            text = text.Insert(text.IndexOf('{', layer) + 1, "\n\t\t\tLayerElement:  {\n\t\t\t\tType: \"LayerElementSmoothing\"\n\t\t\t\tTypedIndex: 0\n\t\t\t}");
            text = text.Insert(layer, "LayerElementSmoothing: 0 {\n\t\t\tVersion: 102\n\t\t\tName: \"\"\n\t\t\tMappingInformationType: \"ByPolygon\"\n"
                + "\t\t\tReferenceInformationType: \"Direct\"\n\t\t\tSmoothing: *4 {\n\t\t\t\ta: 1,2,1,2\n\t\t\t} \n\t\t}\n\t\t");
            File.WriteAllText(Path.GetFullPath(path), text);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.isReadable = true;
            importer.SaveAndReimport();
            Assert.IsTrue(FbxUvSetNames.ReadLayers(Path.GetFullPath(path)).smoothing.TryGetValue("Plate", out bool smoothed) && smoothed,
                "the fixture has smoothing groups");

            var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Plate");
            var edited = UnityEngine.Object.Instantiate(imported);
            edited.name = "Plate";
            created.Add(edited);
            var triangles = edited.triangles;
            int first = Enumerable.Range(0, triangles.Length / 3).First(t => Along(edited, triangles, t) < 10);
            (triangles[first * 3 + 1], triangles[first * 3 + 2]) = (triangles[first * 3 + 2], triangles[first * 3 + 1]);
            edited.SetTriangles(triangles, 0);

            Assert.AreEqual(FbxWriteOutcome.Written, FbxExport.WriteRepairs(path, null, new[] { edited }));

            using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
            var plate = FbxStructureEdit.FindNodes(saved.Scene, "Plate").Single().GetMesh();
            Assert.IsNotNull(FbxLayerChannels.NormalElement(plate), "the shading is kept as Unity's normals");
        }

        // A cube of six quads, side 50.
        static FbxMeshData Cube()
        {
            var points = new List<double>();
            for (int i = 0; i < 8; i++) points.AddRange(new double[] { (i & 1) * 50, ((i >> 1) & 1) * 50, ((i >> 2) & 1) * 50 });
            return new FbxMeshData
            {
                controlPoints = points.ToArray(),
                polygonSizes = Enumerable.Repeat(4, 6).ToArray(),
                polygonVertices = new[] { 0, 2, 3, 1, 4, 5, 7, 6, 0, 1, 5, 4, 2, 6, 7, 3, 0, 4, 6, 2, 1, 3, 7, 5 },
            };
        }

        [Test]
        public void ACollisionNodeTakenToTheRootKeepsItsQuads()
        {
            string path = Import("bench", scene =>
            {
                var bench = Node(scene, scene.GetRootNode(), "Bench", null);
                Node(scene, bench, "Seat", Cube());
                var col = Node(scene, bench, "Seat_COL", Cube());
                col.LclTranslation.Set(new FbxDouble3(39.2, 0, 0.2));
                col.LclRotation.Set(new FbxDouble3(0, 30, 0));
            });
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var importedCol = model.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
            Assert.IsNotNull(LodHierarchy.OffsetFromRoot(model.transform, importedCol.transform), "the fixture's collision node is offset");
            var toRoot = model.transform.worldToLocalMatrix * importedCol.transform.localToWorldMatrix;
            var expected = MeshAccess.ReadableCopy(importedCol.sharedMesh);
            created.Add(expected);
            expected.vertices = expected.vertices.Select(v => toRoot.MultiplyPoint3x4(v)).ToArray();

            Assert.IsTrue(FbxCollisionPlacement.BakeOffsets(path));

            using (var saved = FbxSourceDocument.Load(Path.GetFullPath(path)))
            {
                var col = FbxStructureEdit.FindNodes(saved.Scene, "Seat_COL").Single().GetMesh();
                CollectionAssert.AreEqual(Enumerable.Repeat(4, 6).ToArray(), Sizes(col), "six quads, moved, not rebuilt from triangles");
                Assert.AreEqual(8, col.GetControlPointsCount());
            }
            var after = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var baked = after.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
            Assert.IsNull(LodHierarchy.OffsetFromRoot(after.transform, baked.transform), "the node sits at the root's placement");
            var bakedMesh = MeshAccess.ReadableCopy(baked.sharedMesh);
            created.Add(bakedMesh);
            Assert.IsNull(FbxCollisionPlacement.SurfaceDifference(bakedMesh, expected), "its surface stays where it was");
        }

        // A face written beside kept polygons shares their corners, but two corners of its own
        // never become one point: a thin face keeps its shape.
        [Test]
        public void AWeldedPieceNeverJoinsTwoOfItsOwnCorners()
        {
            using var manager = FbxManager.Create();
            var scene = FbxScene.Create(manager, "Weld");
            var kept = FbxStructureEdit.CreateMesh(scene, "kept", new FbxMeshData
            {
                controlPoints = new double[] { 0, 0, 0, 100, 0, 0, 100, 100, 0, 0, 100, 0 },
                polygonSizes = new[] { 4 }, polygonVertices = new[] { 0, 1, 2, 3 },
            });
            // Its first two corners lie within a millionth of the extent of the kept quad's corner at the origin.
            var thin = FbxStructureEdit.CreateMesh(scene, "thin", new FbxMeshData
            {
                controlPoints = new double[] { 0, 0, 0, 0.00005, 0, 0, 0, -10, 0 },
                polygonSizes = new[] { 3 }, polygonVertices = new[] { 0, 2, 1 },
            });
            var made = FbxPolygonCopy.Build(scene, "made", new[]
            {
                new FbxPolygonCopy.Piece { mesh = kept },
                new FbxPolygonCopy.Piece { mesh = thin, weld = true },
            }, 0);
            Assert.AreEqual(2, made.GetPolygonCount());
            var corners = Enumerable.Range(0, 3).Select(k => made.GetPolygonVertex(1, k)).ToList();
            Assert.AreEqual(3, corners.Distinct().Count(), "the thin face keeps three points");
            Assert.AreEqual(made.GetPolygonVertex(0, 0), corners[0], "its corner at the kept corner shares that point");
            Assert.AreEqual(6, made.GetControlPointsCount());
        }
    }
}
#endif
