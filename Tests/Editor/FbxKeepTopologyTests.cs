// FbxKeepTopologyTests.cs — saves that change a mesh's faces or move a collision node keep the
// file's polygons: quads stay quads, a polygon of more than four corners is cut as Unity's
// import cut it, and only faces that changed are written from Unity's triangles. Those faces
// share the kept polygons' edges they fill and never join points the file keeps apart.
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

        string Import(string name, Action<FbxScene> build, bool keepQuads = false)
        {
            string path = folder + "/" + name + ".fbx";
            Write(path, build);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.isReadable = true;
            importer.keepQuads = keepQuads;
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

        // A triangle's centre along the plate in the file's units (0 to 45, or to fileLength): the import mirrors x and scales the file.
        static float Along(Mesh mesh, int[] triangles, int t, float fileLength = 45)
        {
            var vertices = mesh.vertices;
            float length = vertices.Max(v => Mathf.Abs(v.x));
            float x = Mathf.Abs((vertices[triangles[t * 3]].x + vertices[triangles[t * 3 + 1]].x + vertices[triangles[t * 3 + 2]].x) / 3);
            return x / length * fileLength;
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

        // Half of a quad taken away makes the whole Quads submesh of a Keep Quads import triangles in Unity;
        // in the file only that quad becomes one.
        [Test]
        public void AnEditedQuadOfAKeepQuadsImportLeavesTheOthersQuads()
        {
            string path = Import("plate", scene => Node(scene, scene.GetRootNode(), "Plate", Plate()), keepQuads: true);
            var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Plate");
            int quads = Enumerable.Range(0, imported.subMeshCount).Single(s => imported.GetTopology(s) == MeshTopology.Quads);
            var edited = UnityEngine.Object.Instantiate(imported);
            edited.name = "Plate";
            created.Add(edited);
            var left = edited.GetTriangles(quads).ToList();
            Assert.AreEqual(18, left.Count, "the fixture's three quads");
            int half = Enumerable.Range(0, 6).First(t => Along(edited, edited.GetTriangles(quads), t) < 10);
            left.RemoveRange(half * 3, 3);
            edited.SetTriangles(left, quads);

            Assert.AreEqual(FbxWriteOutcome.Written, FbxExport.WriteRepairs(path, null, new[] { edited }));

            using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
            var plate = FbxStructureEdit.FindNodes(saved.Scene, "Plate").Single().GetMesh();
            CollectionAssert.AreEqual(new[] { 3, 3, 3, 3, 4, 4 }, Sizes(plate), "one half left of the edited quad, the pentagon cut, two quads");
            AssertKeptAsTheFileHasThem(Plate(), plate, new[] { 1, 2 });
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

            var source = Plate();
            AssertKeptAsTheFileHasThem(source, plate, new[] { 1, 2 });
            int second = FindPolygon(plate, Places(source, 1));
            var changed = Polygons(plate).Where(p => plate.GetPolygonSize(p) == 3 && Corners(plate, p).All(c => At(plate, c)[0] <= 10 + 1e-6)).ToList();
            Assert.AreEqual(2, changed.Count, "the changed quad's two triangles");
            var seam = Corners(plate, second).Where(c => Math.Abs(At(plate, c)[0] - 10) < 1e-6).ToArray();
            Assert.AreEqual(2, seam.Length);
            Assert.IsTrue(changed.Any(p => seam.All(Corners(plate, p).Contains)), "a changed triangle runs along the kept quad's edge on its points: the edge is shared");
            Assert.AreEqual(2, Corners(plate, changed[0]).Intersect(Corners(plate, changed[1])).Count(), "the two changed triangles share their diagonal");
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

        // Three quads in a strip along x, 10 apart, with normals and a UV set. The file keeps the
        // first quad (X) apart from the other two (Y1, Y2): its own two points at x = 10, a UV
        // seam. With below, a fourth quad (Y0) under Y1 holds Y's point at (10, 0) in the kept polygons.
        static FbxMeshData SplitStrip(bool below = false)
        {
            var points = new List<double>
            {
                0, 0, 0, 10, 0, 0, 0, 10, 0, 10, 10, 0,                     // 0-3: X
                10, 0, 0, 20, 0, 0, 30, 0, 0, 10, 10, 0, 20, 10, 0, 30, 10, 0, // 4-9: Y
            };
            var sizes = new List<int> { 4, 4, 4 };
            var corners = new List<int> { 0, 1, 3, 2, 4, 5, 8, 7, 5, 6, 9, 8 };
            if (below)
            {
                points.AddRange(new double[] { 10, -10, 0, 20, -10, 0 });  // 10-11
                sizes.Add(4);
                corners.AddRange(new[] { 10, 11, 5, 4 });
            }
            var data = new FbxMeshData { controlPoints = points.ToArray(), polygonSizes = sizes.ToArray(), polygonVertices = corners.ToArray() };
            data.normals = corners.SelectMany(_ => new double[] { 0, 0, 1 }).ToArray();
            data.uvNames.Add("map1");
            data.uvs.Add(corners.SelectMany(c => new[] { (c < 4 ? 0 : 0.5) + points[c * 3] / 60, (points[c * 3 + 1] + 10) / 20 }).ToArray());
            return data;
        }

        // Changed faces as a mesh of their own: triangles over the places given, in that order.
        static FbxMeshData Triangles(double[][] places, params int[] corners)
            => new FbxMeshData
            {
                controlPoints = places.SelectMany(p => p).ToArray(),
                polygonSizes = Enumerable.Repeat(3, corners.Length / 3).ToArray(),
                polygonVertices = corners,
            };

        static readonly double[][] MiddleQuad = { new double[] { 10, 0, 0 }, new double[] { 20, 0, 0 }, new double[] { 20, 10, 0 }, new double[] { 10, 10, 0 } };

        static FbxMesh BuildWelded(FbxScene scene, FbxMeshData file, IReadOnlyList<int> kept, FbxMeshData changed)
            => FbxPolygonCopy.Build(scene, "made", new[]
            {
                new FbxPolygonCopy.Piece { mesh = FbxStructureEdit.CreateMesh(scene, "file", file), polygons = kept },
                new FbxPolygonCopy.Piece { mesh = FbxStructureEdit.CreateMesh(scene, "changed", changed), weld = true },
            }, 0);

        // The file's seam stays open: the changed faces of Y1 take Y2's points along the edge they
        // fill and none of X's, though X's points lie at their corners at x = 10. Distance alone
        // named X's points there, the only ones at that place in the kept polygons.
        [Test]
        public void AWeldedFaceBesideTheFilesSeamTakesNoPointOfTheOtherSide()
        {
            using var manager = FbxManager.Create();
            var scene = FbxScene.Create(manager, "Weld");
            var made = BuildWelded(scene, SplitStrip(), new[] { 0, 2 }, Triangles(MiddleQuad, 0, 1, 2, 0, 2, 3));

            Assert.AreEqual(4, made.GetPolygonCount());
            int x = 0, y2 = 1, t1 = 2, t2 = 3;
            var changedPoints = Corners(made, t1).Union(Corners(made, t2)).ToList();
            CollectionAssert.IsEmpty(changedPoints.Intersect(Corners(made, x)), "no changed corner joins X: the seam the file keeps stays open");
            var y2Edge = Corners(made, y2).Where(c => Math.Abs(At(made, c)[0] - 20) < 1e-9).ToArray();
            Assert.AreEqual(2, y2Edge.Length);
            CollectionAssert.IsSubsetOf(y2Edge, Corners(made, t1), "the face along Y2 shares Y2's edge, point for point");
            Assert.AreEqual(2, Corners(made, t1).Intersect(Corners(made, t2)).Count(), "the two changed faces share their diagonal");
            Assert.AreEqual(10, made.GetControlPointsCount(), "X 4, Y2 4, the changed faces' own 2 at x = 10: as many as the file has");
            AssertKeptAsTheFileHasThem(SplitStrip(), made, new[] { 0, 2 });
        }

        // Of two points at one place (X's and Y0's at (10, 0)), a changed face takes the one whose
        // edge it fills; its neighbour across their diagonal takes the same; the corner at
        // (10, 10), where only X's point is kept and no opened edge leads, keeps a point of its own.
        [Test]
        public void OfTwoPointsAtOnePlaceAWeldedFaceTakesTheOneWhoseEdgeItFills()
        {
            using var manager = FbxManager.Create();
            var scene = FbxScene.Create(manager, "Weld");
            var made = BuildWelded(scene, SplitStrip(below: true), new[] { 0, 2, 3 }, Triangles(MiddleQuad, 0, 1, 2, 0, 2, 3));

            Assert.AreEqual(5, made.GetPolygonCount());
            int x = 0, y0 = 2, t1 = 3, t2 = 4;
            int y0Corner = Corners(made, y0).Single(c => Near(At(made, c), new double[] { 10, 0, 0 }));
            int xCorner = Corners(made, x).Single(c => Near(At(made, c), new double[] { 10, 0, 0 }));
            Assert.AreNotEqual(xCorner, y0Corner, "the file keeps X and Y apart at (10, 0)");
            Assert.AreEqual(y0Corner, made.GetPolygonVertex(t1, 0), "the face along Y0's edge takes Y0's point");
            Assert.AreEqual(y0Corner, made.GetPolygonVertex(t2, 0), "its neighbour across the diagonal takes the same");
            CollectionAssert.IsEmpty(Corners(made, t1).Union(Corners(made, t2)).Intersect(Corners(made, x)), "no changed corner joins X");
            var y0Edge = Corners(made, y0).Where(c => Math.Abs(At(made, c)[1]) < 1e-9).ToArray();
            CollectionAssert.AreEquivalent(y0Edge, Corners(made, t1).Where(y0Edge.Contains).ToArray(), "Y0's top edge is shared, point for point");
            Assert.AreEqual(12, made.GetControlPointsCount(), "as many points as the file has");
            AssertKeptAsTheFileHasThem(SplitStrip(below: true), made, new[] { 0, 2, 3 });
        }

        // A second surface lying on the first (a quad and its back face on their own points): the
        // changed back face takes none of the front's points, whose edges it lies on but opens none of.
        [Test]
        public void AWeldedFaceOnASecondSurfaceStaysApartFromTheFirst()
        {
            using var manager = FbxManager.Create();
            var scene = FbxScene.Create(manager, "Weld");
            var file = new FbxMeshData
            {
                controlPoints = new double[] { 0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0, 0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0 },
                polygonSizes = new[] { 4, 4 },
                polygonVertices = new[] { 0, 1, 2, 3, 4, 7, 6, 5 },
            };
            var back = new[] { new double[] { 0, 0, 0 }, new double[] { 0, 10, 0 }, new double[] { 10, 10, 0 }, new double[] { 10, 0, 0 } };
            var made = BuildWelded(scene, file, new[] { 0 }, Triangles(back, 0, 1, 2, 0, 2, 3));

            Assert.AreEqual(3, made.GetPolygonCount());
            CollectionAssert.IsEmpty(Corners(made, 1).Union(Corners(made, 2)).Intersect(Corners(made, 0)), "the back stays apart from the front");
            Assert.AreEqual(2, Corners(made, 1).Intersect(Corners(made, 2)).Count(), "the back's two faces share their diagonal");
            Assert.AreEqual(8, made.GetControlPointsCount());
        }

        // A fan of changed faces round a place where the file keeps two points apart (A of one
        // kept quad, B of another): the end faces fill an edge of each, so they take A and B; the
        // middle faces are offered both and take neither, in whatever order the faces come.
        [Test]
        public void AFanOfferedTwoPointsTakesNeitherWhateverTheOrderOfItsFaces()
        {
            var file = new FbxMeshData
            {
                controlPoints = new double[]
                {
                    0, 0, 0, -10, 0, 0, -10, -10, 0, 0, -10, 0,   // 0-3: quad A, its point A at 0
                    0, 0, 0, 0, -10, 0, 10, -10, 0, 10, 0, 0,     // 4-7: quad B, its point B at 4
                    -10, 10, 0, 10, 10, 0,                        // 8-9: left out with them
                },
                polygonSizes = new[] { 4, 4, 3, 3 },
                polygonVertices = new[] { 1, 2, 3, 0, 4, 5, 6, 7, 1, 0, 8, 4, 7, 9 },
            };
            var fan = new[] { new double[] { 0, 0, 0 }, new double[] { -10, 0, 0 }, new double[] { -10, 10, 0 }, new double[] { 0, 10, 0 }, new double[] { 10, 10, 0 }, new double[] { 10, 0, 0 } };
            int[] inOrder = { 0, 1, 2, 0, 2, 3, 0, 3, 4, 0, 4, 5 };
            int[] reversed = { 0, 4, 5, 0, 3, 4, 0, 2, 3, 0, 1, 2 };
            foreach (var order in new[] { inOrder, reversed })
            {
                using var manager = FbxManager.Create();
                var scene = FbxScene.Create(manager, "Weld");
                var made = BuildWelded(scene, file, new[] { 0, 1 }, Triangles(fan, order));
                Assert.AreEqual(6, made.GetPolygonCount());
                int a = Corners(made, 0).Single(c => Near(At(made, c), fan[0]));
                int b = Corners(made, 1).Single(c => Near(At(made, c), fan[0]));
                var centres = Enumerable.Range(2, 4).ToDictionary(
                    p => (int)Math.Round(Corners(made, p).Sum(c => At(made, c)[0])),
                    p => made.GetPolygonVertex(p, 0));
                Assert.AreEqual(a, centres[-20], "the face along A's opened edge takes A");
                Assert.AreEqual(b, centres[20], "the face along B's opened edge takes B");
                Assert.AreEqual(centres[-10], centres[10], "the middle faces keep one point of their own");
                CollectionAssert.DoesNotContain(new[] { a, b }, centres[-10], "offered A and B, the middle faces take neither");
                Assert.AreEqual(12, made.GetControlPointsCount());
            }
        }

        // A corner joined to A along one opened edge and to B along the other is in conflict: its
        // neighbour across an edge, which reaches only B, does not settle it to B.
        [Test]
        public void ACornerJoinedToTwoPointsStaysApartThoughItsNeighbourTakesOne()
        {
            var file = new FbxMeshData
            {
                controlPoints = new double[]
                {
                    0, 0, 0, -10, 0, 0, -10, -10, 0, 0, -10, 0,   // 0-3: quad A, its point A at 0
                    0, 0, 0, 10, 0, 0, 10, 10, 0, 5, 10, 0,       // 4-7: quad B, its point B at 4
                    -20, 20, 0, 20, 20, 0,                        // 8-9: left out with them
                },
                polygonSizes = new[] { 4, 4, 3, 3 },
                polygonVertices = new[] { 1, 2, 3, 0, 4, 5, 6, 7, 1, 0, 8, 4, 7, 9 },
            };
            var places = new[] { new double[] { 0, 0, 0 }, new double[] { -10, 0, 0 }, new double[] { 5, 10, 0 }, new double[] { -5, 20, 0 } };
            using var manager = FbxManager.Create();
            var scene = FbxScene.Create(manager, "Weld");
            var made = BuildWelded(scene, file, new[] { 0, 1 }, Triangles(places, 0, 1, 2, 0, 2, 3));

            Assert.AreEqual(4, made.GetPolygonCount());
            int a = Corners(made, 0).Single(c => Near(At(made, c), places[0]));
            int b = Corners(made, 1).Single(c => Near(At(made, c), places[0]));
            Assert.AreEqual(b, made.GetPolygonVertex(3, 0), "the face reaching only B's opened edge takes B");
            CollectionAssert.DoesNotContain(new[] { a, b }, made.GetPolygonVertex(2, 0), "the face joined to both A and B takes neither");
            Assert.AreEqual(10, made.GetControlPointsCount());
        }

        // Where the file has one point at each place, a face filling a hole shares both edges around it.
        [Test]
        public void AWeldedFaceFillingAHoleSharesTheEdgesOnBothSides()
        {
            using var manager = FbxManager.Create();
            var scene = FbxScene.Create(manager, "Weld");
            var file = new FbxMeshData
            {
                controlPoints = Enumerable.Range(0, 8).SelectMany(i => new double[] { (i % 4) * 10, (i / 4) * 10, 0 }).ToArray(),
                polygonSizes = new[] { 4, 4, 4 },
                polygonVertices = new[] { 0, 1, 5, 4, 1, 2, 6, 5, 2, 3, 7, 6 },
            };
            var made = BuildWelded(scene, file, new[] { 0, 2 }, Triangles(MiddleQuad, 0, 1, 2, 0, 2, 3));

            Assert.AreEqual(8, made.GetControlPointsCount(), "no point doubled");
            var changed = Corners(made, 2).Union(Corners(made, 3)).ToList();
            foreach (int kept in new[] { 0, 1 })
                Assert.AreEqual(2, changed.Intersect(Corners(made, kept)).Count(), $"kept quad {kept} shares an edge with the changed faces");
        }

        // An edit beside a seam the file keeps, saved and imported again: the kept quads as the file
        // had them, the seam open, the changed faces sharing Y2's edge, and every face's
        // positions, normals and UVs as the edited mesh has them.
        [Test]
        public void AnEditBesideAFileSeamKeepsTheSeamTheQuadsAndTheAttributes()
        {
            string path = Import("strip", scene => Node(scene, scene.GetRootNode(), "Plate", SplitStrip()));
            var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Plate");
            var edited = UnityEngine.Object.Instantiate(imported);
            edited.name = "Plate";
            created.Add(edited);
            // One face of Y1 turned around: Y1 is changed, X and Y2 are not.
            var triangles = edited.triangles;
            int first = Enumerable.Range(0, triangles.Length / 3).First(t => { float along = Along(edited, triangles, t, 30); return along > 10 && along < 20; });
            (triangles[first * 3 + 1], triangles[first * 3 + 2]) = (triangles[first * 3 + 2], triangles[first * 3 + 1]);
            edited.SetTriangles(triangles, 0);

            Assert.AreEqual(FbxWriteOutcome.Written, FbxExport.WriteRepairs(path, null, new[] { edited }));

            var source = SplitStrip();
            using (var saved = FbxSourceDocument.Load(Path.GetFullPath(path)))
            {
                var plate = FbxStructureEdit.FindNodes(saved.Scene, "Plate").Single().GetMesh();
                CollectionAssert.AreEqual(new[] { 3, 3, 4, 4 }, Sizes(plate), "X and Y2 stay quads, Y1's two faces are triangles");
                Assert.AreEqual(10, plate.GetControlPointsCount(), "as many points as the file has: none joined, none doubled");
                AssertKeptAsTheFileHasThem(source, plate, new[] { 0, 2 });
                int x = FindPolygon(plate, Places(source, 0)), y2 = FindPolygon(plate, Places(source, 2));
                var changed = Polygons(plate).Where(p => plate.GetPolygonSize(p) == 3).ToList();
                var changedPoints = changed.SelectMany(p => Corners(plate, p)).Distinct().ToList();
                CollectionAssert.IsEmpty(changedPoints.Intersect(Corners(plate, x)), "the seam the file keeps stays open");
                Assert.AreEqual(2, changedPoints.Intersect(Corners(plate, y2)).Count(), "the changed faces share Y2's edge");
                Assert.AreEqual(2, Corners(plate, changed[0]).Intersect(Corners(plate, changed[1])).Count(), "the two changed faces share their diagonal");
                Assert.AreEqual(new List<string> { "map1" }, saved.UvSetNames("Plate"), "the UV set keeps its name");
            }

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var after = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Plate");
            CollectionAssert.AreEqual(FaceValues(edited), FaceValues(after), "imported again, every face has the edited mesh's positions, normals and UVs");
        }

        // Each face of a Unity mesh as its corners' values in winding order from the smallest, sorted.
        static List<string> FaceValues(Mesh mesh)
        {
            var copy = MeshAccess.ReadableCopy(mesh);
            try
            {
                var positions = copy.vertices;
                var normals = copy.normals;
                var uvs = copy.uv;
                var triangles = copy.triangles;
                var faces = new List<string>();
                for (int t = 0; t + 2 < triangles.Length; t += 3)
                {
                    var corners = Enumerable.Range(0, 3).Select(k =>
                    {
                        int v = triangles[t + k];
                        return $"{R(positions[v].x)},{R(positions[v].y)},{R(positions[v].z)}|{R(normals[v].x)},{R(normals[v].y)},{R(normals[v].z)}|{R(uvs[v].x)},{R(uvs[v].y)}";
                    }).ToList();
                    int start = corners.IndexOf(corners.OrderBy(c => c, StringComparer.Ordinal).First());
                    faces.Add(string.Join(" ", Enumerable.Range(0, 3).Select(k => corners[(start + k) % 3])));
                }
                faces.Sort(StringComparer.Ordinal);
                return faces;
            }
            finally { UnityEngine.Object.DestroyImmediate(copy); }
        }

        // Four places, and never "-0".
        static string R(float v) => (Math.Round(v, 4) + 0.0).ToString("F4", System.Globalization.CultureInfo.InvariantCulture);

        static IEnumerable<int> Polygons(FbxMesh mesh) => Enumerable.Range(0, mesh.GetPolygonCount());

        static int[] Corners(FbxMesh mesh, int polygon)
            => Enumerable.Range(0, mesh.GetPolygonSize(polygon)).Select(k => mesh.GetPolygonVertex(polygon, k)).ToArray();

        static double[] At(FbxMesh mesh, int point)
        {
            var v = mesh.GetControlPointAt(point);
            return new[] { v.X, v.Y, v.Z };
        }

        static bool Near(double[] a, double[] b) => Math.Abs(a[0] - b[0]) < 1e-6 && Math.Abs(a[1] - b[1]) < 1e-6 && Math.Abs(a[2] - b[2]) < 1e-6;

        // A polygon's corners' places in the file data, in winding order.
        static double[][] Places(FbxMeshData data, int polygon)
        {
            int start = data.polygonSizes.Take(polygon).Sum();
            return Enumerable.Range(0, data.polygonSizes[polygon])
                .Select(k => { int c = data.polygonVertices[start + k]; return new[] { data.controlPoints[c * 3], data.controlPoints[c * 3 + 1], data.controlPoints[c * 3 + 2] }; })
                .ToArray();
        }

        // The polygon whose corners lie at these places in this winding, from any first corner; -1 when none.
        static int FindPolygon(FbxMesh mesh, double[][] places)
        {
            foreach (int p in Polygons(mesh))
            {
                if (mesh.GetPolygonSize(p) != places.Length) continue;
                var corners = Corners(mesh, p);
                for (int shift = 0; shift < places.Length; shift++)
                    if (Enumerable.Range(0, places.Length).All(k => Near(At(mesh, corners[(k + shift) % places.Length]), places[k]))) return p;
            }
            return -1;
        }

        // The kept polygons are in the mesh with their corner count, their winding and their
        // control points: a point of the file is one point of the mesh, two points of the file two.
        static void AssertKeptAsTheFileHasThem(FbxMeshData file, FbxMesh mesh, IReadOnlyList<int> kept)
        {
            var pointOf = new Dictionary<int, int>();
            foreach (int polygon in kept)
            {
                int p = FindPolygon(mesh, Places(file, polygon));
                Assert.GreaterOrEqual(p, 0, $"the file's polygon {polygon} is in the mesh as it was ({file.polygonSizes[polygon]} corners, its winding)");
                int start = file.polygonSizes.Take(polygon).Sum();
                var corners = Corners(mesh, p);
                int shift = Enumerable.Range(0, corners.Length).First(s => Near(At(mesh, corners[s]), Places(file, polygon)[0]));
                for (int k = 0; k < corners.Length; k++)
                {
                    int filePoint = file.polygonVertices[start + k], point = corners[(k + shift) % corners.Length];
                    if (pointOf.TryGetValue(filePoint, out int had)) Assert.AreEqual(had, point, $"the file's point {filePoint} stays one point");
                    else
                    {
                        Assert.IsFalse(pointOf.ContainsValue(point), $"the file's point {filePoint} stays apart from the others");
                        pointOf[filePoint] = point;
                    }
                }
            }
        }
    }
}
#endif
