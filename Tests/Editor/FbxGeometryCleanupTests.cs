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

                // The button asks before it writes the file, with what it changes there; Cancel leaves the file alone.
                string asked = null;
                var answer = FbxOverwritePrompt.Answer;
                FbxOverwritePrompt.Answer = choice => { asked = string.Join("; ", choice.rows.Select(r => r.path + ": " + r.changes)); return null; };
                try { Call("AskThenFixFbxFiles"); }
                finally { FbxOverwritePrompt.Answer = answer; }
                StringAssert.StartsWith(path, asked);
                StringAssert.Contains("1 polygon without area", asked);
                Assert.IsFalse(tool.Busy, "nothing runs after Cancel");

                Call("RunMeshRow", row, true);

                Assert.IsFalse((bool)Call("HasIssues", row), "the row is read again after its fix");
                using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
                CollectionAssert.AreEqual(new[] { 4, 4, 4 }, Sizes(Saved(saved)));
                Assert.AreEqual(8, Saved(saved).GetControlPointsCount());
            }
            finally { tool.OnDeactivate(); }
        }

        // ── Everything that stays keeps its values ──

        // The file at path written from the scene build makes (binary).
        static void Export(string path, Action<FbxScene> build)
        {
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "Cleanup");
            build(scene);
            using var exporter = FbxExporter.Create(manager, "Write");
            int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
            Assert.IsTrue(exporter.Initialize(Path.GetFullPath(path), format, io) && exporter.Export(scene));
        }

        static FbxNode AddMeshNode(FbxScene scene, string node, string geometry, FbxMeshData data)
        {
            var n = FbxNode.Create(scene, node);
            n.SetNodeAttribute(FbxStructureEdit.CreateMesh(scene, geometry, data));
            scene.GetRootNode().AddChild(n);
            return n;
        }

        string ImportAt(string name, Action<FbxScene> build)
        {
            string path = folder + "/" + name;
            Export(path, build);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.isReadable = true;
            importer.weldVertices = false;
            importer.meshCompression = ModelImporterMeshCompression.Off;
            importer.SaveAndReimport();
            return path;
        }

        static string Hash(string path)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(Path.GetFullPath(path))));
        }

        // Each polygon, in the file's order, as its material and its corners' position, both UV
        // sets, normal and colour.
        static List<string> Records(FbxMesh mesh)
        {
            var topology = new FbxLayerChannels.Topology(mesh);
            var sets = FbxLayerChannels.UvElements(mesh);
            var uv0 = FbxLayerChannels.ReadUv(sets[0], topology);
            var uv1 = FbxLayerChannels.ReadUv(sets[1], topology);
            var normals = FbxLayerChannels.ReadVectors(FbxLayerChannels.NormalElement(mesh), topology);
            var colors = FbxLayerChannels.ReadColor(FbxLayerChannels.ColorElement(mesh), topology);
            var materials = FbxStructureEdit.PolygonMaterials(mesh);
            var points = FbxStructureEdit.ControlPoints(mesh);
            var result = new List<string>();
            for (int p = 0, start = 0; p < mesh.GetPolygonCount(); start += topology.polygonSizes[p], p++)
                result.Add(materials[p] + ":" + string.Join(" ", Enumerable.Range(start, topology.polygonSizes[p]).Select(c =>
                {
                    int point = topology.cornerControlPoint[c];
                    return FormattableString.Invariant($"({points[point * 3]},{points[point * 3 + 1]},{points[point * 3 + 2]}|{uv0[c * 2]:R},{uv0[c * 2 + 1]:R}|{uv1[c * 2]:R},{uv1[c * 2 + 1]:R}|{normals[c * 3]:R},{normals[c * 3 + 1]:R},{normals[c * 3 + 2]:R}|{colors[c * 4]:R},{colors[c * 4 + 1]:R},{colors[c * 4 + 2]:R},{colors[c * 4 + 3]:R})");
                })));
            return result;
        }

        // Each vertex of Unity's mesh, by its position: its two bone weights and its blend shape offset.
        static Dictionary<Vector3, string> Bindings(Mesh mesh)
        {
            var delta = new Vector3[mesh.vertexCount];
            mesh.GetBlendShapeFrameVertices(0, 0, delta, null, null);
            var weights = mesh.boneWeights;
            var result = new Dictionary<Vector3, string>();
            for (int v = 0; v < mesh.vertexCount; v++)
            {
                var w = weights[v];
                var pairs = new[] { (w.boneIndex0, w.weight0), (w.boneIndex1, w.weight1) }.Where(x => x.Item2 > 0).OrderBy(x => x.Item1)
                    .Select(x => FormattableString.Invariant($"{x.Item1}:{x.Item2:F4}"));
                string record = string.Join(" ", pairs) + FormattableString.Invariant($" Δ{delta[v].x:F4},{delta[v].y:F4},{delta[v].z:F4}");
                if (result.TryGetValue(mesh.vertices[v], out var other)) Assert.AreEqual(other, record, "one point, one binding");
                result[mesh.vertices[v]] = record;
            }
            return result;
        }

        [Test]
        public void EveryValueOfWhatStaysStaysAndSkinAndShapesFollowTheirPoints()
        {
            // The strip with a doubled corner (polygon 3), a flat quad (4) and a repeat of
            // quad 1 on its material (5); every corner its own UVs, normal and colour; two
            // materials; each point weighted between two bones and moved by a blend shape.
            var data = Strip(new[] { new[] { 4, 5, 9, 9 }, new[] { 8, 9, 10, 11 }, new[] { 1, 2, 6, 5 } });
            int corners = data.CornerCount;
            data.uvs.Add(Enumerable.Range(0, corners).SelectMany(c => new[] { c * .01 + .005, .5 - c * .007 }).ToArray());
            data.uvNames.Add("lightmap");
            data.normals = Enumerable.Range(0, corners).SelectMany(c => { double a = c * .1; return new[] { Math.Sin(a) * .3, Math.Cos(a) * .3, Math.Sqrt(1 - .09) }; }).ToArray();
            data.colors = Enumerable.Range(0, corners).SelectMany(c => new[] { c / 40.0, 1 - c / 40.0, (c % 5) / 5.0, 1 }).ToArray();
            data.polygonMaterials = new[] { 0, 1, 0, 1, 0, 1 };
            string path = ImportAt("rich.fbx", scene =>
            {
                var node = AddMeshNode(scene, "Strip", "Strip", data);
                node.AddMaterial(FbxStructureEdit.NewMaterial(scene, "M_A", 1, 0, 0, null, null, null, null));
                node.AddMaterial(FbxStructureEdit.NewMaterial(scene, "M_B", 0, 0, 1, null, null, null, null));
                var mesh = node.GetMesh();
                var skin = FbxSkin.Create(scene, "Skin");
                for (int b = 0; b < 2; b++)
                {
                    var bone = FbxNode.Create(scene, "Bone" + b);
                    var skeleton = FbxSkeleton.Create(scene, "Skeleton" + b);
                    skeleton.SetSkeletonType(b == 0 ? FbxSkeleton.EType.eRoot : FbxSkeleton.EType.eLimbNode);
                    bone.SetNodeAttribute(skeleton);
                    scene.GetRootNode().AddChild(bone);
                    var cluster = FbxCluster.Create(scene, "Cluster" + b);
                    cluster.SetLink(bone); cluster.SetLinkMode(FbxCluster.ELinkMode.eNormalize);
                    cluster.SetTransformMatrix(new FbxAMatrix()); cluster.SetTransformLinkMatrix(new FbxAMatrix());
                    for (int i = 0; i < mesh.GetControlPointsCount(); ++i)
                    {
                        double w = (i + 1) / 20.0;
                        cluster.AddControlPointIndex(i, b == 0 ? w : 1 - w);
                    }
                    skin.AddCluster(cluster);
                }
                mesh.AddDeformer(skin);
                var shape = FbxShape.Create(scene, "Raised");
                shape.InitControlPoints(mesh.GetControlPointsCount());
                for (int i = 0; i < mesh.GetControlPointsCount(); ++i)
                {
                    var p = mesh.GetControlPointAt(i);
                    shape.SetControlPointAt(new FbxVector4(p.X, p.Y, p.Z + 1 + i * .25), i);
                }
                var channel = FbxBlendShapeChannel.Create(scene, "Raised");
                channel.AddTargetShape(shape);
                var blend = FbxBlendShape.Create(scene, "Blend");
                blend.AddBlendShapeChannel(channel);
                mesh.AddDeformer(blend);
            });
            var before = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Strip");
            Assert.AreEqual(1, before.blendShapeCount);
            Assert.AreEqual(before.vertexCount, before.boneWeights.Length);
            var bindings = Bindings(before);
            List<string> expected;
            using (var document = FbxSourceDocument.Load(Path.GetFullPath(path)))
            {
                var records = Records(Saved(document));
                // Polygon 3 loses its second corner on point 9 and the repeat (5) leaves: both on the
                // same control points, so under any deformation. The flat quad (4) stays: its four
                // points are on a line only in the rest pose.
                var doubled = records[3].Split(' ');
                expected = records.Take(3).Append(string.Join(" ", doubled.Take(3))).Append(records[4]).ToList();
            }

            Assert.AreEqual(FbxWriteOutcome.Written, FbxGeometryCleanup.Write(path, new[] { "Strip" }, FbxCleanupFaults.All));

            using (var document = FbxSourceDocument.Load(Path.GetFullPath(path)))
            {
                CollectionAssert.AreEqual(expected, Records(Saved(document)), "each polygon that stays keeps its material and every corner its values, in order");
                Assert.AreEqual(12, Saved(document).GetControlPointsCount(), "points 0-11 stay; 12 and 13, which no polygon used, leave");
            }
            var after = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Strip");
            Assert.AreEqual(1, after.blendShapeCount, "the blend shape stays");
            Assert.AreEqual(after.vertexCount, after.boneWeights.Length, "the skin stays");
            Assert.AreEqual(2, after.subMeshCount, "both materials stay");
            var scan = FbxGeometryCleanup.Scan(path, new[] { "Strip" });
            StringAssert.Contains("skinned", scan.kept["Strip"], "the flat quad of the rest pose is said to stay");
            foreach (var pair in Bindings(after))
                Assert.AreEqual(bindings[pair.Key], pair.Value, $"the point at {pair.Key} keeps its weights and its shape offset");
        }

        // ── The asset, its IDs and the prefabs that use it ──

        [Test]
        public void TheModelKeepsItsGuidAndMeshIdAndPrefabsKeepTheirMesh()
        {
            string path = Import(Strip(new[] { new[] { 8, 9, 10, 11 }, new[] { 1, 2, 6, 5 } }));
            string guid = AssetDatabase.AssetPathToGUID(path);
            var mesh = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Strip");
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string meshGuid, out long meshId));

            // A prefab of its own whose filter and collider use the mesh, and a variant of the model.
            var holder = new GameObject("Holder");
            created.Add(holder);
            holder.AddComponent<MeshFilter>().sharedMesh = mesh;
            holder.AddComponent<MeshCollider>().sharedMesh = mesh;
            string prefabPath = folder + "/Holder.prefab";
            PrefabUtility.SaveAsPrefabAsset(holder, prefabPath);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            created.Add(instance);
            string variantPath = folder + "/Strip Variant.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, variantPath);

            Assert.AreEqual(FbxWriteOutcome.Written, FbxGeometryCleanup.Write(path, new[] { "Strip" }, FbxCleanupFaults.All));

            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(path), "the model keeps its GUID");
            var cleaned = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Strip");
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(cleaned, out string cleanedGuid, out long cleanedId));
            Assert.AreEqual(meshGuid, cleanedGuid);
            Assert.AreEqual(meshId, cleanedId, "the mesh keeps its file ID");
            Assert.AreEqual(6, cleaned.triangles.Length / 3, "the strip's three quads are left");

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.AreSame(cleaned, prefab.GetComponent<MeshFilter>().sharedMesh, "the prefab's filter keeps the mesh");
            Assert.AreSame(cleaned, prefab.GetComponent<MeshCollider>().sharedMesh, "the prefab's collider keeps the mesh");
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(variantPath);
            Assert.AreEqual(path, AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(variant)), "the variant still comes from the model");
            Assert.AreSame(cleaned, variant.GetComponentInChildren<MeshFilter>(true).sharedMesh, "the variant shows the cleaned mesh");
        }

        [Test]
        public void AMeshIsFoundByItsNodeWhenTheGeometryIsNamedOtherwise()
        {
            // Blender's way: node "Crate", geometry "Crate.001". Unity calls the mesh "Crate".
            string path = ImportAt("crate.fbx", scene => AddMeshNode(scene, "Crate", "Crate.001", Strip(new[] { new[] { 8, 9, 10, 11 } })));
            var mesh = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single();
            Assert.AreEqual("Crate", mesh.name, "Unity names the mesh after its node");

            var scan = FbxGeometryCleanup.Scan(path, new[] { mesh.name });
            Assert.IsFalse(scan.Incomplete, scan.Unread());
            Assert.AreEqual(1, scan.found["Crate"].flatPolygons);
            Assert.AreEqual(FbxWriteOutcome.Written, FbxGeometryCleanup.Write(path, new[] { mesh.name }, FbxCleanupFaults.All));
            Assert.IsFalse(FbxGeometryCleanup.Scan(path, new[] { mesh.name }).found.ContainsKey("Crate"));
        }

        [Test]
        public void APackageFileIsReadWhereItLivesOnDisk()
        {
            // This package's own files: under Packages/ in a host project, where the folder of that
            // name holds none of them.
            string script = AssetDatabase.FindAssets("FbxGeometryCleanupPlanTests t:MonoScript").Select(AssetDatabase.GUIDToAssetPath).Single();
            Assert.IsTrue(File.Exists(AssetFilePath.Physical(script)), $"'{script}' → '{AssetFilePath.Physical(script)}'");
        }

        // ── Refusals leave the file as it was ──

        [Test]
        public void ANameOnTheNodesOfTwoMeshesIsRefusedAndTheFileStays()
        {
            string path = ImportAt("pair.fbx", scene =>
            {
                AddMeshNode(scene, "Strip", "A", Strip(new[] { new[] { 8, 9, 10, 11 } }));
                AddMeshNode(scene, "Strip", "B", Strip(new[] { new[] { 1, 2, 6, 5 } }));
            });
            string hash = Hash(path);

            var scan = FbxGeometryCleanup.Scan(path, new[] { "Strip" });
            Assert.IsTrue(scan.Incomplete, "an ambiguous name is not read as clean");
            CollectionAssert.AreEqual(new[] { "Strip" }, scan.ambiguous);
            Assert.IsEmpty(scan.found);
            var refusal = Assert.Throws<InvalidOperationException>(() => FbxGeometryCleanup.Write(path, new[] { "Strip" }, FbxCleanupFaults.All));
            StringAssert.Contains("more than one mesh", refusal.Message);
            Assert.AreEqual(hash, Hash(path));
        }

        [Test]
        public void ANameNoNodeCarriesIsRefusedAndTheFileStays()
        {
            string path = Import(Strip(new[] { new[] { 8, 9, 10, 11 } }));
            string hash = Hash(path);
            Assert.IsTrue(FbxGeometryCleanup.Scan(path, new[] { "Other" }).Incomplete);
            Assert.Throws<InvalidOperationException>(() => FbxGeometryCleanup.Write(path, new[] { "Other" }, FbxCleanupFaults.All));
            Assert.AreEqual(hash, Hash(path));
        }

        [Test]
        public void AReadOnlyFileIsRefusedAndStays()
        {
            string path = Import(Strip(new[] { new[] { 8, 9, 10, 11 } }));
            string full = Path.GetFullPath(path), hash = Hash(path);
            File.SetAttributes(full, File.GetAttributes(full) | FileAttributes.ReadOnly);
            try
            {
                var refusal = Assert.Throws<InvalidOperationException>(() => FbxGeometryCleanup.Write(path, null, FbxCleanupFaults.All));
                StringAssert.Contains("read-only", refusal.Message);
                Assert.AreEqual(hash, Hash(path));
            }
            finally { File.SetAttributes(full, File.GetAttributes(full) & ~FileAttributes.ReadOnly); }
        }

        [Test]
        public void AFileSavedBySomethingElseWhileItIsCleanedKeepsThatSave()
        {
            string path = Import(Strip(new[] { new[] { 8, 9, 10, 11 } }));
            string full = Path.GetFullPath(path);
            var edited = FbxGeometryCleanup.EditFile(FbxGeometryCleanup.ReadWrite(path, new[] { "Strip" }, FbxCleanupFaults.All));
            Assert.IsTrue(edited.Changed);
            // A modelling tool's save, as far as the cleanup can see: the file is not the one it read.
            File.SetLastWriteTimeUtc(full, File.GetLastWriteTimeUtc(full).AddMinutes(1));
            string hash = Hash(path);
            bool done = false;
            var error = Assert.Throws<IOException>(() =>
            {
                using var steps = FbxGeometryCleanup.CommitSteps(edited, null, true, _ => done = true);
                while (steps.MoveNext()) { /* each step right after the last */ }
            });
            StringAssert.Contains("something else saved the file", error.Message);
            Assert.IsFalse(done);
            Assert.AreEqual(hash, Hash(path));
            Assert.IsFalse(File.Exists(full + ".tmp"), "the copy written goes");
            Assert.IsFalse(edited.Changed, "the document is let go");
        }

        [Test]
        public void AFileThatCannotBeReadIsNeitherCleanNorWritten()
        {
            string path = folder + "/broken.fbx";
            string full = Path.GetFullPath(path);
            File.WriteAllBytes(full, System.Text.Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0 this is no FBX"));
            try
            {
                var scan = FbxGeometryCleanup.Scan(path, new[] { "Strip" });
                Assert.IsNotNull(scan.failure);
                Assert.IsTrue(scan.Incomplete);
                Assert.IsEmpty(scan.found);
                Assert.Catch<Exception>(() => FbxGeometryCleanup.Write(path, null, FbxCleanupFaults.All));
                CollectionAssert.AreEqual(System.Text.Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0 this is no FBX"), File.ReadAllBytes(full));
            }
            finally { File.Delete(full); }
        }

        [Test]
        public void TheCleanupRowSaysAFileItCouldNotReadIsNotOk()
        {
            string path = Import(Strip(Array.Empty<int[]>()));
            var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Strip");
            string full = Path.GetFullPath(path);
            var bytes = File.ReadAllBytes(full);
            // The file breaks on disk after its import: Unity still shows the mesh, the file cannot be read.
            File.WriteAllBytes(full, System.Text.Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0 broken"));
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
                Assert.IsTrue((bool)Call("HasIssues", row), "a file that could not be read is no OK");
                StringAssert.Contains("not read", (string)Call("StatusText", row));
                Assert.AreEqual(UiState.Warning, (UiState)Call("RowLevel", row));
                Assert.IsFalse((bool)Call("CanFix", row), "nothing is offered to fix in a file that was not read");
            }
            finally
            {
                tool.OnDeactivate();
                File.WriteAllBytes(full, bytes);
            }
        }

        [Test]
        public void AMeshWhoseTrianglesTheSidecarReplaysIsLeftAsItIs()
        {
            // Sidecar mode replays the stored triangles over the import: the removed polygons would come back.
            string path = Import(Strip(new[] { new[] { 1, 2, 6, 5 } }));
            string hash = Hash(path);
            bool sidecarMode = PostprocessorDefineManager.IsEnabled();
            try
            {
                PostprocessorDefineManager.SetEnabled(true);
                var data = SidecarStore.LoadOrCreate(path);
                data.Set(new MeshUv2Entry { meshName = "Strip", optimizedTriangles = new[] { 0, 1, 2 }, submeshTriangleCounts = new[] { 3 } });
                SidecarStore.Save(data);

                var scan = FbxGeometryCleanup.Scan(path, new[] { "Strip" });
                Assert.IsEmpty(scan.found, "nothing is offered to fix");
                StringAssert.Contains("sidecar", scan.kept["Strip"]);
                var refusal = Assert.Throws<InvalidOperationException>(() => FbxGeometryCleanup.Write(path, new[] { "Strip" }, FbxCleanupFaults.All));
                StringAssert.Contains("sidecar", refusal.Message);
                Assert.AreEqual(hash, Hash(path));

                PostprocessorDefineManager.SetEnabled(false);
                Assert.AreEqual(1, FbxGeometryCleanup.Scan(path, new[] { "Strip" }).found["Strip"].repeatedPolygons, "without sidecar mode nothing replays");
            }
            finally
            {
                PostprocessorDefineManager.SetEnabled(sidecarMode);
                AssetDatabase.DeleteAsset(SidecarStore.PathFor(path));
            }
        }

        [Test]
        public void AFbxRowCheckKeepsWhatTheMeshReadCouldNotRead()
        {
            string path = Import(Strip(Array.Empty<int[]>()));
            var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Strip");
            var go = new GameObject("Strip");
            created.Add(go);
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = imported;
            var context = new UvToolContext { StandaloneMesh = true };
            context.MeshEntries.Add(new MeshEntry { renderer = go.AddComponent<MeshRenderer>(), meshFilter = filter, originalMesh = imported, fbxMesh = imported, lodIndex = 0 });
            var tool = new CleanupTool();
            tool.OnActivate(context, null);
            try
            {
                const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var checkType = typeof(CleanupTool).GetNestedType("MeshCheck", System.Reflection.BindingFlags.NonPublic);
                object Call(string method, params object[] args) => typeof(CleanupTool).GetMethod(method, all).Invoke(tool, args);
                Call("RunMeshRow", Enum.Parse(checkType, "Weld"), false);
                var report = typeof(CleanupTool).GetField("meshReport", all).GetValue(tool);
                var unread = (List<string>)report.GetType().GetField("unreadMeshes").GetValue(report);
                unread.Add("Earlier");
                var refusals = (List<string>)report.GetType().GetField("fbxFixRefusals").GetValue(report);
                refusals.Add("'Other.fbx' was left as it is");

                Call("RunMeshRow", Enum.Parse(checkType, "FbxFile"), false);

                CollectionAssert.AreEqual(new[] { "Earlier" }, unread, "the FBX row reads no mesh, so it leaves the meshes' note alone");
                CollectionAssert.AreEqual(new[] { "'Other.fbx' was left as it is" }, refusals, "a check does not drop the last Fix's refusal");
            }
            finally { tool.OnDeactivate(); }
        }
    }
}
#endif
