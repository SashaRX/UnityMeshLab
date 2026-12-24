// FbxExportTests.cs — the FBX export mechanics and the sidecar store, without an FBX:
// naming rules, UV channel carry-over, the AO target mapping, the LOD-rebuild
// hierarchy passes on a scratch hierarchy, and collision entry validation.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using Autodesk.Fbx;
using UnityEditor;
using System.IO;
#endif

namespace SashaRX.UnityMeshLab.Tests
{
    public class FbxExportTests
    {
        readonly List<Object> scratch = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in scratch)
                if (o != null) Object.DestroyImmediate(o);
            scratch.Clear();
        }

        Mesh Quad(string name, int extraUvChannel = -1)
        {
            var m = new Mesh { name = name };
            m.vertices = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0) };
            m.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            m.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
            if (extraUvChannel >= 0)
                m.SetUVs(extraUvChannel, new List<Vector2> { new Vector2(.1f, .2f), new Vector2(.3f, .4f), new Vector2(.5f, .6f), new Vector2(.7f, .8f) });
            scratch.Add(m);
            return m;
        }

        GameObject Node(string name, Transform parent, Mesh mesh = null, bool renderer = false)
        {
            var go = new GameObject(name);
            scratch.Add(go);
            if (parent != null) go.transform.SetParent(parent, false);
            if (mesh != null) go.AddComponent<MeshFilter>().sharedMesh = mesh;
            if (renderer) go.AddComponent<MeshRenderer>();
            return go;
        }

        static List<Vector2> Uv(Mesh m, int channel) { var l = new List<Vector2>(); m.GetUVs(channel, l); return l; }

        // ── the import's material remaps ──

        [Test]
        public void ARemapOfAMaterialTheModelShowsIsKept()
        {
            var wood = new Material(Shader.Find("Hidden/InternalErrorShader")) { name = "Wood" };
            var collision = new Material(wood) { name = "Collision" };
            scratch.Add(wood);
            scratch.Add(collision);
            var model = Node("Crate", null);
            Node("Crate_LOD0", model.transform, Quad("Crate_LOD0"), renderer: true).GetComponent<Renderer>().sharedMaterial = wood;
            var hulls = Node("Crate_COL", model.transform);
            Node("Part", hulls.transform, Quad("Part"), renderer: true).GetComponent<Renderer>().sharedMaterial = collision;

            var shown = FbxExport.ShownMaterials(model);
            CollectionAssert.AreEquivalent(new[] { wood }, shown, "what stands under a collision node is not drawn");
            Assert.IsFalse(FbxExport.IsStrayRemap("Lit", wood, shown), "the model would lose the material the user gave it");
            Assert.IsTrue(FbxExport.IsStrayRemap("Lit", collision, shown));
            Assert.IsTrue(FbxExport.IsStrayRemap("No Name", null, shown));
            Assert.IsFalse(FbxExport.IsStrayRemap("Steel", collision, shown), "a name the file gives itself");
            CollectionAssert.IsEmpty(FbxExport.ShownMaterials(null));
        }

        // ── names ──

        [Test]
        public void ExportNameFallsBackFromFbxToWorkingToRendererAndSkipsHiddenNames()
        {
            var renderer = Node("Node", null, renderer: true).GetComponent<MeshRenderer>();
            var result = Quad("Result");
            Assert.AreEqual("Fbx", FbxExport.ResolveExportMeshName(new MeshEntry { fbxMesh = Quad("Fbx"), originalMesh = Quad("Work") }, result));
            Assert.AreEqual("Work", FbxExport.ResolveExportMeshName(new MeshEntry { originalMesh = Quad("Work") }, result));
            Assert.AreEqual("Result", FbxExport.ResolveExportMeshName(new MeshEntry(), result));
            Assert.AreEqual("Node", FbxExport.ResolveExportMeshName(new MeshEntry { originalMesh = Quad("Hidden/Preview"), renderer = renderer }, result));
            Assert.AreEqual("Mesh", FbxExport.ResolveExportMeshName(null, null));
        }

        // ── UV channels ──

        [Test]
        public void PreserveUvChannelsCopiesOnlyMissingNonZeroChannels()
        {
            var source = Quad("S", extraUvChannel: 2);
            source.SetUVs(3, new List<Vector2> { Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero });
            source.SetUVs(4, new List<Vector3> { Vector3.one, Vector3.one, Vector3.one, Vector3.one });
            var export = Quad("E");
            export.uv = new[] { Vector2.one, Vector2.one, Vector2.one, Vector2.one };

            FbxExport.PreserveUvChannels(export, source);

            Assert.AreEqual(Vector2.one, Uv(export, 0)[0], "an existing channel is never overwritten");
            Assert.AreEqual(new Vector2(.3f, .4f), Uv(export, 2)[1], "a missing channel with data is copied");
            Assert.IsFalse(export.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord3), "an all-zero channel is not worth carrying");
            Assert.AreEqual(3, export.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.TexCoord4), "channels keep their width");
        }

        [Test]
        public void OverwriteAndMergeTakeExactlyWhatTheyAreAskedFor()
        {
            var source = Quad("S", extraUvChannel: 1);
            var export = Quad("E");
            export.SetUVs(1, new List<Vector2> { Vector2.one, Vector2.one, Vector2.one, Vector2.one });

            FbxExport.OverwriteUvChannel(export, source, 1);
            Assert.AreEqual(new Vector2(.5f, .6f), Uv(export, 1)[2]);

            var donor = Quad("D", extraUvChannel: 2);
            export.SetUVs(2, new List<Vector2> { Vector2.one, Vector2.one, Vector2.one, Vector2.one });
            FbxExport.MergeUvComponentFromDonor(export, donor, 2, 1);
            Assert.AreEqual(new Vector2(1f, .4f), Uv(export, 2)[1], "only the Y component comes from the donor");

            Assert.IsTrue(FbxExport.HasUvChannelData(donor, 2));
            Assert.IsFalse(FbxExport.HasUvChannelData(donor, 5));
        }

        [Test]
        public void UvDonorPrefersTheWorkingMeshesOverTheResult()
        {
            var result = Quad("R", extraUvChannel: 2);
            var entry = new MeshEntry { fbxMesh = Quad("F", extraUvChannel: 2), originalMesh = Quad("O") };
            Assert.AreSame(entry.fbxMesh, FbxExport.SelectUvDonor(entry, result, 2), "the working mesh lacks UV2, the FBX mesh has it");
            Assert.AreSame(result, FbxExport.SelectUvDonor(new MeshEntry(), result, 2));
            Assert.IsNull(FbxExport.SelectUvDonor(entry, result, 6));
        }

        [Test]
        public void AoUvTargetMapsChannelsAndRefusesUv1()
        {
            Assert.IsFalse(SidecarStore.AoUvTarget.From(null).IsSet);
            Assert.IsFalse(SidecarStore.AoUvTarget.From(AOTargetChannel.VertexColorA).IsSet, "AO in a colour channel is not a UV target");
            Assert.IsFalse(SidecarStore.AoUvTarget.From(AOTargetChannel.UV1_X).IsSet, "UV1 is the lightmap channel");
            var t = SidecarStore.AoUvTarget.From(AOTargetChannel.UV2_Y);
            Assert.AreEqual(2, t.channel);
            Assert.AreEqual(1, t.component);
        }

        // ── hierarchy passes ──

        [Test]
        public void PruneStaleChildrenKeepsCollisionContainersCollidersAndValidNames()
        {
            var root = Node("Root", null);
            Node("A", root.transform, Quad("A"));
            Node("B", root.transform, Quad("B"));
            Node("X_COL", root.transform, Quad("X_COL"));
            Node("Container", root.transform);
            var withCollider = Node("C", root.transform, Quad("C"));
            withCollider.AddComponent<MeshCollider>();
            Node("D", root.transform, Quad("Renamed_A")); // node name differs from mesh name

            int pruned = FbxExport.PruneStaleChildren(root, new HashSet<string> { "A", "Renamed_A" });

            Assert.AreEqual(1, pruned);
            Assert.IsNull(root.transform.Find("B"));
            foreach (var kept in new[] { "A", "X_COL", "Container", "C", "D" })
                Assert.IsNotNull(root.transform.Find(kept), kept);
        }

        [Test]
        public void NormalizeExportHierarchyRenamesRenumbersAndBakesTransforms()
        {
            var root = Node("Chair", null);
            root.transform.localPosition = new Vector3(1, 2, 3);
            Node("Chair", root.transform, Quad("Chair"));
            Node("Chair_LOD2", root.transform, Quad("Chair_LOD2"));
            var far = Node("Chair_LOD5", root.transform, Quad("Chair_LOD5"));
            far.transform.localScale = new Vector3(2, 2, 2);
            var sink = new List<Mesh>();

            var renames = FbxExport.NormalizeExportHierarchy(root, sink);
            scratch.AddRange(sink);

            Assert.AreEqual(Vector3.zero, root.transform.localPosition, "root pivot is reset");
            Assert.AreEqual("Chair_LOD0", renames["Chair"]);
            Assert.AreEqual("Chair_LOD1", renames["Chair_LOD2"]);
            Assert.AreEqual("Chair_LOD2", renames["Chair_LOD5"]);
            Assert.AreEqual(Vector3.one, far.transform.localScale, "the scaled node is reset…");
            Assert.AreEqual(1, sink.Count, "…onto a copy of its mesh");
            Assert.AreEqual(new Vector3(2, 0, 0), far.GetComponent<MeshFilter>().sharedMesh.vertices[1], "with the scale baked in");
        }

        // CafeTable: LOD Gen's levels beside sources whose nodes have no suffix. Each source is its chain's
        // LOD0; renumbered without it, the first level would take _LOD0 and every level the next one's place.
        [Test]
        public void NormalizeExportTakesAnUnsuffixedSourceAsItsChainsLod0()
        {
            var root = Node("CafeTable", null);
            foreach (string name in new[] { "CafeTable_Leg", "CafeTable_Top", "CafeTable_Leg_LOD1", "CafeTable_Leg_LOD2", "CafeTable_Top_LOD1" })
                Node(name, root.transform, Quad(name));
            var sink = new List<Mesh>();
            var renames = FbxExport.NormalizeExportHierarchy(root, sink);
            scratch.AddRange(sink);
            Assert.AreEqual("CafeTable_Leg_LOD0", renames["CafeTable_Leg"]);
            Assert.AreEqual("CafeTable_Top_LOD0", renames["CafeTable_Top"]);
            Assert.AreEqual(2, renames.Count, "the generated levels keep their numbers");
            CollectionAssert.AreEquivalent(new[] { "CafeTable_Leg_LOD0", "CafeTable_Leg_LOD1", "CafeTable_Leg_LOD2", "CafeTable_Top_LOD0", "CafeTable_Top_LOD1" },
                root.transform.Cast<Transform>().Select(t => t.name));
        }

        [Test]
        public void StripCollisionKeepsEverySubmeshOfTheCollisionMesh()
        {
            var root = Node("Crate", null);
            var mesh = new Mesh { name = "Crate_COL" };
            scratch.Add(mesh);
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward };
            mesh.subMeshCount = 2;
            mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
            mesh.SetTriangles(new[] { 0, 2, 3 }, 1);
            var col = Node("Crate_COL", root.transform, mesh);
            var sink = new List<Mesh>();
            FbxExport.StripCollisionMeshes(root, null, sink);
            scratch.AddRange(sink);
            var stripped = col.GetComponent<MeshFilter>().sharedMesh;
            Assert.AreNotSame(mesh, stripped);
            Assert.AreEqual(2, stripped.subMeshCount);
            CollectionAssert.AreEqual(new[] { 0, 2, 3 }, stripped.GetTriangles(1));
        }

        [Test]
        public void NormalizeExportKeepsNumericInstancesInSeparateContiguousLodChains()
        {
            var root = Node("Seat", null);
            foreach (string name in new[] { "Seat_LOD5", "Seat_LOD2.001", "Seat_LOD16.001", "Seat_LOD8.002" })
                Node(name, root.transform, Quad(name));
            var sink = new List<Mesh>();
            var renames = FbxExport.NormalizeExportHierarchy(root, sink);
            scratch.AddRange(sink);
            Assert.AreEqual("Seat_LOD0", renames["Seat_LOD5"]);
            Assert.AreEqual("Seat.001_LOD0", renames["Seat_LOD2.001"]);
            Assert.AreEqual("Seat.001_LOD1", renames["Seat_LOD16.001"]);
            Assert.AreEqual("Seat.002_LOD0", renames["Seat_LOD8.002"]);
            foreach (Transform child in root.transform) Assert.IsTrue(MeshNaming.TryParseLod(child.name, out _, out _));
        }

        [Test]
        public void NormalizeHierarchyPreservesWorldGeometryThroughNestedAndMirroredTransforms()
        {
            var root = Node("Body", null, Quad("RootMesh"));
            root.transform.SetPositionAndRotation(new Vector3(7, 2, -3), Quaternion.Euler(12, 35, -8));
            root.transform.localScale = new Vector3(-.01f, .02f, .03f);
            var container = Node("Container", root.transform);
            container.transform.localPosition = new Vector3(2, 3, 4);
            container.transform.localRotation = Quaternion.Euler(20, -15, 40);
            var shared = Quad("Shared");
            var child = Node("Body_LOD0", container.transform, shared);
            child.transform.localScale = new Vector3(2, 1, 3);
            var sibling = Node("Body_LOD1", container.transform, shared);
            sibling.transform.localPosition = new Vector3(-1, 2, 0);
            var filters = root.GetComponentsInChildren<MeshFilter>();
            var expected = new List<Vector3[]>();
            foreach (var filter in filters) {
                var v = filter.sharedMesh.vertices;
                for (int i = 0; i < v.Length; ++i) v[i] = filter.transform.TransformPoint(v[i]) - root.transform.position;
                expected.Add(v);
            }
            var sink = new List<Mesh>();
            FbxExport.NormalizeExportHierarchy(root, sink);
            scratch.AddRange(sink);
            for (int f = 0; f < filters.Length; ++f) {
                var v = filters[f].sharedMesh.vertices;
                for (int i = 0; i < v.Length; ++i)
                    Assert.That((filters[f].transform.TransformPoint(v[i]) - expected[f][i]).magnitude, Is.LessThan(1e-6f));
                Assert.AreEqual(new[] { 0, 2, 1, 0, 3, 2 }, filters[f].sharedMesh.triangles);
            }
            foreach (var t in root.GetComponentsInChildren<Transform>()) {
                Assert.AreEqual(Vector3.zero, t.localPosition);
                Assert.AreEqual(Quaternion.identity, t.localRotation);
                Assert.AreEqual(Vector3.one, t.localScale);
            }
            Assert.AreEqual(Vector3.right, shared.vertices[1], "shared source buffers are untouched");
            Assert.AreNotSame(child.GetComponent<MeshFilter>().sharedMesh, sibling.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void NormalizeHierarchyReadsAMeshWithReadWriteOff()
        {
            // A collision node the save did not load keeps its Read/Write-off import mesh.
            var root = Node("Chair", null);
            var turned = Quad("Chair_COL_Hull0");
            var still = Quad("Chair_COL_Hull1");
            turned.UploadMeshData(true); still.UploadMeshData(true);
            Assert.IsFalse(turned.isReadable); Assert.IsFalse(still.isReadable);
            var turnedNode = Node("Chair_COL_Hull0", root.transform, turned);
            turnedNode.transform.localRotation = Quaternion.Euler(0, 0, 90);
            var stillNode = Node("Chair_COL_Hull1", root.transform, still);
            var sink = new List<Mesh>();

            FbxExport.NormalizeExportHierarchy(root, sink);
            scratch.AddRange(sink);

            var baked = turnedNode.GetComponent<MeshFilter>().sharedMesh;
            var copied = stillNode.GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(2, sink.Count, "Both unreadable meshes are replaced by readable copies.");
            Assert.IsTrue(baked.isReadable); Assert.IsTrue(copied.isReadable);
            Assert.AreEqual("Chair_COL_Hull0", baked.name);
            Assert.That((baked.vertices[1] - new Vector3(0, 1, 0)).magnitude, Is.LessThan(1e-6f), "The rotation is baked in.");
            CollectionAssert.AreEqual(new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0) },
                copied.vertices, "An identity node is copied, not moved.");
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 0, 2, 3 }, copied.triangles);
        }

        [Test]
        public void NormalizeHierarchyRejectsSkinBeforeChangingTransforms()
        {
            var root = Node("Animated", null);
            root.transform.localScale = Vector3.one * .01f;
            root.AddComponent<SkinnedMeshRenderer>().sharedMesh = Quad("Skin");
            Assert.Throws<System.InvalidOperationException>(() => FbxExport.NormalizeExportHierarchy(root, new List<Mesh>()));
            Assert.AreEqual(Vector3.one * .01f, root.transform.localScale);
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        Mesh NearbyLightmapSeamMesh()
        {
            var original = Quad("Surface");
            var corners = original.triangles;
            var mesh = new Mesh {name = "Surface", vertices = corners.Select(i => original.vertices[i]).ToArray(),
                triangles = Enumerable.Range(0, 6).ToArray(), uv = corners.Select(i => original.uv[i]).ToArray()};
            scratch.Add(mesh);
            var uv = mesh.uv.Select(p => p * .4f + Vector2.one * .1f).ToArray();
            for (int i = 3; i < 6; ++i) uv[i] += new Vector2(.0002f, .0003f);
            mesh.uv2 = uv;
            mesh.RecalculateNormals(); mesh.RecalculateTangents();
            return mesh;
        }

        [TestCase(false, false, false)] [TestCase(false, false, true)]
        [TestCase(false, true, false)] [TestCase(false, true, true)]
        [TestCase(true, false, false)] [TestCase(true, false, true)]
        [TestCase(true, true, false)] [TestCase(true, true, true)]
        public void NewFbxExportRetainsNearbyLightmapSeams(bool normalized, bool atomic, bool binary)
        {
            string name = "MeshLabNewFbxSeams_" + System.Guid.NewGuid().ToString("N");
            string folder = "Assets/" + name;
            AssetDatabase.CreateFolder("Assets", name);
            var settings = MeshLabProjectSettings.Instance;
            var previousFormat = settings.fbxFormat;
            settings.fbxFormat = binary ? MeshLabFbxFormat.Binary : MeshLabFbxFormat.ASCII;
            try {
                var mesh = NearbyLightmapSeamMesh();
                var snapshot = TransferMeshSnapshot.Capture(mesh);
                var root = Node("Surface", null, mesh, renderer: true);
                string path = folder + "/result.fbx";
                if (atomic) FbxExport.WriteAtomic(path, root, normalizedTransforms: normalized);
                else FbxExport.Write(path, root, normalizedTransforms: normalized);
                using (var document = FbxSourceDocument.Load(Path.GetFullPath(path))) Assert.AreEqual(binary, document.Binary);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                importer.isReadable = true; importer.generateSecondaryUV = false;
                importer.weldVertices = importer.optimizeMeshPolygons = importer.optimizeMeshVertices = false;
                importer.meshCompression = ModelImporterMeshCompression.Off;
                importer.SaveAndReimport();
                var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single();
                var actual0 = imported.uv; var actual1 = imported.uv2;
                Assert.AreEqual(6, imported.triangles.Length);
                string[] Records(Mesh value, Vector2[] first, Vector2[] second) => value.triangles.Select(i =>
                    string.Join("/", new[] {first[i].x, first[i].y, second[i].x, second[i].y}
                        .Select(f => System.BitConverter.SingleToInt32Bits(f).ToString("X8")))).OrderBy(s => s, System.StringComparer.Ordinal).ToArray();
                CollectionAssert.AreEqual(Records(mesh, mesh.uv, mesh.uv2), Records(imported, actual0, actual1));
                CollectionAssert.AreEqual(snapshot, TransferMeshSnapshot.Capture(mesh));
            }
            finally {
                settings.fbxFormat = previousFormat;
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void NormalizedFbxHasMeterUnitsIdentityNodesAndPreservesSizeOnReimport(bool atomic)
        {
            string folderName = "MeshLabFbxNormalize_" + System.Guid.NewGuid().ToString("N");
            string folder = "Assets/" + folderName;
            AssetDatabase.CreateFolder("Assets", folderName);
            try {
                var root = Node("Normalized", null);
                root.transform.localRotation = Quaternion.Euler(18, 42, -9);
                root.transform.localScale = new Vector3(.01f, .02f, .03f);
                var mesh = Quad("Surface");
                mesh.RecalculateNormals(); mesh.RecalculateTangents();
                var child = Node("Normalized_LOD0", root.transform, mesh, renderer: true);
                child.transform.localPosition = new Vector3(3, 2, 1);
                var matrix = child.transform.localToWorldMatrix;
                var expected = new Bounds(matrix.MultiplyPoint3x4(mesh.vertices[0]), Vector3.zero);
                foreach (var v in mesh.vertices) expected.Encapsulate(matrix.MultiplyPoint3x4(v));
                var expectedNormal = matrix.inverse.transpose.MultiplyVector(mesh.normals[0]).normalized;
                Vector3 expectedTangent = matrix.MultiplyVector(mesh.tangents[0]);
                expectedTangent = (expectedTangent - expectedNormal * Vector3.Dot(expectedNormal, expectedTangent)).normalized;
                var expectedBitangent = Vector3.Cross(expectedNormal, expectedTangent) * mesh.tangents[0].w;
                var sink = new List<Mesh>();
                FbxExport.NormalizeExportHierarchy(root, sink);
                scratch.AddRange(sink);
                string path = folder + "/normalized.fbx";
                if (atomic) FbxExport.WriteAtomic(path, root, normalizedTransforms: true);
                else FbxExport.Write(path, root, normalizedTransforms: true);

                using (var manager = FbxManager.Create()) {
                    var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
                    manager.SetIOSettings(io);
                    var scene = FbxScene.Create(manager, "Check");
                    using (var importer = FbxImporter.Create(manager, "Read")) {
                        Assert.IsTrue(importer.Initialize(Path.GetFullPath(path), -1, io));
                        Assert.IsTrue(importer.Import(scene));
                    }
                    Assert.AreEqual(100, scene.GetGlobalSettings().GetSystemUnit().GetScaleFactor());
                    Assert.AreEqual(FbxAxisSystem.Max, scene.GetGlobalSettings().GetAxisSystem());
                    var nodes = new Stack<FbxNode>(); nodes.Push(scene.GetRootNode());
                    while (nodes.Count > 0) {
                        var node = nodes.Pop();
                        var p = node.LclTranslation.Get(); var r = node.LclRotation.Get(); var s = node.LclScaling.Get();
                        var pre = node.GetPreRotation(FbxNode.EPivotSet.eSourcePivot);
                        var post = node.GetPostRotation(FbxNode.EPivotSet.eSourcePivot);
                        for (int axis = 0; axis < 3; ++axis) {
                            Assert.AreEqual(0, p[axis], 1e-6); Assert.AreEqual(0, r[axis], 1e-6);
                            Assert.AreEqual(1, s[axis], 1e-6);
                            Assert.AreEqual(0, pre[axis], 1e-6); Assert.AreEqual(0, post[axis], 1e-6);
                        }
                        for (int i = 0; i < node.GetChildCount(); ++i) nodes.Push(node.GetChild(i));
                    }
                }
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                var settings = (ModelImporter)AssetImporter.GetAtPath(path);
                settings.isReadable = true; settings.bakeAxisConversion = true;
                settings.importNormals = ModelImporterNormals.Import;
                settings.importTangents = ModelImporterTangents.Import;
                settings.SaveAndReimport();
                var imported = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                var importedFilter = imported.GetComponentInChildren<MeshFilter>();
                var importedVertices = importedFilter.sharedMesh.vertices;
                var bounds = new Bounds(importedFilter.transform.TransformPoint(importedVertices[0]), Vector3.zero);
                foreach (var v in importedVertices) bounds.Encapsulate(importedFilter.transform.TransformPoint(v));
                Assert.That((bounds.center - expected.center).magnitude, Is.LessThan(1e-5f),
                    $"expected {expected.center:F6}, imported {bounds.center:F6}, matrix {importedFilter.transform.localToWorldMatrix}, first vertex {importedVertices[0]:F6}");
                Assert.That((bounds.size - expected.size).magnitude, Is.LessThan(1e-5f));
                foreach (var normal in importedFilter.sharedMesh.normals)
                    Assert.That(Vector3.Dot(importedFilter.transform.localToWorldMatrix.inverse.transpose.MultiplyVector(normal).normalized,
                        expectedNormal), Is.GreaterThan(.9999f));
                var normals = importedFilter.sharedMesh.normals;
                var tangents = importedFilter.sharedMesh.tangents;
                Assert.AreEqual(normals.Length, tangents.Length);
                for (int i = 0; i < tangents.Length; ++i) {
                    Vector3 t = importedFilter.transform.localToWorldMatrix.MultiplyVector(tangents[i]).normalized;
                    var n = importedFilter.transform.localToWorldMatrix.inverse.transpose.MultiplyVector(normals[i]).normalized;
                    var b = Vector3.Cross(n, t) * tangents[i].w;
                    Assert.That(Vector3.Dot(t, expectedTangent), Is.GreaterThan(.9999f));
                    Assert.That(Vector3.Dot(b, expectedBitangent), Is.GreaterThan(.9999f));
                }
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [Test]
        public void AtomicWriteReplacesExistingFbxAndPreservesMeta()
        {
            string folderName = "MeshLabFbxReplace_" + System.Guid.NewGuid().ToString("N");
            string folder = "Assets/" + folderName;
            AssetDatabase.CreateFolder("Assets", folderName);
            try
            {
                var root = Node("Atomic", null, Quad("Atomic"), renderer: true);
                string path = folder + "/atomic.fbx";
                FbxExport.Write(path, root, normalizedTransforms: true);
                AssetDatabase.ImportAsset(path);
                var original = File.ReadAllBytes(path);
                var meta = File.ReadAllBytes(path + ".meta");
                string guid = AssetDatabase.AssetPathToGUID(path);
                root.name = "Replaced";
                FbxExport.WriteAtomic(path, root, normalizedTransforms: true);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(path));
                CollectionAssert.AreNotEqual(original, File.ReadAllBytes(path));
                Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(path));
                CollectionAssert.AreEqual(meta, File.ReadAllBytes(path + ".meta"));
                Assert.IsFalse(File.Exists(path + ".tmp"));
                Assert.IsEmpty(Directory.GetFiles(folder, "*.bak"));
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [TestCase("Kaydara FBX Binary  ", true)]
        [TestCase("; FBX 7.4.0 project file\n", true)]
        [TestCase("not an fbx at all", false)]
        [TestCase("", false)]
        public void LooksLikeFbxReadsTheHeader(string content, bool fbx)
        {
            string path = Path.Combine(Path.GetTempPath(), "meshlab-header-" + System.Guid.NewGuid().ToString("N") + ".fbx");
            try { File.WriteAllText(path, content); Assert.AreEqual(fbx, FbxExport.LooksLikeFbx(path)); }
            finally { File.Delete(path); }
            Assert.IsFalse(FbxExport.LooksLikeFbx(path), "a missing file is no FBX");
        }

        [Test]
        public void ReplaceAtomicallyRefusesANonFbxFileAndKeepsTheTarget()
        {
            // A writer that leaves bytes that are no FBX fails the write; the target and its .meta
            // are as they were, the temp file is gone and nothing was committed.
            string dir = Path.Combine(Path.GetTempPath(), "meshlab-replace-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string target = Path.Combine(dir, "model.fbx");
                File.WriteAllText(target, "; FBX 7.4.0 project file\noriginal");
                File.WriteAllText(target + ".meta", "guid: 1");
                bool committed = false;
                Assert.Throws<IOException>(() => FbxExport.ReplaceAtomically(target, tmp => File.WriteAllText(tmp, "junk that is no FBX"), () => committed = true));
                Assert.IsFalse(committed);
                Assert.AreEqual("; FBX 7.4.0 project file\noriginal", File.ReadAllText(target));
                Assert.AreEqual("guid: 1", File.ReadAllText(target + ".meta"));
                Assert.IsFalse(File.Exists(target + ".tmp"));
                Assert.IsEmpty(Directory.GetFiles(dir, "*.bak"));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Test]
        public void ReplaceAtomicallyFinishesTheHousekeepingBeforeReportingAFailureAfterTheCommit()
        {
            // Once the target is replaced the write has happened: a step after it that fails is
            // reported as a PostCommitException after the .meta is restored and the housekeeping
            // is done, and the file on disk is the new one.
            string dir = Path.Combine(Path.GetTempPath(), "meshlab-replace-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string target = Path.Combine(dir, "model.fbx");
                File.WriteAllText(target, "; FBX 7.4.0 project file\noriginal");
                File.WriteAllText(target + ".meta", "guid: 1");
                var error = Assert.Throws<FbxExport.PostCommitException>(() => FbxExport.ReplaceAtomically(target, tmp => File.WriteAllText(tmp, "; FBX 7.4.0 project file\nreplaced"),
                    () => throw new System.InvalidOperationException("the media step failed")));
                StringAssert.Contains("was written", error.Message); StringAssert.Contains("the media step failed", error.Message);
                Assert.AreEqual("; FBX 7.4.0 project file\nreplaced", File.ReadAllText(target));
                Assert.AreEqual("guid: 1", File.ReadAllText(target + ".meta"), "the .meta is restored before the failure is reported");
                Assert.IsFalse(File.Exists(target + ".tmp"));
                Assert.IsEmpty(Directory.GetFiles(dir, "*.bak"), "the housekeeping succeeded, so the previous file is not kept");
            }
            finally { Directory.Delete(dir, true); }
        }

        [Test]
        public void ReplaceAtomicallyWritesBesideAReadOnlyMetaAgainAndAgainAndLeavesNoCopyOfIt()
        {
            // The .meta is as it was after the write, so it is not written again: a read-only one is no failure, and
            // its copy in the temporary folder never blocks the next save.
            string name = "meshlab-readonly-" + System.Guid.NewGuid().ToString("N"), dir = Path.Combine(Path.GetTempPath(), name);
            const string fbx = "; FBX 7.4.0 project file\n", guid = "guid: 1";
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, name + ".fbx"), meta = target + ".meta";
            try
            {
                File.WriteAllText(target, fbx);
                File.WriteAllText(meta, guid);
                File.SetAttributes(meta, FileAttributes.ReadOnly);
                foreach (string content in new[] { "first", "second" })
                {
                    FbxExport.ReplaceAtomically(target, tmp => File.WriteAllText(tmp, fbx + content));
                    Assert.AreEqual(fbx + content, File.ReadAllText(target));
                }
                Assert.Throws<IOException>(() => FbxExport.ReplaceAtomically(target, tmp => File.WriteAllText(tmp, "no FBX")));
                Assert.AreEqual(guid, File.ReadAllText(meta));
                Assert.IsTrue((File.GetAttributes(meta) & FileAttributes.ReadOnly) != 0);
                Assert.IsEmpty(Directory.GetFiles(Path.GetTempPath(), name + "*"), "no copy of the .meta stays behind, of a write that failed either");
            }
            finally
            {
                if (File.Exists(meta)) File.SetAttributes(meta, FileAttributes.Normal);
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public void ReplaceAtomicallyPutsBackAMetaTheWriteChanged()
        {
            string dir = Path.Combine(Path.GetTempPath(), "meshlab-meta-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string target = Path.Combine(dir, "model.fbx"), meta = target + ".meta";
                File.WriteAllText(target, "; FBX 7.4.0 project file\noriginal");
                File.WriteAllText(meta, "guid: 1");
                foreach (System.Action touch in new System.Action[] { () => File.WriteAllText(meta, "guid: 2"), () => File.Delete(meta) })
                {
                    FbxExport.ReplaceAtomically(target, tmp => { File.WriteAllText(tmp, "; FBX 7.4.0 project file\nreplaced"); touch(); });
                    Assert.AreEqual("guid: 1", File.ReadAllText(meta));
                }
            }
            finally { Directory.Delete(dir, true); }
        }

        [Test]
        public void ABatchKeepsReadOnlyFilesInCopiesItCanReplaceAndDelete()
        {
            // Windows neither copies over a read-only file nor deletes it.
            string dir = Path.Combine(Path.GetTempPath(), "meshlab-kept-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, "model.fbx");
            var files = new[] { target, target + ".meta" };
            try
            {
                foreach (string file in files)
                {
                    File.WriteAllText(file, "original");
                    File.SetAttributes(file, FileAttributes.ReadOnly);
                }
                string[] copies;
                using (var batch = new ModelImportBatch())
                {
                    batch.Keep(target);
                    var kept = batch.Keep(target);
                    copies = new[] { kept.file, kept.meta };
                    foreach (string copy in copies) Assert.AreEqual(0, (int)(File.GetAttributes(copy) & FileAttributes.ReadOnly), copy);
                }
                foreach (string copy in copies) Assert.IsFalse(File.Exists(copy), copy);
                foreach (string file in files) Assert.AreNotEqual(0, (int)(File.GetAttributes(file) & FileAttributes.ReadOnly), "the files stay as they were");
            }
            finally
            {
                foreach (string file in files) if (File.Exists(file)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public void RelinkLeavesAMissingRendererAloneRatherThanGuessingBySubstring()
        {
            // A renderer whose mesh went Missing takes the file's mesh of its own name, never a
            // neighbour's for sharing letters ("Wheel" is not "Wheel_COL").
            string folderName = "MeshLabFbxRelink_" + System.Guid.NewGuid().ToString("N");
            string folder = "Assets/" + folderName;
            AssetDatabase.CreateFolder("Assets", folderName);
            try
            {
                var exported = Node("Wheel_COL", null, Quad("Wheel_COL"), renderer: true);
                string path = folder + "/wheel.fbx";
                FbxExport.Write(path, exported);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                Mesh fresh = null;
                foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path)) if (asset is Mesh m && m.name == "Wheel_COL") fresh = m;
                Assert.IsNotNull(fresh);
                var root = Node("Car", null); var group = root.AddComponent<LODGroup>();
                var wheel = Node("Wheel", root.transform, renderer: true); var wheelFilter = wheel.AddComponent<MeshFilter>();
                var collider = Node("Wheel_COL", root.transform, renderer: true); var colliderFilter = collider.AddComponent<MeshFilter>();
                group.SetLODs(new[] { new LOD(.5f, new Renderer[] { wheel.GetComponent<MeshRenderer>(), collider.GetComponent<MeshRenderer>() }) });
                FbxExport.RelinkSceneMeshReferences(path, null, group);
                Assert.IsNull(wheelFilter.sharedMesh, "'Wheel' does not take 'Wheel_COL' for sharing letters");
                Assert.AreSame(fresh, colliderFilter.sharedMesh, "a Missing renderer takes the mesh of its own name");
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [Test]
        public void ARelinkLeavesTheMeshOfAnotherFileUnderTheGroupThoughItsNameIsTheSame()
        {
            // A file per LOD, both exported with the object named Rock: each level shows its own file's mesh.
            string folderName = "MeshLabFbxTwoFiles_" + System.Guid.NewGuid().ToString("N");
            string folder = "Assets/" + folderName;
            AssetDatabase.CreateFolder("Assets", folderName);
            try
            {
                Mesh Imported(string path)
                {
                    FbxExport.Write(path, Node("Rock", null, Quad("Rock"), renderer: true));
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                    return AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Rock");
                }
                string[] files = { folder + "/Rock_LOD0.fbx", folder + "/Rock_LOD1.fbx" };
                var meshes = files.Select(Imported).ToArray();
                var root = Node("Rock", null);
                var group = root.AddComponent<LODGroup>();
                var levels = meshes.Select((mesh, i) => Node("Rock_LOD" + i, root.transform, mesh, renderer: true)).ToArray();
                foreach (var level in levels) level.AddComponent<MeshCollider>().sharedMesh = level.GetComponent<MeshFilter>().sharedMesh;
                // A working copy the pipeline made of the second file's mesh is that file's too.
                var copy = Object.Instantiate(meshes[1]);
                copy.name = meshes[1].name;
                scratch.Add(copy);
                var edited = levels[1].GetComponent<MeshFilter>();
                SceneEditRegistry.Register(edited, meshes[1], copy, workingCopy: true);
                edited.sharedMesh = copy;

                FbxExport.RelinkSceneMeshReferences(files[0], null, group);
                Assert.AreSame(meshes[0], levels[0].GetComponent<MeshFilter>().sharedMesh);
                Assert.AreSame(copy, edited.sharedMesh, "the save of the first file leaves the second's working copy");
                Assert.AreSame(meshes[1], levels[1].GetComponent<MeshCollider>().sharedMesh);

                FbxExport.RelinkSceneMeshReferences(files[1], null, group);
                for (int i = 0; i < levels.Length; i++)
                {
                    Assert.AreSame(meshes[i], levels[i].GetComponent<MeshFilter>().sharedMesh, files[i]);
                    Assert.AreSame(meshes[i], levels[i].GetComponent<MeshCollider>().sharedMesh, files[i]);
                }
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [Test]
        public void BindingsRelinkByTheNameTheExportGaveTheMesh()
        {
            // A renderer noted before the write showed "Chair"; the normalisation wrote that mesh
            // as "Chair_LOD0". With the rename map the renderer takes it, with no LODGroup involved.
            string folderName = "MeshLabFbxBindings_" + System.Guid.NewGuid().ToString("N");
            string folder = "Assets/" + folderName;
            AssetDatabase.CreateFolder("Assets", folderName);
            try
            {
                string path = folder + "/chair.fbx";
                FbxExport.Write(path, Node("Chair", null, Quad("Chair"), renderer: true));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                Mesh imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Chair");
                var shown = Node("Chair", null, renderer: true); var filter = shown.AddComponent<MeshFilter>();
                filter.sharedMesh = imported;
                var bindings = new FbxExport.SceneMeshBindings();
                bindings.Capture(path, filter);

                FbxExport.Write(path, Node("Chair_LOD0", null, Quad("Chair_LOD0"), renderer: true));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                Mesh renamed = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Chair_LOD0");

                bindings.Relink(path);
                Assert.AreNotSame(renamed, filter.sharedMesh, "without the rename map the noted name finds no mesh");
                bindings.Relink(path, new Dictionary<string, string> { { "Chair", "Chair_LOD0" } });
                Assert.AreSame(renamed, filter.sharedMesh, "the rename map leads the noted name to the written mesh");
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [Test]
        public void FailedNormalizedAtomicWriteLeavesExistingFbxBytesAndMetaUntouched()
        {
            string folderName = "MeshLabFbxAtomic_" + System.Guid.NewGuid().ToString("N");
            string folder = "Assets/" + folderName;
            AssetDatabase.CreateFolder("Assets", folderName);
            try {
                var root = Node("Atomic", null, Quad("Atomic"), renderer: true);
                string path = folder + "/atomic.fbx";
                FbxExport.Write(path, root, normalizedTransforms: true);
                AssetDatabase.ImportAsset(path);
                var original = File.ReadAllBytes(path);
                var meta = File.ReadAllBytes(path + ".meta");
                root.transform.localScale = Vector3.one * 2;
                Assert.Throws<IOException>(() => FbxExport.WriteAtomic(path, root, normalizedTransforms: true));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
                CollectionAssert.AreEqual(meta, File.ReadAllBytes(path + ".meta"));
                Assert.IsFalse(File.Exists(path + ".tmp"));
                Assert.IsFalse(File.Exists(path + ".tmp.normalized.tmp"));
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [Test]
        public void NormalizedFbxNeverEmbedsItsMaps()
        {
            var settings = MeshLabProjectSettings.Instance;
            var previousFormat = settings.fbxFormat;
            settings.fbxFormat = MeshLabFbxFormat.Binary;
            string folderName = "MeshLabFbxEmbedded_" + System.Guid.NewGuid().ToString("N");
            string folder = "Assets/" + folderName;
            AssetDatabase.CreateFolder("Assets", folderName);
            try {
                var texture = new Texture2D(2, 2);
                scratch.Add(texture);
                texture.SetPixels(new[] { Color.red, Color.green, Color.blue, Color.white });
                texture.Apply();
                string mapPath = folder + "/original.png";
                File.WriteAllBytes(mapPath, texture.EncodeToPNG());
                AssetDatabase.ImportAsset(mapPath);
                var material = new Material(Shader.Find("Standard"));
                scratch.Add(material);
                material.mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(mapPath);
                var root = Node("Embedded", null, NearbyLightmapSeamMesh(), renderer: true);
                root.GetComponent<MeshRenderer>().sharedMaterial = material;
                string path = folder + "/embedded.fbx";
                FbxExport.Write(path, root, normalizedTransforms: true);
                using (var written = FbxSourceDocument.Load(Path.GetFullPath(path)))
                    Assert.IsFalse(written.EmbedsMedia, "Mesh Lab writes textures as files, never inside the FBX");
                StringAssert.Contains("original.png", string.Join("|", FbxUvSetNames.ReadMediaReferences(Path.GetFullPath(path)).Select(r => r.filename + r.relative)),
                    "the converted file still references its map");
            }
            finally
            {
                settings.fbxFormat = previousFormat;
                AssetDatabase.DeleteAsset(folder);
            }
        }

        // The corner-tag copy of a save is written on a worker: nothing of Unity may run there (an import, the package
        // list). A copy that references a map hands the map back for the main thread to import, and the worker throws
        // nothing (it threw "GetAllRegisteredPackages can only be called from the main thread" on a model with maps).
        [Test]
        public void TheTagCopyOfAModelWithMapsIsWrittenOnAWorkerWithoutUnityCalls()
        {
            string folderName = "MeshLabTagCopyMaps_" + System.Guid.NewGuid().ToString("N");
            string folder = "Assets/" + folderName;
            AssetDatabase.CreateFolder("Assets", folderName);
            string staged = Path.Combine(Path.GetFullPath("Temp"), "MeshLabTagsTest", folderName + ".fbx");
            try
            {
                var texture = new Texture2D(2, 2);
                scratch.Add(texture);
                texture.SetPixels(new[] { Color.red, Color.green, Color.blue, Color.white });
                texture.Apply();
                string mapPath = folder + "/map.png";
                File.WriteAllBytes(mapPath, texture.EncodeToPNG());
                AssetDatabase.ImportAsset(mapPath);
                var material = new Material(Shader.Find("Standard"));
                scratch.Add(material);
                material.mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(mapPath);
                var root = Node("Mapped", null, NearbyLightmapSeamMesh(), renderer: true);
                root.GetComponent<MeshRenderer>().sharedMaterial = material;
                string path = folder + "/mapped.fbx";
                FbxExport.Write(path, root, normalizedTransforms: true);
                string full = Path.GetFullPath(path);
                Assume.That(FbxUvSetNames.ReadMediaReferences(full).Any(), "the model references its map");

                var worker = System.Threading.Tasks.Task.Run(() => FbxChannelWrite.WriteTagCopy(full, false, staged, onWorker: true));
                Assert.IsTrue(worker.Wait(60000), "the copy is written");
                var copy = worker.Result;
                Assert.IsTrue(File.Exists(staged));
                Assert.IsTrue(copy.media.Any(file => Path.GetFileName(file) == "map.png"), "the map is handed back: " + string.Join(", ", copy.media));
                FbxExternalMedia.ImportMedia(copy.media);
            }
            finally
            {
                if (File.Exists(staged)) File.Delete(staged);
                AssetDatabase.DeleteAsset(folder);
            }
        }
#endif

        [Test]
        public void CollisionPlacementRefusesAmbiguousSourcesAndTracksAllTemporaryMeshes()
        {
            var root = Node("Root", null);
            Node("First_LOD0", root.transform, Quad("Twin_LOD0"));
            var second = Node("Second_LOD0", root.transform, Quad("Twin_LOD0"));
            second.transform.localPosition = Vector3.right;
            var frames = FbxExport.CollisionSourceFrames(root);
            Assert.IsFalse(frames.ContainsKey("Twin_LOD0"));
            var data = new List<(string, List<Mesh>, bool)> {
                ("Twin_LOD0", new List<Mesh> { Quad("Twin_COL_Hull0"), Quad("Twin_COL_Hull1") }, true),
                ("Other", new List<Mesh> { Quad("Other_COL") }, false)
            };
            var sink = new List<Mesh>();
            Assert.Throws<System.InvalidOperationException>(() => FbxExport.InjectCollisionMeshes(root, data, sink, frames));
            Assert.AreEqual(3, sink.Count, "the caller owns all sidecar meshes even when the first placement fails");
        }

        [Test]
        public void InjectCollisionMeshesReplacesExistingColChildren()
        {
            var root = Node("Root", null);
            Node("Old_COL", root.transform, Quad("Old_COL"));
            var data = new List<(string, List<Mesh>, bool)>
            {
                ("Box", new List<Mesh> { Quad("Box_COL") }, false),
                ("Rock", new List<Mesh> { Quad("Rock_COL_Hull0"), Quad("Rock_COL_Hull1") }, true),
            };
            var sink = new List<Mesh>();

            int count = FbxExport.InjectCollisionMeshes(root, data, sink);

            Assert.AreEqual(3, count);
            Assert.AreEqual(3, sink.Count);
            Assert.IsNull(root.transform.Find("Old_COL"));
            Assert.IsNotNull(root.transform.Find("Box_COL").GetComponent<MeshFilter>());
            var container = root.transform.Find("Rock_COL");
            Assert.IsNull(container.GetComponent<MeshFilter>());
            Assert.AreEqual(2, container.childCount);
            Assert.AreEqual("Rock_COL_Hull1", container.GetChild(1).name);
        }

        [Test]
        public void TrimMaterialArraysCutsToTheSubmeshCount()
        {
            var shader = Shader.Find("Hidden/InternalErrorShader");
            var mat = new Material(shader); scratch.Add(mat);
            var go = Node("A", null, Quad("A"), renderer: true);
            var mr = go.GetComponent<MeshRenderer>();
            mr.sharedMaterials = new[] { mat, mat, mat };

            FbxExport.TrimMaterialArrays(go);

            Assert.AreEqual(1, mr.sharedMaterials.Length);
        }

        [Test]
        public void RendererSettingsCopyLeavesMaterialsAloneWhenAsked()
        {
            var shader = Shader.Find("Hidden/InternalErrorShader");
            var a = new Material(shader); scratch.Add(a);
            var b = new Material(shader); scratch.Add(b);
            var src = Node("S", null, renderer: true).GetComponent<MeshRenderer>();
            var dst = Node("D", null, renderer: true).GetComponent<MeshRenderer>();
            src.sharedMaterial = a;
            src.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            src.scaleInLightmap = 0.25f;
            dst.sharedMaterial = b;

            RendererSettings.Copy(src, dst, includeMaterials: false);
            Assert.AreSame(b, dst.sharedMaterial);
            Assert.AreEqual(UnityEngine.Rendering.ShadowCastingMode.Off, dst.shadowCastingMode);
            Assert.AreEqual(0.25f, dst.scaleInLightmap);

            RendererSettings.Copy(src, dst);
            Assert.AreSame(a, dst.sharedMaterial);
        }

        // ── sidecar ──

        [TestCase("Assets/A/Chair.fbx", true)]
        [TestCase("Assets/A/Chair.FBX", true)]
        [TestCase("Assets/A/Chair.asset", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void FbxPathsEndInFbxInAnyCase(string path, bool isFbx)
            => Assert.AreEqual(isFbx, SidecarStore.IsFbxPath(path));

        [Test]
        public void CollisionEntryValidationAcceptsBothIndexEncodings()
        {
            // Two hulls of three vertices: hull 0 at offset 0, hull 1 at offset 3.
            var entry = new CollisionMeshEntry
            {
                meshGroupKey = "Rock", mode = 1,
                allPositions = new Vector3[6],
                positionOffsets = new[] { 0, 3 },
                triangleOffsets = new[] { 0, 3 },
                allTriangles = new[] { 0, 1, 2, 3, 4, 5 }, // hull 1 indexes the flattened array
            };
            Assert.IsTrue(SidecarStore.TryValidateCollisionEntry(entry, out var global, out _));
            Assert.IsTrue(global[1], "indices 3..5 address the flattened array");

            entry.allTriangles = new[] { 0, 1, 2, 0, 1, 2 }; // legacy: hull 1 indexes its own vertices
            Assert.IsTrue(SidecarStore.TryValidateCollisionEntry(entry, out global, out _));
            Assert.IsFalse(global[1], "indices 0..2 can only be local to hull 1");

            entry.allTriangles = new[] { 0, 1, 2, 7, 8, 9 };
            Assert.IsFalse(SidecarStore.TryValidateCollisionEntry(entry, out _, out string error));
            StringAssert.Contains("out-of-range", error);

            entry.triangleOffsets = new[] { 0 };
            Assert.IsFalse(SidecarStore.TryValidateCollisionEntry(entry, out _, out error));
            StringAssert.Contains("mismatched", error);
        }
    }
}
