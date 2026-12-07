// FbxGeometryCleanupTests.cs — Cleanup's geometry fixes (faces without area, repeated faces,
// unused points) saved into the FBX as edits of the file's own polygons: what is left keeps
// its polygons, corners and values as the file has them.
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
    public class FbxGeometryCleanupTests
    {
        string folder;
        readonly List<UnityEngine.Object> created = new List<UnityEngine.Object>();

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/MeshLabGeometryCleanup_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in created) if (o) UnityEngine.Object.DestroyImmediate(o);
            created.Clear();
            AssetDatabase.DeleteAsset(folder);
        }

        // Three quads in a strip (points 0-7), more points above them (8-13), and the extra
        // polygons a case adds; a UV set from the points.
        static FbxMeshData Strip(IEnumerable<int[]> extra)
        {
            var points = new List<double>();
            for (int row = 0; row < 2; row++)
                for (int x = 0; x < 4; x++) points.AddRange(new double[] { x * 10, row * 10, 0 });
            for (int x = 0; x < 4; x++) points.AddRange(new double[] { x * 10, 20, 0 });
            points.AddRange(new double[] { 0, 30, 0, 10, 30, 0 });
            var polygons = new List<int[]>();
            for (int q = 0; q < 3; q++) polygons.Add(new[] { q, q + 1, 5 + q, 4 + q });
            polygons.AddRange(extra);
            var corners = polygons.SelectMany(p => p).ToArray();
            var data = new FbxMeshData
            {
                controlPoints = points.ToArray(),
                polygonSizes = polygons.Select(p => p.Length).ToArray(),
                polygonVertices = corners,
            };
            data.uvNames.Add("map1");
            data.uvs.Add(corners.SelectMany(c => new[] { points[c * 3] / 37, points[c * 3 + 1] / 31 }).ToArray());
            return data;
        }

        string Import(FbxMeshData data)
        {
            string path = folder + "/strip.fbx";
            using (var manager = FbxManager.Create())
            {
                var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
                manager.SetIOSettings(io);
                var scene = FbxScene.Create(manager, "Cleanup");
                var node = FbxNode.Create(scene, "Strip");
                node.SetNodeAttribute(FbxStructureEdit.CreateMesh(scene, "Strip", data));
                scene.GetRootNode().AddChild(node);
                using var exporter = FbxExporter.Create(manager, "Write");
                int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
                Assert.IsTrue(exporter.Initialize(Path.GetFullPath(path), format, io) && exporter.Export(scene));
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.isReadable = true;
            importer.SaveAndReimport();
            return path;
        }

        static FbxMesh Saved(FbxSourceDocument document) => FbxStructureEdit.FindNodes(document.Scene, "Strip").Single().GetMesh();

        static int[] Sizes(FbxMesh mesh) => Enumerable.Range(0, mesh.GetPolygonCount()).Select(mesh.GetPolygonSize).OrderBy(s => s).ToArray();

        // Each polygon as its corners' positions and UVs, in its winding from its lowest corner.
        static List<string> Polygons(FbxMesh mesh)
        {
            var topology = new FbxLayerChannels.Topology(mesh);
            var uv = FbxLayerChannels.ReadUv(FbxLayerChannels.UvElements(mesh)[0], topology);
            var points = FbxStructureEdit.ControlPoints(mesh);
            var result = new List<string>();
            for (int p = 0, start = 0; p < mesh.GetPolygonCount(); start += topology.polygonSizes[p], p++)
            {
                var corners = new List<string>();
                for (int k = 0; k < topology.polygonSizes[p]; k++)
                {
                    int c = start + k, point = topology.cornerControlPoint[c];
                    corners.Add(FormattableString.Invariant($"({points[point * 3]},{points[point * 3 + 1]},{points[point * 3 + 2]}|{uv[c * 2]:R},{uv[c * 2 + 1]:R})"));
                }
                int first = corners.IndexOf(corners.OrderBy(x => x, StringComparer.Ordinal).First());
                result.Add(string.Join(" ", corners.Skip(first).Concat(corners.Take(first))));
            }
            result.Sort(StringComparer.Ordinal);
            return result;
        }

        static FbxCleanupPlan PlanOf(FbxMeshData data, FbxCleanupFaults fixes, int[] materials = null)
            => FbxGeometryCleanup.Plan(data.controlPoints, data.polygonSizes, data.polygonVertices, materials, fixes);

        // ── The plan ──

        [Test]
        public void ADoubledCornerLeavesItsPolygonAndTheRestStays()
        {
            var plan = PlanOf(Strip(new[] { new[] { 4, 5, 9, 9 } }), FbxCleanupFaults.DoubledCorners);
            Assert.AreEqual(1, plan.doubledCorners);
            CollectionAssert.AreEqual(new[] { 4, 4, 4, 3 }, plan.polygons.sizes);
            CollectionAssert.AreEqual(new[] { 12, 13, 14 }, plan.polygons.corners.Skip(12), "the triangle keeps the polygon's first three corners");
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, plan.polygons.polygons);
            Assert.IsNull(plan.keptPoints);
        }

        [Test]
        public void APolygonWithoutAreaLeavesWithThePointsOnlyItUsed()
        {
            var plan = PlanOf(Strip(new[] { new[] { 8, 9, 10, 11 } }), FbxCleanupFaults.All);
            Assert.AreEqual(1, plan.flatPolygons);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, plan.polygons.polygons);
            Assert.AreEqual(6, plan.unusedPoints, "points 8-13: the flat quad's and the two no polygon had");
            CollectionAssert.AreEqual(Enumerable.Range(0, 8), plan.keptPoints);
        }

        [Test]
        public void OnlyTheSameWindingOnTheSameMaterialRepeatsAPolygon()
        {
            var data = Strip(new[] { new[] { 1, 5, 4, 0 }, new[] { 0, 4, 5, 1 }, new[] { 0, 1, 5, 4 } });
            var plan = PlanOf(data, FbxCleanupFaults.RepeatedPolygons, new[] { 0, 0, 0, 0, 0, 1 });
            Assert.AreEqual(1, plan.repeatedPolygons, "a rotation repeats; the back face and the other material do not");
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 4, 5 }, plan.polygons.polygons);
        }

        [Test]
        public void ACleanMeshHasNoPlan()
        {
            var data = Strip(Array.Empty<int[]>());
            Assert.IsFalse(PlanOf(data, FbxCleanupFaults.DoubledCorners | FbxCleanupFaults.FlatPolygons | FbxCleanupFaults.RepeatedPolygons).Changes);
            Assert.AreEqual(6, PlanOf(data, FbxCleanupFaults.All).unusedPoints);
        }

        // ── The file ──

        [Test]
        public void ADoubledCornerLeavesTheFileAndEveryOtherValueStays()
        {
            string path = Import(Strip(new[] { new[] { 4, 5, 9, 9 } }));
            List<string> expected;
            using (var before = FbxSourceDocument.Load(Path.GetFullPath(path)))
            {
                expected = Polygons(Saved(before));
                int doubled = expected.FindIndex(p => p.Split(' ').Length == 4 && p.Split(' ').Distinct().Count() == 3);
                expected[doubled] = string.Join(" ", expected[doubled].Split(' ').Distinct());
                expected.Sort(StringComparer.Ordinal);
            }

            var log = new List<string>();
            Assert.AreEqual(FbxWriteOutcome.Written, FbxGeometryCleanup.Write(path, null, FbxCleanupFaults.All, log));
            StringAssert.Contains("1 doubled corner", string.Join("\n", log));

            using (var saved = FbxSourceDocument.Load(Path.GetFullPath(path)))
            {
                CollectionAssert.AreEqual(new[] { 3, 4, 4, 4 }, Sizes(Saved(saved)), "no polygon is cut");
                CollectionAssert.AreEqual(expected, Polygons(Saved(saved)), "every corner keeps the file's position and UV");
                Assert.AreEqual(9, Saved(saved).GetControlPointsCount());
            }
            Assert.IsNotNull(AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().SingleOrDefault(m => m.name == "Strip"), "the model imports");
            Assert.AreEqual(FbxWriteOutcome.Unchanged, FbxGeometryCleanup.Write(path, null, FbxCleanupFaults.All), "a second cleanup finds nothing");
        }

        [Test]
        public void APolygonWithoutAreaAndARepeatedOneLeaveTheFile()
        {
            string path = Import(Strip(new[] { new[] { 8, 9, 10, 11 }, new[] { 1, 2, 6, 5 } }));
            List<string> expected;
            using (var before = FbxSourceDocument.Load(Path.GetFullPath(path)))
                expected = Polygons(Saved(before)).Where(p => !p.Contains(",20,0|")).Distinct().ToList();

            Assert.AreEqual(FbxWriteOutcome.Written, FbxGeometryCleanup.Write(path, new[] { "Strip" }, FbxCleanupFaults.All));

            using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
            CollectionAssert.AreEqual(new[] { 4, 4, 4 }, Sizes(Saved(saved)));
            CollectionAssert.AreEqual(expected, Polygons(Saved(saved)));
            Assert.AreEqual(8, Saved(saved).GetControlPointsCount(), "the points no polygon uses leave");
        }

        [Test]
        public void OnlyTheChosenFaultsLeave()
        {
            string path = Import(Strip(new[] { new[] { 8, 9, 10, 11 } }));

            Assert.AreEqual(FbxWriteOutcome.Written, FbxGeometryCleanup.Write(path, null, FbxCleanupFaults.UnusedPoints));

            using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
            CollectionAssert.AreEqual(new[] { 4, 4, 4, 4 }, Sizes(Saved(saved)), "the flat quad stays");
            Assert.AreEqual(12, Saved(saved).GetControlPointsCount(), "points 12 and 13 leave");
        }

        [Test]
        public void SmoothingGroupsStayWithTheirPolygons()
        {
            // The strip as ASCII with a repeated quad, given smoothing groups by polygon.
            string path = folder + "/strip.fbx";
            using (var manager = FbxManager.Create())
            {
                var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
                manager.SetIOSettings(io);
                var scene = FbxScene.Create(manager, "Cleanup");
                var node = FbxNode.Create(scene, "Strip");
                node.SetNodeAttribute(FbxStructureEdit.CreateMesh(scene, "Strip", Strip(new[] { new[] { 0, 1, 5, 4 } })));
                scene.GetRootNode().AddChild(node);
                using var exporter = FbxExporter.Create(manager, "Write");
                int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX ascii (*.fbx)");
                Assert.IsTrue(exporter.Initialize(Path.GetFullPath(path), format, io) && exporter.Export(scene));
            }
            string text = File.ReadAllText(Path.GetFullPath(path));
            int layer = text.IndexOf("Layer: 0 {", StringComparison.Ordinal);
            Assert.Greater(layer, 0, "the ASCII file has a layer");
            text = text.Insert(text.IndexOf('{', layer) + 1, "\n\t\t\tLayerElement:  {\n\t\t\t\tType: \"LayerElementSmoothing\"\n\t\t\t\tTypedIndex: 0\n\t\t\t}");
            text = text.Insert(layer, "LayerElementSmoothing: 0 {\n\t\t\tVersion: 102\n\t\t\tName: \"\"\n\t\t\tMappingInformationType: \"ByPolygon\"\n"
                + "\t\t\tReferenceInformationType: \"Direct\"\n\t\t\tSmoothing: *4 {\n\t\t\t\ta: 1,2,4,8\n\t\t\t} \n\t\t}\n\t\t");
            File.WriteAllText(Path.GetFullPath(path), text);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

            Assert.AreEqual(FbxWriteOutcome.Written, FbxGeometryCleanup.Write(path, null, FbxCleanupFaults.RepeatedPolygons));

            Assert.IsTrue(FbxUvSetNames.ReadLayers(Path.GetFullPath(path)).smoothing.TryGetValue("Strip", out bool smoothed) && smoothed,
                "the file keeps its smoothing groups");
            using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
            CollectionAssert.AreEqual(new[] { 4, 4, 4 }, Sizes(Saved(saved)));
        }

        // ── The Cleanup tab's row ──

        [Test]
        public void TheCleanupRowFindsTheFilesFaultsAndItsFixRemovesThem()
        {
            string path = Import(Strip(new[] { new[] { 8, 9, 10, 11 } }));
            var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Strip");
            var go = new GameObject("Strip");
            created.Add(go);
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = imported;
            var entry = new MeshEntry { renderer = go.AddComponent<MeshRenderer>(), meshFilter = filter, originalMesh = imported, fbxMesh = imported, lodIndex = 0 };
            var context = new UvToolContext { StandaloneMesh = true };
            context.MeshEntries.Add(entry);
            var tool = new CleanupTool();
            tool.OnActivate(context, null);
            try
            {
                const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var checkType = typeof(CleanupTool).GetNestedType("MeshCheck", System.Reflection.BindingFlags.NonPublic);
                var row = Enum.Parse(checkType, "FbxFile");
                object Call(string method, params object[] args) => typeof(CleanupTool).GetMethod(method, all).Invoke(tool, args);

                Call("RunMeshRow", row, false);
                Assert.IsTrue((bool)Call("HasIssues", row));
                StringAssert.Contains("1 polygon without area", (string)Call("StatusText", row));
                StringAssert.Contains("6 unused points", (string)Call("StatusText", row));
                using (var unchanged = FbxSourceDocument.Load(Path.GetFullPath(path)))
                    Assert.AreEqual(4, Saved(unchanged).GetPolygonCount(), "a check writes nothing");

                Call("RunMeshRow", row, true);

                Assert.IsFalse((bool)Call("HasIssues", row), "the row is read again after its fix");
                using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
                CollectionAssert.AreEqual(new[] { 4, 4, 4 }, Sizes(Saved(saved)));
                Assert.AreEqual(8, Saved(saved).GetControlPointsCount());
            }
            finally { tool.OnDeactivate(); }
        }
    }
}
#endif
